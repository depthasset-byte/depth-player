"""VFX 프로세스의 첫 전환 시간 측정: 새로 시작(cold), 미리 띄운 대기 프로세스(standby), 현재 파일까지 미리 연 대기(preload).

C# 영상 모드가 하는 일(request.json 쓰기 → 프로세스 시작 → ready.json 대기)을 그대로 흉내 낸다.
사용법 (Vfx 폴더): python -B bench/switch_bench.py <영상 파일> [--runs 3] [--exe DepthPlayerVfx.exe]
창이 사용자 화면에 뜨지 않도록 QT_QPA_PLATFORM=offscreen으로 실행한다.
"""
from __future__ import annotations

import argparse
import json
import os
import statistics
import subprocess
import sys
import tempfile
import time
import uuid
from pathlib import Path

HERE = Path(__file__).resolve().parent


def write(path: Path, value: dict):
    tmp = path.with_suffix('.tmp')
    tmp.write_text(json.dumps(value), encoding='utf-8')
    os.replace(tmp, path)


def wait_ready(folder: Path, request_id: str, process: subprocess.Popen, limit=60.0) -> float:
    end = time.perf_counter() + limit
    ready = folder / 'ready.json'
    while time.perf_counter() < end:
        if process.poll() is not None:
            raise RuntimeError(f'VFX 프로세스가 종료됨: {process.returncode}')
        try:
            if json.loads(ready.read_text(encoding='utf-8')).get('requestId') == request_id:
                return time.perf_counter()
        except (OSError, ValueError):
            pass
        time.sleep(.01)
    raise TimeoutError('ready.json 대기 시간 초과')


def command(args, folder: Path) -> list[str]:
    if args.exe:
        return [args.exe, '--host-session', str(folder), '--resident']
    return [sys.executable, '-B', str(HERE.parent / 'main.py'), '--host-session', str(folder), '--resident']


def run_once(args, mode: str) -> float:
    folder = Path(tempfile.mkdtemp(prefix='vfx-switch-'))
    env = {**os.environ, 'DEPTH_PLAYER_SHOW_BEHIND': '1'} if args.window else {**os.environ, 'QT_QPA_PLATFORM': 'offscreen'}
    real = {'requestId': uuid.uuid4().hex, 'source': str(Path(args.video).resolve()), 'positionSeconds': 0.5,
            'ownerPid': os.getpid(), 'activateOnShow': False}
    if mode != 'cold':
        # standby: 1.1.4처럼 프로세스만 미리 띄움. preload: 현재 파일·위치까지 숨긴 채 미리 열어 둠.
        preload = mode == 'preload'
        write(folder / 'request.json', {'requestId': 'standby-' + uuid.uuid4().hex, 'standby': True,
                                        'source': real['source'] if preload else None,
                                        'positionSeconds': real['positionSeconds'] if preload else 0,
                                        'ownerPid': os.getpid(), 'activateOnShow': False})
        process = subprocess.Popen(command(args, folder), env=env, cwd=HERE.parent)
        time.sleep(args.standby_wait)  # 사용자가 영상을 보다가 Tab을 누르기까지의 시간
        assert process.poll() is None, '대기 프로세스가 종료됨'
        assert not (folder / 'ready.json').exists(), '대기 중에 ready.json이 생김'
        began = time.perf_counter()
        write(folder / 'request.json', real)
    else:
        write(folder / 'request.json', real)
        began = time.perf_counter()
        process = subprocess.Popen(command(args, folder), env=env, cwd=HERE.parent)
    try:
        return (wait_ready(folder, real['requestId'], process) - began) * 1000
    finally:
        write(folder / 'shutdown.json', {'ownerPid': os.getpid()})
        try:
            process.wait(10)
        except subprocess.TimeoutExpired:
            process.kill()


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument('video')
    parser.add_argument('--runs', type=int, default=3)
    parser.add_argument('--exe', default='')
    parser.add_argument('--standby-wait', type=float, default=8.0)
    parser.add_argument('--window', action='store_true', help='offscreen 대신 실제 창(화면 직접 표시 포함)')
    parser.add_argument('--modes', nargs='*', default=['cold', 'standby', 'preload'])
    args = parser.parse_args()
    result = {}
    for mode in args.modes:
        values = [run_once(args, mode) for _ in range(args.runs)]
        result[mode] = {'median_ms': round(statistics.median(values)), 'runs_ms': [round(v) for v in values]}
        print(mode, result[mode], flush=True)
    print(json.dumps(result, ensure_ascii=False))


if __name__ == '__main__':
    main()
