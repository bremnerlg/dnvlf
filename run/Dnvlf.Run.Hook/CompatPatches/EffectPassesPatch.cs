using System;
using System.Collections.Generic;
using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;
using Dnvlf.Run.Hook;
using MonoMod.RuntimeDetour;
using ProGPU.Scene;

namespace Dnvlf.Compat;

/// <summary>
/// Opt-in compat patch: elements with a drop shadow are drawn without the shadow.
///
/// LibreWPF draws an element with a drop shadow in extra passes: the element into an offscreen texture,
/// the shadow computed from it, then both onto the window. Without a GPU (lavapipe renders on the CPU)
/// these passes take about a quarter of each frame in a themed app such as MyPod, where control
/// templates put shadows on buttons and panels. With <see cref="Variable"/> set to "off", the patch
/// detours <c>Compositor.ApplyAndDrawEffect</c>: an element whose effect is a <c>DropShadowEffect</c> is
/// drawn directly in the normal pass, as LibreWPF draws an element without an effect, and its shadow is
/// left out. An element that draws only its shadow (<c>DrawSource</c> false), which templates use as a
/// soft background, and every other effect keep their passes. The difference from Windows is the missing
/// shadows under elements.
/// </summary>
internal static class EffectPassesPatch
{
    /// <summary>Variable that turns drop shadows off.</summary>
    public const string Variable = "DNVLF_DROP_SHADOWS";

    /// <summary>Value of <see cref="Variable"/> that turns drop shadows off.</summary>
    private const string Off = "off";

    /// <summary>The detour; kept so it stays installed.</summary>
    private static Hook effectHook;

    /// <summary>Signature of Compositor.ApplyAndDrawEffect.</summary>
    private delegate void OrigApplyAndDrawEffect(Compositor self, Visual element, Matrix4x4 parentTransform);

    /// <summary>Detour of <see cref="OrigApplyAndDrawEffect"/>.</summary>
    private delegate void DetourApplyAndDrawEffect(OrigApplyAndDrawEffect orig, Compositor self, Visual element, Matrix4x4 parentTransform);

    /// <summary>The elements the compositor is drawing without their effect.</summary>
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_elementsRenderingEffects")]
    private static extern ref HashSet<Visual> ElementsRenderingEffects(Compositor compositor);

    /// <summary>Compositor.CompileVisualTreeCore, which draws an element and its children.</summary>
    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "CompileVisualTreeCore")]
    private static extern void CompileVisualTreeCore(Compositor compositor, Visual node, Matrix4x4 parentTransform, Vector2? offsetOverride,
        bool includeLocalTransform, bool includeLocalVisualState, bool includeLocalOpacityOnly);

    /// <summary>Installs the detour when <see cref="Variable"/> is "off".</summary>
    public static void Install()
    {
        if (!string.Equals(Environment.GetEnvironmentVariable(Variable), Off, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }
        MethodInfo apply = typeof(Compositor).GetMethod("ApplyAndDrawEffect", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new MissingMethodException(typeof(Compositor).FullName, "ApplyAndDrawEffect");
        effectHook = new Hook(apply, new DetourApplyAndDrawEffect(ApplyAndDrawEffectDetour));
        Diagnostics.Append(Diagnostics.CompatLogName, "# compat patch installed: drop shadows not drawn (" + Variable + "=" + Off + ")");
    }

    /// <summary>An element with a drop shadow drawn directly without the shadow; any other effect through the original.</summary>
    private static void ApplyAndDrawEffectDetour(OrigApplyAndDrawEffect orig, Compositor self, Visual element, Matrix4x4 parentTransform)
    {
        HashSet<Visual> withoutEffect = ElementsRenderingEffects(self);
        if (element.Effect is not DropShadowEffect { DrawSource: true } || !withoutEffect.Add(element))
        {
            orig(self, element, parentTransform);
            return;
        }
        try
        {
            CompileVisualTreeCore(self, element, parentTransform, null, includeLocalTransform: true, includeLocalVisualState: true, includeLocalOpacityOnly: false);
        }
        finally
        {
            withoutEffect.Remove(element);
        }
    }
}
