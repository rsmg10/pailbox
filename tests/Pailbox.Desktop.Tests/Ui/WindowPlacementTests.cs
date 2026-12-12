using Avalonia;
using Pailbox.Desktop.Views;
using Shouldly;

namespace Pailbox.Desktop.Tests.Ui;

public class WindowPlacementTests
{
    [Fact]
    public void A_window_taller_than_a_768px_screen_shrinks_so_its_title_bar_stays_on_screen()
    {
        // 1366x768 laptop, taskbar takes 48 px at the bottom.
        var (size, position) = WindowPlacement.Fit(new Size(1320, 820), new PixelRect(0, 0, 1366, 720), scaling: 1);

        size.Height.ShouldBeLessThanOrEqualTo(720);
        size.Width.ShouldBe(1320);
        position.Y.ShouldBeGreaterThanOrEqualTo(0);
        (position.Y + size.Height).ShouldBeLessThanOrEqualTo(720);
        position.X.ShouldBe(23); // still centred horizontally
    }

    [Fact]
    public void Fit_works_in_device_pixels_on_scaled_screens()
    {
        // 1920x1080 at 150 %: 1280x720 logical, taskbar 72 px physical.
        var (size, position) = WindowPlacement.Fit(new Size(1320, 820), new PixelRect(0, 0, 1920, 1008), scaling: 1.5);

        (size.Width * 1.5).ShouldBeLessThanOrEqualTo(1920);
        (size.Height * 1.5).ShouldBeLessThanOrEqualTo(1008);
        position.X.ShouldBeGreaterThanOrEqualTo(0);
        position.Y.ShouldBeGreaterThanOrEqualTo(0);
    }

    [Fact]
    public void A_window_that_fits_keeps_its_size_and_is_centred_on_a_second_monitor()
    {
        var (size, position) = WindowPlacement.Fit(new Size(1320, 820), new PixelRect(1920, 0, 2560, 1400), scaling: 1);

        size.ShouldBe(new Size(1320, 820));
        // Centred including the 40 px allowed for the title bar: (1400 - 860) / 2.
        position.ShouldBe(new PixelPoint(2540, 270));
    }
}
