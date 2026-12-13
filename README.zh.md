<p align="center"><img src="Assets/banner.jpg" alt="MagicTray" width="760"></p>

# MagicTray — 面向 HONOR、HUAWEI 及通用 Windows 笔记本的轻量级托盘工具

[English](README.md) | [Русский](README.ru.md)

[![最新版本](https://img.shields.io/github/v/release/Beskrov/MagicTray?label=%E4%B8%8B%E8%BD%BD)](https://github.com/Beskrov/MagicTray/releases/latest)
[![平台](https://img.shields.io/badge/%E5%B9%B3%E5%8F%B0-Windows%2010%20%7C%2011%20x64-blue)](#运行要求)
[![许可证: GPL-3.0](https://img.shields.io/badge/%E8%AE%B8%E5%8F%AF%E8%AF%81-GPL--3.0-blue)](LICENSE)

**MagicTray** 是一款轻量、便携的 Windows 系统托盘工具，适用于 **HONOR MagicBook**、**HUAWEI MateBook** 以及所有 **Windows 10/11 笔记本**。它直接与 HONOR/HUAWEI ACPI-WMI（`OemWMIMethod.OemWMIfun` / `OemWMIEvent`）、电池 IOCTL、Goodix 触控板、Intel `ControlLib.dll`、Windows `powrprof.dll` 与 NVIDIA `NVAPI` 通信——低内存占用（约 25–35 MB）、无遥测、无强制后台服务，且**不会误唤醒**处于 `D3cold` 深度休眠状态的独立显卡。

## 界面一览与高度可定制性

MagicTray 将两种互补的操作方式融为一体——左键快速打开视觉化的 **控制台（Control Deck）**，右键展开原生的 **深色托盘菜单**——并内置 **托盘菜单自定义器 2.0**，由您完全掌控界面精简程度与后台功能开关。

<table>
  <tr>
    <td width="58%" align="center" valign="top">
      <strong>左键：6 分页控制台（Control Deck）</strong><br>
      <sub>一目了然地切换场景配置、BIOS 模式、RTX 独显、充电阈值、屏幕与工具。</sub><br><br>
      <img src="Assets/Screenshots/deck_main.png" alt="MagicTray 控制台" width="440">
    </td>
    <td width="42%" align="center" valign="top">
      <strong>右键：原生深色 Windows 托盘菜单</strong><br>
      <sub>扁平直达常用开关，次要工具收纳在<em>更多设置</em>子菜单中。</sub><br><br>
      <img src="Assets/Screenshots/tray_menu.png" alt="MagicTray 原生托盘菜单" width="260">
    </td>
  </tr>
</table>

### 托盘菜单自定义器 2.0 — 极简或全能，自由组合

<p align="center"><img src="Assets/Screenshots/tray_constructor.png" alt="MagicTray 托盘菜单自定义器" width="760"></p>

- **全部 50 个程序模块三段式布局：** 可将高频项保留在**主菜单**、次要功能归入**更多设置**，或彻底**隐藏**不需要的项目——新增功能默认不会直接塞入托盘，完全由您在自定义器中选择，当前机型不支持的功能则折叠在最底部。
- **清晰标记运行需求（`[Bg]` / `[Admin]` / `[No bg]`）：** 每项功能均明确标出是否依赖后台常驻、是否仅需一次性管理员计划任务授权，或直接写入 BIOS / Windows。
- **一键进入零后台模式：** 按后台/管理员条件筛选，或直接点击 **Disable all background activity**，一键停用所有后台定时触发器，变成纯粹的手动工具。
- **硬件自适应识别：** 自动检测本机实际硬件（NVIDIA 独显、高刷屏、Goodix 触控板、环境光传感器、Charge Turbo 与 HONOR WMI），自动禁用或隐藏当前机型不支持的选项。

<details>
<summary>更多界面截图：GPU 超频与 CPU 睿频、快捷键与文本布局转换、HONOR 驱动与 BIOS 管理</summary>
<br>
<table>
  <tr>
    <td width="50%" align="center" valign="top">
      <strong>GPU 超频与 CPU 睿频控制</strong><br>
      <img src="Assets/Screenshots/deck_gpu.png" alt="GPU 与 CPU 睿频分页" width="400">
    </td>
    <td width="50%" align="center" valign="top">
      <strong>Fn 功能键、文本布局转换与全局快捷键</strong><br>
      <img src="Assets/Screenshots/deck_hotkeys.png" alt="快捷键与文本布局分页" width="400">
    </td>
  </tr>
  <tr>
    <td colspan="2" align="center" valign="top">
      <strong>HONOR 官方驱动、BIOS 与应用更新管理</strong><br>
      <img src="Assets/Screenshots/drivers_bios.png" alt="HONOR 驱动与 BIOS 更新窗口" width="760">
    </td>
  </tr>
</table>
</details>

## 核心功能

### 控制台与 5 组会话配置
- **控制台（左键点击托盘图标或快捷键）：** 6 个按需加载选项卡（**面板 / 性能 / 电源 / 屏幕 / 快捷键 / 工具**），支持在工具页切换底部 / 左侧 / 顶部导航及 `Ctrl+1…6` 快速跳转，首页配备柔和配色独立显卡模拟 **ON/OFF** 拨动开关、完整充电区间（`40–70% / 70–90% / 95–100% / 关闭 100%`）与“单次 100%”，顶部快捷开机自启按钮 (`🚀`) 与「🛡」提权菜单一应俱全。
- **5 组会话配置与自动场景 2.0：** 一键切换性能与功耗组合（重启后自动恢复默认），支持零轮询**事件及定时触发场景**（插拔电源、低电量 ≤ 25%、外接显示器、锁屏、按小时时间段叠加组合“与”条件）、“静音”配置下自动暂停空闲 GPU 触发源，以及按方案启动/关闭指定程序。
- **游戏与应用自动配置（`.exe`）：** 启动指定程序时自动切换 CPU 睿频、**NVIDIA 独显超频（`Core / Mem` MHz）**、色彩模式或 HUNTER 模式（自动排除 Steam/Epic/Battle.net 等启动器，支持 `30–120 秒` Alt+Tab 切出保持与可选 `85–92 °C` 过热自动降频保护），退出后自动恢复（尊重 `D3cold` 休眠状态）。

### 电池、电源与风扇噪音诊断
- **硬件充电保护：** 居家（`40–70%`）、办公（`70–90%`）、差旅（`95–100%`）与关闭（`0–100%`），休眠/睡眠唤醒后自动校验并恢复。
- **单次充至 100%：** 出行或校准电池前临时解除上限，插电充至 `100%` 后保持 25 分钟以校准电池控制器，随后自动恢复原有保护阈值（拔掉电源时立即恢复）。
- **零唤醒实时遥测：** 通过 `IOCTL_BATTERY_QUERY_STATUS` 直读实时功耗、电池健康度、循环次数与预计充满时间；新版悬浮卡片采用统一对齐的矢量图标（模式与配置、CPU、不唤醒 `D3cold` 的 dGPU/iGPU、电池与风扇），同时可在“实验性功能”中切回传统 127 字符悬浮提示。
- **BIOS 性能与合盖控制：** 智能 / 高性能（`Fn+P`）/ **HUNTER 狂暴模式**、BIOS 开盖自动开机（`GPLO/SPLO`）、Windows 开盖唤醒（`LIDOPENWAKE`）、风扇除尘（`0x02 0x02 0x2D`）、Charge Turbo 极速充电（仅在机型 BIOS 支持时自动显示）及一键重启进入 UEFI。
- **4 档 CPU 睿频与核显管理：** 全开、**游戏限频（≤ 3.6 GHz）**、高效节能与关闭（`powrprof.dll`），同时提供 **Intel / AMD 核显功耗策略与 Windows 11 电源模式调节**。
- **通用 Windows 续航与睡眠保护：** 为 HONOR、HUAWEI 及所有 Windows 笔记本提供**现代待机睡眠转休眠 (`S0→S4`)**（关闭 / 30 分钟 / 1 小时 / 2 小时，防止放包里发热掉电）和 **Windows 节电模式阈值**（关闭 / 20% / 30% / 始终）。
- **HUAWEI MateBook 与 HOTA 驱动支持：** 自动区分 `HONOR` / `HUAWEI` / `Windows` 品牌，兼容 HUAWEI PC Manager 14 并支持在“快捷键”页一键切换完全控制，接入华为区域官方 HOTA 驱动与 BIOS 更新服务器。
- **显卡与显示器音频软重启：** 在“工具 → 音频与蓝牙”中一键触发 `Win+Ctrl+Shift+B`，无需重启系统即可恢复 HDMI/USB-C 显示器音频或画面异常。
- **功耗与噪音控制 2.0、系统清理与硬件体检：** 顶部精简呈现核心结论与一键修复（详细参数与进程收纳至**查看详情**），并新增**系统遥测清理向导**（严格白名单管理 Intel/AMD/Windows 遥测与异常计划任务，支持一键还原）与**硬件快速体检**（电池健康度、硬盘 SMART、PnP 错误、DDRS 内存温度与风扇 PWM，严守 `D3cold` 不唤醒）。
- **极致低开销与瞬时响应：** 默认将界面线程及 WMI/Fn 按键线程移出 `EcoQoS` 节流（`Normal` 优先级）确保点击与热键零延迟，关闭窗口后自动整理内存工作集，并支持在“实验性功能”中为极限续航强制开启 `EcoQoS`。

### 显卡与屏幕控制
- **独立显卡 D3cold 零唤醒控制：** 基于 `SetupAPI` / `CfgMgr32` 的被动式电源状态识别、BIOS WMI 独显硬开关、可自定义的**电池自动省电**（独立配置独显、刷新率 / Windows DRR、CPU 睿频、核显省电、环境光自适应亮度 ALS 与相对降低亮度 `-10%…-40%`，并智能记住与恢复插电前状态），以及**外接显示器安全锁**（`HasMonitorOnNvidia()`）。
- **NVIDIA NVAPI 超频/降频、核显显存池与帧率上限：** 核心与显存频率滑块搭配一键预设（默认 / 游戏 / 最大），支持在“实验性功能”中解锁安全负频率降频偏移（最低 `-300 / -500 MHz`，受 NVAPI `freqDelta.min` 约束）、驱动级全局 FPS 上限（`NVDRS`，附帧生成冲突提醒）、基于 `D3DKMT` 被动展示核显显存池（零唤醒独显）及已安装的 **Intel Graphics Software / AMD Adrenalin** 快捷入口。
- **NVIDIA 显示模式向导（Optimus / Advanced Optimus / MUX）：** 一键打开 NVIDIA 控制面板（*管理显示模式*）、Windows 图形设置，以及内置各模式优缺点对比指南。
- **屏幕刷新率、自动亮度 (ALS)、DRR、暗部提亮与色彩配置：** 调节刷新率（`60–165 Hz`）、自动适配的 **Windows 动态刷新率 (DRR)** 与 **环境光自适应亮度 (ALS)** 开关、Native / sRGB / DCI-P3 / 自定义 `.icc`/`.icm`（控制台直接按钮展示并高亮）/ Intel 3D LUT / 基于 EDID 的基础色彩配置生成、**射击游戏暗部提亮**（关 / 柔和 / 强力，适配 Intel/AMD 内置屏幕）、多屏模式下的**仅外接显示器**，以及无闪烁**黑屏遮罩**（0% 亮度叠加按屏幕独立绘制的全黑层，消除白闪与多屏抖动且不休眠，按任意键或点击鼠标自动恢复）。

### 键盘、文本工具、触控板与维护
- **智能键盘背光与 `Fn-Lock`：** 亮度调节（`关闭 / 弱光 / 强光` — 选择“弱光/强光”将设定自动 ALS 目标亮度，点击“关闭”即取消勾选自动 ALS）、环境光传感器（ALS：`≤ 5 / ≤ 10 / ≤ 20 / ≤ 40 lx` 阈值，无传感器机型自动隐藏）自动背光、鼠标/触控板唤醒、定时计划、`Win+L` 与低电量自动熄灯，以及 BIOS `Fn-Lock`。
- **Goodix 压感触控板与全局快捷键：** 震动强度、压感灵敏度、边缘滑动调亮度/音量、内置 `F7` 麦克风静音指示灯与 `F8` 摄像头隐私开关（默认采用柔和驱动/隐私模式以防止通话或软件崩溃，并提供可选的 `SetupAPI` 硬件级 PnP 禁用开关；与运行中的 `HONOR OSD` 无缝同步避免双重触发，未运行 OSD 时自动接管并以半透明防穿透角落提示替代）、带 `Win+P` 投屏防误触的原生 `Fn+F9` Wi-Fi 开关，支持为 **`Fn+F10–F12`**（`Fn+F10` 打开控制台、`Fn+F11` 画圈搜索、`Fn+F12` 截屏到剪贴板）与 **Win32 全局快捷键**（`RegisterHotKey`）绑定 **全部 93 项操作**（含**实时迷你监控**，所有操作列表均支持字母排序与实时搜索，含“窗口置顶 Always on Top”、程序与功能、设备管理器、清空回收站等）。
- **文本布局与大小写转换 (`RU ↔ EN` / `CapsLock`)：** 仅通过热键对选中文字进行键盘布局错位修复（`ghbdtn` ↔ `привет`、`руддщ` ↔ `hello`），支持转换后自动切换窗口输入法布局、未选中文本时智能修复光标前最后一个词，以及误按 `CapsLock` 修复与大小写循环切换（默认未绑定快捷键，零后台键盘监听，保护剪贴板且不污染 `Win+V` 历史）。
- **实用工具与外观：** **实时迷你监控**（逐像素背景透明、不注入游戏的安全 ETW FPS 与帧曲线、SSD 温度与占用、Ping 延迟、CPU/GPU 调优汇总、降频/过热红点闪烁告警与无边框游戏叠加层）、**定时休眠**（倒计时期间阻止休眠、支持自定义时/分）、**远程工作模式**（插电合盖不休眠）、**Windows 剪贴板历史查看器 (`Win+V`)**、**画圈搜索**（本地 Windows OCR + 翻译 + 搜索 + 支持直接打开截图目录或更改保存路径）、**荣耀空间音频**、完整适配 Windows 11 的**浅色 / 深色 / 跟随系统主题**以及通俗易懂的**更新日志**窗口。
- **HONOR 官方驱动、多用户与便携模式诊断：** 按主板型号严格匹配（过滤门店演示版 BIOS，零唤醒读取已关闭 NVIDIA 版本并支持 `Intel ISH` / `GNA` 与 AMD 机型）、支持系统 HTTP 代理与直连回退，默认隔离存储于各用户的 `%LOCALAPPDATA%\MagicTray` 并支持 `--portable` / `MagicTray.portable` 便携模式（存储于 `Data` 目录），自动匹配轻量/独立更新与一键切换，支持 `SHA-256` 原生更新与全部更新，统一的**备份与还原**中心，**托盘菜单自定义 2.0**、**控制台布局自定义**（上限 8 个分类快捷按钮并支持电池自动省电联动槽位），分为 **8 个更通用主题分组**的**实验性功能**（电源与电池保护/EcoQoS、扩展坞与合盖不休眠 Clamshell、显卡超频/降频、散热与 HWiNFO64、屏幕 DDC/CI 与背光、输入手势、相机/麦克风 APO 及界面系统微调）搭配安全模式与模块化源码目录（`Core/`、`Interop/`、`Hardware/`、`Services/`、`UI/`、`Assets/`、`docs/`）。

## 运行要求
- Windows 10 或 Windows 11 (x64)
- 支持标准 Windows `wmiacpi.sys` / BIOS `OemWMIMethod` 接口的 HONOR 笔记本。**无需安装 HONOR 电脑管家，也无需强制安装 HONOR OSD** — 未安装 OSD 时，MagicTray 自动处理 `F7`/`F8` 与 `Fn+F10–F12` 并以不抢焦点、不拦截点击的半透明角落提示替代（若已运行 HONOR OSD，MagicTray 会自动让出 `F7`/`F8` 防止冲突）。通用电源、屏幕、文本、OCR 与剪贴板功能也适用于普通 Windows 笔记本。
- **无需**安装或保持荣耀电脑管家在后台运行；若电脑上安装了电脑管家，内置**兼容模式**（自动 / 始终让出 / 完全控制）会在窗口关闭时仍识别其后台 OSD 进程，避免快捷键双重触发。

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
- **关于 Windows SmartScreen（“未知发布者”）提示：** MagicTray 是独立开源项目且暂未附加商业数字签名（**您的 GitHub ★ Star 有助于项目通过 SignPath Foundation 申请免费开源代码签名证书，从而消除 SmartScreen 警告窗口！**），首次运行从网络下载的 `.exe` 时 Windows 可能会弹出蓝色 SmartScreen 提示。可点击 **更多信息 → 仍要运行**。所有官方发布文件均由 [GitHub Actions](.github/workflows/build.yml) 从公开源码自动构建，并附带 `SHA256SUMS.txt` 校验和（`Get-FileHash .\MagicTray.exe -Algorithm SHA256`）。
- 文件校验与漏洞反馈详情请参阅 [docs/CODE_SIGNING_POLICY.md](docs/CODE_SIGNING_POLICY.md) 与 [SECURITY.md](SECURITY.md)。

## 致谢与项目渊源
MagicTray 最初受 [Wintego/Honor-PC-Helper](https://github.com/Wintego/Honor-PC-Helper) 启发并在此基础上进行了深度重构（注：原上游仓库未附带正式 `LICENSE` 文件）；随后围绕独立架构重写了控制台界面、风扇噪音分析器、NVIDIA/AMD/Intel 控制及多项工具，作为独立开源项目持续演进。

## 许可证
基于 [GNU General Public License v3.0 (GPL-3.0)](LICENSE) 许可证发布。MagicTray 为独立开源项目，与 HONOR 官方无隶属关系。
