using System;
using System.IO;

namespace Dnvlf.Run.Hook;

/// <summary>
/// The log files of the compatibility layer, in the cache folder of the app:
/// $XDG_CACHE_HOME/dnvlf/&lt;app-name&gt;. <see cref="Append"/> never throws, so a full disk
/// cannot break the app the hook is trying to help.
/// </summary>
internal static class Diagnostics
{
    /// <summary>File that records what the compatibility patches changed and which libraries were mapped.</summary>
    public const string CompatLogName = "compat.log";

    /// <summary>File that records first-chance and unhandled exceptions.</summary>
    public const string ExceptionLogName = "exceptions.log";

    /// <summary>Serialises writes from several threads.</summary>
    private static readonly object WriteLock = new object();

    /// <summary>Appends one block of text to a log file in the cache folder of the app.</summary>
    /// <param name="fileName">Log file name, for example <see cref="CompatLogName"/>.</param>
    /// <param name="text">Text to append; a line break is added after it.</param>
    public static void Append(string fileName, string text)
    {
        try
        {
            string folder = AppInfo.GetCacheFolder(AppInfo.GetAppPath());
            lock (WriteLock)
            {
                File.AppendAllText(Path.Combine(folder, fileName), text + Environment.NewLine);
            }
        }
        catch (Exception)
        {
        }
    }
}
