using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using Dnvlf.Run.Hook;
using System.Linq;
using System.Text.RegularExpressions;

namespace Dnvlf.Devices;

/// <summary>One serial port as Windows describes it, backed by a Linux device node.</summary>
internal sealed class SerialDevice
{
    /// <summary>Windows port name, such as COM3.</summary>
    public string ComName;

    /// <summary>Device node the port opens, such as /dev/ttyUSB0.</summary>
    public string DevNode;

    /// <summary>Device Manager name without the port, such as "Silicon Labs CP210x USB to UART Bridge".</summary>
    public string Description;

    /// <summary>Plug and Play instance id, such as USB\VID_10C4&amp;PID_EA60\0001.</summary>
    public string PnpDeviceId;

    /// <summary>Provider of the Windows driver, such as "Silicon Labs".</summary>
    public string Manufacturer;

    /// <summary>Name of the Windows driver service, such as "silabser".</summary>
    public string Service;

    /// <summary>USB vendor id; 0 when the port is not USB.</summary>
    public ushort VendorId;

    /// <summary>USB product id; 0 when the port is not USB.</summary>
    public ushort ProductId;

    /// <summary>Name Windows shows: the description with the port, such as "… (COM3)".</summary>
    public string Name => Description + " (" + ComName + ")";
}

/// <summary>
/// The serial ports of this machine with the names Windows gives them, read from sysfs:
/// USB-UART bridges (ttyUSB*), USB CDC-ACM devices (ttyACM*), Bluetooth RFCOMM ports (rfcomm*) and on-board
/// UARTs (ttyS* with a known UART type), plus ports named in DNVLF_COM_PORTS.
///
/// COM numbers are stable as on Windows, where the COM Name Arbiter remembers each device: ttyS&lt;n&gt; is
/// COM&lt;n+1&gt;, any other device keeps the number it got when first seen (the lowest free from COM3), stored
/// in ~/.local/share/dnvlf/devices/com-ports.tsv by its /dev/serial/by-id name or its sysfs path.
///
/// DNVLF_COM_PORTS adds ports for simulators and adapters udev does not know:
/// "COM9=/tmp/ttyV0;COM10=/dev/pts/4,10C4:EA60" (an optional USB vendor:product id makes the port look like
/// that USB device). A device it names is listed under that name only, and an entry whose name or device an
/// earlier entry already has is left out.
/// </summary>
internal static class SerialDevices
{
    /// <summary>Variable that names extra ports.</summary>
    public const string ExtraPortsVariable = "DNVLF_COM_PORTS";

    /// <summary>DNVLF_COM_PORTS entries already reported as duplicates.</summary>
    private static readonly ConcurrentDictionary<string, bool> DuplicateEntries = new ConcurrentDictionary<string, bool>(StringComparer.Ordinal);

    /// <summary>Folder of the tty class in sysfs.</summary>
    private const string TtyClassFolder = "/sys/class/tty";

    /// <summary>Folder of udev's stable links to serial devices.</summary>
    private const string ByIdFolder = "/dev/serial/by-id";

    /// <summary>File that remembers COM numbers, below the user's data folder.</summary>
    private const string ComNumberFile = ".local/share/dnvlf/devices/com-ports.tsv";

    /// <summary>First COM number given to a device that is not an on-board UART.</summary>
    private const int FirstDynamicComNumber = 3;

    /// <summary>Value of sysfs "type" for a UART slot without hardware (PORT_UNKNOWN).</summary>
    private const string UnknownUartType = "0";

    /// <summary>Class GUID of "Ports (COM &amp; LPT)" in Windows.</summary>
    public const string PortsClassGuid = "{4d36e978-e325-11ce-bfc1-08002be10318}";

    /// <summary>Description, manufacturer and service Windows gives a port, by Linux driver name.</summary>
    private static readonly Dictionary<string, (string Description, string Manufacturer, string Service)> UsbDrivers =
        new Dictionary<string, (string, string, string)>(StringComparer.Ordinal)
        {
            ["cp210x"] = ("Silicon Labs CP210x USB to UART Bridge", "Silicon Labs", "silabser"),
            ["ftdi_sio"] = ("USB Serial Port", "FTDI", "FTSER2K"),
            ["ch341-uart"] = ("USB-SERIAL CH340", "wch.cn", "CH341SER_A64"),
            ["ch341"] = ("USB-SERIAL CH340", "wch.cn", "CH341SER_A64"),
            ["pl2303"] = ("Prolific USB-to-Serial Comm Port", "Prolific", "Ser2pl"),
            ["cdc_acm"] = ("USB Serial Device", "Microsoft", "usbser"),
        };

    /// <summary>Name prefixes of tty devices that are serial ports.</summary>
    private static readonly string[] PortPrefixes = { "ttyUSB", "ttyACM", "rfcomm", "ttyS" };

    /// <summary>Pattern of a Windows port name.</summary>
    private static readonly Regex ComPattern = new Regex(@"^COM(\d+)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>Guards the COM number file.</summary>
    private static readonly object NumberLock = new object();

    /// <summary>Returns whether a name is a Windows port name, such as COM3.</summary>
    /// <param name="name">The name.</param>
    /// <returns>True for COM followed by digits, in any case.</returns>
    public static bool IsComName(string name)
    {
        return name != null && ComPattern.IsMatch(name);
    }

    /// <summary>Lists the serial ports present now, ordered by COM number.</summary>
    /// <returns>The ports.</returns>
    public static List<SerialDevice> List()
    {
        List<SerialDevice> devices = new List<SerialDevice>();
        lock (NumberLock)
        {
            Dictionary<string, int> numbers = ReadNumbers();
            Dictionary<string, int> before = new Dictionary<string, int>(numbers, StringComparer.Ordinal);
            HashSet<int> reserved = new HashSet<int>();
            HashSet<string> extraTargets = new HashSet<string>(StringComparer.Ordinal);
            foreach (SerialDevice extra in ReadExtraPorts())
            {
                reserved.Add(ComNumber(extra.ComName));
                extraTargets.Add(Resolve(extra.DevNode) ?? extra.DevNode);
                devices.Add(extra);
            }
            List<(string Tty, SerialDevice Device)> ports = new List<(string, SerialDevice)>();
            foreach (string tty in ListTtys())
            {
                SerialDevice device = Describe(tty);
                // A device that DNVLF_COM_PORTS names is listed under that name only.
                if (device == null || extraTargets.Contains(Resolve(device.DevNode) ?? device.DevNode))
                {
                    continue;
                }
                if (TryUartNumber(tty, out int uartNumber))
                {
                    reserved.Add(uartNumber);
                }
                ports.Add((tty, device));
            }
            Dictionary<string, string> byId = ReadByIdNames();
            foreach ((string tty, SerialDevice device) in ports)
            {
                device.ComName = "COM" + AssignNumber(tty, numbers, reserved, byId).ToString(CultureInfo.InvariantCulture);
                devices.Add(device);
            }
            if (numbers.Count != before.Count || numbers.Any(pair => !before.TryGetValue(pair.Key, out int old) || old != pair.Value))
            {
                WriteNumbers(numbers);
            }
        }
        devices.Sort((a, b) => ComNumber(a.ComName).CompareTo(ComNumber(b.ComName)));
        return devices;
    }

    /// <summary>Finds the device node of a Windows port name.</summary>
    /// <param name="comName">The port name, such as COM3.</param>
    /// <returns>The device node; null when no such port is present.</returns>
    public static string FindDevNode(string comName)
    {
        foreach (SerialDevice device in List())
        {
            if (string.Equals(device.ComName, comName, StringComparison.OrdinalIgnoreCase))
            {
                return device.DevNode;
            }
        }
        return null;
    }

    /// <summary>Folders whose changes add or remove ports: /dev and the folders of the extra ports.</summary>
    /// <returns>The folders that exist.</returns>
    public static List<string> WatchedFolders()
    {
        List<string> folders = new List<string> { "/dev" };
        foreach ((string _, string path, string _) in ParseExtraPorts())
        {
            string folder = Path.GetDirectoryName(path);
            if (folder != null && Directory.Exists(folder) && !folders.Contains(folder))
            {
                folders.Add(folder);
            }
        }
        return folders;
    }

    /// <summary>Returns whether a file name in a watched folder can be a serial port.</summary>
    /// <param name="name">The file name.</param>
    /// <returns>True for the tty prefixes of serial ports and for the extra ports' names.</returns>
    public static bool IsPortFileName(string name)
    {
        if (PortPrefixes.Any(prefix => name.StartsWith(prefix, StringComparison.Ordinal)))
        {
            return true;
        }
        foreach ((string _, string path, string _) in ParseExtraPorts())
        {
            if (Path.GetFileName(path) == name)
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>Number of a Windows port name.</summary>
    private static int ComNumber(string comName)
    {
        Match match = ComPattern.Match(comName ?? "");
        return match.Success ? int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture) : int.MaxValue;
    }

    /// <summary>Lists tty names with a serial-port prefix that have a device node.</summary>
    private static IEnumerable<string> ListTtys()
    {
        if (!Directory.Exists(TtyClassFolder))
        {
            yield break;
        }
        foreach (string entry in Directory.EnumerateFileSystemEntries(TtyClassFolder))
        {
            string name = Path.GetFileName(entry);
            if (PortPrefixes.Any(prefix => name.StartsWith(prefix, StringComparison.Ordinal)) && File.Exists("/dev/" + name))
            {
                yield return name;
            }
        }
    }

    /// <summary>Builds the Windows description of one tty, or null when it is not a usable port.</summary>
    private static SerialDevice Describe(string tty)
    {
        string classFolder = Path.Combine(TtyClassFolder, tty);
        SerialDevice device = new SerialDevice { DevNode = "/dev/" + tty };
        if (tty.StartsWith("ttyS", StringComparison.Ordinal))
        {
            string type = ReadAttribute(Path.Combine(classFolder, "type"));
            if (type == null || type == UnknownUartType)
            {
                return null;
            }
            device.Description = "Communications Port";
            device.Manufacturer = "(Standard port types)";
            device.Service = "Serial";
            device.PnpDeviceId = @"ACPI\PNP0501\" + tty.Substring("ttyS".Length);
            return device;
        }
        if (tty.StartsWith("rfcomm", StringComparison.Ordinal))
        {
            device.Description = "Standard Serial over Bluetooth link";
            device.Manufacturer = "Microsoft";
            device.Service = "BTHMODEM";
            device.PnpDeviceId = @"BTHENUM\{00001101-0000-1000-8000-00805F9B34FB}_LOCALMFG&0000\" + tty.ToUpperInvariant();
            return device;
        }
        string driver = LinkName(Path.Combine(classFolder, "device", "driver"));
        string usbDevice = FindUsbDevice(Path.Combine(classFolder, "device"));
        if (usbDevice == null)
        {
            return null;
        }
        device.VendorId = ParseHex(ReadAttribute(Path.Combine(usbDevice, "idVendor")));
        device.ProductId = ParseHex(ReadAttribute(Path.Combine(usbDevice, "idProduct")));
        if (driver != null && UsbDrivers.TryGetValue(driver, out (string Description, string Manufacturer, string Service) known))
        {
            (device.Description, device.Manufacturer, device.Service) = known;
        }
        else
        {
            device.Description = ReadAttribute(Path.Combine(usbDevice, "product")) ?? "USB Serial Device";
            device.Manufacturer = ReadAttribute(Path.Combine(usbDevice, "manufacturer")) ?? "Microsoft";
            device.Service = "usbser";
        }
        device.PnpDeviceId = UsbInstanceId(usbDevice, classFolder, device.VendorId, device.ProductId);
        return device;
    }

    /// <summary>Plug and Play id of a USB port: VID, PID, the interface of a composite device, the serial.</summary>
    private static string UsbInstanceId(string usbDevice, string classFolder, ushort vendorId, ushort productId)
    {
        string id = "USB\\VID_" + vendorId.ToString("X4", CultureInfo.InvariantCulture) + "&PID_" + productId.ToString("X4", CultureInfo.InvariantCulture);
        string interfaces = ReadAttribute(Path.Combine(usbDevice, "bNumInterfaces"));
        string interfaceNumber = ReadAttribute(Path.Combine(Resolve(Path.Combine(classFolder, "device")) ?? "", "..", "bInterfaceNumber"))
            ?? ReadAttribute(Path.Combine(classFolder, "device", "bInterfaceNumber"));
        if (interfaces != null && interfaces.Trim() != "1" && interfaceNumber != null)
        {
            id += "&MI_" + interfaceNumber.Trim().PadLeft(2, '0');
        }
        string serial = ReadAttribute(Path.Combine(usbDevice, "serial"));
        return id + "\\" + (serial ?? Path.GetFileName(usbDevice).Replace('-', '&').Replace('.', '&').ToUpperInvariant());
    }

    /// <summary>Walks up from a tty's device folder to the USB device (the folder with idVendor).</summary>
    private static string FindUsbDevice(string deviceLink)
    {
        string folder = Resolve(deviceLink);
        while (folder != null && folder.StartsWith("/sys/", StringComparison.Ordinal))
        {
            if (File.Exists(Path.Combine(folder, "idVendor")))
            {
                return folder;
            }
            folder = Path.GetDirectoryName(folder);
        }
        return null;
    }

    /// <summary>The COM number of an on-board UART: ttyS&lt;n&gt; → n+1.</summary>
    private static bool TryUartNumber(string tty, out int number)
    {
        if (tty.StartsWith("ttyS", StringComparison.Ordinal)
            && int.TryParse(tty.AsSpan("ttyS".Length), NumberStyles.None, CultureInfo.InvariantCulture, out int uart))
        {
            number = uart + 1;
            return true;
        }
        number = 0;
        return false;
    }

    /// <summary>
    /// Gives a tty its COM number: ttyS&lt;n&gt; → n+1, else the remembered or the lowest free number that no
    /// UART or extra port present holds.
    /// </summary>
    private static int AssignNumber(string tty, Dictionary<string, int> numbers, HashSet<int> reserved, Dictionary<string, string> byId)
    {
        if (TryUartNumber(tty, out int uartNumber))
        {
            return uartNumber;
        }
        string key = StableKey(tty, byId);
        if (numbers.TryGetValue(key, out int known) && !reserved.Contains(known))
        {
            return known;
        }
        HashSet<int> used = new HashSet<int>(numbers.Values);
        used.UnionWith(reserved);
        int number = FirstDynamicComNumber;
        while (used.Contains(number))
        {
            number++;
        }
        numbers[key] = number;
        return number;
    }

    /// <summary>
    /// Key that identifies the device behind a tty across plugs: its /dev/serial/by-id name (vendor, product
    /// and serial), else its sysfs device path (the USB port it is plugged into).
    /// </summary>
    /// <param name="tty">The tty, such as ttyUSB0.</param>
    /// <param name="byId">tty to /dev/serial/by-id name, from <see cref="ReadByIdNames"/>.</param>
    private static string StableKey(string tty, Dictionary<string, string> byId)
    {
        if (byId.TryGetValue(tty, out string name))
        {
            return "by-id:" + name;
        }
        return "path:" + (Resolve(Path.Combine(TtyClassFolder, tty, "device")) ?? tty);
    }

    /// <summary>The /dev/serial/by-id links, read once per listing: the tty each names, to the link's name.</summary>
    private static Dictionary<string, string> ReadByIdNames()
    {
        Dictionary<string, string> names = new Dictionary<string, string>(StringComparer.Ordinal);
        if (Directory.Exists(ByIdFolder))
        {
            foreach (string link in Directory.EnumerateFileSystemEntries(ByIdFolder))
            {
                string tty = LinkName(link);
                if (tty != null)
                {
                    names.TryAdd(tty, Path.GetFileName(link));
                }
            }
        }
        return names;
    }

    /// <summary>Ports named in DNVLF_COM_PORTS whose path exists (a link whose target is gone does not).</summary>
    private static IEnumerable<SerialDevice> ReadExtraPorts()
    {
        foreach ((string com, string path, string usbId) in ParseExtraPorts())
        {
            string target = Resolve(path) ?? path;
            if (!File.Exists(target))
            {
                continue;
            }
            SerialDevice device = new SerialDevice
            {
                ComName = com.ToUpperInvariant(),
                DevNode = path,
                Description = "Communications Port",
                Manufacturer = "(Standard port types)",
                Service = "Serial",
                PnpDeviceId = @"ROOT\PORTS\" + com.ToUpperInvariant(),
            };
            string[] ids = usbId?.Split(':');
            if (ids != null && ids.Length == 2)
            {
                device.VendorId = ParseHex(ids[0]);
                device.ProductId = ParseHex(ids[1]);
                string driver = device.VendorId == 0x10C4 ? "cp210x" : "cdc_acm";
                (device.Description, device.Manufacturer, device.Service) = UsbDrivers[driver];
                device.PnpDeviceId = "USB\\VID_" + device.VendorId.ToString("X4", CultureInfo.InvariantCulture) + "&PID_"
                    + device.ProductId.ToString("X4", CultureInfo.InvariantCulture) + "\\" + com.ToUpperInvariant();
            }
            yield return device;
        }
    }

    /// <summary>
    /// Splits DNVLF_COM_PORTS into (COM name, path, optional vendor:product). A COM name or a device that an
    /// earlier entry already names is left out, as Windows gives one device one name, with a compat log line.
    /// </summary>
    private static IEnumerable<(string Com, string Path, string UsbId)> ParseExtraPorts()
    {
        string value = Environment.GetEnvironmentVariable(ExtraPortsVariable);
        if (string.IsNullOrEmpty(value))
        {
            yield break;
        }
        HashSet<string> names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        HashSet<string> devices = new HashSet<string>(StringComparer.Ordinal);
        foreach (string entry in value.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            int equals = entry.IndexOf('=');
            if (equals <= 0 || !IsComName(entry.Substring(0, equals)))
            {
                continue;
            }
            string com = entry.Substring(0, equals);
            string target = entry.Substring(equals + 1);
            int comma = target.IndexOf(',');
            string path = comma < 0 ? target : target.Substring(0, comma);
            if (!names.Add(com) || !devices.Add(Resolve(path) ?? path))
            {
                if (DuplicateEntries.TryAdd(entry, true))
                {
                    Diagnostics.Append(Diagnostics.CompatLogName, "COMPAT " + ExtraPortsVariable + ": " + entry
                        + " left out; an earlier entry names the same port or device");
                }
                continue;
            }
            yield return (com, path, comma < 0 ? null : target.Substring(comma + 1));
        }
    }


    /// <summary>Reads the remembered COM numbers: lines "key TAB number".</summary>
    private static Dictionary<string, int> ReadNumbers()
    {
        Dictionary<string, int> numbers = new Dictionary<string, int>(StringComparer.Ordinal);
        try
        {
            string path = NumberFilePath();
            if (!File.Exists(path))
            {
                return numbers;
            }
            foreach (string line in File.ReadAllLines(path))
            {
                int tab = line.LastIndexOf('\t');
                if (tab > 0 && int.TryParse(line.AsSpan(tab + 1), NumberStyles.None, CultureInfo.InvariantCulture, out int number))
                {
                    numbers[line.Substring(0, tab)] = number;
                }
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
        return numbers;
    }

    /// <summary>Writes the remembered COM numbers; a failure only means numbers are not remembered.</summary>
    private static void WriteNumbers(Dictionary<string, int> numbers)
    {
        try
        {
            string path = NumberFilePath();
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            string temporary = path + ".tmp";
            File.WriteAllLines(temporary, numbers.OrderBy(pair => pair.Value).Select(pair => pair.Key + "\t" + pair.Value.ToString(CultureInfo.InvariantCulture)));
            File.Move(temporary, path, true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    /// <summary>Path of the COM number file.</summary>
    private static string NumberFilePath()
    {
        return Path.Combine(Environment.GetEnvironmentVariable("HOME") ?? "/tmp", ComNumberFile);
    }

    /// <summary>Reads a sysfs attribute, trimmed; null when it is missing or unreadable.</summary>
    private static string ReadAttribute(string path)
    {
        try
        {
            return File.Exists(path) ? File.ReadAllText(path).Trim() : null;
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Full target path of a symbolic link; null when it does not resolve.</summary>
    private static string Resolve(string link)
    {
        try
        {
            FileSystemInfo target = new FileInfo(link).ResolveLinkTarget(true) ?? (Directory.Exists(link) ? new DirectoryInfo(link) : null);
            return target == null ? null : Path.GetFullPath(target.FullName);
        }
        catch (IOException)
        {
            return null;
        }
    }

    /// <summary>File name of a link's target; null when it does not resolve.</summary>
    private static string LinkName(string link)
    {
        string target = Resolve(link);
        return target == null ? null : Path.GetFileName(target);
    }

    /// <summary>Parses a 4-digit hex id; 0 when it is missing.</summary>
    private static ushort ParseHex(string text)
    {
        return ushort.TryParse(text, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out ushort value) ? value : (ushort)0;
    }
}
