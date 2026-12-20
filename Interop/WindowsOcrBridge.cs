using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace MagicTray;

internal readonly record struct OcrLineBox(string Text, RectangleF Bounds);
internal readonly record struct OcrWordBox(string Text, RectangleF Bounds, int LineIndex);
internal readonly record struct PreparedOcrBitmap(Bitmap Bitmap, float ScaleX, float ScaleY, int PadX, int PadY);

/// <summary>
/// Прямой офлайн-мост к встроенному в Windows 10/11 движку распознавания текста
/// (Windows.Media.Ocr.OcrEngine) через combase.dll без сторонних библиотек и сетевых запросов.
/// </summary>
internal static unsafe class WindowsOcrBridge
{
    private const string OcrEngineRuntimeClass = "Windows.Media.Ocr.OcrEngine";
    private const string SoftwareBitmapRuntimeClass = "Windows.Graphics.Imaging.SoftwareBitmap";
    private const string BufferRuntimeClass = "Windows.Storage.Streams.Buffer";
    private const string LanguageRuntimeClass = "Windows.Globalization.Language";
    private const int BitmapPixelFormatBgra8 = 87;

    private static readonly Guid IidIOcrEngineStatics = new("5bffa85a-3384-3540-9940-699120d428a8");
    private static readonly Guid IidIOcrEngine = new("5a14bc41-5b76-3140-b680-8825562683ac");
    private static readonly Guid IidIOcrResult = new("9bd235b2-175b-3d6a-92e2-388c206e2f63");
    private static readonly Guid IidIOcrLine = new("0043a16f-e31f-3a24-899c-d444bd088124");
    private static readonly Guid IidIOcrWord = new("3c2a477a-5cd9-3525-ba2a-23d1e0a68a1d");
    private static readonly Guid IidISoftwareBitmapStatics = new("df0385db-672f-4a9d-806e-c2442f343e86");
    private static readonly Guid IidIBufferFactory = new("71af914d-c10f-484b-bc50-14bc623b3a27");
    private static readonly Guid IidIBuffer = new("905a0fe0-bc53-11df-8c49-001e4fc686da");
    private static readonly Guid IidIBufferByteAccess = new("905a0fef-bc53-11df-8c49-001e4fc686da");
    private static readonly Guid IidILanguageFactory = new("9b0252ac-0c27-44f8-b792-9793fb66c63e");
    private static readonly Guid IidIAsyncInfo = new("00000036-0000-0000-c000-000000000046");

    [StructLayout(LayoutKind.Sequential)]
    private struct WinRtRect
    {
        public float X;
        public float Y;
        public float Width;
        public float Height;
    }

    [DllImport("combase.dll")]
    private static extern int RoInitialize(int initType);

    [DllImport("combase.dll")]
    private static extern void RoUninitialize();

    [DllImport("combase.dll")]
    private static extern int RoGetActivationFactory(IntPtr activatableClassId, ref Guid iid, out IntPtr factory);

    [DllImport("combase.dll", CharSet = CharSet.Unicode)]
    private static extern int WindowsCreateString(string? sourceString, uint length, out IntPtr hstring);

    [DllImport("combase.dll")]
    private static extern int WindowsDeleteString(IntPtr hstring);

    [DllImport("combase.dll")]
    private static extern IntPtr WindowsGetStringRawBuffer(IntPtr hstring, out uint length);

    internal static bool IsLanguageSupported(string? languageTag)
    {
        if (string.IsNullOrWhiteSpace(languageTag))
            return false;

        try
        {
            return RunOnSta(() =>
            {
                using var ro = EnsureRoInit();
                IntPtr ocrStatics = GetActivationFactory(OcrEngineRuntimeClass, IidIOcrEngineStatics);
                if (ocrStatics == IntPtr.Zero)
                    return false;
                try
                {
                    return IsLanguageSupportedSta(ocrStatics, languageTag);
                }
                finally
                {
                    ReleaseCom(ocrStatics);
                }
            });
        }
        catch
        {
            return false;
        }
    }

    internal static string? ResolveChineseOcrTag()
    {
        string[] tags = ["zh-Hans-CN", "zh-Hans", "zh-CN"];
        foreach (string tag in tags)
        {
            if (IsLanguageSupported(tag))
                return tag;
        }
        return null;
    }

    internal static bool HasChineseOcrSupport() => ResolveChineseOcrTag() is not null;

    internal static bool PromptInstallChineseOcrPack(IWin32Window? owner = null)
    {
        var answer = MessageBox.Show(
            owner,
            L.T(
                "В вашей Windows сейчас не установлен языковой пакет распознавания китайского текста (Windows OCR, ~25 МБ).\n\n" +
                "Установить официальный компонент Windows «Language.OCR~~~zh-CN~0.0.1.0» прямо сейчас (потребуется подтверждение администратора UAC)?\n\n" +
                "После завершения установки в открывшемся окне перезапустите «Обведи и найди».",
                "Chinese text recognition pack (Windows OCR, ~25 MB) is not installed on this PC.\n\n" +
                "Install the official Windows capability \"Language.OCR~~~zh-CN~0.0.1.0\" now (requires Administrator confirmation)?",
                "当前 Windows 系统未安装中文文字识别包（Windows OCR，约 25 MB）。\n\n" +
                "是否立即安装官方组件“Language.OCR~~~zh-CN~0.0.1.0”（需要管理员权限）？"),
            "MagicTray",
            MessageBoxButtons.YesNo,
            MessageBoxIcon.Question);

        if (answer != DialogResult.Yes)
            return false;

        try
        {
            Process.Start(new ProcessStartInfo("dism.exe", "/Online /Add-Capability /CapabilityName:Language.OCR~~~zh-CN~0.0.1.0")
            {
                UseShellExecute = true,
                Verb = "runas"
            });
            return true;
        }
        catch (Exception ex)
        {
            AppLog.Error("PromptInstallChineseOcrPack failed", ex);
            return false;
        }
    }

    internal static (bool Ok, string Text, string? Error) RecognizeBitmap(Bitmap source, string? languageTag = null)
    {
        if (source is null || source.Width < 2 || source.Height < 2)
            return (false, "", L.T("Выделена слишком маленькая область.", "Selected area is too small.", "选区过小。"));

        try
        {
            var prepared = PrepareBitmapWithPaddingForOcr(source);
            using (prepared.Bitmap)
                return RunOnSta(() => RecognizePreparedBitmapSta(prepared.Bitmap, languageTag));
        }
        catch (Exception ex)
        {
            AppLog.Error("WindowsOcrBridge.RecognizeBitmap failed", ex);
            return (false, "", ex.Message);
        }
    }

    internal static (bool Ok, List<OcrLineBox> Lines, string? Error) RecognizeLinesWithBounds(Bitmap source, string? languageTag = null)
    {
        if (source is null || source.Width < 2 || source.Height < 2)
            return (false, [], L.T("Выделена слишком маленькая область.", "Selected area is too small.", "选区过小。"));

        try
        {
            var prepared = PrepareBitmapWithPaddingForOcr(source);
            using (prepared.Bitmap)
            {
                return RunOnSta(() => RecognizePreparedLinesWithBoundsSta(
                    prepared.Bitmap, source.Width, source.Height,
                    prepared.ScaleX, prepared.ScaleY, prepared.PadX, prepared.PadY, languageTag));
            }
        }
        catch (Exception ex)
        {
            AppLog.Error("WindowsOcrBridge.RecognizeLinesWithBounds failed", ex);
            return (false, [], ex.Message);
        }
    }

    internal static (bool Ok, List<OcrWordBox> Words, string Text, string? Error) RecognizeWordsWithBounds(Bitmap source, string? languageTag = null)
    {
        if (source is null || source.Width < 2 || source.Height < 2)
            return (false, [], "", L.T("Выделена слишком маленькая область.", "Selected area is too small.", "选区过小。"));

        try
        {
            var prepared = PrepareBitmapWithPaddingForOcr(source);
            using (prepared.Bitmap)
            {
                return RunOnSta(() => RecognizePreparedWordsWithBoundsSta(
                    prepared.Bitmap, source.Width, source.Height,
                    prepared.ScaleX, prepared.ScaleY, prepared.PadX, prepared.PadY, languageTag));
            }
        }
        catch (Exception ex)
        {
            AppLog.Error("WindowsOcrBridge.RecognizeWordsWithBounds failed", ex);
            return (false, [], "", ex.Message);
        }
    }

    internal static string SelectOcrWordsText(IReadOnlyList<OcrWordBox> words, int startIdx, int endIdx)
    {
        if (words.Count == 0 || startIdx < 0 || endIdx < 0)
            return string.Empty;

        int lo = Math.Clamp(Math.Min(startIdx, endIdx), 0, words.Count - 1);
        int hi = Math.Clamp(Math.Max(startIdx, endIdx), 0, words.Count - 1);
        var sb = new System.Text.StringBuilder();
        int prevLine = -1;
        for (int i = lo; i <= hi; i++)
        {
            string token = words[i].Text;
            if (string.IsNullOrWhiteSpace(token))
                continue;
            if (sb.Length > 0)
                sb.Append(words[i].LineIndex != prevLine ? Environment.NewLine : " ");
            sb.Append(token.Trim());
            prevLine = words[i].LineIndex;
        }
        return sb.ToString();
    }

    internal static int HitTestOcrWord(IReadOnlyList<OcrWordBox> words, PointF pt, float pad = 4f)
    {
        for (int i = 0; i < words.Count; i++)
        {
            var r = words[i].Bounds;
            r.Inflate(pad, pad);
            if (r.Contains(pt))
                return i;
        }
        return -1;
    }

    internal static int HitTestOcrWordOrNearest(IReadOnlyList<OcrWordBox> words, PointF pt, float pad = 4f)
    {
        int exact = HitTestOcrWord(words, pt, pad);
        if (exact >= 0 || words.Count == 0)
            return exact;

        int bestIdx = 0;
        float bestScore = float.MaxValue;
        for (int i = 0; i < words.Count; i++)
        {
            var r = words[i].Bounds;
            float dx = pt.X < r.Left ? r.Left - pt.X : (pt.X > r.Right ? pt.X - r.Right : 0f);
            float dy = pt.Y < r.Top ? r.Top - pt.Y : (pt.Y > r.Bottom ? pt.Y - r.Bottom : 0f);
            // Bias slightly toward staying on the same horizontal line while dragging.
            float score = dy * dy * 4f + dx * dx;
            if (score < bestScore)
            {
                bestScore = score;
                bestIdx = i;
            }
        }
        return bestIdx;
    }

    internal static RectangleF MapPreparedRectToSourceRect(
        float rx,
        float ry,
        float rw,
        float rh,
        int sourceWidth,
        int sourceHeight,
        float scaleX,
        float scaleY,
        int padX,
        int padY)
    {
        float sx = Math.Clamp((rx - padX) * scaleX, 0f, Math.Max(0f, sourceWidth - 1f));
        float sy = Math.Clamp((ry - padY) * scaleY, 0f, Math.Max(0f, sourceHeight - 1f));
        float ex = Math.Clamp((rx + rw - padX) * scaleX, sx + 1f, sourceWidth);
        float ey = Math.Clamp((ry + rh - padY) * scaleY, sy + 1f, sourceHeight);
        return new RectangleF(sx, sy, Math.Max(0f, ex - sx), Math.Max(0f, ey - sy));
    }

    private static Color SampleBorderColor(Bitmap source)
    {
        int w = Math.Max(1, source.Width);
        int h = Math.Max(1, source.Height);
        int steps = Math.Clamp(Math.Min(w, h), 1, 8);
        long r = 0, g = 0, b = 0, count = 0;

        void Sample(int x, int y)
        {
            var c = source.GetPixel(Math.Clamp(x, 0, w - 1), Math.Clamp(y, 0, h - 1));
            r += c.R;
            g += c.G;
            b += c.B;
            count++;
        }

        for (int i = 0; i < steps; i++)
        {
            int px = steps == 1 ? 0 : (int)Math.Round(i * (w - 1.0) / (steps - 1));
            int py = steps == 1 ? 0 : (int)Math.Round(i * (h - 1.0) / (steps - 1));
            Sample(px, 0);
            Sample(px, h - 1);
            Sample(0, py);
            Sample(w - 1, py);
        }

        return count == 0
            ? Color.White
            : Color.FromArgb(255, (int)(r / count), (int)(g / count), (int)(b / count));
    }

    internal static PreparedOcrBitmap PrepareBitmapWithPaddingForOcr(Bitmap source)
    {
        const int maxDim = 2400;
        bool isSmall = source.Width < 640 || source.Height < 220;
        int contentW = source.Width;
        int contentH = source.Height;

        // Small UI text recognizes much better after 2x bicubic upscale plus border padding.
        if (isSmall && contentW * 2 <= maxDim && contentH * 2 <= maxDim)
        {
            contentW *= 2;
            contentH *= 2;
        }
        else if (contentW > maxDim || contentH > maxDim)
        {
            double scale = Math.Min((double)maxDim / contentW, (double)maxDim / contentH);
            contentW = Math.Max(2, (int)Math.Round(contentW * scale));
            contentH = Math.Max(2, (int)Math.Round(contentH * scale));
        }

        int pad = isSmall ? 16 : 8;
        var dst = new Bitmap(contentW + pad * 2, contentH + pad * 2, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(dst);
        g.Clear(SampleBorderColor(source));
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.SmoothingMode = SmoothingMode.HighQuality;
        g.DrawImage(source, pad, pad, contentW, contentH);
        float scaleX = (float)source.Width / contentW;
        float scaleY = (float)source.Height / contentH;
        return new PreparedOcrBitmap(dst, scaleX, scaleY, pad, pad);
    }

    internal static Bitmap PrepareBitmapForOcr(Bitmap source) => PrepareBitmapWithPaddingForOcr(source).Bitmap;

    private static (bool Ok, T Result, string? Error) ExecuteOcrResultSta<T>(
        Bitmap bmp,
        string? languageTag,
        Func<IntPtr, (bool Ok, T Result, string? Error)> reader)
    {
        using var ro = EnsureRoInit();

        IntPtr ocrStatics = GetActivationFactory(OcrEngineRuntimeClass, IidIOcrEngineStatics);
        if (ocrStatics == IntPtr.Zero)
            return (false, default!, L.T("Служба Windows OCR недоступна в этой системе.", "Windows OCR is unavailable on this system.", "此系统不支持 Windows OCR。"));

        try
        {
            IntPtr engine = CreateOcrEngine(ocrStatics, languageTag, out string? missingLangError);
            if (engine == IntPtr.Zero)
                return (false, default!, missingLangError ?? L.T("Не найден языковой пакет распознавания Windows OCR.", "Windows OCR language pack was not found.", "未找到 Windows OCR 语言包。"));

            try
            {
                IntPtr softwareBmp = CreateSoftwareBitmapFromBgra32(bmp);
                if (softwareBmp == IntPtr.Zero)
                    return (false, default!, L.T("Не удалось подготовить кадр для OCR.", "Could not create SoftwareBitmap for OCR.", "无法创建 OCR 图像帧。"));

                try
                {
                    // IOcrEngine: slot 6 = RecognizeAsync(SoftwareBitmap*, out IAsyncOperation<OcrResult>*)
                    var recognizeFn = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr*, int>)Vtbl(engine)[6];
                    IntPtr asyncOp = IntPtr.Zero;
                    int hr = recognizeFn(engine, softwareBmp, &asyncOp);
                    if (hr != 0 || asyncOp == IntPtr.Zero)
                        return (false, default!, $"OCR RecognizeAsync HRESULT=0x{hr:X8}");

                    try
                    {
                        if (!TryAwaitAsyncOp(asyncOp, out IntPtr ocrResultObj) || ocrResultObj == IntPtr.Zero)
                            return (false, default!, L.T("Таймаут распознавания текста.", "OCR timed out.", "文字识别超时。"));

                        try
                        {
                            IntPtr resIface = QueryInterfacePtr(ocrResultObj, IidIOcrResult);
                            if (resIface == IntPtr.Zero)
                                return (false, default!, "QueryInterface(IOcrResult) failed");

                            try
                            {
                                return reader(resIface);
                            }
                            finally
                            {
                                ReleaseCom(resIface);
                            }
                        }
                        finally
                        {
                            ReleaseCom(ocrResultObj);
                        }
                    }
                    finally
                    {
                        ReleaseCom(asyncOp);
                    }
                }
                finally
                {
                    ReleaseCom(softwareBmp);
                }
            }
            finally
            {
                ReleaseCom(engine);
            }
        }
        finally
        {
            ReleaseCom(ocrStatics);
        }
    }

    private static (bool Ok, string Text, string? Error) RecognizePreparedBitmapSta(Bitmap bmp, string? languageTag)
    {
        return ExecuteOcrResultSta(bmp, languageTag, resIface =>
        {
            // IOcrResult: slot 6 = get_Lines, slot 7 = get_TextAngle, slot 8 = get_Text(HSTRING*)
            var getTextFn = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)Vtbl(resIface)[8];
            IntPtr hText = IntPtr.Zero;
            int hrText = getTextFn(resIface, &hText);
            if (hrText != 0)
                return (false, "", $"IOcrResult.get_Text HRESULT=0x{hrText:X8}");

            try
            {
                string text = (HStringToString(hText) ?? "").Trim();
                return (true, text, null);
            }
            finally
            {
                if (hText != IntPtr.Zero)
                    _ = WindowsDeleteString(hText);
            }
        });
    }

    private static (bool Ok, List<OcrWordBox> Words, string Text, string? Error) RecognizePreparedWordsWithBoundsSta(
        Bitmap bmp,
        int sourceWidth,
        int sourceHeight,
        float scaleX,
        float scaleY,
        int padX,
        int padY,
        string? languageTag)
    {
        var result = ExecuteOcrResultSta(bmp, languageTag, resIface =>
        {
            var (ok, _, words, fullText, err) = ExtractOcrLinesAndWordsSta(resIface, sourceWidth, sourceHeight, scaleX, scaleY, padX, padY, includeWords: true);
            return (ok, (Words: words, Text: fullText), err);
        });
        return result.Ok
            ? (true, result.Result.Words, result.Result.Text, null)
            : (false, [], "", result.Error);
    }

    private static (bool Ok, List<OcrLineBox> Lines, string? Error) RecognizePreparedLinesWithBoundsSta(
        Bitmap bmp,
        int sourceWidth,
        int sourceHeight,
        float scaleX,
        float scaleY,
        int padX,
        int padY,
        string? languageTag)
    {
        var result = ExecuteOcrResultSta(bmp, languageTag, resIface =>
        {
            var (ok, lines, _, _, err) = ExtractOcrLinesAndWordsSta(resIface, sourceWidth, sourceHeight, scaleX, scaleY, padX, padY, includeWords: false);
            return (ok, lines, err);
        });
        return result.Ok ? result : (false, result.Result ?? [], result.Error);
    }

    private static (bool Ok, List<OcrLineBox> Lines, List<OcrWordBox> Words, string Text, string? Error) ExtractOcrLinesAndWordsSta(
        IntPtr resIface,
        int sourceWidth,
        int sourceHeight,
        float scaleX,
        float scaleY,
        int padX,
        int padY,
        bool includeWords)
    {
        var linesOutput = new List<OcrLineBox>();
        var wordsOutput = new List<OcrWordBox>();
        var textSb = includeWords ? new System.Text.StringBuilder() : null;

        // IOcrResult: slot 6 = get_Lines(out IVectorView<OcrLine>*)
        var getLinesFn = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)Vtbl(resIface)[6];
        IntPtr linesVec = IntPtr.Zero;
        int hrLines = getLinesFn(resIface, &linesVec);
        if (hrLines != 0 || linesVec == IntPtr.Zero)
            return (false, linesOutput, wordsOutput, "", $"IOcrResult.get_Lines HRESULT=0x{hrLines:X8}");

        try
        {
            // IVectorView<T>: slot 6 = GetAt(uint, out T), slot 7 = get_Size(out uint)
            var getLineSizeFn = (delegate* unmanaged[Stdcall]<IntPtr, uint*, int>)Vtbl(linesVec)[7];
            var getLineAtFn = (delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)Vtbl(linesVec)[6];
            uint lineCount = 0;
            int hrSize = getLineSizeFn(linesVec, &lineCount);
            if (hrSize != 0)
                return (false, linesOutput, wordsOutput, "", $"IVectorView<OcrLine>.get_Size HRESULT=0x{hrSize:X8}");

            linesOutput.Capacity = (int)Math.Min(lineCount, 512);
            int logicalLineIdx = 0;
            for (uint i = 0; i < lineCount; i++)
            {
                IntPtr lineObj = IntPtr.Zero;
                if (getLineAtFn(linesVec, i, &lineObj) != 0 || lineObj == IntPtr.Zero)
                    continue;

                try
                {
                    IntPtr lineIface = QueryInterfacePtr(lineObj, IidIOcrLine);
                    if (lineIface == IntPtr.Zero)
                        continue;

                    try
                    {
                        // IOcrLine: slot 6 = get_Words(out IVectorView<OcrWord>*), slot 7 = get_Text(out HSTRING*)
                        var getLineTextFn = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)Vtbl(lineIface)[7];
                        IntPtr hLineText = IntPtr.Zero;
                        string lineText = "";
                        if (getLineTextFn(lineIface, &hLineText) == 0 && hLineText != IntPtr.Zero)
                        {
                            try
                            {
                                lineText = (HStringToString(hLineText) ?? "").Trim();
                            }
                            finally
                            {
                                _ = WindowsDeleteString(hLineText);
                            }
                        }

                        if (string.IsNullOrWhiteSpace(lineText))
                            continue;

                        if (textSb is not null)
                        {
                            if (textSb.Length > 0)
                                textSb.AppendLine();
                            textSb.Append(lineText);
                        }

                        var getWordsFn = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)Vtbl(lineIface)[6];
                        IntPtr wordsVec = IntPtr.Zero;
                        if (getWordsFn(lineIface, &wordsVec) != 0 || wordsVec == IntPtr.Zero)
                            continue;

                        try
                        {
                            var getWordSizeFn = (delegate* unmanaged[Stdcall]<IntPtr, uint*, int>)Vtbl(wordsVec)[7];
                            var getWordAtFn = (delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)Vtbl(wordsVec)[6];
                            uint wordCount = 0;
                            if (getWordSizeFn(wordsVec, &wordCount) != 0 || wordCount == 0)
                                continue;

                            float minX = float.MaxValue;
                            float minY = float.MaxValue;
                            float maxX = float.MinValue;
                            float maxY = float.MinValue;
                            bool hasRect = false;

                            for (uint w = 0; w < wordCount; w++)
                            {
                                IntPtr wordObj = IntPtr.Zero;
                                if (getWordAtFn(wordsVec, w, &wordObj) != 0 || wordObj == IntPtr.Zero)
                                    continue;

                                try
                                {
                                    IntPtr wordIface = QueryInterfacePtr(wordObj, IidIOcrWord);
                                    if (wordIface == IntPtr.Zero)
                                        continue;

                                    try
                                    {
                                        // IOcrWord: slot 6 = get_BoundingRect(out WinRtRect*), slot 7 = get_Text(out HSTRING*)
                                        var getRectFn = (delegate* unmanaged[Stdcall]<IntPtr, WinRtRect*, int>)Vtbl(wordIface)[6];
                                        WinRtRect rect = default;
                                        if (getRectFn(wordIface, &rect) == 0 && rect.Width > 0f && rect.Height > 0f)
                                        {
                                            if (rect.X < minX) minX = rect.X;
                                            if (rect.Y < minY) minY = rect.Y;
                                            if (rect.X + rect.Width > maxX) maxX = rect.X + rect.Width;
                                            if (rect.Y + rect.Height > maxY) maxY = rect.Y + rect.Height;
                                            hasRect = true;

                                            if (includeWords)
                                            {
                                                var getWordTextFn = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)Vtbl(wordIface)[7];
                                                IntPtr hWordText = IntPtr.Zero;
                                                string wordText = "";
                                                if (getWordTextFn(wordIface, &hWordText) == 0 && hWordText != IntPtr.Zero)
                                                {
                                                    try { wordText = (HStringToString(hWordText) ?? "").Trim(); }
                                                    finally { _ = WindowsDeleteString(hWordText); }
                                                }
                                                if (!string.IsNullOrWhiteSpace(wordText))
                                                {
                                                    var mappedWord = MapPreparedRectToSourceRect(rect.X, rect.Y, rect.Width, rect.Height, sourceWidth, sourceHeight, scaleX, scaleY, padX, padY);
                                                    if (mappedWord.Width > 1f && mappedWord.Height > 1f)
                                                        wordsOutput.Add(new OcrWordBox(wordText, mappedWord, logicalLineIdx));
                                                }
                                            }
                                        }
                                    }
                                    finally
                                    {
                                        ReleaseCom(wordIface);
                                    }
                                }
                                finally
                                {
                                    ReleaseCom(wordObj);
                                }
                            }

                            if (!hasRect)
                                continue;

                            var mappedLine = MapPreparedRectToSourceRect(minX, minY, maxX - minX, maxY - minY, sourceWidth, sourceHeight, scaleX, scaleY, padX, padY);
                            if (mappedLine.Width > 1f && mappedLine.Height > 1f)
                                linesOutput.Add(new OcrLineBox(lineText, mappedLine));
                            logicalLineIdx++;
                        }
                        finally
                        {
                            ReleaseCom(wordsVec);
                        }
                    }
                    finally
                    {
                        ReleaseCom(lineIface);
                    }
                }
                finally
                {
                    ReleaseCom(lineObj);
                }
            }

            return (true, linesOutput, wordsOutput, textSb?.ToString() ?? "", null);
        }
        finally
        {
            ReleaseCom(linesVec);
        }
    }

    private static bool IsChineseTag(string? tag) =>
        !string.IsNullOrWhiteSpace(tag) &&
        tag.StartsWith("zh", StringComparison.OrdinalIgnoreCase);

    private static bool IsLanguageSupportedSta(IntPtr ocrStatics, string languageTag)
    {
        IntPtr langFactory = GetActivationFactory(LanguageRuntimeClass, IidILanguageFactory);
        if (langFactory == IntPtr.Zero)
            return false;

        try
        {
            if (WindowsCreateString(languageTag, (uint)languageTag.Length, out IntPtr hTag) != 0)
                return false;

            try
            {
                var createLangFn = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr*, int>)Vtbl(langFactory)[6];
                IntPtr langObj = IntPtr.Zero;
                if (createLangFn(langFactory, hTag, &langObj) != 0 || langObj == IntPtr.Zero)
                    return false;

                try
                {
                    // IOcrEngineStatics: slot 8 = IsLanguageSupported(ILanguage*, out BOOLEAN*)
                    var isSupFn = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, byte*, int>)Vtbl(ocrStatics)[8];
                    byte supported = 0;
                    return isSupFn(ocrStatics, langObj, &supported) == 0 && supported != 0;
                }
                finally
                {
                    ReleaseCom(langObj);
                }
            }
            finally
            {
                _ = WindowsDeleteString(hTag);
            }
        }
        finally
        {
            ReleaseCom(langFactory);
        }
    }

    private static IntPtr TryCreateFromExactTagSta(IntPtr ocrStatics, string languageTag)
    {
        IntPtr engine = IntPtr.Zero;
        IntPtr langFactory = GetActivationFactory(LanguageRuntimeClass, IidILanguageFactory);
        if (langFactory == IntPtr.Zero)
            return IntPtr.Zero;

        try
        {
            if (WindowsCreateString(languageTag, (uint)languageTag.Length, out IntPtr hTag) == 0)
            {
                try
                {
                    // ILanguageFactory: slot 6 = CreateLanguage(HSTRING, out ILanguage*)
                    var createLangFn = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr*, int>)Vtbl(langFactory)[6];
                    IntPtr langObj = IntPtr.Zero;
                    if (createLangFn(langFactory, hTag, &langObj) == 0 && langObj != IntPtr.Zero)
                    {
                        try
                        {
                            // IOcrEngineStatics: slot 9 = TryCreateFromLanguage(ILanguage*, out IOcrEngine*)
                            var fromLangFn = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr*, int>)Vtbl(ocrStatics)[9];
                            _ = fromLangFn(ocrStatics, langObj, &engine);
                        }
                        finally
                        {
                            ReleaseCom(langObj);
                        }
                    }
                }
                finally
                {
                    _ = WindowsDeleteString(hTag);
                }
            }
        }
        finally
        {
            ReleaseCom(langFactory);
        }

        return engine;
    }

    private static IntPtr CreateOcrEngine(IntPtr ocrStatics, string? languageTag, out string? missingLangError)
    {
        missingLangError = null;
        IntPtr engine = IntPtr.Zero;

        if (IsChineseTag(languageTag))
        {
            string[] zhCandidates = ["zh-Hans-CN", "zh-Hans", "zh-CN"];
            foreach (string tag in zhCandidates)
            {
                engine = TryCreateFromExactTagSta(ocrStatics, tag);
                if (engine != IntPtr.Zero)
                    break;
            }

            if (engine == IntPtr.Zero)
            {
                missingLangError = L.T(
                    "В Windows не установлен китайский пакет распознавания текста (Language.OCR~~~zh-CN). Нажмите «OCR: 中文», чтобы установить его.",
                    "Chinese Windows OCR pack (Language.OCR~~~zh-CN) is not installed. Click \"OCR: 中文\" to install it.",
                    "未安装中文 Windows OCR 包（Language.OCR~~~zh-CN）。点击“OCR：中文”安装。");
                return IntPtr.Zero;
            }
        }
        else if (!string.IsNullOrWhiteSpace(languageTag) && !languageTag.Equals("auto", StringComparison.OrdinalIgnoreCase))
        {
            engine = TryCreateFromExactTagSta(ocrStatics, languageTag);
        }

        if (engine == IntPtr.Zero)
        {
            // IOcrEngineStatics: slot 10 = TryCreateFromUserProfileLanguages(out IOcrEngine*)
            var fromProfileFn = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)Vtbl(ocrStatics)[10];
            _ = fromProfileFn(ocrStatics, &engine);
        }

        if (engine == IntPtr.Zero)
            return IntPtr.Zero;

        IntPtr checkedEngine = QueryInterfacePtr(engine, IidIOcrEngine);
        ReleaseCom(engine);
        return checkedEngine;
    }

    private static IntPtr CreateSoftwareBitmapFromBgra32(Bitmap bmp)
    {
        int width = bmp.Width;
        int height = bmp.Height;
        uint rowBytes = (uint)(width * 4);
        uint totalBytes = rowBytes * (uint)height;

        IntPtr bufFactory = GetActivationFactory(BufferRuntimeClass, IidIBufferFactory);
        IntPtr sbStatics = GetActivationFactory(SoftwareBitmapRuntimeClass, IidISoftwareBitmapStatics);
        if (bufFactory == IntPtr.Zero || sbStatics == IntPtr.Zero)
        {
            ReleaseCom(bufFactory);
            ReleaseCom(sbStatics);
            return IntPtr.Zero;
        }

        try
        {
            // IBufferFactory: slot 6 = Create(uint capacity, out IBuffer*)
            var createBufFn = (delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)Vtbl(bufFactory)[6];
            IntPtr ibuf = IntPtr.Zero;
            if (createBufFn(bufFactory, totalBytes, &ibuf) != 0 || ibuf == IntPtr.Zero)
                return IntPtr.Zero;

            try
            {
                IntPtr byteAccess = QueryInterfacePtr(ibuf, IidIBufferByteAccess);
                if (byteAccess == IntPtr.Zero)
                    return IntPtr.Zero;

                try
                {
                    // IBufferByteAccess: slot 3 = Buffer(out byte**)
                    var getPtrFn = (delegate* unmanaged[Stdcall]<IntPtr, byte**, int>)Vtbl(byteAccess)[3];
                    byte* dstPtr = null;
                    if (getPtrFn(byteAccess, &dstPtr) != 0 || dstPtr is null)
                        return IntPtr.Zero;

                    var rect = new Rectangle(0, 0, width, height);
                    BitmapData data = bmp.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
                    try
                    {
                        byte* srcBase = (byte*)data.Scan0;
                        int srcStride = data.Stride;
                        for (int y = 0; y < height; y++)
                        {
                            Buffer.MemoryCopy(
                                srcBase + (long)y * srcStride,
                                dstPtr + (long)y * rowBytes,
                                rowBytes,
                                rowBytes);
                        }
                    }
                    finally
                    {
                        bmp.UnlockBits(data);
                    }
                }
                finally
                {
                    ReleaseCom(byteAccess);
                }

                // IBuffer: slot 8 = put_Length(uint)
                var putLenFn = (delegate* unmanaged[Stdcall]<IntPtr, uint, int>)Vtbl(ibuf)[8];
                if (putLenFn(ibuf, totalBytes) != 0)
                    return IntPtr.Zero;

                // ISoftwareBitmapStatics: slot 9 = CreateCopyFromBuffer(IBuffer*, BitmapPixelFormat, int w, int h, out SoftwareBitmap*)
                var createSbFn = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int, int, int, IntPtr*, int>)Vtbl(sbStatics)[9];
                IntPtr softBmp = IntPtr.Zero;
                return createSbFn(sbStatics, ibuf, BitmapPixelFormatBgra8, width, height, &softBmp) == 0
                    ? softBmp
                    : IntPtr.Zero;
            }
            finally
            {
                ReleaseCom(ibuf);
            }
        }
        finally
        {
            ReleaseCom(sbStatics);
            ReleaseCom(bufFactory);
        }
    }

    private static bool TryAwaitAsyncOp(IntPtr asyncOp, out IntPtr resultObj)
    {
        resultObj = IntPtr.Zero;
        if (!WaitForAsyncInfo(asyncOp))
            return false;

        var getResFn = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)Vtbl(asyncOp)[8];
        IntPtr tmp = IntPtr.Zero;
        if (getResFn(asyncOp, &tmp) != 0 || tmp == IntPtr.Zero)
            return false;

        resultObj = tmp;
        return true;
    }

    private static bool WaitForAsyncInfo(IntPtr asyncObj)
    {
        IntPtr asyncInfo = QueryInterfacePtr(asyncObj, IidIAsyncInfo);
        if (asyncInfo == IntPtr.Zero)
            return false;
        try
        {
            var getStatusFn = (delegate* unmanaged[Stdcall]<IntPtr, int*, int>)Vtbl(asyncInfo)[7];
            long deadline = Environment.TickCount64 + 4_000;
            while (Environment.TickCount64 < deadline)
            {
                int status = 0;
                if (getStatusFn(asyncInfo, &status) != 0)
                    return false;
                if (status == 1)
                    return true;
                if (status is 2 or 3)
                    return false;
                Thread.Sleep(5);
            }
            return false;
        }
        finally
        {
            ReleaseCom(asyncInfo);
        }
    }

    private static IntPtr GetActivationFactory(string runtimeClass, in Guid iid)
    {
        if (WindowsCreateString(runtimeClass, (uint)runtimeClass.Length, out IntPtr hCls) != 0)
            return IntPtr.Zero;
        try
        {
            Guid local = iid;
            int hr = RoGetActivationFactory(hCls, ref local, out IntPtr factory);
            return hr == 0 ? factory : IntPtr.Zero;
        }
        finally
        {
            _ = WindowsDeleteString(hCls);
        }
    }

    private static IntPtr QueryInterfacePtr(IntPtr obj, in Guid iid)
    {
        if (obj == IntPtr.Zero)
            return IntPtr.Zero;
        Guid local = iid;
        return Marshal.QueryInterface(obj, in local, out IntPtr ppv) == 0 ? ppv : IntPtr.Zero;
    }

    private static void ReleaseCom(IntPtr ptr)
    {
        if (ptr != IntPtr.Zero)
            Marshal.Release(ptr);
    }

    private static void** Vtbl(IntPtr comPtr) => *(void***)comPtr;

    private static string? HStringToString(IntPtr hstr)
    {
        if (hstr == IntPtr.Zero)
            return null;
        IntPtr raw = WindowsGetStringRawBuffer(hstr, out uint len);
        return raw == IntPtr.Zero || len == 0 ? "" : Marshal.PtrToStringUni(raw, (int)len);
    }

    private readonly struct RoInitScope(bool shouldUninit) : IDisposable
    {
        public void Dispose()
        {
            if (shouldUninit)
                RoUninitialize();
        }
    }

    private static RoInitScope EnsureRoInit()
    {
        int hr = RoInitialize(0);
        return hr is 0 or 1 ? new RoInitScope(true) : new RoInitScope(false);
    }

    private static T RunOnSta<T>(Func<T> func)
    {
        if (Thread.CurrentThread.GetApartmentState() == ApartmentState.STA)
            return func();

        T? result = default;
        Exception? captured = null;
        var thread = new Thread(() =>
        {
            try { result = func(); }
            catch (Exception ex) { captured = ex; }
        })
        {
            IsBackground = true
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (captured is not null)
            throw captured;
        return result!;
    }
}
