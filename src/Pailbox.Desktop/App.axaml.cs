using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Pailbox.Core.Capabilities;
using Pailbox.Core.Connections;
using Pailbox.Core.Credentials;
using Pailbox.Desktop.Services;
using Pailbox.Desktop.ViewModels;
using Pailbox.Desktop.Views;

namespace Pailbox.Desktop;

public partial class App : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var window = new MainWindow();
            var configDirectory = Path.GetDirectoryName(ProfileStore.DefaultPath)!;
            var services = new AppServices(
                new ProfileStore(ProfileStore.DefaultPath),
                SecretStores.CreateDefault(configDirectory),
                new CapabilityCache(CapabilityCache.DefaultPath),
                new SettingsStore(Path.Combine(configDirectory, "settings.json")),
                new DialogService(window),
                new ClipboardService(window),
                new ShellLauncher(),
                new AvaloniaDispatcher(),
                Path.Combine(Path.GetTempPath(), "pailbox-edits"));
            var viewModel = new MainWindowViewModel(services);
            window.DataContext = viewModel;
            desktop.MainWindow = window;
            desktop.ShutdownRequested += (_, _) => viewModel.Dispose();
        }
        base.OnFrameworkInitializationCompleted();
    }
}
