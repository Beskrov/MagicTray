using System.Diagnostics;
using System.Runtime.InteropServices;

namespace MagicTray;

internal readonly record struct FpsMetricsSnapshot(
    bool IsSupported,
    bool RequiresAdmin,
    bool IsRunning,
    double Fps,
    double OnePercentLowFps,
    double AvgFrametimeMs,
    double[] RecentFrametimesMs);

/// <summary>
/// Безопасный счётчик FPS и Frametime без внедрения DLL в игры (античит/антивирус-безопасный):
/// слушает системную ETW-трассировку Windows Microsoft-Windows-DXGI ТОЛЬКО пока открыт мини-монитор.
/// Требует прав администратора для создания real-time ETW сессии.
/// </summary>
internal sealed class FrameRateMonitorService : IDisposable
{
    private const string SessionName = "MagicTrayDxgiFps";
    private static readonly Guid DxgiProviderGuid = new("CA11C036-0102-4A2D-A6AD-F03CFED5D3C9");

    private const uint WnodeFlagTracedGuid = 0x00020000;
    private const uint EventTraceRealTimeMode = 0x00000100;
    private const uint EventTraceControlStop = 1;
    private const uint ProcessTraceModeRealTime = 0x00000100;
    private const uint ProcessTraceModeEventRecord = 0x10000000;
    private const uint EventControlCodeEnableProvider = 1;
    private const byte TraceLevelInformation = 4;
    private const ushort DxgiPresentStartEventId = 42;
    private const ushort DxgiBltStartEventId = 55;
    private const int ErrorAccessDenied = 5;
    private const int ErrorAlreadyExists = 183;
    private const int HistoryCapacity = 48;

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate void EventRecordCallback(IntPtr eventRecord);

    [StructLayout(LayoutKind.Sequential)]
    private struct WnodeHeader
    {
        public uint BufferSize;
        public uint ProviderId;
        public ulong HistoricalContext;
        public long TimeStamp;
        public Guid Guid;
        public uint ClientContext;
        public uint Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct EventTraceProperties
    {
        public WnodeHeader Wnode;
        public uint BufferSize;
        public uint MinimumBuffers;
        public uint MaximumBuffers;
        public uint MaximumFileSize;
        public uint LogFileMode;
        public uint FlushTimer;
        public uint EnableFlags;
        public int AgeLimit;
        public uint NumberOfBuffers;
        public uint FreeBuffers;
        public uint EventsLost;
        public uint BuffersWritten;
        public uint LogBuffersLost;
        public uint RealTimeBuffersLost;
        public IntPtr LoggerThreadId;
        public uint LogFileNameOffset;
        public uint LoggerNameOffset;
    }

    // Точный x64 ABI макет Windows SDK struct _EVENT_TRACE_LOGFILEW (размер 448 байт, EventRecordCallback @ 424).
    [StructLayout(LayoutKind.Explicit, Size = 448)]
    internal struct EventTraceLogfileW
    {
        [FieldOffset(0)] public IntPtr LogFileName;
        [FieldOffset(8)] public IntPtr LoggerName;
        [FieldOffset(16)] public long CurrentTime;
        [FieldOffset(24)] public uint BuffersRead;
        [FieldOffset(28)] public uint ProcessTraceMode;
        [FieldOffset(400)] public IntPtr BufferCallback;
        [FieldOffset(408)] public uint BufferSize;
        [FieldOffset(412)] public uint Filled;
        [FieldOffset(416)] public uint EventsLost;
        [FieldOffset(424)] public IntPtr EventRecordCallback;
        [FieldOffset(432)] public uint IsKernelTrace;
        [FieldOffset(440)] public IntPtr Context;
    }

    internal static (int LogfileSize, int CallbackOffset, int PropsSize) GetNativeAbiLayoutForTest() => (
        Marshal.SizeOf<EventTraceLogfileW>(),
        Marshal.OffsetOf<EventTraceLogfileW>(nameof(EventTraceLogfileW.EventRecordCallback)).ToInt32(),
        Marshal.SizeOf<EventTraceProperties>());

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
    private static extern int StartTraceW(out ulong sessionHandle, string sessionName, IntPtr properties);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
    private static extern int ControlTraceW(ulong sessionHandle, string? sessionName, IntPtr properties, uint controlCode);

    [DllImport("advapi32.dll")]
    private static extern int EnableTraceEx2(
        ulong traceHandle,
        ref Guid providerId,
        uint controlCode,
        byte level,
        ulong matchAnyKeyword,
        ulong matchAllKeyword,
        uint timeout,
        IntPtr enableParameters);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern ulong OpenTraceW(ref EventTraceLogfileW logfile);

    [DllImport("advapi32.dll")]
    private static extern int ProcessTrace(ulong[] handleArray, uint handleCount, IntPtr startTime, IntPtr endTime);

    [DllImport("advapi32.dll")]
    private static extern int CloseTrace(ulong traceHandle);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);

    private readonly Lock _gate = new();
    private readonly Dictionary<uint, Queue<long>> _pidFrameTimestamps = [];
    private readonly double[] _historyRing = new double[HistoryCapacity];
    private int _historyCount;
    private int _historyHead;
    private ulong _sessionHandle;
    private ulong _traceHandle = ulong.MaxValue;
    private Thread? _worker;
    private EventRecordCallback? _pinnedCallback;
    private GCHandle _callbackHandle;
    private IntPtr _loggerNamePtr;
    private volatile bool _running;
    private volatile bool _requiresAdmin;
    private uint _cachedFgPid;
    private long _cachedFgPidTick;
    private readonly double _msPerQpcTick = 1000.0 / Math.Max(1L, Stopwatch.Frequency);

    internal static (double Fps, double OnePercentLowFps, double AvgFrametimeMs) ComputeMetricsFromFrameIntervals(IReadOnlyList<double> intervalsMs)
    {
        if (intervalsMs is null || intervalsMs.Count == 0)
            return (0, 0, 0);

        var valid = new List<double>(intervalsMs.Count);
        double sum = 0;
        for (int i = 0; i < intervalsMs.Count; i++)
        {
            double v = intervalsMs[i];
            if (v is > 0.1 and < 2000.0)
            {
                valid.Add(v);
                sum += v;
            }
        }
        if (valid.Count == 0 || sum <= 0)
            return (0, 0, 0);

        double avgMs = sum / valid.Count;
        double fps = 1000.0 / avgMs;

        // 1% Low по среднему худших 1% самых длинных кадров (не менее 1 кадра).
        valid.Sort((a, b) => b.CompareTo(a));
        int worstCount = Math.Max(1, (int)Math.Ceiling(valid.Count * 0.01));
        double worstSum = 0;
        for (int i = 0; i < worstCount; i++)
            worstSum += valid[i];
        double worstAvgMs = worstSum / worstCount;
        double low1Fps = worstAvgMs > 0 ? 1000.0 / worstAvgMs : 0;

        return (fps, low1Fps, avgMs);
    }

    internal void Start()
    {
        if (_running)
            return;

        _requiresAdmin = false;
        if (!ExtendedTools.IsAdmin())
        {
            _requiresAdmin = true;
            return;
        }

        if (!TryStartEtwSession())
        {
            Stop();
            return;
        }

        _running = true;
        ulong trace = _traceHandle;
        _worker = new Thread(() =>
        {
            try
            {
                _ = ProcessTrace([trace], 1, IntPtr.Zero, IntPtr.Zero);
            }
            catch { }
            finally
            {
                _running = false;
            }
        })
        {
            IsBackground = true,
            Name = "MagicTray-DXGI-FPS"
        };
        _worker.Start();
    }

    private bool TryStartEtwSession()
    {
        int propsSize = Marshal.SizeOf<EventTraceProperties>();
        int nameBytes = (SessionName.Length + 1) * 2;
        int totalSize = propsSize + nameBytes;
        IntPtr propsPtr = Marshal.AllocHGlobal(totalSize);
        try
        {
            void InitPropsBuffer()
            {
                byte[] zero = new byte[totalSize];
                Marshal.Copy(zero, 0, propsPtr, totalSize);

                var props = new EventTraceProperties
                {
                    Wnode = new WnodeHeader
                    {
                        BufferSize = (uint)totalSize,
                        Guid = Guid.NewGuid(),
                        ClientContext = 1, // QPC timestamps
                        Flags = WnodeFlagTracedGuid
                    },
                    BufferSize = 64,
                    MinimumBuffers = 2,
                    MaximumBuffers = 16,
                    LogFileMode = EventTraceRealTimeMode,
                    FlushTimer = 1,
                    LoggerNameOffset = (uint)propsSize
                };
                Marshal.StructureToPtr(props, propsPtr, false);
                byte[] nameUtf16 = System.Text.Encoding.Unicode.GetBytes(SessionName + '\0');
                Marshal.Copy(nameUtf16, 0, IntPtr.Add(propsPtr, propsSize), nameUtf16.Length);
            }

            InitPropsBuffer();
            int rc = StartTraceW(out ulong handle, SessionName, propsPtr);
            if (rc == ErrorAlreadyExists)
            {
                _ = ControlTraceW(0, SessionName, propsPtr, EventTraceControlStop);
                InitPropsBuffer();
                rc = StartTraceW(out handle, SessionName, propsPtr);
            }

            if (rc == ErrorAccessDenied)
            {
                _requiresAdmin = true;
                return false;
            }
            if (rc != 0)
            {
                AppLog.Info($"FrameRateMonitorService: StartTraceW failed with rc={rc}");
                return false;
            }

            _sessionHandle = handle;
            Guid dxgi = DxgiProviderGuid;
            int enableRc = EnableTraceEx2(_sessionHandle, ref dxgi, EventControlCodeEnableProvider, TraceLevelInformation, 0, 0, 0, IntPtr.Zero);
            if (enableRc != 0)
            {
                AppLog.Info($"FrameRateMonitorService: EnableTraceEx2 failed with rc={enableRc}");
                return false;
            }

            _pinnedCallback = OnEventRecord;
            _callbackHandle = GCHandle.Alloc(_pinnedCallback);
            _loggerNamePtr = Marshal.StringToHGlobalUni(SessionName);

            var logfile = new EventTraceLogfileW
            {
                LoggerName = _loggerNamePtr,
                ProcessTraceMode = ProcessTraceModeRealTime | ProcessTraceModeEventRecord,
                EventRecordCallback = Marshal.GetFunctionPointerForDelegate(_pinnedCallback)
            };

            _traceHandle = OpenTraceW(ref logfile);
            if (_traceHandle == ulong.MaxValue)
            {
                AppLog.Info($"FrameRateMonitorService: OpenTraceW failed err={Marshal.GetLastWin32Error()}");
                return false;
            }
            return true;
        }
        finally
        {
            Marshal.FreeHGlobal(propsPtr);
        }
    }

    private void OnEventRecord(IntPtr recordPtr)
    {
        try
        {
            if (!_running || recordPtr == IntPtr.Zero)
                return;

            // EVENT_RECORD.EventHeader на смещении 0:
            // ProcessId @ 12 (uint32), TimeStamp @ 16 (int64), EventDescriptor.Id @ 40 (uint16).
            ushort id = unchecked((ushort)Marshal.ReadInt16(recordPtr, 40));
            if (id != DxgiPresentStartEventId && id != DxgiBltStartEventId)
                return;

            long ts = Marshal.ReadInt64(recordPtr, 16);
            uint pid = unchecked((uint)Marshal.ReadInt32(recordPtr, 12));
            if (pid == 0)
                return;

            long cutoff = ts - (long)(2.2 * Stopwatch.Frequency);
            lock (_gate)
            {
                if (!_pidFrameTimestamps.TryGetValue(pid, out var q))
                {
                    if (_pidFrameTimestamps.Count > 32)
                        PruneStalePidsLocked(cutoff);
                    q = new Queue<long>(256);
                    _pidFrameTimestamps[pid] = q;
                }
                q.Enqueue(ts);
                while (q.Count > 0 && q.Peek() < cutoff)
                    q.Dequeue();
            }
        }
        catch
        {
            // Никогда не пробрасываем исключения обратно в нативный advapi32!ProcessTrace.
        }
    }

    private void PruneStalePidsLocked(long cutoff)
    {
        foreach (uint key in _pidFrameTimestamps.Keys.ToArray())
        {
            var q = _pidFrameTimestamps[key];
            while (q.Count > 0 && q.Peek() < cutoff)
                q.Dequeue();
            if (q.Count == 0)
                _pidFrameTimestamps.Remove(key);
        }
    }

    internal FpsMetricsSnapshot CaptureSnapshot()
    {
        if (!_running)
        {
            return new FpsMetricsSnapshot(
                IsSupported: !_requiresAdmin,
                RequiresAdmin: _requiresAdmin,
                IsRunning: false,
                Fps: 0,
                OnePercentLowFps: 0,
                AvgFrametimeMs: 0,
                RecentFrametimesMs: []);
        }

        long nowQpc = Stopwatch.GetTimestamp();
        long cutoff = nowQpc - (long)(1.5 * Stopwatch.Frequency);
        long fgNow = Environment.TickCount64;
        if (fgNow - _cachedFgPidTick > 500)
        {
            IntPtr fgHwnd = GetForegroundWindow();
            if (fgHwnd != IntPtr.Zero)
                _ = GetWindowThreadProcessId(fgHwnd, out _cachedFgPid);
            _cachedFgPidTick = fgNow;
        }
        uint fgPid = _cachedFgPid;

        List<double>? intervals = null;
        double[] graph;

        lock (_gate)
        {
            PruneStalePidsLocked(cutoff);
            Queue<long>? bestQ = null;
            if (fgPid != 0 && _pidFrameTimestamps.TryGetValue(fgPid, out var fgQ) && fgQ.Count >= 4)
            {
                bestQ = fgQ;
            }
            else
            {
                foreach (var q in _pidFrameTimestamps.Values)
                {
                    if (q.Count >= 4 && (bestQ is null || q.Count > bestQ.Count))
                        bestQ = q;
                }
            }

            if (bestQ is not null)
            {
                var stamps = bestQ.ToArray();
                intervals = new List<double>(Math.Max(0, stamps.Length - 1));
                for (int i = 1; i < stamps.Length; i++)
                {
                    double dtMs = (stamps[i] - stamps[i - 1]) * _msPerQpcTick;
                    if (dtMs is > 0.1 and < 1000.0)
                        intervals.Add(dtMs);
                }

                if (intervals.Count > 0)
                {
                    double lastMs = intervals[^1];
                    _historyRing[_historyHead] = lastMs;
                    _historyHead = (_historyHead + 1) % HistoryCapacity;
                    if (_historyCount < HistoryCapacity)
                        _historyCount++;
                }
            }

            graph = new double[_historyCount];
            int start = (_historyHead - _historyCount + HistoryCapacity) % HistoryCapacity;
            for (int i = 0; i < _historyCount; i++)
                graph[i] = _historyRing[(start + i) % HistoryCapacity];
        }

        if (intervals is null || intervals.Count == 0)
            return new FpsMetricsSnapshot(true, false, true, 0, 0, 0, graph);

        var (fps, low1, avgMs) = ComputeMetricsFromFrameIntervals(intervals);
        return new FpsMetricsSnapshot(true, false, true, fps, low1, avgMs, graph);
    }

    internal void Stop()
    {
        _running = false;
        if (_traceHandle != ulong.MaxValue)
        {
            _ = CloseTrace(_traceHandle);
            _traceHandle = ulong.MaxValue;
        }

        if (_sessionHandle != 0)
        {
            int propsSize = Marshal.SizeOf<EventTraceProperties>();
            int totalSize = propsSize + (SessionName.Length + 1) * 2;
            IntPtr propsPtr = Marshal.AllocHGlobal(totalSize);
            try
            {
                byte[] zero = new byte[totalSize];
                Marshal.Copy(zero, 0, propsPtr, totalSize);
                var props = new EventTraceProperties
                {
                    Wnode = new WnodeHeader { BufferSize = (uint)totalSize },
                    LoggerNameOffset = (uint)propsSize
                };
                Marshal.StructureToPtr(props, propsPtr, false);
                _ = ControlTraceW(_sessionHandle, SessionName, propsPtr, EventTraceControlStop);
            }
            finally
            {
                Marshal.FreeHGlobal(propsPtr);
            }
            _sessionHandle = 0;
        }

        bool workerExited = true;
        if (_worker is not null)
        {
            try { workerExited = _worker.Join(1500); } catch { workerExited = false; }
            _worker = null;
        }

        // Освобождаем делегат и строку имени только после выхода рабочего потока из ProcessTrace.
        if (workerExited)
        {
            if (_callbackHandle.IsAllocated)
                _callbackHandle.Free();
            _pinnedCallback = null;

            if (_loggerNamePtr != IntPtr.Zero)
            {
                Marshal.FreeHGlobal(_loggerNamePtr);
                _loggerNamePtr = IntPtr.Zero;
            }
        }

        lock (_gate)
        {
            _pidFrameTimestamps.Clear();
            _historyCount = 0;
            _historyHead = 0;
        }
    }

    public void Dispose() => Stop();
}
