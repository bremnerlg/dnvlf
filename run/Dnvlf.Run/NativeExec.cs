using System.Runtime.InteropServices;

namespace Dnvlf.Run;

/// <summary>The execve system call, which replaces this process with another program.</summary>
internal static class NativeExec
{
    /// <summary>
    /// execve(2). Returns only when it failed, with -1; the reason is in Marshal.GetLastPInvokeError().
    /// </summary>
    /// <param name="path">Path of the program.</param>
    /// <param name="argv">Arguments including argument 0, ended by a null element.</param>
    /// <param name="envp">Environment as NAME=value strings, ended by a null element.</param>
    [DllImport("libc", EntryPoint = "execve", SetLastError = true)]
    public static extern int Execve(
        [MarshalAs(UnmanagedType.LPUTF8Str)] string path,
        [MarshalAs(UnmanagedType.LPArray, ArraySubType = UnmanagedType.LPStr)] string[] argv,
        [MarshalAs(UnmanagedType.LPArray, ArraySubType = UnmanagedType.LPStr)] string[] envp);
}
