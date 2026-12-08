using SimPedals.App.ViewModels;
using SimPedals.Core.Settings;

namespace SimPedals.App.Lifetime;

/// <summary>Startup loading of the settings with Retry / Exit when a settings file cannot be read (never falls back to defaults).</summary>
public static class SettingsLoader
{
    /// <summary>
    /// Runs <paramref name="factory"/>; on <see cref="SettingsUnavailableException"/> asks Retry / Exit and runs it again
    /// on Retry. Returns null when the user chose Exit. Other exceptions propagate.
    /// </summary>
    public static T? Load<T>(Func<T> factory, IDialogService dialogs) where T : class
    {
        ArgumentNullException.ThrowIfNull(factory);
        ArgumentNullException.ThrowIfNull(dialogs);
        while (true)
        {
            try
            {
                return factory();
            }
            catch (SettingsUnavailableException e)
            {
                if (!dialogs.AskRetrySettingsUnavailable(e.Path)) return null;
            }
        }
    }
}
