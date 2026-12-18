"""Exercise the packaged Qt UI offscreen with hardware and OS services disconnected."""
import hashlib
import marshal
import os
import sys
import types
import zlib
from unittest.mock import MagicMock
from build import ROOT, SOURCE, VERSION, locate, modules

os.environ["QT_QPA_PLATFORM"] = "offscreen"
from PySide6.QtCore import QCoreApplication, QEvent
from PySide6.QtWidgets import QApplication, QFrame, QPushButton
from PySide6.QtGui import QIcon


def package(name):
    module = types.ModuleType(name)
    sys.modules[name] = module
    if "." in name:
        parent, attr = name.rsplit(".", 1)
        setattr(sys.modules[parent], attr, module)
    module.__path__ = []
    return module


def load(name):
    name = "app." + name
    module = package(name)
    exec(marshal.loads(zlib.decompress(archive[name][1])), vars(module))
    return module


def stub(name, **attributes):
    m = package("app." + name)
    m.__dict__.update(attributes)
    m.__getattr__ = lambda key: MagicMock()
    return m


original = SOURCE.read_bytes()
assert hashlib.sha256(original).hexdigest() == VERSION
data = (ROOT / "dist" / SOURCE.name).read_bytes()
a, b, _ = locate(data)
c, d, _ = locate(original)
archive = modules(data[a:b])
for name, raw in modules(original[c:d]).items():
    if not name.startswith("app.ui."):
        assert raw == archive[name]

for key in ("app", "app.devices", "app.macros", "app.ui"):
    package(key)
for key in ("devices.hid_scanner", "devices.hotplug", "devices.logitech_gkey",
            "devices.monitors", "devices.reactive_rgb", "macros.engine"):
    stub(key)
stub("macros.win32_input", KEY_NAME_TO_VK={"SPACE": 32}, key_label=str)
stub("macros.storage", CONFIG_DIR="Test", load_macros=list, load_settings=dict,
     load_lighting_profiles=dict)
stub("devices.clash_traffic", format_bytes=str, format_speed=lambda v, **opts: str(v))
models = load("models")
load("devices.g913_layout")
for key in ("theme", "devices_page", "display_page", "per_key_widget", "lighting_page",
            "macro_page", "mouse_page", "settings_page", "tray_popup"):
    load("ui." + key)
stub("ui.tray")
main = load("ui.main_window")
main.render_app_tray_icon = QIcon
main.MainWindow._start_scan = lambda *args, **kwargs: None
traffic = load("ui.traffic_page")
traffic.TrafficMonitorPage._on_tick = lambda *args: None
traffic.TrafficMonitorPage.refresh_all = lambda *args: None
traffic.install_traffic_integration()
style = load("ui.studio_theme")
style.install_studio_makeover()
app = QApplication([])
style.apply_studio_app_style(app)
app.setStyleSheet(style.theme.DARK_STYLESHEET)
window = main.MainWindow()
window.resize(1260, 780)
window.show()
window._on_scan_done([], [], [], [], 0, "启动扫描")
QCoreApplication.sendPostedEvents(None, QEvent.DeferredDelete)
app.processEvents()
mouse = window.mouse_page
assert not mouse.btn_apply_dpi.isEnabled()
print("Stack", window.stack.size(), "minimum", window.stack.minimumSizeHint())
for i, button in enumerate(window._nav_buttons):
    button.click()
    app.processEvents()
    assert window.stack.currentIndex() == i
    print(button.text(), window.stack.currentWidget().minimumSizeHint())
    if "--preview" in sys.argv:
        window.grab().save(str(ROOT / "dist" / f"page-{i}.png"))
window._switch_page(1)
for i in range(2):
    window.findChild(QPushButton, "Toolbar").click()
    assert window.findChild(QFrame, "Rail").isHidden() == (i == 0)

state = models.LogitechDeviceState(
    "Wireless Mouse", 0x046D, 1, 1, b"test", connection_type="2.4 GHz",
    battery_percent=86, battery_status="放电中", dpi=models.DpiState(1600),
    supported_report_rates=[125, 250, 500, 1000, 2000], report_rate_hz=1000,
    onboard_mode="板载模式")
device = models.DeviceInfo(id="test", name=state.name, category="mouse", vid=state.vid, pid=state.pid,
                           protocol="HID++", connection="2.4 GHz", battery_percent=86,
                           battery_status="放电中", battery_source="HID++")
window._on_scan_done([device], [state], [], [], 10, "测试扫描")
QCoreApplication.sendPostedEvents(None, QEvent.DeferredDelete)
assert window.devices_page.table.rowCount() == 1
# Qt queues a second layout pass when the battery list changes.
app.processEvents()
app.processEvents()
battery = window._sidebar_bat_layout.parentWidget()
assert battery.height() >= battery.minimumSizeHint().height()
assert mouse.btn_apply_dpi.isEnabled()
assert mouse._axis_heading.text() == state.name
assert mouse._axis_rate.text() == "1000 Hz"
assert mouse._preset_buttons[1600].property("selected")
assert mouse._rate_buttons[2000].isVisible() and not mouse._rate_buttons[8000].isVisible()
if "--preview" in sys.argv:
    window.grab().save(str(ROOT / "dist" / "mouse.png"))
mouse.apply_dpi_requested.disconnect()
writes = []
mouse.apply_dpi_requested.connect(lambda device, dpi: writes.append((device, dpi)))
mouse.dpi_slider.setValue(2150)
assert not mouse._preset_buttons[1600].property("selected")
mouse.btn_apply_dpi.click()
assert writes == [(state, 2150)]
mouse.apply_rate_requested.disconnect()
rates = []
mouse.apply_rate_requested.connect(lambda device, rate: rates.append((device, rate)))
mouse._rate_buttons[2000].click()
assert rates == [(state, 2000)]
mouse._preset_buttons[800].click()
assert writes[-1] == (state, 800)
mouse.update_mice([])
assert not mouse.btn_apply_dpi.isEnabled()
assert not mouse._rate_buttons[2000].isVisible()
assert mouse._axis_rate.text() == "— Hz"
print("Offline checks passed")
