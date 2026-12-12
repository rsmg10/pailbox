using Avalonia;
using Avalonia.Controls;

namespace Pailbox.Desktop.Views;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        Opened += (_, _) => FitToScreen();
    }

    // The default size is too tall for 768 px screens: centred, the title bar would end up above the screen.
    private void FitToScreen()
    {
        if (WindowState != WindowState.Normal || Screens.ScreenFromWindow(this) is not { } screen) return;
        var (size, position) = WindowPlacement.Fit(new Size(Width, Height), screen.WorkingArea, screen.Scaling);
        MinWidth = Math.Min(MinWidth, size.Width);
        MinHeight = Math.Min(MinHeight, size.Height);
        Width = size.Width;
        Height = size.Height;
        Position = position;
    }
}
