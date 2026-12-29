using Avalonia;
using System;
using Framora.Utilities;

namespace Framora;

/// <summary>
/// 应用程序入口点。负责配置并启动 Avalonia 桌面生命周期。
/// </summary>
sealed class Program
{
    // Initialization code. Don't use any Avalonia, third-party APIs or any
    // SynchronizationContext-reliant code before AppMain is called: things aren't initialized
    // yet and stuff might break.
    [STAThread]
    public static int Main(string[] args)
    {
        if (OperatingSystem.IsMacOS() && MacDisplayClock.Check() is not 0 and var status)
        {
            var message = $"暂时无法使用显示器时钟（{status}）。请在屏幕唤醒或显示器连接后重新打开 Framora。";
            Console.Error.WriteLine(message);
            Logger.Initialize();
            Logger.Warn(message);
            return 75;
        }
        return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    // Avalonia configuration, don't remove; also used by visual designer.
    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
#if DEBUG
            .WithDeveloperTools()
#endif
            .WithInterFont()
            .LogToTrace();
}
