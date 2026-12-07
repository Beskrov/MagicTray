using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace MagicTray;

/// <summary>
/// Экспорт и импорт всех настроек MagicTray в один JSON-файл, а также
/// сбор безопасного диагностического отчёта (без серийных номеров и пробуждения dGPU).
/// </summary>
internal static partial class SettingsBackupService
{
    private const string RegistryPath = @"Software\MagicTray";
    internal const string GitHubNewIssueUrl = "https://github.com/Beskrov/MagicTray/issues/new";

    [GeneratedRegex(@"[A-Za-z]:\\Users\\[^\\/\s""'<>|]+", RegexOptions.IgnoreCase)]
    private static partial Regex WindowsUserPathRegex();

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

    internal static void ShowBackupDialog(IWin32Window? owner = null)
    {
        using var form = new Form
        {
            Text = L.T("Экспорт и импорт настроек", "Export & Import Settings", "导出与导入设置"),
            FormBorderStyle = FormBorderStyle.FixedDialog,
            StartPosition = owner is null ? FormStartPosition.CenterScreen : FormStartPosition.CenterParent,
            MaximizeBox = false,
            MinimizeBox = false,
            TopMost = true,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink
        };
        form.Padding = ThemePalette.ScalePadding(form, 14);
        form.MinimumSize = ThemePalette.ScaleSize(form, 400, 0);

        var root = new TableLayoutPanel
        {
            ColumnCount = 1,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Fill
        };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));

        var lblInfo = new Label
        {
            Text = L.T(
                "Сохраняет или восстанавливает все параметры MagicTray: настройки из реестра, свои хоткеи, 5 профилей, автопрофили игр и цветовые профили.",
                "Back up or restore all MagicTray settings: registry preferences, custom hotkeys, 5 profiles, app auto-profiles, and color profiles.",
                "备份或恢复全部 MagicTray 设置：注册表参数、自定义快捷键、5 组方案、应用自动配置及色彩配置。"),
            MaximumSize = new Size(ThemePalette.Scale(form, 420), 0),
            AutoSize = true,
            Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 12)
        };

        var rowActions = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = true,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 10)
        };

        var btnExport = new Button
        {
            Text = L.T("Экспорт в файл (.json)…", "Export to file (.json)…", "导出到文件 (.json)…"),
            Tag = "primary",
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Padding = ThemePalette.ScalePadding(form, 10, 4, 10, 4),
            Margin = ThemePalette.ScalePadding(form, 0, 0, 8, 4)
        };
        btnExport.Click += (_, _) => ExportInteractive(form);

        var btnImport = new Button
        {
            Text = L.T("Импорт из файла (.json)…", "Import from file (.json)…", "从文件导入 (.json)…"),
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Padding = ThemePalette.ScalePadding(form, 10, 4, 10, 4),
            Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 4)
        };
        btnImport.Click += (_, _) => ImportInteractive(form);

        rowActions.Controls.AddRange(new Control[] { btnExport, btnImport });

        var rowClose = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.RightToLeft,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Fill,
            Margin = new Padding(0)
        };
        var btnClose = new Button
        {
            Text = L.T("Закрыть", "Close", "关闭"),
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Padding = ThemePalette.ScalePadding(form, 14, 3, 14, 3),
            DialogResult = DialogResult.OK
        };
        rowClose.Controls.Add(btnClose);

        root.Controls.Add(lblInfo, 0, 0);
        root.Controls.Add(rowActions, 0, 1);
        root.Controls.Add(rowClose, 0, 2);
        form.Controls.Add(root);
        form.AcceptButton = btnClose;
        form.CancelButton = btnClose;

        ThemePalette.Apply(form);
        ThemePalette.ClampFormToWorkingArea(form);
        if (owner is not null)
            form.ShowDialog(owner);
        else
            form.ShowDialog();
    }

    internal static string SanitizeDiagnosticsLine(string? line)
    {
        if (string.IsNullOrWhiteSpace(line))
            return string.Empty;

        string clean = WindowsUserPathRegex().Replace(line.Trim(), @"C:\Users\<user>");
        string user = Environment.UserName;
        if (!string.IsNullOrWhiteSpace(user) && user.Length >= 3)
        {
            clean = clean.Replace($@"\{user}\", @"\<user>\", StringComparison.OrdinalIgnoreCase);
            clean = clean.Replace($"/{user}/", "/<user>/", StringComparison.OrdinalIgnoreCase);
        }

        const int maxLen = 200;
        return clean.Length > maxLen ? clean[..maxLen] + "..." : clean;
    }

    private static string SafeReadRegString(string keyPath, string valueName, string fallback = "?")
    {
        try
        {
            return Convert.ToString(Registry.GetValue(keyPath, valueName, fallback))?.Trim() is { Length: > 0 } s
                ? s
                : fallback;
        }
        catch
        {
            return fallback;
        }
    }

    /// <summary>
    /// Формирует компактный отчёт о системе и состоянии MagicTray без серийных номеров,
    /// без личных путей/имени пользователя и без пробуждения спящей dGPU.
    /// </summary>
    internal static string BuildDiagnosticsReport()
    {
        var sb = new StringBuilder();
        var version = Assembly.GetExecutingAssembly().GetName().Version?.ToString() ?? "?";
        string product = SafeReadRegString(@"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\BIOS", "SystemProductName");
        string board = SafeReadRegString(@"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\BIOS", "BaseBoardProduct");
        string biosVer = SafeReadRegString(@"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\BIOS", "BIOSVersion");
        string sku = SafeReadRegString(@"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\BIOS", "SystemSKU", "none");
        string cpuName = SafeReadRegString(@"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\CentralProcessor\0", "ProcessorNameString");
        string deviceTypeEx = SafeReadRegString(@"HKEY_LOCAL_MACHINE\SOFTWARE\HONOR\BIOS", "DeviceTypeEx", "");
        if (string.IsNullOrEmpty(deviceTypeEx))
            deviceTypeEx = SafeReadRegString(@"HKEY_LOCAL_MACHINE\SOFTWARE\Huawei\BIOS", "DeviceTypeEx", "none");
        string cVersion = SafeReadRegString(@"HKEY_LOCAL_MACHINE\SOFTWARE\HONOR\BIOS", "CVersion", "");
        if (string.IsNullOrEmpty(cVersion))
            cVersion = SafeReadRegString(@"HKEY_LOCAL_MACHINE\SOFTWARE\Huawei\BIOS", "CVersion", "none");

        var uiCulture = CultureInfo.CurrentUICulture;
        sb.AppendLine($"MagicTray: v{version} (Admin={ExtendedTools.IsAdmin()}, Lang={L.Detect(uiCulture)}/{uiCulture.Name}, Theme={ThemePalette.Mode}/Dark={ThemePalette.Current.IsDark}, Startup={StartupManager.IsEnabled})");
        sb.AppendLine($"Runtime: {RuntimeInformation.FrameworkDescription} | OS: {Environment.OSVersion.VersionString}");
        sb.AppendLine($"Model: {product} | Board: {board} | BIOS: {biosVer} | SKU: {sku}");
        sb.AppendLine($"HonorBiosIds: DeviceTypeEx={deviceTypeEx}, CVersion={cVersion}");

        try
        {
            var hw = HardwareCapabilities.Current;
            bool hasAls = AmbientLightSensor.IsSensorAvailable();
            sb.AppendLine($"Hardware: Vendor={hw.Vendor}, Archetype={hw.Archetype}, CpuVendor={hw.CpuVendor}, Igpu={hw.IgpuVendor}, HonorWmi={hw.HasHonorWmi}, Win5Modes={hw.SupportsHonorWinModes}, Goodix={hw.HasGoodixTouchpad}, SpatialApo={hw.HasSpatialAudioApo}, MagCam={hw.HasMagneticCamera}, ALS={hasAls}");
        }
        catch
        {
            sb.AppendLine("Hardware: unavailable");
        }

        sb.AppendLine($"CPU: {cpuName}");

        try
        {
            int displayCount = Screen.AllScreens.Length;
            var primary = Screen.PrimaryScreen?.Bounds ?? Rectangle.Empty;
            int dpiPct = 100;
            try
            {
                using var g = Graphics.FromHwnd(IntPtr.Zero);
                dpiPct = (int)Math.Round(g.DpiX / 96f * 100f);
            }
            catch { }

            int curHz = GpuController.GetCurrentRefreshRate();
            var hw = HardwareCapabilities.Current;
            var colorInfo = ExtendedTools.DisplayColorManager.GetSelfCheckInfo();
            sb.AppendLine($"Display: Count={displayCount}, Primary={primary.Width}x{primary.Height}@{dpiPct}%, Refresh={curHz}Hz ({hw.MinRefreshHz}..{hw.MaxRefreshHz}Hz), BuiltInActive={colorInfo.PanelActive}, Pipeline={colorInfo.Pipeline?.ToString() ?? "N/A"}, Label={colorInfo.MenuLabel}");
        }
        catch
        {
            sb.AppendLine("Display: unavailable");
        }

        try
        {
            var hw = HardwareCapabilities.Current;
            string gpuName = string.IsNullOrWhiteSpace(hw.DiscreteGpuName) ? "none" : hw.DiscreteGpuName;
            sb.AppendLine($"dGPU: {GpuController.GetDgpuPowerState()} (HasDiscrete={hw.HasDiscreteNvidiaGpu}, Name={gpuName}, MonitorOnNvidia={GpuController.HasMonitorOnNvidia()}, AutoPower={GpuController.AutoPowerModeEnabled})");
        }
        catch
        {
            sb.AppendLine("dGPU: unavailable");
        }

        string powerMaskText = HardwareSettings.PowerModeMask is int mask ? $"0x{mask:X}" : "?";
        sb.AppendLine($"Power: TurboBoost={GpuController.TurboBoostMode}, Performance={HardwareSettings.PerformanceModeActive}, HUNTER={HardwareSettings.HunterModeActive}, PowerModeMask={powerMaskText}, ActiveBiosMode={HardwareSettings.ActiveBiosPowerModeCode?.ToString() ?? "?"}");
        sb.AppendLine($"BatteryLimit: {HardwareSettings.BatteryProtection?.ToString() ?? "?"} (Preferred={HardwareSettings.PreferredBatteryProtection?.ToString() ?? "?"}, ChargeOnceReturn={HardwareSettings.ChargeOnceReturnMode?.ToString() ?? "none"}) | ChargeTurbo: Supported={HardwareSettings.ChargeTurboSupported?.ToString() ?? "?"}, Proto={HardwareSettings.ChargeTurboProtocol?.ToString() ?? "?"}, Enabled={HardwareSettings.ChargeTurboEnabled?.ToString() ?? "?"}");
        sb.AppendLine($"Input: FnLock(Supported={HardwareSettings.FnLockSupported?.ToString() ?? "?"}, Enabled={HardwareSettings.FnLockEnabled?.ToString() ?? "?"}), FnKeys(F10={GpuController.GetFnKeyAction("F10")}, F11={GpuController.GetFnKeyAction("F11")}, F12={GpuController.GetFnKeyAction("F12")}), OsdInstalled={DriverUpdateService.IsOsdInstalled()}, CustomHotkeys={CustomHotkeyManager.GetConfiguredSummary().Count}");

        try
        {
            var compat = PcManagerCompatService.DetectLive();
            var mode = HardwareSettings.PcManagerCompatMode;
            bool installed = PcManagerCompatService.IsOfficialManagerInstalled();
            bool yieldFn = PcManagerCompatService.ShouldYieldForMode(mode, compat.Detected);
            string procs = compat.Detected && compat.MatchedProcesses.Count > 0 ? string.Join(", ", compat.MatchedProcesses) : "none";
            sb.AppendLine($"PcManagerCompat: Mode={mode}, Installed={installed}, Detected={compat.Detected} ({procs}), YieldingFn={yieldFn}");
        }
        catch
        {
            sb.AppendLine("PcManagerCompat: unavailable");
        }

        string colorPresetLabel = ExtendedTools.DisplayColorManager.SupportsBuiltInPresets()
            ? ExtendedTools.DisplayColorManager.CurrentPreset.ToString()
            : "Hidden (non-LHC90E2)";
        sb.AppendLine($"Color: Preset={colorPresetLabel}, Custom={ExtendedTools.DisplayColorManager.CurrentCustomProfile ?? "none"}, ACM={ExtendedTools.DisplayColorManager.IsWindowsAcmEnabled()}, ShadowBoost={DisplayShadowBoostController.CurrentLevel}");

        var health = ExtendedTools.BatteryHealthReader.Read();
        var live = ExtendedTools.BatteryHealthReader.ReadLiveStatus();
        if (health.HasValue)
            sb.AppendLine($"BatteryHealth: {health.Value.FullWh:F1}/{health.Value.DesignedWh:F1} Wh ({health.Value.HealthPercent}%), Cycles={health.Value.Cycles?.ToString() ?? "N/A"}");
        if (live.HasValue)
            sb.AppendLine($"BatteryLive: OnAC={live.Value.OnAc}, Charging={live.Value.IsCharging}, Power={(live.Value.Watts.HasValue ? $"{live.Value.Watts.Value:F1} W" : "N/A")}");

        try
        {
            if (File.Exists(AppLog.FilePath))
            {
                var recentErrors = File.ReadLines(AppLog.FilePath)
                    .Where(l => l.Contains("[ERROR]", StringComparison.Ordinal))
                    .TakeLast(6)
                    .Select(SanitizeDiagnosticsLine)
                    .Where(l => !string.IsNullOrEmpty(l))
                    .ToList();
                if (recentErrors.Count > 0)
                {
                    sb.AppendLine("RecentErrors:");
                    foreach (var err in recentErrors)
                        sb.AppendLine($"  {err}");
                }
                else
                {
                    sb.AppendLine("RecentErrors: none");
                }
            }
            else
            {
                sb.AppendLine("RecentErrors: none");
            }
        }
        catch
        {
            sb.AppendLine("RecentErrors: unavailable");
        }

        return sb.ToString().TrimEnd();
    }

    internal static void CopyDiagnosticsToClipboard(IWin32Window? owner = null, bool offerOpenIssues = true)
    {
        try
        {
            string report = BuildDiagnosticsReport();
            Clipboard.SetText(report);
            if (!offerOpenIssues)
            {
                ExtendedTools.Notify(L.T(
                    "Диагностика скопирована в буфер обмена (без серийных номеров).",
                    "Diagnostics copied to clipboard (no serial numbers).",
                    "诊断信息已复制到剪贴板（不含序列号）。"));
                return;
            }

            var answer = MessageBox.Show(
                owner,
                L.T(
                    "Диагностика скопирована в буфер обмена (без серийных номеров и личных данных).\n\n" +
                    "Открыть страницу GitHub, чтобы создать тему о проблеме и сразу вставить туда этот отчёт?",
                    "Diagnostics copied to clipboard (no serial numbers or personal data).\n\n" +
                    "Open the GitHub Issues page so you can create an issue and paste this report?",
                    "诊断报告已复制到剪贴板（不含序列号与个人隐私信息）。\n\n" +
                    "是否立即打开 GitHub 问题反馈页面以便创建议题并粘贴该报告？"),
                "MagicTray",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Information);

            if (answer == DialogResult.Yes)
            {
                using var _ = Process.Start(new ProcessStartInfo(GitHubNewIssueUrl) { UseShellExecute = true });
            }
        }
        catch (Exception ex)
        {
            AppLog.Error("Failed to copy diagnostics", ex);
        }
    }
}
