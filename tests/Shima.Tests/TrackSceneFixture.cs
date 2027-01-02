using System.Buffers.Binary;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Shima.Rendering;

namespace Shima.Tests;

// Synthetic shapes only. This suite must also pass on a machine with no local content.
internal sealed class TrackSceneFixture : IDisposable
{
    internal static TrackScenePack Example()
    {
        static byte[] Encode(BitmapEncoder encoder)
        {
            var bitmap = BitmapSource.Create(24, 12, 96, 96, PixelFormats.Bgra32, null,
                Enumerable.Repeat((byte)205, 24 * 12 * 4).ToArray(), 24 * 4);
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var stream = new MemoryStream();
            encoder.Save(stream);
            return stream.ToArray();
        }
        var png = Encode(new PngBitmapEncoder());
        var frame = Encode(new JpegBitmapEncoder());
        var clip = new byte[20 + frame.Length];
        BinaryPrimitives.WriteInt32LittleEndian(clip, 1);
        BinaryPrimitives.WriteInt32LittleEndian(clip.AsSpan(4), 1);
        BinaryPrimitives.WriteInt32LittleEndian(clip.AsSpan(8), 24);
        BinaryPrimitives.WriteInt32LittleEndian(clip.AsSpan(12), 12);
        BinaryPrimitives.WriteInt32LittleEndian(clip.AsSpan(16), frame.Length);
        frame.CopyTo(clip, 20);
        TrackScenePack.OpeningLine Line(float y) => new([new(0, 800, 1, 1, y, y)],
            [new(0, 800, 0, 0)], [new(0, 800, 1, 1)]);
        return new TrackScenePack
        {
            Version = 1, Title = "Day'light", Artist = "Demo Band", Edition = "Arcade",
            ArtistLine = "DEMO BAND", Label = "Day", Caption = "一条轻轻发光的测试字幕",
            CreditEn = "Example", CreditZh = "示例", MinDuration = 120, MaxDuration = 145,
            ReferenceDurationSeconds = 125.6, TickUnitSeconds = 0.01, TicksPerBeat = 32, HandStartTick = 150,
            ClockEndSeconds = 6, ExtendAtSeconds = 8, ExtendDurationSeconds = 2, AccentAtSeconds = 14,
            PhraseDurationSeconds = 10, EndAtSeconds = 120,
            BeatPowers = Enumerable.Repeat(1.0, 32).ToArray(),
            OpeningLines = [Line(0.6f), Line(0.65f), Line(0.7f)],
            ClockHands = [new(1, [new(0, 800, 0.5f, 0.5f, 0.5f, 0.5f)], [new(0, 800, 0, 180)])],
            HandSprite = png, Emblem = png, Clip = clip,
        };
    }

    public TrackSceneFixture() => TrackScenePack.TestScene = Example();
    public void Dispose()
    {
        TrackSceneAssets.ReleaseVideoFrames();
        TrackScenePack.TestScene = null;
    }
}

public sealed class TrackSceneStorageTests
{
    [Xunit.Fact]
    public void OrdinaryPlaybackAndBuildHaveNoBundledScene()
    {
        Xunit.Assert.Null(TrackScenePack.Current);
        Xunit.Assert.False(TrackSceneTimeline.Matches("Day'light", "Demo Band", "Arcade", TimeSpan.FromSeconds(125)));
        Xunit.Assert.Equal(TrackScenePhase.None, TrackSceneTimeline.ResolvePhase(2));
        Xunit.Assert.False(TrackSceneTimeline.EvaluateFrame(2).IsOverrideActive);
        Xunit.Assert.Empty(Core.Loc.Settings.AboutVisualCredits);
        Xunit.Assert.DoesNotContain(typeof(TrackScenePack).Assembly.GetManifestResourceNames(),
            n => n.EndsWith(".Frames") || n.EndsWith(".Flick") || n.EndsWith(".Phi") || n.EndsWith(".local"));
    }

    [Xunit.Fact]
    public void ReplacementBuildCanReopenProtectedSceneAndRejectsDamagedData()
    {
        using var folder = new TemporarySceneFolder();
        var path = Path.Combine(folder.Path, "scene-v1.local");
        Xunit.Assert.Null(TrackScenePack.Load(path));
        var scene = TrackSceneFixture.Example();
        byte[] Protect() => ProtectedData.Protect(JsonSerializer.SerializeToUtf8Bytes(scene),
            "Shima.TrackScene.v1"u8.ToArray(), DataProtectionScope.CurrentUser);
        var saved = Protect();
        File.WriteAllBytes(path, saved);
        Xunit.Assert.Equal(scene.Title, TrackScenePack.Load(path)?.Title);
        Xunit.Assert.Equal(scene.Clip, TrackScenePack.Load(path)?.Clip);
        Xunit.Assert.Equal(saved, File.ReadAllBytes(path));
        File.WriteAllBytes(path, [0, 1, 2]);
        Xunit.Assert.Null(TrackScenePack.Load(path));
        File.WriteAllBytes(path, JsonSerializer.SerializeToUtf8Bytes(scene));
        Xunit.Assert.Null(TrackScenePack.Load(path));
        BinaryPrimitives.WriteInt32LittleEndian(scene.Clip, int.MaxValue);
        File.WriteAllBytes(path, Protect());
        Xunit.Assert.Null(TrackScenePack.Load(path));
    }

    private sealed class TemporarySceneFolder : IDisposable
    {
        private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("shima-scene-");
        internal string Path => _folder.FullName;
        public void Dispose() => _folder.Delete(true);
    }
}
