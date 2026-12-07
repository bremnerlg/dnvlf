using System;
using System.IO;
using System.Windows;
using System.Windows.Threading;

namespace Dnvlf.Run.Hook;

/// <summary>
/// Test support: DNVLF_EXIT_AFTER_RENDER=&lt;milliseconds&gt; makes the app write a marker file when its main
/// window has rendered its content for the first time, and end with exit code 0 after the given delay.
/// A test script takes its screenshot of the window between the marker and the exit.
/// </summary>
/// <remarks>
/// LibreWPF's RenderTargetBitmap needs the native MIL library (wpfgfx_cor3.dll) of Windows, so the
/// app cannot save a picture of itself; the test script captures the window from the X server instead.
/// </remarks>
internal static class ExitAfterRender
{
    /// <summary>Environment variable that holds the delay in milliseconds between the first render and the exit.</summary>
    public const string DelayVariable = "DNVLF_EXIT_AFTER_RENDER";

    /// <summary>Name of the marker file inside the app's cache folder.</summary>
    public const string MarkerFileName = "rendered";

    /// <summary>
    /// When DNVLF_EXIT_AFTER_RENDER is set to a number of milliseconds, deletes an old marker file and
    /// arranges the marker and the exit for the first window that becomes the main window.
    /// Does nothing otherwise.
    /// </summary>
    /// <param name="appPath">Absolute path of the exe.</param>
    public static void Install(string appPath)
    {
        if (!int.TryParse(Environment.GetEnvironmentVariable(DelayVariable), out int delayMilliseconds))
        {
            return;
        }
        string markerPath = Path.Combine(AppInfo.GetCacheFolder(appPath), MarkerFileName);
        File.Delete(markerPath);
        bool attached = false;
        EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent, new RoutedEventHandler((sender, args) =>
        {
            Window window = (Window)sender;
            if (attached || window != Application.Current.MainWindow)
            {
                return;
            }
            attached = true;
            window.ContentRendered += (s, e) =>
            {
                File.WriteAllText(markerPath, DateTime.UtcNow.ToString("o"));
                DispatcherTimer timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(delayMilliseconds) };
                timer.Tick += (t, a) => Application.Current.Shutdown(0);
                timer.Start();
            };
        }));
    }
}
