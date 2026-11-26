using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using Ambysto.Kit.Safety;

namespace Ambysto.Optimer.Core.Tests;

internal sealed class TempTestDirectory : IDisposable
{
    public TempTestDirectory(string prefix = "optimer-test")
    {
        RootPath = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(),
            string.Create(CultureInfo.InvariantCulture, $"{prefix}-{Guid.NewGuid():N}"));
        Directory.CreateDirectory(RootPath);
    }

    public string RootPath { get; }

    public string CreateSubdirectory(string relativePath)
    {
        var full = System.IO.Path.Combine(RootPath, relativePath);
        Directory.CreateDirectory(full);
        return full;
    }

    public string WriteFile(string relativePath, byte[] content, DateTime? lastWriteUtc = null)
    {
        var full = System.IO.Path.Combine(RootPath, relativePath);
        var parent = System.IO.Path.GetDirectoryName(full);
        if (!string.IsNullOrEmpty(parent))
        {
            Directory.CreateDirectory(parent);
        }

        File.WriteAllBytes(full, content);
        if (lastWriteUtc.HasValue)
        {
            File.SetLastWriteTimeUtc(full, lastWriteUtc.Value);
        }

        return full;
    }

    public void Dispose()
    {
        try
        {
            DeleteDirectorySafe(RootPath);
        }
        catch (IOException)
        {
            // Best-effort cleanup in tests.
        }
        catch (UnauthorizedAccessException)
        {
            // Best-effort cleanup in tests.
        }
    }

    private static void DeleteDirectorySafe(string path)
    {
        if (!Directory.Exists(path))
        {
            return;
        }

        var attrs = File.GetAttributes(path);
        if ((attrs & FileAttributes.ReparsePoint) != 0)
        {
            Directory.Delete(path, recursive: false);
            return;
        }

        foreach (var dir in Directory.EnumerateDirectories(path))
        {
            DeleteDirectorySafe(dir);
        }

        foreach (var file in Directory.EnumerateFiles(path))
        {
            File.SetAttributes(file, FileAttributes.Normal);
            File.Delete(file);
        }

        File.SetAttributes(path, FileAttributes.Normal);
        Directory.Delete(path, recursive: false);
    }
}

internal static partial class SafetyTestFactory
{
    [LibraryImport("kernel32.dll", EntryPoint = "CreateHardLinkW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool CreateHardLink(string lpFileName, string lpExistingFileName, nint lpSecurityAttributes);

    public static void CreateDirectoryJunction(string junctionPath, string targetPath)
    {
        var psi = new ProcessStartInfo("cmd.exe")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        psi.ArgumentList.Add("/c");
        psi.ArgumentList.Add("mklink");
        psi.ArgumentList.Add("/J");
        psi.ArgumentList.Add(junctionPath);
        psi.ArgumentList.Add(targetPath);

        using var proc = Process.Start(psi) ?? throw new InvalidOperationException("Failed to start cmd.exe for mklink /J.");
        proc.WaitForExit(10_000);
        if (proc.ExitCode != 0)
        {
            var err = proc.StandardError.ReadToEnd();
            throw new InvalidOperationException($"mklink /J failed ({proc.ExitCode}): {err}");
        }
    }

    public static ItemFacts CreateItemFacts(
        string canonicalPath,
        string profileFolder,
        string? profilesFolder = null,
        ulong volumeSerial = 1001UL,
        ulong systemVolumeSerial = 1001UL,
        IReadOnlyList<OwnerFact>? owners = null,
        bool isSystemLocation = false)
    {
        var resolvedProfiles = profilesFolder ?? System.IO.Path.GetDirectoryName(profileFolder) ?? @"C:\Users";
        var resolvedOwners = owners ?? [new OwnerFact(canonicalPath, "S-1-5-21-1000-1", OwnedByCurrentUser: true)];
        var ctor = typeof(ItemFacts).GetConstructor(
            BindingFlags.Instance | BindingFlags.NonPublic,
            binder: null,
            [typeof(string), typeof(string), typeof(string), typeof(ulong), typeof(ulong), typeof(IReadOnlyList<OwnerFact>), typeof(bool)],
            modifiers: null) ?? throw new MissingMethodException(nameof(ItemFacts), ".ctor");

        return (ItemFacts)ctor.Invoke([canonicalPath, profileFolder, resolvedProfiles, volumeSerial, systemVolumeSerial, resolvedOwners, isSystemLocation]);
    }

    public static ApprovedItem CreateApprovedItem(
        string canonicalPath,
        FileStamp stamp,
        long allocatedBytes,
        long logicalBytes,
        int fileCount,
        ItemFacts? facts = null)
    {
        var itemFacts = facts ?? CreateItemFacts(canonicalPath, @"C:\Users\alice");
        var ctor = typeof(ApprovedItem).GetConstructor(
            BindingFlags.Instance | BindingFlags.NonPublic,
            binder: null,
            [typeof(string), typeof(FileStamp), typeof(long), typeof(long), typeof(int), typeof(ItemFacts)],
            modifiers: null) ?? throw new MissingMethodException(nameof(ApprovedItem), ".ctor");

        return (ApprovedItem)ctor.Invoke([canonicalPath, stamp, allocatedBytes, logicalBytes, fileCount, itemFacts]);
    }

    public static ApprovedItem CreateApprovedItemFromDisk(string path, string? profileFolder = null)
    {
        var factsResult = FileFacts.Read(path);
        if (!factsResult.Succeeded || factsResult.Stamp is null || factsResult.CanonicalPath is null)
        {
            throw new InvalidOperationException($"FileFacts.Read failed for '{path}': {factsResult.FailureReason} {factsResult.Detail}");
        }

        var stamp = factsResult.Stamp.Value;
        var canonical = factsResult.CanonicalPath;
        long logicalBytes;
        int fileCount;

        if (stamp.Length.HasValue)
        {
            logicalBytes = stamp.Length.Value;
            fileCount = 1;
        }
        else
        {
            (logicalBytes, fileCount) = MeasureDirectoryNonReparse(canonical);
        }

        var itemFacts = CreateItemFacts(
            canonical,
            profileFolder ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            volumeSerial: stamp.Identity.VolumeSerial,
            systemVolumeSerial: stamp.Identity.VolumeSerial);

        return CreateApprovedItem(canonical, stamp, logicalBytes, logicalBytes, fileCount, itemFacts);
    }

    public static GateResult CreateApprovedGateResult(ApprovedItem approved)
    {
        var ctor = typeof(GateResult).GetConstructor(
            BindingFlags.Instance | BindingFlags.NonPublic,
            binder: null,
            [typeof(ApprovedItem)],
            modifiers: null) ?? throw new MissingMethodException(nameof(GateResult), ".ctor(ApprovedItem)");

        return (GateResult)ctor.Invoke([approved]);
    }

    public static GateResult CreateRefusedGateResult(RefusalReason reason, string? detail = null)
    {
        var ctor = typeof(GateResult).GetConstructor(
            BindingFlags.Instance | BindingFlags.NonPublic,
            binder: null,
            [typeof(RefusalReason), typeof(string)],
            modifiers: null) ?? throw new MissingMethodException(nameof(GateResult), ".ctor(RefusalReason, string)");

        return (GateResult)ctor.Invoke([reason, detail]);
    }

    public static InUseResult CreateInUseResult(IReadOnlyList<InUseHolder> holders, int unreadableProcessCount = 0)
    {
        var ctor = typeof(InUseResult).GetConstructor(
            BindingFlags.Instance | BindingFlags.NonPublic,
            binder: null,
            [typeof(IReadOnlyList<InUseHolder>), typeof(int)],
            modifiers: null) ?? throw new MissingMethodException(nameof(InUseResult), ".ctor");

        return (InUseResult)ctor.Invoke([holders, unreadableProcessCount]);
    }

    private static (long LogicalBytes, int FileCount) MeasureDirectoryNonReparse(string root)
    {
        long totalBytes = 0;
        int count = 0;
        var stack = new Stack<string>();
        stack.Push(root);

        while (stack.Count > 0)
        {
            var current = stack.Pop();
            foreach (var file in Directory.EnumerateFiles(current))
            {
                var attrs = File.GetAttributes(file);
                if ((attrs & FileAttributes.ReparsePoint) != 0)
                {
                    continue;
                }

                var facts = FileFacts.Read(file);
                if (facts.Succeeded && facts.Stamp?.Length is long len)
                {
                    totalBytes += len;
                    count++;
                }
            }

            foreach (var subDir in Directory.EnumerateDirectories(current))
            {
                var attrs = File.GetAttributes(subDir);
                if ((attrs & FileAttributes.ReparsePoint) != 0)
                {
                    continue;
                }

                stack.Push(subDir);
            }
        }

        return (totalBytes, count);
    }
}

internal sealed class AmbyCloudTestScope : IDisposable
{
    public const string DefaultExePath = @"C:\Ambysto\tools\AmbyCloud\AmbyCloud.exe";

    private readonly string _syncRootPath;
    private readonly string _logFilePath;
    private Process? _serverProcess;

    public AmbyCloudTestScope(string syncRootPath, string manifestJson, string logFilePath)
    {
        _syncRootPath = syncRootPath;
        _logFilePath = logFilePath;
        Directory.CreateDirectory(_syncRootPath);

        var manifestFile = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(logFilePath)!, "ambycloud-manifest.json");
        File.WriteAllText(manifestFile, manifestJson);

        RunCommand("register", "--root", _syncRootPath);
        RunCommand("populate", "--root", _syncRootPath, "--manifest", manifestFile);

        var psi = new ProcessStartInfo(DefaultExePath)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        psi.ArgumentList.Add("serve");
        psi.ArgumentList.Add("--root");
        psi.ArgumentList.Add(_syncRootPath);
        psi.ArgumentList.Add("--log");
        psi.ArgumentList.Add(_logFilePath);
        psi.ArgumentList.Add("--ignore-stdin");
        psi.ArgumentList.Add("--seconds");
        psi.ArgumentList.Add("25");

        _serverProcess = Process.Start(psi) ?? throw new InvalidOperationException("Failed to start AmbyCloud serve.");
        System.Threading.Thread.Sleep(250);
    }

    public int CountFetchEvents()
    {
        if (!File.Exists(_logFilePath))
        {
            return 0;
        }

        int count = 0;
        using var stream = new FileStream(_logFilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream);
        while (reader.ReadLine() is { } line)
        {
            if (line.Contains("\"event\":\"fetch\"", StringComparison.OrdinalIgnoreCase))
            {
                count++;
            }
        }

        return count;
    }

    public void Dispose()
    {
        if (_serverProcess is not null)
        {
            try
            {
                if (!_serverProcess.HasExited)
                {
                    _serverProcess.Kill(entireProcessTree: true);
                    _serverProcess.WaitForExit(3000);
                }
            }
            catch (InvalidOperationException)
            {
            }
            finally
            {
                _serverProcess.Dispose();
                _serverProcess = null;
            }
        }

        try
        {
            RunCommand("unregister", "--root", _syncRootPath);
        }
        catch (InvalidOperationException)
        {
        }
    }

    private static void RunCommand(params string[] args)
    {
        var psi = new ProcessStartInfo(DefaultExePath)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var arg in args)
        {
            psi.ArgumentList.Add(arg);
        }

        using var proc = Process.Start(psi) ?? throw new InvalidOperationException("Failed to start AmbyCloud.exe.");
        proc.WaitForExit(10_000);
        if (proc.ExitCode != 0)
        {
            var outText = proc.StandardOutput.ReadToEnd();
            var errText = proc.StandardError.ReadToEnd();
            throw new InvalidOperationException($"AmbyCloud {string.Join(' ', args)} failed ({proc.ExitCode}): {outText} {errText}");
        }
    }
}
