using SimPedals.App.Lifetime;

namespace SimPedals.App;

public static class Program
{
    /// <summary>
    /// <c>SimPedals.exe --watchdog-launch|--watchdog &lt;pid&gt; &lt;settings folder&gt;</c> launches or runs the vJoy
    /// watchdog for that process (no UI, no single-instance check; an invalid watchdog command line just exits);
    /// otherwise the app starts, or, if it already runs from this folder, the running instance shows its window.
    /// </summary>
    [STAThread]
    public static int Main(string[] args)
    {
        if (WatchdogArguments.IsWatchdogCommand(args)) return WatchdogMode.Run(args);

        using var instance = new SingleInstance(AppContext.BaseDirectory);
        if (!instance.IsFirstInstance)
        {
            instance.ActivateFirstInstance();
            return 0;
        }

        var app = new App(instance);
        app.InitializeComponent();
        return app.Run();
    }
}
