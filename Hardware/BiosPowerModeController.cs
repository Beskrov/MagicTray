namespace MagicTray;

internal enum HonorBiosPowerMode
{
    Smart = 0,
    Performance = 1,
    SilentPerformance = 2,
    Hunter = 3,
    UltimateHunter = 4,
    Custom = 5
}

/// <summary>
/// Единый контроллер режимов питания HONOR BIOS WMI:
/// - 0x1004: битовая маска поддерживаемых режимов (0x0B = 3 режима HUNTER; 0x1F = 5 режимов HONOR Win);
/// - 0x0E04: чтение текущего кода режима;
/// - 0x0F04: установка кода режима.
/// </summary>
internal static class BiosPowerModeController
{
    internal const ulong ProbeSupportCommand = 0x00001004;
    internal const ulong GetModeCommand = 0x00000E04;
    internal const ulong SetModeCommand = 0x00000F04;
    private static long _suppressFnPEventUntilTick;

    internal static void SuppressFnPEventWindow(int durationMs = 800)
    {
        long until = Environment.TickCount64 + Math.Max(0, durationMs);
        Interlocked.Exchange(ref _suppressFnPEventUntilTick, until);
    }

    internal static bool IsFnPEventSuppressed()
        => Environment.TickCount64 < Interlocked.Read(ref _suppressFnPEventUntilTick);

    internal static readonly HonorBiosPowerMode[] FiveModeOrder =
    [
        HonorBiosPowerMode.Smart,
        HonorBiosPowerMode.SilentPerformance,
        HonorBiosPowerMode.Hunter,
        HonorBiosPowerMode.UltimateHunter,
        HonorBiosPowerMode.Custom
    ];

    internal static bool IsHonorWinFiveModeMask(int? mask)
        => mask is { } m && (m & 0x1F) == 0x1F;

    internal static byte ToRawCode(HonorBiosPowerMode mode, bool isFiveMode)
    {
        if (isFiveMode)
        {
            return mode switch
            {
                HonorBiosPowerMode.Smart => 0,
                HonorBiosPowerMode.Performance or HonorBiosPowerMode.Hunter => 1,
                HonorBiosPowerMode.SilentPerformance => 4,
                HonorBiosPowerMode.UltimateHunter => 3,
                HonorBiosPowerMode.Custom => 5,
                _ => 0
            };
        }

        return mode switch
        {
            HonorBiosPowerMode.Smart => 0,
            HonorBiosPowerMode.Performance or HonorBiosPowerMode.SilentPerformance => 1,
            HonorBiosPowerMode.Hunter or HonorBiosPowerMode.UltimateHunter or HonorBiosPowerMode.Custom => 3,
            _ => 0
        };
    }

    internal static HonorBiosPowerMode FromRawCode(int rawCode, bool isFiveMode)
    {
        if (isFiveMode)
        {
            return rawCode switch
            {
                0 => HonorBiosPowerMode.Smart,
                1 => HonorBiosPowerMode.Hunter,
                3 => HonorBiosPowerMode.UltimateHunter,
                4 => HonorBiosPowerMode.SilentPerformance,
                5 => HonorBiosPowerMode.Custom,
                _ => HonorBiosPowerMode.Smart
            };
        }

        return rawCode switch
        {
            0 => HonorBiosPowerMode.Smart,
            1 => HonorBiosPowerMode.Performance,
            3 => HonorBiosPowerMode.Hunter,
            _ => HonorBiosPowerMode.Smart
        };
    }

    internal static bool IsHighPowerMode(HonorBiosPowerMode mode)
        => mode is HonorBiosPowerMode.Hunter or HonorBiosPowerMode.UltimateHunter or HonorBiosPowerMode.Custom;

    internal static string GetDisplayName(HonorBiosPowerMode mode) => mode switch
    {
        HonorBiosPowerMode.Smart => L.T("Умный (Smart)", "Smart", "智能模式"),
        HonorBiosPowerMode.Performance => L.T("Производительный", "Performance", "高性能模式"),
        HonorBiosPowerMode.SilentPerformance => L.T("Тихий производительный", "Silent Performance", "高能静音模式"),
        HonorBiosPowerMode.Hunter => "HUNTER",
        HonorBiosPowerMode.UltimateHunter => L.T("Ультра-HUNTER", "Ultimate HUNTER", "狂战尊享模式"),
        HonorBiosPowerMode.Custom => L.T("Свой (BIOS)", "Custom (BIOS)", "自定义 (BIOS)"),
        _ => L.T("Умный (Smart)", "Smart", "智能模式")
    };

    internal static string GetShortLabel(HonorBiosPowerMode mode) => mode switch
    {
        HonorBiosPowerMode.Smart => L.T("Умный", "Smart", "智能"),
        HonorBiosPowerMode.Performance => L.T("Произв.", "Perf", "高性能"),
        HonorBiosPowerMode.SilentPerformance => L.T("Тихий произв.", "Silent Perf", "高能静音"),
        HonorBiosPowerMode.Hunter => "HUNTER",
        HonorBiosPowerMode.UltimateHunter => L.T("Ультра", "Ultimate", "狂战"),
        HonorBiosPowerMode.Custom => L.T("Свой", "Custom", "自定义"),
        _ => L.T("Умный", "Smart", "智能")
    };

    internal static int? ProbeSupportMask(HonorWmiSession session)
    {
        try
        {
            var output = session.Call(ProbeSupportCommand, silentOnRejected: true);
            if (output.Length > 1 && output[0] == 0)
                return output[1];
        }
        catch (HonorWmiCommandException)
        {
            // Команда 0x1004 не поддерживается на 3-режимных BIOS (ошибка firmware код 1):
            // запоминаем 0 в реестре, чтобы больше не спамить WMI каждые 5 секунд.
            return 0;
        }
        catch
        {
        }
        return null;
    }

    internal static int? TryReadRawMode()
    {
        try
        {
            using var session = new HonorWmiSession();
            var output = session.Call(GetModeCommand, silentOnRejected: true);
            if (output.Length > 1 && output[0] == 0)
                return output[1];
        }
        catch { }
        return null;
    }

    internal static void RevertToActualOrSmartMode(bool isFiveMode)
    {
        int raw = TryReadRawMode() ?? 0;
        SyncStateFromRawCode(raw, isFiveMode);
    }

    internal static HonorBiosPowerMode GetCurrentMode(bool isFiveMode)
    {
        if (HardwareSettings.ActiveBiosPowerModeCode is { } code)
            return FromRawCode(code, isFiveMode);
        if (HardwareSettings.HunterModeActive)
            return isFiveMode ? HonorBiosPowerMode.UltimateHunter : HonorBiosPowerMode.Hunter;
        if (HardwareSettings.PerformanceModeActive)
            return HonorBiosPowerMode.Performance;
        return HonorBiosPowerMode.Smart;
    }

    internal static void SyncStateFromRawCode(int rawCode, bool isFiveMode)
    {
        var resolved = FromRawCode(rawCode, isFiveMode);
        HardwareSettings.ActiveBiosPowerModeCode = rawCode;
        HardwareSettings.HunterModeActive = IsHighPowerMode(resolved);
        HardwareSettings.PerformanceModeActive = resolved is HonorBiosPowerMode.Performance or HonorBiosPowerMode.SilentPerformance;
        HardwareSettings.PowerUnlock = resolved != HonorBiosPowerMode.Smart;
    }

    internal static void SetRawMode(byte rawCode)
    {
        if (rawCode != 0 && !PerformanceModePolicy.CanEnable(out var reason))
            throw new InvalidOperationException(reason);

        using var session = new HonorWmiSession();
        if (!HardwareSettings.PowerModeMask.HasValue)
        {
            int? mask = ProbeSupportMask(session);
            if (mask.HasValue)
                HardwareSettings.PowerModeMask = mask.Value;
        }
        SuppressFnPEventWindow(800);

        ulong command = SetModeCommand | ((ulong)rawCode << 16);
        session.Call(command);

        bool isFiveMode = IsHonorWinFiveModeMask(HardwareSettings.PowerModeMask);
        SyncStateFromRawCode(rawCode, isFiveMode);
    }

    internal static bool TrySetRawMode(byte rawCode)
    {
        try
        {
            SetRawMode(rawCode);
            return true;
        }
        catch
        {
            return false;
        }
    }
}
