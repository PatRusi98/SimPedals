using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using SimPedals.Core.Processing;

namespace SimPedals.Core.Settings;

/// <summary>
/// JSON persistence: <c>global.json</c> and <c>profiles\&lt;guid&gt;.json</c> under <see cref="Directory"/>.
/// Prefers <c>&lt;exeDir&gt;\Settings</c>, falling back to <c>&lt;localAppData&gt;\SimPedals</c> when not writable.
/// Corrupt or newer-schema files are renamed to <c>*.bad-&lt;timestamp&gt;.json</c> and defaults are used.
/// </summary>
public sealed class SettingsStore
{
    private static readonly JsonSerializerOptions Options = CreateOptions();

    private readonly string _profilesDirectory;

    public string Directory { get; }
    public bool UsedFallback { get; }

    public SettingsStore(string exeDirectory, string localAppDataDirectory)
    {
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
            if (g is null || g.SchemaVersion > GlobalSettings.CurrentSchemaVersion
                || g.Devices is null || g.Groups is null || g.HiddenByUs is null)
                throw new JsonException("Invalid or newer global settings.");
            return g;
        }
        catch (Exception e) when (e is JsonException or NotSupportedException or InvalidOperationException)
        {
            BackupCorrupt(path);
            return new GlobalSettings();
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
                result.Add(p);
            }
            catch (Exception e) when (e is JsonException or NotSupportedException or InvalidOperationException)
            {
                BackupCorrupt(file);
            }
        }
        return result;
    }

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

    private static void BackupCorrupt(string path)
    {
        var stamp = DateTime.Now.ToString("yyyyMMddHHmmssfff", CultureInfo.InvariantCulture);
        var backup = Path.Combine(Path.GetDirectoryName(path)!, $"{Path.GetFileNameWithoutExtension(path)}.bad-{stamp}.json");
        File.Move(path, backup, overwrite: true);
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
                    case "rawmin": rawMin = prop.Value.GetInt32(); break;
                    case "rawmax": rawMax = prop.Value.GetInt32(); break;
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
