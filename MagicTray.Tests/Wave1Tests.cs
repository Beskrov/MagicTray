using Xunit;

namespace MagicTray.Tests;

public class Wave1Tests
{
    [Fact]
    public void CalculateChargeEtaMinutes_ComputesExpectedTimeToTargetLimit()
    {
        // 75 Wh батарея, сейчас 45 Wh (60%), цель 80% (60 Wh), зарядка +30 W -> нужно 15 Wh = 30 мин.
        Assert.Equal(30, ExtendedTools.BatteryHealthReader.CalculateChargeEtaMinutes(45_000, 75_000, 30_000, 80));

        // Уже выше порога (70% при лимите 70%) -> null.
        Assert.Null(ExtendedTools.BatteryHealthReader.CalculateChargeEtaMinutes(52_500, 75_000, 20_000, 70));

        // Разряд или ток почти 0 -> null.
        Assert.Null(ExtendedTools.BatteryHealthReader.CalculateChargeEtaMinutes(30_000, 75_000, -15_000, 100));
        Assert.Null(ExtendedTools.BatteryHealthReader.CalculateChargeEtaMinutes(30_000, 75_000, 200, 100));
    }

    [Fact]
    public void EvaluateChargeOnce_CalibrationHoldAndUnplugSemantics()
    {
        var t0 = new DateTime(2026, 12, 8, 10, 0, 0, DateTimeKind.Utc);

        // Включили на 15% от батареи до подключения кабеля -> НЕ отменяем.
        Assert.Equal(
            BatteryProtectionService.ChargeOnceDecision.Wait,
            BatteryProtectionService.EvaluateChargeOnce(onAc: false, batteryPercent: 15, isCharging: false, seenAc: false, fullReachedUtc: null, nowUtc: t0));

        // Подключили зарядку на 15% -> фиксируем факт подключения AC.
        Assert.Equal(
            BatteryProtectionService.ChargeOnceDecision.MarkSeenAc,
            BatteryProtectionService.EvaluateChargeOnce(onAc: true, batteryPercent: 15, isCharging: true, seenAc: false, fullReachedUtc: null, nowUtc: t0));

        // Идёт зарядка на 99% (ток ещё идёт) -> ждём 100% или окончания тока.
        Assert.Equal(
            BatteryProtectionService.ChargeOnceDecision.Wait,
            BatteryProtectionService.EvaluateChargeOnce(onAc: true, batteryPercent: 99, isCharging: true, seenAc: true, fullReachedUtc: null, nowUtc: t0));

        // Достигли 100% от сети -> запускаем 25-минутную выдержку калибровки.
        Assert.Equal(
            BatteryProtectionService.ChargeOnceDecision.StartCalibrationHold,
            BatteryProtectionService.EvaluateChargeOnce(onAc: true, batteryPercent: 100, isCharging: true, seenAc: true, fullReachedUtc: null, nowUtc: t0));

        // Либо 99% с уже прекратившимся зарядным током -> тоже запускаем выдержку.
        Assert.Equal(
            BatteryProtectionService.ChargeOnceDecision.StartCalibrationHold,
            BatteryProtectionService.EvaluateChargeOnce(onAc: true, batteryPercent: 99, isCharging: false, seenAc: true, fullReachedUtc: null, nowUtc: t0));

        // Через 24 минуты на 100% от сети -> продолжаем выдержку.
        Assert.Equal(
            BatteryProtectionService.ChargeOnceDecision.Wait,
            BatteryProtectionService.EvaluateChargeOnce(onAc: true, batteryPercent: 100, isCharging: false, seenAc: true, fullReachedUtc: t0, nowUtc: t0.AddMinutes(24)));

        // Через 25 минут на 100% от сети -> возвращаем прежний лимит.
        Assert.Equal(
            BatteryProtectionService.ChargeOnceDecision.RestoreLimit,
            BatteryProtectionService.EvaluateChargeOnce(onAc: true, batteryPercent: 100, isCharging: false, seenAc: true, fullReachedUtc: t0, nowUtc: t0.AddMinutes(25)));

        // Отключили кабель после подключения AC (на 85% или после 100%) -> сразу возвращаем лимит.
        Assert.Equal(
            BatteryProtectionService.ChargeOnceDecision.RestoreLimit,
            BatteryProtectionService.EvaluateChargeOnce(onAc: false, batteryPercent: 85, isCharging: false, seenAc: true, fullReachedUtc: null, nowUtc: t0.AddMinutes(5)));
        Assert.Equal(
            BatteryProtectionService.ChargeOnceDecision.RestoreLimit,
            BatteryProtectionService.EvaluateChargeOnce(onAc: false, batteryPercent: 100, isCharging: false, seenAc: true, fullReachedUtc: t0, nowUtc: t0.AddMinutes(5)));
    }

    [Fact]
    public void KeepAwake_FormatDuration_ReturnsNonEmptyStrings()
    {
        Assert.Contains("30", KeepAwakeService.FormatDuration(TimeSpan.FromMinutes(30)));
        Assert.Contains("2", KeepAwakeService.FormatDuration(TimeSpan.FromHours(2)));
        Assert.Contains("1", KeepAwakeService.FormatDuration(TimeSpan.FromMinutes(90)));
        Assert.Contains("30", KeepAwakeService.FormatDuration(TimeSpan.FromMinutes(90)));
    }

    [Fact]
    public void KeepAwake_SleepTimer_BlocksSleepUntilExpiry_WarnsAtOneMinute_ThenSuspendsOnce()
    {
        var now = new DateTime(2026, 12, 5, 14, 0, 0, DateTimeKind.Utc);
        var notifications = new List<string>();
        var execStates = new List<uint>();
        int suspendCount = 0;

        using var svc = new KeepAwakeService(
            notify: msg => notifications.Add(msg),
            utcNow: () => now,
            setExecutionState: flags => execStates.Add(flags),
            suspendAction: () => suspendCount++,
            isOtherSystemHoldActive: () => false);

        svc.Start(TimeSpan.FromMinutes(10));
        Assert.True(svc.IsActive);
        Assert.Equal(TimeSpan.FromMinutes(10), svc.SelectedDuration);
        Assert.Contains(KeepAwakeService.EsContinuous | KeepAwakeService.EsSystemRequired, execStates);
        Assert.Equal(0, suspendCount);

        // За 5 минут до конца: сон ещё заблокирован, предупреждение не отправлено, уход в сон не вызван.
        now = now.AddMinutes(5);
        svc.CheckTick();
        Assert.True(svc.IsActive);
        Assert.Equal(0, suspendCount);
        int notifyAfter5Min = notifications.Count;

        // Остаётся <= 1 минуты: отправляется предупреждение ровно один раз.
        now = now.AddMinutes(4).AddSeconds(20);
        svc.CheckTick();
        Assert.True(svc.IsActive);
        Assert.Equal(notifyAfter5Min + 1, notifications.Count);
        Assert.Equal(0, suspendCount);

        now = now.AddSeconds(10);
        svc.CheckTick();
        Assert.Equal(notifyAfter5Min + 1, notifications.Count);

        // Время вышло: блокировка снята (ES_CONTINUOUS), сон вызван ровно один раз.
        now = now.AddMinutes(1);
        svc.CheckTick();
        Assert.False(svc.IsActive);
        Assert.Equal(1, suspendCount);
        Assert.Equal(KeepAwakeService.EsContinuous, execStates[^1]);

        // Повторный тик не вызывает повторный сон.
        svc.CheckTick();
        Assert.Equal(1, suspendCount);
    }

    [Fact]
    public void KeepAwake_CancelOnResume_PreventsStaleSleepAfterManualSuspend()
    {
        var now = new DateTime(2026, 12, 5, 14, 0, 0, DateTimeKind.Utc);
        int suspendCount = 0;
        var execStates = new List<uint>();

        using var svc = new KeepAwakeService(
            notify: _ => { },
            utcNow: () => now,
            setExecutionState: flags => execStates.Add(flags),
            suspendAction: () => suspendCount++,
            isOtherSystemHoldActive: () => false);

        svc.Start(TimeSpan.FromMinutes(30));
        Assert.True(svc.IsActive);

        // Пользователь вручную усыпил и разбудил ноутбук спустя 2 часа.
        now = now.AddHours(2);
        svc.CancelOnResume();
        Assert.False(svc.IsActive);
        Assert.Null(svc.SelectedDuration);
        Assert.Equal(0, suspendCount);

        svc.CheckTick();
        Assert.Equal(0, suspendCount);
    }

    [Fact]
    public void KeepAwake_TryBuildCustomDuration_ValidatesBounds()
    {
        Assert.False(KeepAwakeService.TryBuildCustomDuration(0, 0, out _));
        Assert.False(KeepAwakeService.TryBuildCustomDuration(-1, 10, out _));
        Assert.False(KeepAwakeService.TryBuildCustomDuration(24, 0, out _));
        Assert.False(KeepAwakeService.TryBuildCustomDuration(1, 60, out _));

        Assert.True(KeepAwakeService.TryBuildCustomDuration(0, 1, out var oneMin));
        Assert.Equal(TimeSpan.FromMinutes(1), oneMin);

        Assert.True(KeepAwakeService.TryBuildCustomDuration(2, 45, out var custom));
        Assert.Equal(new TimeSpan(2, 45, 0), custom);
    }

    [Fact]
    public void SettingsBackup_SerializeAndDeserialize_RoundTrips()
    {
        var dto = new SettingsBackupService.SettingsBackupDto
        {
            AppVersion = "1.13.5",
            RegistryValues =
            {
                ["CpuTurboMode"] = new() { Kind = "DWord", Value = "1" },
                ["BatteryProtectionMode"] = new() { Kind = "String", Value = "Home" }
            },
            CustomHotkeysJson = "[{\"ActionId\":\"turbo_toggle\"}]",
            CustomColorProfiles = ["notebookcheck.icm"]
        };

        string json = SettingsBackupService.SerializeBackup(dto);
        var restored = SettingsBackupService.DeserializeBackup(json);

        Assert.NotNull(restored);
        Assert.Equal(1, restored!.FormatVersion);
        Assert.Equal("1", restored.RegistryValues["CpuTurboMode"].Value);
        Assert.Equal("Home", restored.RegistryValues["BatteryProtectionMode"].Value);
        Assert.Equal("[{\"ActionId\":\"turbo_toggle\"}]", restored.CustomHotkeysJson);
        Assert.Single(restored.CustomColorProfiles, "notebookcheck.icm");
    }
}
