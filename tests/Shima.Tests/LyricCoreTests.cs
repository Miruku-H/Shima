using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Shima.Core;
using Shima.Rendering;
using Xunit;

namespace Shima.Tests;

/// <summary>
/// Offline unit and WPF rendering tests for Lyrics.Parse, Lyrics.Present,
/// ChineseText simplification, LyricsService.QueryVariants, and LyricLayer marquee/edge fades.
/// Migrated from WeatherProbe.Program.LyricSelfTest.
/// </summary>
public sealed class LyricCoreTests
{
    private const string EnglishSample = """
        [00:07.410]Hey there Delilah
        [00:11.220]What's it like in New York City
        [00:15.030]I'm a thousand miles away
        """;

    [Fact]
    public void Parse_TranslationPairing_HandlesChineseExactNearFarDashPartialAndChorus()
    {
        using var _ = new ShimaTestHarness.ConfigGuardScope(nameof(Parse_TranslationPairing_HandlesChineseExactNearFarDashPartialAndChorus));

        var chinese = Lyrics.Parse("[00:01.000]故事的小黄花\n[00:05.000]从出生那年就飘着", "");
        Assert.Equal(2, chinese.Length);
        Assert.All(chinese, l => Assert.Null(l.Translation));

        var exact = Lyrics.Parse(EnglishSample, """
            [00:07.410]嘿 迪丽拉
            [00:11.220]纽约那边怎么样
            [00:15.030]我在千里之外
            """);
        Assert.Equal(3, exact.Length);
        Assert.Equal("嘿 迪丽拉", exact[0].Translation);
        Assert.Equal("我在千里之外", exact[2].Translation);

        var near = Lyrics.Parse(EnglishSample, """
            [00:07.610]嘿 迪丽拉
            [00:11.020]纽约那边怎么样
            [00:15.230]我在千里之外
            """);
        Assert.All(near, l => Assert.NotNull(l.Translation));

        var far = Lyrics.Parse("[00:07.410]Hey there Delilah", "[00:08.310]纽约那边怎么样");
        Assert.Null(far[0].Translation);

        var dash = Lyrics.Parse("[00:07.410]Oh oh oh\n[00:11.220]What's it like", "[00:07.410]-\n[00:11.220]那边怎么样");
        Assert.Null(dash[0].Translation);
        Assert.Equal("那边怎么样", dash[1].Translation);

        var partial = Lyrics.Parse(EnglishSample, "[00:15.030]我在千里之外");
        Assert.Null(partial[0].Translation);
        Assert.Null(partial[1].Translation);
        Assert.Equal("我在千里之外", partial[2].Translation);

        var chorus = Lyrics.Parse(
            "[00:20.000][01:20.000]Hey there Delilah",
            "[00:20.000]嘿 迪丽拉\n[01:20.000]嘿 迪丽拉（重复）");
        Assert.Equal(2, chorus.Length);
        Assert.Equal("嘿 迪丽拉", chorus[0].Translation);
        Assert.Equal("嘿 迪丽拉（重复）", chorus[1].Translation);
    }

    [Fact]
    public void Present_AllModesAndFallbacksWorkCorrectly()
    {
        var withT = new LyricLine(TimeSpan.Zero, "Hey there Delilah", "嘿 迪丽拉");
        var noT = new LyricLine(TimeSpan.Zero, "故事的小黄花");

        var both = Lyrics.Present(withT, LyricTranslationMode.Both);
        Assert.Equal("Hey there Delilah", both.Main);
        Assert.Equal("嘿 迪丽拉", both.Sub);

        var onlyT = Lyrics.Present(withT, LyricTranslationMode.TranslationOnly);
        Assert.Equal("嘿 迪丽拉", onlyT.Main);
        Assert.Null(onlyT.Sub);

        var onlyO = Lyrics.Present(withT, LyricTranslationMode.OriginalOnly);
        Assert.Equal("Hey there Delilah", onlyO.Main);
        Assert.Null(onlyO.Sub);

        var fallback = Lyrics.Present(noT, LyricTranslationMode.TranslationOnly);
        Assert.Equal("故事的小黄花", fallback.Main);
        Assert.Null(fallback.Sub);

        var degrade = Lyrics.Present(noT, LyricTranslationMode.Both);
        Assert.Equal("故事的小黄花", degrade.Main);
        Assert.Null(degrade.Sub);

        Assert.Equal((null, null), Lyrics.Present(null, LyricTranslationMode.Both));
        Assert.Equal((null, null), Lyrics.Present(null, LyricTranslationMode.TranslationOnly));
    }

    [Fact]
    public void ChineseText_SimplificationAndQueryVariantsLadder()
    {
        Assert.Equal("我还年轻 我还年轻", ChineseText.ToSimplified("我還年輕 我還年輕"));
        Assert.Equal("老王乐队", ChineseText.ToSimplified("老王樂隊"));
        Assert.Equal("我还年轻", ChineseText.ToSimplified("我还年轻"));
        Assert.Equal("Bohemian Rhapsody", ChineseText.ToSimplified("Bohemian Rhapsody"));
        Assert.Equal("", ChineseText.ToSimplified(null));
        Assert.Equal("", ChineseText.ToSimplified(""));
        Assert.False(ChineseText.HasHan("Shape of You"));
        Assert.True(ChineseText.HasHan("山海"));
        Assert.Equal("月が绮丽ね", ChineseText.ToSimplified("月が綺麗ね"));

        var v1 = LyricsService.QueryVariants("我還年輕 我還年輕", "老王樂隊").ToArray();
        Assert.Equal(2, v1.Length);
        Assert.Equal(("我還年輕 我還年輕", "老王樂隊"), v1[0]);
        Assert.Equal(("我还年轻 我还年轻", "老王乐队"), v1[1]);

        Assert.Single(LyricsService.QueryVariants("我还年轻", "老王乐队").ToArray());
        Assert.Single(LyricsService.QueryVariants("Shape of You", "Ed Sheeran").ToArray());
        Assert.Equal(2, LyricsService.QueryVariants("山海", "草東沒有派對").ToArray().Length);
    }

    [Fact]
    public void LyricLayer_EdgeFadeMath_MatchesAllScrollPhases()
    {
        Assert.Equal((0.0, 14.0), LyricLayer.ComputeEdgeFades(0.0, 420.0, 340.0));
        Assert.Equal((7.0, 14.0), LyricLayer.ComputeEdgeFades(-7.0, 420.0, 340.0));
        Assert.Equal((14.0, 14.0), LyricLayer.ComputeEdgeFades(-40.0, 420.0, 340.0));
        Assert.Equal((14.0, 7.0), LyricLayer.ComputeEdgeFades(-73.0, 420.0, 340.0));
        Assert.Equal((14.0, 0.0), LyricLayer.ComputeEdgeFades(-80.0, 420.0, 340.0));
        Assert.Equal((0.0, 0.0), LyricLayer.ComputeEdgeFades(20.0, 300.0, 340.0));

        Assert.Equal((0.0, 14.0), LyricLayer.ComputeMarqueeEdgeFades(0.0));
        Assert.Equal((7.0, 14.0), LyricLayer.ComputeMarqueeEdgeFades(7.0));
        Assert.Equal((14.0, 14.0), LyricLayer.ComputeMarqueeEdgeFades(40.0));
    }

    [Fact]
    public void LyricLayer_WpfRender_UnidirectionalMarqueeAndEdgeFades()
    {
        using var _ = new ShimaTestHarness.ConfigGuardScope(nameof(LyricLayer_WpfRender_UnidirectionalMarqueeAndEdgeFades));

        ShimaTestHarness.RunSta(() =>
        {
            static byte SampleMaxAlpha(LyricLayer layer, int xFrom, int xTo, int yFrom, int yTo)
            {
                const int w = 340, h = 40;
                layer.Measure(new Size(w, h));
                layer.Arrange(new Rect(0, 0, w, h));
                layer.UpdateLayout();

                var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
                rtb.Render(layer);
                var stride = w * 4;
                var pixels = new byte[stride * h];
                rtb.CopyPixels(pixels, stride, 0);

                byte maxA = 0;
                for (var y = Math.Max(0, yFrom); y < Math.Min(h, yTo); y++)
                {
                    for (var x = Math.Max(0, xFrom); x < Math.Min(w, xTo); x++)
                    {
                        var a = pixels[(y * stride) + (x * 4) + 3];
                        if (a > maxA) maxA = a;
                    }
                }
                return maxA;
            }

            var layer = new LyricLayer
            {
                Width = 340,
                Height = 40,
                MaxTextWidth = 340,
                Foreground = Brushes.White,
                SubForeground = Brushes.White,
            };
            var longLine = new string('国', 32);
            layer.SetText(longLine, null, 14, 1.0);
            var (periodMain, _, loopDur, pauseHead) = layer.GetMarqueeMetricsForTest(340);

            layer.SetScrollTimeForTest(0.0);
            var oHead = layer.GetScrollOffsetsForTest().OffsetMain;
            var headLeftMax = SampleMaxAlpha(layer, 0, 10, 0, 40);
            var headRightEdgeMax = SampleMaxAlpha(layer, 336, 340, 0, 40);

            layer.SetScrollTimeForTest(pauseHead + 1.0);
            var oStep1 = layer.GetScrollOffsetsForTest().OffsetMain;

            layer.SetScrollTimeForTest(pauseHead + (loopDur * 0.35));
            var midLeftEdgeMax = SampleMaxAlpha(layer, 0, 4, 0, 40);
            var midRightEdgeMax = SampleMaxAlpha(layer, 336, 340, 0, 40);

            layer.SetScrollTimeForTest(pauseHead + loopDur - 0.1);
            var oNearEnd = layer.GetScrollOffsetsForTest().OffsetMain;

            layer.SetScrollTimeForTest(pauseHead + loopDur + 0.1);
            var oWrapped = layer.GetScrollOffsetsForTest().OffsetMain;

            layer.SetScrollTimeForTest(pauseHead + ((periodMain - 140.0) / 38.0));
            var wrapCopy1Visible = SampleMaxAlpha(layer, 20, 84, 0, 40);
            var wrapGapEmpty = SampleMaxAlpha(layer, 104, 128, 0, 40);
            var wrapCopy2Visible = SampleMaxAlpha(layer, 150, 240, 0, 40);

            var nearFullShort = new string('国', 23);
            layer.SetText(nearFullShort, longLine, 14, 1.0);
            layer.SetScrollTimeForTest(pauseHead + (loopDur * 0.35));
            var shortMainLeftMax = SampleMaxAlpha(layer, 8, 15, 2, 20);
            var shortMainRightMax = SampleMaxAlpha(layer, 325, 333, 2, 20);

            Assert.True(periodMain > 400);
            Assert.True(Math.Abs(oHead) < 0.01);
            Assert.True(Math.Abs(oStep1 - 38.0) < 0.1);
            Assert.True(oNearEnd > periodMain * 0.8);
            Assert.InRange(oWrapped, 0.0001, 10.0);

            Assert.True(headLeftMax >= 250 && headRightEdgeMax < 160,
                $"headLeft={headLeftMax}, headRightEdge={headRightEdgeMax}");
            Assert.True(midLeftEdgeMax < 160 && midRightEdgeMax < 160,
                $"midLeftEdge={midLeftEdgeMax}, midRightEdge={midRightEdgeMax}");
            Assert.True(wrapCopy1Visible >= 200 && wrapGapEmpty == 0 && wrapCopy2Visible >= 200,
                $"copy1={wrapCopy1Visible}, gap={wrapGapEmpty}, copy2={wrapCopy2Visible}");
            Assert.True(shortMainLeftMax >= 250 && shortMainRightMax >= 250,
                $"shortLeft={shortMainLeftMax}, shortRight={shortMainRightMax}");
        });
    }
}
