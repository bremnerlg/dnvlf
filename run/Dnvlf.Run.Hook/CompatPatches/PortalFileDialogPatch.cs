using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using Dnvlf.Run.Hook;
using MonoMod.RuntimeDetour;
using ProGPU.Wpf.Interop;
using Tmds.DBus.Protocol;

namespace Dnvlf.Compat;

/// <summary>
/// Compat patch: file dialogs through the XDG desktop portal.
///
/// LibreWPF shows Open, Save and folder dialogs by running zenity or kdialog, after reducing the WPF filter
/// to bare patterns; without either program every dialog returns "cancelled". The patch detours LibreWPF's
/// dialog handler to ask the desktop portal (org.freedesktop.portal.FileChooser), which every desktop with
/// Flatpak support provides in its own look, with what the app set: the title, the filter names and patterns,
/// the selected filter (FilterIndex), the initial folder, the suggested file name, multiple selection, and
/// folders. A saved name without an extension gets DefaultExt, as the Windows dialog adds it. The dialog's own
/// prompts ("file not found", "replace existing file?") show without the Windows focus calls around them,
/// which need PresentationNative_cor3.dll. When there is no
/// session bus, no portal or a failed request, LibreWPF's own handler runs.
/// </summary>
internal static class PortalFileDialogPatch
{
    /// <summary>Bus name of the desktop portal.</summary>
    private const string PortalService = "org.freedesktop.portal.Desktop";

    /// <summary>Object path of the desktop portal.</summary>
    private const string PortalPath = "/org/freedesktop/portal/desktop";

    /// <summary>Interface of the file chooser portal.</summary>
    private const string FileChooserInterface = "org.freedesktop.portal.FileChooser";

    /// <summary>Interface whose Response signal ends a portal request.</summary>
    private const string RequestInterface = "org.freedesktop.portal.Request";

    /// <summary>Response code of a request the user completed.</summary>
    private const uint ResponseSuccess = 0;

    /// <summary>Dialog kinds LibreWPF passes.</summary>
    private const string SaveKind = "SaveFile", FolderKind = "PickFolder";

    /// <summary>The detours; kept so they stay installed.</summary>
    private static Hook dialogHook, promptHook;

    /// <summary>CommonItemDialog.DialogCaption, the caption of the dialog's prompts.</summary>
    private static PropertyInfo captionProperty;

    /// <summary>The session bus; null until first used or when it cannot be reached.</summary>
    private static DBusConnection session;

    /// <summary>Whether connecting to the session bus failed (the fallback is used from then on).</summary>
    private static bool sessionFailed;

    /// <summary>Counter that makes request tokens unique.</summary>
    private static int requestCounter;

    /// <summary>Installs the detour on LibreWPF's dialog handler.</summary>
    public static void Install()
    {
        Type activation = typeof(ProGPU.Wpf.Interop.PortableFileDialogRequest).Assembly.GetType("System.Windows.Media.ProGPU.WpfPortableWindowActivation")
            ?? Type.GetType("System.Windows.Media.ProGPU.WpfPortableWindowActivation, ProGPU.Wpf", true);
        MethodInfo show = activation.GetMethod("ShowPortableFileDialog", BindingFlags.Static | BindingFlags.NonPublic)
            ?? throw new MissingMethodException(activation.FullName, "ShowPortableFileDialog");
        dialogHook = new Hook(show, new Func<Func<PortableFileDialogRequest, PortableFileDialogResult>, PortableFileDialogRequest, PortableFileDialogResult>(ShowDetour));
        Type dialog = typeof(Microsoft.Win32.CommonItemDialog);
        captionProperty = dialog.GetProperty("DialogCaption", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
        MethodInfo prompt = dialog.GetMethod("MessageBoxWithFocusRestore", BindingFlags.Instance | BindingFlags.NonPublic,
            null, new[] { typeof(string), typeof(MessageBoxButton), typeof(MessageBoxImage) }, null)
            ?? throw new MissingMethodException(dialog.FullName, "MessageBoxWithFocusRestore");
        promptHook = new Hook(prompt, new Func<Func<Microsoft.Win32.CommonItemDialog, string, MessageBoxButton, MessageBoxImage, bool>,
            Microsoft.Win32.CommonItemDialog, string, MessageBoxButton, MessageBoxImage, bool>(PromptDetour));
        Diagnostics.Append(Diagnostics.CompatLogName, "# compat patch installed: file dialogs through the XDG desktop portal (FileChooser)");
    }

    /// <summary>Shows the dialog with the portal; LibreWPF's handler when the portal cannot be reached.</summary>
    private static PortableFileDialogResult ShowDetour(Func<PortableFileDialogRequest, PortableFileDialogResult> orig, PortableFileDialogRequest request)
    {
        DBusConnection bus = Session();
        if (bus == null)
        {
            return orig(request);
        }
        try
        {
            string[] paths = Task.Run(() => AskPortal(bus, request)).GetAwaiter().GetResult();
            return paths == null || paths.Length == 0 ? null : new PortableFileDialogResult(paths);
        }
        catch (DBusErrorReplyException e) when (e.ErrorName == "org.freedesktop.DBus.Error.ServiceUnknown" || e.ErrorName == "org.freedesktop.DBus.Error.UnknownMethod")
        {
            Diagnostics.Append(Diagnostics.CompatLogName, "COMPAT file dialog: no desktop portal (" + e.ErrorName + "); using LibreWPF's dialog");
            return orig(request);
        }
        catch (Exception e)
        {
            Diagnostics.Append(Diagnostics.CompatLogName, "COMPAT file dialog: the portal request failed (" + e.GetType().Name + ": " + e.Message
                + "); using LibreWPF's dialog");
            session?.Dispose();
            session = null;
            return orig(request);
        }
    }

    /// <summary>
    /// The dialog's own prompts ("file not found", "replace existing file?") without the Windows focus save
    /// and restore around them, which calls into PresentationNative_cor3.dll, a Windows-only library.
    /// </summary>
    private static bool PromptDetour(Func<Microsoft.Win32.CommonItemDialog, string, MessageBoxButton, MessageBoxImage, bool> orig,
        Microsoft.Win32.CommonItemDialog self, string message, MessageBoxButton buttons, MessageBoxImage image)
    {
        string caption = captionProperty?.GetValue(self) as string ?? "";
        return MessageBox.Show(message, caption, buttons, image, MessageBoxResult.OK, MessageBoxOptions.None) == MessageBoxResult.Yes;
    }

    /// <summary>The session bus, connected on first use; null when it cannot be reached.</summary>
    private static DBusConnection Session()
    {
        if (session != null || sessionFailed)
        {
            return session;
        }
        try
        {
            DBusConnection created = new DBusConnection(DBusAddress.Session);
            created.ConnectAsync().AsTask().GetAwaiter().GetResult();
            session = created;
        }
        catch (Exception e)
        {
            sessionFailed = true;
            Diagnostics.Append(Diagnostics.CompatLogName, "COMPAT file dialog: no session bus (" + e.Message + "); using LibreWPF's dialog");
        }
        return session;
    }

    /// <summary>Runs one portal request and returns the chosen paths; null when the user cancelled.</summary>
    private static async Task<string[]> AskPortal(DBusConnection bus, PortableFileDialogRequest request)
    {
        string token = "dnvlf" + Interlocked.Increment(ref requestCounter).ToString(System.Globalization.CultureInfo.InvariantCulture);
        string sender = bus.UniqueName.TrimStart(':').Replace('.', '_');
        string requestPath = PortalPath + "/request/" + sender + "/" + token;
        TaskCompletionSource<(uint Code, string[] Uris)> response = new TaskCompletionSource<(uint, string[])>(TaskCreationOptions.RunContinuationsAsynchronously);
        MatchRule rule = new MatchRule { Type = MessageType.Signal, Interface = RequestInterface, Member = "Response", Path = requestPath };
        using IDisposable subscription = await bus.AddMatchAsync(rule, (Message message, object state) => ReadResponse(message),
            (Notification<(uint, string[])> notification) =>
            {
                if (notification.HasValue)
                {
                    response.TrySetResult(notification.Value);
                }
                else if (notification.Exception != null)
                {
                    response.TrySetException(notification.Exception);
                }
                else
                {
                    response.TrySetCanceled();
                }
            }, emitOnCapturedContext: false).ConfigureAwait(false);
        await bus.CallMethodAsync(CreateRequest(bus, request, token)).ConfigureAwait(false);
        (uint code, string[] uris) = await response.Task.ConfigureAwait(false);
        if (code != ResponseSuccess)
        {
            return null;
        }
        string[] paths = uris.Select(uri => new Uri(uri).LocalPath).ToArray();
        if (request.Kind == SaveKind && paths.Length == 1 && Path.GetExtension(paths[0]).Length == 0 && !string.IsNullOrEmpty(request.DefaultExtension))
        {
            paths[0] += "." + request.DefaultExtension.TrimStart('.');
        }
        return paths;
    }

    /// <summary>Builds the OpenFile or SaveFile call.</summary>
    private static MessageBuffer CreateRequest(DBusConnection bus, PortableFileDialogRequest request, string token)
    {
        bool save = request.Kind == SaveKind;
        bool folder = request.Kind == FolderKind;
        List<(string Name, string[] Patterns)> filters = folder ? new List<(string, string[])>() : ParseFilter(request.Filter);
        string title = string.IsNullOrEmpty(request.Title) ? (save ? "Save As" : folder ? "Select Folder" : "Open") : request.Title;
        string startFolder = StartFolder(request);
        MessageWriter writer = bus.GetMessageWriter();
        try
        {
            writer.WriteMethodCallHeader(PortalService, PortalPath, FileChooserInterface, save ? "SaveFile" : "OpenFile", "ssa{sv}", MessageFlags.None);
            writer.WriteString("");
            writer.WriteString(title);
            ArrayStart options = writer.WriteDictionaryStart();
            writer.WriteDictionaryEntryStart();
            writer.WriteString("handle_token");
            writer.WriteVariantString(token);
            writer.WriteDictionaryEntryStart();
            writer.WriteString("modal");
            writer.WriteVariantBool(true);
            if (!save)
            {
                writer.WriteDictionaryEntryStart();
                writer.WriteString("multiple");
                writer.WriteVariantBool(request.AllowMultipleSelection);
                writer.WriteDictionaryEntryStart();
                writer.WriteString("directory");
                writer.WriteVariantBool(folder);
            }
            if (filters.Count > 0)
            {
                writer.WriteDictionaryEntryStart();
                writer.WriteString("filters");
                writer.WriteSignature("a(sa(us))");
                ArrayStart list = writer.WriteArrayStart(DBusType.Struct);
                foreach ((string name, string[] patterns) in filters)
                {
                    WriteFilter(ref writer, name, patterns);
                }
                writer.WriteArrayEnd(list);
                int selected = Math.Clamp(request.FilterIndex, 1, filters.Count) - 1;
                writer.WriteDictionaryEntryStart();
                writer.WriteString("current_filter");
                writer.WriteSignature("(sa(us))");
                WriteFilter(ref writer, filters[selected].Name, filters[selected].Patterns);
            }
            if (save && !string.IsNullOrEmpty(request.SuggestedItemName))
            {
                writer.WriteDictionaryEntryStart();
                writer.WriteString("current_name");
                writer.WriteVariantString(Path.GetFileName(WindowsPathPatch.Translate(request.SuggestedItemName)));
            }
            if (startFolder != null)
            {
                writer.WriteDictionaryEntryStart();
                writer.WriteString("current_folder");
                writer.WriteSignature("ay");
                writer.WriteArray(Encoding.UTF8.GetBytes(startFolder + "\0"));
            }
            writer.WriteDictionaryEnd(options);
            return writer.CreateMessage();
        }
        finally
        {
            writer.Dispose();
        }
    }

    /// <summary>Writes one (sa(us)) filter: its name and glob patterns.</summary>
    private static void WriteFilter(ref MessageWriter writer, string name, string[] patterns)
    {
        writer.WriteStructureStart();
        writer.WriteString(name);
        ArrayStart globs = writer.WriteArrayStart(DBusType.Struct);
        foreach (string pattern in patterns)
        {
            writer.WriteStructureStart();
            writer.WriteUInt32(0);
            writer.WriteString(pattern);
        }
        writer.WriteArrayEnd(globs);
    }

    /// <summary>The folder the dialog opens in: InitialDirectory, the suggested file's folder, DefaultDirectory.</summary>
    private static string StartFolder(PortableFileDialogRequest request)
    {
        foreach (string candidate in new[] { request.InitialDirectory, Path.GetDirectoryName(WindowsPathPatch.Translate(request.SuggestedItemName ?? "")), request.DefaultDirectory })
        {
            string folder = string.IsNullOrEmpty(candidate) ? null : Path.GetFullPath(WindowsPathPatch.Translate(candidate));
            if (folder != null && Directory.Exists(folder))
            {
                return folder;
            }
        }
        return null;
    }

    /// <summary>
    /// Splits a WPF filter ("CSV files|*.csv|All files|*.*") into names and patterns; "*.*" becomes "*",
    /// which matches names without a dot too, as on Windows, and letters match either case
    /// (<see cref="IgnoreCase"/>).
    /// </summary>
    private static List<(string Name, string[] Patterns)> ParseFilter(string filter)
    {
        List<(string, string[])> filters = new List<(string, string[])>();
        string[] parts = (filter ?? "").Split('|');
        for (int index = 0; index + 1 < parts.Length; index += 2)
        {
            string[] patterns = parts[index + 1].Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(pattern => pattern == "*.*" ? "*" : IgnoreCase(pattern)).ToArray();
            if (patterns.Length > 0)
            {
                filters.Add((parts[index].Trim(), patterns));
            }
        }
        return filters;
    }

    /// <summary>
    /// A glob whose letters match either case ("*.ezi" becomes "*.[eE][zZ][iI]"): Windows matches dialog
    /// filters without regard to case, the portal's file choosers (GTK, KDE) with it. Letters already inside
    /// a bracket expression stay as written.
    /// </summary>
    private static string IgnoreCase(string pattern)
    {
        StringBuilder result = new StringBuilder(pattern.Length * 4);
        bool inBrackets = false;
        foreach (char character in pattern)
        {
            if (character == '[')
            {
                inBrackets = true;
            }
            else if (character == ']')
            {
                inBrackets = false;
            }
            char lower = char.ToLowerInvariant(character);
            char upper = char.ToUpperInvariant(character);
            if (inBrackets || lower == upper)
            {
                result.Append(character);
            }
            else
            {
                result.Append('[').Append(lower).Append(upper).Append(']');
            }
        }
        return result.ToString();
    }

    /// <summary>Reads Response(u code, a{sv} results): the code and the "uris" result.</summary>
    private static (uint, string[]) ReadResponse(Message message)
    {
        Reader reader = message.GetBodyReader();
        uint code = reader.ReadUInt32();
        Dictionary<string, VariantValue> results = reader.ReadDictionaryOfStringToVariantValue();
        string[] uris = results.TryGetValue("uris", out VariantValue value) && value.Type == VariantValueType.Array ? value.GetArray<string>() : Array.Empty<string>();
        return (code, uris);
    }
}
