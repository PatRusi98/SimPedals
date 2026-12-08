using System.Collections.Concurrent;
using SimPedals.Core.Engine;
using SimPedals.Core.Model;

namespace SimPedals.Core.Tests.Fakes;

/// <summary>In-memory HID input; tests raise connect/disconnect/sample events explicitly.</summary>
public sealed class FakeHidInput : IHidInput
{
    private readonly ConcurrentDictionary<(string Device, string Axis), int> _raw = new();
    private readonly List<DeviceInfo> _devices = [];

    public FakeHidInput(params DeviceInfo[] devices) => _devices.AddRange(devices);

    public IReadOnlyList<DeviceInfo> Devices
    {
        get { lock (_devices) return [.. _devices]; }
    }

    public event Action<DeviceInfo>? DeviceConnected;
    public event Action<string>? DeviceDisconnected;
    public event Action<AxisSample>? Sample;

    public int? GetRaw(string deviceKey, string axisKey) =>
        _raw.TryGetValue((deviceKey, axisKey), out var v) ? v : null;

    public void Start() { }

    public void Dispose() { }

    /// <summary>Sets the latest value without raising <see cref="Sample"/>.</summary>
    public void SetRaw(string deviceKey, string axisKey, int raw) => _raw[(deviceKey, axisKey)] = raw;

    public void RaiseSample(string deviceKey, string axisKey, int raw)
    {
        SetRaw(deviceKey, axisKey, raw);
        Sample?.Invoke(new AxisSample(deviceKey, axisKey, raw));
    }

    public void Connect(DeviceInfo device)
    {
        lock (_devices)
        {
            _devices.RemoveAll(d => d.Key == device.Key);
            _devices.Add(device);
        }
        DeviceConnected?.Invoke(device);
    }

    public void Disconnect(string deviceKey)
    {
        lock (_devices) _devices.RemoveAll(d => d.Key == deviceKey);
        DeviceDisconnected?.Invoke(deviceKey);
    }
}
