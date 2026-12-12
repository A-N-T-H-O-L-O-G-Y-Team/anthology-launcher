using System.Text.RegularExpressions;

namespace Anthology.Contracts;

public sealed record DescriptionPart(string Text, string? Url = null, bool Video = false);

/// <summary>Small, safe rich-text vocabulary; arbitrary HTML is always treated as text.</summary>
public static class DescriptionMedia
{
    private static readonly Regex Pattern = new(
        @"(?<image>!)?\[(?<label>[^\]\r\n]*)\]\((?<url>[^\s)]+)\)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
    private static readonly Regex AssetPattern = new(@"media:(?<id>[a-f0-9]{32})",
        RegexOptions.Compiled | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    public static IReadOnlyList<string> AssetIds(string text) => AssetPattern.Matches(text)
        .Select(m => m.Groups["id"].Value).Distinct(StringComparer.Ordinal).ToArray();

    public static IReadOnlyList<DescriptionPart> Parse(string? text)
    {
        if (string.IsNullOrEmpty(text)) return [];
        var result = new List<DescriptionPart>();
        var offset = 0;
        foreach (Match match in Pattern.Matches(text))
        {
            var label = match.Groups["label"].Value;
            var video = !match.Groups["image"].Success && (label == "video" || label.StartsWith("video:", StringComparison.Ordinal));
            if (!video && !match.Groups["image"].Success) continue;
            if (!Uri.TryCreate(match.Groups["url"].Value, UriKind.Absolute, out var uri)
                || uri.Scheme is not ("https" or "http") || uri.UserInfo.Length != 0) continue;
            if (offset < match.Index) result.Add(new(text[offset..match.Index]));
            result.Add(new(video ? label.Length > 6 ? label[6..] : "Видео" : label, uri.AbsoluteUri, video));
            offset = match.Index + match.Length;
        }
        if (offset < text.Length) result.Add(new(text[offset..]));
        return result;
    }
}
