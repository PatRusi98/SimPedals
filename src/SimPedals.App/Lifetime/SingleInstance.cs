using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace SimPedals.App.Lifetime;

/// <summary>
/// One SimPedals per exe folder (portable copies in different folders are independent): a named mutex
/// <c>Local\SimPedals-&lt;hash of the exe directory&gt;</c>. A second start signals the first one to show its window
/// and exits. The watchdog mode does not take part.
/// </summary>
public sealed class SingleInstance : IDisposable
{
    private const int AsfwAny = -1;

    private readonly Mutex _mutex;
    private readonly EventWaitHandle _activate;
    private RegisteredWaitHandle? _registration;

    public SingleInstance(string exeDirectory)
    {
        var name = MutexName(exeDirectory);
        _mutex = new Mutex(initiallyOwned: false, name, out bool createdNew);
        IsFirstInstance = createdNew;
        _activate = new EventWaitHandle(false, EventResetMode.AutoReset, name + "-activate");
    }

    /// <summary>No other SimPedals from the same folder was running.</summary>
    public bool IsFirstInstance { get; }

    /// <summary><c>Local\SimPedals-</c> plus 16 hex digits of the SHA-256 of the normalized (case-insensitive) directory.</summary>
    public static string MutexName(string exeDirectory)
    {
        ArgumentException.ThrowIfNullOrEmpty(exeDirectory);
        var normalized = Path.GetFullPath(exeDirectory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).ToUpperInvariant();
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(normalized));
        return @"Local\SimPedals-" + Convert.ToHexString(hash, 0, 8);
    }

    /// <summary>First instance: runs <paramref name="onActivate"/> (on a thread-pool thread) whenever a second start signals.</summary>
    public void ListenForActivation(Action onActivate)
    {
        ArgumentNullException.ThrowIfNull(onActivate);
        _registration?.Unregister(null);
        _registration = ThreadPool.RegisterWaitForSingleObject(_activate, (_, _) => onActivate(), null, Timeout.Infinite, executeOnlyOnce: false);
    }

    /// <summary>Second instance: asks the first one to show its window (and lets it take the foreground).</summary>
    public void ActivateFirstInstance()
    {
        AllowSetForegroundWindow(AsfwAny);
        _activate.Set();
    }

    public void Dispose()
    {
        _registration?.Unregister(null);
        _activate.Dispose();
        _mutex.Dispose();
    }

    // DllImport rather than LibraryImport: the generated LibraryImport stub would need AllowUnsafeBlocks here.
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AllowSetForegroundWindow(int processId);
}
