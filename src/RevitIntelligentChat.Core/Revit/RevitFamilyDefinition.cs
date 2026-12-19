using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace RevitIntelligentChat.Core.Revit
{
    /// <summary>
    /// Pure category/placement to family-template mapping kept in Core so it can be unit tested
    /// and shared by the plugin template resolver.
    /// </summary>
    public static class RevitFamilyTemplateCatalog
    {
        private static readonly IReadOnlyDictionary<string, string> RelativeTemplates = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "-2009600|ViewBased", @"Metric Structural Trusses.rft" },
            { "-2009061|ViewBased", @"Metric Rebar Coupler Tag Template.rft" },
            { "-2009060|OneLevelBased", @"Metric Rebar Coupler Template.rft" },
            { "-2009013|OneLevelBased", @"Metric Rebar Shape Template.rft" },
            { "-2008165|ViewBased", @"Metric Division Profile.rft" },
            { "-2008086|ViewBased", @"Annotations\Metric Fire Alarm Device Tag.rft" },
            { "-2008085|OneLevelBased", @"Metric Fire Alarm Device.rft" },
            { "-2008085|WorkPlaneBased", @"Metric Fire Alarm Device Hosted.rft" },
            { "-2008084|ViewBased", @"Annotations\Metric Data Device Tag.rft" },
            { "-2008083|OneLevelBased", @"Metric Data Device.rft" },
            { "-2008083|WorkPlaneBased", @"Metric Data Device Hosted.rft" },
            { "-2008076|ViewBased", @"Annotations\Metric Telephone Device Tag.rft" },
            { "-2008075|OneLevelBased", @"Metric Telephone Device.rft" },
            { "-2008075|WorkPlaneBased", @"Metric Telephone Device Hosted.rft" },
            { "-2008010|OneLevelBased", @"Metric Duct Cross.rft" },
            { "-2006045|ViewBased", @"Annotations\Metric Elevation Mark Body.rft" },
            { "-2006040|ViewBased", @"Annotations\Metric Grid Head.rft" },
            { "-2006020|ViewBased", @"Annotations\Metric Level Head.rft" },
            { "-2005100|ViewBased", @"Annotations\Metric Spot Elevation Symbol.rft" },
            { "-2005022|ViewBased", @"Annotations\Metric Multi-Category Tag.rft" },
            { "-2005021|ViewBased", @"Annotations\Metric Generic Tag.rft" },
            { "-2005013|ViewBased", @"Annotations\Metric Generic Tag.rft" },
            { "-2001269|ViewBased", @"Annotations\Metric Generic Tag.rft" },
            { "-2001267|ViewBased", @"Annotations\Metric Generic Tag.rft" },
            { "-2005004|ViewBased", @"Annotations\Metric Electrical Device Tag.rft" },
            { "-2005003|ViewBased", @"Annotations\Metric Electrical Equipment Tag.rft" },
            { "-2003400|WorkPlaneBased", @"Conceptual Mass\Metric Mass.rft" },
            { "-2003000|ViewBased", @"Metric Profile.rft" },
            { "-2002000|CurveBasedDetail", @"Metric Detail Item line based.rft" },
            { "-2002000|ViewBased", @"Metric Detail Item.rft" },
            { "-2001370|OneLevelBased", @"Metric Entourage.rft" },
            { "-2001360|OneLevelBased", @"Metric Planting.rft" },
            { "-2001354|CurveBased", @"Metric Structural Stiffener Line Based.rft" },
            { "-2001354|OneLevelBased", @"Metric Structural Stiffener.rft" },
            { "-2001350|OneLevelBased", @"Metric Specialty Equipment.rft" },
            { "-2001350|OneLevelBasedHosted", @"Metric Specialty Equipment wall based.rft" },
            { "-2001330|TwoLevelsBased", @"Metric Structural Column.rft" },
            { "-2001320|CurveDrivenStructural", @"Metric Structural Framing - Beams and Braces.rft" },
            { "-2001320|OneLevelBased", @"Metric Structural Framing - Complex and Trusses.rft" },
            { "-2001300|OneLevelBased", @"Metric Structural Foundation.rft" },
            { "-2001260|OneLevelBased", @"Metric Site.rft" },
            { "-2001180|OneLevelBased", @"Metric Parking.rft" },
            { "-2001160|OneLevelBased", @"Metric Plumbing Fixture.rft" },
            { "-2001160|OneLevelBasedHosted", @"Metric Plumbing Fixture wall based.rft" },
            { "-2001140|OneLevelBased", @"Metric Mechanical Equipment.rft" },
            { "-2001140|OneLevelBasedHosted", @"Metric Mechanical Equipment ceiling based.rft" },
            { "-2001120|OneLevelBased", @"Metric Lighting Fixture.rft" },
            { "-2001120|OneLevelBasedHosted", @"Metric Lighting Fixture ceiling based.rft" },
            { "-2001100|OneLevelBased", @"Metric Furniture System.rft" },
            { "-2001060|OneLevelBased", @"Metric Electrical Fixture.rft" },
            { "-2001060|OneLevelBasedHosted", @"Metric Electrical Fixture ceiling based.rft" },
            { "-2001040|OneLevelBased", @"Metric Electrical Equipment.rft" },
            { "-2001040|WorkPlaneBased", @"Metric Data Panel.rft" },
            { "-2001000|OneLevelBased", @"Metric Casework.rft" },
            { "-2001000|OneLevelBasedHosted", @"Metric Casework wall based.rft" },
            { "-2000949|OneLevelBased", @"Metric Railing Termination.rft" },
            { "-2000948|OneLevelBased", @"Metric Railing Support.rft" },
            { "-2000538|ViewBased", @"Annotations\Metric Callout Head.rft" },
            { "-2000515|ViewBased", @"Annotations\Metric View Title.rft" },
            { "-2000480|ViewBased", @"Annotations\Metric Room Tag.rft" },
            { "-2000460|ViewBased", @"Annotations\Metric Door Tag.rft" },
            { "-2000450|ViewBased", @"Annotations\Metric Window Tag.rft" },
            { "-2000400|ViewBased", @"Annotations\Metric Section Head.rft" },
            { "-2000280|ViewBased", @"Titleblocks\A0 metric.rft" },
            { "-2000170|OneLevelBased", @"Metric Generic Model Pattern Based.rft" },
            { "-2000151|CurveBased", @"Metric Generic Model line based.rft" },
            { "-2000151|OneLevelBased", @"Metric Generic Model.rft" },
            { "-2000151|OneLevelBasedHosted", @"Metric Generic Model wall based.rft" },
            { "-2000151|TwoLevelsBased", @"Metric Generic Model two level based.rft" },
            { "-2000151|WorkPlaneBased", @"Metric Generic Model face based.rft" },
            { "-2000150|ViewBased", @"Annotations\Metric Generic Annotation.rft" },
            { "-2000127|OneLevelBased", @"Metric Baluster.rft" },
            { "-2000100|TwoLevelsBased", @"Metric Column.rft" },
            { "-2000080|OneLevelBased", @"Metric Furniture.rft" },
            { "-2000023|OneLevelBased", @"Metric Door - Curtain Wall.rft" },
            { "-2000023|OneLevelBasedHosted", @"Metric Door.rft" },
            { "-2000014|OneLevelBased", @"Metric Window - Curtain Wall.rft" },
            { "-2000014|OneLevelBasedHosted", @"Metric Window.rft" },
        };

        public const long PlantingTagsCategoryId = -2005021;
        public const long SitePropertyLineSegmentTagsCategoryId = -2001269;
        public const long SitePropertyTagsCategoryId = -2001267;

        public static int Count => RelativeTemplates.Count;

        /// <summary>Tag categories without dedicated family templates that use the generic tag template.</summary>
        public static bool IsTagFallbackCategory(long categoryId)
        {
            return categoryId == PlantingTagsCategoryId
                || categoryId == SitePropertyLineSegmentTagsCategoryId
                || categoryId == SitePropertyTagsCategoryId;
        }

        public static bool TryGetExact(long categoryId, string placementType, out string relativePath)
        {
            return RelativeTemplates.TryGetValue(categoryId + "|" + (placementType ?? ""), out relativePath);
        }

        public static IEnumerable<string> GetSameCategory(long categoryId)
        {
            var prefix = categoryId + "|";
            foreach (var pair in RelativeTemplates)
                if (pair.Key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    yield return pair.Value;
        }

        public static string GetGenericForPlacement(string placementType)
        {
            switch ((placementType ?? "").Trim())
            {
                case "ViewBased": return @"Annotations\Metric Generic Annotation.rft";
                case "WorkPlaneBased": return @"Metric Generic Model face based.rft";
                case "TwoLevelsBased": return @"Metric Generic Model two level based.rft";
                case "OneLevelBasedHosted": return @"Metric Generic Model wall based.rft";
                case "CurveBased":
                case "CurveDrivenStructural":
                case "CurveBasedDetail": return @"Metric Generic Model line based.rft";
                default: return @"Metric Generic Model.rft";
            }
        }
    }

    /// <summary>
    /// Validation, size and budget limits for family definition JSON exchanged between
    /// get_family_definition and create_family.
    /// </summary>
    public static class RevitFamilyDefinitionLimits
    {
        public const int SupportedFormat = 1;
        public const int MaxInlineDefinitionBytes = 1_500_000;
        public const int MaxDefinitionFileBytes = 8_000_000;
        public const int MaxSerializedDefinitionBytes = 1_500_000;
        public const int MaxNestedFamilies = 64;
        public const int MaxArrayItems = 5000;
        public const int MaxCurvesPerFamily = 1000;
        public const int MaxFormsPerFamily = 500;
        public const int MaxNestingDepth = 8;
        public const int MaxExtractionMilliseconds = 20000;

        private static readonly string[] ArraySections =
        {
            "parameters", "types", "referencePlanes", "curves", "forms", "connectors",
            "nestedInstances", "filledRegions", "texts", "nestedFamilies", "profileFamilies",
        };

        public static int SerializedBytes(JObject value)
        {
            if (value == null) return 0;
            return Encoding.UTF8.GetByteCount(value.ToString(Formatting.None));
        }

        public static string ValidateDefinitionFile(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return "Definition path is empty.";
            if (!string.Equals(Path.GetExtension(path), ".json", StringComparison.OrdinalIgnoreCase))
                return "Family definition file must have the .json extension.";
            if (!File.Exists(path)) return "Family definition file not found: " + path;
            try
            {
                var length = new FileInfo(path).Length;
                if (length > MaxDefinitionFileBytes)
                    return "Family definition file is too large (" + length + " bytes; limit " + MaxDefinitionFileBytes + ").";
            }
            catch (Exception ex) { return "Could not inspect family definition file: " + ex.Message; }
            return null;
        }

        public static string ValidateDefinition(JObject definition, bool fromFile)
        {
            if (definition == null) return "Family definition is missing or not a JSON object.";
            var maxBytes = fromFile ? MaxDefinitionFileBytes : MaxInlineDefinitionBytes;
            var bytes = SerializedBytes(definition);
            if (bytes > maxBytes)
                return "Family definition is too large (" + bytes + " bytes; limit " + maxBytes + (fromFile ? ")." : "). Save it to a JSON file and pass definitionPath.");
            var nested = 0;
            return ValidateDefinitionCore(definition, 0, ref nested);
        }

        private static string ValidateDefinitionCore(JObject definition, int depth, ref int nested)
        {
            if (definition == null) return "Family definition item is not a JSON object.";
            if (depth > MaxNestingDepth) return "Family definition nesting exceeds " + MaxNestingDepth + " levels.";
            var format = definition["format"];
            if (format != null && format.Type != JTokenType.Null)
            {
                if (format.Type != JTokenType.Integer)
                    return "Family definition field \"format\" must be an integer.";
                try
                {
                    if (format.Value<int>() != SupportedFormat)
                        return "Unsupported family definition format: " + format + " (expected " + SupportedFormat + ").";
                }
                catch (Exception)
                {
                    return "Family definition field \"format\" must be an integer.";
                }
            }
            var category = definition["categoryId"];
            if (category != null && category.Type != JTokenType.Null)
            {
                if (category.Type != JTokenType.Integer)
                    return "Family definition field \"categoryId\" must be an integer.";
                try { category.Value<long>(); }
                catch (Exception) { return "Family definition field \"categoryId\" is out of the supported integer range."; }
            }
            var placement = definition["placementType"];
            if (placement != null && placement.Type != JTokenType.Null && placement.Type != JTokenType.String)
                return "Family definition field \"placementType\" must be a string.";
            foreach (var section in ArraySections)
            {
                var token = definition[section];
                if (token == null || token.Type == JTokenType.Null) continue;
                var array = token as JArray;
                if (array == null)
                    return "Family definition field \"" + section + "\" must be an array.";
                if (array.Count > MaxArrayItems)
                    return "Family definition section \"" + section + "\" has too many items (" + array.Count + "; limit " + MaxArrayItems + ").";
                for (int i = 0; i < array.Count; i++)
                {
                    if (!(array[i] is JObject))
                        return "Family definition section \"" + section + "\" item " + (i + 1) + " must be an object.";
                }
            }
            foreach (var section in new[] { "nestedFamilies", "profileFamilies" })
            {
                var array = definition[section] as JArray;
                if (array == null) continue;
                foreach (var item in array.OfType<JObject>())
                {
                    if (++nested > MaxNestedFamilies)
                        return "Family definition has too many nested families (limit " + MaxNestedFamilies + ").";
                    var name = item["familyName"];
                    if (name != null && name.Type != JTokenType.Null && name.Type != JTokenType.String)
                        return "Nested family \"familyName\" must be a string.";
                    var child = item["definition"] as JObject;
                    if (child == null) return "Nested family definition is missing.";
                    var err = ValidateDefinitionCore(child, depth + 1, ref nested);
                    if (err != null) return err;
                }
            }
            return null;
        }

        /// <summary>
        /// Returns a copy of the definition within the byte budget. When sections are trimmed or
        /// omitted, sets truncated=true, truncationReasons, truncatedSections (original counts) and
        /// truncatedKept (kept counts).
        /// </summary>
        public static JObject TrimToBudget(JObject definition, int maxBytes = MaxSerializedDefinitionBytes)
        {
            if (definition == null) return null;
            if (maxBytes <= 0) maxBytes = MaxSerializedDefinitionBytes;
            if (SerializedBytes(definition) <= maxBytes) return (JObject)definition.DeepClone();
            var copy = (JObject)definition.DeepClone();
            var reasons = copy["truncationReasons"] as JArray;
            if (reasons == null)
            {
                reasons = new JArray();
                copy["truncationReasons"] = reasons;
            }
            var dropped = copy["truncatedSections"] as JObject;
            if (dropped == null)
            {
                dropped = new JObject();
                copy["truncatedSections"] = dropped;
            }
            var kept = copy["truncatedKept"] as JObject;
            if (kept == null)
            {
                kept = new JObject();
                copy["truncatedKept"] = kept;
            }
            copy["truncated"] = true;
            foreach (var section in new[] { "problems", "texts", "filledRegions", "connectors", "referencePlanes", "nestedInstances", "forms", "curves" })
            {
                if (SerializedBytes(copy) <= maxBytes) break;
                var array = copy[section] as JArray;
                if (array == null || array.Count == 0) continue;
                TrimArrayToBudget(copy, section, array, maxBytes, dropped, kept, reasons);
            }
            foreach (var section in new[] { "profileFamilies", "nestedFamilies" })
            {
                if (SerializedBytes(copy) <= maxBytes) break;
                var array = copy[section] as JArray;
                if (array == null || array.Count == 0) continue;
                TrimArrayToBudget(copy, section, array, maxBytes, dropped, kept, reasons);
            }
            foreach (var section in new[] { "types", "parameters" })
            {
                if (SerializedBytes(copy) <= maxBytes) break;
                var array = copy[section] as JArray;
                if (array == null || array.Count == 0) continue;
                TrimArrayToBudget(copy, section, array, maxBytes, dropped, kept, reasons);
            }
            if (SerializedBytes(copy) > maxBytes)
            {
                foreach (var prop in new[] { "sourcePath", "sourceFile", "notes", "familyName", "categoryName", "currentType" })
                {
                    if (SerializedBytes(copy) <= maxBytes) break;
                    if (copy[prop] != null)
                    {
                        copy.Remove(prop);
                        reasons.Add("field " + prop + " omitted to fit " + maxBytes + " bytes");
                    }
                }
            }
            if (SerializedBytes(copy) > maxBytes)
            {
                var minimalReasons = new JArray("definition exceeded the serialized size limit of " + maxBytes + " bytes");
                return new JObject
                {
                    ["format"] = SupportedFormat,
                    ["truncated"] = true,
                    ["truncationReasons"] = minimalReasons,
                };
            }
            return copy;
        }

        private static void TrimArrayToBudget(JObject copy, string section, JArray original, int maxBytes, JObject dropped, JObject kept, JArray reasons)
        {
            if (copy == null || original == null || original.Count == 0) return;
            int count = original.Count;
            int originalCount = count;
            var previousCount = dropped != null ? dropped[section] : null;
            int parsedCount;
            if (previousCount != null && previousCount.Type == JTokenType.Integer && int.TryParse(previousCount.ToString(), out parsedCount))
                originalCount = parsedCount;
            reasons.Add(section + " trimmed (original " + originalCount + " item(s)) to fit " + maxBytes + " bytes");
            int low = 0, high = count - 1, best = 0;
            while (low <= high)
            {
                int mid = (low + high) / 2;
                copy[section] = new JArray(original.Take(mid));
                kept[section] = mid;
                if (SerializedBytes(copy) <= maxBytes)
                {
                    best = mid;
                    low = mid + 1;
                }
                else
                {
                    high = mid - 1;
                }
            }
            copy[section] = new JArray(original.Take(best));
            dropped[section] = originalCount;
            kept[section] = best;
        }
    }
}
