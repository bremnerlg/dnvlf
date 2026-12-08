using System;
using System.IO;
using System.Reflection;
using System.Runtime.Loader;

namespace Dnvlf.Run.Hook;

/// <summary>
/// Resolves the dependencies of the hook itself (MonoMod and Mono.Cecil) from the folder that holds
/// Dnvlf.Run.Hook.dll. The runtime does not put a startup hook's folder on the trusted platform
/// assembly list, so without this handler the first compatibility patch that uses MonoMod fails with
/// FileNotFoundException.
/// </summary>
internal static class HookAssemblies
{
    /// <summary>Prefix of the detour library and its dependencies.</summary>
    private const string MonoModPrefix = "MonoMod.";

    /// <summary>Prefix of the Cecil assembly and its satellite assemblies.</summary>
    private const string CecilPrefix = "Mono.Cecil";

    /// <summary>Set once the handler is registered, so a second call does nothing.</summary>
    private static bool installed;

    /// <summary>
    /// Registers the resolver. Call this before any method that mentions a MonoMod or Mono.Cecil type
    /// is compiled, because the runtime resolves those assembly references when it compiles that method.
    /// </summary>
    public static void Install()
    {
        if (installed)
        {
            return;
        }
        installed = true;
        string folder = Path.GetDirectoryName(typeof(HookAssemblies).Assembly.Location);
        AssemblyLoadContext.Default.Resolving += (context, name) =>
        {
            if (name.Name == null
                || (!name.Name.StartsWith(MonoModPrefix, StringComparison.Ordinal)
                    && !name.Name.StartsWith(CecilPrefix, StringComparison.Ordinal)))
            {
                return null;
            }
            string path = Path.Combine(folder, name.Name + ".dll");
            return File.Exists(path) ? context.LoadFromAssemblyPath(path) : null;
        };
    }
}
