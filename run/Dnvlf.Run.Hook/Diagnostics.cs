using System;
using System.Collections.Concurrent;
using System.IO;

namespace Dnvlf.Run.Hook;

/// <summary>
/// The log files of the compatibility layer, in the cache folder of the app:
/// $XDG_CACHE_HOME/dnvlf/&lt;app-name&gt;, found and created on the first write. <see cref="Append"/> never
/// throws, so a full disk cannot break the app the hook is trying to help.
/// </summary>
internal static class Diagnostics
{
    /// <summary>File that records what the compatibility patches changed and which libraries were mapped.</summary>
    public const string CompatLogName = "compat.log";

    /// <summary>File that records first-chance and unhandled exceptions.</summary>
    public const string ExceptionLogName = "exceptions.log";

    /// <summary>Serialises writes from several threads.</summary>
    private static readonly object WriteLock = new object();

    /// <summary>Keys already written by <see cref="AppendOnce"/>.</summary>
    private static readonly ConcurrentDictionary<string, bool> WrittenOnce = new ConcurrentDictionary<string, bool>(StringComparer.Ordinal);

    /// <summary>The cache folder of the app once it is known; guarded by <see cref="WriteLock"/>.</summary>
    private static string folder;

    /// <summary>Appends one block of text to a log file in the cache folder of the app.</summary>
    /// <param name="fileName">Log file name, for example <see cref="CompatLogName"/>.</param>
    /// <param name="text">Text to append; a line break is added after it.</param>
    public static void Append(string fileName, string text)
    {
        try
        {
            lock (WriteLock)
            {
                folder ??= AppInfo.GetCacheFolder(AppInfo.GetAppPath());
                File.AppendAllText(Path.Combine(folder, fileName), text + Environment.NewLine);
            }
        }
        catch (Exception)
        {
        }
    }

    /// <summary>Appends to the compat log the first time <paramref name="key"/> is given; later calls write nothing.</summary>
    /// <param name="key">What the line is about, for example "modal hint" or a path.</param>
    /// <param name="text">Text to append.</param>
    public static void AppendOnce(string key, string text)
    {
        if (WrittenOnce.TryAdd(key, true))
        {
            Append(CompatLogName, text);
        }
    }
}
