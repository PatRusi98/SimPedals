using System.ComponentModel;
using System.Diagnostics;

namespace SimPedals.Windows;

/// <summary>Whether a process id belongs to a running process.</summary>
internal static class ProcessLiveness
{
    /// <summary>
    /// False for ids ≤ 0 (0 is the System Idle Process) and ids that are not running. True when the process exists but
    /// its state cannot be queried (access denied): callers treat "unknown" as alive, which is the cautious choice.
    /// </summary>
    public static bool IsRunning(int pid)
    {
        if (pid <= 0) return false;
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
            return true;
        }
    }
}
