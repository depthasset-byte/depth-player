import os
os.environ.setdefault('QT_QPA_PLATFORM','offscreen')
os.environ.setdefault('DEPTH_PLAYER_GPU','0')

import json
import time
from pathlib import Path
import numpy as np
import pytest
from PIL import Image
import OpenImageIO as oiio
import PyOpenColorIO as ocio
import av

from player.media import Source, Decoder, Pixels, rgb_channels
from player.render import Layer, View, Renderer, CubeLUT, to_linear, to_srgb


def png(path,color=(80,160,220),size=(64,36)):
    Image.new('RGB',size,color).save(path)
    return str(path)


def test_sequence_gaps_and_single_image(tmp_path):
    p=tmp_path/'shot.1001.png';png(p);png(tmp_path/'shot.1003.png')
    s=Source.open(str(p))
    assert (s.first,s.last,s.kind,len(s.files))==(1001,1003,'sequence',2)
    d=Decoder()
    assert d.get(s,1002) is None
    assert Source.open(str(p),False).kind=='image'


def test_cache_invalidation_and_budget(tmp_path):
    path=tmp_path/'image.png';png(path)
    s=Source.open(str(path),False);d=Decoder(.04)
    a=d.get(s,1);assert d.get(s,1) is a
    assert d.hits==1 and d.bytes<=d.limit
    stamp=path.stat().st_mtime_ns
    png(path,(10,20,30));os.utime(path,ns=(stamp+1000000000,stamp+1000000000))
    assert not np.array_equal(d.get(s,1).data,a.data)
    assert d.bytes<=d.limit


def test_exr_hdr_and_extra_channels(tmp_path):
    p=tmp_path/'multichannel.exr'
    data=np.zeros((8,12,8),np.float32)
    names=['R','G','B','A','Z','diffuse.R','diffuse.G','diffuse.B']
    data[...,0:4]=[4,.5,.25,.75]
    data[...,4:]=[123,1,2,3]
    spec=oiio.ImageSpec(12,8,8,oiio.FLOAT);spec.channelnames=names
    out=oiio.ImageOutput.create(str(p));assert out.open(str(p),spec);assert out.write_image(data);out.close()
    s=Source.open(str(p));pixels=Decoder().get(s,1)
    assert pixels.linear
    assert np.allclose(rgb_channels(pixels)[0,0],[4,.5,.25,.75])
    assert np.allclose(rgb_channels(pixels,'diffuse')[0,0],[1,2,3,1])
    assert pixels.data[0,0,pixels.names.index('Z')]==123


def test_dpx_read(tmp_path):
    p=tmp_path/'frame.0100.dpx'
    data=np.ones((8,12,3),np.float32)*.5
    out=oiio.ImageOutput.create(str(p));spec=oiio.ImageSpec(12,8,3,oiio.UINT16)
    assert out.open(str(p),spec);assert out.write_image(data);out.close()
    s=Source.open(str(p));value=Decoder().get(s,100)
    assert value.data.shape==(8,12,3)
    assert np.max(np.abs(value.data-.5))<.01


def test_straight_alpha_over_and_difference():
    bottom=np.array([[[1,0,0,1]]],np.float32)
    top=np.array([[[0,0,1,.5]]],np.float32)
    assert np.allclose(Renderer.over(bottom,top),[[[.5,0,.5,1]]])
    transparent=np.zeros_like(bottom)
    assert np.allclose(Renderer.over(transparent,top),top)
    assert np.allclose(Renderer.over(bottom,bottom,'difference'),[[[0,0,0,1]]])


def test_srgb_roundtrip_negative_hdr():
    values=np.array([-.1,0,.003,.05,.5,1,5],np.float32)
    assert np.allclose(to_srgb(to_linear(values)),values,atol=1e-5)


def test_lut_trilinear_identity(tmp_path):
    path=tmp_path/'identity.cube'
    path.write_text('LUT_3D_SIZE 2\n'+'\n'.join(f'{r} {g} {b}' for b in [0,1] for g in [0,1] for r in [0,1]))
    source=np.array([[[.25,.7,.9],[.83,.17,.46]]],np.float32)
    assert np.allclose(CubeLUT(path).apply(source),source,atol=1e-6)


def test_comparison_and_grade(tmp_path):
    a=Layer.create(Source.open(png(tmp_path/'a.png',(255,0,0)),False))
    b=Layer.create(Source.open(png(tmp_path/'b.png',(0,0,255)),False))
    r=Renderer();v=View(compare='와이프',a=0,b=1)
    image=r.compose([a,b],1,v)
    assert np.allclose(image[0,0],[1,0,0,1])
    assert np.allclose(image[0,-1],[0,0,1,1])
    v.compare='나란히'
    assert r.compose([a,b],1,v).shape==(36,128,4)
    a.exposure=2
    assert r.layer_pixels(a,1)[0,0,0]==4
    assert r.layer_pixels(a,1).dtype==np.float32


def test_ocio_display_transform(tmp_path):
    config=ocio.Config.CreateRaw();path=tmp_path/'raw.ocio';path.write_text(config.serialize())
    view=View(ocio_config=str(path),ocio_input='raw',ocio_display='sRGB',ocio_view='Raw')
    view.ocio_display=list(config.getDisplays())[0]
    view.ocio_view=list(config.getViews(view.ocio_display))[0]
    image=np.array([[[.25,.5,.75,1]]],np.float32)
    actual=Renderer().display(image,view)
    assert np.max(np.abs(actual.astype(float)-np.array([[[64,128,191]]])))<=1


def video(path):
    with av.open(str(path),'w') as c:
        stream=c.add_stream('libx264',rate=24);stream.width=64;stream.height=36;stream.pix_fmt='yuv420p'
        for n in range(8):
            rgb=np.zeros((36,64,3),np.uint8);rgb[...,0]=n*28
            for packet in stream.encode(av.VideoFrame.from_ndarray(rgb,format='rgb24')):c.mux(packet)
        for packet in stream.encode():c.mux(packet)
    return str(path)


def test_video_sequential_reverse_seek(tmp_path):
    s=Source.open(video(tmp_path/'test.mp4'));d=Decoder()
    assert s.last==8
    values=[float(d.get(s,f).data[...,0].mean()) for f in [1,2,7,3,8]]
    assert values[0]<values[1]<values[2] and values[3]<values[2]<values[4]
    d.clear()


@pytest.fixture(scope='module')
def app():
    from PySide6.QtWidgets import QApplication
    return QApplication.instance() or QApplication([])


def wait(app,predicate,timeout=15):
    end=time.monotonic()+timeout
    while not predicate():
        app.processEvents();time.sleep(.005)
        if time.monotonic()>end:raise AssertionError('Qt 작업 완료 시간 초과')
    app.processEvents()


def test_viewer_drag_seeks_but_keeps_wipe_and_pan(app, tmp_path):
    from PySide6.QtCore import QPoint, Qt
    from PySide6.QtTest import QTest
    from player.window import PlayerWindow

    for number in range(1001, 1010):
        png(tmp_path / f'drag.{number}.png')
    window = PlayerWindow()
    window.show()
    window.add_files([str(tmp_path / 'drag.1001.png')])
    window.seek(1005)
    wait(app, lambda: not window.busy)
    viewer = window.viewer
    area = viewer.viewport()
    origin = QPoint(area.width() // 2, area.height() // 2)
    delta = QPoint(area.width() // 4, 0)
    left = Qt.MouseButton.LeftButton
    none = Qt.KeyboardModifier.NoModifier

    QTest.mousePress(area, left, none, origin)
    QTest.mouseMove(area, origin + delta)
    wait(app, lambda: window.frame == 1007 and not window.busy, timeout=3)
    QTest.mouseRelease(area, left, none, origin + delta * 2)
    wait(app, lambda: window.frame == 1009 and not window.busy)
    assert not window.playing

    QTest.mousePress(area, left, none, origin)
    QTest.mouseMove(area, origin - delta)
    QTest.mouseRelease(area, left, none, origin - delta)
    wait(app, lambda: window.frame == 1007 and not window.busy)

    QTest.mousePress(area, left, none, origin)
    QTest.mouseMove(area, origin + QPoint(8, 90))
    QTest.mouseRelease(area, left, none, origin + QPoint(8, 90))
    assert window.frame == 1007

    window.fps.setValue(1)
    window.play(-1)
    QTest.mousePress(area, left, none, origin)
    QTest.mouseMove(area, origin - delta)
    assert not window.playing
    QTest.mouseRelease(area, left, none, origin - delta)
    assert window.playing and window.direction == -1
    window.stop()
    wait(app, lambda: window.frame == 1005 and not window.busy)

    window.compare.setCurrentText('와이프')
    wait(app, lambda: not window.busy)
    shift = Qt.KeyboardModifier.ShiftModifier
    QTest.mousePress(area, left, shift, origin)
    QTest.mouseMove(area, origin + delta)
    QTest.mouseRelease(area, left, shift, origin + delta)
    assert window.frame == 1005
    assert window.view.wipe > 0.5

    viewer.zoom(2)
    scroll = viewer.horizontalScrollBar()
    scroll.setValue((scroll.minimum() + scroll.maximum()) // 2)
    before = scroll.value()
    middle = Qt.MouseButton.MiddleButton
    QTest.mousePress(area, middle, none, origin)
    QTest.mouseMove(area, origin + QPoint(45, 0))
    QTest.mouseRelease(area, middle, none, origin + QPoint(45, 0))
    assert scroll.value() < before
    assert window.frame == 1005
    wait(app, lambda: not window.busy)
    window.dirty = False
    window.close()


def test_gui_render_save_reload_and_export(app,tmp_path,monkeypatch):
    from player.window import PlayerWindow,QFileDialog,QInputDialog
    w=PlayerWindow();w.show()
    p=tmp_path/'seq.1001.png';png(p);png(tmp_path/'seq.1002.png',(40,80,120))
    w.add_files([str(p)])
    wait(app,lambda:not w.busy)
    assert w.last_display is not None and not hasattr(w,'last_error')
    w.seek(1002);wait(app,lambda:not w.busy)
    w.props['exposure'].setValue(.5);wait(app,lambda:not w.busy)
    w.add_annotation([[0,0],[8,8]])
    w.project_path=tmp_path/'review.depth.json';assert w.save_project()
    restored=PlayerWindow();restored.load_project(str(w.project_path));restored.show()
    wait(app,lambda:not restored.busy)
    assert restored.layers[0].exposure==.5 and restored.frame==1002
    assert restored.annotations['1002']
    export=tmp_path/'export.mp4'
    monkeypatch.setattr(QInputDialog,'getItem',lambda *a,**k:('MP4 · 표시 변환 적용 · 무음',True))
    monkeypatch.setattr(QFileDialog,'getSaveFileName',lambda *a,**k:(str(export),'MP4'))
    restored.export_range();wait(app,lambda:not restored.jobs and not restored.busy)
    result=Source.open(str(export));assert result.last==2
    w.dirty=False;restored.dirty=False
    w.close();restored.close();app.processEvents()


def test_two_sequences_open_together_and_font(app,tmp_path):
    from player.window import PlayerWindow
    from PySide6.QtGui import QFontDatabase
    a=tmp_path/'A';b=tmp_path/'B';a.mkdir();b.mkdir()
    for folder,color in [(a,(255,0,0)),(b,(0,0,255))]:
        png(folder/'shot.1001.png',color);png(folder/'shot.1002.png',color)
    w=PlayerWindow();w.add_files([str(a/'shot.1001.png'),str(b/'shot.1001.png')]);w.compare.setCurrentText('와이프');w.seek(1001)
    wait(app,lambda:not w.busy)
    assert w.first==1001 and w.last==1002 and w.layers[1].offset==0
    assert w.last_display[0,-1,2]>240
    assert QFontDatabase.families()
    w.dirty=False;w.close();app.processEvents()


def test_crop_and_pixel_aspect(tmp_path):
    l=Layer.create(Source.open(png(tmp_path/'crop.png',size=(20,10)),False));l.crop=[2,3,8,4];l.pixel_aspect=2
    r=Renderer();data=r.layer_pixels(l,1)
    assert data.shape==(4,8,4)
    fitted=r.fit(l,data,30,20)
    assert np.count_nonzero(fitted[...,3])==16*4
    l.crop=[-1,0,2,2]
    with pytest.raises(ValueError):r.layer_pixels(l,1)


def test_exr_multipart(tmp_path):
    path=tmp_path/'parts.exr'
    a=oiio.ImageSpec(12,8,3,oiio.FLOAT);a.attribute('oiio:subimagename','beauty')
    b=oiio.ImageSpec(12,8,3,oiio.FLOAT);b.attribute('oiio:subimagename','diffuse')
    out=oiio.ImageOutput.create(str(path))
    assert out.open(str(path),[a,b])
    assert out.write_image(np.full((8,12,3),.25,np.float32))
    assert out.open(str(path),b,'AppendSubimage')
    assert out.write_image(np.full((8,12,3),2,np.float32))
    out.close()
    source=Source.open(str(path));decoder=Decoder()
    assert len(source.parts)==2
    assert np.allclose(decoder.get(source,1,0).data,.25)
    assert np.allclose(decoder.get(source,1,1).data,2)


def test_gui_text_contact_and_exr_export(app,tmp_path,monkeypatch):
    from player.window import PlayerWindow,QFileDialog,QInputDialog
    w=PlayerWindow();w.add_files([png(tmp_path/'base.png')],False)
    wait(app,lambda:not w.busy)
    monkeypatch.setattr(QInputDialog,'getMultiLineText',lambda *a,**k:('검수 주석',True))
    w.add_text();wait(app,lambda:not w.busy)
    assert len(w.layers)==2 and w.layers[-1].text=='검수 주석'
    sheet=tmp_path/'sheet.png'
    monkeypatch.setattr(QFileDialog,'getSaveFileName',lambda *a,**k:(str(sheet),'PNG'))
    w.contact_sheet();wait(app,lambda:not w.jobs and not w.busy)
    assert sheet.is_file() and Image.open(sheet).width==1280
    output=tmp_path/'frames';output.mkdir()
    w.work_in.setValue(1);w.work_out.setValue(2)
    monkeypatch.setattr(QInputDialog,'getItem',lambda *a,**k:('EXR 시퀀스 · 선형 RGBA',True))
    monkeypatch.setattr(QFileDialog,'getExistingDirectory',lambda *a,**k:str(output))
    w.export_range();wait(app,lambda:not w.jobs and not w.busy)
    assert len(list(output.glob('*.exr')))==2
    frame=Source.open(str(output/'frame.000001.exr'));pixels=Decoder().get(frame,1)
    assert pixels.data.shape==(36,64,4)
    w.dirty=False;w.close();app.processEvents()


def test_high_bit_depth_video_preserves_samples(tmp_path):
    path=tmp_path/'high16.mkv'
    data=np.empty((36,64,3),np.uint16);data[:]=[10001,20002,30003]
    with av.open(str(path),'w') as container:
        stream=container.add_stream('ffv1',rate=24);stream.width=64;stream.height=36;stream.pix_fmt='gbrp16le'
        for n in range(2):
            frame=av.VideoFrame.from_ndarray(data,format='rgb48le')
            for packet in stream.encode(frame):container.mux(packet)
        for packet in stream.encode():container.mux(packet)
    source=Source.open(str(path));decoder=Decoder();actual=decoder.get(source,1).data
    assert source.metadata['component_bits']==16
    np.testing.assert_allclose(actual[0,0],np.array([10001,20002,30003])/65535,atol=2/65535)
    # A sample not on the 8-bit grid must survive instead of being rounded to it.
    assert abs(float(actual[0,0,0])*255-round(float(actual[0,0,0])*255))>.05
    decoder.clear()


def test_fractional_fps_clock_preserves_frame_order(app,tmp_path):
    from player.window import PlayerWindow
    for n in range(12):png(tmp_path/f'shot.{1001+n}.png')
    w=PlayerWindow();w.add_files([str(tmp_path/'shot.1001.png')]);wait(app,lambda:not w.busy)
    for f in range(1001,1013):w.renderer.decoder.get(w.layers[0].source,f)
    frames=[];w.frame_presented.connect(lambda f,t,e:frames.append((f,t)))
    w.fps.setValue(23.976);w.repeat.setCurrentText('한 번');w.play(1)
    wait(app,lambda:not w.playing and not w.busy)
    assert [f for f,t in frames]==list(range(1002,1013))
    actual=(len(frames)-1)/(frames[-1][1]-frames[0][1])
    assert 20<actual<28
    w.dirty=False;w.close();app.processEvents()
