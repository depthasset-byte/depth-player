import ctypes
import json
import math
import os
from ctypes import wintypes
from pathlib import Path

from PySide6.QtCore import QTimer

from .atomic import atomic_json


def same_source(first, second):
    if not first or not second:
        return not first and not second
    return os.path.normcase(os.path.abspath(first)) == os.path.normcase(os.path.abspath(second))


class HostSession:
    def __init__(self, directory):
        self.directory = Path(directory)
        self.request = json.loads((self.directory / 'request.json').read_text(encoding='utf-8-sig'))
        self.source = self.request.get('source')
        self.ready = False

    def start(self, window):
        window.host_source = self.source
        restored = False
        snapshot = self.directory / 'workspace.json'
        if snapshot.is_file():
            try:
                stored = json.loads(snapshot.read_text(encoding='utf-8'))
                if same_source(stored['source'], self.source):
                    window.apply_project_state(stored['workspace'])
                    if stored.get('project'):
                        window.project_path = Path(stored['project'])
                    window.dirty = stored.get('dirty', False)
                    restored = True
            except Exception as exc:
                window.statusBar().showMessage(f'이전 VFX 구성을 열 수 없습니다: {exc}')

        if self.source and not restored:
            window.add_files([self.source], report_errors=False)
            window.dirty = False
            window.undo_stack.clear()
        layer = self.video_layer(window)
        position = self.request.get('positionSeconds', 0)
        if layer and isinstance(position, (float, int)) and math.isfinite(position):
            source = layer.source
            frame = min(source.last, max(source.first, round(position * source.fps) + source.first))
            window.seek(frame + layer.offset)
        if window.layers:
            window.frame_presented.connect(lambda *_: self.write_ready())
            self.ready_timer = QTimer(window)
            self.ready_timer.timeout.connect(lambda: self.check_ready(window))
            self.ready_timer.start(100)
        else:
            QTimer.singleShot(0, self.write_ready)
        self.watch_owner(window, self.request.get('ownerPid'))

    def video_layer(self, window):
        return next((layer for layer in window.layers
                     if layer.source.kind == 'video' and same_source(self.source, layer.source.path)), None)

    def check_ready(self, window):
        if getattr(window, 'last_error', None) or window.last_display is not None:
            self.write_ready()

    def write_ready(self):
        if self.ready:
            return
        atomic_json(self.directory / 'ready.json', {'pid': os.getpid()})
        self.ready = True
        if hasattr(self, 'ready_timer'):
            self.ready_timer.stop()

    def watch_owner(self, window, pid):
        if os.name != 'nt' or not isinstance(pid, int) or pid <= 0:
            return
        kernel = ctypes.WinDLL('kernel32', use_last_error=True)
        kernel.OpenProcess.argtypes = [wintypes.DWORD, wintypes.BOOL, wintypes.DWORD]
        kernel.OpenProcess.restype = wintypes.HANDLE
        kernel.WaitForSingleObject.argtypes = [wintypes.HANDLE, wintypes.DWORD]
        kernel.WaitForSingleObject.restype = wintypes.DWORD
        kernel.CloseHandle.argtypes = [wintypes.HANDLE]
        handle = kernel.OpenProcess(0x00100000, False, pid)
        if not handle:
            if ctypes.get_last_error() == 87:
                QTimer.singleShot(0, window.return_to_video)
            return
        timer = QTimer(window)

        def poll():
            if kernel.WaitForSingleObject(handle, 0) == 0:
                timer.stop()
                window.return_to_video()

        timer.timeout.connect(poll)
        timer.destroyed.connect(lambda: kernel.CloseHandle(handle))
        timer.start(1000)

    def save(self, window):
        try:
            atomic_json(self.directory / 'workspace.json', {
                'source': self.source, 'workspace': window.project_state(),
                'project': str(window.project_path) if window.project_path else None, 'dirty': window.dirty,
            })
            layer = self.video_layer(window)
            if layer:
                source = layer.source
                frame = min(source.last, max(source.first, window.frame - layer.offset))
                atomic_json(self.directory / 'return.json', {
                    'source': self.source, 'positionSeconds': (frame - source.first) / source.fps,
                })
        except OSError as exc:
            window.statusBar().showMessage(f'VFX 구성을 임시 저장할 수 없습니다: {exc}')
