using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

namespace MagicTray;

/// <summary>
/// Добровольная (запускаемая только вручную пользователем) диагностика мягкого отключения камеры
/// на реальных видеокадрах через Windows Media Foundation без внешних пакетов.
/// </summary>
internal static class CameraSoftMuteSelfTest
{
    internal readonly record struct FrameLuminanceStats(
        double MeanLuma,
        byte MaxChannel,
        double StdDev,
        int SampledPixels,
        double DarkPixelRatio = 0);

    internal enum SoftMuteStepStatus
    {
        NotTested,
        PassedLive,
        PassedOnReopen,
        BlockedAccessDenied,
        FailedStillLive,
        SkippedNoPermission,
        SkippedNotApplicable,
        Error
    }

    internal enum CameraSoftMuteVerdict
    {
        NativeDriverWorksLive,
        NativeDriverWorksOnReopen,
        BiosSpoofWorksLive,
        BiosSpoofWorksOnReopen,
        MftChainFixWorks,
        MftChainAndBiosSpoofWorks,
        WindowsPrivacyWorks,
        BaselineTooDark,
        CameraUnavailable,
        HardPnpActive,
        AllSoftFailed
    }

    internal sealed record CameraSoftMuteTestResult(
        string CameraName,
        CameraSoftMuteVerdict Verdict,
        FrameLuminanceStats Baseline,
        SoftMuteStepStatus NativeMftStatus,
        FrameLuminanceStats? NativeMftStats,
        SoftMuteStepStatus BiosSpoofStatus,
        string? TestedBiosModel,
        FrameLuminanceStats? BiosSpoofStats,
        SoftMuteStepStatus WindowsPrivacyStatus,
        int? ErrorHResult = null,
        string? ErrorDetail = null,
        SoftMuteStepStatus MftChainFixStatus = SoftMuteStepStatus.SkippedNotApplicable,
        FrameLuminanceStats? MftChainFixStats = null,
        SoftMuteStepStatus MftChainAndBiosStatus = SoftMuteStepStatus.SkippedNotApplicable,
        FrameLuminanceStats? MftChainAndBiosStats = null);

    internal static FrameLuminanceStats AnalyzeRgb32Buffer(ReadOnlySpan<byte> rgb32Bytes)
    {
        int totalPixels = rgb32Bytes.Length / 4;
        if (totalPixels <= 0)
            return default;

        int step = Math.Max(1, totalPixels / 4096);
        int count = 0;
        int darkCount = 0;
        double mean = 0;
        double m2 = 0;
        byte maxCh = 0;

        for (int p = 0; p < totalPixels; p += step)
        {
            int offset = p * 4;
            byte b = rgb32Bytes[offset];
            byte g = rgb32Bytes[offset + 1];
            byte r = rgb32Bytes[offset + 2];

            if (r > maxCh) maxCh = r;
            if (g > maxCh) maxCh = g;
            if (b > maxCh) maxCh = b;

            double luma = 0.299 * r + 0.587 * g + 0.114 * b;
            if (luma <= 24.0) darkCount++;
            count++;
            double delta = luma - mean;
            mean += delta / count;
            double delta2 = luma - mean;
            m2 += delta * delta2;
        }

        double variance = count > 1 ? m2 / count : 0;
        double darkRatio = count > 0 ? (double)darkCount / count : 0;
        return new FrameLuminanceStats(mean, maxCh, Math.Sqrt(Math.Max(0, variance)), count, darkRatio);
    }

    internal static FrameLuminanceStats AnalyzeYuy2Buffer(ReadOnlySpan<byte> yuy2Bytes)
    {
        int totalPixels = yuy2Bytes.Length / 2;
        if (totalPixels <= 0)
            return default;

        int step = Math.Max(1, totalPixels / 4096);
        int count = 0;
        int darkCount = 0;
        double mean = 0;
        double m2 = 0;
        byte maxY = 0;

        for (int p = 0; p < totalPixels; p += step)
        {
            byte y = yuy2Bytes[p * 2];
            if (y > maxY) maxY = y;
            if (y <= 24) darkCount++;
            count++;
            double delta = y - mean;
            mean += delta / count;
            double delta2 = y - mean;
            m2 += delta * delta2;
        }

        double variance = count > 1 ? m2 / count : 0;
        double darkRatio = count > 0 ? (double)darkCount / count : 0;
        return new FrameLuminanceStats(mean, maxY, Math.Sqrt(Math.Max(0, variance)), count, darkRatio);
    }

    internal static bool IsBaselineTooDarkOrFlat(FrameLuminanceStats baseline)
        => baseline.SampledPixels == 0
           || (baseline.MeanLuma < 3.0 && baseline.MaxChannel <= 12 && baseline.StdDev < 1.2);

    internal static bool IsFrameEffectivelyMuted(FrameLuminanceStats muted, FrameLuminanceStats baseline)
    {
        if (muted.SampledPixels == 0)
            return false;

        if (muted.MeanLuma <= 4.0 && muted.MaxChannel <= 20 && muted.StdDev <= 2.5)
            return true;

        // Заглушка-иконка от HONOR/HUAWEI multipinmft: чёрный фон (>=72% тёмных пикселей) + белая перечёркнутая камера в центре.
        if (muted.DarkPixelRatio >= 0.72 && (baseline.DarkPixelRatio < 0.55 || muted.MeanLuma <= baseline.MeanLuma * 0.45))
            return true;

        // Ровный однотонный кадр при живой базовой картинке (например, limited-range black 16 или нулевой YUV).
        if (muted.StdDev <= 0.6 && baseline.StdDev >= 2.0 && Math.Abs(muted.MeanLuma - baseline.MeanLuma) >= 5.0)
            return true;

        return false;
    }

    internal static CameraSoftMuteVerdict DetermineVerdict(
        SoftMuteStepStatus nativeStatus,
        SoftMuteStepStatus biosStatus,
        SoftMuteStepStatus privacyStatus,
        SoftMuteStepStatus mftChainStatus = SoftMuteStepStatus.SkippedNotApplicable,
        SoftMuteStepStatus mftChainAndBiosStatus = SoftMuteStepStatus.SkippedNotApplicable)
    {
        if (nativeStatus == SoftMuteStepStatus.PassedLive)
            return CameraSoftMuteVerdict.NativeDriverWorksLive;
        if (nativeStatus == SoftMuteStepStatus.PassedOnReopen)
            return CameraSoftMuteVerdict.NativeDriverWorksOnReopen;
        if (biosStatus == SoftMuteStepStatus.PassedLive)
            return CameraSoftMuteVerdict.BiosSpoofWorksLive;
        if (biosStatus == SoftMuteStepStatus.PassedOnReopen)
            return CameraSoftMuteVerdict.BiosSpoofWorksOnReopen;
        if (mftChainStatus is SoftMuteStepStatus.PassedLive or SoftMuteStepStatus.PassedOnReopen)
            return CameraSoftMuteVerdict.MftChainFixWorks;
        if (mftChainAndBiosStatus is SoftMuteStepStatus.PassedLive or SoftMuteStepStatus.PassedOnReopen)
            return CameraSoftMuteVerdict.MftChainAndBiosSpoofWorks;
        if (privacyStatus is SoftMuteStepStatus.BlockedAccessDenied or SoftMuteStepStatus.PassedLive or SoftMuteStepStatus.PassedOnReopen)
            return CameraSoftMuteVerdict.WindowsPrivacyWorks;
        return CameraSoftMuteVerdict.AllSoftFailed;
    }

    internal static Task<CameraSoftMuteTestResult> RunSelfTestAsync(
        Action<string>? onProgress = null,
        CancellationToken cancellationToken = default)
    {
        var tcs = new TaskCompletionSource<CameraSoftMuteTestResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                tcs.TrySetResult(RunSelfTestCore(onProgress, cancellationToken));
            }
            catch (Exception ex)
            {
                tcs.TrySetException(ex);
            }
        })
        {
            IsBackground = true,
            Name = "MagicTray-CamSelfTest"
        };
        thread.SetApartmentState(ApartmentState.MTA);
        thread.Start();
        return tcs.Task;
    }

    private static CameraSoftMuteTestResult RunSelfTestCore(Action<string>? onProgress, CancellationToken ct)
    {
        if (CameraMuteController.TryGetCameraPnpDisabledState() == true)
        {
            return new CameraSoftMuteTestResult(
                CameraName: L.T("Камера отключена в системе (PnP)", "Camera disabled in Windows (PnP)", "摄像头已在系统层禁用 (PnP)"),
                Verdict: CameraSoftMuteVerdict.HardPnpActive,
                Baseline: default,
                NativeMftStatus: SoftMuteStepStatus.NotTested,
                NativeMftStats: null,
                BiosSpoofStatus: SoftMuteStepStatus.NotTested,
                TestedBiosModel: null,
                BiosSpoofStats: null,
                WindowsPrivacyStatus: SoftMuteStepStatus.NotTested);
        }

        bool initialPrivacyDenied = CameraMuteController.IsWindowsPrivacyCameraDenied();
        int? initialCameraStatus = CameraMuteController.ReadHonorCameraStatusRaw();
        string initialBiosName = CameraMuteController.ReadCurrentBiosProductName();
        string? initialBiosSaved = HardwareSettings.ExperimentalCameraBiosSavedModel;
        bool biosWasChanged = false;
        bool mftChainWasChanged = false;
        bool statusWasChanged = false;
        bool privacyWasChanged = false;
        MfCameraSession? session = null;

        try
        {
            // 1. Базовый живой кадр при временно разрешённой камере.
            onProgress?.Invoke(L.T(
                "Шаг 1/4: проверка живого изображения с камеры…",
                "Step 1/4: checking live baseline camera frame...",
                "步骤 1/4：检测摄像头实时基础画面..."));

            if (initialPrivacyDenied)
            {
                _ = CameraMuteController.TrySetWindowsPrivacyCameraDenied(false);
                privacyWasChanged = true;
            }
            if (initialCameraStatus == 0)
            {
                if (CameraMuteController.TryWriteCameraStatusOnlyDirect(false))
                    statusWasChanged = true;
            }

            if (!MfCameraSession.TryOpen(out session, out string cameraName, out int openHr) || session is null)
            {
                return new CameraSoftMuteTestResult(
                    CameraName: cameraName,
                    Verdict: CameraSoftMuteVerdict.CameraUnavailable,
                    Baseline: default,
                    NativeMftStatus: SoftMuteStepStatus.NotTested,
                    NativeMftStats: null,
                    BiosSpoofStatus: SoftMuteStepStatus.NotTested,
                    TestedBiosModel: null,
                    BiosSpoofStats: null,
                    WindowsPrivacyStatus: SoftMuteStepStatus.NotTested,
                    ErrorHResult: openHr,
                    ErrorDetail: FormatHResult(openHr));
            }

            if (!session.TryCaptureStats(warmupFrames: 6, maxReads: 16, timeoutMs: 2500, ct, out var baseline, out int baseHr))
            {
                return new CameraSoftMuteTestResult(
                    CameraName: cameraName,
                    Verdict: CameraSoftMuteVerdict.CameraUnavailable,
                    Baseline: default,
                    NativeMftStatus: SoftMuteStepStatus.NotTested,
                    NativeMftStats: null,
                    BiosSpoofStatus: SoftMuteStepStatus.NotTested,
                    TestedBiosModel: null,
                    BiosSpoofStats: null,
                    WindowsPrivacyStatus: SoftMuteStepStatus.NotTested,
                    ErrorHResult: baseHr,
                    ErrorDetail: FormatHResult(baseHr));
            }

            if (IsBaselineTooDarkOrFlat(baseline))
            {
                return new CameraSoftMuteTestResult(
                    CameraName: cameraName,
                    Verdict: CameraSoftMuteVerdict.BaselineTooDark,
                    Baseline: baseline,
                    NativeMftStatus: SoftMuteStepStatus.NotTested,
                    NativeMftStats: null,
                    BiosSpoofStatus: SoftMuteStepStatus.NotTested,
                    TestedBiosModel: null,
                    BiosSpoofStats: null,
                    WindowsPrivacyStatus: SoftMuteStepStatus.NotTested);
            }

            ct.ThrowIfCancellationRequested();

            // 2. Штатный мягкий режим драйвера (CameraStatus = 0 без подмены BIOS).
            var nativeStatus = SoftMuteStepStatus.SkippedNotApplicable;
            FrameLuminanceStats? nativeStats = null;
            var asVidPaths = CameraMuteController.ResolveActiveAsVidSettingsPaths();
            if (asVidPaths.Count > 0)
            {
                onProgress?.Invoke(L.T(
                    "Шаг 2/4: проверка чёрного кадра штатного драйвера (CameraStatus = 0)…",
                    "Step 2/4: testing native driver black frame (CameraStatus = 0)...",
                    "步骤 2/4：测试原生驱动黑屏拦截 (CameraStatus = 0)..."));

                bool wroteOff = CameraMuteController.TryWriteCameraStatusOnlyDirect(true);
                if (!wroteOff)
                {
                    if (PrivilegedHardware.TryRunGrantCameraAccessTask(Elevation.Interactive))
                        wroteOff = CameraMuteController.TryWriteCameraStatusOnlyDirect(true);
                }

                if (!wroteOff)
                {
                    nativeStatus = SoftMuteStepStatus.SkippedNoPermission;
                }
                else
                {
                    statusWasChanged = true;
                    WaitRespectingCancel(350, ct);
                    if (session.TryCaptureStats(warmupFrames: 3, maxReads: 10, timeoutMs: 1800, ct, out var liveNative, out _))
                    {
                        nativeStats = liveNative;
                        if (IsFrameEffectivelyMuted(liveNative, baseline))
                            nativeStatus = SoftMuteStepStatus.PassedLive;
                    }

                    if (nativeStatus != SoftMuteStepStatus.PassedLive)
                    {
                        session.Dispose();
                        session = null;
                        WaitRespectingCancel(200, ct);
                        if (MfCameraSession.TryOpen(out session, out _, out _ ) && session is not null
                            && session.TryCaptureStats(warmupFrames: 4, maxReads: 10, timeoutMs: 2000, ct, out var reopenNative, out _))
                        {
                            nativeStats = reopenNative;
                            nativeStatus = IsFrameEffectivelyMuted(reopenNative, baseline)
                                ? SoftMuteStepStatus.PassedOnReopen
                                : SoftMuteStepStatus.FailedStillLive;
                        }
                        else if (nativeStatus == SoftMuteStepStatus.SkippedNotApplicable)
                        {
                            nativeStatus = SoftMuteStepStatus.Error;
                        }
                    }
                }
            }

            ct.ThrowIfCancellationRequested();

            // 3. Проверка временного имени модели BIOS (если штатный multipinmft.dll пропустил модель).
            var biosStatus = SoftMuteStepStatus.SkippedNotApplicable;
            FrameLuminanceStats? biosStats = null;
            string? testedBiosModel = null;

            bool shouldTestBiosSpoof =
                nativeStatus is SoftMuteStepStatus.FailedStillLive or SoftMuteStepStatus.SkippedNotApplicable or SoftMuteStepStatus.Error
                && CameraMuteController.HasMultipinCameraMftDriver()
                && CameraMuteController.IsMultipinBoundToCameraInterface() != false
                && !CameraMuteController.IsMultipinModelAllowlisted(initialBiosName);

            if (shouldTestBiosSpoof)
            {
                testedBiosModel = CameraMuteController.ResolveBestMultipinTestTargetModel();
                if (!string.IsNullOrWhiteSpace(testedBiosModel))
                {
                    onProgress?.Invoke(L.T(
                        $"Шаг 3/4: проверка чёрного кадра с временным именем BIOS ({testedBiosModel})…",
                        $"Step 3/4: testing driver black frame with temporary BIOS model ({testedBiosModel})...",
                        $"步骤 3/4：测试临时 BIOS 机型名 ({testedBiosModel}) 下的驱动黑屏..."));

                    bool statusOffOk = CameraMuteController.TryWriteCameraStatusOnlyDirect(true);
                    if (statusOffOk)
                        statusWasChanged = true;

                    bool biosApplied = statusOffOk && (
                        CameraMuteController.TryApplyCameraBiosTestModel(testedBiosModel)
                        || PrivilegedHardware.TryRunCameraBiosTestTask(testedBiosModel, Elevation.Interactive));
                    CameraMuteController.InvalidateMultipinProbeCache();

                    if (!biosApplied)
                    {
                        biosStatus = SoftMuteStepStatus.SkippedNoPermission;
                    }
                    else
                    {
                        biosWasChanged = true;
                        if (session is not null)
                        {
                            WaitRespectingCancel(350, ct);
                            if (session.TryCaptureStats(warmupFrames: 3, maxReads: 10, timeoutMs: 1800, ct, out var liveBios, out _))
                            {
                                biosStats = liveBios;
                                if (IsFrameEffectivelyMuted(liveBios, baseline))
                                    biosStatus = SoftMuteStepStatus.PassedLive;
                            }
                        }

                        if (biosStatus != SoftMuteStepStatus.PassedLive)
                        {
                            session?.Dispose();
                            session = null;
                            WaitRespectingCancel(200, ct);
                            if (MfCameraSession.TryOpen(out session, out _, out _) && session is not null
                                && session.TryCaptureStats(warmupFrames: 4, maxReads: 10, timeoutMs: 2000, ct, out var reopenBios, out _))
                            {
                                biosStats = reopenBios;
                                biosStatus = IsFrameEffectivelyMuted(reopenBios, baseline)
                                    ? SoftMuteStepStatus.PassedOnReopen
                                    : SoftMuteStepStatus.FailedStillLive;
                            }
                            else if (biosStatus == SoftMuteStepStatus.SkippedNotApplicable)
                            {
                                biosStatus = SoftMuteStepStatus.Error;
                            }
                        }

                        RestoreBiosModelSafe(ref biosWasChanged, initialBiosSaved);
                    }
                }
            }

            ct.ThrowIfCancellationRequested();

            // 3b. Если multipinmft.dll / honorcamera.dll установлен, но вытеснен из цепочки фильтров (CameraDeviceMftCLSIDChain),
            // проверяем временное подключение фильтра к цепочке камеры (и при необходимости в связке с временным именем BIOS)
            // с гарантированным откатом.
            var mftChainStatus = SoftMuteStepStatus.SkippedNotApplicable;
            FrameLuminanceStats? mftChainStats = null;
            var mftChainAndBiosStatus = SoftMuteStepStatus.SkippedNotApplicable;
            FrameLuminanceStats? mftChainAndBiosStats = null;

            bool nativeWorked = nativeStatus is SoftMuteStepStatus.PassedLive or SoftMuteStepStatus.PassedOnReopen;
            bool biosWorked = biosStatus is SoftMuteStepStatus.PassedLive or SoftMuteStepStatus.PassedOnReopen;
            bool shouldTestMftChain =
                !nativeWorked
                && !biosWorked
                && CameraMuteController.HasMultipinCameraMftDriver()
                && CameraMuteController.ProbeMultipinChainDiagnostics(forceRefresh: true).IsShadowedByChain;

            if (shouldTestMftChain)
            {
                onProgress?.Invoke(L.T(
                    "Проверка подключения фильтра multipinmft в цепочку камеры…",
                    "Testing multipinmft filter binding in camera MFT chain...",
                    "正在测试将 multipinmft 滤镜接入摄像头滤镜链…"));

                session?.Dispose();
                session = null;
                WaitRespectingCancel(350, ct);

                bool statusOffOk = CameraMuteController.TryWriteCameraStatusOnlyDirect(true);
                if (!statusOffOk && PrivilegedHardware.TryRunGrantCameraAccessTask(Elevation.Interactive))
                    statusOffOk = CameraMuteController.TryWriteCameraStatusOnlyDirect(true);
                if (statusOffOk)
                    statusWasChanged = true;

                bool chainBound = statusOffOk && (
                    CameraMuteController.TryApplyMultipinMftChainFix(true)
                    || PrivilegedHardware.TryRunCameraMftChainTask("bind", Elevation.Interactive));
                CameraMuteController.InvalidateMultipinProbeCache();

                if (!chainBound)
                {
                    mftChainStatus = SoftMuteStepStatus.SkippedNoPermission;
                }
                else
                {
                    mftChainWasChanged = true;
                    WaitRespectingCancel(350, ct);

                    if (MfCameraSession.TryOpen(out session, out _, out _) && session is not null
                        && session.TryCaptureStats(warmupFrames: 4, maxReads: 12, timeoutMs: 2500, ct, out var chainCaptured, out _))
                    {
                        mftChainStats = chainCaptured;
                        mftChainStatus = IsFrameEffectivelyMuted(chainCaptured, baseline)
                            ? SoftMuteStepStatus.PassedOnReopen
                            : SoftMuteStepStatus.FailedStillLive;
                    }
                    else
                    {
                        mftChainStatus = SoftMuteStepStatus.Error;
                    }

                    session?.Dispose();
                    session = null;
                    WaitRespectingCancel(250, ct);

                    if (mftChainStatus != SoftMuteStepStatus.PassedOnReopen
                        && !CameraMuteController.IsMultipinModelAllowlisted(initialBiosName))
                    {
                        string? comboModel = CameraMuteController.ResolveBestMultipinTestTargetModel();
                        if (!string.IsNullOrWhiteSpace(comboModel))
                        {
                            testedBiosModel = comboModel;
                            onProgress?.Invoke(L.T(
                                $"Проверка подключения фильтра + временного имени BIOS ({comboModel})…",
                                $"Testing filter chain binding + temporary BIOS model ({comboModel})...",
                                $"正在测试滤镜链接入 + 临时 BIOS 机型名 ({comboModel})…"));

                            bool comboBiosApplied = CameraMuteController.TryApplyCameraBiosTestModel(comboModel)
                                || PrivilegedHardware.TryRunCameraBiosTestTask(comboModel, Elevation.Interactive);
                            CameraMuteController.InvalidateMultipinProbeCache();
                            if (!comboBiosApplied)
                            {
                                mftChainAndBiosStatus = SoftMuteStepStatus.SkippedNoPermission;
                            }
                            else
                            {
                                biosWasChanged = true;
                                CameraMuteController.RestartFrameServerIfRunning();
                                WaitRespectingCancel(350, ct);

                                if (MfCameraSession.TryOpen(out session, out _, out _) && session is not null
                                    && session.TryCaptureStats(warmupFrames: 4, maxReads: 12, timeoutMs: 2500, ct, out var comboCaptured, out _))
                                {
                                    mftChainAndBiosStats = comboCaptured;
                                    mftChainAndBiosStatus = IsFrameEffectivelyMuted(comboCaptured, baseline)
                                        ? SoftMuteStepStatus.PassedOnReopen
                                        : SoftMuteStepStatus.FailedStillLive;
                                }
                                else
                                {
                                    mftChainAndBiosStatus = SoftMuteStepStatus.Error;
                                }

                                session?.Dispose();
                                session = null;
                                WaitRespectingCancel(200, ct);
                                RestoreBiosModelSafe(ref biosWasChanged, initialBiosSaved);
                            }
                        }
                    }

                    RestoreMftChainSafe(ref mftChainWasChanged);
                }
            }

            ct.ThrowIfCancellationRequested();

            // 4. Проверка мягкой системной приватности Windows (ConsentStore\webcam = Deny).
            onProgress?.Invoke(L.T(
                "Шаг 4/4: проверка мягкой приватности Windows (ConsentStore)…",
                "Step 4/4: testing Windows Camera Privacy soft mute (ConsentStore)...",
                "步骤 4/4：测试 Windows 相机隐私柔和拦截 (ConsentStore)..."));

            session?.Dispose();
            session = null;
            if (statusWasChanged)
                _ = CameraMuteController.TryWriteCameraStatusOnlyDirect(initialCameraStatus == 0);

            if (!CameraMuteController.CanWriteMachineWebcamConsent())
                _ = PrivilegedHardware.TryRunGrantCameraAccessTask(Elevation.Interactive);

            var privacyStatus = SoftMuteStepStatus.Error;
            if (CameraMuteController.TrySetWindowsPrivacyCameraDenied(true))
            {
                privacyWasChanged = true;
                WaitRespectingCancel(250, ct);

                if (!MfCameraSession.TryOpen(out var privSession, out _, out int privOpenHr) || privSession is null)
                {
                    privacyStatus = IsAccessDeniedHResult(privOpenHr)
                        ? SoftMuteStepStatus.BlockedAccessDenied
                        : SoftMuteStepStatus.Error;
                }
                else
                {
                    using (privSession)
                    {
                        if (!privSession.TryCaptureStats(warmupFrames: 2, maxReads: 6, timeoutMs: 1500, ct, out var privStats, out int privReadHr))
                        {
                            privacyStatus = privReadHr < 0
                                ? SoftMuteStepStatus.BlockedAccessDenied
                                : SoftMuteStepStatus.Error;
                        }
                        else
                        {
                            privacyStatus = IsFrameEffectivelyMuted(privStats, baseline)
                                ? SoftMuteStepStatus.PassedOnReopen
                                : SoftMuteStepStatus.FailedStillLive;
                        }
                    }
                }
            }

            var verdict = DetermineVerdict(nativeStatus, biosStatus, privacyStatus, mftChainStatus, mftChainAndBiosStatus);
            return new CameraSoftMuteTestResult(
                CameraName: cameraName,
                Verdict: verdict,
                Baseline: baseline,
                NativeMftStatus: nativeStatus,
                NativeMftStats: nativeStats,
                BiosSpoofStatus: biosStatus,
                TestedBiosModel: testedBiosModel,
                BiosSpoofStats: biosStats,
                WindowsPrivacyStatus: privacyStatus,
                MftChainFixStatus: mftChainStatus,
                MftChainFixStats: mftChainStats,
                MftChainAndBiosStatus: mftChainAndBiosStatus,
                MftChainAndBiosStats: mftChainAndBiosStats);
        }
        finally
        {
            session?.Dispose();

            if (mftChainWasChanged)
                RestoreMftChainSafe(ref mftChainWasChanged);

            if (biosWasChanged)
                RestoreBiosModelSafe(ref biosWasChanged, initialBiosSaved);

            if (statusWasChanged)
            {
                bool restoreOff = initialCameraStatus == 0;
                if (!CameraMuteController.TryWriteCameraStatusOnlyDirect(restoreOff)
                    && !restoreOff
                    && PrivilegedHardware.AreTasksAvailable())
                {
                    // Не повышаем UAC в cleanup без необходимости: пытаемся только если задача есть.
                    try { _ = PrivilegedHardware.TryRunCameraTask(false); } catch { }
                }
            }

            if (privacyWasChanged || CameraMuteController.IsWindowsPrivacyCameraDenied() != initialPrivacyDenied)
                _ = CameraMuteController.TrySetWindowsPrivacyCameraDenied(initialPrivacyDenied);
        }
    }

    private static void RestoreMftChainSafe(ref bool mftChainWasChanged)
    {
        bool ok = CameraMuteController.TryApplyMultipinMftChainFix(false);
        if (!ok)
            ok = PrivilegedHardware.TryRunCameraMftChainTask("restore", Elevation.UnlessDeclined);
        CameraMuteController.InvalidateMultipinProbeCache();
        if (ok)
            mftChainWasChanged = false;
    }

    private static void RestoreBiosModelSafe(ref bool biosWasChanged, string? initialBiosSaved)
    {
        bool ok = CameraMuteController.TryApplyCameraBiosTestModel("RESTORE");
        if (!ok)
            ok = PrivilegedHardware.TryRunCameraBiosTestTask("RESTORE", Elevation.UnlessDeclined);
        CameraMuteController.InvalidateMultipinProbeCache();
        if (ok)
        {
            biosWasChanged = false;
            HardwareSettings.ExperimentalCameraBiosSavedModel = initialBiosSaved;
        }
    }

    private static void WaitRespectingCancel(int ms, CancellationToken ct)
    {
        if (ct.WaitHandle.WaitOne(ms))
            ct.ThrowIfCancellationRequested();
    }

    private static bool IsAccessDeniedHResult(int hr)
        => hr == unchecked((int)0x80070005) // E_ACCESSDENIED
           || hr == unchecked((int)0xC00D36B2); // MF_E_UNSUPPORTED_BYTESTREAM_TYPE / blocked

    private static string FormatHResult(int hr) => $"0x{hr:X8}";

    internal static Form BuildTestDialogForTest(Action? onSettingsChanged = null)
        => BuildTestDialogInternal(onSettingsChanged);

    internal static void ShowInteractiveDialog(IWin32Window? owner, Action? onSettingsChanged = null)
    {
        IWin32Window? safeOwner = owner is Control ownerCtrl && (ownerCtrl.IsDisposed || ownerCtrl.Disposing || !ownerCtrl.IsHandleCreated)
            ? null
            : owner;
        using var form = BuildTestDialogInternal(onSettingsChanged);
        if (safeOwner is Form ownerForm && !ownerForm.IsDisposed && !ownerForm.Disposing)
            form.ShowDialog(ownerForm);
        else if (safeOwner is not null)
            form.ShowDialog(safeOwner);
        else
            form.ShowDialog();
    }

    private static Form BuildTestDialogInternal(Action? onSettingsChanged)
    {
        var form = new Form
        {
            Text = L.T("Проверка мягкого отключения камеры", "Camera Soft Mute Self-Test", "摄像头柔和关闭检测"),
            StartPosition = FormStartPosition.CenterParent,
            FormBorderStyle = FormBorderStyle.FixedDialog,
            MaximizeBox = false,
            MinimizeBox = false,
            ShowInTaskbar = false,
            AutoScaleMode = AutoScaleMode.Dpi,
            Font = ThemePalette.BaseFont,
            ClientSize = new Size(560, 380)
        };

        int w = ThemePalette.Scale(form, 520);
        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 4,
            Padding = ThemePalette.ScalePadding(form, 14),
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink
        };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));

        var lblIntro = new Label
        {
            Text = L.T(
                "Тест занимает 2–4 секунды: кратковременно включает камеру (загорится индикатор у объектива), оценивает только среднюю яркость локального кадра (картинка никуда не сохраняется и не передаётся) и сразу возвращает все настройки на место.",
                "This test takes 2–4 seconds: briefly opens the camera (camera LED turns on), measures local frame brightness only (nothing is saved or transmitted), and automatically restores your settings afterward.",
                "检测需 2–4 秒：短暂开启摄像头（指示灯会亮起），仅在本地计算画面亮度（不保存也不上传图像），并在结束后自动恢复所有设置。"),
            MaximumSize = new Size(w, 0),
            AutoSize = true,
            Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 8)
        };

        var lblStatus = new Label
        {
            Text = L.T(
                "Убедитесь, что шторка камеры открыта, в комнате есть свет и камера сейчас не занята звонком.",
                "Make sure any camera shutter is open, the room is lit, and no call app is holding the camera.",
                "请确保摄像头物理遮挡已打开、光线充足且当前无通话软件占用摄像头。"),
            Font = ThemePalette.BoldFont,
            Tag = "accent",
            MaximumSize = new Size(w, 0),
            AutoSize = true,
            Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 8)
        };

        var txtReport = new TextBox
        {
            Multiline = true,
            ReadOnly = true,
            ScrollBars = ScrollBars.Vertical,
            WordWrap = true,
            Font = ThemePalette.SmallFont,
            MinimumSize = new Size(w, ThemePalette.Scale(form, 165)),
            Size = new Size(w, ThemePalette.Scale(form, 180)),
            Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 10),
            Text = L.T(
                "Нажмите «Начать проверку», чтобы проверить:\r\n" +
                "1) Базовую живую картинку камеры;\r\n" +
                "2) Чёрный кадр штатного драйвера (CameraStatus = 0);\r\n" +
                "3) Временную подмену имени BIOS для драйвера (если применима);\r\n" +
                "4) Системную приватность Windows (ConsentStore) без отключения устройства.",
                "Click \"Start test\" to check:\r\n" +
                "1) Baseline live camera frame;\r\n" +
                "2) Native driver black frame (CameraStatus = 0);\r\n" +
                "3) Temporary BIOS model assist for the driver (if applicable);\r\n" +
                "4) Windows Camera Privacy (ConsentStore) without disconnecting hardware.",
                "点击“开始检测”以依次验证：\r\n" +
                "1) 摄像头实时基础画面；\r\n" +
                "2) 原生驱动黑屏遮罩 (CameraStatus = 0)；\r\n" +
                "3) 驱动临时 BIOS 机型名辅助（如适用）；\r\n" +
                "4) Windows 隐私拦截 (ConsentStore)，无需断开硬件。")
        };

        var btnRow = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = true,
            AutoSize = true,
            Margin = ThemePalette.ScalePadding(form, 0)
        };

        var btnStart = new Button
        {
            Text = L.T("Начать проверку", "Start test", "开始检测"),
            Tag = "primary",
            AutoSize = true,
            Padding = ThemePalette.ScalePadding(form, 12, 5, 12, 5),
            Margin = ThemePalette.ScalePadding(form, 0, 0, 8, 4)
        };

        var btnEnableSpoof = new Button
        {
            Text = L.T("Включить подмену BIOS", "Enable BIOS assist", "启用 BIOS 辅助"),
            Visible = false,
            AutoSize = true,
            Padding = ThemePalette.ScalePadding(form, 10, 5, 10, 5),
            Margin = ThemePalette.ScalePadding(form, 0, 0, 8, 4)
        };

        var btnEnableMftChain = new Button
        {
            Text = L.T("Включить подключение multipinmft", "Enable multipinmft chain fix", "启用 multipinmft 滤镜链修复"),
            Tag = "primary",
            Visible = false,
            AutoSize = true,
            Padding = ThemePalette.ScalePadding(form, 10, 5, 10, 5),
            Margin = ThemePalette.ScalePadding(form, 0, 0, 8, 4)
        };

        var btnEnableChainAndBios = new Button
        {
            Text = L.T("Включить multipinmft + имя BIOS", "Enable multipinmft + BIOS assist", "启用滤镜链 + BIOS 辅助"),
            Tag = "primary",
            Visible = false,
            AutoSize = true,
            Padding = ThemePalette.ScalePadding(form, 10, 5, 10, 5),
            Margin = ThemePalette.ScalePadding(form, 0, 0, 8, 4)
        };

        var btnEnableHardPnp = new Button
        {
            Text = L.T("Включить жёсткое отключение (PnP)", "Enable Hard PnP disable", "启用硬件级禁用 (PnP)"),
            Tag = "warning",
            Visible = false,
            AutoSize = true,
            Padding = ThemePalette.ScalePadding(form, 10, 5, 10, 5),
            Margin = ThemePalette.ScalePadding(form, 0, 0, 8, 4)
        };

        var btnClose = new Button
        {
            Text = L.T("Закрыть", "Close", "关闭"),
            DialogResult = DialogResult.Cancel,
            AutoSize = true,
            Padding = ThemePalette.ScalePadding(form, 12, 5, 12, 5),
            Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 4)
        };

        btnRow.Controls.Add(btnStart);
        btnRow.Controls.Add(btnEnableSpoof);
        btnRow.Controls.Add(btnEnableMftChain);
        btnRow.Controls.Add(btnEnableChainAndBios);
        btnRow.Controls.Add(btnEnableHardPnp);
        btnRow.Controls.Add(btnClose);

        root.Controls.Add(lblIntro, 0, 0);
        root.Controls.Add(lblStatus, 0, 1);
        root.Controls.Add(txtReport, 0, 2);
        root.Controls.Add(btnRow, 0, 3);
        form.Controls.Add(root);
        form.CancelButton = btnClose;

        string? verifiedSpoofModel = null;
        CancellationTokenSource? cts = null;
        bool running = false;

        btnEnableSpoof.Click += (_, _) =>
        {
            if (string.IsNullOrWhiteSpace(verifiedSpoofModel))
                return;

            HardwareSettings.ExperimentalCameraBiosSpoofEnabled = true;
            HardwareSettings.ExperimentalCameraBiosTargetModel = verifiedSpoofModel;
            _ = PrivilegedHardware.TryRunGrantCameraAccessTask(Elevation.Interactive);
            btnEnableSpoof.Enabled = false;
            lblStatus.Text = L.T(
                $"Подмена BIOS ({verifiedSpoofModel}) включена для F8.",
                $"BIOS model assist ({verifiedSpoofModel}) enabled for F8.",
                $"已为 F8 启用 BIOS 机型辅助（{verifiedSpoofModel}）。");
            onSettingsChanged?.Invoke();
        };

        btnEnableMftChain.Click += (_, _) =>
        {
            bool applied = CameraMuteController.TryApplyMultipinMftChainFix(true)
                || PrivilegedHardware.TryRunCameraMftChainTask("bind", Elevation.Interactive);
            CameraMuteController.InvalidateMultipinProbeCache();
            if (!applied)
            {
                lblStatus.Tag = "warning";
                lblStatus.Text = L.T(
                    "Не удалось применить подключение multipinmft (нужны права администратора).",
                    "Could not apply multipinmft chain fix (administrator rights required).",
                    "未能应用 multipinmft 滤镜链修复（需要管理员权限）。");
                ThemePalette.Apply(form);
                ThemePalette.EnsureFormFitsContent(form);
                return;
            }

            HardwareSettings.ExperimentalCameraMftChainFixEnabled = true;
            _ = PrivilegedHardware.TryRunGrantCameraAccessTask(Elevation.Interactive);
            btnEnableMftChain.Enabled = false;
            lblStatus.Tag = "accent";
            lblStatus.Text = L.T(
                "Подключение multipinmft включено для F8! Отключить и вернуть прежнюю цепочку всегда можно в «Экспериментальное → Камера и звук».",
                "multipinmft chain fix enabled for F8! You can disable it and restore the original chain anytime in Experimental → Camera & Audio.",
                "已为 F8 启用 multipinmft 滤镜链修复！您随时可在“实验性功能 → 相机与音频”中关闭并还原原滤镜链。");
            ThemePalette.Apply(form);
            ThemePalette.EnsureFormFitsContent(form);
            onSettingsChanged?.Invoke();
        };

        btnEnableChainAndBios.Click += (_, _) =>
        {
            if (string.IsNullOrWhiteSpace(verifiedSpoofModel))
                return;

            bool applied = CameraMuteController.TryApplyMultipinMftChainFix(true)
                || PrivilegedHardware.TryRunCameraMftChainTask("bind", Elevation.Interactive);
            CameraMuteController.InvalidateMultipinProbeCache();
            if (!applied)
            {
                lblStatus.Tag = "warning";
                lblStatus.Text = L.T(
                    "Не удалось применить подключение multipinmft (нужны права администратора).",
                    "Could not apply multipinmft chain fix (administrator rights required).",
                    "未能应用 multipinmft 滤镜链修复（需要管理员权限）。");
                ThemePalette.Apply(form);
                ThemePalette.EnsureFormFitsContent(form);
                return;
            }

            HardwareSettings.ExperimentalCameraMftChainFixEnabled = true;
            HardwareSettings.ExperimentalCameraBiosSpoofEnabled = true;
            HardwareSettings.ExperimentalCameraBiosTargetModel = verifiedSpoofModel;
            _ = PrivilegedHardware.TryRunGrantCameraAccessTask(Elevation.Interactive);
            btnEnableChainAndBios.Enabled = false;
            lblStatus.Tag = "accent";
            lblStatus.Text = L.T(
                $"Связка multipinmft + BIOS ({verifiedSpoofModel}) включена для F8! Управлять можно в «Экспериментальное → Камера и звук».",
                $"multipinmft chain + BIOS assist ({verifiedSpoofModel}) enabled for F8! Manage anytime in Experimental → Camera & Audio.",
                $"已为 F8 启用 multipinmft 滤镜链 + BIOS 辅助 ({verifiedSpoofModel})！可在“实验性功能 → 相机与音频”中管理。");
            ThemePalette.Apply(form);
            ThemePalette.EnsureFormFitsContent(form);
            onSettingsChanged?.Invoke();
        };

        btnEnableHardPnp.Click += (_, _) =>
        {
            HardwareSettings.CameraHardPnpDisable = true;
            btnEnableHardPnp.Enabled = false;
            lblStatus.Text = L.T(
                "Жёсткое отключение камеры (PnP) включено для клавиши F8.",
                "Hard PnP camera disable enabled for F8.",
                "已为 F8 启用硬件级禁用 (PnP)。");
            onSettingsChanged?.Invoke();
        };

        btnStart.Click += async (_, _) =>
        {
            if (running)
                return;

            running = true;
            btnStart.Enabled = false;
            btnEnableSpoof.Visible = false;
            btnEnableMftChain.Visible = false;
            btnEnableChainAndBios.Visible = false;
            btnEnableHardPnp.Visible = false;
            cts = new CancellationTokenSource();

            try
            {
                var result = await RunSelfTestAsync(msg =>
                {
                    if (!form.IsDisposed && form.IsHandleCreated)
                    {
                        try { form.BeginInvoke(() => { if (!form.IsDisposed) lblStatus.Text = msg; }); } catch { }
                    }
                }, cts.Token);

                if (form.IsDisposed)
                    return;

                lblStatus.Text = FormatVerdictHeadline(result);
                lblStatus.Tag = result.Verdict is CameraSoftMuteVerdict.NativeDriverWorksLive
                    or CameraSoftMuteVerdict.BiosSpoofWorksLive
                    or CameraSoftMuteVerdict.MftChainFixWorks
                    or CameraSoftMuteVerdict.MftChainAndBiosSpoofWorks
                    or CameraSoftMuteVerdict.WindowsPrivacyWorks
                    ? "accent"
                    : "warning";
                txtReport.Text = FormatReportText(result);

                if (result.Verdict is CameraSoftMuteVerdict.BiosSpoofWorksLive or CameraSoftMuteVerdict.BiosSpoofWorksOnReopen
                    && !string.IsNullOrWhiteSpace(result.TestedBiosModel)
                    && !HardwareSettings.ExperimentalCameraBiosSpoofEnabled)
                {
                    verifiedSpoofModel = result.TestedBiosModel;
                    btnEnableSpoof.Text = L.T(
                        $"Включить подмену BIOS ({verifiedSpoofModel})",
                        $"Enable BIOS assist ({verifiedSpoofModel})",
                        $"启用 BIOS 辅助 ({verifiedSpoofModel})");
                    btnEnableSpoof.Enabled = true;
                    btnEnableSpoof.Visible = true;
                }
                else if (result.Verdict == CameraSoftMuteVerdict.MftChainFixWorks)
                {
                    btnEnableMftChain.Enabled = true;
                    btnEnableMftChain.Visible = true;
                }
                else if (result.Verdict == CameraSoftMuteVerdict.MftChainAndBiosSpoofWorks
                    && !string.IsNullOrWhiteSpace(result.TestedBiosModel))
                {
                    verifiedSpoofModel = result.TestedBiosModel;
                    btnEnableChainAndBios.Text = L.T(
                        $"Включить multipinmft + имя BIOS ({verifiedSpoofModel})",
                        $"Enable multipinmft + BIOS ({verifiedSpoofModel})",
                        $"启用滤镜链 + BIOS ({verifiedSpoofModel})");
                    btnEnableChainAndBios.Enabled = true;
                    btnEnableChainAndBios.Visible = true;
                }
                else if (result.Verdict == CameraSoftMuteVerdict.AllSoftFailed
                    && !CameraMuteController.ShouldUseHardPnpDisable())
                {
                    btnEnableHardPnp.Enabled = true;
                    btnEnableHardPnp.Visible = true;
                }

                ThemePalette.Apply(form);
                ThemePalette.EnsureFormFitsContent(form);
            }
            catch (OperationCanceledException)
            {
                // Диалог закрыт пользователем.
            }
            catch (Exception ex)
            {
                if (!form.IsDisposed)
                {
                    lblStatus.Text = L.T("Ошибка при проверке камеры.", "Camera self-test error.", "摄像头检测出错。");
                    lblStatus.Tag = "danger";
                    txtReport.Text = ex.Message;
                    ThemePalette.Apply(form);
                }
            }
            finally
            {
                running = false;
                cts?.Dispose();
                cts = null;
                if (!form.IsDisposed)
                    btnStart.Enabled = true;
            }
        };

        form.FormClosing += (_, _) =>
        {
            try { cts?.Cancel(); } catch { }
        };

        ThemePalette.Apply(form);
        ThemePalette.ClampFormToWorkingArea(form);
        form.Shown += (_, _) => ThemePalette.EnsureFormFitsContent(form);
        form.DpiChanged += (_, _) => ThemePalette.EnsureFormFitsContent(form);
        return form;
    }

    private static string FormatVerdictHeadline(CameraSoftMuteTestResult r) => r.Verdict switch
    {
        CameraSoftMuteVerdict.NativeDriverWorksLive => L.T(
            "Итог: штатный чёрный кадр драйвера работает мгновенно (даже в открытом звонке).",
            "Result: native driver black frame works live (even mid-call).",
            "结果：原生驱动黑屏即时生效（通话中也有效）。"),
        CameraSoftMuteVerdict.NativeDriverWorksOnReopen => L.T(
            "Итог: штатный драйвер гасит камеру при открытии приложения.",
            "Result: native driver blanks frames when a camera app opens.",
            "结果：原生驱动在重新打开相机应用时生效。"),
        CameraSoftMuteVerdict.BiosSpoofWorksLive => L.T(
            $"Итог: чёрный кадр драйвера работает с именем BIOS ({r.TestedBiosModel}) прямо на живом потоке!",
            $"Result: driver black frame works live with temporary BIOS model ({r.TestedBiosModel})!",
            $"结果：配合临时 BIOS 机型名 ({r.TestedBiosModel}) 驱动黑屏已即时生效！"),
        CameraSoftMuteVerdict.BiosSpoofWorksOnReopen => L.T(
            $"Итог: чёрный кадр с именем BIOS ({r.TestedBiosModel}) работает при запуске камеры.",
            $"Result: driver black frame with BIOS model ({r.TestedBiosModel}) works when camera opens.",
            $"结果：配合 BIOS 机型名 ({r.TestedBiosModel}) 驱动黑屏在重开相机时生效。"),
        CameraSoftMuteVerdict.MftChainFixWorks => L.T(
            "Итог: фильтр multipinmft был вытеснен из цепочки камеры, но после подключения даёт чёрный кадр! Нажмите кнопку ниже, чтобы включить (откат — в «Экспериментальное → Камера и звук»).",
            "Result: multipinmft was shadowed in the camera MFT chain, and works once bound! Click below to enable (revert in Experimental → Camera & Audio).",
            "结果：multipinmft 被原滤镜链屏蔽，接入后可正常黑屏！点击下方按钮即可启用（可在“实验性功能 → 相机与音频”中还原）。"),
        CameraSoftMuteVerdict.MftChainAndBiosSpoofWorks => L.T(
            $"Итог: сработала связка — подключение фильтра камеры + временное имя BIOS ({r.TestedBiosModel})! Нажмите кнопку ниже, чтобы включить оба режима сразу.",
            $"Result: combined fix works — camera MFT chain binding + temporary BIOS model ({r.TestedBiosModel})! Click below to enable both.",
            $"结果：滤镜链修复 + 临时 BIOS 机型名 ({r.TestedBiosModel}) 组合已可黑屏！点击下方按钮即可一键启用。"),
        CameraSoftMuteVerdict.WindowsPrivacyWorks => L.T(
            "Итог: драйвер пропускает модель, но мягкая приватность Windows (ConsentStore) надёжно блокирует доступ.",
            "Result: driver skips this model, and Windows Camera Privacy reliably blocks access softly.",
            "结果：驱动跳过当前机型，但 Windows 隐私拦截 (ConsentStore) 可稳定柔和拦截。"),
        CameraSoftMuteVerdict.BaselineTooDark => L.T(
            "Базовый кадр слишком тёмный — проверьте шторку и освещение и повторите тест.",
            "Baseline frame is too dark — open the shutter / add light and retry.",
            "基础画面过暗 — 请打开物理遮挡并确保照明后重试。"),
        CameraSoftMuteVerdict.HardPnpActive => L.T(
            "Камера сейчас отключена жёстким режимом (PnP). Сначала включите камеру.",
            "Camera is currently disabled via Hard PnP. Re-enable it before testing soft mute.",
            "摄像头当前处于 PnP 硬件禁用状态，请先恢复启用再测试柔和模式。"),
        CameraSoftMuteVerdict.CameraUnavailable => L.T(
            "Не удалось открыть камеру для проверки (возможно, она занята другим приложением).",
            "Could not open camera for testing (it may be in use by another app).",
            "无法打开摄像头进行测试（可能正被其他应用占用）。"),
        _ => L.T(
            "Ни один из проверенных мягких способов не погасил кадр.",
            "None of the tested soft mute methods blanked the camera.",
            "所测柔和方式均未能拦截该摄像头画面。")
    };

    private static string FormatStepStatus(SoftMuteStepStatus status) => status switch
    {
        SoftMuteStepStatus.PassedLive => L.T("РАБОТАЕТ МГНОВЕННО (живой поток)", "WORKS LIVE", "即时生效（实时流）"),
        SoftMuteStepStatus.PassedOnReopen => L.T("РАБОТАЕТ ПРИ ЗАПУСКЕ КАМЕРЫ", "WORKS ON REOPEN", "重开相机生效"),
        SoftMuteStepStatus.BlockedAccessDenied => L.T("РАБОТАЕТ (доступ заблокирован системой)", "WORKS (OS blocked access)", "生效（系统拦截访问）"),
        SoftMuteStepStatus.FailedStillLive => L.T("не гасит кадр", "did not blank frames", "未遮蔽画面"),
        SoftMuteStepStatus.SkippedNoPermission => L.T("пропущено (нет прав/отмена UAC)", "skipped (no permission / UAC declined)", "跳过（无权限或取消 UAC）"),
        SoftMuteStepStatus.SkippedNotApplicable => L.T("не применимо для этой конфигурации", "not applicable", "不适用"),
        SoftMuteStepStatus.NotTested => L.T("не выполнялось", "not run", "未测试"),
        _ => L.T("ошибка проверки", "probe error", "检测出错")
    };

    private static string FormatStats(FrameLuminanceStats? stats)
        => stats is { SampledPixels: > 0 } s
            ? $" (luma={s.MeanLuma:F1}, max={s.MaxChannel}, std={s.StdDev:F1})"
            : string.Empty;

    private static string FormatReportText(CameraSoftMuteTestResult r)
    {
        var sb = new StringBuilder();
        sb.AppendLine(L.T("Камера: ", "Camera: ", "摄像头：") + (string.IsNullOrWhiteSpace(r.CameraName) ? "?" : r.CameraName));
        if (r.Baseline.SampledPixels > 0)
            sb.AppendLine(L.T("1. Базовый живой кадр: OK", "1. Baseline live frame: OK", "1. 基础实时画面：正常") + FormatStats(r.Baseline));
        else if (!string.IsNullOrWhiteSpace(r.ErrorDetail))
            sb.AppendLine(L.T("1. Базовый кадр: ошибка ", "1. Baseline frame: error ", "1. 基础画面：错误 ") + r.ErrorDetail);

        sb.AppendLine(L.T("2. Штатный драйвер (CameraStatus = 0): ", "2. Native driver (CameraStatus = 0): ", "2. 原生驱动 (CameraStatus = 0)：")
            + FormatStepStatus(r.NativeMftStatus) + FormatStats(r.NativeMftStats));

        string biosModelTag = string.IsNullOrWhiteSpace(r.TestedBiosModel) ? "" : $" [{r.TestedBiosModel}]";
        sb.AppendLine(L.T("3. Временное имя BIOS", "3. Temporary BIOS name", "3. 临时 BIOS 机型名") + biosModelTag + ": "
            + FormatStepStatus(r.BiosSpoofStatus) + FormatStats(r.BiosSpoofStats));

        if (r.MftChainFixStatus != SoftMuteStepStatus.SkippedNotApplicable)
        {
            sb.AppendLine(L.T("3б. Подключение multipinmft в цепочку MFT: ", "3b. multipinmft MFT chain binding: ", "3b. 接入 multipinmft 滤镜链：")
                + FormatStepStatus(r.MftChainFixStatus) + FormatStats(r.MftChainFixStats));
        }

        if (r.MftChainAndBiosStatus != SoftMuteStepStatus.SkippedNotApplicable)
        {
            sb.AppendLine(L.T("3в. Цепочка MFT + временное имя BIOS", "3c. MFT chain + temporary BIOS name", "3c. 滤镜链 + 临时 BIOS 机型名")
                + biosModelTag + ": "
                + FormatStepStatus(r.MftChainAndBiosStatus) + FormatStats(r.MftChainAndBiosStats));
        }

        sb.AppendLine(L.T("4. Приватность Windows (ConsentStore): ", "4. Windows Privacy (ConsentStore): ", "4. Windows 隐私拦截 (ConsentStore)：")
            + FormatStepStatus(r.WindowsPrivacyStatus));

        return sb.ToString();
    }

    private sealed unsafe class MfCameraSession : IDisposable
    {
        private const uint MfVersion = 0x00020070;
        private const uint MfStartupFull = 0;
        private const uint CoInitMultithreaded = 0;
        private const uint FirstVideoStream = 0xFFFFFFFC;
        private const uint StreamTickFlag = 0x100;

        private static readonly Guid IidMediaSource = new("279a808d-aec7-40c8-9c6b-a6b492c78a66");
        private static readonly Guid DevSourceTypeAttr = new("c60ac5fe-252a-478f-a0ef-bc8fa5f7cad3");
        private static readonly Guid VidCapGuid = new("8ac3587a-4ae7-42d8-99e0-0a6013eef90f");
        private static readonly Guid FriendlyNameAttr = new("60d0e559-52f8-4fa2-bbce-acdb34a8ec01");
        private static readonly Guid EnableVideoProcessingAttr = new("fb394f3d-ccf1-42ee-bbb3-f9b845d5681d");
        private static readonly Guid MtMajorType = new("48eba18e-f8c9-4687-bf11-0a74c9f96a8f");
        private static readonly Guid MtSubtype = new("f7e34c9a-42e8-4714-b74b-cb29d72c35e5");
        private static readonly Guid MediaTypeVideo = new("73646976-0000-0010-8000-00AA00389B71");
        private static readonly Guid VideoFormatRgb32 = new("00000016-0000-0010-8000-00AA00389B71");
        private static readonly Guid VideoFormatYuy2 = new("32595559-0000-0010-8000-00AA00389B71");

        private IntPtr _activate;
        private IntPtr _mediaSource;
        private IntPtr _sourceReader;
        private bool _mfStarted;
        private bool _comInitialized;
        private bool _useYuy2;
        private bool _disposed;

        private MfCameraSession(IntPtr activate, IntPtr mediaSource, IntPtr sourceReader, bool mfStarted, bool comInitialized, bool useYuy2)
        {
            _activate = activate;
            _mediaSource = mediaSource;
            _sourceReader = sourceReader;
            _mfStarted = mfStarted;
            _comInitialized = comInitialized;
            _useYuy2 = useYuy2;
        }

        public static bool TryOpen(out MfCameraSession? session, out string cameraName, out int hr)
        {
            session = null;
            cameraName = string.Empty;
            hr = 0;

            bool comInit = false;
            bool mfStarted = false;
            IntPtr enumAttrs = IntPtr.Zero;
            IntPtr ppDevices = IntPtr.Zero;
            uint count = 0;
            IntPtr selectedActivate = IntPtr.Zero;
            IntPtr mediaSource = IntPtr.Zero;
            IntPtr readerAttrs = IntPtr.Zero;
            IntPtr sourceReader = IntPtr.Zero;

            try
            {
                int coHr = CoInitializeEx(IntPtr.Zero, CoInitMultithreaded);
                if (coHr >= 0)
                    comInit = true;

                hr = MFStartup(MfVersion, MfStartupFull);
                if (hr < 0)
                    return false;
                mfStarted = true;

                hr = MFCreateAttributes(out enumAttrs, 1);
                if (hr < 0 || enumAttrs == IntPtr.Zero)
                    return false;

                Guid srcKey = DevSourceTypeAttr;
                Guid vidCap = VidCapGuid;
                hr = AttrSetGuid(enumAttrs, ref srcKey, ref vidCap);
                if (hr < 0)
                    return false;

                hr = MFEnumDeviceSources(enumAttrs, out ppDevices, out count);
                if (hr < 0 || count == 0 || ppDevices == IntPtr.Zero)
                {
                    if (hr >= 0)
                        hr = unchecked((int)0x80070490); // ERROR_NOT_FOUND
                    return false;
                }

                IntPtr* devices = (IntPtr*)ppDevices;
                int chosenIndex = -1;
                string firstName = string.Empty;

                for (uint i = 0; i < count; i++)
                {
                    string name = GetFriendlyName(devices[i]);
                    if (i == 0)
                        firstName = name;

                    if (chosenIndex < 0 && !CameraMuteController.IsIrBiometricCameraName(name))
                    {
                        chosenIndex = (int)i;
                        cameraName = name;
                    }
                }

                if (chosenIndex < 0)
                {
                    chosenIndex = 0;
                    cameraName = firstName;
                }

                selectedActivate = devices[chosenIndex];
                devices[chosenIndex] = IntPtr.Zero;

                for (uint i = 0; i < count; i++)
                {
                    if (devices[i] != IntPtr.Zero)
                    {
                        Marshal.Release(devices[i]);
                        devices[i] = IntPtr.Zero;
                    }
                }
                CoTaskMemFree(ppDevices);
                ppDevices = IntPtr.Zero;

                Guid iidSource = IidMediaSource;
                hr = ActivateObject(selectedActivate, ref iidSource, out mediaSource);
                if (hr < 0 || mediaSource == IntPtr.Zero)
                    return false;

                hr = MFCreateAttributes(out readerAttrs, 1);
                if (hr < 0 || readerAttrs == IntPtr.Zero)
                    return false;

                Guid vpKey = EnableVideoProcessingAttr;
                hr = AttrSetUint32(readerAttrs, ref vpKey, 1);
                if (hr < 0)
                    return false;

                hr = MFCreateSourceReaderFromMediaSource(mediaSource, readerAttrs, out sourceReader);
                if (hr < 0 || sourceReader == IntPtr.Zero)
                    return false;

                bool useYuy2 = false;
                hr = TrySetReaderVideoFormat(sourceReader, VideoFormatRgb32);
                if (hr < 0)
                {
                    int yuyHr = TrySetReaderVideoFormat(sourceReader, VideoFormatYuy2);
                    if (yuyHr < 0)
                    {
                        hr = yuyHr;
                        return false;
                    }
                    useYuy2 = true;
                    hr = yuyHr;
                }

                session = new MfCameraSession(selectedActivate, mediaSource, sourceReader, mfStarted, comInit, useYuy2);
                selectedActivate = IntPtr.Zero;
                mediaSource = IntPtr.Zero;
                sourceReader = IntPtr.Zero;
                mfStarted = false;
                comInit = false;
                return true;
            }
            finally
            {
                if (sourceReader != IntPtr.Zero) Marshal.Release(sourceReader);
                if (readerAttrs != IntPtr.Zero) Marshal.Release(readerAttrs);
                if (mediaSource != IntPtr.Zero)
                {
                    MediaSourceShutdown(mediaSource);
                    Marshal.Release(mediaSource);
                }
                if (selectedActivate != IntPtr.Zero)
                {
                    ActivateShutdownObject(selectedActivate);
                    Marshal.Release(selectedActivate);
                }
                if (ppDevices != IntPtr.Zero)
                {
                    IntPtr* devices = (IntPtr*)ppDevices;
                    for (uint i = 0; i < count; i++)
                    {
                        if (devices[i] != IntPtr.Zero)
                            Marshal.Release(devices[i]);
                    }
                    CoTaskMemFree(ppDevices);
                }
                if (enumAttrs != IntPtr.Zero) Marshal.Release(enumAttrs);
                if (mfStarted) MFShutdown();
                if (comInit) CoUninitialize();
            }
        }

        public bool TryCaptureStats(
            int warmupFrames,
            int maxReads,
            int timeoutMs,
            CancellationToken ct,
            out FrameLuminanceStats stats,
            out int hr)
        {
            stats = default;
            hr = 0;
            if (_disposed || _sourceReader == IntPtr.Zero)
                return false;

            var sw = Stopwatch.StartNew();
            FrameLuminanceStats lastValid = default;
            int validFrames = 0;

            for (int read = 0; read < maxReads && sw.ElapsedMilliseconds < timeoutMs; read++)
            {
                ct.ThrowIfCancellationRequested();

                hr = ReaderReadSample(
                    _sourceReader,
                    FirstVideoStream,
                    0,
                    out _,
                    out uint streamFlags,
                    out _,
                    out IntPtr sample);

                if (hr < 0)
                    return false;

                if (sample == IntPtr.Zero || (streamFlags & StreamTickFlag) != 0)
                {
                    if (sample != IntPtr.Zero)
                        Marshal.Release(sample);
                    continue;
                }

                try
                {
                    IntPtr buffer = IntPtr.Zero;
                    IntPtr rawData = IntPtr.Zero;
                    bool locked = false;
                    try
                    {
                        hr = SampleConvertToContiguousBuffer(sample, out buffer);
                        if (hr < 0 || buffer == IntPtr.Zero)
                            continue;

                        hr = BufferLock(buffer, out rawData, out _, out uint currentLen);
                        if (hr < 0 || rawData == IntPtr.Zero || currentLen == 0)
                            continue;
                        locked = true;

                        int safeLen = (int)Math.Min(currentLen, 1920 * 1080 * 4);
                        var span = new ReadOnlySpan<byte>((void*)rawData, safeLen);
                        lastValid = _useYuy2 ? AnalyzeYuy2Buffer(span) : AnalyzeRgb32Buffer(span);
                        if (lastValid.SampledPixels > 0)
                        {
                            validFrames++;
                            if (validFrames > warmupFrames)
                            {
                                stats = lastValid;
                                return true;
                            }
                        }
                    }
                    finally
                    {
                        if (locked && buffer != IntPtr.Zero)
                            _ = BufferUnlock(buffer);
                        if (buffer != IntPtr.Zero)
                            Marshal.Release(buffer);
                    }
                }
                finally
                {
                    Marshal.Release(sample);
                }
            }

            if (lastValid.SampledPixels > 0)
            {
                stats = lastValid;
                return true;
            }

            return false;
        }

        public void Dispose()
        {
            if (_disposed)
                return;
            _disposed = true;

            if (_sourceReader != IntPtr.Zero)
            {
                Marshal.Release(_sourceReader);
                _sourceReader = IntPtr.Zero;
            }
            if (_mediaSource != IntPtr.Zero)
            {
                MediaSourceShutdown(_mediaSource);
                Marshal.Release(_mediaSource);
                _mediaSource = IntPtr.Zero;
            }
            if (_activate != IntPtr.Zero)
            {
                ActivateShutdownObject(_activate);
                Marshal.Release(_activate);
                _activate = IntPtr.Zero;
            }
            if (_mfStarted)
            {
                MFShutdown();
                _mfStarted = false;
            }
            if (_comInitialized)
            {
                CoUninitialize();
                _comInitialized = false;
            }
        }

        private static int TrySetReaderVideoFormat(IntPtr sourceReader, Guid subType)
        {
            IntPtr mediaType = IntPtr.Zero;
            try
            {
                int hr = MFCreateMediaType(out mediaType);
                if (hr < 0 || mediaType == IntPtr.Zero)
                    return hr;

                Guid majorKey = MtMajorType;
                Guid majorVal = MediaTypeVideo;
                hr = AttrSetGuid(mediaType, ref majorKey, ref majorVal);
                if (hr < 0)
                    return hr;

                Guid subKey = MtSubtype;
                Guid subVal = subType;
                hr = AttrSetGuid(mediaType, ref subKey, ref subVal);
                if (hr < 0)
                    return hr;

                return ReaderSetCurrentMediaType(sourceReader, FirstVideoStream, IntPtr.Zero, mediaType);
            }
            finally
            {
                if (mediaType != IntPtr.Zero)
                    Marshal.Release(mediaType);
            }
        }

        private static string GetFriendlyName(IntPtr activate)
        {
            IntPtr pStr = IntPtr.Zero;
            try
            {
                Guid key = FriendlyNameAttr;
                if (AttrGetAllocatedString(activate, ref key, out pStr, out uint len) >= 0 && pStr != IntPtr.Zero)
                    return Marshal.PtrToStringUni(pStr, (int)len) ?? string.Empty;
            }
            catch
            {
            }
            finally
            {
                if (pStr != IntPtr.Zero)
                    CoTaskMemFree(pStr);
            }
            return string.Empty;
        }

        private static IntPtr GetVtableSlot(IntPtr comPtr, int index)
            => (*((IntPtr**)comPtr))[index];

        private static int AttrGetAllocatedString(IntPtr self, ref Guid guidKey, out IntPtr ppwszValue, out uint pcchLength)
        {
            var fn = (delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, uint*, int>)GetVtableSlot(self, 13);
            fixed (Guid* pKey = &guidKey)
            fixed (IntPtr* pVal = &ppwszValue)
            fixed (uint* pLen = &pcchLength)
                return fn(self, pKey, pVal, pLen);
        }

        private static int AttrSetUint32(IntPtr self, ref Guid guidKey, uint unValue)
        {
            var fn = (delegate* unmanaged[Stdcall]<IntPtr, Guid*, uint, int>)GetVtableSlot(self, 21);
            fixed (Guid* pKey = &guidKey)
                return fn(self, pKey, unValue);
        }

        private static int AttrSetGuid(IntPtr self, ref Guid guidKey, ref Guid guidValue)
        {
            var fn = (delegate* unmanaged[Stdcall]<IntPtr, Guid*, Guid*, int>)GetVtableSlot(self, 24);
            fixed (Guid* pKey = &guidKey)
            fixed (Guid* pVal = &guidValue)
                return fn(self, pKey, pVal);
        }

        private static int ActivateObject(IntPtr self, ref Guid riid, out IntPtr ppv)
        {
            var fn = (delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, int>)GetVtableSlot(self, 33);
            fixed (Guid* pIid = &riid)
            fixed (IntPtr* pOut = &ppv)
                return fn(self, pIid, pOut);
        }

        private static int ActivateShutdownObject(IntPtr self)
        {
            var fn = (delegate* unmanaged[Stdcall]<IntPtr, int>)GetVtableSlot(self, 34);
            return fn(self);
        }

        private static int MediaSourceShutdown(IntPtr self)
        {
            var fn = (delegate* unmanaged[Stdcall]<IntPtr, int>)GetVtableSlot(self, 12);
            return fn(self);
        }

        private static int ReaderSetCurrentMediaType(IntPtr self, uint streamIndex, IntPtr reserved, IntPtr mediaType)
        {
            var fn = (delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr, IntPtr, int>)GetVtableSlot(self, 7);
            return fn(self, streamIndex, reserved, mediaType);
        }

        private static int ReaderReadSample(
            IntPtr self,
            uint streamIndex,
            uint controlFlags,
            out uint actualStreamIndex,
            out uint streamFlags,
            out long timestamp,
            out IntPtr sample)
        {
            var fn = (delegate* unmanaged[Stdcall]<IntPtr, uint, uint, uint*, uint*, long*, IntPtr*, int>)GetVtableSlot(self, 9);
            fixed (uint* pActual = &actualStreamIndex)
            fixed (uint* pFlags = &streamFlags)
            fixed (long* pTs = &timestamp)
            fixed (IntPtr* pSample = &sample)
                return fn(self, streamIndex, controlFlags, pActual, pFlags, pTs, pSample);
        }

        private static int SampleConvertToContiguousBuffer(IntPtr self, out IntPtr buffer)
        {
            var fn = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)GetVtableSlot(self, 41);
            fixed (IntPtr* pBuf = &buffer)
                return fn(self, pBuf);
        }

        private static int BufferLock(IntPtr self, out IntPtr data, out uint maxLength, out uint currentLength)
        {
            var fn = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, uint*, uint*, int>)GetVtableSlot(self, 3);
            fixed (IntPtr* pData = &data)
            fixed (uint* pMax = &maxLength)
            fixed (uint* pCur = &currentLength)
                return fn(self, pData, pMax, pCur);
        }

        private static int BufferUnlock(IntPtr self)
        {
            var fn = (delegate* unmanaged[Stdcall]<IntPtr, int>)GetVtableSlot(self, 4);
            return fn(self);
        }

        [DllImport("ole32.dll")]
        private static extern int CoInitializeEx(IntPtr pvReserved, uint dwCoInit);

        [DllImport("ole32.dll")]
        private static extern void CoUninitialize();

        [DllImport("ole32.dll")]
        private static extern void CoTaskMemFree(IntPtr pv);

        [DllImport("mfplat.dll")]
        private static extern int MFStartup(uint version, uint dwFlags);

        [DllImport("mfplat.dll")]
        private static extern int MFShutdown();

        [DllImport("mfplat.dll")]
        private static extern int MFCreateAttributes(out IntPtr ppMFAttributes, uint cInitialSize);

        [DllImport("mfplat.dll")]
        private static extern int MFCreateMediaType(out IntPtr ppMFType);

        [DllImport("mf.dll")]
        private static extern int MFEnumDeviceSources(IntPtr pAttributes, out IntPtr pppSourceActivate, out uint pcSourceActivate);

        [DllImport("mfreadwrite.dll")]
        private static extern int MFCreateSourceReaderFromMediaSource(IntPtr pMediaSource, IntPtr pAttributes, out IntPtr ppSourceReader);
    }
}
