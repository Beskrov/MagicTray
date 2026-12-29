## MagicTray v1.7.0 — Laptop Checkup, Benchmark & Online Leaderboard

MagicTray expands into a universal **Laptop Checkup Wizard**, engineering-grade **CPU / GPU / Cooling Benchmark**, and open **[Online Laptop Leaderboard](https://beskrov.github.io/MagicTray/)** for any Windows laptop — alongside Display Tone & Auto-Tone, Battery Passport, wireless peripheral batteries, Meeting Mode, 3-zone Tray Menu Constructor, and a much faster UI.

### Highlights (EN)
- **Laptop Checkup Wizard (Buy / Sell, Any Windows Laptop):**
  - Unified 6-step diagnostics with visual status cards (`OK` / `Attention` / `Risk`), summary badges on every tab, and clear hover tips: battery (with indirect gauge miscalibration check), SSD `SMART` & quick read-speed test, RAM channels/slots & memory test, Wi-Fi link quality (no network name), hidden risks (30-day crashes, BitLocker, Secure Boot, corporate MDM/Autopilot), 11-mode display test (dead pixels, uniformity & 60–360 Hz VSync motion tests), keyboard bounce/touchpad test, speakers/mic, and 5-point chassis inspection with a live USB port detector.
  - Exports sanitized **HTML** (with chart), **PNG passport card**, and text reports (zero serials or personal identifiers), and builds a **fully isolated portable USB copy** with an option to launch straight into the Checkup Wizard on startup.
- **CPU / GPU / Cooling Benchmark (`v1`) & Run History:**
  - Engineering heat-soak presets (**Standard** `60+120+20 s` and **Deep** `90+300+30 s`) whose warm-up phase is excluded from scores and baselines, **Sequential Combo Test** (`CPU → dGPU/iGPU → CPU+GPU`), dual scoring (**Performance + Cooling `0–100`**), **power efficiency (`pts/W`)**, optional GPU overclock test with auto-rollback, cooldown phase, and 3-slot cross-thermal baseline with automatic dust vs thermal paste hints.
  - Built-in **Run History** with filters, sorting, `%` comparison bars against any saved row, notes, `.csv`/`.html` export, and safe user-mode sensors for **NVIDIA, AMD, and Intel** without kernel drivers.
- **Online Laptop Leaderboard ([beskrov.github.io/MagicTray](https://beskrov.github.io/MagicTray/)):**
  - Open anonymized community table with **per-model medians** (separated by CPU, GPU, and BIOS mode), "Stock only" filter, multi-metric sorting (score, clocks, temperatures, watts, and `pts/W` efficiency), hardware passport spoilers, and direct 1-click submission from the benchmark or Run History.
- **Display Tone, Audio, Wireless Peripherals & Battery Passport:**
  - **Display Tone & Auto-Tone** (manual color temperature + ambient light sensor with HDR protection), **Tray Mouse Wheel** (brightness, volume, or stepped reminder timer with live countdown), 1-click **Meeting Mode** + Mute All Microphones, **camera/mic access history** (admin-free + optional alerts), **wireless peripheral batteries** in the tray card (Bluetooth + Logitech Bolt/Unifying/Lightspeed + USB HID Battery + Xbox gamepads, no wake, `<20%` alert), **Battery Card & Passport** (screen-on time, wear chart & 80% forecast), quiet `> 22 W` drain guard, **Wake Audit**, `Win + L` screen-off, app-based Keep-Awake auto-hold, and native **Wi-Fi** sleep toggle (game-safe).
- **UI Speed, Discovery & Stability:**
  - **3-zone Tray Menu Constructor** (`Main` / `More` / `Hidden`), 4-mode quick header with smart status ticker, and a clean **"What's New"** welcome window after updates.
  - Significantly faster Control Deck and Wizard tab switching, responsive single-row wizard tabs on maximize/resize, and cleaner dark-mode tables and dialogs.
  - Improved stability of graphics, sensors, and hotkeys after sleep, display changes, and rapid keyboard backlight switching, along with stronger portable isolation, backup recovery, and fewer unnecessary admin prompts.

### Основные изменения (RU)
- **Мастер проверки ноутбука перед покупкой и продажей (для любого Windows-ноутбука):**
  - Единая 6-шаговая диагностика с визуальными карточками (`Норма` / `Внимание` / `Риск`), статусами на всех вкладках и подсказками: батарея (с косвенным поиском раскалибровки), SSD (`SMART` и тест чтения), ОЗУ (каналы, слоты и тест памяти), качество Wi-Fi без имени сети, скрытые риски (сбои за 30 дней, BitLocker, Secure Boot, корпоративный MDM/Autopilot), 11-режимный тест экрана (битые пиксели, засветы и плавность 60–360 Гц с VSync), клавиатура с детектором дребезга, тачпад, динамики/микрофон и осмотр корпуса с живым детектором USB-портов.
  - Экспорт очищенного **HTML-отчёта** с графиком, **PNG-паспорта** для объявлений и текста (без серийников и личных данных), а также создание **полностью изолированной портативной флешки** с опцией сразу открывать Мастер проверки при запуске.
- **Бенчмарк CPU / GPU / Охлаждения (`v1`) и История прогонов:**
  - Инженерные пресеты с прогревом, исключённым из оценки и эталона (**«Стандарт»** `60+120+20 с` и **«Глубокий»** `90+300+30 с`), **«Комбо-тест по очереди»** (`CPU → dGPU/iGPU → CPU+GPU`), двойная оценка (**производительность + охлаждение `0–100`**), **энергоэффективность (`б/Вт`)**, опция теста с разгоном GPU и автооткатом, фаза остывания и 3-слотовый эталон с перекрёстной диагностикой пыли и термопасты.
  - Встроенная **История прогонов** с фильтрами, сортировкой, сравнением строк в `%`, заметками, экспортом `.csv`/`.html` и безопасным чтением датчиков **NVIDIA, AMD и Intel** без драйверов ядра.
- **Онлайн-таблица ноутбуков ([beskrov.github.io/MagicTray](https://beskrov.github.io/MagicTray/)):**
  - Открытая база обезличенных замеров с **медианами по моделям** (раздельно по CPU, GPU и режиму BIOS), фильтром «Только сток», сортировкой по баллам, частотам, температурам, ваттам и эффективности (`б/Вт`), раскрываемыми характеристиками железа и отправкой результата прямо из бенчмарка или Истории прогонов.
- **Тон экрана, звук, беспроводная периферия и «Паспорт батареи»:**
  - **Тон экрана и Автотон** (цветовая температура вручную или по датчику света с защитой HDR), **колесо мыши над треем** (яркость, громкость или таймер-напоминалка с отсчётом), **«Режим созвона»** в 1 клик + «Заглушить все микрофоны», **журнал камеры и микрофона** без прав администратора, **заряд беспроводной периферии** в карточке трея (Bluetooth + Logitech Bolt/Unifying/Lightspeed + USB HID Battery + геймпады Xbox, без пробуждения, `<20%`), **Карточка и «Паспорт батареи»** (время работы экрана, график износа и прогноз до 80%), тихий страж разряда `> 22 Вт`, **Аудит пробуждений**, гашение экрана при `Win + L`, автоудержание «Кофеина» по программам и нативное переключение **Wi-Fi** во сне с защитой игр.
- **Скорость интерфейса, удобство и надёжность:**
  - **3-зонный Конструктор меню трея** (`Главное` / `Ещё` / `Скрыто`), 4-режимная шапка с умной строкой событий и приветственное окно **«Что нового»** после обновления.
  - Значительно ускорено открытие Пульта и переключение вкладок, сделаны адаптивные однострочные вкладки Мастера при разворачивании/сжатии окна и приведены в порядок тёмные таблицы и диалоги.
  - Повышена стабильность видеокарты, датчиков и горячих клавиш после сна, смены мониторов и быстрого переключения подсветки клавиатуры; усилена изоляция портативного режима, надёжность резервных копий и сокращены лишние запросы прав администратора.

### 主要更新 (ZH)
- **笔记本买卖验机向导（适用于任意 Windows 笔记本）：**
  - 统一 6 步检测，配备彩色状态卡片（`正常` / `注意` / `风险`）、全分页状态徽章与悬停提示：电池（含电量计失准间接检测）、SSD `SMART` 与快速读取测速、内存通道与快速测试、Wi-Fi 信号与速率（隐藏网络名）、潜在风险（近 30 天崩溃、BitLocker、安全启动、企业 MDM/Autopilot）、11 模式屏幕检测（坏点/漏光及 60–360 Hz 垂直同步动态测试）、键盘连击与触控板、扬声器/麦克风，以及带实时 USB 接口检测的外观检查。
  - 支持导出脱敏 **HTML**（含曲线）、**PNG 验机卡**与文本报告（不含序列号与个人标识），并支持一键制作**完全隔离的 U 盘便携版**（可选启动即进入验机向导）。
- **CPU / GPU / 散热基准测试（`v1`）与测试历史：**
  - 含预热阶段（不计入成绩与基准）的工程预设（**标准** `60+120+20 秒`与**深度** `90+300+30 秒`）、**顺序组合测试**（`CPU → dGPU/iGPU → CPU+GPU`）、**性能 + 散热 `0–100` 双评分**、**能效（`分/瓦`）**、可选 GPU 超频测试与自动回滚、降温阶段及 3 槽交叉温度基准（自动区分清灰与硅脂问题）。
  - 内置**测试历史**（筛选、排序、百分比对比条、备注、`.csv`/`.html` 导出），并在无内核驱动的安全用户态下读取 **NVIDIA、AMD 与 Intel** 传感器。
- **在线笔记本榜单（[beskrov.github.io/MagicTray](https://beskrov.github.io/MagicTray/)）：**
  - 公开脱敏社区榜单，支持按机型 + CPU + GPU + BIOS 模式隔离的**中位数统计**、“仅默认频率”筛选、按分数/频率/温度/功耗/能效（`分/瓦`）多维排序、硬件详情折叠面板，以及从基准测试或历史记录一键提交。
- **屏幕色温、音频、无线外设与电池护照：**
  - **屏幕色温与自动色调**（手动色温与环境光自适应，HDR 自动保护）、**托盘滚轮**（亮度、音量或倒计时提醒）、一键**会议模式**与静音全部麦克风、免管理员权限的**摄像头/麦克风访问记录**、托盘悬浮卡**无线外设电量**（蓝牙 + Logitech Bolt/Unifying/Lightspeed + USB HID Battery + Xbox 手柄，不唤醒设备，`<20%` 提醒）、**电池详情卡与电池护照**（亮屏时间、损耗曲线与 80% 预测）、`> 22 W` 异常耗电提醒、**唤醒审计**、`Win + L` 熄屏、按程序自动防休眠及游戏保护的内置 **Wi-Fi** 休眠开关。
- **界面速度、易用性与稳定性：**
  - **3 区托盘菜单自定义器**（主菜单 / 更多 / 隐藏）、4 模式快捷顶栏与智能状态条，以及更新后的**“新版本亮点”**欢迎窗口。
  - 显著加快控制台打开与分页切换速度，优化向导缩放时的单行自适应分页栏及深色主题表格与对话框。
  - 提升睡眠唤醒、切换显示器及快速切换键盘背光时显卡、传感器与快捷键的稳定性，增强便携模式隔离与配置备份恢复，并减少多余的管理员授权弹窗。
