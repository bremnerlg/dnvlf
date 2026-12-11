using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Sockets;
using System.Threading.Tasks;
using InTheHand.Net;
using InTheHand.Net.Bluetooth;
using InTheHand.Net.Bluetooth.Factory;
using InTheHand.Net.Sockets;

namespace Dnvlf.Bluetooth;

/// <summary>
/// A 32feet.NET (InTheHand.Net.Personal 3.5) Bluetooth stack on BlueZ, used in place of the Windows stacks
/// 32feet knows (Microsoft, Widcomm, BlueSoleil), which need Windows DLLs. Creating it throws
/// <see cref="PlatformNotSupportedException"/> when there is no system bus or no adapter, which 32feet treats
/// like a Windows PC without a Bluetooth radio.
/// </summary>
internal sealed class BluezFactory : BluetoothFactory
{
    /// <summary>Connects to BlueZ and checks that there is an adapter.</summary>
    /// <exception cref="PlatformNotSupportedException">No system bus, no BlueZ, or no adapter.</exception>
    public BluezFactory()
    {
        BluezAdapter adapter;
        try
        {
            adapter = Bluez.FindAdapter();
        }
        catch (Exception e)
        {
            throw new PlatformNotSupportedException("BlueZ is not reachable on the D-Bus system bus: " + e.Message, e);
        }
        if (adapter == null)
        {
            throw new PlatformNotSupportedException("BlueZ has no Bluetooth adapter.");
        }
    }

    protected override IBluetoothClient GetBluetoothClient()
    {
        return new BluezClient(null);
    }

    protected override IBluetoothClient GetBluetoothClient(Socket acceptedSocket)
    {
        return new BluezClient(acceptedSocket);
    }

    protected override IBluetoothClient GetBluetoothClientForListener(CommonRfcommStream acceptedStrm)
    {
        throw new NotSupportedException("Bluetooth listeners are not supported on BlueZ by dnvlf.");
    }

    protected override IBluetoothClient GetBluetoothClient(BluetoothEndPoint localEP)
    {
        return new BluezClient(null);
    }

    protected override IBluetoothDeviceInfo GetBluetoothDeviceInfo(BluetoothAddress address)
    {
        BluezDeviceInfo info = new BluezDeviceInfo(address);
        info.Refresh();
        return info;
    }

    protected override IBluetoothListener GetBluetoothListener()
    {
        throw new NotSupportedException("Bluetooth listeners are not supported on BlueZ by dnvlf.");
    }

    protected override IBluetoothRadio GetPrimaryRadio()
    {
        BluezAdapter adapter = Bluez.FindAdapter();
        return adapter == null ? null : new BluezRadio(adapter.Path);
    }

    protected override IBluetoothRadio[] GetAllRadios()
    {
        return Bluez.Adapters().Select(adapter => (IBluetoothRadio)new BluezRadio(adapter.Path)).ToArray();
    }

    protected override IBluetoothSecurity GetBluetoothSecurity()
    {
        return new BluezSecurity();
    }

    protected override void Dispose(bool disposing)
    {
    }

    /// <summary>Path of the adapter in use; throws as a missing radio does on Windows.</summary>
    public static string AdapterPath()
    {
        return Bluez.FindAdapter()?.Path ?? throw new PlatformNotSupportedException("No Bluetooth adapter.");
    }

    /// <summary>"AA:BB:CC:DD:EE:FF" of a 32feet address.</summary>
    public static string Text(BluetoothAddress address)
    {
        return address.ToString("C");
    }
}

/// <summary>A device as 32feet describes it, read from BlueZ.</summary>
internal sealed class BluezDeviceInfo : IBluetoothDeviceInfo
{
    /// <summary>Address of the device.</summary>
    private readonly BluetoothAddress address;

    /// <summary>What BlueZ last said about the device; null when BlueZ does not know it.</summary>
    private BluezDevice device;

    /// <summary>Name set by the app or by a merge; null to use BlueZ's.</summary>
    private string nameOverride;

    /// <summary>When the device was last seen by an inquiry.</summary>
    private DateTime lastSeen;

    public BluezDeviceInfo(BluetoothAddress address)
    {
        this.address = address;
    }

    public BluezDeviceInfo(BluezDevice device)
    {
        address = BluetoothAddress.Parse(device.Address);
        this.device = device;
        lastSeen = device.Rssi.HasValue ? DateTime.UtcNow : DateTime.MinValue;
    }

    public bool Authenticated => device?.Paired ?? false;

    public ClassOfDevice ClassOfDevice => new ClassOfDevice(device?.Class ?? 0);

    public bool Connected => device?.Connected ?? false;

    public BluetoothAddress DeviceAddress => address;

    public string DeviceName
    {
        get => nameOverride ?? device?.Name ?? BluezFactory.Text(address);
        set => nameOverride = value;
    }

    public Guid[] InstalledServices => (device?.Uuids ?? Array.Empty<string>()).Select(uuid => Guid.TryParse(uuid, out Guid guid) ? guid : Guid.Empty)
        .Where(guid => guid != Guid.Empty).ToArray();

    public DateTime LastSeen => lastSeen;

    public DateTime LastUsed => DateTime.MinValue;

    public bool Remembered => device != null && (device.Paired || device.Trusted);

    public int Rssi => device?.Rssi ?? int.MinValue;

    public void Merge(IBluetoothDeviceInfo other)
    {
        if (other is BluezDeviceInfo bluez && bluez.device != null)
        {
            device = bluez.device;
            lastSeen = bluez.lastSeen > lastSeen ? bluez.lastSeen : lastSeen;
        }
    }

    public void SetDiscoveryTime(DateTime dt)
    {
        lastSeen = dt;
    }

    public byte[][] GetServiceRecordsUnparsed(Guid service)
    {
        return Array.Empty<byte[]>();
    }

    public ServiceRecord[] GetServiceRecords(Guid service)
    {
        return Array.Empty<ServiceRecord>();
    }

    public IAsyncResult BeginGetServiceRecords(Guid service, AsyncCallback callback, object state)
    {
        return BluezAsync.Start(() => GetServiceRecords(service), callback, state);
    }

    public ServiceRecord[] EndGetServiceRecords(IAsyncResult asyncResult)
    {
        return BluezAsync.End<ServiceRecord[]>(asyncResult);
    }

    public void Refresh()
    {
        BluezAdapter adapter = Bluez.FindAdapter();
        device = adapter == null ? null : Bluez.FindDevice(adapter.Path, BluezFactory.Text(address));
    }

    public void SetServiceState(Guid service, bool state, bool throwOnError)
    {
    }

    public void SetServiceState(Guid service, bool state)
    {
    }

    public void ShowDialog()
    {
    }

    public void Update()
    {
    }

    public RadioVersions GetVersions()
    {
        throw new NotSupportedException("Remote radio versions are not available from BlueZ.");
    }
}

/// <summary>An RFCOMM client on BlueZ.</summary>
internal sealed class BluezClient : IBluetoothClient
{
    /// <summary>Inquiry length of the Microsoft stack: 8 units of 1.28 s.</summary>
    private static readonly TimeSpan DefaultInquiryLength = TimeSpan.FromSeconds(10.24);

    /// <summary>The General Inquiry Access Code.</summary>
    private const int GeneralInquiryAccessCode = 0x9E8B33;

    /// <summary>The connected socket; null before Connect.</summary>
    private Socket socket;

    /// <summary>Where the client is connected.</summary>
    private BluetoothEndPoint remote;

    /// <summary>PIN for the next connection's pairing, with its device (null for any).</summary>
    private (BluetoothAddress Device, string Pin)? pin;

    /// <summary>Linger option kept until there is a socket.</summary>
    private LingerOption linger = new LingerOption(false, 0);

    public BluezClient(Socket accepted)
    {
        socket = accepted;
    }

    public bool Connected => socket?.Connected ?? false;

    public Socket Client
    {
        get => socket;
        set => socket = value;
    }

    public int Available => socket?.Available ?? 0;

    public bool Authenticate { get; set; }

    public bool Encrypt { get; set; }

    public LingerOption LingerState
    {
        get => socket?.LingerState ?? linger;
        set
        {
            linger = value;
            if (socket != null)
            {
                socket.LingerState = value;
            }
        }
    }

    public TimeSpan InquiryLength { get; set; } = DefaultInquiryLength;

    public int InquiryAccessCode { get; set; } = GeneralInquiryAccessCode;

    public Guid LinkKey => Guid.Empty;

    public LinkPolicy LinkPolicy => LinkPolicy.Disabled;

    public BluetoothEndPoint RemoteEndPoint => remote;

    public string RemoteMachineName => remote == null ? null : GetRemoteMachineName(remote.Address);

    /// <summary>
    /// Connects to a service of a device. A device BlueZ has not seen yet is looked for with a short inquiry
    /// first, as Windows pages a device it has not cached. A PIN set with SetPin pairs the device first.
    /// </summary>
    public void Connect(BluetoothEndPoint remoteEP)
    {
        if (remoteEP.Service == Guid.Empty)
        {
            throw new NotSupportedException("Connecting to an RFCOMM channel number is not supported on BlueZ by dnvlf; connect to a service UUID.");
        }
        string adapterPath = AdapterPathOrNetworkDown();
        string text = BluezFactory.Text(remoteEP.Address);
        BluezDevice device = Bluez.FindDevice(adapterPath, text)
            ?? Bluez.Discover(adapterPath, InquiryLength, text).FirstOrDefault(found => string.Equals(found.Address, text, StringComparison.OrdinalIgnoreCase))
            ?? throw new SocketException((int)SocketError.TimedOut);
        if (pin.HasValue && (pin.Value.Device == null || pin.Value.Device.Equals(remoteEP.Address)) && !device.Paired)
        {
            Bluez.Pair(device.Path, pin.Value.Pin);
        }
        Socket connected = BluetoothSockets.FromHandle(Bluez.Connect(device.Path, remoteEP.Service.ToString()));
        connected.LingerState = linger;
        socket = connected;
        remote = remoteEP;
    }

    public IAsyncResult BeginConnect(BluetoothEndPoint remoteEP, AsyncCallback requestCallback, object state)
    {
        return BluezAsync.Start(() => { Connect(remoteEP); return true; }, requestCallback, state);
    }

    public void EndConnect(IAsyncResult asyncResult)
    {
        BluezAsync.End<bool>(asyncResult);
    }

    /// <summary>
    /// Lists devices as the Microsoft stack does: discoverableOnly runs an inquiry and returns the devices in
    /// range; otherwise authenticated and remembered add the paired devices without an inquiry and unknown
    /// adds the unpaired devices an inquiry finds (all three false means all three true).
    /// </summary>
    public IBluetoothDeviceInfo[] DiscoverDevices(int maxDevices, bool authenticated, bool remembered, bool unknown, bool discoverableOnly)
    {
        string adapterPath = AdapterPathOrNetworkDown();
        List<BluezDevice> devices = new List<BluezDevice>();
        if (discoverableOnly)
        {
            devices.AddRange(Bluez.Discover(adapterPath, InquiryLength, null));
        }
        else
        {
            if (!authenticated && !remembered && !unknown)
            {
                authenticated = remembered = unknown = true;
            }
            if (authenticated || remembered)
            {
                devices.AddRange(Bluez.Devices(adapterPath).Where(device => device.Paired || (remembered && device.Trusted)));
            }
            if (unknown)
            {
                devices.AddRange(Bluez.Discover(adapterPath, InquiryLength, null).Where(device => !device.Paired && !device.Trusted));
            }
        }
        return devices.GroupBy(device => device.Path).Select(group => group.First()).Take(maxDevices)
            .Select(device => (IBluetoothDeviceInfo)new BluezDeviceInfo(device)).ToArray();
    }

    public IAsyncResult BeginDiscoverDevices(int maxDevices, bool authenticated, bool remembered, bool unknown, bool discoverableOnly, AsyncCallback callback, object state)
    {
        return BluezAsync.Start(() => DiscoverDevices(maxDevices, authenticated, remembered, unknown, discoverableOnly), callback, state);
    }

    public IBluetoothDeviceInfo[] EndDiscoverDevices(IAsyncResult asyncResult)
    {
        return BluezAsync.End<IBluetoothDeviceInfo[]>(asyncResult);
    }

    public IAsyncResult BeginDiscoverDevices(int maxDevices, bool authenticated, bool remembered, bool unknown, bool discoverableOnly, AsyncCallback callback, object state,
        BluetoothClient.LiveDiscoveryCallback handler, object liveDiscoState)
    {
        return BeginDiscoverDevices(maxDevices, authenticated, remembered, unknown, discoverableOnly, callback, state);
    }

    public string GetRemoteMachineName(BluetoothAddress a)
    {
        string adapterPath = Bluez.FindAdapter()?.Path;
        BluezDevice device = adapterPath == null ? null : Bluez.FindDevice(adapterPath, BluezFactory.Text(a));
        return device?.Name ?? BluezFactory.Text(a);
    }

    public NetworkStream GetStream()
    {
        if (socket == null || !socket.Connected)
        {
            throw new InvalidOperationException("The operation is not allowed on non-connected sockets.");
        }
        return new NetworkStream(socket, true);
    }

    public void SetPin(string pin)
    {
        this.pin = pin == null ? null : (null, pin);
    }

    public void SetPin(BluetoothAddress device, string pin)
    {
        this.pin = pin == null ? null : (device, pin);
    }

    public void Dispose()
    {
        socket?.Close();
        socket = null;
    }

    /// <summary>The adapter's path; a missing adapter fails as a Windows connect does without a radio.</summary>
    private static string AdapterPathOrNetworkDown()
    {
        return Bluez.FindAdapter()?.Path ?? throw new SocketException((int)SocketError.NetworkDown);
    }
}

/// <summary>A local adapter as 32feet describes a radio.</summary>
internal sealed class BluezRadio : IBluetoothRadio
{
    /// <summary>Path of the adapter.</summary>
    private readonly string path;

    public BluezRadio(string path)
    {
        this.path = path;
    }

    /// <summary>The adapter as BlueZ describes it now.</summary>
    private BluezAdapter Adapter => Bluez.Adapters().FirstOrDefault(adapter => adapter.Path == path) ?? new BluezAdapter { Path = path };

    public ClassOfDevice ClassOfDevice => new ClassOfDevice(Adapter.Class);

    public IntPtr Handle => IntPtr.Zero;

    public HardwareStatus HardwareStatus => Adapter.Powered ? HardwareStatus.Running : HardwareStatus.Shutdown;

    public BluetoothAddress LocalAddress => Adapter.Address == null ? null : BluetoothAddress.Parse(Adapter.Address);

    public RadioMode Mode
    {
        get
        {
            BluezAdapter adapter = Adapter;
            return !adapter.Powered ? RadioMode.PowerOff : adapter.Discoverable ? RadioMode.Discoverable : RadioMode.Connectable;
        }
        set => Bluez.SetAdapterMode(path, value != RadioMode.PowerOff, value == RadioMode.Discoverable);
    }

    public string Name
    {
        get => Adapter.Name;
        set => Bluez.SetAdapterName(path, value);
    }

    public Manufacturer SoftwareManufacturer => Manufacturer.Unknown;

    public string Remote => null;

    public HciVersion HciVersion => HciVersion.Unknown;

    public int HciRevision => 0;

    public LmpVersion LmpVersion => LmpVersion.Unknown;

    public int LmpSubversion => 0;

    public Manufacturer Manufacturer => Manufacturer.Unknown;
}

/// <summary>Pairing and removal on BlueZ.</summary>
internal sealed class BluezSecurity : IBluetoothSecurity
{
    /// <summary>
    /// Pairs with a device using a PIN, as BluetoothAuthenticateDevice does; a device BlueZ has not seen is
    /// looked for with a short inquiry first. True when the device is paired afterwards.
    /// </summary>
    public bool PairRequest(BluetoothAddress device, string pin)
    {
        BluezAdapter adapter = Bluez.FindAdapter();
        if (adapter == null)
        {
            return false;
        }
        string text = BluezFactory.Text(device);
        BluezDevice found = Bluez.FindDevice(adapter.Path, text)
            ?? Bluez.Discover(adapter.Path, TimeSpan.FromSeconds(10.24), text).FirstOrDefault(item => string.Equals(item.Address, text, StringComparison.OrdinalIgnoreCase));
        if (found == null)
        {
            return false;
        }
        return found.Paired || Bluez.Pair(found.Path, pin);
    }

    public bool RemoveDevice(BluetoothAddress device)
    {
        return Bluez.RemoveByAddress((ulong)device.ToInt64());
    }

    public bool SetPin(BluetoothAddress device, string pin)
    {
        BluezAdapter adapter = Bluez.FindAdapter();
        BluezDevice found = adapter == null ? null : Bluez.FindDevice(adapter.Path, BluezFactory.Text(device));
        Bluez.SetPin(found?.Path, pin);
        return true;
    }

    public bool RevokePin(BluetoothAddress device)
    {
        return SetPin(device, null);
    }

    public BluetoothAddress GetPinRequest()
    {
        return null;
    }

    public bool RefusePinRequest(BluetoothAddress device)
    {
        return false;
    }

    public bool SetLinkKey(BluetoothAddress device, Guid linkKey)
    {
        return false;
    }
}

/// <summary>The Begin/End pattern of 32feet over tasks.</summary>
internal static class BluezAsync
{
    /// <summary>Runs work on the thread pool and calls back when done.</summary>
    public static IAsyncResult Start<T>(Func<T> work, AsyncCallback callback, object state)
    {
        TaskCompletionSource<T> completion = new TaskCompletionSource<T>(state);
        Task.Run(() =>
        {
            try
            {
                completion.SetResult(work());
            }
            catch (Exception e)
            {
                completion.SetException(e);
            }
            callback?.Invoke(completion.Task);
        });
        return completion.Task;
    }

    /// <summary>Waits for the work and returns its result or throws its exception.</summary>
    public static T End<T>(IAsyncResult result)
    {
        return ((Task<T>)result).GetAwaiter().GetResult();
    }
}
