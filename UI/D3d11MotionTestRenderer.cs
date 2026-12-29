// Copyright (c) MagicTray Contributors. Licensed under GPL-3.0.

using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace MagicTray;

internal readonly record struct MotionClarityLaneSpec(int TargetFps, string Label, Color AccentColor);

/// <summary>
/// Shared original MagicTray moving target ("Space Rocket M" with Cut-Leg M emblem and
/// high-contrast vertical ghosting/overdrive bars) plus motion-test math helpers.
/// </summary>
internal static class MotionTestSprites
{
    internal const int FrameSkipCols = 12;
    internal const int FrameSkipRows = 5;
    internal const int FrameSkipTotalCells = FrameSkipCols * FrameSkipRows;

    internal static IReadOnlyList<MotionClarityLaneSpec> GetMotionClarityLanes(int nominalHz)
    {
        int hz = nominalHz > 0 ? nominalHz : 60;
        if (hz >= 90)
        {
            return
            [
                new(0, L.T($"Макс. ({hz} Гц)", $"Max ({hz} Hz)", $"最高 ({hz} Hz)"), Color.FromArgb(56, 189, 248)),
                new(60, "60 FPS", Color.FromArgb(203, 213, 225)),
                new(24, "24 FPS", Color.FromArgb(148, 163, 184))
            ];
        }

        return
        [
            new(0, L.T($"Макс. ({hz} Гц)", $"Max ({hz} Hz)", $"最高 ({hz} Hz)"), Color.FromArgb(56, 189, 248)),
            new(30, "30 FPS", Color.FromArgb(203, 213, 225)),
            new(15, "15 FPS", Color.FromArgb(148, 163, 184))
        ];
    }

    /// <summary>Computes seamless cyclic horizontal offset in [0, spacing).</summary>
    internal static double ComputeCyclicOffset(double elapsedSec, double speedPxPerSec, double spacingPx, int quantizedFps = 0)
    {
        if (spacingPx <= 0.1 || speedPxPerSec <= 0.0)
            return 0.0;

        double effectiveT = quantizedFps > 0
            ? Math.Floor(elapsedSec * quantizedFps) / quantizedFps
            : elapsedSec;
        double raw = (effectiveT * speedPxPerSec) % spacingPx;
        return raw < 0.0 ? raw + spacingPx : raw;
    }

    internal static float ComputeRocketScaleForBand(int bandHeightPx, float dpiScale)
    {
        float safeDpi = Math.Clamp(dpiScale, 0.75f, 3.0f);
        if (bandHeightPx <= 0)
            return Math.Clamp(safeDpi * 1.8f, 1.4f, 5.2f);
        return Math.Clamp((bandHeightPx * 0.28f) / 38f, safeDpi * 1.45f, 5.2f);
    }

    internal static Bitmap RenderSpaceRocketSprite(float scale, Color backgroundColor)
    {
        float s = Math.Clamp(scale, 0.75f, 6.0f);
        int w = Math.Max(48, (int)Math.Ceiling(76f * s));
        int h = Math.Max(28, (int)Math.Ceiling(38f * s));
        var bmp = new Bitmap(w, h, PixelFormat.Format32bppPArgb);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.Clear(backgroundColor);
        DrawSpaceRocketM(g, 2f * s, h * 0.5f, s);
        return bmp;
    }

    internal static void DrawSpaceRocketM(Graphics g, float x, float cy, float scale)
    {
        float s = Math.Clamp(scale, 0.75f, 6.0f);

        // 1. Rear vertical high-contrast bars (black / white / warm-accent) separated by 1.5px micro-gaps
        //    to reveal dark smearing, inverse-overdrive bright halos, and KSF red/cyan phosphor trails independently.
        float barH = 26f * s;
        float barY = cy - barH * 0.5f;
        float gap = Math.Max(1f, 1.5f * s);
        float bw1 = Math.Max(2f, 3.2f * s);
        float bw2 = Math.Max(2f, 3.2f * s);
        float bw3 = Math.Max(2f, 2.8f * s);

        using (var blackBr = new SolidBrush(Color.FromArgb(9, 13, 22)))
        using (var whiteBr = new SolidBrush(Color.White))
        using (var accentBr = new SolidBrush(Color.FromArgb(251, 146, 60)))
        {
            g.FillRectangle(blackBr, x, barY, bw1, barH);
            g.FillRectangle(whiteBr, x + bw1 + gap, barY, bw2, barH);
            g.FillRectangle(accentBr, x + bw1 + bw2 + gap * 2f, barY, bw3, barH);
        }

        float rx = x + bw1 + bw2 + bw3 + gap * 2f + 2.5f * s;

        // 2. Thruster nozzle
        using (var nozzleBr = new SolidBrush(Color.FromArgb(71, 85, 105)))
        {
            g.FillPolygon(nozzleBr,
            [
                new PointF(rx, cy - 6.2f * s),
                new PointF(rx + 5.2f * s, cy - 4.5f * s),
                new PointF(rx + 5.2f * s, cy + 4.5f * s),
                new PointF(rx, cy + 6.2f * s)
            ]);
        }

        // 3. Playful red top & bottom stabilizer fins
        using (var finBr = new SolidBrush(Color.FromArgb(239, 68, 68)))
        using (var finPen = new Pen(Color.FromArgb(15, 23, 42), Math.Max(1f, 1.15f * s)))
        {
            PointF[] topFin =
            [
                new PointF(rx + 7f * s, cy - 8.2f * s),
                new PointF(rx + 2f * s, cy - 16f * s),
                new PointF(rx + 18f * s, cy - 11.2f * s)
            ];
            PointF[] botFin =
            [
                new PointF(rx + 7f * s, cy + 8.2f * s),
                new PointF(rx + 2f * s, cy + 16f * s),
                new PointF(rx + 18f * s, cy + 11.2f * s)
            ];
            g.FillPolygon(finBr, topFin);
            g.DrawPolygon(finPen, topFin);
            g.FillPolygon(finBr, botFin);
            g.DrawPolygon(finPen, botFin);
        }

        // 4. Chubby aerodynamic fuselage with crisp white rim
        using var hullPath = new GraphicsPath();
        hullPath.AddBezier(
            rx + 5f * s, cy - 9.8f * s,
            rx + 20f * s, cy - 13.5f * s,
            rx + 39f * s, cy - 10.5f * s,
            rx + 51f * s, cy);
        hullPath.AddBezier(
            rx + 51f * s, cy,
            rx + 39f * s, cy + 10.5f * s,
            rx + 20f * s, cy + 13.5f * s,
            rx + 5f * s, cy + 9.8f * s);
        hullPath.CloseFigure();

        using (var hullBr = new SolidBrush(Color.FromArgb(15, 23, 42)))
            g.FillPath(hullBr, hullPath);

        // 5. Red nose cone clipped to fuselage
        var savedClip = g.Save();
        try
        {
            g.SetClip(hullPath, CombineMode.Intersect);
            using var noseBr = new SolidBrush(Color.FromArgb(239, 68, 68));
            g.FillRectangle(noseBr, rx + 38.5f * s, cy - 14f * s, 15f * s, 28f * s);
        }
        finally
        {
            g.Restore(savedClip);
        }

        using (var rimPen = new Pen(Color.FromArgb(248, 250, 252), Math.Max(1.2f, 1.65f * s)))
            g.DrawPath(rimPen, hullPath);

        // 6. Porthole ring + authentic gradient Cut-Leg M inside
        float px = rx + 22.5f * s;
        float pr = 9.6f * s;
        using (var portBg = new SolidBrush(Color.FromArgb(9, 16, 31)))
        using (var portRim = new Pen(Color.FromArgb(56, 189, 248), Math.Max(1.2f, 1.5f * s)))
        {
            g.FillEllipse(portBg, px - pr, cy - pr, pr * 2f, pr * 2f);
            g.DrawEllipse(portRim, px - pr, cy - pr, pr * 2f, pr * 2f);
        }

        DrawCutLegM(g, px - 7.6f * s, cy - 7.6f * s, 15.2f * s);
    }

    private static void DrawCutLegM(Graphics g, float ox, float oy, float sz)
    {
        PointF[] bodyPts =
        [
            new(ox + sz * 0.08f, oy + sz * 0.88f),
            new(ox + sz * 0.08f, oy + sz * 0.14f),
            new(ox + sz * 0.28f, oy + sz * 0.14f),
            new(ox + sz * 0.50f, oy + sz * 0.47f),
            new(ox + sz * 0.74f, oy + sz * 0.14f),
            new(ox + sz * 0.91f, oy + sz * 0.14f),
            new(ox + sz * 0.56f, oy + sz * 0.66f),
            new(ox + sz * 0.44f, oy + sz * 0.66f),
            new(ox + sz * 0.26f, oy + sz * 0.39f),
            new(ox + sz * 0.26f, oy + sz * 0.88f)
        ];
        var bodyRect = new RectangleF(ox + sz * 0.06f, oy + sz * 0.12f, sz * 0.87f, sz * 0.78f);
        using (var bodyBr = new LinearGradientBrush(bodyRect, Color.FromArgb(14, 165, 233), Color.FromArgb(2, 132, 199), 90f))
            g.FillPolygon(bodyBr, bodyPts);

        PointF[] legPts =
        [
            new(ox + sz * 0.73f, oy + sz * 0.56f),
            new(ox + sz * 0.92f, oy + sz * 0.29f),
            new(ox + sz * 0.92f, oy + sz * 0.88f),
            new(ox + sz * 0.73f, oy + sz * 0.88f)
        ];
        var legRect = new RectangleF(ox + sz * 0.72f, oy + sz * 0.28f, sz * 0.22f, sz * 0.62f);
        using (var legBr = new LinearGradientBrush(legRect, Color.FromArgb(103, 232, 249), Color.FromArgb(34, 211, 238), 90f))
            g.FillPolygon(legBr, legPts);
    }

    internal static int QueryMonitorRefreshRateHz(Screen screen)
    {
        try
        {
            var dm = new DevMode { dmSize = (ushort)Marshal.SizeOf<DevMode>() };
            if (EnumDisplaySettingsW(screen.DeviceName, -1 /* ENUM_CURRENT_SETTINGS */, ref dm)
                && dm.dmDisplayFrequency is >= 24 and <= 600)
            {
                return (int)dm.dmDisplayFrequency;
            }
        }
        catch { }

        try { return GpuController.GetCurrentRefreshRate(); }
        catch { return 60; }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DevMode
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string dmDeviceName;
        public ushort dmSpecVersion;
        public ushort dmDriverVersion;
        public ushort dmSize;
        public ushort dmDriverExtra;
        public uint dmFields;
        public int dmPositionX;
        public int dmPositionY;
        public uint dmDisplayOrientation;
        public uint dmDisplayFixedOutput;
        public short dmColor;
        public short dmDuplex;
        public short dmYResolution;
        public short dmTTOption;
        public short dmCollate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string dmFormName;
        public ushort dmLogPixels;
        public uint dmBitsPerPel;
        public uint dmPelsWidth;
        public uint dmPelsHeight;
        public uint dmDisplayFlags;
        public uint dmDisplayFrequency;
        public uint dmICMMethod;
        public uint dmICMIntent;
        public uint dmMediaType;
        public uint dmDitherType;
        public uint dmReserved1;
        public uint dmReserved2;
        public uint dmPanningWidth;
        public uint dmPanningHeight;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumDisplaySettingsW(string? lpszDeviceName, int iModeNum, ref DevMode lpDevMode);
}

/// <summary>
/// Hardware Direct3D 11 + DXGI Flip-Model (Present(1, 0)) renderer for smooth 60–360 Hz
/// display motion tests. Strictly binds to the iGPU (or active display adapter) so a
/// sleeping D3cold dGPU is never woken up. Falls back cleanly to GDI+ if DXGI/D3D11 fails.
/// </summary>
internal sealed unsafe class D3d11MotionTestRenderer : IDisposable
{
    private const uint VendorNvidia = 0x10DE;
    private const uint VendorAmd = 0x1002;
    private const uint VendorIntel = 0x8086;
    private const uint VendorMicrosoft = 0x1414;
    private const uint DxgiAdapterFlagSoftware = 2;

    private const int D3dDriverTypeUnknown = 0;
    private const int D3dFeatureLevel11_0 = 0xB000;
    private const uint D3d11SdkVersion = 7;
    private const uint D3d11UsageDefault = 0;
    private const uint DxgiFormatB8G8R8A8Unorm = 87;
    private const uint DxgiUsageRenderTargetOutput = 0x20;
    private const uint DxgiSwapEffectFlipDiscard = 4;
    private const uint DxgiSwapEffectFlipSequential = 3;

    private static readonly Guid IidDxgiFactory2 = new("50c83a1c-e072-4c48-87b0-3630fa36a6d0");
    private static readonly Guid IidId3d11Texture2D = new("6f15aaf2-d208-4e89-9ab4-489535d34f9c");

    [StructLayout(LayoutKind.Sequential)]
    private struct DxgiSampleDesc
    {
        public uint Count;
        public uint Quality;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DxgiSwapChainDesc1
    {
        public uint Width;
        public uint Height;
        public uint Format;
        public int Stereo;
        public DxgiSampleDesc SampleDesc;
        public uint BufferUsage;
        public uint BufferCount;
        public uint Scaling;
        public uint SwapEffect;
        public uint AlphaMode;
        public uint Flags;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DxgiAdapterDesc1
    {
        public fixed char Description[128];
        public uint VendorId;
        public uint DeviceId;
        public uint SubSysId;
        public uint Revision;
        public nuint DedicatedVideoMemory;
        public nuint DedicatedSystemMemory;
        public nuint SharedSystemMemory;
        public uint AdapterLuidLow;
        public int AdapterLuidHigh;
        public uint Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct D3d11Texture2DDesc
    {
        public uint Width;
        public uint Height;
        public uint MipLevels;
        public uint ArraySize;
        public uint Format;
        public DxgiSampleDesc SampleDesc;
        public uint Usage;
        public uint BindFlags;
        public uint CpuAccessFlags;
        public uint MiscFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct D3d11SubresourceData
    {
        public void* pSysMem;
        public uint SysMemPitch;
        public uint SysMemSlicePitch;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct D3d11Box
    {
        public uint Left;
        public uint Top;
        public uint Front;
        public uint Right;
        public uint Bottom;
        public uint Back;
    }

    [DllImport("dxgi.dll")]
    private static extern int CreateDXGIFactory1(Guid* riid, void** ppFactory);

    [DllImport("d3d11.dll")]
    private static extern int D3D11CreateDevice(
        void* pAdapter,
        int driverType,
        IntPtr software,
        uint flags,
        int* pFeatureLevels,
        uint featureLevels,
        uint sdkVersion,
        void** ppDevice,
        int* pFeatureLevel,
        void** ppImmediateContext);

    private readonly IntPtr _hwnd;
    private readonly int _width;
    private readonly int _height;
    private readonly float _dpiScale;
    private readonly int _nominalHz;
    private readonly IReadOnlyList<ScreenTestModeInfo> _modes;

    private void* _factory;
    private void* _device;
    private void* _context;
    private void* _swapChain;

    // Scene textures (rebuilt on mode/speed/hint change)
    private void* _bgTex;
    private void* _hintTex;
    private int _hintW, _hintH;
    private void* _fpsTex;
    private int _fpsW, _fpsH;
    private string _lastFpsLabel = "";
    private readonly void*[] _rocketTex = new void*[3];
    private int _rocketW, _rocketH;
    private readonly void*[] _clarityTileTex = new void*[3];
    private int _clarityTileW, _clarityTileH;
    private readonly void*[] _skipCellTex = new void*[3]; // 0=dim, 1=trail, 2=active (blank cell templates)
    private int _skipCellSz;
    private int _skipStartX, _skipStartY, _skipGap;

    private Thread? _renderThread;
    private volatile bool _stopRequested;
    private volatile bool _disposed;
    private int _modeIndex;
    private int _speedIndex;
    private int _showHint;
    private int _sceneDirty = 1;
    private int _frameSkipIdx;

    private D3d11MotionTestRenderer(
        IntPtr hwnd,
        int width,
        int height,
        float dpiScale,
        int nominalHz,
        IReadOnlyList<ScreenTestModeInfo> modes,
        void* factory,
        void* device,
        void* context,
        void* swapChain,
        int initialModeIndex,
        int initialSpeedIndex,
        bool showHint)
    {
        _hwnd = hwnd;
        _width = width;
        _height = height;
        _dpiScale = Math.Clamp(dpiScale, 0.75f, 3.0f);
        _nominalHz = nominalHz;
        _modes = modes;
        _factory = factory;
        _device = device;
        _context = context;
        _swapChain = swapChain;
        _modeIndex = initialModeIndex;
        _speedIndex = initialSpeedIndex;
        _showHint = showHint ? 1 : 0;
    }

    internal static D3d11MotionTestRenderer? TryCreate(
        IntPtr hwnd,
        int width,
        int height,
        float dpiScale,
        int nominalHz,
        IReadOnlyList<ScreenTestModeInfo> modes,
        int initialModeIndex,
        int initialSpeedIndex,
        bool showHint)
    {
        if (hwnd == IntPtr.Zero || width < 64 || height < 64)
            return null;

        void* factory = null;
        void* adapter = null;
        void* device = null;
        void* context = null;
        void* swapChain = null;

        try
        {
            Guid iidF2 = IidDxgiFactory2;
            if (CreateDXGIFactory1(&iidF2, &factory) < 0 || factory is null)
                return null;

            // Strict D3cold non-wake adapter selection:
            // Prefer Intel/AMD iGPU unless the user is testing on an active NVIDIA-attached monitor.
            bool allowNvidia = GpuController.HasMonitorOnNvidia()
                && GpuController.GetDgpuPowerState() == GpuController.DgpuPowerState.Active;
            adapter = SelectSafeDisplayAdapter(factory, allowNvidia);
            if (adapter is null)
                return null;

            int fl = D3dFeatureLevel11_0;
            int outFl = 0;
            int hr = D3D11CreateDevice(adapter, D3dDriverTypeUnknown, IntPtr.Zero, 0, &fl, 1, D3d11SdkVersion, &device, &outFl, &context);
            ReleaseCom(ref adapter);
            if (hr < 0 || device is null || context is null)
                return null;

            var scDesc = new DxgiSwapChainDesc1
            {
                Width = (uint)width,
                Height = (uint)height,
                Format = DxgiFormatB8G8R8A8Unorm,
                Stereo = 0,
                SampleDesc = new DxgiSampleDesc { Count = 1, Quality = 0 },
                BufferUsage = DxgiUsageRenderTargetOutput,
                BufferCount = 3,
                Scaling = 0,
                SwapEffect = DxgiSwapEffectFlipDiscard,
                AlphaMode = 0,
                Flags = 0
            };

            hr = CreateSwapChainForHwnd(factory, device, hwnd, &scDesc, null, null, &swapChain);
            if (hr < 0 || swapChain is null)
            {
                scDesc.SwapEffect = DxgiSwapEffectFlipSequential;
                scDesc.BufferCount = 2;
                hr = CreateSwapChainForHwnd(factory, device, hwnd, &scDesc, null, null, &swapChain);
            }
            if (hr < 0 || swapChain is null)
                return null;

            var renderer = new D3d11MotionTestRenderer(
                hwnd, width, height, dpiScale, nominalHz, modes,
                factory, device, context, swapChain,
                initialModeIndex, initialSpeedIndex, showHint);
            factory = device = context = swapChain = null;
            renderer.StartLoop();
            return renderer;
        }
        catch
        {
            ReleaseCom(ref swapChain);
            ReleaseCom(ref context);
            ReleaseCom(ref device);
            ReleaseCom(ref adapter);
            ReleaseCom(ref factory);
            return null;
        }
    }

    private static void* SelectSafeDisplayAdapter(void* factory, bool allowNvidia)
    {
        void* preferredIgpu = null;
        void* fallbackHw = null;

        for (uint i = 0; i < 8; i++)
        {
            void* cand = null;
            if (EnumAdapters1(factory, i, &cand) < 0 || cand is null)
                break;

            DxgiAdapterDesc1 desc;
            if (GetDesc1(cand, &desc) < 0)
            {
                ReleaseCom(ref cand);
                continue;
            }

            bool isSw = (desc.Flags & DxgiAdapterFlagSoftware) != 0 || desc.VendorId == VendorMicrosoft;
            if (isSw)
            {
                ReleaseCom(ref cand);
                continue;
            }

            bool isIgpu = desc.VendorId is VendorIntel or VendorAmd;
            if (isIgpu && preferredIgpu is null)
            {
                preferredIgpu = cand;
                continue;
            }

            if (fallbackHw is null && (allowNvidia || desc.VendorId != VendorNvidia))
            {
                fallbackHw = cand;
                continue;
            }

            ReleaseCom(ref cand);
        }

        if (preferredIgpu is not null)
        {
            ReleaseCom(ref fallbackHw);
            return preferredIgpu;
        }
        return fallbackHw;
    }

    internal void UpdateState(int modeIndex, int speedIndex, bool showHint)
    {
        Volatile.Write(ref _modeIndex, modeIndex);
        Volatile.Write(ref _speedIndex, speedIndex);
        Volatile.Write(ref _showHint, showHint ? 1 : 0);
        Volatile.Write(ref _sceneDirty, 1);
    }

    private void StartLoop()
    {
        _renderThread = new Thread(RenderLoop)
        {
            Name = "MagicTray.D3D11MotionTest",
            IsBackground = true,
            Priority = ThreadPriority.AboveNormal
        };
        _renderThread.Start();
    }

    private void RenderLoop()
    {
        _ = ProcessEfficiency.OptBenchmarkWorkerThreadOutOfEfficiencyMode();
        var animSw = Stopwatch.StartNew();
        var frameSw = Stopwatch.StartNew();
        var fpsUiSw = Stopwatch.StartNew();
        double[] intervals = new double[45];
        int intCount = 0;
        int intCursor = 0;

        try
        {
            while (!_stopRequested && !_disposed)
            {
                int modeIdx = Volatile.Read(ref _modeIndex);
                int spdIdx = Volatile.Read(ref _speedIndex);
                bool showHint = Volatile.Read(ref _showHint) != 0;

                if (Interlocked.Exchange(ref _sceneDirty, 0) != 0 || _bgTex is null)
                {
                    RebuildSceneTextures(modeIdx, spdIdx, showHint);
                    _frameSkipIdx = 0;
                    animSw.Restart();
                    frameSw.Restart();
                    intCount = 0;
                    intCursor = 0;
                }

                void* backBuf = null;
                Guid iidTex = IidId3d11Texture2D;
                int hr = SwapChainGetBuffer(_swapChain, 0, &iidTex, &backBuf);
                if (hr < 0 || backBuf is null)
                    break;

                try
                {
                    // 1. Copy static pre-rendered background in one GPU VRAM blit
                    if (_bgTex is not null)
                        ContextCopyResource(_context, backBuf, _bgTex);

                    var kind = _modes[modeIdx].Kind;
                    double tSec = animSw.Elapsed.TotalSeconds;

                    if (kind == ScreenTestPatternKind.UfoGhosting)
                    {
                        int speedPx = LaptopCheckupService.MotionClaritySpeedsPxPerSec[Math.Clamp(spdIdx, 0, 2)];
                        double pxPerSec = speedPx * _dpiScale;
                        double spacing = Math.Max(260.0 * _dpiScale, _rocketW * 1.75);
                        double offset = MotionTestSprites.ComputeCyclicOffset(tSec, pxPerSec, spacing);
                        int bandH = Math.Max(60, _height / 3);

                        for (int row = 0; row < 3; row++)
                        {
                            void* spr = _rocketTex[row];
                            if (spr is null) continue;
                            int y0 = row * bandH;
                            int h = row == 2 ? _height - y0 : bandH;
                            int cy = y0 + (h - _rocketH) / 2;
                            for (double x = offset - spacing; x < _width + _rocketW; x += spacing)
                                BlitClipped(backBuf, spr, _rocketW, _rocketH, (int)Math.Round(x), cy);
                        }
                    }
                    else if (kind == ScreenTestPatternKind.UfoMotionClarity)
                    {
                        int speedPx = LaptopCheckupService.MotionClaritySpeedsPxPerSec[Math.Clamp(spdIdx, 0, 2)];
                        double pxPerSec = speedPx * _dpiScale;
                        var lanes = MotionTestSprites.GetMotionClarityLanes(_nominalHz);
                        int bandH = Math.Max(80, _height / 3);

                        for (int row = 0; row < 3; row++)
                        {
                            void* tile = _clarityTileTex[row];
                            if (tile is null || _clarityTileW <= 0) continue;
                            double offset = MotionTestSprites.ComputeCyclicOffset(tSec, pxPerSec, _clarityTileW, lanes[row].TargetFps);
                            int y0 = row * bandH;
                            int h = row == 2 ? _height - y0 : bandH;
                            int ty = y0 + (h - _clarityTileH) / 2;
                            for (double x = offset - _clarityTileW; x < _width + _clarityTileW; x += _clarityTileW)
                                BlitClipped(backBuf, tile, _clarityTileW, _clarityTileH, (int)Math.Round(x), ty);
                        }
                    }
                    else if (kind == ScreenTestPatternKind.UfoFrameSkipping)
                    {
                        int total = MotionTestSprites.FrameSkipTotalCells;
                        int cur = _frameSkipIdx;
                        int prev = (cur - 1 + total) % total;
                        _frameSkipIdx = (cur + 1) % total;

                        if (_skipCellTex[1] is not null)
                        {
                            int pr = prev / MotionTestSprites.FrameSkipCols;
                            int pc = prev % MotionTestSprites.FrameSkipCols;
                            BlitClipped(backBuf, _skipCellTex[1], _skipCellSz, _skipCellSz,
                                _skipStartX + pc * (_skipCellSz + _skipGap),
                                _skipStartY + pr * (_skipCellSz + _skipGap));
                        }
                        if (_skipCellTex[2] is not null)
                        {
                            int cr = cur / MotionTestSprites.FrameSkipCols;
                            int cc = cur % MotionTestSprites.FrameSkipCols;
                            BlitClipped(backBuf, _skipCellTex[2], _skipCellSz, _skipCellSz,
                                _skipStartX + cc * (_skipCellSz + _skipGap),
                                _skipStartY + cr * (_skipCellSz + _skipGap));
                        }
                    }

                    // 2. Blit optional hint overlay top-left and live FPS counter top-right
                    if (showHint && _hintTex is not null)
                        BlitClipped(backBuf, _hintTex, _hintW, _hintH, (int)Math.Round(18f * _dpiScale), (int)Math.Round(18f * _dpiScale));

                    if (fpsUiSw.ElapsedMilliseconds >= 180 || _fpsTex is null)
                    {
                        fpsUiSw.Restart();
                        UpdateFpsTexture(intervals, intCount);
                    }
                    if (_fpsTex is not null)
                        BlitClipped(backBuf, _fpsTex, _fpsW, _fpsH, _width - _fpsW - (int)Math.Round(18f * _dpiScale), (int)Math.Round(18f * _dpiScale));
                }
                finally
                {
                    ReleaseCom(ref backBuf);
                }

                // 3. Hardware VSync Present(1, 0) locked to native monitor refresh rate (60–360 Hz)
                int pHr = SwapChainPresent(_swapChain, 1, 0);
                if (pHr < 0)
                    break;

                double dtMs = frameSw.Elapsed.TotalMilliseconds;
                frameSw.Restart();
                if (dtMs is > 0.5 and < 250.0)
                {
                    intervals[intCursor] = dtMs;
                    intCursor = (intCursor + 1) % intervals.Length;
                    if (intCount < intervals.Length) intCount++;
                }
            }
        }
        catch { }
    }

    private void BlitClipped(void* dstTex, void* srcTex, int srcW, int srcH, int dstX, int dstY)
    {
        if (srcTex is null || srcW <= 0 || srcH <= 0)
            return;

        int left = 0;
        int top = 0;
        int right = srcW;
        int bottom = srcH;

        if (dstX < 0)
        {
            left = -dstX;
            dstX = 0;
        }
        if (dstY < 0)
        {
            top = -dstY;
            dstY = 0;
        }
        if (dstX + (right - left) > _width)
            right = left + (_width - dstX);
        if (dstY + (bottom - top) > _height)
            bottom = top + (_height - dstY);

        if (left >= right || top >= bottom)
            return;

        var box = new D3d11Box
        {
            Left = (uint)left,
            Top = (uint)top,
            Front = 0,
            Right = (uint)right,
            Bottom = (uint)bottom,
            Back = 1
        };
        ContextCopySubresourceRegion(_context, dstTex, 0, (uint)dstX, (uint)dstY, 0, srcTex, 0, &box);
    }

    private void RebuildSceneTextures(int modeIdx, int speedIdx, bool showHint)
    {
        ReleaseSceneTextures();
        var mode = _modes[modeIdx];
        float s = _dpiScale;
        int speedPx = LaptopCheckupService.MotionClaritySpeedsPxPerSec[Math.Clamp(speedIdx, 0, 2)];

        // Static full-screen background bitmap -> GPU texture
        using (var bgBmp = new Bitmap(_width, _height, PixelFormat.Format32bppPArgb))
        {
            using (var g = Graphics.FromImage(bgBmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
                g.Clear(mode.BaseColor);

                using var bandFont = new Font("Segoe UI", 12.5f * s, FontStyle.Bold, GraphicsUnit.Pixel);
                using var subFont = new Font("Segoe UI", 12f * s, FontStyle.Regular, GraphicsUnit.Pixel);

                if (mode.Kind == ScreenTestPatternKind.UfoGhosting)
                {
                    // Strictly neutral grays (zero blue cast) for unbiased response/overshoot evaluation.
                    Color[] bgs = [Color.FromArgb(28, 28, 28), Color.FromArgb(128, 128, 128), Color.FromArgb(224, 224, 224)];
                    Color[] lblCols = [Color.FromArgb(208, 208, 208), Color.FromArgb(20, 20, 20), Color.FromArgb(32, 32, 32)];
                    string[] labels =
                    [
                        L.T($"Тёмно-серый фон • {speedPx} px/s  (1/2/3 — скорость)", $"Dark gray band • {speedPx} px/s  (1/2/3 — speed)", $"深灰背景 • {speedPx} px/s（1/2/3 调速）"),
                        L.T($"Серый 50% • {speedPx} px/s  (лучше всего видны шлейф и ореол)", $"50% gray band • {speedPx} px/s  (best for ghosting & overshoot)", $"50% 灰背景 • {speedPx} px/s（最易察觉拖影与过冲）"),
                        L.T($"Светло-серый фон • {speedPx} px/s", $"Light gray band • {speedPx} px/s", $"浅灰背景 • {speedPx} px/s")
                    ];

                    int bandH = Math.Max(60, _height / 3);
                    float rocketScale = MotionTestSprites.ComputeRocketScaleForBand(bandH, s);
                    for (int row = 0; row < 3; row++)
                    {
                        int y0 = row * bandH;
                        int h = row == 2 ? _height - y0 : bandH;
                        using var br = new SolidBrush(bgs[row]);
                        g.FillRectangle(br, 0, y0, _width, h);
                        using var tbr = new SolidBrush(lblCols[row]);
                        g.DrawString(labels[row], bandFont, tbr, 16f * s, y0 + h - 26f * s);

                        using var sprBmp = MotionTestSprites.RenderSpaceRocketSprite(rocketScale, bgs[row]);
                        _rocketW = sprBmp.Width;
                        _rocketH = sprBmp.Height;
                        _rocketTex[row] = UploadBitmapToTexture(sprBmp);
                    }
                }
                else if (mode.Kind == ScreenTestPatternKind.UfoMotionClarity)
                {
                    var lanes = MotionTestSprites.GetMotionClarityLanes(_nominalHz);
                    Color[] laneBgs = [Color.FromArgb(22, 24, 29), Color.FromArgb(32, 35, 42), Color.FromArgb(22, 24, 29)];
                    int bandH = Math.Max(80, _height / 3);
                    float rocketScale = MotionTestSprites.ComputeRocketScaleForBand(bandH, s);

                    using var bigFont = new Font("Segoe UI", Math.Max(20f * s, rocketScale * 9.5f), FontStyle.Bold, GraphicsUnit.Pixel);
                    using var sepPen = new Pen(Color.FromArgb(56, 62, 74), Math.Max(1f, s));
                    string sampleText = L.T("MagicTray • 0123456789 • Чёткость", "MagicTray • 0123456789 • Clarity", "MagicTray • 0123456789 • 清晰度");

                    for (int row = 0; row < 3; row++)
                    {
                        int y0 = row * bandH;
                        int h = row == 2 ? _height - y0 : bandH;
                        using var br = new SolidBrush(laneBgs[row]);
                        g.FillRectangle(br, 0, y0, _width, h);
                        if (row > 0)
                            g.DrawLine(sepPen, 0, y0, _width, y0);

                        string laneTitle = row == 0
                            ? $"{lanes[row].Label}  •  {speedPx} px/s  (1: 480 · 2: 960 · 3: 1440)"
                            : lanes[row].Label;
                        using var tbr = new SolidBrush(lanes[row].AccentColor);
                        g.DrawString(laneTitle, bandFont, tbr, 18f * s, y0 + h - 28f * s);

                        using var sprBmp = MotionTestSprites.RenderSpaceRocketSprite(rocketScale, laneBgs[row]);
                        int textW = (int)Math.Ceiling(g.MeasureString(sampleText, bigFont).Width);
                        int tileW = Math.Max((int)Math.Ceiling(520f * s), sprBmp.Width + textW + (int)Math.Ceiling(120f * s));
                        int tileH = Math.Max(sprBmp.Height + (int)Math.Ceiling(16f * s), (int)Math.Ceiling(72f * s));
                        _clarityTileW = tileW;
                        _clarityTileH = tileH;

                        using var tileBmp = new Bitmap(tileW, tileH, PixelFormat.Format32bppPArgb);
                        using (var tg = Graphics.FromImage(tileBmp))
                        {
                            tg.SmoothingMode = SmoothingMode.AntiAlias;
                            tg.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
                            tg.Clear(laneBgs[row]);
                            tg.DrawImageUnscaled(sprBmp, (int)Math.Round(12f * s), (tileH - sprBmp.Height) / 2);
                            using var txtBr = new SolidBrush(Color.White);
                            float txtY = (tileH - bigFont.GetHeight(tg)) * 0.5f;
                            tg.DrawString(sampleText, bigFont, txtBr, sprBmp.Width + 28f * s, txtY);
                        }
                        _clarityTileTex[row] = UploadBitmapToTexture(tileBmp);
                    }
                }
                else if (mode.Kind == ScreenTestPatternKind.UfoFrameSkipping)
                {
                    int cols = MotionTestSprites.FrameSkipCols;
                    int rows = MotionTestSprites.FrameSkipRows;
                    float rawCell = Math.Min((_width - 120f * s) / cols, (_height - 260f * s) / rows);
                    int cell = Math.Clamp((int)Math.Floor(rawCell), (int)Math.Ceiling(26f * s), (int)Math.Ceiling(72f * s));
                    int gap = Math.Max(4, (int)Math.Round(6f * s));
                    int gridW = cols * cell + (cols - 1) * gap;
                    int gridH = rows * cell + (rows - 1) * gap;
                    _skipCellSz = cell;
                    _skipGap = gap;
                    _skipStartX = (_width - gridW) / 2;
                    _skipStartY = Math.Max((int)Math.Round(130f * s), (_height - gridH) / 2);

                    using var dimBr = new SolidBrush(Color.FromArgb(24, 30, 42));
                    using var borderPen = new Pen(Color.FromArgb(71, 85, 105), 1f);
                    using var numFont = new Font("Segoe UI", Math.Max(10f, cell * 0.30f), FontStyle.Bold, GraphicsUnit.Pixel);
                    using var numDimBr = new SolidBrush(Color.FromArgb(148, 163, 184));
                    using var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };

                    for (int i = 0; i < MotionTestSprites.FrameSkipTotalCells; i++)
                    {
                        int r = i / cols;
                        int c = i % cols;
                        var rc = new Rectangle(_skipStartX + c * (cell + gap), _skipStartY + r * (cell + gap), cell, cell);
                        g.FillRectangle(dimBr, rc);
                        g.DrawRectangle(borderPen, rc.X, rc.Y, rc.Width - 1, rc.Height - 1);
                        g.DrawString((i + 1).ToString(), numFont, numDimBr, rc, sf);
                    }

                    string guide = L.T(
                        "Фото-тест для камеры телефона (выдержка 1/10 с): глазами мигание выглядит быстрым — это нормально.\nНа фото горящие клетки должны идти сплошной линией без пустых пробелов.",
                        "Camera photo test (1/10 s shutter): fast flashing looks rapid to the naked eye — that's normal.\nIn the photo, lit tiles must form an unbroken streak with no gaps.",
                        "手机相机实拍测试（1/10 秒快门）：肉眼看闪烁很快属正常。\n照片中连续亮起的方块应无断层或空缺。");
                    var guideRect = new Rectangle(24, _skipStartY + gridH + (int)Math.Round(16f * s), _width - 48, (int)Math.Round(64f * s));
                    using var guideBr = new SolidBrush(Color.FromArgb(226, 232, 240));
                    g.DrawString(guide, subFont, guideBr, guideRect, sf);

                    // Pre-render trail and active square templates
                    Color[] stateCols = [Color.FromArgb(24, 30, 42), Color.FromArgb(40, 56, 78), Color.FromArgb(56, 189, 248)];
                    for (int st = 0; st < 3; st++)
                    {
                        using var cellBmp = new Bitmap(cell, cell, PixelFormat.Format32bppPArgb);
                        using (var cg = Graphics.FromImage(cellBmp))
                        {
                            cg.Clear(stateCols[st]);
                            if (st == 2 && cell >= 16)
                            {
                                int inset = Math.Max(4, cell / 4);
                                using var coreBr = new SolidBrush(Color.White);
                                cg.FillRectangle(coreBr, inset, inset, cell - inset * 2, cell - inset * 2);
                            }
                            using var bp = new Pen(st == 2 ? Color.White : Color.FromArgb(71, 85, 105), 1f);
                            cg.DrawRectangle(bp, 0, 0, cell - 1, cell - 1);
                        }
                        _skipCellTex[st] = UploadBitmapToTexture(cellBmp);
                    }
                }
            }
            _bgTex = UploadBitmapToTexture(bgBmp);
        }

        if (showHint)
            BuildHintTexture(modeIdx);
    }

    private void BuildHintTexture(int modeIdx)
    {
        var mode = _modes[modeIdx];
        float s = _dpiScale;
        string title = $"{modeIdx + 1}/{_modes.Count} · {mode.GetTitle()}";
        string body = mode.GetInspectionHint();
        string keys = L.T(
            "ЛКМ/Пробел — далее · ПКМ — назад · 1/2/3 — скорость · H — скрыть · Esc — выход",
            "LMB/Space — next · RMB — back · 1/2/3 — speed · H — hide · Esc — exit",
            "左键/空格 — 下一张 · 右键 — 上一张 · 1/2/3 — 调速 · H — 隐藏 · Esc — 退出");

        using var titleFont = new Font("Segoe UI", 12.5f * s, FontStyle.Bold, GraphicsUnit.Pixel);
        using var bodyFont = new Font("Segoe UI", 11.5f * s, FontStyle.Regular, GraphicsUnit.Pixel);
        int maxW = Math.Min(_width - (int)(36f * s), (int)(480f * s));
        int padX = (int)Math.Round(14f * s);
        int padY = (int)Math.Round(10f * s);
        int wrapW = Math.Max(180, maxW - padX * 2);

        var szT = TextRenderer.MeasureText(title, titleFont, new Size(wrapW, int.MaxValue), TextFormatFlags.WordBreak);
        var szB = TextRenderer.MeasureText(body, bodyFont, new Size(wrapW, int.MaxValue), TextFormatFlags.WordBreak);
        var szK = TextRenderer.MeasureText(keys, bodyFont, new Size(wrapW, int.MaxValue), TextFormatFlags.WordBreak);
        _hintW = Math.Min(maxW, Math.Max(Math.Max(szT.Width, szB.Width), szK.Width) + padX * 2);
        _hintH = padY * 2 + szT.Height + szB.Height + szK.Height + (int)Math.Round(10f * s);

        using var bmp = new Bitmap(_hintW, _hintH, PixelFormat.Format32bppPArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.Clear(Color.FromArgb(15, 23, 42));
            using var pen = new Pen(Color.FromArgb(100, 116, 139), 1f);
            g.DrawRectangle(pen, 0, 0, _hintW - 1, _hintH - 1);
            int y = padY;
            TextRenderer.DrawText(g, title, titleFont, new Rectangle(padX, y, wrapW, szT.Height + 2), Color.FromArgb(56, 189, 248), TextFormatFlags.WordBreak);
            y += szT.Height + (int)Math.Round(4f * s);
            TextRenderer.DrawText(g, body, bodyFont, new Rectangle(padX, y, wrapW, szB.Height + 2), Color.White, TextFormatFlags.WordBreak);
            y += szB.Height + (int)Math.Round(4f * s);
            TextRenderer.DrawText(g, keys, bodyFont, new Rectangle(padX, y, wrapW, szK.Height + 2), Color.FromArgb(148, 163, 184), TextFormatFlags.WordBreak);
        }
        _hintTex = UploadBitmapToTexture(bmp);
    }

    private void UpdateFpsTexture(double[] intervals, int count)
    {
        double avg = 0, jitter = 0;
        if (count > 0)
        {
            double sum = 0, min = double.MaxValue, max = double.MinValue;
            for (int i = 0; i < count; i++)
            {
                double v = intervals[i];
                sum += v;
                if (v < min) min = v;
                if (v > max) max = v;
            }
            avg = sum / count;
            jitter = (max - min) * 0.5;
        }
        double fps = avg > 0.1 ? 1000.0 / avg : 0.0;
        string hzPart = _nominalHz > 0 ? $" / {_nominalHz} Hz" : "";
        string label = fps > 0.1
            ? $"{fps:0.0} FPS{hzPart} · {avg:0.0} ms · ±{jitter:0.0} ms · D3D11"
            : $"— FPS{hzPart} · D3D11";

        if (string.Equals(label, _lastFpsLabel, StringComparison.Ordinal) && _fpsTex is not null)
            return;
        _lastFpsLabel = label;

        float s = _dpiScale;
        using var font = new Font("Consolas", 12.5f * s, FontStyle.Bold, GraphicsUnit.Pixel);
        int padX = (int)Math.Round(12f * s);
        int padY = (int)Math.Round(6f * s);
        var sz = TextRenderer.MeasureText(label, font, new Size(int.MaxValue, int.MaxValue), TextFormatFlags.SingleLine);
        int w = Math.Max((int)Math.Round(250f * s), sz.Width + padX * 2);
        int h = sz.Height + padY * 2;

        using var bmp = new Bitmap(w, h, PixelFormat.Format32bppPArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.Clear(Color.FromArgb(15, 23, 42));
            using var pen = new Pen(Color.FromArgb(51, 65, 85), 1f);
            g.DrawRectangle(pen, 0, 0, w - 1, h - 1);
            TextRenderer.DrawText(g, label, font, new Point(padX, padY), Color.FromArgb(56, 189, 248), TextFormatFlags.SingleLine);
        }

        if (_fpsTex is not null && _fpsW == w && _fpsH == h)
        {
            var bd = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppPArgb);
            try
            {
                ContextUpdateSubresource(_context, _fpsTex, 0, null, (void*)bd.Scan0, (uint)bd.Stride, 0);
            }
            finally
            {
                bmp.UnlockBits(bd);
            }
        }
        else
        {
            ReleaseCom(ref _fpsTex);
            _fpsW = w;
            _fpsH = h;
            _fpsTex = UploadBitmapToTexture(bmp);
        }
    }

    private void* UploadBitmapToTexture(Bitmap bmp)
    {
        var bd = bmp.LockBits(new Rectangle(0, 0, bmp.Width, bmp.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppPArgb);
        try
        {
            var desc = new D3d11Texture2DDesc
            {
                Width = (uint)bmp.Width,
                Height = (uint)bmp.Height,
                MipLevels = 1,
                ArraySize = 1,
                Format = DxgiFormatB8G8R8A8Unorm,
                SampleDesc = new DxgiSampleDesc { Count = 1, Quality = 0 },
                Usage = D3d11UsageDefault,
                BindFlags = 0,
                CpuAccessFlags = 0,
                MiscFlags = 0
            };
            var init = new D3d11SubresourceData
            {
                pSysMem = (void*)bd.Scan0,
                SysMemPitch = (uint)bd.Stride,
                SysMemSlicePitch = (uint)(bd.Stride * bmp.Height)
            };
            void* tex = null;
            int hr = CreateTexture2D(_device, &desc, &init, &tex);
            return hr >= 0 ? tex : null;
        }
        finally
        {
            bmp.UnlockBits(bd);
        }
    }

    private void ReleaseSceneTextures()
    {
        ReleaseCom(ref _bgTex);
        ReleaseCom(ref _hintTex);
        ReleaseCom(ref _fpsTex);
        _lastFpsLabel = "";
        for (int i = 0; i < _rocketTex.Length; i++)
            ReleaseCom(ref _rocketTex[i]);
        for (int i = 0; i < _clarityTileTex.Length; i++)
            ReleaseCom(ref _clarityTileTex[i]);
        for (int i = 0; i < _skipCellTex.Length; i++)
            ReleaseCom(ref _skipCellTex[i]);
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _stopRequested = true;
        try { _renderThread?.Join(600); } catch { }
        _renderThread = null;

        ReleaseSceneTextures();
        ReleaseCom(ref _swapChain);
        ReleaseCom(ref _context);
        ReleaseCom(ref _device);
        ReleaseCom(ref _factory);
    }

    private static void ReleaseCom(ref void* ptr)
    {
        if (ptr is null)
            return;
        try
        {
            void** vtbl = *(void***)ptr;
            ((delegate* unmanaged[Stdcall]<void*, uint>)vtbl[2])(ptr);
        }
        catch { }
        ptr = null;
    }

    private static int EnumAdapters1(void* factory, uint index, void** adapter)
    {
        void** vtbl = *(void***)factory;
        return ((delegate* unmanaged[Stdcall]<void*, uint, void**, int>)vtbl[12])(factory, index, adapter);
    }

    private static int GetDesc1(void* adapter, DxgiAdapterDesc1* desc)
    {
        void** vtbl = *(void***)adapter;
        return ((delegate* unmanaged[Stdcall]<void*, DxgiAdapterDesc1*, int>)vtbl[10])(adapter, desc);
    }

    private static int CreateSwapChainForHwnd(void* factory2, void* device, IntPtr hwnd, DxgiSwapChainDesc1* desc, void* fullscreenDesc, void* restrictOutput, void** swapChain)
    {
        void** vtbl = *(void***)factory2;
        return ((delegate* unmanaged[Stdcall]<void*, void*, IntPtr, DxgiSwapChainDesc1*, void*, void*, void**, int>)vtbl[15])(factory2, device, hwnd, desc, fullscreenDesc, restrictOutput, swapChain);
    }

    private static int SwapChainPresent(void* swapChain, uint syncInterval, uint flags)
    {
        void** vtbl = *(void***)swapChain;
        return ((delegate* unmanaged[Stdcall]<void*, uint, uint, int>)vtbl[8])(swapChain, syncInterval, flags);
    }

    private static int SwapChainGetBuffer(void* swapChain, uint buffer, Guid* riid, void** surface)
    {
        void** vtbl = *(void***)swapChain;
        return ((delegate* unmanaged[Stdcall]<void*, uint, Guid*, void**, int>)vtbl[9])(swapChain, buffer, riid, surface);
    }

    private static int CreateTexture2D(void* device, D3d11Texture2DDesc* desc, D3d11SubresourceData* initData, void** texture)
    {
        void** vtbl = *(void***)device;
        return ((delegate* unmanaged[Stdcall]<void*, D3d11Texture2DDesc*, D3d11SubresourceData*, void**, int>)vtbl[5])(device, desc, initData, texture);
    }

    private static void ContextCopySubresourceRegion(void* ctx, void* dst, uint dstSubres, uint dstX, uint dstY, uint dstZ, void* src, uint srcSubres, D3d11Box* srcBox)
    {
        void** vtbl = *(void***)ctx;
        ((delegate* unmanaged[Stdcall]<void*, void*, uint, uint, uint, uint, void*, uint, D3d11Box*, void>)vtbl[46])(ctx, dst, dstSubres, dstX, dstY, dstZ, src, srcSubres, srcBox);
    }

    private static void ContextCopyResource(void* ctx, void* dst, void* src)
    {
        void** vtbl = *(void***)ctx;
        ((delegate* unmanaged[Stdcall]<void*, void*, void*, void>)vtbl[47])(ctx, dst, src);
    }

    private static void ContextUpdateSubresource(void* ctx, void* dst, uint subres, void* box, void* srcData, uint rowPitch, uint depthPitch)
    {
        void** vtbl = *(void***)ctx;
        ((delegate* unmanaged[Stdcall]<void*, void*, uint, void*, void*, uint, uint, void>)vtbl[48])(ctx, dst, subres, box, srcData, rowPitch, depthPitch);
    }
}
