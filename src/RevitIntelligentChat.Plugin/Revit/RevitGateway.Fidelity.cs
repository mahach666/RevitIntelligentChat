using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Architecture;
using Autodesk.Revit.UI;
using Newtonsoft.Json.Linq;
using NetIntelligentChat.Core.Tools;
using RevitIntelligentChat.Core.Revit;
using static RevitIntelligentChat.Plugin.Revit.RevitHelpers;

namespace RevitIntelligentChat.Plugin.Revit
{
    internal sealed partial class RevitGateway
    {
        private static readonly string[] FidelitySections = { "project", "phases", "levels", "materials", "families", "categories", "views", "sheets", "schedules", "rooms", "warnings" };

        private sealed class FidelityDiffCollector
        {
            public readonly List<object[]> Rows = new List<object[]>();
            public readonly JObject SectionStats = new JObject();
            public readonly JObject SectionChanges = new JObject();
            public int MaxRows;
            public int TotalDifferences;

            public FidelityDiffCollector(int maxRows)
            {
                MaxRows = maxRows;
            }

            public void Add(string section, string change, string key, string field, string source, string target)
            {
                TotalDifferences++;
                var counts = SectionChanges[section] as JObject;
                if (counts == null)
                {
                    counts = new JObject();
                    SectionChanges[section] = counts;
                }
                counts[change] = (counts[change] != null ? (int)counts[change] : 0) + 1;
                if (Rows.Count < MaxRows)
                    Rows.Add(new object[] { section, change, key ?? "", field ?? "", source ?? "", target ?? "" });
            }
        }

        private static string FidelityValue(string value)
        {
            return string.IsNullOrEmpty(value) ? "" : value;
        }

        private static string FidelityNumber(double value, int digits = 3)
        {
            return value.ToString("0." + new string('#', Math.Max(0, digits)), CultureInfo.InvariantCulture);
        }

        private static string FidelityObjectKey(JObject obj)
        {
            return obj == null ? "" : obj.ToString(Newtonsoft.Json.Formatting.None);
        }

        private static void CompareFidelityMaps(
            string section,
            Dictionary<string, JObject> source,
            Dictionary<string, JObject> target,
            FidelityDiffCollector diffs)
        {
            var allKeys = new HashSet<string>(source.Keys, StringComparer.Ordinal);
            allKeys.UnionWith(target.Keys);
            var missing = 0;
            var extra = 0;
            var changed = 0;
            foreach (var key in allKeys.OrderBy(k => k, StringComparer.Ordinal))
            {
                JObject sObj;
                JObject tObj;
                var hasS = source.TryGetValue(key, out sObj);
                var hasT = target.TryGetValue(key, out tObj);
                if (hasS && !hasT)
                {
                    missing++;
                    diffs.Add(section, "missing in target", key, "", FidelityObjectKey(sObj), "");
                    continue;
                }
                if (!hasS && hasT)
                {
                    extra++;
                    diffs.Add(section, "extra in target", key, "", "", FidelityObjectKey(tObj));
                    continue;
                }
                var fields = new HashSet<string>(sObj.Properties().Select(p => p.Name), StringComparer.Ordinal);
                fields.UnionWith(tObj.Properties().Select(p => p.Name));
                foreach (var field in fields.OrderBy(f => f, StringComparer.Ordinal))
                {
                    var sv = sObj[field] != null ? sObj[field].ToString() : "";
                    var tv = tObj[field] != null ? tObj[field].ToString() : "";
                    if (string.Equals(sv, tv, StringComparison.Ordinal)) continue;
                    changed++;
                    diffs.Add(section, "changed", key, field, sv, tv);
                }
            }
            var stats = diffs.SectionStats[section] as JObject ?? new JObject();
            stats["sourceCount"] = source.Count;
            stats["targetCount"] = target.Count;
            stats["missingInTarget"] = missing;
            stats["extraInTarget"] = extra;
            stats["changedFields"] = changed;
            diffs.SectionStats[section] = stats;
        }

        private static List<string> FidelitySectionsFromArgs(JObject args)
        {
            var requested = Strings(args, "sections").Select(x => (x ?? "").Trim().ToLowerInvariant()).Where(x => x.Length > 0).ToList();
            if (requested.Count == 0 || requested.Contains("all")) return FidelitySections.ToList();
            var list = new List<string>();
            foreach (var raw in requested)
            {
                var canonical = FidelitySections.FirstOrDefault(s => string.Equals(s, raw, StringComparison.OrdinalIgnoreCase));
                if (canonical == null)
                    throw new ToolFailure("Unknown fidelity section \"" + raw + "\". Sections: " + string.Join(", ", FidelitySections) + ", all.");
                if (!list.Contains(canonical)) list.Add(canonical);
            }
            return list;
        }

        private static Dictionary<string, JObject> FidelityProject(Document doc)
        {
            var map = new Dictionary<string, JObject>(StringComparer.Ordinal);
            var info = doc.ProjectInformation;
            map["project information"] = new JObject
            {
                ["name"] = info?.Name ?? "",
                ["number"] = info?.Number ?? "",
                ["status"] = info?.Status ?? "",
                ["clientName"] = info?.ClientName ?? "",
                ["address"] = info?.Address ?? "",
                ["author"] = info?.Author ?? "",
                ["issueDate"] = info?.IssueDate ?? "",
                ["organizationName"] = info?.OrganizationName ?? "",
                ["organizationDescription"] = info?.OrganizationDescription ?? "",
                ["buildingName"] = info?.BuildingName ?? "",
            };
            var units = new JObject();
            try
            {
#if REVIT2021_OR_LATER
                var docUnits = doc.GetUnits();
                units["length"] = docUnits.GetFormatOptions(SpecTypeId.Length).GetUnitTypeId().TypeId;
                units["area"] = docUnits.GetFormatOptions(SpecTypeId.Area).GetUnitTypeId().TypeId;
                units["volume"] = docUnits.GetFormatOptions(SpecTypeId.Volume).GetUnitTypeId().TypeId;
                units["angle"] = docUnits.GetFormatOptions(SpecTypeId.Angle).GetUnitTypeId().TypeId;
                units["slope"] = docUnits.GetFormatOptions(SpecTypeId.Slope).GetUnitTypeId().TypeId;
#else
                var docUnits = doc.GetUnits();
                units["length"] = docUnits.GetFormatOptions(UnitType.UT_Length).DisplayUnits.ToString();
                units["area"] = docUnits.GetFormatOptions(UnitType.UT_Area).DisplayUnits.ToString();
                units["volume"] = docUnits.GetFormatOptions(UnitType.UT_Volume).DisplayUnits.ToString();
                units["angle"] = docUnits.GetFormatOptions(UnitType.UT_Angle).DisplayUnits.ToString();
                units["slope"] = docUnits.GetFormatOptions(UnitType.UT_Slope).DisplayUnits.ToString();
#endif
            }
            catch (Exception ex)
            {
                units["error"] = ex.Message;
            }
            map["project units"] = units;
            try
            {
                var pp = BasePoint.GetProjectBasePoint(doc);
                if (pp != null)
                    map["project base point"] = new JObject
                    {
                        ["x_mm"] = FidelityNumber(Round(ToMm(pp.Position.X), 2)),
                        ["y_mm"] = FidelityNumber(Round(ToMm(pp.Position.Y), 2)),
                        ["z_mm"] = FidelityNumber(Round(ToMm(pp.Position.Z), 2)),
                        ["isShared"] = pp.IsShared,
                    };
            }
            catch (Exception) { }
            try
            {
                var sp = BasePoint.GetSurveyPoint(doc);
                if (sp != null)
                    map["survey point"] = new JObject
                    {
                        ["x_mm"] = FidelityNumber(Round(ToMm(sp.Position.X), 2)),
                        ["y_mm"] = FidelityNumber(Round(ToMm(sp.Position.Y), 2)),
                        ["z_mm"] = FidelityNumber(Round(ToMm(sp.Position.Z), 2)),
                        ["isShared"] = sp.IsShared,
                    };
            }
            catch (Exception) { }
            try
            {
                var sites = new FilteredElementCollector(doc).OfClass(typeof(SiteLocation)).Cast<SiteLocation>().OrderBy(s => s.Name ?? "").ToList();
                var index = 0;
                foreach (var site in sites)
                {
                    index++;
                    map["site " + index + ": " + (site.Name ?? "")] = new JObject
                    {
                        ["name"] = site.Name ?? "",
                        ["placeName"] = site.PlaceName ?? "",
                        ["latitudeDeg"] = FidelityNumber(site.Latitude * 180.0 / Math.PI, 6),
                        ["longitudeDeg"] = FidelityNumber(site.Longitude * 180.0 / Math.PI, 6),
                        ["timeZone"] = FidelityNumber(site.TimeZone, 3),
                    };
                }
            }
            catch (Exception) { }
            return map;
        }

        private static Dictionary<string, JObject> FidelityLevels(Document doc)
        {
            var map = new Dictionary<string, JObject>(StringComparer.Ordinal);
            foreach (Level level in new FilteredElementCollector(doc).OfClass(typeof(Level)).Cast<Level>().OrderBy(l => l.Elevation))
            {
                var key = level.Name ?? "";
                if (map.ContainsKey(key)) key += " (#" + IdValue(level.Id) + ")";
                map[key] = new JObject { ["elevation_mm"] = FidelityNumber(Round(ToMm(level.Elevation), 2)) };
            }
            return map;
        }

        private static Dictionary<string, JObject> FidelityMaterials(Document doc)
        {
            var map = new Dictionary<string, JObject>(StringComparer.Ordinal);
            foreach (Material mat in new FilteredElementCollector(doc).OfClass(typeof(Material)).Cast<Material>().OrderBy(m => m.Name ?? ""))
            {
                var key = mat.Name ?? "";
                if (map.ContainsKey(key)) key += " (#" + IdValue(mat.Id) + ")";
                var obj = new JObject
                {
                    ["materialClass"] = mat.MaterialClass ?? "",
                    ["color"] = HexColor(mat.Color.Red, mat.Color.Green, mat.Color.Blue),
                    ["transparency"] = mat.Transparency,
                    ["shininess"] = mat.Shininess,
                    ["smoothness"] = mat.Smoothness,
                    ["description"] = mat.get_Parameter(BuiltInParameter.ALL_MODEL_DESCRIPTION)?.AsString() ?? "",
                    ["url"] = mat.get_Parameter(BuiltInParameter.ALL_MODEL_URL)?.AsString() ?? "",
                };
                try
                {
                    var asset = mat.AppearanceAssetId != null && mat.AppearanceAssetId != ElementId.InvalidElementId ? doc.GetElement(mat.AppearanceAssetId) : null;
                    obj["appearanceAsset"] = asset != null ? (asset.Name ?? "") : "";
                }
                catch (Exception) { obj["appearanceAsset"] = ""; }
                try
                {
                    obj["surfaceForegroundPattern"] = PatternName(doc, mat.SurfaceForegroundPatternId);
                    obj["surfaceBackgroundPattern"] = PatternName(doc, mat.SurfaceBackgroundPatternId);
                    obj["cutForegroundPattern"] = PatternName(doc, mat.CutForegroundPatternId);
                    obj["cutBackgroundPattern"] = PatternName(doc, mat.CutBackgroundPatternId);
                }
                catch (Exception) { }
                map[key] = obj;
            }
            return map;
        }

        private static string PatternName(Document doc, ElementId id)
        {
            if (id == null || id == ElementId.InvalidElementId) return "";
            try
            {
                var el = doc.GetElement(id);
                return el != null ? (el.Name ?? "") : "";
            }
            catch (Exception) { return ""; }
        }

        private static Dictionary<string, JObject> FidelityFamilies(Document doc)
        {
            var instanceCounts = new Dictionary<long, int>();
            try
            {
                foreach (var el in new FilteredElementCollector(doc).WhereElementIsNotElementType())
                {
                    if (el == null) continue;
                    ElementId tid = null;
                    try { tid = el.GetTypeId(); } catch (Exception) { }
                    if (tid == null || tid == ElementId.InvalidElementId) continue;
                    var key = IdValue(tid);
                    int c;
                    instanceCounts.TryGetValue(key, out c);
                    instanceCounts[key] = c + 1;
                }
            }
            catch (Exception) { }
            var map = new Dictionary<string, JObject>(StringComparer.Ordinal);
            foreach (FamilySymbol sym in new FilteredElementCollector(doc).OfClass(typeof(FamilySymbol)).Cast<FamilySymbol>().OrderBy(s => (s.Family != null ? s.Family.Name : "") + ":" + s.Name, StringComparer.OrdinalIgnoreCase))
            {
                var familyName = sym.Family != null ? (sym.Family.Name ?? "") : "";
                var key = familyName + ": " + (sym.Name ?? "");
                if (map.ContainsKey(key)) key += " (#" + IdValue(sym.Id) + ")";
                var category = "";
                try { category = sym.Category != null ? (sym.Category.Name ?? "") : ""; } catch (Exception) { }
                int count;
                instanceCounts.TryGetValue(IdValue(sym.Id), out count);
                map[key] = new JObject
                {
                    ["family"] = familyName,
                    ["type"] = sym.Name ?? "",
                    ["category"] = category,
                    ["instances"] = count,
                };
            }
            return map;
        }

        private static Dictionary<string, JObject> FidelityCategories(Document doc)
        {
            var counts = new Dictionary<string, int>(StringComparer.Ordinal);
            try
            {
                foreach (var el in new FilteredElementCollector(doc).WhereElementIsNotElementType())
                {
                    if (el == null) continue;
                    Category cat = null;
                    try { cat = el.Category; } catch (Exception) { }
                    if (cat == null) continue;
                    var name = cat.Name ?? "";
                    if (name.Length == 0) continue;
                    int c;
                    counts.TryGetValue(name, out c);
                    counts[name] = c + 1;
                }
            }
            catch (Exception) { }
            var map = new Dictionary<string, JObject>(StringComparer.Ordinal);
            foreach (var pair in counts)
                map[pair.Key] = new JObject { ["instances"] = pair.Value };
            return map;
        }

        private static string ElementNameById(Document doc, ElementId id)
        {
            if (id == null || id == ElementId.InvalidElementId) return "";
            try
            {
                var el = doc.GetElement(id);
                return el != null ? (el.Name ?? "") : "";
            }
            catch (Exception) { return ""; }
        }

        private static Dictionary<string, JObject> FidelityViews(Document doc)
        {
            var map = new Dictionary<string, JObject>(StringComparer.Ordinal);
            foreach (View v in new FilteredElementCollector(doc).OfClass(typeof(View)).Cast<View>())
            {
                if (v == null) continue;
                if (v is ViewSheet || v is ViewSchedule) continue;
                if (!v.IsTemplate && (v.ViewType == ViewType.ProjectBrowser || v.ViewType == ViewType.SystemBrowser || v.ViewType == ViewType.Internal || v.ViewType == ViewType.Report)) continue;
                var prefix = v.IsTemplate ? "template: " : "view: ";
                var key = prefix + (v.Name ?? "");
                if (map.ContainsKey(key)) key += " (#" + IdValue(v.Id) + ")";
                var obj = new JObject
                {
                    ["kind"] = v.IsTemplate ? "template" : "view",
                    ["type"] = v.ViewType.ToString(),
                };
                try { obj["scale"] = v.Scale; } catch (Exception) { }
                try { obj["detailLevel"] = v.DetailLevel.ToString(); } catch (Exception) { }
                try { obj["discipline"] = v.Discipline.ToString(); } catch (Exception) { }
                if (!v.IsTemplate)
                {
                    try { obj["template"] = ElementNameById(doc, v.ViewTemplateId); } catch (Exception) { }
                    try
                    {
                        var pp = v.get_Parameter(BuiltInParameter.VIEW_PHASE);
                        if (pp != null) obj["phase"] = ElementNameById(doc, pp.AsElementId());
                    }
                    catch (Exception) { }
                    try
                    {
                        var pf = v.get_Parameter(BuiltInParameter.VIEW_PHASE_FILTER);
                        if (pf != null) obj["phaseFilter"] = ElementNameById(doc, pf.AsElementId());
                    }
                    catch (Exception) { }
                }
                map[key] = obj;
            }
            return map;
        }

        private static Dictionary<string, JObject> FidelitySheets(Document doc)
        {
            var map = new Dictionary<string, JObject>(StringComparer.Ordinal);
            foreach (ViewSheet sheet in new FilteredElementCollector(doc).OfClass(typeof(ViewSheet)).Cast<ViewSheet>().OrderBy(s => s.SheetNumber ?? ""))
            {
                var key = (sheet.SheetNumber ?? "") + " " + (sheet.Name ?? "");
                var views = new List<string>();
                try
                {
                    foreach (var vid in sheet.GetAllPlacedViews())
                    {
                        var v = doc.GetElement(vid) as View;
                        views.Add(v != null ? (v.Name ?? "") : "");
                    }
                }
                catch (Exception) { }
                views.Sort(StringComparer.OrdinalIgnoreCase);
                var schedules = new List<string>();
                try
                {
                    foreach (var inst in new FilteredElementCollector(doc, sheet.Id).OfClass(typeof(ScheduleSheetInstance)).Cast<ScheduleSheetInstance>())
                    {
                        var sched = doc.GetElement(inst.ScheduleId) as ViewSchedule;
                        schedules.Add(sched != null ? (sched.Name ?? "") : "");
                    }
                }
                catch (Exception) { }
                schedules.Sort(StringComparer.OrdinalIgnoreCase);
                var titleBlock = "";
                try
                {
                    var tb = new FilteredElementCollector(doc, sheet.Id).OfClass(typeof(FamilyInstance)).Cast<FamilyInstance>()
                        .FirstOrDefault(fi => fi.Category != null && fi.Category.Id != null && IdValue(fi.Category.Id) == (long)(int)BuiltInCategory.OST_TitleBlocks);
                    if (tb != null)
                    {
                        var sym = tb.Symbol;
                        titleBlock = sym != null ? ((sym.Family != null ? sym.Family.Name + ": " : "") + (sym.Name ?? "")) : "";
                    }
                }
                catch (Exception) { }
                map[key] = new JObject
                {
                    ["number"] = sheet.SheetNumber ?? "",
                    ["name"] = sheet.Name ?? "",
                    ["titleBlock"] = titleBlock,
                    ["views"] = new JArray(views),
                    ["schedules"] = new JArray(schedules),
                };
            }
            return map;
        }

        private static Dictionary<string, JObject> FidelitySchedules(Document doc)
        {
            var map = new Dictionary<string, JObject>(StringComparer.Ordinal);
            foreach (ViewSchedule s in new FilteredElementCollector(doc).OfClass(typeof(ViewSchedule)).Cast<ViewSchedule>().OrderBy(s => s.Name ?? ""))
            {
                if (s == null) continue;
                var key = s.Name ?? "";
                if (map.ContainsKey(key)) key += " (#" + IdValue(s.Id) + ")";
                var fields = new List<string>();
                var fieldCount = 0;
                try
                {
                    var def = s.Definition;
                    fieldCount = def.GetFieldCount();
                    for (var i = 0; i < fieldCount; i++)
                    {
                        var f = def.GetField(i);
                        if (f != null) fields.Add(f.GetName() ?? "");
                    }
                }
                catch (Exception) { }
                var obj = new JObject
                {
                    ["fields"] = fieldCount,
                    ["fieldNames"] = new JArray(fields),
                };
                try { obj["isKeySchedule"] = s.Definition != null && s.Definition.IsKeySchedule; } catch (Exception) { }
                try { obj["isTemplate"] = s.IsTemplate; } catch (Exception) { }
                try { obj["isTitleblockRevisionSchedule"] = s.IsTitleblockRevisionSchedule; } catch (Exception) { }
                map[key] = obj;
            }
            return map;
        }

        private static Dictionary<string, JObject> FidelityRooms(Document doc)
        {
            var map = new Dictionary<string, JObject>(StringComparer.Ordinal);
            foreach (Room room in new FilteredElementCollector(doc).OfClass(typeof(SpatialElement)).Cast<SpatialElement>().OfType<Room>().OrderBy(r => r.Number ?? ""))
            {
                var key = (room.Number ?? "") + " " + (RoomBaseName(room) ?? "");
                if (map.ContainsKey(key)) key += " (#" + IdValue(room.Id) + ")";
                var placed = false;
                try { placed = room.Area > 1e-9 && room.Level != null; } catch (Exception) { }
                map[key] = new JObject
                {
                    ["number"] = room.Number ?? "",
                    ["name"] = RoomBaseName(room) ?? "",
                    ["level"] = room.Level != null ? (room.Level.Name ?? "") : "",
                    ["placed"] = placed,
                    ["area_m2"] = FidelityNumber(Round(room.Area * 0.09290304, 3)),
                    ["perimeter_mm"] = FidelityNumber(Round(ToMm(room.Perimeter), 2)),
                };
            }
            return map;
        }

        private static Dictionary<string, JObject> FidelityWarnings(Document doc)
        {
            var counts = new Dictionary<string, int>(StringComparer.Ordinal);
            try
            {
                foreach (var warning in doc.GetWarnings())
                {
                    var text = "";
                    try { text = warning.GetDescriptionText() ?? ""; } catch (Exception) { }
                    if (text.Length == 0) continue;
                    int c;
                    counts.TryGetValue(text, out c);
                    counts[text] = c + 1;
                }
            }
            catch (Exception) { }
            var map = new Dictionary<string, JObject>(StringComparer.Ordinal);
            foreach (var pair in counts)
                map[pair.Key] = new JObject { ["count"] = pair.Value };
            return map;
        }

        private RevitReadResult CompareModels(UIApplication app, JObject args)
        {
            var target = RequireDoc(app);
            Document source = null;
            var otherText = Str(args, "otherDocument");
            if (!string.IsNullOrWhiteSpace(otherText))
                source = FindDocument(app, otherText);
            else
            {
                var others = new List<Document>();
                foreach (Document d in app.Application.Documents)
                {
                    if (d == null || d.IsFamilyDocument) continue;
                    try { if (string.Equals(d.PathName ?? "", target.PathName ?? "", StringComparison.OrdinalIgnoreCase) && string.Equals(d.Title ?? "", target.Title ?? "", StringComparison.Ordinal)) continue; } catch (Exception) { }
                    others.Add(d);
                }
                if (others.Count == 1) source = others[0];
                else
                    throw new ToolFailure("Specify otherDocument (name or part of path) of the comparison model. Open project documents: " + string.Join(", ", app.Application.Documents.Cast<Document>().Where(d => !d.IsFamilyDocument).Select(d => d.Title)));
            }
            if (source == null) throw new ToolFailure("The comparison document was not found.");
            try
            {
                if (ReferenceEquals(source, target) || string.Equals(source.PathName ?? "", target.PathName ?? "", StringComparison.OrdinalIgnoreCase) && string.Equals(source.Title ?? "", target.Title ?? "", StringComparison.Ordinal))
                    throw new ToolFailure("otherDocument resolves to the active document; open the source/target model as another document and retry.");
            }
            catch (ToolFailure) { throw; }
            catch (Exception) { }
            var sections = FidelitySectionsFromArgs(args);
            var maxRows = OptInt(args, "maxRows") ?? 2000;
            if (maxRows < 1) maxRows = 1;
            var diffs = new FidelityDiffCollector(maxRows);

            foreach (var section in sections)
            {
                if (section == "project")
                    CompareFidelityMaps(section, FidelityProject(source), FidelityProject(target), diffs);
                else if (section == "phases")
                {
                    var sPhases = PhasesOf(source);
                    var tPhases = PhasesOf(target);
                    var sMap = new Dictionary<string, JObject>(StringComparer.Ordinal);
                    var tMap = new Dictionary<string, JObject>(StringComparer.Ordinal);
                    for (var i = 0; i < sPhases.Count; i++) sMap[sPhases[i]] = new JObject { ["index"] = i };
                    for (var i = 0; i < tPhases.Count; i++) tMap[tPhases[i]] = new JObject { ["index"] = i };
                    CompareFidelityMaps(section, sMap, tMap, diffs);
                }
                else if (section == "levels")
                    CompareFidelityMaps(section, FidelityLevels(source), FidelityLevels(target), diffs);
                else if (section == "materials")
                    CompareFidelityMaps(section, FidelityMaterials(source), FidelityMaterials(target), diffs);
                else if (section == "families")
                    CompareFidelityMaps(section, FidelityFamilies(source), FidelityFamilies(target), diffs);
                else if (section == "categories")
                    CompareFidelityMaps(section, FidelityCategories(source), FidelityCategories(target), diffs);
                else if (section == "views")
                    CompareFidelityMaps(section, FidelityViews(source), FidelityViews(target), diffs);
                else if (section == "sheets")
                    CompareFidelityMaps(section, FidelitySheets(source), FidelitySheets(target), diffs);
                else if (section == "schedules")
                    CompareFidelityMaps(section, FidelitySchedules(source), FidelitySchedules(target), diffs);
                else if (section == "rooms")
                    CompareFidelityMaps(section, FidelityRooms(source), FidelityRooms(target), diffs);
                else if (section == "warnings")
                    CompareFidelityMaps(section, FidelityWarnings(source), FidelityWarnings(target), diffs);
            }

            var extra = new JObject
            {
                ["targetDocument"] = new JObject { ["title"] = target.Title ?? "", ["path"] = target.PathName ?? "" },
                ["sourceDocument"] = new JObject { ["title"] = source.Title ?? "", ["path"] = source.PathName ?? "" },
                ["sections"] = new JArray(sections),
                ["sectionStats"] = diffs.SectionStats,
                ["totalDifferences"] = diffs.TotalDifferences,
                ["rowsReturned"] = diffs.Rows.Count,
                ["rowsTruncated"] = diffs.TotalDifferences > diffs.Rows.Count,
                ["hint"] = "Rows list differences of the target active document compared with otherDocument (source → target). Filter sections with sections=[...]; use the returned dataset for the full table.",
            };
            return RevitReadResult.FromTable(new RevitTable("Model fidelity comparison", new[] { "section", "change", "key", "field", "source", "target" }, diffs.Rows), extra);
        }

        private static List<string> PhasesOf(Document doc)
        {
            var names = new List<string>();
            try
            {
                foreach (Phase phase in doc.Phases) names.Add(phase != null ? (phase.Name ?? "") : "");
            }
            catch (Exception) { }
            return names;
        }
    }
}
