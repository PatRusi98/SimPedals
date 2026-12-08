using System.Collections.ObjectModel;
using System.Collections.Immutable;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SimPedals.Core.Engine;
using SimPedals.Core.Model;
using SimPedals.Core.Settings;

namespace SimPedals.App.ViewModels;

/// <summary>
/// Live pedal dashboard: one box per ungrouped connected device or per device group, each with a vertical bar per
/// visible axis. Structure follows <see cref="ConfigurationSession"/> (working settings) and the connected devices;
/// values are refreshed by <see cref="Refresh"/>, which the view calls at about 60 Hz from a timer.
/// </summary>
/// <remarks>
/// UI thread only. Hot-plug and session events can arrive on other threads, so they are re-posted through
/// <see cref="IUiDispatcher.Post"/> before the structure is rebuilt.
/// </remarks>
public sealed class DashboardViewModel : ObservableObject
{
    /// <summary>An axis counts as moving for this long after its raw value last changed noticeably.</summary>
    internal static readonly TimeSpan MovingWindow = TimeSpan.FromMilliseconds(300);

    /// <summary>"Noticeably" = by more than this fraction of the logical range (measured against the last baseline, so slow drift counts).</summary>
    internal const double MovingThreshold = 0.01;

    private readonly IHidInput _input;
    private readonly TimeProvider _time;

    private Dictionary<string, DeviceBoxViewModel> _boxCache = [];
    private Dictionary<(string Device, string Axis), AxisBarViewModel> _axisCache = [];
    private (string Device, string Axis)? _selectedKey;
    private AxisBarViewModel? _selectedAxis;
    private bool _isEditingEnabled = true;
    private int _rebuildQueued;

    public DashboardViewModel(ConfigurationSession session, IHidInput input, IUiDispatcher dispatcher, TimeProvider? time = null)
    {
        Session = session ?? throw new ArgumentNullException(nameof(session));
        _input = input ?? throw new ArgumentNullException(nameof(input));
        ArgumentNullException.ThrowIfNull(dispatcher);
        _time = time ?? TimeProvider.System;

        // Events can come in bursts (and from other threads): at most one rebuild is queued at a time.
        void Post()
        {
            if (Interlocked.Exchange(ref _rebuildQueued, 1) == 1) return;
            dispatcher.Post(() =>
            {
                Volatile.Write(ref _rebuildQueued, 0); // events from now on need another rebuild
                Rebuild();
            });
        }
        _input.DeviceConnected += _ => Post();
        _input.DeviceDisconnected += _ => Post();
        session.Changed += Post;
        Rebuild();
    }

    internal ConfigurationSession Session { get; }

    internal TimeProvider Time => _time;

    internal IHidInput Input => _input;

    /// <summary>Raised at the end of every <see cref="Refresh"/>, so the axis editor reads its live values on the same tick.</summary>
    internal event Action? Refreshed;

    public ObservableCollection<DeviceBoxViewModel> Boxes { get; } = [];

    /// <summary>The axis the editor works on (click on a bar); the first axis when nothing was chosen.</summary>
    public AxisBarViewModel? SelectedAxis
    {
        get => _selectedAxis;
        private set => SetProperty(ref _selectedAxis, value);
    }

    /// <summary>False while a Save runs: renaming and hiding are disabled.</summary>
    public bool IsEditingEnabled
    {
        get => _isEditingEnabled;
        set
        {
            if (!SetProperty(ref _isEditingEnabled, value)) return;
            foreach (var box in Boxes)
            {
                box.NotifyEditingChanged();
                foreach (var axis in box.Axes) axis.NotifyEditingChanged();
            }
        }
    }

    internal void Select(AxisBarViewModel axis)
    {
        _selectedKey = (axis.DeviceKey, axis.AxisKey);
        ApplySelection();
    }

    /// <summary>Re-reads every visible axis: percent (preview of the working tuning) and the moving glow.</summary>
    public void Refresh()
    {
        var now = _time.GetTimestamp();
        foreach (var box in Boxes)
        {
            foreach (var axis in box.Axes) axis.Refresh(_input, _time, now);
        }
        Refreshed?.Invoke();
    }

    /// <summary>Rebuilds boxes and bars from the connected devices and the working settings, reusing existing view models.</summary>
    private void Rebuild()
    {
        var global = Session.WorkingGlobal;
        var profile = Session.WorkingProfile;
        var groups = global.Groups.ToDictionary(g => g.Id);

        var plans = new List<(string Id, List<DeviceInfo> Devices, DeviceGroup? Group)>();
        var planById = new Dictionary<string, int>();
        foreach (var device in _input.Devices)
        {
            var settings = global.Devices.GetValueOrDefault(device.Key);
            DeviceGroup? group = settings?.GroupId is { } gid ? groups.GetValueOrDefault(gid) : null;
            var id = group is not null ? "g:" + group.Id : "d:" + device.Key;
            if (!planById.TryGetValue(id, out var index))
            {
                index = plans.Count;
                planById[id] = index;
                plans.Add((id, [], group));
            }
            plans[index].Devices.Add(device);
        }

        var boxes = new Dictionary<string, DeviceBoxViewModel>();
        var axes = new Dictionary<(string, string), AxisBarViewModel>();
        var ordered = new List<DeviceBoxViewModel>();
        foreach (var (id, devices, group) in plans)
        {
            var bars = new List<AxisBarViewModel>();
            foreach (var device in devices)
            {
                var deviceSettings = global.Devices.GetValueOrDefault(device.Key);
                foreach (var info in device.Axes)
                {
                    var axisSettings = deviceSettings?.Axes.GetValueOrDefault(info.Key);
                    if (axisSettings?.Hidden == true) continue;

                    var key = (device.Key, info.Key);
                    if (!_axisCache.TryGetValue(key, out var bar)) bar = new AxisBarViewModel(this, device.Key, info.Key);
                    bar.Update(info, axisSettings, profile.Axes.GetValueOrDefault(Profile.AxisKey(device.Key, info.Key)));
                    axes[key] = bar;
                    bars.Add(bar);
                }
            }
            if (bars.Count == 0) continue;

            if (!_boxCache.TryGetValue(id, out var box)) box = new DeviceBoxViewModel(this);
            if (group is not null) box.UpdateForGroup(group);
            else box.UpdateForDevice(devices[0], global.Devices.GetValueOrDefault(devices[0].Key)?.Name);
            Sync(box.Axes, bars);
            boxes[id] = box;
            ordered.Add(box);
        }

        _boxCache = boxes;
        _axisCache = axes;
        Sync(Boxes, ordered);
        ApplySelection();
    }

    /// <summary>Keeps the chosen axis (by key) when it still exists, else falls back to the first axis.</summary>
    private void ApplySelection()
    {
        AxisBarViewModel? first = null, match = null;
        foreach (var box in Boxes)
        {
            foreach (var axis in box.Axes)
            {
                first ??= axis;
                if (_selectedKey is { } key && axis.DeviceKey == key.Device && axis.AxisKey == key.Axis) match = axis;
            }
        }
        var selected = match ?? first;
        foreach (var box in Boxes)
        {
            foreach (var axis in box.Axes) axis.IsSelected = ReferenceEquals(axis, selected);
        }
        SelectedAxis = selected;
    }

    /// <summary>Makes <paramref name="target"/> equal to <paramref name="desired"/> with minimal changes, keeping instances (and so UI state such as focus).</summary>
    private static void Sync<T>(ObservableCollection<T> target, IReadOnlyList<T> desired) where T : class
    {
        for (int i = 0; i < desired.Count; i++)
        {
            if (i < target.Count && ReferenceEquals(target[i], desired[i])) continue;
            int existing = target.IndexOf(desired[i]);
            if (existing >= 0) target.Move(existing, i);
            else target.Insert(i, desired[i]);
        }
        while (target.Count > desired.Count) target.RemoveAt(target.Count - 1);
    }

    /// <summary>Applies <paramref name="change"/> to a device's settings (created when missing) in the working global settings.</summary>
    internal void UpdateDevice(string deviceKey, Func<DeviceSettings, DeviceSettings> change) =>
        Session.UpdateGlobal(g =>
        {
            var current = g.Devices.GetValueOrDefault(deviceKey)
                ?? new DeviceSettings(null, false, ImmutableDictionary<string, AxisSettings>.Empty, null, null);
            return g with { Devices = g.Devices.SetItem(deviceKey, change(current)) };
        });

    internal void UpdateAxis(string deviceKey, string axisKey, Func<AxisSettings, AxisSettings> change) =>
        UpdateDevice(deviceKey, d => d with
        {
            Axes = d.Axes.SetItem(axisKey, change(d.Axes.GetValueOrDefault(axisKey) ?? new AxisSettings(null, false))),
        });

    internal void RenameGroup(Guid id, string name) =>
        Session.UpdateGlobal(g => g with { Groups = g.Groups.Select(x => x.Id == id ? x with { Name = name } : x).ToImmutableList() });
}
