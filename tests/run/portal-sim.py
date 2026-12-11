#!/usr/bin/env python3
"""A desktop portal stand-in for tests: owns org.freedesktop.portal.Desktop on the session bus and answers
FileChooser.OpenFile and SaveFile as xdg-desktop-portal does, by returning a request path and then emitting
Request.Response on it. Each request is appended to PORTAL_SIM_LOG as one JSON line (method, title and the
options). The answer is a file:// URI below PORTAL_SIM_FOLDER: "picked.csv" for files, the folder itself
for folders, "saved" (no extension) for SaveFile; a title containing "Cancel" is answered as cancelled.

usage: portal-sim.py   (prints READY when the name is owned; stops on SIGTERM)
"""
import json
import os
import signal
import sys

import dbus
import dbus.lowlevel
import dbus.mainloop.glib
import dbus.service
from gi.repository import GLib

PORTAL = "org.freedesktop.portal.Desktop"
PATH = "/org/freedesktop/portal/desktop"
LOG = os.environ["PORTAL_SIM_LOG"]
FOLDER = os.environ["PORTAL_SIM_FOLDER"]


def plain(value):
    """D-Bus values as JSON values."""
    if isinstance(value, (dbus.Array, list)) and getattr(value, "signature", None) == "y":
        return bytes(value).rstrip(b"\0").decode()
    if isinstance(value, (dbus.Array, dbus.Struct, list, tuple)):
        return [plain(item) for item in value]
    if isinstance(value, dbus.Boolean):
        return bool(value)
    if isinstance(value, (dbus.UInt32, dbus.Int32)):
        return int(value)
    return str(value)


class FileChooser(dbus.service.Object):
    def __init__(self, bus):
        super().__init__(bus, PATH)
        self.bus = bus

    @dbus.service.method("org.freedesktop.portal.FileChooser", in_signature="ssa{sv}", out_signature="o", sender_keyword="sender")
    def OpenFile(self, parent, title, options, sender=None):
        uri = "file://" + FOLDER + ("" if options.get("directory") else "/picked.csv")
        return self.answer("OpenFile", title, options, sender, uri)

    @dbus.service.method("org.freedesktop.portal.FileChooser", in_signature="ssa{sv}", out_signature="o", sender_keyword="sender")
    def SaveFile(self, parent, title, options, sender=None):
        return self.answer("SaveFile", title, options, sender, "file://" + FOLDER + "/saved")

    def answer(self, method, title, options, sender, uri):
        with open(LOG, "a") as log:
            log.write(json.dumps({"method": method, "title": str(title), "options": {str(k): plain(v) for k, v in options.items()}}) + "\n")
        path = PATH + "/request/" + sender[1:].replace(".", "_") + "/" + str(options["handle_token"])
        code = 1 if "Cancel" in title else 0
        GLib.timeout_add(50, self.respond, path, code, uri)
        return dbus.ObjectPath(path)

    def respond(self, path, code, uri):
        message = dbus.lowlevel.SignalMessage(path, "org.freedesktop.portal.Request", "Response")
        message.append(dbus.UInt32(code), dbus.Dictionary({"uris": dbus.Array([uri], signature="s")}, signature="sv"), signature="ua{sv}")
        self.bus.send_message(message)
        return False


def main():
    dbus.mainloop.glib.DBusGMainLoop(set_as_default=True)
    bus = dbus.SessionBus()
    chooser = FileChooser(bus)
    name = dbus.service.BusName(PORTAL, bus)
    loop = GLib.MainLoop()
    signal.signal(signal.SIGTERM, lambda *_: loop.quit())
    print("READY", flush=True)
    loop.run()
    del chooser, name


if __name__ == "__main__":
    sys.exit(main())
