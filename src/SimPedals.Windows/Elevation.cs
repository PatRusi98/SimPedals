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
    public static Task<int?> RunElevatedAsync(string exe, string args) =>
        RunElevatedAsync(exe, args, Process.Start, ProcessWindowStyle.Hidden);

    /// <summary>Same as <see cref="RunElevatedAsync(string, string)"/> but with an explicit window style (e.g. Normal for installer wizards).</summary>
    public static Task<int?> RunElevatedAsync(string exe, string args, ProcessWindowStyle windowStyle) =>
        RunElevatedAsync(exe, args, Process.Start, windowStyle);

    internal static async Task<int?> RunElevatedAsync(string exe, string args, Func<ProcessStartInfo, Process?> start,
        ProcessWindowStyle windowStyle = ProcessWindowStyle.Hidden)
    {
        ArgumentException.ThrowIfNullOrEmpty(exe);
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(start);

        var info = CreateStartInfo(exe, args, windowStyle);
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

    internal static ProcessStartInfo CreateStartInfo(
        string exe, string args, ProcessWindowStyle windowStyle = ProcessWindowStyle.Hidden) => new(exe, args)
    {
        UseShellExecute = true, // required for the "runas" verb
        Verb = "runas",
        WindowStyle = windowStyle,
    };
}
