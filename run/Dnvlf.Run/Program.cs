using System;

namespace Dnvlf.Run;

/// <summary>Entry point of the launcher: picks the command from the first argument.</summary>
internal static class Program
{
    /// <summary>Exit code for a wrong command line.</summary>
    private const int UsageExitCode = 2;

    /// <summary>Text printed for a wrong command line.</summary>
    private const string Usage =
        "usage: dnvlf run <app.exe> [args...]\n" +
        "       dnvlf desktop-entry <app.exe>\n" +
        "       dnvlf audit <app.exe>";

    /// <summary>
    /// Runs "run", "desktop-entry" or "audit". "run" replaces this process with the app and does not return
    /// unless starting the app failed.
    /// </summary>
    /// <param name="args">The command line after "dnvlf": the command, then its arguments.</param>
    /// <returns>The process exit code.</returns>
    private static int Main(string[] args)
    {
        if (args.Length == 0)
        {
            Console.Error.WriteLine(Usage);
            return UsageExitCode;
        }
        string[] rest = args[1..];
        switch (args[0])
        {
            case "run":
                return RunCommand.Execute(rest);
            case "desktop-entry":
                return DesktopEntryCommand.Execute(rest);
            case "audit":
                return AuditCommand.Execute(rest);
            default:
                Console.Error.WriteLine(Usage);
                return UsageExitCode;
        }
    }
}
