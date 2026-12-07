#!/usr/bin/env python3
"""Saves one X11 window as a PNG file, read with XGetImage through libX11.

usage: xshot.py <display> <window-id-hex> <out.png>

LibreWPF cannot render a window to a bitmap itself (RenderTargetBitmap needs the native MIL library of
Windows), and Xvfb has no screenshot tool, so tests capture the window from the X server. Python standard
library only.
"""
import ctypes
import struct
import sys
import zlib

# XGetImage format: ZPixmap. All planes: ~0.
Z_PIXMAP = 2
ALL_PLANES = 0xFFFFFFFF
BYTES_PER_PIXEL = 4


class WindowAttributes(ctypes.Structure):
	"""The start of XWindowAttributes (position and size), padded to the size of the whole structure."""
	_fields_ = [("x", ctypes.c_int), ("y", ctypes.c_int), ("width", ctypes.c_int), ("height", ctypes.c_int)] + \
		[("pad%d" % i, ctypes.c_long) for i in range(40)]


class XImage(ctypes.Structure):
	"""The start of XImage, up to the colour masks."""
	_fields_ = [("width", ctypes.c_int), ("height", ctypes.c_int), ("xoffset", ctypes.c_int), ("format", ctypes.c_int),
		("data", ctypes.POINTER(ctypes.c_ubyte)), ("byte_order", ctypes.c_int), ("bitmap_unit", ctypes.c_int),
		("bitmap_bit_order", ctypes.c_int), ("bitmap_pad", ctypes.c_int), ("depth", ctypes.c_int),
		("bytes_per_line", ctypes.c_int), ("bits_per_pixel", ctypes.c_int), ("red_mask", ctypes.c_ulong),
		("green_mask", ctypes.c_ulong), ("blue_mask", ctypes.c_ulong)]


def chunk(kind, content):
	"""Returns one PNG chunk."""
	return struct.pack(">I", len(content)) + kind + content + struct.pack(">I", zlib.crc32(kind + content) & 0xFFFFFFFF)


def main():
	display, window_id, out = sys.argv[1], int(sys.argv[2], 16), sys.argv[3]
	x11 = ctypes.CDLL("libX11.so.6")
	x11.XOpenDisplay.restype = ctypes.c_void_p
	x11.XOpenDisplay.argtypes = [ctypes.c_char_p]
	connection = x11.XOpenDisplay(display.encode())
	if not connection:
		sys.exit("cannot open display " + display)
	attributes = WindowAttributes()
	x11.XGetWindowAttributes.argtypes = [ctypes.c_void_p, ctypes.c_ulong, ctypes.c_void_p]
	x11.XGetWindowAttributes(connection, window_id, ctypes.byref(attributes))
	width, height = attributes.width, attributes.height
	x11.XGetImage.restype = ctypes.POINTER(XImage)
	x11.XGetImage.argtypes = [ctypes.c_void_p, ctypes.c_ulong, ctypes.c_int, ctypes.c_int, ctypes.c_uint, ctypes.c_uint,
		ctypes.c_ulong, ctypes.c_int]
	image = x11.XGetImage(connection, window_id, 0, 0, width, height, ALL_PLANES, Z_PIXMAP)
	if not image:
		sys.exit("XGetImage failed")
	image = image.contents
	pixels = ctypes.string_at(image.data, image.bytes_per_line * height)
	rows = []
	for y in range(height):
		line = pixels[y * image.bytes_per_line:(y + 1) * image.bytes_per_line]
		row = bytearray(b"\0")
		for x in range(width):
			blue, green, red = line[x * BYTES_PER_PIXEL], line[x * BYTES_PER_PIXEL + 1], line[x * BYTES_PER_PIXEL + 2]
			row += bytes((red, green, blue))
		rows.append(bytes(row))
	with open(out, "wb") as f:
		f.write(b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", struct.pack(">IIBBBBB", width, height, 8, 2, 0, 0, 0))
			+ chunk(b"IDAT", zlib.compress(b"".join(rows), 6)) + chunk(b"IEND", b""))
	print("captured %dx%d" % (width, height))


main()
