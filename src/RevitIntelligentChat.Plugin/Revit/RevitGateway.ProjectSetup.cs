using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Newtonsoft.Json.Linq;
using NetIntelligentChat.Core.Tools;
using RevitIntelligentChat.Core.Revit;
using static RevitIntelligentChat.Plugin.Revit.RevitHelpers;

namespace RevitIntelligentChat.Plugin.Revit
{
    internal sealed partial class RevitGateway
    {
        // ---- phases and phase filters ----

        private static PhaseFilter ResolvePhaseFilter(Document doc, JObject args, string idField = "filterId", string nameField = "filterName")
        {
            var id = OptLong(args, idField);
            var filters = new FilteredElementCollector(doc).OfClass(typeof(PhaseFilter)).Cast<PhaseFilter>().ToList();
            if (id.HasValue)
            {
                var byId = filters.FirstOrDefault(f => IdValue(f.Id) == id.Value);
                if (byId == null) throw new ToolFailure("PhaseFilter with id " + id.Value + " not found.");
                return byId;
            }
            var name = Str(args, nameField);
            if (string.IsNullOrWhiteSpace(name))
                throw new ToolFailure("Specify " + idField + " or " + nameField + ".");
            var exact = filters.FirstOrDefault(f => string.Equals(f.Name ?? "", name, StringComparison.OrdinalIgnoreCase));
            if (exact != null) return exact;
            var partial = filters.Where(f => (f.Name ?? "").IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0).ToList();
            if (partial.Count == 1) return partial[0];
            throw new ToolFailure("PhaseFilter \"" + name + "\" " + (partial.Count == 0 ? "not found." : "is ambiguous: " + string.Join(", ", partial.Take(8).Select(f => f.Name))));
        }

        private static PhaseFilter ResolvePhaseFilterText(Document doc, string text)
        {
            if (string.IsNullOrWhiteSpace(text)) throw new ToolFailure("Phase filter name or id is empty.");
            long id;
            if (long.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out id))
            {
                var byId = doc.GetElement(MakeId(id)) as PhaseFilter;
                if (byId == null) throw new ToolFailure("PhaseFilter with id " + id + " not found.");
                return byId;
            }
            var filters = new FilteredElementCollector(doc).OfClass(typeof(PhaseFilter)).Cast<PhaseFilter>().ToList();
            var exact = filters.FirstOrDefault(f => string.Equals(f.Name ?? "", text.Trim(), StringComparison.OrdinalIgnoreCase));
            if (exact != null) return exact;
            var partial = filters.Where(f => (f.Name ?? "").IndexOf(text.Trim(), StringComparison.OrdinalIgnoreCase) >= 0).ToList();
            if (partial.Count == 1) return partial[0];
            throw new ToolFailure("Phase filter \"" + text + "\" " + (partial.Count == 0 ? "not found. Available: " + string.Join(", ", filters.Select(f => f.Name)) : "is ambiguous: " + string.Join(", ", partial.Select(f => f.Name))));
        }

        private static KeyValuePair<ElementOnPhaseStatus, PhaseStatusPresentation>[] ParsePhasePresentations(JObject presentations)
        {
            var result = new List<KeyValuePair<ElementOnPhaseStatus, PhaseStatusPresentation>>();
            if (presentations == null) return result.ToArray();
            foreach (var prop in presentations.Properties())
            {
                ElementOnPhaseStatus status;
                var key = (prop.Name ?? "").Trim();
                if (string.Equals(key, "existing", StringComparison.OrdinalIgnoreCase)) status = ElementOnPhaseStatus.Existing;
                else if (string.Equals(key, "new", StringComparison.OrdinalIgnoreCase)) status = ElementOnPhaseStatus.New;
                else if (string.Equals(key, "demolished", StringComparison.OrdinalIgnoreCase)) status = ElementOnPhaseStatus.Demolished;
                else if (string.Equals(key, "temporary", StringComparison.OrdinalIgnoreCase)) status = ElementOnPhaseStatus.Temporary;
                else throw new ToolFailure("presentations key \"" + key + "\" is unknown (use existing, new, demolished, temporary).");
                PhaseStatusPresentation presentation;
                var text = prop.Value == null ? "" : prop.Value.ToString();
                if (string.Equals(text, "ShowOverridden", StringComparison.OrdinalIgnoreCase)) text = "ShowOverriden";
                if (!Enum.TryParse(text, true, out presentation))
                    throw new ToolFailure("presentations." + key + " \"" + text + "\" is not a PhaseStatusPresentation (DontShow, ShowByCategory, ShowOverriden).");
                result.Add(new KeyValuePair<ElementOnPhaseStatus, PhaseStatusPresentation>(status, presentation));
            }
            return result.ToArray();
        }

        private static JObject PhaseFilterPresentations(PhaseFilter filter)
        {
            var obj = new JObject();
            if (filter == null) return obj;
            foreach (var pair in new[]
            {
                Tuple.Create("existing", ElementOnPhaseStatus.Existing),
                Tuple.Create("new", ElementOnPhaseStatus.New),
                Tuple.Create("demolished", ElementOnPhaseStatus.Demolished),
                Tuple.Create("temporary", ElementOnPhaseStatus.Temporary),
            })
            {
                try { obj[pair.Item1] = filter.GetPhaseStatusPresentation(pair.Item2).ToString(); }
                catch (Exception) { }
            }
            return obj;
        }

        private static List<View> ViewsUsingPhaseFilter(Document doc, ElementId filterId)
        {
            var views = new List<View>();
            foreach (View v in new FilteredElementCollector(doc).OfClass(typeof(View)).Cast<View>())
            {
                try
                {
                    var p = v.get_Parameter(BuiltInParameter.VIEW_PHASE_FILTER);
                    if (p != null && p.AsElementId() != null && IdValue(p.AsElementId()) == IdValue(filterId))
                        views.Add(v);
                }
                catch (Exception) { }
            }
            return views;
        }

        private RevitWritePlan PrepareManagePhases(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var action = RequiredStr(args, "action").Trim();
            var payload = new JObject { ["action"] = action };
            var lines = new List<string>();
            if (string.Equals(action, "renamePhase", StringComparison.OrdinalIgnoreCase))
            {
                var id = OptLong(args, "phaseId");
                var phase = id.HasValue ? doc.GetElement(MakeId(id.Value)) as Phase : ResolvePhase(doc, Str(args, "phaseName"));
                if (phase == null) throw new ToolFailure("Phase not found.");
                var newName = RequiredStr(args, "newName");
                if (string.Equals(phase.Name ?? "", newName, StringComparison.Ordinal))
                    return Plan("Rename phase", new[] { "The phase name already matches." }, new JObject(), "The phase is already named \"" + newName + "\".");
                payload["phaseId"] = IdValue(phase.Id);
                payload["newName"] = newName;
                lines.Add("Rename phase \"" + (phase.Name ?? "") + "\" (id " + IdValue(phase.Id) + ") → \"" + newName + "\"");
                return Plan("Rename phase", lines, payload);
            }
            if (string.Equals(action, "createPhaseFilter", StringComparison.OrdinalIgnoreCase))
            {
                var name = RequiredStr(args, "name");
                if (new FilteredElementCollector(doc).OfClass(typeof(PhaseFilter)).Cast<PhaseFilter>().Any(f => string.Equals(f.Name ?? "", name, StringComparison.OrdinalIgnoreCase)))
                    throw new ToolFailure("A phase filter named \"" + name + "\" already exists.");
                var presentations = ParsePhasePresentations(args["presentations"] as JObject);
                payload["name"] = name;
                payload["presentations"] = args["presentations"] != null ? args["presentations"].DeepClone() : new JObject();
                lines.Add("Create phase filter \"" + name + "\"" + (presentations.Length > 0 ? ", " + presentations.Length + " presentation override(s)" : ""));
                return Plan("Create phase filter \"" + name + "\"", lines, payload);
            }
            if (string.Equals(action, "updatePhaseFilter", StringComparison.OrdinalIgnoreCase))
            {
                var filter = ResolvePhaseFilter(doc, args);
                if (filter.IsDefault) throw new ToolFailure("The default phase filter cannot be modified.");
                var newName = Str(args, "newName");
                if (string.IsNullOrWhiteSpace(newName)) newName = Str(args, "name");
                var presentations = ParsePhasePresentations(args["presentations"] as JObject);
                if (string.IsNullOrWhiteSpace(newName) && presentations.Length == 0)
                    throw new ToolFailure("Specify newName and/or presentations for updatePhaseFilter.");
                if (!string.IsNullOrWhiteSpace(newName) && new FilteredElementCollector(doc).OfClass(typeof(PhaseFilter)).Cast<PhaseFilter>().Any(f => IdValue(f.Id) != IdValue(filter.Id) && string.Equals(f.Name ?? "", newName, StringComparison.OrdinalIgnoreCase)))
                    throw new ToolFailure("A phase filter named \"" + newName + "\" already exists.");
                payload["filterId"] = IdValue(filter.Id);
                if (!string.IsNullOrWhiteSpace(newName)) payload["newName"] = newName;
                if (args["presentations"] != null) payload["presentations"] = args["presentations"].DeepClone();
                lines.Add("Update phase filter \"" + (filter.Name ?? "") + "\" (id " + IdValue(filter.Id) + ")" + (string.IsNullOrWhiteSpace(newName) ? "" : " → \"" + newName + "\"") + (presentations.Length > 0 ? ", " + presentations.Length + " presentation override(s)" : ""));
                return Plan("Update phase filter", lines, payload);
            }
            if (string.Equals(action, "deletePhaseFilter", StringComparison.OrdinalIgnoreCase))
            {
                var filter = ResolvePhaseFilter(doc, args);
                if (filter.IsDefault) throw new ToolFailure("The default phase filter cannot be deleted.");
                var used = ViewsUsingPhaseFilter(doc, filter.Id);
                payload["filterId"] = IdValue(filter.Id);
                lines.Add("Delete phase filter \"" + (filter.Name ?? "") + "\" (id " + IdValue(filter.Id) + ")");
                if (used.Count > 0)
                {
                    lines.Add("Views using it lose the filter assignment (fall back to the default filter): " + used.Count + " view(s)");
                    lines.AddRange(used.Take(5).Select(v => "  «" + (v.Name ?? "") + "»"));
                }
                return Plan("Delete phase filter", lines, payload);
            }
            if (string.Equals(action, "reorderPhases", StringComparison.OrdinalIgnoreCase))
                throw new ToolFailure("The Revit API does not expose phase creation, deletion or reordering (Document.Phases is read-only and phases cannot be duplicated); rename existing phases and manage phase filters/assignments instead.");
            throw new ToolFailure("action must be renamePhase, createPhaseFilter, updatePhaseFilter, or deletePhaseFilter.");
        }

        private JObject ApplyManagePhases(UIApplication app, JObject payload)
        {
            var doc = RequireDoc(app);
            var action = (string)payload["action"] ?? "";
            var result = new JObject { ["applied"] = true, ["action"] = action };
            List<string> warnings;
            InTransaction(doc, "RevitIntelligentChat: phases", () =>
            {
                if (string.Equals(action, "renamePhase", StringComparison.OrdinalIgnoreCase))
                {
                    var phase = doc.GetElement(MakeId((long)payload["phaseId"])) as Phase;
                    if (phase == null) throw new ToolFailure("Phase not found.");
                    try { phase.Name = (string)payload["newName"]; }
                    catch (Exception ex) { throw new ToolFailure("This Revit version does not allow renaming a Phase through the API: " + ex.Message); }
                    result["phaseId"] = IdValue(phase.Id);
                    result["name"] = phase.Name ?? "";
                }
                else if (string.Equals(action, "createPhaseFilter", StringComparison.OrdinalIgnoreCase))
                {
                    var filter = PhaseFilter.Create(doc, (string)payload["name"]);
                    if (filter == null) throw new ToolFailure("Revit did not create the phase filter.");
                    foreach (var pair in ParsePhasePresentations(payload["presentations"] as JObject))
                        filter.SetPhaseStatusPresentation(pair.Key, pair.Value);
                    result["filterId"] = IdValue(filter.Id);
                    result["name"] = filter.Name ?? "";
                    result["presentations"] = PhaseFilterPresentations(filter);
                }
                else if (string.Equals(action, "updatePhaseFilter", StringComparison.OrdinalIgnoreCase))
                {
                    var filter = doc.GetElement(MakeId((long)payload["filterId"])) as PhaseFilter;
                    if (filter == null) throw new ToolFailure("PhaseFilter not found.");
                    if (payload["newName"] != null && payload["newName"].Type != JTokenType.Null)
                        filter.Name = (string)payload["newName"];
                    foreach (var pair in ParsePhasePresentations(payload["presentations"] as JObject))
                        filter.SetPhaseStatusPresentation(pair.Key, pair.Value);
                    result["filterId"] = IdValue(filter.Id);
                    result["name"] = filter.Name ?? "";
                    result["presentations"] = PhaseFilterPresentations(filter);
                }
                else if (string.Equals(action, "deletePhaseFilter", StringComparison.OrdinalIgnoreCase))
                {
                    var filterId = MakeId((long)payload["filterId"]);
                    var filter = doc.GetElement(filterId) as PhaseFilter;
                    if (filter == null) throw new ToolFailure("PhaseFilter not found.");
                    var name = filter.Name ?? "";
                    doc.Delete(filterId);
                    result["deleted"] = true;
                    result["filterId"] = IdValue(filterId);
                    result["name"] = name;
                }
                return 0;
            }, out warnings);
            AddWarnings(result, warnings);
            return result;
        }

        // ---- project units ----

        private static readonly Dictionary<string, string> UnitAliases = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "mm", "Millimeters" }, { "cm", "Centimeters" }, { "m", "Meters" }, { "millimeters", "Millimeters" },
            { "centimeters", "Centimeters" }, { "meters", "Meters" }, { "millimeter", "Millimeters" },
            { "squaremeters", "SquareMeters" }, { "squarefeet", "SquareFeet" }, { "squaremillimeters", "SquareMillimeters" },
            { "squarecentimeters", "SquareCentimeters" }, { "squareinches", "SquareInches" }, { "acres", "Acres" }, { "hectares", "Hectares" },
            { "cubicmeters", "CubicMeters" }, { "cubicfeet", "CubicFeet" }, { "cubicmillimeters", "CubicMillimeters" },
            { "cubiccentimeters", "CubicCentimeters" }, { "cubicinches", "CubicInches" }, { "cubicyards", "CubicYards" }, { "liters", "Liters" },
            { "degrees", "Degrees" }, { "decimaldegrees", "Degrees" }, { "degreesminutes", "DegreesMinutes" }, { "radians", "Radians" }, { "gradians", "Gradians" },
            { "decimalfeet", "Feet" }, { "decimalinches", "Inches" }, { "fractionalinches", "FractionalInches" },
            { "slopedegrees", "SlopeDegrees" }, { "riseoverrun", "RiseOverRun" }, { "riseovermms", "RiseOverMm" }, { "percent", "Percentage" }, { "percentage", "Percentage" },
        };

        private static string NormalizeKey(string text)
        {
            return new string((text ?? "").Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();
        }

#if REVIT2021_OR_LATER
        private static ForgeTypeId SpecForKey(string key)
        {
            switch ((key ?? "").Trim().ToLowerInvariant())
            {
                case "length": return SpecTypeId.Length;
                case "area": return SpecTypeId.Area;
                case "volume": return SpecTypeId.Volume;
                case "angle": return SpecTypeId.Angle;
                case "slope": return SpecTypeId.Slope;
                case "sheetlength": return SpecTypeId.SheetLength;
                case "number": return SpecTypeId.Number;
                default: throw new ToolFailure("Unknown unit spec \"" + key + "\" (use length, area, volume, angle, slope, sheetLength, number).");
            }
        }

        private static readonly Dictionary<string, ForgeTypeId> UnitTypeIdByName = BuildUnitTypeIdMap();

        private static Dictionary<string, ForgeTypeId> BuildUnitTypeIdMap()
        {
            var map = new Dictionary<string, ForgeTypeId>(StringComparer.OrdinalIgnoreCase);
            foreach (var prop in typeof(UnitTypeId).GetProperties(BindingFlags.Public | BindingFlags.Static).Where(p => p.PropertyType == typeof(ForgeTypeId)))
            {
                try
                {
                    var value = prop.GetValue(null) as ForgeTypeId;
                    if (value != null) map[NormalizeKey(prop.Name)] = value;
                }
                catch (Exception) { }
            }
            return map;
        }

        private static ForgeTypeId ResolveUnitTypeId(ForgeTypeId spec, string unitName)
        {
            var raw = (unitName ?? "").Trim();
            if (raw.Length == 0) throw new ToolFailure("Unit name is empty.");
            var key = NormalizeKey(raw);
            if (key.StartsWith("dut")) key = key.Substring(3);
            string alias;
            if (UnitAliases.TryGetValue(key, out alias)) key = NormalizeKey(alias);
            ForgeTypeId unit;
            if (!UnitTypeIdByName.TryGetValue(key, out unit))
            {
                // allow the exact ForgeTypeId type id string for advanced callers
                try
                {
                    var byId = new ForgeTypeId(raw);
                    if (UnitTypeIdByName.Values.Any(v => v.TypeId == byId.TypeId)) unit = byId;
                }
                catch (Exception) { }
            }
            if (unit == null)
                throw new ToolFailure("Unknown unit \"" + raw + "\". Examples: Millimeters, Centimeters, Meters, Feet, Inches, SquareMeters, SquareFeet, CubicMeters, CubicFeet, Degrees, Radians.");
            FormatOptions probe;
            try { probe = new FormatOptions(unit); }
            catch (Exception ex) { throw new ToolFailure("Unit \"" + raw + "\" is not valid for this project: " + ex.Message); }
            if (!probe.IsValidForSpec(spec))
                throw new ToolFailure("Unit \"" + raw + "\" is not valid for " + spec.TypeId + ".");
            return unit;
        }
#else
        private static UnitType SpecForKey(string key)
        {
            switch ((key ?? "").Trim().ToLowerInvariant())
            {
                case "length": return UnitType.UT_Length;
                case "area": return UnitType.UT_Area;
                case "volume": return UnitType.UT_Volume;
                case "angle": return UnitType.UT_Angle;
                case "slope": return UnitType.UT_Slope;
                case "sheetlength": return UnitType.UT_SheetLength;
                case "number": return UnitType.UT_Number;
                default: throw new ToolFailure("Unknown unit spec \"" + key + "\" (use length, area, volume, angle, slope, sheetLength, number).");
            }
        }

        private static DisplayUnitType ResolveDisplayUnitType(UnitType spec, string unitName)
        {
            var raw = (unitName ?? "").Trim();
            if (raw.Length == 0) throw new ToolFailure("Unit name is empty.");
            var key = NormalizeKey(raw);
            if (key.StartsWith("dut")) key = key.Substring(3);
            string alias;
            if (UnitAliases.TryGetValue(key, out alias)) key = NormalizeKey(alias);
            foreach (DisplayUnitType candidate in Enum.GetValues(typeof(DisplayUnitType)))
            {
                var candidateKey = NormalizeKey(candidate.ToString());
                if (candidateKey.StartsWith("dut")) candidateKey = candidateKey.Substring(3);
                if (candidateKey == key)
                {
                    var probe = new FormatOptions(candidate);
                    if (!probe.IsValidForUnitType(spec))
                        throw new ToolFailure("Unit \"" + raw + "\" is not valid for " + spec + ".");
                    return candidate;
                }
            }
            throw new ToolFailure("Unknown unit \"" + raw + "\". Examples: Millimeters, Centimeters, Meters, Feet, Inches, SquareMeters, SquareFeet, CubicMeters, CubicFeet, Degrees, Radians.");
        }
#endif

        private static void ApplyFormatOptionsJson(FormatOptions options, JObject spec)
        {
            if (spec == null) return;
            if (spec["useDefault"] != null && spec["useDefault"].Type != JTokenType.Null) options.UseDefault = (bool)spec["useDefault"];
            if (spec["accuracy"] != null && spec["accuracy"].Type != JTokenType.Null) options.Accuracy = (double)spec["accuracy"];
            var roundingText = Str(spec, "rounding");
            if (!string.IsNullOrWhiteSpace(roundingText))
            {
                RoundingMethod rounding;
                if (!Enum.TryParse(roundingText, true, out rounding))
                    throw new ToolFailure("rounding must be Nearest, Up, or Down.");
                options.RoundingMethod = rounding;
            }
            if (spec["digitGrouping"] != null && spec["digitGrouping"].Type != JTokenType.Null) options.UseDigitGrouping = (bool)spec["digitGrouping"];
            if (spec["plusPrefix"] != null && spec["plusPrefix"].Type != JTokenType.Null) options.UsePlusPrefix = (bool)spec["plusPrefix"];
            if (spec["suppressSpaces"] != null && spec["suppressSpaces"].Type != JTokenType.Null) options.SuppressSpaces = (bool)spec["suppressSpaces"];
            if (spec["suppressLeadingZeros"] != null && spec["suppressLeadingZeros"].Type != JTokenType.Null) options.SuppressLeadingZeros = (bool)spec["suppressLeadingZeros"];
            if (spec["suppressTrailingZeros"] != null && spec["suppressTrailingZeros"].Type != JTokenType.Null) options.SuppressTrailingZeros = (bool)spec["suppressTrailingZeros"];
        }

        private RevitWritePlan PrepareSetProjectUnits(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var unitsIn = args["units"] as JObject;
            if (unitsIn == null || !unitsIn.Properties().Any())
                throw new ToolFailure("units object is not specified.");
            var payloadUnits = new JObject();
            var lines = new List<string>();
            foreach (var prop in unitsIn.Properties())
            {
                var key = prop.Name.Trim().ToLowerInvariant();
                var valueObj = prop.Value as JObject;
                var unitName = valueObj != null ? Str(valueObj, "unit") : (prop.Value != null ? prop.Value.ToString() : null);
                if (string.IsNullOrWhiteSpace(unitName))
                    throw new ToolFailure("units." + prop.Name + " requires a unit name or {unit, ...}.");
#if REVIT2021_OR_LATER
                var specId = SpecForKey(key);
                var unitId = ResolveUnitTypeId(specId, unitName);
                var canonical = unitId.TypeId;
                var probe = new FormatOptions(unitId);
#else
                var specId = SpecForKey(key);
                var displayUnit = ResolveDisplayUnitType(specId, unitName);
                var canonical = displayUnit.ToString();
                var probe = new FormatOptions(displayUnit);
#endif
                if (valueObj != null) ApplyFormatOptionsJson(probe, valueObj);
                var entry = new JObject { ["unit"] = canonical };
                if (valueObj != null)
                {
                    foreach (var field in new[] { "useDefault", "accuracy", "rounding", "digitGrouping", "plusPrefix", "suppressSpaces", "suppressLeadingZeros", "suppressTrailingZeros" })
                        if (valueObj[field] != null && valueObj[field].Type != JTokenType.Null) entry[field] = valueObj[field].DeepClone();
                }
                payloadUnits[key] = entry;
                lines.Add(key + ": " + unitName + (valueObj != null ? FormatOptionsPreview(valueObj) : ""));
            }
            return Plan("Set project units", lines, new JObject { ["units"] = payloadUnits });
        }

        private static string FormatOptionsPreview(JObject spec)
        {
            var parts = new List<string>();
            if (spec["accuracy"] != null) parts.Add("accuracy " + spec["accuracy"]);
            if (spec["rounding"] != null) parts.Add("rounding " + spec["rounding"]);
            return parts.Count > 0 ? " (" + string.Join(", ", parts) + ")" : "";
        }

        private JObject ApplySetProjectUnits(UIApplication app, JObject payload)
        {
            var doc = RequireDoc(app);
            var unitsIn = payload["units"] as JObject ?? new JObject();
            List<string> warnings;
            var result = new JObject { ["applied"] = true, ["units"] = new JObject() };
            InTransaction(doc, "RevitIntelligentChat: project units", () =>
            {
                var units = doc.GetUnits();
                foreach (var prop in unitsIn.Properties())
                {
                    var key = prop.Name.Trim().ToLowerInvariant();
                    var spec = prop.Value as JObject ?? new JObject();
#if REVIT2021_OR_LATER
                    var specId = SpecForKey(key);
                    var unitId = new ForgeTypeId((string)spec["unit"]);
                    var options = units.GetFormatOptions(specId);
                    options.SetUnitTypeId(unitId);
                    // restore the default symbol for the new unit, then apply caller options
                    ApplyFormatOptionsJson(options, spec);
                    units.SetFormatOptions(specId, options);
                    var read = units.GetFormatOptions(specId);
                    result["units"][key] = new JObject
                    {
                        ["unit"] = read.GetUnitTypeId().TypeId,
                        ["accuracy"] = read.Accuracy,
                        ["rounding"] = read.RoundingMethod.ToString(),
                    };
#else
                    var unitType = SpecForKey(key);
                    var displayUnit = (DisplayUnitType)Enum.Parse(typeof(DisplayUnitType), (string)spec["unit"], true);
                    var options = units.GetFormatOptions(unitType);
                    options.DisplayUnits = displayUnit;
                    ApplyFormatOptionsJson(options, spec);
                    units.SetFormatOptions(unitType, options);
                    var read = units.GetFormatOptions(unitType);
                    result["units"][key] = new JObject
                    {
                        ["unit"] = read.DisplayUnits.ToString(),
                        ["accuracy"] = read.Accuracy,
                        ["rounding"] = read.RoundingMethod.ToString(),
                    };
#endif
                }
                doc.SetUnits(units);
                return 0;
            }, out warnings);
            AddWarnings(result, warnings);
            return result;
        }

        // ---- project location / shared coordinates ----

        private static JObject BasePointJson(Element element)
        {
            var point = element as BasePoint;
            if (point == null) return null;
            return new JObject
            {
                ["id"] = IdValue(point.Id),
                ["position"] = PointJson(point.Position),
                ["sharedPosition"] = PointJson(point.SharedPosition),
                ["isShared"] = point.IsShared,
#if REVIT2021_OR_LATER
                ["clipped"] = point.Clipped,
#endif
            };
        }

        private RevitWritePlan PrepareManageProjectLocation(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var action = RequiredStr(args, "action").Trim();
            var payload = new JObject { ["action"] = action };
            var lines = new List<string>();
            if (string.Equals(action, "moveProjectBasePoint", StringComparison.OrdinalIgnoreCase) || string.Equals(action, "moveSurveyPoint", StringComparison.OrdinalIgnoreCase))
            {
                if (args["offset"] == null) throw new ToolFailure("offset is required for " + action + ".");
                var offset = ToXyz(args["offset"]);
                payload["offset"] = PointJson(offset);
                lines.Add((action == "moveProjectBasePoint" ? "Move project base point" : "Move survey point") + " by " + PointJson(offset).ToString(Newtonsoft.Json.Formatting.None) + " mm");
            }
            else if (string.Equals(action, "setClippedProjectBasePoint", StringComparison.OrdinalIgnoreCase) || string.Equals(action, "setClippedSurveyPoint", StringComparison.OrdinalIgnoreCase))
            {
#if !REVIT2021_OR_LATER
                throw new ToolFailure("The BasePoint.Clipped property requires Revit 2021 or later.");
#else
                var clipped = Bool(args, "clipped", false);
                payload["clipped"] = clipped;
                lines.Add((action == "setClippedProjectBasePoint" ? "Project base point" : "Survey point") + " clipped: " + (clipped ? "yes" : "no"));
#endif
            }
            else if (string.Equals(action, "acquireCoordinates", StringComparison.OrdinalIgnoreCase))
            {
                var linkId = OptLong(args, "linkId");
                if (!linkId.HasValue) throw new ToolFailure("linkId is required for acquireCoordinates.");
                var link = doc.GetElement(MakeId(linkId.Value)) as RevitLinkInstance;
                if (link == null) throw new ToolFailure("RevitLinkInstance with id " + linkId.Value + " not found.");
                payload["linkId"] = linkId.Value;
                lines.Add("Acquire shared coordinates from linked model instance #" + linkId.Value + " «" + (link.Name ?? "") + "»");
            }
            else if (string.Equals(action, "rotateProjectBasePoint", StringComparison.OrdinalIgnoreCase))
            {
                var angle = OptNum(args, "angleDeg");
                if (!angle.HasValue) throw new ToolFailure("angleDeg is required for rotateProjectBasePoint.");
                payload["angleDeg"] = angle.Value;
                lines.Add("Rotate project base point by " + angle.Value.ToString("0.###", CultureInfo.InvariantCulture) + "° around the vertical axis");
            }
            else if (string.Equals(action, "updateSite", StringComparison.OrdinalIgnoreCase))
            {
                var sites = new FilteredElementCollector(doc).OfClass(typeof(SiteLocation)).Cast<SiteLocation>().ToList();
                if (sites.Count == 0) throw new ToolFailure("The project has no SiteLocation elements.");
                SiteLocation site = null;
                var sid = OptLong(args, "siteId");
                if (sid.HasValue) site = sites.FirstOrDefault(x => IdValue(x.Id) == sid.Value);
                else
                {
                    var sname = Str(args, "siteName");
                    if (!string.IsNullOrWhiteSpace(sname))
                    {
                        var matches = sites.Where(x => string.Equals(x.Name ?? "", sname, StringComparison.OrdinalIgnoreCase)).ToList();
                        if (matches.Count == 1) site = matches[0];
                        else throw new ToolFailure("SiteLocation \"" + sname + "\" " + (matches.Count == 0 ? "not found." : "is ambiguous; specify siteId (ids: " + string.Join(", ", sites.Select(x => IdValue(x.Id) + " «" + (x.Name ?? "") + "»")) + ")."));
                    }
                    else if (sites.Count == 1) site = sites[0];
                    else throw new ToolFailure("Specify siteId or siteName (project has sites: " + string.Join(", ", sites.Select(x => IdValue(x.Id) + " «" + (x.Name ?? "") + "»")) + ").");
                }
                if (site == null) throw new ToolFailure("SiteLocation not found.");
                payload["siteId"] = IdValue(site.Id);
                if (args["latitudeDeg"] != null && args["latitudeDeg"].Type != JTokenType.Null) payload["latitude"] = Num(args, "latitudeDeg", 0) * Math.PI / 180.0;
                if (args["longitudeDeg"] != null && args["longitudeDeg"].Type != JTokenType.Null) payload["longitude"] = Num(args, "longitudeDeg", 0) * Math.PI / 180.0;
                if (args["timeZone"] != null && args["timeZone"].Type != JTokenType.Null) payload["timeZone"] = Num(args, "timeZone", 0);
                var place = Str(args, "placeName");
                if (!string.IsNullOrWhiteSpace(place)) payload["placeName"] = place;
                if (payload["latitude"] == null && payload["longitude"] == null && payload["timeZone"] == null && payload["placeName"] == null)
                    throw new ToolFailure("Specify latitudeDeg, longitudeDeg, timeZone and/or placeName for updateSite.");
                lines.Add("Update SiteLocation #" + IdValue(site.Id) + " «" + (site.Name ?? "") + "»");
            }
            else throw new ToolFailure("action must be moveProjectBasePoint, moveSurveyPoint, setClippedProjectBasePoint, setClippedSurveyPoint, acquireCoordinates, rotateProjectBasePoint, or updateSite.");
            return Plan("Project location: " + action, lines, payload);
        }

        private JObject ApplyManageProjectLocation(UIApplication app, JObject payload)
        {
            var doc = RequireDoc(app);
            var action = (string)payload["action"] ?? "";
            var result = new JObject { ["applied"] = true, ["action"] = action };
            List<string> warnings;
            InTransaction(doc, "RevitIntelligentChat: project location", () =>
            {
                if (string.Equals(action, "acquireCoordinates", StringComparison.OrdinalIgnoreCase))
                {
                    doc.AcquireCoordinates(MakeId((long)payload["linkId"]));
                }
                else if (string.Equals(action, "updateSite", StringComparison.OrdinalIgnoreCase))
                {
                    var site = doc.GetElement(MakeId((long)payload["siteId"])) as SiteLocation;
                    if (site == null) throw new ToolFailure("SiteLocation not found.");
                    if (payload["latitude"] != null) site.Latitude = (double)payload["latitude"];
                    if (payload["longitude"] != null) site.Longitude = (double)payload["longitude"];
                    if (payload["timeZone"] != null) site.TimeZone = (double)payload["timeZone"];
                    if (payload["placeName"] != null) site.PlaceName = (string)payload["placeName"];
                }
                else if (string.Equals(action, "rotateProjectBasePoint", StringComparison.OrdinalIgnoreCase))
                {
                    var basePoint = BasePoint.GetProjectBasePoint(doc);
                    if (basePoint == null) throw new ToolFailure("Project base point not found.");
                    var angleRad = (double)payload["angleDeg"] * Math.PI / 180.0;
                    ElementTransformUtils.RotateElement(doc, basePoint.Id, Line.CreateUnbound(basePoint.Position, XYZ.BasisZ), angleRad);
                }
                else
                {
                    var isSurvey = action.IndexOf("Survey", StringComparison.OrdinalIgnoreCase) >= 0;
                    var point = isSurvey ? BasePoint.GetSurveyPoint(doc) : BasePoint.GetProjectBasePoint(doc);
                    if (point == null) throw new ToolFailure("Base point not found.");
                    if (action.StartsWith("move", StringComparison.OrdinalIgnoreCase))
                    {
                        var off = ToXyz(payload["offset"]);
                        ElementTransformUtils.MoveElement(doc, point.Id, off);
                    }
                    else if (action.StartsWith("setClipped", StringComparison.OrdinalIgnoreCase))
                    {
#if REVIT2021_OR_LATER
                        point.Clipped = (bool)payload["clipped"];
#endif
                    }
                }
                return 0;
            }, out warnings);
            result["projectBasePoint"] = BasePointJson(BasePoint.GetProjectBasePoint(doc));
            result["surveyPoint"] = BasePointJson(BasePoint.GetSurveyPoint(doc));
            if (string.Equals(action, "updateSite", StringComparison.OrdinalIgnoreCase))
            {
                var sites = new JArray();
                foreach (SiteLocation sl in new FilteredElementCollector(doc).OfClass(typeof(SiteLocation)).Cast<SiteLocation>())
                {
                    sites.Add(new JObject
                    {
                        ["id"] = IdValue(sl.Id), ["name"] = sl.Name ?? "", ["placeName"] = sl.PlaceName ?? "",
                        ["latitudeRad"] = sl.Latitude, ["longitudeRad"] = sl.Longitude, ["timeZone"] = sl.TimeZone,
                    });
                }
                result["sites"] = sites;
            }
            AddWarnings(result, warnings);
            return result;
        }

        // ---- view templates (duplicate/rename/delete) ----

        private static List<View> ViewsUsingTemplate(Document doc, ElementId templateId)
        {
            var list = new List<View>();
            foreach (View v in new FilteredElementCollector(doc).OfClass(typeof(View)).Cast<View>())
            {
                if (v.IsTemplate) continue;
                try { if (v.ViewTemplateId != null && IdValue(v.ViewTemplateId) == IdValue(templateId)) list.Add(v); }
                catch (Exception) { }
            }
            return list;
        }

        private static void CopyViewParameterValues(View source, View target)
        {
            if (source == null || target == null) return;
            foreach (Parameter sp in source.Parameters)
            {
                try
                {
                    if (sp == null || sp.Definition == null) continue;
                    Parameter tp = null;
                    try { tp = target.get_Parameter(sp.Definition); } catch (Exception) { }
                    if (tp == null)
                    {
                        foreach (Parameter candidate in target.Parameters)
                        {
                            if (candidate != null && candidate.Definition != null && string.Equals(candidate.Definition.Name, sp.Definition.Name, StringComparison.OrdinalIgnoreCase)
                                && candidate.StorageType == sp.StorageType)
                            {
                                tp = candidate;
                                break;
                            }
                        }
                    }
                    if (tp == null || tp.IsReadOnly || tp.StorageType != sp.StorageType) continue;
                    switch (sp.StorageType)
                    {
                        case StorageType.String:
                            var sv = sp.AsString();
                            if (sv != null && tp.AsString() != sv) tp.Set(sv);
                            break;
                        case StorageType.Integer:
                            var iv = sp.AsInteger();
                            if (tp.AsInteger() != iv) tp.Set(iv);
                            break;
                        case StorageType.Double:
                            var dv = sp.AsDouble();
                            if (Math.Abs(tp.AsDouble() - dv) > 1e-9) tp.Set(dv);
                            break;
                        case StorageType.ElementId:
                            var ev = sp.AsElementId();
                            if (ev != null && (tp.AsElementId() == null || IdValue(tp.AsElementId()) != IdValue(ev))) tp.Set(ev);
                            break;
                    }
                }
                catch (Exception) { }
            }
            try
            {
                var nonControlled = source.GetNonControlledTemplateParameterIds();
                if (nonControlled != null && nonControlled.Count > 0)
                    target.SetNonControlledTemplateParameterIds(new List<ElementId>(nonControlled));
            }
            catch (Exception) { }
        }

        private RevitWritePlan PrepareManageViewTemplates(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var action = RequiredStr(args, "action").Trim();
            var template = ResolveTemplate(doc, args, "templateId", "templateName");
            if (template == null) throw new ToolFailure("View template was not found (specify templateId or templateName).");
            var payload = new JObject { ["action"] = action, ["templateId"] = IdValue(template.Id) };
            var lines = new List<string>();
            if (string.Equals(action, "duplicate", StringComparison.OrdinalIgnoreCase))
            {
                var newName = RequiredStr(args, "newName");
                if (new FilteredElementCollector(doc).OfClass(typeof(View)).Cast<View>().Any(v => v.IsTemplate && string.Equals(v.Name ?? "", newName, StringComparison.OrdinalIgnoreCase)))
                    throw new ToolFailure("A view template named \"" + newName + "\" already exists.");
                payload["newName"] = newName;
                lines.Add("Duplicate view template «" + (template.Name ?? "") + "» → «" + newName + "»");
            }
            else if (string.Equals(action, "rename", StringComparison.OrdinalIgnoreCase))
            {
                var newName = RequiredStr(args, "newName");
                if (string.Equals(template.Name ?? "", newName, StringComparison.Ordinal))
                    return Plan("Rename view template", new[] { "The template name already matches." }, new JObject(), "The view template is already named \"" + newName + "\".");
                payload["newName"] = newName;
                lines.Add("Rename view template «" + (template.Name ?? "") + "» → «" + newName + "»");
            }
            else if (string.Equals(action, "delete", StringComparison.OrdinalIgnoreCase))
            {
                var used = ViewsUsingTemplate(doc, template.Id);
                lines.Add("Delete view template «" + (template.Name ?? "") + "» (id " + IdValue(template.Id) + ")");
                if (used.Count > 0)
                {
                    lines.Add("Views using it (" + used.Count + ") lose the template assignment");
                    lines.AddRange(used.Take(5).Select(v => "  «" + (v.Name ?? "") + "»"));
                }
            }
            else throw new ToolFailure("action must be duplicate, rename, or delete.");
            return Plan("View template: " + action, lines, payload);
        }

        private JObject ApplyManageViewTemplates(UIApplication app, JObject payload)
        {
            var doc = RequireDoc(app);
            var action = (string)payload["action"] ?? "";
            var templateId = MakeId((long)payload["templateId"]);
            var result = new JObject { ["applied"] = true, ["action"] = action };
            List<string> warnings;
            InTransaction(doc, "RevitIntelligentChat: view templates", () =>
            {
                var template = doc.GetElement(templateId) as View;
                if (template == null || !template.IsTemplate) throw new ToolFailure("View template not found.");
                if (string.Equals(action, "duplicate", StringComparison.OrdinalIgnoreCase))
                {
                    var newName = (string)payload["newName"];
                    View copy = null;
                    string directError = null;
                    try
                    {
                        var newId = template.Duplicate(ViewDuplicateOption.Duplicate);
                        copy = newId != null ? doc.GetElement(newId) as View : null;
                    }
                    catch (Exception ex) { directError = ex.Message; }
                    if (copy == null)
                    {
                        // Revit does not allow View.Duplicate on a view template. Build a temporary view of the same
                        // kind, apply the source template to inherit its settings, create a template from the view and
                        // delete the temporary view.
                        View temp = null;
                        ElementId tempId = null;
                        try
                        {
                            var vftId = template.GetTypeId();
                            var vft = vftId != null ? doc.GetElement(vftId) as ViewFamilyType : null;
                            if (template is ViewPlan planTemplate)
                            {
                                var level = planTemplate.GenLevel ?? DefaultLevel(doc);
                                if (vft == null) vft = FindViewFamilyType(doc, planTemplate.ViewType == ViewType.CeilingPlan ? ViewFamily.CeilingPlan : ViewFamily.FloorPlan);
                                if (vft == null) throw new ToolFailure("No plan view family type is available to duplicate the template.");
                                temp = ViewPlan.Create(doc, vft.Id, level.Id);
                            }
                            else if (template is View3D)
                            {
                                if (vft == null) vft = FindViewFamilyType(doc, ViewFamily.ThreeDimensional);
                                if (vft == null) throw new ToolFailure("No 3D view family type is available to duplicate the template.");
                                temp = View3D.CreateIsometric(doc, vft.Id);
                            }
                            else if (template is ViewDrafting)
                            {
                                if (vft == null) vft = FindViewFamilyType(doc, ViewFamily.Drafting);
                                if (vft == null) throw new ToolFailure("No drafting view family type is available to duplicate the template.");
                                temp = ViewDrafting.Create(doc, vft.Id);
                            }
                            else
                                throw new ToolFailure("This view template kind (" + template.ViewType + ") cannot be duplicated through the Revit API" + (string.IsNullOrEmpty(directError) ? "." : " (" + directError + ")."));
                            tempId = temp.Id;
                            temp.ViewTemplateId = template.Id;
                            try { temp.ApplyViewTemplateParameters(template); } catch (Exception) { }
                            copy = temp.CreateViewTemplate();
                            if (copy == null) throw new ToolFailure("Revit did not create a template from the temporary view.");
                            CopyViewParameterValues(template, copy);
                            copy.Name = newName;
                        }
                        catch (Exception ex)
                        {
                            if (ex is ToolFailure) throw;
                            throw new ToolFailure("Revit could not duplicate the view template: " + ex.Message + (string.IsNullOrEmpty(directError) ? "" : " (" + directError + ")"));
                        }
                        finally
                        {
                            try { if (temp != null && temp.IsValidObject) doc.Delete(tempId); } catch (Exception) { }
                        }
                    }
                    else
                        copy.Name = newName;
                    if (copy == null) throw new ToolFailure("Revit did not create the view template copy.");
                    result["templateId"] = IdValue(copy.Id);
                    result["name"] = copy.Name ?? "";
                }
                else if (string.Equals(action, "rename", StringComparison.OrdinalIgnoreCase))
                {
                    template.Name = (string)payload["newName"];
                    result["templateId"] = IdValue(template.Id);
                    result["name"] = template.Name ?? "";
                }
                else if (string.Equals(action, "delete", StringComparison.OrdinalIgnoreCase))
                {
                    var used = ViewsUsingTemplate(doc, template.Id);
                    var name = template.Name ?? "";
                    doc.Delete(template.Id);
                    result["deleted"] = true;
                    result["templateId"] = IdValue(templateId);
                    result["name"] = name;
                    result["affectedViews"] = new JArray(used.Select(v => IdValue(v.Id)));
                }
                return 0;
            }, out warnings);
            AddWarnings(result, warnings);
            return result;
        }
    }
}
