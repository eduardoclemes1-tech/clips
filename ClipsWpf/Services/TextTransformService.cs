using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using Clips.Models;

namespace Clips.Services;

public static class TextTransformService
{
    private static readonly Regex HexColorRegex = new(
        @"^#?([0-9A-Fa-f]{6}|[0-9A-Fa-f]{3}|[0-9A-Fa-f]{8})$",
        RegexOptions.Compiled);

    private static readonly Regex RgbColorRegex = new(
        @"^rgba?\(\s*(\d{1,3})\s*,\s*(\d{1,3})\s*,\s*(\d{1,3})(?:\s*,\s*[\d.]+)?\s*\)$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex CodeIndicatorsRegex = new(
        @"(\{\s*$|\}\s*$|;\s*$|=>|function\s+\w+|public\s+(class|static|async)|import\s+[\w\{\*]|const\s+\w+\s*=|def\s+\w+\(|SELECT\s+.+\s+FROM\s+|<\w+[^>]*>.*</\w+>)",
        RegexOptions.Compiled | RegexOptions.Multiline | RegexOptions.IgnoreCase);

    private static readonly HashSet<string> TrackingParams = new(StringComparer.OrdinalIgnoreCase)
    {
        "utm_source", "utm_medium", "utm_campaign", "utm_term", "utm_content", "utm_id",
        "fbclid", "gclid", "dclid", "msclkid", "mc_cid", "mc_eid", "igshid", "si", "ref", "ref_src"
    };

    public static (ClipType Type, string ColorHex) ClassifyText(string text)
    {
        string trimmed = text.Trim();

        if (TryExtractColorHex(trimmed, out string hex))
            return (ClipType.Color, hex);

        if (!trimmed.Contains('\n') &&
            (trimmed.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
             trimmed.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) &&
            Uri.TryCreate(trimmed, UriKind.Absolute, out _))
        {
            return (ClipType.Link, "");
        }

        if (IsLikelyCode(trimmed))
            return (ClipType.Code, "");

        return (ClipType.Text, "");
    }

    public static bool TryExtractColorHex(string input, out string normalizedHex)
    {
        normalizedHex = "";
        string t = input.Trim();
        if (t.Length < 4 || t.Length > 36) return false;

        // Só aceita HEX sem '#' se tiver exatamente 6 dígitos E contiver letras A-F (evita confundir CEP/números)
        var hexMatch = HexColorRegex.Match(t);
        if (hexMatch.Success)
        {
            bool hasHash = t.StartsWith('#');
            string digits = hexMatch.Groups[1].Value.ToUpperInvariant();
            if (!hasHash && (!digits.Any(c => c >= 'A' && c <= 'F') || digits.Length != 6))
                return false;

            if (digits.Length == 3)
            {
                normalizedHex = $"#{digits[0]}{digits[0]}{digits[1]}{digits[1]}{digits[2]}{digits[2]}";
                return true;
            }
            if (digits.Length == 6)
            {
                normalizedHex = $"#{digits}";
                return true;
            }
            if (digits.Length == 8)
            {
                normalizedHex = $"#{digits[..6]}";
                return true;
            }
        }

        var rgbMatch = RgbColorRegex.Match(t);
        if (rgbMatch.Success &&
            int.TryParse(rgbMatch.Groups[1].Value, out int r) && r <= 255 &&
            int.TryParse(rgbMatch.Groups[2].Value, out int g) && g <= 255 &&
            int.TryParse(rgbMatch.Groups[3].Value, out int b) && b <= 255)
        {
            normalizedHex = $"#{r:X2}{g:X2}{b:X2}";
            return true;
        }

        return false;
    }

    private static bool IsLikelyCode(string text)
    {
        if (text.Length < 12) return false;
        if ((text.StartsWith('{') && text.EndsWith('}')) || (text.StartsWith('[') && text.EndsWith(']')))
        {
            if (TryPrettyJson(text, out _)) return true;
        }
        return CodeIndicatorsRegex.IsMatch(text);
    }

    public static string BuildPreview(string content, int maxLength = 220)
    {
        if (string.IsNullOrEmpty(content)) return "";
        string single = Regex.Replace(content.Trim(), @"\s+", " ");
        return single.Length <= maxLength ? single : single[..maxLength] + "…";
    }

    public static string ToPlainTrimmed(string text)
        => string.Join("\r\n", text.Replace("\r\n", "\n").Split('\n').Select(l => l.Trim())).Trim();

    public static string ToUpper(string text) => text.ToUpper(CultureInfo.CurrentCulture);

    public static string ToLower(string text) => text.ToLower(CultureInfo.CurrentCulture);

    public static string ToTitleCase(string text)
        => CultureInfo.CurrentCulture.TextInfo.ToTitleCase(text.ToLower(CultureInfo.CurrentCulture));

    public static string DigitsOnly(string text)
        => new string(text.Where(char.IsDigit).ToArray());

    public static bool TryPrettyJson(string text, out string formatted)
    {
        formatted = text;
        try
        {
            using var doc = JsonDocument.Parse(text.Trim());
            formatted = JsonSerializer.Serialize(doc.RootElement, new JsonSerializerOptions { WriteIndented = true });
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static string CleanTrackingUrl(string text)
    {
        string trimmed = text.Trim();
        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri)) return trimmed;
        if (string.IsNullOrEmpty(uri.Query)) return trimmed;

        string rawQuery = uri.Query.TrimStart('?');
        var kept = new List<string>();
        foreach (string part in rawQuery.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            int eq = part.IndexOf('=');
            string key = eq >= 0 ? part[..eq] : part;
            if (!TrackingParams.Contains(key))
            {
                kept.Add(part);
            }
        }

        var builder = new UriBuilder(uri)
        {
            Query = string.Join("&", kept)
        };
        return builder.Uri.AbsoluteUri;
    }
}
