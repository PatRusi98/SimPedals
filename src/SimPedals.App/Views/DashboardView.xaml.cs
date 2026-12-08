using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using SimPedals.App.ViewModels;

namespace SimPedals.App.Views;

public partial class DashboardView : UserControl
{
    private readonly DispatcherTimer _timer;

    public DashboardView()
    {
        InitializeComponent();
        // ~60 Hz refresh of the bars; reads the latest raw values instead of reacting to every sample.
        _timer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(16) };
        _timer.Tick += (_, _) => (DataContext as DashboardViewModel)?.Refresh();
        IsVisibleChanged += OnVisibleChanged;
    }

    /// <summary>
    /// Refreshes only while visible: closing the window hides it to the tray (no Unloaded), and a hidden window
    /// must not be redrawn at 60 Hz during play.
    /// </summary>
    private void OnVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (IsVisible)
        {
            (DataContext as DashboardViewModel)?.Refresh();
            _timer.Start();
        }
        else
        {
            _timer.Stop();
        }
    }

    /// <summary>Losing focus commits the inline rename (after Esc the commit is ignored: editing has already ended).</summary>
    private void OnEditLostFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (sender is not TextBox { DataContext: { } context }) return;
        switch (context)
        {
            case AxisBarViewModel axis: axis.CommitRenameCommand.Execute(null); break;
            case DeviceBoxViewModel box: box.CommitRenameCommand.Execute(null); break;
        }
    }

    private void OnEditVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (sender is not TextBox { IsVisible: true } box) return;
        box.Dispatcher.BeginInvoke(() =>
        {
            box.Focus();
            box.SelectAll();
        }, DispatcherPriority.Input);
    }
}
