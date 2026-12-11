using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace WindowsShell
{
    /// <summary>
    /// Checks, under "dnvlf run", that Windows paths and Process.Start behave as on Windows: backslash and
    /// drive paths reach real files, names match without regard to case, the Path name helpers split at
    /// backslashes, and Process.Start opens folders, URLs and explorer targets with the shell (a recording
    /// xdg-open from run-windowsshell.sh) and runs a .NET Framework exe through dnvlf run, without this app's
    /// startup hook twice; the clipboard follows copies made in other apps (fake clipboard programs on PATH keep
    /// the clipboard in $HOME/clip.txt). Run with HOME and the current folder set to a scratch folder.
    /// Prints one CHECK line per check and exits with the number of failed checks.
    /// </summary>
    internal static class Program
    {
        /// <summary>Checks that failed.</summary>
        private static int failures;

        /// <summary>How long the clipboard check waits for the patch's next read of the system clipboard.</summary>
        private const int ClipboardRecheckMilliseconds = 1200;

        /// <summary>The first bytes of every PNG file.</summary>
        private static readonly byte[] PngSignature = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };

        [STAThread]
        private static int Main(string[] args)
        {
            if (args.Length == 2 && args[0] == "child")
            {
                File.WriteAllText(args[1], Environment.GetEnvironmentVariable("DOTNET_STARTUP_HOOKS") ?? "");
                return 0;
            }
            string home = Environment.GetEnvironmentVariable("HOME");
            string opened = Path.Combine(home, "opened.txt");

            Directory.CreateDirectory("Logging\\Daily");
            File.WriteAllText("Logging\\Daily\\log.txt", "entry");
            Check("backslash path makes folders, not a file name with backslashes",
                File.Exists(Path.Combine(Directory.GetCurrentDirectory(), "Logging/Daily/log.txt")) && !Directory.EnumerateFileSystemEntries(".").Any(entry => entry.Contains("\\")), "");

            File.WriteAllText(@"C:\Users\Public\export.csv", "a,b");
            Check(@"C:\Users\Public maps to the common folder", File.Exists(Path.Combine(home, ".local/share/dnvlf/common/export.csv")), "");
            Directory.CreateDirectory(@"C:\Tools");
            File.WriteAllText(@"C:\Tools\x.txt", "x");
            Check(@"other C:\ paths map to drive_c", File.Exists(Path.Combine(home, ".local/share/dnvlf/drive_c/Tools/x.txt")), "");
            string combined = Path.Combine(Directory.GetCurrentDirectory(), @"C:\Users\Public\combined.txt");
            File.WriteAllText(combined, "c");
            Check("a drive inside a combined path starts the path again", File.Exists(Path.Combine(home, ".local/share/dnvlf/common/combined.txt")), combined);

            Directory.CreateDirectory("Data");
            File.WriteAllText("Data/Config.TXT", "settings");
            Check("names match without regard to case", File.ReadAllText(@"data\config.txt") == "settings", "");
            Check("Path.GetFileName splits at backslashes", Path.GetFileName(@"C:\dir\file.txt") == "file.txt", Path.GetFileName(@"C:\dir\file.txt"));

            Open(new ProcessStartInfo(Directory.GetCurrentDirectory()), opened);
            Check("Process.Start(folder) opens it with the shell", Last(opened) == Directory.GetCurrentDirectory(), Last(opened));
            Open(new ProcessStartInfo("https://example.com/manual"), opened);
            Check("Process.Start(URL) opens it with the shell", Last(opened) == "https://example.com/manual", Last(opened));
            Open(new ProcessStartInfo("explorer.exe", @"C:\Users\Public"), opened);
            Check("explorer.exe opens its folder", Last(opened) == Path.Combine(home, ".local/share/dnvlf/common"), Last(opened));

            string marker = Path.Combine(home, "child.txt");
            Process child = Process.Start(typeof(Program).Assembly.Location, "child \"" + marker + "\"");
            bool exited = child.WaitForExit(60000);
            string hooks = File.Exists(marker) ? File.ReadAllText(marker) : null;
            Check("a .NET Framework exe runs through dnvlf run, with the hook once",
                exited && child.ExitCode == 0 && hooks != null && Regex.Matches(hooks, "Dnvlf.Run.Hook.dll").Count == 1, hooks ?? "no marker");

            string clip = Path.Combine(home, "clip.txt");
            File.WriteAllText(clip, "first");
            Check("Clipboard.GetText reads another app's copy", Clipboard.GetText() == "first", Clipboard.GetText());
            File.WriteAllText(clip, "second");
            Thread.Sleep(ClipboardRecheckMilliseconds);
            Check("a later copy in another app replaces it", Clipboard.GetText() == "second", Clipboard.GetText());
            Clipboard.SetText("mine");
            Check("the app's own copy reaches the system clipboard and reads back",
                File.ReadAllText(clip) == "mine" && Clipboard.GetText() == "mine", File.ReadAllText(clip));
            File.WriteAllText(clip, "third");
            Thread.Sleep(ClipboardRecheckMilliseconds);
            Check("another app's copy replaces the app's own copy", Clipboard.GetText() == "third", Clipboard.GetText());
            Clipboard.SetImage(BitmapSource.Create(2, 2, 96, 96, PixelFormats.Bgra32, null, new byte[16], 8));
            Thread.Sleep(ClipboardRecheckMilliseconds);
            byte[] published = File.ReadAllBytes(clip);
            Check("the app's image copy reaches the system clipboard as PNG",
                published.Length > PngSignature.Length && published.Take(PngSignature.Length).SequenceEqual(PngSignature), published.Length + " bytes");
            Thread.Sleep(ClipboardRecheckMilliseconds);
            Check("the app's image copy stays while no other app copies", Clipboard.ContainsImage(), Clipboard.ContainsImage().ToString());
            File.WriteAllText(clip, "fourth");
            Thread.Sleep(ClipboardRecheckMilliseconds);
            Check("another app's copy replaces the app's image copy", !Clipboard.ContainsImage() && Clipboard.GetText() == "fourth", Clipboard.GetText());

            Console.WriteLine("RESULT failures=" + failures);
            return failures;
        }

        /// <summary>Starts an item and waits for the shell to finish with it.</summary>
        private static void Open(ProcessStartInfo info, string opened)
        {
            try
            {
                using (Process process = Process.Start(info))
                {
                    process?.WaitForExit(10000);
                }
            }
            catch (Exception e)
            {
                Console.WriteLine("  " + e.GetType().Name + ": " + e.Message);
            }
        }

        /// <summary>The last item the recording xdg-open received.</summary>
        private static string Last(string opened)
        {
            return File.Exists(opened) ? File.ReadAllLines(opened).LastOrDefault() ?? "" : "";
        }

        /// <summary>Prints a check and counts a failure.</summary>
        private static void Check(string name, bool passed, string detail)
        {
            Console.WriteLine("CHECK " + (passed ? "pass" : "FAIL") + " " + name + (detail.Length > 0 ? " [" + detail + "]" : ""));
            failures += passed ? 0 : 1;
        }
    }
}
