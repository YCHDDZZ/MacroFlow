using MacroFlow.Core.Models;

namespace MacroFlow.Win32;

/// <summary>DPI 感知与屏幕度量。</summary>
public static class ScreenMetrics
{
    /// <summary>启用 PerMonitorV2；清单已声明，此处作为运行时兜底。</summary>
    public static bool EnablePerMonitorV2()
    {
        try
        {
            if (NativeMethods.SetProcessDpiAwarenessContext(NativeMethods.PerMonitorAwareV2))
            {
                return true;
            }
        }
        catch (EntryPointNotFoundException)
        {
            // Windows 10 1703 以下回退。
        }
        catch (DllNotFoundException)
        {
            return false;
        }

        try
        {
            return NativeMethods.SetProcessDPIAware();
        }
        catch
        {
            return false;
        }
    }

    /// <summary>返回整个虚拟桌面（含多显示器负坐标）的物理像素边界。</summary>
    public static ScreenBounds GetVirtualScreenBounds()
    {
        var left = NativeMethods.GetSystemMetrics(NativeMethods.SmXVirtualScreen);
        var top = NativeMethods.GetSystemMetrics(NativeMethods.SmYVirtualScreen);
        var width = NativeMethods.GetSystemMetrics(NativeMethods.SmCxVirtualScreen);
        var height = NativeMethods.GetSystemMetrics(NativeMethods.SmCyVirtualScreen);

        if (width <= 0 || height <= 0)
        {
            return ScreenBounds.Default;
        }

        return new ScreenBounds(left, top, width, height);
    }
}
