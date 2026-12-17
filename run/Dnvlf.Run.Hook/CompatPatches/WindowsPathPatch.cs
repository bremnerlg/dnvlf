using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Dnvlf.Run.Hook;
using MonoMod.RuntimeDetour;

namespace Dnvlf.Compat;

/// <summary>
/// Compat patch: Windows paths reach the Linux file system.
///
/// Apps written for Windows build paths with backslashes ("Logging\\log.txt") and drive letters
/// ("C:\\Users\\Public\\export.csv"). On Linux a backslash is an ordinary file-name character, so such an app
/// creates files named "MyPod\Logging\log.txt", and drive paths do not exist. Windows also matches names
/// without regard to case. The patch detours <c>Path.GetFullPath</c>, which FileStream, File, Directory,
/// FileInfo, DirectoryInfo and FileSystemWatcher call with every path, and the file-name helpers of
/// <c>Path</c>:
/// - backslashes become slashes;
/// - a drive segment ("C:") starts the path again, as Path.Combine with a rooted path does on Windows;
/// - C:\Users\Public maps to the stand-in of the common folders (~/.local/share/dnvlf/common),
///   C:\ProgramData to its stand-in, C:\Users\&lt;name&gt; to the home folder, and the rest of a drive to
///   ~/.local/share/dnvlf/drive_&lt;letter&gt;; the folders that always exist on Windows (the drive root,
///   C:\Users\Public\Documents) are created on first use;
/// - when a translated path does not exist, each segment is looked up without regard to case.
/// Paths without a backslash or a colon pass through unchanged, so the patch costs nothing for Linux paths.
/// </summary>
internal static class WindowsPathPatch
{
    /// <summary>Folder under home that holds the stand-ins of drives.</summary>
    private const string DriveRootPrefix = ".local/share/dnvlf/drive_";

    /// <summary>How many distinct translations the compat log records.</summary>
    private const int MaxLoggedTranslations = 50;

    /// <summary>access() mode that tests existence.</summary>
    private const int ExistsMode = 0;

    /// <summary>Detours; kept so they stay installed.</summary>
    private static readonly List<Hook> Hooks = new List<Hook>();

    /// <summary>Translations already logged.</summary>
    private static readonly ConcurrentDictionary<string, bool> Logged = new ConcurrentDictionary<string, bool>(StringComparer.Ordinal);

    /// <summary>Number of entries in <see cref="Logged"/>; ConcurrentDictionary.Count takes every lock.</summary>
    private static int loggedCount;

    /// <summary>Folders <see cref="EnsureFolder"/> has created.</summary>
    private static readonly ConcurrentDictionary<string, bool> Created = new ConcurrentDictionary<string, bool>(StringComparer.Ordinal);

    /// <summary>The user's home folder.</summary>
    private static string home;

    [DllImport("libc", EntryPoint = "access", SetLastError = true)]
    private static extern int Access(string path, int mode);

    /// <summary>Installs the detours.</summary>
    public static void Install()
    {
        home = Environment.GetEnvironmentVariable("HOME") ?? "/";
        Type path = typeof(Path);
        Hooks.Add(new Hook(path.GetMethod(nameof(Path.GetFullPath), new[] { typeof(string) }),
            new Func<Func<string, string>, string, string>(GetFullPathDetour)));
        Hooks.Add(new Hook(path.GetMethod(nameof(Path.GetFullPath), new[] { typeof(string), typeof(string) }),
            new Func<Func<string, string, string>, string, string, string>((orig, value, basePath) => orig(Translate(value), Translate(basePath)))));
        foreach (string name in new[] { nameof(Path.GetFileName), nameof(Path.GetFileNameWithoutExtension), nameof(Path.GetDirectoryName), nameof(Path.GetExtension) })
        {
            Hooks.Add(new Hook(path.GetMethod(name, new[] { typeof(string) }),
                new Func<Func<string, string>, string, string>((orig, value) => orig(value?.Replace('\\', '/')))));
        }
        Diagnostics.Append(Diagnostics.CompatLogName,
            "# compat patch installed: Windows paths (backslashes, drive letters, case) in Path.GetFullPath and the Path name helpers");
    }

    /// <summary>
    /// GetFullPath of a translated path; a Windows path that is relative is matched without regard to case
    /// once it is absolute (<see cref="Translate"/> has matched an absolute one already).
    /// </summary>
    private static string GetFullPathDetour(Func<string, string> orig, string value)
    {
        string translated = Translate(value);
        string full = orig(translated);
        if (ReferenceEquals(translated, value) || Path.IsPathRooted(translated) || Access(full, ExistsMode) == 0)
        {
            return full;
        }
        return MatchCase(full);
    }

    /// <summary>Translates a Windows path; other paths come back unchanged (the same string).</summary>
    /// <param name="path">A path as the app wrote it.</param>
    /// <returns>The Linux path.</returns>
    public static string Translate(string path)
    {
        if (path == null || (path.IndexOf('\\') < 0 && path.IndexOf(':') < 0))
        {
            return path;
        }
        string slashed = path.Replace('\\', '/');
        int drive = LastDriveSegment(slashed);
        if (drive < 0 && slashed == path)
        {
            return path;
        }
        string translated = drive < 0 ? slashed : MapDrive(char.ToLowerInvariant(slashed[drive]), slashed.Substring(Math.Min(slashed.Length, drive + 3)));
        if (translated.StartsWith("//", StringComparison.Ordinal))
        {
            return translated;
        }
        // A relative result is matched once GetFullPath has made it absolute.
        string resolved = !Path.IsPathRooted(translated) || Access(translated, ExistsMode) == 0 ? translated : MatchCase(translated);
        if (Volatile.Read(ref loggedCount) < MaxLoggedTranslations && Logged.TryAdd(path, true))
        {
            Interlocked.Increment(ref loggedCount);
            Diagnostics.Append(Diagnostics.CompatLogName, "COMPAT path " + path + " -> " + resolved);
        }
        return resolved;
    }

    /// <summary>Index of the last "X:" segment (at the start or after a slash, before a slash or the end); -1 when none.</summary>
    private static int LastDriveSegment(string path)
    {
        for (int colon = path.LastIndexOf(':'); colon >= 1; colon = colon > 1 ? path.LastIndexOf(':', colon - 1) : -1)
        {
            int letter = colon - 1;
            bool startsSegment = letter == 0 || path[letter - 1] == '/';
            bool endsSegment = colon + 1 == path.Length || path[colon + 1] == '/';
            if (startsSegment && endsSegment && char.IsAsciiLetter(path[letter]))
            {
                return letter;
            }
        }
        return -1;
    }

    /// <summary>Maps a path below a drive to its Linux stand-in.</summary>
    /// <param name="letter">The drive letter, lower case.</param>
    /// <param name="rest">The path below the drive root, with slashes.</param>
    private static string MapDrive(char letter, string rest)
    {
        string[] parts = rest.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (letter == 'c' && parts.Length >= 2 && Is(parts[0], "Users") && Is(parts[1], "Public"))
        {
            string common = Path.Combine(home, FolderPathPatch.CommonRoot);
            EnsureFolder(Path.Combine(common, "Documents"));
            return Join(common, parts.Skip(2));
        }
        if (letter == 'c' && parts.Length >= 1 && Is(parts[0], "ProgramData"))
        {
            return Join(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), parts.Skip(1));
        }
        if (letter == 'c' && parts.Length >= 2 && Is(parts[0], "Users"))
        {
            return Join(home, parts.Skip(2));
        }
        string root = Path.Combine(home, DriveRootPrefix + letter);
        EnsureFolder(root);
        return Join(root, parts);
    }

    /// <summary>Creates, once, a folder that always exists on Windows (a drive root, C:\Users\Public\Documents).</summary>
    private static void EnsureFolder(string folder)
    {
        if (!Created.TryAdd(folder, true))
        {
            return;
        }
        try
        {
            Directory.CreateDirectory(folder);
        }
        catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
        {
            Diagnostics.Append(Diagnostics.CompatLogName, "COMPAT path: cannot create " + folder + ": " + e.Message);
        }
    }

    /// <summary>Whether two names are equal without regard to case.</summary>
    private static bool Is(string name, string expected)
    {
        return string.Equals(name, expected, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>A folder followed by path segments.</summary>
    private static string Join(string folder, IEnumerable<string> parts)
    {
        StringBuilder path = new StringBuilder(folder.TrimEnd('/'));
        foreach (string part in parts)
        {
            path.Append('/').Append(part);
        }
        return path.Length == 0 ? "/" : path.ToString();
    }

    /// <summary>
    /// Looks up each segment of a path that does not exist without regard to case, as Windows does; segments
    /// with no match (a file about to be created) stay as written.
    /// </summary>
    private static string MatchCase(string path)
    {
        if (!path.StartsWith('/'))
        {
            return path;
        }
        string[] parts = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        string current = "/";
        for (int index = 0; index < parts.Length; index++)
        {
            string exact = current.TrimEnd('/') + "/" + parts[index];
            if (Access(exact, ExistsMode) == 0)
            {
                current = exact;
                continue;
            }
            string match = null;
            try
            {
                match = Directory.EnumerateFileSystemEntries(current).FirstOrDefault(entry => Is(entry.Substring(entry.LastIndexOf('/') + 1), parts[index]));
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
            }
            if (match == null)
            {
                return Join(current, parts.Skip(index));
            }
            current = match;
        }
        return current;
    }
}
