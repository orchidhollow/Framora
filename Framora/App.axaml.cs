using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Framora.Services;
using Framora.Utilities;
using Framora.ViewModels;
using Framora.Views;
using Microsoft.Extensions.DependencyInjection;

namespace Framora;

public partial class App : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            Logger.Initialize();
            var services = new ServiceCollection()
                .AddSingleton<IFrameExtractor, FrameExtractorService>()
                .AddSingleton<ICodexService, CodexService>()
                .AddSingleton<Services.Api.ApiKeyService>()
                .AddSingleton<MediaCatalog>()
                .AddSingleton<MainWindowViewModel>()
                .BuildServiceProvider();
            desktop.MainWindow = new MainWindow
            {
                StartupPath = desktop.Args?.FirstOrDefault(p => File.Exists(p) || Directory.Exists(p)),
                DataContext = services.GetRequiredService<MainWindowViewModel>()
            };
            desktop.Exit += (_, _) => services.Dispose();
        }
        base.OnFrameworkInitializationCompleted();
    }
}
