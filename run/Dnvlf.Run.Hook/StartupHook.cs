using Dnvlf.Run.Hook;

/// <summary>
/// The entry point the .NET host calls for every assembly listed in DOTNET_STARTUP_HOOKS, before the
/// Main method of the app. The host looks the type up by this exact name, without a namespace.
/// </summary>
internal class StartupHook
{
    /// <summary>
    /// Prepares the process for a .NET Framework WPF exe running on LibreWPF: registers the portable
    /// window host, installs the binding redirects of the exe's .config file, starts the log of
    /// assemblies and native libraries that cannot be found and, when DNVLF_EXIT_AFTER_RENDER is set,
    /// arranges the render marker and the exit of the app for tests.
    /// </summary>
    public static void Initialize()
    {
        string appPath = AppInfo.GetAppPath();
        LibreWpfRegistration.Register();
        BindingRedirects.Install(appPath);
        MissingLog.Install(appPath);
        ExitAfterRender.Install(appPath);
    }
}
