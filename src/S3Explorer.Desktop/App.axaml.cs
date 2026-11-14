using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using S3Explorer.Core.Capabilities;
using S3Explorer.Core.Connections;
using S3Explorer.Core.Credentials;
using S3Explorer.Desktop.Services;
using S3Explorer.Desktop.ViewModels;
using S3Explorer.Desktop.Views;

namespace S3Explorer.Desktop;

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
                Path.Combine(Path.GetTempPath(), "s3-explorer-edits"));
            var viewModel = new MainWindowViewModel(services);
            window.DataContext = viewModel;
            desktop.MainWindow = window;
            desktop.ShutdownRequested += (_, _) => viewModel.Dispose();
        }
        base.OnFrameworkInitializationCompleted();
    }
}
