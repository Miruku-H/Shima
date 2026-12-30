using System.Windows;
using Shima.Core;

namespace Shima.Settings;

/// <summary>
/// 「查看更新了什么」弹窗的全局单实例宿主。
/// 已打开时从最小化恢复并前置激活，关闭时立即清空引用释放全部资源。
/// </summary>
public static class WhatsNewWindowHost
{
    private static WhatsNewWindow? _current;
    private static bool _desktopSuspended;

    internal static bool IsOpenForTest => _current is not null;

    internal static void CloseForTest()
    {
        var current = _current;
        if (current is not null && !current.IsClosedForTest)
            current.Close();
        _current = null;
    }

    internal static void ShowOnCurrentDispatcherForTest(SettingsBridge? bridge = null, Window? owner = null)
        => ShowCore(bridge, owner);

    internal static void SetDesktopSuspended(bool suspended)
    {
        _desktopSuspended = suspended;
        _current?.SetDesktopSuspended(suspended);
    }

    public static void Show(SettingsBridge? bridge = null, Window? owner = null)
    {
        var app = Application.Current;
        if (app is not null
            && !app.Dispatcher.HasShutdownStarted
            && !app.Dispatcher.HasShutdownFinished
            && !app.Dispatcher.CheckAccess())
        {
            app.Dispatcher.Invoke(() => ShowCore(bridge, owner));
        }
        else
        {
            ShowCore(bridge, owner);
        }
    }

    private static void ShowCore(SettingsBridge? bridge, Window? owner)
    {
        if (_current is { IsFinishing: true } finishing)
            finishing.Close();

        if (_current is not null)
        {
            if (_current.WindowState == WindowState.Minimized)
                _current.WindowState = WindowState.Normal;
            _current.Activate();
            return;
        }

        var window = new WhatsNewWindow(bridge);
        window.SetDesktopSuspended(_desktopSuspended);

        if (owner is not null && owner.IsVisible && !ReferenceEquals(owner, window))
        {
            window.Owner = owner;
            window.WindowStartupLocation = WindowStartupLocation.CenterOwner;
        }
        else
        {
            window.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }

        _current = window;
        window.Closed += (_, _) =>
        {
            if (ReferenceEquals(_current, window))
                _current = null;
        };

        window.Show();
        window.Activate();
    }
}
