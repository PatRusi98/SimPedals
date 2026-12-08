namespace SimPedals.Core.Settings;

/// <summary>
/// A settings file exists but could not be read, or is corrupt and could not be backed up.
/// Nothing may be written over it; the caller should offer Retry/Exit.
/// </summary>
public sealed class SettingsUnavailableException : Exception
{
    public string Path { get; }

    public SettingsUnavailableException(string path, Exception? inner = null)
        : base($"Settings file '{path}' is unavailable.", inner) => Path = path;
}
