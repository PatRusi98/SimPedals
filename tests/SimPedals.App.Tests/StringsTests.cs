using System.Collections;
using System.Globalization;
using System.Reflection;
using SimPedals.App.Resources;
using SimPedals.App.Tray;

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

    [Fact]
    public void EditorTexts()
    {
        Assert.Equal("Drag points · double-click to add/remove · presets: Linear · Progressive · Degressive · S-curve", Strings.CurveHint);
        Assert.Equal(["Linear", "Progressive", "Degressive", "S-curve"],
            [Strings.PresetLinear, Strings.PresetProgressive, Strings.PresetDegressive, Strings.PresetSCurve]);
        Assert.Equal(["Range", "Raw now", "Raw min", "Raw max", "Output now", "Set min", "Set max"],
            [Strings.RangeTitle, Strings.RawNow, Strings.RawMin, Strings.RawMax, Strings.OutputNow, Strings.SetMin, Strings.SetMax]);
    }

    [Fact]
    public void TrayToolTip_ShowsTheActiveProfile_WithinTheNotifyIconLimit()
    {
        Assert.Equal("SimPedals – {0}", Strings.TrayToolTipFormat);
        Assert.Equal("SimPedals – Default ★", TrayIcon.ToolTipText("Default ★"));
        Assert.Equal(127, TrayIcon.ToolTipText(new string('x', 300)).Length);
    }

    [Fact]
    public void DevicesWindowTexts()
    {
        Assert.Equal("Use in games via SimPedals", Strings.UseInGames);
        Assert.Equal("(none)", Strings.GroupNone);
        Assert.Equal("New group…", Strings.GroupNew);
        Assert.Equal("👁", Strings.AxisVisibleGlyph);
        Assert.Equal("Export device report", Strings.ExportReport);
        Assert.Equal(["Install", "Download manually", "Configure vJoy"], [Strings.Install, Strings.DownloadManually, Strings.ConfigureVJoy]);
    }
}
