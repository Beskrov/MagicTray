using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.Win32;

namespace MagicTray;

/// <summary>
/// Инструмент «Обведи и найди» (Circle to Search для ПК):
/// - запускается по хоткею (по умолчанию Ctrl + Alt + S), из Пульта или трея;
/// - ноль фоновой нагрузки и ноль скрытых сетевых отправок (полная приватность);
/// - обведение лассо (или прямоугольник с Shift) + мгновенный локальный Windows OCR (RU/EN);
/// - копирование текста/картинки, поиск и перевод в браузере/поиске пользователя по умолчанию.
/// </summary>
internal sealed class CircleToSearchService : IDisposable
{
    private const int CircleHotkeyId = 0x509A;
    private const uint ModAlt = 0x0001;
    private const uint ModControl = 0x0002;
    private const uint ModShift = 0x0004;
    private const uint ModNoRepeat = 0x4000;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromPoint(Point pt, uint dwFlags);

    [DllImport("shcore.dll")]
    private static extern int GetDpiForMonitor(IntPtr hmonitor, int dpiType, out uint dpiX, out uint dpiY);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHGetKnownFolderPath(ref Guid rfid, uint dwFlags, IntPtr hToken, out IntPtr ppszPath);

    private static readonly Guid FolderIdScreenshots = new("B7BEDE81-DF94-4682-A7D8-57A52620B86F");
    private const uint MonitorDefaultToNearest = 2;
    private const int MdtEffectiveDpi = 0;
    private const uint SwpNoZOrder = 0x0004;
    private const uint SwpNoActivate = 0x0010;
    private const int WmDpiChanged = 0x02E0;

    internal static uint GetMonitorEffectiveDpi(Point screenPoint)
    {
        try
        {
            IntPtr mon = MonitorFromPoint(screenPoint, MonitorDefaultToNearest);
            if (mon != IntPtr.Zero && GetDpiForMonitor(mon, MdtEffectiveDpi, out uint dpiX, out _) == 0 && dpiX >= 96 && dpiX <= 480)
                return dpiX;
        }
        catch { }
        return 96u;
    }

    internal static float ComputeMonitorScaleFactor(uint dpi)
        => Math.Clamp(dpi / 96f, 1.0f, 3.0f);

    internal static Rectangle MapClientRectToBitmapRect(Rectangle clientRect, Size clientSize, Size bitmapSize)
    {
        if (clientRect.Width <= 0 || clientRect.Height <= 0
            || clientSize.Width <= 0 || clientSize.Height <= 0
            || bitmapSize.Width <= 0 || bitmapSize.Height <= 0)
        {
            return Rectangle.Empty;
        }

        int left, top, right, bottom;
        if (clientSize == bitmapSize)
        {
            left = clientRect.Left;
            top = clientRect.Top;
            right = clientRect.Right;
            bottom = clientRect.Bottom;
        }
        else
        {
            double sx = (double)bitmapSize.Width / clientSize.Width;
            double sy = (double)bitmapSize.Height / clientSize.Height;
            left = (int)Math.Floor(clientRect.Left * sx);
            top = (int)Math.Floor(clientRect.Top * sy);
            right = (int)Math.Ceiling(clientRect.Right * sx);
            bottom = (int)Math.Ceiling(clientRect.Bottom * sy);
        }

        left = Math.Clamp(left, 0, bitmapSize.Width - 1);
        top = Math.Clamp(top, 0, bitmapSize.Height - 1);
        right = Math.Clamp(right, left + 1, bitmapSize.Width);
        bottom = Math.Clamp(bottom, top + 1, bitmapSize.Height);
        int w = right - left;
        int h = bottom - top;
        return w > 0 && h > 0 ? new Rectangle(left, top, w, h) : Rectangle.Empty;
    }

    internal static string GetCopyImageButtonText(bool alsoSave) => alsoSave
        ? L.T("🖼 Копировать и сохранить", "🖼 Copy & Save", "🖼 复制并保存")
        : L.T("🖼 Копировать фото", "🖼 Copy image", "🖼 复制图片");

    internal static void SyncSaveButtonState(Button btnCopyImage, Button btnSave, bool alsoSave)
    {
        btnCopyImage.Text = GetCopyImageButtonText(alsoSave);
        btnSave.Visible = !alsoSave;
    }

    internal enum SelectionMenuItemKind
    {
        Separator = 0,
        CopySelectedText = 1,
        SelectAllText = 2,
        CopyAllText = 3,
        CopyImage = 4,
        CopyAndSaveImage = 5,
        SavePng = 6
    }

    internal static List<SelectionMenuItemKind> BuildSelectionContextMenuSpec(
        bool hasSelectedText,
        bool hasRecognizedText,
        bool alsoSaveOnCopy)
    {
        var items = new List<SelectionMenuItemKind>(2);
        if (hasSelectedText)
        {
            items.Add(SelectionMenuItemKind.CopySelectedText);
            items.Add(SelectionMenuItemKind.SelectAllText);
        }
        else if (hasRecognizedText)
        {
            items.Add(SelectionMenuItemKind.CopyAllText);
            items.Add(SelectionMenuItemKind.SelectAllText);
        }
        else
        {
            items.Add(alsoSaveOnCopy ? SelectionMenuItemKind.CopyAndSaveImage : SelectionMenuItemKind.CopyImage);
            if (!alsoSaveOnCopy)
                items.Add(SelectionMenuItemKind.SavePng);
        }
        return items;
    }

    private sealed class ThemedMenuColorTable : ProfessionalColorTable
    {
        public override Color ToolStripDropDownBackground => ThemePalette.Current.Surface;
        public override Color ImageMarginGradientBegin => ThemePalette.Current.Surface;
        public override Color ImageMarginGradientMiddle => ThemePalette.Current.Surface;
        public override Color ImageMarginGradientEnd => ThemePalette.Current.Surface;
        public override Color MenuBorder => ThemePalette.Current.Border;
        public override Color MenuItemBorder => ThemePalette.Current.Accent;
        public override Color MenuItemSelected => ThemePalette.Current.ButtonHover;
        public override Color MenuItemSelectedGradientBegin => ThemePalette.Current.ButtonHover;
        public override Color MenuItemSelectedGradientEnd => ThemePalette.Current.ButtonHover;
        public override Color SeparatorDark => ThemePalette.Current.Border;
        public override Color SeparatorLight => ThemePalette.Current.Border;
    }

    internal static bool ShouldStayInSelectionOnMouseDown(
        bool actionBarVisible,
        bool hasTranslatedOverlay,
        Rectangle selectionRect,
        Point clickPoint) =>
        actionBarVisible
        && !hasTranslatedOverlay
        && selectionRect.Width >= 12
        && selectionRect.Height >= 12
        && selectionRect.Contains(clickPoint);

    internal static Form CreateActionBarForLayoutTest(bool alsoSaveOnCopy)
    {
        var form = new Form
        {
            AutoScaleMode = AutoScaleMode.Dpi,
            FormBorderStyle = FormBorderStyle.None,
            StartPosition = FormStartPosition.Manual,
            ShowInTaskbar = false
        };
        int S(int v) => ThemePalette.Scale(form, v);
        form.Size = new Size(S(960), S(220));
        Padding SPad(int l, int t, int r, int b) => new(S(l), S(t), S(r), S(b));
        var font = ThemePalette.SmallFont;
        int barMaxW = Math.Max(S(520), form.ClientSize.Width - S(16));

        var barRoot = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Location = new Point(S(8), S(8)),
            Tag = "card"
        };
        Button MakeBtn(string text, string? tag = null) => new()
        {
            Text = text,
            Tag = tag,
            Font = font,
            AutoSize = true,
            Padding = SPad(9, 3, 9, 3),
            Margin = SPad(0, 0, 5, 4)
        };
        var primaryRow = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = true,
            AutoSize = true,
            MaximumSize = new Size(Math.Max(S(260), barMaxW - S(24)), 0),
            Margin = SPad(0, 0, 0, 6)
        };
        var btnCopyImage = MakeBtn(GetCopyImageButtonText(alsoSaveOnCopy), "primary");
        var btnSave = MakeBtn(L.T("💾 Сохранить", "💾 Save PNG", "💾 保存 PNG"));
        SyncSaveButtonState(btnCopyImage, btnSave, alsoSaveOnCopy);
        var btnCopyText = MakeBtn(L.T("📝 Копировать текст", "📝 Copy text", "📝 复制文字"));
        var btnSearchText = MakeBtn(L.T("🔍 Найти", "🔍 Search", "🔍 搜索"));
        var btnSearchImage = MakeBtn(L.T("🖼 По картинке", "🖼 Visual search", "🖼 搜图"));
        var btnTranslate = MakeBtn(L.T("🌐 Перевести ▾", "🌐 Translate ▾", "🌐 翻译 ▾"));
        var btnLiveSelection = MakeBtn(L.T("▶ Живая зона", "▶ Live zone", "▶ 实时翻译"));
        primaryRow.Controls.AddRange([btnCopyImage, btnSave, btnCopyText, btnSearchText, btnSearchImage, btnTranslate, btnLiveSelection]);

        var optionsRow = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = true,
            AutoSize = true,
            MaximumSize = new Size(Math.Max(S(260), barMaxW - S(24)), 0),
            Margin = new Padding(0)
        };
        int MeasureCombo(ComboBox cb, int minW)
        {
            int maxW = 0;
            foreach (var it in cb.Items)
                maxW = Math.Max(maxW, TextRenderer.MeasureText(it?.ToString() ?? "", font).Width);
            return Math.Max(maxW + S(40), S(minW));
        }
        var cmbLang = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Font = font, Margin = SPad(4, 2, 10, 2) };
        cmbLang.Items.AddRange([
            L.T("OCR: Авто", "OCR: Auto", "OCR：自动"),
            L.T("OCR: Русский", "OCR: Russian", "OCR：俄语"),
            L.T("OCR: English", "OCR: English", "OCR：英语"),
            L.T("OCR: 中文 (Китайский)", "OCR: 中文 (Chinese)", "OCR：中文")
        ]);
        cmbLang.Width = MeasureCombo(cmbLang, 152);
        cmbLang.SelectedIndex = 0;

        var cmbEngine = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Font = font, Margin = SPad(0, 2, 10, 2) };
        cmbEngine.Items.AddRange([
            L.T("Поиск: Авто (система)", "Search: Auto (OS default)", "搜索：自动"),
            "Google",
            L.T("Яндекс", "Yandex", "Yandex"),
            "Bing",
            "DuckDuckGo"
        ]);
        cmbEngine.Width = MeasureCombo(cmbEngine, 165);
        cmbEngine.SelectedIndex = 0;

        var cbAlsoSave = new CheckBox
        {
            AutoSize = true,
            Checked = alsoSaveOnCopy,
            Font = font,
            Text = L.T("Копировать + PNG", "Copy + save PNG", "复制时保存 PNG"),
            Margin = SPad(2, 4, 8, 2)
        };
        var btnToggleText = MakeBtn(L.T("✎ Текст", "✎ Text", "✎ 文字"));
        var btnFolder = MakeBtn("📁");
        var btnRetry = MakeBtn(L.T("↻ Заново", "↻ Redraw", "↻ 重选"));
        var btnCancel = MakeBtn("✕");
        optionsRow.Controls.AddRange([cmbLang, cmbEngine, cbAlsoSave, btnToggleText, btnFolder, btnRetry, btnCancel]);

        barRoot.Controls.AddRange([primaryRow, optionsRow]);
        form.Controls.Add(barRoot);
        ThemePalette.Apply(form);
        barRoot.PerformLayout();
        form.ClientSize = new Size(Math.Max(S(560), barRoot.PreferredSize.Width + S(16)), Math.Max(S(90), barRoot.PreferredSize.Height + S(16)));
        return form;
    }

    internal static (bool Copied, string? SavedPath) CopyAndOptionallySave(
        bool alsoSave,
        Func<bool> copyAction,
        Func<string?> saveAction)
    {
        if (!copyAction())
            return (false, null);
        string? saved = alsoSave ? saveAction() : null;
        return (true, saved);
    }

    internal static string GetDefaultScreenshotsDirectory()
    {
        if (!string.IsNullOrWhiteSpace(HardwareSettings.CircleSearchScreenshotsDirectory))
            return HardwareSettings.CircleSearchScreenshotsDirectory;

        IntPtr pPath = IntPtr.Zero;
        try
        {
            Guid guid = FolderIdScreenshots;
            if (SHGetKnownFolderPath(ref guid, 0, IntPtr.Zero, out pPath) == 0 && pPath != IntPtr.Zero)
            {
                string? known = Marshal.PtrToStringUni(pPath);
                if (!string.IsNullOrWhiteSpace(known))
                    return known;
            }
        }
        catch { }
        finally
        {
            if (pPath != IntPtr.Zero)
                Marshal.FreeCoTaskMem(pPath);
        }

        string pictures = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
        if (string.IsNullOrWhiteSpace(pictures))
            pictures = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        return Path.Combine(pictures, "Screenshots");
    }

    internal static string? TrySaveBitmapToScreenshots(Bitmap bitmap, string? overrideDirectory = null)
    {
        try
        {
            string dir = string.IsNullOrWhiteSpace(overrideDirectory)
                ? GetDefaultScreenshotsDirectory()
                : overrideDirectory;
            Directory.CreateDirectory(dir);
            string stamp = DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss");
            string path = Path.Combine(dir, $"MagicTray_{stamp}.png");
            int suffix = 1;
            while (File.Exists(path) && suffix < 100)
                path = Path.Combine(dir, $"MagicTray_{stamp}_{suffix++}.png");
            bitmap.Save(path, ImageFormat.Png);
            return path;
        }
        catch (Exception ex)
        {
            AppLog.Error("CircleToSearchService.TrySaveBitmapToScreenshots failed", ex);
            return null;
        }
    }

    internal static string? ShowScreenshotsFolderPicker(IWin32Window? owner)
    {
        using var fbd = new FolderBrowserDialog
        {
            Description = L.T(
                "Выберите папку для сохранения скриншотов «Обведи и найди» (по умолчанию — «Изображения\\Снимки экрана»):",
                "Choose default folder to save Circle to Search screenshots (default: Pictures\\Screenshots):",
                "选择“画圈搜索”截图的默认保存文件夹（默认为“图片\\屏幕截图”）："),
            UseDescriptionForTitle = true,
            InitialDirectory = GetDefaultScreenshotsDirectory(),
            ShowNewFolderButton = true
        };
        IWin32Window? safeOwner = ThemePalette.ResolveSafeOwner(owner);
        DialogResult res = safeOwner is not null ? fbd.ShowDialog(safeOwner) : fbd.ShowDialog();
        if (res == DialogResult.OK && !string.IsNullOrWhiteSpace(fbd.SelectedPath))
        {
            HardwareSettings.CircleSearchScreenshotsDirectory = fbd.SelectedPath;
            return fbd.SelectedPath;
        }
        return null;
    }

    internal static void OpenScreenshotsFolderInExplorer(Action<string>? notify = null)
    {
        try
        {
            string dir = GetDefaultScreenshotsDirectory();
            Directory.CreateDirectory(dir);
            using var _ = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"\"{dir}\"")
            {
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            AppLog.Error("CircleToSearchService.OpenScreenshotsFolderInExplorer failed", ex);
            notify?.Invoke(ex.Message);
        }
    }

    private sealed class CircleOverlayForm : Form
    {
        private readonly Rectangle _targetBounds;

        public CircleOverlayForm(Rectangle targetBounds)
        {
            _targetBounds = targetBounds;
            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            Bounds = targetBounds;
            DoubleBuffered = true;
            SetStyle(
                ControlStyles.OptimizedDoubleBuffer |
                ControlStyles.AllPaintingInWmPaint |
                ControlStyles.UserPaint,
                true);
        }

        private void EnforceExactBounds()
        {
            if (IsDisposed || !IsHandleCreated)
                return;
            _ = SetWindowPos(
                Handle,
                IntPtr.Zero,
                _targetBounds.X,
                _targetBounds.Y,
                _targetBounds.Width,
                _targetBounds.Height,
                SwpNoZOrder | SwpNoActivate);
            if (Bounds != _targetBounds)
                Bounds = _targetBounds;
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            EnforceExactBounds();
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            EnforceExactBounds();
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WmDpiChanged)
            {
                EnforceExactBounds();
                m.Result = IntPtr.Zero;
                return;
            }
            base.WndProc(ref m);
        }
    }

    private readonly IntPtr _hwnd;
    private readonly LiveRegionTranslateService _liveTranslator = new();
    private Action<string>? _notify;
    private bool _hotkeyRegistered;
    private static uint _activeMods;
    private static uint _activeKey;
    private readonly List<CircleOverlayForm> _activeOverlays = [];
    private bool _closingOverlays;
    private bool _disposed;

    internal static readonly (uint Mods, uint Key)[] DefaultFallbackCombos =
    [
        (ModControl | ModAlt, (uint)Keys.S),
        (ModControl | ModAlt | ModShift, (uint)Keys.S),
        (ModControl | ModAlt, (uint)Keys.Q)
    ];

    internal bool IsHotkeyActive => _hotkeyRegistered;
    internal CustomHotkeyManager.HotkeyValidationResult GetCurrentHotkeyConflict()
    {
        uint mods = HardwareSettings.CircleSearchHotkeyModifiers;
        uint key = HardwareSettings.CircleSearchHotkeyKey;
        if (mods == 0 || key == 0)
            return new CustomHotkeyManager.HotkeyValidationResult(CustomHotkeyManager.HotkeyConflictKind.None, null);

        if (CustomHotkeyManager.TryGetReservedShortcutReason(mods, key, out string? reservedReason))
            return new CustomHotkeyManager.HotkeyValidationResult(CustomHotkeyManager.HotkeyConflictKind.ReservedSystemOrEditor, reservedReason);

        if (CustomHotkeyManager.TryFindInternalMagicTrayOwner(mods, key, "circle", out string? internalOwner))
            return new CustomHotkeyManager.HotkeyValidationResult(CustomHotkeyManager.HotkeyConflictKind.UsedByMagicTray, internalOwner);

        if (!_hotkeyRegistered)
        {
            return new CustomHotkeyManager.HotkeyValidationResult(
                CustomHotkeyManager.HotkeyConflictKind.OccupiedByOtherApp,
                L.T("Другая программа в Windows", "Another app in Windows", "Windows 中的其他程序"));
        }

        return new CustomHotkeyManager.HotkeyValidationResult(CustomHotkeyManager.HotkeyConflictKind.None, null);
    }

    internal bool IsHotkeyConflicted => GetCurrentHotkeyConflict().HasConflict;
    internal bool UsedFallbackHotkey { get; private set; }

    internal CircleToSearchService(IntPtr messageWindowHandle)
    {
        _hwnd = messageWindowHandle;
        RegisterHotkey();
    }

    internal void SetNotifier(Action<string> notify) => _notify = notify;

    internal void SuspendHotkey()
    {
        if (_disposed || _hwnd == IntPtr.Zero)
            return;
        if (_hotkeyRegistered)
        {
            _ = UnregisterHotKey(_hwnd, CircleHotkeyId);
            _hotkeyRegistered = false;
        }
    }

    private bool ProbeHotkeyAvailability(uint mods, uint key)
    {
        if (_disposed || _hwnd == IntPtr.Zero || mods == 0 || key == 0)
            return true;

        bool wasRegistered = _hotkeyRegistered;
        if (wasRegistered)
        {
            _ = UnregisterHotKey(_hwnd, CircleHotkeyId);
            _hotkeyRegistered = false;
        }

        bool free = RegisterHotKey(_hwnd, CircleHotkeyId, mods | ModNoRepeat, key);
        if (free)
            _ = UnregisterHotKey(_hwnd, CircleHotkeyId);

        if (wasRegistered)
            _ = RegisterHotkey();

        return free;
    }

    internal bool RegisterHotkey()
    {
        if (_disposed || _hwnd == IntPtr.Zero)
            return false;

        if (_hotkeyRegistered)
        {
            _ = UnregisterHotKey(_hwnd, CircleHotkeyId);
            _hotkeyRegistered = false;
        }

        UsedFallbackHotkey = false;
        _activeMods = 0;
        _activeKey = 0;

        if (!HardwareSettings.HasCustomCircleSearchHotkey)
        {
            var picked = ClipboardHistoryService.PickFirstAvailableHotkey(
                DefaultFallbackCombos,
                (m, k) => RegisterHotKey(_hwnd, CircleHotkeyId, m | ModNoRepeat, k));
            if (picked is { } p)
            {
                _hotkeyRegistered = true;
                UsedFallbackHotkey = p.UsedFallback;
                _activeMods = p.Mods;
                _activeKey = p.Key;
                if (p.UsedFallback)
                    AppLog.Info($"CircleToSearchService: default Ctrl + Alt + S is occupied by another app; registered fallback {ClipboardHistoryService.FormatCombo(p.Mods, p.Key)}");
                return true;
            }

            AppLog.Info($"CircleToSearchService: all default Circle Search hotkeys are occupied (err={Marshal.GetLastWin32Error()})");
            return false;
        }

        uint mods = HardwareSettings.CircleSearchHotkeyModifiers;
        uint key = HardwareSettings.CircleSearchHotkeyKey;
        if (mods == 0 || key == 0)
            return true;

        if (CustomHotkeyManager.TryGetReservedShortcutReason(mods, key, out string? reserved))
        {
            AppLog.Info($"CircleToSearchService: refused reserved shortcut {ClipboardHistoryService.FormatCombo(mods, key)}: {reserved}");
            return false;
        }

        _hotkeyRegistered = RegisterHotKey(_hwnd, CircleHotkeyId, mods | ModNoRepeat, key);
        if (_hotkeyRegistered)
        {
            _activeMods = mods;
            _activeKey = key;
        }
        else
        {
            AppLog.Info($"CircleToSearchService: RegisterHotKey failed for {ClipboardHistoryService.FormatCombo(mods, key)} (err={Marshal.GetLastWin32Error()})");
        }
        return _hotkeyRegistered;
    }

    internal bool HandleHotkeyMessage(int id)
    {
        if (_disposed || id != CircleHotkeyId)
            return false;

        LaunchOverlay(_notify);
        return true;
    }

    internal static string FormatHotkeyLabel()
    {
        if (_activeMods != 0 && _activeKey != 0)
            return ClipboardHistoryService.FormatCombo(_activeMods, _activeKey);

        return ClipboardHistoryService.FormatCombo(HardwareSettings.CircleSearchHotkeyModifiers, HardwareSettings.CircleSearchHotkeyKey);
    }

    internal static Rectangle ComputeSelectionBounds(IReadOnlyList<Point> points, Size canvasSize)
    {
        if (points is null || points.Count == 0 || canvasSize.Width <= 0 || canvasSize.Height <= 0)
            return Rectangle.Empty;

        int minX = int.MaxValue, minY = int.MaxValue;
        int maxX = int.MinValue, maxY = int.MinValue;
        foreach (var pt in points)
        {
            if (pt.X < minX) minX = pt.X;
            if (pt.Y < minY) minY = pt.Y;
            if (pt.X > maxX) maxX = pt.X;
            if (pt.Y > maxY) maxY = pt.Y;
        }

        minX = Math.Clamp(minX, 0, canvasSize.Width - 1);
        minY = Math.Clamp(minY, 0, canvasSize.Height - 1);
        maxX = Math.Clamp(maxX, 0, canvasSize.Width);
        maxY = Math.Clamp(maxY, 0, canvasSize.Height);

        int w = maxX - minX;
        int h = maxY - minY;
        return w > 0 && h > 0 ? new Rectangle(minX, minY, w, h) : Rectangle.Empty;
    }

    internal static string DetectDefaultSearchEngineFromProgId(string? httpProgId)
    {
        if (string.IsNullOrWhiteSpace(httpProgId))
            return "google";

        if (httpProgId.Contains("Yandex", StringComparison.OrdinalIgnoreCase))
            return "yandex";
        if (httpProgId.Contains("MSEdge", StringComparison.OrdinalIgnoreCase))
            return "bing";
        return "google";
    }

    internal static string ResolveEffectiveSearchEngine(string? configuredEngine = null)
    {
        string cfg = string.IsNullOrWhiteSpace(configuredEngine)
            ? HardwareSettings.CircleSearchEngine
            : configuredEngine.Trim();

        if (!string.IsNullOrWhiteSpace(cfg) && !cfg.Equals("auto", StringComparison.OrdinalIgnoreCase))
            return cfg.ToLowerInvariant();

        try
        {
            string? progId = Registry.GetValue(
                @"HKEY_CURRENT_USER\Software\Microsoft\Windows\Shell\Associations\UrlAssociations\https\UserChoice",
                "ProgId",
                null) as string;
            return DetectDefaultSearchEngineFromProgId(progId);
        }
        catch
        {
            return "google";
        }
    }

    internal static string BuildTextSearchUrl(string query, string engine)
    {
        string q = Uri.EscapeDataString((query ?? "").Trim());
        return (engine ?? "google").ToLowerInvariant() switch
        {
            "yandex" => $"https://yandex.ru/search/?text={q}",
            "bing" => $"https://www.bing.com/search?q={q}",
            "duckduckgo" => $"https://duckduckgo.com/?q={q}",
            _ => $"https://www.google.com/search?q={q}"
        };
    }

    internal static string BuildTranslateUrl(string query, string engine)
    {
        string q = Uri.EscapeDataString((query ?? "").Trim());
        string target = ScreenTranslateService.NormalizeTargetLang(HardwareSettings.CircleSearchTranslateTarget);
        if (string.Equals(engine, "yandex", StringComparison.OrdinalIgnoreCase))
        {
            string yandexTl = target.StartsWith("zh", StringComparison.OrdinalIgnoreCase) ? "zh" : target;
            return $"https://translate.yandex.ru/?lang={yandexTl}&text={q}";
        }
        return $"https://translate.google.com/?sl=auto&tl={Uri.EscapeDataString(target)}&text={q}&op=translate";
    }

    internal static string BuildImageSearchUrl(string engine) => (engine ?? "google").ToLowerInvariant() switch
    {
        "yandex" => "https://yandex.ru/images/",
        "bing" => "https://www.bing.com/visualsearch",
        _ => "https://lens.google.com/"
    };

    internal static IReadOnlyList<Rectangle> ResolveOverlayMonitorBounds(
        IReadOnlyList<Rectangle> allScreenBounds,
        Point cursorPoint,
        bool allMonitors = false)
    {
        if (allScreenBounds is null || allScreenBounds.Count == 0)
            return [];

        var seen = new HashSet<Rectangle>();
        var ordered = new List<Rectangle>(allScreenBounds.Count);
        int cursorIndex = -1;

        foreach (var rect in allScreenBounds)
        {
            if (rect.Width <= 0 || rect.Height <= 0 || !seen.Add(rect))
                continue;
            if (cursorIndex < 0 && rect.Contains(cursorPoint))
                cursorIndex = ordered.Count;
            ordered.Add(rect);
        }

        if (ordered.Count == 0)
            return [];

        if (!allMonitors)
            return [ordered[cursorIndex >= 0 ? cursorIndex : 0]];

        if (cursorIndex > 0)
        {
            Rectangle primary = ordered[cursorIndex];
            ordered.RemoveAt(cursorIndex);
            ordered.Insert(0, primary);
        }

        return ordered;
    }

    private sealed class MonitorOverlaySession
    {
        public required CircleOverlayForm Overlay { get; init; }
        public required Func<bool> IsBusy { get; init; }
        public required Func<bool> HasDrawerOpen { get; init; }
        public required Action<bool> SetHintVisible { get; init; }
        public required Action ClearSelectionForSiblingSwitch { get; init; }
        public required Action SyncSharedOptionsFromSettings { get; init; }
    }

    private void CloseAllOverlays()
    {
        if (_closingOverlays)
            return;

        _closingOverlays = true;
        var snapshot = _activeOverlays.ToArray();
        _activeOverlays.Clear();
        try
        {
            foreach (var ov in snapshot)
            {
                if (ov is { IsDisposed: false })
                {
                    try { ov.Close(); }
                    catch { }
                }
            }
        }
        finally
        {
            _closingOverlays = false;
            if (_activeOverlays.Count == 0 && snapshot.Length > 0)
                ProcessEfficiency.TrimWorkingSet();
        }
    }

    internal void LaunchOverlay(Action<string>? notify = null)
    {
        if (_disposed)
            return;

        if (_activeOverlays.Any(o => !o.IsDisposed))
        {
            CloseAllOverlays();
            return;
        }
        _activeOverlays.Clear();

        var notifier = notify ?? _notify;
        var cursorPt = Cursor.Position;
        var allScreenBounds = Screen.AllScreens.Select(static s => s.Bounds).ToArray();
        var monitorBoundsList = ResolveOverlayMonitorBounds(
            allScreenBounds,
            cursorPt,
            allMonitors: HardwareSettings.CircleSearchAllMonitors);
        if (monitorBoundsList.Count == 0)
        {
            var fallback = Screen.FromPoint(cursorPt).Bounds;
            if (fallback.Width <= 0 || fallback.Height <= 0)
                return;
            monitorBoundsList = [fallback];
        }

        // Важно: снимаем скриншоты всех мониторов ДО показа любого оверлея,
        // иначе затемнение первого окна попадёт в снимок соседнего монитора.
        var captures = new List<(Rectangle Bounds, Bitmap Screenshot)>(monitorBoundsList.Count);
        try
        {
            foreach (var bounds in monitorBoundsList)
            {
                var bmp = new Bitmap(bounds.Width, bounds.Height, PixelFormat.Format32bppArgb);
                try
                {
                    using (var g = Graphics.FromImage(bmp))
                        g.CopyFromScreen(bounds.Location, Point.Empty, bounds.Size, CopyPixelOperation.SourceCopy);
                    captures.Add((bounds, bmp));
                }
                catch
                {
                    bmp.Dispose();
                    throw;
                }
            }
        }
        catch (Exception ex)
        {
            foreach (var (_, bmp) in captures)
                bmp.Dispose();
            AppLog.Error("CircleToSearch screen capture failed", ex);
            notifier?.Invoke(L.T(
                "Не удалось сделать снимок экрана (возможно, экран заблокирован или открыт запрос UAC).",
                "Could not capture screen (desktop may be locked or showing UAC).",
                "无法截取屏幕（桌面可能处于锁屏或 UAC 状态）。"));
            return;
        }

        var sessions = new List<MonitorOverlaySession>(captures.Count);
        CircleOverlayForm? activeMonitorOverlay = null;

        bool AnyMonitorBusy() => sessions.Any(static s => !s.Overlay.IsDisposed && s.IsBusy());

        void SetActiveMonitor(CircleOverlayForm target, bool clearSiblingSelection)
        {
            if (target.IsDisposed)
                return;

            activeMonitorOverlay = target;
            foreach (var s in sessions)
            {
                if (s.Overlay.IsDisposed)
                    continue;

                bool isTarget = ReferenceEquals(s.Overlay, target);
                if (clearSiblingSelection && !isTarget && !s.HasDrawerOpen())
                    s.ClearSelectionForSiblingSwitch();
                if (isTarget)
                    s.SyncSharedOptionsFromSettings();
                s.SetHintVisible(isTarget);
            }
        }

        int createdCount = 0;
        try
        {
            for (int i = 0; i < captures.Count; i++)
            {
                var (bounds, bmp) = captures[i];
                var session = CreateMonitorOverlay(
                    bounds,
                    bmp,
                    isInitialActiveMonitor: i == 0,
                    notifier,
                    isActiveMonitor: ov => ReferenceEquals(activeMonitorOverlay, ov),
                    anyMonitorBusy: AnyMonitorBusy,
                    setActiveMonitor: SetActiveMonitor,
                    closeAllOverlays: CloseAllOverlays);
                createdCount = i + 1;
                sessions.Add(session);
                _activeOverlays.Add(session.Overlay);
            }
            captures.Clear();
        }
        catch
        {
            for (int i = createdCount; i < captures.Count; i++)
                captures[i].Screenshot.Dispose();
            CloseAllOverlays();
            throw;
        }

        if (_activeOverlays.Count == 0)
            return;

        activeMonitorOverlay = _activeOverlays[0];
        foreach (var ov in _activeOverlays)
        {
            if (!ov.IsDisposed)
                ov.Show();
        }

        var initial = _activeOverlays[0];
        if (!initial.IsDisposed && initial.IsHandleCreated)
        {
            SetForegroundWindow(initial.Handle);
            initial.Activate();
        }
    }

    private MonitorOverlaySession CreateMonitorOverlay(
        Rectangle screenBounds,
        Bitmap screenshot,
        bool isInitialActiveMonitor,
        Action<string>? notifier,
        Func<CircleOverlayForm, bool> isActiveMonitor,
        Func<bool> anyMonitorBusy,
        Action<CircleOverlayForm, bool> setActiveMonitor,
        Action closeAllOverlays)
    {
        var monitorCenter = new Point(
            screenBounds.Left + screenBounds.Width / 2,
            screenBounds.Top + screenBounds.Height / 2);
        uint targetDpi = GetMonitorEffectiveDpi(monitorCenter);
        float monitorScale = ComputeMonitorScaleFactor(targetDpi);
        int S(int logicalPx) => Math.Max(1, (int)Math.Round(logicalPx * monitorScale));
        Padding SPad(int l, int t, int r, int b) => new(
            (int)Math.Round(l * monitorScale),
            (int)Math.Round(t * monitorScale),
            (int)Math.Round(r * monitorScale),
            (int)Math.Round(b * monitorScale));

        var overlayFont = new Font("Segoe UI", 12f * monitorScale, FontStyle.Regular, GraphicsUnit.Pixel);
        var overlay = new CircleOverlayForm(screenBounds)
        {
            Font = overlayFont,
            ShowInTaskbar = false,
            TopMost = true,
            KeyPreview = true,
            Cursor = Cursors.Cross
        };

        // Верхняя плавающая панель: перевод экрана поверх снимка + подсказка
        var hintPanel = new Panel
        {
            Tag = "card",
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Padding = SPad(10, 6, 10, 6),
            Cursor = Cursors.Default,
            Visible = isInitialActiveMonitor
        };
        var hintRow = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = true,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Fill,
            Tag = "card",
            Margin = new Padding(0)
        };
        Button MakeTopBtn(string text, string? tag = null) => new()
        {
            Text = text,
            Tag = tag,
            Font = overlayFont,
            AutoSize = true,
            Padding = SPad(8, 2, 8, 2),
            Margin = SPad(0, 0, 6, 2)
        };
        var btnTranslateScreen = MakeTopBtn(L.T("🌐 Перевести весь экран", "🌐 Translate screen", "🌐 翻译全屏"), "primary");
        var btnTargetLang = MakeTopBtn(GetTargetLangBadge(HardwareSettings.CircleSearchTranslateTarget));
        var btnToggleOriginal = MakeTopBtn(L.T("👁 Показать оригинал", "👁 Show original", "👁 查看原文"));
        btnToggleOriginal.Visible = false;
        var btnCopyTranslated = MakeTopBtn(L.T("📋 Копировать перевод", "📋 Copy translation", "📋 复制译文"));
        btnCopyTranslated.Visible = false;

        string defaultHintText = L.T(
            "Обведите область (Shift — рамка) • Ctrl+C / Ctrl+S • T — перевод • Esc — выход",
            "Circle area (Shift — box) • Ctrl+C / Ctrl+S • T — translate • Esc — exit",
            "圈选区域（Shift 框选）• Ctrl+C / Ctrl+S • T 翻译 • Esc 退出");
        var lblHint = new Label
        {
            Text = defaultHintText,
            Font = overlayFont,
            AutoSize = true,
            Margin = SPad(4, 5, 8, 2)
        };
        var btnCloseTop = MakeTopBtn("✕");
        btnCloseTop.Margin = new Padding(0);

        hintRow.Controls.AddRange([btnTranslateScreen, btnTargetLang, btnToggleOriginal, btnCopyTranslated, lblHint, btnCloseTop]);
        hintPanel.Controls.Add(hintRow);
        overlay.Controls.Add(hintPanel);

        // Выдвижная панель поиска справа (WebView2) — фиксированный снимок остаётся открытым слева
        int drawerTargetWidth = Math.Clamp(
            (int)(screenBounds.Width * 0.40),
            Math.Min(S(480), Math.Max(S(280), screenBounds.Width / 2)),
            S(760));
        var searchDrawer = new Panel
        {
            Tag = "card",
            Visible = false,
            Bounds = new Rectangle(screenBounds.Width, 0, drawerTargetWidth, screenBounds.Height),
            Padding = new Padding(0),
            Cursor = Cursors.Default
        };

        var drawerHeader = new Panel
        {
            Tag = "card",
            Dock = DockStyle.Top,
            Height = S(44),
            Padding = SPad(8, 6, 8, 6)
        };
        var drawerNavLeft = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Left,
            Tag = "card",
            Margin = new Padding(0)
        };
        var drawerNavRight = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Right,
            Tag = "card",
            Margin = new Padding(0)
        };
        Button MakeDrawerBtn(string text, string? tag = null) => new()
        {
            Text = text,
            Tag = tag,
            Font = overlayFont,
            AutoSize = true,
            Padding = SPad(7, 2, 7, 2),
            Margin = SPad(0, 0, 4, 0)
        };
        var btnBack = MakeDrawerBtn("←");
        var btnForward = MakeDrawerBtn("→");
        var btnReload = MakeDrawerBtn("↻");
        btnBack.Enabled = false;
        btnForward.Enabled = false;
        drawerNavLeft.Controls.AddRange([btnBack, btnForward, btnReload]);

        var btnOpenExternal = MakeDrawerBtn(L.T("🌐 В браузере", "🌐 Browser", "🌐 浏览器"), "primary");
        var btnCloseDrawer = MakeDrawerBtn("✕");
        btnCloseDrawer.Margin = new Padding(0);
        drawerNavRight.Controls.AddRange([btnOpenExternal, btnCloseDrawer]);

        var lblDrawerUrl = new Label
        {
            Dock = DockStyle.Fill,
            Font = overlayFont,
            AutoEllipsis = true,
            TextAlign = ContentAlignment.MiddleLeft,
            Padding = SPad(6, 0, 6, 0),
            Text = L.T("Поиск...", "Searching...", "搜索中...")
        };
        drawerHeader.Controls.Add(lblDrawerUrl);
        drawerHeader.Controls.Add(drawerNavRight);
        drawerHeader.Controls.Add(drawerNavLeft);

        var webHostPanel = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = ThemePalette.Current.Surface
        };
        searchDrawer.Controls.Add(webHostPanel);
        searchDrawer.Controls.Add(drawerHeader);
        overlay.Controls.Add(searchDrawer);

        // Плавающая панель действий после выделения
        int barMaxW = Math.Min(S(610), Math.Max(S(340), screenBounds.Width - S(32)));
        var actionBar = new Panel
        {
            Tag = "card",
            Visible = false,
            Width = barMaxW,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Padding = SPad(12, 10, 12, 10),
            Cursor = Cursors.Default
        };
        var barRoot = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Fill,
            Tag = "card"
        };

        var txtOcr = new TextBox
        {
            Multiline = true,
            Font = overlayFont,
            ScrollBars = ScrollBars.Vertical,
            Visible = false,
            Width = Math.Max(S(260), barMaxW - S(28)),
            Height = S(76),
            Margin = SPad(0, 0, 0, 8)
        };

        var primaryRow = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = true,
            AutoSize = true,
            MaximumSize = new Size(Math.Max(S(260), barMaxW - S(24)), 0),
            Margin = SPad(0, 0, 0, 6)
        };
        Button MakeBtn(string text, string? tag = null) => new()
        {
            Text = text,
            Tag = tag,
            Font = overlayFont,
            AutoSize = true,
            Padding = SPad(9, 3, 9, 3),
            Margin = SPad(0, 0, 5, 4)
        };
        Label MakeGroupSep() => new()
        {
            Text = "|",
            Tag = "muted",
            Font = overlayFont,
            AutoSize = true,
            Margin = SPad(3, 5, 8, 4)
        };

        var overlayTip = new ToolTip { InitialDelay = 250, AutoPopDelay = 5000 };

        // 1 кнопка = 1 действие; при включённом «Копировать + PNG» кнопки объединяются в «Копировать и сохранить»
        var btnCopyImage = MakeBtn(GetCopyImageButtonText(HardwareSettings.CircleSearchSaveImageToScreenshots), "primary");
        var btnSave = MakeBtn(L.T("💾 Сохранить", "💾 Save PNG", "💾 保存 PNG"));
        SyncSaveButtonState(btnCopyImage, btnSave, HardwareSettings.CircleSearchSaveImageToScreenshots);
        var btnCopyText = MakeBtn(L.T("📝 Копировать текст", "📝 Copy text", "📝 复制文字"));
        btnCopyText.Enabled = false;
        var btnSearchText = MakeBtn(L.T("🔍 Найти", "🔍 Search", "🔍 搜索"));
        var btnSearchImage = MakeBtn(L.T("🖼 По картинке", "🖼 Visual search", "🖼 搜图"));
        var btnTranslate = MakeBtn(L.T("🌐 Перевести ▾", "🌐 Translate ▾", "🌐 翻译 ▾"));
        var btnLiveSelection = MakeBtn(L.T("▶ Живая зона", "▶ Live zone", "▶ 实时翻译"));

        overlayTip.SetToolTip(btnCopyImage, L.T(
            "Скопировать снимок в буфер обмена (Ctrl+C). При включённом «Копировать + PNG» сразу сохраняет файл.",
            "Copy screenshot to clipboard (Ctrl+C). Also saves PNG when Copy + save PNG is enabled.",
            "将截图复制到剪贴板（Ctrl+C）。开启“复制时保存 PNG”后会同时保存文件。"));
        overlayTip.SetToolTip(btnSave, L.T("Только сохранить снимок в PNG в папку скриншотов (Ctrl+S), без копирования в буфер.", "Only save screenshot as PNG to the screenshots folder (Ctrl+S), without copying to clipboard.", "仅将截图保存为 PNG 到截图文件夹（Ctrl+S），不复制到剪贴板。"));
        overlayTip.SetToolTip(btnCopyText, L.T("Скопировать выделенный фрагмент текста на картинке или весь распознанный текст (Ctrl+C).", "Copy selected text fragment on the image or all recognized text (Ctrl+C).", "复制图片上选中的文字片段或全部识别文字（Ctrl+C）。"));
        overlayTip.SetToolTip(btnSearchText, L.T("Искать распознанный или введённый текст в правой панели поиска (Enter / Ctrl+Enter).", "Search recognized or edited text in the side search pane (Enter / Ctrl+Enter).", "在右侧搜索面板搜索识别或编辑后的文字（Enter / Ctrl+Enter）。"));
        overlayTip.SetToolTip(btnSearchImage, L.T("Скопировать снимок и открыть поиск по картинке в правой панели (автозагрузки нет).", "Copy crop and open visual search in the side pane (nothing is uploaded automatically).", "复制截图并在右侧面板打开以图搜图（不会自动上传）。"));
        overlayTip.SetToolTip(btnTranslate, L.T("Клик — перевести поверх (T / Space); стрелка справа — веб-переводчик.", "Click to translate in place (T / Space); right edge opens web translator.", "点击覆盖翻译（T / Space）；点击右侧箭头打开网页翻译。"));
        overlayTip.SetToolTip(btnLiveSelection, L.T("Запустить живой перевод выбранной области с автообновлением.", "Start live auto-updating translation for the selected region.", "启动所选区域的实时自动翻译。"));

        var translateMenu = new ContextMenuStrip { Font = overlayFont };
        var miTranslateInPlace = new ToolStripMenuItem(L.T("Перевести поверх (в кадре)", "Translate in place", "覆盖翻译"));
        var miTranslateWeb = new ToolStripMenuItem(L.T("Веб-переводчик", "Web translate", "网页翻译"));
        translateMenu.Items.AddRange([miTranslateInPlace, miTranslateWeb]);

        primaryRow.Controls.AddRange([btnCopyImage, btnSave, btnCopyText, MakeGroupSep(), btnSearchText, btnSearchImage, btnTranslate, btnLiveSelection]);

        // Контекстная строка для URL / QR (строго по клику, без автозапуска)
        var contextRow = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = true,
            AutoSize = true,
            Visible = false,
            MaximumSize = new Size(Math.Max(S(260), barMaxW - S(24)), 0),
            Margin = SPad(0, 0, 0, 6)
        };
        var btnOpenDetectedUrl = MakeBtn(L.T("🔗 Открыть ссылку", "🔗 Open link", "🔗 打开链接"), "primary");
        var btnCopyDetectedUrl = MakeBtn(L.T("📋 URL", "📋 URL", "📋 链接"));
        var btnCopyQrPayload = MakeBtn(L.T("▦ Копировать QR", "▦ Copy QR", "▦ 复制二维码"));
        overlayTip.SetToolTip(btnOpenDetectedUrl, L.T("Открыть найденную ссылку http/https в браузере по умолчанию.", "Open detected http/https link in your default browser.", "在默认浏览器中打开识别到的 http/https 链接。"));
        overlayTip.SetToolTip(btnCopyDetectedUrl, L.T("Скопировать найденную ссылку в буфер обмена.", "Copy detected link to clipboard.", "将识别到的链接复制到剪贴板。"));
        overlayTip.SetToolTip(btnCopyQrPayload, L.T("Скопировать содержимое распознанного QR-кода.", "Copy decoded QR code payload.", "复制识别到的二维码内容。"));
        btnOpenDetectedUrl.Visible = false;
        btnCopyDetectedUrl.Visible = false;
        btnCopyQrPayload.Visible = false;
        contextRow.Controls.AddRange([btnOpenDetectedUrl, btnCopyDetectedUrl, btnCopyQrPayload]);

        var optionsRow = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = true,
            AutoSize = true,
            MaximumSize = new Size(Math.Max(S(260), barMaxW - S(24)), 0),
            Margin = new Padding(0)
        };
        int MeasureTargetComboWidth(ComboBox cb, int minLogicalW)
        {
            int maxW = 0;
            foreach (var it in cb.Items)
                maxW = Math.Max(maxW, TextRenderer.MeasureText(it?.ToString() ?? "", overlayFont).Width);
            return Math.Max(maxW + S(40), S(minLogicalW));
        }

        var cmbLang = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Font = overlayFont, Margin = SPad(4, 2, 10, 2) };
        string[] langTags = ["auto", "ru", "en-US", "zh-Hans-CN"];
        cmbLang.Items.AddRange([
            L.T("OCR: Авто", "OCR: Auto", "OCR：自动"),
            L.T("OCR: Русский", "OCR: Russian", "OCR：俄语"),
            L.T("OCR: English", "OCR: English", "OCR：英语"),
            L.T("OCR: 中文 (Китайский)", "OCR: 中文 (Chinese)", "OCR：中文")
        ]);
        cmbLang.Width = MeasureTargetComboWidth(cmbLang, 152);
        cmbLang.SelectedIndex = Math.Max(0, Array.IndexOf(langTags, HardwareSettings.CircleSearchOcrLang));
        overlayTip.SetToolTip(cmbLang, L.T("Язык локального распознавания текста (Windows OCR).", "Language for offline text recognition (Windows OCR).", "离线文字识别语言（Windows OCR）。"));

        var cmbEngine = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Font = overlayFont, Margin = SPad(0, 2, 10, 2) };
        string[] engineIds = ["auto", "google", "yandex", "bing", "duckduckgo"];
        cmbEngine.Items.AddRange([
            L.T("Поиск: Авто (система)", "Search: Auto (OS default)", "搜索：自动"),
            "Google",
            L.T("Яндекс", "Yandex", "Yandex"),
            "Bing",
            "DuckDuckGo"
        ]);
        cmbEngine.Width = MeasureTargetComboWidth(cmbEngine, 165);
        cmbEngine.SelectedIndex = Math.Max(0, Array.IndexOf(engineIds, HardwareSettings.CircleSearchEngine));
        overlayTip.SetToolTip(cmbEngine, L.T("Поисковая система для текстового и визуального поиска.", "Search engine for text and visual search.", "用于文字搜索和以图搜图的搜索引擎。"));

        var btnFolder = MakeBtn("📁");
        btnFolder.Margin = SPad(0, 0, 5, 0);
        overlayTip.SetToolTip(btnFolder, L.T("Выбрать папку для сохранения скриншотов (ничего не сохраняет и не копирует).", "Choose folder for saved screenshots (does not save or copy anything).", "选择截图保存文件夹（不会保存或复制任何内容）。"));
        btnFolder.Click += (_, _) =>
        {
            overlay.TopMost = false;
            try
            {
                if (ShowScreenshotsFolderPicker(overlay) is { } picked)
                {
                    ToastPopup.Show(
                        L.T("Папка скриншотов", "Screenshots folder", "截图保存路径"),
                        picked,
                        ToastIconKind.Screenshot,
                        durationMs: 3600);
                }
            }
            finally
            {
                if (!overlay.IsDisposed)
                {
                    overlay.TopMost = true;
                    overlay.Activate();
                }
            }
        };
        Rectangle selectionRect = Rectangle.Empty;
        var cbAlsoSaveOnCopy = new CheckBox
        {
            AutoSize = true,
            Checked = HardwareSettings.CircleSearchSaveImageToScreenshots,
            Font = overlayFont,
            Text = L.T("Копировать + PNG", "Copy + save PNG", "复制时保存 PNG"),
            Margin = SPad(2, 4, 8, 2)
        };
        overlayTip.SetToolTip(cbAlsoSaveOnCopy, L.T(
            "Если включено, кнопка «Копировать фото» сразу и копирует снимок в буфер, и сохраняет PNG. Кнопка «Сохранить» остаётся отдельной.",
            "When enabled, Copy image copies to clipboard AND saves PNG. The Save PNG button always remains independent.",
            "开启后，“复制图片”会同时复制到剪贴板并保存 PNG；独立的“保存 PNG”按钮保持不变。"));
        cbAlsoSaveOnCopy.CheckedChanged += (_, _) =>
        {
            HardwareSettings.CircleSearchSaveImageToScreenshots = cbAlsoSaveOnCopy.Checked;
            SyncSaveButtonState(btnCopyImage, btnSave, cbAlsoSaveOnCopy.Checked);
            actionBar.PerformLayout();
            if (actionBar.Visible)
                PositionActionBar(selectionRect);
        };

        var btnToggleText = MakeBtn(L.T("✎ Текст", "✎ Text", "✎ 文字"));
        btnToggleText.Margin = SPad(0, 0, 5, 0);
        overlayTip.SetToolTip(btnToggleText, L.T(
            "Показать или скрыть поле редактирования распознанного текста (выделять и копировать текст можно прямо на картинке).",
            "Show or hide the editable recognized text field (you can drag-select text directly on the image).",
            "显示或隐藏识别文本编辑框（可直接在图片上拖动选择文字）。"));
        btnToggleText.Click += (_, _) =>
        {
            txtOcr.Visible = !txtOcr.Visible;
            if (txtOcr.Visible)
                txtOcr.Focus();
            if (actionBar.Visible)
                PositionActionBar(selectionRect);
        };

        var btnRetry = MakeBtn(L.T("↻ Заново", "↻ Redraw", "↻ 重选"));
        var btnCancel = MakeBtn("✕");
        btnRetry.Margin = SPad(0, 0, 5, 0);
        btnCancel.Margin = new Padding(0);
        overlayTip.SetToolTip(btnRetry, L.T("Сбросить текущее выделение и выделить новую область.", "Clear current selection and draw a new region.", "清除当前选区并重新框选。"));
        overlayTip.SetToolTip(btnCancel, L.T("Закрыть «Обведи и найди» (Esc).", "Close Circle to Search (Esc).", "关闭画圈搜索（Esc）。"));
        optionsRow.Controls.AddRange([cmbLang, cmbEngine, cbAlsoSaveOnCopy, btnToggleText, btnFolder, btnRetry, btnCancel]);

        barRoot.Controls.AddRange([txtOcr, primaryRow, contextRow, optionsRow]);
        actionBar.Controls.Add(barRoot);
        overlay.Controls.Add(actionBar);

        int GetWorkWidth() => searchDrawer.Visible
            ? Math.Max(S(320), overlay.ClientSize.Width - searchDrawer.Width)
            : overlay.ClientSize.Width;

        void RepositionHintPanel()
        {
            int workW = GetWorkWidth();
            hintRow.MaximumSize = new Size(Math.Max(S(300), workW - S(44)), 0);
            hintPanel.PerformLayout();
            int edgePad = S(12);
            int maxLeft = Math.Max(edgePad, workW - hintPanel.Width - edgePad);
            hintPanel.Left = Math.Clamp((workW - hintPanel.Width) / 2, edgePad, maxLeft);
            hintPanel.Top = S(16);
        }

        ThemePalette.Apply(overlay);
        RepositionHintPanel();

        bool dragging = false;
        bool rectMode = false;
        bool liveZonePickMode = false;
        var lassoPoints = new List<Point>(128);
        Point rectStart = Point.Empty;
        Point rectEnd = Point.Empty;
        Bitmap? croppedBitmap = null;
        int ocrGeneration = 0;
        CancellationTokenSource? ocrCts = null;
        string? detectedUrl = null;
        string? detectedQrPayload = null;

        var translatedBoxes = new List<TranslatedOverlayBox>();
        bool showTranslatedOverlay = false;
        Rectangle? activeTranslateRegion = null;
        CancellationTokenSource? translateCts = null;

        NativeWebView2Host? webViewHost = null;
        System.Windows.Forms.Timer? drawerAnimTimer = null;
        bool drawerInitializing = false;
        string lastDrawerUrl = "about:blank";

        void UpdateDrawerNavButtons()
        {
            if (overlay.IsDisposed || webViewHost is null)
                return;
            btnBack.Enabled = webViewHost.CanGoBack;
            btnForward.Enabled = webViewHost.CanGoForward;
        }

        void CloseSearchDrawer()
        {
            drawerAnimTimer?.Stop();
            searchDrawer.Visible = false;
            searchDrawer.Left = overlay.ClientSize.Width;
            webViewHost?.SetVisible(false);
            RepositionHintPanel();
            overlay.Invalidate();
        }

        void ShowSearchDrawerAnimated()
        {
            searchDrawer.Bounds = new Rectangle(
                searchDrawer.Visible ? overlay.ClientSize.Width - drawerTargetWidth : overlay.ClientSize.Width,
                0,
                drawerTargetWidth,
                overlay.ClientSize.Height);
            if (!searchDrawer.Visible)
                searchDrawer.Visible = true;
            searchDrawer.BringToFront();
            hintPanel.BringToFront();
            actionBar.BringToFront();
            RepositionHintPanel();

            int startX = searchDrawer.Left;
            int targetX = overlay.ClientSize.Width - drawerTargetWidth;
            if (startX == targetX)
            {
                webViewHost?.SetVisible(true);
                webViewHost?.Resize(webHostPanel.ClientRectangle);
                webViewHost?.NotifyParentMoved();
                return;
            }

            drawerAnimTimer?.Stop();
            drawerAnimTimer ??= new System.Windows.Forms.Timer { Interval = 15 };
            long animStart = Environment.TickCount64;
            const double durationMs = 140.0;

            void OnAnimTick(object? s, EventArgs ev)
            {
                if (overlay.IsDisposed || !searchDrawer.Visible)
                {
                    drawerAnimTimer?.Stop();
                    return;
                }
                double t = Math.Clamp((Environment.TickCount64 - animStart) / durationMs, 0.0, 1.0);
                double eased = 1.0 - Math.Pow(1.0 - t, 3.0);
                searchDrawer.Left = (int)Math.Round(startX + (targetX - startX) * eased);
                if (t >= 1.0)
                {
                    drawerAnimTimer?.Stop();
                    searchDrawer.Left = targetX;
                    webViewHost?.SetVisible(true);
                    webViewHost?.Resize(webHostPanel.ClientRectangle);
                    webViewHost?.NotifyParentMoved();
                }
            }

            drawerAnimTimer.Tick -= OnAnimTick;
            drawerAnimTimer.Dispose();
            drawerAnimTimer = new System.Windows.Forms.Timer { Interval = 15 };
            drawerAnimTimer.Tick += OnAnimTick;
            drawerAnimTimer.Start();
        }

        void StartLiveZoneSession(Rectangle clientRegion)
        {
            string ocrLang = langTags[Math.Clamp(cmbLang.SelectedIndex, 0, langTags.Length - 1)];
            Rectangle mappedRegion = MapClientRectToBitmapRect(clientRegion, overlay.ClientSize, screenshot.Size);
            if (mappedRegion.IsEmpty)
                mappedRegion = clientRegion;
            var screenRegion = new Rectangle(
                screenBounds.Left + mappedRegion.Left,
                screenBounds.Top + mappedRegion.Top,
                mappedRegion.Width,
                mappedRegion.Height);
            closeAllOverlays();
            _liveTranslator.Start(screenRegion, ocrLang, notifier);
        }

        void DisposeCrop()
        {
            croppedBitmap?.Dispose();
            croppedBitmap = null;
        }

        void ClearTranslationState(bool invalidate = false)
        {
            translateCts?.Cancel();
            translateCts?.Dispose();
            translateCts = null;
            translatedBoxes.Clear();
            showTranslatedOverlay = false;
            activeTranslateRegion = null;
            btnToggleOriginal.Visible = false;
            btnCopyTranslated.Visible = false;
            lblHint.Text = defaultHintText;
            RepositionHintPanel();
            if (invalidate && !overlay.IsDisposed)
                overlay.Invalidate();
        }

        void UpdateToggleButtonText()
        {
            btnToggleOriginal.Text = showTranslatedOverlay
                ? L.T("👁 Показать оригинал", "👁 Show original", "👁 查看原文")
                : L.T("👁 Показать перевод", "👁 Show translation", "👁 查看译文");
            RepositionHintPanel();
        }

        async Task TranslateRegionInPlaceAsync(Rectangle? region)
        {
            if (overlay.IsDisposed)
                return;

            translateCts?.Cancel();
            translateCts?.Dispose();
            var cts = new CancellationTokenSource();
            translateCts = cts;

            btnTranslateScreen.Enabled = false;
            btnTranslate.Enabled = false;
            btnToggleOriginal.Visible = false;
            btnCopyTranslated.Visible = false;
            lblHint.Text = L.T(
                "Распознаю текст локально (Windows OCR)...",
                "Recognizing text offline (Windows OCR)...",
                "正在离线识别文字...");
            RepositionHintPanel();

            try
            {
                string ocrLang = langTags[Math.Clamp(cmbLang.SelectedIndex, 0, langTags.Length - 1)];
                string targetLang = HardwareSettings.CircleSearchTranslateTarget;

                Rectangle? mappedRegion = region is { Width: > 1, Height: > 1 } rawRegion
                    ? MapClientRectToBitmapRect(rawRegion, overlay.ClientSize, screenshot.Size)
                    : null;
                if (mappedRegion is { IsEmpty: true })
                    mappedRegion = null;

                using Bitmap ocrSource = mappedRegion is { } r
                    ? screenshot.Clone(r, PixelFormat.Format32bppArgb)
                    : (Bitmap)screenshot.Clone();

                var (ocrOk, rawLines, ocrErr) = await Task.Run(
                    () => WindowsOcrBridge.RecognizeLinesWithBounds(ocrSource, ocrLang),
                    cts.Token);

                if (ocrOk && rawLines.Count == 0 && ocrLang.Equals("auto", StringComparison.OrdinalIgnoreCase))
                    (ocrOk, rawLines, ocrErr) = await Task.Run(
                        () => WindowsOcrBridge.RecognizeLinesWithBounds(ocrSource, "en-US"),
                        cts.Token);

                if (overlay.IsDisposed || cts.IsCancellationRequested)
                    return;

                if (!ocrOk)
                {
                    lblHint.Text = ocrErr ?? L.T("Не удалось распознать текст.", "Failed to recognize text.", "文字识别失败。");
                    RepositionHintPanel();
                    return;
                }

                List<OcrLineBox> shiftedLines = rawLines;
                if (mappedRegion is { } offsetRegion && rawLines.Count > 0)
                {
                    shiftedLines = new List<OcrLineBox>(rawLines.Count);
                    foreach (var line in rawLines)
                    {
                        var moved = new RectangleF(
                            line.Bounds.X + offsetRegion.Left,
                            line.Bounds.Y + offsetRegion.Top,
                            line.Bounds.Width,
                            line.Bounds.Height);
                        shiftedLines.Add(new OcrLineBox(line.Text, moved));
                    }
                }

                int translatableCount = shiftedLines.Count(l => ScreenTranslateService.ShouldTranslateLine(l.Text));
                if (translatableCount == 0)
                {
                    translatedBoxes.Clear();
                    showTranslatedOverlay = false;
                    activeTranslateRegion = null;
                    lblHint.Text = L.T("Текст для перевода не найден.", "No translatable text found.", "未发现可翻译文字。");
                    RepositionHintPanel();
                    overlay.Invalidate();
                    return;
                }

                lblHint.Text = L.T(
                    $"Перевожу (строк: {translatableCount})...",
                    $"Translating ({translatableCount} lines)...",
                    $"正在翻译（{translatableCount} 行）...");
                RepositionHintPanel();

                using Bitmap colorSource = (Bitmap)screenshot.Clone();
                var (trOk, boxes, trErr) = await ScreenTranslateService.TranslateOcrLinesAsync(
                    colorSource, shiftedLines, targetLang, cts.Token);

                if (overlay.IsDisposed || cts.IsCancellationRequested)
                    return;

                if (!trOk)
                {
                    lblHint.Text = trErr ?? L.T("Ошибка перевода.", "Translation error.", "翻译错误。");
                    RepositionHintPanel();
                    return;
                }

                translatedBoxes.Clear();
                translatedBoxes.AddRange(boxes);
                showTranslatedOverlay = boxes.Count > 0;
                activeTranslateRegion = region;

                btnToggleOriginal.Visible = boxes.Count > 0;
                btnCopyTranslated.Visible = boxes.Count > 0;
                UpdateToggleButtonText();
                lblHint.Text = L.T(
                    $"Переведено строк: {boxes.Count} • Esc — закрыть",
                    $"Translated lines: {boxes.Count} • Esc — close",
                    $"已翻译 {boxes.Count} 行 • Esc 关闭");
                RepositionHintPanel();
                overlay.Invalidate();
            }
            catch (OperationCanceledException)
            {
            }
            finally
            {
                if (!overlay.IsDisposed)
                {
                    btnTranslateScreen.Enabled = true;
                    btnTranslate.Enabled = true;
                }
            }
        }

        List<OcrWordBox> ocrWords = [];
        int selWordAnchor = -1;
        int selWordEnd = -1;
        bool selectingOcrText = false;

        string GetSelectedOcrText() =>
            (selWordAnchor >= 0 && selWordEnd >= 0 && ocrWords.Count > 0)
                ? WindowsOcrBridge.SelectOcrWordsText(ocrWords, selWordAnchor, selWordEnd)
                : string.Empty;

        void UpdateContextualActions()
        {
            if (overlay.IsDisposed)
                return;

            string usable = GetUsableQueryText();
            string selectedOnImage = GetSelectedOcrText();
            btnCopyText.Enabled = selectedOnImage.Length > 0 || usable.Length > 0;
            detectedUrl = QrAndUrlDetector.ExtractFirstSafeHttpUrl(selectedOnImage.Length > 0 ? selectedOnImage : usable)
                ?? QrAndUrlDetector.ExtractFirstSafeHttpUrl(detectedQrPayload);
            bool hasUrl = !string.IsNullOrEmpty(detectedUrl);
            bool hasQr = !string.IsNullOrEmpty(detectedQrPayload);

            btnOpenDetectedUrl.Visible = hasUrl;
            btnCopyDetectedUrl.Visible = hasUrl;
            btnCopyQrPayload.Visible = hasQr;
            contextRow.Visible = hasUrl || hasQr;
            if (actionBar.Visible)
                actionBar.PerformLayout();
        }

        async Task RunOcrForCropAsync(Bitmap? cropSnap, Rectangle targetSelRect, int gen, CancellationToken ct)
        {
            if (cropSnap is null || overlay.IsDisposed)
                return;

            string lang = langTags[Math.Clamp(cmbLang.SelectedIndex, 0, langTags.Length - 1)];
            txtOcr.Text = L.T("Распознаю текст локально (Windows OCR)...", "Recognizing text offline (Windows OCR)...", "正在离线识别文字...");
            ocrWords = [];
            selWordAnchor = -1;
            selWordEnd = -1;
            selectingOcrText = false;
            btnCopyText.Enabled = false;
            btnSearchText.Enabled = false;
            btnTranslate.Enabled = false;
            detectedQrPayload = null;
            UpdateContextualActions();

            try
            {
                int cropW = Math.Max(1, cropSnap.Width);
                int cropH = Math.Max(1, cropSnap.Height);
                using var cloneForThread = (Bitmap)cropSnap.Clone();
                using var qrClone = (Bitmap)cropSnap.Clone();
                var qrResult = await Task.Run(() => QrAndUrlDetector.TryDecodeQr(qrClone), ct);
                var (ok, words, text, err) = await Task.Run(() => WindowsOcrBridge.RecognizeWordsWithBounds(cloneForThread, lang), ct);
                if (overlay.IsDisposed || gen != ocrGeneration || ct.IsCancellationRequested)
                    return;

                detectedQrPayload = qrResult?.Payload;
                if (ok && words.Count > 0 && targetSelRect.Width > 0 && targetSelRect.Height > 0)
                {
                    float sx = targetSelRect.Width / (float)cropW;
                    float sy = targetSelRect.Height / (float)cropH;
                    ocrWords = new List<OcrWordBox>(words.Count);
                    foreach (var w in words)
                    {
                        var mapped = new RectangleF(
                            targetSelRect.Left + w.Bounds.X * sx,
                            targetSelRect.Top + w.Bounds.Y * sy,
                            Math.Max(1f, w.Bounds.Width * sx),
                            Math.Max(1f, w.Bounds.Height * sy));
                        ocrWords.Add(new OcrWordBox(w.Text, mapped, w.LineIndex));
                    }
                    overlay.Invalidate(targetSelRect);
                }

                txtOcr.Text = ok
                    ? (string.IsNullOrWhiteSpace(text)
                        ? L.T("(Текст на выделенном фрагменте не найден — можно ввести запрос вручную или искать по картинке)",
                              "(No text detected — type a query manually or use Visual Search)",
                              "（未检测到文字 — 可手动输入或直接搜图）")
                        : text)
                    : $"[{err}]";
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                if (!overlay.IsDisposed && gen == ocrGeneration)
                    txtOcr.Text = $"[{ex.Message}]";
            }
            finally
            {
                if (!overlay.IsDisposed && gen == ocrGeneration)
                {
                    btnSearchText.Enabled = true;
                    btnTranslate.Enabled = true;
                    UpdateContextualActions();
                }
            }
        }

        string GetUsableQueryText()
        {
            string t = txtOcr.Text.Trim();
            if (t.StartsWith("(", StringComparison.Ordinal) && t.EndsWith(")", StringComparison.Ordinal))
                return "";
            if (t.StartsWith("[", StringComparison.Ordinal) && t.EndsWith("]", StringComparison.Ordinal))
                return "";
            return t;
        }

        void PositionActionBar(Rectangle sel)
        {
            actionBar.PerformLayout();
            int barW = actionBar.Width;
            int barH = actionBar.Height;
            int margin = S(10);
            int workW = GetWorkWidth();

            int x = Math.Clamp(sel.Left + (sel.Width - barW) / 2, margin, Math.Max(margin, workW - barW - margin));
            int yBelow = sel.Bottom + margin;
            int yAbove = sel.Top - barH - margin;
            int y = (yBelow + barH <= overlay.Height - margin)
                ? yBelow
                : (yAbove >= margin ? yAbove : Math.Max(margin, overlay.Height - barH - margin));
            actionBar.Location = new Point(x, y);
        }

        void ClearSelection()
        {
            ocrGeneration++;
            ocrCts?.Cancel();
            ocrCts?.Dispose();
            ocrCts = null;
            detectedUrl = null;
            detectedQrPayload = null;
            contextRow.Visible = false;
            ocrWords = [];
            selWordAnchor = -1;
            selWordEnd = -1;
            selectingOcrText = false;
            overlay.Cursor = Cursors.Cross;
            dragging = false;
            lassoPoints.Clear();
            selectionRect = Rectangle.Empty;
            actionBar.Visible = false;
            DisposeCrop();
            overlay.Invalidate();
        }

        void OpenBrowserUrl(string url)
        {
            try
            {
                Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                notifier?.Invoke(ex.Message);
            }
        }

        async Task OpenInSearchDrawerAsync(string url, string? hintStatus = null)
        {
            if (overlay.IsDisposed)
                return;

            lastDrawerUrl = url;
            lblDrawerUrl.Text = url;
            ShowSearchDrawerAnimated();
            if (!string.IsNullOrWhiteSpace(hintStatus))
            {
                lblHint.Text = hintStatus;
                RepositionHintPanel();
            }

            if (webViewHost is { IsReady: true })
            {
                webViewHost.SetVisible(true);
                webViewHost.Resize(webHostPanel.ClientRectangle);
                webViewHost.Navigate(url);
                UpdateDrawerNavButtons();
                return;
            }

            if (drawerInitializing)
            {
                webViewHost?.Navigate(url);
                return;
            }

            drawerInitializing = true;
            try
            {
                webViewHost = new NativeWebView2Host();
                webViewHost.SourceChanged += newUrl =>
                {
                    if (overlay.IsDisposed || !overlay.IsHandleCreated)
                        return;
                    try
                    {
                        overlay.BeginInvoke(() =>
                        {
                            if (overlay.IsDisposed) return;
                            lastDrawerUrl = newUrl;
                            lblDrawerUrl.Text = newUrl;
                            UpdateDrawerNavButtons();
                        });
                    }
                    catch
                    {
                    }
                };

                bool ok = await webViewHost.InitializeAsync(webHostPanel.Handle, webHostPanel.ClientRectangle, url);
                if (overlay.IsDisposed)
                    return;

                if (!ok)
                {
                    webViewHost.Dispose();
                    webViewHost = null;
                    CloseSearchDrawer();
                    OpenBrowserUrl(url);
                }
                else
                {
                    webViewHost.Resize(webHostPanel.ClientRectangle);
                    UpdateDrawerNavButtons();
                }
            }
            finally
            {
                drawerInitializing = false;
            }
        }

        webHostPanel.Resize += (_, _) =>
        {
            if (webViewHost is { IsReady: true })
                webViewHost.Resize(webHostPanel.ClientRectangle);
        };

        bool syncingLang = false;

        void HandleOcrLanguageSelected(string selectedTag)
        {
            HardwareSettings.CircleSearchOcrLang = selectedTag;

            if (selectedTag.StartsWith("zh", StringComparison.OrdinalIgnoreCase) && !WindowsOcrBridge.HasChineseOcrSupport())
            {
                if (WindowsOcrBridge.PromptInstallChineseOcrPack(overlay))
                {
                    closeAllOverlays();
                    return;
                }
            }

            if (croppedBitmap is not null && actionBar.Visible)
            {
                ocrGeneration++;
                ocrCts?.Cancel();
                ocrCts?.Dispose();
                ocrCts = new CancellationTokenSource();
                _ = RunOcrForCropAsync(croppedBitmap, selectionRect, ocrGeneration, ocrCts.Token);
            }
            if (translatedBoxes.Count > 0)
                _ = TranslateRegionInPlaceAsync(activeTranslateRegion);
        }

        cmbLang.SelectedIndexChanged += (_, _) =>
        {
            if (syncingLang)
                return;
            if (cmbLang.SelectedIndex >= 0 && cmbLang.SelectedIndex < langTags.Length)
                HandleOcrLanguageSelected(langTags[cmbLang.SelectedIndex]);
        };
        txtOcr.TextChanged += (_, _) => UpdateContextualActions();
        cmbEngine.SelectedIndexChanged += (_, _) =>
        {
            if (cmbEngine.SelectedIndex >= 0 && cmbEngine.SelectedIndex < engineIds.Length)
                HardwareSettings.CircleSearchEngine = engineIds[cmbEngine.SelectedIndex];
        };

        btnRetry.Click += (_, _) => ClearSelection();
        btnCancel.Click += (_, _) => closeAllOverlays();
        btnCloseTop.Click += (_, _) => closeAllOverlays();
        btnCloseDrawer.Click += (_, _) => CloseSearchDrawer();
        btnBack.Click += (_, _) => webViewHost?.GoBack();
        btnForward.Click += (_, _) => webViewHost?.GoForward();
        btnReload.Click += (_, _) => webViewHost?.Reload();
        btnOpenExternal.Click += (_, _) =>
        {
            string url = webViewHost is { IsReady: true } ? webViewHost.CurrentUrl : lastDrawerUrl;
            closeAllOverlays();
            OpenBrowserUrl(url);
        };

        btnOpenDetectedUrl.Click += (_, _) =>
        {
            if (string.IsNullOrEmpty(detectedUrl))
                return;
            string url = detectedUrl;
            closeAllOverlays();
            OpenBrowserUrl(url);
        };
        btnCopyDetectedUrl.Click += (_, _) =>
        {
            if (string.IsNullOrEmpty(detectedUrl))
                return;
            if (TrySetClipboardTextSafe(detectedUrl))
                notifier?.Invoke(L.T("Ссылка скопирована в буфер обмена.", "Link copied to clipboard.", "链接已复制到剪贴板。"));
            else
                notifier?.Invoke(L.T("Не удалось скопировать ссылку: буфер обмена занят.", "Clipboard is busy — could not copy link.", "剪贴板被占用，无法复制链接。"));
        };
        btnCopyQrPayload.Click += (_, _) =>
        {
            if (string.IsNullOrEmpty(detectedQrPayload))
                return;
            if (TrySetClipboardTextSafe(detectedQrPayload))
                notifier?.Invoke(L.T("Содержимое QR скопировано в буфер обмена.", "QR content copied to clipboard.", "二维码内容已复制到剪贴板。"));
            else
                notifier?.Invoke(L.T("Не удалось скопировать QR: буфер обмена занят.", "Clipboard is busy — could not copy QR.", "剪贴板被占用，无法复制二维码。"));
        };

        btnTranslateScreen.Click += (_, _) =>
        {
            liveZonePickMode = false;
            ClearSelection();
            _ = TranslateRegionInPlaceAsync(null);
        };

        btnTargetLang.Click += (_, _) =>
        {
            string next = GetNextTargetLang(HardwareSettings.CircleSearchTranslateTarget);
            HardwareSettings.CircleSearchTranslateTarget = next;
            btnTargetLang.Text = GetTargetLangBadge(next);
            RepositionHintPanel();
            if (translatedBoxes.Count > 0)
                _ = TranslateRegionInPlaceAsync(activeTranslateRegion);
        };

        btnToggleOriginal.Click += (_, _) =>
        {
            if (translatedBoxes.Count == 0)
                return;
            showTranslatedOverlay = !showTranslatedOverlay;
            UpdateToggleButtonText();
            overlay.Invalidate();
        };

        btnCopyTranslated.Click += (_, _) =>
        {
            if (translatedBoxes.Count == 0)
                return;
            string joined = string.Join(Environment.NewLine, translatedBoxes.Select(b => b.TranslatedText));
            if (TrySetClipboardTextSafe(joined))
                notifier?.Invoke(L.T("Перевод экрана скопирован в буфер обмена.", "Screen translation copied to clipboard.", "屏幕译文已复制到剪贴板。"));
            else
                notifier?.Invoke(L.T("Не удалось скопировать текст: буфер обмена занят.", "Clipboard is busy — could not copy.", "剪贴板被占用，无法复制。"));
        };

        void DoCopyTextOnly()
        {
            string selected = GetSelectedOcrText();
            string q = selected.Length > 0 ? selected : GetUsableQueryText();
            if (q.Length == 0) return;
            if (!TrySetClipboardTextSafe(q))
            {
                notifier?.Invoke(L.T("Не удалось скопировать текст: буфер обмена занят.", "Clipboard is busy — could not copy.", "剪贴板被占用，无法复制。"));
                return;
            }
            if (searchDrawer.Visible)
            {
                actionBar.Visible = false;
                lblHint.Text = L.T(
                    "✓ Текст скопирован — можно выделить другой фрагмент",
                    "✓ Text copied — select another area or Esc",
                    "✓ 已复制文字 — 可继续框选其他区域");
                RepositionHintPanel();
            }
            else
            {
                closeAllOverlays();
                notifier?.Invoke(selected.Length > 0
                    ? L.T("Выделенный текст скопирован в буфер обмена.", "Selected text copied to clipboard.", "已复制选中的文字。")
                    : L.T("Текст с экрана скопирован в буфер обмена.", "Screen text copied to clipboard.", "屏幕文字已复制到剪贴板。"));
            }
        }

        void DoCopyImageOnly()
        {
            if (croppedBitmap is null) return;
            var (copied, savedPath) = CopyAndOptionallySave(
                HardwareSettings.CircleSearchSaveImageToScreenshots,
                () => TrySetClipboardImageSafe(croppedBitmap),
                () => TrySaveBitmapToScreenshots(croppedBitmap));
            if (!copied)
            {
                notifier?.Invoke(L.T("Не удалось скопировать изображение: буфер обмена занят.", "Clipboard is busy — could not copy image.", "剪贴板被占用，无法复制图片。"));
                return;
            }
            if (searchDrawer.Visible)
            {
                actionBar.Visible = false;
                lblHint.Text = savedPath is not null
                    ? L.T($"✓ Скопировано и сохранено: {savedPath}", $"✓ Copied & saved: {savedPath}", $"✓ 已复制并保存：{savedPath}")
                    : L.T(
                        "✓ Картинка скопирована — можно выделить ещё фрагмент",
                        "✓ Image copied — select another region or Esc",
                        "✓ 已复制图片 — 可继续框选");
                RepositionHintPanel();
            }
            else
            {
                closeAllOverlays();
                if (savedPath is null)
                    notifier?.Invoke(L.T("Выделенный фрагмент скопирован в буфер обмена.", "Selected region copied to clipboard.", "选区截图已复制到剪贴板。"));
            }
            if (savedPath is not null)
            {
                ToastPopup.Show(
                    L.T("Снимок скопирован и сохранён", "Screenshot copied & saved", "截图已复制并保存"),
                    savedPath,
                    ToastIconKind.Screenshot,
                    durationMs: 5000);
            }
            else if (HardwareSettings.CircleSearchSaveImageToScreenshots)
            {
                notifier?.Invoke(L.T("Картинка скопирована, но сохранить PNG в папку не удалось.", "Image copied, but saving PNG to folder failed.", "图片已复制，但保存 PNG 失败。"));
            }
        }

        void DoSavePng()
        {
            if (croppedBitmap is null) return;
            string? savedPath = TrySaveBitmapToScreenshots(croppedBitmap);
            if (savedPath is null)
            {
                notifier?.Invoke(L.T("Не удалось сохранить снимок в папку скриншотов.", "Could not save screenshot to folder.", "无法保存截图到文件夹。"));
                return;
            }
            if (searchDrawer.Visible)
            {
                actionBar.Visible = false;
                lblHint.Text = L.T($"✓ Сохранено: {savedPath}", $"✓ Saved: {savedPath}", $"✓ 已保存：{savedPath}");
                RepositionHintPanel();
            }
            else
            {
                closeAllOverlays();
            }
            ToastPopup.Show(
                L.T("Снимок сохранён", "Screenshot saved", "截图已保存"),
                savedPath,
                ToastIconKind.Screenshot,
                durationMs: 5500);
        }

        void DoSearchText()
        {
            string q = GetUsableQueryText();
            if (q.Length == 0) return;
            string eng = ResolveEffectiveSearchEngine();
            actionBar.Visible = false;
            _ = OpenInSearchDrawerAsync(
                BuildTextSearchUrl(q, eng),
                L.T(
                    "Поиск открыт справа — можно выделить ещё текст или Esc",
                    "Search opened on right — circle more text or Esc",
                    "已在右侧打开搜索 — 可继续框选或按 Esc"));
        }

        void DoTranslateInPlace()
        {
            if (selectionRect.Width < 12 || selectionRect.Height < 12)
                return;
            var region = selectionRect;
            actionBar.Visible = false;
            _ = TranslateRegionInPlaceAsync(region);
        }

        void DoTranslateWeb()
        {
            string q = GetUsableQueryText();
            if (q.Length == 0) return;
            string eng = ResolveEffectiveSearchEngine();
            actionBar.Visible = false;
            _ = OpenInSearchDrawerAsync(BuildTranslateUrl(q, eng));
        }

        miTranslateInPlace.Click += (_, _) => DoTranslateInPlace();
        miTranslateWeb.Click += (_, _) => DoTranslateWeb();

        btnCopyImage.Click += (_, _) => DoCopyImageOnly();
        btnCopyText.Click += (_, _) => DoCopyTextOnly();
        btnSave.Click += (_, _) => DoSavePng();
        btnSearchText.Click += (_, _) => DoSearchText();
        btnTranslate.Click += (_, _) =>
        {
            var pt = btnTranslate.PointToClient(Cursor.Position);
            if (pt.X >= btnTranslate.Width - S(22))
                translateMenu.Show(btnTranslate, new Point(0, btnTranslate.Height));
            else
                DoTranslateInPlace();
        };
        btnLiveSelection.Click += (_, _) =>
        {
            if (selectionRect.Width < 20 || selectionRect.Height < 20)
                return;
            StartLiveZoneSession(selectionRect);
        };
        btnSearchImage.Click += (_, _) =>
        {
            if (croppedBitmap is null) return;
            if (!TrySetClipboardImageSafe(croppedBitmap))
            {
                notifier?.Invoke(L.T("Не удалось скопировать фрагмент: буфер обмена занят.", "Clipboard is busy — could not copy image.", "剪贴板被占用，无法复制截图。"));
                return;
            }
            string eng = ResolveEffectiveSearchEngine();
            actionBar.Visible = false;
            _ = OpenInSearchDrawerAsync(
                BuildImageSearchUrl(eng),
                L.T(
                    "Фрагмент в буфере — нажмите Ctrl+V в окне поиска справа (ничего не отправлялось само)",
                    "Crop in clipboard — press Ctrl+V in search pane on right (nothing uploaded automatically)",
                    "截图已复制 — 请在右侧搜索框按 Ctrl+V（未自动上传）"));
        };

        overlay.MouseEnter += (_, _) =>
        {
            if (!anyMonitorBusy() && !isActiveMonitor(overlay))
                setActiveMonitor(overlay, false);
        };

        var selectionContextMenu = new ContextMenuStrip { Font = overlayFont, ShowImageMargin = false };
        bool pendingContextMenu = false;

        void SelectAllOcrWords()
        {
            if (ocrWords.Count == 0)
                return;
            selWordAnchor = 0;
            selWordEnd = ocrWords.Count - 1;
            selectingOcrText = false;
            UpdateContextualActions();
            overlay.Invalidate(selectionRect);
        }

        void ShowSelectionContextMenu(Point clientPoint)
        {
            var pal = ThemePalette.Current;
            selectionContextMenu.Renderer = new ToolStripProfessionalRenderer(new ThemedMenuColorTable());
            selectionContextMenu.BackColor = pal.Surface;
            selectionContextMenu.ForeColor = pal.Foreground;
            selectionContextMenu.Items.Clear();

            bool hasSelected = GetSelectedOcrText().Length > 0;
            bool hasRecognized = ocrWords.Count > 0 || GetUsableQueryText().Length > 0;
            bool alsoSave = HardwareSettings.CircleSearchSaveImageToScreenshots;

            foreach (var kind in BuildSelectionContextMenuSpec(hasSelected, hasRecognized, alsoSave))
            {
                if (kind == SelectionMenuItemKind.Separator)
                {
                    selectionContextMenu.Items.Add(new ToolStripSeparator());
                    continue;
                }

                string label = kind switch
                {
                    SelectionMenuItemKind.CopySelectedText => L.T("📝 Копировать текст", "📝 Copy text", "📝 复制文字"),
                    SelectionMenuItemKind.SelectAllText => L.T("▤ Выделить весь текст", "▤ Select all text", "▤ 全选文字"),
                    SelectionMenuItemKind.CopyAllText => L.T("📝 Копировать весь текст", "📝 Copy all text", "📝 复制全部文字"),
                    SelectionMenuItemKind.CopyAndSaveImage => GetCopyImageButtonText(true),
                    SelectionMenuItemKind.CopyImage => GetCopyImageButtonText(false),
                    SelectionMenuItemKind.SavePng => L.T("💾 Сохранить", "💾 Save PNG", "💾 保存 PNG"),
                    _ => ""
                };
                var item = new ToolStripMenuItem(label)
                {
                    ForeColor = pal.Foreground,
                    BackColor = pal.Surface
                };
                switch (kind)
                {
                    case SelectionMenuItemKind.CopySelectedText:
                        item.Click += (_, _) => DoCopyTextOnly();
                        break;
                    case SelectionMenuItemKind.SelectAllText:
                        item.Click += (_, _) => SelectAllOcrWords();
                        break;
                    case SelectionMenuItemKind.CopyAllText:
                        item.Click += (_, _) =>
                        {
                            string allText = ocrWords.Count > 0
                                ? WindowsOcrBridge.SelectOcrWordsText(ocrWords, 0, ocrWords.Count - 1)
                                : GetUsableQueryText();
                            if (allText.Length == 0)
                                return;
                            if (!TrySetClipboardTextSafe(allText))
                            {
                                notifier?.Invoke(L.T("Не удалось скопировать текст: буфер обмена занят.", "Clipboard is busy — could not copy.", "剪贴板被占用，无法复制。"));
                                return;
                            }
                            if (searchDrawer.Visible)
                            {
                                actionBar.Visible = false;
                                lblHint.Text = L.T("✓ Текст скопирован — можно выделить другой фрагмент", "✓ Text copied — select another area or Esc", "✓ 已复制文字 — 可继续框选其他区域");
                                RepositionHintPanel();
                            }
                            else
                            {
                                closeAllOverlays();
                                notifier?.Invoke(L.T("Текст с экрана скопирован в буфер обмена.", "Screen text copied to clipboard.", "屏幕文字已复制到剪贴板。"));
                            }
                        };
                        break;
                    case SelectionMenuItemKind.CopyImage:
                    case SelectionMenuItemKind.CopyAndSaveImage:
                        item.Click += (_, _) => DoCopyImageOnly();
                        break;
                    case SelectionMenuItemKind.SavePng:
                        item.Click += (_, _) => DoSavePng();
                        break;
                }
                selectionContextMenu.Items.Add(item);
            }

            selectionContextMenu.Show(overlay, clientPoint);
        }

        overlay.MouseDown += (_, e) =>
        {
            if (e.Button != MouseButtons.Left && e.Button != MouseButtons.Right)
                return;
            setActiveMonitor(overlay, true);
            if (!overlay.IsDisposed && overlay.IsHandleCreated)
            {
                SetForegroundWindow(overlay.Handle);
                overlay.Activate();
            }
            if (ShouldStayInSelectionOnMouseDown(actionBar.Visible, translatedBoxes.Count > 0, selectionRect, e.Location))
            {
                if (e.Button == MouseButtons.Right)
                {
                    pendingContextMenu = true;
                    return;
                }
                if (ocrWords.Count > 0)
                {
                    int hitWord = WindowsOcrBridge.HitTestOcrWord(ocrWords, e.Location, pad: 10f);
                    if (hitWord < 0)
                        hitWord = WindowsOcrBridge.HitTestOcrWordOrNearest(ocrWords, e.Location, pad: 10f);
                    if (hitWord >= 0)
                    {
                        selectingOcrText = true;
                        selWordAnchor = hitWord;
                        selWordEnd = hitWord;
                        overlay.Cursor = Cursors.IBeam;
                        overlay.Invalidate(selectionRect);
                    }
                }
                // Inside the existing selection frame, clicks never reset the crop.
                return;
            }

            ClearTranslationState();
            actionBar.Visible = false;
            ocrWords = [];
            selWordAnchor = -1;
            selWordEnd = -1;
            selectingOcrText = false;
            overlay.Cursor = Cursors.Cross;
            DisposeCrop();
            dragging = true;
            rectMode = e.Button == MouseButtons.Right || Control.ModifierKeys.HasFlag(Keys.Shift);
            lassoPoints.Clear();
            lassoPoints.Add(e.Location);
            rectStart = e.Location;
            rectEnd = e.Location;
            selectionRect = Rectangle.Empty;
            overlay.Invalidate();
        };

        overlay.MouseMove += (_, e) =>
        {
            if (selectingOcrText && ocrWords.Count > 0)
            {
                int nextEnd = WindowsOcrBridge.HitTestOcrWordOrNearest(ocrWords, e.Location, pad: 10f);
                if (nextEnd >= 0 && nextEnd != selWordEnd)
                {
                    selWordEnd = nextEnd;
                    overlay.Invalidate(selectionRect);
                }
                return;
            }
            if (!dragging)
            {
                Cursor desired = (actionBar.Visible && translatedBoxes.Count == 0 && ocrWords.Count > 0
                    && selectionRect.Contains(e.Location)
                    && WindowsOcrBridge.HitTestOcrWord(ocrWords, e.Location, pad: 10f) >= 0)
                    ? Cursors.IBeam
                    : Cursors.Cross;
                if (overlay.Cursor != desired)
                    overlay.Cursor = desired;
                return;
            }
            var dragBounds = new Size(GetWorkWidth(), overlay.ClientSize.Height);
            if (rectMode || liveZonePickMode)
            {
                rectEnd = e.Location;
                selectionRect = ComputeSelectionBounds([rectStart, rectEnd], dragBounds);
            }
            else
            {
                if (lassoPoints.Count == 0
                    || Math.Abs(lassoPoints[^1].X - e.X) + Math.Abs(lassoPoints[^1].Y - e.Y) >= 4)
                {
                    lassoPoints.Add(e.Location);
                }
                selectionRect = ComputeSelectionBounds(lassoPoints, dragBounds);
            }
            overlay.Invalidate();
        };

        overlay.MouseDoubleClick += (_, e) =>
        {
            if (e.Button != MouseButtons.Left
                || !ShouldStayInSelectionOnMouseDown(actionBar.Visible, translatedBoxes.Count > 0, selectionRect, e.Location)
                || ocrWords.Count == 0)
            {
                return;
            }
            int hitWord = WindowsOcrBridge.HitTestOcrWord(ocrWords, e.Location, pad: 10f);
            if (hitWord < 0)
                hitWord = WindowsOcrBridge.HitTestOcrWordOrNearest(ocrWords, e.Location, pad: 10f);
            if (hitWord >= 0)
            {
                selectingOcrText = false;
                selWordAnchor = hitWord;
                selWordEnd = hitWord;
                UpdateContextualActions();
                overlay.Invalidate(selectionRect);
            }
        };

        overlay.MouseUp += (_, e) =>
        {
            if (pendingContextMenu && e.Button == MouseButtons.Right)
            {
                pendingContextMenu = false;
                if (ShouldStayInSelectionOnMouseDown(actionBar.Visible, translatedBoxes.Count > 0, selectionRect, e.Location))
                    ShowSelectionContextMenu(e.Location);
                return;
            }
            if (selectingOcrText)
            {
                selectingOcrText = false;
                UpdateContextualActions();
                overlay.Invalidate(selectionRect);
                return;
            }
            if (!dragging) return;
            dragging = false;

            if (liveZonePickMode)
            {
                if (selectionRect.Width < 20 || selectionRect.Height < 20)
                {
                    ClearSelection();
                    return;
                }
                liveZonePickMode = false;
                StartLiveZoneSession(selectionRect);
                return;
            }

            Rectangle bmpSel = MapClientRectToBitmapRect(selectionRect, overlay.ClientSize, screenshot.Size);
            if (bmpSel.Width < 12 || bmpSel.Height < 12)
            {
                ClearSelection();
                return;
            }

            DisposeCrop();
            croppedBitmap = screenshot.Clone(bmpSel, PixelFormat.Format32bppArgb);
            PositionActionBar(selectionRect);
            actionBar.Visible = true;
            overlay.Invalidate();

            ocrGeneration++;
            ocrCts?.Cancel();
            ocrCts?.Dispose();
            ocrCts = new CancellationTokenSource();
            _ = RunOcrForCropAsync(croppedBitmap, selectionRect, ocrGeneration, ocrCts.Token);
        };

        overlay.Paint += (_, e) =>
        {
            var dstRect = new Rectangle(0, 0, overlay.ClientSize.Width, overlay.ClientSize.Height);
            var srcRect = new Rectangle(0, 0, screenshot.Width, screenshot.Height);
            if (translatedBoxes.Count > 0)
            {
                if (showTranslatedOverlay)
                    ScreenTranslateService.DrawTranslatedOverlay(e.Graphics, screenshot, translatedBoxes, overlay.ClientSize);
                else
                    e.Graphics.DrawImage(screenshot, dstRect, srcRect, GraphicsUnit.Pixel);
            }
            else
            {
                e.Graphics.DrawImage(screenshot, dstRect, srcRect, GraphicsUnit.Pixel);
                using (var dim = new SolidBrush(Color.FromArgb(118, 8, 12, 20)))
                    e.Graphics.FillRectangle(dim, overlay.ClientRectangle);
            }

            if (selectionRect.Width >= 2 && selectionRect.Height >= 2)
            {
                if (translatedBoxes.Count == 0)
                {
                    var bmpSel = MapClientRectToBitmapRect(selectionRect, overlay.ClientSize, screenshot.Size);
                    if (bmpSel.Width >= 2 && bmpSel.Height >= 2)
                        e.Graphics.DrawImage(screenshot, selectionRect, bmpSel, GraphicsUnit.Pixel);
                }
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;

                var accent = ThemePalette.Current.Accent;
                if (translatedBoxes.Count == 0 && ocrWords.Count > 0 && !dragging)
                {
                    int lo = selWordAnchor >= 0 && selWordEnd >= 0 ? Math.Min(selWordAnchor, selWordEnd) : -1;
                    int hi = selWordAnchor >= 0 && selWordEnd >= 0 ? Math.Max(selWordAnchor, selWordEnd) : -1;
                    using var wordTint = new SolidBrush(Color.FromArgb(18, 255, 255, 255));
                    using var selFill = new SolidBrush(Color.FromArgb(105, accent.R, accent.G, accent.B));
                    using var selBorder = new Pen(Color.FromArgb(200, accent.R, accent.G, accent.B), 1f);
                    for (int i = 0; i < ocrWords.Count; i++)
                    {
                        var r = ocrWords[i].Bounds;
                        if (i >= lo && i <= hi)
                        {
                            e.Graphics.FillRectangle(selFill, r);
                            e.Graphics.DrawRectangle(selBorder, r.X, r.Y, r.Width, r.Height);
                        }
                        else if (lo < 0)
                        {
                            e.Graphics.FillRectangle(wordTint, r);
                        }
                    }
                }
                if (!rectMode && !liveZonePickMode && lassoPoints.Count >= 3 && dragging)
                {
                    using var lassoPen = new Pen(accent, S(3))
                    {
                        LineJoin = LineJoin.Round,
                        StartCap = LineCap.Round,
                        EndCap = LineCap.Round
                    };
                    e.Graphics.DrawLines(lassoPen, lassoPoints.ToArray());
                }
                else if (translatedBoxes.Count == 0 || dragging)
                {
                    using var boxPen = new Pen(accent, S(2));
                    e.Graphics.DrawRectangle(boxPen, selectionRect);
                }
            }
        };

        overlay.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Escape)
            {
                e.Handled = true;
                if (liveZonePickMode)
                {
                    liveZonePickMode = false;
                    ClearSelection();
                    lblHint.Text = defaultHintText;
                    RepositionHintPanel();
                    return;
                }
                if (searchDrawer.Visible)
                {
                    CloseSearchDrawer();
                    return;
                }
                closeAllOverlays();
                return;
            }

            if (e.Control && e.KeyCode == Keys.C && actionBar.Visible && ShouldRouteCtrlCToOverlay(txtOcr.Focused, txtOcr.SelectionLength))
            {
                e.Handled = true;
                e.SuppressKeyPress = true;
                if (GetSelectedOcrText().Length > 0 || (txtOcr.Focused && GetUsableQueryText().Length > 0))
                    DoCopyTextOnly();
                else
                    DoCopyImageOnly();
                return;
            }

            if (e.Control && e.KeyCode == Keys.S && actionBar.Visible && croppedBitmap is not null)
            {
                e.Handled = true;
                e.SuppressKeyPress = true;
                DoSavePng();
                return;
            }

            if (e.KeyCode == Keys.Enter && actionBar.Visible && ShouldTriggerSearchOnEnter(txtOcr.Focused, e.Control))
            {
                e.Handled = true;
                e.SuppressKeyPress = true;
                DoSearchText();
                return;
            }

            if (txtOcr.Focused)
                return;

            if (e.KeyCode == Keys.T)
            {
                e.Handled = true;
                if (translatedBoxes.Count == 0 && actionBar.Visible && selectionRect.Width >= 12 && selectionRect.Height >= 12)
                {
                    DoTranslateInPlace();
                }
                else if (translatedBoxes.Count == 0)
                {
                    ClearSelection();
                    _ = TranslateRegionInPlaceAsync(null);
                }
                else
                {
                    showTranslatedOverlay = !showTranslatedOverlay;
                    UpdateToggleButtonText();
                    overlay.Invalidate();
                }
            }
            else if (e.KeyCode == Keys.Space && translatedBoxes.Count > 0)
            {
                e.Handled = true;
                showTranslatedOverlay = !showTranslatedOverlay;
                UpdateToggleButtonText();
                overlay.Invalidate();
            }
        };

        overlay.FormClosed += (_, _) =>
        {
            static void SafeDispose(Action action)
            {
                try { action(); } catch { }
            }

            ocrGeneration++;
            SafeDispose(() => { ocrCts?.Cancel(); ocrCts?.Dispose(); ocrCts = null; });
            SafeDispose(() => { translateCts?.Cancel(); translateCts?.Dispose(); translateCts = null; });
            SafeDispose(() => { drawerAnimTimer?.Stop(); drawerAnimTimer?.Dispose(); drawerAnimTimer = null; });
            SafeDispose(() => { webViewHost?.Dispose(); webViewHost = null; });
            SafeDispose(() => overlayTip.Dispose());
            SafeDispose(() => translateMenu.Dispose());
            SafeDispose(() => selectionContextMenu.Dispose());
            SafeDispose(DisposeCrop);
            SafeDispose(screenshot.Dispose);
            SafeDispose(overlayFont.Dispose);
            _activeOverlays.Remove(overlay);
            SafeDispose(overlay.Dispose);
            if (!_closingOverlays)
                closeAllOverlays();
        };

        return new MonitorOverlaySession
        {
            Overlay = overlay,
            IsBusy = () => dragging || selectingOcrText || liveZonePickMode || actionBar.Visible || searchDrawer.Visible || translatedBoxes.Count > 0,
            HasDrawerOpen = () => searchDrawer.Visible,
            SetHintVisible = visible =>
            {
                if (overlay.IsDisposed || hintPanel.IsDisposed)
                    return;
                hintPanel.Visible = visible;
                if (visible)
                {
                    RepositionHintPanel();
                    hintPanel.BringToFront();
                }
            },
            ClearSelectionForSiblingSwitch = () =>
            {
                if (!overlay.IsDisposed)
                    ClearSelection();
            },
            SyncSharedOptionsFromSettings = () =>
            {
                if (overlay.IsDisposed)
                    return;
                btnTargetLang.Text = GetTargetLangBadge(HardwareSettings.CircleSearchTranslateTarget);
                syncingLang = true;
                try
                {
                    int langIdx = Math.Max(0, Array.IndexOf(langTags, HardwareSettings.CircleSearchOcrLang));
                    if (cmbLang.SelectedIndex != langIdx)
                        cmbLang.SelectedIndex = langIdx;
                }
                finally { syncingLang = false; }
                int engIdx = Math.Max(0, Array.IndexOf(engineIds, HardwareSettings.CircleSearchEngine));
                if (cmbEngine.SelectedIndex != engIdx)
                    cmbEngine.SelectedIndex = engIdx;
                cbAlsoSaveOnCopy.Checked = HardwareSettings.CircleSearchSaveImageToScreenshots;
                SyncSaveButtonState(btnCopyImage, btnSave, cbAlsoSaveOnCopy.Checked);
                actionBar.PerformLayout();
                RepositionHintPanel();
            }
        };
    }

    internal static bool ShouldRouteCtrlCToOverlay(bool txtOcrFocused, int selectionLength)
        => !(txtOcrFocused && selectionLength > 0);

    internal static bool ShouldTriggerSearchOnEnter(bool txtOcrFocused, bool ctrlDown)
        => !txtOcrFocused || ctrlDown;

    internal static string GetTargetLangBadge(string? targetLang) =>
        ScreenTranslateService.NormalizeTargetLang(targetLang) switch
        {
            "en" => "→ EN",
            "zh-CN" => "→ 中文",
            _ => "→ RU"
        };

    internal static string GetNextTargetLang(string? current) =>
        ScreenTranslateService.NormalizeTargetLang(current) switch
        {
            "ru" => "en",
            "en" => "zh-CN",
            _ => "ru"
        };

    internal static string GetOcrLangBadge(string? ocrLang) =>
        ocrLang?.Trim().ToLowerInvariant() switch
        {
            "ru" => "OCR: RU",
            "en-us" or "en" => "OCR: EN",
            "zh-hans-cn" or "zh-hans" or "zh-cn" or "zh" => "OCR: 中文",
            _ => L.T("OCR: Авто", "OCR: Auto", "OCR：自动")
        };

    internal static string GetNextOcrLang(string? current) =>
        current?.Trim().ToLowerInvariant() switch
        {
            "auto" or "" or null => "ru",
            "ru" => "en-US",
            "en-us" or "en" => "zh-Hans-CN",
            _ => "auto"
        };

    internal Form BuildHotkeyPickerFormForTest()
        => CreateHotkeyPickerForm(owner: null, out _);

    private Form CreateHotkeyPickerForm(IWin32Window? owner, out Func<(uint Mods, uint Key)> getPickedCombo)
    {
        uint pickedMod = !HardwareSettings.HasCustomCircleSearchHotkey && _activeMods != 0 && _activeKey != 0
            ? _activeMods
            : HardwareSettings.CircleSearchHotkeyModifiers;
        uint pickedKey = !HardwareSettings.HasCustomCircleSearchHotkey && _activeMods != 0 && _activeKey != 0
            ? _activeKey
            : HardwareSettings.CircleSearchHotkeyKey;

        var form = new Form
        {
            Text = L.T("Хоткей «Обведи и найди»", "Circle to Search hotkey", "画圈搜索快捷键"),
            FormBorderStyle = FormBorderStyle.FixedDialog,
            StartPosition = owner is null ? FormStartPosition.CenterScreen : FormStartPosition.CenterParent,
            MaximizeBox = false,
            MinimizeBox = false,
            TopMost = true,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            KeyPreview = true
        };
        form.Padding = ThemePalette.ScalePadding(form, 14);

        var root = new TableLayoutPanel
        {
            ColumnCount = 1,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Fill
        };
        root.Controls.Add(new Label
        {
            Text = L.T("Нажмите сочетание (Ctrl / Alt / Shift + клавиша):", "Press shortcut (Ctrl / Alt / Shift + key):", "请按下组合键（Ctrl / Alt / Shift + 按键）："),
            AutoSize = true,
            Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 8)
        });

        var box = new TextBox
        {
            Width = ThemePalette.Scale(form, 320),
            ReadOnly = true,
            TextAlign = HorizontalAlignment.Center,
            Font = ThemePalette.TitleFont,
            Text = ClipboardHistoryService.FormatCombo(pickedMod, pickedKey),
            Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 6)
        };
        var lblStatus = new Label
        {
            AutoSize = true,
            Font = ThemePalette.SmallFont,
            MaximumSize = new Size(ThemePalette.Scale(form, 320), 0),
            Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 10)
        };

        var btns = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, WrapContents = true, AutoSize = true, MaximumSize = new Size(ThemePalette.Scale(form, 420), 0) };
        var btnSave = new Button { Text = L.T("Сохранить", "Save", "保存"), Tag = "primary", AutoSize = true, Padding = ThemePalette.ScalePadding(form, 12, 3, 12, 3), Margin = ThemePalette.ScalePadding(form, 0, 0, 8, 6), DialogResult = DialogResult.OK };
        var btnDisable = new Button { Text = L.T("Отключить", "Disable", "禁用"), AutoSize = true, Padding = ThemePalette.ScalePadding(form, 10, 3, 10, 3), Margin = ThemePalette.ScalePadding(form, 0, 0, 8, 6) };
        var btnShortcut = new Button { Text = L.T("📌 Ярлык на панель задач", "📌 Taskbar shortcut", "📌 任务栏快捷方式"), AutoSize = true, Padding = ThemePalette.ScalePadding(form, 10, 3, 10, 3), Margin = ThemePalette.ScalePadding(form, 0, 0, 8, 6) };
        var btnCancel = new Button { Text = L.T("Отмена", "Cancel", "取消"), AutoSize = true, Padding = ThemePalette.ScalePadding(form, 10, 3, 10, 3), Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 6), DialogResult = DialogResult.Cancel };
        btns.Controls.AddRange([btnSave, btnDisable, btnShortcut, btnCancel]);

        void UpdateStatus()
        {
            if (pickedMod == 0 || pickedKey == 0)
            {
                lblStatus.Text = L.T("Хоткей будет отключён.", "Hotkey will be disabled.", "快捷键将被禁用。");
                lblStatus.Tag = "muted";
                btnSave.Enabled = true;
            }
            else
            {
                var check = CustomHotkeyManager.ValidateCandidateHotkey(
                    pickedMod,
                    pickedKey,
                    "circle",
                    (m, k) => (_hotkeyRegistered && (m & 0x000Fu) == (_activeMods & 0x000Fu) && k == _activeKey)
                        || ProbeHotkeyAvailability(m, k));
                lblStatus.Text = CustomHotkeyManager.FormatValidationMessage(check);
                lblStatus.Tag = check.HasConflict ? "danger" : "success";
                btnSave.Enabled = check.Kind is CustomHotkeyManager.HotkeyConflictKind.None
                    or CustomHotkeyManager.HotkeyConflictKind.OccupiedByOtherApp;
            }
            ThemePalette.Apply(lblStatus);
            if (form.IsHandleCreated)
                ThemePalette.EnsureFormFitsContent(form);
        }

        btnShortcut.Click += (_, _) => CircleSearchShortcutService.CreateAndRevealShortcut(_notify);

        btnDisable.Click += (_, _) =>
        {
            pickedMod = 0;
            pickedKey = 0;
            box.Text = L.T("Выкл", "Off", "关闭");
            UpdateStatus();
        };

        form.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Escape && !e.Control && !e.Alt && !e.Shift)
            {
                e.SuppressKeyPress = true;
                e.Handled = true;
                form.DialogResult = DialogResult.Cancel;
                form.Close();
                return;
            }
            if (e.KeyCode == Keys.Return && !e.Control && !e.Alt && !e.Shift)
            {
                e.SuppressKeyPress = true;
                e.Handled = true;
                if (btnSave.Enabled)
                {
                    form.DialogResult = DialogResult.OK;
                    form.Close();
                }
                return;
            }

            e.SuppressKeyPress = true;
            e.Handled = true;
            if (e.KeyCode is Keys.ControlKey or Keys.ShiftKey or Keys.Menu or Keys.LWin or Keys.RWin)
                return;

            uint mod = 0;
            if (e.Control) mod |= ModControl;
            if (e.Alt) mod |= ModAlt;
            if (e.Shift) mod |= ModShift;
            if (mod == 0)
            {
                box.Text = L.T("Нужен Ctrl, Alt или Shift", "Requires Ctrl, Alt or Shift", "需要 Ctrl、Alt 或 Shift");
                return;
            }

            pickedMod = mod;
            pickedKey = (uint)e.KeyCode;
            box.Text = ClipboardHistoryService.FormatCombo(pickedMod, pickedKey);
            UpdateStatus();
        };

        root.Controls.Add(box);
        root.Controls.Add(lblStatus);
        root.Controls.Add(btns);
        form.Controls.Add(root);
        form.AcceptButton = btnSave;
        form.CancelButton = btnCancel;
        UpdateStatus();
        ThemePalette.Apply(form);
        ThemePalette.ClampFormToWorkingArea(form);
        form.Shown += (_, _) => ThemePalette.EnsureFormFitsContent(form);
        form.DpiChanged += (_, _) => ThemePalette.EnsureFormFitsContent(form);

        getPickedCombo = () => (pickedMod, pickedKey);
        return form;
    }

    internal bool ShowHotkeyPickerDialog(IWin32Window? owner = null)
    {
        using var captureSuspension = CustomHotkeyManager.SuspendAllHotkeysForCapture();
        using var form = CreateHotkeyPickerForm(owner, out var getPickedCombo);

        if (ThemePalette.ShowDialogSafe(form, owner) == DialogResult.OK)
        {
            var (pickedMod, pickedKey) = getPickedCombo();
            HardwareSettings.CircleSearchHotkeyModifiers = pickedMod;
            HardwareSettings.CircleSearchHotkeyKey = pickedKey;
            bool ok = RegisterHotkey();
            if (!ok && pickedMod != 0 && pickedKey != 0)
            {
                _notify?.Invoke(L.T(
                    "Сочетание клавиш занято другой программой.",
                    "Shortcut is already in use by another app.",
                    "此快捷键已被其他程序占用。"));
            }
            return true;
        }
        return false;
    }

    private static bool TrySetClipboardTextSafe(string text)
    {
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

    private static bool TrySetClipboardImageSafe(Image image)
    {
        for (int attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                Clipboard.SetImage(image);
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

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _liveTranslator.Dispose();
        CloseAllOverlays();
        if (_hotkeyRegistered && _hwnd != IntPtr.Zero)
        {
            _ = UnregisterHotKey(_hwnd, CircleHotkeyId);
            _hotkeyRegistered = false;
        }
        _activeMods = 0;
        _activeKey = 0;
    }
}
