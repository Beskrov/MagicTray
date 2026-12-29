namespace MagicTray;

internal readonly record struct HardwareSensorSnapshot(
    DateTime SampledAt,
    int? Fan1Rpm,
    int? Fan2Rpm,
    int? CpuTemperature,
    int? BatteryTemperature,
    int? KeyboardBacklightMode,
    int? ChargeStart,
    int? ChargeEnd,
    int? Fan1TargetRpm,
    int? Fan2TargetRpm,
    int? PerformanceMode,
    int? RamTemperature = null,
    int? FanPwmDutyPercent = null)
{
    internal bool IsFresh => DateTime.UtcNow - SampledAt < TimeSpan.FromSeconds(30);

    internal HardwareSensorSnapshot WithoutThermalReadings()
        => this with { CpuTemperature = null, BatteryTemperature = null, RamTemperature = null };

    internal string Serialize(string requestId)
        => string.Join('|', requestId, SampledAt.Ticks, Fan1Rpm, Fan2Rpm, CpuTemperature,
            BatteryTemperature, KeyboardBacklightMode, ChargeStart, ChargeEnd,
            Fan1TargetRpm, Fan2TargetRpm, PerformanceMode, RamTemperature, FanPwmDutyPercent);

    internal static bool TryParse(string? value, out HardwareSensorSnapshot snapshot)
    {
        snapshot = default;
        var parts = value?.Split('|');
        // Девять или двенадцать полей пишут прежние версии: фоновая задача может ещё указывать на старый файл.
        if (parts is not { Length: 9 or 12 or 14 } || !long.TryParse(parts[1], out var ticks))
            return false;

        var has12 = parts.Length >= 12;
        var has14 = parts.Length >= 14;
        snapshot = new HardwareSensorSnapshot(
            new DateTime(ticks, DateTimeKind.Utc),
            ParseNullable(parts[2]), ParseNullable(parts[3]), ParseNullable(parts[4]),
            ParseNullable(parts[5]), ParseNullable(parts[6]), ParseNullable(parts[7]),
            ParseNullable(parts[8]),
            has12 ? ParseNullable(parts[9]) : null,
            has12 ? ParseNullable(parts[10]) : null,
            has12 ? ParseNullable(parts[11]) : null,
            has14 ? ParseNullable(parts[12]) : null,
            has14 ? ParseNullable(parts[13]) : null);
        return true;
    }

    private static int? ParseNullable(string value)
        => int.TryParse(value, out var result) ? result : null;
}

internal static class HardwareSensorController
{
    private const ulong FanSpeedGetCommand = 0x00000802;
    private const ulong FanPwmDutyGetCommand = 0x00001704;
    private const ulong TemperatureGetCommand = 0x00000202;
    private const ulong KeyboardBacklightModeGetCommand = 0x00001306;
    private const ulong BatteryThresholdsGetCommand = 0x00001103;
    private const ulong PerformanceModeGetCommand = 0x00000E04;

    // EC обновляет обороты раз в секунду, и чтение посреди обновления даёт
    // порванное значение: на FMB-P попадались 12269, 26785, 53645 при ~2000
    // реальных (issue #8). Такое показываем как "?". Порог с запасом над полным
    // ШИМ, поэтому правдоподобные на вид разрывы вроде 5560 он пропускает.
    private const int FanPlausibleMaxRpm = 8000;

    // Значения 04 0E: 0 - умный, 1 - производительный, 3 - HUNTER.
    // HUNTER снят с MagicBook Pro 16 HUNTER 2024 (issue #7).
    private const int SmartMode = 0;
    private const int PerformanceMode = 1;
    private const int HunterMode = 3;
    private const int SilentPerformanceMode = 4;
    private const int CustomBiosMode = 5;

    internal static void ReadAndStore(string requestId)
    {
        HardwareSettings.SyncBiosCapabilityCacheForCurrentBios();
        using var session = new HonorWmiSession();
        if (!HardwareSettings.PowerModeMask.HasValue)
        {
            int? mask = BiosPowerModeController.ProbeSupportMask(session);
            if (mask.HasValue)
            {
                HardwareSettings.PowerModeMask = mask.Value;
                HardwareCapabilities.ResetCache();
            }
        }

        var backlightMode = ReadValue(session, KeyboardBacklightModeGetCommand, 1, "keyboard backlight mode");
        var (chargeStart, chargeEnd) = ReadBatteryThresholds(session);
        var (fan1, fan1Target) = ReadFan(session, 0);
        var (fan2, fan2Target) = ReadFan(session, 1);
        var performanceMode = ReadPerformanceMode(session);
        var snapshot = new HardwareSensorSnapshot(
            DateTime.UtcNow, fan1, fan2,
            ReadTemperature(session, 0x00), ReadTemperature(session, 0x0E),
            backlightMode, chargeStart, chargeEnd,
            fan1Target, fan2Target, performanceMode,
            ReadOptionalRamTemperature(session),
            ReadFanPwmDuty(session));
        HardwareSettings.SensorSnapshot = snapshot.Serialize(requestId);
        if (snapshot.CpuTemperature.HasValue)
            FanCoolingController.ReleaseResumeSafeHoldIfNeeded(snapshot.CpuTemperature, null);

        if (performanceMode is SmartMode or PerformanceMode or HunterMode or SilentPerformanceMode or CustomBiosMode)
        {
            bool isFiveMode = BiosPowerModeController.IsHonorWinFiveModeMask(HardwareSettings.PowerModeMask);
            BiosPowerModeController.SyncStateFromRawCode(performanceMode.Value, isFiveMode);
        }

        HardwareSettings.KeyboardBacklight = backlightMode switch
        {
            0x02 => KeyboardBacklightLevel.Off,
            0x03 => KeyboardBacklightLevel.Low,
            0x04 => KeyboardBacklightLevel.High,
            _ => HardwareSettings.KeyboardBacklight
        };
        HardwareSettings.BatteryProtection =
            BatteryProtectionController.FromThresholds(chargeStart, chargeEnd)
            ?? HardwareSettings.BatteryProtection;

        var fnLock = FnLockController.TryRead(session);
        if (fnLock.HasValue)
        {
            HardwareSettings.FnLockSupported = true;
            HardwareSettings.FnLockEnabled = fnLock.Value;
        }
        else if (!HardwareSettings.FnLockSupported.HasValue)
        {
            HardwareSettings.FnLockSupported = false;
        }

        if (!HardwareSettings.DustCleanSupported.HasValue || !HardwareSettings.CustomFanCurveSupported.HasValue)
        {
            var (dustSupported, curveSupported) = FanCoolingController.ProbeCapabilities(session);
            HardwareSettings.DustCleanSupported = dustSupported;
            HardwareSettings.CustomFanCurveSupported = curveSupported;
        }

        var lidPowerOn = LidPowerOnController.TryRead(session);
        if (lidPowerOn.HasValue)
        {
            HardwareSettings.LidPowerOnSupported = true;
            HardwareSettings.LidPowerOnEnabled = lidPowerOn.Value;
        }
        else if (!HardwareSettings.LidPowerOnSupported.HasValue)
        {
            HardwareSettings.LidPowerOnSupported = false;
        }

        var chargeTurbo = ChargeTurboController.TryRead(session);
        if (chargeTurbo.HasValue)
        {
            HardwareSettings.ChargeTurboSupported = true;
            HardwareSettings.ChargeTurboEnabled = chargeTurbo.Value;
        }
        else if (!HardwareSettings.ChargeTurboSupported.HasValue)
        {
            HardwareSettings.ChargeTurboSupported = false;
        }
    }

    // Ответ 02 08: байты 1-2 - фактические обороты, 3-4 - целевые, на которые выводит прошивка.
    private static (int? Actual, int? Target) ReadFan(HonorWmiSession session, byte index)
    {
        try
        {
            var output = session.Call(FanSpeedGetCommand | ((ulong)index << 16));
            int? actual = output.Length >= 3 ? output[1] | (output[2] << 8) : null;
            return (actual <= FanPlausibleMaxRpm ? actual : null,
                output.Length >= 5 ? output[3] | (output[4] << 8) : null);
        }
        catch (Exception exception)
        {
            AppLog.Error($"Could not read fan {index + 1} speed", exception);
            return (null, null);
        }
    }

    private static int? ReadPerformanceMode(HonorWmiSession session)
    {
        try
        {
            var output = session.Call(PerformanceModeGetCommand);
            return output.Length > 1 ? output[1] : null;
        }
        catch (HonorWmiCommandException)
        {
            // Модель без этой команды: отказ повторялся бы при каждом опросе датчиков.
            return null;
        }
        catch (Exception exception)
        {
            AppLog.Error("Could not read performance mode", exception);
            return null;
        }
    }

    private static int? ReadTemperature(HonorWmiSession session, byte zone)
    {
        try
        {
            var output = session.Call(TemperatureGetCommand | ((ulong)zone << 16));
            int? temp = output.Length >= 3 ? output[2] : null;
            return temp is >= 5 and <= 125 ? temp : null;
        }
        catch (Exception exception)
        {
            AppLog.Error($"Could not read temperature zone 0x{zone:X2}", exception);
            return null;
        }
    }

    internal static int? ParseRamTemperatureResponse(byte[]? output)
    {
        if (output is null || output.Length < 3)
            return null;
        int temp = output[2];
        return temp is >= 5 and <= 125 ? temp : null;
    }

    internal static int? ParseFanPwmDutyResponse(byte[]? output)
    {
        if (output is null || output.Length < 2)
            return null;
        int duty = output[1];
        return duty is >= 0 and <= 100 ? duty : null;
    }

    private static int? ReadOptionalRamTemperature(HonorWmiSession session)
    {
        if (HardwareSettings.RamTempSupported == false)
            return null;
        try
        {
            var output = session.Call(TemperatureGetCommand | (0x0BUL << 16), silentOnRejected: true);
            int? temp = ParseRamTemperatureResponse(output);
            if (temp.HasValue)
            {
                HardwareSettings.RamTempSupported = true;
                return temp;
            }
            return null;
        }
        catch (HonorWmiCommandException)
        {
            HardwareSettings.RamTempSupported = false;
            return null;
        }
        catch
        {
            return null;
        }
    }

    private static int? ReadFanPwmDuty(HonorWmiSession session)
    {
        if (HardwareSettings.FanPwmSupported == false)
            return null;
        try
        {
            var output = session.Call(FanPwmDutyGetCommand, silentOnRejected: true);
            int? duty = ParseFanPwmDutyResponse(output);
            if (duty.HasValue)
            {
                HardwareSettings.FanPwmSupported = true;
                return duty;
            }
            return null;
        }
        catch (HonorWmiCommandException)
        {
            HardwareSettings.FanPwmSupported = false;
            return null;
        }
        catch
        {
            return null;
        }
    }

    // Both charge thresholds come back in a single response, so read them together.
    private static (int? Start, int? End) ReadBatteryThresholds(HonorWmiSession session)
    {
        try
        {
            var output = session.Call(BatteryThresholdsGetCommand);
            var start = output.Length > 1 ? (int?)output[1] : null;
            var end = output.Length > 2 ? (int?)output[2] : null;
            return (start, end);
        }
        catch (Exception exception)
        {
            AppLog.Error("Could not read battery charge thresholds", exception);
            return (null, null);
        }
    }

    private static int? ReadValue(HonorWmiSession session, ulong command, int offset, string name)
    {
        try
        {
            var output = session.Call(command);
            return output.Length > offset ? output[offset] : null;
        }
        catch (Exception exception)
        {
            AppLog.Error($"Could not read {name}", exception);
            return null;
        }
    }
}
