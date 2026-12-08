using CommunityToolkit.Mvvm.ComponentModel;
using SimPedals.App.Resources;

namespace SimPedals.App.ViewModels;

/// <summary>One profile in the profile menu and the tray menu.</summary>
public sealed class ProfileItemViewModel : ObservableObject
{
    private string _name;
    private bool _isDefault;
    private bool _isActive;

    public ProfileItemViewModel(Guid id, string name)
    {
        Id = id;
        _name = name;
    }

    public Guid Id { get; }

    public string Name
    {
        get => _name;
        set
        {
            if (SetProperty(ref _name, value)) OnPropertyChanged(nameof(DisplayName));
        }
    }

    /// <summary>The profile loaded at startup (★).</summary>
    public bool IsDefault
    {
        get => _isDefault;
        set
        {
            if (SetProperty(ref _isDefault, value)) OnPropertyChanged(nameof(DisplayName));
        }
    }

    /// <summary>The profile currently being fed to vJoy and edited.</summary>
    public bool IsActive
    {
        get => _isActive;
        set => SetProperty(ref _isActive, value);
    }

    /// <summary>The name with ★ when this is the default profile.</summary>
    public string DisplayName => IsDefault ? string.Format(Strings.DefaultMarkFormat, Name) : Name;
}
