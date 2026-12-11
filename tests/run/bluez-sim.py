#!/usr/bin/env python3
"""A BlueZ stand-in for tests: owns org.bluez on the bus in DBUS_SYSTEM_BUS_ADDRESS and behaves as
bluetoothd does at the points a Windows Bluetooth stack's users reach:

- one adapter (hci0) and one discoverable device (SIM_ADDRESS, "Sim Pod") with an RSSI;
- Device1.Pair asks the caller's registered agent for a PIN (RequestPinCode) and pairs only with SIM_PIN;
- Device1.ConnectProfile hands the caller's registered profile for that UUID one end of a socket pair
  (Profile1.NewConnection); the other end is the device, which answers each line "ping" with "pong";
- Adapter1.RemoveDevice forgets the device.

usage: bluez-sim.py   (prints READY when org.bluez is owned; stops on SIGTERM)
"""
import signal
import socket
import sys
import threading

import dbus
import dbus.mainloop.glib
import dbus.service
from gi.repository import GLib

BLUEZ = "org.bluez"
ADAPTER_PATH = "/org/bluez/hci0"
ADAPTER_ADDRESS = "00:AA:01:00:00:01"
SIM_ADDRESS = "11:22:33:44:55:66"
SIM_NAME = "Sim Pod"
SIM_PIN = "1234"
SIM_CLASS = 0x1F00
SERIAL_PORT_UUID = "00001101-0000-1000-8000-00805f9b34fb"
DEVICE_PATH = ADAPTER_PATH + "/dev_" + SIM_ADDRESS.replace(":", "_")
PROPERTIES = "org.freedesktop.DBus.Properties"


class Failed(dbus.exceptions.DBusException):
    """A BlueZ error reply."""

    def __init__(self, name, message):
        super().__init__(message, name="org.bluez.Error." + name)


class Root(dbus.service.Object):
    """/: the object manager."""

    def __init__(self, bus, sim):
        super().__init__(bus, "/")
        self.sim = sim

    @dbus.service.method("org.freedesktop.DBus.ObjectManager", out_signature="a{oa{sa{sv}}}")
    def GetManagedObjects(self):
        objects = {ADAPTER_PATH: {"org.bluez.Adapter1": self.sim.adapter}}
        if self.sim.device is not None:
            objects[DEVICE_PATH] = {"org.bluez.Device1": self.sim.device}
        return objects


class Managers(dbus.service.Object):
    """/org/bluez: the agent and profile managers; remembers who registered what."""

    def __init__(self, bus, sim):
        super().__init__(bus, "/org/bluez")
        self.sim = sim

    @dbus.service.method("org.bluez.AgentManager1", in_signature="os", sender_keyword="sender")
    def RegisterAgent(self, path, capability, sender=None):
        self.sim.agents[sender] = path

    @dbus.service.method("org.bluez.ProfileManager1", in_signature="osa{sv}", sender_keyword="sender")
    def RegisterProfile(self, path, uuid, options, sender=None):
        self.sim.profiles[str(uuid).lower()] = (sender, path)


class Adapter(dbus.service.Object):
    """/org/bluez/hci0."""

    def __init__(self, bus, sim):
        super().__init__(bus, ADAPTER_PATH)
        self.sim = sim

    @dbus.service.method("org.bluez.Adapter1", in_signature="a{sv}")
    def SetDiscoveryFilter(self, options):
        pass

    @dbus.service.method("org.bluez.Adapter1")
    def StartDiscovery(self):
        self.sim.adapter["Discovering"] = dbus.Boolean(True)

    @dbus.service.method("org.bluez.Adapter1")
    def StopDiscovery(self):
        self.sim.adapter["Discovering"] = dbus.Boolean(False)

    @dbus.service.method("org.bluez.Adapter1", in_signature="o")
    def RemoveDevice(self, path):
        if self.sim.device is None or str(path) != DEVICE_PATH:
            raise Failed("DoesNotExist", "Does Not Exist")
        self.sim.device = None

    @dbus.service.method(PROPERTIES, in_signature="ssv")
    def Set(self, interface, name, value):
        self.sim.adapter[str(name)] = value


class Device(dbus.service.Object):
    """The simulated device."""

    def __init__(self, bus, sim):
        super().__init__(bus, DEVICE_PATH)
        self.sim = sim

    @dbus.service.method("org.bluez.Device1", sender_keyword="sender")
    def Pair(self, sender=None):
        device = self.sim.require_device()
        if device["Paired"]:
            raise Failed("AlreadyExists", "Already Exists")
        agent = self.sim.agents.get(sender)
        if agent is None:
            raise Failed("AuthenticationFailed", "no agent")
        pin = self.sim.bus.get_object(sender, agent, introspect=False).RequestPinCode(
            dbus.ObjectPath(DEVICE_PATH), dbus_interface="org.bluez.Agent1")
        if str(pin) != SIM_PIN:
            raise Failed("AuthenticationFailed", "Authentication Failed")
        device["Paired"] = dbus.Boolean(True)

    @dbus.service.method("org.bluez.Device1", in_signature="s")
    def ConnectProfile(self, uuid):
        self.sim.require_device()
        registered = self.sim.profiles.get(str(uuid).lower())
        if registered is None or str(uuid).lower() != SERIAL_PORT_UUID:
            raise Failed("NotAvailable", "Operation currently not available")
        local, remote = socket.socketpair(socket.AF_UNIX, socket.SOCK_STREAM)
        threading.Thread(target=serve_pod, args=(remote,), daemon=True).start()
        sender, path = registered
        self.sim.bus.get_object(sender, path, introspect=False).NewConnection(
            dbus.ObjectPath(DEVICE_PATH), dbus.types.UnixFd(local.fileno()), dbus.Dictionary({}, signature="sv"),
            dbus_interface="org.bluez.Profile1")
        local.close()

    @dbus.service.method(PROPERTIES, in_signature="ssv")
    def Set(self, interface, name, value):
        self.sim.require_device()[str(name)] = value


def serve_pod(connection):
    """The device end: answers "ping" with "pong" until the client closes."""
    with connection, connection.makefile("rwb", buffering=0) as stream:
        for line in stream:
            if line.strip() == b"ping":
                stream.write(b"pong\n")


class Sim:
    """State shared by the objects."""

    def __init__(self, bus):
        self.bus = bus
        self.agents = {}
        self.profiles = {}
        self.adapter = {
            "Address": dbus.String(ADAPTER_ADDRESS), "Name": dbus.String("sim"), "Alias": dbus.String("sim"),
            "Powered": dbus.Boolean(True), "Discoverable": dbus.Boolean(False), "Class": dbus.UInt32(0x10C),
            "Discovering": dbus.Boolean(False),
        }
        self.device = {
            "Address": dbus.String(SIM_ADDRESS), "Name": dbus.String(SIM_NAME), "Alias": dbus.String(SIM_NAME),
            "Paired": dbus.Boolean(False), "Trusted": dbus.Boolean(False), "Connected": dbus.Boolean(False),
            "RSSI": dbus.Int16(-60), "Class": dbus.UInt32(SIM_CLASS),
            "UUIDs": dbus.Array([SERIAL_PORT_UUID], signature="s"), "Adapter": dbus.ObjectPath(ADAPTER_PATH),
        }

    def require_device(self):
        if self.device is None:
            raise Failed("DoesNotExist", "Does Not Exist")
        return self.device


def main():
    dbus.mainloop.glib.DBusGMainLoop(set_as_default=True)
    bus = dbus.SystemBus()
    sim = Sim(bus)
    objects = [Root(bus, sim), Managers(bus, sim), Adapter(bus, sim), Device(bus, sim)]
    name = dbus.service.BusName(BLUEZ, bus)
    loop = GLib.MainLoop()
    signal.signal(signal.SIGTERM, lambda *_: loop.quit())
    print("READY", flush=True)
    loop.run()
    del objects, name


if __name__ == "__main__":
    sys.exit(main())
