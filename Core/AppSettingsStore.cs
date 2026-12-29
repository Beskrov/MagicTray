// Copyright (c) MagicTray Contributors. Licensed under GPL-3.0.

using System.Globalization;
using System.Security;
using System.Text.Json;
using Microsoft.Win32;

namespace MagicTray;

internal sealed class PortableSettingsDocument
{
    public int FormatVersion { get; set; } = 1;
    public bool OfferCheckupOnPortableStart { get; set; }
    public bool AutoOpenCheckupOnPortableStart { get; set; }
    public Dictionary<string, PortableSettingEntry> Values { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

internal sealed class PortableSettingEntry
{
    public string Kind { get; set; } = nameof(RegistryValueKind.String);
    public string Value { get; set; } = string.Empty;
}

/// <summary>
/// Единый потокобезопасный слой хранения собственных настроек MagicTray:
/// в обычном режиме работает с HKCU\Software\MagicTray, а в портативном (--portable / MagicTray.portable)
/// полностью изолирует все чтения, записи и удаления в Data\portable_settings.json рядом с .exe.
/// </summary>
internal static class AppSettingsStore
{
    internal const string RegistryPath = @"Software\MagicTray";
    internal const string PortableSettingsFileName = "portable_settings.json";

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private static readonly Lock Gate = new();

    private static bool? _isPortableOverrideForTest;
    private static string? _portableFilePathOverrideForTest;
    internal static Action? OnRegistryAccessForTest;

    private static RegistryKey? _regKey;
    private static bool _portableLoaded;
    private static bool _portableOfferCheckup;
    private static bool _portableAutoOpenCheckup;
    private static bool _portableWriteErrorLogged;
    private static Dictionary<string, (RegistryValueKind Kind, object Value)> _portableValues = new(StringComparer.OrdinalIgnoreCase);

    private static bool IsPortableEffective => _isPortableOverrideForTest ?? AppPaths.IsPortable;

    internal static string GetPortableSettingsPath()
        => _portableFilePathOverrideForTest ?? AppPaths.GetDataFile(PortableSettingsFileName);

    internal static IDisposable UsePortableScopeForTest(string settingsFilePath, bool isPortable = true)
    {
        lock (Gate)
        {
            var prevPortable = _isPortableOverrideForTest;
            var prevPath = _portableFilePathOverrideForTest;
            var prevLoaded = _portableLoaded;
            var prevOffer = _portableOfferCheckup;
            var prevAutoOpen = _portableAutoOpenCheckup;
            var prevErrLogged = _portableWriteErrorLogged;
            var prevValues = _portableValues;

            _isPortableOverrideForTest = isPortable;
            _portableFilePathOverrideForTest = settingsFilePath;
            _portableLoaded = false;
            _portableOfferCheckup = false;
            _portableAutoOpenCheckup = false;
            _portableWriteErrorLogged = false;
            _portableValues = new(StringComparer.OrdinalIgnoreCase);

            return new ScopeRestore(() =>
            {
                lock (Gate)
                {
                    _isPortableOverrideForTest = prevPortable;
                    _portableFilePathOverrideForTest = prevPath;
                    _portableLoaded = prevLoaded;
                    _portableOfferCheckup = prevOffer;
                    _portableAutoOpenCheckup = prevAutoOpen;
                    _portableWriteErrorLogged = prevErrLogged;
                    _portableValues = prevValues;
                }
            });
        }
    }

    internal static void ReloadPortableForTest()
    {
        lock (Gate)
            _portableLoaded = false;
    }

    internal static string SerializePortableDocument(PortableSettingsDocument doc)
        => JsonSerializer.Serialize(doc, JsonOptions);

    internal static PortableSettingsDocument? DeserializePortableDocument(string json)
        => JsonSerializer.Deserialize<PortableSettingsDocument>(json, JsonOptions);

    internal static void EnsurePortableLoaded()
    {
        lock (Gate)
        {
            if (IsPortableEffective)
                EnsurePortableLoadedLocked();
        }
    }

    internal static object? GetValue(string name, object? defaultValue = null)
    {
        lock (Gate)
        {
            if (IsPortableEffective)
            {
                EnsurePortableLoadedLocked();
                return _portableValues.TryGetValue(name, out var entry) ? entry.Value : defaultValue;
            }

            try
            {
                return EnsureRegistryKeyLocked().GetValue(name, defaultValue);
            }
            catch
            {
                return defaultValue;
            }
        }
    }

    internal static bool HasValue(string name)
    {
        lock (Gate)
        {
            if (IsPortableEffective)
            {
                EnsurePortableLoadedLocked();
                return _portableValues.ContainsKey(name);
            }

            try
            {
                return EnsureRegistryKeyLocked().GetValue(name) is not null;
            }
            catch
            {
                return false;
            }
        }
    }

    internal static string? GetString(string name, string? defaultValue = null)
    {
        object? raw = GetValue(name, null);
        return raw switch
        {
            null => defaultValue,
            string s => s,
            _ => Convert.ToString(raw, CultureInfo.InvariantCulture) ?? defaultValue
        };
    }

    internal static int? GetInt(string name)
    {
        object? raw = GetValue(name, null);
        if (raw is null)
            return null;
        if (raw is int i)
            return i;
        try { return Convert.ToInt32(raw, CultureInfo.InvariantCulture); }
        catch { return null; }
    }

    internal static int GetInt(string name, int defaultValue)
        => GetInt(name) ?? defaultValue;

    internal static bool GetBool(string name, bool defaultValue)
        => GetInt(name, defaultValue ? 1 : 0) != 0;

    internal static uint GetUInt(string name, uint defaultValue)
    {
        object? raw = GetValue(name, null);
        if (raw is null)
            return defaultValue;
        if (raw is int i)
            return unchecked((uint)i);
        try { return Convert.ToUInt32(raw, CultureInfo.InvariantCulture); }
        catch { return defaultValue; }
    }

    internal static uint? GetNullableUInt(string name)
    {
        object? raw = GetValue(name, null);
        if (raw is null)
            return null;
        if (raw is int i)
            return unchecked((uint)i);
        try { return Convert.ToUInt32(raw, CultureInfo.InvariantCulture); }
        catch { return null; }
    }

    internal static void SetString(string name, string? value)
    {
        if (value is null)
            DeleteValue(name);
        else
            SetValue(name, value, RegistryValueKind.String);
    }

    internal static void SetExpandString(string name, string? value)
    {
        if (value is null)
            DeleteValue(name);
        else
            SetValue(name, value, RegistryValueKind.ExpandString);
    }

    internal static void SetInt(string name, int? value)
    {
        if (!value.HasValue)
            DeleteValue(name);
        else
            SetValue(name, value.Value, RegistryValueKind.DWord);
    }

    internal static void SetLong(string name, long? value)
    {
        if (!value.HasValue)
            DeleteValue(name);
        else
            SetValue(name, value.Value, RegistryValueKind.QWord);
    }

    internal static void SetBool(string name, bool value)
        => SetInt(name, value ? 1 : 0);

    internal static void SetValue(string name, object? value, RegistryValueKind kind)
    {
        if (value is null)
        {
            DeleteValue(name);
            return;
        }

        lock (Gate)
        {
            if (IsPortableEffective)
            {
                EnsurePortableLoadedLocked();
                _portableValues[name] = NormalizeEntry(kind, value);
                PersistPortableLocked();
                return;
            }

            try
            {
                EnsureRegistryKeyLocked().SetValue(name, value, kind);
            }
            catch { }
        }
    }

    internal static void DeleteValue(string name)
    {
        lock (Gate)
        {
            if (IsPortableEffective)
            {
                EnsurePortableLoadedLocked();
                if (_portableValues.Remove(name))
                    PersistPortableLocked();
                return;
            }

            try
            {
                EnsureRegistryKeyLocked().DeleteValue(name, throwOnMissingValue: false);
            }
            catch { }
        }
    }

    internal static T ReadBatch<T>(Func<Func<string, object?>, T> reader)
    {
        lock (Gate)
        {
            if (IsPortableEffective)
            {
                EnsurePortableLoadedLocked();
                return reader(name => _portableValues.TryGetValue(name, out var entry) ? entry.Value : null);
            }

            try
            {
                using var key = OpenRegistryReadOnlyLocked();
                return key is null
                    ? reader(_ => null)
                    : reader(name => key.GetValue(name));
            }
            catch
            {
                return reader(_ => null);
            }
        }
    }

    internal static IReadOnlyDictionary<string, (RegistryValueKind Kind, object Value)> EnumerateValues()
    {
        lock (Gate)
        {
            if (IsPortableEffective)
            {
                EnsurePortableLoadedLocked();
                return new Dictionary<string, (RegistryValueKind Kind, object Value)>(_portableValues, StringComparer.OrdinalIgnoreCase);
            }

            var result = new Dictionary<string, (RegistryValueKind Kind, object Value)>(StringComparer.OrdinalIgnoreCase);
            using var key = OpenRegistryReadOnlyLocked();
            if (key is null)
                return result;

            foreach (string name in key.GetValueNames())
            {
                var kind = key.GetValueKind(name);
                var raw = key.GetValue(name);
                if (raw is not null)
                    result[name] = (kind, raw);
            }
            return result;
        }
    }

    private static RegistryKey EnsureRegistryKeyLocked()
    {
        OnRegistryAccessForTest?.Invoke();
        return _regKey ??= Registry.CurrentUser.CreateSubKey(RegistryPath, true);
    }

    private static RegistryKey? OpenRegistryReadOnlyLocked()
    {
        OnRegistryAccessForTest?.Invoke();
        return Registry.CurrentUser.OpenSubKey(RegistryPath, false);
    }

    private static (RegistryValueKind Kind, object Value) NormalizeEntry(RegistryValueKind kind, object value)
    {
        return kind switch
        {
            RegistryValueKind.DWord => (RegistryValueKind.DWord, value is int i ? i : Convert.ToInt32(value, CultureInfo.InvariantCulture)),
            RegistryValueKind.QWord => (RegistryValueKind.QWord, value is long l ? l : Convert.ToInt64(value, CultureInfo.InvariantCulture)),
            RegistryValueKind.ExpandString => (RegistryValueKind.ExpandString, Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty),
            _ => (RegistryValueKind.String, Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty)
        };
    }

    private static void EnsurePortableLoadedLocked()
    {
        if (_portableLoaded)
            return;

        _portableLoaded = true;
        _portableValues.Clear();
        _portableOfferCheckup = false;
        _portableAutoOpenCheckup = false;

        string path = GetPortableSettingsPath();
        try
        {
            string? json = AtomicFileWriter.ReadAllTextWithBackupFallback(path, raw =>
            {
                if (string.IsNullOrWhiteSpace(raw))
                    return false;
                try { return DeserializePortableDocument(raw) is not null; }
                catch { return false; }
            });
            if (!string.IsNullOrWhiteSpace(json))
            {
                var doc = DeserializePortableDocument(json);
                if (doc is not null)
                {
                    _portableOfferCheckup = doc.OfferCheckupOnPortableStart;
                    _portableAutoOpenCheckup = doc.AutoOpenCheckupOnPortableStart;
                    if (doc.Values is not null)
                    {
                        foreach (var (name, entry) in doc.Values)
                        {
                            if (string.IsNullOrWhiteSpace(name) || entry is null)
                                continue;
                            if (TryParsePortableEntry(entry.Kind, entry.Value, out var parsed))
                                _portableValues[name] = parsed;
                        }
                    }
                }
                return;
            }

            string dir = Path.GetDirectoryName(path) ?? AppPaths.DataDir;
            string legacyPath = Path.Combine(dir, PortableExportService.PortableConfigFileName);
            if (!File.Exists(legacyPath))
                return;

            string legacyJson = File.ReadAllText(legacyPath);
            var legacyDto = SettingsBackupService.DeserializeBackup(legacyJson);
            if (legacyDto is null)
                return;

            var sanitized = PortableExportService.BuildSanitizedPortableBackup(legacyDto);
            _portableOfferCheckup = sanitized.OfferCheckupOnPortableStart;
            _portableAutoOpenCheckup = sanitized.AutoOpenCheckupOnPortableStart;
            foreach (var (name, entry) in sanitized.RegistryValues)
            {
                if (TryParsePortableEntry(entry.Kind, entry.Value, out var parsed))
                    _portableValues[name] = parsed;
            }

            PersistPortableLocked();
        }
        catch (Exception ex)
        {
            AppLog.Error("Portable settings load failed", ex);
        }
    }

    private static bool TryParsePortableEntry(string? kindText, string? valueText, out (RegistryValueKind Kind, object Value) result)
    {
        string rawVal = valueText ?? string.Empty;
        if (string.Equals(kindText, nameof(RegistryValueKind.DWord), StringComparison.OrdinalIgnoreCase))
        {
            if (int.TryParse(rawVal, NumberStyles.Integer, CultureInfo.InvariantCulture, out int dw))
            {
                result = (RegistryValueKind.DWord, dw);
                return true;
            }
            result = default;
            return false;
        }

        if (string.Equals(kindText, nameof(RegistryValueKind.QWord), StringComparison.OrdinalIgnoreCase))
        {
            if (long.TryParse(rawVal, NumberStyles.Integer, CultureInfo.InvariantCulture, out long qw))
            {
                result = (RegistryValueKind.QWord, qw);
                return true;
            }
            result = default;
            return false;
        }

        if (string.Equals(kindText, nameof(RegistryValueKind.ExpandString), StringComparison.OrdinalIgnoreCase))
        {
            result = (RegistryValueKind.ExpandString, rawVal);
            return true;
        }

        result = (RegistryValueKind.String, rawVal);
        return true;
    }

    private static void PersistPortableLocked()
    {
        string path = GetPortableSettingsPath();
        try
        {
            var doc = new PortableSettingsDocument
            {
                FormatVersion = 1,
                OfferCheckupOnPortableStart = _portableOfferCheckup,
                AutoOpenCheckupOnPortableStart = _portableAutoOpenCheckup
            };
            foreach (var (name, (kind, value)) in _portableValues)
            {
                doc.Values[name] = new PortableSettingEntry
                {
                    Kind = kind.ToString(),
                    Value = Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty
                };
            }

            string? dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrWhiteSpace(dir))
                Directory.CreateDirectory(dir);

            AtomicFileWriter.WriteAllTextAtomic(path, SerializePortableDocument(doc));
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or SecurityException)
        {
            if (!_portableWriteErrorLogged)
            {
                _portableWriteErrorLogged = true;
                AppLog.Info($"Portable settings storage is not writable; keeping changes in memory ({ex.GetType().Name}).");
            }
        }
        catch (Exception ex)
        {
            if (!_portableWriteErrorLogged)
            {
                _portableWriteErrorLogged = true;
                AppLog.Error("Portable settings save failed", ex);
            }
        }
    }

    private sealed class ScopeRestore(Action restore) : IDisposable
    {
        private Action? _restore = restore;

        public void Dispose()
            => Interlocked.Exchange(ref _restore, null)?.Invoke();
    }
}
