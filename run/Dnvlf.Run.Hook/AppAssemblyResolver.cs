using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Loader;

namespace Dnvlf.Run.Hook;

/// <summary>
/// Makes the layout of a .NET Framework application work on .NET: assemblies next to the exe are
/// loaded from the app folder (including satellite assemblies in culture folders), and native
/// libraries next to the exe are loaded by their Linux names.
///
/// The default load context only probes the trusted platform assembly list, which the host builds
/// from a deps.json. A .NET Framework exe has no deps.json, so without this resolver its own
/// assemblies are invisible. The managed handler replaces the generated deps.json that the first
/// MyPod runs needed; the native handler covers the Linux build of a vendor library and the Win32
/// stand-in libraries.
/// </summary>
internal static class AppAssemblyResolver
{
    /// <summary>Environment variable that disables loading the identity shims in the framework's shims folder.</summary>
    public const string NoIdentityShimsVariable = "DNVLF_NO_IDENTITY_SHIMS";

    /// <summary>Set once the handlers are registered, so a second call does nothing.</summary>
    private static bool installed;

    /// <summary>Folder of the exe, where its own assemblies and native libraries live.</summary>
    private static string appFolder = "";

    /// <summary>Folder of the optional shims inside the framework, or "" when identity shims are disabled.</summary>
    private static string shimFolder = "";

    /// <summary>Folder of the framework, which holds the Win32 stand-in libraries under lower-case names.</summary>
    private static string frameworkFolder = "";

    /// <summary>
    /// Registers the managed and native resolvers for the app.
    /// </summary>
    /// <param name="appPath">Absolute path of the exe.</param>
    public static void Install(string appPath)
    {
        if (installed)
        {
            return;
        }
        installed = true;
        appFolder = Path.GetDirectoryName(Path.GetFullPath(appPath));
        frameworkFolder = AppInfo.GetFrameworkFolder();
        bool identityShims = Environment.GetEnvironmentVariable(NoIdentityShimsVariable) != "1";
        if (identityShims)
        {
            shimFolder = Path.Combine(frameworkFolder, NativeProbe.ShimFolderName);
        }
        AssemblyLoadContext.Default.Resolving += OnResolving;
        AssemblyLoadContext.Default.ResolvingUnmanagedDll += OnResolvingUnmanagedDll;
    }

    /// <summary>
    /// Loads an assembly that the default binder could not find from the app folder, first in the
    /// culture folder of the request and then in the app folder itself. The framework's shims folder
    /// is tried last, so a shim never hides an assembly the app ships.
    /// </summary>
    /// <param name="context">Default load context.</param>
    /// <param name="name">Assembly that was requested.</param>
    /// <returns>The loaded assembly, or null when the app does not supply it.</returns>
    private static Assembly OnResolving(AssemblyLoadContext context, AssemblyName name)
    {
        if (name.Name == null)
        {
            return null;
        }
        foreach (string folder in CandidateFolders(name))
        {
            string path = Path.Combine(folder, name.Name + ".dll");
            if (!File.Exists(path))
            {
                continue;
            }
            try
            {
                Assembly loaded = context.LoadFromAssemblyPath(path);
                Diagnostics.Append(Diagnostics.CompatLogName, "ASSEMBLY " + name.FullName + " -> " + path);
                return loaded;
            }
            catch (BadImageFormatException)
            {
                // A native DLL with a managed name: leave it to the runtime's normal failure path.
            }
        }
        return null;
    }

    /// <summary>Returns the folders to probe for an assembly: the culture folder, the app folder, then the shims folder.</summary>
    /// <param name="name">Assembly that was requested.</param>
    /// <returns>Folders in probe order.</returns>
    private static IEnumerable<string> CandidateFolders(AssemblyName name)
    {
        if (!string.IsNullOrEmpty(name.CultureName))
        {
            yield return Path.Combine(appFolder, name.CultureName);
        }
        yield return appFolder;
        if (shimFolder.Length > 0)
        {
            yield return shimFolder;
        }
    }

    /// <summary>
    /// Loads a native library that the default resolver could not find from the app folder by its
    /// Linux name, and maps the HASP dispatcher to the "library absent" stand-in. Every other name is
    /// left unresolved, so the runtime raises DllNotFoundException as it normally would.
    /// </summary>
    /// <param name="assembly">Assembly whose P/Invoke asked for the library.</param>
    /// <param name="libraryName">Library name as written in the DllImport.</param>
    /// <returns>Handle of the loaded library, otherwise <see cref="IntPtr.Zero"/>.</returns>
    private static IntPtr OnResolvingUnmanagedDll(Assembly assembly, string libraryName)
    {
        if (NativeProbe.IsHaspDispatcher(libraryName))
        {
            return LoadHaspAbsent(assembly, libraryName);
        }
        string name = Path.GetFileName(libraryName);
        foreach (string candidate in NativeProbe.Candidates(name, appFolder, frameworkFolder))
        {
            if (NativeLibrary.TryLoad(candidate, out IntPtr handle))
            {
                Diagnostics.Append(Diagnostics.CompatLogName, "NATIVE " + libraryName + " -> " + candidate
                    + " (requested by " + assembly.GetName().Name + ")");
                return handle;
            }
        }
        return IntPtr.Zero;
    }

    /// <summary>
    /// Loads the HASP "library absent" stand-in. It reports HASP_HASP_NOT_FOUND for every call and
    /// never reports success, so the app takes its own no-key path.
    /// </summary>
    /// <param name="assembly">Assembly whose P/Invoke asked for the library.</param>
    /// <param name="libraryName">Name the managed wrapper requested.</param>
    /// <returns>Handle of the stand-in, or <see cref="IntPtr.Zero"/> when it is not installed.</returns>
    private static IntPtr LoadHaspAbsent(Assembly assembly, string libraryName)
    {
        if (shimFolder.Length == 0)
        {
            return IntPtr.Zero;
        }
        string path = Path.Combine(shimFolder, NativeProbe.HaspAbsentLibrary);
        if (!NativeLibrary.TryLoad(path, out IntPtr handle))
        {
            return IntPtr.Zero;
        }
        Diagnostics.Append(Diagnostics.CompatLogName, "NATIVE " + libraryName + " -> " + path
            + " (reports HASP_HASP_NOT_FOUND; requested by " + assembly.GetName().Name + ")");
        return handle;
    }
}
