using System.Drawing;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.Win32;

namespace MagicTray;

internal sealed record LayoutClippingIssue(
    string ControlPath,
    string Reason,
    Rectangle ControlBounds,
    Size ParentClientSize);

internal enum AppThemeMode
{
    Auto = 0,
    Light = 1,
    Dark = 2
}

internal enum AppStylePreset
{
    Classic = 0,
    CyberpunkNeon = 1,
    RetroArcade = 2,
    MatrixTerminal = 3,
    CosmicOrbit = 4,
    JadeEmpire = 5,
    SakuraTokyo = 6,
    RetroAmber = 7
}

internal readonly record struct ThemeColors(
    bool IsDark,
    Color Background,
    Color Surface,
    Color InputBackground,
    Color Foreground,
    Color MutedForeground,
    Color Border,
    Color ButtonBack,
    Color ButtonHover,
    Color Link,
    Color ActiveLink,
    Color Accent);

/// <summary>
/// Единая палитра и оформление окон MagicTray (Светлая / Тёмная / Как в системе),
/// включая нативную тёмную рамку заголовка Windows 11 (DWMWA_USE_IMMERSIVE_DARK_MODE).
/// </summary>
internal static class ThemePalette
{
    private const string SettingsPath = @"Software\MagicTray";
    private const string ThemeValueName = "AppTheme";
    private const int DwmwaUseImmersiveDarkMode = 20;
    private const int DwmwaUseImmersiveDarkModeLegacy = 19;
    private const int DwmwaWindowCornerPreference = 33;
    private const int DwmwcpRound = 2;
    private const int WmSetRedraw = 0x000B;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

    [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
    private static extern int SetWindowTheme(IntPtr hwnd, string? subAppName, string? subIdList);

    // Официальные неэкспортированные по имени ординалы Windows 10 (1903+) / Windows 11
    // для нативной тёмной/светлой темы системных Win32-меню (TrackPopupMenuEx).
    [DllImport("uxtheme.dll", EntryPoint = "#133", SetLastError = true)]
    private static extern bool AllowDarkModeForWindow(IntPtr hwnd, bool allow);

    [DllImport("uxtheme.dll", EntryPoint = "#135", SetLastError = true)]
    private static extern int SetPreferredAppMode(int preferredAppMode);

    [DllImport("uxtheme.dll", EntryPoint = "#136", SetLastError = true)]
    private static extern void FlushMenuThemes();

    /// <summary>
    /// Применяет тему (Auto / Light / Dark) к нативным Win32-меню трея и подменю.
    /// </summary>
    internal static void ApplyProcessMenuTheme(IntPtr ownerHwnd = default)
    {
        try
        {
            // PreferredAppMode: 1 = AllowDark (Auto), 2 = ForceDark, 3 = ForceLight
            int preferred = Mode switch
            {
                AppThemeMode.Dark => 2,
                AppThemeMode.Light => 3,
                _ => 1
            };
            _ = SetPreferredAppMode(preferred);
            if (ownerHwnd != IntPtr.Zero)
                _ = AllowDarkModeForWindow(ownerHwnd, IsDarkActive);
            FlushMenuThemes();
        }
        catch
        {
            // На старых версиях Windows (до 1903) ординалы могут отсутствовать — безопасно игнорируем.
        }
    }

    private static readonly Color SuccessLight = Color.FromArgb(16, 155, 108);
    private static readonly Color SuccessDark = Color.FromArgb(78, 196, 148);
    private static readonly Color WarningLight = Color.FromArgb(196, 120, 10);
    private static readonly Color WarningDark = Color.FromArgb(226, 176, 78);
    private static readonly Color DangerLight = Color.FromArgb(210, 44, 44);
    private static readonly Color DangerDark = Color.FromArgb(222, 114, 114);

    /// <summary>
    /// Переносит длинные однострочные всплывающие подсказки по словам (~62 симв. для RU/EN, ~34 для CJK),
    /// сохраняя существующие переносы строк и не разрывая URL.
    /// </summary>
    internal static string WrapTooltipText(string? text, int maxLineChars = 62)
    {
        if (string.IsNullOrWhiteSpace(text))
            return string.Empty;

        int cjkCount = 0;
        foreach (char ch in text)
        {
            if (ch >= '\u4E00' && ch <= '\u9FFF')
                cjkCount++;
        }
        int limit = cjkCount >= Math.Max(6, text.Length / 4)
            ? Math.Max(22, Math.Min(34, maxLineChars / 2 + 3))
            : Math.Max(36, maxLineChars);

        string normalized = text.Replace("\r\n", "\n");
        string[] paragraphs = normalized.Split('\n');
        var result = new System.Text.StringBuilder(text.Length + 16);

        for (int pIdx = 0; pIdx < paragraphs.Length; pIdx++)
        {
            if (pIdx > 0)
                result.Append('\n');

            string para = paragraphs[pIdx];
            if (para.Length <= limit)
            {
                result.Append(para);
                continue;
            }

            // CJK text without spaces: wrap by character budget
            if (cjkCount >= Math.Max(6, para.Length / 3) && !para.Contains(' '))
            {
                for (int i = 0; i < para.Length; i += limit)
                {
                    if (i > 0) result.Append('\n');
                    int len = Math.Min(limit, para.Length - i);
                    result.Append(para, i, len);
                }
                continue;
            }

            string[] words = para.Split(' ');
            int curLen = 0;
            for (int wIdx = 0; wIdx < words.Length; wIdx++)
            {
                string w = words[wIdx];
                if (curLen == 0)
                {
                    result.Append(w);
                    curLen = w.Length;
                }
                else if (curLen + 1 + w.Length <= limit)
                {
                    result.Append(' ').Append(w);
                    curLen += 1 + w.Length;
                }
                else
                {
                    result.Append('\n').Append(w);
                    curLen = w.Length;
                }
            }
        }

        return result.ToString();
    }

    internal static void SetToolTip(ToolTip tip, Control control, string? text, int maxLineChars = 62)
    {
        if (tip is null || control is null || control.IsDisposed)
            return;
        tip.SetToolTip(control, WrapTooltipText(text, maxLineChars));
    }

    internal sealed class WrappedToolTip : ToolTip
    {
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        internal int MaxLineChars { get; set; } = 62;

        public new void SetToolTip(Control control, string? caption)
            => base.SetToolTip(control, WrapTooltipText(caption, MaxLineChars));
    }

    internal static Color SuccessColor => IsDarkActive ? SuccessDark : SuccessLight;
    internal static Color WarningColor => IsDarkActive ? WarningDark : WarningLight;
    internal static Color DangerColor => IsDarkActive ? DangerDark : DangerLight;

    internal static Font BaseFont { get; } = new("Segoe UI", 9f, FontStyle.Regular);
    internal static Font TitleFont { get; } = new("Segoe UI", 10.5f, FontStyle.Bold);
    internal static Font HeroScoreFont { get; } = new("Segoe UI", 16f, FontStyle.Bold);
    internal static Font HeroMetricFont { get; } = new("Segoe UI", 14.5f, FontStyle.Bold);
    internal static Font BoldFont { get; } = new("Segoe UI", 9f, FontStyle.Bold);
    internal static Font SmallFont { get; } = new("Segoe UI", 8.5f, FontStyle.Regular);
    internal static Font SmallBoldFont { get; } = new("Segoe UI", 8.5f, FontStyle.Bold);

    private static readonly ThemeColors LightColors = new(
        IsDark: false,
        Background: Color.FromArgb(247, 248, 250),
        Surface: Color.White,
        InputBackground: Color.White,
        Foreground: Color.FromArgb(24, 26, 30),
        MutedForeground: Color.FromArgb(100, 106, 118),
        Border: Color.FromArgb(212, 217, 226),
        ButtonBack: Color.FromArgb(238, 241, 246),
        ButtonHover: Color.FromArgb(224, 230, 240),
        Link: Color.FromArgb(0, 102, 204),
        ActiveLink: Color.FromArgb(0, 74, 153),
        Accent: Color.FromArgb(0, 120, 212));

    private static readonly ThemeColors DarkColors = new(
        IsDark: true,
        Background: Color.FromArgb(30, 32, 37),
        Surface: Color.FromArgb(39, 42, 49),
        InputBackground: Color.FromArgb(46, 50, 58),
        Foreground: Color.FromArgb(224, 228, 235),
        MutedForeground: Color.FromArgb(148, 156, 170),
        Border: Color.FromArgb(56, 61, 72),
        ButtonBack: Color.FromArgb(50, 54, 64),
        ButtonHover: Color.FromArgb(62, 67, 79),
        Link: Color.FromArgb(116, 178, 238),
        ActiveLink: Color.FromArgb(156, 202, 246),
        Accent: Color.FromArgb(72, 138, 212));

    internal static ThemeColors DarkPaletteForTests => DarkColors;
    internal static ThemeColors LightPaletteForTests => LightColors;

    internal static AppStylePreset ActiveStylePreset
        => SafeModePolicy.IsFeatureAllowed(SafeModeFeature.AppStylePreset)
            ? HardwareSettings.ExperimentalAppStylePreset
            : AppStylePreset.Classic;

    internal static string GetStylePresetLabel(AppStylePreset preset) => preset switch
    {
        AppStylePreset.CyberpunkNeon => L.T("Ночной неон", "Midnight Neon", "午夜霓虹"),
        AppStylePreset.RetroArcade => L.T("Пиксельная аркада (8-бит)", "Pixel Arcade (8-bit)", "复古像素（8-bit）"),
        AppStylePreset.MatrixTerminal => L.T("Цифровой терминал", "Digital Terminal", "数字终端"),
        AppStylePreset.CosmicOrbit => L.T("Звёздная орбита", "Starlight Orbit", "星际轨道"),
        AppStylePreset.JadeEmpire => L.T("Нефрит и золото", "Jade & Gold", "翡翠鎏金"),
        AppStylePreset.SakuraTokyo => L.T("Весенняя сакура", "Spring Blossom", "春日樱华"),
        AppStylePreset.RetroAmber => L.T("Винтажный янтарь (ЭЛТ)", "Vintage Amber (CRT)", "复古琥珀（CRT）"),
        _ => L.T("Стандартный MagicTray", "Classic MagicTray", "经典 MagicTray")
    };

    internal static ThemeColors GetPresetColors(AppStylePreset preset, bool isDark)
    {
        if (preset == AppStylePreset.Classic)
            return isDark ? DarkColors : LightColors;

        return (preset, isDark) switch
        {
            (AppStylePreset.CyberpunkNeon, true) => new(
                true, Color.FromArgb(18, 19, 31), Color.FromArgb(26, 28, 46), Color.FromArgb(34, 37, 60),
                Color.FromArgb(236, 240, 255), Color.FromArgb(156, 166, 202), Color.FromArgb(62, 68, 108),
                Color.FromArgb(38, 42, 70), Color.FromArgb(52, 58, 94),
                Color.FromArgb(0, 212, 255), Color.FromArgb(110, 232, 255), Color.FromArgb(0, 188, 228)),
            (AppStylePreset.CyberpunkNeon, false) => new(
                false, Color.FromArgb(241, 244, 252), Color.White, Color.White,
                Color.FromArgb(22, 24, 42), Color.FromArgb(90, 96, 130), Color.FromArgb(196, 204, 232),
                Color.FromArgb(230, 234, 248), Color.FromArgb(214, 220, 242),
                Color.FromArgb(0, 128, 184), Color.FromArgb(0, 96, 146), Color.FromArgb(0, 150, 204)),

            (AppStylePreset.RetroArcade, true) => new(
                true, Color.FromArgb(26, 20, 38), Color.FromArgb(36, 28, 52), Color.FromArgb(46, 36, 66),
                Color.FromArgb(244, 236, 252), Color.FromArgb(174, 156, 204), Color.FromArgb(84, 62, 120),
                Color.FromArgb(52, 40, 74), Color.FromArgb(68, 52, 96),
                Color.FromArgb(255, 114, 190), Color.FromArgb(255, 160, 214), Color.FromArgb(216, 72, 154)),
            (AppStylePreset.RetroArcade, false) => new(
                false, Color.FromArgb(250, 244, 252), Color.White, Color.White,
                Color.FromArgb(36, 22, 52), Color.FromArgb(112, 88, 138), Color.FromArgb(218, 198, 232),
                Color.FromArgb(242, 230, 248), Color.FromArgb(230, 214, 240),
                Color.FromArgb(176, 36, 118), Color.FromArgb(136, 20, 88), Color.FromArgb(196, 48, 134)),

            (AppStylePreset.MatrixTerminal, true) => new(
                true, Color.FromArgb(14, 24, 18), Color.FromArgb(20, 34, 25), Color.FromArgb(26, 44, 32),
                Color.FromArgb(216, 244, 224), Color.FromArgb(132, 182, 148), Color.FromArgb(42, 76, 54),
                Color.FromArgb(28, 48, 35), Color.FromArgb(38, 66, 48),
                Color.FromArgb(64, 224, 128), Color.FromArgb(124, 244, 168), Color.FromArgb(34, 178, 92)),
            (AppStylePreset.MatrixTerminal, false) => new(
                false, Color.FromArgb(242, 249, 244), Color.White, Color.White,
                Color.FromArgb(18, 34, 24), Color.FromArgb(84, 118, 96), Color.FromArgb(196, 220, 204),
                Color.FromArgb(230, 242, 234), Color.FromArgb(214, 232, 220),
                Color.FromArgb(14, 128, 62), Color.FromArgb(8, 96, 44), Color.FromArgb(18, 146, 72)),

            (AppStylePreset.CosmicOrbit, true) => new(
                true, Color.FromArgb(16, 24, 36), Color.FromArgb(23, 35, 52), Color.FromArgb(30, 44, 64),
                Color.FromArgb(228, 238, 250), Color.FromArgb(144, 168, 198), Color.FromArgb(46, 70, 100),
                Color.FromArgb(33, 49, 72), Color.FromArgb(44, 65, 95),
                Color.FromArgb(92, 188, 255), Color.FromArgb(150, 214, 255), Color.FromArgb(48, 148, 230)),
            (AppStylePreset.CosmicOrbit, false) => new(
                false, Color.FromArgb(242, 247, 253), Color.White, Color.White,
                Color.FromArgb(18, 30, 48), Color.FromArgb(86, 108, 136), Color.FromArgb(198, 214, 234),
                Color.FromArgb(230, 239, 249), Color.FromArgb(214, 228, 244),
                Color.FromArgb(16, 102, 194), Color.FromArgb(10, 74, 150), Color.FromArgb(24, 118, 216)),

            (AppStylePreset.JadeEmpire, true) => new(
                true, Color.FromArgb(18, 29, 27), Color.FromArgb(26, 41, 38), Color.FromArgb(34, 52, 48),
                Color.FromArgb(240, 238, 226), Color.FromArgb(164, 180, 168), Color.FromArgb(52, 82, 74),
                Color.FromArgb(36, 56, 51), Color.FromArgb(48, 74, 67),
                Color.FromArgb(226, 186, 86), Color.FromArgb(244, 210, 122), Color.FromArgb(40, 168, 132)),
            (AppStylePreset.JadeEmpire, false) => new(
                false, Color.FromArgb(246, 248, 244), Color.White, Color.White,
                Color.FromArgb(22, 36, 32), Color.FromArgb(92, 114, 106), Color.FromArgb(200, 216, 208),
                Color.FromArgb(234, 240, 236), Color.FromArgb(218, 228, 222),
                Color.FromArgb(16, 118, 92), Color.FromArgb(12, 88, 68), Color.FromArgb(20, 136, 106)),

            (AppStylePreset.SakuraTokyo, true) => new(
                true, Color.FromArgb(32, 24, 31), Color.FromArgb(43, 33, 42), Color.FromArgb(54, 41, 52),
                Color.FromArgb(248, 236, 242), Color.FromArgb(190, 160, 178), Color.FromArgb(84, 62, 80),
                Color.FromArgb(58, 44, 56), Color.FromArgb(74, 56, 72),
                Color.FromArgb(244, 146, 182), Color.FromArgb(255, 184, 210), Color.FromArgb(224, 102, 148)),
            (AppStylePreset.SakuraTokyo, false) => new(
                false, Color.FromArgb(253, 246, 249), Color.White, Color.White,
                Color.FromArgb(42, 24, 36), Color.FromArgb(122, 92, 110), Color.FromArgb(232, 206, 218),
                Color.FromArgb(248, 236, 242), Color.FromArgb(240, 222, 232),
                Color.FromArgb(192, 56, 108), Color.FromArgb(152, 34, 80), Color.FromArgb(212, 74, 126)),

            (AppStylePreset.RetroAmber, true) => new(
                true, Color.FromArgb(28, 23, 18), Color.FromArgb(38, 31, 24), Color.FromArgb(48, 40, 31),
                Color.FromArgb(248, 232, 204), Color.FromArgb(184, 160, 124), Color.FromArgb(82, 66, 48),
                Color.FromArgb(54, 44, 34), Color.FromArgb(70, 57, 44),
                Color.FromArgb(246, 176, 62), Color.FromArgb(255, 204, 110), Color.FromArgb(218, 138, 28)),
            (AppStylePreset.RetroAmber, false) => new(
                false, Color.FromArgb(252, 248, 240), Color.White, Color.White,
                Color.FromArgb(40, 30, 18), Color.FromArgb(118, 98, 72), Color.FromArgb(224, 210, 186),
                Color.FromArgb(244, 236, 222), Color.FromArgb(234, 222, 202),
                Color.FromArgb(176, 98, 8), Color.FromArgb(138, 72, 4), Color.FromArgb(198, 114, 16)),

            _ => isDark ? DarkColors : LightColors
        };
    }

    internal static float? DpiScaleOverrideForTest { get; set; }

    private static int ScalePx(Control c, int px)
        => DpiScaleOverrideForTest is { } ov ? (int)Math.Round(px * ov) : c.LogicalToDeviceUnits(px);

    internal static int Scale(Control c, int px) => ScalePx(c, px);

    internal static Size ScaleSize(Control c, int w, int h) => new(ScalePx(c, w), ScalePx(c, h));

    internal static Padding ScalePadding(Control c, int all)
    {
        int s = ScalePx(c, all);
        return new Padding(s);
    }

    internal static Padding ScalePadding(Control c, int left, int top, int right, int bottom) => new(
        ScalePx(c, left),
        ScalePx(c, top),
        ScalePx(c, right),
        ScalePx(c, bottom));

    internal static int MeasureComboWidth(ComboBox combo, Control dpiHost, int minLogicalWidth = 120)
    {
        int maxTextWidth = 0;
        var font = combo.Font ?? BaseFont;
        foreach (var item in combo.Items)
            maxTextWidth = Math.Max(maxTextWidth, TextRenderer.MeasureText(item?.ToString() ?? "", font).Width);
        return Math.Max(maxTextWidth + Scale(dpiHost, 40), Scale(dpiHost, minLogicalWidth));
    }

    private static readonly ConditionalWeakTable<Form, object> DynamicGuardAttached = new();
    private static readonly MethodInfo? ControlGetStateMethod =
        typeof(Control).GetMethod("GetState", BindingFlags.Instance | BindingFlags.NonPublic);
    private static readonly object[] StateVisibleArg = [2]; // Control.STATE_VISIBLE

    internal static bool IsSelfVisible(Control c)
    {
        if (c.Visible)
            return true;
        if (ControlGetStateMethod is not null)
        {
            try
            {
                return ControlGetStateMethod.Invoke(c, StateVisibleArg) is true;
            }
            catch
            {
                // Fallback below
            }
        }
        return c is not Form;
    }

    internal static IReadOnlyList<LayoutClippingIssue> InspectLayoutOverflow(Control root)
    {
        var issues = new List<LayoutClippingIssue>();
        if (root is null || root.IsDisposed)
            return issues;

        root.PerformLayout();
        InspectRecursive(root, string.IsNullOrEmpty(root.Name) ? root.GetType().Name : root.Name, issues);
        return issues;
    }

    private static bool IsLeafOrNativeScrolledControl(Control c) => c is ListView
        or DataGridView or TreeView or ListBox or ComboBox or TextBoxBase
        or TrackBar or NumericUpDown or ProgressBar or ScrollBar or Splitter;

    private static void InspectRecursive(Control parent, string path, List<LayoutClippingIssue> issues)
    {
        if (IsLeafOrNativeScrolledControl(parent))
            return;

        bool parentAutoScroll = parent is ScrollableControl sc && sc.AutoScroll;
        var clientSize = parent.ClientSize;

        foreach (Control c in parent.Controls)
        {
            if (!IsSelfVisible(c) || c is ScrollBar or Splitter || c.Width <= 0 || c.Height <= 0)
                continue;

            string childLabel = string.IsNullOrEmpty(c.Name)
                ? (string.IsNullOrWhiteSpace(c.Text) ? c.GetType().Name : $"{c.GetType().Name}(\"{c.Text.Replace("\r", "").Replace("\n", " ")}\")")
                : c.Name;
            string childPath = $"{path}/{childLabel}";

            if (c.Right > clientSize.Width + 2 && !(parentAutoScroll && (c is DataGridView or ListView)))
            {
                issues.Add(new LayoutClippingIssue(
                    childPath,
                    $"Right edge {c.Right}px > parent width {clientSize.Width}px",
                    c.Bounds,
                    clientSize));
            }

            if (!parentAutoScroll && c.Bottom > clientSize.Height + 2)
            {
                issues.Add(new LayoutClippingIssue(
                    childPath,
                    $"Bottom edge {c.Bottom}px > parent height {clientSize.Height}px",
                    c.Bounds,
                    clientSize));
            }

            if (c is Button btn && !string.IsNullOrEmpty(btn.Text) && !btn.Text.Contains('\n'))
            {
                var font = btn.Font ?? BaseFont;
                var textSize = TextRenderer.MeasureText(btn.Text, font, new Size(int.MaxValue, int.MaxValue), TextFormatFlags.SingleLine);
                int minNeeded = textSize.Width + btn.Padding.Horizontal + 6;
                if (btn.Width + 2 < minNeeded && btn.Height < textSize.Height * 2)
                {
                    issues.Add(new LayoutClippingIssue(
                        childPath,
                        $"Button '{btn.Text}' needs {minNeeded}px width, has {btn.Width}px",
                        btn.Bounds,
                        clientSize));
                }
            }

            if (c.HasChildren)
                InspectRecursive(c, childPath, issues);
        }
    }

    private static bool HasScrollableContentArea(Control root)
    {
        foreach (Control c in root.Controls)
        {
            if (!IsSelfVisible(c)) continue;
            if ((c is ScrollableControl sc && sc.AutoScroll && c is not Form)
                || c is ListView or ListBox or DataGridView or TreeView
                || (c is TextBox tb && tb.Multiline))
                return true;
            if (c.HasChildren && HasScrollableContentArea(c))
                return true;
        }
        return false;
    }

    internal static void EnsureFormFitsContent(
        Form form,
        double maxWidthRatio = 0.92,
        double maxHeightRatio = 0.90,
        Rectangle? workingAreaOverride = null)
    {
        if (form.IsDisposed || form.WindowState is FormWindowState.Minimized or FormWindowState.Maximized)
            return;

        var wa = workingAreaOverride
            ?? (form.IsHandleCreated ? Screen.FromControl(form).WorkingArea : Screen.FromPoint(Cursor.Position).WorkingArea);
        int maxW = Math.Max(320, (int)Math.Floor(wa.Width * maxWidthRatio));
        int maxH = Math.Max(240, (int)Math.Floor(wa.Height * maxHeightRatio));

        if (form.FormBorderStyle != FormBorderStyle.None && form.Controls.Count > 0)
        {
            int chromeW = Math.Max(16, form.Width - form.ClientSize.Width);
            int chromeH = Math.Max(39, form.Height - form.ClientSize.Height);
            int maxClientW = Math.Max(300, maxW - chromeW);
            int maxClientH = Math.Max(200, maxH - chromeH);
            bool hasMainScrollArea = HasScrollableContentArea(form);

            for (int pass = 0; pass < 3; pass++)
            {
                form.PerformLayout();

                // Поправляем кнопки без AutoSize, если их текст не помещается по ширине.
                ExpandUndersizedButtons(form);
                if (ConstrainOverwideLabels(form))
                    form.PerformLayout();

                int extraW = 0;
                int extraH = 0;
                MeasureNeededExpansion(form, maxClientW, hasMainScrollArea, ref extraW, ref extraH);

                if (extraW <= 0 && extraH <= 0)
                    break;

                int minW = Math.Min(form.ClientSize.Width, maxClientW);
                int minH = Math.Min(form.ClientSize.Height, maxClientH);
                int nextClientW = Math.Clamp(form.ClientSize.Width + extraW, minW, maxClientW);
                int nextClientH = Math.Clamp(form.ClientSize.Height + extraH, minH, maxClientH);
                if (nextClientW == form.ClientSize.Width && nextClientH == form.ClientSize.Height)
                    break;

                form.ClientSize = new Size(nextClientW, nextClientH);
            }

            form.PerformLayout();
        }

        if (form.MinimumSize.Width > maxW || form.MinimumSize.Height > maxH)
            form.MinimumSize = new Size(Math.Min(form.MinimumSize.Width, maxW), Math.Min(form.MinimumSize.Height, maxH));

        int w = Math.Min(form.Width, maxW);
        int h = Math.Min(form.Height, maxH);
        if (w != form.Width || h != form.Height)
            form.Size = new Size(w, h);

        if (form.Visible && (form.Right > wa.Right || form.Bottom > wa.Bottom || form.Left < wa.Left || form.Top < wa.Top))
        {
            int x = Math.Clamp(form.Left, wa.Left, Math.Max(wa.Left, wa.Right - form.Width));
            int y = Math.Clamp(form.Top, wa.Top, Math.Max(wa.Top, wa.Bottom - form.Height));
            form.Location = new Point(x, y);
        }
    }

    private static bool ConstrainOverwideLabels(Control parent)
    {
        bool changed = false;
        int availW = parent.ClientSize.Width - parent.Padding.Horizontal;
        foreach (Control c in parent.Controls)
        {
            if (!IsSelfVisible(c)) continue;
            if (c is Label lbl
                && lbl.AutoSize
                && !lbl.AutoEllipsis
                && lbl.MaximumSize.IsEmpty
                && lbl.Text.Length > 50
                && availW >= 260
                && parent is TableLayoutPanel or FlowLayoutPanel)
            {
                int targetMaxW = Math.Max(220, availW - lbl.Margin.Horizontal - 4);
                if (lbl.PreferredWidth > targetMaxW)
                {
                    lbl.MaximumSize = new Size(targetMaxW, 0);
                    changed = true;
                }
            }
            if (c.HasChildren && !IsLeafOrNativeScrolledControl(c))
            {
                if (ConstrainOverwideLabels(c))
                    changed = true;
            }
        }
        return changed;
    }

    private static void ExpandUndersizedButtons(Control parent)
    {
        foreach (Control c in parent.Controls)
        {
            if (!IsSelfVisible(c)) continue;
            if (c is Button btn && !string.IsNullOrEmpty(btn.Text) && !btn.Text.Contains('\n'))
            {
                var font = btn.Font ?? BaseFont;
                var textSize = TextRenderer.MeasureText(btn.Text, font, new Size(int.MaxValue, int.MaxValue), TextFormatFlags.SingleLine);
                int minNeeded = textSize.Width + btn.Padding.Horizontal + 8;
                if (btn.Width + 2 < minNeeded && btn.Height < textSize.Height * 2)
                {
                    if (btn.AutoSize)
                        btn.MinimumSize = new Size(Math.Max(btn.MinimumSize.Width, minNeeded), btn.MinimumSize.Height);
                    else
                        btn.Width = minNeeded;
                }
            }
            if (c.HasChildren && !IsLeafOrNativeScrolledControl(c))
                ExpandUndersizedButtons(c);
        }
    }

    private static void MeasureNeededExpansion(
        Control parent,
        int maxClientW,
        bool hasMainScrollArea,
        ref int extraW,
        ref int extraH)
    {
        if (IsLeafOrNativeScrolledControl(parent))
            return;

        bool parentAutoScroll = parent is ScrollableControl sc && sc.AutoScroll && parent is not Form;
        var clientSize = parent.ClientSize;

        if (!parentAutoScroll && parent is FlowLayoutPanel { WrapContents: false } flp
            && flp.Controls.Cast<Control>().Any(ch => IsSelfVisible(ch) && ch is not Label))
        {
            var pref = parent.GetPreferredSize(new Size(maxClientW, 0));
            if (pref.Width > clientSize.Width + 2)
                extraW = Math.Max(extraW, pref.Width - clientSize.Width + 4);
        }

        foreach (Control c in parent.Controls)
        {
            if (!IsSelfVisible(c) || c is ScrollBar or Splitter || c.Width <= 0 || c.Height <= 0)
                continue;

            bool isWrappableLongLabel = c is Label lbl && (lbl.AutoEllipsis || !lbl.MaximumSize.IsEmpty || lbl.Text.Length > 45);
            if (!isWrappableLongLabel && c.Right > clientSize.Width + 2 && !(parentAutoScroll && (c is DataGridView or ListView)))
                extraW = Math.Max(extraW, c.Right + c.Margin.Right - clientSize.Width + 6);

            bool allowHeightExpand = !hasMainScrollArea || !parentAutoScroll;
            if (allowHeightExpand && !parentAutoScroll && c.Bottom > clientSize.Height + 2)
                extraH = Math.Max(extraH, c.Bottom + c.Margin.Bottom - clientSize.Height + 6);

            if (c.HasChildren)
                MeasureNeededExpansion(c, maxClientW, hasMainScrollArea, ref extraW, ref extraH);
        }
    }

    internal static void ClampFormToWorkingArea(Form form, double maxWidthRatio = 0.92, double maxHeightRatio = 0.90)
    {
        EnsureFormFitsContent(form, maxWidthRatio, maxHeightRatio);

        if (form.FormBorderStyle != FormBorderStyle.None && !DynamicGuardAttached.TryGetValue(form, out _))
        {
            DynamicGuardAttached.Add(form, new object());
            form.Shown += (_, _) =>
            {
                if (!form.IsDisposed)
                    EnsureFormFitsContent(form, maxWidthRatio, maxHeightRatio);
            };
            form.DpiChanged += (_, _) =>
            {
                if (!form.IsDisposed && form.IsHandleCreated)
                    form.BeginInvoke(() =>
                    {
                        if (!form.IsDisposed)
                            EnsureFormFitsContent(form, maxWidthRatio, maxHeightRatio);
                    });
            };
        }
    }

    internal static IWin32Window? ResolveSafeOwner(IWin32Window? owner)
        => owner is Control c && (c.IsDisposed || c.Disposing || !c.IsHandleCreated || !c.Visible)
            ? null
            : owner;

    internal static DialogResult ShowDialogSafe(Form dialog, IWin32Window? owner)
        => ResolveSafeOwner(owner) is { } safeOwner
            ? dialog.ShowDialog(safeOwner)
            : dialog.ShowDialog();

    internal static bool TrySetClipboardText(string? text)
    {
        if (string.IsNullOrEmpty(text))
            return false;

        for (int attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                Clipboard.SetText(text);
                return true;
            }
            catch
            {
                if (attempt < 2)
                    Thread.Sleep(25);
            }
        }
        return false;
    }

    private const long SystemThemeCacheTtlMs = 1000;
    private static readonly Lock ThemeCacheLock = new();
    private static AppThemeMode? _cachedMode;
    private static bool _cachedSystemAppsDark;
    private static long _systemAppsDarkExpiresTick;
    private static int _themeWatcherAttached;

    private static void EnsureThemeWatcher()
    {
        if (Interlocked.Exchange(ref _themeWatcherAttached, 1) != 0)
            return;
        try
        {
            SystemEvents.UserPreferenceChanged += (_, e) =>
            {
                if (e.Category is UserPreferenceCategory.General or UserPreferenceCategory.Color or UserPreferenceCategory.VisualStyle)
                    InvalidateThemeCache();
            };
        }
        catch
        {
            // В тестовых/изолированных средах подписка может быть недоступна — полагаемся на TTL-кэш.
        }
    }

    internal static void InvalidateThemeCache()
    {
        lock (ThemeCacheLock)
        {
            _cachedMode = null;
            _systemAppsDarkExpiresTick = 0;
        }
    }

    internal static AppThemeMode Mode
    {
        get
        {
            lock (ThemeCacheLock)
            {
                if (_cachedMode.HasValue)
                    return _cachedMode.Value;
            }

            AppThemeMode resolved = AppThemeMode.Auto;
            try
            {
                if (AppSettingsStore.GetValue(ThemeValueName) is { } raw)
                {
                    int val = Convert.ToInt32(raw);
                    if (Enum.IsDefined(typeof(AppThemeMode), val))
                        resolved = (AppThemeMode)val;
                }
            }
            catch { }

            lock (ThemeCacheLock)
                _cachedMode = resolved;
            return resolved;
        }
        set
        {
            lock (ThemeCacheLock)
                _cachedMode = value;
            AppSettingsStore.SetInt(ThemeValueName, (int)value);
            ApplyProcessMenuTheme();
        }
    }

    internal static void ResetModeCacheForTest()
    {
        lock (ThemeCacheLock)
            _cachedMode = null;
    }

    internal static bool IsSystemAppsDark()
    {
        EnsureThemeWatcher();
        long now = Environment.TickCount64;
        lock (ThemeCacheLock)
        {
            if (now < _systemAppsDarkExpiresTick)
                return _cachedSystemAppsDark;
        }

        bool dark = false;
        try
        {
            dark = Convert.ToInt32(Registry.GetValue(
                @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
                "AppsUseLightTheme", 1)) == 0;
        }
        catch { }

        lock (ThemeCacheLock)
        {
            _cachedSystemAppsDark = dark;
            _systemAppsDarkExpiresTick = now + SystemThemeCacheTtlMs;
        }
        return dark;
    }

    internal static bool ResolveIsDark(AppThemeMode mode, bool systemUsesDark) => mode switch
    {
        AppThemeMode.Dark => true,
        AppThemeMode.Light => false,
        _ => systemUsesDark
    };

    internal static bool IsDarkActive => ResolveIsDark(Mode, IsSystemAppsDark());

    internal static ThemeColors Current => GetPresetColors(ActiveStylePreset, IsDarkActive);

    internal static void ApplyTitleBar(IntPtr hwnd, bool dark)
    {
        if (hwnd == IntPtr.Zero) return;
        try
        {
            int useDark = dark ? 1 : 0;
            if (DwmSetWindowAttribute(hwnd, DwmwaUseImmersiveDarkMode, ref useDark, sizeof(int)) != 0)
                _ = DwmSetWindowAttribute(hwnd, DwmwaUseImmersiveDarkModeLegacy, ref useDark, sizeof(int));

            int round = DwmwcpRound;
            _ = DwmSetWindowAttribute(hwnd, DwmwaWindowCornerPreference, ref round, sizeof(int));
        }
        catch { }
    }

    private static readonly ConditionalWeakTable<Form, object> TitleBarHookedForms = new();
    private static readonly ConditionalWeakTable<Control, StrongBox<bool>> AppliedExplorerDarkTheme = new();

    internal static void SuspendLayoutRecursive(Control root)
    {
        root.SuspendLayout();
        if (!root.HasChildren)
            return;
        foreach (Control c in root.Controls)
        {
            if (!c.IsDisposed && !c.Disposing && c.HasChildren)
                SuspendLayoutRecursive(c);
        }
    }

    internal static void ResumeLayoutRecursive(Control root, bool performLayout)
    {
        if (root.HasChildren)
        {
            foreach (Control c in root.Controls)
            {
                if (!c.IsDisposed && !c.Disposing && c.HasChildren)
                    ResumeLayoutRecursive(c, false);
            }
        }
        root.ResumeLayout(performLayout);
    }

    internal static void Apply(Form form)
    {
        if (form is null || form.IsDisposed || form.Disposing)
            return;
        var palette = Current;
        if (form.AutoScaleMode != AutoScaleMode.Dpi)
            form.AutoScaleMode = AutoScaleMode.Dpi;
        if (form.Font.Name != "Segoe UI")
            form.Font = BaseFont;

        bool freezeRedraw = form.IsHandleCreated && form.Visible && form.HasChildren;
        if (freezeRedraw)
            _ = SendMessage(form.Handle, WmSetRedraw, IntPtr.Zero, IntPtr.Zero);

        SuspendLayoutRecursive(form);
        bool layoutAffected = false;
        try
        {
            if (form.BackColor != palette.Background)
                form.BackColor = palette.Background;
            if (form.ForeColor != palette.Foreground)
                form.ForeColor = palette.Foreground;

            if (form.IsHandleCreated)
                ApplyTitleBar(form.Handle, palette.IsDark);
            else if (!TitleBarHookedForms.TryGetValue(form, out _))
            {
                TitleBarHookedForms.Add(form, new object());
                form.HandleCreated += static (sender, _) =>
                {
                    if (sender is Form f && !f.IsDisposed)
                        ApplyTitleBar(f.Handle, Current.IsDark);
                };
            }
            TrySetExplorerTheme(form, palette.IsDark);

            ApplyRecursive(form, palette, ref layoutAffected);
        }
        finally
        {
            ResumeLayoutRecursive(form, performLayout: layoutAffected && form.IsHandleCreated);
            if (freezeRedraw && !form.IsDisposed && form.IsHandleCreated)
                _ = SendMessage(form.Handle, WmSetRedraw, new IntPtr(1), IntPtr.Zero);
        }

        if (form.IsHandleCreated && !form.IsDisposed)
            form.Invalidate(true);
    }

    internal static void Apply(Control control)
    {
        if (control is null || control.IsDisposed || control.Disposing)
            return;
        var palette = Current;
        if (!control.HasChildren)
        {
            bool singleLayout = false;
            ApplySingle(control, palette, ref singleLayout);
            if (control.IsHandleCreated && !control.IsDisposed)
                control.Invalidate(false);
            return;
        }

        bool freezeRedraw = control.IsHandleCreated && control.Visible;
        if (freezeRedraw)
            _ = SendMessage(control.Handle, WmSetRedraw, IntPtr.Zero, IntPtr.Zero);

        SuspendLayoutRecursive(control);
        bool layoutAffected = false;
        try
        {
            ApplySingle(control, palette, ref layoutAffected);
            ApplyRecursive(control, palette, ref layoutAffected);
        }
        finally
        {
            ResumeLayoutRecursive(control, performLayout: layoutAffected && control.IsHandleCreated);
            if (freezeRedraw && !control.IsDisposed && control.IsHandleCreated)
                _ = SendMessage(control.Handle, WmSetRedraw, new IntPtr(1), IntPtr.Zero);
        }

        if (control.IsHandleCreated && !control.IsDisposed)
            control.Invalidate(true);
    }

    private static void ApplyRecursive(Control parent, ThemeColors palette, ref bool layoutAffected)
    {
        foreach (Control c in parent.Controls)
        {
            if (c.IsDisposed || c.Disposing)
                continue;
            ApplySingle(c, palette, ref layoutAffected);
            if (c.HasChildren)
                ApplyRecursive(c, palette, ref layoutAffected);
        }
    }

    private static bool IsInsideCard(Control control)
    {
        for (var cur = control.Parent; cur is not null; cur = cur.Parent)
        {
            if (cur is GroupBox || string.Equals(cur.Tag as string, "card", StringComparison.Ordinal))
                return true;
        }
        return false;
    }

    private static void ApplySingle(Control c, ThemeColors palette, ref bool layoutAffected)
    {
        bool keepColor = string.Equals(c.Tag as string, "keep-color", StringComparison.Ordinal);

        switch (c)
            {
                case GroupBox gb:
                    if (gb.BackColor != palette.Surface) gb.BackColor = palette.Surface;
                    if (gb.ForeColor != palette.Foreground) gb.ForeColor = palette.Foreground;
                    break;
                case LinkLabel ll:
                    if (ll.BackColor != Color.Transparent) ll.BackColor = Color.Transparent;
                    if (!keepColor)
                    {
                        if (ll.LinkColor != palette.Link) ll.LinkColor = palette.Link;
                        if (ll.ActiveLinkColor != palette.ActiveLink) ll.ActiveLinkColor = palette.ActiveLink;
                        if (ll.VisitedLinkColor != palette.Link) ll.VisitedLinkColor = palette.Link;
                    }
                    if (ll.ForeColor != palette.Foreground) ll.ForeColor = palette.Foreground;
                    break;
                case Button btn:
                    if (btn.FlatStyle != FlatStyle.Flat)
                    {
                        btn.FlatStyle = FlatStyle.Flat;
                        layoutAffected = true;
                    }
                    if (btn.Cursor != Cursors.Hand)
                        btn.Cursor = Cursors.Hand;
                    if (string.Equals(btn.Tag as string, "primary", StringComparison.Ordinal))
                    {
                        if (btn.FlatAppearance.BorderSize != 0)
                        {
                            btn.FlatAppearance.BorderSize = 0;
                            layoutAffected = true;
                        }
                        if (btn.BackColor != palette.Accent) btn.BackColor = palette.Accent;
                        if (btn.ForeColor != Color.White) btn.ForeColor = Color.White;
                        var hover = ControlPaint.Light(palette.Accent, 0.10f);
                        if (btn.FlatAppearance.MouseOverBackColor != hover) btn.FlatAppearance.MouseOverBackColor = hover;
                    }
                    else if (string.Equals(btn.Tag as string, "update", StringComparison.Ordinal))
                    {
                        if (btn.FlatAppearance.BorderSize != 0)
                        {
                            btn.FlatAppearance.BorderSize = 0;
                            layoutAffected = true;
                        }
                        var updBack = Color.FromArgb(234, 88, 12);
                        var updHover = Color.FromArgb(249, 115, 22);
                        if (btn.BackColor != updBack) btn.BackColor = updBack;
                        if (btn.ForeColor != Color.White) btn.ForeColor = Color.White;
                        if (btn.FlatAppearance.MouseOverBackColor != updHover) btn.FlatAppearance.MouseOverBackColor = updHover;
                    }
                    else if (string.Equals(btn.Tag as string, "danger", StringComparison.Ordinal))
                    {
                        if (palette.IsDark)
                        {
                            if (btn.FlatAppearance.BorderSize != 0) { btn.FlatAppearance.BorderSize = 0; layoutAffected = true; }
                            var bk = Color.FromArgb(68, 44, 48);
                            var hv = Color.FromArgb(84, 52, 57);
                            if (btn.BackColor != bk) btn.BackColor = bk;
                            if (btn.ForeColor != DangerDark) btn.ForeColor = DangerDark;
                            if (btn.FlatAppearance.MouseOverBackColor != hv) btn.FlatAppearance.MouseOverBackColor = hv;
                        }
                        else
                        {
                            if (btn.FlatAppearance.BorderSize != 1) { btn.FlatAppearance.BorderSize = 1; layoutAffected = true; }
                            var bk = Color.FromArgb(248, 236, 236);
                            var brd = Color.FromArgb(228, 180, 180);
                            var hv = Color.FromArgb(242, 222, 222);
                            if (btn.BackColor != bk) btn.BackColor = bk;
                            if (btn.ForeColor != DangerLight) btn.ForeColor = DangerLight;
                            if (btn.FlatAppearance.BorderColor != brd) btn.FlatAppearance.BorderColor = brd;
                            if (btn.FlatAppearance.MouseOverBackColor != hv) btn.FlatAppearance.MouseOverBackColor = hv;
                        }
                    }
                    else if (string.Equals(btn.Tag as string, "warning", StringComparison.Ordinal))
                    {
                        if (palette.IsDark)
                        {
                            if (btn.FlatAppearance.BorderSize != 0) { btn.FlatAppearance.BorderSize = 0; layoutAffected = true; }
                            var bk = Color.FromArgb(68, 58, 40);
                            var hv = Color.FromArgb(82, 70, 48);
                            if (btn.BackColor != bk) btn.BackColor = bk;
                            if (btn.ForeColor != WarningDark) btn.ForeColor = WarningDark;
                            if (btn.FlatAppearance.MouseOverBackColor != hv) btn.FlatAppearance.MouseOverBackColor = hv;
                        }
                        else
                        {
                            if (btn.FlatAppearance.BorderSize != 1) { btn.FlatAppearance.BorderSize = 1; layoutAffected = true; }
                            var bk = Color.FromArgb(254, 246, 230);
                            var brd = Color.FromArgb(232, 196, 130);
                            var hv = Color.FromArgb(249, 236, 210);
                            if (btn.BackColor != bk) btn.BackColor = bk;
                            if (btn.ForeColor != WarningLight) btn.ForeColor = WarningLight;
                            if (btn.FlatAppearance.BorderColor != brd) btn.FlatAppearance.BorderColor = brd;
                            if (btn.FlatAppearance.MouseOverBackColor != hv) btn.FlatAppearance.MouseOverBackColor = hv;
                        }
                    }
                    else if (string.Equals(btn.Tag as string, "info", StringComparison.Ordinal))
                    {
                        if (btn.FlatAppearance.BorderSize != 1) { btn.FlatAppearance.BorderSize = 1; layoutAffected = true; }
                        if (palette.IsDark)
                        {
                            var bk = Color.FromArgb(40, 56, 78);
                            var fg = Color.FromArgb(148, 198, 250);
                            var brd = Color.FromArgb(64, 96, 142);
                            var hv = Color.FromArgb(50, 70, 98);
                            if (btn.BackColor != bk) btn.BackColor = bk;
                            if (btn.ForeColor != fg) btn.ForeColor = fg;
                            if (btn.FlatAppearance.BorderColor != brd) btn.FlatAppearance.BorderColor = brd;
                            if (btn.FlatAppearance.MouseOverBackColor != hv) btn.FlatAppearance.MouseOverBackColor = hv;
                        }
                        else
                        {
                            var bk = Color.FromArgb(234, 243, 254);
                            var fg = Color.FromArgb(14, 94, 178);
                            var brd = Color.FromArgb(178, 208, 242);
                            var hv = Color.FromArgb(220, 235, 252);
                            if (btn.BackColor != bk) btn.BackColor = bk;
                            if (btn.ForeColor != fg) btn.ForeColor = fg;
                            if (btn.FlatAppearance.BorderColor != brd) btn.FlatAppearance.BorderColor = brd;
                            if (btn.FlatAppearance.MouseOverBackColor != hv) btn.FlatAppearance.MouseOverBackColor = hv;
                        }
                    }
                    else
                    {
                        int wantBorder = palette.IsDark ? 0 : 1;
                        if (btn.FlatAppearance.BorderSize != wantBorder) { btn.FlatAppearance.BorderSize = wantBorder; layoutAffected = true; }
                        if (btn.BackColor != palette.ButtonBack) btn.BackColor = palette.ButtonBack;
                        if (btn.ForeColor != palette.Foreground) btn.ForeColor = palette.Foreground;
                        if (!palette.IsDark && btn.FlatAppearance.BorderColor != palette.Border)
                            btn.FlatAppearance.BorderColor = palette.Border;
                        if (btn.FlatAppearance.MouseOverBackColor != palette.ButtonHover) btn.FlatAppearance.MouseOverBackColor = palette.ButtonHover;
                    }
                    AttachDarkDisabledButtonPainter(btn);
                    break;
                case NumericUpDown nud:
                    if (nud.BackColor != palette.InputBackground) nud.BackColor = palette.InputBackground;
                    if (nud.ForeColor != palette.Foreground) nud.ForeColor = palette.Foreground;
                    if (nud.BorderStyle != BorderStyle.FixedSingle) { nud.BorderStyle = BorderStyle.FixedSingle; layoutAffected = true; }
                    break;
                case TextBox tb:
                    if (tb.BackColor != palette.InputBackground) tb.BackColor = palette.InputBackground;
                    if (tb.ForeColor != palette.Foreground) tb.ForeColor = palette.Foreground;
                    if (tb.BorderStyle != BorderStyle.FixedSingle) { tb.BorderStyle = BorderStyle.FixedSingle; layoutAffected = true; }
                    TrySetExplorerTheme(tb, palette.IsDark);
                    break;
                case RichTextBox rtb:
                    if (rtb.BackColor != palette.InputBackground) rtb.BackColor = palette.InputBackground;
                    if (!keepColor && rtb.ForeColor != palette.Foreground)
                        rtb.ForeColor = palette.Foreground;
                    if (rtb.BorderStyle != BorderStyle.FixedSingle) { rtb.BorderStyle = BorderStyle.FixedSingle; layoutAffected = true; }
                    TrySetExplorerTheme(rtb, palette.IsDark);
                    break;
                case ComboBox cb:
                    if (cb.BackColor != palette.InputBackground) cb.BackColor = palette.InputBackground;
                    if (cb.ForeColor != palette.Foreground) cb.ForeColor = palette.Foreground;
                    var wantComboFlat = palette.IsDark ? FlatStyle.Flat : FlatStyle.Standard;
                    if (cb.FlatStyle != wantComboFlat) { cb.FlatStyle = wantComboFlat; layoutAffected = true; }
                    break;
                case ListBox lb:
                    if (lb.BackColor != palette.InputBackground) lb.BackColor = palette.InputBackground;
                    if (lb.ForeColor != palette.Foreground) lb.ForeColor = palette.Foreground;
                    if (lb.BorderStyle != BorderStyle.FixedSingle) { lb.BorderStyle = BorderStyle.FixedSingle; layoutAffected = true; }
                    TrySetExplorerTheme(lb, palette.IsDark);
                    break;
                case ListView lv:
                    if (lv.BackColor != palette.InputBackground) lv.BackColor = palette.InputBackground;
                    if (lv.ForeColor != palette.Foreground) lv.ForeColor = palette.Foreground;
                    TrySetExplorerTheme(lv, palette.IsDark);
                    break;
                case DataGridView dgv:
                    if (dgv.EnableHeadersVisualStyles) dgv.EnableHeadersVisualStyles = false;
                    if (dgv.BackgroundColor != palette.Surface) dgv.BackgroundColor = palette.Surface;
                    if (dgv.GridColor != palette.Border) dgv.GridColor = palette.Border;
                    if (dgv.BorderStyle != BorderStyle.FixedSingle) { dgv.BorderStyle = BorderStyle.FixedSingle; layoutAffected = true; }
                    dgv.DefaultCellStyle.BackColor = palette.Surface;
                    dgv.DefaultCellStyle.ForeColor = palette.Foreground;
                    dgv.DefaultCellStyle.SelectionBackColor = palette.Accent;
                    dgv.DefaultCellStyle.SelectionForeColor = Color.White;
                    dgv.AlternatingRowsDefaultCellStyle.BackColor = palette.IsDark
                        ? Color.FromArgb(30, 35, 44)
                        : Color.FromArgb(244, 247, 251);
                    dgv.AlternatingRowsDefaultCellStyle.ForeColor = palette.Foreground;
                    dgv.AlternatingRowsDefaultCellStyle.SelectionBackColor = palette.Accent;
                    dgv.AlternatingRowsDefaultCellStyle.SelectionForeColor = Color.White;
                    dgv.ColumnHeadersDefaultCellStyle.BackColor = palette.IsDark
                        ? Color.FromArgb(36, 42, 54)
                        : Color.FromArgb(234, 239, 246);
                    dgv.ColumnHeadersDefaultCellStyle.ForeColor = palette.Foreground;
                    dgv.ColumnHeadersDefaultCellStyle.SelectionBackColor = palette.IsDark
                        ? Color.FromArgb(44, 51, 65)
                        : Color.FromArgb(224, 232, 242);
                    dgv.ColumnHeadersDefaultCellStyle.SelectionForeColor = palette.Foreground;
                    TrySetExplorerTheme(dgv, palette.IsDark);
                    break;
                case CheckBox ch:
                    if (ch.BackColor != Color.Transparent) ch.BackColor = Color.Transparent;
                    if (!keepColor && ch.ForeColor != palette.Foreground)
                        ch.ForeColor = palette.Foreground;
                    break;
                case TrackBar tr:
                    var wantTrBack = IsInsideCard(tr) ? palette.Surface : palette.Background;
                    if (tr.BackColor != wantTrBack) tr.BackColor = wantTrBack;
                    break;
                case Label lbl:
                    if (lbl.BackColor != Color.Transparent) lbl.BackColor = Color.Transparent;
                    if (!keepColor)
                    {
                        var wantFg = (lbl.Tag as string) switch
                        {
                            "muted" => palette.MutedForeground,
                            "accent" => palette.Accent,
                            "success" => palette.IsDark ? SuccessDark : SuccessLight,
                            "warning" => palette.IsDark ? WarningDark : WarningLight,
                            "danger" => palette.IsDark ? DangerDark : DangerLight,
                            _ => palette.Foreground
                        };
                        if (lbl.ForeColor != wantFg) lbl.ForeColor = wantFg;
                    }
                    break;
            case Panel or FlowLayoutPanel or TableLayoutPanel:
                if (c is ScrollableControl autoScroller && autoScroller.AutoScroll)
                    TrySetExplorerTheme(autoScroller, palette.IsDark);
                if (string.Equals(c.Tag as string, "deck-card", StringComparison.Ordinal))
                {
                    if (c.BackColor != palette.Background) c.BackColor = palette.Background;
                    if (c.ForeColor != palette.Foreground) c.ForeColor = palette.Foreground;
                    c.Invalidate();
                    break;
                }
                var wantPanelBack = (string.Equals(c.Tag as string, "card", StringComparison.Ordinal) || IsInsideCard(c))
                    ? palette.Surface
                    : palette.Background;
                if (c.BackColor != wantPanelBack) c.BackColor = wantPanelBack;
                if (c.ForeColor != palette.Foreground) c.ForeColor = palette.Foreground;
                break;
        }
    }

    private static readonly ConditionalWeakTable<Control, object> ScrollbarHookedControls = new();

    internal static void TrySetExplorerTheme(Control control, bool dark)
    {
        static void ApplyHandle(Control ctrl, bool isDark)
        {
            if (!ctrl.IsHandleCreated || ctrl.IsDisposed)
                return;
            if (AppliedExplorerDarkTheme.TryGetValue(ctrl, out var box) && box.Value == isDark)
                return;
            try
            {
                _ = SetWindowTheme(ctrl.Handle, isDark ? "DarkMode_Explorer" : "Explorer", null);
                if (box is not null)
                    box.Value = isDark;
                else
                    AppliedExplorerDarkTheme.Add(ctrl, new StrongBox<bool>(isDark));
            }
            catch
            {
                // Non-themed environments and headless test hosts can ignore uxtheme failures.
            }
        }

        if (control.IsHandleCreated)
        {
            ApplyHandle(control, dark);
            return;
        }

        if (ScrollbarHookedControls.TryGetValue(control, out _))
            return;

        ScrollbarHookedControls.Add(control, new object());
        control.HandleCreated += static (sender, _) =>
        {
            if (sender is Control ctrl)
                ApplyHandle(ctrl, Current.IsDark);
        };
    }

    private static readonly ConditionalWeakTable<Button, object> DarkDisabledPaintAttached = new();
    private static readonly SolidBrush DarkDisabledBtnBackBrush = new(Color.FromArgb(44, 48, 56));
    private static readonly Pen DarkDisabledBtnBorderPen = new(Color.FromArgb(62, 68, 80), 1f);
    private static readonly Color DarkDisabledBtnTextColor = Color.FromArgb(148, 158, 174);

    private static void AttachDarkDisabledButtonPainter(Button btn)
    {
        if (DarkDisabledPaintAttached.TryGetValue(btn, out _))
            return;
        DarkDisabledPaintAttached.Add(btn, new object());
        btn.Paint += static (sender, e) =>
        {
            if (sender is not Button b || b.Enabled || !Current.IsDark)
                return;
            var rect = new Rectangle(0, 0, b.Width, b.Height);
            e.Graphics.FillRectangle(DarkDisabledBtnBackBrush, rect);
            e.Graphics.DrawRectangle(DarkDisabledBtnBorderPen, 0, 0, Math.Max(0, b.Width - 1), Math.Max(0, b.Height - 1));
            var textRect = Rectangle.Inflate(rect, -Math.Max(2, b.Padding.Left / 2), -1);
            TextFormatFlags flags = TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix;
            flags |= b.TextAlign switch
            {
                ContentAlignment.TopLeft or ContentAlignment.MiddleLeft or ContentAlignment.BottomLeft => TextFormatFlags.Left,
                ContentAlignment.TopRight or ContentAlignment.MiddleRight or ContentAlignment.BottomRight => TextFormatFlags.Right,
                _ => TextFormatFlags.HorizontalCenter
            };
            TextRenderer.DrawText(e.Graphics, b.Text, b.Font, textRect, DarkDisabledBtnTextColor, flags);
        };
    }

    private static readonly ConditionalWeakTable<ListView, object> DarkHeaderListViews = new();

    /// <summary>
    /// Paints themed column headers for Details-mode WinForms ListView so dark mode never shows
    /// a bright white native header strip while preserving standard item/subitem rendering.
    /// </summary>
    internal static void ApplyDarkListViewHeader(ListView lv)
    {
        if (DarkHeaderListViews.TryGetValue(lv, out _))
            return;
        DarkHeaderListViews.Add(lv, new object());
        lv.OwnerDraw = true;
        lv.DrawColumnHeader += static (sender, e) =>
        {
            var pal = Current;
            using var bg = new SolidBrush(pal.Surface);
            using var border = new Pen(pal.Border, 1f);
            e.Graphics.FillRectangle(bg, e.Bounds);
            e.Graphics.DrawLine(border, e.Bounds.Left, e.Bounds.Bottom - 1, e.Bounds.Right, e.Bounds.Bottom - 1);
            e.Graphics.DrawLine(border, e.Bounds.Right - 1, e.Bounds.Top + 3, e.Bounds.Right - 1, e.Bounds.Bottom - 4);
            var textRect = new Rectangle(e.Bounds.Left + 8, e.Bounds.Top, Math.Max(0, e.Bounds.Width - 12), e.Bounds.Height);
            TextRenderer.DrawText(
                e.Graphics,
                e.Header?.Text ?? "",
                SmallBoldFont,
                textRect,
                pal.Foreground,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        };
        lv.DrawItem += static (_, e) => e.DrawDefault = true;
        lv.DrawSubItem += static (_, e) => e.DrawDefault = true;
    }
}
