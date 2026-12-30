<p align="center"><img src="Assets/banner.jpg" alt="MagicTray" width="760"></p>

# MagicTray — Windows 笔记本验机向导、CPU/GPU 基准测试与轻量控制中心

[English](README.md) | [Русский](README.ru.md)

[![最新版本](https://img.shields.io/github/v/release/Beskrov/MagicTray?label=%E4%B8%8B%E8%BD%BD)](https://github.com/Beskrov/MagicTray/releases/latest)
[![在线笔记本榜单](https://img.shields.io/badge/%E5%9C%A8%E7%BA%BF-%E7%AC%94%E8%AE%B0%E6%9C%AC%E6%A6%9C%E5%8D%95-0ea5e9)](https://beskrov.github.io/MagicTray/)
[![平台](https://img.shields.io/badge/%E5%B9%B3%E5%8F%B0-Windows%2010%20%7C%2011%20x64-blue)](#运行要求与快速开始)
[![许可证: GPL-3.0](https://img.shields.io/badge/%E8%AE%B8%E5%8F%AF%E8%AF%81-GPL--3.0-blue)](LICENSE)

**MagicTray** 是一款轻巧的绿色单文件工具（轻量版约 5 MB，内存约 30 MB，待机 `0%` CPU，零广告、零追踪、无内核驱动）：
- **适用于所有 Windows 10/11 笔记本：** 一站式 **6 步买卖验机向导**（支持 U 盘完全隔离便携版）、工程级 **CPU / GPU / 散热基准测试**（含 `分/瓦` 能效评估）与开源 **[在线笔记本榜单](https://beskrov.github.io/MagicTray/)**，外加电池护照、屏幕色温/自动色调、一键会议模式、无线外设电量与画圈搜索。
- **针对 HONOR MagicBook（及 HUAWEI）深度增强：** 无需臃肿的官方电脑管家，直接切换 BIOS 性能模式（静音 / 平衡 / 性能 / `HUNTER`）、独显安全热开关（绝不误唤醒休眠独显）、充电阈值、键盘背光、`Fn` 快捷键及官方驱动/BIOS 检测。

---

## `v1.7.0` 三大核心亮点

| 核心工具 | 解决什么问题 |
| :--- | :--- |
| **🧪 笔记本买卖验机向导** | 3–5 分钟全面体检任意 Windows 笔记本：电池健康/循环与电量计失准检测、SSD `SMART` 与读取测速、内存通道与快速测试、潜在风险（近 30 天崩溃、BitLocker、安全启动、企业 MDM/Autopilot 锁）、11 模式屏幕检测（坏点/漏光及最高 360 Hz 垂直同步动态测试）、键盘连击与触控板、扬声器/麦克风与实时 USB 接口检测。可导出脱敏 **HTML/PNG 验机单**，并一键制作**启动即进入验机的 U 盘便携版**。 |
| **🚀 CPU / GPU / 散热基准测试** | 采用**预热不计入成绩**的工程测法（测出真实持续释放，而非几秒睿频峰值），含降温阶段、频率稳定性、**性能 + 散热 `0–100` 双评分**、**能效（`分/瓦`）**及**交叉散热诊断**（区分 CPU 硅脂老化与散热模组积灰）。内置测试历史、百分比对比与 3 槽基准，支持 **NVIDIA、AMD 与 Intel** 安全用户态遥测。 |
| **🌐 [在线笔记本榜单](https://beskrov.github.io/MagicTray/)** | 开源脱敏实测数据库：按机型 + CPU + GPU + BIOS 模式隔离的**中位数榜单**、公平的“仅默认频率”筛选，支持按分数、频率、温度、功耗与能效（`分/瓦`）多维排序，购机前直观对比真实性能与散热。 |

<table>
  <tr>
    <td width="50%" align="center" valign="top">
      <strong>CPU / GPU 基准测试、实时曲线与基准对比</strong><br>
      <sub>预热、测量、降温、频率稳定性、功耗与能效分/瓦。</sub><br><br>
      <img src="Assets/Screenshots/ru/wizard_benchmark.png" alt="MagicTray CPU/GPU 基准测试" width="460">
    </td>
    <td width="50%" align="center" valign="top">
      <strong>在线笔记本榜单（中位数、°C、W、分/瓦）</strong><br>
      <sub>购机前对比不同机型的真实释放与散热表现。</sub><br><br>
      <img src="Assets/Screenshots/leaderboard.png" alt="MagicTray 在线笔记本榜单" width="460">
    </td>
  </tr>
  <tr>
    <td colspan="2" align="center" valign="top">
      <strong>可导出验机护照（第 1 页 — 方便截图用于二手出售与验机留档）</strong><br>
      <sub>脱敏 HTML/PNG 验机单（不含序列号）：适合直接截图附在二手出售页面，或在购机验机后留档。</sub><br><br>
      <img src="Assets/Screenshots/ru/report_passport_p1.png" alt="MagicTray 可导出验机护照第 1 页" width="760">
    </td>
  </tr>
</table>

---

## 控制台与紧凑托盘

<table>
  <tr>
    <td width="58%" align="center" valign="top">
      <strong>左键：6 分页控制台（Control Deck）</strong><br>
      <sub>极速响应（约 25 ms）：方案切换、BIOS 模式、NVIDIA 独显、充电阈值、屏幕与工具。</sub><br><br>
      <img src="Assets/Screenshots/deck_main.png" alt="MagicTray 控制台" width="440">
    </td>
    <td width="42%" align="center" valign="top">
      <strong>右键：高度可定制的托盘菜单</strong><br>
      <sub>自定义顶部快捷图标、智能状态条与 3 区菜单自定义器。</sub><br><br>
      <img src="Assets/Screenshots/tray_menu.png" alt="MagicTray 托盘菜单" width="260">
    </td>
  </tr>
</table>

<details>
<summary>更多截图：验机核心卡片、托盘菜单自定义器、GPU 超频与快捷键、HONOR 驱动与 BIOS</summary>
<br>
<p align="center"><img src="Assets/Screenshots/ru/wizard_core.png" alt="MagicTray 验机向导核心硬件" width="760"></p>
<p align="center"><img src="Assets/Screenshots/tray_constructor.png" alt="MagicTray 托盘菜单自定义器" width="760"></p>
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

## 完整功能概览

| 类别 | 功能亮点 |
| :--- | :--- |
| **验机与基准测试** | 6 步 **笔记本买卖验机向导**、**CPU / GPU / 散热基准测试**（统一四阶段完整组合测试与双烤持续散热功耗瓦数、支持对比的测试历史、3 槽基准、散热诊断、`分/瓦` 能效）、脱敏 **HTML/PNG 体检卡**、完全隔离 **U 盘便携版** 及 **[在线笔记本榜单](https://beskrov.github.io/MagicTray/)**。 |
| **电源与续航** | HONOR BIOS 模式（静音 / 平衡 / 性能 / `HUNTER`）、自定义风扇曲线与除尘、CPU 睿频限制、5 组系统方案与 **应用自动配置 (.exe)**、智能防冲突 **电池自动省电**、**电池详情卡与电池护照**（亮屏时间、高耗电进程、损耗曲线与 80% 预测）、`> 22 W` 高耗电提醒、**唤醒审计**与待机联网设置、`Win + L` 熄屏、按程序列表防休眠及 Windows 启动耗时分析。 |
| **显卡与传感器** | NVIDIA 独显安全切换（外接屏保护与重启保持，绝不唤醒休眠独显）、NVIDIA 超频/降频、核心频率上限（`900–2700 MHz`）与帧率限制、**迷你监控**（逐像素透明、`FPS / 1% Low`、SSD 温/率、游戏穿透）、被动 SSD 健康度，以及免管理员权限的 **Intel 与 AMD 核显**实时传感器。 |
| **屏幕与色彩** | 刷新率切换与动态刷新率、**屏幕色温与自动色调**（滑块与环境光传感器自适应，HDR 自动保护）、内置与自定义 `.icc`/`.icm` 配置及唤醒恢复、护眼/电子书、暗部提亮、外接显示器 `DDC/CI` 亮度与一键黑幕熄屏。 |
| **音频、外设与隐私** | 一键**会议模式**（耳机、安静方案、勿扰、麦克风指示器及退出还原）、静音全部麦克风、托盘悬浮卡**无线外设电量**（蓝牙、Logitech Bolt/Unifying/Lightspeed、USB HID Battery、Xbox 手柄，免权限无冲突不唤醒，`< 20%` 提醒）、**摄像头/麦克风访问记录**（支持实时提醒）、内置 **Wi-Fi** 切换（睡眠自动关闭且保护游戏）、`F7`/`F8`、**Copilot** 键重映射、`Fn + F10–F12` 与全局快捷键。 |
| **交互与外观** | **3 区托盘菜单自定义器**（主菜单 / 更多 / 隐藏 + 顶部图标与状态条）、**控制台自定义器**、**托盘鼠标滚轮**（亮度、音量或倒计时提醒）、**画圈搜索 2.0**（离线 OCR 与图片直接划词）、剪贴板历史、清洁模式、HONOR 驱动与 BIOS 管理、**8** 套视觉风格、**2** 款托盘图标、`Shift` 安全启动及一键关闭全部后台活动。 |

## 运行要求与快速开始
1. **Windows 10 / 11 (x64)** —— 验机向导、基准测试、在线榜单、电池护照、屏幕、音频、外设、OCR 与监控适用于**任意 Windows 笔记本**；**HONOR** 笔记本额外享有 BIOS、风扇、充电阈值与 `Fn` 键底层控制（**无需官方电脑管家或 OSD**，检测到官方组件时自动礼让）。
2. 前往 [GitHub Releases](https://github.com/Beskrov/MagicTray/releases/latest) 下载 `MagicTray.exe`（独立单文件免安装）或 `MagicTray-lite-net10.exe`（约 5 MB，需 `.NET 10 Desktop Runtime`），建议核对 `SHA256SUMS.txt`。
3. 放入固定文件夹即可运行（支持隔离便携模式 `--portable` / `MagicTray.portable`）。首次切换底层开关时可创建单条计划任务，避免重复 UAC 弹窗。

```powershell
# 运行自动化测试与轻量单文件发布构建
dotnet test MagicTray.sln -c Release
dotnet publish MagicTray.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:DebugType=None -p:DebugSymbols=false -o publish
```

## 隐私、SmartScreen 与开源许可
- **零追踪零广告：** 仅在手动检查驱动、检测 GitHub 新版本（校验 `SHA-256`）或您主动提交脱敏榜单数据时联网。仅调用安全标准 Windows 接口（无内核驱动；CI 含 Defender 扫描与 SLSA 构建溯源）。
- **SmartScreen 提示：** 在获得开源代码签名证书前——**欢迎在 GitHub 点亮 ★ Star，免费支持项目发展并助力申请 SignPath Foundation 证书**——校验哈希后点击 **仍要运行** 即可。详见 [SECURITY.md](SECURITY.md) 与 [docs/CODE_SIGNING_POLICY.md](docs/CODE_SIGNING_POLICY.md)。
- 灵感源自 [Wintego/Honor-PC-Helper](https://github.com/Wintego/Honor-PC-Helper) *(独立重构架构、控制台界面、验机向导、基准测试与通用 Windows 工具集)*。
- 基于 [GPL-3.0](LICENSE) 开源协议发布。独立开源项目，与 HONOR 官方无隶属关系。

## 支持项目
- **★ 在 GitHub 为 MagicTray 点亮 Star** —— 免费且有助于项目持续发展
- **CloudTips：** [https://pay.cloudtips.ru/p/09ab6461](https://pay.cloudtips.ru/p/09ab6461)
- **Telegram Tribute：** [https://t.me/tribute/app?startapp=dViY](https://t.me/tribute/app?startapp=dViY)
- **Tribute Web（网页端）：** [https://web.tribute.tg/d/ViY](https://web.tribute.tg/d/ViY)

## 联系方式与链接
- **在线笔记本榜单：** [https://beskrov.github.io/MagicTray/](https://beskrov.github.io/MagicTray/)
- **Telegram：** [@beskrov](https://t.me/beskrov)
- **邮箱：** [frozencorehc24@gmail.com](mailto:frozencorehc24@gmail.com)
