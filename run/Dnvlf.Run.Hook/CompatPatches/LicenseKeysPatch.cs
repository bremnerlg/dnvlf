using System;
using System.Collections;
using System.ComponentModel.Design;
using System.Formats.Nrbf;
using System.IO;
using System.Reflection;
using System.Runtime.Serialization;
using Dnvlf.Run.Hook;
using MonoMod.RuntimeDetour;

namespace Dnvlf.Compat;

/// <summary>
/// Compat patch: licence keys compiled into .NET Framework apps.
///
/// The license compiler of .NET Framework (lc.exe) stores the keys of licensed components, such as DevExpress,
/// in the exe's ".licenses" resource with BinaryFormatter: an object[] of the crypto key and a Hashtable.
/// .NET has no BinaryFormatter, so RuntimeLicenseContext throws NotSupportedException and the components
/// find no key. The patch detours DesigntimeLicenseContextSerializer.DeserializeUsingBinaryFormatter to read
/// the same payload with System.Formats.Nrbf, which reads the records without creating any type from them,
/// and keeps only string keys and values.
/// </summary>
internal static class LicenseKeysPatch
{
    /// <summary>Size of the chunks the payload is copied in.</summary>
    private const int CopyChunkSize = 4096;

    /// <summary>The detour; kept so it stays installed.</summary>
    private static Hook deserializeHook;

    /// <summary>RuntimeLicenseContext._savedLicenseKeys.</summary>
    private static FieldInfo savedKeysField;

    /// <summary>Installs the detour.</summary>
    public static void Install()
    {
        Type serializer = typeof(DesigntimeLicenseContextSerializer);
        MethodInfo deserialize = serializer.GetMethod("DeserializeUsingBinaryFormatter", BindingFlags.Static | BindingFlags.NonPublic)
            ?? throw new MissingMethodException(serializer.FullName, "DeserializeUsingBinaryFormatter");
        Type context = deserialize.GetParameters()[2].ParameterType;
        savedKeysField = context.GetField("_savedLicenseKeys", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)
            ?? throw new MissingFieldException(context.FullName, "_savedLicenseKeys");
        deserializeHook = new Hook(deserialize, new Action<Action<object, string, object>, object, string, object>(DeserializeDetour));
        Diagnostics.Append(Diagnostics.CompatLogName, "# compat patch installed: .licenses resources (BinaryFormatter) read with System.Formats.Nrbf");
    }

    /// <summary>Reads object[] { cryptoKey, Hashtable } and keeps the keys when the crypto key matches.</summary>
    private static void DeserializeDetour(Action<object, string, object> orig, object stream, string cryptoKey, object context)
    {
        try
        {
            if (NrbfDecoder.Decode(Buffer((Stream)stream)) is not SZArrayRecord<SerializationRecord> root)
            {
                return;
            }
            SerializationRecord[] items = root.GetArray();
            if (items.Length < 2 || TextOf(items[0]) != cryptoKey || items[1] is not ClassRecord table)
            {
                return;
            }
            SerializationRecord[] keys = (table.GetArrayRecord("Keys") as SZArrayRecord<SerializationRecord>)?.GetArray() ?? Array.Empty<SerializationRecord>();
            SerializationRecord[] values = (table.GetArrayRecord("Values") as SZArrayRecord<SerializationRecord>)?.GetArray() ?? Array.Empty<SerializationRecord>();
            Hashtable saved = new Hashtable(StringComparer.OrdinalIgnoreCase);
            for (int index = 0; index < Math.Min(keys.Length, values.Length); index++)
            {
                string key = TextOf(keys[index]);
                if (key != null)
                {
                    saved[key] = TextOf(values[index]);
                }
            }
            savedKeysField.SetValue(context, saved);
            Diagnostics.Append(Diagnostics.CompatLogName, "COMPAT .licenses resource read: " + saved.Count + " keys");
        }
        catch (Exception e) when (e is SerializationException || e is NotSupportedException || e is InvalidCastException || e is IOException)
        {
            Diagnostics.Append(Diagnostics.CompatLogName, "COMPAT .licenses resource not read: " + e.Message);
        }
    }

    /// <summary>
    /// Copies the payload through Read(byte[], int, int): the serializer's stream wrapper has read the first
    /// byte to tell the format and gives it back only through that overload.
    /// </summary>
    private static MemoryStream Buffer(Stream stream)
    {
        MemoryStream copy = new MemoryStream();
        byte[] chunk = new byte[CopyChunkSize];
        int count;
        while ((count = stream.Read(chunk, 0, chunk.Length)) > 0)
        {
            copy.Write(chunk, 0, count);
        }
        copy.Position = 0;
        return copy;
    }

    /// <summary>The string of a record; null for anything else.</summary>
    private static string TextOf(SerializationRecord record)
    {
        return record is PrimitiveTypeRecord<string> text ? text.Value : null;
    }
}
