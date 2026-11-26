using System;
using System.Collections.Generic;
using System.IO;
using Microsoft.Win32;

namespace Ambysto.Optimer.Core.Cleanup;

public enum LeanHandOffTargetKind
{
    LaunchInstalledApp,
    OpenLandingPage
}

public sealed record LeanHandOffResolution(
    LeanHandOffTargetKind Kind,
    string? ExecutablePath,
    Uri LandingUri,
    string ActionLabel);

public static class LeanHandOff
{
    private const string ExecutableFileName = "AmbystoLean.exe";
    private const string UninstallRegistryPath = @"Software\Microsoft\Windows\CurrentVersion\Uninstall";

    public static Uri LandingUri { get; } = new("https://lean.ambysto.com/");
    public const string DefaultRelativeExecutablePath = @"Programs\Ambysto Lean\AmbystoLean.exe";

    public static LeanHandOffResolution Resolve(
        string localAppDataPath,
        IEnumerable<string>? registryInstallLocations = null)
    {
        var candidateDirectories = new List<string>();
        if (!string.IsNullOrWhiteSpace(localAppDataPath))
        {
            candidateDirectories.Add(Path.Combine(localAppDataPath, "Programs", "Ambysto Lean"));
        }

        if (registryInstallLocations is not null)
        {
            foreach (var loc in registryInstallLocations)
            {
                if (!string.IsNullOrWhiteSpace(loc))
                {
                    candidateDirectories.Add(loc);
                }
            }
        }
        else
        {
            foreach (var loc in ReadRegistryInstallLocations())
            {
                candidateDirectories.Add(loc);
            }
        }

        foreach (var dir in candidateDirectories)
        {
            if (TryVerifyPlainExecutableInDirectory(dir, out var verifiedExePath))
            {
                return new LeanHandOffResolution(
                    LeanHandOffTargetKind.LaunchInstalledApp,
                    verifiedExePath,
                    LandingUri,
                    "Open in Ambysto Lean");
            }
        }

        return new LeanHandOffResolution(
            LeanHandOffTargetKind.OpenLandingPage,
             null,
            LandingUri,
            "Get Ambysto Lean");
    }

    private static bool TryVerifyPlainExecutableInDirectory(string directoryPath, out string? executablePath)
    {
        executablePath = null;
        if (string.IsNullOrWhiteSpace(directoryPath) || !Path.IsPathFullyQualified(directoryPath))
        {
            return false;
        }

        try
        {
            if (!Directory.Exists(directoryPath))
            {
                return false;
            }

            var dirAttrs = File.GetAttributes(directoryPath);
            if ((dirAttrs & FileAttributes.ReparsePoint) != 0)
            {
                return false;
            }

            var candidateExe = Path.Combine(directoryPath, ExecutableFileName);
            if (!File.Exists(candidateExe))
            {
                return false;
            }

            var fileAttrs = File.GetAttributes(candidateExe);
            if ((fileAttrs & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0)
            {
                return false;
            }

            executablePath = candidateExe;
            return true;
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static List<string> ReadRegistryInstallLocations()
    {
        var results = new List<string>();
        ReadUninstallHive(Registry.CurrentUser, results);
        ReadUninstallHive(Registry.LocalMachine, results);
        return results;
    }

    private static void ReadUninstallHive(RegistryKey root, List<string> results)
    {
        try
        {
            using var uninstallKey = root.OpenSubKey(UninstallRegistryPath, writable: false);
            if (uninstallKey is null)
            {
                return;
            }

            foreach (var subKeyName in uninstallKey.GetSubKeyNames())
            {
                using var subKey = uninstallKey.OpenSubKey(subKeyName, writable: false);
                var displayName = subKey?.GetValue("DisplayName") as string;
                if (!string.Equals(displayName, "Ambysto Lean", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var installLocation = subKey?.GetValue("InstallLocation") as string;
                if (!string.IsNullOrWhiteSpace(installLocation))
                {
                    results.Add(installLocation.Trim());
                }
            }
        }
        catch (System.Security.SecurityException)
        {
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
