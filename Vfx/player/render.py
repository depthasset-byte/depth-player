from __future__ import annotations

import copy
from dataclasses import dataclass, field
from pathlib import Path

import numpy as np
from PIL import Image
import PyOpenColorIO as ocio

from .media import Decoder, Pixels, Source, rgb_channels

COLOR_CHANNELS = frozenset({'RGB', 'R', 'G', 'B', 'A', 'L', 'R 색상', 'G 색상', 'B 색상'})


def load_ocio(filename):
    # OCIO's Windows file reader may reject Unicode paths. Python reads the
    # config text; the working directory retains relative LUT resolution.
    path = Path(filename).resolve()
    config = ocio.Config.CreateFromStream(path.read_text(encoding='utf-8-sig'))
    folder = str(path.parent)
    import os
    if os.name == 'nt':
        import ctypes
        buffer = ctypes.create_unicode_buffer(32768)
        if ctypes.windll.kernel32.GetShortPathNameW(folder, buffer, len(buffer)):
            folder = buffer.value
    config.setWorkingDir(folder)
    return config


def to_linear(x):
    return np.where(x <= .04045, x / 12.92, np.maximum((x + .055) / 1.055, 0) ** 2.4)


def to_srgb(x):
    return np.where(x <= .0031308, x * 12.92, 1.055 * np.maximum(x, 0) ** (1 / 2.4) - .055)


@dataclass
class Layer:
    source: Source
    name: str = ''
    visible: bool = True
    offset: int = 0
    in_frame: int = 1
    out_frame: int = 1
    opacity: float = 1.0
    blend: str = 'normal'
    part: int = 0
    group: str = ''
    input_space: str = '자동'
    premultiplied: bool = False
    exposure: float = 0
    gamma: float = 1
    gain: float = 1
    lift: float = 0
    contrast: float = 1
    saturation: float = 1
    flip_x: bool = False
    flip_y: bool = False
    scale: float = 1
    pixel_aspect: float = 1
    crop: list[int] = field(default_factory=list)
    x: int = 0
    y: int = 0
    lut: str = ''
    text: str = ''
    id: str = ''
    ocio_input: str = ''
    color_correction: bool = True

    @classmethod
    def create(cls, source, offset=0):
        import uuid
        return cls(source=source, name=f'{Path(source.path).parent.name} / {Path(source.path).name}', offset=offset,
                   in_frame=source.first, out_frame=source.last, id=uuid.uuid4().hex)


class CubeLUT:
    def __init__(self, filename):
        size = 0
        low, high, rows = np.zeros(3, np.float32), np.ones(3, np.float32), []
        for line in Path(filename).read_text(encoding='utf-8-sig').splitlines():
            line = line.split('#')[0].strip()
            if not line or line.startswith('TITLE'):
                continue
            parts = line.split()
            if parts[0] == 'LUT_3D_SIZE':
                size = int(parts[1])
            elif parts[0] == 'DOMAIN_MIN':
                low = np.array(parts[1:4], np.float32)
            elif parts[0] == 'DOMAIN_MAX':
                high = np.array(parts[1:4], np.float32)
            elif parts[0] == 'LUT_1D_SIZE':
                raise ValueError('현재 .cube는 3D LUT만 지원합니다.')
            else:
                rows.append([float(v) for v in parts[:3]])
        if size < 2 or size > 256 or len(rows) != size ** 3 or np.any(high <= low):
            raise ValueError('유효한 3D .cube LUT가 아닙니다.')
        self.table = np.asarray(rows, np.float32).reshape(size, size, size, 3)
        self.low, self.high, self.size = low, high, size

    def apply(self, rgb):
        xyz = np.clip((rgb - self.low) / (self.high - self.low), 0, 1) * (self.size - 1)
        lo = np.floor(xyz).astype(np.int32)
        hi = np.minimum(lo + 1, self.size - 1)
        w = xyz - lo
        out = np.zeros_like(rgb)
        for r in range(2):
            for g in range(2):
                for b in range(2):
                    idx = [hi[..., k] if v else lo[..., k] for k, v in enumerate((r, g, b))]
                    weight = np.prod(np.stack([w[..., k] if v else 1 - w[..., k] for k, v in enumerate((r, g, b))], -1), -1)
                    out += self.table[idx[2], idx[1], idx[0]] * weight[..., None]
        return out


@dataclass
class View:
    channel: str = 'RGB'
    exposure: float = 0
    gamma: float = 1
    display: str = 'sRGB'
    compare: str = '합성'
    a: int = 0
    b: int = 1
    wipe: float = .5
    ocio_config: str = ''
    ocio_input: str = ''
    ocio_display: str = ''
    ocio_view: str = ''
    c: int = 2
    d: int = 3
    wipe_y: float = .5
    depth_near: float = 0
    depth_far: float = 1


class Renderer:
    def __init__(self, decoder=None):
        self.decoder = decoder or Decoder()
        self.luts = {}
        self.processors = {}

    def _source_pixels(self, layer, frame):
        source_frame = frame - layer.offset
        if not layer.visible or not layer.in_frame <= source_frame <= layer.out_frame:
            return None
        return self.decoder.get(layer.source, source_frame, layer.part)

    @staticmethod
    def _geometry(layer, rgba):
        if layer.crop:
            x, y, w, h = layer.crop
            if x < 0 or y < 0 or w <= 0 or h <= 0 or x+w > rgba.shape[1] or y+h > rgba.shape[0]:
                raise ValueError('크롭 영역이 이미지 범위를 벗어났습니다.')
            rgba = rgba[y:y+h, x:x+w]
        if layer.flip_x:
            rgba = rgba[:, ::-1]
        if layer.flip_y:
            rgba = rgba[::-1]
        return np.ascontiguousarray(rgba)

    def _ocio_apply(self, rgb, filename, transform_type, *spaces):
        key = (filename, Path(filename).stat().st_mtime_ns, transform_type, *spaces)
        processor = self.processors.get(key)
        if processor is None:
            config = load_ocio(filename)
            src, *targets = spaces
            if transform_type == 'input':
                transform = ocio.ColorSpaceTransform(src=src, dst=targets[0])
            else:
                display, view = targets
                transform = ocio.DisplayViewTransform(src=src, display=display, view=view)
            processor = config.getProcessor(transform).getDefaultCPUProcessor()
            self.processors[key] = processor
        output = np.array(rgb, dtype=np.float32, order='C', copy=True)
        processor.apply(ocio.PackedImageDesc(output, output.shape[1], output.shape[0], 3))
        return output

    def inspect(self, layer, frame, channel, width=None, height=None):
        pixels = self._source_pixels(layer, frame)
        if pixels is None:
            return None
        names = {name.casefold(): index for index, name in enumerate(pixels.names)}
        name = channel.casefold()
        index = names.get(name)
        if name == 'z':
            if layer.group:
                index = names.get(f'{layer.group.casefold()}.z', index)
            if index is None:
                index = next((i for n, i in names.items() if n.endswith('.z')), None)
        if index is None:
            return None
        data = pixels.data
        rgba = np.ones((*data.shape[:2], 4), np.float32)
        rgba[..., :3] = data[..., index:index+1]
        rgba = self._geometry(layer, pixels.in_display_window(rgba))
        return self.fit(layer, rgba, width, height) if width is not None and height is not None else rgba

    def layer_pixels(self, layer, frame, view=None):
        pixels = self._source_pixels(layer, frame)
        if pixels is None:
            return None
        rgba = rgb_channels(pixels, layer.group)
        rgb = rgba[..., :3]
        if layer.premultiplied:
            rgb = np.divide(rgb, rgba[..., 3:4], out=np.zeros_like(rgb), where=rgba[..., 3:4] > 1e-8)
        if view and view.ocio_config and view.ocio_input and layer.ocio_input:
            if layer.ocio_input != view.ocio_input:
                rgb = self._ocio_apply(rgb, view.ocio_config, 'input', layer.ocio_input, view.ocio_input)
        else:
            linear = pixels.linear if layer.input_space == '자동' else layer.input_space == 'Linear'
            if not linear:
                rgb = to_linear(rgb)
        if layer.color_correction:
            if layer.exposure != 0 or layer.gain != 1 or layer.lift != 0:
                rgb = rgb * (2 ** layer.exposure) * layer.gain + layer.lift
            if layer.gamma != 1:
                rgb = np.sign(rgb) * np.abs(rgb) ** (1 / max(.01, layer.gamma))
            if layer.contrast != 1:
                rgb = (rgb - .18) * layer.contrast + .18
            if layer.saturation != 1:
                luma = np.sum(rgb * np.array([.2126, .7152, .0722], np.float32), -1, keepdims=True)
                rgb = luma + (rgb - luma) * layer.saturation
            if layer.lut:
                path = Path(layer.lut)
                key = (str(path), path.stat().st_mtime_ns)
                if key not in self.luts:
                    self.luts[key] = CubeLUT(str(path))
                rgb = self.luts[key].apply(rgb)
        rgba = np.concatenate([rgb, np.clip(rgba[..., 3:4] * layer.opacity, 0, 1)], -1)
        return self._geometry(layer, pixels.in_display_window(rgba))

    @staticmethod
    def fit(layer, image, width, height):
        if image is None:
            return np.zeros((height,width,4),np.float32)
        if image.shape[:2]==(height,width) and layer.scale==1 and layer.pixel_aspect==1 and layer.x==0 and layer.y==0:
            return image
        canvas = np.zeros((height, width, 4), np.float32)
        h, w = image.shape[:2]
        tw, th = max(1, int(w * layer.scale * layer.pixel_aspect)), max(1, int(h * layer.scale))
        if (tw, th) != (w, h):
            image = np.stack([np.asarray(Image.fromarray(image[..., c]).resize((tw, th), Image.Resampling.BILINEAR)) for c in range(4)], -1)
        x, y = int((width - tw) / 2 + layer.x), int((height - th) / 2 + layer.y)
        x0, y0, x1, y1 = max(0, x), max(0, y), min(width, x + tw), min(height, y + th)
        if x1 > x0 and y1 > y0:
            canvas[y0:y1, x0:x1] = image[y0-y:y1-y, x0-x:x1-x]
        return canvas

    @staticmethod
    def over(bottom, top, mode='normal'):
        ba, ta = bottom[..., 3:4], top[..., 3:4]
        bc, tc = bottom[..., :3], top[..., :3]
        if mode=='normal':
            alpha=ta+ba*(1-ta)
            result=np.zeros_like(bottom)
            color=result[...,:3]
            np.multiply(tc,ta,out=color,where=ta>0)
            weight=ba*(1-ta)
            contribution=np.zeros_like(tc)
            np.multiply(bc,weight,out=contribution,where=weight>0)
            color+=contribution
            np.divide(color,alpha,out=color,where=alpha>1e-8)
            np.copyto(color,0,where=~(alpha>1e-8))
            result[...,3:4]=alpha
            return result
        blend = {'normal': lambda: tc, 'add': lambda: bc + tc, 'multiply': lambda: bc * tc,
                 'screen': lambda: 1 - (1 - bc) * (1 - tc), 'difference': lambda: np.abs(bc - tc)}[mode]()
        alpha = ta + ba * (1 - ta)
        # W3C source-over blend formula, with straight alpha at the API boundary.
        premul = ta * (1 - ba) * tc + ta * ba * blend + (1 - ta) * ba * bc
        color = np.divide(premul, alpha, out=np.zeros_like(premul), where=alpha > 1e-8)
        return np.concatenate([color, alpha], -1)

    def compose(self, layers, frame, view):
        if not layers:
            return np.zeros((360, 640, 4), np.float32)
        width, height = layers[0].source.width, layers[0].source.height

        def pixels_for(layer):
            if view.channel not in COLOR_CHANNELS:
                return self.inspect(layer, frame, view.channel)
            return self.layer_pixels(layer, frame, view)

        def one(index):
            if not 0 <= index < len(layers):
                return np.zeros((height, width, 4), np.float32)
            layer = layers[index]
            return self.fit(layer, pixels_for(layer), width, height)

        if view.compare != '합성':
            if view.compare == 'A만':
                return one(view.a)
            if view.compare == 'B만':
                return one(view.b)
            a, b = one(view.a), one(view.b)
            if view.compare == '차이':
                result = a.copy()
                result[..., :3] = np.abs(a[..., :3] - b[..., :3])
                result[..., 3] = 1
                return result
            if view.compare == '나란히':
                return np.concatenate([a, b], 1)
            if view.compare == '스테레오 적색·청록':
                result = b.copy()
                result[..., 0] = a[..., 0]
                result[..., 3] = np.maximum(a[..., 3], b[..., 3])
                return result
            result = b.copy()
            if view.compare == '가로 와이프':
                cut_y = round(np.clip(view.wipe_y, 0, 1) * height)
                result[:cut_y] = a[:cut_y]
                return result
            cut_x = round(np.clip(view.wipe, 0, 1) * width)
            if view.compare == '4분할':
                cut_y = round(np.clip(view.wipe_y, 0, 1) * height)
                result[:cut_y, :cut_x] = a[:cut_y, :cut_x]
                result[cut_y:, :cut_x] = one(view.c)[cut_y:, :cut_x]
                result[cut_y:, cut_x:] = one(view.d)[cut_y:, cut_x:]
                return result
            result[:, :cut_x] = a[:, :cut_x]
            return result
        result = None
        for layer in layers:
            pixels=pixels_for(layer)
            if pixels is None:continue
            fitted=self.fit(layer,pixels,width,height)
            if result is None:
                result=fitted
                mask=result[...,3]>1e-8
                if not np.all(mask):
                    result=result.copy()
                    result[...,:3]=np.where(mask[...,None],result[...,:3],0)
            else:result=self.over(result,fitted,layer.blend)
        return result if result is not None else np.zeros((height,width,4),np.float32)

    def display(self, image, view):
        rgb = np.nan_to_num(image[..., :3].copy(), nan=0, posinf=65504, neginf=-65504)
        if view.channel not in COLOR_CHANNELS:
            if view.channel == 'Z' and view.depth_far > view.depth_near:
                rgb = (rgb - view.depth_near) / (view.depth_far - view.depth_near)
            rgb[image[..., 3] <= 0] = 0
            return np.ascontiguousarray(np.clip(rgb * 255 + .5, 0, 255), np.uint8)
        rgb *= 2 ** view.exposure
        color_component = 'RGB'.index(view.channel[0]) if view.channel.endswith(' 색상') else None
        if view.channel in {'R', 'G', 'B', 'A', 'L'} or color_component is not None:
            if view.channel == 'A':
                scalar = image[..., 3]
            elif view.channel == 'L':
                scalar = np.sum(rgb * [.2126, .7152, .0722], -1)
            else:
                scalar = rgb[..., 'RGB'.index(view.channel[0])]
            rgb = np.repeat(scalar[..., None], 3, -1)
        if view.ocio_config and view.channel != 'A':
            rgb = self._ocio_apply(rgb, view.ocio_config, 'display', view.ocio_input, view.ocio_display, view.ocio_view)
        elif view.display == 'sRGB' and view.channel != 'A':
            rgb = to_srgb(rgb)
        rgb = np.maximum(rgb, 0) ** (1 / max(.01, view.gamma))
        if color_component is not None:
            rgb[..., [i for i in range(3) if i != color_component]] = 0
        return np.ascontiguousarray(np.clip(rgb * 255 + .5, 0, 255), np.uint8)
