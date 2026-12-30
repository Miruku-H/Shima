using System.IO;

namespace Shima.Core;

/// <summary>按 SMTC 宿主分组。仅合并已知别名，不用歌曲、歌词源或本地安装路径做键。</summary>
internal static class LyricPlayer
{
    public const string Apple = "applemusic";
    public const string NetEase = "cloudmusic";

    public static string Key(string? sourceAppId)
    {
        if (string.IsNullOrWhiteSpace(sourceAppId)) return "";
        var id = Path.GetFileName(sourceAppId.Trim().Trim('"')).Trim();
        if (id.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) id = id[..^4];
        if (id.Length is 0 or > 256 || id.Any(char.IsControl) || id.Contains(':')) return "";

        var lower = id.ToLowerInvariant();
        if (lower.StartsWith("appleinc.applemusicwin_", StringComparison.Ordinal)
            || lower is "applemusic" or "applemusicwin" or "apple music") return Apple;
        if (lower.StartsWith("spotifyab.spotifymusic_", StringComparison.Ordinal)) return "spotify";
        if (lower is "netease" or "neteasecloudmusic" or "inflink" or "cloudmusic"
            || lower.StartsWith("netease.cloudmusic_", StringComparison.Ordinal)) return NetEase;
        return lower;
    }

    public static string Label(string key) => key switch
    {
        NetEase => Loc.Pick("NetEase Music", "网易云音乐"),
        Apple => "Apple Music",
        "itunes" => "iTunes",
        "qqmusic" => Loc.Pick("QQ Music", "QQ 音乐"),
        _ => RecentMediaStore.ResolveSourceAppDisplayName(key) is { Length: > 0 } label ? label : key,
    };
}
