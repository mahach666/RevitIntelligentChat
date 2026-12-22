using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Threading;
using System.Windows.Forms;
using System.Xml.Linq;
using RevitIntelligentChat.Core.Updates;

namespace RevitIntelligentChat.Updater
{
    // Runs outside the add-in folder. Never closes Revit or installs silently.
    internal static class Program
    {
        // Older published MSIs lack the package default for replacing a differently versioned bridge.
        internal static string InstallerArguments(string path) => "/i \"" + path + "\" /norestart REINSTALLMODE=dmus";

        [STAThread]
        private static int Main(string[] args)
        {
            bool verify = args.Length == 6 && args[0] == "--verify";
            try
            {
                if (!verify && args.Length != 7) return 2;
                var scope = args[args.Length - 1];
                if (scope != "user" && scope != "machine") return 2;
                bool allUsers = scope == "machine";
                int year = int.Parse(args[1]);
                var target = Version.Parse(args[2]);
                if (year < 2020 || year > 2027 || target.Build < 0 || target.Revision >= 0) return 2;
                var name = RevitInstall.PackageName(target, year, allUsers);
                var path = verify ? Path.GetFullPath(args[4]) : Path.Combine(AppDomain.CurrentDomain.BaseDirectory, name);
                if (Path.GetFileName(path) != name) return 2;
                using (var gate = new Mutex(false, "Local\\RevitIntelligentChat.Update." + year))
                {
                    if (!verify && !gate.WaitOne(0)) throw new InvalidOperationException("An update is already pending.");
                    using (var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                    {
                        using (var sha = SHA256.Create())
                            if (!string.Equals(BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", ""), args[3], StringComparison.OrdinalIgnoreCase))
                                throw new InvalidDataException("Invalid installer checksum.");
                        VerifyPackage(path, year, target, allUsers);
                        if (verify) return 0;

                        var current = Version.Parse(args[4]);
                        if (target <= current) return 2;
                        using (var parent = Process.GetProcessById(int.Parse(args[0])))
                        {
                            if (!string.Equals(parent.ProcessName, "Revit", StringComparison.OrdinalIgnoreCase) ||
                                parent.StartTime.ToUniversalTime().Ticks != long.Parse(args[5])) return 2;
                            parent.WaitForExit();
                        }
                        var dll = RevitInstall.PluginPath(year, allUsers);
                        if (!File.Exists(dll) || AssemblyName.GetAssemblyName(dll).Version != current) return 3;
                        using (var self = Process.GetCurrentProcess())
                            foreach (var instance in Process.GetProcessesByName("Revit"))
                                using (instance)
                                    if (instance.SessionId == self.SessionId && !instance.HasExited &&
                                        instance.MainModule.FileVersionInfo.FileMajorPart == year % 100)
                                        throw new InvalidOperationException($"Close all Revit {year} windows and request the update again.");

                        using (var installer = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "msiexec.exe"),
                            InstallerArguments(path)) { UseShellExecute = false }))
                        {
                            installer.WaitForExit();
                            if (installer.ExitCode != 0 && installer.ExitCode != 1602 && installer.ExitCode != 3010)
                                throw new InvalidOperationException($"Windows Installer returned {installer.ExitCode}.");
                        }
                    }
                }
                return 0;
            }
            catch (Exception ex)
            {
                if (!verify) MessageBox.Show(ex.Message, "RevitIntelligentChat", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return 1;
            }
        }

        private static void VerifyPackage(string path, int year, Version target, bool allUsers)
        {
            dynamic wi = Activator.CreateInstance(Type.GetTypeFromProgID("WindowsInstaller.Installer", true));
            dynamic db = wi.OpenDatabase(path, 0);
            dynamic query = db.OpenView("SELECT `Property`, `Value` FROM `Property`");
            query.Execute();
            string product = null, version = null, upgrade = null;
            dynamic row;
            while ((row = query.Fetch()) != null)
            {
                string property = row.StringData[1];
                if (property == "ProductName") product = row.StringData[2];
                if (property == "ProductVersion") version = row.StringData[2];
                if (property == "UpgradeCode") upgrade = row.StringData[2];
            }
            query.Close();
            using (var xml = typeof(Program).Assembly.GetManifestResourceStream("Installer.xml"))
            {
                var family = XDocument.Load(xml).Descendants(allUsers ? "MachineUpgradeCode" : "UpgradeCode")
                    .Single(x => (string)x.Attribute("Condition") == $"'$(RevitYear)' == '{year}'").Value;
                if (product != RevitInstall.ProductName(year, allUsers) || version != target.ToString() ||
                    !Guid.TryParse(upgrade, out var actual) || actual != Guid.Parse(family))
                    throw new InvalidDataException("The installer does not match the approved Revit version or product.");
            }
        }
    }
}
