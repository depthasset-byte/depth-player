from __future__ import annotations

import numpy as np
from PySide6.QtCore import Qt, Signal, QRectF, QPointF
from PySide6.QtGui import QColor, QPainter, QPen, QPixmap, QImage, QPainterPath, QBrush
from PySide6.QtWidgets import QGraphicsView, QGraphicsScene, QGraphicsPathItem, QWidget


class Viewer(QGraphicsView):
    pixel = Signal(int, int)
    stroke_finished = Signal(list)
    wipe_changed = Signal(float, float)

    def __init__(self):
        super().__init__()
        self.setScene(QGraphicsScene(self))
        self.item = self.scene().addPixmap(QPixmap())
        self.setRenderHint(QPainter.RenderHint.SmoothPixmapTransform)
        self.setTransformationAnchor(QGraphicsView.ViewportAnchor.AnchorUnderMouse)
        self.setDragMode(QGraphicsView.DragMode.ScrollHandDrag)
        self.setMouseTracking(True)
        self.setFrameShape(QGraphicsView.Shape.NoFrame)
        self.auto_fit = True
        self.annotate = False
        self.wipe_mode = ''
        self._wiping = False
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

    def set_pixels(self, rgb):
        h, w = rgb.shape[:2]
        image = QImage(rgb.data, w, h, rgb.strides[0], QImage.Format.Format_RGB888).copy()
        self.item.setPixmap(QPixmap.fromImage(image))
        self.scene().setSceneRect(QRectF(0, 0, w, h))
        if self.auto_fit:
            self.fit()

    def clear_pixels(self):
        self.item.setPixmap(QPixmap())
        self.scene().setSceneRect(QRectF())
        self.set_marks([])

    def fit(self):
        if not self.item.pixmap().isNull():
            self.fitInView(self.item.boundingRect(), Qt.AspectRatioMode.KeepAspectRatio)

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
        if event.button() == Qt.MouseButton.LeftButton and self.annotate:
            self._points = [[point.x(), point.y()]]
            self._path = QPainterPath(point)
            self._path_item = self.scene().addPath(self._path, QPen(QColor('#ffb454'), 2))
            self._marks.append(self._path_item)
            event.accept()
        elif (event.button() == Qt.MouseButton.LeftButton
              and self.wipe_mode in ('와이프', '가로 와이프', '4분할')
              and event.modifiers() & Qt.KeyboardModifier.ShiftModifier):
            self._wiping = True
            self.move_wipe(point)
            event.accept()
        else:
            super().mousePressEvent(event)

    def mouseMoveEvent(self, event):
        p = self.mapToScene(event.position().toPoint())
        self.pixel.emit(int(p.x()), int(p.y()))
        if self._wiping:
            self.move_wipe(p)
            event.accept()
        elif self._path is not None:
            self._points.append([p.x(), p.y()])
            self._path.lineTo(p)
            self._path_item.setPath(self._path)
            event.accept()
        else:
            super().mouseMoveEvent(event)

    def mouseReleaseEvent(self, event):
        if self._wiping:
            self._wiping = False
            event.accept()
        elif self._path is not None:
            self.stroke_finished.emit(self._points)
            self._path = None
            event.accept()
        else:
            super().mouseReleaseEvent(event)

    def move_wipe(self, point):
        self.wipe_changed.emit(point.x() / max(1, self.item.pixmap().width()),
                               point.y() / max(1, self.item.pixmap().height()))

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
        r = self.item.boundingRect()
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
