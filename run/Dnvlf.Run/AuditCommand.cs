using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Runtime.InteropServices;
using System.Text;
using Dnvlf.Run.Hook;

namespace Dnvlf.Run;

/// <summary>
/// "dnvlf audit &lt;app.exe&gt;": reads every assembly in the folder of an exe, without running it, and lists
/// what will fail when the app runs on .NET with the dnvlf framework:
/// - assembly references that no assembly in .NET, the dnvlf framework, its shims or the app folder answers
///   (FileNotFoundException when the code that uses them is compiled);
/// - types and members that the app uses and the assembly that answers does not define (TypeLoadException,
///   MissingMethodException, MissingFieldException);
/// - members, types or assemblies marked [SupportedOSPlatform("windows")] without Linux
///   (PlatformNotSupportedException when called);
/// - P/Invokes whose library or entry point cannot be found the way "dnvlf run" resolves them
///   (DllNotFoundException, EntryPointNotFoundException when called).
/// Prints a Markdown report. Exits with 1 when an item of the first two kinds is found, else 0.
/// </summary>
internal static class AuditCommand
{
    /// <summary>Exit code: nothing that fails when code is compiled.</summary>
    private const int ExitClean = 0;

    /// <summary>Exit code: an assembly, type or member is missing.</summary>
    private const int ExitMissing = 1;

    /// <summary>Exit code for a wrong command line or a missing installation.</summary>
    private const int ExitUsage = 2;

    /// <summary>How many referencing assemblies the report names per item.</summary>
    private const int MaxReferrers = 4;

    /// <summary>Attribute that marks code as supported only on the named platforms.</summary>
    private const string SupportedPlatformAttribute = "SupportedOSPlatformAttribute";

    /// <summary>Platform names that count as Linux for <see cref="SupportedPlatformAttribute"/>.</summary>
    private static readonly string[] LinuxPlatformNames = { "linux", "unix" };

    /// <summary>One assembly that can answer references: where it is and its metadata.</summary>
    private sealed class AssemblyFile
    {
        public string Path;
        public PEReader Pe;
        public MetadataReader Reader;
        public Dictionary<string, TypeDefinitionHandle> Types;
        public Dictionary<string, string> Forwards;
        public bool WindowsOnly;
    }

    /// <summary>Everything the audit found, keyed by item, with the assemblies that use it.</summary>
    private sealed class Findings
    {
        public SortedDictionary<string, SortedSet<string>> MissingAssemblies = new SortedDictionary<string, SortedSet<string>>(StringComparer.Ordinal);
        public SortedDictionary<string, SortedSet<string>> MissingTypes = new SortedDictionary<string, SortedSet<string>>(StringComparer.Ordinal);
        public SortedDictionary<string, SortedSet<string>> MissingMembers = new SortedDictionary<string, SortedSet<string>>(StringComparer.Ordinal);
        public SortedDictionary<string, SortedSet<string>> WindowsOnly = new SortedDictionary<string, SortedSet<string>>(StringComparer.Ordinal);
        public SortedDictionary<string, SortedSet<string>> MissingLibraries = new SortedDictionary<string, SortedSet<string>>(StringComparer.Ordinal);
        public SortedDictionary<string, SortedSet<string>> MissingEntryPoints = new SortedDictionary<string, SortedSet<string>>(StringComparer.Ordinal);
    }

    /// <summary>Runs the audit.</summary>
    /// <param name="args">The exe.</param>
    /// <returns>The process exit code.</returns>
    public static int Execute(string[] args)
    {
        if (args.Length != 1)
        {
            Console.Error.WriteLine("usage: dnvlf audit <app.exe>");
            return ExitUsage;
        }
        string exe = Path.GetFullPath(args[0]);
        if (!File.Exists(exe))
        {
            Console.Error.WriteLine("dnvlf audit: " + exe + " does not exist");
            return ExitUsage;
        }
        if (!IsManagedAssembly(exe))
        {
            Console.Error.WriteLine("dnvlf audit: " + exe + " is not a .NET assembly");
            return ExitUsage;
        }
        string appFolder = Path.GetDirectoryName(exe);
        string prefix = Locations.GetPrefix();
        if (!Locations.TryFindFramework(prefix, out string frameworkFolder, out string _))
        {
            Console.Error.WriteLine("dnvlf audit: the " + Locations.FrameworkName + " framework is not installed in " + prefix);
            return ExitUsage;
        }
        string netCoreFolder = FindNetCore(prefix, Locations.ReadNetCoreVersion(frameworkFolder));

        Dictionary<string, AssemblyFile> answers = new Dictionary<string, AssemblyFile>(StringComparer.OrdinalIgnoreCase);
        AddFolder(answers, Path.Combine(frameworkFolder, NativeProbe.ShimFolderName));
        AddFolder(answers, frameworkFolder);
        AddFolder(answers, netCoreFolder);
        List<AssemblyFile> appAssemblies = AddFolder(answers, appFolder);

        Findings findings = new Findings();
        foreach (AssemblyFile app in appAssemblies)
        {
            AuditAssembly(app, answers, findings, appFolder, frameworkFolder);
        }
        Console.Write(Report(exe, appAssemblies.Count, findings));
        bool missing = findings.MissingAssemblies.Count + findings.MissingTypes.Count + findings.MissingMembers.Count > 0;
        return missing ? ExitMissing : ExitClean;
    }

    /// <summary>
    /// Finds the Microsoft.NETCore.App that runs the app: the newest installed patch of the version the
    /// framework references, as the roll forward "LatestPatch" of "dnvlf run" selects it.
    /// </summary>
    /// <param name="prefix">Folder of the VLF SDK installation.</param>
    /// <param name="referenced">Version the framework references, such as 10.0.0.</param>
    /// <returns>The folder, or a path that does not exist when no matching version is installed.</returns>
    private static string FindNetCore(string prefix, string referenced)
    {
        string parent = Path.Combine(prefix, "shared", "Microsoft.NETCore.App");
        Version wanted = Version.Parse(referenced);
        string best = Path.Combine(parent, referenced);
        Version bestVersion = null;
        foreach (string folder in Directory.Exists(parent) ? Directory.GetDirectories(parent) : Array.Empty<string>())
        {
            if (Version.TryParse(Path.GetFileName(folder), out Version version) && version.Major == wanted.Major
                && version.Minor == wanted.Minor && version >= wanted && (bestVersion == null || version > bestVersion))
            {
                best = folder;
                bestVersion = version;
            }
        }
        return best;
    }

    /// <summary>Opens every managed assembly in a folder; a name already answered keeps its first file.</summary>
    /// <param name="answers">Assemblies by simple name.</param>
    /// <param name="folder">The folder.</param>
    /// <returns>The assemblies opened from this folder.</returns>
    private static List<AssemblyFile> AddFolder(Dictionary<string, AssemblyFile> answers, string folder)
    {
        List<AssemblyFile> added = new List<AssemblyFile>();
        if (!Directory.Exists(folder))
        {
            return added;
        }
        IEnumerable<string> files = Directory.EnumerateFiles(folder, "*.dll").Concat(Directory.EnumerateFiles(folder, "*.exe"));
        foreach (string file in files.OrderBy(f => f, StringComparer.Ordinal))
        {
            AssemblyFile assembly = Open(file);
            if (assembly == null)
            {
                continue;
            }
            string name = assembly.Reader.GetString(assembly.Reader.GetAssemblyDefinition().Name);
            if (answers.TryAdd(name, assembly))
            {
                added.Add(assembly);
            }
        }
        return added;
    }

    /// <summary>Opens one file as an assembly and indexes its types and type forwards.</summary>
    /// <param name="path">The file.</param>
    /// <returns>The assembly, or null when the file is not a managed assembly.</returns>
    private static AssemblyFile Open(string path)
    {
        try
        {
            PEReader pe = new PEReader(File.OpenRead(path));
            if (!pe.HasMetadata)
            {
                pe.Dispose();
                return null;
            }
            MetadataReader reader = pe.GetMetadataReader();
            if (!reader.IsAssembly)
            {
                pe.Dispose();
                return null;
            }
            AssemblyFile assembly = new AssemblyFile
            {
                Path = path,
                Pe = pe,
                Reader = reader,
                Types = new Dictionary<string, TypeDefinitionHandle>(StringComparer.Ordinal),
                Forwards = new Dictionary<string, string>(StringComparer.Ordinal),
            };
            foreach (TypeDefinitionHandle handle in reader.TypeDefinitions)
            {
                assembly.Types[TypeDefinitionName(reader, handle)] = handle;
            }
            foreach (ExportedTypeHandle handle in reader.ExportedTypes)
            {
                ExportedType exported = reader.GetExportedType(handle);
                if (exported.Implementation.Kind == HandleKind.AssemblyReference)
                {
                    string name = JoinName(reader.GetString(exported.Namespace), reader.GetString(exported.Name));
                    AssemblyReference target = reader.GetAssemblyReference((AssemblyReferenceHandle)exported.Implementation);
                    assembly.Forwards[name] = reader.GetString(target.Name);
                }
            }
            assembly.WindowsOnly = IsWindowsOnly(reader, reader.GetAssemblyDefinition().GetCustomAttributes());
            return assembly;
        }
        catch (BadImageFormatException)
        {
            return null;
        }
    }

    /// <summary>Checks the references, the member references and the P/Invokes of one app assembly.</summary>
    private static void AuditAssembly(AssemblyFile app, Dictionary<string, AssemblyFile> answers, Findings findings,
        string appFolder, string frameworkFolder)
    {
        MetadataReader reader = app.Reader;
        string user = Path.GetFileName(app.Path);
        foreach (AssemblyReferenceHandle handle in reader.AssemblyReferences)
        {
            string name = reader.GetString(reader.GetAssemblyReference(handle).Name);
            if (!answers.ContainsKey(name))
            {
                Add(findings.MissingAssemblies, name, user);
            }
        }
        foreach (TypeReferenceHandle handle in reader.TypeReferences)
        {
            ResolveTypeReference(reader, handle, answers, findings, user, out _, out _);
        }
        foreach (MemberReferenceHandle handle in reader.MemberReferences)
        {
            try
            {
                AuditMemberReference(reader, handle, answers, findings, user);
            }
            catch (BadImageFormatException)
            {
                // A few assemblies have member tables System.Reflection.Metadata cannot walk; their
                // members are not checked rather than reported as missing.
            }
        }
        foreach (MethodDefinitionHandle handle in reader.MethodDefinitions)
        {
            MethodDefinition method = reader.GetMethodDefinition(handle);
            MethodImport import = method.GetImport();
            if (!import.Module.IsNil)
            {
                AuditImport(reader, method, import, findings, user, appFolder, frameworkFolder);
            }
        }
    }

    /// <summary>
    /// Resolves a type reference to its definition, following nesting and type forwards. Records a missing
    /// type or a Windows-only type.
    /// </summary>
    /// <returns>True when the type resolved.</returns>
    private static bool ResolveTypeReference(MetadataReader reader, TypeReferenceHandle handle, Dictionary<string, AssemblyFile> answers,
        Findings findings, string user, out AssemblyFile owner, out TypeDefinitionHandle definition)
    {
        owner = null;
        definition = default;
        TypeReference reference = reader.GetTypeReference(handle);
        string name = JoinName(reader.GetString(reference.Namespace), reader.GetString(reference.Name));
        string scopeAssembly;
        switch (reference.ResolutionScope.Kind)
        {
            case HandleKind.AssemblyReference:
                scopeAssembly = reader.GetString(reader.GetAssemblyReference((AssemblyReferenceHandle)reference.ResolutionScope).Name);
                break;
            case HandleKind.TypeReference:
                if (!ResolveTypeReference(reader, (TypeReferenceHandle)reference.ResolutionScope, answers, findings, user, out AssemblyFile outerOwner, out TypeDefinitionHandle outer))
                {
                    return false;
                }
                owner = outerOwner;
                return FindNested(outerOwner.Reader, outer, reader.GetString(reference.Name), out definition)
                    || Missing(findings, TypeDefinitionName(outerOwner.Reader, outer) + "+" + reader.GetString(reference.Name), outerOwner, user);
            default:
                return false;
        }
        if (!answers.TryGetValue(scopeAssembly, out AssemblyFile target))
        {
            return false;
        }
        for (int hops = 0; hops < answers.Count; hops++)
        {
            if (target.Types.TryGetValue(name, out definition))
            {
                owner = target;
                if (target.WindowsOnly || IsWindowsOnly(target.Reader, target.Reader.GetTypeDefinition(definition).GetCustomAttributes()))
                {
                    Add(findings.WindowsOnly, name + " (" + Path.GetFileName(target.Path) + ")", user);
                }
                return true;
            }
            if (!target.Forwards.TryGetValue(name, out string next) || !answers.TryGetValue(next, out target))
            {
                break;
            }
        }
        return Missing(findings, name, target, user);
    }

    /// <summary>Records a missing type and returns false.</summary>
    private static bool Missing(Findings findings, string typeName, AssemblyFile where, string user)
    {
        Add(findings.MissingTypes, typeName + " (" + (where == null ? "?" : Path.GetFileName(where.Path)) + ")", user);
        return false;
    }

    /// <summary>Finds a nested type by name inside a type definition.</summary>
    private static bool FindNested(MetadataReader reader, TypeDefinitionHandle outer, string name, out TypeDefinitionHandle nested)
    {
        foreach (TypeDefinitionHandle candidate in reader.GetTypeDefinition(outer).GetNestedTypes())
        {
            if (reader.GetString(reader.GetTypeDefinition(candidate).Name) == name)
            {
                nested = candidate;
                return true;
            }
        }
        nested = default;
        return false;
    }

    /// <summary>Checks that a member the app uses exists on its type or a base type of it.</summary>
    private static void AuditMemberReference(MetadataReader reader, MemberReferenceHandle handle, Dictionary<string, AssemblyFile> answers,
        Findings findings, string user)
    {
        MemberReference member = reader.GetMemberReference(handle);
        TypeReferenceHandle parent;
        if (member.Parent.Kind == HandleKind.TypeReference)
        {
            parent = (TypeReferenceHandle)member.Parent;
        }
        else if (member.Parent.Kind != HandleKind.TypeSpecification || !TryGetGenericTypeReference(reader, (TypeSpecificationHandle)member.Parent, out parent))
        {
            return;
        }
        if (!ResolveTypeReference(reader, parent, answers, findings, user, out AssemblyFile owner, out TypeDefinitionHandle type))
        {
            return;
        }
        string name = reader.GetString(member.Name);
        BlobReader signature = reader.GetBlobReader(member.Signature);
        SignatureHeader header = signature.ReadSignatureHeader();
        bool isField = header.Kind == SignatureKind.Field;
        int parameters = -1;
        if (!isField)
        {
            if (header.IsGeneric)
            {
                signature.ReadCompressedInteger();
            }
            parameters = signature.ReadCompressedInteger();
        }
        if (!FindMember(owner, type, name, isField, parameters, answers, out AssemblyFile memberOwner, out CustomAttributeHandleCollection attributes))
        {
            Add(findings.MissingMembers, TypeDefinitionName(owner.Reader, type) + "." + name + (isField ? "" : "(" + parameters + " args)")
                + " (" + Path.GetFileName(owner.Path) + ")", user);
            return;
        }
        if (IsWindowsOnly(memberOwner.Reader, attributes))
        {
            Add(findings.WindowsOnly, TypeDefinitionName(owner.Reader, type) + "." + name + " (" + Path.GetFileName(owner.Path) + ")", user);
        }
    }

    /// <summary>Reads the generic type of a <c>GENERICINST</c> type specification.</summary>
    private static bool TryGetGenericTypeReference(MetadataReader reader, TypeSpecificationHandle handle, out TypeReferenceHandle type)
    {
        type = default;
        BlobReader blob = reader.GetBlobReader(reader.GetTypeSpecification(handle).Signature);
        if (blob.ReadSignatureTypeCode() != SignatureTypeCode.GenericTypeInstance)
        {
            return false;
        }
        blob.ReadSignatureTypeCode();
        EntityHandle generic = blob.ReadTypeHandle();
        if (generic.Kind != HandleKind.TypeReference)
        {
            return false;
        }
        type = (TypeReferenceHandle)generic;
        return true;
    }

    /// <summary>
    /// Looks for a field, or a method with the given parameter count, on a type and its base types.
    /// </summary>
    private static bool FindMember(AssemblyFile owner, TypeDefinitionHandle type, string name, bool isField, int parameters,
        Dictionary<string, AssemblyFile> answers, out AssemblyFile memberOwner, out CustomAttributeHandleCollection attributes)
    {
        for (int depth = 0; depth < answers.Count && owner != null; depth++)
        {
            MetadataReader reader = owner.Reader;
            TypeDefinition definition = reader.GetTypeDefinition(type);
            if (isField)
            {
                foreach (FieldDefinitionHandle field in definition.GetFields())
                {
                    if (reader.GetString(reader.GetFieldDefinition(field).Name) == name)
                    {
                        memberOwner = owner;
                        attributes = reader.GetFieldDefinition(field).GetCustomAttributes();
                        return true;
                    }
                }
            }
            else
            {
                foreach (MethodDefinitionHandle method in definition.GetMethods())
                {
                    MethodDefinition candidate = reader.GetMethodDefinition(method);
                    if (reader.GetString(candidate.Name) == name
                        && MethodParameterCount(reader, candidate) == parameters)
                    {
                        memberOwner = owner;
                        attributes = candidate.GetCustomAttributes();
                        return true;
                    }
                }
            }
            if (!TryGetBaseType(owner, definition, answers, out owner, out type))
            {
                break;
            }
        }
        memberOwner = null;
        attributes = default;
        return false;
    }

    /// <summary>Reads the parameter count from a method definition's signature.</summary>
    private static int MethodParameterCount(MetadataReader reader, MethodDefinition method)
    {
        BlobReader signature = reader.GetBlobReader(method.Signature);
        SignatureHeader header = signature.ReadSignatureHeader();
        if (header.IsGeneric)
        {
            signature.ReadCompressedInteger();
        }
        return signature.ReadCompressedInteger();
    }

    /// <summary>Finds the definition of a type's base type, in its own or another assembly.</summary>
    private static bool TryGetBaseType(AssemblyFile owner, TypeDefinition definition, Dictionary<string, AssemblyFile> answers,
        out AssemblyFile baseOwner, out TypeDefinitionHandle baseType)
    {
        baseOwner = null;
        baseType = default;
        EntityHandle handle = definition.BaseType;
        if (handle.Kind == HandleKind.TypeSpecification && TryGetGenericTypeReference(owner.Reader, (TypeSpecificationHandle)handle, out TypeReferenceHandle generic))
        {
            handle = generic;
        }
        switch (handle.Kind)
        {
            case HandleKind.TypeDefinition:
                baseOwner = owner;
                baseType = (TypeDefinitionHandle)handle;
                return true;
            case HandleKind.TypeReference:
                return ResolveTypeReference(owner.Reader, (TypeReferenceHandle)handle, answers, new Findings(), "", out baseOwner, out baseType);
            default:
                return false;
        }
    }

    /// <summary>Checks that a P/Invoke finds its library and entry point the way "dnvlf run" resolves them.</summary>
    private static void AuditImport(MetadataReader reader, MethodDefinition method, MethodImport import, Findings findings, string user,
        string appFolder, string frameworkFolder)
    {
        string module = reader.GetString(reader.GetModuleReference(import.Module).Name);
        string entry = import.Name.IsNil ? reader.GetString(method.Name) : reader.GetString(import.Name);
        if (!TryLoadLibrary(module, appFolder, frameworkFolder, out IntPtr library))
        {
            Add(findings.MissingLibraries, module, user);
            return;
        }
        MethodImportAttributes charSet = import.Attributes & MethodImportAttributes.CharSetMask;
        bool exact = (import.Attributes & MethodImportAttributes.ExactSpelling) != 0;
        bool found = NativeLibrary.TryGetExport(library, entry, out _)
            || (!exact && charSet != MethodImportAttributes.CharSetAnsi && NativeLibrary.TryGetExport(library, entry + "W", out _))
            || (!exact && NativeLibrary.TryGetExport(library, entry + "A", out _));
        if (!found)
        {
            Add(findings.MissingEntryPoints, module + "!" + entry, user);
        }
    }

    /// <summary>
    /// Loads a library as "dnvlf run" does: the runtime's own probing (the app folder, the framework folder
    /// and the system, with .NET's name variants), then the startup hook's resolver (<see cref="NativeProbe"/>).
    /// </summary>
    private static bool TryLoadLibrary(string module, string appFolder, string frameworkFolder, out IntPtr library)
    {
        if (NativeProbe.IsHaspDispatcher(module))
        {
            return NativeLibrary.TryLoad(Path.Combine(frameworkFolder, NativeProbe.ShimFolderName, NativeProbe.HaspAbsentLibrary), out library);
        }
        string[] runtimeProbing =
        {
            Path.Combine(appFolder, module + ".so"),
            Path.Combine(appFolder, "lib" + module + ".so"),
            Path.Combine(frameworkFolder, module + ".so"),
            Path.Combine(frameworkFolder, "lib" + module + ".so"),
            module, module + ".so", "lib" + module + ".so",
        };
        foreach (string candidate in runtimeProbing.Concat(NativeProbe.Candidates(module, appFolder, frameworkFolder)))
        {
            if ((!Path.IsPathRooted(candidate) || File.Exists(candidate)) && NativeLibrary.TryLoad(candidate, out library))
            {
                return true;
            }
        }
        library = IntPtr.Zero;
        return false;
    }

    /// <summary>Whether a file is a PE image with .NET metadata.</summary>
    private static bool IsManagedAssembly(string path)
    {
        try
        {
            using FileStream stream = File.OpenRead(path);
            using PEReader reader = new PEReader(stream);
            return reader.HasMetadata;
        }
        catch (Exception e) when (e is BadImageFormatException || e is IOException || e is UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>Whether attributes mark code as supported on Windows but not on Linux.</summary>
    private static bool IsWindowsOnly(MetadataReader reader, CustomAttributeHandleCollection attributes)
    {
        bool windows = false;
        foreach (CustomAttributeHandle handle in attributes)
        {
            CustomAttribute attribute = reader.GetCustomAttribute(handle);
            if (AttributeName(reader, attribute) != SupportedPlatformAttribute)
            {
                continue;
            }
            BlobReader value = reader.GetBlobReader(attribute.Value);
            value.ReadUInt16();
            string platform = (value.ReadSerializedString() ?? "").ToLowerInvariant();
            if (LinuxPlatformNames.Any(platform.StartsWith))
            {
                return false;
            }
            windows |= platform.StartsWith("windows", StringComparison.Ordinal);
        }
        return windows;
    }

    /// <summary>Simple name of an attribute's type.</summary>
    private static string AttributeName(MetadataReader reader, CustomAttribute attribute)
    {
        EntityHandle type;
        if (attribute.Constructor.Kind == HandleKind.MemberReference)
        {
            type = reader.GetMemberReference((MemberReferenceHandle)attribute.Constructor).Parent;
        }
        else if (attribute.Constructor.Kind == HandleKind.MethodDefinition)
        {
            type = reader.GetMethodDefinition((MethodDefinitionHandle)attribute.Constructor).GetDeclaringType();
        }
        else
        {
            return "";
        }
        return type.Kind switch
        {
            HandleKind.TypeReference => reader.GetString(reader.GetTypeReference((TypeReferenceHandle)type).Name),
            HandleKind.TypeDefinition => reader.GetString(reader.GetTypeDefinition((TypeDefinitionHandle)type).Name),
            _ => "",
        };
    }

    /// <summary>Full name of a type definition, nested types as Outer+Inner.</summary>
    private static string TypeDefinitionName(MetadataReader reader, TypeDefinitionHandle handle)
    {
        TypeDefinition type = reader.GetTypeDefinition(handle);
        TypeDefinitionHandle outer = type.GetDeclaringType();
        if (!outer.IsNil)
        {
            return TypeDefinitionName(reader, outer) + "+" + reader.GetString(type.Name);
        }
        return JoinName(reader.GetString(type.Namespace), reader.GetString(type.Name));
    }

    /// <summary>Joins a namespace and a type name.</summary>
    private static string JoinName(string space, string name)
    {
        return space.Length == 0 ? name : space + "." + name;
    }

    /// <summary>Adds a user of an item.</summary>
    private static void Add(SortedDictionary<string, SortedSet<string>> items, string item, string user)
    {
        if (!items.TryGetValue(item, out SortedSet<string> users))
        {
            users = new SortedSet<string>(StringComparer.Ordinal);
            items[item] = users;
        }
        users.Add(user);
    }

    /// <summary>Builds the Markdown report.</summary>
    private static string Report(string exe, int assemblyCount, Findings findings)
    {
        StringBuilder text = new StringBuilder();
        text.Append("# dnvlf audit: ").Append(Path.GetFileName(exe)).Append("\n\n");
        text.Append(assemblyCount).Append(" assemblies in ").Append(Path.GetDirectoryName(exe)).Append("\n\n");
        text.Append("| Finding | Count | Fails as |\n|---|---|---|\n");
        text.Append("| Missing assemblies | ").Append(findings.MissingAssemblies.Count).Append(" | FileNotFoundException when code using them is compiled |\n");
        text.Append("| Missing types | ").Append(findings.MissingTypes.Count).Append(" | TypeLoadException |\n");
        text.Append("| Missing members | ").Append(findings.MissingMembers.Count).Append(" | MissingMethodException / MissingFieldException |\n");
        text.Append("| Windows-only members | ").Append(findings.WindowsOnly.Count).Append(" | PlatformNotSupportedException when called |\n");
        text.Append("| Missing native libraries | ").Append(findings.MissingLibraries.Count).Append(" | DllNotFoundException when called |\n");
        text.Append("| Missing entry points | ").Append(findings.MissingEntryPoints.Count).Append(" | EntryPointNotFoundException when called |\n");
        Section(text, "Missing assemblies", findings.MissingAssemblies);
        Section(text, "Missing types", findings.MissingTypes);
        Section(text, "Missing members", findings.MissingMembers);
        Section(text, "Windows-only members", findings.WindowsOnly);
        Section(text, "Missing native libraries", findings.MissingLibraries);
        Section(text, "Missing entry points", findings.MissingEntryPoints);
        return text.ToString();
    }

    /// <summary>Appends one section: each item with the assemblies that use it.</summary>
    private static void Section(StringBuilder text, string title, SortedDictionary<string, SortedSet<string>> items)
    {
        if (items.Count == 0)
        {
            return;
        }
        text.Append("\n## ").Append(title).Append("\n\n");
        foreach (KeyValuePair<string, SortedSet<string>> item in items)
        {
            string users = string.Join(", ", item.Value.Take(MaxReferrers));
            if (item.Value.Count > MaxReferrers)
            {
                users += " and " + (item.Value.Count - MaxReferrers) + " more";
            }
            text.Append("- `").Append(item.Key).Append("` — ").Append(users).Append('\n');
        }
    }
}
