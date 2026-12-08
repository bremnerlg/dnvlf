using System;
using System.IO;
using System.Reflection;
using Dnvlf.Run.Hook;
using MonoMod.RuntimeDetour;

namespace Dnvlf.Compat;

/// <summary>
/// Compat patch: <see cref="StrongNameKeyPair"/> constructors and <see cref="AssemblyName.KeyPair"/>.
/// DevExpress builds dynamic assemblies with a key pair (<c>new StrongNameKeyPair(bytes)</c>) for its
/// reflection helpers. On .NET Framework the constructor just holds the key data; on .NET (Core)
/// every constructor throws PlatformNotSupportedException ("Strong-name signing is not supported on
/// this platform"), although signing is never performed there. This patch makes the constructors do
/// nothing, so the object exists and is ignored later, which is how .NET Core treats a key pair given
/// to a dynamic assembly. The <c>AssemblyName.KeyPair</c> setter, which DevExpress calls next, throws
/// the same exception and is made a no-op in the same way.
///
/// The patch never signs, verifies, or changes the identity of an assembly; it only prevents the
/// unsupported setter from aborting the caller.
/// </summary>
internal static class StrongNamePatch
{
    /// <summary>The detours; kept so they stay installed.</summary>
    private static Hook[] hooks;

    /// <summary>Detour signature for the <c>AssemblyName.KeyPair</c> setter.</summary>
    private delegate void DetourKeyPairSetter(Action<AssemblyName, StrongNameKeyPair> orig, AssemblyName self, StrongNameKeyPair value);

    /// <summary>Detour signature for the byte[] constructor.</summary>
    private delegate void DetourBytes(Action<StrongNameKeyPair, byte[]> orig, StrongNameKeyPair self, byte[] keyPairArray);

    /// <summary>Detour signature for the FileStream constructor.</summary>
    private delegate void DetourStream(Action<StrongNameKeyPair, FileStream> orig, StrongNameKeyPair self, FileStream keyPairFile);

    /// <summary>Detour signature for the string constructor.</summary>
    private delegate void DetourString(Action<StrongNameKeyPair, string> orig, StrongNameKeyPair self, string keyPairContainer);

    /// <summary>Installs the detours on the three public constructors and the setter.</summary>
    public static void Install()
    {
        var bytesCtor = typeof(StrongNameKeyPair).GetConstructor(new Type[] { typeof(byte[]) });
        var streamCtor = typeof(StrongNameKeyPair).GetConstructor(new Type[] { typeof(FileStream) });
        var stringCtor = typeof(StrongNameKeyPair).GetConstructor(new Type[] { typeof(string) });
        hooks = new Hook[]
        {
            new Hook(bytesCtor, new DetourBytes(BytesDetour)),
            new Hook(streamCtor, new DetourStream(StreamDetour)),
            new Hook(stringCtor, new DetourString(StringDetour)),
            new Hook(typeof(AssemblyName).GetProperty("KeyPair").SetMethod, new DetourKeyPairSetter(KeyPairSetterDetour)),
        };
        Diagnostics.Append(Diagnostics.CompatLogName, "# compat patch installed: StrongNameKeyPair constructors and AssemblyName.KeyPair setter (no-op)");
    }

    /// <summary>Setter body for <c>AssemblyName.KeyPair</c>: does nothing.</summary>
    private static void KeyPairSetterDetour(Action<AssemblyName, StrongNameKeyPair> orig, AssemblyName self, StrongNameKeyPair value)
    {
    }

    /// <summary>Constructor body for key data given as bytes: does nothing.</summary>
    private static void BytesDetour(Action<StrongNameKeyPair, byte[]> orig, StrongNameKeyPair self, byte[] keyPairArray)
    {
    }

    /// <summary>Constructor body for key data given as a file: does nothing.</summary>
    private static void StreamDetour(Action<StrongNameKeyPair, FileStream> orig, StrongNameKeyPair self, FileStream keyPairFile)
    {
    }

    /// <summary>Constructor body for key data given as a container name: does nothing.</summary>
    private static void StringDetour(Action<StrongNameKeyPair, string> orig, StrongNameKeyPair self, string keyPairContainer)
    {
    }
}
