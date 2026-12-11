using System;
using System.IO;
using System.Reflection;
using System.Windows;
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
///
/// <c>BarPopupBase.GetPopupRoot</c>: reads <c>Popup._popupRoot</c> and unwraps it with the private
/// <c>get_Value</c> of .NET Framework's <c>SecurityCriticalDataForSet&lt;PopupRoot&gt;</c>. In LibreWPF, as in
/// .NET's WPF, the field is the <c>PopupRoot</c> itself and is null until the popup opens, so the unwrap
/// dereferences null. The patch returns the field's value, the object DevExpress gets on Windows.
///
/// <c>DXSplashScreen.Show</c>: DevExpress runs the splash screen as a window of its own UI thread. GLFW,
/// which LibreWPF's windows run on, delivers the events of every window on the main thread, so the
/// splash window's events reach it on the wrong thread and the process stops. The patch does not show
/// the splash screen: <c>DXSplashScreen.IsActive</c> stays false, which every caller checks before
/// closing it. The difference from Windows is the missing splash screen.
///
/// <c>DXWindow.CalcRootMargins</c>: a maximized DXWindow gives its content the margins between the window
/// rectangle and the monitor's work area, which on Windows hide the frame a maximized window has beyond the
/// work area and are never negative. On Linux the window manager decides whether a window is maximized (Xvfb
/// has none, Hyprland setups often ignore the request), so a window that WPF reports as maximized can lie
/// inside the work area, and the negative margins make the content larger than the window: the ribbon of a
/// centred layout ends up beyond the right edge. The patch raises each negative side to 0, so the content
/// fills the window, as it does on Windows.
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

    /// <summary>Method of <c>DXWindow</c> that computes the margins of a maximized window's content.</summary>
    private const string CalcRootMarginsName = "CalcRootMargins";

    /// <summary>The detour on <c>CalcRootMargins</c>; kept so it stays installed.</summary>
    private static Hook rootMarginsHook;

    /// <summary>Signature of the original <c>CalcRootMargins</c>, with the window as the first parameter.</summary>
    private delegate Thickness OrigCalcRootMargins(object window);

    /// <summary>Signature of the detour on <c>CalcRootMargins</c>.</summary>
    private delegate Thickness DetourCalcRootMargins(OrigCalcRootMargins orig, object window);

    /// <summary>Type that reads the popup root of a WPF popup.</summary>
    private const string BarPopupTypeName = "DevExpress.Xpf.Bars.BarPopupBase";

    /// <summary>Method of <c>BarPopupBase</c> that reads the popup root.</summary>
    private const string GetPopupRootName = "GetPopupRoot";

    /// <summary>Private field of <c>Popup</c> that holds its <c>PopupRoot</c>.</summary>
    private const string PopupRootField = "_popupRoot";

    /// <summary>Type of the DevExpress splash screen.</summary>
    private const string SplashTypeName = "DevExpress.Xpf.Core.DXSplashScreen";

    /// <summary>Name of the splash screen's show methods.</summary>
    private const string SplashShowName = "Show";

    /// <summary>Parameter count of the non-generic <c>Show</c> that every other overload calls.</summary>
    private const int SplashShowParameterCount = 4;

    /// <summary>The detour on <c>GetPopupRoot</c>; kept so it stays installed.</summary>
    private static Hook popupRootHook;

    /// <summary>The detour on <c>DXSplashScreen.Show</c>; kept so it stays installed.</summary>
    private static Hook splashHook;

    /// <summary>The <c>_popupRoot</c> field of <c>Popup</c>, read by the <c>GetPopupRoot</c> detour.</summary>
    private static FieldInfo popupRootField;

    /// <summary>Signature of the original <c>GetPopupRoot</c>.</summary>
    private delegate object OrigGetPopupRoot(object popup);

    /// <summary>Signature of the detour on <c>GetPopupRoot</c>.</summary>
    private delegate object DetourGetPopupRoot(OrigGetPopupRoot orig, object popup);

    /// <summary>Signature of the original <c>DXSplashScreen.Show</c> with four parameters.</summary>
    private delegate void OrigSplashShow(object windowCreator, object splashScreenCreator, object windowParameter, object splashParameter);

    /// <summary>Signature of the detour on <c>DXSplashScreen.Show</c>.</summary>
    private delegate void DetourSplashShow(OrigSplashShow orig, object windowCreator, object splashScreenCreator, object windowParameter, object splashParameter);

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
        try
        {
            Type window = args.LoadedAssembly.GetType(DxWindowTypeName, true);
            MethodInfo calcRootMargins = window.GetMethod(CalcRootMarginsName, BindingFlags.Instance | BindingFlags.NonPublic, Type.EmptyTypes)
                ?? throw new MissingMethodException(DxWindowTypeName, CalcRootMarginsName);
            rootMarginsHook = new Hook(calcRootMargins, new DetourCalcRootMargins(CalcRootMarginsDetour));
            Diagnostics.Append(Diagnostics.CompatLogName, "# compat patch installed: " + DxWindowTypeName + "." + CalcRootMarginsName
                + " (no negative margin)");
        }
        catch (Exception e)
        {
            Diagnostics.Append(Diagnostics.CompatLogName, "# compat patch FAILED: DXWindow.CalcRootMargins: " + e);
        }
        try
        {
            Type barPopup = args.LoadedAssembly.GetType(BarPopupTypeName, true);
            MethodInfo getPopupRoot = barPopup.GetMethod(GetPopupRootName, BindingFlags.Static | BindingFlags.NonPublic);
            Type popup = getPopupRoot.GetParameters()[0].ParameterType;
            popupRootField = popup.GetField(PopupRootField, BindingFlags.Instance | BindingFlags.NonPublic)
                ?? throw new MissingFieldException(popup.FullName, PopupRootField);
            popupRootHook = new Hook(getPopupRoot, new DetourGetPopupRoot(GetPopupRootDetour));
            Diagnostics.Append(Diagnostics.CompatLogName, "# compat patch installed: " + BarPopupTypeName + "." + GetPopupRootName
                + " (reads Popup._popupRoot)");
        }
        catch (Exception e)
        {
            Diagnostics.Append(Diagnostics.CompatLogName, "# compat patch FAILED: BarPopupBase.GetPopupRoot: " + e);
        }
        try
        {
            Type splash = args.LoadedAssembly.GetType(SplashTypeName, true);
            MethodInfo show = null;
            foreach (MethodInfo candidate in splash.GetMethods(BindingFlags.Static | BindingFlags.Public))
            {
                if (candidate.Name == SplashShowName && !candidate.IsGenericMethodDefinition
                    && candidate.GetParameters().Length == SplashShowParameterCount
                    && candidate.GetParameters()[0].ParameterType.IsGenericType)
                {
                    show = candidate;
                }
            }
            splashHook = new Hook(show, new DetourSplashShow(SplashShowDetour));
            Diagnostics.Append(Diagnostics.CompatLogName, "# compat patch installed: " + SplashTypeName + "." + SplashShowName
                + " (splash screen not shown)");
        }
        catch (Exception e)
        {
            Diagnostics.Append(Diagnostics.CompatLogName, "# compat patch FAILED: DXSplashScreen.Show: " + e);
        }
    }

    /// <summary>Detour body of <c>CalcRootMargins</c>: the original margins with each negative side raised to 0.</summary>
    /// <param name="orig">The original method.</param>
    /// <param name="window">The DXWindow.</param>
    /// <returns>The margins of the window's content.</returns>
    private static Thickness CalcRootMarginsDetour(OrigCalcRootMargins orig, object window)
    {
        Thickness margins = orig(window);
        return new Thickness(Math.Max(0, margins.Left), Math.Max(0, margins.Top), Math.Max(0, margins.Right), Math.Max(0, margins.Bottom));
    }

    /// <summary>Detour body of <c>GetPopupRoot</c>: returns the popup's <c>_popupRoot</c>.</summary>
    /// <param name="orig">The original method (not called).</param>
    /// <param name="popup">The popup.</param>
    /// <returns>The popup's <c>PopupRoot</c>, or null before the popup has opened.</returns>
    private static object GetPopupRootDetour(OrigGetPopupRoot orig, object popup)
    {
        return popupRootField.GetValue(popup);
    }

    /// <summary>Detour body of <c>DXSplashScreen.Show</c>: logs and shows nothing.</summary>
    /// <param name="orig">The original method (not called).</param>
    /// <param name="windowCreator">Unused.</param>
    /// <param name="splashScreenCreator">Unused.</param>
    /// <param name="windowParameter">Unused.</param>
    /// <param name="splashParameter">Unused.</param>
    private static void SplashShowDetour(OrigSplashShow orig, object windowCreator, object splashScreenCreator, object windowParameter, object splashParameter)
    {
        Diagnostics.Append(Diagnostics.CompatLogName, "COMPAT DXSplashScreen.Show: splash screen not shown");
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
