using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Text.Json;
using Shima.Core;
using Windows.Devices.Geolocation;

// 天气链路与交互式视觉导出工具（非自动化测试宿主）。
// 全部离线单元测试与回归套件已迁移至 xUnit 项目：tests/Shima.Tests（运行 dotnet test）。
//
// 本工具保留：
//   - 实机在线探针（默认）：系统定位 + Open-Meteo 降水预报 + NMC 灾害预警 + Nominatim 逆地理编码
//   - --showcase-shots / --showcase-motion / --greeting-shots：官网 2x HiDPI 静态/高刷动效导出
//   - --glyphs <out.png> [loHex] [hiHex]：Segoe Fluent Icons 字形码位对照表
//   - --lyricfetch <曲名> [歌手]：实机在线拉取歌词验证译文链路
//   - --startmenu：开始菜单快捷方式往返验证（会备份并原样恢复）
//   - --zh：繁简转换样本演示

Console.OutputEncoding = System.Text.Encoding.UTF8;

// 全局防写护栏：任何探针或展示截图导出都不得覆盖用户真实的 %APPDATA%\Shima\config.json
AppConfig.BlockDefaultPathWritesForTests = true;
MotionPreferences.ReducedMotionOverrideForTest = false;

// 兼容旧版发版脚本。实际测试只有 Shima.Tests 一份，沿用刚构建的同配置产物。
if (args.Contains("--selftest"))
{
    var root = new DirectoryInfo(AppContext.BaseDirectory);
    while (root is not null && !File.Exists(Path.Combine(root.FullName, "Shima.slnx")))
        root = root.Parent;
    if (root is null)
    {
        Console.Error.WriteLine("Run --selftest from a solution build, or use dotnet test tests/Shima.Tests.");
        return 1;
    }
    var config = typeof(AppConfig).Assembly.GetCustomAttribute<AssemblyConfigurationAttribute>()?.Configuration
        ?? throw new InvalidOperationException("Unknown build configuration.");
    var sdkRoot = Environment.GetEnvironmentVariable("DOTNET_ROOT");
    var start = new System.Diagnostics.ProcessStartInfo
    {
        FileName = string.IsNullOrEmpty(sdkRoot) ? "dotnet" : Path.Combine(sdkRoot, "dotnet.exe"),
        UseShellExecute = false,
        WorkingDirectory = root.FullName,
        ArgumentList = { "test", "tests/Shima.Tests/Shima.Tests.csproj", "-c", config, "--no-build" }
    };
    using var tests = System.Diagnostics.Process.Start(start)
        ?? throw new InvalidOperationException("Could not launch dotnet test.");
    await tests.WaitForExitAsync();
    return tests.ExitCode;
}

var greetingIndex = Array.IndexOf(args, "--greeting-shots");
if (greetingIndex >= 0)
{
    var output = args.ElementAtOrDefault(greetingIndex + 1) ?? "greeting-shots";
    return WeatherProbe.ShowcaseShotsExporter.RunGreetingShots(output) ? 0 : 2;
}

if (args.Contains("--showcase-motion"))
{
    var dirIdx = Array.IndexOf(args, "--showcase-motion");
    var outDir = dirIdx >= 0 && dirIdx + 1 < args.Length && !args[dirIdx + 1].StartsWith("--", StringComparison.Ordinal)
        ? args[dirIdx + 1]
        : Path.Combine(Environment.CurrentDirectory, "showcase-motion");
    var repoRoot = dirIdx >= 0 && dirIdx + 2 < args.Length && !args[dirIdx + 2].StartsWith("--", StringComparison.Ordinal)
        ? args[dirIdx + 2]
        : Environment.CurrentDirectory;
    var filter = dirIdx >= 0 && dirIdx + 3 < args.Length && !args[dirIdx + 3].StartsWith("--", StringComparison.Ordinal)
        ? args[dirIdx + 3]
        : null;
    return WeatherProbe.ShowcaseShotsExporter.RunMotionCaptures(outDir, repoRoot, filter) ? 0 : 2;
}

if (args.Contains("--showcase-shots"))
{
    var dirIdx = Array.IndexOf(args, "--showcase-shots");
    var outDir = dirIdx >= 0 && dirIdx + 1 < args.Length && !args[dirIdx + 1].StartsWith("--", StringComparison.Ordinal)
        ? args[dirIdx + 1]
        : Path.Combine(Environment.CurrentDirectory, "showcase-shots");
    var repoRoot = dirIdx >= 0 && dirIdx + 2 < args.Length && !args[dirIdx + 2].StartsWith("--", StringComparison.Ordinal)
        ? args[dirIdx + 2]
        : Environment.CurrentDirectory;
    return WeatherProbe.ShowcaseShotsExporter.Run(outDir, repoRoot) ? 0 : 2;
}

if (args.Contains("--startmenu"))
{
    Console.WriteLine("=== 开始菜单注册往返（会真的写一次，测完恢复原状）===");

    var lnkPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.Programs), StartMenu.LinkName);

    byte[]? backup = File.Exists(lnkPath)
        ? File.ReadAllBytes(lnkPath)
        : null;

    Console.WriteLine($"  原有快捷方式      : {(backup is null ? "无" : $"有（{backup.Length} 字节，测完原样写回）")}");

    var before = StartMenu.IsRegistered;
    Console.WriteLine($"  起始状态          : {(before ? "已注册" : "未注册")}");

    var ok = StartMenu.Set(true);
    Console.WriteLine($"  写入              : {(ok ? "成功" : "失败")}");

    var link = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.Programs), StartMenu.LinkName);
    Console.WriteLine($"  文件是否存在      : {File.Exists(link)}");
    Console.WriteLine($"  IsRegistered 回读 : {StartMenu.IsRegistered}");
    Console.WriteLine($"  应指向            : {Environment.ProcessPath}");

    var removed = StartMenu.Set(false);
    Console.WriteLine($"  删除              : {(removed ? "成功" : "失败")}");
    Console.WriteLine($"  清理后仍存在      : {File.Exists(link)}");

    if (backup is not null)
    {
        File.WriteAllBytes(lnkPath, backup);
        Console.WriteLine($"  已恢复原有快捷方式: {File.Exists(lnkPath)}");
    }

    var clean = ok && (backup is not null ? File.Exists(link) : !File.Exists(link));
    Console.WriteLine();
    Console.WriteLine(clean ? "OK 往返通过，原状已恢复" : "FAIL 往返失败");
    return clean ? 0 : 2;
}

if (args.Contains("--zh"))
{
    Console.WriteLine("=== 繁体 → 简体（LCMapStringEx）===");

    string[] samples =
    [
        "我還年輕 我還年輕", "老王樂隊", "山海", "草東沒有派對", "醜奴兒",
        "已经是简体了", "Bohemian Rhapsody",
        "月が綺麗ねと言われたい！",
    ];

    foreach (var x in samples)
    {
        var y = ChineseText.ToSimplified(x);
        var mark = ChineseText.DiffersWhenSimplified(x) ? "变了" : "没变";
        Console.WriteLine($"  {mark}  「{x}」 → 「{y}」");
    }

    return 0;
}

if (args.Contains("--lyricfetch"))
{
    var i = Array.IndexOf(args, "--lyricfetch");
    var title = i + 1 < args.Length ? args[i + 1] : "Hey There Delilah";
    var artist = i + 2 < args.Length ? args[i + 2] : "";

    Console.WriteLine($"=== 实拉歌词：「{title}」{artist} ===");

    using var svc = new LyricsService();
    var done = new ManualResetEventSlim();
    svc.TryGet(title, artist, null, out var lines, done.Set);

    if (lines is null && !done.Wait(TimeSpan.FromSeconds(15)))
    {
        Console.WriteLine("  超时，没拉到");
        return 2;
    }

    svc.TryGet(title, artist, null, out lines);

    if (lines is null || lines.Length == 0)
    {
        Console.WriteLine($"  没有歌词（LastError={svc.LastError}）");
        return 2;
    }

    var translated = lines.Count(l => l.Translation is not null);
    Console.WriteLine($"  {lines.Length} 行，其中 {translated} 行带译文");

    foreach (var l in lines.Take(6))
        Console.WriteLine($"    [{l.Time.TotalSeconds,6:F2}] {l.Text}\n             ↳ {l.Translation ?? "（无译文）"}");

    Console.WriteLine(translated > 0
        ? "  ✓ 译文链路通"
        : "  · 这首没有译文（中文歌正常如此；外语歌为 0 才说明链路断了）");

    return 0;
}

if (args.Contains("--glyphs"))
{
    var outPath = args.Length > 1 ? args[1] : "glyphs.png";
    var lo = args.Length > 2 ? Convert.ToInt32(args[2], 16) : 0xE700;
    var hi = args.Length > 3 ? Convert.ToInt32(args[3], 16) : 0xE8FF;
    RenderGlyphSheet(outPath, lo, hi);
    return 0;
}

Console.WriteLine("=== 1. 系统定位（Windows.Devices.Geolocation）===");

double lat, lon;

try
{
    var access = await Geolocator.RequestAccessAsync();
    Console.WriteLine($"权限     : {access}");

    if (access != GeolocationAccessStatus.Allowed)
    {
        Console.WriteLine();
        Console.WriteLine("定位不可用。若要启用：设置 → 隐私和安全性 → 位置，");
        Console.WriteLine("打开「位置服务」与「让桌面应用访问你的位置」。");
        Console.WriteLine("产品侧需要有手动填经纬度的回落路径。");
        return 1;
    }

    var locator = new Geolocator { DesiredAccuracyInMeters = 3000 };

    var started = DateTime.Now;
    var position = await locator.GetGeopositionAsync();
    var elapsed = (DateTime.Now - started).TotalMilliseconds;

    var point = position.Coordinate.Point.Position;
    lat = point.Latitude;
    lon = point.Longitude;

    Console.WriteLine($"耗时     : {elapsed:F0}ms");
    Console.WriteLine($"坐标     : {lat:F2}, {lon:F2}   （已降到 2 位小数）");
    Console.WriteLine($"精度     : ±{position.Coordinate.Accuracy:F0}m");
    Console.WriteLine($"来源     : {position.Coordinate.PositionSource}");

    var civic = position.CivicAddress;
    Console.WriteLine(
        $"行政区   : 省={Blank(civic?.State)} 市={Blank(civic?.City)} "
        + $"国={Blank(civic?.Country)} 邮编={Blank(civic?.PostalCode)}");
}
catch (Exception ex)
{
    Console.WriteLine($"定位失败 : {ex.GetType().Name} — {ex.Message}");
    return 1;
}

Console.WriteLine();
Console.WriteLine("=== 2. Open-Meteo 降水预报（无需 API key）===");

var url =
    $"https://api.open-meteo.com/v1/forecast?latitude={lat.ToString("F4", CultureInfo.InvariantCulture)}"
    + $"&longitude={lon.ToString("F4", CultureInfo.InvariantCulture)}"
    + "&minutely_15=precipitation,precipitation_probability"
    + "&current=temperature_2m,precipitation,weather_code"
    + "&forecast_minutely_15=12&timezone=auto";

try
{
    using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
    http.DefaultRequestHeaders.Add("User-Agent", "Shima-WeatherProbe");

    var started = DateTime.Now;
    var json = await http.GetStringAsync(url);
    var elapsed = (DateTime.Now - started).TotalMilliseconds;

    Console.WriteLine($"请求耗时 : {elapsed:F0}ms   响应 {json.Length} 字节");

    using var doc = JsonDocument.Parse(json);
    var root = doc.RootElement;

    if (root.TryGetProperty("timezone", out var tz))
        Console.WriteLine($"时区     : {tz.GetString()}");

    if (root.TryGetProperty("current", out var current))
    {
        var temp = current.TryGetProperty("temperature_2m", out var t) ? t.GetDouble() : double.NaN;
        var code = current.TryGetProperty("weather_code", out var c) ? c.GetInt32() : -1;
        var now = current.TryGetProperty("precipitation", out var p) ? p.GetDouble() : 0;
        Console.WriteLine($"当前     : {temp:F1}°C  降水 {now:F2}mm  天气码 {code}（{Describe(code)}）");
    }

    if (root.TryGetProperty("minutely_15", out var minutely))
    {
        var times = minutely.GetProperty("time");
        var precip = minutely.GetProperty("precipitation");
        var prob = minutely.GetProperty("precipitation_probability");

        Console.WriteLine();
        Console.WriteLine("未来 3 小时（15 分钟一格）：");
        Console.WriteLine("  时刻     降水mm  概率  强度");

        for (var i = 0; i < times.GetArrayLength(); i++)
        {
            var time = times[i].GetString() ?? "";
            var mm = precip[i].ValueKind == JsonValueKind.Number ? precip[i].GetDouble() : 0;
            var pct = prob[i].ValueKind == JsonValueKind.Number ? prob[i].GetInt32() : 0;

            var bars = (int)Math.Round(Math.Min(mm, 4) / 4 * 20);
            var clock = time.Length >= 16 ? time[11..16] : time;

            Console.WriteLine($"  {clock}    {mm,5:F2}   {pct,3}%  {new string('█', bars)}");
        }
    }

    Console.WriteLine();
    Console.WriteLine("✓ 数据源可用");
}
catch (Exception ex)
{
    Console.WriteLine($"请求失败 : {ex.GetType().Name} — {ex.Message}");
    return 1;
}

Console.WriteLine();
Console.WriteLine("=== 3. 灾害预警：中国气象局（无需 API key）===");

try
{
    using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
    http.DefaultRequestHeaders.Add("User-Agent", "Mozilla/5.0");
    http.DefaultRequestHeaders.Add("Referer", "https://www.nmc.cn/");
    http.DefaultRequestHeaders.Add("Accept", "application/json,text/plain,*/*");
    http.DefaultRequestHeaders.Add("Accept-Language", "zh-CN,zh;q=0.9");

    var started = DateTime.Now;
    var json = await http.GetStringAsync("https://www.nmc.cn/rest/findAlarm?pageNo=1&pageSize=40");
    var elapsed = (DateTime.Now - started).TotalMilliseconds;

    using var doc = JsonDocument.Parse(json);
    var root = doc.RootElement;

    Console.WriteLine($"请求耗时 : {elapsed:F0}ms   code={root.GetProperty("code")}");

    var page = root.GetProperty("data").GetProperty("page");
    Console.WriteLine($"全国在效 : {page.GetProperty("count")} 条，共 {page.GetProperty("totalPage")} 页");

    Console.WriteLine();
    Console.WriteLine("前 10 条（alertid 前 6 位 = 国标区划码）：");

    foreach (var item in page.GetProperty("list").EnumerateArray().Take(10))
    {
        var id = item.GetProperty("alertid").GetString() ?? "";
        var title = item.GetProperty("title").GetString() ?? "";
        var region = id.Length >= 6 ? id[..6] : "??????";
        Console.WriteLine($"  {region}  {title}");
    }

    if (root.GetProperty("data").TryGetProperty("provinceAlarms", out var prov)
        && prov.ValueKind == JsonValueKind.Array)
    {
        Console.WriteLine();
        Console.WriteLine($"省级预警 : {prov.GetArrayLength()} 条（单独一组，覆盖整省）");
        foreach (var item in prov.EnumerateArray().Take(3))
            Console.WriteLine($"  {item.GetProperty("title").GetString()}");
    }

    Console.WriteLine();
    Console.WriteLine("✓ 无需 API key，接口可用");
}
catch (Exception ex)
{
    Console.WriteLine($"请求失败 : {ex.GetType().Name} — {ex.Message}");
}

Console.WriteLine();
Console.WriteLine("=== 4. 坐标 → 行政区划：反向地理编码（OpenStreetMap Nominatim）===");

try
{
    using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
    http.DefaultRequestHeaders.Add("User-Agent", "Shima-WeatherProbe/1.0");

    var geoUrl = $"https://nominatim.openstreetmap.org/reverse?lat={lat.ToString("F4", CultureInfo.InvariantCulture)}"
        + $"&lon={lon.ToString("F4", CultureInfo.InvariantCulture)}"
        + "&format=json&zoom=10&accept-language=zh-CN";

    var started = DateTime.Now;
    var json = await http.GetStringAsync(geoUrl);
    var elapsed = (DateTime.Now - started).TotalMilliseconds;

    using var doc = JsonDocument.Parse(json);
    Console.WriteLine($"请求耗时 : {elapsed:F0}ms");

    if (doc.RootElement.TryGetProperty("address", out var addr))
    {
        foreach (var field in new[] { "state", "city", "county", "town", "district" })
        {
            if (addr.TryGetProperty(field, out var v))
                Console.WriteLine($"  {field,-10}: {v.GetString()}");
        }
    }

    if (doc.RootElement.TryGetProperty("display_name", out var dn))
        Console.WriteLine($"  完整地址  : {dn.GetString()}");
}
catch (Exception ex)
{
    Console.WriteLine($"反向地理编码失败 : {ex.GetType().Name} — {ex.Message}");
}

return 0;

static string Blank(string? s) => string.IsNullOrWhiteSpace(s) ? "(空)" : s;

static void RenderGlyphSheet(string path, int first, int last)
{
    const int Columns = 16;
    const double Cell = 56;

    var count = last - first + 1;
    var rows = (int)Math.Ceiling(count / (double)Columns);

    var visual = new System.Windows.Media.DrawingVisual();
    using (var dc = visual.RenderOpen())
    {
        dc.DrawRectangle(
            System.Windows.Media.Brushes.Black, null,
            new System.Windows.Rect(0, 0, Columns * Cell, rows * Cell));

        var icon = new System.Windows.Media.Typeface(
            new System.Windows.Media.FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
            System.Windows.FontStyles.Normal,
            System.Windows.FontWeights.Normal,
            System.Windows.FontStretches.Normal);

        var label = new System.Windows.Media.Typeface("Consolas");

        for (var i = 0; i < count; i++)
        {
            var code = first + i;
            var x = (i % Columns) * Cell;
            var y = (i / Columns) * Cell;

            var glyph = new System.Windows.Media.FormattedText(
                char.ConvertFromUtf32(code),
                CultureInfo.InvariantCulture,
                System.Windows.FlowDirection.LeftToRight,
                icon, 22, System.Windows.Media.Brushes.White, 1.0);

            dc.DrawText(glyph, new System.Windows.Point(x + (Cell - glyph.Width) / 2, y + 6));

            var text = new System.Windows.Media.FormattedText(
                code.ToString("X4"),
                CultureInfo.InvariantCulture,
                System.Windows.FlowDirection.LeftToRight,
                label, 9, System.Windows.Media.Brushes.Gray, 1.0);

            dc.DrawText(text, new System.Windows.Point(x + (Cell - text.Width) / 2, y + 38));
        }
    }

    var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap(
        (int)(Columns * Cell), (int)(rows * Cell), 96, 96,
        System.Windows.Media.PixelFormats.Pbgra32);
    bitmap.Render(visual);

    var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
    encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));

    using var stream = File.Create(path);
    encoder.Save(stream);

    Console.WriteLine($"已渲染 U+{first:X4}–U+{last:X4} 共 {count} 个字形 → {path}");
}

static string Describe(int code) => code switch
{
    0 => "晴",
    1 or 2 or 3 => "多云",
    45 or 48 => "雾",
    51 or 53 or 55 => "毛毛雨",
    56 or 57 => "冻毛毛雨",
    61 => "小雨",
    63 => "中雨",
    65 => "大雨",
    66 or 67 => "冻雨",
    71 or 73 or 75 => "雪",
    77 => "雪粒",
    80 or 81 or 82 => "阵雨",
    85 or 86 => "阵雪",
    95 => "雷暴",
    96 or 99 => "雷暴伴冰雹",
    _ => $"未知({code})",
};
