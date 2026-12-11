using System;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using InTheHand.Net;
using InTheHand.Net.Bluetooth;
using InTheHand.Net.Sockets;

namespace BluetoothSpp
{
    /// <summary>
    /// Checks, under "dnvlf run", that 32feet.NET reaches BlueZ as an app written for Windows uses it: the
    /// radio, an inquiry, pairing with a wrong and the right PIN, a Serial Port Profile connection that
    /// exchanges data, and BluetoothAPIs.dll!BluetoothRemoveDevice. Run against tests/run/bluez-sim.py by
    /// run-bluetooth.sh. Prints one CHECK line per check and exits with the number of failed checks.
    /// </summary>
    internal static class Program
    {
        /// <summary>Address and name of the simulated device, and its PIN.</summary>
        private const string SimAddress = "11:22:33:44:55:66", SimName = "Sim Pod", SimPin = "1234";

        /// <summary>Win32 error of an unknown device.</summary>
        private const uint ErrorNotFound = 1168;

        /// <summary>Checks that failed.</summary>
        private static int failures;

        [DllImport("BluetoothAPIs.dll", SetLastError = true)]
        private static extern uint BluetoothRemoveDevice(ref ulong address);

        private static int Main()
        {
            BluetoothRadio radio = BluetoothRadio.PrimaryRadio;
            Check("PrimaryRadio is the adapter", radio != null && radio.LocalAddress.ToString("C") == "00:AA:01:00:00:01"
                && radio.Mode == RadioMode.Connectable, radio == null ? "null" : radio.LocalAddress.ToString("C") + " " + radio.Mode);

            BluetoothAddress address = BluetoothAddress.Parse(SimAddress);
            BluetoothClient client = new BluetoothClient { InquiryLength = TimeSpan.FromSeconds(1) };
            BluetoothDeviceInfo[] found = client.DiscoverDevicesInRange();
            Check("DiscoverDevicesInRange finds the device by name",
                found.Any(device => device.DeviceAddress == address && device.DeviceName == SimName),
                string.Join(", ", found.Select(device => device.DeviceAddress.ToString("C") + " " + device.DeviceName)));

            BluetoothDeviceInfo info = new BluetoothDeviceInfo(address);
            Check("not paired at first", !info.Authenticated, "");
            Check("PairRequest with a wrong PIN fails", !BluetoothSecurity.PairRequest(address, "0000"), "");
            Check("PairRequest with the right PIN pairs", BluetoothSecurity.PairRequest(address, SimPin), "");
            info.Refresh();
            Check("Authenticated after Refresh", info.Authenticated, "");

            client.Connect(address, BluetoothService.SerialPort);
            Check("Connect to the Serial Port Profile", client.Connected, "");
            using (NetworkStream stream = client.GetStream())
            using (StreamReader reader = new StreamReader(stream))
            using (StreamWriter writer = new StreamWriter(stream) { AutoFlush = true, NewLine = "\n" })
            {
                stream.ReadTimeout = 5000;
                writer.WriteLine("ping");
                string answer = reader.ReadLine();
                Check("data both ways over RFCOMM", answer == "pong", answer ?? "no answer");
            }
            client.Close();

            ulong raw = (ulong)address.ToInt64();
            uint removed = BluetoothRemoveDevice(ref raw);
            uint again = BluetoothRemoveDevice(ref raw);
            Check("BluetoothRemoveDevice removes the device, then reports it unknown", removed == 0 && again == ErrorNotFound,
                removed + " then " + again);

            Console.WriteLine("RESULT failures=" + failures);
            return failures;
        }

        /// <summary>Prints a check and counts a failure.</summary>
        private static void Check(string name, bool passed, string detail)
        {
            Console.WriteLine("CHECK " + (passed ? "pass" : "FAIL") + " " + name + (detail.Length > 0 ? " [" + detail + "]" : ""));
            failures += passed ? 0 : 1;
        }
    }
}
