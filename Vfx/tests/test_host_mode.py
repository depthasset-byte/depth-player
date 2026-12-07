import json
import os
from pathlib import Path
import time

from PySide6.QtCore import Qt
from PySide6.QtTest import QTest
from PySide6.QtWidgets import QApplication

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
