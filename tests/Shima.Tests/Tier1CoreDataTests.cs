using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using Shima;
using Shima.Core;

namespace Shima.Tests;

/// <summary>
/// Tier-1 Core/Data 审计修复回归测试（V-05 / V-06 / V-07 + #89 P2-6 / V-08 / V-09 / V-21 + Seam-3）。
/// </summary>
public sealed class Tier1CoreDataTests(Xunit.Abstractions.ITestOutputHelper output)
{
    [Xunit.Fact]
    public void AllChecksPass() => ShimaTestHarness.RunSuite(nameof(Tier1CoreDataTests), () => Run(), output);

    private static readonly Guid PlanA = new("11111111-1111-1111-1111-111111111111");
    private static readonly Guid PlanB = new("22222222-2222-2222-2222-222222222222");

    public static bool Run()
    {
        Console.WriteLine("=== Tier-1 Core/Data 审计修复自检（V-05/V-06/V-07/V-08/V-09/V-21）===");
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

        // 1. V-05: ShelfStore.LoadAsync 后台读取解密 + UI Dispatcher 安全合并保留加载前条目与图片
        RunCase("V-05: ShelfStore.LoadAsync 后台读盘解密、UI Dispatcher 零跨线程修改并保留合并加载前新增条目", () =>
        {
            var dir = CreateTempDir("v05-shelf");
            try
            {
                var diskFile = Path.Combine(dir, "disk-file.txt");
                var preLoadFile = Path.Combine(dir, "preload-file.txt");
                File.WriteAllText(diskFile, "disk", Encoding.UTF8);
                File.WriteAllText(preLoadFile, "preload", Encoding.UTF8);

                var now = new DateTime(2026, 12, 24, 10, 0, 0, DateTimeKind.Utc);
                using (var seed = new ShelfStore(dir, () => now))
                {
                    seed.AddText("disk-2");
                    seed.AddText("disk-1");
                    seed.AddFiles([diskFile]);
                    seed.Flush();
                }

                var originalBytes = File.ReadAllBytes(Path.Combine(dir, "shelf.json"));

                return RunSta(() =>
                {
                    var uiThreadId = Environment.CurrentManagedThreadId;
                    var uiDispatcher = Dispatcher.CurrentDispatcher;
                    var readStarted = new ManualResetEventSlim(false);
                    var allowRead = new ManualResetEventSlim(false);
                    var diskReadThreadId = -1;
                    var offThreadCollectionEvents = 0;
                    var collectionEventsCount = 0;

                    using var store = new ShelfStore(dir, () => now);
                    store.BeforeDiskReadHookForTest = () =>
                    {
                        diskReadThreadId = Environment.CurrentManagedThreadId;
                        readStarted.Set();
                        allowRead.Wait(TimeSpan.FromSeconds(5));
                    };

                    void OnCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
                    {
                        Interlocked.Increment(ref collectionEventsCount);
                        if (!uiDispatcher.CheckAccess())
                            Interlocked.Increment(ref offThreadCollectionEvents);
                    }

                    store.Clipboard.CollectionChanged += OnCollectionChanged;
                    store.Files.CollectionChanged += OnCollectionChanged;

                    var loadTask = store.LoadAsync(uiDispatcher);
                    if (!readStarted.Wait(TimeSpan.FromSeconds(5)))
                        return (false, "后台读取阶段未在超时内启动");

                    if (diskReadThreadId == uiThreadId)
                        return (false, "Phase 1 磁盘读取/解密应在后台线程运行，而不是 UI 线程");

                    // 模拟初始加载尚未完成时用户已复制文本、重复条目、截图并拖入文件
                    store.AddText("pre-load-text");
                    store.AddText("disk-1");
                    var img = CreateSolidBitmap(8, 8, 20, 120, 220, 255);
                    store.AddImage(img);
                    store.AddFiles([preLoadFile]);

                    // 超过防抖时间 300ms：异步加载进行中绝不能用仅含增量的快照提前覆写磁盘历史
                    Thread.Sleep(380);
                    var diskUntouchedWhileLoading = originalBytes.SequenceEqual(File.ReadAllBytes(store.DataPath));

                    // 放行后台读取并泵送 Dispatcher 直到 LoadAsync 完成
                    allowRead.Set();
                    var sw = Stopwatch.StartNew();
                    while (!loadTask.IsCompleted && sw.ElapsedMilliseconds < 5000)
                    {
                        PumpDispatcher(uiDispatcher);
                        Thread.Sleep(10);
                    }
                    PumpDispatcher(uiDispatcher);

                    if (!loadTask.IsCompleted || !loadTask.GetAwaiter().GetResult())
                        return (false, $"LoadAsync 未成功完成: completed={loadTask.IsCompleted}");

                    var clipKindsAndText = store.Clipboard
                        .Select(e => e.Kind == ShelfKind.Image ? "IMAGE" : e.Text)
                        .ToArray();
                    var filesOrder = store.Files.Select(e => e.Text).ToArray();

                    // 重开验证合并后的结果已完整落盘（图片不落盘，其余三条文本与两个文件均在）
                    using var reopened = new ShelfStore(dir, () => now);
                    reopened.Load();
                    var diskClipTexts = reopened.Clipboard.Select(e => e.Text).ToArray();
                    var diskFiles = reopened.Files.Select(e => e.Text).ToArray();

                    var ok = diskUntouchedWhileLoading
                        && offThreadCollectionEvents == 0
                        && collectionEventsCount > 0
                        && clipKindsAndText.SequenceEqual(["IMAGE", "disk-1", "pre-load-text", "disk-2"])
                        && filesOrder.SequenceEqual([preLoadFile, diskFile])
                        && diskClipTexts.SequenceEqual(["disk-1", "pre-load-text", "disk-2"])
                        && diskFiles.SequenceEqual([preLoadFile, diskFile]);

                    return (ok,
                        $"untouched={diskUntouchedWhileLoading}, offThread={offThreadCollectionEvents}, clip=[{string.Join(',', clipKindsAndText)}], files=[{string.Join(',', filesOrder.Select(Path.GetFileName))}], diskClip=[{string.Join(',', diskClipTexts)}]");
                });
            }
            finally
            {
                TryDeleteDir(dir);
            }
        });

        // 2. V-06: PerformCleanRelaunch 状态先落盘再释放单实例锁 + Process.Start 异常时完整回滚不卡死
        RunCase("V-06: ExecuteRelaunchPlan 落盘先于释锁再拉新进程，Process.Start 抛错/空返回时完整回滚且可重试", () =>
        {
            // (a) 正常顺序校验：flush -> release -> start -> success
            var steps = new List<string>();
            var initiated = 0;
            var isExiting = false;
            var okNormal = App.ExecuteRelaunchPlan(
                ref initiated,
                validateTarget: () => { steps.Add("validate"); return true; },
                setExiting: v => { isExiting = v; steps.Add($"exiting:{v}"); },
                flushState: () => steps.Add("flush"),
                releaseSingleInstance: () => { steps.Add("release"); return true; },
                startChildProcess: () => { steps.Add("start"); return true; },
                reacquireSingleInstance: () => steps.Add("reacquire"),
                onRollback: () => steps.Add("rollback"),
                onSuccess: () => steps.Add("success"));

            var normalOrderOk = okNormal
                && isExiting
                && initiated == 1
                && steps.SequenceEqual(["validate", "exiting:True", "flush", "release", "start", "success"]);

            // (b) Process.Start 抛出异常：必须恢复 _isExiting=false、重获单实例锁、重置 _relaunchInitiated=0，且允许再次重试成功
            var failSteps = new List<string>();
            var failInitiated = 0;
            var failExiting = false;
            Exception? capturedErr = null;
            var okThrow = App.ExecuteRelaunchPlan(
                ref failInitiated,
                validateTarget: () => true,
                setExiting: v => { failExiting = v; failSteps.Add($"exiting:{v}"); },
                flushState: () => failSteps.Add("flush"),
                releaseSingleInstance: () => { failSteps.Add("release"); return true; },
                startChildProcess: () => throw new Win32Exception("access denied"),
                reacquireSingleInstance: () => failSteps.Add("reacquire"),
                onRollback: () => failSteps.Add("rollback"),
                onSuccess: () => failSteps.Add("success"),
                onError: ex => capturedErr = ex);

            var rollbackThrowOk = !okThrow
                && !failExiting
                && failInitiated == 0
                && capturedErr is Win32Exception
                && failSteps.SequenceEqual(["exiting:True", "flush", "release", "exiting:False", "rollback", "reacquire"]);

            // 重试不再卡死
            var retryOk = App.ExecuteRelaunchPlan(
                ref failInitiated,
                validateTarget: () => true,
                setExiting: v => failExiting = v,
                flushState: () => { },
                releaseSingleInstance: () => true,
                startChildProcess: () => true,
                reacquireSingleInstance: () => { });

            // (c) Process.Start 返回 null（false）与无效 exePath：同样完整回滚且重置标志
            var nullInitiated = 0;
            var nullExiting = false;
            var nullReacquired = false;
            var okNull = App.ExecuteRelaunchPlan(
                ref nullInitiated,
                validateTarget: () => true,
                setExiting: v => nullExiting = v,
                flushState: () => { },
                releaseSingleInstance: () => true,
                startChildProcess: () => false,
                reacquireSingleInstance: () => nullReacquired = true);

            var invalidInitiated = 0;
            var invalidExiting = false;
            var invalidReleased = false;
            var okInvalid = App.ExecuteRelaunchPlan(
                ref invalidInitiated,
                validateTarget: () => false,
                setExiting: v => invalidExiting = v,
                flushState: () => { },
                releaseSingleInstance: () => { invalidReleased = true; return true; },
                startChildProcess: () => true,
                reacquireSingleInstance: () => { });

            var ok = normalOrderOk && rollbackThrowOk && retryOk
                && !okNull && !nullExiting && nullInitiated == 0 && nullReacquired
                && !okInvalid && !invalidExiting && invalidInitiated == 0 && !invalidReleased;

            return (ok,
                $"normal={normalOrderOk}, throwRollback={rollbackThrowOk}, retry={retryOk}, nullRollback={!okNull && !nullExiting && nullReacquired}, invalid={!okInvalid && invalidInitiated == 0}");
        });

        // 3. V-07 + #89 P2-6: PowerSaverService 空方案守卫 + 异步通知 + 退出期 InvokePersistPowerSaverState 无 AB-BA 死锁
        RunCase("V-07 + #89 P2-6: PowerSaverService 空 schemeId 不误置挂起、OS/WinRT 回调异步派发且退出取消无死锁", () =>
        {
            // (a) _schemeId == null 时 Refresh() 绝不能误判计划变更并置 ManualRestorePending = true
            var backendNull = new StubPowerSaverBackend { SchemeId = PlanA, DcThreshold = 100 };
            using (var svcNull = new PowerSaverService(backendNull, _ => false) { PersistState = _ => true })
            {
                svcNull.SeedPersistenceState(savedDcThreshold: 20, enabledByShima: true, appliedThreshold: 100, schemeId: null);
                svcNull.Refresh();
                if (svcNull.ManualRestorePending || !svcNull.EnabledByShima)
                    return (false, $"_schemeId==null 被误判为计划切换: pending={svcNull.ManualRestorePending} owned={svcNull.EnabledByShima}");
            }

            // (b) 已知 schemeId=PlanA：遇到瞬态 observed.SchemeId==null 不误置；真正切到 PlanB 时才置 ManualRestorePending=true
            var backendReal = new StubPowerSaverBackend { SchemeId = null, DcThreshold = 100 };
            using (var svcReal = new PowerSaverService(backendReal, _ => false) { PersistState = _ => true })
            {
                svcReal.SeedPersistenceState(savedDcThreshold: 20, enabledByShima: true, appliedThreshold: 100, schemeId: PlanA);
                svcReal.Refresh();
                if (svcReal.ManualRestorePending)
                    return (false, "observed.SchemeId==null 不应误置 ManualRestorePending");

                backendReal.SchemeId = PlanB;
                svcReal.Refresh();
                if (!svcReal.ManualRestorePending)
                    return (false, "真实切换至 PlanB 时应置 ManualRestorePending=true");
            }

            // (c) OnPowerModeChanged 与 OnWinRtEnergySaverChanged 必须走异步线程池派发，不能在回调线程同步阻塞
            var pmCallerThread = Environment.CurrentManagedThreadId;
            var pmCallbackThread = -1;
            var pmRelease = new ManualResetEventSlim(false);
            var pmFired = new ManualResetEventSlim(false);
            bool pmAsyncOk;
            using (PowerSaverService.SimulateWin32PowerModeChangedForTest(() =>
            {
                pmCallbackThread = Environment.CurrentManagedThreadId;
                pmRelease.Wait(TimeSpan.FromSeconds(3));
                pmFired.Set();
            }, PowerModes.StatusChange))
            {
                // 若为同步调用则此处会阻塞超时；能立即走到这里再放行即严格证明非阻塞异步派发
                pmRelease.Set();
                pmAsyncOk = pmFired.Wait(TimeSpan.FromSeconds(3)) && pmCallbackThread != pmCallerThread;
            }

            // PowerModes.Suspend 不触发回调
            var suspendFired = new ManualResetEventSlim(false);
            bool suspendIgnored;
            using (PowerSaverService.SimulateWin32PowerModeChangedForTest(() => suspendFired.Set(), PowerModes.Suspend))
            {
                suspendIgnored = !suspendFired.Wait(80);
            }

            var winRtCallerThread = Environment.CurrentManagedThreadId;
            var winRtCallbackThread = -1;
            var winRtRelease = new ManualResetEventSlim(false);
            var winRtFired = new ManualResetEventSlim(false);
            bool winRtAsyncOk;
            using (PowerSaverService.SimulateWin32WinRtEnergySaverChangedForTest(() =>
            {
                winRtCallbackThread = Environment.CurrentManagedThreadId;
                winRtRelease.Wait(TimeSpan.FromSeconds(3));
                winRtFired.Set();
            }))
            {
                winRtRelease.Set();
                winRtAsyncOk = winRtFired.Wait(TimeSpan.FromSeconds(3)) && winRtCallbackThread != winRtCallerThread;
            }

            // (d) 模拟退出时 UI 线程未泵送消息（正处于 OnExit），后台线程在 InvokePersistPowerSaverState 等待被 _shutdownCts.Cancel() 立即解除，零死锁
            var deadlockFree = false;
            var staReady = new ManualResetEventSlim(false);
            var releaseSta = new ManualResetEventSlim(false);
            Dispatcher? blockedDispatcher = null;
            var sta = new Thread(() =>
            {
                blockedDispatcher = Dispatcher.CurrentDispatcher;
                staReady.Set();
                // 故意不泵送 Dispatcher，模拟 UI 线程阻塞在 OnExit -> _power.Dispose()
                releaseSta.Wait(TimeSpan.FromSeconds(5));
            });
            sta.SetApartmentState(ApartmentState.STA);
            sta.Start();
            try
            {
                if (!staReady.Wait(TimeSpan.FromSeconds(3)) || blockedDispatcher is null)
                    return (false, "无法准备模拟退出的 STA Dispatcher");

                using var shutdownCts = new CancellationTokenSource();
                var exiting = false;
                var persistCalled = 0;
                var bgTask = Task.Run(() => App.InvokePersistPowerSaverState(
                    blockedDispatcher,
                    shutdownCts.Token,
                    () => Volatile.Read(ref exiting),
                    () => { Interlocked.Increment(ref persistCalled); return true; }));

                Thread.Sleep(50);
                Volatile.Write(ref exiting, true);
                shutdownCts.Cancel();

                deadlockFree = bgTask.Wait(TimeSpan.FromSeconds(2)) && !bgTask.Result && persistCalled == 0;
            }
            finally
            {
                releaseSta.Set();
                sta.Join(TimeSpan.FromSeconds(3));
            }

            var ok = pmAsyncOk && suspendIgnored && winRtAsyncOk && deadlockFree;
            return (ok, $"pmAsync={pmAsyncOk}, suspendIgnored={suspendIgnored}, winRtAsync={winRtAsyncOk}, deadlockFree={deadlockFree}");
        });

        // 4. V-08: UpdateService.IsPathInsideUpdateTempDir 拒绝嵌套子目录与根目录/祖先重解析点，DownloadAndApplyUpdateAsync 拒写重解析点暂存目录
        RunCase("V-08: IsPathInsideUpdateTempDir 拒绝嵌套子目录与根目录/祖先联接点，下载阶段拒写重解析点暂存目录", () =>
        {
            var dir = CreateTempDir("v08-upd");
            var outsideDir = CreateTempDir("v08-outside");
            var rootJunction = Path.Combine(dir, "junction-root");
            var ancestorJunction = Path.Combine(dir, "ancestor-link");
            try
            {
                var stageDir = Path.Combine(dir, "ShimaUpdate");
                var subDir = Path.Combine(stageDir, "sub");
                Directory.CreateDirectory(subDir);

                var directFile = Path.Combine(stageDir, "Shima-2.0.0.exe");
                var nestedFile = Path.Combine(subDir, "Shima-2.0.0.exe");
                File.WriteAllText(directFile, "ok", Encoding.UTF8);
                File.WriteAllText(nestedFile, "nested", Encoding.UTF8);

                var directOk = UpdateService.IsPathInsideUpdateTempDir(directFile, stageDir);
                var nestedRejected = !UpdateService.IsPathInsideUpdateTempDir(nestedFile, stageDir);
                var trailingSepRejected = !UpdateService.IsPathInsideUpdateTempDir(directFile + Path.DirectorySeparatorChar, stageDir);

                // (a) 暂存根目录本身是 NTFS 联接点
                CreateJunction(rootJunction, outsideDir);
                var outsideFile = Path.Combine(outsideDir, "victim.exe");
                File.WriteAllText(outsideFile, "victim", Encoding.UTF8);
                var viaRootJunction = Path.Combine(rootJunction, "victim.exe");
                var rootJunctionRejected = UpdateService.HasReparsePointInStagingRootChain(rootJunction)
                    && !UpdateService.IsPathInsideUpdateTempDir(viaRootJunction, rootJunction)
                    && !UpdateService.TryCleanupStagedFile(viaRootJunction, rootJunction)
                    && File.Exists(outsideFile);

                // (b) 暂存根目录的祖先是 NTFS 联接点（%TEMP%\...\ancestor-link\ShimaUpdate）
                CreateJunction(ancestorJunction, outsideDir);
                var childUnderAncestor = Path.Combine(ancestorJunction, "ShimaUpdate");
                Directory.CreateDirectory(Path.Combine(outsideDir, "ShimaUpdate"));
                var nestedVictim = Path.Combine(childUnderAncestor, "nested-victim.exe");
                File.WriteAllText(Path.Combine(outsideDir, "ShimaUpdate", "nested-victim.exe"), "victim2", Encoding.UTF8);
                var ancestorJunctionRejected = UpdateService.HasReparsePointInStagingRootChain(childUnderAncestor)
                    && !UpdateService.IsPathInsideUpdateTempDir(nestedVictim, childUnderAncestor);

                // (c) DownloadAndApplyUpdateAsync 面对重解析点暂存目录直接报错 unsafe_staging_dir 且零写入
                var appDir = Path.Combine(dir, "app");
                Directory.CreateDirectory(appDir);
                var targetExe = Path.Combine(appDir, "Shima.exe");
                File.WriteAllBytes(targetExe, BuildSyntheticPe(1));

                var newPayload = BuildSyntheticPe(2);
                var newSha = Convert.ToHexString(SHA256.HashData(newPayload)).ToLowerInvariant();
                var (pubKey, sign) = CreateTestEd25519Signer();
                var manifestJson = $$"""
                {
                  "version": "2.0.0",
                  "tag": "v2.0.0",
                  "exeSha256": "{{newSha}}",
                  "exeSize": {{newPayload.Length}},
                  "urls": ["https://github.com/Miruku-H/Shima/releases/download/v2.0.0/Shima.exe"]
                }
                """;
                var manifestBytes = Encoding.UTF8.GetBytes(manifestJson);
                var manifestSig = sign(manifestBytes);

                using var handler = new StubHttpHandler(req =>
                {
                    var u = req.RequestUri!.AbsoluteUri;
                    if (u == UpdateService.PrimaryManifestUrl)
                        return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(manifestBytes) };
                    if (u == UpdateService.PrimaryManifestUrl + ".sig")
                        return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(manifestSig) };
                    return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(newPayload) };
                });

                var beforeCount = Directory.GetFiles(outsideDir).Length;
                UpdateService.ManifestPublicKeyOverrideForTest = pubKey;
                bool downloadBlocked;
                try
                {
                    var cfg = new AppConfig { PersistencePathOverride = Path.Combine(dir, "cfg.json") };
                    using var svc = new UpdateService(
                        cfg,
                        () => { },
                        currentVersionOverride: "1.6.0",
                        clockUtc: () => DateTimeOffset.UtcNow,
                        customHandler: handler,
                        targetExeOverride: targetExe,
                        stagingRootOverride: rootJunction,
                        launchHelperOverride: (_, _) => true);

                    var checkSnap = svc.CheckForUpdatesAsync(force: true).GetAwaiter().GetResult();
                    var dlSnap = svc.DownloadAndApplyUpdateAsync().GetAwaiter().GetResult();
                    cfg.Flush();
                    downloadBlocked = checkSnap.Status == UpdateStatus.Available
                        && dlSnap.Status == UpdateStatus.Error
                        && dlSnap.ErrorCode == "unsafe_staging_dir"
                        && Directory.GetFiles(outsideDir).Length == beforeCount;
                }
                finally
                {
                    UpdateService.ManifestPublicKeyOverrideForTest = null;
                }

                var ok = directOk && nestedRejected && trailingSepRejected
                    && rootJunctionRejected && ancestorJunctionRejected && downloadBlocked;
                return (ok,
                    $"direct={directOk}, nestedRej={nestedRejected}, trailRej={trailingSepRejected}, rootJunc={rootJunctionRejected}, ancJunc={ancestorJunctionRejected}, dlBlocked={downloadBlocked}");
            }
            finally
            {
                TryDeleteJunction(rootJunction);
                TryDeleteJunction(ancestorJunction);
                TryDeleteDir(dir);
                TryDeleteDir(outsideDir);
            }
        });

        // 5. V-09: ConfirmUpdateStartup 不依赖 ContentRendered，后台初始化完成即确认且幂等
        RunCase("V-09: UpdateStartup 在无 ContentRendered 时随 fullInitMs 立即确认，且重复调用幂等安全", () =>
        {
            var tokenId = Guid.NewGuid();
            var args = new[] { "--autostart", "--update-ready", tokenId.ToString("N") };
            var eventName = $@"Local\Shima.UpdateReady.{tokenId:N}";

            var confirmedFlag = 0;
            bool signaledWithoutContentRendered;
            bool blockedBeforeFullInit;
            bool blockedWhenExiting;
            bool secondAppCallIdempotent;
            bool secondDirectCallIdempotentAfterClose;
            bool unknownTokenStillRejected;

            using (var ready = new EventWaitHandle(false, EventResetMode.ManualReset, eventName, out var created))
            {
                if (!created)
                    return (false, "无法创建测试命名事件");

                // 尚未完成后台初始化时不得提前确认
                blockedBeforeFullInit = !App.TryConfirmUpdateStartupCore(args, fullInitMs: null, isExiting: false, ref confirmedFlag)
                    && !ready.WaitOne(0)
                    && confirmedFlag == 0;

                // 正在退出时不得确认
                blockedWhenExiting = !App.TryConfirmUpdateStartupCore(args, fullInitMs: 120, isExiting: true, ref confirmedFlag)
                    && !ready.WaitOne(0)
                    && confirmedFlag == 0;

                // 锁屏/息屏自启场景：无 ContentRendered（_firstFrameMs == null），仅凭 fullInitMs 完成即立即触发事件
                signaledWithoutContentRendered = App.TryConfirmUpdateStartupCore(args, fullInitMs: 185, isExiting: false, ref confirmedFlag)
                    && ready.WaitOne(0)
                    && confirmedFlag == 1;

                // 二次调用保持幂等
                secondAppCallIdempotent = App.TryConfirmUpdateStartupCore(args, fullInitMs: 185, isExiting: false, ref confirmedFlag);
            }

            // 更新助手退出并关闭事件句柄后，同令牌重复确认仍幂等返回 true；未知令牌仍严格返回 false
            secondDirectCallIdempotentAfterClose = UpdateService.ConfirmUpdateStartup(args);
            unknownTokenStillRejected = !UpdateService.ConfirmUpdateStartup(["--update-ready", Guid.NewGuid().ToString("N")]);

            var ok = blockedBeforeFullInit && blockedWhenExiting && signaledWithoutContentRendered
                && secondAppCallIdempotent && secondDirectCallIdempotentAfterClose && unknownTokenStillRejected;
            return (ok,
                $"beforeInit={blockedBeforeFullInit}, exiting={blockedWhenExiting}, signaled={signaledWithoutContentRendered}, appIdemp={secondAppCallIdempotent}, directIdemp={secondDirectCallIdempotentAfterClose}, unknownRej={unknownTokenStillRejected}");
        });

        // 6. V-21 + Seam-3: ResetSection(Modules) 仅重置功能开关；ResetSection(General) 保留关于页更新配置；ResetAll 恢复全部
        RunCase("V-21 + Seam-3: ResetSection(Modules) 保留 AGY/留存/工具栏，ResetSection(General) 保留更新设置，ResetAll 恢复全部", () =>
        {
            var cfg = new AppConfig
            {
                HasSeenWelcome = true,
                Language = UiLanguage.Zh,
                SurfaceTheme = SurfaceThemeMode.Light,
                DotMode = true,
                HoverAutoExpand = true,
                MonitorTarget = MonitorTargetMode.Specific,
                TargetMonitorDeviceName = @"\\.\DISPLAY2",
                IslandScale = IslandScalePreset.Large,
                FullscreenBehavior = FullscreenBehavior.GamesOnly,
                AutoCheckUpdates = false,
                SkippedVersion = "2.0.0",
                MediaEnabled = false,
                AirPodsEnabled = false,
                ShelfEnabled = false,
                WeatherEnabled = true,
                Latitude = 39.9,
                Longitude = 116.4,
                WeatherRegion = "北京市",
                ClipboardRetention = ClipboardRetentionMode.Custom,
                ClipboardCustomRetentionMinutes = 90,
                FilesRetention = FilesRetentionMode.ClearOnExit,
                FilesCustomRetentionMinutes = 120,
                ExpandHotkey = "Ctrl+Alt+F1",
            };
            cfg.Providers["power"] = false;
            cfg.Providers["volume"] = false;
            cfg.SetAgyAccountAlias("acct-key-1", "主号");
            cfg.HideAgyAccount("acct-key-2");
            cfg.SetToolbarOrder(["plugins", "clock", "media"]);
            cfg.SetToolbarItemVisible("plugins", true);
            cfg.SetToolbarItemVisible("power", false);

            // (a) ResetSection(Modules): 仅重置模块开关，绝不擦除 AGY 别名/隐藏、留存、工具栏布局（尤其不把 plugins 重新隐藏）与天气位置/快捷键
            cfg.ResetSection(SettingsSection.Modules);
            var modulesTogglesReset = cfg.MediaEnabled && cfg.AirPodsEnabled && cfg.ShelfEnabled
                && !cfg.WeatherEnabled && cfg.Providers.Count == 0;
            var modulesPreserved = cfg.TryGetAgyAccountAlias("acct-key-1", out var alias) && alias == "主号"
                && cfg.HiddenAgyAccountCount == 1 && cfg.IsAgyAccountHidden("acct-key-2")
                && cfg.ClipboardRetention == ClipboardRetentionMode.Custom
                && cfg.ClipboardCustomRetentionMinutes == 90
                && cfg.FilesRetention == FilesRetentionMode.ClearOnExit
                && cfg.FilesCustomRetentionMinutes == 120
                && cfg.ToolbarOrder.SequenceEqual(["plugins", "clock", "media"])
                && !cfg.IsToolbarItemHidden("plugins")
                && cfg.IsToolbarItemHidden("power")
                && cfg.Latitude == 39.9 && cfg.Longitude == 116.4 && cfg.WeatherRegion == "北京市"
                && cfg.ExpandHotkey == "Ctrl+Alt+F1";

            // (b) ResetSection(General): 重置通用页外观/行为，绝不擦除关于页 AutoCheckUpdates / SkippedVersion
            cfg.ResetSection(SettingsSection.General);
            var generalReset = cfg.Language == UiLanguage.En
                && cfg.SurfaceTheme == SurfaceThemeMode.Auto
                && !cfg.DotMode
                && !cfg.HoverAutoExpand
                && cfg.MonitorTarget == MonitorTargetMode.Primary
                && cfg.TargetMonitorDeviceName is null
                && cfg.IslandScale == IslandScalePreset.Standard
                && cfg.FullscreenBehavior == FullscreenBehavior.AutoHide
                && cfg.HasSeenWelcome;
            var aboutPreserved = !cfg.AutoCheckUpdates && cfg.SkippedVersion == "2.0.0";

            // (c) ResetAll(): 恢复全部用户配置（含留存/AGY/工具栏/更新设置），同时保留 HasSeenWelcome
            cfg.ResetAll();
            var resetAllOk = cfg.HasSeenWelcome
                && cfg.AutoCheckUpdates
                && cfg.SkippedVersion is null
                && cfg.ClipboardRetention == ClipboardRetentionMode.FiveHours
                && cfg.ClipboardCustomRetentionMinutes == AppConfig.DefaultCustomRetentionMinutes
                && cfg.FilesRetention == FilesRetentionMode.FiveHours
                && cfg.FilesCustomRetentionMinutes == AppConfig.DefaultCustomRetentionMinutes
                && !cfg.TryGetAgyAccountAlias("acct-key-1", out _)
                && cfg.HiddenAgyAccountCount == 0
                && cfg.ToolbarOrder.Count == 0
                && cfg.ToolbarHiddenItems.SequenceEqual(["plugins"])
                && cfg.Latitude is null && cfg.Longitude is null && cfg.WeatherRegion is null
                && cfg.ExpandHotkey is null;

            var ok = modulesTogglesReset && modulesPreserved && generalReset && aboutPreserved && resetAllOk;
            return (ok,
                $"modToggle={modulesTogglesReset}, modPreserve={modulesPreserved}, genReset={generalReset}, aboutPreserve={aboutPreserved}, resetAll={resetAllOk}");
        });

        Console.WriteLine($"  {passed} 项通过，{failed} 项失败");
        return failed == 0;
    }

    private sealed class StubPowerSaverBackend : IPowerSaverBackend
    {
        public Guid? SchemeId { get; set; } = PlanA;
        public uint? DcThreshold { get; set; } = 100;

        public PowerSaverHardwareSnapshot ReadSnapshot() => new(
            HasSystemPower: true,
            HasBattery: true,
            IsOnAcPower: false,
            BatteryPercent: 80,
            LegacyBatterySaverFlag: DcThreshold == 100,
            WinRtEnergySaverOn: DcThreshold == 100,
            SupportsWnfEnergySaver: false,
            WnfEnergySaverOn: false,
            DcThresholdPercent: DcThreshold,
            CanWriteDcThreshold: true,
            SchemeId: SchemeId);

        public bool TrySetWnfEnergySaver(bool enable, out int errorCode) { errorCode = 50; return false; }
        public void Subscribe(Action onChanged) { }
        public void Unsubscribe() { }
        public void Dispose() { }
    }

    private sealed class StubHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(responder(request));
        }
    }

    private static byte[] BuildSyntheticPe(int seed)
    {
        var b = new byte[4096];
        new Random(seed).NextBytes(b);
        b[0] = (byte)'M';
        b[1] = (byte)'Z';
        BitConverter.GetBytes(0x80).CopyTo(b, 0x3C);
        b[0x80] = (byte)'P';
        b[0x81] = (byte)'E';
        b[0x82] = 0;
        b[0x83] = 0;
        BitConverter.GetBytes(UpdateService.ExpectedPeMachine(UpdateService.CurrentArtifactRid)).CopyTo(b, 0x84);
        return b;
    }

    private static (byte[] PublicKey, Func<byte[], byte[]> Sign) CreateTestEd25519Signer()
    {
        // RFC 8032 测试向量私钥，供离线签名验证（纯单元测试夹具）
        var seed = Convert.FromHexString("9d61b19deffd5a60ba844af492ec2cc44449c5697b326919703bac031cae7f60");
        var h = SHA512.HashData(seed);
        h[0] &= 248;
        h[31] &= 127;
        h[31] |= 64;

        var p = (BigInteger.One << 255) - 19;
        var l = (BigInteger.One << 252) + BigInteger.Parse("27742317777372353535851937790883648493");
        var d = Mod(-121665 * ModInv(121666, p), p);
        var by = Mod(4 * ModInv(5, p), p);
        var bx = RecoverX(by, p, d);

        BigInteger Mod(BigInteger v, BigInteger m) { var r = v % m; return r < 0 ? r + m : r; }
        BigInteger ModInv(BigInteger v, BigInteger m) => BigInteger.ModPow(Mod(v, m), m - 2, m);
        BigInteger RecoverX(BigInteger y, BigInteger prime, BigInteger edD)
        {
            var x2 = Mod((y * y - 1) * ModInv(edD * y * y + 1, prime), prime);
            var x = BigInteger.ModPow(x2, (prime + 3) / 8, prime);
            if (Mod(x * x - x2, prime) != 0)
                x = Mod(x * BigInteger.ModPow(2, (prime - 1) / 4, prime), prime);
            if (!x.IsEven) x = prime - x;
            return x;
        }
        (BigInteger X, BigInteger Y) Add((BigInteger X, BigInteger Y) p1, (BigInteger X, BigInteger Y) p2)
        {
            var x1y2 = p1.X * p2.Y;
            var y1x2 = p1.Y * p2.X;
            var y1y2 = p1.Y * p2.Y;
            var x1x2 = p1.X * p2.X;
            var dxxyy = Mod(d * x1x2 * y1y2, p);
            var x3 = Mod((x1y2 + y1x2) * ModInv(1 + dxxyy, p), p);
            var y3 = Mod((y1y2 + x1x2) * ModInv(1 - dxxyy, p), p);
            return (x3, y3);
        }
        (BigInteger X, BigInteger Y) ScalarMul((BigInteger X, BigInteger Y) pt, BigInteger k)
        {
            var q = (BigInteger.Zero, BigInteger.One);
            var cur = pt;
            var n = k;
            while (n > 0)
            {
                if (!n.IsEven) q = Add(q, cur);
                cur = Add(cur, cur);
                n >>= 1;
            }
            return q;
        }
        byte[] EncodePoint((BigInteger X, BigInteger Y) pt)
        {
            var bytes = pt.Y.ToByteArray(isUnsigned: true, isBigEndian: false);
            var res = new byte[32];
            Buffer.BlockCopy(bytes, 0, res, 0, Math.Min(bytes.Length, 32));
            if (!pt.X.IsEven) res[31] |= 0x80;
            return res;
        }
        BigInteger DecodeScalar(ReadOnlySpan<byte> bytes) => new(bytes, isUnsigned: true, isBigEndian: false);

        var a = DecodeScalar(h.AsSpan(0, 32));
        var pubKey = EncodePoint(ScalarMul((bx, by), a));
        var prefix = h.AsSpan(32, 32).ToArray();

        byte[] SignMessage(byte[] msg)
        {
            var rBuf = new byte[prefix.Length + msg.Length];
            Buffer.BlockCopy(prefix, 0, rBuf, 0, prefix.Length);
            Buffer.BlockCopy(msg, 0, rBuf, prefix.Length, msg.Length);
            var r = Mod(DecodeScalar(SHA512.HashData(rBuf)), l);
            var rEnc = EncodePoint(ScalarMul((bx, by), r));

            var kBuf = new byte[32 + 32 + msg.Length];
            Buffer.BlockCopy(rEnc, 0, kBuf, 0, 32);
            Buffer.BlockCopy(pubKey, 0, kBuf, 32, 32);
            Buffer.BlockCopy(msg, 0, kBuf, 64, msg.Length);
            var k = Mod(DecodeScalar(SHA512.HashData(kBuf)), l);
            var s = Mod(r + k * a, l);
            var sBytes = s.ToByteArray(isUnsigned: true, isBigEndian: false);

            var sig = new byte[64];
            Buffer.BlockCopy(rEnc, 0, sig, 0, 32);
            Buffer.BlockCopy(sBytes, 0, sig, 32, Math.Min(sBytes.Length, 32));
            return sig;
        }

        return (pubKey, SignMessage);
    }

    private static void CreateJunction(string linkPath, string targetDir)
    {
        using var cmd = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{linkPath}\" \"{targetDir}\"")
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        }) ?? throw new InvalidOperationException("无法启动 cmd.exe 创建测试联接点");
        cmd.WaitForExit();
        if (cmd.ExitCode != 0)
            throw new InvalidOperationException("创建测试联接点失败: " + cmd.StandardError.ReadToEnd());
    }

    private static void TryDeleteJunction(string linkPath)
    {
        try
        {
            if (Directory.Exists(linkPath))
                Directory.Delete(linkPath, recursive: false);
        }
        catch { }
    }

    private static BitmapSource CreateSolidBitmap(int w, int h, byte b, byte g, byte r, byte a)
    {
        var stride = w * 4;
        var pixels = new byte[stride * h];
        for (var i = 0; i < pixels.Length; i += 4)
        {
            pixels[i] = b;
            pixels[i + 1] = g;
            pixels[i + 2] = r;
            pixels[i + 3] = a;
        }
        var bmp = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, pixels, stride);
        bmp.Freeze();
        return bmp;
    }

    private static (bool Ok, string Detail) RunSta(Func<(bool Ok, string Detail)> body)
    {
        (bool Ok, string Detail) result = (false, "STA 未返回");
        Exception? captured = null;
        var sta = new Thread(() =>
        {
            try
            {
                if (Application.Current is null)
                {
                    var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                    app.Resources["IconFont"] = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");
                    app.Resources["UiFont"] = new FontFamily("Microsoft YaHei UI, Segoe UI");
                }
                result = body();
            }
            catch (Exception ex)
            {
                captured = ex;
            }
            finally
            {
                PumpDispatcher(Dispatcher.CurrentDispatcher);
            }
        });
        sta.SetApartmentState(ApartmentState.STA);
        sta.Start();
        if (!sta.Join(TimeSpan.FromSeconds(30)))
            return (false, "STA 线程超时");
        if (captured is not null)
            return (false, $"STA 异常 {captured.GetType().Name}: {captured.Message}");
        return result;
    }

    private static void PumpDispatcher(Dispatcher dispatcher)
    {
        var frame = new DispatcherFrame();
        dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => frame.Continue = false));
        Dispatcher.PushFrame(frame);
    }

    private static string CreateTempDir(string tag)
    {
        var dir = Path.Combine(Path.GetTempPath(), $"Shima_Tier1CoreData_{tag}_{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void TryDeleteDir(string dir)
    {
        try
        {
            if (Directory.Exists(dir))
                Directory.Delete(dir, recursive: true);
        }
        catch { }
    }
}
