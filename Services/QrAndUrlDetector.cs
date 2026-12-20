// Copyright (c) MagicTray Contributors. Licensed under GPL-3.0.
using System.Drawing;
using System.Text.RegularExpressions;

namespace MagicTray;

internal sealed record QrDetectionResult(string Payload, string? SafeHttpUrl);

internal interface IQrPayloadDecoder
{
    string? TryDecode(Bitmap bitmap);
}

internal static partial class QrAndUrlDetector
{
    internal static IQrPayloadDecoder? CustomQrDecoder { get; set; }

    [GeneratedRegex(@"https?://[^\s<>""'\]\)]+", RegexOptions.IgnoreCase, matchTimeoutMilliseconds: 250)]
    private static partial Regex HttpUrlRegex();

    internal static string? ExtractFirstSafeHttpUrl(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;

        try
        {
            foreach (Match match in HttpUrlRegex().Matches(text))
            {
                string candidate = match.Value.TrimEnd('.', ',', ';', ':', '!', '?', ')', ']', '}', '\u00BB', '\u201D');
                if (candidate.Length == 0 || ContainsControlChars(candidate))
                    continue;

                if (Uri.TryCreate(candidate, UriKind.Absolute, out var uri)
                    && (uri.Scheme.Equals(Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase)
                        || uri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
                    && !string.IsNullOrWhiteSpace(uri.Host))
                {
                    return uri.AbsoluteUri;
                }
            }
        }
        catch (RegexMatchTimeoutException)
        {
        }
        return null;
    }

    internal static QrDetectionResult? TryDecodeQr(Bitmap? bitmap)
    {
        var decoder = CustomQrDecoder;
        if (bitmap is null || decoder is null)
            return null;

        try
        {
            string? raw = decoder.TryDecode(bitmap);
            if (string.IsNullOrWhiteSpace(raw))
                return null;
            string payload = raw.Trim();
            return new QrDetectionResult(payload, ExtractFirstSafeHttpUrl(payload));
        }
        catch
        {
            return null;
        }
    }

    private static bool ContainsControlChars(string value)
    {
        foreach (char c in value)
        {
            if (char.IsControl(c))
                return true;
        }
        return false;
    }
}
