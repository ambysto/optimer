using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using Ambysto.Kit.Processes;

namespace Ambysto.Optimer.Core.Monitor;

public enum QuitOutcomeStatus
{
    PostedClose,
    RefusedNotGuiApp,
    RefusedSystemOrProtectedApp,
    RefusedIdentityChanged,
    RefusedExecutablePathChanged,
    RefusedNoVisibleWindows,
    PostMessageFailed
}

public sealed record QuitResult(
    QuitOutcomeStatus Status,
    int WindowsSignaled,
    string Message);

public interface IProcessIdentityVerifier
{
    bool TryReadIdentityAndPath(int pid, out ProcessIdentity identity, out string? executablePath);
    bool PostCloseMessage(nint hwnd);
}

public sealed partial class AppQuitter
{
    private const uint WmClose = 0x0010;

    private readonly IWindowEnumerator _windowEnumerator;
    private readonly IProcessIdentityVerifier _verifier;
    private readonly int _currentOptimerProcessId;

    public AppQuitter(IWindowEnumerator windowEnumerator, int? currentOptimerProcessId = null)
        : this(windowEnumerator, new Win32ProcessIdentityVerifier(), currentOptimerProcessId ?? Environment.ProcessId)
    {
    }

    public AppQuitter(IWindowEnumerator windowEnumerator, IProcessIdentityVerifier verifier, int currentOptimerProcessId)
    {
        ArgumentNullException.ThrowIfNull(windowEnumerator);
        ArgumentNullException.ThrowIfNull(verifier);
        _windowEnumerator = windowEnumerator;
        _verifier = verifier;
        _currentOptimerProcessId = currentOptimerProcessId;
    }

    public QuitResult RequestGracefulQuit(AppGroupRow group)
    {
        ArgumentNullException.ThrowIfNull(group);

        if (ProcessGrouper.IsProtectedOrSystemProcess(
                group.RepresentativeProcessId,
                group.DisplayName,
                group.RepresentativeExecutablePath,
                _currentOptimerProcessId)
            || group.Members.Any(m => ProcessGrouper.IsProtectedOrSystemProcess(
                m.ProcessId,
                m.Name,
                m.ExecutablePath,
                _currentOptimerProcessId)))
        {
            return new QuitResult(
                QuitOutcomeStatus.RefusedSystemOrProtectedApp,
                0,
                "System shells, Windows hosts, and Ambysto Optimer itself cannot be quit from this list.");
        }

        if (!group.IsGuiApp || !group.CanQuit)
        {
            return new QuitResult(
                QuitOutcomeStatus.RefusedNotGuiApp,
                0,
                "Only GUI applications with visible top-level windows can be quit.");
        }

        var memberByPid = group.Members.ToDictionary(m => m.ProcessId);
        var visibleWindows = _windowEnumerator
            .GetVisibleTopLevelWindows()
            .Where(w => memberByPid.ContainsKey(w.ProcessId))
            .ToList();

        if (visibleWindows.Count == 0)
        {
            return new QuitResult(
                QuitOutcomeStatus.RefusedNoVisibleWindows,
                0,
                "No visible top-level windows were found for this application.");
        }

        var verifiedPids = new HashSet<int>();
        foreach (var win in visibleWindows)
        {
            if (!verifiedPids.Add(win.ProcessId))
            {
                continue;
            }

            var member = memberByPid[win.ProcessId];
            if (!_verifier.TryReadIdentityAndPath(member.ProcessId, out var liveIdentity, out var liveExecutablePath)
                || liveIdentity.ProcessId != member.ProcessId
                || liveIdentity.StartTimeTicks != member.StartTimeTicks)
            {
                return new QuitResult(
                    QuitOutcomeStatus.RefusedIdentityChanged,
                    0,
                    "The target process exited or its process ID was reused before quit could be sent.");
            }

            if (!string.IsNullOrEmpty(member.ExecutablePath)
                && !string.Equals(liveExecutablePath, member.ExecutablePath, StringComparison.OrdinalIgnoreCase))
            {
                return new QuitResult(
                    QuitOutcomeStatus.RefusedExecutablePathChanged,
                    0,
                    "The target process executable path changed before quit could be sent.");
            }
        }

        int signaled = 0;
        foreach (var win in visibleWindows)
        {
            if (_verifier.PostCloseMessage(win.Hwnd))
            {
                signaled++;
            }
        }

        if (signaled == 0)
        {
            return new QuitResult(
                QuitOutcomeStatus.PostMessageFailed,
                0,
                "Windows refused WM_CLOSE for the application's windows.");
        }

        return new QuitResult(
            QuitOutcomeStatus.PostedClose,
            signaled,
            $"Sent graceful close request to {group.DisplayName}.");
    }

    private sealed partial class Win32ProcessIdentityVerifier : IProcessIdentityVerifier
    {
        private readonly ProcessReader _reader = new();

        [LibraryImport("user32.dll", EntryPoint = "PostMessageW", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static partial bool PostMessageW(nint hWnd, uint msg, nint wParam, nint lParam);

        public bool TryReadIdentityAndPath(int pid, out ProcessIdentity identity, out string? executablePath)
        {
            var snapshot = _reader.ReadSnapshot();
            var match = snapshot.Processes.FirstOrDefault(p => p.IsReadable && p.Identity.ProcessId == pid);
            if (match is not null)
            {
                identity = match.Identity;
                executablePath = match.ExecutablePath;
                return true;
            }

            identity = default;
            executablePath = null;
            return false;
        }

        public bool PostCloseMessage(nint hwnd) => PostMessageW(hwnd, WmClose, 0, 0);
    }
}
