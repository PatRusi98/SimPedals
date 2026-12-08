using System.ComponentModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SimPedals.App.Resources;
using SimPedals.Core.Engine;
using SimPedals.Core.Mapping;
using SimPedals.Core.Model;
using SimPedals.Core.Processing;
using SimPedals.Core.Settings;

namespace SimPedals.App.ViewModels;

/// <summary>
/// Editor of the axis selected on the dashboard: raw min / max, response curve and vJoy target of its entry in the
/// working profile. Every edit goes through <see cref="ConfigurationSession.UpdateProfile"/> (the profile becomes
/// dirty); games see it only after Save. When the axis has no entry yet, the first edit creates one with the axis's
/// logical range, a linear curve and no target.
/// </summary>
/// <remarks>
/// UI thread only. Live values (raw now, live point, output now) are read on the dashboard's refresh tick.
/// <see cref="ConfigurationSession.Changed"/> may fire on other threads (Save), so reloads are posted through
/// <see cref="IUiDispatcher.Post"/>. Edits are ignored while the dashboard's editing is off (a Save is running).
/// </remarks>
public sealed class AxisEditorViewModel : ObservableObject
{
    private readonly DashboardViewModel _dashboard;
    private readonly ConfigurationSession _session;
    private readonly IHidInput _input;
    private int _reloadQueued;

    private AxisBarViewModel? _axis;
    private AxisInfo? _info;
    private bool _usedInGames;
    private string? _editKey;
    private object _editToken = new();

    private bool _hasAxis;
    private string _header = "";
    private int _rawMin;
    private int _rawMax;
    private ResponseCurve _curve = ResponseCurve.Linear;
    private int? _rawNow;
    private double? _outputNowPercent;
    private double _liveX = double.NaN;
    private double _liveY = double.NaN;
    private IReadOnlyList<VJoyTarget?> _targetChoices = [null];
    private IReadOnlyList<string> _targetLabels = [Strings.NoVJoyAxis];
    private VJoyTarget? _target;

    public AxisEditorViewModel(DashboardViewModel dashboard, IUiDispatcher dispatcher)
    {
        _dashboard = dashboard ?? throw new ArgumentNullException(nameof(dashboard));
        ArgumentNullException.ThrowIfNull(dispatcher);
        _session = dashboard.Session;
        _input = dashboard.Input;

        SetMinCommand = new RelayCommand(() => SetFromRaw(isMin: true), CanSetFromRaw);
        SetMaxCommand = new RelayCommand(() => SetFromRaw(isMin: false), CanSetFromRaw);
        ApplyPresetCommand = new RelayCommand<string>(ApplyPreset, _ => IsEditable);
        CommitCurveCommand = new RelayCommand<CurveEdit>(CommitCurve, _ => IsEditable);

        _dashboard.PropertyChanged += OnDashboardChanged;
        _dashboard.Refreshed += RefreshLive;
        // Changes come in bursts (a curve drag) and from other threads (Save): at most one reload is queued at a time.
        _session.Changed += () =>
        {
            if (Interlocked.Exchange(ref _reloadQueued, 1) == 1) return;
            dispatcher.Post(() =>
            {
                Volatile.Write(ref _reloadQueued, 0);
                Reload();
            });
        };
        Reload();
    }

    /// <summary>An axis is selected (otherwise the editor is not shown).</summary>
    public bool HasAxis
    {
        get => _hasAxis;
        private set => SetProperty(ref _hasAxis, value);
    }

    /// <summary><c>&lt;Axis name&gt; — &lt;Device name&gt; / &lt;axis&gt; → output</c>; the vJoy target dropdown follows it.</summary>
    public string Header
    {
        get => _header;
        private set => SetProperty(ref _header, value);
    }

    /// <summary>Edits are possible: an axis is selected and no Save is running.</summary>
    public bool IsEditable => HasAxis && _dashboard.IsEditingEnabled;

    /// <summary>Raw value mapped to output 0. Must lie within the axis's logical range; greater than <see cref="RawMax"/> inverts the axis.</summary>
    public int RawMin
    {
        get => _rawMin;
        set => SetRange(value, isMin: true);
    }

    /// <summary>Raw value mapped to output 1. Must lie within the axis's logical range.</summary>
    public int RawMax
    {
        get => _rawMax;
        set => SetRange(value, isMin: false);
    }

    /// <summary>Number box for <see cref="RawMin"/>: an integer within the logical range, else the text reverts.</summary>
    public string RawMinText
    {
        get => Format(_rawMin);
        set => SetRangeText(value, isMin: true);
    }

    /// <summary>Number box for <see cref="RawMax"/>: an integer within the logical range, else the text reverts.</summary>
    public string RawMaxText
    {
        get => Format(_rawMax);
        set => SetRangeText(value, isMin: false);
    }

    /// <summary>The response curve of the working profile. The curve control changes it through <see cref="CommitCurveCommand"/>.</summary>
    public ResponseCurve Curve => _curve;

    /// <summary>
    /// Identifies the edited axis: a new object whenever another axis (or none) is selected. The curve control puts the
    /// token it saw when an edit started into the <see cref="CurveEdit"/>, so an edit begun on one axis never lands on another.
    /// </summary>
    public object EditToken
    {
        get => _editToken;
        private set => SetProperty(ref _editToken, value);
    }

    /// <summary>Latest raw value, or null before the first reading (shown as "—").</summary>
    public int? RawNow
    {
        get => _rawNow;
        private set
        {
            bool hadValue = _rawNow.HasValue;
            if (!SetProperty(ref _rawNow, value) || hadValue == value.HasValue) return;
            SetMinCommand.NotifyCanExecuteChanged();
            SetMaxCommand.NotifyCanExecuteChanged();
        }
    }

    /// <summary>Preview of the working tuning for <see cref="RawNow"/>, 0..100, or null without a reading.</summary>
    public double? OutputNowPercent
    {
        get => _outputNowPercent;
        private set => SetProperty(ref _outputNowPercent, value);
    }

    /// <summary>Normalised input of the live point, NaN without a reading (no live point).</summary>
    public double LiveX
    {
        get => _liveX;
        private set => SetProperty(ref _liveX, value);
    }

    /// <summary>Curve output of the live point, NaN without a reading.</summary>
    public double LiveY
    {
        get => _liveY;
        private set => SetProperty(ref _liveY, value);
    }

    /// <summary>
    /// "—" (none) and every axis of vJoy device 1, plus further vJoy devices the working profile already uses.
    /// Only "—" when the device is not used in games.
    /// </summary>
    public IReadOnlyList<VJoyTarget?> TargetChoices
    {
        get => _targetChoices;
        private set => SetProperty(ref _targetChoices, value);
    }

    /// <summary>Display texts of <see cref="TargetChoices"/> ("—", "vJoy 1 · X", ...).</summary>
    public IReadOnlyList<string> TargetLabels
    {
        get => _targetLabels;
        private set => SetProperty(ref _targetLabels, value);
    }

    /// <summary>The target can be changed: the device is used in games and editing is possible.</summary>
    public bool CanChooseTarget => _usedInGames && IsEditable;

    /// <summary>
    /// The vJoy axis this axis feeds (null = none; always null while the device is not used in games). Choosing a
    /// target that another axis of the working profile has swaps the two axes' targets.
    /// </summary>
    public VJoyTarget? Target
    {
        get => _target;
        set
        {
            if (!CanChooseTarget || Nullable.Equals(value, _target) || !TargetChoices.Contains(value))
            {
                NotifyTarget();
                return;
            }
            ChangeTarget(value);
        }
    }

    /// <summary>Index of <see cref="Target"/> in <see cref="TargetChoices"/> (the dropdown); out-of-range values are ignored.</summary>
    public int TargetIndex
    {
        get => Math.Max(0, IndexOf(TargetChoices, _target));
        set
        {
            if (value < 0 || value >= TargetChoices.Count)
            {
                OnPropertyChanged();
                return;
            }
            Target = TargetChoices[value];
        }
    }

    /// <summary>Copies <see cref="RawNow"/> into raw min.</summary>
    public IRelayCommand SetMinCommand { get; }

    /// <summary>Copies <see cref="RawNow"/> into raw max.</summary>
    public IRelayCommand SetMaxCommand { get; }

    /// <summary>Replaces the curve with a preset: "Linear", "Progressive", "Degressive" or "SCurve".</summary>
    public IRelayCommand<string> ApplyPresetCommand { get; }

    /// <summary>
    /// Applies a <see cref="CurveEdit"/> from the curve control. Ignored (and the control is handed the current curve
    /// again) unless its token is <see cref="EditToken"/> and its base is the current <see cref="Curve"/>.
    /// </summary>
    public IRelayCommand<CurveEdit> CommitCurveCommand { get; }

    private void OnDashboardChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(DashboardViewModel.SelectedAxis):
                Reload();
                break;
            case nameof(DashboardViewModel.IsEditingEnabled):
                NotifyEditable();
                break;
        }
    }

    /// <summary>Reads the selected axis's names, tuning and target from the working configuration.</summary>
    private void Reload()
    {
        _axis = _dashboard.SelectedAxis;
        _info = _axis?.Info;
        if (_info is null) _axis = null;
        var key = _axis is null ? null : KeyOf(_axis);
        if (key != _editKey)
        {
            _editKey = key;
            EditToken = new object();
        }

        if (_axis is null || _info is null)
        {
            _usedInGames = false;
            HasAxis = false;
            Header = "";
            ShowTuning(new AxisTuning(0, 0, ResponseCurve.Linear));
            ShowTargets([null], null);
        }
        else
        {
            var global = _session.WorkingGlobal;
            var profile = _session.WorkingProfile;
            var deviceSettings = global.Devices.GetValueOrDefault(_axis.DeviceKey);
            var deviceName = deviceSettings?.Name
                ?? _input.Devices.FirstOrDefault(d => d.Key == _axis.DeviceKey)?.ProductName
                ?? _axis.DeviceKey;
            var axisName = deviceSettings?.Axes.GetValueOrDefault(_axis.AxisKey)?.Name ?? _info.DefaultName;
            var entry = EntryIn(profile);

            _usedInGames = deviceSettings?.UseInGames == true;
            HasAxis = true;
            Header = string.Format(CultureInfo.CurrentCulture, Strings.EditorHeaderFormat, axisName, deviceName, _info.DefaultName);
            ShowTuning(entry.Tuning);
            ShowTargets(_usedInGames ? ChoicesFor(profile) : [null], _usedInGames ? entry.Target : null);
        }
        NotifyEditable();
        RefreshLive();
    }

    private void ShowTuning(AxisTuning tuning)
    {
        if (SetProperty(ref _rawMin, tuning.RawMin, nameof(RawMin))) OnPropertyChanged(nameof(RawMinText));
        if (SetProperty(ref _rawMax, tuning.RawMax, nameof(RawMax))) OnPropertyChanged(nameof(RawMaxText));
        SetProperty(ref _curve, tuning.Curve, nameof(Curve));
    }

    private void ShowTargets(IReadOnlyList<VJoyTarget?> choices, VJoyTarget? target)
    {
        // Replacing the lists resets a bound ComboBox's selection, so only do it when they really change.
        if (!choices.SequenceEqual(TargetChoices))
        {
            TargetChoices = choices;
            TargetLabels = [.. choices.Select(Label)];
        }
        _target = target;
        NotifyTarget();
    }

    /// <summary>Raw now, the live point and output now, from the latest raw value and the working tuning.</summary>
    private void RefreshLive()
    {
        int? raw = _axis is null ? null : _input.GetRaw(_axis.DeviceKey, _axis.AxisKey);
        RawNow = raw;
        if (raw is { } value)
        {
            double x = AxisTransform.Normalize(value, _rawMin, _rawMax);
            double y = _curve.Evaluate(x);
            LiveX = x;
            LiveY = y;
            OutputNowPercent = y * 100;
        }
        else
        {
            LiveX = double.NaN;
            LiveY = double.NaN;
            OutputNowPercent = null;
        }
    }

    private bool CanSetFromRaw() => IsEditable && RawNow.HasValue;

    private void SetFromRaw(bool isMin)
    {
        if (RawNow is { } raw) SetRange(raw, isMin);
    }

    private void SetRangeText(string? text, bool isMin)
    {
        if (int.TryParse(text, NumberStyles.AllowLeadingSign | NumberStyles.AllowLeadingWhite | NumberStyles.AllowTrailingWhite,
                CultureInfo.InvariantCulture, out var value))
        {
            SetRange(value, isMin);
        }
        // Always re-show the stored value: reverts invalid input and normalises valid input.
        OnPropertyChanged(isMin ? nameof(RawMinText) : nameof(RawMaxText));
    }

    private void SetRange(int value, bool isMin)
    {
        if (IsEditable && _info is not null && (isMin ? _rawMin : _rawMax) != value
            && value >= Math.Min(_info.LogicalMin, _info.LogicalMax) && value <= Math.Max(_info.LogicalMin, _info.LogicalMax))
        {
            UpdateEntry(e => e with { Tuning = isMin ? e.Tuning with { RawMin = value } : e.Tuning with { RawMax = value } });
            return;
        }
        OnPropertyChanged(isMin ? nameof(RawMin) : nameof(RawMax));
        OnPropertyChanged(isMin ? nameof(RawMinText) : nameof(RawMaxText));
    }

    private void CommitCurve(CurveEdit? edit)
    {
        if (edit is null) return;
        if (!IsEditable || !ReferenceEquals(edit.Token, _editToken) || !ReferenceEquals(edit.Base, _curve))
        {
            OnPropertyChanged(nameof(Curve)); // puts the control back on the working curve
            return;
        }
        SetCurve(edit.Curve);
    }

    private void SetCurve(ResponseCurve curve)
    {
        if (!IsEditable || ReferenceEquals(curve, _curve)) return;
        UpdateEntry(e => e with { Tuning = e.Tuning with { Curve = curve } });
    }

    private void ApplyPreset(string? name)
    {
        var preset = name switch
        {
            "Linear" => ResponseCurve.Linear,
            "Progressive" => ResponseCurve.Progressive,
            "Degressive" => ResponseCurve.Degressive,
            "SCurve" => ResponseCurve.SCurve,
            _ => null,
        };
        if (preset is not null) SetCurve(preset);
    }

    /// <summary>Sets this axis's target; another axis of the working profile holding it gets this axis's old target.</summary>
    private void ChangeTarget(VJoyTarget? target)
    {
        var key = KeyOf(_axis!);
        _session.UpdateProfile(p =>
        {
            var axes = p.Axes;
            var entry = axes.GetValueOrDefault(key) ?? DefaultEntry(_info!);
            if (target is { } wanted)
            {
                foreach (var (otherKey, other) in p.Axes)
                {
                    if (otherKey != key && other.Target == wanted) axes = axes.SetItem(otherKey, other with { Target = entry.Target });
                }
            }
            return p with { Axes = axes.SetItem(key, entry with { Target = target }) };
        });
        Reload();
    }

    /// <summary>Applies <paramref name="change"/> to the selected axis's entry (created when missing) in the working profile.</summary>
    private void UpdateEntry(Func<AxisProfileEntry, AxisProfileEntry> change)
    {
        if (_axis is null || _info is null) return;
        var key = KeyOf(_axis);
        var info = _info;
        _session.UpdateProfile(p =>
        {
            var current = p.Axes.GetValueOrDefault(key) ?? DefaultEntry(info);
            var next = change(current);
            return next == current && p.Axes.ContainsKey(key) ? p : p with { Axes = p.Axes.SetItem(key, next) };
        });
        Reload();
    }

    private AxisProfileEntry EntryIn(Profile profile) => profile.Axes.GetValueOrDefault(KeyOf(_axis!)) ?? DefaultEntry(_info!);

    private static AxisProfileEntry DefaultEntry(AxisInfo info) =>
        new(new AxisTuning(info.LogicalMin, info.LogicalMax, ResponseCurve.Linear), null);

    private static string KeyOf(AxisBarViewModel axis) => Profile.AxisKey(axis.DeviceKey, axis.AxisKey);

    private static List<VJoyTarget?> ChoicesFor(Profile profile)
    {
        var choices = new List<VJoyTarget?> { null };
        int devices = Math.Max(1, VJoyAssigner.RequiredVJoyDevices(profile));
        for (uint device = 1; device <= devices; device++)
        {
            foreach (var axis in Enum.GetValues<VJoyAxis>()) choices.Add(new VJoyTarget(device, axis));
        }
        return choices;
    }

    private static string Label(VJoyTarget? target) => target is { } t
        ? string.Format(CultureInfo.CurrentCulture, Strings.VJoyTargetFormat, t.DeviceId, t.Axis)
        : Strings.NoVJoyAxis;

    private static int IndexOf(IReadOnlyList<VJoyTarget?> choices, VJoyTarget? target)
    {
        for (int i = 0; i < choices.Count; i++)
        {
            if (Nullable.Equals(choices[i], target)) return i;
        }
        return -1;
    }

    private static string Format(int value) => value.ToString(CultureInfo.InvariantCulture);

    private void NotifyTarget()
    {
        OnPropertyChanged(nameof(Target));
        OnPropertyChanged(nameof(TargetIndex));
    }

    private void NotifyEditable()
    {
        OnPropertyChanged(nameof(IsEditable));
        OnPropertyChanged(nameof(CanChooseTarget));
        SetMinCommand.NotifyCanExecuteChanged();
        SetMaxCommand.NotifyCanExecuteChanged();
        ApplyPresetCommand.NotifyCanExecuteChanged();
        CommitCurveCommand.NotifyCanExecuteChanged();
    }
}
