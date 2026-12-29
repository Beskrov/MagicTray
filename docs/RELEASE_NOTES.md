## MagicTray v1.7.1 — Benchmark Submission & Checkup UX Hotfix

A quick maintenance update for **v1.7** improving Online Leaderboard submissions, Combo cooling score consistency, Checkup Wizard clarity, and battery control responsiveness.

### Highlights (EN)
- **Reliable Online Leaderboard Submission:** fixed a GitHub login redirect error (`500`) when submitting results while signed out, moved the **"Submit Result to Online Leaderboard"** button right under the chart after a test, added a clear 3-step guide explaining why a free GitHub account protects the table from fakes, and enabled a daily per-user submission cap on the leaderboard.
- **Consistent Combo Cooling Score:** unified the cooling score shown across the benchmark tabs, Step 6 Report, HTML/text exports, and leaderboard submissions so 3-stage Combo runs always reflect both CPU and GPU stages consistently.
- **Clearer Checkup & Pre-Run Tuning Notice:** highlighted the **Sensors (Admin) — restart** button with a clear hover list of unlocked sensors, added a pre-run notice when CPU limits or GPU tuning/Afterburner offsets are active (with a "don't ask again" option), and removed the brief UI pause when clicking **Charge to 100% once**.

### Основные изменения (RU)
- **Надёжная отправка в онлайн-таблицу:** исправлена ошибка авторизации GitHub (`500`) при отправке результата без предварительного входа, кнопка **«Отправить результат в онлайн-таблицу»** вынесена заметно сразу под график после теста, добавлена короткая инструкция в 3 шага (зачем нужен бесплатный аккаунт GitHub и вставка через `Ctrl+V`), а на сайте включён суточный лимит отправок с одного аккаунта.
- **Единый балл охлаждения в Комбо-тесте:** на всех вкладках Мастера проверки, в отчётах и при отправке в онлайн-таблицу теперь всегда отображается одинаковый честный итог охлаждения с учётом обоих этапов (CPU и GPU).
- **Удобство проверки и батареи:** заметнее выделена кнопка **«Датчики (Админ) — перезапуск»** с подробным списком открываемых датчиков при наведении, добавлено предупреждение перед запуском теста при активных ограничениях CPU или тюнинге/разгоне GPU (включая сторонние смещения вроде MSI Afterburner), а нажатие **«Зарядить до 100% один раз»** больше не вызывает короткого подвисания окна.

### 主要更新 (ZH)
- **更可靠的在线榜单提交：** 修复未登录状态下提交成绩跳转 GitHub 登录时的 `500` 错误，将「提交结果到在线榜单」按钮显著移至测试图表下方，增加 3 步提交说明与防刷机制说明，并在榜单侧启用单账号每日提交限额。
- **组合测试散热评分一致：** 统一验机向导、导出报告与在线榜单提交中的组合测试散热评分，完整反映 CPU 与 GPU 双阶段表现。
- **验机向导与电池响应优化：** 突出显示「传感器（管理员）— 重启」按钮并在悬停时列出解锁的传感器，新增开测前 CPU 限频 / GPU 调校（含 MSI Afterburner）提醒，并消除点击「单次充满至 100%」时的短暂界面卡顿。

- **屏幕色温、音频、无线外设与电池护照：**
  - **屏幕色温与自动色调**（手动色温与环境光自适应，HDR 自动保护）、**托盘滚轮**（亮度、音量或倒计时提醒）、一键**会议模式**与静音全部麦克风、免管理员权限的**摄像头/麦克风访问记录**、托盘悬浮卡**无线外设电量**（蓝牙 + Logitech Bolt/Unifying/Lightspeed + USB HID Battery + Xbox 手柄，不唤醒设备，`<20%` 提醒）、**电池详情卡与电池护照**（亮屏时间、损耗曲线与 80% 预测）、`> 22 W` 异常耗电提醒、**唤醒审计**、`Win + L` 熄屏、按程序自动防休眠及游戏保护的内置 **Wi-Fi** 休眠开关。
- **界面速度、易用性与稳定性：**
  - **3 区托盘菜单自定义器**（主菜单 / 更多 / 隐藏）、4 模式快捷顶栏与智能状态条，以及更新后的**“新版本亮点”**欢迎窗口。
  - 显著加快控制台打开与分页切换速度，优化向导缩放时的单行自适应分页栏及深色主题表格与对话框。
  - 提升睡眠唤醒、切换显示器及快速切换键盘背光时显卡、传感器与快捷键的稳定性，增强便携模式隔离与配置备份恢复，并减少多余的管理员授权弹窗。
