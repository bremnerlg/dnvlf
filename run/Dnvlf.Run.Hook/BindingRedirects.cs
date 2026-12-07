using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;
using System.Xml.Linq;

namespace Dnvlf.Run.Hook;

/// <summary>One bindingRedirect element of an exe's .config file.</summary>
internal sealed class BindingRedirect
{
    /// <summary>Simple name of the assembly, such as "Newtonsoft.Json".</summary>
    public string Name;

    /// <summary>Public key token as lower-case hex, or an empty string when the element has none.</summary>
    public string PublicKeyToken;

    /// <summary>First version of the redirected range.</summary>
    public Version OldMin;

    /// <summary>Last version of the redirected range.</summary>
    public Version OldMax;

    /// <summary>Version the requests in the range are sent to.</summary>
    public Version NewVersion;
}

/// <summary>
/// Applies the &lt;bindingRedirect&gt; entries of "&lt;app&gt;.exe.config" to assembly loads. The .NET
/// runtime ignores that file, but a .NET Framework exe depends on it when it was built against one
/// version of a library and ships another.
/// </summary>
internal static class BindingRedirects
{
    /// <summary>Suffix that is added to the exe's path to get the name of its configuration file.</summary>
    private const string ConfigSuffix = ".config";

    /// <summary>
    /// Reads the .config file next to the exe, if there is one, and answers assembly loads that the
    /// default binder could not satisfy with the redirected version.
    /// </summary>
    /// <param name="appPath">Absolute path of the exe.</param>
    public static void Install(string appPath)
    {
        string configPath = appPath + ConfigSuffix;
        if (!File.Exists(configPath))
        {
            return;
        }
        List<BindingRedirect> redirects = ReadRedirects(configPath);
        if (redirects.Count == 0)
        {
            return;
        }
        AssemblyLoadContext.Default.Resolving += (context, requested) =>
        {
            BindingRedirect redirect = FindRedirect(redirects, requested);
            if (redirect == null)
            {
                return null;
            }
            AssemblyName target = new AssemblyName(requested.Name);
            target.Version = redirect.NewVersion;
            target.CultureName = requested.CultureName;
            target.SetPublicKeyToken(requested.GetPublicKeyToken());
            try
            {
                return context.LoadFromAssemblyName(target);
            }
            catch (FileNotFoundException)
            {
                return null;
            }
        };
    }

    /// <summary>Parses the bindingRedirect entries of a configuration file; entries that cannot be parsed are skipped.</summary>
    /// <param name="configPath">Path of the .config file.</param>
    /// <returns>The redirects in file order.</returns>
    public static List<BindingRedirect> ReadRedirects(string configPath)
    {
        List<BindingRedirect> redirects = new List<BindingRedirect>();
        XDocument document = XDocument.Load(configPath);
        foreach (XElement dependent in document.Descendants().Where(e => e.Name.LocalName == "dependentAssembly"))
        {
            XElement identity = dependent.Elements().FirstOrDefault(e => e.Name.LocalName == "assemblyIdentity");
            XElement redirect = dependent.Elements().FirstOrDefault(e => e.Name.LocalName == "bindingRedirect");
            if (identity == null || redirect == null)
            {
                continue;
            }
            string oldRange = (string)redirect.Attribute("oldVersion");
            string newVersion = (string)redirect.Attribute("newVersion");
            if (oldRange == null || newVersion == null || !Version.TryParse(newVersion, out Version parsedNew))
            {
                continue;
            }
            string[] ends = oldRange.Split('-');
            if (!Version.TryParse(ends[0], out Version oldMin) || !Version.TryParse(ends[ends.Length - 1], out Version oldMax))
            {
                continue;
            }
            redirects.Add(new BindingRedirect
            {
                Name = (string)identity.Attribute("name"),
                PublicKeyToken = ((string)identity.Attribute("publicKeyToken") ?? "").ToLowerInvariant(),
                OldMin = oldMin,
                OldMax = oldMax,
                NewVersion = parsedNew,
            });
        }
        return redirects;
    }

    /// <summary>
    /// Finds the redirect that applies to a requested assembly: same simple name and public key token,
    /// requested version inside the old range and different from the new version.
    /// </summary>
    /// <param name="redirects">The redirects of the exe's .config file.</param>
    /// <param name="requested">The assembly the binder could not find.</param>
    /// <returns>The redirect, or null when none applies.</returns>
    public static BindingRedirect FindRedirect(List<BindingRedirect> redirects, AssemblyName requested)
    {
        if (requested.Version == null)
        {
            return null;
        }
        string token = Convert.ToHexString(requested.GetPublicKeyToken() ?? Array.Empty<byte>()).ToLowerInvariant();
        foreach (BindingRedirect redirect in redirects)
        {
            bool sameIdentity = string.Equals(redirect.Name, requested.Name, StringComparison.OrdinalIgnoreCase)
                && (redirect.PublicKeyToken == "" || redirect.PublicKeyToken == token);
            bool inRange = requested.Version >= redirect.OldMin && requested.Version <= redirect.OldMax;
            if (sameIdentity && inRange && requested.Version != redirect.NewVersion)
            {
                return redirect;
            }
        }
        return null;
    }
}
