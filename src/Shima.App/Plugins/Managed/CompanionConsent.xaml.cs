using System.Windows;
using System.Windows.Input;
using static Shima.Core.Loc;

namespace Shima.Plugins;

internal partial class CompanionConsent : Window
{
    internal CompanionConsent()
    {
        InitializeComponent();
        MaxWidth = SystemParameters.WorkArea.Width - 24;
        MaxHeight = SystemParameters.WorkArea.Height - 24;
        Title = Heading.Text = Pick("Enable Codex quota monitor?", "启用 Codex 额度监控？");
        Publisher.Text = "Shima  ·  " + CodexPackage.Version + "   /   " + CodexMonitor.Attribution;
        HostHeading.Text = Pick("What Shima controls", "Shima 会限制的操作");
        Limits.Text = Pick("Shima controls where cards appear and how often alerts are shown. Refresh is the only action. Windows ends the process through a Job Object when Shima exits.",
            "卡片只能显示在指定区域，提醒有冷却时间。只允许「刷新」动作。退出 Shima 时，系统通过 Job Object 自动结束进程。");
        ProcessHeading.Text = Pick("Independent program · No kernel sandbox", "独立程序的能力边界（非内核沙箱）");
        Boundary.Text = Pick("This runs a separate program from Shima with your user permissions. It can read files you can access and connect to the internet.",
            "将运行来自 Shima 的独立程序。它运行在当前用户权限下，可能读取你能访问的文件并联网。");
        Cancel.Content = Pick("Cancel", "取消");
        Allow.Content = Pick("Allow and enable", "允许并启用");
        if (SystemParameters.HighContrast)
        {
            Background = LeftPane.Background = RightPane.Background = Cancel.Background = SystemColors.WindowBrush;
            Foreground = Publisher.Foreground = Cancel.Foreground = SystemColors.WindowTextBrush;
            Allow.Foreground = SystemColors.HighlightTextBrush;
            Allow.Background = SystemColors.HighlightBrush;
        }
        ContentRendered += (_, _) => Keyboard.Focus(Cancel);
    }

    private void Approve(object sender, RoutedEventArgs e) => DialogResult = true;
}
