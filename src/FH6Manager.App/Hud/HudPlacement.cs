using System.Windows;

namespace FH6Manager.App.Hud;

/// <summary>
/// HUD 窗口位置约束：越界保护以整个虚拟桌面为边界（覆盖所有显示器），
/// 不再使用只代表主显示器的 SystemParameters.WorkArea，避免副屏位置被拉回主屏。
/// </summary>
public static class HudPlacement
{
    public static double ClampAxis(double value, double size, double origin, double extent) =>
        Math.Clamp(value, origin, Math.Max(origin, origin + extent - size));

    public static double ClampLeft(double value, double width) =>
        ClampAxis(value, width, SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenWidth);

    public static double ClampTop(double value, double height) =>
        ClampAxis(value, height, SystemParameters.VirtualScreenTop, SystemParameters.VirtualScreenHeight);
}
