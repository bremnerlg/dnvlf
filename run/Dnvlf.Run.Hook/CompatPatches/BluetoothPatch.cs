using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Dnvlf.Bluetooth;
using Dnvlf.Run.Hook;
using InTheHand.Net.Bluetooth.Factory;
using MonoMod.RuntimeDetour;

namespace Dnvlf.Compat;

/// <summary>
/// Compat patch: Bluetooth through BlueZ.
///
/// 32feet.NET (InTheHand.Net.Personal) builds its list of stacks once, on first use, from the Windows stacks
/// it knows; on Linux none loads and every call throws "No supported Bluetooth protocol stack found". The
/// patch detours that step to try <see cref="BluezFactory"/> first; when there is no system bus or no
/// adapter, the original runs and fails as on a Windows PC without a radio, and the next use tries again.
///
/// <c>BluetoothAPIs.dll!BluetoothRemoveDevice</c> is answered by the Win32 stand-in, which calls
/// <see cref="RemoveDevice"/> once <see cref="AttachNativeBridge"/> has passed it to a loaded stand-in.
/// </summary>
internal static class BluetoothPatch
{
    /// <summary>Win32 error of a device that is not known.</summary>
    private const uint ErrorNotFound = 1168;

    /// <summary>Export of the stand-ins that takes the managed BluetoothRemoveDevice.</summary>
    private const string RemoveDeviceSetter = "dnvlf_set_bluetooth_remove_device";

    /// <summary>Detour of BluetoothFactory.GetStacks_inLock; kept so it stays installed.</summary>
    private static Hook stacksHook;

    /// <summary>The private list of stacks.</summary>
    private static FieldInfo factoriesField;

    /// <summary>Installs the stack detour; called once InTheHand.Net.Personal has loaded.</summary>
    public static void Install()
    {
        Type factory = typeof(BluetoothFactory);
        factoriesField = factory.GetField("s_factories", BindingFlags.Static | BindingFlags.NonPublic)
            ?? throw new MissingFieldException(factory.FullName, "s_factories");
        MethodInfo getStacks = factory.GetMethod("GetStacks_inLock", BindingFlags.Static | BindingFlags.NonPublic)
            ?? throw new MissingMethodException(factory.FullName, "GetStacks_inLock");
        stacksHook = new Hook(getStacks, new Action<Action>(GetStacksDetour));
        Diagnostics.Append(Diagnostics.CompatLogName, "# compat patch installed: 32feet Bluetooth stack on BlueZ");
    }

    /// <summary>Uses BlueZ when it has an adapter, else the original stacks (which fail on Linux).</summary>
    private static void GetStacksDetour(Action orig)
    {
        try
        {
            factoriesField.SetValue(null, new List<BluetoothFactory> { new BluezFactory() });
        }
        catch (PlatformNotSupportedException e)
        {
            Diagnostics.Append(Diagnostics.CompatLogName, "COMPAT Bluetooth: " + e.Message + " 32feet reports no stack.");
            orig();
        }
    }

    /// <summary>Passes the managed BluetoothRemoveDevice to a Win32 stand-in that takes it.</summary>
    /// <param name="library">Handle of a loaded native library.</param>
    public static unsafe void AttachNativeBridge(IntPtr library)
    {
        if (NativeLibrary.TryGetExport(library, RemoveDeviceSetter, out IntPtr setter))
        {
            ((delegate* unmanaged<delegate* unmanaged<ulong, uint>, void>)setter)(&RemoveDevice);
        }
    }

    /// <summary>BluetoothRemoveDevice for the stand-in: ERROR_SUCCESS, or ERROR_NOT_FOUND.</summary>
    [UnmanagedCallersOnly]
    private static uint RemoveDevice(ulong address)
    {
        try
        {
            return Bluez.RemoveByAddress(address) ? 0 : ErrorNotFound;
        }
        catch (Exception e)
        {
            Diagnostics.Append(Diagnostics.CompatLogName, "COMPAT BluetoothRemoveDevice failed: " + e);
            return ErrorNotFound;
        }
    }
}
