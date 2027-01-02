using System;
using System.Buffers.Binary;
using System.IO;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Shima.Rendering;

/// <summary>Decode only on demand and release the current frame when playback moves on.</summary>
internal static class TrackSceneAssets
{
    private static readonly object Sync = new();
    private static BitmapImage? _handSprite;
    private static BitmapImage? _emblem;
    private static Geometry? _cachedPhraseGeometry;
    private static int _cachedPhraseDpiBucket = -1;
    private static LinearGradientBrush? _rightFeatherMask;

    private static byte[]? _framePackBytes;
    private static int[]? _frameOffsets;
    private static int[]? _frameLengths;
    private static int _frameCount;
    private static int _frameFps = 20;
    private static int _cachedFrameIndex = -1;
    private static BitmapImage? _cachedFrameBitmap;
    private static bool _preloadScheduled;

    internal static bool IsVideoFramePackLoadedForTest
    {
        get { lock (Sync) return _framePackBytes is not null && _frameCount > 0; }
    }

    internal static void PreloadVideoFramesAsync()
    {
        lock (Sync)
        {
            if (_preloadScheduled || _cachedFrameBitmap is not null) return;
            _preloadScheduled = true;
        }

        _ = System.Threading.Tasks.Task.Run(static () =>
        {
            lock (Sync)
            {
                // Seeking or switching tracks may have released this pack while the work
                // was queued. Never reload it after release or rewind an in-use frame.
                if (!_preloadScheduled) return;
                _preloadScheduled = false;
                if (_cachedFrameBitmap is not null) return;
                try { _ = GetVideoFrameAt(0.0); }
                catch (Exception ex) { Core.Diag.RecordSwallowed(nameof(TrackSceneAssets), ex); }
            }
        });
    }

    internal static BitmapImage? GetHandSprite()
    {
        if (_handSprite is not null) return _handSprite;
        lock (Sync)
        {
            _handSprite ??= LoadBitmap(TrackScenePack.Current?.HandSprite);
            return _handSprite;
        }
    }

    internal static BitmapImage? GetEmblem()
    {
        if (_emblem is not null) return _emblem;
        lock (Sync)
        {
            _emblem ??= LoadBitmap(TrackScenePack.Current?.Emblem);
            return _emblem;
        }
    }

    internal static LinearGradientBrush GetRightFeatherMask()
    {
        if (_rightFeatherMask is not null) return _rightFeatherMask;
        lock (Sync)
        {
            if (_rightFeatherMask is null)
            {
                var brush = new LinearGradientBrush
                {
                    StartPoint = new System.Windows.Point(0, 0.5),
                    EndPoint = new System.Windows.Point(1, 0.5),
                };
                brush.GradientStops.Add(new GradientStop(Color.FromArgb(0xFF, 0, 0, 0), 0.0));
                brush.GradientStops.Add(new GradientStop(Color.FromArgb(0xFF, 0, 0, 0), 0.72));
                brush.GradientStops.Add(new GradientStop(Color.FromArgb(0x00, 0, 0, 0), 1.0));
                brush.Freeze();
                _rightFeatherMask = brush;
            }
            return _rightFeatherMask;
        }
    }

    internal static Geometry GetPhraseGeometry(double pixelsPerDip = 1.0)
    {
        var ppd = double.IsFinite(pixelsPerDip) && pixelsPerDip > 0.0 ? pixelsPerDip : 1.0;
        var bucket = Math.Clamp((int)Math.Round(ppd * 100.0), 50, 400);
        if (_cachedPhraseGeometry is not null && _cachedPhraseDpiBucket == bucket)
            return _cachedPhraseGeometry;

        lock (Sync)
        {
            if (_cachedPhraseGeometry is not null && _cachedPhraseDpiBucket == bucket)
                return _cachedPhraseGeometry;

            var typeface = new Typeface(
                new FontFamily("Microsoft YaHei UI, SimHei, Segoe UI"),
                FontStyles.Normal,
                FontWeights.Bold,
                FontStretches.Normal);
            var ft = new FormattedText(
                TrackScenePack.Active.Caption,
                CultureInfo.CurrentUICulture,
                FlowDirection.LeftToRight,
                typeface,
                19.0,
                Brushes.White,
                ppd);

            var raw = ft.BuildGeometry(new Point(0.0, 0.0));
            var bounds = raw.Bounds;
            var centered = raw.Clone();
            if (!bounds.IsEmpty && bounds.Width > 0.1 && bounds.Height > 0.1)
            {
                var tx = new TranslateTransform(
                    -(bounds.Left + (bounds.Width * 0.5)),
                    -(bounds.Top + (bounds.Height * 0.5)));
                tx.Freeze();
                centered.Transform = tx;
            }
            centered.Freeze();

            _cachedPhraseGeometry = centered;
            _cachedPhraseDpiBucket = bucket;
            return centered;
        }
    }

    internal static BitmapImage? GetVideoFrameAt(double phraseSeconds)
    {
        lock (Sync)
        {
            EnsureFramePackLoadedLocked();
            if (_framePackBytes is null || _frameOffsets is null || _frameLengths is null || _frameCount <= 0)
                return null;

            var clamped = Math.Clamp(phraseSeconds, 0.0, TrackScenePack.Active.PhraseDurationSeconds);
            var idx = Math.Clamp((int)Math.Floor(clamped * _frameFps), 0, _frameCount - 1);
            if (idx == _cachedFrameIndex && _cachedFrameBitmap is not null)
                return _cachedFrameBitmap;

            var offset = _frameOffsets[idx];
            var length = _frameLengths[idx];
            using var ms = new MemoryStream(_framePackBytes, offset, length, writable: false);
            var bmp = Decode(ms, jpeg: true);

            _cachedFrameIndex = idx;
            _cachedFrameBitmap = bmp;
            return bmp;
        }
    }

    internal static void ReleaseVideoFrames()
    {
        lock (Sync)
        {
            _framePackBytes = null;
            _frameOffsets = null;
            _frameLengths = null;
            _frameCount = 0;
            _cachedFrameIndex = -1;
            _cachedFrameBitmap = null;
            _preloadScheduled = false;
        }
    }

    private static void EnsureFramePackLoadedLocked()
    {
        if (_framePackBytes is not null) return;
        var buf = TrackScenePack.Current?.Clip;
        if (buf is null) return;
        var count = (int)BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(0, 4));
        var fps = (int)BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(4, 4));
        if (count is <= 0 or > 1200 || fps <= 0 || buf.Length < 16 + (count * 4)) return;

        var offsets = new int[count];
        var lengths = new int[count];
        var cursor = 16 + (count * 4);
        for (var i = 0; i < count; i++)
        {
            var len = (int)BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(16 + (i * 4), 4));
            if (len <= 0 || len > buf.Length - cursor) return;
            offsets[i] = cursor;
            lengths[i] = len;
            cursor += len;
        }

        _framePackBytes = buf;
        _frameOffsets = offsets;
        _frameLengths = lengths;
        _frameCount = count;
        _frameFps = fps;
        _cachedFrameIndex = -1;
        _cachedFrameBitmap = null;
    }

    private static BitmapImage? LoadBitmap(byte[]? bytes)
    {
        if (bytes is null) return null;
        using var stream = new MemoryStream(bytes, writable: false);
        return Decode(stream, jpeg: false);
    }

    private static BitmapImage? Decode(Stream source, bool jpeg)
    {
        try
        {
            var start = source.Position;
            BitmapDecoder decoder = jpeg
                ? new JpegBitmapDecoder(source, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None)
                : new PngBitmapDecoder(source, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
            if (decoder.Frames.Count != 1 || decoder.Frames[0].PixelWidth is <= 0 or > 2048
                || decoder.Frames[0].PixelHeight is <= 0 or > 2048) return null;
            source.Position = start;
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.StreamSource = source;
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or FormatException
            or NotSupportedException or InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            return null;
        }
    }
}
