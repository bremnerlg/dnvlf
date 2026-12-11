using System;
using Dnvlf.Run.Hook;

namespace Dnvlf.Compat;

/// <summary>
/// The compatibility patches: in-memory detours that restore .NET Framework behaviour an app relies
/// on and that .NET on Linux removed. A patch that fails is logged and the others still install.
/// </summary>
internal static class CompatPatches
{
    /// <summary>Installs every patch that applies to this app.</summary>
    public static void InstallAll()
    {
        Install("FrameworkDefaults", FrameworkDefaultsPatch.Install);
        Install("FrameworkDefaults", FrameworkDefaultsPatch.Install);
        Install("GetFolderPath", FolderPathPatch.Install);
        Install("ThreadApartment", ThreadApartmentPatch.Install);
        Install("StrongNameKeyPair", StrongNamePatch.Install);
        Install("DispatcherInput", DispatcherInputPatch.Install);
        Install("DevExpress", DevExpressPatches.Install);
        DevExpressPatches.InstallOnLoad();
    }

    /// <summary>Runs one patch installer and logs a failure without stopping the others.</summary>
    /// <param name="name">Name of the patch for the log.</param>
    /// <param name="install">The installer.</param>
    private static void Install(string name, Action install)
    {
        try
        {
            install();
        }
        catch (Exception e)
        {
            Diagnostics.Append(Diagnostics.CompatLogName, "# compat patch FAILED: " + name + ": " + e);
        }
    }
}
