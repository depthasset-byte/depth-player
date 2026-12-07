from fractions import Fraction

import av
import numpy as np
import OpenImageIO as oiio
import PyOpenColorIO as ocio
from PIL import Image

from player.media import Decoder, Source
from player.render import Layer, Renderer, View


def test_sequence_rescan_preserves_signed_frames_and_holes(tmp_path):
    anchor = tmp_path / 'shot.-0002.png'
    zero = tmp_path / 'shot.0000.png'
    wrong_padding = tmp_path / 'shot.001.png'
    image = Image.new('RGB', (4, 2))
    for path in (anchor, zero, wrong_padding):
        image.save(path)
    source = Source.open(str(anchor))
    assert (source.first, source.last, sorted(source.files)) == (-2, 0, [-2, 0])
    decoder = Decoder()
    assert decoder.get(source, -1) is None
    anchor.unlink()
    assert decoder.get(source, -2) is None
    image.save(tmp_path / 'shot.0005.png')
    assert source.rescan()
    assert (source.first, source.last, sorted(source.files)) == (0, 5, [0, 5])
    assert not source.rescan()

    dashed = tmp_path / 'plate-1001.png'
    image.save(dashed)
    image.save(tmp_path / 'plate-1003.png')
    assert sorted(Source.open(str(dashed)).files) == [1001, 1003]


def write_exr(path, pixels, names, data_origin, display_window):
    height, width, channels = pixels.shape
    spec = oiio.ImageSpec(width, height, channels, oiio.FLOAT)
    spec.channelnames = names
    spec.x, spec.y = data_origin
    spec.full_x, spec.full_y, spec.full_width, spec.full_height = display_window
    output = oiio.ImageOutput.create(str(path))
    assert output.open(str(path), spec)
    assert output.write_image(pixels)
    assert output.close()


def test_exr_writes_camera_window_and_preserves_depth(tmp_path):
    path = tmp_path / 'windows.exr'
    data = np.empty((2, 4, 5), np.float32)
    data[...] = [4, .5, .25, 12, 22]
    data[0, :, 0] = [1, 2, 3, 4]
    write_exr(path, data, ['R', 'G', 'B', 'Z', 'beauty.Z'], (-3, 2), (-2, 1, 5, 4))

    source = Source.open(str(path), False)
    assert (source.width, source.height) == (5, 4)
    layer = Layer.create(source)
    renderer = Renderer()
    raw = renderer.decoder.get(source, 1)
    assert raw.data_window == (-3, 2, 4, 2)
    assert raw.display_window == (-2, 1, 5, 4)
    image = renderer.layer_pixels(layer, 1)
    assert image.shape == (4, 5, 4)
    np.testing.assert_allclose(image[1, :, 0], [2, 3, 4, 0, 0])
    np.testing.assert_allclose(image[..., 3], [[0]*5, [1, 1, 1, 0, 0], [1, 1, 1, 0, 0], [0]*5])

    layer.group = 'beauty'
    layer.exposure = 8
    view = View(channel='Z', depth_near=2, depth_far=42, exposure=8, gamma=5)
    depth = renderer.inspect(layer, 1, 'Z', 5, 4)
    np.testing.assert_allclose(depth[1, 0], [22, 22, 22, 1])
    np.testing.assert_allclose(renderer.compose([layer], 1, view), depth)
    np.testing.assert_array_equal(renderer.display(depth, view)[1, 0], [128, 128, 128])
    assert renderer.inspect(layer, 1, 'unknown') is None


def test_scene_linear_input_transform_precedes_layer_grade(tmp_path):
    source_path = tmp_path / 'beauty.exr'
    data = np.broadcast_to(np.array([.5, .25, 1.2], np.float32), (2, 4, 3))
    write_exr(source_path, np.ascontiguousarray(data), ['R', 'G', 'B'], (0, 0), (0, 0, 4, 2))
    config = ocio.Config.CreateRaw()
    scene = ocio.ColorSpace(name='working')
    encoded = ocio.ColorSpace(name='encoded')
    encoded.setTransform(ocio.ExponentTransform(value=[2, 2, 2, 1]), ocio.COLORSPACE_DIR_TO_REFERENCE)
    config.addColorSpace(scene)
    config.addColorSpace(encoded)
    config_path = tmp_path / 'working.ocio'
    config_path.write_text(config.serialize(), encoding='utf-8')

    layer = Layer.create(Source.open(str(source_path), False))
    layer.ocio_input = 'encoded'
    layer.exposure = 1
    renderer = Renderer()
    view = View(ocio_config=str(config_path), ocio_input='working')
    np.testing.assert_allclose(renderer.layer_pixels(layer, 1, view)[0, 0], [.5, .125, 2.88, 1], rtol=2e-4)
    layer.color_correction = False
    np.testing.assert_allclose(renderer.layer_pixels(layer, 1, view)[0, 0], [.25, .0625, 1.44, 1], rtol=2e-4)
    np.testing.assert_allclose(renderer.layer_pixels(layer, 1)[0, 0], [.5, .25, 1.2, 1])


def test_horizontal_wipe_quad_and_rgb_component_view(tmp_path):
    colors = [(255, 0, 0), (0, 255, 0), (0, 0, 255), (255, 255, 255)]
    layers = []
    for n, rgb in enumerate(colors):
        path = tmp_path / f'plate{n}.png'
        Image.new('RGB', (6, 4), rgb).save(path)
        layers.append(Layer.create(Source.open(str(path), False)))
    renderer = Renderer()
    view = View(compare='가로 와이프', wipe_y=.25)
    image = renderer.compose(layers, 1, view)
    np.testing.assert_allclose(image[0, 2], [1, 0, 0, 1])
    np.testing.assert_allclose(image[1, 2], [0, 1, 0, 1])
    view.compare, view.wipe, view.wipe_y = '4분할', 1 / 3, .75
    image = renderer.compose(layers, 1, view)
    np.testing.assert_allclose(image[[2, 2, 3, 3], [1, 2, 1, 2], :3], np.array(colors) / 255)
    view.channel = 'B 색상'
    np.testing.assert_array_equal(renderer.display(image, view)[3, 3], [0, 0, 255])


def test_variable_rate_movie_walks_decode_ordinals_exactly(tmp_path):
    path = tmp_path / 'vfr.mov'
    expected = [15, 40, 104, 150, 210, 234]
    timestamps = [0, 42, 167, 501, 543, 875]
    with av.open(str(path), 'w') as output:
        stream = output.add_stream('png', rate=24)
        stream.width, stream.height, stream.pix_fmt = 4, 2, 'rgb24'
        stream.time_base = Fraction(1, 1000)
        stream.codec_context.time_base = stream.time_base
        for color, timestamp in zip(expected, timestamps):
            frame = av.VideoFrame.from_ndarray(np.full((2, 4, 3), color, np.uint8), format='rgb24')
            frame.time_base, frame.pts = Fraction(1, 1000), timestamp
            for packet in stream.encode(frame):
                output.mux(packet)
        for packet in stream.encode():
            output.mux(packet)
    source = Source.open(str(path))
    assert source.last == len(expected)
    decoder = Decoder(limit_mb=0)
    try:
        for ordinal in (3, 6, 2, 5, 1, 4):
            pixels = decoder.get(source, ordinal)
            np.testing.assert_allclose(pixels.data[0, 0], expected[ordinal-1] / 255)
    finally:
        decoder.clear()


def test_16bit_movie_preserves_alpha_samples(tmp_path):
    path = tmp_path / 'rgba16.mov'
    sample = np.array([10001, 20002, 30003, 40004], np.uint16)
    pixels = np.broadcast_to(sample, (2, 4, 4)).copy()
    with av.open(str(path), 'w') as output:
        stream = output.add_stream('png', rate=24)
        stream.width, stream.height, stream.pix_fmt = 4, 2, 'rgba64be'
        frame = av.VideoFrame.from_ndarray(pixels, format='rgba64le')
        for packet in stream.encode(frame):
            output.mux(packet)
        for packet in stream.encode():
            output.mux(packet)
    source = Source.open(str(path))
    decoder = Decoder()
    try:
        decoded = decoder.get(source, 1)
        assert source.channels == decoded.names == ['R', 'G', 'B', 'A']
        np.testing.assert_allclose(decoded.data[0, 0], sample / 65535, atol=1/65535)
    finally:
        decoder.clear()
