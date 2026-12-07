import os
os.environ.setdefault('QT_QPA_PLATFORM','offscreen')
import time
import numpy as np
import pytest
import OpenImageIO as oiio

pytestmark=pytest.mark.skipif(os.environ.get('DEPTH_PLAYER_TEST_GPU')!='1',reason='GPU 대기열 검증 전용')


def wait(app,predicate):
    limit=time.monotonic()+20
    while not predicate():
        app.processEvents();time.sleep(.005)
        if time.monotonic()>limit:raise AssertionError('GPU UI 완료 시간 초과')
    app.processEvents()


def test_gpu_gui_cache_pixel_and_cpu_fallback(tmp_path,monkeypatch):
    monkeypatch.setenv('DEPTH_PLAYER_GPU','1')
    from PySide6.QtWidgets import QApplication
    from player.window import PlayerWindow
    app=QApplication.instance() or QApplication([])
    for n in range(3):
        path=tmp_path/f'shot.{1001+n}.exr'
        spec=oiio.ImageSpec(64,36,4,oiio.FLOAT)
        data=np.full((36,64,4),.3+n*.1,np.float32);data[...,3]=1
        out=oiio.ImageOutput.create(str(path));assert out.open(str(path),spec);assert out.write_image(data);out.close()
    w=PlayerWindow();w.show();w.add_files([str(tmp_path/'shot.1001.exr')])
    wait(app,lambda:not w.busy)
    assert w.last_gpu is not None and not w.gpu_error
    w.pixel_probe(2,3);assert 'GPU' in w.pixel_label.text()
    w.preload();wait(app,lambda:not w.jobs and not w.busy)
    assert w.last_gpu is not None
    w.props['scale'].setValue(.5);wait(app,lambda:not w.busy)
    assert w.last_gpu is None and w.last_image is not None
    assert '리샘플링' in w.engine_label.text()
    w.props['scale'].setValue(1);wait(app,lambda:not w.busy)
    assert w.last_gpu is not None
    w.engine_choice.setCurrentIndex(1);wait(app,lambda:not w.busy)
    assert w.last_gpu is None
    w.dirty=False;w.close();app.processEvents()
