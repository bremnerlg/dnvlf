using System;
using System.Threading;
using Dnvlf.Run.Hook;
using MonoMod.RuntimeDetour;

namespace Dnvlf.Compat;

/// <summary>
/// Compat patch: <c>Thread.SetApartmentState</c> and <c>Thread.TrySetApartmentState</c> with
/// <see cref="ApartmentState.STA"/>. On .NET Framework (Windows) a thread can be marked
/// single-threaded-apartment before it starts; WPF and DevExpress do this for their UI threads (for
/// example the splash screen thread). On Linux .NET throws PlatformNotSupportedException
/// ("COM Interop is not supported on this platform") for STA because there is no COM. This patch
/// accepts STA as a no-op on such threads (they run as ordinary threads: without COM there is no
/// apartment to enter) and leaves every other call, including MTA, to the original method.
/// </summary>
internal static class ThreadApartmentPatch
{
    /// <summary>Detour of <c>SetApartmentState</c>; kept so it stays installed.</summary>
    private static Hook setHook;

    /// <summary>Detour of <c>TrySetApartmentState</c>; kept so it stays installed.</summary>
    private static Hook trySetHook;

    /// <summary>Original <c>SetApartmentState</c>.</summary>
    private delegate void OrigSet(Thread self, ApartmentState state);

    /// <summary>Detour signature for <c>SetApartmentState</c>.</summary>
    private delegate void DetourSet(OrigSet orig, Thread self, ApartmentState state);

    /// <summary>Original <c>TrySetApartmentState</c>.</summary>
    private delegate bool OrigTrySet(Thread self, ApartmentState state);

    /// <summary>Detour signature for <c>TrySetApartmentState</c>.</summary>
    private delegate bool DetourTrySet(OrigTrySet orig, Thread self, ApartmentState state);

    /// <summary>Installs both detours.</summary>
    public static void Install()
    {
        var set = typeof(Thread).GetMethod("SetApartmentState", new Type[] { typeof(ApartmentState) });
        var trySet = typeof(Thread).GetMethod("TrySetApartmentState", new Type[] { typeof(ApartmentState) });
        setHook = new Hook(set, new DetourSet(SetDetour));
        trySetHook = new Hook(trySet, new DetourTrySet(TrySetDetour));
        Diagnostics.Append(Diagnostics.CompatLogName, "# compat patch installed: Thread.SetApartmentState / TrySetApartmentState (STA accepted)");
    }

    /// <summary>Detour body for <c>SetApartmentState</c>: STA is accepted without effect.</summary>
    private static void SetDetour(OrigSet orig, Thread self, ApartmentState state)
    {
        if (state == ApartmentState.STA)
        {
            return;
        }
        orig(self, state);
    }

    /// <summary>Detour body for <c>TrySetApartmentState</c>: STA reports success without effect.</summary>
    private static bool TrySetDetour(OrigTrySet orig, Thread self, ApartmentState state)
    {
        if (state == ApartmentState.STA)
        {
            return true;
        }
        return orig(self, state);
    }
}
