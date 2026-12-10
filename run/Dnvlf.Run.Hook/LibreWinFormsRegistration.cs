namespace Dnvlf.Run.Hook;

/// <summary>
/// Does for an existing WPF exe what LibreWPF.Sdk's PortableBootstrap does for an app built with that SDK
/// and LibreWinForms: registers the LibreWinForms ProGPU backend and enables WindowsFormsHost interop.
/// Without it any use of WinForms (for example DevExpress bars calling Application.AddMessageFilter) fails
/// with "No LibreWinForms platform backend is registered". Runs before the WPF registration, as the SDK does.
/// </summary>
internal static class LibreWinFormsRegistration
{
    /// <summary>Registers the backend, then WindowsFormsHost interop.</summary>
    public static void Register()
    {
        LibreWinForms.ProGPU.ProGpuPlatform.Register();
        System.Windows.Forms.Integration.WindowsFormsHost.EnableWindowsFormsInterop();
    }
}
