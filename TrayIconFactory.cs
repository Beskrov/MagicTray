using Microsoft.Win32;
using System.Drawing.Drawing2D;

namespace MagicTray;

internal static class TrayIconFactory
{
    private static readonly Lock Gate = new();
    private static readonly Dictionary<(int Size, bool Dark, bool Performance, bool Update), Icon> Cache = [];

    /// <summary>Оранжевый акцент для индикатора обновления в трее.</summary>
    private static readonly Color UpdateAccent = Color.FromArgb(255, 140, 0);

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