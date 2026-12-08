namespace SimPedals.App.ViewModels;

/// <summary>Installation state of vJoy or HidHide, shown in the top bar.</summary>
public enum DependencyStatus { NotInstalled, TooOld, Installed }

public static class DependencyStatuses
{
    /// <summary>Oldest vJoy driver version SimPedals accepts.</summary>
    public static Version MinimumVJoyVersion => SimPedals.Windows.Dependencies.DependencyManifest.VJoy.MinimumVersion;

    /// <param name="found">vJoyInterface.dll was found and loaded.</param>
    /// <param name="enabled">The vJoy driver reports itself enabled.</param>
    /// <param name="driverVersion">Driver version, or null if the driver did not report one (then it is accepted).</param>
    public static DependencyStatus ForVJoy(bool found, bool enabled, Version? driverVersion)
    {
        if (!found || !enabled) return DependencyStatus.NotInstalled;
        return driverVersion is not null && driverVersion < MinimumVJoyVersion ? DependencyStatus.TooOld : DependencyStatus.Installed;
    }

    /// <param name="found">HidHideCLI.exe was found.</param>
    public static DependencyStatus ForHidHide(bool found) => found ? DependencyStatus.Installed : DependencyStatus.NotInstalled;
}
