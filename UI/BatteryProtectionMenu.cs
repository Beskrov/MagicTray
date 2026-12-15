namespace MagicTray;

internal static class BatteryProtectionMenu
{
    internal static event Action? ProtectionStateChanged;

    internal static void NotifyProtectionStateChanged() => ProtectionStateChanged?.Invoke();

    internal static void Build(NativePopupMenu menu, Action<string>? notify = null)
    {
        var currentMode = HardwareSettings.BatteryProtection ?? BatteryProtectionMode.Home;
        var chargeOnceReturn = HardwareSettings.ChargeOnceReturnMode;

        menu.AddItem(
            L.T("Выкл (100%)", "Off (100%)", "关闭 (100%)"),
            async () => await ApplyModeAsync(BatteryProtectionMode.Disabled),
            @checked: currentMode == BatteryProtectionMode.Disabled && !chargeOnceReturn.HasValue,
            tooltip: L.T(
                "Отключает аппаратный порог зарядки BIOS (0–100%, обычная зарядка до 100%).",
                "Disables BIOS charge limit (0–100%, standard 100% charging).",
                "关闭 BIOS 硬件充电上限（0–100%，恢复常规充满）。"));
        menu.AddSeparator();
        menu.AddItem(
            L.T("Дом (40–70%)", "Home (40–70%)", "居家 (40–70%)"),
            async () => await ApplyModeAsync(BatteryProtectionMode.Home),
            @checked: currentMode == BatteryProtectionMode.Home && !chargeOnceReturn.HasValue,
            tooltip: L.T(
                "Подзаряжает ниже 40% и останавливается на 70%.",
                "Recharges below 40% and stops at 70%.",
                "低于 40% 开始充电并在 70% 停止。"));
        menu.AddItem(
            L.T("Офис (70–90%)", "Office (70–90%)", "办公 (70–90%)"),
            async () => await ApplyModeAsync(BatteryProtectionMode.Office),
            @checked: currentMode == BatteryProtectionMode.Office && !chargeOnceReturn.HasValue,
            tooltip: L.T(
                "Подзаряжает ниже 70% и останавливается на 90%.",
                "Recharges below 70% and stops at 90%.",
                "低于 70% 开始充电并在 90% 停止。"));
        menu.AddItem(
            L.T("Дорога (95–100%)", "Travel (95–100%)", "差旅 (95–100%)"),
            async () => await ApplyModeAsync(BatteryProtectionMode.Travel),
            @checked: currentMode == BatteryProtectionMode.Travel && !chargeOnceReturn.HasValue,
            tooltip: L.T(
                "Подзаряжает при падении ниже 95% и заряжает до 100% — полный заряд в дорогу с защитой от микроподзарядок.",
                "Starts charging below 95% and fills to 100% for travel while minimizing trickle cycles.",
                "电量低于 95% 时开始并充至 100%，减少微小循环的同时确保出行满电。"));

        if (chargeOnceReturn.HasValue || currentMode is BatteryProtectionMode.Home or BatteryProtectionMode.Office)
        {
            menu.AddSeparator();
            menu.AddItem(
                L.T("Зарядить до 100% один раз", "Charge to 100% once", "单次充满至 100%"),
                async () => await ToggleChargeOnceAsync(currentMode, chargeOnceReturn, notify),
                @checked: chargeOnceReturn.HasValue,
                tooltip: L.T(
                    "Временно снимает лимит до 100%, держит 25 мин от сети для калибровки контроллера батареи и сам возвращает прежний порог (либо сразу при отключении кабеля).",
                    "Temporarily lifts the charge limit to 100%, holds 25 min on AC to calibrate the battery controller, then restores your previous limit (or immediately when unplugged).",
                    "临时解除限制充至 100%，满电后插电保持 25 分钟以校准电池控制器，随后自动恢复原限制（拔掉电源时立即恢复）。"));
        }
    }

    internal static Task ToggleChargeOnceAsync(
        BatteryProtectionMode currentMode,
        BatteryProtectionMode? activeReturnMode,
        Action<string>? notify)
    {
        if (activeReturnMode.HasValue)
        {
            var restore = activeReturnMode.Value;
            return ApplyModeAsync(restore, () =>
                notify?.Invoke(L.T(
                    $"Разовая зарядка отменена. Возвращён режим: {ModeName(restore)}.",
                    $"One-time full charge cancelled. Restored: {ModeName(restore)}.",
                    $"已取消单次充满，已恢复模式：{ModeName(restore)}。")));
        }

        if (currentMode is BatteryProtectionMode.Disabled or BatteryProtectionMode.Travel)
        {
            notify?.Invoke(L.T(
                "Сейчас уже включена зарядка до 100% (разовая калибровка нужна только в режимах «Дом» или «Офис»).",
                "Charging to 100% is already enabled (one-time 100% charge applies to Home or Office limit modes).",
                "当前已允许充至 100%（单次充满仅在居家或办公限制模式下使用）。"));
            return Task.CompletedTask;
        }

        var returnMode = currentMode;

        return HardwareCommand.ApplyAsync(
            () => PrivilegedHardware.TryRunBatteryTaskAsync(BatteryProtectionMode.Disabled),
            "--set-battery-mode",
            BatteryProtectionMode.Disabled.ToString(),
            L.T("Не удалось включить разовую зарядку до 100%.",
                "Could not enable one-time full charge.",
                "无法开启单次充满至 100%。"),
            () =>
            {
                bool onAcNow = SystemInformation.PowerStatus.PowerLineStatus == PowerLineStatus.Online;
                HardwareSettings.ChargeOnceReturnMode = returnMode;
                HardwareSettings.ChargeOnceSeenAc = onAcNow;
                HardwareSettings.ChargeOnceFullReachedUtc = null;
                HardwareSettings.BatteryProtection = BatteryProtectionMode.Disabled;
                HardwareSettings.PreferredBatteryProtection = BatteryProtectionMode.Disabled;
                NotifyProtectionStateChanged();
                notify?.Invoke(L.T(
                    $"Зарядка до 100% включена на один раз (после 100% подержим 25 мин от сети для калибровки батареи). Затем вернётся: {ModeName(returnMode)}.",
                    $"Charging to 100% once (will hold 25 min on AC at 100% to calibrate the battery). Then restores: {ModeName(returnMode)}.",
                    $"已开启单次充满至 100%（充至 100% 后将保持插电 25 分钟以校准电池），完成后恢复：{ModeName(returnMode)}。"));
            });
    }

    internal static string ModeName(BatteryProtectionMode mode) => mode switch
    {
        BatteryProtectionMode.Home => L.T("Дом (40–70%)", "Home (40–70%)", "居家 (40–70%)"),
        BatteryProtectionMode.Office => L.T("Офис (70–90%)", "Office (70–90%)", "办公 (70–90%)"),
        BatteryProtectionMode.Travel => L.T("Дорога (95–100%)", "Travel (95–100%)", "差旅 (95–100%)"),
        _ => L.T("Выкл (100%)", "Off (100%)", "关闭 (100%)")
    };

    internal static Task ApplyModeAsync(BatteryProtectionMode mode, Action? afterApply = null)
        => HardwareCommand.ApplyAsync(
            () => PrivilegedHardware.TryRunBatteryTaskAsync(mode),
            "--set-battery-mode",
            mode.ToString(),
            L.T("Не удалось запустить настройку батареи.",
                "Could not start battery configuration.",
                "无法启动电池设置。"),
            () =>
            {
                HardwareSettings.ChargeOnceReturnMode = null;
                HardwareSettings.BatteryProtection = mode;
                // Выбор человека нужен и после пробуждения: опрос датчиков
                // перепишет BatteryProtection тем, что осталось в EC.
                HardwareSettings.PreferredBatteryProtection = mode;
                NotifyProtectionStateChanged();
                afterApply?.Invoke();
            });
}
