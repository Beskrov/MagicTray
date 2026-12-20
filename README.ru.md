<p align="center"><img src="Assets/banner.jpg" alt="MagicTray" width="760"></p>

# MagicTray — лёгкая утилита в трее Windows для ноутбуков HONOR, HUAWEI и Windows

[English](README.md) | [中文](README.zh.md)

[![Последний релиз](https://img.shields.io/github/v/release/Beskrov/MagicTray?label=%D1%81%D0%BA%D0%B0%D1%87%D0%B0%D1%82%D1%8C)](https://github.com/Beskrov/MagicTray/releases/latest)
[![Платформа](https://img.shields.io/badge/%D0%BF%D0%BB%D0%B0%D1%82%D1%84%D0%BE%D1%80%D0%BC%D0%B0-Windows%2010%20%7C%2011%20x64-blue)](#требования-и-быстрый-старт)
[![Лицензия: GPL-3.0](https://img.shields.io/badge/%D0%BB%D0%B8%D1%86%D0%B5%D0%BD%D0%B7%D0%B8%D1%8F-GPL--3.0-blue)](LICENSE)

**MagicTray** — лёгкая портативная утилита в трее Windows для **HONOR MagicBook**, **HUAWEI MateBook** и любых ноутбуков на **Windows 10/11**. Общается напрямую с ACPI-WMI, батареей (`IOCTL`), тачпадом Goodix, Windows `powrprof.dll`, Intel `ControlLib`, NVIDIA `NVAPI`/`NVML` и `D3DKMT` — занимает ~25–35 МБ ОЗУ, без сбора данных и рекламы и не будит спящую видеокарту (`D3cold`).

## Интерфейс: Пульт по левому клику и Меню трея по правому

<table>
  <tr>
    <td width="58%" align="center" valign="top">
      <strong>Левый клик: Пульт управления (6 вкладок)</strong><br>
      <sub>Профили, режимы BIOS, NVIDIA dGPU, лимиты батареи, экран и сервис.</sub><br><br>
      <img src="Assets/Screenshots/ru/deck_main.png" alt="Пульт управления MagicTray" width="440">
    </td>
    <td width="42%" align="center" valign="top">
      <strong>Правый клик: Настраиваемое меню трея</strong><br>
      <sub>Нужное всегда под рукой, либо полностью ручной режим без фона.</sub><br><br>
      <img src="Assets/Screenshots/ru/tray_menu.png" alt="Меню трея MagicTray" width="260">
    </td>
  </tr>
</table>

<p align="center"><img src="Assets/Screenshots/ru/tray_constructor.png" alt="Конструктор меню трея MagicTray" width="760"></p>

<details>
<summary>Ещё скриншоты: разгон GPU и Turbo Boost, хоткеи и раскладка RU↔EN, драйверы HONOR и BIOS</summary>
<br>
<table>
  <tr>
    <td width="50%" align="center" valign="top"><img src="Assets/Screenshots/ru/deck_gpu.png" alt="Вкладка Производительность" width="400"></td>
    <td width="50%" align="center" valign="top"><img src="Assets/Screenshots/ru/deck_hotkeys.png" alt="Вкладка Хоткеи" width="400"></td>
  </tr>
  <tr>
    <td colspan="2" align="center" valign="top"><img src="Assets/Screenshots/ru/drivers_bios.png" alt="Драйверы HONOR и BIOS" width="760"></td>
  </tr>
</table>
</details>

## Ключевые возможности

| Раздел | Что умеет MagicTray |
| :--- | :--- |
| **Питание и BIOS** | Режимы BIOS (Тихий / Баланс / Производ. / `HUNTER`), кривая вентиляторов и продувка, по-ядерный Turbo Boost CPU (`PROCFREQMAX` / `PERFEPP`), 5 профилей, **Автосценарии 2.0** (расписание, триггеры, удержание Alt+Tab) и **Автоэкономия от батареи**. |
| **GPU и датчики** | Переключение dGPU (защита внешнего монитора и сохранение после ребута), **NVAPI**-разгон/андерклок + потолок частоты ядра **NVML** (`900–2700 МГц`), термо-сброс разгона, пассивные коды PnP-ошибок и датчики встроенной графики **AMD/Intel** без админ-прав. |
| **Экран и цвет** | Частота обновления и DRR/`ControlLib`, встроенные профили `.icc`/`.icm` + автоприменение после сна, Защита глаз, Высветление теней, яркость внешних мониторов по `DDC/CI` и чёрная шторка. |
| **Ввод и камера** | Виброотклик и свайпы Goodix, **F7** микрофон и мягкая шторка камеры **F8** (`multipinmft`/`honorcamera` + системная приватность Windows), цикл микрофонов, запись области экрана Windows 11 (`Win+Shift+R`), переназначение клавиши **Copilot**, `Fn+F10–F12`, **глобальные хоткеи Win32** и перевод раскладки `RU ↔ EN` по клавише. |
| **Сервис и конструкторы** | **Мини-монитор** (попиксельная прозрачность, ETW `FPS / 1% Low`, SSD °C/%, игровой оверлей), пассивный **ресурс SSD** (`TBW`/часы/°C), **Контроль шума 2.0** + Чистка телеметрии + Диагностика узлов, **Обведи и найди 2.0** (офлайн-OCR с выделением текста на картинке), режим протирки, Буфер обмена, **Конструкторы трея и Пульта** и кнопка отключения всей фоновой активности во вкладке **Сервис**. |
| **Надёжность и стиль** | Атомарная запись конфигов с `.bak`, запуск с зажатым `Shift` без автоприменения, **8** цветовых стилей и **2** значка трея, единое **Компактное меню трея** (5 самостоятельных значков в шапке без дублей, боковые подменю по наведению и быстрая панель профилей на средний клик) и событийная **Защита раскладки окон** (*Экспериментальное*). |

## Требования и быстрый старт
1. **Windows 10 / 11 (x64)** — для функций BIOS на ноутбуках HONOR/HUAWEI используется штатный ACPI-WMI. **HONOR PC Manager и HONOR OSD не требуются** (при наличии MagicTray сам уступает `Fn`-клавиши). Остальные инструменты экрана, батареи, хоткеев, OCR и мониторинга работают на любом ноутбуке.
2. Скачайте `MagicTray.exe` (автономный) или `MagicTray-lite-net10.exe` (нужен `.NET 10 Desktop Runtime`) со страницы [GitHub Releases](https://github.com/Beskrov/MagicTray/releases/latest) и при желании сверьте `SHA256SUMS.txt`.
3. Положите файл в постоянную папку (доступен `--portable` / `MagicTray.portable`; по умолчанию настройки хранятся в `%LOCALAPPDATA%\MagicTray`). При первом изменении настроек BIOS можно создать разовую задачу Планировщика, чтобы не нажимать UAC каждый раз.

```powershell
# Автотесты и сборка компактного однофайлового EXE
dotnet test MagicTray.sln -c Release
dotnet publish MagicTray.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o publish
```

## Приватность, SmartScreen и лицензия
- **Без сбора данных и рекламы:** сеть используется только при проверке драйверов или обновлений на GitHub (`SHA-256` перед установкой). Только безопасные Win32 API (автопроверка Defender в CI + SLSA Provenance).
- **Предупреждение SmartScreen:** пока релиз без коммерческой подписи (**ваши ★ звёзды на GitHub помогут получить бесплатный сертификат SignPath Foundation и убрать окно SmartScreen!**), нажмите **Подробнее → Выполнить в любом случае** после сверки `SHA256SUMS.txt`. Подробнее — в [SECURITY.md](SECURITY.md) и [docs/CODE_SIGNING_POLICY.md](docs/CODE_SIGNING_POLICY.md).
- Проект создан на основе глубокого переосмысления [Wintego/Honor-PC-Helper](https://github.com/Wintego/Honor-PC-Helper) *(независимая архитектура, Пульт управления, диагностика и инструменты GPU/iGPU/экрана)*.
- Лицензия [GPL-3.0](LICENSE). Независимый open-source проект, не аффилирован с HONOR.

## Поддержать проект
- **★ Звезда на GitHub** — помогает получить бесплатный сертификат подписи кода SignPath Foundation
- **CloudTips:** [https://pay.cloudtips.ru/p/09ab6461](https://pay.cloudtips.ru/p/09ab6461)
- **Telegram Tribute:** [https://t.me/tribute/app?startapp=dViY](https://t.me/tribute/app?startapp=dViY)
- **Tribute Web (в браузере без Telegram):** [https://web.tribute.tg/d/ViY](https://web.tribute.tg/d/ViY)

## Контакты и обратная связь
- **Telegram:** [@beskrov](https://t.me/beskrov)
- **Почта:** [frozencorehc24@gmail.com](mailto:frozencorehc24@gmail.com)
