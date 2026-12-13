using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Net.Http;
using System.Text;
using System.Text.Json;

namespace MagicTray;

internal readonly record struct TranslatedOverlayBox(
    string OriginalText,
    string TranslatedText,
    RectangleF Bounds,
    Color BackgroundColor,
    Color TextColor);

/// <summary>
/// Поверхностный переводчик текста на снимке экрана строго по нажатию кнопки пользователя:
/// - ноль фонового трафика;
/// - никогда не отправляет скриншот (передаются только распознанные локальным Windows OCR строки текста);
/// - вычисляет фоновый и контрастный цвета под каждой строкой и аккуратно вписывает перевод поверх оригинала.
/// </summary>
internal static class ScreenTranslateService
{
    private const int MaxBatchChars = 2200;
    private const int MaxBatchLines = 40;

    private static readonly HttpClient Http = CreateHttpClient();

    private static HttpClient CreateHttpClient()
    {
        var client = new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(10)
        };
        client.DefaultRequestHeaders.TryAddWithoutValidation(
            "User-Agent",
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) MagicTray/1.0");
        return client;
    }

    internal static bool ContainsCjk(string? text)
    {
        if (string.IsNullOrEmpty(text))
            return false;
        foreach (char c in text)
        {
            if (c is (>= '\u4E00' and <= '\u9FFF') or (>= '\u3400' and <= '\u4DBF'))
                return true;
        }
        return false;
    }

    internal static bool ShouldTranslateLine(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return false;

        int letters = 0;
        foreach (char c in text)
        {
            if (c is (>= '\u4E00' and <= '\u9FFF') or (>= '\u3400' and <= '\u4DBF'))
                return true;
            if (char.IsLetter(c))
            {
                letters++;
                if (letters >= 2)
                    return true;
            }
        }
        return false;
    }

    internal static string NormalizeTargetLang(string? targetLang) =>
        targetLang?.Trim().ToLowerInvariant() switch
        {
            "en" => "en",
            "zh" or "zh-cn" or "zh-hans" or "zh-hans-cn" => "zh-CN",
            _ => "ru"
        };

    internal static bool IsEffectivelySameText(string? a, string? b)
    {
        static string Compact(string? s)
        {
            if (string.IsNullOrWhiteSpace(s))
                return "";
            var sb = new StringBuilder(s.Length);
            foreach (char ch in s)
            {
                if (char.IsLetterOrDigit(ch))
                    sb.Append(char.ToLowerInvariant(ch));
            }
            return sb.ToString();
        }

        string ca = Compact(a);
        string cb = Compact(b);
        return ca.Length > 0 && string.Equals(ca, cb, StringComparison.Ordinal);
    }

    internal static (Color Fill, Color Border, Color Text) BuildReadableCardPalette(
        Color sampledBg,
        bool opaqueForTransparencyKey)
    {
        double luma = 0.299 * sampledBg.R + 0.587 * sampledBg.G + 0.114 * sampledBg.B;
        if (luma < 140)
        {
            return (
                Color.FromArgb(opaqueForTransparencyKey ? 255 : 250, 15, 22, 36),
                Color.FromArgb(opaqueForTransparencyKey ? 255 : 215, 72, 175, 255),
                Color.FromArgb(255, 248, 251, 255));
        }

        return (
            Color.FromArgb(opaqueForTransparencyKey ? 255 : 252, 250, 252, 255),
            Color.FromArgb(opaqueForTransparencyKey ? 255 : 200, 58, 104, 172),
            Color.FromArgb(255, 16, 22, 34));
    }

    internal static string ParseGoogleTranslateResponse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return "";

        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Array || doc.RootElement.GetArrayLength() == 0)
                return "";

            var first = doc.RootElement[0];
            if (first.ValueKind != JsonValueKind.Array)
                return "";

            var sb = new StringBuilder();
            foreach (var segment in first.EnumerateArray())
            {
                if (segment.ValueKind == JsonValueKind.Array && segment.GetArrayLength() > 0)
                {
                    var piece = segment[0];
                    if (piece.ValueKind == JsonValueKind.String)
                        sb.Append(piece.GetString());
                }
            }
            return sb.ToString();
        }
        catch
        {
            return "";
        }
    }

    internal static Color SampleEdgeBackgroundColor(Bitmap bmp, RectangleF bounds)
    {
        if (bmp is null || bmp.Width <= 0 || bmp.Height <= 0)
            return Color.FromArgb(24, 28, 36);

        int x0 = Math.Clamp((int)MathF.Floor(bounds.Left), 0, bmp.Width - 1);
        int y0 = Math.Clamp((int)MathF.Floor(bounds.Top), 0, bmp.Height - 1);
        int x1 = Math.Clamp((int)MathF.Ceiling(bounds.Right), x0 + 1, bmp.Width - 1);
        int y1 = Math.Clamp((int)MathF.Ceiling(bounds.Bottom), y0 + 1, bmp.Height - 1);

        int topY = Math.Max(0, y0 - 2);
        int botY = Math.Min(bmp.Height - 1, y1 + 2);
        int leftX = Math.Max(0, x0 - 2);
        int rightX = Math.Min(bmp.Width - 1, x1 + 2);

        var reds = new List<byte>(40);
        var greens = new List<byte>(40);
        var blues = new List<byte>(40);

        void AddSample(int sx, int sy)
        {
            var c = bmp.GetPixel(sx, sy);
            reds.Add(c.R);
            greens.Add(c.G);
            blues.Add(c.B);
        }

        int stepX = Math.Max(1, (x1 - x0) / 10);
        for (int x = x0; x <= x1; x += stepX)
        {
            AddSample(x, topY);
            AddSample(x, botY);
        }

        int stepY = Math.Max(1, (y1 - y0) / 5);
        for (int y = y0; y <= y1; y += stepY)
        {
            AddSample(leftX, y);
            AddSample(rightX, y);
        }

        if (reds.Count == 0)
            return bmp.GetPixel(x0, y0);

        reds.Sort();
        greens.Sort();
        blues.Sort();
        int mid = reds.Count / 2;
        return Color.FromArgb(reds[mid], greens[mid], blues[mid]);
    }

    internal static Color PickContrastingTextColor(Color background)
    {
        double luma = 0.299 * background.R + 0.587 * background.G + 0.114 * background.B;
        return luma < 140
            ? Color.FromArgb(245, 248, 252)
            : Color.FromArgb(20, 24, 32);
    }

    internal static async Task<(bool Ok, string[] Translations, string? Error)> TranslateBatchStringsAsync(
        IReadOnlyList<string> lines,
        string targetLang,
        CancellationToken ct = default)
    {
        if (lines is null || lines.Count == 0)
            return (true, [], null);

        string normalizedLang = NormalizeTargetLang(targetLang);
        var translatedTexts = new string[lines.Count];

        try
        {
            int idx = 0;
            while (idx < lines.Count)
            {
                ct.ThrowIfCancellationRequested();

                var batchIndices = new List<int>(MaxBatchLines);
                var batchInputs = new List<string>(MaxBatchLines);
                int chars = 0;

                while (idx < lines.Count && batchIndices.Count < MaxBatchLines)
                {
                    string cleanLine = (lines[idx] ?? "").Replace('\r', ' ').Replace('\n', ' ').Trim();
                    int projected = chars + cleanLine.Length + (batchInputs.Count > 0 ? 1 : 0);
                    if (batchInputs.Count > 0 && projected > MaxBatchChars)
                        break;

                    batchIndices.Add(idx);
                    batchInputs.Add(cleanLine);
                    chars = projected;
                    idx++;
                }

                string joined = string.Join("\n", batchInputs);
                string batchTranslated = await RequestTranslationAsync(joined, normalizedLang, ct).ConfigureAwait(false);
                string[] split = batchTranslated.Replace("\r\n", "\n").Split('\n');

                if (split.Length == batchInputs.Count)
                {
                    for (int i = 0; i < batchIndices.Count; i++)
                    {
                        string tr = split[i].Trim();
                        translatedTexts[batchIndices[i]] = string.IsNullOrEmpty(tr) ? batchInputs[i] : tr;
                    }
                }
                else
                {
                    using var gate = new SemaphoreSlim(4, 4);
                    var tasks = new Task[batchIndices.Count];
                    for (int i = 0; i < batchIndices.Count; i++)
                    {
                        int localIdx = batchIndices[i];
                        string localSrc = batchInputs[i];
                        tasks[i] = Task.Run(async () =>
                        {
                            await gate.WaitAsync(ct).ConfigureAwait(false);
                            try
                            {
                                string single = await RequestTranslationAsync(localSrc, normalizedLang, ct).ConfigureAwait(false);
                                string clean = single.Replace('\r', ' ').Replace('\n', ' ').Trim();
                                translatedTexts[localIdx] = string.IsNullOrEmpty(clean) ? localSrc : clean;
                            }
                            finally
                            {
                                gate.Release();
                            }
                        }, ct);
                    }
                    await Task.WhenAll(tasks).ConfigureAwait(false);
                }
            }

            return (true, translatedTexts, null);
        }
        catch (OperationCanceledException)
        {
            return (false, [], L.T("Перевод отменён.", "Translation cancelled.", "翻译已取消。"));
        }
        catch (Exception ex)
        {
            AppLog.Error("ScreenTranslateService.TranslateBatchStringsAsync failed", ex);
            return (false, [], L.T(
                $"Не удалось выполнить перевод: {ex.Message}",
                $"Translation failed: {ex.Message}",
                $"翻译失败：{ex.Message}"));
        }
    }

    internal static async Task<(bool Ok, List<TranslatedOverlayBox> Boxes, string? Error)> TranslateOcrLinesAsync(
        Bitmap source,
        IReadOnlyList<OcrLineBox> ocrLines,
        string targetLang,
        CancellationToken ct = default)
    {
        if (ocrLines is null || ocrLines.Count == 0)
            return (true, [], null);

        var candidates = new List<OcrLineBox>(ocrLines.Count);
        var texts = new List<string>(ocrLines.Count);
        foreach (var line in ocrLines)
        {
            if (ShouldTranslateLine(line.Text))
            {
                candidates.Add(line);
                texts.Add(line.Text);
            }
        }

        if (candidates.Count == 0)
            return (true, [], null);

        var (ok, translatedTexts, err) = await TranslateBatchStringsAsync(texts, targetLang, ct).ConfigureAwait(false);
        if (!ok)
            return (false, [], err);

        var boxes = new List<TranslatedOverlayBox>(candidates.Count);
        for (int i = 0; i < candidates.Count; i++)
        {
            var srcLine = candidates[i];
            string tr = i < translatedTexts.Length && !string.IsNullOrEmpty(translatedTexts[i])
                ? translatedTexts[i]
                : srcLine.Text;
            if (IsEffectivelySameText(srcLine.Text, tr))
                continue;
            var bg = SampleEdgeBackgroundColor(source, srcLine.Bounds);
            var fg = PickContrastingTextColor(bg);
            boxes.Add(new TranslatedOverlayBox(srcLine.Text, tr, srcLine.Bounds, bg, fg));
        }
        return (true, boxes, null);
    }

    private static async Task<string> RequestTranslationAsync(string text, string targetLang, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(text))
            return "";

        string url = $"https://translate.googleapis.com/translate_a/single?client=gtx&sl=auto&tl={Uri.EscapeDataString(targetLang)}&dt=t";
        using var content = new FormUrlEncodedContent([new KeyValuePair<string, string>("q", text)]);
        using var response = await Http.PostAsync(url, content, ct).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        string json = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        return ParseGoogleTranslateResponse(json);
    }

    internal static void DrawTranslatedOverlay(
        Graphics g,
        Bitmap screenshot,
        IReadOnlyList<TranslatedOverlayBox> boxes,
        Size canvasSize)
    {
        g.DrawImage(
            screenshot,
            new Rectangle(0, 0, canvasSize.Width, canvasSize.Height),
            new Rectangle(0, 0, screenshot.Width, screenshot.Height),
            GraphicsUnit.Pixel);
        // Лёгкое затемнение фона отделяет переводные карточки от пёстрых сайтов и интерфейсов.
        using (var veil = new SolidBrush(Color.FromArgb(62, 6, 10, 18)))
            g.FillRectangle(veil, 0, 0, canvasSize.Width, canvasSize.Height);
        DrawTranslatedBoxesOnly(g, boxes, canvasSize, opaqueForTransparencyKey: false);
    }

    internal static void DrawTranslatedBoxesOnly(
        Graphics g,
        IReadOnlyList<TranslatedOverlayBox> boxes,
        Size canvasSize,
        bool opaqueForTransparencyKey = false)
    {
        if (boxes is null || boxes.Count == 0)
            return;

        g.SmoothingMode = opaqueForTransparencyKey ? SmoothingMode.None : SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

        using var sf = new StringFormat(StringFormatFlags.LineLimit)
        {
            Alignment = StringAlignment.Near,
            LineAlignment = StringAlignment.Center,
            Trimming = StringTrimming.EllipsisCharacter
        };

        for (int i = 0; i < boxes.Count; i++)
        {
            var box = boxes[i];
            if (string.IsNullOrWhiteSpace(box.TranslatedText))
                continue;

            float padX = 6f;
            float padY = 3f;
            float px = Math.Max(2f, box.Bounds.Left - padX);
            float py = Math.Max(2f, box.Bounds.Top - padY);
            float pw = Math.Max(28f, box.Bounds.Width + padX * 2f);
            pw = Math.Min(pw, Math.Max(28f, canvasSize.Width - px - 2f));

            // Строго GraphicsUnit.Pixel, чтобы на 150%/200% DPI шрифт соответствовал пикселям рамки OCR 1:1.
            float fontPx = Math.Clamp(box.Bounds.Height * 0.78f, 12f, 44f);
            string fontFamily = ContainsCjk(box.TranslatedText) ? "Microsoft YaHei UI" : "Segoe UI";
            Font? fittedFont = null;

            try
            {
                fittedFont = new Font(fontFamily, fontPx, FontStyle.Bold, GraphicsUnit.Pixel);
                var measured = g.MeasureString(box.TranslatedText, fittedFont, int.MaxValue, StringFormat.GenericTypographic);

                if (measured.Width > pw - padX * 2f)
                {
                    float maxExpandedWidth = Math.Min(
                        Math.Max(pw, canvasSize.Width - px - 4f),
                        Math.Max(pw * 1.45f, pw + 90f));

                    float safeRightLimit = FindRightColumnLimit(boxes, i, py, py + box.Bounds.Height + padY * 2f, px + maxExpandedWidth);
                    float allowedWidth = Math.Max(pw, safeRightLimit - px);
                    if (measured.Width <= allowedWidth - padX * 2f)
                    {
                        pw = Math.Max(pw, measured.Width + padX * 2f);
                    }
                    else
                    {
                        pw = Math.Min(allowedWidth, Math.Max(pw, measured.Width + padX * 2f));
                        float scale = (pw - padX * 2f) / Math.Max(1f, measured.Width);
                        float newPx = Math.Max(11f, fontPx * scale);
                        if (newPx < fontPx - 0.5f)
                        {
                            fittedFont.Dispose();
                            fittedFont = new Font(fontFamily, newPx, FontStyle.Bold, GraphicsUnit.Pixel);
                            measured = g.MeasureString(box.TranslatedText, fittedFont, int.MaxValue, StringFormat.GenericTypographic);
                        }
                    }
                }

                float ph = Math.Max(box.Bounds.Height + padY * 2f, measured.Height + padY * 2f);
                ph = Math.Min(ph, Math.Max(16f, canvasSize.Height - py - 2f));

                var patchRect = new RectangleF(px, py, pw, ph);
                var (fillColor, borderColor, textColor) = BuildReadableCardPalette(box.BackgroundColor, opaqueForTransparencyKey);

                using var fillBrush = new SolidBrush(fillColor);
                using var borderPen = new Pen(borderColor, opaqueForTransparencyKey ? 1.5f : 1.25f);
                using var textBrush = new SolidBrush(textColor);

                if (opaqueForTransparencyKey)
                {
                    g.FillRectangle(fillBrush, patchRect);
                    g.DrawRectangle(borderPen, patchRect.X, patchRect.Y, patchRect.Width, patchRect.Height);
                }
                else
                {
                    var shadowRect = new RectangleF(patchRect.X + 1.5f, patchRect.Y + 2f, patchRect.Width, patchRect.Height);
                    using var shadowPath = CreateRoundedRectPath(shadowRect, 5f);
                    using var shadowBrush = new SolidBrush(Color.FromArgb(95, 0, 0, 0));
                    g.FillPath(shadowBrush, shadowPath);

                    using var path = CreateRoundedRectPath(patchRect, 5f);
                    g.FillPath(fillBrush, path);
                    g.DrawPath(borderPen, path);
                }

                var textRect = new RectangleF(patchRect.X + 4f, patchRect.Y, Math.Max(12f, patchRect.Width - 8f), patchRect.Height);
                g.DrawString(box.TranslatedText, fittedFont, textBrush, textRect, sf);
            }
            finally
            {
                fittedFont?.Dispose();
            }
        }
    }

    private static float FindRightColumnLimit(
        IReadOnlyList<TranslatedOverlayBox> boxes,
        int currentIndex,
        float topY,
        float bottomY,
        float desiredRight)
    {
        float currentRight = boxes[currentIndex].Bounds.Right;
        float limit = desiredRight;
        for (int j = 0; j < boxes.Count; j++)
        {
            if (j == currentIndex)
                continue;

            var other = boxes[j].Bounds;
            bool verticalOverlap = other.Top < bottomY - 2f && other.Bottom > topY + 2f;
            if (verticalOverlap && other.Left >= currentRight - 2f && other.Left - 6f < limit)
                limit = Math.Max(currentRight + 2f, other.Left - 6f);
        }
        return limit;
    }

    private static GraphicsPath CreateRoundedRectPath(RectangleF rect, float radius)
    {
        var path = new GraphicsPath();
        float d = Math.Min(radius * 2f, Math.Min(rect.Width, rect.Height));
        if (d <= 0.5f)
        {
            path.AddRectangle(rect);
            return path;
        }

        path.AddArc(rect.Left, rect.Top, d, d, 180, 90);
        path.AddArc(rect.Right - d, rect.Top, d, d, 270, 90);
        path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0, 90);
        path.AddArc(rect.Left, rect.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }
}
