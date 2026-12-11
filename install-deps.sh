#!/usr/bin/env bash
# Installs the system packages that install.sh and "dnvlf run" need, with the distribution's package
# manager. Supported: Arch Linux and its derivatives (pacman), Debian and its derivatives (apt).
#   - install.sh needs git, curl, python3, a C compiler, ICU and the libraries of the .NET runtime,
#   - "dnvlf run" needs GLFW, the Vulkan loader, a Vulkan driver, fontconfig and a fallback font.
#   - Bluetooth in "dnvlf run" talks to BlueZ (bluetoothd), whose service is enabled where systemd runs.
# The user who ran the script joins the group that owns serial ports (uucp on Arch, dialout on Debian):
# Windows lets every user open COM ports, Linux only members of that group.
# A Vulkan driver is installed only when none is present; it is chosen by the vendor of the GPU. Without a
# GPU on the PCI bus (containers, virtual machines) it is the software renderer, lavapipe.
# The script runs itself again with sudo when it is not run as root.
set -euo pipefail

ARCH_PACKAGES="git curl python gcc icu openssl zlib fontconfig ttf-dejavu glfw vulkan-icd-loader bluez"
DEBIAN_PACKAGES="git curl ca-certificates python3 build-essential libicu-dev libssl3 zlib1g fontconfig fonts-dejavu libglfw3 libvulkan1 bluez"

step() { printf '\n==> %s\n' "$*"; }

if [ "$(id -u)" -ne 0 ]; then
	exec sudo "$0" "$@"
fi

. /etc/os-release
family=
for id in ${ID:-} ${ID_LIKE:-}; do
	case "$id" in
		arch) family=arch; break ;;
		debian|ubuntu) family=debian; break ;;
	esac
done
if [ -z "$family" ]; then
	echo "Unsupported distribution: ${PRETTY_NAME:-unknown}. Install the equivalents of these packages:" >&2
	echo "  Arch:   $ARCH_PACKAGES" >&2
	echo "  Debian: $DEBIAN_PACKAGES" >&2
	echo "and a Vulkan driver for your GPU." >&2
	exit 1
fi

# has_vulkan_driver: true when a Vulkan driver (an ICD manifest) is installed.
has_vulkan_driver() {
	local manifest
	for manifest in /usr/share/vulkan/icd.d/*.json /etc/vulkan/icd.d/*.json; do
		[ -e "$manifest" ] && return 0
	done
	return 1
}

# gpu_vendors: the vendors of the display controllers, from the PCI vendor IDs in sysfs.
gpu_vendors() {
	local device
	for device in /sys/bus/pci/devices/*; do
		[ -e "$device/class" ] || continue
		case "$(cat "$device/class")" in
			0x03*) ;;
			*) continue ;;
		esac
		case "$(cat "$device/vendor")" in
			0x1002) echo amd ;;
			0x8086) echo intel ;;
			0x10de) echo nvidia ;;
		esac
	done | sort -u
}

driver_packages=
vendors=$(gpu_vendors)
if [ -z "$vendors" ]; then
	# No GPU on the PCI bus, as in a container or a virtual machine (Hyper-V shows its display on VMBus):
	# the Mesa software renderer (lavapipe), whatever other Vulkan drivers are installed, since none of
	# them has a device to drive.
	case "$family" in
		arch) driver_packages=vulkan-swrast ;;
		debian) driver_packages=mesa-vulkan-drivers ;;
	esac
elif has_vulkan_driver; then
	echo "A Vulkan driver is installed."
else
	for vendor in $vendors; do
		case "$family/$vendor" in
			arch/amd) driver_packages="$driver_packages vulkan-radeon" ;;
			arch/intel) driver_packages="$driver_packages vulkan-intel" ;;
			debian/amd|debian/intel) driver_packages="$driver_packages mesa-vulkan-drivers" ;;
			*/nvidia) echo "NVIDIA GPU: install the NVIDIA driver of your distribution for Vulkan." ;;
		esac
	done
fi

case "$family" in
	arch)
		step "Installing with pacman"
		# A fresh system or container may have no package database for the extra repository yet. Arch
		# supports syncing the database only together with a full upgrade, never alone.
		if [ ! -e /var/lib/pacman/sync/extra.db ]; then
			pacman -Syu --noconfirm
		fi
		pacman -S --needed --noconfirm $ARCH_PACKAGES $driver_packages
		;;
	debian)
		step "Installing with apt"
		apt-get update
		DEBIAN_FRONTEND=noninteractive apt-get install -y --no-install-recommends $DEBIAN_PACKAGES $driver_packages
		;;
esac

if command -v systemctl >/dev/null && [ -d /run/systemd/system ]; then
	step "Enabling the Bluetooth service"
	systemctl enable --now bluetooth.service || echo "bluetooth.service did not start; Bluetooth apps will report no adapter."
fi

case "$family" in
	arch) serial_group=uucp ;;
	debian) serial_group=dialout ;;
esac
user=${SUDO_USER:-}
if [ -n "$user" ] && [ "$user" != root ] && ! id -nG "$user" | tr ' ' '\n' | grep -qx "$serial_group"; then
	step "Adding $user to the $serial_group group, which may open serial ports"
	usermod -aG "$serial_group" "$user"
	echo "Log out and in again for the group to apply."
fi

step "Done"
echo "Run ./install.sh as your own user, without sudo."
