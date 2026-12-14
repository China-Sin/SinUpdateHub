namespace SinUpdateHub.Core.Services;

/// <summary>屏幕/窗口矩形区域（WPF DIP 坐标系）。</summary>
public readonly record struct ScreenRect(double Left, double Top, double Width, double Height)
{
    public double Right => Left + Width;
    public double Bottom => Top + Height;

    public bool IsValid =>
        double.IsFinite(Left) && double.IsFinite(Top) &&
        double.IsFinite(Width) && double.IsFinite(Height) &&
        Width > 0 && Height > 0;
}

/// <summary>窗口恢复位置与尺寸的计算结果。</summary>
public readonly record struct ResolvedWindowBounds(
    double Width,
    double Height,
    double? Left,
    double? Top,
    bool HasPosition);

/// <summary>
/// 主窗口位置/尺寸记忆校验工具：
/// - 保留上次关闭时的精确位置与尺寸（支持多显示器、负坐标）；
/// - 若上次所在的显示器已断开或标题栏落到屏幕外，自动回退夹紧到主工作区可见范围内。
/// </summary>
public static class WindowPlacementHelper
{
    public const double DefaultTitleBarHeight = 44;

    public static ResolvedWindowBounds Resolve(
        double savedWidth,
        double savedHeight,
        double? savedLeft,
        double? savedTop,
        double defaultWidth,
        double defaultHeight,
        double minWidth,
        double minHeight,
        IReadOnlyList<ScreenRect> monitorWorkAreas,
        ScreenRect primaryWorkArea,
        double titleBarHeight = DefaultTitleBarHeight)
    {
        var hasSavedPosition =
            savedLeft.HasValue && savedTop.HasValue &&
            double.IsFinite(savedLeft.Value) && double.IsFinite(savedTop.Value);

        // 兼容旧版本：未曾保存过窗口坐标时，沿用旧规则（忽略旧默认 1180 窄宽）；
        // 一旦保存过坐标，则忠实还原用户自定义尺寸（只要不小于最小尺寸）。
        var widthThreshold = hasSavedPosition ? minWidth : Math.Max(minWidth, 1200);
        var heightThreshold = hasSavedPosition ? minHeight : Math.Max(minHeight, 660);

        var width = double.IsFinite(savedWidth) && savedWidth >= widthThreshold ? savedWidth : defaultWidth;
        var height = double.IsFinite(savedHeight) && savedHeight >= heightThreshold ? savedHeight : defaultHeight;

        if (!hasSavedPosition)
        {
            return new ResolvedWindowBounds(width, height, null, null, HasPosition: false);
        }

        var left = savedLeft!.Value;
        var top = savedTop!.Value;

        var titleBar = new ScreenRect(left, top, width, Math.Max(1, titleBarHeight));
        var minVisibleWidth = Math.Min(120, width * 0.25);
        var minVisibleHeight = Math.Min(24, titleBar.Height * 0.5);

        if (IsTitleBarAccessible(titleBar, monitorWorkAreas, primaryWorkArea, minVisibleWidth, minVisibleHeight))
        {
            return new ResolvedWindowBounds(width, height, left, top, HasPosition: true);
        }

        // 上次所在屏幕已拔出或坐标完全不可见：安全夹紧到主工作区
        var fallbackArea = primaryWorkArea.IsValid
            ? primaryWorkArea
            : monitorWorkAreas.FirstOrDefault(m => m.IsValid);

        if (!fallbackArea.IsValid)
        {
            return new ResolvedWindowBounds(width, height, null, null, HasPosition: false);
        }

        var clampedWidth = fallbackArea.Width >= minWidth
            ? Math.Clamp(width, minWidth, fallbackArea.Width)
            : fallbackArea.Width;
        var clampedHeight = fallbackArea.Height >= minHeight
            ? Math.Clamp(height, minHeight, fallbackArea.Height)
            : fallbackArea.Height;

        var maxLeft = Math.Max(fallbackArea.Left, fallbackArea.Right - clampedWidth);
        var maxTop = Math.Max(fallbackArea.Top, fallbackArea.Bottom - clampedHeight);
        var clampedLeft = Math.Clamp(left, fallbackArea.Left, maxLeft);
        var clampedTop = Math.Clamp(top, fallbackArea.Top, maxTop);

        return new ResolvedWindowBounds(clampedWidth, clampedHeight, clampedLeft, clampedTop, HasPosition: true);
    }

    private static bool IsTitleBarAccessible(
        ScreenRect titleBar,
        IReadOnlyList<ScreenRect> monitorWorkAreas,
        ScreenRect primaryWorkArea,
        double minVisibleWidth,
        double minVisibleHeight)
    {
        var checkedAny = false;
        if (monitorWorkAreas is not null)
        {
            foreach (var area in monitorWorkAreas)
            {
                if (!area.IsValid)
                {
                    continue;
                }

                checkedAny = true;
                if (HasSufficientOverlap(titleBar, area, minVisibleWidth, minVisibleHeight))
                {
                    return true;
                }
            }
        }

        if (!checkedAny && primaryWorkArea.IsValid)
        {
            return HasSufficientOverlap(titleBar, primaryWorkArea, minVisibleWidth, minVisibleHeight);
        }

        return false;
    }

    private static bool HasSufficientOverlap(
        ScreenRect a,
        ScreenRect b,
        double minWidth,
        double minHeight)
    {
        var overlapWidth = Math.Min(a.Right, b.Right) - Math.Max(a.Left, b.Left);
        var overlapHeight = Math.Min(a.Bottom, b.Bottom) - Math.Max(a.Top, b.Top);
        return overlapWidth >= minWidth && overlapHeight >= minHeight;
    }
}
