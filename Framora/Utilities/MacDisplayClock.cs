using System.Runtime.InteropServices;

namespace Framora.Utilities;

/// <summary>在 Avalonia.Native 创建图形循环之前检查显示器时钟。睡眠和显示器切换期间可能暂不可用。</summary>
internal static class MacDisplayClock
{
    private const string CoreVideo = "/System/Library/Frameworks/CoreVideo.framework/CoreVideo";

    [DllImport(CoreVideo)]
    private static extern int CVDisplayLinkCreateWithActiveCGDisplays(out IntPtr displayLink);
    [DllImport(CoreVideo)]
    private static extern void CVDisplayLinkRelease(IntPtr displayLink);

    private static int Probe()
    {
        int result = CVDisplayLinkCreateWithActiveCGDisplays(out var clock);
        if (clock != IntPtr.Zero) CVDisplayLinkRelease(clock);
        return result;
    }

    // 只在显示时钟不可用时退避。保持原生入口所需的主线程，既不唤醒屏幕也不改变电源设置。
    internal static int Check(Func<int>? probe = null, Action<int>? pause = null)
    {
        probe ??= Probe;
        pause ??= Thread.Sleep;
        int status = probe();
        for (int n = 0; n < 10 && status == -6661; n++)
        {
            pause(Math.Min(100 << n, 800));
            status = probe();
        }
        return status;
    }
}
