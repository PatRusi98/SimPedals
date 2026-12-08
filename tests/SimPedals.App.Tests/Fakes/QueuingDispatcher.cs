using SimPedals.App.ViewModels;

namespace SimPedals.App.Tests.Fakes;

/// <summary>Collects posted actions until <see cref="Pump"/> runs them, like a UI thread that is busy.</summary>
internal sealed class QueuingDispatcher : IUiDispatcher
{
    private readonly Queue<Action> _queue = new();

    public int Count => _queue.Count;

    public void Post(Action action) => _queue.Enqueue(action);

    public void Pump()
    {
        while (_queue.Count > 0) _queue.Dequeue()();
    }
}
