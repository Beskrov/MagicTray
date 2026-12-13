using Microsoft.Win32;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace MagicTray;

internal static class TrayIconFactory
{
    private static readonly Lock Gate = new();
    private static readonly Dictionary<(int Size, bool Dark, bool Performance, bool Update), Icon> Cache = [];

    /// <summary>Оранжевый акцент для индикатора обновления в трее.</summary>
    private static readonly Color UpdateAccent = Color.FromArgb(255, 140, 0);

    /// <summary>Мягкий голубой акцент для значка «Справка и батарея» в меню трея.</summary>
    private static readonly Color InfoAccent = Color.FromArgb(255, 59, 130, 246);

    /// <summary>
    /// Рисует яркий оранжевый значок-бейдж (HBITMAP 32bpp PArgb) с белой стрелкой вверх
    /// для пункта «Обновить MagicTray» в системном контекстном меню трея.
    /// Вызывающий код (или <see cref="NativePopupMenu"/>) освобождает дескриптор через DeleteObject.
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
    /// для выделения пункта «Справка и батарея...» в контекстном меню трея.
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
        int size = Math.Max(16, explicitSize ?? NativeMethods.GetSystemMetrics(49));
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

    internal static Icon Create(bool performanceMode, bool updateAvailable = false)
    {
        const int smCxSmallIcon = 49;
        var size = Math.Max(16, NativeMethods.GetSystemMetrics(smCxSmallIcon));
        var dark = IsDarkTheme;
        lock (Gate)
        {
            if (Cache.TryGetValue((size, dark, performanceMode, updateAvailable), out var cached))
                return cached;

            var icon = Render(size, dark, performanceMode, updateAvailable);
            Cache[(size, dark, performanceMode, updateAvailable)] = icon;
            return icon;
        }
    }

    private static Icon Render(int size, bool dark, bool performanceMode, bool updateAvailable)
    {
        using var bmp = new Bitmap(size, size);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.Clear(Color.Transparent);

            float pad = Math.Max(1f, size * 0.05f);
            var rect = new RectangleF(pad, pad, size - pad * 2f, size - pad * 2f);
            float rad = size * 0.24f;
            float d = rad * 2f;

            using var path = new GraphicsPath();
            path.AddArc(rect.X, rect.Y, d, d, 180, 90);
            path.AddArc(rect.Right - d, rect.Y, d, d, 270, 90);
            path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0, 90);
            path.AddArc(rect.X, rect.Bottom - d, d, d, 90, 90);
            path.CloseFigure();

            var c1 = performanceMode ? Color.FromArgb(255, 220, 38, 38) : Color.FromArgb(255, 28, 78, 216);
            var c2 = performanceMode ? Color.FromArgb(255, 245, 158, 11) : Color.FromArgb(255, 6, 182, 212);

            using var brush = new LinearGradientBrush(rect, c1, c2, 45f);
            g.FillPath(brush, path);

            float penWidth = Math.Max(1.6f, size * 0.13f);
            using var pen = new Pen(Color.White, penWidth)
            {
                StartCap = LineCap.Round,
                EndCap = LineCap.Round,
                LineJoin = LineJoin.Round
            };

            var pts = new[]
            {
                new PointF(size * 0.25f, size * 0.72f),
                new PointF(size * 0.25f, size * 0.28f),
                new PointF(size * 0.50f, size * 0.56f),
                new PointF(size * 0.75f, size * 0.28f),
                new PointF(size * 0.75f, size * 0.72f)
            };
            g.DrawLines(pen, pts);

            if (updateAvailable)
            {
                float dotSize = Math.Max(5f, size * 0.34f);
                var dotRect = new RectangleF(size - dotSize - 0.5f, 0.5f, dotSize, dotSize);
                using var ringBrush = new SolidBrush(dark ? Color.FromArgb(255, 24, 24, 24) : Color.White);
                var ringRect = RectangleF.Inflate(dotRect, 1.2f, 1.2f);
                g.FillEllipse(ringBrush, ringRect);

                using var dotBrush = new SolidBrush(UpdateAccent);
                g.FillEllipse(dotBrush, dotRect);
            }
        }

        return Icon.FromHandle(bmp.GetHicon());
    }
}