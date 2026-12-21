# USB 外设控制中心 (USBPeripheralHub)

面向 Windows 10/11 的轻量原生 **.NET 8 WPF** 外设与桌面控制中心（单文件发布仅 ~1.1 MB），提供外设电量监控、鼠标硬件调参、显示器 DDC/CI 亮度调节、Logitech G913 单键 RGB 背光与快速休眠唤醒、软件宏引擎，以及 Clash Verge / Mihomo 分流流量实时监控。

> 可直接前往 [Releases](https://github.com/allanlin0718-netizen/USBPeripheralHub/releases/latest) 下载单文件可执行程序 `USBPeripheralHub.exe`（需已安装 [.NET 8 Desktop Runtime x64](https://dotnet.microsoft.com/download/dotnet/8.0)）。

## 界面预览

| 设备与电量 | G913 单键背光 |
| :---: | :---: |
| ![设备与电量](docs/devices.png) | ![G913 单键背光](docs/lighting.png) |

| 鼠标调参 & Raw Input 测速 | 托盘快捷浮窗 |
| :---: | :---: |
| ![鼠标调参](docs/mouse.png) | ![托盘浮窗](docs/tray.png) |

## 主要功能

- **设备与无线电量**：原生 Win32 HID 设备扫描，实时读取 Logitech HID++ 2.0/4.2 与 ATK/VGN/VXE CompX 17B (`0x08`) 无线电量、电压及休眠状态。
- **鼠标硬件调参与实时回报率**：直接读写硬件 EEPROM 调整 DPI 与 `125–8000 Hz` USB 回报率；内置独立 Win32 `WM_INPUT` (`RIM_TYPEMOUSE`) 原始鼠标包采样线程，实测最高 `8000 Hz`（非鼠标页自动卸载，平时零开销）。
- **显示器亮度 / 对比度**：支持多显示器 DDC/CI（`dxva2.dll`）与笔记本 WMI 背光调节及全局同步。
- **Logitech G913 单键背光与休眠唤醒**：支持 122 键全尺寸单键独立上色（`0x8081`）、按键反馈高光、无操作自动熄灯与 `WM_INPUT` Raw Input 瞬时唤醒。
- **软件宏引擎**：按需安装低级键鼠钩子（仅开启宏或录制时启用），支持单次触发、按住连发、开关循环与录制编辑。
- **Clash Verge / Mihomo 分流监控**：支持 Named Pipe / HTTP 自动探测及 `iphlpapi.dll` 物理网卡直连回退，提供代理/直连实时速率曲线、24 小时与 14 天分流柱图及活跃连接管理。
- **夜间 / 白天双主题 & 紧凑托盘浮窗**：支持无边框窗口一体化标题栏与实时双主题切换，右键托盘快速查看电量、调亮度、切 DPI 与看实时代理/直连速率。

## 从源码构建

需要 **.NET 8 SDK**（Windows x64）：

```powershell
# 运行构建
dotnet build USBPeripheralHub.csproj -c Release -r win-x64

# 发布单文件 EXE（依赖系统 .NET 8 Desktop Runtime，约 1.1 MB）
dotnet publish USBPeripheralHub.csproj -c Release -r win-x64 --no-self-contained -p:PublishSingleFile=true -p:DebugType=none -p:DebugSymbols=false -o publish
```

## 配置文件位置

运行配置、灯光方案、宏规则与历史分流统计默认保存在 `%USERPROFILE%\.usb_peripheral_hub\`。
