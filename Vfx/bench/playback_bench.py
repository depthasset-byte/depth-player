"""VFX 모드 재생 속도 측정.

사용법 (Vfx 폴더에서):
    python -B bench/playback_bench.py --out bench-result.json [--clips 1080p_prores 4k_prores 4k_h264] [--loops 2]

시험용 클립이 없으면 PyAV로 만든다(bench/.clips). 창은 offscreen으로 띄우고, 재생을 시작해
바퀴별로 실제 화면에 나간 프레임 수와 초당 프레임, 프레임당 처리 시간을 기록한다.
"""
from __future__ import annotations

import argparse
import json
import os
import statistics
import sys
import time
from pathlib import Path

if '--window' not in sys.argv:
    os.environ.setdefault('QT_QPA_PLATFORM', 'offscreen')
HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE.parent))

import av  # noqa: E402
import numpy as np  # noqa: E402

CLIPS = {
    '1080p_prores': dict(size=(1920, 1080), codec='prores_ks', pix='yuv422p10le', opts={'profile': '3'}, ext='.mov'),
    '4k_prores': dict(size=(3840, 2160), codec='prores_ks', pix='yuv422p10le', opts={'profile': '3'}, ext='.mov'),
    'exr_uhd_half': dict(size=(3840, 2160), codec='exr', pix='half', opts={'compression': 'piz'}, ext='.exr'),
    '4k_h264': dict(size=(3840, 2160), codec='libx264', pix='yuv420p', opts={'crf': '18', 'preset': 'veryfast'}, ext='.mp4'),
}


def make_exr_sequence(name: str, frames: int) -> Path:
    import OpenImageIO as oiio
    w, h = CLIPS[name]['size']
    folder = HERE / '.clips' / f'{name}_{frames}f'
    first = folder / f'plate.{1001:04d}.exr'
    last = folder / f'plate.{1000 + frames:04d}.exr'
    if last.exists():
        return first
    folder.mkdir(parents=True, exist_ok=True)
    yy, xx = np.mgrid[0:h, 0:w].astype(np.float32)
    for i in range(frames):
        data = np.empty((h, w, 3), np.float32)
        data[..., 0] = (xx + i * 17) / w
        data[..., 1] = (yy + i * 9) / h
        data[..., 2] = ((xx + yy) / (w + h) + i * .01) % 1.0
        spec = oiio.ImageSpec(w, h, 3, oiio.HALF)
        spec.attribute('compression', CLIPS[name]['opts']['compression'])
        path = folder / f'plate.{1001 + i:04d}.exr'
        out = oiio.ImageOutput.create(str(path))
        out.open(str(path), spec)
        out.write_image(data)
        out.close()
    return first


def make_clip(name: str, frames: int, fps: int) -> Path:
    spec = CLIPS[name]
    if spec['codec'] == 'exr':
        return make_exr_sequence(name, frames)
    folder = HERE / '.clips'
    folder.mkdir(exist_ok=True)
    path = folder / f'{name}_{frames}f{spec["ext"]}'
    if path.exists():
        return path
    w, h = spec['size']
    rng = np.random.default_rng(7)
    noise = rng.integers(0, 40, (h, w, 3), dtype=np.uint8)
    yy, xx = np.mgrid[0:h, 0:w]
    tmp = path.with_suffix('.part' + spec['ext'])
    with av.open(str(tmp), 'w') as out:
        stream = out.add_stream(spec['codec'], rate=fps)
        stream.width, stream.height, stream.pix_fmt = w, h, spec['pix']
        stream.options = spec['opts']
        for i in range(frames):
            img = np.empty((h, w, 3), np.uint8)
            img[..., 0] = ((xx + i * 17) % 256)
            img[..., 1] = ((yy + i * 9) % 256)
            img[..., 2] = ((xx + yy) // 8 + i * 5) % 256
            img = np.clip(img.astype(np.int16) + noise - 20, 0, 255).astype(np.uint8)
            frame = av.VideoFrame.from_ndarray(img, format='rgb24')
            for packet in stream.encode(frame):
                out.mux(packet)
        for packet in stream.encode():
            out.mux(packet)
    tmp.replace(path)
    return path


def wait(app, predicate, limit=120.0):
    """실제 앱처럼 Qt 이벤트 루프(exec)를 돌리면서 20ms마다 조건을 확인한다."""
    from PySide6.QtCore import QEventLoop, QTimer
    if predicate():
        app.processEvents()
        return
    end = time.monotonic() + limit
    loop = QEventLoop()
    timer = QTimer()
    timer.setInterval(20)
    timed_out = []

    def check():
        if predicate():
            loop.quit()
        elif time.monotonic() > end:
            timed_out.append(True)
            loop.quit()
    timer.timeout.connect(check)
    timer.start()
    loop.exec()
    timer.stop()
    if timed_out:
        raise TimeoutError('대기 시간 초과')
    app.processEvents()


def measure(app, path: Path, loops: int, gpu: bool, cache_mb: int = 0, prefetch: bool = True, fps_override: float = 0) -> dict:
    from player.window import PlayerWindow
    os.environ['DEPTH_PLAYER_GPU'] = '1' if gpu else '0'
    w = PlayerWindow()
    w.resize(1600, 1000)
    from PySide6.QtCore import Qt
    # 실제 창 측정이어도 사용자 작업을 방해하지 않게 포커스 없이 맨 뒤에 띄운다.
    w.setAttribute(Qt.WidgetAttribute.WA_ShowWithoutActivating, True)
    w.show()
    w.lower()
    if cache_mb:
        w.cache_mb.setValue(cache_mb)
    if not prefetch and hasattr(w, 'schedule_prefetch'):
        w.schedule_prefetch = lambda: None
    began = time.perf_counter()
    w.add_files([str(path)])
    wait(app, lambda: w.last_display is not None and not w.busy)
    first_frame_ms = (time.perf_counter() - began) * 1000
    if hasattr(w, 'audio_check'):
        w.audio_check.setChecked(False)
    shown: list[tuple[float, int, float]] = []
    original = w.render_done

    def hooked(job, result):
        original(job, result)
        shown.append((time.perf_counter(), result[1], result[4]))
    w.render_done = hooked
    start, end = w.work_in.value(), w.work_out.value()
    length = end - start + 1
    if fps_override:
        w.fps.setValue(fps_override)
    fps = w.fps.value()
    w.seek(start)
    wait(app, lambda: not w.busy)
    shown.clear()
    t0 = time.perf_counter()
    w.play(1)
    wraps, last = 0, start
    deadline = t0 + loops * length / fps * 20 + 30

    def done():
        nonlocal wraps, last
        if shown and shown[-1][1] < last:
            wraps += 1
        if shown:
            last = shown[-1][1]
        return wraps >= loops or time.perf_counter() > deadline
    # 마지막 바퀴의 끝 프레임까지 모으기 위해 다음 바퀴 첫 프레임이 나오면 멈춘다.
    wait(app, done, limit=deadline - time.perf_counter() + 5)
    w.stop()
    per_loop = []
    current, loop_start_t, loop_frames, render_ms = [], t0, 0, []
    loop_index, prev = 0, start - 1
    for t, frame, seconds in shown:
        if frame < prev and loop_frames:
            per_loop.append({'frames_shown': loop_frames, 'seconds': round(t_last - loop_start_t, 3),
                             'fps': round(loop_frames / max(1e-6, t_last - loop_start_t), 2),
                             'render_ms_median': round(statistics.median(render_ms) * 1000, 1)})
            loop_start_t, loop_frames, render_ms = t_last, 0, []
        loop_frames += 1
        render_ms.append(seconds)
        t_last, prev = t, frame
    d = w.renderer.decoder
    result = {'clip': path.name, 'screen_gl': getattr(w, 'screen_gl', False), 'hits': d.hits, 'decodes': d.misses, 'engine': 'GPU' if w.last_gpu else 'CPU', 'target_fps': fps, 'length': length,
              'first_frame_ms': round(first_frame_ms, 1), 'loops': per_loop,
              'cache_mb': round(d.bytes / 1024 ** 2), 'cache_limit_mb': round(d.limit / 1024 ** 2)}
    w.dirty = False
    wait(app, lambda: not w.busy and not w.pool.activeThreadCount())
    w.close()
    app.processEvents()
    return result


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument('--out', default='bench-result.json')
    parser.add_argument('--clips', nargs='*', default=[name for name in CLIPS if CLIPS[name]['codec'] != 'exr'])
    parser.add_argument('--frames', type=int, default=72)
    parser.add_argument('--loops', type=int, default=2)
    parser.add_argument('--cpu', action='store_true', help='GPU 대신 CPU 경로로 측정')
    parser.add_argument('--cache-mb', type=int, default=0, help='원본 캐시 한도(MB). 0이면 앱 기본값')
    parser.add_argument('--no-prefetch', action='store_true', help='미리 읽기를 끄고 측정')
    parser.add_argument('--window', action='store_true', help='offscreen 대신 실제 창으로 측정(화면 직접 표시 경로)')
    parser.add_argument('--fps', type=float, default=0, help='재생 목표 fps 덮어쓰기(여유 측정용)')
    args = parser.parse_args()
    from PySide6.QtWidgets import QApplication
    if args.window:
        from player import gl
        gl.configure()
    app = QApplication.instance() or QApplication([])
    results = []
    for name in args.clips:
        path = make_clip(name, args.frames, 24)
        result = measure(app, path, args.loops, not args.cpu, args.cache_mb, not args.no_prefetch, args.fps)
        print(json.dumps(result, ensure_ascii=False))
        results.append(result)
    Path(args.out).write_text(json.dumps(results, ensure_ascii=False, indent=2), encoding='utf-8')


if __name__ == '__main__':
    main()
