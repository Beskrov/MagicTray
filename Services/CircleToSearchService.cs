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
        ? L.T("📋 Скопировать и сохранить картинку", "📋 Copy & save image", "📋 复制并保存图片")
        : L.T("📋 Скопировать картинку", "📋 Copy image", "📋 复制图片");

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
                sessions.Add(session);
                _activeOverlays.Add(session.Overlay);
            }
            captures.Clear();
        }
        catch
        {
            foreach (var (bounds, bmp) in captures)
            {
                if (sessions.All(s => s.Overlay.Bounds != bounds))
                    bmp.Dispose();
            }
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
        var btnLiveZone = MakeTopBtn(L.T("▶ Живой перевод зоны", "▶ Live zone", "▶ 区域实时翻译"));
        var btnOcrLangTop = MakeTopBtn(GetOcrLangBadge(HardwareSettings.CircleSearchOcrLang));
        var btnTargetLang = MakeTopBtn(GetTargetLangBadge(HardwareSettings.CircleSearchTranslateTarget));
        var btnToggleOriginal = MakeTopBtn(L.T("👁 Показать оригинал", "👁 Show original", "👁 查看原文"));
        btnToggleOriginal.Visible = false;
        var btnCopyTranslated = MakeTopBtn(L.T("📋 Копировать перевод", "📋 Copy translation", "📋 复制译文"));
        btnCopyTranslated.Visible = false;
        var cbSaveShot = new CheckBox
        {
            Text = L.T("💾 Сохранять в Снимки", "💾 Save to Screenshots", "💾 保存到截图"),
            Font = overlayFont,
            Checked = HardwareSettings.CircleSearchSaveImageToScreenshots,
            AutoSize = true,
            Margin = SPad(0, 3, 4, 2)
        };
        var btnFolderTop = MakeTopBtn("📁");
        btnFolderTop.Margin = SPad(0, 0, 8, 2);
        btnFolderTop.Click += (_, _) =>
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

        string defaultHintText = L.T(
            "Обведите область (Shift — рамка) • T — перевод • Esc — выход",
            "Circle area (Shift — box) • T — translate • Esc — exit",
            "圈选区域（按住 Shift 框选）• T 翻译 • Esc 退出");
        var lblHint = new Label
        {
            Text = defaultHintText,
            Font = overlayFont,
            AutoSize = true,
            Margin = SPad(4, 5, 8, 2)
        };
        var btnCloseTop = MakeTopBtn("✕");
        btnCloseTop.Margin = new Padding(0);

        hintRow.Controls.AddRange([btnTranslateScreen, btnLiveZone, btnOcrLangTop, btnTargetLang, btnToggleOriginal, btnCopyTranslated, cbSaveShot, btnFolderTop, lblHint, btnCloseTop]);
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

        var btnCopyText = MakeBtn(L.T("📝 Копировать текст", "📝 Copy text", "📝 复制文字"), "primary");
        var btnSearchText = MakeBtn(L.T("🔍 Найти текст", "🔍 Search text", "🔍 搜索文字"));
        var btnTranslateInPlace = MakeBtn(L.T("✨ Перевести поверх", "✨ Translate in place", "✨ 覆盖翻译"));
        var btnLiveSelection = MakeBtn(L.T("▶ Живой перевод", "▶ Live region", "▶ 实时翻译"));
        var btnTranslate = MakeBtn(L.T("🌐 Веб-переводчик", "🌐 Web translate", "🌐 网页翻译"));
        var btnSearchImage = MakeBtn(L.T("🖼 Поиск по картинке", "🖼 Visual search", "🖼 搜图"));
        var btnCopyImage = MakeBtn(GetCopyImageButtonText(cbSaveShot.Checked));
        cbSaveShot.CheckedChanged += (_, _) =>
        {
            HardwareSettings.CircleSearchSaveImageToScreenshots = cbSaveShot.Checked;
            btnCopyImage.Text = GetCopyImageButtonText(cbSaveShot.Checked);
            actionBar.PerformLayout();
        };
        primaryRow.Controls.AddRange([btnCopyText, btnSearchText, btnTranslateInPlace, btnLiveSelection, btnTranslate, btnSearchImage, btnCopyImage]);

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

        var btnRetry = MakeBtn(L.T("↻ Заново", "↻ Redraw", "↻ 重选"));
        var btnCancel = MakeBtn("✕");
        btnRetry.Margin = SPad(0, 0, 5, 0);
        btnCancel.Margin = new Padding(0);
        optionsRow.Controls.AddRange([cmbLang, cmbEngine, btnRetry, btnCancel]);

        barRoot.Controls.AddRange([txtOcr, primaryRow, optionsRow]);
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
        Rectangle selectionRect = Rectangle.Empty;
        Bitmap? croppedBitmap = null;
        int ocrGeneration = 0;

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
            btnTranslateInPlace.Enabled = false;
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
                    btnTranslateInPlace.Enabled = true;
                }
            }
        }

        async Task RunOcrForCropAsync(Bitmap? cropSnap, int gen)
        {
            if (cropSnap is null || overlay.IsDisposed)
                return;

            string lang = langTags[Math.Clamp(cmbLang.SelectedIndex, 0, langTags.Length - 1)];
            txtOcr.Text = L.T("Распознаю текст локально (Windows OCR)...", "Recognizing text offline (Windows OCR)...", "正在离线识别文字...");
            btnCopyText.Enabled = false;
            btnSearchText.Enabled = false;
            btnTranslate.Enabled = false;

            using var cloneForThread = (Bitmap)cropSnap.Clone();
            var (ok, text, err) = await Task.Run(() => WindowsOcrBridge.RecognizeBitmap(cloneForThread, lang));
            if (overlay.IsDisposed || gen != ocrGeneration)
                return;

            btnCopyText.Enabled = true;
            btnSearchText.Enabled = true;
            btnTranslate.Enabled = true;
            txtOcr.Text = ok
                ? (string.IsNullOrWhiteSpace(text)
                    ? L.T("(Текст на выделенном фрагменте не найден — можно ввести запрос вручную или искать по картинке)",
                          "(No text detected — type a query manually or use Visual Search)",
                          "（未检测到文字 — 可手动输入或直接搜图）")
                    : text)
                : $"[{err}]";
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
            btnOcrLangTop.Text = GetOcrLangBadge(selectedTag);
            RepositionHintPanel();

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
                _ = RunOcrForCropAsync(croppedBitmap, ocrGeneration);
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

        btnOcrLangTop.Click += (_, _) =>
        {
            string cur = HardwareSettings.CircleSearchOcrLang;
            string next = GetNextOcrLang(cur);
            int idx = Math.Max(0, Array.IndexOf(langTags, next));
            syncingLang = true;
            try { cmbLang.SelectedIndex = idx; }
            finally { syncingLang = false; }
            HandleOcrLanguageSelected(langTags[idx]);
        };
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

        btnLiveZone.Click += (_, _) =>
        {
            ClearSelection();
            ClearTranslationState(invalidate: true);
            liveZonePickMode = true;
            lblHint.Text = L.T(
                "Обведите зону на экране для живого перевода • Esc — отмена",
                "Draw area on screen for live translation • Esc to cancel",
                "请框选需要实时翻译的区域 • Esc 取消");
            RepositionHintPanel();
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

        btnTranslateInPlace.Click += (_, _) =>
        {
            if (selectionRect.Width < 12 || selectionRect.Height < 12)
                return;
            var region = selectionRect;
            actionBar.Visible = false;
            _ = TranslateRegionInPlaceAsync(region);
        };

        btnLiveSelection.Click += (_, _) =>
        {
            if (selectionRect.Width < 20 || selectionRect.Height < 20)
                return;
            StartLiveZoneSession(selectionRect);
        };

        btnCopyText.Click += (_, _) =>
        {
            string q = GetUsableQueryText();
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
                notifier?.Invoke(L.T("Текст с экрана скопирован в буфер обмена.", "Screen text copied to clipboard.", "屏幕文字已复制到剪贴板。"));
            }
        };
        btnSearchText.Click += (_, _) =>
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
        };
        btnTranslate.Click += (_, _) =>
        {
            string q = GetUsableQueryText();
            if (q.Length == 0) return;
            string eng = ResolveEffectiveSearchEngine();
            actionBar.Visible = false;
            _ = OpenInSearchDrawerAsync(BuildTranslateUrl(q, eng));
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
        btnCopyImage.Click += (_, _) =>
        {
            if (croppedBitmap is null) return;
            bool copiedImg = TrySetClipboardImageSafe(croppedBitmap);
            string? savedPath = HardwareSettings.CircleSearchSaveImageToScreenshots
                ? TrySaveBitmapToScreenshots(croppedBitmap)
                : null;
            if (!copiedImg && savedPath is null)
            {
                notifier?.Invoke(L.T("Не удалось скопировать изображение: буфер обмена занят.", "Clipboard is busy — could not copy image.", "剪贴板被占用，无法复制图片。"));
                return;
            }
            if (searchDrawer.Visible)
            {
                actionBar.Visible = false;
                lblHint.Text = savedPath is not null
                    ? L.T(
                        $"✓ Скопировано и сохранено: {savedPath}",
                        $"✓ Copied & saved: {savedPath}",
                        $"✓ 已复制并保存：{savedPath}")
                    : L.T(
                        "✓ Картинка скопирована — можно выделить ещё фрагмент",
                        "✓ Image copied — select another region or Esc",
                        "✓ 已复制图片 — 可继续框选");
                RepositionHintPanel();
                if (savedPath is not null)
                {
                    ToastPopup.Show(
                        L.T("Снимок сохранён", "Screenshot saved", "截图已保存"),
                        savedPath,
                        ToastIconKind.Screenshot,
                        durationMs: 5500);
                }
            }
            else
            {
                closeAllOverlays();
                if (savedPath is not null)
                {
                    ToastPopup.Show(
                        L.T("Снимок сохранён и скопирован", "Screenshot copied & saved", "截图已复制并保存"),
                        savedPath,
                        ToastIconKind.Screenshot,
                        durationMs: 5500);
                }
                else
                {
                    notifier?.Invoke(L.T("Выделенный фрагмент скопирован в буфер обмена.", "Selected region copied to clipboard.", "选区截图已复制到剪贴板。"));
                }
            }
        };

        overlay.MouseEnter += (_, _) =>
        {
            if (!anyMonitorBusy() && !isActiveMonitor(overlay))
                setActiveMonitor(overlay, false);
        };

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
            ClearTranslationState();
            actionBar.Visible = false;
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
            if (!dragging) return;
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

        overlay.MouseUp += (_, _) =>
        {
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
            _ = RunOcrForCropAsync(croppedBitmap, ocrGeneration);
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

            if (txtOcr.Focused)
                return;

            if (e.KeyCode == Keys.T)
            {
                e.Handled = true;
                if (translatedBoxes.Count == 0)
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
            ocrGeneration++;
            translateCts?.Cancel();
            translateCts?.Dispose();
            translateCts = null;
            drawerAnimTimer?.Stop();
            drawerAnimTimer?.Dispose();
            drawerAnimTimer = null;
            webViewHost?.Dispose();
            webViewHost = null;
            DisposeCrop();
            screenshot.Dispose();
            overlayFont.Dispose();
            _activeOverlays.Remove(overlay);
            overlay.Dispose();
            if (!_closingOverlays)
                closeAllOverlays();
        };

        return new MonitorOverlaySession
        {
            Overlay = overlay,
            IsBusy = () => dragging || liveZonePickMode || actionBar.Visible || searchDrawer.Visible || translatedBoxes.Count > 0,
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
                btnOcrLangTop.Text = GetOcrLangBadge(HardwareSettings.CircleSearchOcrLang);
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
                if (cbSaveShot.Checked != HardwareSettings.CircleSearchSaveImageToScreenshots)
                    cbSaveShot.Checked = HardwareSettings.CircleSearchSaveImageToScreenshots;
                RepositionHintPanel();
            }
        };
    }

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
