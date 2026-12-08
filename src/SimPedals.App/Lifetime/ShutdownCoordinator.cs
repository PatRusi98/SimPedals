using SimPedals.Core.Engine;

namespace SimPedals.App.Lifetime;

/// <summary>
/// Stops the vJoy output on exit or crash: <see cref="OutputEngine.Shutdown"/> sets every fed axis to its safe value and
/// relinquishes the devices. The clean-shutdown marker (which tells the watchdog it has nothing to do) is written only
/// when no <see cref="OutputEngine.Error"/> was raised during that shutdown, so a failed reset is retried by the watchdog.
/// </summary>
public sealed class ShutdownCoordinator
{
    private readonly OutputEngine _engine;
    private readonly Func<bool> _markCleanShutdown;
    private readonly object _gate = new();
    private bool? _clean;

    /// <param name="markCleanShutdown">Writes the clean-shutdown marker (e.g. <c>SafeStateFile.MarkCleanShutdown</c>).</param>
    public ShutdownCoordinator(OutputEngine engine, Func<bool> markCleanShutdown)
    {
        _engine = engine ?? throw new ArgumentNullException(nameof(engine));
        _markCleanShutdown = markCleanShutdown ?? throw new ArgumentNullException(nameof(markCleanShutdown));
    }

    /// <summary>Shuts the engine down once; later calls return the first result. True if it was clean (marker written).</summary>
    public bool Shutdown()
    {
        lock (_gate)
        {
            if (_clean is { } done) return done;

            int errors = 0;
            void Count(Exception _) => Interlocked.Increment(ref errors);
            _engine.Error += Count;
            try
            {
                _engine.Shutdown();
            }
            finally
            {
                _engine.Error -= Count;
            }

            bool clean = Volatile.Read(ref errors) == 0;
            if (clean) _markCleanShutdown();
            _clean = clean;
            return clean;
        }
    }
}
