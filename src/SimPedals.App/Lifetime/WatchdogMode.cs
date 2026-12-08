using System.ComponentModel;
using System.Diagnostics;
using SimPedals.Core.Engine;
using SimPedals.Core.Settings;
using SimPedals.Windows.VJoy;

namespace SimPedals.App.Lifetime;

/// <summary>The <c>--watchdog &lt;pid&gt;</c> process: restores the parent's safe vJoy values if it dies without a clean shutdown.</summary>
public static class WatchdogMode
{
    /// <summary>Starts <c>&lt;exe&gt; --watchdog &lt;this pid&gt;</c> without a window. Failures are traced; the app runs on without it.</summary>
    public static void Start(string exePath)
    {
        try
        {
            var start = new ProcessStartInfo(exePath, WatchdogArguments.Format(Environment.ProcessId))
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = AppContext.BaseDirectory,
            };
            using var _ = Process.Start(start);
        }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException or IOException or PlatformNotSupportedException)
        {
            Trace.WriteLine($"SimPedals: could not start the vJoy watchdog: {e.Message}");
        }
    }

    /// <summary>Runs <see cref="VJoyWatchdog.Run"/> for <paramref name="parentPid"/>; returns its exit code.</summary>
    public static int Run(int parentPid)
    {
        string settingsDirectory;
        try
        {
            // Same resolution as the app (exe folder, else %LOCALAPPDATA%); nothing is read or written here.
            settingsDirectory = new SettingsStore(AppContext.BaseDirectory, Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)).Directory;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Trace.WriteLine($"SimPedals watchdog: settings folder unavailable: {e.Message}");
            return VJoyWatchdog.ExitNothingToDo;
        }

        IVJoyOutput vjoy = VJoyOutput.TryCreate(out _) is { } output ? output : NullVJoyOutput.Instance;
        return VJoyWatchdog.Run(parentPid, settingsDirectory, vjoy);
    }
}
