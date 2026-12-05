using System.Reflection;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;

namespace MagicTray;

/// <summary>
/// Экспорт и импорт всех настроек MagicTray в один JSON-файл, а также
/// сбор безопасного диагностического отчёта (без серийных номеров и пробуждения dGPU).
/// </summary>
internal static class SettingsBackupService
{
    private const string RegistryPath = @"Software\MagicTray";

    private static readonly HashSet<string> ExcludedRegistryValues = new(StringComparer.OrdinalIgnoreCase)
    {
        "PendingHardwareCommand",
        "HardwareCommandResult",
        "SensorSnapshot",
        "ChargeOnceReturnMode"
    };

    private static string AppDataDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "MagicTray");

    internal sealed class RegistryEntryDto
    {
        public string Kind { get; set; } = "String";
        public string Value { get; set; } = "";
    }

    internal sealed class SettingsBackupDto
    {
        public int FormatVersion { get; set; } = 1;
        public string AppVersion { get; set; } = "";
        public DateTime ExportedAtUtc { get; set; } = DateTime.UtcNow;
        public Dictionary<string, RegistryEntryDto> RegistryValues { get; set; } = new();
        public string? CustomHotkeysJson { get; set; }
        public string? AppProfilesJson { get; set; }
        public string? SystemProfilesJson { get; set; }
        public List<string> CustomColorProfiles { get; set; } = [];
    }

    internal static string SerializeBackup(SettingsBackupDto dto)
        => JsonSerializer.Serialize(dto, new JsonSerializerOptions { WriteIndented = true });

    internal static SettingsBackupDto? DeserializeBackup(string json)
        => JsonSerializer.Deserialize<SettingsBackupDto>(json);

    internal static SettingsBackupDto CaptureCurrent()
    {
        var dto = new SettingsBackupDto
        {
            AppVersion = Assembly.GetExecutingAssembly().GetName().Version?.ToString() ?? "1.0",
            ExportedAtUtc = DateTime.UtcNow
        };

        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RegistryPath);
            if (key is not null)
            {
                foreach (var name in key.GetValueNames())
                {
                    if (ExcludedRegistryValues.Contains(name))
                        continue;

                    var kind = key.GetValueKind(name);
                    var raw = key.GetValue(name);
                    if (raw is null)
                        continue;

                    if (kind is RegistryValueKind.String or RegistryValueKind.ExpandString
                        or RegistryValueKind.DWord or RegistryValueKind.QWord)
                    {
                        dto.RegistryValues[name] = new RegistryEntryDto
                        {
                            Kind = kind.ToString(),
                            Value = Convert.ToString(raw, System.Globalization.CultureInfo.InvariantCulture) ?? ""
                        };
                    }
                }
            }
        }
        catch (Exception ex)
        {
            AppLog.Error("Settings export registry read failed", ex);
        }

        try
        {
            string hkPath = Path.Combine(AppDataDir, "custom_hotkeys.json");
            if (File.Exists(hkPath))
                dto.CustomHotkeysJson = File.ReadAllText(hkPath);
        }
        catch { }

        try
        {
            string profPath = Path.Combine(AppDataDir, "app_profiles.json");
            if (File.Exists(profPath))
                dto.AppProfilesJson = File.ReadAllText(profPath);
        }
        catch { }

        try
        {
            if (File.Exists(SystemProfileService.ConfigPath))
                dto.SystemProfilesJson = File.ReadAllText(SystemProfileService.ConfigPath);
        }
        catch { }

        dto.CustomColorProfiles = ExtendedTools.DisplayColorManager.GetUserProfiles();
        return dto;
    }

    internal static void ApplyBackup(SettingsBackupDto dto)
    {
        using (var key = Registry.CurrentUser.CreateSubKey(RegistryPath))
        {
            if (key is not null)
            {
                foreach (var (name, entry) in dto.RegistryValues)
                {
                    if (ExcludedRegistryValues.Contains(name))
                        continue;

                    switch (entry.Kind)
                    {
                        case nameof(RegistryValueKind.DWord) when int.TryParse(entry.Value, out int i):
                            key.SetValue(name, i, RegistryValueKind.DWord);
                            break;
                        case nameof(RegistryValueKind.QWord) when long.TryParse(entry.Value, out long l):
                            key.SetValue(name, l, RegistryValueKind.QWord);
                            break;
                        case nameof(RegistryValueKind.ExpandString):
                            key.SetValue(name, entry.Value, RegistryValueKind.ExpandString);
                            break;
                        default:
                            key.SetValue(name, entry.Value, RegistryValueKind.String);
                            break;
                    }
                }
            }
        }

        Directory.CreateDirectory(AppDataDir);
        if (dto.CustomHotkeysJson is not null)
        {
            File.WriteAllText(Path.Combine(AppDataDir, "custom_hotkeys.json"), dto.CustomHotkeysJson);
            CustomHotkeyManager.ReloadFromDisk();
        }

        if (dto.AppProfilesJson is not null)
            File.WriteAllText(Path.Combine(AppDataDir, "app_profiles.json"), dto.AppProfilesJson);

        if (dto.SystemProfilesJson is not null)
            File.WriteAllText(SystemProfileService.ConfigPath, dto.SystemProfilesJson);

        if (dto.CustomColorProfiles is { Count: > 0 })
        {
            File.WriteAllLines(
                Path.Combine(AppDataDir, "custom_color_profiles.txt"),
                dto.CustomColorProfiles.Distinct(StringComparer.OrdinalIgnoreCase));
        }

        GpuController.ApplyTurboBoostPolicy();
    }

    internal static void ExportInteractive(IWin32Window? owner = null)
    {
        using var sfd = new SaveFileDialog
        {
            Title = L.T("Экспорт настроек MagicTray", "Export MagicTray Settings", "导出 MagicTray 设置"),
            Filter = "JSON (*.json)|*.json",
            FileName = $"MagicTray-Settings-{DateTime.Now:yyyy-MM-dd}.json"
        };
        if (sfd.ShowDialog(owner) != DialogResult.OK)
            return;

        try
        {
            var json = SerializeBackup(CaptureCurrent());
            File.WriteAllText(sfd.FileName, json, Encoding.UTF8);
            ExtendedTools.Notify(L.T(
                $"Настройки сохранены: {Path.GetFileName(sfd.FileName)}",
                $"Settings exported: {Path.GetFileName(sfd.FileName)}",
                $"设置已导出：{Path.GetFileName(sfd.FileName)}"));
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                L.T($"Не удалось сохранить настройки:\n{ex.Message}",
                    $"Failed to export settings:\n{ex.Message}",
                    $"导出设置失败：\n{ex.Message}"),
                "MagicTray", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    internal static void ImportInteractive(IWin32Window? owner = null)
    {
        using var ofd = new OpenFileDialog
        {
            Title = L.T("Импорт настроек MagicTray", "Import MagicTray Settings", "导入 MagicTray 设置"),
            Filter = "JSON (*.json)|*.json"
        };
        if (ofd.ShowDialog(owner) != DialogResult.OK)
            return;

        try
        {
            var json = File.ReadAllText(ofd.FileName, Encoding.UTF8);
            var dto = DeserializeBackup(json);
            if (dto is null || dto.FormatVersion <= 0)
                throw new InvalidDataException("Invalid MagicTray settings file.");

            ApplyBackup(dto);
            ExtendedTools.Notify(L.T(
                "Настройки успешно импортированы и применены.",
                "Settings imported and applied successfully.",
                "设置已成功导入并应用。"));
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                L.T($"Не удалось загрузить настройки:\n{ex.Message}",
                    $"Failed to import settings:\n{ex.Message}",
                    $"导入设置失败：\n{ex.Message}"),
                "MagicTray", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    /// <summary>
    /// Формирует компактный отчёт о системе и состоянии MagicTray без серийных номеров
    /// и без пробуждения спящей dGPU.
    /// </summary>
    internal static string BuildDiagnosticsReport()
    {
        var sb = new StringBuilder();
        var version = Assembly.GetExecutingAssembly().GetName().Version?.ToString() ?? "?";
        string product = Convert.ToString(Registry.GetValue(@"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\BIOS", "SystemProductName", "")) ?? "?";
        string board = Convert.ToString(Registry.GetValue(@"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\BIOS", "BaseBoardProduct", "")) ?? "?";
        string biosVer = Convert.ToString(Registry.GetValue(@"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\BIOS", "BIOSVersion", "")) ?? "?";
        string cpuName = Convert.ToString(Registry.GetValue(@"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\CentralProcessor\0", "ProcessorNameString", "")) ?? "?";

        sb.AppendLine($"MagicTray: v{version} (Admin={ExtendedTools.IsAdmin()})");
        sb.AppendLine($"OS: {Environment.OSVersion.VersionString}");
        sb.AppendLine($"Model: {product.Trim()} | Board: {board.Trim()} | BIOS: {biosVer.Trim()}");
        sb.AppendLine($"CPU: {cpuName.Trim()}");
        sb.AppendLine($"dGPU: {GpuController.GetDgpuPowerState()} (HasDiscrete={GpuController.HasDiscreteGpu()}, AutoPower={GpuController.AutoPowerModeEnabled})");
        sb.AppendLine($"TurboBoost: {GpuController.TurboBoostMode}");
        sb.AppendLine($"PowerMode: Performance={HardwareSettings.PerformanceModeActive}, HUNTER={HardwareSettings.HunterModeActive}");
        sb.AppendLine($"BatteryLimit: {HardwareSettings.BatteryProtection?.ToString() ?? "?"} (Preferred={HardwareSettings.PreferredBatteryProtection?.ToString() ?? "?"}, ChargeOnceReturn={HardwareSettings.ChargeOnceReturnMode?.ToString() ?? "none"})");
        sb.AppendLine($"FnLock: Supported={HardwareSettings.FnLockSupported?.ToString() ?? "?"}, Enabled={HardwareSettings.FnLockEnabled?.ToString() ?? "?"}");
        sb.AppendLine($"Color: Preset={ExtendedTools.DisplayColorManager.CurrentPreset}, Custom={ExtendedTools.DisplayColorManager.CurrentCustomProfile ?? "none"}, ACM={ExtendedTools.DisplayColorManager.IsWindowsAcmEnabled()}");

        var health = ExtendedTools.BatteryHealthReader.Read();
        var live = ExtendedTools.BatteryHealthReader.ReadLiveStatus();
        if (health.HasValue)
            sb.AppendLine($"BatteryHealth: {health.Value.FullWh:F1}/{health.Value.DesignedWh:F1} Wh ({health.Value.HealthPercent}%), Cycles={health.Value.Cycles?.ToString() ?? "N/A"}");
        if (live.HasValue)
            sb.AppendLine($"BatteryLive: OnAC={live.Value.OnAc}, Charging={live.Value.IsCharging}, Power={(live.Value.Watts.HasValue ? $"{live.Value.Watts.Value:F1} W" : "N/A")}");

        return sb.ToString().TrimEnd();
    }

    internal static void CopyDiagnosticsToClipboard()
    {
        try
        {
            string report = BuildDiagnosticsReport();
            Clipboard.SetText(report);
            ExtendedTools.Notify(L.T(
                "Диагностика скопирована в буфер обмена (без серийных номеров).",
                "Diagnostics copied to clipboard (no serial numbers).",
                "诊断信息已复制到剪贴板（不含序列号）。"));
        }
        catch (Exception ex)
        {
            AppLog.Error("Failed to copy diagnostics", ex);
        }
    }
}
