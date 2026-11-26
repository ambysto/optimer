using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace Ambysto.Optimer.Core.Monitor;

public sealed record VisibleWindowInfo(nint Hwnd, int ProcessId);

public interface IWindowEnumerator
{
    IReadOnlyList<VisibleWindowInfo> GetVisibleTopLevelWindows();
}

public sealed partial class WindowEnumerator : IWindowEnumerator
{
    private const uint GwOwner = 4;
    private const int GwlExStyle = -20;
    private const nint WsExToolWindow = 0x00000080;

    private delegate bool EnumWindowsProc(nint hWnd, nint lParam);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool EnumWindows(EnumWindowsProc lpEnumFunc, nint lParam);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsWindowVisible(nint hWnd);

    [LibraryImport("user32.dll")]
    private static partial nint GetWindow(nint hWnd, uint uCmd);

    [LibraryImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static partial nint GetWindowLongPtrW(nint hWnd, int nIndex);

    [LibraryImport("user32.dll")]
    private static partial uint GetWindowThreadProcessId(nint hWnd, out uint lpdwProcessId);

    public IReadOnlyList<VisibleWindowInfo> GetVisibleTopLevelWindows()
    {
        var results = new List<VisibleWindowInfo>();
        _ = EnumWindows((hWnd, lParam) =>
        {
            _ = lParam;
            if (!IsWindowVisible(hWnd))
            {
                return true;
            }

            if (GetWindow(hWnd, GwOwner) != 0)
            {
                return true;
            }

            var exStyle = GetWindowLongPtrW(hWnd, GwlExStyle);
            if ((exStyle & WsExToolWindow) != 0)
            {
                return true;
            }

            _ = GetWindowThreadProcessId(hWnd, out var pid);
            if (pid != 0)
            {
                results.Add(new VisibleWindowInfo(hWnd, unchecked((int)pid)));
            }

            return true;
        }, 0);

        return results;
    }
}
