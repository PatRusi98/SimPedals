using System.Diagnostics;
using SimPedals.Core.Model;

namespace SimPedals.Windows.VJoy;

/// <summary>Configures vJoy devices by running vJoyConfig.exe elevated (one UAC prompt).</summary>
/// <remarks>
/// Command line: <c>vJoyConfig.exe &lt;id&gt; -f -a x y z rx ry rz sl0 sl1</c> (<c>-f</c> recreates the device with
/// exactly the listed axes). This syntax is from the vJoy 2.x documentation and still has to be verified against
/// the installed vJoy version. Buttons and POV hats of the device are not preserved; SimPedals only feeds axes.
/// </remarks>
public static class VJoyConfigurator
{
    /// <summary>Highest vJoy device id.</summary>
    public const uint MaxDeviceId = 16;

    /// <summary>
    /// Makes sure vJoy device <paramref name="deviceId"/> has <paramref name="axes"/>. If the driver is loaded and
    /// every axis already exists, nothing runs (no UAC prompt); otherwise the device is configured with the wanted
    /// axes plus the axes it already has. Returns false if vJoyConfig.exe is not found, the UAC prompt is declined,
    /// or it fails (non-zero exit code). After success call <see cref="VJoyOutput.ResetCache"/> on any live output.
    /// Loading the DLL, querying the driver and waiting for vJoyConfig all happen off the calling (UI) thread.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="deviceId"/> is not 1..16 (via the task).</exception>
    public static Task<bool> EnsureAxesAsync(uint deviceId, IEnumerable<VJoyAxis> axes) => Task.Run(() =>
    {
        var output = VJoyOutput.TryCreate(out _);
        Func<VJoyTarget, bool>? axisExists = output is { IsAvailable: true } ? output.AxisExists : null;
        return EnsureAxesAsync(deviceId, axes, () => VJoyInstallation.Find(VJoyInstallation.ConfigExe), axisExists, Elevation.RunElevatedAsync);
    });

    /// <param name="axisExists">Asks the driver whether an axis exists; null when the driver is not loaded.</param>
    internal static async Task<bool> EnsureAxesAsync(
        uint deviceId,
        IEnumerable<VJoyAxis> axes,
        Func<string?> findConfigExe,
        Func<VJoyTarget, bool>? axisExists,
        Func<string, string, Task<int?>> runElevated)
    {
        ArgumentOutOfRangeException.ThrowIfZero(deviceId);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(deviceId, MaxDeviceId);
        ArgumentNullException.ThrowIfNull(axes);

        var wanted = axes.ToHashSet();
        try
        {
            if (wanted.Count == 0) return true;

            // Driver queries and the registry/file lookup are blocking calls: keep them off the caller's thread.
            var lookup = await Task.Run<(bool Done, string? Exe)>(() =>
            {
                if (axisExists is not null)
                {
                    var existing = Enum.GetValues<VJoyAxis>().Where(a => axisExists(new VJoyTarget(deviceId, a))).ToList();
                    if (wanted.IsSubsetOf(existing)) return (Done: true, Exe: null);
                    wanted.UnionWith(existing);
                }
                return (Done: false, Exe: findConfigExe());
            }).ConfigureAwait(false);

            if (lookup.Done) return true;
            if (lookup.Exe is not { } exe) return false;
            return await runElevated(exe, BuildArguments(deviceId, wanted)).ConfigureAwait(false) == 0;
        }
        catch (Exception e)
        {
            Trace.WriteLine($"SimPedals: configuring vJoy device {deviceId} failed: {e.Message}");
            return false;
        }
    }

    /// <summary><c>&lt;id&gt; -f -a &lt;axes in HID order, lower case&gt;</c>, e.g. <c>1 -f -a x y z rx ry rz sl0 sl1</c>.</summary>
    internal static string BuildArguments(uint deviceId, IEnumerable<VJoyAxis> axes) =>
        $"{deviceId} -f -a {string.Join(' ', axes.Distinct().Order().Select(a => a.ToString().ToLowerInvariant()))}";
}
