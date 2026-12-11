using System;
using System.IO;
using Microsoft.Win32;

namespace FileDialogs
{
    /// <summary>
    /// Checks, under "dnvlf run", that WPF's file dialogs go to the desktop portal (portal-sim.py from
    /// run-filedialogs.sh) with what the app set, and return its answer: an Open dialog with a filter, a
    /// FilterIndex and an initial folder, a cancelled Open, and a Save dialog whose answer gets DefaultExt. Prints one CHECK line per check and exits with the number of failed checks.
    /// The portal's log is checked by run-filedialogs.sh.
    /// </summary>
    internal static class Program
    {
        /// <summary>Checks that failed.</summary>
        private static int failures;

        [STAThread]
        private static int Main(string[] args)
        {
            string folder = args[0];
            OpenFileDialog open = new OpenFileDialog
            {
                Title = "Import profile",
                Filter = "Profiles (*.ezi)|*.ezi|CSV files (*.csv)|*.csv|All files (*.*)|*.*",
                FilterIndex = 2,
                InitialDirectory = folder,
            };
            bool? opened = open.ShowDialog();
            Check("Open returns the portal's file", opened == true && open.FileName == Path.Combine(folder, "picked.csv"), opened + " " + open.FileName);

            bool? cancelled = new OpenFileDialog { Title = "Cancel me" }.ShowDialog();
            Check("a cancelled dialog returns false", cancelled == false, cancelled + "");

            SaveFileDialog save = new SaveFileDialog { Title = "Export", DefaultExt = "csv", FileName = "report", Filter = "CSV files|*.csv" };
            bool? saved = save.ShowDialog();
            Check("Save adds DefaultExt to a name without one", saved == true && save.FileName == Path.Combine(folder, "saved.csv"), saved + " " + save.FileName);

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
