## MagicTray v1.7.3 — Accurate dGPU Display Detection, Dialog Polish & AV Hygiene

A maintenance update for **v1.7** fixing built-in display detection in discrete GPU / MUX mode, restoring BIOS mode switch notifications, polishing dark-mode dialogs, and further cleaning up legacy system calls for antivirus scanners.

### Highlights (EN)
- **Accurate Internal Display Detection (MUX / Advanced Optimus):** when a laptop's built-in panel runs directly on the discrete GPU, benchmarks and reports now properly label it as **Internal (dGPU)** instead of External.
- **BIOS Mode Switch Notifications, Portable USB in Tools & Dark Scrollbars:** restored toast notifications when switching BIOS power modes from the Control Deck and tray menu; moved **Portable USB copy...** out of Experimental into the main **Service / Tools** tab; fixed top clipping in the Online Leaderboard submission dialog; enabled dark-themed scrollbars across dialogs in dark mode.
- **Antivirus Heuristic Hygiene:** removed legacy keyboard simulation and duplicate low-level hook / process-query calls to minimize heuristic false positives on fresh unsigned builds.

### Основные изменения (RU)
- **Точное определение встроенного экрана в режиме dGPU (MUX / Advanced Optimus):** когда встроенная матрица ноутбука переведена напрямую на дискретную видеокарту, бенчмарк и отчёты теперь корректно определяют её как **«Встроенный (dGPU)»**, а не как внешний монитор.
- **Уведомления режимов BIOS, портативная копия в «Сервисе» и аккуратные тёмные диалоги:** возвращены всплывающие уведомления при переключении режимов мощности BIOS из Пульта и меню трея; создание **портативной версии на флешку** перенесено из «Экспериментального» в основной раздел **«Сервис»**; исправлена обрезка верха окна отправки результата в онлайн-таблицу; полосы прокрутки в диалогах подстраиваются под тёмную тему.
- **Чистота проверок антивирусами:** убраны устаревшие вызовы имитации клавиш и дубли системных перехватов/запросов процессов для снижения ложных срабатываний эвристики на свежих сборках.

### 主要更新 (ZH)
- **独显直连内置屏准确识别（MUX / Advanced Optimus）：** 当笔记本内置屏幕直连独显输出时，基准测试与报告现已准确标记为 **内置屏 (dGPU)**，不再误判为外接显示器。
- **BIOS 模式切换通知、便携版移至工具页与深色滚动条：** 恢复从控制台与托盘菜单切换 BIOS 性能模式时的提示通知；将**便携版（写入 U 盘）**从实验性功能移至主**工具与维护**页；修复在线榜单提交窗口顶部裁切问题；对话框滚动条全面适配深色主题。
- **降低杀软误报：** 移除旧版键盘模拟与重复底层系统调用，减少新版本在启发式安全引擎下的误报概率。
