using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection.PortableExecutable;
using System.Text;
using Dnvlf.Run.Hook;
using MonoMod.RuntimeDetour;

namespace Dnvlf.Compat;

/// <summary>
/// Compat patch: <c>Process.Start</c> as an app written for .NET Framework on Windows expects it.
///
/// On .NET Framework <c>UseShellExecute</c> defaults to true, so <c>Process.Start(folder)</c>,
/// <c>Process.Start("manual.pdf")</c> and <c>Process.Start("https://…")</c> open the item in its default
/// app; on .NET it defaults to false and those calls throw <c>Win32Exception</c>. Windows apps also start
/// explorer.exe and notepad.exe, and other .NET Framework exes, which Linux cannot run directly. The patch
/// detours <c>Process.Start()</c>, which every static Start overload calls:
/// - the file name and the arguments of explorer/notepad go through <see cref="WindowsPathPatch.Translate"/>;
/// - a bare file name that is in the app's folder ("Updater.exe") starts from there, as Windows looks there first;
/// - a folder, a URL or a file that is not executable opens with the shell (xdg-open), as on Windows;
/// - explorer.exe and notepad.exe open their argument with the shell;
/// - a .NET Framework exe (the app restarting itself, a companion tool) runs with "dnvlf run".
/// Every child loses the variables "dnvlf run" set for this app (its startup hook, the framework's native
/// folder, DOTNET_ROOT), which a child on Windows would not have.
/// </summary>
internal static class ProcessStartPatch
{
    /// <summary>Name of the dnvlf launcher.</summary>
    private const string Launcher = "dnvlf";

    /// <summary>Folder of the launcher when it is not on PATH.</summary>
    private const string LauncherFallbackFolder = ".local/bin";

    /// <summary>File name of the startup hook "dnvlf run" puts on DOTNET_STARTUP_HOOKS.</summary>
    private const string HookFileName = "Dnvlf.Run.Hook.dll";

    /// <summary>Folder of the framework that "dnvlf run" puts on LD_LIBRARY_PATH.</summary>
    private const string BareNameFolder = "dlopen";

    /// <summary>Explorer's switch that opens the folder of a file and selects the file.</summary>
    private const string SelectSwitch = "/select,";

    /// <summary>Windows programs that show a file or folder.</summary>
    private static readonly string[] ShellPrograms = { "explorer", "explorer.exe", "notepad", "notepad.exe" };

    /// <summary>The detour; kept so it stays installed.</summary>
    private static Hook startHook;

    /// <summary>The framework folder this hook runs from.</summary>
    private static string frameworkFolder;

    /// <summary>Installs the detour.</summary>
    public static void Install()
    {
        frameworkFolder = AppInfo.GetFrameworkFolder();
        startHook = new Hook(typeof(Process).GetMethod(nameof(Process.Start), Type.EmptyTypes), new Func<Func<Process, bool>, Process, bool>(StartDetour));
        Diagnostics.Append(Diagnostics.CompatLogName,
            "# compat patch installed: Process.Start (shell semantics, explorer/notepad, .NET Framework exes through dnvlf run)");
    }

    /// <summary>Adjusts the start info, then starts the process.</summary>
    private static bool StartDetour(Func<Process, bool> orig, Process self)
    {
        ProcessStartInfo info = self.StartInfo;
        string before = info.FileName + " " + info.Arguments;
        Adjust(info);
        CleanEnvironment(info);
        string after = info.FileName + " " + info.Arguments + (info.UseShellExecute ? " (shell)" : "");
        if (after != before)
        {
            Diagnostics.Append(Diagnostics.CompatLogName, "COMPAT Process.Start " + before.Trim() + " -> " + after.Trim());
        }
        return orig(self);
    }

    /// <summary>Applies the Windows meaning of the file name.</summary>
    private static void Adjust(ProcessStartInfo info)
    {
        string fileName = InAppFolder(WindowsPathPatch.Translate(info.FileName ?? ""));
        info.FileName = fileName;
        if (ShellPrograms.Contains(Path.GetFileName(fileName), StringComparer.OrdinalIgnoreCase) && !File.Exists(fileName))
        {
            string target = ShellTarget(info.Arguments);
            info.FileName = target.Length == 0 ? Environment.GetEnvironmentVariable("HOME") ?? "/" : target;
            info.Arguments = "";
            info.ArgumentList.Clear();
            info.UseShellExecute = true;
            return;
        }
        // A start that redirects a standard stream asked for UseShellExecute = false, which Process.Start
        // requires for redirection; it keeps it.
        bool redirected = info.RedirectStandardInput || info.RedirectStandardOutput || info.RedirectStandardError;
        if (!redirected && (IsUrl(fileName) || Directory.Exists(fileName)))
        {
            info.UseShellExecute = true;
            return;
        }
        if (!File.Exists(fileName))
        {
            return;
        }
        if (IsManagedExe(fileName))
        {
            List<string> arguments = new List<string> { "run", Path.GetFullPath(fileName) };
            arguments.AddRange(info.ArgumentList);
            string text = info.Arguments;
            info.ArgumentList.Clear();
            info.FileName = FindLauncher();
            info.UseShellExecute = false;
            info.Arguments = string.Join(" ", arguments.Select(Quote)) + (string.IsNullOrEmpty(text) ? "" : " " + text);
            return;
        }
        if (!redirected && !IsExecutable(fileName))
        {
            info.UseShellExecute = true;
        }
    }

    /// <summary>
    /// A bare file name that names a file in the app's folder: that file, as Windows looks in the folder of the
    /// exe that starts a process before the working directory and PATH. Any other name comes back unchanged.
    /// </summary>
    private static string InAppFolder(string fileName)
    {
        if (fileName.Length == 0 || fileName.Contains('/'))
        {
            return fileName;
        }
        string candidate = Path.Combine(AppInfo.GetAppFolder(), fileName);
        return File.Exists(candidate) ? candidate : fileName;
    }

    /// <summary>
    /// The path explorer or notepad was asked to show, without quotes; for "/select,file" the folder of the
    /// file, which explorer opens.
    /// </summary>
    private static string ShellTarget(string arguments)
    {
        string text = (arguments ?? "").Trim();
        bool select = text.StartsWith(SelectSwitch, StringComparison.OrdinalIgnoreCase);
        if (select)
        {
            text = text.Substring(SelectSwitch.Length).Trim();
        }
        text = WindowsPathPatch.Translate(text.Trim('"'));
        return select && File.Exists(text) ? Path.GetDirectoryName(text) : text;
    }

    /// <summary>Removes the variables "dnvlf run" set for this app from a child's environment.</summary>
    private static void CleanEnvironment(ProcessStartInfo info)
    {
        IDictionary<string, string> environment = info.Environment;
        environment.Remove(AppInfo.AppPathVariable);
        RemoveEntry(environment, "DOTNET_STARTUP_HOOKS", entry => entry == Path.Combine(frameworkFolder, HookFileName));
        RemoveEntry(environment, "LD_LIBRARY_PATH", entry => entry == Path.Combine(frameworkFolder, BareNameFolder));
        if (environment.TryGetValue("DOTNET_ROOT", out string root) && frameworkFolder.StartsWith(root.TrimEnd('/') + "/", StringComparison.Ordinal))
        {
            environment.Remove("DOTNET_ROOT");
        }
    }

    /// <summary>Removes the entries of a colon-separated variable that match, and the variable when it ends empty.</summary>
    private static void RemoveEntry(IDictionary<string, string> environment, string name, Func<string, bool> matches)
    {
        if (!environment.TryGetValue(name, out string value) || value == null)
        {
            return;
        }
        string kept = string.Join(":", value.Split(':').Where(entry => entry.Length > 0 && !matches(entry)));
        if (kept.Length == 0)
        {
            environment.Remove(name);
        }
        else
        {
            environment[name] = kept;
        }
    }

    /// <summary>Whether a name is a URL with a scheme the shell opens.</summary>
    private static bool IsUrl(string name)
    {
        return Uri.TryCreate(name, UriKind.Absolute, out Uri uri) && !uri.IsFile && uri.Scheme.Length > 1;
    }

    /// <summary>Whether a file is a .NET assembly with an entry point the Windows loader would run (.exe).</summary>
    private static bool IsManagedExe(string path)
    {
        if (!path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }
        try
        {
            using FileStream stream = File.OpenRead(path);
            using PEReader reader = new PEReader(stream);
            return reader.HasMetadata && reader.PEHeaders.CorHeader != null;
        }
        catch (BadImageFormatException)
        {
            return false;
        }
    }

    /// <summary>Whether Linux can execute a file (any execute bit).</summary>
    private static bool IsExecutable(string path)
    {
        UnixFileMode mode = File.GetUnixFileMode(path);
        return (mode & (UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute)) != 0
            && !path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && !path.EndsWith(".dll", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The dnvlf launcher: on PATH, else ~/.local/bin/dnvlf.</summary>
    private static string FindLauncher()
    {
        foreach (string folder in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(':', StringSplitOptions.RemoveEmptyEntries))
        {
            string candidate = Path.Combine(folder, Launcher);
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }
        return Path.Combine(Environment.GetEnvironmentVariable("HOME") ?? "/", LauncherFallbackFolder, Launcher);
    }

    /// <summary>
    /// Quotes an argument for ProcessStartInfo.Arguments, which is split with the Windows rules: backslashes
    /// before a quote, or before the closing quote, are doubled so that they stay backslashes.
    /// </summary>
    private static string Quote(string argument)
    {
        if (argument.Length > 0 && argument.IndexOfAny(new[] { ' ', '"', '\t' }) < 0)
        {
            return argument;
        }
        StringBuilder quoted = new StringBuilder("\"");
        int backslashes = 0;
        foreach (char character in argument)
        {
            if (character == '\\')
            {
                backslashes++;
                continue;
            }
            quoted.Append('\\', character == '"' ? backslashes * 2 + 1 : backslashes).Append(character);
            backslashes = 0;
        }
        return quoted.Append('\\', backslashes * 2).Append('"').ToString();
    }
}
