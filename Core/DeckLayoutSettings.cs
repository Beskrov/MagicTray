using Microsoft.Win32;

namespace MagicTray;

/// <summary>
/// Конструктор первой вкладки «Пульт»: позволяет пользователю включать и отключать
/// отдельные карточки и блоки на главной вкладке пульта, сохраняя выбор в HKCU\Software\MagicTray.
/// </summary>
internal static class DeckLayoutSettings
{
    internal readonly record struct DeckSectionDef(
        string Id,
        string Ru,
        string En,
        string Zh);

    internal static readonly DeckSectionDef[] Sections =
    [
        new("deck_profiles", "Профили настроек (5 слотов)", "Session profiles (5 slots)", "会话配置方案（5 个槽位）"),
        new("deck_bios_power", "Режимы питания BIOS (Умный / Произв. / HUNTER)", "BIOS power modes (Smart / Perf / HUNTER)", "BIOS 性能模式（智能 / 高性能 / 狂暴）"),
        new("deck_dgpu", "Дискретная видеокарта NVIDIA (dGPU)", "NVIDIA discrete GPU (dGPU)", "NVIDIA 独立显卡 (dGPU)"),
        new("deck_refresh_rate", "Частота обновления экрана (Гц)", "Display refresh rate (Hz)", "屏幕刷新率 (Hz)"),
        new("deck_battery", "Ограничение заряда батареи (40–70 / 70–90 / 95–100% + до 100% один раз)", "Battery charge limit (40–70 / 70–90 / 95–100% + 100% once)", "电池充电上限 (40–70 / 70–90 / 95–100% + 单次 100%)"),
        new("deck_keyboard", "Подсветка клавиатуры и авто ALS", "Keyboard backlight & Auto ALS", "键盘背光与光感控制")
    ];

    internal static HashSet<string> ParseHiddenSet(string? raw)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(raw))
            return set;

        foreach (string part in raw.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            set.Add(part);
        return set;
    }

    internal static string? SerializeHiddenSet(IEnumerable<string> hiddenIds)
    {
        var clean = hiddenIds
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(s => s, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        return clean.Length == 0 ? null : string.Join(';', clean);
    }

    internal static bool IsVisible(string sectionId)
        => !ParseHiddenSet(HardwareSettings.DeckHiddenSectionsRaw).Contains(sectionId);

    internal static void SetVisible(string sectionId, bool visible)
    {
        var hidden = ParseHiddenSet(HardwareSettings.DeckHiddenSectionsRaw);
        if (visible)
            hidden.Remove(sectionId);
        else
            hidden.Add(sectionId);
        HardwareSettings.DeckHiddenSectionsRaw = SerializeHiddenSet(hidden);
    }

    internal const int MaxPinnedActions = 8;

    internal static IReadOnlyList<string> ParseActionList(string? raw)
    {
        var list = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(raw))
            return list;

        foreach (string part in raw.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (seen.Add(part))
            {
                list.Add(part);
                if (list.Count >= MaxPinnedActions)
                    break;
            }
        }
        return list;
    }

    internal static string GetActionGroupLabel(string? actionId)
    {
        if (string.IsNullOrWhiteSpace(actionId))
            return L.T("Прочее", "Other", "其他");

        string id = actionId.Trim().ToLowerInvariant();
        if (id.StartsWith("exp_", StringComparison.Ordinal))
            return L.T("⚠ Экспериментальное", "⚠ Experimental", "⚠ 实验性");
        if (id.StartsWith("profile_", StringComparison.Ordinal) || id.Contains("turbo", StringComparison.Ordinal) || id.Contains("hunter", StringComparison.Ordinal) || id.Contains("power", StringComparison.Ordinal) || id.Contains("battery", StringComparison.Ordinal) || id.Contains("bios_mode", StringComparison.Ordinal) || id.Contains("charge", StringComparison.Ordinal))
            return L.T("Питание и профили", "Power & Profiles", "电源与方案");
        if (id.Contains("gpu", StringComparison.Ordinal) || id.Contains("refresh", StringComparison.Ordinal) || id.Contains("display", StringComparison.Ordinal) || id.Contains("blackout", StringComparison.Ordinal) || id.Contains("shadow", StringComparison.Ordinal) || id.Contains("brightness", StringComparison.Ordinal))
            return L.T("Графика и экран", "GPU & Display", "显卡与屏幕");
        if (id.Contains("kb_", StringComparison.Ordinal) || id.Contains("touchpad", StringComparison.Ordinal) || id.Contains("mic", StringComparison.Ordinal) || id.Contains("camera", StringComparison.Ordinal) || id.Contains("fn_lock", StringComparison.Ordinal) || id.Contains("wifi", StringComparison.Ordinal))
            return L.T("Ввод и устройства", "Input & Devices", "输入与外设");
        return L.T("Система и окна", "System & Windows", "系统与窗口");
    }

    internal static string? SerializeActionList(IEnumerable<string> actionIds)
    {
        var list = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string id in actionIds)
        {
            if (string.IsNullOrWhiteSpace(id))
                continue;
            string trimmed = id.Trim();
            if (seen.Add(trimmed))
            {
                list.Add(trimmed);
                if (list.Count >= MaxPinnedActions)
                    break;
            }
        }
        return list.Count == 0 ? null : string.Join(';', list);
    }

    internal readonly record struct DeckSupportSnapshot(
        bool HasHonorWmi,
        bool HasDiscreteNvidiaGpu,
        bool SupportsHunterMode,
        bool HasGoodixTouchpad,
        bool HasSpatialAudioApo,
        bool? DustCleanSupported,
        bool? CustomFanCurveSupported,
        bool? ChargeTurboSupported,
        bool? LidPowerOnSupported,
        bool HasAlsSensor,
        bool HasDisplayAdaptiveBrightness,
        bool HasDynamicRefreshRate,
        bool HasMultipleRefreshRates,
        bool HasTouchscreen,
        bool HasMultipinCameraMft,
        bool HasCompatTarget)
    {
        internal static DeckSupportSnapshot AllSupported { get; } = new(
            HasHonorWmi: true,
            HasDiscreteNvidiaGpu: true,
            SupportsHunterMode: true,
            HasGoodixTouchpad: true,
            HasSpatialAudioApo: true,
            DustCleanSupported: true,
            CustomFanCurveSupported: true,
            ChargeTurboSupported: true,
            LidPowerOnSupported: true,
            HasAlsSensor: true,
            HasDisplayAdaptiveBrightness: true,
            HasDynamicRefreshRate: true,
            HasMultipleRefreshRates: true,
            HasTouchscreen: true,
            HasMultipinCameraMft: true,
            HasCompatTarget: true);

        internal static DeckSupportSnapshot CaptureCurrent()
        {
            var hw = HardwareCapabilities.Current;
            bool multiHz = hw.HasHighRefreshDisplay || GpuController.GetSupportedRefreshRates().Count > 1;
            return new(
                HasHonorWmi: hw.HasHonorWmi,
                HasDiscreteNvidiaGpu: hw.HasDiscreteNvidiaGpu,
                SupportsHunterMode: hw.SupportsHunterMode,
                HasGoodixTouchpad: hw.HasGoodixTouchpad,
                HasSpatialAudioApo: hw.HasSpatialAudioApo,
                DustCleanSupported: HardwareSettings.DustCleanSupported,
                CustomFanCurveSupported: HardwareSettings.CustomFanCurveSupported,
                ChargeTurboSupported: HardwareSettings.ChargeTurboSupported,
                LidPowerOnSupported: HardwareSettings.LidPowerOnSupported,
                HasAlsSensor: AmbientLightSensor.IsSensorAvailable(),
                HasDisplayAdaptiveBrightness: GpuController.IsAdaptiveBrightnessSupported(),
                HasDynamicRefreshRate: GpuController.IsDynamicRefreshRateSupported(),
                HasMultipleRefreshRates: multiHz,
                HasTouchscreen: ExperimentalController.IsTouchscreenSupported(),
                HasMultipinCameraMft: CameraMuteController.HasMultipinCameraMftDriver(),
                HasCompatTarget: PcManagerCompatService.HasConflictingSoftwareOrOsd()
                    || HardwareSettings.PcManagerCompatMode != PcManagerCompatMode.Auto);
        }
    }

    internal static bool IsDeckSectionSupported(string sectionId, DeckSupportSnapshot s) => sectionId switch
    {
        "deck_dgpu" => s.HasDiscreteNvidiaGpu,
        "deck_keyboard" => s.HasHonorWmi,
        _ => true
    };

    internal static bool IsDeckActionSupported(string actionId, DeckSupportSnapshot s) => actionId switch
    {
        "dgpu_toggle" or "gpu_oc_gaming" or "gpu_oc_reset" or "gpu_oc_dialog" or "open_nvidia_panel"
            => s.HasDiscreteNvidiaGpu,
        "hunter_toggle"
            => s.HasHonorWmi && s.SupportsHunterMode,
        "perf_mode_toggle" or "bios_mode_cycle" or "charge_once_100" or "charge_limit_cycle"
            or "reboot_bios" or "kb_backlight_cycle" or "fn_lock_toggle" or "drivers_dialog"
            or "keyboard_hub_dialog" or "create_color_profiles" or "driver_backup"
            or "exp_bios_brightness_down" or "exp_bios_brightness_up" or "exp_legacy_backlight_toggle"
            => s.HasHonorWmi,
        "charge_turbo_toggle"
            => s.HasHonorWmi && s.ChargeTurboSupported != false,
        "lid_power_on_toggle"
            => s.HasHonorWmi && s.LidPowerOnSupported != false,
        "fan_dust_clean"
            => s.HasHonorWmi && s.DustCleanSupported == true,
        "exp_fan_full_speed_toggle" or "exp_fan_curve_balanced" or "exp_fan_curve_gaming"
            => s.HasHonorWmi && s.CustomFanCurveSupported == true,
        "kb_als_toggle"
            => s.HasHonorWmi && s.HasAlsSensor,
        "touchpad_haptics_cycle"
            => s.HasGoodixTouchpad,
        "spatial_audio_toggle"
            => s.HasSpatialAudioApo,
        "exp_touchscreen_toggle"
            => s.HasTouchscreen,
        "exp_camera_bios_spoof_toggle"
            => s.HasMultipinCameraMft,
        "display_als_brightness_toggle"
            => s.HasDisplayAdaptiveBrightness,
        "display_drr_toggle"
            => s.HasDynamicRefreshRate,
        "refresh_rate_cycle"
            => s.HasMultipleRefreshRates,
        "pc_manager_compat_dialog"
            => s.HasCompatTarget,
        _ => true
    };

    internal static bool IsExperimentalAction(string? actionId)
        => !string.IsNullOrWhiteSpace(actionId)
           && (actionId.StartsWith("exp_", StringComparison.OrdinalIgnoreCase)
               || string.Equals(actionId, "fan_dust_clean", StringComparison.OrdinalIgnoreCase)
               || string.Equals(actionId, "office_license_fix", StringComparison.OrdinalIgnoreCase));

    internal static string FormatDeckActionLabel(CustomHotkeyManager.ActionDef action)
    {
        if (!IsExperimentalAction(action.Id) || action.Label.Contains("⚠", StringComparison.Ordinal))
            return action.Label;

        return L.T($"[⚠ Эксперим.] {action.Label}", $"[⚠ Exp.] {action.Label}", $"[⚠ 实验性] {action.Label}");
    }

    internal static bool IsBackgroundRequiredAction(string? actionId)
        => actionId is "auto_power_toggle"
            or "keep_awake_toggle"
            or "clipboard_history"
            or "text_layout_convert"
            or "text_case_cycle"
            or "exp_touchpad_auto_toggle"
            or "kb_als_toggle"
            or "app_profiles_dialog";

    private static readonly HashSet<string> ExcludedFromDeckActionIds = new(StringComparer.OrdinalIgnoreCase)
    {
        "open_dashboard",
        "open_url",
        "run_exe",
        "wifi_toggle",
        "tray_menu_dialog",
        // Pure keyboard-only / focus-dependent actions (fail or make no sense when clicked from the Deck)
        "media_play_pause",
        "media_next_track",
        "media_prev_track",
        "text_layout_convert",
        "text_case_cycle",
        "win_always_on_top",
        "win_screenshot_clip",
        "profile_next",
        "profile_prev",
        "exp_bios_brightness_down",
        "exp_bios_brightness_up",
        // Already permanently available in the Deck header bar
        "theme_toggle",
        "help_dialog",
        "clipboard_history"
    };

    internal static IReadOnlyList<CustomHotkeyManager.ActionDef> GetAvailableDeckActions(DeckSupportSnapshot? support = null)
    {
        var s = support ?? DeckSupportSnapshot.CaptureCurrent();
        return CustomHotkeyManager.BuildLocalizedActions()
            .Where(a => !ExcludedFromDeckActionIds.Contains(a.Id)
                     && IsDeckActionSupported(a.Id, s))
            .Select(a => a with { Label = FormatDeckActionLabel(a) })
            .ToArray();
    }

    internal static IReadOnlyList<string> GetPinnedActionIds()
        => ParseActionList(HardwareSettings.DeckPinnedActionsRaw);

    internal static void SetPinnedActions(IEnumerable<string> actionIds)
        => HardwareSettings.DeckPinnedActionsRaw = SerializeActionList(actionIds);

    /// <summary>
    /// One-time non-destructive v1.7.0 migration: pins the built-in Benchmark tile on the Deck tab
    /// for both fresh installs and existing users (when a free slot exists), never overwriting user buttons
    /// and never re-adding it if the user later unpins it.
    /// </summary>
    internal static bool EnsureDefaultBenchmarkPinnedOnce()
    {
        if (HardwareSettings.DeckV170BenchmarkMigrated)
            return false;

        HardwareSettings.DeckV170BenchmarkMigrated = true;
        var current = ParseActionList(HardwareSettings.DeckPinnedActionsRaw);
        if (current.Any(id => string.Equals(id, "open_benchmark", StringComparison.OrdinalIgnoreCase)))
            return false;
        if (current.Count >= MaxPinnedActions)
            return false;

        var updated = new List<string>(current.Count + 1);
        updated.AddRange(current);
        updated.Add("open_benchmark");
        HardwareSettings.DeckPinnedActionsRaw = SerializeActionList(updated);
        return true;
    }

    internal static IReadOnlyList<CustomHotkeyManager.ActionDef> GetPinnedActions()
    {
        var ids = GetPinnedActionIds();
        if (ids.Count == 0)
            return [];

        var byId = GetAvailableDeckActions().ToDictionary(a => a.Id, StringComparer.OrdinalIgnoreCase);
        var result = new List<CustomHotkeyManager.ActionDef>();
        foreach (string id in ids)
        {
            if (byId.TryGetValue(id, out var def))
                result.Add(def);
        }
        return result;
    }

    internal static Form BuildConstructorFormForTest()
        => CreateConstructorDialogCore(onSaved: null);

    internal static void ShowConstructorDialog(IWin32Window? owner, Action? onSaved = null)
    {
        using var form = CreateConstructorDialogCore(onSaved);
        _ = ThemePalette.ShowDialogSafe(form, owner);
    }

    private sealed class ActionListEntry(string id, string label)
    {
        public string Id { get; } = id;
        public override string ToString() => label;
    }

    private static Form CreateConstructorDialogCore(Action? onSaved)
    {
        var form = new Form
        {
            Text = L.T("MagicTray — Конструктор пульта", "MagicTray — Control Deck Constructor", "MagicTray — 控制台布局设置"),
            FormBorderStyle = FormBorderStyle.Sizable,
            MaximizeBox = false,
            MinimizeBox = false,
            ShowInTaskbar = false,
            StartPosition = FormStartPosition.CenterScreen,
            AutoScaleMode = AutoScaleMode.Dpi
        };
        form.Padding = ThemePalette.ScalePadding(form, 14, 12, 14, 12);
        form.ClientSize = ThemePalette.ScaleSize(form, 520, 560);
        form.MinimumSize = ThemePalette.ScaleSize(form, 440, 420);

        var root = new TableLayoutPanel
        {
            ColumnCount = 1,
            RowCount = 3,
            Dock = DockStyle.Fill
        };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        var lblDesc = new Label
        {
            Text = L.T(
                "Настройте главные карточки и добавьте любые быстрые функции программы на первую вкладку «Пульт».\nИзменения сохраняются автоматически.",
                "Choose main cards and pin any extra app functions directly onto the first \"Deck\" tab.\nChanges are saved automatically.",
                "自定义首页“控制台”显示的主板块，并可把程序内的任意功能添加为快捷按钮。\n所有更改会自动保存。"),
            Font = ThemePalette.SmallFont,
            Tag = "muted",
            AutoSize = true,
            MaximumSize = new Size(ThemePalette.Scale(form, 480), 0),
            Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 8)
        };

        var scrollBody = new Panel
        {
            Dock = DockStyle.Fill,
            AutoScroll = true,
            Margin = new Padding(0)
        };

        var bodyFlow = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Top,
            Margin = new Padding(0)
        };

        var lblCore = new Label
        {
            Text = L.T("Основные карточки пульта:", "Main Deck cards:", "首页控制台主卡片："),
            Font = ThemePalette.SmallBoldFont,
            AutoSize = true,
            Margin = ThemePalette.ScalePadding(form, 0, 2, 0, 4)
        };
        bodyFlow.Controls.Add(lblCore);

        var listFlow = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 8)
        };

        var support = DeckSupportSnapshot.CaptureCurrent();
        var hiddenNow = ParseHiddenSet(HardwareSettings.DeckHiddenSectionsRaw);
        var checks = new List<(string Id, CheckBox Box)>();
        foreach (var sec in Sections)
        {
            if (!IsDeckSectionSupported(sec.Id, support))
                continue;
            var cb = new CheckBox
            {
                Text = L.T(sec.Ru, sec.En, sec.Zh),
                Checked = !hiddenNow.Contains(sec.Id),
                AutoSize = true,
                Margin = ThemePalette.ScalePadding(form, 2, 2, 2, 2)
            };
            checks.Add((sec.Id, cb));
            listFlow.Controls.Add(cb);
        }
        bodyFlow.Controls.Add(listFlow);

        var lblExtraHeader = new Label
        {
            Text = L.T(
                "Дополнительные функции в блок «Быстрые функции» на пульте:",
                "Extra functions to pin into \"Pinned Actions\" on the Deck:",
                "添加到控制台“快捷功能”板块的额外功能："),
            Font = ThemePalette.SmallBoldFont,
            AutoSize = true,
            MaximumSize = new Size(ThemePalette.Scale(form, 460), 0),
            Margin = ThemePalette.ScalePadding(form, 0, 4, 0, 4)
        };
        bodyFlow.Controls.Add(lblExtraHeader);

        int listWidth = ThemePalette.Scale(form, 455);
        var txtSearch = new TextBox
        {
            PlaceholderText = L.T("Поиск функции (камера, сон, звук, диспетчер…)", "Filter functions (camera, sleep, sound, device…)", "搜索功能（摄像头、睡眠、声音、设备…）"),
            Width = listWidth,
            Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 4)
        };
        bodyFlow.Controls.Add(txtSearch);

        var filterFlagsFlow = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = true,
            AutoSize = true,
            MaximumSize = new Size(listWidth, 0),
            Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 4)
        };
        var cbOnlyPinned = new CheckBox
        {
            Text = L.T("Только добавленные", "Show added only", "仅显示已添加"),
            Font = ThemePalette.SmallFont,
            AutoSize = true,
            Margin = ThemePalette.ScalePadding(form, 0, 0, 14, 2)
        };
        var cbExcludePinned = new CheckBox
        {
            Text = L.T("Исключить добавленные", "Exclude added", "排除已添加"),
            Font = ThemePalette.SmallFont,
            AutoSize = true,
            Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 2)
        };
        filterFlagsFlow.Controls.Add(cbOnlyPinned);
        filterFlagsFlow.Controls.Add(cbExcludePinned);
        bodyFlow.Controls.Add(filterFlagsFlow);

        var lblSelectedCount = new Label
        {
            Font = ThemePalette.SmallFont,
            Tag = "muted",
            AutoSize = true,
            Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 4)
        };
        bodyFlow.Controls.Add(lblSelectedCount);

        var clbActions = new CheckedListBox
        {
            CheckOnClick = true,
            IntegralHeight = false,
            Width = listWidth,
            Height = ThemePalette.Scale(form, 180),
            Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 6)
        };
        bodyFlow.Controls.Add(clbActions);

        var lblExpWarning = new Label
        {
            Text = L.T(
                "⚠ Пункты с пометкой [⚠ Эксперим.] изменяют экспериментальные настройки с повышенным риском — используйте с осторожностью.",
                "⚠ Items marked [⚠ Exp.] trigger experimental settings with hardware/OS caveats — pin and use with caution.",
                "⚠ 带有 [⚠ 实验性] 标记的选项涉及实验性功能与软硬件风险，添加至控制台后请谨慎使用。"),
            Font = ThemePalette.SmallFont,
            Tag = "warning",
            AutoSize = true,
            MaximumSize = new Size(listWidth, 0),
            Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 6)
        };
        bodyFlow.Controls.Add(lblExpWarning);

        var availableActions = GetAvailableDeckActions(support);
        var pinnedOrder = GetPinnedActionIds().ToList();
        bool syncingChecklist = false;
        bool syncingFilterFlags = false;
        bool pendingSaveNotify = false;
        var notifyTimer = new System.Windows.Forms.Timer { Interval = 220 };
        notifyTimer.Tick += (_, _) =>
        {
            notifyTimer.Stop();
            if (pendingSaveNotify)
            {
                pendingSaveNotify = false;
                onSaved?.Invoke();
            }
        };
        void ScheduleParentDeckRefresh()
        {
            if (onSaved is null)
                return;
            pendingSaveNotify = true;
            notifyTimer.Stop();
            notifyTimer.Start();
        }
        form.FormClosed += (_, _) =>
        {
            notifyTimer.Stop();
            notifyTimer.Dispose();
            if (pendingSaveNotify)
            {
                pendingSaveNotify = false;
                onSaved?.Invoke();
            }
        };

        void UpdateCountLabel()
        {
            int count = pinnedOrder.Count(id => availableActions.Any(a => string.Equals(a.Id, id, StringComparison.OrdinalIgnoreCase)));
            lblSelectedCount.Text = L.T(
                $"Добавлено на пульт: {count} / {MaxPinnedActions} (доступно {availableActions.Count})",
                $"Pinned to Deck: {count} / {MaxPinnedActions} ({availableActions.Count} available)",
                $"已添加到控制台：{count} / {MaxPinnedActions}（可选 {availableActions.Count}）");
        }

        void PopulateChecklist(string filterText)
        {
            syncingChecklist = true;
            int prevTop = clbActions.TopIndex;
            clbActions.BeginUpdate();
            try
            {
                clbActions.Items.Clear();
                string needle = filterText.Trim();
                bool onlyPinned = cbOnlyPinned.Checked;
                bool excludePinned = cbExcludePinned.Checked;
                foreach (var act in availableActions)
                {
                    if (!string.IsNullOrEmpty(needle)
                        && !act.Label.Contains(needle, StringComparison.OrdinalIgnoreCase)
                        && !act.Id.Contains(needle, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }
                    bool isChecked = pinnedOrder.Any(id => string.Equals(id, act.Id, StringComparison.OrdinalIgnoreCase));
                    if (onlyPinned && !isChecked)
                        continue;
                    if (excludePinned && isChecked)
                        continue;
                    clbActions.Items.Add(new ActionListEntry(act.Id, act.Label), isChecked);
                }
                if (prevTop >= 0 && prevTop < clbActions.Items.Count)
                    clbActions.TopIndex = prevTop;
            }
            finally
            {
                clbActions.EndUpdate();
                syncingChecklist = false;
            }
            UpdateCountLabel();
        }

        cbOnlyPinned.CheckedChanged += (_, _) =>
        {
            if (syncingFilterFlags) return;
            syncingFilterFlags = true;
            if (cbOnlyPinned.Checked) cbExcludePinned.Checked = false;
            syncingFilterFlags = false;
            PopulateChecklist(txtSearch.Text);
        };
        cbExcludePinned.CheckedChanged += (_, _) =>
        {
            if (syncingFilterFlags) return;
            syncingFilterFlags = true;
            if (cbExcludePinned.Checked) cbOnlyPinned.Checked = false;
            syncingFilterFlags = false;
            PopulateChecklist(txtSearch.Text);
        };

        clbActions.ItemCheck += (_, e) =>
        {
            if (syncingChecklist)
                return;
            if (e.Index < 0 || e.Index >= clbActions.Items.Count)
                return;
            if (clbActions.Items[e.Index] is not ActionListEntry item)
                return;

            bool willBeChecked = e.NewValue == CheckState.Checked;
            if (willBeChecked
                && !pinnedOrder.Any(id => string.Equals(id, item.Id, StringComparison.OrdinalIgnoreCase))
                && pinnedOrder.Count >= MaxPinnedActions)
            {
                e.NewValue = CheckState.Unchecked;
                lblSelectedCount.Text = L.T(
                    $"Достигнут лимит пульта: максимум {MaxPinnedActions} быстрых кнопок!",
                    $"Deck limit reached: maximum {MaxPinnedActions} pinned actions!",
                    $"已达上限：最多只能固定 {MaxPinnedActions} 个快捷按钮！");
                return;
            }

            pinnedOrder.RemoveAll(id => string.Equals(id, item.Id, StringComparison.OrdinalIgnoreCase));
            if (willBeChecked)
                pinnedOrder.Add(item.Id);

            SetPinnedActions(pinnedOrder);
            UpdateCountLabel();
            ScheduleParentDeckRefresh();

            if (cbOnlyPinned.Checked || cbExcludePinned.Checked)
            {
                form.BeginInvoke(() =>
                {
                    if (!form.IsDisposed)
                        PopulateChecklist(txtSearch.Text);
                });
            }
        };

        txtSearch.TextChanged += (_, _) => PopulateChecklist(txtSearch.Text);
        PopulateChecklist(string.Empty);

        scrollBody.Controls.Add(bodyFlow);

        var btnFlow = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.RightToLeft,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Fill,
            Margin = ThemePalette.ScalePadding(form, 0, 8, 0, 0)
        };

        var btnClose = new Button
        {
            Text = L.T("Готово", "Done", "完成"),
            Tag = "primary",
            AutoSize = true,
            Padding = ThemePalette.ScalePadding(form, 14, 4, 14, 4),
            DialogResult = DialogResult.OK
        };

        var btnReset = new Button
        {
            Text = L.T("Сбросить по умолчанию", "Reset defaults", "恢复默认"),
            AutoSize = true,
            Padding = ThemePalette.ScalePadding(form, 10, 4, 10, 4),
            Margin = ThemePalette.ScalePadding(form, 0, 0, 6, 0)
        };
        btnReset.Click += (_, _) =>
        {
            foreach (var (_, cb) in checks)
                cb.Checked = true;
            HardwareSettings.DeckHiddenSectionsRaw = null;
            pinnedOrder.Clear();
            SetPinnedActions(pinnedOrder);
            PopulateChecklist(txtSearch.Text);
            onSaved?.Invoke();
        };

        foreach (var (id, cb) in checks)
        {
            string capturedId = id;
            cb.CheckedChanged += (_, _) =>
            {
                SetVisible(capturedId, cb.Checked);
                ScheduleParentDeckRefresh();
            };
        }

        btnFlow.Controls.Add(btnClose);
        btnFlow.Controls.Add(btnReset);

        root.Controls.Add(lblDesc, 0, 0);
        root.Controls.Add(scrollBody, 0, 1);
        root.Controls.Add(btnFlow, 0, 2);
        form.Controls.Add(root);
        form.AcceptButton = btnClose;
        form.CancelButton = btnClose;

        form.DpiChanged += (_, _) =>
        {
            int w = ThemePalette.Scale(form, 455);
            form.Padding = ThemePalette.ScalePadding(form, 14, 12, 14, 12);
            form.MinimumSize = ThemePalette.ScaleSize(form, 440, 420);
            lblDesc.MaximumSize = new Size(ThemePalette.Scale(form, 480), 0);
            lblExtraHeader.MaximumSize = new Size(ThemePalette.Scale(form, 460), 0);
            txtSearch.Width = w;
            filterFlagsFlow.MaximumSize = new Size(w, 0);
            clbActions.Width = w;
            clbActions.Height = ThemePalette.Scale(form, 180);
            lblExpWarning.MaximumSize = new Size(w, 0);
            btnClose.Padding = ThemePalette.ScalePadding(form, 14, 4, 14, 4);
            btnReset.Padding = ThemePalette.ScalePadding(form, 10, 4, 10, 4);
            ThemePalette.Apply(form);
            ThemePalette.EnsureFormFitsContent(form);
            ThemePalette.ClampFormToWorkingArea(form);
        };
        form.Shown += (_, _) =>
        {
            ThemePalette.EnsureFormFitsContent(form);
            ThemePalette.ClampFormToWorkingArea(form);
        };

        ThemePalette.Apply(form);
        ThemePalette.ClampFormToWorkingArea(form);
        return form;
    }
}
