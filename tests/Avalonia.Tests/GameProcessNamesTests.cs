using ManiaMapAnalyzerOverlay.Avalonia.Platform;
using Xunit;

namespace ManiaMapAnalyzerOverlay.Avalonia.Tests;

public sealed class GameProcessNamesTests
{
    [Theory]
    [InlineData("Torii")]
    [InlineData("torii")]
    [InlineData("TORII")]
    [InlineData("osu-torii")]
    [InlineData("osu!")]
    [InlineData("osulazer")]
    public void RecognizesExactGameProcessNames(string name)
    {
        Assert.True(GameProcessNames.IsSupported(name));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("ToriiUpdater")]
    [InlineData("ToriiHelper")]
    [InlineData("dotnet")]
    [InlineData("Mania Map Analyzer Overlay")]
    public void DoesNotTreatOtherProcessesAsTheGame(string? name)
    {
        Assert.False(GameProcessNames.IsSupported(name));
    }
}
