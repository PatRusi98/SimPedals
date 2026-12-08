namespace SimPedals.App.Lifetime;

/// <summary>Runs the shutdown steps of the app so that one failing step cannot skip the later ones (e.g. the tray icon).</summary>
internal static class ExitCleanup
{
    /// <summary>Runs every step in order, also after a step threw; then throws the failures as one <see cref="AggregateException"/>.</summary>
    public static void RunAll(params Action[] steps)
    {
        List<Exception>? errors = null;
        foreach (var step in steps)
        {
            try
            {
                step();
            }
            catch (Exception e)
            {
                (errors ??= []).Add(e);
            }
        }
        if (errors is not null) throw new AggregateException("Shutting SimPedals down failed.", errors);
    }
}
