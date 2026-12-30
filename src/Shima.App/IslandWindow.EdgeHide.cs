using System.Windows.Threading;
using Shima.Core;

namespace Shima;

public partial class IslandWindow
{
    // Independent of the user's fixed Dot mode. Never poll global mouse/keyboard idle time:
    // the user can be busy in the browser while the island itself is idle.
    private bool _edgeEnabled, _edgeDocked, _edgeHideBrowser;
    private int _edgeDelaySeconds = 5;
    private DispatcherTimer? _edgeIdleTimer, _edgeRevealTimer;
    private readonly SpringValue _edgeRise = new(0, 310, 36);
    private const double EdgeWidth = 56, EdgeHeight = 4;
    internal bool IsClassicDotEnabled => _dotMode;
    internal bool IsEdgeDocked => _edgeDocked;
    internal bool EdgeTimerActive => _edgeIdleTimer?.IsEnabled == true;
    internal bool EdgeRevealPending => _edgeRevealTimer?.IsEnabled == true;

    internal void SetEdgeHide(bool enabled, int seconds, bool hideBrowser = false)
    {
        seconds = AppConfig.NormalizeEdgeDelay(seconds);
        if (_edgeEnabled == enabled && _edgeDelaySeconds == seconds && _edgeHideBrowser == hideBrowser) return;
        _edgeHideBrowser = hideBrowser;
        _edgeEnabled = enabled;
        _edgeDelaySeconds = seconds;
        ResetEdgeHide();
        if (!_isClosed) ApplyState(animate: true);
    }

    private bool EdgeCanRest => _edgeEnabled && !_dotMode && !_isClosed && !_renderingSuspended
        && !_manuallyHidden && !_startupInteractionLocked && !_startupRevealPending
        && !_welcomeActive && !_bootGreetingActive && !_updateBannerActive && !_whatsNewPromptActive
        && !_expanded && !_toolbarOpen && !_airpodsActive && !_recentMediaActive && !_agyQuotaDemoActive
        && !PluginCardOpen && !_pluginPeekActive && _shelfMode is null && !_draggingOut
        && !_hasTransient && !_milestoneBannerActive && !_mediaBannerActive && !_agyBannerActive
        && !_pluginNotices.HasPending && !EffectivePrivacyStatus.AnyActive
        && _activity is { AutoDismissAfter: null }
        && !EdgePlaybackActive();

    private bool EdgePlaybackActive()
    {
        if (_activity?.IsPlaying != true && !ResolveActualBackgroundMediaPlaying()) return false;
        if (!_edgeHideBrowser) return true;
        var media = _scheduler?.CurrentOf(MediaViewId) ?? _activity;
        return media?.ProviderId != MediaViewId || !Providers.MediaSessionProvider.IsBrowserSource(media.SourceAppId);
    }

    private void ResetEdgeHide()
    {
        _edgeIdleTimer?.Stop();
        _edgeRevealTimer?.Stop();
        _edgeDocked = false;
    }

    private void SyncEdgeHide()
    {
        if (!_edgeEnabled) return;
        if (!EdgeCanRest)
        {
            ResetEdgeHide();
            return;
        }
        if (_edgeDocked) return;
        if (_hovering || _islandBodyPressed)
        {
            _edgeIdleTimer?.Stop();
            return;
        }
        // Do not restart for clock/metadata refreshes.
        if (EdgeTimerActive) return;
        if (_edgeIdleTimer is null)
        {
            _edgeIdleTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher);
            _edgeIdleTimer.Tick += (_, _) => DockAfterIdle();
        }
        _edgeIdleTimer.Interval = TimeSpan.FromSeconds(_edgeDelaySeconds);
        _edgeIdleTimer.Start();
    }

    internal void DockAfterIdle()
    {
        if (!EdgeTimerActive) return;
        _edgeIdleTimer!.Stop();
        if (!EdgeCanRest || _hovering || _islandBodyPressed) return;
        _edgeDocked = true;
        ApplyState(animate: true);
    }

    private void OnEdgeInteractionChanged()
    {
        if (!_edgeEnabled || _isClosed) return;
        if (_edgeDocked && !EdgeCanRest) ApplyState(animate: true);
        else SyncEdgeHide();
    }

    private void ArmEdgeReveal()
    {
        if (_edgeRevealTimer is null)
        {
            _edgeRevealTimer = new DispatcherTimer(DispatcherPriority.Input, Dispatcher)
                { Interval = TimeSpan.FromMilliseconds(200) };
            _edgeRevealTimer.Tick += (_, _) => RevealFromEdge();
        }
        if (!EdgeRevealPending) _edgeRevealTimer.Start();
    }

    internal void RevealFromEdge()
    {
        _edgeRevealTimer?.Stop();
        if (!_edgeDocked || !_hovering || _isClosed || _renderingSuspended || _manuallyHidden) return;
        _edgeDocked = false;
        // The pointer is still over the handle. Reveal the pill first to prevent
        // hover-to-expand from stealing a click intended for the browser.
        _hoverAutoExpandSuppressedUntilLeave = true;
        ApplyState(animate: true);
    }
}
