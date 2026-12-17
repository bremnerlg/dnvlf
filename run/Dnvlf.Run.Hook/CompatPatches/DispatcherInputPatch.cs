using System;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Windows.Media.ProGPU;
using System.Windows.Threading;
using Dnvlf.Run.Hook;
using MonoMod.RuntimeDetour;
using Silk.NET.Maths;

namespace Dnvlf.Compat;

/// <summary>
/// Compat patch: window and input events from GLFW run as dispatcher work, as window messages do on Windows.
///
/// On Windows every window message reaches WPF inside <c>Dispatcher.PushFrame</c>, which installs a
/// <c>DispatcherSynchronizationContext</c>, and through <c>Dispatcher.WrappedInvoke</c>, which raises
/// <c>Dispatcher.UnhandledException</c> (<c>Application.DispatcherUnhandledException</c>) for an exception in a
/// handler. LibreWPF runs its main loop and every <c>ShowDialog</c> loop in
/// <c>ProGpuWpfWindowHost.RunPortableNativeLoop</c>, and GLFW calls the host's event methods from inside
/// <c>glfwPollEvents</c> with neither: an <c>await</c> in a click handler resumes on the thread pool, and an
/// exception in a handler reaches the native GLFW frame, where .NET can only end the process.
///
/// The patch runs each host event method (<see cref="EventMethods"/>) through the legacy
/// <c>Dispatcher.Invoke(DispatcherPriority.Send, DispatcherOperationCallback, object)</c>, which on the
/// dispatcher thread calls it at once with the synchronization context and the exception handling of a
/// dispatcher operation. An exception that no handler marks handled is kept and rethrown when
/// <c>ProGpuWpfWindowHost.PumpWindowEvents</c> returns to managed code, so it travels up the run loop to
/// <c>Application.Run</c> as it travels up <c>Dispatcher.Run</c> on Windows.
/// </summary>
internal static class DispatcherInputPatch
{
    /// <summary>Host methods that GLFW callbacks call (input, window events, resize, render and close), with their detours.</summary>
    private static readonly (string Name, Delegate Detour)[] EventMethods =
    {
        ("OnPlatformInputReceived", new DetourPlatformEvent(PlatformEventDetour)),
        ("OnPlatformWindowEventReceived", new DetourPlatformEvent(PlatformEventDetour)),
        ("OnResize", new DetourResize(ResizeDetour)),
        ("OnFramebufferResize", new DetourResize(ResizeDetour)),
        ("OnRender", new DetourRender(RenderDetour)),
        ("OnClosing", new DetourClosing(ClosingDetour)),
    };

    /// <summary>Host method that pumps the GLFW events of one window.</summary>
    private const string PumpMethod = "PumpWindowEvents";

    /// <summary>Binding flags of the host's event and pump methods.</summary>
    private const BindingFlags HostMethodFlags = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

    /// <summary>The detours; kept so they stay installed for the life of the process.</summary>
    private static readonly Hook[] hooks = new Hook[EventMethods.Length + 1];

    /// <summary>Number of <c>PumpWindowEvents</c> calls running on this thread; above 0 inside GLFW callbacks.</summary>
    [ThreadStatic]
    private static int pumpDepth;

    /// <summary>This thread's dispatcher, read at the first outermost pump and again after it shuts down; null when it has none.</summary>
    [ThreadStatic]
    private static Dispatcher pumpDispatcher;

    /// <summary>The first exception no handler marked handled since the innermost pump began.</summary>
    [ThreadStatic]
    private static ExceptionDispatchInfo pending;

    /// <summary>Callback handed to the dispatcher: runs the event method that its argument holds.</summary>
    private static readonly DispatcherOperationCallback RunEventCallback = RunEvent;

    /// <summary>Signature of <c>OnPlatformInputReceived</c> and <c>OnPlatformWindowEventReceived</c>.</summary>
    private delegate void OrigPlatformEvent(object host, object sender, object args);

    /// <summary>Detour of <see cref="OrigPlatformEvent"/>.</summary>
    private delegate void DetourPlatformEvent(OrigPlatformEvent orig, object host, object sender, object args);

    /// <summary>Signature of <c>OnResize</c> and <c>OnFramebufferResize</c>.</summary>
    private delegate void OrigResize(object host, Vector2D<int> size);

    /// <summary>Detour of <see cref="OrigResize"/>.</summary>
    private delegate void DetourResize(OrigResize orig, object host, Vector2D<int> size);

    /// <summary>Signature of <c>OnRender</c>.</summary>
    private delegate void OrigRender(object host, double deltaSeconds);

    /// <summary>Detour of <see cref="OrigRender"/>.</summary>
    private delegate void DetourRender(OrigRender orig, object host, double deltaSeconds);

    /// <summary>Signature of <c>OnClosing</c>.</summary>
    private delegate void OrigClosing(object host);

    /// <summary>Detour of <see cref="OrigClosing"/>.</summary>
    private delegate void DetourClosing(OrigClosing orig, object host);

    /// <summary>Signature of the static <c>PumpWindowEvents(IWindow, bool, Func&lt;bool&gt;)</c>.</summary>
    private delegate void OrigPump(object window, bool externallyPumpedPopup, Func<bool> pumpModalEvents);

    /// <summary>Detour of <see cref="OrigPump"/>.</summary>
    private delegate void DetourPump(OrigPump orig, object window, bool externallyPumpedPopup, Func<bool> pumpModalEvents);

    /// <summary>Installs the detours on the host's event methods and on <c>PumpWindowEvents</c>.</summary>
    public static void Install()
    {
        Type host = typeof(ProGpuWpfWindowHost);
        for (int i = 0; i < EventMethods.Length; i++)
        {
            MethodInfo method = host.GetMethod(EventMethods[i].Name, HostMethodFlags)
                ?? throw new MissingMethodException(host.FullName, EventMethods[i].Name);
            hooks[i] = new Hook(method, EventMethods[i].Detour);
        }
        MethodInfo pump = host.GetMethod(PumpMethod, HostMethodFlags) ?? throw new MissingMethodException(host.FullName, PumpMethod);
        hooks[EventMethods.Length] = new Hook(pump, new DetourPump(PumpDetour));
        Diagnostics.Append(Diagnostics.CompatLogName, "# compat patch installed: ProGpuWpfWindowHost events run as dispatcher work");
    }

    /// <summary>Detour of the input and window-event methods.</summary>
    private static void PlatformEventDetour(OrigPlatformEvent orig, object host, object sender, object args)
    {
        if (IsDirect())
        {
            orig(host, sender, args);
            return;
        }
        Route(() => orig(host, sender, args));
    }

    /// <summary>Detour of the resize methods.</summary>
    private static void ResizeDetour(OrigResize orig, object host, Vector2D<int> size)
    {
        if (IsDirect())
        {
            orig(host, size);
            return;
        }
        Route(() => orig(host, size));
    }

    /// <summary>Detour of <c>OnRender</c>.</summary>
    private static void RenderDetour(OrigRender orig, object host, double deltaSeconds)
    {
        if (IsDirect())
        {
            orig(host, deltaSeconds);
            return;
        }
        Route(() => orig(host, deltaSeconds));
    }

    /// <summary>Detour of <c>OnClosing</c>.</summary>
    private static void ClosingDetour(OrigClosing orig, object host)
    {
        if (IsDirect())
        {
            orig(host);
            return;
        }
        Route(() => orig(host));
    }

    /// <summary>
    /// Whether an event method runs unchanged: called from managed code rather than a GLFW callback, or on a
    /// thread without a running dispatcher. Checked before <see cref="Route"/> so the direct path allocates nothing.
    /// </summary>
    private static bool IsDirect()
    {
        return pumpDepth == 0 || pumpDispatcher == null || pumpDispatcher.HasShutdownFinished;
    }

    /// <summary>
    /// Runs an event method inside a GLFW callback as dispatcher work; an exception that no handler marks
    /// handled is kept for <see cref="PumpDetour"/>.
    /// </summary>
    /// <param name="body">The call of the original event method.</param>
    private static void Route(Action body)
    {
        try
        {
            pumpDispatcher.Invoke(DispatcherPriority.Send, RunEventCallback, body);
        }
        catch (Exception e)
        {
            if (pending == null)
            {
                pending = ExceptionDispatchInfo.Capture(e);
            }
            else
            {
                Diagnostics.Append(Diagnostics.CompatLogName, "COMPAT unhandled exception after an earlier one in the same pump: " + e);
            }
        }
    }

    /// <summary>Dispatcher callback: calls the event method in <paramref name="state"/>.</summary>
    /// <param name="state">The <see cref="Action"/> built by <see cref="Route"/>.</param>
    /// <returns>Always null.</returns>
    private static object RunEvent(object state)
    {
        ((Action)state)();
        return null;
    }

    /// <summary>
    /// Detour of <c>PumpWindowEvents</c>: counts the pump depth and, once GLFW has returned, rethrows the
    /// exception that a callback left unhandled.
    /// </summary>
    private static void PumpDetour(OrigPump orig, object window, bool externallyPumpedPopup, Func<bool> pumpModalEvents)
    {
        ExceptionDispatchInfo outer = pending;
        pending = null;
        if (pumpDepth == 0 && (pumpDispatcher == null || pumpDispatcher.HasShutdownFinished))
        {
            pumpDispatcher = Dispatcher.FromThread(Thread.CurrentThread);
        }
        pumpDepth++;
        ExceptionDispatchInfo thrown;
        try
        {
            orig(window, externallyPumpedPopup, pumpModalEvents);
        }
        catch when (pending != null)
        {
            Diagnostics.Append(Diagnostics.CompatLogName, "COMPAT unhandled exception in a pump that threw itself: " + pending.SourceException);
            throw;
        }
        finally
        {
            pumpDepth--;
            thrown = pending;
            pending = outer;
        }
        thrown?.Throw();
    }
}
