// Copyright (c) MagicTray Contributors. Licensed under GPL-3.0.

using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.CompilerServices;
using System.Windows.Forms;

namespace MagicTray;

/// <summary>
/// Draws optional, DPI-scaled vector shield indicators on controls that require
/// administrator rights when MagicTray runs unelevated without a helper task.
/// </summary>
internal static class AdminBadgePainter
{
    private static readonly ConditionalWeakTable<Button, CornerShieldAttachment> AttachedButtons = new();

    internal static Func<bool>? ShouldShowOverrideForTest { get; set; }

    internal static bool ShouldShowAdminBadges()
    {
        if (ShouldShowOverrideForTest is { } testOverride)
            return testOverride();

        return HardwareSettings.ShowAdminBadges
               && !ExtendedTools.IsAdmin()
               && !PrivilegedHardware.AreTasksAvailable();
    }

    internal static string DefaultAdminBadgeTooltip => L.T(
        "Требуются права администратора (может появиться запрос UAC).",
        "Requires administrator rights (UAC prompt may appear).",
        "需要管理员权限（可能会弹出 UAC 提示）。");

    private sealed class CornerShieldAttachment
    {
        public bool Enabled;
        public bool ForceShow;
    }

    /// <summary>
    /// Refreshes corner shield visibility immediately on all currently live buttons
    /// (for example, while the Control Deck stays open and Appearance settings change).
    /// </summary>
    internal static void RefreshAttachedShields()
    {
        bool show = ShouldShowAdminBadges();
        foreach (var kvp in AttachedButtons)
        {
            var btn = kvp.Key;
            var state = kvp.Value;
            if (btn.IsDisposed || btn.Disposing)
                continue;

            bool next = state.ForceShow || show;
            if (state.Enabled == next)
                continue;

            state.Enabled = next;
            try
            {
                if (btn.InvokeRequired)
                    btn.BeginInvoke(() => { if (!btn.IsDisposed) btn.Invalidate(); });
                else
                    btn.Invalidate();
            }
            catch (ObjectDisposedException) { }
            catch (InvalidOperationException) { }
        }
    }

    /// <summary>
    /// Attaches a tiny vector shield outline to the top-right corner of a button
    /// without shifting its text or increasing its layout size.
    /// </summary>
    internal static void AttachCornerShield(Button button, bool forceShow = false)
    {
        if (button.IsDisposed)
            return;

        bool visible = forceShow || ShouldShowAdminBadges();
        if (AttachedButtons.TryGetValue(button, out var existing))
        {
            existing.ForceShow = forceShow;
            existing.Enabled = visible;
            button.Invalidate();
            return;
        }

        var state = new CornerShieldAttachment { Enabled = visible, ForceShow = forceShow };
        AttachedButtons.Add(button, state);
        button.Paint += (s, e) =>
        {
            if (!state.Enabled || s is not Button btn || btn.IsDisposed)
                return;

            float scale = Math.Max(1f, (btn.DeviceDpi > 0 ? btn.DeviceDpi : 96f) / 96f);
            float w = 8f * scale;
            float h = 9.5f * scale;
            float x = btn.ClientSize.Width - w - (2.5f * scale);
            float y = 2f * scale;
            if (x < 0)
                return;

            DrawShieldOutline(e.Graphics, new RectangleF(x, y, w, h), scale, btn.Enabled);
        };
        if (visible)
            button.Invalidate();
    }

    /// <summary>
    /// Creates a compact 14x14 (at 96 DPI) vector shield with an "A" glyph inside
    /// for profile and scenario editor rows requiring administrator privileges.
    /// </summary>
    internal static Control? CreateShieldAIndicator(Control ownerForDpi, ToolTip? tip = null, string? tipText = null)
    {
        if (!ShouldShowAdminBadges())
            return null;

        int px = ThemePalette.Scale(ownerForDpi, 14);
        var box = new PictureBox
        {
            Size = new Size(px, px),
            SizeMode = PictureBoxSizeMode.Normal,
            BackColor = Color.Transparent,
            Margin = ThemePalette.ScalePadding(ownerForDpi, 4, 0, 0, 0),
            Cursor = Cursors.Help,
            Tag = "admin_badge_a"
        };
        box.Paint += (s, e) =>
        {
            if (s is not Control ctrl || ctrl.IsDisposed)
                return;
            float scale = Math.Max(1f, (ctrl.DeviceDpi > 0 ? ctrl.DeviceDpi : 96f) / 96f);
            var rect = new RectangleF(1f * scale, 0.8f * scale, ctrl.Width - (2f * scale), ctrl.Height - (1.6f * scale));
            DrawShieldWithA(e.Graphics, rect, scale, ctrl.Enabled);
        };
        tip?.SetToolTip(box, string.IsNullOrWhiteSpace(tipText) ? DefaultAdminBadgeTooltip : tipText);
        return box;
    }

    internal static void DrawShieldOutline(Graphics g, RectangleF bounds, float scale, bool enabled = true)
    {
        var prevSmooth = g.SmoothingMode;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        try
        {
            using var path = BuildShieldPath(bounds);
            var accent = ThemePalette.Current.Accent;
            var color = enabled ? Color.FromArgb(220, accent) : Color.FromArgb(120, ThemePalette.Current.MutedForeground);
            using var fill = new SolidBrush(Color.FromArgb(enabled ? 36 : 18, accent));
            using var pen = new Pen(color, Math.Max(1f, 1.15f * scale));
            g.FillPath(fill, path);
            g.DrawPath(pen, path);
        }
        finally
        {
            g.SmoothingMode = prevSmooth;
        }
    }

    internal static void DrawShieldWithA(Graphics g, RectangleF bounds, float scale, bool enabled = true)
    {
        var prevSmooth = g.SmoothingMode;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        try
        {
            using var path = BuildShieldPath(bounds);
            var accent = ThemePalette.Current.Accent;
            var stroke = enabled ? accent : ThemePalette.Current.MutedForeground;
            using var fill = new SolidBrush(Color.FromArgb(enabled ? 46 : 24, stroke));
            using var pen = new Pen(stroke, Math.Max(1f, 1.2f * scale));
            g.FillPath(fill, path);
            g.DrawPath(pen, path);

            float fontPx = Math.Max(7f, 8.2f * scale);
            using var font = new Font("Segoe UI", fontPx, FontStyle.Bold, GraphicsUnit.Pixel);
            using var textBrush = new SolidBrush(enabled ? ThemePalette.Current.Foreground : ThemePalette.Current.MutedForeground);
            using var fmt = new StringFormat
            {
                Alignment = StringAlignment.Center,
                LineAlignment = StringAlignment.Center
            };
            var textRect = new RectangleF(bounds.X, bounds.Y - (0.3f * scale), bounds.Width, bounds.Height);
            g.DrawString("A", font, textBrush, textRect, fmt);
        }
        finally
        {
            g.SmoothingMode = prevSmooth;
        }
    }

    private static GraphicsPath BuildShieldPath(RectangleF b)
    {
        float x = b.X;
        float y = b.Y;
        float w = b.Width;
        float h = b.Height;
        float cx = x + w * 0.5f;

        var path = new GraphicsPath();
        path.AddLine(cx, y, x + w * 0.92f, y + h * 0.17f);
        path.AddLine(x + w * 0.92f, y + h * 0.17f, x + w * 0.86f, y + h * 0.56f);
        path.AddBezier(
            x + w * 0.86f, y + h * 0.56f,
            x + w * 0.80f, y + h * 0.78f,
            x + w * 0.65f, y + h * 0.90f,
            cx, y + h * 0.98f);
        path.AddBezier(
            cx, y + h * 0.98f,
            x + w * 0.35f, y + h * 0.90f,
            x + w * 0.20f, y + h * 0.78f,
            x + w * 0.14f, y + h * 0.56f);
        path.AddLine(x + w * 0.14f, y + h * 0.56f, x + w * 0.08f, y + h * 0.17f);
        path.CloseFigure();
        return path;
    }
}
