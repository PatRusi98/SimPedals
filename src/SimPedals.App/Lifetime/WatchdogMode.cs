using System.ComponentModel;
using System.Diagnostics;
using SimPedals.Core.Engine;
using SimPedals.Windows.VJoy;

namespace SimPedals.App.Lifetime;

/// <summary>
/// Starts and runs the vJoy watchdog, which restores the app's safe vJoy values if the app dies without a clean shutdown.
/// </summary>
/// <remarks>
/// The app starts <c>SimPedals.exe --watchdog-launch &lt;app pid&gt; &lt;settings folder&gt;</c>, which starts
/// <c>SimPedals.exe --watchdog &lt;app pid&gt; &lt;settings folder&gt;</c> and exits at once. The watchdog therefore has
/// no live parent: it is not part of the app's process tree, so "End process tree" or ending the app's task in Task
/// Manager does not kill it too. A user can still end the watchdog process itself. The settings folder is the one the
/// app resolved (it may be the <c>%LOCALAPPDATA%</c> fallback); the watchdog never resolves it again.
/// </remarks>
public static class WatchdogMode
{
    /// <summary>Exit code of a watchdog command line that is not valid (no UI is started for it).</summary>
    public const int ExitInvalidArguments = 4;

    /// <summary>Exit code of the launcher when the watchdog process could not be started.</summary>
    public const int ExitLaunchFailed = 5;

    /// <summary>Starts the watchdog for this process. Failures are traced; the app runs on without it.</summary>
    public static void Start(string exePath, string settingsDirectory) =>
        StartProcess(CreateStartInfo(exePath, WatchdogCommand.Launch, Environment.ProcessId, settingsDirectory));

    /// <summary>A windowless start of <paramref name="exePath"/> with the watchdog arguments, each passed as its own argument.</summary>
    internal static ProcessStartInfo CreateStartInfo(string exePath, WatchdogCommand command, int parentPid, string settingsDirectory)
    {
        var start = new ProcessStartInfo(exePath)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = AppContext.BaseDirectory,
        };
        foreach (var argument in WatchdogArguments.Build(command, parentPid, settingsDirectory)) start.ArgumentList.Add(argument);
        return start;
    }

    /// <summary>
    /// Entry point for a command line that <see cref="WatchdogArguments.IsWatchdogCommand"/> accepted: launches or runs the
    /// watchdog and returns the exit code; <see cref="ExitInvalidArguments"/> if the arguments are not valid.
    /// </summary>
    public static int Run(IReadOnlyList<string> args)
    {
        if (!WatchdogArguments.TryParse(args, out var command, out int parentPid, out var settingsDirectory))
        {
            Trace.WriteLine($"SimPedals watchdog: invalid arguments: {string.Join(' ', args)}");
            return ExitInvalidArguments;
        }

        if (command == WatchdogCommand.Launch)
        {
            // Start the real watchdog and exit, so it outlives this launcher without a parent in the app's tree.
            return StartProcess(CreateStartInfo(Environment.ProcessPath ?? "", WatchdogCommand.Watch, parentPid, settingsDirectory))
                ? 0 : ExitLaunchFailed;
        }

        IVJoyOutput vjoy = VJoyOutput.TryCreate(out _) is { } output ? output : NullVJoyOutput.Instance;
        return VJoyWatchdog.Run(parentPid, settingsDirectory, vjoy);
    }

    private static bool StartProcess(ProcessStartInfo start)
    {
        try
        {
            using var _ = Process.Start(start);
            return true;
        }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException or IOException or PlatformNotSupportedException)
        {
            Trace.WriteLine($"SimPedals: could not start the vJoy watchdog: {e.Message}");
            return false;
        }
    }
}
