# USBPeripheralHub · AXIS 界面版

启动新版请使用 **dist/USBPeripheralHub.exe**。根目录的同名程序是原版，保留它可重新构建和回退。两个版本使用相同的配置，请先退出已运行的版本。

![鼠标页离屏预览，使用测试设备数据](docs/mouse.png)

- 点击左上角按钮可以收起侧栏。控制中心保留设备筛选、接口详情和电量统计。
- 鼠标页左侧是通用鼠标示意图和回报率测速区。右侧显示所选设备支持的 DPI、回报率及模式。拖动滑块后点击「写入硬件 DPI」，直接点击档位会沿用原版的一键写入行为。
- 显示器、灯光、宏、软件设置、流量监控和托盘仍连接原应用的服务。截图中的测试数据只在离屏检查中使用。

## 构建

上游提交 `76d47c7` 只包含一个 PyInstaller Windows 发行文件。构建脚本会检查原版 SHA-256，使用 `ui/studio_theme.py` 和 `ui/axis.qss` 重新生成它的主题模块，并调整其他界面的内嵌颜色。设备、宏、网络和运行库沿用原版。请勿用新版覆盖根目录的输入文件。

在项目根目录使用 CPython 3.12。Windows 上可执行以下命令。

```powershell
py -3.12 -m pip install pefile==2024.8.26
py -3.12 build.py
```

产物面向 Windows x64。运行时无需另装 Python。

## 检查

```powershell
py -3.12 -m pip install PySide6-Essentials==6.9.3
py -3.12 check_ui.py --preview
```

检查会从新版 EXE 读取界面模块，在隔离的 Qt 离屏窗口中模拟设备，断开真实硬件、系统托盘、流量采集和宏服务。它核对七页导航、侧栏、设备列表、DPI 和回报率信号、离线状态及非 UI 模块的一致性。`--preview` 会在 dist 生成截图。Windows 启动、托盘菜单和真实设备行为需要在目标机器上验证。
