using System;
using System.IO;
using System.Threading.Tasks;
using IslandX.Core;
using IslandX.Providers;

namespace WeatherProbe;

internal static class MediaSeekTests
{
    public static (int Passed, int Failed) Run()
    {
        Console.WriteLine("=== 媒体进度条定位与生命周期并发自检（MediaSessionProvider）===");

        var passed = 0;
        var failed = 0;

        void RunCase(string name, Action body)
        {
            try
            {
                body();
                passed++;
                Console.WriteLine($"  ✓ {name}");
            }
            catch (Exception ex)
            {
                failed++;
                Console.WriteLine($"  ✗ {name} —— {ex.Message}");
            }
        }

        static void Assert(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }

        RunCase("ComputeSeekPosition 覆盖边界值、负值/超界钳位与零时长", () =>
        {
            var dur = TimeSpan.FromSeconds(228); // 03:48

            Assert(MediaSessionProvider.ComputeSeekPosition(0.0, dur) == TimeSpan.Zero, "0.0 应为 0");
            Assert(MediaSessionProvider.ComputeSeekPosition(0.5, dur) == TimeSpan.FromSeconds(114), "0.5 应为 114s");
            Assert(MediaSessionProvider.ComputeSeekPosition(1.0, dur) == dur, "1.0 应为总时长");
            Assert(MediaSessionProvider.ComputeSeekPosition(-0.25, dur) == TimeSpan.Zero, "负比例应钳位到 0");
            Assert(MediaSessionProvider.ComputeSeekPosition(1.75, dur) == dur, ">1 比例应钳位到总时长");
            Assert(MediaSessionProvider.ComputeSeekPosition(double.NaN, dur) == TimeSpan.Zero, "NaN 应安全归零");
            Assert(MediaSessionProvider.ComputeSeekPosition(double.PositiveInfinity, dur) == dur, "+Inf 应钳位到总时长");
            Assert(MediaSessionProvider.ComputeSeekPosition(double.NegativeInfinity, dur) == TimeSpan.Zero, "-Inf 应钳位到 0");
            Assert(MediaSessionProvider.ComputeSeekPosition(0.5, TimeSpan.Zero) == TimeSpan.Zero, "零时长应返回 0");
            Assert(MediaSessionProvider.ComputeSeekPosition(0.5, TimeSpan.FromSeconds(-10)) == TimeSpan.Zero, "负时长应返回 0");
        });

        RunCase("FormatTrackTime 格式化 00:00 / 01:24 / 03:48 / 1:02:05 与负数钳位", () =>
        {
            Assert(MediaSessionProvider.FormatTrackTime(TimeSpan.Zero) == "00:00", $"got={MediaSessionProvider.FormatTrackTime(TimeSpan.Zero)}");
            Assert(MediaSessionProvider.FormatTrackTime(TimeSpan.FromSeconds(84)) == "01:24", $"got={MediaSessionProvider.FormatTrackTime(TimeSpan.FromSeconds(84))}");
            Assert(MediaSessionProvider.FormatTrackTime(TimeSpan.FromSeconds(228)) == "03:48", $"got={MediaSessionProvider.FormatTrackTime(TimeSpan.FromSeconds(228))}");
            Assert(MediaSessionProvider.FormatTrackTime(new TimeSpan(1, 2, 5)) == "1:02:05", $"got={MediaSessionProvider.FormatTrackTime(new TimeSpan(1, 2, 5))}");
            Assert(MediaSessionProvider.FormatTrackTime(TimeSpan.FromSeconds(-12)) == "00:00", $"got={MediaSessionProvider.FormatTrackTime(TimeSpan.FromSeconds(-12))}");
        });

        RunCase("时间轴插值：播放中平滑外推与时长钳位、暂停冻结、乐观跳转锚点防回弹", () =>
        {
            var t0 = new DateTime(2026, 12, 2, 10, 0, 0, DateTimeKind.Utc);
            var dur = TimeSpan.FromSeconds(240);

            // 1) 播放中：80s 基线 + 2.5s -> 82.5s
            var pPlaying = MediaSessionProvider.InterpolateTimelinePosition(
                timelineRaw: TimeSpan.FromSeconds(80),
                duration: dur,
                timelineUpdatedUtc: t0,
                isPlaying: true,
                lastReportedPosition: TimeSpan.FromSeconds(80),
                lastReportedAtUtc: t0,
                lastTimelineUpdatedUtc: t0,
                lastReportedTickMs: 10_000,
                wasPlaying: true,
                lastValidPosition: TimeSpan.FromSeconds(80),
                lastValidPositionTickMs: 10_000,
                optimisticSeekPosition: null,
                optimisticSeekTickMs: 0,
                optimisticSeekBaseRaw: null,
                optimisticSeekBaseUpdatedUtc: DateTime.MinValue,
                nowUtc: t0.AddSeconds(2.5),
                nowTick: 12_500);
            Assert(pPlaying == TimeSpan.FromSeconds(82.5), $"playing got={pPlaying}");

            // 2) 播放中超界钳位到 dur
            var pClamped = MediaSessionProvider.InterpolateTimelinePosition(
                timelineRaw: TimeSpan.FromSeconds(235),
                duration: dur,
                timelineUpdatedUtc: t0,
                isPlaying: true,
                lastReportedPosition: TimeSpan.FromSeconds(235),
                lastReportedAtUtc: t0,
                lastTimelineUpdatedUtc: t0,
                lastReportedTickMs: 10_000,
                wasPlaying: true,
                lastValidPosition: TimeSpan.FromSeconds(235),
                lastValidPositionTickMs: 10_000,
                optimisticSeekPosition: null,
                optimisticSeekTickMs: 0,
                optimisticSeekBaseRaw: null,
                optimisticSeekBaseUpdatedUtc: DateTime.MinValue,
                nowUtc: t0.AddSeconds(12),
                nowTick: 22_000);
            Assert(pClamped == dur, $"clamped got={pClamped}");

            // 3) 暂停态保持固定不外推
            var pPaused = MediaSessionProvider.InterpolateTimelinePosition(
                timelineRaw: TimeSpan.FromSeconds(82),
                duration: dur,
                timelineUpdatedUtc: t0,
                isPlaying: false,
                lastReportedPosition: TimeSpan.FromSeconds(82),
                lastReportedAtUtc: t0,
                lastTimelineUpdatedUtc: t0,
                lastReportedTickMs: 10_000,
                wasPlaying: false,
                lastValidPosition: TimeSpan.FromSeconds(82),
                lastValidPositionTickMs: 10_000,
                optimisticSeekPosition: null,
                optimisticSeekTickMs: 0,
                optimisticSeekBaseRaw: null,
                optimisticSeekBaseUpdatedUtc: DateTime.MinValue,
                nowUtc: t0.AddSeconds(30),
                nowTick: 40_000);
            Assert(pPaused == TimeSpan.FromSeconds(82), $"paused got={pPaused}");

            // 4) 乐观 seek 锚点：从 30s 跳到 90s，GSMTC 仍推旧值 30s 时不回弹
            var seekTick = 50_000L;
            var pOptPlaying = MediaSessionProvider.InterpolateTimelinePosition(
                timelineRaw: TimeSpan.FromSeconds(30),
                duration: dur,
                timelineUpdatedUtc: t0,
                isPlaying: true,
                lastReportedPosition: TimeSpan.FromSeconds(90),
                lastReportedAtUtc: t0,
                lastTimelineUpdatedUtc: t0,
                lastReportedTickMs: seekTick,
                wasPlaying: true,
                lastValidPosition: TimeSpan.FromSeconds(90),
                lastValidPositionTickMs: seekTick,
                optimisticSeekPosition: TimeSpan.FromSeconds(90),
                optimisticSeekTickMs: seekTick,
                optimisticSeekBaseRaw: TimeSpan.FromSeconds(30),
                optimisticSeekBaseUpdatedUtc: t0,
                nowUtc: t0.AddMilliseconds(400),
                nowTick: seekTick + 400);
            Assert(pOptPlaying == TimeSpan.FromSeconds(90.4), $"optimistic playing got={pOptPlaying}");

            var pOptPaused = MediaSessionProvider.InterpolateTimelinePosition(
                timelineRaw: TimeSpan.FromSeconds(30),
                duration: dur,
                timelineUpdatedUtc: t0,
                isPlaying: false,
                lastReportedPosition: TimeSpan.FromSeconds(90),
                lastReportedAtUtc: t0,
                lastTimelineUpdatedUtc: t0,
                lastReportedTickMs: seekTick,
                wasPlaying: false,
                lastValidPosition: TimeSpan.FromSeconds(90),
                lastValidPositionTickMs: seekTick,
                optimisticSeekPosition: TimeSpan.FromSeconds(90),
                optimisticSeekTickMs: seekTick,
                optimisticSeekBaseRaw: TimeSpan.FromSeconds(30),
                optimisticSeekBaseUpdatedUtc: t0,
                nowUtc: t0.AddMilliseconds(400),
                nowTick: seekTick + 400);
            Assert(pOptPaused == TimeSpan.FromSeconds(90), $"optimistic paused got={pOptPaused}");

            // 5) GSMTC 追上新时间轴或窗口到期时，退出乐观锚点
            var supersededByGsmtc = MediaSessionProvider.IsOptimisticSeekSuperseded(
                raw: TimeSpan.FromSeconds(90),
                timelineUpdatedUtc: t0.AddMilliseconds(500),
                optimisticTarget: TimeSpan.FromSeconds(90),
                optimisticTickMs: seekTick,
                baseRaw: TimeSpan.FromSeconds(30),
                baseUpdatedUtc: t0,
                nowTick: seekTick + 500);
            Assert(supersededByGsmtc, "GSMTC 上报新位置后应退出乐观锚点");

            var supersededByExpiry = MediaSessionProvider.IsOptimisticSeekSuperseded(
                raw: TimeSpan.FromSeconds(30),
                timelineUpdatedUtc: t0,
                optimisticTarget: TimeSpan.FromSeconds(90),
                optimisticTickMs: seekTick,
                baseRaw: TimeSpan.FromSeconds(30),
                baseUpdatedUtc: t0,
                nowTick: seekTick + 2000);
            Assert(supersededByExpiry, "超时窗口后应退出乐观锚点");
        });

        RunCase("无活跃会话时 GetTimelineSnapshot 返回空快照且 TrySeekAsync 安全返回 false", () =>
        {
            var tempDir = CreateTempDir("NoSession");
            try
            {
                var provider = new MediaSessionProvider(new RecentMediaStore(tempDir));
                var snap = provider.GetTimelineSnapshot();
                Assert(
                    snap.Position == TimeSpan.Zero
                    && snap.Duration == TimeSpan.Zero
                    && !snap.CanSeek
                    && !snap.IsPlaying,
                    $"snapshot={snap}");

                var seekPosOk = provider.TrySeekAsync(TimeSpan.FromSeconds(30)).GetAwaiter().GetResult();
                var seekNegOk = provider.TrySeekAsync(TimeSpan.FromSeconds(-5)).GetAwaiter().GetResult();
                Assert(!seekPosOk && !seekNegOk, $"seekPosOk={seekPosOk}, seekNegOk={seekNegOk}");

                provider.Stop();
                Assert(provider.IsDisposed, "Stop 后 IsDisposed 应为 true");
            }
            finally
            {
                CleanupTempDir(tempDir);
            }
        });

        RunCase("Stop 幂等且与 StartAsync 并发调用不抛异常、保持 IsDisposed == true", () =>
        {
            var tempDir = CreateTempDir("LifecycleRace");
            try
            {
                // 1) StartAsync 之前先 Stop，再重复 Stop 与调用 StartAsync / TrySeekAsync
                var p1 = new MediaSessionProvider(new RecentMediaStore(tempDir));
                p1.Stop();
                p1.Stop();
                Assert(p1.IsDisposed, "重复 Stop 后 IsDisposed 应为 true");

                p1.StartAsync().GetAwaiter().GetResult();
                Assert(p1.IsDisposed, "Stop 后再 StartAsync 仍应保持 IsDisposed == true");

                var snapAfterStop = p1.GetTimelineSnapshot();
                var seekAfterStop = p1.TrySeekAsync(TimeSpan.FromSeconds(10)).GetAwaiter().GetResult();
                Assert(!snapAfterStop.CanSeek && !seekAfterStop, "Stop 后不应可定位");

                // 2) StartAsync 与 Stop 并发竞态多轮压测
                for (var i = 0; i < 5; i++)
                {
                    var p2 = new MediaSessionProvider(new RecentMediaStore(tempDir));
                    var startTask = p2.StartAsync();
                    var stopTask = Task.Run(() => p2.Stop());
                    Task.WhenAll(startTask, stopTask).GetAwaiter().GetResult();
                    p2.Stop();
                    Assert(p2.IsDisposed, $"第 {i + 1} 轮并发 Stop 后 IsDisposed 应为 true");
                }
            }
            finally
            {
                CleanupTempDir(tempDir);
            }
        });

        Console.WriteLine($"  {passed} 项通过，{failed} 项失败");
        return (passed, failed);
    }

    private static string CreateTempDir(string tag)
    {
        var dir = Path.Combine(Path.GetTempPath(), $"islandx-mediaseek-{tag}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void CleanupTempDir(string dir)
    {
        try
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
        catch { }
    }
}
