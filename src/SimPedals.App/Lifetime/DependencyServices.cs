using System.Diagnostics;
using System.Net.Http;
using SimPedals.App.ViewModels;
using SimPedals.Core.Engine;
using SimPedals.Core.Mapping;
using SimPedals.Core.Model;
using SimPedals.Windows.Dependencies;
using SimPedals.Windows.Hid;
using SimPedals.Windows.HidHide;
using SimPedals.Windows.VJoy;

namespace SimPedals.App.Lifetime;

/// <summary>
/// The Devices window's access to the machine. The running engine and session keep the vJoy output and hider they were
/// composed with (null objects when a dependency was missing at start), so a dependency installed while SimPedals runs
/// is detected and shown, but only used after SimPedals is restarted.
/// </summary>
public sealed class DependencyServices : IDependencyServices
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMinutes(10) };

    private readonly string _exePath;
    private readonly HidInput _input;
    private readonly OutputEngine _engine;
    private readonly ConfigurationSession _session;
    private readonly VJoyOutput? _liveVJoy;
    private readonly DependencyInstaller _installer;

    public DependencyServices(string exePath, HidInput input, OutputEngine engine, ConfigurationSession session, VJoyOutput? liveVJoy)
    {
        _exePath = exePath ?? throw new ArgumentNullException(nameof(exePath));
        _input = input ?? throw new ArgumentNullException(nameof(input));
        _engine = engine ?? throw new ArgumentNullException(nameof(engine));
        _session = session ?? throw new ArgumentNullException(nameof(session));
        _liveVJoy = liveVJoy;
        _installer = new DependencyInstaller(Http, Path.Combine(Path.GetTempPath(), "SimPedals-install"));
    }

    public bool IsVJoyLive => _liveVJoy is not null;

    public DependencyState DetectVJoy()
    {
        var probe = VJoyOutput.TryCreate(out _);
        var version = probe?.DriverVersion;
        return new(DependencyStatuses.ForVJoy(probe is not null, probe?.IsAvailable == true, version), version);
    }

    public DependencyState DetectHidHide() =>
        new(DependencyStatuses.ForHidHide(HidHideCli.TryCreate(_exePath) is not null), null);

    public Task<InstallOutcome> InstallAsync(PinnedInstaller installer, IProgress<double>? progress, CancellationToken ct) =>
        _installer.InstallAsync(installer, progress, ct);

    /// <summary>
    /// Releases the engine's vJoy devices (safe values, relinquish) before <paramref name="configure"/> runs, because
    /// vJoyConfig recreates them; on success calls <paramref name="resetCache"/>; in every case (also when
    /// <paramref name="configure"/> throws) calls <paramref name="reapply"/>, which must apply the saved configuration so
    /// the engine acquires the devices again.
    /// </summary>
    internal static async Task<bool> ReconfigureAsync(OutputEngine engine, Func<Task<bool>> configure, Action resetCache, Action reapply)
    {
        engine.Release();
        try
        {
            bool configured = await configure().ConfigureAwait(false);
            // vJoy now has the axes: forget what the output cached about the old layout.
            if (configured) resetCache();
            return configured;
        }
        finally
        {
            reapply();
        }
    }

    /// <summary>Runs <paramref name="ensureAxes"/> for vJoy devices 1..<paramref name="count"/> in order; stops at the first failure.</summary>
    internal static async Task<bool> ConfigureDevicesAsync(int count, Func<uint, Task<bool>> ensureAxes)
    {
        for (uint id = 1; id <= count; id++)
        {
            if (!await ensureAxes(id).ConfigureAwait(false)) return false;
        }
        return true;
    }

    /// <summary>
    /// vJoy device 1, plus every further device the saved profile maps axes to (more than 8 axes), gets all 8 axes.
    /// A device that already has them is left alone (no UAC prompt).
    /// </summary>
    public Task<bool> ConfigureVJoyAsync() => ReconfigureAsync(
        _engine,
        () => ConfigureDevicesAsync(
            Math.Max(1, VJoyAssigner.RequiredVJoyDevices(_session.SavedProfile)),
            id => VJoyConfigurator.EnsureAxesAsync(id, Enum.GetValues<VJoyAxis>())),
        () => _liveVJoy?.ResetCache(),
        () => _engine.Apply(_session.SavedGlobal, _session.SavedProfile));

    public string CreateReport(DeviceInfo device) => DeviceReport.ToJson(device, _input.GetDevicePath(device.Key) ?? "");

    public void OpenManualPage(string url)
    {
        // Only the pinned download pages of the manifest are ever opened, and only over https.
        bool pinned = new[] { DependencyManifest.VJoy.ManualPage, DependencyManifest.HidHide.ManualPage }.Contains(url, StringComparer.Ordinal);
        if (!pinned || !Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps) return;
        try
        {
            Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            Trace.WriteLine($"SimPedals: could not open {uri}: {e.Message}");
        }
    }
}
