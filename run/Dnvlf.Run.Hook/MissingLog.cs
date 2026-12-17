using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.Loader;

namespace Dnvlf.Run.Hook;

/// <summary>
/// Records the assemblies and native libraries the runtime could not find, one line per name, in
/// $XDG_CACHE_HOME/dnvlf/&lt;app-name&gt;/missing.log. The list shows what an app needs from Windows
/// that has no counterpart in the Linux runtime.
/// </summary>
internal static class MissingLog
{
    /// <summary>Name of the log file inside the app's cache folder.</summary>
    private const string FileName = "missing.log";

    /// <summary>Prefix of the satellite assembly lookups that are expected to miss and are not logged.</summary>
    private const string ResourcesSuffix = ".resources";

    /// <summary>
    /// Starts a new log (an existing one is replaced) and subscribes to the failed-load events of the
    /// default load context. The handlers only log: they always answer that nothing was found.
    /// </summary>
    /// <param name="appPath">Absolute path of the exe.</param>
    public static void Install(string appPath)
    {
        string logPath = Path.Combine(AppInfo.GetCacheFolder(appPath), FileName);
        File.WriteAllText(logPath, "");
        HashSet<string> seen = new HashSet<string>();
        AssemblyLoadContext.Default.Resolving += (context, name) =>
        {
            if (name.Name != null && !name.Name.EndsWith(ResourcesSuffix, StringComparison.OrdinalIgnoreCase))
            {
                Append(logPath, seen, "assembly " + name.FullName);
            }
            return null;
        };
        AssemblyLoadContext.Default.ResolvingUnmanagedDll += (requestingAssembly, libraryName) =>
        {
            Append(logPath, seen, "native " + libraryName + " (requested by " + requestingAssembly?.GetName().Name + ")");
            return IntPtr.Zero;
        };
    }

    /// <summary>Appends a line to the log unless the same line was written before.</summary>
    /// <param name="logPath">Path of the log file.</param>
    /// <param name="seen">Lines written so far; shared by the handlers, guarded by its own lock.</param>
    /// <param name="line">Text of the line, without a line break.</param>
    private static void Append(string logPath, HashSet<string> seen, string line)
    {
        lock (seen)
        {
            if (seen.Add(line))
            {
                File.AppendAllText(logPath, line + "\n");
            }
        }
    }
}
