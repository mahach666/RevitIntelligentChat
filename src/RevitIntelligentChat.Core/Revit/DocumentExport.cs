using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NetIntelligentChat.Core.Tools;

namespace RevitIntelligentChat.Core.Revit
{
    internal static class DocumentExport
    {
        // Revit treats null options as defaults. Never silently substitute them for a named setup.
        internal static T ResolveSetup<T>(string name, Func<string, T> lookup) where T : class, new()
        {
            if (string.IsNullOrWhiteSpace(name)) return new T();
            return lookup(name) ?? throw new ToolFailure("Export setup \"" + name +
                "\" is no longer available. Refresh list_export_setups and preview the export again.");
        }

        internal static bool RequiresPrintableView(string format) =>
            format is "pdf" or "dwg" or "dxf" or "dgn" or "dwf" or "dwfx" or "sat" or "stl" or "obj" or "step";

        /// <summary>
        /// Revit refuses exports while it calculates in the background, for example color fills after a view was drawn for the first time.
        /// IFC and images are not refused.
        /// </summary>
        internal static bool WaitsForCalculation(string format) => !(format is "ifc" or "image");

        /// <summary>Repeats an attempt until the document is not busy. Between attempts Revit is free to finish its calculation.</summary>
        internal static async Task<T> WhenCalculatedAsync<T>(Func<Task<(bool Busy, T Result)>> attempt, int attempts, TimeSpan pause, CancellationToken cancellation)
        {
            for (var i = 1; ; i++)
            {
                var (busy, result) = await attempt().ConfigureAwait(false);
                if (!busy) return result;
                if (i >= attempts)
                    throw new ToolFailure("Revit is still calculating in the background (for example, color fills) and refuses to export until it finishes. Nothing was exported. Repeat the export later.");
                await Task.Delay(pause, cancellation).ConfigureAwait(false);
            }
        }
    }

    /// <summary>Track primary outputs only. Exporters may also create logs, materials or other sidecars.</summary>
    internal sealed class ExportOutput
    {
        private readonly string _folder;
        private readonly string _name;
        private readonly string _format;
        private readonly string _extension;
        private readonly string _imageView;
        private readonly bool _multiple;
        private readonly Dictionary<string, (long Size, DateTime Modified)> _before;

        internal ExportOutput(string folder, string name, string format, int viewCount, string imageView = null)
        {
            _folder = folder;
            _name = name;
            _format = format;
            _extension = format == "image" ? ".png" : format == "gbxml" ? ".xml" : "." + format;
            _imageView = imageView;
            // One sheet exported to DWG or DGN also writes separate drawings of its views.
            _multiple = format is "dwg" or "dgn" || viewCount > 1 && format is ("dxf" or "dwf" or "dwfx" or "sat" or "fbx");
            _before = Snapshot();
        }

        private bool Matches(string file)
        {
            var extension = Path.GetExtension(file);
            if (!string.Equals(extension, _extension, StringComparison.OrdinalIgnoreCase) &&
                !(_extension == ".step" && string.Equals(extension, ".stp", StringComparison.OrdinalIgnoreCase)))
                return false;

            var stem = Path.GetFileNameWithoutExtension(file);
            if (!string.IsNullOrEmpty(_imageView))
                // GetFileName includes the localized separator.
                return string.Equals(stem, _name + _imageView, StringComparison.OrdinalIgnoreCase);

            if (string.Equals(stem, _name, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(file, _name, StringComparison.OrdinalIgnoreCase)) return true;

            // Revit 2023 uses "A1-Sheet..." for drawings and "A1 - 3D View..." for SAT.
            // Include DWGs of views written alongside their sheets, but never match A10 for A1.
            // Before the view name Revit also replaces dots of the base name: "A.1" gives "A-1-Sheet...".
            return _multiple && new[] { _name, _name.Replace('.', '-') }.Any(name =>
                stem.StartsWith(name + "-", StringComparison.OrdinalIgnoreCase) ||
                stem.StartsWith(name + " ", StringComparison.OrdinalIgnoreCase));
        }

        private Dictionary<string, (long Size, DateTime Modified)> Snapshot()
        {
            var files = new Dictionary<string, (long, DateTime)>(StringComparer.OrdinalIgnoreCase);
            try
            {
                foreach (var file in new DirectoryInfo(_folder).EnumerateFiles())
                {
                    if (Matches(file.Name)) files.Add(file.FullName, (file.Length, file.LastWriteTimeUtc));
                }
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                throw new ToolFailure("Cannot verify export files in " + _folder + ". " + ex.Message +
                    (_before == null ? " Export was not started." : " Files may have been written."));
            }
            return files;
        }

        internal string[] Verify(bool succeeded)
        {
            // Revit can return false after writing a subset of the requested views.
            var changed = Snapshot().Where(f => !_before.TryGetValue(f.Key, out var old) || old != f.Value)
                .OrderBy(f => f.Key, StringComparer.OrdinalIgnoreCase).ToArray();
            if (!succeeded)
            {
                var details = changed.Length == 0 ? " No new or changed output files were detected." :
                    " New or changed files (check for partial output):\n" +
                    string.Join("\n", changed.Select(f => f.Key + (f.Value.Size == 0 ? " (empty)" : "")));
                throw new ToolFailure("Revit reported that the " + _format.ToUpperInvariant() + " export failed." +
                    (_format == "dgn" ? " Specify a saved exportSetup with a valid DGN seed file." : "") + details);
            }

            var files = changed.Where(f => f.Value.Size > 0).Select(f => f.Key).ToArray();
            if (files.Length == 0)
                throw new ToolFailure("No new or changed non-empty " + _extension + " file for \"" + _name +
                    "\" was detected in " + _folder + ". Check exporter logs and settings. Files may have been written.");
            return files;
        }
    }
}
