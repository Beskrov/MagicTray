<p align="center"><img src="Assets/banner.jpg" alt="MagicTray" width="760"></p>

# MagicTray — 面向 HONOR、HUAWEI 及通用 Windows 笔记本的轻量级托盘工具

[English](README.md) | [Русский](README.ru.md)

[![最新版本](https://img.shields.io/github/v/release/Beskrov/MagicTray?label=%E4%B8%8B%E8%BD%BD)](https://github.com/Beskrov/MagicTray/releases/latest)
[![平台](https://img.shields.io/badge/%E5%B9%B3%E5%8F%B0-Windows%2010%20%7C%2011%20x64-blue)](#运行要求与快速开始)
[![许可证: GPL-3.0](https://img.shields.io/badge/%E8%AE%B8%E5%8F%AF%E8%AF%81-GPL--3.0-blue)](LICENSE)

**MagicTray** 是一款轻量、便携的 Windows 托盘工具，适用于 **HONOR MagicBook**、**HUAWEI MateBook** 及所有 **Windows 10/11 笔记本**。直接调用 ACPI-WMI、电池 IOCTL、Goodix 触控板、Windows `powrprof.dll`、Intel `ControlLib`、NVIDIA `NVAPI`/`NVML` 与 `D3DKMT`——内存仅约 25–35 MB、零追踪零广告，且严格避免误唤醒 `D3cold` 休眠独显。

## 界面概览：左键控制台与右键托盘菜单

<table>
  <tr>
    <td width="58%" align="center" valign="top">
      <strong>左键：6 分页控制台（Control Deck）</strong><br>
      <sub>配置方案、BIOS 模式、RTX 独显、充电阈值、屏幕与工具。</sub><br><br>
      <img src="Assets/Screenshots/deck_main.png" alt="MagicTray 控制台" width="440">
    </td>
    <td width="42%" align="center" valign="top">
      <strong>右键：高度可定制的托盘菜单</strong><br>
      <sub>自由置顶常用项，或一键切换为零后台纯手动模式。</sub><br><br>
      <img src="Assets/Screenshots/tray_menu.png" alt="MagicTray 托盘菜单" width="260">
    </td>
  </tr>
</table>

<p align="center"><img src="Assets/Screenshots/tray_constructor.png" alt="MagicTray 托盘菜单自定义器" width="760"></p>

<details>
<summary>更多截图：GPU 超频与 CPU 睿频、快捷键与文本布局转换、HONOR 驱动与 BIOS</summary>
<br>
<table>
  <tr>
    <td width="50%" align="center" valign="top"><img src="Assets/Screenshots/deck_gpu.png" alt="性能与显卡分页" width="400"></td>
    <td width="50%" align="center" valign="top"><img src="Assets/Screenshots/deck_hotkeys.png" alt="快捷键分页" width="400"></td>
  </tr>
  <tr>
    <td colspan="2" align="center" valign="top"><img src="Assets/Screenshots/drivers_bios.png" alt="HONOR 驱动与 BIOS" width="760"></td>
  </tr>
</table>
</details>

## 核心功能矩阵

| 类别 | 功能亮点 |
| :--- | :--- |
| **电源与散热** | BIOS 性能模式（静音 / 平衡 / 性能 / `HUNTER`）、自定义风扇曲线与除尘、分核 CPU 睿频策略、5 组配置、**自动场景 2.0**（定时/条件触发、Alt+Tab 保持）及电池自动省电。 |
| **显卡与传感器** | 独显热开关（外接屏幕保护与重启保持）、**NVAPI** 超频/降频 + **NVML** 核心频率上限（`900–2700 MHz`）、过热自动归零、被动 PnP 故障码诊断，以及免提权 AMD/Intel **核显实时传感器**。 |
| **屏幕与色彩** | 刷新率切换与 DRR/`ControlLib`、内置 `.icc`/`.icm` 预设与唤醒自动重应用、护眼/电子书模式、暗部提亮、外接显示器 `DDC/CI` 亮度及一键熄屏黑幕。 |
| **输入与相机** | Goodix 压感震动与边缘手势、**F7** 麦克风与 **F8** 摄像头柔和隐私开关（`multipinmft`/`honorcamera` + Windows 隐私回退）、麦克风循环切换、Windows 11 区域录屏（`Win+Shift+R`）、**Copilot** 键重映射、`Fn+F10–F12`、精选 **Win32 全局快捷键** 与布局转换。 |
| **工具与自定义** | **迷你监控**（逐像素透明、ETW `FPS / 1% Low`、SSD 温/率、游戏穿透模式）、被动 **SSD 健康度**（`TBW`/通电时长/°C）、**功耗与噪音 2.0** + 遥测清理 + 硬件体检、画圈搜索 2.0（离线 OCR 与图片划词）、清洁模式、剪贴板历史、**托盘/控制台自定义器** 及“关闭全部后台活动”。 |
| **安全与外观** | `.bak` 原子写入保护、按住 `Shift` 安全跳过启动项、**8** 套视觉风格、**2** 款动态矢量托盘图标、统一的**紧凑托盘菜单**（默认 5 个不重复的快捷图标、悬停侧边子菜单，中键点击打开快捷配置条）及事件驱动**窗口布局保护**（实验性）。 |

## 运行要求与快速开始
1. **Windows 10 / 11 (x64)** —— HONOR/HUAWEI 机型可直接控制 ACPI-WMI BIOS 功能（无需安装 *HONOR PC Manager* 或 *HONOR OSD*，检测到官方组件时自动礼让）。通用屏幕、电池、快捷键、OCR 与监控适用于各类 Windows 笔记本。
2. 前往 [GitHub Releases](https://github.com/Beskrov/MagicTray/releases/latest) 下载 `MagicTray.exe`（独立单文件）或 `MagicTray-lite-net10.exe`（需 `.NET 10 Desktop Runtime`），建议核对 `SHA256SUMS.txt`。
3. 放入固定文件夹即可运行（支持 `--portable` / `MagicTray.portable`；默认按用户隔离配置至 `%LOCALAPPDATA%\MagicTray`）。首次切换底层开关时可创建单条计划任务以避免重复 UAC 弹窗。

```powershell
# 运行自动化测试与单文件发布构建
dotnet test MagicTray.sln -c Release
dotnet publish MagicTray.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o publish
```

## 隐私、SmartScreen 与开源许可
- **零追踪零广告：** 仅在手动检查驱动或检测 GitHub 新版本时联网（升级强制校验 `SHA-256`）。严格采用安全 Win32 API（CI 含 Defender 扫描与 SLSA 构建溯源）。
- **SmartScreen 提示：** 在获得开源代码签名证书前——**欢迎在 GitHub 点亮 ★ Star，助力项目申请 SignPath Foundation 免费代码签名证书以消除 SmartScreen 提示！**——校验哈希后点击 **仍要运行** 即可。详见 [SECURITY.md](SECURITY.md) 与 [docs/CODE_SIGNING_POLICY.md](docs/CODE_SIGNING_POLICY.md)。
- 灵感源自 [Wintego/Honor-PC-Helper](https://github.com/Wintego/Honor-PC-Helper) *(在其基础上重构并发展为独立架构、控制台界面、硬件诊断及多平台工具集)*。
- 基于 [GPL-3.0](LICENSE) 开源协议发布。独立开源项目，与 HONOR 官方无隶属关系。

## 支持项目
- **★ 在 GitHub 点亮 Star** —— 助力申请 SignPath 免费开源代码签名证书
- **CloudTips：** [https://pay.cloudtips.ru/p/09ab6461](https://pay.cloudtips.ru/p/09ab6461)
- **Telegram Tribute：** [https://t.me/tribute/app?startapp=dViY](https://t.me/tribute/app?startapp=dViY)
- **Tribute Web（网页端）：** [https://web.tribute.tg/d/ViY](https://web.tribute.tg/d/ViY)

## 联系方式与反馈
- **Telegram：** [@beskrov](https://t.me/beskrov)
- **邮箱：** [frozencorehc24@gmail.com](mailto:frozencorehc24@gmail.com)
