// Copyright (c) MagicTray Contributors. Licensed under GPL-3.0.

using System.Runtime.InteropServices;

namespace MagicTray;

internal enum GpuStressTarget
{
    Integrated = 0,
    Discrete = 1
}

internal sealed record D3d11AdapterCandidate(
    int Index,
    string Description,
    uint VendorId,
    ulong DedicatedVideoMemoryBytes,
    bool IsSoftware,
    ulong SharedSystemMemoryBytes = 0,
    uint DeviceId = 0);

internal readonly record struct VramAllocationPlan(
    int TargetTotalMb,
    int ChunkSizeMb,
    int VerifyBufferMb);

internal readonly record struct GpuDispatchWorkload(
    uint MemSteps,
    uint TexSteps);

internal sealed record D3d11StressStatus(
    bool HardwareAvailable,
    bool DeviceRemovedTdr,
    string AdapterName,
    string? FallbackReason,
    double InstantFps,
    long CompletedDispatches,
    double WorkUnitsPerSec = 0.0,
    int VramAllocatedMb = 0,
    int VramErrorCount = 0,
    int RenderWidth = 0,
    int RenderHeight = 0,
    ulong AntiDceChecksum = 0,
    string? TdrReason = null,
    bool RasterPipelineActive = false,
    int DedicatedVramMb = 0,
    int SharedVramMb = 0,
    uint VendorId = 0,
    uint DeviceId = 0);

/// <summary>
/// Built-in Direct3D 11 compute + 3D rasterization (VS/PS/Depth/Alpha-Blend/ROP) + texture sampling + VRAM stress runner
/// at fixed 2560×1440 internal resolution. Uses system dxgi.dll, d3d11.dll, and d3dcompiler_47.dll.
/// Never initializes DXGI/D3D11 until RunAsync is invoked.
/// </summary>
internal static unsafe class D3d11StressRunner
{
    internal const int FixedRenderWidth = 2560;
    internal const int FixedRenderHeight = 1440;
    internal const int FixedTextureSize = 512;
    internal const uint UnifiedMemSteps = 2u;
    internal const uint UnifiedTexSteps = 2u;
    internal const uint RasterInstancesPerAluLoop = 64u;
    internal const int BoostTransientBurstCount = 4;
    internal const int BoostTransientActiveMs = 320;
    internal const int BoostTransientIdleMs = 200;
    internal const int PipelineDepth = 3;
    internal const uint DefaultAluLoops = 48u;
    internal const uint MaxAluLoops = 96u;
    internal const double TdrClampDispatchMs = 300.0;
    internal const long QueryStallTimeoutMs = 7000;
    private const long MaxIdleHoldTimeoutMs = 65_000;

    private const int ReadbackTileSize = 16;
    private const uint ThreadGroupSizeXY = 16; // 16x16 = 256 threads per group
    private const uint TotalGroupsX = (FixedRenderWidth + ThreadGroupSizeXY - 1) / ThreadGroupSizeXY; // 160
    private const uint TotalGroupsY = (FixedRenderHeight + ThreadGroupSizeXY - 1) / ThreadGroupSizeXY; // 90

    private const uint VendorNvidia = 0x10DE;
    private const uint VendorAmd = 0x1002;
    private const uint VendorIntel = 0x8086;
    private const uint VendorMicrosoft = 0x1414;
    private const uint DxgiAdapterFlagSoftware = 2;

    private const int D3dDriverTypeUnknown = 0;
    private const int D3dFeatureLevel11_0 = 0xB000;
    private const uint D3d11SdkVersion = 7;

    private const uint D3d11UsageDefault = 0;
    private const uint D3d11UsageStaging = 3;
    private const uint D3d11BindConstantBuffer = 0x4;
    private const uint D3d11BindShaderResource = 0x8;
    private const uint D3d11BindRenderTarget = 0x20;
    private const uint D3d11BindDepthStencil = 0x40;
    private const uint D3d11BindUnorderedAccess = 0x80;
    private const uint D3d11CpuAccessRead = 0x20000;
    private const uint D3d11ResourceMiscBufferStructured = 0x40;
    private const uint D3d11MapRead = 1;

    private const int DxgiFormatUnknown = 0;
    private const int DxgiFormatR8G8B8A8Unorm = 28;
    private const int DxgiFormatD24UnormS8Uint = 45;
    private const int D3d11UavDimensionBuffer = 1;
    private const int D3d11QueryEvent = 0;
    private const int D3d11FilterMinMagMipLinear = 0x15;
    private const int D3d11TextureAddressWrap = 1;
    private const int D3d11ComparisonNever = 1;
    private const int D3d11ComparisonLessEqual = 4;
    private const int D3d11ComparisonAlways = 8;
    private const uint D3d11ClearDepth = 0x1;
    private const uint D3d11PrimitiveTopologyTriangleList = 4;
    private const int D3d11BlendOne = 2;
    private const int D3d11BlendSrcAlpha = 5;
    private const int D3d11BlendInvSrcAlpha = 6;
    private const int D3d11BlendOpAdd = 1;
    private const int D3d11DepthWriteMaskAll = 1;
    private const int D3d11StencilOpKeep = 1;
    private const int D3d11FillSolid = 3;
    private const int D3d11CullNone = 1;

    private const int SFalse = 1;
    internal const int DxgiErrorDeviceRemoved = unchecked((int)0x887A0005);
    internal const int DxgiErrorDeviceHung = unchecked((int)0x887A0006);
    internal const int DxgiErrorDeviceReset = unchecked((int)0x887A0007);
    internal const int DxgiErrorDriverInternalError = unchecked((int)0x887A0020);

    private const uint ElementCountFallback = 65536;
    private const uint ElementStride = 16; // float4
    private const uint DefaultVerifySeed = 0x6D2B79F5u;
    private const long VerifyIntervalMs = 7000;
    private const int MaxVramErrorCount = 1_000_000;

    private static readonly Guid IidDxgiFactory1 = new("770aae78-f26f-4dba-a829-253c83d1b387");
    private static ulong _gpuAntiDceSink;

    private static readonly byte[] ComputeShaderHlsl = System.Text.Encoding.ASCII.GetBytes("""
cbuffer Params : register(b0)
{
    uint Seed;
    uint AluLoops;
    uint ElementMask;
    uint MemSteps;
    float ScaleA;
    float ScaleB;
    uint ChunkSalt;
    uint GroupYOffset;
    uint RenderWidth;
    uint RenderHeight;
    uint TexSteps;
    uint RasterInstances;
};

Texture2D<float4> SrcTex : register(t0);
SamplerState LinearWrap : register(s0);
RWTexture2D<unorm float4> OutTex : register(u0);
RWStructuredBuffer<float4> VramBuf : register(u1);

[numthreads(16, 16, 1)]
void CSMain(uint3 dtid : SV_DispatchThreadID, uint3 gid : SV_GroupID, uint gindex : SV_GroupIndex)
{
    uint2 pix = uint2(dtid.x, dtid.y + GroupYOffset * 16u);
    if (pix.x >= RenderWidth || pix.y >= RenderHeight)
        return;

    float2 uv = (float2(pix) + 0.5f) / float2(RenderWidth, RenderHeight);
    uint lin = pix.y * RenderWidth + pix.x;
    uint groupLin = gid.y * 160u + gid.x;
    uint h = groupLin ^ (Seed * 0x9E3779B9u) ^ (ChunkSalt * 0x85EBCA6Bu);
    h = ((h ^ (h >> 16)) * 2246822519u);
    // Warp/wavefront-coalesced 256-element tile across the full VRAM pool (prevents 4-8x random cache-line amplification on LPDDR5 iGPUs).
    uint pos = ((h & ~255u) + gindex) & ElementMask;
    uint stride = 4096u + (((gid.x ^ gid.y) & 63u) << 8);

    float4 tex0 = SrcTex.SampleLevel(LinearWrap, uv + float2(float(Seed & 31u) * 0.0078125f, float(ChunkSalt & 15u) * 0.015625f), 0);
    float s = float((lin + Seed + ChunkSalt) & 0xFFFFu) * 0.000137f + 0.25f;
    float4 v = mad(tex0, float4(0.85f, 0.91f, 0.77f, 1.03f), float4(s, s * 1.13f, s * 0.79f, s * 1.31f));

    uint steps = max(1u, MemSteps);
    uint innerLoops = max(1u, AluLoops);
    uint tSteps = max(1u, TexSteps);

    [loop]
    for (uint m = 0; m < steps; m++)
    {
        float4 mem = VramBuf[pos];
        if (!all(isfinite(mem)) || dot(mem, mem) < 1e-6f || dot(mem, mem) > 1e6f)
        {
            mem = v;
        }
        v = mad(v, float4(0.5f, 0.5f, 0.5f, 0.5f), mem * 0.5f);

        float2 sampleUv = uv + v.xy * 0.137f + float2(float(m) * 0.19f, float(ChunkSalt) * 0.07f);
        float4 tVal = SrcTex.SampleLevel(LinearWrap, sampleUv, 0);
        v = mad(tVal, float4(0.41f, 0.37f, 0.43f, 0.29f), v * 0.73f);

        [loop]
        for (uint i = 0; i < innerLoops; i++)
        {
            // Realistic 3D/PBR shader FP32 FMA balance (~60 FP32 ops : 1 scalar rsqrt SFU).
            // Avoids sin/cos SFU bottlenecks that artificially penalize NVIDIA/AMD dGPUs (1/8 SFU) vs Intel Xe iGPUs (1/4 SFU).
            float fi = float(m * innerLoops + i + 1u) * 0.0017f;
            float4 p = mad(v, float4(ScaleA, ScaleB, ScaleA * 0.91f, ScaleB * 1.07f), float4(fi, -fi * 0.73f, fi * 0.53f, -fi * 0.37f));
            float4 m0 = float4(
                dot(p, float4(0.81f, -0.37f, 0.29f, 0.17f)),
                dot(p, float4(0.23f, 0.79f, -0.41f, 0.31f)),
                dot(p, float4(-0.19f, 0.43f, 0.73f, -0.27f)),
                dot(p, float4(0.37f, -0.21f, 0.13f, 0.83f)));
            float4 q = mad(m0, float4(0.67f, -0.59f, 0.71f, -0.63f), p.wzyx * 0.47f);
            float4 m1 = float4(
                dot(q, float4(0.61f, 0.31f, -0.47f, 0.29f)),
                dot(q, float4(-0.33f, 0.67f, 0.27f, -0.43f)),
                dot(q, float4(0.41f, -0.29f, 0.63f, 0.37f)),
                dot(q, float4(-0.27f, 0.47f, -0.31f, 0.69f)));
            float4 w = mad(m1, float4(0.73f, 0.69f, 0.71f, 0.67f), m0.yxwz * 0.39f);
            float invLen = rsqrt(dot(w, w) + 0.25f);
            v = mad(w, invLen, v.zwxy * 0.21f + float4(0.07f, -0.05f, 0.09f, -0.03f));
        }

        if (tSteps > 1u)
        {
            float4 tVal2 = SrcTex.SampleLevel(LinearWrap, sampleUv + v.zw * 0.091f, 0);
            v = mad(tVal2, float4(0.25f, 0.29f, 0.23f, 0.31f), v * 0.85f);
        }

        if (!all(isfinite(v)) || dot(v, v) < 1e-6f || dot(v, v) > 1e6f)
        {
            v = float4(s, s * 1.13f, s * 0.79f, s * 1.31f);
        }
        VramBuf[pos] = v;
        pos = (pos + stride) & ElementMask;
    }

    float3 rgb = saturate(abs(frac(v.xyz)));
    OutTex[pix] = float4(rgb, 1.0f);
}
""");

    private static readonly byte[] RasterShaderHlsl = System.Text.Encoding.ASCII.GetBytes("""
cbuffer Params : register(b0)
{
    uint Seed;
    uint AluLoops;
    uint ElementMask;
    uint MemSteps;
    float ScaleA;
    float ScaleB;
    uint ChunkSalt;
    uint GroupYOffset;
    uint RenderWidth;
    uint RenderHeight;
    uint TexSteps;
    uint RasterInstances;
};

Texture2D<float4> SrcTex : register(t0);
SamplerState LinearWrap : register(s0);

struct VSOut
{
    float4 Pos : SV_Position;
    float2 Uv  : TEXCOORD0;
    float3 Nrm : TEXCOORD1;
    float4 Col : COLOR0;
};

VSOut VSMain(uint vid : SV_VertexID, uint iid : SV_InstanceID)
{
    static const float2 kCorners[6] = {
        float2(-1.0f, -1.0f), float2(-1.0f,  1.0f), float2( 1.0f,  1.0f),
        float2(-1.0f, -1.0f), float2( 1.0f,  1.0f), float2( 1.0f, -1.0f)
    };
    static const float2 kUvs[6] = {
        float2(0.0f, 1.0f), float2(0.0f, 0.0f), float2(1.0f, 0.0f),
        float2(0.0f, 1.0f), float2(1.0f, 0.0f), float2(1.0f, 1.0f)
    };

    uint h = (iid + 1u) * 747796405u ^ (Seed * 2891336453u) ^ (ChunkSalt * 277803737u);
    h = ((h >> ((h >> 28u) + 4u)) ^ h) * 277803737u;
    h = (h >> 22u) ^ h;

    float rx = float(h & 1023u) / 1023.0f;
    float ry = float((h >> 10u) & 1023u) / 1023.0f;
    float rz = float((h >> 20u) & 1023u) / 1023.0f;

    float angle = (rx + float(Seed & 255u) * 0.0245f) * 6.2831853f;
    float sA, cA;
    sincos(angle, sA, cA);

    uint cornerIdx = vid % 6u;
    float2 corner = kCorners[cornerIdx];
    float2 rot = float2(corner.x * cA - corner.y * sA, corner.x * sA + corner.y * cA);

    float depth = 0.12f + rz * 0.80f;
    float scale = 0.065f / (0.65f + depth * 0.55f);
    float2 center = float2(rx * 1.84f - 0.92f, ry * 1.84f - 0.92f);
    float2 pos2 = center + rot * float2(scale, scale * 1.7777778f);

    VSOut o;
    o.Pos = float4(pos2, depth, 1.0f);
    o.Uv = kUvs[cornerIdx] + float2(rx * 0.5f, ry * 0.5f);
    o.Nrm = normalize(float3(rot.x * 0.7f, rot.y * 0.7f, 0.75f + 0.25f * rz));
    o.Col = float4(0.35f + 0.65f * rx, 0.35f + 0.65f * ry, 0.35f + 0.65f * rz, 0.55f);
    return o;
}

float4 PSMain(VSOut inp) : SV_Target
{
    float4 t0 = SrcTex.SampleLevel(LinearWrap, inp.Uv, 0);
    float4 t1 = SrcTex.SampleLevel(LinearWrap, inp.Uv * 1.73f + float2(float(Seed & 31u) * 0.015625f, 0.21f), 0);

    float3 n = normalize(inp.Nrm + (t0.xyz - 0.5f) * 0.35f);
    float3 l = normalize(float3(0.45f * ScaleA, 0.62f, 0.64f * ScaleB));
    float3 v = float3(0.0f, 0.0f, 1.0f);
    float3 h = normalize(l + v);

    float ndl = saturate(dot(n, l));
    float spec = pow(saturate(dot(n, h)), 24.0f);
    float3 lit = (t0.rgb * 0.65f + t1.rgb * 0.35f) * inp.Col.rgb * (0.25f + 0.85f * ndl) + float3(0.45f, 0.42f, 0.38f) * spec;
    return float4(saturate(lit), inp.Col.a);
}
""");

    [StructLayout(LayoutKind.Sequential)]
    private struct MEMORYSTATUSEX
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

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX lpBuffer);

    [DllImport("winmm.dll")]
    private static extern uint timeBeginPeriod(uint uPeriod);

    [DllImport("winmm.dll")]
    private static extern uint timeEndPeriod(uint uPeriod);

    [StructLayout(LayoutKind.Sequential)]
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
    private struct D3d11BufferDesc
    {
        public uint ByteWidth;
        public uint Usage;
        public uint BindFlags;
        public uint CPUAccessFlags;
        public uint MiscFlags;
        public uint StructureByteStride;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct D3d11Texture2DDesc
    {
        public uint Width;
        public uint Height;
        public uint MipLevels;
        public uint ArraySize;
        public int Format;
        public uint SampleCount;
        public uint SampleQuality;
        public uint Usage;
        public uint BindFlags;
        public uint CPUAccessFlags;
        public uint MiscFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct D3d11SamplerDesc
    {
        public int Filter;
        public int AddressU;
        public int AddressV;
        public int AddressW;
        public float MipLODBias;
        public uint MaxAnisotropy;
        public int ComparisonFunc;
        public float BorderColor0;
        public float BorderColor1;
        public float BorderColor2;
        public float BorderColor3;
        public float MinLOD;
        public float MaxLOD;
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

    [StructLayout(LayoutKind.Sequential)]
    private struct D3d11SubresourceData
    {
        public void* pSysMem;
        public uint SysMemPitch;
        public uint SysMemSlicePitch;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct D3d11MappedSubresource
    {
        public void* pData;
        public uint RowPitch;
        public uint DepthPitch;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct D3d11UavBufferDesc
    {
        public uint FirstElement;
        public uint NumElements;
        public uint Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct D3d11UnorderedAccessViewDesc
    {
        public int Format;
        public int ViewDimension;
        public D3d11UavBufferDesc Buffer;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct D3d11QueryDesc
    {
        public int Query;
        public uint MiscFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct D3d11Viewport
    {
        public float TopLeftX;
        public float TopLeftY;
        public float Width;
        public float Height;
        public float MinDepth;
        public float MaxDepth;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct D3d11RenderTargetBlendDesc
    {
        public int BlendEnable;
        public int SrcBlend;
        public int DestBlend;
        public int BlendOp;
        public int SrcBlendAlpha;
        public int DestBlendAlpha;
        public int BlendOpAlpha;
        public byte RenderTargetWriteMask;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct D3d11BlendDesc
    {
        public int AlphaToCoverageEnable;
        public int IndependentBlendEnable;
        public D3d11RenderTargetBlendDesc RenderTarget0;
        public D3d11RenderTargetBlendDesc RenderTarget1;
        public D3d11RenderTargetBlendDesc RenderTarget2;
        public D3d11RenderTargetBlendDesc RenderTarget3;
        public D3d11RenderTargetBlendDesc RenderTarget4;
        public D3d11RenderTargetBlendDesc RenderTarget5;
        public D3d11RenderTargetBlendDesc RenderTarget6;
        public D3d11RenderTargetBlendDesc RenderTarget7;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct D3d11DepthStencilOpDesc
    {
        public int StencilFailOp;
        public int StencilDepthFailOp;
        public int StencilPassOp;
        public int StencilFunc;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct D3d11DepthStencilDesc
    {
        public int DepthEnable;
        public int DepthWriteMask;
        public int DepthFunc;
        public int StencilEnable;
        public byte StencilReadMask;
        public byte StencilWriteMask;
        public D3d11DepthStencilOpDesc FrontFace;
        public D3d11DepthStencilOpDesc BackFace;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct D3d11RasterizerDesc
    {
        public int FillMode;
        public int CullMode;
        public int FrontCounterClockwise;
        public int DepthBias;
        public float DepthBiasClamp;
        public float SlopeScaledDepthBias;
        public int DepthClipEnable;
        public int ScissorEnable;
        public int MultisampleEnable;
        public int AntialiasedLineEnable;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct StressParams
    {
        public uint Seed;
        public uint AluLoops;
        public uint ElementMask;
        public uint MemSteps;
        public float ScaleA;
        public float ScaleB;
        public uint ChunkSalt;
        public uint GroupYOffset;
        public uint RenderWidth;
        public uint RenderHeight;
        public uint TexSteps;
        public uint RasterInstances;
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

    [DllImport("d3dcompiler_47.dll", CharSet = CharSet.Ansi)]
    private static extern int D3DCompile(
        byte* pSrcData,
        nuint srcDataSize,
        string? pSourceName,
        void* pDefines,
        void* pInclude,
        string pEntrypoint,
        string pTarget,
        uint flags1,
        uint flags2,
        void** ppCode,
        void** ppErrorMsgs);

    internal static (int Width, int Height) GetFixedRenderResolution()
        => (FixedRenderWidth, FixedRenderHeight);

    internal static GpuDispatchWorkload GetUnifiedDispatchWorkload(GpuStressTarget target)
    {
        _ = target;
        return new GpuDispatchWorkload(UnifiedMemSteps, UnifiedTexSteps);
    }

    internal static long ComputeDispatchWorkUnits(uint aluLoops, GpuDispatchWorkload workload)
        => (long)Math.Max(1u, workload.MemSteps) * Math.Max(1u, aluLoops) * 256L;

    internal static uint ComputeRasterInstanceCount(uint aluLoops)
        => Math.Max(1u, aluLoops) * RasterInstancesPerAluLoop;

    internal static bool ShouldRunBoostTransientCheck(int warmupSeconds)
        => warmupSeconds >= 10;

    internal static bool ShouldHoldIdleDeviceForCoolDown(GpuStressTarget target, int coolDownSeconds, bool tdrDetected, bool hardwareAvailable)
        => target == GpuStressTarget.Discrete && coolDownSeconds > 0 && !tdrDetected && hardwareAvailable;

    internal static uint AdaptAluLoops(uint currentAluLoops, double gpuDispatchMs)
    {
        uint cur = Math.Clamp(currentAluLoops, 1u, MaxAluLoops);
        // Uniform fixed workload (DefaultAluLoops) across all modern dGPU/iGPU architectures so memory-latency
        // differences around a low ms threshold can never trap an iGPU at aluLoops=1. Only clamp down for TDR safety
        // on very slow GPUs (>300 ms/dispatch) and recover back up toward DefaultAluLoops if a transient stall clears.
        if (gpuDispatchMs > TdrClampDispatchMs && cur > 1u)
            return Math.Max(1u, cur / 2u);
        if (gpuDispatchMs > 0.1 && gpuDispatchMs < 100.0 && cur < DefaultAluLoops)
            return Math.Min(DefaultAluLoops, Math.Max(cur + 1u, cur * 2u));
        return cur;
    }

    internal static double ComputeEffectiveWorkUnitsPerSec(
        long completedWorkUnits,
        double totalElapsedSeconds,
        double verifyOverheadSeconds)
    {
        double effectiveSec = totalElapsedSeconds - Math.Max(0.0, verifyOverheadSeconds);
        return completedWorkUnits > 0 && effectiveSec > 0.1
            ? completedWorkUnits / effectiveSec
            : 0.0;
    }

    internal static byte[] BuildProceduralTextureRgba8(int width, int height)
    {
        if (width <= 0 || height <= 0)
            return [];

        var data = new byte[width * height * 4];
        uint state = 0xC3A5C85Cu;
        int idx = 0;
        for (int y = 0; y < height; y++)
        {
            double sy = Math.Sin(y * 0.17);
            for (int x = 0; x < width; x++)
            {
                state = NextVramPatternWord(state ^ (uint)(x * 73856093 ^ y * 19349663));
                double sx = Math.Cos(x * 0.13);
                int checker = (((x >> 3) + (y >> 3)) & 1) == 0 ? 48 : 204;
                byte r = (byte)((state & 0xFF) ^ checker);
                byte g = (byte)Math.Clamp((int)((sx * 0.5 + 0.5) * 200.0 + ((state >> 8) & 0x37)), 0, 255);
                byte b = (byte)Math.Clamp((int)((sy * 0.5 + 0.5) * 200.0 + ((state >> 16) & 0x37)), 0, 255);
                byte a = (byte)(128 + ((state >> 24) & 0x7F));
                data[idx++] = r;
                data[idx++] = g;
                data[idx++] = b;
                data[idx++] = a;
            }
        }
        return data;
    }

    internal static int SelectAdapterIndex(IReadOnlyList<D3d11AdapterCandidate> adapters, GpuStressTarget target)
    {
        if (adapters.Count == 0)
            return -1;

        var hw = adapters
            .Where(a => !a.IsSoftware && a.VendorId != VendorMicrosoft)
            .ToList();
        if (hw.Count == 0)
            return -1;

        if (target == GpuStressTarget.Discrete)
        {
            var nv = hw.Where(a => a.VendorId == VendorNvidia)
                       .OrderByDescending(a => a.DedicatedVideoMemoryBytes)
                       .FirstOrDefault();
            if (nv is not null)
                return nv.Index;

            return hw.OrderByDescending(a => a.DedicatedVideoMemoryBytes).First().Index;
        }

        bool hasNvidia = hw.Any(a => a.VendorId == VendorNvidia);
        if (hasNvidia)
        {
            var igpu = hw.Where(a => a.VendorId is VendorIntel or VendorAmd)
                         .OrderBy(a => a.DedicatedVideoMemoryBytes)
                         .FirstOrDefault();
            if (igpu is not null)
                return igpu.Index;
        }

        return hw.OrderBy(a => a.DedicatedVideoMemoryBytes).First().Index;
    }

    internal static VramAllocationPlan CalculateSafeVramPlan(
        GpuStressTarget target,
        ulong dedicatedVideoMemoryBytes,
        ulong availableSystemRamBytes)
    {
        if (target == GpuStressTarget.Discrete)
        {
            double dedicatedMb = dedicatedVideoMemoryBytes / (1024.0 * 1024.0);
            int rawMb = (int)(Math.Floor((dedicatedMb * 0.625) / 64.0) * 64.0);
            int totalMb = Math.Clamp(rawMb, 256, 4096);
            int chunkMb = totalMb >= 512 ? 128 : 64;
            int verifyMb = totalMb >= 512 ? 64 : 32;
            return new VramAllocationPlan(totalMb, chunkMb, verifyMb);
        }

        int iTotalMb;
        if (availableSystemRamBytes == 0)
        {
            iTotalMb = 256;
        }
        else
        {
            double freeRamMb = availableSystemRamBytes / (1024.0 * 1024.0);
            int ramCap32 = (int)(Math.Floor((freeRamMb * 0.15) / 32.0) * 32.0);
            if (ramCap32 >= 256)
                iTotalMb = Math.Min(512, (ramCap32 / 64) * 64);
            else
                iTotalMb = Math.Clamp(ramCap32, 32, 256);
        }

        int iVerifyMb = iTotalMb >= 128 ? 32 : 16;
        return new VramAllocationPlan(iTotalMb, 64, iVerifyMb);
    }

    internal static (int BankCount, int BankSizeMb, int TotalVerifyMb) CalculateDistributedVramVerifyPlan(
        int targetTotalMb,
        int maxVerifyMb)
    {
        if (targetTotalMb >= 1024)
            return (8, 16, 128);
        if (targetTotalMb >= 512)
            return (4, 16, 64);
        if (targetTotalMb >= 128)
            return (2, 16, 32);
        int singleMb = Math.Clamp(maxVerifyMb > 0 ? Math.Min(maxVerifyMb, 16) : 16, 8, 16);
        return (1, singleMb, singleMb);
    }

    internal static uint ComputeVerifyBankSeed(uint baseSeed, int bankIndex)
        => baseSeed ^ ((uint)(bankIndex + 1) * 0x9E3779B9u);

    internal static uint NextVramPatternWord(uint state)
    {
        if (state == 0)
            state = 0xA5A55A5Au;
        state ^= state << 13;
        state ^= state >> 17;
        state ^= state << 5;
        return state;
    }

    internal static void FillVramPattern(Span<uint> buffer, uint seed)
    {
        uint state = seed == 0 ? DefaultVerifySeed : seed;
        for (int i = 0; i < buffer.Length; i++)
        {
            state = NextVramPatternWord(state);
            buffer[i] = state ^ ((uint)i * 0x9E3779B9u);
        }
    }

    internal static int CountVramPatternErrors(ReadOnlySpan<uint> actual, uint seed)
    {
        uint state = seed == 0 ? DefaultVerifySeed : seed;
        int errors = 0;
        for (int i = 0; i < actual.Length; i++)
        {
            state = NextVramPatternWord(state);
            uint expected = state ^ ((uint)i * 0x9E3779B9u);
            if (actual[i] != expected)
            {
                errors++;
                if (errors >= MaxVramErrorCount)
                    break;
            }
        }
        return errors;
    }

    private static ulong QueryAvailableSystemRamBytes()
    {
        try
        {
            var mem = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
            if (GlobalMemoryStatusEx(ref mem))
                return mem.ullAvailPhys;
        }
        catch { }
        return 0;
    }

    private static void ReleaseCom(ref void* ptr)
    {
        if (ptr is null)
            return;
        try
        {
            void** vtbl = *(void***)ptr;
            var release = (delegate* unmanaged[Stdcall]<void*, uint>)vtbl[2];
            release(ptr);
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

    private static void* GetBufferPointer(void* blob)
    {
        void** vtbl = *(void***)blob;
        return ((delegate* unmanaged[Stdcall]<void*, void*>)vtbl[3])(blob);
    }

    private static nuint GetBufferSize(void* blob)
    {
        void** vtbl = *(void***)blob;
        return ((delegate* unmanaged[Stdcall]<void*, nuint>)vtbl[4])(blob);
    }

    private static int CreateBuffer(void* device, D3d11BufferDesc* desc, D3d11SubresourceData* initData, void** buffer)
    {
        void** vtbl = *(void***)device;
        return ((delegate* unmanaged[Stdcall]<void*, D3d11BufferDesc*, D3d11SubresourceData*, void**, int>)vtbl[3])(device, desc, initData, buffer);
    }

    private static int CreateTexture2D(void* device, D3d11Texture2DDesc* desc, D3d11SubresourceData* initData, void** texture)
    {
        void** vtbl = *(void***)device;
        return ((delegate* unmanaged[Stdcall]<void*, D3d11Texture2DDesc*, D3d11SubresourceData*, void**, int>)vtbl[5])(device, desc, initData, texture);
    }

    private static int CreateShaderResourceView(void* device, void* resource, void* desc, void** srv)
    {
        void** vtbl = *(void***)device;
        return ((delegate* unmanaged[Stdcall]<void*, void*, void*, void**, int>)vtbl[7])(device, resource, desc, srv);
    }

    private static int CreateUnorderedAccessView(void* device, void* resource, D3d11UnorderedAccessViewDesc* desc, void** uav)
    {
        void** vtbl = *(void***)device;
        return ((delegate* unmanaged[Stdcall]<void*, void*, D3d11UnorderedAccessViewDesc*, void**, int>)vtbl[8])(device, resource, desc, uav);
    }

    private static int CreateRenderTargetView(void* device, void* resource, void* desc, void** rtv)
    {
        void** vtbl = *(void***)device;
        return ((delegate* unmanaged[Stdcall]<void*, void*, void*, void**, int>)vtbl[9])(device, resource, desc, rtv);
    }

    private static int CreateDepthStencilView(void* device, void* resource, void* desc, void** dsv)
    {
        void** vtbl = *(void***)device;
        return ((delegate* unmanaged[Stdcall]<void*, void*, void*, void**, int>)vtbl[10])(device, resource, desc, dsv);
    }

    private static int CreateVertexShader(void* device, void* bytecode, nuint bytecodeLen, void* classLinkage, void** shader)
    {
        void** vtbl = *(void***)device;
        return ((delegate* unmanaged[Stdcall]<void*, void*, nuint, void*, void**, int>)vtbl[12])(device, bytecode, bytecodeLen, classLinkage, shader);
    }

    private static int CreatePixelShader(void* device, void* bytecode, nuint bytecodeLen, void* classLinkage, void** shader)
    {
        void** vtbl = *(void***)device;
        return ((delegate* unmanaged[Stdcall]<void*, void*, nuint, void*, void**, int>)vtbl[15])(device, bytecode, bytecodeLen, classLinkage, shader);
    }

    private static int CreateComputeShader(void* device, void* bytecode, nuint bytecodeLen, void* classLinkage, void** shader)
    {
        void** vtbl = *(void***)device;
        return ((delegate* unmanaged[Stdcall]<void*, void*, nuint, void*, void**, int>)vtbl[18])(device, bytecode, bytecodeLen, classLinkage, shader);
    }

    private static int CreateBlendState(void* device, D3d11BlendDesc* desc, void** blendState)
    {
        void** vtbl = *(void***)device;
        return ((delegate* unmanaged[Stdcall]<void*, D3d11BlendDesc*, void**, int>)vtbl[20])(device, desc, blendState);
    }

    private static int CreateDepthStencilState(void* device, D3d11DepthStencilDesc* desc, void** depthStencilState)
    {
        void** vtbl = *(void***)device;
        return ((delegate* unmanaged[Stdcall]<void*, D3d11DepthStencilDesc*, void**, int>)vtbl[21])(device, desc, depthStencilState);
    }

    private static int CreateRasterizerState(void* device, D3d11RasterizerDesc* desc, void** rasterizerState)
    {
        void** vtbl = *(void***)device;
        return ((delegate* unmanaged[Stdcall]<void*, D3d11RasterizerDesc*, void**, int>)vtbl[22])(device, desc, rasterizerState);
    }

    private static int CreateSamplerState(void* device, D3d11SamplerDesc* desc, void** sampler)
    {
        void** vtbl = *(void***)device;
        return ((delegate* unmanaged[Stdcall]<void*, D3d11SamplerDesc*, void**, int>)vtbl[23])(device, desc, sampler);
    }

    private static int CreateQuery(void* device, D3d11QueryDesc* desc, void** query)
    {
        void** vtbl = *(void***)device;
        return ((delegate* unmanaged[Stdcall]<void*, D3d11QueryDesc*, void**, int>)vtbl[24])(device, desc, query);
    }

    private static int GetDeviceRemovedReason(void* device)
    {
        void** vtbl = *(void***)device;
        return ((delegate* unmanaged[Stdcall]<void*, int>)vtbl[39])(device);
    }

    private static void ContextVSSetConstantBuffers(void* ctx, uint startSlot, uint numBuffers, void** buffers)
    {
        void** vtbl = *(void***)ctx;
        ((delegate* unmanaged[Stdcall]<void*, uint, uint, void**, void>)vtbl[7])(ctx, startSlot, numBuffers, buffers);
    }

    private static void ContextPSSetShaderResources(void* ctx, uint startSlot, uint numViews, void** srvs)
    {
        void** vtbl = *(void***)ctx;
        ((delegate* unmanaged[Stdcall]<void*, uint, uint, void**, void>)vtbl[8])(ctx, startSlot, numViews, srvs);
    }

    private static void ContextPSSetShader(void* ctx, void* shader, void** classInstances, uint numClassInstances)
    {
        void** vtbl = *(void***)ctx;
        ((delegate* unmanaged[Stdcall]<void*, void*, void**, uint, void>)vtbl[9])(ctx, shader, classInstances, numClassInstances);
    }

    private static void ContextPSSetSamplers(void* ctx, uint startSlot, uint numSamplers, void** samplers)
    {
        void** vtbl = *(void***)ctx;
        ((delegate* unmanaged[Stdcall]<void*, uint, uint, void**, void>)vtbl[10])(ctx, startSlot, numSamplers, samplers);
    }

    private static void ContextVSSetShader(void* ctx, void* shader, void** classInstances, uint numClassInstances)
    {
        void** vtbl = *(void***)ctx;
        ((delegate* unmanaged[Stdcall]<void*, void*, void**, uint, void>)vtbl[11])(ctx, shader, classInstances, numClassInstances);
    }

    private static int ContextMap(void* ctx, void* resource, uint subresource, uint mapType, uint mapFlags, D3d11MappedSubresource* mapped)
    {
        void** vtbl = *(void***)ctx;
        return ((delegate* unmanaged[Stdcall]<void*, void*, uint, uint, uint, D3d11MappedSubresource*, int>)vtbl[14])(ctx, resource, subresource, mapType, mapFlags, mapped);
    }

    private static void ContextUnmap(void* ctx, void* resource, uint subresource)
    {
        void** vtbl = *(void***)ctx;
        ((delegate* unmanaged[Stdcall]<void*, void*, uint, void>)vtbl[15])(ctx, resource, subresource);
    }

    private static void ContextPSSetConstantBuffers(void* ctx, uint startSlot, uint numBuffers, void** buffers)
    {
        void** vtbl = *(void***)ctx;
        ((delegate* unmanaged[Stdcall]<void*, uint, uint, void**, void>)vtbl[16])(ctx, startSlot, numBuffers, buffers);
    }

    private static void ContextIASetInputLayout(void* ctx, void* inputLayout)
    {
        void** vtbl = *(void***)ctx;
        ((delegate* unmanaged[Stdcall]<void*, void*, void>)vtbl[17])(ctx, inputLayout);
    }

    private static void ContextDrawInstanced(void* ctx, uint vertexCountPerInstance, uint instanceCount, uint startVertexLocation, uint startInstanceLocation)
    {
        void** vtbl = *(void***)ctx;
        ((delegate* unmanaged[Stdcall]<void*, uint, uint, uint, uint, void>)vtbl[21])(ctx, vertexCountPerInstance, instanceCount, startVertexLocation, startInstanceLocation);
    }

    private static void ContextIASetPrimitiveTopology(void* ctx, uint topology)
    {
        void** vtbl = *(void***)ctx;
        ((delegate* unmanaged[Stdcall]<void*, uint, void>)vtbl[24])(ctx, topology);
    }

    private static void ContextEnd(void* ctx, void* asyncObj)
    {
        void** vtbl = *(void***)ctx;
        ((delegate* unmanaged[Stdcall]<void*, void*, void>)vtbl[28])(ctx, asyncObj);
    }

    private static int ContextGetData(void* ctx, void* asyncObj, void* data, uint dataSize, uint flags)
    {
        void** vtbl = *(void***)ctx;
        return ((delegate* unmanaged[Stdcall]<void*, void*, void*, uint, uint, int>)vtbl[29])(ctx, asyncObj, data, dataSize, flags);
    }

    private static void ContextOMSetRenderTargets(void* ctx, uint numViews, void** rtvs, void* dsv)
    {
        void** vtbl = *(void***)ctx;
        ((delegate* unmanaged[Stdcall]<void*, uint, void**, void*, void>)vtbl[33])(ctx, numViews, rtvs, dsv);
    }

    private static void ContextOMSetBlendState(void* ctx, void* blendState, float* blendFactor, uint sampleMask)
    {
        void** vtbl = *(void***)ctx;
        ((delegate* unmanaged[Stdcall]<void*, void*, float*, uint, void>)vtbl[35])(ctx, blendState, blendFactor, sampleMask);
    }

    private static void ContextOMSetDepthStencilState(void* ctx, void* depthStencilState, uint stencilRef)
    {
        void** vtbl = *(void***)ctx;
        ((delegate* unmanaged[Stdcall]<void*, void*, uint, void>)vtbl[36])(ctx, depthStencilState, stencilRef);
    }

    private static void ContextDispatch(void* ctx, uint x, uint y, uint z)
    {
        void** vtbl = *(void***)ctx;
        ((delegate* unmanaged[Stdcall]<void*, uint, uint, uint, void>)vtbl[41])(ctx, x, y, z);
    }

    private static void ContextRSSetState(void* ctx, void* rasterizerState)
    {
        void** vtbl = *(void***)ctx;
        ((delegate* unmanaged[Stdcall]<void*, void*, void>)vtbl[43])(ctx, rasterizerState);
    }

    private static void ContextRSSetViewports(void* ctx, uint numViewports, D3d11Viewport* viewports)
    {
        void** vtbl = *(void***)ctx;
        ((delegate* unmanaged[Stdcall]<void*, uint, D3d11Viewport*, void>)vtbl[44])(ctx, numViewports, viewports);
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

    private static void ContextClearRenderTargetView(void* ctx, void* rtv, float* colorRgba)
    {
        void** vtbl = *(void***)ctx;
        ((delegate* unmanaged[Stdcall]<void*, void*, float*, void>)vtbl[50])(ctx, rtv, colorRgba);
    }

    private static void ContextClearDepthStencilView(void* ctx, void* dsv, uint clearFlags, float depth, byte stencil)
    {
        void** vtbl = *(void***)ctx;
        ((delegate* unmanaged[Stdcall]<void*, void*, uint, float, byte, void>)vtbl[51])(ctx, dsv, clearFlags, depth, stencil);
    }

    private static void ContextCSSetShaderResources(void* ctx, uint startSlot, uint numViews, void** srvs)
    {
        void** vtbl = *(void***)ctx;
        ((delegate* unmanaged[Stdcall]<void*, uint, uint, void**, void>)vtbl[67])(ctx, startSlot, numViews, srvs);
    }

    private static void ContextCSSetUnorderedAccessViews(void* ctx, uint startSlot, uint numUavs, void** uavs, uint* initialCounts)
    {
        void** vtbl = *(void***)ctx;
        ((delegate* unmanaged[Stdcall]<void*, uint, uint, void**, uint*, void>)vtbl[68])(ctx, startSlot, numUavs, uavs, initialCounts);
    }

    private static void ContextCSSetShader(void* ctx, void* shader, void** classInstances, uint numClassInstances)
    {
        void** vtbl = *(void***)ctx;
        ((delegate* unmanaged[Stdcall]<void*, void*, void**, uint, void>)vtbl[69])(ctx, shader, classInstances, numClassInstances);
    }

    private static void ContextCSSetSamplers(void* ctx, uint startSlot, uint numSamplers, void** samplers)
    {
        void** vtbl = *(void***)ctx;
        ((delegate* unmanaged[Stdcall]<void*, uint, uint, void**, void>)vtbl[70])(ctx, startSlot, numSamplers, samplers);
    }

    private static void ContextCSSetConstantBuffers(void* ctx, uint startSlot, uint numBuffers, void** buffers)
    {
        void** vtbl = *(void***)ctx;
        ((delegate* unmanaged[Stdcall]<void*, uint, uint, void**, void>)vtbl[71])(ctx, startSlot, numBuffers, buffers);
    }

    private static void ContextClearState(void* ctx)
    {
        void** vtbl = *(void***)ctx;
        ((delegate* unmanaged[Stdcall]<void*, void>)vtbl[110])(ctx);
    }

    private static void ContextFlush(void* ctx)
    {
        void** vtbl = *(void***)ctx;
        ((delegate* unmanaged[Stdcall]<void*, void>)vtbl[111])(ctx);
    }

    internal static bool IsDeviceRemovedHresult(int hr)
        => hr == DxgiErrorDeviceRemoved
           || hr == DxgiErrorDeviceHung
           || hr == DxgiErrorDeviceReset
           || hr == DxgiErrorDriverInternalError;

    internal static string FormatTdrReasonCode(int hr) => hr switch
    {
        DxgiErrorDeviceRemoved => "DXGI_ERROR_DEVICE_REMOVED (0x887A0005)",
        DxgiErrorDeviceHung => "DXGI_ERROR_DEVICE_HUNG (0x887A0006)",
        DxgiErrorDeviceReset => "DXGI_ERROR_DEVICE_RESET (0x887A0007)",
        DxgiErrorDriverInternalError => "DXGI_ERROR_DRIVER_INTERNAL_ERROR (0x887A0020)",
        _ => hr != 0 ? $"TDR (0x{hr:X8})" : "TDR"
    };

    private static bool IsDeviceRemovedCode(int hr)
        => IsDeviceRemovedHresult(hr);

    private static string ReadAdapterDescription(DxgiAdapterDesc1* desc)
    {
        int len = 0;
        while (len < 128 && desc->Description[len] != '\0')
            len++;
        return new string(desc->Description, 0, len).Trim();
    }

    internal static Task<D3d11StressStatus> RunAsync(
        GpuStressTarget target,
        CancellationToken ct,
        Action<string>? onAdapterReady = null,
        Action<double>? onWindowFps = null,
        Action<int, int>? onVramUpdate = null,
        Action<double>? onWindowWorkUnitsPerSec = null,
        bool runBoostTransientCheck = false,
        CancellationToken holdIdleAfterLoadCt = default,
        Action<D3d11StressStatus>? onLoadCompleted = null)
        => Task.Factory.StartNew(() => RunCore(
                target, ct, onAdapterReady, onWindowFps, onVramUpdate, onWindowWorkUnitsPerSec,
                runBoostTransientCheck, holdIdleAfterLoadCt, onLoadCompleted),
            CancellationToken.None,
            TaskCreationOptions.LongRunning,
            TaskScheduler.Default);

    private static D3d11StressStatus RunCore(
        GpuStressTarget target,
        CancellationToken ct,
        Action<string>? onAdapterReady,
        Action<double>? onWindowFps,
        Action<int, int>? onVramUpdate,
        Action<double>? onWindowWorkUnitsPerSec,
        bool runBoostTransientCheck,
        CancellationToken holdIdleAfterLoadCt,
        Action<D3d11StressStatus>? onLoadCompleted)
    {
        void* factory = null;
        void* adapter = null;
        void* device = null;
        void* context = null;
        void* shaderBlob = null;
        void* errorBlob = null;
        void* shader = null;
        void* vsBlob = null;
        void* psBlob = null;
        void* vertexShader = null;
        void* pixelShader = null;
        void* cbuf = null;
        void* outTex = null;
        void* outTexUav = null;
        void* renderTex = null;
        void* renderRtv = null;
        void* depthTex = null;
        void* depthDsv = null;
        void* blendState = null;
        void* depthState = null;
        void* rasterState = null;
        void* srcTex = null;
        void* srcTexSrv = null;
        void* sampler = null;
        void* readbackTex = null;
        void* stagingBuf = null;
        void*[] queries = new void*[PipelineDepth];
        bool timerPeriodRaised = false;
        bool rasterPipelineActive = false;

        var chunkBuffers = new List<nint>();
        var chunkUavs = new List<nint>();
        var chunkElementMasks = new List<uint>();
        var verifyBuffers = new List<nint>();
        var verifyBankSeeds = new List<uint>();

        string adapterName = "";
        long completedDispatches = 0;
        double lastFps = 0;
        bool tdrDetected = false;
        int tdrReasonHr = 0;
        int vramAllocatedMb = 0;
        int vramErrorCount = 0;
        int actualVerifyMb = 0;
        int verifyBankWordCount = 0;
        int nextVerifyBankIdx = 0;
        ulong antiDceChecksum = 0;
        const uint verifySeed = DefaultVerifySeed;
        ThreadPriority previousPriority = Thread.CurrentThread.Priority;

        try
        {
            try { Thread.CurrentThread.Priority = ThreadPriority.Normal; } catch { }
            _ = ProcessEfficiency.OptBenchmarkWorkerThreadOutOfEfficiencyMode();

            Guid iid = IidDxgiFactory1;
            int hr = CreateDXGIFactory1(&iid, &factory);
            if (hr < 0 || factory is null)
            {
                return new D3d11StressStatus(false, false, "",
                    L.T("DXGI недоступен в текущей среде.", "DXGI is unavailable in this environment.", "当前环境不支持 DXGI。"), 0, 0);
            }

            var candidates = new List<D3d11AdapterCandidate>();
            for (uint i = 0; i < 16; i++)
            {
                void* cand = null;
                if (EnumAdapters1(factory, i, &cand) < 0 || cand is null)
                    break;
                try
                {
                    DxgiAdapterDesc1 desc;
                    if (GetDesc1(cand, &desc) >= 0)
                    {
                        string name = ReadAdapterDescription(&desc);
                        bool isSw = (desc.Flags & DxgiAdapterFlagSoftware) != 0 || desc.VendorId == VendorMicrosoft;
                        candidates.Add(new D3d11AdapterCandidate((int)i, name, desc.VendorId, (ulong)desc.DedicatedVideoMemory, isSw, (ulong)desc.SharedSystemMemory, desc.DeviceId));
                    }
                }
                finally
                {
                    ReleaseCom(ref cand);
                }
            }

            int selectedIdx = SelectAdapterIndex(candidates, target);
            if (selectedIdx < 0)
            {
                return new D3d11StressStatus(false, false, "",
                    L.T("Аппаратный адаптер Direct3D 11 не найден (возможна ВМ/CI).",
                        "No hardware Direct3D 11 adapter found (VM/CI environment).",
                        "未检测到硬件 Direct3D 11 适配器（可能为虚拟机/CI 环境）。"), 0, 0);
            }

            var chosen = candidates.First(c => c.Index == selectedIdx);
            adapterName = LaptopCheckupService.SanitizeReportText(chosen.Description);
            int dedicatedVramMb = chosen.DedicatedVideoMemoryBytes > 0
                ? (int)Math.Round(chosen.DedicatedVideoMemoryBytes / (1024.0 * 1024.0), MidpointRounding.AwayFromZero)
                : 0;
            int sharedVramMb = chosen.SharedSystemMemoryBytes > 0
                ? (int)Math.Round(chosen.SharedSystemMemoryBytes / (1024.0 * 1024.0), MidpointRounding.AwayFromZero)
                : 0;
            if (EnumAdapters1(factory, (uint)selectedIdx, &adapter) < 0 || adapter is null)
            {
                return new D3d11StressStatus(false, false, adapterName,
                    L.T("Не удалось открыть выбранный GPU-адаптер.", "Failed to open selected GPU adapter.", "无法打开选中的 GPU 适配器。"), 0, 0);
            }

            int featureLevel = D3dFeatureLevel11_0;
            int outLevel = 0;
            hr = D3D11CreateDevice(adapter, D3dDriverTypeUnknown, IntPtr.Zero, 0, &featureLevel, 1, D3d11SdkVersion, &device, &outLevel, &context);
            if (hr < 0 || device is null || context is null)
            {
                bool devLost = IsDeviceRemovedHresult(hr);
                return new D3d11StressStatus(false, devLost, adapterName,
                    L.T($"Direct3D 11 недоступен (0x{hr:X8}).", $"Direct3D 11 unavailable (0x{hr:X8}).", $"Direct3D 11 不可用 (0x{hr:X8})。"),
                    0, 0, TdrReason: devLost ? FormatTdrReasonCode(hr) : null);
            }

            fixed (byte* srcPtr = ComputeShaderHlsl)
            {
                hr = D3DCompile(srcPtr, (nuint)ComputeShaderHlsl.Length, "MagicTrayStress.hlsl", null, null, "CSMain", "cs_5_0", 0, 0, &shaderBlob, &errorBlob);
            }
            if (hr < 0 || shaderBlob is null)
            {
                return new D3d11StressStatus(false, false, adapterName,
                    L.T("Не удалось скомпилировать вычислительный шейдер D3D11.", "Failed to compile D3D11 compute shader.", "无法编译 D3D11 计算着色器。"), 0, 0);
            }

            hr = CreateComputeShader(device, GetBufferPointer(shaderBlob), GetBufferSize(shaderBlob), null, &shader);
            if (hr < 0 || shader is null)
            {
                return new D3d11StressStatus(false, false, adapterName,
                    L.T("Не удалось создать шейдер Direct3D 11.", "Failed to create Direct3D 11 shader.", "无法创建 Direct3D 11 着色器。"), 0, 0);
            }

            var cbufDesc = new D3d11BufferDesc
            {
                ByteWidth = (uint)Marshal.SizeOf<StressParams>(),
                Usage = D3d11UsageDefault,
                BindFlags = D3d11BindConstantBuffer
            };
            hr = CreateBuffer(device, &cbufDesc, null, &cbuf);
            if (hr < 0 || cbuf is null)
            {
                return new D3d11StressStatus(false, false, adapterName,
                    L.T("Не удалось создать буфер параметров D3D11.", "Failed to create D3D11 constant buffer.", "无法创建 D3D11 常量缓冲区。"), 0, 0);
            }

            // Fixed 2560x1440 offscreen output texture (independent of monitor resolution and DPI).
            var outTexDesc = new D3d11Texture2DDesc
            {
                Width = FixedRenderWidth,
                Height = FixedRenderHeight,
                MipLevels = 1,
                ArraySize = 1,
                Format = DxgiFormatR8G8B8A8Unorm,
                SampleCount = 1,
                SampleQuality = 0,
                Usage = D3d11UsageDefault,
                BindFlags = D3d11BindUnorderedAccess | D3d11BindShaderResource,
                CPUAccessFlags = 0,
                MiscFlags = 0
            };
            hr = CreateTexture2D(device, &outTexDesc, null, &outTex);
            if (hr < 0 || outTex is null)
            {
                return new D3d11StressStatus(false, false, adapterName,
                    L.T("Не удалось создать буфер кадра 2560×1440 D3D11.", "Failed to create 2560×1440 D3D11 output texture.", "无法创建 2560×1440 D3D11 输出纹理。"), 0, 0);
            }

            hr = CreateUnorderedAccessView(device, outTex, null, &outTexUav);
            if (hr < 0 || outTexUav is null)
            {
                return new D3d11StressStatus(false, false, adapterName,
                    L.T("Не удалось создать UAV для буфера кадра.", "Failed to create output texture UAV.", "无法创建输出纹理 UAV。"), 0, 0);
            }

            // Procedural 512x512 RGBA8 source texture for bilinear TMU sampling load.
            byte[] texPixels = BuildProceduralTextureRgba8(FixedTextureSize, FixedTextureSize);
            var srcTexDesc = new D3d11Texture2DDesc
            {
                Width = FixedTextureSize,
                Height = FixedTextureSize,
                MipLevels = 1,
                ArraySize = 1,
                Format = DxgiFormatR8G8B8A8Unorm,
                SampleCount = 1,
                SampleQuality = 0,
                Usage = D3d11UsageDefault,
                BindFlags = D3d11BindShaderResource,
                CPUAccessFlags = 0,
                MiscFlags = 0
            };
            fixed (byte* pTex = texPixels)
            {
                var texInit = new D3d11SubresourceData
                {
                    pSysMem = pTex,
                    SysMemPitch = FixedTextureSize * 4u,
                    SysMemSlicePitch = FixedTextureSize * FixedTextureSize * 4u
                };
                hr = CreateTexture2D(device, &srcTexDesc, &texInit, &srcTex);
            }
            if (hr < 0 || srcTex is null)
            {
                return new D3d11StressStatus(false, false, adapterName,
                    L.T("Не удалось создать текстуру для TMU-теста D3D11.", "Failed to create D3D11 sampling texture.", "无法创建 D3D11 采样纹理。"), 0, 0);
            }

            hr = CreateShaderResourceView(device, srcTex, null, &srcTexSrv);
            if (hr < 0 || srcTexSrv is null)
            {
                return new D3d11StressStatus(false, false, adapterName,
                    L.T("Не удалось создать SRV для текстуры D3D11.", "Failed to create D3D11 texture SRV.", "无法创建 D3D11 纹理 SRV。"), 0, 0);
            }

            var sampDesc = new D3d11SamplerDesc
            {
                Filter = D3d11FilterMinMagMipLinear,
                AddressU = D3d11TextureAddressWrap,
                AddressV = D3d11TextureAddressWrap,
                AddressW = D3d11TextureAddressWrap,
                MipLODBias = 0f,
                MaxAnisotropy = 1,
                ComparisonFunc = D3d11ComparisonNever,
                MinLOD = 0f,
                MaxLOD = 0f
            };
            hr = CreateSamplerState(device, &sampDesc, &sampler);
            if (hr < 0 || sampler is null)
            {
                return new D3d11StressStatus(false, false, adapterName,
                    L.T("Не удалось создать сэмплер D3D11.", "Failed to create D3D11 sampler state.", "无法创建 D3D11 采样器。"), 0, 0);
            }

            // Tiny 16x16 staging tile for Anti-DCE output texture readback.
            var rbDesc = new D3d11Texture2DDesc
            {
                Width = ReadbackTileSize,
                Height = ReadbackTileSize,
                MipLevels = 1,
                ArraySize = 1,
                Format = DxgiFormatR8G8B8A8Unorm,
                SampleCount = 1,
                SampleQuality = 0,
                Usage = D3d11UsageStaging,
                BindFlags = 0,
                CPUAccessFlags = D3d11CpuAccessRead,
                MiscFlags = 0
            };
            hr = CreateTexture2D(device, &rbDesc, null, &readbackTex);
            if (hr < 0 || readbackTex is null)
                ReleaseCom(ref readbackTex);

            // Standard FL11.0 3D rasterization pipeline (VS + PS + Depth + Alpha-Blend + ROP) at fixed 2560x1440.
            // Supported across Intel (UHD/Iris/Arc), AMD (GCN/Vega/RDNA), and NVIDIA dGPU/iGPU without external assets.
            {
                void* vsErr = null;
                void* psErr = null;
                int vsHr;
                int psHr;
                fixed (byte* rPtr = RasterShaderHlsl)
                {
                    vsHr = D3DCompile(rPtr, (nuint)RasterShaderHlsl.Length, "MagicTrayRaster.hlsl", null, null, "VSMain", "vs_5_0", 0, 0, &vsBlob, &vsErr);
                    psHr = D3DCompile(rPtr, (nuint)RasterShaderHlsl.Length, "MagicTrayRaster.hlsl", null, null, "PSMain", "ps_5_0", 0, 0, &psBlob, &psErr);
                }
                ReleaseCom(ref vsErr);
                ReleaseCom(ref psErr);

                if (vsHr >= 0 && psHr >= 0 && vsBlob is not null && psBlob is not null)
                {
                    int cVs = CreateVertexShader(device, GetBufferPointer(vsBlob), GetBufferSize(vsBlob), null, &vertexShader);
                    int cPs = CreatePixelShader(device, GetBufferPointer(psBlob), GetBufferSize(psBlob), null, &pixelShader);

                    var rtTexDesc = new D3d11Texture2DDesc
                    {
                        Width = FixedRenderWidth,
                        Height = FixedRenderHeight,
                        MipLevels = 1,
                        ArraySize = 1,
                        Format = DxgiFormatR8G8B8A8Unorm,
                        SampleCount = 1,
                        SampleQuality = 0,
                        Usage = D3d11UsageDefault,
                        BindFlags = D3d11BindRenderTarget | D3d11BindShaderResource,
                        CPUAccessFlags = 0,
                        MiscFlags = 0
                    };
                    int cRtTex = CreateTexture2D(device, &rtTexDesc, null, &renderTex);
                    int cRtv = cRtTex >= 0 && renderTex is not null ? CreateRenderTargetView(device, renderTex, null, &renderRtv) : -1;

                    var dsTexDesc = new D3d11Texture2DDesc
                    {
                        Width = FixedRenderWidth,
                        Height = FixedRenderHeight,
                        MipLevels = 1,
                        ArraySize = 1,
                        Format = DxgiFormatD24UnormS8Uint,
                        SampleCount = 1,
                        SampleQuality = 0,
                        Usage = D3d11UsageDefault,
                        BindFlags = D3d11BindDepthStencil,
                        CPUAccessFlags = 0,
                        MiscFlags = 0
                    };
                    int cDsTex = CreateTexture2D(device, &dsTexDesc, null, &depthTex);
                    int cDsv = cDsTex >= 0 && depthTex is not null ? CreateDepthStencilView(device, depthTex, null, &depthDsv) : -1;

                    var bDesc = new D3d11BlendDesc
                    {
                        AlphaToCoverageEnable = 0,
                        IndependentBlendEnable = 0,
                        RenderTarget0 = new D3d11RenderTargetBlendDesc
                        {
                            BlendEnable = 1,
                            SrcBlend = D3d11BlendSrcAlpha,
                            DestBlend = D3d11BlendInvSrcAlpha,
                            BlendOp = D3d11BlendOpAdd,
                            SrcBlendAlpha = D3d11BlendOne,
                            DestBlendAlpha = D3d11BlendInvSrcAlpha,
                            BlendOpAlpha = D3d11BlendOpAdd,
                            RenderTargetWriteMask = 0x0F
                        }
                    };
                    int cBlend = CreateBlendState(device, &bDesc, &blendState);

                    var dsOp = new D3d11DepthStencilOpDesc
                    {
                        StencilFailOp = D3d11StencilOpKeep,
                        StencilDepthFailOp = D3d11StencilOpKeep,
                        StencilPassOp = D3d11StencilOpKeep,
                        StencilFunc = D3d11ComparisonAlways
                    };
                    var dsStateDesc = new D3d11DepthStencilDesc
                    {
                        DepthEnable = 1,
                        DepthWriteMask = D3d11DepthWriteMaskAll,
                        DepthFunc = D3d11ComparisonLessEqual,
                        StencilEnable = 0,
                        StencilReadMask = 0xFF,
                        StencilWriteMask = 0xFF,
                        FrontFace = dsOp,
                        BackFace = dsOp
                    };
                    int cDsState = CreateDepthStencilState(device, &dsStateDesc, &depthState);

                    var rsDesc = new D3d11RasterizerDesc
                    {
                        FillMode = D3d11FillSolid,
                        CullMode = D3d11CullNone,
                        FrontCounterClockwise = 0,
                        DepthBias = 0,
                        DepthBiasClamp = 0f,
                        SlopeScaledDepthBias = 0f,
                        DepthClipEnable = 1,
                        ScissorEnable = 0,
                        MultisampleEnable = 0,
                        AntialiasedLineEnable = 0
                    };
                    int cRs = CreateRasterizerState(device, &rsDesc, &rasterState);

                    if (cVs >= 0 && cPs >= 0 && cRtv >= 0 && cDsv >= 0 && cBlend >= 0 && cDsState >= 0 && cRs >= 0
                        && vertexShader is not null && pixelShader is not null && renderRtv is not null
                        && depthDsv is not null && blendState is not null && depthState is not null && rasterState is not null)
                    {
                        rasterPipelineActive = true;
                    }
                    else
                    {
                        ReleaseCom(ref rasterState);
                        ReleaseCom(ref depthState);
                        ReleaseCom(ref blendState);
                        ReleaseCom(ref depthDsv);
                        ReleaseCom(ref depthTex);
                        ReleaseCom(ref renderRtv);
                        ReleaseCom(ref renderTex);
                        ReleaseCom(ref pixelShader);
                        ReleaseCom(ref vertexShader);
                    }
                }
                ReleaseCom(ref psBlob);
                ReleaseCom(ref vsBlob);
            }

            timerPeriodRaised = timeBeginPeriod(1) == 0;

            var qDesc = new D3d11QueryDesc { Query = D3d11QueryEvent, MiscFlags = 0 };
            for (int qi = 0; qi < PipelineDepth; qi++)
            {
                void* qp = null;
                hr = CreateQuery(device, &qDesc, &qp);
                if (hr < 0 || qp is null)
                {
                    ReleaseCom(ref qp);
                    return new D3d11StressStatus(false, false, adapterName,
                        L.T("Не удалось создать запрос синхронизации GPU.", "Failed to create GPU event query.", "无法创建 GPU 同步查询。"), 0, 0);
                }
                queries[qi] = qp;
            }

            ulong availRamBytes = QueryAvailableSystemRamBytes();
            var plan = CalculateSafeVramPlan(target, chosen.DedicatedVideoMemoryBytes, availRamBytes);
            var verifyPlan = CalculateDistributedVramVerifyPlan(plan.TargetTotalMb, plan.VerifyBufferMb);

            // Allocate ONE reusable CPU staging buffer (16 MB or 8 MB) for fast round-robin bank verification (~2-4 ms PCIe).
            int verifyBankSizeMb = 0;
            uint verifyBankBytes = 0;
            uint[]? bankInitPattern = null;
            int[] bankSizeCandidates = verifyPlan.BankSizeMb >= 16 ? [16, 8] : [8];
            foreach (int tryBankMb in bankSizeCandidates)
            {
                uint candidateBytes = (uint)tryBankMb * 1024u * 1024u;
                var sDesc = new D3d11BufferDesc
                {
                    ByteWidth = candidateBytes,
                    Usage = D3d11UsageStaging,
                    BindFlags = 0,
                    CPUAccessFlags = D3d11CpuAccessRead,
                    MiscFlags = 0,
                    StructureByteStride = 0
                };
                int sHr = CreateBuffer(device, &sDesc, null, &stagingBuf);
                if (sHr >= 0 && stagingBuf is not null)
                {
                    try
                    {
                        int words = (int)(candidateBytes / sizeof(uint));
                        bankInitPattern = new uint[words];
                        verifyBankSizeMb = tryBankMb;
                        verifyBankBytes = candidateBytes;
                        verifyBankWordCount = words;
                        break;
                    }
                    catch (OutOfMemoryException)
                    {
                        ReleaseCom(ref stagingBuf);
                        bankInitPattern = null;
                    }
                }
                else
                {
                    ReleaseCom(ref stagingBuf);
                }
            }

            static bool TryAllocateVerifyBank(
                void* pDevice,
                void* pStagingBuf,
                uint[]? initPattern,
                uint bankBytes,
                int bankSizeMb,
                int maxBankCount,
                uint baseSeed,
                List<nint> banks,
                List<uint> seeds,
                ref int totalVerifyMb)
            {
                if (pStagingBuf is null || initPattern is null || bankBytes == 0 || banks.Count >= maxBankCount)
                    return false;

                int bankIdx = banks.Count;
                uint bankSeed = ComputeVerifyBankSeed(baseSeed, bankIdx);
                FillVramPattern(initPattern, bankSeed);
                void* vPtr = null;
                fixed (uint* pInit = initPattern)
                {
                    var initData = new D3d11SubresourceData
                    {
                        pSysMem = pInit,
                        SysMemPitch = bankBytes,
                        SysMemSlicePitch = bankBytes
                    };
                    var vDesc = new D3d11BufferDesc
                    {
                        ByteWidth = bankBytes,
                        Usage = D3d11UsageDefault,
                        BindFlags = D3d11BindShaderResource,
                        CPUAccessFlags = 0,
                        MiscFlags = 0,
                        StructureByteStride = 0
                    };
                    int vHr = CreateBuffer(pDevice, &vDesc, &initData, &vPtr);
                    if (vHr < 0 || vPtr is null)
                    {
                        ReleaseCom(ref vPtr);
                        return false;
                    }
                }

                banks.Add((nint)vPtr);
                seeds.Add(bankSeed);
                totalVerifyMb += bankSizeMb;
                return true;
            }

            // Interleave verification banks evenly across the full VRAM stress pool so banks span different memory channels/chips.
            int plannedVerifyTotalMb = verifyBankSizeMb > 0 ? verifyPlan.BankCount * verifyBankSizeMb : 0;
            int poolTargetMb = Math.Max(64, plan.TargetTotalMb - plannedVerifyTotalMb);
            int maxChunkMb = plan.ChunkSizeMb;
            int allocatedPoolMb = 0;
            int bankStrideMb = verifyPlan.BankCount > 1 ? Math.Max(1, poolTargetMb / verifyPlan.BankCount) : poolTargetMb;
            ReadOnlySpan<int> pow2Chunks = [128, 64, 32, 16];

            // Place Bank 0 at the low end of the VRAM pool.
            TryAllocateVerifyBank(device, stagingBuf, bankInitPattern, verifyBankBytes, verifyBankSizeMb, verifyPlan.BankCount, verifySeed, verifyBuffers, verifyBankSeeds, ref actualVerifyMb);

            while (allocatedPoolMb < poolTargetMb && !ct.IsCancellationRequested)
            {
                int remainingMb = poolTargetMb - allocatedPoolMb;
                int limitMb = Math.Min(maxChunkMb, remainingMb);
                int tryMb = 0;
                foreach (int c in pow2Chunks)
                {
                    if (c <= limitMb)
                    {
                        tryMb = c;
                        break;
                    }
                }
                if (tryMb == 0)
                    break;

                uint byteWidth = (uint)tryMb * 1024u * 1024u;
                uint numElements = byteWidth / ElementStride;
                void* bufPtr = null;
                void* uavPtr = null;
                var outDesc = new D3d11BufferDesc
                {
                    ByteWidth = byteWidth,
                    Usage = D3d11UsageDefault,
                    BindFlags = D3d11BindUnorderedAccess,
                    MiscFlags = D3d11ResourceMiscBufferStructured,
                    StructureByteStride = ElementStride
                };
                int bHr = CreateBuffer(device, &outDesc, null, &bufPtr);
                if (bHr >= 0 && bufPtr is not null)
                {
                    var uavDesc = new D3d11UnorderedAccessViewDesc
                    {
                        Format = DxgiFormatUnknown,
                        ViewDimension = D3d11UavDimensionBuffer,
                        Buffer = new D3d11UavBufferDesc { FirstElement = 0, NumElements = numElements, Flags = 0 }
                    };
                    int uHr = CreateUnorderedAccessView(device, bufPtr, &uavDesc, &uavPtr);
                    if (uHr >= 0 && uavPtr is not null)
                    {
                        chunkBuffers.Add((nint)bufPtr);
                        chunkUavs.Add((nint)uavPtr);
                        chunkElementMasks.Add(numElements - 1u);
                        allocatedPoolMb += tryMb;

                        // Interleave next verification bank once we cross its target offset in the pool.
                        while (verifyBuffers.Count < verifyPlan.BankCount
                            && allocatedPoolMb >= verifyBuffers.Count * bankStrideMb)
                        {
                            if (!TryAllocateVerifyBank(device, stagingBuf, bankInitPattern, verifyBankBytes, verifyBankSizeMb, verifyPlan.BankCount, verifySeed, verifyBuffers, verifyBankSeeds, ref actualVerifyMb))
                                break;
                        }
                        continue;
                    }
                }

                ReleaseCom(ref uavPtr);
                ReleaseCom(ref bufPtr);

                if (tryMb > 64)
                    maxChunkMb = 64;
                else if (tryMb > 32)
                    maxChunkMb = 32;
                else if (tryMb > 16)
                    maxChunkMb = 16;
                else
                    break;
            }

            // Place any remaining bank(s) at the high end of the VRAM pool.
            while (verifyBuffers.Count < verifyPlan.BankCount && !ct.IsCancellationRequested)
            {
                if (!TryAllocateVerifyBank(device, stagingBuf, bankInitPattern, verifyBankBytes, verifyBankSizeMb, verifyPlan.BankCount, verifySeed, verifyBuffers, verifyBankSeeds, ref actualVerifyMb))
                    break;
            }
            bankInitPattern = null;

            // Tiny 1 MB fallback if driver refused all large chunks.
            if (chunkBuffers.Count == 0)
            {
                void* fallbackBuf = null;
                void* fallbackUav = null;
                var fbDesc = new D3d11BufferDesc
                {
                    ByteWidth = ElementCountFallback * ElementStride,
                    Usage = D3d11UsageDefault,
                    BindFlags = D3d11BindUnorderedAccess,
                    MiscFlags = D3d11ResourceMiscBufferStructured,
                    StructureByteStride = ElementStride
                };
                hr = CreateBuffer(device, &fbDesc, null, &fallbackBuf);
                if (hr < 0 || fallbackBuf is null)
                {
                    ReleaseCom(ref fallbackBuf);
                    return new D3d11StressStatus(false, false, adapterName,
                        L.T("Не удалось выделить оффскрин-буфер GPU.", "Failed to allocate GPU offscreen buffer.", "无法分配 GPU 离屏缓冲区。"), 0, 0);
                }

                var fbUavDesc = new D3d11UnorderedAccessViewDesc
                {
                    Format = DxgiFormatUnknown,
                    ViewDimension = D3d11UavDimensionBuffer,
                    Buffer = new D3d11UavBufferDesc { FirstElement = 0, NumElements = ElementCountFallback, Flags = 0 }
                };
                hr = CreateUnorderedAccessView(device, fallbackBuf, &fbUavDesc, &fallbackUav);
                if (hr < 0 || fallbackUav is null)
                {
                    ReleaseCom(ref fallbackUav);
                    ReleaseCom(ref fallbackBuf);
                    return new D3d11StressStatus(false, false, adapterName,
                        L.T("Не удалось создать представление UAV.", "Failed to create UAV view.", "无法创建 UAV 视图。"), 0, 0);
                }

                chunkBuffers.Add((nint)fallbackBuf);
                chunkUavs.Add((nint)fallbackUav);
                chunkElementMasks.Add(ElementCountFallback - 1u);
                allocatedPoolMb = 1;
            }

            vramAllocatedMb = allocatedPoolMb + actualVerifyMb;
            onVramUpdate?.Invoke(vramAllocatedMb, 0);

            void* cbufPtr = cbuf;
            void* srvPtr = srcTexSrv;
            void* sampPtr = sampler;
            ContextCSSetShader(context, shader, null, 0);
            ContextCSSetConstantBuffers(context, 0, 1, &cbufPtr);
            ContextCSSetShaderResources(context, 0, 1, &srvPtr);
            ContextCSSetSamplers(context, 0, 1, &sampPtr);

            if (rasterPipelineActive)
            {
                void* rtvPtr = renderRtv;
                var vp = new D3d11Viewport
                {
                    TopLeftX = 0f,
                    TopLeftY = 0f,
                    Width = FixedRenderWidth,
                    Height = FixedRenderHeight,
                    MinDepth = 0f,
                    MaxDepth = 1f
                };
                ContextIASetInputLayout(context, null);
                ContextIASetPrimitiveTopology(context, D3d11PrimitiveTopologyTriangleList);
                ContextVSSetShader(context, vertexShader, null, 0);
                ContextVSSetConstantBuffers(context, 0, 1, &cbufPtr);
                ContextPSSetShader(context, pixelShader, null, 0);
                ContextPSSetConstantBuffers(context, 0, 1, &cbufPtr);
                ContextPSSetShaderResources(context, 0, 1, &srvPtr);
                ContextPSSetSamplers(context, 0, 1, &sampPtr);
                ContextRSSetState(context, rasterState);
                ContextRSSetViewports(context, 1, &vp);
                ContextOMSetRenderTargets(context, 1, &rtvPtr, depthDsv);
                ContextOMSetBlendState(context, blendState, null, 0xFFFFFFFFu);
                ContextOMSetDepthStencilState(context, depthState, 0);
            }

            onAdapterReady?.Invoke(adapterName);

            var workload = GetUnifiedDispatchWorkload(target);
            uint memSteps = workload.MemSteps;
            uint texSteps = workload.TexSteps;
            uint aluLoops = DefaultAluLoops;
            uint seed = 1u;
            uint* initCounts = stackalloc uint[2];
            initCounts[0] = 0;
            initCounts[1] = 0;
            void** uavPair = stackalloc void*[2];
            float* clearColor = stackalloc float[4];
            clearColor[0] = 0.04f;
            clearColor[1] = 0.06f;
            clearColor[2] = 0.09f;
            clearColor[3] = 1.0f;
            int windowCount = 0;
            long windowWorkUnits = 0;
            long completedWorkUnits = 0;
            double totalVerifySec = 0.0;
            double windowVerifySec = 0.0;
            bool verifiedAtLeastOnce = false;
            var totalSw = System.Diagnostics.Stopwatch.StartNew();
            var windowSw = System.Diagnostics.Stopwatch.StartNew();
            var verifySw = System.Diagnostics.Stopwatch.StartNew();
            var verifyPassSw = new System.Diagnostics.Stopwatch();
            var waitSw = new System.Diagnostics.Stopwatch();
            long[] slotWorkUnits = new long[PipelineDepth];
            int head = 0;
            int tail = 0;
            int inFlight = 0;
            long dispatchedTotal = 0;
            long prevCompletionTicks = 0;
            double emaDispatchMs = 0.0;

            static void RunVramAndAntiDceVerifyPass(
                void* pDevice,
                void* pContext,
                void* pVerifyBuf,
                void* pStagingBuf,
                void* pOutTex,
                void* pRenderTex,
                void* pReadbackTex,
                int wordCount,
                uint seedVal,
                uint frameSeed,
                int allocMb,
                ref int errCount,
                ref ulong checksum,
                ref bool tdrFlag,
                ref int tdrHr,
                Action<int, int>? vramCb)
            {
                if (tdrFlag)
                    return;

                if (pVerifyBuf is not null && pStagingBuf is not null && wordCount > 0)
                {
                    ContextCopyResource(pContext, pStagingBuf, pVerifyBuf);
                    D3d11MappedSubresource mapped;
                    int mapHr = ContextMap(pContext, pStagingBuf, 0, D3d11MapRead, 0, &mapped);
                    if (mapHr >= 0 && mapped.pData is not null)
                    {
                        try
                        {
                            var actualSpan = new ReadOnlySpan<uint>(mapped.pData, wordCount);
                            int errs = CountVramPatternErrors(actualSpan, seedVal);
                            if (errs > 0)
                            {
                                errCount = Math.Min(MaxVramErrorCount, errCount + errs);
                                vramCb?.Invoke(allocMb, errCount);
                            }
                        }
                        finally
                        {
                            ContextUnmap(pContext, pStagingBuf, 0);
                        }
                    }
                    else
                    {
                        int devReason = GetDeviceRemovedReason(pDevice);
                        if (IsDeviceRemovedCode(mapHr) || devReason != 0)
                        {
                            tdrHr = devReason != 0 ? devReason : mapHr;
                            tdrFlag = true;
                            return;
                        }
                    }
                }

                // Anti-DCE readback of a sliding 16x16 tile from both compute output and 3D raster render target.
                void*[] antiDceSources = pRenderTex is not null ? [pOutTex, pRenderTex] : [pOutTex];
                for (int srcIdx = 0; srcIdx < antiDceSources.Length && !tdrFlag; srcIdx++)
                {
                    void* srcTexObj = antiDceSources[srcIdx];
                    if (srcTexObj is null || pReadbackTex is null)
                        continue;

                    uint boxX = ((frameSeed + (uint)srcIdx * 17u) * 131u) % (FixedRenderWidth - ReadbackTileSize);
                    uint boxY = ((frameSeed + (uint)srcIdx * 29u) * 73u) % (FixedRenderHeight - ReadbackTileSize);
                    var box = new D3d11Box
                    {
                        Left = boxX,
                        Top = boxY,
                        Front = 0,
                        Right = boxX + ReadbackTileSize,
                        Bottom = boxY + ReadbackTileSize,
                        Back = 1
                    };
                    ContextCopySubresourceRegion(pContext, pReadbackTex, 0, 0, 0, 0, srcTexObj, 0, &box);
                    D3d11MappedSubresource mapped;
                    int mapHr = ContextMap(pContext, pReadbackTex, 0, D3d11MapRead, 0, &mapped);
                    if (mapHr >= 0 && mapped.pData is not null)
                    {
                        try
                        {
                            ulong h = checksum ^ 14695981039346656037UL;
                            byte* basePtr = (byte*)mapped.pData;
                            for (int row = 0; row < ReadbackTileSize; row++)
                            {
                                byte* rowPtr = basePtr + row * (int)mapped.RowPitch;
                                for (int col = 0; col < ReadbackTileSize * 4; col++)
                                {
                                    h ^= rowPtr[col];
                                    h *= 1099511628211UL;
                                }
                            }
                            checksum = h == 0 ? 1UL : h;
                            Volatile.Write(ref _gpuAntiDceSink, checksum);
                        }
                        finally
                        {
                            ContextUnmap(pContext, pReadbackTex, 0);
                        }
                    }
                    else
                    {
                        int devReason = GetDeviceRemovedReason(pDevice);
                        if (IsDeviceRemovedCode(mapHr) || devReason != 0)
                        {
                            tdrHr = devReason != 0 ? devReason : mapHr;
                            tdrFlag = true;
                        }
                    }
                }
            }

            // Keep a ring of PipelineDepth in-flight 2560x1440 steps (Compute + 3D Raster) so the GPU never drains idle,
            // while rotating VRAM chunks across steps so total chunk count never distorts GpuScore.
            static void EnqueueNextDispatch(
                void* pContext,
                void* pCbuf,
                void* pOutTexUav,
                void* pRenderRtv,
                void* pDepthDsv,
                float* pClearColor,
                bool useRaster,
                void** pUavPair,
                uint* pInitCounts,
                List<nint> uavs,
                List<uint> masks,
                void*[] qRing,
                long[] qWork,
                GpuDispatchWorkload wl,
                uint memStepsVal,
                uint texStepsVal,
                uint curAluLoops,
                ref uint seedVal,
                ref int tailIdx,
                ref int inFlightCount,
                ref long totalQueued)
            {
                int chunkIdx = (int)(totalQueued % uavs.Count);
                uint rasterInst = ComputeRasterInstanceCount(curAluLoops);
                pUavPair[0] = pOutTexUav;
                pUavPair[1] = (void*)uavs[chunkIdx];
                var p = new StressParams
                {
                    Seed = seedVal++,
                    AluLoops = curAluLoops,
                    ElementMask = masks[chunkIdx],
                    MemSteps = memStepsVal,
                    ScaleA = 1.07f + (seedVal & 7) * 0.01f,
                    ScaleB = 0.93f + (seedVal & 3) * 0.01f,
                    ChunkSalt = (uint)(chunkIdx + 1),
                    GroupYOffset = 0u,
                    RenderWidth = FixedRenderWidth,
                    RenderHeight = FixedRenderHeight,
                    TexSteps = texStepsVal,
                    RasterInstances = rasterInst
                };
                ContextCSSetUnorderedAccessViews(pContext, 0, 2, pUavPair, pInitCounts);
                ContextUpdateSubresource(pContext, pCbuf, 0, null, &p, 0, 0);
                ContextDispatch(pContext, TotalGroupsX, TotalGroupsY, 1);
                if (useRaster && pRenderRtv is not null && pDepthDsv is not null)
                {
                    ContextClearRenderTargetView(pContext, pRenderRtv, pClearColor);
                    ContextClearDepthStencilView(pContext, pDepthDsv, D3d11ClearDepth, 1.0f, 0);
                    ContextDrawInstanced(pContext, 6u, rasterInst, 0u, 0u);
                }
                ContextEnd(pContext, qRing[tailIdx]);
                ContextFlush(pContext);
                qWork[tailIdx] = ComputeDispatchWorkUnits(curAluLoops, wl);
                tailIdx = (tailIdx + 1) % PipelineDepth;
                inFlightCount++;
                totalQueued++;
            }

            // Optional brief P-state / boost transient bursts at the very start of warmup (before scoring starts).
            // Exercises sudden idle <-> 100% voltage/clock transitions to catch unstable OC/undervolt without polluting score windows.
            if (runBoostTransientCheck && !ct.IsCancellationRequested)
            {
                var burstSw = new System.Diagnostics.Stopwatch();
                for (int burst = 0; burst < BoostTransientBurstCount && !tdrDetected && !ct.IsCancellationRequested; burst++)
                {
                    burstSw.Restart();
                    while (burstSw.ElapsedMilliseconds < BoostTransientActiveMs && !tdrDetected && !ct.IsCancellationRequested)
                    {
                        while (inFlight < PipelineDepth && !ct.IsCancellationRequested)
                        {
                            EnqueueNextDispatch(
                                context, cbuf, outTexUav, renderRtv, depthDsv, clearColor, rasterPipelineActive,
                                uavPair, initCounts, chunkUavs, chunkElementMasks, queries, slotWorkUnits,
                                workload, memSteps, texSteps, aluLoops,
                                ref seed, ref tail, ref inFlight, ref dispatchedTotal);
                        }
                        if (inFlight == 0 || ct.IsCancellationRequested)
                            break;

                        waitSw.Restart();
                        uint qDone = 0;
                        while (!ct.IsCancellationRequested)
                        {
                            int qHr = ContextGetData(context, queries[head], &qDone, sizeof(uint), 0);
                            if (qHr == 0)
                                break;
                            if (qHr == SFalse)
                            {
                                if (waitSw.ElapsedMilliseconds > 1800)
                                {
                                    int reason = GetDeviceRemovedReason(device);
                                    if (reason != 0)
                                    {
                                        tdrReasonHr = reason;
                                        tdrDetected = true;
                                        break;
                                    }
                                }
                                if (waitSw.ElapsedMilliseconds >= QueryStallTimeoutMs)
                                {
                                    tdrReasonHr = DxgiErrorDeviceHung;
                                    tdrDetected = true;
                                    break;
                                }
                                Thread.Sleep(1);
                                continue;
                            }
                            int qDevReason = GetDeviceRemovedReason(device);
                            if (IsDeviceRemovedCode(qHr) || qDevReason != 0)
                            {
                                tdrReasonHr = qDevReason != 0 ? qDevReason : qHr;
                                tdrDetected = true;
                                break;
                            }
                            break;
                        }
                        if (tdrDetected || ct.IsCancellationRequested)
                            break;

                        head = (head + 1) % PipelineDepth;
                        inFlight--;
                    }

                    // Drain remaining in-flight steps so GPU actually drops load before the next burst.
                    while (inFlight > 0 && !tdrDetected && !ct.IsCancellationRequested)
                    {
                        waitSw.Restart();
                        uint qDone = 0;
                        while (!ct.IsCancellationRequested)
                        {
                            int qHr = ContextGetData(context, queries[head], &qDone, sizeof(uint), 0);
                            if (qHr == 0)
                                break;
                            if (qHr == SFalse)
                            {
                                if (waitSw.ElapsedMilliseconds >= QueryStallTimeoutMs)
                                {
                                    tdrReasonHr = DxgiErrorDeviceHung;
                                    tdrDetected = true;
                                    break;
                                }
                                Thread.Sleep(1);
                                continue;
                            }
                            int qDevReason = GetDeviceRemovedReason(device);
                            if (IsDeviceRemovedCode(qHr) || qDevReason != 0)
                            {
                                tdrReasonHr = qDevReason != 0 ? qDevReason : qHr;
                                tdrDetected = true;
                                break;
                            }
                            break;
                        }
                        head = (head + 1) % PipelineDepth;
                        inFlight--;
                    }

                    if (tdrDetected || ct.IsCancellationRequested)
                        break;

                    int devReasonAfterBurst = GetDeviceRemovedReason(device);
                    if (devReasonAfterBurst != 0)
                    {
                        tdrReasonHr = devReasonAfterBurst;
                        tdrDetected = true;
                        break;
                    }

                    // Short idle trough to trigger P-state / boost downclock before next sharp load ramp.
                    int slept = 0;
                    while (slept < BoostTransientIdleMs && !ct.IsCancellationRequested)
                    {
                        int step = Math.Min(20, BoostTransientIdleMs - slept);
                        Thread.Sleep(step);
                        slept += step;
                    }
                }

                // Reset all counters and timers cleanly before continuous warmup + measure.
                head = 0;
                tail = 0;
                inFlight = 0;
                dispatchedTotal = 0;
                completedDispatches = 0;
                completedWorkUnits = 0;
                windowCount = 0;
                windowWorkUnits = 0;
                totalVerifySec = 0.0;
                windowVerifySec = 0.0;
                prevCompletionTicks = 0;
                emaDispatchMs = 0.0;
                seed = 1u;
                totalSw.Restart();
                windowSw.Restart();
                verifySw.Restart();
            }

            while (!ct.IsCancellationRequested && !tdrDetected)
            {
                while (inFlight < PipelineDepth && !ct.IsCancellationRequested)
                {
                    EnqueueNextDispatch(
                        context, cbuf, outTexUav, renderRtv, depthDsv, clearColor, rasterPipelineActive,
                        uavPair, initCounts, chunkUavs, chunkElementMasks, queries, slotWorkUnits,
                        workload, memSteps, texSteps, aluLoops,
                        ref seed, ref tail, ref inFlight, ref dispatchedTotal);
                }

                if (inFlight == 0 || ct.IsCancellationRequested)
                    break;

                waitSw.Restart();
                uint queryDone = 0;
                while (!ct.IsCancellationRequested)
                {
                    int qHr = ContextGetData(context, queries[head], &queryDone, sizeof(uint), 0);
                    if (qHr == 0)
                        break;
                    if (qHr == SFalse)
                    {
                        if (waitSw.ElapsedMilliseconds > 1800)
                        {
                            int reason = GetDeviceRemovedReason(device);
                            if (reason != 0)
                            {
                                tdrReasonHr = reason;
                                tdrDetected = true;
                                break;
                            }
                        }
                        if (waitSw.ElapsedMilliseconds >= QueryStallTimeoutMs)
                        {
                            tdrReasonHr = DxgiErrorDeviceHung;
                            tdrDetected = true;
                            break;
                        }
                        Thread.Sleep(1);
                        continue;
                    }
                    int qDevReason = GetDeviceRemovedReason(device);
                    if (IsDeviceRemovedCode(qHr) || qDevReason != 0)
                    {
                        tdrReasonHr = qDevReason != 0 ? qDevReason : qHr;
                        tdrDetected = true;
                        break;
                    }
                    break;
                }

                if (tdrDetected || ct.IsCancellationRequested)
                    break;

                int postReason = GetDeviceRemovedReason(device);
                if (postReason != 0)
                {
                    tdrReasonHr = postReason;
                    tdrDetected = true;
                    break;
                }

                long doneWork = slotWorkUnits[head];
                head = (head + 1) % PipelineDepth;
                inFlight--;

                completedDispatches++;
                completedWorkUnits += doneWork;
                windowWorkUnits += doneWork;
                windowCount++;

                long nowTicks = System.Diagnostics.Stopwatch.GetTimestamp();
                if (completedDispatches >= PipelineDepth)
                {
                    if (prevCompletionTicks != 0)
                    {
                        double dispatchMs = (nowTicks - prevCompletionTicks) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
                        if (dispatchMs > 0.05 && dispatchMs < 500.0)
                        {
                            emaDispatchMs = emaDispatchMs <= 0.0 ? dispatchMs : emaDispatchMs * 0.7 + dispatchMs * 0.3;
                            aluLoops = AdaptAluLoops(aluLoops, emaDispatchMs);
                        }
                    }
                    prevCompletionTicks = nowTicks;
                }

                // Immediately refill the ring before checking timers to minimize GPU bubbles.
                if (!ct.IsCancellationRequested && inFlight < PipelineDepth)
                {
                    EnqueueNextDispatch(
                        context, cbuf, outTexUav, renderRtv, depthDsv, clearColor, rasterPipelineActive,
                        uavPair, initCounts, chunkUavs, chunkElementMasks, queries, slotWorkUnits,
                        workload, memSteps, texSteps, aluLoops,
                        ref seed, ref tail, ref inFlight, ref dispatchedTotal);
                }

                if (verifySw.ElapsedMilliseconds >= VerifyIntervalMs && !ct.IsCancellationRequested)
                {
                    verifyPassSw.Restart();
                    void* currentVerifyBuf = null;
                    uint currentBankSeed = verifySeed;
                    if (verifyBuffers.Count > 0)
                    {
                        int idx = nextVerifyBankIdx % verifyBuffers.Count;
                        nextVerifyBankIdx = (idx + 1) % verifyBuffers.Count;
                        currentVerifyBuf = (void*)verifyBuffers[idx];
                        currentBankSeed = verifyBankSeeds[idx];
                    }
                    RunVramAndAntiDceVerifyPass(
                        device, context, currentVerifyBuf, stagingBuf, outTex, renderTex, readbackTex,
                        verifyBankWordCount, currentBankSeed, seed, vramAllocatedMb,
                        ref vramErrorCount, ref antiDceChecksum, ref tdrDetected, ref tdrReasonHr, onVramUpdate);
                    verifyPassSw.Stop();
                    double passSec = verifyPassSw.Elapsed.TotalSeconds;
                    totalVerifySec += passSec;
                    windowVerifySec += passSec;
                    prevCompletionTicks = 0;
                    verifySw.Restart();
                    verifiedAtLeastOnce = true;
                    if (tdrDetected)
                        break;
                }

                double winSec = windowSw.Elapsed.TotalSeconds;
                if (winSec >= 0.5)
                {
                    double effWinSec = Math.Max(0.05, winSec - windowVerifySec);
                    lastFps = windowCount / effWinSec;
                    double winWorkPerSec = windowWorkUnits / effWinSec;
                    onWindowFps?.Invoke(lastFps);
                    onWindowWorkUnitsPerSec?.Invoke(winWorkPerSec);
                    windowCount = 0;
                    windowWorkUnits = 0;
                    windowVerifySec = 0.0;
                    windowSw.Restart();
                }
            }

            totalSw.Stop();
            double totalElapsedSec = totalSw.Elapsed.TotalSeconds;

            if (!verifiedAtLeastOnce && !tdrDetected && totalElapsedSec >= 3.0)
            {
                void* finalVerifyBuf = verifyBuffers.Count > 0 ? (void*)verifyBuffers[0] : null;
                uint finalBankSeed = verifyBankSeeds.Count > 0 ? verifyBankSeeds[0] : verifySeed;
                RunVramAndAntiDceVerifyPass(
                    device, context, finalVerifyBuf, stagingBuf, outTex, renderTex, readbackTex,
                    verifyBankWordCount, finalBankSeed, seed, vramAllocatedMb,
                    ref vramErrorCount, ref antiDceChecksum, ref tdrDetected, ref tdrReasonHr, onVramUpdate);
            }

            double workUnitsPerSec = ComputeEffectiveWorkUnitsPerSec(completedWorkUnits, totalElapsedSec, totalVerifySec);
            var finalStatus = new D3d11StressStatus(
                true, tdrDetected, adapterName, null, lastFps, completedDispatches,
                workUnitsPerSec, vramAllocatedMb, vramErrorCount,
                FixedRenderWidth, FixedRenderHeight, antiDceChecksum,
                tdrDetected ? FormatTdrReasonCode(tdrReasonHr) : null,
                RasterPipelineActive: rasterPipelineActive,
                DedicatedVramMb: dedicatedVramMb,
                SharedVramMb: sharedVramMb,
                VendorId: chosen.VendorId,
                DeviceId: chosen.DeviceId);

            try { onLoadCompleted?.Invoke(finalStatus); } catch { }

            // #97: For discrete GPU tests with a cool-down phase, release all heavy VRAM/render resources immediately
            // so the GPU drops to 0% idle load, while keeping the bare D3D11 device handle alive during cool-down
            // so NVIDIA Optimus / AMD BACO does not drop to D3cold in 2s and blind the cool-down temperature curve.
            if (holdIdleAfterLoadCt.CanBeCanceled && !holdIdleAfterLoadCt.IsCancellationRequested
                && target == GpuStressTarget.Discrete && !tdrDetected && device is not null && context is not null)
            {
                ReleaseWorkloadResources(
                    context, chunkUavs, chunkBuffers, verifyBuffers, verifyBankSeeds, queries,
                    ref stagingBuf, ref readbackTex, ref rasterState, ref depthState, ref blendState,
                    ref depthDsv, ref depthTex, ref renderRtv, ref renderTex,
                    ref pixelShader, ref vertexShader, ref psBlob, ref vsBlob,
                    ref sampler, ref srcTexSrv, ref srcTex, ref outTexUav, ref outTex,
                    ref cbuf, ref shader, ref shaderBlob, ref errorBlob);
                var holdSw = System.Diagnostics.Stopwatch.StartNew();
                while (!holdIdleAfterLoadCt.IsCancellationRequested && holdSw.ElapsedMilliseconds < MaxIdleHoldTimeoutMs)
                {
                    try
                    {
                        if (holdIdleAfterLoadCt.WaitHandle.WaitOne(100))
                            break;
                    }
                    catch (ObjectDisposedException)
                    {
                        break;
                    }
                }
            }

            return finalStatus;
        }
        catch (DllNotFoundException)
        {
            var err = new D3d11StressStatus(false, false, adapterName,
                L.T("Библиотеки Direct3D 11 не найдены.", "Direct3D 11 system libraries not found.", "未找到 Direct3D 11 系统库。"),
                0, 0, 0.0, vramAllocatedMb, vramErrorCount, 0, 0, antiDceChecksum, null);
            try { onLoadCompleted?.Invoke(err); } catch { }
            return err;
        }
        catch (EntryPointNotFoundException)
        {
            var err = new D3d11StressStatus(false, false, adapterName,
                L.T("Несовместимая версия библиотек Direct3D 11.", "Incompatible Direct3D 11 runtime.", "Direct3D 11 运行库版本不兼容。"),
                0, 0, 0.0, vramAllocatedMb, vramErrorCount, 0, 0, antiDceChecksum, null);
            try { onLoadCompleted?.Invoke(err); } catch { }
            return err;
        }
        catch (Exception ex)
        {
            var err = new D3d11StressStatus(false, tdrDetected, adapterName,
                LaptopCheckupService.SanitizeReportText(ex.Message),
                lastFps, completedDispatches, 0.0, vramAllocatedMb, vramErrorCount, 0, 0, antiDceChecksum,
                tdrDetected ? FormatTdrReasonCode(tdrReasonHr) : null);
            try { onLoadCompleted?.Invoke(err); } catch { }
            return err;
        }
        finally
        {
            ReleaseWorkloadResources(
                context, chunkUavs, chunkBuffers, verifyBuffers, verifyBankSeeds, queries,
                ref stagingBuf, ref readbackTex, ref rasterState, ref depthState, ref blendState,
                ref depthDsv, ref depthTex, ref renderRtv, ref renderTex,
                ref pixelShader, ref vertexShader, ref psBlob, ref vsBlob,
                ref sampler, ref srcTexSrv, ref srcTex, ref outTexUav, ref outTex,
                ref cbuf, ref shader, ref shaderBlob, ref errorBlob);
            ReleaseCom(ref context);
            ReleaseCom(ref device);
            ReleaseCom(ref adapter);
            ReleaseCom(ref factory);
            if (timerPeriodRaised)
            {
                try { _ = timeEndPeriod(1); } catch { }
            }
            try { Thread.CurrentThread.Priority = previousPriority; } catch { }
        }

        static void ReleaseWorkloadResources(
            void* pContext,
            List<nint> cUavs,
            List<nint> cBuffers,
            List<nint> vBuffers,
            List<uint> vSeeds,
            void*[] qArray,
            ref void* pStagingBuf,
            ref void* pReadbackTex,
            ref void* pRasterState,
            ref void* pDepthState,
            ref void* pBlendState,
            ref void* pDepthDsv,
            ref void* pDepthTex,
            ref void* pRenderRtv,
            ref void* pRenderTex,
            ref void* pPixelShader,
            ref void* pVertexShader,
            ref void* pPsBlob,
            ref void* pVsBlob,
            ref void* pSampler,
            ref void* pSrcTexSrv,
            ref void* pSrcTex,
            ref void* pOutTexUav,
            ref void* pOutTex,
            ref void* pCbuf,
            ref void* pShader,
            ref void* pShaderBlob,
            ref void* pErrorBlob)
        {
            if (pContext is not null)
            {
                try { ContextClearState(pContext); } catch { }
                try { ContextFlush(pContext); } catch { }
            }
            for (int i = cUavs.Count - 1; i >= 0; i--)
            {
                void* p = (void*)cUavs[i];
                ReleaseCom(ref p);
            }
            cUavs.Clear();
            for (int i = cBuffers.Count - 1; i >= 0; i--)
            {
                void* p = (void*)cBuffers[i];
                ReleaseCom(ref p);
            }
            cBuffers.Clear();
            for (int i = vBuffers.Count - 1; i >= 0; i--)
            {
                void* p = (void*)vBuffers[i];
                ReleaseCom(ref p);
            }
            vBuffers.Clear();
            vSeeds.Clear();
            ReleaseCom(ref pStagingBuf);
            ReleaseCom(ref pReadbackTex);
            ReleaseCom(ref pRasterState);
            ReleaseCom(ref pDepthState);
            ReleaseCom(ref pBlendState);
            ReleaseCom(ref pDepthDsv);
            ReleaseCom(ref pDepthTex);
            ReleaseCom(ref pRenderRtv);
            ReleaseCom(ref pRenderTex);
            ReleaseCom(ref pPixelShader);
            ReleaseCom(ref pVertexShader);
            ReleaseCom(ref pPsBlob);
            ReleaseCom(ref pVsBlob);
            ReleaseCom(ref pSampler);
            ReleaseCom(ref pSrcTexSrv);
            ReleaseCom(ref pSrcTex);
            ReleaseCom(ref pOutTexUav);
            ReleaseCom(ref pOutTex);
            for (int qi = 0; qi < qArray.Length; qi++)
                ReleaseCom(ref qArray[qi]);
            ReleaseCom(ref pCbuf);
            ReleaseCom(ref pShader);
            ReleaseCom(ref pShaderBlob);
            ReleaseCom(ref pErrorBlob);
        }
    }
}
