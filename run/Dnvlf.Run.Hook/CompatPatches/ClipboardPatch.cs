using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Dnvlf.Run.Hook;
using MonoMod.RuntimeDetour;

namespace Dnvlf.Compat;

/// <summary>
/// Compat patch: the clipboard shows what other apps copy, and other apps get the app's image copies.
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
///
/// LibreWPF passes the system clipboard text only, and empties it when the app copies an image, so other apps
/// cannot paste the image. The patch also detours <c>PortableClipboardService.TrySetDataObject</c>: a copy with an
/// image and no text is held as LibreWPF holds it, and the image goes to the system clipboard as PNG
/// (<see cref="PngWriter"/>, as LibreWPF's encoders write BMP only) through
/// wl-copy (Wayland) or xclip (X11). When the program has taken it, the system clipboard's text as it reads then
/// becomes the text that stays unchanged until another app copies.
/// </summary>
internal static class ClipboardPatch
{
    /// <summary>Shortest time between two reads of the system clipboard.</summary>
    private static readonly TimeSpan RecheckInterval = TimeSpan.FromSeconds(1);

    /// <summary>Programs that put a PNG image on the system clipboard, tried in order: Wayland, then X11.</summary>
    private static readonly (string File, string Arguments)[] ImageCopyCommands =
    {
        ("wl-copy", "--type image/png"),
        ("xclip", "-selection clipboard -t image/png -i"),
    };

    /// <summary>Longest wait for a clipboard program to take an image.</summary>
    private static readonly TimeSpan ImageCopyTimeout = TimeSpan.FromSeconds(5);

    /// <summary>The detours; kept so they stay installed.</summary>
    private static Hook getHook, setHook;

    /// <summary>Whether a failure to publish an image has been logged, so the log gets one line.</summary>
    private static int imageFailureLogged;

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

    /// <summary>Signature of TrySetDataObject.</summary>
    private delegate bool OrigTrySetDataObject(IDataObject dataObject, bool copy);

    /// <summary>Detour of <see cref="OrigTrySetDataObject"/>.</summary>
    private delegate bool DetourTrySetDataObject(OrigTrySetDataObject orig, IDataObject dataObject, bool copy);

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
        MethodInfo trySet = service.GetMethod("TrySetDataObject", Private) ?? throw new MissingMethodException(service.FullName, "TrySetDataObject");
        setHook = new Hook(trySet, new DetourTrySetDataObject(TrySetDataObjectDetour));
        Diagnostics.Append(Diagnostics.CompatLogName, "# compat patch installed: clipboard follows copies made in other apps and gives them the app's images");
    }

    /// <summary>A copy with an image and no text: held as LibreWPF holds it, the image published as PNG; others: the original.</summary>
    private static bool TrySetDataObjectDetour(OrigTrySetDataObject orig, IDataObject dataObject, bool copy)
    {
        byte[] png = TextOf(dataObject) == null ? EncodePng(dataObject) : null;
        if (png == null)
        {
            return orig(dataObject, copy);
        }
        lock (syncField.GetValue(null))
        {
            dataObjectField.SetValue(null, dataObject);
            managedStateField.SetValue(null, true);
            systemTextSeen = false;
        }
        Task.Run(() => PublishImage(png, dataObject));
        return true;
    }

    /// <summary>The data object's image as PNG; null when it has none or it cannot be encoded.</summary>
    private static byte[] EncodePng(IDataObject data)
    {
        try
        {
            if (data == null || !data.GetDataPresent(DataFormats.Bitmap) || data.GetData(DataFormats.Bitmap) is not BitmapSource image)
            {
                return null;
            }
            BitmapSource bgra = image.Format == PixelFormats.Bgra32 ? image : new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0);
            int stride = bgra.PixelWidth * 4;
            byte[] pixels = new byte[stride * bgra.PixelHeight];
            bgra.CopyPixels(pixels, stride, 0);
            return PngWriter.Write(pixels, bgra.PixelWidth, bgra.PixelHeight, stride);
        }
        catch (Exception e)
        {
            LogImageFailure("encoding the image failed: " + e.Message);
            return null;
        }
    }

    /// <summary>
    /// Gives the image to the first clipboard program that takes it, then records the system clipboard's text,
    /// unless the app has copied again meanwhile.
    /// </summary>
    private static void PublishImage(byte[] png, IDataObject copied)
    {
        foreach ((string file, string arguments) in ImageCopyCommands)
        {
            try
            {
                ProcessStartInfo start = new ProcessStartInfo(file, arguments) { UseShellExecute = false, RedirectStandardInput = true };
                using Process process = Process.Start(start);
                using (Stream input = process.StandardInput.BaseStream)
                {
                    input.Write(png);
                }
                if (!process.WaitForExit(ImageCopyTimeout) || process.ExitCode != 0)
                {
                    continue;
                }
                string systemText = getTextField.GetValue(null) is Func<string> getText ? getText() : null;
                lock (syncField.GetValue(null))
                {
                    if (ReferenceEquals(dataObjectField.GetValue(null), copied))
                    {
                        lastSystemText = systemText;
                        systemTextSeen = true;
                    }
                }
                return;
            }
            catch (Exception e) when (e is Win32Exception || e is IOException || e is InvalidOperationException)
            {
                // The program is missing or failed; the next one is tried.
            }
        }
        LogImageFailure("neither wl-copy nor xclip took the image; other apps cannot paste it");
    }

    /// <summary>Logs the first failure to publish an image.</summary>
    private static void LogImageFailure(string what)
    {
        if (Interlocked.Exchange(ref imageFailureLogged, 1) == 0)
        {
            Diagnostics.Append(Diagnostics.CompatLogName, "COMPAT clipboard image: " + what);
        }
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
