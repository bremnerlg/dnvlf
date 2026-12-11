using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.ProGPU.Platform;
using Dnvlf.Run.Hook;

namespace Dnvlf.Compat;

/// <summary>
/// Compat patch: user32 cursor position, monitors and window rectangles.
///
/// LibreWPF's stand-ins answer GetCursorPos with (0, 0), GetMonitorInfo with failure and GetWindowRect and
/// GetClientRect of the app's own windows with an empty rectangle, so code that puts a window at the cursor or
/// inside a monitor's work area (WPF's own Window, and apps through user32) puts it at the screen's corner or
/// not at all, and code that compares a window with its monitor (DevExpress's DXWindow, which sizes its
/// content from the difference) gets the monitor's whole size as the difference. The stand-ins'
/// GetCursorPos, MonitorFromPoint, GetMonitorInfo, GetWindowRect and GetClientRect call the functions here
/// once <see cref="NativeBridges"/> has passed them:
/// <list type="bullet">
/// <item>the cursor from LibreWPF's monitor service, which asks the X server; on Wayland, which has no global
/// pointer position, the last position WPF's mouse saw in one of the app's windows;</item>
/// <item>the monitors and their work areas from the same service, in device pixels, the primary monitor first
/// with handle 1, as LibreWPF's MonitorFromWindow answers;</item>
/// <item>the rectangles of a WPF window of the app from the window's position and size, in device pixels; a
/// LibreWPF window has no frame, so its window and client rectangles have the same size. Other handles get
/// LibreWPF's answer.</item>
/// </list>
/// GLFW answers on the main thread only: calls from other threads get the last answer, and the monitors are
/// read again at most once per <see cref="MonitorRefreshInterval"/>.
/// </summary>
internal static class ScreenBridge
{
    /// <summary>Export of the stand-ins that takes the managed functions.</summary>
    private const string Setter = "dnvlf_set_screen_functions";

    /// <summary>Export of the stand-ins that takes the window-rectangle function.</summary>
    private const string WindowRectSetter = "dnvlf_set_window_rect_function";

    /// <summary>MonitorFromPoint flags.</summary>
    private const uint MonitorDefaultToNull = 0, MonitorDefaultToPrimary = 1;

    /// <summary>MONITORINFO.dwFlags of the primary monitor.</summary>
    private const uint MonitorInfoPrimary = 1;

    /// <summary>Shortest time between two reads of the monitor list.</summary>
    private static readonly TimeSpan MonitorRefreshInterval = TimeSpan.FromSeconds(1);

    /// <summary>POINT.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X, Y;
    }

    /// <summary>RECT.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left, Top, Right, Bottom;
    }

    /// <summary>Monitor bounds and work areas, primary first; replaced whole, so readers need no lock.</summary>
    private sealed class MonitorTable
    {
        public NativeRect[] Bounds = Array.Empty<NativeRect>();
        public NativeRect[] WorkAreas = Array.Empty<NativeRect>();
    }

    /// <summary>The thread the startup hook runs on, which GLFW runs on.</summary>
    private static Thread mainThread;

    /// <summary>LibreWPF's monitor service, created on first use.</summary>
    private static SilkNetWpfMonitorService monitorService;

    /// <summary>MouseDevice.GetScreenPositionFromSystem: the last position WPF saw, in screen pixels.</summary>
    private static Func<MouseDevice, Point> screenPosition;

    /// <summary>Whether LibreWPF's pointer query has failed (always so on Wayland); it is not asked again.</summary>
    private static bool pointerQueryFailed;

    /// <summary>The last monitor list read.</summary>
    private static MonitorTable monitors = new MonitorTable();

    /// <summary>When the monitor list was last read.</summary>
    private static readonly Stopwatch SinceMonitors = new Stopwatch();

    /// <summary>The last cursor position read, packed as X in the low and Y in the high 32 bits.</summary>
    private static long lastCursor;

    /// <summary>Whether <see cref="lastCursor"/> holds a position.</summary>
    private static volatile bool hasCursor;

    /// <summary>Whether a failure has been logged, so the log gets one line.</summary>
    private static int failureLogged;

    /// <summary>Set while this thread asks LibreWPF or WPF, so a call back into GetCursorPos does not recurse.</summary>
    [ThreadStatic]
    private static bool busy;

    /// <summary>Records the main thread, which <see cref="NativeBridges"/> needs before it attaches the functions.</summary>
    public static void Install()
    {
        mainThread = Thread.CurrentThread;
        MethodInfo method = typeof(MouseDevice).GetMethod("GetScreenPositionFromSystem", BindingFlags.Instance | BindingFlags.NonPublic);
        screenPosition = method?.CreateDelegate<Func<MouseDevice, Point>>();
        Diagnostics.Append(Diagnostics.CompatLogName, "# compat patch installed: user32 cursor position and monitors from LibreWPF's monitor service");
    }

    /// <summary>Passes the managed functions to the Win32 stand-in library.</summary>
    /// <param name="library">Handle of the loaded stand-in library.</param>
    public static unsafe void AttachNativeBridge(IntPtr library)
    {
        if (mainThread != null && NativeLibrary.TryGetExport(library, Setter, out IntPtr setter))
        {
            ((delegate* unmanaged<delegate* unmanaged<NativePoint*, int>, delegate* unmanaged<int, int, uint, IntPtr>,
                delegate* unmanaged<IntPtr, NativeRect*, NativeRect*, uint*, uint*, int>, void>)setter)(&CursorPosition, &MonitorFromPoint, &MonitorRects);
        }
        if (mainThread != null && NativeLibrary.TryGetExport(library, WindowRectSetter, out IntPtr windowRectSetter))
        {
            ((delegate* unmanaged<delegate* unmanaged<IntPtr, NativeRect*, int, int>, void>)windowRectSetter)(&WindowRect);
        }
    }

    /// <summary>GetWindowRect (client 0) and GetClientRect (client 1) of a WPF window; 0 for any other handle.</summary>
    [UnmanagedCallersOnly]
    private static unsafe int WindowRect(IntPtr window, NativeRect* rect, int client)
    {
        if (Thread.CurrentThread != mainThread || busy)
        {
            return 0;
        }
        busy = true;
        try
        {
            HwndSource source = HwndSource.FromHwnd(window);
            if (source?.RootVisual is not Window wpf || source.CompositionTarget == null)
            {
                return 0;
            }
            Matrix toDevice = source.CompositionTarget.TransformToDevice;
            int width = (int)Math.Round(wpf.ActualWidth * toDevice.M11);
            int height = (int)Math.Round(wpf.ActualHeight * toDevice.M22);
            int left = client != 0 || double.IsNaN(wpf.Left) ? 0 : (int)Math.Round(wpf.Left * toDevice.M11);
            int top = client != 0 || double.IsNaN(wpf.Top) ? 0 : (int)Math.Round(wpf.Top * toDevice.M22);
            *rect = new NativeRect { Left = left, Top = top, Right = left + width, Bottom = top + height };
            return 1;
        }
        catch (Exception e)
        {
            LogFailure("GetWindowRect", e);
            return 0;
        }
        finally
        {
            busy = false;
        }
    }

    /// <summary>GetCursorPos: 1 with the position, 0 when none is known yet.</summary>
    [UnmanagedCallersOnly]
    private static unsafe int CursorPosition(NativePoint* point)
    {
        if (Thread.CurrentThread == mainThread && !busy)
        {
            busy = true;
            try
            {
                if (TryReadCursor(out int x, out int y))
                {
                    Interlocked.Exchange(ref lastCursor, (uint)x | ((long)y << 32));
                    hasCursor = true;
                }
            }
            catch (Exception e)
            {
                LogFailure("GetCursorPos", e);
            }
            finally
            {
                busy = false;
            }
        }
        if (!hasCursor)
        {
            return 0;
        }
        long packed = Interlocked.Read(ref lastCursor);
        point->X = (int)packed;
        point->Y = (int)(packed >> 32);
        return 1;
    }

    /// <summary>MonitorFromPoint: the monitor holding the point, else the one the flags ask for.</summary>
    [UnmanagedCallersOnly]
    private static IntPtr MonitorFromPoint(int x, int y, uint flags)
    {
        MonitorTable table = CurrentMonitors();
        if (table.Bounds.Length == 0)
        {
            return flags == MonitorDefaultToNull ? IntPtr.Zero : 1;
        }
        int nearest = 0;
        long nearestDistance = long.MaxValue;
        for (int index = 0; index < table.Bounds.Length; index++)
        {
            NativeRect bounds = table.Bounds[index];
            long dx = x < bounds.Left ? bounds.Left - (long)x : x >= bounds.Right ? (long)x - bounds.Right + 1 : 0;
            long dy = y < bounds.Top ? bounds.Top - (long)y : y >= bounds.Bottom ? (long)y - bounds.Bottom + 1 : 0;
            long distance = dx * dx + dy * dy;
            if (distance == 0)
            {
                return index + 1;
            }
            if (distance < nearestDistance)
            {
                nearest = index;
                nearestDistance = distance;
            }
        }
        if (flags == MonitorDefaultToNull)
        {
            return IntPtr.Zero;
        }
        return flags == MonitorDefaultToPrimary ? 1 : nearest + 1;
    }

    /// <summary>GetMonitorInfo's rectangles, flags and display number; 0 for an unknown handle.</summary>
    [UnmanagedCallersOnly]
    private static unsafe int MonitorRects(IntPtr monitor, NativeRect* bounds, NativeRect* work, uint* flags, uint* number)
    {
        MonitorTable table = CurrentMonitors();
        long index = (long)monitor - 1;
        if (index < 0 || index >= table.Bounds.Length)
        {
            return 0;
        }
        *bounds = table.Bounds[index];
        *work = table.WorkAreas[index];
        *flags = index == 0 ? MonitorInfoPrimary : 0;
        *number = (uint)index + 1;
        return 1;
    }

    /// <summary>The pointer from the X server, else WPF's last pointer position in one of the app's windows.</summary>
    private static bool TryReadCursor(out int x, out int y)
    {
        if (!pointerQueryFailed)
        {
            if (Service().TryGetPointerScreenPosition(out double screenX, out double screenY) && double.IsFinite(screenX) && double.IsFinite(screenY))
            {
                x = (int)Math.Round(screenX);
                y = (int)Math.Round(screenY);
                return true;
            }
            pointerQueryFailed = true;
        }
        MouseDevice mouse = Mouse.PrimaryDevice;
        if (screenPosition != null && mouse?.ActiveSource != null)
        {
            Point position = screenPosition(mouse);
            x = (int)Math.Round(position.X);
            y = (int)Math.Round(position.Y);
            return true;
        }
        x = y = 0;
        return false;
    }

    /// <summary>The monitor list, read again on the main thread when it is older than the refresh interval.</summary>
    private static MonitorTable CurrentMonitors()
    {
        if (Thread.CurrentThread != mainThread || busy || (SinceMonitors.IsRunning && SinceMonitors.Elapsed < MonitorRefreshInterval))
        {
            return monitors;
        }
        busy = true;
        try
        {
            SinceMonitors.Restart();
            IReadOnlyList<WpfMonitorInfo> list = Service().GetMonitors();
            List<WpfMonitorInfo> ordered = new List<WpfMonitorInfo>(list.Count);
            foreach (WpfMonitorInfo info in list)
            {
                if (info.IsPrimary)
                {
                    ordered.Insert(0, info);
                }
                else
                {
                    ordered.Add(info);
                }
            }
            MonitorTable table = new MonitorTable { Bounds = new NativeRect[ordered.Count], WorkAreas = new NativeRect[ordered.Count] };
            for (int index = 0; index < ordered.Count; index++)
            {
                WpfMonitorInfo info = ordered[index];
                double scale = info.UsesLogicalCoordinates && info.DpiScale > 0 ? info.DpiScale : 1;
                table.Bounds[index] = ToPixels(info.X, info.Y, info.Width, info.Height, scale);
                table.WorkAreas[index] = ToPixels(info.WorkAreaX, info.WorkAreaY, info.WorkAreaWidth, info.WorkAreaHeight, scale);
            }
            monitors = table;
        }
        catch (Exception e)
        {
            LogFailure("monitor list", e);
        }
        finally
        {
            busy = false;
        }
        return monitors;
    }

    /// <summary>A rectangle in device pixels.</summary>
    private static NativeRect ToPixels(int x, int y, int width, int height, double scale)
    {
        return new NativeRect
        {
            Left = (int)Math.Round(x * scale),
            Top = (int)Math.Round(y * scale),
            Right = (int)Math.Round((x + width) * scale),
            Bottom = (int)Math.Round((y + height) * scale),
        };
    }

    /// <summary>LibreWPF's monitor service.</summary>
    private static SilkNetWpfMonitorService Service()
    {
        return monitorService ??= new SilkNetWpfMonitorService();
    }

    /// <summary>Logs the first failure; the functions then answer from what they know.</summary>
    private static void LogFailure(string what, Exception e)
    {
        if (Interlocked.Exchange(ref failureLogged, 1) == 0)
        {
            Diagnostics.Append(Diagnostics.CompatLogName, "COMPAT " + what + " for the user32 stand-ins failed: " + e);
        }
    }
}
