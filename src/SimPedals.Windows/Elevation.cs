using System.ComponentModel;
using System.Diagnostics;

namespace SimPedals.Windows;

/// <summary>Runs a program with administrator rights (UAC prompt).</summary>
public static class Elevation
{
    private const int ErrorCancelled = 1223; // ERROR_CANCELLED: the user declined the UAC prompt

    /// <summary>
    /// Starts <paramref name="exe"/> elevated, waits for it and returns its exit code; null if the user declined the
    /// UAC prompt. Other start failures (e.g. file not found) throw <see cref="Win32Exception"/>. The start (which
    /// blocks while the UAC prompt is shown) runs on the thread pool, so the calling (UI) thread is never blocked.
    /// </summary>
    public static Task<int?> RunElevatedAsync(string exe, string args) => RunElevatedAsync(exe, args, Process.Start);

    internal static async Task<int?> RunElevatedAsync(string exe, string args, Func<ProcessStartInfo, Process?> start)
    {
        ArgumentException.ThrowIfNullOrEmpty(exe);
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(start);

        var info = CreateStartInfo(exe, args);
        Process? process;
        try
        {
            process = await Task.Run(() => start(info)).ConfigureAwait(false);
        }
        catch (Win32Exception e) when (e.NativeErrorCode == ErrorCancelled)
        {
            return null;
        }
        if (process is null) throw new InvalidOperationException($"{exe} did not start a new process.");

        using (process)
        {
            await process.WaitForExitAsync().ConfigureAwait(false);
            return process.ExitCode;
        }
    }

    internal static ProcessStartInfo CreateStartInfo(string exe, string args) => new(exe, args)
    {
        UseShellExecute = true, // required for the "runas" verb
        Verb = "runas",
        WindowStyle = ProcessWindowStyle.Hidden,
    };
}
