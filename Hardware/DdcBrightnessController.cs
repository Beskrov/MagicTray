using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace MagicTray;

/// <summary>
/// Управление яркостью внешних мониторов по протоколу DDC/CI (dxva2.dll).
/// </summary>
internal static class DdcBrightnessController
{
    private const uint MonitorDefaultToNearest = 2;
    internal const long PostResumePauseMs = 8_500;
    private static long _resumePauseUntilTick;
    private static readonly SemaphoreSlim WriteGate = new(1, 1);

    internal static void NoteSystemResume(long? nowTickOverride = null)
        => Interlocked.Exchange(ref _resumePauseUntilTick, (nowTickOverride ?? Environment.TickCount64) + PostResumePauseMs);

    internal static bool IsInPostResumePause(long? nowTickOverride = null)
    {
        long until = Interlocked.Read(ref _resumePauseUntilTick);
        return until > 0 && (nowTickOverride ?? Environment.TickCount64) < until;
    }

    internal static bool ExecuteWithTransientRetry(Func<bool> operation, int maxAttempts = 3, int delayMs = 200)
    {
        int attempts = Math.Clamp(maxAttempts, 1, 3);
        for (int i = 0; i < attempts; i++)
        {
            if (IsInPostResumePause())
                return false;
            try
            {
                if (operation())
                    return true;
            }
            catch { }
            if (i + 1 < attempts && delayMs > 0)
                Thread.Sleep(delayMs);
        }
        return false;
    }

    internal sealed record ExternalMonitorBrightness(
        IntPtr Handle,
        string Description,
        uint Min,
        uint Current,
        uint Max);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct PHYSICAL_MONITOR
    {
        public IntPtr hPhysicalMonitor;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string szPhysicalMonitorDescription;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromPoint(Point pt, uint dwFlags);

    [DllImport("dxva2.dll", SetLastError = true)]
    private static extern bool GetNumberOfPhysicalMonitorsFromHMONITOR(IntPtr hMonitor, out uint pdwNumberOfPhysicalMonitors);

    [DllImport("dxva2.dll", SetLastError = true)]
    private static extern bool GetPhysicalMonitorsFromHMONITOR(IntPtr hMonitor, uint dwPhysicalMonitorArraySize, [Out] PHYSICAL_MONITOR[] pPhysicalMonitorArray);

    [DllImport("dxva2.dll", SetLastError = true)]
    private static extern bool DestroyPhysicalMonitors(uint dwPhysicalMonitorArraySize, [In] PHYSICAL_MONITOR[] pPhysicalMonitorArray);

    [DllImport("dxva2.dll", SetLastError = true)]
    private static extern bool GetMonitorBrightness(IntPtr hMonitor, out uint pdwMinimumBrightness, out uint pdwCurrentBrightness, out uint pdwMaximumBrightness);

    [DllImport("dxva2.dll", SetLastError = true)]
    private static extern bool SetMonitorBrightness(IntPtr hMonitor, uint dwNewBrightness);

    internal static bool ShouldProbeScreenForExternalBrightness(bool isPrimary, int screenCount, bool? builtInDisplayActive)
    {
        if (screenCount <= 0)
            return false;
        if (screenCount == 1)
            return builtInDisplayActive == false;
        return true;
    }

    internal static bool IsBuiltInDisplayScreen(string? screenDeviceName, string? builtInGdiName, bool? builtInDisplayActive)
        => builtInDisplayActive == true
           && !string.IsNullOrWhiteSpace(screenDeviceName)
           && !string.IsNullOrWhiteSpace(builtInGdiName)
           && string.Equals(screenDeviceName, builtInGdiName, StringComparison.OrdinalIgnoreCase);

    internal static List<(string ScreenName, uint Min, uint Current, uint Max, int ScreenIndex, int PhysicalIndex)> ProbeExternalMonitors()
    {
        var results = new List<(string, uint, uint, uint, int, int)>();
        if (IsInPostResumePause())
            return results;

        var screens = Screen.AllScreens;
        bool? builtInActive = null;
        string? builtInGdiName = null;
        try { builtInActive = ExtendedTools.DisplayColorManager.GetSelfCheckInfo().PanelActive; }
        catch { }
        try { builtInGdiName = ExtendedTools.DisplayColorManager.TryGetBuiltInDisplayGdiName(); }
        catch { }

        for (int sIdx = 0; sIdx < screens.Length; sIdx++)
        {
            if (!ShouldProbeScreenForExternalBrightness(screens[sIdx].Primary, screens.Length, builtInActive))
                continue;
            if (screens.Length >= 2 && IsBuiltInDisplayScreen(screens[sIdx].DeviceName, builtInGdiName, builtInActive))
                continue;

            var center = new Point(
                screens[sIdx].Bounds.Left + (screens[sIdx].Bounds.Width / 2),
                screens[sIdx].Bounds.Top + (screens[sIdx].Bounds.Height / 2));
            IntPtr hMon = MonitorFromPoint(center, MonitorDefaultToNearest);
            if (hMon == IntPtr.Zero)
                continue;

            try
            {
                if (!GetNumberOfPhysicalMonitorsFromHMONITOR(hMon, out uint count) || count == 0)
                    continue;
                var arr = new PHYSICAL_MONITOR[count];
                if (!GetPhysicalMonitorsFromHMONITOR(hMon, count, arr))
                    continue;

                try
                {
                    for (int pIdx = 0; pIdx < arr.Length; pIdx++)
                    {
                        if (GetMonitorBrightness(arr[pIdx].hPhysicalMonitor, out uint min, out uint cur, out uint max) && max > min)
                        {
                            string desc = string.IsNullOrWhiteSpace(arr[pIdx].szPhysicalMonitorDescription)
                                ? $"{screens[sIdx].DeviceName} #{pIdx + 1}"
                                : arr[pIdx].szPhysicalMonitorDescription.Trim();
                            results.Add((desc, min, cur, max, sIdx, pIdx));
                        }
                    }
                }
                finally
                {
                    DestroyPhysicalMonitors(count, arr);
                }
            }
            catch { }
        }
        return results;
    }

    internal static bool TrySetMonitorBrightness(int screenIndex, int physicalIndex, uint brightness)
    {
        var screens = Screen.AllScreens;
        if (screenIndex < 0 || screenIndex >= screens.Length)
            return false;

        var center = new Point(
            screens[screenIndex].Bounds.Left + (screens[screenIndex].Bounds.Width / 2),
            screens[screenIndex].Bounds.Top + (screens[screenIndex].Bounds.Height / 2));
        IntPtr hMon = MonitorFromPoint(center, MonitorDefaultToNearest);
        if (hMon == IntPtr.Zero)
            return false;

        WriteGate.Wait();
        try
        {
            if (!GetNumberOfPhysicalMonitorsFromHMONITOR(hMon, out uint count) || physicalIndex < 0 || physicalIndex >= count)
                return false;
            var arr = new PHYSICAL_MONITOR[count];
            if (!GetPhysicalMonitorsFromHMONITOR(hMon, count, arr))
                return false;
            try
            {
                return ExecuteWithTransientRetry(() => SetMonitorBrightness(arr[physicalIndex].hPhysicalMonitor, brightness), maxAttempts: 3, delayMs: 180);
            }
            finally
            {
                DestroyPhysicalMonitors(count, arr);
            }
        }
        catch { return false; }
        finally
        {
            WriteGate.Release();
        }
    }

    internal static Form BuildDialogForTest() => BuildFormCore(null, probeEmptyForTest: true);

    internal static void ShowDialog(IWin32Window? owner, Action<string> notify)
    {
        using var form = BuildFormCore(notify, probeEmptyForTest: false);
        _ = ThemePalette.ShowDialogSafe(form, owner);
    }

    private static Form BuildFormCore(Action<string>? notify, bool probeEmptyForTest)
    {
        var form = new Form
        {
            Text = L.T("Яркость внешних мониторов (DDC/CI)", "External Monitor Brightness (DDC/CI)", "外接显示器亮度 (DDC/CI)"),
            FormBorderStyle = FormBorderStyle.FixedDialog,
            StartPosition = FormStartPosition.CenterScreen,
            MaximizeBox = false,
            MinimizeBox = false,
            ShowInTaskbar = false,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            AutoScaleMode = AutoScaleMode.Dpi
        };
        form.Padding = ThemePalette.ScalePadding(form, 14, 12, 14, 12);

        var root = new TableLayoutPanel { ColumnCount = 1, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Dock = DockStyle.Fill };
        var stack = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true };
        var contentHost = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, Margin = Padding.Empty };

        var trackBars = new List<TrackBar>();
        var debounceTimers = new List<System.Windows.Forms.Timer>();
        Label? lblStatus = null;

        void PopulateMonitors(List<(string ScreenName, uint Min, uint Current, uint Max, int ScreenIndex, int PhysicalIndex)> monitors)
        {
            if (form.IsDisposed)
                return;

            contentHost.SuspendLayout();
            try
            {
                foreach (var oldTimer in debounceTimers)
                {
                    oldTimer.Stop();
                    oldTimer.Dispose();
                }
                debounceTimers.Clear();
                trackBars.Clear();
                contentHost.Controls.Clear();
                lblStatus = null;

                if (monitors.Count == 0)
                {
                    lblStatus = new Label
                    {
                        Text = L.T(
                            "Внешние мониторы с поддержкой DDC/CI не обнаружены (включите DDC/CI в меню монитора или подключите дисплей по HDMI/DisplayPort/USB-C).",
                            "No DDC/CI-capable external monitors detected (enable DDC/CI in your monitor OSD or connect via HDMI/DP/USB-C).",
                            "未检测到支持 DDC/CI 的外接显示器（请在显示器菜单开启 DDC/CI，或通过 HDMI/DP/USB-C 连接）。"),
                        Tag = "muted",
                        AutoSize = true,
                        MaximumSize = new Size(ThemePalette.Scale(form, 440), 0),
                        Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 8)
                    };
                    contentHost.Controls.Add(lblStatus);
                }
                else
                {
                    foreach (var m in monitors)
                    {
                        var row = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 8) };
                        var lbl = new Label
                        {
                            Text = $"{m.ScreenName}: {m.Current}%",
                            Font = ThemePalette.BoldFont,
                            AutoSize = true
                        };
                        var trk = new TrackBar
                        {
                            Minimum = (int)m.Min,
                            Maximum = (int)m.Max,
                            Value = (int)Math.Clamp(m.Current, m.Min, m.Max),
                            TickFrequency = 10,
                            Width = ThemePalette.Scale(form, 380)
                        };
                        trackBars.Add(trk);
                        int sIdx = m.ScreenIndex;
                        int pIdx = m.PhysicalIndex;
                        string desc = m.ScreenName;
                        long writeGen = 0;

                        var debounce = new System.Windows.Forms.Timer { Interval = 120 };
                        debounceTimers.Add(debounce);
                        debounce.Tick += (_, _) =>
                        {
                            debounce.Stop();
                            if (form.IsDisposed || trk.IsDisposed)
                                return;
                            uint targetVal = (uint)trk.Value;
                            long gen = Interlocked.Increment(ref writeGen);
                            _ = Task.Run(() =>
                            {
                                bool ok = TrySetMonitorBrightness(sIdx, pIdx, targetVal);
                                if (!ok && notify is not null && Volatile.Read(ref writeGen) == gen)
                                {
                                    try
                                    {
                                        if (!form.IsDisposed && form.IsHandleCreated)
                                            form.BeginInvoke(() => notify(L.T($"Монитор {desc} отклонил DDC/CI команду.", $"Monitor {desc} rejected DDC/CI command.", $"显示器 {desc} 拒绝了 DDC/CI 指令。")));
                                    }
                                    catch { }
                                }
                            });
                        };

                        trk.ValueChanged += (_, _) =>
                        {
                            lbl.Text = $"{desc}: {trk.Value}%";
                            debounce.Stop();
                            debounce.Start();
                        };
                        row.Controls.AddRange([lbl, trk]);
                        contentHost.Controls.Add(row);
                    }
                }
            }
            finally
            {
                contentHost.ResumeLayout(true);
            }
        }

        if (probeEmptyForTest)
        {
            PopulateMonitors([]);
        }
        else
        {
            lblStatus = new Label
            {
                Text = L.T(
                    "Поиск внешних мониторов с поддержкой DDC/CI…",
                    "Searching for external DDC/CI monitors…",
                    "正在检测支持 DDC/CI 的外接显示器…"),
                Tag = "muted",
                AutoSize = true,
                MaximumSize = new Size(ThemePalette.Scale(form, 440), 0),
                Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 8)
            };
            contentHost.Controls.Add(lblStatus);
        }

        var btnClose = new Button { Text = L.T("Закрыть", "Close", "关闭"), AutoSize = true, Padding = ThemePalette.ScalePadding(form, 12, 3, 12, 3), DialogResult = DialogResult.Cancel };
        stack.Controls.Add(contentHost);
        stack.Controls.Add(btnClose);
        root.Controls.Add(stack);
        form.Controls.Add(root);
        form.CancelButton = btnClose;

        form.FormClosed += (_, _) =>
        {
            foreach (var t in debounceTimers)
            {
                t.Stop();
                t.Dispose();
            }
            debounceTimers.Clear();
        };

        ThemePalette.Apply(form);
        ThemePalette.ClampFormToWorkingArea(form);
        form.Shown += (_, _) =>
        {
            ThemePalette.EnsureFormFitsContent(form);
            ThemePalette.ClampFormToWorkingArea(form);
            if (!probeEmptyForTest)
            {
                _ = Task.Run(() =>
                {
                    var found = ProbeExternalMonitors();
                    try
                    {
                        if (!form.IsDisposed && form.IsHandleCreated)
                        {
                            form.BeginInvoke(() =>
                            {
                                if (form.IsDisposed)
                                    return;
                                PopulateMonitors(found);
                                ThemePalette.Apply(form);
                                ThemePalette.EnsureFormFitsContent(form);
                                ThemePalette.ClampFormToWorkingArea(form);
                            });
                        }
                    }
                    catch { }
                });
            }
        };
        form.DpiChanged += (_, _) =>
        {
            form.Padding = ThemePalette.ScalePadding(form, 14, 12, 14, 12);
            if (lblStatus is { IsDisposed: false })
                lblStatus.MaximumSize = new Size(ThemePalette.Scale(form, 440), 0);
            foreach (var tb in trackBars)
            {
                if (!tb.IsDisposed)
                    tb.Width = ThemePalette.Scale(form, 380);
            }
            btnClose.Padding = ThemePalette.ScalePadding(form, 12, 3, 12, 3);
            ThemePalette.Apply(form);
            ThemePalette.EnsureFormFitsContent(form);
            ThemePalette.ClampFormToWorkingArea(form);
        };
        return form;
    }
}
