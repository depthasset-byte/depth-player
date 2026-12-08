import json
import os
from pathlib import Path
import time

import pytest
from PySide6.QtCore import Qt
from PySide6.QtTest import QTest
from PySide6.QtWidgets import QApplication

from player.atomic import atomic_json
from player.host import HostSession
from player.window import PlayerWindow


SAMPLE = Path(__file__).resolve().parents[2] / 'Sample.mp4'


def wait(app, check):
    deadline = time.monotonic() + 10
    while not check() and time.monotonic() < deadline:
        app.processEvents()
        time.sleep(.01)
    assert check()


def test_switch_saves_frame_and_restores_workspace(tmp_path, monkeypatch):
    monkeypatch.setenv('QT_QPA_PLATFORM', 'offscreen')
    monkeypatch.setenv('DEPTH_PLAYER_GPU', '0')
    app = QApplication.instance() or QApplication([])
    app.setQuitOnLastWindowClosed(False)
    request = {'source': str(SAMPLE), 'positionSeconds': .5, 'ownerPid': os.getpid()}
    (tmp_path / 'request.json').write_text(json.dumps(request), encoding='utf-8')
    session = HostSession(tmp_path)
    window = PlayerWindow(session)
    window.show()
    window.activateWindow()
    session.start(window)
    wait(app, lambda: (tmp_path / 'ready.json').is_file() and not window.busy)
    source = window.layers[0].source
    first_frame = source.first + round(.5 * source.fps)
    assert window.frame == first_frame
    window.viewer.setFocus()
    QTest.keyClick(window.viewer, Qt.Key.Key_Right)
    wait(app, lambda: window.frame == first_frame + 1 and not window.busy)
    window.compare.setCurrentText('가로 와이프')
    window.wipe_y_slider.setValue(35)
    QTest.keyClick(window.viewer, Qt.Key.Key_Tab)
    wait(app, lambda: not window.isVisible())
    returned = json.loads((tmp_path / 'return.json').read_text(encoding='utf-8'))
    assert returned['positionSeconds'] == (first_frame + 1 - source.first) / source.fps
    request['positionSeconds'] = returned['positionSeconds']
    (tmp_path / 'request.json').write_text(json.dumps(request), encoding='utf-8')
    new_session = HostSession(tmp_path)
    restored = PlayerWindow(new_session)
    restored.show()
    new_session.start(restored)
    wait(app, lambda: new_session.ready and not restored.busy)
    assert restored.frame == first_frame + 1
    assert restored.view.compare == '가로 와이프'
    assert restored.view.wipe_y == .35
    QTest.mouseClick(restored.mode_checkbox, Qt.MouseButton.LeftButton)
    wait(app, lambda: not restored.isVisible())


def test_resident_host_reuses_rendered_frame_and_closes(tmp_path, monkeypatch):
    monkeypatch.setenv('QT_QPA_PLATFORM', 'offscreen')
    monkeypatch.setenv('DEPTH_PLAYER_GPU', '0')
    app = QApplication.instance() or QApplication([])
    app.setQuitOnLastWindowClosed(False)
    request_file = tmp_path / 'request.json'
    request = {'source': str(SAMPLE), 'positionSeconds': .5, 'ownerPid': os.getpid(), 'requestId': 'first'}
    atomic_json(request_file, request)
    session = HostSession(tmp_path, resident=True)
    window = PlayerWindow(session)
    session.start(window)
    wait(app, lambda: session.ready)
    assert window.isVisible()
    image = window.last_display
    serial = window.rendered_serial
    window.activateWindow()
    QTest.keyClick(window.viewer, Qt.Key.Key_Tab)
    wait(app, lambda: not window.isVisible())
    returned = json.loads((tmp_path / 'return.json').read_text(encoding='utf-8'))
    assert returned['requestId'] == 'first'
    assert returned['action'] == 'video'

    atomic_json(request_file, {**request, 'requestId': 'second'})
    wait(app, lambda: session.ready and window.isVisible())
    assert window.last_display is image
    assert window.rendered_serial == serial
    assert json.loads((tmp_path / 'ready.json').read_text(encoding='utf-8'))['requestId'] == 'second'

    window.mode_checkbox.click()
    assert not window.isVisible()
    atomic_json(request_file, {**request, 'requestId': 'third', 'positionSeconds': .65})
    wait(app, lambda: session.ready and window.isVisible())
    assert window.rendered_serial > serial
    assert window.last_display is not image
    window.close()
    wait(app, lambda: session.ending and not window.isVisible())
    returned = json.loads((tmp_path / 'return.json').read_text(encoding='utf-8'))
    assert returned['requestId'] == 'third'
    assert returned['action'] == 'close'


def test_resident_host_clears_layers_for_changed_source(tmp_path, monkeypatch):
    monkeypatch.setenv('QT_QPA_PLATFORM', 'offscreen')
    monkeypatch.setenv('DEPTH_PLAYER_GPU', '0')
    app = QApplication.instance() or QApplication([])
    app.setQuitOnLastWindowClosed(False)
    request_file = tmp_path / 'request.json'
    request = {'source': str(SAMPLE), 'positionSeconds': 0, 'ownerPid': os.getpid(), 'requestId': 'first'}
    atomic_json(request_file, request)
    session = HostSession(tmp_path, resident=True)
    window = PlayerWindow(session)
    session.start(window)
    wait(app, lambda: session.ready)
    assert window.layers and window.last_display is not None
    window.mode_checkbox.click()
    atomic_json(request_file, {**request, 'requestId': 'empty', 'source': None})
    wait(app, lambda: session.ready and window.isVisible())
    assert not window.layers and window.last_display is None
    atomic_json(tmp_path / 'shutdown.json', {'ownerPid': os.getpid()})
    wait(app, lambda: session.ending and not window.isVisible())


@pytest.mark.skipif(os.name != 'nt', reason='Windows 전경 창 인계')
def test_return_keeps_vfx_visible_until_foreground_moves(tmp_path, monkeypatch):
    monkeypatch.setenv('QT_QPA_PLATFORM', 'offscreen')
    monkeypatch.setenv('DEPTH_PLAYER_GPU', '0')
    app = QApplication.instance() or QApplication([])
    app.setQuitOnLastWindowClosed(False)
    request = {'source': None, 'ownerPid': os.getpid(), 'requestId': 'handoff'}
    atomic_json(tmp_path / 'request.json', request)
    session = HostSession(tmp_path, resident=True)
    window = PlayerWindow(session)
    session.start(window)
    granted = []

    class ForegroundApi:
        current = int(window.winId())

        def GetForegroundWindow(self):
            return self.current

        def AllowSetForegroundWindow(self, pid):
            granted.append((pid, window.isVisible()))
            return True

    api = session.foreground_api = ForegroundApi()
    window.mode_checkbox.click()
    returned = json.loads((tmp_path / 'return.json').read_text(encoding='utf-8'))
    assert granted == [(os.getpid(), True)]
    assert returned['restoreForeground'] is True
    assert window.isVisible()
    api.current = 0
    wait(app, lambda: not window.isVisible())
    session.shutdown()


def test_standby_host_waits_hidden_then_opens_request(tmp_path, monkeypatch):
    monkeypatch.setenv('QT_QPA_PLATFORM', 'offscreen')
    monkeypatch.setenv('DEPTH_PLAYER_GPU', '0')
    app = QApplication.instance() or QApplication([])
    app.setQuitOnLastWindowClosed(False)
    request_file = tmp_path / 'request.json'
    atomic_json(request_file, {'requestId': '', 'standby': True, 'source': None, 'ownerPid': os.getpid()})
    session = HostSession(tmp_path, resident=True)
    window = PlayerWindow(session)
    session.start(window)
    for _ in range(20):
        app.processEvents()
        time.sleep(.01)
    assert not window.isVisible() and not session.active
    assert not (tmp_path / 'ready.json').exists()
    request = {'source': str(SAMPLE), 'positionSeconds': .5, 'ownerPid': os.getpid(), 'requestId': 'real'}
    atomic_json(request_file, request)
    wait(app, lambda: session.ready and window.isVisible() and not window.busy)
    assert json.loads((tmp_path / 'ready.json').read_text(encoding='utf-8'))['requestId'] == 'real'
    assert window.layers and window.last_display is not None
    atomic_json(tmp_path / 'shutdown.json', {'ownerPid': os.getpid()})
    wait(app, lambda: session.ending and not window.isVisible())


def test_idle_resident_host_releases_caches_and_stays(tmp_path, monkeypatch):
    monkeypatch.setenv('QT_QPA_PLATFORM', 'offscreen')
    monkeypatch.setenv('DEPTH_PLAYER_GPU', '0')
    app = QApplication.instance() or QApplication([])
    app.setQuitOnLastWindowClosed(False)
    request_file = tmp_path / 'request.json'
    request = {'source': str(SAMPLE), 'positionSeconds': 0, 'ownerPid': os.getpid(), 'requestId': 'first'}
    atomic_json(request_file, request)
    session = HostSession(tmp_path, resident=True)
    window = PlayerWindow(session)
    session.start(window)
    wait(app, lambda: session.ready and not window.busy)
    window.mode_checkbox.click()
    wait(app, lambda: not window.isVisible())
    assert window.renderer.decoder.bytes > 0
    session.idle_since = time.monotonic() - session.idle_seconds - 1
    session.poll()
    assert not session.ending and session.idle_since is None
    assert window.renderer.decoder.bytes == 0
    atomic_json(request_file, {**request, 'requestId': 'second'})
    wait(app, lambda: session.ready and window.isVisible() and not window.busy)
    assert window.last_display is not None
    atomic_json(tmp_path / 'shutdown.json', {'ownerPid': os.getpid()})
    wait(app, lambda: session.ending and not window.isVisible())


def test_standby_preloads_source_hidden_and_shows_rendered_frame(tmp_path, monkeypatch):
    # 영상 모드가 일시정지할 때 보내는 standby 요청: 현재 파일·위치를 숨긴 채 열고 그려 둔다.
    monkeypatch.setenv('QT_QPA_PLATFORM', 'offscreen')
    monkeypatch.setenv('DEPTH_PLAYER_GPU', '0')
    app = QApplication.instance() or QApplication([])
    app.setQuitOnLastWindowClosed(False)
    request_file = tmp_path / 'request.json'
    standby = {'requestId': 'standby-1', 'standby': True, 'source': str(SAMPLE), 'positionSeconds': .5,
               'ownerPid': os.getpid(), 'activateOnShow': False}
    atomic_json(request_file, standby)
    session = HostSession(tmp_path, resident=True)
    window = PlayerWindow(session)
    session.start(window)
    wait(app, lambda: window.layers and window.rendered_serial == window.serial and not window.busy)
    assert not window.isVisible() and not session.active
    assert not (tmp_path / 'ready.json').exists()
    source = window.layers[0].source
    assert window.frame == source.first + round(.5 * source.fps)

    # 위치가 바뀐 standby 요청은 숨긴 채 그 프레임으로 다시 그린다.
    atomic_json(request_file, {**standby, 'requestId': 'standby-2', 'positionSeconds': .75})
    moved = source.first + round(.75 * source.fps)
    wait(app, lambda: window.frame == moved and window.rendered_serial == window.serial and not window.busy)
    assert not window.isVisible()
    serial = window.rendered_serial

    # 실제 Tab 요청이 같은 파일·위치면 다시 그리지 않고 창만 보인다.
    atomic_json(request_file, {**standby, 'requestId': 'real', 'standby': False, 'positionSeconds': .75,
                               'activateOnShow': True})
    wait(app, lambda: session.ready and window.isVisible())
    assert window.rendered_serial == serial
    assert json.loads((tmp_path / 'ready.json').read_text(encoding='utf-8'))['requestId'] == 'real'
    atomic_json(tmp_path / 'shutdown.json', {'ownerPid': os.getpid()})
    wait(app, lambda: session.ending and not window.isVisible())
