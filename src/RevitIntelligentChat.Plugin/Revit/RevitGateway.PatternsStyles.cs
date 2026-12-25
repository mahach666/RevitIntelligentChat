using System;
using System.Collections.Generic;
using System.Globalization;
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
        // ---- shared color/category helpers ----

        private static Color ParseColorToken(JToken token, string what)
        {
            if (token == null || token.Type == JTokenType.Null)
                return null;
            if (token.Type == JTokenType.String)
            {
                byte r, g, b;
                if (TryParseHexColor((string)token, out r, out g, out b))
                    return new Color(r, g, b);
            }
            var arr = token as JArray;
            if (arr != null && arr.Count >= 3)
            {
                var r = Math.Max(0, Math.Min(255, arr[0].Value<int>()));
                var g = Math.Max(0, Math.Min(255, arr[1].Value<int>()));
                var b = Math.Max(0, Math.Min(255, arr[2].Value<int>()));
                return new Color((byte)r, (byte)g, (byte)b);
            }
            if (token is JObject obj && obj["r"] != null && obj["g"] != null && obj["b"] != null)
            {
                var r = Math.Max(0, Math.Min(255, obj["r"].Value<int>()));
                var g = Math.Max(0, Math.Min(255, obj["g"].Value<int>()));
                var b = Math.Max(0, Math.Min(255, obj["b"].Value<int>()));
                return new Color((byte)r, (byte)g, (byte)b);
            }
            throw new ToolFailure(what + " must be a color as #RRGGBB, [r,g,b] or {r,g,b}.");
        }

        private static Color ParseColorToken(JObject obj, string key)
        {
            return obj == null || obj[key] == null || obj[key].Type == JTokenType.Null ? null : ParseColorToken(obj[key], key);
        }

        private static Category FindCategoryByPath(Document doc, string categoryText, string subcategoryText)
        {
            if (string.IsNullOrWhiteSpace(categoryText) && string.IsNullOrWhiteSpace(subcategoryText))
                throw new ToolFailure("category is required.");
            Category root = null;
            var text = (categoryText ?? "").Trim();
            if (text.Length > 0)
            {
                BuiltInCategory bic;
                if (Enum.TryParse(text, true, out bic))
                {
                    try { root = doc.Settings.Categories.get_Item(bic); } catch (Exception) { }
                }
                if (root == null)
                    root = FindCategoryInMap(doc.Settings.Categories, NormalizeName(text));
                if (root == null)
                    throw new ToolFailure("Category \"" + categoryText + "\" not found. Use a BuiltInCategory name (OST_Walls) or an existing category name.");
            }
            Category current = root;
            var subText = (subcategoryText ?? "").Trim();
            if (subText.Length > 0)
            {
                if (current == null)
                {
                    // Search all categories and subcategories by subcategory name.
                    foreach (Category top in doc.Settings.Categories)
                    {
                        var found = FindCategoryInMap(top.SubCategories, NormalizeName(subText));
                        if (found != null) { current = found; break; }
                    }
                    if (current == null) throw new ToolFailure("Subcategory \"" + subcategoryText + "\" not found.");
                }
                else
                {
                    var parts = subText.Split(new[] { '/', '\\' }, StringSplitOptions.RemoveEmptyEntries);
                    foreach (var part in parts)
                    {
                        var next = FindCategoryInMap(current.SubCategories, NormalizeName(part));
                        if (next == null)
                            throw new ToolFailure("Subcategory \"" + part + "\" not found under category \"" + (current.Name ?? "") + "\".");
                        current = next;
                    }
                }
            }
            if (current == null) throw new ToolFailure("Category not found.");
            return current;
        }

        private static string NormalizeName(string text)
        {
            return new string((text ?? "").Where(c => !char.IsWhiteSpace(c) && c != '_' && c != '-').ToArray()).ToLowerInvariant();
        }

        private static Category FindCategoryInMap(CategoryNameMap map, string normalizedName)
        {
            if (map == null) return null;
            Category partial = null;
            foreach (Category c in map)
            {
                var name = NormalizeName(c.Name);
                if (name == normalizedName) return c;
                if (partial == null && name.IndexOf(normalizedName, StringComparison.OrdinalIgnoreCase) >= 0) partial = c;
            }
            return partial;
        }

        private static Category ResolveCategoryByIdOrPath(Document doc, JObject item)
        {
            var id = OptLong(item, "categoryId");
            if (id.HasValue)
            {
                try
                {
                    var byId = Category.GetCategory(doc, MakeId(id.Value));
                    if (byId != null) return byId;
                }
                catch (Exception) { }
                throw new ToolFailure("Category with id " + id.Value + " not found.");
            }
            return FindCategoryByPath(doc, Str(item, "category"), Str(item, "subcategory"));
        }

        // ---- manage_patterns ----

        private sealed class FillPatternReferenceReport
        {
            public int Count;
            public readonly List<string> Examples = new List<string>();
            private readonly HashSet<string> _seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            public void Add(string label)
            {
                if (string.IsNullOrWhiteSpace(label)) return;
                Count++;
                if (Examples.Count < 8 && _seen.Add(label)) Examples.Add(label);
            }
        }

        private static FillPatternElement FindFillPatternElementByName(Document doc, string name)
        {
            return new FilteredElementCollector(doc).OfClass(typeof(FillPatternElement)).Cast<FillPatternElement>()
                .FirstOrDefault(e => string.Equals(e.Name ?? "", name, StringComparison.OrdinalIgnoreCase));
        }

        private static bool PatternIdIs(ElementId id, long targetValue)
        {
            return id != null && id != ElementId.InvalidElementId && IdValue(id) == targetValue;
        }

        private static bool OverrideUsesFillPattern(OverrideGraphicSettings ogs, long patternIdValue)
        {
            if (ogs == null) return false;
            try { if (PatternIdIs(ogs.SurfaceForegroundPatternId, patternIdValue)) return true; } catch (Exception) { }
            try { if (PatternIdIs(ogs.SurfaceBackgroundPatternId, patternIdValue)) return true; } catch (Exception) { }
            try { if (PatternIdIs(ogs.CutForegroundPatternId, patternIdValue)) return true; } catch (Exception) { }
            try { if (PatternIdIs(ogs.CutBackgroundPatternId, patternIdValue)) return true; } catch (Exception) { }
            return false;
        }

        /// <summary>
        /// Finds references to a fill pattern that would be lost if the pattern were deleted and recreated
        /// with another target: materials, filled region types, color fill schemes, element parameters and
        /// view filter/category/element overrides.
        /// </summary>
        private static FillPatternReferenceReport FindFillPatternReferences(Document doc, ElementId patternId)
        {
            var report = new FillPatternReferenceReport();
            var idVal = IdValue(patternId);
            if (idVal == 0) return report;
            foreach (Material mat in new FilteredElementCollector(doc).OfClass(typeof(Material)).Cast<Material>())
            {
                try
                {
                    var name = mat.Name ?? "";
                    if (PatternIdIs(mat.SurfaceForegroundPatternId, idVal)) report.Add("material «" + name + "» (surface foreground)");
                    if (PatternIdIs(mat.SurfaceBackgroundPatternId, idVal)) report.Add("material «" + name + "» (surface background)");
                    if (PatternIdIs(mat.CutForegroundPatternId, idVal)) report.Add("material «" + name + "» (cut foreground)");
                    if (PatternIdIs(mat.CutBackgroundPatternId, idVal)) report.Add("material «" + name + "» (cut background)");
                }
                catch (Exception) { }
            }
            foreach (FilledRegionType frt in new FilteredElementCollector(doc).OfClass(typeof(FilledRegionType)).Cast<FilledRegionType>())
            {
                try
                {
                    var name = frt.Name ?? "";
                    if (PatternIdIs(frt.ForegroundPatternId, idVal)) report.Add("filled region type «" + name + "» (foreground)");
                    if (PatternIdIs(frt.BackgroundPatternId, idVal)) report.Add("filled region type «" + name + "» (background)");
                }
                catch (Exception) { }
            }
#if REVIT2022_OR_LATER
            foreach (ColorFillScheme scheme in new FilteredElementCollector(doc).OfClass(typeof(ColorFillScheme)).Cast<ColorFillScheme>())
            {
                try
                {
                    foreach (var entry in scheme.GetEntries() ?? new List<ColorFillSchemeEntry>())
                    {
                        if (entry != null && PatternIdIs(entry.FillPatternId, idVal))
                        {
                            report.Add("color fill scheme «" + (scheme.Name ?? "") + "»");
                            break;
                        }
                    }
                }
                catch (Exception) { }
            }
#endif
            var allElements = new FilteredElementCollector(doc).WhereElementIsNotElementType().ToElements()
                .Concat(new FilteredElementCollector(doc).WhereElementIsElementType().ToElements()).ToList();
            foreach (var e in allElements)
            {
                if (e == null) continue;
                try
                {
                    foreach (Parameter p in e.Parameters)
                    {
                        if (p == null || p.StorageType != StorageType.ElementId) continue;
                        if (!PatternIdIs(p.AsElementId(), idVal)) continue;
                        report.Add("element #" + IdValue(e.Id) + " " + (SafeName(e) ?? "") + " parameter «" + (p.Definition != null ? p.Definition.Name : "") + "»");
                    }
                }
                catch (Exception) { }
            }
            var categoryIds = PurgeCategoryIds(doc);
            foreach (View v in new FilteredElementCollector(doc).OfClass(typeof(View)).Cast<View>())
            {
                if (v == null || !PurgeViewSupportsGraphicOverrides(v)) continue;
                var viewName = v.Name ?? "";
                try
                {
                    foreach (var fid in v.GetFilters())
                    {
                        try { if (OverrideUsesFillPattern(v.GetFilterOverrides(fid), idVal)) report.Add("view «" + viewName + "» filter override"); } catch (Exception) { }
                    }
                }
                catch (Exception) { }
                foreach (var cid in categoryIds)
                {
                    try
                    {
                        if (OverrideUsesFillPattern(v.GetCategoryOverrides(cid), idVal))
                        {
                            report.Add("view «" + viewName + "» category override");
                            break;
                        }
                    }
                    catch (Exception) { }
                }
                if (v.IsTemplate) continue;
                List<ElementId> elementIds;
                try { elementIds = new FilteredElementCollector(doc, v.Id).WhereElementIsNotElementType().ToElementIds().ToList(); }
                catch (Exception) { continue; }
                foreach (var eid in elementIds)
                {
                    try
                    {
                        if (OverrideUsesFillPattern(v.GetElementOverrides(eid), idVal))
                        {
                            report.Add("view «" + viewName + "» element override");
                            break;
                        }
                    }
                    catch (Exception) { }
                }
            }
            return report;
        }

        private static string FillPatternReferenceMessage(string name, FillPatternElement existing, FillPatternReferenceReport report)
        {
            return "Fill pattern «" + name + "» (#" + IdValue(existing.Id) + ") is used by " + report.Count + " reference(s): "
                + string.Join("; ", report.Examples) + (report.Count > report.Examples.Count ? "; ..." : "")
                + ". Changing its target would recreate the pattern and lose these references, so it was not changed. Clear these references or create a pattern with another name and reassign them first.";
        }

        private RevitWritePlan PrepareManagePatterns(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var linePatterns = new JArray();
            var fillPatterns = new JArray();
            var lines = new List<string>();
            foreach (JObject item in (args["linePatterns"] as JArray ?? new JArray()).OfType<JObject>())
            {
                var name = RequiredStr(item, "name");
                var segsIn = item["segments"] as JArray;
                if (segsIn == null || segsIn.Count == 0) throw new ToolFailure("Line pattern \"" + name + "\" requires segments.");
                var segsOut = new JArray();
                foreach (JObject seg in segsIn.OfType<JObject>())
                {
                    var typeText = RequiredStr(seg, "type");
                    LinePatternSegmentType type;
                    if (!Enum.TryParse(typeText, true, out type) || type == LinePatternSegmentType.Invalid)
                        throw new ToolFailure("Line pattern \"" + name + "\" segment type must be Dash, Space or Dot.");
                    var length = Num(seg, "lengthMm", 0);
                    if (length <= 0) throw new ToolFailure("Line pattern \"" + name + "\" segment lengthMm must be positive.");
                    segsOut.Add(new JObject { ["type"] = type.ToString(), ["lengthMm"] = length });
                }
                linePatterns.Add(new JObject { ["name"] = name, ["segments"] = segsOut });
                lines.Add("Line pattern «" + name + "»: " + segsOut.Count + " segment(s)");
            }
            foreach (JObject item in (args["fillPatterns"] as JArray ?? new JArray()).OfType<JObject>())
            {
                var name = RequiredStr(item, "name");
                var targetText = Str(item, "target", "Drafting") ?? "Drafting";
                FillPatternTarget target;
                if (!Enum.TryParse(targetText, true, out target) || target == FillPatternTarget.None)
                    throw new ToolFailure("Fill pattern \"" + name + "\" target must be Drafting or Model.");
                var orientText = Str(item, "orientation", "ToView") ?? "ToView";
                FillPatternHostOrientation orientation;
                if (!Enum.TryParse(orientText, true, out orientation))
                    throw new ToolFailure("Fill pattern \"" + name + "\" orientation must be ToView, AsText or ToHost.");
                var angle = Num(item, "angleDeg", 0);
                var spacing1 = Num(item, "spacing1Mm", 0);
                if (spacing1 <= 0) throw new ToolFailure("Fill pattern \"" + name + "\" spacing1Mm must be positive.");
                var spacing2 = OptNum(item, "spacing2Mm");
                if (spacing2.HasValue && spacing2.Value <= 0) throw new ToolFailure("Fill pattern \"" + name + "\" spacing2Mm must be positive when specified.");
                var shift = OptNum(item, "shiftMm") ?? 0;
                var entry = new JObject
                {
                    ["name"] = name,
                    ["target"] = target.ToString(),
                    ["orientation"] = orientation.ToString(),
                    ["angleDeg"] = angle,
                    ["spacing1Mm"] = spacing1,
                    ["shiftMm"] = shift,
                };
                if (spacing2.HasValue) entry["spacing2Mm"] = spacing2.Value;
                var existing = FindFillPatternElementByName(doc, name);
                var actionNote = "";
                if (existing == null)
                {
                    actionNote = " — new pattern";
                }
                else
                {
                    var current = existing.GetFillPattern();
                    if (current != null && !current.Target.Equals(target))
                    {
                        var references = FindFillPatternReferences(doc, existing.Id);
                        if (references.Count > 0) throw new ToolFailure(FillPatternReferenceMessage(name, existing, references));
                        actionNote = " — target change " + current.Target + " → " + target + ": recreated (no references; rollback restores the original on failure)";
                    }
                    else actionNote = " — updates existing pattern";
                }
                fillPatterns.Add(entry);
                lines.Add("Fill pattern «" + name + "» (" + target + ", " + orientation + "): angle " + angle.ToString("0.###", CultureInfo.InvariantCulture) + "°, spacing " + spacing1.ToString("0.###", CultureInfo.InvariantCulture) + " mm" + (spacing2.HasValue ? " × " + spacing2.Value.ToString("0.###", CultureInfo.InvariantCulture) + " mm" : "") + (Math.Abs(shift) > 1e-9 ? ", shift " + shift.ToString("0.###", CultureInfo.InvariantCulture) + " mm" : "") + actionNote);
            }
            if (linePatterns.Count == 0 && fillPatterns.Count == 0)
                throw new ToolFailure("No patterns specified (linePatterns or fillPatterns).");
            return Plan("Create/update patterns", lines.Take(30), new JObject { ["linePatterns"] = linePatterns, ["fillPatterns"] = fillPatterns });
        }

        private JObject ApplyManagePatterns(UIApplication app, JObject payload)
        {
            var doc = RequireDoc(app);
            var results = new JArray();
            var problems = new JArray();
            List<string> warnings;
            InTransaction(doc, "RevitIntelligentChat: patterns", () =>
            {
                foreach (JObject item in (payload["linePatterns"] as JArray ?? new JArray()).OfType<JObject>())
                {
                    var name = (string)item["name"];
                    try
                    {
                        var pattern = new LinePattern(name);
                        var segments = new List<LinePatternSegment>();
                        foreach (JObject seg in ((JArray)item["segments"]).OfType<JObject>())
                        {
                            LinePatternSegmentType type;
                            Enum.TryParse((string)seg["type"], true, out type);
                            var segLength = type == LinePatternSegmentType.Dot ? 0.0 : FromMm((double)seg["lengthMm"]);
                            segments.Add(new LinePatternSegment(type, segLength));
                        }
                        pattern.SetSegments(segments);
                        var existing = LinePatternElement.GetLinePatternElementByName(doc, name)
                            ?? new FilteredElementCollector(doc).OfClass(typeof(LinePatternElement)).Cast<LinePatternElement>().FirstOrDefault(e => string.Equals(e.Name ?? "", name, StringComparison.OrdinalIgnoreCase));
                        var updated = existing != null;
                        if (existing != null)
                        {
                            try { existing.SetLinePattern(pattern); }
                            catch (Exception ex)
                            {
                                problems.Add(new JObject { ["kind"] = "linePattern", ["name"] = name, ["reason"] = ex.Message });
                                continue;
                            }
                            results.Add(new JObject { ["kind"] = "linePattern", ["id"] = IdValue(existing.Id), ["name"] = existing.Name ?? name, ["updated"] = true, ["segments"] = item["segments"].DeepClone() });
                        }
                        else
                        {
                            var created = LinePatternElement.Create(doc, pattern);
                            if (created == null) throw new ToolFailure("Revit did not create the line pattern.");
                            results.Add(new JObject { ["kind"] = "linePattern", ["id"] = IdValue(created.Id), ["name"] = created.Name ?? name, ["updated"] = false, ["segments"] = item["segments"].DeepClone() });
                        }
                    }
                    catch (Exception ex)
                    {
                        problems.Add(new JObject { ["kind"] = "linePattern", ["name"] = name, ["reason"] = ex.Message });
                    }
                }
                foreach (JObject item in (payload["fillPatterns"] as JArray ?? new JArray()).OfType<JObject>())
                {
                    var name = (string)item["name"];
                    try
                    {
                        FillPatternTarget target;
                        Enum.TryParse((string)item["target"], true, out target);
                        FillPatternHostOrientation orientation;
                        Enum.TryParse((string)item["orientation"], true, out orientation);
                        var angleRad = (double)item["angleDeg"] * Math.PI / 180.0;
                        FillPattern pattern;
                        if (item["spacing2Mm"] != null)
                            pattern = new FillPattern(name, target, orientation, angleRad, FromMm((double)item["spacing1Mm"]), FromMm((double)item["spacing2Mm"]));
                        else
                            pattern = new FillPattern(name, target, orientation, angleRad, FromMm((double)item["spacing1Mm"]));
                        var shift = item["shiftMm"] != null ? (double)item["shiftMm"] : 0.0;
                        if (Math.Abs(shift) > 1e-9)
                        {
                            for (var gi = 0; gi < pattern.GridCount; gi++)
                            {
                                var grid = pattern.GetFillGrid(gi);
                                grid.Shift = FromMm(shift);
                                pattern.SetFillGrid(gi, grid);
                            }
                        }
                        var existing = FindFillPatternElementByName(doc, name);
                        var updated = existing != null;
                        if (existing != null)
                        {
                            var current = existing.GetFillPattern();
                            if (current != null && !current.Target.Equals(target))
                            {
                                var references = FindFillPatternReferences(doc, existing.Id);
                                if (references.Count > 0)
                                {
                                    problems.Add(new JObject { ["kind"] = "fillPattern", ["name"] = name, ["reason"] = FillPatternReferenceMessage(name, existing, references) });
                                    continue;
                                }
                                // Revit does not allow changing the target of an existing pattern in place.
                                // Replace it atomically: delete the old pattern and create the new one (same name)
                                // inside a subtransaction; on any failure roll back so the existing pattern is kept.
                                SubTransaction sub = null;
                                try
                                {
                                    sub = new SubTransaction(doc);
                                    sub.Start();
                                    doc.Delete(existing.Id);
                                    var created = FillPatternElement.Create(doc, pattern);
                                    if (created == null) throw new ToolFailure("Revit did not create the fill pattern with the requested target.");
                                    sub.Commit();
                                    sub = null;
                                    results.Add(new JObject { ["kind"] = "fillPattern", ["id"] = IdValue(created.Id), ["name"] = created.Name ?? name, ["updated"] = false, ["target"] = target.ToString(), ["grids"] = created.GetFillPattern() != null ? created.GetFillPattern().GridCount : 0 });
                                }
                                catch (Exception ex)
                                {
                                    if (sub != null)
                                    {
                                        try { if (sub.GetStatus() == TransactionStatus.Started) sub.RollBack(); } catch (Exception) { }
                                    }
                                    problems.Add(new JObject { ["kind"] = "fillPattern", ["name"] = name, ["reason"] = "Changing target failed and the existing pattern was kept: " + ex.Message });
                                }
                                continue;
                            }
                            try { existing.SetFillPattern(pattern); }
                            catch (Exception ex)
                            {
                                problems.Add(new JObject { ["kind"] = "fillPattern", ["name"] = name, ["reason"] = ex.Message });
                                continue;
                            }
                            results.Add(new JObject { ["kind"] = "fillPattern", ["id"] = IdValue(existing.Id), ["name"] = existing.Name ?? name, ["updated"] = true, ["target"] = existing.GetFillPattern() != null ? existing.GetFillPattern().Target.ToString() : target.ToString(), ["grids"] = existing.GetFillPattern() != null ? existing.GetFillPattern().GridCount : 0 });
                        }
                        else
                        {
                            var created = FillPatternElement.Create(doc, pattern);
                            if (created == null) throw new ToolFailure("Revit did not create the fill pattern.");
                            results.Add(new JObject { ["kind"] = "fillPattern", ["id"] = IdValue(created.Id), ["name"] = created.Name ?? name, ["updated"] = false, ["target"] = target.ToString(), ["grids"] = created.GetFillPattern() != null ? created.GetFillPattern().GridCount : 0 });
                        }
                    }
                    catch (Exception ex)
                    {
                        problems.Add(new JObject { ["kind"] = "fillPattern", ["name"] = name, ["reason"] = ex.Message });
                    }
                }
                return 0;
            }, out warnings);
            var result = new JObject { ["applied"] = results.Count > 0, ["patterns"] = results };
            if (problems.Count > 0) result["problems"] = new JArray(problems.Take(50));
            AddWarnings(result, warnings);
            return result;
        }

        // ---- manage_graphics_styles ----

        private RevitWritePlan PrepareManageGraphicsStyles(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var objectStyles = new JArray();
            var materials = new JArray();
            var lines = new List<string>();
            foreach (JObject item in (args["objectStyles"] as JArray ?? new JArray()).OfType<JObject>())
            {
                var category = ResolveCategoryByIdOrPath(doc, item);
                var entry = new JObject
                {
                    ["categoryId"] = IdValue(category.Id),
                    ["category"] = Str(item, "category") ?? (category.Name ?? ""),
                    ["subcategory"] = Str(item, "subcategory") ?? "",
                };
                var pw = OptInt(item, "projectionLineWeight");
                if (pw.HasValue)
                {
                    if (pw.Value < 1 || pw.Value > 16) throw new ToolFailure("projectionLineWeight must be between 1 and 16.");
                    entry["projectionLineWeight"] = pw.Value;
                }
                var cw = OptInt(item, "cutLineWeight");
                if (cw.HasValue)
                {
                    if (cw.Value < 1 || cw.Value > 16) throw new ToolFailure("cutLineWeight must be between 1 and 16.");
                    entry["cutLineWeight"] = cw.Value;
                }
                var color = ParseColorToken(item, "lineColor");
                if (color != null) entry["lineColor"] = new JArray(color.Red, color.Green, color.Blue);
                var plp = Str(item, "projectionLinePatternName");
                if (!string.IsNullOrWhiteSpace(plp))
                {
                    var pid = ResolveLinePattern(doc, plp);
                    if (pid == null) throw new ToolFailure("Line pattern not found: " + plp + ". Create it with manage_patterns first.");
                    entry["projectionLinePatternId"] = IdValue(pid);
                }
                var clp = Str(item, "cutLinePatternName");
                if (!string.IsNullOrWhiteSpace(clp))
                {
                    var pid = ResolveLinePattern(doc, clp);
                    if (pid == null) throw new ToolFailure("Line pattern not found: " + clp + ". Create it with manage_patterns first.");
                    entry["cutLinePatternId"] = IdValue(pid);
                }
                objectStyles.Add(entry);
                lines.Add("Object style «" + (category.Name ?? "") + "» (#" + IdValue(category.Id) + ")" + (entry["projectionLineWeight"] != null ? ", projection weight " + entry["projectionLineWeight"] : "") + (entry["cutLineWeight"] != null ? ", cut weight " + entry["cutLineWeight"] : "") + (color != null ? ", color " + CardColor(HexColor(color.Red, color.Green, color.Blue)) : ""));
            }
            foreach (JObject item in (args["materials"] as JArray ?? new JArray()).OfType<JObject>())
            {
                var material = ResolveMaterial(doc, item);
                if (material == null) throw new ToolFailure("Specify material name or materialId.");
                var entry = new JObject { ["materialId"] = IdValue(material.Id), ["name"] = material.Name ?? "" };
                var color = ParseColorToken(item, "color");
                if (color != null) entry["color"] = new JArray(color.Red, color.Green, color.Blue);
                foreach (var pair in new[]
                {
                    Tuple.Create("surfaceForegroundPatternName", "surfaceForegroundPatternId"),
                    Tuple.Create("surfaceBackgroundPatternName", "surfaceBackgroundPatternId"),
                    Tuple.Create("cutForegroundPatternName", "cutForegroundPatternId"),
                    Tuple.Create("cutBackgroundPatternName", "cutBackgroundPatternId"),
                })
                {
                    var patternName = Str(item, pair.Item1);
                    if (string.IsNullOrWhiteSpace(patternName)) continue;
                    var pid = ResolveFillPattern(doc, patternName);
                    if (pid == null) throw new ToolFailure("Fill pattern not found: " + patternName + ". Create it with manage_patterns first.");
                    entry[pair.Item2] = IdValue(pid);
                }
                foreach (var pair in new[]
                {
                    Tuple.Create("surfaceForegroundColor", "surfaceForegroundColor"),
                    Tuple.Create("surfaceBackgroundColor", "surfaceBackgroundColor"),
                    Tuple.Create("cutForegroundColor", "cutForegroundColor"),
                    Tuple.Create("cutBackgroundColor", "cutBackgroundColor"),
                })
                {
                    var c = ParseColorToken(item, pair.Item1);
                    if (c != null) entry[pair.Item2] = new JArray(c.Red, c.Green, c.Blue);
                }
                materials.Add(entry);
                lines.Add("Material «" + (material.Name ?? "") + "» (#" + IdValue(material.Id) + "): graphics colors/patterns");
            }
            if (objectStyles.Count == 0 && materials.Count == 0)
                throw new ToolFailure("No objectStyles or materials specified.");
            return Plan("Configure graphics styles", lines.Take(30), new JObject { ["objectStyles"] = objectStyles, ["materials"] = materials });
        }

        private JObject ApplyManageGraphicsStyles(UIApplication app, JObject payload)
        {
            var doc = RequireDoc(app);
            var updatedStyles = new JArray();
            var updatedMaterials = new JArray();
            var problems = new JArray();
            List<string> warnings;
            InTransaction(doc, "RevitIntelligentChat: graphics styles", () =>
            {
                foreach (JObject item in (payload["objectStyles"] as JArray ?? new JArray()).OfType<JObject>())
                {
                    try
                    {
                        var category = ResolveCategoryByIdOrPath(doc, item);
                        if (item["projectionLineWeight"] != null)
                            category.SetLineWeight((int)item["projectionLineWeight"], GraphicsStyleType.Projection);
                        if (item["cutLineWeight"] != null)
                            category.SetLineWeight((int)item["cutLineWeight"], GraphicsStyleType.Cut);
                        if (item["projectionLinePatternId"] != null)
                            category.SetLinePatternId(MakeId((long)item["projectionLinePatternId"]), GraphicsStyleType.Projection);
                        if (item["cutLinePatternId"] != null)
                            category.SetLinePatternId(MakeId((long)item["cutLinePatternId"]), GraphicsStyleType.Cut);
                        if (item["lineColor"] != null)
                        {
                            var arr = (JArray)item["lineColor"];
                            category.LineColor = new Color((byte)(int)arr[0], (byte)(int)arr[1], (byte)(int)arr[2]);
                        }
                        updatedStyles.Add(new JObject
                        {
                            ["categoryId"] = IdValue(category.Id),
                            ["category"] = category.Name ?? "",
                            ["projectionLineWeight"] = category.GetLineWeight(GraphicsStyleType.Projection),
                            ["cutLineWeight"] = category.GetLineWeight(GraphicsStyleType.Cut),
                        });
                    }
                    catch (Exception ex)
                    {
                        problems.Add(new JObject { ["category"] = item["category"], ["reason"] = ex.Message });
                    }
                }
                foreach (JObject item in (payload["materials"] as JArray ?? new JArray()).OfType<JObject>())
                {
                    try
                    {
                        var material = doc.GetElement(MakeId((long)item["materialId"])) as Material;
                        if (material == null) throw new ToolFailure("Material not found.");
                        if (item["color"] != null)
                        {
                            var arr = (JArray)item["color"];
                            material.Color = new Color((byte)(int)arr[0], (byte)(int)arr[1], (byte)(int)arr[2]);
                        }
                        if (item["surfaceForegroundPatternId"] != null) material.SurfaceForegroundPatternId = MakeId((long)item["surfaceForegroundPatternId"]);
                        if (item["surfaceBackgroundPatternId"] != null) material.SurfaceBackgroundPatternId = MakeId((long)item["surfaceBackgroundPatternId"]);
                        if (item["cutForegroundPatternId"] != null) material.CutForegroundPatternId = MakeId((long)item["cutForegroundPatternId"]);
                        if (item["cutBackgroundPatternId"] != null) material.CutBackgroundPatternId = MakeId((long)item["cutBackgroundPatternId"]);
                        if (item["surfaceForegroundColor"] != null) { var a = (JArray)item["surfaceForegroundColor"]; material.SurfaceForegroundPatternColor = new Color((byte)(int)a[0], (byte)(int)a[1], (byte)(int)a[2]); }
                        if (item["surfaceBackgroundColor"] != null) { var a = (JArray)item["surfaceBackgroundColor"]; material.SurfaceBackgroundPatternColor = new Color((byte)(int)a[0], (byte)(int)a[1], (byte)(int)a[2]); }
                        if (item["cutForegroundColor"] != null) { var a = (JArray)item["cutForegroundColor"]; material.CutForegroundPatternColor = new Color((byte)(int)a[0], (byte)(int)a[1], (byte)(int)a[2]); }
                        if (item["cutBackgroundColor"] != null) { var a = (JArray)item["cutBackgroundColor"]; material.CutBackgroundPatternColor = new Color((byte)(int)a[0], (byte)(int)a[1], (byte)(int)a[2]); }
                        updatedMaterials.Add(new JObject
                        {
                            ["materialId"] = IdValue(material.Id),
                            ["name"] = material.Name ?? "",
                            ["color"] = HexColor(material.Color.Red, material.Color.Green, material.Color.Blue),
                            ["surfaceForegroundPatternId"] = IdValue(material.SurfaceForegroundPatternId),
                            ["surfaceBackgroundPatternId"] = IdValue(material.SurfaceBackgroundPatternId),
                            ["cutForegroundPatternId"] = IdValue(material.CutForegroundPatternId),
                            ["cutBackgroundPatternId"] = IdValue(material.CutBackgroundPatternId),
                        });
                    }
                    catch (Exception ex)
                    {
                        problems.Add(new JObject { ["material"] = item["name"], ["reason"] = ex.Message });
                    }
                }
                return 0;
            }, out warnings);
            var result = new JObject { ["applied"] = updatedStyles.Count > 0 || updatedMaterials.Count > 0, ["objectStyles"] = updatedStyles, ["materials"] = updatedMaterials };
            if (problems.Count > 0) result["problems"] = new JArray(problems.Take(50));
            AddWarnings(result, warnings);
            return result;
        }
    }
}
