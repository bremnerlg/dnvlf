using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Interop;

namespace InputWpf
{
    /// <summary>
    /// Checks user32's cursor and monitor functions, as apps call them to place windows: GetCursorPos returns
    /// where run-inputwpf.sh put the pointer (INPUTWPF_POINTER_FILE, "x y"), and the primary monitor from
    /// MonitorFromPoint and GetMonitorInfo covers the Xvfb screen (INPUTWPF_SCREEN, "width height"), and
    /// GetWindowRect and GetClientRect of the app's window give its position and size.
    /// </summary>
    public static class ScreenProbe
    {
        /// <summary>MonitorFromPoint flags.</summary>
        private const uint MonitorDefaultToNull = 0, MonitorDefaultToPrimary = 1, MonitorDefaultToNearest = 2;

        /// <summary>MONITORINFO.dwFlags of the primary monitor.</summary>
        private const uint MonitorInfoPrimary = 1;

        /// <summary>A point far outside any monitor.</summary>
        private const int Outside = -100000;

        /// <summary>Device name Windows gives the first display.</summary>
        private const string FirstDisplay = @"\\.\DISPLAY1";

        /// <summary>What <see cref="Check"/> found.</summary>
        public struct Result
        {
            public bool CursorMatches;
            public string Cursor;
            public bool MonitorMatches;
            public string Monitor;
            public bool WindowMatches;
            public string Window;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Point
        {
            public int X, Y;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Rect
        {
            public int Left, Top, Right, Bottom;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct MonitorInfoEx
        {
            public int Size;
            public Rect Monitor;
            public Rect Work;
            public uint Flags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
            public string Device;
        }

        [DllImport("user32.dll")]
        private static extern bool GetCursorPos(out Point point);

        [DllImport("user32.dll")]
        private static extern IntPtr MonitorFromPoint(Point point, uint flags);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfoEx info);

        [DllImport("user32.dll")]
        private static extern bool GetWindowRect(IntPtr window, out Rect rect);

        [DllImport("user32.dll")]
        private static extern bool GetClientRect(IntPtr window, out Rect rect);

        /// <summary>Runs the checks; call it on the UI thread, after the pointer has moved.</summary>
        /// <param name="window">A shown window of the app; the Xvfb screen has 96 DPI, so its units are pixels.</param>
        public static Result Check(System.Windows.Window window)
        {
            Result result = new Result();
            string[] expected = File.ReadAllText(Environment.GetEnvironmentVariable("INPUTWPF_POINTER_FILE")).Split(' ');
            Point cursor;
            bool gotCursor = GetCursorPos(out cursor);
            result.Cursor = cursor.X + "," + cursor.Y + " expected " + expected[0] + "," + expected[1].Trim();
            result.CursorMatches = gotCursor && cursor.X == int.Parse(expected[0]) && cursor.Y == int.Parse(expected[1]);

            string[] screen = Environment.GetEnvironmentVariable("INPUTWPF_SCREEN").Split(' ');
            IntPtr primary = MonitorFromPoint(new Point(), MonitorDefaultToPrimary);
            MonitorInfoEx info = new MonitorInfoEx { Size = Marshal.SizeOf(typeof(MonitorInfoEx)) };
            bool gotInfo = GetMonitorInfo(primary, ref info);
            Point outside = new Point { X = Outside, Y = Outside };
            bool outsideIsNull = MonitorFromPoint(outside, MonitorDefaultToNull) == IntPtr.Zero;
            bool nearestIsPrimary = MonitorFromPoint(outside, MonitorDefaultToNearest) == primary;
            bool cursorOnPrimary = MonitorFromPoint(cursor, MonitorDefaultToNull) == primary;
            result.Monitor = info.Monitor.Left + "," + info.Monitor.Top + "-" + info.Monitor.Right + "," + info.Monitor.Bottom
                + " work " + info.Work.Left + "," + info.Work.Top + "-" + info.Work.Right + "," + info.Work.Bottom
                + " flags " + info.Flags + " " + info.Device + " null-outside " + outsideIsNull + " nearest " + nearestIsPrimary
                + " cursor-on-primary " + cursorOnPrimary;
            result.MonitorMatches = gotInfo && info.Monitor.Left == 0 && info.Monitor.Top == 0
                && info.Monitor.Right == int.Parse(screen[0]) && info.Monitor.Bottom == int.Parse(screen[1])
                && info.Work.Right > info.Work.Left && info.Work.Bottom > info.Work.Top
                && info.Flags == MonitorInfoPrimary && info.Device == FirstDisplay
                && outsideIsNull && nearestIsPrimary && cursorOnPrimary;

            IntPtr handle = new WindowInteropHelper(window).Handle;
            Rect bounds, client;
            bool gotBounds = GetWindowRect(handle, out bounds);
            bool gotClient = GetClientRect(handle, out client);
            int left = (int)Math.Round(window.Left), top = (int)Math.Round(window.Top);
            int width = (int)Math.Round(window.ActualWidth), height = (int)Math.Round(window.ActualHeight);
            result.Window = "window " + bounds.Left + "," + bounds.Top + "-" + bounds.Right + "," + bounds.Bottom
                + " client " + client.Left + "," + client.Top + "-" + client.Right + "," + client.Bottom
                + " expected " + left + "," + top + " " + width + "x" + height;
            result.WindowMatches = gotBounds && gotClient && width > 0 && height > 0
                && bounds.Left == left && bounds.Top == top && bounds.Right == left + width && bounds.Bottom == top + height
                && client.Left == 0 && client.Top == 0 && client.Right == width && client.Bottom == height;
            return result;
        }
    }
}
