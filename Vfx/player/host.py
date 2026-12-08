import ctypes
import json
import math
import os
import time
from ctypes import wintypes
from pathlib import Path

from PySide6.QtCore import QFileSystemWatcher, Qt, QTimer

from .atomic import atomic_json


def same_source(first, second):
    if not first or not second:
        return not first and not second
    return os.path.normcase(os.path.abspath(first)) == os.path.normcase(os.path.abspath(second))


class HostSession:
    poll_ms = 250
    idle_seconds = 300

    def __init__(self, directory, resident=False):
        self.directory = Path(directory)
        self.resident = resident
        self.request_file = self.directory / 'request.json'
        self.request = self.read_request()
        self.request_stamp = self.request_file.stat().st_mtime_ns
        self.source = None
        self.ready = False
        self.active = False
        self.started = False
        self.idle_since = None
        self.ending = False

    def read_request(self):
        return json.loads(self.request_file.read_text(encoding='utf-8-sig'))

    def start(self, window):
        self.window = window
        self.foreground_api = None
        self.handoff_deadline = 0
        self.handoff_timer = QTimer(window)
        self.handoff_timer.setInterval(25)
        self.handoff_timer.timeout.connect(self.finish_foreground_handoff)
        self.timer = QTimer(window)
        self.timer.setInterval(self.poll_ms)
        self.timer.timeout.connect(self.poll)
        if self.resident:
            self.files = QFileSystemWatcher([str(self.directory)], window)
            self.files.directoryChanged.connect(lambda _: self.poll())
        window.frame_presented.connect(self.on_frame)
        if self.resident and self.request.get('standby'):
            # 영상 모드가 미리 띄운 대기 프로세스다. 창을 보이지 않고 실제 요청을 기다린다.
            self.active = False
            QTimer.singleShot(0, window.warm_up)
            if self.request.get('source'):
                QTimer.singleShot(0, lambda: self.preload_request(self.request))
        else:
            self.open_request(self.request)
        self.timer.start()
        self.watch_owner(window, self.request.get('ownerPid'))

    def open_request(self, request):
        window = self.window
        self.active = True
        self.ready = False
        self.idle_since = None
        self.handoff_timer.stop()
        window.setAttribute(Qt.WidgetAttribute.WA_ShowWithoutActivating, request.get('activateOnShow') is False)
        self.load(request)
        self.check_ready()

    def preload_request(self, request):
        """대기 중에 영상 모드의 현재 파일·위치를 숨긴 채 열고 그려 둔다. 다음 Tab에서는 창만 보이면 된다."""
        if self.active or self.ending:
            return
        self.load(request)
        self.idle_since = time.monotonic()

    def load(self, request):
        window = self.window
        source = request.get('source')
        reuse = self.started and same_source(self.source, source)
        self.request, self.source = request, source
        self.started = True
        with window.defer_rendering():
            window.resume_host()
            if not reuse:
                self.open_workspace()
            layer = self.video_layer(window)
            position = request.get('positionSeconds', 0)
            if layer and isinstance(position, (float, int)) and math.isfinite(position):
                video = layer.source
                frame = min(video.last, max(video.first, round(position * video.fps) + video.first))
                if frame + layer.offset != window.frame:
                    window.seek(frame + layer.offset)
        if window.layers and not window.busy and window.rendered_serial != window.serial:
            window.request_render()

    def open_workspace(self):
        window = self.window
        window.reset_host_workspace()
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

    def video_layer(self, window):
        return next((layer for layer in window.layers
                     if layer.source.kind == 'video' and same_source(self.source, layer.source.path)), None)

    def on_frame(self, *_):
        self.check_ready()
        if self.resident and not self.active and not self.ending:
            # 대기 중에 미리 그린 프레임이 나왔으면 창도 보이지 않게 한 번 띄워 둔다(첫 표시 비용을 미리 치름).
            self.window.prime_window()

    def check_ready(self):
        window = self.window
        if (self.active and not self.ready and
                (not window.layers or window.rendered_serial == window.serial or
                 (not window.busy and getattr(window, 'last_error', None)))):
            self.write_ready()

    def write_ready(self):
        self.window.reveal()
        atomic_json(self.directory / 'ready.json', {'pid': os.getpid(), 'requestId': self.request.get('requestId')})
        self.ready = True

    def poll(self):
        if self.ending:
            return
        if self.resident and (self.directory / 'shutdown.json').exists():
            self.shutdown()
        elif self.active:
            self.check_ready()
        elif self.resident:
            if self.idle_since is not None and time.monotonic() - self.idle_since >= self.idle_seconds:
                # 오래 쓰지 않으면 캐시만 비우고 대기 상태로 남는다. 다음 Tab에서 프로그램을 새로 띄우지 않는다.
                if not self.window.release_host_caches():
                    return
                self.idle_since = None
            try:
                stamp = self.request_file.stat().st_mtime_ns
                if stamp == self.request_stamp:
                    return
                request = self.read_request()
            except (OSError, ValueError):
                return
            self.request_stamp = stamp
            if request.get('requestId') and request['requestId'] != self.request.get('requestId'):
                if request.get('standby'):
                    self.preload_request(request)
                else:
                    self.open_request(request)

    def suspend(self, action):
        self.active = False
        self.idle_since = time.monotonic()
        restore_foreground = action == 'video' and self.grant_owner_foreground()
        if restore_foreground:
            self.handoff_deadline = time.monotonic() + 1.2
            self.handoff_timer.start()
        else:
            self.window.hide()
        self.save_return(self.window, action, restore_foreground)
        self.save_workspace(self.window)
        if action == 'close':
            self.shutdown()

    def grant_owner_foreground(self):
        pid = self.request.get('ownerPid')
        if os.name != 'nt' or not isinstance(pid, int) or not 0 < pid < 0xFFFFFFFF or not self.window.isVisible():
            return False
        if self.foreground_api is None:
            user = ctypes.WinDLL('user32')
            user.GetForegroundWindow.restype = wintypes.HWND
            user.AllowSetForegroundWindow.argtypes = [wintypes.DWORD]
            user.AllowSetForegroundWindow.restype = wintypes.BOOL
            self.foreground_api = user
        if self.foreground_api.GetForegroundWindow() != int(self.window.winId()):
            return False
        return bool(self.foreground_api.AllowSetForegroundWindow(pid))

    def finish_foreground_handoff(self):
        if (time.monotonic() < self.handoff_deadline and
                self.foreground_api.GetForegroundWindow() == int(self.window.winId())):
            return
        self.handoff_timer.stop()
        self.window.hide()

    def owner_ended(self):
        if self.resident:
            self.shutdown()
        else:
            self.window.return_to_video()

    def shutdown(self):
        self.ending = True
        self.handoff_timer.stop()
        self.timer.stop()
        if self.active:
            self.save_workspace(self.window)
        self.window.shutdown_host()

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
                QTimer.singleShot(0, self.owner_ended)
            return
        timer = QTimer(window)

        def poll():
            if kernel.WaitForSingleObject(handle, 0) == 0:
                timer.stop()
                self.owner_ended()

        timer.timeout.connect(poll)
        timer.destroyed.connect(lambda: kernel.CloseHandle(handle))
        timer.start(1000)

    def save(self, window):
        self.save_workspace(window)
        self.save_return(window, 'video')

    def save_workspace(self, window):
        try:
            atomic_json(self.directory / 'workspace.json', {
                'source': self.source, 'workspace': window.project_state(),
                'project': str(window.project_path) if window.project_path else None, 'dirty': window.dirty,
            })
        except OSError as exc:
            window.statusBar().showMessage(f'VFX 구성을 임시 저장할 수 없습니다: {exc}')

    def save_return(self, window, action, restore_foreground=False):
        position = None
        layer = self.video_layer(window)
        if layer:
            source = layer.source
            frame = min(source.last, max(source.first, window.frame - layer.offset))
            position = (frame - source.first) / source.fps
        try:
            atomic_json(self.directory / 'return.json', {
                'requestId': self.request.get('requestId'), 'action': action,
                'source': self.source, 'positionSeconds': position,
                'restoreForeground': restore_foreground,
            })
        except OSError as exc:
            if self.resident:
                self.shutdown()
            window.statusBar().showMessage(f'영상 모드에 위치를 전달할 수 없습니다: {exc}')
