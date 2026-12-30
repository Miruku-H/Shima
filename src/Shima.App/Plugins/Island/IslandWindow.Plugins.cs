using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using Shima.Core;
using Shima.Interop;
using Shima.Plugins;

namespace Shima;

public partial class IslandWindow
{
    private static readonly TimeSpan PluginLiveTickInterval = TimeSpan.FromSeconds(15);

    private static readonly Brush DarkPluginPeekBadgeBgBrush = CreateFrozenBrush(0x24, 0x34, 0xD3, 0x99);
    private static readonly Brush DarkPluginPeekBadgeFgBrush = CreateFrozenBrush(0xFF, 0x6E, 0xE7, 0xB7);
    private static readonly Brush LightPluginPeekBadgeBgBrush = CreateFrozenBrush(0x1A, 0x0D, 0x94, 0x88);
    private static readonly Brush LightPluginPeekBadgeFgBrush = CreateFrozenBrush(0xFF, 0x0F, 0x76, 0x6E);

    private readonly SpringValue _pluginCardOpacity = new(0, 185, 27);
    private readonly SpringValue _pluginPeekOpacity = new(0, 320, 30);
    private readonly SpringValue _pluginSwap = new(1, PluginMotion.CardSwitchStiffness, PluginMotion.CardSwitchDamping);
    private readonly PluginNoticeSlot _pluginNotices = new();
    private bool _pluginSwapActive;
    private double _pluginSwapOutShiftPx = PluginMotion.CardSwitchOutShiftPx;
    private double _pluginSwapInShiftPx = PluginMotion.CardSwitchInShiftPx;
    private PluginHost? _pluginHost;
    private PluginStateStore? _plugins;
    private DeclarativeCardRenderer? _pluginRenderer;
    private CodexQuotaCardView? _codexCardView;
    private QuickNotesCardView? _quickNotesView;
    private bool _pluginTextInputActive;
    private bool _pluginDeactivatedWired;
    private string? _pluginId;
    private bool _pluginPeekActive;
    private string? _pluginPeekId;
    private bool _pluginUserSelected;
    private bool _pluginCardDedicatedMode;
    private bool _pluginPeekDedicatedMode;
    private Func<string, bool>? _isPluginGroupedInToolbar;
    private double _pluginCardWidth = ShelfWidth;
    private double _pluginCardHeight = ExpandedHeight;
    private double _pluginPeekWidth = 280;
    private double _pluginPeekLastCapWidth = PillMaxWidth;
    private PluginRightSplit? _pluginSplitValue;
    private bool _showPluginSplit;
    private bool _pluginSplitHitWired;
    private DispatcherTimer? _pluginLiveTickTimer;
    private string? _selectedCodexAccountKey;
    private int _codexTelemetryRefreshQueued;

    internal Func<DateTimeOffset>? PluginClockOverrideForTest { get; set; }
    internal CodexMultiAccountSnapshot? CodexParitySnapshotOverrideForTest { get; set; }
    internal string? SelectedCodexAccountKeyForTest => _selectedCodexAccountKey;
    internal void NotifyCodexTelemetryChangedForTest() => OnPluginCodexTelemetryChanged();
    internal bool HasActiveAnimationForTest => AnyAnimationActive();
    internal bool PluginCardOpen => _pluginId is not null;
    internal bool PluginPeekActive => _pluginPeekActive;
    internal bool IsPluginCardDedicatedForTest => _pluginCardDedicatedMode;
    internal bool IsPluginPeekDedicatedForTest => _pluginPeekDedicatedMode;
    internal string? PluginPeekIdForTest => _pluginPeekId;
    internal string? SelectedPluginIdForTest => _pluginId;
    internal void BindPluginGroupingPredicate(Func<string, bool>? isGrouped) => _isPluginGroupedInToolbar = isGrouped;
    internal bool PluginSplitShown => _showPluginSplit;
    internal bool IsPluginSplitHitTestVisibleForTest => PluginSplitHitTarget.IsHitTestVisible;
    internal bool IsPluginLiveTickRunningForTest => _pluginLiveTickTimer?.IsEnabled == true;
    internal string PluginPeekTitleForTest => PluginPeekTitle.Text;
    internal string PluginPeekSubtitleForTest => PluginPeekSubtitle.Text;
    internal Rendering.MarqueeText PluginPeekTitleMarqueeForTest => PluginPeekTitle;
    internal Rendering.MarqueeText PluginPeekSubtitleMarqueeForTest => PluginPeekSubtitle;
    internal void TriggerPluginLiveTickForTest() => OnPluginLiveTick(this, EventArgs.Empty);
    internal void RenderPluginPeekForTest(double maxPillWidth) => RenderPluginPeek(maxPillWidth);
    internal CodexQuotaCardView? ActiveCodexCardForTest => _codexCardView;
    internal bool PluginTextInputActiveForTest => _pluginTextInputActive;
    internal bool IsPluginSwapActiveForTest => _pluginSwapActive;
    internal string CurrentCompactLyricForTest => _lyricText;
    internal string? CurrentCompactLyricSubForTest => _lyricSub;

    private DateTimeOffset CurrentPluginUtcNow() => PluginClockOverrideForTest?.Invoke() ?? DateTimeOffset.UtcNow;

    internal void AttachPlugins(PluginHost host)
    {
        DetachPlugins(clearHost: true);
        _pluginHost = host;
        host.BindPower(_powerState);
        host.LyricFormatChanged += RefreshCompactLyricFromPlugins;
        host.RamCleaner.Changed += OnClockRamCleanerChanged;
        host.CodexTelemetryChanged += OnPluginCodexTelemetryChanged;
        AttachPluginsCore(host.Store);
        SyncClockRamVisuals(resizePill: true);
    }

    private CodexMultiAccountSnapshot? GetCodexParitySnapshot() =>
        CodexParitySnapshotOverrideForTest ?? _pluginHost?.CodexParitySnapshot;

    private void OnPluginCodexTelemetryChanged()
    {
        if (_isClosed || _renderingSuspended || _manuallyHidden) return;

        var cardVisible = PluginCardOpen && string.Equals(_pluginId, CodexPackage.Id, StringComparison.Ordinal);
        var peekVisible = _pluginPeekActive && !PluginCardOpen
            && string.Equals(_pluginPeekId, CodexPackage.Id, StringComparison.Ordinal);
        if (!cardVisible && !peekVisible)
            return;

        if (Interlocked.Exchange(ref _codexTelemetryRefreshQueued, 1) != 0)
            return;

        _ = Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            Interlocked.Exchange(ref _codexTelemetryRefreshQueued, 0);
            if (_isClosed || _renderingSuspended || _manuallyHidden || _plugins is null) return;

            if (PluginCardOpen && string.Equals(_pluginId, CodexPackage.Id, StringComparison.Ordinal))
            {
                RenderPluginCard();
            }
            else if (_pluginPeekActive && !PluginCardOpen
                && string.Equals(_pluginPeekId, CodexPackage.Id, StringComparison.Ordinal))
            {
                var prevW = _pluginPeekWidth;
                RenderPluginPeek(_pluginPeekLastCapWidth);
                if (Math.Abs(prevW - _pluginPeekWidth) > 0.5 && !_inApplyState)
                    ApplyState(animate: true);
            }
        });
    }

    private void SelectCodexAccountFromCard(string accountKey)
    {
        if (_isClosed || !PluginCardOpen || !string.Equals(_pluginId, CodexPackage.Id, StringComparison.Ordinal))
            return;

        var parity = GetCodexParitySnapshot();
        if (parity is null || parity.VisibleAccounts.Count == 0)
            return;

        CodexAccountEntry? matched = null;
        for (var i = 0; i < parity.VisibleAccounts.Count; i++)
        {
            if (string.Equals(parity.VisibleAccounts[i].AccountKey, accountKey, StringComparison.Ordinal))
            {
                matched = parity.VisibleAccounts[i];
                break;
            }
        }
        if (matched is null) return;

        var activeKey = parity.ActiveAccount?.AccountKey;
        var nextSelected = !string.IsNullOrEmpty(activeKey)
            && string.Equals(matched.AccountKey, activeKey, StringComparison.Ordinal)
                ? null
                : matched.AccountKey;

        if (string.Equals(_selectedCodexAccountKey, nextSelected, StringComparison.Ordinal))
            return;

        // Mirror AGY Quota account switching: capture the full Codex card into PluginSwapSnapshot
        // and crossfade on the unified 120fps _pluginSwap spring in lockstep with _height,
        // eliminating footer teleportation, empty black voids, and 60fps storyboard desync.
        var shouldCrossFade = _pluginCardOpacity.Current > 0.5 && PluginMotion.ShouldAnimate;
        if (shouldCrossFade)
            CapturePluginSwapSnapshot();
        else
            EndPluginSwapTransition();

        var prevHeight = _pluginCardHeight;
        _selectedCodexAccountKey = nextSelected;
        RenderPluginCard(applyState: false);

        var transitioned = shouldCrossFade && PluginSwapSnapshot.Source is not null;
        if (transitioned)
            StartPluginSwapTransition(isPluginSwitch: true, verticalShift: false);
        else if (shouldCrossFade)
            EndPluginSwapTransition();

        if (Math.Abs(_pluginCardHeight - prevHeight) > 0.5 && !_inApplyState)
            ApplyState(animate: true);
        else if (transitioned)
            HookRender();
    }

    private (string? Line, string? Sub) FormatCompactLyricWithPlugins(
        Contracts.IslandActivity activity,
        string? line,
        string? sub) =>
        _pluginHost is not null ? _pluginHost.FormatCompactLyric(activity, line, sub) : (line, sub);

    private void RefreshCompactLyricFromPlugins()
    {
        if (_isClosed || _activity is null || !string.Equals(_activity.ProviderId, MediaViewId, StringComparison.Ordinal))
            return;
        SetActivity(_activity);
    }

    internal void AttachPlugins(PluginStateStore store)
    {
        DetachPlugins(clearHost: true);
        AttachPluginsCore(store);
    }

    private void AttachPluginsCore(PluginStateStore store)
    {
        _plugins = store;
        store.Changed += UpdatePluginSlot;
        store.Notice += OnPluginNotice;
        if (!_pluginDeactivatedWired)
        {
            Deactivated += OnPluginWindowDeactivated;
            _pluginDeactivatedWired = true;
        }
        UpdatePluginSlot("");
    }

    private void OnClockRamCleanerChanged() => SyncClockRamVisuals(resizePill: true);

    private void OnPluginNotice(string id, string key, string text) => OfferPluginNotice(id, key, text);

    private void OnPluginWindowDeactivated(object? sender, EventArgs e) => EndPluginTextInput();

    private void BeginPluginTextInput()
    {
        if (_isClosed || !PluginCardOpen || _pluginTextInputActive) return;
        _pluginTextInputActive = true;
        WindowInterop.SetNoActivate(this, noActivate: false);
        try { Activate(); }
        catch (Exception ex) { Diag.RecordSwallowed("IslandWindow.Plugins", ex); }
    }

    private void EndPluginTextInput()
    {
        if (!_pluginTextInputActive) return;
        _pluginTextInputActive = false;
        WindowInterop.SetNoActivate(this, noActivate: true);
        if (PluginCardOpen && !IsInteractionPreventingAutoCollapse())
            ScheduleAutoCollapse(LeaveCollapseDelay);
    }

    private void DetachPlugins(bool clearHost = true)
    {
        EndPluginTextInput();
        StopPluginLiveTickTimer();
        UnsubscribePluginCard();
        _pluginPeekActive = false;
        _pluginPeekDedicatedMode = false;
        _pluginCardDedicatedMode = false;
        _pluginPeekId = null;
        _pluginUserSelected = false;
        _selectedCodexAccountKey = null;
        if (IsPluginToolbarViewId(_lockedView))
            _lockedView = null;
        Interlocked.Exchange(ref _codexTelemetryRefreshQueued, 0);
        if (_plugins is not null)
        {
            _plugins.Changed -= UpdatePluginSlot;
            _plugins.Notice -= OnPluginNotice;
        }
        _plugins = null;
        _pluginNotices.ClearPending();
        _pluginHost?.NotifyCodexVisibility(false);
        if (clearHost && _pluginHost is not null)
        {
            _pluginHost.LyricFormatChanged -= RefreshCompactLyricFromPlugins;
            _pluginHost.RamCleaner.Changed -= OnClockRamCleanerChanged;
            _pluginHost.CodexTelemetryChanged -= OnPluginCodexTelemetryChanged;
            _pluginHost.RamCleaner.SetCardOpen(false);
            _pluginHost = null;
        }
        UpdateClockRamButtonVisuals();
    }

    private void EnsurePluginSplitHitWired()
    {
        if (_pluginSplitHitWired) return;
        _pluginSplitHitWired = true;

        PluginSplitHitTarget.MouseLeftButtonDown += (_, e) =>
        {
            e.Handled = true;
            _islandBodyPressed = false;
        };
        PluginSplitHitTarget.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            _islandBodyPressed = false;
            OpenPluginFromRightSplit();
        };
    }

    internal bool ClickPluginSplitForTest() => OpenPluginFromRightSplit();

    private bool OpenPluginFromRightSplit()
    {
        if (_isClosed || !_showPluginSplit || _plugins is null) return false;
        if (_plugins.RightId is not { } rightId || _plugins.Find(rightId) is null) return false;
        _pluginUserSelected = true;
        _pluginPeekId = rightId;
        SelectPlugin(rightId);
        return true;
    }

    private IReadOnlyList<PluginView> GetGroupedEnabledPlugins()
    {
        if (_plugins is null || _plugins.Enabled.Count == 0 || _isPluginGroupedInToolbar is null)
            return [];

        List<PluginView>? grouped = null;
        foreach (var view in _plugins.Enabled)
        {
            if (_isPluginGroupedInToolbar(view.Id))
            {
                grouped ??= [];
                grouped.Add(view);
            }
        }
        return grouped is null ? [] : grouped;
    }

    private IReadOnlyList<PluginView> ResolveCardTabList(PluginView selected)
    {
        if (_pluginCardDedicatedMode)
            return [selected];

        var grouped = GetGroupedEnabledPlugins();
        if (grouped.Count > 0)
        {
            for (var i = 0; i < grouped.Count; i++)
            {
                if (string.Equals(grouped[i].Id, selected.Id, StringComparison.Ordinal))
                    return grouped;
            }
        }

        return _plugins?.Enabled ?? [selected];
    }

    private string? ResolveDefaultGroupedPeekPluginId() => ResolveDefaultPeekPluginId(groupedOnly: true);

    private string? ResolveDefaultPeekPluginId(bool groupedOnly = false)
    {
        if (_plugins is null || _plugins.Enabled.Count == 0) return null;

        IReadOnlyList<PluginView> pool = groupedOnly ? GetGroupedEnabledPlugins() : [];
        if (pool.Count == 0)
            pool = _plugins.Enabled;

        bool InPool(string? id)
        {
            if (string.IsNullOrEmpty(id)) return false;
            for (var i = 0; i < pool.Count; i++)
            {
                if (string.Equals(pool[i].Id, id, StringComparison.Ordinal))
                    return true;
            }
            return false;
        }

        if (_pluginUserSelected && InPool(_pluginPeekId))
            return _pluginPeekId;

        if (InPool(CodexPackage.Id))
            return CodexPackage.Id;

        if (InPool(_pluginPeekId))
            return _pluginPeekId;


        return pool[0].Id;
    }

    internal void ToggleDedicatedPluginFromToolbar(string pluginId, bool preferPeek)
    {
        if (_plugins is null || _isClosed || string.IsNullOrWhiteSpace(pluginId)) return;

        if (_plugins.Find(pluginId) is null)
        {
            ExitPluginPeek(unlockToolbar: true, applyState: false);
            ApplyState(animate: true);
            _plugins.OpenSettings();
            return;
        }

        var tileId = App.ToolbarCatalog.PluginTileId(pluginId);
        var alreadyShowingThisDedicated =
            (_pluginPeekActive && _pluginPeekDedicatedMode && string.Equals(_pluginPeekId, pluginId, StringComparison.Ordinal))
            || (PluginCardOpen && _pluginCardDedicatedMode && string.Equals(_pluginId, pluginId, StringComparison.Ordinal));

        if (alreadyShowingThisDedicated)
        {
            ExitPluginPeek(unlockToolbar: true, applyState: true);
            return;
        }

        // Cleanly release any previously locked standard view (e.g. AGY, Weather, Battery)
        if (_lockedView is not null && !IsPluginToolbarViewId(_lockedView))
        {
            _lockedView = null;
            SetPeek(null);
        }
        else if (_peeking is not null)
        {
            SetPeek(null);
        }

        if (preferPeek)
        {
            if (_pluginPeekActive || PluginCardOpen)
                ExitPluginPeek(unlockToolbar: true, applyState: false);

            ClearCompetingOverlaysFor(OverlayTarget.PluginPeek);
            _collapseTimer.Stop();
            CancelMusicSeek();
            _expanded = false;
            if (_snapshotActive) EndContentTransition();

            _lockedView = tileId;
            _pluginPeekActive = true;
            _pluginPeekDedicatedMode = true;
            _pluginCardDedicatedMode = false;
            _pluginPeekId = pluginId;
            _pluginUserSelected = true;
            _plugins.Select(pluginId);
            RenderPluginPeek(_pluginPeekLastCapWidth);

            ApplyState(animate: true);
            SyncCodexVisibility();
            if (_toolbarOpen) RefreshToolbarStates();
            return;
        }

        // Card-first dedicated plugin: open expanded card directly in dedicated mode (no _tabTrack!)
        _pluginPeekActive = false;
        _pluginPeekDedicatedMode = false;
        _pluginUserSelected = true;
        _lockedView = tileId;
        SelectPlugin(pluginId, dedicatedMode: true);
    }

    internal void TogglePluginPeekFromToolbar()
    {
        if (_plugins is null || _isClosed) return;
        if (_plugins.Enabled.Count == 0)
        {
            ExitPluginPeek(unlockToolbar: true, applyState: false);
            ApplyState(animate: true);
            _plugins.OpenSettings();
            return;
        }

        var hubAlreadyActive = (_pluginPeekActive && !_pluginPeekDedicatedMode)
            || (PluginCardOpen && !_pluginCardDedicatedMode)
            || string.Equals(_lockedView, PluginsViewId, StringComparison.Ordinal);
        if (hubAlreadyActive)
        {
            ExitPluginPeek(unlockToolbar: true, applyState: true);
            return;
        }

        if (_pluginPeekActive || PluginCardOpen)
            ExitPluginPeek(unlockToolbar: true, applyState: false);

        // Cleanly release any previously locked standard view (e.g. AGY, Weather, Battery)
        if (_lockedView is not null || _peeking is not null)
        {
            _lockedView = null;
            SetPeek(null);
        }

        ClearCompetingOverlaysFor(OverlayTarget.PluginPeek);
        _collapseTimer.Stop();
        CancelMusicSeek();
        _expanded = false;
        if (_snapshotActive) EndContentTransition();

        _lockedView = PluginsViewId;
        _pluginPeekActive = true;
        _pluginPeekDedicatedMode = false;
        _pluginCardDedicatedMode = false;
        _pluginPeekId = ResolveDefaultGroupedPeekPluginId();
        if (_pluginPeekId is not null)
        {
            _plugins.Select(_pluginPeekId);
            RenderPluginPeek(_pluginPeekLastCapWidth);
        }

        ApplyState(animate: true);
        SyncCodexVisibility();
        if (_toolbarOpen) RefreshToolbarStates();
    }

    internal void OnPluginToolbarGroupingChanged(string? pluginId, bool dedicated)
    {
        if (_isClosed || _plugins is null) return;

        if (!string.IsNullOrEmpty(pluginId) && !dedicated)
        {
            var activeDedicated =
                (_pluginCardDedicatedMode && string.Equals(_pluginId, pluginId, StringComparison.Ordinal))
                || (_pluginPeekDedicatedMode && string.Equals(_pluginPeekId, pluginId, StringComparison.Ordinal));
            if (activeDedicated)
            {
                ExitPluginPeek(unlockToolbar: true, applyState: true);
                return;
            }
        }

        if (PluginCardOpen && !_pluginCardDedicatedMode)
        {
            var grouped = GetGroupedEnabledPlugins();
            if (_isPluginGroupedInToolbar is not null && grouped.Count == 0)
            {
                ExitPluginPeek(unlockToolbar: true, applyState: true);
                return;
            }
            if (grouped.Count > 0 && (_pluginId is null || !grouped.Any(v => string.Equals(v.Id, _pluginId, StringComparison.Ordinal))))
            {
                SelectPlugin(grouped[0].Id, dedicatedMode: false);
                return;
            }
            RenderPluginCard();
            SyncCodexVisibility();
        }
        else if (_pluginPeekActive && !_pluginPeekDedicatedMode)
        {
            var grouped = GetGroupedEnabledPlugins();
            if (_isPluginGroupedInToolbar is not null && grouped.Count == 0)
            {
                ExitPluginPeek(unlockToolbar: true, applyState: true);
                return;
            }
            if (grouped.Count > 0 && (_pluginPeekId is null || !grouped.Any(v => string.Equals(v.Id, _pluginPeekId, StringComparison.Ordinal))))
            {
                _pluginPeekId = ResolveDefaultGroupedPeekPluginId();
                if (_pluginPeekId is not null)
                {
                    _plugins.Select(_pluginPeekId);
                    RenderPluginPeek(_pluginPeekLastCapWidth);
                    ApplyState(animate: true);
                    SyncCodexVisibility();
                }
            }
        }

        if (_toolbarOpen) RefreshToolbarStates();
    }

    internal void ExitPluginPeek(bool unlockToolbar = true, bool applyState = true)
    {
        var changed = _pluginPeekActive || PluginCardOpen;
        UnsubscribePluginCard();
        _pluginPeekActive = false;
        _pluginPeekDedicatedMode = false;
        _pluginCardDedicatedMode = false;
        if (unlockToolbar && IsPluginToolbarViewId(_lockedView))
        {
            _lockedView = null;
            changed = true;
        }
        StopPluginLiveTickTimer();
        SyncCodexVisibility();
        if (changed && applyState && !_isClosed)
            ApplyState(animate: true);
        if (_toolbarOpen) RefreshToolbarStates();
    }

    private void OpenPluginCardFromPeek()
    {
        if (_plugins is null || _isClosed) return;
        var id = (_pluginPeekId is not null && _plugins.Find(_pluginPeekId) is not null)
            ? _pluginPeekId
            : ResolveDefaultPeekPluginId(groupedOnly: !_pluginPeekDedicatedMode);
        if (id is null)
        {
            ExitPluginPeek(unlockToolbar: true, applyState: true);
            return;
        }
        SelectPlugin(id, dedicatedMode: _pluginPeekDedicatedMode);
    }

    private void UpdatePluginSlot(string id)
    {
        if (_plugins is null || _isClosed) return;
        if (_plugins.Find(id) is null)
        {
            _pluginNotices.Remove(id);
            if (id == CodexPackage.Id) ClearAgentAlerts(CodexPackage.Id);
            if (_activeMilestoneBanner is { Kind: SideBannerKind.PluginNotice } active && active.OwnerProviderId == id)
            {
                StopMilestoneBannerTimer();
                AdvanceMilestoneBannerQueue();
            }
        }

        var stateNeedsApply = false;

        if (_pluginPeekActive)
        {
            if (_pluginPeekId is null || _plugins.Find(_pluginPeekId) is null)
            {
                if (_pluginPeekDedicatedMode)
                {
                    ExitPluginPeek(unlockToolbar: true, applyState: true);
                    stateNeedsApply = false;
                }
                else
                {
                    _pluginUserSelected = false;
                    var next = ResolveDefaultGroupedPeekPluginId();
                    if (next is null)
                    {
                        ExitPluginPeek(unlockToolbar: true, applyState: true);
                        stateNeedsApply = false;
                    }
                    else
                    {
                        _pluginPeekId = next;
                        _plugins.Select(next);
                        if (!PluginCardOpen)
                        {
                            RenderPluginPeek(_pluginPeekLastCapWidth);
                            stateNeedsApply = true;
                        }
                    }
                }
            }
            else if (!PluginCardOpen)
            {
                var prevW = _pluginPeekWidth;
                RenderPluginPeek(_pluginPeekLastCapWidth);
                if (Math.Abs(prevW - _pluginPeekWidth) > 0.5)
                    stateNeedsApply = true;
            }
        }

        var right = _plugins.RightId is { } chosen && _plugins.Find(chosen) is { Freshness: PluginFreshness.Fresh } view
            ? view.Snapshot?.RightSplit : null;
        if (right != _pluginSplitValue)
        {
            _pluginSplitValue = right;
            PluginSplitText.Text = right?.Text ?? "";
            PluginSplitText.Width = right?.RingValue is not null ? 40 : 76;
            PluginRingHost.Visibility = right?.RingValue is not null ? Visibility.Visible : Visibility.Collapsed;
            if (right?.RingValue is { } value)
                PluginRing.StrokeDashArray = new DoubleCollection { value * 6 * Math.PI, 20 };
            UpdatePluginTheme();
            stateNeedsApply = true;
        }

        if (stateNeedsApply && !_inApplyState)
            ApplyState(animate: true);

        SyncCodexVisibility();
    }

    private void UpdatePluginTheme()
    {
        var light = _lightSurface.Current > 0.5;
        PluginRing.Stroke = DeclarativeCardRenderer.Tone(_pluginSplitValue?.Tone, light);
        if (PluginCardOpen)
        {
            if ((_codexCardView is not null && _codexCardView.Light != light)
                || (_quickNotesView is not null && _pluginId == QuickNotesPlugin.Id && _quickNotesView.Light != light)
                || (_pluginRenderer is not null && _pluginRenderer.Light != light))
            {
                RenderPluginCard();
            }
        }
        if (_pluginPeekActive || PluginPeekContent.Visibility == Visibility.Visible)
            RenderPluginPeek(_pluginPeekLastCapWidth);
    }

    internal void OpenPluginCard()
    {
        if (_plugins is null || _isClosed) return;
        if (ResolveDefaultPeekPluginId() is not { } targetId)
        {
            ApplyState(animate: true);
            _plugins.OpenSettings();
            return;
        }
        SelectPlugin(targetId);
    }

    internal void OpenPluginCard(string pluginId)
    {
        if (_plugins is null || _isClosed) return;
        if (_plugins.Find(pluginId) is null)
        {
            OpenPluginCard();
            return;
        }
        _pluginUserSelected = true;
        SelectPlugin(pluginId);
    }

    private void SelectPluginFromCard(string id)
    {
        _pluginUserSelected = true;
        SelectPlugin(id, dedicatedMode: false);
    }

    private void SelectPlugin(string id, bool dedicatedMode = false)
    {
        if (_plugins?.Find(id) is null || _isClosed) return;
        var switchingPlugin = PluginCardOpen
            && !string.Equals(_pluginId, id, StringComparison.Ordinal)
            && _pluginCardOpacity.Current > 0.5
            && PluginMotion.ShouldAnimate;

        if (switchingPlugin)
            CapturePluginSwapSnapshot();
        else
            EndPluginSwapTransition();

        ClearCompetingOverlaysFor(OverlayTarget.PluginCard);
        _collapseTimer.Stop();
        CancelMusicSeek();
        _expanded = false;
        if (_snapshotActive) EndContentTransition();
        if (!PluginCardOpen)
        {
            _plugins.Changed += OnPluginCardChanged;
            _plugins.Renewed += OnPluginCardRenewed;
        }
        _pluginId = id;
        _pluginPeekId = id;
        _pluginCardDedicatedMode = dedicatedMode;
        if (!string.Equals(id, CodexPackage.Id, StringComparison.Ordinal))
            _selectedCodexAccountKey = null;
        _pluginHost?.RamCleaner.SetCardOpen(id == RamCleanerPlugin.Id);
        _plugins.Select(id);
        DismissMilestoneIfViewingCurrent();
        RenderPluginCard(applyState: false);
        if (switchingPlugin && PluginSwapSnapshot.Source is not null)
            StartPluginSwapTransition(isPluginSwitch: true);
        ApplyState(animate: true);
        SyncCodexVisibility();
        if (_toolbarOpen) RefreshToolbarStates();
        if (PluginCardOpen && !IsInteractionPreventingAutoCollapse())
            ScheduleAutoCollapse(LeaveCollapseDelay);
    }

    private void CapturePluginSwapSnapshot()
    {
        if (_pluginSwapActive)
            EndPluginSwapTransition();

        try
        {
            var dipW = PluginContent.ActualWidth > 1 ? PluginContent.ActualWidth : PluginContentHost.Width;
            var dipH = PluginContent.ActualHeight > 1 ? PluginContent.ActualHeight : PluginContent.DesiredSize.Height;
            if (dipW <= 1 || dipH <= 1) return;

            var dpi = VisualTreeHelper.GetDpi(this);
            var pxW = Math.Max(1, (int)Math.Ceiling(dipW * dpi.DpiScaleX));
            var pxH = Math.Max(1, (int)Math.Ceiling(dipH * dpi.DpiScaleY));
            var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap(
                pxW,
                pxH,
                96.0 * dpi.DpiScaleX,
                96.0 * dpi.DpiScaleY,
                PixelFormats.Pbgra32);

            rtb.Render(PluginContent);
            rtb.Freeze();

            PluginSwapSnapshot.Source = rtb;
            PluginSwapSnapshot.Visibility = Visibility.Visible;
            PluginSwapSnapshot.Opacity = 1.0;
            PluginSwapOutShift.Y = 0;
        }
        catch (Exception ex)
        {
            Diag.RecordSwallowed("IslandWindow.Plugins", ex);
            PluginSwapSnapshot.Source = null;
            PluginSwapSnapshot.Visibility = Visibility.Collapsed;
        }
    }

    private void StartPluginSwapTransition(bool isPluginSwitch, bool verticalShift = true)
    {
        if (!PluginMotion.ShouldAnimate || PluginSwapSnapshot.Source is null)
        {
            EndPluginSwapTransition();
            return;
        }

        _pluginSwapOutShiftPx = verticalShift
            ? (isPluginSwitch ? PluginMotion.CardSwitchOutShiftPx : PluginMotion.CardRefreshOutShiftPx)
            : 0;
        _pluginSwapInShiftPx = verticalShift
            ? (isPluginSwitch ? PluginMotion.CardSwitchInShiftPx : PluginMotion.CardRefreshInShiftPx)
            : 0;
        _pluginSwap.Configure(
            isPluginSwitch ? PluginMotion.CardSwitchStiffness : PluginMotion.CardRefreshStiffness,
            isPluginSwitch ? PluginMotion.CardSwitchDamping : PluginMotion.CardRefreshDamping);
        _pluginSwapActive = true;
        _pluginSwap.SnapTo(0);
        _pluginSwap.SetTarget(1);
        ApplyPluginSwapVisuals();
        HookRender();
    }

    private void ApplyPluginSwapVisuals()
    {
        var swap = Math.Clamp(_pluginSwap.Current, 0, 1);
        // Match AGY Quota's crisp staggered crossfade: outgoing clears before 100ms so
        // removed sections (e.g. Model Usage) never ghost over the incoming account footer.
        var fadeOut = Math.Clamp(1.0 - (swap * 1.65), 0, 1);
        var fadeIn = Math.Clamp((swap - 0.12) / 0.65, 0, 1);

        if (PluginSwapSnapshot.Source is not null)
        {
            PluginSwapSnapshot.Opacity = fadeOut;
            PluginSwapOutShift.Y = (1.0 - fadeOut) * -_pluginSwapOutShiftPx;
        }

        PluginContent.Opacity = fadeIn;
        PluginSwapInShift.Y = (1.0 - fadeIn) * _pluginSwapInShiftPx;
    }

    private void EndPluginSwapTransition()
    {
        _pluginSwapActive = false;
        _pluginSwap.SnapTo(1);
        PluginSwapSnapshot.Visibility = Visibility.Collapsed;
        PluginSwapSnapshot.Source = null;
        PluginSwapSnapshot.Opacity = 0;
        PluginSwapOutShift.Y = 0;
        PluginContent.Opacity = 1;
        PluginSwapInShift.Y = 0;
    }

    private const double PluginCardGenericPadV = 18.0;
    private double _pluginCardPadV = PluginCardGenericPadV;

    internal double PluginCardTargetHeightForTest => _pluginCardHeight;
    internal double PluginCardPadVForTest => _pluginCardPadV;
    internal double ExpectedPluginCardCanvasHeightForTest => ShelfCanvasFor(_pluginCardHeight);
    internal double ExpectedRequiredWindowHeightForTest => ScaleWindowDimension(ComputeRequiredWindowHeight(_canvasHeight));
    internal double? CodexMaxContentHeightOverrideForTest { get; set; }

    private void EnsurePluginCardCanvasHeight(double cardHeight)
    {
        var canvas = Math.Max(_canvasHeight, ShelfCanvasFor(cardHeight));
        if (canvas > _canvasHeight + 0.5)
        {
            SetCanvasHeight(canvas);
            ApplyVisuals();
            return;
        }

        var requiredWindow = ComputeRequiredWindowHeight(_canvasHeight);
        if (_toolbarOpen || ScaleWindowDimension(requiredWindow) > Height + 0.5)
            ApplyRequiredWindowHeight(requiredWindow);
    }

    private double ResolveCodexCardMaxContentHeight()
    {
        if (CodexMaxContentHeightOverrideForTest is { } forced && double.IsFinite(forced) && forced > 0)
            return forced;

        var scale = double.IsFinite(_islandScale) && _islandScale > 0
            ? _islandScale
            : AppConfig.StandardScaleFactor;
        return Math.Clamp((SystemParameters.WorkArea.Height / scale) - 144, 120, AgyQuotaMaxHeight);
    }

    private void SyncCodexCardLayout(bool applyState)
    {
        if (_codexCardView is null) return;
        var maxContentHeight = ResolveCodexCardMaxContentHeight();
        _codexCardView.MaxHeight = maxContentHeight;
        var measured = _codexCardView.MeasureContentHeight(AgyQuotaContentWidth, maxContentHeight);
        var height = Math.Max(ExpandedHeight, Math.Ceiling(measured + (2 * AgyQuotaPadV)));

        var geometryChanged = Math.Abs(height - _pluginCardHeight) > 0.5
            || Math.Abs(_height.Target - height) > 0.5
            || Math.Abs(_width.Target - _pluginCardWidth) > 0.5;

        _pluginCardHeight = height;
        EnsurePluginCardCanvasHeight(height);

        if (applyState && geometryChanged && !_inApplyState)
            ApplyState(animate: true);
    }

    private static double MeasureGenericPluginCardHeight(FrameworkElement view, double width, double maxHeight)
    {
        double contentHeight = 0;
        if (view is System.Windows.Controls.ContentControl cc && cc.Content is UIElement contentEl)
        {
            InvalidatePluginSubtreeMeasure(contentEl);
            contentEl.Measure(new Size(width, double.PositiveInfinity));
            contentHeight = contentEl.DesiredSize.Height;
        }

        view.InvalidateMeasure();
        view.Measure(new Size(width, maxHeight));
        return Math.Min(maxHeight, Math.Max(view.DesiredSize.Height, contentHeight));
    }

    private static void InvalidatePluginSubtreeMeasure(DependencyObject node)
    {
        if (node is UIElement element)
            element.InvalidateMeasure();

        var count = VisualTreeHelper.GetChildrenCount(node);
        if (count > 0)
        {
            for (var i = 0; i < count; i++)
                InvalidatePluginSubtreeMeasure(VisualTreeHelper.GetChild(node, i));
        }
        else if (node is System.Windows.Controls.ContentControl cc && cc.Content is DependencyObject content)
        {
            InvalidatePluginSubtreeMeasure(content);
        }
        else if (node is System.Windows.Controls.Decorator dec && dec.Child is DependencyObject child)
        {
            InvalidatePluginSubtreeMeasure(child);
        }
        else if (node is System.Windows.Controls.Panel panel)
        {
            foreach (UIElement childEl in panel.Children)
                InvalidatePluginSubtreeMeasure(childEl);
        }
    }

    private void OnPluginCardRenewed(string id)
    {
        if (_plugins is null || _pluginId != id || _codexCardView is null) return;
        if (_plugins.Find(id) is not { } selected) return;
        var parity = string.Equals(selected.Id, CodexPackage.Id, StringComparison.Ordinal)
            ? GetCodexParitySnapshot()
            : null;
        NormalizeSelectedCodexAccountKey(parity);
        var tabList = ResolveCardTabList(selected);
        var layoutChanged = _codexCardView.Update(selected, tabList, _lightSurface.Current > 0.5, CurrentPluginUtcNow(), parity, _selectedCodexAccountKey);
        if (layoutChanged)
            SyncCodexCardLayout(applyState: true);
        else
            EnsurePluginCardCanvasHeight(_pluginCardHeight);
    }

    private void NormalizeSelectedCodexAccountKey(CodexMultiAccountSnapshot? parity)
    {
        if (string.IsNullOrEmpty(_selectedCodexAccountKey))
            return;

        if (parity is null || parity.VisibleAccounts.Count == 0)
        {
            _selectedCodexAccountKey = null;
            return;
        }

        for (var i = 0; i < parity.VisibleAccounts.Count; i++)
        {
            if (string.Equals(parity.VisibleAccounts[i].AccountKey, _selectedCodexAccountKey, StringComparison.Ordinal))
                return;
        }

        _selectedCodexAccountKey = null;
    }

    private void OnPluginCardChanged(string id)
    {
        if (_plugins is null || _pluginId is null) return;
        if (_plugins.Find(_pluginId) is null)
        {
            if (_pluginCardDedicatedMode)
            {
                ExitPluginPeek(unlockToolbar: true, applyState: true);
                return;
            }
            _pluginUserSelected = false;
            if (ResolveDefaultGroupedPeekPluginId() is { } next) SelectPlugin(next, dedicatedMode: false);
            else ExitPluginPeek(unlockToolbar: true, applyState: true);
            return;
        }
        RenderPluginCard();
        SyncCodexVisibility();
    }

    private void RenderPluginCard(bool applyState = true)
    {
        if (_pluginId is null || _plugins?.Find(_pluginId) is not { } selected) return;
        var light = _lightSurface.Current > 0.5;
        var tabList = ResolveCardTabList(selected);
        if (CodexQuotaModelBuilder.IsCodexPlugin(selected.Id))
        {
            EndPluginTextInput();
            _pluginRenderer = null;
            _quickNotesView = null;
            var newlyAttached = false;
            if (_codexCardView is null)
            {
                _codexCardView = new CodexQuotaCardView(
                    SelectPluginFromCard,
                    id => _plugins?.Retry(id),
                    SelectCodexAccountFromCard);
                newlyAttached = true;
            }
            if (!ReferenceEquals(PluginContent.Content, _codexCardView))
            {
                PluginContent.Content = _codexCardView;
                newlyAttached = true;
            }

            var parity = string.Equals(selected.Id, CodexPackage.Id, StringComparison.Ordinal)
                ? GetCodexParitySnapshot()
                : null;
            NormalizeSelectedCodexAccountKey(parity);

            var hostReconfigured = newlyAttached
                || Math.Abs(_pluginCardWidth - AgyQuotaCardWidth) > 0.5
                || PluginContentHost.Visibility != Visibility.Visible;
            _pluginCardWidth = AgyQuotaCardWidth;
            _pluginCardPadV = AgyQuotaPadV;
            PluginContentHost.Width = AgyQuotaContentWidth;
            PluginContentHost.Visibility = Visibility.Visible;
            var changed = _codexCardView.Update(selected, tabList, light, CurrentPluginUtcNow(), parity, _selectedCodexAccountKey);
            if (changed || hostReconfigured)
                SyncCodexCardLayout(applyState);
            return;
        }

        _codexCardView = null;
        _pluginCardPadV = PluginCardGenericPadV;
        var scale = double.IsFinite(_islandScale) && _islandScale > 0
            ? _islandScale
            : AppConfig.StandardScaleFactor;
        FrameworkElement activeView;
        double genericMaxHeight;
        if (_pluginId == QuickNotesPlugin.Id && _pluginHost is { } host)
        {
            _pluginRenderer = null;
            _quickNotesView ??= new QuickNotesCardView(host.Notes, SelectPluginFromCard, BeginPluginTextInput, EndPluginTextInput);
            if (!ReferenceEquals(PluginContent.Content, _quickNotesView))
                PluginContent.Content = _quickNotesView;
            _pluginCardWidth = ShelfWidth;
            PluginContentHost.Width = ShelfContentWidth;
            PluginContentHost.Visibility = Visibility.Visible;
            _quickNotesView.Update(tabList, light);
            genericMaxHeight = Math.Clamp((SystemParameters.WorkArea.Height / scale) - 144, 80, 310);
            _quickNotesView.MaxHeight = genericMaxHeight;
            activeView = _quickNotesView;
        }
        else
        {
            EndPluginTextInput();
            _quickNotesView = null;
            if (_pluginRenderer is null)
            {
                _pluginRenderer = new DeclarativeCardRenderer(
                    SelectPluginFromCard,
                    id => _plugins?.Retry(id),
                    (id, actionId) => _plugins?.InvokeAction(id, actionId));
                PluginContent.Content = _pluginRenderer;
            }
            else if (!ReferenceEquals(PluginContent.Content, _pluginRenderer))
            {
                PluginContent.Content = _pluginRenderer;
            }

            _pluginCardWidth = ShelfWidth;
            PluginContentHost.Width = ShelfContentWidth;
            PluginContentHost.Visibility = Visibility.Visible;
            _pluginRenderer.Update(selected, tabList, light);
            genericMaxHeight = Math.Clamp((SystemParameters.WorkArea.Height / scale) - 144, 80, 296);
            _pluginRenderer.MaxHeight = genericMaxHeight;
            activeView = _pluginRenderer;
        }

        var genericMeasured = MeasureGenericPluginCardHeight(activeView, ShelfContentWidth, genericMaxHeight);
        var genericHeight = Math.Max(ExpandedHeight, Math.Ceiling(genericMeasured + (2 * PluginCardGenericPadV)));
        if (ReferenceEquals(activeView, _pluginRenderer))
            _pluginRenderer?.ScrollToHomeIfChanged();

        var genericChanged = Math.Abs(genericHeight - _pluginCardHeight) > 0.5
            || Math.Abs(_height.Target - genericHeight) > 0.5
            || Math.Abs(_width.Target - _pluginCardWidth) > 0.5;

        _pluginCardHeight = genericHeight;
        EnsurePluginCardCanvasHeight(genericHeight);
        if (applyState && genericChanged && !_inApplyState)
            ApplyState(animate: true);
    }

    private (double Left, double Right) PluginPeekSides()
    {
        const double left = CompactPadLeft + CompactArtSize;
        const double gap = (CompactGap + CompactPadRight) / 2.0;
        return (left + gap, gap);
    }

    private void RenderPluginPeek(double maxPillWidth)
    {
        if (_isClosed || _plugins is null) return;
        var cap = double.IsFinite(maxPillWidth) && maxPillWidth >= PillMinWidth
            ? Math.Min(PillMaxWidth, maxPillWidth)
            : PillMaxWidth;
        _pluginPeekLastCapWidth = cap;

        var id = _pluginPeekId ?? ResolveDefaultPeekPluginId();
        if (id is null || _plugins.Find(id) is not { } selected) return;
        _pluginPeekId = id;

        var light = _lightSurface.Current > 0.5;
        var parity = string.Equals(selected.Id, CodexPackage.Id, StringComparison.Ordinal)
            ? GetCodexParitySnapshot()
            : null;
        var peek = CodexQuotaModelBuilder.BuildCompactPeek(selected, CurrentPluginUtcNow(), parity);
        var ppd = GetPixelsPerDip();

        var peekBecameVisible = PluginPeekContent.Visibility != Visibility.Visible;
        if (peekBecameVisible)
            PluginPeekContent.Visibility = Visibility.Visible;

        // Icon: validated PNG for third-party plugins, semantic-colored glyph for Codex/built-ins
        var loadedPng = peek.IconPath is not null && peek.PackageDirectory is not null
            ? PluginIconLoader.LoadPng(peek.PackageDirectory, peek.IconPath)
            : null;
        if (loadedPng is not null)
        {
            PluginPeekIcon.Source = loadedPng;
            PluginPeekIcon.Visibility = Visibility.Visible;
            PluginPeekGlyph.Visibility = Visibility.Collapsed;
        }
        else
        {
            PluginPeekIcon.Source = null;
            PluginPeekIcon.Visibility = Visibility.Collapsed;
            PluginPeekGlyph.Visibility = Visibility.Visible;
            PluginPeekGlyph.Text = peek.Glyph;
            PluginPeekGlyph.Foreground = peek.Tone == CodexQuotaTone.Unknown
                ? (light ? CreateFrozenBrush(0xB3, 0x1D, 0x1D, 0x1F) : DefaultCompactGlyphBrush)
                : CodexQuotaCardView.ResolveToneBrush(peek.Tone, light);
        }

        PluginPeekArtBackdrop.Background = light
            ? CreateFrozenBrush(0x12, 0x00, 0x00, 0x00)
            : CreateFrozenBrush(0x1F, 0xFF, 0xFF, 0xFF);
        PluginPeekTitle.Foreground = ThemeCompactPrimaryBrush;
        PluginPeekSubtitle.Foreground = light
            ? CreateFrozenBrush(0x8F, 0x1D, 0x1D, 0x1F)
            : CreateFrozenBrush(0x8F, 0xFF, 0xFF, 0xFF);

        var titleChanged = !string.Equals(PluginPeekTitle.Text, peek.Title, StringComparison.Ordinal);
        if (titleChanged)
            PluginPeekTitle.Text = peek.Title;
        var hasBadge = !string.IsNullOrWhiteSpace(peek.BadgeText);
        if (hasBadge)
        {
            PluginPeekBadgeText.Text = peek.BadgeText!;
            PluginPeekBadge.Background = light ? LightPluginPeekBadgeBgBrush : DarkPluginPeekBadgeBgBrush;
            PluginPeekBadgeText.Foreground = light ? LightPluginPeekBadgeFgBrush : DarkPluginPeekBadgeFgBrush;
            PluginPeekBadge.Visibility = Visibility.Visible;
        }
        else
        {
            PluginPeekBadge.Visibility = Visibility.Collapsed;
            PluginPeekBadgeText.Text = string.Empty;
        }

        var (leftInset, rightInset) = PluginPeekSides();
        var availableTextWidth = Math.Max(80.0, Math.Floor(cap - leftInset - rightInset));

        var badgeWidth = hasBadge
            ? 6.0 + 10.0 + MeasureText(peek.BadgeText!, 9.5, FontWeights.SemiBold, ppd)
            : 0.0;
        var hasSubtitleCandidate = !string.IsNullOrEmpty(peek.FullSubtitle)
            || !string.IsNullOrEmpty(peek.MediumSubtitle)
            || !string.IsNullOrEmpty(peek.ShortSubtitle);
        var reservedForSub = hasSubtitleCandidate ? CompactSubGap + 48.0 : 0.0;
        var titleMaxWidth = Math.Min(140.0, Math.Max(56.0, availableTextWidth - badgeWidth - reservedForSub));
        var titleMaxChanged = Math.Abs(PluginPeekTitle.MaxWidth - titleMaxWidth) > 0.01;
        if (titleMaxChanged)
            PluginPeekTitle.MaxWidth = titleMaxWidth;

        var titleWidth = Math.Min(titleMaxWidth, MeasureText(peek.Title, 15, FontWeights.Medium, ppd));
        var prefixWidth = titleWidth + badgeWidth;

        // Pick richest subtitle tier that fits without truncation within current pill width cap
        string chosenSubtitle;
        var subBudget = Math.Max(48.0, availableTextWidth - prefixWidth - CompactSubGap);
        var fullW = MeasureText(peek.FullSubtitle, 12, FontWeights.Normal, ppd);
        if (fullW <= subBudget)
        {
            chosenSubtitle = peek.FullSubtitle;
        }
        else
        {
            var medW = MeasureText(peek.MediumSubtitle, 12, FontWeights.Normal, ppd);
            chosenSubtitle = medW <= subBudget ? peek.MediumSubtitle : peek.ShortSubtitle;
        }

        var subChanged = !string.Equals(PluginPeekSubtitle.Text, chosenSubtitle, StringComparison.Ordinal);
        if (subChanged)
            PluginPeekSubtitle.Text = chosenSubtitle;
        var subMaxChanged = Math.Abs(PluginPeekSubtitle.MaxWidth - subBudget) > 0.01;
        if (subMaxChanged)
            PluginPeekSubtitle.MaxWidth = subBudget;
        var nextSubVis = string.IsNullOrEmpty(chosenSubtitle) ? Visibility.Collapsed : Visibility.Visible;
        var subVisChanged = PluginPeekSubtitle.Visibility != nextSubVis;
        if (nextSubVis == Visibility.Collapsed)
        {
            PluginPeekSubtitle.Visibility = Visibility.Collapsed;
            PluginPeekSubtitle.Pause();
        }
        else
        {
            PluginPeekSubtitle.Visibility = Visibility.Visible;
            if (!_renderingSuspended
                && _pluginPeekActive
                && !PluginCardOpen
                && !(_welcomeActive || _updateBannerActive || _bootGreetingActive)
                && ComputeState() == IslandVisualState.Pill
                && _shelfMode is null
                && !_airpodsActive
                && !_recentMediaActive
                && !_agyQuotaDemoActive)
            {
                PluginPeekSubtitle.Resume();
            }
        }
        PluginPeekTextGroup.Opacity = peek.IsDimmed ? 0.72 : 1.0;

        if ((peekBecameVisible || titleChanged || titleMaxChanged || subChanged || subMaxChanged || subVisChanged)
            && PluginPeekContent.Visibility == Visibility.Visible)
        {
            PluginPeekTextGroup.UpdateLayout();
        }

        var chosenSubW = string.IsNullOrEmpty(chosenSubtitle)
            ? 0.0
            : CompactSubGap + Math.Min(subBudget, MeasureText(chosenSubtitle, 12, FontWeights.Normal, ppd));
        var totalTextW = Math.Min(availableTextWidth, prefixWidth + chosenSubW);
        _pluginPeekWidth = Math.Clamp(Math.Ceiling(leftInset + totalTextW + rightInset), PillMinWidth, cap);
        SyncModelTierFxState();
    }

    private void UnsubscribePluginCard()
    {
        EndPluginTextInput();
        EndPluginSwapTransition();
        if (PluginCardOpen && _plugins is not null)
        {
            _plugins.Changed -= OnPluginCardChanged;
            _plugins.Renewed -= OnPluginCardRenewed;
        }
        _pluginHost?.RamCleaner.SetCardOpen(false);
        _pluginId = null;
        _pluginCardDedicatedMode = false;
        _selectedCodexAccountKey = null;
    }

    private void ClosePluginCard()
    {
        var wasDedicatedCardOnly = _pluginCardDedicatedMode && !_pluginPeekActive;
        UnsubscribePluginCard();
        _expanded = false;
        _collapseTimer.Stop();
        _hoverAutoExpandSuppressedUntilLeave = _hovering;

        if (_pluginPeekActive)
        {
            var peekStillValid = _plugins is not null
                && (_pluginPeekDedicatedMode
                    ? (_pluginPeekId is not null && _plugins.Find(_pluginPeekId) is not null)
                    : ResolveDefaultGroupedPeekPluginId() is not null);
            if (!peekStillValid)
            {
                _pluginPeekActive = false;
                _pluginPeekDedicatedMode = false;
                if (IsPluginToolbarViewId(_lockedView))
                    _lockedView = null;
            }
            else
            {
                RenderPluginPeek(_pluginPeekLastCapWidth);
            }
        }
        else if (wasDedicatedCardOnly || App.ToolbarCatalog.TryExtractPluginId(_lockedView, out _))
        {
            _lockedView = null;
        }

        if (!_pluginPeekActive && _dotMode)
        {
            ReleaseDotHoverIfNotHeld();
        }

        ApplyState(animate: true);
        SyncCodexVisibility();
        if (_toolbarOpen) RefreshToolbarStates();
    }

    private void MaybeCollapsePluginContent()
    {
        if (!PluginCardOpen && _pluginCardOpacity.IsAtRest && _pluginCardOpacity.Current <= 0.004 && (_pluginRenderer is not null || _codexCardView is not null || _quickNotesView is not null))
        {
            EndPluginTextInput();
            EndPluginSwapTransition();
            PluginContentHost.Visibility = Visibility.Collapsed;
            PluginContent.Content = null;
            _pluginRenderer = null;
            _codexCardView = null;
            _quickNotesView = null;
        }
    }

    private void MaybeCollapsePluginPeekContent()
    {
        if ((!_pluginPeekActive || PluginCardOpen) && _pluginPeekOpacity.IsAtRest && _pluginPeekOpacity.Current <= 0.004)
        {
            PluginPeekTitle.Pause();
            PluginPeekSubtitle.Pause();
            if (PluginPeekContent.Visibility == Visibility.Visible)
                PluginPeekContent.Visibility = Visibility.Collapsed;
        }
    }

    private bool ComputeCodexVisible()
    {
        if (_isClosed || _renderingSuspended || _manuallyHidden || _plugins is null) return false;
        if (PluginCardOpen && string.Equals(_pluginId, CodexPackage.Id, StringComparison.Ordinal))
            return true;
        if (_pluginPeekActive && !PluginCardOpen && string.Equals(_pluginPeekId, CodexPackage.Id, StringComparison.Ordinal)
            && ComputeState() == IslandVisualState.Pill)
            return true;
        if (_showPluginSplit && string.Equals(_plugins.RightId, CodexPackage.Id, StringComparison.Ordinal))
            return true;
        return false;
    }

    private void SyncCodexVisibility()
    {
        _pluginHost?.NotifyCodexVisibility(ComputeCodexVisible());
        SyncPluginLiveTickTimer();
    }

    private void SyncPluginLiveTickTimer()
    {
        var activeId = PluginCardOpen ? _pluginId : (_pluginPeekActive && ComputeState() == IslandVisualState.Pill ? _pluginPeekId : null);
        var shouldTick = !_isClosed
            && !_renderingSuspended
            && !_manuallyHidden
            && CodexQuotaModelBuilder.IsCodexPlugin(activeId);

        if (!shouldTick)
        {
            StopPluginLiveTickTimer();
            return;
        }

        if (_pluginLiveTickTimer is null)
        {
            _pluginLiveTickTimer = new DispatcherTimer { Interval = PluginLiveTickInterval };
            _pluginLiveTickTimer.Tick += OnPluginLiveTick;
        }
        if (!_pluginLiveTickTimer.IsEnabled)
            _pluginLiveTickTimer.Start();
    }

    private void StopPluginLiveTickTimer()
    {
        if (_pluginLiveTickTimer is { IsEnabled: true })
            _pluginLiveTickTimer.Stop();
    }

    private void OnPluginLiveTick(object? sender, EventArgs e)
    {
        if (_isClosed || _renderingSuspended)
        {
            StopPluginLiveTickTimer();
            return;
        }

        if (PluginCardOpen && CodexQuotaModelBuilder.IsCodexPlugin(_pluginId))
        {
            RenderPluginCard();
            return;
        }

        if (_pluginPeekActive && !PluginCardOpen && ComputeState() == IslandVisualState.Pill)
        {
            var prevW = _pluginPeekWidth;
            RenderPluginPeek(_pluginPeekLastCapWidth);
            if (Math.Abs(prevW - _pluginPeekWidth) > 0.5)
                ApplyState(animate: true);
            return;
        }

        StopPluginLiveTickTimer();
    }

    internal bool OfferPluginNotice(string id, string noticeId, string text)
    {
        if (_isClosed || _renderingSuspended || _plugins?.Find(id) is null || id == _pluginId ||
            !_pluginNotices.Offer(id, noticeId, text, CurrentMilestoneClockMs())) return false;
        ApplyState(animate: true);
        return true;
    }

    private bool TryDisplayPluginNotice()
    {
        if (_milestoneBannerActive || _milestoneBannerQueue.Count > 0 || _renderingSuspended ||
            _pluginNotices.Take(CurrentMilestoneClockMs(), _pluginId) is not { } item ||
            _plugins?.Find(item.InstanceId) is null) return false;
        ShowMilestoneBanner(new SideBannerItem(SideBannerKind.PluginNotice, item.InstanceId, item.Text, null, true,
            Color.FromRgb(144, 213, 255), Color.FromRgb(21, 92, 128), OnClick: () => SelectPlugin(item.InstanceId)), false);
        return true;
    }
}
