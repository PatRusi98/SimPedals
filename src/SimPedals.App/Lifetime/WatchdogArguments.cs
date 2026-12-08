using System.Diagnostics.CodeAnalysis;
using System.Globalization;

namespace SimPedals.App.Lifetime;

/// <summary>The two watchdog processes (see <see cref="WatchdogMode"/>).</summary>
public enum WatchdogCommand
{
    /// <summary><c>--watchdog-launch</c>: starts the <see cref="Watch"/> process and exits at once.</summary>
    Launch,

    /// <summary><c>--watchdog</c>: waits for the app to exit and restores the safe vJoy values if needed.</summary>
    Watch,
}

/// <summary>
/// Command line of the watchdog modes: <c>SimPedals.exe --watchdog-launch|--watchdog &lt;app pid&gt; &lt;settings folder&gt;</c>.
/// The folder is the one the app resolved and writes its safe-state files to; the watchdog never resolves it itself.
/// </summary>
public static class WatchdogArguments
{
    public const string LaunchSwitch = "--watchdog-launch";
    public const string WatchSwitch = "--watchdog";

    /// <summary>The first argument is one of the watchdog switches (whether or not the rest is valid).</summary>
    public static bool IsWatchdogCommand(IReadOnlyList<string> args) => args is [var first, ..] && SwitchOf(first) is not null;

    /// <summary>The arguments, one element each (for <c>ProcessStartInfo.ArgumentList</c>; no quoting needed).</summary>
    public static string[] Build(WatchdogCommand command, int parentPid, string settingsDirectory) =>
        [command == WatchdogCommand.Launch ? LaunchSwitch : WatchSwitch, parentPid.ToString(CultureInfo.InvariantCulture), settingsDirectory];

    /// <summary>
    /// True when <paramref name="args"/> is exactly a switch, a positive pid and a fully qualified path of an existing folder.
    /// </summary>
    public static bool TryParse(
        IReadOnlyList<string> args,
        out WatchdogCommand command,
        out int parentPid,
        [NotNullWhen(true)] out string? settingsDirectory)
    {
        command = default;
        parentPid = 0;
        settingsDirectory = null;
        if (args is not [var flag, var pid, var directory] || SwitchOf(flag) is not { } parsed) return false;
        if (!int.TryParse(pid, NumberStyles.None, CultureInfo.InvariantCulture, out parentPid) || parentPid <= 0) return false;
        if (!Path.IsPathFullyQualified(directory) || !Directory.Exists(directory)) return false;

        command = parsed;
        settingsDirectory = directory;
        return true;
    }

    private static WatchdogCommand? SwitchOf(string arg) =>
        string.Equals(arg, LaunchSwitch, StringComparison.OrdinalIgnoreCase) ? WatchdogCommand.Launch
        : string.Equals(arg, WatchSwitch, StringComparison.OrdinalIgnoreCase) ? WatchdogCommand.Watch
        : null;
}
