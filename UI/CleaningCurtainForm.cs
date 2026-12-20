// Copyright (c) MagicTray Contributors. Licensed under GPL-3.0.

using System.Drawing;
using System.Windows.Forms;

namespace MagicTray;

/// <summary>
/// Semi-transparent dark screen overlay for keyboard and screen cleaning mode.
/// Mouse exit button always works; holding Esc for 2.5 s or hitting the safety timeout exits automatically.
/// </summary>
internal sealed class CleaningCurtainForm : Form
{
    private readonly System.Windows.Forms.Timer _tickTimer;
    private readonly ProgressBar _escProgress;
    private readonly Label _lblCountdown;
    private readonly Action _onRequestExit;
    private readonly long _autoExitTick;
    private readonly int _holdEscMs;
    private long _escHoldStartTick;

    internal CleaningCurtainForm(Rectangle bounds, int autoTimeoutSeconds, int holdEscMs, Action onRequestExit)
    {
        _onRequestExit = onRequestExit;
        _holdEscMs = Math.Max(1000, holdEscMs);
        _autoExitTick = Environment.TickCount64 + Math.Clamp(autoTimeoutSeconds, 10, 60) * 1000L;

        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        Bounds = bounds;
        BackColor = Color.FromArgb(12, 16, 22);
        Opacity = 0.88;
        TopMost = true;
        ShowInTaskbar = false;
        AutoScaleMode = AutoScaleMode.Dpi;
        KeyPreview = true;

        var card = new TableLayoutPanel
        {
            ColumnCount = 1,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            BackColor = Color.FromArgb(24, 30, 40),
            Padding = ThemePalette.ScalePadding(this, 24, 18, 24, 18)
        };

        var lblTitle = new Label
        {
            Text = L.T("Режим протирки экрана и клавиатуры", "Screen & Keyboard Cleaning Mode", "屏幕与键盘清洁模式"),
            ForeColor = Color.White,
            Font = ThemePalette.TitleFont,
            AutoSize = true,
            Anchor = AnchorStyles.None,
            Margin = ThemePalette.ScalePadding(this, 0, 0, 0, 8)
        };

        var lblHint = new Label
        {
            Text = L.T(
                "Клавиатура временно заблокирована.\nУдерживайте Esc 2,5 сек или нажмите кнопку мышью для выхода.",
                "Keyboard input is temporarily locked.\nHold Esc for 2.5 s or click the button below to exit.",
                "键盘输入已暂时锁定。\n长按 Esc 键 2.5 秒或点击下方按钮退出。"),
            ForeColor = Color.FromArgb(200, 210, 225),
            TextAlign = ContentAlignment.MiddleCenter,
            AutoSize = true,
            Anchor = AnchorStyles.None,
            Margin = ThemePalette.ScalePadding(this, 0, 0, 0, 10)
        };

        _escProgress = new ProgressBar
        {
            Minimum = 0,
            Maximum = 100,
            Value = 0,
            Width = ThemePalette.Scale(this, 280),
            Height = ThemePalette.Scale(this, 10),
            Anchor = AnchorStyles.None,
            Margin = ThemePalette.ScalePadding(this, 0, 0, 0, 8)
        };

        _lblCountdown = new Label
        {
            ForeColor = Color.FromArgb(148, 163, 184),
            Font = ThemePalette.SmallFont,
            AutoSize = true,
            Anchor = AnchorStyles.None,
            Margin = ThemePalette.ScalePadding(this, 0, 0, 0, 12)
        };

        var btnExit = new Button
        {
            Text = L.T("Выйти (мышью)", "Exit (mouse)", "退出（鼠标点击）"),
            AutoSize = true,
            Anchor = AnchorStyles.None,
            Padding = ThemePalette.ScalePadding(this, 16, 6, 16, 6),
            BackColor = Color.FromArgb(37, 99, 235),
            ForeColor = Color.White,
            FlatStyle = FlatStyle.Flat,
            Margin = new Padding(0)
        };
        btnExit.FlatAppearance.BorderSize = 0;
        btnExit.Click += (_, _) => _onRequestExit();

        card.Controls.Add(lblTitle);
        card.Controls.Add(lblHint);
        card.Controls.Add(_escProgress);
        card.Controls.Add(_lblCountdown);
        card.Controls.Add(btnExit);
        Controls.Add(card);

        void CenterCard()
        {
            card.PerformLayout();
            card.Location = new Point(
                Math.Max(0, (ClientSize.Width - card.Width) / 2),
                Math.Max(0, (ClientSize.Height - card.Height) / 2));
        }
        Load += (_, _) => CenterCard();
        Resize += (_, _) => CenterCard();

        _tickTimer = new System.Windows.Forms.Timer { Interval = 50 };
        _tickTimer.Tick += OnTick;
        _tickTimer.Start();
        UpdateCountdownLabel();
    }

    private void UpdateCountdownLabel()
    {
        long leftMs = Math.Max(0, _autoExitTick - Environment.TickCount64);
        int secs = (int)Math.Ceiling(leftMs / 1000.0);
        _lblCountdown.Text = L.T(
            $"Автовыход через {secs} сек",
            $"Auto-exit in {secs} s",
            $"{secs} 秒后自动退出");
    }

    private void OnTick(object? sender, EventArgs e)
    {
        long now = Environment.TickCount64;
        if (now >= _autoExitTick)
        {
            _onRequestExit();
            return;
        }

        UpdateCountdownLabel();

        // Re-check physical Esc key state to prevent stuck unlock states.
        bool escDown = CentralKeyboardHook.IsEscHeldDuringClean || CentralKeyboardHook.IsKeyDownNow(0x1B);
        if (escDown)
        {
            if (_escHoldStartTick == 0)
                _escHoldStartTick = now;
            int pct = (int)Math.Clamp((now - _escHoldStartTick) * 100L / _holdEscMs, 0, 100);
            _escProgress.Value = pct;
            if (pct >= 100)
                _onRequestExit();
        }
        else
        {
            _escHoldStartTick = 0;
            _escProgress.Value = 0;
        }
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        _tickTimer.Stop();
        _tickTimer.Dispose();
        base.OnFormClosed(e);
    }
}
