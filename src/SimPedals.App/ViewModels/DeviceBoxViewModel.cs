using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SimPedals.Core.Model;
using SimPedals.Core.Settings;

namespace SimPedals.App.ViewModels;

/// <summary>A box of the dashboard: one ungrouped device or one device group, with its axis bars.</summary>
public sealed class DeviceBoxViewModel : ObservableObject
{
    private readonly DashboardViewModel _owner;

    private string _title = "";
    private bool _isEditing;
    private string _editText = "";

    // What a rename writes to: a group, or (for a single device) the device.
    private Guid? _groupId;
    private string? _deviceKey;
    private string _defaultTitle = "";
    private string? _customName;

    internal DeviceBoxViewModel(DashboardViewModel owner)
    {
        _owner = owner;
        RenameCommand = new RelayCommand(BeginRename, () => _owner.IsEditingEnabled);
        CommitRenameCommand = new RelayCommand(CommitRename);
        CancelRenameCommand = new RelayCommand(() => IsEditing = false);
    }

    /// <summary>The group name for a group; otherwise the device's own name or its product name.</summary>
    public string Title
    {
        get => _title;
        private set => SetProperty(ref _title, value);
    }

    public ObservableCollection<AxisBarViewModel> Axes { get; } = [];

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

    public IRelayCommand RenameCommand { get; }
    public IRelayCommand CommitRenameCommand { get; }
    public IRelayCommand CancelRenameCommand { get; }

    internal void NotifyEditingChanged() => RenameCommand.NotifyCanExecuteChanged();

    internal void UpdateForGroup(DeviceGroup group)
    {
        _groupId = group.Id;
        _deviceKey = null;
        _defaultTitle = group.Name;
        _customName = group.Name;
        Title = group.Name;
    }

    internal void UpdateForDevice(DeviceInfo device, string? customName)
    {
        _groupId = null;
        _deviceKey = device.Key;
        _defaultTitle = device.ProductName;
        _customName = customName;
        Title = customName ?? device.ProductName;
    }

    private void BeginRename()
    {
        if (!_owner.IsEditingEnabled) return;
        EditText = Title;
        IsEditing = true;
    }

    /// <summary>
    /// Enter / lost focus. A device falls back to its product name when the text is empty; a group keeps its old
    /// name (a group always has one).
    /// </summary>
    private void CommitRename()
    {
        if (!IsEditing) return;
        IsEditing = false;
        if (!_owner.IsEditingEnabled) return;

        var text = EditText.Trim();
        if (_groupId is { } groupId)
        {
            if (text.Length == 0 || text == _customName) return;
            _owner.RenameGroup(groupId, text);
        }
        else if (_deviceKey is { } deviceKey)
        {
            string? name = text.Length == 0 || text == _defaultTitle ? null : text;
            if (name == _customName) return;
            _owner.UpdateDevice(deviceKey, d => d with { Name = name });
        }
    }
}
