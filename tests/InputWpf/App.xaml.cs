using System;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Threading;

namespace InputWpf
{
    /// <summary>
    /// Test app for the input path of "dnvlf run": checks that a click handler runs with the dispatcher's
    /// synchronization context and that an exception thrown while input is handled reaches
    /// DispatcherUnhandledException, as on Windows. Also checks two .NET Framework behaviours at startup:
    /// legacy code page 1258 and Thread.Abort ending a waiting thread; and, in the click handler, user32's
    /// cursor position and monitor (<see cref="ScreenProbe"/>) and a modal dialog, under an X server without a
    /// window manager. Prints one RESULT line and exits with 0 when every check holds.
    /// </summary>
    public partial class App : Application
    {
        /// <summary>Message of the exception that the first mouse press throws on purpose.</summary>
        public const string SyncProbeMessage = "dnvlf sync probe";

        /// <summary>Exit code when every check holds.</summary>
        private const int ExitPass = 0;

        /// <summary>Exit code when a check fails.</summary>
        private const int ExitFail = 1;

        /// <summary>Windows code page that .NET Framework has built in and .NET only through a provider.</summary>
        private const int LegacyCodePage = 1258;

        /// <summary>How long the startup check waits for an aborted thread to end, in milliseconds.</summary>
        private const int AbortJoinTimeoutMs = 5000;

        /// <summary>Whether DispatcherUnhandledException received the sync probe exception.</summary>
        private static bool syncExceptionHandled;

        /// <summary>Whether Encoding.GetEncoding(1258) worked.</summary>
        private static bool legacyCodePage;

        /// <summary>Whether Thread.Abort ended a thread blocked in Sleep.</summary>
        private static bool abortEndsThread;

        /// <summary>Runs the startup checks.</summary>
        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);
            try
            {
                legacyCodePage = Encoding.GetEncoding(LegacyCodePage).CodePage == LegacyCodePage;
            }
            catch (NotSupportedException)
            {
                legacyCodePage = false;
            }
            Thread sleeper = new Thread(SleepForever) { IsBackground = true };
            sleeper.Start();
            try
            {
                sleeper.Abort();
                abortEndsThread = sleeper.Join(AbortJoinTimeoutMs);
            }
            catch (PlatformNotSupportedException)
            {
                abortEndsThread = false;
            }
        }

        /// <summary>Body of the thread that the startup check aborts.</summary>
        private static void SleepForever()
        {
            try
            {
                Thread.Sleep(Timeout.Infinite);
            }
            catch (ThreadInterruptedException)
            {
            }
        }

        /// <summary>Marks the sync probe exception handled, as an app with a global handler does.</summary>
        private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
        {
            if (e.Exception.Message == SyncProbeMessage)
            {
                syncExceptionHandled = true;
                e.Handled = true;
            }
        }

        /// <summary>Prints the result and ends the app.</summary>
        /// <param name="clickContext">Type name of SynchronizationContext.Current in the click handler.</param>
        /// <param name="accessAfterAwait">Whether the code after the await ran on the UI thread.</param>
        /// <param name="screen">Result of <see cref="ScreenProbe.Check"/>.</param>
        /// <param name="dialogOpened">Whether a modal dialog opened and returned its result.</param>
        public static void Report(string clickContext, bool accessAfterAwait, ScreenProbe.Result screen, bool dialogOpened)
        {
            bool pass = clickContext == "DispatcherSynchronizationContext" && accessAfterAwait && syncExceptionHandled
                && legacyCodePage && abortEndsThread && screen.CursorMatches && screen.MonitorMatches && screen.WindowMatches && dialogOpened;
            Console.WriteLine("RESULT click-context=" + clickContext + " access-after-await=" + accessAfterAwait
                + " sync-exception-handled=" + syncExceptionHandled + " code-page-1258=" + legacyCodePage
                + " abort-ends-thread=" + abortEndsThread + " cursor=" + screen.CursorMatches + " (" + screen.Cursor + ")"
                + " monitor=" + screen.MonitorMatches + " (" + screen.Monitor + ")"
                + " window-rect=" + screen.WindowMatches + " (" + screen.Window + ")" + " modal-dialog=" + dialogOpened);
            if (accessAfterAwait)
            {
                Current.Shutdown(pass ? ExitPass : ExitFail);
            }
            else
            {
                Environment.Exit(ExitFail);
            }
        }
    }
}
