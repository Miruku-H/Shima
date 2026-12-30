using Shima.Core;
using Xunit;

namespace Shima.Tests;

/// <summary>
/// Offline unit tests for Weather precipitation/alert parsing, region roundtrips,
/// GeoLocation region hierarchy sorting, and rain chart highlight range calculation.
/// Migrated from WeatherProbe.Program.SelfTest.
/// </summary>
public sealed class WeatherCoreTests
{
    private static readonly DateTime T0 = new(2026, 8, 25, 12, 0, 0);

    private static PrecipSlot[] Slots(DateTime start, params double[] mm)
    {
        var result = new PrecipSlot[mm.Length];
        for (var i = 0; i < mm.Length; i++)
            result[i] = new PrecipSlot(start.AddMinutes(15 * i), mm[i], 80);
        return result;
    }

    [Fact]
    public void Read_AllDry_ReportsNoRain()
    {
        using var _ = new ShimaTestHarness.ConfigGuardScope(nameof(Read_AllDry_ReportsNoRain));
        var dry = Weather.Read(Slots(T0, 0, 0, 0, 0), T0);
        Assert.Null(dry.StartsIn);
        Assert.False(dry.RainingNow);
    }

    [Fact]
    public void Read_RainStartsAtThirdSlot_ReportsExactStartsInByTimestamp()
    {
        using var _ = new ShimaTestHarness.ConfigGuardScope(nameof(Read_RainStartsAtThirdSlot_ReportsExactStartsInByTimestamp));
        var soon = Weather.Read(Slots(T0, 0, 0, 0.5, 0.5), T0);
        Assert.Equal(TimeSpan.FromMinutes(30), soon.StartsIn);
        Assert.False(soon.RainingNow);

        var offset = Weather.Read(Slots(T0, 0, 0, 0.5, 0.5), T0.AddMinutes(7));
        Assert.Equal(TimeSpan.FromMinutes(23), offset.StartsIn);
    }

    [Fact]
    public void Read_DropsPastSlots()
    {
        var stale = Weather.Read(Slots(T0.AddHours(-3), 9, 9, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0), T0);
        Assert.False(stale.RainingNow);
        Assert.Null(stale.StartsIn);
    }

    [Fact]
    public void Read_RainingNow_ReportsDurationWithoutStartsIn_AndSplitsAcrossDryGap()
    {
        var now = Weather.Read(Slots(T0, 0.5, 0.5, 0, 0), T0);
        Assert.True(now.RainingNow);
        Assert.Null(now.StartsIn);
        Assert.Equal(TimeSpan.FromMinutes(30), now.Duration);

        var gap = Weather.Read(Slots(T0, 0.5, 0, 0.5, 0.5), T0);
        Assert.True(gap.RainingNow);
        Assert.Equal(TimeSpan.FromMinutes(15), gap.Duration);
    }

    [Fact]
    public void Read_RainToWindowEnd_MarksDurationAsFloorAndDescribesAtLeast()
    {
        var tail = Weather.Read(Slots(T0, 0, 0.5, 0.5, 0.5), T0);
        Assert.True(tail.DurationIsFloor);
        var (_, tailDetail) = Weather.Describe(tail);
        Assert.True(
            tailDetail.Contains("至少", StringComparison.Ordinal) || tailDetail.Contains("at least", StringComparison.OrdinalIgnoreCase),
            $"Unexpected detail text: {tailDetail}");
    }

    [Fact]
    public void Read_IgnoresLowProbabilityAndTraceDrizzle()
    {
        var unsure = new[]
        {
            new PrecipSlot(T0, 0, 20),
            new PrecipSlot(T0.AddMinutes(15), 2.0, 30),
            new PrecipSlot(T0.AddMinutes(30), 2.0, 30),
        };
        Assert.Null(Weather.Read(unsure, T0).StartsIn);

        var drizzle = Weather.Read(Slots(T0, 0, 0.05, 0.05), T0);
        Assert.Null(drizzle.StartsIn);
    }

    [Fact]
    public void Read_NormalizesBarsAndHandlesEmptyInput()
    {
        var chart = Weather.Read(Slots(T0, 0, 1.0, 9.9), T0);
        Assert.Equal(3, chart.Bars.Length);
        Assert.All(chart.Bars, b => Assert.InRange(b, 0, 1));
        Assert.Equal(1.0, chart.Bars[2]);

        var empty = Weather.Read([], T0);
        Assert.Empty(empty.Bars);
        Assert.Null(empty.StartsIn);
    }

    [Fact]
    public void MatchAlerts_FiltersStrictlyByProvinceAndLastAdminLevel_AndDropsStale()
    {
        var local = new Region("辽宁省", ["沈阳市", "浑南区"]);
        var fresh = T0.AddMinutes(-30).ToString("yyyy/MM/dd HH:mm");
        var nowCst = new DateTimeOffset(T0, Weather.ChinaStandardOffset);

        var nation = new[]
        {
            new WeatherAlert("a1", "辽宁省大连市庄河市气象台发布冰雹橙色预警信号", fresh),
            new WeatherAlert("a2", "辽宁省沈阳市气象台发布暴雨黄色预警信号", fresh),
            new WeatherAlert("a3", "辽宁省沈阳市浑南区气象台发布雷电黄色预警信号", fresh),
            new WeatherAlert("a4", "辽宁省铁岭市铁岭县气象台发布雷雨大风黄色预警信号", fresh),
            new WeatherAlert("a5", "吉林省沈阳市气象台发布大风蓝色预警信号", fresh),
            new WeatherAlert("a6", "辽宁省沈阳市康平县气象台发布暴雨黄色预警信号", fresh),
        };

        var matched = Weather.MatchAlerts(nation, local, nowCst);
        Assert.Equal(2, matched.Length);
        Assert.All(matched, a => Assert.True(a.Id is "a2" or "a3"));
        Assert.DoesNotContain(matched, a => a.Id is "a1" or "a5" or "a6");

        Assert.Equal("康平县", Weather.LastAdminLevel("辽宁省沈阳市康平县气象台发布暴雨黄色预警信号"));
        Assert.Equal("沈阳市", Weather.LastAdminLevel("辽宁省沈阳市气象台发布暴雨黄色预警信号"));

        var staleAlerts = new[]
        {
            new WeatherAlert("s1", "辽宁省沈阳市气象台发布暴雨黄色预警信号",
                T0.AddHours(-14).ToString("yyyy/MM/dd HH:mm")),
        };
        Assert.Empty(Weather.MatchAlerts(staleAlerts, local, nowCst));

        var noTime = new[] { new WeatherAlert("n1", "辽宁省沈阳市气象台发布暴雨黄色预警信号", "") };
        Assert.Single(Weather.MatchAlerts(noTime, local, nowCst));

        var provincial = new[]
        {
            new WeatherAlert("p1", "辽宁省气象台发布暴雨蓝色预警", fresh),
            new WeatherAlert("p2", "陕西省气象台发布山洪灾害黄色预警", fresh),
        };
        var prov = Weather.MatchAlerts(provincial, local, nowCst, provinceWide: true);
        Assert.Single(prov);
        Assert.Equal("p1", prov[0].Id);

        var (kind, org) = Weather.SplitAlertTitle("辽宁省沈阳市气象台发布暴雨黄色预警信号");
        Assert.Equal("暴雨黄色", kind);
        Assert.Equal("辽宁省沈阳市", org);
    }

    [Theory]
    [InlineData("辽宁省", new[] { "沈阳市", "浑南区" })]
    [InlineData("辽宁省", new[] { "沈阳市" })]
    [InlineData("上海市", new string[0])]
    [InlineData("内蒙古自治区", new[] { "呼伦贝尔市", "鄂温克族自治旗" })]
    [InlineData("新疆维吾尔自治区", new[] { "伊犁哈萨克自治州" })]
    public void Region_ConfigTextRoundtripsAccurately(string province, string[] locals)
    {
        var region = new Region(province, locals);
        var text = region.ToConfigText();
        var back = Weather.ParseRegionText(text);

        Assert.NotNull(back);
        Assert.Equal(region.Province, back.Value.Province);
        Assert.Equal(region.Locals, back.Value.Locals);
    }

    [Fact]
    public void Region_DisplayStringIsNotValidConfigText_AndInvalidInputsReturnNull()
    {
        var region = new Region("辽宁省", ["沈阳市", "浑南区"]);
        var viaToString = Weather.ParseRegionText(region.ToString());
        Assert.True(
            viaToString is null
            || viaToString.Value.Locals.Any(x => x.Contains('/') || x.Contains('·'))
            || viaToString.Value.Province.Contains('/'),
            $"Display string unexpectedly parsed cleanly as config text: {viaToString}");

        Assert.Null(Weather.ParseRegionText(null));
        Assert.Null(Weather.ParseRegionText(""));
        Assert.Null(Weather.ParseRegionText("没有行政后缀"));
    }

    [Fact]
    public void GeoLocation_ParseRegion_OrdersFromCoarseToFine_AndSeverityCheckWorks()
    {
        var messy = GeoLocation.ParseRegion(
            """{"address":{"state":"辽宁省","city":"浑南区"},"display_name":"某街道, 浑南区, 沈阳市, 辽宁省, 中国"}""");

        Assert.NotNull(messy);
        Assert.Equal("辽宁省沈阳市浑南区", messy.Value.ToConfigText());

        Assert.True(Weather.IsSevere("发布暴雨红色预警信号"));
        Assert.True(Weather.IsSevere("发布冰雹橙色预警信号"));
        Assert.False(Weather.IsSevere("发布大风蓝色预警信号"));
    }

    [Fact]
    public void HighlightRange_HandlesDryNowLaterMidSlotAndEmptyWithoutThrowing()
    {
        var drySlots = new[]
        {
            new PrecipSlot(T0, 0, 0),
            new PrecipSlot(T0.AddMinutes(15), 0, 5),
            new PrecipSlot(T0.AddMinutes(30), 0, 10),
            new PrecipSlot(T0.AddMinutes(45), 0, 0),
        };
        var dryOutlook = Weather.Read(drySlots, T0);
        Assert.False(dryOutlook.RainingNow);
        Assert.Null(dryOutlook.StartsIn);
        Assert.Equal((-1, -1), Weather.HighlightRange(dryOutlook));

        var nowSlots = new[]
        {
            new PrecipSlot(T0, 0.4, 80),
            new PrecipSlot(T0.AddMinutes(15), 0.3, 70),
            new PrecipSlot(T0.AddMinutes(30), 0, 10),
            new PrecipSlot(T0.AddMinutes(45), 0, 0),
        };
        Assert.Equal((0, 1), Weather.HighlightRange(Weather.Read(nowSlots, T0)));

        var laterSlots = new[]
        {
            new PrecipSlot(T0, 0, 0),
            new PrecipSlot(T0.AddMinutes(15), 0, 10),
            new PrecipSlot(T0.AddMinutes(30), 0.5, 80),
            new PrecipSlot(T0.AddMinutes(45), 0.5, 80),
        };
        var laterOutlook = Weather.Read(laterSlots, T0);
        var laterRange = Weather.HighlightRange(laterOutlook);
        Assert.Equal((2, 3), laterRange);
        Assert.InRange(laterRange.From, 0, laterOutlook.Bars.Length - 1);
        Assert.InRange(laterRange.To, 0, laterOutlook.Bars.Length - 1);

        Assert.Equal((2, 3), Weather.HighlightRange(Weather.Read(laterSlots, T0.AddMinutes(5))));
        Assert.Equal((-1, -1), Weather.HighlightRange(new RainOutlook()));
    }
}
