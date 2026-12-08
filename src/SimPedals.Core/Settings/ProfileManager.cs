using System.Collections.Immutable;

namespace SimPedals.Core.Settings;

/// <summary>Creates, edits and persists profiles and tracks the default one (stored in global.json).</summary>
public sealed class ProfileManager
{
    private readonly SettingsStore _store;
    private readonly List<Profile> _profiles;
    private Guid _defaultId;

    public ProfileManager(SettingsStore store)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _profiles = [.. _store.LoadProfiles()];
        _defaultId = _store.LoadGlobal().DefaultProfileId;

        if (_profiles.Count == 0)
        {
            var first = new Profile(Guid.NewGuid(), "Default", ImmutableDictionary<string, AxisProfileEntry>.Empty);
            _store.SaveProfile(first);
            _profiles.Add(first);
            SetDefaultCore(first.Id);
        }
        else if (!_profiles.Any(p => p.Id == _defaultId))
        {
            SetDefaultCore(Sorted().First().Id);
        }
    }

    public IReadOnlyList<Profile> Profiles => Sorted();

    public Profile Default => _profiles.First(p => p.Id == _defaultId);

    public Profile Create(string name)
    {
        var profile = new Profile(Guid.NewGuid(), NormalizeName(name), ImmutableDictionary<string, AxisProfileEntry>.Empty);
        _store.SaveProfile(profile);
        _profiles.Add(profile);
        return profile;
    }

    public Profile Duplicate(Guid id, string newName)
    {
        var copy = Get(id) with { Id = Guid.NewGuid(), Name = NormalizeName(newName) };
        _store.SaveProfile(copy);
        _profiles.Add(copy);
        return copy;
    }

    public void Rename(Guid id, string name)
    {
        var renamed = Get(id) with { Name = NormalizeName(name) };
        _store.SaveProfile(renamed);
        Replace(renamed);
    }

    /// <summary>Persists an edited profile (axis tuning/targets) and replaces the in-memory copy.</summary>
    public void Update(Profile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        Get(profile.Id);
        if (profile.Axes is null) throw new ArgumentException("Profile axes must not be null.", nameof(profile));
        var normalized = profile with { Name = NormalizeName(profile.Name) };
        _store.SaveProfile(normalized);
        Replace(normalized);
    }

    public void Delete(Guid id)
    {
        Get(id);
        if (_profiles.Count == 1) throw new InvalidOperationException("The last profile cannot be deleted.");
        _store.DeleteProfile(id);
        _profiles.RemoveAll(p => p.Id == id);
        if (id == _defaultId) SetDefaultCore(Sorted().First().Id);
    }

    public void SetDefault(Guid id)
    {
        Get(id);
        SetDefaultCore(id);
    }

    private void SetDefaultCore(Guid id)
    {
        _defaultId = id;
        // Reload so other global settings changed elsewhere are not overwritten.
        _store.SaveGlobal(_store.LoadGlobal() with { DefaultProfileId = id });
    }

    private Profile Get(Guid id) =>
        _profiles.FirstOrDefault(p => p.Id == id) ?? throw new KeyNotFoundException($"Profile {id} not found.");

    private void Replace(Profile profile) => _profiles[_profiles.FindIndex(p => p.Id == profile.Id)] = profile;

    private List<Profile> Sorted() => [.. _profiles.OrderBy(p => p.Name, StringComparer.Ordinal)];

    private static string NormalizeName(string name)
    {
        var trimmed = name?.Trim();
        if (string.IsNullOrEmpty(trimmed)) throw new ArgumentException("Profile name must not be empty.", nameof(name));
        return trimmed;
    }
}
