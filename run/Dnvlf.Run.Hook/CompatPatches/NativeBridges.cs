using System;
using System.IO;
using System.Runtime.InteropServices;
using Dnvlf.Run.Hook;

namespace Dnvlf.Compat;

/// <summary>
/// Passes the managed answers of Win32 functions (BluetoothRemoveDevice, GetCursorPos, the monitor
/// functions, GetWindowRect and GetClientRect) to the Win32 stand-in library.
///
/// install.sh installs one stand-in library and links every stand-in name (user32.dll.so, libuser32.dll.so,
/// bluetoothapis.dll.so and the others) to it, so the dynamic loader maps it once, whichever name the
/// runtime's probing or the hook's resolver opens, and one attach at startup reaches every caller.
/// </summary>
internal static class NativeBridges
{
    /// <summary>Any name of the stand-in library.</summary>
    private const string StandInName = "user32.dll.so";

    /// <summary>Loads the stand-in library and attaches the bridges; without it, nothing happens.</summary>
    public static void Install()
    {
        if (!NativeLibrary.TryLoad(Path.Combine(AppInfo.GetFrameworkFolder(), StandInName), out IntPtr library))
        {
            Diagnostics.Append(Diagnostics.CompatLogName, "COMPAT native bridges: no Win32 stand-in library in the framework");
            return;
        }
        BluetoothPatch.AttachNativeBridge(library);
        ScreenBridge.AttachNativeBridge(library);
        Diagnostics.Append(Diagnostics.CompatLogName, "# compat patch installed: managed answers for the Win32 stand-ins (Bluetooth removal, cursor, monitors, window rectangles)");
    }
}
