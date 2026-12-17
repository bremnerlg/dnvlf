using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;
using Tmds.DBus.Protocol;

namespace Dnvlf.Bluetooth;

/// <summary>A Bluetooth adapter as BlueZ describes it (org.bluez.Adapter1).</summary>
internal sealed class BluezAdapter
{
    public string Path;
    public string Address;
    public string Name;
    public bool Powered;
    public bool Discoverable;
    public uint Class;
}

/// <summary>A remote device as BlueZ describes it (org.bluez.Device1).</summary>
internal sealed class BluezDevice
{
    public string Path;
    public string Address;
    public string Name;
    public bool Paired;
    public bool Trusted;
    public bool Connected;
    public short? Rssi;
    public uint Class;
    public string[] Uuids = Array.Empty<string>();
}

/// <summary>
/// The BlueZ calls a Windows Bluetooth stack's users need, over the D-Bus system bus, synchronously as the
/// Windows API is: adapters and devices from the object manager, discovery, pairing with a PIN through an
/// agent (org.bluez.Agent1) this process exports, removal, and RFCOMM connections to a service UUID through a
/// client profile (org.bluez.Profile1): BlueZ looks the channel up with SDP, connects, and passes the
/// connected socket to the profile's NewConnection.
/// </summary>
internal static class Bluez
{
    /// <summary>Bus name of BlueZ.</summary>
    private const string Service = "org.bluez";

    /// <summary>Path of the pairing agent this process exports.</summary>
    private const string AgentPath = "/org/dnvlf/bluetooth/agent";

    /// <summary>Prefix of the paths of the client profiles this process exports, one per service UUID.</summary>
    private const string ProfilePathPrefix = "/org/dnvlf/bluetooth/profile_";

    /// <summary>Capability the agent announces: it can show and enter PINs and passkeys.</summary>
    private const string AgentCapability = "KeyboardDisplay";

    /// <summary>BlueZ error of a call the agent refuses.</summary>
    private const string RejectedError = "org.bluez.Error.Rejected";

    /// <summary>How long a connection waits for BlueZ to pass the socket.</summary>
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(30);

    /// <summary>Guards the connection and the registrations.</summary>
    private static readonly object Gate = new object();

    /// <summary>PINs to give BlueZ when it asks for a device, by device path; "*" for any device.</summary>
    private static readonly Dictionary<string, string> Pins = new Dictionary<string, string>(StringComparer.Ordinal);

    /// <summary>Connections waiting for their socket, by profile path and device path.</summary>
    private static readonly Dictionary<string, TaskCompletionSource<SafeFileHandle>> PendingConnections =
        new Dictionary<string, TaskCompletionSource<SafeFileHandle>>(StringComparer.Ordinal);

    /// <summary>Service UUIDs with a registered profile.</summary>
    private static readonly HashSet<string> Profiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

    /// <summary>The system bus connection; null until first used.</summary>
    private static DBusConnection connection;

    /// <summary>Whether the agent is registered with BlueZ.</summary>
    private static bool agentRegistered;

    /// <summary>Returns the system bus connection, connecting on first use.</summary>
    /// <exception cref="Exception">The system bus cannot be reached.</exception>
    private static DBusConnection Connection()
    {
        lock (Gate)
        {
            if (connection != null)
            {
                return connection;
            }
            DBusConnection created = new DBusConnection(DBusAddress.System);
            Wait(created.ConnectAsync().AsTask());
            created.AddMethodHandler(new AgentHandler());
            connection = created;
            return connection;
        }
    }

    /// <summary>The first adapter (lowest path, hci0 before hci1); null when there is none.</summary>
    public static BluezAdapter FindAdapter()
    {
        return Adapters().FirstOrDefault();
    }

    /// <summary>All adapters, by path.</summary>
    public static List<BluezAdapter> Adapters()
    {
        List<BluezAdapter> adapters = new List<BluezAdapter>();
        foreach (KeyValuePair<string, Dictionary<string, Dictionary<string, VariantValue>>> item in ManagedObjects().OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            if (!item.Value.TryGetValue("org.bluez.Adapter1", out Dictionary<string, VariantValue> properties))
            {
                continue;
            }
            adapters.Add(new BluezAdapter
            {
                Path = item.Key,
                Address = GetString(properties, "Address"),
                Name = GetString(properties, "Alias") ?? GetString(properties, "Name"),
                Powered = GetBool(properties, "Powered"),
                Discoverable = GetBool(properties, "Discoverable"),
                Class = GetUInt32(properties, "Class"),
            });
        }
        return adapters;
    }

    /// <summary>Devices BlueZ knows below an adapter.</summary>
    /// <param name="adapterPath">The adapter.</param>
    public static List<BluezDevice> Devices(string adapterPath)
    {
        List<BluezDevice> devices = new List<BluezDevice>();
        foreach (KeyValuePair<string, Dictionary<string, Dictionary<string, VariantValue>>> item in ManagedObjects())
        {
            if (item.Key.StartsWith(adapterPath + "/", StringComparison.Ordinal)
                && item.Value.TryGetValue("org.bluez.Device1", out Dictionary<string, VariantValue> properties))
            {
                devices.Add(ToDevice(item.Key, properties));
            }
        }
        return devices;
    }

    /// <summary>Inquiry length of the Microsoft stack: 8 units of 1.28 s.</summary>
    public static readonly TimeSpan DefaultInquiryLength = TimeSpan.FromSeconds(10.24);

    /// <summary>A device by its address ("AA:BB:CC:DD:EE:FF"); null when BlueZ does not know it.</summary>
    public static BluezDevice FindDevice(string adapterPath, string address)
    {
        return Devices(adapterPath).FirstOrDefault(device => string.Equals(device.Address, address, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>A device of the first adapter by its address; null when there is no adapter or BlueZ does not know it.</summary>
    public static BluezDevice FindDevice(string address)
    {
        string adapterPath = FindAdapter()?.Path;
        return adapterPath == null ? null : FindDevice(adapterPath, address);
    }

    /// <summary>A device by its address, looked for with an inquiry of the given length when BlueZ does not know it.</summary>
    public static BluezDevice FindOrDiscover(string adapterPath, string address, TimeSpan length)
    {
        return FindDevice(adapterPath, address)
            ?? Discover(adapterPath, length, address).FirstOrDefault(device => string.Equals(device.Address, address, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Runs a BR/EDR inquiry for a time, as a Windows inquiry blocks for its length, and returns the devices
    /// that answered (those with a signal strength), read before discovery stops. Each inquiry is a D-Bus
    /// client of its own: BlueZ keeps discovery running while any client asks for it, so inquiries that
    /// overlap in this process do not end each other's.
    /// </summary>
    /// <param name="adapterPath">The adapter.</param>
    /// <param name="length">Length of the inquiry.</param>
    /// <param name="stopWhenFound">Address that ends the inquiry early once seen; null to run the full length.</param>
    public static List<BluezDevice> Discover(string adapterPath, TimeSpan length, string stopWhenFound)
    {
        using DBusConnection bus = new DBusConnection(DBusAddress.System);
        Wait(bus.ConnectAsync().AsTask());
        try
        {
            CallSetDiscoveryFilter(bus, adapterPath);
        }
        catch (DBusErrorReplyException)
        {
        }
        CallVoid(bus, adapterPath, "org.bluez.Adapter1", "StartDiscovery");
        List<BluezDevice> found;
        try
        {
            DateTime end = DateTime.UtcNow + length;
            do
            {
                Thread.Sleep(TimeSpan.FromMilliseconds(Math.Min(500, Math.Max(0, (end - DateTime.UtcNow).TotalMilliseconds))));
                found = Devices(adapterPath).Where(device => device.Rssi.HasValue).ToList();
            }
            while (DateTime.UtcNow < end && (stopWhenFound == null
                || !found.Any(device => string.Equals(device.Address, stopWhenFound, StringComparison.OrdinalIgnoreCase))));
        }
        finally
        {
            try
            {
                CallVoid(bus, adapterPath, "org.bluez.Adapter1", "StopDiscovery");
            }
            catch (DBusErrorReplyException)
            {
            }
        }
        return found;
    }

    /// <summary>Pairs with a device, answering PIN and passkey requests with a PIN, and trusts it.</summary>
    /// <param name="devicePath">The device.</param>
    /// <param name="pin">The PIN; null lets BlueZ pair without one (Secure Simple Pairing).</param>
    /// <returns>Whether the device is paired afterwards.</returns>
    public static bool Pair(string devicePath, string pin)
    {
        DBusConnection bus = Connection();
        EnsureAgent(bus);
        lock (Gate)
        {
            if (pin != null)
            {
                Pins[devicePath] = pin;
            }
        }
        try
        {
            CallVoid(bus, devicePath, "org.bluez.Device1", "Pair");
        }
        catch (DBusErrorReplyException e) when (e.ErrorName == "org.bluez.Error.AlreadyExists")
        {
        }
        catch (DBusErrorReplyException e)
        {
            Run.Hook.Diagnostics.Append(Run.Hook.Diagnostics.CompatLogName, "COMPAT Bluetooth pairing " + devicePath + " failed: " + e.ErrorName + " " + e.Message);
            return false;
        }
        SetProperty(bus, devicePath, "org.bluez.Device1", "Trusted", VariantValue.Bool(true));
        return true;
    }

    /// <summary>Remembers a PIN for a device's next pairing.</summary>
    /// <param name="devicePath">The device; null for any device.</param>
    /// <param name="pin">The PIN; null forgets it.</param>
    public static void SetPin(string devicePath, string pin)
    {
        lock (Gate)
        {
            string key = devicePath ?? "*";
            if (pin == null)
            {
                Pins.Remove(key);
            }
            else
            {
                Pins[key] = pin;
            }
        }
    }

    /// <summary>Removes a device (forgets its pairing).</summary>
    /// <returns>Whether BlueZ removed it.</returns>
    public static bool Remove(string adapterPath, string devicePath)
    {
        try
        {
            DBusConnection bus = Connection();
            using MessageWriter writer = bus.GetMessageWriter();
            writer.WriteMethodCallHeader(Service, adapterPath, "org.bluez.Adapter1", "RemoveDevice", "o", MessageFlags.None);
            writer.WriteObjectPath(devicePath);
            Wait(bus.CallMethodAsync(writer.CreateMessage()));
            return true;
        }
        catch (DBusErrorReplyException)
        {
            return false;
        }
    }

    /// <summary>Removes a device by its 48-bit address (BLUETOOTH_ADDRESS), as BluetoothRemoveDevice does.</summary>
    /// <returns>Whether BlueZ knew the device and removed it.</returns>
    public static bool RemoveByAddress(ulong address)
    {
        BluezAdapter adapter = FindAdapter();
        if (adapter == null)
        {
            return false;
        }
        BluezDevice device = FindDevice(adapter.Path, AddressText(address));
        return device != null && Remove(adapter.Path, device.Path);
    }

    /// <summary>"AA:BB:CC:DD:EE:FF" of a 48-bit address, most significant byte first.</summary>
    public static string AddressText(ulong address)
    {
        byte[] bytes = new byte[6];
        for (int index = 0; index < bytes.Length; index++)
        {
            bytes[index] = (byte)(address >> (8 * (bytes.Length - 1 - index)));
        }
        return string.Join(":", bytes.Select(b => b.ToString("X2", System.Globalization.CultureInfo.InvariantCulture)));
    }

    /// <summary>Sets an adapter's Powered and Discoverable.</summary>
    public static void SetAdapterMode(string adapterPath, bool powered, bool discoverable)
    {
        DBusConnection bus = Connection();
        SetProperty(bus, adapterPath, "org.bluez.Adapter1", "Powered", VariantValue.Bool(powered));
        if (powered)
        {
            SetProperty(bus, adapterPath, "org.bluez.Adapter1", "Discoverable", VariantValue.Bool(discoverable));
        }
    }

    /// <summary>Sets an adapter's name (its alias).</summary>
    public static void SetAdapterName(string adapterPath, string name)
    {
        SetProperty(Connection(), adapterPath, "org.bluez.Adapter1", "Alias", VariantValue.String(name ?? ""));
    }

    /// <summary>
    /// Connects to a service of a device and returns the connected socket's file descriptor: registers a
    /// client profile for the service UUID once, asks BlueZ to connect it, and takes the socket BlueZ passes.
    /// </summary>
    /// <param name="devicePath">The device.</param>
    /// <param name="serviceUuid">The service UUID, such as the Serial Port Profile's.</param>
    /// <returns>The socket's file descriptor, owned by the caller.</returns>
    /// <exception cref="SocketException">The connection failed, with the Windows error code of the failure.</exception>
    public static SafeFileHandle Connect(string devicePath, string serviceUuid)
    {
        DBusConnection bus = Connection();
        EnsureAgent(bus);
        string profilePath = EnsureProfile(bus, serviceUuid);
        string key = profilePath + " " + devicePath;
        TaskCompletionSource<SafeFileHandle> pending = new TaskCompletionSource<SafeFileHandle>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (Gate)
        {
            PendingConnections[key] = pending;
        }
        try
        {
            using (MessageWriter writer = bus.GetMessageWriter())
            {
                writer.WriteMethodCallHeader(Service, devicePath, "org.bluez.Device1", "ConnectProfile", "s", MessageFlags.None);
                writer.WriteString(serviceUuid);
                Wait(bus.CallMethodAsync(writer.CreateMessage()));
            }
            if (!pending.Task.Wait(ConnectTimeout))
            {
                throw new SocketException((int)SocketError.TimedOut);
            }
            return pending.Task.Result;
        }
        catch (DBusErrorReplyException e)
        {
            Run.Hook.Diagnostics.Append(Run.Hook.Diagnostics.CompatLogName, "COMPAT Bluetooth connect " + devicePath + " " + serviceUuid + " failed: " + e.ErrorName + " " + e.Message);
            throw new SocketException((int)ConnectError(e.ErrorName, e.Message));
        }
        finally
        {
            lock (Gate)
            {
                PendingConnections.Remove(key);
            }
        }
    }

    /// <summary>Windows socket error of a BlueZ connect error.</summary>
    private static SocketError ConnectError(string errorName, string message)
    {
        if (errorName.EndsWith(".NotReady", StringComparison.Ordinal))
        {
            return SocketError.NetworkDown;
        }
        if (errorName.EndsWith(".NotAvailable", StringComparison.Ordinal) || errorName.EndsWith(".ProfileUnavailable", StringComparison.Ordinal)
            || (message ?? "").Contains("not available", StringComparison.OrdinalIgnoreCase))
        {
            return SocketError.AddressNotAvailable;
        }
        if (errorName.EndsWith(".AuthenticationFailed", StringComparison.Ordinal) || errorName.EndsWith(".AuthenticationRejected", StringComparison.Ordinal))
        {
            return SocketError.AccessDenied;
        }
        return SocketError.TimedOut;
    }

    /// <summary>Registers the agent with BlueZ once it succeeds; a failed registration is tried again on the next call.</summary>
    private static void EnsureAgent(DBusConnection bus)
    {
        lock (Gate)
        {
            if (agentRegistered)
            {
                return;
            }
        }
        try
        {
            using MessageWriter writer = bus.GetMessageWriter();
            writer.WriteMethodCallHeader(Service, "/org/bluez", "org.bluez.AgentManager1", "RegisterAgent", "os", MessageFlags.None);
            writer.WriteObjectPath(AgentPath);
            writer.WriteString(AgentCapability);
            Wait(bus.CallMethodAsync(writer.CreateMessage()));
        }
        catch (DBusErrorReplyException e) when (e.ErrorName == "org.bluez.Error.AlreadyExists")
        {
        }
        lock (Gate)
        {
            agentRegistered = true;
        }
    }

    /// <summary>Registers a client profile for a service UUID once and returns its path.</summary>
    private static string EnsureProfile(DBusConnection bus, string serviceUuid)
    {
        string uuid = serviceUuid.ToLowerInvariant();
        string path = ProfilePathPrefix + uuid.Replace('-', '_');
        lock (Gate)
        {
            if (!Profiles.Add(uuid))
            {
                return path;
            }
        }
        bus.AddMethodHandler(new ProfileHandler(path));
        try
        {
            using MessageWriter writer = bus.GetMessageWriter();
            writer.WriteMethodCallHeader(Service, "/org/bluez", "org.bluez.ProfileManager1", "RegisterProfile", "osa{sv}", MessageFlags.None);
            writer.WriteObjectPath(path);
            writer.WriteString(uuid);
            ArrayStart options = writer.WriteDictionaryStart();
            writer.WriteDictionaryEntryStart();
            writer.WriteString("Role");
            writer.WriteVariantString("client");
            writer.WriteDictionaryEntryStart();
            writer.WriteString("AutoConnect");
            writer.WriteVariantBool(false);
            writer.WriteDictionaryEnd(options);
            Wait(bus.CallMethodAsync(writer.CreateMessage()));
        }
        catch (DBusErrorReplyException e) when (e.ErrorName == "org.bluez.Error.AlreadyExists")
        {
        }
        return path;
    }

    /// <summary>Reads every BlueZ object with its interfaces and properties.</summary>
    private static Dictionary<string, Dictionary<string, Dictionary<string, VariantValue>>> ManagedObjects()
    {
        DBusConnection bus = Connection();
        using MessageWriter writer = bus.GetMessageWriter();
        writer.WriteMethodCallHeader(Service, "/", "org.freedesktop.DBus.ObjectManager", "GetManagedObjects", null, MessageFlags.None);
        return Wait(bus.CallMethodAsync(writer.CreateMessage(), (Message message, object state) => ReadManagedObjects(message), null));
    }

    /// <summary>Reads the a{oa{sa{sv}}} reply of GetManagedObjects.</summary>
    private static Dictionary<string, Dictionary<string, Dictionary<string, VariantValue>>> ReadManagedObjects(Message message)
    {
        Dictionary<string, Dictionary<string, Dictionary<string, VariantValue>>> objects =
            new Dictionary<string, Dictionary<string, Dictionary<string, VariantValue>>>(StringComparer.Ordinal);
        Reader reader = message.GetBodyReader();
        ArrayEnd objectsEnd = reader.ReadDictionaryStart();
        while (reader.HasNext(objectsEnd))
        {
            string path = reader.ReadObjectPathAsString();
            Dictionary<string, Dictionary<string, VariantValue>> interfaces = new Dictionary<string, Dictionary<string, VariantValue>>(StringComparer.Ordinal);
            ArrayEnd interfacesEnd = reader.ReadDictionaryStart();
            while (reader.HasNext(interfacesEnd))
            {
                string name = reader.ReadString();
                interfaces[name] = reader.ReadDictionaryOfStringToVariantValue();
            }
            objects[path] = interfaces;
        }
        return objects;
    }

    /// <summary>Builds a device from its properties.</summary>
    private static BluezDevice ToDevice(string path, Dictionary<string, VariantValue> properties)
    {
        return new BluezDevice
        {
            Path = path,
            Address = GetString(properties, "Address"),
            Name = GetString(properties, "Alias") ?? GetString(properties, "Name"),
            Paired = GetBool(properties, "Paired"),
            Trusted = GetBool(properties, "Trusted"),
            Connected = GetBool(properties, "Connected"),
            Rssi = properties.TryGetValue("RSSI", out VariantValue rssi) && rssi.Type == VariantValueType.Int16 ? rssi.GetInt16() : null,
            Class = GetUInt32(properties, "Class"),
            Uuids = properties.TryGetValue("UUIDs", out VariantValue uuids) && uuids.Type == VariantValueType.Array ? uuids.GetArray<string>() : Array.Empty<string>(),
        };
    }

    /// <summary>A string property; null when missing.</summary>
    private static string GetString(Dictionary<string, VariantValue> properties, string name)
    {
        return properties.TryGetValue(name, out VariantValue value) && value.Type == VariantValueType.String ? value.GetString() : null;
    }

    /// <summary>A boolean property; false when missing.</summary>
    private static bool GetBool(Dictionary<string, VariantValue> properties, string name)
    {
        return properties.TryGetValue(name, out VariantValue value) && value.Type == VariantValueType.Bool && value.GetBool();
    }

    /// <summary>A uint32 property; 0 when missing.</summary>
    private static uint GetUInt32(Dictionary<string, VariantValue> properties, string name)
    {
        return properties.TryGetValue(name, out VariantValue value) && value.Type == VariantValueType.UInt32 ? value.GetUInt32() : 0;
    }

    /// <summary>Sets a property through org.freedesktop.DBus.Properties.</summary>
    private static void SetProperty(DBusConnection bus, string path, string interfaceName, string name, VariantValue value)
    {
        using MessageWriter writer = bus.GetMessageWriter();
        writer.WriteMethodCallHeader(Service, path, "org.freedesktop.DBus.Properties", "Set", "ssv", MessageFlags.None);
        writer.WriteString(interfaceName);
        writer.WriteString(name);
        writer.WriteVariant(value);
        Wait(bus.CallMethodAsync(writer.CreateMessage()));
    }

    /// <summary>Asks the adapter to report only BR/EDR (classic) devices, the ones serial profiles run on.</summary>
    private static void CallSetDiscoveryFilter(DBusConnection bus, string adapterPath)
    {
        using MessageWriter writer = bus.GetMessageWriter();
        writer.WriteMethodCallHeader(Service, adapterPath, "org.bluez.Adapter1", "SetDiscoveryFilter", "a{sv}", MessageFlags.None);
        ArrayStart filter = writer.WriteDictionaryStart();
        writer.WriteDictionaryEntryStart();
        writer.WriteString("Transport");
        writer.WriteVariantString("bredr");
        writer.WriteDictionaryEnd(filter);
        Wait(bus.CallMethodAsync(writer.CreateMessage()));
    }

    /// <summary>Calls a method without arguments or result.</summary>
    private static void CallVoid(DBusConnection bus, string path, string interfaceName, string member)
    {
        using MessageWriter writer = bus.GetMessageWriter();
        writer.WriteMethodCallHeader(Service, path, interfaceName, member, null, MessageFlags.None);
        Wait(bus.CallMethodAsync(writer.CreateMessage()));
    }

    /// <summary>Waits for a task without the caller's synchronization context, unwrapping its exception.</summary>
    private static void Wait(Task task)
    {
        task.ConfigureAwait(false).GetAwaiter().GetResult();
    }

    /// <summary>Waits for a task's result without the caller's synchronization context.</summary>
    private static T Wait<T>(Task<T> task)
    {
        return task.ConfigureAwait(false).GetAwaiter().GetResult();
    }

    /// <summary>The PIN for a device: its own, else the one for any device; null when there is none.</summary>
    private static string PinFor(string devicePath)
    {
        lock (Gate)
        {
            return Pins.TryGetValue(devicePath, out string pin) || Pins.TryGetValue("*", out pin) ? pin : null;
        }
    }

    /// <summary>
    /// org.bluez.Agent1: answers PIN and passkey requests with the PIN given to the pairing, confirms
    /// passkeys and authorizes services, as Windows does for a pairing an app starts with a PIN.
    /// </summary>
    private sealed class AgentHandler : IPathMethodHandler
    {
        public string Path => AgentPath;

        public bool HandlesChildPaths => false;

        public ValueTask HandleMethodAsync(MethodContext context)
        {
            Message request = context.Request;
            if (request.InterfaceAsString != "org.bluez.Agent1")
            {
                context.ReplyUnknownMethodError();
                return default;
            }
            string member = request.MemberAsString;
            string device = member == "Release" || member == "Cancel" ? null : request.GetBodyReader().ReadObjectPathAsString();
            switch (member)
            {
                case "RequestPinCode":
                {
                    string pin = PinFor(device);
                    if (pin == null)
                    {
                        context.ReplyError(RejectedError, "no PIN for this device");
                        return default;
                    }
                    using MessageWriter writer = context.CreateReplyWriter("s");
                    writer.WriteString(pin);
                    context.Reply(writer.CreateMessage());
                    return default;
                }
                case "RequestPasskey":
                {
                    if (!uint.TryParse(PinFor(device), out uint passkey))
                    {
                        context.ReplyError(RejectedError, "no numeric PIN for this device");
                        return default;
                    }
                    using MessageWriter writer = context.CreateReplyWriter("u");
                    writer.WriteUInt32(passkey);
                    context.Reply(writer.CreateMessage());
                    return default;
                }
                default:
                {
                    using MessageWriter writer = context.CreateReplyWriter(null);
                    context.Reply(writer.CreateMessage());
                    return default;
                }
            }
        }
    }

    /// <summary>org.bluez.Profile1 of one service UUID: takes the socket of each new connection.</summary>
    private sealed class ProfileHandler : IPathMethodHandler
    {
        public ProfileHandler(string path)
        {
            Path = path;
        }

        public string Path { get; }

        public bool HandlesChildPaths => false;

        public ValueTask HandleMethodAsync(MethodContext context)
        {
            Message request = context.Request;
            if (request.InterfaceAsString == "org.bluez.Profile1" && request.MemberAsString == "NewConnection")
            {
                Reader reader = request.GetBodyReader();
                string device = reader.ReadObjectPathAsString();
                SafeFileHandle socket = reader.ReadHandle<SafeFileHandle>();
                TaskCompletionSource<SafeFileHandle> pending;
                lock (Gate)
                {
                    PendingConnections.TryGetValue(Path + " " + device, out pending);
                }
                if (pending == null || !pending.TrySetResult(socket))
                {
                    socket.Dispose();
                }
            }
            if (request.InterfaceAsString != "org.bluez.Profile1")
            {
                context.ReplyUnknownMethodError();
                return default;
            }
            using MessageWriter writer = context.CreateReplyWriter(null);
            context.Reply(writer.CreateMessage());
            return default;
        }
    }
}

/// <summary>Turns a connected socket's file descriptor into a .NET <see cref="Socket"/>.</summary>
internal static class BluetoothSockets
{
    /// <summary>Address family of Unix domain sockets.</summary>
    private const int UnixFamily = 1;

    /// <summary>Stream socket type.</summary>
    private const int StreamType = 1;

    /// <summary>Size of the relay buffer.</summary>
    private const int RelayBufferSize = 4096;

    [DllImport("libc", SetLastError = true)]
    private static extern int socketpair(int domain, int type, int protocol, int[] sv);

    [DllImport("libc", SetLastError = true)]
    private static extern nint read(int fd, byte[] buffer, nint count);

    [DllImport("libc", SetLastError = true)]
    private static extern nint write(int fd, ref byte buffer, nint count);

    [DllImport("libc", SetLastError = true)]
    private static extern int close(int fd);

    [DllImport("libc", SetLastError = true)]
    private static extern int shutdown(int fd, int how);

    /// <summary>
    /// A <see cref="Socket"/> over a connected stream socket. .NET wraps the descriptor itself when it
    /// accepts its address family; for RFCOMM it may not, and the bytes are relayed through a Unix socket
    /// pair instead, so callers still get a NetworkStream.
    /// </summary>
    /// <param name="handle">The descriptor; ownership passes to the result.</param>
    public static Socket FromHandle(SafeFileHandle handle)
    {
        int fd = (int)handle.DangerousGetHandle();
        SafeSocketHandle wrapped = new SafeSocketHandle(fd, true);
        try
        {
            Socket direct = new Socket(wrapped);
            handle.SetHandleAsInvalid();
            return direct;
        }
        catch (Exception e) when (e is SocketException || e is NotSupportedException || e is ArgumentException)
        {
            // The relay below owns the descriptor now; the rejected wrapper must not close it when finalized.
            wrapped.SetHandleAsInvalid();
        }
        int[] pair = new int[2];
        if (socketpair(UnixFamily, StreamType, 0, pair) != 0)
        {
            throw new SocketException(Marshal.GetLastPInvokeError());
        }
        handle.SetHandleAsInvalid();
        int[] finished = new int[1];
        StartPump(fd, pair[1], finished);
        StartPump(pair[1], fd, finished);
        return new Socket(new SafeSocketHandle(pair[0], true));
    }

    /// <summary>
    /// Copies bytes from one descriptor to another on a background thread until either end closes; the
    /// second of the two pumps to finish closes both descriptors.
    /// </summary>
    private static void StartPump(int from, int to, int[] finished)
    {
        Thread thread = new Thread(Pump) { IsBackground = true, Name = "dnvlf Bluetooth relay" };
        thread.Start((from, to, finished));
    }

    /// <summary>The relay loop; the side that sees the end shuts both down.</summary>
    private static void Pump(object state)
    {
        (int from, int to, int[] finished) = ((int, int, int[]))state;
        PumpUntilEnd(from, to);
        shutdown(to, 2);
        shutdown(from, 2);
        if (Interlocked.Increment(ref finished[0]) == 2)
        {
            close(from);
            close(to);
        }
    }

    /// <summary>Copies until a read or a write ends.</summary>
    private static void PumpUntilEnd(int from, int to)
    {
        byte[] buffer = new byte[RelayBufferSize];
        while (true)
        {
            nint count = read(from, buffer, buffer.Length);
            if (count <= 0)
            {
                break;
            }
            nint offset = 0;
            while (offset < count)
            {
                nint written = write(to, ref buffer[offset], count - offset);
                if (written <= 0)
                {
                    return;
                }
                offset += written;
            }
        }
    }
}
