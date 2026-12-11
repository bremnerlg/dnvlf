#!/usr/bin/env python3
"""Clicks the centre of an X11 window with real input events (XTest), the way a user's mouse does.

usage: xclick.py <display> <window-title> <clicks> [pointer-file]

pointer-file, when given, receives "x y": where the pointer was put, in root window coordinates, before the
first click.

The events go through the X server to the app's GLFW window, so they reach WPF through GLFW's input
callbacks, the path that synthetic WPF events (RaiseEvent) skip. Waits for the window to appear.
Python standard library only; needs libX11 and libXtst.
"""
import ctypes
import sys
import time

# Seconds to wait for the window, between polls, and between press, release and the next click.
WINDOW_TIMEOUT = 30.0
POLL_INTERVAL = 0.2
PRESS_HOLD = 0.05
CLICK_GAP = 0.5
# X11 constants: left button; CurrentTime; "no delay" for XTest events.
LEFT_BUTTON = 1
CURRENT_TIME = 0


class WindowAttributes(ctypes.Structure):
	"""The start of XWindowAttributes (position and size), padded to the size of the whole structure."""
	_fields_ = [("x", ctypes.c_int), ("y", ctypes.c_int), ("width", ctypes.c_int), ("height", ctypes.c_int)] + \
		[("pad%d" % i, ctypes.c_long) for i in range(40)]


def load():
	"""Loads libX11 and libXtst and declares the functions used."""
	x11 = ctypes.CDLL("libX11.so.6")
	xtst = ctypes.CDLL("libXtst.so.6")
	x11.XOpenDisplay.restype = ctypes.c_void_p
	x11.XOpenDisplay.argtypes = [ctypes.c_char_p]
	x11.XDefaultRootWindow.restype = ctypes.c_ulong
	x11.XDefaultRootWindow.argtypes = [ctypes.c_void_p]
	x11.XQueryTree.argtypes = [ctypes.c_void_p, ctypes.c_ulong, ctypes.POINTER(ctypes.c_ulong),
		ctypes.POINTER(ctypes.c_ulong), ctypes.POINTER(ctypes.POINTER(ctypes.c_ulong)), ctypes.POINTER(ctypes.c_uint)]
	x11.XFetchName.argtypes = [ctypes.c_void_p, ctypes.c_ulong, ctypes.POINTER(ctypes.c_char_p)]
	x11.XFree.argtypes = [ctypes.c_void_p]
	x11.XGetWindowAttributes.argtypes = [ctypes.c_void_p, ctypes.c_ulong, ctypes.POINTER(WindowAttributes)]
	x11.XTranslateCoordinates.argtypes = [ctypes.c_void_p, ctypes.c_ulong, ctypes.c_ulong, ctypes.c_int, ctypes.c_int,
		ctypes.POINTER(ctypes.c_int), ctypes.POINTER(ctypes.c_int), ctypes.POINTER(ctypes.c_ulong)]
	x11.XFlush.argtypes = [ctypes.c_void_p]
	xtst.XTestFakeMotionEvent.argtypes = [ctypes.c_void_p, ctypes.c_int, ctypes.c_int, ctypes.c_int, ctypes.c_ulong]
	xtst.XTestFakeButtonEvent.argtypes = [ctypes.c_void_p, ctypes.c_uint, ctypes.c_int, ctypes.c_ulong]
	return x11, xtst


def find_window(x11, display, root, title):
	"""Returns the first window below root whose name is title, or 0 (depth-first over XQueryTree)."""
	pending = [root]
	while pending:
		window = pending.pop()
		name = ctypes.c_char_p()
		if x11.XFetchName(display, window, ctypes.byref(name)) and name.value is not None:
			found = name.value.decode("utf-8", "replace") == title
			x11.XFree(name)
			if found:
				return window
		parent, root_out = ctypes.c_ulong(), ctypes.c_ulong()
		children, count = ctypes.POINTER(ctypes.c_ulong)(), ctypes.c_uint()
		if x11.XQueryTree(display, window, ctypes.byref(root_out), ctypes.byref(parent), ctypes.byref(children), ctypes.byref(count)):
			pending.extend(children[i] for i in range(count.value))
			if children:
				x11.XFree(children)
	return 0


def main():
	if len(sys.argv) not in (4, 5):
		sys.exit(__doc__)
	display_name, title, clicks = sys.argv[1], sys.argv[2], int(sys.argv[3])
	pointer_file = sys.argv[4] if len(sys.argv) == 5 else None
	x11, xtst = load()
	display = x11.XOpenDisplay(display_name.encode())
	if not display:
		sys.exit("cannot open display " + display_name)
	root = x11.XDefaultRootWindow(display)
	window = 0
	deadline = time.monotonic() + WINDOW_TIMEOUT
	while not window and time.monotonic() < deadline:
		window = find_window(x11, display, root, title)
		if not window:
			time.sleep(POLL_INTERVAL)
	if not window:
		sys.exit("no window titled " + title)
	attributes = WindowAttributes()
	x11.XGetWindowAttributes(display, window, ctypes.byref(attributes))
	x, y, child = ctypes.c_int(), ctypes.c_int(), ctypes.c_ulong()
	x11.XTranslateCoordinates(display, window, root, attributes.width // 2, attributes.height // 2,
		ctypes.byref(x), ctypes.byref(y), ctypes.byref(child))
	xtst.XTestFakeMotionEvent(display, -1, x.value, y.value, CURRENT_TIME)
	x11.XFlush(display)
	if pointer_file:
		with open(pointer_file, "w") as stream:
			stream.write("%d %d\n" % (x.value, y.value))
	for _ in range(clicks):
		time.sleep(CLICK_GAP)
		xtst.XTestFakeButtonEvent(display, LEFT_BUTTON, True, CURRENT_TIME)
		x11.XFlush(display)
		time.sleep(PRESS_HOLD)
		xtst.XTestFakeButtonEvent(display, LEFT_BUTTON, False, CURRENT_TIME)
		x11.XFlush(display)


if __name__ == "__main__":
	main()
