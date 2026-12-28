using FH6Manager.App.Hud;
using Xunit;

namespace FH6Manager.App.Tests;

public sealed class HudPresetManagerTests
{
    [Fact]
    public void DefaultPresetIsRacingClassic()
    {
        var manager = new HudPresetManager(() => new HudSettings(), () => { });
        Assert.Equal("racing-classic", manager.Current.Id);
    }

    [Fact]
    public void SetPresetPersistsOnlyOnChange()
    {
        var settings = new HudSettings();
        var saves = 0;
        var manager = new HudPresetManager(() => settings, () => saves++);

        Assert.True(manager.SetPreset("f1-classic"));
        Assert.Equal("f1-classic", settings.PresetId);
        Assert.Equal("f1-classic", manager.Current.Id);
        Assert.Equal(1, saves);

        Assert.False(manager.SetPreset("F1-CLASSIC"));
        Assert.Equal(1, saves);
    }

    [Fact]
    public void UnknownPresetFallsBackToDefault()
    {
        var manager = new HudPresetManager(() => new HudSettings(), () => { });

        Assert.True(manager.SetPreset("does-not-exist"));
        Assert.Equal("racing-classic", manager.Current.Id);
    }

    [Fact]
    public void AeroCurvePresetResolvesAndUsesCalibratedDefaultBackdrop()
    {
        var settings = new HudSettings();
        var manager = new HudPresetManager(() => settings, () => { });

        Assert.True(manager.SetPreset("aero-curve"));
        Assert.Equal("aero-curve", manager.Current.Id);
        Assert.Equal("流光弧影", manager.Current.Name);
        Assert.Equal(0.78, settings.Current.BackdropOpacity, 3);
    }
}
