// Copyright (c) MagicTray Contributors. Licensed under GPL-3.0.

using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace MagicTray;

/// <summary>
/// Unified GDI+ vector icon renderer for wireless peripherals (single styled icon per device)
/// plus priority sorting and overflow "+N" planning.
/// Pure vector drawing, Multi-DPI (96–200%), light/dark theme adaptive, zero external assets.
/// </summary>
internal static class PeripheralBrandBadgePainter
{
    internal const int LowBatteryThresholdPercent = 20;
    internal const int CriticalBatteryThresholdPercent = 10;

    internal readonly record struct PeripheralStripPlan(
        IReadOnlyList<BluetoothBatteryDevice> VisibleDevices,
        int HiddenCount,
        bool HasLowBatteryHidden,
        bool HasCriticalBatteryHidden,
        int RequiredWidth);

    internal static PeripheralBrand ResolveBrand(BluetoothBatteryDevice dev)
        => dev.Brand != PeripheralBrand.Unknown
            ? dev.Brand
            : BluetoothBatteryService.DetectBrand(dev.DeviceInstanceId, dev.Name);

    internal static Color GetBrandAccent(PeripheralBrand brand, bool isDark) => brand switch
    {
        PeripheralBrand.Logitech => isDark ? Color.FromArgb(0, 184, 252) : Color.FromArgb(0, 132, 209),
        PeripheralBrand.Razer => isDark ? Color.FromArgb(68, 214, 44) : Color.FromArgb(22, 163, 74),
        PeripheralBrand.Sony => isDark ? Color.FromArgb(226, 232, 240) : Color.FromArgb(30, 41, 59),
        PeripheralBrand.Apple => isDark ? Color.FromArgb(241, 245, 249) : Color.FromArgb(39, 39, 42),
        PeripheralBrand.Samsung => isDark ? Color.FromArgb(96, 165, 250) : Color.FromArgb(20, 40, 160),
        PeripheralBrand.SteelSeries => isDark ? Color.FromArgb(255, 112, 46) : Color.FromArgb(234, 88, 12),
        PeripheralBrand.HyperX => isDark ? Color.FromArgb(248, 81, 73) : Color.FromArgb(220, 38, 38),
        PeripheralBrand.AsusRog => isDark ? Color.FromArgb(255, 64, 96) : Color.FromArgb(200, 24, 52),
        PeripheralBrand.Microsoft => isDark ? Color.FromArgb(74, 222, 128) : Color.FromArgb(16, 124, 16),
        PeripheralBrand.Honor => isDark ? Color.FromArgb(56, 189, 248) : Color.FromArgb(2, 132, 199),
        PeripheralBrand.Huawei => isDark ? Color.FromArgb(248, 113, 113) : Color.FromArgb(207, 10, 44),
        _ => isDark ? Color.FromArgb(148, 163, 184) : Color.FromArgb(71, 85, 105)
    };

    internal static Color ResolveIconStrokeColor(
        PeripheralBrand brand,
        int batteryPercent,
        bool isCharging,
        ThemeColors colors)
    {
        if (brand != PeripheralBrand.Unknown)
            return GetBrandAccent(brand, colors.IsDark);

        return isCharging
            ? ThemePalette.SuccessColor
            : batteryPercent <= CriticalBatteryThresholdPercent
                ? ThemePalette.DangerColor
                : batteryPercent <= LowBatteryThresholdPercent
                    ? ThemePalette.WarningColor
                    : colors.Accent;
    }

    internal static IReadOnlyList<BluetoothBatteryDevice> SortDevicesByPriority(IReadOnlyList<BluetoothBatteryDevice> devices)
        => devices.Count <= 1 ? devices : devices.OrderBy(d => d.BatteryPercent).ToList();

    internal static PeripheralStripPlan ComputeHoverStripPlan(
        IReadOnlyList<BluetoothBatteryDevice> devices,
        int availableWidthPx,
        Func<BluetoothBatteryDevice, int> measureItemWidth,
        int separatorWidthPx,
        int overflowGapPx,
        Func<int, int> measureOverflowBadgeWidth)
    {
        if (devices.Count == 0)
            return new PeripheralStripPlan([], 0, false, false, 0);

        var sorted = SortDevicesByPriority(devices);
        int[] widths = new int[sorted.Count];
        for (int i = 0; i < sorted.Count; i++)
            widths[i] = Math.Max(0, measureItemWidth(sorted[i]));

        int limit = Math.Max(1, availableWidthPx);
        for (int k = sorted.Count; k >= 1; k--)
        {
            int totalW = 0;
            for (int i = 0; i < k; i++)
            {
                if (i > 0)
                    totalW += separatorWidthPx;
                totalW += widths[i];
            }

            int hidden = sorted.Count - k;
            if (hidden > 0)
                totalW += overflowGapPx + Math.Max(0, measureOverflowBadgeWidth(hidden));

            if (totalW <= limit || k == 1)
            {
                bool hasLow = false;
                bool hasCrit = false;
                for (int i = k; i < sorted.Count; i++)
                {
                    var d = sorted[i];
                    if (d.IsCharging)
                        continue;
                    if (d.BatteryPercent <= CriticalBatteryThresholdPercent)
                    {
                        hasCrit = true;
                        hasLow = true;
                        break;
                    }
                    if (d.BatteryPercent <= LowBatteryThresholdPercent)
                        hasLow = true;
                }

                var visible = k == sorted.Count ? sorted : sorted.Take(k).ToList();
                return new PeripheralStripPlan(visible, hidden, hasLow, hasCrit, totalW);
            }
        }

        return new PeripheralStripPlan([sorted[0]], sorted.Count - 1, false, false, widths[0]);
    }

    internal static Size MeasureOverflowBadgeSize(int hiddenCount, Font font, float scale)
    {
        string text = $"+{hiddenCount}";
        var sz = TextRenderer.MeasureText(text, font, Size.Empty, TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
        int padX = Math.Max(4, (int)Math.Ceiling(4.5f * scale));
        int padY = Math.Max(1, (int)Math.Ceiling(1.5f * scale));
        return new Size(sz.Width + (padX * 2), sz.Height + (padY * 2));
    }

    internal static void PaintOverflowBadge(
        Graphics g,
        RectangleF bounds,
        int hiddenCount,
        bool hasLowBatteryHidden,
        bool hasCriticalBatteryHidden,
        Font font,
        float scale,
        ThemeColors colors)
    {
        Color tone = hasCriticalBatteryHidden
            ? ThemePalette.DangerColor
            : hasLowBatteryHidden
                ? ThemePalette.WarningColor
                : colors.MutedForeground;

        int bgAlpha = hasCriticalBatteryHidden || hasLowBatteryHidden
            ? (colors.IsDark ? 56 : 34)
            : (colors.IsDark ? 36 : 22);
        int borderAlpha = hasCriticalBatteryHidden || hasLowBatteryHidden
            ? (colors.IsDark ? 185 : 145)
            : (colors.IsDark ? 105 : 80);

        using (var path = CreateRoundRect(bounds, 4.0f * scale))
        using (var fill = new SolidBrush(Color.FromArgb(bgAlpha, tone)))
        using (var pen = new Pen(Color.FromArgb(borderAlpha, tone), Math.Max(0.9f, 0.9f * scale)))
        {
            g.FillPath(fill, path);
            g.DrawPath(pen, path);
        }

        var rect = new Rectangle(
            (int)Math.Floor(bounds.X),
            (int)Math.Floor(bounds.Y),
            Math.Max(1, (int)Math.Ceiling(bounds.Width)),
            Math.Max(1, (int)Math.Ceiling(bounds.Height)));
        TextRenderer.DrawText(
            g,
            $"+{hiddenCount}",
            font,
            rect,
            tone,
            TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
    }

    private static GraphicsPath CreateRoundRect(RectangleF r, float radius)
    {
        var path = new GraphicsPath();
        float d = Math.Min(radius * 2f, Math.Min(r.Width, r.Height));
        if (d <= 0.1f)
        {
            path.AddRectangle(r);
            return path;
        }
        path.AddArc(r.X, r.Y, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    /// <summary>
    /// Draws a single unified device icon combining the recognizable device silhouette
    /// with optional brand accent color and compact micro-mark inside the body.
    /// </summary>
    internal static void PaintDeviceIcon(
        Graphics g,
        RectangleF bounds,
        BluetoothDeviceKind kind,
        PeripheralBrand brand,
        int batteryPercent,
        bool isCharging,
        float scale,
        ThemeColors colors)
    {
        bool hasBrand = brand != PeripheralBrand.Unknown;
        Color tone = ResolveIconStrokeColor(brand, batteryPercent, isCharging, colors);
        Color detailColor = hasBrand ? tone : colors.MutedForeground;

        using var fill = new SolidBrush(Color.FromArgb(colors.IsDark ? (hasBrand ? 52 : 42) : (hasBrand ? 32 : 24), tone));
        using var solid = new SolidBrush(tone);
        using var pen = new Pen(tone, Math.Max(1.05f, 1.15f * scale))
        {
            StartCap = LineCap.Round,
            EndCap = LineCap.Round,
            LineJoin = LineJoin.Round
        };
        using var detailPen = new Pen(detailColor, Math.Max(0.95f, 1.0f * scale))
        {
            StartCap = LineCap.Round,
            EndCap = LineCap.Round,
            LineJoin = LineJoin.Round
        };

        float bx = bounds.X;
        float by = bounds.Y;
        float bw = bounds.Width;
        float bh = bounds.Height;

        switch (kind)
        {
            case BluetoothDeviceKind.Headphones:
            {
                if (brand == PeripheralBrand.Apple)
                {
                    PaintAirPodsSilhouette(g, bounds, scale, fill, pen, solid);
                    break;
                }

                float arcPad = 1.6f * scale;
                float arcW = bw - (arcPad * 2f);
                float arcH = bh * 0.78f;
                g.DrawArc(pen, bx + arcPad, by + (1.1f * scale), arcW, arcH, 180, 180);

                float cupW = Math.Max(2.6f, bw * 0.25f);
                float cupH = bh * 0.46f;
                float cupY = by + (bh * 0.44f);
                var leftCup = new RectangleF(bx + (0.9f * scale), cupY, cupW, cupH);
                var rightCup = new RectangleF(bx + bw - (0.9f * scale) - cupW, cupY, cupW, cupH);
                float cupRadius = brand is PeripheralBrand.Razer or PeripheralBrand.AsusRog ? 0.85f * scale : 1.3f * scale;
                using (var lp = CreateRoundRect(leftCup, cupRadius))
                {
                    g.FillPath(fill, lp);
                    g.DrawPath(pen, lp);
                }
                using (var rp = CreateRoundRect(rightCup, cupRadius))
                {
                    g.FillPath(fill, rp);
                    g.DrawPath(pen, rp);
                }

                if (hasBrand)
                {
                    PaintBrandMicroMark(g, brand, kind, bx + (bw * 0.50f), by + (bh * 0.63f), bw * 0.19f, scale, tone);
                }
                else
                {
                    g.DrawLine(detailPen, leftCup.Right + (0.25f * scale), cupY + (1.1f * scale), leftCup.Right + (0.25f * scale), cupY + cupH - (1.1f * scale));
                    g.DrawLine(detailPen, rightCup.Left - (0.25f * scale), cupY + (1.1f * scale), rightCup.Left - (0.25f * scale), cupY + cupH - (1.1f * scale));
                }
                break;
            }
            case BluetoothDeviceKind.Mouse:
            {
                float mw = bw * 0.68f;
                float mh = bh * 0.88f;
                var body = new RectangleF(bx + ((bw - mw) * 0.5f), by + ((bh - mh) * 0.5f), mw, mh);
                float radius = brand is PeripheralBrand.Razer or PeripheralBrand.AsusRog ? mw * 0.22f : mw * 0.48f;
                using (var bp = CreateRoundRect(body, radius))
                {
                    g.FillPath(fill, bp);
                    g.DrawPath(pen, bp);
                }

                float seamY = body.Top + (body.Height * 0.35f);
                g.DrawLine(detailPen, body.Left + (0.8f * scale), seamY, body.Right - (0.8f * scale), seamY);
                float cx = body.Left + (body.Width * 0.5f);

                if (brand == PeripheralBrand.Logitech)
                {
                    // Clean Logitech silhouette: crisp accent scroll wheel without cramped inner glyph.
                    float wheelW = Math.Max(1.8f, body.Width * 0.24f);
                    float wheelH = Math.Max(2.8f, body.Height * 0.24f);
                    var wheelRect = new RectangleF(cx - (wheelW * 0.5f), body.Top + (body.Height * 0.14f), wheelW, wheelH);
                    using var wheelPath = CreateRoundRect(wheelRect, wheelW * 0.5f);
                    g.FillPath(solid, wheelPath);
                }
                else
                {
                    g.DrawLine(pen, cx, body.Top + (1.4f * scale), cx, seamY + (0.6f * scale));
                    if (hasBrand)
                        PaintBrandMicroMark(g, brand, kind, cx, body.Top + (body.Height * 0.67f), body.Width * 0.28f, scale, tone);
                }
                break;
            }
            case BluetoothDeviceKind.Keyboard:
            {
                float padX = 0.7f * scale;
                float kw = bw - (padX * 2f);
                float kh = bh * 0.66f;
                var chassis = new RectangleF(bx + padX, by + ((bh - kh) * 0.5f), kw, kh);
                float radius = brand is PeripheralBrand.Razer or PeripheralBrand.AsusRog ? 1.1f * scale : 1.7f * scale;
                using (var kp = CreateRoundRect(chassis, radius))
                {
                    g.FillPath(fill, kp);
                    g.DrawPath(pen, kp);
                }

                float row1Y = chassis.Top + (chassis.Height * 0.30f);
                float row2Y = chassis.Top + (chassis.Height * 0.56f);
                float keySz = Math.Max(1.1f, 1.3f * scale);
                int keyCols = hasBrand ? 3 : 4;
                for (int k = 0; k < keyCols; k++)
                {
                    float frac = hasBrand ? (0.16f + (k * 0.18f)) : (0.18f + (k * 0.21f));
                    float kx = chassis.Left + (chassis.Width * frac) - (keySz * 0.5f);
                    g.FillRectangle(solid, kx, row1Y - (keySz * 0.5f), keySz, keySz);
                    g.FillRectangle(solid, kx, row2Y - (keySz * 0.5f), keySz, keySz);
                }

                float spaceY = chassis.Top + (chassis.Height * 0.78f);
                float spaceRight = hasBrand ? chassis.Left + (chassis.Width * 0.58f) : chassis.Right - (chassis.Width * 0.24f);
                g.DrawLine(detailPen, chassis.Left + (chassis.Width * 0.18f), spaceY, spaceRight, spaceY);

                if (hasBrand)
                    PaintBrandMicroMark(g, brand, kind, chassis.Right - (chassis.Width * 0.21f), chassis.Top + (chassis.Height * 0.54f), chassis.Height * 0.28f, scale, tone);
                break;
            }
            case BluetoothDeviceKind.Gamepad:
            {
                float cy = by + (bh * 0.48f);
                float padX = 0.8f * scale;
                float bodyH = bh * 0.52f;
                float bodyTop = cy - (bodyH * 0.54f);
                var body = new RectangleF(bx + padX, bodyTop, bw - (padX * 2f), bodyH);
                float bodyRadius = brand is PeripheralBrand.Razer or PeripheralBrand.AsusRog ? bodyH * 0.24f : bodyH * 0.42f;
                using (var gp = CreateRoundRect(body, bodyRadius))
                {
                    g.FillPath(fill, gp);
                    g.DrawPath(pen, gp);
                }

                float gripW = bw * 0.25f;
                float gripH = bh * 0.31f;
                float gripTop = body.Bottom - (1.4f * scale);
                using (var lg = CreateRoundRect(new RectangleF(body.Left + (0.4f * scale), gripTop, gripW, gripH), 1.1f * scale))
                {
                    g.FillPath(fill, lg);
                    g.DrawPath(pen, lg);
                }
                using (var rg = CreateRoundRect(new RectangleF(body.Right - gripW - (0.4f * scale), gripTop, gripW, gripH), 1.1f * scale))
                {
                    g.FillPath(fill, rg);
                    g.DrawPath(pen, rg);
                }

                float dpx = body.Left + (body.Width * 0.23f);
                float dpy = body.Top + (body.Height * 0.50f);
                float dpr = 1.25f * scale;
                g.DrawLine(detailPen, dpx - dpr, dpy, dpx + dpr, dpy);
                g.DrawLine(detailPen, dpx, dpy - dpr, dpx, dpy + dpr);

                float dotSz = Math.Max(1.25f, 1.45f * scale);
                g.FillEllipse(solid, body.Left + (body.Width * 0.72f), dpy - (dotSz * 0.5f) - (0.7f * scale), dotSz, dotSz);
                g.FillEllipse(solid, body.Left + (body.Width * 0.82f), dpy - (dotSz * 0.5f) + (0.7f * scale), dotSz, dotSz);

                if (hasBrand)
                    PaintBrandMicroMark(g, brand, kind, body.Left + (body.Width * 0.50f), body.Top + (body.Height * 0.52f), body.Height * 0.28f, scale, tone);
                break;
            }
            default:
            {
                float padX = 0.8f * scale;
                float tipW = Math.Max(1.5f, 1.9f * scale);
                float shW = bw - (padX * 2f) - tipW - (0.6f * scale);
                float shH = bh * 0.54f;
                float shY = by + ((bh - shH) * 0.5f);
                var shell = new RectangleF(bx + padX, shY, shW, shH);
                using (var sp = CreateRoundRect(shell, 1.4f * scale))
                {
                    g.FillPath(fill, sp);
                    g.DrawPath(pen, sp);
                }

                float innerPad = Math.Max(1.2f, 1.5f * scale);
                float frac = Math.Clamp(batteryPercent / 100f, 0.12f, 1f);
                float fillW = Math.Max(1.6f, (shell.Width - (innerPad * 2f)) * frac);
                float fillH = Math.Max(1.6f, shell.Height - (innerPad * 2f));
                g.FillRectangle(solid, shell.Left + innerPad, shell.Top + innerPad, fillW, fillH);

                float capH = shH * 0.44f;
                g.FillRectangle(solid, shell.Right + (0.5f * scale), shY + ((shH - capH) * 0.5f), tipW, capH);

                if (hasBrand)
                    PaintBrandMicroMark(g, brand, kind, shell.Left + (shell.Width * 0.50f), shell.Top + (shell.Height * 0.50f), shH * 0.24f, scale, colors.IsDark ? Color.FromArgb(20, 24, 32) : Color.White);
                break;
            }
        }
    }

    private static void PaintAirPodsSilhouette(
        Graphics g,
        RectangleF bounds,
        float scale,
        Brush fill,
        Pen pen,
        Brush solid)
    {
        float bx = bounds.X;
        float by = bounds.Y;
        float bw = bounds.Width;
        float bh = bounds.Height;

        float headW = bw * 0.31f;
        float headH = bh * 0.33f;
        float stemW = Math.Max(1.5f, bw * 0.11f);
        float stemH = bh * 0.48f;
        float topY = by + (bh * 0.16f);

        // Left earbud + stem
        var leftHead = new RectangleF(bx + (bw * 0.14f), topY, headW, headH);
        var leftStem = new RectangleF(leftHead.Left + (headW * 0.22f), leftHead.Bottom - (1.0f * scale), stemW, stemH);
        using (var lh = CreateRoundRect(leftHead, headH * 0.48f))
        using (var ls = CreateRoundRect(leftStem, stemW * 0.45f))
        {
            g.FillPath(fill, ls);
            g.DrawPath(pen, ls);
            g.FillPath(fill, lh);
            g.DrawPath(pen, lh);
        }

        // Right earbud + stem
        var rightHead = new RectangleF(bx + bw - (bw * 0.14f) - headW, topY + (0.6f * scale), headW, headH);
        var rightStem = new RectangleF(rightHead.Right - (headW * 0.22f) - stemW, rightHead.Bottom - (1.0f * scale), stemW, stemH - (0.6f * scale));
        using (var rh = CreateRoundRect(rightHead, headH * 0.48f))
        using (var rs = CreateRoundRect(rightStem, stemW * 0.45f))
        {
            g.FillPath(fill, rs);
            g.DrawPath(pen, rs);
            g.FillPath(fill, rh);
            g.DrawPath(pen, rh);
        }

        // Small speaker grille dots to reinforce AirPods silhouette at 100% DPI
        float dot = Math.Max(1.1f, 1.25f * scale);
        g.FillEllipse(solid, leftHead.Left + (headW * 0.24f), leftHead.Top + (headH * 0.36f), dot, dot);
        g.FillEllipse(solid, rightHead.Right - (headW * 0.24f) - dot, rightHead.Top + (headH * 0.36f), dot, dot);
    }

    private static void PaintBrandMicroMark(
        Graphics g,
        PeripheralBrand brand,
        BluetoothDeviceKind kind,
        float cx,
        float cy,
        float r,
        float scale,
        Color accent)
    {
        float u = Math.Max(1.7f, r);
        using var markPen = new Pen(accent, Math.Max(1.0f, 1.1f * scale))
        {
            StartCap = LineCap.Round,
            EndCap = LineCap.Round,
            LineJoin = LineJoin.Round
        };
        using var thinPen = new Pen(accent, Math.Max(0.85f, 0.9f * scale))
        {
            StartCap = LineCap.Round,
            EndCap = LineCap.Round,
            LineJoin = LineJoin.Round
        };
        using var markBrush = new SolidBrush(accent);

        switch (brand)
        {
            case PeripheralBrand.Logitech:
                // Open stylized "G" arc + inward crossbar
                g.DrawArc(markPen, cx - u, cy - u, u * 2f, u * 2f, 40f, 275f);
                g.DrawLine(markPen, cx + (u * 0.05f), cy + (u * 0.08f), cx + (u * 0.98f), cy + (u * 0.08f));
                break;

            case PeripheralBrand.Razer:
                // Short crisp triple slash
                for (int i = -1; i <= 1; i++)
                {
                    float ox = i * (u * 0.56f);
                    g.DrawLine(thinPen, cx + ox - (u * 0.22f), cy + (u * 0.72f), cx + ox + (u * 0.24f), cy - (u * 0.72f));
                }
                break;

            case PeripheralBrand.Apple:
                g.FillEllipse(markBrush, cx - (u * 0.62f), cy - (u * 0.25f), u * 0.78f, u * 0.98f);
                g.FillEllipse(markBrush, cx - (u * 0.14f), cy - (u * 0.25f), u * 0.78f, u * 0.98f);
                g.DrawLine(thinPen, cx + (u * 0.04f), cy - (u * 0.35f), cx + (u * 0.38f), cy - (u * 0.85f));
                break;

            case PeripheralBrand.Sony:
                using (var sPath = new GraphicsPath())
                {
                    sPath.AddBezier(
                        cx + (u * 0.68f), cy - (u * 0.64f),
                        cx - (u * 0.95f), cy - (u * 0.90f),
                        cx - (u * 0.85f), cy - (u * 0.04f),
                        cx, cy);
                    sPath.AddBezier(
                        cx, cy,
                        cx + (u * 0.85f), cy + (u * 0.04f),
                        cx + (u * 0.95f), cy + (u * 0.90f),
                        cx - (u * 0.68f), cy + (u * 0.64f));
                    g.DrawPath(markPen, sPath);
                }
                break;

            case PeripheralBrand.Samsung:
            {
                var saved = g.Save();
                g.TranslateTransform(cx, cy);
                g.RotateTransform(-18f);
                g.DrawEllipse(thinPen, -u * 1.05f, -u * 0.56f, u * 2.10f, u * 1.12f);
                g.Restore(saved);
                break;
            }

            case PeripheralBrand.SteelSeries:
                g.DrawEllipse(markPen, cx - (u * 0.72f), cy - (u * 0.62f), u * 1.32f, u * 1.32f);
                float dot = Math.Max(1.3f, u * 0.44f);
                g.FillEllipse(markBrush, cx + (u * 0.40f), cy - (u * 0.88f), dot, dot);
                break;

            case PeripheralBrand.HyperX:
                g.DrawLine(markPen, cx - (u * 0.68f), cy - (u * 0.68f), cx + (u * 0.68f), cy + (u * 0.68f));
                g.DrawLine(markPen, cx + (u * 0.68f), cy - (u * 0.68f), cx - (u * 0.68f), cy + (u * 0.68f));
                break;

            case PeripheralBrand.AsusRog:
                g.DrawLine(markPen, cx - (u * 0.55f), cy - (u * 0.68f), cx + (u * 0.55f), cy);
                g.DrawLine(markPen, cx + (u * 0.55f), cy, cx - (u * 0.55f), cy + (u * 0.68f));
                break;

            case PeripheralBrand.Microsoft:
                if (kind == BluetoothDeviceKind.Gamepad)
                {
                    g.DrawLine(markPen, cx - (u * 0.62f), cy - (u * 0.62f), cx + (u * 0.62f), cy + (u * 0.62f));
                    g.DrawLine(markPen, cx + (u * 0.62f), cy - (u * 0.62f), cx - (u * 0.62f), cy + (u * 0.62f));
                }
                else
                {
                    float gap = Math.Max(0.7f, u * 0.22f);
                    float tile = u * 0.64f;
                    g.FillRectangle(markBrush, cx - tile - (gap * 0.5f), cy - tile - (gap * 0.5f), tile, tile);
                    g.FillRectangle(markBrush, cx + (gap * 0.5f), cy - tile - (gap * 0.5f), tile, tile);
                    g.FillRectangle(markBrush, cx - tile - (gap * 0.5f), cy + (gap * 0.5f), tile, tile);
                    g.FillRectangle(markBrush, cx + (gap * 0.5f), cy + (gap * 0.5f), tile, tile);
                }
                break;

            case PeripheralBrand.Honor:
                g.DrawLine(markPen, cx - (u * 0.56f), cy - (u * 0.68f), cx - (u * 0.56f), cy + (u * 0.68f));
                g.DrawLine(markPen, cx + (u * 0.56f), cy - (u * 0.68f), cx + (u * 0.56f), cy + (u * 0.68f));
                g.DrawLine(markPen, cx - (u * 0.56f), cy, cx + (u * 0.56f), cy);
                break;

            case PeripheralBrand.Huawei:
            {
                float baseY = cy + (u * 0.65f);
                g.DrawLine(thinPen, cx, baseY, cx, cy - (u * 0.72f));
                g.DrawLine(thinPen, cx - (u * 0.14f), baseY, cx - (u * 0.72f), cy - (u * 0.34f));
                g.DrawLine(thinPen, cx + (u * 0.14f), baseY, cx + (u * 0.72f), cy - (u * 0.34f));
                break;
            }
        }
    }

    internal static void PaintChargingBolt(Graphics g, RectangleF bounds, float scale, Color color)
    {
        float x = bounds.X;
        float y = bounds.Y + (bounds.Height * 0.14f);
        float w = bounds.Width;
        float h = bounds.Height * 0.72f;
        PointF[] bolt =
        [
            new(x + (w * 0.62f), y),
            new(x + (w * 0.16f), y + (h * 0.54f)),
            new(x + (w * 0.50f), y + (h * 0.54f)),
            new(x + (w * 0.36f), y + h),
            new(x + (w * 0.86f), y + (h * 0.42f)),
            new(x + (w * 0.52f), y + (h * 0.42f))
        ];
        using var brush = new SolidBrush(color);
        using var pen = new Pen(color, Math.Max(0.6f, 0.55f * scale)) { LineJoin = LineJoin.Round };
        g.FillPolygon(brush, bolt);
        g.DrawPolygon(pen, bolt);
    }
}
