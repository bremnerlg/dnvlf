#!/usr/bin/env python3
"""Compares a screenshot of an app on Linux with a reference screenshot from Windows.

usage: compare.py <reference.png> <actual.png> [--tolerance PIXELS] [--require-same-size]
       compare.py --distinct-colours <picture.png>

Windows and LibreWPF do not draw an app identically: the fonts differ (Segoe UI against Selawik or
DejaVu Sans) and a window's Width and Height include the frame on Windows but not on LibreWPF. So the
pictures are not compared pixel by pixel. The checks are:

  client-size  the two pictures have the same size. Reported on its own and, unless --require-same-size
               is given, not counted in the result.
  background   the background colour (the most common colour) is the same in both pictures.
  ink-present  both pictures have ink, pixels that differ from the background, in the area both cover
               (the top-left corner of the larger picture, cropped to the smaller size).
  ink-position the top-left corner of the box around all the ink is at most PIXELS away from the
               reference in x and in y (default 3).

With --distinct-colours it prints the number of different colours in one picture and exits 1 when
there is only one (a blank picture). Exit code 0 when every counted check passes, 1 otherwise. Python standard library only.
"""
import struct
import sys
import zlib

PNG_SIGNATURE = b"\x89PNG\r\n\x1a\n"
DEFAULT_TOLERANCE = 3
# A pixel is ink when one of its channels differs from the background by more than this (of 255).
INK_THRESHOLD = 64
# Colour channels per pixel by PNG colour type: grey, RGB, palette, grey+alpha, RGBA.
CHANNELS = {0: 1, 2: 3, 3: 1, 4: 2, 6: 4}


def read_png(path):
	"""Decodes an 8-bit, non-interlaced PNG. Returns (width, height, rows) with rows as lists of (r, g, b) tuples."""
	with open(path, "rb") as f:
		data = f.read()
	if data[:8] != PNG_SIGNATURE:
		sys.exit("%s is not a PNG file" % path)
	pos = 8
	idat = b""
	palette = []
	while pos < len(data):
		length, kind = struct.unpack(">I4s", data[pos:pos + 8])
		body = data[pos + 8:pos + 8 + length]
		pos += 12 + length
		if kind == b"IHDR":
			width, height, depth, color_type, _, _, interlace = struct.unpack(">IIBBBBB", body)
		elif kind == b"PLTE":
			palette = [tuple(body[i:i + 3]) for i in range(0, len(body), 3)]
		elif kind == b"IDAT":
			idat += body
	if depth != 8 or interlace != 0 or color_type not in CHANNELS:
		sys.exit("%s: only 8-bit non-interlaced PNG files are supported" % path)
	channels = CHANNELS[color_type]
	stride = width * channels
	raw = zlib.decompress(idat)
	rows = []
	previous = bytearray(stride)
	offset = 0
	for _ in range(height):
		filter_type = raw[offset]
		line = bytearray(raw[offset + 1:offset + 1 + stride])
		offset += 1 + stride
		unfilter(filter_type, line, previous, channels)
		previous = line
		rows.append([to_rgb(line, x * channels, color_type, palette) for x in range(width)])
	return width, height, rows


def unfilter(filter_type, line, previous, bpp):
	"""Reverses a PNG scanline filter in place; bpp is the number of bytes per pixel."""
	for i in range(len(line)):
		left = line[i - bpp] if i >= bpp else 0
		up = previous[i]
		upper_left = previous[i - bpp] if i >= bpp else 0
		if filter_type == 1:
			line[i] = (line[i] + left) & 255
		elif filter_type == 2:
			line[i] = (line[i] + up) & 255
		elif filter_type == 3:
			line[i] = (line[i] + (left + up) // 2) & 255
		elif filter_type == 4:
			line[i] = (line[i] + paeth(left, up, upper_left)) & 255


def paeth(a, b, c):
	"""The Paeth predictor of PNG filter type 4."""
	p = a + b - c
	pa, pb, pc = abs(p - a), abs(p - b), abs(p - c)
	if pa <= pb and pa <= pc:
		return a
	return b if pb <= pc else c


def to_rgb(line, i, color_type, palette):
	"""Returns the (r, g, b) of the pixel that starts at byte i of a decoded scanline."""
	if color_type == 0 or color_type == 4:
		return (line[i], line[i], line[i])
	if color_type == 3:
		return palette[line[i]]
	return (line[i], line[i + 1], line[i + 2])


def background_of(rows, width, height):
	"""Returns the most common colour of a picture."""
	counts = {}
	for y in range(height):
		for x in range(width):
			counts[rows[y][x]] = counts.get(rows[y][x], 0) + 1
	return max(counts, key=counts.get)


def ink_box(rows, width, height, background):
	"""Returns (left, top, right, bottom, count) of the pixels that differ from the background, or None."""
	left, top, right, bottom, count = width, height, -1, -1, 0
	for y in range(height):
		for x in range(width):
			p = rows[y][x]
			if max(abs(p[0] - background[0]), abs(p[1] - background[1]), abs(p[2] - background[2])) > INK_THRESHOLD:
				left, top, right, bottom = min(left, x), min(top, y), max(right, x), max(bottom, y)
				count += 1
	if count == 0:
		return None
	return left, top, right, bottom, count


def report(name, passed, text, counted=True):
	"""Prints one check and returns whether it counts as a failure."""
	status = "ok" if passed else "DIFFERENT"
	note = "" if counted else " (not counted)"
	print("%-13s %s%s: %s" % (name, status, note, text))
	return counted and not passed


def main():
	args = sys.argv[1:]
	if len(args) == 2 and args[0] == "--distinct-colours":
		width, height, rows = read_png(args[1])
		colours = len({p for row in rows for p in row})
		print("%s: %dx%d, %d distinct colours" % (args[1], width, height, colours))
		sys.exit(0 if colours > 1 else 1)
	tolerance = DEFAULT_TOLERANCE
	require_same_size = False
	paths = []
	while args:
		arg = args.pop(0)
		if arg == "--tolerance":
			tolerance = int(args.pop(0))
		elif arg == "--require-same-size":
			require_same_size = True
		else:
			paths.append(arg)
	if len(paths) != 2:
		sys.exit(__doc__)
	ref_w, ref_h, ref_rows = read_png(paths[0])
	act_w, act_h, act_rows = read_png(paths[1])
	failed = False

	failed |= report("client-size", (ref_w, ref_h) == (act_w, act_h),
		"reference %dx%d, actual %dx%d" % (ref_w, ref_h, act_w, act_h), require_same_size)

	width, height = min(ref_w, act_w), min(ref_h, act_h)
	ref_bg = background_of(ref_rows, width, height)
	act_bg = background_of(act_rows, width, height)
	failed |= report("background", max(abs(a - b) for a, b in zip(ref_bg, act_bg)) <= INK_THRESHOLD,
		"reference %s, actual %s" % (ref_bg, act_bg))

	ref_box = ink_box(ref_rows, width, height, ref_bg)
	act_box = ink_box(act_rows, width, height, act_bg)
	failed |= report("ink-present", ref_box is not None and act_box is not None,
		"reference %s ink pixels, actual %s ink pixels in the %dx%d area both cover" % (
			ref_box[4] if ref_box else 0, act_box[4] if act_box else 0, width, height))
	if ref_box is not None and act_box is not None:
		dx, dy = act_box[0] - ref_box[0], act_box[1] - ref_box[1]
		failed |= report("ink-position", abs(dx) <= tolerance and abs(dy) <= tolerance,
			"ink starts at (%d, %d) in the reference and (%d, %d) in the actual picture; difference (%d, %d), tolerance %d" % (
				ref_box[0], ref_box[1], act_box[0], act_box[1], dx, dy, tolerance))
	else:
		failed = True
	sys.exit(1 if failed else 0)


if __name__ == "__main__":
	main()
