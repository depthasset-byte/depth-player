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


@pytest.mark.parametrize('kind',['uint8','uint16','half'])
def test_gpu_integer_and_half_sources_match_cpu(tmp_path,kind):
    # 동영상(8/16비트 정수)과 half EXR은 원본 형식 그대로 GPU에 올린다. CPU 참조와 값이 같아야 한다.
    import av
    rng=np.random.default_rng(5)
    if kind=='half':
        p=tmp_path/'half.exr'
        values=rng.uniform(0,2,(24,32,3)).astype(np.float16)
        spec=oiio.ImageSpec(32,24,3,oiio.HALF)
        out=oiio.ImageOutput.create(str(p));assert out.open(str(p),spec);assert out.write_image(values);out.close()
    else:
        p=tmp_path/f'{kind}.mov'
        with av.open(str(p),'w') as container:
            stream=container.add_stream('prores_ks' if kind=='uint16' else 'mjpeg',rate=24)
            stream.width,stream.height=32,24
            stream.pix_fmt='yuv422p10le' if kind=='uint16' else 'yuvj444p'
            for _ in range(2):
                frame=av.VideoFrame.from_ndarray(rng.integers(0,255,(24,32,3),dtype=np.uint8),format='rgb24')
                for packet in stream.encode(frame):container.mux(packet)
            for packet in stream.encode():container.mux(packet)
    decoder=Decoder()
    layers=[Layer.create(Source.open(str(p),False))]
    pixels=decoder.get(layers[0].source,layers[0].source.first)
    assert pixels.raw.dtype==np.dtype({'uint8':np.uint8,'uint16':np.uint16,'half':np.float16}[kind])
    backend=GpuBackend(decoder,64)
    try:
        view=View()
        expected=Renderer(decoder).compose(layers,layers[0].source.first,view)
        actual=backend.preview(layers,layers[0].source.first,view,3)
        np.testing.assert_allclose(backend.read_scene(),expected,rtol=2e-5,atol=2e-5)
        difference=np.abs(actual['rgb'].astype(np.int16)-Renderer(decoder).display(expected,view).astype(np.int16))
        assert difference.max()<=1
    finally:
        backend.close()
