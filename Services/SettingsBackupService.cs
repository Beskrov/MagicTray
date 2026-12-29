using System.ComponentModel;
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
    internal sealed record DisplayMetricInfo(
        string DeviceName,
        bool IsPrimary,
        int PhysicalWidth,
        int PhysicalHeight,
        int LogicalWidth,
        int LogicalHeight,
        int ScalePercent,
        int RefreshHz);

    private const int EnumCurrentSettings = -1;
    private const uint MonitorDefaultToNearest = 2;
    private const int MdtEffectiveDpi = 0;
    private static readonly IntPtr DpiAwarenessContextPerMonitorAwareV2 = new(-4);

    [StructLayout(LayoutKind.Sequential)]
    private struct PointStruct
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DevModeW
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string dmDeviceName;
        public ushort dmSpecVersion, dmDriverVersion, dmSize, dmDriverExtra;
        public uint dmFields;
        public int dmPositionX, dmPositionY;
        public uint dmDisplayOrientation, dmDisplayFixedOutput;
        public short dmColor, dmDuplex, dmYResolution, dmTTOption, dmCollate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string dmFormName;
        public ushort dmLogPixels;
        public uint dmBitsPerPel, dmPelsWidth, dmPelsHeight, dmDisplayFlags, dmDisplayFrequency;
        public uint dmICMMethod, dmICMIntent, dmMediaType, dmDitherType, dmReserved1, dmReserved2, dmPanningWidth, dmPanningHeight;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr SetThreadDpiAwarenessContext(IntPtr dpiContext);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromPoint(PointStruct pt, uint dwFlags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool EnumDisplaySettingsW(string? lpszDeviceName, int iModeNum, ref DevModeW lpDevMode);

    [DllImport("shcore.dll")]
    private static extern int GetDpiForMonitor(IntPtr hmonitor, int dpiType, out uint dpiX, out uint dpiY);

    internal static IReadOnlyList<DisplayMetricInfo> CaptureDisplayMetrics()
    {
        var list = new List<DisplayMetricInfo>();
        IntPtr prevContext = IntPtr.Zero;
        bool switchedContext = false;

        try
        {
            try
            {
                prevContext = SetThreadDpiAwarenessContext(DpiAwarenessContextPerMonitorAwareV2);
                switchedContext = prevContext != IntPtr.Zero;
            }
            catch
            {
            }

            foreach (var screen in Screen.AllScreens)
            {
                var dm = new DevModeW { dmSize = (ushort)Marshal.SizeOf<DevModeW>() };
                bool hasMode = false;
                try { hasMode = EnumDisplaySettingsW(screen.DeviceName, EnumCurrentSettings, ref dm); } catch { }

                int physW = hasMode && dm.dmPelsWidth > 0 ? (int)dm.dmPelsWidth : screen.Bounds.Width;
                int physH = hasMode && dm.dmPelsHeight > 0 ? (int)dm.dmPelsHeight : screen.Bounds.Height;
                int hz = hasMode && dm.dmDisplayFrequency > 0 ? (int)dm.dmDisplayFrequency : 0;

                int scalePct = 100;
                try
                {
                    int centerX = hasMode && dm.dmPelsWidth > 0
                        ? dm.dmPositionX + physW / 2
                        : screen.Bounds.Left + screen.Bounds.Width / 2;
                    int centerY = hasMode && dm.dmPelsHeight > 0
                        ? dm.dmPositionY + physH / 2
                        : screen.Bounds.Top + screen.Bounds.Height / 2;
                    IntPtr hMon = MonitorFromPoint(new PointStruct { X = centerX, Y = centerY }, MonitorDefaultToNearest);
                    if (hMon != IntPtr.Zero && GetDpiForMonitor(hMon, MdtEffectiveDpi, out uint dpiX, out _) == 0 && dpiX > 0)
                        scalePct = Math.Max(100, (int)Math.Round(dpiX / 96.0 * 100.0));
                }
                catch
                {
                }

                int logicalW = (int)Math.Round(physW * 100.0 / scalePct);
                int logicalH = (int)Math.Round(physH * 100.0 / scalePct);
                string cleanName = screen.DeviceName.StartsWith(@"\\.\", StringComparison.Ordinal)
                    ? screen.DeviceName[4..]
                    : screen.DeviceName;

                list.Add(new DisplayMetricInfo(cleanName, screen.Primary, physW, physH, logicalW, logicalH, scalePct, hz));
            }
        }
        finally
        {
            if (switchedContext)
            {
                try { _ = SetThreadDpiAwarenessContext(prevContext); } catch { }
            }
        }

        return list;
    }

    internal static string FormatDisplayMetricsSummary(IReadOnlyList<DisplayMetricInfo> displays)
    {
        if (displays.Count == 0)
            return "none";

        return string.Join(", ", displays.Select(d =>
        {
            string star = d.IsPrimary ? "*" : string.Empty;
            string hzPart = d.RefreshHz > 0 ? $"/{d.RefreshHz}Hz" : string.Empty;
            return $"{d.DeviceName}{star}:{d.PhysicalWidth}x{d.PhysicalHeight}@{d.ScalePercent}%{hzPart}";
        }));
    }

    internal const string GitHubNewIssueUrl = "https://github.com/Beskrov/MagicTray/issues/new";

    [GeneratedRegex(@"[A-Za-z]:\\Users\\[^\\/\s""'<>|]+", RegexOptions.IgnoreCase)]
    private static partial Regex WindowsUserPathRegex();

    private static readonly HashSet<string> ExcludedRegistryValues = new(StringComparer.OrdinalIgnoreCase)
    {
        "PendingHardwareCommand",
        "HardwareCommandResult",
        "SensorSnapshot",
        "ChargeOnceReturnMode",
        "ChargeOnceSeenAc",
        "ChargeOnceFullReachedUtc",
        "AutoBatteryRestoreState",
        "TrayIconAutoPromotedPath",
        "LastBiosVersion",
        "LastProfilesHardwareKey",
        "PowerModeMask",
        "ActiveBiosPowerModeCode",
        "ChargeTurboProtocol"
    };

    internal static bool IsExcludedRegistryValue(string name)
        => string.IsNullOrWhiteSpace(name)
           || ExcludedRegistryValues.Contains(name)
           || name.EndsWith("Supported", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Возвращает список путей/действий запуска внешних программ из импортируемого JSON,
    /// чтобы предупредить пользователя перед применением чужого файла настроек.
    /// </summary>
    internal static IReadOnlyList<string> FindExecutableEntriesInBackup(SettingsBackupDto dto)
    {
        var found = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void AddIfNew(string entry)
        {
            string trimmed = entry.Trim();
            if (!string.IsNullOrWhiteSpace(trimmed) && seen.Add(trimmed))
                found.Add(trimmed);
        }

        if (dto.RegistryValues is not null)
        {
            foreach (var (name, entry) in dto.RegistryValues)
            {
                if (name.StartsWith("FnKey_", StringComparison.OrdinalIgnoreCase)
                    && name.EndsWith("_Exe", StringComparison.OrdinalIgnoreCase)
                    && !string.IsNullOrWhiteSpace(entry?.Value))
                {
                    AddIfNew($"{name}: {entry.Value}");
                }
            }
        }

        if (!string.IsNullOrWhiteSpace(dto.CustomHotkeysJson))
        {
            try
            {
                using var doc = JsonDocument.Parse(dto.CustomHotkeysJson);
                if (doc.RootElement.ValueKind == JsonValueKind.Array)
                {
                    foreach (var item in doc.RootElement.EnumerateArray())
                    {
                        string? actionId = item.TryGetProperty("ActionId", out var a) ? a.GetString() : null;
                        string? exePath = item.TryGetProperty("ExePath", out var e) ? e.GetString() : null;
                        if (string.Equals(actionId, "run_app", StringComparison.OrdinalIgnoreCase)
                            || !string.IsNullOrWhiteSpace(exePath))
                        {
                            AddIfNew($"Hotkey ({actionId ?? "run_app"}): {exePath ?? ""}");
                        }
                    }
                }
            }
            catch { }
        }

        if (!string.IsNullOrWhiteSpace(dto.SystemProfilesJson))
        {
            try
            {
                using var doc = JsonDocument.Parse(dto.SystemProfilesJson);
                if (doc.RootElement.ValueKind == JsonValueKind.Array)
                {
                    foreach (var item in doc.RootElement.EnumerateArray())
                    {
                        if (item.TryGetProperty("LaunchApps", out var apps) && apps.ValueKind == JsonValueKind.Array)
                        {
                            foreach (var app in apps.EnumerateArray())
                            {
                                var val = app.GetString();
                                if (!string.IsNullOrWhiteSpace(val))
                                    AddIfNew($"Profile LaunchApp: {val}");
                            }
                        }
                    }
                }
            }
            catch { }
        }

        return found;
    }

    private static string AppDataDir => AppPaths.DataDir;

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
        public bool OfferCheckupOnPortableStart { get; set; }
        public bool AutoOpenCheckupOnPortableStart { get; set; }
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
            foreach (var (name, (kind, raw)) in AppSettingsStore.EnumerateValues())
            {
                if (IsExcludedRegistryValue(name))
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
        catch (Exception ex)
        {
            AppLog.Error("Settings export read failed", ex);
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

    private const int MaxBackupStringLength = 65_536;

    private static readonly Dictionary<string, (int Min, int Max)> NumericDwordBounds = new(StringComparer.OrdinalIgnoreCase)
    {
        ["BatteryChargeStart"] = (20, 99),
        ["BatteryChargeEnd"] = (30, 100),
        ["AutoBatteryBrightnessPercent"] = (5, 100),
        ["GpuOcCoreMhz"] = (-500, 400),
        ["GpuOcMemMhz"] = (-500, 1500),
        ["GpuClockLimitMhz"] = (0, 4000),
        ["KeyboardBacklightTimeout"] = (0, 3600),
        ["TrayHeaderMode"] = (0, 10),
        ["AppLanguage"] = (0, 10),
        ["ThemeMode"] = (0, 10),
        ["PcManagerCompatMode"] = (0, 10),
        ["PopupTabPosition"] = (0, 10),
        ["HoverCardStyle"] = (0, 10),
        ["TrayIconStyle"] = (0, 20),
        ["SmartBacklightLuxThreshold"] = (0, 5000),
        ["SmartBacklightTimeoutSeconds"] = (5, 3600)
    };

    internal static bool TryValidateBackupRegistryEntry(
        string name,
        RegistryEntryDto? entry,
        out object? validatedValue,
        out RegistryValueKind kind)
    {
        validatedValue = null;
        kind = RegistryValueKind.String;

        if (string.IsNullOrWhiteSpace(name) || name.Length > 256 || IsExcludedRegistryValue(name) || entry is null)
            return false;

        string raw = entry.Value ?? string.Empty;
        if (raw.Length > MaxBackupStringLength)
            return false;

        switch (entry.Kind)
        {
            case nameof(RegistryValueKind.DWord):
                if (!int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out int i))
                    return false;
                if (NumericDwordBounds.TryGetValue(name, out var bounds) && (i < bounds.Min || i > bounds.Max))
                    return false;
                validatedValue = i;
                kind = RegistryValueKind.DWord;
                return true;

            case nameof(RegistryValueKind.QWord):
                if (!long.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out long l))
                    return false;
                validatedValue = l;
                kind = RegistryValueKind.QWord;
                return true;

            case nameof(RegistryValueKind.ExpandString):
                validatedValue = raw;
                kind = RegistryValueKind.ExpandString;
                return true;

            case nameof(RegistryValueKind.String):
            case null:
            case "":
                validatedValue = raw;
                kind = RegistryValueKind.String;
                return true;

            default:
                return false;
        }
    }

    private static bool IsValidJsonPayload(string? json)
    {
        if (string.IsNullOrWhiteSpace(json) || json.Length > 2 * 1024 * 1024)
            return false;
        try
        {
            using var _ = JsonDocument.Parse(json);
            return true;
        }
        catch
        {
            return false;
        }
    }

    internal static void ApplyBackup(SettingsBackupDto dto)
    {
        int skipped = 0;
        if (dto.RegistryValues is not null)
        {
            foreach (var (name, entry) in dto.RegistryValues)
            {
                if (!TryValidateBackupRegistryEntry(name, entry, out var validatedValue, out var kind) || validatedValue is null)
                {
                    if (!IsExcludedRegistryValue(name))
                        skipped++;
                    continue;
                }

                AppSettingsStore.SetValue(name, validatedValue, kind);
            }
        }

        Directory.CreateDirectory(AppDataDir);
        if (dto.CustomHotkeysJson is not null)
        {
            if (IsValidJsonPayload(dto.CustomHotkeysJson))
            {
                AtomicFileWriter.WriteAllTextAtomic(Path.Combine(AppDataDir, "custom_hotkeys.json"), dto.CustomHotkeysJson);
                CustomHotkeyManager.ReloadFromDisk();
            }
            else
            {
                skipped++;
            }
        }

        if (dto.AppProfilesJson is not null)
        {
            if (IsValidJsonPayload(dto.AppProfilesJson))
                AtomicFileWriter.WriteAllTextAtomic(Path.Combine(AppDataDir, "app_profiles.json"), dto.AppProfilesJson);
            else
                skipped++;
        }

        if (dto.SystemProfilesJson is not null)
        {
            if (IsValidJsonPayload(dto.SystemProfilesJson))
                AtomicFileWriter.WriteAllTextAtomic(SystemProfileService.ConfigPath, dto.SystemProfilesJson);
            else
                skipped++;
        }

        if (dto.CustomColorProfiles is { Count: > 0 })
        {
            var validProfiles = dto.CustomColorProfiles
                .Where(p => !string.IsNullOrWhiteSpace(p) && p.Length <= 260 && !p.Contains('\r') && !p.Contains('\n'))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
            if (validProfiles.Length > 0)
            {
                AtomicFileWriter.WriteAllTextAtomic(
                    Path.Combine(AppDataDir, "custom_color_profiles.txt"),
                    string.Join(Environment.NewLine, validProfiles));
            }
        }

        if (skipped > 0)
            AppLog.Info($"SettingsBackupService.ApplyBackup skipped {skipped} invalid or out-of-range entry(ies).");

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
        if ((ThemePalette.ResolveSafeOwner(owner) is { } safeOwner ? sfd.ShowDialog(safeOwner) : sfd.ShowDialog()) != DialogResult.OK)
            return;

        try
        {
            var json = SerializeBackup(CaptureCurrent());
            AtomicFileWriter.WriteAllTextAtomic(sfd.FileName, json);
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
        if ((ThemePalette.ResolveSafeOwner(owner) is { } safeOwner ? ofd.ShowDialog(safeOwner) : ofd.ShowDialog()) != DialogResult.OK)
            return;

        try
        {
            var json = File.ReadAllText(ofd.FileName, Encoding.UTF8);
            var dto = DeserializeBackup(json);
            if (dto is null || dto.FormatVersion <= 0)
                throw new InvalidDataException("Invalid MagicTray settings file.");

            var execEntries = FindExecutableEntriesInBackup(dto);
            if (execEntries.Count > 0)
            {
                string preview = string.Join(Environment.NewLine, execEntries.Take(5).Select(x => $"• {x}"));
                if (execEntries.Count > 5)
                    preview += Environment.NewLine + L.T($"… и ещё {execEntries.Count - 5}", $"… and {execEntries.Count - 5} more", $"… 以及另外 {execEntries.Count - 5} 项");
                var confirm = MessageBox.Show(
                    owner,
                    L.T(
                        $"Внимание: файл настроек содержит запуск сторонних программ ({execEntries.Count}):\n\n{preview}\n\nИмпортируйте чужие файлы настроек только из доверенных источников. Продолжить импорт?",
                        $"Warning: this settings file contains external program launch entries ({execEntries.Count}):\n\n{preview}\n\nOnly import settings files from trusted sources. Continue importing?",
                        $"警告：此设置文件包含外部程序启动项（共 {execEntries.Count} 项）：\n\n{preview}\n\n请仅导入来自可信来源的设置文件。确定继续导入吗？"),
                    "MagicTray",
                    MessageBoxButtons.YesNo,
                    MessageBoxIcon.Warning);
                if (confirm != DialogResult.Yes)
                    return;
            }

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
        _ = ThemePalette.ShowDialogSafe(form, owner);
    }

    internal static Form BuildUnifiedBackupFormForTest()
        => CreateUnifiedBackupFormCore(owner: null, notify: null);

    internal static void ShowUnifiedBackupDialog(IWin32Window? owner = null, Action<string>? notify = null)
    {
        using var form = CreateUnifiedBackupFormCore(owner, notify);
        _ = ThemePalette.ShowDialogSafe(form, owner);
    }

    private static Form CreateUnifiedBackupFormCore(IWin32Window? owner, Action<string>? notify)
    {
        var form = new Form
        {
            Text = L.T("MagicTray — Бэкап и восстановление", "MagicTray — Backup & Restore", "MagicTray — 备份与还原"),
            FormBorderStyle = FormBorderStyle.FixedDialog,
            StartPosition = owner is null ? FormStartPosition.CenterScreen : FormStartPosition.CenterParent,
            MaximizeBox = false,
            MinimizeBox = false,
            ShowInTaskbar = false,
            TopMost = true,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink
        };
        form.Padding = ThemePalette.ScalePadding(form, 14);
        form.MinimumSize = ThemePalette.ScaleSize(form, 440, 0);

        var root = new TableLayoutPanel
        {
            ColumnCount = 1,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Fill
        };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));

        int maxTextW = ThemePalette.Scale(form, 440);
        int row = 0;

        void AddBackupBlock(string title, string desc, string btnText, Action onClick, string? btnTag = null)
        {
            var card = new TableLayoutPanel
            {
                ColumnCount = 1,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Tag = "card",
                Padding = ThemePalette.ScalePadding(form, 10, 8, 10, 8),
                Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 8)
            };
            card.Controls.Add(new Label
            {
                Text = title,
                Font = ThemePalette.BoldFont,
                AutoSize = true,
                MaximumSize = new Size(maxTextW, 0),
                Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 3)
            }, 0, 0);
            card.Controls.Add(new Label
            {
                Text = desc,
                Font = ThemePalette.SmallFont,
                Tag = "muted",
                AutoSize = true,
                MaximumSize = new Size(maxTextW, 0),
                Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 6)
            }, 0, 1);
            var btn = new Button
            {
                Text = btnText,
                Tag = btnTag,
                Font = ThemePalette.SmallFont,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Padding = ThemePalette.ScalePadding(form, 10, 4, 10, 4)
            };
            btn.Click += (_, _) => onClick();
            card.Controls.Add(btn, 0, 2);
            root.Controls.Add(card, 0, row++);
        }

        AddBackupBlock(
            L.T("1. Бэкап настроек MagicTray (.json)", "1. MagicTray Settings Backup (.json)", "1. MagicTray 设置备份 (.json)"),
            L.T("Экспорт и импорт всех параметров программы: режимов, хоткеев, 5 профилей, автопрофилей игр и цветовых профилей.",
                "Export and import all app preferences: hotkeys, 5 profiles, app rules, and ICC presets.",
                "导出或导入全部应用设置：快捷键、5 组方案、应用自动规则与色彩配置。"),
            L.T("Экспорт / импорт настроек…", "Export / import settings…", "导出 / 导入设置…"),
            () => ShowBackupDialog(form),
            "primary");

        AddBackupBlock(
            L.T("2. Бэкап драйверов и калибровки (.zip)", "2. Drivers & Display Calibration Backup (.zip)", "2. 驱动与屏幕校色备份 (.zip)"),
            L.T("Сохраняет сторонние драйверы Windows и заводские цветовые профили экрана в ZIP-архив для чистой переустановки ОС.",
                "Archives third-party Windows drivers and display calibration ICC profiles into a portable .zip.",
                "将第三方驱动程序与屏幕校色 ICC 文件打包保存为 .zip。"),
            L.T("Сохранить бэкап драйверов…", "Backup drivers (.zip)…", "备份驱动 (.zip)…"),
            () =>
            {
                form.Close();
                ExtendedTools.DriverBackupTool.RunBackupInteractive();
            });

        AddBackupBlock(
            L.T("3. Бэкап системы (Windows)", "3. Windows System Backup", "3. Windows 系统备份"),
            L.T("Открывает встроенный инструмент Windows для создания полного образа системы или восстановления файлов.",
                "Opens built-in Windows Backup & Restore to create a full system image.",
                "打开 Windows 内置“备份和还原”工具以创建系统映像。"),
            L.T("Открыть бэкап системы…", "Open Windows backup…", "打开系统备份…"),
            () =>
            {
                form.Close();
                ExtendedTools.OpenWindowsSystemBackup(notify);
            });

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
        root.Controls.Add(rowClose, 0, row);

        form.Controls.Add(root);
        form.AcceptButton = btnClose;
        form.CancelButton = btnClose;

        ThemePalette.Apply(form);
        ThemePalette.EnsureFormFitsContent(form);
        form.Shown += (_, _) => ThemePalette.EnsureFormFitsContent(form);
        form.DpiChanged += (_, _) => ThemePalette.EnsureFormFitsContent(form);
        return form;
    }

    internal static string SanitizeDiagnosticsLine(string? line)
    {
        if (string.IsNullOrWhiteSpace(line))
            return string.Empty;

        string clean = WindowsUserPathRegex().Replace(line.Trim(), @"C:\Users\<user>");
        clean = LaptopCheckupService.SanitizeReportText(clean);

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

    internal static string ClassifyWindowsPowerScheme(Guid? schemeGuid)
    {
        if (!schemeGuid.HasValue)
            return "Unknown";

        return schemeGuid.Value.ToString("D").ToLowerInvariant() switch
        {
            "381b4222-f694-41f0-9685-ff5bb260df2e" => "Balanced",
            "8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c" => "HighPerformance",
            "a1841308-3541-4fab-bc81-f71556f20b4a" => "PowerSaver",
            "e9a42b02-d5df-448d-aa00-03f14749eb61" => "UltimatePerformance",
            _ => "Custom"
        };
    }

    internal static bool IsRelevantDiagnosticEventLine(string? line)
    {
        if (string.IsNullOrWhiteSpace(line) || !line.Contains("[INFO]", StringComparison.Ordinal))
            return false;

        return line.Contains("AutoPower:", StringComparison.Ordinal)
            || line.Contains("Display turned on", StringComparison.Ordinal)
            || line.Contains("SetDgpuStateDirect", StringComparison.Ordinal)
            || line.Contains("PowerMode", StringComparison.Ordinal)
            || line.Contains("ChangeDisplaySettingsEx", StringComparison.Ordinal)
            || line.Contains("NvidiaService", StringComparison.Ordinal)
            || line.Contains("NVAPI SetPstates20", StringComparison.Ordinal)
            || line.Contains("Unhandled HONOR WMI event", StringComparison.Ordinal);
    }

    private static string DescribeProfilesSummary()
    {
        string activeTriggers = "none";
        try
        {
            if (File.Exists(SystemProfileService.ConfigPath))
            {
                var list = JsonSerializer.Deserialize<List<SystemProfileService.SystemProfile>>(
                    File.ReadAllText(SystemProfileService.ConfigPath));
                if (list is { Count: > 0 })
                {
                    var flags = new HashSet<string>(StringComparer.Ordinal);
                    foreach (var p in list)
                    {
                        if (!p.Enabled || p.Triggers == ProfileTrigger.None)
                            continue;
                        foreach (ProfileTrigger flag in Enum.GetValues<ProfileTrigger>())
                        {
                            if (flag != ProfileTrigger.None && p.Triggers.HasFlag(flag))
                                flags.Add(flag.ToString());
                        }
                    }
                    if (flags.Count > 0)
                        activeTriggers = string.Join(", ", flags.OrderBy(x => x, StringComparer.Ordinal));
                }
            }
        }
        catch
        {
            activeTriggers = "unavailable";
        }

        string appProf = "0/0";
        try
        {
            string appPath = Path.Combine(AppDataDir, "app_profiles.json");
            if (File.Exists(appPath))
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(appPath));
                if (doc.RootElement.ValueKind == JsonValueKind.Array)
                {
                    int total = 0, enabled = 0;
                    foreach (var item in doc.RootElement.EnumerateArray())
                    {
                        total++;
                        if (item.TryGetProperty("Enabled", out var en) && en.ValueKind == JsonValueKind.True)
                            enabled++;
                    }
                    appProf = $"{enabled}/{total}";
                }
            }
        }
        catch
        {
            appProf = "unavailable";
        }

        return $"Scenarios={SystemProfileService.ScenariosEnabled}, ActiveTriggers={activeTriggers}, AppProfiles={appProf}";
    }

    /// <summary>
    /// Формирует компактный отчёт о системе и состоянии MagicTray без серийных номеров,
    /// без личных путей/имени пользователя, без названий игр и без пробуждения спящей dGPU.
    /// При <paramref name="includeAdminData"/> = true (и правах администратора) дополняется живым опросом BIOS/WMI и служб.
    /// </summary>
    internal static string BuildDiagnosticsReport(bool includeAdminData = false)
    {
        bool adminModeActive = includeAdminData && ExtendedTools.IsAdmin();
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
        sb.AppendLine($"MagicTray: v{version} (Admin={ExtendedTools.IsAdmin()}, DiagMode={(adminModeActive ? "Admin" : "Standard")}, Portable={AppPaths.IsPortable}, SafeMode={SafeModeService.IsSafeMode}, ShiftSafe={SafeModeService.IsShiftSafeStartup}, Lang={L.Detect(uiCulture)}/{uiCulture.Name}, Theme={ThemePalette.Mode}/Dark={ThemePalette.Current.IsDark}, Startup={StartupManager.IsEnabled}, StartupMatchesExe={StartupManager.IsRegisteredForCurrentPath()})");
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

        bool externalDisplayPresent = false;
        try
        {
            var displays = CaptureDisplayMetrics();
            int displayCount = displays.Count > 0 ? displays.Count : Screen.AllScreens.Length;
            var prim = displays.FirstOrDefault(d => d.IsPrimary) ?? displays.FirstOrDefault();
            string primaryText = prim is not null
                ? $"{prim.PhysicalWidth}x{prim.PhysicalHeight}@{prim.ScalePercent}% (logical {prim.LogicalWidth}x{prim.LogicalHeight})"
                : $"{(Screen.PrimaryScreen?.Bounds.Width ?? 0)}x{(Screen.PrimaryScreen?.Bounds.Height ?? 0)}@100%";
            string screensSummary = FormatDisplayMetricsSummary(displays);

            int curHz = GpuController.GetCurrentRefreshRate();
            var hw = HardwareCapabilities.Current;
            var colorInfo = ExtendedTools.DisplayColorManager.GetSelfCheckInfo();
            externalDisplayPresent = displayCount >= 2 || (displayCount == 1 && !colorInfo.PanelActive);
            bool drrSupp = GpuController.IsDynamicRefreshRateSupported();
            bool drrOn = drrSupp && GpuController.IsDynamicRefreshRateEnabled();
            bool alsBrightSupp = GpuController.IsAdaptiveBrightnessSupported();
            bool? alsBrightOn = alsBrightSupp ? GpuController.GetAdaptiveBrightnessEnabled() : null;
            int bright = BrightnessController.GetCurrentBrightness();
            string brightText = bright >= 0 ? $"{bright}%" : "N/A";
            sb.AppendLine($"Display: Count={displayCount}, Primary={primaryText}, Screens=[{screensSummary}], Refresh={curHz}Hz ({hw.MinRefreshHz}..{hw.MaxRefreshHz}Hz), DRR={drrSupp}/{drrOn}, WinALS={alsBrightSupp}/{(alsBrightOn.HasValue ? alsBrightOn.Value.ToString() : "N/A")}, Brightness={brightText}, BuiltInActive={colorInfo.PanelActive}, Pipeline={colorInfo.Pipeline?.ToString() ?? "N/A"}, Label={colorInfo.MenuLabel}");
        }
        catch
        {
            sb.AppendLine("Display: unavailable");
        }

        try
        {
            var hw = HardwareCapabilities.Current;
            string gpuName = string.IsNullOrWhiteSpace(hw.DiscreteGpuName) ? "none" : hw.DiscreteGpuName;
            var dgpuState = GpuController.GetDgpuPowerState();
            string ocPart = string.Empty;
            if (hw.HasDiscreteNvidiaGpu)
            {
                if (GpuController.TryGetDiscreteGpuProblemCode(out uint pnpCode) && pnpCode != 0)
                    ocPart += $", PnpProblem={pnpCode}";
                ocPart += dgpuState == GpuController.DgpuPowerState.Active
                    && GpuOverclockController.TryReadLiveOffsetsIfActive(out int liveCore, out int liveMem)
                    ? $", Oc=+{liveCore}/+{liveMem}MHz"
                    : $", Oc=cached(+{GpuOverclockController.LastKnownCoreMhz}/+{GpuOverclockController.LastKnownMemMhz}MHz)";
            }
            sb.AppendLine($"dGPU: {dgpuState} (HasDiscrete={hw.HasDiscreteNvidiaGpu}, Name={gpuName}, MonitorOnNvidia={GpuController.HasMonitorOnNvidia()}, AutoPower={GpuController.AutoPowerModeEnabled}{ocPart})");
        }
        catch
        {
            sb.AppendLine("dGPU: unavailable");
        }

        try
        {
            string pendingRaw = HardwareSettings.SerializeAutoBatteryRestore(HardwareSettings.AutoBatteryRestore);
            string pendingText = string.IsNullOrEmpty(pendingRaw) ? "none" : pendingRaw;
            string autoProfSlot = HardwareSettings.AutoBatteryProfileSlot?.ToString() ?? "none";
            sb.AppendLine($"AutoPower: Enabled={GpuController.AutoPowerModeEnabled}, DisableDgpu={GpuController.AutoPowerDisableDgpu}, LowerHz={GpuController.AutoPowerLowerRefreshRate}, PreferDrr={GpuController.AutoPowerPreferDrr}, LimitTurbo={GpuController.AutoPowerLimitTurboBoost}, LimitIgpu={GpuController.AutoPowerLimitIgpu}, AlsBright={GpuController.AutoPowerEnableAdaptiveBrightness}, DimBright={GpuController.AutoPowerDimBrightness} (-{GpuController.AutoPowerBrightnessDropPercent}%), AutoProfileSlot={autoProfSlot}, EnergySaver={GpuController.AutoPowerEnableEnergySaver}, BackpackGuard={GpuController.AutoPowerSleepBackpackGuard}, DeepBusSleep={GpuController.AutoPowerDeepBusSleep}, PauseRemote={GpuController.AutoPowerPauseRemoteWork}, PauseKeepAwake={GpuController.AutoPowerPauseKeepAwake}, PauseHwinfo={GpuController.AutoPowerPauseHwinfoExport}, IgpuMode={GpuController.CurrentEffectiveIgpuPowerMode}, PendingRestore={pendingText}");
        }
        catch
        {
            sb.AppendLine("AutoPower: unavailable");
        }

        string powerMaskText = HardwareSettings.PowerModeMask is int mask ? $"0x{mask:X}" : "?";
        string winScheme = ClassifyWindowsPowerScheme(GpuController.GetActivePowerSchemeGuid());
        string overlayLabel = GpuController.GetActivePowerOverlayLabel();
        string turboAuditText = "unavailable";
        try
        {
            bool onAcNow = SystemInformation.PowerStatus.PowerLineStatus == PowerLineStatus.Online;
            var audit = GpuController.ReadCpuPowerAuditState(onAcNow);
            turboAuditText = $"Boost={audit.BoostMode?.ToString() ?? "?"},MaxFreq={audit.MaxFreqMhz?.ToString() ?? "?"}MHz,MaxPct={audit.MaxThrottlePercent?.ToString() ?? "?"}%";
        }
        catch { }
        sb.AppendLine($"Power: WinScheme={winScheme}, Overlay={overlayLabel}, TurboBoost={GpuController.TurboBoostMode}, TurboAudit=({turboAuditText}), WeakChargerAlert={HardwareSettings.WeakChargerAlertEnabled}, Performance={HardwareSettings.PerformanceModeActive}, HUNTER={HardwareSettings.HunterModeActive}, PowerModeMask={powerMaskText}, ActiveBiosMode={HardwareSettings.ActiveBiosPowerModeCode?.ToString() ?? "?"}");
        sb.AppendLine($"BatteryLimit: {HardwareSettings.BatteryProtection?.ToString() ?? "?"} (Preferred={HardwareSettings.PreferredBatteryProtection?.ToString() ?? "?"}, ChargeOnceReturn={HardwareSettings.ChargeOnceReturnMode?.ToString() ?? "none"}) | ChargeTurbo: Supported={HardwareSettings.ChargeTurboSupported?.ToString() ?? "?"}, Proto={HardwareSettings.ChargeTurboProtocol?.ToString() ?? "?"}, Enabled={HardwareSettings.ChargeTurboEnabled?.ToString() ?? "?"}");
        sb.AppendLine($"Keyboard: Level={HardwareSettings.KeyboardBacklight?.ToString() ?? "?"}, Timeout={HardwareSettings.KeyboardBacklightTimeout}s, MouseWake={HardwareSettings.SmartBacklightMouseWake}, OffOnLock={HardwareSettings.SmartBacklightOffOnLock}, OffLowBat={HardwareSettings.SmartBacklightOffLowBattery}, Als={HardwareSettings.SmartBacklightAlsEnabled}, StartupLevel={HardwareSettings.SmartBacklightStartupLevel?.ToString() ?? "unchanged"}, Schedule={HardwareSettings.BacklightScheduleEnabled} ({HardwareSettings.BacklightOnHour}:00..{HardwareSettings.BacklightOffHour}:00/{HardwareSettings.BacklightScheduleLevel})");
        string layoutStatus = HardwareSettings.TextLayoutHotkeyKey == 0
            ? "Off"
            : $"{TextLayoutSwitchService.FormatHotkeyLabel(HardwareSettings.TextLayoutHotkeyModifiers, HardwareSettings.TextLayoutHotkeyKey)}({(TextLayoutSwitchService.LastLayoutHotkeyRegistered == false ? "busy" : "ok")})";
        string caseStatus = HardwareSettings.TextCaseHotkeyKey == 0
            ? "Off"
            : $"{TextLayoutSwitchService.FormatHotkeyLabel(HardwareSettings.TextCaseHotkeyModifiers, HardwareSettings.TextCaseHotkeyKey)}({(TextLayoutSwitchService.LastCaseHotkeyRegistered == false ? "busy" : "ok")})";
        sb.AppendLine($"Input: FnLock(Supported={HardwareSettings.FnLockSupported?.ToString() ?? "?"}, Enabled={HardwareSettings.FnLockEnabled?.ToString() ?? "?"}), FnKeys(F10={GpuController.GetFnKeyAction("F10")}, F11={GpuController.GetFnKeyAction("F11")}, F12={GpuController.GetFnKeyAction("F12")}), OsdInstalled={DriverUpdateService.IsOsdInstalled()}, CamHardPnp={CameraMuteController.ShouldUseHardPnpDisable()}, CustomHotkeys={CustomHotkeyManager.GetConfiguredSummary().Count}, PrintScreen={(GpuController.PrintScreenOpensSnippingTool ? "Snipping" : "Clipboard")}, Clipboard(Enabled={HardwareSettings.ClipboardHistoryEnabled}), TextLayout(Layout={layoutStatus}, Case={caseStatus}, AutoSwitch={HardwareSettings.TextLayoutAutoSwitchKeyboard}, LastWord={HardwareSettings.TextLayoutLastWordFallback})");
        sb.AppendLine($"Camera: {CameraMuteController.GetCameraDiagnosticSummary()}");
        sb.AppendLine($"Profiles: {DescribeProfilesSummary()}");

        try
        {
            var compat = PcManagerCompatService.DetectLive();
            var mode = HardwareSettings.PcManagerCompatMode;
            bool installed = PcManagerCompatService.IsOfficialManagerInstalled();
            bool yieldFn = PcManagerCompatService.ShouldYieldForMode(mode, compat.Detected);
            string procs = compat.Detected && compat.MatchedProcesses.Count > 0 ? string.Join(", ", compat.MatchedProcesses) : "none";
            bool osdRunning = PcManagerCompatService.IsBackgroundOsdRunning();
            sb.AppendLine($"PcManagerCompat: Mode={mode}, Installed={installed}, Detected={compat.Detected} ({procs}), YieldingFn={yieldFn}, OsdRunning={osdRunning}");
        }
        catch
        {
            sb.AppendLine("PcManagerCompat: unavailable");
        }

        string colorPresetLabel = ExtendedTools.DisplayColorManager.SupportsBuiltInPresets()
            ? ExtendedTools.DisplayColorManager.CurrentPreset.ToString()
            : "Hidden (non-LHC90E2)";
        sb.AppendLine($"Color: Preset={colorPresetLabel}, Custom={ExtendedTools.DisplayColorManager.CurrentCustomProfile ?? "none"}, ACM={ExtendedTools.DisplayColorManager.IsWindowsAcmEnabled()}, ShadowBoost={DisplayShadowBoostController.CurrentLevel}, Tone={HardwareSettings.DisplayColorTempKelvin}K (Eff={DisplayColorToneController.EffectiveKelvin}K), AutoTone={HardwareSettings.DisplayAutoToneEnabled} (Running={DisplayColorToneController.Instance.IsRunning})");

        try
        {
            int autoExeCount = KeepAwakeService.ParseAutoProcessList(HardwareSettings.KeepAwakeAutoProcessList).Count;
            sb.AppendLine($"Services: KeepAwake(KeepDisplay={HardwareSettings.KeepAwakeKeepDisplayOn}, OffWhileLocked={HardwareSettings.KeepAwakeAllowDisplayOffWhileLocked}, AutoExe={HardwareSettings.KeepAwakeAutoProcessesEnabled}/{autoExeCount}), Meeting(Quiet={HardwareSettings.MeetingUseQuietProfile}, Dnd={HardwareSettings.MeetingEnableDnd}, MicOverlay={HardwareSettings.MeetingShowMicOverlay}), WifiAutoOffOnSleep={HardwareSettings.WifiAutoOffOnSleep}, PrivacyAlerts={HardwareSettings.PrivacyAccessAlertsEnabled}, Tray(Header={HardwareSettings.HeaderMode}, MidClick={HardwareSettings.TrayMiddleClickAction}, Wheel={HardwareSettings.TrayWheelAction})");
        }
        catch
        {
            sb.AppendLine("Services: unavailable");
        }

        try
        {
            sb.AppendLine($"Experimental: RestoreProfileGpuTuning={HardwareSettings.ExperimentalRestoreProfileGpuTuning}, ClamshellAc={HardwareSettings.ExperimentalClamshellAcEnabled} (DisableFp={HardwareSettings.ExperimentalClamshellDisableFingerprint}), ExternalDisplay={externalDisplayPresent}, GpuUnderclock={HardwareSettings.ExperimentalGpuUnderclockEnabled}, ExtendedGpuOc={HardwareSettings.ExperimentalExtendedGpuOc}, ManualDgpuDisabled={HardwareSettings.ManualDgpuDisabled}, HwinfoExport={HardwareSettings.ExperimentalHwinfoExportEnabled}");
        }
        catch
        {
            sb.AppendLine("Experimental: unavailable");
        }

        try
        {
            var baseStore = LaptopCheckupService.LoadThermalBaselineStore();
            var slots = new List<string>(3);
            if (baseStore.Cpu is not null) slots.Add($"CPU(v{baseStore.Cpu.BenchVersion})");
            if (baseStore.Gpu is not null) slots.Add($"GPU(v{baseStore.Gpu.BenchVersion})");
            if (baseStore.CpuAndGpu is not null) slots.Add($"Combo(v{baseStore.CpuAndGpu.BenchVersion})");
            string baseModel = baseStore.Cpu?.ModelHint ?? baseStore.Gpu?.ModelHint ?? baseStore.CpuAndGpu?.ModelHint ?? "none";
            string safeBaseModel = LaptopCheckupService.SanitizeReportText(baseModel);
            int histCount = LaptopCheckupService.LoadBenchmarkHistory().Count;
            sb.AppendLine($"Benchmark: BenchVer={LaptopCheckupService.CurrentBenchVersion}, Baselines={(slots.Count > 0 ? string.Join("/", slots) : "none")}, BaselineModel={safeBaseModel}, HistoryCount={histCount}");
        }
        catch
        {
            sb.AppendLine($"Benchmark: BenchVer={LaptopCheckupService.CurrentBenchVersion}, Baselines=unavailable");
        }

        var health = ExtendedTools.BatteryHealthReader.Read();
        var live = ExtendedTools.BatteryHealthReader.ReadLiveStatus();
        if (health.HasValue)
            sb.AppendLine($"BatteryHealth: {health.Value.FullWh:F1}/{health.Value.DesignedWh:F1} Wh ({health.Value.HealthPercent}%), Cycles={health.Value.Cycles?.ToString() ?? "N/A"}");
        if (live.HasValue)
            sb.AppendLine($"BatteryLive: OnAC={live.Value.OnAc}, Charging={live.Value.IsCharging}, Power={(live.Value.Watts.HasValue ? $"{live.Value.Watts.Value:F1} W" : "N/A")}");

        if (HardwareSensorSnapshot.TryParse(HardwareSettings.SensorSnapshot, out var cachedSnap))
        {
            sb.AppendLine($"CachedSensors: Fresh={cachedSnap.IsFresh}, Cpu={cachedSnap.CpuTemperature?.ToString() ?? "N/A"}C, Bat={cachedSnap.BatteryTemperature?.ToString() ?? "N/A"}C, Fan1={cachedSnap.Fan1Rpm?.ToString() ?? "N/A"}, Fan2={cachedSnap.Fan2Rpm?.ToString() ?? "N/A"}, Charge={(cachedSnap.ChargeStart.HasValue && cachedSnap.ChargeEnd.HasValue ? $"{cachedSnap.ChargeStart}-{cachedSnap.ChargeEnd}%" : "N/A")}");
        }
        else
        {
            sb.AppendLine("CachedSensors: none");
        }

        try
        {
            sb.AppendLine($"UsbBatterySources: {UsbWirelessBatteryService.BuildDiagnosticSummary()}");
        }
        catch
        {
            sb.AppendLine("UsbBatterySources: unavailable");
        }

        if (adminModeActive)
        {
            sb.AppendLine("[AdminDiagnostics]");
            if (HardwareCapabilities.Current.HasHonorWmi)
            {
                try
                {
                    HardwareSensorController.ReadAndStore("diag-" + Guid.NewGuid().ToString("N"));
                    if (HardwareSensorSnapshot.TryParse(HardwareSettings.SensorSnapshot, out var liveSnap))
                    {
                        sb.AppendLine(
                            $"LiveBiosSensors: Cpu={liveSnap.CpuTemperature?.ToString() ?? "N/A"}C, " +
                            $"Bat={liveSnap.BatteryTemperature?.ToString() ?? "N/A"}C, " +
                            $"Fan1={liveSnap.Fan1Rpm?.ToString() ?? "N/A"} (target {liveSnap.Fan1TargetRpm?.ToString() ?? "N/A"}), " +
                            $"Fan2={liveSnap.Fan2Rpm?.ToString() ?? "N/A"} (target {liveSnap.Fan2TargetRpm?.ToString() ?? "N/A"}), " +
                            $"Charge={(liveSnap.ChargeStart.HasValue && liveSnap.ChargeEnd.HasValue ? $"{liveSnap.ChargeStart}-{liveSnap.ChargeEnd}%" : "N/A")}, " +
                            $"PowerMode={liveSnap.PerformanceMode?.ToString() ?? "N/A"}, KbMode={liveSnap.KeyboardBacklightMode?.ToString() ?? "N/A"}");
                    }
                    else
                    {
                        sb.AppendLine("LiveBiosSensors: unavailable");
                    }
                }
                catch
                {
                    sb.AppendLine("LiveBiosSensors: unavailable");
                }
            }
            else
            {
                sb.AppendLine("LiveBiosSensors: N/A (non-HONOR)");
            }

            sb.AppendLine($"PrivilegedTask: {PrivilegedHardware.GetTaskDiagnosticStatus()}");
            sb.AppendLine($"NvidiaService: {GpuController.GetNvidiaServiceDiagnosticStatus()}");
            sb.AppendLine($"TouchpadHid: {TouchpadVendorLink.BuildTouchpadHidDiagnosticDump()}");
        }

        try
        {
            var unhandledWmi = PowerModeEventService.GetObservedUnhandledWmiCodes();
            if (unhandledWmi.Count > 0)
                sb.AppendLine($"UnhandledWmiEvents: {string.Join(", ", unhandledWmi.Select(c => $"0x{c:X}"))}");
        }
        catch { }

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

                var recentEvents = File.ReadLines(AppLog.FilePath)
                    .Where(IsRelevantDiagnosticEventLine)
                    .TakeLast(6)
                    .Select(SanitizeDiagnosticsLine)
                    .Where(l => !string.IsNullOrEmpty(l))
                    .ToList();
                if (recentEvents.Count > 0)
                {
                    sb.AppendLine("RecentEvents:");
                    foreach (var ev in recentEvents)
                        sb.AppendLine($"  {ev}");
                }
                else
                {
                    sb.AppendLine("RecentEvents: none");
                }
            }
            else
            {
                sb.AppendLine("RecentErrors: none");
                sb.AppendLine("RecentEvents: none");
            }
        }
        catch
        {
            sb.AppendLine("RecentErrors: unavailable");
            sb.AppendLine("RecentEvents: unavailable");
        }

        return sb.ToString().TrimEnd();
    }

    internal static bool IsSafeAdminDiagnosticsOutputPath(string? outputPath, string? tempRootOverride = null)
    {
        if (string.IsNullOrWhiteSpace(outputPath))
            return false;
        try
        {
            string fullPath = Path.GetFullPath(outputPath);
            string tempRoot = Path.GetFullPath(tempRootOverride ?? Path.GetTempPath())
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                + Path.DirectorySeparatorChar;
            if (!fullPath.StartsWith(tempRoot, StringComparison.OrdinalIgnoreCase))
                return false;
            string name = Path.GetFileName(fullPath);
            return name.StartsWith("magictray-diag-", StringComparison.OrdinalIgnoreCase)
                && name.EndsWith(".txt", StringComparison.OrdinalIgnoreCase)
                && fullPath.Length > tempRoot.Length
                && string.Equals(Path.GetDirectoryName(fullPath)?.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, tempRoot, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    internal static int RunAdminDiagnosticsCli(string? outputPath)
    {
        if (!IsSafeAdminDiagnosticsOutputPath(outputPath))
            return 2;

        try
        {
            string fullPath = Path.GetFullPath(outputPath!);
            string report = BuildDiagnosticsReport(includeAdminData: ExtendedTools.IsAdmin());
            using var fs = new FileStream(fullPath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            using var writer = new StreamWriter(fs, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            writer.Write(report);
            return 0;
        }
        catch (Exception ex)
        {
            AppLog.Error("RunAdminDiagnosticsCli failed", ex);
            return 1;
        }
    }

    internal static void CopyDiagnosticsToClipboard(IWin32Window? owner = null, bool offerOpenIssues = true)
    {
        try
        {
            string report = BuildDiagnosticsReport(includeAdminData: false);
            FinishCopyDiagnostics(report, includedAdminData: false, owner, offerOpenIssues);
        }
        catch (Exception ex)
        {
            AppLog.Error("Failed to copy diagnostics", ex);
        }
    }

    internal static async Task CopyDiagnosticsToClipboardAsync(
        IWin32Window? owner = null,
        bool includeAdminData = false,
        bool offerOpenIssues = true)
    {
        try
        {
            string? report = null;
            bool usedAdmin = false;

            if (!includeAdminData)
            {
                report = await Task.Run(() => BuildDiagnosticsReport(includeAdminData: false));
            }
            else if (ExtendedTools.IsAdmin())
            {
                report = await Task.Run(() => BuildDiagnosticsReport(includeAdminData: true));
                usedAdmin = true;
            }
            else
            {
                string outPath = Path.Combine(Path.GetTempPath(), $"magictray-diag-{Guid.NewGuid():N}.txt");
                try
                {
                    string exePath = Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "MagicTray.exe");
                    string cliArgs = AppPaths.AppendPortableArg($"--collect-admin-diagnostics \"{outPath}\"");
                    var psi = new ProcessStartInfo(exePath, cliArgs)
                    {
                        UseShellExecute = true,
                        Verb = "runas",
                        WindowStyle = ProcessWindowStyle.Hidden
                    };
                    using var proc = Process.Start(psi);
                    if (proc is not null)
                    {
                        using var cts = new CancellationTokenSource(15_000);
                        await proc.WaitForExitAsync(cts.Token);
                        if (proc.ExitCode == 0 && File.Exists(outPath))
                        {
                            report = await File.ReadAllTextAsync(outPath, Encoding.UTF8);
                            usedAdmin = true;
                        }
                    }
                }
                catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
                {
                    ExtendedTools.Notify(L.T(
                        "Запрос прав администратора отменён. Снимите галочку для диагностики без прав администратора.",
                        "Administrator prompt cancelled. Uncheck the box for standard diagnostics.",
                        "已取消管理员授权。取消勾选即可收集普通诊断信息。"));
                    return;
                }
                finally
                {
                    try { if (File.Exists(outPath)) File.Delete(outPath); } catch { }
                }

                if (string.IsNullOrWhiteSpace(report))
                {
                    ExtendedTools.Notify(L.T(
                        "Не удалось собрать расширенную диагностику с правами администратора — собираем стандартный отчёт.",
                        "Could not collect elevated diagnostics — falling back to standard report.",
                        "无法获取管理员诊断信息，已回退为标准报告。"));
                    report = await Task.Run(() => BuildDiagnosticsReport(includeAdminData: false));
                    usedAdmin = false;
                }
            }

            if (string.IsNullOrWhiteSpace(report))
                return;

            FinishCopyDiagnostics(report, usedAdmin, owner, offerOpenIssues);
        }
        catch (Exception ex)
        {
            AppLog.Error("Failed to copy diagnostics async", ex);
        }
    }

    private static void FinishCopyDiagnostics(string report, bool includedAdminData, IWin32Window? owner, bool offerOpenIssues)
    {
        if (!ThemePalette.TrySetClipboardText(report))
        {
            ExtendedTools.Notify(L.T(
                "Не удалось скопировать диагностику: буфер обмена занят другим приложением.",
                "Could not copy diagnostics: clipboard is busy.",
                "无法复制诊断信息：剪贴板正被其他应用占用。"));
            return;
        }
        if (!offerOpenIssues)
        {
            ExtendedTools.Notify(includedAdminData
                ? L.T(
                    "Диагностика (с живыми данными BIOS/WMI и служб) скопирована в буфер обмена.",
                    "Diagnostics (with live BIOS/WMI & service telemetry) copied to clipboard.",
                    "诊断信息（含实时 BIOS/WMI 与服务状态）已复制到剪贴板。")
                : L.T(
                    "Диагностика скопирована в буфер обмена (без серийных номеров).",
                    "Diagnostics copied to clipboard (no serial numbers).",
                    "诊断信息已复制到剪贴板（不含序列号）。"));
            return;
        }

        string msg = includedAdminData
            ? L.T(
                "Расширенная диагностика (включая живые датчики BIOS/WMI и статус задачи, без серийных номеров и личных данных) скопирована в буфер обмена.\n\n" +
                "Открыть страницу GitHub, чтобы создать тему о проблеме и сразу вставить туда этот отчёт?",
                "Extended diagnostics (including live BIOS/WMI sensors & task status, no serial numbers or personal data) copied to clipboard.\n\n" +
                "Open the GitHub Issues page so you can create an issue and paste this report?",
                "扩展诊断信息（含实时 BIOS/WMI 传感器与任务状态，不含序列号与个人隐私信息）已复制到剪贴板。\n\n" +
                "是否立即打开 GitHub 问题反馈页面以便创建议题并粘贴该报告？")
            : L.T(
                "Диагностика скопирована в буфер обмена (без серийных номеров и личных данных).\n\n" +
                "Открыть страницу GitHub, чтобы создать тему о проблеме и сразу вставить туда этот отчёт?",
                "Diagnostics copied to clipboard (no serial numbers or personal data).\n\n" +
                "Open the GitHub Issues page so you can create an issue and paste this report?",
                "诊断报告已复制到剪贴板（不含序列号与个人隐私信息）。\n\n" +
                "是否立即打开 GitHub 问题反馈页面以便创建议题并粘贴该报告？");

        var answer = MessageBox.Show(
            owner,
            msg,
            "MagicTray",
            MessageBoxButtons.YesNo,
            MessageBoxIcon.Information);

        if (answer == DialogResult.Yes)
        {
            using var _ = Process.Start(new ProcessStartInfo(GitHubNewIssueUrl) { UseShellExecute = true });
        }
    }
}
