using System;
using System.Collections.Generic;

namespace Ambysto.Optimer.Core.Monitor;

public readonly record struct ScreenRect(int X, int Y, int Width, int Height)
{
    public int Right => X + Width;
    public int Bottom => Y + Height;
}

public static class FloatingLayout
{
    public const int CollapsedWidth = 312;
    public const int CollapsedHeight = 36;
    public const int ExpandedWidth = 340;
    public const int ExpandedHeight = 500;
    public const int DefaultMargin = 16;
    public const int MinVisibleInset = 40;
    public const int EdgeSnapThreshold = 60;

    public static (int X, int Y) ResolveInitialPosition(
        ScreenRect primaryWorkArea,
        IReadOnlyList<ScreenRect> allWorkAreas,
        (int X, int Y)? savedTopLeft,
        int windowWidth,
        int windowHeight)
    {
        ArgumentNullException.ThrowIfNull(allWorkAreas);

        if (savedTopLeft is (int savedX, int savedY))
        {
            var screens = allWorkAreas.Count > 0 ? allWorkAreas : [primaryWorkArea];
            var requiredX = Math.Min(MinVisibleInset, Math.Max(1, windowWidth));
            var requiredY = Math.Min(MinVisibleInset, Math.Max(1, windowHeight));
            foreach (var screen in screens)
            {
                var overlapX = Math.Min(savedX + windowWidth, screen.Right) - Math.Max(savedX, screen.X);
                var overlapY = Math.Min(savedY + windowHeight, screen.Bottom) - Math.Max(savedY, screen.Y);
                if (overlapX >= requiredX && overlapY >= requiredY)
                {
                    return (savedX, savedY);
                }
            }
        }

        var defaultX = primaryWorkArea.Right - windowWidth - DefaultMargin;
        var defaultY = primaryWorkArea.Y + DefaultMargin;
        return (defaultX, defaultY);
    }

    public static (int X, int Y) ResolveExpandedPosition(
        ScreenRect currentWorkArea,
        int collapsedX,
        int collapsedY)
    {
        int x = collapsedX;
        int y = collapsedY;

        var nearRight = (currentWorkArea.Right - (collapsedX + CollapsedWidth)) <= EdgeSnapThreshold
            || (collapsedX + ExpandedWidth) > currentWorkArea.Right;
        if (nearRight)
        {
            x = collapsedX + CollapsedWidth - ExpandedWidth;
        }

        var nearBottom = (currentWorkArea.Bottom - (collapsedY + CollapsedHeight)) <= EdgeSnapThreshold
            || (collapsedY + ExpandedHeight) > currentWorkArea.Bottom;
        if (nearBottom)
        {
            y = collapsedY + CollapsedHeight - ExpandedHeight;
        }

        x = Math.Clamp(x, currentWorkArea.X, Math.Max(currentWorkArea.X, currentWorkArea.Right - ExpandedWidth));
        y = Math.Clamp(y, currentWorkArea.Y, Math.Max(currentWorkArea.Y, currentWorkArea.Bottom - ExpandedHeight));
        return (x, y);
    }
}
