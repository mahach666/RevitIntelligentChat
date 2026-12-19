using System;
using System.Collections.Generic;
using System.Linq;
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
#if REVIT2022_OR_LATER
        private static ColorFillScheme ResolveColorFillScheme(Document doc, JObject args, string idField = "schemeId", string nameField = "name")
        {
            var all = new FilteredElementCollector(doc).OfClass(typeof(ColorFillScheme)).Cast<ColorFillScheme>().ToList();
            var id = OptLong(args, idField);
            if (id.HasValue)
            {
                var byId = all.FirstOrDefault(s => IdValue(s.Id) == id.Value);
                if (byId == null) throw new ToolFailure("ColorFillScheme with id " + id.Value + " not found.");
                return byId;
            }
            var name = Str(args, nameField);
            if (string.IsNullOrWhiteSpace(name)) throw new ToolFailure("Specify " + idField + " or " + nameField + ".");
            var exact = all.FirstOrDefault(s => string.Equals(s.Name ?? "", name, StringComparison.OrdinalIgnoreCase));
            if (exact != null) return exact;
            var partial = all.Where(s => (s.Name ?? "").IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0).ToList();
            if (partial.Count == 1) return partial[0];
            throw new ToolFailure("ColorFillScheme \"" + name + "\" " + (partial.Count == 0 ? "not found. Available: " + string.Join(", ", all.Select(s => s.Name)) : "is ambiguous: " + string.Join(", ", partial.Select(s => s.Name))));
        }

        private static JObject ColorFillSchemeJson(Document doc, ColorFillScheme scheme, bool includeEntries)
        {
            var obj = new JObject
            {
                ["id"] = IdValue(scheme.Id),
                ["name"] = scheme.Name ?? "",
                ["title"] = scheme.Title ?? "",
                ["categoryId"] = IdValue(scheme.CategoryId),
                ["category"] = Category.GetCategory(doc, scheme.CategoryId)?.Name ?? "",
                ["parameterDefinitionId"] = IdValue(scheme.ParameterDefinition),
                ["storageType"] = scheme.StorageType.ToString(),
                ["isByRange"] = scheme.IsByRange,
                ["isLinkedFilesIncluded"] = scheme.IsLinkedFilesIncluded,
            };
            if (includeEntries)
            {
                var entries = new JArray();
                foreach (var entry in scheme.GetEntries() ?? new List<ColorFillSchemeEntry>())
                {
                    if (entry == null) continue;
                    var eo = new JObject
                    {
                        ["caption"] = entry.Caption ?? "",
                        ["color"] = HexColor(entry.Color.Red, entry.Color.Green, entry.Color.Blue),
                        ["patternId"] = IdValue(entry.FillPatternId),
                        ["visible"] = entry.IsVisible,
                        ["inUse"] = entry.IsInUse,
                    };
                    try
                    {
                        if (scheme.StorageType == StorageType.String) eo["value"] = entry.GetStringValue();
                        else if (scheme.StorageType == StorageType.Integer) eo["value"] = entry.GetIntegerValue();
                        else if (scheme.StorageType == StorageType.Double) eo["value"] = entry.GetDoubleValue();
                        else if (scheme.StorageType == StorageType.ElementId) eo["value"] = IdValue(entry.GetElementIdValue());
                    }
                    catch (Exception) { }
                    entries.Add(eo);
                }
                obj["entries"] = entries;
            }
            return obj;
        }
#endif

        private RevitReadResult ListColorFillSchemes(UIApplication app, JObject args)
        {
#if REVIT2022_OR_LATER
            var doc = RequireDoc(app);
            var categoryFilter = Str(args, "category");
            Category filterCat = null;
            if (!string.IsNullOrWhiteSpace(categoryFilter)) filterCat = FindCategoryByPath(doc, categoryFilter, null);
            var rows = new List<object[]>();
            foreach (ColorFillScheme scheme in new FilteredElementCollector(doc).OfClass(typeof(ColorFillScheme)).Cast<ColorFillScheme>().OrderBy(s => s.Name))
            {
                var cat = Category.GetCategory(doc, scheme.CategoryId);
                if (filterCat != null && (cat == null || IdValue(cat.Id) != IdValue(filterCat.Id))) continue;
                rows.Add(new object[]
                {
                    IdValue(scheme.Id), scheme.Name ?? "", scheme.Title ?? "", cat?.Name ?? "", IdValue(scheme.ParameterDefinition),
                    scheme.StorageType.ToString(), scheme.IsByRange, scheme.GetEntries() != null ? scheme.GetEntries().Count : 0,
                });
            }
            return RevitReadResult.FromTable(new RevitTable("Color fill schemes", new[] { "id", "name", "title", "category", "parameterDefinitionId", "storageType", "isByRange", "entries" }, rows));
#else
            throw new ToolFailure("Color fill schemes are available starting with Revit 2022.");
#endif
        }

        private RevitWritePlan PrepareManageColorFillSchemes(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var action = RequiredStr(args, "action").Trim();
            var payload = new JObject { ["action"] = action };
            var lines = new List<string>();
#if REVIT2022_OR_LATER
            if (string.Equals(action, "duplicate", StringComparison.OrdinalIgnoreCase))
            {
                var sourceArgs = new JObject { ["schemeId"] = args["sourceId"], ["name"] = args["sourceName"] };
                var source = ResolveColorFillScheme(doc, sourceArgs, "schemeId", "name");
                var name = RequiredStr(args, "name");
                if (new FilteredElementCollector(doc).OfClass(typeof(ColorFillScheme)).Cast<ColorFillScheme>().Any(s => string.Equals(s.Name ?? "", name, StringComparison.OrdinalIgnoreCase)))
                    throw new ToolFailure("A color fill scheme named \"" + name + "\" already exists.");
                payload["sourceId"] = IdValue(source.Id);
                payload["name"] = name;
                lines.Add("Duplicate color fill scheme «" + (source.Name ?? "") + "» (#" + IdValue(source.Id) + ") → «" + name + "»");
            }
            else if (string.Equals(action, "update", StringComparison.OrdinalIgnoreCase))
            {
                var scheme = ResolveColorFillScheme(doc, args);
                payload["schemeId"] = IdValue(scheme.Id);
                if (args["title"] != null && args["title"].Type != JTokenType.Null) payload["title"] = (string)args["title"];
                if (args["isByRange"] != null && args["isByRange"].Type != JTokenType.Null) payload["isByRange"] = (bool)args["isByRange"];
                var entriesIn = args["entries"] as JArray;
                if (entriesIn != null && entriesIn.Count > 0)
                {
                    var replaceEntries = args["replaceEntries"] == null || args["replaceEntries"].Type == JTokenType.Null || Bool(args, "replaceEntries", true);
                    payload["replaceEntries"] = replaceEntries;
                    var entriesOut = new JArray();
                    foreach (JObject e in entriesIn.OfType<JObject>())
                    {
                        var caption = RequiredStr(e, "caption");
                        var eo = new JObject { ["caption"] = caption };
                        var color = ParseColorToken(e, "color");
                        if (color != null) eo["color"] = new JArray(color.Red, color.Green, color.Blue);
                        var patternName = Str(e, "patternName");
                        if (!string.IsNullOrWhiteSpace(patternName))
                        {
                            var pid = ResolveFillPattern(doc, patternName);
                            if (pid == null) throw new ToolFailure("Fill pattern not found: " + patternName + ". Create it with manage_patterns first.");
                            eo["patternId"] = IdValue(pid);
                        }
                        if (e["visible"] != null && e["visible"].Type != JTokenType.Null) eo["visible"] = (bool)e["visible"];
                        if (e["value"] != null && e["value"].Type != JTokenType.Null) eo["value"] = e["value"].DeepClone();
                        entriesOut.Add(eo);
                    }
                    payload["entries"] = entriesOut;
                }
                if (payload["title"] == null && payload["isByRange"] == null && payload["entries"] == null)
                    throw new ToolFailure("Specify title, isByRange and/or entries for update.");
                lines.Add("Update color fill scheme «" + (scheme.Name ?? "") + "» (#" + IdValue(scheme.Id) + ")" + (payload["entries"] != null ? ", " + ((JArray)payload["entries"]).Count + " entries (" + ((bool)payload["replaceEntries"] ? "replace: entries not listed are removed where Revit allows it" : "update/add: unlisted entries are kept") + ")" : ""));
            }
            else if (string.Equals(action, "delete", StringComparison.OrdinalIgnoreCase))
            {
                var scheme = ResolveColorFillScheme(doc, args);
                payload["schemeId"] = IdValue(scheme.Id);
                lines.Add("Delete color fill scheme «" + (scheme.Name ?? "") + "» (#" + IdValue(scheme.Id) + ")");
            }
#if REVIT2022_OR_LATER
            else if (string.Equals(action, "apply", StringComparison.OrdinalIgnoreCase))
            {
                var scheme = ResolveColorFillScheme(doc, args);
                var view = ResolveView(doc, args);
                if (view == null) throw new ToolFailure("viewId is required for apply.");
                var category = FindCategoryByPath(doc, RequiredStr(args, "category"), null);
                bool can;
                try { can = view.CanApplyColorFillScheme(category.Id, scheme.Id); }
                catch (Exception ex) { throw new ToolFailure("Could not check color fill scheme applicability: " + ex.Message); }
                if (!can) throw new ToolFailure("The view does not allow color fill scheme «" + (scheme.Name ?? "") + "» for category «" + (category.Name ?? "") + "».");
                payload["schemeId"] = IdValue(scheme.Id);
                payload["viewId"] = IdValue(view.Id);
                payload["categoryId"] = IdValue(category.Id);
                lines.Add("Apply color fill scheme «" + (scheme.Name ?? "") + "» to view «" + (view.Name ?? "") + "» for category «" + (category.Name ?? "") + "»");
            }
            else if (string.Equals(action, "createLegend", StringComparison.OrdinalIgnoreCase))
            {
                var scheme = ResolveColorFillScheme(doc, args);
                var view = ResolveView(doc, args);
                if (view == null) throw new ToolFailure("viewId is required for createLegend.");
                var category = FindCategoryByPath(doc, RequiredStr(args, "category"), null);
                var origin = args["origin"] != null ? ToXyz(args["origin"]) : new XYZ(0, 0, 0);
                payload["schemeId"] = IdValue(scheme.Id);
                payload["viewId"] = IdValue(view.Id);
                payload["categoryId"] = IdValue(category.Id);
                payload["origin"] = PointJson(origin);
                lines.Add("Create color fill legend in view «" + (view.Name ?? "") + "» for category «" + (category.Name ?? "") + "» (" + (scheme.Name ?? "") + ") at " + PointJson(origin).ToString(Newtonsoft.Json.Formatting.None));
            }
#endif
#endif
            if (!string.Equals(action, "duplicate", StringComparison.OrdinalIgnoreCase) && !string.Equals(action, "update", StringComparison.OrdinalIgnoreCase) && !string.Equals(action, "delete", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(action, "apply", StringComparison.OrdinalIgnoreCase) && !string.Equals(action, "createLegend", StringComparison.OrdinalIgnoreCase))
                throw new ToolFailure("action must be duplicate, update, delete, apply, or createLegend.");
            if (lines.Count == 0)
                throw new ToolFailure("Color fill schemes require Revit 2022 or later.");
            return Plan("Color fill scheme: " + action, lines, payload);
        }

        private JObject ApplyManageColorFillSchemes(UIApplication app, JObject payload)
        {
            var doc = RequireDoc(app);
            var action = (string)payload["action"] ?? "";
            var result = new JObject { ["applied"] = true, ["action"] = action };
            long rereadSchemeId = 0;
            List<string> warnings;
            InTransaction(doc, "RevitIntelligentChat: color fill schemes", () =>
            {
#if REVIT2022_OR_LATER
                if (string.Equals(action, "duplicate", StringComparison.OrdinalIgnoreCase))
                {
                    var source = doc.GetElement(MakeId((long)payload["sourceId"])) as ColorFillScheme;
                    if (source == null) throw new ToolFailure("Source ColorFillScheme not found.");
                    var newId = source.Duplicate((string)payload["name"]);
                    var created = newId != null ? doc.GetElement(newId) as ColorFillScheme : null;
                    if (created == null) throw new ToolFailure("Revit did not duplicate the color fill scheme.");
                    rereadSchemeId = IdValue(created.Id);
                    result = ColorFillSchemeJson(doc, created, true);
                    result["applied"] = true;
                    result["action"] = action;
                }
                else if (string.Equals(action, "update", StringComparison.OrdinalIgnoreCase))
                {
                    var scheme = doc.GetElement(MakeId((long)payload["schemeId"])) as ColorFillScheme;
                    if (scheme == null) throw new ToolFailure("ColorFillScheme not found.");
                    if (payload["title"] != null) scheme.Title = (string)payload["title"];
                    if (payload["isByRange"] != null) scheme.IsByRange = (bool)payload["isByRange"];
                    if (payload["entries"] is JArray entriesIn)
                    {
                        var oldEntries = scheme.GetEntries() ?? new List<ColorFillSchemeEntry>();
                        Func<ColorFillSchemeEntry, string> valueKey = e =>
                        {
                            try
                            {
                                if (scheme.StorageType == StorageType.String) return "s:" + (e.GetStringValue() ?? "");
                                if (scheme.StorageType == StorageType.Integer) return "i:" + e.GetIntegerValue().ToString(System.Globalization.CultureInfo.InvariantCulture);
                                if (scheme.StorageType == StorageType.Double) return "d:" + e.GetDoubleValue().ToString("R", System.Globalization.CultureInfo.InvariantCulture);
                                if (scheme.StorageType == StorageType.ElementId) return "e:" + IdValue(e.GetElementIdValue()).ToString(System.Globalization.CultureInfo.InvariantCulture);
                            }
                            catch (Exception) { }
                            return "?";
                        };
                        var defaultPattern = ElementId.InvalidElementId;
                        foreach (var o in oldEntries)
                        {
                            try { if (o != null && o.FillPatternId != null && o.FillPatternId != ElementId.InvalidElementId) { defaultPattern = o.FillPatternId; break; } } catch (Exception) { }
                        }
                        var replaceEntries = payload["replaceEntries"] == null || (bool)payload["replaceEntries"];
                        var entries = new List<ColorFillSchemeEntry>();
                        var inputKeys = new HashSet<string>();
                        foreach (JObject e in entriesIn.OfType<JObject>())
                        {
                            var entry = new ColorFillSchemeEntry(scheme.StorageType);
                            entry.Caption = e["caption"] != null ? (string)e["caption"] : "";
                            if (e["color"] != null)
                            {
                                var a = (JArray)e["color"];
                                entry.Color = new Color((byte)(int)a[0], (byte)(int)a[1], (byte)(int)a[2]);
                            }
                            if (e["patternId"] != null) entry.FillPatternId = MakeId((long)e["patternId"]);
                            if (e["visible"] != null) entry.IsVisible = (bool)e["visible"];
                            if (e["value"] != null && e["value"].Type != JTokenType.Null)
                            {
                                var val = e["value"];
                                if (scheme.StorageType == StorageType.String) entry.SetStringValue(val.ToString());
                                else if (scheme.StorageType == StorageType.Integer) entry.SetIntegerValue(val.Value<int>());
                                else if (scheme.StorageType == StorageType.Double) entry.SetDoubleValue(val.Value<double>());
                                else if (scheme.StorageType == StorageType.ElementId) entry.SetElementIdValue(MakeId(val.Value<long>()));
                            }
                            var key = valueKey(entry);
                            inputKeys.Add(key);
                            var old = oldEntries.FirstOrDefault(o => o != null && valueKey(o) == key);
                            if (e["color"] == null && old != null) { try { entry.Color = old.Color; } catch (Exception) { } }
                            if (e["patternId"] == null)
                            {
                                var pat = old != null && old.FillPatternId != null && old.FillPatternId != ElementId.InvalidElementId ? old.FillPatternId : defaultPattern;
                                if (pat != null && pat != ElementId.InvalidElementId) { try { entry.FillPatternId = pat; } catch (Exception) { } }
                            }
                            if (e["visible"] == null) { try { entry.IsVisible = old != null ? old.IsVisible : true; } catch (Exception) { } }
                            entries.Add(entry);
                        }
                        if (!replaceEntries)
                        {
                            // Keep unlisted existing entries: SetEntries removes unused entries that are not in the input,
                            // so pass copies of all existing entries that were not specified.
                            var oldKeys = new List<string>();
                            foreach (var old in oldEntries) oldKeys.Add(old == null ? null : valueKey(old));
                            foreach (var preserveIndex in RevitToolLogic.PreserveExistingEntryIndexes(oldKeys, inputKeys, replaceEntries))
                            {
                                var old = oldEntries[preserveIndex];
                                if (old == null) continue;
                                var key = oldKeys[preserveIndex];
                                if (string.IsNullOrEmpty(key) || key == "?") continue;
                                try
                                {
                                    var copy = new ColorFillSchemeEntry(scheme.StorageType);
                                    copy.Caption = old.Caption ?? "";
                                    try { copy.Color = old.Color; } catch (Exception) { }
                                    try { copy.FillPatternId = old.FillPatternId; } catch (Exception) { }
                                    try { copy.IsVisible = old.IsVisible; } catch (Exception) { }
                                    if (scheme.StorageType == StorageType.String) copy.SetStringValue(old.GetStringValue() ?? "");
                                    else if (scheme.StorageType == StorageType.Integer) copy.SetIntegerValue(old.GetIntegerValue());
                                    else if (scheme.StorageType == StorageType.Double) copy.SetDoubleValue(old.GetDoubleValue());
                                    else if (scheme.StorageType == StorageType.ElementId) copy.SetElementIdValue(old.GetElementIdValue());
                                    entries.Add(copy);
                                }
                                catch (Exception) { }
                            }
                        }
                        scheme.SetEntries(entries);
                    }
                    rereadSchemeId = IdValue(scheme.Id);
                    result = ColorFillSchemeJson(doc, scheme, true);
                    result["applied"] = true;
                    result["action"] = action;
                }
                else if (string.Equals(action, "delete", StringComparison.OrdinalIgnoreCase))
                {
                    var schemeId = MakeId((long)payload["schemeId"]);
                    var scheme = doc.GetElement(schemeId) as ColorFillScheme;
                    if (scheme == null) throw new ToolFailure("ColorFillScheme not found.");
                    var name = scheme.Name ?? "";
                    doc.Delete(schemeId);
                    result = new JObject { ["applied"] = true, ["action"] = action, ["deleted"] = true, ["schemeId"] = IdValue(schemeId), ["name"] = name };
                }
#if REVIT2022_OR_LATER
                else if (string.Equals(action, "apply", StringComparison.OrdinalIgnoreCase))
                {
                    var view = doc.GetElement(MakeId((long)payload["viewId"])) as View;
                    if (view == null) throw new ToolFailure("View not found.");
                    view.SetColorFillSchemeId(MakeId((long)payload["categoryId"]), MakeId((long)payload["schemeId"]));
                    result["schemeId"] = payload["schemeId"];
                    result["viewId"] = payload["viewId"];
                    result["categoryId"] = payload["categoryId"];
                    result["appliedSchemeId"] = IdValue(view.GetColorFillSchemeId(MakeId((long)payload["categoryId"])));
                }
                else if (string.Equals(action, "createLegend", StringComparison.OrdinalIgnoreCase))
                {
                    var legend = ColorFillLegend.Create(doc, MakeId((long)payload["viewId"]), MakeId((long)payload["categoryId"]), ToXyz(payload["origin"]));
                    if (legend == null) throw new ToolFailure("Revit did not create the color fill legend.");
                    result["legendId"] = IdValue(legend.Id);
                    result["viewId"] = payload["viewId"];
                    result["categoryId"] = payload["categoryId"];
                }
#endif
#endif
                return 0;
            }, out warnings);
#if REVIT2022_OR_LATER
            if (rereadSchemeId > 0)
            {
                var committed = doc.GetElement(MakeId(rereadSchemeId)) as ColorFillScheme;
                if (committed != null)
                {
                    var state = ColorFillSchemeJson(doc, committed, true);
                    state["applied"] = result["applied"];
                    state["action"] = result["action"];
                    if (result["problems"] != null) state["problems"] = result["problems"];
                    result = state;
                }
            }
#endif
            AddWarnings(result, warnings);
            return result;
        }
    }
}
