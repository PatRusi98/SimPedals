using System.ComponentModel;
using System.Diagnostics;
using SimPedals.Core.Engine;

namespace SimPedals.Windows.VJoy;

/// <summary>
/// Guards against a stuck vJoy output when SimPedals is killed (Task Manager, crash without the unhandled-exception
/// handler): a second process waits for the app to exit and, unless the app recorded a clean shutdown, writes the
/// last saved safe values to vJoy.
/// </summary>
/// <remarks>
/// <para>Intended wiring (App, Task 11): the app calls <see cref="SafeStateFile.Reset"/> at start, persists
/// <c>OutputEngine.CurrentSafeValues</c> on every <c>OutputEngine.Applied</c> with <see cref="SafeStateFile.Write"/>,
/// calls <see cref="SafeStateFile.MarkCleanShutdown"/> after <c>OutputEngine.Shutdown()</c>, and starts
/// <c>SimPedals.exe --watchdog &lt;its pid&gt;</c>, whose entry point runs
/// <c>VJoyWatchdog.Run(pid, settingsDirectory, VJoyOutput.TryCreate(out _) ?? unavailable-output)</c> and exits
/// with the returned code. The watchdog does not touch vJoy until the parent has exited.</para>
/// <para>Limitation: "End process tree" in Task Manager also kills the watchdog (it is a child process).</para>
/// <para>Whether vJoy releases a killed process's devices and keeps or resets their values is not verified yet
/// (vJoy was not installed on the development machine); acquiring is therefore retried for a while.</para>
/// </remarks>
public static class VJoyWatchdog
{
    /// <summary>The safe values were written to every device.</summary>
    public const int ExitWritten = 0;

    /// <summary>Clean shutdown, or no safe values stored: nothing to do.</summary>
    public const int ExitNothingToDo = 1;

    /// <summary>vJoy is unavailable, or a device could not be acquired or written.</summary>
    public const int ExitVJoyUnavailable = 2;

    /// <summary>How often acquiring a device is tried (a killed owner may take a moment to be released).</summary>
    internal const int AcquireAttempts = 10;

    private static readonly TimeSpan DefaultPollInterval = TimeSpan.FromMilliseconds(200);

    /// <summary>
    /// Waits until process <paramref name="parentPid"/> has exited (an id that is not running counts as exited),
    /// then restores the safe values stored by <see cref="SafeStateFile"/> in <paramref name="settingsDirectory"/>:
    /// for each vJoy device involved acquire, write its targets' safe values, relinquish. Never throws.
    /// </summary>
    /// <param name="pollInterval">Delay between acquire attempts, and between checks if the parent cannot be waited on directly. Default 200 ms.</param>
    /// <returns><see cref="ExitWritten"/>, <see cref="ExitNothingToDo"/> or <see cref="ExitVJoyUnavailable"/>.</returns>
    public static int Run(int parentPid, string settingsDirectory, IVJoyOutput vjoy, TimeSpan? pollInterval = null)
    {
        var poll = pollInterval is { } p && p > TimeSpan.Zero ? p : DefaultPollInterval;
        try
        {
            WaitForExit(parentPid, poll);

            if (SafeStateFile.WasCleanShutdown(settingsDirectory)) return ExitNothingToDo;
            var safeValues = SafeStateFile.Read(settingsDirectory);
            if (safeValues.Count == 0) return ExitNothingToDo;
            if (!vjoy.IsAvailable) return ExitVJoyUnavailable;

            bool allWritten = true;
            foreach (var device in safeValues.GroupBy(v => v.Key.DeviceId).OrderBy(g => g.Key))
            {
                if (!TryAcquire(vjoy, device.Key, poll))
                {
                    allWritten = false;
                    continue;
                }
                foreach (var (target, value) in device.OrderBy(v => v.Key.Axis))
                {
                    allWritten &= Try(() => vjoy.SetAxis(target, value));
                }
                allWritten &= Try(() => vjoy.Relinquish(device.Key));
            }
            return allWritten ? ExitWritten : ExitVJoyUnavailable;
        }
        catch (Exception e)
        {
            Trace.WriteLine($"SimPedals watchdog: {e}");
            return ExitVJoyUnavailable;
        }
    }

    private static void WaitForExit(int pid, TimeSpan poll)
    {
        if (pid <= 0) return; // 0 is the System Idle Process, never our parent; negative ids do not exist

        Process parent;
        try
        {
            parent = Process.GetProcessById(pid);
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException)
        {
            return; // not running
        }

        using (parent)
        {
            try
            {
                parent.WaitForExit();
                return;
            }
            catch (Exception e)
            {
                Trace.WriteLine($"SimPedals watchdog: cannot wait on process {pid} ({e.Message}); polling instead.");
            }
        }
        while (IsRunning(pid)) Thread.Sleep(poll);
    }

    private static bool IsRunning(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            return !process.HasExited;
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException)
        {
            return false;
        }
        catch (Exception e) when (e is Win32Exception or NotSupportedException)
        {
            return true; // exists, but HasExited is not accessible
        }
    }

    private static bool TryAcquire(IVJoyOutput vjoy, uint deviceId, TimeSpan poll)
    {
        for (int attempt = 1; attempt <= AcquireAttempts; attempt++)
        {
            bool acquired = false;
            if (Try(() => acquired = vjoy.Acquire(deviceId)) && acquired) return true;
            if (attempt < AcquireAttempts) Thread.Sleep(poll);
        }
        return false;
    }

    private static bool Try(Action action)
    {
        try
        {
            action();
            return true;
        }
        catch (Exception e)
        {
            Trace.WriteLine($"SimPedals watchdog: vJoy call failed: {e.Message}");
            return false;
        }
    }
}
