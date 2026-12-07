#!/usr/bin/env python3
"""Assembles the Dnvlf.WindowsDesktop.App shared framework from the output of a LibreWPF.Sdk app.

usage: make-framework.py <app-output-dir> <app-name> <framework-dir> <framework-name>

Copies every runtime asset the app's deps.json lists (managed assemblies, satellite assemblies and native
libraries) from the app output folder into <framework-dir>, together with the Win32 stand-in libraries
(*.dll.so), the license and notice files, and the LibreWPF folder, and links the natives that are loaded
by bare name into the "dlopen" folder. Then it writes
<framework-name>.deps.json (the assets of every package in the app's closure, in the shape of
Microsoft.NETCore.App.deps.json) and <framework-name>.runtimeconfig.json (framework reference to
Microsoft.NETCore.App). The app's own entry is left out. Python standard library only.
"""
import glob
import json
import os
import shutil
import sys

NETCORE_FRAMEWORK = "Microsoft.NETCore.App"
NETCORE_VERSION = "10.0.0"
TFM = "net10.0"
SKIPPED_NATIVE_SUFFIXES = (".a",)
EXTRA_FILE_PATTERNS = ("*.dll.so", "LICENSE*", "NOTICE*")
EXTRA_DIRECTORIES = ("LibreWPF",)
# ProGPU loads these with a bare-name dlopen, which only searches LD_LIBRARY_PATH and the system folders,
# not the folders of the deps.json. "dnvlf run" puts BARE_NAME_FOLDER on LD_LIBRARY_PATH; it holds only
# links to these files, so other libraries of the framework folder (such as the bundled libglfw) stay hidden.
BARE_NAME_FOLDER = "dlopen"
BARE_NAME_NATIVES = ("libwgpu_native.so",)


def main():
	app_out, app_name, fw_dir, fw_name = sys.argv[1:5]
	with open(os.path.join(app_out, app_name + ".deps.json")) as f:
		app = json.load(f)

	os.makedirs(fw_dir, exist_ok=True)
	copied = {}
	deps = {"runtimeTarget": app["runtimeTarget"], "compilationOptions": {}, "targets": {}, "libraries": {}}
	for target_name, target in app["targets"].items():
		new_target = {}
		for lib_name, lib in target.items():
			if lib_name.split("/")[0] == app_name:
				continue
			new_lib = {}
			for kind in ("runtime", "native", "resources"):
				assets = {}
				for path, info in lib.get(kind, {}).items():
					if path.endswith(SKIPPED_NATIVE_SUFFIXES):
						continue
					flat = flatten(path, kind, info)
					if flat in copied and copied[flat] != path:
						sys.exit("two assets flatten to %s: %s and %s" % (flat, copied[flat], path))
					copied[flat] = path
					assets[flat] = info
				if assets:
					new_lib[kind] = assets
			new_target[lib_name] = new_lib
		deps["targets"][target_name] = new_target
	for lib_name in app["libraries"]:
		if lib_name.split("/")[0] != app_name:
			deps["libraries"][lib_name] = {"type": "runtimepack", "serviceable": False, "sha512": ""}

	for flat in copied:
		src = os.path.join(app_out, flat)
		if not os.path.isfile(src):
			sys.exit("asset %s of the app's deps.json is not in %s" % (flat, app_out))
		os.makedirs(os.path.dirname(os.path.join(fw_dir, flat)), exist_ok=True)
		shutil.copy2(src, os.path.join(fw_dir, flat))
	for pattern in EXTRA_FILE_PATTERNS:
		for src in glob.glob(os.path.join(app_out, pattern)):
			shutil.copy2(src, fw_dir)
	for name in EXTRA_DIRECTORIES:
		if os.path.isdir(os.path.join(app_out, name)):
			shutil.copytree(os.path.join(app_out, name), os.path.join(fw_dir, name), dirs_exist_ok=True)

	os.makedirs(os.path.join(fw_dir, BARE_NAME_FOLDER), exist_ok=True)
	for name in BARE_NAME_NATIVES:
		link = os.path.join(fw_dir, BARE_NAME_FOLDER, name)
		if os.path.lexists(link):
			os.remove(link)
		os.symlink(os.path.join("..", name), link)

	with open(os.path.join(fw_dir, fw_name + ".deps.json"), "w") as f:
		json.dump(deps, f, indent=2)
	runtimeconfig = {"runtimeOptions": {"tfm": TFM, "framework": {"name": NETCORE_FRAMEWORK, "version": NETCORE_VERSION}}}
	with open(os.path.join(fw_dir, fw_name + ".runtimeconfig.json"), "w") as f:
		json.dump(runtimeconfig, f, indent=2)
	print("%s: %d assets" % (fw_name, len(copied)))


def flatten(path, kind, info):
	"""Returns where an asset lives in the framework folder: the app output folder is flat, except for the
	satellite assemblies, which sit in a folder named after their culture."""
	if kind == "resources":
		return info["locale"] + "/" + os.path.basename(path)
	return os.path.basename(path)


main()
