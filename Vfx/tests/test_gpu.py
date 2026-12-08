"""GPU 수치 검증. 공용 GPU 대기열에서만 DEPTH_PLAYER_TEST_GPU=1로 실행한다."""
import os
import copy
from pathlib import Path

import numpy as np
import OpenImageIO as oiio
import pytest

from player.media import Source,Decoder
from player.render import Renderer,Layer,View
from player.gpu import GpuBackend,GpuService,eligible

pytestmark=pytest.mark.skipif(os.environ.get('DEPTH_PLAYER_TEST_GPU')!='1',reason='GPU 대기열 검증 전용')


@pytest.fixture
def scene(tmp_path):
    rng=np.random.default_rng(17)
    layers=[]
    for n in range(2):
        p=tmp_path/f'image{n}.exr'
        values=rng.uniform(0,3,(24,32,4)).astype(np.float32)
        values[...,3]=rng.uniform(.05,1,(24,32))
        spec=oiio.ImageSpec(32,24,4,oiio.FLOAT)
        out=oiio.ImageOutput.create(str(p));assert out.open(str(p),spec);assert out.write_image(values);out.close()
        layers.append(Layer.create(Source.open(str(p),False)))
    return layers,Decoder()


@pytest.fixture
def gpu(scene):
    backend=GpuBackend(scene[1],1)
    yield backend
    backend.close()


def assert_preview(scene,gpu,view):
    layers,decoder=scene
    cpu=Renderer(decoder)
    expected=cpu.compose(layers,1,view)
    actual=gpu.preview(layers,1,view,21)
    raw=gpu.read_scene()
    np.testing.assert_allclose(raw,expected,rtol=2e-5,atol=2e-5)
    difference=np.abs(actual['rgb'].astype(np.int16)-cpu.display(expected,view).astype(np.int16))
    assert difference.max()<=1


@pytest.mark.parametrize('mode',['normal','add','multiply','screen','difference'])
def test_gpu_blends(scene,gpu,mode):
    scene[0][1].blend=mode
    assert_preview(scene,gpu,View())


@pytest.mark.parametrize('channel',['RGB','R','G','B','A','L'])
def test_gpu_channels_and_display(scene,gpu,channel):
    assert_preview(scene,gpu,View(channel=channel,exposure=-1.25,gamma=1.2))


@pytest.mark.parametrize('mode',['A만','B만','와이프','나란히','차이'])
def test_gpu_comparisons(scene,gpu,mode):
    assert_preview(scene,gpu,View(compare=mode,wipe=.37))


def test_gpu_crop_grade_and_lut(scene,gpu,tmp_path):
    lut=tmp_path/'identity.cube'
    lut.write_text('LUT_3D_SIZE 2\n'+'\n'.join(f'{r} {g} {b}' for b in [0,1] for g in [0,1] for r in [0,1]))
    layer=scene[0][1]
    layer.crop=[3,2,15,12];layer.flip_x=True;layer.flip_y=True
    layer.x=2;layer.y=-3;layer.lut=str(lut);layer.exposure=-1.2
    layer.gamma=1.3;layer.gain=.8;layer.lift=.02;layer.saturation=.7;layer.contrast=1.2
    assert_preview(scene,gpu,View())


def test_gpu_cache_pixel_and_invalidation(scene,gpu):
    layers,decoder=scene
    view=View()
    first=gpu.preview(layers,1,view,8)
    second=gpu.preview(layers,1,view,9)
    assert second['uploads']==first['uploads'] and second['hits']>first['hits']
    assert second['cache_bytes']<=gpu.limit
    assert gpu.pixel(3,4,8) is None
    np.testing.assert_allclose(gpu.pixel(3,4,9),gpu.read_scene()[4,3])
    path=Path(layers[1].source.path);stamp=path.stat().st_mtime_ns
    os.utime(path,ns=(stamp+10**9,stamp+10**9))
    third=gpu.preview(layers,1,view,10)
    assert third['uploads']==second['uploads']+1
    gpu.clear();assert gpu.bytes==0


def test_gpu_context_owner_service(scene):
    layers,decoder=scene
    service=GpuService(decoder,1)
    try:
        a=service.call('preview',layers,1,View(),1)
        b=service.call('preview',layers,1,View(),2)
        assert np.array_equal(a['rgb'],b['rgb'])
        assert service.call('pixel',0,0,2) is not None
    finally:service.close()
    assert not service.thread.is_alive()


def test_gpu_fallback_guards(scene):
    assert not eligible(View(ocio_config='anything.ocio'),scene[0])
    assert not eligible(View(channel='Z'),scene[0])
    scene[0][0].scale=.5
    assert not eligible(View(),scene[0])


VIDEO_KINDS={
    # 종류: (코덱, 픽셀 형식, 태그 행렬, 원본 단계 허용 오차, 표시 단계 허용 오차)
    'yuvj444_8bit':('mjpeg','yuvj444p',None,3.5/255,3),
    'prores_10bit':('prores_ks','yuv422p10le',None,1.2/255,2),
    'h264_709_420':('libx264','yuv420p',1,3.5/255,3),
}


@pytest.mark.parametrize('kind',[*VIDEO_KINDS,'half'])
def test_gpu_integer_and_half_sources_match_cpu(tmp_path,kind):
    # 동영상은 YUV 평면을 그대로 올려 셰이더에서 RGB로 바꾼다. CPU 참조(swscale)와 허용 오차 안에서 같아야 한다.
    # half EXR은 원본 형식 그대로 올리므로 값이 같아야 한다.
    import av
    rng=np.random.default_rng(5)
    if kind=='half':
        p=tmp_path/'half.exr'
        values=rng.uniform(0,2,(24,32,3)).astype(np.float16)
        spec=oiio.ImageSpec(32,24,3,oiio.HALF)
        out=oiio.ImageOutput.create(str(p));assert out.open(str(p),spec);assert out.write_image(values);out.close()
        source_tolerance,display_tolerance=2e-5,1
    else:
        codec,pix_fmt,tag,source_tolerance,display_tolerance=VIDEO_KINDS[kind]
        p=tmp_path/f'{kind}.mov'
        with av.open(str(p),'w') as container:
            stream=container.add_stream(codec,rate=24)
            stream.width,stream.height=32,24
            stream.pix_fmt=pix_fmt
            if tag:stream.codec_context.colorspace=tag;stream.codec_context.color_range=1
            for _ in range(3):
                frame=av.VideoFrame.from_ndarray(rng.integers(0,255,(24,32,3),dtype=np.uint8),format='rgb24')
                for packet in stream.encode(frame):container.mux(packet)
            for packet in stream.encode():container.mux(packet)
    decoder=Decoder()
    layers=[Layer.create(Source.open(str(p),False))]
    pixels=decoder.get(layers[0].source,layers[0].source.first)
    assert pixels.raw.dtype==np.dtype({'half':np.float16,'prores_10bit':np.uint16}.get(kind,np.uint8))
    if kind!='half':
        assert pixels.yuv is not None
        if tag:assert pixels.yuv.matrix=='709'
    backend=GpuBackend(decoder,64)
    try:
        view=View()
        # 입력을 Linear로 두면 장면 값이 원본 RGB 그대로라 색 변환 차이를 원본 단계에서 잰다.
        raw_layers=[copy.copy(layers[0])];raw_layers[0].input_space='Linear'
        expected=Renderer(decoder).compose(raw_layers,layers[0].source.first,view)
        backend.compose(raw_layers,layers[0].source.first,view,2)
        np.testing.assert_allclose(backend.read_scene(),expected,rtol=0,atol=source_tolerance)
        expected=Renderer(decoder).compose(layers,layers[0].source.first,view)
        actual=backend.preview(layers,layers[0].source.first,view,3)
        difference=np.abs(actual['rgb'].astype(np.int16)-Renderer(decoder).display(expected,view).astype(np.int16))
        assert difference.max()<=display_tolerance
    finally:
        backend.close()
