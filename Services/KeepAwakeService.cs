using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace MagicTray;

/// <summary>
/// Таймер сна «Уснуть через...»:
/// запрещает преждевременный автоматический сон Windows до окончания обратного отсчёта
/// (ES_CONTINUOUS | ES_SYSTEM_REQUIRED), предупреждает за 1 минуту и по истечении срока
/// переводит ноутбук в спящий режим.
/// </summary>
internal sealed class KeepAwakeService : IDisposable
{
    internal const uint EsContinuous = 0x80000000;
    internal const uint EsSystemRequired = 0x00000001;

    internal static readonly TimeSpan[] PresetDurations =
    [
        TimeSpan.FromMinutes(15),
        TimeSpan.FromMinutes(30),
        TimeSpan.FromHours(1),
        TimeSpan.FromHours(2),
        TimeSpan.FromHours(3)
    ];

    [DllImport("kernel32.dll")]
    private static extern uint SetThreadExecutionState(uint esFlags);

    private readonly System.Windows.Forms.Timer _timer;
    private readonly Action<string>? _notify;
    private readonly Func<DateTime> _utcNow;
    private readonly Action<uint> _setExecutionState;
    private readonly Action _suspendAction;

    private TimeSpan? _selectedDuration;
    private DateTime? _expiresAtUtc;
    private bool _active;
    private bool _preSleepWarningSent;
    private bool _disposed;

    internal KeepAwakeService(
        Action<string>? notify = null,
        Func<DateTime>? utcNow = null,
        Action<uint>? setExecutionState = null,
        Action? suspendAction = null)
    {
        _notify = notify;
        _utcNow = utcNow ?? (() => DateTime.UtcNow);
        _setExecutionState = setExecutionState ?? (flags => _ = SetThreadExecutionState(flags));
        _suspendAction = suspendAction ?? (() => Application.SetSuspendState(PowerState.Suspend, false, false));

        _timer = new System.Windows.Forms.Timer { Interval = 5_000 };
        _timer.Tick += OnTick;
    }

    internal bool IsActive => _active;
    internal TimeSpan? SelectedDuration => _active ? _selectedDuration : null;
    internal DateTime? ExpiresAtLocal => _active && _expiresAtUtc.HasValue ? _expiresAtUtc.Value.ToLocalTime() : null;

    internal TimeSpan? Remaining
    {
        get
        {
            if (!_active || !_expiresAtUtc.HasValue)
                return null;
            var left = _expiresAtUtc.Value - _utcNow();
            return left > TimeSpan.Zero ? left : TimeSpan.Zero;
        }
    }

    internal static bool TryBuildCustomDuration(int hours, int minutes, out TimeSpan duration)
    {
        if (hours is < 0 or > 23 || minutes is < 0 or > 59 || (hours == 0 && minutes == 0))
        {
            duration = TimeSpan.Zero;
            return false;
        }

        duration = new TimeSpan(hours, minutes, 0);
        return true;
    }

    internal void Start(TimeSpan duration)
    {
        if (_disposed) return;

        if (duration < TimeSpan.FromMinutes(1))
            duration = TimeSpan.FromMinutes(1);

        _active = true;
        _selectedDuration = duration;
        _expiresAtUtc = _utcNow() + duration;
        _preSleepWarningSent = duration <= TimeSpan.FromMinutes(2);

        _setExecutionState(EsContinuous | EsSystemRequired);
        _timer.Start();

        string sleepAt = _expiresAtUtc.Value.ToLocalTime().ToString("HH:mm");
        string msg = L.T(
            $"Ноутбук уснёт через {FormatDuration(duration)} (в {sleepAt}). Автосон до конца таймера заблокирован.",
            $"Laptop will sleep in {FormatDuration(duration)} (at {sleepAt}). Idle sleep is blocked until then.",
            $"笔记本将在 {FormatDuration(duration)} 后（{sleepAt}）休眠，倒计时结束前不会自动休眠。");
        _notify?.Invoke(msg);
    }

    internal void Stop(bool silent = false)
    {
        bool wasActive = _active;
        _active = false;
        _selectedDuration = null;
        _expiresAtUtc = null;
        _preSleepWarningSent = false;
        _timer.Stop();

        // Если активен «Режим удалённой работы», сохраняем ES_SYSTEM_REQUIRED для него.
        if (ExtendedTools.RemoteWorkMode.IsEnabled)
            _setExecutionState(EsContinuous | EsSystemRequired);
        else
            _setExecutionState(EsContinuous);

        if (wasActive && !silent)
        {
            _notify?.Invoke(L.T(
                "Таймер сна отменён.",
                "Sleep timer cancelled.",
                "定时休眠已取消。"));
        }
    }

    internal void CancelOnResume()
    {
        if (_active)
            Stop(silent: true);
    }

    internal void CheckTick()
    {
        if (!SessionContext.IsActiveConsoleSession())
            return;

        if (!_active || !_expiresAtUtc.HasValue)
        {
            _timer.Stop();
            return;
        }

        var remaining = _expiresAtUtc.Value - _utcNow();
        if (remaining <= TimeSpan.Zero)
        {
            _active = false;
            _selectedDuration = null;
            _expiresAtUtc = null;
            _preSleepWarningSent = false;
            _timer.Stop();

            _setExecutionState(EsContinuous);
            AppLog.Info("Sleep timer expired — initiating system suspend.");
            try
            {
                _suspendAction();
            }
            catch (Exception ex)
            {
                AppLog.Error("Sleep timer suspend failed", ex);
                _notify?.Invoke(L.T(
                    $"Не удалось перевести ноутбук в спящий режим: {ex.Message}",
                    $"Failed to put laptop to sleep: {ex.Message}",
                    $"无法使笔记本进入休眠：{ex.Message}"));
            }
            return;
        }

        if (!_preSleepWarningSent && remaining <= TimeSpan.FromMinutes(1))
        {
            _preSleepWarningSent = true;
            _notify?.Invoke(L.T(
                "Ноутбук уснёт через 1 минуту (отменить можно в меню трея).",
                "Laptop will sleep in 1 minute (cancel from the tray menu).",
                "笔记本将在 1 分钟后休眠（可在托盘菜单取消）。"));
        }
    }

    private void OnTick(object? sender, EventArgs e) => CheckTick();

    internal static TimeSpan? ShowCustomDurationDialog(IWin32Window? owner = null, TimeSpan? initial = null)
    {
        int totalMins = initial.HasValue && initial.Value >= TimeSpan.FromMinutes(1)
            ? Math.Clamp((int)Math.Round(initial.Value.TotalMinutes), 1, 23 * 60 + 59)
            : 45;
        int initHours = totalMins / 60;
        int initMinutes = totalMins % 60;

        using var form = new Form
        {
            Text = L.T("Таймер сна — своё время", "Sleep Timer — Custom Time", "定时休眠 — 自定义时间"),
            FormBorderStyle = FormBorderStyle.FixedDialog,
            MaximizeBox = false,
            MinimizeBox = false,
            ShowInTaskbar = false,
            TopMost = owner is null,
            StartPosition = FormStartPosition.CenterScreen,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink
        };
        form.Padding = ThemePalette.ScalePadding(form, 14);

        var root = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink
        };

        var lblDesc = new Label
        {
            Text = L.T(
                "До истечения времени ноутбук не уснёт автоматически, а по окончании сразу уйдёт в сон.",
                "Idle sleep stays blocked until the countdown ends, then the laptop enters sleep automatically.",
                "倒计时结束前阻止自动休眠，到时将自动进入睡眠模式。"),
            Font = ThemePalette.SmallFont,
            Tag = "muted",
            AutoSize = true,
            MaximumSize = new Size(ThemePalette.Scale(form, 340), 0),
            Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 10)
        };
        root.Controls.Add(lblDesc);

        var inputs = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            AutoSize = true,
            Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 8)
        };

        var nudHours = new NumericUpDown
        {
            Minimum = 0,
            Maximum = 23,
            Value = initHours,
            Width = ThemePalette.Scale(form, 58),
            Margin = ThemePalette.ScalePadding(form, 0, 0, 4, 0)
        };
        var lblH = new Label
        {
            Text = L.T("ч", "h", "小时"),
            AutoSize = true,
            Margin = ThemePalette.ScalePadding(form, 0, 4, 12, 0)
        };
        var nudMinutes = new NumericUpDown
        {
            Minimum = 0,
            Maximum = 59,
            Value = initMinutes,
            Width = ThemePalette.Scale(form, 58),
            Margin = ThemePalette.ScalePadding(form, 0, 0, 4, 0)
        };
        var lblM = new Label
        {
            Text = L.T("мин", "min", "分钟"),
            AutoSize = true,
            Margin = ThemePalette.ScalePadding(form, 0, 4, 0, 0)
        };
        inputs.Controls.AddRange([nudHours, lblH, nudMinutes, lblM]);
        root.Controls.Add(inputs);

        var lblPreview = new Label
        {
            Font = ThemePalette.SmallFont,
            AutoSize = true,
            Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 10)
        };
        root.Controls.Add(lblPreview);

        var buttons = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.RightToLeft,
            WrapContents = false,
            AutoSize = true,
            Dock = DockStyle.Fill,
            Margin = new Padding(0)
        };
        var btnCancel = new Button
        {
            Text = L.T("Отмена", "Cancel", "取消"),
            AutoSize = true,
            Padding = ThemePalette.ScalePadding(form, 12, 3, 12, 3),
            DialogResult = DialogResult.Cancel
        };
        var btnOk = new Button
        {
            Text = L.T("Запустить", "Start", "启动"),
            Tag = "primary",
            AutoSize = true,
            Padding = ThemePalette.ScalePadding(form, 14, 3, 14, 3),
            Margin = ThemePalette.ScalePadding(form, 0, 0, 8, 0),
            DialogResult = DialogResult.OK
        };
        buttons.Controls.AddRange([btnCancel, btnOk]);
        root.Controls.Add(buttons);

        TimeSpan selected = TimeSpan.Zero;
        void UpdatePreview()
        {
            bool valid = TryBuildCustomDuration((int)nudHours.Value, (int)nudMinutes.Value, out var dur);
            selected = dur;
            btnOk.Enabled = valid;
            if (valid)
            {
                string targetTime = (DateTime.Now + dur).ToString("HH:mm");
                lblPreview.Text = L.T(
                    $"Сон через {FormatDuration(dur)} (примерно в {targetTime})",
                    $"Sleep in {FormatDuration(dur)} (at ~{targetTime})",
                    $"将在 {FormatDuration(dur)} 后（约 {targetTime}）休眠");
                lblPreview.Tag = "accent";
            }
            else
            {
                lblPreview.Text = L.T(
                    "Укажите время не менее 1 минуты.",
                    "Enter at least 1 minute.",
                    "请至少设置 1 分钟。");
                lblPreview.Tag = "muted";
            }
            ThemePalette.Apply(lblPreview);
        }

        nudHours.ValueChanged += (_, _) => UpdatePreview();
        nudMinutes.ValueChanged += (_, _) => UpdatePreview();

        form.Controls.Add(root);
        form.AcceptButton = btnOk;
        form.CancelButton = btnCancel;
        ThemePalette.Apply(form);
        UpdatePreview();
        ThemePalette.ClampFormToWorkingArea(form);

        return ThemePalette.ShowDialogSafe(form, owner) == DialogResult.OK && selected > TimeSpan.Zero
            ? selected
            : null;
    }

    internal static string FormatDuration(TimeSpan duration)
    {
        int totalMinutes = Math.Max(1, (int)Math.Ceiling(duration.TotalMinutes));
        if (totalMinutes < 60)
            return L.T($"{totalMinutes} мин", $"{totalMinutes} min", $"{totalMinutes} 分钟");

        int hours = totalMinutes / 60;
        int mins = totalMinutes % 60;
        return mins == 0
            ? L.T($"{hours} ч", $"{hours} h", $"{hours} 小时")
            : L.T($"{hours} ч {mins} мин", $"{hours}h {mins}m", $"{hours} 小时 {mins} 分钟");
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _timer.Stop();
        _timer.Dispose();
        if (_active)
            Stop(silent: true);
    }
}
