namespace MagicTray;

internal static class PowerUnlockMenu
{
    internal static bool IsPerformanceMenuChecked(bool performanceActive, bool hunterActive)
        => performanceActive && !hunterActive;

    internal static void Build(NativePopupMenu menu, Action modeChanged, Action<string>? notify = null)
    {
        bool isHuawei = HardwareCapabilities.Current.IsHuaweiDevice;
        menu.AddItem(
            L.T("Производительный режим", "Performance mode", "高性能模式"),
            async () => await ApplyModeAsync(modeChanged, notify),
            @checked: IsPerformanceMenuChecked(HardwareSettings.PerformanceModeActive, HardwareSettings.HunterModeActive),
            tooltip: isHuawei
                ? L.T(
                    "Галочка: производительный режим. Без галочки: сбалансированный режим. Также доступно через Fn+P.",
                    "Checked: performance mode. Unchecked: balanced mode. Fn+P also switches modes.",
                    "勾选：高性能模式。取消勾选：平衡模式。也可用 Fn+P 切换。")
                : L.T(
                    "Галочка: производительный режим. Без галочки: умный режим (при активном HUNTER переключает в производительный). Также доступно через Fn+P.",
                    "Checked: performance mode. Unchecked: smart mode (switches from HUNTER to performance). Fn+P also switches modes.",
                    "勾选：高性能模式。取消勾选：智能模式（开启 HUNTER 时将切回高性能模式）。也可用 Fn+P 切换。"));
    }

    internal static Task ApplyModeAsync(Action modeChanged, Action<string>? notify = null)
    {
        bool switchingFromHunter = HardwareSettings.HunterModeActive;
        bool target = switchingFromHunter || !HardwareSettings.PerformanceModeActive;
        if (target && !PerformanceModePolicy.CanEnable(out var reason))
        {
            MessageBox.Show(reason, "MagicTray", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return Task.CompletedTask;
        }

        return HardwareCommand.ApplyAsync(
            () => PrivilegedHardware.TryRunPowerUnlockTaskAsync(target),
            "--set-power-unlock",
            target.ToString(),
            L.T("Не удалось изменить режим производительности.",
                "Could not change performance mode.",
                "无法切换性能模式。"),
            () =>
            {
                bool isFiveMode = BiosPowerModeController.IsHonorWinFiveModeMask(HardwareSettings.PowerModeMask);
                var appliedMode = target ? HonorBiosPowerMode.Performance : HonorBiosPowerMode.Smart;
                byte rawCode = target ? BiosPowerModeController.ToRawCode(appliedMode, isFiveMode) : (byte)0;
                BiosPowerModeController.SyncStateFromRawCode(rawCode, isFiveMode);
                modeChanged();
                notify?.Invoke(L.T(
                    $"Режим BIOS: {BiosPowerModeController.GetDisplayName(appliedMode)}.",
                    $"BIOS mode: {BiosPowerModeController.GetDisplayName(appliedMode)}.",
                    $"BIOS 模式：{BiosPowerModeController.GetDisplayName(appliedMode)}。"));
            });
    }
}