using System;
using System.Windows;
using Shima.Contracts;
using Shima.Core;
using Shima.Rendering;

namespace Shima;

public partial class IslandWindow
{
    private bool _trackSceneTrackMatched;
    private TrackSceneFrameState _trackSceneLastFrame;
    private TimeSpan _trackSceneClockBasePos;
    private TimeSpan _trackSceneClockLastSamplePos;
    private TimeSpan _trackSceneDisplayedPos;
    private long _trackSceneClockBaseMs;
    private bool _trackSceneClockInitialized;
    private double? _trackSceneTestTimeSeconds;
    private double _trackSceneEnterProgress;
    private bool _trackSceneNeedsEntrySpring;

    private const double TrackSceneEnterFadeSeconds = 0.24;

    internal static bool HasTrackScene(IslandActivity? activity)
        => activity is not null
            && string.Equals(activity.ProviderId, MediaViewId, StringComparison.Ordinal)
            && TrackSceneTimeline.Matches(
                activity.Title,
                activity.Subtitle,
                activity.AlbumTitle,
                activity.TrackDuration);

    private bool CanDisplayTrackSceneNow()
        => _trackSceneTrackMatched
            && !_isClosed
            && !MotionPreferences.IsReducedMotion
            && !_expanded
            && !_welcomeActive
            && !_updateBannerActive
            && !_bootGreetingActive
            && !_whatsNewPromptActive
            // The frame loop also drives the size springs. A foreground plugin owns them
            // even while the scheduler keeps supplying media samples in the background.
            && !_pluginPeekActive
            && !PluginCardOpen
            && _shelfMode is null
            && !_airpodsActive
            && !IsAgyQuotaCardVisible
            && !IsRecentMediaCardVisible
            && ComputeState() == IslandVisualState.Pill;

    internal bool IsTrackSceneOverrideActive => CanDisplayTrackSceneNow() && _trackSceneLastFrame.IsOverrideActive;
    private bool IsTrackSceneAnimating => IsTrackSceneOverrideActive
        && (_activity?.IsPlaying == true || _trackSceneTestTimeSeconds.HasValue || _trackSceneEnterProgress < 0.999);

    internal bool IsTrackSceneActiveForTest => IsTrackSceneOverrideActive;
    internal TrackSceneFrameState TrackSceneFrameForTest => _trackSceneLastFrame;
    internal double TrackSceneEnterProgressForTest => _trackSceneEnterProgress;
    internal double TrackSceneCurrentPillHeightForTest => _height.Current;

    internal void ForceTrackSceneTimeForTest(double? songSeconds)
    {
        _trackSceneTestTimeSeconds = songSeconds;
        if (songSeconds is { } t && _trackSceneTrackMatched)
        {
            _trackSceneDisplayedPos = TimeSpan.FromSeconds(Math.Max(0.0, t));
            _trackSceneClockBasePos = _trackSceneDisplayedPos;
            _trackSceneClockInitialized = true;
            _trackSceneEnterProgress = 1.0;
            _trackSceneNeedsEntrySpring = false;
            _trackSceneLastFrame = TrackSceneTimeline.EvaluateFrame(t, _activity?.TrackDuration?.TotalSeconds);
            ApplyState(animate: false);
            ApplyTrackScene(1.0);
        }
        else if (songSeconds is null)
        {
            HandleTrackSceneOnActivity(_activity);
            ApplyState(animate: false);
        }
    }

    private (double Width, double Height, double Radius) GetActiveTrackScenePillSize()
    {
        var f = _trackSceneLastFrame;
        if (!f.IsOverrideActive) return (PillMinWidth, PillHeight, PillRadius);
        var scale = f.Phase == TrackScenePhase.Phrase ? f.BeatScale : 1.0;
        return (f.PillWidth * scale, f.PillHeight * scale, f.PillRadius * scale);
    }

    private void HandleTrackSceneOnActivity(IslandActivity? activity)
    {
        var matched = HasTrackScene(activity);
        if (!matched)
        {
            if (_trackSceneTrackMatched)
            {
                _trackSceneTrackMatched = false;
                _trackSceneClockInitialized = false;
                _trackSceneTestTimeSeconds = null;
                FinishTrackScene(releaseFrames: true);
            }
            return;
        }

        var newlyMatched = !_trackSceneTrackMatched;
        _trackSceneTrackMatched = true;
        SyncTrackSceneClockFromSample(activity!, forceSnap: !_trackSceneClockInitialized);
        var songSec = _trackSceneTestTimeSeconds ?? _trackSceneDisplayedPos.TotalSeconds;
        var frame = TrackSceneTimeline.EvaluateFrame(songSec, activity!.TrackDuration?.TotalSeconds);
        var wasOverride = _trackSceneLastFrame.IsOverrideActive;
        _trackSceneLastFrame = frame;

        if (CanDisplayTrackSceneNow() && frame.IsOverrideActive)
        {
            if (newlyMatched || !wasOverride)
            {
                // 初次切入或由常规胶囊接管时，走平滑弹簧展开与 0.24s 交叉淡入，兼容切歌转场、零硬切闪黑
                _trackSceneEnterProgress = _trackSceneTestTimeSeconds.HasValue ? 1.0 : 0.0;
                _trackSceneNeedsEntrySpring = !_trackSceneTestTimeSeconds.HasValue;
            }
            if (frame.Phase is TrackScenePhase.Title or TrackScenePhase.Label)
                TrackSceneAssets.PreloadVideoFramesAsync();

            FinishArtistIntro(reapplyState: false);
            FinishEcho();
            FinishKineticTitleToLyric();
            FinishRoseExit(restoreCompactVisuals: false);
            _roseMix.SnapTo(0);
            _instrumentalMix.SnapTo(0);
            HookRender();
        }
        else if (wasOverride)
        {
            FinishTrackScene(releaseFrames: frame.Phase is TrackScenePhase.Normal or TrackScenePhase.End);
        }
    }

    private void SyncTrackSceneClockFromSample(IslandActivity sample, bool forceSnap)
    {
        if (_trackSceneTestTimeSeconds.HasValue) return;
        var pos = sample.TrackPosition ?? sample.LyricPosition;
        var nowMs = NowMs();
        var rate = double.IsFinite(sample.PlaybackRate) ? Math.Clamp(sample.PlaybackRate, 0.25, 4.0) : 1.0;

        if (forceSnap || !_trackSceneClockInitialized || !sample.IsPlaying)
        {
            _trackSceneClockInitialized = true;
            _trackSceneClockBasePos = pos;
            _trackSceneClockLastSamplePos = pos;
            _trackSceneDisplayedPos = pos;
            _trackSceneClockBaseMs = nowMs;
            return;
        }

        if (_trackSceneClockLastSamplePos != pos)
        {
            var predExtra = Math.Clamp(nowMs - _trackSceneClockBaseMs, 0L, 450L);
            var predicted = _trackSceneClockBasePos + TimeSpan.FromMilliseconds(predExtra * rate);
            var driftMs = (pos - predicted).TotalMilliseconds;
            if (Math.Abs(driftMs) > 300.0)
            {
                _trackSceneClockBasePos = pos;
                _trackSceneDisplayedPos = pos;
            }
            else
            {
                var blended = predicted + TimeSpan.FromMilliseconds(driftMs * 0.65);
                if (blended < _trackSceneDisplayedPos) blended = _trackSceneDisplayedPos;
                _trackSceneClockBasePos = blended;
            }
            _trackSceneClockLastSamplePos = pos;
            _trackSceneClockBaseMs = nowMs;
        }
    }

    private void StepTrackScene(double dt)
    {
        if (!_trackSceneTrackMatched) return;

        var sample = _scheduler?.Peek() ?? _activity;
        if (sample is null || !HasTrackScene(sample))
        {
            _trackSceneTrackMatched = false;
            _trackSceneClockInitialized = false;
            FinishTrackScene(releaseFrames: true);
            return;
        }

        if (!CanDisplayTrackSceneNow())
        {
            if (TrackScene.Visibility == Visibility.Visible || TrackSceneGlowOverlay.Visibility == Visibility.Visible)
                FinishTrackScene(releaseFrames: false);
            return;
        }

        SyncTrackSceneClockFromSample(sample, forceSnap: false);

        double songSec;
        if (_trackSceneTestTimeSeconds is { } forcedSec)
        {
            songSec = forcedSec;
        }
        else if (sample.IsPlaying)
        {
            var rate = double.IsFinite(sample.PlaybackRate) ? Math.Clamp(sample.PlaybackRate, 0.25, 4.0) : 1.0;
            var extraMs = Math.Clamp(NowMs() - _trackSceneClockBaseMs, 0L, 650L);
            var smooth = _trackSceneClockBasePos + TimeSpan.FromMilliseconds(extraMs * rate);
            if (smooth < _trackSceneDisplayedPos) smooth = _trackSceneDisplayedPos;
            _trackSceneDisplayedPos = smooth;
            songSec = smooth.TotalSeconds;
        }
        else
        {
            songSec = _trackSceneDisplayedPos.TotalSeconds;
        }

        var prevPhase = _trackSceneLastFrame.Phase;
        var prevOverride = _trackSceneLastFrame.IsOverrideActive;
        var frame = TrackSceneTimeline.EvaluateFrame(songSec, sample.TrackDuration?.TotalSeconds);
        _trackSceneLastFrame = frame;

        if (!frame.IsOverrideActive)
        {
            if (prevOverride)
            {
                FinishTrackScene(releaseFrames: true);
                ApplyState(animate: true);
            }
            return;
        }

        if (!prevOverride)
        {
            _trackSceneEnterProgress = _trackSceneTestTimeSeconds.HasValue ? 1.0 : 0.0;
            _trackSceneNeedsEntrySpring = !_trackSceneTestTimeSeconds.HasValue;
        }

        if (frame.Phase is TrackScenePhase.Title or TrackScenePhase.Label)
            TrackSceneAssets.PreloadVideoFramesAsync();

        if (!prevOverride || prevPhase != frame.Phase)
        {
            if (prevPhase == TrackScenePhase.Phrase && frame.Phase != TrackScenePhase.Phrase)
                TrackSceneAssets.ReleaseVideoFrames();
            ApplyState(animate: true);
        }

        if (!_trackSceneTestTimeSeconds.HasValue && _trackSceneEnterProgress < 1.0 && dt > 0.0)
            _trackSceneEnterProgress = Math.Min(1.0, _trackSceneEnterProgress + (dt / TrackSceneEnterFadeSeconds));

        var (tw, th, tr) = GetActiveTrackScenePillSize();
        var maxCap = PillMaxWidth;
        if (_split.Target > 0.01)
        {
            var winHalf = (CurrentWindowWidth / 2.0) - 8.0;
            maxCap = Math.Min(maxCap, Math.Max(PillMinWidth, (winHalf - SplitGap - Math.Max(SplitDotSize, _splitWidth.Target)) * 2.0));
        }
        var clampedW = Math.Min(tw, maxCap);

        // 进场阶段（Clock / End 从常规 40px 胶囊展开时）保留弹簧平滑过渡，不再首帧 SnapTo 硬撑导致切歌快照悬空；
        // 进入精确曲线阶段（Title/Label 右滑平行与 Phrase 节拍律动）且进场弹簧收敛后，再逐帧锁定曲线尺寸。
        var isCurveDrivenPhase = frame.Phase is TrackScenePhase.Title or TrackScenePhase.Label or TrackScenePhase.Phrase;
        if (_trackSceneNeedsEntrySpring)
        {
            _width.SetTarget(clampedW);
            _height.SetTarget(th);
            _radius.SetTarget(tr);
            if (Math.Abs(_width.Current - clampedW) < 1.0
                && Math.Abs(_height.Current - th) < 0.8
                && Math.Abs(_radius.Current - tr) < 0.8)
            {
                _trackSceneNeedsEntrySpring = false;
            }
        }
        else if (isCurveDrivenPhase || _trackSceneTestTimeSeconds.HasValue)
        {
            _width.SnapTo(clampedW);
            _height.SnapTo(th);
            _radius.SnapTo(tr);
        }
        else
        {
            _width.SetTarget(clampedW);
            _height.SetTarget(th);
            _radius.SetTarget(tr);
        }
    }

    private void ApplyTrackScene(double compact)
    {
        if (!IsTrackSceneOverrideActive || compact <= 0.01)
        {
            if (TrackScene.Visibility == Visibility.Visible)
            {
                TrackScene.Opacity = 0;
                TrackScene.Visibility = Visibility.Collapsed;
                TrackScene.Reset();
            }
            if (TrackSceneGlowOverlay.Visibility == Visibility.Visible)
            {
                TrackSceneGlowOverlay.Opacity = 0;
                TrackSceneGlowOverlay.Visibility = Visibility.Collapsed;
                TrackSceneGlowOverlay.Reset();
            }
            if (TrackSceneScale.ScaleX != 1.0) TrackSceneScale.ScaleX = 1.0;
            if (TrackSceneScale.ScaleY != 1.0) TrackSceneScale.ScaleY = 1.0;
            return;
        }

        var f = _trackSceneLastFrame;
        var enterAlpha = TrackSceneTimeline.SmoothStep(_trackSceneEnterProgress);
        if (TrackScene.Visibility != Visibility.Visible)
            TrackScene.Visibility = Visibility.Visible;
        SetOpacityIfChanged(TrackScene, compact * enterAlpha);

        var sc = f.Phase == TrackScenePhase.Phrase ? f.BeatScale : 1.0;
        if (Math.Abs(TrackSceneScale.ScaleX - sc) > 1e-4)
        {
            TrackSceneScale.ScaleX = sc;
            TrackSceneScale.ScaleY = sc;
        }

        TrackScene.UpdateState(f, _lightSurface.Current, GetPixelsPerDip(), _activity?.Artwork);

        if (f.Phase == TrackScenePhase.Phrase)
        {
            if (TrackSceneGlowOverlay.Visibility != Visibility.Visible)
                TrackSceneGlowOverlay.Visibility = Visibility.Visible;
            var splitHide = 1.0 - Math.Clamp(_split.Current * 4.0, 0.0, 1.0);
            SetOpacityIfChanged(TrackSceneGlowOverlay, compact * enterAlpha * ContentLayers.Opacity * splitHide);
            TrackSceneGlowOverlay.UpdateState(f.PhraseAge, f.BeatScale, 0.0);
        }
        else if (TrackSceneGlowOverlay.Visibility == Visibility.Visible)
        {
            TrackSceneGlowOverlay.Opacity = 0;
            TrackSceneGlowOverlay.Visibility = Visibility.Collapsed;
            TrackSceneGlowOverlay.Reset();
        }

        // 进场期常规胶囊元素与 TrackScene 交叉淡出；发光台词末尾 0.55s平滑淡入回常规态
        var exitNormal = f.Phase == TrackScenePhase.Phrase ? f.NormalFadeIn : 0.0;
        var normalOpacity = Math.Max(1.0 - enterAlpha, exitNormal);
        SetOpacityIfChanged(CompactArt, normalOpacity);
        SetOpacityIfChanged(CompactTextSlot, normalOpacity);
        SetOpacityIfChanged(Spectrum, normalOpacity);
    }

    private void FinishTrackScene(bool releaseFrames)
    {
        _trackSceneLastFrame = default;
        _trackSceneEnterProgress = 0.0;
        _trackSceneNeedsEntrySpring = false;
        if (TrackScene.Visibility == Visibility.Visible)
        {
            TrackScene.Opacity = 0;
            TrackScene.Visibility = Visibility.Collapsed;
            TrackScene.Reset();
        }
        if (TrackSceneGlowOverlay.Visibility == Visibility.Visible)
        {
            TrackSceneGlowOverlay.Opacity = 0;
            TrackSceneGlowOverlay.Visibility = Visibility.Collapsed;
            TrackSceneGlowOverlay.Reset();
        }
        if (TrackSceneScale.ScaleX != 1.0) TrackSceneScale.ScaleX = 1.0;
        if (TrackSceneScale.ScaleY != 1.0) TrackSceneScale.ScaleY = 1.0;

        if (!IsArtistIntroActive && _roseMix.Current <= 0.001 && _roseMix.Target <= 0.001)
        {
            SetOpacityIfChanged(CompactArt, 1.0);
            SetOpacityIfChanged(CompactTextSlot, 1.0);
            SetOpacityIfChanged(Spectrum, 1.0);
        }

        if (releaseFrames)
            TrackSceneAssets.ReleaseVideoFrames();
    }
}
