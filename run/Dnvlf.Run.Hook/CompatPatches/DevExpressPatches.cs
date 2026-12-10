using System;
using System.IO;
using System.Reflection;
using Mono.Cecil.Cil;
using MonoMod.Cil;
using Dnvlf.Run.Hook;
using MonoMod.RuntimeDetour;

namespace Dnvlf.Compat;

/// <summary>
/// Compat patches for the DevExpress v22.1 WPF controls, installed only when their assemblies are in
/// the app folder.
///
/// <c>ApplicationThemeHelper.IsWebApp()</c>: the .NET Framework build decides "is this an ASP.NET
/// app" from <c>AppDomain.CurrentDomain.SetupInformation.AppDomainManagerType</c>. That property does
/// not exist on .NET (Core), so <c>IsWebApp()</c> cannot even be compiled (MissingMethodException
/// when it is first called), which breaks DevExpress's module initializer and every later DevExpress
/// use. A member cannot be added to a framework type, and <c>IsWebApp()</c> itself cannot be detoured
/// (every detour API compiles the original first; a native redirect of its entry stub was tried and
/// was bypassed by the call site). The patch rewrites, in memory, the single call instruction in its
/// only caller, <c>UpdateApplicationThemeName()</c>, replacing <c>call IsWebApp</c> by
/// <c>ldc.i4.0</c> (false). False is what <c>IsWebApp()</c> returns in a normal Windows desktop
/// application.
///
/// <c>SvgImageSourceConverter</c>: its static constructor and registration methods reflect into
/// private members of .NET Framework's System.Xaml and WPF's binding engine, which have a different
/// layout in LibreWPF. The field-name literal is corrected for .NET (Core); the two registration
/// methods are made no-ops. The no-ops are not the Windows result: DevExpress's SVG converter is then
/// not registered with the BAML parser's member table, so an SVG source given to a plain
/// <c>Image.Source</c> is not converted by DevExpress.
///
/// <c>DXWindow.PatchIcon</c>: picks the frame of the window icon closest to the small-icon size from
/// <c>BitmapFrame.Decoder.Frames</c>. Under LibreWPF the frame list of an icon set from XAML can be
/// missing, and the method dereferences the null frame. On a <c>NullReferenceException</c> the patch
/// logs what was missing and sets <c>SmallIcon</c> to the icon itself, which is DevExpress's own
/// result when it finds no frame. The difference from Windows is an icon that is not scaled down.
/// </summary>
internal static class DevExpressPatches
{
    /// <summary>Assembly that holds the theme helper.</summary>
    private const string DataDesktopAssembly = "DevExpress.Data.Desktop.v22.1";

    /// <summary>Full name of the type.</summary>
    private const string HelperTypeName = "DevExpress.Xpf.Core.ApplicationThemeHelper";

    /// <summary>Method that contains the call to patch.</summary>
    private const string CallerName = "UpdateApplicationThemeName";

    /// <summary>Method whose call is replaced by false.</summary>
    private const string IsWebAppName = "IsWebApp";

    /// <summary>Assembly that holds the SVG image-source converter.</summary>
    private const string XpfCoreAssembly = "DevExpress.Xpf.Core.v22.1";

    /// <summary>Type that registers DevExpress's SVG converter with the XAML parser.</summary>
    private const string SvgConverterTypeName = "DevExpress.Xpf.Core.Internal.SvgImageSourceConverter";

    /// <summary>Method that patches the XAML parser's internals.</summary>
    private const string RegisterParserName = "RegisterXamlParserConverter";

    /// <summary>Method that registers the default value converter in WPF's data-binding engine.</summary>
    private const string RegisterEngineName = "Register";

    /// <summary>Field name DevExpress looks for in <c>TypeConverterAttribute</c> (the .NET Framework field).</summary>
    private const string FrameworkConverterField = "typeName";

    /// <summary>The same field in .NET (Core): the backing field of the <c>ConverterTypeName</c> property.</summary>
    private const string CoreConverterField = "<ConverterTypeName>k__BackingField";

    /// <summary>The IL hook on the theme helper; kept so it stays installed.</summary>
    private static ILHook callerHook;

    /// <summary>The detour on <c>RegisterXamlParserConverter</c>; kept so it stays installed.</summary>
    private static Hook svgHook;

    /// <summary>The detour on <c>Register</c>; kept so it stays installed.</summary>
    private static Hook svgRegisterHook;

    /// <summary>The IL hook on the converter's static constructor; kept so it stays installed.</summary>
    private static ILHook svgCctorHook;

    /// <summary>Type of the DevExpress window.</summary>
    private const string DxWindowTypeName = "DevExpress.Xpf.Core.DXWindow";

    /// <summary>Method of <c>DXWindow</c> that derives the small icon from the window icon.</summary>
    private const string PatchIconName = "PatchIcon";

    /// <summary>Property of <c>DXWindow</c> that holds the small icon.</summary>
    private const string SmallIconName = "SmallIcon";

    /// <summary>The detour on <c>PatchIcon</c>; kept so it stays installed.</summary>
    private static Hook patchIconHook;



    /// <summary>Signature of the detour on the registration methods.</summary>
    private delegate void DetourRegister(Action orig);

    /// <summary>Signature of the original <c>PatchIcon</c>, with the window as the first parameter.</summary>
    private delegate void OrigPatchIcon(object window, object newVal);

    /// <summary>Signature of the detour on <c>PatchIcon</c>.</summary>
    private delegate void DetourPatchIcon(OrigPatchIcon orig, object window, object newVal);

    /// <summary>Installs the theme-helper patch when the DevExpress assembly is in the app folder.</summary>
    public static void Install()
    {
        if (!IsApplicable())
        {
            return;
        }
        Assembly asm = Assembly.Load(DataDesktopAssembly);
        Type type = asm.GetType(HelperTypeName, true);
        const BindingFlags all = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
        MethodInfo caller = type.GetMethod(CallerName, all);
        callerHook = new ILHook(caller, ReplaceIsWebAppCall);
        Diagnostics.Append(Diagnostics.CompatLogName, "# compat patch installed: " + HelperTypeName + "." + CallerName
            + " (call " + IsWebAppName + " -> false)");
    }

    /// <summary>Subscribes to assembly loading so the SVG patch is applied when DevExpress.Xpf.Core is loaded.</summary>
    public static void InstallOnLoad()
    {
        if (!IsApplicable())
        {
            return;
        }
        AppDomain.CurrentDomain.AssemblyLoad += OnAssemblyLoad;
    }

    /// <summary>Returns whether the DevExpress desktop assemblies are in the app folder.</summary>
    /// <returns>True when <c>DevExpress.Data.Desktop.v22.1.dll</c> exists beside the exe.</returns>
    private static bool IsApplicable()
    {
        string folder = Path.GetDirectoryName(Path.GetFullPath(AppInfo.GetAppPath()));
        return File.Exists(Path.Combine(folder, DataDesktopAssembly + ".dll"));
    }

    /// <summary>Applies the SVG patch when DevExpress.Xpf.Core has been loaded.</summary>
    /// <param name="sender">Unused.</param>
    /// <param name="args">The loaded assembly.</param>
    private static void OnAssemblyLoad(object sender, AssemblyLoadEventArgs args)
    {
        if (svgHook != null || args.LoadedAssembly.GetName().Name != XpfCoreAssembly)
        {
            return;
        }
        try
        {
            Type type = args.LoadedAssembly.GetType(SvgConverterTypeName, true);
            MethodInfo method = type.GetMethod(RegisterParserName, BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
            svgHook = new Hook(method, new DetourRegister(RegisterDetour));
            MethodInfo register = type.GetMethod(RegisterEngineName, BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
            svgRegisterHook = new Hook(register, new DetourRegister(RegisterDetour));
            svgCctorHook = new ILHook(type.TypeInitializer, RenameConverterField);
            Diagnostics.Append(Diagnostics.CompatLogName, "# compat patch installed: " + SvgConverterTypeName + "."
                + RegisterParserName + " (no-op)");
        }
        catch (Exception e)
        {
            Diagnostics.Append(Diagnostics.CompatLogName, "# compat patch FAILED: SvgImageSourceConverter: " + e);
        }
        try
        {
            Type window = args.LoadedAssembly.GetType(DxWindowTypeName, true);
            MethodInfo patchIcon = window.GetMethod(PatchIconName, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            patchIconHook = new Hook(patchIcon, new DetourPatchIcon(PatchIconDetour));
            Diagnostics.Append(Diagnostics.CompatLogName, "# compat patch installed: " + DxWindowTypeName + "." + PatchIconName
                + " (no frame -> the icon itself)");
        }
        catch (Exception e)
        {
            Diagnostics.Append(Diagnostics.CompatLogName, "# compat patch FAILED: DXWindow.PatchIcon: " + e);
        }
    }



    /// <summary>
    /// Detour body of <c>PatchIcon</c>: runs the original; when it dereferences a missing frame, logs
    /// what was missing and sets <c>SmallIcon</c> to the icon, as DevExpress does when it finds no frame.
    /// </summary>
    /// <param name="orig">The original method.</param>
    /// <param name="window">The DXWindow.</param>
    /// <param name="newVal">The new window icon.</param>
    private static void PatchIconDetour(OrigPatchIcon orig, object window, object newVal)
    {
        try
        {
            orig(window, newVal);
        }
        catch (NullReferenceException)
        {
            object decoder = newVal?.GetType().GetProperty("Decoder")?.GetValue(newVal);
            object frames = decoder?.GetType().GetProperty("Frames")?.GetValue(decoder);
            string found = decoder == null ? "no decoder" : frames == null ? "no frame list" : "frames: " + ((System.Collections.ICollection)frames).Count;
            Diagnostics.Append(Diagnostics.CompatLogName, "COMPAT DXWindow.PatchIcon: " + newVal?.GetType().Name + ", " + found
                + " -> SmallIcon is the icon itself");
            PropertyInfo smallIcon = window.GetType().GetProperty(SmallIconName, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            smallIcon.SetValue(window, newVal);
        }
    }

    /// <summary>
    /// IL manipulator for the static constructor of <c>SvgImageSourceConverter</c>: DevExpress sets the
    /// converter type name of <c>ImageSource</c>'s <c>TypeConverterAttribute</c> through the private field
    /// <c>typeName</c> of .NET Framework. The field has a different name in .NET (Core), so the field-name
    /// literal is replaced; the effect is the same as on Windows.
    /// </summary>
    /// <param name="il">IL of the static constructor.</param>
    private static void RenameConverterField(ILContext il)
    {
        var cursor = new ILCursor(il);
        cursor.GotoNext(i => i.OpCode == OpCodes.Ldstr && (string)i.Operand == FrameworkConverterField);
        cursor.Next.Operand = CoreConverterField;
    }

    /// <summary>Detour body: does nothing.</summary>
    /// <param name="orig">The original method (not called).</param>
    private static void RegisterDetour(Action orig)
    {
    }

    /// <summary>IL manipulator: replaces the call to <c>IsWebApp</c> by <c>ldc.i4.0</c>.</summary>
    /// <param name="il">IL of the caller.</param>
    private static void ReplaceIsWebAppCall(ILContext il)
    {
        var cursor = new ILCursor(il);
        cursor.GotoNext(i => i.OpCode == OpCodes.Call && i.Operand is Mono.Cecil.MethodReference m && m.Name == IsWebAppName);
        cursor.Next.OpCode = OpCodes.Ldc_I4_0;
        cursor.Next.Operand = null;
    }
}
