using System;
using System.Collections.Concurrent;
using System.IO;
using Dnvlf.Run.Hook;
using MonoMod.RuntimeDetour;

namespace Dnvlf.Compat;

/// <summary>
/// Compat patch: <c>Environment.GetFolderPath</c> for special folders that .NET on Linux returns as an
/// empty string. On .NET Framework (Windows) every special folder has a path; the app's code (for
/// example the licence directories) creates directories below them. This patch restores a non-empty,
/// writable answer for folders that .NET leaves empty.
///
/// Mapping follows what Wine and Mono do: user folders come from the XDG user-dirs variables, falling
/// back to a folder under the home directory; machine-wide folders have no per-machine equivalent
/// without root, so they map to a per-user folder under <c>~/.local/share/dnvlf/common/</c>.
/// Folders for which .NET already returns a non-empty path (ApplicationData, LocalApplicationData,
/// UserProfile and others) are not changed, with one exception: CommonApplicationData. On Windows it
/// is C:\ProgramData, which every user can write; .NET on Linux answers /usr/share, which a user cannot
/// write and where a Windows app keeps nothing of its own. It maps to <c>common/ProgramData</c>.
/// </summary>
internal static class FolderPathPatch
{
    /// <summary>Folder under the user's home that holds the per-user stand-ins for machine-wide folders.</summary>
    internal const string CommonRoot = ".local/share/dnvlf/common";

    /// <summary>Folder under <see cref="CommonRoot"/> that stands in for C:\ProgramData.</summary>
    private const string ProgramDataName = "ProgramData";

    /// <summary>The stand-in for C:\ProgramData, created and logged on the first request.</summary>
    private static string programData;

    /// <summary>The stand-ins already worked out for folders that .NET returns empty, each logged once.</summary>
    private static readonly ConcurrentDictionary<Environment.SpecialFolder, string> mappedFolders =
        new ConcurrentDictionary<Environment.SpecialFolder, string>();

    /// <summary>The detour object; kept so it stays installed for the life of the process.</summary>
    private static Hook folderHook;

    /// <summary>Signature of the original method, handed to the detour by MonoMod.</summary>
    private delegate string OrigGetFolderPath(Environment.SpecialFolder folder);

    /// <summary>Signature of the detour; the first parameter is the original method.</summary>
    private delegate string DetourGetFolderPath(OrigGetFolderPath orig, Environment.SpecialFolder folder);

    /// <summary>Installs the detour on <c>Environment.GetFolderPath(SpecialFolder)</c>.</summary>
    public static void Install()
    {
        var source = typeof(Environment).GetMethod("GetFolderPath", new Type[] { typeof(Environment.SpecialFolder) });
        folderHook = new Hook(source, new DetourGetFolderPath(GetFolderPathDetour));
        Diagnostics.Append(Diagnostics.CompatLogName, "# compat patch installed: Environment.GetFolderPath");
    }

    /// <summary>
    /// Detour body. Calls the original; when it returns "" returns the mapped folder, otherwise the
    /// original value.
    /// </summary>
    /// <param name="orig">The original <c>Environment.GetFolderPath</c>.</param>
    /// <param name="folder">Requested special folder.</param>
    /// <returns>A folder path; "" only for folders this patch does not map.</returns>
    private static string GetFolderPathDetour(OrigGetFolderPath orig, Environment.SpecialFolder folder)
    {
        if (folder == Environment.SpecialFolder.CommonApplicationData)
        {
            return programData ??= CreateProgramData(orig(Environment.SpecialFolder.UserProfile));
        }
        string result = orig(folder);
        if (!string.IsNullOrEmpty(result))
        {
            return result;
        }
        if (mappedFolders.TryGetValue(folder, out string known))
        {
            return known;
        }
        string mapped = Map(folder, orig(Environment.SpecialFolder.UserProfile));
        if (mappedFolders.TryAdd(folder, mapped) && mapped.Length > 0)
        {
            Diagnostics.Append(Diagnostics.CompatLogName, "COMPAT GetFolderPath(" + folder + ") '' -> " + mapped);
        }
        return mapped;
    }

    /// <summary>
    /// Creates the stand-in for C:\ProgramData, which exists on every Windows machine, and logs the mapping.
    /// </summary>
    /// <param name="home">The user's home directory.</param>
    /// <returns>The stand-in path.</returns>
    private static string CreateProgramData(string home)
    {
        string path = Path.Combine(home, CommonRoot, ProgramDataName);
        try
        {
            Directory.CreateDirectory(path);
        }
        catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
        {
            Diagnostics.Append(Diagnostics.CompatLogName, "COMPAT GetFolderPath(CommonApplicationData): cannot create " + path + ": " + e.Message);
        }
        Diagnostics.Append(Diagnostics.CompatLogName, "COMPAT GetFolderPath(CommonApplicationData) -> " + path);
        return path;
    }

    /// <summary>Maps a special folder to its Linux stand-in.</summary>
    /// <param name="folder">Special folder that .NET returned "" for.</param>
    /// <param name="home">The user's home directory.</param>
    /// <returns>The stand-in path, or "" when the folder is not mapped.</returns>
    private static string Map(Environment.SpecialFolder folder, string home)
    {
        switch (folder)
        {
            case Environment.SpecialFolder.Desktop:
            case Environment.SpecialFolder.DesktopDirectory:
                return XdgDir("XDG_DESKTOP_DIR", home, "Desktop");
            case Environment.SpecialFolder.MyDocuments:
                return XdgDir("XDG_DOCUMENTS_DIR", home, "Documents");
            case Environment.SpecialFolder.MyPictures:
                return XdgDir("XDG_PICTURES_DIR", home, "Pictures");
            case Environment.SpecialFolder.MyMusic:
                return XdgDir("XDG_MUSIC_DIR", home, "Music");
            case Environment.SpecialFolder.MyVideos:
                return XdgDir("XDG_VIDEOS_DIR", home, "Videos");
            case Environment.SpecialFolder.Templates:
                return XdgDir("XDG_TEMPLATES_DIR", home, "Templates");
            case Environment.SpecialFolder.CommonPictures:
                return Path.Combine(home, CommonRoot, "Pictures");
            case Environment.SpecialFolder.CommonDocuments:
                return Path.Combine(home, CommonRoot, "Documents");
            case Environment.SpecialFolder.CommonMusic:
                return Path.Combine(home, CommonRoot, "Music");
            case Environment.SpecialFolder.CommonVideos:
                return Path.Combine(home, CommonRoot, "Videos");
            case Environment.SpecialFolder.CommonTemplates:
                return Path.Combine(home, CommonRoot, "Templates");
            case Environment.SpecialFolder.CommonDesktopDirectory:
                return Path.Combine(home, CommonRoot, "Desktop");
            default:
                return "";
        }
    }

    /// <summary>Reads an XDG user-dirs variable, falling back to a folder under home.</summary>
    /// <param name="variable">Environment variable such as XDG_DOCUMENTS_DIR.</param>
    /// <param name="home">The user's home directory.</param>
    /// <param name="fallbackName">Folder name under home used when the variable is not set.</param>
    /// <returns>The folder path.</returns>
    private static string XdgDir(string variable, string home, string fallbackName)
    {
        string value = Environment.GetEnvironmentVariable(variable);
        if (!string.IsNullOrEmpty(value))
        {
            return value;
        }
        return Path.Combine(home, fallbackName);
    }
}
