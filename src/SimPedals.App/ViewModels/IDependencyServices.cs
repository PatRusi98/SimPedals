using SimPedals.Core.Model;
using SimPedals.Windows.Dependencies;

namespace SimPedals.App.ViewModels;

/// <summary>Detected state of a dependency; <paramref name="Version"/> is null when unknown (HidHide never reports one).</summary>
public readonly record struct DependencyState(DependencyStatus Status, Version? Version);

/// <summary>Everything the Devices window needs from the machine (installers, vJoy, HidHide, HID); faked in tests.</summary>
public interface IDependencyServices
{
    /// <summary>Looks vJoy up again (a new probe, not the instance the engine uses).</summary>
    DependencyState DetectVJoy();

    DependencyState DetectHidHide();

    /// <summary>The vJoy output the running engine uses is a real one (false = null object until SimPedals restarts).</summary>
    bool IsVJoyLive { get; }

    /// <summary>Downloads, verifies and runs the installer (may show UAC). Blocking parts must not run on the caller's thread.</summary>
    Task<InstallOutcome> InstallAsync(PinnedInstaller installer, IProgress<double>? progress, CancellationToken ct);

    /// <summary>
    /// Makes sure vJoy device 1, and every further device the saved profile maps axes to, has all 8 axes (UAC when one
    /// has to change). The engine releases its vJoy devices first
    /// (vJoyConfig recreates them); on success the vJoy output cache is reset; in every case the saved configuration is
    /// applied again, so the devices are acquired again. False when the configuration failed or was declined.
    /// </summary>
    Task<bool> ConfigureVJoyAsync();

    /// <summary>The JSON device report for a connected device.</summary>
    string CreateReport(DeviceInfo device);

    /// <summary>Opens a pinned https download page in the default browser; anything else is ignored.</summary>
    void OpenManualPage(string url);
}
