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

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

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

    internal static Color SuccessColor => IsDarkActive ? SuccessDark : SuccessLight;
    internal static Color WarningColor => IsDarkActive ? WarningDark : WarningLight;
    internal static Color DangerColor => IsDarkActive ? DangerDark : DangerLight;

    internal static Font BaseFont { get; } = new("Segoe UI", 9f, FontStyle.Regular);
    internal static Font TitleFont { get; } = new("Segoe UI", 10.5f, FontStyle.Bold);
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

    private static bool IsSelfVisible(Control c)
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
        if (form.IsDisposed || form.WindowState == FormWindowState.Minimized)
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
                using var key = Registry.CurrentUser.OpenSubKey(SettingsPath);
                if (key?.GetValue(ThemeValueName) is { } raw)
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
            try
            {
                using var key = Registry.CurrentUser.CreateSubKey(SettingsPath);
                key?.SetValue(ThemeValueName, (int)value, RegistryValueKind.DWord);
            }
            catch { }
            ApplyProcessMenuTheme();
        }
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

    internal static void Apply(Form form)
    {
        var palette = Current;
        form.AutoScaleMode = AutoScaleMode.Dpi;
        if (form.Font.Name != "Segoe UI")
            form.Font = BaseFont;

        form.BackColor = palette.Background;
        form.ForeColor = palette.Foreground;

        if (form.IsHandleCreated)
            ApplyTitleBar(form.Handle, palette.IsDark);
        else
            form.HandleCreated += (_, _) => ApplyTitleBar(form.Handle, Current.IsDark);

        ApplyRecursive(form, palette);
        if (form.IsHandleCreated)
            form.Invalidate(true);
    }

    internal static void Apply(Control control)
    {
        if (control is null || control.IsDisposed || control.Disposing)
            return;
        var palette = Current;
        ApplySingle(control, palette);
        if (control.HasChildren)
            ApplyRecursive(control, palette);
        if (control.IsHandleCreated && !control.IsDisposed)
            control.Invalidate(true);
    }

    private static void ApplyRecursive(Control parent, ThemeColors palette)
    {
        foreach (Control c in parent.Controls)
        {
            if (c.IsDisposed || c.Disposing)
                continue;
            ApplySingle(c, palette);
            if (c.HasChildren)
                ApplyRecursive(c, palette);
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

    private static void ApplySingle(Control c, ThemeColors palette)
    {
        bool keepColor = string.Equals(c.Tag as string, "keep-color", StringComparison.Ordinal);

        switch (c)
            {
                case GroupBox gb:
                    gb.BackColor = palette.Surface;
                    gb.ForeColor = palette.Foreground;
                    break;
                case LinkLabel ll:
                    ll.BackColor = Color.Transparent;
                    if (!keepColor)
                    {
                        ll.LinkColor = palette.Link;
                        ll.ActiveLinkColor = palette.ActiveLink;
                        ll.VisitedLinkColor = palette.Link;
                    }
                    ll.ForeColor = palette.Foreground;
                    break;
                case Button btn:
                    btn.FlatStyle = FlatStyle.Flat;
                    btn.Cursor = Cursors.Hand;
                    if (string.Equals(btn.Tag as string, "primary", StringComparison.Ordinal))
                    {
                        btn.FlatAppearance.BorderSize = 0;
                        btn.BackColor = palette.Accent;
                        btn.ForeColor = Color.White;
                        btn.FlatAppearance.MouseOverBackColor = ControlPaint.Light(palette.Accent, 0.10f);
                    }
                    else if (string.Equals(btn.Tag as string, "update", StringComparison.Ordinal))
                    {
                        btn.FlatAppearance.BorderSize = 0;
                        btn.BackColor = Color.FromArgb(234, 88, 12);
                        btn.ForeColor = Color.White;
                        btn.FlatAppearance.MouseOverBackColor = Color.FromArgb(249, 115, 22);
                    }
                    else if (string.Equals(btn.Tag as string, "danger", StringComparison.Ordinal))
                    {
                        if (palette.IsDark)
                        {
                            btn.FlatAppearance.BorderSize = 0;
                            btn.BackColor = Color.FromArgb(68, 44, 48);
                            btn.ForeColor = DangerDark;
                            btn.FlatAppearance.MouseOverBackColor = Color.FromArgb(84, 52, 57);
                        }
                        else
                        {
                            btn.FlatAppearance.BorderSize = 1;
                            btn.BackColor = Color.FromArgb(248, 236, 236);
                            btn.ForeColor = DangerLight;
                            btn.FlatAppearance.BorderColor = Color.FromArgb(228, 180, 180);
                            btn.FlatAppearance.MouseOverBackColor = Color.FromArgb(242, 222, 222);
                        }
                    }
                    else if (string.Equals(btn.Tag as string, "warning", StringComparison.Ordinal))
                    {
                        if (palette.IsDark)
                        {
                            btn.FlatAppearance.BorderSize = 0;
                            btn.BackColor = Color.FromArgb(68, 58, 40);
                            btn.ForeColor = WarningDark;
                            btn.FlatAppearance.MouseOverBackColor = Color.FromArgb(82, 70, 48);
                        }
                        else
                        {
                            btn.FlatAppearance.BorderSize = 1;
                            btn.BackColor = Color.FromArgb(254, 246, 230);
                            btn.ForeColor = WarningLight;
                            btn.FlatAppearance.BorderColor = Color.FromArgb(232, 196, 130);
                            btn.FlatAppearance.MouseOverBackColor = Color.FromArgb(249, 236, 210);
                        }
                    }
                    else if (string.Equals(btn.Tag as string, "info", StringComparison.Ordinal))
                    {
                        btn.FlatAppearance.BorderSize = 1;
                        if (palette.IsDark)
                        {
                            btn.BackColor = Color.FromArgb(40, 56, 78);
                            btn.ForeColor = Color.FromArgb(148, 198, 250);
                            btn.FlatAppearance.BorderColor = Color.FromArgb(64, 96, 142);
                            btn.FlatAppearance.MouseOverBackColor = Color.FromArgb(50, 70, 98);
                        }
                        else
                        {
                            btn.BackColor = Color.FromArgb(234, 243, 254);
                            btn.ForeColor = Color.FromArgb(14, 94, 178);
                            btn.FlatAppearance.BorderColor = Color.FromArgb(178, 208, 242);
                            btn.FlatAppearance.MouseOverBackColor = Color.FromArgb(220, 235, 252);
                        }
                    }
                    else
                    {
                        btn.FlatAppearance.BorderSize = palette.IsDark ? 0 : 1;
                        btn.BackColor = palette.ButtonBack;
                        btn.ForeColor = palette.Foreground;
                        if (!palette.IsDark)
                            btn.FlatAppearance.BorderColor = palette.Border;
                        btn.FlatAppearance.MouseOverBackColor = palette.ButtonHover;
                    }
                    break;
                case NumericUpDown nud:
                    nud.BackColor = palette.InputBackground;
                    nud.ForeColor = palette.Foreground;
                    nud.BorderStyle = BorderStyle.FixedSingle;
                    break;
                case TextBox tb:
                    tb.BackColor = palette.InputBackground;
                    tb.ForeColor = palette.Foreground;
                    tb.BorderStyle = BorderStyle.FixedSingle;
                    break;
                case ComboBox cb:
                    cb.BackColor = palette.InputBackground;
                    cb.ForeColor = palette.Foreground;
                    cb.FlatStyle = palette.IsDark ? FlatStyle.Flat : FlatStyle.Standard;
                    break;
                case ListBox lb:
                    lb.BackColor = palette.InputBackground;
                    lb.ForeColor = palette.Foreground;
                    lb.BorderStyle = BorderStyle.FixedSingle;
                    TrySetExplorerTheme(lb, palette.IsDark);
                    break;
                case ListView lv:
                    lv.BackColor = palette.InputBackground;
                    lv.ForeColor = palette.Foreground;
                    TrySetExplorerTheme(lv, palette.IsDark);
                    break;
                case CheckBox ch:
                    ch.BackColor = Color.Transparent;
                    ch.ForeColor = palette.Foreground;
                    break;
                case TrackBar tr:
                    tr.BackColor = IsInsideCard(tr) ? palette.Surface : palette.Background;
                    break;
                case Label lbl:
                    lbl.BackColor = Color.Transparent;
                    if (!keepColor)
                    {
                        lbl.ForeColor = (lbl.Tag as string) switch
                        {
                            "muted" => palette.MutedForeground,
                            "accent" => palette.Accent,
                            "success" => palette.IsDark ? SuccessDark : SuccessLight,
                            "warning" => palette.IsDark ? WarningDark : WarningLight,
                            "danger" => palette.IsDark ? DangerDark : DangerLight,
                            _ => palette.Foreground
                        };
                    }
                    break;
            case Panel or FlowLayoutPanel or TableLayoutPanel:
                if (c is ScrollableControl autoScroller && autoScroller.AutoScroll)
                    TrySetExplorerTheme(autoScroller, palette.IsDark);
                if (string.Equals(c.Tag as string, "deck-card", StringComparison.Ordinal))
                {
                    c.BackColor = palette.Background;
                    c.ForeColor = palette.Foreground;
                    c.Invalidate();
                    break;
                }
                if (string.Equals(c.Tag as string, "card", StringComparison.Ordinal) || IsInsideCard(c))
                    c.BackColor = palette.Surface;
                else
                    c.BackColor = palette.Background;
                c.ForeColor = palette.Foreground;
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
            try
            {
                _ = SetWindowTheme(ctrl.Handle, isDark ? "DarkMode_Explorer" : "Explorer", null);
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
}
