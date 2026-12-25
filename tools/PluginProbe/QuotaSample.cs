using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Shima.Core;

namespace Shima.Plugins;

internal enum SampleMode { Single, Dual, Missing, Stale }

// The embedded manifest is the entire, version-pinned package. Data and UI choices
// are stored separately. Only the host's explicit sample controls produce fixtures.
internal sealed class QuotaSample
{
    public const string Id = "codex-quota-sample";
    public const string Origin = "builtin:shima/codex-quota-sample";
    public const string Activity = "codex-main";
    public static string Name => Loc.Pick("Codex quota sample", "Codex 额度只读样例");
    public static string Attribution => Loc.Pick("Shima · Offline sample", "Shima · 离线样例");
    public PluginManifest Manifest { get; }
    public string Root { get; }
    public string Package { get; }
    public string SnapshotPath => Path.Combine(_data, "snapshot.json");
    private string ManifestPath => Path.Combine(Package, "shima-plugin.json");
    private string PreferencesPath => Path.Combine(_data, "display.json");
    private readonly string _data;
    private readonly byte[] _bytes;
    private readonly string _digest;
    private readonly PluginGrantStore _grants;

    public QuotaSample(string root)
    {
        Root = Path.GetFullPath(root);
        using var embedded = typeof(QuotaSample).Assembly.GetManifestResourceStream("Shima.Plugins.Sample")!;
        using var memory = new MemoryStream();
        embedded.CopyTo(memory);
        _bytes = memory.ToArray();
        Manifest = SepPayloadValidator.ParseManifest(_bytes);
        if (Manifest.Id != Id || Manifest.Version != "1.0.0") throw new InvalidDataException();
        _digest = Convert.ToHexString(SHA256.HashData(_bytes));
        _grants = new PluginGrantStore(Root);
        _data = Path.Combine(Root, "plugin-data", Id);
        Package = Path.Combine(Root, "plugins", Id, Manifest.Version);
    }

    public bool Authorized()
    {
        if (!_grants.IsGranted(Id, Origin, _digest)) return false;
        CheckPaths();
        using var file = new FileStream(ManifestPath, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        return file.Length == _bytes.Length && Convert.ToHexString(SHA256.HashData(file)) == _digest;
    }

    private void CheckPaths()
    {
        foreach (var target in new[] { ManifestPath, SnapshotPath, PreferencesPath, Path.Combine(Root, "plugin-grants.json") })
            PluginLocalPath.Check(target);
    }

    public void Enable()
    {
        CheckPaths();
        AtomicFile.WriteText(ManifestPath, Encoding.UTF8.GetString(_bytes));
        WriteSample(SampleMode.Dual, false);
        _grants.SetGranted(Id, Origin, _digest, true);
    }

    public void Revoke() => _grants.SetGranted(Id, Origin, _digest, false);

    private sealed record Display(SampleMode Mode, bool Right);
    public (SampleMode Mode, bool Right) ReadDisplay()
    {
        if (File.Exists(PreferencesPath) && new FileInfo(PreferencesPath).Length <= 512)
        {
            try
            {
                if (JsonSerializer.Deserialize<Display>(File.ReadAllBytes(PreferencesPath)) is { } value &&
                    Enum.IsDefined(value.Mode)) return (value.Mode, value.Right);
            }
            catch (JsonException) { /* No selection is the safe default. */ }
        }
        return (SampleMode.Dual, false);
    }

    public void SaveDisplay(SampleMode mode, bool right)
    {
        CheckPaths();
        AtomicFile.WriteText(PreferencesPath, JsonSerializer.Serialize(new Display(mode, right)));
    }

    public void WriteSample(SampleMode mode, bool right)
    {
        CheckPaths();
        var now = DateTimeOffset.UtcNow;
        var observed = mode == SampleMode.Stale ? now.AddSeconds(-960) : now;
        AtomicFile.WriteText(SnapshotPath, Create(mode, now.UtcTicks, observed, Loc.IsZh));
        SaveDisplay(mode, right);
    }

    public PluginSnapshot Localize(PluginSnapshot snapshot, SampleMode mode)
    {
        // Only translate our own unmodified fixtures. A new language never renews the lease.
        PluginSnapshot Build(bool zh) => SepPayloadValidator.ParseSnapshot(
            Encoding.UTF8.GetBytes(Create(mode, snapshot.Seq, snapshot.ObservedAt, zh)), Manifest);
        var other = Build(!Loc.IsZh);
        return snapshot with { Blocks = other.Blocks } == other && snapshot.Blocks.SequenceEqual(other.Blocks)
            ? Build(Loc.IsZh) : snapshot;
    }

    private static string Create(SampleMode mode, long seq, DateTimeOffset observedAt, bool zh)
    {
        string T(string en, string cn) => zh ? cn : en;
        bool missing = mode == SampleMode.Missing;
        bool dual = mode is SampleMode.Dual or SampleMode.Stale;
        var syncedUtc = observedAt.ToUniversalTime();
        var primaryReset = syncedUtc.AddMinutes(138);
        var secondaryReset = syncedUtc.AddHours(62);
        var blocks = new List<object>
        {
            new { type = "header", icon = "gauge", title = T("Codex quota", "Codex 额度"),
                subtitle = T("Read-only sample", "只读样例"),
                badge = new { text = missing ? T("Unknown", "缺失") : T("Available", "充裕"), tone = missing ? "neutral" : "ok" } }
        };
        var summary = T("5h remaining 74%", "5 小时额度剩余 74%");
        var windows = new List<object>();
        if (missing)
        {
            summary = T("No quota data", "暂无额度数据");
            blocks.Add(new { type = "text", content = summary });
            windows.Add(new
            {
                key = "primary", label = T("5h", "5 小时"), windowMinutes = (int?)300,
                remainingPercent = (double?)null, resetsAt = (string?)null
            });
        }
        else
        {
            blocks.Add(new { type = "progress_bar", label = T("5h remaining", "5 小时剩余"), value = .74,
                valueText = T("74% · Resets in 2h 18m", "74% · 2 小时 18 分后重置"), tone = "ok" });
            windows.Add(new
            {
                key = "primary", label = T("5h", "5 小时"), windowMinutes = (int?)300,
                remainingPercent = (double?)74, resetsAt = Iso(primaryReset)
            });
            if (dual)
            {
                summary += T(" · 7d remaining 61%", " · 7 天剩余 61%");
                blocks.Add(new { type = "progress_bar", label = T("7d remaining", "7 天剩余"), value = .61,
                    valueText = T("61% · Mon 08:00", "61% · 周一 08:00 重置"), tone = "neutral" });
                windows.Add(new
                {
                    key = "secondary", label = T("7d", "7 天"), windowMinutes = (int?)10080,
                    remainingPercent = (double?)61, resetsAt = Iso(secondaryReset)
                });
            }
        }
        blocks.Add(new { type = "text", content = T("Sample data only. No account access.", "仅展示虚构数据，未连接账户。"), muted = true });
        var payload = new Dictionary<string, object>
        {
            ["activityId"] = Activity, ["seq"] = seq, ["observedAt"] = observedAt, ["leaseSeconds"] = 900,
            ["summary"] = summary, ["card"] = new { blocks },
            ["quota"] = new
            {
                status = mode switch
                {
                    SampleMode.Missing => "missing",
                    SampleMode.Stale => "stale",
                    _ => "ok"
                },
                isSample = true,
                syncedAt = Iso(syncedUtc),
                windows
            }
        };
        if (!missing) payload["rightSplit"] = new { text = "74%", tone = "ok", ringValue = .74 };
        return JsonSerializer.Serialize(payload);
    }

    internal static string CreateStateFixture(QuotaStatus status, long seq, DateTimeOffset observedAt,
        bool zh, bool dual = true, bool isSample = true)
    {
        string T(string en, string cn) => zh ? cn : en;
        var syncedUtc = observedAt.ToUniversalTime();
        var primaryReset = syncedUtc.AddMinutes(138);
        var secondaryReset = syncedUtc.AddHours(62);
        var blocks = new List<object>
        {
            new
            {
                type = "header", icon = "gauge", title = T("Codex quota", "Codex 额度"),
                subtitle = isSample ? T("Read-only sample", "只读样例") : T("Local Codex client", "本机 Codex 客户端"),
                badge = new
                {
                    text = status switch
                    {
                        QuotaStatus.Ok => T("Available", "充裕"),
                        QuotaStatus.Low => T("Low", "偏低"),
                        QuotaStatus.Exhausted => T("Exhausted", "已用完"),
                        QuotaStatus.Recovered => T("Recovered", "已恢复"),
                        QuotaStatus.Connecting => T("Connecting", "连接中"),
                        QuotaStatus.Disconnected => T("Disconnected", "未连接"),
                        QuotaStatus.Failed => T("Failed", "刷新失败"),
                        QuotaStatus.Missing => T("Missing", "缺失"),
                        QuotaStatus.Stale => T("Stale", "已过期"),
                        _ => T("Expired", "已失效")
                    },
                    tone = status switch
                    {
                        QuotaStatus.Ok or QuotaStatus.Recovered => "ok",
                        QuotaStatus.Low or QuotaStatus.Stale => "warning",
                        QuotaStatus.Exhausted or QuotaStatus.Failed => "danger",
                        _ => "neutral"
                    }
                }
            }
        };

        var windows = new List<object>();
        object? rightSplit = null;
        string summary;

        switch (status)
        {
            case QuotaStatus.Ok:
            case QuotaStatus.Stale:
            case QuotaStatus.Recovered:
            case QuotaStatus.Low:
            case QuotaStatus.Exhausted:
            {
                var pPct = status switch
                {
                    QuotaStatus.Exhausted => 0d,
                    QuotaStatus.Low => 12d,
                    QuotaStatus.Recovered => 100d,
                    _ => 74d
                };
                var sPct = status switch
                {
                    QuotaStatus.Exhausted => 42d,
                    QuotaStatus.Low => 58d,
                    QuotaStatus.Recovered => 64d,
                    _ => 61d
                };
                var pTone = pPct == 0 ? "danger" : pPct <= 15 ? "warning" : "ok";
                var pPctText = pPct == 0 ? T("0% · Used up", "0% · 已用完") : $"{pPct:0.##}%";
                double? burnRate = status == QuotaStatus.Low ? 18.0 : null;
                string? eta = status == QuotaStatus.Low ? Iso(syncedUtc.AddMinutes(40)) : null;
                summary = T($"5h remaining {pPctText}", $"5 小时剩余 {pPctText}");
                blocks.Add(new { type = "progress_bar", label = T("5h remaining", "5 小时剩余"), value = pPct / 100d,
                    valueText = pPctText, tone = pTone });
                windows.Add(new
                {
                    key = "primary", label = T("5h", "5 小时"), windowMinutes = (int?)300,
                    remainingPercent = (double?)pPct, resetsAt = Iso(primaryReset),
                    burnRatePctPerHour = burnRate, estimatedDepletionAt = eta
                });
                if (dual)
                {
                    summary += T($" · 7d remaining {sPct:0.##}%", $" · 7 天剩余 {sPct:0.##}%");
                    blocks.Add(new { type = "progress_bar", label = T("7d remaining", "7 天剩余"), value = sPct / 100d,
                        valueText = $"{sPct:0.##}%", tone = sPct <= 15 ? "warning" : "ok" });
                    windows.Add(new
                    {
                        key = "secondary", label = T("7d", "7 天"), windowMinutes = (int?)10080,
                        remainingPercent = (double?)sPct, resetsAt = Iso(secondaryReset),
                        burnRatePctPerHour = (double?)null, estimatedDepletionAt = (string?)null
                    });
                }
                if (status != QuotaStatus.Stale)
                    rightSplit = new { text = $"{pPct:0.##}%", tone = pTone, ringValue = pPct / 100d };
                break;
            }
            case QuotaStatus.Missing:
                summary = T("No quota data", "暂无额度数据");
                blocks.Add(new { type = "text", content = summary });
                windows.Add(new
                {
                    key = "primary", label = T("5h", "5 小时"), windowMinutes = (int?)300,
                    remainingPercent = (double?)null, resetsAt = (string?)null
                });
                break;
            case QuotaStatus.Connecting:
                summary = T("Connecting to Codex…", "正在连接 Codex…");
                blocks.Add(new { type = "text", content = summary });
                break;
            case QuotaStatus.Disconnected:
                summary = T("Codex client disconnected", "Codex 客户端未连接");
                blocks.Add(new { type = "text", content = summary });
                break;
            case QuotaStatus.Failed:
                summary = T("Refresh failed. Try again later.", "暂时刷新失败，请稍后重试");
                blocks.Add(new { type = "text", content = summary });
                break;
            default:
                summary = T("Expired · Values cleared", "数据已失效，已清除数值");
                blocks.Add(new { type = "text", content = summary });
                break;
        }

        if (isSample)
            blocks.Add(new { type = "text", content = T("Sample data only. No account access.", "仅展示虚构数据，未连接账户。"), muted = true });

        var statusWire = status switch
        {
            QuotaStatus.Ok => "ok",
            QuotaStatus.Low => "low",
            QuotaStatus.Exhausted => "exhausted",
            QuotaStatus.Recovered => "recovered",
            QuotaStatus.Connecting => "connecting",
            QuotaStatus.Disconnected => "disconnected",
            QuotaStatus.Failed => "failed",
            QuotaStatus.Missing => "missing",
            QuotaStatus.Stale => "stale",
            _ => "expired"
        };
        var payload = new Dictionary<string, object>
        {
            ["activityId"] = Activity, ["seq"] = seq, ["observedAt"] = syncedUtc, ["leaseSeconds"] = 900,
            ["summary"] = summary, ["card"] = new { blocks },
            ["quota"] = new
            {
                status = statusWire,
                isSample,
                syncedAt = Iso(syncedUtc),
                windows
            }
        };
        if (rightSplit != null) payload["rightSplit"] = rightSplit;
        return JsonSerializer.Serialize(payload);
    }

    private static string Iso(DateTimeOffset utc) =>
        utc.ToUniversalTime().UtcDateTime.ToString("O", CultureInfo.InvariantCulture);
}
