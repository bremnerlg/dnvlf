using System;
using System.Collections.Generic;
using System.IO;

namespace Dnvlf.Run.Hook;

/// <summary>
/// Where "dnvlf run" looks for a native library that the runtime's own probing does not find. The startup
/// hook's resolver loads from these paths; "dnvlf audit" (which compiles this file too) checks the same ones.
/// </summary>
internal static class NativeProbe
{
    /// <summary>Name of the folder in the framework that holds the optional shim assemblies and libraries.</summary>
    public const string ShimFolderName = "shims";

    /// <summary>File name of the stand-in for the HASP dispatcher (see haspabsent.c), in <see cref="ShimFolderName"/>.</summary>
    public const string HaspAbsentLibrary = "libhaspabsent.so";

    /// <summary>Part of the name of the HASP dispatcher that the managed Aladdin wrapper requests on Linux.</summary>
    private const string HaspDispatcherMarker = "apidsp";

    /// <summary>Whether a library name is the HASP dispatcher, which <see cref="HaspAbsentLibrary"/> answers.</summary>
    public static bool IsHaspDispatcher(string libraryName)
    {
        return libraryName.IndexOf(HaspDispatcherMarker, StringComparison.OrdinalIgnoreCase) >= 0;
    }

    /// <summary>
    /// Returns the paths to try for a native library. First the framework's Win32 stand-in under its
    /// lower-case name with ".dll.so": Windows matches library names without regard to case and adds
    /// ".dll" itself, so <c>DllImport("UxTheme")</c>, <c>"User32.dll"</c> and <c>"gdi32"</c> all name a
    /// stand-in, which the runtime's own probing does not find. Then the files beside the exe.
    /// </summary>
    /// <param name="name">Library name without its folder.</param>
    /// <param name="appFolder">Folder of the exe.</param>
    /// <param name="frameworkFolder">Folder of the framework.</param>
    /// <returns>Candidate paths, in probe order.</returns>
    public static IEnumerable<string> Candidates(string name, string appFolder, string frameworkFolder)
    {
        string lower = name.ToLowerInvariant();
        string standIn = lower.EndsWith(".dll", StringComparison.Ordinal) ? lower.Substring(0, lower.Length - ".dll".Length) : lower;
        yield return Path.Combine(frameworkFolder, standIn + ".dll.so");
        yield return Path.Combine(appFolder, name);
        if (name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
        {
            string stem = name.Substring(0, name.Length - ".dll".Length);
            yield return Path.Combine(appFolder, stem + ".so");
            yield return Path.Combine(appFolder, "lib" + stem + ".so");
            yield return Path.Combine(appFolder, stem + ".dll.so");
            yield return Path.Combine(appFolder, "lib" + stem + ".dll.so");
        }
        else if (name.EndsWith(".so", StringComparison.OrdinalIgnoreCase))
        {
            yield return Path.Combine(appFolder, "lib" + name);
        }
    }
}
