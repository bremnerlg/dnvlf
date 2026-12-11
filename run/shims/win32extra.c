/*
 * win32extra.c - Win32 functions that the stand-in libraries of LibreWPF.Sdk (ProGPU.Wpf.Sdk.Win32Compat.c)
 * do not implement and that WPF applications and their control libraries call.
 *
 * install.sh links this file and LibreWPF's source into one library, win32compat.so, and links every
 * stand-in name (user32.dll.so, kernel32.dll.so and the others) to it, so it is mapped once. A
 * function that LibreWPF also defines fails the link as a duplicate symbol, which is the signal to remove it
 * here. The few that this file replaces (GetCursorPos, GetMonitorInfo, GetWindowRect, GetClientRect)
 * install.sh compiles from LibreWPF's source under a "librewpf_" name, and the replacements fall back to them.
 *
 * Each function returns what Windows returns on a desktop with one monitor, the default settings and no
 * window of another process: a documented default where Windows has one, otherwise the documented failure
 * value. The functions without a Windows default write one line to stderr the first time they are called,
 * so that a gap is visible in the output of "dnvlf run" instead of silent.
 *
 * Build:
 *   cc -c -fPIC -O2 -fvisibility=hidden -DGetCursorPos=librewpf_GetCursorPos \
 *     -DGetMonitorInfo=librewpf_GetMonitorInfo -DGetWindowRect=librewpf_GetWindowRect \
 *     -DGetClientRect=librewpf_GetClientRect -o librewpf.o ProGPU.Wpf.Sdk.Win32Compat.c
 *   cc -shared -fPIC -O2 -fvisibility=hidden -o user32.dll.so librewpf.o win32extra.c
 */
#include <stdint.h>
#include <sys/ioctl.h>
#include <termios.h>
#include <stdio.h>
#include <string.h>
#include <time.h>
#include <unistd.h>

#define EXPORT __attribute__((visibility("default")))

typedef intptr_t handle_t;

/* Windows defaults (SystemParametersInfo and GetDeviceCaps on a default desktop). */
#define DOUBLE_CLICK_TIME_MS 500
#define DEFAULT_DPI 96
/* The single monitor handle of LibreWPF's MonitorFromWindow and MonitorFromRect. */
#define PRIMARY_MONITOR 1
/* The handle Windows gives the desktop window. */
#define DESKTOP_WINDOW 0x10010
/* MessageBox result IDOK. */
#define IDOK 1
/* HRESULT E_FAIL. */
#define E_FAIL ((int32_t)0x80004005)
/* GetMenuItemCount failure. */
#define MENU_ITEM_COUNT_FAILED (-1)

/* Defined by LibreWPF's stand-in source, which is linked into the same library. */
uint32_t GetCurrentThreadId(void);
uint32_t GetCurrentProcessId(void);

/* Writes "dnvlf: Win32 stand-in <name> ..." to stderr the first time the calling function runs. */
#define REPORT_ONCE(name, result) \
	do { \
		static int reported; \
		if (!reported) { \
			reported = 1; \
			fprintf(stderr, "dnvlf: Win32 stand-in %s returns %s\n", name, result); \
		} \
	} while (0)

/* A function with no Windows default: logs the first call and returns the failure value. */
#define FAILS(type, name, value, text) \
	EXPORT type name() { REPORT_ONCE(#name, text); return value; }

/* A function whose Windows result on a default desktop is a constant. */
#define CONSTANT(type, name, value) \
	EXPORT type name() { return value; }

/* user32: defaults */
CONSTANT(uint32_t, GetDoubleClickTime, DOUBLE_CLICK_TIME_MS)
CONSTANT(uint32_t, GetDpiForWindow, DEFAULT_DPI)
CONSTANT(handle_t, GetDesktopWindow, DESKTOP_WINDOW)
/* No key is down, no window is minimized or maximized. */
CONSTANT(int16_t, GetAsyncKeyState, 0)
CONSTANT(int32_t, IsIconic, 0)
CONSTANT(int32_t, IsZoomed, 0)
/* EnableWindow returns whether the window was disabled before. */
CONSTANT(int32_t, EnableWindow, 0)
/* No window of another process exists to be found. */
CONSTANT(handle_t, FindWindow, 0)
CONSTANT(handle_t, FindWindowA, 0)
CONSTANT(handle_t, FindWindowW, 0)
CONSTANT(handle_t, FindWindowEx, 0)
CONSTANT(handle_t, FindWindowExA, 0)
CONSTANT(handle_t, FindWindowExW, 0)
CONSTANT(handle_t, GetDlgItem, 0)
/* EnumThreadWindows: the callback is not called; the thread has no native windows. */
CONSTANT(int32_t, EnumThreadWindows, 1)
/* Requests to the window manager that succeed without an effect. */
CONSTANT(int32_t, RedrawWindow, 1)
CONSTANT(int32_t, SetForegroundWindow, 1)
CONSTANT(int32_t, SetWindowPlacement, 1)
CONSTANT(int32_t, UpdateLayeredWindow, 1)
CONSTANT(int32_t, FillRect, 1)
CONSTANT(int32_t, UnhookWinEvent, 1)

EXPORT handle_t GetAncestor(handle_t window, uint32_t flags)
{
	(void)flags;
	return window;
}

EXPORT handle_t GetLastActivePopup(handle_t window)
{
	return window;
}

EXPORT uint32_t GetWindowThreadProcessId(handle_t window, uint32_t *process_id)
{
	(void)window;
	if (process_id)
		*process_id = GetCurrentProcessId();
	return GetCurrentThreadId();
}

EXPORT int32_t GetMessageTime(void)
{
	struct timespec now;

	clock_gettime(CLOCK_MONOTONIC, &now);
	return (int32_t)(now.tv_sec * 1000 + now.tv_nsec / 1000000);
}

/* user32: no Windows default */
FAILS(int32_t, MessageBox, IDOK, "IDOK without showing the message")
FAILS(int32_t, MessageBoxA, IDOK, "IDOK without showing the message")
FAILS(int32_t, MessageBoxW, IDOK, "IDOK without showing the message")
FAILS(int32_t, GetMenuItemCount, MENU_ITEM_COUNT_FAILED, "-1")
FAILS(int32_t, GetWindowInfo, 0, "FALSE")
FAILS(int32_t, GetClassInfo, 0, "FALSE")
FAILS(int32_t, GetClassInfoA, 0, "FALSE")
FAILS(int32_t, GetClassInfoW, 0, "FALSE")
FAILS(handle_t, GetDCEx, 0, "NULL")
FAILS(handle_t, LoadImage, 0, "NULL")
FAILS(handle_t, LoadImageA, 0, "NULL")
FAILS(handle_t, LoadImageW, 0, "NULL")
FAILS(uint16_t, RegisterClass, 0, "0")
FAILS(uint16_t, RegisterClassA, 0, "0")
FAILS(uint16_t, RegisterClassW, 0, "0")
FAILS(handle_t, SetWinEventHook, 0, "NULL")
FAILS(int32_t, SetCursorPos, 0, "FALSE")
FAILS(int32_t, SetWindowCompositionAttribute, 0, "FALSE")
FAILS(int32_t, SystemParametersInfoForDpi, 0, "FALSE")
FAILS(int32_t, TrackPopupMenu, 0, "FALSE")
FAILS(int32_t, mouse_event, 0, "without an effect")

/* gdi32 */
FAILS(int32_t, BitBlt, 0, "FALSE")
FAILS(handle_t, CreateCompatibleDC, 0, "NULL")
FAILS(handle_t, CreateDIBSection, 0, "NULL")
FAILS(int32_t, DeleteDC, 0, "FALSE")
FAILS(int32_t, FillRgn, 0, "FALSE")
FAILS(int32_t, GdiAlphaBlend, 0, "FALSE")

/* kernel32 */
CONSTANT(int32_t, CloseHandle, 1)

EXPORT void RtlMoveMemory(void *destination, const void *source, size_t length)
{
	memmove(destination, source, length);
}

FAILS(handle_t, CreateFileMapping, 0, "NULL")
FAILS(handle_t, CreateFileMappingA, 0, "NULL")
FAILS(handle_t, CreateFileMappingW, 0, "NULL")
FAILS(handle_t, MapViewOfFile, 0, "NULL")
FAILS(int32_t, UnmapViewOfFile, 0, "FALSE")
/* EscapeCommFunction function numbers (winbase.h). */
#define SETXOFF 1
#define SETXON 2
#define SETRTS 3
#define CLRRTS 4
#define SETDTR 5
#define CLRDTR 6
#define SETBREAK 8
#define CLRBREAK 9

/*
 * EscapeCommFunction on a serial port's file descriptor (a SafeFileHandle on Linux holds one): modem lines
 * with TIOCMBIS/TIOCMBIC, break with TIOCSBRK/TIOCCBRK, XOFF/XON with tcflow. Returns FALSE with errno set
 * (read by Marshal.GetLastWin32Error) when the device refuses, and for RESETDEV, which Windows documents as
 * printer-only.
 */
EXPORT int32_t EscapeCommFunction(intptr_t handle, uint32_t function)
{
	int fd = (int)handle;
	int line;
	switch (function) {
	case SETRTS: line = TIOCM_RTS; return ioctl(fd, TIOCMBIS, &line) == 0;
	case CLRRTS: line = TIOCM_RTS; return ioctl(fd, TIOCMBIC, &line) == 0;
	case SETDTR: line = TIOCM_DTR; return ioctl(fd, TIOCMBIS, &line) == 0;
	case CLRDTR: line = TIOCM_DTR; return ioctl(fd, TIOCMBIC, &line) == 0;
	case SETBREAK: return ioctl(fd, TIOCSBRK) == 0;
	case CLRBREAK: return ioctl(fd, TIOCCBRK) == 0;
	case SETXOFF: return tcflow(fd, TCOOFF) == 0;
	case SETXON: return tcflow(fd, TCOON) == 0;
	default: return 0;
	}
}
FAILS(uint32_t, GetModuleFileName, 0, "0")
FAILS(uint32_t, GetModuleFileNameA, 0, "0")
FAILS(uint32_t, GetModuleFileNameW, 0, "0")

/* bluetoothapis: answered by managed code (BlueZ) through a function the startup hook sets. */
#define ERROR_NOT_FOUND 1168
typedef uint32_t (*remove_device_t)(uint64_t address);
static remove_device_t remove_device;

/* Called by the startup hook with the managed BluetoothRemoveDevice. */
EXPORT void dnvlf_set_bluetooth_remove_device(remove_device_t function)
{
	remove_device = function;
}

/* BluetoothRemoveDevice: forgets a paired device. ERROR_NOT_FOUND when it is unknown or nothing answers. */
EXPORT uint32_t BluetoothRemoveDevice(const uint64_t *address)
{
	if (!remove_device || !address) {
		REPORT_ONCE("BluetoothRemoveDevice", "ERROR_NOT_FOUND (no Bluetooth bridge)");
		return ERROR_NOT_FOUND;
	}
	return remove_device(*address & 0xFFFFFFFFFFFFull);
}

/*
 * user32 cursor and monitors: answered by managed code (LibreWPF's monitor service and WPF's mouse) through
 * functions the startup hook sets; until it has, LibreWPF's answers: the cursor at (0, 0), one monitor,
 * no monitor information.
 */
typedef struct { int32_t x, y; } point_t;
typedef struct { int32_t left, top, right, bottom; } rect_t;
/* MONITORINFO, then the device name of MONITORINFOEXA (char) or MONITORINFOEXW (UTF-16). */
typedef struct { uint32_t size; rect_t monitor; rect_t work; uint32_t flags; } monitor_info_t;
#define MONITOR_DEVICE_NAME_LENGTH 32
#define MONITOR_INFO_EX_A_SIZE (sizeof(monitor_info_t) + MONITOR_DEVICE_NAME_LENGTH)
#define MONITOR_INFO_EX_W_SIZE (sizeof(monitor_info_t) + 2 * MONITOR_DEVICE_NAME_LENGTH)
/* MonitorFromPoint flag MONITOR_DEFAULTTONULL. */
#define MONITOR_DEFAULT_TO_NULL 0

/* Each returns 0 when it has no answer. */
typedef int32_t (*cursor_position_t)(point_t *point);
typedef handle_t (*monitor_from_point_t)(int32_t x, int32_t y, uint32_t flags);
typedef int32_t (*monitor_rects_t)(handle_t monitor, rect_t *bounds, rect_t *work, uint32_t *flags, uint32_t *number);
static cursor_position_t cursor_position;
static monitor_from_point_t monitor_from_point;
static monitor_rects_t monitor_rects;

/* LibreWPF's definitions, renamed at compile time (see Build above). */
int32_t librewpf_GetCursorPos(point_t *point);
int32_t librewpf_GetMonitorInfo(handle_t monitor, void *info);

/* Called by the startup hook with the managed cursor and monitor functions. */
EXPORT void dnvlf_set_screen_functions(cursor_position_t cursor, monitor_from_point_t from_point, monitor_rects_t rects)
{
	cursor_position = cursor;
	monitor_from_point = from_point;
	monitor_rects = rects;
}

EXPORT int32_t GetCursorPos(point_t *point)
{
	if (point && cursor_position && cursor_position(point))
		return 1;
	return librewpf_GetCursorPos(point);
}

EXPORT handle_t MonitorFromPoint(point_t point, uint32_t flags)
{
	if (monitor_from_point)
		return monitor_from_point(point.x, point.y, flags);
	return flags == MONITOR_DEFAULT_TO_NULL && (point.x || point.y) ? 0 : PRIMARY_MONITOR;
}

/* Fills MONITORINFO, or MONITORINFOEXA/W with the device name "\\.\DISPLAYn" by cbSize, as Windows does. */
EXPORT int32_t GetMonitorInfo(handle_t monitor, void *info)
{
	monitor_info_t *result = info;
	uint32_t number = 0;
	if (!result || result->size < sizeof(monitor_info_t) || !monitor_rects
		|| !monitor_rects(monitor, &result->monitor, &result->work, &result->flags, &number))
		return librewpf_GetMonitorInfo(monitor, info);
	char name[MONITOR_DEVICE_NAME_LENGTH] = { 0 };
	snprintf(name, sizeof name, "\\\\.\\DISPLAY%u", number);
	char *after = (char *)info + sizeof(monitor_info_t);
	if (result->size == MONITOR_INFO_EX_W_SIZE) {
		uint16_t *wide = (uint16_t *)after;
		for (int i = 0; i < MONITOR_DEVICE_NAME_LENGTH; i++)
			wide[i] = (unsigned char)name[i];
	} else if (result->size == MONITOR_INFO_EX_A_SIZE) {
		memcpy(after, name, sizeof name);
	}
	return 1;
}
EXPORT int32_t GetMonitorInfoA(handle_t monitor, void *info) { return GetMonitorInfo(monitor, info); }
EXPORT int32_t GetMonitorInfoW(handle_t monitor, void *info) { return GetMonitorInfo(monitor, info); }

/*
 * GetWindowRect and GetClientRect. LibreWPF's stand-ins know only the windows passed to SetWindowPos and
 * answer an empty rectangle for the app's own WPF windows. The startup hook passes a function that answers
 * those from WPF in device pixels (client is nonzero for the client rectangle); it returns 0 for any other
 * handle, which then gets LibreWPF's answer.
 */
typedef int32_t (*window_rect_t)(handle_t window, rect_t *rect, int32_t client);
static window_rect_t window_rect;

/* LibreWPF's definitions, renamed at compile time (see Build above). */
int32_t librewpf_GetWindowRect(handle_t window, rect_t *rect);
int32_t librewpf_GetClientRect(handle_t window, rect_t *rect);

/* Called by the startup hook with the managed window-rectangle function. */
EXPORT void dnvlf_set_window_rect_function(window_rect_t function)
{
	window_rect = function;
}

EXPORT int32_t GetWindowRect(handle_t window, rect_t *rect)
{
	if (rect && window_rect && window_rect(window, rect, 0))
		return 1;
	return librewpf_GetWindowRect(window, rect);
}

EXPORT int32_t GetClientRect(handle_t window, rect_t *rect)
{
	if (rect && window_rect && window_rect(window, rect, 1))
		return 1;
	return librewpf_GetClientRect(window, rect);
}

/* dwmapi */
FAILS(int32_t, DwmGetWindowAttribute, E_FAIL, "E_FAIL")

/* shell32 */
FAILS(handle_t, ExtractAssociatedIcon, 0, "NULL")
FAILS(handle_t, ExtractAssociatedIconA, 0, "NULL")
FAILS(handle_t, ExtractAssociatedIconW, 0, "NULL")
FAILS(uint32_t, ExtractIconEx, 0, "0")
FAILS(uint32_t, ExtractIconExA, 0, "0")
FAILS(uint32_t, ExtractIconExW, 0, "0")
FAILS(handle_t, SHAppBarMessage, 0, "0")
FAILS(int32_t, SHGetStockIconInfo, E_FAIL, "E_FAIL")
