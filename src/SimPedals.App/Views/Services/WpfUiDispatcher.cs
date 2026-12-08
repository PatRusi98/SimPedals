using System.Windows.Threading;
using SimPedals.App.ViewModels;

namespace SimPedals.App.Views.Services;

/// <summary>Posts to the WPF dispatcher with <see cref="Dispatcher.BeginInvoke(Delegate, object[])"/>, never a blocking Invoke.</summary>
public sealed class WpfUiDispatcher(Dispatcher dispatcher) : IUiDispatcher
{
    private readonly Dispatcher _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));

    public void Post(Action action) => _dispatcher.BeginInvoke(action);
}
