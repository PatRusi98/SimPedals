using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;
using SimPedals.Core.Model;

namespace SimPedals.Windows.VJoy;

/// <summary>
/// Runtime state of one SimPedals process, shared with its <see cref="VJoyWatchdog"/>: the safe value of every fed
/// vJoy target (<c>&lt;settings&gt;\runtime\safe-values.&lt;pid&gt;.json</c>) and a marker written after a clean
/// shutdown (<c>&lt;settings&gt;\runtime\clean-shutdown.&lt;pid&gt;</c>). Keying the files by the app's process id
/// means two instances (or a new instance and the previous one's watchdog) never read each other's state.
/// </summary>
/// <remarks>
/// <para>Intended wiring (App, Task 11), with <c>pid = Environment.ProcessId</c>: at start <see cref="Reset"/>;
/// subscribe <c>OutputEngine.Applied</c> → <c>Write(engine.CurrentSafeValues)</c>; on exit <c>engine.Shutdown()</c>
/// then <see cref="MarkCleanShutdown"/>; start <c>SimPedals.exe --watchdog &lt;pid&gt;</c>, which runs
/// <see cref="VJoyWatchdog.Run"/> for that pid.</para>
/// <para>Writing is best effort: no member throws (except the constructor on invalid arguments), failures return
/// false and are traced. Writes are atomic (temporary file, then replace), so the watchdog never reads a
/// half-written file.</para>
/// </remarks>
public sealed partial class SafeStateFile
{
    private const int FormatVersion = 1;

    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    private readonly object _gate = new();
    private readonly int _processId;
    private readonly Func<int, bool> _isProcessRunning;

    /// <param name="settingsDirectory">The app's settings directory.</param>
    /// <param name="processId">Id of the SimPedals process whose state this is (the watchdog's parent).</param>
    public SafeStateFile(string settingsDirectory, int processId)
        : this(settingsDirectory, processId, ProcessLiveness.IsRunning)
    {
    }

    internal SafeStateFile(string settingsDirectory, int processId, Func<int, bool> isProcessRunning)
    {
        ArgumentException.ThrowIfNullOrEmpty(settingsDirectory);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(processId);
        _processId = processId;
        _isProcessRunning = isProcessRunning ?? throw new ArgumentNullException(nameof(isProcessRunning));
        RuntimeDirectory = Path.Combine(settingsDirectory, "runtime");
        SafeValuesPath = Path.Combine(RuntimeDirectory, $"safe-values.{processId}.json");
        CleanShutdownMarkerPath = Path.Combine(RuntimeDirectory, $"clean-shutdown.{processId}");
    }

    public string RuntimeDirectory { get; }

    public string SafeValuesPath { get; }

    public string CleanShutdownMarkerPath { get; }

    /// <summary>Replaces the stored safe values; false if they could not be written.</summary>
    public bool Write(IReadOnlyDictionary<VJoyTarget, double> safeValues)
    {
        ArgumentNullException.ThrowIfNull(safeValues);
        var document = new Document(FormatVersion, [.. safeValues.Select(v => new Entry(v.Key.DeviceId, v.Key.Axis.ToString(), v.Value))]);
        return BestEffort("write the safe values", () =>
        {
            lock (_gate)
            {
                Directory.CreateDirectory(RuntimeDirectory);
                var tmp = SafeValuesPath + ".tmp";
                File.WriteAllText(tmp, JsonSerializer.Serialize(document, Options));
                File.Move(tmp, SafeValuesPath, overwrite: true);
            }
        });
    }

    /// <summary>Records that the app shut down cleanly (after <c>OutputEngine.Shutdown</c>), so the watchdog does nothing.</summary>
    public bool MarkCleanShutdown() => BestEffort("write the clean-shutdown marker", () =>
    {
        Directory.CreateDirectory(RuntimeDirectory);
        File.WriteAllText(CleanShutdownMarkerPath, DateTime.UtcNow.ToString("O"));
    });

    /// <summary>
    /// At app start: deletes this process's files and the runtime files of processes that are no longer running
    /// (left behind by earlier runs). Files of running processes and unrelated files are kept. False if any file
    /// could not be deleted.
    /// </summary>
    public bool Reset() => BestEffort("reset the runtime state", () =>
    {
        lock (_gate)
        {
            if (!Directory.Exists(RuntimeDirectory)) return;
            List<Exception>? failures = null;
            foreach (var path in Directory.EnumerateFiles(RuntimeDirectory))
            {
                var match = RuntimeFileName().Match(Path.GetFileName(path));
                if (!match.Success || !int.TryParse(match.Groups["pid"].ValueSpan, out int pid)) continue;
                if (pid != _processId && _isProcessRunning(pid)) continue;
                try
                {
                    File.Delete(path);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    (failures ??= []).Add(e);
                }
            }
            if (failures is not null) throw new IOException($"{failures.Count} runtime file(s) could not be deleted.", failures[0]);
        }
    });

    /// <summary>The clean-shutdown marker of process <paramref name="processId"/> exists (false for an invalid id).</summary>
    public static bool WasCleanShutdown(string settingsDirectory, int processId)
    {
        try
        {
            return File.Exists(new SafeStateFile(settingsDirectory, processId).CleanShutdownMarkerPath);
        }
        catch (Exception e) when (e is ArgumentException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return false;
        }
    }

    /// <summary>
    /// The safe values stored by process <paramref name="processId"/>; empty if the file is missing, unreadable or
    /// corrupt, or the id is invalid. Entries with an invalid device id (not 1..16), unknown axis or missing value are skipped.
    /// </summary>
    public static IReadOnlyDictionary<VJoyTarget, double> Read(string settingsDirectory, int processId)
    {
        var values = new Dictionary<VJoyTarget, double>();
        try
        {
            var json = File.ReadAllText(new SafeStateFile(settingsDirectory, processId).SafeValuesPath);
            var document = JsonSerializer.Deserialize<Document>(json, Options);
            foreach (var entry in document?.Values ?? [])
            {
                if (entry is not { DeviceId: >= 1 and <= VJoyConfigurator.MaxDeviceId, Value: { } value } || !double.IsFinite(value)) continue;
                if (!Enum.TryParse<VJoyAxis>(entry.Axis, out var axis) || !Enum.IsDefined(axis) || char.IsDigit(entry.Axis![0])) continue;
                values[new VJoyTarget(entry.DeviceId, axis)] = value;
            }
            return values;
        }
        catch (FileNotFoundException) { return values; }
        catch (DirectoryNotFoundException) { return values; }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            Trace.WriteLine($"SimPedals: ignoring unreadable safe values: {e.Message}");
            return new Dictionary<VJoyTarget, double>();
        }
    }

    private static bool BestEffort(string what, Action action)
    {
        try
        {
            action();
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            Trace.WriteLine($"SimPedals: could not {what}: {e.Message}");
            return false;
        }
    }

    /// <summary>safe-values.&lt;pid&gt;.json (also a leftover .tmp) or clean-shutdown.&lt;pid&gt;.</summary>
    [GeneratedRegex(@"^(?:safe-values\.(?<pid>\d+)\.json(?:\.tmp)?|clean-shutdown\.(?<pid>\d+))$", RegexOptions.CultureInvariant)]
    private static partial Regex RuntimeFileName();

    private sealed record Document(int Version, List<Entry?>? Values);

    private sealed record Entry(uint DeviceId, string? Axis, double? Value);
}
