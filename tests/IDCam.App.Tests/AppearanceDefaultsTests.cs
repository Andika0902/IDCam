using IDCam.Core.Settings;
using Xunit;

namespace IDCam.App.Tests;

public class AppearanceDefaultsTests
{
    [Fact]
    public void Default_ui_scale_maps_to_a_neutral_factor_so_the_layout_is_unchanged_on_first_run()
        => Assert.Equal(1.0, UiScale.ToFactor(new AppSettings().UiScalePercent), 6);

    [Fact]
    public void Scale_range_is_from_0_8_to_1_2()
    {
        Assert.Equal(0.8, UiScale.ToFactor(0), 6);
        Assert.Equal(1.2, UiScale.ToFactor(100), 6);
    }
}
