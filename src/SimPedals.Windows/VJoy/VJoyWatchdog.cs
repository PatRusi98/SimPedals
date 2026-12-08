using System.Diagnostics;
using SimPedals.Core.Engine;
using SimPedals.Core.Model;

namespace SimPedals.Windows.VJoy;

/// <summary>
/// Guards against a stuck vJoy output when SimPedals is killed (Task Manager, crash without the unhandled-exception
/// handler): a second process waits for the app to exit and, unless the app recorded a clean shutdown, writes the
/// last saved safe values to vJoy.
/// </summary>
/// <remarks>
/// <para>Intended wiring (App, Task 11), all with the app's own process id: the app calls <see cref="SafeStateFile.Reset"/> at start, persists
/// <c>OutputEngine.CurrentSafeValues</c> on every <c>OutputEngine.Applied</c> with <see cref="SafeStateFile.Write"/>,
/// calls <see cref="SafeStateFile.MarkCleanShutdown"/> after <c>OutputEngine.Shutdown()</c>, and starts the watchdog
/// process with its pid and the settings folder it writes to (via a launcher that exits at once, so the watchdog is
/// not in the app's process tree); that process runs
/// <c>VJoyWatchdog.Run(pid, settingsDirectory, VJoyOutput.TryCreate(out _) ?? unavailable-output)</c> and exits
/// with the returned code. The watchdog does not touch vJoy until the parent has exited.</para>
/// <para>Limitation: a user can still end the watchdog process itself.</para>
/// <para>Verified with vJoy 2.2.2.0 (2026-12-08): after the app was hard-killed, the watchdog acquired the device and
/// wrote the safe values at once. What vJoy itself does with a killed feeder's values was not isolated; acquiring
/// is still retried for a while in case the driver releases the device late.</para>
/// </remarks>
public static class VJoyWatchdog
{
    /// <summary>The safe values were written to every device.</summary>
    public const int ExitWritten = 0;

    /// <summary>Clean shutdown, or no safe values stored: nothing to do.</summary>
    public const int ExitNothingToDo = 1;

    /// <summary>vJoy is unavailable, or a device could not be acquired (takes precedence over <see cref="ExitWritesRejected"/>).</summary>
    public const int ExitVJoyUnavailable = 2;

    /// <summary>
    /// Every device was acquired, but the driver rejected (or the output failed) at least one write; the other values
    /// were still written and every device relinquished. A write counts as rejected when
    /// <see cref="IVJoyOutput.SetAxis"/> returns false or throws.
    /// </summary>
    public const int ExitWritesRejected = 3;

    /// <summary>How often acquiring a device is tried (a killed owner may take a moment to be released).</summary>
    internal const int AcquireAttempts = 10;

    private static readonly TimeSpan DefaultPollInterval = TimeSpan.FromMilliseconds(200);

    /// <summary>
    /// Waits until process <paramref name="parentPid"/> has exited (an id that is not running counts as exited),
    /// then, unless the parent marked a clean shutdown, restores the safe values the parent stored with
    /// <see cref="SafeStateFile"/> (its own pid's files) in <paramref name="settingsDirectory"/>: for each vJoy device
    /// involved acquire, write its targets' safe values, relinquish. An id ≤ 0 has no files: nothing to do. Never throws.
    /// </summary>
    /// <param name="pollInterval">Delay between acquire attempts, and between checks if the parent cannot be waited on directly. Default 200 ms.</param>
    /// <returns><see cref="ExitWritten"/>, <see cref="ExitNothingToDo"/>, <see cref="ExitVJoyUnavailable"/> or <see cref="ExitWritesRejected"/>.</returns>
    public static int Run(int parentPid, string settingsDirectory, IVJoyOutput vjoy, TimeSpan? pollInterval = null)
    {
        var poll = pollInterval is { } p && p > TimeSpan.Zero ? p : DefaultPollInterval;
        try
        {
            WaitForExit(parentPid, poll);

            if (SafeStateFile.WasCleanShutdown(settingsDirectory, parentPid)) return ExitNothingToDo;
            var safeValues = SafeStateFile.Read(settingsDirectory, parentPid);
            if (safeValues.Count == 0) return ExitNothingToDo;
            if (!vjoy.IsAvailable) return ExitVJoyUnavailable;

            bool allAcquired = true, allAccepted = true;
            foreach (var device in safeValues.GroupBy(v => v.Key.DeviceId).OrderBy(g => g.Key))
            {
                if (!TryAcquire(vjoy, device.Key, poll))
                {
                    allAcquired = false;
                    continue;
                }
                foreach (var (target, value) in device.OrderBy(v => v.Key.Axis))
                {
                    if (!Write(vjoy, target, value))
                    {
                        allAccepted = false;
                        Trace.WriteLine($"SimPedals watchdog: safe value {value} for {target} was not written.");
                    }
                }
                Try(() => vjoy.Relinquish(device.Key));
            }
            return !allAcquired ? ExitVJoyUnavailable : allAccepted ? ExitWritten : ExitWritesRejected;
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
        while (ProcessLiveness.IsRunning(pid)) Thread.Sleep(poll);
    }

    /// <summary>Writes one value; false if the driver rejected it or the call threw.</summary>
    private static bool Write(IVJoyOutput vjoy, VJoyTarget target, double value)
    {
        bool accepted = false;
        return Try(() => accepted = vjoy.SetAxis(target, value)) && accepted;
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
