using System;
using System.Text;
using System.Threading;
using Dnvlf.Run.Hook;
using MonoMod.RuntimeDetour;

namespace Dnvlf.Compat;

/// <summary>
/// Compat patch: two .NET Framework behaviours that .NET removed and that apps written for it use.
///
/// Legacy code pages: .NET Framework has every Windows code page built in, so
/// <c>Encoding.GetEncoding(1252)</c> or <c>(1258)</c> just work. .NET only has the Unicode encodings, ASCII
/// and Latin-1 until an app registers <c>CodePagesEncodingProvider</c>; without it the call throws
/// <c>NotSupportedException</c>. The patch registers the provider, which ships with .NET, at startup.
///
/// <c>Thread.Abort</c>: .NET throws <c>PlatformNotSupportedException</c> because it cannot abort a thread.
/// The patch interrupts the target thread instead: a thread blocked in a wait, a sleep or a join gets
/// <c>ThreadInterruptedException</c> there, which ends a waiting worker much as the abort did; a thread that
/// is running ends when it next blocks. On the calling thread itself the patch throws
/// <c>ThreadInterruptedException</c> at once. Each call writes a line to the compat log.
/// </summary>
internal static class FrameworkDefaultsPatch
{
    /// <summary>Detour of <c>Thread.Abort()</c>; kept so it stays installed.</summary>
    private static Hook abortHook;

    /// <summary>Detour of <c>Thread.Abort(object)</c>; kept so it stays installed.</summary>
    private static Hook abortWithStateHook;

    /// <summary>Signature of <c>Thread.Abort()</c>.</summary>
    private delegate void OrigAbort(Thread self);

    /// <summary>Detour of <see cref="OrigAbort"/>.</summary>
    private delegate void DetourAbort(OrigAbort orig, Thread self);

    /// <summary>Signature of <c>Thread.Abort(object)</c>.</summary>
    private delegate void OrigAbortWithState(Thread self, object stateInfo);

    /// <summary>Detour of <see cref="OrigAbortWithState"/>.</summary>
    private delegate void DetourAbortWithState(OrigAbortWithState orig, Thread self, object stateInfo);

    /// <summary>Registers the code-page encodings and installs the <c>Thread.Abort</c> detours.</summary>
    public static void Install()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        abortHook = new Hook(typeof(Thread).GetMethod("Abort", Type.EmptyTypes), new DetourAbort(AbortDetour));
        abortWithStateHook = new Hook(typeof(Thread).GetMethod("Abort", new Type[] { typeof(object) }),
            new DetourAbortWithState(AbortWithStateDetour));
        Diagnostics.Append(Diagnostics.CompatLogName,
            "# compat patch installed: legacy code pages registered; Thread.Abort interrupts the thread");
    }

    /// <summary>Detour of <c>Thread.Abort()</c>.</summary>
    private static void AbortDetour(OrigAbort orig, Thread self)
    {
        Interrupt(self);
    }

    /// <summary>Detour of <c>Thread.Abort(object)</c>.</summary>
    private static void AbortWithStateDetour(OrigAbortWithState orig, Thread self, object stateInfo)
    {
        Interrupt(self);
    }

    /// <summary>Interrupts <paramref name="target"/>, or throws on the calling thread when it is the target.</summary>
    /// <param name="target">The thread the app aborts.</param>
    private static void Interrupt(Thread target)
    {
        Diagnostics.Append(Diagnostics.CompatLogName, "COMPAT Thread.Abort(" + (target.Name ?? "#" + target.ManagedThreadId)
            + ") -> Thread.Interrupt");
        if (target == Thread.CurrentThread)
        {
            throw new ThreadInterruptedException("Thread.Abort on the calling thread");
        }
        target.Interrupt();
    }
}
