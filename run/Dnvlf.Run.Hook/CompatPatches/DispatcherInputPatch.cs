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
    /// <summary>Host methods that GLFW callbacks call: input, window events, resize, render and close.</summary>
    private static readonly string[] EventMethods =
    {
        "OnPlatformInputReceived", "OnPlatformWindowEventReceived", "OnResize", "OnFramebufferResize", "OnRender", "OnClosing",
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
            MethodInfo method = host.GetMethod(EventMethods[i], HostMethodFlags)
                ?? throw new MissingMethodException(host.FullName, EventMethods[i]);
            hooks[i] = new Hook(method, DetourFor(EventMethods[i]));
        }
        MethodInfo pump = host.GetMethod(PumpMethod, HostMethodFlags) ?? throw new MissingMethodException(host.FullName, PumpMethod);
        hooks[EventMethods.Length] = new Hook(pump, new DetourPump(PumpDetour));
        Diagnostics.Append(Diagnostics.CompatLogName, "# compat patch installed: ProGpuWpfWindowHost events run as dispatcher work");
    }

    /// <summary>Returns the detour delegate for one event method.</summary>
    /// <param name="name">Name of the host method.</param>
    /// <returns>The detour.</returns>
    private static Delegate DetourFor(string name)
    {
        switch (name)
        {
            case "OnResize":
            case "OnFramebufferResize":
                return new DetourResize(ResizeDetour);
            case "OnRender":
                return new DetourRender(RenderDetour);
            case "OnClosing":
                return new DetourClosing(ClosingDetour);
            default:
                return new DetourPlatformEvent(PlatformEventDetour);
        }
    }

    /// <summary>Detour of the input and window-event methods.</summary>
    private static void PlatformEventDetour(OrigPlatformEvent orig, object host, object sender, object args)
    {
        Route(() => orig(host, sender, args));
    }

    /// <summary>Detour of the resize methods.</summary>
    private static void ResizeDetour(OrigResize orig, object host, Vector2D<int> size)
    {
        Route(() => orig(host, size));
    }

    /// <summary>Detour of <c>OnRender</c>.</summary>
    private static void RenderDetour(OrigRender orig, object host, double deltaSeconds)
    {
        Route(() => orig(host, deltaSeconds));
    }

    /// <summary>Detour of <c>OnClosing</c>.</summary>
    private static void ClosingDetour(OrigClosing orig, object host)
    {
        Route(() => orig(host));
    }

    /// <summary>
    /// Runs an event method. Inside a GLFW callback it runs as dispatcher work; an exception that no handler
    /// marks handled is kept for <see cref="PumpDetour"/>. Called from managed code it runs unchanged.
    /// </summary>
    /// <param name="body">The call of the original event method.</param>
    private static void Route(Action body)
    {
        Dispatcher dispatcher = Dispatcher.FromThread(Thread.CurrentThread);
        if (pumpDepth == 0 || dispatcher == null || dispatcher.HasShutdownFinished)
        {
            body();
            return;
        }
        try
        {
            dispatcher.Invoke(DispatcherPriority.Send, RunEventCallback, body);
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
        pumpDepth++;
        try
        {
            orig(window, externallyPumpedPopup, pumpModalEvents);
        }
        finally
        {
            pumpDepth--;
        }
        ExceptionDispatchInfo thrown = pending;
        pending = outer;
        thrown?.Throw();
    }
}
