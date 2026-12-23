using System;
using System.IO;
using System.Threading;

namespace RevitIntelligentChat.Core.Updates
{
    /// <summary>
    /// The folders of downloaded updates: <c>Updates\&lt;year&gt;\&lt;id&gt;</c> with the installer and the updater program.
    /// The updater runs from its folder until Windows Installer ends, so a folder whose program can be deleted is no longer needed.
    /// </summary>
    internal static class RevitUpdateFiles
    {
        public const string Updater = "RevitIntelligentChat.Updater.exe";

        public static string Root(int year) => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "RevitIntelligentChat", "Updates", year.ToString());

        /// <summary>Runs <paramref name="stage"/> while no other Revit of this year removes folders. Everything has to happen on the calling thread.</summary>
        public static void Stage(int year, Action stage)
        {
            using (var gate = Gate(year))
            {
                Enter(gate, Timeout.Infinite);
                try
                {
                    stage();
                }
                finally
                {
                    gate.ReleaseMutex();
                }
            }
        }

        /// <summary>Removes the folders of finished updates. Does nothing while an update is being prepared.</summary>
        public static void RemoveFinished(int year)
        {
            using (var gate = Gate(year))
            {
                if (!Enter(gate, 0))
                    return;
                try
                {
                    RemoveFinished(Root(year));
                }
                finally
                {
                    gate.ReleaseMutex();
                }
            }
        }

        internal static void RemoveFinished(string root)
        {
            if (!Directory.Exists(root))
                return;
            foreach (var folder in Directory.GetDirectories(root))
            {
                try
                {
                    // First the program: while it runs, Windows refuses, and the installer next to it stays.
                    File.Delete(Path.Combine(folder, Updater));
                    Directory.Delete(folder, true);
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    // This update still waits for Revit or for Windows Installer. The next start of Revit tries again.
                }
            }
        }

        private static Mutex Gate(int year) => new Mutex(false, "Local\\RevitIntelligentChat.UpdateFiles." + year);

        private static bool Enter(Mutex gate, int milliseconds)
        {
            try
            {
                return gate.WaitOne(milliseconds);
            }
            catch (AbandonedMutexException)
            {
                return true; // the other Revit ended in the middle; the mutex is ours now
            }
        }
    }
}
