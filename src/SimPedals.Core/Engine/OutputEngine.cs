using SimPedals.Core.Model;
using SimPedals.Core.Processing;
using SimPedals.Core.Settings;

namespace SimPedals.Core.Engine;

/// <summary>
/// Feeds vJoy from HID samples using the last applied (saved) configuration.
/// The configuration is an immutable snapshot published with <see cref="Volatile.Write{T}(ref T, T)"/>;
/// each sample is processed against one snapshot. Every vJoy write happens under one lock so that a
/// safe-value write (disconnect, Apply, Shutdown) can never be overtaken by a stale live value.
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
    /// Makes <paramref name="profile"/> the configuration that games receive. Acquires every referenced vJoy
    /// device; targets that are no longer fed get their old safe value once and devices that are no longer
    /// referenced are relinquished. Every fed axis is then written from the latest raw value
    /// (or its safe value when the device is disconnected or has not reported yet).
    /// </summary>
    public void Apply(GlobalSettings global, Profile profile)
    {
        ArgumentNullException.ThrowIfNull(global);
        ArgumentNullException.ThrowIfNull(profile);

        lock (_gate)
        {
            if (_shutdown || !_vjoy.IsAvailable) return;

            var old = _config;
            var wanted = Snapshot.Build(global, profile);

            foreach (var deviceId in wanted.DeviceIds)
            {
                if (!_acquired.Contains(deviceId) && _vjoy.Acquire(deviceId)) _acquired.Add(deviceId);
            }

            var next = wanted.OnlyDevices(_acquired);
            Volatile.Write(ref _config, next);

            var stillFed = next.Routes.Values.Select(r => r.Target).ToHashSet();
            foreach (var lost in old.Routes.Values.Where(r => !stillFed.Contains(r.Target)).DistinctBy(r => r.Target))
            {
                _vjoy.SetAxis(lost.Target, lost.SafeValue);
            }

            foreach (var deviceId in _acquired.Where(id => !wanted.DeviceIds.Contains(id)).ToList())
            {
                _vjoy.Relinquish(deviceId);
                _acquired.Remove(deviceId);
            }

            foreach (var ((deviceKey, axisKey), route) in next.Routes)
            {
                var raw = _disconnected.Contains(deviceKey) ? null : _input.GetRaw(deviceKey, axisKey);
                _vjoy.SetAxis(route.Target, raw is { } value ? AxisTransform.Apply(value, route.Tuning) : route.SafeValue);
            }
        }
    }

    /// <summary>Output of the latest raw value with an arbitrary (e.g. unsaved) tuning; null if no value was read yet.</summary>
    public double? PreviewOutput(string deviceKey, string axisKey, AxisTuning tuning)
    {
        ArgumentNullException.ThrowIfNull(tuning);
        return _input.GetRaw(deviceKey, axisKey) is { } raw ? AxisTransform.Apply(raw, tuning) : null;
    }

    /// <summary>Sets every fed axis to its safe value and relinquishes all devices. Idempotent; later samples and Apply calls are ignored.</summary>
    public void Shutdown()
    {
        lock (_gate)
        {
            if (_shutdown) return;
            _shutdown = true;

            foreach (var route in _config.Routes.Values.DistinctBy(r => r.Target))
            {
                _vjoy.SetAxis(route.Target, route.SafeValue);
            }
            foreach (var deviceId in _acquired)
            {
                _vjoy.Relinquish(deviceId);
            }
            _acquired.Clear();
            Volatile.Write(ref _config, Snapshot.Empty);
        }
    }

    public void Dispose()
    {
        _input.Sample -= OnSample;
        _input.DeviceDisconnected -= OnDeviceDisconnected;
        _input.DeviceConnected -= OnDeviceConnected;
        Shutdown();
    }

    private void OnSample(AxisSample sample)
    {
        var snapshot = Volatile.Read(ref _config);
        if (!snapshot.Routes.TryGetValue((sample.DeviceKey, sample.AxisKey), out var route)) return;

        var output = AxisTransform.Apply(sample.Raw, route.Tuning);
        lock (_gate)
        {
            // A newer snapshot was applied meanwhile: Apply already wrote this axis from the latest raw value.
            if (_shutdown || !ReferenceEquals(_config, snapshot) || _disconnected.Contains(sample.DeviceKey)) return;
            _vjoy.SetAxis(route.Target, output);
        }
    }

    private void OnDeviceDisconnected(string deviceKey)
    {
        lock (_gate)
        {
            _disconnected.Add(deviceKey);
            if (_shutdown) return;
            foreach (var ((device, _), route) in _config.Routes)
            {
                if (device == deviceKey) _vjoy.SetAxis(route.Target, route.SafeValue);
            }
        }
    }

    private void OnDeviceConnected(DeviceInfo device)
    {
        lock (_gate) _disconnected.Remove(device.Key);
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
