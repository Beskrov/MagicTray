## MagicTray v1.7.2 — Full HUNTER Power Recovery, 50/50 Combo Balance & Pre-Run Checks

A quick update for **v1.7** fixing a real-hardware power cap issue after reboots on HONOR dGPU laptops, refining the Combo benchmark balance to a fair **50% CPU / 50% GPU**, and improving Checkup Wizard clarity and dark-mode polish.

### Highlights (EN)
- **Full HUNTER Power Recovery After Reboot:** on HONOR laptops with discrete NVIDIA graphics, rebooting Windows could leave the GPU/CPU power ceiling stuck at a lower baseline even while HUNTER appeared enabled — MagicTray now automatically restores full power headroom after boot and before starting a benchmark.
- **Balanced 50% CPU / 50% GPU Combo Score:** refined the overall benchmark score to an equal 50/50 CPU-to-GPU balance (keeping single-core responsiveness, multi-core throughput, and GPU power fairly represented).
- **Pre-Run Admin Check & Optional Compatibility Summary:** starting a benchmark without administrator rights now warns clearly about unavailable CPU/fan sensors with a 1-click **"Restart as Admin"** button; the Online Leaderboard submit dialog includes an optional anonymized sensor/error diagnostics block (stored in the GitHub submission only, never published on the website) to speed up support for new laptop models.
- **Dark-Mode Readability:** improved text contrast on disabled buttons across dark-theme dialogs and tabs.

### Основные изменения (RU)
- **Автовосстановление полной мощности HUNTER после перезагрузки:** на ноутбуках HONOR с дискретной графикой NVIDIA после перезагрузки Windows лимит мощности GPU/CPU мог оставаться урезанным, хотя режим числился включённым — теперь MagicTray автоматически возвращает полный теплопакет после загрузки системы и перед стартом бенчмарка.
- **Честный баланс итогового балла Combo (`50% CPU / 50% GPU`):** сводный балл бенчмарка выровнен до равного вклада процессора и видеокарты, чтобы разница между встроенной и дискретной графикой отражалась нагляднее.
- **Предупреждение о правах админа и тех-сводка совместимости:** при запуске бенчмарка без прав администратора теперь выводится понятное предупреждение о недоступных датчиках CPU/кулеров с кнопкой быстрого перезапуска от админа; в окне отправки в онлайн-таблицу добавлена отключаемая обезличенная сводка датчиков и ошибок (остаётся только в заявке GitHub, на сайт не попадает) для быстрой поддержки новых моделей.
- **Читаемость в тёмной теме:** улучшен контраст текста на неактивных кнопках во всех окнах тёмной темы.

### 主要更新 (ZH)
- **重启后自动恢复 HUNTER 满血功耗：** 修复部分 HONOR 独显笔记本在重启 Windows 后虽显示处于 HUNTER 模式但 GPU/CPU 功耗上限仍受限的问题，开机后与基准测试前自动恢复完整功耗空间。
- **均衡的 50% CPU / 50% GPU 综合评分：** 调整综合评分权重至 CPU 与 GPU 各占 50%，更准确反映核显与独显机型的性能差距。
- **开测前管理员权限提醒与可选兼容性摘要：** 非管理员启动测试时提供明确提示与一键管理员重启按钮；在线榜单提交窗口新增可选脱敏传感器与错误摘要（仅保留在 GitHub 表单中，不公开到榜单网页）。
- **深色主题优化：** 提升深色模式下禁用按钮的文字对比度。
