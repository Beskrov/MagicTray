namespace MagicTray;

internal static class BatteryProtectionMenu
{
    internal static void Build(NativePopupMenu menu, Action<string>? notify = null)
    {
        var currentMode = HardwareSettings.BatteryProtection ?? BatteryProtectionMode.Home;
        var chargeOnceReturn = HardwareSettings.ChargeOnceReturnMode;

        menu.AddItem(
            L.T("Отключено", "Disabled", "关闭"),
            async () => await ApplyModeAsync(BatteryProtectionMode.Disabled),
            @checked: currentMode == BatteryProtectionMode.Disabled && !chargeOnceReturn.HasValue,
            tooltip: L.T(
                "Разрешить обычную зарядку до 100 %.",
                "Allow normal charging to 100%.",
                "允许正常充电至 100%。"));
        menu.AddSeparator();
        menu.AddItem(
            L.T("Дом (до 70%)", "Home (up to 70%)", "居家 (上限 70%)"),
            async () => await ApplyModeAsync(BatteryProtectionMode.Home),
            @checked: currentMode == BatteryProtectionMode.Home && !chargeOnceReturn.HasValue,
            tooltip: L.T(
                "Зарядка останавливается на 70 %.",
                "Charging stops at 70%.",
                "充至 70% 停止充电。"));
        menu.AddItem(
            L.T("Офис (до 90%)", "Office (up to 90%)", "办公 (上限 90%)"),
            async () => await ApplyModeAsync(BatteryProtectionMode.Office),
            @checked: currentMode == BatteryProtectionMode.Office && !chargeOnceReturn.HasValue,
            tooltip: L.T(
                "Зарядка останавливается на 90 %.",
                "Charging stops at 90%.",
                "充至 90% 停止充电。"));
        menu.AddItem(
            L.T("Путешествия (до 100%)", "Travel (up to 100%)", "出行 (上限 100%)"),
            async () => await ApplyModeAsync(BatteryProtectionMode.Travel),
            @checked: currentMode == BatteryProtectionMode.Travel && !chargeOnceReturn.HasValue,
            tooltip: L.T(
                "Зарядка останавливается на 100 %.",
                "Charging stops at 100%.",
                "充至 100% 停止充电。"));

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

        var returnMode = currentMode is BatteryProtectionMode.Home or BatteryProtectionMode.Office
            ? currentMode
            : HardwareSettings.PreferredBatteryProtection ?? BatteryProtectionMode.Home;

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
        BatteryProtectionMode.Travel => L.T("Путешествия (95–100%)", "Travel (95–100%)", "出行 (95–100%)"),
        _ => L.T("Отключено", "Disabled", "关闭")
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
                afterApply?.Invoke();
            });
}
