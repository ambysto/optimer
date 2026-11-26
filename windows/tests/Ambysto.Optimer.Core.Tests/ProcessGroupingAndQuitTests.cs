using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using Ambysto.Kit.Processes;
using Ambysto.Optimer.Core.Monitor;
using Ambysto.Optimer.Core.Units;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Ambysto.Optimer.Core.Tests;

[TestClass]
public sealed partial class ProcessGroupingAndQuitTests
{
    [TestMethod]
    public void GroupProcessesRollsChildHelpersIntoApplicationDirectoryAndSumsMetrics()
    {
        var rootRec = ProcessRecord.Readable(
            new ProcessIdentity(100, 10_000),
            parentProcessId: null,
            name: "Code.exe",
            sessionId: 1,
            ownerSid: "S-1-5-21-1",
            executablePath: @"C:\Users\alice\AppData\Local\Programs\Microsoft VS Code\Code.exe",
            workingDirectory: @"C:\Users\alice",
            commandLine: @"""C:\Users\alice\AppData\Local\Programs\Microsoft VS Code\Code.exe""",
            arguments: [@"C:\Users\alice\AppData\Local\Programs\Microsoft VS Code\Code.exe"],
            usage: new ProcessCounters(500 * ByteFormatter.OneMiB, 100_000_000L, 1000, 2000));

        var childHelperRec = ProcessRecord.Readable(
            new ProcessIdentity(101, 11_000),
            parentProcessId: 100,
            name: "Code.exe",
            sessionId: 1,
            ownerSid: "S-1-5-21-1",
            executablePath: @"C:\Users\alice\AppData\Local\Programs\Microsoft VS Code\Code.exe",
            workingDirectory: @"C:\Users\alice",
            commandLine: @"""C:\Users\alice\AppData\Local\Programs\Microsoft VS Code\Code.exe"" --type=renderer",
            arguments: [@"C:\Users\alice\AppData\Local\Programs\Microsoft VS Code\Code.exe", "--type=renderer"],
            usage: new ProcessCounters(800 * ByteFormatter.OneMiB, 200_000_000L, 3000, 4000));

        var grandchildRgRec = ProcessRecord.Readable(
            new ProcessIdentity(102, 12_000),
            parentProcessId: 101,
            name: "rg.exe",
            sessionId: 1,
            ownerSid: "S-1-5-21-1",
            executablePath: @"C:\Users\alice\AppData\Local\Programs\Microsoft VS Code\resources\app\node_modules\ripgrep\bin\rg.exe",
            workingDirectory: @"C:\Users\alice",
            commandLine: "rg.exe --files",
            arguments: ["rg.exe", "--files"],
            usage: new ProcessCounters(9L * ByteFormatter.OneGiB, 300_000_000L, 5000, 6000));

        var sampled = new List<SampledProcess>
        {
            new(rootRec, new UsageDeltas(1_000_000_000L, 50_000_000L, 1000, 2000), cpuPercent: 5.0, bytesReadPerSecond: 1000.0, bytesWrittenPerSecond: 2000.0),
            new(childHelperRec, new UsageDeltas(1_000_000_000L, 120_000_000L, 3000, 4000), cpuPercent: 12.0, bytesReadPerSecond: 3000.0, bytesWrittenPerSecond: 4000.0),
            new(grandchildRgRec, new UsageDeltas(1_000_000_000L, 80_000_000L, 5000, 6000), cpuPercent: 8.0, bytesReadPerSecond: 5000.0, bytesWrittenPerSecond: 6000.0)
        };

        var visibleWindows = new List<VisibleWindowInfo> { new(0x1234, 100) };

        var groups = ProcessGrouper.GroupProcesses(
            sampled,
            [rootRec, childHelperRec, grandchildRgRec],
            visibleWindows,
            currentOptimerProcessId: 9999,
            fileDescriptionLookup: path => path.EndsWith("Code.exe", StringComparison.OrdinalIgnoreCase) ? "Visual Studio Code" : null);

        Assert.AreEqual(1, groups.Count);
        var group = groups[0];
        Assert.AreEqual("Visual Studio Code", group.DisplayName);
        Assert.IsTrue(group.IsGuiApp);
        Assert.IsTrue(group.CanQuit);
        Assert.AreEqual(3, group.Members.Count);

        long expectedMemory = (500 * ByteFormatter.OneMiB) + (800 * ByteFormatter.OneMiB) + (9L * ByteFormatter.OneGiB);
        Assert.AreEqual(expectedMemory, group.TotalMemoryBytes);
        Assert.IsNotNull(group.TotalCpuPercent);
        Assert.AreEqual(25.0, group.TotalCpuPercent.Value, 0.001);
        Assert.IsNotNull(group.TotalIoBytesPerSecond);
        Assert.AreEqual(21_000.0, group.TotalIoBytesPerSecond.Value, 0.001);

        // Single process > 8 GiB is flagged with its parent process name
        Assert.AreEqual(1, group.HeavyProcessesOverEightGiB.Count);
        var heavy = group.HeavyProcessesOverEightGiB[0];
        Assert.AreEqual(102, heavy.ProcessId);
        Assert.IsTrue(heavy.ExceedsEightGiB);
        Assert.AreEqual(101, heavy.ParentProcessId);
        Assert.IsNotNull(heavy.ParentName);
        Assert.IsTrue(heavy.ParentName.Contains("Code", StringComparison.OrdinalIgnoreCase), heavy.ParentName);
    }

    [TestMethod]
    public void GroupProcessesResolvesParentNameFromUnreadableParentAndHandlesVersionNamedBinaries()
    {
        var unreadableParent = ProcessRecord.Unreadable(
            new ProcessIdentity(40, 5_000),
            parentProcessId: null,
            name: "service-launcher.exe",
            sessionId: 0);

        var versionBinary = ProcessRecord.Readable(
            new ProcessIdentity(200, 20_000),
            parentProcessId: 40,
            name: "2.1.19.exe",
            sessionId: 1,
            ownerSid: "S-1-5-21-1",
            executablePath: @"C:\Users\alice\.local\share\claude\versions\2.1.19.exe",
            workingDirectory: @"C:\Users\alice",
            commandLine: @"claude --resume",
            arguments: ["claude", "--resume"],
            usage: new ProcessCounters((8L * ByteFormatter.OneGiB) + 1024L, 100_000_000L, 0, 0));

        var sampled = new List<SampledProcess>
        {
            new(versionBinary, deltas: null, cpuPercent: null, bytesReadPerSecond: null, bytesWrittenPerSecond: null)
        };

        var groups = ProcessGrouper.GroupProcesses(
            sampled,
            [unreadableParent, versionBinary],
            visibleWindows: [],
            currentOptimerProcessId: 9999,
            fileDescriptionLookup: _ => null);

        Assert.AreEqual(1, groups.Count);
        var group = groups[0];
        Assert.IsFalse(group.IsGuiApp);
        Assert.IsFalse(group.CanQuit);
        Assert.AreEqual(1, group.HeavyProcessesOverEightGiB.Count);
        Assert.AreEqual("service-launcher.exe", group.HeavyProcessesOverEightGiB[0].ParentName);
        Assert.IsTrue(
            string.Equals(group.DisplayName, "claude", StringComparison.OrdinalIgnoreCase) ||
            group.DisplayName.Contains("claude", StringComparison.OrdinalIgnoreCase),
            $"Expected display name derived from command-line arg 'claude', got '{group.DisplayName}'.");
    }

    [TestMethod]
    public void GroupProcessesNeverMarksExplorerSystemHostsOrOptimerItselfAsQuittableGuiApp()
    {
        var explorer = ProcessRecord.Readable(
            new ProcessIdentity(1000, 1_000),
            parentProcessId: null,
            name: "explorer.exe",
            sessionId: 1,
            ownerSid: "S-1-5-21-1",
            executablePath: @"C:\Windows\explorer.exe",
            workingDirectory: @"C:\Windows",
            commandLine: @"C:\Windows\explorer.exe",
            arguments: [@"C:\Windows\explorer.exe"],
            usage: new ProcessCounters(150 * ByteFormatter.OneMiB, 0, 0, 0));

        var systemHost = ProcessRecord.Readable(
            new ProcessIdentity(1001, 1_000),
            parentProcessId: null,
            name: "ShellExperienceHost.exe",
            sessionId: 1,
            ownerSid: "S-1-5-21-1",
            executablePath: @"C:\Windows\SystemApps\ShellExperienceHost_cw5n1h2txyewy\ShellExperienceHost.exe",
            workingDirectory: @"C:\Windows",
            commandLine: "ShellExperienceHost.exe",
            arguments: ["ShellExperienceHost.exe"],
            usage: new ProcessCounters(80 * ByteFormatter.OneMiB, 0, 0, 0));

        var system32Host = ProcessRecord.Readable(
            new ProcessIdentity(1002, 1_000),
            parentProcessId: null,
            name: "conhost.exe",
            sessionId: 1,
            ownerSid: "S-1-5-21-1",
            executablePath: @"C:\Windows\System32\conhost.exe",
            workingDirectory: @"C:\Windows\System32",
            commandLine: "conhost.exe",
            arguments: ["conhost.exe"],
            usage: new ProcessCounters(20 * ByteFormatter.OneMiB, 0, 0, 0));

        var optimerSelf = ProcessRecord.Readable(
            new ProcessIdentity(7777, 1_000),
            parentProcessId: null,
            name: "AmbystoOptimer.exe",
            sessionId: 1,
            ownerSid: "S-1-5-21-1",
            executablePath: @"C:\Users\alice\AppData\Local\Programs\Ambysto Optimer\AmbystoOptimer.exe",
            workingDirectory: @"C:\Users\alice",
            commandLine: "AmbystoOptimer.exe",
            arguments: ["AmbystoOptimer.exe"],
            usage: new ProcessCounters(55 * ByteFormatter.OneMiB, 0, 0, 0));

        var sampled = new List<SampledProcess>
        {
            new(explorer, null, null, null, null),
            new(systemHost, null, null, null, null),
            new(system32Host, null, null, null, null),
            new(optimerSelf, null, null, null, null)
        };

        var visibleWindows = new List<VisibleWindowInfo>
        {
            new(0x10, 1000),
            new(0x11, 1001),
            new(0x12, 1002),
            new(0x13, 7777)
        };

        var groups = ProcessGrouper.GroupProcesses(
            sampled,
            [explorer, systemHost, system32Host, optimerSelf],
            visibleWindows,
            currentOptimerProcessId: 7777);

        foreach (var group in groups)
        {
            Assert.IsFalse(group.CanQuit, $"Group '{group.DisplayName}' ({group.RepresentativeExecutablePath}) must never be quittable.");
            Assert.IsFalse(group.IsGuiApp, $"Group '{group.DisplayName}' must not be marked IsGuiApp.");
        }
    }

    [TestMethod]
    public void AppQuitterRefusesNonGuiAndProtectedAppsWithoutPostingClose()
    {
        var verifier = new FakeIdentityVerifier();
        var windows = new FakeWindowList([new VisibleWindowInfo(0x100, 500)]);
        var quitter = new AppQuitter(windows, verifier, currentOptimerProcessId: 7777);

        var cliGroup = MakeSingleMemberGroup(
            pid: 500,
            startTicks: 1000,
            name: "node.exe",
            exePath: @"C:\Program Files\nodejs\node.exe",
            isGuiApp: false);

        var notGuiResult = quitter.RequestGracefulQuit(cliGroup);
        Assert.AreEqual(QuitOutcomeStatus.RefusedNotGuiApp, notGuiResult.Status);
        Assert.AreEqual(0, notGuiResult.WindowsSignaled);
        Assert.AreEqual(0, verifier.PostedHwnds.Count);

        // Explorer.exe even if someone passes IsGuiApp = true
        var explorerGroup = MakeSingleMemberGroup(
            pid: 500,
            startTicks: 1000,
            name: "explorer.exe",
            exePath: @"C:\Windows\explorer.exe",
            isGuiApp: true);

        var explorerResult = quitter.RequestGracefulQuit(explorerGroup);
        Assert.AreEqual(QuitOutcomeStatus.RefusedSystemOrProtectedApp, explorerResult.Status);
        Assert.AreEqual(0, verifier.PostedHwnds.Count);

        // System32 host
        var sys32Group = MakeSingleMemberGroup(
            pid: 500,
            startTicks: 1000,
            name: "dwm.exe",
            exePath: @"C:\Windows\System32\dwm.exe",
            isGuiApp: true);

        var sys32Result = quitter.RequestGracefulQuit(sys32Group);
        Assert.AreEqual(QuitOutcomeStatus.RefusedSystemOrProtectedApp, sys32Result.Status);
        Assert.AreEqual(0, verifier.PostedHwnds.Count);

        // Current Optimer process itself
        var selfGroup = MakeSingleMemberGroup(
            pid: 7777,
            startTicks: 1000,
            name: "AmbystoOptimer.exe",
            exePath: @"C:\Program Files\Ambysto Optimer\AmbystoOptimer.exe",
            isGuiApp: true);

        var selfResult = quitter.RequestGracefulQuit(selfGroup);
        Assert.AreEqual(QuitOutcomeStatus.RefusedSystemOrProtectedApp, selfResult.Status);
        Assert.AreEqual(0, verifier.PostedHwnds.Count);
    }

    [TestMethod]
    public void AppQuitterRefusesWhenProcessIdentityOrExecutablePathChangedBeforePostingClose()
    {
        // Hand Mutation (g): AppQuitter MUST re-check ProcessIdentity (StartTimeTicks) and ExecutablePath immediately before PostCloseMessage
        var windows = new FakeWindowList([new VisibleWindowInfo(0x200, 600)]);
        var verifier = new FakeIdentityVerifier();
        var quitter = new AppQuitter(windows, verifier, currentOptimerProcessId: 7777);

        var group = MakeSingleMemberGroup(
            pid: 600,
            startTicks: 50_000,
            name: "notepad.exe",
            exePath: @"C:\Program Files\NotepadPlus\notepad.exe",
            isGuiApp: true);

        // Case 1: PID 600 was reused by a newer process with different StartTimeTicks (59_999 != 50_000)
        verifier.Register(600, new ProcessIdentity(600, 59_999), @"C:\Program Files\NotepadPlus\notepad.exe");
        var reusedResult = quitter.RequestGracefulQuit(group);
        Assert.AreEqual(QuitOutcomeStatus.RefusedIdentityChanged, reusedResult.Status);
        Assert.AreEqual(0, reusedResult.WindowsSignaled);
        Assert.AreEqual(0, verifier.PostedHwnds.Count);

        // Case 2: Process exited (TryReadIdentityAndPath returns false)
        verifier.Clear();
        var exitedResult = quitter.RequestGracefulQuit(group);
        Assert.AreEqual(QuitOutcomeStatus.RefusedIdentityChanged, exitedResult.Status);
        Assert.AreEqual(0, verifier.PostedHwnds.Count);

        // Case 3: Identity matches, but ExecutablePath changed
        verifier.Register(600, new ProcessIdentity(600, 50_000), @"C:\Temp\other.exe");
        var pathChangedResult = quitter.RequestGracefulQuit(group);
        Assert.AreEqual(QuitOutcomeStatus.RefusedExecutablePathChanged, pathChangedResult.Status);
        Assert.AreEqual(0, pathChangedResult.WindowsSignaled);
        Assert.AreEqual(0, verifier.PostedHwnds.Count);
    }

    [TestMethod]
    public void AppQuitterPostsCloseToVisibleWindowsWhenIdentityAndExecutablePathMatch()
    {
        var windows = new FakeWindowList([
            new VisibleWindowInfo(0x301, 700),
            new VisibleWindowInfo(0x302, 700),
            new VisibleWindowInfo(0x399, 888) // belongs to another process
        ]);
        var verifier = new FakeIdentityVerifier();
        verifier.Register(700, new ProcessIdentity(700, 90_000), @"C:\Program Files\Acme\Acme.exe");

        var quitter = new AppQuitter(windows, verifier, currentOptimerProcessId: 7777);
        var group = MakeSingleMemberGroup(
            pid: 700,
            startTicks: 90_000,
            name: "Acme.exe",
            exePath: @"C:\Program Files\Acme\Acme.exe",
            isGuiApp: true);

        var okResult = quitter.RequestGracefulQuit(group);
        Assert.AreEqual(QuitOutcomeStatus.PostedClose, okResult.Status);
        Assert.AreEqual(2, okResult.WindowsSignaled);
        CollectionAssert.AreEqual(new nint[] { 0x301, 0x302 }, verifier.PostedHwnds);

        // When no visible windows exist for the group -> RefusedNoVisibleWindows
        var emptyWindows = new FakeWindowList([new VisibleWindowInfo(0x399, 888)]);
        var quitterNoWin = new AppQuitter(emptyWindows, verifier, currentOptimerProcessId: 7777);
        var noWinResult = quitterNoWin.RequestGracefulQuit(group);
        Assert.AreEqual(QuitOutcomeStatus.RefusedNoVisibleWindows, noWinResult.Status);
    }

    [TestMethod]
    [TestCategory("Console")]
    public void RealWindowEnumeratorAndAppQuitterCloseSpawnedGuiProcessInConsoleSession()
    {
        using var temp = new TempTestDirectory("optimer-gui-quit");
        var appDir = temp.CreateSubdirectory("OptimerTestGuiApp");
        var hostExe = Path.Combine(appDir, "OptimerTestGuiHost.exe");
        File.Copy(@"C:\Windows\System32\WindowsPowerShell\v1.0\powershell.exe", hostExe);

        var psi = new ProcessStartInfo(hostExe)
        {
            UseShellExecute = false,
            CreateNoWindow = false,
            WorkingDirectory = appDir,
        };
        psi.ArgumentList.Add("-NoProfile");
        psi.ArgumentList.Add("-Sta");
        psi.ArgumentList.Add("-Command");
        psi.ArgumentList.Add("Add-Type -AssemblyName System.Windows.Forms; $f = New-Object System.Windows.Forms.Form; $f.Text = 'OptimerQuitProbe'; $f.Width = 320; $f.Height = 200; [void]$f.ShowDialog()");

        using var proc = Process.Start(psi) ?? throw new InvalidOperationException("Failed to start GUI probe process.");
        try
        {
            var windowEnumerator = new WindowEnumerator();
            IReadOnlyList<VisibleWindowInfo> visible = [];
            var sw = Stopwatch.StartNew();
            while (sw.Elapsed < TimeSpan.FromSeconds(10))
            {
                visible = windowEnumerator.GetVisibleTopLevelWindows();
                if (visible.Any(w => w.ProcessId == proc.Id))
                {
                    break;
                }

                Thread.Sleep(100);
            }

            Assert.IsTrue(visible.Any(w => w.ProcessId == proc.Id), $"Expected WindowEnumerator to find a visible top-level window for PID {proc.Id}.");

            var sampler = new ProcessSampler();
            var sample = sampler.Sample();
            var groups = ProcessGrouper.GroupProcesses(sample, visible, Environment.ProcessId);
            var targetGroup = groups.FirstOrDefault(g => g.Members.Any(m => m.ProcessId == proc.Id));
            Assert.IsNotNull(targetGroup, $"Expected ProcessGrouper to include spawned GUI process {proc.Id}.");
            Assert.IsTrue(targetGroup.IsGuiApp);
            Assert.IsTrue(targetGroup.CanQuit);

            var quitter = new AppQuitter(windowEnumerator, new LiveProcessIdentityVerifier(), Environment.ProcessId);
            var quitRes = quitter.RequestGracefulQuit(targetGroup);
            Assert.AreEqual(QuitOutcomeStatus.PostedClose, quitRes.Status, quitRes.Message);
            Assert.IsTrue(quitRes.WindowsSignaled >= 1);

            Assert.IsTrue(proc.WaitForExit(5000), "Expected spawned GUI process to exit gracefully after WM_CLOSE.");
        }
        finally
        {
            if (!proc.HasExited)
            {
                proc.Kill(entireProcessTree: true);
                proc.WaitForExit(2000);
            }
        }
    }

    private sealed partial class LiveProcessIdentityVerifier : IProcessIdentityVerifier
    {
        private const uint WmClose = 0x0010;
        private readonly ProcessReader _reader = new();

        [LibraryImport("user32.dll", EntryPoint = "PostMessageW", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static partial bool PostMessageW(nint hWnd, uint msg, nint wParam, nint lParam);

        public bool TryReadIdentityAndPath(int pid, out ProcessIdentity identity, out string? executablePath)
        {
            var snap = _reader.ReadSnapshot();
            var match = snap.Processes.FirstOrDefault(p => p.IsReadable && p.Identity.ProcessId == pid);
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

    private static AppGroupRow MakeSingleMemberGroup(
        int pid,
        long startTicks,
        string name,
        string exePath,
        bool isGuiApp)
    {
        var member = new ProcessMemberRow(
            ProcessId: pid,
            StartTimeTicks: startTicks,
            Name: name,
            ExecutablePath: exePath,
            MemoryBytes: 100 * ByteFormatter.OneMiB,
            CpuPercent: 1.0,
            IoBytesPerSecond: 0.0,
            ParentProcessId: null,
            ParentName: null,
            ExceedsEightGiB: false);

        return new AppGroupRow(
            GroupKey: exePath,
            DisplayName: name,
            RepresentativeExecutablePath: exePath,
            RepresentativeProcessId: pid,
            TotalMemoryBytes: member.MemoryBytes,
            TotalCpuPercent: 1.0,
            TotalIoBytesPerSecond: 0.0,
            IsGuiApp: isGuiApp,
            CanQuit: isGuiApp,
            Members: [member],
            HeavyProcessesOverEightGiB: []);
    }

    private sealed class FakeWindowList : IWindowEnumerator
    {
        private readonly IReadOnlyList<VisibleWindowInfo> _windows;

        public FakeWindowList(IReadOnlyList<VisibleWindowInfo> windows) => _windows = windows;

        public IReadOnlyList<VisibleWindowInfo> GetVisibleTopLevelWindows() => _windows;
    }

    private sealed class FakeIdentityVerifier : IProcessIdentityVerifier
    {
        private readonly Dictionary<int, (ProcessIdentity Identity, string? Path)> _entries = new();

        public List<nint> PostedHwnds { get; } = [];
        public bool ShouldPostSucceed { get; set; } = true;

        public void Register(int pid, ProcessIdentity identity, string? executablePath) =>
            _entries[pid] = (identity, executablePath);

        public void Clear() => _entries.Clear();

        public bool TryReadIdentityAndPath(int pid, out ProcessIdentity identity, out string? executablePath)
        {
            if (_entries.TryGetValue(pid, out var entry))
            {
                identity = entry.Identity;
                executablePath = entry.Path;
                return true;
            }

            identity = default;
            executablePath = null;
            return false;
        }

        public bool PostCloseMessage(nint hwnd)
        {
            if (!ShouldPostSucceed)
            {
                return false;
            }

            PostedHwnds.Add(hwnd);
            return true;
        }
    }
}
