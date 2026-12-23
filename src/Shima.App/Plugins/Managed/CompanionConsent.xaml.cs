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

    internal CompanionConsent(PackageInfo item, bool installed = false, string? source = null) : this()
    {
        Title = Heading.Text = (installed ? Pick("Enable ", "启用 ") : Pick("Install and enable ", "安装并启用 ")) + item.Name + "？";
        HostHeading.Text = Pick("Package and permissions", "软件包与权限");
        Publisher.Text = item.Badge + "  ·  " + item.Pin.Repository + "  /  " + item.Pin.Version;
        var permission = string.Join(" · ", item.Contract.Slots.Concat(item.Contract.Actions).Select(x => x switch
        {
            "right_split" => Pick("Right capsule", "右侧微胶囊"),
            "expanded_card" => Pick("Card", "展开卡片"),
            "transient_notice" => Pick("Alerts", "提醒横幅"),
            _ => Pick("Refresh", "刷新")
        }));
        Limits.Text = permission + "\n" + Pick("Entry", "入口") + " · " + (item.Entry ?? "JSON") +
            "\n" + Pick("Directory", "目录") + " · /" + item.Pin.SubDir + "\nSHA-256 · " + item.Pin.Sha256;
        if (item.Entry != null)
        {
            Boundary.Text = Pick($"A program from {item.Author} will run as you. It can access your files and the internet. Shima limits card placement, alerts and actions, and ends the process on exit.",
                $"将运行来自 {item.Author} 的独立程序。它运行在当前用户权限下，可能读取你能访问的文件并联网。Shima 限制卡片位置、提醒与动作，退出时结束程序。");
        }
        else
        {
            ProcessHeading.Text = Pick("One local file", "仅限一个本机文件");
            var file = installed ? Pick("Selected file · ", "已选择文件 · ") + source :
                Pick("Choose the file next.", "下一步选择数据文件。");
            Boundary.Text = item.Map is {} map ?
                Pick("Read only · ", "只读 · ") + string.Join(".", map.Fields) + $"  ({map.Min}–{map.Max} {map.Unit})\n" +
                    Pick("No script, network or actions. ", "无脚本、联网或按钮。") + file
                : Pick("Read one local SEP snapshot. ", "只读本机 SEP 快照。") + file;
        }
    }

    private void Approve(object sender, RoutedEventArgs e) => DialogResult = true;
}
