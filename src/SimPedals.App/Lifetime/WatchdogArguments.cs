using System.Globalization;

namespace SimPedals.App.Lifetime;

/// <summary>Command line of the watchdog mode: <c>SimPedals.exe --watchdog &lt;pid&gt;</c>.</summary>
public static class WatchdogArguments
{
    public const string Switch = "--watchdog";

    public static string Format(int parentPid) => $"{Switch} {parentPid.ToString(CultureInfo.InvariantCulture)}";

    /// <summary>True when <paramref name="args"/> is exactly <c>--watchdog &lt;positive pid&gt;</c>.</summary>
    public static bool TryParse(IReadOnlyList<string> args, out int parentPid)
    {
        parentPid = 0;
        return args is [var flag, var pid]
            && string.Equals(flag, Switch, StringComparison.OrdinalIgnoreCase)
            && int.TryParse(pid, NumberStyles.None, CultureInfo.InvariantCulture, out parentPid)
            && parentPid > 0;
    }
}
