using System.Diagnostics;
using SimPedals.Core.Engine;
using SimPedals.Windows.VJoy;

namespace SimPedals.Windows.HidHide;

/// <summary>
/// <see cref="IDeviceHider"/> backed by HidHide's command line tool (<c>HidHideCLI.exe</c>), run elevated with one
/// UAC prompt per change. Calls block until the CLI exits (call from a background thread). Only ids passed as
/// previously hidden are ever unhidden, so entries the user made in HidHide are left alone.
/// The CLI syntax in <see cref="BuildApplyArguments"/> / <see cref="BuildUnhideArguments"/> was verified against
/// HidHide 1.5.230 (<c>HidHideCLI --help</c>, and an end-to-end hide/whitelist run on 2026-12-08).
/// </summary>
public sealed class HidHideCli : IDeviceHider
{
    public const string DefaultDirectory = @"C:\Program Files\Nefarius Software Solutions\HidHide";

    /// <summary>Relative to the install directory.</summary>
    public const string CliExe = @"x64\HidHideCLI.exe";

    private readonly string _cliPath;
    private readonly string _appPath;
    private readonly Func<string, string, int?> _run;

    internal HidHideCli(string cliPath, string appPath, Func<string, string, int?>? run = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(cliPath);
        ArgumentException.ThrowIfNullOrEmpty(appPath);
        _cliPath = cliPath;
        _appPath = appPath;
        _run = run ?? ((exe, args) => Elevation.RunElevatedAsync(exe, args).GetAwaiter().GetResult());
    }

    /// <summary>The CLI for the installed HidHide, or null if HidHideCLI.exe is not found. <paramref name="appPath"/> is the full path of the running SimPedals.exe.</summary>
    public static HidHideCli? TryCreate(string appPath) =>
        Find() is { } cli ? new HidHideCli(cli, appPath) : null;

    /// <summary>Full path of HidHideCLI.exe via the uninstall registry entry, else the default directory; null if not found. Never throws.</summary>
    public static string? Find() => Find(VJoyInstallation.ReadUninstallEntries(), File.Exists);

    internal static string? Find(IEnumerable<UninstallEntry> entries, Func<string, bool> fileExists) =>
        CandidateDirectories(entries).Select(dir => Path.Combine(dir, CliExe)).FirstOrDefault(fileExists);

    /// <summary>Install locations of HidHide uninstall entries (registry order), then the default; without duplicates.</summary>
    internal static IReadOnlyList<string> CandidateDirectories(IEnumerable<UninstallEntry> entries)
    {
        var fromRegistry = entries
            .Where(e => e.DisplayName?.StartsWith("HidHide", StringComparison.OrdinalIgnoreCase) == true)
            .Select(e => e.InstallLocation?.Trim().TrimEnd('\\'))
            .Where(dir => !string.IsNullOrEmpty(dir))
            .Select(dir => dir!);
        return [.. fromRegistry.Append(DefaultDirectory).Distinct(StringComparer.OrdinalIgnoreCase)];
    }

    public bool IsAvailable => true; // an instance exists only when the CLI was found

    public HideResult ApplyHiddenSet(IReadOnlyCollection<string> previouslyHidden, IReadOnlyCollection<string> desired, bool forceRegister)
    {
        ArgumentNullException.ThrowIfNull(previouslyHidden);
        ArgumentNullException.ThrowIfNull(desired);
        if (!forceRegister && previouslyHidden.ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(desired)) return HideResult.Unchanged;
        return Run(() => BuildApplyArguments(previouslyHidden, desired, _appPath));
    }

    public HideResult UnhideAll(IReadOnlyCollection<string> hiddenByUs)
    {
        ArgumentNullException.ThrowIfNull(hiddenByUs);
        if (hiddenByUs.Count == 0) return HideResult.Unchanged;
        return Run(() => BuildUnhideArguments(hiddenByUs));
    }

    private HideResult Run(Func<string> buildArguments)
    {
        try
        {
            var exitCode = _run(_cliPath, buildArguments());
            return exitCode switch
            {
                null => HideResult.Declined,
                0 => HideResult.Applied,
                _ => HideResult.Failed,
            };
        }
        catch (Exception e)
        {
            Trace.WriteLine($"SimPedals: HidHide call failed: {e.Message}");
            return HideResult.Failed;
        }
    }

    /// <summary>
    /// Arguments for one invocation: registers the app, hides ids that are desired but not hidden yet, unhides ids that
    /// were hidden but are no longer desired, and turns cloaking on. The single place that knows the CLI syntax.
    /// </summary>
    /// <exception cref="ArgumentException">A value contains a double quote or a control character.</exception>
    public static string BuildApplyArguments(IReadOnlyCollection<string> currentlyHidden, IReadOnlyCollection<string> desired, string appPath)
    {
        ArgumentNullException.ThrowIfNull(currentlyHidden);
        ArgumentNullException.ThrowIfNull(desired);
        var parts = new List<string> { Option("--app-reg", appPath) };
        parts.AddRange(desired.Except(currentlyHidden, StringComparer.OrdinalIgnoreCase).Select(id => Option("--dev-hide", id)));
        parts.AddRange(currentlyHidden.Except(desired, StringComparer.OrdinalIgnoreCase).Select(id => Option("--dev-unhide", id)));
        parts.Add("--cloak-on");
        return string.Join(' ', parts);
    }

    /// <summary>Arguments that unhide every given id.</summary>
    /// <exception cref="ArgumentException">A value contains a double quote or a control character.</exception>
    public static string BuildUnhideArguments(IReadOnlyCollection<string> hiddenByUs)
    {
        ArgumentNullException.ThrowIfNull(hiddenByUs);
        return string.Join(' ', hiddenByUs.Select(id => Option("--dev-unhide", id)));
    }

    private static string Option(string name, string value)
    {
        ArgumentException.ThrowIfNullOrEmpty(value);
        if (value.Any(c => c == '"' || char.IsControl(c)))
        {
            throw new ArgumentException("Value contains a double quote or a control character.", nameof(value));
        }
        // A trailing backslash would escape the closing quote; double it.
        var trailing = value.Length - value.TrimEnd('\\').Length;
        return $"{name} \"{value}{new string('\\', trailing)}\"";
    }
}
