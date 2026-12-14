using Microsoft.Win32;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace MagicTray;

internal enum TrayIconStyle
{
    ClassicM = 0,
    PrismDiamond = 1,
    ArcGauge = 2,
    PixelHeart = 3,
    PortalCore = 4,
    RpgCrystal = 5,
    MatrixDrop = 6,
    SpaceSatellite = 7,
    ArcReactor = 8,
    JadeLantern = 9,
    SakuraBlossom = 10,
    RetroOscilloscope = 11
}

internal static class TrayIconFactory
{
    private static readonly Lock Gate = new();
    private static readonly Dictionary<(int Size, bool Dark, bool Performance, bool Update, TrayIconStyle Style), Icon> Cache = [];

    /// <summary>Оранжевый акцент для индикатора обновления в трее.</summary>
    private static readonly Color UpdateAccent = Color.FromArgb(255, 140, 0);

    /// <summary>Мягкий голубой акцент для значка «Справка и батарея» в меню трея.</summary>
    private static readonly Color InfoAccent = Color.FromArgb(255, 59, 130, 246);

    internal static string GetIconStyleLabel(TrayIconStyle style) => style switch
    {
        TrayIconStyle.ClassicM => L.T("Классика «M»", "Classic \"M\"", "经典 M"),
        TrayIconStyle.PrismDiamond => L.T("Призма-кристалл", "Prism Diamond", "棱镜菱形"),
        TrayIconStyle.ArcGauge => L.T("Дуга-спидометр", "Speedometer Arc", "极速仪表弧"),
        TrayIconStyle.PixelHeart => L.T("8-бит Сердце", "8-bit Heart", "8-bit 像素红心"),
        TrayIconStyle.PortalCore => L.T("Двойной вихрь", "Dual Vortex", "双弧能量环"),
        TrayIconStyle.RpgCrystal => L.T("Гранёный самоцвет", "Faceted Gem", "棱面宝石"),
        TrayIconStyle.MatrixDrop => L.T("Поток кода", "Code Stream", "数字脉冲流"),
        TrayIconStyle.SpaceSatellite => L.T("Планета с кольцом", "Ringed Planet", "星环行星"),
        TrayIconStyle.ArcReactor => L.T("Энергокольцо", "Energy Ring", "聚能环"),
        TrayIconStyle.JadeLantern => L.T("Нефритовый фонарь", "Jade Lantern", "翡翠灯笼"),
        TrayIconStyle.SakuraBlossom => L.T("Цветок сакуры", "Spring Blossom", "五瓣樱花"),
        TrayIconStyle.RetroOscilloscope => L.T("Ретро-осциллограф", "Oscilloscope Wave", "示波器脉冲"),
        _ => "MagicTray"
    };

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
    {
        const int smCxSmallIcon = 49;
        var size = Math.Max(16, NativeMethods.GetSystemMetrics(smCxSmallIcon));
        var dark = IsDarkTheme;
        var style = styleOverride ?? (SafeModeService.IsSafeMode ? TrayIconStyle.ClassicM : HardwareSettings.ExperimentalTrayIconStyle);
        lock (Gate)
        {
            if (Cache.TryGetValue((size, dark, performanceMode, updateAvailable, style), out var cached))
                return cached;

            var icon = Render(size, dark, performanceMode, updateAvailable, style);
            Cache[(size, dark, performanceMode, updateAvailable, style)] = icon;
            return icon;
        }
    }

    internal static Bitmap CreatePreviewBitmap(TrayIconStyle style, bool performanceMode, int size = 32, bool updateAvailable = false)
    {
        int px = Math.Max(16, size);
        var bmp = new Bitmap(px, px);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.Clear(Color.Transparent);
        PaintStyledIcon(g, px, IsDarkTheme, performanceMode, updateAvailable, style);
        return bmp;
    }

    private static Icon Render(int size, bool dark, bool performanceMode, bool updateAvailable, TrayIconStyle style)
    {
        using var bmp = new Bitmap(size, size);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.Clear(Color.Transparent);
            PaintStyledIcon(g, size, dark, performanceMode, updateAvailable, style);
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
                // Строки меню + маркеры настроек (Конструктор меню трея)
                g.DrawLine(pen, x + w * 0.16f, y + h * 0.24f, x + w * 0.84f, y + h * 0.24f);
                g.DrawLine(pen, x + w * 0.16f, y + h * 0.50f, x + w * 0.84f, y + h * 0.50f);
                g.DrawLine(pen, x + w * 0.16f, y + h * 0.76f, x + w * 0.84f, y + h * 0.76f);
                g.FillEllipse(accentFill, x + w * 0.22f, y + h * 0.15f, w * 0.18f, h * 0.18f);
                g.FillEllipse(accentFill, x + w * 0.60f, y + h * 0.41f, w * 0.18f, h * 0.18f);
                g.FillEllipse(accentFill, x + w * 0.34f, y + h * 0.67f, w * 0.18f, h * 0.18f);
                break;
            case "help_contacts":
            {
                // Круг с буквой "i" (Справка, батарея и контакты)
                g.DrawEllipse(pen, x + w * 0.12f, y + h * 0.12f, w * 0.76f, h * 0.76f);
                float dotR = Math.Max(1.1f, w * 0.085f);
                g.FillEllipse(fill, x + w * 0.50f - dotR, y + h * 0.30f - dotR, dotR * 2f, dotR * 2f);
                g.DrawLine(pen, x + w * 0.50f, y + h * 0.46f, x + w * 0.50f, y + h * 0.72f);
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

    private static void PaintStyledIcon(Graphics g, int size, bool dark, bool perf, bool updateAvailable, TrayIconStyle style)
    {
        float pad = Math.Max(0.8f, size * 0.04f);
        var rect = new RectangleF(pad, pad, size - pad * 2f, size - pad * 2f);
        float w = size;
        Color outlineCol = dark ? Color.FromArgb(140, 255, 255, 255) : Color.FromArgb(145, 15, 23, 42);
        float edgeStroke = Math.Max(1.0f, w * 0.06f);

        switch (style)
        {
            case TrayIconStyle.PrismDiamond:
            {
                var pts = new[]
                {
                    new PointF(w * 0.50f, pad),
                    new PointF(w - pad, w * 0.50f),
                    new PointF(w * 0.50f, w - pad),
                    new PointF(pad, w * 0.50f)
                };
                var c1 = perf ? Color.FromArgb(255, 239, 68, 68) : Color.FromArgb(255, 37, 99, 235);
                var c2 = perf ? Color.FromArgb(255, 251, 146, 60) : Color.FromArgb(255, 6, 182, 212);
                using var br = new LinearGradientBrush(rect, c1, c2, 45f);
                g.FillPolygon(br, pts);
                using var edge = new Pen(outlineCol, edgeStroke);
                g.DrawPolygon(edge, pts);
                using var facet = new SolidBrush(Color.FromArgb(175, Color.White));
                g.FillPolygon(facet, [new PointF(w * 0.50f, w * 0.22f), new PointF(w * 0.72f, w * 0.50f), new PointF(w * 0.50f, w * 0.50f)]);
                break;
            }

            case TrayIconStyle.ArcGauge:
            {
                var arcRect = RectangleF.Inflate(rect, -w * 0.08f, -w * 0.08f);
                using var trackPen = new Pen(dark ? Color.FromArgb(115, 255, 255, 255) : Color.FromArgb(110, 30, 41, 59), Math.Max(2.0f, w * 0.14f)) { StartCap = LineCap.Round, EndCap = LineCap.Round };
                g.DrawArc(trackPen, arcRect, 135f, 270f);
                using var actPen = new Pen(perf ? Color.FromArgb(255, 249, 115, 22) : Color.FromArgb(255, 14, 165, 233), Math.Max(2.2f, w * 0.15f))
                { StartCap = LineCap.Round, EndCap = LineCap.Round };
                g.DrawArc(actPen, arcRect, 135f, perf ? 245f : 165f);
                using var hub = new SolidBrush(dark ? Color.White : Color.FromArgb(255, 30, 41, 59));
                g.FillEllipse(hub, w * 0.40f, w * 0.42f, w * 0.20f, w * 0.20f);
                using var needle = new Pen(perf ? Color.FromArgb(255, 239, 68, 68) : (dark ? Color.White : Color.FromArgb(255, 15, 23, 42)), Math.Max(1.6f, w * 0.10f)) { StartCap = LineCap.Round, EndCap = LineCap.Round };
                g.DrawLine(needle, w * 0.50f, w * 0.52f, perf ? w * 0.80f : w * 0.62f, perf ? w * 0.30f : w * 0.20f);
                break;
            }

            case TrayIconStyle.PixelHeart:
            {
                float u = w * 0.125f;
                float ox = w * 0.06f, oy = w * 0.13f;
                using var heartBr = new SolidBrush(perf ? Color.FromArgb(255, 251, 146, 60) : Color.FromArgb(255, 239, 68, 68));
                using var shadeBr = new SolidBrush(perf ? Color.FromArgb(255, 220, 38, 38) : Color.FromArgb(255, 185, 28, 28));
                foreach (var (cx, cy, cw, ch) in new[]
                {
                    (1, 0, 2, 1), (4, 0, 2, 1),
                    (0, 1, 7, 2),
                    (1, 3, 5, 1),
                    (2, 4, 3, 1),
                    (3, 5, 1, 1)
                })
                {
                    g.FillRectangle(heartBr, ox + cx * u, oy + cy * u, cw * u + 0.5f, ch * u + 0.5f);
                }
                g.FillRectangle(shadeBr, ox + 3 * u, oy + 5 * u, u + 0.5f, u + 0.5f);
                using var gleam = new SolidBrush(Color.FromArgb(220, Color.White));
                g.FillRectangle(gleam, ox + u * 1.2f, oy + u * 1.1f, u * 0.9f, u * 0.9f);
                break;
            }

            case TrayIconStyle.PortalCore:
            {
                var ring = RectangleF.Inflate(rect, -w * 0.10f, -w * 0.10f);
                using var pLeft = new Pen(perf ? Color.FromArgb(255, 249, 115, 22) : Color.FromArgb(255, 14, 165, 233), Math.Max(2.2f, w * 0.16f))
                { StartCap = LineCap.Round, EndCap = LineCap.Round };
                using var pRight = new Pen(perf ? Color.FromArgb(255, 225, 29, 72) : Color.FromArgb(255, 245, 158, 11), Math.Max(2.2f, w * 0.16f))
                { StartCap = LineCap.Round, EndCap = LineCap.Round };
                g.DrawArc(pLeft, ring, 115f, 150f);
                g.DrawArc(pRight, ring, 295f, 150f);
                using var iris = new SolidBrush(perf ? Color.FromArgb(255, 253, 224, 71) : (dark ? Color.White : Color.FromArgb(255, 30, 41, 59)));
                g.FillEllipse(iris, w * 0.36f, w * 0.36f, w * 0.28f, w * 0.28f);
                break;
            }

            case TrayIconStyle.RpgCrystal:
            {
                var gem = new[]
                {
                    new PointF(w * 0.50f, pad),
                    new PointF(w * 0.86f, w * 0.38f),
                    new PointF(w * 0.72f, w - pad),
                    new PointF(w * 0.28f, w - pad),
                    new PointF(w * 0.14f, w * 0.38f)
                };
                using var gemBr = new LinearGradientBrush(rect,
                    perf ? Color.FromArgb(255, 245, 158, 11) : Color.FromArgb(255, 56, 189, 248),
                    perf ? Color.FromArgb(255, 225, 29, 72) : Color.FromArgb(255, 124, 58, 237), 60f);
                g.FillPolygon(gemBr, gem);
                using var edge = new Pen(outlineCol, edgeStroke);
                g.DrawPolygon(edge, gem);
                using var facet = new Pen(Color.FromArgb(210, Color.White), Math.Max(1.1f, w * 0.065f));
                g.DrawLine(facet, w * 0.15f, w * 0.38f, w * 0.85f, w * 0.38f);
                g.DrawLine(facet, w * 0.50f, pad, w * 0.50f, w - pad);
                break;
            }

            case TrayIconStyle.MatrixDrop:
            {
                using var bgPath = CreateRoundedRectPath(rect, w * 0.20f);
                using var bg = new SolidBrush(perf ? Color.FromArgb(255, 36, 18, 10) : Color.FromArgb(255, 10, 26, 16));
                g.FillPath(bg, bgPath);
                Color colMain = perf ? Color.FromArgb(255, 249, 115, 22) : Color.FromArgb(255, 34, 197, 94);
                Color colBright = perf ? Color.FromArgb(255, 254, 240, 138) : Color.FromArgb(255, 187, 247, 208);
                using var pen = new Pen(colMain, Math.Max(1.6f, w * 0.12f)) { StartCap = LineCap.Round, EndCap = LineCap.Round };
                using var tipBr = new SolidBrush(colBright);
                foreach (var (x, y1, y2) in new[] { (0.27f, 0.18f, 0.62f), (0.50f, 0.14f, 0.82f), (0.73f, 0.26f, 0.58f) })
                {
                    g.DrawLine(pen, w * x, w * y1, w * x, w * y2);
                    g.FillEllipse(tipBr, w * x - w * 0.075f, w * y2 - w * 0.055f, w * 0.15f, w * 0.15f);
                }
                break;
            }

            case TrayIconStyle.SpaceSatellite:
            {
                using var planet = new LinearGradientBrush(rect,
                    perf ? Color.FromArgb(255, 239, 68, 68) : Color.FromArgb(255, 37, 99, 235),
                    perf ? Color.FromArgb(255, 245, 158, 11) : Color.FromArgb(255, 99, 102, 241), 45f);
                g.FillEllipse(planet, w * 0.24f, w * 0.24f, w * 0.52f, w * 0.52f);
                using var orbit = new Pen(perf ? Color.FromArgb(255, 253, 224, 71) : Color.FromArgb(255, 34, 211, 238), Math.Max(1.6f, w * 0.10f));
                g.DrawEllipse(orbit, pad, w * 0.34f, w - pad * 2f, w * 0.32f);
                using var moon = new SolidBrush(dark ? Color.White : Color.FromArgb(255, 15, 23, 42));
                g.FillEllipse(moon, w * 0.74f, w * 0.18f, w * 0.16f, w * 0.16f);
                break;
            }

            case TrayIconStyle.ArcReactor:
            {
                Color ringCol = perf ? Color.FromArgb(255, 249, 115, 22) : Color.FromArgb(255, 14, 165, 233);
                using var halo = new SolidBrush(Color.FromArgb(dark ? 45 : 35, ringCol));
                g.FillEllipse(halo, rect);
                using var outerPen = new Pen(ringCol, Math.Max(2.2f, w * 0.16f));
                g.DrawEllipse(outerPen, RectangleF.Inflate(rect, -w * 0.08f, -w * 0.08f));
                using var coreBr = new SolidBrush(perf ? Color.FromArgb(255, 253, 224, 71) : Color.FromArgb(255, 224, 242, 254));
                g.FillEllipse(coreBr, w * 0.34f, w * 0.34f, w * 0.32f, w * 0.32f);
                using var edge = new Pen(outlineCol, Math.Max(1.0f, w * 0.05f));
                g.DrawEllipse(edge, w * 0.34f, w * 0.34f, w * 0.32f, w * 0.32f);
                break;
            }

            case TrayIconStyle.JadeLantern:
            {
                using var bodyBr = new LinearGradientBrush(rect,
                    perf ? Color.FromArgb(255, 220, 38, 38) : Color.FromArgb(255, 16, 185, 129),
                    perf ? Color.FromArgb(255, 249, 115, 22) : Color.FromArgb(255, 5, 150, 105), 90f);
                g.FillEllipse(bodyBr, w * 0.14f, w * 0.18f, w * 0.72f, w * 0.64f);
                using var edge = new Pen(outlineCol, edgeStroke);
                g.DrawEllipse(edge, w * 0.14f, w * 0.18f, w * 0.72f, w * 0.64f);
                using var gold = new SolidBrush(Color.FromArgb(255, 245, 158, 11));
                g.FillRectangle(gold, w * 0.32f, w * 0.08f, w * 0.36f, w * 0.12f);
                g.FillRectangle(gold, w * 0.32f, w * 0.80f, w * 0.36f, w * 0.12f);
                using var core = new Pen(Color.FromArgb(230, 254, 240, 138), Math.Max(1.1f, w * 0.08f));
                g.DrawLine(core, w * 0.50f, w * 0.22f, w * 0.50f, w * 0.78f);
                break;
            }

            case TrayIconStyle.SakuraBlossom:
            {
                using var petalBr = new SolidBrush(perf ? Color.FromArgb(255, 244, 63, 94) : Color.FromArgb(255, 244, 114, 182));
                using var edge = new Pen(outlineCol, Math.Max(0.9f, w * 0.045f));
                double cx = w * 0.50, cy = w * 0.52, r = w * 0.26, pr = w * 0.18;
                for (int i = 0; i < 5; i++)
                {
                    double ang = -Math.PI / 2.0 + i * (2.0 * Math.PI / 5.0);
                    float px = (float)(cx + Math.Cos(ang) * r - pr);
                    float py = (float)(cy + Math.Sin(ang) * r - pr);
                    g.FillEllipse(petalBr, px, py, (float)(pr * 2), (float)(pr * 2));
                    g.DrawEllipse(edge, px, py, (float)(pr * 2), (float)(pr * 2));
                }
                using var centerBr = new SolidBrush(Color.FromArgb(255, 250, 204, 21));
                g.FillEllipse(centerBr, w * 0.38f, w * 0.40f, w * 0.24f, w * 0.24f);
                break;
            }

            case TrayIconStyle.RetroOscilloscope:
            {
                using var bgPath = CreateRoundedRectPath(rect, w * 0.20f);
                using var bg = new SolidBrush(Color.FromArgb(255, 26, 22, 14));
                g.FillPath(bg, bgPath);
                using var border = new Pen(Color.FromArgb(255, 160, 120, 62), Math.Max(1.1f, w * 0.065f));
                g.DrawPath(border, bgPath);
                using var wavePen = new Pen(perf ? Color.FromArgb(255, 251, 146, 60) : Color.FromArgb(255, 245, 158, 11), Math.Max(1.6f, w * 0.12f))
                { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
                g.DrawLines(wavePen, new[]
                {
                    new PointF(w * 0.14f, w * 0.52f),
                    new PointF(w * 0.28f, w * 0.52f),
                    new PointF(w * 0.40f, perf ? w * 0.18f : w * 0.28f),
                    new PointF(w * 0.54f, perf ? w * 0.82f : w * 0.72f),
                    new PointF(w * 0.68f, perf ? w * 0.28f : w * 0.40f),
                    new PointF(w * 0.86f, w * 0.52f)
                });
                break;
            }

            default:
            {
                using var path = CreateRoundedRectPath(rect, w * 0.24f);
                var c1 = perf ? Color.FromArgb(255, 220, 38, 38) : Color.FromArgb(255, 28, 78, 216);
                var c2 = perf ? Color.FromArgb(255, 245, 158, 11) : Color.FromArgb(255, 6, 182, 212);
                using var brush = new LinearGradientBrush(rect, c1, c2, 45f);
                g.FillPath(brush, path);

                float penWidth = Math.Max(1.6f, w * 0.13f);
                using var pen = new Pen(Color.White, penWidth)
                {
                    StartCap = LineCap.Round,
                    EndCap = LineCap.Round,
                    LineJoin = LineJoin.Round
                };
                g.DrawLines(pen, new[]
                {
                    new PointF(w * 0.25f, w * 0.72f),
                    new PointF(w * 0.25f, w * 0.28f),
                    new PointF(w * 0.50f, w * 0.56f),
                    new PointF(w * 0.75f, w * 0.28f),
                    new PointF(w * 0.75f, w * 0.72f)
                });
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
