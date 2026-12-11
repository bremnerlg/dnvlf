using System;
using System.Diagnostics;
using System.Reflection;
using System.Windows;
using Dnvlf.Run.Hook;
using MonoMod.RuntimeDetour;

namespace Dnvlf.Compat;

/// <summary>
/// Compat patch: the clipboard shows what other apps copy.
///
/// LibreWPF keeps the first text it reads from the system clipboard, and everything the app itself copies,
/// for the rest of the process: after that, text copied in another app never reaches Paste. On Windows the
/// clipboard always holds the last copy, from any app. The patch detours
/// <c>PortableClipboardService.TryGetDataObject</c>: when the system clipboard's text differs from the text
/// LibreWPF holds, another app has copied since, and LibreWPF reads the clipboard again. The app's own text
/// copies stay while the system clipboard still holds their text, and its copies without text (an image, a
/// custom format) while the system clipboard's text stays as it was. The system clipboard is
/// read at most once per <see cref="RecheckInterval"/>, since reading it runs a clipboard program and Paste
/// commands ask often.
/// </summary>
internal static class ClipboardPatch
{
    /// <summary>Shortest time between two reads of the system clipboard.</summary>
    private static readonly TimeSpan RecheckInterval = TimeSpan.FromSeconds(1);

    /// <summary>The detour; kept so it stays installed.</summary>
    private static Hook getHook;

    /// <summary>Private fields of PortableClipboardService.</summary>
    private static FieldInfo dataObjectField, managedStateField, getTextField, syncField;

    /// <summary>When the system clipboard was last read.</summary>
    private static readonly Stopwatch SinceCheck = new Stopwatch();

    /// <summary>
    /// The system clipboard's text at the last read: a copy without text (an image, a custom format) stays
    /// until this text changes, which means another app has copied.
    /// </summary>
    private static string lastSystemText;

    /// <summary>Whether <see cref="lastSystemText"/> holds a read.</summary>
    private static bool systemTextSeen;

    /// <summary>Signature of TryGetDataObject.</summary>
    private delegate bool OrigTryGetDataObject(out IDataObject dataObject);

    /// <summary>Detour of <see cref="OrigTryGetDataObject"/>.</summary>
    private delegate bool DetourTryGetDataObject(OrigTryGetDataObject orig, out IDataObject dataObject);

    /// <summary>Installs the detour.</summary>
    public static void Install()
    {
        Type service = typeof(UIElement).Assembly.GetType("System.Windows.PortableClipboardService", true);
        const BindingFlags Private = BindingFlags.Static | BindingFlags.NonPublic;
        dataObjectField = service.GetField("s_dataObject", Private) ?? throw new MissingFieldException(service.FullName, "s_dataObject");
        managedStateField = service.GetField("s_hasManagedClipboardState", Private) ?? throw new MissingFieldException(service.FullName, "s_hasManagedClipboardState");
        getTextField = service.GetField("s_getText", Private) ?? throw new MissingFieldException(service.FullName, "s_getText");
        syncField = service.GetField("s_sync", Private) ?? throw new MissingFieldException(service.FullName, "s_sync");
        MethodInfo tryGet = service.GetMethod("TryGetDataObject", Private) ?? throw new MissingMethodException(service.FullName, "TryGetDataObject");
        getHook = new Hook(tryGet, new DetourTryGetDataObject(TryGetDataObjectDetour));
        Diagnostics.Append(Diagnostics.CompatLogName, "# compat patch installed: clipboard follows copies made in other apps");
    }

    /// <summary>Forgets what LibreWPF holds when another app has copied since, then runs the original.</summary>
    private static bool TryGetDataObjectDetour(OrigTryGetDataObject orig, out IDataObject dataObject)
    {
        if (SinceCheck.IsRunning && SinceCheck.Elapsed < RecheckInterval)
        {
            return orig(out dataObject);
        }
        object sync = syncField.GetValue(null);
        bool held;
        lock (sync)
        {
            held = dataObjectField.GetValue(null) != null || (bool)managedStateField.GetValue(null);
        }
        if (held && getTextField.GetValue(null) is Func<string> getText)
        {
            SinceCheck.Restart();
            string systemText = getText();
            lock (sync)
            {
                IDataObject current = dataObjectField.GetValue(null) as IDataObject;
                string heldText = TextOf(current);
                bool otherAppCopied = heldText != null
                    ? !string.Equals(systemText, heldText, StringComparison.Ordinal)
                    : systemTextSeen && !string.Equals(systemText, lastSystemText, StringComparison.Ordinal);
                if (otherAppCopied)
                {
                    dataObjectField.SetValue(null, null);
                    managedStateField.SetValue(null, false);
                }
                lastSystemText = systemText;
                systemTextSeen = true;
            }
        }
        return orig(out dataObject);
    }

    /// <summary>The Unicode text of a data object; null when it has none.</summary>
    private static string TextOf(IDataObject data)
    {
        try
        {
            return data != null && data.GetDataPresent(DataFormats.UnicodeText) ? data.GetData(DataFormats.UnicodeText) as string : null;
        }
        catch (Exception e) when (e is System.Runtime.InteropServices.COMException || e is InvalidOperationException)
        {
            return null;
        }
    }
}
