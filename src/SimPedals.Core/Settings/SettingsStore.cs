using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using SimPedals.Core.Processing;

namespace SimPedals.Core.Settings;

/// <summary>
/// JSON persistence: <c>global.json</c> and <c>profiles\&lt;guid&gt;.json</c> under <see cref="Directory"/>.
/// Prefers <c>&lt;exeDir&gt;\Settings</c>, falling back to <c>&lt;localAppData&gt;\SimPedals</c> when not writable.
/// Corrupt or newer-schema files are renamed to <c>*.bad-&lt;timestamp&gt;.json</c> and defaults are used.
/// Files that exist but cannot be read (or backed up) throw <see cref="SettingsUnavailableException"/>.
/// </summary>
public sealed class SettingsStore
{
    private static readonly JsonSerializerOptions Options = CreateOptions();

    private readonly string _profilesDirectory;
    private readonly Func<DateTime> _clock;

    public string Directory { get; }
    public bool UsedFallback { get; }

    public SettingsStore(string exeDirectory, string localAppDataDirectory, Func<DateTime>? clock = null)
    {
        _clock = clock ?? (() => DateTime.Now);
        var primary = Path.Combine(exeDirectory, "Settings");
        if (TryPrepare(primary))
        {
            Directory = primary;
        }
        else
        {
            Directory = Path.Combine(localAppDataDirectory, "SimPedals");
            UsedFallback = true;
            System.IO.Directory.CreateDirectory(Path.Combine(Directory, "profiles"));
        }
        _profilesDirectory = Path.Combine(Directory, "profiles");
    }

    private static bool TryPrepare(string dir)
    {
        try
        {
            System.IO.Directory.CreateDirectory(Path.Combine(dir, "profiles"));
            var probe = Path.Combine(dir, $".write-test-{Guid.NewGuid():N}.tmp");
            File.WriteAllText(probe, "");
            File.Delete(probe);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            return false;
        }
    }

    private string GlobalPath => Path.Combine(Directory, "global.json");
    private string ProfilePath(Guid id) => Path.Combine(_profilesDirectory, id.ToString("D") + ".json");

    public GlobalSettings LoadGlobal()
    {
        var path = GlobalPath;
        if (!File.Exists(path)) return new GlobalSettings();
        try
        {
            var g = JsonSerializer.Deserialize<GlobalSettings>(File.ReadAllText(path), Options);
            if (g is null || g.SchemaVersion > GlobalSettings.CurrentSchemaVersion)
                throw new JsonException("Invalid or newer global settings.");
            return Sanitize(g);
        }
        catch (Exception e) when (e is JsonException or NotSupportedException or InvalidOperationException)
        {
            BackupCorrupt(path);
            return new GlobalSettings();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new SettingsUnavailableException(path, e); // exists but unreadable: never fall back to defaults
        }
    }

    public void SaveGlobal(GlobalSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        WriteAtomic(GlobalPath, JsonSerializer.Serialize(settings, Options));
    }

    public IReadOnlyList<Profile> LoadProfiles()
    {
        var result = new List<Profile>();
        foreach (var file in System.IO.Directory.GetFiles(_profilesDirectory, "*.json"))
        {
            // Backups (<guid>.bad-<ts>.json) and foreign files do not have a bare GUID as name.
            if (!Guid.TryParse(Path.GetFileNameWithoutExtension(file), out _)) continue;
            try
            {
                var p = JsonSerializer.Deserialize<Profile>(File.ReadAllText(file), Options);
                if (p is null || p.SchemaVersion > 1 || p.Name is null || p.Axes is null)
                    throw new JsonException("Invalid or newer profile.");
                result.Add(Sanitize(p));
            }
            catch (Exception e) when (e is JsonException or NotSupportedException or InvalidOperationException)
            {
                BackupCorrupt(file);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                throw new SettingsUnavailableException(file, e);
            }
        }
        return result;
    }

    private static Profile Sanitize(Profile p) => p with
    {
        Axes = p.Axes.Where(kv => kv.Value?.Tuning is not null).ToImmutableDictionary(),
    };

    private static GlobalSettings Sanitize(GlobalSettings g) => g with
    {
        Devices = (g.Devices ?? ImmutableDictionary<string, DeviceSettings>.Empty)
            .Where(kv => kv.Value is not null)
            .ToImmutableDictionary(kv => kv.Key, kv => kv.Value with
            {
                Axes = (kv.Value.Axes ?? ImmutableDictionary<string, AxisSettings>.Empty)
                    .Where(a => a.Value is not null).ToImmutableDictionary(),
            }),
        Groups = (g.Groups ?? ImmutableList<DeviceGroup>.Empty).RemoveAll(x => x is null),
        HiddenByUs = (g.HiddenByUs ?? ImmutableList<string>.Empty).RemoveAll(x => x is null),
    };

    public void SaveProfile(Profile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        WriteAtomic(ProfilePath(profile.Id), JsonSerializer.Serialize(profile, Options));
    }

    public void DeleteProfile(Guid id)
    {
        var path = ProfilePath(id);
        if (File.Exists(path)) File.Delete(path);
    }

    /// <summary>
    /// Renames a corrupt file to a unique .bad- name. If that fails the corrupt file stays in place and
    /// <see cref="SettingsUnavailableException"/> is thrown so nothing overwrites it.
    /// </summary>
    private void BackupCorrupt(string path)
    {
        try
        {
            var stamp = _clock().ToString("yyyyMMddHHmmssfff", CultureInfo.InvariantCulture);
            var baseName = Path.Combine(Path.GetDirectoryName(path)!, $"{Path.GetFileNameWithoutExtension(path)}.bad-{stamp}");
            var backup = baseName + ".json";
            for (var i = 1; File.Exists(backup); i++) backup = $"{baseName}-{i}.json";
            File.Move(path, backup, overwrite: false);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new SettingsUnavailableException(path, e);
        }
    }

    private static void WriteAtomic(string path, string content)
    {
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, content);
        File.Move(tmp, path, overwrite: true);
    }

    private static JsonSerializerOptions CreateOptions()
    {
        var o = new JsonSerializerOptions
        {
            WriteIndented = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = true,
        };
        o.Converters.Add(new JsonStringEnumConverter());
        o.Converters.Add(new ResponseCurveConverter());
        o.Converters.Add(new AxisTuningConverter());
        return o;
    }

    /// <summary>Serializes a curve as an array of <c>{x, y}</c> points; invalid curves read as Linear.</summary>
    private sealed class ResponseCurveConverter : JsonConverter<ResponseCurve>
    {
        public override ResponseCurve Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            try
            {
                var points = JsonSerializer.Deserialize<List<CurvePoint>>(ref reader, options);
                return points is null ? ResponseCurve.Linear : ResponseCurve.Create(points);
            }
            catch (Exception e) when (e is JsonException or ArgumentException or InvalidOperationException)
            {
                return ResponseCurve.Linear;
            }
        }

        public override void Write(Utf8JsonWriter writer, ResponseCurve value, JsonSerializerOptions options) =>
            JsonSerializer.Serialize(writer, value.Points, options);
    }

    /// <summary>Reads tuning tolerantly so a missing/null/invalid curve never yields a null <see cref="AxisTuning.Curve"/>.</summary>
    private sealed class AxisTuningConverter : JsonConverter<AxisTuning>
    {
        public override AxisTuning Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            using var doc = JsonDocument.ParseValue(ref reader);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) throw new JsonException("AxisTuning must be an object.");

            int rawMin = 0, rawMax = 0;
            var curve = ResponseCurve.Linear;
            foreach (var prop in root.EnumerateObject())
            {
                switch (prop.Name.ToLowerInvariant())
                {
                    case "rawmin": rawMin = ReadInt(prop.Value); break;
                    case "rawmax": rawMax = ReadInt(prop.Value); break;
                    case "curve":
                        if (prop.Value.ValueKind == JsonValueKind.Array)
                        {
                            try { curve = ResponseCurve.Create(prop.Value.Deserialize<List<CurvePoint>>(options)!); }
                            catch (Exception e) when (e is JsonException or ArgumentException or NullReferenceException) { }
                        }
                        break;
                }
            }
            return new AxisTuning(rawMin, rawMax, curve);
        }

        private static int ReadInt(JsonElement e) =>
            e.ValueKind == JsonValueKind.Number && e.TryGetInt32(out var v) ? v : throw new JsonException("Expected a 32-bit integer.");

        public override void Write(Utf8JsonWriter writer, AxisTuning value, JsonSerializerOptions options)
        {
            writer.WriteStartObject();
            writer.WriteNumber("rawMin", value.RawMin);
            writer.WriteNumber("rawMax", value.RawMax);
            writer.WritePropertyName("curve");
            JsonSerializer.Serialize(writer, value.Curve, options);
            writer.WriteEndObject();
        }
    }
}
