using System.Diagnostics;
using System.Globalization;

namespace SimPedals.App.Lifetime;

/// <summary>Writes unhandled exceptions to <c>&lt;settings&gt;\logs\crash-&lt;yyyyMMdd-HHmmss&gt;.txt</c>.</summary>
public static class CrashLog
{
    /// <summary>The path written, or null if the log could not be written. Never throws.</summary>
    public static string? Write(string settingsDirectory, Exception error, DateTime now)
    {
        try
        {
            var dir = Path.Combine(settingsDirectory, "logs");
            Directory.CreateDirectory(dir);
            var path = Path.Combine(dir, $"crash-{now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture)}.txt");
            var text = string.Create(CultureInfo.InvariantCulture,
                $"SimPedals {typeof(CrashLog).Assembly.GetName().Version} crashed at {now:O}{Environment.NewLine}" +
                $"{Environment.OSVersion}, .NET {Environment.Version}{Environment.NewLine}{Environment.NewLine}{error}{Environment.NewLine}");
            File.AppendAllText(path, text);
            return path;
        }
        catch (Exception e)
        {
            Trace.WriteLine($"SimPedals: could not write the crash log: {e.Message}");
            return null;
        }
    }
}
