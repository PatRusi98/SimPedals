using System.Diagnostics;
using System.Text.Json;
using SimPedals.Core.Model;

namespace SimPedals.Windows.VJoy;

/// <summary>
/// Runtime state shared with <see cref="VJoyWatchdog"/>: the safe value of every fed vJoy target
/// (<c>&lt;settings&gt;\runtime\safe-values.json</c>) and a marker written after a clean shutdown
/// (<c>&lt;settings&gt;\runtime\clean-shutdown</c>).
/// </summary>
/// <remarks>
/// <para>Intended wiring (App, Task 11): at start <see cref="Reset"/>; subscribe <c>OutputEngine.Applied</c> →
/// <c>Write(engine.CurrentSafeValues)</c>; on exit <c>engine.Shutdown()</c> then <see cref="MarkCleanShutdown"/>;
/// start <c>SimPedals.exe --watchdog &lt;pid&gt;</c>, which runs <see cref="VJoyWatchdog.Run"/>.</para>
/// <para>Writing is best effort: no member throws, failures return false and are traced. Writes are atomic
/// (temporary file, then replace), so the watchdog never reads a half-written file.</para>
/// </remarks>
public sealed class SafeStateFile
{
    private const int FormatVersion = 1;

    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    private readonly object _gate = new();

    public SafeStateFile(string settingsDirectory)
    {
        ArgumentException.ThrowIfNullOrEmpty(settingsDirectory);
        RuntimeDirectory = Path.Combine(settingsDirectory, "runtime");
        SafeValuesPath = Path.Combine(RuntimeDirectory, "safe-values.json");
        CleanShutdownMarkerPath = Path.Combine(RuntimeDirectory, "clean-shutdown");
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

    /// <summary>At app start: removes the clean-shutdown marker and the safe values of the previous run.</summary>
    public bool Reset() => BestEffort("reset the runtime state", () =>
    {
        lock (_gate)
        {
            if (!Directory.Exists(RuntimeDirectory)) return;
            File.Delete(CleanShutdownMarkerPath);
            File.Delete(SafeValuesPath);
        }
    });

    /// <summary>The clean-shutdown marker exists.</summary>
    public static bool WasCleanShutdown(string settingsDirectory)
    {
        try
        {
            return File.Exists(new SafeStateFile(settingsDirectory).CleanShutdownMarkerPath);
        }
        catch (Exception e) when (e is ArgumentException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return false;
        }
    }

    /// <summary>
    /// The stored safe values; empty if the file is missing, unreadable or corrupt. Entries with an invalid device id
    /// (not 1..16), unknown axis or missing value are skipped.
    /// </summary>
    public static IReadOnlyDictionary<VJoyTarget, double> Read(string settingsDirectory)
    {
        var values = new Dictionary<VJoyTarget, double>();
        try
        {
            var json = File.ReadAllText(new SafeStateFile(settingsDirectory).SafeValuesPath);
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

    private sealed record Document(int Version, List<Entry?>? Values);

    private sealed record Entry(uint DeviceId, string? Axis, double? Value);
}
