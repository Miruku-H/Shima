using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Shima;
using Shima.Contracts;
using Shima.Core;
using Shima.Rendering;
using Shima.Settings;

namespace Shima.Tests;

/// <summary>
/// 升级后 60 秒「查看更新 / What's New」胶囊、设置页关于按钮与搜索、
/// 以及原生 WPF 2×4 更新亮点对比窗的全链路自检与 2× 真窗口截图导出器。
/// </summary>
public sealed class WhatsNewTests(Xunit.Abstractions.ITestOutputHelper output)
{
    [Xunit.Fact]
    public void AllChecksPass() => ShimaTestHarness.RunSuite(nameof(WhatsNewTests), () => Run(), output);

    // 与 .github/workflows/release.yml 中的 $spoilerCheck 逐字符对齐，独立复核零剧透
    private static readonly Regex ReleaseSpoilerRegex = new(
        @"(?:Rrhar'?il|\bAT\s*17\b|02:10\.105|Phigros|Alan\s+Walker|\bAW-2\b|花[譜谱]|(?<![A-Za-z])KAF(?![A-Za-z])|初音|(?<![A-Za-z])Miku(?![A-Za-z])|圣殿光棱|琉璃圣光|绯樱星轨|青瓷折光|V7-A|字母磁吸|R1\s*(?:重复)?回声|隐藏彩蛋|单曲彩蛋)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    public static bool Run()
    {
        Console.WriteLine("=== 升级后「查看更新」60s 胶囊 / 关于入口 / 2×4 原生对比窗自检（WhatsNewTests）===");
        var pass = 0;
        var fail = 0;

        void Check(string name, bool ok, string detail = "")
        {
            if (ok)
            {
                pass++;
                Console.WriteLine($"  ✓ {name}");
            }
            else
            {
                fail++;
                Console.WriteLine($"  ✗ {name} —— {detail}");
            }
        }

        // ---- 1. 升级专属门控（App.ShouldShowPostUpgradeWhatsNew）----
        {
            var freshDownload = App.ShouldShowPostUpgradeWhatsNew(
                isReadOnly: false, isRecoveredLaunch: false, hasSeenWelcome: false,
                lastLaunchedVersion: null, currentAppVersion: "2.0.1", justUpdatedLaunch: false);
            var freshDownloadEvenWithOldVer = App.ShouldShowPostUpgradeWhatsNew(
                isReadOnly: false, isRecoveredLaunch: false, hasSeenWelcome: false,
                lastLaunchedVersion: "2.0.0", currentAppVersion: "2.0.1", justUpdatedLaunch: false);
            var upgradeByVersion = App.ShouldShowPostUpgradeWhatsNew(
                isReadOnly: false, isRecoveredLaunch: false, hasSeenWelcome: true,
                lastLaunchedVersion: "2.0.0", currentAppVersion: "2.0.1", justUpdatedLaunch: false);
            var upgradeByJustUpdated = App.ShouldShowPostUpgradeWhatsNew(
                isReadOnly: false, isRecoveredLaunch: false, hasSeenWelcome: false,
                lastLaunchedVersion: null, currentAppVersion: "2.0.1", justUpdatedLaunch: true);
            var upgradeByJustUpdatedSameVer = App.ShouldShowPostUpgradeWhatsNew(
                isReadOnly: false, isRecoveredLaunch: false, hasSeenWelcome: true,
                lastLaunchedVersion: "2.0.1", currentAppVersion: "2.0.1", justUpdatedLaunch: true);
            var legacyUpgrade = App.ShouldShowPostUpgradeWhatsNew(
                isReadOnly: false, isRecoveredLaunch: false, hasSeenWelcome: true,
                lastLaunchedVersion: null, currentAppVersion: "2.0.1", justUpdatedLaunch: false);
            var sameVersion = App.ShouldShowPostUpgradeWhatsNew(
                isReadOnly: false, isRecoveredLaunch: false, hasSeenWelcome: true,
                lastLaunchedVersion: "2.0.1", currentAppVersion: "2.0.1", justUpdatedLaunch: false);
            var downgradeVersion = App.ShouldShowPostUpgradeWhatsNew(
                isReadOnly: false, isRecoveredLaunch: false, hasSeenWelcome: true,
                lastLaunchedVersion: "2.1.0", currentAppVersion: "2.0.1", justUpdatedLaunch: false);
            var recoveredBlocked = App.ShouldShowPostUpgradeWhatsNew(
                isReadOnly: false, isRecoveredLaunch: true, hasSeenWelcome: true,
                lastLaunchedVersion: "2.0.0", currentAppVersion: "2.0.1", justUpdatedLaunch: true);
            var readOnlyBlocked = App.ShouldShowPostUpgradeWhatsNew(
                isReadOnly: true, isRecoveredLaunch: false, hasSeenWelcome: true,
                lastLaunchedVersion: "2.0.0", currentAppVersion: "2.0.1", justUpdatedLaunch: true);

            Check(
                "升级专属门控：全新下载/同版本/降级/恢复启动/只读配置全拦截，版本升级/--just-updated/历史遗留升级准确放行",
                !freshDownload
                && !freshDownloadEvenWithOldVer
                && upgradeByVersion
                && upgradeByJustUpdated
                && upgradeByJustUpdatedSameVer
                && legacyUpgrade
                && !sameVersion
                && !downgradeVersion
                && !recoveredBlocked
                && !readOnlyBlocked,
                $"fresh={freshDownload}, freshOld={freshDownloadEvenWithOldVer}, verUp={upgradeByVersion}, justUp={upgradeByJustUpdated}/{upgradeByJustUpdatedSameVer}, legacy={legacyUpgrade}, same={sameVersion}, down={downgradeVersion}, rec={recoveredBlocked}, ro={readOnlyBlocked}");
        }

        // ---- 2. 目录完整性与独立防剧透校验（含 release.yml 同源正则）----
        {
            var countOk = WhatsNewCatalog.Items.Count == 12
                && WhatsNewCatalog.RowsPerPage == 4
                && WhatsNewCatalog.PageCount == 3;
            var catalog = WhatsNewCatalog.Items;
            Check("Every panel has a unique id, a distinct visual and bilingual titles",
                catalog.Select(i => i.Id).Distinct(StringComparer.Ordinal).Count() == catalog.Count
                && catalog.Select(i => i.Kind).Distinct().Count() == catalog.Count
                && catalog.Count == Enum.GetValues<WhatsNewVisualKind>().Length
                && catalog.All(i => !string.IsNullOrWhiteSpace(i.TitleZh) && !string.IsNullOrWhiteSpace(i.TitleEn)
                    && i.StageWidth > 0 && i.StageHeight > 0));

            var selfClean = WhatsNewCatalog.VerifySpoilerClean();

            var independentHits = new List<string>();
            void Scan(string s)
            {
                if (string.IsNullOrEmpty(s)) return;
                foreach (Match m in ReleaseSpoilerRegex.Matches(s))
                {
                    if (!string.IsNullOrEmpty(m.Value))
                        independentHits.Add(m.Value);
                }
            }

            foreach (var item in WhatsNewCatalog.Items)
            {
                Scan(item.Id);
                Scan(item.TitleZh);
                Scan(item.TitleEn);
            }
            foreach (var copy in WhatsNewCatalog.AllVisualCopyStrings)
                Scan(copy);

            var prevLang = Loc.Current;
            try
            {
                foreach (var lang in new[] { UiLanguage.Zh, UiLanguage.En })
                {
                    Loc.SetLanguage(lang, notify: false);
                    Scan(Loc.WhatsNew.WindowTitle(UpdateService.GetCurrentAppVersion()));
                    Scan(Loc.WhatsNew.ColumnBefore);
                    Scan(Loc.WhatsNew.ColumnAfter);
                    Scan(Loc.WhatsNew.PrevButton);
                    Scan(Loc.WhatsNew.NextButton);
                    Scan(Loc.WhatsNew.DoneButton);
                    Scan(Loc.WhatsNew.ReplayTooltip);
                    Scan(Loc.WhatsNew.CloseTooltip);
                    Scan(Loc.Settings.AboutWhatsNewButton);
                    Scan(Loc.Settings.AboutWhatsNewHint);
                    Scan(Loc.Island.WhatsNewPromptLabel);
                    Scan(Loc.Island.WhatsNewPromptDismissTooltip);
                }
            }
            finally
            {
                Loc.SetLanguage(prevLang, notify: false);
            }

            Check(
                "WhatsNewCatalog 恰好 12 项（3 页 × 4 行）且自检与独立 release.yml 防剧透扫描均为 0 命中",
                countOk && selfClean == string.Empty && independentHits.Count == 0,
                $"count={WhatsNewCatalog.Items.Count}, selfClean='{selfClean}', independentHits=[{string.Join(", ", independentHits)}]");
        }

        // ---- 3. 设置页模糊搜索覆盖「查看更新了什么 / 更新亮点 / whats new / gengxin」----
        {
            var prevLang = Loc.Current;
            try
            {
                var now = new DateTime(2026, 12, 29, 12, 0, 0);
                Loc.SetLanguage(UiLanguage.Zh, notify: false);
                var q1 = SettingsSearchEngine.Search("查看更新了什么", now);
                var q2 = SettingsSearchEngine.Search("更新亮点", now);
                var q3 = SettingsSearchEngine.Search("whats new", now);
                var q4 = SettingsSearchEngine.Search("gengxin", now);

                static bool HasWhatsNew(IReadOnlyList<SettingsSearchHit> hits) =>
                    hits.Any(h => string.Equals(h.Entry.Id, "about.whats_new", StringComparison.Ordinal)
                               && string.Equals(h.Entry.TargetName, "AboutWhatsNewButton", StringComparison.Ordinal));

                Check(
                    "SettingsSearchEngine 精准命中 about.whats_new（查看更新了什么 / 更新亮点 / whats new / gengxin）",
                    HasWhatsNew(q1) && HasWhatsNew(q2) && HasWhatsNew(q3) && HasWhatsNew(q4),
                    $"q1={q1.FirstOrDefault()?.Entry.Id}, q2={q2.FirstOrDefault()?.Entry.Id}, q3={q3.FirstOrDefault()?.Entry.Id}, q4={q4.FirstOrDefault()?.Entry.Id}");
            }
            finally
            {
                Loc.SetLanguage(prevLang, notify: false);
            }
        }

        // ---- 4. STA 真窗口测试（IslandWindow 60s 胶囊 + SettingsWindow 关于按钮 + WhatsNewWindow 2×4 全量验收）----
        var staError = string.Empty;
        var staCompleted = RunSta(() =>
        {
            var prevLang = Loc.Current;
            var prevReduced = MotionPreferences.ReducedMotionOverrideForTest;
            AppConfig.BlockDefaultPathWritesForTests = true;

            try
            {
                Loc.SetLanguage(UiLanguage.Zh, notify: false);
                MotionPreferences.ReducedMotionOverrideForTest = false;

                // 4a. IslandWindow 60 秒胶囊提示生命周期、悬停暂停/恢复、点击与关闭、0% 空闲 CPU、暗/亮双岛与双语
                {
                    var durationOk = IslandWindow.WhatsNewPromptStayDuration == TimeSpan.FromSeconds(60);
                    var island = new IslandWindow();
                    try
                    {
                        var openCount = 0;
                        island.OnOpenWhatsNew = () => openCount++;
                        island.SetSurfaceThemeMode(SurfaceThemeMode.Dark);
                        island.SetDotMode(false);
                        island.Show();
                        FlushUi(DispatcherPriority.Loaded);

                        island.ShowWhatsNewPromptPill(UpdateService.GetCurrentAppVersion());
                        FlushUi(DispatcherPriority.Background);
                        var activatedOk = island.IsWhatsNewPromptActiveForTest
                            && island.IsWhatsNewPromptTimerRunningForTest
                            && island.WhatsNewPromptRemainingForTest > TimeSpan.FromSeconds(55)
                            && island.WhatsNewPromptRemainingForTest <= TimeSpan.FromSeconds(60);

                        // 悬停暂停计时，移开恢复计时
                        island.SimulateWhatsNewPromptHoverForTest(true);
                        var hoverPausedOk = island.IsWhatsNewPromptActiveForTest && !island.IsWhatsNewPromptTimerRunningForTest;
                        island.SimulateWhatsNewPromptHoverForTest(false);
                        var hoverResumedOk = island.IsWhatsNewPromptActiveForTest && island.IsWhatsNewPromptTimerRunningForTest;

                        // 点击胶囊本体：触发 OnOpenWhatsNew，立即关闭提示并停表，落定后 0% 空闲 CPU
                        island.ClickWhatsNewPromptForTest();
                        StepUntilSettled(island, 240);
                        var clickOk = openCount == 1
                            && !island.IsWhatsNewPromptActiveForTest
                            && !island.IsWhatsNewPromptTimerRunningForTest
                            && !island.IsRenderHooked;

                        // 再次显示并点 × 关闭：不触发 OnOpenWhatsNew，立即停表，落定后 0% 空闲 CPU
                        island.ShowWhatsNewPromptPill(UpdateService.GetCurrentAppVersion());
                        FlushUi(DispatcherPriority.Background);
                        var reopenedOk = island.IsWhatsNewPromptActiveForTest && island.IsWhatsNewPromptTimerRunningForTest;
                        island.DismissWhatsNewPromptForTest();
                        StepUntilSettled(island, 240);
                        var dismissOk = openCount == 1
                            && !island.IsWhatsNewPromptActiveForTest
                            && !island.IsWhatsNewPromptTimerRunningForTest
                            && !island.IsRenderHooked;

                        // 深/浅双岛快照与双语切换校验
                        island.SnapWhatsNewPromptForTest(UpdateService.GetCurrentAppVersion(), lightSurface: false);
                        FlushUi(DispatcherPriority.Render);
                        var darkSnapOk = island.IsWhatsNewPromptActiveForTest
                            && island.CurrentWidth >= 230.0
                            && island.WhatsNewPromptLabelText.Text == "查看更新"
                            && island.WhatsNewPromptVersionText.Text == "v" + UpdateService.GetCurrentAppVersion();

                        Loc.SetLanguage(UiLanguage.En, notify: true);
                        FlushUi(DispatcherPriority.Render);
                        island.SnapWhatsNewPromptForTest(string.Empty, lightSurface: true);
                        FlushUi(DispatcherPriority.Render);
                        var lightSnapOk = island.IsWhatsNewPromptActiveForTest
                            && island.CurrentWidth >= 230.0
                            && island.WhatsNewPromptLabelText.Text == "What's New"
                            && island.WhatsNewPromptVersionText.Text == "v" + UpdateService.GetCurrentAppVersion();

                        Loc.SetLanguage(UiLanguage.Zh, notify: true);

                        Check(
                            "IslandWindow 60s「查看更新」胶囊：60s 时长、悬停暂停/移开恢复、点击打开/×关闭停表（0% 空闲 CPU）与深浅/双语快照",
                            durationOk && activatedOk && hoverPausedOk && hoverResumedOk && clickOk && reopenedOk && dismissOk && darkSnapOk && lightSnapOk,
                            $"dur={durationOk}, act={activatedOk}, pause={hoverPausedOk}, resume={hoverResumedOk}, click={clickOk}, reopen={reopenedOk}, dismiss={dismissOk}, dark={darkSnapOk}, light={lightSnapOk}");
                    }
                    finally
                    {
                        island.Close();
                    }
                }

                // 4b. SettingsWindow 关于页常驻「查看更新了什么 / What's New」按钮可见、双语及点击桥接
                {
                    var openCount = 0;
                    var cfg = new AppConfig { Language = UiLanguage.Zh };
                    var bridge = CreateTestBridge(cfg, () => openCount++);
                    var settings = new SettingsWindow(bridge);
                    try
                    {
                        Loc.SetLanguage(UiLanguage.Zh, notify: true);
                        settings.SelectTabForTest(4);
                        FlushUi(DispatcherPriority.Loaded);

                        var btn = settings.FindName("AboutWhatsNewButton") as Button;
                        var existsVisible = btn is not null && btn.Visibility == Visibility.Visible;
                        var zhTextOk = btn?.Content as string == "查看更新了什么";

                        Loc.SetLanguage(UiLanguage.En, notify: true);
                        FlushUi(DispatcherPriority.Loaded);
                        var enTextOk = btn?.Content as string == "What's New";

                        Loc.SetLanguage(UiLanguage.Zh, notify: true);
                        FlushUi(DispatcherPriority.Loaded);

                        btn?.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                        var clickWiredOk = openCount == 1;

                        Check(
                            "SettingsWindow → 关于页常驻 AboutWhatsNewButton 可见、中英双语精准、点击直通 _bridge.OpenWhatsNew",
                            existsVisible && zhTextOk && enTextOk && clickWiredOk,
                            $"vis={existsVisible}, zh={zhTextOk}('{btn?.Content}'), en={enTextOk}, clicks={openCount}");
                    }
                    finally
                    {
                        if (!settings.IsClosedForTest)
                            settings.Close();
                    }
                }

                // 4c. 原生 WPF WhatsNewWindow：3 页等尺寸零偏移、100% 不可点击、末页「结束 / Done」与收尾动画、1180ms 跨页交接
                {
                    var cfg = new AppConfig { SurfaceTheme = SurfaceThemeMode.Dark };
                    var bridge = CreateTestBridge(cfg, () => { });
                    var win = new WhatsNewWindow(bridge);
                    try
                    {
                        win.Show();
                        FlushUi(DispatcherPriority.Loaded);

                        var totalPagesOk = win.TotalPagesForTest == 3;
                        var parityAllOk = true;
                        var parityDetail = string.Empty;
                        var buttonCopyOk = true;
                        var buttonDetail = string.Empty;

                        foreach (var lang in new[] { UiLanguage.Zh, UiLanguage.En })
                        {
                            Loc.SetLanguage(lang, notify: true);
                            FlushUi(DispatcherPriority.Loaded);

                            for (var p = 0; p < 3; p++)
                            {
                                win.SnapPageForTest(p, lightIsland: lang == UiLanguage.En && p == 0);
                                FlushUi(DispatcherPriority.Render);

                                var (maxW, maxH, hitDisabled) = win.MeasureCurrentPageParityForTest();
                                if (maxW > 0.5 || maxH > 0.5 || !hitDisabled)
                                {
                                    parityAllOk = false;
                                    parityDetail += $"[{lang}:p{p} dW={maxW:F2} dH={maxH:F2} hitOff={hitDisabled}] ";
                                }

                                var btnText = win.PrimaryButtonTextForTest;
                                var expectedOk = p < 2
                                    ? (lang == UiLanguage.Zh
                                        ? btnText.Contains("下一页", StringComparison.Ordinal)
                                        : btnText.Contains("Next", StringComparison.Ordinal))
                                    : (lang == UiLanguage.Zh
                                        ? btnText == "结束" && !btnText.Contains('→')
                                        : btnText == "Done" && !btnText.Contains('→'));

                                if (!expectedOk)
                                {
                                    buttonCopyOk = false;
                                    buttonDetail += $"[{lang}:p{p}='{btnText}'] ";
                                }
                            }
                        }

                        Check(
                            "WhatsNewWindow 全 3 页中英双语严格等尺寸（ΔW≤0.5, ΔH≤0.5）且全部行 100% 不可点击",
                            totalPagesOk && parityAllOk,
                            $"totalPages={win.TotalPagesForTest} {parityDetail}");

                        Check(
                            "WhatsNewWindow 主按钮文案：第 1–2 页为「下一页 / Next」，第 3 页（末页）严格为「结束 / Done」且无箭头",
                            buttonCopyOk,
                            buttonDetail);

                        // 4c-mid. 滑入中途像素完整性 + 36px 门户柔边回归校验（禁止 OpacityMask RelativeToBoundingBox 吃掉卡片左侧直到就位才补全）
                        Loc.SetLanguage(UiLanguage.Zh, notify: true);

                        // 先拍第 1 页完全就位基准帧，提取左右卡片左圆头与中部亮度基准（消除右列水纹潮亮色波纹误判，直接校验「滑行中途 == 就位实显」零突现）
                        win.SnapPageForTest(0, lightIsland: false);
                        FlushUi(DispatcherPriority.Render);
                        var settledPixels = RenderWindowBitmap1x(win);
                        // 第 0 行舞台垂直中心：Header 56 + ColHead 32 + ContentPadTop 12 + Title 22 + Border 1 + StageHalf 57 = 180
                        // 左列起点：ContentPadLeft 22 + Border 1 = 23；卡片宽度 292 居中于 451 列内（左偏 79.5）
                        const int crossRowY = 180;
                        var settledLeftStartX = (int)Math.Round(23.0 + ((451.0 - 292.0) * 0.5));
                        var settledRightStartX = (int)Math.Round(23.0 + 451.0 + ((451.0 - 292.0) * 0.5));
                        var settledLeftCap = SampleLuma(settledPixels, settledLeftStartX + 8, crossRowY);
                        var settledLeftMid = SampleLuma(settledPixels, settledLeftStartX + 146, crossRowY);
                        var settledRightCap = SampleLuma(settledPixels, settledRightStartX + 8, crossRowY);
                        var settledRightMid = SampleLuma(settledPixels, settledRightStartX + 146, crossRowY);

                        // 跨门户瞬间（t = 120ms）：第 0 行左侧正穿过 x=0..36 门户，仅门户 36px 边缘单调柔雾渐入，无任何 Viewport OpacityMask
                        win.SnapCascadeForTest(120.0, pageIndex: 0, lightIsland: false);
                        FlushUi(DispatcherPriority.Render);
                        var zeroOpacityMaskCross = !win.HasAnyViewportOpacityMaskForTest;
                        var crossPixels = RenderWindowBitmap1x(win);
                        var crossEdgeLuma = SampleLuma(crossPixels, 23 + 2, crossRowY);
                        var crossMidLuma = SampleLuma(crossPixels, 23 + 18, crossRowY);
                        var crossInnerLuma = SampleLuma(crossPixels, 23 + 48, crossRowY);
                        var portalFeatherSmooth = crossEdgeLuma > crossMidLuma + 15.0
                            && crossMidLuma > crossInnerLuma + 25.0
                            && crossInnerLuma < 45.0;

                        // 中途滑行未就位（t = 560ms，Row 0 Left e<0.9995 仍在运动且已越过 36px 门户）：左侧圆头必须与就位帧完全一致，绝不被遮罩吃空
                        win.SnapCascadeForTest(560.0, pageIndex: 0, lightIsland: false);
                        FlushUi(DispatcherPriority.Render);
                        var zeroOpacityMaskMidL = !win.HasAnyViewportOpacityMaskForTest;
                        var midLeftPixels = RenderWindowBitmap1x(win);
                        var eL560 = WhatsNewMotion.EnterEase(Math.Clamp(560.0 / WhatsNewMotion.LeftDurMs, 0.0, 1.0));
                        var txL560 = WhatsNewMotion.ComputeHiddenTxPx(451.0, 292.0) * (1.0 - eL560);
                        var leftCardStartX = (int)Math.Round(23.0 + ((451.0 - 292.0) * 0.5) + txL560);
                        var leftCapLumaMid = SampleLuma(midLeftPixels, leftCardStartX + 8, crossRowY);
                        var leftMidLumaMid = SampleLuma(midLeftPixels, leftCardStartX + 146, crossRowY);

                        // 右列中途滑行未就位（t = 740ms，Row 0 Right e<0.9995 仍在运动且已越过中缝 36px 门户）：右列卡片左缘与就位帧零突现
                        win.SnapCascadeForTest(740.0, pageIndex: 0, lightIsland: false);
                        FlushUi(DispatcherPriority.Render);
                        var zeroOpacityMaskMidR = !win.HasAnyViewportOpacityMaskForTest;
                        var midRightPixels = RenderWindowBitmap1x(win);
                        var eR740 = WhatsNewMotion.EnterEase(Math.Clamp((740.0 - WhatsNewMotion.RightDelayMs) / WhatsNewMotion.RightDurMs, 0.0, 1.0));
                        var txR740 = WhatsNewMotion.ComputeHiddenTxPx(451.0, 292.0) * (1.0 - eR740);
                        var rightCardStartX = (int)Math.Round(23.0 + 451.0 + ((451.0 - 292.0) * 0.5) + txR740);
                        var rightCapLumaMid = SampleLuma(midRightPixels, rightCardStartX + 8, crossRowY);
                        var rightMidLumaMid = SampleLuma(midRightPixels, rightCardStartX + 146, crossRowY);

                        var leftParityOk = Math.Abs(leftCapLumaMid - settledLeftCap) <= 18.0
                            && Math.Abs(leftMidLumaMid - settledLeftMid) <= 18.0;
                        var rightParityOk = Math.Abs(rightCapLumaMid - settledRightCap) <= 18.0
                            && Math.Abs(rightMidLumaMid - settledRightMid) <= 18.0;

                        Check(
                            "WhatsNewWindow 左右滑入零缺块回归：零 Viewport OpacityMask、跨门户 36px 单调羽化、中途未就位时左右卡片均与就位帧完全一致",
                            zeroOpacityMaskCross && zeroOpacityMaskMidL && zeroOpacityMaskMidR
                            && portalFeatherSmooth
                            && eL560 < 0.9995 && leftParityOk
                            && eR740 < 0.9995 && rightParityOk,
                            $"masksOff=({zeroOpacityMaskCross},{zeroOpacityMaskMidL},{zeroOpacityMaskMidR}), crossLuma=({crossEdgeLuma:F1}->{crossMidLuma:F1}->{crossInnerLuma:F1}), "
                            + $"midL(e={eL560:F3},x={leftCardStartX},cap={leftCapLumaMid:F1}/{settledLeftCap:F1},mid={leftMidLumaMid:F1}/{settledLeftMid:F1}), "
                            + $"midR(e={eR740:F3},x={rightCardStartX},cap={rightCapLumaMid:F1}/{settledRightCap:F1},mid={rightMidLumaMid:F1}/{settledRightMid:F1})");

                        // 1180ms 逐行错峰交接快照：第 0 行已切至第 2 页入场，第 3 行仍在第 1 页退场
                        Loc.SetLanguage(UiLanguage.Zh, notify: true);
                        win.SnapRelayForTest(1180.0, fromPage: 0, toPage: 1, lightIsland: false);
                        FlushUi(DispatcherPriority.Render);
                        var row0Title = ExtractRowTitle(win, 0);
                        var row3Title = ExtractRowTitle(win, 3);
                        var relayOk = row0Title == WhatsNewCatalog.Items[4].TitleZh
                            && row3Title == WhatsNewCatalog.Items[3].TitleZh
                            && !win.HasAnyViewportOpacityMaskForTest;
                        Check(
                            "WhatsNewWindow 1180ms 跨页交接渲染无异常（第 0 行切入第 2 页「纯净手写问候」，第 3 行保持第 1 页「音乐卡平台图标」退场）",
                            relayOk,
                            $"row0='{row0Title}', row3='{row3Title}'");

                        // 将窗口移离屏幕中心，验证欢迎字样仍以当前显示器为准。
                        win.SnapPageForTest(2, lightIsland: false);
                        win.Left += 47;
                        win.Top += 23;
                        FlushUi(DispatcherPriority.Render);
                        var screen = System.Windows.Forms.Screen.FromHandle(
                            new System.Windows.Interop.WindowInteropHelper(win).Handle).Bounds;
                        win.ClickPrimaryButtonForTest();
                        var finale = win.FinaleForTest;
                        win.ClickPrimaryButtonForTest();
                        FlushUi(DispatcherPriority.Background);

                        if (SystemParameters.HighContrast)
                        {
                            Check("高对比度下末页直接关闭", finale is null && win.IsClosedForTest);
                        }
                        else
                        {
                            Check("末页重复点击仅播放一次收尾，原页停止渲染",
                                finale is { IsVisible: true, IsRenderingHookedForTest: true }
                                && ReferenceEquals(finale, win.FinaleForTest)
                                && !win.IsClosedForTest && !win.IsRenderingHookedForTest);
                            if (finale is { IsVisible: true })
                            {
                                var scene = finale.Scene;
                                var center = scene.PointToScreen(scene.Center);
                                Check("欢迎词取实际应用版本并居于当前屏幕物理中心",
                                    scene.Caption == $"Welcome to Shima v{UpdateService.GetCurrentAppVersion()}"
                                    && Math.Abs(center.X - (screen.Left + screen.Width * 0.5)) <= 2
                                    && Math.Abs(center.Y - (screen.Top + screen.Height * 0.5)) <= 2,
                                    $"caption={scene.Caption}, center={center}, screen={screen}");

                                var gathering = SampleFinale(scene, 640);
                                var title = SampleFinale(scene, 1800);
                                var highlights = title.Count(p => ((p >> 16) & 255) > 180 && ((p >> 8) & 255) > 130);
                                Check("页面汇聚与欢迎词定格帧不同，中央有明亮笔画",
                                    highlights > 120 && !gathering.SequenceEqual(title), $"highlights={highlights}");

                                var closed = WaitForClose(win);
                                Check("收尾自然结束后双窗关闭、释放引用并摘除渲染钩子",
                                    closed && !win.IsRenderingHookedForTest && win.FinaleForTest is null
                                    && !finale.IsVisible && !finale.IsRenderingHookedForTest,
                                    $"closed={closed}, hooked={win.IsRenderingHookedForTest}/{finale.IsRenderingHookedForTest}");
                            }
                        }
                    }
                    finally
                    {
                        if (!win.IsClosedForTest)
                            win.Close();
                    }
                }

                // 4d. 减少动态效果（Reduced Motion）即刻定格且 0% 空闲 CPU，以及单实例宿主生命周期
                {
                    MotionPreferences.ReducedMotionOverrideForTest = true;
                    var winRm = new WhatsNewWindow();
                    try
                    {
                        winRm.Show();
                        FlushUi(DispatcherPriority.Loaded);
                        var rmNoHook = !winRm.IsRenderingHookedForTest && winRm.CurrentPageForTest == 0;
                        winRm.ClickPrimaryButtonForTest();
                        winRm.ClickPrimaryButtonForTest();
                        winRm.ClickPrimaryButtonForTest();
                        FlushUi(DispatcherPriority.Background);
                        var rmClosedClean = winRm.IsClosedForTest && !winRm.IsRenderingHookedForTest && winRm.FinaleForTest is null;
                        Check(
                            "WhatsNewWindow 减少动态效果下零帧循环挂载，末页直接关闭",
                            rmNoHook && rmClosedClean,
                            $"rmNoHook={rmNoHook}, rmClosedClean={rmClosedClean}");
                    }
                    finally
                    {
                        if (!winRm.IsClosedForTest)
                            winRm.Close();
                        MotionPreferences.ReducedMotionOverrideForTest = false;
                    }

                    if (!SystemParameters.HighContrast)
                    {
                        foreach (var escape in new[] { true, false })
                        {
                            var skip = new WhatsNewWindow();
                            try
                            {
                                skip.Show();
                                FlushUi(DispatcherPriority.Loaded);
                                skip.SnapPageForTest(2, lightIsland: true);
                                skip.ClickPrimaryButtonForTest();
                                FlushUi(DispatcherPriority.Background);
                                var overlay = skip.FinaleForTest;
                                if (overlay is { IsVisible: true })
                                {
                                    if (escape)
                                        overlay.RaiseEvent(new System.Windows.Input.KeyEventArgs(
                                            System.Windows.Input.Keyboard.PrimaryDevice, PresentationSource.FromVisual(overlay)!,
                                            Environment.TickCount, System.Windows.Input.Key.Escape) { RoutedEvent = UIElement.PreviewKeyDownEvent });
                                    else
                                        overlay.RaiseEvent(new System.Windows.Input.MouseButtonEventArgs(
                                            System.Windows.Input.Mouse.PrimaryDevice, Environment.TickCount, System.Windows.Input.MouseButton.Left)
                                            { RoutedEvent = UIElement.PreviewMouseDownEvent });
                                }
                                Check($"浅色收尾支持{(escape ? "按 Esc" : "点击")}跳过并彻底释放",
                                    skip.IsClosedForTest && skip.FinaleForTest is null
                                    && overlay is { IsVisible: false, IsRenderingHookedForTest: false });
                            }
                            finally
                            {
                                if (!skip.IsClosedForTest) skip.Close();
                            }
                        }

                        var interrupted = new WhatsNewWindow();
                        try
                        {
                            interrupted.Show();
                            FlushUi(DispatcherPriority.Loaded);
                            interrupted.SnapRelayForTest(1180, fromPage: 1, toPage: 2, lightIsland: true);
                            interrupted.ClickPrimaryButtonForTest();
                            FlushUi(DispatcherPriority.Background);
                            var active = interrupted.FinaleForTest;
                            var started = active is { IsVisible: true };
                            interrupted.SetDesktopSuspended(true);
                            FlushUi(DispatcherPriority.Background);
                            Check("翻页中可触发收尾，桌面挂起时立即关闭并释放渲染钩子",
                                started && interrupted.IsClosedForTest && !interrupted.IsRenderingHookedForTest
                                && interrupted.FinaleForTest is null
                                && active is { IsVisible: false, IsRenderingHookedForTest: false });
                        }
                        finally
                        {
                            if (!interrupted.IsClosedForTest)
                                interrupted.Close();
                        }
                    }

                    // WhatsNewWindowHost 单实例开关往返（在当前 STA 线程验证，避免跨线程访问其他测试遗留的 Application.Current）
                    try
                    {
                        WhatsNewWindowHost.ShowOnCurrentDispatcherForTest();
                        FlushUi(DispatcherPriority.Loaded);
                        var hostOpen = WhatsNewWindowHost.IsOpenForTest;
                        WhatsNewWindowHost.ShowOnCurrentDispatcherForTest(); // 第二次调用复用同一单实例
                        var hostStillSingle = WhatsNewWindowHost.IsOpenForTest;
                        WhatsNewWindowHost.CloseForTest();
                        FlushUi(DispatcherPriority.Background);
                        var hostCleared = !WhatsNewWindowHost.IsOpenForTest;
                        Check(
                            "WhatsNewWindowHost 单实例托管与关闭清空引用",
                            hostOpen && hostStillSingle && hostCleared,
                            $"open={hostOpen}, single={hostStillSingle}, cleared={hostCleared}");
                    }
                    finally
                    {
                        WhatsNewWindowHost.CloseForTest();
                    }
                }

                return true;
            }
            catch (Exception ex)
            {
                staError = ex.ToString();
                return false;
            }
            finally
            {
                MotionPreferences.ReducedMotionOverrideForTest = prevReduced;
                Loc.SetLanguage(prevLang, notify: false);
            }
        });

        Check("WhatsNewTests STA 真窗口全链路无异常", staCompleted, staError);
        Console.WriteLine($"WhatsNewTests 结果：{pass} 通过，{fail} 失败");
        return fail == 0;
    }

    /// <summary>
    /// 导出全部 7 张真 WPF 2× 高清视觉验收截图：
    /// 1) wpf-whats-new-p1.png
    /// 2) wpf-whats-new-p2.png
    /// 3) wpf-whats-new-p3-finish.png
    /// 4) wpf-whats-new-relay-1180ms.png
    /// 5) wpf-whats-new-p1-en-light.png
    /// 6) wpf-island-60s-pill.png
    /// 7) wpf-settings-about-btn.png
    /// </summary>
    public static bool RenderWhatsNewShots(string outDir)
    {
        Console.WriteLine($"=== 导出 7 张真 WPF 2× What's New 视觉验收图 → {outDir} ===");
        Directory.CreateDirectory(outDir);

        var exported = new List<(string FileName, int PixelW, int PixelH)>();
        var err = string.Empty;

        var ok = RunSta(() =>
        {
            var prevLang = Loc.Current;
            var prevReduced = MotionPreferences.ReducedMotionOverrideForTest;
            AppConfig.BlockDefaultPathWritesForTests = true;

            try
            {
                MotionPreferences.ReducedMotionOverrideForTest = false;
                Loc.SetLanguage(UiLanguage.Zh, notify: false);

                // 1–5. 原生 WPF WhatsNewWindow（5 张 2× 真窗口渲染图）
                var cfgDark = new AppConfig { Language = UiLanguage.Zh, SurfaceTheme = SurfaceThemeMode.Dark };
                var bridgeDark = CreateTestBridge(cfgDark, () => { });
                var win = new WhatsNewWindow(bridgeDark);
                try
                {
                    // 离屏精准布局为设计尺寸 948×734，避免受不同分辨率 WorkArea 缩放干扰
                    win.Show();
                    FlushUi(DispatcherPriority.Loaded);

                    void CaptureWhatsNew(string fileName)
                    {
                        FlushUi(DispatcherPriority.Render);
                        var path = Path.Combine(outDir, fileName);
                        var (pw, ph) = SaveWindowElement2x(
                            win.RootGrid,
                            win.ActualWidth > 1 ? win.ActualWidth : win.Width,
                            win.ActualHeight > 1 ? win.ActualHeight : win.Height,
                            path,
                            pad: 12.0,
                            backdrop: Color.FromRgb(0xE8, 0xE4, 0xD8));
                        exported.Add((fileName, pw, ph));
                    }

                    Loc.SetLanguage(UiLanguage.Zh, notify: true);
                    win.SnapPageForTest(0, lightIsland: false);
                    CaptureWhatsNew("wpf-whats-new-p1.png");

                    win.SnapPageForTest(1, lightIsland: false);
                    CaptureWhatsNew("wpf-whats-new-p2.png");

                    win.SnapPageForTest(2, lightIsland: false);
                    CaptureWhatsNew("wpf-whats-new-p3-finish.png");

                    win.SnapCascadeForTest(140.0, pageIndex: 0, lightIsland: false);
                    CaptureWhatsNew("wpf-whats-new-enter-140ms.png");

                    win.SnapCascadeForTest(560.0, pageIndex: 0, lightIsland: false);
                    CaptureWhatsNew("wpf-whats-new-enter-560ms.png");

                    win.SnapRelayForTest(1180.0, fromPage: 0, toPage: 1, lightIsland: false);
                    CaptureWhatsNew("wpf-whats-new-relay-1180ms.png");

                    Loc.SetLanguage(UiLanguage.En, notify: true);
                    win.SnapPageForTest(0, lightIsland: true);
                    CaptureWhatsNew("wpf-whats-new-p1-en-light.png");
                }
                finally
                {
                    if (!win.IsClosedForTest)
                        win.Close();
                }

                // 6. 真实 IslandWindow 60 秒「v当前版本 查看更新 › ×」胶囊（深色岛于暖桌壁纸背景上，2× 高清）
                Loc.SetLanguage(UiLanguage.Zh, notify: true);
                var island = new IslandWindow();
                try
                {
                    island.SetSurfaceThemeMode(SurfaceThemeMode.Dark);
                    island.SetDotMode(false);
                    island.Show();
                    FlushUi(DispatcherPriority.Loaded);

                    island.SnapWhatsNewPromptForTest(UpdateService.GetCurrentAppVersion(), lightSurface: false);
                    FlushUi(DispatcherPriority.Render);

                    var rootGrid = (FrameworkElement)island.Content;
                    var path = Path.Combine(outDir, "wpf-island-60s-pill.png");
                    var (pw, ph) = SaveIslandPill2x(rootGrid, island, path);
                    exported.Add(("wpf-island-60s-pill.png", pw, ph));
                }
                finally
                {
                    island.Close();
                }

                // 7. 真实 SettingsWindow 关于页展示常驻「查看更新了什么」按钮（2× 高清）
                Loc.SetLanguage(UiLanguage.Zh, notify: true);
                var settingsCfg = new AppConfig { Language = UiLanguage.Zh, SurfaceTheme = SurfaceThemeMode.Dark };
                var settingsBridge = CreateTestBridge(settingsCfg, () => { });
                var settingsWin = new SettingsWindow(settingsBridge);
                try
                {
                    settingsWin.SelectTabForTest(4);
                    FlushUi(DispatcherPriority.Loaded);
                    settingsWin.SelectTabForTest(4);
                    FlushUi(DispatcherPriority.Render);

                    var root = settingsWin.RenderRoot;
                    var w = settingsWin.Width;
                    var h = settingsWin.Height;
                    root.Measure(new Size(w, h));
                    root.Arrange(new Rect(0, 0, w, h));
                    root.UpdateLayout();
                    FlushUi(DispatcherPriority.Render);

                    var path = Path.Combine(outDir, "wpf-settings-about-btn.png");
                    var (pw, ph) = SaveWindowElement2x(
                        root,
                        w,
                        h,
                        path,
                        pad: 12.0,
                        backdrop: Color.FromRgb(0xE8, 0xE4, 0xD8));
                    exported.Add(("wpf-settings-about-btn.png", pw, ph));
                }
                finally
                {
                    if (!settingsWin.IsClosedForTest)
                        settingsWin.Close();
                }

                return true;
            }
            catch (Exception ex)
            {
                err = ex.ToString();
                return false;
            }
            finally
            {
                MotionPreferences.ReducedMotionOverrideForTest = prevReduced;
                Loc.SetLanguage(prevLang, notify: false);
            }
        });

        foreach (var (name, pw, ph) in exported)
            Console.WriteLine($"  ✓ {name} ({pw}×{ph} px)");

        if (!ok)
        {
            Console.WriteLine($"  ✗ 导出失败：{err}");
            return false;
        }

        return exported.Count == 9;
    }

    private static BitmapSource RenderWindowBitmap1x(WhatsNewWindow win)
    {
        var w = Math.Max(1.0, win.ActualWidth > 1.0 ? win.ActualWidth : win.Width);
        var h = Math.Max(1.0, win.ActualHeight > 1.0 ? win.ActualHeight : win.Height);
        win.RootGrid.Measure(new Size(w, h));
        win.RootGrid.Arrange(new Rect(0, 0, w, h));
        win.RootGrid.UpdateLayout();
        FlushUi(DispatcherPriority.Render);

        var rtb = new RenderTargetBitmap(
            (int)Math.Ceiling(w),
            (int)Math.Ceiling(h),
            96.0,
            96.0,
            PixelFormats.Pbgra32);
        rtb.Render(win.RootGrid);
        rtb.Freeze();
        return rtb;
    }

    private static int[] SampleFinale(WhatsNewFinaleScene scene, double elapsedMs)
    {
        scene.Seek(elapsedMs);
        scene.UpdateLayout();
        var bmp = new RenderTargetBitmap((int)Math.Ceiling(scene.ActualWidth),
            (int)Math.Ceiling(scene.ActualHeight), 96, 96, PixelFormats.Pbgra32);
        bmp.Render(scene);
        var center = scene.Center;
        var width = Math.Min(300, bmp.PixelWidth);
        var height = Math.Min(120, bmp.PixelHeight);
        var region = new Int32Rect(Math.Clamp((int)center.X - width / 2, 0, bmp.PixelWidth - width),
            Math.Clamp((int)center.Y - height / 2, 0, bmp.PixelHeight - height), width, height);
        var pixels = new int[region.Width * region.Height];
        bmp.CopyPixels(region, pixels, region.Width * 4, 0);
        return pixels;
    }

    private static bool WaitForClose(WhatsNewWindow window)
    {
        if (window.IsClosedForTest) return true;
        var frame = new DispatcherFrame();
        var timeout = new DispatcherTimer { Interval = TimeSpan.FromSeconds(7) };
        void Stop(object? sender, EventArgs e) => frame.Continue = false;
        window.Closed += Stop;
        timeout.Tick += Stop;
        try
        {
            timeout.Start();
            Dispatcher.PushFrame(frame);
            return window.IsClosedForTest;
        }
        finally
        {
            timeout.Stop();
            timeout.Tick -= Stop;
            window.Closed -= Stop;
        }
    }

    private static double SampleLuma(BitmapSource bmp, int x, int y)
    {
        var cx = Math.Clamp(x, 0, bmp.PixelWidth - 1);
        var cy = Math.Clamp(y, 0, bmp.PixelHeight - 1);
        var buf = new byte[4];
        bmp.CopyPixels(new Int32Rect(cx, cy, 1, 1), buf, 4, 0);
        // BGRA
        return (0.299 * buf[2]) + (0.587 * buf[1]) + (0.114 * buf[0]);
    }

    private static string ExtractRowTitle(WhatsNewWindow win, int rowIndex)
    {
        if (win.FindName("RowsPanel") is not Panel rowsPanel || rowIndex < 0 || rowIndex >= rowsPanel.Children.Count)
            return string.Empty;

        if (rowsPanel.Children[rowIndex] is Grid rowRoot)
        {
            foreach (var child in rowRoot.Children)
            {
                if (child is TextBlock tb)
                    return tb.Text;
            }
        }
        return string.Empty;
    }

    private static (int PixelW, int PixelH) SaveWindowElement2x(
        FrameworkElement element,
        double width,
        double height,
        string outPath,
        double pad,
        Color backdrop)
    {
        const double scale = 2.0;
        element.UpdateLayout();
        FlushUi(DispatcherPriority.Render);

        var totalW = Math.Ceiling(width + (pad * 2.0));
        var totalH = Math.Ceiling(height + (pad * 2.0));
        var pxW = Math.Max(1, (int)Math.Ceiling(totalW * scale));
        var pxH = Math.Max(1, (int)Math.Ceiling(totalH * scale));

        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            var bg = new SolidColorBrush(backdrop);
            bg.Freeze();
            dc.DrawRectangle(bg, null, new Rect(0, 0, totalW, totalH));

            var vb = new VisualBrush(element) { Stretch = Stretch.None, AlignmentX = AlignmentX.Left, AlignmentY = AlignmentY.Top };
            dc.DrawRectangle(vb, null, new Rect(pad, pad, width, height));
        }

        var rtb = new RenderTargetBitmap(pxW, pxH, 96.0 * scale, 96.0 * scale, PixelFormats.Pbgra32);
        rtb.Render(dv);
        rtb.Freeze();
        SavePng(rtb, outPath);
        return (pxW, pxH);
    }

    private static (int PixelW, int PixelH) SaveIslandPill2x(FrameworkElement rootGrid, IslandWindow win, string outPath)
    {
        const double scale = 2.0;
        const double winW = 880.0;
        var winH = Math.Max(120.0, Math.Ceiling(win.Height));
        rootGrid.Measure(new Size(winW, winH));
        rootGrid.Arrange(new Rect(0, 0, winW, winH));
        rootGrid.UpdateLayout();
        FlushUi(DispatcherPriority.Render);

        var full = new RenderTargetBitmap(
            (int)Math.Ceiling(winW * scale),
            (int)Math.Ceiling(winH * scale),
            96.0 * scale,
            96.0 * scale,
            PixelFormats.Pbgra32);
        full.Render(rootGrid);
        full.Freeze();

        // 居中裁剪 420×84 DIP 完整展示 60s 胶囊与阴影余白
        const double cropDipW = 420.0;
        const double cropDipH = 84.0;
        var cropX = (int)Math.Round((440.0 - (cropDipW * 0.5)) * scale);
        const int cropY = 0;
        var cropW = (int)Math.Round(cropDipW * scale);
        var cropH = (int)Math.Round(cropDipH * scale);
        var cropped = new CroppedBitmap(full, new Int32Rect(cropX, cropY, cropW, cropH));
        cropped.Freeze();

        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            var bgBrush = new LinearGradientBrush(
                Color.FromRgb(0xF1, 0xEA, 0xE0),
                Color.FromRgb(0xE3, 0xD8, 0xC8),
                new Point(0, 0),
                new Point(1, 1));
            bgBrush.Freeze();
            dc.DrawRectangle(bgBrush, null, new Rect(0, 0, cropDipW, cropDipH));
            dc.DrawImage(cropped, new Rect(0, 0, cropDipW, cropDipH));
        }

        var composed = new RenderTargetBitmap(cropW, cropH, 96.0 * scale, 96.0 * scale, PixelFormats.Pbgra32);
        composed.Render(dv);
        composed.Freeze();
        SavePng(composed, outPath);
        return (cropW, cropH);
    }

    private static void SavePng(BitmapSource bmp, string path)
    {
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(bmp));
        using var fs = File.Create(path);
        enc.Save(fs);
    }

    private static SettingsBridge CreateTestBridge(AppConfig cfg, Action onOpenWhatsNew) => new()
    {
        Config = cfg,
        ToggleExpanded = () => { },
        Exit = () => { },
        ResetPosition = () => { },
        OpenClipboardShelf = () => { },
        OpenFilesShelf = () => { },
        OpenWhatsNew = onOpenWhatsNew,
        SetDotMode = v => cfg.DotMode = v,
        SetDotClickOnly = v => cfg.DotClickOnly = v,
        SetHoverAutoExpand = v => cfg.HoverAutoExpand = v,
        SetChristmasHatEnabled = v => cfg.ChristmasHatEnabled = v,
        SetMedia = v => cfg.MediaEnabled = v,
        SetAirPodsEnabled = v => cfg.AirPodsEnabled = v,
        SetShelfEnabled = v => cfg.ShelfEnabled = v,
        IsProviderEnabled = _ => true,
        SetProviderEnabled = (_, _) => { },
        SetPulse = v => cfg.PulseEnabled = v,
        SetAirPodsEarDetection = v => cfg.AirPodsEarDetection = v,
        SetLyrics = v => cfg.LyricsEnabled = v,
        SetLyricTranslation = v => cfg.LyricTranslation = v,
        SetLyricOffset = v => cfg.LyricOffsetMs = v,
        SetLyricOffsetHeadphone = v => cfg.LyricOffsetHeadphoneMs = v,
        SetLyricAutoLatencyEnabled = v => cfg.LyricAutoLatencyEnabled = v,
        SetWeather = v => cfg.WeatherEnabled = v,
        SetLocation = (lat, lon, reg) => { cfg.Latitude = lat; cfg.Longitude = lon; cfg.WeatherRegion = reg; },
        HotkeyLabel = _ => string.Empty,
        SetHotkey = (_, spec) => spec,
        SubscribeHotkeyFired = _ => { },
        UnsubscribeHotkeyFired = _ => { },
        SetAutoStart = _ => true,
        AutoStartEnabled = () => false,
        SetStartMenu = _ => true,
        StartMenuRegistered = () => false,
        OpenConfigFolder = () => { },
        Providers =
        [
            new ProviderToggle("power", "电源", _ => { }),
            new ProviderToggle("volume", "音量", _ => { }),
        ],
    };

    private static void StepUntilSettled(IslandWindow win, int maxFrames = 240, double dt = 0.016)
    {
        for (var i = 0; i < maxFrames && win.IsRenderHooked; i++)
            win.StepRenderFrameForTest(dt);
        win.StepRenderFrameForTest(0.0);
        FlushUi(DispatcherPriority.Background);
    }

    private static void FlushUi(DispatcherPriority priority)
    {
        var frame = new DispatcherFrame();
        Dispatcher.CurrentDispatcher.BeginInvoke(priority, new Action(() => frame.Continue = false));
        Dispatcher.PushFrame(frame);
    }

    private static bool RunSta(Func<bool> body)
    {
        var result = false;
        Exception? error = null;
        var thread = new Thread(() =>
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
                error = ex;
            }
            finally
            {
                Dispatcher.CurrentDispatcher.InvokeShutdown();
            }
        });
        thread.IsBackground = true;
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join(TimeSpan.FromSeconds(60));
        if (error is not null)
        {
            Console.WriteLine($"  ✗ STA 异常：{error}");
            return false;
        }
        return result;
    }
}
