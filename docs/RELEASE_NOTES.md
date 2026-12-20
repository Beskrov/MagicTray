## MagicTray v1.6.8

Major everyday usability, security, and hardware-polish release: microphone cycling, Windows 11 screen region recording, Copilot key remapping, cleaning mode, refreshed icons, compact tray menu with hover submenus, Circle to Search 2.0, passive SSD health monitoring, custom color profile deletion, and safer standard-account & multi-user behavior.

### Highlights (EN)
- **Microphones, Screen Recording, Copilot & Cleaning Mode:**
  - Added instant circular microphone switching with mute indicators across all Windows audio roles (without waking a sleeping discrete GPU).
  - Added Windows 11 screen region recording shortcut (`Win + Shift + R`), with a clear notice on Windows 10.
  - Added a keyboard & screen cleaning overlay (exit with the on-screen button, by holding `Esc` for 2.5 seconds, or automatically after 30 seconds).
  - Added **Copilot key** remapping (Right `Ctrl`, any MagicTray action, or launching an app) with stuck-key protection.
- **Tray UX, Control Deck & Refreshed Icons:**
  - Updated the app icon and introduced 2 tray icon styles: color **M** reflecting Quiet / Smart / Performance modes, and monochrome **M** auto-inverting for light/dark taskbars.
  - Added **Restart MagicTray** to the tray menu, a configurable middle-click action (defaults to the quick profile strip), a single compact tray menu with 5 focused default header icons and no list duplicates (classic Win32 menu mode removed), hover side submenus with inline click drill-down and mouse Back button support, a thin themed scrollbar in the Control Deck, steadier monospace numbers in the sensor hover card, and a discreet support prompt after 7 days (dismissible permanently).
- **Circle to Search 2.0:**
  - Streamlined toolbar to 6 primary buttons in 2 logical groups with clear separate **Copy photo**, **Save** (`Ctrl+S`), and **Copy text** buttons, plus a saved **Copy + PNG** option that dynamically merges copy and save into **Copy & Save**.
  - Added direct on-image text drag selection, double-click word selection, a text-only right-click context menu when text is present, 2× upscaling for sharper small-text OCR, search via `Enter` (`Ctrl+Enter` inside the text field so plain `Enter` keeps inserting newlines), and safe click-to-open web links (`http`/`https`) found in recognized text.
- **Power, SSD Health, Display & Camera:**
  - Expanded weak-charger alerts to warn when **Performance** or **HUNTER** may be unavailable, and added automatic power-line reconciliation on startup and wake from sleep (so battery saver and AC restore stay accurate if the cable changed while off or asleep).
  - Added passive SSD health readout (wear %, TBW, power-on hours, and temperature) with quiet, spam-free warning cooldowns.
  - Added custom `.icc` / `.icm` profile deletion with a clear note about Windows ACM, HDR, and sRGB displays; filtered duplicate refresh rates and automatically re-applied color settings after refresh-rate switches.
  - Improved camera mute fallback on select AMD laptops and added experimental **Fn+P** behavior options.
- **Security, Standard Accounts & Stability:**
  - Remembers declined elevation prompts to prevent repeated UAC popups at startup and on tray hover, with optional admin-rights badges (off by default).
  - Improved multi-user session isolation and reliable JSON settings backup/restore while keeping full portable compatibility.
  - Refined Safe Mode so battery thermal protection and core UI stay active even in fallback mode, and clarified wording around zero tracking or ads.

### Основные изменения (RU)
- **Микрофоны, запись экрана, Copilot и протирка:**
  - Добавлен быстрый цикл переключения микрофонов с отображением заглушения сразу для всех ролей Windows (без пробуждения спящей дискретной видеокарты).
  - Добавлен вызов штатной записи области экрана Windows 11 (`Win + Shift + R`); на Windows 10 выводится понятное уведомление.
  - Добавлен режим протирки экрана и клавиатуры (выход кнопкой мышью, удержанием `Esc` 2,5 с или автоматически через 30 с).
  - Добавлено переназначение клавиши **Copilot** (правый `Ctrl`, действие MagicTray или запуск программы) с защитой от залипания модификаторов.
- **Удобный трей, Пульт и новый облик:**
  - Обновлён значок приложения и добавлены 2 стиля значка в трее: цветная **«M»** (Тихий / Умный / Производительный) и монохромная **«M»** с автоинверсией под светлую/тёмную панель задач.
  - В меню трея добавлены **«Перезапустить MagicTray»**, настраиваемый средний клик (по умолчанию — быстрая панель профилей), единое компактное меню трея с 5 самостоятельными значками шапки без дублей в списке (режим классического меню Win32 убран), боковые всплывающие подменю по наведению (с сохранением проваливания по клику и кнопки «Назад» на мыши), тонкий скроллбар в цветах темы в Пульте, устойчивые моноширинные цифры в карточке датчиков и ненавязчивая строка поддержки (не раньше 7 дней, скрывается навсегда).
- **«Обведи и найди» 2.0:**
  - Панель упрощена до 6 главных кнопок в 2 группах с понятными раздельными кнопками **«Копировать фото»**, **«Сохранить»** (`Ctrl+S`) и **«Копировать текст»**, а также сохраняемой опцией **«Копировать + PNG»**, которая объединяет копирование и сохранение в кнопку **«Копировать и сохранить»**.
  - Добавлено выделение распознанного текста прямо поверх скриншота, выделение слова двойным кликом, компактное контекстное меню ПКМ только для текста (когда текст есть), `2×`-увеличение мелких фрагментов для более точного OCR, поиск по `Enter` (`Ctrl+Enter` внутри поля текста, чтобы обычный `Enter` оставлял перенос строки) и открытие веб-ссылок (`http`/`https`) из текста строго по клику.
- **Питание, SSD, экран и камера:**
  - В предупреждение о слабой зарядке добавлена пометка о возможной недоступности режимов **«Производительный»** и **HUNTER**, а также добавлена автоматическая сверка питания при запуске и выходе из сна (автоэкономия и возврат сетевых настроек срабатывают даже если кабель отключили или подключили, пока ноутбук был выключен или спал).
  - Добавлен пассивный просмотр ресурса SSD (износ %, TBW, часы наработки и температура) с редкими уведомлениями без спама.
  - Добавлено удаление пользовательских цветовых профилей (`.icc` / `.icm`) с подсказкой о работе ACM/HDR/sRGB; скрыты дублирующиеся частоты обновления экрана и добавлено автовосстановление цвета после смены Гц.
  - Улучшено переключение камеры на ряде ноутбуков AMD и добавлены экспериментальные режимы поведения **Fn+P**.
- **Безопасность, работа без прав администратора и стабильность:**
  - Запоминается отказ от запроса прав администратора (нет повторных запросов при запуске и наведении на трей), добавлены необязательные индикаторы прав (по умолчанию выключены).
  - Улучшена изоляция сеансов при переключении пользователей и надёжность резервного копирования JSON, при этом сохранена полноценная работа портативной версии из любой папки.
  - Уточнён безопасный режим (теплозащита батареи и базовый интерфейс остаются активны) и обновлены формулировки об отсутствии сбора данных и рекламы.

### 主要更新 (ZH)
- **麦克风切换、录屏、Copilot 与清洁模式：**
  - 新增跨所有 Windows 音频角色的麦克风循环切换与静音标识（不唤醒休眠中的独立显卡）。
  - 新增调用 Windows 11 区域录屏（`Win + Shift + R`），Windows 10 下给出清晰提示。
  - 新增屏幕与键盘清洁遮罩（可通过按钮、长按 `Esc` 2.5 秒或 30 秒自动退出）。
  - 新增 **Copilot 键**重映射（右 `Ctrl`、任意 MagicTray 操作或启动程序），并防止修饰键卡住。
- **托盘体验、控制台与全新图标：**
  - 更新应用图标，并提供 2 款托盘图标风格：反映安静 / 智能 / 性能状态的彩色 **M**，以及自动适配浅色/深色任务栏的单色 **M**。
  - 托盘菜单新增**重启 MagicTray**、可自定义中键操作（默认打开快捷配置条）、统一的紧凑托盘菜单（默认 5 个独立快捷图标且不与列表重复，移除经典 Win32 菜单模式）、悬停侧边子菜单（保留点击展开与鼠标侧键返回）、控制台主题配色细滚动条、悬浮卡片等宽数字防抖动，以及满 7 天后可永久关闭的轻提示。
- **画圈搜索 2.0：**
  - 精简为 2 组共 6 个主按钮，清晰分离**复制图片**、**保存**（`Ctrl+S`）和**复制文字**按钮，并提供可记住的**复制 + PNG** 选项（开启后合并为**复制并保存**）。
  - 新增图片上直接拖拽划词、双击选词、有文字时精简的右键菜单、小字区域 `2×` 放大识别优化、`Enter` 搜索（文本框内为 `Ctrl+Enter` 以保留换行），以及识别文字中的安全网页链接（`http`/`https`，仅在点击时打开）。
- **电源、SSD 健康度、屏幕与摄像头：**
  - 完善弱充电器提醒，明确提示**性能**与 **HUNTER** 模式可能受限；新增开机与睡眠唤醒后的电源状态自动校准（关机或睡眠期间插拔充电器也可准确切换省电或恢复插电设置）。
  - 新增被动读取 SSD 健康度（损耗 %、TBW、通电小时数与温度）及防打扰告警冷却。
  - 支持删除自定义 `.icc` / `.icm` 色彩配置并补充 ACM/HDR/sRGB 说明；过滤重复刷新率并在切换刷新率后自动恢复色彩。
  - 改进部分 AMD 机型的摄像头静音兼容性，并新增实验性 **Fn+P** 模式选项。
- **安全、标准账户与稳定性：**
  - 记住拒绝提权的选择以避免启动与悬停反复弹窗，新增默认关闭的管理员权限徽章选项。
  - 改进多用户会话隔离与 JSON 配置备份恢复，同时保持便携版在任意目录下完整可用。
  - 优化安全模式（保留电池过热保护与基础界面），并统一无追踪无广告表述。
