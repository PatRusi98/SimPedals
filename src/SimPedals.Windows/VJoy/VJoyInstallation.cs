using System.Diagnostics;
using Microsoft.Win32;

namespace SimPedals.Windows.VJoy;

/// <summary>One entry of the Windows "Uninstall" registry key.</summary>
internal readonly record struct UninstallEntry(string? DisplayName, string? InstallLocation);

/// <summary>
/// Finds vJoy's files: in the install location of the vJoy uninstall registry entry (<c>DisplayName</c> starts with
/// "vJoy"), else in <see cref="DefaultDirectory"/>.
/// </summary>
internal static class VJoyInstallation
{
    public const string DefaultDirectory = @"C:\Program Files\vJoy";

    /// <summary>Relative to the install directory.</summary>
    public const string InterfaceDll = @"x64\vJoyInterface.dll";

    /// <summary>Relative to the install directory.</summary>
    public const string ConfigExe = @"x64\vJoyConfig.exe";

    private const string UninstallKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";

    /// <summary>Full path of <paramref name="relativePath"/> in the vJoy installation, or null if vJoy is not found.</summary>
    public static string? Find(string relativePath) => Find(relativePath, ReadUninstallEntries(), File.Exists);

    public static string? Find(string relativePath, IEnumerable<UninstallEntry> entries, Func<string, bool> fileExists) =>
        CandidateDirectories(entries).Select(dir => Path.Combine(dir, relativePath)).FirstOrDefault(fileExists);

    /// <summary>Install locations of vJoy uninstall entries (in registry order), then the default; without duplicates.</summary>
    public static IReadOnlyList<string> CandidateDirectories(IEnumerable<UninstallEntry> entries)
    {
        var fromRegistry = entries
            .Where(e => e.DisplayName?.StartsWith("vJoy", StringComparison.OrdinalIgnoreCase) == true)
            .Select(e => e.InstallLocation?.Trim().TrimEnd('\\'))
            .Where(dir => !string.IsNullOrEmpty(dir))
            .Select(dir => dir!);
        return [.. fromRegistry.Append(DefaultDirectory).Distinct(StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>
    /// Entries under HKLM\...\Uninstall in the 64-bit and 32-bit registry views. Keys that cannot be read are skipped;
    /// never throws.
    /// </summary>
    public static IReadOnlyList<UninstallEntry> ReadUninstallEntries()
    {
        var entries = new List<UninstallEntry>();
        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            try
            {
                using var hive = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
                using var uninstall = hive.OpenSubKey(UninstallKey);
                if (uninstall is null) continue;
                foreach (var name in uninstall.GetSubKeyNames())
                {
                    try
                    {
                        using var app = uninstall.OpenSubKey(name);
                        if (app is null) continue;
                        entries.Add(new(app.GetValue("DisplayName") as string, app.GetValue("InstallLocation") as string));
                    }
                    catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException)
                    {
                        Trace.WriteLine($"SimPedals: skipped uninstall entry {name}: {e.Message}");
                    }
                }
            }
            catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException)
            {
                Trace.WriteLine($"SimPedals: could not read the {view} uninstall key: {e.Message}");
            }
        }
        return entries;
    }
}
