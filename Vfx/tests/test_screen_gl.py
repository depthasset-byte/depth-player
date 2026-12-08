"""화면 직접 표시(공유 OpenGL 텍스처) 검증. 실제 창이 필요해 DEPTH_PLAYER_TEST_GPU=1일 때 별도 프로세스로 실행한다."""
import json
import os
import subprocess
import sys
import textwrap
from pathlib import Path

import pytest

pytestmark = pytest.mark.skipif(os.environ.get('DEPTH_PLAYER_TEST_GPU') != '1' or os.name != 'nt',
                                reason='GPU·실제 창 검증 전용')

HERE = Path(__file__).resolve().parent
SAMPLE = HERE.parents[1] / 'Sample.mp4'

SCRIPT = textwrap.dedent('''
    import ctypes, json, sys, time
    import numpy as np

    def print_window(hwnd):
        # 다른 창에 가려져 있어도 창 내용(OpenGL 포함)을 읽는다: PrintWindow(PW_RENDERFULLCONTENT).
        user, gdi = ctypes.windll.user32, ctypes.windll.gdi32
        rect = (ctypes.c_long * 4)()
        user.GetWindowRect(hwnd, rect)
        client = (ctypes.c_long * 4)(); user.GetClientRect(hwnd, client)
        width, height = client[2], client[3]
        screen = user.GetDC(hwnd)
        memory = gdi.CreateCompatibleDC(screen)
        bitmap = gdi.CreateCompatibleBitmap(screen, width, height)
        gdi.SelectObject(memory, bitmap)
        user.PrintWindow(hwnd, memory, 3)  # PW_CLIENTONLY | PW_RENDERFULLCONTENT
        header = (ctypes.c_uint32 * 10)(40, width, (-height) & 0xffffffff, 1 | (32 << 16), 0, 0, 0, 0, 0, 0)
        buffer = (ctypes.c_ubyte * (width * height * 4))()
        gdi.GetDIBits(memory, bitmap, 0, height, buffer, header, 0)
        gdi.DeleteObject(bitmap); gdi.DeleteDC(memory); user.ReleaseDC(hwnd, screen)
        return np.frombuffer(buffer, np.uint8).reshape(height, width, 4)[..., 2::-1].astype(float)
    sys.path.insert(0, sys.argv[1])
    from player import gl
    gl.configure()
    from PySide6.QtWidgets import QApplication
    app = QApplication([])
    from player.window import PlayerWindow, GpuDisplay
    def wait(check, limit=20):
        end = time.monotonic() + limit
        while not check() and time.monotonic() < end:
            app.processEvents(); time.sleep(.01)
        return check()
    w = PlayerWindow()
    from PySide6.QtCore import Qt
    # 사용자 작업을 방해하지 않게 포커스 없이 띄우고 맨 뒤로 보낸다. 가려진 창은 PrintWindow로 읽는다.
    w.setAttribute(Qt.WidgetAttribute.WA_ShowWithoutActivating, True)
    w.resize(1100, 760); w.show(); w.lower()
    w.add_files([sys.argv[2]], report_errors=False)
    ok = wait(lambda: w.last_display is not None and not w.busy)
    result = {'rendered': ok, 'screen_gl': w.screen_gl, 'gpu_display': isinstance(w.last_display, GpuDisplay),
              'gpu_error': w.gpu_error}
    rgb = w.display_pixels()
    layers, view = list(w.layers), w.view
    expected = w.renderer.display(w.renderer.compose(layers, w.frame, view), view)
    result['read_shape'] = list(rgb.shape)
    result['max_difference'] = int(np.abs(rgb.astype(int) - expected.astype(int)).max())
    # 화면에 실제로 그려졌는지: 뷰포트 가운데 색이 표시 결과의 가운데 색과 비슷해야 한다.
    for _ in range(5):
        app.processEvents(); time.sleep(.02)
    port = w.viewer.viewport()
    area = w.viewer.viewportTransform().mapRect(w.viewer.frame_rect)
    # 화면 가운데 40×40 영역 평균과, 표시 결과의 같은 영역 평균을 비교한다(축소 보간 차이를 줄이려고 평균).
    cx, cy = port.width() // 2, port.height() // 2
    ix0 = int((cx - 20 - area.left()) / area.width() * rgb.shape[1]); ix1 = int((cx + 20 - area.left()) / area.width() * rgb.shape[1])
    iy0 = int((cy - 20 - area.top()) / area.height() * rgb.shape[0]); iy1 = int((cy + 20 - area.top()) / area.height() * rgb.shape[0])
    want = rgb[iy0:iy1, ix0:ix1].reshape(-1, 3).mean(0)
    best = 999
    for _ in range(40):
        app.processEvents(); time.sleep(.05)
        image = print_window(int(w.winId()))
        ratio = w.devicePixelRatioF()
        offset = port.mapTo(w, port.rect().topLeft())
        x0, y0 = round((offset.x() + cx - 20) * ratio), round((offset.y() + cy - 20) * ratio)
        got = image[y0:y0 + round(40 * ratio), x0:x0 + round(40 * ratio)].reshape(-1, 3).mean(0)
        best = min(best, float(np.abs(got - want).max()))
        if best <= 4:
            break
    result['screen_difference'] = best
    # 다음 프레임으로 넘겨도 계속 GPU 화면 경로로 그린다.
    first = w.frame
    w.seek(first + 1)
    result['next_frame'] = wait(lambda: w.frame == first + 1 and not w.busy and w.rendered_serial == w.serial) \\
        and isinstance(w.last_display, GpuDisplay)
    w.dirty = False
    w.close()
    print('RESULT' + json.dumps(result))
''')


def test_screen_gl_draws_shared_texture(tmp_path):
    script = tmp_path / 'screen_gl.py'
    script.write_text(SCRIPT, encoding='utf-8')
    env = {key: value for key, value in os.environ.items() if key != 'QT_QPA_PLATFORM'}
    env['DEPTH_PLAYER_GPU'] = '1'
    run = subprocess.run([sys.executable, '-B', str(script), str(HERE.parent), str(SAMPLE)],
                         capture_output=True, text=True, encoding='utf-8', timeout=120, env=env)
    lines = [line for line in run.stdout.splitlines() if line.startswith('RESULT')]
    assert lines, run.stdout + run.stderr
    result = json.loads(lines[-1][6:])
    assert result['rendered'] and result['screen_gl'] and result['gpu_display'], result
    assert not result['gpu_error'], result
    assert result['max_difference'] <= 3, result
    assert result['screen_difference'] <= 6, result
    assert result['next_frame'], result
