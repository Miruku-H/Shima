using System.Buffers.Binary;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;

namespace Shima.Rendering;

/// <summary>
/// One optional user-owned scene, stored outside the executable and its update staging area.
/// Version 1 contains only text, numeric keyframes, two PNGs and a length-prefixed JPEG sequence.
/// No resource paths, URLs, scripts, XAML or executable extensions are accepted.
/// </summary>
internal sealed class TrackScenePack
{
    internal readonly record struct MoveEvent(float StartTick, float EndTick, float X0, float X1, float Y0, float Y1);
    internal readonly record struct ScalarEvent(float StartTick, float EndTick, float V0, float V1);
    internal readonly record struct OpeningLine(MoveEvent[] Move, ScalarEvent[] Rotate, ScalarEvent[] Opacity);
    internal readonly record struct ClockHand(float PositionOffset, MoveEvent[] Move, ScalarEvent[] Rotate);

    public int Version { get; init; }
    public required string Title { get; init; }
    public required string Artist { get; init; }
    public required string Edition { get; init; }
    public required string ArtistLine { get; init; }
    public required string Label { get; init; }
    public required string Caption { get; init; }
    public required string CreditEn { get; init; }
    public required string CreditZh { get; init; }
    public double MinDuration { get; init; }
    public double MaxDuration { get; init; }
    public double ReferenceDurationSeconds { get; init; }
    public double TickUnitSeconds { get; init; }
    public int TicksPerBeat { get; init; }
    public int HandStartTick { get; init; }
    public double ClockEndSeconds { get; init; }
    public double ExtendAtSeconds { get; init; }
    public double ExtendDurationSeconds { get; init; }
    public double AccentAtSeconds { get; init; }
    public double PhraseDurationSeconds { get; init; }
    public double EndAtSeconds { get; init; }
    public required double[] BeatPowers { get; init; }
    public required OpeningLine[] OpeningLines { get; init; }
    public required ClockHand[] ClockHands { get; init; }
    public required byte[] HandSprite { get; init; }
    public required byte[] Emblem { get; init; }
    public required byte[] Clip { get; init; }

    private const int MaxFileSize = 6 * 1024 * 1024;
    private static readonly Lazy<TrackScenePack?> Local = new(() =>
    {
        var root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return string.IsNullOrEmpty(root) ? null : Load(Path.Combine(root, "Shima", "Visuals", "scene-v1.local"));
    });

    // Test hosts must never consume the interactive user's scene.
    internal static TrackScenePack? TestScene { get; set; }
    internal static TrackScenePack? Current => Core.AppConfig.BlockDefaultPathWritesForTests ? TestScene : Local.Value;
    // Called by the timeline and renderers only after a successful track match.
    internal static TrackScenePack Active => Current ?? throw new InvalidOperationException("No active track scene.");

    internal static TrackScenePack? Load(string path)
    {
        try
        {
            if (!File.Exists(path) || File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint)) return null;
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            if (file.Length is <= 0 or > MaxFileSize) return null;
            var bytes = new byte[(int)file.Length];
            file.ReadExactly(bytes);
            var json = ProtectedData.Unprotect(bytes, "Shima.TrackScene.v1"u8.ToArray(), DataProtectionScope.CurrentUser);
            try
            {
                var scene = JsonSerializer.Deserialize<TrackScenePack>(json, new JsonSerializerOptions { MaxDepth = 12 });
                return scene is not null && scene.IsValid() ? scene : null;
            }
            finally
            {
                CryptographicOperations.ZeroMemory(json);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException
            or JsonException or ArgumentException or NotSupportedException)
        {
            // Fail closed without altering user data or logging the contents.
            return null;
        }
    }

    private bool IsValid()
    {
        static bool Text(string? s, int limit) => !string.IsNullOrWhiteSpace(s) && s.Length <= limit && !s.Any(char.IsControl);
        static bool Moves(MoveEvent[]? moves) => moves is { Length: > 0 and <= 4096 } && moves.All(m =>
            m.EndTick > m.StartTick && Math.Abs(m.X0) <= 100 && Math.Abs(m.X1) <= 100 &&
            Math.Abs(m.Y0) <= 100 && Math.Abs(m.Y1) <= 100);
        static bool Scalars(ScalarEvent[]? values) => values is { Length: > 0 and <= 4096 } &&
            values.All(m => m.EndTick > m.StartTick && Math.Abs(m.V0) <= 1e6 && Math.Abs(m.V1) <= 1e6);
        static bool Sprite(byte[]? png) => png is { Length: >= 33 and <= 524288 }
            && png.AsSpan(0, 8).SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 })
            && png.AsSpan(12, 4).SequenceEqual("IHDR"u8)
            && BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(16)) is > 0 and <= 2048
            && BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(20)) is > 0 and <= 2048;

        return Version == 1 && Text(Title, 64) && Text(Artist, 80) && Text(Edition, 40)
            && Text(ArtistLine, 100) && Text(Label, 24) && Text(Caption, 120)
            && Text(CreditEn, 512) && Text(CreditZh, 512)
            && MinDuration > 0 && MinDuration <= ReferenceDurationSeconds && ReferenceDurationSeconds <= MaxDuration
            && MaxDuration <= 86400 && TickUnitSeconds is >= 0.0001 and <= 1 && TicksPerBeat is >= 1 and <= 512
            && HandStartTick >= 0 && HandStartTick * TickUnitSeconds < ClockEndSeconds
            && ClockEndSeconds < ExtendAtSeconds && ExtendDurationSeconds > 0
            && ExtendAtSeconds + ExtendDurationSeconds <= AccentAtSeconds
            && PhraseDurationSeconds is >= 2 and <= 60 && AccentAtSeconds + PhraseDurationSeconds < EndAtSeconds
            && EndAtSeconds < ReferenceDurationSeconds
            && BeatPowers is { Length: > 0 and <= 1024 } && BeatPowers.All(x => x is >= 0 and <= 1)
            && OpeningLines is { Length: > 0 and <= 32 }
            && OpeningLines.All(l => Moves(l.Move) && Scalars(l.Rotate) && Scalars(l.Opacity))
            && ClockHands is { Length: > 0 and <= 16 }
            && ClockHands.All(h => Math.Abs(h.PositionOffset) <= 100 && Moves(h.Move) && Scalars(h.Rotate))
            && Sprite(HandSprite) && Sprite(Emblem) && ValidateClip();
    }

    private bool ValidateClip()
    {
        if (Clip is not { Length: >= 20 and <= 4194304 }) return false;
        var count = BinaryPrimitives.ReadInt32LittleEndian(Clip);
        var fps = BinaryPrimitives.ReadInt32LittleEndian(Clip.AsSpan(4));
        if (count is <= 0 or > 1200 || fps is <= 0 or > 60 || 16 + count * 4 > Clip.Length) return false;
        var offset = 16 + count * 4;
        for (var i = 0; i < count; i++)
        {
            var length = BinaryPrimitives.ReadInt32LittleEndian(Clip.AsSpan(16 + i * 4));
            if (length is < 4 or > 262144 || length > Clip.Length - offset) return false;
            if (Clip[offset] != 0xff || Clip[offset + 1] != 0xd8
                || Clip[offset + length - 2] != 0xff || Clip[offset + length - 1] != 0xd9) return false;
            offset += length;
        }
        return offset == Clip.Length;
    }
}
