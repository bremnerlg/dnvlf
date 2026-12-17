using System;
using System.IO;

namespace Dnvlf.Run.Hook;

/// <summary>Where the app that runs in this process lives.</summary>
internal static class AppInfo
{
    /// <summary>Environment variable in which "dnvlf run" passes the absolute path of the exe.</summary>
    public const string AppPathVariable = "DNVLF_APP_PATH";

    /// <summary>
    /// Returns the absolute path of the exe the process runs: the value of DNVLF_APP_PATH, or else
    /// the first element of the command line, which is the managed entry assembly for "dotnet exec".
    /// </summary>
    public static string GetAppPath()
    {
        string fromEnvironment = Environment.GetEnvironmentVariable(AppPathVariable);
        if (!string.IsNullOrEmpty(fromEnvironment))
        {
            return fromEnvironment;
        }
        return Path.GetFullPath(Environment.GetCommandLineArgs()[0]);
    }

    /// <summary>Returns the folder of the exe the process runs.</summary>
    public static string GetAppFolder()
    {
        return Path.GetDirectoryName(Path.GetFullPath(GetAppPath()));
    }

    /// <summary>
    /// Returns the folder of the framework Dnvlf.WindowsDesktop.App, which holds the startup hook, the Win32
    /// stand-ins and the shims.
    /// </summary>
    public static string GetFrameworkFolder()
    {
        return Path.GetDirectoryName(typeof(AppInfo).Assembly.Location);
    }

    /// <summary>Returns the name of the exe without its folder and extension, such as "MyPod".</summary>
    /// <param name="appPath">Absolute path of the exe.</param>
    public static string GetAppName(string appPath)
    {
        return Path.GetFileNameWithoutExtension(appPath);
    }

    /// <summary>
    /// Returns the folder dnvlf keeps the files of one app in: $XDG_CACHE_HOME/dnvlf/&lt;app-name&gt;,
    /// with ~/.cache when XDG_CACHE_HOME is not set. The folder is created.
    /// </summary>
    /// <param name="appPath">Absolute path of the exe.</param>
    public static string GetCacheFolder(string appPath)
    {
        string cacheHome = Environment.GetEnvironmentVariable("XDG_CACHE_HOME");
        if (string.IsNullOrEmpty(cacheHome))
        {
            cacheHome = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".cache");
        }
        string folder = Path.Combine(cacheHome, "dnvlf", GetAppName(appPath));
        Directory.CreateDirectory(folder);
        return folder;
    }
}
