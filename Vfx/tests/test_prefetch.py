import time
from pathlib import Path

import numpy as np

from player.media import Decoder, Pixels, Source
from player.prefetch import Prefetcher, frame_bytes, upcoming_frames


SAMPLE = Path(__file__).resolve().parents[2] / 'Sample.mp4'


def test_upcoming_frames_follow_playback_rules():
    assert upcoming_frames(3, 1, 1, 5, '반복', 4) == [4, 5, 1, 2]
    assert upcoming_frames(2, -1, 1, 5, '반복', 3) == [1, 5, 4]
    assert upcoming_frames(4, 1, 1, 5, '핑퐁', 4) == [5, 4, 3, 2]
    assert upcoming_frames(4, 1, 1, 5, '한 번', 4) == [5]
    assert upcoming_frames(1, 1, 3, 2, '반복', 4) == []


def test_integer_pixels_keep_float_values_and_smaller_cache():
    raw = np.array([[[0, 128, 255]]], np.uint8)
    pixels = Pixels(raw, ['R', 'G', 'B'], False, peak=255)
    assert pixels.nbytes == 3
    np.testing.assert_array_equal(pixels.data, raw.astype(np.float32) / 255)
    half = Pixels(np.array([[[.1, 2, -3]]], np.float16), ['R', 'G', 'B'], True)
    assert half.data.dtype == np.float32
    np.testing.assert_array_equal(half.data, half.raw.astype(np.float32))


def test_video_frames_are_cached_as_integers():
    # Sample.mp4는 yuv420p라 YUV 평면 그대로 보관한다(RGB의 절반 크기). raw는 읽을 때 RGB로 바꾼다.
    source = Source.open(str(SAMPLE))
    decoder = Decoder()
    pixels = decoder.get(source, source.first)
    assert pixels.raw.dtype in (np.uint8, np.uint16)
    assert pixels.peak in (255, 65535)
    assert pixels.yuv is not None and pixels.nbytes == source.width * source.height * 3 // 2
    assert pixels.raw.shape == (source.height, source.width, 3)
    assert decoder.bytes == pixels.nbytes
    assert frame_bytes(source) == pixels.nbytes


def test_trim_evicts_shown_frames_before_protected_upcoming_frames():
    decoder = Decoder(limit_mb=1)
    for index in range(4):
        key = ('clip', index, 0, 1, 1)
        decoder.cache[key] = Pixels(np.zeros(100, np.uint8), ['R'], False, key=key)
        decoder.bytes += 100
    decoder.protected = frozenset({('clip', 0, 0), ('clip', 1, 0)})
    decoder.cache.move_to_end(('clip', 0, 0, 1, 1))
    decoder.trim(200)
    assert [key[1] for key in decoder.cache] == [1, 0]
    assert decoder.bytes == 200


def test_prefetcher_decodes_upcoming_video_frames():
    source = Source.open(str(SAMPLE))
    decoder = Decoder()
    prefetcher = Prefetcher(decoder, workers=2)
    try:
        frames = list(range(source.first + 1, source.first + 6))
        assert prefetcher.request([(source, 0, frames)])
        deadline = time.monotonic() + 20
        while prefetcher.busy() and time.monotonic() < deadline:
            time.sleep(.01)
        assert all(decoder.cached(source, frame) for frame in frames)
        hits = decoder.hits
        decoder.get(source, frames[0])
        assert decoder.hits == hits + 1
    finally:
        prefetcher.close()
