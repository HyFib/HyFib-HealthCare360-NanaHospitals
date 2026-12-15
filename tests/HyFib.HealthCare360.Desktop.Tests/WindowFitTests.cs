using System.Windows;

namespace HyFib.HealthCare360.Desktop.Tests;

/// <summary>
/// On a small screen at 125% or 150% Windows scaling, HC360 Desktop's windows lower their minimum size to the screen's
/// work area, so they never run past the screen's edge; on a usual screen they keep the minimum their layout needs.
/// </summary>
public sealed class WindowFitTests
{
    private static readonly Size MainMin = new(960, 600);

    [Fact]
    public void A_usual_screen_keeps_the_window_as_designed()
    {
        var fitted = WindowFit.Fit(MainMin, new Size(1366, 800), new Size(1920, 1032));

        fitted.ShouldBe(new WindowFit.Fitted(960, 600, 1366, 800));
    }

    [Theory]
    // 1024x768 at 125%: 819 x 614 less the taskbar.
    [InlineData(819.2, 576.0)]
    // 1366x768 at 150%.
    [InlineData(910.67, 480.0)]
    // 1280x720 at 150%.
    [InlineData(853.33, 448.0)]
    // 1024x768 at 150%.
    [InlineData(682.67, 480.0)]
    public void A_small_scaled_screen_lowers_the_minimum_to_the_work_area(double workWidth, double workHeight)
    {
        var fitted = WindowFit.Fit(MainMin, new Size(1366, 800), new Size(workWidth, workHeight));

        fitted.MinWidth.ShouldBeLessThanOrEqualTo(workWidth);
        fitted.MinHeight.ShouldBeLessThanOrEqualTo(workHeight);
        fitted.Width.ShouldBe(workWidth);
        fitted.Height.ShouldBe(workHeight);
    }

    [Fact]
    public void Only_the_side_that_does_not_fit_is_lowered()
    {
        var fitted = WindowFit.Fit(MainMin, new Size(1366, 800), new Size(1024, 560));

        fitted.ShouldBe(new WindowFit.Fitted(960, 560, 1024, 560));
    }

    [Fact]
    public void A_window_smaller_than_the_screen_keeps_its_size()
    {
        var fitted = WindowFit.Fit(new Size(720, 500), new Size(800, 520), new Size(853.33, 448));

        fitted.ShouldBe(new WindowFit.Fitted(720, 448, 800, 448));
    }
}
