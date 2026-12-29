using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace MagicTray;

[Flags]
internal enum MiniMonitorMetrics
{
    None = 0,
    Mode = 1 << 0,
    Cpu = 1 << 1,
    Gpu = 1 << 2,
    Ram = 1 << 3,
    Battery = 1 << 4,
    SystemPower = 1 << 5,
    Fans = 1 << 6,
    Display = 1 << 7,
    Network = 1 << 8,
    Uptime = 1 << 9,
    Fps = 1 << 10,
    Ping = 1 << 11,
    Tuning = 1 << 12,
    Ssd = 1 << 13,

    Compact = Cpu | Gpu | Fps,
    Default = Cpu | Gpu | Fps | Ram | Ssd,
    All = Mode | Tuning | Cpu | Gpu | Fps | Ram | Ssd | Battery | SystemPower | Fans | Display | Network | Ping | Uptime
}

/// <summary>
/// Настраиваемый живой мини-монитор телеметрии на основеUpdateLayeredWindow (per-pixel alpha):
/// активен ТОЛЬКО пока окно открыто, опрашивает пассивную телеметрию (не будит dGPU в D3cold)
/// и меняет прозрачность исключительно у фона, сохраняя 100% чёткость текста, подложки и графика кадров.
/// </summary>
internal sealed class LiveTelemetryMiniMonitorForm : Form
{
    private const int SystemProcessorPowerInfo = 11;
    private const int WsExLayered = 0x00080000;
    private const int WsExTransparent = 0x00000020;
    private const int WsExToolWindow = 0x00000080;
    private const int WsExNoActivate = 0x08000000;
    private const int WmNcHitTest = 0x0084;
    private const int WmNcLButtonDown = 0x00A1;
    private const int HtCaption = 2;
    private static readonly IntPtr HtTransparent = new(-1);
    private const byte AcSrcOver = 0x00;
    private const byte AcSrcAlpha = 0x01;
    private const uint UlwAlpha = 0x00000002;

    private enum HeaderBtnKind
    {
        None,
        Pin,
        Overlay,
        Settings,
        Close
    }

    internal enum ThermalAlertKind
    {
        None = 0,
        Throttle = 1,
        Overheat = 2
    }

    internal const int CpuThrottleTempC = 95;
    internal const int GpuThrottleTempC = 86;
    internal const int BatteryOverheatTempC = 45;
    internal const int RamOverheatTempC = 70;
    internal const int SsdOverheatTempC = 70;

    internal static ThermalAlertKind EvaluateRowAlert(
        MiniMonitorMetrics metric,
        int? cpuTempC,
        GpuController.DgpuPowerState dgpuState,
        int? dgpuTempC,
        int? ramTempC,
        int? batteryTempC,
        int? ssdTempC = null,
        int? igpuTempC = null) => metric switch
    {
        MiniMonitorMetrics.Cpu when cpuTempC >= CpuThrottleTempC => ThermalAlertKind.Throttle,
        MiniMonitorMetrics.Gpu when dgpuState == GpuController.DgpuPowerState.Active && dgpuTempC >= GpuThrottleTempC => ThermalAlertKind.Throttle,
        MiniMonitorMetrics.Gpu when dgpuState == GpuController.DgpuPowerState.NotPresent && igpuTempC >= CpuThrottleTempC => ThermalAlertKind.Throttle,
        MiniMonitorMetrics.Ram when ramTempC >= RamOverheatTempC => ThermalAlertKind.Overheat,
        MiniMonitorMetrics.Ssd when ssdTempC >= SsdOverheatTempC => ThermalAlertKind.Overheat,
        MiniMonitorMetrics.Battery when batteryTempC >= BatteryOverheatTempC => ThermalAlertKind.Overheat,
        _ => ThermalAlertKind.None
    };

    private static string FormatAlertBadge(ThermalAlertKind alert) => alert switch
    {
        ThermalAlertKind.Throttle => L.T("ТРОТТЛИНГ", "THROTTLE", "降频"),
        ThermalAlertKind.Overheat => L.T("ПЕРЕГРЕВ", "OVERHEAT", "过热"),
        _ => string.Empty
    };

    private static LiveTelemetryMiniMonitorForm? _instance;
    internal static event Action? HotkeyChanged;

    private readonly System.Windows.Forms.Timer? _timer;
    private readonly System.Windows.Forms.Timer? _blinkTimer;
    private readonly FrameRateMonitorService? _fpsService;
    private readonly ToolTip? _tip;
    private readonly Dictionary<MiniMonitorMetrics, string> _rowValues = [];
    private readonly Dictionary<MiniMonitorMetrics, ThermalAlertKind> _rowAlerts = [];
    private double[] _frameSamples = [];
    private MiniMonitorMetrics _activeMask;
    private bool _topMostEnabled;
    private bool _overlayMode;
    private int _bgOpacityPercent;
    private bool _textBackdrop;
    private int _fontColorPreset;
    private bool _showFrameGraph;
    private bool _isRenderingSurface;
    private bool _alertBlinkOn = true;

    // Области кнопок в шапке (в клиентских пикселях текущего окна)
    private Rectangle _rectPin;
    private Rectangle _rectOverlay;
    private Rectangle _rectGear;
    private Rectangle _rectClose;
    private HeaderBtnKind _hoveredBtn;
    private HeaderBtnKind _pressedBtn;

    // Пассивное состояние дельты CPU / Сети / яркости / Ping между тиками
    private ulong _prevCpuIdle;
    private ulong _prevCpuKernel;
    private ulong _prevCpuUser;
    private bool _hasCpuSample;
    private long _prevNetBytesIn;
    private long _prevNetBytesOut;
    private long _prevNetTick;
    private bool _hasNetSample;
    private int _cachedBrightness = -1;
    private long _cachedBrightnessTick = -10_000;
    private int _lastPingMs = -1;
    private int _pingInFlight;
    private long _lastPingTick = -10_000;
    private int _tickCount;

    // Пассивные счётчики SSD (PDH % загрузки + NVMe STORAGE_DEVICE_TEMPERATURE_PROPERTY = 51)
    private IntPtr _pdhQuery;
    private IntPtr _pdhDiskActiveCounter;
    private bool _pdhPrimed;
    private int _lastSsdTempC = -1;
    private int _ssdTempInFlight;
    private long _lastSsdTempTick = -10_000;

    [StructLayout(LayoutKind.Sequential)]
    private struct FileTimeNative
    {
        public uint dwLowDateTime;
        public uint dwHighDateTime;
        public readonly ulong ToUInt64() => ((ulong)dwHighDateTime << 32) | dwLowDateTime;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatusEx
    {
        public uint dwLength;
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessorPowerInformation
    {
        public uint Number;
        public uint MaxMhz;
        public uint CurrentMhz;
        public uint MhzLimit;
        public uint MaxIdleState;
        public uint CurrentIdleState;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int x;
        public int y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SIZE
    {
        public int cx;
        public int cy;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct BLENDFUNCTION
    {
        public byte BlendOp;
        public byte BlendFlags;
        public byte SourceConstantAlpha;
        public byte AlphaFormat;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetSystemTimes(out FileTimeNative lpIdleTime, out FileTimeNative lpKernelTime, out FileTimeNative lpUserTime);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx lpBuffer);

    [DllImport("powrprof.dll")]
    private static extern uint CallNtPowerInformation(
        int informationLevel,
        IntPtr inputBuffer,
        uint inputBufferLength,
        IntPtr outputBuffer,
        uint outputBufferLength);

    [DllImport("user32.dll")]
    private static extern bool ReleaseCapture();

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UpdateLayeredWindow(
        IntPtr hwnd,
        IntPtr hdcDst,
        IntPtr pptDst,
        ref SIZE psize,
        IntPtr hdcSrc,
        ref POINT pprSrc,
        int crKey,
        ref BLENDFUNCTION pblend,
        uint dwFlags);

    [DllImport("user32.dll")]
    private static extern IntPtr GetDC(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern IntPtr CreateCompatibleDC(IntPtr hdc);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern bool DeleteDC(IntPtr hdc);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern IntPtr SelectObject(IntPtr hdc, IntPtr hgdiobj);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern bool DeleteObject(IntPtr hObject);

    [StructLayout(LayoutKind.Explicit, Size = 16)]
    private struct PdhFmtCounterValue
    {
        [FieldOffset(0)] public uint CStatus;
        [FieldOffset(8)] public double DoubleValue;
    }

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern int PdhOpenQuery(IntPtr dataSource, IntPtr userData, out IntPtr query);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern int PdhAddEnglishCounterW(IntPtr query, string fullCounterPath, IntPtr userData, out IntPtr counter);

    [DllImport("pdh.dll")]
    private static extern int PdhCollectQueryData(IntPtr query);

    [DllImport("pdh.dll")]
    private static extern int PdhGetFormattedCounterValue(IntPtr counter, uint format, IntPtr type, out PdhFmtCounterValue value);

    [DllImport("pdh.dll")]
    private static extern int PdhCloseQuery(IntPtr query);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateFileW(string fileName, uint desiredAccess, uint shareMode, IntPtr securityAttributes, uint creationDisposition, uint flagsAndAttributes, IntPtr templateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(IntPtr device, uint ioControlCode, byte[] inBuffer, int inBufferSize, byte[] outBuffer, int outBufferSize, out int bytesReturned, IntPtr overlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);

    internal static MiniMonitorMetrics SanitizeMetricsMask(int? raw)
    {
        if (raw is null)
            return MiniMonitorMetrics.Default;

        int masked = raw.Value & (int)MiniMonitorMetrics.All;
        return masked == 0 ? MiniMonitorMetrics.Default : (MiniMonitorMetrics)masked;
    }

    internal static int ComputeBackgroundAlpha(int bgOpacityPercent)
        => (int)Math.Round(Math.Clamp(bgOpacityPercent, 0, 100) * 255.0 / 100.0, MidpointRounding.AwayFromZero);

    internal static Color? ResolveFontColorOverride(int preset) => Math.Clamp(preset, 0, 5) switch
    {
        1 => Color.FromArgb(245, 247, 250), // Белый
        2 => Color.FromArgb(110, 240, 155), // Зелёный HUD
        3 => Color.FromArgb(255, 214, 92),  // Жёлтый
        4 => Color.FromArgb(95, 212, 255),  // Голубой
        5 => Color.FromArgb(255, 158, 92),  // Оранжевый
        _ => null                           // Авто (тема)
    };

    private sealed record MetricSpec(
        MiniMonitorMetrics Flag,
        Func<string> RowKey,
        Func<string> OptionLabel);

    private static readonly MetricSpec[] MetricSpecs =
    [
        new(MiniMonitorMetrics.Mode,
            static () => L.T("Режим:", "Mode:", "模式："),
            static () => L.T("Режим ноутбука и профиль", "Laptop mode & profile", "笔记本性能模式与配置")),
        new(MiniMonitorMetrics.Tuning,
            static () => L.T("Тюнинг:", "Tuning:", "调优："),
            static () => L.T("Буст CPU и разгон dGPU / режим iGPU", "CPU Turbo & dGPU OC / iGPU mode", "CPU 睿频与独显超频 / 核显模式")),
        new(MiniMonitorMetrics.Cpu,
            static () => "CPU:",
            static () => L.T("Процессор (°C, %, Вт, ГГц)", "CPU (°C, %, W, GHz)", "处理器（温度、负载、功耗、主频）")),
        new(MiniMonitorMetrics.Gpu,
            static () => "GPU:",
            static () => L.T("Видеокарта (°C, %, Вт, МГц)", "GPU (°C, %, W, MHz)", "显卡（温度、占用、功耗、频率）")),
        new(MiniMonitorMetrics.Fps,
            static () => "FPS:",
            static () => L.T("Счётчик FPS / 1% Low / Frametime", "FPS / 1% Low / Frametime (ETW)", "帧率 FPS / 1% Low / 帧生成时间")),
        new(MiniMonitorMetrics.Ram,
            static () => L.T("ОЗУ:", "RAM:", "内存："),
            static () => L.T("Оперативная память (°C, %, ГБ)", "RAM (°C, %, GB)", "内存（温度、占用、GB）")),
        new(MiniMonitorMetrics.Ssd,
            static () => "SSD:",
            static () => L.T("Накопитель SSD (°C, % активности диска)", "SSD drive (°C, % disk activity)", "固态硬盘 SSD（温度、磁盘活动%）")),
        new(MiniMonitorMetrics.Battery,
            static () => L.T("Батарея:", "Battery:", "电池："),
            static () => L.T("Батарея (°C, %, Вт)", "Battery (°C, %, W)", "电池（温度、电量、功率）")),
        new(MiniMonitorMetrics.SystemPower,
            static () => L.T("Система:", "System:", "整机功耗："),
            static () => L.T("Потребление системы (Вт)", "Total / chip power (W)", "整机 / 核心功耗 (W)")),
        new(MiniMonitorMetrics.Fans,
            static () => L.T("Кулеры:", "Fans:", "风扇："),
            static () => L.T("Вентиляторы (RPM, PWM %)", "Fans (RPM, PWM %)", "风扇转速与 PWM 占空比")),
        new(MiniMonitorMetrics.Display,
            static () => L.T("Экран:", "Display:", "屏幕："),
            static () => L.T("Экран (Гц, яркость %)", "Display (Hz, brightness %)", "屏幕刷新率与亮度")),
        new(MiniMonitorMetrics.Network,
            static () => L.T("Сеть:", "Network:", "网络："),
            static () => L.T("Сеть (приём ↓ / отдача ↑)", "Network (download ↓ / upload ↑)", "网络实时吞吐（下载/上传）")),
        new(MiniMonitorMetrics.Ping,
            static () => "Ping:",
            static () => L.T("Задержка сети (Ping, мс)", "Network latency (Ping, ms)", "网络延迟 (Ping, ms)")),
        new(MiniMonitorMetrics.Uptime,
            static () => L.T("Аптайм:", "Uptime:", "运行时间："),
            static () => L.T("Время работы системы", "Windows session uptime", "系统运行时长"))
    ];

    protected override bool ShowWithoutActivation => _overlayMode;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= WsExLayered | WsExToolWindow;
            if (_overlayMode)
                cp.ExStyle |= WsExNoActivate | WsExTransparent;
            return cp;
        }
    }

    protected override void WndProc(ref Message m)
    {
        if (_overlayMode && m.Msg == WmNcHitTest)
        {
            m.Result = HtTransparent;
            return;
        }
        base.WndProc(ref m);
    }

    private LiveTelemetryMiniMonitorForm(bool startTimer, Point? initialLocation = null)
    {
        _activeMask = startTimer ? HardwareSettings.MiniMonitorMetrics : MiniMonitorMetrics.Default;
        _topMostEnabled = startTimer ? HardwareSettings.MiniMonitorTopMost : true;
        _overlayMode = startTimer && HardwareSettings.MiniMonitorOverlayMode;
        _bgOpacityPercent = startTimer ? HardwareSettings.MiniMonitorBgOpacityPercent : 92;
        _textBackdrop = !startTimer || HardwareSettings.MiniMonitorTextBackdrop;
        _fontColorPreset = startTimer ? HardwareSettings.MiniMonitorFontColorPreset : 0;
        _showFrameGraph = !startTimer || HardwareSettings.MiniMonitorShowFrameGraph;

        Text = L.T("MagicTray — Мини-монитор", "MagicTray — Mini-Monitor", "MagicTray — 迷你监控");
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        TopMost = _overlayMode || _topMostEnabled;
        AutoSize = false;
        AutoScaleMode = AutoScaleMode.Dpi;

        foreach (var spec in MetricSpecs)
            _rowValues[spec.Flag] = "—";

        if (!startTimer)
        {
            ApplySnapshot(
                new TrayTelemetrySnapshot(
                    L.T("Умный", "Smart", "智能"),
                    L.T("Умный", "Smart", "智能"),
                    L.T("Станд.", "Std.", "标准"),
                    L.T("Стандартный", "Standard", "标准"),
                    52, 16.8, true, GpuController.DgpuPowerState.Sleeping,
                    null, null, "Intel Arc/UHD", 0.3, "70–90%", -10.5, 29, 10.5, SystemPowerKind.BatteryTotal, 1520, 1340, null, null, 1890, 42),
                cpuLoadPct: 14.2,
                cpuGhz: 2.85,
                ramUsedGb: 13.4,
                ramTotalGb: 32.0,
                ramLoadPct: 42,
                ramTempC: 41,
                ssdActivePct: 3.0,
                ssdTempC: 40,
                fanPwmPct: 28,
                batteryPercent: 86,
                onAc: false,
                refreshHz: 165,
                brightnessPct: 70,
                netDownBps: 425 * 1024,
                netUpBps: 48 * 1024,
                pingMs: 18,
                fpsSnapshot: new FpsMetricsSnapshot(true, false, true, 120.4, 96.2, 8.3, [8.1, 8.4, 8.2, 9.5, 8.0, 8.3]),
                uptimeMs: (3L * 3600 + 27 * 60 + 18) * 1000);
        }
        else
        {
            _tip = new ToolTip { InitialDelay = 250, ReshowDelay = 120, ShowAlways = true };
        }

        // Вычисляем стартовый размер до создания окна, чтобы тест макета получил корректные габариты.
        Size = MeasurePreferredSurfaceSize();

        if (startTimer)
        {
            var wa = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1920, 1080);
            Location = initialLocation ?? new Point(
                Math.Max(wa.Left + 8, wa.Right - Width - ThemePalette.Scale(this, 24)),
                wa.Top + ThemePalette.Scale(this, 24));
            _fpsService = new FrameRateMonitorService();
            SyncFpsServiceState();
            RefreshTelemetry();

            _timer = new System.Windows.Forms.Timer { Interval = 1000 };
            _timer.Tick += (_, _) =>
            {
                if (!IsDisposed)
                    RefreshTelemetry();
            };
            _timer.Start();

            _blinkTimer = new System.Windows.Forms.Timer { Interval = 500 };
            _blinkTimer.Tick += (_, _) =>
            {
                if (IsDisposed)
                    return;
                _alertBlinkOn = !_alertBlinkOn;
                RenderAndPushLayeredSurface();
            };
        }

        HandleCreated += (_, _) =>
        {
            if (Visible)
                RenderAndPushLayeredSurface();
        };
        Shown += (_, _) =>
        {
            RenderAndPushLayeredSurface();
            ThemePalette.ClampFormToWorkingArea(this);
        };
        DpiChanged += (_, _) =>
        {
            RenderAndPushLayeredSurface();
            ThemePalette.ClampFormToWorkingArea(this);
        };
        FormClosed += (_, _) =>
        {
            _timer?.Stop();
            _timer?.Dispose();
            _blinkTimer?.Stop();
            _blinkTimer?.Dispose();
            _fpsService?.Dispose();
            CloseSsdPdhQuery();
            IntegratedGpuMonitor.DisposeQuery();
            _tip?.Dispose();
            if (ReferenceEquals(_instance, this))
                _instance = null;
        };
    }

    internal static LiveTelemetryMiniMonitorForm CreateForLayoutTest()
        => new(startTimer: false);

    internal static bool IsOverlayModeActive
        => _instance is { IsDisposed: false, Visible: true, _overlayMode: true };

    internal static bool IsOpen
        => _instance is { IsDisposed: false, Visible: true };

    internal static void ExitOverlayMode()
    {
        HardwareSettings.MiniMonitorOverlayMode = false;
        if (_instance is { IsDisposed: false })
        {
            ReopenPreserveLocation();
            return;
        }
        ShowOrActivate();
    }

    internal static void CloseIfOpen()
    {
        if (_instance is { IsDisposed: false } inst)
            inst.Close();
    }

    internal static void ShowOrActivate()
    {
        if (_instance is { IsDisposed: false })
        {
            // Если окно в прозрачном игровом оверлее без рамки — возвращаем управление мышью.
            if (_instance._overlayMode)
            {
                ExitOverlayMode();
                return;
            }
            _instance.BringToFront();
            _instance.Activate();
            return;
        }
        _instance = new LiveTelemetryMiniMonitorForm(startTimer: true);
        _instance.Show();
        _instance.RenderAndPushLayeredSurface();
        ThemePalette.ClampFormToWorkingArea(_instance);
    }

    internal static void ToggleVisible()
    {
        if (_instance is { IsDisposed: false, Visible: true })
        {
            _instance.Close();
            return;
        }
        ShowOrActivate();
    }

    private static void ReopenPreserveLocation()
    {
        Point? loc = _instance is { IsDisposed: false } prev ? prev.Location : null;
        if (_instance is { IsDisposed: false } old)
            old.Close();

        _instance = new LiveTelemetryMiniMonitorForm(startTimer: true, initialLocation: loc);
        _instance.Show();
        _instance.RenderAndPushLayeredSurface();
        ThemePalette.ClampFormToWorkingArea(_instance);
    }

    private static void ShowOverlayExitHintToast()
    {
        ToastPopup.Show(
            L.T("Игровой оверлей включён", "Game overlay enabled", "已开启游戏叠加层"),
            L.T(
                "Клик проходит сквозь окно. Выйти: ПКМ по значку трея → «Выйти из игрового режима» или Сервис → «Мини-монитор (выйти из оверлея)».",
                "Clicks pass through. Exit via tray menu → \"Exit game overlay\" or Tools → \"Mini-monitor (exit overlay)\".",
                "鼠标点击已穿透。可通过托盘右键菜单或「工具 → 迷你监控（退出叠加层）」退出。"),
            durationMs: 4500);
    }

    internal bool IsMetricRowVisible(MiniMonitorMetrics metric)
        => (_activeMask & metric) == metric;

    internal string GetRowValueForTest(MiniMonitorMetrics metric)
        => _rowValues.GetValueOrDefault(metric, string.Empty);

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_overlayMode)
            return;

        HeaderBtnKind hit = HitTestHeaderButton(e.Location);
        if (hit != _hoveredBtn)
        {
            _hoveredBtn = hit;
            Cursor = hit != HeaderBtnKind.None ? Cursors.Hand : Cursors.SizeAll;
            if (_tip is not null)
            {
                string tipText = hit switch
                {
                    HeaderBtnKind.Pin => L.T("Закрепить поверх окон", "Always on top", "窗口置顶"),
                    HeaderBtnKind.Overlay => L.T("Игровой режим (прозрачный оверлей без рамки)", "Game overlay mode (click-through)", "游戏叠加模式（无边框穿透）"),
                    HeaderBtnKind.Settings => L.T("Настройки мини-монитора (показатели, фон, FPS)", "Mini-Monitor Settings (metrics, opacity, FPS)", "迷你监控设置（指标、透明度、FPS）"),
                    HeaderBtnKind.Close => L.T("Закрыть мини-монитор", "Close mini-monitor", "关闭迷你监控"),
                    _ => string.Empty
                };
                _tip.SetToolTip(this, tipText);
            }
            RenderAndPushLayeredSurface();
        }
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        if (_hoveredBtn != HeaderBtnKind.None || _pressedBtn != HeaderBtnKind.None)
        {
            _hoveredBtn = HeaderBtnKind.None;
            _pressedBtn = HeaderBtnKind.None;
            Cursor = Cursors.Default;
            _tip?.SetToolTip(this, string.Empty);
            RenderAndPushLayeredSurface();
        }
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (_overlayMode || e.Button != MouseButtons.Left)
            return;

        HeaderBtnKind hit = HitTestHeaderButton(e.Location);
        if (hit != HeaderBtnKind.None)
        {
            _pressedBtn = hit;
            return;
        }

        if (IsHandleCreated)
        {
            ReleaseCapture();
            _ = SendMessage(Handle, WmNcLButtonDown, new IntPtr(HtCaption), IntPtr.Zero);
        }
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (_overlayMode || e.Button != MouseButtons.Left)
            return;

        HeaderBtnKind pressed = _pressedBtn;
        _pressedBtn = HeaderBtnKind.None;
        if (pressed == HeaderBtnKind.None || HitTestHeaderButton(e.Location) != pressed)
            return;

        switch (pressed)
        {
            case HeaderBtnKind.Pin:
                bool nextPin = !_topMostEnabled;
                HardwareSettings.MiniMonitorTopMost = nextPin;
                ApplySettings(_activeMask, nextPin, _overlayMode, _bgOpacityPercent, _textBackdrop, _fontColorPreset, _showFrameGraph);
                break;

            case HeaderBtnKind.Overlay:
                HardwareSettings.MiniMonitorOverlayMode = true;
                ReopenPreserveLocation();
                ShowOverlayExitHintToast();
                break;

            case HeaderBtnKind.Settings:
                ShowSettingsDialog(this);
                break;

            case HeaderBtnKind.Close:
                Close();
                break;
        }
    }

    private HeaderBtnKind HitTestHeaderButton(Point pt)
    {
        if (_rectPin.Contains(pt)) return HeaderBtnKind.Pin;
        if (_rectOverlay.Contains(pt)) return HeaderBtnKind.Overlay;
        if (_rectGear.Contains(pt)) return HeaderBtnKind.Settings;
        if (_rectClose.Contains(pt)) return HeaderBtnKind.Close;
        return HeaderBtnKind.None;
    }

    private void SyncFpsServiceState()
    {
        if (_fpsService is null)
            return;

        if ((_activeMask & MiniMonitorMetrics.Fps) != 0)
            _fpsService.Start();
        else
            _fpsService.Stop();
    }

    internal void ApplySettings(
        MiniMonitorMetrics mask,
        bool topMost,
        bool overlayMode = false,
        int bgOpacityPercent = 92,
        bool textBackdrop = true,
        int fontColorPreset = 0,
        bool showFrameGraph = true)
    {
        _activeMask = SanitizeMetricsMask((int)mask);
        _topMostEnabled = topMost;
        _overlayMode = overlayMode;
        _bgOpacityPercent = Math.Clamp(bgOpacityPercent, 0, 100);
        _textBackdrop = textBackdrop;
        _fontColorPreset = Math.Clamp(fontColorPreset, 0, 5);
        _showFrameGraph = showFrameGraph;

        bool targetTopMost = _overlayMode || topMost;
        if (TopMost != targetTopMost)
            TopMost = targetTopMost;

        SyncFpsServiceState();
        RenderAndPushLayeredSurface();

        if (IsHandleCreated)
            ThemePalette.ClampFormToWorkingArea(this);
    }

    private Size MeasurePreferredSurfaceSize()
    {
        float scale = Math.Max(1f, DeviceDpi / 96f);
        using var bmp = new Bitmap(16, 16, PixelFormat.Format32bppPArgb);
        using var g = Graphics.FromImage(bmp);
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        var layout = ComputeSurfaceLayout(g, scale);
        return new Size(layout.TotalW, layout.TotalH);
    }

    private sealed record SurfaceLayout(
        int TotalW,
        int TotalH,
        int PadX,
        int PadY,
        int HeaderH,
        int KeyColW,
        int RowH,
        int RowGap,
        int GraphH,
        List<(MiniMonitorMetrics Flag, string Key, float KeyTextW, string Val, float ValTextW, ThermalAlertKind Alert)> VisibleRows,
        bool ShowGraph);

    private SurfaceLayout ComputeSurfaceLayout(Graphics g, float scale)
    {
        int padX = Math.Max(8, (int)Math.Round(10 * scale));
        int padY = Math.Max(6, (int)Math.Round(8 * scale));
        int hdrH = _overlayMode ? 0 : Math.Max(22, (int)Math.Round(24 * scale));
        int rowGap = Math.Max(2, (int)Math.Round(3 * scale));

        using var keyFont = new Font("Segoe UI", 12f * scale, FontStyle.Regular, GraphicsUnit.Pixel);
        using var valFont = new Font("Segoe UI", 12f * scale, FontStyle.Regular, GraphicsUnit.Pixel);
        using var hdrFont = new Font("Segoe UI", 12.5f * scale, FontStyle.Bold, GraphicsUnit.Pixel);
        using var badgeFont = new Font("Segoe UI", 11f * scale, FontStyle.Bold, GraphicsUnit.Pixel);

        var visibleRows = new List<(MiniMonitorMetrics Flag, string Key, float KeyTextW, string Val, float ValTextW, ThermalAlertKind Alert)>(MetricSpecs.Length);
        float maxKeyW = 0f;
        float maxValW = 0f;
        int measuredRowH = (int)Math.Ceiling(18f * scale);
        bool anyAlert = false;

        foreach (var spec in MetricSpecs)
        {
            if ((_activeMask & spec.Flag) != spec.Flag)
                continue;

            string key = spec.RowKey();
            string val = _rowValues.TryGetValue(spec.Flag, out string? v) && !string.IsNullOrEmpty(v) ? v : "—";
            ThermalAlertKind alert = _rowAlerts.GetValueOrDefault(spec.Flag, ThermalAlertKind.None);
            SizeF ks = g.MeasureString(key, keyFont, 800, StringFormat.GenericTypographic);
            SizeF vs = g.MeasureString(val, valFont, 1200, StringFormat.GenericTypographic);
            float alertExtraW = 0f;
            if (alert != ThermalAlertKind.None)
            {
                anyAlert = true;
                string badge = " · " + FormatAlertBadge(alert);
                alertExtraW = g.MeasureString(badge, badgeFont, 400, StringFormat.GenericTypographic).Width + (4f * scale);
            }

            maxKeyW = Math.Max(maxKeyW, ks.Width);
            maxValW = Math.Max(maxValW, vs.Width + alertExtraW);
            measuredRowH = Math.Max(measuredRowH, (int)Math.Ceiling(Math.Max(ks.Height, vs.Height) + (5f * scale)));
            visibleRows.Add((spec.Flag, key, ks.Width, val, vs.Width, alert));
        }

        int dotReserve = anyAlert ? (int)Math.Ceiling(13f * scale) : 0;
        int keyColW = (int)Math.Ceiling(maxKeyW + dotReserve + (10f * scale));
        int valColW = (int)Math.Ceiling(maxValW + (8f * scale));
        int rowsContentW = (int)Math.Ceiling(keyColW + valColW + (8f * scale));

        int hdrMinW = 0;
        if (!_overlayMode)
        {
            string title = L.T("Мониторинг", "Live Stats", "实时监控");
            float titleW = g.MeasureString(title, hdrFont, 600, StringFormat.GenericTypographic).Width;
            int btnSize = Math.Max(20, (int)Math.Round(22 * scale));
            int btnsW = (btnSize * 4) + (int)Math.Round(12 * scale);
            hdrMinW = (int)Math.Ceiling(titleW + (16f * scale) + btnsW);
        }

        bool showGraph = _showFrameGraph && (_activeMask & MiniMonitorMetrics.Fps) != 0;
        int graphMinW = showGraph ? (int)Math.Round(220 * scale) : 0;
        int graphH = showGraph ? (int)Math.Round(30 * scale) : 0;

        int innerW = Math.Max(Math.Max(rowsContentW, hdrMinW), graphMinW);
        var wa = Screen.FromControl(this).WorkingArea;
        int maxW = Math.Max((int)Math.Round(240 * scale), (int)Math.Floor(wa.Width * 0.65));
        int totalW = Math.Min(maxW, innerW + (padX * 2));

        int totalH = padY * 2;
        if (!_overlayMode)
            totalH += hdrH + (int)Math.Round(6 * scale);
        if (visibleRows.Count > 0)
            totalH += visibleRows.Count * measuredRowH + Math.Max(0, visibleRows.Count - 1) * rowGap;
        if (showGraph)
            totalH += (visibleRows.Count > 0 ? (int)Math.Round(6 * scale) : 0) + graphH;

        totalW = Math.Max(120, totalW);
        totalH = Math.Max(48, totalH);
        return new SurfaceLayout(totalW, totalH, padX, padY, hdrH, keyColW, measuredRowH, rowGap, graphH, visibleRows, showGraph);
    }

    private void RenderAndPushLayeredSurface()
    {
        if (IsDisposed || _isRenderingSurface)
            return;

        _isRenderingSurface = true;
        try
        {
            float scale = Math.Max(1f, DeviceDpi / 96f);
            SurfaceLayout layout;
            using (var probeBmp = new Bitmap(8, 8, PixelFormat.Format32bppPArgb))
            using (var probeG = Graphics.FromImage(probeBmp))
            {
                probeG.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                layout = ComputeSurfaceLayout(probeG, scale);
            }

            int w = layout.TotalW;
            int h = layout.TotalH;
            if (Size.Width != w || Size.Height != h)
                Size = new Size(w, h);

            if (!IsHandleCreated || !Visible)
                return;

            using var surface = new Bitmap(w, h, PixelFormat.Format32bppPArgb);
            using (var g = Graphics.FromImage(surface))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                g.Clear(Color.Transparent);

                DrawSurfaceContents(g, layout, scale);
            }

            PushBitmapToLayeredWindow(surface);
        }
        finally
        {
            _isRenderingSurface = false;
        }
    }

    private void DrawSurfaceContents(Graphics g, SurfaceLayout layout, float scale)
    {
        bool dark = ThemePalette.IsDarkActive;
        int bgAlpha = ComputeBackgroundAlpha(_bgOpacityPercent);
        Color baseBg = ThemePalette.Current.Background;
        Color borderBase = ThemePalette.Current.Border;

        // 1. Фон карточки — прозрачность применяется ТОЛЬКО к нему.
        // В обычном режиме при 0% оставляем едва заметную 2/255 подложку, чтобы окно оставалось перетаскиваемым мышью.
        var cardRect = new RectangleF(0.5f, 0.5f, layout.TotalW - 1f, layout.TotalH - 1f);
        float radius = 8f * scale;
        using (var cardPath = CreateRoundedRectPath(cardRect, radius))
        {
            if (bgAlpha > 0)
            {
                using var bgBrush = new SolidBrush(Color.FromArgb(bgAlpha, baseBg));
                g.FillPath(bgBrush, cardPath);
                int borderAlpha = Math.Clamp(bgAlpha + 45, 70, 220);
                using var borderPen = new Pen(Color.FromArgb(borderAlpha, borderBase), Math.Max(1f, scale));
                g.DrawPath(borderPen, cardPath);
            }
            else if (!_overlayMode)
            {
                using var hitBrush = new SolidBrush(Color.FromArgb(2, baseBg));
                g.FillPath(hitBrush, cardPath);
                using var guidePen = new Pen(Color.FromArgb(85, borderBase), Math.Max(1f, scale));
                g.DrawPath(guidePen, cardPath);
            }
        }

        int y = layout.PadY;
        Color? customFg = ResolveFontColorOverride(_fontColorPreset);

        // 2. Шапка управления (в обычном режиме всегда чёткая и кликабельная)
        if (!_overlayMode)
        {
            int hdrW = layout.TotalW - (layout.PadX * 2);
            var hdrRect = new RectangleF(layout.PadX, y, hdrW, layout.HeaderH);
            if (bgAlpha < 190)
            {
                using var hdrPill = CreateRoundedRectPath(hdrRect, 6f * scale);
                using var hdrBg = new SolidBrush(Color.FromArgb(205, ThemePalette.Current.Surface));
                g.FillPath(hdrBg, hdrPill);
            }

            using var hdrFont = new Font("Segoe UI", 12.5f * scale, FontStyle.Bold, GraphicsUnit.Pixel);
            using var titleBrush = new SolidBrush(Color.FromArgb(255, ThemePalette.Current.Foreground));
            var titleRect = new RectangleF(layout.PadX + (4f * scale), y, Math.Max(40f, hdrW - (106f * scale)), layout.HeaderH);
            using var sfLeft = new StringFormat { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter };
            g.DrawString(L.T("Мониторинг", "Live Stats", "实时监控"), hdrFont, titleBrush, titleRect, sfLeft);

            int btnW = Math.Max(20, (int)Math.Round(22 * scale));
            int btnH = Math.Max(18, layout.HeaderH - (int)Math.Round(4 * scale));
            int btnY = y + ((layout.HeaderH - btnH) / 2);
            int gap = Math.Max(3, (int)Math.Round(3 * scale));
            int rightX = layout.TotalW - layout.PadX;

            _rectClose = new Rectangle(rightX - btnW, btnY, btnW, btnH);
            _rectGear = new Rectangle(_rectClose.Left - gap - btnW, btnY, btnW, btnH);
            _rectOverlay = new Rectangle(_rectGear.Left - gap - btnW, btnY, btnW, btnH);
            _rectPin = new Rectangle(_rectOverlay.Left - gap - btnW, btnY, btnW, btnH);

            DrawHeaderButton(g, _rectPin, "📌", HeaderBtnKind.Pin, active: _topMostEnabled, scale);
            DrawHeaderButton(g, _rectOverlay, "🎮", HeaderBtnKind.Overlay, active: false, scale);
            DrawHeaderButton(g, _rectGear, "⚙", HeaderBtnKind.Settings, active: false, scale);
            DrawHeaderButton(g, _rectClose, "✕", HeaderBtnKind.Close, active: false, scale);

            y += layout.HeaderH + (int)Math.Round(6 * scale);
        }
        else
        {
            _rectPin = _rectOverlay = _rectGear = _rectClose = Rectangle.Empty;
        }

        // 3. Строки телеметрии — ЕДИНЫЙ цвет шрифта (без выделения «Режима» другим цветом), 100% непрозрачность текста
        Color valFg = Color.FromArgb(255, customFg ?? ThemePalette.Current.Foreground);
        Color keyFg = customFg is { } cf
            ? Color.FromArgb(255, (int)Math.Round(cf.R * 0.80), (int)Math.Round(cf.G * 0.80), (int)Math.Round(cf.B * 0.80))
            : Color.FromArgb(255, ThemePalette.Current.MutedForeground);

        Color pillFill = dark ? Color.FromArgb(220, 14, 17, 23) : Color.FromArgb(234, 245, 248, 252);
        Color pillBorder = dark ? Color.FromArgb(145, 70, 82, 102) : Color.FromArgb(150, 180, 192, 210);
        Color shadowColor = dark ? Color.FromArgb(185, 0, 0, 0) : Color.FromArgb(135, 255, 255, 255);

        using var keyFont = new Font("Segoe UI", 12f * scale, FontStyle.Regular, GraphicsUnit.Pixel);
        using var valFont = new Font("Segoe UI", 12f * scale, FontStyle.Regular, GraphicsUnit.Pixel);
        using var alertBadgeFont = new Font("Segoe UI", 11f * scale, FontStyle.Bold, GraphicsUnit.Pixel);
        using var keyBrush = new SolidBrush(keyFg);
        using var valBrush = new SolidBrush(valFg);
        using var shadowBrush = new SolidBrush(shadowColor);
        using var sfRow = new StringFormat { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap };

        Color alertRedBright = Color.FromArgb(255, 255, 76, 76);
        Color alertRedDim = Color.FromArgb(255, 195, 58, 58);
        Color alertGlow = Color.FromArgb(135, 255, 65, 65);
        using var alertBrush = new SolidBrush(_alertBlinkOn ? alertRedBright : alertRedDim);
        using var alertHaloBrush = new SolidBrush(alertGlow);

        int contentW = Math.Max(80, layout.TotalW - (layout.PadX * 2));
        float rowRadius = 4.5f * scale;
        float textPadX = _textBackdrop ? 5f * scale : 2f * scale;

        foreach (var (_, key, keyTextW, val, valTextW, alert) in layout.VisibleRows)
        {
            var rowRect = new RectangleF(layout.PadX, y, contentW, layout.RowH);
            bool hasAlert = alert != ThermalAlertKind.None;

            // Подложка под шрифт работает в ОБОИХ режимах (и в обычном окне, и в игровом оверлее)
            if (_textBackdrop)
            {
                using var path = CreateRoundedRectPath(rowRect, rowRadius);
                using var pBrush = new SolidBrush(pillFill);
                g.FillPath(pBrush, path);
                if (hasAlert)
                {
                    using var aPen = new Pen(_alertBlinkOn ? Color.FromArgb(215, 255, 76, 76) : Color.FromArgb(110, 195, 58, 58), Math.Max(1f, scale));
                    g.DrawPath(aPen, path);
                }
                else if (bgAlpha >= 190)
                {
                    using var pPen = new Pen(pillBorder, Math.Max(1f, scale));
                    g.DrawPath(pPen, path);
                }
            }

            var kRect = new RectangleF(layout.PadX + textPadX, y, Math.Max(20f, layout.KeyColW - textPadX), layout.RowH);
            float valX = layout.PadX + layout.KeyColW + (4f * scale);
            float valMaxRight = layout.PadX + contentW - textPadX;
            var vRect = new RectangleF(valX, y, Math.Max(30f, valMaxRight - valX), layout.RowH);

            if (!_textBackdrop && bgAlpha < 185)
            {
                g.DrawString(key, keyFont, shadowBrush, new RectangleF(kRect.X + 1f, kRect.Y + 1f, kRect.Width, kRect.Height), sfRow);
                g.DrawString(val, valFont, shadowBrush, new RectangleF(vRect.X + 1f, vRect.Y + 1f, vRect.Width, vRect.Height), sfRow);
            }

            g.DrawString(key, keyFont, keyBrush, kRect, sfRow);

            // Мигающий красный индикатор рядом с обозначением чипа / ОЗУ / батареи при троттлинге или перегреве
            if (hasAlert)
            {
                float dotD = 7f * scale;
                float dotX = kRect.X + keyTextW + (5f * scale);
                float dotY = y + ((layout.RowH - dotD) * 0.5f);
                if (_alertBlinkOn)
                {
                    float haloD = 11f * scale;
                    g.FillEllipse(alertHaloBrush, dotX - ((haloD - dotD) * 0.5f), dotY - ((haloD - dotD) * 0.5f), haloD, haloD);
                }
                g.FillEllipse(alertBrush, dotX, dotY, dotD, dotD);
            }

            g.DrawString(val, valFont, valBrush, vRect, sfRow);

            if (hasAlert)
            {
                float badgeX = valX + valTextW + (2f * scale);
                if (badgeX + (28f * scale) < valMaxRight)
                {
                    string badge = " · " + FormatAlertBadge(alert);
                    var bRect = new RectangleF(badgeX, y, Math.Max(20f, valMaxRight - badgeX), layout.RowH);
                    if (!_textBackdrop && bgAlpha < 185)
                        g.DrawString(badge, alertBadgeFont, shadowBrush, new RectangleF(bRect.X + 1f, bRect.Y + 1f, bRect.Width, bRect.Height), sfRow);
                    g.DrawString(badge, alertBadgeFont, alertBrush, bRect, sfRow);
                }
            }

            y += layout.RowH + layout.RowGap;
        }

        // 4. График времени кадра (Frametime) — сам график и сетка всегда с 100% альфой
        if (layout.ShowGraph)
        {
            if (layout.VisibleRows.Count > 0)
                y += (int)Math.Round(3 * scale);

            var graphRect = new RectangleF(layout.PadX, y, contentW, layout.GraphH);
            Color graphFill = _textBackdrop
                ? pillFill
                : Color.FromArgb(Math.Max(165, bgAlpha), ThemePalette.Current.Surface);
            using (var gPath = CreateRoundedRectPath(graphRect, 4.5f * scale))
            {
                using var gBrush = new SolidBrush(graphFill);
                g.FillPath(gBrush, gPath);
            }

            Color accent = Color.FromArgb(255, customFg ?? ThemePalette.Current.Accent);
            using var bPen = new Pen(Color.FromArgb(180, accent), Math.Max(1f, scale));
            using (var gPath = CreateRoundedRectPath(graphRect, 4.5f * scale))
                g.DrawPath(bPen, gPath);

            double maxMs = 33.3;
            for (int i = 0; i < _frameSamples.Length; i++)
            {
                if (_frameSamples[i] > maxMs)
                    maxMs = Math.Min(100.0, _frameSamples[i]);
            }

            // Пунктирная линия ориентира 16.7 мс (60 FPS)
            float y60 = graphRect.Bottom - (float)((16.7 / maxMs) * (graphRect.Height - 6f * scale)) - (3f * scale);
            if (y60 > graphRect.Top + (3f * scale) && y60 < graphRect.Bottom - (3f * scale))
            {
                using var gridPen = new Pen(Color.FromArgb(100, ThemePalette.Current.MutedForeground), Math.Max(1f, scale))
                {
                    DashStyle = DashStyle.Dot
                };
                g.DrawLine(gridPen, graphRect.Left + (3f * scale), y60, graphRect.Right - (3f * scale), y60);
            }

            if (_frameSamples.Length >= 2)
            {
                float padIn = 3f * scale;
                float innerW = Math.Max(10f, graphRect.Width - padIn * 2f);
                float innerH = Math.Max(6f, graphRect.Height - padIn * 2f);
                float stepX = innerW / Math.Max(1, _frameSamples.Length - 1);
                var pts = new PointF[_frameSamples.Length];
                for (int i = 0; i < _frameSamples.Length; i++)
                {
                    float px = graphRect.Left + padIn + (i * stepX);
                    float ratio = (float)Math.Clamp(_frameSamples[i] / maxMs, 0.0, 1.0);
                    float py = graphRect.Top + padIn + (innerH * (1f - ratio));
                    pts[i] = new PointF(px, py);
                }

                using var linePen = new Pen(accent, Math.Max(1.5f, 1.7f * scale))
                {
                    LineJoin = LineJoin.Round,
                    StartCap = LineCap.Round,
                    EndCap = LineCap.Round
                };
                g.DrawLines(linePen, pts);
            }
            else
            {
                using var hintFont = new Font("Segoe UI", 9.5f * scale, FontStyle.Regular, GraphicsUnit.Pixel);
                using var hintBrush = new SolidBrush(Color.FromArgb(255, ThemePalette.Current.MutedForeground));
                using var sfC = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
                g.DrawString("Frametime (ms)", hintFont, hintBrush, graphRect, sfC);
            }
        }
    }

    private void DrawHeaderButton(Graphics g, Rectangle rect, string glyph, HeaderBtnKind kind, bool active, float scale)
    {
        bool hovered = _hoveredBtn == kind;
        var rectF = new RectangleF(rect.X, rect.Y, rect.Width, rect.Height);
        using var path = CreateRoundedRectPath(rectF, 4f * scale);

        if (active)
        {
            using var br = new SolidBrush(Color.FromArgb(245, ThemePalette.Current.Accent));
            g.FillPath(br, path);
        }
        else if (hovered)
        {
            Color hv = kind == HeaderBtnKind.Close
                ? Color.FromArgb(215, 205, 65, 65)
                : Color.FromArgb(225, ThemePalette.Current.Accent);
            using var br = new SolidBrush(hv);
            g.FillPath(br, path);
        }
        else
        {
            using var br = new SolidBrush(Color.FromArgb(180, ThemePalette.Current.ButtonBack));
            g.FillPath(br, path);
        }

        Color fg = active || hovered ? Color.White : Color.FromArgb(255, ThemePalette.Current.Foreground);
        using var fnt = new Font("Segoe UI Symbol", 11f * scale, FontStyle.Regular, GraphicsUnit.Pixel);
        using var fgBrush = new SolidBrush(fg);
        using var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        g.DrawString(glyph, fnt, fgBrush, rectF, sf);
    }

    private void PushBitmapToLayeredWindow(Bitmap surface)
    {
        IntPtr screenDc = GetDC(IntPtr.Zero);
        if (screenDc == IntPtr.Zero)
            return;

        IntPtr memDc = IntPtr.Zero;
        IntPtr hBitmap = IntPtr.Zero;
        IntPtr oldBitmap = IntPtr.Zero;
        try
        {
            memDc = CreateCompatibleDC(screenDc);
            if (memDc == IntPtr.Zero)
                return;

            hBitmap = surface.GetHbitmap(Color.FromArgb(0));
            if (hBitmap == IntPtr.Zero)
                return;

            oldBitmap = SelectObject(memDc, hBitmap);
            var size = new SIZE { cx = surface.Width, cy = surface.Height };
            var srcPt = new POINT { x = 0, y = 0 };
            var blend = new BLENDFUNCTION
            {
                BlendOp = AcSrcOver,
                BlendFlags = 0,
                SourceConstantAlpha = 255,
                AlphaFormat = AcSrcAlpha
            };

            _ = UpdateLayeredWindow(Handle, screenDc, IntPtr.Zero, ref size, memDc, ref srcPt, 0, ref blend, UlwAlpha);
        }
        finally
        {
            if (oldBitmap != IntPtr.Zero && memDc != IntPtr.Zero)
                _ = SelectObject(memDc, oldBitmap);
            if (hBitmap != IntPtr.Zero)
                _ = DeleteObject(hBitmap);
            if (memDc != IntPtr.Zero)
                _ = DeleteDC(memDc);
            _ = ReleaseDC(IntPtr.Zero, screenDc);
        }
    }

    private static GraphicsPath CreateRoundedRectPath(RectangleF bounds, float radius)
    {
        var path = new GraphicsPath();
        float d = Math.Min(Math.Min(bounds.Width, bounds.Height), Math.Max(2f, radius * 2f));
        path.AddArc(bounds.Left, bounds.Top, d, d, 180, 90);
        path.AddArc(bounds.Right - d, bounds.Top, d, d, 270, 90);
        path.AddArc(bounds.Right - d, bounds.Bottom - d, d, d, 0, 90);
        path.AddArc(bounds.Left, bounds.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    internal static bool IsMiniMonitorHotkeyRegistered { get; set; }

    internal static CustomHotkeyManager.HotkeyValidationResult GetCurrentHotkeyConflict()
    {
        uint mods = HardwareSettings.MiniMonitorHotkeyModifiers;
        uint key = HardwareSettings.MiniMonitorHotkeyKey;
        if (mods == 0 || key == 0)
            return new CustomHotkeyManager.HotkeyValidationResult(CustomHotkeyManager.HotkeyConflictKind.None, null);

        if (CustomHotkeyManager.TryGetReservedShortcutReason(mods, key, out string? reservedReason))
            return new CustomHotkeyManager.HotkeyValidationResult(CustomHotkeyManager.HotkeyConflictKind.ReservedSystemOrEditor, reservedReason);

        if (CustomHotkeyManager.TryFindInternalMagicTrayOwner(mods, key, "mini_monitor", out string? internalOwner))
            return new CustomHotkeyManager.HotkeyValidationResult(CustomHotkeyManager.HotkeyConflictKind.UsedByMagicTray, internalOwner);

        if (!IsMiniMonitorHotkeyRegistered)
        {
            return new CustomHotkeyManager.HotkeyValidationResult(
                CustomHotkeyManager.HotkeyConflictKind.OccupiedByOtherApp,
                L.T("Другая программа в Windows", "Another app in Windows", "Windows 中的其他程序"));
        }

        return new CustomHotkeyManager.HotkeyValidationResult(CustomHotkeyManager.HotkeyConflictKind.None, null);
    }

    internal static string FormatHotkeyLabel()
    {
        uint mods = HardwareSettings.MiniMonitorHotkeyModifiers;
        uint key = HardwareSettings.MiniMonitorHotkeyKey;
        return mods != 0 && key != 0
            ? ClipboardHistoryService.FormatCombo(mods, key)
            : L.T("Не назначен", "Not set", "未设置");
    }

    private static bool ShowMiniMonitorHotkeyPicker(IWin32Window owner)
    {
        using var captureSuspension = CustomHotkeyManager.SuspendAllHotkeysForCapture();
        using var form = new Form
        {
            Text = L.T("Хоткей мини-монитора", "Mini-Monitor Hotkey", "迷你监控快捷键"),
            FormBorderStyle = FormBorderStyle.FixedDialog,
            StartPosition = FormStartPosition.CenterParent,
            MaximizeBox = false,
            MinimizeBox = false,
            ShowInTaskbar = false,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            KeyPreview = true
        };
        if (owner is Form f && !f.IsDisposed)
            form.TopMost = f.TopMost;
        form.Padding = ThemePalette.ScalePadding(form, 14);

        uint pickedMod = HardwareSettings.MiniMonitorHotkeyModifiers;
        uint pickedKey = HardwareSettings.MiniMonitorHotkeyKey;

        var root = new TableLayoutPanel { ColumnCount = 1, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Dock = DockStyle.Fill };
        root.Controls.Add(new Label
        {
            Text = L.T("Нажмите сочетание клавиш (Ctrl / Alt / Shift + клавиша):", "Press shortcut (Ctrl / Alt / Shift + key):", "请按下组合键（Ctrl / Alt / Shift + 按键）："),
            AutoSize = true,
            Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 8)
        });
        var box = new TextBox
        {
            Width = ThemePalette.Scale(form, 280),
            ReadOnly = true,
            TextAlign = HorizontalAlignment.Center,
            Font = ThemePalette.TitleFont,
            Text = FormatHotkeyLabel(),
            Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 6)
        };
        var lblStatus = new Label
        {
            AutoSize = true,
            Font = ThemePalette.SmallFont,
            MaximumSize = new Size(ThemePalette.Scale(form, 320), 0),
            Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 10)
        };
        var btns = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, WrapContents = true, AutoSize = true };
        var btnSave = new Button { Text = L.T("Сохранить", "Save", "保存"), Tag = "primary", AutoSize = true, Padding = ThemePalette.ScalePadding(form, 10, 3, 10, 3), Margin = ThemePalette.ScalePadding(form, 0, 0, 6, 2), DialogResult = DialogResult.OK };
        var btnClear = new Button { Text = L.T("Отключить", "Disable", "禁用"), AutoSize = true, Padding = ThemePalette.ScalePadding(form, 10, 3, 10, 3), Margin = ThemePalette.ScalePadding(form, 0, 0, 6, 2) };
        var btnCancel = new Button { Text = L.T("Отмена", "Cancel", "取消"), AutoSize = true, Padding = ThemePalette.ScalePadding(form, 10, 3, 10, 3), DialogResult = DialogResult.Cancel };
        btns.Controls.AddRange([btnSave, btnClear, btnCancel]);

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
                    "mini_monitor",
                    CustomHotkeyManager.TryProbeGlobalHotkeyFree);
                lblStatus.Text = CustomHotkeyManager.FormatValidationMessage(check);
                lblStatus.Tag = check.HasConflict ? "danger" : "success";
                btnSave.Enabled = check.Kind is CustomHotkeyManager.HotkeyConflictKind.None
                    or CustomHotkeyManager.HotkeyConflictKind.OccupiedByOtherApp;
            }
            ThemePalette.Apply(lblStatus);
            if (form.IsHandleCreated)
                ThemePalette.EnsureFormFitsContent(form);
        }

        btnClear.Click += (_, _) =>
        {
            pickedMod = 0;
            pickedKey = 0;
            box.Text = L.T("Не назначен", "Not set", "未设置");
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
            uint m = 0;
            if (e.Control) m |= 0x0002;
            if (e.Alt) m |= 0x0001;
            if (e.Shift) m |= 0x0004;
            if (m == 0)
            {
                box.Text = L.T("Нужен Ctrl, Alt или Shift", "Requires Ctrl, Alt or Shift", "需要 Ctrl、Alt 或 Shift");
                return;
            }
            pickedMod = m;
            pickedKey = (uint)e.KeyCode;
            box.Text = ClipboardHistoryService.FormatCombo(pickedMod, pickedKey);
            UpdateStatus();
        };
        root.Controls.AddRange([box, lblStatus, btns]);
        form.Controls.Add(root);
        form.AcceptButton = btnSave;
        form.CancelButton = btnCancel;
        UpdateStatus();
        ThemePalette.Apply(form);
        ThemePalette.ClampFormToWorkingArea(form);
        form.Shown += (_, _) => ThemePalette.EnsureFormFitsContent(form);
        form.DpiChanged += (_, _) => ThemePalette.EnsureFormFitsContent(form);
        if (ThemePalette.ShowDialogSafe(form, owner) == DialogResult.OK)
        {
            HardwareSettings.MiniMonitorHotkeyModifiers = pickedMod;
            HardwareSettings.MiniMonitorHotkeyKey = pickedKey;
            HotkeyChanged?.Invoke();
            return true;
        }
        return false;
    }

    internal static Form BuildSettingsDialogForTest() => BuildSettingsDialogCore(null);

    internal static void ShowSettingsDialog(IWin32Window? owner, Action? onApplied = null)
    {
        IWin32Window? safeOwner = owner is Control ownerCtrl && (ownerCtrl.IsDisposed || ownerCtrl.Disposing || !ownerCtrl.IsHandleCreated)
            ? null
            : owner;
        using var dlg = BuildSettingsDialogCore(onApplied);
        if (safeOwner is Form ownerForm && !ownerForm.IsDisposed && !ownerForm.Disposing)
        {
            dlg.TopMost = ownerForm.TopMost;
            dlg.StartPosition = FormStartPosition.CenterParent;
        }
        dlg.Shown += (_, _) =>
        {
            dlg.Activate();
            dlg.BringToFront();
        };
        if (safeOwner is not null)
            dlg.ShowDialog(safeOwner);
        else
            dlg.ShowDialog();
    }

    private static Form BuildSettingsDialogCore(Action? onApplied)
    {
        var form = new Form
        {
            Text = L.T("Настройка мини-монитора", "Mini-Monitor Settings", "自定义迷你监控指标"),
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

        bool needAdminRow = !ExtendedTools.IsAdmin();
        var root = new TableLayoutPanel
        {
            ColumnCount = 1,
            RowCount = needAdminRow ? 6 : 5,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Fill
        };

        var presetFlow = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = true,
            AutoSize = true,
            Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 6)
        };
        var btnPresetCompact = new Button { Text = L.T("Компактно", "Compact", "精简"), Font = ThemePalette.SmallFont, AutoSize = true, Padding = ThemePalette.ScalePadding(form, 8, 2, 8, 2), Margin = ThemePalette.ScalePadding(form, 0, 0, 6, 2) };
        var btnPresetDefault = new Button { Text = L.T("Стандарт", "Standard", "标准"), Font = ThemePalette.SmallFont, AutoSize = true, Padding = ThemePalette.ScalePadding(form, 8, 2, 8, 2), Margin = ThemePalette.ScalePadding(form, 0, 0, 6, 2) };
        var btnPresetAll = new Button { Text = L.T("Выбрать всё", "Select all", "全选"), Font = ThemePalette.SmallFont, AutoSize = true, Padding = ThemePalette.ScalePadding(form, 8, 2, 8, 2), Margin = new Padding(0, 0, 0, 2) };
        presetFlow.Controls.AddRange([btnPresetCompact, btnPresetDefault, btnPresetAll]);
        root.Controls.Add(presetFlow, 0, 0);

        var metricsCard = new Panel
        {
            Tag = "card",
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Padding = ThemePalette.ScalePadding(form, 10, 6, 10, 6),
            Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 6)
        };

        int cols = 2;
        int rowsCount = (MetricSpecs.Length + 1) / cols;
        var grid = new TableLayoutPanel
        {
            ColumnCount = cols,
            RowCount = rowsCount,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Tag = "card"
        };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

        MiniMonitorMetrics currentMask = HardwareSettings.MiniMonitorMetrics;
        var checkBoxes = new List<(MiniMonitorMetrics Flag, CheckBox Box)>(MetricSpecs.Length);
        var btnSave = new Button { Text = L.T("Применить", "Apply", "应用"), Tag = "primary", AutoSize = true, Padding = ThemePalette.ScalePadding(form, 12, 4, 12, 4), Margin = ThemePalette.ScalePadding(form, 6, 0, 0, 0) };

        void SyncSaveEnabled()
            => btnSave.Enabled = checkBoxes.Any(x => x.Box.Checked);

        for (int i = 0; i < MetricSpecs.Length; i++)
        {
            var spec = MetricSpecs[i];
            var cb = new CheckBox
            {
                Text = spec.OptionLabel(),
                Checked = (currentMask & spec.Flag) == spec.Flag,
                Font = ThemePalette.SmallFont,
                AutoSize = true,
                MaximumSize = new Size(ThemePalette.Scale(form, 265), 0),
                Margin = ThemePalette.ScalePadding(form, 0, 1, i < rowsCount ? 12 : 0, 1)
            };
            cb.CheckedChanged += (_, _) => SyncSaveEnabled();
            checkBoxes.Add((spec.Flag, cb));
            grid.Controls.Add(cb, i / rowsCount, i % rowsCount);
        }
        metricsCard.Controls.Add(grid);
        root.Controls.Add(metricsCard, 0, 1);

        var styleCard = new Panel
        {
            Tag = "card",
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Padding = ThemePalette.ScalePadding(form, 10, 6, 10, 6),
            Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 6)
        };
        var styleFlow = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, Tag = "card", Margin = new Padding(0) };

        var modeChecksRow = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, WrapContents = true, AutoSize = true, Tag = "card", Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 4) };
        var cbTopMost = new CheckBox
        {
            Text = L.T("Поверх окон (TopMost)", "Always on top", "窗口置顶"),
            Checked = HardwareSettings.MiniMonitorTopMost,
            Font = ThemePalette.SmallFont,
            AutoSize = true,
            Margin = ThemePalette.ScalePadding(form, 0, 0, 12, 2)
        };
        var cbGraph = new CheckBox
        {
            Text = L.T("График FPS/кадров", "Frametime graph", "帧生成曲线图"),
            Checked = HardwareSettings.MiniMonitorShowFrameGraph,
            Font = ThemePalette.SmallFont,
            AutoSize = true,
            Margin = ThemePalette.ScalePadding(form, 0, 0, 12, 2)
        };
        var cbBackdrop = new CheckBox
        {
            Text = L.T("Подложка под шрифт", "Text pill backdrop", "文字半透明底纹"),
            Checked = HardwareSettings.MiniMonitorTextBackdrop,
            Font = ThemePalette.SmallFont,
            AutoSize = true,
            Margin = new Padding(0, 0, 0, 2)
        };
        modeChecksRow.Controls.AddRange([cbTopMost, cbGraph, cbBackdrop]);

        var visualRow = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, WrapContents = true, AutoSize = true, Tag = "card", Margin = new Padding(0) };
        int initOpacity = HardwareSettings.MiniMonitorBgOpacityPercent;
        int fixedOpacityW = TextRenderer.MeasureText(
            L.T("Фон: 100%", "Background: 100%", "背景透明度：100%"),
            ThemePalette.SmallFont).Width + ThemePalette.Scale(form, 8);
        var lblOpacity = new Label
        {
            Text = L.T($"Фон: {initOpacity}%", $"Background: {initOpacity}%", $"背景透明度：{initOpacity}%"),
            Font = ThemePalette.SmallFont,
            AutoSize = false,
            Size = new Size(fixedOpacityW, ThemePalette.Scale(form, 22)),
            TextAlign = ContentAlignment.MiddleLeft,
            Margin = ThemePalette.ScalePadding(form, 0, 1, 6, 0)
        };
        var trkOpacity = new TrackBar
        {
            Minimum = 0,
            Maximum = 20,
            Value = Math.Clamp(initOpacity / 5, 0, 20),
            TickFrequency = 2,
            AutoSize = false,
            Size = ThemePalette.ScaleSize(form, 120, 24),
            Margin = ThemePalette.ScalePadding(form, 0, 0, 12, 0)
        };
        trkOpacity.ValueChanged += (_, _) =>
        {
            int pct = trkOpacity.Value * 5;
            lblOpacity.Text = L.T($"Фон: {pct}%", $"Background: {pct}%", $"背景透明度：{pct}%");
        };

        visualRow.Controls.AddRange([lblOpacity, trkOpacity, new Label
        {
            Text = L.T("Цвет шрифта:", "Font color:", "字体颜色："),
            Font = ThemePalette.SmallFont,
            AutoSize = true,
            Margin = ThemePalette.ScalePadding(form, 0, 4, 6, 0)
        }]);
        var cmbColor = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Font = ThemePalette.SmallFont, Margin = new Padding(0) };
        cmbColor.Items.AddRange([
            L.T("Авто (тема)", "Auto (theme)", "自动（跟随主题）"),
            L.T("Белый", "White", "纯白"),
            L.T("Зелёный HUD", "HUD Green", "HUD 绿"),
            L.T("Жёлтый", "Yellow", "亮黄"),
            L.T("Голубой", "Cyan", "青蓝"),
            L.T("Оранжевый", "Orange", "橙色")
        ]);
        cmbColor.Width = ThemePalette.MeasureComboWidth(cmbColor, form, 130);
        cmbColor.SelectedIndex = Math.Clamp(HardwareSettings.MiniMonitorFontColorPreset, 0, cmbColor.Items.Count - 1);
        visualRow.Controls.Add(cmbColor);

        styleFlow.Controls.AddRange([modeChecksRow, visualRow]);
        styleCard.Controls.Add(styleFlow);
        root.Controls.Add(styleCard, 0, 2);

        var hkRow = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, WrapContents = true, AutoSize = true, Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 6) };
        var lblHk = new Label
        {
            Font = ThemePalette.SmallFont,
            AutoSize = true,
            Margin = ThemePalette.ScalePadding(form, 0, 4, 8, 0)
        };
        void RefreshHotkeyLabel()
        {
            var conflict = GetCurrentHotkeyConflict();
            string baseText = L.T($"Глобальный хоткей: {FormatHotkeyLabel()}", $"Global hotkey: {FormatHotkeyLabel()}", $"全局快捷键：{FormatHotkeyLabel()}");
            if (conflict.HasConflict)
            {
                string badge = conflict.Kind switch
                {
                    CustomHotkeyManager.HotkeyConflictKind.ReservedSystemOrEditor => L.T("⚠ системное", "⚠ reserved", "⚠ 系统保留"),
                    CustomHotkeyManager.HotkeyConflictKind.UsedByMagicTray => L.T("⚠ конфликт", "⚠ conflict", "⚠ 内部冲突"),
                    _ => L.T("⚠ занято", "⚠ in use", "⚠ 已被占用")
                };
                lblHk.Text = $"{baseText}  ({badge})";
                lblHk.Tag = "danger";
            }
            else
            {
                lblHk.Text = baseText;
                lblHk.Tag = null;
            }
            ThemePalette.Apply(lblHk);
        }
        RefreshHotkeyLabel();
        var btnHk = new Button
        {
            Text = L.T("Назначить хоткей…", "Set hotkey...", "设置快捷键..."),
            Font = ThemePalette.SmallFont,
            AutoSize = true,
            Padding = ThemePalette.ScalePadding(form, 8, 2, 8, 2)
        };
        btnHk.Click += (_, _) =>
        {
            if (ShowMiniMonitorHotkeyPicker(form))
                RefreshHotkeyLabel();
        };
        hkRow.Controls.AddRange([lblHk, btnHk]);
        root.Controls.Add(hkRow, 0, 3);

        void PersistDialogSettings(bool forceFpsOn = false)
        {
            int nextRaw = 0;
            foreach (var (flag, box) in checkBoxes)
            {
                if (box.Checked)
                    nextRaw |= (int)flag;
            }
            if (forceFpsOn)
                nextRaw |= (int)MiniMonitorMetrics.Fps;

            HardwareSettings.MiniMonitorMetrics = SanitizeMetricsMask(nextRaw);
            HardwareSettings.MiniMonitorTopMost = cbTopMost.Checked;
            HardwareSettings.MiniMonitorBgOpacityPercent = trkOpacity.Value * 5;
            HardwareSettings.MiniMonitorTextBackdrop = cbBackdrop.Checked;
            HardwareSettings.MiniMonitorFontColorPreset = Math.Clamp(cmbColor.SelectedIndex, 0, 5);
            HardwareSettings.MiniMonitorShowFrameGraph = cbGraph.Checked;
        }

        if (needAdminRow)
        {
            var fpsAdminRow = new FlowLayoutPanel
            {
                FlowDirection = FlowDirection.TopDown,
                WrapContents = false,
                AutoSize = true,
                Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 8)
            };
            var lblFpsAdmin = new Label
            {
                Text = L.T(
                    "Для счётчика FPS (безопасный ETW без внедрения в процессы игр) требуются права администратора:",
                    "FPS counter (safe ETW without game DLL injection) requires Administrator privileges:",
                    "FPS 帧率统计（无需向游戏注入 DLL 的安全 ETW 方式）需要管理员权限："),
                Font = ThemePalette.SmallFont,
                Tag = "muted",
                AutoSize = true,
                MaximumSize = new Size(ThemePalette.Scale(form, 520), 0),
                Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 4)
            };
            var btnRestartAdminFps = new Button
            {
                Text = L.T("🛡 Перезапустить от администратора для FPS (UAC)", "🛡 Restart as Admin for FPS (UAC)", "🛡 以管理员身份重启以启用 FPS (UAC)"),
                Font = ThemePalette.SmallFont,
                AutoSize = true,
                Padding = ThemePalette.ScalePadding(form, 8, 3, 8, 3),
                Margin = new Padding(0)
            };
            btnRestartAdminFps.Click += (_, _) =>
            {
                try
                {
                    PersistDialogSettings(forceFpsOn: true);
                    string exePath = Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "MagicTray.exe");
                    string restartArgs = AppPaths.AppendPortableArg($"--restart-after {Environment.ProcessId} --open-mini-monitor");
                    Process.Start(new ProcessStartInfo(exePath, restartArgs)
                    {
                        UseShellExecute = true,
                        Verb = "runas"
                    });
                    form.Close();
                    CloseIfOpen();
                    Application.Exit();
                }
                catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
                {
                    ToastPopup.Show(
                        L.T("Запуск отменён", "Elevation cancelled", "已取消授权"),
                        L.T("Права администратора не выданы; работа продолжается в обычном режиме.", "UAC prompt cancelled; continuing without elevation.", "未授予管理员权限，将继续以普通模式运行。"),
                        durationMs: 3000);
                }
                catch (Exception ex)
                {
                    AppLog.Error("MiniMonitor elevate restart failed", ex);
                    MessageBox.Show(form, ex.Message, "MagicTray", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            };
            fpsAdminRow.Controls.AddRange([lblFpsAdmin, btnRestartAdminFps]);
            root.Controls.Add(fpsAdminRow, 0, 4);
        }

        void ApplyPreset(MiniMonitorMetrics preset, bool graphOn)
        {
            foreach (var (flag, box) in checkBoxes)
                box.Checked = (preset & flag) == flag;
            cbGraph.Checked = graphOn;
            trkOpacity.Value = 17; // 85% (фон включён)
            cmbColor.SelectedIndex = 0; // Авто (тема)
            SyncSaveEnabled();
        }
        btnPresetCompact.Click += (_, _) => ApplyPreset(MiniMonitorMetrics.Compact, graphOn: false);
        btnPresetDefault.Click += (_, _) => ApplyPreset(MiniMonitorMetrics.Default, graphOn: true);
        btnPresetAll.Click += (_, _) => ApplyPreset(MiniMonitorMetrics.All, graphOn: true);

        var footer = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, WrapContents = true, AutoSize = true, Dock = DockStyle.Fill };
        var btnCancel = new Button { Text = L.T("Отмена", "Cancel", "取消"), AutoSize = true, Padding = ThemePalette.ScalePadding(form, 12, 4, 12, 4), DialogResult = DialogResult.Cancel };
        btnSave.Click += (_, _) =>
        {
            PersistDialogSettings();

            MiniMonitorMetrics sanitized = HardwareSettings.MiniMonitorMetrics;
            bool topMost = HardwareSettings.MiniMonitorTopMost;
            bool overlay = HardwareSettings.MiniMonitorOverlayMode;
            int nextOpacity = HardwareSettings.MiniMonitorBgOpacityPercent;
            bool nextBackdrop = HardwareSettings.MiniMonitorTextBackdrop;
            int nextColor = HardwareSettings.MiniMonitorFontColorPreset;
            bool nextGraph = HardwareSettings.MiniMonitorShowFrameGraph;

            if (_instance is { IsDisposed: false })
            {
                bool overlayChanged = _instance._overlayMode != overlay;
                _instance.ApplySettings(sanitized, topMost, overlay, nextOpacity, nextBackdrop, nextColor, nextGraph);
                if (overlayChanged)
                {
                    ReopenPreserveLocation();
                    if (overlay)
                        ShowOverlayExitHintToast();
                }
                _instance?.RefreshTelemetry();
            }
            onApplied?.Invoke();
            form.DialogResult = DialogResult.OK;
            form.Close();
        };
        footer.Controls.AddRange([btnCancel, btnSave]);
        root.Controls.Add(footer, 0, needAdminRow ? 5 : 4);

        SyncSaveEnabled();
        form.Controls.Add(root);
        form.AcceptButton = btnSave;
        form.CancelButton = btnCancel;
        ThemePalette.Apply(form);
        ThemePalette.ClampFormToWorkingArea(form);
        form.Shown += (_, _) =>
        {
            ThemePalette.EnsureFormFitsContent(form);
            ThemePalette.ClampFormToWorkingArea(form);
        };
        form.DpiChanged += (_, _) =>
        {
            ThemePalette.Apply(form);
            ThemePalette.EnsureFormFitsContent(form);
            ThemePalette.ClampFormToWorkingArea(form);
        };
        return form;
    }

    private void RefreshTelemetry()
    {
        _tickCount++;
        if (_tickCount % 5 == 1)
            _ = PrivilegedHardware.TryReadSensorsSilentlyAsync();

        var snap = DiagnosticsService.CaptureHoverTelemetrySnapshot();
        var rawCache = HardwareSensorSnapshot.TryParse(HardwareSettings.SensorSnapshot, out var parsed)
            && (DateTime.UtcNow - parsed.SampledAt) < TimeSpan.FromSeconds(120)
            ? parsed
            : (HardwareSensorSnapshot?)null;

        double? cpuLoad = (_activeMask & MiniMonitorMetrics.Cpu) != 0 ? ReadCpuLoadPercent() : null;
        double? cpuGhz = (_activeMask & MiniMonitorMetrics.Cpu) != 0 ? ReadCpuFrequencyGhz() : null;
        var (ramUsedGb, ramTotalGb, ramPct) = (_activeMask & MiniMonitorMetrics.Ram) != 0 ? ReadRamStats() : (null, null, null);
        double? ssdActivePct = (_activeMask & MiniMonitorMetrics.Ssd) != 0 ? ReadSsdActivePercent() : null;
        if ((_activeMask & MiniMonitorMetrics.Ssd) != 0)
            TriggerAsyncSsdTempIfDue();
        var (netDownBps, netUpBps) = (_activeMask & MiniMonitorMetrics.Network) != 0 ? ReadNetworkThroughputBps() : (null, null);

        if ((_activeMask & MiniMonitorMetrics.Ping) != 0)
            TriggerAsyncPingIfDue();

        int? refreshHz = null;
        int? brightPct = null;
        if ((_activeMask & MiniMonitorMetrics.Display) != 0)
        {
            refreshHz = GpuController.GetCurrentRefreshRate();
            long now = Environment.TickCount64;
            if (now - _cachedBrightnessTick >= 3000)
            {
                _cachedBrightness = BrightnessController.GetCurrentBrightness();
                _cachedBrightnessTick = now;
            }
            if (_cachedBrightness >= 0)
                brightPct = _cachedBrightness;
        }

        PowerStatus? ps = (_activeMask & MiniMonitorMetrics.Battery) != 0 ? SystemInformation.PowerStatus : null;
        int? batPct = ps is not null && ps.BatteryLifePercent is >= 0f and <= 1f
            ? Math.Clamp((int)Math.Round(ps.BatteryLifePercent * 100f), 0, 100)
            : null;
        bool? onAc = ps is not null ? ps.PowerLineStatus == PowerLineStatus.Online : null;
        FpsMetricsSnapshot? fpsSnap = (_activeMask & MiniMonitorMetrics.Fps) != 0 ? _fpsService?.CaptureSnapshot() : null;

        int pingRaw = Volatile.Read(ref _lastPingMs);
        int? pingVal = pingRaw >= 0 ? pingRaw : null;
        int ssdTempRaw = Volatile.Read(ref _lastSsdTempC);
        int? ssdTempVal = ssdTempRaw > 0 ? ssdTempRaw : null;

        ApplySnapshot(
            snap,
            cpuLoadPct: cpuLoad,
            cpuGhz: cpuGhz,
            ramUsedGb: ramUsedGb,
            ramTotalGb: ramTotalGb,
            ramLoadPct: ramPct,
            ramTempC: rawCache is { } rc && !DiagnosticsService.IsThermalSampleStaleAfterResume(rc.SampledAt) ? rc.RamTemperature : null,
            ssdActivePct: ssdActivePct,
            ssdTempC: ssdTempVal,
            fanPwmPct: rawCache?.FanPwmDutyPercent,
            batteryPercent: batPct,
            onAc: onAc,
            refreshHz: refreshHz,
            brightnessPct: brightPct,
            netDownBps: netDownBps,
            netUpBps: netUpBps,
            pingMs: pingVal,
            fpsSnapshot: fpsSnap,
            uptimeMs: Environment.TickCount64);
    }

    internal static string FormatDiscreteGpuRow(
        int? tempC,
        int? loadPercent,
        double? watts,
        int? clockMhz,
        double? vramUsedGb = null,
        double? vramTotalGb = null,
        int? memLoadPercent = null)
    {
        var g = new List<string>(5);
        if (tempC.HasValue) g.Add($"{tempC.Value}°C");
        if (loadPercent.HasValue) g.Add($"{loadPercent.Value}%");
        if (watts.HasValue) g.Add($"{watts.Value:0.0} {L.T("Вт", "W", "W")}");
        if (clockMhz.HasValue) g.Add($"{clockMhz.Value} {L.T("МГц", "MHz", "MHz")}");
        if (vramUsedGb.HasValue && vramTotalGb is > 0.1)
        {
            string gbUnit = L.T("ГБ", "GB", "GB");
            string memPart = memLoadPercent.HasValue
                ? $"VRAM {vramUsedGb.Value:0.0}/{vramTotalGb.Value:0.0} {gbUnit} ({memLoadPercent.Value}%)"
                : $"VRAM {vramUsedGb.Value:0.0}/{vramTotalGb.Value:0.0} {gbUnit}";
            g.Add(memPart);
        }
        else if (memLoadPercent.HasValue)
        {
            g.Add($"VRAM {memLoadPercent.Value}%");
        }
        return g.Count > 0 ? string.Join(" · ", g) : L.T("dGPU активна", "dGPU ON", "独显开启");
    }

    internal static string FormatRamMetricRow(int? ramTempC, int? ramLoadPct, double? ramUsedGb, double? ramTotalGb)
    {
        var ram = new List<string>(3);
        if (ramTempC.HasValue)
            ram.Add($"{ramTempC.Value}°C");
        if (ramLoadPct.HasValue)
            ram.Add($"{ramLoadPct.Value}%");
        if (ramUsedGb.HasValue && ramTotalGb.HasValue)
            ram.Add($"{ramUsedGb.Value:0.0} / {ramTotalGb.Value:0} {L.T("ГБ", "GB", "GB")}");
        return ram.Count > 0 ? string.Join(" · ", ram) : "—";
    }

    internal static string FormatFansMetricRow(int? fan1Rpm, int? fan2Rpm, int? fanPwmPct)
    {
        if (fan1Rpm.HasValue || fan2Rpm.HasValue)
        {
            string f = $"{fan1Rpm?.ToString() ?? "?"} / {fan2Rpm?.ToString() ?? "?"} RPM";
            if (fanPwmPct.HasValue)
                f += $" · PWM {fanPwmPct.Value}%";
            return f;
        }
        return fanPwmPct.HasValue ? $"PWM {fanPwmPct.Value}%" : "—";
    }

    internal static string FormatTuningSummary(
        GpuController.CpuTurboMode turboMode,
        bool hasDiscreteGpu,
        GpuController.DgpuPowerState dgpuState,
        int ocCoreMhz,
        int ocMemMhz,
        GpuController.IntegratedGpuPowerMode igpuMode)
    {
        string cpuPart = turboMode switch
        {
            GpuController.CpuTurboMode.Enabled => "CPU Turbo",
            GpuController.CpuTurboMode.GamingCap => $"CPU ≤{GpuController.CurrentGamingCapGhzLabel}",
            GpuController.CpuTurboMode.Efficient => "CPU Eff.",
            GpuController.CpuTurboMode.Disabled => "CPU NoTurbo",
            _ => "CPU ?"
        };

        string gpuPart;
        if (hasDiscreteGpu && dgpuState is not GpuController.DgpuPowerState.Disabled and not GpuController.DgpuPowerState.NotPresent)
        {
            gpuPart = (ocCoreMhz != 0 || ocMemMhz != 0)
                ? $"dGPU {GpuOverclockController.FormatSignedMhz(ocCoreMhz)}/{GpuOverclockController.FormatSignedMhz(ocMemMhz)}"
                : L.T("dGPU сток", "dGPU stock", "独显默认");
        }
        else
        {
            gpuPart = igpuMode switch
            {
                GpuController.IntegratedGpuPowerMode.MaxBattery => L.T("iGPU Экон.", "iGPU Eco", "核显省电"),
                GpuController.IntegratedGpuPowerMode.MaxPerformance => L.T("iGPU Произв.", "iGPU Perf.", "核显性能"),
                _ => L.T("iGPU Баланс", "iGPU Bal.", "核显平衡")
            };
        }

        return $"{cpuPart} · {gpuPart}";
    }

    internal void ApplySnapshot(
        TrayTelemetrySnapshot snap,
        double? cpuLoadPct = null,
        double? cpuGhz = null,
        double? ramUsedGb = null,
        double? ramTotalGb = null,
        int? ramLoadPct = null,
        int? ramTempC = null,
        double? ssdActivePct = null,
        int? ssdTempC = null,
        int? fanPwmPct = null,
        int? batteryPercent = null,
        bool? onAc = null,
        int? refreshHz = null,
        int? brightnessPct = null,
        double? netDownBps = null,
        double? netUpBps = null,
        int? pingMs = null,
        FpsMetricsSnapshot? fpsSnapshot = null,
        long? uptimeMs = null)
    {
        string profileLabel = string.IsNullOrWhiteSpace(snap.ActiveProfileFull)
            ? L.T("Стандартный", "Standard", "标准")
            : snap.ActiveProfileFull;
        _rowValues[MiniMonitorMetrics.Mode] = $"{snap.BiosModeFull} · {profileLabel}";

        _rowValues[MiniMonitorMetrics.Tuning] = FormatTuningSummary(
            GpuController.CurrentEffectiveTurboBoostMode,
            snap.HasDiscreteGpu,
            snap.DgpuState,
            GpuOverclockController.LastKnownCoreMhz,
            GpuOverclockController.LastKnownMemMhz,
            GpuController.CurrentEffectiveIgpuPowerMode);

        // Единый порядок: °C → % → Вт → частота / объём
        var cpu = new List<string>(4);
        if (snap.CpuTempC.HasValue) cpu.Add($"{snap.CpuTempC.Value}°C");
        if (cpuLoadPct.HasValue) cpu.Add($"{cpuLoadPct.Value:0}%");
        if (snap.CpuWatts.HasValue) cpu.Add($"{snap.CpuWatts.Value:0.0} {L.T("Вт", "W", "W")}");
        if (cpuGhz.HasValue) cpu.Add($"{cpuGhz.Value:0.00} {L.T("ГГц", "GHz", "GHz")}");
        _rowValues[MiniMonitorMetrics.Cpu] = cpu.Count > 0 ? string.Join(" · ", cpu) : "—";

        if (!snap.HasDiscreteGpu)
        {
            _rowValues[MiniMonitorMetrics.Gpu] = IntegratedGpuMonitor.FormatIntegratedGpuRow(
                snap.IgpuLabel,
                snap.IgpuTempC,
                snap.IgpuLoadPercent,
                snap.IgpuWatts,
                snap.IgpuUsedVramGb);
        }
        else if (snap.DgpuState == GpuController.DgpuPowerState.Active)
        {
            _rowValues[MiniMonitorMetrics.Gpu] = FormatDiscreteGpuRow(
                snap.DgpuTempC,
                snap.DgpuLoadPercent,
                snap.DgpuWatts,
                snap.DgpuClockMhz,
                snap.DgpuVramUsedGb,
                snap.DgpuVramTotalGb,
                snap.DgpuMemLoadPercent);
        }
        else
        {
            _rowValues[MiniMonitorMetrics.Gpu] = snap.DgpuState switch
            {
                GpuController.DgpuPowerState.Disabled => L.T("dGPU выкл.", "dGPU off", "独显关闭"),
                GpuController.DgpuPowerState.Sleeping => L.T("dGPU (глубокий сон)", "dGPU (deep sleep)", "独显（深度休眠）"),
                _ => "—"
            };
        }

        if (fpsSnapshot is { } fps)
        {
            if (fps.RequiresAdmin)
                _rowValues[MiniMonitorMetrics.Fps] = L.T("нужны права Админа (ETW)", "requires Admin (ETW)", "需要管理员权限 (ETW)");
            else if (fps.Fps >= 1.0)
                _rowValues[MiniMonitorMetrics.Fps] = $"{fps.Fps:0} FPS · 1% {fps.OnePercentLowFps:0} · {fps.AvgFrametimeMs:0.0} {L.T("мс", "ms", "ms")}";
            else
                _rowValues[MiniMonitorMetrics.Fps] = L.T("ожидание 3D-окна…", "waiting 3D window…", "等待 3D 画面…");

            _frameSamples = fps.RecentFrametimesMs ?? [];
        }
        else
        {
            _rowValues[MiniMonitorMetrics.Fps] = "—";
            _frameSamples = [];
        }

        _rowValues[MiniMonitorMetrics.Ram] = FormatRamMetricRow(ramTempC, ramLoadPct, ramUsedGb, ramTotalGb);

        var ssd = new List<string>(2);
        if (ssdTempC.HasValue)
            ssd.Add($"{ssdTempC.Value}°C");
        if (ssdActivePct.HasValue)
            ssd.Add($"{Math.Clamp(ssdActivePct.Value, 0.0, 100.0):0}%");
        _rowValues[MiniMonitorMetrics.Ssd] = ssd.Count > 0 ? string.Join(" · ", ssd) : L.T("замер…", "sampling…", "采样中…");

        var bat = new List<string>(3);
        if (snap.BatteryTempC.HasValue)
            bat.Add($"{snap.BatteryTempC.Value}°C");
        if (batteryPercent.HasValue)
        {
            string src = onAc == true ? L.T("сеть", "AC", "插电") : L.T("АКБ", "DC", "电池");
            bat.Add($"{batteryPercent.Value}% ({src})");
        }
        if (snap.BatteryChargeState == BatteryChargePresentationState.PausedByLimit)
        {
            bat.Add(L.T("сеть · пауза", "AC · paused", "插电暂停"));
        }
        else if (snap.BatteryChargeState == BatteryChargePresentationState.CalibrationHold)
        {
            bat.Add(L.T("калибр. 100%", "cal. 100%", "校准 100%"));
        }
        else if (snap.BatteryWatts.HasValue)
        {
            string wStr = Math.Abs(snap.BatteryWatts.Value) < 0.05
                ? L.T("0 Вт", "0 W", "0 W")
                : $"{(snap.BatteryWatts.Value > 0 ? "+" : "")}{snap.BatteryWatts.Value:0.0} {L.T("Вт", "W", "W")}";
            bat.Add(wStr);
        }
        _rowValues[MiniMonitorMetrics.Battery] = bat.Count > 0 ? string.Join(" · ", bat) : "—";

        _rowValues[MiniMonitorMetrics.SystemPower] = snap.SystemWatts.HasValue && snap.SystemPowerKind != SystemPowerKind.None
            ? (snap.SystemPowerKind == SystemPowerKind.BatteryTotal
                ? $"{snap.SystemWatts.Value:0.0} {L.T("Вт (АКБ)", "W (battery)", "W（电池）")}"
                : $"~{snap.SystemWatts.Value:0.0} {L.T("Вт (CPU+GPU)", "W (CPU+GPU)", "W（CPU+GPU）")}")
            : "—";

        _rowValues[MiniMonitorMetrics.Fans] = FormatFansMetricRow(snap.Fan1Rpm, snap.Fan2Rpm, fanPwmPct);

        var disp = new List<string>(2);
        if (refreshHz is > 0) disp.Add($"{refreshHz.Value} {L.T("Гц", "Hz", "Hz")}");
        if (brightnessPct.HasValue) disp.Add($"{L.T("ярк.", "bright.", "亮度")} {brightnessPct.Value}%");
        _rowValues[MiniMonitorMetrics.Display] = disp.Count > 0 ? string.Join(" · ", disp) : "—";

        _rowValues[MiniMonitorMetrics.Network] = netDownBps.HasValue && netUpBps.HasValue
            ? $"↓ {FormatThroughput(netDownBps.Value)} · ↑ {FormatThroughput(netUpBps.Value)}"
            : L.T("замер…", "sampling…", "采样中…");

        _rowValues[MiniMonitorMetrics.Ping] = pingMs.HasValue
            ? $"{pingMs.Value} {L.T("мс", "ms", "ms")}"
            : "—";

        _rowValues[MiniMonitorMetrics.Uptime] = uptimeMs.HasValue ? FormatUptime(uptimeMs.Value) : "—";

        _rowAlerts[MiniMonitorMetrics.Cpu] = EvaluateRowAlert(MiniMonitorMetrics.Cpu, snap.CpuTempC, snap.DgpuState, snap.DgpuTempC, ramTempC, snap.BatteryTempC, ssdTempC, snap.IgpuTempC);
        _rowAlerts[MiniMonitorMetrics.Gpu] = EvaluateRowAlert(MiniMonitorMetrics.Gpu, snap.CpuTempC, snap.DgpuState, snap.DgpuTempC, ramTempC, snap.BatteryTempC, ssdTempC, snap.IgpuTempC);
        _rowAlerts[MiniMonitorMetrics.Ram] = EvaluateRowAlert(MiniMonitorMetrics.Ram, snap.CpuTempC, snap.DgpuState, snap.DgpuTempC, ramTempC, snap.BatteryTempC, ssdTempC, snap.IgpuTempC);
        _rowAlerts[MiniMonitorMetrics.Ssd] = EvaluateRowAlert(MiniMonitorMetrics.Ssd, snap.CpuTempC, snap.DgpuState, snap.DgpuTempC, ramTempC, snap.BatteryTempC, ssdTempC, snap.IgpuTempC);
        _rowAlerts[MiniMonitorMetrics.Battery] = EvaluateRowAlert(MiniMonitorMetrics.Battery, snap.CpuTempC, snap.DgpuState, snap.DgpuTempC, ramTempC, snap.BatteryTempC, ssdTempC, snap.IgpuTempC);

        if (_blinkTimer is not null)
        {
            bool shouldBlink = _rowAlerts.Any(kv =>
                kv.Value != ThermalAlertKind.None
                && (_activeMask & kv.Key) == kv.Key);
            if (shouldBlink && !_blinkTimer.Enabled)
            {
                _alertBlinkOn = true;
                _blinkTimer.Start();
            }
            else if (!shouldBlink && _blinkTimer.Enabled)
            {
                _blinkTimer.Stop();
                _alertBlinkOn = true;
            }
        }

        RenderAndPushLayeredSurface();
    }

    internal static string FormatThroughput(double bytesPerSec)
    {
        double clamped = Math.Max(0.0, bytesPerSec);
        if (clamped >= 1024.0 * 1024.0)
            return $"{(clamped / (1024.0 * 1024.0)).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture)} {L.T("МБ/с", "MB/s", "MB/s")}";
        if (clamped >= 1024.0)
            return $"{(clamped / 1024.0).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture)} {L.T("КБ/с", "KB/s", "KB/s")}";
        return $"{Math.Round(clamped).ToString("0", System.Globalization.CultureInfo.InvariantCulture)} {L.T("Б/с", "B/s", "B/s")}";
    }

    internal static string FormatUptime(long uptimeMs)
    {
        var ts = TimeSpan.FromMilliseconds(Math.Max(0L, uptimeMs));
        if (ts.Days > 0)
            return L.T($"{ts.Days} д {ts.Hours:00}:{ts.Minutes:00}", $"{ts.Days}d {ts.Hours:00}:{ts.Minutes:00}", $"{ts.Days}天 {ts.Hours:00}:{ts.Minutes:00}");
        return $"{ts.Hours:00}:{ts.Minutes:00}:{ts.Seconds:00}";
    }

    private void TriggerAsyncPingIfDue()
    {
        long now = Environment.TickCount64;
        if (now - _lastPingTick < 2500 || Interlocked.CompareExchange(ref _pingInFlight, 1, 0) != 0)
            return;

        _lastPingTick = now;
        _ = Task.Run(async () =>
        {
            try
            {
                using var p = new Ping();
                var reply = await p.SendPingAsync("1.1.1.1", 1000).ConfigureAwait(false);
                Volatile.Write(ref _lastPingMs, reply.Status == IPStatus.Success ? (int)reply.RoundtripTime : -1);
            }
            catch
            {
                Volatile.Write(ref _lastPingMs, -1);
            }
            finally
            {
                Interlocked.Exchange(ref _pingInFlight, 0);
            }
        });
    }

    private double? ReadCpuLoadPercent()
    {
        if (!GetSystemTimes(out var idleFt, out var kernelFt, out var userFt))
            return null;

        ulong idle = idleFt.ToUInt64();
        ulong kernel = kernelFt.ToUInt64();
        ulong user = userFt.ToUInt64();

        if (!_hasCpuSample)
        {
            _prevCpuIdle = idle;
            _prevCpuKernel = kernel;
            _prevCpuUser = user;
            _hasCpuSample = true;
            return null;
        }

        ulong idleDiff = idle >= _prevCpuIdle ? idle - _prevCpuIdle : 0;
        ulong totalDiff = (kernel >= _prevCpuKernel ? kernel - _prevCpuKernel : 0)
            + (user >= _prevCpuUser ? user - _prevCpuUser : 0);

        _prevCpuIdle = idle;
        _prevCpuKernel = kernel;
        _prevCpuUser = user;

        if (totalDiff == 0)
            return null;
        return Math.Clamp((double)(totalDiff - Math.Min(idleDiff, totalDiff)) * 100.0 / totalDiff, 0.0, 100.0);
    }

    private static double? ReadCpuFrequencyGhz()
    {
        int count = Math.Clamp(Environment.ProcessorCount, 1, 256);
        int itemSize = Marshal.SizeOf<ProcessorPowerInformation>();
        uint bufSize = (uint)(count * itemSize);
        IntPtr ptr = Marshal.AllocHGlobal((int)bufSize);
        try
        {
            if (CallNtPowerInformation(SystemProcessorPowerInfo, IntPtr.Zero, 0, ptr, bufSize) != 0)
                return null;

            long sumMhz = 0;
            for (int i = 0; i < count; i++)
            {
                var info = Marshal.PtrToStructure<ProcessorPowerInformation>(IntPtr.Add(ptr, i * itemSize));
                sumMhz += info.CurrentMhz;
            }
            return sumMhz > 0 ? (sumMhz / (double)count) / 1000.0 : null;
        }
        catch { return null; }
        finally { Marshal.FreeHGlobal(ptr); }
    }

    private static (double? UsedGb, double? TotalGb, int? LoadPct) ReadRamStats()
    {
        try
        {
            var mem = new MemoryStatusEx { dwLength = (uint)Marshal.SizeOf<MemoryStatusEx>() };
            if (!GlobalMemoryStatusEx(ref mem) || mem.ullTotalPhys == 0)
                return (null, null, null);
            double totalGb = mem.ullTotalPhys / (1024.0 * 1024.0 * 1024.0);
            double usedGb = (mem.ullTotalPhys - mem.ullAvailPhys) / (1024.0 * 1024.0 * 1024.0);
            return (usedGb, totalGb, (int)mem.dwMemoryLoad);
        }
        catch { return (null, null, null); }
    }

    private (double? DownBps, double? UpBps) ReadNetworkThroughputBps()
    {
        try
        {
            long rx = 0, tx = 0;
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up
                    || nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)
                    continue;
                var st = nic.GetIPStatistics();
                rx += st.BytesReceived;
                tx += st.BytesSent;
            }

            long now = Environment.TickCount64;
            if (!_hasNetSample)
            {
                _prevNetBytesIn = rx;
                _prevNetBytesOut = tx;
                _prevNetTick = now;
                _hasNetSample = true;
                return (null, null);
            }

            double elapsedSec = (now - _prevNetTick) / 1000.0;
            long dRx = rx >= _prevNetBytesIn ? rx - _prevNetBytesIn : 0;
            long dTx = tx >= _prevNetBytesOut ? tx - _prevNetBytesOut : 0;
            _prevNetBytesIn = rx;
            _prevNetBytesOut = tx;
            _prevNetTick = now;

            if (elapsedSec <= 0.1)
                return (null, null);
            return (dRx / elapsedSec, dTx / elapsedSec);
        }
        catch { return (null, null); }
    }

    private double? ReadSsdActivePercent()
    {
        try
        {
            if (_pdhQuery == IntPtr.Zero)
            {
                if (PdhOpenQuery(IntPtr.Zero, IntPtr.Zero, out IntPtr q) != 0 || q == IntPtr.Zero)
                    return null;
                _pdhQuery = q;
                if (PdhAddEnglishCounterW(q, @"\PhysicalDisk(_Total)\% Disk Time", IntPtr.Zero, out _pdhDiskActiveCounter) != 0)
                {
                    CloseSsdPdhQuery();
                    return null;
                }
            }

            if (PdhCollectQueryData(_pdhQuery) != 0)
                return null;

            if (!_pdhPrimed)
            {
                _pdhPrimed = true;
                return null;
            }

            const uint pdhFmtDouble = 0x00000200;
            return PdhGetFormattedCounterValue(_pdhDiskActiveCounter, pdhFmtDouble, IntPtr.Zero, out var vAct) == 0 && vAct.CStatus <= 1
                ? vAct.DoubleValue
                : null;
        }
        catch
        {
            return null;
        }
    }

    private void CloseSsdPdhQuery()
    {
        if (_pdhQuery != IntPtr.Zero)
        {
            try { _ = PdhCloseQuery(_pdhQuery); } catch { }
            _pdhQuery = IntPtr.Zero;
            _pdhDiskActiveCounter = IntPtr.Zero;
            _pdhPrimed = false;
        }
    }

    private void TriggerAsyncSsdTempIfDue()
    {
        long now = Environment.TickCount64;
        if (now - _lastSsdTempTick < 5000 || Interlocked.CompareExchange(ref _ssdTempInFlight, 1, 0) != 0)
            return;

        _lastSsdTempTick = now;
        _ = Task.Run(() =>
        {
            try
            {
                int? maxTemp = ReadMaxNvmeTemperatureC();
                Volatile.Write(ref _lastSsdTempC, maxTemp ?? -1);
            }
            catch
            {
                Volatile.Write(ref _lastSsdTempC, -1);
            }
            finally
            {
                Interlocked.Exchange(ref _ssdTempInFlight, 0);
            }
        });
    }

    private static int? ReadMaxNvmeTemperatureC()
        => SsdTelemetryService.ReadMaxTemperatureOnlyC();
}
