using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using Shima.Core;
using Shima.Interop;

namespace Shima;

public partial class IslandWindow
{
    private const uint NoRepeat = 0x4000;
    private const int SingleRightClickDeferMs = 240;

    private sealed record BindingInfo(int Id, uint Mods, uint Key, string Label, bool IsIslandRightDoubleClick = false);
    private readonly Dictionary<HotkeyKind, BindingInfo> _bindings = new();
    private readonly Dictionary<HotkeyKind, string> _startupKeys = new();
    private readonly MouseRightDoubleClickDetector _rightDblDetector = new();
    private DispatcherTimer? _rightClickToolbarTimer;
    private bool _pendingRightClickFromHoverZone;
    private bool _rightClickToggledToolbarOnFirstClick;
    private HwndSource? _hwndSource;
    internal Action? OpenSettingsFromHotkey { get; set; }
    internal Func<ShelfMode, bool>? CanOpenShelfFromHotkey { get; set; }
    public event Action<HotkeyKind>? HotkeyFired;
    public event Action<bool>? DotModeChanged;

    public string? HotkeyLabel(HotkeyKind kind) => _bindings.GetValueOrDefault(kind)?.Label;
    public string? ExpandHotkeyLabel => HotkeyLabel(HotkeyKind.Expand);
    public string? DotHotkeyLabel => HotkeyLabel(HotkeyKind.Dot);
    internal bool HasIslandRightDoubleClickBinding => _bindings.Values.Any(b => b.IsIslandRightDoubleClick);
    internal bool IsPendingRightClickToolbarForTest => _rightClickToolbarTimer?.IsEnabled == true;
    internal bool IsDotModeForTest => _dotMode;

    internal void PrepareHotkeys(AppConfig config)
    {
        _startupKeys.Clear();
        foreach (var kind in Enum.GetValues<HotkeyKind>())
            if (config.GetHotkey(kind) is { Length: > 0 } value) _startupKeys[kind] = value;
    }

    private void RegisterHotKeys()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;

        _hwndSource?.RemoveHook(OnWndProc);
        _hwndSource = HwndSource.FromHwnd(hwnd);
        _hwndSource?.AddHook(OnWndProc);
        foreach (var (kind, value) in _startupKeys)
            TrySetHotkey(kind, value);
        _startupKeys.Clear();
    }

    public string? TrySetHotkey(HotkeyKind kind, string? text)
    {
        if (_isClosed || !Enum.IsDefined(kind) || text is null) return null;
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return null;
        var old = _bindings.GetValueOrDefault(kind);
        if (text.Length == 0)
        {
            if (old is { IsIslandRightDoubleClick: false } && !NativeMethods.UnregisterHotKey(hwnd, old.Id)) return null;
            _bindings.Remove(kind);
            if (!HasIslandRightDoubleClickBinding) CancelPendingIslandRightClick();
            return string.Empty;
        }

        if (Core.Hotkey.TryParseSpecial(text, out var specialCanonical))
        {
            if (old is { IsIslandRightDoubleClick: true }) return old.Label;
            if (_bindings.Values.Any(x => x.IsIslandRightDoubleClick)) return null;
            if (old is { IsIslandRightDoubleClick: false } && !NativeMethods.UnregisterHotKey(hwnd, old.Id))
                return null;
            _bindings[kind] = new BindingInfo(0, 0, 0, specialCanonical, IsIslandRightDoubleClick: true);
            CancelPendingIslandRightClick();
            return specialCanonical;
        }

        if (!Core.Hotkey.TryParse(text, out var mods, out var key, out var label)) return null;
        if (old is { IsIslandRightDoubleClick: false } && old.Mods == mods && old.Key == key) return old.Label;
        if (_bindings.Values.Any(x => !x.IsIslandRightDoubleClick && x.Mods == mods && x.Key == key)) return null;

        // Alternate registration IDs only. A conflict never releases the previous key
        // and never tries a combination the user did not request.
        int primaryId = 0xA101 + (int)kind;
        int id = old is { IsIslandRightDoubleClick: false } && old.Id == primaryId ? primaryId + 0x100 : primaryId;
        if (!NativeMethods.RegisterHotKey(hwnd, id, mods | NoRepeat, key)) return null;
        if (old is { IsIslandRightDoubleClick: false } && !NativeMethods.UnregisterHotKey(hwnd, old.Id))
        {
            NativeMethods.UnregisterHotKey(hwnd, id);
            return null;
        }
        _bindings[kind] = new BindingInfo(id, mods, key, label, IsIslandRightDoubleClick: false);
        if (!HasIslandRightDoubleClickBinding) CancelPendingIslandRightClick();
        return label;
    }

    public void ResetHotkeysToDefault() => ReleaseHotkeys(new WindowInteropHelper(this).Handle);

    private void ReleaseHotkeys(IntPtr hwnd)
    {
        _startupKeys.Clear();
        CancelPendingIslandRightClick();
        if (hwnd != IntPtr.Zero)
        {
            foreach (var binding in _bindings.Values)
            {
                if (!binding.IsIslandRightDoubleClick)
                    NativeMethods.UnregisterHotKey(hwnd, binding.Id);
            }
        }
        _bindings.Clear();
    }

    internal void CancelPendingIslandRightClick()
    {
        _rightClickToolbarTimer?.Stop();
        _rightClickToggledToolbarOnFirstClick = false;
        _rightDblDetector.Reset();
    }

    private void OnIslandSurfaceRightButtonDown(Point posDip)
    {
        if (_isClosed || _startupInteractionLocked || !HasIslandRightDoubleClickBinding) return;
        _rightDblDetector.OnButtonDown(
            Environment.TickCount64,
            (int)Math.Round(posDip.X),
            (int)Math.Round(posDip.Y));
    }

    private void OnIslandSurfaceRightButtonUp(Point posDip, bool fromHoverZone, bool allowBannerDismiss = true)
    {
        if (_isClosed || _startupInteractionLocked) return;
        if (allowBannerDismiss)
        {
            if (_welcomeActive) return;
            if (_updateBannerActive) StopUpdateAvailableAnimation(applyState: true, invokeOnDone: true);
            if (_bootGreetingActive) DismissBootGreeting(applyState: true);
        }

        if (!HasIslandRightDoubleClickBinding)
        {
            ExecuteSingleRightClickToolbar(fromHoverZone);
            return;
        }

        var nowMs = Environment.TickCount64;
        var dblMs = NativeMethods.GetDoubleClickTime();
        var maxDistX = Math.Max((int)Math.Ceiling(SystemParameters.MinimumHorizontalDragDistance * 3.0), 18);
        var maxDistY = Math.Max((int)Math.Ceiling(SystemParameters.MinimumVerticalDragDistance * 3.0), 18);
        HandleBoundRightButtonUpCore(
            nowMs,
            (int)Math.Round(posDip.X),
            (int)Math.Round(posDip.Y),
            dblMs,
            maxDistX,
            maxDistY,
            fromHoverZone);
    }

    private bool HandleBoundRightButtonUpCore(
        long nowMs,
        int x,
        int y,
        uint doubleClickMs,
        int maxDistX,
        int maxDistY,
        bool fromHoverZone)
    {
        var outcome = _rightDblDetector.OnButtonUp(nowMs, x, y, doubleClickMs, maxDistX, maxDistY);
        switch (outcome)
        {
            case RightClickOutcome.DoubleClick:
                _rightClickToolbarTimer?.Stop();
                var hadToggled = _rightClickToggledToolbarOnFirstClick;
                _rightClickToggledToolbarOnFirstClick = false;
                if (hadToggled || _toolbarOpen)
                    SetToolbarOpen(false);
                return DispatchIslandRightDoubleClick();

            case RightClickOutcome.FirstClick:
                _pendingRightClickFromHoverZone = fromHoverZone;
                _rightClickToggledToolbarOnFirstClick = false;
                EnsureRightClickToolbarTimer();
                _rightClickToolbarTimer!.Stop();
                _rightClickToolbarTimer.Start();
                return false;

            case RightClickOutcome.SingleOnly:
                _rightClickToolbarTimer?.Stop();
                _rightClickToggledToolbarOnFirstClick = false;
                ExecuteSingleRightClickToolbar(fromHoverZone);
                return false;

            default: // CooldownSuppressed
                return false;
        }
    }

    private void EnsureRightClickToolbarTimer()
    {
        if (_rightClickToolbarTimer is not null) return;
        _rightClickToolbarTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(SingleRightClickDeferMs),
        };
        _rightClickToolbarTimer.Tick += (_, _) =>
        {
            _rightClickToolbarTimer.Stop();
            if (_isClosed || _manuallyHidden || _hiddenForFullscreen || _powerState.DesktopPaused)
                return;
            _rightClickToggledToolbarOnFirstClick = true;
            ExecuteSingleRightClickToolbar(_pendingRightClickFromHoverZone);
        };
    }

    private void ExecuteSingleRightClickToolbar(bool fromHoverZone)
    {
        if (_dotMode)
        {
            _dotHoverEngaged = true;
            _dotCollapseStartedMs = null;
            _dotLeaveTimer.Stop();
            ApplyState(animate: true);
        }

        if (!fromHoverZone)
        {
#if DEBUG
            _rightClicks++;
#endif
            Diag.Log("=== 岛体收到右键 ===");
            Diag.Timed("整个右键处理", ToggleToolbar, warnMs: 100);
            Diag.Log("=== 右键处理返回 ===");
        }
        else
        {
            ToggleToolbar();
        }
    }

    internal bool SimulateIslandRightClickForTest(bool isDown, long nowMs, int x, int y, bool fromHoverZone = false, uint doubleClickMs = 500, int maxDist = 18)
    {
        if (_isClosed) return false;
        if (!HasIslandRightDoubleClickBinding)
        {
            if (!isDown) ExecuteSingleRightClickToolbar(fromHoverZone);
            return false;
        }

        if (isDown)
        {
            _rightDblDetector.OnButtonDown(nowMs, x, y);
            return false;
        }

        return HandleBoundRightButtonUpCore(nowMs, x, y, doubleClickMs, maxDist, maxDist, fromHoverZone);
    }

    internal void FlushPendingRightClickToolbarForTest()
    {
        if (_rightClickToolbarTimer is not { IsEnabled: true }) return;
        _rightClickToolbarTimer.Stop();
        if (_isClosed || _manuallyHidden || _hiddenForFullscreen || _powerState.DesktopPaused)
            return;
        _rightClickToggledToolbarOnFirstClick = true;
        ExecuteSingleRightClickToolbar(_pendingRightClickFromHoverZone);
    }

    private bool DispatchIslandRightDoubleClick()
    {
        if (_isClosed) return false;
        foreach (var (kind, binding) in _bindings)
        {
            if (!binding.IsIslandRightDoubleClick) continue;
            RunHotkey(kind);
            HotkeyFired?.Invoke(kind);
            return true;
        }

        return false;
    }

    internal bool DispatchHotkey(int id, IntPtr data)
    {
        if (_isClosed || _startupInteractionLocked) return false;
        var key = (uint)data.ToInt64() >> 16;
        var mods = (uint)data.ToInt64() & 0xffff & ~NoRepeat;
        foreach (var (kind, binding) in _bindings)
        {
            if (binding.IsIslandRightDoubleClick || binding.Id != id || binding.Key != key || binding.Mods != mods) continue;
            RunHotkey(kind);
            HotkeyFired?.Invoke(kind);
            return true;
        }
        return false;
    }

    private void RunHotkey(HotkeyKind kind)
    {
        if (kind == HotkeyKind.Hide)
        {
            if (_powerState.DesktopPaused) return;
            SetManuallyHidden(!IsManuallyHidden);
            return;
        }

        // IA-03：全屏让位、桌面暂停（锁屏/息屏/休眠）、非手动隐藏态的视觉挂起或特殊横幅期间，
        // 拦截全部非 Hide 交互热键（含设置页与插件），避免穿透全屏游戏弹出窗口、拉起音量服务或武装中转站定时器。
        var specialBanner = _welcomeActive || _updateBannerActive || _bootGreetingActive;
        if (_hiddenForFullscreen
            || _powerState.DesktopPaused
            || (_renderingSuspended && !_manuallyHidden)
            || specialBanner)
        {
            return;
        }

        switch (kind)
        {
            case HotkeyKind.Expand:
                if (_manuallyHidden) return;
                ToggleExpanded();
                break;
            case HotkeyKind.Dot:
                if (_manuallyHidden) return;
                SetDotMode(!_dotMode);
                DotModeChanged?.Invoke(_dotMode);
                break;
            case HotkeyKind.Clipboard:
            case HotkeyKind.Files:
                var mode = kind == HotkeyKind.Files ? ShelfMode.Files : ShelfMode.Clipboard;
                if (CanOpenShelfFromHotkey?.Invoke(mode) != true) return;
                if (_manuallyHidden) SetManuallyHidden(false);
                if (_hiddenForFullscreen || _renderingSuspended) return;
                OpenShelf(mode);
                break;
            case HotkeyKind.Plugins:
                if (_plugins is null) return;
                if (_manuallyHidden)
                {
                    if (_plugins.Enabled.Count == 0) return;
                    SetManuallyHidden(false);
                    if (_hiddenForFullscreen || _renderingSuspended) return;
                }
                OpenPluginCard();
                break;
            case HotkeyKind.Settings:
                if (_manuallyHidden && _hwnd != IntPtr.Zero && ShouldYieldAtTarget()) return;
                OpenSettingsFromHotkey?.Invoke();
                break;
        }
    }
}
