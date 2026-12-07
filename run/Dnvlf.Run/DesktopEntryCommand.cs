using System;
using System.IO;
using System.Text;

namespace Dnvlf.Run;

/// <summary>
/// "dnvlf desktop-entry &lt;app.exe&gt; [--wm-class NAME]": writes a launcher entry for the app menu, so the
/// app starts through "dnvlf run" from KDE Plasma and other desktops.
/// </summary>
internal static class DesktopEntryCommand
{
    /// <summary>Prefix of the file names of the entries and icons this command writes.</summary>
    private const string FilePrefix = "dnvlf-";

    /// <summary>Exit code when the exe does not exist.</summary>
    private const int NotFoundExitCode = 127;

    /// <summary>Exit code for a wrong command line.</summary>
    private const int UsageExitCode = 2;

    /// <summary>
    /// A literal backslash inside a quoted Exec argument, as written in the file: the quoting rule
    /// doubles it and the string escape rule of the file format doubles each of those.
    /// </summary>
    private const string BackslashEscape = "\\\\\\\\";

    /// <summary>
    /// The escape in front of a double quote, backtick or dollar sign inside a quoted Exec argument, as
    /// written in the file: the quoting rule's backslash, doubled by the string escape rule.
    /// </summary>
    private const string CharacterEscape = "\\\\";

    /// <summary>
    /// Writes ~/.local/share/applications/dnvlf-&lt;app&gt;.desktop and, when the exe has an icon, the icon
    /// as ~/.local/share/icons/dnvlf/&lt;app&gt;.ico.
    /// </summary>
    /// <param name="args">The exe, optionally followed by --wm-class and the window class to use. LibreWPF
    /// gives its windows the class of the window title; without the option the name of the exe is used.</param>
    /// <returns>The process exit code.</returns>
    public static int Execute(string[] args)
    {
        if (args.Length == 0 || (args.Length != 1 && !(args.Length == 3 && args[1] == "--wm-class")))
        {
            Console.Error.WriteLine("usage: dnvlf desktop-entry <app.exe> [--wm-class NAME]");
            return UsageExitCode;
        }
        string exe = Path.GetFullPath(args[0]);
        if (!File.Exists(exe))
        {
            Console.Error.WriteLine("dnvlf desktop-entry: " + exe + " does not exist");
            return NotFoundExitCode;
        }
        string appName = Path.GetFileNameWithoutExtension(exe);
        string wmClass = args.Length == 3 ? args[2] : appName;

        string iconPath = null;
        if (PeIcon.TryRead(exe, out byte[] ico))
        {
            string iconFolder = Path.Combine(Locations.GetDataHome(), "icons", "dnvlf");
            Directory.CreateDirectory(iconFolder);
            iconPath = Path.Combine(iconFolder, appName + ".ico");
            File.WriteAllBytes(iconPath, ico);
        }

        string applications = Path.Combine(Locations.GetDataHome(), "applications");
        Directory.CreateDirectory(applications);
        string entryPath = Path.Combine(applications, FilePrefix + appName + ".desktop");
        File.WriteAllText(entryPath, BuildEntry(appName, exe, wmClass, iconPath));
        Console.WriteLine(entryPath);
        return 0;
    }

    /// <summary>Builds the text of the .desktop file.</summary>
    /// <param name="appName">Name shown in the menu.</param>
    /// <param name="exe">Absolute path of the exe.</param>
    /// <param name="wmClass">Window class the desktop matches windows to this entry with.</param>
    /// <param name="iconPath">Absolute path of the icon file, or null for no icon.</param>
    public static string BuildEntry(string appName, string exe, string wmClass, string iconPath)
    {
        StringBuilder text = new StringBuilder();
        text.Append("[Desktop Entry]\n");
        text.Append("Type=Application\n");
        text.Append("Name=" + appName + "\n");
        text.Append("Exec=dnvlf run " + QuoteExecArgument(exe) + "\n");
        text.Append("Path=" + Path.GetDirectoryName(exe) + "\n");
        text.Append("StartupWMClass=" + wmClass + "\n");
        if (iconPath != null)
        {
            text.Append("Icon=" + iconPath + "\n");
        }
        text.Append("Terminal=false\n");
        return text.ToString();
    }

    /// <summary>
    /// Quotes an argument of the Exec key as the Desktop Entry specification requires: in double quotes,
    /// with backslash, double quote, backtick and dollar sign escaped, and the percent sign doubled.
    /// </summary>
    /// <param name="argument">The argument to quote.</param>
    public static string QuoteExecArgument(string argument)
    {
        StringBuilder text = new StringBuilder("\"");
        foreach (char c in argument)
        {
            if (c == '\\')
            {
                text.Append(BackslashEscape);
            }
            else if (c == '"' || c == '`' || c == '$')
            {
                text.Append(CharacterEscape).Append(c);
            }
            else if (c == '%')
            {
                text.Append("%%");
            }
            else
            {
                text.Append(c);
            }
        }
        return text.Append('"').ToString();
    }
}
