using System.Threading;
using Dnvlf.Run.Hook;
using MonoMod.RuntimeDetour;
using ProGPU.Backend;

namespace Dnvlf.Compat;

/// <summary>
/// Compat patch: modal dialogs open whether or not the X11 window manager takes the modal hint.
///
/// Before LibreWPF runs a dialog in an X11 window, it asks the window manager to mark it modal
/// (_NET_WM_STATE_MODAL) and throws PlatformNotSupportedException when the hint is not confirmed: under an X
/// server without a window manager (Xvfb), or with a window manager that does not implement the EWMH modal
/// state. The hint only lets the window manager keep the dialog above its owner; WPF's ShowDialog still
/// disables the owner windows itself, and Windows opens a dialog in every case. The patch detours
/// <c>SilkWindowController.TryBeginModalHint</c>: when the hint is not taken, it reports success with no hint
/// held, which LibreWPF handles as a dialog that needs no hint released, and writes one line to the compat log.
/// </summary>
internal static class ModalHintPatch
{
    /// <summary>The detour; kept so it stays installed.</summary>
    private static Hook hintHook;

    /// <summary>Whether the compat log has the fallback line.</summary>
    private static int logged;

    /// <summary>Signature of TryBeginModalHint.</summary>
    private delegate bool OrigTryBeginModalHint(SilkWindowController self, out NativeWindowModalHint hint);

    /// <summary>Detour of <see cref="OrigTryBeginModalHint"/>.</summary>
    private delegate bool DetourTryBeginModalHint(OrigTryBeginModalHint orig, SilkWindowController self, out NativeWindowModalHint hint);

    /// <summary>Installs the detour.</summary>
    public static void Install()
    {
        hintHook = new Hook(typeof(SilkWindowController).GetMethod(nameof(SilkWindowController.TryBeginModalHint)),
            new DetourTryBeginModalHint(TryBeginModalHintDetour));
        Diagnostics.Append(Diagnostics.CompatLogName, "# compat patch installed: modal dialogs without the X11 modal hint when the window manager does not take it");
    }

    /// <summary>The original; when it fails, success with no hint.</summary>
    private static bool TryBeginModalHintDetour(OrigTryBeginModalHint orig, SilkWindowController self, out NativeWindowModalHint hint)
    {
        if (orig(self, out hint))
        {
            return true;
        }
        if (Interlocked.Exchange(ref logged, 1) == 0)
        {
            Diagnostics.Append(Diagnostics.CompatLogName, "COMPAT the X11 window manager did not take the modal hint; dialogs open without it");
        }
        hint = null;
        return true;
    }
}
