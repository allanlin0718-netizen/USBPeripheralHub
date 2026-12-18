"""Native AXIS presentation layer, installed via the distribution's theme API."""
from PySide6.QtCore import Qt, QPointF, QRectF, QSize
from PySide6.QtGui import (QColor, QFont, QIcon, QLinearGradient, QPainter,
                           QPainterPath, QPalette, QPen, QPixmap, QPolygonF, QRadialGradient)
from PySide6.QtWidgets import (QApplication, QFrame, QHBoxLayout, QLabel, QPushButton,
                               QScrollArea, QSizePolicy, QVBoxLayout, QWidget)
from app.ui import theme
from app.ui.main_window import MainWindow
from app.ui.mouse_page import MousePage, PollingRatePad

QSS = "__AXIS_QSS__"
PAGES = ["控制中心", "鼠标", "显示器", "外设灯光", "宏管理", "软件设置", "流量监控"]
INSTALLED = False


def strokes(p, x, y, w):
    p.setPen(Qt.NoPen)
    p.setBrush(QColor("#202224"))
    for n in range(3):
        start = x + n * 0.28 * w
        p.drawPolygon(QPolygonF([QPointF(start + dx*w, y + dy*w)
                                 for dx, dy in [(0, .43), (.3, 0), (.45, 0), (.15, .43)]]))


class Wordmark(QWidget):
    def paintEvent(self, event):
        with QPainter(self) as p:
            p.setRenderHint(QPainter.Antialiasing)
            strokes(p, 10, 13, 38)
            font = QFont("Segoe UI")
            font.setPixelSize(21)
            font.setBold(True)
            font.setLetterSpacing(QFont.AbsoluteSpacing, 2)
            p.setFont(font)
            p.setPen(QColor("#17191b"))
            p.drawText(58, 29, "USB HUB")


def icon(index):
    pm = QPixmap(48, 48)
    pm.fill(Qt.transparent)
    with QPainter(pm) as p:
        p.setRenderHint(QPainter.Antialiasing)
        p.scale(2, 2)
        p.setPen(QPen(QColor("#34393d"), 1.6, Qt.SolidLine, Qt.RoundCap, Qt.RoundJoin))
        if index == 0:
            for x in (3, 14):
                for y in (3, 14):
                    p.drawRoundedRect(QRectF(x, y, 7, 7), 1.5, 1.5)
        elif index == 1:
            p.drawRoundedRect(QRectF(5.5, 2, 13, 20), 6.5, 6.5)
            p.drawLine(12, 6, 12, 10)
        elif index == 2:
            p.drawRoundedRect(QRectF(2, 4, 20, 14), 2, 2)
            p.drawLine(12, 18, 12, 21)
            p.drawLine(8, 21, 16, 21)
        elif index in (3, 5):
            p.drawEllipse(QRectF(7, 7, 10, 10))
            p.translate(12, 12)
            for _ in range(8):
                p.drawLine(0, 8, 0, 10)
                p.rotate(45)
            if index == 5:
                p.drawEllipse(QRectF(-8, -8, 16, 16))
        elif index == 4:
            p.drawRect(8, 8, 8, 8)
            for x in (2, 16):
                for y in (2, 16):
                    p.drawEllipse(x, y, 6, 6)
        elif index == 6:
            p.drawPolyline(QPolygonF([QPointF(x, y) for x, y in
                                     [(2, 13), (6, 13), (10, 3), (14, 21), (18, 12), (22, 12)]]))
        else:
            p.drawRoundedRect(QRectF(3, 4, 18, 16), 2, 2)
            p.drawLine(9, 4, 9, 20)
    pm.setDevicePixelRatio(2)
    return QIcon(pm)


def draw_mouse(self, event):
    """Draw an unbranded device on the actual polling surface, above its live readout."""
    with QPainter(self) as p:
        p.setRenderHint(QPainter.Antialiasing)
        p.translate(self.width()/2, (self.height()-74)/2)
        scale = min(self.width()/330, (self.height()-74)/310)
        if scale < .2:
            return
        p.scale(scale, scale)
        p.rotate(-37)
        shell = QPainterPath(QPointF(-78, -16))
        shell.cubicTo(-80, -88, -89, -144, 0, -148)
        shell.cubicTo(83, -152, 75, -91, 78, -18)
        shell.cubicTo(81, 51, 104, 140, 8, 148)
        shell.cubicTo(-91, 153, -78, 69, -78, -16)
        p.setPen(Qt.NoPen)
        for i in range(14):
            p.save()
            p.translate(-9, 12)
            p.scale(1+i*.016, 1+i*.008)
            p.fillPath(shell, QColor(37, 38, 40, 4))
            p.restore()
        p.translate(-6, 5)
        p.fillPath(shell, QColor("#535457"))
        p.translate(6, -5)
        finish = QRadialGradient(16, -58, 213)
        for t, c in [(0, "#ffffff"), (.48, "#edebe9"), (.8, "#d6d4d2"), (1, "#b5b3b1")]:
            finish.setColorAt(t, QColor(c))
        p.setBrush(finish)
        p.setPen(QPen(QColor("#adaeae"), 1))
        p.drawPath(shell)
        p.setClipPath(shell)
        p.setPen(QPen(QColor("#858688"), 1.4))
        seam = QPainterPath(QPointF(-80, -20))
        seam.cubicTo(-48, -8, 38, -8, 80, -20)
        p.drawPath(seam)
        p.drawLine(0, -150, 0, -12)
        p.setBrush(QColor("#444648"))
        p.drawRoundedRect(QRectF(-12, -129, 24, 76), 11, 11)
        rubber = QLinearGradient(-9, 0, 9, 0)
        for t, c in [(0, "#24272a"), (.55, "#595b60"), (1, "#202224")]:
            rubber.setColorAt(t, QColor(c))
        p.setBrush(rubber)
        p.setPen(Qt.NoPen)
        p.drawRoundedRect(QRectF(-9, -122, 18, 57), 8, 8)
        p.setPen(QPen(QColor("#16181b"), .7))
        for y in range(-115, -70, 4):
            p.drawLine(-7, y, 7, y)
        p.setBrush(QColor("#b89c74"))
        p.setPen(Qt.NoPen)
        p.drawRoundedRect(QRectF(-6, -44, 12, 21), 5, 5)
        p.setBrush(QColor("#45484a"))
        for y in (-51, -2):
            p.drawRoundedRect(QRectF(-78, y, 10, 42), 5, 5)
        strokes(p, -16, 93, 32)


def line(vertical=False):
    rule = QFrame()
    rule.setObjectName("Line")
    if vertical:
        rule.setFixedWidth(1)
    else:
        rule.setFixedHeight(1)
    return rule


def label(text, role):
    item = QLabel(text)
    item.setProperty(role, True)
    return item


def row(*items, gap=8):
    layout = QHBoxLayout()
    layout.setSpacing(gap)
    for item in items:
        if item is None:
            layout.addStretch()
        else:
            layout.addWidget(item)
    return layout


def arrange_mouse(page):
    root = page.layout()
    header = root.itemAt(0).layout()
    header.itemAt(0).layout().itemAt(1).widget().hide()
    page.device_combo.setMinimumWidth(270)
    page.device_combo.setMaximumWidth(340)
    page.device_combo.setPlaceholderText("暂无可调节设备")
    page.device_combo.setAccessibleName("选择鼠标")
    page._axis_heading = header.itemAt(0).layout().itemAt(0).widget()
    page._axis_heading.setTextFormat(Qt.PlainText)
    page._axis_heading.setWordWrap(True)
    page._axis_heading.setSizePolicy(QSizePolicy.Expanding, QSizePolicy.Preferred)
    # Take the original panels out only after capturing the controls with live signals.
    old = [root.takeAt(1).widget() for _ in range(3)]
    reset = next(b for b in old[2].findChildren(QPushButton) if b.text() == "重置测速")
    root.takeAt(1)  # trailing spacer
    tabs = row()
    for text, index in (("性能", 1), ("灯光", 3), ("宏管理", 4)):
        btn = QPushButton(text)
        btn.setProperty("tab", True)
        btn.setProperty("selected", index == 1)
        btn.clicked.connect(lambda checked=False, idx=index: page.window()._switch_page(idx))
        tabs.addWidget(btn)
    tabs.addStretch()
    tabs.addWidget(page.pill_conn)
    tabs.addWidget(page.pill_proto)
    tabs.addWidget(page.pill_mode)
    root.addLayout(tabs)
    root.addWidget(line())
    panels = QHBoxLayout()
    panels.setSpacing(22)
    left, right = QVBoxLayout(), QVBoxLayout()
    right.setSpacing(12)
    panels.addLayout(left, 10)
    panels.addWidget(line(True))
    panels.addLayout(right, 11)
    root.addLayout(panels, 1)

    page.dev_name_lbl.setStyleSheet("color: #5e6468; font-size: 13px;")
    page.dev_name_lbl.setWordWrap(True)
    page.dev_name_lbl.setAlignment(Qt.AlignCenter)
    left.addWidget(page.dev_name_lbl)
    pad = page.polling_pad
    pad.setMinimumSize(245, 255)
    pad.setStyleSheet("background: transparent; border: none")
    pad.layout().setAlignment(Qt.AlignBottom)
    for text in (pad.rate_lbl, pad.sub_lbl):
        text.setAttribute(Qt.WA_TransparentForMouseEvents)
        text.setWordWrap(True)
    pad.setToolTip("鼠标示意图 · 在此处移动鼠标可测量回报率")
    left.addWidget(pad, 1)
    left.addLayout(row(None, reset, None))

    page.dpi_big_lbl.setMinimumWidth(0)
    page.dpi_range_lbl.setWordWrap(True)
    right.addLayout(row(label("DPI 灵敏度", "subheading"), None, page.dpi_big_lbl))
    page.dpi_slider.setMinimumHeight(22)
    page.dpi_slider.setAccessibleName("DPI 灵敏度")
    page.dpi_spin.setAccessibleName("精确输入 DPI")
    page.dpi_slider.valueChanged.connect(lambda _: page._highlight_dpi_presets(page.dpi_spin.value()))
    page.dpi_spin.valueChanged.connect(page._highlight_dpi_presets)
    right.addWidget(page.dpi_slider)
    right.addWidget(page.dpi_range_lbl)
    right.addLayout(row(*page._preset_buttons.values(), gap=4))
    right.addLayout(row(page.dpi_spin, None, page.btn_apply_dpi))
    right.addWidget(line())
    page._axis_rate = label("— Hz", "bigvalue")
    right.addLayout(row(label("回报率", "subheading"), None, page._axis_rate))
    for hz, button in page._rate_buttons.items():
        button.setText(str(hz))
        button.setToolTip(f"{hz} Hz")
    right.addLayout(row(*page._rate_buttons.values(), gap=2))
    right.addWidget(line())
    page._axis_mode = label("控制模式", "subheading")
    right.addLayout(row(page._axis_mode, None, page.btn_onboard, page.btn_host))
    right.addStretch()
    page.status_feedback.setWordWrap(True)
    right.addWidget(page.status_feedback)
    root.addWidget(line())
    page.bat_bar.setFixedHeight(8)
    page.bat_bar.setTextVisible(False)
    page.bat_bar.setMaximumWidth(160)
    root.addLayout(row(page.bat_lbl, page.bat_bar, None, page.volt_lbl))
    page._axis_heading.setText("鼠标")
    for panel in old:
        panel.hide()
        panel.deleteLater()


def arrange_overview(page):
    root = page.layout()
    root.itemAt(1).layout().setSpacing(0)
    page.card_macro_state.setObjectName("Last")
    for card in (page.card_total, page.card_battery_cnt, page.card_primary_bat, page.card_macro_state):
        card.sub_lbl.setWordWrap(True)
        card.sub_lbl.setMaximumHeight(42)
        card.layout().setContentsMargins(14, 4, 14, 4)
    for btn in page._filter_buttons.values():
        btn.setProperty("tab", True)
        btn.style().unpolish(btn)
        btn.style().polish(btn)
    page.scan_time_lbl.setWordWrap(True)
    page.scan_time_lbl.setAlignment(Qt.AlignRight | Qt.AlignVCenter)
    page.table.setShowGrid(False)
    page.table.setAlternatingRowColors(True)
    page.table.verticalHeader().setDefaultSectionSize(40)
    page.detail_text.setMaximumHeight(115)
    page.detail_text.parentWidget().layout().itemAt(0).widget().setText("设备详情  /  HID 接口")


def section(text):
    item = QLabel(text)
    item.setObjectName("Section")
    return item


def arrange_window(window):
    screen = QApplication.primaryScreen().availableGeometry()
    window.resize(min(1260, screen.width()-32), min(780, screen.height()-48))
    window.setMinimumSize(900, 580)
    window.setWindowTitle("USBPeripheralHub  ·  外设控制中心")
    workspace = window.centralWidget()
    workspace.setObjectName("Workspace")
    main = workspace.layout()
    rail = window.findChild(QFrame, "Sidebar")
    rail.setObjectName("Rail")
    rail.setFixedWidth(210)
    nav = rail.layout()
    nav.setContentsMargins(10, 10, 10, 14)
    nav.setSpacing(4)
    for name in ("BrandTitle", "BrandSub"):
        rail.findChild(QLabel, name).hide()
    mark = Wordmark()
    mark.setFixedHeight(48)
    nav.insertWidget(0, mark)
    buttons = window._nav_buttons
    for idx, button in enumerate(buttons):
        button.setText("  " + PAGES[idx])
        button.setIcon(icon(idx))
        button.setIconSize(QSize(20, 20))
        button.setCursor(Qt.PointingHandCursor)
    nav.insertWidget(nav.indexOf(buttons[1]), section("我的设备"))
    nav.insertWidget(nav.indexOf(buttons[4]), section("管理"))
    nav.removeWidget(buttons[5])
    nav.addWidget(buttons[5])
    window._sb_placeholder.setWordWrap(True)
    # Battery lists can grow after hotplug. Let them scroll without displacing Settings.
    battery = window._sidebar_bat_layout.parentWidget()
    battery_area = QScrollArea()
    battery_area.setObjectName("BatteryArea")
    battery_area.setWidgetResizable(True)
    battery_area.setHorizontalScrollBarPolicy(Qt.ScrollBarAlwaysOff)
    nav.removeWidget(battery)
    battery_area.setWidget(battery)
    nav.insertWidget(nav.indexOf(buttons[5]), battery_area, 1)
    battery_area.setAlignment(Qt.AlignBottom)
    battery.setSizePolicy(QSizePolicy.Preferred, QSizePolicy.Maximum)
    # Preserve the original stack's page order, including the traffic extension.
    stack = window.stack
    main.removeWidget(stack)
    body = QVBoxLayout()
    body.setSpacing(0)
    main.addLayout(body, 1)
    toggle = QPushButton()
    toggle.setIcon(icon(7))
    toggle.setToolTip("切换侧边栏")
    toggle.setAccessibleName(toggle.toolTip())
    toggle.setObjectName("Toolbar")
    toggle.clicked.connect(lambda: rail.setVisible(rail.isHidden()))
    trail = QLabel()
    trail.setObjectName("Trail")
    top = QFrame()
    top.setObjectName("TopLine")
    bar = row(toggle, trail, None)
    bar.setContentsMargins(20, 5, 24, 5)
    top.setLayout(bar)
    body.addWidget(top)
    for i in range(stack.count()):
        page = stack.widget(i)
        page.setObjectName("Page")
        for heading in page.findChildren(QLabel):
            if heading.property("heading"):
                heading.setText(["我的设备", "鼠标", "显示器", "外设灯光", "宏管理", "软件设置", "流量监控"][i])
            if heading.property("muted") and len(heading.text()) > 35:
                heading.setWordWrap(True)
    arrange_mouse(window.mouse_page)
    arrange_overview(window.devices_page)
    scroll = QScrollArea()
    scroll.setWidgetResizable(True)
    scroll.setWidget(stack)
    body.addWidget(scroll, 1)

    def changed(index):
        group = "我的设备" if index in (1, 2, 3) else "管理" if index else "外设"
        trail.setText(f"{group}   /   {PAGES[index]}")
        scroll.verticalScrollBar().setValue(0)
        scroll.horizontalScrollBar().setValue(0)
    stack.currentChanged.connect(changed)
    changed(stack.currentIndex())


def install_studio_makeover():
    global INSTALLED
    if INSTALLED:
        return
    INSTALLED = True
    theme.DARK_STYLESHEET = QSS
    PollingRatePad.paintEvent = draw_mouse
    bind = MousePage._bind_device

    def bind_device(self, state):
        bind(self, state)
        if not hasattr(self, "_axis_heading"):
            return
        self._axis_heading.setText(state.name if state else "鼠标")
        self.dev_name_lbl.setVisible(state is None)
        self._axis_mode.setVisible(not self.btn_onboard.isHidden())
        hz = state.report_rate_hz if state else None
        self._axis_rate.setText(f"{hz} Hz" if hz else "— Hz")
        self.device_combo.setToolTip(self.device_combo.currentText())
        if not state or state.dpi is None:
            self._highlight_dpi_presets(None)
            self.dpi_range_lbl.setText("当前设备不支持调节 DPI" if state else "连接支持的鼠标后可调节 DPI")
        for dpi, button in self._preset_buttons.items():
            button.setEnabled(self.dpi_spin.isEnabled()
                              and self.dpi_spin.minimum() <= dpi <= self.dpi_spin.maximum())
        if not state:
            for rate, button in self._rate_buttons.items():
                button.setVisible(rate <= 1000)
                button.setProperty("selected", False)
                button.style().unpolish(button)
                button.style().polish(button)
    MousePage._bind_device = bind_device
    upstream_init = MainWindow.__init__

    def init(self):
        upstream_init(self)
        arrange_window(self)
    MainWindow.__init__ = init


def apply_studio_app_style(app: QApplication):
    app.setStyle("Fusion")
    palette = QPalette()
    for role, color in [(QPalette.Window, "#f1f2f2"), (QPalette.WindowText, "#202224"),
                        (QPalette.Base, "#f9fafa"), (QPalette.Button, "#e5e7e8"),
                        (QPalette.Text, "#202224"), (QPalette.ButtonText, "#202224"),
                        (QPalette.Highlight, "#303439"), (QPalette.HighlightedText, "#ffffff")]:
        palette.setColor(role, QColor(color))
    app.setPalette(palette)
