namespace SimPedals.App.ViewModels;

/// <summary>Queues work onto the UI thread without waiting for it (never a blocking Invoke: see HidInput threading notes).</summary>
public interface IUiDispatcher
{
    void Post(Action action);
}
