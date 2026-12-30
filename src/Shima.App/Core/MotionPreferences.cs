using System.Windows;

namespace Shima.Core;

/// <summary>
/// 全局“减弱动态效果”偏好查询入口。
/// 支持应用内独立开关（<see cref="UserReducedMotion"/>）与 Windows 系统“减少动画”偏好
/// （<see cref="SystemParameters.ClientAreaAnimation"/> 与 <see cref="SystemParameters.UIEffects"/>）：
/// 任一开启即视为减弱动态模式，前奏水波潮汐、间奏玫瑰彩窗与装饰性弹簧动效将全局取消。
/// </summary>
public static class MotionPreferences
{
    private static volatile bool _userReducedMotion;

    /// <summary>
    /// 供自动化测试注入确定性的减少动画状态（null 表示读取用户与系统设置），
    /// 避免在自检期间修改用户系统辅助功能开关或注册表。
    /// </summary>
    internal static bool? ReducedMotionOverrideForTest { get; set; }

    /// <summary>
    /// Shima 设置页中的全局“减弱动态效果”开关；开启后全局强制生效，关闭时仍自动跟随系统设置。
    /// </summary>
    public static bool UserReducedMotion
    {
        get => _userReducedMotion;
        set => _userReducedMotion = value;
    }

    /// <summary>
    /// 当前是否处于全局“减弱动态效果”模式。
    /// </summary>
    public static bool IsReducedMotion
    {
        get
        {
            if (ReducedMotionOverrideForTest is { } forced)
                return forced;

            if (_userReducedMotion)
                return true;

            try
            {
                // WPF 内部已对 SystemParameters 做静态缓存并在 WM_SETTINGCHANGE 时失效，热路径读取零系统调用。
                return !SystemParameters.ClientAreaAnimation || !SystemParameters.UIEffects;
            }
            catch (Exception ex)
            {
                Diag.RecordSwallowed("MotionPreferences", ex);
                return false;
            }
        }
    }
}
