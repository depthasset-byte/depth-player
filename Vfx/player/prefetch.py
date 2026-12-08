"""재생 중 앞으로 보여 줄 원본 프레임을 미리 디코딩한다.

표시(합성·GPU 업로드·화면 갱신)와 디코딩을 겹쳐서 처음 재생하는 바퀴도 캐시를 기다리지 않게 한다.
동영상은 한 소스를 한 작업이 순서대로 읽고(디코더가 하나의 재생 위치를 가지므로),
이미지 시퀀스는 여러 작업이 프레임을 나눠 동시에 읽는다.
"""
from __future__ import annotations

import os
from concurrent.futures import Future, ThreadPoolExecutor

import av

from .media import YUV_FORMATS, Decoder, Source

# 한 번에 미리 읽을 최대 프레임 수. 캐시 한도의 60%를 넘지 않도록 더 줄어든다.
MAX_AHEAD = 48


def frame_bytes(source: Source) -> int:
    """캐시에 들어갈 한 프레임의 대략적인 크기."""
    pixels = max(1, source.width * source.height)
    channels = max(1, len(source.channels) or 3)
    if source.kind == 'video':
        depth = 1 if source.metadata.get('component_bits', 8) <= 8 else 2
        name = source.metadata.get('pixel_format', '')
        if name in YUV_FORMATS and 'A' not in source.channels:
            # YUV 평면 그대로 보관: 밝기 1장 + 색차 2장(가로·세로 줄인 크기)
            fmt = av.VideoFormat(name, source.width, source.height)
            return sum(part.width * part.height for part in fmt.components[:3]) * depth
    else:
        depth = source.sample_bytes
    return pixels * channels * depth


def upcoming_frames(frame: int, direction: int, start: int, end: int, repeat: str, count: int) -> list[int]:
    """재생 타이머(PlayerWindow.tick)와 같은 규칙으로 다음에 보여 줄 프레임을 계산한다."""
    order: list[int] = []
    if end < start or count <= 0:
        return order
    current = frame
    for _ in range(count):
        nxt = current + direction
        if nxt > end or nxt < start:
            if repeat == '한 번':
                break
            if repeat == '핑퐁':
                direction *= -1
                nxt = min(end, max(start, current + direction))
            else:
                nxt = start if direction > 0 else end
        order.append(nxt)
        current = nxt
    return order


class Prefetcher:
    def __init__(self, decoder: Decoder, workers: int | None = None):
        self.decoder = decoder
        self.workers = workers or max(2, min(6, (os.cpu_count() or 4) // 2))
        self.pool = ThreadPoolExecutor(max_workers=self.workers, thread_name_prefix='DepthPlayer-prefetch')
        self.generation = 0
        self.futures: list[Future] = []
        self.closed = False

    def busy(self) -> bool:
        return any(not future.done() for future in self.futures)

    def cancel(self):
        """진행 중인 미리 읽기를 다음 프레임 경계에서 멈춘다."""
        self.generation += 1
        self.decoder.protected = frozenset()

    def request(self, plan: list[tuple[Source, int, list[int]]]) -> bool:
        """plan: (소스, 파트, 원본 프레임 순서) 목록. 이전 요청이 진행 중이면 새로 시작하지 않는다."""
        if self.closed or self.busy() or not plan:
            return False
        generation = self.generation
        # 아직 보여 주지 않은 프레임이 먼저 밀려나 다시 디코딩되는 일을 막는다.
        self.decoder.protected = frozenset(
            (source.filename(frame), frame if source.kind == 'video' else 0, part)
            for source, part, frames in plan for frame in frames)
        futures = []
        for source, part, frames in plan:
            if source.kind == 'video':
                chunks = [frames]
            else:
                chunks = [frames[index::self.workers] for index in range(self.workers)]
            for chunk in chunks:
                if chunk:
                    futures.append(self.pool.submit(self._run, generation, source, part, chunk))
        self.futures = futures
        return bool(futures)

    def _run(self, generation: int, source: Source, part: int, frames: list[int]):
        for frame in frames:
            if self.closed or generation != self.generation:
                return
            if self.decoder.cached(source, frame, part):
                continue
            try:
                self.decoder.get(source, frame, part)
            except Exception:
                # 읽기 오류는 실제 표시 단계에서 같은 메시지로 보고한다.
                return

    def close(self):
        self.closed = True
        self.generation += 1
        self.pool.shutdown(wait=False, cancel_futures=True)
