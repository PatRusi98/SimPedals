using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SimPedals.App.Resources;
using SimPedals.Core.Engine;
using SimPedals.Core.Model;
using SimPedals.Core.Processing;
using SimPedals.Core.Settings;

namespace SimPedals.App.ViewModels;

/// <summary>One vertical bar of the dashboard: an axis of a device with its name, vJoy axis and live value.</summary>
public sealed class AxisBarViewModel : ObservableObject
{
    private readonly DashboardViewModel _owner;

    private string _defaultName = "";
    private string? _customName;
    private string _name = "";
    private string _vjoyLabel = Strings.NoVJoyAxis;
    private double _percent;
    private bool _isMoving;
    private bool _isHidden;
    private bool _isDimmed = true;
    private bool _isSelected;
    private bool _isEditing;
    private string _editText = "";

    private AxisInfo? _info;
    private AxisTuning? _tuning;
    private int? _baseline;
    private long? _lastMove; // TimeProvider timestamp

    internal AxisBarViewModel(DashboardViewModel owner, string deviceKey, string axisKey)
    {
        _owner = owner;
        DeviceKey = deviceKey;
        AxisKey = axisKey;
        RenameCommand = new RelayCommand(BeginRename, () => _owner.IsEditingEnabled);
        CommitRenameCommand = new RelayCommand(CommitRename);
        CancelRenameCommand = new RelayCommand(() => IsEditing = false);
        ToggleHiddenCommand = new RelayCommand(ToggleHidden, () => _owner.IsEditingEnabled);
        SelectCommand = new RelayCommand(() => _owner.Select(this));
    }

    public string DeviceKey { get; }

    public string AxisKey { get; }

    /// <summary>The user's name for the axis, else the name the device reports.</summary>
    public string Name
    {
        get => _name;
        private set => SetProperty(ref _name, value);
    }

    /// <summary>The vJoy axis letter of the working profile's target (e.g. "Y"), or "—" when the axis is not assigned.</summary>
    public string VJoyLabel
    {
        get => _vjoyLabel;
        private set
        {
            if (SetProperty(ref _vjoyLabel, value)) OnPropertyChanged(nameof(Caption));
        }
    }

    /// <summary>Output of the working tuning for the latest raw value, 0..100.</summary>
    public double Percent
    {
        get => _percent;
        private set
        {
            if (SetProperty(ref _percent, value)) OnPropertyChanged(nameof(Caption));
        }
    }

    /// <summary>"Y · 64 %".</summary>
    public string Caption => string.Format(Strings.AxisCaptionFormat, VJoyLabel, Percent);

    /// <summary>The raw value changed by more than 1 % of the logical range within the last 300 ms (orange glow).</summary>
    public bool IsMoving
    {
        get => _isMoving;
        private set => SetProperty(ref _isMoving, value);
    }

    /// <summary>The axis is hidden in the Devices window; the dashboard omits such axes.</summary>
    public bool IsHidden
    {
        get => _isHidden;
        private set => SetProperty(ref _isHidden, value);
    }

    /// <summary>No value has been read yet (idle device): the bar is shown dimmed at 0 %.</summary>
    public bool IsDimmed
    {
        get => _isDimmed;
        private set => SetProperty(ref _isDimmed, value);
    }

    public bool IsSelected
    {
        get => _isSelected;
        internal set => SetProperty(ref _isSelected, value);
    }

    /// <summary>The name is being edited inline.</summary>
    public bool IsEditing
    {
        get => _isEditing;
        private set => SetProperty(ref _isEditing, value);
    }

    public string EditText
    {
        get => _editText;
        set => SetProperty(ref _editText, value);
    }

    /// <summary>The axis's range (raw min / max) and curve, for the editor.</summary>
    internal AxisInfo? Info => _info;

    public IRelayCommand RenameCommand { get; }
    public IRelayCommand CommitRenameCommand { get; }
    public IRelayCommand CancelRenameCommand { get; }
    public IRelayCommand ToggleHiddenCommand { get; }
    public IRelayCommand SelectCommand { get; }

    internal void NotifyEditingChanged()
    {
        RenameCommand.NotifyCanExecuteChanged();
        ToggleHiddenCommand.NotifyCanExecuteChanged();
    }

    /// <summary>Takes names, hidden flag, the vJoy label and the tuning to preview from the working configuration.</summary>
    internal void Update(AxisInfo info, AxisSettings? settings, AxisProfileEntry? entry)
    {
        _info = info;
        _defaultName = info.DefaultName;
        _customName = settings?.Name;
        Name = _customName ?? _defaultName;
        IsHidden = settings?.Hidden ?? false;
        _tuning = entry?.Tuning ?? new AxisTuning(info.LogicalMin, info.LogicalMax, ResponseCurve.Linear);
        VJoyLabel = entry?.Target is { } target ? target.Axis.ToString() : Strings.NoVJoyAxis;
    }

    /// <summary>Reads the raw value once and derives percent (working tuning) and the moving state from it.</summary>
    internal void Refresh(IHidInput input, TimeProvider time, long now)
    {
        if (_info is null || _tuning is null) return;

        var reading = input.GetRaw(DeviceKey, AxisKey);
        Percent = reading is { } value ? AxisTransform.Apply(value, _tuning) * 100 : 0;
        IsDimmed = reading is null;

        if (reading is { } raw)
        {
            double range = Math.Abs((double)_info.LogicalMax - _info.LogicalMin);
            if (_baseline is not { } baseline) _baseline = raw;
            else if (Math.Abs(raw - baseline) > range * DashboardViewModel.MovingThreshold)
            {
                _baseline = raw;
                _lastMove = now;
            }
        }
        IsMoving = _lastMove is { } moved && time.GetElapsedTime(moved, now) < DashboardViewModel.MovingWindow;
    }

    private void BeginRename()
    {
        if (!_owner.IsEditingEnabled) return;
        EditText = Name;
        IsEditing = true;
    }

    /// <summary>Enter / lost focus. Empty text, or the device's own name, resets to the default name.</summary>
    private void CommitRename()
    {
        if (!IsEditing) return;
        IsEditing = false;
        if (!_owner.IsEditingEnabled) return;

        var text = EditText.Trim();
        string? name = text.Length == 0 || text == _defaultName ? null : text;
        if (name == _customName) return;
        _owner.UpdateAxis(DeviceKey, AxisKey, a => a with { Name = name });
    }

    private void ToggleHidden()
    {
        if (!_owner.IsEditingEnabled) return;
        _owner.UpdateAxis(DeviceKey, AxisKey, a => a with { Hidden = !a.Hidden });
    }
}
