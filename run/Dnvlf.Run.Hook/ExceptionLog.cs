using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.ExceptionServices;
using System.Text;

namespace Dnvlf.Run.Hook;

/// <summary>
/// Records first-chance exceptions (type, message and top frames) to exceptions.log in the app's
/// cache folder, de-duplicated and capped. A .NET Framework app running on .NET often continues
/// after exceptions that never happen on Windows; this log shows them without stopping the app.
/// </summary>
internal static class ExceptionLog
{
    /// <summary>Maximum number of entries written to the log.</summary>
    public const int MaxEntries = 500;

    /// <summary>Number of stack frames written per entry.</summary>
    public const int FramesPerEntry = 5;

    /// <summary>Frames to skip at the top of the captured stack (the handler itself).</summary>
    private const int SkipHandlerFrames = 1;

    /// <summary>Longest message text written; longer messages are cut.</summary>
    private const int MaxMessageLength = 300;

    /// <summary>Entries written so far.</summary>
    private static int written;

    /// <summary>Distinct (type, message, top frame) keys already written.</summary>
    private static readonly HashSet<string> Seen = new HashSet<string>();

    /// <summary>Set while the handler runs, so exceptions raised inside it are not logged recursively.</summary>
    [ThreadStatic]
    private static bool inHandler;

    /// <summary>Hooks AppDomain.FirstChanceException and UnhandledException.</summary>
    public static void Install()
    {
        AppDomain.CurrentDomain.FirstChanceException += OnFirstChance;
        AppDomain.CurrentDomain.UnhandledException += OnUnhandled;
    }

    /// <summary>Records one first-chance exception unless the cap is reached or the same one was already logged.</summary>
    /// <param name="sender">Unused.</param>
    /// <param name="e">Event data holding the exception.</param>
    private static void OnFirstChance(object sender, FirstChanceExceptionEventArgs e)
    {
        if (inHandler)
        {
            return;
        }
        inHandler = true;
        try
        {
            StackFrame[] frames = new StackTrace(SkipHandlerFrames, false).GetFrames();
            StringBuilder text = new StringBuilder();
            string top = "";
            int shown = 0;
            if (frames != null)
            {
                foreach (StackFrame frame in frames)
                {
                    if (shown == FramesPerEntry)
                    {
                        break;
                    }
                    var method = frame.GetMethod();
                    string name = method == null ? "?" : method.DeclaringType + "." + method.Name;
                    if (shown == 0)
                    {
                        top = name;
                    }
                    text.Append("    at ").Append(name).AppendLine();
                    shown++;
                }
            }
            string message = e.Exception.Message ?? "";
            if (message.Length > MaxMessageLength)
            {
                message = message.Substring(0, MaxMessageLength);
            }
            message = message.Replace("\r", " ").Replace("\n", " ");
            string key = e.Exception.GetType().FullName + "|" + message + "|" + top;
            lock (Seen)
            {
                if (written >= MaxEntries || !Seen.Add(key))
                {
                    return;
                }
                written++;
            }
            Diagnostics.Append(Diagnostics.ExceptionLogName, "#" + written + " " + e.Exception.GetType().FullName
                + ": " + message + Environment.NewLine + text.ToString().TrimEnd());
        }
        catch (Exception)
        {
        }
        finally
        {
            inHandler = false;
        }
    }

    /// <summary>Writes the exception that is about to terminate the process, with its full stack trace.</summary>
    /// <param name="sender">Unused.</param>
    /// <param name="e">Event data holding the exception object.</param>
    private static void OnUnhandled(object sender, UnhandledExceptionEventArgs e)
    {
        Diagnostics.Append(Diagnostics.ExceptionLogName, "#UNHANDLED " + e.ExceptionObject);
    }
}
