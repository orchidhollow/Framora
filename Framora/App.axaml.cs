using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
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
            var window = new MainWindow
            {
                StartupPaths = desktop.Args?.Where(p => File.Exists(p) || Directory.Exists(p)).Select(Path.GetFullPath).ToArray() ?? [],
                DataContext = services.GetRequiredService<MainWindowViewModel>()
            };
            desktop.MainWindow = window;
            if (TryGetFeature(typeof(IActivatableLifetime)) is IActivatableLifetime activation)
            {
                void OpenDocument(object? sender, ActivatedEventArgs args)
                {
                    if (args is not FileActivatedEventArgs request) return;
                    var files = request.Files.Select(file => file.TryGetLocalPath()).OfType<string>().ToArray();
                    if (files.Length == 0) return;
                    Dispatcher.UIThread.Post(() => window.OpenDocuments(files));
                }
                activation.Activated += OpenDocument;
                desktop.Exit += (_, _) => activation.Activated -= OpenDocument;
            }
            desktop.Exit += (_, _) => services.Dispose();
        }
        base.OnFrameworkInitializationCompleted();
    }
}
