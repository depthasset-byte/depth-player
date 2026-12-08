"""화면 직접 표시용 OpenGL 공유 컨텍스트.

GPU 작업 스레드가 만든 표시 텍스처를 화면 창(QOpenGLWidget)이 공유해서 바로 그린다.
GPU→CPU 읽어오기, QImage/QPixmap 변환, Qt 축소 그리기를 거치지 않는다.
"""
from __future__ import annotations

import os

import moderngl
from PySide6.QtCore import QCoreApplication, Qt
from PySide6.QtGui import QGuiApplication, QOffscreenSurface, QOpenGLContext, QSurfaceFormat

NO_SCREEN_GL = {'offscreen', 'minimal', 'vnc'}


def configure():
    """QApplication을 만들기 전에 부른다. 모든 Qt OpenGL 컨텍스트가 텍스처를 공유하게 한다."""
    if os.environ.get('DEPTH_PLAYER_GPU', '1') == '0' or os.environ.get('DEPTH_PLAYER_SCREEN_GL', '1') == '0':
        return
    fmt = QSurfaceFormat.defaultFormat()
    fmt.setVersion(3, 3)
    fmt.setProfile(QSurfaceFormat.OpenGLContextProfile.CompatibilityProfile)
    fmt.setDepthBufferSize(0)
    fmt.setStencilBufferSize(8)
    QSurfaceFormat.setDefaultFormat(fmt)
    QCoreApplication.setAttribute(Qt.ApplicationAttribute.AA_ShareOpenGLContexts)


def screen_gl_available() -> bool:
    if os.environ.get('DEPTH_PLAYER_SCREEN_GL', '1') == '0':
        return False
    if not QCoreApplication.testAttribute(Qt.ApplicationAttribute.AA_ShareOpenGLContexts):
        return False
    if QGuiApplication.platformName() in NO_SCREEN_GL:
        return False
    share = QOpenGLContext.globalShareContext()
    if share is None or not share.isValid():
        return False
    fmt = share.format()
    return (fmt.majorVersion(), fmt.minorVersion()) >= (3, 3)


class WorkerContext:
    """GPU 작업 스레드용 공유 컨텍스트. 화면 스레드에서 만들고 작업 스레드에서 open()한다."""

    def __init__(self):
        self.surface = QOffscreenSurface()
        self.surface.setFormat(QSurfaceFormat.defaultFormat())
        self.surface.create()
        if not self.surface.isValid():
            raise RuntimeError('OpenGL 작업 표면을 만들 수 없습니다.')

    def open(self):
        context = QOpenGLContext()
        context.setShareContext(QOpenGLContext.globalShareContext())
        context.setFormat(QSurfaceFormat.defaultFormat())
        if not context.create() or not context.makeCurrent(self.surface):
            raise RuntimeError('화면과 공유하는 OpenGL 컨텍스트를 만들 수 없습니다.')
        if not context.shareContext():
            raise RuntimeError('OpenGL 컨텍스트 공유가 지원되지 않습니다.')
        return context, moderngl.create_context(require=330)

    @staticmethod
    def close(context):
        context.doneCurrent()


SCREEN_VERTEX = '''#version 330
void main() {
    vec2 p = vec2((gl_VertexID << 1) & 2, gl_VertexID & 2);
    gl_Position = vec4(p * 2.0 - 1.0, 0.0, 1.0);
}
'''

SCREEN_FRAGMENT = '''#version 330
uniform sampler2D image;
uniform vec4 rect;  // 화면 픽셀 기준 x0, y0(아래), 너비, 높이
out vec4 color;
void main() {
    vec2 uv = vec2((gl_FragCoord.x - rect.x) / rect.z, (rect.y + rect.w - gl_FragCoord.y) / rect.w);
    if (uv.x < 0.0 || uv.y < 0.0 || uv.x > 1.0 || uv.y > 1.0) discard;
    color = vec4(texture(image, uv).rgb, 1.0);
}
'''


class ScreenPainter:
    """화면 창 컨텍스트 안에서 공유 표시 텍스처를 그린다. 그리기 중(native painting)에만 부른다."""

    def __init__(self):
        self.owner = None
        self.ctx = None

    def _prepare(self):
        current = QOpenGLContext.currentContext()
        if current is None:
            return False
        if current is not self.owner:
            self.owner = current
            self.ctx = moderngl.create_context(require=330)
            self.program = self.ctx.program(vertex_shader=SCREEN_VERTEX, fragment_shader=SCREEN_FRAGMENT)
            self.vao = self.ctx.vertex_array(self.program, [])
            self.minify = self.ctx.sampler(filter=(moderngl.LINEAR_MIPMAP_LINEAR, moderngl.LINEAR),
                                           repeat_x=False, repeat_y=False)
            self.magnify = self.ctx.sampler(filter=(moderngl.LINEAR, moderngl.LINEAR), repeat_x=False, repeat_y=False)
            current.aboutToBeDestroyed.connect(self._forget)
        return True

    def _forget(self):
        self.owner = self.ctx = None

    def draw(self, glo, size, rect, viewport):
        """glo 텍스처(size)를 화면 rect(x0, 아래 y0, 너비, 높이; 장치 픽셀)에 그린다."""
        if not self._prepare():
            return False
        ctx = self.ctx
        fbo = ctx.detect_framebuffer()
        fbo.use()
        ctx.viewport = (0, 0, *viewport)
        ctx.disable(moderngl.BLEND | moderngl.DEPTH_TEST | moderngl.CULL_FACE)
        texture = ctx.external_texture(glo, size, 3, 0, 'f1')
        sampler = self.minify if rect[2] < size[0] else self.magnify
        sampler.use(0)
        texture.use(0)
        self.program['image'].value = 0
        self.program['rect'].value = tuple(float(v) for v in rect)
        self.vao.render(vertices=3)
        sampler.clear(0)
        return True
