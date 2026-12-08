using SimPedals.App.Lifetime;
using SimPedals.App.Tests.Fakes;
using SimPedals.Core.Settings;

namespace SimPedals.App.Tests;

public sealed class SettingsLoaderTests
{
    private readonly FakeDialogService _dialogs = new();

    [Fact]
    public void Load_Succeeds_WithoutAsking()
    {
        var result = SettingsLoader.Load(() => "loaded", _dialogs);

        Assert.Equal("loaded", result);
        Assert.Empty(_dialogs.SettingsUnavailablePaths);
    }

    [Fact]
    public void Load_Unavailable_Retry_CallsFactoryAgain()
    {
        int calls = 0;
        _dialogs.RetryAnswers.Enqueue(true);

        var result = SettingsLoader.Load(() => ++calls == 1 ? throw new SettingsUnavailableException(@"C:\s\global.json") : "loaded", _dialogs);

        Assert.Equal("loaded", result);
        Assert.Equal(2, calls);
        Assert.Equal([@"C:\s\global.json"], _dialogs.SettingsUnavailablePaths);
    }

    [Fact]
    public void Load_Unavailable_Exit_ReturnsNull()
    {
        int calls = 0;
        _dialogs.RetryAnswers.Enqueue(true);
        _dialogs.RetryAnswers.Enqueue(false);

        var result = SettingsLoader.Load<string>(() => { calls++; throw new SettingsUnavailableException("p"); }, _dialogs);

        Assert.Null(result);
        Assert.Equal(2, calls);
        Assert.Equal(2, _dialogs.SettingsUnavailablePaths.Count);
    }

    [Fact]
    public void Load_OtherExceptions_Propagate()
    {
        Assert.Throws<InvalidOperationException>(() => SettingsLoader.Load<string>(() => throw new InvalidOperationException(), _dialogs));
    }
}
