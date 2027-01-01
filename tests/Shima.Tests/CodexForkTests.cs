using System.IO;
using System.Text.Json;
using Shima.Plugins;
using Shima.Rendering;
using Xunit;

namespace Shima.Tests;

public sealed class CodexForkTests
{
    [Fact]
    public void ForkedTasksWithInheritedMetadataKeepIndependentRowsAndClocks()
    {
        using var guard = new ShimaTestHarness.ConfigGuardScope(nameof(CodexForkTests));
        var folder = Directory.CreateTempSubdirectory("shima-forks-");
        try
        {
            using var reader = new CodexUsageReader(folder.FullName, isExternalCodexAlive: () => true);
            var now = DateTimeOffset.UtcNow;
            string Log(int i) => Path.Combine(folder.FullName, $"task-{i}.jsonl");
            static string Entry(string type, DateTimeOffset timestamp, object payload) =>
                JsonSerializer.Serialize(new { type, timestamp, payload });
            void Start(int i)
            {
                var at = now.AddSeconds(-50 + i * 10);
                File.WriteAllLines(Log(i),
                [
                    Entry("session_meta", at, new { id = "inherited-parent", source = i == 0 ? "cli" : "subagent" }),
                    Entry("turn_context", at, new { model = "gpt-6.3-astra", effort = "ultra" }),
                    Entry("event_msg", at, new { type = "task_started", started_at = at, turn_id = $"turn-{i}" }),
                    Entry("event_msg", at, new { type = "token_count", info = new {
                        model_context_window = 200000, last_token_usage = new { input_tokens = 10000 * (i + 1), output_tokens = 200, total_tokens = 10000 * (i + 1) + 200 } } })
                ]);
            }

            Start(0);
            var first = reader.RefreshNowForTest();
            Assert.Single(first.RunningTasks);
            for (var i = 1; i <= 3; i++) Start(i);
            var four = reader.RefreshNowForTest();
            Assert.Equal(4, four.Running.Count);
            Assert.Equal(4, four.RunningTasks.Count);
            File.AppendAllText(Log(2), Entry("event_msg", now, new { type = "task_complete", turn_id = "turn-2" }) + "\n");
            var three = reader.RefreshNowForTest();
            var live = reader.GetCurrentTelemetryWithLiveElapsed();

            ShimaTestHarness.RunSta(() =>
            {
                ShimaTestHarness.EnsureWpfApplication();
                var window = new IslandWindow();
                try
                {
                    void Display(CodexTelemetrySnapshot snapshot)
                    {
                        window.ApplyCodexTelemetryForTest(snapshot, isRunning: true);
                        window.OpenAgyTasksPopoverForTest(pinnedByClick: false, animate: false);
                        Assert.Equal(snapshot.Running.Count, window.AgyTasksPopoverRows.Children.Count);
                        var offsets = snapshot.RunningTasks.Select(task => window.GetAgyTaskRowTargetYForTest(
                            AgyContextPreviewCard.CodexTaskKeyPrefix + task.TaskKey)).ToArray();
                        Assert.All(offsets, y => Assert.True(double.IsFinite(y)));
                        Assert.Equal(snapshot.Running.Count, offsets.Distinct().Count());
                    }
                    Display(first);
                    Display(four);
                    Display(four with { RunningTasks = four.RunningTasks.Reverse().ToArray() });
                    Display(three);
                }
                finally { window.Close(); }
            });
            Assert.Equal(3, three.RunningTasks.Count);
            Assert.Equal(4, four.RunningTasks.Select(t => t.TaskKey).Distinct().Count());
            Assert.Equal(4, four.RunningTasks.Select(t => t.Context?.UsedTokens).Distinct().Count());
            Assert.DoesNotContain(three.RunningTasks, t => t.Context?.UsedTokens == 30200);
            foreach (var task in live.RunningTasks)
            {
                var original = Assert.Single(four.RunningTasks, row => row.TaskKey == task.TaskKey);
                Assert.Equal(original.Context?.UsedTokens, task.Context?.UsedTokens);
                Assert.InRange(task.Elapsed.TotalSeconds - original.Elapsed.TotalSeconds, 0, 8);
            }
        }
        finally { folder.Delete(recursive: true); }
    }
}
