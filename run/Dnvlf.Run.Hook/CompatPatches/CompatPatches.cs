using System;
using System.Collections.Generic;
using System.Reflection;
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
        Install("WindowsPath", WindowsPathPatch.Install);
        Install("ProcessStart", ProcessStartPatch.Install);
        Install("GetFolderPath", FolderPathPatch.Install);
        Install("ThreadApartment", ThreadApartmentPatch.Install);
        Install("StrongNameKeyPair", StrongNamePatch.Install);
        Install("DispatcherInput", DispatcherInputPatch.Install);
        Install("ModalHint", ModalHintPatch.Install);
        Install("EffectPasses", EffectPassesPatch.Install);
        Install("PortalFileDialog", PortalFileDialogPatch.Install);
        Install("Clipboard", ClipboardPatch.Install);
        Install("LicenseKeys", LicenseKeysPatch.Install);
        Install("ScreenBridge", ScreenBridge.Install);
        Install("NativeBridges", NativeBridges.Install);
        Install("DevExpress", DevExpressPatches.Install);
        DevExpressPatches.InstallOnLoad();
        InstallOnLoad("System.Management", "Management", ManagementPatch.Install);
        InstallOnLoad("System.IO.Ports", "SerialPort", SerialPortPatch.Install);
        InstallOnLoad("InTheHand.Net.Personal", "Bluetooth", BluetoothPatch.Install);
    }

    /// <summary>Patches waiting for their assembly, by assembly name.</summary>
    private static readonly Dictionary<string, (string Name, Action Install)> Pending = new Dictionary<string, (string, Action)>(StringComparer.Ordinal);

    /// <summary>
    /// Installs a patch of a framework assembly when the app first loads it, so apps that never use it do not
    /// pay for it. Installs at once when the assembly is already loaded.
    /// </summary>
    /// <param name="assemblyName">Simple name of the assembly the patch detours.</param>
    /// <param name="name">Name of the patch for the log.</param>
    /// <param name="install">The installer.</param>
    private static void InstallOnLoad(string assemblyName, string name, Action install)
    {
        lock (Pending)
        {
            if (Pending.Count == 0)
            {
                AppDomain.CurrentDomain.AssemblyLoad += OnAssemblyLoad;
            }
            Pending[assemblyName] = (name, install);
        }
        foreach (Assembly loaded in AppDomain.CurrentDomain.GetAssemblies())
        {
            InstallFor(loaded);
        }
    }

    /// <summary>Installs the patch waiting for a loaded assembly.</summary>
    private static void OnAssemblyLoad(object sender, AssemblyLoadEventArgs args)
    {
        InstallFor(args.LoadedAssembly);
    }

    /// <summary>Installs, once, the patch that waits for an assembly.</summary>
    private static void InstallFor(Assembly assembly)
    {
        string assemblyName = assembly.GetName().Name;
        (string Name, Action Install) patch;
        lock (Pending)
        {
            if (assemblyName == null || !Pending.Remove(assemblyName, out patch))
            {
                return;
            }
        }
        Install(patch.Name, patch.Install);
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
