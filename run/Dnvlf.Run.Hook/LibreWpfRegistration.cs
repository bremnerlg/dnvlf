using System.Runtime.CompilerServices;

namespace Dnvlf.Run.Hook;

/// <summary>
/// Does for an existing WPF exe what LibreWPF.Sdk's PortableBootstrap module initializer does for
/// an app that is built with that SDK: it registers the portable window host and clipboard service.
/// Without it Window.Show fails with "Portable media requires a registered portable window host".
/// </summary>
internal static class LibreWpfRegistration
{
    /// <summary>
    /// Runs the module constructors of the assemblies that hold Application and Clipboard, then
    /// registers the PresentationFramework window activation and the PresentationCore clipboard service.
    /// </summary>
    public static void Register()
    {
        RuntimeHelpers.RunModuleConstructor(typeof(System.Windows.Application).Module.ModuleHandle);
        RuntimeHelpers.RunModuleConstructor(typeof(System.Windows.Clipboard).Module.ModuleHandle);
        System.Windows.Media.ProGPU.WpfPortableWindowActivation.TryRegisterPresentationFrameworkActivation();
        System.Windows.Media.ProGPU.WpfPortableWindowActivation.TryRegisterPresentationCoreClipboardService();
    }
}
