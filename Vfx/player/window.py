from __future__ import annotations

import copy
import json
import os
import time
import threading
import traceback
from contextlib import contextmanager
from dataclasses import asdict, fields
from pathlib import Path

import numpy as np
import av
import OpenImageIO as oiio
import PyOpenColorIO as ocio
from PIL import Image, ImageDraw
from PySide6.QtCore import Qt, QEvent, QObject, Signal, QRunnable, QThreadPool, QTimer, QUrl, QStandardPaths
from PySide6.QtGui import QAction, QKeySequence, QImage, QDesktopServices, QFontDatabase, QFont
from PySide6.QtWidgets import (
    QApplication, QMainWindow, QWidget, QVBoxLayout, QHBoxLayout, QLabel, QPushButton,
    QComboBox, QDoubleSpinBox, QSpinBox, QSlider, QCheckBox, QFileDialog, QDockWidget,
    QListWidget, QListWidgetItem, QFormLayout, QTabWidget, QTextEdit, QMessageBox,
    QInputDialog, QProgressDialog, QScrollArea, QAbstractItemView,
)

from .media import Source, Decoder
from .render import COLOR_CHANNELS, Layer, View, Renderer, load_ocio
from .widgets import Viewer, Timeline, display_image
from .gpu import GpuService,eligible,fallback_reason
from . import gl
from .prefetch import MAX_AHEAD, Prefetcher, frame_bytes, upcoming_frames
from .atomic import atomic_json


DISPLAY_CHANNELS = ['RGB', 'R', 'G', 'B', 'A', 'L', 'Z', 'R 색상', 'G 색상', 'B 색상']
COMPARE_MODES = ['합성', 'A만', 'B만', '와이프', '가로 와이프', '나란히', '4분할', '차이', '스테레오 적색·청록']


class JobSignals(QObject):
    done = Signal(object)
    failed = Signal(str)
    progress = Signal(int)


class Job(QRunnable):
    def __init__(self, fn):
        super().__init__()
        self.fn, self.signals = fn, JobSignals()

    def run(self):
        try:
            self.signals.done.emit(self.fn(self.signals.progress.emit))
        except Exception:
            self.signals.failed.emit(traceback.format_exc())


STYLE = '''
QMainWindow,QWidget {background:#161a20;color:#cdd5df;font-family:'Malgun Gothic';font-size:12px;}
QMenuBar,QToolBar {background:#202630;border:0;padding:5px;}
QMenuBar::item:selected,QMenu::item:selected {background:#334253;}
QDockWidget::title {background:#232b36;padding:9px;font-weight:600;}
QPushButton {background:#2a3442;border:1px solid #3a4758;border-radius:5px;padding:7px 11px;}
QPushButton:hover {background:#35465a;} QPushButton:checked {background:#266d5b;border-color:#4bba91;}
QLineEdit,QSpinBox,QDoubleSpinBox,QComboBox,QTextEdit {background:#11161d;border:1px solid #344050;border-radius:3px;padding:4px;}
QListWidget {background:#141920;border:0;outline:0;} QListWidget::item {padding:11px 6px;border-bottom:1px solid #252d38;}
QListWidget::item:selected {background:#263d48;border-left:3px solid #4dd6a5;}
QTabBar::tab {background:#222b36;padding:8px;} QTabBar::tab:selected {border-bottom:2px solid #4dd6a5;}
QSlider::groove:horizontal {background:#35404f;height:5px;} QSlider::handle:horizontal {background:#4dd6a5;width:12px;margin:-4px 0;border-radius:5px;}
QStatusBar {background:#11161b;color:#92a0b3;} QToolTip {background:#263544;color:white;border:1px solid #5e768d;}
QGroupBox {border:1px solid #35404f;border-radius:5px;margin-top:12px;padding-top:15px;}
QGroupBox::title {subcontrol-origin:margin;left:8px;}
'''



class GpuDisplay:
    """GPU가 화면에 바로 그린 프레임. 픽셀은 저장·복사할 때만 읽어온다(display_pixels)."""

    def __init__(self, token, size):
        self.token = token
        self.size = size

    @property
    def shape(self):
        return (self.size[1], self.size[0], 3)

class PlayerWindow(QMainWindow):
    frame_presented=Signal(int,float,str)
    def __init__(self, host_session=None):
        super().__init__()
        self.host_session = host_session
        self.host_shutdown = False
        self.returning = False
        self.cancel_background = None
        self.undo_stack, self.redo_stack = [], []
        font=Path(os.environ.get('WINDIR','C:/Windows'))/'Fonts'/'malgun.ttf'
        if not QFontDatabase.families() and font.exists():QFontDatabase.addApplicationFont(str(font))
        QApplication.setFont(QFont('Malgun Gothic',9))
        self.setWindowTitle('뎁스플레이어 · VFX')
        self.resize(1500, 940)
        self.setMinimumSize(1000, 680)
        self.setStyleSheet(STYLE)
        self.setAcceptDrops(True)
        self.layers = []
        self.view = View()
        self.renderer = Renderer()
        self.gpu_allowed = os.environ.get('DEPTH_PLAYER_GPU','1')!='0'
        # 화면 직접 표시: GPU 스레드의 표시 텍스처를 뷰어가 공유해서 그린다. 안 되면 기존 QPixmap 표시.
        self.screen_gl = False
        self.gl_context = None
        if self.gpu_allowed and gl.screen_gl_available():
            try:
                self.gl_context = gl.WorkerContext()
                self.screen_gl = True
            except Exception:
                self.gl_context = None
        self.gpu = GpuService(self.renderer.decoder, context=self.gl_context)
        self.prefetcher = Prefetcher(self.renderer.decoder)
        self.gpu_enabled = self.gpu_allowed
        self.gpu_error = ''
        self.gpu_limit_mb = 512
        self.last_gpu = None
        self.pool = QThreadPool(self)
        self.pool.setMaxThreadCount(1)
        self.frame, self.first, self.last = 1, 1, 48
        self.direction, self.playing = 1, False
        self.scrub_origin = None
        self.scrub_target = None
        self.scrub_direction = None
        self.scrub_timer = QTimer(self)
        self.scrub_timer.setSingleShot(True)
        self.scrub_timer.setInterval(50)
        self.scrub_timer.timeout.connect(self.preview_scrub_frame)
        self.busy, self.pending = False, False
        self.serial = 0
        self.rendered_serial = -1
        self._defer_rendering = False
        self.last_image = None
        self.last_display = None
        self.cloaked = False
        self.annotations = {}
        self.project_path = None
        self.dirty = False
        self.jobs = set()
        self._updating = False
        self.audio_player = None
        self.audio_output = None
        self.audio_active = False
        self.audio_layer = None
        self.timer = QTimer(self)
        self.timer.setSingleShot(True)
        self.timer.setTimerType(Qt.TimerType.PreciseTimer)
        self.timer.timeout.connect(self.tick)
        self._build_ui()
        self._menus()
        self.refresh_layers()
        self.sync_ocio_controls()
        if self.host_session:
            QApplication.instance().installEventFilter(self)
        self.statusBar().showMessage('파일을 끌어 놓거나 Ctrl+L로 영상·시퀀스를 추가하세요.')

    def eventFilter(self, obj, event):
        kind = event.type()
        if (self.host_session and kind in (QEvent.Type.ShortcutOverride, QEvent.Type.KeyPress)
                and isinstance(obj, QWidget) and obj.window() is self
                and event.key() == Qt.Key.Key_Tab
                and event.modifiers() == Qt.KeyboardModifier.NoModifier):
            event.accept()
            if kind == QEvent.Type.KeyPress and not event.isAutoRepeat():
                self.return_to_video()
            return True
        return super().eventFilter(obj, event)

    def return_to_video(self, action='video'):
        if self.returning:
            return
        self.prepare_host_exit()
        if self.host_session.resident:
            self.host_session.suspend(action)
        else:
            self.finish_return()

    def prepare_host_exit(self):
        self.returning = True
        self.end_viewer_scrub()
        self.stop()
        self.pending = False
        self.watch_timer.stop()
        self.mode_checkbox.setEnabled(False)
        if self.cancel_background:
            self.cancel_background()

    def shutdown_host(self):
        self.host_shutdown = True
        self.prepare_host_exit()
        self.finish_return()

    def warm_up(self):
        """대기 중에 GPU 컨텍스트와 셰이더를 미리 만들어 첫 프레임 표시를 줄인다. 실패하면 첫 표시 때 기존처럼 처리한다."""
        if not self.gpu_enabled or self.gpu_error:
            return
        def run(progress):
            try:self.gpu.call('set_limit',self.gpu_limit_mb,timeout=30)
            except Exception:pass
        self.pool.start(Job(run))

    def prime_window(self):
        """대기 중에 창을 보이지 않게(DWM 가림) 한 번 띄웠다 숨긴다.

        처음 창을 띄울 때의 비용(창·레이아웃·OpenGL 화면 준비)을 미리 치러, Tab을 누르면 창만 보이게 한다.
        가린 창은 화면·작업 표시줄에 나타나지 않는다. 실패하면 아무것도 하지 않는다.
        """
        if os.name != 'nt' or self.isVisible() or getattr(self, 'primed', False) or self.cloaked:
            return
        if QApplication.platformName() != 'windows' or not self.set_cloak(True):
            return
        self.primed = True
        self.setAttribute(Qt.WidgetAttribute.WA_ShowWithoutActivating, True)
        self.show()
        began = time.monotonic()

        def finish():
            if self.cloaked and not self.viewer.painted and time.monotonic() - began < 5:
                QTimer.singleShot(30, finish)
                return
            if self.cloaked:
                session = self.host_session
                if session is None or not session.active:
                    self.hide()
                self.set_cloak(False)
        QTimer.singleShot(30, finish)

    def set_cloak(self, on):
        """Windows DWM 창 가림(DWMWA_CLOAK). 가린 창은 보이지도, 작업 표시줄에 나오지도 않는다."""
        try:
            import ctypes
            value = ctypes.c_int(1 if on else 0)
            if ctypes.WinDLL('dwmapi').DwmSetWindowAttribute(int(self.winId()), 13, ctypes.byref(value), 4) != 0:
                return False
        except Exception:
            return False
        self.cloaked = on
        return True

    def reveal(self):
        """창을 보인다. 미리 띄우기 중이라 가려져 있으면 가림만 푼다."""
        if self.cloaked:
            self.set_cloak(False)
        if not self.isVisible():
            self.show()
        if os.environ.get('DEPTH_PLAYER_SHOW_BEHIND') == '1':
            # 측정·시험용: 사용자 작업을 가리지 않게 맨 뒤로 보낸다.
            self.lower()

    def release_host_caches(self):
        """대기 중인 상주 창의 원본·GPU 캐시를 비운다. 작업이 남아 있으면 False."""
        if self.busy or self.jobs or self.pool.activeThreadCount():
            return False
        self.prefetcher.cancel()
        self.renderer.decoder.clear()
        if self.gpu.thread is not None:
            try:self.gpu.call('clear',timeout=5)
            except Exception:pass
        return True

    def resume_host(self):
        self.returning = False
        self.mode_checkbox.blockSignals(True)
        self.mode_checkbox.setChecked(True)
        self.mode_checkbox.blockSignals(False)
        self.mode_checkbox.setEnabled(True)
        self.watch_timer.start()

    def reset_host_workspace(self):
        self.layers.clear()
        self.view = View()
        self.project_path = None
        self.annotations.clear()
        self.undo_stack.clear()
        self.redo_stack.clear()
        self.last_display = self.last_image = self.last_gpu = None
        self.rendered_serial = -1
        self.serial += 1
        self.pending = False
        if hasattr(self, 'last_error'):
            del self.last_error
        self.dirty = False
        self.viewer.clear_pixels()
        self.info_label.setText('시퀀스 검수 · 부동소수점 합성')
        self.statusBar().showMessage('파일을 끌어 놓거나 Ctrl+L로 영상·시퀀스를 추가하세요.')
        self.repeat.setCurrentIndex(0)
        self.fps.setValue(24)
        self.auto_update.setChecked(False)
        self.audio_check.setChecked(False)
        self.refresh_layers(-1)
        self.sync_view_controls()
        self.update_range()

    def finish_return(self):
        if self.pool.activeThreadCount() or self.busy:
            QTimer.singleShot(30, self.finish_return)
            return
        if self.close() and self.host_shutdown:
            QApplication.instance().quit()

    def button(self, text, callback, tip='', check=False):
        b = QPushButton(text)
        b.setToolTip(tip)
        b.setCheckable(check)
        b.clicked.connect(callback)
        return b

    def _build_ui(self):
        center = QWidget()
        layout = QVBoxLayout(center)
        layout.setContentsMargins(10, 8, 10, 8)
        header = QHBoxLayout()
        brand = QLabel('뎁스플레이어')
        brand.setStyleSheet('font-size:18px;font-weight:700;letter-spacing:2px;color:#e1e9f3;')
        header.addWidget(brand)
        header.addStretch()
        self.info_label = QLabel('시퀀스 검수 · 부동소수점 합성')
        header.addWidget(self.info_label)
        self.mode_checkbox = QCheckBox('VFX 모드')
        self.mode_checkbox.setChecked(True)
        if self.host_session:
            self.mode_checkbox.setToolTip('Tab · 영상 모드로 돌아가기')
            self.mode_checkbox.toggled.connect(lambda active: None if active else self.return_to_video())
        else:
            self.mode_checkbox.setEnabled(False)
        header.addWidget(self.mode_checkbox)
        layout.addLayout(header)
        tools = QHBoxLayout()
        self.channel = QComboBox()
        self.channel.addItems(DISPLAY_CHANNELS)
        self.channel.setToolTip('R/G/B/A · 휘도 Alt+L · 깊이 Z')
        self.channel.currentTextChanged.connect(lambda t: self.view_change('channel', t))
        tools.addWidget(self.channel)
        self.display_space = QComboBox()
        self.display_space.addItems(['sRGB', 'Linear'])
        self.display_space.currentTextChanged.connect(lambda t: self.view_change('display', t))
        tools.addWidget(self.display_space)
        tools.addWidget(QLabel('노출'))
        self.global_exposure = QDoubleSpinBox()
        self.global_exposure.setRange(-20, 20)
        self.global_exposure.setSingleStep(.25)
        self.global_exposure.valueChanged.connect(lambda v: self.view_change('exposure', v))
        tools.addWidget(self.global_exposure)
        tools.addWidget(QLabel('감마'))
        self.global_gamma = QDoubleSpinBox()
        self.global_gamma.setRange(.05, 8)
        self.global_gamma.setValue(1)
        self.global_gamma.setSingleStep(.1)
        self.global_gamma.valueChanged.connect(lambda v: self.view_change('gamma', v))
        tools.addWidget(self.global_gamma)
        tools.addStretch()
        tools.addWidget(self.button('OCIO 설정', self.open_ocio))
        tools.addWidget(self.button('화면 맞춤', self.fit_view, 'F8 · 휠로 확대 · Alt+드래그로 화면 이동'))
        tools.addWidget(self.button('1:1', self.one_to_one))
        self.draw_button = self.button('펜', self.toggle_pen, '현재 프레임에 주석 그리기', True)
        tools.addWidget(self.draw_button)
        tools.addWidget(self.button('주석 지우기', self.clear_annotations))
        layout.addLayout(tools)
        self.viewer = Viewer(screen_gl=self.screen_gl)
        self.viewer.setToolTip('좌우 드래그로 프레임 이동 · 가운데 버튼 또는 Alt+드래그로 화면 이동')
        self.viewer.pixel.connect(self.pixel_probe)
        self.viewer.stroke_finished.connect(self.add_annotation)
        self.viewer.wipe_changed.connect(self.move_wipe)
        self.viewer.scrub_started.connect(self.start_viewer_scrub)
        self.viewer.scrub_moved.connect(self.move_viewer_scrub)
        self.viewer.scrub_finished.connect(self.end_viewer_scrub)
        self.viewer.scrub_cancelled.connect(self.end_viewer_scrub)
        layout.addWidget(self.viewer, 1)
        self.pixel_label = QLabel('좌표 —  |  장면 선형 RGBA —')
        self.pixel_label.setStyleSheet('color:#8c9bb0;font-family:Consolas;padding:4px;')
        layout.addWidget(self.pixel_label)
        compare = QHBoxLayout()
        self.compare = QComboBox()
        self.compare.addItems(COMPARE_MODES)
        self.compare.currentTextChanged.connect(lambda t: self.view_change('compare', t))
        compare.addWidget(QLabel('비교'))
        compare.addWidget(self.compare)
        self.compare_inputs = {}
        for label in 'ABCD':
            key = label.lower()
            caption, combo = QLabel(label), QComboBox()
            self.compare_inputs[key] = caption, combo
            compare.addWidget(caption)
            compare.addWidget(combo, 1)
            combo.currentIndexChanged.connect(lambda n, key=key: self.view_change(key, n))
        self.compare_a = self.compare_inputs['a'][1]
        self.compare_b = self.compare_inputs['b'][1]
        self.wipe_slider = QSlider(Qt.Orientation.Horizontal)
        self.wipe_slider.setRange(0, 100)
        self.wipe_slider.setValue(50)
        self.wipe_slider.setToolTip('와이프 위치 · Shift+드래그로 이동')
        self.wipe_slider.valueChanged.connect(lambda v: self.view_change('wipe', v / 100))
        compare.addWidget(self.wipe_slider, 1)
        self.wipe_y_slider = QSlider(Qt.Orientation.Horizontal)
        self.wipe_y_slider.setRange(0, 100)
        self.wipe_y_slider.setValue(50)
        self.wipe_y_slider.setToolTip('위아래 경계')
        self.wipe_y_slider.valueChanged.connect(lambda v: self.view_change('wipe_y', v / 100))
        compare.addWidget(self.wipe_y_slider, 1)
        self.update_compare_controls()
        layout.addLayout(compare)
        self.timeline = Timeline()
        self.timeline.seek.connect(self.seek)
        layout.addWidget(self.timeline)
        transport = QHBoxLayout()
        for text, callback, tip in [('|◀', lambda: self.seek(self.work_in.value()), 'Home'), ('◀', lambda: self.step(-1), 'Left'), ('역재생', lambda: self.play(-1), ','), ('재생 / 정지', lambda: self.play(1), 'Space'), ('▶', lambda: self.step(1), 'Right'), ('▶|', lambda: self.seek(self.work_out.value()), 'End')]:
            transport.addWidget(self.button(text, callback, tip))
        self.frame_spin = QSpinBox()
        self.frame_spin.setRange(-10000000, 10000000)
        self.frame_spin.setValue(1)
        self.frame_spin.valueChanged.connect(self.seek)
        transport.addWidget(self.frame_spin)
        self.timecode = QLabel('00:00:00:00')
        transport.addWidget(self.timecode)
        self.fps = QDoubleSpinBox()
        self.fps.setRange(1, 240)
        self.fps.setDecimals(3)
        self.fps.setValue(24)
        self.fps.valueChanged.connect(self.change_fps)
        transport.addWidget(self.fps)
        transport.addWidget(QLabel('fps'))
        self.repeat = QComboBox()
        self.repeat.addItems(['반복', '핑퐁', '한 번'])
        transport.addWidget(self.repeat)
        self.work_in, self.work_out = QSpinBox(), QSpinBox()
        for label, spin, value in [('시작', self.work_in, 1), ('끝', self.work_out, 48)]:
            transport.addWidget(QLabel(label))
            spin.setRange(-10000000, 10000000)
            spin.setValue(value)
            spin.valueChanged.connect(self.update_timeline)
            transport.addWidget(spin)
        layout.addLayout(transport)
        self.setCentralWidget(center)
        layer_dock = QDockWidget('레이어 / 소스', self)
        layer_dock.setMinimumWidth(230)
        layer_widget = QWidget()
        lv = QVBoxLayout(layer_widget)
        lv.setContentsMargins(5, 8, 5, 8)
        lv.addWidget(self.button('+ 시퀀스·동영상 추가', self.open_files, 'Ctrl+L'))
        self.layer_list = QListWidget()
        self.layer_list.setSelectionMode(QAbstractItemView.SelectionMode.ExtendedSelection)
        self.layer_list.currentRowChanged.connect(self.select_layer)
        self.layer_list.itemChanged.connect(self.layer_visibility)
        lv.addWidget(self.layer_list)
        row = QHBoxLayout()
        for text, cb in [('위로', lambda: self.move_layer(-1)), ('아래로', lambda: self.move_layer(1)), ('복제', self.duplicate_layer), ('삭제', self.remove_layer)]:
            row.addWidget(self.button(text, cb))
        lv.addLayout(row)
        self.cache_label = QLabel('원본 캐시: 0 MB / 2048 MB')
        self.cache_label.setWordWrap(True)
        lv.addWidget(self.cache_label)
        row = QHBoxLayout()
        row.addWidget(self.button('캐시 채우기', self.preload))
        row.addWidget(self.button('비우기', self.clear_cache))
        lv.addLayout(row)
        self.cache_mb = QSpinBox()
        self.cache_mb.setRange(64, 32768)
        self.cache_mb.setValue(2048)
        self.cache_mb.setSuffix(' MB')
        self.cache_mb.valueChanged.connect(self.cache_limit)
        lv.addWidget(self.cache_mb)
        self.auto_update = QCheckBox('렌더 파일 변경 감지')
        lv.addWidget(self.auto_update)
        self.engine_choice=QComboBox()
        self.engine_choice.addItems(['자동 · GPU 우선','CPU 참조 경로'])
        if not self.gpu_allowed:self.engine_choice.setCurrentIndex(1)
        self.engine_choice.currentIndexChanged.connect(self.engine_changed)
        lv.addWidget(self.engine_choice)
        self.gpu_cache_mb=QSpinBox();self.gpu_cache_mb.setRange(64,8192);self.gpu_cache_mb.setValue(512);self.gpu_cache_mb.setSuffix(' MB GPU')
        self.gpu_cache_mb.setToolTip('GPU 소스 텍스처 캐시 한도입니다. 합성 대상 버퍼는 별도 메모리를 사용합니다.')
        self.gpu_cache_mb.valueChanged.connect(self.gpu_limit_changed)
        lv.addWidget(self.gpu_cache_mb)
        self.engine_label=QLabel('GPU는 첫 지원 프레임에서 초기화됩니다.')
        self.engine_label.setWordWrap(True);self.engine_label.setStyleSheet('color:#8c9bb0;')
        lv.addWidget(self.engine_label)
        self.audio_check = QCheckBox('동영상 오디오 동기 재생')
        self.audio_check.setToolTip('선택한 동영상 또는 첫 동영상의 오디오 시계에 맞춰 프레임을 표시합니다. 역재생은 무음입니다.')
        self.audio_check.toggled.connect(lambda _: self.stop())
        lv.addWidget(self.audio_check)
        self.volume = QSlider(Qt.Orientation.Horizontal)
        self.volume.setRange(0,100);self.volume.setValue(70)
        self.volume.setToolTip('오디오 음량')
        self.volume.valueChanged.connect(self.change_volume)
        lv.addWidget(self.volume)
        layer_dock.setWidget(layer_widget)
        self.addDockWidget(Qt.DockWidgetArea.LeftDockWidgetArea, layer_dock)
        self.layer_dock = layer_dock
        props = QDockWidget('속성 / 검사', self)
        props.setMinimumWidth(265)
        tabs = QTabWidget()
        self.property_tabs = tabs
        color = QWidget()
        form = QFormLayout(color)
        self.props = {}
        for name, label, low, high, step, value in [
            ('exposure','노출',-20,20,.25,0),('gamma','감마',.05,8,.1,1),('gain','게인',0,20,.1,1),
            ('lift','리프트',-4,4,.01,0),('contrast','대비',0,8,.1,1),('saturation','채도',0,5,.1,1),
            ('opacity','불투명도',0,1,.05,1),('scale','배율',.01,10,.1,1),('pixel_aspect','픽셀 종횡비',.1,4,.01,1),
            ('x','X 위치',-32000,32000,1,0),('y','Y 위치',-32000,32000,1,0),
            ('offset','시간 이동',-1000000,1000000,1,0),('in_frame','소스 인',-1000000,1000000,1,1),('out_frame','소스 아웃',-1000000,1000000,1,1)]:
            spin = QDoubleSpinBox() if name not in {'x','y','offset','in_frame','out_frame'} else QSpinBox()
            spin.setRange(low, high)
            spin.setSingleStep(step)
            spin.setValue(value)
            spin.valueChanged.connect(lambda v, key=name: self.layer_change(key, v))
            self.props[name] = spin
            form.addRow(label, spin)
        self.blend = QComboBox()
        for text, data in [('일반','normal'),('더하기','add'),('곱하기','multiply'),('스크린','screen'),('차이','difference')]: self.blend.addItem(text, data)
        self.blend.currentIndexChanged.connect(lambda _: self.layer_change('blend', self.blend.currentData()))
        form.addRow('합성', self.blend)
        for key, text in [('flip_x','좌우 반전'),('flip_y','상하 반전'),
                          ('premultiplied','입력 알파가 사전 곱셈됨'),('color_correction','색 보정 적용')]:
            check = QCheckBox(text)
            check.toggled.connect(lambda v, name=key: self.layer_change(name, v))
            self.props[key] = check
            form.addRow(check)
        color_scroll=QScrollArea();color_scroll.setWidgetResizable(True);color_scroll.setFrameShape(QScrollArea.Shape.NoFrame);color_scroll.setWidget(color)
        tabs.addTab(color_scroll, '레이어')
        channels = QWidget()
        cf = QFormLayout(channels)
        self.part_combo, self.group_combo, self.input_space = QComboBox(), QComboBox(), QComboBox()
        self.part_combo.currentIndexChanged.connect(self.change_part)
        self.group_combo.currentTextChanged.connect(lambda t: self.layer_change('group', '' if t == '기본 RGB' else t))
        self.input_space.addItems(['자동', 'Linear', 'sRGB'])
        self.input_space.currentTextChanged.connect(lambda t: self.layer_change('input_space', t))
        cf.addRow('EXR 파트', self.part_combo)
        cf.addRow('EXR 채널 묶음', self.group_combo)
        cf.addRow('입력 색공간', self.input_space)
        self.ocio_source, self.ocio_working, self.ocio_display, self.ocio_view = (QComboBox() for _ in range(4))
        self.ocio_source.currentIndexChanged.connect(lambda _: self.layer_change('ocio_input', self.ocio_source.currentData() or ''))
        self.ocio_working.currentTextChanged.connect(lambda value: self.change_ocio('ocio_input', value))
        self.ocio_display.currentTextChanged.connect(lambda value: self.change_ocio('ocio_display', value))
        self.ocio_view.currentTextChanged.connect(lambda value: self.change_ocio('ocio_view', value))
        for label, combo in [('OCIO 소스', self.ocio_source), ('OCIO 작업 공간', self.ocio_working),
                             ('OCIO 디스플레이', self.ocio_display), ('OCIO 뷰', self.ocio_view)]:
            cf.addRow(label, combo)
        cf.addRow(self.button('레이어 3D LUT 열기', self.open_lut))
        cf.addRow(self.button('레이어 LUT 해제', lambda: self.layer_change('lut', '')))
        cf.addRow(self.button('크롭 영역 설정', self.set_crop))
        cf.addRow(self.button('크롭 해제', lambda: self.layer_change('crop', [])))
        cf.addRow(self.button('OCIO 설정 열기', self.open_ocio))
        cf.addRow(self.button('OCIO 표시 해제', self.clear_ocio))
        self.ocio_label = QLabel('표시: 기본 sRGB 변환')
        self.ocio_label.setWordWrap(True)
        cf.addRow(self.ocio_label)
        self.depth_spins = {}
        for key, label in [('depth_near', 'Z 표시 최소'), ('depth_far', 'Z 표시 최대')]:
            spin = QDoubleSpinBox()
            spin.setRange(-1000000, 1000000)
            spin.setDecimals(4)
            spin.setValue(getattr(self.view, key))
            spin.valueChanged.connect(lambda value, key=key: self.view_change(key, value))
            self.depth_spins[key] = spin
            cf.addRow(label, spin)
        safe, grid = QCheckBox('세이프 영역'), QCheckBox('3분할 격자')
        safe.toggled.connect(lambda v: self.overlay('safe_area', v))
        grid.toggled.connect(lambda v: self.overlay('grid', v))
        cf.addRow(safe)
        cf.addRow(grid)
        tabs.addTab(channels, '채널·표시')
        self.metadata = QTextEdit()
        self.metadata.setReadOnly(True)
        tabs.addTab(self.metadata, '메타데이터')
        props.setWidget(tabs)
        self.addDockWidget(Qt.DockWidgetArea.RightDockWidgetArea, props)
        self.props_dock = props
        self.watch_timer = QTimer(self)
        self.watch_timer.timeout.connect(self.watch_files)
        self.watch_timer.start(1800)

    def action(self, menu, label, callback, shortcut=None):
        action = QAction(label, self)
        action.triggered.connect(lambda checked=False: callback())
        if shortcut:
            keys = (shortcut,) if isinstance(shortcut, str) else shortcut
            action.setShortcuts([QKeySequence(key) for key in keys])
        menu.addAction(action)
        return action

    def _menus(self):
        from .shortcuts import install_menus
        install_menus(self)

    def selected(self):
        i = self.layer_list.currentRow()
        return self.layers[i] if 0 <= i < len(self.layers) else None

    def selected_rows(self):
        return sorted(index.row() for index in self.layer_list.selectedIndexes())

    def selected_layers(self):
        return [self.layers[row] for row in self.selected_rows()]

    def clear_layer_selection(self):
        self.layer_list.setCurrentRow(-1)
        self.layer_list.clearSelection()

    def open_files(self, checked=False, sequence=True):
        filenames, _ = QFileDialog.getOpenFileNames(self, '시퀀스·동영상 선택', '', '영상·이미지 (*.exr *.dpx *.cin *.hdr *.tif *.tiff *.png *.jpg *.jpeg *.tga *.bmp *.sgi *.pic *.webp *.mov *.mp4 *.mkv *.avi *.mxf *.webm);;모든 파일 (*)')
        self.add_files(filenames, sequence)

    def add_files(self, filenames, sequence=True, report_errors=True):
        self.stop()
        initial_count = len(self.layers)
        errors, signatures = [], set()
        for filename in filenames:
            try:
                source = Source.open(filename, sequence)
                signature = os.path.normcase(source.files.get(source.first, source.path))
                if signature in signatures:
                    continue
                signatures.add(signature)
                if len(self.layers) == initial_count:
                    self.record_edit()
                offset = 0
                if self.layers:
                    anchor = self.layers[0]
                    offset = anchor.in_frame + anchor.offset - source.first
                    if source.kind == anchor.source.kind == 'sequence' and max(source.first, anchor.in_frame) <= min(source.last, anchor.out_frame):
                        offset = anchor.offset
                layer = Layer.create(source, offset)
                if source.kind == 'image':
                    layer.in_frame, layer.out_frame = self.first, self.last
                    layer.offset = 0
                self.layers.append(layer)
                if len(self.layers) == 1 and source.kind != 'image':
                    self.fps.setValue(source.fps)
            except Exception as exc:
                errors.append(f'{Path(filename).name}: {exc}')
        if initial_count < len(self.layers):
            for index, key in enumerate('abcd'):
                if initial_count <= index < len(self.layers):
                    setattr(self.view, key, index)
            self.dirty = True
            self.update_range(reset_work=not initial_count)
            self.refresh_layers(len(self.layers) - 1)
            self.seek(self.frame)
        if errors:
            if report_errors:
                QMessageBox.warning(self, '열지 못한 파일', '\n'.join(errors))
            else:
                self.statusBar().showMessage(errors[0])
        return initial_count < len(self.layers)

    def refresh_layers(self, selected=None):
        row = self.layer_list.currentRow() if selected is None else selected
        self._updating = True
        self.layer_list.blockSignals(True)
        self.layer_list.clear()
        for layer in self.layers:
            item = QListWidgetItem(layer.name)
            item.setFlags(item.flags() | Qt.ItemFlag.ItemIsUserCheckable)
            item.setCheckState(Qt.CheckState.Checked if layer.visible else Qt.CheckState.Unchecked)
            item.setToolTip(f'{layer.source.path}\n{layer.source.width}×{layer.source.height}  |  {layer.source.first}–{layer.source.last}')
            self.layer_list.addItem(item)
        for key, (_, combo) in self.compare_inputs.items():
            combo.clear()
            combo.addItems([f'{i+1} · {l.name}' for i,l in enumerate(self.layers)])
            target = min(max(0, getattr(self.view, key)), len(self.layers)-1)
            combo.setCurrentIndex(target)
            if target >= 0:
                setattr(self.view, key, target)
        self.layer_list.setCurrentRow(min(row, len(self.layers)-1))
        self.layer_list.blockSignals(False)
        self._updating = False
        self.select_layer(self.layer_list.currentRow())
        self.update_timeline()

    def select_layer(self, row):
        layer = self.selected()
        if not layer:
            self.metadata.setPlainText('소스를 추가하면 형식·채널·메타데이터가 표시됩니다.')
            self.ocio_source.setEnabled(False)
            if self.layers or self.last_display is not None:
                self.request_render()
            return
        self._updating = True
        for key, widget in self.props.items():
            value = getattr(layer, key)
            if isinstance(widget, QCheckBox): widget.setChecked(value)
            else: widget.setValue(value)
        self.blend.setCurrentIndex(max(0, self.blend.findData(layer.blend)))
        self.input_space.setCurrentText(layer.input_space)
        self.part_combo.clear()
        self.part_combo.addItems(layer.source.parts or ['기본 파트'])
        self.part_combo.setCurrentIndex(layer.part)
        self.update_channel_options(layer)
        self.sync_ocio_source()
        info = {'파일':layer.source.path,'종류':layer.source.kind,'크기':f'{layer.source.width} × {layer.source.height}',
                '프레임':f'{layer.source.first}–{layer.source.last}','파일 수':len(layer.source.files),
                '채널':layer.source.channels,'파트':layer.source.parts, 'LUT':layer.lut or '없음',**layer.source.metadata}
        self.metadata.setPlainText(json.dumps(info, ensure_ascii=False, indent=2))
        self._updating = False
        if self.view.channel not in DISPLAY_CHANNELS or self.view.channel == 'Z':
            self.request_render()

    def update_channel_options(self, layer, names=None):
        if names is None:
            names = layer.source.channels
            if layer.part:
                try:
                    pixels = self.renderer.decoder.get(layer.source, layer.in_frame, layer.part)
                    if pixels is not None:
                        names = pixels.names
                except (OSError, ValueError) as exc:
                    self.statusBar().showMessage(str(exc))
        current = self.channel.currentText()
        self.channel.clear()
        self.channel.addItems(DISPLAY_CHANNELS + [n for n in names if n not in DISPLAY_CHANNELS])
        self.channel.setCurrentText(current if self.channel.findText(current) >= 0 else 'RGB')
        self.view.channel = self.channel.currentText()
        self.group_combo.clear()
        self.group_combo.addItems(['기본 RGB'] + sorted({n.rsplit('.',1)[0] for n in names if '.' in n}))
        self.group_combo.setCurrentText(layer.group or '기본 RGB')

    def change_part(self, index):
        if self._updating or index < 0 or not self.selected(): return
        layer = self.selected()
        if layer.part == index:
            return
        self.record_edit()
        layer.part = index
        layer.group = ''
        try:
            pixels = self.renderer.decoder.get(layer.source, layer.in_frame, index)
            self._updating = True
            self.update_channel_options(layer, pixels.names if pixels is not None else None)
        except Exception as exc:
            self.statusBar().showMessage(str(exc))
        finally:
            self._updating = False
        self.dirty = True
        self.request_render()

    def layer_visibility(self, item):
        if self._updating: return
        row = self.layer_list.row(item)
        if self.layers[row].visible == (item.checkState() == Qt.CheckState.Checked):
            return
        self.record_edit()
        self.layers[row].visible = item.checkState() == Qt.CheckState.Checked
        self.dirty = True
        self.update_timeline()
        self.request_render()

    def layer_change(self, key, value):
        layer = self.selected()
        if self._updating or not layer or getattr(layer, key) == value:
            return
        if key == 'in_frame' and value > layer.out_frame or key == 'out_frame' and value < layer.in_frame:
            self.select_layer(self.layer_list.currentRow())
            return
        self.record_edit()
        setattr(layer, key, value)
        self.dirty = True
        self.update_range(reset_work=False)
        self.request_render()

    def view_change(self, key, value):
        if self._updating or getattr(self.view, key) == value:
            return
        setattr(self.view, key, value)
        if key == 'compare':
            self.update_compare_controls()
        self.dirty = True
        self.request_render()

    def update_compare_controls(self):
        mode = self.view.compare
        self.viewer.wipe_mode = mode
        for key in 'cd':
            for widget in self.compare_inputs[key]:
                widget.setVisible(mode == '4분할')
        self.wipe_slider.setVisible(mode in ('와이프', '4분할'))
        self.wipe_y_slider.setVisible(mode in ('가로 와이프', '4분할'))

    def move_wipe(self, x, y):
        if self.view.compare in ('와이프', '4분할'):
            self.wipe_slider.setValue(round(x * 100))
        if self.view.compare in ('가로 와이프', '4분할'):
            self.wipe_y_slider.setValue(round(y * 100))

    def toggle_channel(self, channel):
        self.channel.setCurrentText('RGB' if self.view.channel == channel else channel)

    def assign_view(self, side):
        row = self.layer_list.currentRow()
        if row >= 0:
            self.compare_inputs[side][1].setCurrentIndex(row)

    def swap_views(self):
        a, b = self.view.a, self.view.b
        self.compare_a.setCurrentIndex(b)
        self.compare_b.setCurrentIndex(a)

    def update_range(self, reset_work=True):
        old_first, old_last = self.first, self.last
        if self.layers:
            self.first = min(l.in_frame+l.offset for l in self.layers)
            self.last = max(l.out_frame+l.offset for l in self.layers)
        else: self.first,self.last = 1,48
        if reset_work or self.work_in.value() == old_first:
            self.work_in.setValue(self.first)
        else:
            self.work_in.setValue(min(self.last, max(self.first, self.work_in.value())))
        if reset_work or self.work_out.value() == old_last:
            self.work_out.setValue(self.last)
        else:
            self.work_out.setValue(min(self.last, max(self.work_in.value(), self.work_out.value())))
        self.frame = min(self.last,max(self.first,self.frame))
        self.seek(self.frame)

    def update_timeline(self, *args):
        self.timeline.layers = self.layers
        self.timeline.first,self.timeline.last,self.timeline.frame = self.first,self.last,self.frame
        self.timeline.work_first,self.timeline.work_last = self.work_in.value(),self.work_out.value()
        self.timeline.update()

    def seek(self, frame, from_audio=False):
        self.frame = min(self.last,max(self.first,int(frame)))
        if self.audio_active and not from_audio:self.audio_seek(self.frame)
        self.frame_spin.blockSignals(True)
        self.frame_spin.setValue(self.frame)
        self.frame_spin.blockSignals(False)
        fps = max(1,round(self.fps.value()))
        f = max(0,self.frame-self.first)
        self.timecode.setText(f'{f//(fps*3600):02}:{f//(fps*60)%60:02}:{f//fps%60:02}:{f%fps:02}')
        self.update_timeline()
        self.request_render()

    def start_viewer_scrub(self):
        if not self.layers or self.returning:
            return
        self.scrub_origin = self.frame
        self.scrub_direction = self.direction if self.playing else None
        self.stop()

    def move_viewer_scrub(self, fraction):
        if self.scrub_origin is None:
            return
        frame = self.scrub_origin + round(fraction * (self.last - self.first))
        self.scrub_target = min(self.last, max(self.first, frame))
        if self.scrub_target != self.frame and not self.scrub_timer.isActive():
            self.preview_scrub_frame()

    def preview_scrub_frame(self):
        if self.scrub_target is None or self.scrub_target == self.frame:
            return
        if self.busy:
            self.scrub_timer.start()
        else:
            self.seek(self.scrub_target)

    def end_viewer_scrub(self, fraction=None):
        if self.scrub_origin is None:
            return
        self.scrub_timer.stop()
        direction = self.scrub_direction
        if fraction is not None and not self.returning:
            frame = self.scrub_origin + round(fraction * (self.last - self.first))
            frame = min(self.last, max(self.first, frame))
            if frame != self.frame:
                self.seek(frame)
        self.scrub_origin = self.scrub_target = self.scrub_direction = None
        if direction is not None and not self.returning:
            start, end = self.work_in.value(), self.work_out.value()
            if start <= self.frame <= end and self.frame != (end if direction > 0 else start):
                self.play(direction, toggle=False)

    def step(self, delta):
        self.stop()
        self.seek(self.frame+delta)

    def toggle_playback(self):
        if self.playing:
            self.stop()
        else:
            self.play(1, toggle=False)

    def play(self, direction=1, toggle=True):
        if self.playing and self.direction == direction:
            if toggle:
                self.stop()
            return
        if not self.layers: return
        if self.work_in.value() > self.work_out.value():
            QMessageBox.warning(self,'작업 구간','시작 프레임은 끝 프레임보다 작거나 같아야 합니다.')
            return
        self.stop()
        start, end = self.work_in.value(), self.work_out.value()
        if not start <= self.frame <= end or (self.frame == (end if direction > 0 else start)):
            self.seek(start if direction > 0 else end)
        self.direction,self.playing = direction,True
        self.schedule_prefetch()
        if direction>0 and self.audio_check.isChecked():
            chosen=self.selected()
            if not chosen or chosen.source.kind!='video':chosen=next((l for l in self.layers if l.visible and l.source.kind=='video'),None)
            if chosen and chosen.source.metadata.get('audio'):
                self.initialize_audio()
                self.audio_layer=chosen
                url=QUrl.fromLocalFile(chosen.source.path)
                if self.audio_player.source()!=url:self.audio_player.setSource(url)
                self.audio_player.setPlaybackRate(self.fps.value()/chosen.source.fps)
                self.audio_seek(self.frame)
                self.audio_active=True
                self.audio_player.play()
        self.next_play_time=time.perf_counter()+1/self.fps.value()
        self.arm_timer()

    def stop(self):
        self.playing = False
        self.timer.stop()
        self.prefetcher.cancel()
        self.audio_active=False
        if self.audio_player:
            self.audio_player.pause()

    def initialize_audio(self):
        if self.audio_player:
            return
        from PySide6.QtMultimedia import QMediaPlayer, QAudioOutput
        self.audio_player = QMediaPlayer(self)
        self.audio_output = QAudioOutput(self)
        self.audio_player.setAudioOutput(self.audio_output)
        self.audio_player.errorOccurred.connect(self.audio_error)
        self.change_volume(self.volume.value())

    def change_volume(self, value):
        if self.audio_output:
            self.audio_output.setVolume(value / 100)

    def change_fps(self, value):
        if self.playing:
            self.next_play_time=time.perf_counter()+1/value
            self.arm_timer()
        if self.audio_active and self.audio_layer:self.audio_player.setPlaybackRate(value/self.audio_layer.source.fps)

    def arm_timer(self):
        if self.playing:
            import math
            self.timer.start(max(1,math.ceil((self.next_play_time-time.perf_counter())*1000)))

    def advance_clock(self):
        period=1/self.fps.value()
        self.next_play_time+=period
        now=time.perf_counter()
        # 한 주기 넘게 늦었으면 밀린 프레임을 몰아서 보여 주지 않고 지금부터 다시 센다.
        # (이전에는 now+period로 맞춰 늦은 프레임 뒤에 한 주기를 통째로 쉬었다.)
        if self.next_play_time<now-period:self.next_play_time=now
        self.arm_timer()

    def tick(self):
        if not self.playing:return
        if self.busy:
            self.timer.start(2);return
        start,end = max(self.first,self.work_in.value()),min(self.last,self.work_out.value())
        nxt = self.frame+self.direction
        if self.audio_active and self.audio_layer:
            layer=self.audio_layer
            nxt=round(self.audio_player.position()*layer.source.fps/1000)+layer.source.first+layer.offset
            if self.audio_player.mediaStatus() == self.audio_player.MediaStatus.EndOfMedia:nxt=end+1
        if nxt > end or nxt < start:
            if self.repeat.currentText() == '한 번': self.stop(); return
            if self.repeat.currentText() == '핑퐁':
                self.direction *= -1
                if self.audio_active:self.audio_active=False;self.audio_player.pause()
                nxt = min(end,max(start,self.frame+self.direction))
            else: nxt = start if self.direction>0 else end
            if self.audio_active:self.audio_seek(nxt);self.audio_player.play()
        if nxt==self.frame:self.advance_clock();return
        self.seek(nxt,from_audio=True)
        self.advance_clock()
        self.schedule_prefetch()

    def schedule_prefetch(self):
        """재생 중에 다음 프레임들을 미리 디코딩해 둔다. 이전 묶음이 끝났을 때만 새 묶음을 시작한다."""
        if not self.playing or self.returning or self.prefetcher.busy():return
        start,end=self.work_in.value(),self.work_out.value()
        layers=[layer for layer in self.layers if layer.visible]
        if end<start or not layers:return
        per_frame=sum(frame_bytes(layer.source) for layer in layers)
        ahead=max(2,min(MAX_AHEAD,int(self.renderer.decoder.limit*.6)//max(1,per_frame)))
        order=upcoming_frames(self.frame,self.direction,start,end,self.repeat.currentText(),ahead)
        plan={}
        for layer in layers:
            frames=[f-layer.offset for f in order if layer.in_frame<=f-layer.offset<=layer.out_frame]
            if layer.source.kind=='image':frames=frames[:1]
            entry=plan.setdefault((layer.source.path,layer.part),(layer.source,layer.part,[]))
            for f in frames:
                if f not in entry[2]:entry[2].append(f)
        self.prefetcher.request([entry for entry in plan.values() if entry[2]])

    def audio_seek(self,frame):
        if self.audio_layer:
            layer=self.audio_layer
            self.audio_player.setPosition(max(0,round((frame-layer.offset-layer.source.first)*1000/layer.source.fps)))

    def audio_error(self,*args):
        self.audio_active=False
        self.statusBar().showMessage('오디오 재생 실패: '+self.audio_player.errorString())

    def request_render(self):
        if self.returning:
            return
        self.serial += 1
        if self.busy:
            self.pending = True
            return
        if not self._defer_rendering:
            self._render()

    @contextmanager
    def defer_rendering(self):
        previous, self._defer_rendering = self._defer_rendering, True
        try:
            yield
        finally:
            self._defer_rendering = previous

    def _render(self):
        self.busy,self.pending = True,False
        serial,frame = self.serial,self.frame
        layers = [copy.copy(layer) for layer in self.layers]
        view = copy.copy(self.view)
        selected_index = self.layer_list.currentRow()
        use_gpu=self.gpu_enabled and not self.gpu_error and bool(layers) and eligible(view,layers)
        gpu_limit=self.gpu_limit_mb
        cpu_reason=fallback_reason(view,layers) if self.gpu_enabled else '선택됨'
        present=self.screen_gl
        def render(progress):
            began = time.perf_counter()
            gpu_problem=''
            if use_gpu:
                try:
                    self.gpu.call('set_limit',gpu_limit)
                    if present:
                        packet=self.gpu.call('present',layers,frame,view,serial)
                        return serial,frame,None,None,time.perf_counter()-began,packet,None
                    packet=self.gpu.call('preview',layers,frame,view,serial)
                    return serial,frame,None,packet['rgb'],time.perf_counter()-began,packet,display_image(packet['rgb'])
                except Exception as exc:
                    gpu_problem=str(exc)
            if view.channel not in COLOR_CHANNELS and view.compare == '합성':
                image = self.renderer.inspect(layers[selected_index], frame, view.channel,
                                              layers[0].source.width, layers[0].source.height) if 0 <= selected_index < len(layers) else None
                if image is None:
                    height, width = (layers[0].source.height, layers[0].source.width) if layers else (360, 640)
                    image = np.zeros((height, width, 4), dtype=np.float32)
            else:
                image = self.renderer.compose(layers,frame,view)
            rgb=self.renderer.display(image,view)
            return serial,frame,image,rgb,time.perf_counter()-began,{'cpu':True,'reason':cpu_reason,'gpu_error':gpu_problem},display_image(rgb)
        job=Job(render)
        self.jobs.add(job)
        job.signals.done.connect(lambda result,j=job:self.render_done(j,result))
        job.signals.failed.connect(lambda error,j=job:self.render_failed(j,serial,error))
        self.pool.start(job)

    def render_done(self, job, result):
        self.jobs.discard(job)
        self.busy=False
        serial,frame,image,rgb,seconds,engine=result[:6]
        shown=result[6] if len(result)>6 else None
        if engine.get('gpu_error'):self.gpu_error=engine['gpu_error']
        if serial==self.serial:
            if hasattr(self, 'last_error'):
                del self.last_error
            self.rendered_serial = serial
            self.last_gpu=None if engine.get('cpu') else engine
            if rgb is None:
                width,height=engine['size']
                self.last_image,self.last_display=None,GpuDisplay(serial,(width,height))
                self.viewer.set_texture(engine['texture'],width,height)
            else:
                height,width=rgb.shape[:2]
                self.last_image,self.last_display=image,rgb
                self.viewer.set_pixels(rgb,shown)
            self.viewer.set_marks(self.annotations.get(str(frame),[]))
            kind='CPU' if engine.get('cpu') else 'GPU'
            self.info_label.setText(f'{width} × {height}  ·  {frame} 프레임  ·  {kind} {seconds*1000:.0f} ms')
            if engine.get('cpu'):
                reason=self.gpu_error or engine.get('reason') or '참조 처리'
                self.engine_label.setText('CPU · '+reason[:140])
            else:
                self.engine_label.setText(f'{engine["renderer"]}\nGPU 소스 캐시 {engine["cache_bytes"]/1024**2:.0f} MB · 적중 {engine["hits"]:,}')
            d=self.renderer.decoder
            self.cache_label.setText(f'원본 캐시: {d.bytes/1024**2:.0f} / {d.limit/1024**2:.0f} MB\n적중 {d.hits:,} · 디코딩 {d.misses:,}')
            self.frame_presented.emit(frame,time.perf_counter(),kind)
        if self.pending: self._render()

    def render_failed(self, job, serial, error):
        self.jobs.discard(job)
        self.busy=False
        if serial == self.serial:
            self.stop()
            self.statusBar().showMessage('표시 실패: '+error.strip().splitlines()[-1])
            self.last_error=error
        if self.pending: self._render()

    def pixel_probe(self,x,y):
        if self.last_gpu is not None and not self.busy:
            try:
                rgba=self.gpu.call('pixel',x,y,self.last_gpu['token'],timeout=1)
                if rgba is not None:self.pixel_label.setText(f'X {x:5}  Y {y:5}  |  GPU 선형 RGBA  '+'  '.join(f'{v:.6g}' for v in rgba))
            except Exception:pass
            return
        if self.last_image is not None and 0<=y<self.last_image.shape[0] and 0<=x<self.last_image.shape[1]:
            rgba=self.last_image[y,x]
            self.pixel_label.setText(f'X {x:5}  Y {y:5}  |  장면 선형 RGBA  '+ '  '.join(f'{v:.6g}' for v in rgba))

    def fit_view(self): self.viewer.auto_fit=True; self.viewer.fit()
    def one_to_one(self): self.viewer.auto_fit=False; self.viewer.resetTransform()
    def fullscreen(self): self.showNormal() if self.isFullScreen() else self.showFullScreen()
    def overlay(self,key,value): setattr(self.viewer,key,value); self.viewer.viewport().update()
    def toggle_pen(self,checked): self.viewer.annotate=checked
    def add_annotation(self, points):
        self.record_edit()
        self.annotations.setdefault(str(self.frame), []).append(points)
        self.dirty = True

    def clear_annotations(self):
        if str(self.frame) in self.annotations:
            self.record_edit()
            self.annotations.pop(str(self.frame))
            self.viewer.set_marks([])
            self.dirty = True

    def edit_state(self):
        return ([copy.copy(layer) for layer in self.layers], copy.copy(self.view), copy.deepcopy(self.annotations),
                self.layer_list.currentRow(), self.work_in.value(), self.work_out.value(), self.fps.value())

    def record_edit(self):
        self.undo_stack.append(self.edit_state())
        del self.undo_stack[:-40]
        self.redo_stack.clear()

    def restore_edit(self, undo, redo):
        if not undo:
            return
        self.stop()
        redo.append(self.edit_state())
        self.layers, self.view, self.annotations, row, first, last, fps = undo.pop()
        self.refresh_layers(row)
        self.update_range()
        self.work_in.setValue(first)
        self.work_out.setValue(last)
        self.fps.setValue(fps)
        self.sync_view_controls()
        self.dirty = True
        self.seek(self.frame)

    def compare_layers(self):
        return {key: self.layers[row] for key in 'abcd'
                if 0 <= (row := getattr(self.view, key)) < len(self.layers)}

    def reconcile_compare(self, compare_layers):
        indexes = {id(layer): row for row, layer in enumerate(self.layers)}
        for fallback, key in enumerate('abcd'):
            setattr(self.view, key, indexes.get(id(compare_layers.get(key)), fallback))

    def move_layer(self, delta, to_end=False):
        rows = self.selected_rows()
        if not rows:
            return
        selected = self.selected_layers()
        compare_layers = self.compare_layers()
        reordered = self.layers.copy()
        if to_end:
            others = [layer for index, layer in enumerate(reordered) if index not in rows]
            reordered = selected + others if delta < 0 else others + selected
        else:
            moving = set(rows)
            for index in rows if delta < 0 else reversed(rows):
                target = index + delta
                if 0 <= target < len(reordered) and target not in moving:
                    reordered[index], reordered[target] = reordered[target], reordered[index]
                    moving.remove(index)
                    moving.add(target)
        if all(first is second for first, second in zip(reordered, self.layers)):
            return
        self.record_edit()
        self.layers = reordered
        self.reconcile_compare(compare_layers)
        selected_ids = {id(layer) for layer in selected}
        rows = [row for row, layer in enumerate(reordered) if id(layer) in selected_ids]
        self.refresh_layers(rows[0])
        for row in rows:
            self.layer_list.item(row).setSelected(True)
        self.dirty = True
        self.request_render()

    def duplicate_layer(self, split=False):
        if self.selected():
            original = self.selected()
            frame = self.frame - original.offset
            if split and not original.in_frame < frame <= original.out_frame:
                return
            self.record_edit()
            layer=copy.copy(original)
            import uuid
            layer.id=uuid.uuid4().hex; layer.name+=' · 복제'
            if split:
                layer.in_frame = frame
                original.out_frame = frame - 1
            self.layers.append(layer); self.dirty=True; self.refresh_layers(len(self.layers)-1); self.request_render()

    def remove_layer(self):
        rows = self.selected_rows()
        if not rows:
            return
        self.record_edit()
        compare_layers = self.compare_layers()
        for row in reversed(rows):
            self.layers.pop(row)
        self.reconcile_compare(compare_layers)
        self.dirty = True
        self.refresh_layers(rows[0])
        self.update_range(reset_work=False)

    def toggle_layers(self, field, all_layers=False):
        layers = self.layers if all_layers else self.selected_layers()
        if not layers:
            return
        self.record_edit()
        for layer in layers:
            current = getattr(layer, field)
            value = ('difference' if current == 'normal' else 'normal') if field == 'blend' else not current
            setattr(layer, field, value)
        for row, layer in enumerate(self.layers):
            self.layer_list.item(row).setCheckState(Qt.CheckState.Checked if layer.visible else Qt.CheckState.Unchecked)
        self.select_layer(self.layer_list.currentRow())
        self.dirty = True
        self.update_timeline()
        self.request_render()

    def set_work_edge(self, first):
        self.record_edit()
        if first:
            self.work_in.setValue(self.frame)
            self.work_out.setValue(max(self.frame, self.work_out.value()))
        else:
            self.work_out.setValue(self.frame)
            self.work_in.setValue(min(self.frame, self.work_in.value()))
        self.dirty = True

    def seek_layer_edge(self, first):
        layer = self.selected()
        if layer:
            self.stop()
            self.seek((layer.in_frame if first else layer.out_frame) + layer.offset)

    def trim_layer(self, first):
        layer = self.selected()
        if layer and layer.source.first <= self.frame - layer.offset <= layer.source.last:
            self.layer_change('in_frame' if first else 'out_frame', self.frame - layer.offset)

    def work_from_layer(self):
        layer = self.selected()
        if layer:
            self.record_edit()
            self.work_in.setValue(layer.in_frame + layer.offset)
            self.work_out.setValue(layer.out_frame + layer.offset)
            self.dirty = True

    def position_layer(self, dx=0, dy=0, half=False, reset=False):
        layer = self.selected()
        if layer:
            self.record_edit()
            layer.x = 0 if reset else layer.x + dx * (layer.source.width // 2 if half else 1)
            layer.y = 0 if reset else layer.y + dy * (layer.source.height // 2 if half else 1)
            self.select_layer(self.layer_list.currentRow())
            self.dirty = True
            self.request_render()

    def move_layer_time(self, delta=0, at_start=None):
        layer = self.selected()
        if layer:
            if at_start is None:
                offset = layer.offset + delta
            else:
                offset = self.frame - (layer.in_frame if at_start else layer.out_frame)
            self.layer_change('offset', offset)

    def reset_grade(self):
        layer=self.selected()
        if not layer: return
        self.record_edit()
        for key,value in dict(exposure=0,gamma=1,gain=1,lift=0,contrast=1,saturation=1,lut='').items(): setattr(layer,key,value)
        self.dirty=True; self.select_layer(self.layer_list.currentRow()); self.request_render()

    def open_lut(self):
        filename,_=QFileDialog.getOpenFileName(self,'3D .cube LUT 선택','','3D LUT (*.cube)')
        if filename: self.layer_change('lut',filename)

    def set_crop(self):
        if not self.selected():return
        text,ok=QInputDialog.getText(self,'크롭 영역','X,Y,가로,세로',text=','.join(map(str,self.selected().crop)))
        if ok:
            try:
                values=[int(n.strip()) for n in text.split(',')]
                if len(values)!=4:raise ValueError('숫자 네 개를 쉼표로 구분하세요.')
                self.layer_change('crop',values)
            except Exception as exc:QMessageBox.warning(self,'크롭 설정',str(exc))

    def add_text(self):
        text,ok=QInputDialog.getMultiLineText(self,'텍스트 레이어','화면에 표시할 텍스트')
        if not ok or not text:return
        from PySide6.QtGui import QPainter,QFont,QColor
        import uuid
        w,h=(self.layers[0].source.width,self.layers[0].source.height) if self.layers else (640,360)
        image=QImage(w,h,QImage.Format.Format_ARGB32)
        image.fill(Qt.GlobalColor.transparent)
        painter=QPainter(image);painter.setPen(QColor('white'));painter.setFont(QFont('Segoe UI',max(12,h//25)))
        painter.drawText(image.rect().adjusted(30,30,-30,-30),Qt.AlignmentFlag.AlignLeft|Qt.AlignmentFlag.AlignTop,text)
        painter.end()
        folder = Path(QStandardPaths.writableLocation(QStandardPaths.StandardLocation.AppLocalDataLocation)) / 'generated-assets'
        folder.mkdir(parents=True, exist_ok=True)
        filename=folder/f'text-{uuid.uuid4().hex}.png'
        if not image.save(str(filename)):QMessageBox.warning(self,'텍스트','텍스트 이미지를 저장하지 못했습니다.');return
        if not self.add_files([str(filename)],False):
            return
        self.layers[-1].name='텍스트 · '+text.splitlines()[0][:20]
        self.layers[-1].text=text
        self.refresh_layers(len(self.layers)-1)

    def contact_sheet(self):
        if not self.layers:return
        filename,_=QFileDialog.getSaveFileName(self,'최대 16개 프레임을 모아 저장','프레임-모아보기.png','PNG (*.png)')
        if not filename:return
        layers,view=copy.deepcopy(self.layers),copy.deepcopy(self.view)
        first,last=self.work_in.value(),self.work_out.value()
        if first>last:return
        frames=np.linspace(first,last,min(16,last-first+1),dtype=int).tolist()
        def build(progress,cancel):
            sheet=Image.new('RGB',(1280,224*((len(frames)+3)//4)),(20,25,32));draw=ImageDraw.Draw(sheet)
            for i,f in enumerate(frames):
                if cancel.is_set():return '프레임 모아보기 취소'
                image=Image.fromarray(self.renderer.display(self.renderer.compose(layers,f,view),view))
                image.thumbnail((312,188))
                x,y=(i%4)*320,(i//4)*224
                sheet.paste(image,(x+(320-image.width)//2,y+8))
                draw.text((x+10,y+202),str(f),fill=(200,220,232))
                progress(round((i+1)/len(frames)*100))
            sheet.save(filename)
            return f'프레임 모아보기 저장 완료: {filename}'
        self.background('프레임 모아보기 만들기',build)

    def open_ocio(self):
        filename, _ = QFileDialog.getOpenFileName(
            self, 'OCIO 설정 선택', self.view.ocio_config, 'OCIO 설정 (*.ocio);;모든 파일 (*)')
        if not filename:
            return
        try:
            self.set_ocio_config(filename)
            self.property_tabs.setCurrentIndex(1)
            self.props_dock.show()
        except Exception as exc: QMessageBox.warning(self,'OCIO 오류',str(exc))

    def set_ocio_config(self, filename):
        config = load_ocio(filename)
        working = config.getColorSpace('scene_linear')
        if working is None or not config.getDefaultDisplay():
            raise ValueError('scene_linear 역할과 디스플레이가 포함된 OCIO 설정을 선택하세요.')
        self.record_edit()
        self.view.ocio_config = filename
        self.view.ocio_input = working.getName()
        self.view.ocio_display = config.getDefaultDisplay()
        self.view.ocio_view = config.getDefaultView(self.view.ocio_display)
        self.sync_ocio_controls()
        self.dirty = True
        self.request_render()

    def change_ocio(self, key, value):
        if self._updating or not value or getattr(self.view, key) == value:
            return
        self.record_edit()
        setattr(self.view, key, value)
        if key == 'ocio_display':
            self.view.ocio_view = load_ocio(self.view.ocio_config).getDefaultView(value)
        self.sync_ocio_controls()
        self.dirty = True
        self.request_render()

    def sync_ocio_source(self, spaces=None):
        if spaces is None:
            spaces = [self.ocio_working.itemText(i) for i in range(self.ocio_working.count())]
        self.ocio_source.clear()
        self.ocio_source.addItem('기본 입력 판별', '')
        for space in spaces:
            self.ocio_source.addItem(space, space)
        layer = self.selected()
        self.ocio_source.setEnabled(bool(layer and spaces))
        if layer:
            self.ocio_source.setCurrentIndex(max(0, self.ocio_source.findData(layer.ocio_input)))

    def sync_ocio_controls(self):
        was_updating, self._updating = self._updating, True
        try:
            view = self.view
            choices = [[], [], []]
            message = '표시: 기본 sRGB 또는 Linear'
            if view.ocio_config:
                try:
                    config = load_ocio(view.ocio_config)
                    choices = [list(config.getColorSpaceNames()), list(config.getDisplays()), list(config.getViews(view.ocio_display))]
                    message = f'{Path(view.ocio_config).name}\n{view.ocio_input} → {view.ocio_display} / {view.ocio_view}'
                except Exception as exc:
                    message = f'OCIO 설정 오류: {exc}'
            for combo, items, value in zip(
                    [self.ocio_working, self.ocio_display, self.ocio_view], choices,
                    [view.ocio_input, view.ocio_display, view.ocio_view]):
                combo.clear()
                combo.addItems(items)
                combo.setCurrentText(value)
                combo.setEnabled(bool(items))
            self.sync_ocio_source(choices[0])
            self.ocio_label.setText(message)
            self.display_space.setEnabled(not view.ocio_config)
        finally:
            self._updating = was_updating

    def clear_ocio(self):
        if not self.view.ocio_config:
            return
        self.record_edit()
        self.view.ocio_config = ''
        self.sync_ocio_controls()
        self.dirty = True
        self.request_render()

    def clear_cache(self):
        if not self.busy:
            self.renderer.decoder.clear()
            if self.gpu.thread is not None:self.gpu.call('clear')
            self.request_render()
        else:self.statusBar().showMessage('현재 프레임 처리 후 캐시를 비워주세요.')

    def cache_limit(self,value):
        d=self.renderer.decoder
        with d.lock:
            d.limit=value*1024**2
            d.trim(d.limit)

    def engine_changed(self,index):
        self.gpu_enabled=self.gpu_allowed and index==0
        if self.gpu_enabled and self.gpu_error and not self.busy:
            self.gpu.close();self.gpu=GpuService(self.renderer.decoder,self.gpu_limit_mb,self.gl_context);self.gpu_error=''
        self.request_render()

    def gpu_limit_changed(self,value):
        self.gpu_limit_mb=value
        self.request_render()

    def background(self,title,fn, on_result=None):
        if self.cancel_background:
            return
        self.stop()
        cancel=threading.Event()
        dialog=QProgressDialog(title,'취소',0,100,self)
        dialog.setWindowModality(Qt.WindowModality.WindowModal)
        dialog.setMinimumDuration(0)
        dialog.canceled.connect(cancel.set)
        self.cancel_background = cancel.set
        cancel_action = QAction(dialog)
        cancel_action.setShortcut(QKeySequence('Shift+Esc'))
        cancel_action.triggered.connect(dialog.cancel)
        cancel_action.triggered.connect(cancel.set)
        dialog.addAction(cancel_action)
        job=Job(lambda progress:fn(progress,cancel))
        self.jobs.add(job)
        job.signals.progress.connect(dialog.setValue)
        def done(result):
            self.cancel_background = None
            self.jobs.discard(job)
            dialog.close()
            if on_result and not cancel.is_set():
                result = on_result(result)
            if isinstance(result, str):
                self.statusBar().showMessage(result)
            self.request_render()
        def failed(error):
            self.cancel_background = None
            self.jobs.discard(job);dialog.close();self.statusBar().showMessage(error.strip().splitlines()[-1])
            if not self.returning:
                QMessageBox.warning(self,'작업 실패',error.strip().splitlines()[-1])
        job.signals.done.connect(done);job.signals.failed.connect(failed)
        self.pool.start(job)

    def cancel_job(self):
        if self.cancel_background:
            self.cancel_background()

    def preload(self):
        if not self.layers:
            self.statusBar().showMessage('먼저 소스를 추가하세요.');return
        layers=copy.deepcopy(self.layers)
        view=copy.deepcopy(self.view)
        use_gpu=self.gpu_enabled and not self.gpu_error and eligible(view,layers)
        gpu_limit=self.gpu_limit_mb*1024**2
        first,last=self.work_in.value(),self.work_out.value()
        def fill(progress,cancel):
            self.renderer.decoder.clear()
            if self.gpu.thread is not None:self.gpu.call('clear')
            if use_gpu:self.gpu.call('set_limit',self.gpu_limit_mb)
            seen_ram,seen_gpu=set(),set();ram_bytes,gpu_bytes=0,0
            completed=0
            for f in range(first,last+1):
                if cancel.is_set(): return '캐시 채우기 취소'
                planned=[];extra_ram,extra_gpu=0,0
                for layer in layers:
                    source=layer.source;sf=f-layer.offset
                    if not layer.visible or not layer.in_frame<=sf<=layer.out_frame:continue
                    filename=source.filename(sf)
                    if not filename:continue
                    key=(filename,sf if source.kind=='video' else 0,layer.part)
                    amount=source.width*source.height*max(1,len(source.channels))*4
                    gkey=(key,layer.group)
                    if key not in seen_ram and key not in [p[0] for p in planned]:extra_ram+=amount
                    if gkey not in seen_gpu and gkey not in [p[1] for p in planned]:extra_gpu+=source.width*source.height*(4 if layer.group else max(3,len(source.channels)))*4
                    planned.append((key,gkey,layer,sf))
                if ram_bytes+extra_ram>self.renderer.decoder.limit or (use_gpu and gpu_bytes+extra_gpu>gpu_limit):
                    if not completed:return '한 프레임을 보관할 캐시가 부족합니다. RAM·GPU 캐시 한도를 늘려주세요.'
                    return f'캐시 한도까지 준비 · {completed} 프레임'+(' · GPU 포함' if use_gpu else '')
                for key,gkey,layer,sf in planned:
                    pixels=self.renderer.decoder.get(layer.source,sf,layer.part)
                    if pixels is not None:seen_ram.add(key);seen_gpu.add(gkey)
                ram_bytes+=extra_ram;gpu_bytes+=extra_gpu
                if use_gpu:self.gpu.call('preview',layers,f,view,-f)
                completed+=1
                progress(round(100*(f-first+1)/max(1,last-first+1)))
            return f'캐시 준비 완료 · {completed} 프레임'+(' · GPU 포함' if use_gpu else '')
        self.background('원본 프레임 캐시 준비',fill)

    def watch_files(self):
        if self.auto_update.isChecked() and not self.playing and not self.busy and not self.cancel_background:
            self.reload_sources()

    def reload_sources(self, layers=None, force=False):
        layers = self.layers if layers is None else layers
        if not layers:
            return
        ranges_changed = False
        for layer in layers:
            source = layer.source
            before = source.first, source.last
            try:
                changed = source.rescan()
            except OSError as exc:
                self.statusBar().showMessage(str(exc))
                continue
            if changed:
                if layer.in_frame == before[0]:
                    layer.in_frame = min(source.first, layer.out_frame)
                if layer.out_frame == before[1]:
                    layer.out_frame = max(source.last, layer.in_frame)
                ranges_changed = True
        if force and not self.busy:
            self.clear_cache()
        if ranges_changed:
            self.refresh_layers()
            self.update_range(reset_work=False)
        else:
            self.request_render()

    def adjacent_image(self, direction):
        layer = self.selected()
        if not layer or layer.source.kind != 'image':
            return
        from .media import IMAGES
        path = Path(layer.source.path)
        try:
            candidates = sorted((entry for entry in path.parent.iterdir()
                                 if entry.is_file() and entry.suffix.lower() in IMAGES), key=lambda entry: entry.name.casefold())
            row = candidates.index(path) + direction
            if not 0 <= row < len(candidates):
                return
            source = Source.open(str(candidates[row]), sequence=False)
        except (OSError, ValueError) as exc:
            self.statusBar().showMessage(str(exc))
            return
        self.record_edit()
        layer.source = source
        layer.name = source.path.rsplit(os.sep, 1)[-1]
        layer.part = 0
        layer.group = ''
        self.dirty = True
        self.refresh_layers()
        self.request_render()

    def save_project(self, save_as=False):
        filename=str(self.project_path or '')
        if save_as or not filename:
            filename,_=QFileDialog.getSaveFileName(self,'구성 저장',filename or '검수.depth.json','Depth 구성 (*.depth.json)')
        if not filename:return False
        target=Path(filename)
        try:
            atomic_json(target, self.project_state())
        except OSError as exc:
            QMessageBox.warning(self, '구성 저장 실패', str(exc))
            return False
        self.project_path=target;self.dirty=False;self.statusBar().showMessage(f'구성 저장: {target.name}')
        return True

    def project_state(self):
        layers = []
        for layer in self.layers:
            values = {field.name: getattr(layer, field.name) for field in fields(layer) if field.name != 'source'}
            path = layer.source.path
            if layer.source.kind == 'sequence' and layer.source.files and not Path(path).is_file():
                path = layer.source.files[min(layer.source.files)]
            layers.append({**values, 'path': path, 'sequence': layer.source.kind == 'sequence'})
        return {
            'schema': 'depth-player/1', 'layers': layers, 'view': asdict(self.view),
            'fps': self.fps.value(), 'frame': self.frame, 'work': [self.work_in.value(), self.work_out.value()],
            'annotations': self.annotations, 'selected': self.layer_list.currentRow(),
            'repeat': self.repeat.currentText(), 'watch': self.auto_update.isChecked(), 'audio': self.audio_check.isChecked(),
        }

    def sync_view_controls(self):
        view = self.view
        self._updating = True
        try:
            self.compare.setCurrentText(view.compare)
            self.channel.setCurrentText(view.channel if self.channel.findText(view.channel) >= 0 else 'RGB')
            view.channel = self.channel.currentText()
            self.display_space.setCurrentText(view.display)
            self.global_exposure.setValue(view.exposure)
            self.global_gamma.setValue(view.gamma)
            self.wipe_slider.setValue(round(view.wipe * 100))
            self.wipe_y_slider.setValue(round(view.wipe_y * 100))
            for key, spin in self.depth_spins.items():
                spin.setValue(getattr(view, key))
        finally:
            self._updating = False
        self.update_compare_controls()
        self.sync_ocio_controls()

    def apply_project_state(self, data):
        if data.get('schema') != 'depth-player/1':
            raise ValueError('지원하지 않는 구성 형식입니다.')
        layers = []
        for entry in data['layers']:
            source = Source.open(entry['path'], entry.get('sequence', True))
            values = {key: val for key, val in entry.items() if key in Layer.__dataclass_fields__ and key != 'source'}
            layers.append(Layer(source=source, **values))
        view = View(**{key: val for key, val in data.get('view', {}).items() if key in View.__dataclass_fields__})
        saved_channel = view.channel
        self.stop()
        self.layers, self.view = layers, view
        self.annotations = data.get('annotations', {})
        self.undo_stack.clear()
        self.redo_stack.clear()
        self.update_range()
        self.fps.setValue(data['fps'])
        start, end = data['work']
        self.work_in.setValue(min(self.last, max(self.first, start)))
        self.work_out.setValue(min(self.last, max(self.work_in.value(), end)))
        self.repeat.setCurrentText(data.get('repeat', '반복'))
        self.auto_update.setChecked(data.get('watch', False))
        self.audio_check.setChecked(data.get('audio', False))
        self.refresh_layers(data.get('selected', 0))
        view.channel = saved_channel
        self.sync_view_controls()
        self.seek(data['frame'])
        self.dirty = False

    def confirm_replace(self):
        if not self.dirty:return True
        result=QMessageBox.question(self,'구성 저장','현재 변경 내용을 저장할까요?',QMessageBox.StandardButton.Save|QMessageBox.StandardButton.Discard|QMessageBox.StandardButton.Cancel)
        if result==QMessageBox.StandardButton.Cancel:return False
        if result==QMessageBox.StandardButton.Save:return self.save_project()
        return True

    def load_project(self, filename=None):
        if not self.confirm_replace():return
        if not filename:filename,_=QFileDialog.getOpenFileName(self,'구성 열기','','Depth 구성 (*.json)')
        if not filename:return
        try:
            data=json.loads(Path(filename).read_text(encoding='utf-8'))
            self.apply_project_state(data)
            self.project_path=Path(filename);self.dirty=False
        except Exception as exc:QMessageBox.warning(self,'구성 열기 실패',str(exc))

    def annotated_image(self,rgb,frame):
        image=Image.fromarray(rgb)
        draw=ImageDraw.Draw(image)
        for points in self.annotations.get(str(frame),[]):
            if len(points)>1:draw.line([tuple(p) for p in points],fill=(255,180,84),width=2)
        return image

    def display_pixels(self):
        """현재 화면(표시 변환 적용) 픽셀. GPU가 화면에 바로 그린 경우 이때만 읽어온다."""
        display=self.last_display
        if isinstance(display,GpuDisplay):
            try:return self.gpu.call('read_display',display.token,timeout=10)
            except Exception as exc:
                self.statusBar().showMessage(f'화면을 읽을 수 없습니다: {exc}');return None
        return display

    def save_frame(self):
        if self.last_display is None:return
        filename,_=QFileDialog.getSaveFileName(self,'표시 변환·주석을 포함한 화면 저장',f'frame.{self.frame:06}.png','PNG (*.png)')
        if filename:
            try:
                rgb=self.display_pixels()
                if rgb is None:return
                self.annotated_image(rgb,self.frame).save(filename);self.statusBar().showMessage(f'저장 완료: {filename}')
            except Exception as exc:QMessageBox.warning(self,'저장 실패',str(exc))

    def copy_frame(self):
        rgb=self.display_pixels()
        if rgb is None:return
        rgb=np.asarray(self.annotated_image(rgb,self.frame)).copy()
        image=QImage(rgb.data,rgb.shape[1],rgb.shape[0],rgb.strides[0],QImage.Format.Format_RGB888).copy()
        QApplication.clipboard().setImage(image)

    def copy_layer_frame(self):
        layer = self.selected()
        if not layer:
            return
        layers, view, frame = [copy.deepcopy(layer)], copy.copy(self.view), self.frame
        view.compare, view.channel = '합성', 'RGB'

        def work(progress, cancel):
            rgba = self.renderer.compose(layers, frame, view)
            return self.renderer.display(rgba, view)

        def copy_result(rgb):
            image = QImage(rgb.data, rgb.shape[1], rgb.shape[0], rgb.strides[0], QImage.Format.Format_RGB888)
            QApplication.clipboard().setImage(image.copy())
            return '레이어 프레임을 복사했습니다.'

        self.background('레이어 프레임 복사', work, on_result=copy_result)

    def paste_layer(self, still=False, image_only=False):
        clipboard = QApplication.clipboard()
        content = clipboard.mimeData()
        if not image_only and content.hasUrls():
            self.add_files([url.toLocalFile() for url in content.urls() if url.isLocalFile()], sequence=not still)
            return
        if content.hasImage():
            import uuid
            folder = Path(QStandardPaths.writableLocation(QStandardPaths.StandardLocation.AppLocalDataLocation)) / 'generated-assets'
            folder.mkdir(parents=True, exist_ok=True)
            path = folder / f'clipboard-{uuid.uuid4().hex}.png'
            if clipboard.image().save(str(path)):
                self.add_files([str(path)], sequence=False)

    def export_range(self):
        if not self.layers:return
        kind,ok=QInputDialog.getItem(self,'작업 구간 내보내기','출력 형식',['MP4 · 표시 변환 적용 · 무음','PNG 시퀀스 · 표시 변환 적용','EXR 시퀀스 · 선형 RGBA'],0,False)
        if not ok:return
        if kind.startswith('MP4'):target,_=QFileDialog.getSaveFileName(self,'MP4 내보내기','검수.mp4','MP4 (*.mp4)')
        else:target=QFileDialog.getExistingDirectory(self,'시퀀스 출력 폴더 선택')
        if not target:return
        first,last=self.work_in.value(),self.work_out.value()
        if first>last:QMessageBox.warning(self,'작업 구간','시작·끝 프레임을 확인하세요.');return
        if not kind.startswith('MP4') and any((Path(target)/f'frame.{f:06}.{"exr" if kind.startswith("EXR") else "png"}').exists() for f in range(first,last+1)):
            QMessageBox.warning(self,'출력 폴더','같은 이름의 프레임이 있습니다. 비어 있는 다른 출력 폴더를 선택하세요.');return
        layers,view=copy.deepcopy(self.layers),copy.deepcopy(self.view)
        fps=self.fps.value()
        def export(progress,cancel):
            container,stream=None,None
            try:
                if kind.startswith('MP4'):
                    from fractions import Fraction
                    container=av.open(target,'w')
                    stream=container.add_stream('libx264',rate=Fraction(str(fps)).limit_denominator(100000))
                    width=layers[0].source.width*(2 if view.compare=='나란히' else 1)
                    height=layers[0].source.height
                    stream.width=width+(width%2);stream.height=height+(height%2)
                    stream.pix_fmt='yuv420p';stream.options={'crf':'18','preset':'fast'}
                for f in range(first,last+1):
                    if cancel.is_set():return '내보내기 취소 · 이미 쓴 프레임은 출력 위치에 남습니다.'
                    rgba=self.renderer.compose(layers,f,view)
                    if kind.startswith('EXR'):
                        path=Path(target)/f'frame.{f:06}.exr'
                        out=oiio.ImageOutput.create(str(path));spec=oiio.ImageSpec(rgba.shape[1],rgba.shape[0],4,oiio.FLOAT)
                        try:
                            if not out.open(str(path),spec) or not out.write_image(rgba):raise ValueError(out.geterror())
                        finally:out.close()
                    else:
                        rgb=self.renderer.display(rgba,view)
                        image=self.annotated_image(rgb,f)
                        if kind.startswith('MP4'):
                            rgb=np.asarray(image)
                            if rgb.shape[0]%2 or rgb.shape[1]%2:rgb=np.pad(rgb,((0,rgb.shape[0]%2),(0,rgb.shape[1]%2),(0,0)),mode='edge')
                            for packet in stream.encode(av.VideoFrame.from_ndarray(rgb,format='rgb24')):container.mux(packet)
                        else:image.save(Path(target)/f'frame.{f:06}.png')
                    progress(round(100*(f-first+1)/(last-first+1)))
                if stream:
                    for packet in stream.encode():container.mux(packet)
            finally:
                if container:container.close()
            return f'내보내기 완료 · {last-first+1} 프레임 · {target}'
        self.background('작업 구간 내보내기',export)

    def reveal_source(self):
        if self.selected():QDesktopServices.openUrl(QUrl.fromLocalFile(str(Path(self.selected().source.path).parent)))

    def open_demo(self):
        from .demo import create_demo
        if not self.confirm_replace():return
        root = Path(QStandardPaths.writableLocation(QStandardPaths.StandardLocation.CacheLocation)) / 'demo'
        create_demo(root)
        self.layers=[];self.annotations={};self.project_path=None
        self.add_files([str(root/'A'/'shot.1001.png'),str(root/'B'/'shot.1001.png')])
        self.compare_a.setCurrentIndex(0);self.compare_b.setCurrentIndex(1)
        self.compare.setCurrentText('와이프');self.seek(1001)

    def show_support(self):
        path=Path(__file__).resolve().parent.parent/'FEATURES.md'
        dialog=QMessageBox(self)
        dialog.setWindowTitle('기능과 지원 범위')
        dialog.setText('재생·레이어·보기 메뉴에 단축키가 표시됩니다.\nTab은 영상 모드 전환, Ctrl+L은 소스 추가입니다.\n전체 기능과 사용 범위는 FEATURES.md를 참고하세요.')
        dialog.exec()
        if path.exists():QDesktopServices.openUrl(QUrl.fromLocalFile(str(path)))

    def dragEnterEvent(self,event):
        if event.mimeData().hasUrls():event.acceptProposedAction()

    def dropEvent(self,event):
        paths=[u.toLocalFile() for u in event.mimeData().urls() if u.isLocalFile()]
        if len(paths)==1 and paths[0].endswith('.depth.json'):self.load_project(paths[0])
        else:self.add_files(paths)

    def closeEvent(self,event):
        self.stop()
        if self.host_session and not self.host_shutdown and not self.returning:
            event.ignore()
            QTimer.singleShot(0, lambda: self.return_to_video('close'))
            return
        if not self.host_session and not self.confirm_replace():event.ignore();return
        if self.pool.activeThreadCount() or self.busy:
            QMessageBox.information(self,'작업 진행 중','현재 읽기·내보내기가 끝나거나 취소된 뒤 종료하세요.')
            event.ignore();return
        if self.host_session:
            if not self.host_session.resident:
                self.host_session.save(self)
            QApplication.instance().removeEventFilter(self)
        self.prefetcher.close()
        self.renderer.decoder.clear()
        self.gpu.close()
        event.accept()
