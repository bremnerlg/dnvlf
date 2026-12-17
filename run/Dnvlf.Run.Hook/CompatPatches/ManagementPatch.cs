using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Management;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading;
using Dnvlf.Devices;
using Dnvlf.Run.Hook;
using MonoMod.RuntimeDetour;

namespace Dnvlf.Compat;

/// <summary>
/// Compat patch: WMI device queries and device events answered from Linux.
///
/// System.Management on .NET is Windows-only; off Windows every member throws
/// <c>PlatformNotSupportedException</c>. Apps written for .NET Framework list serial ports with
/// <c>SELECT … FROM Win32_PnPEntity WHERE Name LIKE '%(COM%'</c> and watch for devices with
/// <c>Win32_DeviceChangeEvent</c> or <c>__InstanceCreationEvent</c>. The patch detours the public members of
/// the queries, <c>ManagementObjectSearcher</c>, <c>ManagementObjectCollection</c>, <c>ManagementBaseObject</c>,
/// <c>ManagementEventWatcher</c> and <c>EventArrivedEventArgs</c> and answers them from
/// <see cref="SerialDevices"/> (sysfs) and <see cref="SerialDeviceWatcher"/> (inotify):
/// - Win32_PnPEntity and Win32_SerialPort list the serial ports with their Windows names and PnP ids;
///   other classes give an empty result (a compat log line names them);
/// - Win32_DeviceChangeEvent (EventType 2 arrival, 3 removal) and __InstanceCreationEvent,
///   __InstanceDeletionEvent, __InstanceOperationEvent for those classes are raised on a thread-pool thread,
///   as WMI raises them.
/// A query outside the WQL subset of <see cref="Wql"/> throws <c>ManagementException</c>, as an invalid query
/// does on Windows. Members not listed keep throwing <c>PlatformNotSupportedException</c>.
/// </summary>
internal static class ManagementPatch
{
    /// <summary>WMI class of the ports in Device Manager.</summary>
    private const string PnpEntityClass = "Win32_PnPEntity";

    /// <summary>WMI class of serial ports.</summary>
    private const string SerialPortClass = "Win32_SerialPort";

    /// <summary>Superclasses of Win32_PnPEntity, nearest first, as its __DERIVATION lists them.</summary>
    private static readonly string[] PnpEntityDerivation = { "CIM_LogicalDevice", "CIM_LogicalElement", "CIM_ManagedSystemElement" };

    /// <summary>Superclasses of Win32_SerialPort, nearest first, as its __DERIVATION lists them.</summary>
    private static readonly string[] SerialPortDerivation = new[] { "CIM_SerialController", "CIM_Controller" }.Concat(PnpEntityDerivation).ToArray();

    /// <summary>WMI event class of device arrival and removal.</summary>
    private const string DeviceChangeClass = "Win32_DeviceChangeEvent";

    /// <summary>EventType of Win32_DeviceChangeEvent for an arrival.</summary>
    private const ushort DeviceArrival = 2;

    /// <summary>EventType of Win32_DeviceChangeEvent for a removal.</summary>
    private const ushort DeviceRemoval = 3;

    /// <summary>Detours; kept so they stay installed.</summary>
    private static readonly List<Hook> Hooks = new List<Hook>();

    /// <summary>Query text of queries, searchers and watchers.</summary>
    private static readonly ConditionalWeakTable<object, string> QueryTexts = new ConditionalWeakTable<object, string>();

    /// <summary>Properties of the objects the patch creates.</summary>
    private static readonly ConditionalWeakTable<ManagementBaseObject, Dictionary<string, object>> Properties =
        new ConditionalWeakTable<ManagementBaseObject, Dictionary<string, object>>();

    /// <summary>Contents of collections.</summary>
    private static readonly ConditionalWeakTable<ManagementObjectCollection, List<ManagementBaseObject>> Collections =
        new ConditionalWeakTable<ManagementObjectCollection, List<ManagementBaseObject>>();

    /// <summary>State of enumerators: the list and the position.</summary>
    private static readonly ConditionalWeakTable<ManagementObjectCollection.ManagementObjectEnumerator, StrongBox<(List<ManagementBaseObject> Items, int Index)>> Enumerators =
        new ConditionalWeakTable<ManagementObjectCollection.ManagementObjectEnumerator, StrongBox<(List<ManagementBaseObject>, int)>>();

    /// <summary>State of event watchers.</summary>
    private static readonly ConditionalWeakTable<ManagementEventWatcher, WatcherState> Watchers =
        new ConditionalWeakTable<ManagementEventWatcher, WatcherState>();

    /// <summary>Event object of event arguments.</summary>
    private static readonly ConditionalWeakTable<EventArrivedEventArgs, ManagementBaseObject> NewEvents =
        new ConditionalWeakTable<EventArrivedEventArgs, ManagementBaseObject>();

    /// <summary>What a watcher knows: its query, handlers and the device-watcher subscription.</summary>
    private sealed class WatcherState
    {
        public string Query;
        public EventArrivedEventHandler Arrived;
        public StoppedEventHandler Stopped;
        public Action<List<SerialDevice>, List<SerialDevice>> Subscription;
        /// <summary>Events for WaitForNextEvent; created by its first call, so only its readers queue events.</summary>
        public System.Collections.Concurrent.BlockingCollection<ManagementBaseObject> Waiting;
    }

    /// <summary>Installs the detours; called once System.Management has loaded.</summary>
    public static void Install()
    {
        HookQueries();
        HookScopeAndOptions();
        HookSearcher();
        HookCollection();
        HookObjects();
        HookWatcher();
        Diagnostics.Append(Diagnostics.CompatLogName,
            "# compat patch installed: System.Management device queries and events answered from sysfs/inotify");
    }

    /// <summary>Query constructors store the text; QueryString reads and writes it.</summary>
    private static void HookQueries()
    {
        Ctor<ObjectQuery>((self) => QueryTexts.AddOrUpdate(self, ""));
        Ctor<ObjectQuery, string>((self, text) => QueryTexts.AddOrUpdate(self, text ?? ""));
        Ctor<WqlObjectQuery>((self) => QueryTexts.AddOrUpdate(self, ""));
        Ctor<WqlObjectQuery, string>((self, text) => QueryTexts.AddOrUpdate(self, text ?? ""));
        Ctor<SelectQuery, string>((self, text) => QueryTexts.AddOrUpdate(self, AsSelect(text)));
        Ctor<SelectQuery, string, string>((self, className, condition) => QueryTexts.AddOrUpdate(self, Select(className, condition)));
        Ctor<EventQuery>((self) => QueryTexts.AddOrUpdate(self, ""));
        Ctor<EventQuery, string>((self, text) => QueryTexts.AddOrUpdate(self, text ?? ""));
        Ctor<WqlEventQuery>((self) => QueryTexts.AddOrUpdate(self, ""));
        Ctor<WqlEventQuery, string>((self, text) => QueryTexts.AddOrUpdate(self, AsSelect(text)));
        Ctor<WqlEventQuery, string, string>((self, className, condition) => QueryTexts.AddOrUpdate(self, Select(className, condition)));
        Ctor<WqlEventQuery, string, TimeSpan, string>((self, className, within, condition) => QueryTexts.AddOrUpdate(self, Select(className, condition)));
        Ctor<WqlEventQuery, string, TimeSpan>((self, className, within) => QueryTexts.AddOrUpdate(self, Select(className, null)));
        Method(typeof(ManagementQuery), "get_QueryString", Type.EmptyTypes,
            new Func<Func<ManagementQuery, string>, ManagementQuery, string>((orig, self) => QueryText(self)));
        Method(typeof(ManagementQuery), "set_QueryString", new[] { typeof(string) },
            new Action<Action<ManagementQuery, string>, ManagementQuery, string>((orig, self, text) => QueryTexts.AddOrUpdate(self, text ?? "")));
        QueryStringOf<ObjectQuery>();
        QueryStringOf<EventQuery>();
        QueryStringOf<WqlObjectQuery>();
        QueryStringOf<WqlEventQuery>();
        QueryStringOf<SelectQuery>();
    }

    /// <summary>Detours the QueryString and QueryLanguage overrides a query type declares.</summary>
    private static void QueryStringOf<T>() where T : ManagementQuery
    {
        Method(typeof(T), "get_QueryString", Type.EmptyTypes, new Func<Func<T, string>, T, string>((orig, self) => QueryText(self)));
        Method(typeof(T), "set_QueryString", new[] { typeof(string) },
            new Action<Action<T, string>, T, string>((orig, self, text) => QueryTexts.AddOrUpdate(self, text ?? "")));
        Method(typeof(T), "get_QueryLanguage", Type.EmptyTypes, new Func<Func<T, string>, T, string>((orig, self) => "WQL"));
    }

    /// <summary>Scopes, paths and options do nothing; there is one local namespace.</summary>
    private static void HookScopeAndOptions()
    {
        Ctor<ManagementScope>((self) => { });
        Ctor<ManagementScope, string>((self, path) => { });
        Ctor<ManagementScope, string, ConnectionOptions>((self, path, options) => { });
        Ctor<ConnectionOptions>((self) => { });
        Ctor<EnumerationOptions>((self) => { });
        Ctor<EventWatcherOptions>((self) => { });
        Method(typeof(ManagementScope), "Connect", Type.EmptyTypes, new Action<Action<ManagementScope>, ManagementScope>((orig, self) => { }));
        Method(typeof(ManagementScope), "get_IsConnected", Type.EmptyTypes,
            new Func<Func<ManagementScope, bool>, ManagementScope, bool>((orig, self) => true));
    }

    /// <summary>Searcher constructors store the query; Get runs it.</summary>
    private static void HookSearcher()
    {
        Ctor<ManagementObjectSearcher>((self) => QueryTexts.AddOrUpdate(self, ""));
        Ctor<ManagementObjectSearcher, string>((self, text) => QueryTexts.AddOrUpdate(self, AsSelect(text)));
        Ctor<ManagementObjectSearcher, ObjectQuery>((self, query) => QueryTexts.AddOrUpdate(self, QueryText(query)));
        Ctor<ManagementObjectSearcher, string, string>((self, scope, text) => QueryTexts.AddOrUpdate(self, AsSelect(text)));
        Ctor<ManagementObjectSearcher, ManagementScope, ObjectQuery>((self, scope, query) => QueryTexts.AddOrUpdate(self, QueryText(query)));
        Ctor<ManagementObjectSearcher, string, string, EnumerationOptions>((self, scope, text, options) => QueryTexts.AddOrUpdate(self, AsSelect(text)));
        Ctor<ManagementObjectSearcher, ManagementScope, ObjectQuery, EnumerationOptions>((self, scope, query, options) => QueryTexts.AddOrUpdate(self, QueryText(query)));
        Method(typeof(ManagementObjectSearcher), "Get", Type.EmptyTypes,
            new Func<Func<ManagementObjectSearcher, ManagementObjectCollection>, ManagementObjectSearcher, ManagementObjectCollection>((orig, self) => Run(QueryText(self))));
    }

    /// <summary>The collection enumerates the list it was made from.</summary>
    private static void HookCollection()
    {
        Type collection = typeof(ManagementObjectCollection);
        Type enumerator = typeof(ManagementObjectCollection.ManagementObjectEnumerator);
        Method(collection, "GetEnumerator", Type.EmptyTypes,
            new Func<Func<ManagementObjectCollection, ManagementObjectCollection.ManagementObjectEnumerator>, ManagementObjectCollection, ManagementObjectCollection.ManagementObjectEnumerator>(
                (orig, self) => NewEnumerator(self)));
        Method(collection, "System.Collections.IEnumerable.GetEnumerator", Type.EmptyTypes,
            new Func<Func<ManagementObjectCollection, IEnumerator>, ManagementObjectCollection, IEnumerator>((orig, self) => NewEnumerator(self)));
        Method(collection, "get_Count", Type.EmptyTypes,
            new Func<Func<ManagementObjectCollection, int>, ManagementObjectCollection, int>((orig, self) => Items(self).Count));
        Method(collection, "get_IsSynchronized", Type.EmptyTypes,
            new Func<Func<ManagementObjectCollection, bool>, ManagementObjectCollection, bool>((orig, self) => false));
        Method(collection, "get_SyncRoot", Type.EmptyTypes,
            new Func<Func<ManagementObjectCollection, object>, ManagementObjectCollection, object>((orig, self) => self));
        Method(collection, "CopyTo", new[] { typeof(Array), typeof(int) },
            new Action<Action<ManagementObjectCollection, Array, int>, ManagementObjectCollection, Array, int>((orig, self, array, index) => ((ICollection)Items(self)).CopyTo(array, index)));
        Method(collection, "CopyTo", new[] { typeof(ManagementBaseObject[]), typeof(int) },
            new Action<Action<ManagementObjectCollection, ManagementBaseObject[], int>, ManagementObjectCollection, ManagementBaseObject[], int>((orig, self, array, index) => Items(self).CopyTo(array, index)));
        Method(collection, "Dispose", Type.EmptyTypes, new Action<Action<ManagementObjectCollection>, ManagementObjectCollection>((orig, self) => { }));
        Method(enumerator, "MoveNext", Type.EmptyTypes,
            new Func<Func<ManagementObjectCollection.ManagementObjectEnumerator, bool>, ManagementObjectCollection.ManagementObjectEnumerator, bool>((orig, self) => MoveNext(self)));
        Method(enumerator, "get_Current", Type.EmptyTypes,
            new Func<Func<ManagementObjectCollection.ManagementObjectEnumerator, ManagementBaseObject>, ManagementObjectCollection.ManagementObjectEnumerator, ManagementBaseObject>((orig, self) => Current(self)));
        Method(enumerator, "System.Collections.IEnumerator.get_Current", Type.EmptyTypes,
            new Func<Func<ManagementObjectCollection.ManagementObjectEnumerator, object>, ManagementObjectCollection.ManagementObjectEnumerator, object>((orig, self) => Current(self)));
        Method(enumerator, "Reset", Type.EmptyTypes,
            new Action<Action<ManagementObjectCollection.ManagementObjectEnumerator>, ManagementObjectCollection.ManagementObjectEnumerator>((orig, self) => Enumerators.GetValue(self, Empty).Value.Index = -1));
        Method(enumerator, "Dispose", Type.EmptyTypes,
            new Action<Action<ManagementObjectCollection.ManagementObjectEnumerator>, ManagementObjectCollection.ManagementObjectEnumerator>((orig, self) => { }));
    }

    /// <summary>Objects answer their properties.</summary>
    private static void HookObjects()
    {
        Method(typeof(ManagementBaseObject), "get_Item", new[] { typeof(string) },
            new Func<Func<ManagementBaseObject, string, object>, ManagementBaseObject, string, object>((orig, self, name) => Property(self, name)));
        Method(typeof(ManagementBaseObject), "set_Item", new[] { typeof(string), typeof(object) },
            new Action<Action<ManagementBaseObject, string, object>, ManagementBaseObject, string, object>((orig, self, name, value) => PropertiesOf(self)[name] = value));
        Method(typeof(ManagementBaseObject), "GetPropertyValue", new[] { typeof(string) },
            new Func<Func<ManagementBaseObject, string, object>, ManagementBaseObject, string, object>((orig, self, name) => Property(self, name)));
        Method(typeof(ManagementBaseObject), "SetPropertyValue", new[] { typeof(string), typeof(object) },
            new Action<Action<ManagementBaseObject, string, object>, ManagementBaseObject, string, object>((orig, self, name, value) => PropertiesOf(self)[name] = value));
        Method(typeof(ManagementBaseObject), "Dispose", Type.EmptyTypes, new Action<Action<ManagementBaseObject>, ManagementBaseObject>((orig, self) => { }));
        Method(typeof(ManagementObject), "Dispose", Type.EmptyTypes, new Action<Action<ManagementObject>, ManagementObject>((orig, self) => { }));
        Method(typeof(ManagementObject), "Get", Type.EmptyTypes, new Action<Action<ManagementObject>, ManagementObject>((orig, self) => { }));
        Method(typeof(ManagementObject), "ToString", Type.EmptyTypes,
            new Func<Func<ManagementObject, string>, ManagementObject, string>((orig, self) => Convert.ToString(Property(self, "__PATH")) ?? ""));
    }

    /// <summary>Watchers subscribe to device changes on Start and raise EventArrived.</summary>
    private static void HookWatcher()
    {
        Ctor<ManagementEventWatcher>((self) => NewWatcher(self, ""));
        Ctor<ManagementEventWatcher, string>((self, text) => NewWatcher(self, AsSelect(text)));
        Ctor<ManagementEventWatcher, EventQuery>((self, query) => NewWatcher(self, QueryText(query)));
        Ctor<ManagementEventWatcher, ManagementScope, EventQuery>((self, scope, query) => NewWatcher(self, QueryText(query)));
        Ctor<ManagementEventWatcher, string, string>((self, scope, text) => NewWatcher(self, AsSelect(text)));
        Ctor<ManagementEventWatcher, string, string, EventWatcherOptions>((self, scope, text, options) => NewWatcher(self, AsSelect(text)));
        Ctor<ManagementEventWatcher, ManagementScope, EventQuery, EventWatcherOptions>((self, scope, query, options) => NewWatcher(self, QueryText(query)));
        Type watcher = typeof(ManagementEventWatcher);
        Method(watcher, "add_EventArrived", new[] { typeof(EventArrivedEventHandler) },
            new Action<Action<ManagementEventWatcher, EventArrivedEventHandler>, ManagementEventWatcher, EventArrivedEventHandler>((orig, self, handler) => StateOf(self).Arrived += handler));
        Method(watcher, "remove_EventArrived", new[] { typeof(EventArrivedEventHandler) },
            new Action<Action<ManagementEventWatcher, EventArrivedEventHandler>, ManagementEventWatcher, EventArrivedEventHandler>((orig, self, handler) => StateOf(self).Arrived -= handler));
        Method(watcher, "add_Stopped", new[] { typeof(StoppedEventHandler) },
            new Action<Action<ManagementEventWatcher, StoppedEventHandler>, ManagementEventWatcher, StoppedEventHandler>((orig, self, handler) => StateOf(self).Stopped += handler));
        Method(watcher, "remove_Stopped", new[] { typeof(StoppedEventHandler) },
            new Action<Action<ManagementEventWatcher, StoppedEventHandler>, ManagementEventWatcher, StoppedEventHandler>((orig, self, handler) => StateOf(self).Stopped -= handler));
        Method(watcher, "Start", Type.EmptyTypes, new Action<Action<ManagementEventWatcher>, ManagementEventWatcher>((orig, self) => Start(self)));
        Method(watcher, "Stop", Type.EmptyTypes, new Action<Action<ManagementEventWatcher>, ManagementEventWatcher>((orig, self) => Stop(self)));
        Method(watcher, "Dispose", Type.EmptyTypes, new Action<Action<ManagementEventWatcher>, ManagementEventWatcher>((orig, self) => Stop(self)));
        Method(watcher, "WaitForNextEvent", Type.EmptyTypes,
            new Func<Func<ManagementEventWatcher, ManagementBaseObject>, ManagementEventWatcher, ManagementBaseObject>((orig, self) => WaitForNextEvent(self)));
        Method(typeof(EventArrivedEventArgs), "get_NewEvent", Type.EmptyTypes,
            new Func<Func<EventArrivedEventArgs, ManagementBaseObject>, EventArrivedEventArgs, ManagementBaseObject>((orig, self) => NewEvents.TryGetValue(self, out ManagementBaseObject value) ? value : null));
    }

    /// <summary>Runs a data query.</summary>
    private static ManagementObjectCollection Run(string text)
    {
        WqlQuery query = ParseOrThrow(text);
        List<ManagementBaseObject> items = new List<ManagementBaseObject>();
        bool pnp = string.Equals(query.ClassName, PnpEntityClass, StringComparison.OrdinalIgnoreCase);
        bool serial = string.Equals(query.ClassName, SerialPortClass, StringComparison.OrdinalIgnoreCase);
        if (pnp || serial)
        {
            foreach (SerialDevice device in SerialDevices.List())
            {
                ManagementObject item = NewObject<ManagementObject>(pnp ? PnpEntity(device) : SerialPort(device));
                Dictionary<string, object> properties = PropertiesOf(item);
                if (Wql.Matches(query.Condition, name => Lookup(properties, name), (name, className) => IsA(properties, name, className)))
                {
                    items.Add(item);
                }
            }
        }
        else
        {
            Diagnostics.Append(Diagnostics.CompatLogName, "COMPAT WMI query of " + query.ClassName + " -> empty result (only "
                + PnpEntityClass + " and " + SerialPortClass + " are answered)");
        }
        ManagementObjectCollection collection = Create<ManagementObjectCollection>();
        Collections.AddOrUpdate(collection, items);
        return collection;
    }

    /// <summary>Win32_PnPEntity of a serial port, as Device Manager lists it under "Ports (COM &amp; LPT)".</summary>
    private static Dictionary<string, object> PnpEntity(SerialDevice device)
    {
        return new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase)
        {
            ["__CLASS"] = PnpEntityClass,
            ["__DERIVATION"] = (string[])PnpEntityDerivation.Clone(),
            ["__PATH"] = @"\\" + Environment.MachineName + @"\root\cimv2:Win32_PnPEntity.DeviceID=""" + device.PnpDeviceId.Replace(@"\", @"\\") + @"""",
            ["Caption"] = device.Name,
            ["Name"] = device.Name,
            ["Description"] = device.Description,
            ["DeviceID"] = device.PnpDeviceId,
            ["PNPDeviceID"] = device.PnpDeviceId,
            ["Manufacturer"] = device.Manufacturer,
            ["Service"] = device.Service,
            ["PNPClass"] = "Ports",
            ["ClassGuid"] = SerialDevices.PortsClassGuid,
            ["Present"] = true,
            ["Status"] = "OK",
            ["ConfigManagerErrorCode"] = 0u,
            ["CreationClassName"] = PnpEntityClass,
            ["SystemCreationClassName"] = "Win32_ComputerSystem",
            ["SystemName"] = Environment.MachineName,
        };
    }

    /// <summary>Win32_SerialPort of a serial port.</summary>
    private static Dictionary<string, object> SerialPort(SerialDevice device)
    {
        return new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase)
        {
            ["__CLASS"] = SerialPortClass,
            ["__DERIVATION"] = (string[])SerialPortDerivation.Clone(),
            ["__PATH"] = @"\\" + Environment.MachineName + @"\root\cimv2:Win32_SerialPort.DeviceID=""" + device.ComName + @"""",
            ["Caption"] = device.Name,
            ["Name"] = device.Name,
            ["Description"] = device.Description,
            ["DeviceID"] = device.ComName,
            ["PNPDeviceID"] = device.PnpDeviceId,
            ["ProviderType"] = "RS232 Serial Port",
            ["Status"] = "OK",
            ["CreationClassName"] = SerialPortClass,
            ["SystemCreationClassName"] = "Win32_ComputerSystem",
            ["SystemName"] = Environment.MachineName,
        };
    }

    /// <summary>Sets up a watcher's state.</summary>
    private static void NewWatcher(ManagementEventWatcher self, string text)
    {
        GC.SuppressFinalize(self);
        Watchers.AddOrUpdate(self, new WatcherState { Query = text });
    }

    /// <summary>State of a watcher, created when the app built it in a way the patch does not know.</summary>
    private static WatcherState StateOf(ManagementEventWatcher self)
    {
        return Watchers.GetValue(self, watcher => new WatcherState { Query = "" });
    }

    /// <summary>Starts delivering events; a second Start does nothing.</summary>
    private static void Start(ManagementEventWatcher self)
    {
        WatcherState state = StateOf(self);
        lock (state)
        {
            if (state.Subscription != null)
            {
                return;
            }
            WqlQuery query = ParseOrThrow(state.Query);
            state.Subscription = (added, removed) => Deliver(self, state, query, added, removed);
            SerialDeviceWatcher.Subscribe(state.Subscription);
        }
    }

    /// <summary>Stops delivering events.</summary>
    private static void Stop(ManagementEventWatcher self)
    {
        WatcherState state = StateOf(self);
        lock (state)
        {
            if (state.Subscription == null)
            {
                return;
            }
            SerialDeviceWatcher.Unsubscribe(state.Subscription);
            state.Subscription = null;
        }
    }

    /// <summary>Waits for the next event of a watcher, starting it when needed.</summary>
    private static ManagementBaseObject WaitForNextEvent(ManagementEventWatcher self)
    {
        WatcherState state = StateOf(self);
        System.Collections.Concurrent.BlockingCollection<ManagementBaseObject> waiting = Volatile.Read(ref state.Waiting);
        if (waiting == null)
        {
            Interlocked.CompareExchange(ref state.Waiting, new System.Collections.Concurrent.BlockingCollection<ManagementBaseObject>(), null);
            waiting = Volatile.Read(ref state.Waiting);
        }
        Start(self);
        return waiting.Take();
    }

    /// <summary>Builds the events a change of ports means for a watcher's query and raises the matching ones.</summary>
    private static void Deliver(ManagementEventWatcher self, WatcherState state, WqlQuery query, List<SerialDevice> added, List<SerialDevice> removed)
    {
        List<ManagementBaseObject> events = new List<ManagementBaseObject>();
        string className = query.ClassName;
        ulong created = (ulong)DateTime.UtcNow.ToFileTimeUtc();
        if (string.Equals(className, DeviceChangeClass, StringComparison.OrdinalIgnoreCase))
        {
            if (added.Count > 0)
            {
                events.Add(DeviceChange(DeviceArrival, created));
            }
            if (removed.Count > 0)
            {
                events.Add(DeviceChange(DeviceRemoval, created));
            }
        }
        else
        {
            bool creation = string.Equals(className, "__InstanceCreationEvent", StringComparison.OrdinalIgnoreCase);
            bool deletion = string.Equals(className, "__InstanceDeletionEvent", StringComparison.OrdinalIgnoreCase);
            bool operation = string.Equals(className, "__InstanceOperationEvent", StringComparison.OrdinalIgnoreCase);
            if (creation || operation)
            {
                events.AddRange(added.SelectMany(device => InstanceEvents("__InstanceCreationEvent", device, created)));
            }
            if (deletion || operation)
            {
                events.AddRange(removed.SelectMany(device => InstanceEvents("__InstanceDeletionEvent", device, created)));
            }
        }
        foreach (ManagementBaseObject item in events)
        {
            Dictionary<string, object> properties = PropertiesOf(item);
            if (!Wql.Matches(query.Condition, name => Lookup(properties, name), (name, isAClass) => IsA(properties, name, isAClass)))
            {
                continue;
            }
            EventArrivedEventArgs args = Create<EventArrivedEventArgs>();
            NewEvents.AddOrUpdate(args, item);
            Volatile.Read(ref state.Waiting)?.Add(item);
            try
            {
                state.Arrived?.Invoke(self, args);
            }
            catch (Exception e)
            {
                Diagnostics.Append(Diagnostics.CompatLogName, "COMPAT WMI EventArrived handler threw: " + e);
            }
        }
    }

    /// <summary>A Win32_DeviceChangeEvent.</summary>
    private static ManagementBaseObject DeviceChange(ushort eventType, ulong created)
    {
        return NewObject<ManagementBaseObject>(new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase)
        {
            ["__CLASS"] = DeviceChangeClass,
            ["EventType"] = eventType,
            ["TIME_CREATED"] = created,
        });
    }

    /// <summary>
    /// The __InstanceCreationEvent or __InstanceDeletionEvent of a port, one for each class it is an instance
    /// of (Win32_PnPEntity and Win32_SerialPort), as WMI raises them; the query's ISA picks among them.
    /// </summary>
    private static IEnumerable<ManagementBaseObject> InstanceEvents(string className, SerialDevice device, ulong created)
    {
        foreach (Dictionary<string, object> target in new[] { PnpEntity(device), SerialPort(device) })
        {
            yield return NewObject<ManagementBaseObject>(new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase)
            {
                ["__CLASS"] = className,
                ["TargetInstance"] = NewObject<ManagementObject>(target),
                ["TIME_CREATED"] = created,
            });
        }
    }

    /// <summary>Reads a property, following dots into embedded objects.</summary>
    private static object Lookup(Dictionary<string, object> properties, string name)
    {
        int dot = name.IndexOf('.');
        if (dot < 0)
        {
            return properties.TryGetValue(name, out object value) ? value : null;
        }
        if (properties.TryGetValue(name.Substring(0, dot), out object embedded) && embedded is ManagementBaseObject inner)
        {
            return Lookup(PropertiesOf(inner), name.Substring(dot + 1));
        }
        return null;
    }

    /// <summary>Whether a property holds an object of the named class or of a class derived from it.</summary>
    private static bool IsA(Dictionary<string, object> properties, string name, string className)
    {
        if (Lookup(properties, name) is not ManagementBaseObject inner)
        {
            return false;
        }
        Dictionary<string, object> innerProperties = PropertiesOf(inner);
        return string.Equals(Convert.ToString(Lookup(innerProperties, "__CLASS")), className, StringComparison.OrdinalIgnoreCase)
            || (Lookup(innerProperties, "__DERIVATION") is string[] derivation && derivation.Contains(className, StringComparer.OrdinalIgnoreCase));
    }

    /// <summary>Parses a query; outside the subset, throws ManagementException as an invalid query does.</summary>
    private static WqlQuery ParseOrThrow(string text)
    {
        try
        {
            return Wql.Parse(text ?? "");
        }
        catch (Exception e) when (e is FormatException || e is ArgumentOutOfRangeException)
        {
            Diagnostics.Append(Diagnostics.CompatLogName, "COMPAT WMI query not understood: " + text + " (" + e.Message + ")");
            ManagementException error = Create<ManagementException>();
            typeof(Exception).GetField("_message", BindingFlags.Instance | BindingFlags.NonPublic)?.SetValue(error, "Invalid query ");
            throw error;
        }
    }

    /// <summary>Text of a query, searcher or watcher; "" when unknown.</summary>
    private static string QueryText(object owner)
    {
        return owner != null && QueryTexts.TryGetValue(owner, out string text) ? text : "";
    }

    /// <summary>"SELECT * FROM class" for a bare class name, as SelectQuery and WqlEventQuery accept one.</summary>
    private static string AsSelect(string text)
    {
        string trimmed = (text ?? "").Trim();
        return trimmed.Length == 0 || trimmed.StartsWith("SELECT", StringComparison.OrdinalIgnoreCase) ? trimmed : Select(trimmed, null);
    }

    /// <summary>"SELECT * FROM class [WHERE condition]".</summary>
    private static string Select(string className, string condition)
    {
        return "SELECT * FROM " + className + (string.IsNullOrWhiteSpace(condition) ? "" : " WHERE " + condition);
    }

    /// <summary>Properties of an object; empty for one the patch did not create.</summary>
    private static Dictionary<string, object> PropertiesOf(ManagementBaseObject item)
    {
        return Properties.GetValue(item, created => new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase));
    }

    /// <summary>A property of an object; null when it has none of that name.</summary>
    private static object Property(ManagementBaseObject item, string name)
    {
        return PropertiesOf(item).TryGetValue(name ?? "", out object value) ? value : null;
    }

    /// <summary>Items of a collection.</summary>
    private static List<ManagementBaseObject> Items(ManagementObjectCollection collection)
    {
        return Collections.GetValue(collection, created => new List<ManagementBaseObject>());
    }

    /// <summary>A new enumerator over a collection.</summary>
    private static ManagementObjectCollection.ManagementObjectEnumerator NewEnumerator(ManagementObjectCollection collection)
    {
        ManagementObjectCollection.ManagementObjectEnumerator enumerator = Create<ManagementObjectCollection.ManagementObjectEnumerator>();
        Enumerators.AddOrUpdate(enumerator, new StrongBox<(List<ManagementBaseObject>, int)>((Items(collection), -1)));
        return enumerator;
    }

    /// <summary>State of an enumerator the patch did not create: empty.</summary>
    private static StrongBox<(List<ManagementBaseObject> Items, int Index)> Empty(ManagementObjectCollection.ManagementObjectEnumerator enumerator)
    {
        return new StrongBox<(List<ManagementBaseObject>, int)>((new List<ManagementBaseObject>(), -1));
    }

    /// <summary>Advances an enumerator.</summary>
    private static bool MoveNext(ManagementObjectCollection.ManagementObjectEnumerator enumerator)
    {
        StrongBox<(List<ManagementBaseObject> Items, int Index)> state = Enumerators.GetValue(enumerator, Empty);
        if (state.Value.Index + 1 >= state.Value.Items.Count)
        {
            state.Value.Index = state.Value.Items.Count;
            return false;
        }
        state.Value.Index++;
        return true;
    }

    /// <summary>Current item of an enumerator; throws as WMI does before the first or after the last.</summary>
    private static ManagementBaseObject Current(ManagementObjectCollection.ManagementObjectEnumerator enumerator)
    {
        StrongBox<(List<ManagementBaseObject> Items, int Index)> state = Enumerators.GetValue(enumerator, Empty);
        if (state.Value.Index < 0 || state.Value.Index >= state.Value.Items.Count)
        {
            throw new InvalidOperationException();
        }
        return state.Value.Items[state.Value.Index];
    }

    /// <summary>A new object with properties.</summary>
    private static T NewObject<T>(Dictionary<string, object> properties) where T : ManagementBaseObject
    {
        T item = Create<T>();
        Properties.AddOrUpdate(item, properties);
        return item;
    }

    /// <summary>An instance of a stub type without running its constructor (which throws), never finalized.</summary>
    private static T Create<T>()
    {
        object instance = RuntimeHelpers.GetUninitializedObject(typeof(T));
        GC.SuppressFinalize(instance);
        return (T)instance;
    }

    /// <summary>Detours a constructor without parameters.</summary>
    private static void Ctor<T>(Action<T> body)
    {
        HookCtor(typeof(T), Type.EmptyTypes, new Action<Action<T>, T>((orig, self) => { GC.SuppressFinalize(self); body(self); }));
    }

    /// <summary>Detours a constructor with one parameter.</summary>
    private static void Ctor<T, A>(Action<T, A> body)
    {
        HookCtor(typeof(T), new[] { typeof(A) }, new Action<Action<T, A>, T, A>((orig, self, a) => { GC.SuppressFinalize(self); body(self, a); }));
    }

    /// <summary>Detours a constructor with two parameters.</summary>
    private static void Ctor<T, A, B>(Action<T, A, B> body)
    {
        HookCtor(typeof(T), new[] { typeof(A), typeof(B) }, new Action<Action<T, A, B>, T, A, B>((orig, self, a, b) => { GC.SuppressFinalize(self); body(self, a, b); }));
    }

    /// <summary>Detours a constructor with three parameters.</summary>
    private static void Ctor<T, A, B, C>(Action<T, A, B, C> body)
    {
        HookCtor(typeof(T), new[] { typeof(A), typeof(B), typeof(C) },
            new Action<Action<T, A, B, C>, T, A, B, C>((orig, self, a, b, c) => { GC.SuppressFinalize(self); body(self, a, b, c); }));
    }

    /// <summary>Detours a public constructor when the stub has it.</summary>
    private static void HookCtor(Type type, Type[] parameters, Delegate detour)
    {
        ConstructorInfo constructor = type.GetConstructor(BindingFlags.Instance | BindingFlags.Public, null, parameters, null);
        if (constructor != null)
        {
            Hooks.Add(new Hook(constructor, detour));
        }
    }

    /// <summary>Detours a method declared by a type (public or an explicit interface implementation) when the stub has it.</summary>
    private static void Method(Type type, string name, Type[] parameters, Delegate detour)
    {
        MethodInfo method = type.GetMethod(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly, null, parameters, null);
        if (method != null)
        {
            Hooks.Add(new Hook(method, detour));
        }
    }
}
