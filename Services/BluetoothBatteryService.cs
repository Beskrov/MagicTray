// Copyright (c) MagicTray Contributors. Licensed under GPL-3.0.

using System.Runtime.InteropServices;

namespace MagicTray;

internal enum BluetoothDeviceKind
{
    Generic = 0,
    Headphones = 1,
    Mouse = 2,
    Keyboard = 3,
    Gamepad = 4
}

internal enum WirelessDeviceTransport
{
    Bluetooth = 0,
    UsbHidPlusPlus = 1,
    UsbHidBattery = 2,
    XInput = 3
}

internal enum PeripheralBrand
{
    Unknown = 0,
    Logitech = 1,
    Razer = 2,
    Sony = 3,
    Apple = 4,
    Samsung = 5,
    SteelSeries = 6,
    HyperX = 7,
    AsusRog = 8,
    Microsoft = 9,
    Honor = 10,
    Huawei = 11
}

internal sealed record BluetoothBatteryDevice(
    string DeviceInstanceId,
    string Name,
    int BatteryPercent,
    BluetoothDeviceKind Kind = BluetoothDeviceKind.Generic,
    bool IsCharging = false,
    WirelessDeviceTransport Transport = WirelessDeviceTransport.Bluetooth,
    PeripheralBrand Brand = PeripheralBrand.Unknown);

/// <summary>
/// Passive Bluetooth battery monitor using CfgMgr32 DEVPKEY_Bluetooth_Battery.
/// Zero UAC, zero dGPU wake, rare 5-minute poll restricted to the active console session.
/// </summary>
internal sealed class BluetoothBatteryService : IMagicTrayModule
{
    private const int PollIntervalMs = 300_000;
    private const int LowBatteryThresholdPercent = 20;
    private const int RearmBatteryThresholdPercent = 25;
    private static readonly TimeSpan LowBatteryCooldown = TimeSpan.FromMinutes(60);

    private const uint CmGetIdListFilterEnumerator = 0x00000001;
    private const uint CmGetIdListFilterPresent = 0x00000100;
    private const uint CmLocateDevNodeNormal = 0x00000000;
    private const uint DnStarted = 0x00000008;
    private const uint DevPropTypeByte = 0x00000003;
    private const uint DevPropTypeBoolean = 0x00000011;
    private const uint DevPropTypeString = 0x00000012;

    private static readonly DEVPROPKEY PkeyBluetoothBattery = new(new Guid("104EA319-6EE2-4701-BD47-8DDBF425BBE5"), 2);
    private static readonly DEVPROPKEY PkeyDeviceIsConnected = new(new Guid("83DA6326-97A6-4088-9453-A1923F573B29"), 15);
    private static readonly DEVPROPKEY PkeyDeviceFriendlyName = new(new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0"), 14);
    private static readonly DEVPROPKEY PkeyDeviceClass = new(new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0"), 9);
    private static readonly DEVPROPKEY PkeyName = new(new Guid("B725F130-47EF-101A-A5F1-02608C9EEBAC"), 10);

    private static readonly string[] ProfileSuffixes =
    [
        " Hands-Free AG Audio",
        " Hands-Free AG",
        " Hands-Free Audio",
        " Hands-Free",
        " Avrcp Transport",
        " AG Audio"
    ];

    private static readonly string[] BtAudioServiceGuidPrefixes =
    [
        "{0000111e-",
        "{0000110b-",
        "{00001108-",
        "{0000110c-",
        "{0000110e-"
    ];

    private static readonly string[] GamepadKeywords =
    [
        "gamepad", "controller", "xbox", "dualsense", "dualshock", "8bitdo", "joy-con", "геймпад"
    ];

    private static readonly string[] MouseKeywords =
    [
        "mouse", "mx master", "mx anywhere", "mx vertical", "mx ergo",
        "deathadder", "viper", "basilisk", "g pro", "g305", "g502", "g603", "g703",
        "trackball", "мышь", "мышк"
    ];

    private static readonly string[] KeyboardKeywords =
    [
        "keyboard", "keychron", "mx keys", "mx mechanical",
        "k380", "k480", "k780", "nuphy", "hhkb", "anne pro", "клавиатур"
    ];

    private static readonly string[] HeadphonesKeywords =
    [
        "hands-free", "buds", "airpods", "earbuds", "headset", "headphone", "earphone",
        "freebuds", "wh-", "wf-", "qc35", "qc45", "bose", "jbl", "marshall",
        "beats", "sennheiser", "shokz", "soundcore", "наушник", "гарнитур"
    ];

    [StructLayout(LayoutKind.Sequential)]
    private struct DEVPROPKEY(Guid fmtid, uint pid)
    {
        public Guid fmtid = fmtid;
        public uint pid = pid;
    }

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern int CM_Get_Device_ID_List_SizeW(out uint pulLen, string? pszFilter, uint ulFlags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern int CM_Get_Device_ID_ListW(string? pszFilter, [Out] char[] buffer, uint bufferLen, uint ulFlags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern int CM_Locate_DevNodeW(out uint pdnDevInst, string pDeviceID, uint ulFlags);

    [DllImport("cfgmgr32.dll")]
    private static extern int CM_Get_DevNode_Status(out uint pulStatus, out uint pulProblemNumber, uint dnDevInst, uint ulFlags);

    [DllImport("cfgmgr32.dll")]
    private static extern int CM_Get_Parent(out uint pdnDevInst, uint dnDevInst, uint ulFlags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern int CM_Get_Device_IDW(uint dnDevInst, [Out] char[] buffer, uint bufferLen, uint ulFlags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern int CM_Get_DevNode_PropertyW(
        uint dnDevInst,
        ref DEVPROPKEY propertyKey,
        out uint propertyType,
        [Out] byte[]? propertyBuffer,
        ref uint propertyBufferSize,
        uint ulFlags);

    private readonly System.Windows.Forms.Timer _pollTimer;
    private readonly Action<string>? _notify;
    private readonly UsbWirelessBatteryService _usbWireless = new();
    private readonly Dictionary<string, DateTime> _lastAlertUtc = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _alertedLow = new(StringComparer.OrdinalIgnoreCase);
    private IReadOnlyList<BluetoothBatteryDevice> _cached = [];
    private long _lastRefreshTick;
    private int _polling;
    private bool _disposed;

    internal event Action? DevicesChanged;

    internal BluetoothBatteryService(Action<string>? notify = null)
    {
        _notify = notify;
        _pollTimer = new System.Windows.Forms.Timer { Interval = PollIntervalMs };
        _pollTimer.Tick += (_, _) => _ = RefreshAsync();
    }

    public string ModuleId => "bluetooth_battery";
    public bool IsRunning => _pollTimer.Enabled && !_disposed;
    internal IReadOnlyList<BluetoothBatteryDevice> CachedDevices => Volatile.Read(ref _cached);

    internal static bool ShouldRunBackgroundPolling(bool isSafeMode, bool isShiftSafeStartup, bool backgroundPollEnabled)
        => !isSafeMode && !isShiftSafeStartup && backgroundPollEnabled;

    public void Start()
    {
        if (_disposed)
            return;
        _pollTimer.Start();
        _ = RefreshAsync();
    }

    public void Stop() => _pollTimer.Stop();

    public void UnloadContent()
    {
        // No UI tree held.
    }

    internal void InvalidateStaleTimer(bool clearUsbSleepCache = false)
    {
        Interlocked.Exchange(ref _lastRefreshTick, 0);
        if (clearUsbSleepCache)
            _usbWireless.ClearSleepCache();
    }

    internal void RequestRefreshIfStale(int minIntervalMs = 8_000)
    {
        if (_disposed || !SessionContext.IsActiveConsoleSession())
            return;

        long minMs = Math.Max(500, minIntervalMs);
        long last = Interlocked.Read(ref _lastRefreshTick);
        if (last == 0 || Environment.TickCount64 - last >= minMs)
            _ = RefreshAsync();
    }

    internal async Task RefreshAsync()
    {
        if (_disposed || !SessionContext.IsActiveConsoleSession() || Interlocked.Exchange(ref _polling, 1) != 0)
            return;

        try
        {
            var prev = Volatile.Read(ref _cached);
            var devices = await Task.Run(() =>
            {
                var bt = ReadConnectedDevices();
                var usb = _usbWireless.ReadConnectedDevices();
                if (usb.Count == 0)
                    return bt;

                var combined = new List<BluetoothBatteryDevice>(bt.Count + usb.Count);
                combined.AddRange(bt);
                combined.AddRange(usb);
                return DeduplicateDevices(combined);
            }).ConfigureAwait(false);
            Interlocked.Exchange(ref _lastRefreshTick, Environment.TickCount64);
            Volatile.Write(ref _cached, devices);

            if (!AreDeviceListsEqual(prev, devices))
                DevicesChanged?.Invoke();

            var nowUtc = DateTime.UtcNow;
            foreach (var dev in devices)
            {
                if (dev.IsCharging)
                    continue;

                if (ShouldEmitLowBatteryAlert(dev.Name, dev.BatteryPercent, nowUtc, _lastAlertUtc, _alertedLow))
                {
                    string message = dev.Transport == WirelessDeviceTransport.Bluetooth
                        ? L.T(
                            $"🔋 Низкий заряд Bluetooth: {dev.Name} ({dev.BatteryPercent}%).",
                            $"🔋 Low Bluetooth battery: {dev.Name} ({dev.BatteryPercent}%).",
                            $"🔋 蓝牙设备电量低：{dev.Name}（{dev.BatteryPercent}%）。")
                        : L.T(
                            $"🔋 Низкий заряд устройства: {dev.Name} ({dev.BatteryPercent}%).",
                            $"🔋 Low device battery: {dev.Name} ({dev.BatteryPercent}%).",
                            $"🔋 外设电量低：{dev.Name}（{dev.BatteryPercent}%）。");
                    _notify?.Invoke(message);
                }
            }
        }
        catch (Exception ex)
        {
            AppLog.Error("BluetoothBatteryService refresh failed", ex);
        }
        finally
        {
            Interlocked.Exchange(ref _polling, 0);
        }
    }

    private static bool AreDeviceListsEqual(
        IReadOnlyList<BluetoothBatteryDevice> left,
        IReadOnlyList<BluetoothBatteryDevice> right)
    {
        if (left.Count != right.Count)
            return false;

        for (int i = 0; i < left.Count; i++)
        {
            var a = left[i];
            var b = right[i];
            if (a.BatteryPercent != b.BatteryPercent
                || a.Kind != b.Kind
                || a.IsCharging != b.IsCharging
                || a.Transport != b.Transport
                || !string.Equals(a.Name, b.Name, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }
        return true;
    }

    internal static bool EvaluateConnectionState(bool? selfConnected, bool? btParentConnected)
        => selfConnected ?? (btParentConnected == true);

    internal static string CleanDisplayName(string rawName)
    {
        if (string.IsNullOrWhiteSpace(rawName))
            return string.Empty;

        string trimmed = rawName.Trim();
        string current = trimmed;
        bool stripped;
        do
        {
            stripped = false;
            foreach (string suffix in ProfileSuffixes)
            {
                if (current.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                {
                    current = current[..^suffix.Length].TrimEnd(' ', '-', '—');
                    stripped = true;
                    break;
                }
            }
        } while (stripped && current.Length > 0);

        return string.IsNullOrWhiteSpace(current) ? trimmed : current;
    }

    internal static BluetoothDeviceKind ClassifyDeviceKind(string deviceInstanceId, string rawName, string? pnpClass = null)
    {
        if (!string.IsNullOrWhiteSpace(pnpClass))
        {
            if (string.Equals(pnpClass, "Mouse", StringComparison.OrdinalIgnoreCase))
                return BluetoothDeviceKind.Mouse;
            if (string.Equals(pnpClass, "Keyboard", StringComparison.OrdinalIgnoreCase))
                return BluetoothDeviceKind.Keyboard;
            if (string.Equals(pnpClass, "AudioEndpoint", StringComparison.OrdinalIgnoreCase)
                || string.Equals(pnpClass, "MEDIA", StringComparison.OrdinalIgnoreCase))
            {
                return BluetoothDeviceKind.Headphones;
            }
        }

        if (!string.IsNullOrWhiteSpace(deviceInstanceId))
        {
            foreach (string guidPrefix in BtAudioServiceGuidPrefixes)
            {
                if (deviceInstanceId.Contains(guidPrefix, StringComparison.OrdinalIgnoreCase))
                    return BluetoothDeviceKind.Headphones;
            }
        }

        if (!string.IsNullOrWhiteSpace(rawName))
        {
            if (ContainsAny(rawName, GamepadKeywords))
                return BluetoothDeviceKind.Gamepad;
            if (ContainsAny(rawName, MouseKeywords))
                return BluetoothDeviceKind.Mouse;
            if (ContainsAny(rawName, KeyboardKeywords))
                return BluetoothDeviceKind.Keyboard;
            if (ContainsAny(rawName, HeadphonesKeywords))
                return BluetoothDeviceKind.Headphones;
        }

        return BluetoothDeviceKind.Generic;
    }

    private static int? TryExtractVendorId(string? deviceInstanceId)
    {
        if (string.IsNullOrWhiteSpace(deviceInstanceId))
            return null;

        string id = deviceInstanceId.Trim();
        var m = System.Text.RegularExpressions.Regex.Match(id, @"^(?:hidpp|hidbat):([0-9A-Fa-f]{4}):");
        if (m.Success && int.TryParse(m.Groups[1].Value, System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out int prefixVid))
            return prefixVid;

        m = System.Text.RegularExpressions.Regex.Match(id, @"\bVID_([0-9A-Fa-f]{4})\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        if (m.Success && int.TryParse(m.Groups[1].Value, System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out int usbVid))
            return usbVid;

        m = System.Text.RegularExpressions.Regex.Match(id, @"VID&[0-9A-Fa-f]{4}([0-9A-Fa-f]{4})", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        if (m.Success && int.TryParse(m.Groups[1].Value, System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out int btVid))
            return btVid;

        return null;
    }

    internal static PeripheralBrand DetectBrand(string? deviceInstanceId, string? rawName)
    {
        string name = (rawName ?? "").Trim();
        string lower = name.ToLowerInvariant();
        int? vid = TryExtractVendorId(deviceInstanceId);

        if (vid.HasValue)
        {
            switch (vid.Value)
            {
                case 0x046D: return PeripheralBrand.Logitech;
                case 0x1532: return PeripheralBrand.Razer;
                case 0x054C: return PeripheralBrand.Sony;
                case 0x05AC:
                case 0x004C: return PeripheralBrand.Apple;
                case 0x04E8:
                case 0x0075: return PeripheralBrand.Samsung;
                case 0x1038: return PeripheralBrand.SteelSeries;
                case 0x0951: return PeripheralBrand.HyperX;
                case 0x03F0:
                    if (lower.Contains("hyperx") || lower.Contains("cloud") || lower.Contains("pulsefire") || lower.Contains("alloy"))
                        return PeripheralBrand.HyperX;
                    break;
                case 0x0B05: return PeripheralBrand.AsusRog;
                case 0x045E: return PeripheralBrand.Microsoft;
                case 0x347E: return PeripheralBrand.Honor;
                case 0x12D1:
                    return lower.Contains("honor") ? PeripheralBrand.Honor : PeripheralBrand.Huawei;
            }
        }

        if (lower.Contains("honor") || lower.Contains("earbuds x") || lower.Contains("choice earbuds") || lower.Contains("magic ear"))
            return PeripheralBrand.Honor;
        if (lower.Contains("huawei") || lower.Contains("freebuds") || lower.Contains("freelace") || lower.Contains("freeclip"))
            return PeripheralBrand.Huawei;
        if (lower.Contains("logitech") || lower.Contains("logi ") || lower.Contains("logi-")
            || lower.Contains("mx master") || lower.Contains("mx anywhere") || lower.Contains("mx vertical") || lower.Contains("mx ergo")
            || lower.Contains("mx keys") || lower.Contains("mx mechanical")
            || lower.Contains("g pro") || lower.Contains("g305") || lower.Contains("g502") || lower.Contains("g603") || lower.Contains("g703")
            || lower.Contains("g903") || lower.Contains("g915") || lower.Contains("g733") || lower.Contains("g435")
            || lower.Contains("k380") || lower.Contains("k480") || lower.Contains("k780") || lower.Contains("pebble") || lower.Contains("superlight") || lower.Contains("lift"))
            return PeripheralBrand.Logitech;
        if (lower.Contains("razer") || lower.Contains("deathadder") || lower.Contains("viper") || lower.Contains("basilisk")
            || lower.Contains("blackwidow") || lower.Contains("blackshark") || lower.Contains("barracuda")
            || lower.Contains("naga") || lower.Contains("orochi") || lower.Contains("huntsman") || lower.Contains("hammerhead") || lower.Contains("kraken"))
            return PeripheralBrand.Razer;
        if (lower.Contains("sony") || lower.Contains("wh-1000") || lower.Contains("wf-1000") || lower.Contains("wh-ch") || lower.Contains("wf-c")
            || lower.Contains("linkbuds") || lower.Contains("inzone") || lower.Contains("dualsense") || lower.Contains("dualshock")
            || lower.Contains("pulse 3d") || lower.Contains("pulse explore"))
            return PeripheralBrand.Sony;
        if (lower.Contains("airpods") || lower.Contains("beats") || lower.Contains("apple")
            || lower.Contains("magic mouse") || lower.Contains("magic keyboard") || lower.Contains("magic trackpad")
            || lower.Contains("powerbeats") || lower.Contains("studio buds") || lower.Contains("solo3") || lower.Contains("studio3"))
            return PeripheralBrand.Apple;
        if (lower.Contains("samsung") || lower.Contains("galaxy buds"))
            return PeripheralBrand.Samsung;
        if (lower.Contains("steelseries") || lower.Contains("arctis") || lower.Contains("aerox") || lower.Contains("rival ")
            || lower.Contains("apex pro") || lower.Contains("prime wireless") || lower.Contains("nova pro"))
            return PeripheralBrand.SteelSeries;
        if (lower.Contains("hyperx") || lower.Contains("cloud alpha") || lower.Contains("cloud flight")
            || lower.Contains("cloud ii") || lower.Contains("cloud iii") || lower.Contains("cloud mix") || lower.Contains("cloud stinger")
            || lower.Contains("pulsefire") || lower.Contains("alloy "))
            return PeripheralBrand.HyperX;
        if (lower.Contains("rog ") || lower.Contains("asus") || lower.Contains("gladius") || lower.Contains("keris")
            || lower.Contains("harpe") || lower.Contains("chakram") || lower.Contains("azoth") || lower.Contains("falchion")
            || lower.Contains("cetra") || lower.Contains("strix") || lower.Contains("tuf "))
            return PeripheralBrand.AsusRog;
        if (lower.Contains("xbox") || lower.Contains("surface") || lower.Contains("microsoft"))
            return PeripheralBrand.Microsoft;

        return PeripheralBrand.Unknown;
    }

    internal static string GetKindSymbol(BluetoothDeviceKind kind) => kind switch
    {
        BluetoothDeviceKind.Headphones => "🎧",
        BluetoothDeviceKind.Mouse => "🖱",
        BluetoothDeviceKind.Keyboard => "⌨",
        BluetoothDeviceKind.Gamepad => "🎮",
        _ => "🔋"
    };

    private static bool ContainsAny(string text, string[] keywords)
    {
        foreach (string kw in keywords)
        {
            if (text.Contains(kw, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private static readonly string[] DedupVendorPrefixes =
    [
        "logitech ",
        "logi ",
        "ugreen "
    ];

    private static readonly string[] XboxControllerAliases =
    [
        "xbox one wireless controller",
        "xbox series x controller",
        "xbox series s controller",
        "xbox wireless controller"
    ];

    private static string BuildDeduplicationKey(BluetoothBatteryDevice d)
    {
        string norm = AudioDeviceWatcherService.NormalizeEndpointName(CleanDisplayName(d.Name));
        if (string.IsNullOrEmpty(norm))
            return string.Empty;

        foreach (string prefix in DedupVendorPrefixes)
        {
            if (norm.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && norm.Length > prefix.Length)
            {
                norm = norm[prefix.Length..].TrimStart();
                break;
            }
        }

        foreach (string alias in XboxControllerAliases)
        {
            if (norm.Equals(alias, StringComparison.OrdinalIgnoreCase))
                return "xbox controller";

            if (norm.StartsWith(alias + " ", StringComparison.OrdinalIgnoreCase))
            {
                string suffix = norm[alias.Length..].Trim();
                if (!string.IsNullOrEmpty(suffix))
                    return $"xbox controller {suffix}";
            }
        }

        return norm;
    }

    private static int GetTransportPriority(WirelessDeviceTransport transport) => transport switch
    {
        WirelessDeviceTransport.UsbHidPlusPlus => 0,
        WirelessDeviceTransport.Bluetooth => 1,
        WirelessDeviceTransport.UsbHidBattery => 2,
        WirelessDeviceTransport.XInput => 3,
        _ => 4
    };

    internal static IReadOnlyList<BluetoothBatteryDevice> DeduplicateDevices(IEnumerable<BluetoothBatteryDevice> raw)
    {
        return raw
            .Where(d => !string.IsNullOrWhiteSpace(d.Name) && d.BatteryPercent is > 0 and <= 100)
            .GroupBy(BuildDeduplicationKey, StringComparer.OrdinalIgnoreCase)
            .Select(g =>
            {
                var best = g
                    .OrderBy(d => d.IsCharging ? 0 : 1)
                    .ThenBy(d => GetTransportPriority(d.Transport))
                    .ThenBy(d => d.Kind == BluetoothDeviceKind.Generic ? 1 : 0)
                    .ThenBy(d => d.DeviceInstanceId.Length)
                    .First();
                var kind = best.Kind != BluetoothDeviceKind.Generic
                    ? best.Kind
                    : g.Select(d => d.Kind).FirstOrDefault(k => k != BluetoothDeviceKind.Generic);
                var brand = best.Brand != PeripheralBrand.Unknown
                    ? best.Brand
                    : g.Select(d => d.Brand != PeripheralBrand.Unknown ? d.Brand : DetectBrand(d.DeviceInstanceId, d.Name))
                       .FirstOrDefault(b => b != PeripheralBrand.Unknown);
                string cleaned = CleanDisplayName(best.Name);
                bool changed = !string.Equals(cleaned, best.Name, StringComparison.Ordinal) || kind != best.Kind || brand != best.Brand;
                return changed ? best with { Name = cleaned, Kind = kind, Brand = brand } : best;
            })
            .OrderBy(d => d.BatteryPercent)
            .ThenBy(d => d.Name, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    internal static bool ShouldEmitLowBatteryAlert(
        string deviceKey,
        int percent,
        DateTime nowUtc,
        Dictionary<string, DateTime> lastAlertUtc,
        HashSet<string> alertedLowSet)
    {
        if (string.IsNullOrWhiteSpace(deviceKey) || percent <= 0 || percent > 100)
            return false;

        if (percent >= RearmBatteryThresholdPercent)
        {
            alertedLowSet.Remove(deviceKey);
            return false;
        }

        if (percent >= LowBatteryThresholdPercent)
            return false;

        if (alertedLowSet.Contains(deviceKey))
        {
            if (lastAlertUtc.TryGetValue(deviceKey, out var prev) && (nowUtc - prev) < LowBatteryCooldown)
                return false;
        }

        alertedLowSet.Add(deviceKey);
        lastAlertUtc[deviceKey] = nowUtc;
        return true;
    }

    internal static string? ExtractBluetoothMacFromDeviceId(string? deviceId)
    {
        if (string.IsNullOrWhiteSpace(deviceId))
            return null;

        int devIdx = deviceId.IndexOf("DEV_", StringComparison.OrdinalIgnoreCase);
        if (devIdx >= 0 && devIdx + 16 <= deviceId.Length)
        {
            string mac = deviceId.Substring(devIdx + 4, 12);
            if (IsTwelveHexChars(mac))
                return mac.ToUpperInvariant();
        }

        // HFP/service child nodes often encode MAC as "...&<12HEX>_C00000000" or "..._<12HEX>".
        for (int i = deviceId.Length - 12; i >= 0; i--)
        {
            if (i > 0 && deviceId[i - 1] is not ('&' or '_' or '\\'))
                continue;
            if (i + 12 < deviceId.Length && deviceId[i + 12] is not ('_' or '\\' or '&'))
                continue;
            string slice = deviceId.Substring(i, 12);
            if (IsTwelveHexChars(slice))
                return slice.ToUpperInvariant();
        }

        return null;
    }

    private static bool IsTwelveHexChars(string value)
    {
        if (value.Length != 12)
            return false;
        for (int i = 0; i < 12; i++)
        {
            char c = value[i];
            if (!((c >= '0' && c <= '9') || (c >= 'A' && c <= 'F') || (c >= 'a' && c <= 'f')))
                return false;
        }
        return true;
    }

    internal static bool IsBluetoothServiceNodeMatchingActiveMac(
        string deviceId,
        bool isNodeConnected,
        IReadOnlySet<string> activeMacs)
    {
        if (isNodeConnected)
            return true;
        if (activeMacs.Count == 0 || string.IsNullOrWhiteSpace(deviceId))
            return false;
        if (!deviceId.StartsWith(@"BTHENUM\{", StringComparison.OrdinalIgnoreCase))
            return false;
        string? mac = ExtractBluetoothMacFromDeviceId(deviceId);
        return mac is not null && activeMacs.Contains(mac);
    }

    internal static IReadOnlyList<BluetoothBatteryDevice> ReadConnectedDevices()
    {
        var activeMacs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var rawCandidates = new List<(string Id, bool Connected, byte Battery, string Name, string? PnpClass)>();
        foreach (string enumerator in new[] { "BTHENUM", "BTHLE", "BTHLEDEVICE" })
        {
            uint flags = CmGetIdListFilterEnumerator | CmGetIdListFilterPresent;
            if (CM_Get_Device_ID_List_SizeW(out uint len, enumerator, flags) != 0 || len <= 1)
                continue;

            var buf = new char[len];
            if (CM_Get_Device_ID_ListW(enumerator, buf, len, flags) != 0)
                continue;

            foreach (string id in SplitMultiSz(buf))
            {
                if (string.IsNullOrWhiteSpace(id))
                    continue;
                if (CM_Locate_DevNodeW(out uint devInst, id, CmLocateDevNodeNormal) != 0)
                    continue;
                if (CM_Get_DevNode_Status(out uint status, out _, devInst, 0) != 0 || (status & DnStarted) == 0)
                    continue;

                bool connected = IsDevNodeConnected(devInst);
                if (connected)
                {
                    string? mac = ExtractBluetoothMacFromDeviceId(id);
                    if (mac is not null)
                        activeMacs.Add(mac);
                }

                byte? battery = TryReadByteProperty(devInst, PkeyBluetoothBattery);
                if (battery is not { } pct || pct == 0 || pct > 100)
                    continue;

                string? name = TryReadStringProperty(devInst, PkeyDeviceFriendlyName)
                               ?? TryReadStringProperty(devInst, PkeyName);
                if (string.IsNullOrWhiteSpace(name))
                    continue;

                string? pnpClass = TryReadStringProperty(devInst, PkeyDeviceClass);
                rawCandidates.Add((id, connected, pct, name, pnpClass));
            }
        }

        var found = new List<BluetoothBatteryDevice>(rawCandidates.Count);
        foreach (var cand in rawCandidates)
        {
            if (!IsBluetoothServiceNodeMatchingActiveMac(cand.Id, cand.Connected, activeMacs))
                continue;

            string cleanName = CleanDisplayName(cand.Name);
            var kind = ClassifyDeviceKind(cand.Id, cand.Name, cand.PnpClass);
            var brand = DetectBrand(cand.Id, cand.Name);
            found.Add(new BluetoothBatteryDevice(cand.Id, cleanName, cand.Battery, kind, Brand: brand));
        }
        return DeduplicateDevices(found);
    }

    private static IEnumerable<string> SplitMultiSz(char[] buffer)
    {
        int start = 0;
        for (int i = 0; i < buffer.Length; i++)
        {
            if (buffer[i] == '\0')
            {
                if (i == start)
                    yield break;
                yield return new string(buffer, start, i - start);
                start = i + 1;
            }
        }
    }

    private static bool IsDevNodeConnected(uint devInst)
    {
        bool? selfConn = TryReadBoolProperty(devInst, PkeyDeviceIsConnected);
        if (selfConn.HasValue)
            return EvaluateConnectionState(selfConn, null);

        if (CM_Get_Parent(out uint parent, devInst, 0) != 0)
            return EvaluateConnectionState(null, null);

        var idBuf = new char[512];
        if (CM_Get_Device_IDW(parent, idBuf, (uint)idBuf.Length, 0) != 0)
            return EvaluateConnectionState(null, null);

        int nul = Array.IndexOf(idBuf, '\0');
        string parentId = nul >= 0 ? new string(idBuf, 0, nul) : new string(idBuf);
        if (!parentId.StartsWith(@"BTHLE\", StringComparison.OrdinalIgnoreCase)
            && !parentId.StartsWith(@"BTHLEDEVICE\", StringComparison.OrdinalIgnoreCase)
            && !parentId.StartsWith(@"BTHENUM\", StringComparison.OrdinalIgnoreCase))
        {
            return EvaluateConnectionState(null, null);
        }

        bool? parentConn = TryReadBoolProperty(parent, PkeyDeviceIsConnected);
        return EvaluateConnectionState(null, parentConn);
    }

    private static bool? TryReadBoolProperty(uint devInst, DEVPROPKEY key)
    {
        uint size = 0;
        var k = key;
        _ = CM_Get_DevNode_PropertyW(devInst, ref k, out uint propType, null, ref size, 0);
        if (size == 0 || size > 16)
            return null;

        var buf = new byte[size];
        if (CM_Get_DevNode_PropertyW(devInst, ref k, out propType, buf, ref size, 0) != 0)
            return null;
        return propType == DevPropTypeBoolean && size >= 1 ? buf[0] != 0 : null;
    }

    private static byte? TryReadByteProperty(uint devInst, DEVPROPKEY key)
    {
        uint size = 0;
        var k = key;
        _ = CM_Get_DevNode_PropertyW(devInst, ref k, out uint propType, null, ref size, 0);
        if (size == 0 || size > 16)
            return null;

        var buf = new byte[size];
        if (CM_Get_DevNode_PropertyW(devInst, ref k, out propType, buf, ref size, 0) != 0)
            return null;
        return propType == DevPropTypeByte && size >= 1 ? buf[0] : null;
    }

    private static string? TryReadStringProperty(uint devInst, DEVPROPKEY key)
    {
        uint size = 0;
        var k = key;
        _ = CM_Get_DevNode_PropertyW(devInst, ref k, out uint propType, null, ref size, 0);
        if (size == 0 || size > 1024)
            return null;

        var buf = new byte[size];
        if (CM_Get_DevNode_PropertyW(devInst, ref k, out propType, buf, ref size, 0) != 0)
            return null;
        if (propType != DevPropTypeString)
            return null;
        return System.Text.Encoding.Unicode.GetString(buf, 0, (int)size).TrimEnd('\0');
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _pollTimer.Stop();
        _pollTimer.Dispose();
    }
}
