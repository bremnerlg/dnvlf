/*
 * haspabsent.c - stand-in for the HASP API dispatcher library (apidsp_darwin.dylib) that the managed
 * Aladdin.HASP wrapper in hasp_net_windows.dll selects on this platform.
 *
 * On Windows the dispatcher and vendor DLLs ship with the app, so a PC without a key gets
 * HASP_HASP_NOT_FOUND (7, HaspStatus.ContainerNotFound / HaspNotFound) from every login. Here neither the
 * dispatcher nor a key driver exists, so every call reports the same status: the application sees a PC
 * without a key and takes its own "no hardware key" path. The shim never reports success, never produces a
 * handle, and never writes to any output parameter.
 *
 * Build: cc -shared -fPIC -O2 -o libhaspabsent.so haspabsent.c
 */

/* HASP_HASP_NOT_FOUND from the Sentinel LDK status codes (HaspStatus.HaspNotFound in hasp_net_windows.dll). */
#define HASP_HASP_NOT_FOUND 7

#define HASP_ABSENT(name) int name() { return HASP_HASP_NOT_FOUND; }

HASP_ABSENT(hasp_login)
HASP_ABSENT(hasp_login_scope)
HASP_ABSENT(hasp_logout)
HASP_ABSENT(hasp_encrypt)
HASP_ABSENT(hasp_decrypt)
HASP_ABSENT(hasp_legacy_encrypt)
HASP_ABSENT(hasp_legacy_decrypt)
HASP_ABSENT(hasp_legacy_set_idletime)
HASP_ABSENT(hasp_legacy_set_rtc)
HASP_ABSENT(hasp_read)
HASP_ABSENT(hasp_write)
HASP_ABSENT(hasp_get_size)
HASP_ABSENT(hasp_get_rtc)
HASP_ABSENT(hasp_get_info)
HASP_ABSENT(hasp_get_sessioninfo)
HASP_ABSENT(hasp_get_version)
HASP_ABSENT(hasp_update)
HASP_ABSENT(hasp_transfer)
HASP_ABSENT(hasp_detach)
HASP_ABSENT(hasp_datetime_to_hasptime)
HASP_ABSENT(hasp_hasptime_to_datetime)

/* hasp_free releases an info string returned by hasp_get_info; none is ever returned, so there is nothing to free. */
void hasp_free() { }
