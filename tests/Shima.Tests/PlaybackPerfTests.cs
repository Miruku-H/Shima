using System.IO;
using System.Text.Json;
using Shima.Contracts;
using Shima.Core;

namespace Shima.Tests;

public sealed class PlaybackPerfTests(Xunit.Abstractions.ITestOutputHelper output)
{
    [Xunit.Fact]
    public void AllChecksPass() => ShimaTestHarness.RunSuite(nameof(PlaybackPerfTests), () => Run(), output);

    private sealed class Source(string id) : IIslandProvider
    {
        public string Id => id;
        public event Action<IslandActivity?>? ActivityChanged;
        public Task StartAsync() => Task.CompletedTask;
        public void Stop() { }
        internal void Emit(IslandActivity? value) => ActivityChanged?.Invoke(value);
    }

    private static void Require(bool ok, string label)
    {
        if (!ok) throw new InvalidOperationException(label);
        Console.WriteLine($"  ✓ {label}");
    }

    internal static bool Run()
    {
        using var scheduler = new ActivityScheduler();
        var media = new Source("media");
        var clock = new Source("clock");
        scheduler.Register(media);
        scheduler.Register(clock);
        var events = 0;
        scheduler.WinnerChanged += _ => events++;
        var playing = new IslandActivity { Id = "track", ProviderId = media.Id, Title = "Song", Progress = .1 };
        var time = new IslandActivity { Id = "clock", ProviderId = clock.Id, Title = "12:00", Priority = ActivityPriority.Low };
        media.Emit(playing);
        var initial = scheduler.PeekSet();
        clock.Emit(time);
        Require(events == 1 && ReferenceEquals(scheduler.PeekSet(), initial), "Unchanged winner reuses its snapshot");
        media.Emit(playing with { Progress = .9 });
        Require(events == 1 && scheduler.Peek()?.Progress == .9 && initial.Resident?.Progress == .1,
            "Progress is updated silently without changing the previous snapshot");
        scheduler.Pin(clock.Id);
        var pinned = scheduler.PeekSet();
        media.Emit(playing with { Title = "Next" });
        Require(ReferenceEquals(scheduler.PeekSet(), pinned) && ReferenceEquals(scheduler.Peek(), time), "Pinned snapshot remains stable");
        scheduler.Pin(null);
        Require(scheduler.Peek()?.Title == "Next", "Unpin shows the latest activity");

        VerifySpectrum();
        var dir = Directory.CreateTempSubdirectory("shima-perf-test-");
        try { VerifyHistory(dir.FullName); }
        finally { dir.Delete(recursive: true); }
        return true;
    }

    private static void VerifySpectrum()
    {
        const int n = SpectrumTransform.Size;
        var random = new Random(201);
        var input = new double[n];
        var re = new double[n];
        var im = new double[n];
        for (int frame = 0; frame < 3; frame++)
        {
            for (int i = 0; i < n; i++)
                input[i] = frame switch { 0 => random.NextDouble() * 2 - 1, 1 => i == 507 ? 1 : 0, _ => 0 };
            SpectrumTransform.Apply(input, re, im);
            foreach (int bin in new[] { 0, 1, 2, 5, 19, 35, 127, 255, 511, 512, 513, 777, 1023 })
            {
                double x = 0, y = 0;
                for (int i = 0; i < n; i++)
                {
                    var v = input[i] * .5 * (1 - Math.Cos(2 * Math.PI * i / (n - 1)));
                    var phase = -2 * Math.PI * bin * i / n;
                    x += v * Math.Cos(phase);
                    y += v * Math.Sin(phase);
                }
                if (!(Math.Abs(re[bin] - x) < 1e-8 && Math.Abs(im[bin] - y) < 1e-8))
                    throw new InvalidOperationException($"Spectrum mismatch at {frame}/{bin}");
            }
        }
        Require(re.All(x => x == 0) && im.All(x => x == 0), "Spectrum matches direct DFT and silence clears both buffers");
    }

    private static void VerifyHistory(string dir)
    {
        int calls = 0;
        bool fail = false;
        string Encrypt(string text)
        {
            calls++;
            return fail ? "" : SecureText.Protect(text);
        }
        var store = new RecentMediaStore(dir, 10, Encrypt);
        void Record(int i, string album) => store.RecordTrack($"Track {i}", "Artist", album, "test.exe",
            DateTimeOffset.UtcNow, null, "#AA0088", "Player", $"ncm:{100 + i}", 0, 210);
        for (int i = 0; i < 10; i++) Record(i, "Album");
        Require(calls == 60, $"Ten insertions encrypt only new fields ({calls})");
        calls = 0;
        Require(store.UpdatePlaybackProgress("Track 9", "Artist", 12, 210) && calls == 0,
            "Progress only does not encrypt unchanged text");
        var reader = new RecentMediaStore(dir);
        reader.Load();
        Require(reader.Items.Count == 10 && reader.Items[0].LastPositionSeconds == 12, "Progress is immediately durable");
        Record(9, "Different");
        reader.Load();
        Require(calls == 6 && reader.Items[0].Album == "Different", "Same title with changed metadata gets fresh ciphertext");
        var before = File.ReadAllBytes(store.DataPath);
        using var doc = JsonDocument.Parse(before);
        Require(doc.RootElement.GetProperty("version").GetInt32() == 1
            && doc.RootElement.GetProperty("items").EnumerateArray().All(row =>
                new[] { "title", "artist", "album", "sourceAppId", "sourceAppDisplayName", "sourceTrackId" }
                    .All(field => SecureText.IsProtected(row.GetProperty(field).GetString()))),
            "Legacy v1 format and per-field protection retained");
        var attempts = 0;
        bool Read(string cipher, out string text)
        {
            if (++attempts == 1) { text = ""; return false; }
            return SecureText.TryUnprotect(cipher, out text);
        }
        var transient = new RecentMediaStore(dir, 10, null, Read);
        transient.Load();
        Require(transient.Items.Count == 10 && before.SequenceEqual(File.ReadAllBytes(store.DataPath)),
            "One transient read failure retains all records and does not rewrite the file");
        fail = true;
        Record(10, "New");
        Require(store.HasPendingSave && before.SequenceEqual(File.ReadAllBytes(store.DataPath)), "Encryption failure keeps original file");
        fail = false;
        store.RetryPendingSave();
        reader.Load();
        Require(!store.HasPendingSave && reader.Items.Count == 10 && reader.Items[0].Title == "Track 10"
            && reader.Items.All(x => x.Title != "Track 0"), "Retry saves newest ten records");
        Require(store.TryClear(), "Clear test history");
        calls = 0;
        Record(10, "New");
        Require(calls == 6, "No cached record survives clear");
        File.WriteAllText(store.DataPath, """{"version":99,"futureData":"marker"}""");
        var unknown = File.ReadAllBytes(store.DataPath);
        store.Load();
        Record(11, "New");
        store.RetryPendingSave();
        Require(unknown.SequenceEqual(File.ReadAllBytes(store.DataPath)), "Unknown history version remains untouched");
    }
}
