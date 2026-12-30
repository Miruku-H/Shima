using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using Shima.Core;
using Shima.Plugins;
using Shima.Providers;
using Shima.Rendering;

namespace Shima;

/// <summary>
/// Native 120fps Model Tier Flowing-Light FX orchestration across Location A1 (Main Compact Pill for
/// both AGY and Codex PluginPeek), Location A2 (Detached (N) Expand Orb + Spinner), and Location B
/// (Expanded <c>Running tasks</c> Popover rows + borderless themed header badge).
///
/// Enforces:
/// - Strict zero outer/edge/border glows anywhere;
/// - Unified 4.4s master-clock synchronization (<see cref="ModelTierFxClock"/>) across all surfaces;
/// - 0% idle / ReducedMotion / hidden / non-AI CPU (immediate unhook when inactive).
/// </summary>
public partial class IslandWindow
{
    private ModelTierKind _compactModelTier;
    private bool _compactModelTierRunning;
    private bool _compactModelTierIsCodexPeek;
    private ModelTierKind _orbModelTier;
    private ModelTierKind _bannerModelTier;
    private bool _agyHasModelTierFxRow;

    // Reusable flowing effort-tier brush for compact pill (rebuilt only on tier/light change, zero per-frame alloc).
    // Main compact pill keeps 100% normal Shima surface, base title, separator, subtitle, and icon well;
    // ONLY the thinking/effort tag (XHigh / Persist / Ultra / Max) receives flowing-light iridescence.
    private ModelTierKind _compactFlowTier;
    private bool _compactFlowLight;
    private LinearGradientBrush? _compactEffortFlowBrush;
    private TranslateTransform? _compactEffortFlowTransform;
    private bool _compactAgyTitleFxApplied;
    private bool _pluginPeekTitleFxApplied;

    // Reusable flowing iridescent brushes for the right-side 2.2s AI startup model banner (AgySplitBannerHost).
    private ModelTierKind _bannerFlowTier;
    private bool _bannerFlowLight;
    private LinearGradientBrush? _bannerBaseFlowBrush;
    private TranslateTransform? _bannerBaseFlowTransform;
    private LinearGradientBrush? _bannerEffortFlowBrush;
    private TranslateTransform? _bannerEffortFlowTransform;
    private string _bannerStyledText = string.Empty;
    private ModelTierKind _bannerStyledTier;
    private bool _bannerStyledLight;

    internal ModelTierKind ActiveCompactModelTierForTest => _compactModelTier;
    internal ModelTierKind ActiveOrbModelTierForTest => _orbModelTier;
    internal ModelTierKind ActiveBannerModelTierForTest => _bannerModelTier;
    internal bool IsCompactModelTierRunningForTest => _compactModelTierRunning;
    internal ModelTierFxLayer CompactModelTierFxView => CompactModelTierFx;
    internal ModelTierFxLayer AgyOrbModelFxView => AgyOrbModelFx;
    internal ModelTierFxLayer AgyBannerModelFxView => AgyBannerModelFx;
    internal ModelTierDotFlare AgySplitBannerDotFlareView => AgySplitBannerDotFlare;
    internal double CompactEffortFlowShiftForTest => _compactEffortFlowTransform?.X ?? double.NaN;
    internal double BannerFlowShiftForTest => _bannerEffortFlowTransform?.X ?? double.NaN;
    internal MarqueeText PluginPeekTitleViewForTest => PluginPeekTitle;
    internal TextBlock CompactSubtitleViewForTest => CompactSubtitle;
    internal Border CompactArtBackdropViewForTest => CompactArtBackdrop;

    private bool IsCompactModelTierFxAnimating =>
        !_renderingSuspended
        && !MotionPreferences.IsReducedMotion
        && _compactModelTier != ModelTierKind.None
        && _compactModelTierRunning
        && (_compactModelTierIsCodexPeek ? _pluginPeekOpacity.Current : _compactOpacity.Current) > 0.005;

    private bool IsOrbModelTierFxAnimating =>
        !_renderingSuspended
        && !MotionPreferences.IsReducedMotion
        && _orbModelTier != ModelTierKind.None
        && _agySpinnerDisplayed
        && _split.Current > 0.01
        && _agySpinnerOpacity.Current > 0.005;

    private bool IsBannerModelTierFxAnimating =>
        !_renderingSuspended
        && !MotionPreferences.IsReducedMotion
        && _bannerModelTier != ModelTierKind.None
        && _agyBannerDisplayed
        && _split.Current > 0.01
        && _agyBannerOpacity.Current > 0.005;

    private bool IsPopoverModelTierFxAnimating =>
        !_renderingSuspended
        && !MotionPreferences.IsReducedMotion
        && _agyTasksPopoverOpen
        && (_agyHasModelTierFxRow || HasExitingModelTierFxRow());

    internal bool IsModelTierFxAnimating =>
        IsCompactModelTierFxAnimating
        || IsOrbModelTierFxAnimating
        || IsBannerModelTierFxAnimating
        || IsPopoverModelTierFxAnimating;

    /// <summary>
    /// Recomputes active high-tier optical states for the main compact pill, detached (N) orb,
    /// and popover header badge, synchronizing all theme accents and render hooks cleanly.
    /// </summary>
    private void SyncModelTierFxState()
    {
        if (_isClosed) return;

        var isLight = _lightSurface.Current > 0.5;
        var state = ComputeState();
        var specialBanner = _welcomeActive || _updateBannerActive || _bootGreetingActive || _whatsNewPromptActive;
        var compactPillEligible = !specialBanner
            && state == IslandVisualState.Pill
            && _shelfMode is null
            && !_airpodsActive
            && !_recentMediaActive
            && !PluginCardOpen
            && !IsAgyQuotaCardVisible;

        var nextCompactTier = ModelTierKind.None;
        var nextCompactRunning = false;
        var nextIsCodexPeek = false;

        if (compactPillEligible)
        {
            if (_pluginPeekActive && CodexQuotaModelBuilder.IsCodexPlugin(_pluginPeekId))
            {
                nextCompactTier = ModelTierClassifier.ClassifyTitle(PluginPeekTitle.Text);
                if (nextCompactTier != ModelTierKind.None)
                {
                    nextIsCodexPeek = true;
                    nextCompactRunning = ResolveCodexOnlyRunning() || ResolveAgyRunning();
                }
            }
            else if (!_pluginPeekActive
                && _activity is { } act
                && string.Equals(act.ProviderId, AgyQuotaProvider.ProviderKey, StringComparison.Ordinal))
            {
                nextCompactTier = ModelTierClassifier.ClassifyTitle(act.Title);
                if (nextCompactTier != ModelTierKind.None)
                {
                    nextIsCodexPeek = false;
                    nextCompactRunning = ResolveAgyRunning();
                }
            }
        }

        var nextOrbTier = ResolveActiveOrbModelTier(nextCompactTier);
        var bannerEligible = !specialBanner
            && state == IslandVisualState.Pill
            && ResolveAgyRunning()
            && (_agyBannerActive || _agyBannerDisplayed)
            && !string.IsNullOrWhiteSpace(_agyBannerLastText);
        var nextBannerTier = bannerEligible
            ? ModelTierClassifier.ClassifyTitle(_agyBannerLastText)
            : ModelTierKind.None;

        var compactChanged = nextCompactTier != _compactModelTier
            || nextCompactRunning != _compactModelTierRunning
            || nextIsCodexPeek != _compactModelTierIsCodexPeek;
        var orbChanged = nextOrbTier != _orbModelTier;
        var bannerChanged = nextBannerTier != _bannerModelTier;

        _compactModelTier = nextCompactTier;
        _compactModelTierRunning = nextCompactRunning;
        _compactModelTierIsCodexPeek = nextIsCodexPeek;
        _orbModelTier = nextOrbTier;
        _bannerModelTier = nextBannerTier;

        // 1. Detached (N) spinner arc & track tinting (automatically yields to Warning/Critical context tones!)
        AgySplitSpinner.SetModelTier(nextOrbTier);

        // 2. Main compact pill background stays 100% normal Shima default (zero wash, sweep, or particles)
        CompactModelTierFx.Configure(ModelTierKind.None, isLight, staticOnly: true);
        if (CompactModelTierFx.Opacity != 0.0) CompactModelTierFx.Opacity = 0.0;
        if (CompactModelTierFx.Visibility != Visibility.Collapsed) CompactModelTierFx.Visibility = Visibility.Collapsed;

        // 3. Effort-only flowing-light iridescence on main compact pill (base name, separator, subtitle & icon well stay normal)
        ApplyCompactModelTierTypographyAndWell(isLight);

        // 4. Popover header Hover/Pinned borderless badge tinting
        ApplyAgyTasksPopoverHeaderBadgeTheme(isLight);

        // 5. Orb FX layer static/tier refresh
        if (nextOrbTier == ModelTierKind.None)
        {
            AgyOrbModelFx.Configure(ModelTierKind.None, isLight, staticOnly: true);
            if (AgyOrbModelFx.Opacity != 0.0) AgyOrbModelFx.Opacity = 0.0;
            if (AgyOrbModelFx.Visibility != Visibility.Collapsed) AgyOrbModelFx.Visibility = Visibility.Collapsed;
        }
        else
        {
            AgyOrbModelFx.Configure(
                nextOrbTier,
                isLight,
                staticOnly: MotionPreferences.IsReducedMotion,
                intensityScale: ResolveOrbModelFxIntensityScale());
        }

        // 6. Right-side 2.2s AI startup model banner FX layer + dot flare + flowing iridescent typography
        if (nextBannerTier == ModelTierKind.None)
        {
            AgyBannerModelFx.Configure(ModelTierKind.None, isLight, staticOnly: true);
            if (AgyBannerModelFx.Opacity != 0.0) AgyBannerModelFx.Opacity = 0.0;
            if (AgyBannerModelFx.Visibility != Visibility.Collapsed) AgyBannerModelFx.Visibility = Visibility.Collapsed;
        }
        else
        {
            AgyBannerModelFx.Configure(
                nextBannerTier,
                isLight,
                staticOnly: MotionPreferences.IsReducedMotion,
                intensityScale: ResolveBannerModelFxIntensityScale());
            AgySplitBannerDotFlare.InvalidateVisual();
        }
        ApplyAgyBannerModelTierTypography(isLight);

        if ((compactChanged || orbChanged || bannerChanged) && IsModelTierFxAnimating && !_renderHooked)
            HookRender();
    }

    private ModelTierKind ResolveActiveOrbModelTier(ModelTierKind compactPillTier)
    {
        if (!ResolveAgyRunning())
            return ModelTierKind.None;

        var liveTasks = GetLiveAgyRunningTasks();
        var tasksTier = ModelTierClassifier.ClassifyTasks(liveTasks);

        var agyRunning = _agyBannerSnapshotOverrideForTest?.Running ?? GetDisplayAgyQuotaSnapshot()?.Running;
        var codexRunning = GetLiveCodexTelemetry()?.Running;
        var convTier = (ModelTierKind)Math.Max(
            (int)ModelTierClassifier.ClassifyConversations(agyRunning),
            (int)ModelTierClassifier.ClassifyConversations(codexRunning));

        var bestRunningTier = (ModelTierKind)Math.Max((int)tasksTier, (int)convTier);

        // Harmonize detached (N) orb & popover header badge with the active special compact pill when
        // either no explicit tasks list is present or the running set includes the pill's active tier.
        if (compactPillTier != ModelTierKind.None)
        {
            if (bestRunningTier == ModelTierKind.None || RunningSetContainsTier(liveTasks, agyRunning, codexRunning, compactPillTier))
                return compactPillTier;
        }

        return bestRunningTier;
    }

    private static bool RunningSetContainsTier(
        IReadOnlyList<AgyRunningTaskInfo> tasks,
        IReadOnlyList<AgyRunningConversation>? agyRunning,
        IReadOnlyList<AgyRunningConversation>? codexRunning,
        ModelTierKind target)
    {
        for (var i = 0; i < tasks.Count; i++)
            if (ModelTierClassifier.ClassifyModel(tasks[i].ModelName) == target) return true;

        if (agyRunning is not null)
        {
            for (var i = 0; i < agyRunning.Count; i++)
            {
                if (ModelTierClassifier.ClassifyModel(agyRunning[i].ModelName) == target
                    || ModelTierClassifier.ClassifyModel(agyRunning[i].ShortName) == target)
                {
                    return true;
                }
            }
        }

        if (codexRunning is not null)
        {
            for (var i = 0; i < codexRunning.Count; i++)
            {
                if (ModelTierClassifier.ClassifyModel(codexRunning[i].ModelName) == target
                    || ModelTierClassifier.ClassifyModel(codexRunning[i].ShortName) == target)
                {
                    return true;
                }
            }
        }

        return false;
    }

    private double ResolveOrbModelFxIntensityScale()
    {
        var alertDamp = _agyContextAlertActive
            ? (_agyContextAlertTone == AgyContextTone.Critical ? 0.40 : 0.52)
            : 1.0;
        var musicDamp = AgyOrbMusicAura.IsVisualActive && AgyOrbMusicAura.Opacity > 0.05
            ? 0.68
            : 1.0;
        return alertDamp * musicDamp;
    }

    private double ResolveBannerModelFxIntensityScale() =>
        AgyOrbMusicAura.IsVisualActive && AgyOrbMusicAura.Opacity > 0.05
            ? 0.68
            : 1.0;

    private void EnsureBannerFlowBrushes(ModelTierKind tier, bool isLight)
    {
        if (tier == ModelTierKind.None) return;
        if (_bannerFlowTier == tier
            && _bannerFlowLight == isLight
            && _bannerBaseFlowBrush is not null
            && _bannerEffortFlowBrush is not null)
        {
            return;
        }

        var pal = ModelTierPalette.Get(tier, isLight);
        if (pal is null) return;

        (_bannerBaseFlowBrush, _bannerBaseFlowTransform) = ModelTierPalette.CreateFlowingTextBrush(pal.TextBaseStops, angleTiltY: 0.0);
        (_bannerEffortFlowBrush, _bannerEffortFlowTransform) = ModelTierPalette.CreateFlowingTextBrush(pal.TextEffortStops, angleTiltY: 0.0);
        _bannerFlowTier = tier;
        _bannerFlowLight = isLight;
        UpdateBannerFlowPhase(isStatic: MotionPreferences.IsReducedMotion);
    }

    private void UpdateBannerFlowPhase(bool isStatic)
    {
        var phase = isStatic ? 0.38 : ModelTierFxClock.NormalizedPhase;
        var shift = -phase;
        var moved = false;
        if (_bannerBaseFlowTransform is not null && Math.Abs(_bannerBaseFlowTransform.X - shift) > 1e-4)
        {
            _bannerBaseFlowTransform.X = shift;
            moved = true;
        }
        if (_bannerEffortFlowTransform is not null && Math.Abs(_bannerEffortFlowTransform.X - shift) > 1e-4)
        {
            _bannerEffortFlowTransform.X = shift;
            moved = true;
        }
        if (moved && _agyBannerDisplayed && AgySplitBannerHost.Opacity > 0.001)
            AgySplitBannerText.InvalidateVisual();
    }

    /// <summary>
    /// Applies (or clears) high-tier dot flare and flowing iridescent Run typography on
    /// <c>AgySplitBannerHost</c> while keeping <c>AgySplitBannerText.Text</c> exact for tests
    /// and preserving unified <c>CharacterEllipsis</c> trimming.
    /// </summary>
    private void ApplyAgyBannerModelTierTypography(bool isLight, bool force = false)
    {
        var text = _agyBannerLastText ?? string.Empty;
        var tier = string.IsNullOrWhiteSpace(text)
            ? ModelTierKind.None
            : ModelTierClassifier.ClassifyTitle(text);

        AgySplitBannerDotFlare.Configure(tier, isLight);

        if (!force
            && _bannerStyledTier == tier
            && _bannerStyledLight == isLight
            && string.Equals(_bannerStyledText, text, StringComparison.Ordinal))
        {
            return;
        }

        _bannerStyledText = text;
        _bannerStyledTier = tier;
        _bannerStyledLight = isLight;

        if (tier == ModelTierKind.None)
        {
            AgySplitBannerText.Inlines.Clear();
            AgySplitBannerText.Text = text;
            AgySplitBannerText.Foreground = LerpFrozenBrush(
                Color.FromArgb(0xF2, 0xFF, 0xFF, 0xFF),
                Color.FromArgb(0xF2, 0x1D, 0x1D, 0x1F),
                Math.Clamp(_lightSurface.Current, 0.0, 1.0));
            return;
        }

        EnsureBannerFlowBrushes(tier, isLight);
        var pal = ModelTierPalette.Get(tier, isLight);
        if (pal is null || _bannerBaseFlowBrush is null || _bannerEffortFlowBrush is null)
        {
            AgySplitBannerText.Inlines.Clear();
            AgySplitBannerText.Text = text;
            return;
        }

        AgySplitBannerText.Inlines.Clear();
        var seg = ModelTierClassifier.FindEffortSegment(text, tier);
        if (seg.HasEffort)
        {
            if (seg.SepStart >= 0 && seg.SepLength > 0)
            {
                if (seg.SepStart > 0)
                    AgySplitBannerText.Inlines.Add(new Run(text[..seg.SepStart]) { Foreground = _bannerBaseFlowBrush, FontWeight = FontWeights.Medium });
                AgySplitBannerText.Inlines.Add(new Run(text.Substring(seg.SepStart, seg.SepLength)) { Foreground = pal.SeparatorBrush, FontWeight = FontWeights.Medium });
            }
            else if (seg.EffortStart > 0)
            {
                AgySplitBannerText.Inlines.Add(new Run(text[..seg.EffortStart]) { Foreground = _bannerBaseFlowBrush, FontWeight = FontWeights.Medium });
            }

            AgySplitBannerText.Inlines.Add(new Run(text.Substring(seg.EffortStart, seg.EffortLength))
            {
                Foreground = _bannerEffortFlowBrush,
                FontWeight = FontWeights.SemiBold,
            });

            var afterIdx = seg.EffortStart + seg.EffortLength;
            if (afterIdx < text.Length)
                AgySplitBannerText.Inlines.Add(new Run(text[afterIdx..]) { Foreground = _bannerBaseFlowBrush, FontWeight = FontWeights.Medium });
        }
        else
        {
            AgySplitBannerText.Inlines.Add(new Run(text) { Foreground = _bannerBaseFlowBrush, FontWeight = FontWeights.Medium });
        }
    }

    private void EnsureCompactFlowBrushes(ModelTierKind tier, bool isLight)
    {
        if (tier == ModelTierKind.None) return;
        if (_compactFlowTier == tier && _compactFlowLight == isLight
            && _compactEffortFlowBrush is not null)
        {
            return;
        }

        var pal = ModelTierPalette.Get(tier, isLight);
        if (pal is null) return;

        (_compactEffortFlowBrush, _compactEffortFlowTransform) = ModelTierPalette.CreateFlowingTextBrush(pal.TextEffortStops, angleTiltY: 0.0);
        _compactFlowTier = tier;
        _compactFlowLight = isLight;
        UpdateCompactFlowPhase(isStatic: !_compactModelTierRunning || MotionPreferences.IsReducedMotion);
    }

    private void UpdateCompactFlowPhase(bool isStatic)
    {
        var phase = isStatic ? 0.38 : ModelTierFxClock.NormalizedPhase;
        var shift = -phase;
        if (_compactEffortFlowTransform is not null && Math.Abs(_compactEffortFlowTransform.X - shift) > 1e-4)
            _compactEffortFlowTransform.X = shift;
    }

    private void ApplyCompactModelTierTypographyAndWell(bool isLight)
    {
        var applyAgy = _compactModelTier != ModelTierKind.None && !_compactModelTierIsCodexPeek;
        var applyCodex = _compactModelTier != ModelTierKind.None && _compactModelTierIsCodexPeek;

        if (applyAgy)
        {
            EnsureCompactFlowBrushes(_compactModelTier, isLight);
            CompactAgyMarquee.Foreground = ThemeCompactPrimaryBrush;
            var seg = ModelTierClassifier.FindEffortSegment(CompactAgyMarquee.Text, _compactModelTier);
            if (seg.HasEffort && _compactEffortFlowBrush is not null)
            {
                // Apply flowing-light ONLY to the thinking/effort word (leave base name, ' · ' separator,
                // subtitle, and icon backdrop at 100% normal Shima default).
                CompactAgyMarquee.SetEffortSegmentTint(
                    -1, 0, null,
                    seg.EffortStart, seg.EffortLength, _compactEffortFlowBrush);
                _compactAgyTitleFxApplied = true;
            }
            else if (_compactAgyTitleFxApplied)
            {
                _compactAgyTitleFxApplied = false;
                CompactAgyMarquee.ClearEffortSegmentTint();
            }
        }
        else if (_compactAgyTitleFxApplied)
        {
            _compactAgyTitleFxApplied = false;
            CompactAgyMarquee.ClearEffortSegmentTint();
        }

        if (applyCodex)
        {
            EnsureCompactFlowBrushes(_compactModelTier, isLight);
            PluginPeekTitle.Foreground = ThemeCompactPrimaryBrush;
            var seg = ModelTierClassifier.FindEffortSegment(PluginPeekTitle.Text, _compactModelTier);
            if (seg.HasEffort && _compactEffortFlowBrush is not null)
            {
                PluginPeekTitle.SetEffortSegmentTint(
                    -1, 0, null,
                    seg.EffortStart, seg.EffortLength, _compactEffortFlowBrush);
                _pluginPeekTitleFxApplied = true;
            }
            else if (_pluginPeekTitleFxApplied)
            {
                _pluginPeekTitleFxApplied = false;
                PluginPeekTitle.ClearEffortSegmentTint();
            }
        }
        else if (_pluginPeekTitleFxApplied)
        {
            _pluginPeekTitleFxApplied = false;
            PluginPeekTitle.ClearEffortSegmentTint();
        }
    }

    private void ApplyAgyTasksPopoverHeaderBadgeTheme(bool? isLightOverride = null)
    {
        var light = isLightOverride ?? (_lightSurface.Current > 0.5);
        var pal = _orbModelTier != ModelTierKind.None
            ? ModelTierPalette.Get(_orbModelTier, light)
            : null;

        if (pal is not null)
        {
            AgyTasksPopoverPinBadge.Background = pal.HeaderBadgeBackground;
            AgyTasksPopoverPinBadge.Padding = new Thickness(6, 1.5, 6, 2);
            AgyTasksPopoverPinState.Foreground = pal.HeaderBadgeForeground;
            AgyTasksPopoverPinState.FontWeight = FontWeights.Medium;
        }
        else
        {
            AgyTasksPopoverPinBadge.Background = Brushes.Transparent;
            AgyTasksPopoverPinBadge.Padding = new Thickness(0);
            AgyTasksPopoverPinState.Foreground = light ? LightAgyMutedBrush : AgyMutedBrush;
            AgyTasksPopoverPinState.FontWeight = FontWeights.Normal;
        }
    }

    /// <summary>
    /// Updates Location A1 (main compact pill) effort-only flowing gradient phase while keeping the
    /// pill background layer collapsed (100% normal Shima surface, base title, separator, subtitle, and icon well).
    /// Called every render tick inside <c>ApplyOverlayLayerOpacitiesAndTransforms</c>.
    /// </summary>
    private void ApplyCompactModelTierVisuals(
        double w,
        double h,
        double r,
        double offsetX,
        double offsetY,
        double compactReveal,
        double pluginPeekReveal,
        double frameDt)
    {
        _ = (r, offsetX, offsetY);
        if (CompactModelTierFx.Opacity != 0.0) CompactModelTierFx.Opacity = 0.0;
        if (CompactModelTierFx.Visibility != Visibility.Collapsed) CompactModelTierFx.Visibility = Visibility.Collapsed;

        if (_compactModelTier == ModelTierKind.None)
            return;

        var reveal = _compactModelTierIsCodexPeek ? pluginPeekReveal : compactReveal;
        if (reveal <= 0.004 || w <= 4.0 || h <= 4.0)
            return;

        var isLight = _lightSurface.Current > 0.5;
        var isStatic = !_compactModelTierRunning || MotionPreferences.IsReducedMotion;
        EnsureCompactFlowBrushes(_compactModelTier, isLight);
        UpdateCompactFlowPhase(isStatic);
        if (!isStatic && frameDt > 0.0)
        {
            if (_compactModelTierIsCodexPeek) PluginPeekTitle.NotifyForegroundVisualChanged();
            else CompactAgyMarquee.NotifyForegroundVisualChanged();
        }
    }

    /// <summary>
    /// Updates Location A2 (detached (N) circular expand button) internal clipped flowing-light layer.
    /// Harmonizes with <c>AgyOrbMusicAura</c> and Warning/Critical context alerts with zero edge/border glow.
    /// </summary>
    private void ApplyOrbModelTierVisuals(
        Point bubbleCenter,
        double bubbleW,
        double split,
        double agySpinnerOp,
        double frameDt)
    {
        if (split > 0.01 && _agySpinnerDisplayed && agySpinnerOp > 0.001 && _orbModelTier != ModelTierKind.None)
        {
            var isLight = _lightSurface.Current > 0.5;
            var orbW = Math.Clamp(bubbleW, SplitDotSize, 260.0);
            var effScale = Math.Abs(split - 1.0) < 0.001 ? 1.0 : split;

            AgyOrbModelFx.Configure(
                _orbModelTier,
                isLight,
                staticOnly: MotionPreferences.IsReducedMotion,
                intensityScale: ResolveOrbModelFxIntensityScale());
            AgyOrbModelFx.SetOrbBubbleWidth(orbW);

            SetUniformScaleIfChanged(AgyOrbModelFxScale, orbW / 2.0, SplitDotSize / 2.0, effScale);
            var orbX = bubbleCenter.X - (orbW / 2.0);
            var orbY = bubbleCenter.Y - (SplitDotSize / 2.0);
            if (effScale == 1.0)
            {
                var ppd = GetPixelsPerDip();
                orbX = Math.Round(orbX * ppd) / ppd;
                orbY = Math.Round(orbY * ppd) / ppd;
            }
            SetTranslateIfChanged(AgyOrbModelFxShift, orbX, orbY);

            if (AgyOrbModelFx.Visibility != Visibility.Visible)
                AgyOrbModelFx.Visibility = Visibility.Visible;
            SetOpacityIfChanged(AgyOrbModelFx, agySpinnerOp);

            if (frameDt > 0.0 && IsOrbModelTierFxAnimating)
                AgyOrbModelFx.Step(frameDt);
        }
        else
        {
            if (AgyOrbModelFx.Opacity != 0.0) AgyOrbModelFx.Opacity = 0.0;
            if (AgyOrbModelFx.Visibility != Visibility.Collapsed) AgyOrbModelFx.Visibility = Visibility.Collapsed;
        }
    }

    /// <summary>
    /// Updates the right-side 2.2s AI startup model banner (<c>AgySplitBannerHost</c>) interior flowing-light
    /// wash + randomized 4-variant micro-particles, dot flare, and flowing text gradient in 4.4s clock lockstep.
    /// Cross-fades smoothly into <see cref="AgyOrbModelFx"/> when the banner shrinks into the (N) orb.
    /// </summary>
    private void ApplyBannerModelTierVisuals(
        Point bubbleCenter,
        double bubbleW,
        double split,
        double agyBannerBgOp,
        double frameDt)
    {
        if (split > 0.01 && _agyBannerDisplayed && agyBannerBgOp > 0.001 && _bannerModelTier != ModelTierKind.None)
        {
            var isLight = _lightSurface.Current > 0.5;
            var bannerW = Math.Clamp(bubbleW, SplitDotSize, 260.0);
            var layoutW = Math.Clamp(Math.Max(_agyBannerBubbleWidth, bannerW), SplitDotSize, 260.0);
            var effScale = Math.Abs(split - 1.0) < 0.001 ? 1.0 : split;

            AgyBannerModelFx.Configure(
                _bannerModelTier,
                isLight,
                staticOnly: MotionPreferences.IsReducedMotion,
                intensityScale: ResolveBannerModelFxIntensityScale());
            AgyBannerModelFx.SetBannerBubbleWidth(bannerW, layoutW);

            SetUniformScaleIfChanged(AgyBannerModelFxScale, bannerW / 2.0, SplitDotSize / 2.0, effScale);
            var bx = bubbleCenter.X - (bannerW / 2.0);
            var by = bubbleCenter.Y - (SplitDotSize / 2.0);
            if (effScale == 1.0)
            {
                var ppd = GetPixelsPerDip();
                bx = Math.Round(bx * ppd) / ppd;
                by = Math.Round(by * ppd) / ppd;
            }
            SetTranslateIfChanged(AgyBannerModelFxShift, bx, by);

            if (AgyBannerModelFx.Visibility != Visibility.Visible)
                AgyBannerModelFx.Visibility = Visibility.Visible;
            SetOpacityIfChanged(AgyBannerModelFx, agyBannerBgOp);

            var isStatic = MotionPreferences.IsReducedMotion;
            EnsureBannerFlowBrushes(_bannerModelTier, isLight);
            UpdateBannerFlowPhase(isStatic);

            if (frameDt > 0.0 && IsBannerModelTierFxAnimating)
            {
                AgyBannerModelFx.Step(frameDt);
                AgySplitBannerDotFlare.InvalidateVisual();
            }
        }
        else
        {
            if (AgyBannerModelFx.Opacity != 0.0) AgyBannerModelFx.Opacity = 0.0;
            if (AgyBannerModelFx.Visibility != Visibility.Collapsed) AgyBannerModelFx.Visibility = Visibility.Collapsed;
        }
    }

    /// <summary>
    /// Advances Location B (popover rows) washes, sweeps, randomized particles, status-dot motifs,
    /// phase pill glints, and iridescent text gradients in exact 4.4s master-clock unison.
    /// </summary>
    private void StepPopoverModelTierFx(double dtSeconds)
    {
        if (!IsPopoverModelTierFxAnimating || dtSeconds <= 0.0 || !double.IsFinite(dtSeconds))
            return;

        var phase = ModelTierFxClock.NormalizedPhase;
        var shift = -phase;

        for (var i = 0; i < _agyTaskRows.Count; i++)
        {
            var row = _agyTaskRows[i];
            if (row.Tier == ModelTierKind.None) continue;

            row.FxLayer.Step(dtSeconds);
            row.DotFlare.InvalidateVisual();
            row.PhaseGlint.InvalidateVisual();
            if (row.BaseFlowTransform is not null) row.BaseFlowTransform.X = shift;
            if (row.EffortFlowTransform is not null) row.EffortFlowTransform.X = shift;
        }

        for (var i = 0; i < _agyExitingTaskRows.Count; i++)
        {
            var row = _agyExitingTaskRows[i];
            if (row.Tier == ModelTierKind.None) continue;

            row.FxLayer.Step(dtSeconds);
            row.DotFlare.InvalidateVisual();
            row.PhaseGlint.InvalidateVisual();
            if (row.BaseFlowTransform is not null) row.BaseFlowTransform.X = shift;
            if (row.EffortFlowTransform is not null) row.EffortFlowTransform.X = shift;
        }
    }

    /// <summary>
    /// Configures or updates a popover task row's frameless tier FX in-place (zero row rebuilds!).
    /// Normal <c>High</c>/baseline rows stay 100% untouched neutral.
    /// </summary>
    private static bool ApplyAgyTaskRowModelTierInPlace(
        AgyTaskRowVisual row,
        AgyRunningTaskInfo task,
        string nextModel,
        bool light)
    {
        var nextTier = ModelTierClassifier.ClassifyModel(task.ModelName);
        if (nextTier == ModelTierKind.None)
            nextTier = ModelTierClassifier.ClassifyModel(nextModel);

        var textChanged = !string.Equals(row.DisplayModelText, nextModel, StringComparison.Ordinal);
        var tierChanged = row.Tier != nextTier;
        var lightChanged = row.FlowLight != light;

        row.Tier = nextTier;
        row.DisplayModelText = nextModel;

        if (nextTier == ModelTierKind.None)
        {
            row.FxLayer.Configure(ModelTierKind.None, light, staticOnly: true);
            if (row.FxLayer.Visibility != Visibility.Collapsed)
                row.FxLayer.Visibility = Visibility.Collapsed;
            row.DotFlare.Configure(ModelTierKind.None, light);
            row.PhaseGlint.Configure(ModelTierKind.None, light);
            row.PhasePill.Background = light ? LightAgyActiveTagBgBrush : AgyActiveTagBgBrush;
            row.PhaseText.Foreground = light ? LightAgyActiveTagFgBrush : AgyActiveTagFgBrush;
            row.PhaseText.FontWeight = FontWeights.Normal;

            if (textChanged || tierChanged || lightChanged || row.ModelEffortText.Visibility == Visibility.Visible)
            {
                row.ModelText.Text = nextModel;
                row.ModelText.Foreground = light ? LightAgyModelNameBrush : AgyModelNameBrush;
                row.ModelText.FontWeight = FontWeights.Medium;
                row.ModelSepText.Text = string.Empty;
                row.ModelSepText.Visibility = Visibility.Collapsed;
                row.ModelEffortText.Text = string.Empty;
                row.ModelEffortText.Visibility = Visibility.Collapsed;
            }
            row.FlowLight = light;
            return textChanged;
        }

        var pal = ModelTierPalette.Get(nextTier, light)!;
        var isStatic = MotionPreferences.IsReducedMotion;

        if (row.FxLayer.Visibility != Visibility.Visible)
            row.FxLayer.Visibility = Visibility.Visible;
        row.FxLayer.Configure(nextTier, light, staticOnly: isStatic);
        row.DotFlare.Configure(nextTier, light);
        row.PhaseGlint.Configure(nextTier, light);

        // Borderless theme-colored phase pill (`Generating` / `Thinking` / `Tool`)
        row.PhasePill.Background = pal.PhasePillBackground;
        row.PhaseText.Foreground = pal.PhasePillForeground;
        row.PhaseText.FontWeight = FontWeights.Medium;

        // Reusable flowing iridescent brushes per row (zero per-frame allocations)
        if (tierChanged || lightChanged || row.BaseFlowBrush is null || row.EffortFlowBrush is null)
        {
            (row.BaseFlowBrush, row.BaseFlowTransform) = ModelTierPalette.CreateFlowingTextBrush(pal.TextBaseStops, angleTiltY: 0.06);
            (row.EffortFlowBrush, row.EffortFlowTransform) = ModelTierPalette.CreateFlowingTextBrush(pal.TextEffortStops, angleTiltY: 0.08);
            var initShift = -(isStatic ? 0.38 : ModelTierFxClock.NormalizedPhase);
            row.BaseFlowTransform.X = initShift;
            row.EffortFlowTransform.X = initShift;
            row.FlowLight = light;
        }

        if (textChanged || tierChanged || lightChanged || row.ModelEffortText.Visibility == Visibility.Collapsed)
        {
            var seg = ModelTierClassifier.FindEffortSegment(nextModel, nextTier);
            if (seg.HasEffort)
            {
                var baseEnd = seg.SepStart >= 0 ? seg.SepStart : seg.EffortStart;
                row.ModelText.Text = baseEnd > 0 ? nextModel[..baseEnd] : string.Empty;
                row.ModelText.Foreground = row.BaseFlowBrush;
                row.ModelText.FontWeight = FontWeights.Medium;

                if (seg.SepStart >= 0 && seg.SepLength > 0)
                {
                    row.ModelSepText.Text = nextModel.Substring(seg.SepStart, seg.SepLength);
                    row.ModelSepText.Foreground = pal.SeparatorBrush;
                    row.ModelSepText.Visibility = Visibility.Visible;
                }
                else
                {
                    row.ModelSepText.Text = string.Empty;
                    row.ModelSepText.Visibility = Visibility.Collapsed;
                }

                row.ModelEffortText.Text = nextModel[seg.EffortStart..];
                row.ModelEffortText.Foreground = row.EffortFlowBrush;
                row.ModelEffortText.FontWeight = FontWeights.SemiBold;
                row.ModelEffortText.Visibility = Visibility.Visible;
            }
            else
            {
                row.ModelText.Text = nextModel;
                row.ModelText.Foreground = row.BaseFlowBrush;
                row.ModelText.FontWeight = FontWeights.Medium;
                row.ModelSepText.Text = string.Empty;
                row.ModelSepText.Visibility = Visibility.Collapsed;
                row.ModelEffortText.Text = string.Empty;
                row.ModelEffortText.Visibility = Visibility.Collapsed;
            }
        }

        return textChanged;
    }

    private void RefreshPopoverModelTierMotionState()
    {
        if (!_agyTasksPopoverOpen || _agyTaskRows.Count == 0) return;
        var light = _lightSurface.Current > 0.5;
        var isStatic = MotionPreferences.IsReducedMotion;
        var shift = -(isStatic ? 0.38 : ModelTierFxClock.NormalizedPhase);
        for (var i = 0; i < _agyTaskRows.Count; i++)
        {
            var row = _agyTaskRows[i];
            if (row.Tier == ModelTierKind.None) continue;
            row.FxLayer.Configure(row.Tier, light, staticOnly: isStatic);
            row.DotFlare.InvalidateVisual();
            row.PhaseGlint.InvalidateVisual();
            if (row.BaseFlowTransform is not null) row.BaseFlowTransform.X = shift;
            if (row.EffortFlowTransform is not null) row.EffortFlowTransform.X = shift;
        }
    }

    internal ModelTierKind GetAgyTaskRowTierForTest(int rowIndex) =>
        rowIndex >= 0 && rowIndex < _agyTaskRows.Count ? _agyTaskRows[rowIndex].Tier : ModelTierKind.None;

    internal ModelTierFxLayer? GetAgyTaskRowFxLayerForTest(int rowIndex) =>
        rowIndex >= 0 && rowIndex < _agyTaskRows.Count ? _agyTaskRows[rowIndex].FxLayer : null;

    internal Border? GetAgyTaskRowPhasePillForTest(int rowIndex) =>
        rowIndex >= 0 && rowIndex < _agyTaskRows.Count ? _agyTaskRows[rowIndex].PhasePill : null;

    internal Border? GetAgyTaskRowTubeFillForTest(int rowIndex) =>
        rowIndex >= 0 && rowIndex < _agyTaskRows.Count ? _agyTaskRows[rowIndex].TubeFill : null;
}
