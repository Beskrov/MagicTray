namespace MagicTray;

/// <summary>
/// Подменю трея «Клавиатура»: уровень подсветки, таймаут автоотключения
/// и ночное расписание. Три группы разделены заголовками-разделителями.
/// </summary>
internal static class KeyboardBacklightMenu
{
    internal static event Action? BacklightStateChanged;

    private static Action<int>? _suppressFirmwareFeedback;
    private static long _timeoutSyncSeq;

    internal static void RegisterFirmwareFeedbackSuppressor(Action<int>? suppressor)
        => _suppressFirmwareFeedback = suppressor;

    internal static void NotifyBacklightStateChanged() => BacklightStateChanged?.Invoke();

    private static readonly (KeyboardBacklightLevel Level, string Ru, string En, string Zh)[] Levels =
    [
        (KeyboardBacklightLevel.Off, "Выключена", "Off", "关闭"),
        (KeyboardBacklightLevel.Low, "Слабая", "Weak", "弱"),
        (KeyboardBacklightLevel.High, "Сильная", "Strong", "强")
    ];

    private static readonly (ushort Seconds, string Ru, string En, string Zh)[] Timeouts =
    [
        (0, "Не выключать", "Never", "不关闭"),
        (15, "15 секунд", "15 seconds", "15 秒"),
        (30, "30 секунд", "30 seconds", "30 秒"),
        (60, "1 минута", "1 minute", "1 分钟"),
        (300, "5 минут", "5 minutes", "5 分钟")
    ];

    internal static void Build(NativePopupMenu menu, BacklightScheduleService scheduleService, SmartBacklightService smartService)
    {
        AddHeader(menu, "Подсветка", "Backlight", "背光");
        var level = HardwareSettings.KeyboardBacklight;
        foreach (var (value, ru, en, zh) in Levels)
            menu.AddItem(
                L.T(ru, en, zh),
                async () => await ApplyLevelAsync(value, scheduleService, smartService),
                @checked: level == value);

        menu.AddSeparator();

        AddHeader(menu, "Таймаут", "Timeout", "超时");
        var timeout = HardwareSettings.KeyboardBacklightTimeout;
        foreach (var (seconds, ru, en, zh) in Timeouts)
            menu.AddItem(
                L.T(ru, en, zh),
                async () => _ = await ApplyTimeoutAsync(seconds),
                @checked: timeout == seconds);

        menu.AddSeparator();

        AddHeader(menu, "Расписание", "Schedule", "计划");
        BuildScheduleItems(menu, scheduleService);

        menu.AddSeparator();
        var smartSub = menu.AddSubMenu(
            L.T("Умная подсветка", "Smart backlight", "智能背光"),
            L.T("Пробуждение от мыши/тачпада, свой таймер простоя, гашение при Win+L и низком заряде.",
                "Wake on mouse/touchpad, software idle timer, auto-off on Win+L and low battery.",
                "鼠标/触控板唤醒、软件超时、锁屏与低电量自动关闭。"));

        bool alsEnabled = HardwareSettings.SmartBacklightAlsEnabled;
        smartSub.AddItem(
            L.T("Автоподсветка по датчику освещённости (ALS)", "Auto backlight via ambient light sensor (ALS)", "根据环境光传感器自动背光 (ALS)"),
            () =>
            {
                HardwareSettings.SmartBacklightAlsEnabled = !alsEnabled;
                smartService.NotifyAlsSettingsChanged();
            },
            @checked: alsEnabled,
            tooltip: L.T(
                "Включает выбранный уровень («Слабая»/«Сильная») в темноте и гасит на ярком свету; выбор «Выключена» снимает этот режим.",
                "Turns on your chosen level (Weak/Strong) in the dark and off in bright light; picking Off disables Auto ALS.",
                "在暗处自动开启所选亮度（弱光/强光），在亮处自动关闭；选择“关闭”会同时关闭自动背光。"));

        bool mouseWake = HardwareSettings.SmartBacklightMouseWake;
        smartSub.AddItem(
            L.T("Пробуждение от мыши и тачпада", "Wake on mouse & touchpad", "鼠标与触控板唤醒"),
            () =>
            {
                HardwareSettings.SmartBacklightMouseWake = !mouseWake;
                smartService.SyncTimerState();
                _ = SyncHardwareTimeoutSilentlyAsync();
            },
            @checked: mouseWake,
            tooltip: L.T("Включает подсветку при движении мыши (порог 25 px) или вводе после простоя.",
                "Turns backlight on when moving mouse (25 px threshold) or typing after idle.",
                "闲置后移动鼠标（25 像素阈值）或输入时自动开启背光。"));

        var idleSub = smartSub.AddSubMenu(L.T("Программный таймер простоя", "Software idle timeout", "软件闲置超时"));
        int curIdle = HardwareSettings.KeyboardBacklightTimeout;
        foreach (var (sec, ru, en, zh) in Timeouts)
        {
            ushort targetSec = sec;
            idleSub.AddItem(L.T(ru, en, zh), async () => _ = await ApplyTimeoutAsync(targetSec), @checked: curIdle == targetSec);
        }

        var startupSub = smartSub.AddSubMenu(L.T("Стартовая яркость при включении", "Startup brightness", "开机默认亮度"));
        var curStart = HardwareSettings.SmartBacklightStartupLevel;
        startupSub.AddItem(L.T("Не менять", "Do not change", "不更改"), () => HardwareSettings.SmartBacklightStartupLevel = null, @checked: curStart is null);
        foreach (var (lvl, ru, en, zh) in Levels)
        {
            var targetLvl = lvl;
            startupSub.AddItem(L.T(ru, en, zh), () => HardwareSettings.SmartBacklightStartupLevel = targetLvl, @checked: curStart == targetLvl);
        }

        smartSub.AddSeparator();
        bool offLock = HardwareSettings.SmartBacklightOffOnLock;
        smartSub.AddItem(
            L.T("Выключать при блокировке (Win + L)", "Turn off on lock (Win + L)", "锁屏时自动关闭 (Win + L)"),
            () => HardwareSettings.SmartBacklightOffOnLock = !offLock,
            @checked: offLock);

        bool offLowBat = HardwareSettings.SmartBacklightOffLowBattery;
        smartSub.AddItem(
            L.T("Выключать при заряде < 20% (батарея)", "Turn off below 20% battery", "电量低于 20% 时关闭"),
            () =>
            {
                HardwareSettings.SmartBacklightOffLowBattery = !offLowBat;
                smartService.SyncTimerState();
            },
            @checked: offLowBat);

        if (HardwareSettings.FnLockSupported != false)
        {
            menu.AddSeparator();
            bool fnLock = HardwareSettings.FnLockEnabled == true;
            menu.AddItem(
                L.T("Fn-Lock (F1–F12 вместо мультимедиа)", "Fn-Lock (standard F1–F12 keys)", "Fn 锁定（默认 F1–F12 功能键）"),
                async () => await ApplyFnLockAsync(!fnLock),
                @checked: fnLock,
                tooltip: L.T(
                    "Переключает верхний ряд клавиш между обычными F1–F12 и мультимедийными командами через BIOS.",
                    "Switches the top row between standard F1–F12 keys and media keys via BIOS.",
                    "通过 BIOS 切换顶部按键为标准 F1–F12 或多媒体功能键。"));
        }
    }

    private static void AddHeader(NativePopupMenu menu, string russian, string english, string chinese)
        => menu.AddItem(L.T(russian, english, chinese), null, enabled: false);

    private static void BuildScheduleItems(NativePopupMenu menu, BacklightScheduleService scheduleService)
    {
        menu.AddItem(
            L.T("Включено", "Enabled", "启用"),
            async () =>
            {
                HardwareSettings.BacklightScheduleEnabled = !HardwareSettings.BacklightScheduleEnabled;
                await scheduleService.SettingsChangedAsync();
            },
            @checked: HardwareSettings.BacklightScheduleEnabled);

        BuildHourSubMenu(
            menu.AddSubMenu(L.T("Включать в", "Turn on at", "开启时间")),
            HardwareSettings.BacklightOnHour,
            hour => HardwareSettings.BacklightOnHour = hour,
            scheduleService.SettingsChangedAsync);
        BuildHourSubMenu(
            menu.AddSubMenu(L.T("Выключать в", "Turn off at", "关闭时间")),
            HardwareSettings.BacklightOffHour,
            hour => HardwareSettings.BacklightOffHour = hour,
            scheduleService.SettingsChangedAsync);

        var levelSub = menu.AddSubMenu(L.T("Уровень по расписанию", "Scheduled level", "计划亮度"));
        var scheduleLevel = HardwareSettings.BacklightScheduleLevel;
        foreach (var (value, ru, en, zh) in Levels)
        {
            if (value == KeyboardBacklightLevel.Off)
                continue;

            levelSub.AddItem(
                L.T(ru, en, zh),
                async () =>
                {
                    HardwareSettings.BacklightScheduleLevel = value;
                    await scheduleService.SettingsChangedAsync();
                },
                @checked: scheduleLevel == value);
        }
    }

    private static void BuildHourSubMenu(
        NativePopupMenu menu, int current, Action<int> save, Func<Task> settingsChanged)
    {
        for (var hour = 0; hour < 24; hour++)
        {
            var value = hour;
            menu.AddItem(
                $"{hour:00}:00",
                async () =>
                {
                    save(value);
                    await settingsChanged();
                },
                @checked: hour == current);
        }
    }

    internal static Task ApplyLevelAsync(
        KeyboardBacklightLevel level, BacklightScheduleService scheduleService, SmartBacklightService smartService)
    {
        ushort hwSeconds = KeyboardBacklightController.ResolveHardwareTimeoutSeconds(
            HardwareSettings.KeyboardBacklightTimeout,
            HardwareSettings.SmartBacklightMouseWake);
        // Suppress WMI echo (0x2B1..0x2B3) during programmatic write so rapid toggles/hotkeys never double-toast.
        _suppressFirmwareFeedback?.Invoke(2500);
        return HardwareCommand.ApplyAsync(
            () => level == KeyboardBacklightLevel.Off
                ? PrivilegedHardware.TryRunBacklightTaskAsync(level)
                : PrivilegedHardware.TryRunBacklightStateTaskAsync(level, hwSeconds),
            "--set-keyboard-backlight",
            level.ToString(),
            L.T("Не удалось изменить подсветку клавиатуры.",
                "Could not change the keyboard backlight.",
                "无法更改键盘背光。"),
            () =>
            {
                HardwareSettings.KeyboardBacklight = level;
                if (level is KeyboardBacklightLevel.Low or KeyboardBacklightLevel.High)
                    HardwareSettings.SmartBacklightAlsLevel = level;
                else if (level == KeyboardBacklightLevel.Off)
                    HardwareSettings.SmartBacklightAlsEnabled = false;
                scheduleService.SetManualOverride();
                smartService.NotifyManualOverride(level);
                if (level == KeyboardBacklightLevel.Off)
                    smartService.NotifyAlsSettingsChanged();
                NotifyBacklightStateChanged();
            });
    }

    internal static async Task<bool> ApplyTimeoutAsync(ushort seconds)
    {
        bool applied = false;
        ushort hwSeconds = KeyboardBacklightController.ResolveHardwareTimeoutSeconds(
            seconds, HardwareSettings.SmartBacklightMouseWake);
        await HardwareCommand.ApplyAsync(
            () => PrivilegedHardware.TryRunBacklightTimeoutTaskAsync(hwSeconds),
            "--set-keyboard-backlight-timeout",
            hwSeconds.ToString(),
            L.T("Не удалось изменить таймаут подсветки клавиатуры.",
                "Could not change the keyboard backlight timeout.",
                "无法更改键盘背光超时时间。"),
            () =>
            {
                applied = true;
                HardwareSettings.KeyboardBacklightTimeout = seconds;
                HardwareSettings.SmartBacklightIdleSeconds = seconds;
            });
        return applied;
    }

    internal static async Task SyncHardwareTimeoutSilentlyAsync(int debounceMs = 0)
    {
        if (!HardwareCapabilities.Current.HasHonorWmi)
            return;

        long mySeq = Interlocked.Increment(ref _timeoutSyncSeq);
        if (debounceMs > 0)
        {
            await Task.Delay(debounceMs).ConfigureAwait(false);
            if (mySeq != Interlocked.Read(ref _timeoutSyncSeq))
                return;
            if (HardwareSettings.KeyboardBacklight == KeyboardBacklightLevel.Off)
                return;
        }

        ushort configured = HardwareSettings.KeyboardBacklightTimeout;
        ushort hwSeconds = KeyboardBacklightController.ResolveHardwareTimeoutSeconds(
            configured, HardwareSettings.SmartBacklightMouseWake);
        if (await PrivilegedHardware.TryRunBacklightTimeoutTaskAsync(hwSeconds, Elevation.Never).ConfigureAwait(false))
            HardwareSettings.KeyboardBacklightTimeout = configured;
    }

    private static Task ApplyFnLockAsync(bool standardFKeys)
        => HardwareCommand.ApplyAsync(
            () => PrivilegedHardware.TryRunFnLockTaskAsync(standardFKeys),
            "--set-fn-lock",
            standardFKeys.ToString(),
            L.T("Не удалось переключить Fn-Lock (возможно, не поддерживается моделью).",
                "Could not toggle Fn-Lock (may not be supported on this model).",
                "无法切换 Fn 锁定（此机型可能不支持）。"),
            () =>
            {
                HardwareSettings.FnLockEnabled = standardFKeys;
                HardwareSettings.FnLockSupported = true;
            });
}
