using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace Dnvlf.Devices;

/// <summary>
/// Reports serial ports that appear and disappear, for the WMI device events. Watches /dev (and the folders
/// of DNVLF_COM_PORTS) with inotify; a burst of changes (udev creates the node, then its links) is reported
/// once, as the difference between the port list before and after it.
/// </summary>
internal static class SerialDeviceWatcher
{
    /// <summary>Time after the last change of a burst before the ports are listed again.</summary>
    private const int SettleMilliseconds = 300;

    /// <summary>Guards the state below.</summary>
    private static readonly object Gate = new object();

    /// <summary>Handlers: ports added, ports removed. Called on a thread-pool thread.</summary>
    private static Action<List<SerialDevice>, List<SerialDevice>> changed;

    /// <summary>The inotify watchers while a handler is registered.</summary>
    private static List<FileSystemWatcher> watchers;

    /// <summary>Timer that ends a burst.</summary>
    private static Timer settleTimer;

    /// <summary>Ports at the end of the last burst, by device node.</summary>
    private static Dictionary<string, SerialDevice> known;

    /// <summary>Registers a handler; the first one starts watching.</summary>
    /// <param name="handler">Called with the ports added and the ports removed.</param>
    public static void Subscribe(Action<List<SerialDevice>, List<SerialDevice>> handler)
    {
        lock (Gate)
        {
            changed += handler;
            if (watchers != null)
            {
                return;
            }
            known = ByDevNode(SerialDevices.List());
            settleTimer = new Timer(OnSettled);
            watchers = new List<FileSystemWatcher>();
            foreach (string folder in SerialDevices.WatchedFolders())
            {
                FileSystemWatcher watcher = new FileSystemWatcher(folder) { NotifyFilter = NotifyFilters.FileName };
                watcher.Created += OnFileChanged;
                watcher.Deleted += OnFileChanged;
                watcher.Renamed += OnFileChanged;
                watcher.EnableRaisingEvents = true;
                watchers.Add(watcher);
            }
        }
    }

    /// <summary>Removes a handler; the last one stops watching.</summary>
    /// <param name="handler">A handler passed to <see cref="Subscribe"/>.</param>
    public static void Unsubscribe(Action<List<SerialDevice>, List<SerialDevice>> handler)
    {
        lock (Gate)
        {
            changed -= handler;
            if (changed != null || watchers == null)
            {
                return;
            }
            foreach (FileSystemWatcher watcher in watchers)
            {
                watcher.Dispose();
            }
            watchers = null;
            settleTimer.Dispose();
            settleTimer = null;
        }
    }

    /// <summary>Restarts the settle timer when a file that can be a port changes.</summary>
    private static void OnFileChanged(object sender, FileSystemEventArgs args)
    {
        if (!SerialDevices.IsPortFileName(args.Name ?? "") && !(args is RenamedEventArgs renamed && SerialDevices.IsPortFileName(renamed.OldName ?? "")))
        {
            return;
        }
        lock (Gate)
        {
            settleTimer?.Change(SettleMilliseconds, Timeout.Infinite);
        }
    }

    /// <summary>Lists the ports again and reports the difference.</summary>
    private static void OnSettled(object state)
    {
        Action<List<SerialDevice>, List<SerialDevice>> handlers;
        List<SerialDevice> added;
        List<SerialDevice> removed;
        lock (Gate)
        {
            if (watchers == null)
            {
                return;
            }
            Dictionary<string, SerialDevice> now = ByDevNode(SerialDevices.List());
            added = now.Values.Where(device => !known.ContainsKey(device.DevNode)).ToList();
            removed = known.Values.Where(device => !now.ContainsKey(device.DevNode)).ToList();
            known = now;
            handlers = changed;
        }
        if (added.Count + removed.Count > 0)
        {
            handlers?.Invoke(added, removed);
        }
    }

    /// <summary>Ports by device node; a node listed twice (DNVLF_COM_PORTS naming a sysfs port) keeps its first entry.</summary>
    private static Dictionary<string, SerialDevice> ByDevNode(List<SerialDevice> devices)
    {
        Dictionary<string, SerialDevice> byNode = new Dictionary<string, SerialDevice>(StringComparer.Ordinal);
        foreach (SerialDevice device in devices)
        {
            byNode.TryAdd(device.DevNode, device);
        }
        return byNode;
    }
}
