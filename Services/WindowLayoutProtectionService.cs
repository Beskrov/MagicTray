using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;

namespace MagicTray;

/// <summary>
/// Защита раскладки окон при сне и переключении/отключении мониторов:
/// сохраняет позиции пользовательских окон отдельно для каждой топологии экранов
/// в window_layouts.json и возвращает их при выходе из сна или смене дисплеев.
/// Работает строго по событиям Windows (0% нагрузки в фоне).
/// </summary>
internal sealed class WindowLayoutProtectionService : IDisposable
{
    private const int GwlStyle = -16;
    private const long WsCaption = 0x00C00000L;
    private const int SwShowMinimized = 2;
    private const uint SwpNoZOrder = 0x0004;
    private const uint SwpNoActivate = 0x0010;
    private const uint ProcessQueryLimitedInformation = 0x1000;

    internal sealed class SavedWindowEntry
    {
        public string ProcessName { get; set; } = "";
        public string ClassName { get; set; } = "";
        public int Left { get; set; }
        public int Top { get; set; }
        public int Width { get; set; }
        public int Height { get; set; }
        public bool WasMaximized { get; set; }
    }

    private sealed class TopologyLayoutStore
    {
        public Dictionary<string, List<SavedWindowEntry>> Topologies { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WINDOWPLACEMENT
    {
        public int length;
        public int flags;
        public int showCmd;
        public Point ptMinPosition;
        public Point ptMaxPosition;
        public RECT rcNormalPosition;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern IntPtr GetShellWindow();

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassNameW(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

    [DllImport("user32.dll")]
    private static extern bool GetWindowPlacement(IntPtr hWnd, ref WINDOWPLACEMENT lpwndpl);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPlacement(IntPtr hWnd, ref WINDOWPLACEMENT lpwndpl);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint dwDesiredAccess, bool bInheritHandle, uint dwProcessId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool QueryFullProcessImageNameW(IntPtr hProcess, uint dwFlags, StringBuilder lpExeName, ref uint lpdwSize);

    private static readonly HashSet<string> IgnoredClassNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Progman", "WorkerW", "Shell_TrayWnd", "Shell_SecondaryTrayWnd",
        "Windows.UI.Core.CoreWindow", "ApplicationFrameWindow", "ForegroundStaging",
        "tooltips_class32", "NotifyIconOverflowWindow", "MultitaskingViewFrame"
    };

    private static string StorePath => AppPaths.GetDataFile("window_layouts.json");

    private readonly object _gate = new();
    private CancellationTokenSource? _restoreCts;
    private bool _started;
    private bool _disposed;

    internal static string BuildTopologySignature(IReadOnlyList<Rectangle> screenBounds)
    {
        if (screenBounds is null || screenBounds.Count == 0)
            return "none";

        var parts = screenBounds
            .OrderBy(r => r.Left)
            .ThenBy(r => r.Top)
            .Select(r => $"{r.Left},{r.Top},{r.Width}x{r.Height}");
        return string.Join("|", parts);
    }

    internal static bool ShouldTrackWindow(bool isVisible, bool isMinimized, string? className, Rectangle bounds)
    {
        if (!isVisible || isMinimized)
            return false;
        if (bounds.Width < 120 || bounds.Height < 80)
            return false;
        if (!string.IsNullOrWhiteSpace(className) && IgnoredClassNames.Contains(className.Trim()))
            return false;
        return true;
    }

    internal static Rectangle ClampRectToWorkingAreas(Rectangle rect, IReadOnlyList<Rectangle> workingAreas)
    {
        if (workingAreas is null || workingAreas.Count == 0)
            return rect;

        Rectangle bestArea = workingAreas[0];
        long bestOverlap = -1;
        foreach (var wa in workingAreas)
        {
            var inter = Rectangle.Intersect(rect, wa);
            long area = inter.IsEmpty ? 0 : (long)inter.Width * inter.Height;
            if (area > bestOverlap)
            {
                bestOverlap = area;
                bestArea = wa;
            }
        }

        int w = Math.Min(Math.Max(120, rect.Width), bestArea.Width);
        int h = Math.Min(Math.Max(80, rect.Height), bestArea.Height);
        int x = Math.Clamp(rect.Left, bestArea.Left, Math.Max(bestArea.Left, bestArea.Right - w));
        int y = Math.Clamp(rect.Top, bestArea.Top, Math.Max(bestArea.Top, bestArea.Bottom - h));
        return new Rectangle(x, y, w, h);
    }

    internal void Start()
    {
        if (_disposed || _started)
            return;

        _started = true;
        SystemEvents.DisplaySettingsChanged += OnDisplayOrPowerChanged;
        SystemEvents.PowerModeChanged += OnPowerModeChanged;
        SaveCurrentLayout();
    }

    internal void Stop()
    {
        if (!_started)
            return;

        _started = false;
        SystemEvents.DisplaySettingsChanged -= OnDisplayOrPowerChanged;
        SystemEvents.PowerModeChanged -= OnPowerModeChanged;
        lock (_gate)
        {
            try { _restoreCts?.Cancel(); } catch (ObjectDisposedException) { }
            _restoreCts = null;
        }
    }

    internal void SyncEnabledState()
    {
        if (_disposed)
            return;

        if (HardwareSettings.ExperimentalWindowLayoutProtectionEnabled && SafeModePolicy.IsFeatureAllowed(SafeModeFeature.WindowLayoutProtection))
            Start();
        else
            Stop();
    }

    private void OnDisplayOrPowerChanged(object? sender, EventArgs e)
        => ScheduleRestore();

    private void OnPowerModeChanged(object? sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.Suspend)
            SaveCurrentLayout();
        else if (e.Mode == PowerModes.Resume)
            ScheduleRestore();
    }

    private void ScheduleRestore()
    {
        if (_disposed || !_started || !HardwareSettings.ExperimentalWindowLayoutProtectionEnabled || !SafeModePolicy.IsFeatureAllowed(SafeModeFeature.WindowLayoutProtection))
            return;

        CancellationTokenSource cts;
        lock (_gate)
        {
            try { _restoreCts?.Cancel(); } catch (ObjectDisposedException) { }
            cts = new CancellationTokenSource();
            _restoreCts = cts;
        }

        CancellationToken token = cts.Token;
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(1200, token).ConfigureAwait(false);
                if (!token.IsCancellationRequested && !_disposed && _started)
                    RestoreLayoutForCurrentTopology();
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                AppLog.Error("WindowLayoutProtectionService delayed restore failed", ex);
            }
            finally
            {
                lock (_gate)
                {
                    if (ReferenceEquals(_restoreCts, cts))
                        _restoreCts = null;
                }
                cts.Dispose();
            }
        });
    }

    internal int SaveCurrentLayout()
    {
        try
        {
            string sig = BuildTopologySignature(Screen.AllScreens.Select(s => s.Bounds).ToArray());
            var entries = CaptureCurrentTopLevelWindows();
            lock (_gate)
            {
                var store = LoadStore();
                store.Topologies[sig] = entries;
                if (store.Topologies.Count > 12)
                {
                    foreach (string oldKey in store.Topologies.Keys.Where(k => !string.Equals(k, sig, StringComparison.OrdinalIgnoreCase)).Take(store.Topologies.Count - 12).ToArray())
                        store.Topologies.Remove(oldKey);
                }
                SaveStore(store);
            }
            return entries.Count;
        }
        catch (Exception ex)
        {
            AppLog.Error("WindowLayoutProtectionService.SaveCurrentLayout failed", ex);
            return 0;
        }
    }

    internal int RestoreLayoutForCurrentTopology()
    {
        try
        {
            string sig = BuildTopologySignature(Screen.AllScreens.Select(s => s.Bounds).ToArray());
            List<SavedWindowEntry>? saved;
            lock (_gate)
            {
                var store = LoadStore();
                if (!store.Topologies.TryGetValue(sig, out saved) || saved.Count == 0)
                    return 0;
            }

            var workAreas = Screen.AllScreens.Select(s => s.WorkingArea).ToArray();
            int currentPid = Environment.ProcessId;
            var liveWindows = CaptureLiveWindowHandles();
            var usedHandles = new HashSet<IntPtr>();
            int restored = 0;

            foreach (var target in saved)
            {
                var match = liveWindows.FirstOrDefault(w =>
                    !usedHandles.Contains(w.Hwnd)
                    && w.Pid != (uint)currentPid
                    && string.Equals(w.ProcessName, target.ProcessName, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(w.ClassName, target.ClassName, StringComparison.OrdinalIgnoreCase));
                if (match.Hwnd == IntPtr.Zero)
                    continue;

                usedHandles.Add(match.Hwnd);
                var safeRect = ClampRectToWorkingAreas(
                    new Rectangle(target.Left, target.Top, target.Width, target.Height),
                    workAreas);

                var wp = new WINDOWPLACEMENT { length = Marshal.SizeOf<WINDOWPLACEMENT>() };
                if (GetWindowPlacement(match.Hwnd, ref wp))
                {
                    wp.rcNormalPosition = new RECT
                    {
                        Left = safeRect.Left,
                        Top = safeRect.Top,
                        Right = safeRect.Right,
                        Bottom = safeRect.Bottom
                    };
                    wp.showCmd = target.WasMaximized ? 3 : 1;
                    if (SetWindowPlacement(match.Hwnd, ref wp))
                        restored++;
                }
                else if (SetWindowPos(match.Hwnd, IntPtr.Zero, safeRect.Left, safeRect.Top, safeRect.Width, safeRect.Height, SwpNoZOrder | SwpNoActivate))
                {
                    restored++;
                }
            }

            return restored;
        }
        catch (Exception ex)
        {
            AppLog.Error("WindowLayoutProtectionService.RestoreLayoutForCurrentTopology failed", ex);
            return 0;
        }
    }

    private static List<SavedWindowEntry> CaptureCurrentTopLevelWindows()
    {
        int currentPid = Environment.ProcessId;
        var results = new List<SavedWindowEntry>();
        foreach (var w in CaptureLiveWindowHandles())
        {
            if (w.Pid == (uint)currentPid)
                continue;

            var wp = new WINDOWPLACEMENT { length = Marshal.SizeOf<WINDOWPLACEMENT>() };
            bool hasWp = GetWindowPlacement(w.Hwnd, ref wp);
            var rect = hasWp
                ? new Rectangle(
                    wp.rcNormalPosition.Left,
                    wp.rcNormalPosition.Top,
                    wp.rcNormalPosition.Right - wp.rcNormalPosition.Left,
                    wp.rcNormalPosition.Bottom - wp.rcNormalPosition.Top)
                : w.Bounds;

            results.Add(new SavedWindowEntry
            {
                ProcessName = w.ProcessName,
                ClassName = w.ClassName,
                Left = rect.Left,
                Top = rect.Top,
                Width = Math.Max(120, rect.Width),
                Height = Math.Max(80, rect.Height),
                WasMaximized = hasWp && wp.showCmd == 3
            });

            if (results.Count >= 40)
                break;
        }
        return results;
    }

    private readonly record struct LiveWindowInfo(IntPtr Hwnd, uint Pid, string ProcessName, string ClassName, Rectangle Bounds);

    private static List<LiveWindowInfo> CaptureLiveWindowHandles()
    {
        IntPtr shell = GetShellWindow();
        var list = new List<LiveWindowInfo>();
        var clsBuf = new StringBuilder(128);
        EnumWindows((hWnd, lParam) =>
        {
            if (hWnd == IntPtr.Zero || hWnd == shell)
                return true;

            long style = GetWindowLongPtr(hWnd, GwlStyle).ToInt64();
            if ((style & WsCaption) != WsCaption)
                return true;

            bool visible = IsWindowVisible(hWnd);
            bool minimized = IsIconic(hWnd);
            if (!GetWindowRect(hWnd, out var rc))
                return true;

            clsBuf.Clear();
            _ = GetClassNameW(hWnd, clsBuf, clsBuf.Capacity);
            string cls = clsBuf.ToString();
            var bounds = new Rectangle(rc.Left, rc.Top, rc.Right - rc.Left, rc.Bottom - rc.Top);
            if (!ShouldTrackWindow(visible, minimized, cls, bounds))
                return true;

            uint tid = GetWindowThreadProcessId(hWnd, out uint pid);
            if (tid == 0 || pid == 0)
                return true;

            string procName = TryGetProcessExeName(pid);
            if (string.IsNullOrWhiteSpace(procName))
                return true;

            list.Add(new LiveWindowInfo(hWnd, pid, procName, cls, bounds));
            return true;
        }, IntPtr.Zero);
        return list;
    }

    private static string TryGetProcessExeName(uint pid)
    {
        IntPtr hProc = OpenProcess(ProcessQueryLimitedInformation, false, pid);
        if (hProc == IntPtr.Zero)
            return "";
        try
        {
            var sb = new StringBuilder(512);
            uint cap = (uint)sb.Capacity;
            return QueryFullProcessImageNameW(hProc, 0, sb, ref cap)
                ? Path.GetFileName(sb.ToString())
                : "";
        }
        finally
        {
            _ = CloseHandle(hProc);
        }
    }

    private static TopologyLayoutStore LoadStore()
    {
        try
        {
            string? json = AtomicFileWriter.ReadAllTextWithBackupFallback(StorePath, static s => !string.IsNullOrWhiteSpace(s));
            if (json is not null)
                return JsonSerializer.Deserialize<TopologyLayoutStore>(json) ?? new TopologyLayoutStore();
        }
        catch
        {
        }
        return new TopologyLayoutStore();
    }

    private static void SaveStore(TopologyLayoutStore store)
    {
        AtomicFileWriter.WriteAllTextAtomic(
            StorePath,
            JsonSerializer.Serialize(store, new JsonSerializerOptions { WriteIndented = true }));
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        Stop();
    }
}
