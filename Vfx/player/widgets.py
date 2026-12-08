from __future__ import annotations

import numpy as np
from PySide6.QtCore import Qt, QEvent, Signal, QRectF, QPointF
from PySide6.QtGui import QColor, QPainter, QPen, QPixmap, QImage, QPainterPath, QBrush
from PySide6.QtWidgets import QGraphicsView, QGraphicsScene, QGraphicsPathItem, QWidget


def display_image(rgb) -> QImage:
    """표시용 RGB 배열을 화면 기본 형식(RGB32) QImage로 바꾼다.

    작업 스레드에서 미리 만들어 두면 메인 스레드는 형식 변환 없이 QPixmap만 만든다.
    """
    h, w = rgb.shape[:2]
    rgb = np.ascontiguousarray(rgb)
    return QImage(rgb.data, w, h, rgb.strides[0], QImage.Format.Format_RGB888).convertToFormat(QImage.Format.Format_RGB32)


class Viewer(QGraphicsView):
    pixel = Signal(int, int)
    stroke_finished = Signal(list)
    wipe_changed = Signal(float, float)
    scrub_started = Signal()
    scrub_moved = Signal(float)
    scrub_finished = Signal(float)
    scrub_cancelled = Signal()
    scrub_threshold = 14

    def __init__(self, screen_gl=False):
        super().__init__()
        # screen_gl: GPU가 만든 표시 텍스처를 화면에 바로 그린다(OpenGL 뷰포트). 아니면 QPixmap으로 그린다.
        self.screen_gl = screen_gl
        self.texture = None
        self.frame_rect = QRectF()
        self.painted = False
        if screen_gl:
            from PySide6.QtOpenGLWidgets import QOpenGLWidget
            from .gl import ScreenPainter
            self.setViewport(QOpenGLWidget())
            self.setViewportUpdateMode(QGraphicsView.ViewportUpdateMode.FullViewportUpdate)
            self.painter_gl = ScreenPainter()
        self.setScene(QGraphicsScene(self))
        self.item = self.scene().addPixmap(QPixmap())
        self.setRenderHint(QPainter.RenderHint.SmoothPixmapTransform)
        self.setTransformationAnchor(QGraphicsView.ViewportAnchor.AnchorUnderMouse)
        self.setMouseTracking(True)
        self.setFrameShape(QGraphicsView.Shape.NoFrame)
        self.auto_fit = True
        self.annotate = False
        self.wipe_mode = ''
        self._wiping = False
        self._scrub_origin = None
        self._scrub_width = 1
        self._scrubbing = False
        self._pan_point = None
        self._pan_button = None
        self.safe_area = False
        self.grid = False
        self._path = None
        self._points = []
        self._marks = []
        tile = QPixmap(32, 32)
        tile.fill(QColor('#181b20'))
        p = QPainter(tile)
        p.fillRect(0, 0, 16, 16, QColor('#22262c'))
        p.fillRect(16, 16, 16, 16, QColor('#22262c'))
        p.end()
        self.setBackgroundBrush(QBrush(tile))

    def has_frame(self):
        return not self.frame_rect.isEmpty()

    def _set_frame(self, w, h):
        self.frame_rect = QRectF(0, 0, w, h)
        self.scene().setSceneRect(self.frame_rect)
        if self.auto_fit:
            self.fit()

    def set_pixels(self, rgb, image=None):
        h, w = rgb.shape[:2]
        if image is None:
            image = display_image(rgb)
        self.texture = None
        self.item.setPixmap(QPixmap.fromImage(image))
        self._set_frame(w, h)

    def set_texture(self, glo, w, h):
        """GPU 스레드가 만든 공유 표시 텍스처를 그린다(screen_gl 전용)."""
        if not self.item.pixmap().isNull():
            self.item.setPixmap(QPixmap())
        self.texture = (glo, (w, h))
        self._set_frame(w, h)
        self.viewport().update()

    def clear_pixels(self):
        self.texture = None
        self.item.setPixmap(QPixmap())
        self.frame_rect = QRectF()
        self.scene().setSceneRect(QRectF())
        self.set_marks([])

    def fit(self):
        if self.has_frame():
            self.fitInView(self.frame_rect, Qt.AspectRatioMode.KeepAspectRatio)

    def showEvent(self, event):
        super().showEvent(event)
        # 숨긴 동안 바뀐 표시 텍스처를 다시 그린다(OpenGL 화면은 숨긴 동안의 갱신 요청을 잃는다).
        self.viewport().update()

    def drawBackground(self, painter, rect):
        self.painted = True
        super().drawBackground(painter, rect)
        if self.texture is None:
            return
        glo, size = self.texture
        area = self.viewportTransform().mapRect(self.frame_rect)
        ratio = self.viewport().devicePixelRatioF()
        width, height = round(self.viewport().width() * ratio), round(self.viewport().height() * ratio)
        x, y = area.left() * ratio, area.top() * ratio
        w, h = area.width() * ratio, area.height() * ratio
        painter.beginNativePainting()
        try:
            self.painter_gl.draw(glo, size, (x, height - y - h, w, h), (width, height))
        finally:
            painter.endNativePainting()

    def resizeEvent(self, event):
        super().resizeEvent(event)
        if self.auto_fit:
            self.fit()

    def wheelEvent(self, event):
        self.zoom(1.15 if event.angleDelta().y() > 0 else 1 / 1.15)
        event.accept()

    def zoom(self, factor):
        self.auto_fit = False
        if .01 < self.transform().m11() * factor < 128:
            self.scale(factor, factor)

    def mousePressEvent(self, event):
        point = self.mapToScene(event.position().toPoint())
        left = event.button() == Qt.MouseButton.LeftButton
        modifiers = event.modifiers()
        if event.button() == Qt.MouseButton.MiddleButton or (left and modifiers == Qt.KeyboardModifier.AltModifier):
            self._pan_point = event.position()
            self._pan_button = event.button()
            self.viewport().setCursor(Qt.CursorShape.ClosedHandCursor)
            event.accept()
        elif left and self.annotate:
            self._points = [[point.x(), point.y()]]
            self._path = QPainterPath(point)
            self._path_item = self.scene().addPath(self._path, QPen(QColor('#ffb454'), 2))
            self._marks.append(self._path_item)
            event.accept()
        elif (left
              and self.wipe_mode in ('와이프', '가로 와이프', '4분할')
              and modifiers & Qt.KeyboardModifier.ShiftModifier):
            self._wiping = True
            self.move_wipe(point)
            event.accept()
        elif left and modifiers == Qt.KeyboardModifier.NoModifier and self.has_frame():
            self._scrub_origin = event.position()
            self._scrub_width = max(1, self.viewport().width())
            event.accept()
        else:
            super().mousePressEvent(event)

    def mouseMoveEvent(self, event):
        p = self.mapToScene(event.position().toPoint())
        if self._pan_point is not None and event.buttons() & self._pan_button:
            movement = event.position() - self._pan_point
            self._pan_point = event.position()
            self.horizontalScrollBar().setValue(self.horizontalScrollBar().value() - round(movement.x()))
            self.verticalScrollBar().setValue(self.verticalScrollBar().value() - round(movement.y()))
            event.accept()
        elif self._scrub_origin is not None and event.buttons() & Qt.MouseButton.LeftButton:
            movement = event.position() - self._scrub_origin
            if (not self._scrubbing and abs(movement.x()) >= self.scrub_threshold
                    and abs(movement.x()) >= 1.5 * abs(movement.y())):
                self._scrubbing = True
                self.viewport().setCursor(Qt.CursorShape.SizeHorCursor)
                self.scrub_started.emit()
            if self._scrubbing:
                self.scrub_moved.emit(movement.x() / self._scrub_width)
            event.accept()
        elif self._wiping:
            self.move_wipe(p)
            event.accept()
        elif self._path is not None:
            self._points.append([p.x(), p.y()])
            self._path.lineTo(p)
            self._path_item.setPath(self._path)
            event.accept()
        else:
            self.pixel.emit(int(p.x()), int(p.y()))
            super().mouseMoveEvent(event)

    def mouseReleaseEvent(self, event):
        left = event.button() == Qt.MouseButton.LeftButton
        if event.button() == self._pan_button:
            self._pan_point = self._pan_button = None
            self.viewport().unsetCursor()
            event.accept()
        elif left and self._scrub_origin is not None:
            fraction = (event.position().x() - self._scrub_origin.x()) / self._scrub_width
            scrubbing = self._scrubbing
            self.reset_scrub()
            if scrubbing:
                self.scrub_finished.emit(fraction)
            event.accept()
        elif left and self._wiping:
            self._wiping = False
            event.accept()
        elif left and self._path is not None:
            self.stroke_finished.emit(self._points)
            self._path = None
            event.accept()
        else:
            super().mouseReleaseEvent(event)

    def reset_scrub(self):
        self._scrub_origin = None
        self._scrubbing = False
        self.viewport().unsetCursor()

    def viewportEvent(self, event):
        if event.type() in (QEvent.Type.UngrabMouse, QEvent.Type.Hide):
            if self._scrub_origin is not None:
                scrubbing = self._scrubbing
                self.reset_scrub()
                if scrubbing:
                    self.scrub_cancelled.emit()
            if self._pan_point is not None:
                self._pan_point = self._pan_button = None
                self.viewport().unsetCursor()
        return super().viewportEvent(event)

    def move_wipe(self, point):
        self.wipe_changed.emit(point.x() / max(1, self.frame_rect.width()),
                               point.y() / max(1, self.frame_rect.height()))

    def set_marks(self, strokes):
        for mark in self._marks:
            self.scene().removeItem(mark)
        self._marks.clear()
        for points in strokes:
            if not points:
                continue
            path = QPainterPath(QPointF(*points[0]))
            for p in points[1:]:
                path.lineTo(QPointF(*p))
            item = self.scene().addPath(path, QPen(QColor('#ffb454'), 2))
            item.setZValue(10)
            self._marks.append(item)

    def drawForeground(self, painter, rect):
        r = self.frame_rect
        painter.setPen(QPen(QColor(180, 220, 245, 150), 0))
        if self.safe_area:
            for margin in (.05, .1):
                painter.drawRect(r.adjusted(r.width() * margin, r.height() * margin, -r.width() * margin, -r.height() * margin))
        if self.grid:
            for v in (1/3, 2/3):
                painter.drawLine(QPointF(r.width() * v, 0), QPointF(r.width() * v, r.height()))
                painter.drawLine(QPointF(0, r.height() * v), QPointF(r.width(), r.height() * v))


class Timeline(QWidget):
    seek = Signal(int)

    def __init__(self):
        super().__init__()
        self.layers = []
        self.first, self.last, self.frame = 1, 48, 1
        self.work_first, self.work_last = 1, 48
        self.setMinimumHeight(100)
        self.setMaximumHeight(190)

    def paintEvent(self, event):
        p = QPainter(self)
        p.fillRect(self.rect(), QColor('#15181e'))
        left, width = 145, max(1, self.width() - 160)
        length = max(1, self.last - self.first + 1)
        def x(frame): return left + (frame - self.first) / length * width
        p.fillRect(QRectF(x(self.work_first), 0, max(1, x(self.work_last + 1) - x(self.work_first)), self.height()), QColor('#1c2732'))
        p.setPen(QColor('#8a96a8'))
        for i in range(11):
            f = round(self.first + i / 10 * (length - 1))
            p.drawText(int(x(f)), 16, str(f))
        for index, layer in enumerate(self.layers[-5:]):
            y = 29 + index * 27
            p.setPen(QColor('#b3bdcb'))
            p.drawText(10, y + 16, layer.name[:18])
            start, end = layer.in_frame + layer.offset, layer.out_frame + layer.offset
            p.fillRect(QRectF(x(start), y, max(3, x(end + 1) - x(start)), 20), QColor('#307665' if layer.visible else '#353b45'))
        p.setPen(QPen(QColor('#ffb454'), 2))
        p.drawLine(int(x(self.frame)), 0, int(x(self.frame)), self.height())
        p.end()

    def _seek(self, event):
        f = self.first + round((event.position().x() - 145) / max(1, self.width() - 160) * (self.last - self.first + 1))
        self.seek.emit(max(self.first, min(self.last, f)))

    def mousePressEvent(self, event): self._seek(event)
    def mouseMoveEvent(self, event):
        if event.buttons() & Qt.MouseButton.LeftButton:
            self._seek(event)
