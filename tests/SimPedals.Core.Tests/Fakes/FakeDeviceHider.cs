using SimPedals.Core.Engine;

namespace SimPedals.Core.Tests.Fakes;

/// <summary>Returns a configurable result and records calls.</summary>
public sealed class FakeDeviceHider : IDeviceHider
{
    public bool IsAvailable { get; set; } = true;
    public HideResult Result { get; set; } = HideResult.Applied;

    public List<(IReadOnlyCollection<string> PreviouslyHidden, IReadOnlyCollection<string> Desired)> ApplyCalls { get; } = [];
    public List<IReadOnlyCollection<string>> UnhideAllCalls { get; } = [];

    public HideResult ApplyHiddenSet(IReadOnlyCollection<string> previouslyHidden, IReadOnlyCollection<string> desired)
    {
        ApplyCalls.Add(([.. previouslyHidden], [.. desired]));
        return Result;
    }

    public HideResult UnhideAll(IReadOnlyCollection<string> hiddenByUs)
    {
        UnhideAllCalls.Add([.. hiddenByUs]);
        return Result;
    }
}
