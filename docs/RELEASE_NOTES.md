## MagicTray v1.6.7

Reliability and usability polish release: unified hotkey conflict protection across all shortcut pickers, automatic Clipboard History recovery, steady Audio Output OSD overlay, compact language switcher, and Tribute Web browser donation support.

### Highlights (EN)
- **Unified Hotkey Protection & Clipboard Fix:**
  - Blocks reserved Windows and editor shortcuts (`Ctrl+V/C/X/Z/Y/A/S/F/P/W/T`, `Alt+F4`, `Alt+Tab`, `Shift+key`, etc.), detects internal MagicTray conflicts (including Screenshot), and highlights shortcuts already taken by other apps in red directly inside all pickers and the **Hotkeys** tab.
  - Temporarily pauses MagicTray's own shortcuts while you record a new one, with `Esc` to cancel and `Enter` to save when valid.
  - Uses safer `Ctrl + Alt + Shift + V/S` defaults instead of bare `Alt + Shift` combinations so Windows doesn't trigger the input-language hint.
  - Restores Clipboard History cleanly after disabling all background services and automatically activates it when you save a valid shortcut.
- **Steady Audio Output OSD:**
  - Keeps the audio output switching overlay at a fixed width across rapid key presses without jumping or wrapping text.
- **Help & Contacts, Language Switcher & Tribute Web:**
  - Added a compact language switcher (`🌐 Auto / RU / EN / 中文`) next to the theme toggle in **Help & Contacts**.
  - Added browser-accessible **Tribute Web** (`https://web.tribute.tg/d/ViY`) donation link and language-aware crisp QR codes (`CloudTips` for RU, `Tribute Web` for EN/ZH).
  - Moved the optional Office 2021 download link to **Experimental → Microsoft Office OEM License**.
  - Polished UI layout scaling at standard 100% display scale.

### Основные изменения (RU)
- **Единая защита горячих клавиш и буфер обмена:**
  - Добавлена проверка системных и редакторских сочетаний (`Ctrl+V/C/X/Z/Y/A/S/F/P/W/T`, `Alt+F4`, `Alt+Tab`, `Shift+буква` и др.), внутренних пересечений в MagicTray (включая скриншот) и занятости другими программами — с красными подсказками прямо в окнах выбора и во вкладке **«Хоткеи»**.
  - На время ввода новой комбинации собственные хоткеи программы приостанавливаются, работают `Esc` (отмена) и `Enter` (сохранение).
  - Сочетания по умолчанию переведены с голого `Alt + Shift` на `Ctrl + Alt + Shift + V/S`, чтобы не вызывать всплывающее окно переключения языка Windows.
  - Исправлено восстановление истории буфера обмена после отключения фоновых служб и добавлено её автовключение при сохранении хоткея.
- **Стабильное окно переключения аудиовыходов:**
  - Всплывающий список аудиоустройств сохраняет постоянную ширину при быстром переборе и больше не дёргается на экране.
- **«Справка и контакты», выбор языка и донаты:**
  - Добавлен компактный переключатель языка (`🌐 Авто / RU / EN / 中文`) рядом с кнопкой темы.
  - Добавлена веб-ссылка **Tribute Web** (`https://web.tribute.tg/d/ViY`) и переключение чёткого QR-кода по языку (`CloudTips` для RU, `Tribute Web` для EN/ZH).
  - Ссылка на образ Office 2021 перенесена в **Экспериментальное → Лицензия Microsoft Office (OEM)**, а также улучшена вёрстка диалогов при масштабе 100%.
