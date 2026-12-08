using System.Diagnostics;
using SimPedals.Core.Engine;
using SimPedals.Core.Model;

namespace SimPedals.Windows.Hid;

/// <summary>Device paths to disconnect and to connect in one hot-plug step.</summary>
internal sealed record HotplugPlan(IReadOnlyList<string> Disconnect, IReadOnlyList<string> Connect);

/// <summary>What consumers see of a device; a change means it is reported as disconnected and connected again.</summary>
internal readonly record struct HotplugIdentity(string Key, string InstanceId, string ProductName);

/// <summary>
/// <see cref="IHidInput"/> over hid.dll: HID game controllers (see <see cref="HidUsages"/>) with one reader thread
/// per device and hot-plug detection by re-enumerating every poll interval (and immediately when a read fails).
/// </summary>
/// <remarks>
/// <para><see cref="Start"/> enumerates synchronously: when it returns, the devices found are in <see cref="Devices"/>
/// and <see cref="DeviceConnected"/> has been raised for each of them (on the calling thread). Later connect and
/// disconnect events come from the hot-plug thread, samples from the reader threads. No lock is held while raising
/// events; <see cref="Devices"/> and <see cref="GetRaw"/> take no lock at all. Exceptions thrown by event handlers
/// are traced and swallowed so that they cannot stop reading.</para>
/// <para>A device that cannot be opened for reading (e.g. opened exclusively by another program, or hidden by
/// HidHide) is left out of <see cref="Devices"/> and retried on every poll; this is traced once.</para>
/// <para>Device keys come from <see cref="DeviceIdentity.AssignKeys"/> over all present controllers on every poll;
/// a device whose key (or instance id or product name) changes is reported as disconnected and connected again.
/// Descriptions with fallback values (no product string, no location, instance id not readable) are not cached but
/// re-read on every poll, so a corrected description replaces them. vJoy's own devices are never listed.</para>
/// <para><b>Threading for subscribers:</b> event handlers run on the reader and hot-plug threads, and
/// <see cref="Dispose"/> joins those threads. A handler must therefore never block waiting for the UI thread (in WPF
/// use <c>Dispatcher.BeginInvoke</c>, never <c>Dispatcher.Invoke</c>): if the UI thread is in <see cref="Dispose"/> at
/// that moment, both wait for each other forever.</para>
/// </remarks>
public sealed class HidInput : IHidInput
{
    private readonly TimeSpan _pollInterval;
    private readonly object _gate = new();
    private readonly ManualResetEvent _stop = new(false);
    private readonly AutoResetEvent _wake = new(false);

    // Guarded by _gate.
    private readonly Dictionary<string, HidAxisReader> _readersByPath = new(StringComparer.OrdinalIgnoreCase);
    private Thread? _monitor;
    private bool _started;
    private volatile bool _disposed;

    // Used only by the thread that polls (Start, then the hot-plug thread).
    private readonly Dictionary<string, HidDeviceDescriptor?> _descriptors = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, long> _failedAt = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _reportedUnavailable = new(StringComparer.OrdinalIgnoreCase);

    private volatile State _state = State.Empty;

    public HidInput(TimeSpan hotplugPollInterval)
    {
        if (hotplugPollInterval <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(hotplugPollInterval));
        _pollInterval = hotplugPollInterval;
    }

    public IReadOnlyList<DeviceInfo> Devices => _state.Devices;

    public event Action<DeviceInfo>? DeviceConnected;

    public event Action<string>? DeviceDisconnected;

    public event Action<AxisSample>? Sample;

    public int? GetRaw(string deviceKey, string axisKey) =>
        _state.ByKey.TryGetValue(deviceKey, out var reader) ? reader.GetRaw(axisKey) : null;

    /// <summary>The HID device path of a connected device (for <see cref="DeviceReport"/>), or null.</summary>
    public string? GetDevicePath(string deviceKey) =>
        _state.ByKey.TryGetValue(deviceKey, out var reader) ? reader.Path : null;

    public void Start()
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_started) return;
            _started = true;
        }

        try
        {
            Poll(full: true);
        }
        catch (Exception ex)
        {
            Trace.TraceError($"SimPedals HID: initial enumeration failed: {ex}"); // the hot-plug thread retries
        }

        lock (_gate)
        {
            if (_disposed) return;
            _monitor = new Thread(MonitorLoop) { IsBackground = true, Name = "SimPedals HID hot-plug" };
            _monitor.Start();
        }
    }

    /// <summary>Stops polling and all readers and waits for their threads. Raises no events. Idempotent.</summary>
    public void Dispose()
    {
        Thread? monitor;
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            monitor = _monitor;
        }

        _stop.Set();
        if (monitor is not null && monitor != Thread.CurrentThread) monitor.Join();

        List<HidAxisReader> readers;
        lock (_gate)
        {
            readers = [.. _readersByPath.Values];
            _readersByPath.Clear();
            _state = State.Empty;
        }
        foreach (var reader in readers) reader.Stop();

        if (monitor != Thread.CurrentThread)
        {
            _stop.Dispose();
            _wake.Dispose();
        }
        // Otherwise the hot-plug thread is unwinding through this call and still waits on _stop once more.
    }

    /// <summary>
    /// Decides which readers to stop and which devices to open. A reader is stopped when it failed, its device is no
    /// longer present, or the device's identity (key, instance id, product name) changed. A present device without a (remaining) reader is opened unless
    /// its path is deferred (its reader failed less than a poll interval ago).
    /// </summary>
    internal static HotplugPlan PlanHotplug(IReadOnlyDictionary<string, HotplugIdentity> activeByPath, IReadOnlySet<string> failedPaths,
        IReadOnlyList<(string Path, HotplugIdentity Identity)> present, IReadOnlySet<string> deferredPaths)
    {
        var presentByPath = present.ToDictionary(p => p.Path, p => p.Identity, StringComparer.OrdinalIgnoreCase);
        var disconnect = activeByPath
            .Where(a => failedPaths.Contains(a.Key) || !presentByPath.TryGetValue(a.Key, out var identity) || identity != a.Value)
            .Select(a => a.Key)
            .ToList();
        var remaining = activeByPath.Keys.Except(disconnect, StringComparer.OrdinalIgnoreCase).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var connect = present
            .Where(p => !remaining.Contains(p.Path) && !deferredPaths.Contains(p.Path))
            .Select(p => p.Path)
            .ToList();
        return new HotplugPlan(disconnect, connect);
    }

    private void MonitorLoop()
    {
        WaitHandle[] handles = [_stop, _wake];
        long nextPoll = Environment.TickCount64 + (long)_pollInterval.TotalMilliseconds;
        while (true)
        {
            long timeout = Math.Max(0, nextPoll - Environment.TickCount64);
            int signalled = WaitHandle.WaitAny(handles, TimeSpan.FromMilliseconds(timeout));
            if (signalled == 0 || _disposed) return;

            bool full = signalled == WaitHandle.WaitTimeout;
            try
            {
                Poll(full);
            }
            catch (Exception ex)
            {
                Trace.TraceError($"SimPedals HID: hot-plug poll failed: {ex}");
            }
            if (full) nextPoll = Environment.TickCount64 + (long)_pollInterval.TotalMilliseconds;
        }
    }

    /// <summary>
    /// Full poll: re-enumerate, re-key and apply the difference. Otherwise only remove readers that failed
    /// (they are reopened by a later full poll if the device is still present).
    /// </summary>
    private void Poll(bool full)
    {
        Dictionary<string, HotplugIdentity> active;
        HashSet<string> failed;
        lock (_gate)
        {
            if (_disposed) return;
            active = _readersByPath.ToDictionary(r => r.Key, r => IdentityOf(r.Value.Info), StringComparer.OrdinalIgnoreCase);
            failed = _readersByPath.Where(r => r.Value.Failed).Select(r => r.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        }

        if (!full)
        {
            var failedOnly = PlanHotplug(active, failed, [.. active.Select(a => (a.Key, a.Value))], failed);
            foreach (var path in failedOnly.Disconnect) Disconnect(path);
            return;
        }

        var present = DescribePresentDevices();
        var keys = DeviceIdentity.AssignKeys([.. present.Select(d => d.RawId)]);
        var presentByPath = present.Select((d, i) => (Descriptor: d, Key: keys[i]))
            .ToDictionary(p => p.Descriptor.Path, StringComparer.OrdinalIgnoreCase);
        var plan = PlanHotplug(active, failed,
            [.. present.Select((d, i) => (d.Path, new HotplugIdentity(keys[i], d.InstanceId, d.ProductName)))], DeferredPaths(failed));

        foreach (var path in plan.Disconnect) Disconnect(path);
        foreach (var path in plan.Connect)
        {
            if (_disposed) return;
            var (descriptor, key) = presentByPath[path];
            Connect(descriptor, key);
        }
    }

    /// <summary>Present controllers in a stable order (by path), describing only paths not seen before.</summary>
    private List<HidDeviceDescriptor> DescribePresentDevices()
    {
        var interfaces = HidDeviceEnumerator.GetInterfaces();
        var paths = interfaces.Select(i => i.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var gone in _descriptors.Keys.Where(p => !paths.Contains(p)).ToList())
        {
            _descriptors.Remove(gone);
            _reportedUnavailable.Remove(gone);
        }

        var present = new List<HidDeviceDescriptor>();
        foreach (var iface in interfaces)
        {
            if (!_descriptors.TryGetValue(iface.Path, out var descriptor))
            {
                descriptor = HidDeviceEnumerator.TryDescribe(iface, out bool queried);
                if (ShouldCache(queried, descriptor)) _descriptors[iface.Path] = descriptor;
            }
            if (descriptor is not null) present.Add(descriptor);
        }
        return [.. present.OrderBy(d => d.Path, StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>
    /// Whether a description is final: not when the device could not be queried, and not when it contains fallback
    /// values (a wrong instance id would later be handed to HidHide). Those are described again on the next poll.
    /// A definite "not a game controller" (null after a successful query) is cached.
    /// </summary>
    internal static bool ShouldCache(bool queried, HidDeviceDescriptor? descriptor) =>
        queried && (descriptor is null || descriptor.IsComplete);

    private static HotplugIdentity IdentityOf(DeviceInfo device) => new(device.Key, device.InstanceId, device.ProductName);

    /// <summary>Paths whose reader failed less than one poll interval ago (being failed now included).</summary>
    private HashSet<string> DeferredPaths(IEnumerable<string> failedNow)
    {
        long now = Environment.TickCount64;
        foreach (var path in failedNow) _failedAt.TryAdd(path, now);
        foreach (var expired in _failedAt.Where(f => now - f.Value >= (long)_pollInterval.TotalMilliseconds).Select(f => f.Key).ToList())
        {
            _failedAt.Remove(expired);
        }
        return _failedAt.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    private void Connect(HidDeviceDescriptor descriptor, string key)
    {
        var reader = HidAxisReader.TryOpen(descriptor, key, RaiseSample, OnReaderFailed, out int error);
        if (reader is null)
        {
            if (_reportedUnavailable.Add(descriptor.Path))
            {
                Trace.TraceWarning($"SimPedals HID: cannot open {descriptor.ProductName} ({descriptor.InstanceId}) for reading " +
                    $"(error {error}); it is skipped until it can be opened.");
            }
            return;
        }
        _reportedUnavailable.Remove(descriptor.Path);

        lock (_gate)
        {
            if (_disposed)
            {
                reader.Dispose();
                return;
            }
            _readersByPath[descriptor.Path] = reader;
            PublishState();
        }

        Raise(DeviceConnected, reader.Info);
        reader.Start();
    }

    private void Disconnect(string path)
    {
        HidAxisReader? reader;
        lock (_gate)
        {
            if (!_readersByPath.Remove(path, out reader)) return;
            PublishState();
        }

        reader.Stop();
        if (reader.Failed)
        {
            _failedAt.TryAdd(path, Environment.TickCount64);
            _descriptors.Remove(path); // describe again when it reappears
        }
        Raise(DeviceDisconnected, reader.Key);
    }

    /// <summary>Must be called under <see cref="_gate"/>.</summary>
    private void PublishState()
    {
        var readers = _readersByPath.Values.OrderBy(r => r.Key, StringComparer.Ordinal).ToList();
        _state = new State([.. readers.Select(r => r.Info)], readers.ToDictionary(r => r.Key, StringComparer.Ordinal));
    }

    private void OnReaderFailed(HidAxisReader reader)
    {
        if (_disposed) return;
        try
        {
            _wake.Set();
        }
        catch (ObjectDisposedException)
        {
            // Disposed concurrently; nothing to clean up any more.
        }
    }

    private void RaiseSample(AxisSample sample) => Raise(Sample, sample);

    private static void Raise<T>(Action<T>? handler, T argument)
    {
        if (handler is null) return;
        try
        {
            handler(argument);
        }
        catch (Exception ex)
        {
            Trace.TraceError($"SimPedals HID: event handler threw: {ex}");
        }
    }

    private sealed record State(IReadOnlyList<DeviceInfo> Devices, IReadOnlyDictionary<string, HidAxisReader> ByKey)
    {
        public static readonly State Empty = new([], new Dictionary<string, HidAxisReader>());
    }
}
