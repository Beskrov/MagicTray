<p align="center"><img src="Assets/banner.jpg" alt="MagicTray" width="760"></p>

# MagicTray — 面向 HONOR 笔记本的轻量级 Windows 托盘工具

[English](README.md) | [Русский](README.ru.md)

[![最新版本](https://img.shields.io/github/v/release/Beskrov/MagicTray?label=%E4%B8%8B%E8%BD%BD)](https://github.com/Beskrov/MagicTray/releases/latest)
[![平台](https://img.shields.io/badge/%E5%B9%B3%E5%8F%B0-Windows%2010%20%7C%2011%20x64-blue)](#运行要求)
[![许可证: GPL-3.0](https://img.shields.io/badge/%E8%AE%B8%E5%8F%AF%E8%AF%81-GPL--3.0-blue)](LICENSE)

**MagicTray** 是一款轻量、便携的 Windows 系统托盘工具，适用于 **HONOR MagicBook** 系列笔记本（支持 Intel、AMD 以及 Intel Core Ultra + NVIDIA RTX HUNTER 机型）。它直接与 HONOR BIOS WMI（`OemWMIMethod.OemWMIfun` / `OemWMIEvent`）、电池 IOCTL、Goodix 触控板、Intel `ControlLib.dll`、Windows `powrprof.dll` 与 NVIDIA `NVAPI` 通信——低内存占用（约 25 MB）、无遥测、无强制后台服务，且**不会误唤醒**处于 `D3cold` 深度休眠状态的独立显卡。

## 核心功能

### 控制台与 5 组会话配置
- **控制台（左键点击托盘图标或快捷键）：** 6 个按需加载选项卡（**面板 / 显卡 / 电源 / 屏幕 / 快捷键 / 工具**），支持底部 / 左侧 / 顶部切换及 `Ctrl+1…6` 快速跳转。
- **5 组会话配置方案：** 一键切换性能与功耗组合（重启后自动恢复默认），支持零后台轮询的**事件触发场景**（插拔电源、低电量 ≤ 25%、外接显示器、锁屏）、“静音”配置下自动暂停空闲 GPU 触发源，以及按方案启动/关闭指定程序。
- **游戏与应用自动配置（`.exe`）：** 启动指定程序时自动切换 CPU 睿频、色彩模式或 HUNTER 模式，退出后自动恢复。

### 电池、电源与风扇噪音诊断
- **硬件充电保护：** 居家（`40–70%`）、办公（`70–90%`）、差旅（`95–100%`）与关闭（`0–100%`），休眠/睡眠唤醒后自动校验并恢复。
- **单次充至 100%：** 出行前临时解除上限，充至 `≥ 99%` 或拔掉电源后自动恢复原有保护阈值。
- **零唤醒实时遥测：** 通过 `IOCTL_BATTERY_QUERY_STATUS` 直读实时功耗、电池健康度、循环次数与预计充满时间；悬浮提示**绝不唤醒休眠中的 NVIDIA RTX 独显**。
- **BIOS 性能与合盖控制：** 智能 / 高性能（`Fn+P`）/ **HUNTER 狂暴模式**、BIOS 开盖自动开机（`GPLO/SPLO`）、Windows 开盖唤醒（`LIDOPENWAKE`）、风扇除尘（`0x02 0x02 0x2D`）、Charge Turbo 极速充电及一键重启进入 UEFI。
- **4 档 CPU 睿频与核显管理：** 全开、**游戏限频（≤ 3.6 GHz）**、高效节能与关闭（`powrprof.dll`），同时提供 **Intel / AMD 核显功耗策略与 Windows 11 电源模式调节**。
- **风扇噪音与触发源分析器：** 一键排查后台 CPU 占用、`D0 ↔ D3` 独显唤醒循环、快充发热、激进电源计划、`PROCTHROTTLEMIN`、关闭的 `PCIe ASPM` 以及核显高功耗因素——支持**勾选即修**与硬件清灰/硅脂维护建议。
- **极致低开销：** 开启 Windows 11 效能模式（`EcoQoS`）并在关闭窗口后自动整理内存工作集。

### 显卡与屏幕控制
- **独立显卡 D3cold 零唤醒控制：** 基于 `SetupAPI` / `CfgMgr32` 的被动式电源状态识别、BIOS WMI 独显硬开关、插电/电池自动切换，以及**外接显示器安全锁**（`HasMonitorOnNvidia()`）。
- **NVIDIA NVAPI 超频与帧率上限：** 核心与显存频率滑块搭配一键预设（默认 / 游戏 / 最大）和驱动级全局 FPS 上限（`NVDRS`）。
- **NVIDIA 显示模式向导（Optimus / Advanced Optimus / MUX）：** 一键打开 NVIDIA 控制面板（*管理显示模式*）、Windows 图形设置，以及内置各模式优缺点对比指南。
- **屏幕刷新率与色彩配置：** 调节刷新率（`60–165 Hz`）、Native / sRGB / DCI-P3 / 自定义 `.icc`/`.icm` / Intel 3D LUT、外接或远程时切换内置屏幕，以及**黑屏遮罩**（0% 亮度叠加全黑画面但不休眠，按任意键或点击鼠标自动恢复）。

### 键盘、触控板、效率与维护
- **智能键盘背光与 `Fn-Lock`：** 亮度调节、环境光传感器（ALS）自动背光、鼠标/触控板唤醒、定时计划、`Win+L` 与低电量自动熄灯，以及 BIOS `Fn-Lock`。
- **Goodix 压感触控板与全局快捷键：** 震动强度、压感灵敏度、边缘滑动调亮度/音量、`F7` 麦克风静音指示灯、`F8` 摄像头隐私开关、`F9` Wi-Fi 开关、`F10–F12` 动作自定义，以及 **58 项自定义全局快捷键**（`RegisterHotKey`）。
- **实用工具与外观：** **定时休眠**（倒计时期间阻止休眠、支持自定义时/分）、**远程工作模式**（插电合盖不休眠）、**剪贴板历史**（保留最近 25 条文本/图片）、**画圈搜索**（本地 Windows OCR + 翻译 + 搜索）、**荣耀空间音频**，以及完整适配 Windows 11 的**浅色 / 深色 / 跟随系统主题**。
- **HONOR 官方驱动与 BIOS 更新：** 自动比对官方目录并校验 `SHA-256` 与数字签名，支持**全部更新**批量下载与顺序安装、驱动 `.zip` 备份与导入、JSON 配置备份及**托盘菜单自定义 2.0**。

## 运行要求
- Windows 10 或 Windows 11 (x64)
- 已安装官方 `HnOsd` / `HwOsd` ACPI-WMI 驱动的 HONOR 笔记本（通用电源、屏幕、OCR 与剪贴板等功能也适用于普通 Windows 笔记本）
- **无需**安装或保持荣耀电脑管家在后台运行

## 快速开始
1. 从 [GitHub Releases](https://github.com/Beskrov/MagicTray/releases/latest) 下载发布文件（可按需核对 `SHA256SUMS.txt`）：
   - `MagicTray.exe` — 独立完整版（无需安装 .NET 即可直接在纯净 Windows 10/11 上运行）。
   - `MagicTray-lite-net10.exe` — 轻量版（约 2.8 MB，需已安装 `.NET 10 Desktop Runtime`）。
2. 将其放在任意固定目录（例如 `C:\Tools\MagicTray\MagicTray.exe`）并运行。
3. 左键点击托盘图标打开**控制台**，右键打开菜单。首次执行硬件调节时，程序会提示创建一条计划任务（`MagicTray Privileged Hardware`），此后即可免重复 UAC 弹窗静默切换。

## 从源码构建

```powershell
# 运行自动化测试
dotnet test MagicTray.sln -c Release

# 构建轻量单文件版（需安装 .NET 10 Desktop Runtime）
dotnet publish MagicTray.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o publish

# 或构建独立完整版并生成 SHA256SUMS.txt
./build.ps1
```

## 隐私与安全
- 零遥测、零统计分析、无需登录账号。
- 仅在检查 GitHub Releases 更新或用户主动打开**驱动更新**界面时访问网络。
- 针对 Windows Defender 安全性设计：全部采用原生 Win32 API（不调用 `sc.exe`、`net.exe`，不向 `%TEMP%` 复制自身，不篡改系统服务）。
- **关于 Windows SmartScreen（“未知发布者”）提示：** 由于 `v1.0.0` 为独立开源版本且暂未附加商业数字签名（我们正在申请 **SignPath Foundation** 开源免费代码签名），首次运行从网络下载的 `.exe` 时 Windows 可能会弹出蓝色 SmartScreen 提示。可点击 **更多信息 → 仍要运行**。所有官方发布文件均由 [GitHub Actions](.github/workflows/build.yml) 从公开源码自动构建，并附带 `SHA256SUMS.txt` 校验和（`Get-FileHash .\MagicTray.exe -Algorithm SHA256`）。
- 文件校验与漏洞反馈详情请参阅 [CODE_SIGNING_POLICY.md](CODE_SIGNING_POLICY.md) 与 [SECURITY.md](SECURITY.md)。

## 致谢与项目渊源
MagicTray 最初受 [Wintego/Honor-PC-Helper](https://github.com/Wintego/Honor-PC-Helper) 启发并在此基础上进行了深度重构（注：原上游仓库未附带正式 `LICENSE` 文件）；随后围绕独立架构重写了控制台界面、风扇噪音分析器、NVIDIA/AMD/Intel 控制及多项工具，作为独立开源项目持续演进。

## 许可证
基于 [GNU General Public License v3.0 (GPL-3.0)](LICENSE) 许可证发布。MagicTray 为独立开源项目，与 HONOR 官方无隶属关系。
