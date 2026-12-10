using System.Runtime.CompilerServices;
using Dnvlf.Compat;
using Dnvlf.Run.Hook;

/// <summary>
/// The entry point the .NET host calls for every assembly listed in DOTNET_STARTUP_HOOKS, before the
/// Main method of the app. The host looks the type up by this exact name, without a namespace.
/// </summary>
internal class StartupHook
{
    /// <summary>
    /// Prepares the process for a .NET Framework WPF exe running on LibreWPF: resolves the hook's own
    /// dependencies, registers the portable window host, installs the binding redirects of the exe's
    /// .config file, makes the app's own assemblies and native libraries visible, starts the
    /// diagnostic logs, and installs the compatibility patches.
    /// </summary>
    public static void Initialize()
    {
        string appPath = AppInfo.GetAppPath();
        HookAssemblies.Install();
        LibreWinFormsRegistration.Register();
        LibreWpfRegistration.Register();
        BindingRedirects.Install(appPath);
        AppAssemblyResolver.Install(appPath);
        MissingLog.Install(appPath);
        ExceptionLog.Install();
        InstallCompatPatches();
        ExitAfterRender.Install(appPath);
    }

    /// <summary>
    /// Installs the MonoMod-based patches. Kept out of line so the runtime compiles this method, and
    /// resolves its MonoMod references, only after <see cref="HookAssemblies.Install"/> has registered
    /// the resolver for them.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void InstallCompatPatches()
    {
        CompatPatches.InstallAll();
    }
}
