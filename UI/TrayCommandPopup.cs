using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace MagicTray;

/// <summary>
/// «Пульт MagicTray» — компактная всплывающая панель над треем по левому клику (ЛКМ):
/// никаких вложенных меню («двойного проваливания»), все основные настройки, профили,
/// разгон, подсветка, ALS, питание и сервис доступны в 1–2 клика на 6 вкладках.
/// </summary>
internal sealed class TrayCommandPopup : Form
{
    private const int DwmwaWindowCornerPreference = 33;
    private const int DwmwcpRound = 2;
    private const int WmDisplayChange = 0x007E;
    private const int WmSetRedraw = 0x000B;
    private const uint RdwFullRepaint = 0x0001u | 0x0004u | 0x0080u | 0x0100u | 0x0400u; // INVALIDATE|ERASE|ALLCHILDREN|UPDATENOW|FRAME

    private sealed class SmoothPanel : Panel
    {
        internal SmoothPanel() { DoubleBuffered = true; }
    }

    private sealed class SmoothFlowLayoutPanel : FlowLayoutPanel
    {
        internal SmoothFlowLayoutPanel() { DoubleBuffered = true; }
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool RedrawWindow(IntPtr hWnd, IntPtr lprcUpdate, IntPtr hrgnUpdate, uint flags);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    private static TrayCommandPopup? _instance;
    private bool _buildingUi;
    private Panel? _bodyHost;
    private System.Windows.Forms.Timer? _prepopulateTimer;
    private Action? _refreshPeripheralDevicesUi;
    private int _displayChangePending;
    private bool _closePending;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= 0x02000000; // WS_EX_COMPOSITED — smooth tab switching without paint wave
            return cp;
        }
    }

    private IWin32Window? SafeModalOwner => IsDisposed || Disposing || _closePending || !Visible || !IsHandleCreated ? null : this;

    internal void RestoreFocusForTest() => RestoreFocusAfterSuppressedAction();

    internal void CloseAndRunForTest(Action action) => CloseAndRun(action);

    private void CloseSafely()
    {
        if (ReferenceEquals(_instance, this))
            _instance = null;
        if (IsDisposed || Disposing)
            return;
        try { Close(); }
        catch (ObjectDisposedException) { }
    }

    private void RequestDeferredClose(bool forceEvenIfPinned)
    {
        if (IsDisposed || Disposing || _closePending)
            return;
        if (_pinned && !forceEvenIfPinned)
            return;
        if (Volatile.Read(ref _modalChildDepth) > 0)
        {
            RequestSafeClose(forceEvenIfPinned);
            return;
        }
        _closePending = true;
        if (ReferenceEquals(_instance, this))
            _instance = null;
        if (Visible)
            Hide();
        if (IsHandleCreated)
        {
            try { BeginInvoke(CloseSafely); return; }
            catch { }
        }
        CloseSafely();
    }

    private void CloseAndRun(Action action, bool onlyIfUnpinned = false)
    {
        if (onlyIfUnpinned && _pinned)
        {
            action();
            return;
        }
        if (IsDisposed || Disposing)
        {
            action();
            return;
        }
        _closePending = true;
        if (ReferenceEquals(_instance, this))
            _instance = null;
        if (Visible)
            Hide();
        if (SynchronizationContext.Current is { } syncCtx)
        {
            syncCtx.Post(_ =>
            {
                CloseSafely();
                action();
            }, null);
            return;
        }
        if (IsHandleCreated)
        {
            try
            {
                BeginInvoke(() =>
                {
                    CloseSafely();
                    action();
                });
                return;
            }
            catch { }
        }
        CloseSafely();
        action();
    }

    private DialogResult ShowOwnedMessageBox(string text, string caption, MessageBoxButtons buttons, MessageBoxIcon icon)
        => SafeModalOwner is { } owner
            ? MessageBox.Show(owner, text, caption, buttons, icon)
            : MessageBox.Show(text, caption, buttons, icon);

    internal static Rectangle? GetVisibleBounds()
    {
        var inst = _instance;
        if (inst is null || inst.IsDisposed || !inst.Visible || !inst.IsHandleCreated)
            return null;
        try { return inst.Bounds; }
        catch { return null; }
    }

    private readonly SystemProfileService _profiles;
    private readonly SmartBacklightService _smartBacklight;
    private readonly BacklightScheduleService _schedule;
    private readonly BatteryProtectionService _batteryProtection;
    private readonly KeepAwakeService _keepAwake;
    private readonly ClipboardHistoryService _clipboard;
    private readonly CircleToSearchService _circleSearch;
    private readonly TextLayoutSwitchService _textLayout;
    private readonly Action _updateTrayIcon;
    private readonly Action<string> _notify;
    private readonly Action _openDrivers;
    private readonly Action _openConstructor;
    private readonly Action _openHelp;
    private readonly Action _openHotkeys;
    private readonly Action _openAppProfiles;
    private readonly Action _openFnKeys;
    private readonly Action<ApplicationUpdate> _installUpdate;
    private readonly Action? _onToggleBackgroundMode;
    private readonly Action<bool>? _onDgpuManualToggled;
    private readonly Action? _onAutoPowerDisabled;

    internal const int TabCount = 6;
    internal const int HotkeysTabIndex = 4;
    internal const int ToolsTabIndex = 5;

    private sealed class AutoCloseState
    {
        public int Depth;
        public long UntilTick;
    }

    private readonly PopupTabPosition _tabPosition;
    private readonly int _contentAreaWidth;
    private bool _pinned;
    private readonly AutoCloseState _autoClose = new();
    private volatile bool _deactivatedWhileSuppressed;
    private int _modalChildDepth;
    private bool _closeAfterModalChild;
    private readonly System.Windows.Forms.Timer? _focusWatchTimer;
    internal bool HasActiveModalChild => Volatile.Read(ref _modalChildDepth) > 0;
    internal bool CloseDeferredAfterModalForTest => _closeAfterModalChild;
    internal IWin32Window? SafeModalOwnerForTest => SafeModalOwner;
    private int _activeTab;
    private readonly List<Button> _tabButtons = [];
    private readonly List<Panel> _tabPages = [];
    private readonly List<FlowLayoutPanel> _tabStacks = [];
    private TabWheelMessageFilter? _wheelFilter;
    private readonly bool[] _tabPopulated = new bool[TabCount];
    private HardwareProfile _hw = HardwareCapabilities.Current;
    private Label? _lblTelemetry;
    private Button? _btnUpdate;
    private Button? _btnTheme;
    private ToolTip? _tip;
    private Action? _syncDeckTabUi;
    private Action? _syncGraphicsTabUi;
    private Action? _syncHotkeysTabUi;
    private Action? _syncToolsCompatUi;
    private Action? _syncPowerAutoSaverUi;
    private Action? _syncDeckBatteryUi;
    private Action? _syncPowerBatteryUi;
    private Action? _syncDeckRefreshUi;
    private Action? _syncDisplayRefreshUi;
    private Action? _syncBiosModeUi;
    private Action? _syncDeckDgpuUi;
    private Label? _lblBiosWarning;

    internal static void NotifyDgpuStateSynced()
    {
        var inst = _instance;
        if (inst is null || inst.IsDisposed || inst.Disposing || inst._closePending || !inst.IsHandleCreated)
            return;
        try
        {
            inst.BeginInvoke(() =>
            {
                if (inst.IsDisposed || inst.Disposing || inst._closePending) return;
                inst._syncDeckDgpuUi?.Invoke();
                inst._syncBiosModeUi?.Invoke();
                inst._syncGraphicsTabUi?.Invoke();
                if (inst._lblTelemetry is not null)
                    inst._lblTelemetry.Text = BuildCompactTelemetryText();
            });
        }
        catch { }
    }

    internal static void NotifyBiosPowerModeSynced()
    {
        var inst = _instance;
        if (inst is null || inst.IsDisposed || inst.Disposing || inst._closePending || !inst.IsHandleCreated)
            return;
        try
        {
            inst.BeginInvoke(() =>
            {
                if (inst.IsDisposed || inst.Disposing || inst._closePending) return;
                inst._syncBiosModeUi?.Invoke();
                if (inst._lblBiosWarning is not null)
                    inst._lblBiosWarning.Visible = false;
                if (inst._lblTelemetry is not null)
                    inst._lblTelemetry.Text = BuildCompactTelemetryText();
            });
        }
        catch { }
    }

    internal static void NotifyBiosPowerModeRejected(string message)
    {
        var inst = _instance;
        if (inst is null || inst.IsDisposed || inst.Disposing || inst._closePending || !inst.IsHandleCreated)
            return;
        try
        {
            inst.BeginInvoke(() =>
            {
                if (inst.IsDisposed || inst.Disposing || inst._closePending) return;
                inst._syncBiosModeUi?.Invoke();
                if (inst._lblBiosWarning is not null)
                {
                    inst._lblBiosWarning.Text = "⚠ " + message;
                    inst._lblBiosWarning.Visible = true;
                    ThemePalette.Apply(inst._lblBiosWarning);
                }
                if (inst._lblTelemetry is not null)
                    inst._lblTelemetry.Text = BuildCompactTelemetryText();
            });
        }
        catch { }
    }

    private void SyncAllBatteryUi()
    {
        _syncDeckBatteryUi?.Invoke();
        _syncPowerBatteryUi?.Invoke();
    }

    private sealed record BatteryModeButtonDef(BatteryProtectionMode Mode, Func<string> TextFactory, Func<string> TipFactory);

    private static readonly BatteryModeButtonDef[] BatteryModeButtons =
    [
        new(
            BatteryProtectionMode.Home,
            static () => L.T("Дом (40–70%)", "Home (40–70%)", "居家 (40–70%)"),
            static () => L.T(
                "Подзаряжает ниже 40% и останавливается на 70%: идеально при постоянной работе от розетки для продления срока службы АКБ.",
                "Recharges below 40% and stops at 70%: best longevity when mostly plugged in.",
                "低于 40% 开始充电并在 70% 停止：最适合长期插电保护电池寿命。")),
        new(
            BatteryProtectionMode.Office,
            static () => L.T("Офис (70–90%)", "Office (70–90%)", "办公 (70–90%)"),
            static () => L.T(
                "Подзаряжает ниже 70% и останавливается на 90%: баланс между ресурсом батареи и запасом автономности.",
                "Recharges below 70% and stops at 90%: good balance of battery health and runtime.",
                "低于 70% 开始充电并在 90% 停止：兼顾电池寿命与日常续航。")),
        new(
            BatteryProtectionMode.Travel,
            static () => L.T("Дорога (95–100%)", "Travel (95–100%)", "差旅 (95–100%)"),
            static () => L.T(
                "Подзаряжает при падении ниже 95% и заряжает до 100% — полный заряд в дорогу с защитой от микроподзарядок.",
                "Starts charging below 95% and fills to 100% for travel while minimizing trickle cycles.",
                "电量低于 95% 时开始并充至 100%，减少微小循环的同时确保出行满电。")),
        new(
            BatteryProtectionMode.Disabled,
            static () => L.T("Выкл (100%)", "Off (100%)", "关闭 (100%)"),
            static () => L.T(
                "Отключает аппаратный порог зарядки BIOS (0–100%, обычная зарядка до 100%).",
                "Disables BIOS charge limit (0–100%, standard 100% charging).",
                "关闭 BIOS 硬件充电上限（0–100%，恢复常规充满）。"))
    ];

    /// <summary>
    /// Создаёт единый блок кнопок выбора порога заряда и разовой зарядки до 100%
    /// для главной вкладки «Пульт» и вкладки «Питание и крышка».
    /// </summary>
    private static (FlowLayoutPanel Flow, Action Sync) CreateBatteryChargeFlow(
        Control dpiHost,
        ToolTip? tip,
        Action<string> notify,
        Action syncAllBatteryUi,
        bool compact,
        bool includePrefixLabel,
        Font? fontOverride = null)
    {
        var batFlow = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = true,
            AutoSize = true,
            Margin = compact ? ThemePalette.ScalePadding(dpiHost, 0, 0, 0, 6) : new Padding(0)
        };
        if (includePrefixLabel)
        {
            batFlow.Controls.Add(new Label
            {
                Text = L.T("Заряд:", "Charge:", "充电："),
                AutoSize = true,
                Font = fontOverride,
                Margin = ThemePalette.ScalePadding(dpiHost, 0, 4, 6, 0)
            });
        }

        Padding btnPad = compact
            ? ThemePalette.ScalePadding(dpiHost, 7, 2, 7, 2)
            : ThemePalette.ScalePadding(dpiHost, 8, 3, 8, 3);
        Padding btnMargin = compact
            ? ThemePalette.ScalePadding(dpiHost, 0, 0, 4, 2)
            : ThemePalette.ScalePadding(dpiHost, 0, 0, 5, 4);
        Font? btnFont = fontOverride ?? (compact ? ThemePalette.SmallFont : null);

        var batBtns = new List<(BatteryProtectionMode Mode, Button Btn)>(BatteryModeButtons.Length);
        var btnOnce = new Button
        {
            Text = L.T("До 100% один раз", "100% once", "单次 100%"),
            Font = btnFont,
            Tag = HardwareSettings.ChargeOnceReturnMode.HasValue ? "warning" : null,
            AutoSize = true,
            Padding = btnPad,
            Margin = btnMargin
        };
        AdminBadgePainter.AttachCornerShield(btnOnce);

        void Sync()
        {
            if (batFlow.IsDisposed)
                return;
            var curMode = HardwareSettings.BatteryProtection;
            bool chargeOnceActive = HardwareSettings.ChargeOnceReturnMode.HasValue;
            foreach (var (m, btn) in batBtns)
            {
                string? wantTag = !chargeOnceActive && curMode == m ? "primary" : null;
                if (!Equals(btn.Tag, wantTag))
                {
                    btn.Tag = wantTag;
                    ThemePalette.Apply(btn);
                }
            }
            string? wantOnceTag = chargeOnceActive ? "warning" : null;
            if (!Equals(btnOnce.Tag, wantOnceTag))
            {
                btnOnce.Tag = wantOnceTag;
                ThemePalette.Apply(btnOnce);
            }
        }

        bool batBusy = false;
        void SetBatteryButtonsBusy(bool busy)
        {
            batBusy = busy;
            if (batFlow.IsDisposed)
                return;
            foreach (var (_, btn) in batBtns)
            {
                if (!btn.IsDisposed)
                    btn.Enabled = !busy;
            }
            if (!btnOnce.IsDisposed)
                btnOnce.Enabled = !busy;
            batFlow.UseWaitCursor = busy;
        }

        foreach (var def in BatteryModeButtons)
        {
            var capturedMode = def.Mode;
            var b = new Button
            {
                Text = def.TextFactory(),
                Font = btnFont,
                AutoSize = true,
                Padding = btnPad,
                Margin = btnMargin
            };
            AdminBadgePainter.AttachCornerShield(b);
            if (tip is not null)
                tip.SetToolTip(b, def.TipFactory());
            b.Click += async (_, _) =>
            {
                if (batBusy)
                    return;
                SetBatteryButtonsBusy(true);
                try
                {
                    await HardwareCommand.ApplyAsync(
                        () => PrivilegedHardware.TryRunBatteryTaskAsync(capturedMode),
                        "--set-battery-mode",
                        capturedMode.ToString(),
                        L.T("Не удалось изменить режим батареи.", "Could not change battery mode.", "无法更改电池模式。"),
                        () =>
                        {
                            HardwareSettings.BatteryProtection = capturedMode;
                            HardwareSettings.PreferredBatteryProtection = capturedMode;
                            HardwareSettings.ChargeOnceReturnMode = null;
                            BatteryProtectionMenu.NotifyProtectionStateChanged();
                        });
                }
                finally
                {
                    SetBatteryButtonsBusy(false);
                }
            };
            batBtns.Add((capturedMode, b));
            batFlow.Controls.Add(b);
        }

        if (tip is not null)
        {
            tip.SetToolTip(btnOnce, L.T(
                "Временно разрешает зарядиться до 100%, держит 25 мин от сети для калибровки контроллера батареи и сам возвращает прежний лимит (70% или 90%).",
                "Temporarily charges to 100% once, holds 25 min on AC to calibrate the battery controller, then restores your previous limit (70% or 90%).",
                "单次充至 100%，满电后插电保持 25 分钟以校准电池控制器，随后自动恢复原上限（70% 或 90%）。"));
        }
        btnOnce.Click += async (_, _) =>
        {
            if (batBusy)
                return;
            SetBatteryButtonsBusy(true);
            try
            {
                await BatteryProtectionMenu.ToggleChargeOnceAsync(
                    HardwareSettings.BatteryProtection ?? BatteryProtectionMode.Home,
                    HardwareSettings.ChargeOnceReturnMode,
                    notify);
            }
            finally
            {
                SetBatteryButtonsBusy(false);
            }
        };
        batFlow.Controls.Add(btnOnce);

        void OnProtectionChangedElsewhere()
        {
            if (batFlow.IsDisposed)
                return;
            try
            {
                if (batFlow.InvokeRequired)
                    batFlow.BeginInvoke(Sync);
                else
                    if (!batFlow.IsDisposed && batFlow.FindForm() is not { IsDisposed: true } and not { Disposing: true })
                Sync();
            }
            catch { }
        }
        BatteryProtectionMenu.ProtectionStateChanged += OnProtectionChangedElsewhere;
        batFlow.Disposed += (_, _) => BatteryProtectionMenu.ProtectionStateChanged -= OnProtectionChangedElsewhere;

        Sync();
        return (batFlow, Sync);
    }

    internal static string FormatActiveProfileOverrideNote(string profileName, int? cpuMaxFreqMhz)
    {
        string capStr = cpuMaxFreqMhz is { } mhz && mhz > 0
            ? L.T($" (потолок {mhz} МГц)", $" ({mhz} MHz cap)", $"（上限 {mhz} MHz）")
            : "";
        return L.T(
            $"● Управляется активным профилем «{profileName}»{capStr}. Показаны текущие временные значения; изменение здесь заменит их до следующего переключения профиля.",
            $"● Controlled by active profile \"{profileName}\"{capStr}. Showing current temporary values; manual edits here override them until the next profile switch.",
            $"● 当前由配置“{profileName}”接管{capStr}。此处显示实时生效值，手动修改将覆盖至下次切换配置。");
    }

    internal static void ApplyWrappedNoteLayout(Label label, int maxWidth, int extraVerticalPadPx = 2)
    {
        int clampedW = Math.Max(80, maxWidth);
        label.UseMnemonic = false;
        label.AutoSize = true;
        label.MaximumSize = new Size(clampedW, 0);
        if (!ThemePalette.IsSelfVisible(label) || string.IsNullOrEmpty(label.Text))
        {
            label.MinimumSize = Size.Empty;
            return;
        }
        var font = label.Font ?? ThemePalette.SmallFont;
        var flags = TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix;
        var measuredAtMax = TextRenderer.MeasureText(label.Text, font, new Size(clampedW, int.MaxValue), flags);
        int padX = Math.Max(10, extraVerticalPadPx * 4);
        int safeW = Math.Min(clampedW, measuredAtMax.Width + padX);
        var measuredAtSafeW = TextRenderer.MeasureText(label.Text, font, new Size(safeW, int.MaxValue), flags);
        int safeH = Math.Max(measuredAtMax.Height, measuredAtSafeW.Height) + Math.Max(0, extraVerticalPadPx);
        label.MinimumSize = new Size(safeW, safeH);
    }

    internal static Form CreateCpuIgpuCardForLayoutTest(
        Font font,
        Size hostSize,
        IntegratedGpuVendor igpuVendor,
        string activeProfileName,
        int? cpuMaxFreqMhz = null)
    {
        var form = new Form
        {
            FormBorderStyle = FormBorderStyle.None,
            StartPosition = FormStartPosition.Manual,
            ShowInTaskbar = false,
            ClientSize = hostSize,
            Font = font
        };
        form.Padding = ThemePalette.ScalePadding(form, 8);
        ThemePalette.Apply(form);

        int padH = form.Padding.Horizontal;
        int cardW = Math.Max(ThemePalette.Scale(form, 300), form.ClientSize.Width - padH - ThemePalette.Scale(form, 16));
        int innerW = Math.Max(ThemePalette.Scale(form, 240), cardW - ThemePalette.Scale(form, 13) - ThemePalette.Scale(form, 11) - ThemePalette.Scale(form, 4));

        float dpiScale = ThemePalette.DpiScaleOverrideForTest ?? (form.DeviceDpi > 0 ? form.DeviceDpi / 96f : 1f);
        var smallFont = new Font("Segoe UI", Math.Max(9f, 11.3f * dpiScale), FontStyle.Regular, GraphicsUnit.Pixel);
        var boldFont = new Font("Segoe UI", Math.Max(10f, 12f * dpiScale), FontStyle.Bold, GraphicsUnit.Pixel);
        form.Disposed += (_, _) =>
        {
            smallFont.Dispose();
            boldFont.Dispose();
        };

        var card = new DeckCardPanel
        {
            Tag = "deck-card",
            BorderStyle = BorderStyle.None,
            Width = cardW,
            MinimumSize = new Size(cardW, 0),
            MaximumSize = new Size(cardW, 0),
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Padding = ThemePalette.ScalePadding(form, 13, 8, 11, 8),
            Margin = new Padding(0)
        };
        var flow = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            MaximumSize = new Size(innerW, 0),
            Dock = DockStyle.Fill,
            Tag = "card"
        };
        flow.Controls.Add(new Label
        {
            Text = L.T("Процессор и встроенная графика", "CPU & Integrated GPU", "处理器与核显"),
            Font = boldFont,
            Tag = "accent",
            UseMnemonic = false,
            AutoSize = true,
            MaximumSize = new Size(innerW, 0),
            Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 3)
        });

        var lblNote = new Label
        {
            Name = "lblProfileOverrideNote",
            AutoSize = true,
            UseMnemonic = false,
            Font = smallFont,
            Tag = "accent",
            Text = FormatActiveProfileOverrideNote(activeProfileName, cpuMaxFreqMhz),
            Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 6),
            Visible = true
        };
        ApplyWrappedNoteLayout(lblNote, innerW, ThemePalette.Scale(form, 2));

        var cpuRow = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, WrapContents = true, AutoSize = true, MaximumSize = new Size(innerW, 0), Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 5) };
        cpuRow.Controls.Add(new Label { Text = "CPU Turbo Boost:", Font = font, AutoSize = true, Margin = ThemePalette.ScalePadding(form, 0, 5, 8, 0) });
        var cmbTurbo = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Font = font };
        cmbTurbo.Items.AddRange([
            L.T("Включён (стандартный)", "Enabled (standard)", "开启（标准）"),
            L.T($"Игровой (до {GpuController.CurrentGamingCapGhzLabel} ГГц — отдаёт TDP графике)", $"Gaming cap (≤{GpuController.CurrentGamingCapGhzLabel} GHz — frees TDP for GPU)", $"游戏限频（≤{GpuController.CurrentGamingCapGhzLabel} GHz）"),
            L.T("Мягкий (Efficient Enabled)", "Efficient Enabled", "高效节能"),
            L.T("Отключён (тишина / батарея)", "Disabled (quiet / battery)", "完全关闭")
        ]);
        cmbTurbo.Width = Math.Min(ThemePalette.MeasureComboWidth(cmbTurbo, form, 240), innerW);
        cmbTurbo.SelectedIndex = (int)GpuController.CurrentEffectiveTurboBoostMode;
        cpuRow.Controls.Add(cmbTurbo);

        var igpuRow = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, WrapContents = true, AutoSize = true, MaximumSize = new Size(innerW, 0) };
        igpuRow.Controls.Add(new Label
        {
            Text = igpuVendor == IntegratedGpuVendor.Amd ? L.T("AMD Radeon:", "AMD Radeon:", "AMD 核显：") : L.T("Встроенная iGPU:", "Integrated iGPU:", "核显模式："),
            Font = font,
            AutoSize = true,
            Margin = ThemePalette.ScalePadding(form, 0, 5, 8, 0)
        });
        var cmbIgpu = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Font = font };
        cmbIgpu.Items.AddRange([
            L.T("Макс. производительность", "Max performance", "最高性能"),
            L.T("Сбалансированный", "Balanced", "平衡"),
            L.T("Экономия батареи", "Max battery", "最长续航")
        ]);
        cmbIgpu.Width = Math.Min(ThemePalette.MeasureComboWidth(cmbIgpu, form, 195), innerW);
        cmbIgpu.SelectedIndex = (int)GpuController.CurrentEffectiveIgpuPowerMode;
        igpuRow.Controls.Add(cmbIgpu);

        flow.Controls.Add(lblNote);
        flow.Controls.Add(cpuRow);
        flow.Controls.Add(igpuRow);
        card.Controls.Add(flow);
        form.Controls.Add(card);
        ThemePalette.Apply(form);
        form.PerformLayout();
        return form;
    }

    internal static Form CreateBatteryCardsForLayoutTest(Font font, Size hostSize)
    {
        var form = new Form
        {
            FormBorderStyle = FormBorderStyle.None,
            StartPosition = FormStartPosition.Manual,
            ShowInTaskbar = false,
            ClientSize = hostSize,
            Padding = new Padding(8),
            Font = font
        };
        ThemePalette.Apply(form);

        int cardW = Math.Max(260, form.ClientSize.Width - form.Padding.Horizontal - SystemInformation.VerticalScrollBarWidth - 6);
        int innerW = Math.Max(220, cardW - 20);
        var stack = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            Dock = DockStyle.Fill,
            AutoScroll = true
        };

        float dpiScaleCard = ThemePalette.DpiScaleOverrideForTest ?? (form.DeviceDpi > 0 ? form.DeviceDpi / 96f : 1f);
        var boldFont = new Font("Segoe UI", Math.Max(10f, 12f * dpiScaleCard), FontStyle.Bold, GraphicsUnit.Pixel);
        form.Disposed += (_, _) => boldFont.Dispose();

        var sections = new List<(Panel Card, FlowLayoutPanel CardFlow, Label TitleLbl, FlowLayoutPanel BatFlow)>();

        void AddSection(string title, bool compact, bool includePrefix)
        {
            var card = new Panel
            {
                Tag = "card",
                Width = cardW,
                MinimumSize = new Size(cardW, 0),
                MaximumSize = new Size(cardW, 0),
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Padding = new Padding(10, 6, 10, 6),
                Margin = new Padding(0, 0, 0, 5)
            };
            var cardFlow = new FlowLayoutPanel
            {
                FlowDirection = FlowDirection.TopDown,
                WrapContents = false,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                MaximumSize = new Size(innerW, 0),
                Dock = DockStyle.Fill,
                Tag = "card"
            };
            var lblTitle = new Label
            {
                Text = title,
                Font = boldFont,
                Tag = "accent",
                AutoSize = true,
                MaximumSize = new Size(innerW, 0),
                Margin = new Padding(0, 0, 0, 3)
            };
            cardFlow.Controls.Add(lblTitle);
            var (batFlow, _) = CreateBatteryChargeFlow(form, null, _ => { }, () => { }, compact, includePrefix, fontOverride: font);
            batFlow.MaximumSize = new Size(innerW, 0);
            cardFlow.Controls.Add(batFlow);
            card.Controls.Add(cardFlow);
            stack.Controls.Add(card);
            sections.Add((card, cardFlow, lblTitle, batFlow));
        }

        void SyncSectionWidths()
        {
            int avail = stack.ClientSize.Width > 0
                ? stack.ClientSize.Width
                : Math.Max(260, form.ClientSize.Width - form.Padding.Horizontal);
            int scrollReserve = stack.VerticalScroll.Visible ? 0 : SystemInformation.VerticalScrollBarWidth;
            int cw = Math.Max(260, avail - scrollReserve - 6);
            int iw = Math.Max(220, cw - 20);
            foreach (var (card, cardFlow, lblTitle, batFlow) in sections)
            {
                if (card.Width == cw && card.MaximumSize.Width == cw && batFlow.MaximumSize.Width == iw)
                    continue;
                card.MinimumSize = new Size(cw, 0);
                card.MaximumSize = new Size(cw, 0);
                card.Width = cw;
                cardFlow.MaximumSize = new Size(iw, 0);
                lblTitle.MaximumSize = new Size(iw, 0);
                batFlow.MaximumSize = new Size(iw, 0);
            }
        }

        AddSection(L.T("Батарея и подсветка", "Battery & Backlight", "电池与背光"), compact: true, includePrefix: true);
        AddSection(L.T("Ограничение заряда (BIOS)", "Charge Limit (BIOS)", "充电限制 (BIOS)"), compact: false, includePrefix: false);
        stack.SizeChanged += (_, _) => SyncSectionWidths();
        form.HandleCreated += (_, _) => SyncSectionWidths();
        form.Controls.Add(stack);
        ThemePalette.Apply(form);
        SyncSectionWidths();
        return form;
    }

    private void SyncAllRefreshUi()
    {
        _syncDeckRefreshUi?.Invoke();
        _syncDisplayRefreshUi?.Invoke();
    }

    private TrayCommandPopup(bool forModalGuardTest)
    {
        _ = forModalGuardTest;
        _profiles = null!;
        _smartBacklight = null!;
        _schedule = null!;
        _batteryProtection = null!;
        _keepAwake = null!;
        _clipboard = null!;
        _circleSearch = null!;
        _textLayout = null!;
        _updateTrayIcon = static () => { };
        _notify = static _ => { };
        _openDrivers = static () => { };
        _openConstructor = static () => { };
        _openHelp = static () => { };
        _openHotkeys = static () => { };
        _openAppProfiles = static () => { };
        _openFnKeys = static () => { };
        _installUpdate = static _ => { };
        _onToggleBackgroundMode = null;
        _onDgpuManualToggled = null;
        _onAutoPowerDisabled = null;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        Size = new Size(200, 120);
    }

    internal static TrayCommandPopup CreateForModalGuardTest() => new(forModalGuardTest: true);

    internal static TrayCommandPopup CreateForScreenshot(int initialTab)
    {
        Action<string> noopNotify = static _ => { };
        Action noop = static () => { };
        var profiles = new SystemProfileService(noopNotify, noop);
        profiles.UseMemoryDefaultsForScreenshot(HardwareCapabilities.Current);
        var smartBacklight = new SmartBacklightService();
        var schedule = new BacklightScheduleService();
        var batteryProtection = new BatteryProtectionService();
        var keepAwake = new KeepAwakeService(noopNotify);
        var clipboard = new ClipboardHistoryService(IntPtr.Zero);
        var circleSearch = new CircleToSearchService(IntPtr.Zero);
        var textLayout = new TextLayoutSwitchService(IntPtr.Zero);

        var popup = new TrayCommandPopup(
            initialTab,
            profiles,
            smartBacklight,
            schedule,
            batteryProtection,
            keepAwake,
            clipboard,
            circleSearch,
            textLayout,
            noop,
            noopNotify,
            noop,
            noop,
            noop,
            noop,
            noop,
            noop,
            static _ => { },
            initialPinned: true,
            onToggleBackgroundMode: noop);

        popup._focusWatchTimer?.Stop();
        popup.FormClosed += (_, _) =>
        {
            textLayout.Dispose();
            circleSearch.Dispose();
            clipboard.Dispose();
            keepAwake.Dispose();
            batteryProtection.Dispose();
            schedule.Dispose();
            smartBacklight.Dispose();
            profiles.Dispose();
        };
        return popup;
    }

    internal void RunModalChildForTest(Action action, bool hideWhileOpen = false)
        => RunModalChild(action, hideWhileOpen);

    private TrayCommandPopup(
        int initialTab,
        SystemProfileService profiles,
        SmartBacklightService smartBacklight,
        BacklightScheduleService schedule,
        BatteryProtectionService batteryProtection,
        KeepAwakeService keepAwake,
        ClipboardHistoryService clipboard,
        CircleToSearchService circleSearch,
        TextLayoutSwitchService textLayout,
        Action updateTrayIcon,
        Action<string> notify,
        Action openDrivers,
        Action openConstructor,
        Action openHelp,
        Action openHotkeys,
        Action openAppProfiles,
        Action openFnKeys,
        Action<ApplicationUpdate> installUpdate,
        bool initialPinned = false,
        Action? onToggleBackgroundMode = null,
        Action<bool>? onDgpuManualToggled = null,
        Action? onAutoPowerDisabled = null)
    {
        _activeTab = Math.Clamp(initialTab, 0, TabCount - 1);
        _pinned = initialPinned;
        _tabPosition = HardwareSettings.PopupTabPosition;
        _profiles = profiles;
        _smartBacklight = smartBacklight;
        _schedule = schedule;
        _batteryProtection = batteryProtection;
        _keepAwake = keepAwake;
        _clipboard = clipboard;
        _circleSearch = circleSearch;
        _textLayout = textLayout;
        _updateTrayIcon = updateTrayIcon;
        _notify = notify;
        _openDrivers = openDrivers;
        _openConstructor = openConstructor;
        _openHelp = openHelp;
        _openHotkeys = openHotkeys;
        _openAppProfiles = openAppProfiles;
        _openFnKeys = openFnKeys;
        _installUpdate = installUpdate;
        _onToggleBackgroundMode = onToggleBackgroundMode;
        _onDgpuManualToggled = onDgpuManualToggled;
        _onAutoPowerDisabled = onAutoPowerDisabled;

        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        TopMost = true;
        KeyPreview = true;
        var baseSize = GetBaseClientSize(_tabPosition);
        ClientSize = ThemePalette.ScaleSize(this, baseSize.Width, baseSize.Height);
        Padding = ThemePalette.ScalePadding(this, 8);
        var wa = Screen.FromPoint(Cursor.Position).WorkingArea;
        int maxPopupW = Math.Max(ThemePalette.Scale(this, 360), wa.Width - ThemePalette.Scale(this, 16));
        int maxPopupH = Math.Max(ThemePalette.Scale(this, 360), wa.Height - ThemePalette.Scale(this, 16));
        if (ClientSize.Width > maxPopupW || ClientSize.Height > maxPopupH)
            ClientSize = new Size(Math.Min(ClientSize.Width, maxPopupW), Math.Min(ClientSize.Height, maxPopupH));
        if (_tabPosition == PopupTabPosition.Left)
        {
            int railReserve = ThemePalette.Scale(this, 114) + ThemePalette.Scale(this, 8);
            _contentAreaWidth = Math.Max(ThemePalette.Scale(this, 360), ClientSize.Width - railReserve);
        }
        else
        {
            _contentAreaWidth = ClientSize.Width;
        }

        Location = new Point(
            Math.Max(wa.Left + 8, wa.Right - Width - ThemePalette.Scale(this, 10)),
            Math.Max(wa.Top + 8, wa.Bottom - Height - ThemePalette.Scale(this, 10)));

        BuildUi();

        void OnUpdateChanged()
        {
            if (IsDisposed || Disposing || _closePending || !IsHandleCreated)
                return;
            try
            {
                BeginInvoke(() =>
                {
                    if (!IsDisposed && !Disposing && !_closePending)
                        SyncUpdateBadge();
                });
            }
            catch { }
        }
        ApplicationUpdateWatcher.Changed += OnUpdateChanged;
        FormClosed += (_, _) => ApplicationUpdateWatcher.Changed -= OnUpdateChanged;

        KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Escape)
            {
                e.Handled = true;
                RequestSafeClose(forceEvenIfPinned: true);
            }
            else if (e.Control && e.KeyCode >= Keys.D1 && e.KeyCode <= Keys.D6)
            {
                e.Handled = true;
                e.SuppressKeyPress = true;
                SelectTab(e.KeyCode - Keys.D1);
            }
        };
        Activated += (_, _) => _deactivatedWhileSuppressed = false;
        Deactivate += (_, _) =>
        {
            if (IsDisposed || Disposing || _closePending)
                return;

            if (Volatile.Read(ref _modalChildDepth) > 0)
            {
                _deactivatedWhileSuppressed = true;
                return;
            }

            if (!ShouldCloseOnDeactivate(
                _pinned,
                Volatile.Read(ref _autoClose.Depth),
                Environment.TickCount64,
                Volatile.Read(ref _autoClose.UntilTick),
                IsForegroundOwnedByCurrentProcess()))
            {
                _deactivatedWhileSuppressed = true;
                return;
            }

            RequestDeferredClose(forceEvenIfPinned: false);
        };

        void OnProfileStateChanged()
        {
            if (IsDisposed || Disposing || _closePending || !IsHandleCreated)
                return;
            try
            {
                BeginInvoke(() =>
                {
                    if (IsDisposed || Disposing || _closePending) return;
                    _syncDeckTabUi?.Invoke();
                    _syncGraphicsTabUi?.Invoke();
                    SyncAllBatteryUi();
                    SyncAllRefreshUi();
                    if (_lblTelemetry is not null && !_lblTelemetry.IsDisposed) _lblTelemetry.Text = BuildCompactTelemetryText();
                });
            }
            catch { }
        }
        _profiles.ActiveStateChanged += OnProfileStateChanged;
        FormClosed += (_, _) => _profiles.ActiveStateChanged -= OnProfileStateChanged;

        _focusWatchTimer = new System.Windows.Forms.Timer { Interval = 250 };
        _focusWatchTimer.Tick += (_, _) =>
        {
            if (IsDisposed || Disposing || _closePending || !Visible)
                return;

            if (ShouldAutoCloseFromFocusPoll(
                _pinned,
                Volatile.Read(ref _autoClose.Depth),
                Volatile.Read(ref _modalChildDepth),
                Environment.TickCount64,
                Volatile.Read(ref _autoClose.UntilTick),
                IsForegroundOwnedByCurrentProcess()))
            {
                RequestDeferredClose(forceEvenIfPinned: false);
            }
        };
        _focusWatchTimer.Start();
        _wheelFilter = new TabWheelMessageFilter(this);
        Application.AddMessageFilter(_wheelFilter);
        Disposed += (_, _) =>
        {
            if (_wheelFilter is { } wf)
            {
                _wheelFilter = null;
                Application.RemoveMessageFilter(wf);
            }
        };
        FormClosed += (_, _) =>
        {
            if (ReferenceEquals(_instance, this))
                _instance = null;
            if (_wheelFilter is { } wf)
            {
                _wheelFilter = null;
                Application.RemoveMessageFilter(wf);
            }
            _focusWatchTimer?.Stop();
            _focusWatchTimer?.Dispose();
            _prepopulateTimer?.Stop();
            _prepopulateTimer?.Dispose();
            _prepopulateTimer = null;
            _tip?.Dispose();
            _tip = null;
        };
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        StartProgressiveTabPrepopulate();
    }

    private void StartProgressiveTabPrepopulate()
    {
        if (IsDisposed || Disposing || _closePending || _prepopulateTimer is not null)
            return;

        _prepopulateTimer = new System.Windows.Forms.Timer { Interval = 65 };
        _prepopulateTimer.Tick += (_, _) =>
        {
            if (IsDisposed || Disposing || _closePending || !Visible)
            {
                StopProgressiveTabPrepopulate();
                return;
            }

            if (_prepopulateTimer is { Interval: > 30 } t)
                t.Interval = 30;

            int next = FindNextUnpopulatedTabIndex(_tabPopulated, _activeTab);
            if (next < 0)
            {
                StopProgressiveTabPrepopulate();
                return;
            }

            EnsureTabPopulated(next);
            if (!IsDisposed && !Disposing && !_closePending && next >= 0 && next < _tabPages.Count && next != _activeTab)
            {
                var bgPage = _tabPages[next];
                if (!bgPage.IsDisposed && !bgPage.Visible)
                {
                    bool freeze = _bodyHost is { IsDisposed: false, IsHandleCreated: true };
                    if (freeze)
                        _ = SendMessage(_bodyHost!.Handle, WmSetRedraw, IntPtr.Zero, IntPtr.Zero);
                    try
                    {
                        bgPage.SendToBack();
                        bgPage.Visible = true;
                        if (_activeTab >= 0 && _activeTab < _tabPages.Count && !_tabPages[_activeTab].IsDisposed)
                            _tabPages[_activeTab].BringToFront();
                    }
                    finally
                    {
                        if (freeze && _bodyHost is { IsDisposed: false, IsHandleCreated: true })
                            _ = SendMessage(_bodyHost.Handle, WmSetRedraw, new IntPtr(1), IntPtr.Zero);
                    }
                }
            }
        };
        _prepopulateTimer.Start();
    }

    private void StopProgressiveTabPrepopulate()
    {
        if (_prepopulateTimer is { } timer)
        {
            _prepopulateTimer = null;
            timer.Stop();
            timer.Dispose();
        }
    }

    internal static int FindNextUnpopulatedTabIndex(bool[] populated, int activeTab)
    {
        if (populated is null || populated.Length == 0)
            return -1;

        for (int offset = 1; offset <= populated.Length; offset++)
        {
            int idx = (Math.Max(0, activeTab) + offset) % populated.Length;
            if (!populated[idx])
                return idx;
        }
        return -1;
    }

    internal static void Toggle(
        int initialTab,
        SystemProfileService profiles,
        SmartBacklightService smartBacklight,
        BacklightScheduleService schedule,
        BatteryProtectionService batteryProtection,
        KeepAwakeService keepAwake,
        ClipboardHistoryService clipboard,
        CircleToSearchService circleSearch,
        TextLayoutSwitchService textLayout,
        Action updateTrayIcon,
        Action<string> notify,
        Action openDrivers,
        Action openConstructor,
        Action openHelp,
        Action openHotkeys,
        Action openAppProfiles,
        Action openFnKeys,
        Action<ApplicationUpdate> installUpdate,
        Action? onToggleBackgroundMode = null,
        Action<bool>? onDgpuManualToggled = null,
        Action? onAutoPowerDisabled = null,
        bool activateOnly = false)
    {
        if (_instance is { IsDisposed: false, Disposing: false, _closePending: false } existing)
        {
            try
            {
                if (activateOnly)
                {
                    existing.ExtendAutoCloseSuppression(700);
                    if (initialTab != existing._activeTab)
                        existing.SelectTab(initialTab);
                    if (!existing.IsDisposed && !existing.Disposing && !existing._closePending && existing.IsHandleCreated)
                    {
                        existing.Activate();
                        SetForegroundWindow(existing.Handle);
                    }
                    return;
                }
                if (initialTab != existing._activeTab)
                {
                    existing.SelectTab(initialTab);
                    if (!existing.IsDisposed && !existing.Disposing && !existing._closePending && existing.IsHandleCreated)
                        SetForegroundWindow(existing.Handle);
                    return;
                }
                existing.RequestSafeClose(forceEvenIfPinned: true);
                return;
            }
            catch (ObjectDisposedException)
            {
                if (ReferenceEquals(_instance, existing))
                    _instance = null;
            }
        }

        var popup = new TrayCommandPopup(
            initialTab, profiles, smartBacklight, schedule, batteryProtection, keepAwake, clipboard, circleSearch, textLayout,
            updateTrayIcon, notify, openDrivers, openConstructor, openHelp, openHotkeys, openAppProfiles, openFnKeys,
            installUpdate, initialPinned: false, onToggleBackgroundMode: onToggleBackgroundMode,
            onDgpuManualToggled: onDgpuManualToggled, onAutoPowerDisabled: onAutoPowerDisabled);
        _instance = popup;
        popup.ExtendAutoCloseSuppression(activateOnly ? 800 : 350);
        try
        {
            popup.Show();
            if (!popup.IsDisposed && !popup.Disposing && !popup._closePending && popup.IsHandleCreated)
                popup.Activate();
            if (!popup.IsDisposed && !popup.Disposing && !popup._closePending && popup.IsHandleCreated)
                SetForegroundWindow(popup.Handle);
        }
        catch (ObjectDisposedException)
        {
            if (ReferenceEquals(_instance, popup))
                _instance = null;
        }
    }

    internal static string BuildRestartElevatedArgs(int currentPid)
        => AppPaths.AppendPortableArg($"--restart-after {currentPid}");

    internal static PopupTabPosition NextTabPosition(PopupTabPosition current) => current switch
    {
        PopupTabPosition.Bottom => PopupTabPosition.Left,
        PopupTabPosition.Left => PopupTabPosition.Top,
        _ => PopupTabPosition.Bottom
    };

    internal static Size GetBaseClientSize(PopupTabPosition position) => position == PopupTabPosition.Left
        ? new Size(712, 596)
        : new Size(596, 596);

    internal static string FormatActiveProfileStatus(int activeSlot, IReadOnlyList<SystemProfileService.SystemProfile> profiles)
    {
        if (activeSlot >= 0 && activeSlot < profiles.Count)
        {
            string name = profiles[activeSlot].Name;
            return L.T(
                $"● Активен: {activeSlot + 1}. {name}",
                $"● Active: {activeSlot + 1}. {name}",
                $"● 当前生效：{activeSlot + 1}. {name}");
        }
        return L.T(
            "Активен: Стандартный (профиль не выбран)",
            "Active: Standard (no session profile)",
            "当前生效：标准（未启用临时配置）");
    }

    internal static int ComputeTrackBarStepFromX(int x, int width, int min, int max, int thumbMarginPx = 12)
    {
        if (max <= min) return min;
        int usable = Math.Max(1, width - thumbMarginPx * 2);
        double ratio = Math.Clamp((double)(x - thumbMarginPx) / usable, 0.0, 1.0);
        return min + (int)Math.Round(ratio * (max - min));
    }

    internal static bool ShouldCloseOnDeactivate(
        bool pinned,
        int suppressDepth,
        long nowTickMs,
        long suppressUntilTickMs,
        bool isForegroundOwnedByCurrentProcess)
    {
        return !pinned
            && suppressDepth <= 0
            && nowTickMs >= suppressUntilTickMs
            && !isForegroundOwnedByCurrentProcess;
    }

    internal static bool ShouldAutoCloseFromFocusPoll(
        bool pinned,
        int suppressDepth,
        int modalChildDepth,
        long nowTickMs,
        long suppressUntilTickMs,
        bool isForegroundOwnedByCurrentProcess)
    {
        return !pinned
            && suppressDepth <= 0
            && modalChildDepth <= 0
            && nowTickMs >= suppressUntilTickMs
            && !isForegroundOwnedByCurrentProcess;
    }

    internal static bool IsStandaloneProcessWindow(Control? control)
    {
        if (control is DriverManagerForm
            or ExtendedTools.InfoAndHelpForm
            or LiveTelemetryMiniMonitorForm
            or ExperimentalFeaturesForm
            or LaptopCheckupWizardForm)
            return true;
        if (control is Form form && form.Owner is { } owner && !ReferenceEquals(owner, form))
            return IsStandaloneProcessWindow(owner);
        return false;
    }

    private static bool IsForegroundOwnedByCurrentProcess()
    {
        IntPtr fg = GetForegroundWindow();
        if (fg == IntPtr.Zero)
            return false;
        _ = GetWindowThreadProcessId(fg, out uint pid);
        if (pid != (uint)Environment.ProcessId)
            return false;
        if (IsStandaloneProcessWindow(Control.FromHandle(fg)))
            return false;
        return true;
    }

    internal void RequestSafeClose(bool forceEvenIfPinned)
    {
        if (IsDisposed || Disposing)
            return;

        if (InvokeRequired)
        {
            try
            {
                if (IsHandleCreated)
                    BeginInvoke(() => RequestSafeClose(forceEvenIfPinned));
            }
            catch { }
            return;
        }

        if (IsDisposed || Disposing)
            return;
        if (_pinned && !forceEvenIfPinned)
            return;

        if (Volatile.Read(ref _modalChildDepth) > 0)
        {
            _closeAfterModalChild = true;
            if (forceEvenIfPinned)
                _pinned = false;
            if (Visible)
                Hide();
            return;
        }

        Close();
    }

    internal static void CloseIfUnpinned()
    {
        var inst = _instance;
        if (inst is null || inst.IsDisposed || inst.Disposing || inst._closePending || inst._pinned)
            return;
        inst.RequestSafeClose(forceEvenIfPinned: false);
    }

    internal static bool IsOpenVisible
    {
        get
        {
            var inst = _instance;
            return inst is not null && !inst.IsDisposed && !inst.Disposing && !inst._closePending && inst.Visible;
        }
    }

    internal static void NotifyPeripheralDevicesUpdated()
    {
        var inst = _instance;
        if (inst is null || inst.IsDisposed || inst.Disposing || inst._closePending || !inst.Visible)
            return;
        var refresh = inst._refreshPeripheralDevicesUi;
        if (refresh is null)
            return;
        try
        {
            if (inst.InvokeRequired)
                inst.BeginInvoke(refresh);
            else
                refresh();
        }
        catch (ObjectDisposedException) { }
        catch (InvalidOperationException) { }
    }

    internal static void RefreshThemeIfOpen()
    {
        var inst = _instance;
        if (inst is null || inst.IsDisposed || inst.Disposing || inst._closePending)
            return;
        void Apply()
        {
            if (inst.IsDisposed || inst.Disposing || inst._closePending)
                return;
            if (inst._btnTheme is { IsDisposed: false } btnTheme)
                btnTheme.Text = ThemePalette.IsDarkActive ? "☾" : "☀";
            ThemePalette.Apply(inst);
            inst.Invalidate(true);
        }
        try
        {
            if (inst.InvokeRequired) inst.BeginInvoke(Apply);
            else Apply();
        }
        catch { }
    }

    private void ExtendAutoCloseSuppression(int graceMs)
    {
        if (graceMs <= 0)
            return;
        long target = Environment.TickCount64 + graceMs;
        while (true)
        {
            long current = Volatile.Read(ref _autoClose.UntilTick);
            if (target <= current)
                return;
            if (Interlocked.CompareExchange(ref _autoClose.UntilTick, target, current) == current)
                return;
        }
    }

    private void RestoreFocusAfterSuppressedAction()
    {
        if (IsDisposed || Disposing || _closePending)
            return;

        if (InvokeRequired)
        {
            try
            {
                if (IsHandleCreated)
                    BeginInvoke(RestoreFocusAfterSuppressedAction);
            }
            catch { }
            return;
        }

        if (IsDisposed || Disposing || _closePending || !Visible || !IsHandleCreated || Volatile.Read(ref _autoClose.Depth) > 0 || !_deactivatedWhileSuppressed)
            return;

        _deactivatedWhileSuppressed = false;
        try
        {
            Activate();
            if (!IsDisposed && !Disposing && !_closePending && IsHandleCreated)
                SetForegroundWindow(Handle);
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private async Task ScheduleDelayedFocusRestoreAsync(int delayMs)
    {
        try
        {
            await Task.Delay(delayMs).ConfigureAwait(false);
            RestoreFocusAfterSuppressedAction();
        }
        catch { }
    }

    internal static IDisposable SuppressAutoCloseScope(int postGraceMs = 450, bool restoreFocusOnExit = true)
    {
        var inst = _instance;
        if (inst is null || inst.IsDisposed || inst.Disposing || inst._closePending)
            return NoOpDisposable.Instance;

        Interlocked.Increment(ref inst._autoClose.Depth);
        return new AutoCloseSuppressionToken(inst, postGraceMs, restoreFocusOnExit);
    }

    private sealed class NoOpDisposable : IDisposable
    {
        internal static readonly NoOpDisposable Instance = new();
        public void Dispose() { }
    }

    private sealed class AutoCloseSuppressionToken(TrayCommandPopup owner, int postGraceMs, bool restoreFocusOnExit) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
                return;

            owner.ExtendAutoCloseSuppression(postGraceMs);
            int remaining = Interlocked.Decrement(ref owner._autoClose.Depth);
            if (owner.IsDisposed || owner.Disposing || owner._closePending)
                return;
            if (remaining <= 0 && restoreFocusOnExit)
            {
                owner.RestoreFocusAfterSuppressedAction();
                if (postGraceMs >= 1000 && !owner.IsDisposed && !owner.Disposing && !owner._closePending)
                    _ = owner.ScheduleDelayedFocusRestoreAsync(350);
            }
        }
    }

    private void SwitchTabPosition(PopupTabPosition newPosition)
    {
        if (IsDisposed || Disposing || _closePending || newPosition == _tabPosition)
            return;

        HardwareSettings.PopupTabPosition = newPosition;
        int tab = _activeTab;
        bool pinned = _pinned;
        Interlocked.Increment(ref _autoClose.Depth);

        var next = new TrayCommandPopup(
            tab, _profiles, _smartBacklight, _schedule, _batteryProtection, _keepAwake, _clipboard, _circleSearch, _textLayout,
            _updateTrayIcon, _notify, _openDrivers, _openConstructor, _openHelp, _openHotkeys, _openAppProfiles, _openFnKeys,
            _installUpdate, initialPinned: pinned, onToggleBackgroundMode: _onToggleBackgroundMode);
        _instance = next;
        next.ExtendAutoCloseSuppression(350);
        try
        {
            next.Show();
            if (!next.IsDisposed && !next.Disposing && !next._closePending && next.IsHandleCreated)
                SetForegroundWindow(next.Handle);
        }
        catch (ObjectDisposedException)
        {
            if (ReferenceEquals(_instance, next))
                _instance = null;
        }
        CloseSafely();
    }

    internal static void CloseIfOpen()
    {
        if (_instance is { IsDisposed: false, Disposing: false, _closePending: false } existing)
            existing.RequestSafeClose(forceEvenIfPinned: true);
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WmDisplayChange)
        {
            ExtendAutoCloseSuppression(1000);
            base.WndProc(ref m);
            if (!IsDisposed && !Disposing && !_closePending && Visible && IsHandleCreated && Interlocked.Exchange(ref _displayChangePending, 1) == 0)
            {
                try
                {
                    BeginInvoke(() =>
                    {
                        Interlocked.Exchange(ref _displayChangePending, 0);
                        if (IsDisposed || Disposing || _closePending || !Visible || !IsHandleCreated)
                            return;
                        var wa = Screen.FromControl(this).WorkingArea;
                        int x = Math.Clamp(Left, wa.Left + 8, Math.Max(wa.Left + 8, wa.Right - Width - ThemePalette.Scale(this, 10)));
                        int y = Math.Clamp(Top, wa.Top + 8, Math.Max(wa.Top + 8, wa.Bottom - Height - ThemePalette.Scale(this, 10)));
                        if (x != Left || y != Top)
                            Location = new Point(x, y);
                        SyncAllRefreshUi();
                        if (_lblTelemetry is not null && !_lblTelemetry.IsDisposed) _lblTelemetry.Text = BuildCompactTelemetryText();
                        if (_deactivatedWhileSuppressed && Volatile.Read(ref _autoClose.Depth) == 0)
                            RestoreFocusAfterSuppressedAction();
                    });
                }
                catch
                {
                    Interlocked.Exchange(ref _displayChangePending, 0);
                }
            }
            return;
        }
        base.WndProc(ref m);
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        int pref = DwmwcpRound;
        _ = DwmSetWindowAttribute(Handle, DwmwaWindowCornerPreference, ref pref, sizeof(int));
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        using var pen = new Pen(ThemePalette.Current.Border, 1f);
        e.Graphics.DrawRectangle(pen, 0, 0, ClientSize.Width - 1, ClientSize.Height - 1);
    }

    private void RunModalChild(Action action, bool hideWhileOpen = false, Action? beforeShowRestore = null)
    {
        if (IsDisposed || Disposing || _closePending)
        {
            action();
            return;
        }
        using var _ = SuppressAutoCloseScope(postGraceMs: 350, restoreFocusOnExit: false);
        bool prevTopMost = TopMost;
        bool wasVisible = Visible;
        Interlocked.Increment(ref _modalChildDepth);
        if (!IsDisposed && !Disposing && !_closePending)
            TopMost = false;
        if (!IsDisposed && !Disposing && !_closePending && hideWhileOpen && wasVisible)
            Hide();
        try { action(); }
        finally
        {
            int remaining = Interlocked.Decrement(ref _modalChildDepth);
            if (!IsDisposed && !Disposing && !_closePending)
            {
                if (remaining <= 0 && _closeAfterModalChild && !_pinned)
                {
                    _closeAfterModalChild = false;
                    CloseSafely();
                }
                else
                {
                    try
                    {
                        if (!IsDisposed && !Disposing && !_closePending && hideWhileOpen && wasVisible)
                            Show();
                        if (!IsDisposed && !Disposing && !_closePending)
                            TopMost = prevTopMost;
                        if (!IsDisposed && !Disposing && !_closePending)
                            beforeShowRestore?.Invoke();
                        _deactivatedWhileSuppressed = false;
                        if (!IsDisposed && !Disposing && !_closePending && Visible)
                        {
                            PerformLayout();
                            if (IsHandleCreated)
                                RedrawWindow(Handle, IntPtr.Zero, IntPtr.Zero, RdwFullRepaint);
                            Activate();
                        }
                    }
                    catch (ObjectDisposedException)
                    {
                    }
                }
            }
        }
    }

    private void RunStandaloneModal(Action action)
    {
        if (!_pinned)
        {
            CloseAndRun(action);
            return;
        }

        RunModalChild(action, hideWhileOpen: true);
    }

    internal static bool IsCurrentlyOpen => _instance is { IsDisposed: false, Disposing: false, Visible: true };

    internal static Action<IWin32Window?>? OpenMeetingModeAction { get; set; }
    internal static Action<IWin32Window?>? OpenPrivacyHistoryAction { get; set; }
    internal static Func<IReadOnlyList<BluetoothBatteryDevice>>? GetBluetoothBatteryDevices { get; set; }
    internal static Action? ToggleMuteAllMicsAction { get; set; }
    internal static Func<bool>? IsBatterySaverActiveProvider { get; set; }
    internal static Action? ToggleBatterySaverAction { get; set; }

    private int GetCardWidth() => Math.Max(
        ThemePalette.Scale(this, 300),
        _contentAreaWidth - Padding.Horizontal - ThemePalette.Scale(this, 16));

    private int GetCardInnerWidth() => Math.Max(
        ThemePalette.Scale(this, 240),
        GetCardWidth() - ThemePalette.Scale(this, 13) - ThemePalette.Scale(this, 11) - ThemePalette.Scale(this, 4));

    private void SyncUpdateBadge()
    {
        if (_btnUpdate is null || _btnUpdate.IsDisposed)
            return;

        var upd = ApplicationUpdateWatcher.Available;
        if (upd is null)
        {
            _btnUpdate.Visible = false;
            return;
        }

        _btnUpdate.Text = $"⬆ v{upd.Version}";
        _btnUpdate.Visible = true;
        _tip?.SetToolTip(
            _btnUpdate,
            L.T(
                $"Доступна новая версия MagicTray v{upd.Version}. Нажмите, чтобы открыть окно обновления и установить.",
                $"MagicTray v{upd.Version} is available. Click to open updater and install.",
                $"MagicTray v{upd.Version} 新版本可用。点击打开更新窗口并安装。"));
        ThemePalette.Apply(_btnUpdate);
    }

    private Panel MakeCard(string title, params Control[] controls)
    {
        int cardW = GetCardWidth();
        var card = new DeckCardPanel
        {
            Tag = "deck-card",
            BorderStyle = BorderStyle.None,
            Width = cardW,
            MinimumSize = new Size(cardW, 0),
            MaximumSize = new Size(cardW, 0),
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Padding = ThemePalette.ScalePadding(this, 13, 8, 11, 8),
            Margin = ThemePalette.ScalePadding(this, 0, 0, 0, 7)
        };
        int innerW = Math.Max(ThemePalette.Scale(this, 240), cardW - card.Padding.Horizontal);
        var flow = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            MaximumSize = new Size(innerW, 0),
            Dock = DockStyle.Fill,
            Tag = "card"
        };
        card.SuspendLayout();
        flow.SuspendLayout();
        try
        {
            flow.Controls.Add(new Label
            {
                Text = title,
                Font = ThemePalette.BoldFont,
                Tag = "accent",
                UseMnemonic = false,
                AutoSize = true,
                MaximumSize = new Size(innerW, 0),
                Margin = ThemePalette.ScalePadding(this, 0, 0, 0, 3)
            });
            foreach (var c in controls)
            {
                if (c is FlowLayoutPanel flp && flp.MaximumSize.IsEmpty)
                    flp.MaximumSize = new Size(innerW, 0);
                else if (c is Label lbl && lbl.AutoSize)
                    lbl.MaximumSize = new Size(lbl.MaximumSize.Width > 0 ? Math.Min(lbl.MaximumSize.Width, innerW) : innerW, 0);
                flow.Controls.Add(c);
            }
            card.Controls.Add(flow);
        }
        finally
        {
            flow.ResumeLayout(false);
            card.ResumeLayout(false);
        }
        return card;
    }

    private static void RefreshButtonGroup(IEnumerable<Button> buttons, Button? active, string activeTag = "primary")
    {
        foreach (var b in buttons)
        {
            string? wantTag = ReferenceEquals(b, active) ? activeTag : null;
            if (!Equals(b.Tag, wantTag))
            {
                b.Tag = wantTag;
                ThemePalette.Apply(b);
            }
        }
    }

    private void Tip(Control control, string text)
    {
        if (_tip is not null && !string.IsNullOrWhiteSpace(text))
            ThemePalette.SetToolTip(_tip, control, text);
    }

    private void EnsureTabPopulated(int idx)
    {
        if (IsDisposed || Disposing || idx < 0 || idx >= TabCount || _tabPopulated[idx])
            return;

        _tabPopulated[idx] = true;
        var page = _tabPages[idx];
        var stack = _tabStacks[idx];
        var host = page as ThemedScrollHost;
        host?.BeginBatchUpdate();
        page.SuspendLayout();
        stack.SuspendLayout();
        try
        {
            PopulateTab(idx, stack, _hw);
            if (!_buildingUi)
                ThemePalette.Apply(page);
        }
        finally
        {
            stack.ResumeLayout(false);
            page.ResumeLayout(!_buildingUi && idx == _activeTab);
            host?.EndBatchUpdate(syncNow: !_buildingUi && idx == _activeTab);
        }
    }

    private void RebuildDeckTab() => RebuildTab(0);

    private void RebuildTab(int idx)
    {
        if (IsDisposed || Disposing || idx < 0 || idx >= _tabStacks.Count || !_tabPopulated[idx])
            return;

        var page = _tabPages[idx];
        var stack = _tabStacks[idx];
        var host = page as ThemedScrollHost;
        host?.BeginBatchUpdate();
        page.SuspendLayout();
        stack.SuspendLayout();
        try
        {
            for (int i = stack.Controls.Count - 1; i >= 0; i--)
            {
                var old = stack.Controls[i];
                stack.Controls.RemoveAt(i);
                old.Dispose();
            }
            _tabPopulated[idx] = false;
            if (_activeTab == idx)
                EnsureTabPopulated(idx);
        }
        finally
        {
            stack.ResumeLayout(false);
            page.ResumeLayout(true);
            host?.EndBatchUpdate(syncNow: true);
        }
    }

    private bool IsInsideInactiveTabPage(Control? control)
    {
        for (var cur = control; cur is not null; cur = cur.Parent)
        {
            for (int i = 0; i < _tabPages.Count; i++)
            {
                if (ReferenceEquals(cur, _tabPages[i]))
                    return i != _activeTab;
            }
        }
        return false;
    }

    protected override bool ProcessTabKey(bool forward)
    {
        Control? start = ActiveControl;
        Control? current = start;
        for (int guard = 0; guard < 256; guard++)
        {
            Control? next = GetNextControl(current, forward);
            if (next is null)
                next = GetNextControl(null, forward);
            if (next is null || ReferenceEquals(next, start))
                break;
            current = next;
            if (!next.CanSelect || !next.TabStop || IsInsideInactiveTabPage(next))
                continue;
            next.Focus();
            return true;
        }
        return base.ProcessTabKey(forward);
    }

    private void SelectTab(int idx)
    {
        if (IsDisposed || Disposing || _closePending || _tabPages.Count == 0)
            return;
        _activeTab = Math.Clamp(idx, 0, _tabPages.Count - 1);
        bool freezeBody = !_buildingUi && _bodyHost is { IsDisposed: false, IsHandleCreated: true };
        if (freezeBody)
            _ = SendMessage(_bodyHost!.Handle, WmSetRedraw, IntPtr.Zero, IntPtr.Zero);
        try
        {
            EnsureTabPopulated(_activeTab);
            var activePage = _tabPages[_activeTab];
            // Keep already-shown tab pages visible and switch by Z-order (BringToFront):
            // avoids costly recursive Win32 ShowWindow / UIA / ToolTip churn (~120 ms per switch).
            if (!activePage.Visible)
                activePage.Visible = true;
            if (_bodyHost is { IsDisposed: false } && _bodyHost.Controls.GetChildIndex(activePage) != 0)
                activePage.BringToFront();

            for (int i = 0; i < _tabButtons.Count; i++)
            {
                bool active = i == _activeTab;
                string? wantTag = active ? "primary" : null;
                if (!Equals(_tabButtons[i].Tag, wantTag))
                {
                    _tabButtons[i].Tag = wantTag;
                    if (!_buildingUi)
                        ThemePalette.Apply(_tabButtons[i]);
                }
            }
            if (_activeTab == 0 && !_buildingUi)
            {
                _syncDeckTabUi?.Invoke();
                _syncDeckBatteryUi?.Invoke();
            }
            if (_activeTab == 1 && !_buildingUi)
                _syncGraphicsTabUi?.Invoke();
            if (_activeTab == 2 && !_buildingUi)
                _syncPowerBatteryUi?.Invoke();
            if (_activeTab == HotkeysTabIndex)
                _syncHotkeysTabUi?.Invoke();
            if (activePage is ThemedScrollHost activeHost)
                activeHost.SyncScrollMetrics();
        }
        finally
        {
            if (freezeBody && _bodyHost is { IsDisposed: false, IsHandleCreated: true })
            {
                _ = SendMessage(_bodyHost.Handle, WmSetRedraw, new IntPtr(1), IntPtr.Zero);
                if (_activeTab >= 0 && _activeTab < _tabPages.Count && !_tabPages[_activeTab].IsDisposed)
                    _tabPages[_activeTab].Invalidate(true);
                else
                    _bodyHost.Invalidate(true);
            }
        }
    }

    private void BuildUi()
    {
        _ = ProcessEfficiency.OptCurrentThreadOutOfEfficiencyMode();
        DoubleBuffered = true;
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint, true);
        _buildingUi = true;
        SuspendLayout();
        try
        {
        _tip = new ThemePalette.WrappedToolTip { AutoPopDelay = 16000, InitialDelay = 650, ReshowDelay = 250, ShowAlways = true };
        var hw = HardwareCapabilities.Current;
        _hw = hw;

        var root = new TableLayoutPanel
        {
            ColumnCount = 1,
            RowCount = 4,
            Dock = DockStyle.Fill
        };
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize)); // Header
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize)); // Tabs
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100f)); // Content
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize)); // Footer

        // --- 1. Шапка: бренд + живая телеметрия без пробуждения dGPU + кнопка обновления + закрепить/тема/закрыть ---
        var header = new TableLayoutPanel
        {
            ColumnCount = 2,
            Dock = DockStyle.Fill,
            AutoSize = true,
            Margin = ThemePalette.ScalePadding(this, 0, 0, 0, 6)
        };
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

        var leftHdr = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false, Anchor = AnchorStyles.Left, Margin = new Padding(0) };
        var lblAppTitle = new Label
        {
            Text = "MagicTray",
            Font = ThemePalette.TitleFont,
            Tag = "accent",
            AutoSize = true,
            Margin = new Padding(0)
        };
        _tip.SetToolTip(lblAppTitle, EasterEggForm.GetScatteredClue(0));
        leftHdr.Controls.Add(lblAppTitle);
        _lblTelemetry = new Label
        {
            Text = BuildCompactTelemetryText(),
            Font = ThemePalette.SmallFont,
            Tag = "muted",
            AutoSize = true,
            AutoEllipsis = true,
            Margin = ThemePalette.ScalePadding(this, 0, 1, 0, 0)
        };
        leftHdr.Controls.Add(_lblTelemetry);

        var rightHdr = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, AutoSize = true, WrapContents = false, Anchor = AnchorStyles.Right, Margin = new Padding(0) };

        _btnUpdate = new Button
        {
            Text = "⬆",
            Tag = "update",
            Font = ThemePalette.SmallFont,
            AutoSize = true,
            Visible = false,
            Padding = ThemePalette.ScalePadding(this, 7, 2, 7, 2),
            Margin = ThemePalette.ScalePadding(this, 0, 0, 4, 0)
        };
        _btnUpdate.Click += (_, _) =>
        {
            if (ApplicationUpdateWatcher.Available is { } upd)
                CloseAndRun(() => _installUpdate(upd), onlyIfUnpinned: true);
        };
        SyncUpdateBadge();

        var btnClip = new Button
        {
            Text = "📋",
            Font = ThemePalette.SmallFont,
            AutoSize = true,
            Padding = ThemePalette.ScalePadding(this, 6, 2, 6, 2),
            Margin = ThemePalette.ScalePadding(this, 0, 0, 4, 0)
        };
        _tip.SetToolTip(
            btnClip,
            L.T("Открыть историю буфера обмена", "Open Clipboard History", "打开剪贴板历史"));
        btnClip.Click += (_, _) => CloseAndRun(() => _clipboard.ToggleFlyout(nearCursor: false, _notify));

        bool isAdmin = ExtendedTools.IsAdmin();
        var btnAdmin = new HeaderStatusButton
        {
            Text = "🛡",
            StatusActive = isAdmin,
            Font = ThemePalette.SmallFont,
            AutoSize = true,
            Padding = ThemePalette.ScalePadding(this, 6, 2, 7, 2),
            Margin = ThemePalette.ScalePadding(this, 0, 0, 4, 0)
        };
        _tip.SetToolTip(
            btnAdmin,
            isAdmin
                ? L.T(
                    "MagicTray запущен от администратора. Нажмите, чтобы создать ярлык (Админ) на Рабочем столе / в меню «Пуск».",
                    "MagicTray is running as Administrator. Click to create an Administrator shortcut on Desktop / Start Menu.",
                    "MagicTray 已以管理员权限运行。点击可在桌面或开始菜单创建管理员快捷方式。")
                : L.T(
                    "Права администратора (UAC): перезапустить сейчас или создать ярлык запуска от администратора на Рабочий стол.",
                    "Administrator actions (UAC): restart elevated now or create a Desktop shortcut that launches as Administrator.",
                    "管理员权限 (UAC)：立即提权重启或创建桌面管理员快捷方式。"));
        btnAdmin.Click += (_, _) =>
        {
            using var menu = new NativePopupMenu();
            if (ExtendedTools.IsAdmin())
            {
                menu.AddItem(
                    L.T("✓ Уже запущен от имени администратора", "✓ Already running as Administrator", "✓ 当前已以管理员权限运行"),
                    onClick: null,
                    enabled: false);
            }
            else
            {
                menu.AddItem(
                    L.T("🛡 Перезапустить с правами администратора (UAC)", "🛡 Restart as Administrator (UAC)", "🛡 以管理员身份重启 (UAC)"),
                    () =>
                    {
                        try
                        {
                            using (SuppressAutoCloseScope(postGraceMs: 400, restoreFocusOnExit: true))
                            {
                                string exePath = Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "MagicTray.exe");
                                Process.Start(new ProcessStartInfo(exePath, BuildRestartElevatedArgs(Environment.ProcessId))
                                {
                                    UseShellExecute = true,
                                    Verb = "runas"
                                });
                            }
                            CloseSafely();
                            Application.Exit();
                        }
                        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
                        {
                            _notify(L.T("Повышение прав отменено.", "Elevation cancelled.", "已取消管理员授权。"));
                        }
                        catch (Exception ex)
                        {
                            AppLog.Error("TrayCommandPopup elevate restart failed", ex);
                            _notify(ex.Message);
                        }
                    });
            }
            menu.AddSeparator();
            menu.AddItem(
                L.T("🔗 Создать ярлык (Админ) на Рабочий стол / в «Пуск»…", "🔗 Create Admin shortcut (Desktop / Start Menu)...", "🔗 创建管理员快捷方式（桌面 / 开始菜单）..."),
                () => RunModalChild(() => AdminShortcutService.ShowCreateShortcutDialog(SafeModalOwner), hideWhileOpen: false));

            if (IsDisposed || Disposing || !IsHandleCreated)
                return;
            int cmdId;
            using (SuppressAutoCloseScope(postGraceMs: 350, restoreFocusOnExit: true))
                cmdId = menu.Show(Handle);
            menu.GetCallback(cmdId)?.Invoke();
        };

        var btnPin = new HeaderStatusButton
        {
            Text = "📌",
            StatusActive = _pinned,
            Font = ThemePalette.SmallFont,
            AutoSize = true,
            Padding = ThemePalette.ScalePadding(this, 6, 2, 7, 2),
            Margin = ThemePalette.ScalePadding(this, 0, 0, 4, 0)
        };
        _tip.SetToolTip(btnPin, L.T("Закрепить панель (не закрывать при клике мимо)", "Pin panel (keep open when clicking outside)", "固定面板"));
        btnPin.Click += (_, _) =>
        {
            _pinned = !_pinned;
            btnPin.StatusActive = _pinned;
        };

        var btnTheme = new Button
        {
            Text = ThemePalette.IsDarkActive ? "☾" : "☀",
            Font = ThemePalette.SmallFont,
            AutoSize = true,
            Padding = ThemePalette.ScalePadding(this, 6, 2, 6, 2),
            Margin = ThemePalette.ScalePadding(this, 0, 0, 4, 0)
        };
        _btnTheme = btnTheme;
        _tip.SetToolTip(btnTheme, L.T("Переключить светлую / тёмную тему", "Toggle Light / Dark theme", "切换浅色/深色主题"));
        btnTheme.Click += (_, _) =>
        {
            if (IsDisposed || Disposing)
                return;
            ThemePalette.Mode = ThemePalette.IsDarkActive ? AppThemeMode.Light : AppThemeMode.Dark;
            btnTheme.Text = ThemePalette.IsDarkActive ? "☾" : "☀";
            ThemePalette.Apply(this);
            Invalidate(true);
        };

        bool startupOn = StartupManager.IsEnabledCached;
        var clipPref = btnClip.GetPreferredSize(Size.Empty);
        int hdrBtnH = Math.Max(clipPref.Height, ThemePalette.Scale(this, 24));
        int hdrBtnW = Math.Max(clipPref.Width, hdrBtnH);
        var btnAutostart = new HeaderStatusButton
        {
            Text = string.Empty,
            VectorGlyphId = "autostart",
            StatusActive = startupOn,
            AccessibleName = L.T("Автозапуск с Windows", "Windows autostart", "Windows 开机自启"),
            Font = ThemePalette.SmallFont,
            AutoSize = false,
            Size = new Size(hdrBtnW, hdrBtnH),
            Margin = ThemePalette.ScalePadding(this, 0, 0, 4, 0)
        };
        void SyncAutostartBtn(bool enabled)
        {
            if (IsDisposed || Disposing || btnAutostart.IsDisposed)
                return;
            btnAutostart.Text = string.Empty;
            btnAutostart.Tag = null;
            if (AppPaths.IsPortable)
            {
                btnAutostart.StatusActive = false;
                _tip?.SetToolTip(btnAutostart, StartupManager.PortableStartupBlockedMessage);
                return;
            }
            btnAutostart.StatusActive = enabled;
            _tip?.SetToolTip(btnAutostart, L.T(
                enabled
                    ? "Автозапуск с Windows: ВКЛЮЧЁН (нажмите, чтобы отключить)"
                    : "Автозапуск с Windows: ВЫКЛЮЧЕН (нажмите, чтобы включить)",
                enabled
                    ? "Windows autostart: ENABLED (click to disable)"
                    : "Windows autostart: DISABLED (click to enable)",
                enabled
                    ? "Windows 开机自启：已开启（点击关闭）"
                    : "Windows 开机自启：已关闭（点击开启）"));
        }
        SyncAutostartBtn(startupOn);
        btnAutostart.Click += (_, _) =>
        {
            if (IsDisposed || Disposing || btnAutostart.IsDisposed)
                return;
            if (AppPaths.IsPortable)
            {
                _notify(StartupManager.PortableStartupBlockedMessage);
                return;
            }
            bool wasEnabled = StartupManager.IsEnabled;
            bool next = !wasEnabled;
            StartupManager.SetEnabled(next);
            bool actual = StartupManager.IsEnabled;
            SyncAutostartBtn(actual);
            if (!next && actual)
            {
                _notify(L.T(
                    "Не удалось отключить повышенную задачу автозапуска без прав администратора.",
                    "Administrator rights are required to disable the elevated startup task.",
                    "关闭高权限开机自启任务需要管理员权限。"));
            }
            else
            {
                _notify(actual
                    ? L.T("Автозапуск MagicTray включён.", "MagicTray autostart enabled.", "MagicTray 开机自启已开启。")
                    : L.T("Автозапуск MagicTray отключён.", "MagicTray autostart disabled.", "MagicTray 开机自启已关闭。"));
            }
        };

        var btnClose = new Button
        {
            Text = "✕",
            Font = ThemePalette.SmallFont,
            AutoSize = true,
            Padding = ThemePalette.ScalePadding(this, 6, 2, 6, 2),
            Margin = new Padding(0)
        };
        btnClose.Click += (_, _) => RequestSafeClose(forceEvenIfPinned: true);
        rightHdr.Controls.AddRange([_btnUpdate, btnClip, btnAutostart, btnAdmin, btnPin, btnTheme, btnClose]);

        header.Controls.Add(leftHdr, 0, 0);
        header.Controls.Add(rightHdr, 1, 0);
        root.Controls.Add(header, 0, 0);

        // --- 2. Навигация по вкладкам (Слева / Снизу / Сверху) ---
        Control tabNavControl = BuildTabNavigation(_tabPosition);

        // --- 3. Контейнер вкладок ---
        var bodyHost = new SmoothPanel { Dock = DockStyle.Fill, BorderStyle = BorderStyle.None };
        _bodyHost = bodyHost;
        for (int i = 0; i < TabCount; i++)
        {
            var stack = new SmoothFlowLayoutPanel
            {
                FlowDirection = FlowDirection.TopDown,
                WrapContents = false,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Location = new Point(0, 0),
                Margin = new Padding(0)
            };
            var page = new ThemedScrollHost(stack)
            {
                Dock = DockStyle.Fill,
                BorderStyle = BorderStyle.None,
                Visible = i == _activeTab
            };
            _tabStacks.Add(stack);
            _tabPages.Add(page);
            bodyHost.Controls.Add(page);
        }

        root.RowStyles.Clear();
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        if (_tabPosition == PopupTabPosition.Top)
        {
            root.RowCount = 3;
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
            root.Controls.Add(tabNavControl, 0, 1);
            root.Controls.Add(bodyHost, 0, 2);
        }
        else if (_tabPosition == PopupTabPosition.Bottom)
        {
            root.RowCount = 3;
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.Controls.Add(bodyHost, 0, 1);
            root.Controls.Add(tabNavControl, 0, 2);
        }
        else
        {
            // Боковая левая панель навигации.
            root.RowCount = 2;
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));

            var middleSplit = new TableLayoutPanel
            {
                ColumnCount = 2,
                RowCount = 1,
                Dock = DockStyle.Fill,
                Margin = new Padding(0)
            };
            middleSplit.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, ThemePalette.Scale(this, 124)));
            middleSplit.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            middleSplit.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
            middleSplit.Controls.Add(tabNavControl, 0, 0);
            middleSplit.Controls.Add(bodyHost, 1, 0);

            root.Controls.Add(middleSplit, 0, 1);
        }

        Controls.Add(root);
        SelectTab(_activeTab);
        ThemePalette.Apply(this);
        }
        finally
        {
            _buildingUi = false;
            ResumeLayout(false);
        }
    }

    internal static int ComputeHorizontalTabBarHeight(int scaledMinimumHeight, int maxButtonPreferredHeight)
        => Math.Max(scaledMinimumHeight, maxButtonPreferredHeight);

    internal static bool ShouldShowPcManagerCompatCard(
        bool competingDetected,
        bool officialManagerInstalled,
        PcManagerCompatMode mode)
        => competingDetected || officialManagerInstalled || mode != PcManagerCompatMode.Auto;

    private Control BuildTabNavigation(PopupTabPosition position)
    {
        (string Icon, string Label)[] tabSpecs =
        [
            ("⚡", L.T("Пульт", "Deck", "面板")),
            ("📈", L.T("Мощность", "Boost", "性能")),
            ("🔋", L.T("Питание", "Power", "电源")),
            ("🖥", L.T("Экран", "Display", "屏幕")),
            ("⌨", L.T("Хоткеи", "Hotkeys", "快捷键")),
            ("⚙", L.T("Сервис", "Tools", "工具"))
        ];

        if (position == PopupTabPosition.Left)
        {
            var rail = new TableLayoutPanel
            {
                ColumnCount = 1,
                RowCount = tabSpecs.Length + 2,
                Dock = DockStyle.Fill,
                Margin = ThemePalette.ScalePadding(this, 0, 0, 8, 0)
            };
            rail.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));

            for (int i = 0; i < tabSpecs.Length; i++)
            {
                int idx = i;
                rail.RowStyles.Add(new RowStyle(SizeType.Absolute, ThemePalette.Scale(this, 40)));
                var btn = new Button
                {
                    Text = $"{tabSpecs[i].Icon}  {tabSpecs[i].Label}",
                    Font = ThemePalette.SmallFont,
                    Dock = DockStyle.Fill,
                    TextAlign = ContentAlignment.MiddleLeft,
                    Padding = ThemePalette.ScalePadding(this, 8, 0, 6, 0),
                    Margin = ThemePalette.ScalePadding(this, 0, 0, 0, 6)
                };
                btn.Click += (_, _) => SelectTab(idx);
                _tabButtons.Add(btn);
                rail.Controls.Add(btn, 0, i);
            }
            rail.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
            rail.RowStyles.Add(new RowStyle(SizeType.Absolute, ThemePalette.Scale(this, 42)));

            var btnHelpRail = new Button
            {
                Text = L.T("ℹ Справка\nи контакты", "ℹ Help &\nContacts", "ℹ 帮助与联系"),
                Tag = "info",
                Font = ThemePalette.SmallFont,
                Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleLeft,
                Padding = ThemePalette.ScalePadding(this, 8, 2, 6, 2),
                Margin = new Padding(0)
            };
            Tip(btnHelpRail, L.T("Справка и контакты: батарея, тема, язык, диагностика и поддержка", "Help & Contacts: battery summary, theme, language, diagnostics, and support", "帮助与联系：电池摘要、主题、语言、诊断与支持"));
            btnHelpRail.Click += (_, _) => CloseAndRun(_openHelp, onlyIfUnpinned: true);
            rail.Controls.Add(btnHelpRail, 0, tabSpecs.Length + 1);
            return rail;
        }

        var bar = new TableLayoutPanel
        {
            ColumnCount = tabSpecs.Length,
            RowCount = 1,
            AutoSize = true,
            Dock = DockStyle.Fill,
            Margin = position == PopupTabPosition.Bottom
                ? ThemePalette.ScalePadding(this, 0, 6, 0, 0)
                : ThemePalette.ScalePadding(this, 0, 0, 0, 6)
        };

        var horizontalButtons = new List<Button>(tabSpecs.Length);
        int maxPreferredHeight = 0;
        for (int i = 0; i < tabSpecs.Length; i++)
        {
            int idx = i;
            bar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f / tabSpecs.Length));
            var btn = new Button
            {
                FlatStyle = FlatStyle.Flat,
                Text = $"{tabSpecs[i].Icon}\n{tabSpecs[i].Label}",
                Font = ThemePalette.SmallFont,
                Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleCenter,
                Padding = ThemePalette.ScalePadding(this, 2, 2, 2, 2),
                Margin = ThemePalette.ScalePadding(this, i == 0 ? 0 : 2, 0, i == tabSpecs.Length - 1 ? 0 : 2, 0)
            };
            maxPreferredHeight = Math.Max(maxPreferredHeight, btn.GetPreferredSize(Size.Empty).Height);
            btn.Click += (_, _) => SelectTab(idx);
            _tabButtons.Add(btn);
            horizontalButtons.Add(btn);
        }

        int rowHeight = ComputeHorizontalTabBarHeight(ThemePalette.Scale(this, 48), maxPreferredHeight);
        bar.RowStyles.Add(new RowStyle(SizeType.Absolute, rowHeight));
        bar.MinimumSize = new Size(0, rowHeight);
        for (int i = 0; i < horizontalButtons.Count; i++)
            bar.Controls.Add(horizontalButtons[i], i, 0);

        return bar;
    }

    private void PopulateTab(int tabIndex, FlowLayoutPanel stack, HardwareProfile hw)
    {
        switch (tabIndex)
        {
            case 0: PopulateDeckTab(stack, hw); break;
            case 1: PopulateGraphicsTab(stack, hw); break;
            case 2: PopulatePowerTab(stack, hw); break;
            case 3: PopulateDisplayTab(stack, hw); break;
            case 4: PopulateHotkeysTab(stack, hw); break;
            case 5: PopulateToolsTab(stack, hw); break;
        }
    }

    // =========================================================================
    // Вкладка 1: «Пульт» (всё самое нужное за 1 клик)
    // =========================================================================
    private void PopulateDeckTab(FlowLayoutPanel stack, HardwareProfile hw)
    {
        Action? syncBiosFromDeck = null;

        if (DeckLayoutSettings.IsVisible("deck_profiles"))
        {
            // Карточка профилей (видно активный профиль + выбор в 1 клик)
            var lblActiveProfile = new Label
            {
                AutoSize = true,
                Margin = ThemePalette.ScalePadding(this, 0, 0, 0, 5)
            };
            var profFlow = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, WrapContents = true, AutoSize = true };
            Button? btnStdCached = null;
            var profBtns = new List<(int Slot, Button Btn)>();
            string lastProfileSig = "";

            void UpdateActiveProfileHeader(int act, IReadOnlyList<SystemProfileService.SystemProfile> latestSnap)
            {
                lblActiveProfile.Text = FormatActiveProfileStatus(act, latestSnap);
                string wantTag = act >= 0 ? "accent" : "muted";
                var wantFont = act >= 0 ? ThemePalette.BoldFont : ThemePalette.SmallFont;
                if (!ReferenceEquals(lblActiveProfile.Font, wantFont))
                    lblActiveProfile.Font = wantFont;
                if (!Equals(lblActiveProfile.Tag, wantTag))
                {
                    lblActiveProfile.Tag = wantTag;
                    ThemePalette.Apply(lblActiveProfile);
                }
            }

            void SyncProfileButtonsState()
            {
                if (IsDisposed || Disposing || profFlow.IsDisposed)
                    return;
                var latestSnap = _profiles.GetProfilesSnapshot();
                int act = _profiles.ActiveSlot;
                string sig = string.Join("|", latestSnap
                    .Where(p => p.Enabled || p.SlotIndex == act)
                    .Select(p => $"{p.SlotIndex}:{p.Name}"));
                if (sig != lastProfileSig || btnStdCached is null)
                {
                    RebuildProfileButtons();
                    return;
                }

                UpdateActiveProfileHeader(act, latestSnap);
                string? stdTag = act < 0 ? "primary" : null;
                if (!Equals(btnStdCached.Tag, stdTag))
                {
                    btnStdCached.Tag = stdTag;
                    ThemePalette.Apply(btnStdCached);
                }
                foreach (var (slot, btn) in profBtns)
                {
                    string? wantTag = slot == act ? "primary" : null;
                    if (!Equals(btn.Tag, wantTag))
                    {
                        btn.Tag = wantTag;
                        ThemePalette.Apply(btn);
                    }
                }
            }

            void RebuildProfileButtons()
            {
                if (IsDisposed || Disposing || _closePending || profFlow.IsDisposed)
                    return;
                bool freezeHost = !_buildingUi && _bodyHost is { IsDisposed: false, IsHandleCreated: true };
                if (freezeHost)
                    _ = SendMessage(_bodyHost!.Handle, WmSetRedraw, IntPtr.Zero, IntPtr.Zero);
                profFlow.SuspendLayout();
                try
                {
                    var latestSnap = _profiles.GetProfilesSnapshot();
                    int act = _profiles.ActiveSlot;
                    lastProfileSig = string.Join("|", latestSnap
                        .Where(p => p.Enabled || p.SlotIndex == act)
                        .Select(p => $"{p.SlotIndex}:{p.Name}"));
                    UpdateActiveProfileHeader(act, latestSnap);

                    var oldControls = profFlow.Controls.Cast<Control>().ToArray();
                    profFlow.Controls.Clear();
                    foreach (var c in oldControls)
                        c.Dispose();
                    profBtns.Clear();

                    var btnStd = new Button
                    {
                        Text = L.T("Стандартный", "Standard", "标准"),
                        Tag = act < 0 ? "primary" : null,
                        Font = ThemePalette.SmallFont,
                        AutoSize = true,
                        Padding = ThemePalette.ScalePadding(this, 8, 3, 8, 3),
                        Margin = ThemePalette.ScalePadding(this, 0, 0, 4, 3)
                    };
                    btnStdCached = btnStd;
                    _tip?.SetToolTip(btnStd, L.T("Сбросить активный временный профиль к базовым настройкам", "Reset active session profile to baseline settings", "重置当前临时配置为默认状态"));
                    btnStd.Click += (_, _) =>
                    {
                        using (SuppressAutoCloseScope(postGraceMs: 1200, restoreFocusOnExit: true))
                            _profiles.ResetActiveProfile();
                        if (IsDisposed || Disposing || _closePending) return;
                        SyncProfileButtonsState();
                        syncBiosFromDeck?.Invoke();
                        SyncAllRefreshUi();
                    };
                    profFlow.Controls.Add(btnStd);

                    foreach (var profile in latestSnap)
                    {
                        if (!profile.Enabled && profile.SlotIndex != act)
                            continue;
                        int slot = profile.SlotIndex;
                        bool isActive = slot == act;
                        var b = new Button
                        {
                            Text = profile.Name,
                            Tag = isActive ? "primary" : null,
                            Font = ThemePalette.SmallFont,
                            AutoSize = true,
                            Padding = ThemePalette.ScalePadding(this, 8, 3, 8, 3),
                            Margin = ThemePalette.ScalePadding(this, 0, 0, 4, 3)
                        };
                        string? intentHint = SystemProfileService.GetBuiltInProfileIntentHint(profile, hw);
                        string profTip = intentHint is not null
                            ? $"{slot + 1}. {profile.Name}:\n{SystemProfileService.DescribeProfileShort(profile, hw)}\n\n{intentHint}"
                            : $"{slot + 1}. {profile.Name}:\n{SystemProfileService.DescribeProfileShort(profile, hw)}";
                        _tip?.SetToolTip(b, profTip);
                        b.Click += (_, _) =>
                        {
                            using (SuppressAutoCloseScope(postGraceMs: 1200, restoreFocusOnExit: true))
                                _profiles.ApplyProfileSlot(slot);
                            if (IsDisposed || Disposing || _closePending) return;
                            SyncProfileButtonsState();
                            syncBiosFromDeck?.Invoke();
                            SyncAllRefreshUi();
                        };
                        profBtns.Add((slot, b));
                        profFlow.Controls.Add(b);
                    }

                    var btnGear = new Button
                    {
                        Text = "⚙",
                        Font = ThemePalette.SmallFont,
                        AutoSize = true,
                        Padding = ThemePalette.ScalePadding(this, 7, 3, 7, 3),
                        Margin = ThemePalette.ScalePadding(this, 0, 0, 0, 3)
                    };
                    _tip?.SetToolTip(btnGear, L.T("Настроить 5 профилей и сценарии...", "Configure 5 profiles & scenarios...", "编辑 5 组配置与场景..."));
                    btnGear.Click += (_, _) =>
                    {
                        RunModalChild(
                            _profiles.ShowManagerDialog,
                            hideWhileOpen: true,
                            beforeShowRestore: () =>
                            {
                                if (IsDisposed || Disposing || _closePending || !IsHandleCreated) return;
                                // Defer rebuilding profile buttons until after btnGear.Click unwinds so btnGear is not disposed mid-event.
                                try
                                {
                                    BeginInvoke(() =>
                                    {
                                        if (IsDisposed || Disposing || _closePending) return;
                                        SyncProfileButtonsState();
                                        syncBiosFromDeck?.Invoke();
                                    });
                                }
                                catch { }
                            });
                    };
                    profFlow.Controls.Add(btnGear);
                    if (!_buildingUi)
                        ThemePalette.Apply(profFlow);
                }
                finally
                {
                    profFlow.ResumeLayout(true);
                    if (freezeHost && _bodyHost is { IsDisposed: false, IsHandleCreated: true })
                    {
                        _ = SendMessage(_bodyHost.Handle, WmSetRedraw, new IntPtr(1), IntPtr.Zero);
                        _bodyHost.Invalidate(true);
                        if (Visible && IsHandleCreated)
                            _ = RedrawWindow(Handle, IntPtr.Zero, IntPtr.Zero, RdwFullRepaint);
                    }
                }
            }

            RebuildProfileButtons();
            _syncDeckTabUi = () =>
            {
                if (IsDisposed) return;
                SyncProfileButtonsState();
                syncBiosFromDeck?.Invoke();
            };
            stack.Controls.Add(MakeCard(L.T("Профили настроек (до перезагрузки)", "Session Profiles (until reboot)", "会话配置（重启恢复）"), lblActiveProfile, profFlow));
        }
        else
        {
            _syncDeckTabUi = () =>
            {
                if (IsDisposed) return;
                syncBiosFromDeck?.Invoke();
            };
        }

        // Карточка: BIOS режим + dGPU + Герцовка
        var perfControls = new List<Control>();
        if (hw.HasHonorWmi && DeckLayoutSettings.IsVisible("deck_bios_power"))
        {
            var biosFlow = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, WrapContents = true, AutoSize = true, Margin = ThemePalette.ScalePadding(this, 0, 0, 0, 6) };
            if (hw.SupportsHonorWinModes)
            {
                var winBtns = new List<(HonorBiosPowerMode Mode, Button Btn)>();
                void SyncWinBios()
                {
                    var cur = BiosPowerModeController.GetCurrentMode(true);
                    foreach (var (m, b) in winBtns)
                    {
                        string? wantTag = cur == m
                            ? (BiosPowerModeController.IsHighPowerMode(m) ? "danger" : "primary")
                            : null;
                        if (!Equals(b.Tag, wantTag))
                        {
                            b.Tag = wantTag;
                            ThemePalette.Apply(b);
                        }
                    }
                }
                syncBiosFromDeck = SyncWinBios;
                _syncBiosModeUi = SyncWinBios;
                foreach (var mode in BiosPowerModeController.FiveModeOrder)
                {
                    var captured = mode;
                    var btn = new Button
                    {
                        Text = BiosPowerModeController.GetShortLabel(captured),
                        AutoSize = true,
                        Padding = ThemePalette.ScalePadding(this, 8, 3, 8, 3),
                        Margin = ThemePalette.ScalePadding(this, 0, 0, 5, 2)
                    };
                    Tip(btn, BiosPowerModeController.GetDisplayName(captured));
                    btn.Click += async (_, _) =>
                    {
                        byte raw = BiosPowerModeController.ToRawCode(captured, true);
                        if (raw != 0 && !PerformanceModePolicy.CanEnable(out var reason))
                        {
                            RunModalChild(() => ShowOwnedMessageBox(reason, "MagicTray", MessageBoxButtons.OK, MessageBoxIcon.Information));
                            return;
                        }
                        if (_lblBiosWarning is not null)
                            _lblBiosWarning.Visible = false;
                        await HardwareCommand.ApplyAsync(
                            () => PrivilegedHardware.TryRunBiosPowerModeTaskAsync(raw),
                            "--set-bios-power-mode",
                            raw.ToString(),
                            L.T("Не удалось переключить режим BIOS.", "Failed to toggle BIOS mode.", "无法切换 BIOS 模式。"),
                            () =>
                            {
                                BiosPowerModeController.SyncStateFromRawCode(raw, true);
                                _updateTrayIcon();
                                _notify(L.T(
                                    $"Режим BIOS: {BiosPowerModeController.GetDisplayName(captured)}.",
                                    $"BIOS mode: {BiosPowerModeController.GetDisplayName(captured)}.",
                                    $"BIOS 模式：{BiosPowerModeController.GetDisplayName(captured)}。"));
                            });
                        if (IsDisposed || Disposing || _closePending) return;
                        SyncWinBios();
                    };
                    winBtns.Add((captured, btn));
                    biosFlow.Controls.Add(btn);
                }
                SyncWinBios();
            }
            else
            {
                var biosBtns = new List<Button>();
                Button? btnHunter = null;
                void SyncBios()
                {
                    bool h = HardwareSettings.HunterModeActive;
                    bool p = HardwareSettings.PerformanceModeActive && !h;
                    string? tag0 = !h && !p ? "primary" : null;
                    string? tag1 = p ? "primary" : null;
                    if (!Equals(biosBtns[0].Tag, tag0)) { biosBtns[0].Tag = tag0; ThemePalette.Apply(biosBtns[0]); }
                    if (!Equals(biosBtns[1].Tag, tag1)) { biosBtns[1].Tag = tag1; ThemePalette.Apply(biosBtns[1]); }
                    if (btnHunter is not null)
                    {
                        string? tagH = h ? "danger" : null;
                        if (!Equals(btnHunter.Tag, tagH)) { btnHunter.Tag = tagH; ThemePalette.Apply(btnHunter); }
                    }
                }
                syncBiosFromDeck = SyncBios;
                _syncBiosModeUi = SyncBios;
                var btnSmart = new Button { Text = BiosPowerModeController.GetShortLabel(HonorBiosPowerMode.Smart, hw.IsHuaweiDevice), Tag = !HardwareSettings.PerformanceModeActive && !HardwareSettings.HunterModeActive ? "primary" : null, AutoSize = true, Padding = ThemePalette.ScalePadding(this, 9, 3, 9, 3), Margin = ThemePalette.ScalePadding(this, 0, 0, 5, 2) };
                AdminBadgePainter.AttachCornerShield(btnSmart);
                Tip(btnSmart, L.T("Баланс тишины и скорости: BIOS автоматически подбирает лимит мощности и обороты вентиляторов.", "Balanced BIOS mode: firmware adjusts power limits and fan curve automatically.", "智能模式：BIOS 自动平衡功耗与风扇转速。"));
                btnSmart.Click += async (_, _) =>
                {
                    if (_lblBiosWarning is not null)
                        _lblBiosWarning.Visible = false;
                    bool changed = false;
                    if (HardwareSettings.HunterModeActive)
                    {
                        await HardwareCommand.ApplyAsync(() => PrivilegedHardware.TryRunHunterTaskAsync(false), "--set-hunter", "False", L.T("Не удалось выключить HUNTER.", "Failed to disable HUNTER.", "无法关闭 HUNTER。"), () =>
                        {
                            BiosPowerModeController.SyncStateFromRawCode(0, false);
                            changed = true;
                        });
                    }
                    if (HardwareSettings.PerformanceModeActive)
                    {
                        await PowerUnlockMenu.ApplyModeAsync(() =>
                        {
                            _updateTrayIcon();
                            changed = true;
                        });
                    }
                    _updateTrayIcon();
                    if (changed)
                        _notify(L.T(
                            $"Режим BIOS: {BiosPowerModeController.GetDisplayName(HonorBiosPowerMode.Smart, hw.IsHuaweiDevice)}.",
                            $"BIOS mode: {BiosPowerModeController.GetDisplayName(HonorBiosPowerMode.Smart, hw.IsHuaweiDevice)}.",
                            $"BIOS 模式：{BiosPowerModeController.GetDisplayName(HonorBiosPowerMode.Smart, hw.IsHuaweiDevice)}。"));
                    if (IsDisposed || Disposing || _closePending) return;
                    SyncBios();
                };
                var btnPerf = new Button { Text = L.T("Произв. (Fn+P)", "Perf (Fn+P)", "高性能"), Tag = HardwareSettings.PerformanceModeActive && !HardwareSettings.HunterModeActive ? "primary" : null, AutoSize = true, Padding = ThemePalette.ScalePadding(this, 9, 3, 9, 3), Margin = ThemePalette.ScalePadding(this, 0, 0, 5, 2) };
                AdminBadgePainter.AttachCornerShield(btnPerf);
                Tip(btnPerf, L.T("Повышенный теплопакет CPU/GPU от сети для игр и тяжёлых задач (аналог Fn+P).", "Higher CPU/GPU power limit on AC for gaming and heavy workloads (same as Fn+P).", "高性能模式：插电时提高 CPU/GPU 功耗上限（等效 Fn+P）。"));
                btnPerf.Click += async (_, _) =>
                {
                    if (_lblBiosWarning is not null)
                        _lblBiosWarning.Visible = false;
                    bool changed = false;
                    if (HardwareSettings.HunterModeActive)
                    {
                        await HardwareCommand.ApplyAsync(() => PrivilegedHardware.TryRunHunterTaskAsync(false), "--set-hunter", "False", L.T("Не удалось выключить HUNTER.", "Failed to disable HUNTER.", "无法关闭 HUNTER。"), () =>
                        {
                            BiosPowerModeController.SyncStateFromRawCode(0, false);
                            changed = true;
                        });
                    }
                    if (!HardwareSettings.PerformanceModeActive)
                    {
                        await PowerUnlockMenu.ApplyModeAsync(() =>
                        {
                            _updateTrayIcon();
                            changed = true;
                        });
                    }
                    _updateTrayIcon();
                    if (changed && HardwareSettings.PerformanceModeActive)
                        _notify(L.T("Режим BIOS: Производительный.", "BIOS mode: Performance.", "BIOS 模式：高性能模式。"));
                    if (IsDisposed || Disposing || _closePending) return;
                    SyncBios();
                };
                biosBtns.AddRange([btnSmart, btnPerf]);
                biosFlow.Controls.AddRange([btnSmart, btnPerf]);

                if (hw.SupportsHunterMode)
                {
                    btnHunter = new Button { Text = "HUNTER", Tag = HardwareSettings.HunterModeActive ? "danger" : null, AutoSize = true, Padding = ThemePalette.ScalePadding(this, 9, 3, 9, 3), Margin = new Padding(0) };
                    AdminBadgePainter.AttachCornerShield(btnHunter);
                    Tip(btnHunter, L.T("Максимальная мощность и обороты вентиляторов для пикового FPS (только от штатного БП).", "Maximum wattage and fan speed for peak FPS (requires original AC charger).", "狂暴模式：最高功耗与风扇转速，适合极限游戏性能（需原装电源）。"));
                    btnHunter.Click += async (_, _) =>
                    {
                        bool target = !HardwareSettings.HunterModeActive;
                        if (target && !PerformanceModePolicy.CanEnable(out var reason))
                        {
                            RunModalChild(() => ShowOwnedMessageBox(reason, "MagicTray", MessageBoxButtons.OK, MessageBoxIcon.Information));
                            return;
                        }
                        if (_lblBiosWarning is not null)
                            _lblBiosWarning.Visible = false;
                        await HardwareCommand.ApplyAsync(() => PrivilegedHardware.TryRunHunterTaskAsync(target), "--set-hunter", target.ToString(), L.T("Не удалось переключить HUNTER.", "Failed to toggle HUNTER.", "无法切换 HUNTER。"), () =>
                        {
                            BiosPowerModeController.SyncStateFromRawCode(target ? 3 : 0, false);
                            _updateTrayIcon();
                            _notify(target
                                ? L.T("Режим BIOS: HUNTER.", "BIOS mode: HUNTER.", "BIOS 模式：HUNTER。")
                                : L.T("Режим BIOS: Умный (Smart).", "BIOS mode: Smart.", "BIOS 模式：智能模式。"));
                        });
                        if (IsDisposed || Disposing || _closePending) return;
                        SyncBios();
                    };
                    biosFlow.Controls.Add(btnHunter);
                }
            }
            perfControls.Add(biosFlow);
            _lblBiosWarning = new Label
            {
                Font = ThemePalette.SmallFont,
                Tag = "warning",
                AutoSize = true,
                MaximumSize = new Size(GetCardInnerWidth(), 0),
                Margin = ThemePalette.ScalePadding(this, 0, 0, 0, 5),
                Visible = false
            };
            perfControls.Add(_lblBiosWarning);
        }

        if (hw.HasDiscreteNvidiaGpu && DeckLayoutSettings.IsVisible("deck_dgpu"))
        {
            bool dgpuInitial = GpuController.IsDgpuEnabled();
            var dgpuRow = new FlowLayoutPanel
            {
                FlowDirection = FlowDirection.LeftToRight,
                WrapContents = true,
                AutoSize = true,
                Margin = ThemePalette.ScalePadding(this, 0, 2, 0, 6)
            };
            var tglDgpu = new AnalogToggleButton
            {
                Checked = dgpuInitial,
                OnText = "ON",
                OffText = "OFF",
                AccessibleName = L.T("Дискретная видеокарта NVIDIA (dGPU)", "NVIDIA discrete GPU (dGPU)", "NVIDIA 独立显卡 (dGPU)"),
                Margin = ThemePalette.ScalePadding(this, 0, 0, 8, 0)
            };
            var lblDgpuCaption = new Label
            {
                AutoSize = true,
                Font = ThemePalette.BoldFont,
                Margin = ThemePalette.ScalePadding(this, 0, 5, 0, 0)
            };
            void SyncDgpuLabel(bool enabled)
            {
                lblDgpuCaption.Text = enabled
                    ? L.T("Дискретная видеокарта NVIDIA (dGPU) — ВКЛ", "NVIDIA discrete GPU (dGPU) — ON", "NVIDIA 独立显卡 (dGPU) — 开启")
                    : L.T("Дискретная видеокарта NVIDIA (dGPU) — ВЫКЛ", "NVIDIA discrete GPU (dGPU) — OFF", "NVIDIA 独立显卡 (dGPU) — 关闭");
            }
            SyncDgpuLabel(dgpuInitial);
            _syncDeckDgpuUi = () =>
            {
                if (tglDgpu.IsDisposed || lblDgpuCaption.IsDisposed || !tglDgpu.Enabled)
                    return;
                bool liveEnabled = GpuController.IsDgpuEnabled(bypassCache: true);
                tglDgpu.Checked = liveEnabled;
                SyncDgpuLabel(liveEnabled);
            };

            string dgpuTip = L.T(
                "Зачем: аналоговый аппаратный тумблер RTX через BIOS.\nЧто делает: выключение (красный OFF) убирает ~10–15 Вт паразитного нагрева в простое и продлевает автономность.",
                "Why: hardware toggle for NVIDIA RTX via BIOS.\nWhat it does: turning it OFF (red) cuts ~10–15 W of idle heat/noise and extends battery runtime.",
                "用途：通过 BIOS 硬开关独立显卡。\n作用：关闭（红色 OFF）后可减少约 10–15 W 空闲发热与噪音，并延长续航。");
            Tip(tglDgpu, dgpuTip);
            Tip(lblDgpuCaption, dgpuTip);

            tglDgpu.Click += async (_, _) =>
            {
                bool target = !tglDgpu.Checked;
                tglDgpu.Enabled = false;
                lblDgpuCaption.Text = target
                    ? L.T("Включение dGPU NVIDIA...", "Enabling NVIDIA dGPU...", "正在开启 NVIDIA 独显...")
                    : L.T("Отключение dGPU NVIDIA...", "Disabling NVIDIA dGPU...", "正在关闭 NVIDIA 独显...");

                if (!target && !await Task.Run(GpuController.HasActiveIntegratedGpu))
                {
                    if (IsDisposed || Disposing || _closePending || tglDgpu.IsDisposed) return;
                    tglDgpu.Checked = true;
                    SyncDgpuLabel(true);
                    tglDgpu.Enabled = true;
                    RunModalChild(() => ShowOwnedMessageBox(GpuController.GetNoActiveIntegratedGpuReason(), "MagicTray", MessageBoxButtons.OK, MessageBoxIcon.Warning));
                    return;
                }
                if (!target && await Task.Run(GpuController.HasMonitorOnNvidia))
                {
                    if (IsDisposed || Disposing || _closePending || tglDgpu.IsDisposed) return;
                    tglDgpu.Checked = true;
                    SyncDgpuLabel(true);
                    tglDgpu.Enabled = true;
                    RunModalChild(() => ShowOwnedMessageBox(L.T("Нельзя отключить NVIDIA: к видеокарте подключён активный монитор.", "Cannot disable NVIDIA: active monitor connected.", "无法关闭 NVIDIA：有外接显示器正连接。"), "MagicTray", MessageBoxButtons.OK, MessageBoxIcon.Warning));
                    return;
                }
                if (!target)
                {
                    var activeApps = await Task.Run(GpuController.GetActiveGpuProcessInfos);
                    if (IsDisposed || Disposing || _closePending || tglDgpu.IsDisposed) return;
                    if (activeApps.Count > 0)
                    {
                        bool proceed = false;
                        RunModalChild(() => proceed = GpuController.ConfirmAndTerminateActive3DApps(activeApps));
                        if (IsDisposed || Disposing || _closePending || tglDgpu.IsDisposed) return;
                        if (!proceed)
                        {
                            tglDgpu.Checked = true;
                            SyncDgpuLabel(true);
                            tglDgpu.Enabled = true;
                            return;
                        }
                    }
                }
                if (IsDisposed || Disposing || _closePending) return;

                bool ok = false;
                using (SuppressAutoCloseScope(postGraceMs: 3000, restoreFocusOnExit: true))
                {
                    await HardwareCommand.ApplyAsync(() => PrivilegedHardware.TryRunDgpuTaskAsync(target), "--set-dgpu", target.ToString(), L.T("Не удалось переключить dGPU.", "Failed to switch dGPU.", "无法切换独立显卡。"), () =>
                    {
                        ok = true;
                        HardwareSettings.ManualDgpuDisabled = !target;
                        if (!target)
                        {
                            GpuOverclockController.ClearCachedOffsets();
                            if (HardwareSettings.HunterModeActive)
                            {
                                bool isFiveMode = BiosPowerModeController.IsHonorWinFiveModeMask(HardwareSettings.PowerModeMask);
                                BiosPowerModeController.SyncStateFromRawCode(
                                    isFiveMode ? (byte)0 : (byte)(PerformanceModePolicy.CanEnable(out _) ? 1 : 0),
                                    isFiveMode);
                            }
                        }
                        _onDgpuManualToggled?.Invoke(target);
                        GpuController.PrimeDgpuStateCache(target);
                        _notify(target ? L.T("dGPU включена", "dGPU enabled", "独立显卡已开启") : L.T("dGPU отключена", "dGPU disabled", "独立显卡已关闭"));
                    });
                }
                if (ok)
                {
                    _updateTrayIcon();
                    _ = Task.Run(() => GpuController.GetDgpuPowerState(bypassCache: true));
                }
                if (IsDisposed || Disposing || _closePending || tglDgpu.IsDisposed) return;
                if (ok)
                {
                    tglDgpu.Checked = target;
                    SyncDgpuLabel(target);
                    _syncBiosModeUi?.Invoke();
                    _syncGraphicsTabUi?.Invoke();
                }
                else
                {
                    SyncDgpuLabel(tglDgpu.Checked);
                }
                tglDgpu.Enabled = true;
            };

            dgpuRow.Controls.AddRange([tglDgpu, lblDgpuCaption]);
            perfControls.Add(dgpuRow);

            var cbReapplyDgpuReboot = new CheckBox
            {
                Text = L.T("Сохранять отключение dGPU после перезагрузки", "Keep dGPU disabled after reboot", "重启后保持独显关闭"),
                Checked = HardwareSettings.ReapplyDgpuDisableOnReboot,
                Font = ThemePalette.SmallFont,
                AutoSize = true,
                Margin = ThemePalette.ScalePadding(this, 2, 0, 0, 6)
            };
            Tip(cbReapplyDgpuReboot, L.T(
                "Если вы вручную отключили видеокарту тумблером выше, при следующем входе в Windows MagicTray автоматически повторит отключение dGPU в фоне.",
                "When checked, manually disabling the dGPU above is automatically re-applied after reboot.",
                "勾选后，手动关闭独显的状态将在下次重启进入 Windows 时自动重新应用。"));
            cbReapplyDgpuReboot.CheckedChanged += (_, _) =>
            {
                HardwareSettings.ReapplyDgpuDisableOnReboot = cbReapplyDgpuReboot.Checked;
            };
            perfControls.Add(cbReapplyDgpuReboot);
        }

        var rates = GpuController.GetSupportedRefreshRates();
        if (rates.Count > 1 && DeckLayoutSettings.IsVisible("deck_refresh_rate"))
        {
            int curHz = GpuController.GetCurrentRefreshRate();
            var hzFlow = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, WrapContents = true, AutoSize = true };
            hzFlow.Controls.Add(new Label { Text = L.T("Экран:", "Display:", "刷新率："), AutoSize = true, Margin = ThemePalette.ScalePadding(this, 0, 5, 6, 0) });
            var deckHzBtns = new List<(int Hz, Button Btn)>();
            void SyncDeckHz()
            {
                int nowHz = GpuController.GetCurrentRefreshRate();
                foreach (var (h, btn) in deckHzBtns)
                {
                    string? wantTag = h == nowHz ? "primary" : null;
                    if (!Equals(btn.Tag, wantTag))
                    {
                        btn.Tag = wantTag;
                        ThemePalette.Apply(btn);
                    }
                }
            }
            _syncDeckRefreshUi = SyncDeckHz;
            foreach (int hz in rates)
            {
                int target = hz;
                var b = new Button { Text = $"{hz} " + L.T("Гц", "Hz", "Hz"), Tag = hz == curHz ? "primary" : null, AutoSize = true, Padding = ThemePalette.ScalePadding(this, 9, 2, 9, 2), Margin = ThemePalette.ScalePadding(this, 0, 0, 5, 2) };
                Tip(b, L.T("60 Гц экономит батарею; 120–165 Гц делают прокрутку и игры максимально плавными.", "60 Hz saves battery; 120–165 Hz gives smooth scrolling and gaming.", "60 Hz 更省电；120–165 Hz 画面更流畅。"));
                b.Click += (_, _) =>
                {
                    using (SuppressAutoCloseScope(postGraceMs: 1500, restoreFocusOnExit: true))
                    {
                        int applied = GpuController.SetDisplayRefreshRateExact(target);
                        if (applied > 0)
                            AppProfileService.NotifyManualRefreshRateSelected(applied);
                        SyncAllRefreshUi();
                        if (_lblTelemetry is not null) _lblTelemetry.Text = BuildCompactTelemetryText();
                        _notify(L.T($"Частота экрана: {applied} Гц.", $"Refresh rate: {applied} Hz.", $"刷新率：{applied} Hz。"));
                    }
                };
                deckHzBtns.Add((target, b));
                hzFlow.Controls.Add(b);
            }
            perfControls.Add(hzFlow);
        }

        if (perfControls.Count > 0)
            stack.Controls.Add(MakeCard(L.T("Мощность, графика и частота", "Power, Graphics & Refresh Rate", "性能、显卡与刷新率"), [.. perfControls]));

        // Карточка: Быстрые тумблеры заряда и подсветки
        var quickControls = new List<Control>();
        if (hw.HasHonorWmi && DeckLayoutSettings.IsVisible("deck_battery"))
        {
            var (batFlow, syncDeckBat) = CreateBatteryChargeFlow(
                this,
                _tip,
                _notify,
                SyncAllBatteryUi,
                compact: true,
                includePrefixLabel: true);
            _syncDeckBatteryUi = syncDeckBat;
            var btnDeckSaver = new Button
            {
                Text = L.T("🍃 Экономия", "🍃 Saver", "🍃 省电"),
                Font = ThemePalette.SmallFont,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Padding = ThemePalette.ScalePadding(this, 6, 2, 6, 2),
                Margin = ThemePalette.ScalePadding(this, 4, 1, 0, 2),
                Tag = IsBatterySaverActiveProvider?.Invoke() == true ? "primary" : null
            };
            Tip(btnDeckSaver, L.T("Вручную включить или выключить экономию батареи прямо сейчас.", "Manually toggle battery saver right now.", "立即手动开启或关闭省电模式。"));
            btnDeckSaver.Click += (_, _) =>
            {
                using (SuppressAutoCloseScope(postGraceMs: 400, restoreFocusOnExit: true))
                {
                    ToggleBatterySaverAction?.Invoke();
                    bool active = IsBatterySaverActiveProvider?.Invoke() == true;
                    if (!btnDeckSaver.IsDisposed)
                    {
                        btnDeckSaver.Tag = active ? "primary" : null;
                        ThemePalette.Apply(btnDeckSaver);
                    }
                    _syncPowerAutoSaverUi?.Invoke();
                }
            };
            batFlow.Controls.Add(btnDeckSaver);
            quickControls.Add(batFlow);
        }

        if (hw.HasHonorWmi && DeckLayoutSettings.IsVisible("deck_keyboard"))
        {
            var kbFlow = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, WrapContents = true, AutoSize = true };
            kbFlow.Controls.Add(new Label { Text = L.T("Клавиатура:", "Keyboard:", "键盘："), AutoSize = true, Margin = ThemePalette.ScalePadding(this, 0, 4, 6, 0) });
            var curKb = HardwareSettings.KeyboardBacklight;
            var kbBtns = new List<(KeyboardBacklightLevel Level, Button Btn)>();
            CheckBox? cbQuickAls = null;
            bool syncingQuickAls = false;
            void SyncQuickKbUi()
            {
                if (IsDisposed)
                    return;
                var activeLvl = HardwareSettings.KeyboardBacklight;
                Button? activeBtn = null;
                foreach (var (lvl, btn) in kbBtns)
                {
                    if (lvl == activeLvl)
                    {
                        activeBtn = btn;
                        break;
                    }
                }
                RefreshButtonGroup(kbBtns.Select(x => x.Btn), activeBtn);
                if (cbQuickAls is not null)
                {
                    syncingQuickAls = true;
                    cbQuickAls.Checked = HardwareSettings.SmartBacklightAlsEnabled;
                    syncingQuickAls = false;
                }
            }
            void AddKb(string text, KeyboardBacklightLevel lvl, string tip)
            {
                var b = new Button { Text = text, Tag = curKb == lvl ? "primary" : null, Font = ThemePalette.SmallFont, AutoSize = true, Padding = ThemePalette.ScalePadding(this, 7, 2, 7, 2), Margin = ThemePalette.ScalePadding(this, 0, 0, 4, 2) };
                AdminBadgePainter.AttachCornerShield(b);
                Tip(b, tip);
                b.Click += async (_, _) =>
                {
                    await KeyboardBacklightMenu.ApplyLevelAsync(lvl, _schedule, _smartBacklight);
                    if (!IsDisposed && !Disposing && !_closePending)
                        SyncQuickKbUi();
                };
                kbBtns.Add((lvl, b));
                kbFlow.Controls.Add(b);
            }
            AddKb(L.T("Выкл", "Off", "关"), KeyboardBacklightLevel.Off, L.T("Выключить подсветку клавиш и сразу отключить Авто ALS.", "Turn keyboard backlight off and uncheck Auto ALS.", "关闭键盘背光并取消勾选自动 ALS。"));
            AddKb(L.T("Слаб.", "Weak", "弱"), KeyboardBacklightLevel.Low, L.T("Мягкая подсветка клавиш (также задаёт яркость для Авто ALS).", "Weak keyboard backlight (also sets Auto ALS level).", "弱键盘背光（同时作为自动 ALS 亮度）。"));
            AddKb(L.T("Сильн.", "Strong", "强"), KeyboardBacklightLevel.High, L.T("Максимальная яркость подсветки (также задаёт яркость для Авто ALS).", "Strong keyboard backlight (also sets Auto ALS level).", "强键盘背光（同时作为自动 ALS 亮度）。"));

            if (AmbientLightSensor.IsSensorAvailable())
            {
                cbQuickAls = new CheckBox
                {
                    Text = L.T("Авто ALS", "Auto ALS", "光感"),
                    Checked = HardwareSettings.SmartBacklightAlsEnabled,
                    Font = ThemePalette.SmallFont,
                    AutoSize = true,
                    Margin = ThemePalette.ScalePadding(this, 6, 4, 0, 0)
                };
                Tip(cbQuickAls, L.T(
                    "Автоматически включает выбранный уровень («Слаб.» или «Сильн.») в темноте по датчику света (ALS) и гасит на свету. Нажатие «Выкл» сразу снимает эту галочку.",
                    "Automatically turns on your chosen level (Weak or Strong) in the dark via the ALS sensor and off in bright light. Clicking Off immediately unchecks Auto ALS.",
                    "根据环境光传感器 (ALS) 在暗处自动开启所选亮度（弱/强），在亮处自动关闭；点击“关”会立即取消此勾选。"));
                cbQuickAls.CheckedChanged += (_, _) =>
                {
                    if (syncingQuickAls)
                        return;
                    HardwareSettings.SmartBacklightAlsEnabled = cbQuickAls.Checked;
                    _smartBacklight.NotifyAlsSettingsChanged();
                    KeyboardBacklightMenu.NotifyBacklightStateChanged();
                };
                kbFlow.Controls.Add(cbQuickAls);
            }
            else if (HardwareSettings.SmartBacklightAlsEnabled)
            {
                HardwareSettings.SmartBacklightAlsEnabled = false;
                _smartBacklight.SyncTimerState();
            }
            void OnBacklightChangedFromElsewhere()
            {
                if (IsDisposed)
                    return;
                try
                {
                    if (InvokeRequired)
                        BeginInvoke(SyncQuickKbUi);
                    else
                        SyncQuickKbUi();
                }
                catch { }
            }
            KeyboardBacklightMenu.BacklightStateChanged += OnBacklightChangedFromElsewhere;
            kbFlow.Disposed += (_, _) => KeyboardBacklightMenu.BacklightStateChanged -= OnBacklightChangedFromElsewhere;

            var btnKbHub = new Button
            {
                Text = "⚙",
                Font = ThemePalette.SmallFont,
                AutoSize = true,
                Padding = ThemePalette.ScalePadding(this, 6, 2, 6, 2),
                Margin = ThemePalette.ScalePadding(this, 4, 0, 0, 0)
            };
            _tip?.SetToolTip(btnKbHub, L.T(
                "Умная подсветка, таймер простоя и ночное расписание...",
                "Smart backlight, idle timer & schedule...",
                "智能背光、无操作关闭与定时计划..."));
            btnKbHub.Click += (_, _) => RunModalChild(() => HubDialogs.ShowKeyboardHub(_smartBacklight, _schedule, _notify), hideWhileOpen: true);
            kbFlow.Controls.Add(btnKbHub);

            quickControls.Add(kbFlow);
        }

        if (quickControls.Count > 0)
            stack.Controls.Add(MakeCard(L.T("Батарея и подсветка", "Battery & Backlight", "电池与背光"), [.. quickControls]));

        var pinnedActions = DeckLayoutSettings.GetPinnedActions();
        if (pinnedActions.Count > 0)
        {
            var pinnedFlow = new FlowLayoutPanel
            {
                FlowDirection = FlowDirection.TopDown,
                WrapContents = false,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                MaximumSize = new Size(GetCardInnerWidth(), 0),
                Margin = new Padding(0)
            };
            foreach (var grp in pinnedActions.GroupBy(a => DeckLayoutSettings.GetActionGroupLabel(a.Id)))
            {
                var grpTitle = new Label
                {
                    Text = grp.Key,
                    Font = ThemePalette.SmallFont,
                    Tag = "muted",
                    AutoSize = true,
                    Margin = ThemePalette.ScalePadding(this, 0, pinnedFlow.Controls.Count == 0 ? 0 : 4, 0, 2)
                };
                var row = new FlowLayoutPanel
                {
                    FlowDirection = FlowDirection.LeftToRight,
                    WrapContents = true,
                    AutoSize = true,
                    MaximumSize = new Size(GetCardInnerWidth(), 0),
                    Margin = new Padding(0)
                };
                foreach (var act in grp)
                {
                    string capturedId = act.Id;
                    bool isExp = DeckLayoutSettings.IsExperimentalAction(act.Id);
                    var btn = new Button
                    {
                        Text = act.Label,
                        Tag = isExp ? "warning" : null,
                        Font = ThemePalette.SmallFont,
                        AutoSize = true,
                        Padding = ThemePalette.ScalePadding(this, 8, 3, 8, 3),
                        Margin = ThemePalette.ScalePadding(this, 0, 0, 5, 4)
                    };
                    Tip(btn, isExp
                        ? act.Label + "\n" + L.T("⚠ Экспериментальная функция — используйте с осторожностью.", "⚠ Experimental feature — use with caution.", "⚠ 实验性功能 — 请谨慎使用。")
                        : act.Label);
                    btn.Click += (_, _) => ExecutePinnedDeckAction(capturedId);
                    row.Controls.Add(btn);
                }
                pinnedFlow.Controls.AddRange([grpTitle, row]);
            }
            stack.Controls.Add(MakeCard(L.T("Быстрые функции", "Pinned Actions", "快捷功能"), pinnedFlow));
        }

        if (stack.Controls.Count == 0)
        {
            var btnOpenDeckCfg = new Button
            {
                Text = L.T("🎛 Открыть «Конструктор пульта»...", "🎛 Open Control Deck constructor...", "🎛 打开控制台布局设置..."),
                Tag = "primary",
                AutoSize = true,
                Padding = ThemePalette.ScalePadding(this, 10, 4, 10, 4)
            };
            btnOpenDeckCfg.Click += (_, _) => RunModalChild(() => DeckLayoutSettings.ShowConstructorDialog(SafeModalOwner, () => { if (!IsDisposed && !Disposing) RebuildDeckTab(); }), hideWhileOpen: false);
            stack.Controls.Add(MakeCard(
                L.T("Пульт настроен как пустой", "Deck sections are hidden", "面板板块已全部隐藏"),
                new Label
                {
                    Text = L.T(
                        "Все блоки первой вкладки «Пульт» скрыты в Конструкторе пульта.",
                        "All cards on the first Deck tab are hidden in the Control Deck constructor.",
                        "首页控制台的所有卡片均已在布局设置中隐藏。"),
                    Font = ThemePalette.SmallFont,
                    Tag = "muted",
                    AutoSize = true,
                    MaximumSize = new Size(GetCardInnerWidth(), 0),
                    Margin = ThemePalette.ScalePadding(this, 0, 0, 0, 6)
                },
                btnOpenDeckCfg));
        }
    }

    private void ExecutePinnedDeckAction(string actionId)
    {
        bool opensModalOrWindow = actionId.EndsWith("_dialog", StringComparison.Ordinal)
            || actionId is "reboot_bios" or "clipboard_history" or "circle_search"
                or "win_snip" or "win_screenshot_clip" or "screen_off"
                or "win_apps_features" or "win_appwiz" or "win_devmgmt" or "live_mini_monitor"
                or "create_color_profiles" or "driver_backup" or "office_license_fix"
                or "open_nvidia_panel" or "fan_noise_tester"
                or "laptop_checkup" or "open_benchmark" or "open_leaderboard";

        if (opensModalOrWindow)
        {
            RunStandaloneModal(() => CustomHotkeyManager.ExecuteAction(actionId));
            return;
        }

        using (SuppressAutoCloseScope(postGraceMs: 900, restoreFocusOnExit: false))
        {
            CustomHotkeyManager.ExecuteAction(actionId);
            if (!IsDisposed && !Disposing && IsHandleCreated)
                BeginInvoke(() =>
                {
                    if (IsDisposed || Disposing) return;
                    _syncBiosModeUi?.Invoke();
                    _syncDeckBatteryUi?.Invoke();
                    _syncDeckRefreshUi?.Invoke();
                    if (actionId.StartsWith("profile_", StringComparison.Ordinal))
                        RebuildDeckTab();
                });
        }
    }

    // =========================================================================
    // Вкладка 2: «Графика и CPU»
    // =========================================================================
    private void PopulateGraphicsTab(FlowLayoutPanel stack, HardwareProfile hw)
    {
        bool syncingGraphics = false;
        int gfxInnerW = GetCardInnerWidth();

        var lblProfileOverrideNote = new Label
        {
            Name = "lblProfileOverrideNote",
            AutoSize = true,
            UseMnemonic = false,
            Font = ThemePalette.SmallFont,
            Tag = "accent",
            MaximumSize = new Size(gfxInnerW, 0),
            Margin = ThemePalette.ScalePadding(this, 0, 0, 0, 6),
            Visible = false
        };

        var cpuRow = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, WrapContents = true, AutoSize = true, MaximumSize = new Size(gfxInnerW, 0), Margin = ThemePalette.ScalePadding(this, 0, 0, 0, 5) };
        cpuRow.Controls.Add(new Label { Text = "CPU Turbo Boost:", AutoSize = true, Margin = ThemePalette.ScalePadding(this, 0, 5, 8, 0) });
        var cmbTurbo = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
        cmbTurbo.Items.AddRange([
            L.T("Включён (стандартный)", "Enabled (standard)", "开启（标准）"),
            L.T($"Игровой (до {GpuController.CurrentGamingCapGhzLabel} ГГц — отдаёт TDP графике)", $"Gaming cap (≤{GpuController.CurrentGamingCapGhzLabel} GHz — frees TDP for GPU)", $"游戏限频（≤{GpuController.CurrentGamingCapGhzLabel} GHz）"),
            L.T("Мягкий (Efficient Enabled)", "Efficient Enabled", "高效节能"),
            L.T("Отключён (тишина / батарея)", "Disabled (quiet / battery)", "完全关闭")
        ]);
        cmbTurbo.Width = Math.Min(ThemePalette.MeasureComboWidth(cmbTurbo, this, 240), gfxInnerW);
        cmbTurbo.SelectedIndex = (int)GpuController.CurrentEffectiveTurboBoostMode;
        cmbTurbo.SelectedIndexChanged += (_, _) =>
        {
            if (syncingGraphics) return;
            if (cmbTurbo.SelectedIndex is >= 0 and <= 3)
            {
                using (SuppressAutoCloseScope(postGraceMs: 400, restoreFocusOnExit: true))
                {
                    var mode = (GpuController.CpuTurboMode)cmbTurbo.SelectedIndex;
                    GpuController.TurboBoostMode = mode;
                    GpuController.ApplyTurboBoostPolicy();
                    _notify(GpuController.GetTurboBoostModeToast(mode, GpuController.AutoPowerModeEnabled));
                    _syncGraphicsTabUi?.Invoke();
                }
            }
        };
        Tip(cmbTurbo, L.T(
            $"Зачем: снизить шум вентиляторов и нагрев процессора.\n• «Игровой (≤{GpuController.CurrentGamingCapGhzLabel} ГГц)» убирает пики CPU и отдаёт теплопакет видеокарте.\n• «Отключён» — минимум шума в офисе и максимум автономности.",
            $"Why: reduce fan noise and CPU heat.\n• Gaming cap (≤{GpuController.CurrentGamingCapGhzLabel} GHz) avoids heat spikes and frees TDP for GPU.\n• Disabled gives quietest operation and longest battery life.",
            "用途：降低风扇噪音与 CPU 发热。游戏限频可避免升温过快并将功耗让给显卡；关闭可获得最静音与最长续航。"));
        cpuRow.Controls.Add(cmbTurbo);

        var igpuRow = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, WrapContents = true, AutoSize = true, MaximumSize = new Size(gfxInnerW, 0) };
        igpuRow.Controls.Add(new Label
        {
            Text = hw.IgpuVendor == IntegratedGpuVendor.Amd ? L.T("AMD Radeon:", "AMD Radeon:", "AMD 核显：") : L.T("Встроенная iGPU:", "Integrated iGPU:", "核显模式："),
            AutoSize = true,
            Margin = ThemePalette.ScalePadding(this, 0, 5, 8, 0)
        });
        var cmbIgpu = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
        cmbIgpu.Items.AddRange([
            L.T("Макс. производительность", "Max performance", "最高性能"),
            L.T("Сбалансированный", "Balanced", "平衡"),
            L.T("Экономия батареи", "Max battery", "最长续航")
        ]);
        cmbIgpu.Width = Math.Min(ThemePalette.MeasureComboWidth(cmbIgpu, this, 195), gfxInnerW);
        cmbIgpu.SelectedIndex = (int)GpuController.CurrentEffectiveIgpuPowerMode;
        cmbIgpu.SelectedIndexChanged += (_, _) =>
        {
            if (syncingGraphics) return;
            if (cmbIgpu.SelectedIndex is >= 0 and <= 2)
            {
                using (SuppressAutoCloseScope(postGraceMs: 400, restoreFocusOnExit: true))
                {
                    var mode = (GpuController.IntegratedGpuPowerMode)cmbIgpu.SelectedIndex;
                    GpuController.ApplyIntegratedGpuPowerMode(mode, persist: true);
                    _notify(L.T($"Встроенная графика: {GpuController.GetIgpuModeLabel(mode)}.", $"iGPU: {GpuController.GetIgpuModeLabel(mode)}.", $"核显：{GpuController.GetIgpuModeLabel(mode)}。"));
                    _syncGraphicsTabUi?.Invoke();
                }
            }
        };
        Tip(cmbIgpu, L.T(
            "План энергопотребления встроенной графики Windows (без dGPU): экономит заряд или ускоряет интерфейс и лёгкие игры.",
            "Windows integrated graphics power policy: saves battery or boosts UI and light iGPU gaming.",
            "调节核显的 Windows 电源策略：延长续航或提升核显性能。"));
        igpuRow.Controls.Add(cmbIgpu);

        Panel? cpuIgpuCard = null;
        Action? syncNvidiaOcSection = null;
        _syncGraphicsTabUi = () =>
        {
            if (IsDisposed) return;
            syncingGraphics = true;
            try
            {
                int turboIdx = (int)GpuController.CurrentEffectiveTurboBoostMode;
                if (cmbTurbo.SelectedIndex != turboIdx)
                    cmbTurbo.SelectedIndex = turboIdx;

                int igpuIdx = (int)GpuController.CurrentEffectiveIgpuPowerMode;
                if (cmbIgpu.SelectedIndex != igpuIdx)
                    cmbIgpu.SelectedIndex = igpuIdx;

                int slot = _profiles.ActiveSlot;
                bool noteLayoutChanged = false;
                if (slot >= 0)
                {
                    var snap = _profiles.GetProfilesSnapshot();
                    string profName = slot < snap.Count ? snap[slot].Name : $"#{slot + 1}";
                    string nextNote = FormatActiveProfileOverrideNote(profName, GpuController.CurrentEffectiveCpuMaxFreqMhz);
                    if (lblProfileOverrideNote.Text != nextNote || !lblProfileOverrideNote.Visible)
                    {
                        lblProfileOverrideNote.Text = nextNote;
                        lblProfileOverrideNote.Visible = true;
                        ApplyWrappedNoteLayout(lblProfileOverrideNote, gfxInnerW, ThemePalette.Scale(this, 2));
                        noteLayoutChanged = true;
                    }
                }
                else if (lblProfileOverrideNote.Visible)
                {
                    lblProfileOverrideNote.Visible = false;
                    ApplyWrappedNoteLayout(lblProfileOverrideNote, gfxInnerW, 0);
                    noteLayoutChanged = true;
                }

                if (noteLayoutChanged && !_buildingUi && cpuIgpuCard is { IsDisposed: false, Parent: not null })
                {
                    lblProfileOverrideNote.Parent?.PerformLayout();
                    cpuIgpuCard.PerformLayout();
                    stack.PerformLayout();
                    if (_tabPages.Count > 1 && _tabPages[1] is ThemedScrollHost gfxHost)
                        gfxHost.SyncScrollMetrics();
                }

                syncNvidiaOcSection?.Invoke();
            }
            finally
            {
                syncingGraphics = false;
            }
        };

        var igpuInfoWrap = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Margin = ThemePalette.ScalePadding(this, 0, 4, 0, 0)
        };
        var igpuMemInfo = GpuController.GetIntegratedGpuMemoryInfo();
        string igpuMemText = GpuController.FormatIntegratedGpuMemorySummary(igpuMemInfo);
        if (!string.IsNullOrEmpty(igpuMemText))
        {
            var lblIgpuMem = new Label
            {
                Text = igpuMemText,
                Font = ThemePalette.SmallFont,
                Tag = "muted",
                AutoSize = true,
                MaximumSize = new Size(GetCardInnerWidth(), 0),
                Margin = ThemePalette.ScalePadding(this, 0, 0, 0, 4)
            };
            Tip(lblIgpuMem, L.T(
                "Windows (WDDM) автоматически выделяет встроенной графике общую память из ОЗУ по мере надобности — фиксированный объём (например 128 МБ) является лишь стартовым резервом, а не ограничением.\nНа поддерживаемых Intel Core Ultra и AMD Ryzen порог памяти можно менять в фирменной панели драйвера.",
                "Windows (WDDM) dynamically allocates shared system RAM to integrated graphics as needed — the fixed size (e.g. 128 MB) is only an initial reservation, not a hard limit.\nOn supported Intel Core Ultra and AMD Ryzen laptops, the memory cap can be adjusted in the vendor graphics app.",
                "Windows (WDDM) 会按需将系统内存动态分配给核显，固定显存（如 128 MB）只是初始保留而非上限。\n支持该功能的 Intel Core Ultra 与 AMD Ryzen 机型可在官方显卡软件中调整共享上限。"));
            igpuInfoWrap.Controls.Add(lblIgpuMem);
        }

        if (GpuController.DetectIntegratedGpuControlApp(hw.IgpuVendor) is { } igpuApp)
        {
            var btnIgpuApp = new Button
            {
                Text = L.T($"Открыть {igpuApp.DisplayName}", $"Open {igpuApp.DisplayName}", $"打开 {igpuApp.DisplayName}"),
                Font = ThemePalette.SmallFont,
                AutoSize = true,
                Padding = ThemePalette.ScalePadding(this, 8, 2, 8, 2),
                Margin = new Padding(0)
            };
            Tip(btnIgpuApp, L.T(
                $"Открыть установленную панель {igpuApp.DisplayName}: там находятся официальные настройки памяти iGPU (на поддерживаемых моделях), апскейлинг XeSS/FSR и игровые профили.",
                $"Launch installed {igpuApp.DisplayName}: contains official iGPU memory settings (on supported models), XeSS/FSR, and game profiles.",
                $"打开已安装的 {igpuApp.DisplayName}：可查看官方核显显存设置（若机型支持）、XeSS/FSR 与游戏配置。"));
            btnIgpuApp.Click += (_, _) =>
            {
                if (!GpuController.TryLaunchIntegratedGpuControlApp(igpuApp))
                {
                    _notify(L.T(
                        $"Не удалось открыть {igpuApp.DisplayName}.",
                        $"Could not open {igpuApp.DisplayName}.",
                        $"无法打开 {igpuApp.DisplayName}。"));
                }
            };
            igpuInfoWrap.Controls.Add(btnIgpuApp);
        }

        var cpuIgpuControls = new List<Control> { lblProfileOverrideNote, cpuRow, igpuRow };
        if (igpuInfoWrap.Controls.Count > 0)
            cpuIgpuControls.Add(igpuInfoWrap);

        cpuIgpuCard = MakeCard(L.T("Процессор и встроенная графика", "CPU & Integrated GPU", "处理器与核显"), cpuIgpuControls.ToArray());
        stack.Controls.Add(cpuIgpuCard);
        _syncGraphicsTabUi();

        if (hw.HasDiscreteNvidiaGpu && DeckLayoutSettings.IsVisible("deck_dgpu"))
        {
            bool dgpuOn = GpuController.IsDgpuEnabled();
            string gpuName = GpuOverclockController.GetEffectiveGpuName();
            int maxCore = GpuOverclockController.GetEffectiveMaxCoreMhz(gpuName);
            int maxMem = GpuOverclockController.GetEffectiveMaxMemMhz(gpuName);
            int greenMax = maxCore >= 200 ? 165 : 120;
            var (recCore, recMem) = GpuOverclockController.GetRecommendedGamingOffsets(gpuName);

            const int coreStep = 15;
            const int memStep = 25;
            int minCore = GpuOverclockController.GetEffectiveMinCoreMhz();
            int minMem = GpuOverclockController.GetEffectiveMinMemMhz();
            int minCoreSteps = minCore / coreStep;
            int minMemSteps = minMem / memStep;
            int maxCoreSteps = Math.Max(1, maxCore / coreStep);
            int maxMemSteps = Math.Max(1, maxMem / memStep);
            int cardInnerW = GetCardInnerWidth();

            // 1. Быстрые пресеты в 1 клик (Сток / Игровой / Максимум)
            var presetFlow = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, WrapContents = true, AutoSize = true, Margin = ThemePalette.ScalePadding(this, 0, 0, 0, 6) };
            var btnPresetStock = new Button { Text = L.T("Сток (0/0)", "Stock (0/0)", "默认 (0/0)"), Font = ThemePalette.SmallFont, AutoSize = true, Enabled = dgpuOn, Padding = ThemePalette.ScalePadding(this, 8, 2, 8, 2), Margin = ThemePalette.ScalePadding(this, 0, 0, 4, 2) };
            var btnPresetGame = new Button { Text = L.T($"Игровой (+{recCore}/+{recMem})", $"Gaming (+{recCore}/+{recMem})", $"游戏 (+{recCore}/+{recMem})"), Font = ThemePalette.SmallFont, AutoSize = true, Enabled = dgpuOn, Padding = ThemePalette.ScalePadding(this, 8, 2, 8, 2), Margin = ThemePalette.ScalePadding(this, 0, 0, 4, 2) };
            var btnPresetMax = new Button { Text = L.T($"Макс (+{maxCore}/+{maxMem})", $"Max (+{maxCore}/+{maxMem})", $"最大 (+{maxCore}/+{maxMem})"), Font = ThemePalette.SmallFont, AutoSize = true, Enabled = dgpuOn, Padding = ThemePalette.ScalePadding(this, 8, 2, 8, 2), Margin = new Padding(0, 0, 0, 2) };
            presetFlow.Controls.AddRange([btnPresetStock, btnPresetGame, btnPresetMax]);
            Tip(btnPresetStock, L.T("Выставить штатные частоты GPU (+0 / +0 МГц) — нажмите «Применить OC».", "Select stock clocks (+0 / +0 MHz) — click Apply OC to apply.", "选择默认频率 (+0 / +0 MHz)，点击“应用超频”生效。"));
            Tip(btnPresetGame, L.T("Безопасный рекомендуемый игровой разгон под вашу серию RTX.", "Recommended safe gaming overclock preset for your RTX series.", "适合当前 RTX 显卡的安全游戏超频预设。"));
            Tip(btnPresetMax, L.T("Предельно допустимый сдвиг (+max Core / +max Mem). Проверяйте стабильность в играх.", "Maximum allowed offset (+max Core / +max Mem). Test stability in games.", "允许的最大超频幅度，请在游戏内测试稳定性。"));

            // 2. Ползунок Core: виден полный диапазон 0 .. +maxCore и клик сразу перемещает ползунок
            var coreHdr = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, WrapContents = true, AutoSize = true, Margin = new Padding(0) };
            coreHdr.Controls.Add(new Label { Text = L.T("Ядро (Core):", "Core clock:", "核心频率："), AutoSize = true, Margin = ThemePalette.ScalePadding(this, 0, 0, 4, 0) });
            var lblCoreVal = new Label { Tag = "keep-color", Font = ThemePalette.BoldFont, AutoSize = true, Margin = ThemePalette.ScalePadding(this, 0, 0, 8, 0) };
            var lblZone = new Label { Tag = "keep-color", Font = ThemePalette.SmallFont, AutoSize = true, Margin = ThemePalette.ScalePadding(this, 0, 1, 0, 0) };
            coreHdr.Controls.AddRange([lblCoreVal, lblZone]);

            var coreTrackGrid = new TableLayoutPanel { ColumnCount = 3, RowCount = 1, Width = cardInnerW, Height = ThemePalette.Scale(this, 24), Margin = ThemePalette.ScalePadding(this, 0, 0, 0, 4) };
            coreTrackGrid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            coreTrackGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            coreTrackGrid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            coreTrackGrid.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
            var trkCore = new TrackBar
            {
                Minimum = minCoreSteps,
                Maximum = maxCoreSteps,
                Value = dgpuOn ? Math.Clamp(GpuOverclockController.LastKnownCoreMhz / coreStep, minCoreSteps, maxCoreSteps) : 0,
                TickFrequency = 1,
                LargeChange = Math.Max(2, maxCoreSteps / 3),
                AutoSize = false,
                Dock = DockStyle.Fill,
                Enabled = dgpuOn,
                Margin = new Padding(4, 0, 4, 0)
            };
            coreTrackGrid.Controls.Add(new Label { Text = $"{minCore}", Tag = "muted", Font = ThemePalette.SmallFont, AutoSize = true, Anchor = AnchorStyles.Left }, 0, 0);
            coreTrackGrid.Controls.Add(trkCore, 1, 0);
            coreTrackGrid.Controls.Add(new Label { Text = $"+{maxCore}", Tag = "muted", Font = ThemePalette.SmallFont, AutoSize = true, Anchor = AnchorStyles.Right }, 2, 0);

            // 3. Ползунок Mem: виден полный диапазон 0 .. +maxMem
            var memHdr = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, WrapContents = true, AutoSize = true, Margin = new Padding(0) };
            memHdr.Controls.Add(new Label { Text = L.T("Память (Mem):", "Memory clock:", "显存频率："), AutoSize = true, Margin = ThemePalette.ScalePadding(this, 0, 0, 4, 0) });
            var lblMemVal = new Label { Font = ThemePalette.BoldFont, AutoSize = true, Margin = new Padding(0) };
            memHdr.Controls.Add(lblMemVal);

            var memTrackGrid = new TableLayoutPanel { ColumnCount = 3, RowCount = 1, Width = cardInnerW, Height = ThemePalette.Scale(this, 24), Margin = ThemePalette.ScalePadding(this, 0, 0, 0, 6) };
            memTrackGrid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            memTrackGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            memTrackGrid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            memTrackGrid.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
            var trkMem = new TrackBar
            {
                Minimum = minMemSteps,
                Maximum = maxMemSteps,
                Value = dgpuOn ? Math.Clamp(GpuOverclockController.LastKnownMemMhz / memStep, minMemSteps, maxMemSteps) : 0,
                TickFrequency = 1,
                LargeChange = Math.Max(2, maxMemSteps / 3),
                AutoSize = false,
                Dock = DockStyle.Fill,
                Enabled = dgpuOn,
                Margin = new Padding(4, 0, 4, 0)
            };
            memTrackGrid.Controls.Add(new Label { Text = $"{minMem}", Tag = "muted", Font = ThemePalette.SmallFont, AutoSize = true, Anchor = AnchorStyles.Left }, 0, 0);
            memTrackGrid.Controls.Add(trkMem, 1, 0);
            memTrackGrid.Controls.Add(new Label { Text = $"+{maxMem}", Tag = "muted", Font = ThemePalette.SmallFont, AutoSize = true, Anchor = AnchorStyles.Right }, 2, 0);

            void AttachClickJump(TrackBar trk)
            {
                trk.MouseDown += (_, e) =>
                {
                    if (e.Button == MouseButtons.Left && trk.Enabled)
                        trk.Value = ComputeTrackBarStepFromX(e.X, trk.Width, trk.Minimum, trk.Maximum, ThemePalette.Scale(this, 12));
                };
            }
            AttachClickJump(trkCore);
            AttachClickJump(trkMem);
            Tip(trkCore, L.T("Кликните или перетащите ползунок: сдвиг частоты ядра GPU в МГц (шаг 15 МГц).", "Click or drag: GPU core clock offset in MHz (15 MHz steps).", "点击或拖动设置 GPU 核心频率偏移（步进 15 MHz）。"));
            Tip(trkMem, L.T("Кликните или перетащите ползунок: сдвиг частоты видеопамяти в МГц (шаг 25 МГц).", "Click or drag: GPU memory clock offset in MHz (25 MHz steps).", "点击或拖动设置显存频率偏移（步进 25 MHz）。"));

            // 4. FPS + кнопки применения
            uint[] fpsPresets = [0, 60, 90, 120, 144, 165];
            var cmbFps = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Enabled = dgpuOn, Margin = ThemePalette.ScalePadding(this, 0, 1, 6, 2) };
            int fpsIdx = 0;
            for (int i = 0; i < fpsPresets.Length; i++)
            {
                cmbFps.Items.Add(fpsPresets[i] == 0 ? L.T("Без лимита", "No cap", "不限") : $"{fpsPresets[i]} FPS");
                if (fpsPresets[i] == GpuOverclockController.LastKnownFpsCap) fpsIdx = i;
            }
            cmbFps.Width = ThemePalette.MeasureComboWidth(cmbFps, this, 92);
            cmbFps.SelectedIndex = fpsIdx;
            bool fpsTouched = false;
            cmbFps.SelectedIndexChanged += (_, _) => fpsTouched = true;

            int[] clockLimitPresets = GpuOverclockController.GetEffectiveClockLimitPresetsMhz(
                GpuOverclockController.LastKnownClockLimitMhz > 0 ? GpuOverclockController.LastKnownClockLimitMhz : null);
            var cmbClockCap = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Enabled = dgpuOn, Margin = ThemePalette.ScalePadding(this, 0, 1, 6, 2) };
            int clockIdx = 0;
            for (int i = 0; i < clockLimitPresets.Length; i++)
            {
                int mhz = clockLimitPresets[i];
                cmbClockCap.Items.Add(mhz == 0 ? L.T("Авто (без лимита)", "Auto (unlimited)", "自动（无上限）") : $"≤ {mhz} {L.T("МГц", "MHz", "MHz")}");
                if (mhz == GpuOverclockController.LastKnownClockLimitMhz) clockIdx = i;
            }
            cmbClockCap.Width = ThemePalette.MeasureComboWidth(cmbClockCap, this, 132);
            cmbClockCap.SelectedIndex = clockIdx;
            bool clockCapTouched = false;
            int SelectedClockCapMhz() => cmbClockCap.SelectedIndex > 0 && cmbClockCap.SelectedIndex < clockLimitPresets.Length
                ? clockLimitPresets[cmbClockCap.SelectedIndex]
                : 0;

            var ocBtns = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, WrapContents = true, AutoSize = true };
            var btnApply = new Button { Text = L.T("Применить OC", "Apply OC", "应用超频"), Tag = "primary", AutoSize = true, Enabled = dgpuOn, Padding = ThemePalette.ScalePadding(this, 9, 3, 9, 3), Margin = ThemePalette.ScalePadding(this, 0, 0, 5, 2) };
            var btnReset = new Button { Text = L.T("Сброс 0/0", "Reset 0/0", "重置 0/0"), Tag = "danger", AutoSize = true, Enabled = dgpuOn, Padding = ThemePalette.ScalePadding(this, 8, 3, 8, 3), Margin = ThemePalette.ScalePadding(this, 0, 0, 5, 2) };
            AdminBadgePainter.AttachCornerShield(btnApply);
            AdminBadgePainter.AttachCornerShield(btnReset);
            var btnFull = new Button { Text = L.T("Подробнее...", "Full OC...", "详情..."), AutoSize = true, Padding = ThemePalette.ScalePadding(this, 8, 3, 8, 3), Margin = new Padding(0, 0, 0, 2) };

            void SyncOcUi()
            {
                int capMhz = SelectedClockCapMhz();
                bool capActive = capMhz > 0;
                bool gpuOn = trkMem.Enabled;
                if (capActive && trkCore.Value != 0)
                    trkCore.Value = 0;
                trkCore.Enabled = gpuOn && !capActive;
                btnPresetGame.Enabled = gpuOn && !capActive;
                btnPresetMax.Enabled = gpuOn && !capActive;

                int c = capActive ? 0 : trkCore.Value * coreStep;
                int m = trkMem.Value * memStep;
                lblCoreVal.Text = $"{GpuOverclockController.FormatSignedMhz(c)} " + L.T("МГц", "MHz", "MHz");
                lblMemVal.Text = $"{GpuOverclockController.FormatSignedMhz(m)} " + L.T("МГц", "MHz", "MHz");

                if (capActive)
                {
                    lblCoreVal.ForeColor = ThemePalette.Current.MutedForeground;
                    lblZone.Text = L.T($"🔒 Лимит ядра ≤{capMhz} МГц", $"🔒 Core cap ≤{capMhz} MHz", $"🔒 核心上限 ≤{capMhz} MHz");
                    lblZone.ForeColor = ThemePalette.Current.Accent;
                }
                else if (c < 0 || m < 0)
                {
                    lblCoreVal.ForeColor = ThemePalette.SuccessColor;
                    lblZone.Text = L.T("● Андерклок", "● Underclock", "● 降频省电");
                    lblZone.ForeColor = ThemePalette.SuccessColor;
                }
                else if (c == 0 && m == 0)
                {
                    lblCoreVal.ForeColor = ThemePalette.Current.MutedForeground;
                    lblZone.Text = L.T("Сток", "Stock", "默认");
                    lblZone.ForeColor = ThemePalette.Current.MutedForeground;
                }
                else if (c <= greenMax)
                {
                    lblCoreVal.ForeColor = ThemePalette.SuccessColor;
                    lblZone.Text = L.T("● Безопасно", "● Safe", "● 安全");
                    lblZone.ForeColor = ThemePalette.SuccessColor;
                }
                else if (c < maxCore)
                {
                    lblCoreVal.ForeColor = ThemePalette.WarningColor;
                    lblZone.Text = L.T("● Повышен", "● High", "● 较高");
                    lblZone.ForeColor = ThemePalette.WarningColor;
                }
                else
                {
                    lblCoreVal.ForeColor = ThemePalette.DangerColor;
                    lblZone.Text = L.T("● Макс. риск", "● Risk", "● 风险");
                    lblZone.ForeColor = ThemePalette.DangerColor;
                }

                string? stockTag = (c == 0 && m == 0 && !capActive) ? "primary" : null;
                string? gameTag = (!capActive && c == recCore && m == recMem) ? "primary" : null;
                string? maxTag = (!capActive && trkCore.Value == maxCoreSteps && trkMem.Value == maxMemSteps) ? "danger" : null;
                if (!Equals(btnPresetStock.Tag, stockTag)) { btnPresetStock.Tag = stockTag; ThemePalette.Apply(btnPresetStock); }
                if (!Equals(btnPresetGame.Tag, gameTag)) { btnPresetGame.Tag = gameTag; ThemePalette.Apply(btnPresetGame); }
                if (!Equals(btnPresetMax.Tag, maxTag)) { btnPresetMax.Tag = maxTag; ThemePalette.Apply(btnPresetMax); }
            }
            SyncOcUi();
            trkCore.ValueChanged += (_, _) => SyncOcUi();
            trkMem.ValueChanged += (_, _) => SyncOcUi();
            cmbClockCap.SelectedIndexChanged += (_, _) =>
            {
                clockCapTouched = true;
                SyncOcUi();
            };

            btnPresetStock.Click += (_, _) => { cmbClockCap.SelectedIndex = 0; trkCore.Value = 0; trkMem.Value = 0; SyncOcUi(); };
            btnPresetGame.Click += (_, _) =>
            {
                cmbClockCap.SelectedIndex = 0;
                trkCore.Value = Math.Clamp(recCore / coreStep, 0, maxCoreSteps);
                trkMem.Value = Math.Clamp(recMem / memStep, 0, maxMemSteps);
                SyncOcUi();
            };
            btnPresetMax.Click += (_, _) => { cmbClockCap.SelectedIndex = 0; trkCore.Value = maxCoreSteps; trkMem.Value = maxMemSteps; SyncOcUi(); };

            Button? btnNvPanelRef = null;

            syncNvidiaOcSection = () =>
            {
                if (IsDisposed) return;
                bool on = GpuController.IsDgpuEnabled();
                if (!on)
                {
                    GpuOverclockController.ClearCachedOffsets();
                    clockCapTouched = false;
                }
                int targetClockIdx = on
                    ? Math.Max(0, Array.IndexOf(clockLimitPresets, GpuOverclockController.LastKnownClockLimitMhz))
                    : 0;
                int targetCoreStep = (on && targetClockIdx == 0) ? Math.Clamp(GpuOverclockController.LastKnownCoreMhz / coreStep, minCoreSteps, maxCoreSteps) : 0;
                int targetMemStep = on ? Math.Clamp(GpuOverclockController.LastKnownMemMhz / memStep, minMemSteps, maxMemSteps) : 0;
                trkMem.Enabled = on;
                btnPresetStock.Enabled = on;
                cmbFps.Enabled = on;
                cmbClockCap.Enabled = on;
                btnApply.Enabled = on;
                btnReset.Enabled = on;
                if (btnNvPanelRef is not null) btnNvPanelRef.Enabled = on;
                if (cmbClockCap.SelectedIndex != targetClockIdx)
                {
                    cmbClockCap.SelectedIndex = targetClockIdx;
                    clockCapTouched = false;
                }
                if (trkCore.Value != targetCoreStep) trkCore.Value = targetCoreStep;
                if (trkMem.Value != targetMemStep) trkMem.Value = targetMemStep;
                SyncOcUi();
            };

            btnApply.Click += (_, _) =>
            {
                using (SuppressAutoCloseScope(postGraceMs: 500, restoreFocusOnExit: true))
                {
                    int capMhz = SelectedClockCapMhz();
                    int c = capMhz > 0 ? 0 : trkCore.Value * coreStep, m = trkMem.Value * memStep;
                    if (GpuOverclockController.TrySetOffsetsWithElevation(c, m, out int st))
                    {
                        if (fpsTouched && cmbFps.SelectedIndex >= 0 && cmbFps.SelectedIndex < fpsPresets.Length)
                            GpuOverclockController.TrySetGlobalFpsCap(fpsPresets[cmbFps.SelectedIndex], out _);
                        if (clockCapTouched || capMhz != GpuOverclockController.LastKnownClockLimitMhz)
                            _ = GpuOverclockController.TrySetGpuClockLimitWithElevation(capMhz, out _);
                        clockCapTouched = false;
                        _notify(capMhz > 0
                            ? L.T($"Макс. частота ядра: ≤{capMhz} МГц, память: {GpuOverclockController.FormatSignedMhz(m)} МГц.", $"Max core clock: ≤{capMhz} MHz, mem: {GpuOverclockController.FormatSignedMhz(m)} MHz.", $"核心最高频率 ≤{capMhz} MHz，显存 {GpuOverclockController.FormatSignedMhz(m)} MHz。")
                            : L.T($"Разгон GPU: +{c} / +{m} МГц.", $"GPU OC: +{c} / +{m} MHz.", $"显卡超频：+{c} / +{m} MHz。"));
                    }
                    else if (st != 1223)
                    {
                        RunModalChild(() => ShowOwnedMessageBox(L.T($"Ошибка NVAPI: {st}", $"NVAPI error: {st}", $"NVAPI 错误：{st}"), "MagicTray", MessageBoxButtons.OK, MessageBoxIcon.Warning));
                    }
                }
            };
            btnReset.Click += (_, _) =>
            {
                using (SuppressAutoCloseScope(postGraceMs: 500, restoreFocusOnExit: true))
                {
                    trkCore.Value = 0; trkMem.Value = 0;
                    cmbClockCap.SelectedIndex = 0;
                    clockCapTouched = false;
                    if (GpuOverclockController.TrySetOffsetsWithElevation(0, 0, out _))
                    {
                        if (GpuOverclockController.LastKnownClockLimitMhz > 0)
                            _ = GpuOverclockController.TrySetGpuClockLimitWithElevation(0, out _);
                        SyncOcUi();
                        _notify(L.T("Разгон сброшен (0 / 0).", "GPU OC reset (0 / 0).", "超频已重置 (0 / 0)。"));
                    }
                }
            };
            btnFull.Click += (_, _) => RunStandaloneModal(GpuOverclockController.ShowDialog);

            var clockCapRow = new FlowLayoutPanel
            {
                FlowDirection = FlowDirection.LeftToRight,
                WrapContents = true,
                AutoSize = true,
                Margin = ThemePalette.ScalePadding(this, 0, 2, 0, 2)
            };
            clockCapRow.Controls.AddRange([
                new Label { Text = L.T("Макс. частота ядра (потолок):", "Max core clock (cap):", "核心最高频率上限："), AutoSize = true, Margin = ThemePalette.ScalePadding(this, 0, 5, 6, 0) },
                cmbClockCap
            ]);
            ocBtns.Controls.AddRange([new Label { Text = "FPS:", AutoSize = true, Margin = ThemePalette.ScalePadding(this, 0, 5, 4, 0) }, cmbFps, btnApply, btnReset, btnFull]);
            Tip(cmbClockCap, L.T("Аппаратный потолок макс. частоты ядра dGPU (NVML): блокирует разгон ядра и снижает нагрев и шум без срыва кривой напряжений.", "Hardware max core clock cap (NVML): disables core OC offset and lowers heat & noise.", "NVML 核心最高频率上限：启用时禁用核心超频偏移，稳定降温降噪。"));
            Tip(cmbFps, L.T("Глобальный лимит FPS в драйвере NVIDIA: ограничивает лишнюю нагрузку и нагрев в меню/играх. Не используйте при включённой генерации кадров (DLSS / FSR FG).", "Global NVIDIA driver FPS cap: prevents unnecessary load and heat in menus/games. Do not use with Frame Generation (DLSS / FSR FG).", "全局 NVIDIA FPS 上限：限制不必要的高帧率以降低发热。开启帧生成 (DLSS / FSR FG) 时请勿启用。"));
            Tip(btnApply, L.T("Применить выбранные частоты (и лимит FPS, если он менялся) через NVAPI.", "Apply selected clock offsets (and FPS limit if changed) via NVAPI.", "通过 NVAPI 应用当前超频与帧率上限。"));
            Tip(btnReset, L.T("Сбросить сдвиги ядра/памяти в 0 и снять потолок частоты.", "Reset core/memory offsets to 0 and clear core clock cap.", "将核心/显存偏移重置为 0 并取消核心频率上限。"));
            Tip(btnFull, L.T("Открыть расширенное окно разгона и диагностики NVAPI.", "Open the full NVAPI overclock & diagnostics window.", "打开完整 NVAPI 超频与诊断窗口。"));
            var lblFpsFgHint = new Label
            {
                Text = L.T(
                    "⚠ Лимит FPS не используйте при включённой генерации кадров (DLSS / FSR FG).",
                    "⚠ Do not use FPS cap when Frame Generation (DLSS / FSR FG) is enabled.",
                    "⚠ 开启帧生成 (DLSS / FSR FG) 时请勿启用 FPS 上限。"),
                Font = ThemePalette.SmallFont,
                Tag = "muted",
                AutoSize = true,
                MaximumSize = new Size(cardInnerW, 0),
                Margin = ThemePalette.ScalePadding(this, 0, 3, 0, 0)
            };
            stack.Controls.Add(MakeCard(
                L.T("Разгон NVIDIA GPU (NVAPI)", "NVIDIA GPU Overclock (NVAPI)", "NVIDIA 显卡超频 (NVAPI)"),
                presetFlow, coreHdr, coreTrackGrid, memHdr, memTrackGrid, clockCapRow, ocBtns, lblFpsFgHint));

            // 5. Режим вывода дисплея NVIDIA (Optimus / Advanced Optimus / Только ГП NVIDIA)
            var lblMuxHint = new Label
            {
                Text = L.T(
                    "Панель NVIDIA → «Управление режимом дисплея»: Optimus (гибрид), Автовыбор (Advanced Optimus) или Только ГП NVIDIA (если есть MUX).",
                    "NVIDIA Control Panel → \"Manage Display Mode\": Optimus (hybrid), Automatic Select (Advanced Optimus), or NVIDIA GPU only (when MUX is supported).",
                    "NVIDIA 控制面板 →“管理显示模式”：Optimus、自动选择 (Advanced Optimus) 或 仅 NVIDIA GPU（若硬件支持 MUX）。"),
                Font = ThemePalette.SmallFont,
                Tag = "muted",
                AutoSize = true,
                MaximumSize = new Size(cardInnerW, 0),
                Margin = ThemePalette.ScalePadding(this, 0, 0, 0, 6)
            };
            var muxFlow = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, WrapContents = true, AutoSize = true };
            var btnNvPanel = new Button
            {
                Text = L.T("Панель NVIDIA…", "NVIDIA Panel…", "NVIDIA 面板…"),
                Font = ThemePalette.SmallFont,
                AutoSize = true,
                Enabled = dgpuOn,
                Padding = ThemePalette.ScalePadding(this, 8, 3, 8, 3),
                Margin = ThemePalette.ScalePadding(this, 0, 0, 5, 2)
            };
            btnNvPanelRef = btnNvPanel;
            Tip(btnNvPanel, L.T(
                "Открывает Панель управления NVIDIA: выберите раздел «Параметры 3D → Управление режимом дисплея» для настройки Optimus / Advanced Optimus / Только ГП NVIDIA.",
                "Opens NVIDIA Control Panel: go to \"3D Settings → Manage Display Mode\" to configure Optimus / Advanced Optimus / NVIDIA GPU only.",
                "打开 NVIDIA 控制面板：前往“3D 设置 → 管理显示模式”切换 Optimus / Advanced Optimus / 独显直连。"));
            btnNvPanel.Click += (_, _) => GpuController.OpenNvidiaControlPanel(_notify);

            var btnNvGuide = new Button
            {
                Text = L.T("Плюсы и минусы режимов…", "Compare modes (Pros/Cons)…", "模式优缺点对比…"),
                Font = ThemePalette.SmallFont,
                AutoSize = true,
                Padding = ThemePalette.ScalePadding(this, 8, 3, 8, 3),
                Margin = ThemePalette.ScalePadding(this, 0, 0, 5, 2)
            };
            Tip(btnNvGuide, L.T(
                "Сравнение: Только iGPU, Optimus, Автовыбор (Advanced Optimus) и «Только ГП NVIDIA» — где больше FPS, где ниже задержка и как влияет на батарею.",
                "Comparison of iGPU-only, Optimus, Automatic Select (Advanced Optimus), and NVIDIA GPU only — FPS, latency, G-SYNC, and battery impact.",
                "对比仅核显、Optimus、自动选择与纯独显模式的帧率、延迟、G-SYNC 与续航差异。"));
            btnNvGuide.Click += (_, _) => RunModalChild(() => GpuController.ShowNvidiaDisplayModesGuide(null, _notify), hideWhileOpen: true);

            var btnWinGfx = new Button
            {
                Text = L.T("Графика Windows…", "Windows Graphics…", "Windows 图形…"),
                Font = ThemePalette.SmallFont,
                AutoSize = true,
                Padding = ThemePalette.ScalePadding(this, 8, 3, 8, 3),
                Margin = new Padding(0, 0, 0, 2)
            };
            Tip(btnWinGfx, L.T(
                "Назначить конкретным играм или программам запуск через iGPU (экономия) либо NVIDIA RTX (производительность).",
                "Assign individual apps/games to Integrated GPU (power saving) or NVIDIA RTX (high performance).",
                "为单个应用或游戏指定使用核显（省电）或 NVIDIA 独显（高性能）。"));
            btnWinGfx.Click += (_, _) => { try { using var _ = Process.Start(new ProcessStartInfo("ms-settings:display-advancedgraphics") { UseShellExecute = true }); } catch { } };

            muxFlow.Controls.AddRange([btnNvPanel, btnNvGuide, btnWinGfx]);
            stack.Controls.Add(MakeCard(
                L.T("Режим дисплея NVIDIA (Optimus / MUX)", "NVIDIA Display Mode (Optimus / MUX)", "NVIDIA 显示模式 (Optimus / 独显直连)"),
                lblMuxHint, muxFlow));
        }

        var extraFlow = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, WrapContents = true, AutoSize = true };
        var btnAppProf = new Button { Text = L.T("Автопрофили игр (.exe)...", "App auto-profiles (.exe)...", "应用自动配置 (.exe)..."), AutoSize = true, Padding = ThemePalette.ScalePadding(this, 8, 3, 8, 3), Margin = ThemePalette.ScalePadding(this, 0, 0, 6, 2) };
        Tip(btnAppProf, L.T("Привязать Turbo Boost, цветовой профиль и HUNTER к запуску конкретных игр или программ и автоматически возвращать после выхода.", "Automatically switch Turbo Boost, color profile, and HUNTER when selected apps run and restore on exit.", "为指定游戏/程序绑定电源与色彩设置，退出后自动恢复。"));
        btnAppProf.Click += (_, _) => RunStandaloneModal(_openAppProfiles);
        var btnBenchmark = new Button
        {
            Name = "btnDeckCpuGpuBenchmark",
            Text = L.T("🚀 Бенчмарк CPU / GPU…", "🚀 CPU / GPU Benchmark…", "🚀 CPU / GPU 基准测试…"),
            Tag = "primary",
            AutoSize = true,
            Padding = ThemePalette.ScalePadding(this, 8, 3, 8, 3),
            Margin = ThemePalette.ScalePadding(this, 0, 0, 6, 2)
        };
        Tip(btnBenchmark, L.T("Открыть Мастер проверки сразу на тесте CPU / GPU с живыми графиками и сравнением с эталоном.", "Open the Checkup Wizard directly on the CPU / GPU Benchmark with live charts and baseline comparison.", "直接打开验机向导中的 CPU / GPU 基准测试页，查看实时曲线与基准对比。"));
        btnBenchmark.Click += (_, _) => RunStandaloneModal(() => LaptopCheckupWizardForm.ShowDialog(SafeModalOwner, _notify, initialStep: 4));
        var btnLeaderboard = new Button
        {
            Name = "btnDeckOnlineLeaderboard",
            Text = L.T("🌐 Онлайн-таблица…", "🌐 Online Leaderboard…", "🌐 在线榜单…"),
            AutoSize = true,
            Padding = ThemePalette.ScalePadding(this, 8, 3, 8, 3),
            Margin = ThemePalette.ScalePadding(this, 0, 0, 0, 2)
        };
        Tip(btnLeaderboard, L.T("Открыть онлайн-таблицу ноутбуков с реальными баллами и температурами разных моделей.", "Open the online laptop benchmark leaderboard to compare scores and cooling across models.", "打开在线笔记本榜单，对比各型号实测性能与散热温度。"));
        btnLeaderboard.Click += (_, _) => StartupManager.LaunchNonElevated(LaptopCheckupService.LeaderboardSiteUrl);
        extraFlow.Controls.AddRange([btnAppProf, btnBenchmark, btnLeaderboard]);
        stack.Controls.Add(MakeCard(L.T("Автоматизация и диагностика", "Automation & Diagnostics", "自动化与诊断"), extraFlow));
    }

    // =========================================================================
    // Вкладка 3: «Питание и крышка»
    // =========================================================================
    private void PopulatePowerTab(FlowLayoutPanel stack, HardwareProfile hw)
    {
        if (hw.HasHonorWmi)
        {
            var (batFlow, syncPowerBat) = CreateBatteryChargeFlow(
                this,
                _tip,
                _notify,
                SyncAllBatteryUi,
                compact: false,
                includePrefixLabel: false);
            _syncPowerBatteryUi = syncPowerBat;

            var batCardControls = new List<Control> { batFlow };
            var lblSailingStatus = new Label
            {
                Font = ThemePalette.SmallFont,
                Tag = "muted",
                AutoSize = true,
                MaximumSize = new Size(GetCardInnerWidth(), 0),
                Margin = ThemePalette.ScalePadding(this, 0, 5, 0, 0)
            };
            void UpdateSailingStatus()
            {
                if (lblSailingStatus.IsDisposed) return;
                var ps = SystemInformation.PowerStatus;
                bool onAc = ps.PowerLineStatus == PowerLineStatus.Online;
                int? pct = ps.BatteryLifePercent is >= 0f and <= 1f
                    ? Math.Clamp((int)Math.Round(ps.BatteryLifePercent * 100f), 0, 100)
                    : null;
                var activeMode = HardwareSettings.BatteryProtection;
                bool parsed = HardwareSensorSnapshot.TryParse(HardwareSettings.SensorSnapshot, out var hwSnap);
                int? ecStart = parsed ? hwSnap.ChargeStart : null;
                int? ecEnd = parsed ? hwSnap.ChargeEnd : null;
                int? start = ecStart;
                int? end = ecEnd;
                if ((!start.HasValue || !end.HasValue || (start == 0 && end == 0)) && activeMode.HasValue)
                    (start, end) = BatteryProtectionController.Thresholds(activeMode.Value);
                var st = BatteryProtectionService.EvaluateChargePresentationState(
                    onAc: onAc,
                    isCharging: (ps.BatteryChargeStatus & BatteryChargeStatus.Charging) != 0,
                    isDischarging: !onAc,
                    batteryPercent: pct,
                    batteryWatts: null,
                    activeMode: activeMode,
                    ecChargeStart: ecStart,
                    ecChargeEnd: ecEnd,
                    chargeOnceActive: HardwareSettings.ChargeOnceReturnMode.HasValue,
                    inCalibrationHold: HardwareSettings.ChargeOnceFullReachedUtc.HasValue);
                lblSailingStatus.Text = BatteryProtectionService.FormatChargePresentationBanner(st, start, end);
                lblSailingStatus.Visible = st is BatteryChargePresentationState.PausedByLimit or BatteryChargePresentationState.CalibrationHold;
            }
            UpdateSailingStatus();
            var prevSyncPowerBat = _syncPowerBatteryUi;
            _syncPowerBatteryUi = () => { prevSyncPowerBat?.Invoke(); UpdateSailingStatus(); };
            batCardControls.Add(lblSailingStatus);

            var batExtraRow = new FlowLayoutPanel
            {
                FlowDirection = FlowDirection.LeftToRight,
                WrapContents = true,
                AutoSize = true,
                Margin = ThemePalette.ScalePadding(this, 0, 6, 0, 0)
            };
            var btnBatteryCard = new Button
            {
                Text = L.T("Карточка батареи (экран и процессы)…", "Battery card (screen & apps)…", "电池详情（亮屏与进程）…"),
                Font = ThemePalette.SmallFont,
                AutoSize = true,
                Padding = ThemePalette.ScalePadding(this, 8, 2, 8, 2),
                Margin = new Padding(0)
            };
            btnBatteryCard.Click += (_, _) => RunModalChild(() => BatteryCardDialog.Show(this, _notify), hideWhileOpen: false);
            batExtraRow.Controls.Add(btnBatteryCard);
            batCardControls.Add(batExtraRow);

            if (PcManagerCompatService.DetectLive().Detected)
            {
                batCardControls.Add(new Label
                {
                    Text = L.T(
                        "⚠ Запущен HONOR PC Manager — он может перезаписывать порог заряда на свой (100%). Для стабильного лимита отключите защиту батареи в PC Manager или закройте его.",
                        "⚠ HONOR PC Manager is running — it can overwrite charge thresholds back to 100%. Disable battery protection inside PC Manager or close it for consistent limits.",
                        "⚠ HONOR 电脑管家正在运行，可能会覆盖并重置充电上限。建议在电脑管家中关闭电池保护或退出该程序。"),
                    Font = ThemePalette.SmallFont,
                    Tag = "warning",
                    AutoSize = true,
                    MaximumSize = new Size(GetCardInnerWidth(), 0),
                    Margin = ThemePalette.ScalePadding(this, 0, 6, 0, 0)
                });
            }
            stack.Controls.Add(MakeCard(L.T("Ограничение заряда (BIOS)", "Charge Limit (BIOS)", "充电限制 (BIOS)"), [.. batCardControls]));
        }

        var lidControls = new List<Control>();
        if (hw.HasHonorWmi && HardwareSettings.LidPowerOnSupported != false)
        {
            var cbLidBoot = new CheckBox { Text = L.T("Включать ноутбук при открытии крышки (BIOS)", "Power on when opening lid (BIOS)", "开盖自动开机 (BIOS)"), Checked = HardwareSettings.LidPowerOnEnabled == true, AutoSize = true, Margin = ThemePalette.ScalePadding(this, 0, 0, 0, 4) };
            Tip(cbLidBoot, L.T("Зачем: запускать ноутбук из полного выключения простым открытием крышки, без нажатия кнопки питания.", "Why: boot the laptop from shutdown simply by opening the lid.", "用途：完全关机状态下，掀开屏幕即可自动开机，无需按电源键。"));
            cbLidBoot.Click += async (_, _) =>
            {
                bool target = cbLidBoot.Checked, applied = false;
                await HardwareCommand.ApplyAsync(() => PrivilegedHardware.TryRunLidPowerOnTaskAsync(target), "--set-lid-power-on", target.ToString(), L.T("Не удалось изменить BIOS крышки.", "Failed BIOS lid setting.", "无法更改 BIOS 开盖。"), () => { applied = true; HardwareSettings.LidPowerOnEnabled = target; });
                if (!IsDisposed && !Disposing && !_closePending && !cbLidBoot.IsDisposed && !applied) cbLidBoot.Checked = !target;
            };
            lidControls.Add(cbLidBoot);
        }

        var cbWake = new CheckBox { Text = L.T("Пробуждать из сна Windows при открытии крышки", "Wake from sleep on lid open (Windows)", "开盖唤醒 (Windows)"), Checked = ExtendedTools.LidAndBiosTools.IsLidOpenWakeEnabled(), AutoSize = true, Margin = ThemePalette.ScalePadding(this, 0, 0, 0, 4) };
        Tip(cbWake, L.T("Выводит ноутбук из спящего режима Windows сразу при открытии крышки (без нажатия клавиш).", "Wakes Windows from sleep immediately on lid open (no key press required).", "处于睡眠状态时，开盖即自动唤醒系统。"));
        cbWake.CheckedChanged += (_, _) =>
        {
            using (SuppressAutoCloseScope(postGraceMs: 400, restoreFocusOnExit: true))
                ExtendedTools.LidAndBiosTools.SetLidOpenWakeEnabled(cbWake.Checked);
        };
        lidControls.Add(cbWake);

        var cbRemote = new CheckBox { Text = L.T("Удалённая работа (не засыпать с крышкой от сети)", "Remote work mode (stay awake on AC when closed)", "远程工作模式（仅插电合盖不休眠）"), Checked = ExtendedTools.RemoteWorkMode.IsEnabled, AutoSize = true, Margin = ThemePalette.ScalePadding(this, 0, 0, 0, 4) };
        Tip(cbRemote, L.T(
            "Зачем: работа по удалённому рабочему столу или с внешним монитором при закрытой крышке.\nЧто делает: при питании от сети запрещает Windows уводить ноутбук в сон и отключать сеть при закрытии крышки. При отключении зарядки обычный сон возвращается.",
            "Why: remote desktop or external monitor use with the lid closed.\nWhat it does: on AC power, prevents Windows from sleeping or dropping network when closing the lid. Normal lid sleep resumes on battery.",
            "用途：合盖远程桌面或外接显示器使用。\n作用：仅在插电时阻止合盖休眠与断网；拔掉电源后自动恢复正常合盖休眠。"));
        cbRemote.CheckedChanged += (_, _) =>
        {
            if (cbRemote.Checked != ExtendedTools.RemoteWorkMode.IsEnabled)
            {
                using (SuppressAutoCloseScope(postGraceMs: 400, restoreFocusOnExit: true))
                    ExtendedTools.RemoteWorkMode.Toggle();
            }
        };
        lidControls.Add(cbRemote);

        if (hw.HasHonorWmi && HardwareSettings.ChargeTurboSupported != false)
        {
            var cbTurbo = new CheckBox { Text = L.T("Быстрая зарядка (Charge Turbo)", "Fast charging (Charge Turbo)", "极速充电 (Charge Turbo)"), Checked = HardwareSettings.ChargeTurboEnabled == true, AutoSize = true };
            Tip(cbTurbo, L.T("Ускоряет зарядку от мощного блока питания до ~70–80%, но сильнее греет батарею и может раскручивать кулеры.", "Speeds up charging up to ~70–80% on AC, at the cost of higher battery heat and fan speed.", "提升插电快充速度，但电池发热更高、风扇转速可能提高。"));
            cbTurbo.Click += async (_, _) =>
            {
                bool target = cbTurbo.Checked, applied = false;
                await HardwareCommand.ApplyAsync(() => PrivilegedHardware.TryRunChargeTurboTaskAsync(target), "--set-charge-turbo", target.ToString(), L.T("Не удалось переключить зарядку.", "Failed Charge Turbo.", "无法切换快充。"), () => { applied = true; HardwareSettings.ChargeTurboEnabled = target; });
                if (!IsDisposed && !Disposing && !_closePending && !cbTurbo.IsDisposed && !applied) cbTurbo.Checked = !target;
            };
            lidControls.Add(cbTurbo);
        }

        stack.Controls.Add(MakeCard(L.T("Крышка и зарядка", "Lid & Fast Charging", "开盖与快充"), [.. lidControls]));

        // Универсальный блок автономности (работает на HONOR, HUAWEI и любых ноутбуках Windows)
        var univControls = new List<Control>();
        var hibFlow = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, WrapContents = true, AutoSize = true, Margin = ThemePalette.ScalePadding(this, 0, 0, 0, 4) };
        hibFlow.Controls.Add(new Label
        {
            Text = L.T("Авто-гибернация во сне:", "Auto-hibernate in sleep:", "睡眠自动休眠："),
            AutoSize = true,
            Margin = ThemePalette.ScalePadding(this, 0, 4, 6, 0)
        });
        var hibBtns = new List<(int Mins, Button Btn)>();
        void SyncHibUi()
        {
            int cur = ExtendedTools.UniversalPowerTools.GetBatteryHibernateAfterMinutes();
            foreach (var (mins, btn) in hibBtns)
            {
                bool match = mins == 0 ? cur == 0 : cur == mins;
                btn.Tag = match ? "primary" : null;
                ThemePalette.Apply(btn);
            }
        }
        foreach (int m in new[] { 0, 30, 60, 120 })
        {
            int mins = m;
            var btn = new Button
            {
                Text = ExtendedTools.UniversalPowerTools.FormatHibernateMinutes(mins),
                Font = ThemePalette.SmallFont,
                AutoSize = true,
                Padding = ThemePalette.ScalePadding(this, 7, 2, 7, 2),
                Margin = ThemePalette.ScalePadding(this, 0, 0, 4, 2)
            };
            Tip(btn, L.T(
                "Защита батареи от разряда в современном сне (Modern Standby): через указанное время от батареи ноутбук перейдёт в глубокую гибернацию и не разрядится/не нагреется в рюкзаке.",
                "Prevents Modern Standby battery drain in a bag: automatically hibernates after the chosen minutes on battery.",
                "防止现代待机 (Modern Standby) 放在包里持续耗电发热：使用电池待机超时后自动转入休眠。"));
            btn.Click += (_, _) =>
            {
                using (SuppressAutoCloseScope(postGraceMs: 400, restoreFocusOnExit: true))
                    ExtendedTools.UniversalPowerTools.SetBatteryHibernateAfterMinutes(mins);
                SyncHibUi();
            };
            hibBtns.Add((mins, btn));
            hibFlow.Controls.Add(btn);
        }
        SyncHibUi();
        univControls.Add(hibFlow);

        var esFlow = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, WrapContents = true, AutoSize = true };
        esFlow.Controls.Add(new Label
        {
            Text = L.T("Экономия заряда Windows:", "Windows Battery Saver:", "Windows 节电模式："),
            AutoSize = true,
            Margin = ThemePalette.ScalePadding(this, 0, 4, 6, 0)
        });
        var esBtns = new List<(int Pct, Button Btn)>();
        void SyncEsUi()
        {
            int cur = ExtendedTools.UniversalPowerTools.GetEnergySaverThresholdPercent();
            foreach (var (pct, btn) in esBtns)
            {
                btn.Tag = cur == pct ? "primary" : null;
                ThemePalette.Apply(btn);
            }
        }
        foreach (var (pct, label) in new[]
        {
            (0, L.T("Выкл", "Off", "关")),
            (20, "20%"),
            (30, "30%"),
            (100, L.T("Всегда (батарея)", "Always (DC)", "始终(电池)"))
        })
        {
            int targetPct = pct;
            var btn = new Button
            {
                Text = label,
                Font = ThemePalette.SmallFont,
                AutoSize = true,
                Padding = ThemePalette.ScalePadding(this, 7, 2, 7, 2),
                Margin = ThemePalette.ScalePadding(this, 0, 0, 4, 2)
            };
            Tip(btn, L.T(
                "Порог авто-включения штатной экономии энергии Windows от батареи (снижает фоновую активность и продлевает работу от аккумулятора).",
                "Windows Battery Saver auto-activation threshold on battery (throttles background noise and extends runtime).",
                "设置 Windows 节电模式自动开启的电量阈值（降低后台消耗并延长续航）。"));
            btn.Click += (_, _) =>
            {
                using (SuppressAutoCloseScope(postGraceMs: 400, restoreFocusOnExit: true))
                    ExtendedTools.UniversalPowerTools.SetEnergySaverThresholdPercent(targetPct);
                SyncEsUi();
            };
            esBtns.Add((targetPct, btn));
            esFlow.Controls.Add(btn);
        }
        SyncEsUi();
        univControls.Add(esFlow);

        var autoSaverRow = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, WrapContents = true, AutoSize = true, Margin = ThemePalette.ScalePadding(this, 0, 5, 0, 0) };
        var cbAutoPower = new CheckBox
        {
            Text = L.T("Автоэкономия от батареи", "Auto battery saver", "电池自动省电"),
            Checked = GpuController.AutoPowerModeEnabled,
            AutoSize = true,
            Margin = ThemePalette.ScalePadding(this, 0, 3, 6, 0)
        };
        bool autoSaverMultiHz = GpuController.GetSupportedRefreshRates().Count > 1;
        bool autoSaverDrr = autoSaverMultiHz && GpuController.IsDynamicRefreshRateSupported();
        bool autoSaverAls = GpuController.IsAdaptiveBrightnessSupported();
        void SyncAutoPowerRow()
        {
            if (IsDisposed || Disposing || cbAutoPower.IsDisposed) return;
            if (cbAutoPower.Checked != GpuController.AutoPowerModeEnabled)
                cbAutoPower.Checked = GpuController.AutoPowerModeEnabled;
            Tip(cbAutoPower, GpuController.BuildAutoPowerTooltip(
                hw.HasDiscreteNvidiaGpu,
                autoSaverMultiHz,
                GpuController.AutoPowerDisableDgpu,
                GpuController.AutoPowerLowerRefreshRate,
                GpuController.AutoPowerLimitTurboBoost,
                GpuController.AutoPowerLimitIgpu,
                autoSaverDrr,
                GpuController.AutoPowerPreferDrr,
                autoSaverAls,
                GpuController.AutoPowerEnableAdaptiveBrightness,
                GpuController.AutoPowerDimBrightness,
                GpuController.AutoPowerBrightnessDropPercent));
        }
        _syncPowerAutoSaverUi = SyncAutoPowerRow;
        SyncAutoPowerRow();
        cbAutoPower.Click += (_, _) =>
        {
            using (SuppressAutoCloseScope(postGraceMs: 400, restoreFocusOnExit: true))
            {
                GpuController.AutoPowerModeEnabled = cbAutoPower.Checked;
                if (!cbAutoPower.Checked)
                    _onAutoPowerDisabled?.Invoke();
                GpuController.ApplyTurboBoostPolicy();
            }
        };
        var btnAutoSaverCfg = new Button
        {
            Text = "⚙",
            Font = ThemePalette.SmallFont,
            AutoSize = true,
            Padding = ThemePalette.ScalePadding(this, 6, 1, 6, 1),
            Margin = new Padding(0)
        };
        Tip(btnAutoSaverCfg, L.T("Выбрать, что отключать/снижать при переходе на батарею...", "Configure which battery-saving actions run when unplugged...", "配置拔掉电源后要执行的省电操作..."));
        btnAutoSaverCfg.Click += (_, _) =>
        {
            RunModalChild(() => HubDialogs.ShowAutoBatterySaverDialog(_notify), hideWhileOpen: true);
            if (!IsDisposed && !Disposing)
                SyncAutoPowerRow();
        };
        var btnSaverNow = new Button
        {
            Text = L.T("🍃 Экономия сейчас", "🍃 Saver now", "🍃 立即省电"),
            Font = ThemePalette.SmallFont,
            AutoSize = true,
            Padding = ThemePalette.ScalePadding(this, 8, 2, 8, 2),
            Margin = ThemePalette.ScalePadding(this, 6, 0, 0, 0),
            Tag = IsBatterySaverActiveProvider?.Invoke() == true ? "primary" : null
        };
        Tip(btnSaverNow, L.T("Включает или выключает экономию батареи вручную прямо сейчас (даже от сети) с полным восстановлением настроек при выключении.", "Manually toggles battery saver right now (even on AC) with full restore when turned off.", "立即手动开关省电模式（插电也可用），关闭后完整恢复原设置。"));
        btnSaverNow.Click += (_, _) =>
        {
            using (SuppressAutoCloseScope(postGraceMs: 400, restoreFocusOnExit: true))
            {
                ToggleBatterySaverAction?.Invoke();
                bool active = IsBatterySaverActiveProvider?.Invoke() == true;
                if (!btnSaverNow.IsDisposed)
                {
                    btnSaverNow.Tag = active ? "primary" : null;
                    ThemePalette.Apply(btnSaverNow);
                }
            }
        };
        autoSaverRow.Controls.AddRange([cbAutoPower, btnAutoSaverCfg, btnSaverNow]);
        univControls.Add(autoSaverRow);

        var standbyNetRow = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, WrapContents = true, AutoSize = true, Margin = ThemePalette.ScalePadding(this, 0, 5, 0, 0) };
        standbyNetRow.Controls.Add(new Label
        {
            Text = L.T("Сеть во сне (S0, батарея):", "Standby network (S0, DC):", "待机联网 (S0，电池)："),
            AutoSize = true,
            Margin = ThemePalette.ScalePadding(this, 0, 4, 6, 0)
        });
        var s0Btns = new List<(StandbyConnectivityMode Mode, Button Btn)>();
        void SyncStandbyNetUi()
        {
            var cur = ModernStandbyService.GetConnectivityInStandby(onAc: false);
            foreach (var (mode, btn) in s0Btns)
            {
                btn.Tag = cur == mode ? "primary" : null;
                ThemePalette.Apply(btn);
            }
        }
        foreach (var mode in new[] { StandbyConnectivityMode.Disabled, StandbyConnectivityMode.WindowsManaged, StandbyConnectivityMode.Enabled })
        {
            var captured = mode;
            var btn = new Button
            {
                Text = ModernStandbyService.FormatConnectivityMode(captured),
                Font = ThemePalette.SmallFont,
                AutoSize = true,
                Padding = ThemePalette.ScalePadding(this, 7, 2, 7, 2),
                Margin = ThemePalette.ScalePadding(this, 0, 0, 4, 2)
            };
            Tip(btn, L.T(
                "Управляет активностью сети в Modern Standby (S0) от батареи (GUID_CONNECTIVITY_IN_STANDBY).",
                "Controls network connectivity during Modern Standby (S0) on battery (GUID_CONNECTIVITY_IN_STANDBY).",
                "控制电池模式下现代待机 (S0) 的网络连接行为。"));
            btn.Click += (_, _) =>
            {
                using (SuppressAutoCloseScope(postGraceMs: 400, restoreFocusOnExit: true))
                    ModernStandbyService.SetConnectivityInStandby(captured, onAc: false);
                SyncStandbyNetUi();
            };
            s0Btns.Add((captured, btn));
            standbyNetRow.Controls.Add(btn);
        }
        SyncStandbyNetUi();
        var btnWakeAudit = new Button
        {
            Text = L.T("Аудит пробуждений…", "Wake audit…", "唤醒审计…"),
            Font = ThemePalette.SmallFont,
            AutoSize = true,
            Padding = ThemePalette.ScalePadding(this, 8, 2, 8, 2),
            Margin = ThemePalette.ScalePadding(this, 4, 0, 0, 2)
        };
        Tip(btnWakeAudit, L.T("Показать последнее пробуждение (/lastwake), блокировки сна (/requests) и устройства wake_armed.", "Show last wake source (/lastwake), sleep blockers (/requests), and wake-armed devices.", "查看上次唤醒来源 (/lastwake)、休眠阻止项 (/requests) 与可唤醒设备。"));
        btnWakeAudit.Click += (_, _) => RunModalChild(() => WakeAuditDialog.Show(this, _notify), hideWhileOpen: false);
        standbyNetRow.Controls.Add(btnWakeAudit);
        univControls.Add(standbyNetRow);

        stack.Controls.Add(MakeCard(
            L.T("Автономность и защита сна (Windows)", "Battery & Sleep Protection (Windows)", "续航与睡眠保护 (Windows)"),
            [.. univControls]));

        var lblSleepStatus = new Label
        {
            Font = ThemePalette.SmallFont,
            AutoSize = true,
            Margin = ThemePalette.ScalePadding(this, 0, 0, 0, 4)
        };

        var sleepPresetsFlow = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, WrapContents = true, AutoSize = true };
        var sleepButtons = new List<(Button Btn, TimeSpan? Duration, bool IsOff)>();

        int initSleepMins = _keepAwake.IsActive && _keepAwake.SelectedDuration is { } activeDur
            ? Math.Clamp((int)Math.Round(activeDur.TotalMinutes), 1, 23 * 60 + 59)
            : 45;
        var customRow = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, WrapContents = true, AutoSize = true, Margin = ThemePalette.ScalePadding(this, 0, 5, 0, 0) };
        var lblCustomPrefix = new Label { Text = L.T("Своё время:", "Custom:", "自定义："), Font = ThemePalette.SmallFont, AutoSize = true, Margin = ThemePalette.ScalePadding(this, 0, 4, 6, 0) };
        var nudH = new NumericUpDown { Minimum = 0, Maximum = 23, Value = initSleepMins / 60, Width = ThemePalette.Scale(this, 48), Margin = ThemePalette.ScalePadding(this, 0, 1, 3, 0) };
        var lblCustomH = new Label { Text = L.T("ч", "h", "时"), Font = ThemePalette.SmallFont, AutoSize = true, Margin = ThemePalette.ScalePadding(this, 0, 4, 8, 0) };
        var nudM = new NumericUpDown { Minimum = 0, Maximum = 59, Value = initSleepMins % 60, Width = ThemePalette.Scale(this, 48), Margin = ThemePalette.ScalePadding(this, 0, 1, 3, 0) };
        var lblCustomM = new Label { Text = L.T("мин", "min", "分"), Font = ThemePalette.SmallFont, AutoSize = true, Margin = ThemePalette.ScalePadding(this, 0, 4, 8, 0) };
        var btnCustomSet = new Button { Text = L.T("Задать", "Set", "设置"), AutoSize = true, Padding = ThemePalette.ScalePadding(this, 8, 2, 8, 2), Margin = new Padding(0) };
        customRow.Controls.AddRange([lblCustomPrefix, nudH, lblCustomH, nudM, lblCustomM, btnCustomSet]);

        void SyncSleepUi()
        {
            if (_keepAwake.IsActive && _keepAwake.ExpiresAtLocal is { } atLocal)
            {
                string rem = KeepAwakeService.FormatDuration(_keepAwake.Remaining ?? TimeSpan.Zero);
                lblSleepStatus.Text = L.T(
                    $"Активен: сон через {rem} (в {atLocal:HH:mm}). До конца отсчёта автосон заблокирован.",
                    $"Active: sleep in {rem} (at {atLocal:HH:mm}). Idle sleep is blocked until then.",
                    $"已启用：{rem} 后（{atLocal:HH:mm}）休眠，期间阻止自动休眠。");
                lblSleepStatus.Tag = "accent";
            }
            else
            {
                lblSleepStatus.Text = L.T(
                    "Не даёт ноутбуку уснуть до конца таймера, затем сам переводит его в сон.",
                    "Blocks idle sleep until countdown ends, then automatically sleeps the laptop.",
                    "倒计时结束前阻止休眠，到时自动进入睡眠。");
                lblSleepStatus.Tag = "muted";
            }
            ThemePalette.Apply(lblSleepStatus);

            foreach (var (btn, dur, isOff) in sleepButtons)
            {
                bool active = isOff ? !_keepAwake.IsActive : (_keepAwake.IsActive && _keepAwake.SelectedDuration == dur);
                btn.Tag = active ? "primary" : null;
                ThemePalette.Apply(btn);
            }

            bool customActive = _keepAwake.IsActive
                && _keepAwake.SelectedDuration is { } sel
                && !KeepAwakeService.PresetDurations.Contains(sel);
            btnCustomSet.Tag = customActive ? "primary" : null;
            ThemePalette.Apply(btnCustomSet);
        }

        void AddSleepBtn(string text, TimeSpan? dur, bool isOff = false)
        {
            var b = new Button { Text = text, AutoSize = true, Padding = ThemePalette.ScalePadding(this, 8, 3, 8, 3), Margin = ThemePalette.ScalePadding(this, 0, 0, 5, 2) };
            Tip(b, isOff
                ? L.T("Отменить таймер сна и вернуть штатные настройки питания Windows.", "Cancel the sleep timer and restore Windows idle sleep settings.", "取消定时休眠并恢复系统默认睡眠设置。")
                : L.T($"Запретить автосон на {text} (для загрузок или фильма), а затем автоматически усыпить ноутбук.", $"Block idle sleep for {text} (for downloads or video), then automatically sleep.", $"在 {text} 内阻止自动休眠，倒计时结束后自动进入睡眠。"));
            b.Click += (_, _) =>
            {
                if (isOff) _keepAwake.Stop();
                else if (dur.HasValue) _keepAwake.Start(dur.Value);
                SyncSleepUi();
            };
            sleepButtons.Add((b, dur, isOff));
            sleepPresetsFlow.Controls.Add(b);
        }

        AddSleepBtn(L.T("Выкл", "Off", "关"), null, isOff: true);
        foreach (var dur in KeepAwakeService.PresetDurations)
            AddSleepBtn(KeepAwakeService.FormatDuration(dur), dur);

        Tip(nudH, L.T("Количество часов (0–23).", "Hours (0–23).", "小时 (0–23)。"));
        Tip(nudM, L.T("Количество минут (0–59).", "Minutes (0–59).", "分钟 (0–59)。"));
        Tip(btnCustomSet, L.T("Запустить таймер «Уснуть через...» на указанное время.", "Start the Sleep in timer for the custom duration.", "按自定义时间启动定时休眠。"));

        btnCustomSet.Click += (_, _) =>
        {
            if (!KeepAwakeService.TryBuildCustomDuration((int)nudH.Value, (int)nudM.Value, out var dur))
            {
                _notify(L.T("Укажите хотя бы 1 минуту.", "Enter at least 1 minute.", "请至少输入 1 分钟。"));
                return;
            }
            _keepAwake.Start(dur);
            SyncSleepUi();
        };

        SyncSleepUi();
        var sleepOptsFlow = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, Margin = ThemePalette.ScalePadding(this, 0, 4, 0, 0) };
        var cbKeepDisplay = new CheckBox
        {
            Text = L.T("Не гасить экран во время таймера", "Keep display on while timer is active", "倒计时期间保持屏幕常亮"),
            Checked = HardwareSettings.KeepAwakeKeepDisplayOn,
            Font = ThemePalette.SmallFont,
            AutoSize = true,
            Margin = ThemePalette.ScalePadding(this, 0, 0, 0, 2)
        };
        var cbAllowOffLocked = new CheckBox
        {
            Text = L.T("Позволять гасить экран при блокировке Win+L (не усыпляя загрузки)", "Allow display off while locked (Win+L) without sleeping downloads", "Win+L 锁屏时允许熄屏（保持下载与后台运行）"),
            Checked = HardwareSettings.KeepAwakeAllowDisplayOffWhileLocked,
            Font = ThemePalette.SmallFont,
            AutoSize = true,
            Margin = new Padding(0)
        };
        cbKeepDisplay.Click += (_, _) =>
        {
            HardwareSettings.KeepAwakeKeepDisplayOn = cbKeepDisplay.Checked;
            _keepAwake.RefreshExecutionState();
        };
        cbAllowOffLocked.Click += (_, _) =>
        {
            HardwareSettings.KeepAwakeAllowDisplayOffWhileLocked = cbAllowOffLocked.Checked;
            _keepAwake.RefreshExecutionState();
        };
        var btnKeepAwakeAutoProc = new Button
        {
            Name = "btnKeepAwakeAutoProcFromDeck",
            Text = L.T("По программам (.exe)…", "By apps (.exe)…", "按程序 (.exe)…"),
            Tag = HardwareSettings.KeepAwakeAutoProcessesEnabled ? "primary" : null,
            Font = ThemePalette.SmallFont,
            AutoSize = true,
            Padding = ThemePalette.ScalePadding(this, 8, 2, 8, 2),
            Margin = ThemePalette.ScalePadding(this, 0, 4, 0, 0)
        };
        Tip(btnKeepAwakeAutoProc, L.T(
            "Настроить автоматическое удержание от сна, пока запущены выбранные программы (.exe).",
            "Configure automatic keep-awake while selected apps (.exe) are running.",
            "配置运行指定程序 (.exe) 时自动保持不休眠。"));
        btnKeepAwakeAutoProc.Click += (_, _) =>
        {
            RunModalChild(() => HubDialogs.ShowPowerAndBatteryHub(_batteryProtection, _keepAwake, _notify, expandAutoProcessesOverride: true), hideWhileOpen: true);
            if (!IsDisposed && !Disposing && !btnKeepAwakeAutoProc.IsDisposed)
            {
                btnKeepAwakeAutoProc.Tag = HardwareSettings.KeepAwakeAutoProcessesEnabled ? "primary" : null;
                ThemePalette.Apply(btnKeepAwakeAutoProc);
                SyncSleepUi();
            }
        };
        sleepOptsFlow.Controls.AddRange([cbKeepDisplay, cbAllowOffLocked, btnKeepAwakeAutoProc]);
        stack.Controls.Add(MakeCard(L.T("Таймер «Уснуть через...»", "Sleep Timer (Sleep in...)", "定时休眠"), lblSleepStatus, sleepPresetsFlow, customRow, sleepOptsFlow));

        var sysPowerFlow = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, WrapContents = true, AutoSize = true };
        void AddSysBtn(string text, Action onClick, string tip, string? tag = null)
        {
            var b = new Button { Text = text, Tag = tag, Font = ThemePalette.SmallFont, AutoSize = true, Padding = ThemePalette.ScalePadding(this, 8, 3, 8, 3), Margin = ThemePalette.ScalePadding(this, 0, 0, 5, 2) };
            Tip(b, tip);
            b.Click += (_, _) => onClick();
            sysPowerFlow.Controls.Add(b);
        }
        AddSysBtn(L.T("Сон", "Sleep", "睡眠"),
            () => CloseAndRun(() => Application.SetSuspendState(PowerState.Suspend, false, false)),
            L.T("Немедленно перевести ноутбук в спящий режим Windows.", "Put the laptop into Windows Sleep immediately.", "立即让电脑进入睡眠状态。"));
        AddSysBtn(L.T("Гибернация", "Hibernate", "休眠"),
            () => CloseAndRun(() => Application.SetSuspendState(PowerState.Hibernate, false, false)),
            L.T("Сохранить открытые программы на диск и полностью выключить питание.", "Save current session to disk and power off completely.", "将当前会话保存至硬盘并完全断电。"));
        if (hw.HasHonorWmi)
        {
            AddSysBtn(L.T("В BIOS (UEFI)...", "To BIOS...", "进入 BIOS..."),
                () => RunStandaloneModal(ExtendedTools.LidAndBiosTools.RebootToBiosInteractive),
                L.T("Перезагрузить ноутбук сразу в настройки BIOS/UEFI без нажатия F2.", "Reboot directly into BIOS/UEFI setup without pressing F2.", "直接重启进入 BIOS/UEFI 设置界面。"),
                tag: "danger");
        }
        stack.Controls.Add(MakeCard(L.T("Система и диагностика", "System Power & Diagnostics", "系统电源与诊断"), sysPowerFlow));
    }

    // =========================================================================
    // Вкладка 4: «Экран» (только дисплей, частота Гц и цветовые профили)
    // =========================================================================
    private void PopulateDisplayTab(FlowLayoutPanel stack, HardwareProfile hw)
    {
        // 1. Частота обновления и режимы матрицы
        var displayControls = new List<Control>();
        var rates = GpuController.GetSupportedRefreshRates();
        bool drrSupported = rates.Count > 1 && GpuController.IsDynamicRefreshRateSupported();
        if (rates.Count > 1)
        {
            int curHz = GpuController.GetCurrentRefreshRate();
            var hzFlow = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, WrapContents = true, AutoSize = true, Margin = ThemePalette.ScalePadding(this, 0, 0, 0, 6) };
            hzFlow.Controls.Add(new Label { Text = L.T("Частота экрана:", "Refresh rate:", "刷新率："), AutoSize = true, Margin = ThemePalette.ScalePadding(this, 0, 5, 6, 0) });
            var dispHzBtns = new List<(int Hz, Button Btn)>();
            void SyncDisplayHz()
            {
                int nowHz = GpuController.GetCurrentRefreshRate();
                foreach (var (h, btn) in dispHzBtns)
                {
                    string? wantTag = h == nowHz ? "primary" : null;
                    if (!Equals(btn.Tag, wantTag))
                    {
                        btn.Tag = wantTag;
                        ThemePalette.Apply(btn);
                    }
                }
            }
            _syncDisplayRefreshUi = SyncDisplayHz;
            foreach (int hz in rates)
            {
                int target = hz;
                var b = new Button { Text = $"{hz} " + L.T("Гц", "Hz", "Hz"), Tag = hz == curHz ? "primary" : null, AutoSize = true, Padding = ThemePalette.ScalePadding(this, 9, 2, 9, 2), Margin = ThemePalette.ScalePadding(this, 0, 0, 5, 2) };
                Tip(b, L.T("Переключить частоту обновления встроенного экрана (60 Гц экономит заряд, выше — плавнее).", "Switch built-in display refresh rate (60 Hz saves battery, higher is smoother).", "切换内置屏幕刷新率（60 Hz 更省电，高刷更流畅）。"));
                b.Click += (_, _) =>
                {
                    using (SuppressAutoCloseScope(postGraceMs: 1500, restoreFocusOnExit: true))
                    {
                        int applied = GpuController.SetDisplayRefreshRateExact(target);
                        if (applied > 0)
                            AppProfileService.NotifyManualRefreshRateSelected(applied);
                        SyncAllRefreshUi();
                        if (_lblTelemetry is not null) _lblTelemetry.Text = BuildCompactTelemetryText();
                        _notify(L.T($"Частота экрана: {applied} Гц.", $"Refresh rate: {applied} Hz.", $"刷新率：{applied} Hz。"));
                    }
                };
                dispHzBtns.Add((target, b));
                hzFlow.Controls.Add(b);
            }
            displayControls.Add(hzFlow);

            if (drrSupported)
            {
                var cbDrr = new CheckBox
                {
                    Text = L.T("Автогерцовка Windows (DRR)", "Windows Dynamic Refresh Rate (DRR)", "Windows 动态刷新率 (DRR)"),
                    Checked = GpuController.IsDynamicRefreshRateEnabled(),
                    AutoSize = true,
                    Margin = ThemePalette.ScalePadding(this, 0, 0, 0, 6)
                };
                Tip(cbDrr, L.T(
                    "Встроенная динамическая частота Windows 11: держит минимум в простое и автоматически повышает при прокрутке.",
                    "Native Windows 11 Dynamic Refresh Rate: stays low at idle and boosts automatically while scrolling.",
                    "Windows 11 原生动态刷新率：静止时保持低刷省电，滚动时自动升频。"));
                cbDrr.Click += (_, _) =>
                {
                    bool target = cbDrr.Checked;
                    if (!GpuController.SetDynamicRefreshRate(target))
                    {
                        cbDrr.Checked = !target;
                        _notify(L.T("Не удалось переключить DRR.", "Could not switch DRR.", "无法切换动态刷新率。"));
                        return;
                    }
                    SyncAllRefreshUi();
                    if (_lblTelemetry is not null) _lblTelemetry.Text = BuildCompactTelemetryText();
                    _notify(target
                        ? L.T("Динамическая герцовка (DRR) включена.", "Dynamic Refresh Rate (DRR) enabled.", "动态刷新率 (DRR) 已开启。")
                        : L.T("Динамическая герцовка (DRR) отключена.", "Dynamic Refresh Rate (DRR) disabled.", "动态刷新率 (DRR) 已关闭。"));
                };
                displayControls.Add(cbDrr);
            }
        }

        if (GpuController.IsAdaptiveBrightnessSupported())
        {
            var cbAlsBright = new CheckBox
            {
                Text = L.T("Автояркость экрана (датчик света ALS)", "Adaptive Brightness (ambient light sensor)", "屏幕自适应亮度（环境光传感器）"),
                Checked = GpuController.GetAdaptiveBrightnessEnabled() == true,
                AutoSize = true,
                Margin = ThemePalette.ScalePadding(this, 0, 0, 0, 6)
            };
            Tip(cbAlsBright, L.T(
                "Штатная адаптивная яркость Windows по встроенному датчику освещённости (автоматически подстраивает подсветку экрана под комнату).",
                "Windows adaptive brightness using the built-in ambient light sensor (automatically adjusts screen luminance to room light).",
                "利用内置环境光传感器自动调节屏幕亮度。"));
            cbAlsBright.Click += (_, _) =>
            {
                bool target = cbAlsBright.Checked;
                using (SuppressAutoCloseScope(postGraceMs: 400, restoreFocusOnExit: true))
                {
                    if (!GpuController.SetAdaptiveBrightnessEnabled(target, applyToAc: true, applyToDc: true))
                    {
                        cbAlsBright.Checked = !target;
                        _notify(L.T("Не удалось изменить автояркость.", "Failed to toggle adaptive brightness.", "无法切换自适应亮度。"));
                        return;
                    }
                }
                _notify(target
                    ? L.T("Автояркость экрана (ALS) включена.", "Adaptive Brightness (ALS) enabled.", "屏幕自适应亮度 (ALS) 已开启。")
                    : L.T("Автояркость экрана (ALS) отключена.", "Adaptive Brightness (ALS) disabled.", "屏幕自适应亮度 (ALS) 已关闭。"));
            };
            displayControls.Add(cbAlsBright);
        }

        var dispExtra = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, WrapContents = true, AutoSize = true };
        var bEye = new Button { Text = L.T("Защита глаз", "Eye care", "护眼模式"), AutoSize = true, Padding = ThemePalette.ScalePadding(this, 8, 3, 8, 3), Margin = ThemePalette.ScalePadding(this, 0, 0, 5, 2) };
        Tip(bEye, L.T("Циклически переключает цветовой фильтр экрана: Обычный → Защита глаз → Электронная книга.", "Cycles screen color filter: Normal → Eye care → E-book.", "循环切换屏幕滤镜：标准 → 护眼 → 电子书。"));
        bEye.Click += (_, _) =>
        {
            using (SuppressAutoCloseScope(postGraceMs: 400, restoreFocusOnExit: true))
                GpuController.CycleDisplayComfortMode();
        };
        var bBlack = new Button { Text = L.T("Чёрная шторка", "Blackout screen", "黑屏遮罩"), AutoSize = true, Padding = ThemePalette.ScalePadding(this, 8, 3, 8, 3), Margin = new Padding(0, 0, 0, 2) };
        Tip(bBlack, L.T("Мгновенно гасит экран (0% яркости + чёрный фон), не усыпляя ноутбук — удобно для загрузок, музыки или удалёнки. Нажмите любую клавишу или кликните мышью для возврата.", "Instantly dims screen to 0% with a black overlay without sleeping — ideal for downloads, audio, or remote sessions. Press any key or click to restore.", "立即将屏幕亮度降至 0% 并覆盖黑屏遮罩而不休眠，适合下载、音乐或远程；按任意键或点击恢复。"));
        bBlack.Click += (_, _) => CloseAndRun(CustomHotkeyManager.TriggerBuiltInScreenOff);
        dispExtra.Controls.Add(bEye);
        if (Screen.AllScreens.Length >= 2 || InternalDisplayController.IsExternalOnlyActive)
        {
            var bBuiltin = new Button { Text = L.T("Только внешний экран", "External display only", "仅外接显示器"), Tag = InternalDisplayController.IsExternalOnlyActive ? "primary" : null, AutoSize = true, Padding = ThemePalette.ScalePadding(this, 8, 3, 8, 3), Margin = ThemePalette.ScalePadding(this, 0, 0, 5, 2) };
            Tip(bBuiltin, L.T("Полностью отключает встроенную матрицу ноутбука на уровне Windows при подключённом внешнем или виртуальном мониторе. Повторное нажатие включает экран обратно.", "Disables the built-in laptop panel in Windows while using an external or virtual monitor. Click again to re-enable.", "连接外接或虚拟显示器时在 Windows 层彻底关闭笔记本内置屏幕，再次点击恢复。"));
            bBuiltin.Click += (_, _) =>
            {
                InternalDisplayController.ToggleBuiltInDisplay(_notify);
                RefreshButtonGroup(new[] { bBuiltin }, InternalDisplayController.IsExternalOnlyActive ? bBuiltin : null);
            };
            dispExtra.Controls.Add(bBuiltin);
        }
        dispExtra.Controls.Add(bBlack);
        displayControls.Add(dispExtra);

        var shadowRow = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, WrapContents = true, AutoSize = true, Margin = ThemePalette.ScalePadding(this, 0, 4, 0, 0) };
        shadowRow.Controls.Add(new Label { Text = L.T("Тени (шутеры):", "Shadow boost:", "暗部提亮："), AutoSize = true, Margin = ThemePalette.ScalePadding(this, 0, 4, 6, 0) });
        var shadowBtns = new List<Button>();
        void AddShadowBtn(string text, ShadowBoostLevel lvl)
        {
            var sbBtn = new Button
            {
                Text = text,
                Tag = DisplayShadowBoostController.CurrentLevel == lvl ? "primary" : null,
                Font = ThemePalette.SmallFont,
                AutoSize = true,
                Padding = ThemePalette.ScalePadding(this, 8, 2, 8, 2),
                Margin = ThemePalette.ScalePadding(this, 0, 0, 4, 2)
            };
            Tip(sbBtn, L.T(
                "Высветляет тёмные места на встроенном экране ноутбука (работает на Intel и AMD, любой матрице; идеально для тёмных онлайн-шутеров; сбрасывается при выходе).",
                "Lifts dark shadows on the built-in laptop display (works on Intel & AMD and any panel; great for dark online shooters; resets on exit).",
                "针对笔记本内置屏幕提亮暗处阴影（兼容 Intel 与 AMD 及各类面板；适合暗黑环境射击游戏；退出自动恢复）。"));
            sbBtn.Click += (_, _) =>
            {
                using (SuppressAutoCloseScope(postGraceMs: 400, restoreFocusOnExit: true))
                {
                    if (DisplayShadowBoostController.Apply(lvl, _notify))
                        RefreshButtonGroup(shadowBtns, sbBtn);
                }
            };
            shadowBtns.Add(sbBtn);
            shadowRow.Controls.Add(sbBtn);
        }
        AddShadowBtn(L.T("Выкл", "Off", "关"), ShadowBoostLevel.Off);
        AddShadowBtn(L.T("Мягко", "Soft", "柔和"), ShadowBoostLevel.Soft);
        AddShadowBtn(L.T("Сильно", "Strong", "强力"), ShadowBoostLevel.Strong);
        displayControls.Add(shadowRow);

        stack.Controls.Add(MakeCard(L.T("Экран и частота обновления", "Display & Refresh Rate", "屏幕与刷新率"), [.. displayControls]));

        // 2. Цветовые профили экрана (ICC)
        int dispInnerW = GetCardInnerWidth();
        var (panelActive, panelLabel) = ExtendedTools.DisplayColorManager.GetMenuState();
        bool hasBuiltInPresets = ExtendedTools.DisplayColorManager.SupportsBuiltInPresets();
        bool canCustomProfiles = ExtendedTools.DisplayColorManager.CanApplyCustomProfiles();
        var lblColorPipeline = new Label
        {
            Text = panelLabel,
            Tag = panelActive ? "muted" : "accent",
            Font = ThemePalette.SmallFont,
            AutoSize = true,
            MaximumSize = new Size(dispInnerW, 0),
            Margin = ThemePalette.ScalePadding(this, 0, 0, 0, 6)
        };

        var colorFlow = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, WrapContents = true, AutoSize = true, Margin = ThemePalette.ScalePadding(this, 0, 0, 0, 6) };
        var colorBtns = new List<Button>();
        void RebuildColorButtons()
        {
            if (IsDisposed || Disposing || colorFlow.IsDisposed)
                return;
            colorFlow.SuspendLayout();
            try
            {
                var oldColorControls = colorFlow.Controls.Cast<Control>().ToArray();
                colorFlow.Controls.Clear();
                foreach (var oldCtrl in oldColorControls)
                    oldCtrl.Dispose();
                colorBtns.Clear();

                var curPreset = ExtendedTools.DisplayColorManager.CurrentPreset;
                string? curCustom = ExtendedTools.DisplayColorManager.CurrentCustomProfile;
                bool noCustom = string.IsNullOrEmpty(curCustom);

                void AddColor(string text, ExtendedTools.DisplayColorPreset p, string tip)
                {
                    var b = new Button { Text = text, Enabled = panelActive, Tag = noCustom && curPreset == p ? "primary" : null, AutoSize = true, Padding = ThemePalette.ScalePadding(this, 9, 3, 9, 3), Margin = ThemePalette.ScalePadding(this, 0, 0, 5, 2) };
                    Tip(b, tip);
                    b.Click += (_, _) =>
                    {
                        using (SuppressAutoCloseScope(postGraceMs: 400, restoreFocusOnExit: true))
                        {
                            ExtendedTools.DisplayColorManager.Apply(p);
                            RebuildColorButtons();
                        }
                    };
                    colorBtns.Add(b);
                    colorFlow.Controls.Add(b);
                }

                if (hasBuiltInPresets)
                {
                    AddColor("Native", ExtendedTools.DisplayColorPreset.Native, L.T("Полный родной цветовой охват матрицы без урезания.", "Full native display color gamut without clamping.", "屏幕原生完整色域。"));
                    AddColor("sRGB", ExtendedTools.DisplayColorPreset.Srgb, L.T("Точные естественные цвета для браузера, офиса и стандартного контента.", "Accurate natural sRGB colors for web, office, and SDR content.", "适合网页、办公与日常 SDR 内容的精准 sRGB 色彩。"));
                    AddColor("DCI-P3", ExtendedTools.DisplayColorPreset.DciP3, L.T("Кинематографический расширенный охват для фильмов, фото и HDR-контента.", "Wide cinema P3 color gamut for movies, photos, and wide-color work.", "广色域电影与图片编辑模式。"));
                    if (ExtendedTools.DisplayColorManager.IsBuiltInPanelDetected())
                    {
                        var bNb = new Button { Text = "Notebookcheck", Enabled = panelActive, Tag = string.Equals(curCustom, "notebookcheck.icm", StringComparison.OrdinalIgnoreCase) ? "primary" : null, AutoSize = true, Padding = ThemePalette.ScalePadding(this, 9, 3, 9, 3), Margin = ThemePalette.ScalePadding(this, 0, 0, 5, 2) };
                        Tip(bNb, L.T("Заводской/измеренный профиль калибровки Notebookcheck для встроенной OLED/IPS-матрицы.", "Measured Notebookcheck calibration ICC profile for the built-in display.", "针对内置屏幕的 Notebookcheck 实测校色 ICC 配置文件。"));
                        bNb.Click += (_, _) =>
                        {
                            using (SuppressAutoCloseScope(postGraceMs: 400, restoreFocusOnExit: true))
                            {
                                ExtendedTools.DisplayColorManager.ApplyCustomProfile("notebookcheck.icm", isEmbedded: true);
                                RebuildColorButtons();
                            }
                        };
                        colorBtns.Add(bNb);
                        colorFlow.Controls.Add(bNb);
                    }
                }

                var allUserProfiles = canCustomProfiles
                    ? ExtendedTools.DisplayColorManager.GetUserProfiles()
                    : [];
                var orderedUserProfiles = allUserProfiles
                    .OrderByDescending(p => string.Equals(p, curCustom, StringComparison.OrdinalIgnoreCase))
                    .ToList();
                const int maxVisibleUserProfilesOnDeck = 2;
                var visibleUserProfiles = orderedUserProfiles.Take(maxVisibleUserProfilesOnDeck).ToList();
                int hiddenUserProfiles = Math.Max(0, orderedUserProfiles.Count - visibleUserProfiles.Count);

                foreach (var up in visibleUserProfiles)
                {
                    string profName = up;
                    string shortTitle = Path.GetFileNameWithoutExtension(profName);
                    if (string.IsNullOrWhiteSpace(shortTitle)) shortTitle = profName;
                    var pair = new FlowLayoutPanel
                    {
                        FlowDirection = FlowDirection.LeftToRight,
                        WrapContents = false,
                        AutoSize = true,
                        AutoSizeMode = AutoSizeMode.GrowAndShrink,
                        Margin = ThemePalette.ScalePadding(this, 0, 0, 5, 2)
                    };
                    var bUser = new Button
                    {
                        Text = shortTitle,
                        Enabled = canCustomProfiles,
                        Tag = string.Equals(curCustom, profName, StringComparison.OrdinalIgnoreCase) ? "primary" : null,
                        AutoSize = true,
                        Padding = ThemePalette.ScalePadding(this, 9, 3, 9, 3),
                        Margin = new Padding(0)
                    };
                    if (!hasBuiltInPresets)
                        bUser.Font = ThemePalette.SmallFont;
                    Tip(bUser, L.T($"Пользовательский профиль: {profName}.", $"Custom profile: {profName}.", $"自定义配置文件：{profName}。"));
                    bUser.Click += (_, _) =>
                    {
                        using (SuppressAutoCloseScope(postGraceMs: 400, restoreFocusOnExit: true))
                        {
                            ExtendedTools.DisplayColorManager.ApplyCustomProfile(profName, isEmbedded: false);
                            RebuildColorButtons();
                        }
                    };
                    pair.Controls.Add(bUser);
                    if (!ExtendedTools.DisplayColorManager.IsVisibleAsBuiltInButton(profName))
                    {
                        var bDel = new Button
                        {
                            Text = "×",
                            AutoSize = true,
                            Font = ThemePalette.SmallFont,
                            Padding = ThemePalette.ScalePadding(this, 4, 3, 4, 3),
                            Margin = ThemePalette.ScalePadding(this, 1, 0, 0, 0)
                        };
                        Tip(bDel, L.T($"Удалить профиль {profName} из списка", $"Remove profile {profName} from list", $"从列表中移除 {profName}"));
                        bDel.Click += (_, _) =>
                        {
                            DialogResult confirm = DialogResult.No;
                            RunModalChild(() => confirm = ShowOwnedMessageBox(
                                L.T($"Удалить пользовательский профиль «{profName}» из списка?",
                                    $"Remove custom profile \"{profName}\" from the list?",
                                    $"确定从列表中移除自定义配置文件“{profName}”吗？"),
                                "MagicTray",
                                MessageBoxButtons.YesNo,
                                MessageBoxIcon.Question));
                            if (confirm == DialogResult.Yes)
                            {
                                ExtendedTools.DisplayColorManager.RemoveUserProfile(profName);
                                RebuildColorButtons();
                            }
                        };
                        pair.Controls.Add(bDel);
                    }
                    colorBtns.Add(bUser);
                    colorFlow.Controls.Add(pair);
                }

                if (hiddenUserProfiles > 0)
                {
                    var bMore = new Button
                    {
                        Text = L.T($"Ещё ({hiddenUserProfiles})…", $"More ({hiddenUserProfiles})...", $"更多 ({hiddenUserProfiles})..."),
                        Font = ThemePalette.SmallFont,
                        AutoSize = true,
                        Padding = ThemePalette.ScalePadding(this, 8, 3, 8, 3),
                        Margin = ThemePalette.ScalePadding(this, 0, 0, 5, 2)
                    };
                    Tip(bMore, L.T("Открыть полный список пользовательских профилей в «Подробнее…».", "Open full list of custom profiles in Display Hub.", "在详情窗口查看全部自定义配置文件。"));
                    bMore.Click += (_, _) =>
                    {
                        RunModalChild(() => HubDialogs.ShowDisplayHub(_notify), hideWhileOpen: true);
                        if (!IsDisposed && !Disposing)
                            RebuildColorButtons();
                    };
                    colorFlow.Controls.Add(bMore);
                }

                ThemePalette.Apply(colorFlow);
                colorFlow.Visible = colorFlow.Controls.Count > 0;
            }
            finally
            {
                colorFlow.ResumeLayout(true);
            }
        }
        RebuildColorButtons();

        var colorActionsFlow = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, WrapContents = true, AutoSize = true };
        var btnAddCustomIcc = new Button { Text = L.T("+ Свой профиль (.icc)…", "+ Custom (.icc)...", "+ 自定义配置..."), Enabled = canCustomProfiles, Font = ThemePalette.SmallFont, AutoSize = true, Padding = ThemePalette.ScalePadding(this, 8, 2, 8, 2), Margin = ThemePalette.ScalePadding(this, 0, 0, 5, 2) };
        Tip(btnAddCustomIcc, canCustomProfiles
            ? L.T("Добавить собственный файл цветового профиля (.icc / .icm) для этой матрицы.", "Add your own .icc / .icm display color profile for this panel.", "为当前面板添加自定义 .icc / .icm 色彩配置文件。")
            : L.T("Недоступно: встроенный экран отключён или активен Windows HDR.", "Unavailable: built-in display is off or Windows HDR is active.", "暂不可用：内置屏幕已关闭或已开启 Windows HDR。"));
        btnAddCustomIcc.Click += (_, _) =>
        {
            RunModalChild(() => ExtendedTools.DisplayColorManager.AddCustomProfileInteractive(this), hideWhileOpen: false);
            if (!IsDisposed && !Disposing)
                RebuildColorButtons();
        };
        var btnGenIcc = new Button { Text = L.T("Базовые (EDID)…", "Base (EDID)...", "基础 (EDID)..."), Font = ThemePalette.SmallFont, AutoSize = true, Padding = ThemePalette.ScalePadding(this, 8, 2, 8, 2), Margin = ThemePalette.ScalePadding(this, 0, 0, 5, 2) };
        Tip(btnGenIcc, L.T("Генерирует и устанавливает стандартные ICC-профили (EDID Native / sRGB / P3) в систему Windows.", "Generates and installs standard Windows ICC color profiles (EDID Native / sRGB / P3).", "生成并向 Windows 安装基础 ICC 色彩配置。"));
        btnGenIcc.Click += (_, _) => RunModalChild(HonorColorProfileInstaller.RunInteractive, hideWhileOpen: true);
        var btnDispHub = new Button { Text = L.T("Подробнее…", "More...", "更多..."), Font = ThemePalette.SmallFont, AutoSize = true, Padding = ThemePalette.ScalePadding(this, 8, 2, 8, 2), Margin = new Padding(0, 0, 0, 2) };
        Tip(btnDispHub, L.T("Открыть окно подробного управления цветовыми профилями и встроенным экраном.", "Open detailed display & ICC color profile hub.", "打开屏幕与色彩管理详情窗口。"));
        btnDispHub.Click += (_, _) =>
        {
            RunModalChild(() => HubDialogs.ShowDisplayHub(_notify), hideWhileOpen: true);
            if (!IsDisposed && !Disposing)
                RebuildColorButtons();
        };
        colorActionsFlow.Controls.AddRange([btnAddCustomIcc, btnGenIcc, btnDispHub]);

        var lblColorHint = new Label
        {
            Text = L.T(
                "Профили работают в приложениях с управлением цветом и Windows 11 ACM (при выключенном HDR). На экранах с охватом sRGB разница между sRGB и P3 может быть незаметна.",
                "ICC profiles apply in color-managed apps and Windows 11 ACM (when HDR is off). On sRGB panels, sRGB vs P3 may look identical.",
                "ICC 配置适用于支持色彩管理的应用及关闭 HDR 时的 Windows 11 ACM；在 sRGB 屏幕上 sRGB 与 P3 可能无明显差异。"),
            Font = ThemePalette.SmallFont,
            Tag = "muted",
            AutoSize = true,
            MaximumSize = new Size(GetCardInnerWidth(), 0),
            Margin = ThemePalette.ScalePadding(this, 0, 4, 0, 0)
        };

        stack.Controls.Add(MakeCard(L.T("Цветовые профили экрана (ICC)", "Display Color Profiles (ICC)", "屏幕色彩配置 (ICC)"), lblColorPipeline, colorFlow, colorActionsFlow, lblColorHint));

        // 3. Параметры дисплея Windows
        var winDispFlow = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, WrapContents = true, AutoSize = true };
        void AddWinDispUri(string text, string uri, string tip)
        {
            var b = new Button { Text = text, Font = ThemePalette.SmallFont, AutoSize = true, Padding = ThemePalette.ScalePadding(this, 8, 3, 8, 3), Margin = ThemePalette.ScalePadding(this, 0, 0, 5, 2) };
            Tip(b, tip);
            b.Click += (_, _) => { try { using var _ = Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true }); } catch { } };
            winDispFlow.Controls.Add(b);
        }
        AddWinDispUri(L.T("Ночной свет", "Night light", "夜间模式"), "ms-settings:nightlight", L.T("Настроить тёплую цветовую температуру экрана Windows.", "Configure Windows Night Light warm tint.", "设置 Windows 夜间护眼暖色温。"));
        AddWinDispUri("HDR", "ms-settings:display-advancedgraphics", L.T("Включить/отключить HDR и настроить яркость SDR-контента.", "Toggle HDR and adjust SDR content brightness.", "开启/关闭 HDR 并调整 SDR 内容亮度。"));
        AddWinDispUri(L.T("Параметры дисплея", "Display settings", "显示设置"), "ms-settings:display", L.T("Масштаб, разрешение, расположение нескольких мониторов и ориентация экрана.", "Scale, resolution, multi-monitor layout, and orientation.", "调整缩放、分辨率与多显示器布局。"));
        AddWinDispUri(L.T("Управление цветом", "Color management", "颜色管理"), "ms-settings:display-advanced", L.T("Автоматическое управление цветом Windows (ACM) и цветовые профили мониторов.", "Windows Auto Color Management (ACM) and monitor color settings.", "Windows 自动颜色管理 (ACM) 与高级显示器设置。"));
        stack.Controls.Add(MakeCard(L.T("Параметры дисплея Windows", "Windows Display Settings", "Windows 显示设置"), winDispFlow));

        // 4. Скриншоты и захват экрана
        var capControls = new List<Control>();
        var cbPrtSc = new CheckBox
        {
            Text = L.T("PrintScreen открывает «Ножницы» (без галочки — в буфер обмена)", "PrintScreen opens Snipping Tool (unchecked = clipboard)", "PrintScreen 打开截图工具（未勾选 = 剪贴板）"),
            Checked = GpuController.PrintScreenOpensSnippingTool,
            AutoSize = true,
            Margin = ThemePalette.ScalePadding(this, 0, 0, 0, 5)
        };
        Tip(cbPrtSc, L.T("Управляет стандартной клавишей PrtSc в Windows.", "Configures how Windows handles the PrintScreen key.", "设置 Windows 中 PrintScreen 按键的默认行为。"));
        cbPrtSc.CheckedChanged += (_, _) =>
        {
            GpuController.PrintScreenOpensSnippingTool = cbPrtSc.Checked;
            _notify(cbPrtSc.Checked
                ? L.T("Клавиша PrintScreen: «Ножницы».", "PrintScreen: Snipping Tool.", "PrintScreen：截图工具。")
                : L.T("Клавиша PrintScreen: снимок в буфер.", "PrintScreen: copy to clipboard.", "PrintScreen：直接复制到剪贴板。"));
        };
        capControls.Add(cbPrtSc);

        var cbCircleAllMonitors = new CheckBox
        {
            Text = L.T(
                "Обведи и найди: захватывать сразу все мониторы",
                "Circle to Search: capture all monitors at once",
                "画圈搜索：同时截取所有显示器"),
            Checked = HardwareSettings.CircleSearchAllMonitors,
            AutoSize = true,
            MaximumSize = new Size(GetCardInnerWidth(), 0),
            Margin = ThemePalette.ScalePadding(this, 0, 0, 0, 6)
        };
        Tip(cbCircleAllMonitors, L.T(
            "Выкл (по умолчанию): «Обведи и найди» замораживает только тот экран, где находится курсор.\nВкл: захватывает одновременно все подключённые мониторы в их родном масштабе DPI.",
            "Off (default): Circle to Search freezes only the monitor under the cursor.\nOn: captures all connected monitors simultaneously at each screen's native DPI.",
            "关闭（默认）：画圈搜索仅冻结鼠标所在显示器。\n开启：同时冻结所有已连接显示器（各自保持原生 DPI 清晰度）。"));
        cbCircleAllMonitors.CheckedChanged += (_, _) =>
        {
            HardwareSettings.CircleSearchAllMonitors = cbCircleAllMonitors.Checked;
        };
        capControls.Add(cbCircleAllMonitors);

        var capFlow = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, WrapContents = true, AutoSize = true };
        var btnSnip = new Button { Text = L.T("✂ Ножницы Windows", "✂ Snipping Tool", "✂ 截图工具"), Font = ThemePalette.SmallFont, AutoSize = true, Padding = ThemePalette.ScalePadding(this, 8, 3, 8, 3), Margin = ThemePalette.ScalePadding(this, 0, 0, 5, 2) };
        Tip(btnSnip, L.T("Выделить область экрана стандартными «Ножницами» Windows.", "Capture a screen region using Windows Snipping Tool.", "使用 Windows 截图工具截取区域。"));
        btnSnip.Click += (_, _) => CloseAndRun(() => { try { using var _ = Process.Start(new ProcessStartInfo("ms-screenclip:") { UseShellExecute = true }); } catch { } });
        var btnOcr = new Button { Text = $"🎯 {L.T("Обведи и найди (OCR)", "Circle to Search (OCR)", "画圈搜索 (OCR)")}", Font = ThemePalette.SmallFont, AutoSize = true, Padding = ThemePalette.ScalePadding(this, 8, 3, 8, 3), Margin = ThemePalette.ScalePadding(this, 0, 0, 5, 2) };
        Tip(btnOcr, L.T("Выделить область на экране для мгновенного распознавания текста (OCR), перевода или поиска.", "Select any screen area to OCR text, translate, or search online.", "框选屏幕区域以识别文字、翻译或网页搜索。"));
        btnOcr.Click += (_, _) => CloseAndRun(() => _circleSearch.LaunchOverlay(_notify));
        var btnShotFolder = new Button { Text = L.T("📁 Папка скриншотов ▾", "📁 Screenshots folder ▾", "📁 截图目录 ▾"), Font = ThemePalette.SmallFont, AutoSize = true, Padding = ThemePalette.ScalePadding(this, 8, 3, 8, 3), Margin = new Padding(0, 0, 0, 2) };
        void UpdateShotFolderTip()
        {
            Tip(btnShotFolder, L.T($"Текущая папка сохранения «Обведи и найди»: {CircleToSearchService.GetDefaultScreenshotsDirectory()}\nНажмите, чтобы открыть её в Проводнике или выбрать другую папку.", $"Current save folder for Circle to Search: {CircleToSearchService.GetDefaultScreenshotsDirectory()}\nClick to open in Explorer or choose another folder.", $"当前画圈搜索截图保存位置：{CircleToSearchService.GetDefaultScreenshotsDirectory()}\n点击在资源管理器中打开或更改保存目录。"));
        }
        UpdateShotFolderTip();
        btnShotFolder.Click += (_, _) =>
        {
            using var menu = new NativePopupMenu();
            menu.AddItem(
                L.T("📂 Открыть в Проводнике", "📂 Open in Explorer", "📂 在资源管理器中打开"),
                () => CloseAndRun(() => CircleToSearchService.OpenScreenshotsFolderInExplorer(_notify), onlyIfUnpinned: true));
            menu.AddItem(
                L.T("⚙ Выбрать другую папку…", "⚙ Choose another folder...", "⚙ 选择其他文件夹..."),
                () => RunModalChild(() =>
                {
                    if (CircleToSearchService.ShowScreenshotsFolderPicker(SafeModalOwner) is { } picked)
                    {
                        if (!IsDisposed && !Disposing)
                            UpdateShotFolderTip();
                        _notify(L.T($"Папка скриншотов: {picked}", $"Screenshots folder: {picked}", $"截图目录：{picked}"));
                    }
                }, hideWhileOpen: false));
            if (!string.IsNullOrWhiteSpace(HardwareSettings.CircleSearchScreenshotsDirectory))
            {
                menu.AddSeparator();
                menu.AddItem(
                    L.T("↺ Сбросить на папку Windows по умолчанию", "↺ Reset to Windows default folder", "↺ 恢复 Windows 默认目录"),
                    () =>
                    {
                        HardwareSettings.CircleSearchScreenshotsDirectory = string.Empty;
                        UpdateShotFolderTip();
                        _notify(L.T($"Папка скриншотов: {CircleToSearchService.GetDefaultScreenshotsDirectory()}", $"Screenshots folder: {CircleToSearchService.GetDefaultScreenshotsDirectory()}", $"截图目录：{CircleToSearchService.GetDefaultScreenshotsDirectory()}"));
                    });
            }

            if (IsDisposed || Disposing || !IsHandleCreated)
                return;
            int cmdId;
            using (SuppressAutoCloseScope(postGraceMs: 350, restoreFocusOnExit: true))
                cmdId = menu.Show(Handle);
            menu.GetCallback(cmdId)?.Invoke();
        };
        capFlow.Controls.AddRange([btnSnip, btnOcr, btnShotFolder]);
        capControls.Add(capFlow);
        stack.Controls.Add(MakeCard(L.T("Скриншоты и захват экрана", "Screenshots & Screen Capture", "截图与屏幕识别"), [.. capControls]));
    }

    // =========================================================================
    // Вкладка 5: «Хоткеи» (обзор и настройка всех комбинаций)
    // =========================================================================
    private void PopulateHotkeysTab(FlowLayoutPanel stack, HardwareProfile hw)
    {
        int cardInnerW = GetCardInnerWidth();
        int nameColW = ThemePalette.Scale(this, 195);
        int editBtnW = ThemePalette.Scale(this, 96);

        // 1. Основные хоткеи MagicTray
        var coreTable = new TableLayoutPanel
        {
            ColumnCount = 3,
            RowCount = 2,
            AutoSize = true,
            Margin = ThemePalette.ScalePadding(this, 0, 0, 0, 4)
        };
        coreTable.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, nameColW));
        coreTable.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, Math.Max(80, cardInnerW - nameColW - editBtnW - ThemePalette.Scale(this, 8))));
        coreTable.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, editBtnW));

        var lblClipKey = new Label { Font = ThemePalette.BoldFont, AutoSize = true, Anchor = AnchorStyles.Left };
        var lblCircleKey = new Label { Font = ThemePalette.BoldFont, AutoSize = true, Anchor = AnchorStyles.Left };

        void AddCoreRow(int row, string title, Label valueLbl, Action onEdit, string tip)
        {
            coreTable.RowStyles.Add(new RowStyle(SizeType.Absolute, ThemePalette.Scale(this, 30)));
            coreTable.Controls.Add(new Label { Text = title, AutoSize = true, Anchor = AnchorStyles.Left }, 0, row);
            coreTable.Controls.Add(valueLbl, 1, row);
            var btn = new Button
            {
                Text = L.T("Изменить…", "Edit...", "修改..."),
                Font = ThemePalette.SmallFont,
                Dock = DockStyle.Fill,
                Margin = ThemePalette.ScalePadding(this, 4, 2, 0, 2)
            };
            Tip(btn, tip);
            btn.Click += (_, _) => onEdit();
            coreTable.Controls.Add(btn, 2, row);
        }

        AddCoreRow(0, "📋 " + L.T("История буфера обмена", "Clipboard History", "剪贴板历史"), lblClipKey, () =>
        {
            RunModalChild(() => _clipboard.ShowHotkeyPickerDialog(SafeModalOwner));
            if (!IsDisposed && !Disposing) _syncHotkeysTabUi?.Invoke();
        }, L.T("Сменить глобальную комбинацию открытия встроенной истории буфера обмена.", "Change global shortcut for Windows Clipboard History.", "更改呼出剪贴板历史的全局快捷键。"));
        AddCoreRow(1, "🎯 " + L.T("Обведи и найди (OCR)", "Circle to Search (OCR)", "画圈搜索 (OCR)"), lblCircleKey, () =>
        {
            RunModalChild(() => _circleSearch.ShowHotkeyPickerDialog(SafeModalOwner));
            if (!IsDisposed && !Disposing) _syncHotkeysTabUi?.Invoke();
        }, L.T("Сменить глобальную комбинацию выделения области экрана для распознавания текста и поиска.", "Change global shortcut for screen OCR capture & search.", "更改画圈搜索的全局快捷键。"));

        var lblDeckKeysHint = new Label
        {
            Text = L.T(
                "Навигация в пульте: Ctrl+1…6 (вкладки), Esc (закрыть).",
                "Control Deck shortcuts: Ctrl+1…6 (tabs), Esc (close).",
                "控制台快捷键：Ctrl+1…6（切换页），Esc（关闭）。"),
            Font = ThemePalette.SmallFont,
            Tag = "muted",
            AutoSize = true,
            MaximumSize = new Size(cardInnerW, 0),
            Margin = ThemePalette.ScalePadding(this, 0, 4, 0, 0)
        };
        stack.Controls.Add(MakeCard(
            L.T("Основные хоткеи MagicTray", "Core MagicTray Hotkeys", "MagicTray 核心快捷键"),
            coreTable,
            lblDeckKeysHint));

        CheckBox? BuildHardCameraPnpCheckbox(bool honorFnContext)
        {
            if (!CameraMuteController.TryGetCameraPnpDisabledState().HasValue)
                return null;

            var cbHardCameraPnp = new CheckBox
            {
                Text = honorFnContext
                    ? L.T("Жёсткое отключение камеры по F8 (в системе)", "Hard camera disable on F8 (hardware)", "按 F8 硬件级禁用摄像头")
                    : L.T("Жёсткое отключение камеры (в системе)", "Hard camera disable (hardware)", "硬件级禁用摄像头"),
                Checked = CameraMuteController.ShouldUseHardPnpDisable(),
                AutoSize = true,
                Margin = ThemePalette.ScalePadding(this, 0, honorFnContext ? 0 : 6, 0, 6)
            };
            Tip(cbHardCameraPnp, L.T(
                "• Выкл (по умолчанию, мягкий режим): автоматически выбирает рабочий мягкий способ (чёрный кадр драйвера HONOR / HUAWEI или системную приватность Windows, если драйвер пропускает модель), не отключая само устройство — активные звонки и приложения не зависают и не вылетают.\n" +
                "• Вкл (жёсткий режим): полностью отключает устройство камеры в Windows — крайний вариант только на случай, если нужна полная аппаратная блокировка (активные звонки могут зависнуть или закрыться).",
                "• Off (default, soft mode): automatically uses a working soft mute (HONOR / HUAWEI driver black frame or Windows camera privacy whenever the driver skips a model), keeping the hardware device connected so calls never freeze or crash.\n" +
                "• On (hardware mode): disables the camera hardware device in Windows — last-resort option only if you explicitly want hardware-level disconnect (active calls may freeze or close).",
                "• 关闭（默认，柔和模式）：自动选择可用的柔和拦截方式（HONOR / HUAWEI 驱动黑屏，或当驱动跳过当前机型时自动改用 Windows 隐私拦截），不断开硬件设备，避免通话或软件崩溃。\n" +
                "• 开启（硬件级）：在 Windows 系统层硬件禁用摄像头 — 仅在需要彻底断开硬件设备时作为兜底选择（通话中可能导致画面定格或软件闪退）。"));
            cbHardCameraPnp.Click += async (_, _) =>
            {
                bool enableHard = cbHardCameraPnp.Checked;
                if (enableHard)
                {
                    var confirm = DialogResult.No;
                    RunModalChild(() =>
                    {
                        confirm = ShowOwnedMessageBox(
                            L.T(
                                "⚠ Включить жёсткое отключение камеры вручную?\n\n" +
                                "При выключении камеры устройство будет полностью отключаться в Windows (а не только закрашиваться драйвером/приватностью). " +
                                "Если камера в этот момент используется браузером, Telegram или мессенджером, видеопоток зависнет или программа может закрыться с ошибкой.\n\n" +
                                "Включайте этот режим только если мягкий режим не перекрывает картинку в нужной вам программе.",
                                "⚠ Manually enable hard camera disable?\n\n" +
                                "Muting will fully disable the camera device in Windows instead of using soft driver/privacy mute. " +
                                "If a browser or video call app is currently using the camera, video will freeze or the app may crash.\n\n" +
                                "Enable this only if soft mode fails to blank your camera in specific apps.",
                                "⚠ 手动开启硬件级摄像头禁用？\n\n" +
                                "关闭摄像头时将直接在 Windows 中禁用摄像头硬件设备。若此时浏览器或视频通话正在使用摄像头，可能导致画面卡死或程序崩溃。\n\n" +
                                "仅在柔和模式对特定软件无效时开启。"),
                            "MagicTray",
                            MessageBoxButtons.YesNo,
                            MessageBoxIcon.Warning);
                    });
                    if (IsDisposed || Disposing) return;
                    if (confirm != DialogResult.Yes)
                    {
                        if (!cbHardCameraPnp.IsDisposed) cbHardCameraPnp.Checked = false;
                        return;
                    }
                }

                HardwareSettings.CameraHardPnpDisable = enableHard;
                if (!enableHard && CameraMuteController.TryGetCameraPnpDisabledState() == true)
                {
                    // Если пользователь отключил жёсткий PnP-режим, а камера сейчас отключена в PnP — сразу вернём её.
                    try
                    {
                        _ = await PrivilegedHardware.TryRunCameraPnpTaskAsync(false, Elevation.UnlessDeclined);
                    }
                    catch (Exception ex)
                    {
                        AppLog.Error("Could not re-enable camera PnP after switching to soft mode", ex);
                    }
                }
                _notify(enableHard
                    ? L.T("Камера: жёсткое отключение в системе.", "Camera: hard system disable.", "摄像头：已切换为硬件级禁用。")
                    : L.T("Камера: мягкий режим автоопределения.", "Camera: soft auto-detected mode.", "摄像头：已切换为柔和自动模式。"));
                if (IsDisposed || Disposing || _closePending) return;
            };
            return cbHardCameraPnp;
        }

        FlowLayoutPanel? BuildCameraControlRow(bool honorFnContext)
        {
            if (BuildHardCameraPnpCheckbox(honorFnContext) is not { } cbHard)
                return null;

            cbHard.Margin = ThemePalette.ScalePadding(this, 0, 4, 10, 4);
            var camRow = new FlowLayoutPanel
            {
                FlowDirection = FlowDirection.LeftToRight,
                WrapContents = true,
                AutoSize = true,
                MaximumSize = new Size(cardInnerW, 0),
                Margin = ThemePalette.ScalePadding(this, 0, honorFnContext ? 0 : 4, 0, 2)
            };

            var btnTestCamera = new Button
            {
                Text = L.T("Проверить мягкое отключение…", "Test soft mute...", "检测柔和关闭..."),
                Font = ThemePalette.SmallFont,
                AutoSize = true,
                Padding = ThemePalette.ScalePadding(this, 8, 2, 8, 2),
                Margin = ThemePalette.ScalePadding(this, 0, 1, 0, 2)
            };
            Tip(btnTestCamera, L.T(
                "Кратковременно (2–4 сек) открывает камеру локально, проверяет чёрный кадр драйвера, временную подмену имени BIOS и системную приватность Windows, а затем сразу возвращает настройки на место.",
                "Briefly (2–4 s) opens the camera locally to verify driver black frame, temporary BIOS model assist, and Windows Privacy without saving video, then restores all settings.",
                "本地短暂打开摄像头（2–4 秒）依次检测驱动黑屏、临时 BIOS 机型辅助与 Windows 隐私拦截（不保存画面），并自动恢复所有设置。"));
            btnTestCamera.Click += (_, _) => RunModalChild(
                () => CameraSoftMuteSelfTest.ShowInteractiveDialog(null, () => { if (!IsDisposed && !Disposing) _syncHotkeysTabUi?.Invoke(); }),
                hideWhileOpen: true);

            camRow.Controls.Add(cbHard);
            camRow.Controls.Add(btnTestCamera);
            return camRow;
        }

        // 2. Клавиши HONOR / HUAWEI (Fn) — сразу над пользовательскими, чтобы не терялись при длинном списке
        Label? lblF10 = null, lblF11 = null, lblF12 = null, lblCompatNote = null, lblOsdStatus = null;
        Button? btnForceFullControl = null;
        if (hw.HasHonorWmi)
        {
            int fnTagColW = ThemePalette.Scale(this, 78);
            var fnTable = new TableLayoutPanel
            {
                ColumnCount = 3,
                RowCount = 3,
                AutoSize = true,
                Margin = ThemePalette.ScalePadding(this, 0, 0, 0, 6)
            };
            fnTable.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, fnTagColW));
            fnTable.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, Math.Max(80, cardInnerW - fnTagColW - editBtnW - ThemePalette.Scale(this, 8))));
            fnTable.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, editBtnW));

            Label AddFnRow(int row, string keyTag)
            {
                fnTable.RowStyles.Add(new RowStyle(SizeType.Absolute, ThemePalette.Scale(this, 30)));
                fnTable.Controls.Add(new Label { Text = $"Fn + {keyTag}", Font = ThemePalette.BoldFont, AutoSize = true, Anchor = AnchorStyles.Left }, 0, row);
                var valLbl = new Label { AutoSize = true, AutoEllipsis = true, Anchor = AnchorStyles.Left };
                fnTable.Controls.Add(valLbl, 1, row);
                var btn = new Button
                {
                    Text = L.T("Изменить…", "Edit...", "修改..."),
                    Font = ThemePalette.SmallFont,
                    Dock = DockStyle.Fill,
                    Margin = ThemePalette.ScalePadding(this, 4, 2, 0, 2)
                };
                Tip(btn, L.T($"Назначить действие на клавишу Fn + {keyTag} (игровая/быстрая кнопка ноутбука {hw.VendorBrandName}).", $"Bind an action to {hw.VendorBrandName} Fn + {keyTag} key.", $"设置 {hw.VendorBrandName} 笔记本 Fn + {keyTag} 快捷键动作。"));
                btn.Click += (_, _) =>
                {
                    RunModalChild(() => GpuController.ShowFnKeyActionDialog(keyTag), hideWhileOpen: true);
                    if (!IsDisposed && !Disposing)
                        _syncHotkeysTabUi?.Invoke();
                };
                fnTable.Controls.Add(btn, 2, row);
                return valLbl;
            }

            lblF10 = AddFnRow(0, "F10");
            lblF11 = AddFnRow(1, "F11");
            lblF12 = AddFnRow(2, "F12");

            var fnControls = new List<Control> { fnTable };
            if (HardwareSettings.FnLockSupported != false)
            {
                var cbFnLock = new CheckBox
                {
                    Text = L.T("Fn-Lock (приоритет F1–F12 вместо мультимедиа)", "Fn-Lock (standard F1–F12 priority)", "Fn 锁定（标准 F1–F12 功能键优先）"),
                    Checked = HardwareSettings.FnLockEnabled == true,
                    AutoSize = true,
                    Margin = ThemePalette.ScalePadding(this, 0, 2, 0, 6)
                };
                cbFnLock.Click += async (_, _) =>
                {
                    bool target = cbFnLock.Checked;
                    bool applied = false;
                    await HardwareCommand.ApplyAsync(
                        () => PrivilegedHardware.TryRunFnLockTaskAsync(target),
                        "--set-fn-lock",
                        target.ToString(),
                        L.T("Не удалось переключить Fn-Lock.", "Failed to toggle Fn-Lock.", "无法切换 Fn 锁定。"),
                        () =>
                        {
                            applied = true;
                            HardwareSettings.FnLockEnabled = target;
                            ToastPopup.Show(
                                L.T("Fn-Lock", "Fn-Lock", "Fn 锁定"),
                                target
                                    ? L.T("Стандартные клавиши F1–F12.", "Standard F1–F12 keys.", "标准 F1–F12 功能键。")
                                    : L.T("Мультимедиа-клавиши.", "Media keys priority.", "多媒体键优先。"),
                                target ? ToastIconKind.FnLockOn : ToastIconKind.FnLockOff);
                        });
                    if (!IsDisposed && !Disposing && !_closePending && !cbFnLock.IsDisposed && !applied)
                        cbFnLock.Checked = !target;
                };
                fnControls.Add(cbFnLock);
            }

            if (BuildCameraControlRow(honorFnContext: true) is { } camRowHonor)
            {
                fnControls.Add(camRowHonor);
                if (!CameraMuteController.ShouldUseHardPnpDisable()
                    && CameraMuteController.HasMultipinCameraMftDriver()
                    && CameraMuteController.GetActiveCameraMuteMode() == CameraMuteController.CameraMuteMode.WindowsPrivacy)
                {
                    fnControls.Add(new Label
                    {
                        Text = L.T(
                            "Мягкий режим камеры: активна приватность Windows (без отключения устройства). Для чёрного кадра драйвера на этой модели см. «Экспериментальное».",
                            "Soft camera mute: using Windows Privacy automatically (device stays connected). For driver black-frame mode on this model, see Experimental.",
                            "柔和摄像头静音：已自动切换为 Windows 隐私拦截（不断开硬件设备）。如需驱动黑屏模式，请查看“实验性功能”。"),
                        Font = ThemePalette.SmallFont,
                        Tag = "muted",
                        AutoSize = true,
                        MaximumSize = new Size(cardInnerW, 0),
                        Margin = ThemePalette.ScalePadding(this, 0, 0, 0, 4)
                    });
                }
            }

            var lblQuickLaptopHotkeys = new Label
            {
                Text = L.T(
                    "Штатные быстрые команды ноутбука (не переназначаются): Fn+P — мощность • Fn+Пробел — подсветка • Fn+R — частота Гц.",
                    "Built-in laptop shortcuts (firmware): Fn+P — performance • Fn+Space — backlight • Fn+R — refresh rate Hz.",
                    "机身自带快捷键（固件）：Fn+P — 性能模式 • Fn+空格 — 键盘背光 • Fn+R — 刷新率。"),
                Font = ThemePalette.SmallFont,
                Tag = "muted",
                AutoSize = true,
                MaximumSize = new Size(cardInnerW, 0),
                Margin = ThemePalette.ScalePadding(this, 0, 2, 0, 2)
            };
            fnControls.Add(lblQuickLaptopHotkeys);

            lblCompatNote = new Label
            {
                Font = ThemePalette.SmallFont,
                Tag = "accent",
                AutoSize = true,
                MaximumSize = new Size(cardInnerW, 0),
                Margin = ThemePalette.ScalePadding(this, 0, 4, 0, 0)
            };
            fnControls.Add(lblCompatNote);

            btnForceFullControl = new Button
            {
                Text = L.T("Включить полный контроль (с риском дублей)", "Switch to Full Control (double-trigger risk)", "切换为完全控制（可能双重触发）"),
                Font = ThemePalette.SmallFont,
                AutoSize = true,
                Visible = false,
                Padding = ThemePalette.ScalePadding(this, 8, 3, 8, 3),
                Margin = ThemePalette.ScalePadding(this, 0, 4, 0, 2)
            };
            Tip(btnForceFullControl, L.T(
                "Отключает уступание Fn+F7…F12 для PC Manager и включает действия MagicTray, даже если фоновая служба OSD установлена. Возможны двойные срабатывания (например, скриншот или запуск PC Manager по Fn+F10).",
                "Stops yielding Fn+F7…F12 to PC Manager so MagicTray triggers run even when background OSD is installed. Double triggers may occur.",
                "不再将 Fn+F7…F12 让给 PC Manager，即使后台装有 OSD 也会由 MagicTray 执行动作（可能引发双重触发）。"));
            btnForceFullControl.Click += (_, _) =>
            {
                HardwareSettings.PcManagerCompatMode = PcManagerCompatMode.FullControl;
                PcManagerCompatService.InvalidateCache();
                _notify(L.T("Включён полный контроль MagicTray для Fn+F7…F12.", "Switched to Full Control for Fn+F7…F12.", "已切换至 MagicTray 完全控制模式。"));
                _syncHotkeysTabUi?.Invoke();
                _syncToolsCompatUi?.Invoke();
            };
            fnControls.Add(btnForceFullControl);

            lblOsdStatus = new Label
            {
                Font = ThemePalette.SmallFont,
                Tag = "muted",
                AutoSize = true,
                MaximumSize = new Size(cardInnerW, 0),
                Margin = ThemePalette.ScalePadding(this, 0, 4, 0, 2)
            };
            fnControls.Add(lblOsdStatus);

            stack.Controls.Add(MakeCard(
                L.T($"Клавиши {hw.VendorBrandName} (Fn) и быстрые команды", $"{hw.VendorBrandName} Fn Keys & Shortcuts", $"{hw.VendorBrandName} Fn 与快捷键"),
                [.. fnControls]));
        }
        else
        {
            var genericFnControls = new List<Control>
            {
                new Label
                {
                    Text = L.T(
                        "Переназначение Fn+F10–F12 работает через фирменный интерфейс HONOR BIOS (OemWMIEvent) и на этом ноутбуке недоступно.\nСама клавиша Fn обрабатывается контроллером клавиатуры до Windows, поэтому для своих комбинаций используйте Ctrl, Alt, Shift и Win ниже.",
                        "Fn+F10–F12 remapping relies on HONOR BIOS (OemWMIEvent) and is unavailable on this laptop.\nThe Fn key itself is handled by the keyboard controller before Windows, so use Ctrl, Alt, Shift, and Win in Custom Hotkeys below.",
                        "Fn+F10–F12 重映射依赖 HONOR BIOS (OemWMIEvent)，当前机型不支持。\nFn 键由键盘控制器在系统底层拦截，不会上报给 Windows，请在下方的自定义快捷键中使用 Ctrl、Alt、Shift 或 Win 组合。"),
                    Font = ThemePalette.SmallFont,
                    Tag = "muted",
                    AutoSize = true,
                    MaximumSize = new Size(cardInnerW, 0)
                }
            };
            if (BuildCameraControlRow(honorFnContext: false) is { } camRowGeneric)
            {
                genericFnControls.Add(camRowGeneric);
                if (!CameraMuteController.ShouldUseHardPnpDisable()
                    && CameraMuteController.HasMultipinCameraMftDriver()
                    && CameraMuteController.GetActiveCameraMuteMode() == CameraMuteController.CameraMuteMode.WindowsPrivacy)
                {
                    genericFnControls.Add(new Label
                    {
                        Text = L.T(
                            "Мягкий режим камеры: активна приватность Windows (без отключения устройства).",
                            "Soft camera mute: using Windows Privacy automatically (device stays connected).",
                            "柔和摄像头静音：已自动切换为 Windows 隐私拦截（不断开硬件设备）。"),
                        Font = ThemePalette.SmallFont,
                        Tag = "muted",
                        AutoSize = true,
                        MaximumSize = new Size(cardInnerW, 0),
                        Margin = ThemePalette.ScalePadding(this, 0, 0, 0, 4)
                    });
                }
            }

            stack.Controls.Add(MakeCard(
                L.T("Клавиши Fn и камера", "Fn Keys & Camera", "Fn 快捷键与摄像头"),
                [.. genericFnControls]));
        }

        // 3. Раскладка и регистр текста (RU ↔ EN / CapsLock)
        var layoutTable = new TableLayoutPanel
        {
            ColumnCount = 3,
            RowCount = 2,
            AutoSize = true,
            Margin = ThemePalette.ScalePadding(this, 0, 0, 0, 6)
        };
        layoutTable.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, nameColW));
        layoutTable.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, Math.Max(80, cardInnerW - nameColW - editBtnW - ThemePalette.Scale(this, 8))));
        layoutTable.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, editBtnW));

        var lblTextLayoutKey = new Label { Font = ThemePalette.BoldFont, AutoSize = true, Anchor = AnchorStyles.Left };
        var lblTextCaseKey = new Label { Font = ThemePalette.BoldFont, AutoSize = true, Anchor = AnchorStyles.Left };

        void AddTextTransformRow(int row, string title, Label valueLbl, Action onEdit, string tip)
        {
            layoutTable.RowStyles.Add(new RowStyle(SizeType.Absolute, ThemePalette.Scale(this, 30)));
            layoutTable.Controls.Add(new Label { Text = title, AutoSize = true, Anchor = AnchorStyles.Left }, 0, row);
            layoutTable.Controls.Add(valueLbl, 1, row);
            var btn = new Button
            {
                Text = L.T("Изменить…", "Edit...", "修改..."),
                Font = ThemePalette.SmallFont,
                Dock = DockStyle.Fill,
                Margin = ThemePalette.ScalePadding(this, 4, 2, 0, 2)
            };
            Tip(btn, tip);
            btn.Click += (_, _) => onEdit();
            layoutTable.Controls.Add(btn, 2, row);
        }

        AddTextTransformRow(
            0,
            "🌐 " + L.T("Раскладка (RU ↔ EN)", "Layout (RU ↔ EN)", "布局转换 (RU ↔ EN)"),
            lblTextLayoutKey,
            () =>
            {
                RunModalChild(() => _textLayout.ShowHotkeyPickerDialog(isCaseAction: false, SafeModalOwner));
                if (!IsDisposed && !Disposing) _syncHotkeysTabUi?.Invoke();
            },
            L.T(
                "Переводит выделенный текст между русской и английской раскладками (ghbdtn ↔ привет, руддщ ↔ hello).",
                "Converts selected text between Russian and English keyboard layouts (ghbdtn ↔ привет, руддщ ↔ hello).",
                "在俄语和英语键盘布局之间转换所选文本。"));

        AddTextTransformRow(
            1,
            "Aa " + L.T("Регистр (CapsLock)", "Case (CapsLock)", "大小写 (CapsLock)"),
            lblTextCaseKey,
            () =>
            {
                RunModalChild(() => _textLayout.ShowHotkeyPickerDialog(isCaseAction: true, SafeModalOwner));
                if (!IsDisposed && !Disposing) _syncHotkeysTabUi?.Invoke();
            },
            L.T(
                "Исправляет случайный CapsLock и меняет регистр выделения по кругу (пРИВЕТ МИР → Привет мир → привет мир → ПРИВЕТ МИР).",
                "Fixes inverted CapsLock and cycles text case (пРИВЕТ МИР → Привет мир → привет мир → ПРИВЕТ МИР).",
                "修复误按 CapsLock 并循环切换文本大小写。"));

        var cbAutoSwitchLayout = new CheckBox
        {
            Text = L.T(
                "Автоматически переключать раскладку клавиатуры в окне после перевода",
                "Automatically switch window keyboard layout after conversion",
                "转换后自动切换当前窗口输入法布局"),
            Checked = HardwareSettings.TextLayoutAutoSwitchKeyboard,
            AutoSize = true,
            Margin = ThemePalette.ScalePadding(this, 0, 0, 0, 4)
        };
        Tip(cbAutoSwitchLayout, L.T(
            "После перевода текста сразу переключает язык ввода в активном окне, чтобы можно было продолжить печатать на нужном языке.",
            "Switches the active window's input language right after converting text so you can keep typing in the right layout.",
            "文本转换后自动切换当前窗口输入语言，便于继续输入。"));
        cbAutoSwitchLayout.Click += (_, _) =>
        {
            HardwareSettings.TextLayoutAutoSwitchKeyboard = cbAutoSwitchLayout.Checked;
        };

        var cbLastWordFallback = new CheckBox
        {
            Text = L.T(
                "Если текст не выделен — исправлять последнее слово перед курсором",
                "If nothing is selected, fix the last word before the cursor",
                "未选中文本时自动修复光标前的最后一个词"),
            Checked = HardwareSettings.TextLayoutLastWordFallback,
            AutoSize = true,
            Margin = ThemePalette.ScalePadding(this, 0, 0, 0, 4)
        };
        Tip(cbLastWordFallback, L.T(
            "Если нажать хоткей без выделения текста, MagicTray сам выделит последнее слово (Ctrl+Shift+←) и переведёт его раскладку или регистр.",
            "When pressed with no text selected, MagicTray selects the previous word (Ctrl+Shift+←) and converts it.",
            "未选中文字直接按快捷键时，自动选中前一个词并转换。"));
        cbLastWordFallback.Click += (_, _) =>
        {
            HardwareSettings.TextLayoutLastWordFallback = cbLastWordFallback.Checked;
        };

        var lblTextTransformHint = new Label
        {
            Text = L.T(
                "По умолчанию клавиши не назначены. Работает только по нажатию хоткея (0% фоновой слежки за вводом).",
                "Unassigned by default. Runs only when triggered via hotkey (0% background keylogging).",
                "默认不绑定快捷键，仅在触发热键时执行（零后台键盘监听）。"),
            Font = ThemePalette.SmallFont,
            Tag = "muted",
            AutoSize = true,
            MaximumSize = new Size(cardInnerW, 0),
            Margin = ThemePalette.ScalePadding(this, 0, 2, 0, 0)
        };

        stack.Controls.Add(MakeCard(
            L.T("Раскладка и регистр текста (RU ↔ EN)", "Text Layout & Case Switcher (RU ↔ EN)", "文本布局与大小写转换"),
            layoutTable,
            cbAutoSwitchLayout,
            cbLastWordFallback,
            lblTextTransformHint));

        // 4. Пользовательские хоткеи (Win32)
        var lblCustomList = new Label
        {
            AutoSize = true,
            Font = ThemePalette.SmallFont,
            MaximumSize = new Size(cardInnerW, 0),
            Margin = ThemePalette.ScalePadding(this, 0, 0, 0, 6)
        };
        var btnCustomEdit = new Button
        {
            Text = L.T("Настроить пользовательские хоткеи…", "Configure custom hotkeys...", "配置自定义快捷键..."),
            Tag = "primary",
            AutoSize = true,
            Padding = ThemePalette.ScalePadding(this, 10, 4, 10, 4)
        };
        Tip(btnCustomEdit, L.T("Добавить или изменить горячие клавиши для любых функций MagicTray, программ и ссылок (модификаторы Ctrl / Alt / Shift).", "Add or edit global hotkeys for MagicTray actions, apps, or URLs (Ctrl / Alt / Shift modifiers).", "添加或修改 MagicTray 功能、应用与网页的全局快捷键（支持 Ctrl / Alt / Shift）。"));
        btnCustomEdit.Click += (_, _) =>
        {
            RunModalChild(_openHotkeys, hideWhileOpen: true);
            if (!IsDisposed && !Disposing)
                _syncHotkeysTabUi?.Invoke();
        };
        stack.Controls.Add(MakeCard(
            L.T("Пользовательские хоткеи (Win32)", "Custom Global Hotkeys (Win32)", "自定义全局快捷键 (Win32)"),
            lblCustomList,
            btnCustomEdit));

        _syncHotkeysTabUi = () =>
        {
            if (IsDisposed)
                return;

            string GetConflictBadge(CustomHotkeyManager.HotkeyValidationResult conflict) => conflict.Kind switch
            {
                CustomHotkeyManager.HotkeyConflictKind.ReservedSystemOrEditor => L.T("⚠ системное", "⚠ reserved", "⚠ 系统保留"),
                CustomHotkeyManager.HotkeyConflictKind.UsedByMagicTray => L.T("⚠ конфликт", "⚠ conflict", "⚠ 内部冲突"),
                _ => L.T("⚠ занято", "⚠ in use", "⚠ 已被占用")
            };

            string GetConflictTooltip(CustomHotkeyManager.HotkeyValidationResult conflict) => conflict.Kind switch
            {
                CustomHotkeyManager.HotkeyConflictKind.ReservedSystemOrEditor => L.T(
                    $"Зарезервировано системой/редакторами: {conflict.OwnerOrReason}. Нажмите «Изменить…» справа.",
                    $"Reserved system/editor shortcut: {conflict.OwnerOrReason}. Click Edit... on the right.",
                    $"系统或编辑器保留快捷键：{conflict.OwnerOrReason}。请点击右侧“修改...”。"),
                CustomHotkeyManager.HotkeyConflictKind.UsedByMagicTray => L.T(
                    $"Уже используется в MagicTray: {conflict.OwnerOrReason}. Нажмите «Изменить…» справа.",
                    $"Already assigned inside MagicTray: {conflict.OwnerOrReason}. Click Edit... on the right.",
                    $"已被 MagicTray 另一功能占用：{conflict.OwnerOrReason}。请点击右侧“修改...”。"),
                _ => L.T(
                    "Это сочетание занято другой программой в Windows. Нажмите «Изменить…» справа.",
                    "This shortcut is already used by another app in Windows. Click Edit... on the right.",
                    "此快捷键已被 Windows 中的其他程序占用。请点击右侧“修改...”。")
            };

            void ApplyShortcutStatus(Label label, string comboText, CustomHotkeyManager.HotkeyValidationResult conflict, bool usedFallback, string defaultCombo)
            {
                if (conflict.HasConflict)
                {
                    label.Text = $"{comboText}  {GetConflictBadge(conflict)}";
                    label.Tag = "danger";
                    _tip?.SetToolTip(label, GetConflictTooltip(conflict));
                }
                else if (usedFallback)
                {
                    label.Text = $"{comboText}  ({L.T("автозамена", "fallback", "备用")})";
                    label.Tag = "accent";
                    _tip?.SetToolTip(label, L.T(
                        $"Комбинация {defaultCombo} занята другой программой, поэтому автоматически выбрано свободное сочетание.",
                        $"{defaultCombo} is occupied by another app, so this free shortcut was picked automatically.",
                        $"{defaultCombo} 已被其他程序占用，已自动改用当前空闲快捷键。"));
                }
                else
                {
                    label.Text = comboText;
                    label.Tag = null;
                    _tip?.SetToolTip(label, "");
                }
                ThemePalette.Apply(label);
            }

            var clipConflict = _clipboard.GetCurrentHotkeyConflict();
            ApplyShortcutStatus(
                lblClipKey,
                ClipboardHistoryService.FormatHotkeyLabel(),
                clipConflict,
                _clipboard.UsedFallbackHotkey,
                "Ctrl + Alt + V");
            if (!HardwareSettings.ClipboardHistoryEnabled
                && HardwareSettings.ClipboardHotkeyKey != 0
                && !clipConflict.HasConflict)
            {
                lblClipKey.Text = $"{ClipboardHistoryService.FormatHotkeyLabel()}  ({L.T("выкл", "off", "已关闭")})";
                lblClipKey.Tag = "muted";
                ThemePalette.Apply(lblClipKey);
            }
            ApplyShortcutStatus(
                lblCircleKey,
                CircleToSearchService.FormatHotkeyLabel(),
                _circleSearch.GetCurrentHotkeyConflict(),
                _circleSearch.UsedFallbackHotkey,
                "Ctrl + Alt + S");

            void ApplyOptionalShortcutStatus(Label label, uint mods, uint key, CustomHotkeyManager.HotkeyValidationResult conflict)
            {
                string text = TextLayoutSwitchService.FormatHotkeyLabel(mods, key);
                if (conflict.HasConflict)
                {
                    label.Text = $"{text}  {GetConflictBadge(conflict)}";
                    label.Tag = "danger";
                    _tip?.SetToolTip(label, GetConflictTooltip(conflict));
                }
                else if (key == 0 || (mods == 0 && !TextLayoutSwitchService.IsStandaloneKeyAllowed((Keys)key)))
                {
                    label.Text = text;
                    label.Tag = "muted";
                    _tip?.SetToolTip(label, "");
                }
                else
                {
                    label.Text = text;
                    label.Tag = null;
                    _tip?.SetToolTip(label, "");
                }
                ThemePalette.Apply(label);
            }

            ApplyOptionalShortcutStatus(
                lblTextLayoutKey,
                HardwareSettings.TextLayoutHotkeyModifiers,
                HardwareSettings.TextLayoutHotkeyKey,
                _textLayout.GetHotkeyConflict(isCaseAction: false));
            ApplyOptionalShortcutStatus(
                lblTextCaseKey,
                HardwareSettings.TextCaseHotkeyModifiers,
                HardwareSettings.TextCaseHotkeyKey,
                _textLayout.GetHotkeyConflict(isCaseAction: true));

            var custom = CustomHotkeyManager.GetConfiguredSummaryDetailed();
            if (custom.Count == 0)
            {
                lblCustomList.Text = L.T(
                    "Свои хоткеи пока не назначены. Можно задать комбинации для профилей, RTX, звука, программ и действий Windows.",
                    "No custom hotkeys configured yet. Bind shortcuts for profiles, RTX, audio, apps, and Windows actions.",
                    "暂未设置自定义快捷键。可为配置方案、RTX 显卡、音频、应用与 Windows 操作绑定快捷键。");
                lblCustomList.Tag = "muted";
            }
            else
            {
                string reservedBadge = L.T("⚠ системное", "⚠ reserved", "⚠ 系统保留");
                string internalBadge = L.T("⚠ конфликт", "⚠ conflict", "⚠ 内部冲突");
                string busyBadge = L.T("⚠ занято", "⚠ in use", "⚠ 已被占用");
                lblCustomList.Text = string.Join("\n", custom.Select(c =>
                {
                    if (c.Active)
                        return $"• {c.Combo}  —  {c.Action}";
                    string badge = c.ConflictKind switch
                    {
                        CustomHotkeyManager.HotkeyConflictKind.ReservedSystemOrEditor => reservedBadge,
                        CustomHotkeyManager.HotkeyConflictKind.UsedByMagicTray => internalBadge,
                        _ => busyBadge
                    };
                    return $"• {c.Combo}  —  {c.Action}  ({badge})";
                }));
                lblCustomList.Tag = custom.Any(c => !c.Active) ? "danger" : null;
            }
            ThemePalette.Apply(lblCustomList);

            bool bgOsdRunning = PcManagerCompatService.IsBackgroundOsdRunning();
            bool yieldFnKeys = PcManagerCompatService.ShouldYieldFirmwareHotkeys();
            var compatInfoNow = PcManagerCompatService.DetectLive();
            string compatMgrShort = string.IsNullOrWhiteSpace(compatInfoNow.PrimaryAppName) ? "PC Manager" : compatInfoNow.PrimaryAppName;

            void SetFnRowLabel(Label? lbl, string keyTag)
            {
                if (lbl is null) return;
                string actLabel = GpuController.GetFnKeyActionLabel(keyTag);
                lbl.Text = yieldFnKeys
                    ? L.T($"{actLabel} (пауза — {compatMgrShort})", $"{actLabel} (paused — {compatMgrShort})", $"{actLabel}（已让出 — {compatMgrShort}）")
                    : actLabel;
                string? wantTag = yieldFnKeys ? "muted" : null;
                if (!Equals(lbl.Tag, wantTag))
                {
                    lbl.Tag = wantTag;
                    ThemePalette.Apply(lbl);
                }
            }

            SetFnRowLabel(lblF10, "F10");
            SetFnRowLabel(lblF11, "F11");
            SetFnRowLabel(lblF12, "F12");

            if (lblOsdStatus is not null)
            {
                lblOsdStatus.Text = bgOsdRunning
                    ? L.T(
                        "HONOR OSD запущен: F7 (микрофон) и F8 (камера) обрабатываются им без дублей; Fn+F10–F12 — в MagicTray.",
                        "HONOR OSD is running: F7 (mic) and F8 (camera) are handled cleanly by OSD; Fn+F10–F12 run in MagicTray.",
                        "HONOR OSD 正在运行：F7（麦克风）与 F8（摄像头）由 OSD 处理（无双重触发）；Fn+F10–F12 由 MagicTray 处理。")
                    : L.T(
                        "HONOR OSD не запущен — MagicTray сам обрабатывает F7 (микрофон), F8 (камера), настраиваемые Fn+F10–F12 и показывает прозрачные уведомления в углу.",
                        "HONOR OSD is not running — MagicTray natively handles F7 (mic), F8 (camera), custom Fn+F10–F12, and translucent click-through corner notifications.",
                        "未运行 HONOR OSD — MagicTray 自动接管 F7（麦克风）、F8（摄像头）、自定义 Fn+F10–F12 并以半透明防穿透角落提示替代。");
            }

            if (lblCompatNote is not null)
            {
                bool yield = yieldFnKeys;
                bool detected = compatInfoNow.Detected;
                string mgrName = compatMgrShort;
                lblCompatNote.Visible = yield || detected;
                if (yield)
                {
                    lblCompatNote.Text = L.T(
                        $"Активен режим совместимости: MagicTray уступает клавиши Fn+F7…F12 программе {mgrName} (включая её фоновую службу OSD при закрытом окне), чтобы не было двойных срабатываний. Если {mgrName} не используется — включите полный контроль кнопкой ниже или используйте свои хоткеи.",
                        $"Compatibility mode active: MagicTray yields Fn+F7…F12 to {mgrName} (including its background OSD service while closed) to prevent double triggers. Click below for Full Control or use Custom Hotkeys.",
                        $"兼容模式已开启：MagicTray 已将 Fn+F7…F12 让出给 {mgrName}（含窗口关闭时的后台 OSD 服务），以避免双重触发。可点击下方切换为完全控制或使用自定义快捷键。");
                }
                else if (detected)
                {
                    lblCompatNote.Text = L.T(
                        $"Обнаружен {mgrName} (режим «Полный контроль»): нажатие Fn+F10–F12 может срабатывать сразу в обеих программах (MagicTray не блокирует штатные команды).",
                        $"{mgrName} detected (Full Control mode): Fn+F10–F12 may trigger in both apps at once (MagicTray does not block built-in handlers).",
                        $"检测到 {mgrName}（完全控制模式）：按下 Fn+F10–F12 可能同时在两个软件中触发（MagicTray 不会拦截原厂响应）。");
                }
                else
                {
                    lblCompatNote.Text = "";
                }
                if (btnForceFullControl is not null)
                    btnForceFullControl.Visible = yield;
            }
        };

        _syncHotkeysTabUi();
    }

    // =========================================================================
    // Вкладка 6: «Сервис и инструменты»
    // =========================================================================
    private void PopulateToolsTab(FlowLayoutPanel stack, HardwareProfile hw)
    {
        var grid = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Tag = "card" };
        int halfW = Math.Max(ThemePalette.Scale(this, 140), (GetCardInnerWidth() - ThemePalette.Scale(this, 6)) / 2);
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, halfW));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, halfW));

        int idx = 0;
        void AddTool(string text, Action onClick, string? tag = null, string? tip = null)
        {
            var b = new Button
            {
                Text = text,
                Tag = tag,
                Font = ThemePalette.SmallFont,
                Dock = DockStyle.Fill,
                Height = ThemePalette.Scale(this, 30),
                Padding = ThemePalette.ScalePadding(this, 4, 1, 4, 1),
                Margin = ThemePalette.ScalePadding(this, 0, 0, idx % 2 == 0 ? 5 : 0, 5)
            };
            if (!string.IsNullOrWhiteSpace(tip))
                Tip(b, tip);
            b.Click += (_, _) => onClick();
            grid.Controls.Add(b, idx % 2, idx / 2);
            idx++;
        }

        AddTool($"💾 {L.T("Бэкап и восстановление...", "Backup & Restore...", "备份与还原...")}",
            () => RunModalChild(() => SettingsBackupService.ShowUnifiedBackupDialog(SafeModalOwner, _notify), hideWhileOpen: false),
            tip: L.T("Бэкап настроек приложения (.json), драйверов и калибровки (.zip), а также системное восстановление Windows.",
                "Backup MagicTray settings (.json), drivers & color calibration (.zip), or Windows System Backup.",
                "备份 MagicTray 设置 (.json)、驱动程序 (.zip) 与 Windows 系统备份。"));
        AddTool($"📦 {L.T("Портативная на флешку...", "Portable USB copy...", "便携版（写入 U 盘）...")}",
            () => RunModalChild(() => PortableExportService.ShowCreatePortableInteractive(SafeModalOwner, _notify), hideWhileOpen: false),
            tip: L.T("Создаёт переносимую копию MagicTray на флешку с очищенными настройками (без следов в системе и с опцией автозапуска проверки ноутбука).",
                "Creates a standalone portable MagicTray copy on a USB drive with sanitized settings (no host leftovers and optional auto-start Laptop Checkup).",
                "在 U 盘创建含脱敏设置的 MagicTray 便携副本（不留系统痕迹，并可选启动时自动打开验机向导）。"));
        AddTool($"📌 {L.T("Ярлык «Обведи и найди»...", "Circle Search shortcut...", "画圈搜索快捷方式...")}", () => CloseAndRun(() => CircleSearchShortcutService.CreateAndRevealShortcut(_notify)), tip: L.T("Создаёт ярлык быстрого запуска «Обведи и найди» (удобно закрепить на панели задач).", "Creates a quick launch shortcut for Circle to Search (pin to taskbar).", "创建画圈搜索快捷方式，便于固定到任务栏。"));
        AddTool($"🌀 {L.T("Контроль потребления и шума...", "Power & noise control...", "功耗与噪音控制...")}", () => RunStandaloneModal(() => FanNoiseDiagnosticsService.ShowDialog(_notify, () => _profiles.ApplyProfileSlot(1))), tip: L.T("Диагностика нагрева и шума в простое, анализ долгой загрузки Windows и безопасная чистка телеметрии.", "Diagnose idle heat/noise, slow Windows boot causes, and clean allowlisted telemetry services.", "诊断空闲发热与风扇噪音、分析 Windows 启动慢原因并清理遥测服务。"));
        bool overlayActive = LiveTelemetryMiniMonitorForm.IsOverlayModeActive;
        AddTool(
            overlayActive
                ? $"📊 {L.T("Мини-монитор (выйти из оверлея)", "Mini-monitor (exit overlay)", "迷你监控（退出叠加层）")}"
                : $"📊 {L.T("Мини-монитор...", "Mini-Monitor...", "迷你监控...")}",
            () => CloseAndRun(() =>
            {
                if (LiveTelemetryMiniMonitorForm.IsOverlayModeActive)
                    LiveTelemetryMiniMonitorForm.ExitOverlayMode();
                else
                    LiveTelemetryMiniMonitorForm.ShowOrActivate();
            }, onlyIfUnpinned: true),
            tag: overlayActive ? "warning" : null,
            tip: overlayActive
                ? L.T("Игровой режим сейчас активен (клики проходят сквозь окно). Нажмите, чтобы выйти из оверлея и вернуть рамку с настройками ⚙.", "Game overlay mode is active (click-through). Click to exit overlay and restore the bordered window.", "游戏叠加层当前已启用（鼠标穿透）。点击退出叠加层并恢复窗口边框与设置。")
                : L.T("Открывает настраиваемое окно датчиков и FPS (включая игровой оверлей с FPS, частотами GPU/CPU, температурой и Ping).", "Opens customizable sensors & FPS window (including borderless game overlay with FPS, GPU/CPU clocks, temp & Ping).", "打开可自定义的传感器与 FPS 监控窗口（含游戏透明叠加层、FPS、GPU/CPU 频率、温度与延迟）。"));
        AddTool($"🔍 {L.T("Проверка ноутбука...", "Laptop checkup...", "笔记本验机...")}", () => RunStandaloneModal(() => LaptopCheckupWizardForm.ShowDialog(SafeModalOwner, _notify)), tip: L.T("Единый мастер проверки и диагностики: АКБ, состояние дисков, ошибки драйверов, датчики ОЗУ и кулеров, экран, клавиатура, звук/камера, тест охлаждения, отчёт и флешка.", "Unified checkup wizard: battery, disk health, driver errors, RAM & fan sensors, screen, keyboard, audio/cam, cooling test, report & USB copy.", "统一体检与验机向导：电池、硬盘健康、驱动错误、内存与风扇传感器、屏幕、键盘、音频/摄像头、散热测试、报告与 U 盘便携版。"));
        AddTool($"🚀 {L.T("Бенчмарк CPU / GPU...", "CPU / GPU Benchmark...", "CPU / GPU 基准测试...")}", () => RunStandaloneModal(() => LaptopCheckupWizardForm.ShowDialog(SafeModalOwner, _notify, initialStep: 4)), tip: L.T("Замер производительности и охлаждения CPU / GPU с графиками и сравнением с эталоном.", "CPU / GPU performance and cooling benchmark with live charts and baseline comparison.", "CPU / GPU 性能与散热基准测试，含实时曲线与基准对比。"));
        AddTool($"🌐 {L.T("Онлайн-таблица ноутбуков...", "Online Laptop Leaderboard...", "在线笔记本榜单...")}", () => StartupManager.LaunchNonElevated(LaptopCheckupService.LeaderboardSiteUrl), tip: L.T("Сравнить реальную мощность, частоты и температуры разных моделей ноутбуков онлайн.", "Compare real-world benchmark scores, clocks, and temperatures across laptop models online.", "在线对比不同笔记本型号的实测性能、频率与散热表现。"));
        if (hw.HasHonorWmi)
        {
            bool hasAls = AmbientLightSensor.IsSensorAvailable();
            AddTool(
                hasAls ? ("⌨ " + L.T("Подсветка и ALS...", "Backlight & ALS...", "键盘背光与光感...")) : ("⌨ " + L.T("Подсветка клавиатуры...", "Keyboard backlight...", "键盘背光...")),
                () => RunStandaloneModal(() => HubDialogs.ShowKeyboardHub(_smartBacklight, _schedule, _notify)),
                tip: hasAls
                    ? L.T("Уровень подсветки клавиатуры, авторегулировка по датчику света (ALS) и ночное расписание.", "Keyboard backlight brightness, ALS auto-backlight, and schedule.", "键盘背光亮度、光感自动背光与定时计划。")
                    : L.T("Уровень подсветки клавиатуры, умный таймер простоя и ночное расписание.", "Keyboard backlight brightness, idle timer, and schedule.", "键盘背光亮度、无操作关闭与定时计划。"));
        }
        bool hasVendorCatalog = DriverManagerForm.ShouldScanVendorDriverCatalog(hw);
        AddTool(
            hasVendorCatalog
                ? $"⬇ {L.T("Обновления и драйверы...", "Updates & Drivers...", "更新与驱动...")}"
                : $"⬇ {L.T("Обновления MagicTray...", "MagicTray Updates...", "MagicTray 更新...")}",
            () => CloseAndRun(_openDrivers, onlyIfUnpinned: true),
            tip: hasVendorCatalog
                ? L.T($"Сначала проверяет обновления MagicTray, затем драйверы и BIOS {hw.VendorBrandName}.", $"Checks MagicTray updates first, then official {hw.VendorBrandName} drivers and BIOS.", $"先检查 MagicTray 更新，再检查 {hw.VendorBrandName} 官方驱动与 BIOS。")
                : L.T("Проверка и установка свежих версий MagicTray с GitHub.", "Check and install the latest MagicTray release from GitHub.", "从 GitHub 检查并安装最新 MagicTray 版本。"));
        AddTool($"☰ {L.T("Конструктор меню трея...", "Tray menu constructor...", "托盘菜单布局...")}", () => RunStandaloneModal(_openConstructor), tip: L.T("Выбрать, какие пункты видны в основном меню трея, в «Доп. настройках» или скрыты.", "Choose which sections appear in Main tray menu, More settings, or Hidden.", "自定义各功能在主菜单、更多设置中的显示或隐藏。"));
        AddTool($"🎛 {L.T("Конструктор пульта...", "Control Deck constructor...", "控制台布局...")}", () => RunStandaloneModal(() => DeckLayoutSettings.ShowConstructorDialog(SafeModalOwner, () => { if (!IsDisposed && !Disposing) RebuildTab(0); })), tip: L.T("Настроить карточки и до 8 быстрых кнопок на первой вкладке «Пульт» (включая проверку ноутбука и бенчмарк).", "Customize cards and up to 8 pinned buttons on the first Deck tab (including Checkup & Benchmark).", "自定义首页“控制台”的卡片及最多 8 个快捷按钮（含验机与基准测试）。"));
        AddTool($"🎨 {L.T("Оформление и трей...", "Appearance & Tray...", "外观与托盘...")}",
            () =>
            {
                if (IsDisposed || Disposing || _closePending)
                    return;

                bool prevTopMost = TopMost;
                Interlocked.Increment(ref _modalChildDepth);
                TopMost = false;
                AppearanceSettingsDialog.ShowPopup(
                    this,
                    _updateTrayIcon,
                    _notify,
                    onThemeOrStyleChanged: () =>
                    {
                        if (IsDisposed || Disposing || !IsHandleCreated)
                            return;
                        if (_btnTheme is { IsDisposed: false } btnTheme)
                            btnTheme.Text = ThemePalette.IsDarkActive ? "☾" : "☀";
                        ThemePalette.Apply(this);
                        AdminBadgePainter.RefreshAttachedShields();
                        Invalidate(true);
                    },
                    onClosed: () =>
                    {
                        int remaining = Interlocked.Decrement(ref _modalChildDepth);
                        if (!IsDisposed && !Disposing && !_closePending)
                        {
                            if (remaining <= 0 && _closeAfterModalChild && !_pinned)
                            {
                                _closeAfterModalChild = false;
                                CloseSafely();
                            }
                            else
                            {
                                TopMost = prevTopMost;
                                _deactivatedWhileSuppressed = false;
                            }
                        }
                    });
            },
            tip: L.T(
                "Настройка темы, 8 цветовых стилей, значков трея, шапки компактного меню, среднего клика и колеса мыши над иконкой.",
                "Configure theme, 8 color styles, tray icons, compact menu header, middle-click, and mouse wheel actions.",
                "配置明暗主题、8 种配色风格、托盘图标、顶部快捷图标、中键点击与滚轮操作。"));
        AddTool($"🧪 {L.T("Экспериментальное...", "Experimental...", "实验性功能...")}",
            () => RunStandaloneModal(() => ExperimentalFeaturesForm.ShowModal(
                null,
                _notify,
                onChanged: () =>
                {
                    if (IsDisposed || Disposing || !IsHandleCreated)
                        return;
                    ThemePalette.Apply(this);
                    RebuildTab(0);
                    RebuildTab(1);
                },
                restartNormalAction: SafeModeService.IsSafeMode
                    ? () => SafeModeService.RestartWithMode(safeMode: false, Application.ExitThread)
                    : null)),
            tip: L.T(
                "Раздел с непроверенными, рискованными и редко нужными функциями не для повседневного использования (при сбоях программу можно запустить в Безопасном режиме без них).",
                "Experimental section with untested, risky, and niche functions not meant for everyday use (restart in Safe Mode if anything causes issues).",
                "测试专区：存放尚未充分验证、存在风险且仅极少数场景使用的实验功能（若出现异常可通过安全模式启动以临时屏蔽）。"));
        AddTool($"ℹ {L.T("Справка и контакты...", "Help & Contacts...", "帮助与联系...")}", () => CloseAndRun(_openHelp, onlyIfUnpinned: true), tag: "info", tip: L.T("Износ батареи, количество циклов, переключение темы, экспорт/импорт настроек, диагностика и контакты автора.", "Battery health/cycles, theme toggle, settings backup/restore, diagnostics, and contacts.", "电池健康与循环次数、主题切换、配置备份与联系方式。"));

        if (hw.HasHonorWmi)
        {
            AddTool($"⚙ {L.T("Перезагрузка в BIOS...", "Reboot to BIOS...", "重启进入 BIOS...")}", () =>
            {
                RunStandaloneModal(ExtendedTools.LidAndBiosTools.RebootToBiosInteractive);
            }, tag: "danger", tip: L.T("Перезагрузить ноутбук сразу в экран настройки BIOS/UEFI без нажатия F2 при старте.", "Reboot directly into UEFI/BIOS setup without pressing F2.", "直接重启进入 BIOS/UEFI 设置界面，无需按 F2。"));
        }

        stack.Controls.Add(MakeCard(L.T("Быстрый запуск разделов и обслуживания", "Tools & Maintenance", "工具与维护"), grid));

        var audioBtControls = new List<Control>();
        if (SpatialAudioController.IsSupported())
        {
            bool spOn = SpatialAudioController.IsSpatialEnabled();
            var cbSpatial = new CheckBox
            {
                Text = L.T("Пространственный звук Honor (Spatial Audio)", "Honor Spatial Audio", "荣耀空间音频 (Spatial Audio)"),
                Checked = spOn,
                AutoSize = true,
                Margin = ThemePalette.ScalePadding(this, 0, 0, 0, 6)
            };
            Tip(cbSpatial, L.T("Фирменное объёмное звучание встроенных динамиков HONOR (Honor APO).", "HONOR Spatial Audio enhancement for built-in speakers.", "启用内置扬声器的荣耀空间音频增强。"));
            cbSpatial.Click += async (_, _) =>
            {
                bool target = cbSpatial.Checked, applied = false;
                await HardwareCommand.ApplyAsync(
                    () => PrivilegedHardware.TryRunSpatialAudioTaskAsync(target),
                    "--set-spatial-audio",
                    target.ToString(),
                    L.T("Не удалось переключить пространственный звук.", "Failed to toggle spatial audio.", "无法切换空间音频。"),
                    () => applied = true);
                if (!IsDisposed && !Disposing && !_closePending && !cbSpatial.IsDisposed && !applied) cbSpatial.Checked = !target;
            };
            audioBtControls.Add(cbSpatial);
        }
        var audioBtFlow = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, WrapContents = true, AutoSize = true };
        void AddAudioBtUri(string text, string uri, string tip)
        {
            var b = new Button { Text = text, Font = ThemePalette.SmallFont, AutoSize = true, Padding = ThemePalette.ScalePadding(this, 8, 3, 8, 3), Margin = ThemePalette.ScalePadding(this, 0, 0, 5, 2) };
            Tip(b, tip);
            b.Click += (_, _) => { try { using var _ = Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true }); } catch { } };
            audioBtFlow.Controls.Add(b);
        }
        AddAudioBtUri(L.T("Микшер громкости", "Volume mixer", "音量合成器"), "ms-settings:apps-volume", L.T("Быстро открыть громкость по отдельным приложениям Windows 11.", "Open Windows per-app volume mixer.", "打开 Windows 音量合成器。"));
        AddAudioBtUri(L.T("Вывод звука", "Sound output", "音频输出"), "ms-settings:sound", L.T("Переключить динамики, наушники или микрофон по умолчанию.", "Switch speakers, headphones, or microphone.", "切换默认扬声器、耳机或麦克风。"));
        AddAudioBtUri("Bluetooth", "ms-settings:bluetooth", L.T("Быстро подключить наушники, мышь или другие устройства Bluetooth.", "Connect headphones or Bluetooth devices.", "快速连接蓝牙耳机或外设。"));
        var btnResetDispAudio = new Button { Text = L.T("Сброс видео / звука экрана", "Reset GPU / display audio", "重置显卡/显示器音频"), Font = ThemePalette.SmallFont, AutoSize = true, Padding = ThemePalette.ScalePadding(this, 8, 3, 8, 3), Margin = ThemePalette.ScalePadding(this, 0, 0, 0, 2) };
        Tip(btnResetDispAudio, L.T("Мягкий перезапуск видеодрайвера Windows (Win+Ctrl+Shift+B): помогает оживить пропавший звук по HDMI/USB-C или подвисший экран без перезагрузки.", "Soft-restarts the Windows graphics driver (Win+Ctrl+Shift+B) to recover HDMI/USB-C monitor audio or display glitches without rebooting.", "软重启 Windows 显卡驱动 (Win+Ctrl+Shift+B)，无需重启即可恢复 HDMI/USB-C 显示器音频或画面异常。"));
        btnResetDispAudio.Click += (_, _) =>
        {
            using (SuppressAutoCloseScope(postGraceMs: 1500, restoreFocusOnExit: true))
                ExtendedTools.UniversalPowerTools.RestartGraphicsDriver();
        };
        audioBtFlow.Controls.Add(btnResetDispAudio);

        var meetingRow = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, WrapContents = true, AutoSize = true, Margin = ThemePalette.ScalePadding(this, 0, 4, 0, 2) };
        var btnMeeting = new Button { Text = L.T("🎧 Режим созвона…", "🎧 Meeting Mode…", "🎧 会议模式…"), Font = ThemePalette.SmallFont, AutoSize = true, Padding = ThemePalette.ScalePadding(this, 8, 3, 8, 3), Margin = ThemePalette.ScalePadding(this, 0, 0, 5, 2) };
        Tip(btnMeeting, L.T("Переключение на гарнитуру, тихий профиль, «Не беспокоить» и индикатор микрофона с полным откатом при выключении.", "Switches to headset, Quiet profile, Do Not Disturb, and mic status pill with full rollback on exit.", "一键切换耳机、安静方案、勿扰模式与麦克风浮标，关闭后完整恢复。"));
        btnMeeting.Click += (_, _) => RunStandaloneModal(() => OpenMeetingModeAction?.Invoke(SafeModalOwner));

        var btnMuteAll = new Button { Text = L.T("🔇 Заглушить все микр.", "🔇 Mute all mics", "🔇 静音全部麦克风"), Font = ThemePalette.SmallFont, AutoSize = true, Padding = ThemePalette.ScalePadding(this, 8, 3, 8, 3), Margin = ThemePalette.ScalePadding(this, 0, 0, 5, 2) };
        Tip(btnMuteAll, L.T("Одновременно выключает или включает все активные микрофоны Windows.", "Toggles mute across all active Windows microphones at once.", "一键静音或取消静音所有可用麦克风。"));
        btnMuteAll.Click += (_, _) => ToggleMuteAllMicsAction?.Invoke();

        var btnPrivacyHist = new Button { Text = L.T("👁 Камера и микрофон…", "👁 Camera & Mic log…", "👁 摄像头/麦克风记录…"), Font = ThemePalette.SmallFont, AutoSize = true, Padding = ThemePalette.ScalePadding(this, 8, 3, 8, 3), Margin = ThemePalette.ScalePadding(this, 0, 0, 0, 2) };
        Tip(btnPrivacyHist, L.T("Показывает, какие приложения обращались к камере и микрофону, и включает событийные уведомления.", "Shows which apps accessed camera and microphone, with optional event-driven alerts.", "查看哪些应用访问了摄像头和麦克风，并可开启实时提醒。"));
        btnPrivacyHist.Click += (_, _) => RunStandaloneModal(() => OpenPrivacyHistoryAction?.Invoke(SafeModalOwner));

        meetingRow.Controls.AddRange([btnMeeting, btnMuteAll, btnPrivacyHist]);
        audioBtControls.Add(audioBtFlow);
        audioBtControls.Add(meetingRow);

        var peripheralSlot = new FlowLayoutPanel
        {
            Name = "pnlPeripheralDevicesSlot",
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Tag = "card",
            Margin = Padding.Empty
        };
        audioBtControls.Add(peripheralSlot);

        var btDevices = GetBluetoothBatteryDevices?.Invoke() ?? [];
        string ResolveAudioCardTitle(IReadOnlyList<BluetoothBatteryDevice> devices)
            => devices.Any(d => d.Transport != WirelessDeviceTransport.Bluetooth)
                ? L.T("Звук и периферия", "Audio & Peripherals", "音频与外设")
                : L.T("Звук и Bluetooth", "Audio & Bluetooth", "音频与蓝牙");
        var audioCard = MakeCard(ResolveAudioCardTitle(btDevices), [.. audioBtControls]);
        Label? audioCardTitleLbl = audioCard.Controls.Count > 0 && audioCard.Controls[0].Controls.Count > 0
            ? audioCard.Controls[0].Controls[0] as Label
            : null;

        void PopulatePeripheralSlot(bool relayout)
        {
            if (IsDisposed || Disposing || peripheralSlot.IsDisposed)
                return;
            var devices = GetBluetoothBatteryDevices?.Invoke() ?? [];
            if (audioCardTitleLbl is { IsDisposed: false })
                audioCardTitleLbl.Text = ResolveAudioCardTitle(devices);

            peripheralSlot.SuspendLayout();
            try
            {
                for (int i = peripheralSlot.Controls.Count - 1; i >= 0; i--)
                {
                    var old = peripheralSlot.Controls[i];
                    peripheralSlot.Controls.RemoveAt(i);
                    old.Dispose();
                }
                if (devices.Count > 0)
                {
                    int maxRowW = GetCardInnerWidth();
                    var listCtrl = new PeripheralDevicesListControl(devices, maxRowW)
                    {
                        Name = "pnlPeripheralDevicesList",
                        Margin = ThemePalette.ScalePadding(this, 0, 4, 0, 0)
                    };
                    peripheralSlot.Controls.Add(listCtrl);
                }
            }
            finally
            {
                peripheralSlot.ResumeLayout(true);
            }

            if (relayout && !audioCard.IsDisposed)
            {
                ThemePalette.Apply(peripheralSlot);
                audioCard.PerformLayout();
                stack.PerformLayout();
                if (_activeTab >= 0 && _activeTab < _tabPages.Count && _tabPages[_activeTab] is ThemedScrollHost host && !host.IsDisposed)
                    host.SyncScrollMetrics();
            }
        }

        PopulatePeripheralSlot(relayout: false);
        _refreshPeripheralDevicesUi = () => PopulatePeripheralSlot(relayout: true);
        stack.Controls.Add(audioCard);

        if (TouchpadHapticsController.IsSupported())
        {
            var tpFlow = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, WrapContents = true, AutoSize = true };
            var bLow = new Button { Text = L.T("Слабо", "Soft", "轻"), Tag = HardwareSettings.TouchpadHaptics == TouchpadHapticsLevel.Low ? "primary" : null, Font = ThemePalette.SmallFont, AutoSize = true, Padding = ThemePalette.ScalePadding(this, 8, 2, 8, 2), Margin = ThemePalette.ScalePadding(this, 0, 0, 5, 2) };
            var bMid = new Button { Text = L.T("Средне", "Medium", "中"), Tag = HardwareSettings.TouchpadHaptics == TouchpadHapticsLevel.Medium ? "primary" : null, Font = ThemePalette.SmallFont, AutoSize = true, Padding = ThemePalette.ScalePadding(this, 8, 2, 8, 2), Margin = ThemePalette.ScalePadding(this, 0, 0, 5, 2) };
            var bHigh = new Button { Text = L.T("Сильно", "Strong", "强"), Tag = HardwareSettings.TouchpadHaptics == TouchpadHapticsLevel.High ? "primary" : null, Font = ThemePalette.SmallFont, AutoSize = true, Padding = ThemePalette.ScalePadding(this, 8, 2, 8, 2) };
            var tpBtns = new List<Button> { bLow, bMid, bHigh };
            void SetTp(TouchpadHapticsLevel s, Button active)
            {
                try
                {
                    TouchpadHapticsController.SetLevel(s);
                    HardwareSettings.TouchpadHaptics = s;
                    RefreshButtonGroup(tpBtns, active);
                }
                catch { }
            }
            bLow.Click += (_, _) => SetTp(TouchpadHapticsLevel.Low, bLow);
            bMid.Click += (_, _) => SetTp(TouchpadHapticsLevel.Medium, bMid);
            bHigh.Click += (_, _) => SetTp(TouchpadHapticsLevel.High, bHigh);
            tpFlow.Controls.AddRange([new Label { Text = L.T("Виброотклик:", "Haptics:", "触觉强度："), AutoSize = true, Margin = ThemePalette.ScalePadding(this, 0, 4, 6, 0) }, bLow, bMid, bHigh]);
            Tip(bLow, L.T("Лёгкий тактильный отклик тачпада Goodix при нажатии.", "Soft tactile click feedback for Goodix touchpad.", "较轻的 Goodix 触控板震动反馈。"));
            Tip(bMid, L.T("Стандартная сила виброотклика тачпада.", "Medium tactile click feedback.", "适中的触控板震动反馈。"));
            Tip(bHigh, L.T("Максимально чёткий отклик нажатия тачпада.", "Strong tactile click feedback.", "强烈的触控板震动反馈。"));
            stack.Controls.Add(MakeCard(L.T("Тачпад", "Touchpad", "触控板"), tpFlow));
        }

        var competing = PcManagerCompatService.DetectLive();
        bool hasCompatTarget = competing.Detected
            || PcManagerCompatService.IsOfficialManagerInstalled()
            || PcManagerCompatService.IsConflictingOsdInstalledOrRunning();
        if (ShouldShowPcManagerCompatCard(competing.Detected, hasCompatTarget, HardwareSettings.PcManagerCompatMode))
        {
            var lblCompatStatus = new Label
            {
                AutoSize = true,
                Font = ThemePalette.SmallFont,
                MaximumSize = new Size(GetCardInnerWidth(), 0),
                Margin = ThemePalette.ScalePadding(this, 0, 0, 0, 6)
            };

            void SyncCompatStatus(bool bypassCache = false)
            {
                if (IsDisposed || Disposing || lblCompatStatus.IsDisposed)
                    return;
                var live = bypassCache ? PcManagerCompatService.DetectLive(bypassCache: true) : competing;
                bool osdInstalledOrRunning = PcManagerCompatService.IsConflictingOsdInstalledOrRunning(bypassCache);
                var m = HardwareSettings.PcManagerCompatMode;
                string detectedText = live.Detected
                    ? L.T(
                        $"Обнаружен {live.PrimaryAppName} ({string.Join(", ", live.MatchedProcesses)})",
                        $"Detected {live.PrimaryAppName} ({string.Join(", ", live.MatchedProcesses)})",
                        $"检测到 {live.PrimaryAppName}（{string.Join(", ", live.MatchedProcesses)}）")
                    : osdInstalledOrRunning
                        ? L.T("Обнаружена фоновая служба OSD (HONOR / HUAWEI OSD)", "Detected vendor OSD service (HONOR / HUAWEI OSD)", "检测到官方 OSD 后台服务")
                        : L.T("Фирменная программа менеджера не обнаружена", "Official PC Manager is not detected", "未检测到官方电脑管家");
                lblCompatStatus.Text = $"{detectedText}\n{L.T("Режим:", "Mode:", "模式：")} {PcManagerCompatService.FormatModeLabel(m)}";
                lblCompatStatus.Tag = (live.Detected || osdInstalledOrRunning) ? "accent" : "muted";
                ThemePalette.Apply(lblCompatStatus);
            }

            _syncToolsCompatUi = () => SyncCompatStatus(bypassCache: true);
            SyncCompatStatus(bypassCache: false);
            var btnCompat = new Button
            {
                Text = L.T("Настроить совместимость и действия…", "Configure compatibility & actions...", "配置兼容模式与操作..."),
                AutoSize = true,
                Padding = ThemePalette.ScalePadding(this, 10, 4, 10, 4)
            };
            Tip(btnCompat, L.T(
                "Выберите, как MagicTray взаимодействует с HONOR / HUAWEI PC Manager и службами OSD (уступать клавиши Fn, подсветку и зарядку или полностью управлять самому), либо удалите мешающие компоненты.",
                "Choose how MagicTray coexists with HONOR / HUAWEI PC Manager and OSD services (yield Fn keys/charging or take full control), or uninstall conflicting tools.",
                "设置 MagicTray 与官方 HONOR / HUAWEI 电脑管家及 OSD 服务共存时的策略，或卸载冲突组件。"));
            btnCompat.Click += (_, _) =>
            {
                RunModalChild(() => PcManagerCompatService.ShowConflictDialog(null, _notify, triggeredByStartup: false), hideWhileOpen: true);
                if (IsDisposed || Disposing) return;
                SyncCompatStatus(bypassCache: true);
                _syncHotkeysTabUi?.Invoke();
            };

            stack.Controls.Add(MakeCard(
                L.T("Режим совместимости (PC Manager / OSD)", "Compatibility Mode (PC Manager / OSD)", "兼容模式（电脑管家 / OSD）"),
                lblCompatStatus,
                btnCompat));
        }

        var posFlow = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, WrapContents = true, AutoSize = true };
        void AddPosBtn(string text, PopupTabPosition pos)
        {
            var b = new Button
            {
                Text = text,
                Tag = _tabPosition == pos ? "primary" : null,
                Font = ThemePalette.SmallFont,
                AutoSize = true,
                Padding = ThemePalette.ScalePadding(this, 10, 4, 10, 4),
                Margin = ThemePalette.ScalePadding(this, 0, 0, 6, 2)
            };
            b.Click += (_, _) => SwitchTabPosition(pos);
            posFlow.Controls.Add(b);
        }
        AddPosBtn(L.T("↓ Снизу (по умолч.)", "↓ Bottom (default)", "↓ 底部（默认）"), PopupTabPosition.Bottom);
        AddPosBtn(L.T("← Слева", "← Left", "← 左侧"), PopupTabPosition.Left);
        AddPosBtn(L.T("↑ Сверху", "↑ Top", "↑ 顶部"), PopupTabPosition.Top);
        foreach (Control c in posFlow.Controls)
            Tip(c, L.T("Расположение панели вкладок пульта: снизу, слева или сверху.", "Switch where Control Deck tabs are anchored: bottom, left, or top.", "切换控制台选项卡位置：底部、左侧或顶部。"));

        var btnPinTray = new Button
        {
            Text = L.T("📌 Всегда показывать значок в трее", "📌 Always show tray icon", "📌 始终显示托盘图标"),
            Font = ThemePalette.SmallFont,
            AutoSize = true,
            Padding = ThemePalette.ScalePadding(this, 10, 4, 10, 4),
            Margin = ThemePalette.ScalePadding(this, 0, 6, 0, 0)
        };
        Tip(btnPinTray, L.T("Закрепить значок MagicTray на видном месте панели задач Windows 11, чтобы он не прятался под стрелкой ^.", "Promote MagicTray icon out of the Windows 11 overflow area onto the visible taskbar.", "将 MagicTray 固定在 Windows 11 任务栏托盘区，不隐藏进折叠菜单。"));
        btnPinTray.Click += (_, _) =>
        {
            if (StartupManager.TryPromoteCurrentTrayIcon())
            {
                if (!string.IsNullOrWhiteSpace(Environment.ProcessPath))
                    HardwareSettings.TrayIconAutoPromotedPath = Environment.ProcessPath;
                _notify(L.T(
                    "Значок MagicTray закреплён на панели задач.",
                    "MagicTray tray icon pinned to the taskbar.",
                    "MagicTray 托盘图标已固定显示在任务栏。"));
                return;
            }

            try
            {
                using var _ = Process.Start(new ProcessStartInfo("ms-settings:taskbar") { UseShellExecute = true });
                _notify(L.T(
                    "Откройте «Другие значки на панели задач» и включите MagicTray.",
                    "Open \"Other system tray icons\" and enable MagicTray.",
                    "请展开“其他系统托盘图标”并开启 MagicTray。"));
            }
            catch (Exception ex)
            {
                AppLog.Error("Failed to open ms-settings:taskbar", ex);
                _notify(L.T(
                    "Не удалось открыть параметры панели задач Windows.",
                    "Could not open Windows taskbar settings.",
                    "无法打开 Windows 任务栏设置。"));
            }
        };

        stack.Controls.Add(MakeCard(
            L.T("Расположение вкладок пульта", "Control Deck Tab Position", "控制台选项卡位置"),
            posFlow,
            btnPinTray));

        if (AppPaths.IsPortable)
        {
            var lblPortableNotice = new Label
            {
                Text = StartupManager.PortableStartupBlockedMessage,
                Font = ThemePalette.SmallFont,
                Tag = "muted",
                AutoSize = true,
                MaximumSize = new Size(GetCardInnerWidth(), 0),
                Margin = new Padding(0)
            };
            stack.Controls.Add(MakeCard(
                L.T("Портативный режим", "Portable Mode", "便携模式"),
                lblPortableNotice));
        }

        if (_onToggleBackgroundMode is not null)
        {
            var lblBgInfo = new Label
            {
                Text = L.T(
                    "Мгновенно выключает все фоновые службы (автоэкономию, умную подсветку, расписание, автопрофили, буфер, автотачпад, защиту раскладки), не скрывая пункты в Пульте и меню — вы сможете снова включить любую опцию в 1 клик.",
                    "Instantly stops all background services (auto battery saver, smart backlight, schedule, auto-profiles, clipboard, auto-touchpad, layout protection) without hiding any Deck or menu settings so you can re-enable anything later.",
                    "一键停用所有后台服务（自动省电、智能背光、定时、自动配置、剪贴板、触控板自动开关、布局保护），且不会隐藏控制台或菜单中的任何选项。"),
                Font = ThemePalette.SmallFont,
                Tag = "muted",
                AutoSize = true,
                MaximumSize = new Size(GetCardInnerWidth(), 0),
                Margin = ThemePalette.ScalePadding(this, 0, 0, 0, 8)
            };
            var btnBgMode = new Button
            {
                Text = L.T("🔇 Отключить всю фоновую активность", "🔇 Disable all background activity", "🔇 关闭所有后台活动"),
                Tag = "danger",
                AutoSize = true,
                Padding = ThemePalette.ScalePadding(this, 10, 4, 10, 4)
            };
            Tip(btnBgMode, lblBgInfo.Text);
            btnBgMode.Click += (_, _) =>
            {
                var ans = DialogResult.No;
                RunModalChild(() =>
                {
                    ans = MessageBox.Show(
                        SafeModalOwner,
                        L.T(
                            "Отключить все фоновые службы (автоэкономию, умную подсветку, автопрофили, буфер, защиту раскладки)?\n\nВсе переключатели в Пульте и меню останутся на месте.",
                            "Disable all background services (auto battery saver, smart backlight, auto-profiles, clipboard, layout protection)?\n\nAll toggles in the Control Deck and menu will remain visible.",
                            "确认关闭所有后台服务（自动省电、智能背光、自动配置、剪贴板、窗口布局保护）？\n\n控制台与托盘菜单中的按钮将保留可见。"),
                        "MagicTray",
                        MessageBoxButtons.YesNo,
                        MessageBoxIcon.Question,
                        MessageBoxDefaultButton.Button2);
                });
                if (IsDisposed || Disposing || ans != DialogResult.Yes)
                    return;

                _onToggleBackgroundMode.Invoke();
                if (IsDisposed || Disposing)
                    return;
                RebuildTab(0);
                RebuildTab(1);
                if (IsHandleCreated)
                    BeginInvoke(() => { if (!IsDisposed && !Disposing) RebuildTab(ToolsTabIndex); });
            };
            stack.Controls.Add(MakeCard(
                L.T("Фоновая работа", "Background Activity", "后台活动"),
                lblBgInfo,
                btnBgMode));
        }
    }

    private static string BuildCompactTelemetryText()
    {
        try
        {
            var ps = SystemInformation.PowerStatus;
            int pct = Math.Clamp((int)Math.Round(ps.BatteryLifePercent * 100f), 0, 100);
            int hz = GpuController.GetCurrentRefreshRate();
            string ac = ps.PowerLineStatus == PowerLineStatus.Online ? "AC" : $"{pct}%";
            string mode = HardwareCapabilities.Current.SupportsHonorWinModes
                ? BiosPowerModeController.GetShortLabel(BiosPowerModeController.GetCurrentMode(true))
                : HardwareSettings.HunterModeActive
                    ? "HUNTER"
                    : HardwareSettings.PerformanceModeActive
                        ? L.T("Произв.", "Perf", "性能")
                        : BiosPowerModeController.GetShortLabel(HonorBiosPowerMode.Smart);
            return hz > 0 ? $"{ac} • {mode} • {hz} {L.T("Гц", "Hz", "Hz")}" : $"{ac} • {mode}";
        }
        catch
        {
            return "";
        }
    }

    /// <summary>
    /// Кнопка шапки без яркой фоновой заливки: при активации рисует синюю галочку в цвет акцента
    /// (и опциональный векторный значок, совпадающий со стилизованным меню трея).
    /// </summary>
    internal sealed class ThemedScrollTrack : Control
    {
        private int _totalH = 1;
        private int _viewH = 1;
        private int _offset;
        private bool _hovered;
        private bool _dragging;
        private int _dragGrabOffsetY;

        internal event Action<int>? ScrollRequested;

        internal ThemedScrollTrack()
        {
            Tag = "keep-color";
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        }

        internal void UpdateMetrics(int totalH, int viewH, int offset)
        {
            _totalH = Math.Max(1, totalH);
            _viewH = Math.Max(1, viewH);
            _offset = Math.Clamp(offset, 0, Math.Max(0, _totalH - _viewH));
            Invalidate();
        }

        private RectangleF ComputeThumbRect()
        {
            float h = Math.Max(1, Height);
            if (_totalH <= _viewH)
                return RectangleF.Empty;
            float scale = Math.Max(1f, DeviceDpi / 96f);
            float thumbH = Math.Min(h, Math.Max(20f * scale, h * (_viewH / (float)_totalH)));
            float travel = Math.Max(1f, h - thumbH);
            int maxOffset = Math.Max(1, _totalH - _viewH);
            float thumbY = travel * (_offset / (float)maxOffset);
            float padX = Math.Max(1f, Width * 0.14f);
            return new RectangleF(padX, thumbY, Math.Max(3f, Width - padX * 2f), thumbH);
        }

        private void ScrollFromThumbY(float targetThumbTop)
        {
            float h = Math.Max(1, Height);
            float scale = Math.Max(1f, DeviceDpi / 96f);
            float thumbH = Math.Min(h, Math.Max(20f * scale, h * (_viewH / (float)_totalH)));
            float travel = Math.Max(1f, h - thumbH);
            float ratio = Math.Clamp(targetThumbTop / travel, 0f, 1f);
            ScrollRequested?.Invoke((int)Math.Round(ratio * Math.Max(0, _totalH - _viewH)));
        }

        protected override void OnMouseEnter(EventArgs e) { _hovered = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hovered = false; Invalidate(); base.OnMouseLeave(e); }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            var thumb = ComputeThumbRect();
            _dragging = true;
            Capture = true;
            _dragGrabOffsetY = thumb.Contains(e.Location) ? (int)(e.Y - thumb.Top) : (int)(thumb.Height * 0.5f);
            ScrollFromThumbY(e.Y - _dragGrabOffsetY);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (_dragging)
                ScrollFromThumbY(e.Y - _dragGrabOffsetY);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (_dragging)
            {
                _dragging = false;
                Capture = false;
                Invalidate();
            }
            base.OnMouseUp(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            var pal = ThemePalette.Current;
            g.Clear(pal.Background);

            var thumb = ComputeThumbRect();
            if (thumb.IsEmpty)
                return;

            float scale = Math.Max(1f, DeviceDpi / 96f);
            float trackPadX = Math.Max(1f, Width * 0.22f);
            var rail = new RectangleF(trackPadX, 2f * scale, Math.Max(2f, Width - trackPadX * 2f), Math.Max(4f, Height - 4f * scale));
            using (var railBr = new SolidBrush(Color.FromArgb(pal.IsDark ? 42 : 26, pal.Border)))
                FillRounded(g, rail, rail.Width * 0.5f, railBr);

            Color thumbCol = (_dragging || _hovered) ? pal.Accent : Color.FromArgb(pal.IsDark ? 165 : 145, pal.MutedForeground);
            using var thumbBr = new SolidBrush(thumbCol);
            FillRounded(g, thumb, Math.Min(thumb.Width, thumb.Height) * 0.5f, thumbBr);
        }

        private static void FillRounded(Graphics g, RectangleF r, float radius, Brush brush)
        {
            float d = Math.Max(1f, radius * 2f);
            if (d > r.Width) d = r.Width;
            if (d > r.Height) d = r.Height;
            using var gp = new System.Drawing.Drawing2D.GraphicsPath();
            gp.AddArc(r.X, r.Y, d, d, 180, 90);
            gp.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            gp.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            gp.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            gp.CloseFigure();
            g.FillPath(brush, gp);
        }
    }

    internal sealed class ThemedScrollHost : Panel
    {
        private readonly SmoothPanel _viewport;
        private readonly ThemedScrollTrack _track;
        private readonly Control _content;
        private int _scrollOffset;
        private bool _syncing;
        private int _batchDepth;

        internal int ScrollOffset => _scrollOffset;
        internal bool ScrollBarVisible => _track.Visible;
        internal int ViewportWidth => _viewport.Width;
        internal int TrackWidth => _track.Width;

        internal void BeginBatchUpdate() => _batchDepth++;

        internal void EndBatchUpdate(bool syncNow = true)
        {
            if (_batchDepth > 0)
                _batchDepth--;
            if (_batchDepth == 0 && syncNow)
                SyncScrollMetrics();
        }

        internal ThemedScrollHost(Control content)
        {
            _content = content;
            AutoScroll = false;
            DoubleBuffered = true;

            _track = new ThemedScrollTrack
            {
                Dock = DockStyle.Right,
                Width = ThemePalette.Scale(this, 7),
                Visible = false
            };
            _track.ScrollRequested += ApplyScrollOffset;

            _viewport = new SmoothPanel
            {
                Dock = DockStyle.Fill,
                AutoScroll = false,
                Margin = new Padding(0),
                Padding = new Padding(0)
            };
            _viewport.Controls.Add(_content);

            // Dock Right before Fill (added last) so the scrollbar never overlaps content.
            Controls.Add(_viewport);
            Controls.Add(_track);

            _content.SizeChanged += (_, _) => SyncScrollMetrics();
            _content.ControlAdded += (_, _) => SyncScrollMetrics();
            _content.ControlRemoved += (_, _) => SyncScrollMetrics();
            _viewport.SizeChanged += (_, _) => SyncScrollMetrics();
            SizeChanged += (_, _) => SyncScrollMetrics();
            HandleCreated += (_, _) => SyncScrollMetrics();
        }

        protected override void OnDpiChangedAfterParent(EventArgs e)
        {
            base.OnDpiChangedAfterParent(e);
            SyncScrollMetrics();
        }

        internal void HandleWheelDelta(int delta)
        {
            if (!_track.Visible)
                return;
            int step = ThemePalette.Scale(this, 44);
            ApplyScrollOffset(_scrollOffset + (delta < 0 ? step : -step));
        }

        internal void ApplyScrollOffset(int targetOffset)
        {
            int contentH = Math.Max(_content.Height, _content.PreferredSize.Height);
            int viewH = Math.Max(1, _viewport.ClientSize.Height);
            int maxScroll = Math.Max(0, contentH - viewH);
            _scrollOffset = Math.Clamp(targetOffset, 0, maxScroll);
            _content.Top = -_scrollOffset;
            _track.UpdateMetrics(contentH, viewH, _scrollOffset);
        }

        internal void SyncScrollMetrics()
        {
            if (_syncing || _batchDepth > 0 || IsDisposed)
                return;
            _syncing = true;
            try
            {
                int trackW = ThemePalette.Scale(this, 7);
                if (_track.Width != trackW)
                    _track.Width = trackW;

                int viewH = Math.Max(1, _viewport.ClientSize.Height);
                int contentH = Math.Max(_content.Height, _content.PreferredSize.Height);
                bool needScroll = contentH > viewH + 2;
                if (_track.Visible != needScroll)
                {
                    _track.Visible = needScroll;
                    PerformLayout();
                }

                int targetW = Math.Max(1, _viewport.ClientSize.Width);
                if (_content.Width != targetW)
                    _content.Width = targetW;

                contentH = Math.Max(_content.Height, _content.PreferredSize.Height);
                needScroll = contentH > viewH + 2;
                if (_track.Visible != needScroll)
                {
                    _track.Visible = needScroll;
                    PerformLayout();
                    targetW = Math.Max(1, _viewport.ClientSize.Width);
                    if (_content.Width != targetW)
                        _content.Width = targetW;
                }

                int maxScroll = Math.Max(0, contentH - viewH);
                _scrollOffset = Math.Clamp(_scrollOffset, 0, maxScroll);
                _content.Top = -_scrollOffset;
                _track.UpdateMetrics(contentH, viewH, _scrollOffset);
            }
            finally
            {
                _syncing = false;
            }
        }
    }

    private sealed class TabWheelMessageFilter(TrayCommandPopup owner) : IMessageFilter
    {
        private const int WmMouseWheel = 0x020A;

        public bool PreFilterMessage(ref Message m)
        {
            if (m.Msg != WmMouseWheel || owner.IsDisposed || !owner.Visible)
                return false;
            if (owner._activeTab < 0 || owner._activeTab >= owner._tabPages.Count)
                return false;
            if (owner._tabPages[owner._activeTab] is not ThemedScrollHost host || !host.ScrollBarVisible)
                return false;

            var pt = Cursor.Position;
            if (!owner.RectangleToScreen(owner.ClientRectangle).Contains(pt))
                return false;

            var hoveredCtrl = Control.FromHandle(m.HWnd);
            if (hoveredCtrl is null || hoveredCtrl.FindForm() != owner)
                return false;
            if (hoveredCtrl is ComboBox { DroppedDown: true } or TextBox { Multiline: true })
                return false;

            if (!host.RectangleToScreen(host.ClientRectangle).Contains(pt))
                return false;

            int delta = (short)((m.WParam.ToInt64() >> 16) & 0xFFFF);
            if (delta == 0)
                return false;
            host.HandleWheelDelta(delta);
            return true;
        }
    }

    internal static int MeasurePeripheralChipWidthForTest(BluetoothBatteryDevice dev, int maxWidth, float dpiScale)
    {
        float scale = Math.Max(1f, dpiScale);
        using var font = new Font("Segoe UI", Math.Max(10f, 11.5f * scale), FontStyle.Regular, GraphicsUnit.Pixel);
        return PeripheralDevicesListControl.MeasureChipWidth(dev, font, maxWidth, scale, out _);
    }

    internal static Form CreatePeripheralListCardForLayoutTest(
        Font font,
        Size hostSize,
        IReadOnlyList<BluetoothBatteryDevice> devices)
    {
        var form = new Form
        {
            FormBorderStyle = FormBorderStyle.None,
            StartPosition = FormStartPosition.Manual,
            ShowInTaskbar = false,
            ClientSize = hostSize,
            Font = font
        };
        form.Padding = ThemePalette.ScalePadding(form, 8);
        ThemePalette.Apply(form);

        int cardW = Math.Max(ThemePalette.Scale(form, 300), form.ClientSize.Width - form.Padding.Horizontal - ThemePalette.Scale(form, 16));
        int innerW = Math.Max(ThemePalette.Scale(form, 240), cardW - ThemePalette.Scale(form, 13) - ThemePalette.Scale(form, 11) - ThemePalette.Scale(form, 4));
        float dpiScalePeriph = ThemePalette.DpiScaleOverrideForTest ?? (form.DeviceDpi > 0 ? form.DeviceDpi / 96f : 1f);
        var boldFont = new Font("Segoe UI", Math.Max(10f, 12f * dpiScalePeriph), FontStyle.Bold, GraphicsUnit.Pixel);
        form.Disposed += (_, _) => boldFont.Dispose();

        var stack = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Location = new Point(0, 0),
            Margin = new Padding(0)
        };

        Panel BuildCard(string name, string title, Control body)
        {
            var card = new DeckCardPanel
            {
                Name = name,
                Tag = "deck-card",
                BorderStyle = BorderStyle.None,
                Width = cardW,
                MinimumSize = new Size(cardW, 0),
                MaximumSize = new Size(cardW, 0),
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Padding = ThemePalette.ScalePadding(form, 13, 8, 11, 8),
                Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 7)
            };
            var flow = new FlowLayoutPanel
            {
                FlowDirection = FlowDirection.TopDown,
                WrapContents = false,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                MaximumSize = new Size(innerW, 0),
                Dock = DockStyle.Fill,
                Tag = "card"
            };
            flow.Controls.Add(new Label
            {
                Text = title,
                Font = boldFont,
                Tag = "accent",
                UseMnemonic = false,
                AutoSize = true,
                MaximumSize = new Size(innerW, 0),
                Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 3)
            });
            flow.Controls.Add(body);
            card.Controls.Add(flow);
            return card;
        }

        var listCtrl = new PeripheralDevicesListControl(devices, innerW)
        {
            Name = "pnlPeripheralDevicesList",
            Margin = ThemePalette.ScalePadding(form, 0, 4, 0, 0)
        };
        var audioCard = BuildCard("cardAudioPeripherals", L.T("Звук и периферия", "Audio & Peripherals", "音频与外设"), listCtrl);
        var nextCard = BuildCard(
            "cardTouchpadSibling",
            L.T("Тачпад", "Touchpad", "触控板"),
            new Label
            {
                Text = L.T("Соседний блок", "Sibling section", "相邻卡片"),
                Font = font,
                AutoSize = true,
                MaximumSize = new Size(innerW, 0)
            });

        stack.Controls.Add(audioCard);
        stack.Controls.Add(nextCard);

        var scrollHost = new ThemedScrollHost(stack)
        {
            Dock = DockStyle.Fill,
            BorderStyle = BorderStyle.None
        };
        form.Controls.Add(scrollHost);
        ThemePalette.Apply(form);
        form.PerformLayout();
        scrollHost.SyncScrollMetrics();
        return form;
    }

    private sealed class PeripheralDevicesListControl : Control
    {
        private readonly IReadOnlyList<BluetoothBatteryDevice> _devices;
        private readonly int _maxWidth;
        private Font _font;

        internal PeripheralDevicesListControl(IReadOnlyList<BluetoothBatteryDevice> devices, int maxWidth)
        {
            _devices = PeripheralBrandBadgePainter.SortDevicesByPriority(devices);
            _maxWidth = Math.Max(120, maxWidth);
            Tag = "keep-color";
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.UserPaint, true);
            _font = CreateFont();
            Size = MeasureTotalSize();
        }

        private float GetScale()
            => ThemePalette.DpiScaleOverrideForTest ?? Math.Max(1f, (DeviceDpi > 0 ? DeviceDpi : 96f) / 96f);

        private Font CreateFont()
            => new("Segoe UI", Math.Max(10f, 11.5f * GetScale()), FontStyle.Regular, GraphicsUnit.Pixel);

        protected override void OnDpiChangedAfterParent(EventArgs e)
        {
            base.OnDpiChangedAfterParent(e);
            var old = _font;
            _font = CreateFont();
            old.Dispose();
            Size = MeasureTotalSize();
            Invalidate();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
                _font.Dispose();
            base.Dispose(disposing);
        }

        internal static int MeasureChipWidth(BluetoothBatteryDevice dev, Font font, int maxWidth, float scale, out string label)
        {
            int iconSz = (int)Math.Ceiling(16f * scale);
            int gap = (int)Math.Ceiling(3.5f * scale);
            label = $"{dev.Name}: {dev.BatteryPercent}%";
            var sz = TextRenderer.MeasureText(label, font, Size.Empty, TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
            int boltW = dev.IsCharging ? (int)Math.Ceiling(6f * scale) + gap : 0;
            int rawW = iconSz + gap + sz.Width + boltW + (int)Math.Ceiling(8f * scale);
            return Math.Min(rawW, Math.Max(iconSz + gap + 24, maxWidth));
        }

        private Size MeasureTotalSize()
        {
            if (_devices.Count == 0)
                return Size.Empty;

            float scale = GetScale();
            int rowH = (int)Math.Ceiling(22f * scale);
            int chipGap = (int)Math.Ceiling(8f * scale);
            int x = 0;
            int rows = 1;
            int maxRowW = 0;
            foreach (var dev in _devices)
            {
                int w = MeasureChipWidth(dev, _font, _maxWidth, scale, out _);
                if (x > 0 && x + w > _maxWidth)
                {
                    rows++;
                    x = 0;
                }
                int rowEnd = x + w;
                if (rowEnd > maxRowW)
                    maxRowW = rowEnd;
                x = rowEnd + chipGap;
            }
            return new Size(Math.Clamp(maxRowW, 1, _maxWidth), Math.Max(rowH, rows * rowH));
        }

        public override Size GetPreferredSize(Size proposedSize) => MeasureTotalSize();

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            var colors = ThemePalette.Current;
            g.Clear(Parent?.BackColor ?? colors.Surface);

            float scale = GetScale();
            int iconSz = (int)Math.Ceiling(16f * scale);
            int gap = (int)Math.Ceiling(3.5f * scale);
            int rowH = (int)Math.Ceiling(22f * scale);
            int chipGap = (int)Math.Ceiling(8f * scale);
            int x = 0;
            int y = 0;
            int availW = Math.Max(1, Width);

            foreach (var dev in _devices)
            {
                int w = MeasureChipWidth(dev, _font, availW, scale, out string label);
                if (x > 0 && x + w > availW)
                {
                    x = 0;
                    y += rowH;
                }

                Color statusTone = dev.IsCharging
                    ? ThemePalette.SuccessColor
                    : dev.BatteryPercent <= PeripheralBrandBadgePainter.CriticalBatteryThresholdPercent
                        ? ThemePalette.DangerColor
                        : dev.BatteryPercent <= PeripheralBrandBadgePainter.LowBatteryThresholdPercent
                            ? ThemePalette.WarningColor
                            : colors.Accent;
                Color textColor = !dev.IsCharging && dev.BatteryPercent <= PeripheralBrandBadgePainter.LowBatteryThresholdPercent
                    ? statusTone
                    : colors.MutedForeground;
                int cx = x;
                int iconY = y + (rowH - iconSz) / 2;

                var brand = PeripheralBrandBadgePainter.ResolveBrand(dev);
                PeripheralBrandBadgePainter.PaintDeviceIcon(
                    g,
                    new RectangleF(cx, iconY, iconSz, iconSz),
                    dev.Kind,
                    brand,
                    dev.BatteryPercent,
                    dev.IsCharging,
                    scale,
                    colors);
                cx += iconSz + gap;

                int boltReserve = dev.IsCharging ? (int)Math.Ceiling(6f * scale) + gap : 0;
                int textAvail = Math.Max(1, (x + w) - cx - boltReserve - (int)Math.Ceiling(2f * scale));
                var sz = TextRenderer.MeasureText(label, _font, Size.Empty, TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
                int drawTextW = Math.Min(sz.Width + 2, textAvail);
                TextRenderer.DrawText(
                    g,
                    label,
                    _font,
                    new Rectangle(cx, y, drawTextW, rowH),
                    textColor,
                    TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
                cx += drawTextW + gap;

                if (dev.IsCharging)
                {
                    int boltW = (int)Math.Ceiling(6f * scale);
                    PeripheralBrandBadgePainter.PaintChargingBolt(g, new RectangleF(cx, iconY, boltW, iconSz), scale, ThemePalette.SuccessColor);
                }

                x += w + chipGap;
            }
        }
    }

    private sealed class HeaderStatusButton : Button
    {
        private bool _statusActive;

        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        internal string? VectorGlyphId { get; set; }

        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        internal bool StatusActive
        {
            get => _statusActive;
            set
            {
                if (_statusActive == value)
                    return;
                _statusActive = value;
                Invalidate();
            }
        }

        protected override void OnPaint(PaintEventArgs pevent)
        {
            base.OnPaint(pevent);
            if (Width < 12 || Height < 12)
                return;

            var g = pevent.Graphics;
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            float scale = Math.Max(1f, DeviceDpi / 96f);

            if (string.Equals(VectorGlyphId, "autostart", StringComparison.Ordinal))
            {
                float szGlyph = Math.Max(11f, Math.Min(Width, Height) * 0.56f);
                var glyphRect = new RectangleF((Width - szGlyph) * 0.5f, (Height - szGlyph) * 0.5f, szGlyph, szGlyph);
                TrayIconFactory.DrawAutostartGlyph(g, glyphRect, ForeColor, ThemePalette.Current.Accent, _statusActive);
            }

            if (_statusActive)
            {
                TrayIconFactory.DrawCornerCheckmark(
                    g,
                    new RectangleF(0f, 0f, Width, Height),
                    ThemePalette.Current.Accent,
                    BackColor,
                    scale);
            }
        }
    }

    private sealed class DeckCardPanel : Panel
    {
        internal DeckCardPanel()
        {
            DoubleBuffered = true;
            SetStyle(
                ControlStyles.AllPaintingInWmPaint
                | ControlStyles.OptimizedDoubleBuffer
                | ControlStyles.UserPaint
                | ControlStyles.ResizeRedraw,
                true);
        }

        protected override void OnDpiChangedAfterParent(EventArgs e)
        {
            base.OnDpiChangedAfterParent(e);
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            if (Width < 12 || Height < 12)
                return;

            var g = e.Graphics;
            var pal = ThemePalette.Current;
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            g.Clear(pal.Background);

            float dpiScale = Math.Max(1f, DeviceDpi / 96f);
            float radius = 8f * dpiScale;
            float accentBarW = Math.Max(3f, 3f * dpiScale);

            var rect = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
            float d = Math.Min(Math.Min(rect.Width, rect.Height), Math.Max(2f, radius * 2f));
            using var path = new System.Drawing.Drawing2D.GraphicsPath();
            path.AddArc(rect.X, rect.Y, d, d, 180, 90);
            path.AddArc(rect.Right - d, rect.Y, d, d, 270, 90);
            path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0, 90);
            path.AddArc(rect.X, rect.Bottom - d, d, d, 90, 90);
            path.CloseFigure();

            using (var fillBr = new SolidBrush(pal.Surface))
                g.FillPath(fillBr, path);

            var saved = g.Save();
            try
            {
                g.SetClip(path, System.Drawing.Drawing2D.CombineMode.Intersect);
                using var barBr = new SolidBrush(Color.FromArgb(pal.IsDark ? 155 : 135, pal.Accent));
                g.FillRectangle(barBr, 0f, 0f, accentBarW + 0.5f, Height);
            }
            finally
            {
                g.Restore(saved);
            }

            using var borderPen = new Pen(Color.FromArgb(pal.IsDark ? 120 : 155, pal.Border), 1f);
            g.DrawPath(borderPen, path);
        }
    }
}
