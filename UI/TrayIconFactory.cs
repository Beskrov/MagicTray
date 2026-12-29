using Microsoft.Win32;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace MagicTray;

internal enum TrayIconStyle
{
    ClassicM = 0,
    Matryoshka = 1,
    Panda = 2,
    LibertyTorch = 3,
    AscendedM = 4,
    MonochromeM = 5
}

internal enum TrayIconPowerVisualState
{
    Quiet = 0,
    Smart = 1,
    Performance = 2
}

internal static class TrayIconFactory
{
    private static readonly Lock Gate = new();
    private static readonly Dictionary<(int Size, bool Dark, TrayIconPowerVisualState PowerState, bool Update, TrayIconStyle Style), Icon> Cache = [];

    /// <summary>Оранжевый акцент для индикатора обновления в трее.</summary>
    private static readonly Color UpdateAccent = Color.FromArgb(255, 140, 0);

    /// <summary>Мягкий голубой акцент для значка «Справка и батарея» в меню трея.</summary>
    private static readonly Color InfoAccent = Color.FromArgb(255, 59, 130, 246);

    internal static string GetIconStyleLabel(TrayIconStyle style) => style switch
    {
        TrayIconStyle.ClassicM => L.T("Цветной «M» (по режимам)", "Colored \"M\" (by mode)", "彩色 M（随模式）"),
        TrayIconStyle.MonochromeM => L.T("Монохромный «M» (Windows 11)", "Monochrome \"M\" (Windows 11)", "单色 M（Windows 11）"),
        TrayIconStyle.Matryoshka => L.T("Матрёшка", "Matryoshka", "俄罗斯套娃"),
        TrayIconStyle.Panda => L.T("Панда", "Giant Panda", "大熊猫"),
        TrayIconStyle.LibertyTorch => L.T("Факел Свободы", "Liberty Torch", "自由火炬"),
        TrayIconStyle.AscendedM => L.T("★ 16-бит Аркада «M»", "★ 16-bit Arcade \"M\"", "★ 16位街机 M"),
        _ => "MagicTray"
    };

    internal static TrayIconStyle[] GetAvailableIconStyles(bool includeSecretUnlocked)
        => includeSecretUnlocked
            ? [TrayIconStyle.ClassicM, TrayIconStyle.MonochromeM, TrayIconStyle.Matryoshka, TrayIconStyle.Panda, TrayIconStyle.LibertyTorch, TrayIconStyle.AscendedM]
            : [TrayIconStyle.ClassicM, TrayIconStyle.MonochromeM];

    internal static TrayIconStyle ResolveEffectiveIconStyle(TrayIconStyle stored, bool secretUnlocked)
    {
        if (!Enum.IsDefined(typeof(TrayIconStyle), stored))
            return TrayIconStyle.ClassicM;
        if (stored is not (TrayIconStyle.ClassicM or TrayIconStyle.MonochromeM) && !secretUnlocked)
            return TrayIconStyle.ClassicM;
        return stored;
    }

    /// <summary>
    /// Рисует чёткую синюю галочку в цвет акцента текущей темы для активных пунктов контекстного меню трея.
    /// </summary>
    internal static IntPtr CreateAccentCheckmarkBitmap(Color? accentOverride = null, int? explicitSize = null)
    {
        int checkSize = Math.Max(13, explicitSize ?? NativeMethods.GetSystemMetrics(71)); // SM_CXMENUCHECK
        return CreateMenuBadgeBitmap(checkSize, (g, size) =>
        {
            Color checkColor = accentOverride ?? ThemePalette.Current.Accent;
            float stroke = Math.Max(1.8f, size * 0.145f);
            using var pen = new Pen(checkColor, stroke)
            {
                StartCap = LineCap.Round,
                EndCap = LineCap.Round,
                LineJoin = LineJoin.Round
            };
            g.DrawLines(pen,
            [
                new PointF(size * 0.18f, size * 0.52f),
                new PointF(size * 0.42f, size * 0.76f),
                new PointF(size * 0.84f, size * 0.24f)
            ]);
        });
    }

    /// <summary>
    /// Рисует яркий оранжевый значок-бейдж (HBITMAP 32bpp PArgb) с белой стрелкой вверх
    /// для пункта «Обновить MagicTray» в системном контекстном меню трея.
    /// </summary>
    internal static IntPtr CreateUpdateMenuBadgeBitmap(int? explicitSize = null)
        => CreateMenuBadgeBitmap(explicitSize, (g, size) =>
        {
            float pad = Math.Max(1.25f, size * 0.08f);
            var rect = new RectangleF(pad, pad, size - pad * 2f, size - pad * 2f);
            using var badgeBrush = new SolidBrush(UpdateAccent);
            g.FillEllipse(badgeBrush, rect);

            float stroke = Math.Max(1.5f, size * 0.12f);
            using var arrowPen = new Pen(Color.White, stroke)
            {
                StartCap = LineCap.Round,
                EndCap = LineCap.Round,
                LineJoin = LineJoin.Round
            };
            float cx = size * 0.5f;
            float topY = size * 0.27f;
            float botY = size * 0.73f;
            float wingDx = size * 0.20f;
            float wingY = topY + size * 0.20f;
            g.DrawLine(arrowPen, cx, botY, cx, topY);
            g.DrawLines(arrowPen,
            [
                new PointF(cx - wingDx, wingY),
                new PointF(cx, topY),
                new PointF(cx + wingDx, wingY)
            ]);
        });

    /// <summary>
    /// Рисует аккуратный голубой значок-бейдж (HBITMAP 32bpp PArgb) со знаком «i»
    /// для выделения пункта «Справка и контакты...» в контекстном меню трея.
    /// </summary>
    internal static IntPtr CreateInfoMenuBadgeBitmap(int? explicitSize = null)
        => CreateMenuBadgeBitmap(explicitSize, (g, size) =>
        {
            float pad = Math.Max(1.25f, size * 0.08f);
            var rect = new RectangleF(pad, pad, size - pad * 2f, size - pad * 2f);
            using var badgeBrush = new SolidBrush(InfoAccent);
            g.FillEllipse(badgeBrush, rect);

            float cx = size * 0.5f;
            float dotR = Math.Max(1.0f, size * 0.08f);
            using var dotBrush = new SolidBrush(Color.White);
            g.FillEllipse(dotBrush, cx - dotR, size * 0.27f - dotR, dotR * 2f, dotR * 2f);

            float stroke = Math.Max(1.6f, size * 0.13f);
            using var stemPen = new Pen(Color.White, stroke)
            {
                StartCap = LineCap.Round,
                EndCap = LineCap.Round
            };
            g.DrawLine(stemPen, cx, size * 0.45f, cx, size * 0.74f);
        });

    private static IntPtr CreateMenuBadgeBitmap(int? explicitSize, Action<Graphics, int> paint)
    {
        int size = Math.Max(13, explicitSize ?? Math.Max(16, NativeMethods.GetSystemMetrics(49)));
        var header = new NativeMethods.BitmapInfoHeader
        {
            biSize = (uint)Marshal.SizeOf<NativeMethods.BitmapInfoHeader>(),
            biWidth = size,
            biHeight = -size, // top-down DIB с альфа-каналом
            biPlanes = 1,
            biBitCount = 32,
            biCompression = 0 // BI_RGB
        };

        IntPtr hBitmap = NativeMethods.CreateDIBSection(IntPtr.Zero, ref header, 0, out IntPtr bits, IntPtr.Zero, 0);
        if (hBitmap == IntPtr.Zero || bits == IntPtr.Zero)
        {
            if (hBitmap != IntPtr.Zero)
                NativeMethods.DeleteObject(hBitmap);
            return IntPtr.Zero;
        }

        using (var bmp = new Bitmap(size, size, size * 4, PixelFormat.Format32bppPArgb, bits))
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.Clear(Color.Transparent);
            paint(g, size);
        }

        return hBitmap;
    }

    internal static bool IsDarkTheme
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            var value = key?.GetValue("SystemUsesLightTheme") ?? key?.GetValue("AppsUseLightTheme");
            return value is int light && light == 0;
        }
    }

    internal static Icon Create(bool performanceMode, bool updateAvailable = false, TrayIconStyle? styleOverride = null)
        => Create(performanceMode ? TrayIconPowerVisualState.Performance : TrayIconPowerVisualState.Smart, updateAvailable, styleOverride);

    internal static Icon Create(TrayIconPowerVisualState powerState, bool updateAvailable = false, TrayIconStyle? styleOverride = null)
    {
        const int smCxSmallIcon = 49;
        var size = Math.Max(16, NativeMethods.GetSystemMetrics(smCxSmallIcon));
        var dark = IsDarkTheme;
        var rawStyle = styleOverride ?? (SafeModePolicy.IsFeatureAllowed(SafeModeFeature.TrayIconStyle)
            ? HardwareSettings.ExperimentalTrayIconStyle
            : TrayIconStyle.ClassicM);
        var style = styleOverride.HasValue
            ? rawStyle
            : ResolveEffectiveIconStyle(rawStyle, EasterEggForm.IsUnlockedForCurrentPuzzle());
        lock (Gate)
        {
            if (Cache.TryGetValue((size, dark, powerState, updateAvailable, style), out var cached))
                return cached;

            var icon = Render(size, dark, powerState, updateAvailable, style);
            Cache[(size, dark, powerState, updateAvailable, style)] = icon;
            return icon;
        }
    }

    internal static Bitmap CreatePreviewBitmap(TrayIconStyle style, bool performanceMode, int size = 32, bool updateAvailable = false)
        => CreatePreviewBitmap(style, performanceMode ? TrayIconPowerVisualState.Performance : TrayIconPowerVisualState.Smart, size, updateAvailable, IsDarkTheme);

    internal static Bitmap CreatePreviewBitmap(TrayIconStyle style, TrayIconPowerVisualState powerState, int size = 32, bool updateAvailable = false, bool? darkOverride = null)
    {
        int px = Math.Max(16, size);
        var bmp = new Bitmap(px, px);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.Clear(Color.Transparent);
        PaintStyledIcon(g, px, darkOverride ?? IsDarkTheme, powerState, updateAvailable, style);
        return bmp;
    }

    private static Icon Render(int size, bool dark, TrayIconPowerVisualState powerState, bool updateAvailable, TrayIconStyle style)
    {
        using var bmp = new Bitmap(size, size);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.Clear(Color.Transparent);
            PaintStyledIcon(g, size, dark, powerState, updateAvailable, style);
        }

        return Icon.FromHandle(bmp.GetHicon());
    }

    private static GraphicsPath CreateRoundedRectPath(RectangleF rect, float radius)
    {
        float d = radius * 2f;
        var path = new GraphicsPath();
        path.AddArc(rect.X, rect.Y, d, d, 180, 90);
        path.AddArc(rect.Right - d, rect.Y, d, d, 270, 90);
        path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0, 90);
        path.AddArc(rect.X, rect.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    internal static void DrawQuickActionGlyph(Graphics g, RectangleF bounds, string actionId, Color fg, Color accent, bool isActive)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        float x = bounds.X, y = bounds.Y, w = bounds.Width, h = bounds.Height;
        Color primary = isActive ? accent : fg;
        float stroke = Math.Max(1.35f, Math.Min(w, h) * 0.115f);
        using var pen = new Pen(primary, stroke) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
        using var fill = new SolidBrush(primary);
        using var accentFill = new SolidBrush(accent);
        using var accentPen = new Pen(accent, stroke) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };

        switch (actionId.ToLowerInvariant())
        {
            case "open_deck":
            {
                float gGap = w * 0.13f;
                float cell = (w - gGap) * 0.48f;
                float ox = x + (w - (cell * 2f + gGap)) * 0.5f;
                float oy = y + (h - (cell * 2f + gGap)) * 0.5f;
                for (int r = 0; r < 2; r++)
                for (int c = 0; c < 2; c++)
                {
                    var rf = new RectangleF(ox + c * (cell + gGap), oy + r * (cell + gGap), cell, cell);
                    if (r == 0 && c == 0)
                        g.FillRectangle(accentFill, rf);
                    else
                        g.DrawRectangle(pen, rf.X, rf.Y, rf.Width, rf.Height);
                }
                break;
            }
            case "profiles":
                g.DrawLine(pen, x + w * 0.14f, y + h * 0.26f, x + w * 0.86f, y + h * 0.26f);
                g.DrawLine(pen, x + w * 0.14f, y + h * 0.50f, x + w * 0.86f, y + h * 0.50f);
                g.DrawLine(pen, x + w * 0.14f, y + h * 0.74f, x + w * 0.86f, y + h * 0.74f);
                g.FillEllipse(accentFill, x + w * 0.22f, y + h * 0.16f, w * 0.20f, h * 0.20f);
                g.FillEllipse(accentFill, x + w * 0.58f, y + h * 0.40f, w * 0.20f, h * 0.20f);
                g.FillEllipse(accentFill, x + w * 0.34f, y + h * 0.64f, w * 0.20f, h * 0.20f);
                break;
            case "power_mode":
            {
                var pts = new[]
                {
                    new PointF(x + w * 0.58f, y + h * 0.08f),
                    new PointF(x + w * 0.20f, y + h * 0.54f),
                    new PointF(x + w * 0.48f, y + h * 0.54f),
                    new PointF(x + w * 0.40f, y + h * 0.92f),
                    new PointF(x + w * 0.80f, y + h * 0.46f),
                    new PointF(x + w * 0.52f, y + h * 0.46f)
                };
                g.FillPolygon(isActive ? accentFill : fill, pts);
                break;
            }
            case "dgpu_toggle":
                // Плата видеокарты: текстолит + вентилятор + индикатор ON/OFF
                g.DrawRectangle(pen, x + w * 0.08f, y + h * 0.24f, w * 0.84f, h * 0.50f);
                g.DrawEllipse(pen, x + w * 0.18f, y + h * 0.34f, w * 0.30f, h * 0.30f);
                g.DrawLine(pen, x + w * 0.33f, y + h * 0.36f, x + w * 0.33f, y + h * 0.62f);
                g.DrawLine(pen, x + w * 0.20f, y + h * 0.49f, x + w * 0.46f, y + h * 0.49f);
                g.FillEllipse(isActive ? accentFill : fill, x + w * 0.64f, y + h * 0.40f, w * 0.17f, h * 0.17f);
                g.DrawLine(pen, x + w * 0.22f, y + h * 0.80f, x + w * 0.56f, y + h * 0.80f);
                break;
            case "igpu_mode":
                // Встроенный чип с ножками
                g.DrawRectangle(pen, x + w * 0.24f, y + h * 0.24f, w * 0.52f, h * 0.52f);
                g.FillRectangle(isActive ? accentFill : fill, x + w * 0.38f, y + h * 0.38f, w * 0.24f, h * 0.24f);
                foreach (float p in new[] { 0.36f, 0.64f })
                {
                    g.DrawLine(pen, x + w * p, y + h * 0.10f, x + w * p, y + h * 0.22f);
                    g.DrawLine(pen, x + w * p, y + h * 0.78f, x + w * p, y + h * 0.90f);
                    g.DrawLine(pen, x + w * 0.10f, y + h * p, x + w * 0.22f, y + h * p);
                    g.DrawLine(pen, x + w * 0.78f, y + h * p, x + w * 0.90f, y + h * p);
                }
                break;
            case "charge_limit":
                // Батарея с линией-ограничителем (80%)
                g.DrawRectangle(pen, x + w * 0.10f, y + h * 0.26f, w * 0.70f, h * 0.48f);
                g.FillRectangle(fill, x + w * 0.82f, y + h * 0.38f, w * 0.10f, h * 0.24f);
                g.FillRectangle(isActive ? accentFill : fill, x + w * 0.18f, y + h * 0.34f, w * 0.36f, h * 0.32f);
                g.DrawLine(accentPen, x + w * 0.60f, y + h * 0.18f, x + w * 0.60f, y + h * 0.82f);
                break;
            case "battery_saver_toggle":
                // Батарея + листик экономии (ручной режим)
                g.DrawRectangle(pen, x + w * 0.10f, y + h * 0.26f, w * 0.70f, h * 0.48f);
                g.FillRectangle(fill, x + w * 0.82f, y + h * 0.38f, w * 0.10f, h * 0.24f);
                g.FillEllipse(isActive ? accentFill : fill, x + w * 0.26f, y + h * 0.36f, w * 0.36f, h * 0.28f);
                g.DrawLine(isActive ? accentPen : pen, x + w * 0.26f, y + h * 0.62f, x + w * 0.60f, y + h * 0.38f);
                break;
            case "auto_power":
                // Батарея + молния автоэкономии
                g.DrawRectangle(pen, x + w * 0.10f, y + h * 0.26f, w * 0.70f, h * 0.48f);
                g.FillRectangle(fill, x + w * 0.82f, y + h * 0.38f, w * 0.10f, h * 0.24f);
                g.DrawLines(isActive ? accentPen : pen,
                [
                    new PointF(x + w * 0.48f, y + h * 0.32f),
                    new PointF(x + w * 0.36f, y + h * 0.50f),
                    new PointF(x + w * 0.50f, y + h * 0.50f),
                    new PointF(x + w * 0.40f, y + h * 0.68f)
                ]);
                break;
            case "keyboard":
                // Клавиатура + 3 луча подсветки сверху
                g.DrawLine(accentPen, x + w * 0.50f, y + h * 0.12f, x + w * 0.50f, y + h * 0.24f);
                g.DrawLine(accentPen, x + w * 0.28f, y + h * 0.16f, x + w * 0.34f, y + h * 0.26f);
                g.DrawLine(accentPen, x + w * 0.72f, y + h * 0.16f, x + w * 0.66f, y + h * 0.26f);
                g.DrawRectangle(pen, x + w * 0.08f, y + h * 0.36f, w * 0.84f, h * 0.46f);
                for (int i = 0; i < 4; i++)
                    g.FillRectangle(fill, x + w * (0.18f + i * 0.17f), y + h * 0.46f, w * 0.10f, h * 0.10f);
                g.FillRectangle(isActive ? accentFill : fill, x + w * 0.28f, y + h * 0.64f, w * 0.44f, h * 0.08f);
                break;
            case "refresh_rate":
            {
                // Экран с крупной надписью "Hz" внутри
                g.DrawRectangle(pen, x + w * 0.08f, y + h * 0.16f, w * 0.84f, h * 0.60f);
                g.DrawLine(pen, x + w * 0.34f, y + h * 0.86f, x + w * 0.66f, y + h * 0.86f);
                using var f = new Font("Segoe UI", Math.Max(7f, h * 0.44f), FontStyle.Bold, GraphicsUnit.Pixel);
                using var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
                g.DrawString("Hz", f, accentFill, new RectangleF(x + w * 0.08f, y + h * 0.17f, w * 0.84f, h * 0.58f), sf);
                break;
            }
            case "color_profile":
                // 3 перекрывающихся цветовых круга (RGB / палитра)
                using (var rBr = new SolidBrush(Color.FromArgb(220, 239, 68, 68)))
                using (var gBr = new SolidBrush(Color.FromArgb(220, 34, 197, 94)))
                using (var bBr = new SolidBrush(Color.FromArgb(220, 59, 130, 246)))
                {
                    float rSz = w * 0.42f;
                    g.FillEllipse(rBr, x + w * 0.29f, y + h * 0.12f, rSz, rSz);
                    g.FillEllipse(gBr, x + w * 0.12f, y + h * 0.44f, rSz, rSz);
                    g.FillEllipse(bBr, x + w * 0.46f, y + h * 0.44f, rSz, rSz);
                }
                break;
            case "comfort_display":
                // Чёткий глаз (защита зрения)
                g.DrawArc(pen, x + w * 0.08f, y + h * 0.16f, w * 0.84f, h * 0.68f, 200f, 140f);
                g.DrawArc(pen, x + w * 0.08f, y + h * 0.16f, w * 0.84f, h * 0.68f, 20f, 140f);
                g.DrawEllipse(accentPen, x + w * 0.34f, y + h * 0.34f, w * 0.32f, h * 0.32f);
                g.FillEllipse(accentFill, x + w * 0.44f, y + h * 0.44f, w * 0.12f, h * 0.12f);
                break;
            case "live_mini_monitor":
                g.DrawRectangle(pen, x + w * 0.08f, y + h * 0.16f, w * 0.84f, h * 0.68f);
                g.DrawLines(isActive ? accentPen : pen,
                [
                    new PointF(x + w * 0.16f, y + h * 0.60f),
                    new PointF(x + w * 0.36f, y + h * 0.38f),
                    new PointF(x + w * 0.54f, y + h * 0.62f),
                    new PointF(x + w * 0.78f, y + h * 0.30f)
                ]);
                break;
            case "fan_noise_tester":
            {
                // 3-лопастной вентилятор внутри круга
                g.DrawEllipse(pen, x + w * 0.10f, y + h * 0.10f, w * 0.80f, h * 0.80f);
                float cx = x + w * 0.50f, cy = y + h * 0.50f;
                for (int i = 0; i < 3; i++)
                {
                    double a1 = i * 2.094 - 1.57;
                    double a2 = a1 + 0.65;
                    var pts = new[]
                    {
                        new PointF(cx, cy),
                        new PointF(cx + (float)Math.Cos(a1) * w * 0.31f, cy + (float)Math.Sin(a1) * h * 0.31f),
                        new PointF(cx + (float)Math.Cos(a2) * w * 0.25f, cy + (float)Math.Sin(a2) * h * 0.25f)
                    };
                    g.FillPolygon(accentFill, pts);
                }
                g.FillEllipse(fill, cx - w * 0.09f, cy - h * 0.09f, w * 0.18f, h * 0.18f);
                break;
            }
            case "mic_mute":
                g.DrawRectangle(pen, x + w * 0.35f, y + h * 0.12f, w * 0.30f, h * 0.42f);
                g.DrawArc(pen, x + w * 0.22f, y + h * 0.32f, w * 0.56f, h * 0.36f, 0f, 180f);
                g.DrawLine(pen, x + w * 0.50f, y + h * 0.68f, x + w * 0.50f, y + h * 0.88f);
                if (isActive)
                {
                    using var dangerPen = new Pen(ThemePalette.DangerColor, stroke) { StartCap = LineCap.Round, EndCap = LineCap.Round };
                    g.DrawLine(dangerPen, x + w * 0.14f, y + h * 0.84f, x + w * 0.86f, y + h * 0.16f);
                }
                break;
            case "camera_mute":
                g.DrawRectangle(pen, x + w * 0.08f, y + h * 0.26f, w * 0.58f, h * 0.48f);
                g.DrawPolygon(pen, [new PointF(x + w * 0.68f, y + h * 0.42f), new PointF(x + w * 0.92f, y + h * 0.26f), new PointF(x + w * 0.92f, y + h * 0.74f), new PointF(x + w * 0.68f, y + h * 0.58f)]);
                if (isActive)
                {
                    using var dangerPen = new Pen(ThemePalette.DangerColor, stroke) { StartCap = LineCap.Round, EndCap = LineCap.Round };
                    g.DrawLine(dangerPen, x + w * 0.12f, y + h * 0.84f, x + w * 0.86f, y + h * 0.16f);
                }
                break;
            case "circle_search":
                g.DrawEllipse(pen, x + w * 0.12f, y + h * 0.12f, w * 0.54f, h * 0.54f);
                g.FillEllipse(accentFill, x + w * 0.31f, y + h * 0.31f, w * 0.16f, h * 0.16f);
                g.DrawLine(pen, x + w * 0.58f, y + h * 0.58f, x + w * 0.88f, y + h * 0.88f);
                break;
            case "clipboard_history":
                g.DrawRectangle(pen, x + w * 0.18f, y + h * 0.18f, w * 0.64f, h * 0.72f);
                g.FillRectangle(accentFill, x + w * 0.34f, y + h * 0.10f, w * 0.32f, h * 0.14f);
                g.DrawLine(pen, x + w * 0.30f, y + h * 0.44f, x + w * 0.70f, y + h * 0.44f);
                g.DrawLine(pen, x + w * 0.30f, y + h * 0.62f, x + w * 0.62f, y + h * 0.62f);
                break;
            case "apps_uninstall":
                g.DrawPolygon(pen,
                [
                    new PointF(x + w * 0.50f, y + h * 0.10f),
                    new PointF(x + w * 0.86f, y + h * 0.28f),
                    new PointF(x + w * 0.86f, y + h * 0.70f),
                    new PointF(x + w * 0.50f, y + h * 0.88f),
                    new PointF(x + w * 0.14f, y + h * 0.70f),
                    new PointF(x + w * 0.14f, y + h * 0.28f)
                ]);
                g.DrawLine(pen, x + w * 0.50f, y + h * 0.48f, x + w * 0.50f, y + h * 0.86f);
                g.DrawLine(pen, x + w * 0.16f, y + h * 0.30f, x + w * 0.50f, y + h * 0.48f);
                g.DrawLine(pen, x + w * 0.84f, y + h * 0.30f, x + w * 0.50f, y + h * 0.48f);
                break;
            case "drivers":
                // Стрелка загрузки на чип/диск
                g.DrawLine(accentPen, x + w * 0.50f, y + h * 0.12f, x + w * 0.50f, y + h * 0.58f);
                g.DrawLines(accentPen, [new PointF(x + w * 0.30f, y + h * 0.40f), new PointF(x + w * 0.50f, y + h * 0.60f), new PointF(x + w * 0.70f, y + h * 0.40f)]);
                g.DrawLine(pen, x + w * 0.16f, y + h * 0.78f, x + w * 0.84f, y + h * 0.78f);
                g.DrawLine(pen, x + w * 0.16f, y + h * 0.64f, x + w * 0.16f, y + h * 0.78f);
                g.DrawLine(pen, x + w * 0.84f, y + h * 0.64f, x + w * 0.84f, y + h * 0.78f);
                break;
            case "power_actions":
                g.DrawArc(pen, x + w * 0.16f, y + h * 0.18f, w * 0.68f, h * 0.68f, -55f, 290f);
                g.DrawLine(pen, x + w * 0.50f, y + h * 0.10f, x + w * 0.50f, y + h * 0.46f);
                break;
            case "screen_off":
                g.DrawRectangle(pen, x + w * 0.10f, y + h * 0.18f, w * 0.80f, h * 0.58f);
                g.DrawLine(pen, x + w * 0.16f, y + h * 0.78f, x + w * 0.84f, y + h * 0.16f);
                g.DrawLine(pen, x + w * 0.36f, y + h * 0.86f, x + w * 0.64f, y + h * 0.86f);
                break;
            case "audio_output_cycle":
                // Speaker with sound waves
                g.FillPolygon(isActive ? accentFill : fill,
                [
                    new PointF(x + w * 0.14f, y + h * 0.38f),
                    new PointF(x + w * 0.34f, y + h * 0.38f),
                    new PointF(x + w * 0.56f, y + h * 0.18f),
                    new PointF(x + w * 0.56f, y + h * 0.82f),
                    new PointF(x + w * 0.34f, y + h * 0.62f),
                    new PointF(x + w * 0.14f, y + h * 0.62f)
                ]);
                g.DrawArc(accentPen, x + w * 0.44f, y + h * 0.30f, w * 0.30f, h * 0.40f, -65f, 130f);
                g.DrawArc(pen, x + w * 0.40f, y + h * 0.18f, w * 0.48f, h * 0.64f, -60f, 120f);
                break;
            case "audio_input_cycle":
                // Microphone capsule + cycle arrow base
                g.DrawRectangle(pen, x + w * 0.36f, y + h * 0.12f, w * 0.28f, h * 0.44f);
                g.DrawArc(pen, x + w * 0.24f, y + h * 0.26f, w * 0.52f, h * 0.44f, 0f, 180f);
                g.DrawLine(accentPen, x + w * 0.50f, y + h * 0.70f, x + w * 0.50f, y + h * 0.86f);
                g.DrawLine(accentPen, x + w * 0.32f, y + h * 0.86f, x + w * 0.68f, y + h * 0.86f);
                break;
            case "cleaning_mode":
                // Sparkle/cloth wipe cross
                g.DrawPolygon(accentPen,
                [
                    new PointF(x + w * 0.50f, y + h * 0.10f),
                    new PointF(x + w * 0.60f, y + h * 0.38f),
                    new PointF(x + w * 0.88f, y + h * 0.48f),
                    new PointF(x + w * 0.60f, y + h * 0.58f),
                    new PointF(x + w * 0.50f, y + h * 0.86f),
                    new PointF(x + w * 0.40f, y + h * 0.58f),
                    new PointF(x + w * 0.12f, y + h * 0.48f),
                    new PointF(x + w * 0.40f, y + h * 0.38f)
                ]);
                break;
            case "win_screen_record":
                // Dashed/framed camera box with red/accent rec dot
                g.DrawRectangle(pen, x + w * 0.12f, y + h * 0.20f, w * 0.76f, h * 0.60f);
                g.FillEllipse(accentFill, x + w * 0.35f, y + h * 0.35f, w * 0.30f, h * 0.30f);
                break;
            case "laptop_checkup":
                // Laptop frame with checkmark
                g.DrawRectangle(pen, x + w * 0.14f, y + h * 0.18f, w * 0.72f, h * 0.50f);
                g.DrawLine(pen, x + w * 0.06f, y + h * 0.76f, x + w * 0.94f, y + h * 0.76f);
                g.DrawLines(accentPen,
                [
                    new PointF(x + w * 0.32f, y + h * 0.44f),
                    new PointF(x + w * 0.46f, y + h * 0.58f),
                    new PointF(x + w * 0.70f, y + h * 0.30f)
                ]);
                break;
            case "open_benchmark":
                // Speedometer gauge arc + needle + pivot dot
                g.DrawArc(pen, x + w * 0.10f, y + h * 0.16f, w * 0.80f, h * 0.80f, 180f, 180f);
                g.DrawLine(pen, x + w * 0.08f, y + h * 0.72f, x + w * 0.92f, y + h * 0.72f);
                g.DrawLine(accentPen, x + w * 0.50f, y + h * 0.64f, x + w * 0.74f, y + h * 0.34f);
                g.FillEllipse(accentFill, x + w * 0.42f, y + h * 0.56f, w * 0.16f, h * 0.16f);
                break;
            case "open_leaderboard":
                // Podium bars (3 ranks: 2nd, 1st accent, 3rd) + base line
                g.DrawRectangle(pen, x + w * 0.12f, y + h * 0.46f, w * 0.22f, h * 0.36f);
                g.FillRectangle(accentFill, x + w * 0.39f, y + h * 0.22f, w * 0.22f, h * 0.60f);
                g.DrawRectangle(pen, x + w * 0.66f, y + h * 0.56f, w * 0.22f, h * 0.26f);
                g.DrawLine(pen, x + w * 0.06f, y + h * 0.84f, x + w * 0.94f, y + h * 0.84f);
                break;
            case "meeting_mode":
                // Headset arc + ear cups + boom mic
                g.DrawArc(pen, x + w * 0.16f, y + h * 0.12f, w * 0.68f, h * 0.64f, 180f, 180f);
                g.FillRectangle(isActive ? accentFill : fill, x + w * 0.12f, y + h * 0.42f, w * 0.16f, h * 0.30f);
                g.FillRectangle(isActive ? accentFill : fill, x + w * 0.72f, y + h * 0.42f, w * 0.16f, h * 0.30f);
                g.DrawLine(accentPen, x + w * 0.80f, y + h * 0.70f, x + w * 0.54f, y + h * 0.86f);
                g.FillEllipse(accentFill, x + w * 0.44f, y + h * 0.79f, w * 0.14f, h * 0.14f);
                break;
            case "mute_all_mics":
                // Mic capsule + slash + side dots
                g.DrawRectangle(pen, x + w * 0.34f, y + h * 0.12f, w * 0.32f, h * 0.42f);
                g.DrawArc(pen, x + w * 0.22f, y + h * 0.30f, w * 0.56f, h * 0.36f, 0f, 180f);
                g.DrawLine(pen, x + w * 0.50f, y + h * 0.66f, x + w * 0.50f, y + h * 0.86f);
                g.FillEllipse(accentFill, x + w * 0.08f, y + h * 0.40f, w * 0.11f, h * 0.11f);
                g.FillEllipse(accentFill, x + w * 0.81f, y + h * 0.40f, w * 0.11f, h * 0.11f);
                using (var dangerPen = new Pen(ThemePalette.DangerColor, stroke) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                    g.DrawLine(dangerPen, x + w * 0.16f, y + h * 0.84f, x + w * 0.84f, y + h * 0.16f);
                break;
            case "privacy_history":
                // Shield with indicator dot inside
                g.DrawPolygon(pen,
                [
                    new PointF(x + w * 0.50f, y + h * 0.10f),
                    new PointF(x + w * 0.84f, y + h * 0.24f),
                    new PointF(x + w * 0.78f, y + h * 0.62f),
                    new PointF(x + w * 0.50f, y + h * 0.88f),
                    new PointF(x + w * 0.22f, y + h * 0.62f),
                    new PointF(x + w * 0.16f, y + h * 0.24f)
                ]);
                g.FillEllipse(accentFill, x + w * 0.38f, y + h * 0.36f, w * 0.24f, h * 0.24f);
                break;
            case "battery_card":
                // Battery outline + mini wear chart line
                g.DrawRectangle(pen, x + w * 0.08f, y + h * 0.22f, w * 0.74f, h * 0.56f);
                g.FillRectangle(fill, x + w * 0.82f, y + h * 0.38f, w * 0.10f, h * 0.24f);
                g.DrawLines(accentPen,
                [
                    new PointF(x + w * 0.18f, y + h * 0.38f),
                    new PointF(x + w * 0.38f, y + h * 0.44f),
                    new PointF(x + w * 0.56f, y + h * 0.52f),
                    new PointF(x + w * 0.72f, y + h * 0.62f)
                ]);
                break;
            case "wake_audit":
                // Crescent / pulse line
                g.DrawArc(pen, x + w * 0.14f, y + h * 0.14f, w * 0.72f, h * 0.72f, 40f, 250f);
                g.DrawLines(accentPen,
                [
                    new PointF(x + w * 0.16f, y + h * 0.52f),
                    new PointF(x + w * 0.38f, y + h * 0.52f),
                    new PointF(x + w * 0.48f, y + h * 0.30f),
                    new PointF(x + w * 0.58f, y + h * 0.70f),
                    new PointF(x + w * 0.68f, y + h * 0.52f),
                    new PointF(x + w * 0.86f, y + h * 0.52f)
                ]);
                break;
            case "display_color_tone":
                // Warm/cool split circle
                g.FillPie(accentFill, x + w * 0.16f, y + h * 0.16f, w * 0.68f, h * 0.68f, -90f, 180f);
                g.DrawEllipse(pen, x + w * 0.16f, y + h * 0.16f, w * 0.68f, h * 0.68f);
                g.DrawLine(pen, x + w * 0.50f, y + h * 0.16f, x + w * 0.50f, y + h * 0.84f);
                break;
            case "experimental":
                // Лабораторная колба
                g.DrawLine(pen, x + w * 0.38f, y + h * 0.12f, x + w * 0.62f, y + h * 0.12f);
                g.DrawPolygon(pen,
                [
                    new PointF(x + w * 0.42f, y + h * 0.14f),
                    new PointF(x + w * 0.58f, y + h * 0.14f),
                    new PointF(x + w * 0.58f, y + h * 0.38f),
                    new PointF(x + w * 0.84f, y + h * 0.84f),
                    new PointF(x + w * 0.16f, y + h * 0.84f),
                    new PointF(x + w * 0.42f, y + h * 0.38f)
                ]);
                g.FillPolygon(accentFill,
                [
                    new PointF(x + w * 0.30f, y + h * 0.64f),
                    new PointF(x + w * 0.70f, y + h * 0.64f),
                    new PointF(x + w * 0.80f, y + h * 0.82f),
                    new PointF(x + w * 0.20f, y + h * 0.82f)
                ]);
                break;
            default: // keep_awake
                g.DrawArc(pen, x + w * 0.16f, y + h * 0.14f, w * 0.68f, h * 0.68f, 35f, 270f);
                g.DrawLine(accentPen, x + w * 0.50f, y + h * 0.26f, x + w * 0.50f, y + h * 0.50f);
                g.DrawLine(accentPen, x + w * 0.50f, y + h * 0.50f, x + w * 0.72f, y + h * 0.56f);
                break;
        }
    }

    internal static void DrawAutostartGlyph(Graphics g, RectangleF bounds, Color fg, Color accent, bool isActive)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        float x = bounds.X, y = bounds.Y, w = bounds.Width, h = bounds.Height;
        float minDim = Math.Min(w, h);
        float stroke = Math.Max(1.35f, minDim * 0.115f);
        float pad = stroke * 0.65f;
        var ringRect = new RectangleF(
            x + (w - minDim) * 0.5f + pad,
            y + (h - minDim) * 0.5f + pad,
            Math.Max(4f, minDim - pad * 2f),
            Math.Max(4f, minDim - pad * 2f));

        using var pen = new Pen(fg, stroke)
        {
            StartCap = LineCap.Round,
            EndCap = LineCap.Round,
            LineJoin = LineJoin.Round
        };
        using var fill = new SolidBrush(fg);

        // Дуга цикла запуска с разрывом в правом верхнем углу (там же может быть точка статуса)
        g.DrawArc(pen, ringRect, 22f, 268f);

        double endRad = 290.0 * Math.PI / 180.0;
        float cx = ringRect.X + ringRect.Width * 0.5f;
        float cy = ringRect.Y + ringRect.Height * 0.5f;
        float r = ringRect.Width * 0.5f;
        float urX = (float)Math.Cos(endRad);
        float urY = (float)Math.Sin(endRad);
        float utX = -urY;
        float utY = urX;
        float tipX = cx + r * urX;
        float tipY = cy + r * urY;
        float arrowLen = Math.Max(2.6f, minDim * 0.19f);
        g.DrawLines(pen,
        [
            new PointF(tipX + (-utX + 0.58f * urX) * arrowLen, tipY + (-utY + 0.58f * urY) * arrowLen),
            new PointF(tipX, tipY),
            new PointF(tipX + (-utX - 0.58f * urX) * arrowLen, tipY + (-utY - 0.58f * urY) * arrowLen)
        ]);

        // Внутренняя кнопка запуска «▶»
        var playPts = new[]
        {
            new PointF(cx - r * 0.22f, cy - r * 0.34f),
            new PointF(cx + r * 0.38f, cy),
            new PointF(cx - r * 0.22f, cy + r * 0.34f)
        };
        g.FillPolygon(fill, playPts);
    }

    internal static void DrawCornerCheckmark(Graphics g, RectangleF hostBounds, Color checkColor, Color haloColor, float scale)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        float sz = 7.5f * scale;
        float right = hostBounds.Right - (3.5f * scale);
        float bottom = hostBounds.Bottom - (3.2f * scale);
        float left = right - sz;
        float top = bottom - (sz * 0.72f);

        PointF p1 = new(left, top + (sz * 0.35f));
        PointF p2 = new(left + (sz * 0.36f), bottom);
        PointF p3 = new(right, top);

        using var halo = new Pen(haloColor, Math.Max(2.2f, 2.8f * scale))
        {
            StartCap = LineCap.Round,
            EndCap = LineCap.Round,
            LineJoin = LineJoin.Round
        };
        using var pen = new Pen(checkColor, Math.Max(1.4f, 1.7f * scale))
        {
            StartCap = LineCap.Round,
            EndCap = LineCap.Round,
            LineJoin = LineJoin.Round
        };
        g.DrawLines(halo, [p1, p2, p3]);
        g.DrawLines(pen, [p1, p2, p3]);
    }

    internal static void DrawFooterActionGlyph(Graphics g, RectangleF bounds, string footerId, Color fg, Color accent, bool isActive)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        float x = bounds.X, y = bounds.Y, w = bounds.Width, h = bounds.Height;
        float stroke = Math.Max(1.35f, Math.Min(w, h) * 0.115f);
        Color col = footerId == "exit" ? ThemePalette.DangerColor : fg;
        using var pen = new Pen(col, stroke) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
        using var fill = new SolidBrush(col);
        using var accentFill = new SolidBrush(accent);

        switch (footerId)
        {
            case "tray_constructor":
            {
                // Карточка списка с галочками (Конструктор меню трея, визуально отлична от слайдеров профилей)
                using var frame = CreateRoundedRectPath(new RectangleF(x + w * 0.14f, y + h * 0.12f, w * 0.72f, h * 0.76f), Math.Max(2f, w * 0.12f));
                g.DrawPath(pen, frame);
                using var accentPen = new Pen(accent, stroke) { StartCap = LineCap.Round, EndCap = LineCap.Round };
                g.DrawLine(accentPen, x + w * 0.28f, y + h * 0.30f, x + w * 0.72f, y + h * 0.30f);
                g.FillEllipse(accentFill, x + w * 0.25f, y + h * 0.45f, w * 0.13f, h * 0.13f);
                g.DrawLine(pen, x + w * 0.46f, y + h * 0.515f, x + w * 0.73f, y + h * 0.515f);
                g.FillEllipse(accentFill, x + w * 0.25f, y + h * 0.64f, w * 0.13f, h * 0.13f);
                g.DrawLine(pen, x + w * 0.46f, y + h * 0.705f, x + w * 0.73f, y + h * 0.705f);
                break;
            }
            case "help_contacts":
            {
                // Круг с буквой "i" (Справка и контакты — мягкий акцент, чтобы значок не терялся в футере)
                using var helpRingPen = new Pen(Color.FromArgb(205, accent), pen.Width)
                {
                    StartCap = LineCap.Round,
                    EndCap = LineCap.Round,
                    LineJoin = LineJoin.Round
                };
                using var helpStemPen = new Pen(accent, pen.Width)
                {
                    StartCap = LineCap.Round,
                    EndCap = LineCap.Round
                };
                g.DrawEllipse(helpRingPen, x + w * 0.12f, y + h * 0.12f, w * 0.76f, h * 0.76f);
                float dotR = Math.Max(1.1f, w * 0.085f);
                g.FillEllipse(accentFill, x + w * 0.50f - dotR, y + h * 0.30f - dotR, dotR * 2f, dotR * 2f);
                g.DrawLine(helpStemPen, x + w * 0.50f, y + h * 0.46f, x + w * 0.50f, y + h * 0.72f);
                break;
            }
            case "autostart":
                DrawAutostartGlyph(g, bounds, fg, accent, isActive);
                break;
            default: // "exit"
                g.DrawArc(pen, x + w * 0.16f, y + h * 0.18f, w * 0.68f, h * 0.68f, -55f, 290f);
                g.DrawLine(pen, x + w * 0.50f, y + h * 0.10f, x + w * 0.50f, y + h * 0.46f);
                break;
        }
    }

    private static void PaintCutLegM(Graphics g, float w, Color bodyTop, Color bodyBottom, Color legTop, Color legBottom)
    {
        var bodyPts = new[]
        {
            new PointF(w * 0.08f, w * 0.88f),
            new PointF(w * 0.08f, w * 0.14f),
            new PointF(w * 0.28f, w * 0.14f),
            new PointF(w * 0.50f, w * 0.47f),
            new PointF(w * 0.74f, w * 0.14f),
            new PointF(w * 0.91f, w * 0.14f),
            new PointF(w * 0.56f, w * 0.66f),
            new PointF(w * 0.44f, w * 0.66f),
            new PointF(w * 0.26f, w * 0.39f),
            new PointF(w * 0.26f, w * 0.88f)
        };
        var bodyRect = new RectangleF(w * 0.06f, w * 0.12f, w * 0.87f, w * 0.78f);
        using var bodyBrush = new LinearGradientBrush(bodyRect, bodyTop, bodyBottom, 90f);
        g.FillPolygon(bodyBrush, bodyPts);

        var legPts = new[]
        {
            new PointF(w * 0.73f, w * 0.56f),
            new PointF(w * 0.92f, w * 0.29f),
            new PointF(w * 0.92f, w * 0.88f),
            new PointF(w * 0.73f, w * 0.88f)
        };
        var legRect = new RectangleF(w * 0.72f, w * 0.28f, w * 0.22f, w * 0.62f);
        using var legBrush = new LinearGradientBrush(legRect, legTop, legBottom, 90f);
        g.FillPolygon(legBrush, legPts);
    }

    private static void PaintArcadePixelM(Graphics g, float w, bool perf)
    {
        // Crisp 16x16 pixel-art "M" grid (0=transparent, 1=border, 2=highlight, 3=top, 4=mid, 5=bottom)
        string[] grid =
        [
            "................",
            ".1111......1111.",
            ".12331....13331.",
            ".123331..133341.",
            ".13333311333441.",
            ".13343333334441.",
            ".13434333343441.",
            ".13431433413441.",
            ".13431144113441.",
            ".14541.11.14541.",
            ".14541....14541.",
            ".15451....15451.",
            ".15551....15551.",
            ".11111....11111.",
            "................",
            "................"
        ];

        Color border = perf ? Color.FromArgb(255, 118, 22, 18) : Color.FromArgb(255, 14, 72, 92);
        Color hi = perf ? Color.FromArgb(255, 255, 252, 180) : Color.FromArgb(255, 204, 248, 255);
        Color top = perf ? Color.FromArgb(255, 255, 209, 46) : Color.FromArgb(255, 34, 206, 245);
        Color mid = perf ? Color.FromArgb(255, 255, 134, 24) : Color.FromArgb(255, 16, 178, 198);
        Color bot = perf ? Color.FromArgb(255, 234, 62, 26) : Color.FromArgb(255, 16, 185, 129);

        var prevSmooth = g.SmoothingMode;
        var prevOffset = g.PixelOffsetMode;
        g.SmoothingMode = SmoothingMode.None;
        g.PixelOffsetMode = PixelOffsetMode.Half;
        try
        {
            float cell = w / 16f;
            using var bBorder = new SolidBrush(border);
            using var bHi = new SolidBrush(hi);
            using var bTop = new SolidBrush(top);
            using var bMid = new SolidBrush(mid);
            using var bBot = new SolidBrush(bot);

            for (int y = 0; y < 16; y++)
            {
                string row = grid[y];
                for (int x = 0; x < 16; x++)
                {
                    Brush? br = row[x] switch
                    {
                        '1' => bBorder,
                        '2' => bHi,
                        '3' => bTop,
                        '4' => bMid,
                        '5' => bBot,
                        _ => null
                    };
                    if (br is null) continue;
                    g.FillRectangle(br, x * cell, y * cell, Math.Max(1f, (float)Math.Ceiling(cell)), Math.Max(1f, (float)Math.Ceiling(cell)));
                }
            }
        }
        finally
        {
            g.SmoothingMode = prevSmooth;
            g.PixelOffsetMode = prevOffset;
        }
    }

    private static void PaintStyledIcon(Graphics g, int size, bool dark, TrayIconPowerVisualState powerState, bool updateAvailable, TrayIconStyle style)
    {
        bool perf = powerState == TrayIconPowerVisualState.Performance;
        float w = size;
        var rect = new RectangleF(w * 0.04f, w * 0.04f, w * 0.92f, w * 0.92f);

        switch (style)
        {
            case TrayIconStyle.MonochromeM:
            {
                if (dark)
                    PaintCutLegM(g, w, Color.FromArgb(255, 255, 255, 255), Color.FromArgb(255, 238, 242, 246), Color.FromArgb(255, 212, 218, 226), Color.FromArgb(255, 190, 198, 208));
                else
                    PaintCutLegM(g, w, Color.FromArgb(255, 30, 36, 46), Color.FromArgb(255, 18, 22, 28), Color.FromArgb(255, 100, 112, 128), Color.FromArgb(255, 78, 88, 102));
                break;
            }

            case TrayIconStyle.Matryoshka:
            {
                // Clean Windows 11 Fluent 16x16 Matryoshka (RU): cyan in Smart/Eco, ruby-gold in Turbo
                using var dollPath = new GraphicsPath();
                dollPath.AddClosedCurve(
                [
                    new PointF(w * 0.50f, w * 0.07f),
                    new PointF(w * 0.72f, w * 0.25f),
                    new PointF(w * 0.67f, w * 0.43f),
                    new PointF(w * 0.85f, w * 0.69f),
                    new PointF(w * 0.74f, w * 0.93f),
                    new PointF(w * 0.26f, w * 0.93f),
                    new PointF(w * 0.15f, w * 0.69f),
                    new PointF(w * 0.33f, w * 0.43f),
                    new PointF(w * 0.28f, w * 0.25f)
                ], 0.35f);

                using var bodyBr = new LinearGradientBrush(
                    rect,
                    perf ? Color.FromArgb(255, 220, 38, 38) : Color.FromArgb(255, 2, 132, 199),
                    perf ? Color.FromArgb(255, 185, 28, 28) : Color.FromArgb(255, 3, 105, 161),
                    90f);
                g.FillPath(bodyBr, dollPath);

                using var rimPen = new Pen(
                    perf ? Color.FromArgb(255, 250, 204, 21) : Color.FromArgb(255, 56, 189, 248),
                    Math.Max(1.0f, w * 0.068f));
                g.DrawPath(rimPen, dollPath);

                var faceRect = new RectangleF(w * 0.35f, w * 0.17f, w * 0.30f, w * 0.23f);
                using var faceBr = new SolidBrush(Color.FromArgb(255, 254, 243, 199));
                g.FillEllipse(faceBr, faceRect);

                using var eyeBr = new SolidBrush(Color.FromArgb(255, 30, 41, 59));
                float eye = Math.Max(1.3f, w * 0.065f);
                g.FillEllipse(eyeBr, w * 0.415f, w * 0.265f, eye, eye);
                g.FillEllipse(eyeBr, w * 0.585f - eye, w * 0.265f, eye, eye);

                var medRect = new RectangleF(w * 0.28f, w * 0.49f, w * 0.44f, w * 0.37f);
                using var medBr = new SolidBrush(perf ? Color.FromArgb(255, 250, 204, 21) : Color.FromArgb(255, 248, 250, 252));
                g.FillEllipse(medBr, medRect);

                using var centerBr = new SolidBrush(perf ? Color.FromArgb(255, 220, 38, 38) : Color.FromArgb(255, 2, 132, 199));
                float dot = Math.Max(2.2f, w * 0.16f);
                g.FillEllipse(centerBr, w * 0.50f - dot * 0.5f, w * 0.675f - dot * 0.5f, dot, dot);
                break;
            }

            case TrayIconStyle.Panda:
            {
                // Clean Windows 11 Fluent 16x16 Panda (ZH): cyan eyes + emerald leaf -> amber rim + orange-red leaf
                Color earFill = perf ? Color.FromArgb(255, 69, 26, 18) : Color.FromArgb(255, 51, 65, 85);
                Color faceFill = perf ? Color.FromArgb(255, 254, 243, 199) : Color.FromArgb(255, 248, 250, 252);
                using var earBr = new SolidBrush(earFill);
                float earSz = w * 0.29f;
                g.FillEllipse(earBr, w * 0.09f, w * 0.10f, earSz, earSz);
                g.FillEllipse(earBr, w * 0.91f - earSz, w * 0.10f, earSz, earSz);
                if (perf)
                {
                    using var amberRim = new Pen(Color.FromArgb(255, 249, 115, 22), Math.Max(1.0f, w * 0.06f));
                    g.DrawEllipse(amberRim, w * 0.09f, w * 0.10f, earSz, earSz);
                    g.DrawEllipse(amberRim, w * 0.91f - earSz, w * 0.10f, earSz, earSz);
                }

                var headRect = new RectangleF(w * 0.12f, w * 0.20f, w * 0.76f, w * 0.70f);
                using var headBr = new SolidBrush(faceFill);
                g.FillEllipse(headBr, headRect);
                using var headPen = new Pen(perf ? Color.FromArgb(255, 249, 115, 22) : Color.FromArgb(255, 51, 65, 85), Math.Max(0.95f, w * 0.055f));
                g.DrawEllipse(headPen, headRect);

                var st = g.Save();
                g.TranslateTransform(w * 0.34f, w * 0.50f);
                g.RotateTransform(-20f);
                g.FillEllipse(earBr, -w * 0.125f, -w * 0.095f, w * 0.25f, w * 0.19f);
                g.Restore(st);

                st = g.Save();
                g.TranslateTransform(w * 0.66f, w * 0.50f);
                g.RotateTransform(20f);
                g.FillEllipse(earBr, -w * 0.125f, -w * 0.095f, w * 0.25f, w * 0.19f);
                g.Restore(st);

                using var pupilBr = new SolidBrush(perf ? Color.FromArgb(255, 251, 146, 60) : Color.FromArgb(255, 34, 211, 238));
                float pSz = Math.Max(1.9f, w * 0.10f);
                g.FillEllipse(pupilBr, w * 0.35f - pSz * 0.5f, w * 0.50f - pSz * 0.5f, pSz, pSz);
                g.FillEllipse(pupilBr, w * 0.65f - pSz * 0.5f, w * 0.50f - pSz * 0.5f, pSz, pSz);

                g.FillEllipse(earBr, w * 0.43f, w * 0.64f, w * 0.14f, w * 0.09f);

                using var leafBr = new SolidBrush(perf ? Color.FromArgb(255, 239, 68, 68) : Color.FromArgb(255, 16, 185, 129));
                g.FillPolygon(leafBr,
                [
                    new PointF(w * 0.67f, w * 0.87f),
                    new PointF(w * 0.88f, w * 0.72f),
                    new PointF(w * 0.92f, w * 0.90f)
                ]);
                break;
            }

            case TrayIconStyle.LibertyTorch:
            {
                // Clean Windows 11 Fluent 16x16 Liberty Torch (EN): unlit dome -> gold crown + 2-tone flame
                using var copperBr = new LinearGradientBrush(
                    rect,
                    Color.FromArgb(255, 45, 212, 191),
                    Color.FromArgb(255, 13, 148, 136),
                    90f);

                if (!perf)
                {
                    var handlePts = new[]
                    {
                        new PointF(w * 0.39f, w * 0.46f),
                        new PointF(w * 0.61f, w * 0.46f),
                        new PointF(w * 0.55f, w * 0.93f),
                        new PointF(w * 0.45f, w * 0.93f)
                    };
                    var cupPts = new[]
                    {
                        new PointF(w * 0.22f, w * 0.30f),
                        new PointF(w * 0.78f, w * 0.30f),
                        new PointF(w * 0.64f, w * 0.47f),
                        new PointF(w * 0.36f, w * 0.47f)
                    };
                    g.FillPolygon(copperBr, handlePts);
                    g.FillPolygon(copperBr, cupPts);
                    using var domeBr = new SolidBrush(Color.FromArgb(255, 71, 85, 105));
                    g.FillEllipse(domeBr, w * 0.36f, w * 0.19f, w * 0.28f, w * 0.14f);
                    using var rimBr = new SolidBrush(Color.FromArgb(255, 100, 116, 139));
                    g.FillRectangle(rimBr, w * 0.21f, w * 0.27f, w * 0.58f, Math.Max(1.6f, w * 0.065f));
                }
                else
                {
                    var handlePts = new[]
                    {
                        new PointF(w * 0.40f, w * 0.54f),
                        new PointF(w * 0.60f, w * 0.54f),
                        new PointF(w * 0.54f, w * 0.93f),
                        new PointF(w * 0.46f, w * 0.93f)
                    };
                    var cupPts = new[]
                    {
                        new PointF(w * 0.24f, w * 0.44f),
                        new PointF(w * 0.76f, w * 0.44f),
                        new PointF(w * 0.62f, w * 0.56f),
                        new PointF(w * 0.38f, w * 0.56f)
                    };
                    g.FillPolygon(copperBr, handlePts);
                    g.FillPolygon(copperBr, cupPts);

                    using var goldCrown = new SolidBrush(Color.FromArgb(255, 250, 204, 21));
                    g.FillRectangle(goldCrown, w * 0.22f, w * 0.40f, w * 0.56f, Math.Max(1.8f, w * 0.075f));

                    using var outerFlame = new GraphicsPath();
                    outerFlame.AddClosedCurve(
                    [
                        new PointF(w * 0.50f, w * 0.03f),
                        new PointF(w * 0.72f, w * 0.24f),
                        new PointF(w * 0.63f, w * 0.40f),
                        new PointF(w * 0.37f, w * 0.40f),
                        new PointF(w * 0.28f, w * 0.24f)
                    ], 0.42f);
                    using var outerBr = new SolidBrush(Color.FromArgb(255, 239, 68, 68));
                    g.FillPath(outerBr, outerFlame);

                    using var innerFlame = new GraphicsPath();
                    innerFlame.AddClosedCurve(
                    [
                        new PointF(w * 0.50f, w * 0.14f),
                        new PointF(w * 0.62f, w * 0.29f),
                        new PointF(w * 0.57f, w * 0.40f),
                        new PointF(w * 0.43f, w * 0.40f),
                        new PointF(w * 0.38f, w * 0.29f)
                    ], 0.4f);
                    using var innerBr = new LinearGradientBrush(
                        new RectangleF(w * 0.36f, w * 0.13f, w * 0.28f, w * 0.28f),
                        Color.FromArgb(255, 253, 224, 71),
                        Color.FromArgb(255, 251, 146, 60),
                        90f);
                    g.FillPath(innerBr, innerFlame);
                }
                break;
            }

            case TrayIconStyle.AscendedM:
            {
                PaintArcadePixelM(g, w, perf);
                break;
            }

            default: // TrayIconStyle.ClassicM (frameless 3-mode colored "M")
            {
                var (bodyTop, bodyBot, legTop, legBot) = powerState switch
                {
                    TrayIconPowerVisualState.Quiet => (
                        Color.FromArgb(255, 16, 185, 129),
                        Color.FromArgb(255, 5, 150, 105),
                        Color.FromArgb(255, 110, 231, 183),
                        Color.FromArgb(255, 52, 211, 153)),
                    TrayIconPowerVisualState.Performance => (
                        Color.FromArgb(255, 239, 68, 68),
                        Color.FromArgb(255, 185, 28, 28),
                        Color.FromArgb(255, 252, 165, 165),
                        Color.FromArgb(255, 248, 113, 113)),
                    _ => (
                        Color.FromArgb(255, 14, 165, 233),
                        Color.FromArgb(255, 2, 132, 199),
                        Color.FromArgb(255, 103, 232, 249),
                        Color.FromArgb(255, 34, 211, 238))
                };
                PaintCutLegM(g, w, bodyTop, bodyBot, legTop, legBot);
                break;
            }
        }

        if (updateAvailable)
        {
            float dotSize = Math.Max(5f, w * 0.34f);
            var dotRect = new RectangleF(w - dotSize - 0.5f, 0.5f, dotSize, dotSize);
            using var ringBrush = new SolidBrush(dark ? Color.FromArgb(255, 24, 24, 24) : Color.White);
            var ringRect = RectangleF.Inflate(dotRect, 1.2f, 1.2f);
            g.FillEllipse(ringBrush, ringRect);

            using var dotBrush = new SolidBrush(UpdateAccent);
            g.FillEllipse(dotBrush, dotRect);
        }
    }
}
