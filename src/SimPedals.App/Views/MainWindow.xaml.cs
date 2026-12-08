using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using SimPedals.App.Resources;
using SimPedals.App.ViewModels;

namespace SimPedals.App.Views;

public partial class MainWindow : Window
{
    private readonly MainViewModel _vm;
    private readonly Func<DevicesViewModel> _createDevices;
    private DevicesWindow? _devicesWindow;

    public MainWindow(MainViewModel vm, Func<DevicesViewModel> createDevices)
    {
        _vm = vm ?? throw new ArgumentNullException(nameof(vm));
        _createDevices = createDevices ?? throw new ArgumentNullException(nameof(createDevices));
        InitializeComponent();
        DataContext = vm;
        vm.Profiles.CollectionChanged += OnProfilesChanged;
        BuildProfileMenu();
    }

    /// <summary>Opens the single, non-modal Devices window, or brings the open one to the front.</summary>
    private void OnDevicesClick(object sender, RoutedEventArgs e)
    {
        if (_devicesWindow is null)
        {
            _devicesWindow = new DevicesWindow(_createDevices()) { Owner = this };
            _devicesWindow.Closed += (_, _) => _devicesWindow = null;
            _devicesWindow.Show();
        }
        if (_devicesWindow.WindowState == WindowState.Minimized) _devicesWindow.WindowState = WindowState.Normal;
        _devicesWindow.Activate();
    }

    private void OnProfilesChanged(object? sender, NotifyCollectionChangedEventArgs e) => BuildProfileMenu();

    /// <summary>
    /// Profile ▾ menu: one entry per profile (★ marks the default, a check the active one; clicking it switches) with
    /// the submenu Rename…, Duplicate, Set as default ★, Delete…; then a separator and New profile….
    /// Built in code because a CompositeCollection of profiles plus fixed items cannot share one item container style.
    /// </summary>
    private void BuildProfileMenu()
    {
        ProfileMenuItem.Items.Clear();
        foreach (var profile in _vm.Profiles)
        {
            ProfileMenuItem.Items.Add(BuildProfileItem(profile));
        }
        ProfileMenuItem.Items.Add(new Separator());
        ProfileMenuItem.Items.Add(Command(Strings.MenuNewProfile, _vm.NewProfileCommand, null));
    }

    private MenuItem BuildProfileItem(ProfileItemViewModel profile)
    {
        var item = new MenuItem { DataContext = profile, Foreground = SystemColors.MenuTextBrush };
        item.SetBinding(HeaderedItemsControl.HeaderProperty, new Binding(nameof(ProfileItemViewModel.DisplayName)));
        item.SetBinding(MenuItem.IsCheckedProperty, new Binding(nameof(ProfileItemViewModel.IsActive)) { Mode = BindingMode.OneWay });
        item.Items.Add(Command(Strings.MenuRename, _vm.RenameCommand, profile));
        item.Items.Add(Command(Strings.MenuDuplicate, _vm.DuplicateCommand, profile));
        item.Items.Add(Command(Strings.MenuSetDefault, _vm.SetDefaultCommand, profile));
        item.Items.Add(Command(Strings.MenuDelete, _vm.DeleteCommand, profile));
        item.AddHandler(MouseLeftButtonUpEvent, new MouseButtonEventHandler(OnProfileItemClicked), handledEventsToo: true);
        return item;
    }

    private static MenuItem Command(string header, ICommand command, object? parameter) =>
        new() { Header = header, Command = command, CommandParameter = parameter, Foreground = SystemColors.MenuTextBrush };

    /// <summary>A click on the profile entry itself (not on its submenu) switches to that profile.</summary>
    private void OnProfileItemClicked(object sender, MouseButtonEventArgs e)
    {
        var item = (MenuItem)sender;
        if (!ReferenceEquals(ClosestMenuItem(e.OriginalSource as DependencyObject), item)) return;
        ProfileMenuItem.IsSubmenuOpen = false;
        if (item.DataContext is ProfileItemViewModel profile && _vm.SwitchCommand.CanExecute(profile))
        {
            _vm.SwitchCommand.Execute(profile);
        }
    }

    private static MenuItem? ClosestMenuItem(DependencyObject? element)
    {
        while (element is not null and not MenuItem)
        {
            element = element is Visual ? VisualTreeHelper.GetParent(element) : LogicalTreeHelper.GetParent(element);
        }
        return element as MenuItem;
    }
}
