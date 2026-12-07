using System;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace Dnvlf.Run;

/// <summary>Where the parts of the VLF installation and the per-user folders are.</summary>
internal static class Locations
{
    /// <summary>Name of the shared framework that holds LibreWPF.</summary>
    public const string FrameworkName = "Dnvlf.WindowsDesktop.App";

    /// <summary>Name of the startup hook assembly inside the framework folder.</summary>
    public const string HookFileName = "Dnvlf.Run.Hook.dll";

    /// <summary>Name of the folder in the framework folder that holds links to natives loaded by bare name.</summary>
    public const string BareNameFolder = "dlopen";

    /// <summary>Environment variable in which the dnvlf command passes the folder of the VLF SDK installation.</summary>
    public const string PrefixVariable = "DNVLF_PREFIX";

    /// <summary>Levels between the launcher folder (sdk/&lt;version&gt;/dnvlf/run) and the installation folder.</summary>
    private const int LevelsFromRunFolderToPrefix = 4;

    /// <summary>
    /// Returns the folder of the VLF SDK installation: DNVLF_PREFIX, or else four levels above the
    /// folder of the launcher (prefix/sdk/&lt;version&gt;/dnvlf/run).
    /// </summary>
    public static string GetPrefix()
    {
        string fromEnvironment = Environment.GetEnvironmentVariable(PrefixVariable);
        if (!string.IsNullOrEmpty(fromEnvironment))
        {
            return fromEnvironment;
        }
        string folder = Path.GetFullPath(AppContext.BaseDirectory);
        for (int level = 0; level < LevelsFromRunFolderToPrefix; level++)
        {
            folder = Path.GetDirectoryName(folder.TrimEnd(Path.DirectorySeparatorChar));
        }
        return folder;
    }

    /// <summary>
    /// Finds the installed Dnvlf.WindowsDesktop.App framework: the folder with the highest name below
    /// prefix/shared/Dnvlf.WindowsDesktop.App. The folder name is the framework version.
    /// </summary>
    /// <param name="prefix">Folder of the VLF SDK installation.</param>
    /// <param name="folder">Absolute path of the framework folder; null when it is not installed.</param>
    /// <param name="version">Name of that folder, such as 0.1.0-preview.69; null when it is not installed.</param>
    /// <returns>True when the framework is installed.</returns>
    public static bool TryFindFramework(string prefix, out string folder, out string version)
    {
        string parent = Path.Combine(prefix, "shared", FrameworkName);
        folder = null;
        version = null;
        if (!Directory.Exists(parent))
        {
            return false;
        }
        string newest = Directory.GetDirectories(parent).OrderBy(Path.GetFileName, StringComparer.Ordinal).LastOrDefault();
        if (newest == null)
        {
            return false;
        }
        folder = newest;
        version = Path.GetFileName(newest);
        return true;
    }

    /// <summary>Reads the version of Microsoft.NETCore.App that the framework's runtimeconfig.json asks for, such as 10.0.0.</summary>
    /// <param name="frameworkFolder">Absolute path of the framework folder.</param>
    public static string ReadNetCoreVersion(string frameworkFolder)
    {
        string path = Path.Combine(frameworkFolder, FrameworkName + ".runtimeconfig.json");
        using (JsonDocument document = JsonDocument.Parse(File.ReadAllText(path)))
        {
            return document.RootElement.GetProperty("runtimeOptions").GetProperty("framework").GetProperty("version").GetString();
        }
    }

    /// <summary>Returns $XDG_CACHE_HOME/dnvlf, with ~/.cache when XDG_CACHE_HOME is not set.</summary>
    public static string GetCacheRoot()
    {
        string cacheHome = Environment.GetEnvironmentVariable("XDG_CACHE_HOME");
        if (string.IsNullOrEmpty(cacheHome))
        {
            cacheHome = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".cache");
        }
        return Path.Combine(cacheHome, "dnvlf");
    }

    /// <summary>Returns $XDG_DATA_HOME, with ~/.local/share when it is not set.</summary>
    public static string GetDataHome()
    {
        string dataHome = Environment.GetEnvironmentVariable("XDG_DATA_HOME");
        if (string.IsNullOrEmpty(dataHome))
        {
            dataHome = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "share");
        }
        return dataHome;
    }

    /// <summary>Returns the path of the font configuration that install.sh wrote, which may not exist.</summary>
    public static string GetFontConfigFile()
    {
        return Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "fontconfig", "dnvlf-fonts.conf"));
    }
}
