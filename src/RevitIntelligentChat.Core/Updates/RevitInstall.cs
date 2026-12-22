using System;
using System.IO;

namespace RevitIntelligentChat.Core.Updates
{
    /// <summary>Names and folders of the two MSI packages: for the current user and for all users. Shared with the updater program.</summary>
    internal static class RevitInstall
    {
        public static string PackageName(Version version, int year, bool allUsers) =>
            $"RevitIntelligentChat-{version}-R{year % 100:D2}{(allUsers ? "-AllUsers" : "")}.msi";

        public static string ProductName(int year, bool allUsers) =>
            "RevitIntelligentChat for Revit " + year + (allUsers ? " (all users)" : "");

        public static string PluginPath(int year, bool allUsers) => Path.Combine(Environment.GetFolderPath(Root(year, allUsers)),
            "Autodesk", "Revit", "Addins", year.ToString(), "RevitIntelligentChat", "RevitIntelligentChat.dll");

        // Revit 2027 reads all-users manifests from Program Files and ignores ProgramData.
        internal static Environment.SpecialFolder Root(int year, bool allUsers) =>
            !allUsers ? Environment.SpecialFolder.ApplicationData :
            year >= 2027 ? Environment.SpecialFolder.ProgramFiles : Environment.SpecialFolder.CommonApplicationData;
    }
}
