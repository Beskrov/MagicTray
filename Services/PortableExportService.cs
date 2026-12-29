// Copyright (c) MagicTray Contributors. Licensed under GPL-3.0.

using System.Text.Json;
using System.Windows.Forms;
using Microsoft.Win32;

namespace MagicTray;

internal sealed record PortableExportResult(
    string TargetDirectory,
    string ExePath,
    string MarkerPath,
    string ConfigPath,
    int ExportedSettingCount);

/// <summary>
/// Экспорт чистой портативной копии MagicTray на флешку или в отдельную папку:
/// переносит только универсальные предпочтения интерфейса (язык, тему, стандартный стиль трея,
/// безопасные общие опции) и полностью вырезает BIOS/PowerModeMask, кэш Гц/.icc, разгон/ID dGPU,
/// кэш камеры/MFT, локальные пути .exe, историю буфера, автозапуск и задачи Планировщика.
/// </summary>
internal static class PortableExportService
{
    internal const string PortableConfigFileName = "portable_config.json";
    internal const string PortableSettingsFileName = AppSettingsStore.PortableSettingsFileName;

    private static readonly HashSet<string> SafePortableRegistryKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "AppLanguageOverride",
        "Language",
        "ThemeMode",
        "ExperimentalAppStylePreset",
        "ExperimentalTrayIconStyle",
        "ShowAdminBadges",
        "ExperimentalStyledTrayTickerEnabled",
        "TrayHeaderMode",
        "PopupTabPosition",
        "TrayQuickHeaderIds",
        "TrayMiddleClickAction",
        "TrayWheelAction",
        "TrayMenuCompactMode",
        "FirstRunClickHintShown",
        "SupportTickerDismissed",
        "PeripheralBatteryBackgroundPollEnabled",
        "KeepAwakeKeepDisplayOn",
        "KeepAwakeAllowDisplayOffWhileLocked",
        // KeepAwakeAutoProcessesEnabled and KeepAwakeAutoProcessList are intentionally excluded
        // so personal .exe watchlists are never copied to portable USB drives.
        "DisplayColorTempKelvin",
        "DisplayAutoToneEnabled",
        "TextLayoutAutoSwitchKeyboard",
        "TextLayoutLastWordFallback",
        "CircleSearchEngine",
        "CircleSearchOcrLang",
        "CircleSearchTranslateTarget",
        "PrivacyAccessAlertsEnabled",
        "MeetingUseQuietProfile",
        "MeetingEnableDnd",
        "MeetingShowMicOverlay",
        "AutoPowerPauseRemoteWork",
        "AutoPowerEnableEnergySaver",
        "AutoPowerPauseKeepAwake",
        "AutoPowerSleepBackpackGuard",
        "AutoPowerDeepBusSleep",
        "AutoPowerPauseHwinfoExport",
        "HighBatteryDrainAlertEnabled",
        "WeakChargerAlertEnabled",
        "WifiAutoOffOnSleep"
    };

    private static readonly HashSet<string> SafeStandardIconStyles = new(StringComparer.OrdinalIgnoreCase)
    {
        nameof(TrayIconStyle.ClassicM),
        nameof(TrayIconStyle.MonochromeM),
        "0",
        "5"
    };

    internal static bool IsSafePortableRegistryKey(string name)
        => !string.IsNullOrWhiteSpace(name)
           && (SafePortableRegistryKeys.Contains(name)
               || (name.StartsWith("TrayMenu_", StringComparison.OrdinalIgnoreCase)
                   && !name.Contains("Exe", StringComparison.OrdinalIgnoreCase)
                   && !name.Contains("Path", StringComparison.OrdinalIgnoreCase)));

    internal static SettingsBackupService.SettingsBackupDto BuildSanitizedPortableBackup(
        SettingsBackupService.SettingsBackupDto source,
        bool autoOpenCheckupOnStart = false)
    {
        var sanitized = new SettingsBackupService.SettingsBackupDto
        {
            FormatVersion = 1,
            AppVersion = source.AppVersion,
            ExportedAtUtc = DateTime.UtcNow,
            CustomHotkeysJson = null,
            AppProfilesJson = null,
            SystemProfilesJson = null,
            CustomColorProfiles = [],
            OfferCheckupOnPortableStart = true,
            AutoOpenCheckupOnPortableStart = autoOpenCheckupOnStart
        };

        if (source.RegistryValues is not null)
        {
            foreach (var (name, entry) in source.RegistryValues)
            {
                if (!IsSafePortableRegistryKey(name) || entry is null)
                    continue;

                if (string.Equals(name, "ExperimentalTrayIconStyle", StringComparison.OrdinalIgnoreCase))
                {
                    if (!SafeStandardIconStyles.Contains(entry.Value ?? string.Empty))
                        continue;
                }

                sanitized.RegistryValues[name] = new SettingsBackupService.RegistryEntryDto
                {
                    Kind = entry.Kind,
                    Value = entry.Value ?? string.Empty
                };
            }
        }

        return sanitized;
    }

    internal static PortableExportResult CreatePortableCopy(
        string targetDirectory,
        string? sourceExePath = null,
        SettingsBackupService.SettingsBackupDto? sourceBackupOverride = null,
        bool autoOpenCheckupOnStart = false)
    {
        if (string.IsNullOrWhiteSpace(targetDirectory))
            throw new ArgumentException(L.T("Не указана папка назначения.", "Target directory is empty.", "未指定目标文件夹。"), nameof(targetDirectory));

        string fullTarget = Path.GetFullPath(targetDirectory.Trim());
        string exeSource = sourceExePath ?? Environment.ProcessPath ?? throw new InvalidOperationException(
            L.T("Не удалось определить путь к MagicTray.exe.", "Could not locate MagicTray.exe.", "无法定位 MagicTray.exe 路径。"));
        string fullSource = Path.GetFullPath(exeSource);
        string? sourceDir = Path.GetDirectoryName(fullSource);

        if (sourceBackupOverride is null
            && !string.IsNullOrWhiteSpace(sourceDir)
            && string.Equals(
                Path.TrimEndingDirectorySeparator(fullTarget),
                Path.TrimEndingDirectorySeparator(Path.GetFullPath(sourceDir)),
                StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(L.T(
                "Выберите другую папку (отличную от текущей папки запущенного MagicTray.exe).",
                "Choose a different folder than the currently running MagicTray.exe directory.",
                "请选择与当前运行的 MagicTray.exe 不同的文件夹。"));
        }

        Directory.CreateDirectory(fullTarget);
        string dataDir = Path.Combine(fullTarget, "Data");
        Directory.CreateDirectory(dataDir);

        string exeTarget = Path.Combine(fullTarget, "MagicTray.exe");
        File.Copy(fullSource, exeTarget, overwrite: true);

        string markerPath = Path.Combine(fullTarget, AppPaths.PortableMarkerFileName);
        AtomicFileWriter.WriteAllTextAtomic(
            markerPath,
            "MagicTray portable mode marker.\r\nDelete this file to store data in %LOCALAPPDATA%\\MagicTray instead.\r\n");

        var rawBackup = sourceBackupOverride ?? SettingsBackupService.CaptureCurrent();
        var doc = BuildPortableSettingsDocument(rawBackup, autoOpenCheckupOnStart);
        string configPath = Path.Combine(dataDir, PortableSettingsFileName);
        AtomicFileWriter.WriteAllTextAtomic(configPath, AppSettingsStore.SerializePortableDocument(doc));

        if (autoOpenCheckupOnStart)
        {
            string legacyFlagPath = Path.Combine(dataDir, PortableConfigFileName);
            string flagJson = JsonSerializer.Serialize(new
            {
                FormatVersion = 1,
                OfferCheckupOnPortableStart = true,
                AutoOpenCheckupOnPortableStart = true
            }, new JsonSerializerOptions { WriteIndented = true });
            AtomicFileWriter.WriteAllTextAtomic(legacyFlagPath, flagJson);
        }

        return new PortableExportResult(
            fullTarget,
            exeTarget,
            markerPath,
            configPath,
            doc.Values.Count);
    }

    internal static PortableSettingsDocument BuildPortableSettingsDocument(
        SettingsBackupService.SettingsBackupDto source,
        bool autoOpenCheckupOnStart = false)
    {
        var sanitized = BuildSanitizedPortableBackup(source, autoOpenCheckupOnStart);
        var doc = new PortableSettingsDocument
        {
            FormatVersion = 1,
            OfferCheckupOnPortableStart = true,
            AutoOpenCheckupOnPortableStart = autoOpenCheckupOnStart
        };

        foreach (var (name, entry) in sanitized.RegistryValues)
        {
            doc.Values[name] = new PortableSettingEntry
            {
                Kind = entry.Kind,
                Value = entry.Value ?? string.Empty
            };
        }

        return doc;
    }

    internal static void TryApplyPortableSeedIfNeeded()
    {
        if (!AppPaths.IsPortable)
            return;

        // В портативном режиме настройки всегда читаются напрямую из Data\portable_settings.json
        // (с мягким импортом старого Data\portable_config.json в память/файл) без записи в HKCU\Software\MagicTray.
        AppSettingsStore.EnsurePortableLoaded();
    }

    internal static bool ShouldOfferCheckupOnPortableStart(
        string? seedPathOverride = null,
        bool? isPortableOverride = null,
        bool? dismissedOverride = null)
    {
        bool isPortable = isPortableOverride ?? AppPaths.IsPortable;
        bool dismissed = dismissedOverride ?? HardwareSettings.PortableCheckupOfferDismissed;
        if (!isPortable || dismissed)
            return false;

        try
        {
            string seedPath;
            if (!string.IsNullOrWhiteSpace(seedPathOverride))
            {
                seedPath = seedPathOverride;
            }
            else
            {
                string modernPath = AppPaths.GetDataFile(PortableSettingsFileName);
                seedPath = File.Exists(modernPath) ? modernPath : AppPaths.GetDataFile(PortableConfigFileName);
            }

            if (!File.Exists(seedPath))
                return false;

            string json = File.ReadAllText(seedPath);
            using var jsonDoc = JsonDocument.Parse(json);
            return jsonDoc.RootElement.TryGetProperty("OfferCheckupOnPortableStart", out var prop)
                && prop.ValueKind == JsonValueKind.True;
        }
        catch
        {
            return false;
        }
    }

    internal static Form BuildPortableCheckupOfferDialogForTest()
        => CreatePortableCheckupOfferDialog(out _);

    private static Form CreatePortableCheckupOfferDialog(out CheckBox chkDontAsk)
    {
        var form = new Form
        {
            Text = L.T("MagicTray — Портативная проверка", "MagicTray — Portable Checkup", "MagicTray — 便携验机"),
            FormBorderStyle = FormBorderStyle.FixedDialog,
            StartPosition = FormStartPosition.CenterScreen,
            MaximizeBox = false,
            MinimizeBox = false,
            ShowInTaskbar = false,
            AutoScaleMode = AutoScaleMode.Dpi,
            Padding = new Padding(14)
        };
        form.Padding = ThemePalette.ScalePadding(form, 14, 12, 14, 12);

        var flow = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Fill,
            Margin = new Padding(0)
        };

        int maxW = ThemePalette.Scale(form, 410);
        flow.Controls.Add(new Label
        {
            Text = L.T("Запущена портативная копия с флешки", "Portable USB copy detected", "检测到 U 盘便携版启动"),
            Font = ThemePalette.BoldFont,
            AutoSize = true,
            MaximumSize = new System.Drawing.Size(maxW, 0),
            Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 6)
        });
        flow.Controls.Add(new Label
        {
            Text = L.T(
                "Открыть Мастер проверки ноутбука сейчас? (Сбои Windows, MDM/BitLocker, ОЗУ, SSD, экран, клавиатура, звук и стресс-тест)",
                "Open the Laptop Checkup Wizard now? (Crashes, MDM/BitLocker, RAM, SSD, screen, keyboard, audio & stress test)",
                "是否立即打开笔记本验机向导？（崩溃记录、MDM/BitLocker、内存、SSD、屏幕、键盘、音频与烤机测试）"),
            AutoSize = true,
            MaximumSize = new System.Drawing.Size(maxW, 0),
            Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 10)
        });

        chkDontAsk = new CheckBox
        {
            Text = L.T("Не спрашивать снова", "Don't ask again", "不再提示"),
            AutoSize = true,
            Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 10)
        };
        flow.Controls.Add(chkDontAsk);

        var btnRow = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.RightToLeft,
            WrapContents = true,
            AutoSize = true,
            MaximumSize = new System.Drawing.Size(maxW, 0),
            Margin = new Padding(0)
        };
        var btnLater = new Button
        {
            Text = L.T("Позже", "Later", "稍后"),
            DialogResult = DialogResult.Cancel,
            AutoSize = true,
            Padding = ThemePalette.ScalePadding(form, 12, 3, 12, 3),
            Margin = ThemePalette.ScalePadding(form, 6, 0, 0, 0)
        };
        var btnOpen = new Button
        {
            Text = L.T("🔍 Открыть мастер проверки", "🔍 Open checkup wizard", "🔍 打开验机向导"),
            Tag = "primary",
            DialogResult = DialogResult.OK,
            AutoSize = true,
            Padding = ThemePalette.ScalePadding(form, 12, 3, 12, 3),
            Margin = new Padding(0)
        };
        btnRow.Controls.AddRange([btnLater, btnOpen]);
        flow.Controls.Add(btnRow);

        form.Controls.Add(flow);
        form.AcceptButton = btnOpen;
        form.CancelButton = btnLater;

        ThemePalette.Apply(form);
        ThemePalette.ClampFormToWorkingArea(form);
        form.Shown += (_, _) =>
        {
            ThemePalette.EnsureFormFitsContent(form);
            ThemePalette.ClampFormToWorkingArea(form);
        };
        form.DpiChanged += (_, _) =>
        {
            ThemePalette.Apply(form);
            ThemePalette.EnsureFormFitsContent(form);
            ThemePalette.ClampFormToWorkingArea(form);
        };
        return form;
    }

    internal static bool ShowPortableCheckupOfferDialog(IWin32Window? owner, out bool dontAskAgain)
    {
        IWin32Window? safeOwner = ThemePalette.ResolveSafeOwner(owner);
        using var form = CreatePortableCheckupOfferDialog(out var chkDontAsk);
        var dr = ThemePalette.ShowDialogSafe(form, safeOwner);
        dontAskAgain = chkDontAsk.Checked;
        return dr == DialogResult.OK;
    }

    internal static bool ShouldAutoOpenCheckupOnPortableStart(
        string? seedPathOverride = null,
        bool? isPortableOverride = null)
    {
        bool isPortable = isPortableOverride ?? AppPaths.IsPortable;
        if (!isPortable)
            return false;

        try
        {
            static bool HasAutoOpenFlag(string path)
            {
                if (!File.Exists(path))
                    return false;
                string json = File.ReadAllText(path);
                using var jsonDoc = JsonDocument.Parse(json);
                return jsonDoc.RootElement.TryGetProperty("AutoOpenCheckupOnPortableStart", out var prop)
                    && prop.ValueKind == JsonValueKind.True;
            }

            if (!string.IsNullOrWhiteSpace(seedPathOverride))
                return HasAutoOpenFlag(seedPathOverride);

            return HasAutoOpenFlag(AppPaths.GetDataFile(PortableConfigFileName))
                || HasAutoOpenFlag(AppPaths.GetDataFile(PortableSettingsFileName));
        }
        catch
        {
            return false;
        }
    }

    internal static Form BuildPortableExportDialogForTest()
        => CreatePortableExportDialog(out _, out _);

    private static Form CreatePortableExportDialog(out TextBox txtPath, out CheckBox chkAutoOpenCheckup)
    {
        var form = new Form
        {
            Text = L.T("MagicTray — Экспорт на флешку", "MagicTray — Portable USB Export", "MagicTray — 导出至 U 盘"),
            FormBorderStyle = FormBorderStyle.FixedDialog,
            StartPosition = FormStartPosition.CenterScreen,
            MaximizeBox = false,
            MinimizeBox = false,
            ShowInTaskbar = false,
            AutoScaleMode = AutoScaleMode.Dpi
        };
        form.Padding = ThemePalette.ScalePadding(form, 14, 12, 14, 12);

        var flow = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Fill,
            Margin = new Padding(0)
        };

        int maxW = ThemePalette.Scale(form, 440);
        flow.Controls.Add(new Label
        {
            Text = L.T("Выберите папку для портативной копии MagicTray", "Select a folder for the portable MagicTray copy", "选择用于存放 MagicTray 便携版的文件夹"),
            Font = ThemePalette.BoldFont,
            AutoSize = true,
            MaximumSize = new System.Drawing.Size(maxW, 0),
            Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 6)
        });

        var pathRow = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 8)
        };
        var localTxt = new TextBox
        {
            Name = "txtPortableTargetPath",
            Width = ThemePalette.Scale(form, 320),
            Margin = ThemePalette.ScalePadding(form, 0, 1, 6, 0)
        };
        txtPath = localTxt;
        var btnBrowse = new Button
        {
            Text = L.T("Обзор…", "Browse…", "浏览…"),
            AutoSize = true,
            Padding = ThemePalette.ScalePadding(form, 10, 2, 10, 2),
            Margin = new Padding(0)
        };
        btnBrowse.Click += (_, _) =>
        {
            using var folderDialog = new FolderBrowserDialog
            {
                Description = L.T(
                    "Выберите папку на флешке или диске для портативной копии MagicTray",
                    "Select a folder on a USB drive or disk for the portable MagicTray copy",
                    "选择 U 盘或磁盘上的文件夹以创建 MagicTray 便携版"),
                UseDescriptionForTitle = true,
                ShowNewFolderButton = true
            };
            if (!string.IsNullOrWhiteSpace(localTxt.Text) && Directory.Exists(localTxt.Text))
                folderDialog.SelectedPath = localTxt.Text;
            if (folderDialog.ShowDialog(form) == DialogResult.OK && !string.IsNullOrWhiteSpace(folderDialog.SelectedPath))
                localTxt.Text = folderDialog.SelectedPath;
        };
        pathRow.Controls.AddRange([localTxt, btnBrowse]);
        flow.Controls.Add(pathRow);

        chkAutoOpenCheckup = new CheckBox
        {
            Name = "chkAutoOpenCheckup",
            Text = L.T(
                "Сразу открывать Мастер проверки ноутбука при запуске с флешки",
                "Auto-open Laptop Checkup Wizard on USB start",
                "从 U 盘启动时自动打开笔记本验机向导"),
            AutoSize = true,
            MaximumSize = new System.Drawing.Size(maxW, 0),
            Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 8)
        };
        flow.Controls.Add(chkAutoOpenCheckup);

        flow.Controls.Add(new Label
        {
            Text = L.T(
                "Переносятся только безопасные настройки интерфейса. Автозапуск, задачи, пути .exe, разгон dGPU и история буфера НЕ копируются.",
                "Only safe UI preferences are copied. Startup tasks, .exe paths, dGPU OC, and clipboard history are excluded.",
                "仅迁移安全的界面偏好；不包含开机自启、计划任务、本地 .exe 路径、显卡超频与剪贴板历史。"),
            Tag = "muted",
            Font = ThemePalette.SmallFont,
            AutoSize = true,
            MaximumSize = new System.Drawing.Size(maxW, 0),
            Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 10)
        });

        var btnRow = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.RightToLeft,
            WrapContents = true,
            AutoSize = true,
            MaximumSize = new System.Drawing.Size(maxW, 0),
            Margin = new Padding(0)
        };
        var btnCancel = new Button
        {
            Text = L.T("Отмена", "Cancel", "取消"),
            DialogResult = DialogResult.Cancel,
            AutoSize = true,
            Padding = ThemePalette.ScalePadding(form, 12, 3, 12, 3),
            Margin = ThemePalette.ScalePadding(form, 6, 0, 0, 0)
        };
        var btnCreate = new Button
        {
            Text = L.T("Создать портативную копию", "Create portable copy", "创建便携版"),
            Tag = "primary",
            AutoSize = true,
            Padding = ThemePalette.ScalePadding(form, 12, 3, 12, 3),
            Margin = new Padding(0)
        };
        btnCreate.Click += (_, _) =>
        {
            if (string.IsNullOrWhiteSpace(localTxt.Text))
            {
                MessageBox.Show(
                    form,
                    L.T("Укажите папку назначения.", "Please choose a target folder.", "请选择目标文件夹。"),
                    "MagicTray",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Information);
                return;
            }
            form.DialogResult = DialogResult.OK;
            form.Close();
        };
        btnRow.Controls.AddRange([btnCancel, btnCreate]);
        flow.Controls.Add(btnRow);

        form.Controls.Add(flow);
        form.AcceptButton = btnCreate;
        form.CancelButton = btnCancel;

        ThemePalette.Apply(form);
        ThemePalette.ClampFormToWorkingArea(form);
        form.Shown += (_, _) =>
        {
            ThemePalette.EnsureFormFitsContent(form);
            ThemePalette.ClampFormToWorkingArea(form);
        };
        form.DpiChanged += (_, _) =>
        {
            ThemePalette.Apply(form);
            ThemePalette.EnsureFormFitsContent(form);
            ThemePalette.ClampFormToWorkingArea(form);
        };
        return form;
    }

    internal static void ShowCreatePortableInteractive(IWin32Window? owner, Action<string>? notify = null)
    {
        IWin32Window? safeOwner = ThemePalette.ResolveSafeOwner(owner);
        using var exportDialog = CreatePortableExportDialog(out var txtPath, out var chkAutoOpenCheckup);
        if (ThemePalette.ShowDialogSafe(exportDialog, safeOwner) != DialogResult.OK || string.IsNullOrWhiteSpace(txtPath.Text))
            return;

        try
        {
            var result = CreatePortableCopy(txtPath.Text, autoOpenCheckupOnStart: chkAutoOpenCheckup.Checked);
            string autoNote = chkAutoOpenCheckup.Checked
                ? L.T("\n• Автооткрытие Мастера проверки: включено", "\n• Auto-open Checkup Wizard: enabled", "\n• 自动打开验机向导：已启用")
                : "";
            string msg = L.T(
                $"Портативная копия готова:\n• {result.ExePath}\n• {AppPaths.PortableMarkerFileName}\n• Data\\{PortableSettingsFileName} (перенесено безопасных настроек: {result.ExportedSettingCount}){autoNote}\n\nАвтозапуск, задачи Планировщика, пути .exe, разгон dGPU, BIOS/PowerModeMask, кэш Гц/.icc и история буфера НЕ копируются.",
                $"Portable copy created:\n• {result.ExePath}\n• {AppPaths.PortableMarkerFileName}\n• Data\\{PortableSettingsFileName} ({result.ExportedSettingCount} safe preferences copied){autoNote}\n\nStartup tasks, .exe paths, dGPU OC, BIOS/PowerModeMask, Hz/.icc caches, and clipboard history are excluded.",
                $"便携版已创建：\n• {result.ExePath}\n• {AppPaths.PortableMarkerFileName}\n• Data\\{PortableSettingsFileName}（已迁移 {result.ExportedSettingCount} 项安全偏好）{autoNote}\n\n已排除开机自启、计划任务、本地 .exe 路径、显卡超频、BIOS 掩码、刷新率/.icc 缓存与剪贴板历史。");
            notify?.Invoke(L.T("Портативная версия создана.", "Portable copy created.", "便携版创建成功。"));
            MessageBox.Show(safeOwner, msg, "MagicTray", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (Exception ex)
        {
            AppLog.Error("Portable copy creation failed", ex);
            MessageBox.Show(
                safeOwner,
                L.T($"Не удалось создать портативную версию: {ex.Message}", $"Could not create portable copy: {ex.Message}", $"无法创建便携版：{ex.Message}"),
                "MagicTray",
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
        }
    }
}
