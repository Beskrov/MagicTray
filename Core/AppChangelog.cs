using System.Diagnostics;
using System.Text;

namespace MagicTray;

/// <summary>
/// Локализованная история версий и изменений MagicTray для окна «Справка и контакты».
/// </summary>
internal static class AppChangelog
{
    internal sealed record Entry(string Version, string Date, Func<string> HighlightsProvider);

    internal static readonly IReadOnlyList<Entry> Entries =
    [
        new(
            "1.6.7",
            "2026-12-15",
            () => L.T(
                "• Защита горячих клавиш и буфер обмена: добавлена единая проверка зарезервированных системных/редакторских комбинаций (Ctrl+V/C/X/Z/A/S, Alt+F4, Shift+буква и др.), внутренних пересечений в MagicTray (включая скриншот) и занятости другими программами — прямо в окнах выбора и во вкладке «Хоткеи» (красные метки «⚠ системное» / «⚠ конфликт» / «⚠ занято»). Во время захвата клавиш собственные хоткеи программы приостанавливаются, работают Esc (отмена) и Enter (сохранение); комбинации по умолчанию переведены с голого Alt+Shift на Ctrl+Alt+Shift+V/S; восстановлена активация истории буфера обмена после отключения фоновых служб.\r\n" +
                "• Стабильное окно переключения аудиовыходов: всплывающий список устройств больше не дёргается по ширине и высоте при быстром переборе.\r\n" +
                "• Справка, язык, донаты и вёрстка: добавлен компактный переключатель языка (🌐 Авто / RU / EN / 中文), добавлена веб-ссылка Tribute Web и переключение чёткого QR-кода по языку (CloudTips для RU, Tribute Web для EN/ZH), ссылка на образ Office 2021 перенесена в «Экспериментальное», а также доработана вёрстка окон при масштабе 100%.",
                "• Unified Hotkey Protection & Clipboard Recovery: added central checks for reserved Windows/editor shortcuts (Ctrl+V/C/X/Z/A/S, Alt+F4, Shift+key, etc.), internal MagicTray collisions (including Screenshot), and shortcuts used by other apps directly inside all pickers and the Hotkeys tab (red warning badges). App hotkeys pause cleanly during key capture (with Esc cancel / Enter save), bare Alt+Shift defaults changed to Ctrl+Alt+Shift+V/S, and Clipboard History activation recovers properly after disabling all background services.\r\n" +
                "• Steady Audio Output Overlay: fixed-width device list no longer jumps in width or height while rapidly cycling outputs.\r\n" +
                "• Help, Language Switcher & Donations: added a compact language switcher (🌐 Auto / RU / EN / 中文) in Help & Contacts, added browser-accessible Tribute Web link + language-aware crisp QR codes (CloudTips for RU, Tribute Web for EN/ZH), moved the Office 2021 download link to Experimental, and refined 100% DPI dialog layouts.",
                "• 全局快捷键防护与剪贴板恢复：在所有按键设置窗口和快捷键页加入统一冲突检测（拦截 Ctrl+V/C/X/Z/A/S、Alt+F4、Shift+字母等保留键，识别软件内部及截图键冲突并红字提示）；录入期间自动暂停自身热键并支持 Esc 取消 / Enter 保存；默认备用组合改为 Ctrl+Alt+Shift+V/S；修复关闭后台服务后剪贴板历史无法重新启用。\r\n" +
                "• 稳定的音频切换提示窗：快速连按切换输出设备时提示窗保持固定宽度，不再抖动或换行。\r\n" +
                "• 帮助与赞助优化：在“帮助与联系”新增迷你语言切换按钮（🌐 自动 / RU / EN / 中文），新增浏览器可用 Tribute Web 赞助链接与按语言切换的高清二维码（RU 为 CloudTips，EN/ZH 为 Tribute Web），将 Office 2021 链接移至实验性功能页，并优化 100% 缩放布局。")),
        new(
            "1.6.6",
            "2026-12-15",
            () => L.T(
                "• Переключение аудиовыходов и медиа-хоткеи: в пользовательские хоткеи и Fn+F10/F11/F12 добавлен мгновенный цикл аудиовыходов со списком и крупным выделением активного устройства, команды Воспроизведение/Пауза, Следующий и Предыдущий трек, а также экранные подсказки для тихих хоткеев.\r\n" +
                "• Профили, лимит частоты dGPU и сон видеокарты: расширен диапазон ограничения частоты ядра NVIDIA с автоподстройкой ступеней под активную видеокарту, улучшены стартовые заготовки «Подобрать под мой ноутбук» (без автотриггеров по умолчанию, производительный режим встроенной графики в игровом и максимальном профилях, подтверждение сброса и переход к автопрофилям игр), улучшена координация режимов при смене питания и сна.\r\n" +
                "• Обновлённый трей и Пульт: устранено наложение системной микро-подсказки Windows 11 поверх карточки датчиков, добавлены % загрузки CPU, мощность встроенной графики, единый порядок показателей (°C → % → Вт), 4 обновлённых динамических значка трея и выровненные карточки Пульта.\r\n" +
                "• Надёжность: безопасная перезапись настроек с резервными копиями, проброс переносных флагов и общие улучшения стабильности.",
                "• Audio Output Cycling & Media Hotkeys: added instant circular audio output switching with an emphasized active-device overlay, media playback commands (Play/Pause, Next, Previous), and on-screen notifications for previously silent shortcuts across Custom Hotkeys and Fn+F10/F11/F12.\r\n" +
                "• Profiles, dGPU Clock Cap & Stability: raised NVIDIA core clock limit ceiling with automatic preset adaptation for the active GPU, refined 'Auto-tune for this laptop' starter presets (no default triggers, performance integrated graphics in Gaming/Max modes, reset confirmation, and quick link to App Auto-Profiles), and improved coordination across sleep, power switching, and display filters.\r\n" +
                "• Tray Hover Card & Control Deck Polish: eliminated Windows 11's empty micro-tooltip overlapping the custom telemetry card, added CPU load %, integrated GPU power readout, unified metric order (°C → % → W), 4 curated dynamic tray icons, and uniform rounded Control Deck cards.\r\n" +
                "• Reliability: safer config saves with backups, startup flag preservation, and overall stability fixes.",
                "• 音频输出循环切换与媒体快捷键：在全局快捷键和 Fn+F10/F11/F12 中新增音频输出快速切换及大字高亮屏幕提示、媒体控制命令（播放/暂停、上/下一曲），并补全无提示快捷键的通知反馈。\r\n" +
                "• 系统方案、独显频率上限与稳定性：提升 NVIDIA 核心锁频上限并自动适配显卡挡位，优化推荐方案预设（默认关闭自动触发、性能/游戏方案启用核显高性能、重置确认与直达应用配置），改善电源切换与睡眠恢复协调。\r\n" +
                "• 托盘悬浮卡片与控制台优化：消除 Windows 11 悬停空白小框遮挡，新增 CPU 占用率、核显功耗显示与统一指标顺序（°C → % → W），提供 4 款精选动态托盘图标与统一圆角卡片。\r\n" +
                "• 可靠性提升：带备份的安全配置写入、启动参数透传及多项稳定性修复。")),
        new(
            "1.6.5",
            "2026-12-14",
            () => L.T(
                "• Автопрофили игр 2.0: для каждой программы или игры (.exe) можно выбрать базовый профиль настроек (1–5) и отдельно настроить режим питания, Turbo Boost, встроенную графику (включая AMD Radeon), герцовку экрана, цветовой профиль, «Тени (шутеры)», а для NVIDIA — разгон, потолок частоты ядра и лимит FPS.\r\n" +
                "• Работа без конфликтов: во время игры автотриггеры системных профилей не перебивают её параметры и срабатывают только после выхода из игры; неподдерживаемые на конкретном ноутбуке пункты автоматически скрываются.",
                "• App Auto-Profiles 2.0: each per-app profile can inherit a Base System Profile (slots 1–5) and override BIOS power mode, CPU Turbo Boost, integrated GPU mode (including AMD Radeon), screen refresh rate, color profile, Shadow Boost, plus NVIDIA dGPU OC / core clock cap / FPS limit.\r\n" +
                "• Conflict-free handoff: background System Profile triggers wait until the game exits before applying, while unsupported options per laptop are hidden automatically.",
                "• 应用自动配置 2.0：每个 .exe 配置可继承基础系统方案（1–5 槽位），并按需覆盖性能模式、CPU 睿频、核显（含 AMD Radeon）功耗、刷新率、色彩配置、暗部提亮及 NVIDIA 独显超频/锁频/帧率上限。\r\n" +
                "• 无冲突切换：游戏运行时系统方案自动触发会延后至退出游戏后生效，不支持的硬件选项会自动隐藏。")),
        new(
            "1.6.4",
            "2026-12-14",
            () => L.T(
                "• Срочное исправление Пульта: устранена проблема, из-за которой из незакреплённого Пульта не открывались разделы «Экспериментальное…», «Автопрофили игр…», «Справка и контакты…», «Драйверы и BIOS…» и «Мини-монитор…».",
                "• Control Deck hotfix: fixed an issue where Experimental, App Auto-Profiles, Help & Contacts, Drivers & BIOS, Mini-Monitor, and Clipboard failed to open from an unpinned Control Deck.",
                "• 控制台紧急修复：修复未固定控制台时无法打开“实验性功能”“应用自动配置”“帮助与联系”“驱动与 BIOS”及“迷你监控”等窗口的问题。")),
        new(
            "1.6.3",
            "2026-12-14",
            () => L.T(
                "• Стабильность Пульта и обновление профилей: устранены случайные вылеты при переходе в настройки из Пульта и убрано мигание кнопок при возврате из редактора профилей.\r\n" +
                "• Адаптивный игровой лимит CPU: потолок частоты режима «Игровой» автоматически подстраивается под процессор ноутбука (до 4.4 ГГц на быстрых моделях AMD/Intel), чтобы не зажимать производительность.\r\n" +
                "• Быстрое открытие трея и Пульта + окно драйверов: ускорено появление компактного меню трея и Пульта, исправлено наложение текста в верхней карточке окна драйверов при обновлении программы и уточнён размер лёгкой сборки (~3.5 МБ).",
                "• Control Deck Stability & Smooth Refresh: fixed crashes when launching dialogs from the Control Deck and eliminated flicker when returning from the Profile editor.\r\n" +
                "• Adaptive Gaming CPU Cap: Gaming Turbo Boost limit now adapts automatically to the laptop's processor (up to 4.4 GHz on fast AMD/Intel CPUs).\r\n" +
                "• Faster Tray & Driver Manager Fix: noticeably faster opening of the compact tray menu and Control Deck, fixed top BIOS row overlap during self-update downloads, and updated the Lite build size display (~3.5 MB).",
                "• 控制台稳定性与平滑刷新：修复从控制台打开窗口时的崩溃，并消除从方案编辑器返回时的界面闪烁。\r\n" +
                "• 自适应游戏 CPU 限频：游戏模式频率上限会根据处理器规格自动适配（高性能 AMD/Intel 最高可达 4.4 GHz）。\r\n" +
                "• 菜单提速与驱动窗口修复：大幅加快紧凑托盘菜单与控制台打开速度，修复自更新下载时顶部文字重叠并更新轻量版体积显示（约 3.5 MB）。")),
        new(
            "1.6.2",
            "2026-12-14",
            () => L.T(
                "• Защита конфигурации и безопасный запуск: добавлены резервные копии настроек, безопасный старт при удержании Shift (без автоприменения профилей и разгона) и диагностика кодов ошибок дискретной видеокарты без её пробуждения.\r\n" +
                "• Лимит частоты dGPU, датчики iGPU и 48 Гц: добавлен потолок частоты ядра NVIDIA (900–2700 МГц), отображение температуры, загрузки, памяти и потребления встроенной графики без прав администратора, а также исправлен выбор минимальной частоты экрана 48 Гц в профилях.\r\n" +
                "• Компактный трей по умолчанию и «Обведи и найди»: обновлённое меню трея в стиле Пульта включено по умолчанию (с переключением на классическое в разделе «Сервис → Оформление и трей...»), доработан точный захват на связках мониторов с разным масштабом и добавлена опция захвата всех экранов.\r\n" +
                "• Камера и стабильность трея: улучшено определение свежих версий драйвера камеры и устранён редкий сбой при раннем наведении на значок трея.",
                "• Config Safety, Safe Startup & GPU Diagnostics: added automatic config backups, Shift-held safe startup (skipping auto-profiles/dGPU/OC), and passive discrete GPU error-code detection without waking it.\r\n" +
                "• dGPU Clock Cap, Live iGPU Sensors & 48 Hz Fix: added NVIDIA max core clock cap (900–2700 MHz), live temperature/load/memory/wattage readout for Intel/AMD integrated graphics without admin rights, and fixed 48 Hz refresh switching in profiles.\r\n" +
                "• Compact Tray Menu & Multi-Monitor Circle Search: the slim Control-Deck-styled tray menu is now default (with Classic switchable in Tools → Appearance & Tray), plus fixed mixed-DPI multi-monitor capture for Circle to Search & Live Translate.\r\n" +
                "• Camera & Tray Hover Fixes: improved camera driver version detection and fixed an early hover crash on startup.",
                "• 配置保护、安全启动与显卡诊断：新增配置自动备份、按住 Shift 安全启动（跳过自动方案与超频）以及不唤醒独显的硬件故障码检测。\r\n" +
                "• 独显锁频、核显遥测与 48 Hz 修复：新增 NVIDIA 核心最高频率限制（900–2700 MHz），免提权显示核显温度/负载/显存/功耗，并修复 48 Hz 刷新率切换。\r\n" +
                "• 默认紧凑托盘菜单与多屏画圈搜索：默认启用控制台风格托盘菜单（可在“工具 → 外观与托盘”切回经典模式），并修复多屏不同缩放比例下的画圈搜索与翻译。\r\n" +
                "• 摄像头与托盘悬停修复：完善新版摄像头驱动版本识别并修复启动初期悬停崩溃。")),
        new(
            "1.6.1",
            "2026-12-14",
            () => L.T(
                "• Поддержка моделей в обновлениях драйверов: расширено автоматическое сопоставление новых модификаций ноутбуков HONOR в центре драйверов, добавлена проверка необязательного компонента OSD и уточнён выбор актуальной ветки драйвера камеры.\r\n" +
                "• Мягкое отключение камеры (F8): улучшена диагностика и в «Экспериментальное → Камера и звук» (а также в окно проверки камеры) добавлено безопасное подключение фильтра камеры с автоматическим откатом в один клик.",
                "• Expanded HONOR Model Matching: generalized laptop model detection in the driver catalog without per-model hardcoding, added optional HONOR OSD detection, and improved camera package branch selection.\r\n" +
                "• Soft Camera Mute (F8): improved detection and added safe camera filter chain binding with automatic backup and one-click restore in Experimental and the Camera Self-Test dialog.",
                "• 扩展 HONOR 机型匹配：通用扩展驱动目录机型适配，加入可选 HONOR OSD 检测并优化摄像头驱动版本分支识别。\r\n" +
                "• F8 摄像头柔和关闭：增强状态检测，并在“实验性功能”和检测窗口中加入带自动备份与一键还原的摄像头滤镜配置项。")),
        new(
            "1.6.0",
            "2026-12-14",
            () => L.T(
                "• Мини-монитор 2.0 в «Сервисе»: прозрачный фон при идеально чётком тексте и графике, счётчик FPS / 1% Low и график кадров, температура и загрузка SSD, Ping, строка состояния тюнинга, предупреждения о перегреве и режим прозрачного игрового оверлея.\r\n" +
                "• Контроль потребления и шума + Гигиена и Диагностика: мастер очистки фоновой телеметрии с откатом, а также быстрая проверка износа АКБ, дисков, датчиков и возможных ошибок устройств без пробуждения dGPU.\r\n" +
                "• Карточка трея, уведомления Fn+ и Пульт: обновлённая карточка телеметрии при наведении стала основной, исправлено отображение значков в экранных уведомлениях Fn+, сохранение отключения dGPU после перезагрузки и выбор папки скриншотов «Обведи и найди».\r\n" +
                "• Многопользовательский и portable-режим, Автосценарии 2.0 и 8 вкладок «Экспериментального»: изолированное хранение настроек и переносной запуск, расписание и составные условия сценариев, а также расширенные настройки питания и экрана.",
                "• Mini-Monitor 2.0 in Tools: crisp per-pixel alpha overlay, FPS / 1% Low counter and frametime graph, SSD temperature/usage, Ping, CPU/GPU tuning summary, overheat alerts, and click-through game overlay mode.\r\n" +
                "• Power & Noise Control + Hygiene & Health Check: background telemetry cleanup wizard with 1-click rollback plus passive battery wear, drive, sensor, and device health checks.\r\n" +
                "• Tray Hover Card, Fn+ Notifications & Control Deck: unified vector hover card as default, fixed icon visibility in Fn+ HUD popups, persistent manual dGPU disable across reboots, and screenshot folder actions for Circle to Search.\r\n" +
                "• Portable Mode, Auto-Scenarios 2.0 & 8 Experimental Tabs: isolated per-user and portable storage, scheduled triggers with combined conditions, and expanded display/power options.",
                "• 工具页实时迷你监控 2.0：支持高清文字与透明背景、FPS / 1% Low 与帧生成曲线、SSD 温占、Ping 延迟、调优汇总行、过热告警及无边框穿透游戏叠加层。\r\n" +
                "• 功耗噪音控制、遥测清理与硬件体检：提供带一键还原的白名单后台遥测清理向导，以及不唤醒独显的电池、硬盘、传感器体检。\r\n" +
                "• 托盘悬浮卡片、Fn+ 提示与控制台优化：统一矢量图标悬浮卡片升级为默认样式，修复 Fn+ 气泡图标显示，支持开机保持手动关闭独显，并优化画圈搜索截图目录菜单。\r\n" +
                "• 便携模式、自动场景 2.0 与 8 组实验功能：支持用户隔离配置与便携模式、定时与组合条件触发及更多显示与电源调节选项。")),
        new(
            "1.5.3",
            "2026-12-13",
            () => L.T(
                "• Новый облик Пульта и трея: для дискретной видеокарты добавлен аналоговый тумблер ON/OFF с зелёной и красной подсветкой, в правую часть шапки Пульта возвращён компактный переключатель автозапуска Windows, переработана системная подсказка при наведении на значок в трее (режим и сокращённый профиль в 1-й строке, отдельные строки CPU с °C/ГГц/% и dGPU или iGPU без пробуждения D3cold), а в «Экспериментальное» добавлена кастомная карточка телеметрии.\r\n" +
                "• Упрощение Анализатора шума и улучшение «Обведи и найди»: в Анализаторе шума вентиляторов оставлен краткий вердикт и быстрые исправления сверху, а подробная телеметрия, выводы и список процессов убраны под спойлер «Подробности»; в «Обведи и найди» добавлена опция сохранения скриншотов в папку «Снимки экрана» с динамической подписью кнопки.\r\n" +
                "• Тачпад, андерклок dGPU и структура проекта: усилено переподключение считывателей жестов тачпада после выхода из сна, добавлена обработка жеста громкости по правому краю (0x04), логирование угловых касаний (0x0A) и HID-дамп в отчёт диагностики; в «Экспериментальное» (теперь из 6 тематических групп) добавлен безопасный отрицательный сдвиг частот dGPU (андерклок в рамках NVAPI freqDelta.min), а исходный код разложен по каталогам Core/, Interop/, Hardware/, Services/ и UI/.",
                "• Control Deck & Tray refresh: replaced the discrete GPU toggle with a backlit ON/OFF analog switch (green ON / red OFF), added a compact Windows autostart toggle button in the Control Deck header, redesigned the compact 127-char tray tooltip (BIOS mode + short profile on line 1, dedicated CPU °C/GHz/% and dGPU/iGPU lines without waking D3cold), and added an experimental custom telemetry hover card.\r\n" +
                "• Simplified Fan Noise Analyzer & Circle-to-Search screenshot save: Fan Noise Diagnostics now highlights a concise verdict and quick fixes first while tucking detailed telemetry, findings, and process lists behind a collapsible Details spoiler; Circle-to-Search adds an optional checkbox to save crops to the default Screenshots folder.\r\n" +
                "• Touchpad edge gestures, dGPU underclock & clean architecture: improved sleep/resume recovery retries for touchpad edge readers, added right-edge volume support (0x04), corner tap logging (0x0A), and touchpad HID info in diagnostics export; Experimental Features now organizes cards into 6 thematic groups and introduces optional NVAPI negative dGPU clock offsets (underclocking); and codebase files are cleanly organized into Core/, Interop/, Hardware/, Services/, and UI/.",
                "• 控制台与托盘提示全面焕新：独立显卡开关升级为带红/绿背光灯效的模拟拨动开关，控制台右上角新增快捷开机自启开关，托盘悬停提示重构为首行展示模式与配置简称、独立展示 CPU（温度/频率/负载）与 dGPU/iGPU（严守 D3cold 不唤醒），并在实验性功能中提供可选悬浮遥测卡片。\r\n" +
                "• 风扇噪音分析器精简与“圈选搜索”保存截图：噪音分析器顶部聚焦简洁结论与一键修复，详细参数与进程列表收纳至“查看详情”折叠面板；“圈选搜索”新增同步保存至系统截图文件夹选项与动态按钮文案。\r\n" +
                "• 触控板边缘手势增强、显卡降频与项目架构整理：强化睡眠唤醒后的触控板 HID 重连机制，新增右侧边缘音量手势 (0x04)、角点触摸日志 (0x0A) 及诊断 HID 信息；实验性功能扩展为 6 个主题分组并加入安全的负频率偏移降频（受 NVAPI 最小阈值约束）；源码拆分为 Core/、Interop/、Hardware/、Services/ 与 UI/。")),
        new(
            "1.5.2",
            "2026-12-13",
            () => L.T(
                "• Сохранение отключения dGPU после перезагрузки: при ручном отключении дискретной видеокарты её состояние запоминается и безопасно переприменяется после запуска Windows (с проверками отсутствия внешнего монитора на NVIDIA, режима HUNTER и активных 3D-приложений), а Автоэкономия от батареи больше не включает её обратно.\r\n" +
                "• Надёжные цветовые профили (.icc / .icm): пользовательский профиль больше не затирается встроенными пресетами на старте, регистрируется в системе через InstallColorProfileW и автоматически переприменяется после сна, переключения мониторов и смены частоты экрана.\r\n" +
                "• Устранение лишних окон UAC и ошибок подсветки: стартовые привилегированные действия объединены в один пакетный вызов --startup-batch, ожидание ответа фоновой задачи переведено на события реестра (RegNotifyChangeKeyValue) с диагностикой владельца/SID, добавлена опциональная настройка автозапуска от администратора без UAC в окне «Справка и батарея», а восстановление подсветки после сна не повторяет цепочку таймаутов.\r\n" +
                "• Камера (F8), тачпад и драйверы HONOR: восстановлено автоматическое мягкое отключение камеры через системную приватность Windows (ConsentStore\\webcam) на моделях, где драйвер multipinmft.dll пропускает имя модели (в т.ч. AMD FRI-HXX), с синхронизацией HONOR OSD и без отключения PnP-устройства, а во вкладку «Хоткеи» и в «Экспериментальное» добавлена добровольная проверка реальных кадров камеры (Media Foundation, без сохранения видео); уведомления тачпада теперь различают «включён» и «выключен» (клавиша ноутбука), а все встроенные Fn-клавиши (тачпад, микрофон, камера, Wi-Fi, подсветка, режим питания, частота экрана Fn+R, Fn-Lock) показывают графические значки с цветовой индикацией; в драйверах добавлены поддержка hihonorcdn.com, перебор региональных каталогов и детальное логирование сетевых сбоев.\r\n" +
                "• Совместимость с ПО HONOR и Конструктор пульта: в диалоге совместимости добавлены карточки необязательных компонентов HONOR со штатным удалением и памятка «Что не нужно удалять» (драйверы, APO/FMAPOService/HonorEffect, цветопрофили); «Конструктор пульта» перенесён в «Экспериментальное» на доработку, а в «Справка и батарея» добавлена заметка о звёздах GitHub для цифровой подписи.",
                "• Persistent manual dGPU disable across reboots: manually disabling dGPU now remembers your choice and safely reapplies it after Windows startup (guarded against active NVIDIA monitors, HUNTER mode, and running 3D apps), while Auto Battery Saver no longer re-enables it.\r\n" +
                "• Reliable .icc / .icm color profiles: custom profiles persist cleanly without being overwritten by built-in presets at startup, register via InstallColorProfileW, and automatically reapply after sleep, display changes, and refresh-rate switches.\r\n" +
                "• Fewer UAC prompts & backlight resume timeout fix: startup elevation requests are combined into a single --startup-batch call, task IPC uses RegNotifyChangeKeyValue with owner/SID diagnostics, an optional non-UAC elevated autostart toggle is available in About & Battery, and backlight resume recovery stops immediately on BIOS rejection or IPC timeout.\r\n" +
                "• Camera (F8), touchpad & HONOR drivers: restored automatic soft camera mute via Windows Privacy (ConsentStore\\webcam) whenever multipinmft.dll skips the laptop model (e.g. AMD FRI-HXX) or isn't bound, with HONOR OSD sync and accurate detection of BIOS-name assist without pushing Hard PnP, plus an on-demand real-frame self-test in Hotkeys & Experimental (via Media Foundation, nothing saved); touchpad toasts now distinguish enabled vs disabled, and all built-in Fn hotkeys (touchpad, mic, camera, Wi-Fi, backlight, power mode, Fn+R refresh rate, Fn-Lock) show graphic icons with color-coded state; and added hihonorcdn.com support, regional catalog fallback, and detailed network error diagnostics for drivers.\r\n" +
                "• HONOR Software guide & Deck Constructor: Compatibility dialog now highlights optional HONOR packages for clean uninstall alongside a \"What to Keep\" guide (drivers, APO/FMAPOService/HonorEffect, ICC profiles); Deck Constructor moved to Experimental for refinement, and About & Battery notes how GitHub stars help obtain SmartScreen code signing.",
                "• 重启后保持手动禁用独显：手动关闭独立显卡后将记住选择并在开机后安全重新应用（自动避开外接 NVIDIA 显示器、HUNTER 模式与运行中的 3D 应用），且电池自动省电不再误重新开启独显。\r\n" +
                "• 稳定的 .icc / .icm 色彩配置文件：自定义配置文件不再被内置预设在启动时覆盖，支持通过 InstallColorProfileW 注册，并在睡眠唤醒、显示器切换及更改刷新率后自动重新应用。\r\n" +
                "• 消除多次 UAC 弹窗与唤醒背光超时：开机提权操作合并为单次 --startup-batch 调用，任务通信改用 RegNotifyChangeKeyValue 并支持任务所有者/SID 诊断，在“关于与电池”中新增可选免 UAC 管理员自启开关，且唤醒背光恢复在失败或超时时立即停止重试。\r\n" +
                "• 摄像头 (F8)、触控板与 HONOR 驱动：在 multipinmft.dll 跳过机型（如 AMD FRI-HXX）或未绑定时自动回退至 Windows 隐私柔和拦截 (ConsentStore\\webcam) 并同步 HONOR OSD，无需硬件禁用 (PnP)，并在“快捷键”与“实验性功能”新增手动触发的实拍画面柔和模式自检（仅本地计算亮度、不保存图像）；触控板快捷键弹窗现可区分“已开启/已关闭”，所有内置 Fn 快捷键（触控板、麦克风、摄像头、Wi-Fi、背光、性能模式、Fn+R 刷新率、Fn 锁定）均显示带颜色状态的图形图标；并为驱动检测补充 hihonorcdn.com 域名、多区域目录回退与详细网络错误原因。\r\n" +
                "• 官方组件保留指引与控制台布局：兼容窗口新增可安全卸载的 HONOR 附加组件及“请勿卸载”保留清单（硬件驱动、APO/FMAPOService/HonorEffect、校色文件）；“控制台布局自定义”移入实验性功能继续完善，并在“关于与电池”补充 GitHub Star 助力数字签名说明。")),
        new(
            "1.5.1",
            "2026-12-10",
            () => L.T(
                "• Исправление питания гибридных CPU (Intel Core Ultra / P+E+LP-E): исправлены GUID параметров Windows PERFEPP/1/2, PROCFREQMAX/1/2 и PROCTHROTTLEMAX/1/2 для всех классов ядер, а также добавлен гарантированный сброс временных ограничений процессора и политики охлаждения (PROCTHROTTLEMAX = 100%, PERFEPP = 50%, SYSCOOLPOL = Активный) при выходе из профиля и после перезагрузки.\r\n" +
                "• Анализатор шума вентиляторов: добавлена расшифровка служб внутри нагруженных процессов svchost.exe (Schedule, Winmgmt и др.), автоматическое обнаружение зацикленной системной задачи Windows 11 (GovernedFeatureUsageProcessing / taskhostw.exe) и предупреждение о скрытой нагрузке короткоживущих процессов.\r\n" +
                "• Пульт и уведомления: кнопка «Только внешний экран» теперь корректно подсвечивается в активном состоянии, добавлены всплывающие уведомления при автоматическом отключении/включении тачпада по внешней мыши, а также исправлена компоновка карточек заряда на узких и Multi-DPI экранах.",
                "• Hybrid CPU power GUIDs & baseline reset (Intel Core Ultra / P+E+LP-E): fixed Windows power setting GUIDs for PERFEPP/1/2, PROCFREQMAX/1/2, and PROCTHROTTLEMAX/1/2 across all hybrid core classes, and added automatic baseline restoration (PROCTHROTTLEMAX = 100%, PERFEPP = 50%, SYSCOOLPOL = Active) when leaving temporary profiles or after reboot.\r\n" +
                "• Fan Noise Analyzer: added Windows service resolution for busy svchost.exe processes (Schedule, Winmgmt, etc.), automatic detection of runaway Windows 11 Task Scheduler loops (GovernedFeatureUsageProcessing / taskhostw.exe), and warnings for unattributed short-lived process CPU load.\r\n" +
                "• Control Deck & notifications: fixed active highlight on the \"External display only\" button, added toast notifications when auto-disabling/re-enabling the touchpad on external mouse connect/disconnect, and fixed BatteryCards Multi-DPI layout clamping on narrow screens.",
                "• 混合架构 CPU 电源 GUID 与基线恢复（Intel Core Ultra / P+E+LP-E）：修复所有混合核心类别的 Windows 电源 GUID（PERFEPP/1/2、PROCFREQMAX/1/2、PROCTHROTTLEMAX/1/2），并在退出临时配置或重启后自动恢复默认 CPU 与主动散热策略（PROCTHROTTLEMAX = 100%、PERFEPP = 50%、SYSCOOLPOL = 主动）。\r\n" +
                "• 风扇噪音分析器：支持解析高占用 svchost.exe 内部承载的 Windows 服务（Schedule、Winmgmt 等），自动识别 Windows 11 计划任务异常循环（GovernedFeatureUsageProcessing / taskhostw.exe），并提示短生命周期进程导致的隐性 CPU 负载。\r\n" +
                "• 控制台与通知：修复“仅外接显示器”按钮的激活高亮状态，新增外接鼠标自动禁用/恢复触控板时的弹窗通知，并修复窄屏与多 DPI 下充电卡片的布局裁剪问题。")),
        new(
            "1.5.0",
            "2026-12-09",
            () => L.T(
                "• Новый раздел «Экспериментальное» и Безопасный режим: в отдельное окно со сгруппированными категориями вынесены рискованные и редкие функции (работает фильтр «Скрывать неподдерживаемые на этом ноутбуке», включённый по умолчанию) — режим «Системник / KVM-станция» (без S4 от сети, пробуждение по расписанию), временная подмена имени BIOS для мягкого отключения камеры (multipinmft.dll + синхронизация с HONOR OSD), разумные расширенные пределы разгона dGPU NVIDIA (с обязательным 3-секундным подтверждением рисков), расширенные триггеры Fn+ (OemWMIEvent, живой сканер кодов ноутбука, опциональный HID-перехват F3–F6 и цепочки из нескольких действий), продувка и кривая вентиляторов (0x02 0x19) с предохранителем, автоотключение тачпада от мыши, сенсорный экран, принудительное возвращение EcoQoS-экономии (быстрый отклик UI и потоков WMI/Fn теперь включены по умолчанию), старые коды подсветки, шаг яркости BIOS, починка Office OEM и VBS/HVCI. При сбое предлагается запуск в Безопасном режиме.\r\n" +
                "• Пульт, Автопрофили, ярлык от администратора и Конструктор: на главной вкладке «Пульт» кнопки заряда теперь показывают полные диапазоны (Дом 40–70%, Офис 70–90%, Дорога 95–100%, Выкл 100%) и получили кнопку «До 100% один раз»; в Автопрофилях игр (.exe) добавлено управление разгоном dGPU (Core/Mem МГц с безопасным откатом и учётом сна D3cold); на значок «🛡» в шапке Пульта возвращено создание ярлыка с правами администратора; в Конструкторе пульта можно настраивать карточки и закреплять любые из 92 действий (вкл. [⚠ Эксперим.], с поиском и фильтрами добавленных).\r\n" +
                "• Конструктор меню трея, хоткеи и экран: все 50 функций программы доступны в Конструкторе (новые разделы не захламляют трей без желания пользователя), неподдерживаемые пункты убраны в отдельный сворачиваемый блок внизу, кнопка «Под мой ноутбук» получила пояснение; во все списки выбора действий Fn+ и хоткеев добавлены сортировка и живой поиск, а «Чёрная шторка» и отключение экрана избавлены от белого мигания и дёрганий на нескольких мониторах.\r\n" +
                "• Камера (F8) и Совместимость (HONOR / HUAWEI + OSD): по умолчанию используется безопасное мягкое отключение (без вылета приложений в звонках и с автовосстановлением PnP, поддержкой HUAWEI ASvidDMFT и системного тумблера Windows); окно совместимости теперь отображается и при наличии только службы HONOR / HUAWEI OSD, игнорируя оставшиеся после удаления файлы-хвосты деинсталлятора, и показывает конфликтующие программы со штатными деинсталляторами.\r\n" +
                "• Умная подсветка и датчик света (ALS): исправлена работа ALS (прогрев COM STA, строгий порог при включении и закрытие крышки), добавлен порог «Очень темно (≤ 5 лк)» со сниженным верхним порогом выключения (12 лк), выбранный уровень «Слабая»/«Сильная» запоминается как яркость для Авто ALS, кнопка «Выкл» сразу снимает галочку Авто ALS, а открытый Пульт и Центр подсветки синхронизируются с горячими клавишами Fn + Пробел и кастомными хоткеями.\r\n" +
                "• Драйверы, автообновление и плавность интерфейса: исправлен вылет на HiDPI-экранах при открытии редактора 5 профилей, улучшено определение .NET 10 Desktop Runtime и автовосстановление лёгкой версии MagicTray-lite-net10.exe при обновлении (без случайной подмены на 48 МБ сборку), устранены рывки прокрутки списка драйверов, добавлен сворачиваемый раздел «Необязательные драйверы», объединён «Бэкап и восстановление», а потоки UI и WMI/Fn по умолчанию работают без замедления EcoQoS.",
                "• New Experimental Hub & Safe Mode recovery: organized experimental, risky, and niche controls into grouped categories (with a default-ON \"Hide unsupported on this laptop\" filter) — Desktop / KVM Station (keep S0 on AC, RTC wake schedule), temporary BIOS model name assist for soft camera mute under multipinmft.dll (with live HONOR OSD sync), extended laptop-safe NVIDIA dGPU overclock caps (with a mandatory 3-second risk confirmation), extended Fn+ triggers & multi-action chains (OemWMIEvent codes, live laptop key capture, and optional WH_KEYBOARD_LL HID hook for F3–F6), BIOS fan dust cleaning & fan curves with hard temperature floors, touchpad auto-disable on external mouse, HID touchscreen toggle, force-enable UI/WMI EcoQoS throttling toggles (fast UI/WMI responsiveness is now ON by default), legacy backlight WMI, BIOS display brightness step, Office OEM license repair, and VBS/HVCI Core Isolation. Crash-triggered Safe Mode recovery lets you restart cleanly with experimental toggles paused.\r\n" +
                "• Control Deck parity, Game Auto-Profile OC, Admin shortcut & Deck Constructor: main Deck battery controls now display full ranges (40–70%, 70–90%, 95–100%, Off 100%) and include the \"100% once\" calibration button; Game/App Auto-Profiles (.exe) can now apply dGPU Core/Memory overclock presets automatically on launch and restore saved baselines safely across D3cold sleep; the header shield button (🛡) restores quick Desktop/Start Menu Administrator shortcut creation; Deck Constructor lets you customize main cards and pin any of 92 app, Windows, or [⚠ Exp.] actions with live search and added-item filters.\r\n" +
                "• Tray Menu Constructor, searchable hotkeys & flicker-free screen blanking: all 50 MagicTray app features are available in the Constructor (newly added features stay Hidden until you pin them), unsupported entries collapse cleanly at the bottom, and \"Auto for laptop\" includes an explanatory tooltip; Fn+ and hotkey action selectors now include alphabetical sorting and live search, while Blackout Curtain / Display Off eliminates white flash and mixed-DPI flicker.\r\n" +
                "• F8 Camera & Compatibility (HONOR / HUAWEI + OSD): defaults to safe soft mute (plus PnP auto-recovery, HUAWEI ASvidDMFT auto-detection, and Windows Privacy fallback); Compatibility mode detects active HONOR / HUAWEI OSD services while ignoring leftover uninstaller files after removal and lists conflicting tools with official uninstallers.\r\n" +
                "• Smart Keyboard Backlight & ALS: fixed ALS sensor warmup (COM STA), idle pauses, strict threshold enforcement on enable, and lid-close race; added \"Very dark (≤ 5 lux)\" threshold (12 lx hysteresis off), Weak/Strong level persistence for Auto ALS, automatic Auto ALS uncheck on Off, and live UI sync with Fn + Space and custom hotkeys.\r\n" +
                "• Drivers, Self-Updates, Unified Backup & smoother UI: fixed a HiDPI crash when opening the 5-Profile editor, strengthened .NET 10 Desktop Runtime detection & Lite build self-healing during updates (MagicTray-lite-net10.exe never silently falls back to the ~48 MB build), fixed Drivers list scroll stutter, added collapsible Optional Drivers (excluded from counts and Update All), unified Backup & Restore hub, and opted UI and WMI/Fn threads out of EcoQoS by default.",
                "• 全新“实验性功能”中心与安全模式：在分组无边框标签页中收纳高风险与小众测试项（默认勾选“隐藏本机不支持项”）——桌面 / KVM 工作站（插电保持 S0、定时唤醒）、用于 multipinmft.dll 摄像头柔和关闭的临时 BIOS 机型名助手（与 HONOR OSD 同步）、扩展 NVIDIA 独立显卡超频上限（需经 3 秒倒计时风险确认）、扩展 Fn+ 触发器与多动作链（OemWMIEvent、本机按键捕获及可选 F3–F6 HID 钩子）、BIOS 风扇除尘与带高温底线的自定义风扇曲线、外接鼠标自动禁用触控板、HID 触摸屏开关、强制开启界面/WMI 线程 EcoQoS 节流开关（现默认优先保持流畅响应）、旧版背光 WMI、BIOS 亮度步进、Office OEM 修复与内核隔离 VBS/HVCI，并提供异常退出自动提示的安全模式。\r\n" +
                "• 控制台首页完善、应用超频配置、管理员快捷方式与布局自定义：控制台主页面充电按钮同步完整区间（40–70%、70–90%、95–100%、关闭 100%）并补充“单次 100%”；游戏/应用自动配置（.exe）新增独显 Core/Mem 超频支持（退出或从 D3cold 唤醒后安全还原）；顶部「🛡」图标恢复创建管理员桌面/开始菜单快捷方式；控制台布局支持开关主卡片并固定 92 项操作（含搜索与已添加筛选）。\r\n" +
                "• 托盘菜单自定义、快捷键搜索与无闪烁熄屏：全部 50 项程序功能均可在自定义器中自由配置（新增功能默认隐藏不占用托盘），不支持项折叠收纳至底部，并为“按机型自动推荐”增加说明提示；所有 Fn+ 与全局快捷键动作选择器新增按字母排序和实时搜索，同时消除“黑屏遮罩”与关闭显示器时的白闪和跨屏抖动。\r\n" +
                "• F8 摄像头与兼容模式（HONOR / HUAWEI + OSD）：默认采用防崩溃柔和关闭并支持 PnP 自动恢复、HUAWEI ASvidDMFT 自动识别与 Windows 隐私兜底；兼容模式可识别残留官方服务并自动忽略卸载后留下的带时间戳残余文件。\r\n" +
                "• 智能键盘背光与光感 ALS：修复 ALS 预热、休眠恢复、开启即刻严格校验与合盖熄灭竞态，新增“极暗 (≤ 5 lx)”阈值（12 lx 关闭）、记住“弱光/强光”亮度、点击“关闭”自动取消勾选自动 ALS，并与 Fn + 空格及自定义快捷键实时同步。\r\n" +
                "• 驱动、自更新与界面优化：修复高 DPI 屏幕打开 5 组配置编辑器时的窗体缩放越界异常、完善 .NET 10 桌面运行时检测及轻量版 MagicTray-lite-net10.exe 自动更新（不再意外替换成约 48 MB 完整版），消除驱动列表滚动卡顿，新增可折叠“可选驱动”分组，合并统一备份还原中心，并将界面与 WMI/Fn 线程默认移出 EcoQoS 节流。")),
        new(
            "1.4.8",
            "2026-12-08",
            () => L.T(
                "• Исправлено самопроизвольное выключение подсветки клавиатуры через 1 минуту при выбранном «Не выключать»: раньше окно «Подсветка клавиатуры...» (пункт «Гасить при простое») и подменю «Умная подсветка → Программный таймер простоя» сохраняли значение только в отдельный программный ключ и не передавали таймаут в контроллер ноутбука (EC / BIOS), из-за чего оставалось значение по умолчанию (60 с). Теперь все меню и настройки синхронизированы, прежний выбор «Не выключать» (0 с) подхватывается автоматически, при включённом пробуждении от мыши таймер контроллера отключается (0 с), а выбранный таймаут надёжно переприменяется при запуске, после сна, по расписанию и при нажатии Fn + Пробел.",
                "• Fixed keyboard backlight turning off after 1 minute even when set to \"Never\": the Keyboard Backlight Hub (Idle timeout) and the Smart Backlight -> Software idle timeout submenu previously saved only a software registry key without sending the timeout to BIOS EC, leaving the 60-second hardware default active on wake. All UI menus now stay synchronized with BIOS EC (0x1106), automatically migrate any previously saved \"Never\" (0s) setting, keep the EC timeout disabled when mouse-wake is active, and reinforce your timeout at startup, on display wake, on schedule, and after Fn + Space.",
                "• 修复已设为“不关闭”时键盘背光仍会在 1 分钟后自动熄灭的问题：此前“键盘背光中心”的“无操作关闭”与“智能背光 → 软件闲置超时”子菜单仅保存独立软件键值，未同步写入主板 EC/BIOS，导致唤醒后仍按默认 60 秒熄灭。现已将所有入口统一并立即写入 BIOS EC (0x1106)，自动迁移此前保存的“不关闭 (0 秒)”设置，开启鼠标唤醒时关闭 EC 超时，并在开机、唤醒、定时计划及按 Fn + 空格后持久生效。")),
        new(
            "1.4.7",
            "2026-12-08",
            () => L.T(
                "• Раскрытие и выделение текста в Истории буфера обмена (Win+V): клик по длинной записи или ссылке «Раскрыть ▾» теперь раскрывает полный текст прямо внутри карточки без закрытия окна; внутри доступно обычное выделение фрагмента (Ctrl+C, ПКМ и кнопка «Копировать выделенное»), а на коротких записях появилась кнопка ✂ для выделения части текста. Устранены дёргания и задержки открытия/раскрытия (перерисовка через WM_SETREDRAW, кэш уменьшенных миниатюр, компактная двухстрочная шапка для HiDPI), а также исправлена пустая лента на системах, где WinRT требует фокус окна перед чтением буфера (с автоповтором при AccessDenied и кнопкой «Обновить»).\r\n" +
                "• Реальное разрешение и масштаб экрана в диагностике: «Скопировать диагностику» и --self-check теперь фиксируют физическое разрешение и системный масштаб каждого монитора (например, 3072×1920 @ 200% вместо виртуализированных 100%) через поточное PerMonitorV2, EnumDisplaySettingsW и GetDpiForMonitor.\r\n" +
                "• Возвращена кнопка «Выкл (100%)» на главной вкладке Пульта: четвёртый режим лимита заряда батареи снова доступен прямо на вкладке «Пульт» рядом с «Дом 70%», «Офис 90%» и «Дорога 95%».\r\n" +
                "• Усилена адаптация интерфейса под HiDPI (100%–200%): уточнены размеры кнопок и отступы в окнах для масштабов 100%, 125%, 150%, 167%, 175% и 200% на всех трёх языках.",
                "• Expandable & selectable Windows Clipboard History (Win+V): clicking long text snippets or the \"Expand ▾\" link now expands the full text in place without closing the flyout, switching into a selectable read-only box (Ctrl+C, context menu, and \"Copy selected\"), while short snippets include a quick ✂ button for partial text selection. Eliminated open/expand flicker and lag (WM_SETREDRAW, cached downscaled image thumbnails, responsive 2-row HiDPI header) and fixed empty flyouts where WinRT requires foreground focus before reading history (with automatic AccessDenied retry and an inline Refresh button).\r\n" +
                "• True physical display resolution & per-monitor DPI in Diagnostics: \"Copy diagnostics\" and --self-check now report real physical resolution, refresh rate, and Windows scaling for each monitor (e.g. 3072x1920@200% instead of virtualized 100%) via thread-scoped PerMonitorV2, EnumDisplaySettingsW, and GetDpiForMonitor.\r\n" +
                "• Restored \"Off (100%)\" charge limit button on the main Control Deck tab: all four battery limit modes (Home 70%, Office 90%, Travel 95%, Off 100%) are once again available directly on the main Deck tab.\r\n" +
                "• Hardened multi-DPI layout guards (100%-200%): improved button sizing and dialog fit across 100%, 125%, 150%, 167%, 175%, and 200% scales in all three languages.",
                "• 可展开与局部选取的 Windows 剪贴板历史 (Win+V)：点击长文本卡片或“展开 ▾”链接现可在卡片内原地展开完整内容而不关闭浮窗，并支持自由框选片段（Ctrl+C、右键菜单与“复制选中”）；短文本卡片新增 ✂ 快捷选取按钮。通过 WM_SETREDRAW、缩略图缓存与双行 HiDPI 顶栏消除了打开/展开闪烁与卡顿，并修复因 WinRT 读取历史需前台焦点导致的空白列表问题（含 AccessDenied 自动重试与刷新按钮）。\r\n" +
                "• 诊断报告准确记录物理分辨率与单屏 DPI 缩放：“复制诊断信息”与 --self-check 现通过线程级 PerMonitorV2、EnumDisplaySettingsW 与 GetDpiForMonitor 采集每台显示器的真实物理分辨率、刷新率与 Windows 缩放比例（如 3072x1920@200%，不再误报虚拟化 100%）。\r\n" +
                "• 控制台首页恢复“关闭 (100%)”充电上限按钮：在控制台主页面重新补全与“电源”页一致的 4 档电池上限快捷切换（家用 70%、办公 90%、出行 95%、关闭 100%）。\r\n" +
                "• 多档 HiDPI 布局加固 (100%-200%)：优化 100%、125%、150%、167%、175% 与 200% 缩放比例下的三语弹窗排版与按钮尺寸。")),
        new(
            "1.4.6",
            "2026-12-08",
            () => L.T(
                "• Перехват единственного экземпляра при запуске от администратора: если MagicTray уже работает в трее с обычными правами (например, из автозагрузки Windows), запуск копии от имени администратора (через админский ярлык или ПКМ → «Запуск от имени администратора») теперь мягко закрывает обычную копию и передаёт управление копии с правами администратора (синий щит «🛡✓»), вместо того чтобы просто открывать старое окно без прав.\r\n" +
                "• Устойчивость к быстрым нажатиям F8 при аппаратном отключении камеры (PnP): убрана потеря повторного нажатия быстрее 400 мс при синхронизации с работающим HONOR OSD, добавлена контрольная перепроверка CameraStatus после PnP-операции (чтобы камера и индикатор OSD не расходились при двойных кликах) и защита от наложения параллельных ручных переключений без OSD.",
                "• Elevated launch takeover for single-instance mode: launching MagicTray as Administrator (via an admin shortcut or right-click -> \"Run as administrator\") while a standard copy is already running in the tray now cleanly closes the standard instance and hands over the single-instance lock to the elevated copy (blue shield badge) instead of activating the old standard window and exiting.\r\n" +
                "• Rapid F8 camera PnP toggle hardening: removed the <400 ms debounce drop during passive HONOR OSD camera sync, added a post-PnP CameraStatus re-check so ultra-fast double presses stay in sync with HONOR OSD, and added single-flight protection against overlapping manual PnP camera toggles when HONOR OSD is absent.",
                "• 管理员启动自动接管单实例：当普通权限的 MagicTray 已在托盘运行（例如开机自启）时，再通过管理员快捷方式或右键“以管理员身份运行”启动，新版会自动平滑关闭旧普通实例并由管理员实例接管（控制台顶部亮起蓝色盾牌），不再只是唤醒旧普通窗口后退出。\r\n" +
                "• 快速连按 F8 硬件级禁用摄像头 (PnP) 防抖加固：移除与运行中 HONOR OSD 被动同步时低于 400 毫秒的丢弃窗口，在 PnP 切换完成后增加 CameraStatus 二次校验以防极速双击状态错位，并为无 OSD 时的手动 PnP 切换加入单飞并发保护。")),
        new(
            "1.4.5",
            "2026-12-08",
            () => L.T(
                "• Надёжное отключение камеры по F8 на Windows 11 (умный PnP-режим + галочка): на моделях с multipinmft.dll и Windows Studio Effects (hvcam://), где старый драйвер HONOR не гасит кадр, MagicTray теперь автоматически использует нативное аппаратное отключение PnP-устройства камеры (SetupAPI) — гарантированно перекрывает видео в Telegram, браузерах, «Камере» и Studio Effects (не трогая микрофон и ИК-камеру Windows Hello), синхронизируется с работающим HONOR OSD без дублей уведомлений и настраивается галочкой «Жёсткое отключение камеры по F8 (PnP)» во вкладке «Хоткеи» (на SonixDeviceMFT без Studio Effects по умолчанию остаётся мягкий чёрный кадр без стоп-кадра в звонках).\r\n" +
                "• Замена раскладки и регистра (TextLayout): добавлена проверка Windows UIPI (если активное окно запущено от Администратора, а MagicTray — без прав админа, вместо тишины появляется понятное уведомление с подсказкой нажать «🛡» в Пульте), реальные скан-коды клавиш (MapVirtualKeyW), ожидание отпускания самой клавиши хоткея (включая CapsLock и `), раздельное отпускание левых/правых модификаторов, увеличенные паузы для браузеров/Electron и отображение точного статуса хоткеев (ok/busy) в диагностике.\r\n" +
                "• Нативный Wi-Fi по Fn + F9 (с защитой от проекции Win + P): на ноутбуках HONOR с иконкой Wi-Fi на F9 без HONOR OSD клавиша снова переключает Wi-Fi с угловым уведомлением, а на моделях с проекцией Win + P срабатывает двойная защита (никаких ложных уведомлений и отключений Wi-Fi).\r\n" +
                "• Прозрачность режима совместимости с PC Manager: при активной совместимости строки Fn + F10–F12 в Пульте явно помечаются «(пауза — PC Manager)», а внутри окна настройки клавиши выводится наглядное предупреждение.",
                "• Reliable F8 Camera Kill on Windows 11 (Smart PnP mode + toggle): on laptops with multipinmft.dll or Windows Studio Effects (hvcam://) where legacy HONOR MFT drivers fail to blank MJPG frames, MagicTray now automatically uses native SetupAPI PnP disable/enable (strictly on RGB Camera devices — leaving mic and Windows Hello IR untouched), syncs cleanly with running HONOR OSD without duplicate notifications, and exposes a \"Hard camera disable on F8 (PnP)\" toggle in Hotkeys (keeping smooth soft black-frame mode by default on SonixDeviceMFT without Studio Effects).\r\n" +
                "• Text Layout & Case Switcher reliability: detects Windows UIPI when the active window is elevated while MagicTray runs standard (showing a clear toast guiding you to click \"🛡\" in Control Deck instead of failing silently), adds hardware scan codes (MapVirtualKeyW), waits for trigger key release (including CapsLock/`), releases left/right modifiers individually, tunes Chromium/Electron paste timings, and reports exact hotkey registration status (ok/busy) in Diagnostics.\r\n" +
                "• Native Fn + F9 Wi-Fi toggle with Win + P projection guard: restores native Wi-Fi toggling on HONOR laptops with a WMI Wi-Fi F9 key when HONOR OSD is absent, while detecting Windows Projection (Win + P / DisplaySwitch / ShellHost) so projection laptops never see false Wi-Fi toggles.\r\n" +
                "• Clearer PC Manager compatibility status: Fn + F10–F12 rows in Control Deck now show \"(paused — PC Manager)\" when yielding, and the key editor dialog displays an inline warning banner.",
                "• Windows 11 下可靠的 F8 摄像头关闭（智能 PnP 模式与开关）：在 multipinmft.dll 或启用 Windows Studio Effects (hvcam://) 导致旧驱动无法黑屏的机型上，MagicTray 自动启用原生 SetupAPI 硬件级禁用/启用摄像头（仅作用于普通 RGB 摄像头，不影响麦克风与 Windows Hello 红外镜头），与运行中的 HONOR OSD 无缝同步且不重复弹窗，并在“快捷键”页提供“按 F8 硬件级禁用摄像头 (PnP)”勾选开关（无 Studio Effects 的 SonixDeviceMFT 默认保留不中断通话的柔和黑屏模式）。\r\n" +
                "• 文本布局与大小写转换加固：检测 Windows UIPI（前台窗口为管理员权限时明确提示点击控制台「🛡」提权），补充硬件扫描码 (MapVirtualKeyW)、等待触发键释放、分别释放左右修饰键、优化浏览器/Electron 粘贴时序，并在诊断报告中显示快捷键注册状态 (ok/busy)。\r\n" +
                "• 带 Win + P 投屏防误触的原生 Fn + F9 Wi-Fi 开关：无 HONOR OSD 时为带 WMI Wi-Fi 键的机型恢复原生 Wi-Fi 切换，同时识别 Win + P / 投屏面板避免误关闭 Wi-Fi。\r\n" +
                "• 电脑管家兼容模式提示更直观：控制台 Fn + F10–F12 列表直接标注“已让出”，按键配置弹窗内新增醒目提醒。")),
        new(
            "1.4.4",
            "2026-12-08",
            () => L.T(
                "• Автовыбор типа сборки и переключение Автономная ↔ Лёгкая (.NET 10): автообновление теперь автоматически скачивает тот же тип файла, что запущен у вас (лёгкая ~2,3 МБ или автономная ~48 МБ); под названием MagicTray в окне «Драйверы и BIOS» появилась ссылка переключения между версиями в 1 клик с сохранением всех настроек, проверкой .NET 10 Desktop Runtime (и установкой через winget/Microsoft) и обратным переходом на автономную (например, для флешки).\r\n" +
                "• Исправлены клавиши F7 (микрофон) и F8 (камера) при работающем HONOR OSD + обновлённые компактные уведомления: MagicTray теперь определяет автономный драйвер HONOR OSD (osdservice / OSD_Daemon) и уступает ему F7/F8 без двойных срабатываний, а если OSD не установлен — полностью заменяет его компактными полупрозрачными сквозными уведомлениями в углу (не перехватывают фокус и клики в полноэкранных играх/видео, не перекрывают открытый Пульт и мгновенно обновляются на месте); убран тревожный красный баннер «Установите OSD».\r\n" +
                "• Понятные 5 профилей, умный откат BIOS и прозрачность CPU: переключение режима CPU Turbo Boost в редакторе профилей сразу подставляет рекомендуемые МГц / EPP / % и показывает живую строку «Итог CPU»; добавлены пояснения отличий «Игровой» vs «Максимум (Работа)» и предупреждение, если триггеры отмечены при выключенных автосценариях; при отсутствии или отказе HUNTER BIOS мягко переключается на «Производительный».\r\n" +
                "• Встроенная графика (iGPU) и диагностика разгона GPU: во вкладке GPU теперь показывается реальный пассивный пул видеопамяти встройки через D3DKMT (например, 128 МБ фикс. + до 17,9 ГБ динамически, без пробуждения NVIDIA) и кнопка быстрого открытия установленной панели Intel Graphics Software / AMD Adrenalin; в лог и отчёт диагностики добавлено фактическое состояние разгона NVIDIA (Oc=+90/+300MHz), устранён возможный рассинхрон кэша dGPU при разгоне из профиля, а --set-gpu-oc также регистрирует фоновую задачу без повторных UAC.",
                "• Auto-matching build flavor & 1-click Standalone ↔ Lite (.NET 10) switcher: self-updates now automatically match your running build type (Lite ~2.3 MB or Standalone ~48 MB); added a 1-click switch link under MagicTray in Drivers & BIOS that keeps all settings, checks for .NET 10 Desktop Runtime (with winget / Microsoft download guidance), and lets Lite users switch back to Standalone anytime (e.g. for portable USB use).\r\n" +
                "• Fixed F7 (mic) & F8 (camera) double-toggle with standalone HONOR OSD + redesigned corner HUD: MagicTray now detects standalone HONOR OSD (osdservice / OSD_Daemon) and yields F7/F8 cleanly; when OSD is absent, MagicTray replaces it with compact, translucent, click-through, fullscreen-safe corner notifications that update in place and avoid covering an open Control Deck; removed the alarming red missing-OSD banner.\r\n" +
                "• Clearer 5-Profile CPU tuning & BIOS HUNTER fallback: changing CPU Turbo Boost in the profile editor auto-fills recommended MHz / EPP / % values and displays a live Effective CPU summary; added tooltips distinguishing Gaming vs Maximum (Work) plus an inactive-triggers notice when global auto-switch is off; if HUNTER is unsupported or rejected by BIOS, profiles gracefully fall back to Performance.\r\n" +
                "• Integrated GPU memory pool, vendor app launcher & GPU OC telemetry: GPU tab now passively shows real iGPU VRAM via D3DKMT (e.g. 128 MB fixed + up to 17.9 GB shared, zero NVIDIA wake) and a quick launcher for installed Intel Graphics Software / Intel Arc Control / AMD Adrenalin; added live NVIDIA OC status (Oc=+90/+300MHz) to diagnostics & logs, invalidated dGPU state cache before profile OC, and registered the privileged task on manual --set-gpu-oc.",
                "• 自动匹配更新包类型与一键切换独立版 ↔ 轻量版 (.NET 10)：在线更新自动匹配当前运行版本（轻量版约 2.3 MB 或独立版约 48 MB）；在“驱动与 BIOS”的 MagicTray 卡片下新增一键切换链接，保留全部设置、自动检测并引导安装 .NET 10 Desktop Runtime，并支持随时切回独立版以便拷贝到 U 盘便携使用。\r\n" +
                "• 修复与独立 HONOR OSD 冲突导致的 F7/F8 双重触发并重构角落浮窗：自动识别后台运行的 HONOR OSD 服务并让出 F7/F8 避免抵消；未安装 OSD 时由 MagicTray 无缝接管，并以紧凑、半透明、穿透点击、不抢占全屏焦点的角落提示替代（自动避开已打开的控制台，连续点击原地刷新），移除刺眼的红色缺 OSD 横幅。\r\n" +
                "• 5 组配置 CPU 策略更清晰及 BIOS 智能回退：切换 CPU 睿频模式时自动填充推荐 MHz / EPP / 百分比并实时展示生效摘要，补充“游戏模式”与“高性能办公”差异说明及未开启总开关时的触发器提示；无 HUNTER 或 BIOS 拒绝时自动平滑回退至高性能模式。\r\n" +
                "• 核显显存池、官方显卡软件入口与 NVIDIA 超频诊断：GPU 页面通过 D3DKMT 被动读取真实核显显存池（如 128 MB 固定 + 最高 17.9 GB 动态共享，零唤醒独显）并在检测到已安装 Intel Graphics Software / AMD Adrenalin 时提供快捷入口；诊断报告与日志新增实时超频状态，并消除切独显后应用超频的缓存竞态。")),
        new(
            "1.4.3",
            "2026-12-08",
            () => L.T(
                "• Автоэкономия, права администратора и профили без сбоев: отключение зарядки во время 3D-игры больше не выкидывает модальное окно поверх игры (оставляет dGPU активной с тихим уведомлением и применяет снижение Гц); при запуске с правами администратора фоновые команды работают напрямую даже без задачи Планировщика; хоткеи 5 профилей применяют разгон и BIOS-режим как ручной клик; глобальный лимит FPS и отложенный сброс разгона корректно откатываются без пробуждения сна D3cold.\r\n" +
                "• Единый бэкап драйверов + ICC и внешний экран: экспорт из Пульта и окна «Драйверы и BIOS» объединён на одном движке с живым прогресс-баром, включением пользовательских .icc/.icm профилей и жёлтым предупреждением при отмене UAC (без ложных ошибок в логе); кнопка «Только внешний экран» определяет реальную топологию дисплеев и всегда возвращает встроенную матрицу даже после перезапуска программы или Win + P.\r\n" +
                "• Калибровочная выдержка «Зарядить до 100% один раз»: режим больше не сбрасывается до подключения кабеля, а после достижения 100% держит ноутбук от сети ещё 25 минут для калибровки контроллера батареи перед автоматическим возвратом лимита (либо сразу при отключении зарядки).\r\n" +
                "• Сеть, безопасность, интерфейс и стабильность: обновления и загрузка драйверов сначала пробуют системный прокси и при ошибке автоматически откатываются на прямое соединение; проверка SHA-256 при автообновлении стала обязательной (с повторной проверкой перед заменой .exe); экспорт .json не сохраняет личные пути и аппаратные кэши, а импорт предупреждает о сторонних .exe; закрыты утечки COM-объектов WMI, защищены значки меню трея и улучшена дедупликация 30-секундного монитора шума вентиляторов.",
                "• Reliable Auto Battery Saver, Admin direct execution & Profiles: unplugging during a 3D game no longer pops a modal dialog over the game (keeps dGPU on with a non-blocking toast while still lowering refresh rate); running as Administrator executes privileged hardware commands directly even without the scheduled task; 5-profile hotkeys now behave as manual user actions; global NVIDIA FPS cap and deferred OC reset cleanly restore without waking a D3cold-sleeping dGPU.\r\n" +
                "• Unified Driver + ICC Backup & External Display recovery: Control Deck backup and Drivers window export now share one engine with live toast progress, custom .icc/.icm profile inclusion, and clean yellow UAC-cancel handling (no false log errors); External Display Only inspects real Windows display topology so it always restores the built-in panel even after app restart or Win + P.\r\n" +
                "• 25-minute calibration hold for \"Charge to 100% once\": arming on battery before plugging in no longer cancels early, and once 100% is reached on AC it holds for 25 minutes to calibrate the battery controller before restoring the previous charge limit (or immediately when unplugged).\r\n" +
                "• Networking, Security, UI & Stability: app updates and driver downloads try the system HTTP proxy first with automatic direct fallback; SHA-256 verification is now mandatory for self-updates and re-checked before binary replacement; JSON settings export excludes personal paths and hardware caches while import warns on external .exe launch entries; fixed WMI COM leaks, tray menu HBITMAP lifetime, Fan Noise Monitor spike deduplication, and localization gaps.",
                "• 更可靠的自动省电、管理员直连与配置方案：运行 3D 游戏时拔掉电源不再弹出模态窗口遮挡游戏（保持独显运行并静默提示，同时降低刷新率）；以管理员运行时无需计划任务即可直接执行硬件命令；5 组配置快捷键现按手动操作处理；全局 FPS 上限与延迟重置超频在不唤醒 D3cold 独显的前提下干净恢复。\r\n" +
                "• 统一驱动与 ICC 备份及外接屏恢复：控制台与驱动窗口共用带实时进度浮窗、包含自定义 .icc/.icm 校色文件及温和 UAC 取消提示的导出引擎；“仅外接显示器”改用真实显示拓扑检测，重启软件或 Win + P 后也能可靠重新开启内置屏幕。\r\n" +
                "• “单次充满至 100%”新增 25 分钟校准保持：使用电池时提前开启不再被误取消，插电充至 100% 后继续保持 25 分钟以校准电池控制器，随后自动恢复原上限（拔电立即恢复）。\r\n" +
                "• 网络代理、安全与稳定性加固：软件更新与驱动下载优先尝试系统代理并在失败时自动直连回退；自更新强制校验 SHA-256 并在替换文件前二次核验；JSON 导出过滤个人路径与硬件缓存、导入检测外部程序启动项；修复 WMI COM 泄漏、托盘图标提前释放及风扇噪音监测重复刷屏问题。")),
        new(
            "1.4.2",
            "2026-12-07",
            () => L.T(
                "• Автовозврат герцовки и автоэкономии от сети: исправлена потеря перехода «Батарея → Сеть» после современного сна (Modern Standby S0) и перезагрузок — состояние отката теперь сохраняется в реестре, проверяется возврат Win32 API (ChangeDisplaySettingsEx) и выполняется автоповтор, если матрица ещё просыпалась.\r\n" +
                "• Живой прогресс бэкапа драйверов и кнопка бэкапа системы: экспорт драйверов в .zip теперь показывает прогресс-бар в уведомлении с числом пакетов и % упаковки и автозакрывается через 3,5 с с точным путём; в разделе «Сервис» вместо дубля «Буфера» добавлен быстрый переход к полному резервному копированию Windows.\r\n" +
                "• Удобство Пульта, меню трея и понятные подписи клавиш: клавиши в настройках теперь пишутся по-человечески (` (Ё) и CapsLock вместо Oemtilde/Capital); «Справка и контакты» больше не замораживает открытый Пульт (открывается независимым окном) и мягко выделена в «Сервисе»; «Быстрые команды ноутбука» перенесены в «Хоткеи»; пункт трея «Встроенная графика (iGPU)» теперь сразу переключается из подменю; HUNTER скрыт из «Доп. настроек» по умолчанию; убрана лишняя строка подсветки из всплывашки трея.\r\n" +
                "• Калибровка батареи и расширенная диагностика: в «Справку и контакты» добавлена подсказка по калибровке износа при лимитах 70%/90%, а отчёт «Скопировать диагностику» расширен безопасными данными (AutoPower, DRR/WinALS/яркость, расписание клавиатуры, сценарии, RecentEvents без серийников и личных путей) и получил галочку сбора живых датчиков BIOS/WMI и задач с правами администратора.",
                "• Reliable AC Refresh Rate & Auto Battery Saver restore: fixed Modern Standby (S0) wake swallowing the battery-to-AC transition, persisted restore state across restarts, added ChangeDisplaySettingsEx verification with full-mode fallback + automatic retry.\r\n" +
                "• Live Driver Backup progress toast & Windows System Backup: .zip driver backup now updates a live progress toast with package count and ZIP % (auto-closing in 3.5s with saved path), and Tools replaces the duplicate Clipboard tile with Windows Backup & Restore.\r\n" +
                "• Control Deck, Tray Menu & Key Labels: readable hotkey names (` and CapsLock instead of Oemtilde/Capital); Help & Contacts is now modeless so it never freezes the Control Deck and is softly highlighted; Laptop Quick Shortcuts moved to Hotkeys; tray iGPU item switches directly via submenu; HUNTER hidden by default in tray Extra; tray hover tooltip omits keyboard backlight.\r\n" +
                "• Battery calibration tip & Admin Diagnostics toggle: added charge-limit calibration guidance inside Help & Contacts, expanded privacy-safe diagnostics (AutoPower, DRR/WinALS, keyboard schedule, triggers, recent hardware events), and added an optional \"Collect as Administrator\" checkbox for live BIOS/WMI sensors & task/service health.",
                "• 可靠的插电刷新率与自动省电恢复：修复现代待机 (Modern Standby S0) 唤醒后丢失从电池切换至电源事件的问题，将恢复状态持久化至注册表，并为 ChangeDisplaySettingsEx 增加校验、完整模式回退与自动重试。\r\n" +
                "• 驱动备份实时进度通知与 Windows 系统备份：驱动 .zip 备份现通过带进度条的实时浮窗显示驱动包数与打包百分比，并在 3.5 秒后自动关闭；控制台“工具”页移除重复的剪贴板按钮，替换为 Windows 系统备份与还原入口。\r\n" +
                "• 控制台、托盘菜单与快捷键显示优化：改用通俗按键名（` 与 CapsLock 替代 Oemtilde/Capital）；“帮助与联系”改为非模态窗口（不再锁死控制台）并柔和突出显示；笔记本快捷键说明移至“快捷键”页；托盘“核显功耗”改为子菜单一键切换；默认隐藏“HUNTER”托盘项；托盘悬停提示移除键盘背光行。\r\n" +
                "• 电池校准说明与可选管理员诊断：在“帮助与联系”补充 70%/90% 限充校准提示，扩展无隐私诊断信息（AutoPower、DRR/WinALS、键盘计划、触发器与最近电源事件），并新增“以管理员权限收集诊断”勾选框用于实时查询 BIOS/WMI 与后台任务状态。")),
        new(
            "1.4.1",
            "2026-12-07",
            () => L.T(
                "• Полная настройка расписания и стартовой яркости клавиатуры прямо в окне: в «Центре подсветки клавиатуры» (⚙ рядом с подсветкой или Сервис → Подсветка и ALS…) теперь можно задать час включения, час выключения, яркость по расписанию (Слабая / Сильная) и уровень подсветки при входе в Windows (добавлена защита, чтобы стартовая яркость не перебивала расписание или закрытую крышку).\r\n" +
                "• Понятные подсказки в окне 5 профилей: переписаны формулировки автопереключения сценариев по событиям (с упоминанием «Автоэкономии от батареи» вместо старого «Авторежима») и добавлены подробные всплывающие подсказки ко всем полям редактора (EPP, потолок МГц, макс. % CPU, разгон, триггеры и запуск/закрытие программ).\r\n" +
                "• Исправлен анализатор шума вентиляторов: 30-секундный тест «Поймать всплеск» больше не зависает на «осталось 0 с» — после завершения чётко показывает итог и сохраняет все триггеры, пойманные за эти 30 секунд.\r\n" +
                "• Исправлено поведение Пульта и обновлена клавиша по умолчанию: Пульт больше не остаётся зависшим поверх окна при открытии «Драйверов и BIOS» / установки обновления, а для Fn + F12 по умолчанию на чистой установке теперь назначен «Скриншот в буфер обмена».",
                "• Keyboard Schedule & Startup brightness directly inside the hub: the Keyboard Backlight Hub now lets you configure exact On/Off hours, scheduled brightness (Weak/Strong), and Windows startup brightness directly (with safety guard against overriding Schedule or closed lid).\r\n" +
                "• Clearer 5-Profile & Scenario editor: simplified automatic event scenario wording and added plain-language hover tooltips for every profile setting (EPP, MHz cap, CPU max %, overclock, triggers, and app launch/close).\r\n" +
                "• Fixed Fan Noise Analyzer 30s Spike Monitor: no longer stays stuck at \"0s left\" on completion and preserves every trigger caught during the 30-second window.\r\n" +
                "• Control Deck & Fn+F12 polish: opening the non-modal Drivers & BIOS window now cleanly closes an unpinned Control Deck, and Fn+F12 defaults to \"Screenshot to clipboard\" on fresh installs.",
                "• 键盘定时背光与开机预设亮度现已直接集成至窗口内：在“键盘背光中心”中可直接配置开启/关闭小时、定时亮度以及登录 Windows 时的预设亮度（并防止与定时或合盖状态冲突）。\r\n" +
                "• 优化 5 组配置与事件场景编辑器：改写更通俗的事件自动切换说明，并为所有设置项（EPP、频率上限、最大百分比、超频、触发器及应用启停）补充悬停说明。\r\n" +
                "• 修复风扇噪音分析器 30 秒突变监测：倒计时结束不再卡在“剩余 0 秒”，并完整保留 30 秒内捕获到的所有触发事件。\r\n" +
                "• 控制台与 Fn+F12 优化：打开“驱动与 BIOS”窗口时自动关闭未固定的控制台，全新安装时 Fn+F12 默认为“全屏截图到剪贴板”。")),
        new(
            "1.4.0",
            "2026-12-07",
            () => L.T(
                "• Честный откат при неподходящей зарядке (BIOS 0x2A5): если вы включили «Производительный» или «HUNTER», а блок питания слабее штатного, MagicTray автоматически возвращает значок в трее и кнопки в Пульте в фактический режим BIOS и показывает понятное предупреждение прямо внутри Пульта (оно больше не прячется за окном).\r\n" +
                "• Свои цветовые профили (.icc / .icm) в Пульте: добавленные файлы теперь всегда отображаются кнопками во вкладке «Экран» рядом с Native/sRGB/DCI-P3 и сразу подсвечиваются после выбора.\r\n" +
                "• Понятное разделение режимов экрана: кнопка «Только внешний экран» переименована по сути и показывается при подключённых ≥ 2 дисплеях, а «Чёрная шторка» всегда гасит один экран без ухода в сон; всем кнопкам во вкладке «Сервис» добавлены единые мини-значки.\r\n" +
                "• Расширенные хоткеи и полный выбор действий для Fn+F10–F12: на Fn+F10, Fn+F11 и Fn+F12 теперь можно повесить ЛЮБОЕ из 81 действия MagicTray, а в пользовательские хоткеи добавлены «Поверх всех окон» (Always on Top), «Установленные приложения», «Программы и компоненты», «Диспетчер устройств», папка «Загрузки», «Очистить корзину», автояркость (ALS), DRR и окно автоэкономии.",
                "• BIOS Power Mode rejection rollback (0x2A5): when BIOS rejects Performance or HUNTER due to an underpowered charger, MagicTray automatically reverts the tray icon color and Control Deck highlights to the real firmware state and shows a clear inline warning inside the Control Deck.\r\n" +
                "• Fixed custom ICC color profiles in Control Deck: user-added .icc/.icm profiles now appear as quick buttons right alongside Native/sRGB/DCI-P3 on all laptops and highlight immediately after selection.\r\n" +
                "• Clearer display buttons & uniform Tools icons: \"External display only\" is cleanly separated and shown when ≥ 2 displays exist alongside \"Blackout screen\", and every Tools tile now has a consistent mini-icon.\r\n" +
                "• Expanded Custom Hotkeys & full Fn+F10–F12 mapping: Fn+F10, Fn+F11, and Fn+F12 can now be bound to ANY of MagicTray's 81 actions, plus new hotkeys for Always on Top, Installed Apps, Programs & Features, Device Manager, Downloads folder, Empty Recycle Bin, ALS brightness, DRR, and Auto Battery Saver settings.",
                "• 充电器功率不足拒切自动回滚 (BIOS 0x2A5)：当因充电器功率不够被 BIOS 拒绝切换“高性能 / HUNTER”时，MagicTray 会自动恢复托盘图标与控制台按钮状态，并在控制台内直接显示醒目提示（不再被置顶窗口遮挡）。\r\n" +
                "• 修复自定义色彩配置 (.icc / .icm) 按钮显示：用户导入的色彩配置文件现在在所有机型上均会直接显示在“屏幕”选项卡并立即高亮。\r\n" +
                "• 更清晰的屏幕切换按钮与统一图标：“仅外接显示器”将在连接多屏时单独显示，并与“黑屏遮罩”区分开；“工具”页所有按钮现均配有统一的小图标。\r\n" +
                "• 扩展自定义快捷键与 Fn+F10–F12 完整绑定：Fn+F10–F12 现可自由绑定全部 81 项操作；新增窗口置顶、已安装的应用、程序与功能、设备管理器、下载文件夹、清空回收站、ALS 自动亮度、DRR 与自动省电设置等快捷操作。")),
        new(
            "1.3.0",
            "2026-12-07",
            () => L.T(
                "• Гибкая настройка «Автоэкономии от батареи»: добавлено окно настройки параметров (кнопка ⚙ рядом во вкладке «Питание» и в разделе «Сервис» вместо дубля «Ярлык (Админ)»), где можно отметить отключение dGPU, снижение частоты экрана (или автогерцовку DRR на поддерживаемых матрицах), ограничение CPU Turbo Boost, перевод встроенной графики iGPU в «Экономию», автояркость по датчику света (ALS) и относительное снижение яркости экрана (на −10%…−40% не ниже минимума) с умным возвратом прежнего состояния от сети и подробной всплывающей подсказкой.\r\n" +
                "• Автоопределение поддержки в разделе «Экран»: появились переключатели «Автояркость экрана (датчик света ALS)» и «Автогерцовка Windows (DRR)», которые автоматически скрываются на ноутбуках без поддержки.\r\n" +
                "• Исправлено преждевременное закрытие Пульта при отключении дискретной видеокарты (окно защиты увеличено до 3 секунд на время выгрузки драйвера NVIDIA), а карточка «Совместимость с фирменной программой менеджера» во вкладке «Сервис» теперь автоматически скрывается, если PC Manager не установлен и выбран режим «Авто».",
                "• Configurable Auto Battery Saver: added a dedicated settings dialog (via the ⚙ button on the Power tab or inside Tools instead of the duplicate Admin Shortcut button), allowing per-action control over dGPU disable, refresh rate / Windows 11 DRR (when supported), CPU Turbo Boost limit, iGPU Max Battery mode, ALS Adaptive Brightness, and relative brightness dimming (−10%…−40%, clamped above minimum) with smart AC restoration and live tooltip preview.\r\n" +
                "• Auto-detected Display toggles: added Windows Adaptive Brightness (ALS) and Windows Dynamic Refresh Rate (DRR) checkboxes to the Display tab, shown automatically only when supported by the laptop.\r\n" +
                "• Fixed Control Deck closing during NVIDIA dGPU disable (3s grace window for driver teardown) and auto-hid the Official PC Manager compatibility card in Tools when no PC Manager is installed in Auto mode.",
                "• 可自定义“电池自动省电”：在“电源”选项卡旁（⚙ 按钮）和“工具”选项卡中新增独立配置窗口，可自由勾选拔掉电源 10 秒后是否关闭独显、降低刷新率（支持机型可选 Windows DRR）、限制 CPU 睿频、核显切换省电模式、开启环境光自动亮度 (ALS) 以及相对降低屏幕亮度（−10%…−40%，不低于安全下限），并支持智能插电恢复与悬停详情预览。\r\n" +
                "• “屏幕”选项卡自动硬件适配：支持的环境光传感器 (ALS) 自适应亮度与 Windows 11 动态刷新率 (DRR) 开关现可自动识别并在支持的机型上显示。\r\n" +
                "• 修复关闭 NVIDIA 独显过程中控制台意外关闭的问题（将防误关闭窗口延长至 3 秒），并在未安装官方电脑管家且处于“自动”模式时自动隐藏兼容设置卡片。")),
        new(
            "1.2.1",
            "2026-12-07",
            () => L.T(
                "• Улучшена автоэкономия от батареи (бывший «Авторежим»): теперь она запоминает состояние до отключения зарядки — если дискретная видеокарта уже была выключена вручную, то при возврате на розетку она НЕ включится сама; также восстанавливается именно ваша прежняя частота экрана (например, 120 или 165 Гц), а на ноутбуках с экраном ≥ 90 Гц без NVIDIA dGPU функция теперь тоже работает для снижения герцовки от батареи.\r\n" +
                "• Переключатель автоэкономии перенесён с вкладки «Графика» во вкладку «Питание» (в блок «Автономность и защита сна») и получил понятное название.",
                "• Improved Auto Battery Saver (formerly Auto mode): now remembers your exact state before unplugging — if dGPU was already disabled manually, reconnecting AC will no longer force it back on, and your exact previous display refresh rate (e.g. 120 or 165 Hz) is restored. Also works for refresh-rate saving on high-Hz iGPU-only laptops.\r\n" +
                "• Moved the Auto Battery Saver checkbox from the Graphics tab to the Power tab (under Battery & Sleep Protection) with clearer wording.",
                "• 改进了“电池自动省电”（原“自动模式”）：现在会记住拔电前的状态——如果独显之前已手动关闭，重新插电时不会再强制开启，同时精准恢复拔电前的屏幕刷新率（如 120 或 165 Hz）；无独显的高刷屏机型现也支持插拔电源自动切换刷新率。\r\n" +
                "• 将该开关从“显卡”选项卡移动至“电源”选项卡的“续航与睡眠保护”区域，并优化了功能名称。")),
        new(
            "1.2.0",
            "2026-12-07",
            () => L.T(
                "• Добавлена поддержка ноутбуков HUAWEI MateBook: общий интерфейс ACPI-WMI, распознавание HUAWEI PC Manager 14 в режиме совместимости, загрузка официальных драйверов и BIOS с серверов Huawei (HOTA) и корректное определение бренда HUAWEI в интерфейсе и отчётах.\r\n" +
                "• Добавлены универсальные инструменты Windows для любых ноутбуков (HONOR, HUAWEI и др.): защита батареи в современном сне «Гибернация во сне S0→S4» (Выкл / 30 мин / 1 ч / 2 ч), настройка порога «Экономии заряда Windows» (Выкл / 20% / 30% / Всегда) и мягкий сброс видеодрайвера и звука HDMI/USB-C (Win+Ctrl+Shift+B) на вкладке «Сервис».\r\n" +
                "• Улучшен режим совместимости с PC Manager для Fn+F10–F12: уточнено описание режима «Авто (уступать при наличии PC Manager)» и добавлена кнопка «Включить полный контроль» в 1 клик прямо во вкладке «Хоткеи».\r\n" +
                "• Убран ложный шум [ERROR] из лога и отчёта диагностики при однократной проверке неподдерживаемых команд BIOS, а строка цвета на других матрицах теперь честно пишет Hidden (non-LHC90E2).",
                "• Added HUAWEI MateBook laptop support: shared ACPI-WMI control, HUAWEI PC Manager 14 compatibility detection, official Huawei HOTA driver/BIOS update server routing, and proper HUAWEI branding across UI and diagnostics.\r\n" +
                "• Added universal Windows tools for all laptops (HONOR, HUAWEI, and generic Windows PCs): Modern Standby Sleep-to-Hibernate battery guard (S0→S4: Off / 30 min / 1 h / 2 h), Windows Battery Saver auto-threshold presets (Off / 20% / 30% / Always), and soft graphics/HDMI/USB-C display audio reset (Win+Ctrl+Shift+B) on the Tools tab.\r\n" +
                "• Improved PC Manager compatibility UX for Fn+F10–F12: clarified \"Auto (yield when PC Manager is installed/active)\" label and added a 1-click \"Switch to Full Control\" button right inside the Hotkeys tab.\r\n" +
                "• Silenced harmless [ERROR] log entries during one-time unsupported BIOS capability probes and clarified the Color diagnostic line on non-LHC90E2 displays.",
                "• 新增 HUAWEI MateBook 笔记本支持：兼容共享 ACPI-WMI 控制、识别 HUAWEI PC Manager 14 兼容模式、接入华为官方 HOTA 驱动与 BIOS 更新服务器，并在界面与诊断报告中正确显示 HUAWEI 品牌。\r\n" +
                "• 新增适用于所有笔记本（HONOR、HUAWEI 及通用 Windows 笔记本）的通用功能：现代待机电池保护“睡眠转休眠 (S0→S4)”、Windows 节电模式阈值快捷预设（关闭 / 20% / 30% / 始终），以及“工具”选项卡中的显卡与显示器音频软重启按钮 (Win+Ctrl+Shift+B)。\r\n" +
                "• 优化 Fn+F10–F12 兼容模式体验：明确“自动（存在 PC Manager 时让出）”说明，并在“快捷键”选项卡中新增一键“切换为完全控制”按钮。\r\n" +
                "• 修复了单次探测不支持的 BIOS 指令时在错误日志中产生干扰记录的问题，并优化了非 LHC90E2 屏幕的色彩诊断显示。")),
        new(
            "1.1.4",
            "2026-12-07",
            () => L.T(
                "• Исправлено самопроизвольное закрытие Пульта MagicTray при переключении частоты экрана (Гц), смене профилей и применении системных/BIOS-настроек (в том числе при запросе UAC или смене видеорежима Windows); кнопки выбора частоты теперь синхронизируются между вкладками «Пульт» и «Экран».",
                "• Fixed the MagicTray Control Deck unexpectedly closing when switching display refresh rate (Hz), applying profiles, or toggling system/BIOS settings (including across UAC prompts and Windows display mode changes); refresh-rate buttons now stay in sync across the Control Deck and Display tabs.",
                "• 修复了在切换屏幕刷新率 (Hz)、切换配置或调整系统/BIOS 设置（包括 UAC 授权或 Windows 显示模式切换）时控制台面板意外关闭的问题；“控制台”与“屏幕”选项卡中的刷新率按钮现已同步更新。")),
        new(
            "1.1.3",
            "2026-12-07",
            () => L.T(
                "• Исправлено неожиданное автоматическое переключение профилей при подключении и отключении зарядки на ноутбуках без дискретной видеокарты (только со встроенной графикой): теперь событийные сценарии по умолчанию выключены на всех моделях и включаются только вручную в редакторе 5 профилей.",
                "• Fixed unexpected automatic profile switching on AC/battery changes on iGPU-only laptops (without a discrete GPU): Windows event scenarios are now disabled by default on all models and only run when explicitly enabled in the Profile Editor.",
                "• 修复了无独立显卡（仅核显）笔记本在插拔电源时自动切换配置的问题：Windows 事件自动场景现已在所有机型上默认关闭，仅在配置编辑器中手动启用后生效。")),
        new(
            "1.1.2",
            "2026-12-07",
            () => L.T(
                "• Научили MagicTray запоминать версию BIOS ноутбука и автоматически сбрасывать сохранённые проверки возможностей, как только выходит и ставится новый BIOS: после обновления прошивки утилита сама заново проверит поддержку быстрой зарядки, продувки вентиляторов, кривой кулеров, 5-режимного BIOS, Fn-Lock и включения по крышке.\r\n" +
                "• При первом запуске версии 1.1.2 также проходит разовая автоматическая перепроверка — если вы обновляли BIOS раньше, чем поставили это обновление MagicTray, новые возможности прошивки всё равно подхватятся сами.",
                "• MagicTray now remembers your laptop's BIOS version and automatically resets cached capability flags whenever a new BIOS is installed, immediately re-checking fast charging, fan dust clean, custom fan curve, 5-mode BIOS profiles, Fn-Lock, and lid power-on.\r\n" +
                "• Performs an automatic one-time re-check on first launch of 1.1.2, so even if you updated your BIOS before installing this release, any newly unlocked BIOS features are still picked up automatically.",
                "• 新增记录笔记本 BIOS 版本并自动重置硬件能力缓存的功能：一旦升级 BIOS 固件，程序将自动重新检测极速充电、风扇除尘、自定义风扇曲线、5 档 BIOS 模式、Fn 锁定与开盖开机支持。\r\n" +
                "• 升级至 1.1.2 首次运行时也会自动执行一次全面重检，即使您在安装此版本前已更新过 BIOS，新解锁的功能也会自动生效。")),
        new(
            "1.1.1",
            "2026-12-07",
            () => L.T(
                "• Починили ошибку с вылетом программы, которая могла возникать при закрытии окна драйверов или отказе от прошивки BIOS сразу после скачивания.\r\n" +
                "• Исправили зависание на «Загрузка… 0%» при скачивании BIOS и драйверов: добавили ограничение времени ожидания и автоматический переподхват на новом подключении.\r\n" +
                "• Сделали понятным скачивание отдельного драйвера или BIOS: после загрузки строка меняет цвет на зелёный («✓ Скачано») и сразу предлагает запустить установщик или открыть папку, а повторный клик по «✓ Скачано» запускает уже скачанный файл (без повторной загрузки, пока файл на месте).\r\n" +
                "• Исправили распознавание версий драйверов AMD на Windows 11 (включая ноутбуки вроде HONOR MagicBook X 16 Plus 2024): корректно считываются установленные версии чипсета/SMBus, PSP, PMF, PPM, I2C, MicroPEP, GPIO, датчиков SFH, звука ACP/Senary, USB4/Retimer, нейропроцессора AMD IPU и Wi-Fi Qualcomm.\r\n" +
                "• Убрали лишние фоновые проверки обновлений на GitHub при наведении курсора на значок в трее.",
                "• Fixed a crash that could happen when closing the Drivers window or declining a BIOS flash right after downloading.\r\n" +
                "• Fixed BIOS and driver downloads hanging at 0% on stalled HONOR server connections by adding connection/read timeouts and automatic retry on a fresh connection.\r\n" +
                "• Improved single-driver and BIOS downloads: the row turns green (\"✓ Downloaded\") and immediately asks to run the installer or open its folder, and clicking \"✓ Downloaded\" later launches or opens the already saved file instead of downloading again.\r\n" +
                "• Fixed AMD Windows 11 local driver version detection (e.g. HONOR MagicBook X 16 Plus 2024): properly reads installed AMD SMBus, PSP, PMF, PPM, I2C, MicroPEP, GPIO, SFH, Audio CoProcessor, USB4/Retimer, AMD IPU/NPU, Senary Audio, and Qualcomm Wi-Fi versions.\r\n" +
                "• Fixed duplicate background GitHub update checks when hovering over the tray icon.",
                "• 修复了下载完成后关闭驱动窗口或取消刷写 BIOS 时可能出现的崩溃问题。\r\n" +
                "• 修复了下载 BIOS 或驱动时卡在 0% 的问题：新增连接与读取超时限制，并在连接卡住时自动建立新连接重试。\r\n" +
                "• 优化单个驱动与 BIOS 下载体验：下载完成后显示绿色“✓ 已下载”并提示立即安装或打开文件夹；再次点击“✓ 已下载”会直接启动或定位已下载的安装包，不再重复下载。\r\n" +
                "• 修复了 AMD 笔记本在 Windows 11 下本地驱动版本显示未知的问题（如 HONOR MagicBook X 16 Plus 2024）：准确识别 SMBus、PSP、PMF、PPM、I2C、MicroPEP、GPIO、SFH、音频协处理器、USB4/Retimer、AMD IPU/NPU、Senary 声卡与 Qualcomm Wi-Fi 版本。\r\n" +
                "• 修复了鼠标悬停托盘图标时重复触发 GitHub 后台更新检查的问题。")),
        new(
            "1.1.0",
            "2026-12-06",
            () => L.T(
                "• Добавили перевод раскладки выделенного текста (RU ↔ EN): если текст набран не на том языке (например, «ghbdtn» или «руддщ»), по горячей клавише MagicTray мгновенно переведёт его в правильную раскладку и при желании переключит язык ввода в активном окне.\r\n" +
                "• Добавили умный режим последнего слова: если ничего не выделено, MagicTray сам выделит последнее слово перед курсором и исправит его (можно отключить во вкладке «Хоткеи»).\r\n" +
                "• Добавили исправление случайного CapsLock и смену регистра по кругу (пРИВЕТ МИР → Привет мир → привет мир → ПРИВЕТ МИР) отдельным хоткеем — всё работает только по нажатию клавиши, без слежки за клавиатурой (по умолчанию клавиши не назначены).\r\n" +
                "• Починили проверку обновлений MagicTray на GitHub, если основной адрес временно ограничен по числу запросов.\r\n" +
                "• Повысили важность драйвера горячих клавиш и экранных значков (OSD) в окне драйверов, убрали дубли и добавили понятные предупреждения на ноутбуках HONOR, если он не установлен.\r\n" +
                "• Научили окно драйверов правильно определять версию выключенной дискретной видеокарты NVIDIA (не пробуждая её), а также датчики Intel ISH и GNA.",
                "• Added selected text layout conversion (RU ↔ EN): converts mistyped text (e.g. wrong-layout \"ghbdtn\") on hotkey press and optionally switches the active window's keyboard layout so you can keep typing right away.\r\n" +
                "• Added smart last-word fallback: when no text is selected, MagicTray selects and fixes the last word before the cursor (configurable in the Hotkeys tab).\r\n" +
                "• Added accidental CapsLock fix & case cycling (inverted Caps → Sentence case → lowercase → UPPERCASE) via a separate hotkey — runs strictly on hotkey press with zero background keylogging (hotkeys are unassigned by default).\r\n" +
                "• Added a reliable fallback when checking for MagicTray updates on GitHub so rate limits no longer block update notifications.\r\n" +
                "• Elevated HONOR OSD hotkeys & on-screen indicators priority in Driver Manager, merged duplicate rows, and added helpful warnings if OSD is missing.\r\n" +
                "• Detected disabled NVIDIA graphics driver versions passively without waking the GPU, along with Intel ISH and GNA drivers.",
                "• 新增所选文本键盘布局转换（RU ↔ EN）：按快捷键可将误输入错位布局的文字立即转换，并可选择自动切换当前窗口输入法布局。\r\n" +
                "• 新增末尾单词智能修复：未选中文本时按快捷键可自动选中光标前最后一个词并转换（可在“快捷键”页关闭）。\r\n" +
                "• 新增误按 CapsLock 修复与字母大小写循环切换（独立快捷键，仅按热键触发，零后台键盘监听，默认未绑定快捷键）。\r\n" +
                "• 新增 GitHub 版本更新备用检查通道，避免受 API 请求频率限制。\r\n" +
                "• 提升荣耀 OSD 热键与屏幕提示驱动的重要等级，合并重复条目，并在未安装时提示影响的功能。\r\n" +
                "• 支持在不唤醒独显的情况下读取已关闭 NVIDIA 显卡的驱动版本，并支持 Intel ISH 与 GNA 驱动识别。")),
        new(
            "1.0.7",
            "2026-12-06",
            () => L.T(
                "• Настроили удобные действия по умолчанию для клавиш Fn+F10, Fn+F11 и Fn+F12 (которые обычно не работают без фирменной программы HONOR): Fn+F10 открывает Пульт MagicTray, Fn+F11 запускает «Обведи и найди», Fn+F12 открывает «Ножницы». Ваши прежние настройки кнопок при обновлении не сбиваются.\r\n" +
                "• Добавили новое действие «Открыть Пульт MagicTray» в выбор для кнопок Fn+F10–F12 (оно же есть и в своих горячих клавишах).\r\n" +
                "• Переписали историю обновлений простым и понятным языком — без сложных технических терминов.\r\n" +
                "• Выделили пункт «Справка и батарея…» в меню трея аккуратным голубым значком, чтобы его было проще найти.\r\n" +
                "• Навели порядок в окне «Справка и батарея»: объединили экспорт и импорт настроек в одну кнопку, перенесли создание ярлыка с правами администратора во вкладку «Сервис» Пульта, а после копирования диагностики добавили предложение сразу открыть страницу GitHub, чтобы удобно прикрепить отчёт к вопросу.\r\n" +
                "• Расширили отчёт диагностики для разбора ошибок (добавили модель платы, версию BIOS, параметры экрана и последние ошибки журнала — без серийных номеров и личных данных).",
                "• Added helpful default actions for Fn+F10, Fn+F11, and Fn+F12 (which normally do nothing without HONOR's bundled software): Fn+F10 opens the MagicTray Control Deck, Fn+F11 launches Circle to Search, and Fn+F12 opens Snipping Tool. Existing user choices are never overwritten.\r\n" +
                "• Added \"Open MagicTray Control Deck\" as an assignable action for Fn+F10–F12 (also available in custom hotkeys).\r\n" +
                "• Rewrote the in-app version history in plain, everyday language without technical jargon.\r\n" +
                "• Highlighted the \"Help & Battery...\" tray menu item with a clean blue info icon so it is easier to spot.\r\n" +
                "• Tidied up \"Help & Battery\": combined Export and Import settings into a single button, moved Admin shortcut creation to the Control Deck's Tools tab, and added a prompt to open GitHub Issues right after copying diagnostics.\r\n" +
                "• Expanded the copied diagnostics report with board model, BIOS version, screen details, compatibility status, and recent error log lines — still with zero serial numbers or personal data.",
                "• 为 Fn+F10、Fn+F11 和 Fn+F12 设置了实用的默认动作（卸载官方电脑管家后这些按键通常无效）：Fn+F10 打开 MagicTray 控制台，Fn+F11 启动画圈搜索，Fn+F12 打开系统截图工具。更新后不会覆盖您已保存的按键设置。\r\n" +
                "• 在 Fn+F10–F12 可选动作中新增“打开 MagicTray 控制台”（自定义快捷键中同样支持）。\r\n" +
                "• 用更通俗易懂的日常语言重写了全部版本更新说明，去除晦涩的技术术语。\r\n" +
                "• 为托盘菜单中的“帮助与电池…”添加了醒目的蓝色信息小图标，方便快速定位。\r\n" +
                "• 精简“帮助与电池”窗口：将导出与导入合并为单个按钮，把“管理员快捷方式”移至控制台“工具”页，并在复制诊断报告后提示直接打开 GitHub 问题反馈页面。\r\n" +
                "• 丰富了诊断报告内容（补充主板型号、BIOS 版本、屏幕缩放参数、兼容状态及近期错误日志），依然严格不含序列号与个人隐私。")),
        new(
            "1.0.6",
            "2026-12-06",
            () => L.T(
                "• Починили поиск обновлений драйверов и BIOS: убрали ошибочные совпадения от других моделей ноутбуков, скрыли тестовые витринные версии BIOS (например «9.00») и уточнили проверку обновлений чипсета, звука, камеры и беспроводных модулей.\r\n" +
                "• Исправили двойное нажатие Fn+F10 при установленной, но закрытой фирменной программе HONOR PC Manager: в авторежиме MagicTray корректно уступает ей управление клавишами.\r\n" +
                "• Вернули названия вкладок Пульта, когда панель вкладок расположена сверху или снизу.\r\n" +
                "• Добавили заметный оранжевый значок и кнопку, когда выходит новая версия MagicTray.",
                "• Fixed HONOR driver and BIOS update matching: stopped matching packages meant for other laptop models, hid store-demo BIOS builds (such as \"9.00\"), and improved matching for chipset, audio, camera effects, Wi-Fi, and Bluetooth updates.\r\n" +
                "• Fixed Fn+F10 triggering twice when HONOR PC Manager is installed but its window is closed.\r\n" +
                "• Restored Control Deck tab titles when tabs are placed at the top or bottom.\r\n" +
                "• Added a bright orange badge and button whenever a MagicTray update is available.",
                "• 修复了 HONOR 驱动与 BIOS 更新匹配问题：避免跨机型误判，过滤门店演示版 BIOS（如 9.00），并优化芯片组、声卡、摄像头特效及无线网卡的匹配。\r\n" +
                "• 修复了安装 HONOR 电脑管家但关闭主窗口时按 Fn+F10 会双重触发的问题。\r\n" +
                "• 修复了控制台标签页放在顶部或底部时文字被遮挡的问题。\r\n" +
                "• 有新版可用时，在托盘菜单和控制台顶部显示醒目的橙色更新提示。")),
        new(
            "1.0.5",
            "2026-12-06",
            () => L.T(
                "• Починили важный баг с быстрой зарядкой: на ноутбуках без этой функции её включение больше не может случайно остановить зарядку батареи.\r\n" +
                "• Если ноутбук не поддерживает быструю зарядку, переключатель теперь автоматически скрывается из меню и Пульта.",
                "• Fixed an important fast charging bug where enabling it on unsupported laptops could pause battery charging.\r\n" +
                "• If a laptop does not support fast charging, the toggle now hides itself automatically.",
                "• 修复了极速充电的重要隐患：在不支持该功能的笔记本上不再误暂停充电。\r\n" +
                "• 若机型不支持极速充电，开关将自动隐藏。")),
        new(
            "1.0.4",
            "2026-12-06",
            () => L.T(
                "• Убрали лишние пункты из списка драйверов: на ноутбуках AMD больше не показываются драйверы только для Intel, пустые строки без файлов и установщик HONOR PC Manager.\r\n" +
                "• Перенесли настройки клавиш Fn+F10–F12 и своих горячих клавиш в раздел «Клавиатура и подсветка» в меню трея.\r\n" +
                "• Добавили функцию «Обведи и найди» (распознавание текста с экрана) в выбор действий для кнопок Fn+F10–F12.",
                "• Cleaned up the driver update list: removed Intel-only items on AMD laptops, empty rows without downloads, and the HONOR PC Manager installer.\r\n" +
                "• Moved Fn+F10–F12 and custom hotkey settings under Keyboard & Backlight in the tray menu.\r\n" +
                "• Added Circle to Search (screen text grab & search) to the Fn+F10–F12 action list.",
                "• 精简了驱动列表：AMD 机型不再显示 Intel 专属项目、无下载包的空项以及 HONOR 电脑管家安装包。\r\n" +
                "• 将 Fn+F10–F12 与自定义快捷键设置移入托盘菜单的“键盘与背光”分组。\r\n" +
                "• 在 Fn+F10–F12 可选操作中新增“画圈搜索”功能。")),
        new(
            "1.0.3",
            "2026-12-06",
            () => L.T(
                "• Исправили окно совместимости с HONOR PC Manager: оно больше не пропадает при переключении окон и случайном нажатии клавиш в первые секунды.\r\n" +
                "• Добавили настройку «Высветление теней для шутеров» (Выкл / Мягко / Сильно) — помогает лучше видеть в тёмных сценах на любых экранах Intel и AMD.\r\n" +
                "• Добавили подсказку у настройки лимита FPS, чтобы не включать его вместе с генерацией кадров в играх.",
                "• Fixed the HONOR PC Manager compatibility prompt closing on focus loss or accidental key presses right after startup.\r\n" +
                "• Added Shooter Shadow Boost (Off / Soft / Strong) for built-in displays on both Intel and AMD laptops.\r\n" +
                "• Added a warning near NVIDIA FPS limit settings not to combine them with in-game Frame Generation.",
                "• 修复了电脑管家兼容提示窗在失去焦点或启动误触按键时意外关闭的问题。\r\n" +
                "• 新增“射击游戏暗部提亮”（关 / 柔和 / 强力），兼容 Intel 与 AMD 内置屏幕。\r\n" +
                "• 在帧率限制设置旁增加提示，提醒勿与游戏内帧生成功能同时使用。")),
        new(
            "1.0.2",
            "2026-12-06",
            () => L.T(
                "• Добавили тихую проверку обновлений MagicTray на GitHub и кнопку обновления прямо в Пульте и меню трея.\r\n" +
                "• Убрали неподходящие цветовые профили экрана на моделях с другими матрицами, оставив свои файлы цветов и быстрое создание базового профиля.\r\n" +
                "• Починили переключение режимов питания процессора на ноутбуках AMD Ryzen.\r\n" +
                "• Подправили размер и расположение кнопок Пульта, чтобы всё аккуратно помещалось на 14-дюймовых экранах без прокрутки вбок.",
                "• Added quiet background update checks on GitHub with an update indicator in the tray menu and Control Deck header.\r\n" +
                "• Hid mismatched built-in display color presets on laptops with different screens while keeping custom color files.\r\n" +
                "• Fixed CPU power mode switching on AMD Ryzen laptops.\r\n" +
                "• Adjusted Control Deck sizing so everything fits cleanly on 14-inch laptops without horizontal scrolling.",
                "• 新增静默后台更新检查，在托盘与控制台顶部提示新版本。\r\n" +
                "• 在其他屏幕面板机型上隐藏不匹配的内置色彩预设，同时保留自定义校色文件。\r\n" +
                "• 修复了 AMD Ryzen 笔记本上处理器电源方案切换失败的问题。\r\n" +
                "• 优化控制台窗口布局，使 14 英寸笔记本高分屏显示更整齐、无横向滚动条。")),
        new(
            "1.0.1",
            "2026-12-06",
            () => L.T(
                "• Починили быструю зарядку на новых ноутбуках HONOR.\r\n" +
                "• Убрали переключатель автоподсветки клавиатуры на моделях без датчика освещённости.\r\n" +
                "• Исправили проблему, когда вспомогательные окна открывались позади закреплённого Пульта.\r\n" +
                "• Перестали перехватывать клавишу Fn+F9 (чтобы работало её родное действие на ноутбуке).\r\n" +
                "• Навели порядок во вкладках Пульта: перенесли звук и Bluetooth в «Сервис» и убрали лишний дубль настройки Fn-Lock.\r\n" +
                "• Исправили показ активного профиля во вкладке «Графика» и синхронизацию лимитов заряда батареи.\r\n" +
                "• Починили отключение камеры по Fn+F8 через стандартный переключатель Windows на моделях без фирменного драйвера.\r\n" +
                "• Улучшили применение цветовых профилей экрана и добавили эту историю обновлений.",
                "• Fixed fast charging on newer HONOR laptops.\r\n" +
                "• Hid the auto keyboard backlight toggle on models without a light sensor.\r\n" +
                "• Fixed settings dialogs opening behind an always-on-top Control Deck.\r\n" +
                "• Stopped overriding Fn+F9 so the laptop's built-in screen/key behavior keeps working.\r\n" +
                "• Tidied up Control Deck tabs: moved Audio & Bluetooth to Tools and removed a duplicate Fn-Lock toggle.\r\n" +
                "• Synced active session profiles on the Graphics tab and battery charge limits across tabs.\r\n" +
                "• Made the Fn+F8 camera switch fall back cleanly to Windows Camera Privacy when needed.\r\n" +
                "• Improved display color profile switching and added this version history window.",
                "• 修复了新款 HONOR 笔记本的极速充电功能。\r\n" +
                "• 在没有环境光传感器的机型上自动隐藏键盘自动背光开关。\r\n" +
                "• 修复了子窗口被置顶控制台遮挡的问题。\r\n" +
                "• 不再拦截 Fn+F9，保留笔记本原本的快捷键功能。\r\n" +
                "• 整理控制台分页：将音频与蓝牙移至“工具”页，并移除重复的 Fn-Lock 开关。\r\n" +
                "• 让“显卡”页与当前方案保持同步，并统一各处的电池充电上限状态。\r\n" +
                "• 为无专属驱动的机型增加通过 Windows 系统隐私开关控制摄像头 (Fn+F8) 的支持。\r\n" +
                "• 改进屏幕色彩配置切换并新增本更新日志窗口。")),
        new(
            "1.0.0",
            "2026-12-06",
            () => L.T(
                "• Первый публичный выпуск MagicTray на GitHub.\r\n" +
                "• Удобный Пульт управления, 5 профилей настроек под разные задачи и автопрофили для игр и программ.\r\n" +
                "• Управление дискретной видеокартой NVIDIA, безопасный разгон, лимит FPS и подсказка по выводу изображения.\r\n" +
                "• Настройка турбо-режима процессора, экономии встроенной графики, анализатор шума вентиляторов и датчики температуры.\r\n" +
                "• Ограничение заряда батареи для продления срока службы (+ разовый заряд до 100%), таймер сна и режим удалённой работы.\r\n" +
                "• Цветовые профили экрана, умная подсветка клавиатуры, настройка тачпада, история буфера обмена, «Обведи и найди», горячие клавиши и загрузка драйверов HONOR.",
                "• First public release of MagicTray on GitHub.\r\n" +
                "• Tabbed Control Deck, 5 customizable profiles with automation triggers, and per-game auto-profiles.\r\n" +
                "• NVIDIA discrete graphics control without waking a sleeping GPU, overclocking, FPS cap, and display routing guide.\r\n" +
                "• CPU Turbo Boost modes, integrated graphics power plans, Fan Noise Analyzer, and temperature/fan telemetry.\r\n" +
                "• Battery charge limits (+ charge to 100% once), Sleep timer, and Remote Work mode.\r\n" +
                "• Display color profiles, smart keyboard backlight, touchpad settings, Clipboard History, Circle to Search, global hotkeys, and HONOR driver updater.",
                "• MagicTray 在 GitHub 首次公开发布。\r\n" +
                "• 提供分栏控制台、5 组可自动触发的使用方案以及游戏/应用专属自动配置。\r\n" +
                "• 独立显卡启停控制（不唤醒休眠显卡）、显卡调频、帧率上限与输出接口指引。\r\n" +
                "• 处理器睿频与核显功耗管理、风扇噪音分析器与温度转速监测。\r\n" +
                "• 电池充电上限保护（含单次充至 100%）、定时休眠与远程办公模式。\r\n" +
                "• 屏幕色彩模式、智能键盘背光、触控板设置、剪贴板历史、画圈搜索、全局快捷键与官方驱动更新。"))
    ];

    internal static void ShowDialog(IWin32Window? owner = null)
    {
        var safeOwner = ThemePalette.ResolveSafeOwner(owner);
        using var form = BuildDialog(safeOwner);
        _ = ThemePalette.ShowDialogSafe(form, safeOwner);
    }

    internal static Form BuildDialog(IWin32Window? owner = null)
    {
        var form = new Form
        {
            Text = L.T("MagicTray — История версий", "MagicTray — Version History & Changelog", "MagicTray — 版本更新日志"),
            FormBorderStyle = FormBorderStyle.Sizable,
            StartPosition = owner is null ? FormStartPosition.CenterScreen : FormStartPosition.CenterParent,
            MinimizeBox = false,
            MaximizeBox = true,
            TopMost = true,
            ClientSize = new Size(640, 480)
        };
        form.ClientSize = ThemePalette.ScaleSize(form, 640, 480);
        form.MinimumSize = ThemePalette.ScaleSize(form, 480, 340);
        form.Padding = ThemePalette.ScalePadding(form, 12);

        var layout = new TableLayoutPanel
        {
            ColumnCount = 1,
            RowCount = 2,
            Dock = DockStyle.Fill
        };
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        var sb = new StringBuilder();
        foreach (var entry in Entries)
        {
            sb.AppendLine($"═══ MagicTray v{entry.Version}  ({entry.Date}) ═══");
            sb.AppendLine();
            sb.AppendLine(entry.HighlightsProvider());
            sb.AppendLine();
            sb.AppendLine();
        }

        var box = new TextBox
        {
            Multiline = true,
            ReadOnly = true,
            ScrollBars = ScrollBars.Vertical,
            WordWrap = true,
            Dock = DockStyle.Fill,
            Text = sb.ToString().TrimEnd(),
            BorderStyle = BorderStyle.FixedSingle
        };

        var footer = new TableLayoutPanel
        {
            ColumnCount = 2,
            RowCount = 1,
            Dock = DockStyle.Fill,
            AutoSize = true,
            Margin = ThemePalette.ScalePadding(form, 0, 8, 0, 0)
        };
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

        var lnkReleases = new LinkLabel
        {
            Text = L.T("Все релизы на GitHub (Beskrov/MagicTray)", "All releases on GitHub (Beskrov/MagicTray)", "在 GitHub 查看所有版本 (Beskrov/MagicTray)"),
            AutoSize = true,
            Anchor = AnchorStyles.Left,
            Margin = ThemePalette.ScalePadding(form, 0, 4, 8, 0)
        };
        lnkReleases.LinkClicked += (_, _) =>
        {
            try
            {
                using var _ = Process.Start(new ProcessStartInfo("https://github.com/Beskrov/MagicTray/releases") { UseShellExecute = true });
            }
            catch { }
        };

        var btnClose = new Button
        {
            Text = L.T("Закрыть", "Close", "关闭"),
            Tag = "primary",
            AutoSize = true,
            Padding = ThemePalette.ScalePadding(form, 14, 3, 14, 3),
            DialogResult = DialogResult.OK
        };

        footer.Controls.Add(lnkReleases, 0, 0);
        footer.Controls.Add(btnClose, 1, 0);

        layout.Controls.Add(box, 0, 0);
        layout.Controls.Add(footer, 0, 1);
        form.Controls.Add(layout);
        form.AcceptButton = btnClose;
        form.CancelButton = btnClose;

        ThemePalette.Apply(form);
        ThemePalette.ClampFormToWorkingArea(form);
        return form;
    }
}
