using Avalonia;
using Avalonia.Headless;

[assembly: Avalonia.Headless.AvaloniaTestApplication(typeof(Pailbox.Desktop.Tests.Ui.TestAppBuilder))]

namespace Pailbox.Desktop.Tests.Ui;

public static class TestAppBuilder
{
    // Real Skia rendering (not headless drawing) so screenshots show what users see.
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UseSkia()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
            .WithInterFont();
}
