using System.Text;
using System.Text.RegularExpressions;

namespace Shima.Core;

/// <summary>日语初学者伴学插件的收起态显示模式。</summary>
public enum JapaneseStudyMode
{
    /// <summary>收起态主行显示「漢字（かな）」假名括号注音，副行保留中文译文。</summary>
    Furigana = 0,

    /// <summary>收起态主行显示日语原文，副行显示罗马音（若可用）。</summary>
    Romaji = 1,
}

/// <summary>单句日语歌词的伴学解析视图。</summary>
public readonly record struct JapaneseLyricView(
    bool IsJapanese,
    string PlainText,
    string FuriganaText,
    string? Romaji,
    string? Translation);

/// <summary>
/// 零依赖纯 C# 日语初学者假名注音引擎。
///
/// 职责：
/// 1. 严格识别日语歌曲/歌词行，绝不误伤中、英、韩歌曲；
/// 2. 保护已有行内注音（如 <c>無駄（むだ）</c>），绝不双重注音；
/// 3. 将网易云 <c>romalrc</c>/<c>yromalrc</c> 或 TTML <c>x-roman</c> 罗马音转为平假名；
/// 4. 基于假名锚点的全局 DP 对齐，在汉字团后精确插入 <c>（かな）</c>（兼容助词 <c>は↔わ</c>/<c>へ↔え</c>/<c>を↔お</c>、片假名长音 <c>ー</c> 与诗意当て字）；
/// 5. 对齐失败或缺少音标时安全回落原文，绝不编造错误读音。
/// </summary>
public static partial class JapaneseFurigana
{
    private const int InfCost = 1_000_000;
    private const int MaxAnnotateTextLength = 256;
    private const int MaxAnnotateTargetLength = 512;
    private const int MaxAnnotatePhoneticLength = MaxAnnotateTargetLength * 4;

    /// <summary>匹配已有行内汉字注音（如 成（な）、無駄(むだ)）。</summary>
    [GeneratedRegex(
        @"[\u4E00-\u9FFF\u3400-\u4DBF\u3005-\u3007]+[（(][\u3041-\u3096\u30A1-\u30FA\u30FC\u309D\u309E\u30FD\u30FE]+(?:[\s・][\u3041-\u3096\u30A1-\u30FA\u30FC\u309D\u309E\u30FD\u30FE]+)*[）)]",
        RegexOptions.CultureInvariant)]
    private static partial Regex InlineFuriganaPattern();

    [GeneratedRegex(
        @"(?<kanji>[\u4E00-\u9FFF\u3400-\u4DBF\u3005-\u3007]+)[（(][\u3041-\u3096\u30A1-\u30FA\u30FC\u309D\u309E\u30FD\u30FE]+(?:[\s・][\u3041-\u3096\u30A1-\u30FA\u30FC\u309D\u309E\u30FD\u30FE]+)*[）)]",
        RegexOptions.CultureInvariant)]
    private static partial Regex StripInlineFuriganaPattern();

    private enum SegmentKind
    {
        Other,
        Kanji,
        Kana,
        Latin,
    }

    private readonly record struct Segment(SegmentKind Kind, int Start, int Length, string Normalized);

    /// <summary>判断文本或曲目是否属于日语内容（严防误伤中文/英文/韩文歌曲）。</summary>
    public static bool IsJapaneseTrackOrLine(string? text, string? phonetic = null)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;

        var hasKana = false;
        var hasKanji = false;
        foreach (var c in text)
        {
            if (IsHangul(c)) return false;
            if (IsKanaLetter(c)) hasKana = true;
            else if (IsKanji(c)) hasKanji = true;
        }

        if (hasKana) return true;
        if (hasKanji && !string.IsNullOrWhiteSpace(phonetic))
            return LooksLikeJapaneseRomaji(phonetic);

        return false;
    }

    /// <summary>检测行内是否已存在人工标注的「漢字（かな）」或「漢字(かな)」。</summary>
    public static bool HasInlineFurigana(string? text)
        => !string.IsNullOrWhiteSpace(text) && InlineFuriganaPattern().IsMatch(text);

    /// <summary>剥离已有行内注音括号，还原纯净日语原文。</summary>
    public static string StripInlineFurigana(string text)
        => string.IsNullOrEmpty(text) ? text : StripInlineFuriganaPattern().Replace(text, "${kanji}");

    /// <summary>解析一行歌词，生成供伴学卡和微胶囊共用的完整分层视图。</summary>
    public static JapaneseLyricView Analyze(
        string? text,
        string? phonetic,
        string? translation = null,
        bool trackIsJapanese = false)
    {
        var raw = text?.Trim() ?? "";
        var romaji = string.IsNullOrWhiteSpace(phonetic) ? null : phonetic.Trim();
        var trans = string.IsNullOrWhiteSpace(translation) ? null : translation.Trim();
        if (raw.Length == 0)
            return new JapaneseLyricView(false, "", "", romaji, trans);

        var isJapanese = IsJapaneseTrackOrLine(raw, romaji)
            || (trackIsJapanese && ContainsKanjiOrKana(raw) && !ContainsHangul(raw));
        if (!isJapanese)
            return new JapaneseLyricView(false, raw, raw, romaji, trans);

        var hasInline = HasInlineFurigana(raw);
        var plain = hasInline ? StripInlineFurigana(raw) : raw;
        var furigana = hasInline ? raw : AnnotateWithFurigana(raw, romaji);
        return new JapaneseLyricView(true, plain, furigana, romaji, trans);
    }

    /// <summary>按伴学模式格式化收起态紧凑微胶囊的主行与副行。</summary>
    public static (string? Line, string? Sub) FormatCompact(
        string? line,
        string? sub,
        string? phonetic,
        JapaneseStudyMode mode,
        bool trackIsJapanese = false)
    {
        if (string.IsNullOrWhiteSpace(line)) return (line, sub);

        var romaji = string.IsNullOrWhiteSpace(phonetic) ? null : phonetic.Trim();
        var isJapanese = IsJapaneseTrackOrLine(line, romaji)
            || (trackIsJapanese && ContainsKanjiOrKana(line) && !ContainsHangul(line));
        if (!isJapanese) return (line, sub);

        if (mode == JapaneseStudyMode.Romaji)
        {
            if (romaji is null) return (line, sub);
            var plain = HasInlineFurigana(line) ? StripInlineFurigana(line) : line;
            return (plain, romaji);
        }

        // Furigana 模式：主行标注「漢字（かな）」，副行保留中文译文
        var annotated = HasInlineFurigana(line) ? line : AnnotateWithFurigana(line, romaji);
        return (annotated, sub);
    }

    /// <summary>
    /// 将日语罗马音（兼容 Hepburn / Kunrei / 网易云分音节空格 / 促音 / 拨音 / 长音符号）转为平假名。
    /// 无法完整按合法日语罗马音切分的拉丁/英文词（如 <c>love</c>、<c>baby</c>、<c>don't</c>）原样保留，避免局部拆碎成半假名乱码。
    /// </summary>
    public static string RomajiToHiragana(string? romaji)
        => RomajiToHiraganaCore(romaji, preservedLatinWords: null);

    private static string RomajiToHiraganaCore(string? romaji, IReadOnlyList<string>? preservedLatinWords)
    {
        if (string.IsNullOrWhiteSpace(romaji)) return "";

        var normalized = NormalizeRomajiInput(romaji);
        var sb = new StringBuilder(normalized.Length);
        var tokenBuf = new StringBuilder(32);
        var i = 0;
        var len = normalized.Length;

        while (i < len)
        {
            var c = normalized[i];

            if (char.IsWhiteSpace(c))
            {
                i++;
                continue;
            }

            if (c == '\'')
            {
                i++;
                continue;
            }

            if (IsRomajiProlongedMark(c))
            {
                // 罗马音中的连字符长音（如 hi-ro-）转为长音符号 ー
                if (sb.Length > 0 && IsHiraganaOrProlonged(sb[^1]))
                    sb.Append('ー');
                i++;
                continue;
            }

            if (c < 'a' || c > 'z')
            {
                sb.Append(c);
                i++;
                continue;
            }

            var wordEnd = ScanRomajiWordEnd(normalized, i);
            var word = normalized.AsSpan(i, wordEnd - i);

            // 1. 网易云带空格的促音：如 "ma t te" / "i s sho" / "ma t chi"（仅在后接合法日语罗马音词时成立）
            if (word.Length == 1 && IsSokuonConsonant(c) && wordEnd < len && normalized[wordEnd] == ' ')
            {
                var nextIdx = wordEnd + 1;
                while (nextIdx < len && normalized[nextIdx] == ' ') nextIdx++;
                if (nextIdx < len && normalized[nextIdx] is >= 'a' and <= 'z')
                {
                    var nextChar = normalized[nextIdx];
                    var sokuonMatchesNext = nextChar == c
                        || (c == 't' && nextChar == 'c' && nextIdx + 1 < len && normalized[nextIdx + 1] == 'h');
                    if (sokuonMatchesNext)
                    {
                        var nextWordEnd = ScanRomajiWordEnd(normalized, nextIdx);
                        if (TryConvertRomajiToken(normalized.AsSpan(nextIdx, nextWordEnd - nextIdx), tokenBuf))
                        {
                            sb.Append('っ');
                            i = nextIdx;
                            continue;
                        }
                    }
                }
            }

            // 2. 整词校验并转写合法日语罗马音
            if (TryConvertRomajiToken(word, tokenBuf))
            {
                sb.Append(tokenBuf);
                i = wordEnd;
                continue;
            }

            // 3. 无空格混排兜底（如 "bokunobabygawarau"）：按原文拉丁词拆分，保留英文词原样、仅转写其余日语罗马音段
            if (preservedLatinWords is { Count: > 0 }
                && TryConvertTokenWithEmbeddedLatin(word, preservedLatinWords, tokenBuf, depth: 0))
            {
                sb.Append(tokenBuf);
                i = wordEnd;
                continue;
            }

            // 4. 非合法日语罗马音词（如 love / baby / world / don't）：整词原样保留，绝不半转写破坏拉丁对齐
            sb.Append(word);
            i = wordEnd;
        }

        return sb.ToString();
    }

    private static bool IsRomajiProlongedMark(char c) => c is '-' or 'ー' or '―' or '−';

    private static int ScanRomajiWordEnd(string s, int start)
    {
        var end = start;
        var len = s.Length;
        while (end < len)
        {
            var ch = s[end];
            if ((ch is >= 'a' and <= 'z') || ch == '\'' || IsRomajiProlongedMark(ch))
            {
                end++;
                continue;
            }
            break;
        }
        return end;
    }

    /// <summary>
    /// 严格校验并整词转写合法日语罗马音词。
    /// 任一字符无法按完整罗马音规则消费（或含非日语歌词罗马音字母 <c>l</c>/<c>x</c> 或非 <c>n'</c> 撇号）时返回 <c>false</c>，
    /// 防止英文词被部分转成假名乱码（如 <c>love</c>→<c>ぉゔぇ</c>、<c>baby</c>→<c>ばby</c>）。
    /// </summary>
    private static bool TryConvertRomajiToken(ReadOnlySpan<char> token, StringBuilder dst)
    {
        dst.Clear();
        var len = token.Length;
        if (len == 0) return false;

        // 歌曲罗马音中不出现 l / x（避免 la/li/lu/le/lo/xa..xo 把 love / live / alone / xoxo 误转成小假名）
        for (var k = 0; k < len; k++)
        {
            if (token[k] is 'l' or 'x' or 'q') return false;
        }

        var i = 0;
        while (i < len)
        {
            var c = token[i];

            if (IsRomajiProlongedMark(c))
            {
                if (dst.Length == 0 || !IsHiraganaOrProlonged(dst[^1]))
                    return false;
                dst.Append('ー');
                i++;
                continue;
            }

            // 撇号在日语罗马音中仅允许紧跟在拨音 n 之后（如 shin'ai）；其他位置多为英文缩略（i'm / you're / it's）
            if (c == '\'')
                return false;

            if (c < 'a' || c > 'z')
                return false;

            // 1. 促音：tch -> っ + ch...（后续 ch... 必须在下一轮成功匹配完整音节，自动拦截英文 watch/catch）
            if (i + 2 < len && c == 't' && token[i + 1] == 'c' && token[i + 2] == 'h')
            {
                dst.Append('っ');
                i++;
                continue;
            }

            // 2. 相邻双写辅音促音：kk / ss / tt / pp / cc 等（排除 nn / mm，单独按拨音处理）
            if (IsSokuonConsonant(c) && i + 1 < len && token[i + 1] == c)
            {
                dst.Append('っ');
                i++;
                continue;
            }

            // 3. 传统 Hepburn 唇音前拨音：mb / mp / mm -> ん + b/p/m
            if (c == 'm' && i + 1 < len && token[i + 1] is 'b' or 'p' or 'm')
            {
                dst.Append('ん');
                i++;
                continue;
            }

            // 4. 拨音 n / n' / nn
            if (c == 'n')
            {
                if (i + 1 >= len)
                {
                    dst.Append('ん');
                    i++;
                    continue;
                }

                var next = token[i + 1];
                if (next == '\'')
                {
                    dst.Append('ん');
                    i += 2;
                    continue;
                }

                if (next == 'n')
                {
                    if (i + 2 < len && (IsAsciiVowel(token[i + 2]) || token[i + 2] == 'y'))
                    {
                        dst.Append('ん');
                        i++;
                    }
                    else
                    {
                        dst.Append('ん');
                        i += 2;
                    }
                    continue;
                }

                if (!IsAsciiVowel(next) && next != 'y')
                {
                    dst.Append('ん');
                    i++;
                    continue;
                }
            }

            // 5. 最长匹配：3 -> 2 -> 1 字母假名表
            if (TryMatchMora(token, i, out var kana, out var consumed))
            {
                dst.Append(kana);
                i += consumed;
                continue;
            }

            return false;
        }

        return dst.Length > 0;
    }

    private static bool TryConvertTokenWithEmbeddedLatin(
        ReadOnlySpan<char> token,
        IReadOnlyList<string> preservedLatinWords,
        StringBuilder dst,
        int depth)
    {
        if (depth >= 4 || token.Length < 3) return false;

        foreach (var word in preservedLatinWords)
        {
            if (word.Length < 2 || word.Length >= token.Length) continue;

            var searchStart = 0;
            while (searchStart <= token.Length - word.Length)
            {
                var rel = token[searchStart..].IndexOf(word.AsSpan(), StringComparison.Ordinal);
                if (rel < 0) break;
                var idx = searchStart + rel;
                searchStart = idx + 1;

                var left = token[..idx];
                var right = token[(idx + word.Length)..];

                var leftBuf = new StringBuilder(left.Length);
                var leftOk = left.Length == 0
                    || TryConvertRomajiToken(left, leftBuf)
                    || TryConvertTokenWithEmbeddedLatin(left, preservedLatinWords, leftBuf, depth + 1);
                if (!leftOk) continue;

                var rightBuf = new StringBuilder(right.Length);
                var rightOk = right.Length == 0
                    || TryConvertRomajiToken(right, rightBuf)
                    || TryConvertTokenWithEmbeddedLatin(right, preservedLatinWords, rightBuf, depth + 1);
                if (!rightOk) continue;

                dst.Clear();
                dst.Append(leftBuf);
                dst.Append(word);
                dst.Append(rightBuf);
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// 基于假名锚点全局 DP 对齐，在日语歌词汉字团后标注「（かな）」。
    /// 若已含注音、无汉字、无假名锚点、缺少音标或对齐失败，一律安全返回原文本。
    /// </summary>
    public static string AnnotateWithFurigana(string text, string? phonetic)
    {
        if (string.IsNullOrWhiteSpace(text) || string.IsNullOrWhiteSpace(phonetic))
            return text;

        if (text.Length > MaxAnnotateTextLength || phonetic.Length > MaxAnnotatePhoneticLength)
            return text;

        if (HasInlineFurigana(text))
            return text;

        var rawSegments = SegmentText(text);
        var hasKanji = false;
        var hasKanaAnchor = false;
        var alignSegments = new List<Segment>(rawSegments.Count);
        var alignIndices = new List<int>(rawSegments.Count);

        for (var idx = 0; idx < rawSegments.Count; idx++)
        {
            var seg = rawSegments[idx];
            if (seg.Kind == SegmentKind.Other) continue;
            if (seg.Kind == SegmentKind.Kanji) hasKanji = true;
            else if (seg.Kind == SegmentKind.Kana) hasKanaAnchor = true;
            alignSegments.Add(seg);
            alignIndices.Add(idx);
        }

        // 无汉字无需注音；纯汉字行无假名锚点时不做臆测，安全回落原文
        if (!hasKanji || !hasKanaAnchor)
            return text;

        // 收集原文中的拉丁词（按长度降序去重），供无空格混排拆分与合法罗马音英文词（如 you / time / no）双轨对齐
        List<string>? latinWords = null;
        string?[]? latinAsKana = null;
        for (var s = 0; s < alignSegments.Count; s++)
        {
            if (alignSegments[s].Kind != SegmentKind.Latin) continue;
            var norm = alignSegments[s].Normalized;
            latinWords ??= [];
            if (norm.Length >= 2 && !latinWords.Contains(norm, StringComparer.Ordinal))
                latinWords.Add(norm);

            var asKana = ExtractAlignmentTarget(RomajiToHiragana(norm));
            if (asKana.Length > 0 && !string.Equals(asKana, norm, StringComparison.Ordinal))
            {
                latinAsKana ??= new string?[alignSegments.Count];
                latinAsKana[s] = asKana;
            }
        }
        latinWords?.Sort(static (a, b) => b.Length.CompareTo(a.Length));

        var converted = RomajiToHiraganaCore(phonetic, latinWords);
        var target = ExtractAlignmentTarget(converted);
        if (target.Length == 0 || target.Length > MaxAnnotateTargetLength)
            return text;

        var segCount = alignSegments.Count;
        var targetLen = target.Length;
        var dp = new int[segCount + 1, targetLen + 1];
        var back = new int[segCount + 1, targetLen + 1];

        for (var s = 0; s <= segCount; s++)
        {
            for (var p = 0; p <= targetLen; p++)
            {
                dp[s, p] = InfCost;
                back[s, p] = -1;
            }
        }

        dp[0, 0] = 0;

        for (var s = 0; s < segCount; s++)
        {
            var seg = alignSegments[s];
            for (var j = 0; j <= targetLen; j++)
            {
                var baseCost = dp[s, j];
                if (baseCost >= InfCost) continue;

                switch (seg.Kind)
                {
                    case SegmentKind.Kana:
                        MatchKanaAnchorTransitions(seg.Normalized, target, j, baseCost, dp, back, s + 1);
                        break;

                    case SegmentKind.Latin:
                    {
                        var norm = seg.Normalized;
                        if (j + norm.Length <= targetLen
                            && target.AsSpan(j, norm.Length).SequenceEqual(norm.AsSpan()))
                        {
                            Relax(dp, back, s + 1, j + norm.Length, baseCost, j);
                        }

                        // 若英文词恰好也是合法日语罗马音（如 you->よう、time->ちめ、no->の），优先精确匹配其假名形式
                        var asKana = latinAsKana?[s];
                        if (asKana is not null
                            && j + asKana.Length <= targetLen
                            && target.AsSpan(j, asKana.Length).SequenceEqual(asKana.AsSpan()))
                        {
                            Relax(dp, back, s + 1, j + asKana.Length, baseCost + 1, j);
                        }

                        // 若罗马音把英文词转写成了假名（如 Love -> らぶ），允许吸收合理长度的假名但不加注音
                        var maxAbsorb = Math.Min((norm.Length * 3) + 2, targetLen - j);
                        for (var len = 1; len <= maxAbsorb; len++)
                        {
                            if (!IsHiraganaOrProlonged(target[j + len - 1])) break;
                            Relax(dp, back, s + 1, j + len, baseCost + 5 + len, j);
                        }
                        break;
                    }

                    case SegmentKind.Kanji:
                    {
                        var kanjiCount = seg.Length;
                        var maxLen = Math.Min((kanjiCount * 5) + 2, targetLen - j);
                        for (var len = 1; len <= maxLen; len++)
                        {
                            if (!IsHiraganaOrProlonged(target[j + len - 1])) break;
                            var penalty = len < kanjiCount
                                ? 10 * (kanjiCount - len)
                                : (len > 3 * kanjiCount ? 2 * (len - (3 * kanjiCount)) : 0);
                            Relax(dp, back, s + 1, j + len, baseCost + penalty, j);
                        }
                        break;
                    }
                }
            }
        }

        if (dp[segCount, targetLen] >= InfCost)
            return text;

        // 回溯每个对齐段在 target 中的起止区间
        var readingsByRawIndex = new Dictionary<int, string>();
        var pos = targetLen;
        for (var s = segCount - 1; s >= 0; s--)
        {
            var prev = back[s + 1, pos];
            if (prev < 0 || prev > pos) return text;
            if (alignSegments[s].Kind == SegmentKind.Kanji)
            {
                var reading = target.Substring(prev, pos - prev);
                if (reading.Length == 0) return text;
                readingsByRawIndex[alignIndices[s]] = reading;
            }
            pos = prev;
        }

        if (pos != 0 || readingsByRawIndex.Count == 0)
            return text;

        var output = new StringBuilder(text.Length + (readingsByRawIndex.Count * 8));
        for (var idx = 0; idx < rawSegments.Count; idx++)
        {
            var seg = rawSegments[idx];
            output.Append(text, seg.Start, seg.Length);
            if (readingsByRawIndex.TryGetValue(idx, out var reading))
            {
                output.Append('（');
                output.Append(reading);
                output.Append('）');
            }
        }

        return output.ToString();
    }

    private static void MatchKanaAnchorTransitions(
        string anchor,
        string target,
        int startTarget,
        int baseCost,
        int[,] dp,
        int[,] back,
        int nextSegIndex)
    {
        // 不含长音符号 ー 的常见路径：零分配线性逐字匹配
        if (!anchor.Contains('ー'))
        {
            if (startTarget + anchor.Length > target.Length) return;
            var cost = baseCost;
            for (var k = 0; k < anchor.Length; k++)
            {
                var prevAnchor = k > 0 ? anchor[k - 1] : '\0';
                var c = KanaCharMatchCost(anchor[k], target[startTarget + k], prevAnchor);
                if (c < 0) return;
                cost += c;
            }
            Relax(dp, back, nextSegIndex, startTarget + anchor.Length, cost, startTarget);
            return;
        }

        // 含片假名长音符号 ー 时，允许 ー 匹配 1 个元音/ー（代价 0）或兼容省略长音的罗马音（代价 3）。
        // 采用 1D 滚动 DP（按 d = ti - startTarget 逆序原地转移），彻底避免多长音符号引发的 2^k 指数回溯。
        var maxDelta = Math.Min(anchor.Length, target.Length - startTarget);
        Span<int> costs = maxDelta < 512 ? stackalloc int[maxDelta + 1] : new int[maxDelta + 1];
        costs.Fill(InfCost);
        costs[0] = baseCost;
        var minD = 0;
        var maxD = 0;

        for (var ai = 0; ai < anchor.Length; ai++)
        {
            var a = anchor[ai];
            var prevA = ai > 0 ? anchor[ai - 1] : '\0';
            var nextMinD = maxDelta + 1;
            var nextMaxD = -1;

            for (var d = maxD; d >= minD; d--)
            {
                var cur = costs[d];
                if (cur >= InfCost) continue;

                var ti = startTarget + d;
                if (ti < target.Length)
                {
                    var matchCost = KanaCharMatchCost(a, target[ti], prevA);
                    if (matchCost >= 0)
                    {
                        var advanceCost = cur + matchCost;
                        if (advanceCost < costs[d + 1])
                            costs[d + 1] = advanceCost;
                        if (costs[d + 1] < InfCost)
                        {
                            if (d + 1 < nextMinD) nextMinD = d + 1;
                            if (d + 1 > nextMaxD) nextMaxD = d + 1;
                        }
                    }
                }

                if (a == 'ー')
                {
                    var skipCost = cur + 3;
                    if (skipCost < InfCost)
                    {
                        costs[d] = skipCost;
                        if (d < nextMinD) nextMinD = d;
                        if (d > nextMaxD) nextMaxD = d;
                    }
                    else
                    {
                        costs[d] = InfCost;
                    }
                }
                else
                {
                    costs[d] = InfCost;
                }
            }

            if (nextMaxD < nextMinD) return;
            minD = nextMinD;
            maxD = nextMaxD;
        }

        for (var d = minD; d <= maxD; d++)
        {
            var finalCost = costs[d];
            if (finalCost < InfCost)
                Relax(dp, back, nextSegIndex, startTarget + d, finalCost, startTarget);
        }
    }

    private static int KanaCharMatchCost(char anchor, char target, char prevAnchor)
    {
        if (anchor == target) return 0;

        // 日语常用助词读音与书写差异：は↔わ、へ↔え、を↔お
        if ((anchor == 'は' && target == 'わ')
            || (anchor == 'へ' && target == 'え')
            || (anchor == 'を' && target == 'お'))
        {
            return 1;
        }

        // 四つ仮名（じ↔ぢ、ず↔づ）
        if ((anchor == 'ぢ' && target == 'じ')
            || (anchor == 'じ' && target == 'ぢ')
            || (anchor == 'づ' && target == 'ず')
            || (anchor == 'ず' && target == 'づ'))
        {
            return 1;
        }

        // 片假名长音 ー 匹配任一元音假名或 ー（如 ヒーロー <-> ひいろお / ひいろう / ひーろー）
        if (anchor == 'ー' && target is 'ー' or 'あ' or 'い' or 'う' or 'え' or 'お')
        {
            return 0;
        }

        // 长音拼写互换（おう <-> おお、えい <-> ええ）
        if (anchor == 'う' && target == 'お' && IsORowHiragana(prevAnchor)) return 1;
        if (anchor == 'お' && target == 'う' && IsORowHiragana(prevAnchor)) return 1;
        if (anchor == 'い' && target == 'え' && IsERowHiragana(prevAnchor)) return 1;
        if (anchor == 'え' && target == 'い' && IsERowHiragana(prevAnchor)) return 1;

        return -1;
    }

    private static void Relax(int[,] dp, int[,] back, int segIdx, int targetPos, int cost, int prevPos)
    {
        if (cost < dp[segIdx, targetPos])
        {
            dp[segIdx, targetPos] = cost;
            back[segIdx, targetPos] = prevPos;
        }
    }

    private static List<Segment> SegmentText(string text)
    {
        var list = new List<Segment>();
        var i = 0;
        while (i < text.Length)
        {
            var kind = ClassifyChar(text[i]);
            var start = i;
            i++;
            while (i < text.Length && ClassifyChar(text[i]) == kind) i++;

            var len = i - start;
            var normalized = kind switch
            {
                SegmentKind.Kana => NormalizeKanaSpan(text.AsSpan(start, len)),
                SegmentKind.Latin => text.Substring(start, len).ToLowerInvariant(),
                _ => "",
            };
            list.Add(new Segment(kind, start, len, normalized));
        }

        return list;
    }

    private static SegmentKind ClassifyChar(char c)
    {
        if (IsKanji(c)) return SegmentKind.Kanji;
        if (IsKanaChar(c)) return SegmentKind.Kana;
        if (char.IsAsciiLetterOrDigit(c)) return SegmentKind.Latin;
        return SegmentKind.Other;
    }

    private static string NormalizeKanaSpan(ReadOnlySpan<char> span)
    {
        var sb = new StringBuilder(span.Length);
        foreach (var c in span)
        {
            if (c is >= '\u30A1' and <= '\u30F6')
                sb.Append((char)(c - 0x60));
            else if (c == '\u30FD')
                sb.Append('\u309D');
            else if (c == '\u30FE')
                sb.Append('\u309E');
            else
                sb.Append(c);
        }
        return sb.ToString();
    }

    private static string ExtractAlignmentTarget(string hiragana)
    {
        var sb = new StringBuilder(hiragana.Length);
        foreach (var c in hiragana)
        {
            if (IsHiraganaOrProlonged(c))
                sb.Append(c);
            else if (char.IsAsciiLetterOrDigit(c))
                sb.Append(char.ToLowerInvariant(c));
        }
        return sb.ToString();
    }

    private static bool LooksLikeJapaneseRomaji(string phonetic)
    {
        var hasLetters = false;
        foreach (var c in phonetic)
        {
            // 含中文/韩文或带声调的汉语拼音字符直接排除
            if (IsKanji(c) || IsHangul(c) || IsPinyinToneChar(c))
                return false;
            if (char.IsLetter(c)) hasLetters = true;
        }

        if (!hasLetters) return false;

        var normalized = NormalizeRomajiInput(phonetic);
        var tokenCount = 0;
        var i = 0;
        while (i < normalized.Length)
        {
            while (i < normalized.Length && !char.IsAsciiLetter(normalized[i])) i++;
            if (i >= normalized.Length) break;

            var start = i;
            while (i < normalized.Length && (char.IsAsciiLetter(normalized[i]) || normalized[i] == '\'')) i++;
            var token = normalized[start..i].Trim('\'');
            if (token.Length == 0) continue;

            tokenCount++;
            if (!IsStrictJapaneseRomajiToken(token))
                return false;
        }

        return tokenCount > 0;
    }

    private static bool IsStrictJapaneseRomajiToken(string token)
    {
        // 日语标准罗马音中不出现 q / x / v / l，也不存在汉语拼音的 zh / -ng
        for (var k = 0; k < token.Length; k++)
        {
            if (token[k] is 'q' or 'x' or 'v' or 'l') return false;
        }

        if (token.Contains("zh", StringComparison.Ordinal)
            || token.EndsWith("ng", StringComparison.Ordinal))
        {
            return false;
        }

        var i = 0;
        var len = token.Length;
        while (i < len)
        {
            var c = token[i];
            if (c == '\'')
            {
                i++;
                continue;
            }

            if (i + 2 < len && c == 't' && token[i + 1] == 'c' && token[i + 2] == 'h')
            {
                i++;
                continue;
            }

            if (IsSokuonConsonant(c) && i + 1 < len && token[i + 1] == c)
            {
                i++;
                continue;
            }

            if (c == 'm' && i + 1 < len && token[i + 1] is 'b' or 'p' or 'm')
            {
                i++;
                continue;
            }

            if (c == 'n')
            {
                if (i + 1 >= len)
                {
                    i++;
                    continue;
                }

                var next = token[i + 1];
                if (next == '\'')
                {
                    i += 2;
                    continue;
                }

                if (next == 'n')
                {
                    i += (i + 2 < len && (IsAsciiVowel(token[i + 2]) || token[i + 2] == 'y')) ? 1 : 2;
                    continue;
                }

                if (!IsAsciiVowel(next) && next != 'y')
                {
                    i++;
                    continue;
                }
            }

            // 严格模式禁止汉语拼音常见音节 yi / wu 及独立 c（非 ch）
            if (i + 1 < len && ((c == 'y' && token[i + 1] == 'i') || (c == 'w' && token[i + 1] == 'u')))
                return false;
            if (c == 'c' && (i + 1 >= len || token[i + 1] != 'h'))
                return false;

            if (TryMatchMora(token, i, out _, out var consumed))
            {
                i += consumed;
                continue;
            }

            return false;
        }

        return true;
    }

    private static string NormalizeRomajiInput(string raw)
    {
        var sb = new StringBuilder(raw.Length + 8);
        foreach (var ch in raw)
        {
            var c = char.ToLowerInvariant(ch);
            switch (c)
            {
                case 'ā' or 'â': sb.Append("aa"); break;
                case 'ī' or 'î': sb.Append("ii"); break;
                case 'ū' or 'û': sb.Append("uu"); break;
                case 'ē' or 'ê': sb.Append("ee"); break;
                case 'ō' or 'ô': sb.Append("ou"); break;
                case '’' or '‘' or '`': sb.Append('\''); break;
                default: sb.Append(c); break;
            }
        }
        return sb.ToString();
    }

    private static bool TryMatchMora(ReadOnlySpan<char> s, int i, out string kana, out int consumed)
    {
        var rem = s.Length - i;

        if (rem >= 4)
        {
            var s4 = s.Slice(i, 4);
            if (s4 is "ltsu" or "xtsu")
            {
                kana = "っ";
                consumed = 4;
                return true;
            }
        }

        if (rem >= 3)
        {
            kana = s.Slice(i, 3) switch
            {
                "sha" => "しゃ", "shi" => "し", "shu" => "しゅ", "she" => "しぇ", "sho" => "しょ",
                "cha" => "ちゃ", "chi" => "ち", "chu" => "ちゅ", "che" => "ちぇ", "cho" => "ちょ",
                "tsu" => "つ", "tsa" => "つぁ", "tsi" => "つぃ", "tse" => "つぇ", "tso" => "つぉ",
                "kya" => "きゃ", "kyu" => "きゅ", "kyo" => "きょ", "kye" => "きぇ",
                "gya" => "ぎゃ", "gyu" => "ぎゅ", "gyo" => "ぎょ", "gye" => "ぎぇ",
                "sya" => "しゃ", "syu" => "しゅ", "syo" => "しょ", "sye" => "しぇ",
                "zya" => "じゃ", "zyu" => "じゅ", "zyo" => "じょ", "zye" => "じぇ",
                "jya" => "じゃ", "jyu" => "じゅ", "jyo" => "じょ", "jye" => "じぇ",
                "tya" => "ちゃ", "tyu" => "ちゅ", "tyo" => "ちょ", "tye" => "ちぇ",
                "cya" => "ちゃ", "cyu" => "ちゅ", "cyo" => "ちょ", "cye" => "ちぇ",
                "dya" => "ぢゃ", "dyu" => "ぢゅ", "dyo" => "ぢょ", "dye" => "ぢぇ",
                "nya" => "にゃ", "nyu" => "にゅ", "nyo" => "にょ", "nye" => "にぇ",
                "hya" => "ひゃ", "hyu" => "ひゅ", "hyo" => "ひょ", "hye" => "ひぇ",
                "bya" => "びゃ", "byu" => "びゅ", "byo" => "びょ", "bye" => "びぇ",
                "pya" => "ぴゃ", "pyu" => "ぴゅ", "pyo" => "ぴょ", "pye" => "ぴぇ",
                "mya" => "みゃ", "myu" => "みゅ", "myo" => "みょ", "mye" => "みぇ",
                "rya" => "りゃ", "ryu" => "りゅ", "ryo" => "りょ", "rye" => "りぇ",
                "fya" => "ふゃ", "fyu" => "ふゅ", "fyo" => "ふょ",
                "vya" => "ゔゃ", "vyu" => "ゔゅ", "vyo" => "ゔょ",
                "dzu" => "づ", "thi" => "てぃ", "dhi" => "でぃ", "twu" => "とぅ", "dwu" => "どぅ",
                "kwa" => "くぁ", "gwa" => "ぐぁ",
                "lya" or "xya" => "ゃ", "lyu" or "xyu" => "ゅ", "lyo" or "xyo" => "ょ",
                _ => "",
            };
            if (kana.Length > 0)
            {
                consumed = 3;
                return true;
            }
        }

        if (rem >= 2)
        {
            kana = s.Slice(i, 2) switch
            {
                "ka" => "か", "ki" => "き", "ku" => "く", "ke" => "け", "ko" => "こ",
                "ga" => "が", "gi" => "ぎ", "gu" => "ぐ", "ge" => "げ", "go" => "ご",
                "sa" => "さ", "si" => "し", "su" => "す", "se" => "せ", "so" => "そ",
                "za" => "ざ", "zi" => "じ", "zu" => "ず", "ze" => "ぜ", "zo" => "ぞ",
                "ja" => "じゃ", "ji" => "じ", "ju" => "じゅ", "je" => "じぇ", "jo" => "じょ",
                "ta" => "た", "ti" => "ち", "tu" => "つ", "te" => "て", "to" => "と",
                "da" => "だ", "di" => "ぢ", "du" => "づ", "de" => "で", "do" => "ど",
                "na" => "な", "ni" => "に", "nu" => "ぬ", "ne" => "ね", "no" => "の",
                "ha" => "は", "hi" => "ひ", "hu" => "ふ", "he" => "へ", "ho" => "ほ",
                "fa" => "ふぁ", "fi" => "ふぃ", "fu" => "ふ", "fe" => "ふぇ", "fo" => "ふぉ",
                "ba" => "ば", "bi" => "び", "bu" => "ぶ", "be" => "べ", "bo" => "ぼ",
                "pa" => "ぱ", "pi" => "ぴ", "pu" => "ぷ", "pe" => "ぺ", "po" => "ぽ",
                "ma" => "ま", "mi" => "み", "mu" => "む", "me" => "め", "mo" => "も",
                "ya" => "や", "yi" => "い", "yu" => "ゆ", "ye" => "いぇ", "yo" => "よ",
                "ra" => "ら", "ri" => "り", "ru" => "る", "re" => "れ", "ro" => "ろ",
                "wa" => "わ", "wi" => "うぃ", "wu" => "う", "we" => "うぇ", "wo" => "を",
                "va" => "ゔぁ", "vi" => "ゔぃ", "vu" => "ゔ", "ve" => "ゔぇ", "vo" => "ゔぉ",
                "la" or "xa" => "ぁ", "li" or "xi" => "ぃ", "lu" or "xu" => "ぅ", "le" or "xe" => "ぇ", "lo" or "xo" => "ぉ",
                _ => "",
            };
            if (kana.Length > 0)
            {
                consumed = 2;
                return true;
            }
        }

        kana = s[i] switch
        {
            'a' => "あ",
            'i' => "い",
            'u' => "う",
            'e' => "え",
            'o' => "お",
            _ => "",
        };
        if (kana.Length > 0)
        {
            consumed = 1;
            return true;
        }

        consumed = 0;
        return false;
    }

    private static bool IsAsciiVowel(char c) => c is 'a' or 'i' or 'u' or 'e' or 'o';

    private static bool IsSokuonConsonant(char c) =>
        c is 'k' or 's' or 't' or 'p' or 'c' or 'g' or 'z' or 'd' or 'b' or 'f' or 'h' or 'j' or 'r' or 'v' or 'w' or 'y';

    private static bool IsKanaLetter(char c) =>
        (c is >= '\u3041' and <= '\u3096') || (c is >= '\u30A1' and <= '\u30FA');

    private static bool IsKanaChar(char c) =>
        IsKanaLetter(c) || c is '\u30FC' or '\u309D' or '\u309E' or '\u30FD' or '\u30FE';

    private static bool IsHiraganaOrProlonged(char c) =>
        (c is >= '\u3041' and <= '\u3096') || c is '\u30FC' or '\u309D' or '\u309E';

    private static bool IsKanji(char c) =>
        (c is >= '\u4E00' and <= '\u9FFF')
        || (c is >= '\u3400' and <= '\u4DBF')
        || c is '\u3005' or '\u3006' or '\u3007';

    private static bool IsHangul(char c) =>
        (c is >= '\uAC00' and <= '\uD7AF') || (c is >= '\u1100' and <= '\u11FF') || (c is >= '\u3130' and <= '\u318F');

    private static bool ContainsKanjiOrKana(string s)
    {
        foreach (var c in s)
        {
            if (IsKanji(c) || IsKanaLetter(c)) return true;
        }
        return false;
    }

    private static bool ContainsHangul(string s)
    {
        foreach (var c in s)
        {
            if (IsHangul(c)) return true;
        }
        return false;
    }

    private static bool IsPinyinToneChar(char c) =>
        c is 'á' or 'ǎ' or 'à' or 'é' or 'ě' or 'è' or 'í' or 'ǐ' or 'ì'
            or 'ó' or 'ǒ' or 'ò' or 'ú' or 'ǔ' or 'ù' or 'ǖ' or 'ǘ' or 'ǚ' or 'ǜ' or 'ü';

    private static bool IsORowHiragana(char c) =>
        c is 'お' or 'こ' or 'ご' or 'そ' or 'ぞ' or 'と' or 'ど' or 'の'
            or 'ほ' or 'ぼ' or 'ぽ' or 'も' or 'よ' or 'ょ' or 'ろ' or 'を';

    private static bool IsERowHiragana(char c) =>
        c is 'え' or 'け' or 'げ' or 'せ' or 'ぜ' or 'て' or 'で' or 'ね'
            or 'へ' or 'べ' or 'ぺ' or 'め' or 'れ';
}
