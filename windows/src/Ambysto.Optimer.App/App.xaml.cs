using System;
using System.Globalization;
using System.IO;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;

namespace Ambysto.Optimer.App;

public partial class App : Application, IDisposable
{
    private OptimerRuntime? _runtime;

    public void Dispose()
    {
        _runtime?.Dispose();
        GC.SuppressFinalize(this);
    }

    public App()
    {
        UnhandledException += (_, e) => CrashLog.Append("UnhandledException", e.Exception, e.Message);
        AppDomain.CurrentDomain.UnhandledException += (_, e) => CrashLog.Append("AppDomain", e.ExceptionObject as Exception, null);
        InitializeComponent();
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        try
        {
            AlertNotifier.UseAppId();
            var options = AppOptions.Parse(Environment.GetCommandLineArgs());

            if (!string.IsNullOrWhiteSpace(options.SnapshotJsonPath))
            {
                OptimerRuntime.RunHeadlessSnapshotAndExit(options);
                Environment.Exit(0);
                return;
            }

            _runtime = new OptimerRuntime(options, DispatcherQueue.GetForCurrentThread());

            if (string.Equals(options.OpenTarget, "popover", StringComparison.OrdinalIgnoreCase))
            {
                _runtime.TogglePopover();
            }
            else
            {
                _runtime.ShowMainWindow(options.OpenTarget);
            }

            if (options.OpenFloating)
            {
                _runtime.ToggleFloatingMonitor(options.OpenFloatingExpanded);
            }
        }
        catch (Exception ex)
        {
            CrashLog.Append("OnLaunched", ex, null);
            throw;
        }
    }
}

internal static class CrashLog
{
    internal static void Append(string where, Exception? exception, string? message)
    {
        try
        {
            var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Ambysto", "Optimer");
            Directory.CreateDirectory(folder);
            var text = string.Create(
                CultureInfo.InvariantCulture,
                $"--- {DateTime.UtcNow:O} {where}\nmessage: {message}\n{exception}\n");
            File.AppendAllText(Path.Combine(folder, "crash.log"), text);
        }
        catch (Exception)
        {
        }
    }
}
