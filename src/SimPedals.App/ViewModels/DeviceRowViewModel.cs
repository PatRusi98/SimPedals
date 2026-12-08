using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SimPedals.App.Resources;
using SimPedals.Core.Model;
using SimPedals.Core.Settings;

namespace SimPedals.App.ViewModels;

/// <summary>An entry of the group combo: "(none)", an existing group or "New group…".</summary>
public sealed record GroupChoice(Guid? Id, string Name, bool IsNew = false);

/// <summary>One axis of a device in the Devices window, with its hide toggle.</summary>
public sealed class AxisRowViewModel : ObservableObject
{
    private readonly DeviceRowViewModel _device;
    private string _name = "";
    private bool _isHidden;

    internal AxisRowViewModel(DeviceRowViewModel device, string axisKey)
    {
        _device = device;
        AxisKey = axisKey;
        ToggleHiddenCommand = new RelayCommand(() => { if (_device.Owner.CanEdit) _device.SetAxisHidden(AxisKey, !IsHidden); }, () => _device.Owner.CanEdit);
    }

    public string AxisKey { get; }

    public string Name
    {
        get => _name;
        private set => SetProperty(ref _name, value);
    }

    /// <summary>The dashboard omits hidden axes.</summary>
    public bool IsHidden
    {
        get => _isHidden;
        private set
        {
            if (!SetProperty(ref _isHidden, value)) return;
            OnPropertyChanged(nameof(ToolTip));
        }
    }

    public string ToolTip => IsHidden ? Strings.AxisShowToolTip : Strings.AxisHideToolTip;

    public IRelayCommand ToggleHiddenCommand { get; }

    internal void Update(AxisInfo info, AxisSettings? settings)
    {
        Name = settings?.Name ?? info.DefaultName;
        IsHidden = settings?.Hidden ?? false;
    }
}

/// <summary>A connected device in the Devices window: identity, use-in-games switch, group and axes. Edits go to the working settings.</summary>
public sealed class DeviceRowViewModel : ObservableObject
{
    private string _name = "";
    private bool _useInGames;
    private Guid? _groupId;

    internal DeviceRowViewModel(DevicesViewModel owner, DeviceInfo device)
    {
        Owner = owner;
        Device = device;
        Key = device.Key;
        ProductName = device.ProductName;
        Identity = FormatIdentity(device);
        RenameCommand = new RelayCommand(Rename, () => owner.CanEdit);
        ExportReportCommand = new RelayCommand(() => owner.ExportReport(this));
    }

    internal DevicesViewModel Owner { get; }

    internal DeviceInfo Device { get; }

    public string Key { get; }

    /// <summary>Items of the group combo (shared by all rows).</summary>
    public ObservableCollection<GroupChoice> GroupChoices => Owner.GroupChoices;

    public string ProductName { get; }

    /// <summary>"VID 0EB7 · PID 1839 · serial X", or "… · USB port &lt;location&gt;" when the device has no serial.</summary>
    public string Identity { get; }

    /// <summary>The user's name for the device, else the product name.</summary>
    public string Name
    {
        get => _name;
        private set => SetProperty(ref _name, value);
    }

    public bool UseInGames
    {
        get => _useInGames;
        set
        {
            if (value == _useInGames) return;
            if (!Owner.CanEdit)
            {
                OnPropertyChanged();
                return;
            }
            Owner.UpdateDevice(Key, d => d with { UseInGames = value });
        }
    }

    public Guid? GroupId
    {
        get => _groupId;
        set
        {
            if (value == _groupId) return;
            if (!Owner.CanEdit)
            {
                OnPropertyChanged();
                return;
            }
            Owner.AssignGroup(Key, value);
        }
    }

    /// <summary>Combo binding: picking "New group…" asks for a name, creates the group and assigns it.</summary>
    public GroupChoice? SelectedGroup
    {
        get => Owner.GroupChoices.FirstOrDefault(c => !c.IsNew && c.Id == _groupId);
        set
        {
            if (value is null) return;
            if (value.IsNew) Owner.CreateGroupFor(Key);
            else GroupId = value.Id;
            // A cancelled prompt or a refused edit leaves the combo on the old choice: tell the view.
            Owner.PostNotify(() => OnPropertyChanged(nameof(SelectedGroup)));
        }
    }

    public ObservableCollection<AxisRowViewModel> Axes { get; } = [];

    public IRelayCommand RenameCommand { get; }

    public IRelayCommand ExportReportCommand { get; }

    internal void NotifyEditingChanged()
    {
        RenameCommand.NotifyCanExecuteChanged();
        foreach (var axis in Axes) axis.ToggleHiddenCommand.NotifyCanExecuteChanged();
    }

    internal void NotifyGroupsChanged() => OnPropertyChanged(nameof(SelectedGroup));

    internal void SetAxisHidden(string axisKey, bool hidden) =>
        Owner.UpdateDevice(Key, d => d with
        {
            Axes = d.Axes.SetItem(axisKey, (d.Axes.GetValueOrDefault(axisKey) ?? new AxisSettings(null, false)) with { Hidden = hidden }),
        });

    internal void Update(DeviceSettings? settings)
    {
        Name = string.IsNullOrWhiteSpace(settings?.Name) ? ProductName : settings!.Name!;
        SetProperty(ref _useInGames, settings?.UseInGames ?? false, nameof(UseInGames));
        if (SetProperty(ref _groupId, settings?.GroupId, nameof(GroupId))) OnPropertyChanged(nameof(SelectedGroup));

        var wanted = Device.Axes.Select(a => a.Key).ToList();
        for (int i = 0; i < wanted.Count; i++)
        {
            if (i < Axes.Count && Axes[i].AxisKey == wanted[i]) continue;
            Axes.Insert(i, new AxisRowViewModel(this, wanted[i]));
        }
        while (Axes.Count > wanted.Count) Axes.RemoveAt(Axes.Count - 1);
        for (int i = 0; i < Axes.Count; i++)
        {
            var info = Device.Axes[i];
            Axes[i].Update(info, settings?.Axes.GetValueOrDefault(info.Key));
        }
    }

    private void Rename()
    {
        if (!Owner.CanEdit) return;
        var text = Owner.PromptText(Strings.PromptRenameDeviceTitle, Name)?.Trim();
        if (text is null) return;
        string? name = text.Length == 0 || text == ProductName ? null : text;
        Owner.UpdateDevice(Key, d => d.Name == name ? d : d with { Name = name });
    }

    private static string FormatIdentity(DeviceInfo device)
    {
        var where = string.IsNullOrWhiteSpace(device.SerialNumber)
            ? string.Format(Strings.DeviceUsbPortFormat, device.LocationPath)
            : string.Format(Strings.DeviceSerialFormat, device.SerialNumber.Trim());
        return string.Format(Strings.DeviceIdentityFormat, device.VendorId, device.ProductId, where);
    }
}
