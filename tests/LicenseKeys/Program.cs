using System;
using System.ComponentModel;

namespace LicenseKeys
{
    /// <summary>
    /// Checks, under "dnvlf run", that a licence key the .NET Framework license compiler stored in the exe's
    /// ".licenses" resource (written by make-licenses.py in run-licensekeys.sh) reaches the runtime licence
    /// context, as licensed components such as DevExpress read it. Prints one CHECK line and exits with the
    /// number of failed checks.
    /// </summary>
    internal static class Program
    {
        /// <summary>The key run-licensekeys.sh stores for <see cref="Licensed"/>.</summary>
        private const string ExpectedKey = "dnvlf-licence-key";

        private static int Main()
        {
            string key = LicenseManager.CurrentContext.GetSavedLicenseKey(typeof(Licensed), null);
            bool passed = key == ExpectedKey;
            Console.WriteLine("CHECK " + (passed ? "pass" : "FAIL") + " saved licence key of " + typeof(Licensed).AssemblyQualifiedName + " [" + (key ?? "null") + "]");
            Console.WriteLine("RESULT failures=" + (passed ? 0 : 1));
            return passed ? 0 : 1;
        }
    }

    /// <summary>The licensed component.</summary>
    internal sealed class Licensed
    {
    }
}
