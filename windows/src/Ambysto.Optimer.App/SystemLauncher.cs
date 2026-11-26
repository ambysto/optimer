using System;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using Ambysto.Optimer.Core.Cleanup;
using Windows.System;

namespace Ambysto.Optimer.App;

/// <summary>The ONLY file in <c>windows/src</c> allowed to call <c>Windows.System.Launcher</c> or <c>Process.Start</c>.</summary>
internal static class SystemLauncher
{
    internal static bool SuppressExternalLaunch { get; set; }
    internal static string? LastLaunchTarget { get; private set; }

    internal static Task<bool> OpenWebPageAsync(Uri page)
    {
        ArgumentNullException.ThrowIfNull(page);
        if (page.Scheme != Uri.UriSchemeHttps)
        {
            return Task.FromResult(false);
        }

        LastLaunchTarget = page.ToString();
        if (SuppressExternalLaunch)
        {
            return Task.FromResult(true);
        }

        return Launcher.LaunchUriAsync(page).AsTask();
    }

    internal static async Task<bool> OpenLeanHandOffAsync(LeanHandOffResolution resolution)
    {
        ArgumentNullException.ThrowIfNull(resolution);
        if (resolution.Kind == LeanHandOffTargetKind.LaunchInstalledApp
            && !string.IsNullOrWhiteSpace(resolution.ExecutablePath)
            && Path.IsPathFullyQualified(resolution.ExecutablePath)
            && File.Exists(resolution.ExecutablePath)
            && (File.GetAttributes(resolution.ExecutablePath) & FileAttributes.ReparsePoint) == 0)
        {
            LastLaunchTarget = resolution.ExecutablePath;
            if (SuppressExternalLaunch)
            {
                return true;
            }

            using var proc = Process.Start(new ProcessStartInfo
            {
                FileName = resolution.ExecutablePath,
                WorkingDirectory = Path.GetDirectoryName(resolution.ExecutablePath) ?? string.Empty,
                UseShellExecute = false,
            });
            return proc is not null;
        }

        return await OpenWebPageAsync(resolution.LandingUri).ConfigureAwait(true);
    }
}
