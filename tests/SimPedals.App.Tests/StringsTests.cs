using System.Collections;
using System.Globalization;
using System.Reflection;
using SimPedals.App.Resources;

namespace SimPedals.App.Tests;

public sealed class StringsTests
{
    /// <summary>Strings.Designer.cs is checked in: it must match Strings.resx (regenerate it when this fails).</summary>
    [Fact]
    public void DesignerMatchesResx()
    {
        var resourceKeys = Strings.ResourceManager.GetResourceSet(CultureInfo.InvariantCulture, createIfNotExists: true, tryParents: true)!
            .Cast<DictionaryEntry>().Select(e => (string)e.Key).Order(StringComparer.Ordinal);
        var properties = typeof(Strings).GetProperties(BindingFlags.Public | BindingFlags.Static)
            .Where(p => p.PropertyType == typeof(string)).Select(p => p.Name).Order(StringComparer.Ordinal);

        Assert.Equal(resourceKeys, properties);
    }

    [Fact]
    public void TopBarTexts()
    {
        Assert.Equal("💾 Save", Strings.Save);
        Assert.Equal("● unsaved changes", Strings.UnsavedChanges);
        Assert.Equal("⚙ Devices", Strings.Devices);
        Assert.Equal("Rename…", Strings.MenuRename);
        Assert.Equal("Duplicate", Strings.MenuDuplicate);
        Assert.Equal("Set as default ★", Strings.MenuSetDefault);
        Assert.Equal("Delete…", Strings.MenuDelete);
        Assert.Equal("New profile…", Strings.MenuNewProfile);
    }
}
