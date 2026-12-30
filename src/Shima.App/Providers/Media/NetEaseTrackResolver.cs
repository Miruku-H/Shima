using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Win32;
using Shima.Contracts;
using Shima.Core;
using Windows.Media.Control;
using PlaybackStatus = Windows.Media.Control.GlobalSystemMediaTransportControlsSessionPlaybackStatus;

namespace Shima.Providers.Media;

/// <summary>网易云 Opened 音频证据兜底在单次发布中的状态迁移结果。</summary>
internal readonly record struct NetEaseOpenedFallbackDecision(
    bool UsingFallback,
    bool IsPlaying,
    bool IsPaused,
    int NextPublishedState,
    bool SuppressEmit,
    bool EmitNullInstead,
    bool EmitExitedFallbackPaused,
    bool ResetActiveOrPausedMedia);

/// <summary>单次当前歌词检索、间奏彩窗稳定化与文案展示的不可变结果。</summary>
internal readonly record struct ResolvedLyricSnapshot(
    string? Main,
    string? Sub,
    string? Phonetic,
    string? Original,
    LyricLine[]? Lines,
    TimeSpan? QueryPosition,
    double? TitleHoldRemainingMs,
    LyricSourceKind? ResolvedLyricSource,
    LyricCue? Cue,
    bool IsInstrumental,
    TimeSpan? IntroVocalEnd,
    string? DebugState,
    string? MissDiagnosticMessage);

/// <summary>
/// 网易云音乐曲目解析与跨播放器元数据身份、歌词呈现解析器：
/// - 从 InfLink <c>NCM-{id}</c> 或本机 <c>playingList</c> JSON 匹配并打分网易云歌曲数字 ID；
/// - 校验并构造 <c>orpheus://song/{id}/?autoplay=1</c> 安全协议 URI 与注册表探测；
/// - 规范化 Apple Music / iTunes 合并艺人专辑元数据，判定切歌身份、NCM-ID 补全与历史落盘卫生规则；
/// - 协调 <see cref="LyricsService"/> + <see cref="RoseInterludeStabilizer"/> 完成当前句查询与译文呈现。
/// </summary>
internal static class NetEaseTrackResolver
{
    internal static bool IsSameTrackTitle(string? a, string? b)
    {
        if (string.IsNullOrWhiteSpace(a) || string.IsNullOrWhiteSpace(b))
            return false;
        return string.Equals(
            RecentMediaStore.NormalizeKeyPart(a),
            RecentMediaStore.NormalizeKeyPart(b),
            StringComparison.Ordinal);
    }

    internal static bool IsNetEaseSource(string? sourceAppId, string? sourceAppDisplayName = null)
    {
        var combined = $"{sourceAppId} {sourceAppDisplayName}";
        if (string.IsNullOrWhiteSpace(combined)) return false;
        return combined.Contains("cloudmusic", StringComparison.OrdinalIgnoreCase)
            || combined.Contains("netease", StringComparison.OrdinalIgnoreCase)
            || combined.Contains("网易云", StringComparison.OrdinalIgnoreCase);
    }

    internal static string? ExtractSourceTrackId(string? sourceAppId, string? genre)
    {
        var ncmId = LyricsService.ExtractNcmId(genre);
        if (!string.IsNullOrEmpty(ncmId) && IsNetEaseSource(sourceAppId))
            return $"ncm:{ncmId}";
        return null;
    }

    internal static string? BuildNetEasePlayUri(string? songId)
    {
        if (string.IsNullOrWhiteSpace(songId)) return null;
        var clean = songId.Trim();
        if (clean.Length is 0 or > 20) return null;
        for (var i = 0; i < clean.Length; i++)
        {
            if (clean[i] is < '0' or > '9') return null;
        }
        return $"orpheus://song/{clean}/?autoplay=1";
    }

    /// <summary>
    /// 解析网易云歌曲数字 ID：优先读 <see cref="RecentMediaItem.SourceTrackId"/>（<c>ncm:{id}</c>），
    /// 缺失时只读查询本机 <c>%LOCALAPPDATA%\Netease\CloudMusic\webdata\file\playingList</c> 按规范歌名/艺人/专辑/时长评分匹配。
    /// </summary>
    internal static string? ResolveNetEaseSongId(RecentMediaItem item, string? playingListPathOverride = null)
    {
        if (item is null || !IsNetEaseSource(string.IsNullOrWhiteSpace(item.SourceAppId)
                ? item.SourceAppDisplayName : item.SourceAppId))
            return null;

        if (!string.IsNullOrWhiteSpace(item.SourceTrackId)
            && item.SourceTrackId.StartsWith("ncm:", StringComparison.OrdinalIgnoreCase))
        {
            var digits = item.SourceTrackId[4..].Trim();
            if (BuildNetEasePlayUri(digits) is not null)
                return digits;
        }

        var path = playingListPathOverride;
        if (string.IsNullOrWhiteSpace(path))
        {
            var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (string.IsNullOrWhiteSpace(localAppData)) return null;
            path = Path.Combine(localAppData, "Netease", "CloudMusic", "webdata", "file", "playingList");
        }

        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.Length <= 2 || info.Length > 16 * 1024 * 1024)
                return null;

            var targetTitle = RecentMediaStore.NormalizeKeyPart(item.Title);
            var targetArtist = RecentMediaStore.NormalizeKeyPart(item.Artist);
            var targetAlbum = RecentMediaStore.NormalizeKeyPart(item.Album);
            if (string.IsNullOrEmpty(targetTitle)) return null;

            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var doc = JsonDocument.Parse(stream);
            if (!doc.RootElement.TryGetProperty("list", out var listProp)
                || listProp.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            string? bestId = null;
            int bestScore = -1;
            foreach (var entry in listProp.EnumerateArray())
            {
                if (entry.ValueKind != JsonValueKind.Object) continue;
                if (!entry.TryGetProperty("track", out var track) || track.ValueKind != JsonValueKind.Object)
                    continue;
                if (!track.TryGetProperty("name", out var nameProp) || nameProp.ValueKind != JsonValueKind.String)
                    continue;

                var candTitle = RecentMediaStore.NormalizeKeyPart(nameProp.GetString());
                if (!string.Equals(candTitle, targetTitle, StringComparison.Ordinal))
                    continue;

                string? candId = null;
                if (track.TryGetProperty("id", out var tidProp))
                {
                    candId = tidProp.ValueKind == JsonValueKind.String
                        ? tidProp.GetString()
                        : tidProp.ValueKind == JsonValueKind.Number
                            ? tidProp.GetRawText()
                            : null;
                }
                if (string.IsNullOrEmpty(candId) && entry.TryGetProperty("id", out var eidProp))
                {
                    candId = eidProp.ValueKind == JsonValueKind.String
                        ? eidProp.GetString()
                        : eidProp.ValueKind == JsonValueKind.Number
                            ? eidProp.GetRawText()
                            : null;
                }

                if (BuildNetEasePlayUri(candId) is null)
                    continue;

                // 历史中没有曲号时，也不能用旧专辑的同名曲目重新补回错误 ID。
                // 元数据不全的老歌单仍可使用，但优先选有匹配依据的版本。
                int score = 0;
                if (targetAlbum.Length > 0 && track.TryGetProperty("album", out var album)
                    && album.ValueKind == JsonValueKind.Object && album.TryGetProperty("name", out var albumName)
                    && albumName.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(albumName.GetString()))
                {
                    if (RecentMediaStore.NormalizeKeyPart(albumName.GetString()) != targetAlbum) continue;
                    score++;
                }
                if (item.DurationSeconds is > 0 && track.TryGetProperty("duration", out var duration)
                    && duration.ValueKind == JsonValueKind.Number && duration.TryGetDouble(out var ms) && ms > 0)
                {
                    if (RecentMediaStore.DurationChanged(item.DurationSeconds, ms / 1000)) continue;
                    score++;
                }

                if (targetArtist.Length > 0 && track.TryGetProperty("artists", out var artistsProp)
                    && artistsProp.ValueKind == JsonValueKind.Array)
                {
                    bool knownArtist = false, artistMatches = false;
                    foreach (var art in artistsProp.EnumerateArray())
                    {
                        if (art.ValueKind == JsonValueKind.Object
                            && art.TryGetProperty("name", out var an)
                            && an.ValueKind == JsonValueKind.String)
                        {
                            var candArt = RecentMediaStore.NormalizeKeyPart(an.GetString());
                            if (string.IsNullOrEmpty(candArt)) continue;
                            knownArtist = true;
                            if (targetArtist.Contains(candArt, StringComparison.Ordinal)
                                || candArt.Contains(targetArtist, StringComparison.Ordinal))
                            {
                                artistMatches = true;
                                break;
                            }
                        }
                    }
                    if (knownArtist && !artistMatches) continue;
                    if (artistMatches) score += 4;
                }
                if (score > bestScore)
                {
                    bestId = candId!.Trim();
                    bestScore = score;
                }
            }

            return bestId;
        }
        catch (Exception ex)
        {
            Diag.RecordSwallowed("NetEaseTrackResolver", ex);
            return null;
        }
    }

    internal static bool IsOrpheusProtocolRegistered()
    {
        try
        {
            using var hkcu = Registry.CurrentUser.OpenSubKey(@"Software\Classes\orpheus\shell\open\command");
            if (!string.IsNullOrWhiteSpace(hkcu?.GetValue(null) as string)) return true;
            using var hklm = Registry.LocalMachine.OpenSubKey(@"Software\Classes\orpheus\shell\open\command");
            return !string.IsNullOrWhiteSpace(hklm?.GetValue(null) as string);
        }
        catch (Exception ex)
        {
            Diag.RecordSwallowed("NetEaseTrackResolver", ex);
            return false;
        }
    }

    internal static bool TryLaunchNetEaseSongUri(string songId)
    {
        var uri = BuildNetEasePlayUri(songId);
        if (uri is null) return false;
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = uri,
                UseShellExecute = true,
            });
            return true;
        }
        catch (Exception ex)
        {
            Diag.RecordSwallowed("NetEaseTrackResolver", ex);
            return false;
        }
    }

    // ================= 跨播放器曲目元数据规范化、身份与落盘判据 =================

    /// <summary>判断 SMTC 来源 AppId 是否属于 Apple Music / iTunes。</summary>
    internal static bool IsAppleMusicSource(string? sourceAppId)
    {
        if (string.IsNullOrWhiteSpace(sourceAppId)) return false;
        return sourceAppId.Contains("applemusic", StringComparison.OrdinalIgnoreCase)
            || sourceAppId.Contains("itunes", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// 规范化 SMTC 艺人/专辑元数据：
    /// Apple Music for Windows / iTunes 常将“艺人 — 专辑”（带空白的 U+2014 长破折号）拼入 Artist 字段并留空 AlbumTitle；
    /// 仅当来源为 Apple Music / iTunes 且原始 AlbumTitle 为空时，在首个带空白的 U+2014 处拆分（且两侧裁剪后均非空才生效），
    /// 避免污染歌词检索、艺人展示与最近播放记录。
    /// </summary>
    internal static (string Artist, string Album) NormalizeTrackMetadata(
        string? sourceAppId,
        string? rawArtist,
        string? rawAlbum)
    {
        var artist = (rawArtist ?? "").Trim();
        var album = (rawAlbum ?? "").Trim();

        if (!IsAppleMusicSource(sourceAppId) || album.Length > 0 || string.IsNullOrEmpty(rawArtist))
            return (artist, album);

        for (var i = 1; i < rawArtist.Length - 1; i++)
        {
            if (rawArtist[i] == '\u2014'
                && char.IsWhiteSpace(rawArtist[i - 1])
                && char.IsWhiteSpace(rawArtist[i + 1]))
            {
                var splitArtist = rawArtist[..i].Trim();
                var splitAlbum = rawArtist[(i + 1)..].Trim();
                if (splitArtist.Length > 0 && splitAlbum.Length > 0)
                    return (splitArtist, splitAlbum);
                break;
            }
        }

        return (artist, album);
    }

    /// <summary>
    /// 纯判据：非 NCM-ID 曲目在同曲目下首次获知有效总时长或总时长发生实质变化（&gt;2s）时，
    /// 应失效旧歌词缓存并按新总时长重新匹配（带精确 NCM-ID 的曲目不受影响）。
    /// </summary>
    internal static bool ShouldInvalidateLyricsOnDurationChange(
        TimeSpan? previousDuration,
        TimeSpan? nextDuration,
        string? genre)
    {
        if (nextDuration is not { } next || next <= TimeSpan.Zero) return false;
        if (LyricsService.ExtractNcmId(genre) is not null) return false;
        if (previousDuration is not { } prev || prev <= TimeSpan.Zero) return true;
        return RecentMediaStore.DurationChanged(prev.TotalSeconds, next.TotalSeconds);
    }

    /// <summary>纯判据：两份曲目元数据是否代表曲目切换（不包含纯总时长微调/增长与迟到的 NCM-ID 补全）。</summary>
    internal static bool IsTrackIdentityChanged(
        string prevTitle,
        string prevArtist,
        string prevSearchArtist,
        string prevAlbum,
        string prevSourceAppId,
        string prevGenre,
        string nextTitle,
        string nextArtist,
        string nextSearchArtist,
        string nextAlbum,
        string nextSourceAppId,
        string nextGenre)
    {
        if (nextTitle != prevTitle
            || nextArtist != prevArtist
            || nextSearchArtist != prevSearchArtist
            || nextAlbum != prevAlbum
            || !string.Equals(nextSourceAppId, prevSourceAppId, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        // 同歌刚切入时 InfLink 可能稍晚补写 NCM-ID（"" -> "NCM-12345"）；
        // 仅当新旧都带有效 NCM-ID 且 ID 不同时才视为换歌（同名不同版本）。
        var prevNcm = LyricsService.ExtractNcmId(prevGenre);
        var nextNcm = LyricsService.ExtractNcmId(nextGenre);
        return !string.IsNullOrEmpty(prevNcm)
            && !string.IsNullOrEmpty(nextNcm)
            && !string.Equals(prevNcm, nextNcm, StringComparison.Ordinal);
    }

    /// <summary>纯判据：同歌场景下是否从无 NCM-ID 升级为带精确 NCM-ID（仅触发精确搜词，不重置歌名驻留/封面/耳检代次）。</summary>
    internal static bool IsNcmIdEnriched(string prevGenre, string nextGenre)
    {
        var prevNcm = LyricsService.ExtractNcmId(prevGenre);
        var nextNcm = LyricsService.ExtractNcmId(nextGenre);
        return string.IsNullOrEmpty(prevNcm) && !string.IsNullOrEmpty(nextNcm);
    }

    internal static bool ShouldNotifyTrackChange(
        bool baselineEstablished,
        bool hasRealTitle,
        string prevTitle,
        string prevArtist,
        bool prevHasRealTitle,
        string nextTitle,
        string nextArtist)
    {
        if (!baselineEstablished || !hasRealTitle) return false;
        if (!prevHasRealTitle) return true;
        if (!string.Equals(nextTitle, prevTitle, StringComparison.Ordinal)) return true;
        if (!string.IsNullOrEmpty(prevArtist)
            && !string.IsNullOrEmpty(nextArtist)
            && !string.Equals(nextArtist, prevArtist, StringComparison.Ordinal))
        {
            return true;
        }
        return false;
    }

    /// <summary>
    /// 检测是否从"未在听歌（无会话或已停止）"首次进入播放态。
    /// 暂停态仍保持 <paramref name="nextHadSessionOrPaused"/> 为 true，避免暂停恢复误触发。
    /// </summary>
    internal static bool DetectFreshPlaybackStart(
        bool prevHadSessionOrPaused,
        bool nowPlaying,
        bool nowPaused,
        out bool nextHadSessionOrPaused)
    {
        if (nowPlaying)
        {
            nextHadSessionOrPaused = true;
            return !prevHadSessionOrPaused;
        }

        nextHadSessionOrPaused = nowPaused;
        return false;
    }

    /// <summary>
    /// 判断本次媒体状态是否应当写入最近播放历史（纯函数，对齐 <see cref="ShouldNotifyTrackChange"/> 的元数据卫生规则）。
    /// </summary>
    internal static bool ShouldRecordRecentTrack(
        bool hasRealTitle,
        bool isPlaying,
        bool currentTrackRecorded,
        string lastRecordedKey,
        string prevTitle,
        string prevArtist,
        bool prevHasRealTitle,
        string nextTitle,
        string nextArtist)
    {
        if (!hasRealTitle || !isPlaying || string.IsNullOrWhiteSpace(nextTitle))
            return false;

        if (!currentTrackRecorded)
            return true;

        if (prevHasRealTitle
            && string.Equals(nextTitle, prevTitle, StringComparison.Ordinal)
            && string.IsNullOrEmpty(prevArtist)
            && !string.IsNullOrEmpty(nextArtist))
        {
            return true;
        }

        if (ShouldNotifyTrackChange(
            baselineEstablished: true,
            hasRealTitle: true,
            prevTitle: prevTitle,
            prevArtist: prevArtist,
            prevHasRealTitle: prevHasRealTitle,
            nextTitle: nextTitle,
            nextArtist: nextArtist))
        {
            return true;
        }

        var nextKey = RecentMediaStore.BuildTrackKey(nextTitle, nextArtist);
        return !string.Equals(nextKey, lastRecordedKey, StringComparison.Ordinal);
    }

    internal static bool ShouldClearCachedTrackOnAttach(string previousAppId, string? nextAppId)
    {
        if (string.IsNullOrWhiteSpace(nextAppId)) return true;
        if (string.IsNullOrWhiteSpace(previousAppId)) return false;
        return !string.Equals(previousAppId.Trim(), nextAppId.Trim(), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// 纯状态迁移：根据网易云 Opened 音频证据确认态、上次发布态与本次采样信号，
    /// 决策进入音频兜底播放、退回暂停驻留、静默抑制还是清空岛体活动。
    /// <paramref name="lastPublishedState"/> 编码与协调器一致（0 = None, 1 = Playing, 2 = PausedDwell）。
    /// </summary>
    internal static NetEaseOpenedFallbackDecision EvaluateOpenedFallbackTransition(
        bool confirmed,
        bool wasConfirmed,
        NetEasePlaybackEvidence.Signal? measuredSignal,
        int lastPublishedState)
    {
        if (confirmed)
        {
            return new NetEaseOpenedFallbackDecision(
                UsingFallback: true,
                IsPlaying: true,
                IsPaused: false,
                NextPublishedState: lastPublishedState,
                SuppressEmit: false,
                EmitNullInstead: false,
                EmitExitedFallbackPaused: false,
                ResetActiveOrPausedMedia: false);
        }

        if (measuredSignal == NetEasePlaybackEvidence.Signal.Muted)
        {
            return lastPublishedState != 0
                ? new NetEaseOpenedFallbackDecision(false, false, false, NextPublishedState: 0, false, EmitNullInstead: true, false, ResetActiveOrPausedMedia: true)
                : new NetEaseOpenedFallbackDecision(false, false, false, lastPublishedState, SuppressEmit: true, false, false, ResetActiveOrPausedMedia: true);
        }

        if (wasConfirmed)
        {
            return new NetEaseOpenedFallbackDecision(false, false, false, NextPublishedState: 2, false, false, EmitExitedFallbackPaused: true, ResetActiveOrPausedMedia: true);
        }

        if (lastPublishedState == 1)
        {
            return new NetEaseOpenedFallbackDecision(false, false, false, NextPublishedState: 0, false, EmitNullInstead: true, false, ResetActiveOrPausedMedia: true);
        }

        return new NetEaseOpenedFallbackDecision(false, false, false, lastPublishedState, SuppressEmit: true, false, false, ResetActiveOrPausedMedia: false);
    }

    // ================= 歌词行解析、间奏稳定化与诊断状态格式化 =================

    internal static string FormatTranslationCode(LyricTranslationMode mode) => mode switch
    {
        LyricTranslationMode.Both => "bo",
        LyricTranslationMode.TranslationOnly => "tr",
        LyricTranslationMode.OriginalOnly => "or",
        _ => "??",
    };

    internal static string FormatLyricSourceCode(LyricSourceKind source) => source switch
    {
        LyricSourceKind.AmllTtml => "amll",
        LyricSourceKind.NetEaseYrc => "yrc",
        LyricSourceKind.NetEaseLrc => "lrc",
        LyricSourceKind.Lrclib => "lrclib",
        LyricSourceKind.LrclibWithNetEaseTranslation => "lrclib+t",
        _ => "none",
    };

    /// <summary>
    /// 解析当前播放时刻应显示的歌词句、译文、注音、间奏彩窗与前奏入唱边界。
    /// 完全通过入参与不可变返回值解耦，便于独立单测与无副作用诊断。
    /// </summary>
    internal static ResolvedLyricSnapshot ResolveCurrentLyric(
        LyricsService? lyrics,
        RoseInterludeStabilizer roseStabilizer,
        LyricLine[]? cachedLines,
        LyricSourceKind cachedSource,
        LyricTranslationMode translationMode,
        bool hasRealTitle,
        string title,
        string searchArtist,
        string? album,
        TimeSpan? duration,
        string genre,
        DateTimeOffset trackChangedAt,
        TimeSpan? reported,
        TimeSpan? lastValidPosition,
        TimeSpan timerElapsed,
        string? sourceAppId,
        int lyricOffsetMs,
        int outputLatencyMs,
        int pipelineCalibrationDeltaMs,
        bool isPlaying,
        double playbackRate,
        long nowTickMs,
        bool explicitSeek,
        Action onLyricsReady,
        bool suppressNewFetch = false)
    {
        var lines = cachedLines;

        if (lyrics is null)
        {
            return new ResolvedLyricSnapshot(
                Main: null, Sub: null, Phonetic: null, Original: null,
                Lines: lines, QueryPosition: null, TitleHoldRemainingMs: null,
                ResolvedLyricSource: LyricSourceKind.None,
                Cue: null, IsInstrumental: false, IntroVocalEnd: null,
                DebugState: "off", MissDiagnosticMessage: null);
        }

        if (!hasRealTitle && LyricsService.ExtractNcmId(genre) is null)
        {
            return new ResolvedLyricSnapshot(
                Main: null, Sub: null, Phonetic: null, Original: null,
                Lines: lines, QueryPosition: null, TitleHoldRemainingMs: null,
                ResolvedLyricSource: LyricSourceKind.None,
                Cue: null, IsInstrumental: false, IntroVocalEnd: null,
                DebugState: "notitle", MissDiagnosticMessage: null);
        }

        var activeSource = cachedSource;
        LyricSourceKind? resolvedLyricSource = null;

        // 缓存里没有就顺手触发一次后台拉取，拉到后回调重新发布；切歌取消在途请求期间暂停新拉取，防误杀新曲请求
        if (lines is null)
        {
            if (suppressNewFetch)
            {
                return new ResolvedLyricSnapshot(
                    Main: null, Sub: null, Phonetic: null, Original: null,
                    Lines: null, QueryPosition: null, TitleHoldRemainingMs: null,
                    ResolvedLyricSource: null,
                    Cue: null, IsInstrumental: false, IntroVocalEnd: null,
                    DebugState: null, MissDiagnosticMessage: null);
            }

            if (!lyrics.TryGetWithSource(
                title,
                searchArtist,
                genre,
                sourceAppId,
                translationMode != LyricTranslationMode.OriginalOnly,
                out var fetched,
                out var fetchedSource,
                onLyricsReady,
                album,
                duration))
            {
                return new ResolvedLyricSnapshot(
                    Main: null, Sub: null, Phonetic: null, Original: null,
                    Lines: null, QueryPosition: null, TitleHoldRemainingMs: null,
                    ResolvedLyricSource: LyricSourceKind.None,
                    Cue: null, IsInstrumental: false, IntroVocalEnd: null,
                    DebugState: $"fetching/c{lyrics.CacheHits}/n{lyrics.Fetches}",
                    MissDiagnosticMessage: null);
            }

            lines = fetched;
            activeSource = fetched is { Length: > 0 } ? fetchedSource : LyricSourceKind.None;
            resolvedLyricSource = activeSource;
        }

        var stat = $"c{lyrics.CacheHits}/n{lyrics.Fetches}/m{lyrics.Misses}"
            + (genre.Contains("NCM-", StringComparison.OrdinalIgnoreCase) ? "/id" : "/search")
            + $"/{FormatLyricSourceCode(activeSource)}";

        if (lines is null || lines.Length == 0)
        {
            var missDiag = !string.IsNullOrWhiteSpace(lyrics.LastError) && lyrics.LastError != "-"
                ? $"歌词未命中 title={title} stat={stat} err={lyrics.LastError}"
                : null;
            return new ResolvedLyricSnapshot(
                Main: null, Sub: null, Phonetic: null, Original: null,
                Lines: lines, QueryPosition: null, TitleHoldRemainingMs: null,
                ResolvedLyricSource: resolvedLyricSource,
                Cue: null, IsInstrumental: false, IntroVocalEnd: null,
                DebugState: $"nomatch/{stat}/{lyrics.LastError}",
                MissDiagnosticMessage: missDiag);
        }

        // 换歌后先让歌名站一会儿。返回 null，岛体那边就显示「歌名 + 艺人」
        var held = (DateTimeOffset.Now - trackChangedAt).TotalMilliseconds;
        if (held < LyricsTimingCalibrator.TitleHoldMs)
        {
            var remaining = LyricsTimingCalibrator.TitleHoldMs - held;
            return new ResolvedLyricSnapshot(
                Main: null, Sub: null, Phonetic: null, Original: null,
                Lines: lines, QueryPosition: null, TitleHoldRemainingMs: remaining,
                ResolvedLyricSource: resolvedLyricSource,
                Cue: null, IsInstrumental: false, IntroVocalEnd: null,
                DebugState: $"{lines.Length}line/hold{remaining:F0}ms/{stat}",
                MissDiagnosticMessage: null);
        }

        // 真实 timeline 优先；没有就用 3s 容错平滑值或自己数的秒兜底。
        var effective = reported ?? (lastValidPosition ?? timerElapsed);
        var rawPosition = LyricsTimingCalibrator.ComputeLyricQueryPosition(
            effective, sourceAppId, lyricOffsetMs, outputLatencyMs, pipelineCalibrationDeltaMs, genre);
        var source = reported is not null ? "smtc" : (lastValidPosition is not null ? "smooth" : "timer");

        var (line, resolvedCue, position) = roseStabilizer.Resolve(
            lines,
            rawPosition,
            isPlaying,
            playbackRate,
            nowTickMs,
            lyricOffsetMs + outputLatencyMs,
            explicitSeek);
        var isInstrumental = line is { Text: var rawText } && Lyrics.IsInstrumentalNotice(rawText);
        TimeSpan? introVocalEnd = null;
        if (!isInstrumental && line is null && resolvedCue is null
            && Lyrics.ResolveIntroVocalTime(lines, duration) is { } firstVocal
            && position < firstVocal)
        {
            introVocalEnd = firstVocal;
        }
        var (main, sub) = Lyrics.Present(line, translationMode);
        var phonetic = !isInstrumental && line is { Text: var t, Phonetic: var ph }
            && !string.IsNullOrWhiteSpace(t) && !string.IsNullOrWhiteSpace(ph)
            ? ph.Trim()
            : null;
        var original = !isInstrumental && line is { Text: var orig } && !string.IsNullOrWhiteSpace(orig)
            ? orig.Trim()
            : null;

        var debugState = $"{lines.Length}line/{source}@{position.TotalSeconds:F0}s/{stat}"
            + $"/{FormatTranslationCode(translationMode)}"
            + (sub is not null ? "+t" : "")
            + (isInstrumental ? "/inst" : resolvedCue?.End is not null ? "/rose" : line is null ? "/intro-or-outro" : $"/x{resolvedCue?.Repeat}");

        return new ResolvedLyricSnapshot(
            Main: main,
            Sub: sub,
            Phonetic: phonetic,
            Original: original,
            Lines: lines,
            QueryPosition: position,
            TitleHoldRemainingMs: null,
            ResolvedLyricSource: resolvedLyricSource,
            Cue: resolvedCue,
            IsInstrumental: isInstrumental,
            IntroVocalEnd: introVocalEnd,
            DebugState: debugState,
            MissDiagnosticMessage: null);
    }
}

/// <summary>来源应用安全启动方案描述。</summary>
internal readonly record struct MediaLaunchPlan(
    string FileName,
    string? Argument,
    string? WorkingDirectory,
    bool UseShellExecute);

/// <summary>
/// 播放器会话匹配、最近播放安全冷启动（KnownFolder / App Paths / 开始菜单快捷方式 / UWP AUMID）
/// 以及 WinRT 属性超时读取与冷启动后续播保障助手。
/// </summary>
internal static partial class MediaPlayerLaunchResolver
{
    internal static async Task<GlobalSystemMediaTransportControlsSessionMediaProperties?> TryGetMediaPropertiesWithTimeoutAsync(
        GlobalSystemMediaTransportControlsSession session,
        TimeSpan timeout)
    {
        var propsOp = session.TryGetMediaPropertiesAsync();
        var propsTask = propsOp.AsTask();
        try
        {
            return await propsTask.WaitAsync(timeout).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            try { propsOp.Cancel(); } catch { }
            _ = propsTask.ContinueWith(
                static t => _ = t.Exception,
                CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
            throw;
        }
    }

    internal static async Task<string?> TryReadSessionTitleAsync(
        GlobalSystemMediaTransportControlsSession session,
        TimeSpan timeout)
    {
        try
        {
            var props = await TryGetMediaPropertiesWithTimeoutAsync(session, timeout).ConfigureAwait(false);
            return props?.Title?.Trim();
        }
        catch
        {
            return null;
        }
    }

    internal static async Task WaitAndEnsureSessionPlayingAsync(
        GlobalSystemMediaTransportControlsSessionManager? manager,
        string targetAppId,
        string? expectedTitle,
        string? ncmSongId,
        int maxWaitMs,
        TimeSpan winRtCallTimeout,
        Func<bool> isDisposed,
        Func<GlobalSystemMediaTransportControlsSession, Task<bool>> tryResumeSessionAsync)
    {
        if (manager is null || isDisposed()) return;

        var deadline = Environment.TickCount64 + maxWaitMs;
        var reSentOrpheus = false;
        var playAttempts = 0;

        while (!isDisposed() && Environment.TickCount64 < deadline)
        {
            await Task.Delay(400).ConfigureAwait(false);
            if (isDisposed()) return;

            var candidates = CollectResumeCandidates(manager, attached: null, targetAppId);
            if (candidates.Count == 0) continue;

            var session = candidates[0];
            try
            {
                var status = session.GetPlaybackInfo()?.PlaybackStatus;
                var loadedTitle = await TryReadSessionTitleAsync(session, winRtCallTimeout).ConfigureAwait(false);

                // 冷启动的网易云有时在 CEF 未就绪时丢掉首条 --webcmd，会话刚上线且曲目不对时补发一次精确协议
                if (!reSentOrpheus
                    && !string.IsNullOrEmpty(ncmSongId)
                    && !string.IsNullOrWhiteSpace(expectedTitle)
                    && !NetEaseTrackResolver.IsSameTrackTitle(loadedTitle, expectedTitle))
                {
                    reSentOrpheus = true;
                    NetEaseTrackResolver.TryLaunchNetEaseSongUri(ncmSongId);
                    await Task.Delay(900).ConfigureAwait(false);
                    continue;
                }

                if (status == PlaybackStatus.Playing)
                    return;

                if (await tryResumeSessionAsync(session).ConfigureAwait(false))
                {
                    playAttempts++;
                    await Task.Delay(600).ConfigureAwait(false);
                    var after = session.GetPlaybackInfo()?.PlaybackStatus;
                    if (after == PlaybackStatus.Playing || playAttempts >= 3)
                        return;
                }
            }
            catch
            {
                // 启动瞬间 WinRT 会话可能尚在初始化，等待下一轮重试
            }
        }
    }

    internal static List<GlobalSystemMediaTransportControlsSession> CollectResumeCandidates(
        GlobalSystemMediaTransportControlsSessionManager? manager,
        GlobalSystemMediaTransportControlsSession? attached,
        string targetAppId)
    {
        var result = new List<GlobalSystemMediaTransportControlsSession>();
        var hasTargetApp = !string.IsNullOrWhiteSpace(targetAppId);

        void TryAdd(GlobalSystemMediaTransportControlsSession? session)
        {
            if (session is null) return;
            foreach (var existing in result)
            {
                if (ReferenceEquals(existing, session)) return;
            }

            try
            {
                var status = session.GetPlaybackInfo()?.PlaybackStatus;
                if (status is null or PlaybackStatus.Closed)
                    return;

                if (hasTargetApp && !MatchesSessionForResume(session.SourceAppUserModelId, targetAppId))
                    return;

                result.Add(session);
            }
            catch { }
        }

        TryAdd(attached);

        if (manager is not null)
        {
            try { TryAdd(manager.GetCurrentSession()); } catch { }
            try
            {
                var sessions = manager.GetSessions();
                if (sessions is not null)
                {
                    foreach (var s in sessions) TryAdd(s);
                }
            }
            catch { }
        }

        return result;
    }

    internal static async Task<bool> TryResumePlaybackAsync(
        Func<PlaybackStatus?> readStatus,
        Func<Task<bool>> play,
        Func<Task<bool>> toggle,
        Func<bool> stillCurrent)
    {
        try
        {
            if (!stillCurrent()) return false;
            var status = readStatus();
            if (status == PlaybackStatus.Playing) return true;
            if (status is null or PlaybackStatus.Closed) return false;
            if (await play().ConfigureAwait(false)) return true;

            // Play 等待期间用户可能手动恢复或切换播放器。只对同一会话的最新暂停状态兜底。
            if (!stillCurrent()) return false;
            var latest = readStatus();
            if (latest == PlaybackStatus.Playing) return true;
            return latest == PlaybackStatus.Paused && stillCurrent() && await toggle().ConfigureAwait(false);
        }
        catch { return false; }
    }

    /// <summary>判断实时 SMTC 会话的 AppId 是否与目标历史条目的来源应用匹配。</summary>
    internal static bool MatchesSessionForResume(string? sessionAppId, string? targetAppId)
    {
        if (string.IsNullOrWhiteSpace(sessionAppId) || string.IsNullOrWhiteSpace(targetAppId))
            return false;

        if (MediaSessionPick.IsSameSource(sessionAppId, targetAppId))
            return true;

        var d1 = RecentMediaStore.ResolveSourceAppDisplayName(sessionAppId);
        var d2 = RecentMediaStore.ResolveSourceAppDisplayName(targetAppId);
        return !string.IsNullOrEmpty(d1)
            && string.Equals(d1, d2, StringComparison.OrdinalIgnoreCase);
    }

    internal static int MatchCurrentIndex(
        IReadOnlyList<(string AppId, int PlaybackStatus, string? Title, bool IsRef)> candidates,
        string? currentAppId,
        int currentStatus,
        string? currentTitle)
    {
        // 1. 优先跨全列表匹配引用相等
        for (var i = 0; i < candidates.Count; i++)
        {
            if (candidates[i].IsRef) return i;
        }

        if (string.IsNullOrEmpty(currentAppId)) return -1;

        var statusAndTitleMatch = -1;
        var statusMatch = -1;
        var appIdMatch = -1;

        for (var i = 0; i < candidates.Count; i++)
        {
            var c = candidates[i];
            if (!string.Equals(c.AppId, currentAppId, StringComparison.OrdinalIgnoreCase)) continue;

            if (appIdMatch < 0) appIdMatch = i;

            if (c.PlaybackStatus == currentStatus)
            {
                if (statusMatch < 0) statusMatch = i;

                if (!string.IsNullOrWhiteSpace(currentTitle)
                    && string.Equals(c.Title, currentTitle, StringComparison.Ordinal))
                {
                    statusAndTitleMatch = i;
                    break;
                }
            }
        }

        return statusAndTitleMatch >= 0 ? statusAndTitleMatch
            : statusMatch >= 0 ? statusMatch
            : appIdMatch;
    }

    internal static bool HasPositiveTimelineDuration(TimeSpan startTime, TimeSpan endTime)
        => endTime - startTime > TimeSpan.Zero;

    /// <summary>
    /// 并发探测并挑选最合适的 SMTC 媒体会话（判据在 <see cref="MediaSessionPick"/>，单个会话超时不影响整体选取）。
    /// </summary>
    internal static async Task<(GlobalSystemMediaTransportControlsSession? Picked, string DebugPick)> PickSessionAsync(
        GlobalSystemMediaTransportControlsSessionManager manager,
        bool ignoreBrowser,
        TimeSpan winRtCallTimeout)
    {
        try
        {
            var rawSessions = manager.GetSessions();
            var current = manager.GetCurrentSession();
            if (current is not null && ignoreBrowser && RecentMediaStore.IsBrowserSource(current.SourceAppUserModelId))
            {
                current = null;
            }

            List<GlobalSystemMediaTransportControlsSession> sessions;
            if (ignoreBrowser)
            {
                sessions = new List<GlobalSystemMediaTransportControlsSession>(rawSessions.Count);
                for (var i = 0; i < rawSessions.Count; i++)
                {
                    var candidate = rawSessions[i];
                    string? appId = null;
                    try { appId = candidate.SourceAppUserModelId; } catch { }
                    if (!RecentMediaStore.IsBrowserSource(appId))
                        sessions.Add(candidate);
                }
            }
            else
            {
                sessions = [.. rawSessions];
            }

            if (sessions.Count == 0)
            {
                var debug = ignoreBrowser && rawSessions.Count > 0
                    ? $"{rawSessions.Count}sess/browser-ignored"
                    : "0sess/trust";
                return (null, debug);
            }

            // 只有一个（绝大多数情况）就没什么可挑的，直接沿用系统的判断，顺带省掉 N 次 TryGetMediaPropertiesAsync
            if (sessions.Count == 1)
            {
                var debug = ignoreBrowser && rawSessions.Count != 1
                    ? $"1/{rawSessions.Count}sess/filtered"
                    : "1sess/trust";
                return (current ?? sessions[0], debug);
            }

            var currentId = current?.SourceAppUserModelId;
            var currentStatus = -1;
            if (current is not null)
            {
                try { currentStatus = (int)(current.GetPlaybackInfo()?.PlaybackStatus ?? 0); } catch { }
            }

            // 并发读取各会话属性并设超时，防止单个卡住的浏览器/第三方会话阻塞选歌与开播
            var probeTasks = new Task<(MediaSessionInfo Info, (string AppId, int PlaybackStatus, string? Title, bool IsRef) Candidate)>[sessions.Count];
            for (var i = 0; i < sessions.Count; i++)
            {
                var idx = i;
                var s = sessions[idx];
                probeTasks[idx] = ProbeSessionAsync(idx, s, current, winRtCallTimeout);
            }

            var probed = await Task.WhenAll(probeTasks).ConfigureAwait(false);
            var infos = new List<MediaSessionInfo>(probed.Length);
            var candidates = new List<(string AppId, int PlaybackStatus, string? Title, bool IsRef)>(probed.Length);
            var hasRefMatch = false;
            foreach (var item in probed)
            {
                infos.Add(item.Info);
                candidates.Add(item.Candidate);
                if (item.Candidate.IsRef) hasRefMatch = true;
            }

            string? currentTitle = null;
            if (current is not null && !hasRefMatch)
            {
                try
                {
                    var curProps = await TryGetMediaPropertiesWithTimeoutAsync(current, winRtCallTimeout).ConfigureAwait(false);
                    currentTitle = curProps?.Title?.Trim();
                }
                catch { }
            }

            var currentIndex = current is not null
                ? MatchCurrentIndex(candidates, currentId, currentStatus, currentTitle)
                : -1;

            var pick = MediaSessionPick.Choose(infos, currentIndex);
            var pickDebug = $"{sessions.Count}sess/cur{currentIndex}/pick{pick}/"
                + string.Concat(infos.Select(x => MediaSessionPick.Score(x).ToString("X1")));

            return (pick >= 0 ? sessions[pick] : (current ?? sessions[0]), pickDebug);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[media] 会话选取失败，回落 GetCurrentSession: {ex.Message}");
            var failDebug = $"fail/{ex.GetType().Name}";
            try
            {
                var fallback = manager.GetCurrentSession();
                var picked = fallback is not null && ignoreBrowser && RecentMediaStore.IsBrowserSource(fallback.SourceAppUserModelId)
                    ? null
                    : fallback;
                return (picked, failDebug);
            }
            catch
            {
                return (null, failDebug);
            }
        }
    }

    private static async Task<(MediaSessionInfo Info, (string AppId, int PlaybackStatus, string? Title, bool IsRef) Candidate)>
        ProbeSessionAsync(
            int index,
            GlobalSystemMediaTransportControlsSession session,
            GlobalSystemMediaTransportControlsSession? current,
            TimeSpan winRtCallTimeout)
    {
        var appId = session.SourceAppUserModelId ?? "";
        var isRef = current is not null && ReferenceEquals(session, current);

        bool hasTimeline = false, hasGenre = false, hasTitle = false;
        var pbStatus = -1;
        string? title = null;

        try
        {
            var tl = session.GetTimelineProperties();
            hasTimeline = tl is not null && HasPositiveTimelineDuration(tl.StartTime, tl.EndTime);

            try { pbStatus = (int)(session.GetPlaybackInfo()?.PlaybackStatus ?? 0); } catch { }

            var props = await TryGetMediaPropertiesWithTimeoutAsync(session, winRtCallTimeout).ConfigureAwait(false);
            title = props?.Title?.Trim();
            hasTitle = !string.IsNullOrWhiteSpace(title);
            hasGenre = props?.Genres is { Count: > 0 };
        }
        catch { /* 会话正在消失或响应超时，按当前已知字段计分 */ }

        var isPlaying = pbStatus == (int)PlaybackStatus.Playing;
        return (
            new MediaSessionInfo(index, appId, hasTimeline, hasGenre, hasTitle, isPlaying),
            (appId, pbStatus, title, isRef));
    }

    /// <summary>
    /// 将 SMTC <c>SourceAppId</c> 解析为安全的启动方案（纯逻辑可注入依赖，便于离线单测）。
    /// 支持：绝对 exe 路径、KnownFolder <c>{GUID}\...</c> 路径、Packaged AUMID（含 <c>!</c>）、
    /// App Paths 注册表、常见播放器默认路径、开始菜单快捷方式及已注册短 AUMID（如 MSEdge / Chrome）。
    /// </summary>
    internal static MediaLaunchPlan? ResolveLaunchPlan(
        string? sourceAppId,
        Func<string, bool>? fileExists = null,
        Func<Guid, string?>? resolveKnownFolder = null,
        Func<string, string?>? lookupAppPath = null,
        Func<string, string?>? lookupStartMenuShortcut = null)
    {
        if (string.IsNullOrWhiteSpace(sourceAppId)) return null;

        var raw = sourceAppId.Trim().Trim('"');
        if (raw.Length == 0 || raw.IndexOfAny(['\r', '\n', '\0']) >= 0) return null;

        var exists = fileExists ?? File.Exists;
        var knownFolder = resolveKnownFolder ?? ResolveKnownFolderPath;
        var appPathLookup = lookupAppPath ?? LookupAppPathRegistry;
        var shortcutLookup = lookupStartMenuShortcut ?? LookupStartMenuShortcut;

        // SourceAppId 来自任意进程的 SMTC 会话：所有 exe 方案都必须是本地盘符绝对路径，
        // 拒绝 UNC/网络路径（\\host\share、//host、\\?\UNC\…），避免点击时触发 SMB/NTLM 认证与远程启动
        static MediaLaunchPlan? ExePlan(string path)
            => IsSafeLocalExePath(path)
                ? new MediaLaunchPlan(path, null, Path.GetDirectoryName(path), UseShellExecute: true)
                : null;

        // 1. 直接绝对 exe 路径（如 D:\Apps\VLC\vlc.exe）
        if (Path.IsPathRooted(raw))
        {
            if (raw.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && exists(raw))
            {
                return ExePlan(raw);
            }
            return null;
        }

        // 2. KnownFolder GUID 路径（如 {6D809377-6AF0-444B-8957-A3773F02200E}\NetEase\CloudMusic\cloudmusic.exe）
        if (raw.StartsWith('{'))
        {
            var resolved = TryExpandKnownFolderPath(raw, knownFolder);
            if (!string.IsNullOrEmpty(resolved)
                && resolved.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                && exists(resolved))
            {
                return ExePlan(resolved);
            }

            // 路径对应文件被移走时，尝试按文件名走后续查找（如重装到别的盘）
            var fallbackFile = Path.GetFileName(raw);
            if (!string.IsNullOrEmpty(fallbackFile) && fallbackFile.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            {
                var found = TryLocateExeByName(fallbackFile, exists, appPathLookup, shortcutLookup);
                if (found is not null)
                    return ExePlan(found);
            }
            return null;
        }

        // 3. Packaged UWP / Store / MSIX AUMID（包含 '!'）
        if (raw.Contains('!'))
        {
            return IsSafeAppsFolderAumid(raw)
                ? new MediaLaunchPlan("explorer.exe", $@"shell:AppsFolder\{raw}", null, UseShellExecute: false)
                : null;
        }

        // 4. 已知别名或裸 exe 名（如 cloudmusic.exe / Spotify.exe / MSEdge / Chrome）
        foreach (var candidateExe in GetCandidateExeNames(raw))
        {
            var found = TryLocateExeByName(candidateExe, exists, appPathLookup, shortcutLookup);
            if (found is not null)
            {
                return ExePlan(found);
            }
        }

        // 5. 已注册的知名短 AUMID 兜底（如 MSEdge / Chrome）
        if (IsKnownShortAppsFolderId(raw) && IsSafeAppsFolderAumid(raw))
        {
            return new MediaLaunchPlan("explorer.exe", $@"shell:AppsFolder\{raw}", null, UseShellExecute: false);
        }

        return null;
    }

    /// <summary>
    /// 纯字符串校验：仅接受 <c>X:\...\*.exe</c> 形式的本地盘符绝对路径。
    /// 拒绝 UNC（<c>\\</c>、<c>//</c>）、设备/长路径前缀（<c>\\?\</c>、<c>\\.\</c>，含 <c>\\?\UNC\</c>）、相对路径与非 exe。
    /// </summary>
    internal static bool IsSafeLocalExePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        if (path.Length < 4 || path.IndexOfAny(['\r', '\n', '\0', '"']) >= 0) return false;
        if (!char.IsAsciiLetter(path[0]) || path[1] != ':' || (path[2] != '\\' && path[2] != '/')) return false;
        // 盘符之后不应再出现 UNC/设备前缀或备用数据流（如 C:\x.exe:ads）
        if (path.IndexOf(':', 2) >= 0) return false;
        return path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>运行时再确认：本地固定盘上真实存在的 exe（可移动盘/网络映射盘/光驱一律拒绝）。</summary>
    private static bool IsLaunchableLocalExe(string path)
    {
        if (!IsSafeLocalExePath(path)) return false;
        try
        {
            var full = Path.GetFullPath(path);
            if (!IsSafeLocalExePath(full)) return false;
            var root = Path.GetPathRoot(full);
            if (string.IsNullOrEmpty(root)) return false;
            if (new DriveInfo(root).DriveType != DriveType.Fixed) return false;
            return File.Exists(full);
        }
        catch
        {
            return false;
        }
    }

    internal static bool TryLaunchSourceApp(string sourceAppId)
    {
        var plan = ResolveLaunchPlan(sourceAppId);
        if (plan is null) return false;

        // exe 方案在 Process.Start 前再校验一次（explorer.exe + AppsFolder AUMID 方案不受影响）
        if (plan.Value.UseShellExecute && !IsLaunchableLocalExe(plan.Value.FileName))
        {
            System.Diagnostics.Debug.WriteLine($"[media] 拒绝启动非本地 exe: {plan.Value.FileName}");
            return false;
        }

        try
        {
            var psi = new ProcessStartInfo(plan.Value.FileName)
            {
                UseShellExecute = plan.Value.UseShellExecute,
            };

            if (!string.IsNullOrWhiteSpace(plan.Value.WorkingDirectory))
                psi.WorkingDirectory = plan.Value.WorkingDirectory;

            if (!string.IsNullOrWhiteSpace(plan.Value.Argument))
                psi.ArgumentList.Add(plan.Value.Argument);

            Process.Start(psi);
            return true;
        }
        catch (Exception ex)
        {
            Diag.RecordSwallowed("MediaPlayerLaunchResolver", ex);
            System.Diagnostics.Debug.WriteLine($"[media] 启动播放器失败 ({sourceAppId}): {ex.Message}");
            return false;
        }
    }

    private static string? TryExpandKnownFolderPath(string raw, Func<Guid, string?> resolveKnownFolder)
    {
        var closeBrace = raw.IndexOf('}');
        if (closeBrace <= 1 || closeBrace + 1 >= raw.Length) return null;

        var guidText = raw[1..closeBrace];
        if (!Guid.TryParse(guidText, out var folderId)) return null;

        var tail = raw[(closeBrace + 1)..].TrimStart('\\', '/');
        if (string.IsNullOrWhiteSpace(tail) || tail.Contains("..", StringComparison.Ordinal))
            return null;

        var baseDir = resolveKnownFolder(folderId);
        if (string.IsNullOrWhiteSpace(baseDir)) return null;

        try
        {
            return Path.Combine(baseDir, tail);
        }
        catch
        {
            return null;
        }
    }

    private static string? TryLocateExeByName(
        string exeName,
        Func<string, bool> fileExists,
        Func<string, string?> lookupAppPath,
        Func<string, string?> lookupStartMenuShortcut)
    {
        if (string.IsNullOrWhiteSpace(exeName)) return null;

        // 1) Windows App Paths 注册表
        var fromReg = lookupAppPath(exeName);
        if (!string.IsNullOrWhiteSpace(fromReg) && fileExists(fromReg))
            return fromReg;

        // 2) 常见播放器标准安装目录
        foreach (var candidate in GetKnownInstallCandidates(exeName))
        {
            if (fileExists(candidate)) return candidate;
        }

        // 3) 开始菜单快捷方式目标解析（兼容用户装在 D:\Apps 等自定义路径的程序）
        var fromStartMenu = lookupStartMenuShortcut(exeName);
        if (!string.IsNullOrWhiteSpace(fromStartMenu) && fileExists(fromStartMenu))
            return fromStartMenu;

        return null;
    }

    private static IReadOnlyList<string> GetCandidateExeNames(string sourceAppId)
    {
        var lower = sourceAppId.ToLowerInvariant();
        if (lower.Contains("cloudmusic") || lower.Contains("netease") || lower.Contains("inflink"))
            return ["cloudmusic.exe"];
        if (lower.Contains("spotify"))
            return ["Spotify.exe"];
        if (lower.Contains("qqmusic"))
            return ["QQMusic.exe"];
        if (lower.Contains("kugou"))
            return ["KuGou.exe"];
        if (lower.Contains("kwmusic") || lower.Contains("kuwo"))
            return ["kwmusic.exe"];
        if (lower.Contains("msedge") || lower.Contains("microsoftedge"))
            return ["msedge.exe"];
        if (lower.Contains("chrome") && !lower.Contains("edge"))
            return ["chrome.exe"];
        if (lower.Contains("firefox"))
            return ["firefox.exe"];
        if (lower.Contains("brave"))
            return ["brave.exe"];
        if (lower.Contains("vlc"))
            return ["vlc.exe"];
        if (lower.Contains("potplayer"))
            return ["PotPlayerMini64.exe", "PotPlayerMini.exe", "PotPlayer64.exe"];
        if (lower.Contains("bilibili"))
            return ["bilibili.exe"];
        if (lower.Contains("yesplaymusic"))
            return ["YesPlayMusic.exe"];
        if (lower.Contains("lx-music"))
            return ["lx-music-desktop.exe"];
        if (lower.Contains("foobar2000"))
            return ["foobar2000.exe"];
        if (lower.Contains("musicbee"))
            return ["MusicBee.exe"];

        var file = Path.GetFileName(sourceAppId);
        if (!string.IsNullOrWhiteSpace(file)
            && file.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
            && file.IndexOfAny(Path.GetInvalidFileNameChars()) < 0)
        {
            return [file];
        }

        return [];
    }

    private static IEnumerable<string> GetKnownInstallCandidates(string exeName)
    {
        var pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);

        if (exeName.Equals("cloudmusic.exe", StringComparison.OrdinalIgnoreCase))
        {
            if (!string.IsNullOrEmpty(pf)) yield return Path.Combine(pf, "NetEase", "CloudMusic", "cloudmusic.exe");
            if (!string.IsNullOrEmpty(pf86)) yield return Path.Combine(pf86, "NetEase", "CloudMusic", "cloudmusic.exe");
            if (!string.IsNullOrEmpty(local)) yield return Path.Combine(local, "NetEase", "CloudMusic", "cloudmusic.exe");
        }
        else if (exeName.Equals("Spotify.exe", StringComparison.OrdinalIgnoreCase))
        {
            if (!string.IsNullOrEmpty(roaming)) yield return Path.Combine(roaming, "Spotify", "Spotify.exe");
            if (!string.IsNullOrEmpty(local)) yield return Path.Combine(local, "Microsoft", "WindowsApps", "Spotify.exe");
        }
        else if (exeName.Equals("msedge.exe", StringComparison.OrdinalIgnoreCase))
        {
            if (!string.IsNullOrEmpty(pf86)) yield return Path.Combine(pf86, "Microsoft", "Edge", "Application", "msedge.exe");
            if (!string.IsNullOrEmpty(pf)) yield return Path.Combine(pf, "Microsoft", "Edge", "Application", "msedge.exe");
        }
        else if (exeName.Equals("chrome.exe", StringComparison.OrdinalIgnoreCase))
        {
            if (!string.IsNullOrEmpty(pf)) yield return Path.Combine(pf, "Google", "Chrome", "Application", "chrome.exe");
            if (!string.IsNullOrEmpty(pf86)) yield return Path.Combine(pf86, "Google", "Chrome", "Application", "chrome.exe");
            if (!string.IsNullOrEmpty(local)) yield return Path.Combine(local, "Google", "Chrome", "Application", "chrome.exe");
        }
        else if (exeName.Equals("QQMusic.exe", StringComparison.OrdinalIgnoreCase))
        {
            if (!string.IsNullOrEmpty(pf86)) yield return Path.Combine(pf86, "Tencent", "QQMusic", "QQMusic.exe");
            if (!string.IsNullOrEmpty(pf)) yield return Path.Combine(pf, "Tencent", "QQMusic", "QQMusic.exe");
        }
        else if (exeName.Equals("vlc.exe", StringComparison.OrdinalIgnoreCase))
        {
            if (!string.IsNullOrEmpty(pf)) yield return Path.Combine(pf, "VideoLAN", "VLC", "vlc.exe");
            if (!string.IsNullOrEmpty(pf86)) yield return Path.Combine(pf86, "VideoLAN", "VLC", "vlc.exe");
        }
        else if (exeName.Equals("firefox.exe", StringComparison.OrdinalIgnoreCase))
        {
            if (!string.IsNullOrEmpty(pf)) yield return Path.Combine(pf, "Mozilla Firefox", "firefox.exe");
            if (!string.IsNullOrEmpty(pf86)) yield return Path.Combine(pf86, "Mozilla Firefox", "firefox.exe");
        }
    }

    private static bool IsKnownShortAppsFolderId(string raw)
        => raw.Equals("MSEdge", StringComparison.OrdinalIgnoreCase)
            || raw.Equals("Chrome", StringComparison.OrdinalIgnoreCase);

    internal static bool IsSafeAppsFolderAumid(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw) || raw.Length > 256) return false;
        if (raw.Contains("..", StringComparison.Ordinal)) return false;

        foreach (var c in raw)
        {
            if (!(char.IsLetterOrDigit(c) || c is '.' or '_' or '-' or '!'))
                return false;
        }

        return true;
    }

    private static string? LookupAppPathRegistry(string exeName)
    {
        var subKey = $@"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\{exeName}";
        foreach (var root in new[] { Registry.CurrentUser, Registry.LocalMachine })
        {
            try
            {
                using var key = root.OpenSubKey(subKey);
                if (key?.GetValue(null) is string value && !string.IsNullOrWhiteSpace(value))
                {
                    var trimmed = value.Trim().Trim('"');
                    if (trimmed.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                        return trimmed;
                }
            }
            catch { }
        }
        return null;
    }

    private static string? LookupStartMenuShortcut(string exeName)
    {
        string[] roots =
        [
            Environment.GetFolderPath(Environment.SpecialFolder.Programs),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms),
        ];

        foreach (var root in roots)
        {
            if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root)) continue;
            try
            {
                foreach (var lnk in Directory.EnumerateFiles(root, "*.lnk", SearchOption.AllDirectories))
                {
                    var lnkName = Path.GetFileNameWithoutExtension(lnk);
                    if (lnkName.Contains("uninstall", StringComparison.OrdinalIgnoreCase)
                        || lnkName.Contains("卸载", StringComparison.Ordinal))
                    {
                        continue;
                    }

                    var target = TryReadShortcutTarget(lnk);
                    if (string.IsNullOrWhiteSpace(target)) continue;

                    if (string.Equals(Path.GetFileName(target), exeName, StringComparison.OrdinalIgnoreCase))
                        return target;
                }
            }
            catch { }
        }

        return null;
    }

    private static string? ResolveKnownFolderPath(Guid folderId)
    {
        var id = folderId;
        IntPtr ptr = IntPtr.Zero;
        try
        {
            var hr = SHGetKnownFolderPath(in id, 0, IntPtr.Zero, out ptr);
            return hr == 0 && ptr != IntPtr.Zero ? Marshal.PtrToStringUni(ptr) : null;
        }
        catch
        {
            return null;
        }
        finally
        {
            if (ptr != IntPtr.Zero) Marshal.FreeCoTaskMem(ptr);
        }
    }

    [LibraryImport("shell32.dll")]
    private static partial int SHGetKnownFolderPath(
        in Guid rfid,
        uint dwFlags,
        IntPtr hToken,
        out IntPtr ppszPath);

    private static string? TryReadShortcutTarget(string linkPath)
    {
        try
        {
            var link = (IShellLinkW)new ShellLink();
            ((IPersistFile)link).Load(linkPath, 0);

            var buffer = new char[260];
            link.GetPath(buffer, buffer.Length, IntPtr.Zero, 4);

            var end = Array.IndexOf(buffer, '\0');
            var path = new string(buffer, 0, end < 0 ? buffer.Length : end).Trim();
            return string.IsNullOrEmpty(path) ? null : path;
        }
        catch
        {
            return null;
        }
    }

    [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
    private class ShellLink { }

    [ComImport,
     InterfaceType(ComInterfaceType.InterfaceIsIUnknown),
     Guid("000214F9-0000-0000-C000-000000000046")]
    private interface IShellLinkW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 1)] char[] pszFile,
            int cch, IntPtr pfd, uint fFlags);
        void GetIDList(out IntPtr ppidl);
        void SetIDList(IntPtr pidl);
        void GetDescription([Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 1)] char[] pszName, int cch);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string pszName);
        void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 1)] char[] pszDir, int cch);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string pszDir);
        void GetArguments([Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 1)] char[] pszArgs, int cch);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string pszArgs);
        void GetHotkey(out short pwHotkey);
        void SetHotkey(short wHotkey);
        void GetShowCmd(out int piShowCmd);
        void SetShowCmd(int iShowCmd);
        void GetIconLocation([Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 1)] char[] pszIconPath,
            int cch, out int piIcon);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string pszIconPath, int iIcon);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string pszPathRel, uint dwReserved);
        void Resolve(IntPtr hwnd, uint fFlags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string pszFile);
    }

    [ComImport,
     InterfaceType(ComInterfaceType.InterfaceIsIUnknown),
     Guid("0000010B-0000-0000-C000-000000000046")]
    private interface IPersistFile
    {
        void GetClassID(out Guid pClassID);
        [PreserveSig] int IsDirty();
        void Load([MarshalAs(UnmanagedType.LPWStr)] string pszFileName, uint dwMode);
        void Save([MarshalAs(UnmanagedType.LPWStr)] string pszFileName,
            [MarshalAs(UnmanagedType.Bool)] bool fRemember);
        void SaveCompleted([MarshalAs(UnmanagedType.LPWStr)] string pszFileName);
        void GetCurFile([MarshalAs(UnmanagedType.LPWStr)] out string ppszFileName);
    }
}
