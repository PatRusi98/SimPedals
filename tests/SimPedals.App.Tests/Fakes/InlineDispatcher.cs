using SimPedals.App.ViewModels;

namespace SimPedals.App.Tests.Fakes;

/// <summary>Runs posted actions immediately on the posting thread.</summary>
internal sealed class InlineDispatcher : IUiDispatcher
{
    public void Post(Action action) => action();
}
