using System.Collections.Frozen;
using SimPedals.Core.Model;
using SimPedals.Core.Processing;
using SimPedals.Core.Settings;

namespace SimPedals.Core.Engine;

/// <summary>
/// Feeds vJoy from HID samples using the last applied (saved) configuration.
/// The configuration is an immutable snapshot published with <see cref="Volatile.Write{T}(ref T, T)"/>.
/// Every vJoy call happens under one lock, and a sample looks its route up in the current snapshot under
/// that lock, so a safe-value write (disconnect, Apply, Shutdown) can never be overtaken by a live value
/// computed for an older configuration.
/// vJoy failures never stop the engine: each call is best effort, failures (exceptions, and writes the driver rejected
/// as <see cref="VJoyWriteRejectedException"/>) are reported via <see cref="Error"/>, and exceptions never escape into
/// the <see cref="IHidInput"/> event raisers.
/// If vJoy is not available the engine does nothing.
/// </summary>
public sealed class OutputEngine : IDisposable
{
    private readonly IHidInput _input;
    private readonly IVJoyOutput _vjoy;
    private readonly object _gate = new();
    private readonly HashSet<uint> _acquired = [];
    private readonly HashSet<string> _disconnected = new(StringComparer.Ordinal);
    private Snapshot _config = Snapshot.Empty;
    private IReadOnlyDictionary<VJoyTarget, double> _safeValues = FrozenDictionary<VJoyTarget, double>.Empty;
    private IReadOnlySet<uint> _unacquired = FrozenSet<uint>.Empty;
    private bool _shutdown;

    public OutputEngine(IHidInput input, IVJoyOutput vjoy)
    {
        _input = input ?? throw new ArgumentNullException(nameof(input));
        _vjoy = vjoy ?? throw new ArgumentNullException(nameof(vjoy));
        _input.Sample += OnSample;
        _input.DeviceDisconnected += OnDeviceDisconnected;
        _input.DeviceConnected += OnDeviceConnected;
    }

    /// <summary>
    /// Raised when a vJoy or input call failed; the engine has already carried on with the remaining work.
    /// Raised outside the engine's lock, possibly on a reader thread. Exceptions thrown by handlers are ignored.
    /// </summary>
    public event Action<Exception>? Error;

    /// <summary>
    /// Raised after an <see cref="Apply"/> that changed the configuration (not when it was ignored because vJoy is
    /// unavailable or after <see cref="Shutdown"/>). Raised outside the engine's lock on the calling thread, after any
    /// <see cref="Error"/> of that call; <see cref="CurrentSafeValues"/> already holds the new values.
    /// Exceptions thrown by handlers are ignored. Used to persist the safe values for the vJoy watchdog.
    /// </summary>
    public event Action? Applied;

    /// <summary>
    /// Safe value of every vJoy target that is currently fed (from the latest applied configuration; targets on
    /// devices that could not be acquired are left out). Empty before the first Apply and after <see cref="Release"/> or <see cref="Shutdown"/>.
    /// An immutable snapshot; safe to read from any thread.
    /// </summary>
    public IReadOnlyDictionary<VJoyTarget, double> CurrentSafeValues => Volatile.Read(ref _safeValues);

    /// <summary>
    /// vJoy devices the latest applied configuration needs but that could not be acquired (in use by another program,
    /// or not configured); their axes are not fed. Empty before the first Apply and after <see cref="Release"/> or
    /// <see cref="Shutdown"/>. An immutable snapshot; safe to read from any thread.
    /// </summary>
    public IReadOnlySet<uint> UnacquiredDevices => Volatile.Read(ref _unacquired);

    /// <summary>
    /// Makes <paramref name="profile"/> the configuration that games receive. Acquires every referenced vJoy
    /// device; targets that are no longer fed get their old safe value once and devices that are no longer
    /// referenced are relinquished. Every fed axis is then written from the latest raw value
    /// (or its safe value when the device is disconnected or has not reported yet). Ignored after <see cref="Shutdown"/>.
    /// </summary>
    public void Apply(GlobalSettings global, Profile profile)
    {
        ArgumentNullException.ThrowIfNull(global);
        ArgumentNullException.ThrowIfNull(profile);

        List<Exception>? errors = null;
        bool applied = false;
        lock (_gate)
        {
            bool available = false;
            Call(() => available = _vjoy.IsAvailable, ref errors);
            if (!_shutdown && available)
            {
                ApplyCore(Snapshot.Build(global, profile), ref errors);
                applied = true;
            }
        }
        RaiseErrors(errors);
        if (applied) RaiseApplied();
    }

    /// <summary>
    /// Sets every fed axis to its safe value and relinquishes all devices, but keeps running: nothing is fed until the
    /// next <see cref="Apply"/>, which acquires every device again. Used before vJoy devices are reconfigured
    /// (vJoyConfig recreates them). Failed calls are reported via <see cref="Error"/>. Ignored after <see cref="Shutdown"/>.
    /// </summary>
    public void Release()
    {
        List<Exception>? errors = null;
        lock (_gate)
        {
            if (!_shutdown) ReleaseCore(ref errors);
        }
        RaiseErrors(errors);
    }

    /// <summary>
    /// Sets every fed axis to its safe value and relinquishes all devices, continuing past failed calls.
    /// Idempotent; later samples and Apply calls are ignored.
    /// </summary>
    public void Shutdown()
    {
        List<Exception>? errors = null;
        lock (_gate)
        {
            if (_shutdown) return;
            ReleaseCore(ref errors);
            _shutdown = true; // set only after every axis and device was attempted
        }
        RaiseErrors(errors);
    }

    public void Dispose()
    {
        _input.Sample -= OnSample;
        _input.DeviceDisconnected -= OnDeviceDisconnected;
        _input.DeviceConnected -= OnDeviceConnected;
        Shutdown();
    }

    /// <summary>Safe value to every fed axis, relinquish every device (each attempted), then feed nothing. Caller holds the lock.</summary>
    private void ReleaseCore(ref List<Exception>? errors)
    {
        foreach (var route in _config.Routes.Values.DistinctBy(r => r.Target))
        {
            Write(route.Target, route.SafeValue, ref errors);
        }
        foreach (var deviceId in _acquired)
        {
            Call(() => _vjoy.Relinquish(deviceId), ref errors);
        }
        _acquired.Clear();
        Volatile.Write(ref _config, Snapshot.Empty);
        Volatile.Write(ref _safeValues, FrozenDictionary<VJoyTarget, double>.Empty);
        Volatile.Write(ref _unacquired, FrozenSet<uint>.Empty);
    }

    private void ApplyCore(Snapshot wanted, ref List<Exception>? errors)
    {
        var old = _config;

        foreach (var deviceId in wanted.DeviceIds)
        {
            if (_acquired.Contains(deviceId)) continue;
            bool acquired = false;
            Call(() => acquired = _vjoy.Acquire(deviceId), ref errors);
            if (acquired) _acquired.Add(deviceId);
        }

        Volatile.Write(ref _unacquired, wanted.DeviceIds.Where(id => !_acquired.Contains(id)).ToFrozenSet());
        var next = wanted.OnlyDevices(_acquired);
        Volatile.Write(ref _config, next);
        Volatile.Write(ref _safeValues, next.Routes.Values.DistinctBy(r => r.Target).ToFrozenDictionary(r => r.Target, r => r.SafeValue));

        var stillFed = next.Routes.Values.Select(r => r.Target).ToHashSet();
        foreach (var lost in old.Routes.Values.Where(r => !stillFed.Contains(r.Target)).DistinctBy(r => r.Target))
        {
            Write(lost.Target, lost.SafeValue, ref errors);
        }

        foreach (var deviceId in _acquired.Where(id => !wanted.DeviceIds.Contains(id)).ToList())
        {
            Call(() => _vjoy.Relinquish(deviceId), ref errors);
            _acquired.Remove(deviceId);
        }

        foreach (var ((deviceKey, axisKey), route) in next.Routes)
        {
            int? raw = null;
            if (!_disconnected.Contains(deviceKey)) Call(() => raw = _input.GetRaw(deviceKey, axisKey), ref errors);
            Write(route.Target, raw is { } value ? AxisTransform.Apply(value, route.Tuning) : route.SafeValue, ref errors);
        }
    }

    private void OnSample(AxisSample sample)
    {
        List<Exception>? errors = null;
        try
        {
            lock (_gate)
            {
                if (_shutdown || _disconnected.Contains(sample.DeviceKey)) return;
                var snapshot = Volatile.Read(ref _config);
                if (!snapshot.Routes.TryGetValue((sample.DeviceKey, sample.AxisKey), out var route)) return;
                Write(route.Target, AxisTransform.Apply(sample.Raw, route.Tuning), ref errors);
            }
        }
        catch (Exception e)
        {
            (errors ??= []).Add(e);
        }
        RaiseErrors(errors);
    }

    private void OnDeviceDisconnected(string deviceKey)
    {
        List<Exception>? errors = null;
        try
        {
            lock (_gate)
            {
                _disconnected.Add(deviceKey);
                if (!_shutdown)
                {
                    foreach (var ((device, _), route) in _config.Routes)
                    {
                        if (device == deviceKey) Write(route.Target, route.SafeValue, ref errors);
                    }
                }
            }
        }
        catch (Exception e)
        {
            (errors ??= []).Add(e);
        }
        RaiseErrors(errors);
    }

    private void OnDeviceConnected(DeviceInfo device)
    {
        try
        {
            lock (_gate) _disconnected.Remove(device.Key);
        }
        catch (Exception e)
        {
            Report(e);
        }
    }

    /// <summary>One vJoy write; a thrown exception or a rejected value (false) is collected as an error.</summary>
    private void Write(VJoyTarget target, double output, ref List<Exception>? errors)
    {
        bool accepted = true;
        Call(() => accepted = _vjoy.SetAxis(target, output), ref errors);
        if (!accepted) (errors ??= []).Add(new VJoyWriteRejectedException(target));
    }

    private static void Call(Action action, ref List<Exception>? errors)
    {
        try
        {
            action();
        }
        catch (Exception e)
        {
            (errors ??= []).Add(e);
        }
    }

    private void RaiseErrors(List<Exception>? errors)
    {
        if (errors is null) return;
        foreach (var error in errors) Report(error);
    }

    /// <summary>Raises <see cref="Error"/>; a failing handler does not stop the others or reach the caller.</summary>
    private void Report(Exception error)
    {
        if (Error is not { } handlers) return;
        foreach (var handler in handlers.GetInvocationList().Cast<Action<Exception>>())
        {
            try
            {
                handler(error);
            }
            catch (Exception)
            {
                // A faulty error handler must not break feeding or the event raiser.
            }
        }
    }

    /// <summary>Raises <see cref="Applied"/>; a failing handler does not stop the others or reach the caller.</summary>
    private void RaiseApplied()
    {
        if (Applied is not { } handlers) return;
        foreach (var handler in handlers.GetInvocationList().Cast<Action>())
        {
            try
            {
                handler();
            }
            catch (Exception)
            {
                // Persisting safe values is best effort; it must not break Apply.
            }
        }
    }

    private sealed record Route(VJoyTarget Target, AxisTuning Tuning, double SafeValue);

    /// <summary>Immutable routing table: (device key, axis key) → vJoy target and saved tuning.</summary>
    private sealed class Snapshot
    {
        public static readonly Snapshot Empty = new(new Dictionary<(string, string), Route>());

        private Snapshot(Dictionary<(string Device, string Axis), Route> routes)
        {
            Routes = routes;
            DeviceIds = routes.Values.Select(r => r.Target.DeviceId).ToHashSet();
        }

        public IReadOnlyDictionary<(string Device, string Axis), Route> Routes { get; }

        public IReadOnlySet<uint> DeviceIds { get; }

        /// <summary>Axes with a target whose device is used in games and that are not hidden.</summary>
        public static Snapshot Build(GlobalSettings global, Profile profile)
        {
            var routes = new Dictionary<(string, string), Route>();
            foreach (var (key, entry) in profile.Axes)
            {
                if (entry.Target is not { } target) continue;
                int split = key.LastIndexOf('|');
                if (split < 0) continue;
                var deviceKey = key[..split];
                var axisKey = key[(split + 1)..];
                if (!global.Devices.TryGetValue(deviceKey, out var device) || !device.UseInGames) continue;
                if (device.Axes.TryGetValue(axisKey, out var axis) && axis.Hidden) continue;

                routes[(deviceKey, axisKey)] = new Route(target, entry.Tuning, entry.Tuning.Curve.Evaluate(0));
            }
            return new Snapshot(routes);
        }

        public Snapshot OnlyDevices(IReadOnlySet<uint> deviceIds) =>
            new(Routes.Where(r => deviceIds.Contains(r.Value.Target.DeviceId)).ToDictionary(r => r.Key, r => r.Value));
    }
}
