from __future__ import annotations

import math
import re
import threading
from collections import OrderedDict
from dataclasses import dataclass, field
from pathlib import Path

import av
import numpy as np
import OpenImageIO as oiio
from av.video.reformatter import ColorRange, ColorTrc, Colorspace

VIDEO = {'.mov', '.mp4', '.mkv', '.avi', '.mxf', '.webm', '.m4v'}
IMAGES = {'.exr', '.dpx', '.cin', '.hdr', '.tif', '.tiff', '.png', '.jpg', '.jpeg', '.tga', '.bmp', '.sgi', '.pic', '.webp'}


def sequence_pattern(path: Path) -> tuple[re.Pattern[str], int] | None:
    match = re.fullmatch(r'(.*?)(-?\d+)(\.[^.]+)', path.name)
    if match is None:
        return None
    prefix, digits, suffix = match.groups()
    if digits.startswith('-') and prefix and prefix[-1] not in '._- ':
        # A hyphen directly after a shot name is normally a separator.
        prefix += '-'
        digits = digits[1:]
    pattern = re.compile(re.escape(prefix) + r'(-?\d+)' + re.escape(suffix), re.IGNORECASE)
    return pattern, len(digits.lstrip('-'))


def scan_sequence(path: Path) -> dict[int, str]:
    spec = sequence_pattern(path)
    if spec is None:
        return {}
    pattern, padding = spec
    frames = {}
    for child in sorted(path.parent.iterdir(), key=lambda item: (item.name.casefold(), item.name)):
        match = pattern.fullmatch(child.name)
        if match and len(match[1].lstrip('-')) == padding and child.is_file():
            frames[int(match[1])] = str(child)
    return frames


def image_windows(spec) -> tuple[tuple[int, int, int, int], tuple[int, int, int, int]]:
    data_window = (spec.x, spec.y, spec.width, spec.height)
    if spec.full_width > 0 and spec.full_height > 0:
        return data_window, (spec.full_x, spec.full_y, spec.full_width, spec.full_height)
    return data_window, data_window


@dataclass
class Source:
    path: str
    kind: str
    first: int = 1
    last: int = 1
    fps: float = 24.0
    files: dict[int, str] = field(default_factory=dict)
    width: int = 0
    height: int = 0
    channels: list[str] = field(default_factory=list)
    parts: list[str] = field(default_factory=list)
    metadata: dict = field(default_factory=dict)
    # 캐시에 보관할 한 성분의 바이트 수(이미지: half 2, 그 외 4). 미리 읽기 양을 정할 때 쓴다.
    sample_bytes: int = 4

    @classmethod
    def open(cls, filename: str, sequence: bool = True) -> Source:
        p = Path(filename).resolve()
        if not p.is_file():
            raise FileNotFoundError(str(p))
        s = cls(str(p), 'video' if p.suffix.lower() in VIDEO else 'image')
        if s.kind == 'video':
            with av.open(str(p)) as c:
                if not c.streams.video:
                    raise ValueError(f'동영상 스트림이 없습니다: {p}')
                stream = c.streams.video[0]
                s.fps = float(stream.average_rate or stream.guessed_rate or 24)
                tags = {key.upper(): value for key, value in stream.metadata.items()}
                tagged_count = tags.get('NUMBER_OF_FRAMES', '')
                indexed_count = stream.frames or (int(tagged_count) if tagged_count.isdecimal() else 0)
                count = indexed_count
                if not count and stream.duration and stream.time_base:
                    count = math.ceil(float(stream.duration * stream.time_base) * s.fps)
                if not count and c.duration:
                    count = math.ceil(c.duration / av.time_base * s.fps)
                s.last = max(1, count)
                s.width, s.height = stream.width, stream.height
                s.channels = ['R', 'G', 'B']
                s.metadata = {**dict(c.metadata), **dict(stream.metadata), 'codec': stream.codec_context.name,
                              'audio': bool(c.streams.audio), 'frame_count_from_index': bool(indexed_count)}
                pixel_format = stream.codec_context.format
                if pixel_format:
                    s.metadata['pixel_format'] = pixel_format.name
                    s.metadata['component_bits'] = max((part.bits for part in pixel_format.components), default=8)
                    if any(part.is_alpha for part in pixel_format.components):
                        s.channels.append('A')
        else:
            if p.suffix.lower() not in IMAGES:
                raise ValueError(f'지원하지 않는 파일 형식: {p.suffix}')
            files = scan_sequence(p) if sequence else {}
            if files:
                s.kind = 'sequence'
                s.files = files
                s.first, s.last = min(files), max(files)
            else:
                s.files = {1: str(p)}
            inp = oiio.ImageInput.open(str(p))
            if not inp:
                raise ValueError(oiio.geterror() or f'이미지를 열 수 없습니다: {p}')
            try:
                spec = inp.spec()
                _, (_, _, s.width, s.height) = image_windows(spec)
                s.channels = list(spec.channelnames)
                s.metadata = {a.name: str(a.value) for a in spec.extra_attribs}
                formats = list(spec.channelformats) or [spec.format]
                s.sample_bytes = 2 if all(item.basetype == oiio.HALF for item in formats) else 4
                index = 0
                while inp.seek_subimage(index, 0):
                    s.parts.append(inp.spec().get_string_attribute('oiio:subimagename') or f'파트 {index}')
                    index += 1
            finally:
                inp.close()
        return s

    def rescan(self) -> bool:
        if self.kind != 'sequence':
            return False
        files = scan_sequence(Path(self.path))
        if files == self.files:
            return False
        self.files = files
        if files:
            self.first, self.last = min(files), max(files)
        return True

    def filename(self, frame: int) -> str | None:
        return self.files.get(frame) if self.kind == 'sequence' else self.path


# GPU가 평면 그대로 올려 셰이더에서 RGB로 바꾸는 YUV 형식. 그 밖의 형식은 디코딩 때 RGB로 바꾼다.
YUV_FORMATS = {
    f'yuv{j}{chroma}p{depth}': bits
    for j in ('', 'j') for chroma in ('420', '422', '444')
    for depth, bits in (('', 8), ('10le', 10), ('12le', 12))
    if not (j and depth)
}
# (이름, Kr, Kb, PyAV 색공간). 태그가 없으면 HD 이상은 BT.709, SD는 BT.601(ffmpeg·mpv 관례).
MATRICES = {
    '709': (.2126, .0722, Colorspace.ITU709),
    '601': (.299, .114, Colorspace.ITU601),
    '2020': (.2627, .0593, Colorspace.BT2020),
    '240m': (.212, .087, Colorspace.SMPTE240M),
    'fcc': (.30, .11, Colorspace.FCC),
}
TAGGED_MATRICES = {1: '709', 4: 'fcc', 5: '601', 6: '601', 7: '240m', 9: '2020', 10: '2020'}


def video_matrix(colorspace: int, height: int) -> str:
    return TAGGED_MATRICES.get(int(colorspace or 2), '709' if height >= 720 else '601')


class VideoYuv:
    """디코딩한 YUV 프레임. GPU는 planes를 그대로 올리고, CPU 경로는 rgb()로 그때그때 바꾼다.

    rgb()는 PyAV(swscale) 변환이다. 색 행렬은 영상 태그(video_matrix)를 따르고 색차는 가장 가까운 값으로 늘린다.
    GPU 셰이더(gpu.LAYER_FRAGMENT의 yuv_texel)가 같은 식을 쓴다.
    """
    def __init__(self, frame, bits: int, alpha: bool = False):
        self.frame = frame
        self.bits = bits
        name = frame.format.name
        self.full = frame.color_range == ColorRange.JPEG or name.startswith('yuvj')
        self.matrix = video_matrix(frame.colorspace, frame.height)
        self.shift = (int(name[3 + ('j' in name):].startswith('42')), int(name[3 + ('j' in name):].startswith('420')))
        size = 2 if bits > 8 else 1
        dtype = np.uint16 if size == 2 else np.uint8
        self.planes = []
        for plane in frame.planes[:3]:
            view = np.frombuffer(plane, dtype).reshape(plane.height, plane.line_size // size)[:, :plane.width]
            self.planes.append(view if view.flags.c_contiguous else np.ascontiguousarray(view))
        self.pixel_format, self.peak = ('rgb48le', 65535) if bits > 8 else ('rgb24', 255)
        self.lock = threading.Lock()

    @property
    def nbytes(self) -> int:
        return sum(plane.nbytes for plane in self.planes)

    def rgb(self) -> np.ndarray:
        with self.lock:
            return np.ascontiguousarray(self.frame.to_ndarray(
                format=self.pixel_format, src_colorspace=MATRICES[self.matrix][2],
                src_color_range=ColorRange.JPEG if self.full else ColorRange.MPEG, dst_color_range=ColorRange.JPEG))


@dataclass
class Pixels:
    """원본 픽셀. 동영상은 디코딩한 정수(8/16비트)를 그대로 보관해 캐시·GPU 전송량을 줄인다.

    ``raw``가 정수이면 ``peak``(255 또는 65535)로 나눈 float32를 ``data``로 돌려준다.
    계산식은 이전의 ``image.astype(np.float32) / peak``와 같다. half EXR은 float16 그대로 보관하고
    ``data``에서 float32로 바꾼다(half→float32 변환은 값이 바뀌지 않는다).
    """
    stored: np.ndarray | None
    names: list[str]
    linear: bool
    key: tuple = ()
    data_window: tuple[int, int, int, int] | None = None
    display_window: tuple[int, int, int, int] | None = None
    peak: int = 0
    # 동영상 YUV 원본. 있으면 stored 없이 보관하고 raw를 읽을 때마다 RGB로 바꾼다(GPU 표시는 평면을 그대로 쓴다).
    yuv: VideoYuv | None = None

    @property
    def raw(self) -> np.ndarray:
        return self.yuv.rgb() if self.yuv is not None else self.stored

    @property
    def size(self) -> tuple[int, int]:
        """(너비, 높이)"""
        if self.yuv is not None:
            return self.yuv.frame.width, self.yuv.frame.height
        return self.stored.shape[1], self.stored.shape[0]

    @property
    def data(self) -> np.ndarray:
        raw = self.raw
        if self.peak:
            return raw.astype(np.float32) / self.peak
        if raw.dtype == np.float16:
            return raw.astype(np.float32)
        return raw

    @property
    def nbytes(self) -> int:
        return self.yuv.nbytes if self.yuv is not None else self.stored.nbytes

    def in_display_window(self, image: np.ndarray) -> np.ndarray:
        if self.data_window is None or self.display_window is None or self.data_window == self.display_window:
            return image
        data_x, data_y, width, height = self.data_window
        display_x, display_y, display_width, display_height = self.display_window
        left, top = max(data_x, display_x), max(data_y, display_y)
        right = min(data_x + width, display_x + display_width)
        bottom = min(data_y + height, display_y + display_height)
        canvas = np.zeros((display_height, display_width, *image.shape[2:]), dtype=image.dtype)
        if left < right and top < bottom:
            canvas[top-display_y:bottom-display_y, left-display_x:right-display_x] = image[
                top-data_y:bottom-data_y, left-data_x:right-data_x]
        return canvas


class _MovieDecoder:
    """Tracks decoded frame ordinals, including clips with irregular PTS."""

    def __init__(self, path: str, revision: tuple):
        self.path = path
        self.revision = revision
        self.anchors: dict[int, int] = {}
        self.key_ordinals: dict[int, int] = {}
        self.duplicate_timestamps: set[int] = set()
        self._open()

    def _open(self):
        self.container = av.open(self.path)
        self.stream = self.container.streams.video[0]
        self.stream.thread_type = 'AUTO'
        self.iterator = iter(self.container.decode(self.stream))
        self.ordinal = 0
        self.frame = None

    def close(self):
        self.container.close()

    def _rewind_to(self, target: int):
        anchor = max((ordinal for ordinal, timestamp in self.anchors.items()
                      if ordinal <= target and timestamp not in self.duplicate_timestamps), default=0)
        if anchor:
            timestamp = self.anchors[anchor]
            try:
                self.container.seek(timestamp, stream=self.stream, backward=True)
                self.iterator = iter(self.container.decode(self.stream))
                for frame in self.iterator:
                    if frame.pts == timestamp and frame.key_frame:
                        self.ordinal, self.frame = anchor, frame
                        return
                    if frame.pts is not None and frame.pts > timestamp:
                        break
            except av.FFmpegError:
                pass
        self.close()
        self._open()

    def read(self, target: int):
        if target < self.ordinal:
            self._rewind_to(target)
        while self.ordinal < target:
            item = next(self.iterator, None)
            if item is None:
                raise ValueError(f'동영상 프레임 디코딩 실패: {target}')
            self.ordinal += 1
            self.frame = item
            if item.key_frame and item.pts is not None:
                self.anchors[self.ordinal] = item.pts
                if self.key_ordinals.setdefault(item.pts, self.ordinal) != self.ordinal:
                    self.duplicate_timestamps.add(item.pts)
        return self.frame


class Decoder:
    """원본 프레임을 보관하는 크기 제한 LRU. 디코딩은 작업 스레드에서 실행한다.

    캐시 사전은 ``lock``으로만 보호하고 실제 디코딩은 잠금 밖에서 한다. 같은 동영상은
    소스별 잠금으로 순서대로 디코딩하고, 이미지 시퀀스 프레임은 여러 스레드가 동시에 읽는다.
    같은 프레임을 두 스레드가 요청하면 먼저 시작한 쪽의 결과를 기다려 함께 쓴다.
    """
    def __init__(self, limit_mb=2048):
        self.limit = int(limit_mb * 1024 ** 2)
        self.cache: OrderedDict[tuple, Pixels] = OrderedDict()
        self.bytes = 0
        self.hits = 0
        self.misses = 0
        self.lock = threading.RLock()
        self.videos = {}
        self.video_locks: dict[str, threading.Lock] = {}
        self.loading: dict[tuple, threading.Event] = {}
        # 미리 읽기가 곧 보여 줄 프레임. (파일, 프레임, 파트) 형식이며 캐시가 찰 때 마지막에 비운다.
        self.protected: frozenset[tuple] = frozenset()

    def trim(self, target: int):
        """캐시를 target 바이트 이하로 줄인다. 오래 쓰지 않은 프레임부터, 곧 보여 줄 프레임은 마지막에 비운다."""
        with self.lock:
            if self.bytes <= target:
                return
            protected = self.protected
            for key in [key for key in self.cache if key[:3] not in protected]:
                if self.bytes <= target:
                    return
                self.bytes -= self.cache.pop(key).nbytes
            while self.cache and self.bytes > target:
                self.bytes -= self.cache.popitem(last=False)[1].nbytes

    def clear(self):
        with self.lock:
            self.cache.clear()
            self.bytes = 0
            videos = list(self.videos.items())
            self.videos.clear()
        for path, state in videos:
            with self._video_lock(path):
                state.close()

    def _video_lock(self, path: str) -> threading.Lock:
        with self.lock:
            return self.video_locks.setdefault(path, threading.Lock())

    def key(self, source: Source, frame: int, part=0) -> tuple | None:
        filename = source.filename(frame)
        if not filename or (source.kind != 'image' and not source.first <= frame <= source.last):
            return None
        try:
            stat = Path(filename).stat()
        except FileNotFoundError:
            if source.kind == 'sequence':
                return None
            raise
        return (filename, frame if source.kind == 'video' else 0, part, stat.st_mtime_ns, stat.st_size)

    def cached(self, source: Source, frame: int, part=0) -> bool:
        try:
            key = self.key(source, frame, part)
        except OSError:
            return False
        with self.lock:
            return key is not None and (key in self.cache or key in self.loading)

    def get(self, source: Source, frame: int, part=0) -> Pixels | None:
        key = self.key(source, frame, part)
        if key is None:
            return None
        filename = key[0]
        while True:
            with self.lock:
                if key in self.cache:
                    self.hits += 1
                    self.cache.move_to_end(key)
                    return self.cache[key]
                pending = self.loading.get(key)
                if pending is None:
                    pending = self.loading[key] = threading.Event()
                    self.misses += 1
                    break
            # 다른 스레드가 같은 프레임을 읽는 중이다. 끝나면 캐시를 다시 확인한다.
            pending.wait()
            with self.lock:
                if key in self.cache:
                    self.hits += 1
                    self.cache.move_to_end(key)
                    return self.cache[key]
            # 캐시에 넣지 못했거나(한도 초과) 실패했다면 직접 읽는다.
            with self.lock:
                if key not in self.loading:
                    pending = self.loading[key] = threading.Event()
                    self.misses += 1
                    break
        try:
            if source.kind == 'video':
                with self._video_lock(source.path):
                    value = self._video(source, frame, key[-2:])
            else:
                value = self._image(filename, part)
            value.key = key
            with self.lock:
                if value.nbytes <= self.limit:
                    self.trim(self.limit - value.nbytes)
                    self.cache[key] = value
                    self.bytes += value.nbytes
            return value
        finally:
            with self.lock:
                self.loading.pop(key, None)
            pending.set()

    def _image(self, filename: str, part: int) -> Pixels:
        inp = oiio.ImageInput.open(filename)
        if not inp:
            raise ValueError(oiio.geterror() or filename)
        try:
            if not inp.seek_subimage(part, 0):
                raise ValueError(f'EXR 파트 {part}를 읽을 수 없습니다.')
            spec = inp.spec()
            formats = list(spec.channelformats) or [spec.format]
            half = all(item.basetype == oiio.HALF for item in formats)
            data = inp.read_image(format=oiio.HALF if half else oiio.FLOAT)
            if data is None:
                raise ValueError(inp.geterror())
            data = np.asarray(data, dtype=np.float16 if half else np.float32)
            if data.ndim == 2:
                data = data[:, :, None]
            space = spec.get_string_attribute('oiio:ColorSpace').casefold()
            linear = space == 'linear' or (space != 'srgb' and Path(filename).suffix.lower() in {'.exr', '.hdr'})
            data_window, display_window = image_windows(spec)
            return Pixels(data, list(spec.channelnames), linear,
                          data_window=data_window, display_window=display_window)
        finally:
            inp.close()

    def _video(self, source: Source, frame: int, revision: tuple) -> Pixels:
        with self.lock:
            state = self.videos.get(source.path)
            if state is None or state.revision != revision:
                if state is not None:
                    self.videos.pop(source.path).close()
                state = _MovieDecoder(source.path, revision)
                self.videos[source.path] = state
        decoded = state.read(frame)
        components = decoded.format.components
        bits = max((component.bits for component in components), default=8)
        alpha = any(component.is_alpha for component in components)
        names = ['R', 'G', 'B', 'A'] if alpha else ['R', 'G', 'B']
        if bits > 8:
            pixel_format, peak = ('rgba64le' if alpha else 'rgb48le'), 65535
        else:
            pixel_format, peak = ('rgba' if alpha else 'rgb24'), 255
        source.metadata['decoded_component_bits'] = bits
        linear = decoded.color_trc == ColorTrc.LINEAR
        if not alpha and decoded.format.name in YUV_FORMATS:
            return Pixels(None, names, linear, peak=peak, yuv=VideoYuv(decoded, bits))
        if not decoded.format.is_rgb:
            matrix = MATRICES[video_matrix(decoded.colorspace, decoded.height)][2]
            full = decoded.color_range == ColorRange.JPEG or decoded.format.name.startswith('yuvj')
            image = decoded.to_ndarray(format=pixel_format, src_colorspace=matrix,
                                       src_color_range=ColorRange.JPEG if full else ColorRange.MPEG,
                                       dst_color_range=ColorRange.JPEG)
        else:
            image = decoded.to_ndarray(format=pixel_format)
        return Pixels(np.ascontiguousarray(image), names, linear, peak=peak)


def rgb_channels(pixels: Pixels, group='') -> np.ndarray:
    data, names = pixels.data, pixels.names
    if not group and names==['R','G','B','A']:
        return data
    lookup = {n.lower(): i for i, n in enumerate(names)}
    channels = []
    for channel in ('r', 'g', 'b'):
        name = f'{group}.{channel}' if group else channel
        index = lookup.get(name.lower())
        channels.append(data[:, :, index] if index is not None else data[:, :, 0])
    alpha_name = f'{group}.a' if group else 'a'
    alpha = data[:, :, lookup[alpha_name.lower()]] if alpha_name.lower() in lookup else np.ones(data.shape[:2], np.float32)
    return np.stack([*channels, alpha], axis=-1)
