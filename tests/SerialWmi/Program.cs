using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Ports;
using System.Linq;
using System.Management;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace SerialWmi
{
    /// <summary>
    /// Checks, under "dnvlf run", that the Windows serial and WMI APIs a .NET Framework app uses reach Linux
    /// devices: port names, a Win32_PnPEntity query, device arrival and removal events, opening a COM port,
    /// DTR/RTS on a port without modem lines, data both ways and the Windows errors of a missing and a busy port.
    /// The ports are socat pseudo-terminal pairs named in DNVLF_COM_PORTS by run-serialwmi.sh:
    /// COM9 is one end of the first pair (looking like a CP210x), its other end is opened by path;
    /// COM10 appears when this program starts a second pair and disappears when it stops it.
    /// Prints one CHECK line per check and exits with the number of failed checks.
    /// </summary>
    internal static class Program
    {
        /// <summary>How long to wait for a device event.</summary>
        private const int EventTimeoutMilliseconds = 10000;

        /// <summary>EscapeCommFunction: set break, clear break, assert DTR.</summary>
        private const int SetBreak = 8, ClearBreak = 9, SetDtr = 5;

        /// <summary>kernel32's call that changes one line of a serial port.</summary>
        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool EscapeCommFunction(IntPtr handle, int function);

        /// <summary>Checks that failed.</summary>
        private static int failures;

        /// <param name="args">The folder of the pseudo-terminals.</param>
        private static int Main(string[] args)
        {
            string folder = args[0];
            string peer = Path.Combine(folder, "ttyB");

            string[] names = SerialPort.GetPortNames();
            Check("GetPortNames lists COM9", names.Contains("COM9"), string.Join(",", names));

            List<string> found = new List<string>();
            foreach (ManagementObject item in new ManagementObjectSearcher("Select * From Win32_PnPEntity WHERE Caption like '%(COM%'").Get().OfType<ManagementObject>())
            {
                found.Add(item["Name"] + " | " + item["Description"] + " | " + item["DeviceID"]);
            }
            Check("Win32_PnPEntity names the CP210x on COM9",
                found.Any(line => line.StartsWith("Silicon Labs CP210x USB to UART Bridge (COM9) | Silicon Labs CP210x USB to UART Bridge | USB\\VID_10C4&PID_EA60")),
                string.Join("; ", found));
            int matches = 0;
            using (ManagementObjectSearcher searcher = new ManagementObjectSearcher("SELECT Name, DeviceID FROM Win32_PnPEntity WHERE Name LIKE '%(COM9)' AND NOT DeviceID LIKE 'ACPI%'"))
            {
                foreach (ManagementBaseObject item in searcher.Get())
                {
                    matches++;
                }
            }
            Check("WHERE with AND, NOT and LIKE", matches == 1, matches + " matches");

            CheckHotplug(folder);
            CheckPort(peer);
            CheckEscapeCommFunction(peer);

            Console.WriteLine("RESULT failures=" + failures);
            return failures;
        }

        /// <summary>Watches for arrival and removal while a second pseudo-terminal pair comes and goes.</summary>
        private static void CheckHotplug(string folder)
        {
            ManualResetEventSlim arrived = new ManualResetEventSlim();
            ManualResetEventSlim removed = new ManualResetEventSlim();
            ManagementEventWatcher arrival = new ManagementEventWatcher(new WqlEventQuery("Select * FROM Win32_DeviceChangeEvent WHERE EventType = 2"));
            ManagementEventWatcher removal = new ManagementEventWatcher(new WqlEventQuery("Select * From Win32_DeviceChangeEvent WHERE EventType = 3"));
            ManagementEventWatcher creation = new ManagementEventWatcher(
                new WqlEventQuery("__InstanceCreationEvent", TimeSpan.FromSeconds(1), "TargetInstance ISA 'Win32_PnPEntity'"));
            string created = null;
            arrival.EventArrived += (sender, e) => arrived.Set();
            removal.EventArrived += (sender, e) => removed.Set();
            creation.EventArrived += (sender, e) => created = (string)((ManagementBaseObject)e.NewEvent["TargetInstance"])["Name"];
            arrival.Start();
            removal.Start();
            creation.Start();

            Process pair = Process.Start(new ProcessStartInfo("socat",
                "pty,raw,echo=0,link=" + Path.Combine(folder, "ttyC") + " pty,raw,echo=0,link=" + Path.Combine(folder, "ttyD"))
            { UseShellExecute = false });
            Check("arrival event (EventType 2)", arrived.Wait(EventTimeoutMilliseconds), "");
            Thread.Sleep(200);
            Check("__InstanceCreationEvent names COM10", created == "Communications Port (COM10)", created ?? "none");
            Check("COM10 listed after arrival", SerialPort.GetPortNames().Contains("COM10"), string.Join(",", SerialPort.GetPortNames()));
            Process.Start(new ProcessStartInfo("kill", pair.Id.ToString()) { UseShellExecute = false }).WaitForExit();
            Check("removal event (EventType 3)", removed.Wait(EventTimeoutMilliseconds), "");
            arrival.Stop();
            removal.Stop();
            creation.Stop();
        }

        /// <summary>Opens COM9, sets modem lines, exchanges data with the peer, and checks the Windows errors.</summary>
        private static void CheckPort(string peerPath)
        {
            using (SerialPort port = new SerialPort("COM9", 115200))
            using (SerialPort peer = new SerialPort(peerPath, 115200))
            {
                port.ReadTimeout = 3000;
                peer.ReadTimeout = 3000;
                port.Open();
                peer.Open();
                Check("PortName stays COM9 after Open", port.PortName == "COM9", port.PortName);
                bool lines = Try(() =>
                {
                    port.DtrEnable = true;
                    port.RtsEnable = true;
                    port.DtrEnable = false;
                    bool cts = port.CtsHolding;
                });
                Check("DTR, RTS and CTS on a port without modem lines", lines && !port.DtrEnable && port.RtsEnable, "");
                port.Write("ping\n");
                string line = peer.ReadLine();
                peer.Write("pong\n");
                string answer = port.ReadLine();
                Check("data both ways", line == "ping" && answer == "pong", line + "/" + answer);
                Check("Encoding 1258 for port text", Try(() => port.Encoding = Encoding.GetEncoding(1258)), "");

                Exception missing = Catch(() => new SerialPort("COM42").Open());
                Check("missing port: IOException as on Windows", missing is IOException && missing.Message == "The port 'COM42' does not exist.", Describe(missing));
                Exception busy = Catch(() => new SerialPort("COM9").Open());
                Check("busy port: UnauthorizedAccessException as on Windows",
                    busy is UnauthorizedAccessException && busy.Message == "Access to the port 'COM9' is denied.", Describe(busy));
            }
        }

        /// <summary>
        /// EscapeCommFunction on the file descriptor of a pseudo-terminal: break works, DTR fails with ENOTTY,
        /// as a driver without modem lines refuses it.
        /// </summary>
        private static void CheckEscapeCommFunction(string path)
        {
            using (FileStream stream = new FileStream(path, FileMode.Open, FileAccess.ReadWrite))
            {
                IntPtr handle = stream.SafeFileHandle.DangerousGetHandle();
                bool breakDone = EscapeCommFunction(handle, SetBreak) && EscapeCommFunction(handle, ClearBreak);
                bool dtrDone = EscapeCommFunction(handle, SetDtr);
                int error = Marshal.GetLastWin32Error();
                Check("EscapeCommFunction: break set and cleared, DTR refused on a pseudo-terminal",
                    breakDone && !dtrDone && error == 25, "break=" + breakDone + " dtr=" + dtrDone + " error=" + error);
            }
        }

        /// <summary>Prints a check and counts a failure.</summary>
        private static void Check(string name, bool passed, string detail)
        {
            Console.WriteLine("CHECK " + (passed ? "pass" : "FAIL") + " " + name + (detail.Length > 0 ? " [" + detail + "]" : ""));
            failures += passed ? 0 : 1;
        }

        /// <summary>Runs an action; false when it throws (the exception is printed).</summary>
        private static bool Try(Action action)
        {
            Exception e = Catch(action);
            if (e != null)
            {
                Console.WriteLine("  " + Describe(e));
            }
            return e == null;
        }

        /// <summary>Runs an action and returns what it threw, or null.</summary>
        private static Exception Catch(Action action)
        {
            try
            {
                action();
                return null;
            }
            catch (Exception e)
            {
                return e;
            }
        }

        /// <summary>Type and message of an exception.</summary>
        private static string Describe(Exception e)
        {
            return e == null ? "no exception" : e.GetType().Name + ": " + e.Message;
        }
    }
}
