using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Shima.Contracts;
using Shima.Core;
using Shima.Providers;

namespace Shima;

/// <summary>
/// Split 态右侧后台切歌歌名气泡：
/// 当主岛体不在歌曲页面（如锁定在 AGY 额度 / 时钟 / 天气等视图）且后台切到新歌时，
/// 右侧独立气泡弹出约 2.8s 展示新歌歌名（带圆角小封面或音符回落图标），随后丝滑收拢回原右侧气泡（如 AGY 旋转小球）或彻底收起。
/// </summary>
public partial class IslandWindow
{
    private const int MediaBannerDurationMs = 2800;
    private const double MediaBannerFontSize = 11.5;
    private const double MediaBannerMaxTextWidth = 196;
    private const double MediaBannerMinWidth = 68;
    private const double MediaBannerMaxWidth = 250;
    private const double MediaBannerSwapShiftPx = 3.5;

    /// <summary>右侧切歌横幅连续切歌交叉淡化弹簧（~150ms 临界阻尼，注册至 _allSprings）。</summary>
    private readonly SpringValue _mediaBannerSwap = new(1, 680, 52.2);

    /// <summary>右侧切歌横幅异步晚到封面独立淡入弹簧（~160ms 临界阻尼，注册至 _allSprings）。</summary>
    private readonly SpringValue _mediaBannerArtOpacity = new(1, 620, 49.8);

    private MediaSessionProvider? _mediaProvider;
    private long _mediaBindingGeneration;
    private bool _mediaDetached;
    private Action<IslandActivity?>? _mediaActivityChangedHandler;
    private Action<MediaTrackBannerInfo>? _mediaTrackChangedHandler;
    private Action<MediaTrackBannerInfo>? _mediaTrackArtworkHandler;
    private DispatcherTimer? _mediaBannerTimer;

    private bool _mediaBannerActive;
    private bool _mediaBannerDisplayed;
    private bool _mediaBannerSwapActive;
    private double _mediaBannerSwapHostWidth;
    private bool _mediaBannerArtFadeActive;
    private ImageSource? _mediaBannerRenderedArtwork;
    private string _mediaBannerTitle = string.Empty;
    private string _mediaBannerArtist = string.Empty;
    private double _mediaBannerBubbleWidth = SplitDotSize;
    private RectangleGeometry? _mediaBannerClip;
    private double _lastMediaBannerClipW = -1;
    private double _lastMediaBannerClipHostW = -1;

    // ===== 右侧后台听歌律动小球状态（不在音乐页且右侧槽位空闲时出现） =====
    private static readonly float[] IdleMediaSplitSpectrum = [0f, 0f, 0f, 0f, 0f, 0f];
    private bool _mediaPulseEnabled = true;
    private bool _backgroundMediaPlaying;
    private string? _backgroundMediaSourceAppId;
    private Color? _backgroundMediaAccent;
    private bool _mediaPulseDisplayed;
    private bool _mediaPulseHitWired;
    private bool? _mediaPulseOverrideForTest;
    private Color? _mediaPulseAccentOverrideForTest;
    private Color? _lastAppliedMediaSplitAccent;
    private bool _mediaSplitAccentInitialized;
    private bool _agyOrbMusicAuraActive;
    private bool _agyOrbAuraPaletteInitialized;
    private Color? _lastAgyOrbAuraPrimary;
    private Color? _lastAgyOrbAuraSecondary;
    private bool _lastAgyOrbAuraLight;
    private bool _agyOrbAuraSnapshotLockedForTest;

    /// <summary>当前主岛体是否正展示歌曲页面（处于歌曲页时主胶囊已自带切歌驻留，无需在右侧重复弹歌名）。</summary>
    private bool IsOnMediaView =>
        string.Equals(_activity?.ProviderId, "media", StringComparison.Ordinal)
        && _shelfMode is null
        && !_airpodsActive
        && !_agyQuotaDemoActive
        && !_pluginPeekActive
        && !PluginCardOpen;

    /// <summary>右侧切歌歌名横幅逻辑上是否处于 2.8s 激活期。</summary>
    internal bool IsMediaBannerActive => _mediaBannerActive;

    /// <summary>右侧切歌歌名横幅图层当前是否仍在展示（含淡出尾段）。</summary>
    internal bool IsMediaBannerDisplayed => _mediaBannerDisplayed;

    /// <summary>右侧切歌横幅连续切歌交叉淡化是否正在运行。</summary>
    internal bool IsMediaBannerSwapActive => _mediaBannerSwapActive;

    /// <summary>右侧切歌横幅晚到封面独立淡入是否正在运行。</summary>
    internal bool IsMediaBannerArtFadeActive => _mediaBannerArtFadeActive;

    /// <summary>右侧切歌歌名横幅当前展示的歌名文本。</summary>
    internal string MediaBannerText => MediaSplitBannerText.Text;

    /// <summary>右侧切歌歌名横幅按歌名实测出的目标气泡宽度（DIP）。</summary>
    internal double MediaBannerBubbleWidth => _mediaBannerBubbleWidth;

    /// <summary>右侧后台听歌律动小球当前是否处于显示态。</summary>
    internal bool IsMediaPulseOrbDisplayed => _mediaPulseDisplayed;

    /// <summary>测试辅助：暴露后台律动小球需求判据。</summary>
    internal bool ShouldWantMediaPulseNowForTest => ShouldWantMediaPulseNow();

    /// <summary>右侧后台听歌律动小球内的频谱控件（供离线截图与几何测试读取）。</summary>
    internal Rendering.SpectrumBars MediaSplitSpectrumBars => MediaSplitSpectrum;

    /// <summary>右侧 Agent 运行球内的背景音乐融合层（琉璃光球 + 环轨共振丝弦，供测试验证与 2× 渲染）。</summary>
    internal Rendering.AgyOrbMusicAura AgyOrbMusicAuraView => AgyOrbMusicAura;

    /// <summary>Agent 运行球当前是否处于背景音乐融合律动激活态。</summary>
    internal bool IsAgyOrbMusicAuraActive => _agyOrbMusicAuraActive;

    /// <summary>由 App 同步音乐与频谱总开关：关掉频谱或音乐模块时同步收回右侧律动小球。</summary>
    public void SetMediaPulseEnabled(bool enabled)
    {
        if (_mediaPulseEnabled == enabled) return;
        _mediaPulseEnabled = enabled;
        SyncMediaSplitPulseState();
    }

    /// <summary>由 App 在第二阶段后台初始化时注入媒体 Provider，监听后台切歌与播放状态（传 null 解绑）。</summary>
    public void BindMedia(MediaSessionProvider? provider)
    {
        UnbindMedia();
        if (provider is null || _isClosed) return;

        _mediaProvider = provider;
        _mediaDetached = false;
        var binding = _mediaBindingGeneration;
        void Post(Action action)
        {
            if (_isClosed) return;
            Dispatcher.BeginInvoke(() =>
            {
                // 即使同一个 Provider 被重新绑定，也不能消费上次排队的切歌和封面。
                if (!_isClosed && binding == _mediaBindingGeneration) action();
            });
        }

        _mediaActivityChangedHandler = activity => Post(() => OnBackgroundMediaActivityChanged(activity));
        _mediaTrackChangedHandler = info => Post(() => OnMediaTrackChanged(info));
        _mediaTrackArtworkHandler = info => Post(() => OnMediaTrackArtworkUpdated(info));

        provider.ActivityChanged += _mediaActivityChangedHandler;
        provider.TrackChanged += _mediaTrackChangedHandler;
        provider.TrackArtworkUpdated += _mediaTrackArtworkHandler;
        EnsureMediaSplitPulseHitWired();

        if (_scheduler?.CurrentOf(MediaViewId) is { } existing)
            OnBackgroundMediaActivityChanged(existing);
    }

    private void UnbindMedia()
    {
        _mediaBindingGeneration++;
        _mediaDetached = true;
        StopMediaBannerTimer();
        if (_mediaProvider is not null)
        {
            if (_mediaActivityChangedHandler is not null)
                _mediaProvider.ActivityChanged -= _mediaActivityChangedHandler;
            if (_mediaTrackChangedHandler is not null)
                _mediaProvider.TrackChanged -= _mediaTrackChangedHandler;
            if (_mediaTrackArtworkHandler is not null)
                _mediaProvider.TrackArtworkUpdated -= _mediaTrackArtworkHandler;
        }

        _mediaActivityChangedHandler = null;
        _mediaTrackChangedHandler = null;
        _mediaTrackArtworkHandler = null;
        _mediaProvider = null;
        _backgroundMediaPlaying = false;
        _backgroundMediaSourceAppId = null;
        OnEdgeInteractionChanged();
        _backgroundMediaAccent = null;
        if (_isMusicSeeking) CancelMusicSeek();

        var hadSplit = _mediaBannerActive || _mediaBannerDisplayed || _mediaPulseDisplayed;
        _mediaBannerActive = _mediaBannerDisplayed = false;
        _mediaBannerTitle = MediaSplitBannerText.Text = string.Empty;
        _mediaBannerArtist = string.Empty;
        _mediaBannerBubbleWidth = SplitDotSize;
        _mediaBannerOpacity.SnapTo(0);
        EndMediaBannerSwapTransition();
        ApplyMediaBannerIcon(null, animateFadeIn: false);
        MediaSplitBannerHost.Opacity = 0;
        MediaSplitBannerHost.Clip = _mediaBannerClip = null;
        _lastMediaBannerClipW = _lastMediaBannerClipHostW = -1;

        _mediaPulseDisplayed = false;
        _mediaPulseOpacity.SnapTo(0);
        MediaSplitSpectrum.Opacity = 0;
        SetSenseHitTargetActive(MediaSplitPulseHitTarget, false);

        _agyOrbMusicAuraActive = false;
        _agyOrbAuraSnapshotLockedForTest = false;
        AgyOrbMusicAura.Reset();
        AgyOrbMusicAura.Opacity = 0;
        if (!_isClosed && hadSplit) ApplyState(animate: true);
    }

    private void EnsureMediaSplitPulseHitWired()
    {
        if (_mediaPulseHitWired) return;
        _mediaPulseHitWired = true;

        MediaSplitPulseHitTarget.MouseLeftButtonDown += (_, e) => e.Handled = true;
        MediaSplitPulseHitTarget.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            SwitchToMusicFromSplitPulseOrb();
        };
    }

    private void SwitchToMusicFromSplitPulseOrb()
    {
        if (_isClosed || !_mediaPulseDisplayed) return;
        SwitchToMusicCore(respectLockedView: false);
        if (_scheduler is not null
            && !string.Equals(_scheduler.Peek()?.ProviderId, MediaViewId, StringComparison.Ordinal)
            && _scheduler.CurrentOf(MediaViewId) is not null)
        {
            // 仅传 providerId 而不传静态快照，避免把歌词冻住在该刻的文本上
            _scheduler.Pin(MediaViewId, peek: null);
        }
    }

    private void TryShowFreshPlaybackMediaBanner()
    {
        if (_isClosed || ComputeState() != IslandVisualState.Pill || IsOnMediaView)
            return;

        if (_scheduler?.CurrentOf(MediaViewId) is not { } mediaAct
            || string.IsNullOrWhiteSpace(mediaAct.Title))
            return;

        TriggerMediaBanner(new MediaTrackBannerInfo(
            mediaAct.Title,
            mediaAct.Subtitle ?? string.Empty,
            mediaAct.Artwork,
            mediaAct.AccentColor));
    }

    private void OnBackgroundMediaActivityChanged(IslandActivity? activity)
    {
        if (_isClosed) return;

        var playing = activity?.IsPlaying == true;
        var accent = activity?.AccentColor;
        var changed = _backgroundMediaPlaying != playing || _backgroundMediaAccent != accent;
        var sourceChanged = !string.Equals(_backgroundMediaSourceAppId, activity?.SourceAppId, StringComparison.OrdinalIgnoreCase);
        _backgroundMediaPlaying = playing;
        _backgroundMediaSourceAppId = activity?.SourceAppId;
        _backgroundMediaAccent = accent;
        // A pinned clock keeps winning when playback moves from a browser to a music
        // player. Both may be playing with the same (or no) artwork accent.
        if (changed || (_edgeHideBrowser && sourceChanged)) OnEdgeInteractionChanged();

        if (changed)
            SyncMediaSplitPulseState();
        else if (_agyOrbMusicAuraActive || _mediaPulseDisplayed)
        {
            // 同封面色但切到花譜 / 初音 / 纯音乐等主题曲目时，仍需同步刷新双色主题
            if (_mediaPulseDisplayed) ApplyMediaSplitSpectrumAccent();
            if (_agyOrbMusicAuraActive || AgyOrbMusicAura.IsVisualActive) ApplyAgyOrbMusicAuraPalette();
        }
    }

    private bool ResolveBackgroundMediaPlaying()
    {
        if (_mediaPulseOverrideForTest is { } forced) return forced;
        if (_mediaDetached || !_mediaPulseEnabled) return false;
        if (_scheduler?.CurrentOf(MediaViewId) is { } current)
            return current.IsPlaying;
        return _backgroundMediaPlaying;
    }

    /// <summary>检测当前是否正在播歌（含主岛体正在展示歌词/音乐页与后台听歌两种情形），专供右侧悬浮气泡音乐融合层使用。</summary>
    private bool ResolveActiveOrBackgroundMediaPlaying()
    {
        if (_mediaPulseOverrideForTest is { } forced) return forced;
        if (_mediaDetached || !_mediaPulseEnabled) return false;
        if (_activity is not null && string.Equals(_activity.ProviderId, MediaViewId, StringComparison.Ordinal))
            return _activity.IsPlaying;
        if (_scheduler?.CurrentOf(MediaViewId) is { } current)
            return current.IsPlaying;
        return _backgroundMediaPlaying;
    }

    /// <summary>独立于频谱脉冲开关的后台播放检测，专供艺人开场去重判断使用。</summary>
    private bool ResolveActualBackgroundMediaPlaying()
    {
        if (_mediaDetached) return false;
        if (_scheduler?.CurrentOf(MediaViewId) is { } current)
            return current.IsPlaying;
        return _backgroundMediaPlaying;
    }

    private Color? ResolveBackgroundMediaAccent()
    {
        if (_mediaPulseAccentOverrideForTest is { } forced) return forced;
        if (_activity is not null
            && string.Equals(_activity.ProviderId, MediaViewId, StringComparison.Ordinal)
            && _activity.AccentColor is { } activeAccent)
        {
            return activeAccent;
        }
        if (_scheduler?.CurrentOf(MediaViewId) is { } current && current.AccentColor is { } c)
            return c;
        return _backgroundMediaAccent;
    }

    private void ApplyMediaSplitSpectrumAccent(bool force = false)
    {
        Color? resolved;
        if (_mediaPulseAccentOverrideForTest is { } forcedAccent)
        {
            resolved = _lightSurface.Current <= 0.5 ? forcedAccent : AdjustAccentForLightSurface(forcedAccent);
        }
        else
        {
            resolved = ResolveSpectrumAccentForTheme(
                ResolveBackgroundMediaAccent(),
                ResolveActiveOrBackgroundMediaActivity(),
                allowInstrumentalGold: false);
        }
        if (!force && _mediaSplitAccentInitialized && _lastAppliedMediaSplitAccent == resolved)
            return;

        _mediaSplitAccentInitialized = true;
        _lastAppliedMediaSplitAccent = resolved;
        MediaSplitSpectrum.SetAccent(resolved);
    }

    private (Color? Primary, Color? Secondary) ResolveAgyOrbMusicAuraColors()
    {
        var t = Math.Clamp(_lightSurface.Current, 0.0, 1.0);
        if (_mediaPulseAccentOverrideForTest is { } forcedAccent)
        {
            var resolved = t <= 0.5 ? forcedAccent : AdjustAccentForLightSurface(forcedAccent);
            return (resolved, null);
        }

        var target = ResolveActiveOrBackgroundMediaActivity();
        if (target is not null && string.Equals(target.ProviderId, MediaViewId, StringComparison.Ordinal))
        {
            var artistKind = ResolveArtistIntroKind(target.Title, target.Subtitle);
            if (artistKind == ArtistIntroKind.Kaf)
            {
                return (
                    LerpColor(Color.FromRgb(0xFF, 0xB8, 0xD9), Color.FromRgb(0xC8, 0x37, 0x71), t),
                    LerpColor(Color.FromRgb(0xD8, 0x92, 0xFF), Color.FromRgb(0x84, 0x3E, 0xC6), t));
            }
            if (artistKind == ArtistIntroKind.Miku)
            {
                return (
                    LerpColor(Color.FromRgb(0x7A, 0xDA, 0xFF), Color.FromRgb(0x0E, 0x74, 0xB8), t),
                    LerpColor(Color.FromRgb(0x5E, 0xEA, 0xD4), Color.FromRgb(0x0F, 0x94, 0x88), t));
            }
        }

        return (ResolveSpectrumAccentForTheme(ResolveBackgroundMediaAccent(), target, allowInstrumentalGold: false), null);
    }

    private void ApplyAgyOrbMusicAuraPalette(bool force = false)
    {
        var isLight = _lightSurface.Current > 0.5;
        var (primary, secondary) = ResolveAgyOrbMusicAuraColors();
        if (!force
            && _agyOrbAuraPaletteInitialized
            && _lastAgyOrbAuraLight == isLight
            && _lastAgyOrbAuraPrimary == primary
            && _lastAgyOrbAuraSecondary == secondary)
        {
            return;
        }

        _agyOrbAuraPaletteInitialized = true;
        _lastAgyOrbAuraLight = isLight;
        _lastAgyOrbAuraPrimary = primary;
        _lastAgyOrbAuraSecondary = secondary;
        AgyOrbMusicAura.SetLightSurface(isLight);
        AgyOrbMusicAura.SetPalette(primary, secondary);
    }

    private void SyncMediaSplitPulseState()
    {
        if (_isClosed) return;

        if (_mediaPulseDisplayed)
            ApplyMediaSplitSpectrumAccent();
        if (_agyOrbMusicAuraActive || AgyOrbMusicAura.IsVisualActive)
            ApplyAgyOrbMusicAuraPalette();

        var wantPulse = ShouldWantMediaPulseNow();
        var (wantSplitAura, wantAuraMode, _, wantAuraHaloRadius) = EvaluateSplitMusicAuraNow();
        var synced = wantPulse == (_mediaPulseDisplayed && _mediaPulseOpacity.Target > 0.5 && _split.Target > 0.5)
            && wantSplitAura == _agyOrbMusicAuraActive
            && (!wantSplitAura
                || (wantAuraMode == AgyOrbMusicAura.Mode
                    && Math.Abs(wantAuraHaloRadius - AgyOrbMusicAura.HaloRadius) < 0.01));
        if (!synced)
        {
            ApplyState(animate: true);
        }
        else if ((wantPulse && !_renderHooked && IsMediaSplitPulsing)
            || (wantSplitAura && !_renderHooked && (IsAgyAnimating || IsSplitMusicAuraAnimating)))
        {
            HookRender();
        }
    }

    /// <summary>
    /// 统一裁决右侧全部悬浮气泡是否叠加音乐融合层（始终启用，覆盖歌词/音乐页、其他栏、展开卡片与灵动点态，仅在右侧确有非音频条悬浮元素时生效）：
    /// - Agent 运行圆球/预警胶囊 → FullOrb（完整琉璃光球 + r=8.6 内环共振丝弦）；
    /// - 其他 32×32 圆形悬浮球（AirPods/蓝牙摘戴、音量/静音、电源、剪贴板、受限网络、麦克风静音轻提示、单点隐私）→ OrbHalo（琉璃光球 + 外圈共振丝弦）；
    /// - 全部右侧宽胶囊（Wi-Fi/No Wi-Fi、U 盘 in/out、整点/自定义报时、电量/大小写/麦克风/亮度/下载/省电/插件通知、后台切歌横幅、AGY/Codex 模型横幅、固定插件微胶囊与双/三点隐私胶囊）→ CapsulePerimeter（双翼琉璃光潮 + 跑道周缘共振丝弦）；
    /// - 若右侧本身已是独立 6 条音频频谱球（wantMediaPulse）或无悬浮元素，则不叠加额外光球/丝弦，亦绝不凭空生成气泡。
    /// </summary>
    private (bool Active, Rendering.AgyOrbMusicAuraMode Mode, double IntensityScale, double HaloRadius) ResolveSplitMusicAuraSpec(
        bool specialBanner,
        bool wantTransient,
        bool wantHintGlyph,
        bool wantPrivacy,
        PrivacyStatus effectivePrivacy,
        bool wantMilestoneBanner,
        bool wantMediaBanner,
        bool wantAgyBanner,
        bool wantAgySpinner,
        bool wantMediaPulse,
        bool showPluginSplit)
    {
        const double defaultHalo = Rendering.AgyOrbMusicAura.DefaultHaloRadius;

        if (!_backgroundMusicOrbEnabled
            || MotionPreferences.IsReducedMotion
            || specialBanner
            || !ResolveActiveOrBackgroundMediaPlaying())
        {
            return (false, Rendering.AgyOrbMusicAuraMode.FullOrb, 1.0, defaultHalo);
        }

        if (wantTransient)
        {
            return _transientVisualKind switch
            {
                TransientVisualKind.WifiLiquidPill => (
                    true,
                    Rendering.AgyOrbMusicAuraMode.CapsulePerimeter,
                    WifiLiquidPill.IsAnimating ? 0.46 : 0.72,
                    defaultHalo),
                TransientVisualKind.TextPill => (
                    true,
                    Rendering.AgyOrbMusicAuraMode.CapsulePerimeter,
                    0.82,
                    defaultHalo),
                _ => (
                    true,
                    Rendering.AgyOrbMusicAuraMode.OrbHalo,
                    0.90,
                    defaultHalo),
            };
        }

        if (wantHintGlyph)
            return (true, Rendering.AgyOrbMusicAuraMode.OrbHalo, 0.90, defaultHalo);

        if (wantPrivacy)
        {
            return effectivePrivacy.ActiveCount <= 1
                ? (true, Rendering.AgyOrbMusicAuraMode.OrbHalo, 0.66, Rendering.AgyOrbMusicAura.PrivacyHaloRadius)
                : (true, Rendering.AgyOrbMusicAuraMode.CapsulePerimeter, 0.62, defaultHalo);
        }

        if (wantMilestoneBanner || wantMediaBanner || showPluginSplit)
            return (true, Rendering.AgyOrbMusicAuraMode.CapsulePerimeter, 0.80, defaultHalo);

        if (wantAgyBanner)
            return (true, Rendering.AgyOrbMusicAuraMode.CapsulePerimeter, 0.82, defaultHalo);

        if (wantAgySpinner)
            return (true, Rendering.AgyOrbMusicAuraMode.FullOrb, 1.0, defaultHalo);

        // 右侧本身已是 6 条音频频谱小球时，不再叠加额外琉璃/丝弦融合层
        if (wantMediaPulse)
            return (false, Rendering.AgyOrbMusicAuraMode.FullOrb, 1.0, defaultHalo);

        return (false, Rendering.AgyOrbMusicAuraMode.FullOrb, 1.0, defaultHalo);
    }

    private (bool Active, Rendering.AgyOrbMusicAuraMode Mode, double IntensityScale, double HaloRadius) EvaluateSplitMusicAuraNow()
    {
        var state = ComputeState();
        var specialBanner = _welcomeActive || _updateBannerActive || _bootGreetingActive;
        var effectivePrivacy = EffectivePrivacyStatus;
        var effectiveAgyRunning = ResolveAgyRunning();
        var wantTransient = !specialBanner && _hasTransient
            && (state == IslandVisualState.Pill || IsPrivacyTransient(_transient));
        var muteHintActive = !specialBanner && !wantTransient && IsMuteHintActive;
        var wantHintGlyph = muteHintActive && state != IslandVisualState.Pill;
        var wantPrivacy = !specialBanner && !wantTransient && !muteHintActive && effectivePrivacy.AnyActive;
        var wantMilestone = !specialBanner && !wantTransient && !wantPrivacy && _milestoneBannerActive && !IsViewingMilestoneOwner && state == IslandVisualState.Pill;
        var wantMediaBanner = !specialBanner && !wantTransient && !wantPrivacy && !wantMilestone && _mediaBannerActive && !IsOnMediaView && state == IslandVisualState.Pill;
        var wantAgyBanner = !specialBanner && !wantTransient && !wantPrivacy && !wantMilestone && !wantMediaBanner && effectiveAgyRunning && _agyBannerActive && state == IslandVisualState.Pill;
        var wantAgySpinner = !specialBanner && !wantTransient && !wantPrivacy && !wantMilestone && !wantMediaBanner && effectiveAgyRunning && !wantAgyBanner && state == IslandVisualState.Pill;
        var wantMediaPulse = _backgroundMusicOrbEnabled && !specialBanner && !wantTransient && !wantPrivacy && !wantMilestone && !wantMediaBanner && !wantAgyBanner && !wantAgySpinner && !IsOnMediaView && state == IslandVisualState.Pill && ResolveBackgroundMediaPlaying();
        var wantSplit = wantTransient || wantHintGlyph || wantPrivacy || wantMilestone || wantMediaBanner || wantAgyBanner || wantAgySpinner || wantMediaPulse;
        var showPluginPeek = !specialBanner && _pluginPeekActive && !PluginCardOpen && state == IslandVisualState.Pill;
        var redundantPluginSplit = showPluginPeek && string.Equals(_plugins?.RightId, _pluginPeekId, StringComparison.Ordinal);
        var showPluginSplit = !wantSplit && !specialBanner && !redundantPluginSplit && state == IslandVisualState.Pill && _pluginSplitValue != null;

        return ResolveSplitMusicAuraSpec(
            specialBanner,
            wantTransient,
            wantHintGlyph,
            wantPrivacy,
            effectivePrivacy,
            wantMilestone,
            wantMediaBanner,
            wantAgyBanner,
            wantAgySpinner,
            wantMediaPulse,
            showPluginSplit);
    }

    private bool ShouldWantMediaPulseNow()
    {
        var state = ComputeState();
        var specialBanner = _welcomeActive || _updateBannerActive || _bootGreetingActive;
        var effectivePrivacy = EffectivePrivacyStatus;
        var effectiveAgyRunning = ResolveAgyRunning();
        var wantTransient = !specialBanner && _hasTransient
            && (state == IslandVisualState.Pill || IsPrivacyTransient(_transient));
        var muteHintActive = !specialBanner && !wantTransient && IsMuteHintActive;
        var wantPrivacy = !specialBanner && !wantTransient && !muteHintActive && effectivePrivacy.AnyActive;
        var wantMilestone = !specialBanner && !wantTransient && !wantPrivacy && _milestoneBannerActive && !IsViewingMilestoneOwner && state == IslandVisualState.Pill;
        var wantMediaBanner = !specialBanner && !wantTransient && !wantPrivacy && !wantMilestone && _mediaBannerActive && !IsOnMediaView && state == IslandVisualState.Pill;
        var wantAgyBanner = !specialBanner && !wantTransient && !wantPrivacy && !wantMilestone && !wantMediaBanner && effectiveAgyRunning && _agyBannerActive && state == IslandVisualState.Pill;
        var wantAgySpinner = !specialBanner && !wantTransient && !wantPrivacy && !wantMilestone && !wantMediaBanner && effectiveAgyRunning && !wantAgyBanner && state == IslandVisualState.Pill;

        return _backgroundMusicOrbEnabled
            && !specialBanner
            && !wantTransient
            && !wantPrivacy
            && !wantMilestone
            && !wantMediaBanner
            && !wantAgyBanner
            && !wantAgySpinner
            && !IsOnMediaView
            && state == IslandVisualState.Pill
            && ResolveBackgroundMediaPlaying();
    }

    /// <summary>STA 测试入口：模拟后台听歌状态、封面主色与频谱快照，验证右侧律动小球显隐/让位/点击切回与 2× 渲染。</summary>
    internal void SetBackgroundMediaPulseForTest(bool? playing, Color? accent = null, float[]? spectrum = null)
    {
        _mediaPulseOverrideForTest = playing;
        _mediaPulseAccentOverrideForTest = accent;
        _agyOrbAuraSnapshotLockedForTest = playing == true && spectrum is not null;
        if (spectrum is not null)
            MediaSplitSpectrum.SetValues(spectrum);
        EnsureMediaSplitPulseHitWired();
        ApplyMediaSplitSpectrumAccent(force: true);
        ApplyAgyOrbMusicAuraPalette(force: true);
        ApplyState(animate: true);
        if (_agyOrbAuraSnapshotLockedForTest && spectrum is not null && _agyOrbMusicAuraActive)
            AgyOrbMusicAura.SnapForTest(true, spectrum, presence: 1.0, phaseTime: 1.35);
    }

    /// <summary>STA 测试入口：确定性注入右侧悬浮气泡内音乐融合层（琉璃光球 + 共振丝弦）的动画帧，供 2× 离屏渲染验收。</summary>
    internal void SetAgyOrbMusicAuraFrameForTest(
        bool active,
        float[]? spectrum,
        double presence = 1.0,
        double phaseTime = 1.35,
        Rendering.AgyOrbMusicAuraMode? mode = null,
        double? intensityScale = null,
        double? haloRadius = null)
    {
        _agyOrbAuraSnapshotLockedForTest = active;
        ApplyAgyOrbMusicAuraPalette(force: true);
        AgyOrbMusicAura.SnapForTest(active, spectrum ?? [], presence, phaseTime, mode, intensityScale, haloRadius);
        ApplyVisuals();
    }

    /// <summary>STA 测试入口：模拟单击右侧律动小球，验证一键切回音乐页。</summary>
    internal void ClickMediaPulseOrbForTest() => SwitchToMusicFromSplitPulseOrb();

    /// <summary>STA 测试入口：模拟后台切到一首新歌，验证非歌曲页右侧弹歌名、歌曲页静默不弹等判据。</summary>
    internal void NotifyMediaTrackChangedForTest(MediaTrackBannerInfo info) => OnMediaTrackChanged(info);

    internal void QueueMediaTrackChangedForTest(MediaTrackBannerInfo info) => _mediaTrackChangedHandler?.Invoke(info);

    /// <summary>STA 测试入口：模拟后台切歌后异步封面晚到，验证封面独立平滑淡入。</summary>
    internal void NotifyMediaTrackArtworkUpdatedForTest(MediaTrackBannerInfo info) => OnMediaTrackArtworkUpdated(info);

    /// <summary>STA 测试入口：立刻触发 2.8s 歌名横幅到期，转入丝滑变回原气泡/收起。</summary>
    internal void ExpireMediaBannerForTest() => OnMediaBannerTimeout(null, EventArgs.Empty);

    private void OnMediaTrackChanged(MediaTrackBannerInfo info)
    {
        if (_isClosed || _mediaDetached || string.IsNullOrWhiteSpace(info.Title)) return;
        if (_isMusicSeeking && !IsCurrentSeekTarget(_musicSeekTarget)) CancelMusicSeek();

        // 仅在收起胶囊态且主岛体不在歌曲页时，才通过右侧气泡弹出新歌歌名；
        // 若主岛体已在歌曲页（或仲裁器刚刚把主位切给歌曲页），主胶囊自带切歌转场，绝不重复弹出。
        var schedulerOnMedia = string.Equals(_scheduler?.Peek()?.ProviderId, "media", StringComparison.Ordinal);
        if (IsOnMediaView || (schedulerOnMedia && _shelfMode is null && !_airpodsActive && !_agyQuotaDemoActive))
            return;

        if (ComputeState() != IslandVisualState.Pill)
            return;

        TriggerMediaBanner(info);
    }

    /// <summary>纯判据：晚到封面或重复切歌事件是否与当前横幅展示的是同一首歌（同时校验标题与艺人，允许艺人从空补全，拒绝非空艺人冲突）。</summary>
    internal static bool MatchesMediaBannerTrack(
        string bannerTitle,
        string bannerArtist,
        string incomingTitle,
        string incomingArtist)
    {
        var bt = (bannerTitle ?? string.Empty).Trim();
        var it = (incomingTitle ?? string.Empty).Trim();
        if (bt.Length == 0 || !string.Equals(bt, it, StringComparison.Ordinal))
            return false;

        var ba = (bannerArtist ?? string.Empty).Trim();
        var ia = (incomingArtist ?? string.Empty).Trim();
        if (ba.Length == 0 || ia.Length == 0)
            return true;

        return string.Equals(ba, ia, StringComparison.OrdinalIgnoreCase);
    }

    private void OnMediaTrackArtworkUpdated(MediaTrackBannerInfo info)
    {
        if (_isClosed || !_mediaBannerActive || info.Artwork is null) return;
        if (!MatchesMediaBannerTrack(_mediaBannerTitle, _mediaBannerArtist, info.Title, info.Artist)) return;
        if (string.IsNullOrEmpty(_mediaBannerArtist) && !string.IsNullOrWhiteSpace(info.Artist))
            _mediaBannerArtist = info.Artist.Trim();
        if (ReferenceEquals(_mediaBannerRenderedArtwork, info.Artwork)) return;

        var shouldFade = _mediaBannerDisplayed
            && _mediaBannerOpacity.Current > 0.2
            && _split.Current > 0.2
            && !_mediaBannerSwapActive;
        ApplyMediaBannerIcon(info.Artwork, animateFadeIn: shouldFade);
        if (shouldFade) HookRender();
    }

    private void TriggerMediaBanner(MediaTrackBannerInfo info)
    {
        if (_powerState.DesktopPaused) return;
        var title = info.Title.Trim();
        var artist = (info.Artist ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(title)) return;

        var alreadyVisible = _mediaBannerActive
            && _mediaBannerDisplayed
            && _mediaBannerOpacity.Current > 0.5
            && _split.Current > 0.5;

        if (alreadyVisible && MatchesMediaBannerTrack(_mediaBannerTitle, _mediaBannerArtist, title, artist))
        {
            if (string.IsNullOrEmpty(_mediaBannerArtist) && !string.IsNullOrEmpty(artist))
                _mediaBannerArtist = artist;
            StartMediaBannerTimer();
            if (info.Artwork is not null && !ReferenceEquals(_mediaBannerRenderedArtwork, info.Artwork))
            {
                ApplyMediaBannerIcon(info.Artwork, animateFadeIn: !_mediaBannerSwapActive);
                if (_mediaBannerArtFadeActive) HookRender();
            }
            return;
        }

        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var newBubbleWidth = MeasureMediaBannerBubbleWidth(title, dpi > 0 ? dpi : 1.0);

        if (alreadyVisible)
        {
            CaptureMediaBannerSwapSnapshot();
            var oldHostW = Math.Max(_mediaBannerBubbleWidth, MediaSplitBannerHost.ActualWidth);
            _mediaBannerTitle = title;
            _mediaBannerArtist = artist;
            _mediaBannerBubbleWidth = newBubbleWidth;
            _mediaBannerSwapHostWidth = Math.Max(oldHostW, newBubbleWidth);
            MediaSplitBannerHost.Width = _mediaBannerSwapHostWidth;
            MediaSplitBannerText.Text = title;
            ApplyMediaBannerIcon(info.Artwork, animateFadeIn: false);

            if (MediaSplitBannerSwapSnapshot.Source is not null)
            {
                _mediaBannerSwapActive = true;
                _mediaBannerSwap.SnapTo(0);
                _mediaBannerSwap.SetTarget(1);
                ApplyMediaBannerSwapVisuals();
            }
            else
            {
                EndMediaBannerSwapTransition();
            }
        }
        else
        {
            EndMediaBannerSwapTransition();
            _mediaBannerTitle = title;
            _mediaBannerArtist = artist;
            _mediaBannerBubbleWidth = newBubbleWidth;
            MediaSplitBannerHost.Width = _mediaBannerBubbleWidth;
            MediaSplitBannerText.Text = title;
            ApplyMediaBannerIcon(info.Artwork, animateFadeIn: false);
        }

        _mediaBannerActive = true;
        StartMediaBannerTimer();
        ApplyState(animate: true);
    }

    private void CaptureMediaBannerSwapSnapshot()
    {
        if (_mediaBannerSwapActive)
            EndMediaBannerSwapTransition();

        try
        {
            if (MediaSplitBannerPanel.ActualWidth <= 1 || MediaSplitBannerPanel.ActualHeight <= 1)
            {
                MediaSplitBannerPanel.Measure(new Size(double.PositiveInfinity, SplitDotSize));
                var desiredW = Math.Max(1.0, MediaSplitBannerPanel.DesiredSize.Width);
                var desiredH = Math.Max(1.0, MediaSplitBannerPanel.DesiredSize.Height);
                MediaSplitBannerPanel.Arrange(new Rect(0, 0, desiredW, desiredH));
            }

            var dipW = MediaSplitBannerPanel.ActualWidth > 1
                ? MediaSplitBannerPanel.ActualWidth
                : Math.Max(1.0, MediaSplitBannerPanel.DesiredSize.Width);
            var dipH = MediaSplitBannerPanel.ActualHeight > 1
                ? MediaSplitBannerPanel.ActualHeight
                : Math.Max(1.0, Math.Min(SplitDotSize, MediaSplitBannerPanel.DesiredSize.Height));
            if (dipW <= 1 || dipH <= 1) return;

            var dpi = VisualTreeHelper.GetDpi(this);
            var pxW = Math.Max(1, (int)Math.Ceiling(dipW * dpi.DpiScaleX));
            var pxH = Math.Max(1, (int)Math.Ceiling(dipH * dpi.DpiScaleY));
            var rtb = new RenderTargetBitmap(
                pxW,
                pxH,
                96.0 * dpi.DpiScaleX,
                96.0 * dpi.DpiScaleY,
                PixelFormats.Pbgra32);
            rtb.Render(MediaSplitBannerPanel);
            rtb.Freeze();

            MediaSplitBannerSwapSnapshot.Source = rtb;
            MediaSplitBannerSwapSnapshot.Visibility = Visibility.Visible;
            MediaSplitBannerSwapSnapshot.Opacity = 1;
            MediaSplitBannerSwapOutShift.Y = 0;
        }
        catch (Exception ex)
        {
            Diag.RecordSwallowed("IslandWindow.MediaBanner", ex);
            MediaSplitBannerSwapSnapshot.Source = null;
            MediaSplitBannerSwapSnapshot.Visibility = Visibility.Collapsed;
        }
    }

    private void ApplyMediaBannerSwapVisuals()
    {
        var swap = Math.Clamp(_mediaBannerSwap.Current, 0, 1);
        var fadeOut = Math.Clamp(1.0 - (swap * 1.6), 0, 1);
        var fadeIn = Math.Clamp((swap - 0.12) / 0.72, 0, 1);

        if (MediaSplitBannerSwapSnapshot.Source is not null)
        {
            MediaSplitBannerSwapSnapshot.Opacity = fadeOut;
            MediaSplitBannerSwapOutShift.Y = (1.0 - fadeOut) * -MediaBannerSwapShiftPx;
        }

        MediaSplitBannerPanel.Opacity = fadeIn;
        MediaSplitBannerSwapInShift.Y = (1.0 - fadeIn) * MediaBannerSwapShiftPx;
    }

    private void EndMediaBannerSwapTransition()
    {
        _mediaBannerSwapActive = false;
        _mediaBannerSwapHostWidth = 0;
        _mediaBannerSwap.SnapTo(1);
        MediaSplitBannerSwapSnapshot.Visibility = Visibility.Collapsed;
        MediaSplitBannerSwapSnapshot.Source = null;
        MediaSplitBannerSwapSnapshot.Opacity = 0;
        MediaSplitBannerSwapOutShift.Y = 0;
        MediaSplitBannerPanel.Opacity = 1;
        MediaSplitBannerSwapInShift.Y = 0;
        if (_mediaBannerBubbleWidth >= SplitDotSize)
            MediaSplitBannerHost.Width = _mediaBannerBubbleWidth;
    }

    private void ApplyMediaBannerIcon(ImageSource? artwork, bool animateFadeIn)
    {
        if (artwork is not null)
        {
            if (animateFadeIn)
            {
                if (_mediaBannerRenderedArtwork is { } prevArt)
                {
                    MediaSplitBannerArtPrev.Source = prevArt;
                    MediaSplitBannerArtPrev.Opacity = 1;
                    MediaSplitBannerArtPrev.Visibility = Visibility.Visible;
                    MediaSplitBannerGlyph.Visibility = Visibility.Collapsed;
                }
                else
                {
                    MediaSplitBannerArtPrev.Source = null;
                    MediaSplitBannerArtPrev.Visibility = Visibility.Collapsed;
                    MediaSplitBannerGlyph.Visibility = Visibility.Visible;
                    MediaSplitBannerGlyph.Opacity = 1;
                }

                MediaSplitBannerArt.Source = artwork;
                MediaSplitBannerArt.Visibility = Visibility.Visible;
                _mediaBannerRenderedArtwork = artwork;
                _mediaBannerArtFadeActive = true;
                _mediaBannerArtOpacity.SnapTo(0);
                _mediaBannerArtOpacity.SetTarget(1);
                ApplyMediaBannerArtFadeVisuals();
            }
            else
            {
                _mediaBannerRenderedArtwork = artwork;
                MediaSplitBannerArt.Source = artwork;
                EndMediaBannerArtFade(hasArtwork: true);
            }
        }
        else
        {
            _mediaBannerRenderedArtwork = null;
            MediaSplitBannerArt.Source = null;
            EndMediaBannerArtFade(hasArtwork: false);
        }
    }

    private void ApplyMediaBannerArtFadeVisuals()
    {
        var op = Math.Clamp(_mediaBannerArtOpacity.Current, 0, 1);
        MediaSplitBannerArt.Opacity = op;
        if (MediaSplitBannerGlyph.Visibility == Visibility.Visible)
            MediaSplitBannerGlyph.Opacity = 1.0 - op;
    }

    private void EndMediaBannerArtFade(bool hasArtwork)
    {
        _mediaBannerArtFadeActive = false;
        _mediaBannerArtOpacity.SnapTo(1);
        MediaSplitBannerArtPrev.Visibility = Visibility.Collapsed;
        MediaSplitBannerArtPrev.Source = null;
        MediaSplitBannerArtPrev.Opacity = 0;

        if (hasArtwork)
        {
            MediaSplitBannerArt.Visibility = Visibility.Visible;
            MediaSplitBannerArt.Opacity = 1;
            MediaSplitBannerGlyph.Visibility = Visibility.Collapsed;
            MediaSplitBannerGlyph.Opacity = 1;
        }
        else
        {
            MediaSplitBannerArt.Visibility = Visibility.Collapsed;
            MediaSplitBannerArt.Opacity = 1;
            MediaSplitBannerGlyph.Visibility = Visibility.Visible;
            MediaSplitBannerGlyph.Opacity = 1;
        }
    }

    private void DismissMediaBannerIfActive()
    {
        if (!_mediaBannerActive) return;
        _mediaBannerActive = false;
        StopMediaBannerTimer();
    }

    private static double MeasureMediaBannerBubbleWidth(string text, double pixelsPerDip)
    {
        var textW = Math.Min(
            MediaBannerMaxTextWidth,
            MeasureText(text, MediaBannerFontSize, FontWeights.Medium, pixelsPerDip));
        // 左内边距 8 + 18px 封面/音符槽 + 6px 间距 + 歌名宽度 + 右内边距 11
        return Math.Clamp(Math.Ceiling(8 + 18 + 6 + textW + 11), MediaBannerMinWidth, MediaBannerMaxWidth);
    }

    private void StartMediaBannerTimer()
    {
        _mediaBannerTimer ??= new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(MediaBannerDurationMs) };
        _mediaBannerTimer.Stop();
        _mediaBannerTimer.Tick -= OnMediaBannerTimeout;
        _mediaBannerTimer.Tick += OnMediaBannerTimeout;
        _mediaBannerTimer.Start();
    }

    private void StopMediaBannerTimer() => _mediaBannerTimer?.Stop();

    private void OnMediaBannerTimeout(object? sender, EventArgs e)
    {
        StopMediaBannerTimer();
        if (_isClosed || !_mediaBannerActive) return;

        _mediaBannerActive = false;
        ApplyState(animate: true);
    }
}
