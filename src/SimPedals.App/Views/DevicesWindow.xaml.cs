using System.Windows;
using SimPedals.App.ViewModels;

namespace SimPedals.App.Views;

/// <summary>Non-modal Devices window; disposes its view model when closed.</summary>
public partial class DevicesWindow : Window
{
    public DevicesWindow(DevicesViewModel vm)
    {
        InitializeComponent();
        DataContext = vm ?? throw new ArgumentNullException(nameof(vm));
        Closed += (_, _) => vm.Dispose();
    }
}
