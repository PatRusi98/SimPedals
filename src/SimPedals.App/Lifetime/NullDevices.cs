using SimPedals.Core.Engine;
using SimPedals.Core.Model;

namespace SimPedals.App.Lifetime;

/// <summary>Stands in for vJoy when it is not installed: never available, does nothing.</summary>
public sealed class NullVJoyOutput : IVJoyOutput
{
    public static NullVJoyOutput Instance { get; } = new();

    private NullVJoyOutput() { }

    public bool IsAvailable => false;

    public bool Acquire(uint deviceId) => false;

    public bool SetAxis(VJoyTarget target, double output) => false;

    public void Relinquish(uint deviceId) { }
}

/// <summary>Stands in for HidHide when it is not installed: every change reports <see cref="HideResult.NotInstalled"/>.</summary>
public sealed class NullDeviceHider : IDeviceHider
{
    public static NullDeviceHider Instance { get; } = new();

    private NullDeviceHider() { }

    public bool IsAvailable => false;

    public HideResult ApplyHiddenSet(IReadOnlyCollection<string> previouslyHidden, IReadOnlyCollection<string> desired, bool forceRegister) =>
        HideResult.NotInstalled;

    public HideResult UnhideAll(IReadOnlyCollection<string> hiddenByUs) => HideResult.NotInstalled;
}
