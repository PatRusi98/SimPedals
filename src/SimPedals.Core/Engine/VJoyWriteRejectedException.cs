using SimPedals.Core.Model;

namespace SimPedals.Core.Engine;

/// <summary>Reported through <see cref="OutputEngine.Error"/> when <see cref="IVJoyOutput.SetAxis"/> returned false.</summary>
public sealed class VJoyWriteRejectedException : Exception
{
    public VJoyWriteRejectedException(VJoyTarget target)
        : base($"vJoy rejected the value for device {target.DeviceId}, axis {target.Axis}.")
    {
        Target = target;
    }

    public VJoyTarget Target { get; }
}
