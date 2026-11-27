using System;

namespace Clips.Models;

public enum ClipType
{
    Text = 0,
    Link = 1,
    Color = 2,
    Code = 3,
    Image = 4
}

public sealed class ClipItem
{
    public long Id { get; set; }
    public ClipType Type { get; set; } = ClipType.Text;
    public string Content { get; set; } = "";
    public string PreviewText { get; set; } = "";
    public string ImagePath { get; set; } = "";
    public int ImageWidth { get; set; }
    public int ImageHeight { get; set; }
    public string ColorHex { get; set; } = "";
    public string ContentHash { get; set; } = "";
    public string SourceAppName { get; set; } = "";
    public string SourceExePath { get; set; } = "";
    public bool IsPinned { get; set; }
    public string SnippetTitle { get; set; } = "";
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime LastUsedAtUtc { get; set; } = DateTime.UtcNow;
    public int UseCount { get; set; } = 1;

    public string FriendlyRelativeTime()
    {
        var diff = DateTime.UtcNow - LastUsedAtUtc;
        if (diff.TotalSeconds < 45) return "agora";
        if (diff.TotalMinutes < 60) return $"{(int)diff.TotalMinutes}m";
        if (diff.TotalHours < 24) return $"{(int)diff.TotalHours}h";
        if (diff.TotalDays < 7) return $"{(int)diff.TotalDays}d";
        return LastUsedAtUtc.ToLocalTime().ToString("dd/MM");
    }

    public string TypeBadge() => Type switch
    {
        ClipType.Link => "LINK",
        ClipType.Color => ColorHex.ToUpperInvariant(),
        ClipType.Code => "CÓDIGO",
        ClipType.Image => ImageWidth > 0 && ImageHeight > 0 ? $"{ImageWidth}×{ImageHeight}" : "IMAGEM",
        _ => $"{Content.Length} chars"
    };
}
