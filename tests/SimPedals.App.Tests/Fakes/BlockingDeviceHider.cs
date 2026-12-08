using SimPedals.Core.Engine;

namespace SimPedals.App.Tests.Fakes;

/// <summary>Blocks <see cref="ApplyHiddenSet"/> until released, like a pending UAC prompt.</summary>
internal sealed class BlockingDeviceHider : IDeviceHider
{
    public ManualResetEventSlim Entered { get; } = new();
    public ManualResetEventSlim Release { get; } = new();
    public int? CallingThreadId { get; private set; }

    public bool IsAvailable => true;

    public HideResult ApplyHiddenSet(IReadOnlyCollection<string> previouslyHidden, IReadOnlyCollection<string> desired, bool forceRegister)
    {
        CallingThreadId = Environment.CurrentManagedThreadId;
        Entered.Set();
        Release.Wait(TimeSpan.FromSeconds(10));
        return HideResult.Applied;
    }

    public HideResult UnhideAll(IReadOnlyCollection<string> hiddenByUs) => HideResult.Applied;
}
