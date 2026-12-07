using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace Dnvlf.Run;

/// <summary>
/// "dnvlf run &lt;app.exe&gt; [args...]": runs an unchanged .NET Framework WPF exe on .NET with LibreWPF.
/// The folder of the exe is never written to; everything the run needs goes into the cache folder.
/// </summary>
internal static class RunCommand
{
    /// <summary>Environment variable that selects native Wayland windowing when it is "1".</summary>
    private const string WaylandVariable = "DNVLF_WAYLAND";

    /// <summary>LibreWPF's own variable for the windowing system; X11 (through XWayland on Wayland sessions) when unset.</summary>
    private const string WindowingVariable = "PROGPU_WPF_LINUX_WINDOWING";

    /// <summary>Value of <see cref="WindowingVariable"/> for native Wayland.</summary>
    private const string WaylandWindowing = "wayland";

    /// <summary>Length of the hash of the exe's path in the name of its runtimeconfig folder, in hex digits.</summary>
    private const int PathHashLength = 8;

    /// <summary>Exit code when the exe or the installation is missing.</summary>
    private const int NotFoundExitCode = 127;

    /// <summary>Exit code when the exe could not be started.</summary>
    private const int ExecFailedExitCode = 126;

    /// <summary>Exit code for a wrong command line.</summary>
    private const int UsageExitCode = 2;

    /// <summary>
    /// Writes the runtimeconfig of the exe and replaces this process with
    /// "dotnet exec --runtimeconfig &lt;file&gt; &lt;app.exe&gt; args".
    /// </summary>
    /// <param name="args">The exe, then the arguments to pass to it.</param>
    /// <returns>Only returns when the app could not be started: the exit code of that failure.</returns>
    public static int Execute(string[] args)
    {
        if (args.Length == 0)
        {
            Console.Error.WriteLine("usage: dnvlf run <app.exe> [args...]");
            return UsageExitCode;
        }
        string exe = Path.GetFullPath(args[0]);
        if (!File.Exists(exe))
        {
            Console.Error.WriteLine("dnvlf run: " + exe + " does not exist");
            return NotFoundExitCode;
        }
        string prefix = Locations.GetPrefix();
        if (!Locations.TryFindFramework(prefix, out string frameworkFolder, out string frameworkVersion))
        {
            Console.Error.WriteLine("dnvlf run: the " + Locations.FrameworkName + " framework is not installed in " + prefix + "; run install.sh again");
            return NotFoundExitCode;
        }

        string appName = Path.GetFileNameWithoutExtension(exe);
        string runtimeConfigFolder = Path.Combine(Locations.GetCacheRoot(), appName + "-" + HashPath(exe));
        Directory.CreateDirectory(runtimeConfigFolder);
        string runtimeConfigPath = Path.Combine(runtimeConfigFolder, appName + ".runtimeconfig.json");
        File.WriteAllText(runtimeConfigPath, BuildRuntimeConfig(Locations.ReadNetCoreVersion(frameworkFolder), frameworkVersion));

        Dictionary<string, string> environment = Environment.GetEnvironmentVariables().Cast<DictionaryEntry>()
            .ToDictionary(entry => (string)entry.Key, entry => (string)entry.Value);
        ApplyEnvironment(environment, prefix, frameworkFolder, exe);

        List<string> argv = new List<string> { Path.Combine(prefix, "dotnet"), "exec", "--runtimeconfig", runtimeConfigPath, exe };
        argv.AddRange(args.Skip(1));
        argv.Add(null);
        List<string> envp = environment.Select(pair => pair.Key + "=" + pair.Value).ToList();
        envp.Add(null);

        NativeExec.Execve(argv[0], argv.ToArray(), envp.ToArray());
        Console.Error.WriteLine("dnvlf run: could not start " + argv[0] + ": error " + Marshal.GetLastPInvokeError());
        return ExecFailedExitCode;
    }

    /// <summary>
    /// Builds the runtimeconfig.json text: Microsoft.NETCore.App and Dnvlf.WindowsDesktop.App, roll
    /// forward to the latest patch, and the properties LibreWPF.Sdk puts into the runtimeconfig of its apps.
    /// </summary>
    /// <param name="netCoreVersion">Version of Microsoft.NETCore.App to ask for, such as 10.0.0.</param>
    /// <param name="frameworkVersion">Version of Dnvlf.WindowsDesktop.App to ask for.</param>
    public static string BuildRuntimeConfig(string netCoreVersion, string frameworkVersion)
    {
        StringBuilder text = new StringBuilder();
        text.Append("{\n");
        text.Append("  \"runtimeOptions\": {\n");
        text.Append("    \"tfm\": \"net10.0\",\n");
        text.Append("    \"rollForward\": \"LatestPatch\",\n");
        text.Append("    \"frameworks\": [\n");
        text.Append("      { \"name\": \"Microsoft.NETCore.App\", \"version\": \"" + netCoreVersion + "\" },\n");
        text.Append("      { \"name\": \"" + Locations.FrameworkName + "\", \"version\": \"" + frameworkVersion + "\" }\n");
        text.Append("    ],\n");
        text.Append("    \"configProperties\": {\n");
        text.Append("      \"System.Runtime.Serialization.EnableUnsafeBinaryFormatterSerialization\": false,\n");
        text.Append("      \"CSWINRT_USE_WINDOWS_UI_XAML_PROJECTIONS\": false,\n");
        text.Append("      \"LibreWPF.RequestedRendererMode\": \"ManagedPortable\"\n");
        text.Append("    }\n");
        text.Append("  }\n");
        text.Append("}\n");
        return text.ToString();
    }

    /// <summary>
    /// Sets the variables the app's process needs: the startup hook, the path of the exe for the hook,
    /// the folder with the bare-name natives on LD_LIBRARY_PATH, the font configuration, DOTNET_ROOT and
    /// the windowing system. A value the user already set for the windowing system or the font
    /// configuration is kept; the hook and the library path are added to the user's.
    /// </summary>
    /// <param name="environment">The environment of the new process; changed in place.</param>
    /// <param name="prefix">Folder of the VLF SDK installation.</param>
    /// <param name="frameworkFolder">Absolute path of the Dnvlf.WindowsDesktop.App folder.</param>
    /// <param name="exe">Absolute path of the exe.</param>
    public static void ApplyEnvironment(Dictionary<string, string> environment, string prefix, string frameworkFolder, string exe)
    {
        environment["DOTNET_ROOT"] = prefix;
        environment["DNVLF_APP_PATH"] = exe;
        environment["DOTNET_STARTUP_HOOKS"] = PrependPath(environment, "DOTNET_STARTUP_HOOKS", Path.Combine(frameworkFolder, Locations.HookFileName));
        environment["LD_LIBRARY_PATH"] = PrependPath(environment, "LD_LIBRARY_PATH", Path.Combine(frameworkFolder, Locations.BareNameFolder));
        if (environment.TryGetValue(WaylandVariable, out string wayland) && wayland == "1" && !environment.ContainsKey(WindowingVariable))
        {
            environment[WindowingVariable] = WaylandWindowing;
        }
        string fontConfig = Locations.GetFontConfigFile();
        if (!environment.ContainsKey("FONTCONFIG_FILE") && File.Exists(fontConfig))
        {
            environment["FONTCONFIG_FILE"] = fontConfig;
        }
    }

    /// <summary>Returns the value of a colon-separated variable with one more entry in front.</summary>
    /// <param name="environment">The environment that holds the variable.</param>
    /// <param name="name">Name of the variable.</param>
    /// <param name="entry">The entry to put first.</param>
    public static string PrependPath(Dictionary<string, string> environment, string name, string entry)
    {
        if (environment.TryGetValue(name, out string existing) && existing.Length > 0)
        {
            return entry + ":" + existing;
        }
        return entry;
    }

    /// <summary>Returns the first hex digits of the SHA-256 of a path, to tell apart exes that have the same name.</summary>
    /// <param name="path">Absolute path of the exe.</param>
    public static string HashPath(string path)
    {
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(path));
        return Convert.ToHexString(hash).Substring(0, PathHashLength).ToLowerInvariant();
    }
}
