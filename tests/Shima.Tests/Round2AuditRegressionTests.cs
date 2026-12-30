using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading;
using System.Windows.Threading;
using Shima.Core;

namespace Shima.Tests;

/// <summary>
/// Round-2 审计修复集成回归测试（SW-01/SW-02, AU-01/AU-05/AU-08, LR-01/LR-04, MS-01）。
/// 全部用例运行在隔离临时目录中，绝不碰用户真实 %APPDATA%\Shima\config.json。
/// </summary>
public sealed class Round2AuditRegressionTests(Xunit.Abstractions.ITestOutputHelper output)
{
    [Xunit.Fact]
    public void AllChecksPass() => ShimaTestHarness.RunSuite(nameof(Round2AuditRegressionTests), () => Run(), output);

    public static bool Run()
    {
        Console.WriteLine("=== Round-2 审计修复集成自检（SW-01/02, AU-01/05/08, LR-01/04, MS-01）===");
        var passed = 0;
        var failed = 0;

        void RunCase(string name, Func<(bool Ok, string Detail)> body)
        {
            try
            {
                var (ok, detail) = body();
                if (ok)
                {
                    passed++;
                    Console.WriteLine($"  ✓ {name}");
                }
                else
                {
                    failed++;
                    Console.WriteLine($"  ✗ {name} —— {detail}");
                }
            }
            catch (Exception ex)
            {
                failed++;
                Console.WriteLine($"  ✗ {name} —— {ex.GetType().Name}: {ex.Message}");
            }
        }

        // 1. SW-01: 启动文件锁导致初始加载失败时，即使 _pendingSave 为空也通过 _saveTimer 重试恢复历史
        RunCase("SW-01: ShelfStore 冷启动文件锁在无新增写入时经 _saveTimer 重试恢复磁盘历史", () =>
        {
            var dir = CreateTempDir("r2-sw01");
            try
            {
                var now = new DateTime(2026, 12, 24, 12, 0, 0, DateTimeKind.Utc);
                using (var seed = new ShelfStore(dir, () => now))
                {
                    seed.AddText("sw01-alpha");
                    seed.AddText("sw01-beta");
                    seed.Flush();
                }

                return RunSta(() =>
                {
                    // ShelfStore 捕获 Application.Current?.Dispatcher ?? Dispatcher.CurrentDispatcher。
                    // 在多套件 --selftest 进程中，先前 STA 套件可能已创建并退出了 Application.Current 线程；
                    // 若该 Dispatcher 已不再存活，则使用其直接 Flush() 验证 SW-01 核心分支，
                    // 若仍存活（或当前线程就是其宿主）则通过 _saveTimer 异步回调泵送验证。
                    using var store = new ShelfStore(dir, () => now)
                    {
                        RetryDelayForTest = TimeSpan.FromMilliseconds(80),
                    };

                    var dataPath = store.DataPath;
                    using (var locker = new FileStream(dataPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                    {
                        store.Load();
                        if (!store.NeedsInitialReadForTest || store.HasPendingSaveForTest || store.Clipboard.Count != 0)
                            return (false, $"锁期间状态异常: needsRead={store.NeedsInitialReadForTest}, pending={store.HasPendingSaveForTest}, count={store.Clipboard.Count}");
                    }

                    var targetDispatcher = System.Windows.Application.Current?.Dispatcher ?? Dispatcher.CurrentDispatcher;
                    if (ReferenceEquals(targetDispatcher, Dispatcher.CurrentDispatcher))
                    {
                        // 当前线程即 ShelfStore 绑定的 UI Dispatcher：解锁后零新增写入，等待 _saveTimer 自动重试恢复
                        var deadline = Environment.TickCount64 + 3000;
                        while (store.NeedsInitialReadForTest && Environment.TickCount64 < deadline)
                        {
                            PumpDispatcher(targetDispatcher);
                            Thread.Sleep(25);
                        }
                        PumpDispatcher(targetDispatcher);
                    }
                    else
                    {
                        // 多套件进程中 Application.Current 所在旧 STA 线程已退出：直接触发 Flush() 走 SW-01 无 _pendingSave 重读分支
                        store.Flush();
                    }

                    var texts = store.Clipboard.Select(e => e.Text).ToArray();
                    var ok = !store.NeedsInitialReadForTest
                        && texts.SequenceEqual(["sw01-beta", "sw01-alpha"]);
                    return (ok, $"needsRead={store.NeedsInitialReadForTest}, texts=[{string.Join(',', texts)}]");
                });
            }
            finally
            {
                TryDeleteDir(dir);
            }
        });

        // 2. SW-02: DPAPI 加密失败时中止写入，不覆盖磁盘 shelf.json 并保留 _pendingSave 供恢复重试
        RunCase("SW-02: ShelfStore DPAPI 瞬态加密失败中止写盘、保留原文件并在恢复后完整落盘", () =>
        {
            var dir = CreateTempDir("r2-sw02");
            try
            {
                var now = new DateTime(2026, 12, 24, 12, 5, 0, DateTimeKind.Utc);
                using (var seed = new ShelfStore(dir, () => now))
                {
                    seed.AddText("disk-original");
                    seed.Flush();
                }

                var dataPath = Path.Combine(dir, "shelf.json");
                var originalBytes = File.ReadAllBytes(dataPath);

                return RunSta(() =>
                {
                    var failDpapi = true;
                    using var store = new ShelfStore(dir, () => now)
                    {
                        RetryDelayForTest = TimeSpan.FromSeconds(30),
                        ProtectTextForTest = plain => failDpapi ? "" : SecureText.Protect(plain),
                    };
                    store.Load();
                    store.AddText("new-item-during-dpapi-outage");
                    store.Flush();

                    var diskPreserved = originalBytes.SequenceEqual(File.ReadAllBytes(dataPath));
                    var keptPending = store.HasPendingSaveForTest;

                    // 恢复 DPAPI 后 Flush，应写出原条目与新增条目
                    failDpapi = false;
                    store.Flush();
                    var pendingCleared = !store.HasPendingSaveForTest;

                    using var verify = new ShelfStore(dir, () => now);
                    verify.Load();
                    var reloaded = verify.Clipboard.Select(e => e.Text).ToArray();
                    var ok = diskPreserved && keptPending && pendingCleared
                        && reloaded.SequenceEqual(["new-item-during-dpapi-outage", "disk-original"]);
                    return (ok, $"preserved={diskPreserved}, keptPending={keptPending}, cleared={pendingCleared}, reloaded=[{string.Join(',', reloaded)}]");
                });
            }
            finally
            {
                TryDeleteDir(dir);
            }
        });

        // 3. MS-01: RecentMediaStore 遇到瞬态 DPAPI 读失败时不误清 recent-media.json 与 recent-art/
        RunCase("MS-01: RecentMediaStore 瞬态 DPAPI 读失败中止加载，保留 recent-media.json 与封面且恢复后可读回", () =>
        {
            var dir = CreateTempDir("r2-ms01");
            try
            {
                var pngBytes = CreateTinyPng();
                var playedAt = new DateTimeOffset(2026, 12, 24, 12, 10, 0, TimeSpan.Zero);
                string? savedArtPath;
                byte[] originalJsonBytes;

                {
                    var writer = new RecentMediaStore(dir, maxItems: 5);
                    writer.RecordTrack("夜曲", "周杰伦", "十一月的萧邦", "cloudmusic.exe", playedAt, pngBytes, "#224466");
                    var head = writer.GetItems()[0];
                    savedArtPath = head.ArtworkPath;
                    originalJsonBytes = File.ReadAllBytes(writer.DataPath);
                }

                // 模拟 DPAPI 瞬态故障：Protect 返回空串 / TryUnprotect 返回 false
                var outageReader = new RecentMediaStore(
                    dir,
                    maxItems: 5,
                    protectText: _ => "",
                    tryUnprotectText: (string _, out string plain) => { plain = ""; return false; });
                outageReader.Load();

                var notMarkedLoaded = !outageReader.IsLoadedForTest;
                var jsonUntouched = File.Exists(outageReader.DataPath)
                    && originalJsonBytes.SequenceEqual(File.ReadAllBytes(outageReader.DataPath));
                var artPreserved = !string.IsNullOrEmpty(savedArtPath) && File.Exists(savedArtPath);
                var noCorruptBackup = outageReader.GetCorruptBackupSizeBytes() == 0;

                // 恢复正常 DPAPI 后应完整读回
                var recovered = new RecentMediaStore(dir, maxItems: 5);
                recovered.Load();
                var items = recovered.GetItems();
                var ok = notMarkedLoaded && jsonUntouched && artPreserved && noCorruptBackup
                    && recovered.IsLoadedForTest
                    && items.Count == 1
                    && items[0].Title == "夜曲"
                    && items[0].Artist == "周杰伦";
                return (ok, $"notLoaded={notMarkedLoaded}, jsonUntouched={jsonUntouched}, artPreserved={artPreserved}, noCorrupt={noCorruptBackup}, recoveredCount={items.Count}");
            }
            finally
            {
                TryDeleteDir(dir);
            }
        });

        // 4. LR-01: 极深嵌套 TTML <span> 不会 StackOverflow，且同级正常段落照常解析
        RunCase("LR-01: 4000 层深度嵌套 TTML <span> 不发生栈溢出且保留同级正常段落", () =>
        {
            const int depth = 4000;
            var sb = new StringBuilder(depth * 24 + 512);
            sb.Append("""<?xml version="1.0" encoding="UTF-8"?><tt xmlns="http://www.w3.org/ns/ttml"><body><div>""");
            sb.Append("""<p begin="00:00:01.000" end="00:00:04.000">""");
            for (var i = 0; i < depth; i++) sb.Append("<span>");
            sb.Append("deep-tail");
            for (var i = 0; i < depth; i++) sb.Append("</span>");
            sb.Append("</p>");
            sb.Append("""<p begin="00:00:05.000" end="00:00:08.000">normal sibling line</p>""");
            sb.Append("</div></body></tt>");

            var lines = Lyrics.ParseTtml(sb.ToString());
            var hasNormal = lines.Any(l => l.Text == "normal sibling line");
            return (hasNormal, $"lineCount={lines.Length}, texts=[{string.Join('|', lines.Select(l => l.Text))}]");
        });

        // 5. LR-04: 日语罗马音转写与注音保留英文词（love/baby/don't）同时保持促音与日英混排对齐
        RunCase("LR-04: JapaneseFurigana 完整保留英文词不拆碎，并正确对齐日英混排注音与空格促音", () =>
        {
            var rLove = JapaneseFurigana.RomajiToHiragana("love baby don't world");
            var rSokuon = JapaneseFurigana.RomajiToHiragana("ma t te i s sho");
            var annotated = JapaneseFurigana.AnnotateWithFurigana("君のloveを守る", "kimi no love wo mamoru");
            var annotatedYou = JapaneseFurigana.AnnotateWithFurigana("君とyouの未来", "kimi to you no mirai");

            var ok = rLove == "lovebabydon'tworld"
                && rSokuon == "まっていっしょ"
                && annotated.Contains("君（きみ）", StringComparison.Ordinal)
                && annotated.Contains("love", StringComparison.Ordinal)
                && annotated.Contains("守（まも）る", StringComparison.Ordinal)
                && annotatedYou.Contains("君（きみ）", StringComparison.Ordinal)
                && annotatedYou.Contains("you", StringComparison.Ordinal)
                && annotatedYou.Contains("未来（みらい）", StringComparison.Ordinal);
            return (ok, $"rLove='{rLove}', rSokuon='{rSokuon}', annotated='{annotated}', annotatedYou='{annotatedYou}'");
        });

        // 6. AU-01: AppConfig.FlushForShutdown 同步排空防抖定时器与在途写入并落盘最新状态（使用隔离路径）
        RunCase("AU-01: AppConfig.FlushForShutdown 排空防抖写入并落盘，且不碰真实 config.json", () =>
        {
            var dir = CreateTempDir("r2-au01");
            try
            {
                var isoPath = Path.Combine(dir, "config.json");
                var cfg = new AppConfig { PersistencePathOverride = isoPath, LyricOffsetMs = 120 };
                cfg.RequestSave();
                cfg.LyricOffsetMs = -240;
                cfg.RequestSave();
                cfg.FlushForShutdown();

                var flushedFlag = cfg.IsFlushedForShutdownForTest;
                var loaded = AppConfig.LoadFromFile(isoPath);
                var ok = flushedFlag && File.Exists(isoPath) && loaded.LyricOffsetMs == -240;
                return (ok, $"flushed={flushedFlag}, exists={File.Exists(isoPath)}, offset={loaded.LyricOffsetMs}");
            }
            finally
            {
                TryDeleteDir(dir);
            }
        });

        // 7. AU-05: FastHttp.OrderAddressesInterleaved RFC 8305 交错排序防止 4+ A 记录挤掉全部 IPv6
        RunCase("AU-05: FastHttp.OrderAddressesInterleaved 交错排列 IPv4/IPv6 且保持同族相对顺序", () =>
        {
            var input = new[]
            {
                IPAddress.Parse("1.1.1.1"),
                IPAddress.Parse("1.1.1.2"),
                IPAddress.Parse("1.1.1.3"),
                IPAddress.Parse("1.1.1.4"),
                IPAddress.Parse("2606:4700:4700::1111"),
                IPAddress.Parse("2606:4700:4700::1001"),
            };

            var interleaved = FastHttp.OrderAddressesInterleaved(input);
            var first4 = interleaved.Take(4).Select(a => a.ToString()).ToArray();
            var expectedFirst4 = new[]
            {
                "1.1.1.1",
                "2606:4700:4700::1111",
                "1.1.1.2",
                "2606:4700:4700::1001",
            };
            var ipv6Only = FastHttp.OrderAddressesInterleaved([IPAddress.Parse("2001:db8::1"), IPAddress.Parse("2001:db8::2")]);
            var ok = interleaved.Count == input.Length
                && first4.SequenceEqual(expectedFirst4)
                && ipv6Only.Select(a => a.ToString()).SequenceEqual(["2001:db8::1", "2001:db8::2"]);
            return (ok, $"first4=[{string.Join(',', first4)}]");
        });

        // 8. AU-08: HasReparsePointInStagingRootChain 对 %TEMP% 下普通暂存目录返回安全，拒绝暂存目录下重解析点
        RunCase("AU-08: UpdateService.HasReparsePointInStagingRootChain 接受 %TEMP% 普通子目录并拒绝子目录联接", () =>
        {
            var tempBase = Path.Combine(Path.GetTempPath(), $"shima-r2-au08-{Guid.NewGuid():N}");
            var targetDir = Path.Combine(tempBase, "real-target");
            var normalStaging = Path.Combine(tempBase, "staging-ok");
            var junctionStaging = Path.Combine(tempBase, "staging-junction");
            try
            {
                Directory.CreateDirectory(targetDir);
                Directory.CreateDirectory(normalStaging);

                var normalUnsafe = UpdateService.HasReparsePointInStagingRootChain(normalStaging);

                var junctionCreated = false;
                try
                {
                    Directory.CreateSymbolicLink(junctionStaging, targetDir);
                    junctionCreated = true;
                }
                catch
                {
                    // 无符号链接权限时用 mklink /J 创建目录联接（普通用户可用）
                    try
                    {
                        var psi = new System.Diagnostics.ProcessStartInfo
                        {
                            FileName = "cmd.exe",
                            Arguments = $"/c mklink /J \"{junctionStaging}\" \"{targetDir}\"",
                            CreateNoWindow = true,
                            UseShellExecute = false,
                        };
                        using var proc = System.Diagnostics.Process.Start(psi);
                        proc?.WaitForExit(3000);
                        junctionCreated = Directory.Exists(junctionStaging)
                            && File.GetAttributes(junctionStaging).HasFlag(FileAttributes.ReparsePoint);
                    }
                    catch { }
                }

                var junctionUnsafe = !junctionCreated || UpdateService.HasReparsePointInStagingRootChain(junctionStaging);
                var ok = !normalUnsafe && junctionCreated && junctionUnsafe;
                return (ok, $"normalUnsafe={normalUnsafe}, junctionCreated={junctionCreated}, junctionUnsafe={junctionUnsafe}");
            }
            finally
            {
                try { if (Directory.Exists(junctionStaging)) Directory.Delete(junctionStaging, false); } catch { }
                TryDeleteDir(tempBase);
            }
        });

        Console.WriteLine($"结果：{passed} 通过，{failed} 失败");
        return failed == 0;
    }

    private static (bool Ok, string Detail) RunSta(Func<(bool Ok, string Detail)> body)
    {
        (bool Ok, string Detail) result = (false, "STA thread did not run");
        Exception? captured = null;
        var thread = new Thread(() =>
        {
            try { result = body(); }
            catch (Exception ex) { captured = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = true;
        thread.Start();
        thread.Join();
        if (captured is not null) throw captured;
        return result;
    }

    private static void PumpDispatcher(Dispatcher dispatcher)
    {
        var frame = new DispatcherFrame();
        dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => frame.Continue = false));
        Dispatcher.PushFrame(frame);
    }

    private static byte[] CreateTinyPng()
    {
        // 合法 1x1 RGB PNG
        return Convert.FromBase64String(
            "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAIAAACQd1PeAAAADElEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");
    }

    private static string CreateTempDir(string prefix)
    {
        var path = Path.Combine(Path.GetTempPath(), $"{prefix}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        return path;
    }

    private static void TryDeleteDir(string path)
    {
        try
        {
            if (Directory.Exists(path))
                Directory.Delete(path, recursive: true);
        }
        catch { }
    }
}
