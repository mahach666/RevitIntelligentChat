using System;
using System.Collections.Generic;
using System.Linq;

namespace RevitIntelligentChat.Core.Revit
{
    /// <summary>Small pure decision helpers shared by the Revit gateway and covered by Core unit tests.</summary>
    public static class RevitToolLogic
    {
        /// <summary>
        /// Returns indexes of existing entries that must be carried over when updating a color fill
        /// scheme with replaceEntries=false (unlisted existing entries are preserved).
        /// </summary>
        public static List<int> PreserveExistingEntryIndexes<TKey>(IList<TKey> existingKeys, ICollection<TKey> incomingKeys, bool replaceEntries)
        {
            var result = new List<int>();
            if (replaceEntries || existingKeys == null) return result;
            var incoming = new HashSet<TKey>();
            if (incomingKeys != null)
            {
                foreach (var key in incomingKeys)
                {
                    if (!ReferenceEquals(key, null)) incoming.Add(key);
                }
            }
            for (var i = 0; i < existingKeys.Count; i++)
            {
                var key = existingKeys[i];
                if (ReferenceEquals(key, null)) continue;
                if (incoming.Contains(key)) continue;
                result.Add(i);
            }
            return result;
        }

        /// <summary>Replacing existing mullions must roll back when fewer replacements were created than existed (including zero).</summary>
        public static bool ShouldRollbackMullionReplacement(bool replaceExisting, int existingCount, int createdCount)
        {
            return replaceExisting && existingCount > 0 && createdCount < existingCount;
        }

        /// <summary>Names of Revit's WallLocationLine values.</summary>
        public static readonly string[] WallLocationLines =
            { "WallCenterline", "CoreCenterline", "FinishFaceExterior", "FinishFaceInterior", "CoreExterior", "CoreInterior" };

        /// <summary>Distance from the exterior face of a wall to a location line. Layers go from the exterior side to the interior one.</summary>
        public static double WallLineFromExterior(string locationLine, IList<double> layerWidths, int firstCoreLayer, int lastCoreLayer)
        {
            var width = layerWidths.Sum();
            var coreStart = layerWidths.Take(firstCoreLayer).Sum();
            var coreEnd = layerWidths.Take(lastCoreLayer + 1).Sum();
            switch (locationLine)
            {
                case "WallCenterline": return width / 2;
                case "CoreCenterline": return (coreStart + coreEnd) / 2;
                case "FinishFaceExterior": return 0;
                case "FinishFaceInterior": return width;
                case "CoreExterior": return coreStart;
                case "CoreInterior": return coreEnd;
                default: throw new ArgumentOutOfRangeException(nameof(locationLine), locationLine, "Unknown wall location line.");
            }
        }

        /// <summary>Whether a Revit IFC category table (category, subcategory, IFC class; tab-separated) has rows for the category.</summary>
        public static bool IfcTableListsCategory(IEnumerable<string> lines, string category)
        {
            return lines.Any(line => string.Equals(line.Split('\t')[0].Trim(), category, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>A room replacement is rolled back whenever the new room is not placed.</summary>
        public static bool ShouldRollbackRoomReplacement(bool placed)
        {
            return !placed;
        }
    }
}
