using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using VaultClip.Crypto;
using VaultClip.Models;

namespace VaultClip.Services;

public static partial class ContentClassifier
{
    private static readonly Regex HexColorRegex = new(
        @"^#(?:[0-9A-Fa-f]{3}|[0-9A-Fa-f]{6}|[0-9A-Fa-f]{8})$",
        RegexOptions.Compiled);

    private static readonly Regex RgbColorRegex = new(
        @"^rgba?\(\s*(\d{1,3})\s*,\s*(\d{1,3})\s*,\s*(\d{1,3})(?:\s*,\s*[\d.]+)?\s*\)$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex SecretRegex = new(
        @"(-----BEGIN [A-Z0-9 ]*PRIVATE KEY-----|sk-[A-Za-z0-9\-_]{20,}|sk-proj-[A-Za-z0-9\-_]{20,}|ghp_[A-Za-z0-9]{30,}|github_pat_[A-Za-z0-9_]{30,}|glpat-[A-Za-z0-9\-_]{20,}|xox[baprs]-[A-Za-z0-9\-]{20,}|AKIA[0-9A-Z]{16}|AIza[0-9A-Za-z\-_]{35}|eyJ[A-Za-z0-9\-_]{10,}\.eyJ[A-Za-z0-9\-_]{10,}\.[A-Za-z0-9\-_]{10,}|Bearer\s+[A-Za-z0-9\-_\.=]{24,})",
        RegexOptions.Compiled);

    private static readonly Regex CardRegex = new(
        @"\b(?:\d[ -]*?){13,19}\b",
        RegexOptions.Compiled);

    private static readonly Regex CodeHintsRegex = new(
        @"(^\s*(?:using|import|export|from|const|let|var|function|def|class|struct|enum|interface|public|private|protected|namespace|package|SELECT|INSERT|UPDATE|DELETE|CREATE|ALTER|#include|func|fn|impl)\b|=>|\{\s*$|;\s*$|</[a-zA-Z][\w-]*>|^\s*\{[\s\S]*""[\w-]+""\s*:)",
        RegexOptions.Compiled | RegexOptions.Multiline);

    public static ClipKind ClassifyText(string text, out string? normalizedColorHex)
    {
        normalizedColorHex = null;
        var trimmed = text.Trim();
        if (trimmed.Length == 0) return ClipKind.Text;

        // Color detection
        if (trimmed.Length <= 32)
        {
            if (HexColorRegex.IsMatch(trimmed))
            {
                normalizedColorHex = NormalizeHex(trimmed);
                return ClipKind.Color;
            }
            var rgb = RgbColorRegex.Match(trimmed);
            if (rgb.Success &&
                int.TryParse(rgb.Groups[1].Value, out int r) && r <= 255 &&
                int.TryParse(rgb.Groups[2].Value, out int g) && g <= 255 &&
                int.TryParse(rgb.Groups[3].Value, out int b) && b <= 255)
            {
                normalizedColorHex = $"#{r:X2}{g:X2}{b:X2}";
                return ClipKind.Color;
            }
        }

        // URL detection (single-line URL)
        if (!trimmed.Contains('\n') && !trimmed.Contains(' ') && trimmed.Length <= 2048)
        {
            if (Uri.TryCreate(trimmed, UriKind.Absolute, out var uri) &&
                (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == "ftp" || uri.Scheme == "mailto"))
            {
                return ClipKind.Link;
            }
        }

        // JSON check
        if ((trimmed.StartsWith('{') && trimmed.EndsWith('}')) || (trimmed.StartsWith('[') && trimmed.EndsWith(']')))
        {
            if (trimmed.Contains(':') || trimmed.Contains(',')) return ClipKind.Code;
        }

        // Code heuristics
        if (trimmed.Length >= 8)
        {
            var matches = CodeHintsRegex.Matches(trimmed.Length > 4000 ? trimmed[..4000] : trimmed);
            if (matches.Count >= 2 || (trimmed.Contains('\n') && matches.Count >= 1 && (trimmed.Contains('{') || trimmed.Contains('(') || trimmed.Contains("=>"))))
                return ClipKind.Code;
        }

        return ClipKind.Text;
    }

    public static bool IsLikelySensitive(string text)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length < 12) return false;
        var sample = text.Length > 8000 ? text[..8000] : text;

        if (SecretRegex.IsMatch(sample)) return true;

        // Password-like key=value in short text
        if (sample.Length < 400 &&
            (sample.Contains("password=", StringComparison.OrdinalIgnoreCase) ||
             sample.Contains("pwd=", StringComparison.OrdinalIgnoreCase) ||
             sample.Contains("secret=", StringComparison.OrdinalIgnoreCase) ||
             sample.Contains("api_key=", StringComparison.OrdinalIgnoreCase) ||
             sample.Contains("apikey=", StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        // Luhn check for credit card numbers (only in short strings to avoid false positives on huge dumps)
        if (sample.Length <= 120)
        {
            foreach (Match m in CardRegex.Matches(sample))
            {
                var digits = new StringBuilder(20);
                foreach (char ch in m.Value)
                {
                    if (char.IsDigit(ch)) digits.Append(ch);
                }
                if (digits.Length >= 13 && digits.Length <= 19 && PassesLuhn(digits.ToString()))
                    return true;
            }
        }

        return false;
    }

    public static string BuildPreview(string? text, bool maskSensitive, bool isSensitive, int maxChars = 180)
    {
        if (isSensitive && maskSensitive)
            return "••••••••••••••••  (Sensitive · Encrypted)";

        if (string.IsNullOrEmpty(text)) return string.Empty;

        var sb = new StringBuilder(Math.Min(text.Length, maxChars));
        bool lastWasSpace = false;
        int len = Math.Min(text.Length, maxChars * 2);

        for (int i = 0; i < len && sb.Length < maxChars; i++)
        {
            char c = text[i];
            if (c == '\r') continue;
            if (c == '\n' || c == '\t')
            {
                if (sb.Length > 0 && !lastWasSpace)
                {
                    sb.Append(c == '\n' ? " ↵ " : " ");
                    lastWasSpace = true;
                }
                continue;
            }
            if (c == ' ')
            {
                if (sb.Length > 0 && !lastWasSpace)
                {
                    sb.Append(' ');
                    lastWasSpace = true;
                }
                continue;
            }
            if (!char.IsControl(c))
            {
                sb.Append(c);
                lastWasSpace = false;
            }
        }

        var result = sb.ToString().Trim();
        if (text.Length > maxChars && result.Length >= maxChars - 1)
            result = result.TrimEnd() + "…";
        return result;
    }

    public static string ComputePayloadHash(ClipPayload payload)
    {
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

        void FeedTag(string tag) => sha.AppendData(Encoding.UTF8.GetBytes(tag));
        void FeedText(string tag, string? s)
        {
            if (s == null) return;
            FeedTag(tag);
            sha.AppendData(Encoding.UTF8.GetBytes(s));
        }

        FeedText("TXT:", payload.Text);
        FeedText("HTM:", payload.Html);
        FeedText("RTF:", payload.Rtf);
        if (payload.ImagePng != null && payload.ImagePng.Length > 0)
        {
            FeedTag("IMG:");
            sha.AppendData(payload.ImagePng);
        }
        if (payload.Files != null && payload.Files.Count > 0)
        {
            FeedTag("FIL:");
            foreach (var f in payload.Files)
            {
                sha.AppendData(Encoding.UTF8.GetBytes(f));
                sha.AppendData(new byte[] { 0 });
            }
            sha.AppendData(BitConverter.GetBytes(payload.DropEffect));
        }
        if (payload.ExtraFormats != null && payload.ExtraFormats.Count > 0)
        {
            foreach (var kv in payload.ExtraFormats.OrderBy(k => k.Key, StringComparer.Ordinal))
            {
                FeedTag("EXT:" + kv.Key + ":");
                sha.AppendData(kv.Value);
            }
        }

        return Convert.ToHexString(sha.GetHashAndReset()).ToLowerInvariant();
    }

    public static int CountLines(string? text)
    {
        if (string.IsNullOrEmpty(text)) return 0;
        int lines = 1;
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] == '\n') lines++;
        }
        return lines;
    }

    public static string BuildFilePreview(IReadOnlyList<string> files)
    {
        if (files.Count == 0) return string.Empty;
        if (files.Count == 1)
        {
            var name = Path.GetFileName(files[0]);
            return string.IsNullOrEmpty(name) ? files[0] : name;
        }
        var first = Path.GetFileName(files[0]);
        return $"{files.Count} items · {first} +{files.Count - 1} more";
    }

    private static string NormalizeHex(string hex)
    {
        if (hex.Length == 4)
            return $"#{hex[1]}{hex[1]}{hex[2]}{hex[2]}{hex[3]}{hex[3]}".ToUpperInvariant();
        return hex.ToUpperInvariant();
    }

    private static bool PassesLuhn(string digits)
    {
        int sum = 0;
        bool alt = false;
        for (int i = digits.Length - 1; i >= 0; i--)
        {
            int n = digits[i] - '0';
            if (alt)
            {
                n *= 2;
                if (n > 9) n -= 9;
            }
            sum += n;
            alt = !alt;
        }
        return sum > 0 && sum % 10 == 0;
    }
}
