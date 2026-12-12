using Avalonia;

namespace Pailbox.Desktop.Views;

/// <summary>Keeps a window, title bar included, inside a screen's working area.</summary>
public static class WindowPlacement
{
    /// <summary>Room (in logical pixels) for the OS title bar and borders, which aren't part of the window's Width/Height.</summary>
    public const double FrameHeight = 40, FrameWidth = 16;

    public static (Size Size, PixelPoint Position) Fit(Size desired, PixelRect workingArea, double scaling)
    {
        var maxWidth = workingArea.Width / scaling - FrameWidth;
        var maxHeight = workingArea.Height / scaling - FrameHeight;
        var size = new Size(Math.Min(desired.Width, maxWidth), Math.Min(desired.Height, maxHeight));

        var outerWidth = (int)Math.Round(size.Width * scaling);
        var outerHeight = (int)Math.Round((size.Height + FrameHeight) * scaling);
        var x = workingArea.X + Math.Max(0, (workingArea.Width - outerWidth) / 2);
        var y = workingArea.Y + Math.Max(0, (workingArea.Height - outerHeight) / 2);
        return (size, new PixelPoint(x, y));
    }
}
