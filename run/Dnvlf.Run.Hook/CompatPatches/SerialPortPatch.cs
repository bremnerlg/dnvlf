using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Ports;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using Dnvlf.Devices;
using Dnvlf.Run.Hook;
using MonoMod.RuntimeDetour;

namespace Dnvlf.Compat;

/// <summary>
/// Compat patch: serial ports named as on Windows.
///
/// Apps written for Windows open "COM3" and list ports with <c>SerialPort.GetPortNames()</c>. On Linux the
/// System.IO.Ports build opens device paths and lists /dev/tty* names. The patch:
/// - lists the Windows names of <see cref="SerialDevices"/> in <c>GetPortNames</c>;
/// - opens COM&lt;n&gt; on its device node; the app still sees "COM3" as <c>PortName</c>. A port that is not present
///   throws <c>IOException("The port 'COM3' does not exist.")</c> and a port in use or not permitted
///   <c>UnauthorizedAccessException("Access to the port 'COM3' is denied.")</c>, the Windows messages;
/// - accepts DTR/RTS changes and reads CTS/DSR/CD as off on ports without modem lines (pseudo-terminals of
///   simulators and some USB CDC devices answer ENOTTY or EINVAL), as Windows virtual COM drivers do.
/// </summary>
internal static class SerialPortPatch
{
    /// <summary>Errno of an ioctl that the device does not support (ENOTTY).</summary>
    private const int NotATerminalErrno = 25;

    /// <summary>Errno of an ioctl with arguments the device rejects (EINVAL).</summary>
    private const int InvalidArgumentErrno = 22;

    /// <summary>Message of ENOTTY, for exceptions that carry no errno.</summary>
    private const string NotATerminalMessage = "Inappropriate ioctl for device";

    /// <summary>Name of the internal stream type.</summary>
    private const string SerialStreamTypeName = "System.IO.Ports.SerialStream";

    /// <summary>Group that may open serial ports, by distribution family, for the hint in the compat log.</summary>
    private const string SerialGroupHint = "uucp (Arch) or dialout (Debian, Ubuntu, Fedora)";

    /// <summary>Detours; kept so they stay installed.</summary>
    private static readonly List<Hook> Hooks = new List<Hook>();

    /// <summary>DTR and RTS a stream was last given, for ports that cannot report them.</summary>
    private static readonly ConditionalWeakTable<object, Dictionary<string, bool>> RememberedLines =
        new ConditionalWeakTable<object, Dictionary<string, bool>>();

    /// <summary>
    /// Streams whose device refused a modem-line ioctl: the line detours answer for them without asking the
    /// device again, which would throw again.
    /// </summary>
    private static readonly ConditionalWeakTable<object, object> WithoutModemLines = new ConditionalWeakTable<object, object>();

    /// <summary>Value stored in <see cref="WithoutModemLines"/>.</summary>
    private static readonly object NoModemLines = new object();

    /// <summary>The private field that holds <c>SerialPort.PortName</c>.</summary>
    private static FieldInfo portNameField;

    /// <summary>Installs the detours; called once System.IO.Ports has loaded.</summary>
    public static void Install()
    {
        portNameField = typeof(SerialPort).GetField("_portName", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new MissingFieldException(nameof(SerialPort), "_portName");
        Hooks.Add(new Hook(typeof(SerialPort).GetMethod(nameof(SerialPort.GetPortNames), BindingFlags.Static | BindingFlags.Public),
            new Func<Func<string[]>, string[]>(GetPortNamesDetour)));
        Hooks.Add(new Hook(typeof(SerialPort).GetMethod(nameof(SerialPort.Open), Type.EmptyTypes),
            new Action<Action<SerialPort>, SerialPort>(OpenDetour)));
        Type stream = typeof(SerialPort).Assembly.GetType(SerialStreamTypeName, true);
        foreach (string line in new[] { "DtrEnable", "RtsEnable" })
        {
            PropertyInfo property = stream.GetProperty(line, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            string name = line;
            Hooks.Add(new Hook(property.SetMethod, new Action<Action<object, bool>, object, bool>((orig, self, value) => SetLine(orig, self, value, name))));
            Hooks.Add(new Hook(property.GetMethod, new Func<Func<object, bool>, object, bool>((orig, self) => GetLine(orig, self, name))));
        }
        foreach (string line in new[] { "CtsHolding", "DsrHolding", "CDHolding" })
        {
            PropertyInfo property = stream.GetProperty(line, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            Hooks.Add(new Hook(property.GetMethod, new Func<Func<object, bool>, object, bool>(GetInputLine)));
        }
        Diagnostics.Append(Diagnostics.CompatLogName,
            "# compat patch installed: SerialPort COM names (GetPortNames, Open) and modem lines on ports without them");
    }

    /// <summary>Lists the Windows names of the ports present.</summary>
    private static string[] GetPortNamesDetour(Func<string[]> orig)
    {
        return SerialDevices.List().Select(device => device.ComName).ToArray();
    }

    /// <summary>Opens COM&lt;n&gt; on its device node; other names open unchanged.</summary>
    private static void OpenDetour(Action<SerialPort> orig, SerialPort self)
    {
        string comName = self.PortName;
        if (!SerialDevices.IsComName(comName))
        {
            orig(self);
            return;
        }
        string devNode = SerialDevices.FindDevNode(comName);
        if (devNode == null)
        {
            throw new IOException("The port '" + comName + "' does not exist.");
        }
        portNameField.SetValue(self, devNode);
        try
        {
            orig(self);
        }
        catch (UnauthorizedAccessException e)
        {
            Diagnostics.Append(Diagnostics.CompatLogName, "COMPAT SerialPort.Open(" + comName + " = " + devNode + ") denied: "
                + e.Message + "; the port is in use, or the user is not in the group that owns it: " + SerialGroupHint);
            throw new UnauthorizedAccessException("Access to the port '" + comName + "' is denied.", e);
        }
        finally
        {
            portNameField.SetValue(self, comName);
        }
    }

    /// <summary>Sets DTR or RTS; on a port without modem lines remembers the value instead.</summary>
    private static void SetLine(Action<object, bool> orig, object self, bool value, string line)
    {
        RememberedLines.GetOrCreateValue(self)[line] = value;
        if (WithoutModemLines.TryGetValue(self, out _))
        {
            return;
        }
        try
        {
            orig(self, value);
        }
        catch (IOException e) when (IsUnsupportedIoctl(e))
        {
            WithoutModemLines.AddOrUpdate(self, NoModemLines);
        }
    }

    /// <summary>Reads DTR or RTS; on a port without modem lines returns the value last set.</summary>
    private static bool GetLine(Func<object, bool> orig, object self, string line)
    {
        if (!WithoutModemLines.TryGetValue(self, out _))
        {
            try
            {
                return orig(self);
            }
            catch (IOException e) when (IsUnsupportedIoctl(e))
            {
                WithoutModemLines.AddOrUpdate(self, NoModemLines);
            }
        }
        return RememberedLines.GetOrCreateValue(self).TryGetValue(line, out bool value) && value;
    }

    /// <summary>Reads CTS, DSR or CD; off on a port without modem lines.</summary>
    private static bool GetInputLine(Func<object, bool> orig, object self)
    {
        if (WithoutModemLines.TryGetValue(self, out _))
        {
            return false;
        }
        try
        {
            return orig(self);
        }
        catch (IOException e) when (IsUnsupportedIoctl(e))
        {
            WithoutModemLines.AddOrUpdate(self, NoModemLines);
            return false;
        }
    }

    /// <summary>Whether an exception comes from a modem-line ioctl the device does not support.</summary>
    private static bool IsUnsupportedIoctl(IOException e)
    {
        return e.HResult == NotATerminalErrno || e.HResult == InvalidArgumentErrno
            || e.Message.Contains(NotATerminalMessage, StringComparison.Ordinal);
    }
}
