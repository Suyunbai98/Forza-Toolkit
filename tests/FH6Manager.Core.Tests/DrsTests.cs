using FH6Manager.Core.Cars;
using FH6Manager.Core.Telemetry;
using Xunit;

namespace FH6Manager.Core.Tests;

public sealed class DrsTests
{
    [Theory]
    [InlineData("Porsche 911 GT3 RS 23", "2023 Porsche 911 GT3 RS")]
    [InlineData("Porsche Cayman GT3 WTAC 05", "2005 Porsche Cayman GT3 WTAC")]
    [InlineData("Ford Mustang GTD 25", "2025 Ford Mustang GTD")]
    [InlineData("McLaren W1 25", "2025 McLaren W1")]
    public void MatchesCatalogNames(string listName, string catalogName)
    {
        Assert.True(DrsCars.NameMatches(listName, catalogName));
    }

    [Fact]
    public void RejectsDifferentCar()
    {
        Assert.False(DrsCars.NameMatches("Porsche 911 GT3 RS 23", "2020 BMW M3"));
    }

    [Fact]
    public void RequiresBothIdAndName()
    {
        Assert.True(DrsCars.TryMatch(3781, "2023 Porsche 911 GT3 RS", out _));
        Assert.False(DrsCars.TryMatch(3781, "2020 BMW M3", out _));
        Assert.False(DrsCars.TryMatch(9999, "2023 Porsche 911 GT3 RS", out _));
    }

    [Fact]
    public void ActivatesAfterThrottleDelay()
    {
        var evaluator = new DrsEvaluator();
        var car = new DrsCarEntry(3781, "Porsche 911 GT3 RS 23", 200);
        var step = TimeSpan.FromMilliseconds(100);
        var state = default(DrsState);

        for (var i = 0; i < 8; i++)
            state = evaluator.Update(car, "2023 Porsche 911 GT3 RS", 210, 0, 0.9f, step);

        Assert.True(state.Supported);
        Assert.False(state.Active);

        state = evaluator.Update(car, "2023 Porsche 911 GT3 RS", 210, 0, 0.9f, step);
        Assert.True(state.Active);
    }

    [Fact]
    public void BrakeLatchTurnsOffAndRecovers()
    {
        var evaluator = new DrsEvaluator();
        var car = new DrsCarEntry(3781, "Porsche 911 GT3 RS 23", 200);
        var step = TimeSpan.FromMilliseconds(100);
        var state = default(DrsState);

        for (var i = 0; i < 12; i++)
            state = evaluator.Update(car, "2023 Porsche 911 GT3 RS", 210, 0, 0.9f, step);
        Assert.True(state.Active);

        state = evaluator.Update(car, "2023 Porsche 911 GT3 RS", 150, 0.3f, 0.9f, step);
        Assert.False(state.Active);

        for (var i = 0; i < 6; i++)
            state = evaluator.Update(car, "2023 Porsche 911 GT3 RS", 150, 0.3f, 0.9f, step);
        Assert.False(state.Active);

        for (var i = 0; i < 12; i++)
            state = evaluator.Update(car, "2023 Porsche 911 GT3 RS", 210, 0, 0.9f, step);
        Assert.True(state.Active);
    }

    [Fact]
    public void McLarenUses250Threshold()
    {
        var car = new DrsCarEntry(4118, "McLaren W1 25", 250);
        var evaluator = new DrsEvaluator();
        var step = TimeSpan.FromMilliseconds(100);
        var state = default(DrsState);

        for (var i = 0; i < 12; i++)
            state = evaluator.Update(car, "2025 McLaren W1", 220, 0, 0.9f, step);
        Assert.False(state.Active);

        for (var i = 0; i < 12; i++)
            state = evaluator.Update(car, "2025 McLaren W1", 260, 0, 0.9f, step);
        Assert.True(state.Active);
    }
}
