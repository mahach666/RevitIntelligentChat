using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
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
        private sealed class FidelityInstanceIndex
        {
            public readonly Dictionary<long, int> TypeCounts = new Dictionary<long, int>();
            public readonly Dictionary<string, int> CategoryCounts = new Dictionary<string, int>(StringComparer.Ordinal);
            public readonly List<string> Errors = new List<string>();
        }

        private static bool IsEligibleFidelityDocument(Document d)
        {
            return d != null && !d.IsFamilyDocument && !d.IsLinked;
        }

        private static bool IsSameFidelityDocument(Document a, Document b)
        {
            if (a == null || b == null) return false;
            if (ReferenceEquals(a, b)) return true;
            var ap = a.PathName ?? "";
            var bp = b.PathName ?? "";
            if (ap.Length > 0 && bp.Length > 0) return string.Equals(ap, bp, StringComparison.OrdinalIgnoreCase);
            return string.Equals(a.Title ?? "", b.Title ?? "", StringComparison.Ordinal);
        }

        private static void FidelityAttempt(List<string> errors, string what, Action action)
        {
            try { action(); }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) { errors.Add(what + ": " + ex.Message); }
        }

        private static string FidelityNumber(double value, int digits = 3)
        {
            return value.ToString("0." + new string('#', Math.Max(0, digits)), CultureInfo.InvariantCulture);
        }

        private static string FidelityKeyName(string text)
        {
            return string.IsNullOrWhiteSpace(text) ? "" : text.Trim();
        }

        private static Dictionary<string, JObject> FidelityFromCandidates(IEnumerable<KeyValuePair<string, JObject>> candidates)
        {
            var map = new Dictionary<string, JObject>(StringComparer.Ordinal);
            foreach (var candidate in candidates.OrderBy(c => c.Key, StringComparer.Ordinal))
            {
                var key = RevitFidelityDiff.UniqueKey(map, candidate.Key);
                map[key] = candidate.Value ?? new JObject();
            }
            return map;
        }

        private static Dictionary<string, JObject> FidelityProject(Document doc, List<string> errors, CancellationToken ct)
        {
            var map = new Dictionary<string, JObject>(StringComparer.Ordinal);
            FidelityAttempt(errors, "project information", () =>
            {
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
            });
            FidelityAttempt(errors, "project units", () =>
            {
                var units = new JObject();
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
                map["project units"] = units;
            });
            ct.ThrowIfCancellationRequested();
            FidelityAttempt(errors, "project base point", () =>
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
            });
            FidelityAttempt(errors, "survey point", () =>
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
            });
            FidelityAttempt(errors, "sites", () =>
            {
                var sites = new FilteredElementCollector(doc).OfClass(typeof(SiteLocation)).Cast<SiteLocation>().OrderBy(s => s.Name ?? "").ToList();
                var index = 0;
                foreach (var site in sites)
                {
                    ct.ThrowIfCancellationRequested();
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
            });
            return map;
        }

        private static Dictionary<string, JObject> FidelityPhases(Document doc, List<string> errors, CancellationToken ct)
        {
            var map = new Dictionary<string, JObject>(StringComparer.Ordinal);
            FidelityAttempt(errors, "phases", () =>
            {
                var names = new List<string>();
                foreach (Phase phase in doc.Phases)
                {
                    ct.ThrowIfCancellationRequested();
                    names.Add(phase != null ? (phase.Name ?? "") : "");
                }
                for (var i = 0; i < names.Count; i++)
                {
                    var key = RevitFidelityDiff.UniqueKey(map, names[i]);
                    map[key] = new JObject { ["index"] = i };
                }
            });
            return map;
        }

        private static Dictionary<string, JObject> FidelityLevels(Document doc, List<string> errors, CancellationToken ct)
        {
            var candidates = new List<KeyValuePair<string, JObject>>();
            FidelityAttempt(errors, "levels", () =>
            {
                foreach (Level level in new FilteredElementCollector(doc).OfClass(typeof(Level)).Cast<Level>().OrderBy(l => l.Elevation).ThenBy(l => l.Name ?? ""))
                {
                    ct.ThrowIfCancellationRequested();
                    candidates.Add(new KeyValuePair<string, JObject>(FidelityKeyName(level.Name ?? ""), new JObject
                    {
                        ["elevation_mm"] = FidelityNumber(Round(ToMm(level.Elevation), 2)),
                    }));
                }
            });
            return FidelityFromCandidates(candidates);
        }

        private static Dictionary<string, JObject> FidelityMaterials(Document doc, List<string> errors, CancellationToken ct)
        {
            var candidates = new List<KeyValuePair<string, JObject>>();
            try
            {
                foreach (Material mat in new FilteredElementCollector(doc).OfClass(typeof(Material)).Cast<Material>().OrderBy(m => m.Name ?? ""))
                {
                    ct.ThrowIfCancellationRequested();
                    var name = mat.Name ?? "";
                    var obj = new JObject();
                    try
                    {
                        obj["materialClass"] = mat.MaterialClass ?? "";
                        var color = mat.Color;
                        obj["color"] = color != null && color.IsValid ? HexColor(color.Red, color.Green, color.Blue) : "";
                        obj["transparency"] = mat.Transparency;
                        obj["shininess"] = mat.Shininess;
                        obj["smoothness"] = mat.Smoothness;
                        obj["description"] = mat.get_Parameter(BuiltInParameter.ALL_MODEL_DESCRIPTION)?.AsString() ?? "";
                        obj["url"] = mat.get_Parameter(BuiltInParameter.ALL_MODEL_URL)?.AsString() ?? "";
                        var asset = mat.AppearanceAssetId != null && mat.AppearanceAssetId != ElementId.InvalidElementId ? doc.GetElement(mat.AppearanceAssetId) : null;
                        obj["appearanceAsset"] = asset != null ? (asset.Name ?? "") : "";
                        obj["surfaceForegroundPattern"] = PatternName(doc, mat.SurfaceForegroundPatternId);
                        obj["surfaceBackgroundPattern"] = PatternName(doc, mat.SurfaceBackgroundPatternId);
                        obj["cutForegroundPattern"] = PatternName(doc, mat.CutForegroundPatternId);
                        obj["cutBackgroundPattern"] = PatternName(doc, mat.CutBackgroundPatternId);
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception ex)
                    {
                        errors.Add("material «" + name + "»: " + ex.Message);
                        continue;
                    }
                    candidates.Add(new KeyValuePair<string, JObject>(FidelityKeyName(name), obj));
                }
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) { errors.Add("materials: " + ex.Message); }
            return FidelityFromCandidates(candidates);
        }

        private static string PatternName(Document doc, ElementId id)
        {
            if (id == null || id == ElementId.InvalidElementId) return "";
            try
            {
                var el = doc.GetElement(id);
                return el != null ? (el.Name ?? "") : "";
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException("could not read fill pattern #" + IdValue(id) + ": " + ex.Message, ex);
            }
        }

        private static FidelityInstanceIndex BuildFidelityInstanceIndex(Document doc, CancellationToken ct)
        {
            var index = new FidelityInstanceIndex();
            try
            {
                var counter = 0;
                foreach (var el in new FilteredElementCollector(doc).WhereElementIsNotElementType())
                {
                    if (el == null) continue;
                    counter++;
                    if ((counter & 1023) == 0) ct.ThrowIfCancellationRequested();
                    try
                    {
                        var tid = el.GetTypeId();
                        if (tid != null && tid != ElementId.InvalidElementId)
                        {
                            var key = IdValue(tid);
                            int c;
                            index.TypeCounts.TryGetValue(key, out c);
                            index.TypeCounts[key] = c + 1;
                        }
                        var cat = el.Category;
                        if (cat != null)
                        {
                            var cname = cat.Name ?? "";
                            if (cname.Length > 0)
                            {
                                int c;
                                index.CategoryCounts.TryGetValue(cname, out c);
                                index.CategoryCounts[cname] = c + 1;
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        index.Errors.Add("element #" + IdValue(el.Id) + ": " + ex.Message);
                    }
                }
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) { index.Errors.Add("instances: " + ex.Message); }
            return index;
        }

        private static Dictionary<string, JObject> FidelityFamilies(Document doc, FidelityInstanceIndex index, List<string> errors, CancellationToken ct)
        {
            var candidates = new List<KeyValuePair<string, JObject>>();
            try
            {
                foreach (FamilySymbol sym in new FilteredElementCollector(doc).OfClass(typeof(FamilySymbol)).Cast<FamilySymbol>())
                {
                    ct.ThrowIfCancellationRequested();
                    try
                    {
                        var familyName = sym.Family != null ? (sym.Family.Name ?? "") : "";
                        var typeName = sym.Name ?? "";
                        var category = sym.Category != null ? (sym.Category.Name ?? "") : "";
                        int count;
                        index.TypeCounts.TryGetValue(IdValue(sym.Id), out count);
                        candidates.Add(new KeyValuePair<string, JObject>("family: " + familyName + ": " + typeName, new JObject
                        {
                            ["kind"] = "family",
                            ["family"] = familyName,
                            ["type"] = typeName,
                            ["category"] = category,
                            ["instances"] = count,
                        }));
                    }
                    catch (Exception ex)
                    {
                        errors.Add("family symbol #" + IdValue(sym.Id) + ": " + ex.Message);
                    }
                }
                foreach (ElementType type in new FilteredElementCollector(doc).WhereElementIsElementType().OfType<ElementType>())
                {
                    ct.ThrowIfCancellationRequested();
                    if (type is FamilySymbol) continue;
                    try
                    {
                        var category = type.Category != null ? (type.Category.Name ?? "") : "";
                        var typeName = type.Name ?? "";
                        int count;
                        index.TypeCounts.TryGetValue(IdValue(type.Id), out count);
                        candidates.Add(new KeyValuePair<string, JObject>("system: " + category + ": " + typeName, new JObject
                        {
                            ["kind"] = "system",
                            ["family"] = "",
                            ["type"] = typeName,
                            ["category"] = category,
                            ["instances"] = count,
                        }));
                    }
                    catch (Exception ex)
                    {
                        errors.Add("system type #" + IdValue(type.Id) + ": " + ex.Message);
                    }
                }
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) { errors.Add("families: " + ex.Message); }
            return FidelityFromCandidates(candidates);
        }

        private static Dictionary<string, JObject> FidelityCategories(FidelityInstanceIndex index)
        {
            var map = new Dictionary<string, JObject>(StringComparer.Ordinal);
            foreach (var pair in index.CategoryCounts.OrderBy(p => p.Key, StringComparer.Ordinal))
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
            catch (Exception ex)
            {
                throw new InvalidOperationException("could not read element #" + IdValue(id) + ": " + ex.Message, ex);
            }
        }

        private static Dictionary<string, JObject> FidelityViews(Document doc, List<string> errors, CancellationToken ct)
        {
            var candidates = new List<KeyValuePair<string, JObject>>();
            try
            {
                foreach (View v in new FilteredElementCollector(doc).OfClass(typeof(View)).Cast<View>())
                {
                    ct.ThrowIfCancellationRequested();
                    if (v == null) continue;
                    if (v is ViewSheet || v is ViewSchedule) continue;
                    if (!v.IsTemplate && (v.ViewType == ViewType.ProjectBrowser || v.ViewType == ViewType.SystemBrowser || v.ViewType == ViewType.Internal || v.ViewType == ViewType.Report)) continue;
                    try
                    {
                        var prefix = v.IsTemplate ? "template: " : "view: ";
                        var baseKey = prefix + (v.Name ?? "") + " [" + v.ViewType + "]";
                        var obj = new JObject
                        {
                            ["kind"] = v.IsTemplate ? "template" : "view",
                            ["type"] = v.ViewType.ToString(),
                            ["scale"] = v.Scale,
                            ["detailLevel"] = v.DetailLevel.ToString(),
                            ["discipline"] = v.Discipline.ToString(),
                        };
                        if (!v.IsTemplate)
                        {
                            obj["template"] = ElementNameById(doc, v.ViewTemplateId);
                            var pp = v.get_Parameter(BuiltInParameter.VIEW_PHASE);
                            if (pp != null) obj["phase"] = ElementNameById(doc, pp.AsElementId());
                            var pf = v.get_Parameter(BuiltInParameter.VIEW_PHASE_FILTER);
                            if (pf != null) obj["phaseFilter"] = ElementNameById(doc, pf.AsElementId());
                        }
                        candidates.Add(new KeyValuePair<string, JObject>(baseKey, obj));
                    }
                    catch (Exception ex)
                    {
                        errors.Add("view «" + (v.Name ?? "") + "»: " + ex.Message);
                    }
                }
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) { errors.Add("views: " + ex.Message); }
            return FidelityFromCandidates(candidates);
        }

        private static Dictionary<string, JObject> FidelitySheets(Document doc, List<string> errors, CancellationToken ct)
        {
            var candidates = new List<KeyValuePair<string, JObject>>();
            try
            {
                foreach (ViewSheet sheet in new FilteredElementCollector(doc).OfClass(typeof(ViewSheet)).Cast<ViewSheet>().OrderBy(s => s.SheetNumber ?? "").ThenBy(s => s.Name ?? ""))
                {
                    ct.ThrowIfCancellationRequested();
                    try
                    {
                        var views = new List<string>();
                        foreach (var vid in sheet.GetAllPlacedViews())
                        {
                            var v = doc.GetElement(vid) as View;
                            views.Add(v != null ? (v.Name ?? "") : "");
                        }
                        views.Sort(StringComparer.OrdinalIgnoreCase);
                        var schedules = new List<string>();
                        foreach (var inst in new FilteredElementCollector(doc, sheet.Id).OfClass(typeof(ScheduleSheetInstance)).Cast<ScheduleSheetInstance>())
                        {
                            var sched = doc.GetElement(inst.ScheduleId) as ViewSchedule;
                            schedules.Add(sched != null ? (sched.Name ?? "") : "");
                        }
                        schedules.Sort(StringComparer.OrdinalIgnoreCase);
                        var titleBlock = "";
                        var tb = new FilteredElementCollector(doc, sheet.Id).OfClass(typeof(FamilyInstance)).Cast<FamilyInstance>()
                            .FirstOrDefault(fi => fi.Category != null && fi.Category.Id != null && IdValue(fi.Category.Id) == (long)(int)BuiltInCategory.OST_TitleBlocks);
                        if (tb != null)
                        {
                            var sym = tb.Symbol;
                            titleBlock = sym != null ? ((sym.Family != null ? sym.Family.Name + ": " : "") + (sym.Name ?? "")) : "";
                        }
                        var baseKey = (sheet.SheetNumber ?? "") + " " + (sheet.Name ?? "");
                        candidates.Add(new KeyValuePair<string, JObject>(baseKey, new JObject
                        {
                            ["number"] = sheet.SheetNumber ?? "",
                            ["name"] = sheet.Name ?? "",
                            ["titleBlock"] = titleBlock,
                            ["views"] = new JArray(views),
                            ["schedules"] = new JArray(schedules),
                        }));
                    }
                    catch (Exception ex)
                    {
                        errors.Add("sheet «" + (sheet.SheetNumber ?? "") + " " + (sheet.Name ?? "") + "»: " + ex.Message);
                    }
                }
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) { errors.Add("sheets: " + ex.Message); }
            return FidelityFromCandidates(candidates);
        }

        private static Dictionary<string, JObject> FidelitySchedules(Document doc, List<string> errors, CancellationToken ct)
        {
            var candidates = new List<KeyValuePair<string, JObject>>();
            try
            {
                foreach (ViewSchedule s in new FilteredElementCollector(doc).OfClass(typeof(ViewSchedule)).Cast<ViewSchedule>())
                {
                    ct.ThrowIfCancellationRequested();
                    if (s == null) continue;
                    try
                    {
                        var fields = new List<string>();
                        var fieldCount = 0;
                        var def = s.Definition;
                        if (def != null)
                        {
                            fieldCount = def.GetFieldCount();
                            for (var i = 0; i < fieldCount; i++)
                            {
                                var f = def.GetField(i);
                                if (f != null) fields.Add(f.GetName() ?? "");
                            }
                        }
                        var obj = new JObject
                        {
                            ["fields"] = fieldCount,
                            ["fieldNames"] = new JArray(fields),
                            ["isKeySchedule"] = def != null && def.IsKeySchedule,
                            ["isTemplate"] = s.IsTemplate,
                            ["isTitleblockRevisionSchedule"] = s.IsTitleblockRevisionSchedule,
                        };
                        candidates.Add(new KeyValuePair<string, JObject>(FidelityKeyName(s.Name ?? ""), obj));
                    }
                    catch (Exception ex)
                    {
                        errors.Add("schedule «" + (s.Name ?? "") + "»: " + ex.Message);
                    }
                }
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) { errors.Add("schedules: " + ex.Message); }
            return FidelityFromCandidates(candidates);
        }

        private static Dictionary<string, JObject> FidelityRooms(Document doc, List<string> errors, CancellationToken ct)
        {
            var candidates = new List<KeyValuePair<string, JObject>>();
            try
            {
                foreach (SpatialElement spatial in new FilteredElementCollector(doc).OfClass(typeof(SpatialElement)).Cast<SpatialElement>())
                {
                    ct.ThrowIfCancellationRequested();
                    var room = spatial as Room;
                    if (room == null) continue;
                    try
                    {
                        var number = room.Number ?? "";
                        var name = RoomBaseName(room) ?? "";
                        var levelName = room.Level != null ? (room.Level.Name ?? "") : "";
                        var placed = room.Area > 1e-9 && room.Level != null;
                        var baseKey = (number + " " + name).Trim();
                        candidates.Add(new KeyValuePair<string, JObject>(baseKey, new JObject
                        {
                            ["number"] = number,
                            ["name"] = name,
                            ["level"] = levelName,
                            ["placed"] = placed,
                            ["area_m2"] = FidelityNumber(Round(room.Area * 0.09290304, 3)),
                            ["perimeter_mm"] = FidelityNumber(Round(ToMm(room.Perimeter), 2)),
                        }));
                    }
                    catch (Exception ex)
                    {
                        errors.Add("room #" + IdValue(room.Id) + ": " + ex.Message);
                    }
                }
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) { errors.Add("rooms: " + ex.Message); }
            return FidelityFromCandidates(candidates);
        }

        private static Dictionary<string, JObject> FidelityWarnings(Document doc, List<string> errors, CancellationToken ct)
        {
            var counts = new Dictionary<string, int>(StringComparer.Ordinal);
            FidelityAttempt(errors, "warnings", () =>
            {
                foreach (var warning in doc.GetWarnings())
                {
                    ct.ThrowIfCancellationRequested();
                    var text = "";
                    try { text = warning.GetDescriptionText() ?? ""; }
                    catch (Exception ex) { throw new InvalidOperationException("warning text: " + ex.Message, ex); }
                    if (text.Length == 0) continue;
                    int c;
                    counts.TryGetValue(text, out c);
                    counts[text] = c + 1;
                }
            });
            var map = new Dictionary<string, JObject>(StringComparer.Ordinal);
            foreach (var pair in counts)
                map[pair.Key] = new JObject { ["count"] = pair.Value };
            return map;
        }

        private static void FidelityAddErrors(RevitFidelityDiff diffs, string section, List<string> sourceErrors, List<string> targetErrors)
        {
            foreach (var e in sourceErrors) diffs.AddSectionError(section, "source: " + e);
            foreach (var e in targetErrors) diffs.AddSectionError(section, "target: " + e);
        }

        private RevitReadResult CompareModels(UIApplication app, JObject args, CancellationToken ct)
        {
            var target = RequireDoc(app);
            Document source = null;
            var otherText = Str(args, "otherDocument");
            if (!string.IsNullOrWhiteSpace(otherText))
            {
                var projectMatches = new List<Document>();
                foreach (Document d in app.Application.Documents)
                {
                    if (!IsEligibleFidelityDocument(d)) continue;
                    var title = d.Title ?? "";
                    var path = d.PathName ?? "";
                    if (title.IndexOf(otherText, StringComparison.OrdinalIgnoreCase) >= 0 || path.IndexOf(otherText, StringComparison.OrdinalIgnoreCase) >= 0)
                        projectMatches.Add(d);
                }
                if (projectMatches.Count == 1) source = projectMatches[0];
                else if (projectMatches.Count > 1)
                    throw new ToolFailure("Document \"" + otherText + "\" is ambiguous among open project documents: " + string.Join(", ", projectMatches.Take(5).Select(d => d.Title)));
                else
                {
                    var matched = FindDocument(app, otherText);
                    if (!IsEligibleFidelityDocument(matched))
                        throw new ToolFailure("Document «" + (matched != null ? matched.Title : otherText) + "» is a family document or a linked document opened for a link; compare_models requires project documents opened as separate files.");
                    source = matched;
                }
            }
            else
            {
                var eligible = new List<Document>();
                foreach (Document d in app.Application.Documents)
                {
                    if (!IsEligibleFidelityDocument(d)) continue;
                    if (IsSameFidelityDocument(d, target)) continue;
                    eligible.Add(d);
                }
                if (eligible.Count == 1) source = eligible[0];
                else
                    throw new ToolFailure("Specify otherDocument (name or part of path) of the comparison model. Eligible open project documents: " + (eligible.Count == 0 ? "(none)" : string.Join(", ", eligible.Select(d => d.Title))));
            }
            if (source == null) throw new ToolFailure("The comparison document was not found.");
            if (IsSameFidelityDocument(source, target))
                throw new ToolFailure("otherDocument resolves to the active document; open the source/target model as another document and retry.");

            var sections = RevitFidelityDiff.ResolveSections(Strings(args, "sections"));
            var maxRows = OptInt(args, "maxRows") ?? RevitFidelityDiff.DefaultMaxRows;
            var diffs = new RevitFidelityDiff(maxRows);
            FidelityInstanceIndex sourceIndex = null;
            FidelityInstanceIndex targetIndex = null;
            var needIndex = sections.Contains("families") || sections.Contains("categories");

            foreach (var section in sections)
            {
                ct.ThrowIfCancellationRequested();
                var sourceErrors = new List<string>();
                var targetErrors = new List<string>();
                Dictionary<string, JObject> sourceMap = null;
                Dictionary<string, JObject> targetMap = null;
                try
                {
                    switch (section)
                    {
                        case "project":
                            sourceMap = FidelityProject(source, sourceErrors, ct);
                            targetMap = FidelityProject(target, targetErrors, ct);
                            break;
                        case "phases":
                            sourceMap = FidelityPhases(source, sourceErrors, ct);
                            targetMap = FidelityPhases(target, targetErrors, ct);
                            break;
                        case "levels":
                            sourceMap = FidelityLevels(source, sourceErrors, ct);
                            targetMap = FidelityLevels(target, targetErrors, ct);
                            break;
                        case "materials":
                            sourceMap = FidelityMaterials(source, sourceErrors, ct);
                            targetMap = FidelityMaterials(target, targetErrors, ct);
                            break;
                        case "families":
                        case "categories":
                            if (needIndex && sourceIndex == null)
                            {
                                try { sourceIndex = BuildFidelityInstanceIndex(source, ct); }
                                catch (OperationCanceledException) { throw; }
                                catch (Exception ex) { sourceIndex = new FidelityInstanceIndex(); sourceIndex.Errors.Add(ex.Message); }
                                try { targetIndex = BuildFidelityInstanceIndex(target, ct); }
                                catch (OperationCanceledException) { throw; }
                                catch (Exception ex) { targetIndex = new FidelityInstanceIndex(); targetIndex.Errors.Add(ex.Message); }
                            }
                            sourceErrors.AddRange(sourceIndex.Errors);
                            targetErrors.AddRange(targetIndex.Errors);
                            if (sourceErrors.Count == 0 && targetErrors.Count == 0)
                            {
                                if (section == "families")
                                {
                                    sourceMap = FidelityFamilies(source, sourceIndex, sourceErrors, ct);
                                    targetMap = FidelityFamilies(target, targetIndex, targetErrors, ct);
                                }
                                else
                                {
                                    sourceMap = FidelityCategories(sourceIndex);
                                    targetMap = FidelityCategories(targetIndex);
                                }
                            }
                            break;
                        case "views":
                            sourceMap = FidelityViews(source, sourceErrors, ct);
                            targetMap = FidelityViews(target, targetErrors, ct);
                            break;
                        case "sheets":
                            sourceMap = FidelitySheets(source, sourceErrors, ct);
                            targetMap = FidelitySheets(target, targetErrors, ct);
                            break;
                        case "schedules":
                            sourceMap = FidelitySchedules(source, sourceErrors, ct);
                            targetMap = FidelitySchedules(target, targetErrors, ct);
                            break;
                        case "rooms":
                            sourceMap = FidelityRooms(source, sourceErrors, ct);
                            targetMap = FidelityRooms(target, targetErrors, ct);
                            break;
                        case "warnings":
                            sourceMap = FidelityWarnings(source, sourceErrors, ct);
                            targetMap = FidelityWarnings(target, targetErrors, ct);
                            break;
                    }
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex) { sourceErrors.Add(ex.Message); }
                if (sourceErrors.Count > 0 || targetErrors.Count > 0 || sourceMap == null || targetMap == null)
                {
                    if (sourceErrors.Count == 0 && targetErrors.Count == 0) sourceErrors.Add("section snapshot was not produced");
                    FidelityAddErrors(diffs, section, sourceErrors, targetErrors);
                }
                else
                {
                    diffs.CompareMaps(section, sourceMap, targetMap);
                }
            }

            var notCompared = new JArray();
            foreach (var section in sections)
            {
                var stats = diffs.SectionStats[section] as JObject;
                if (stats == null || (stats["compared"] != null && !(bool)stats["compared"])) notCompared.Add(section);
            }
            var extra = new JObject
            {
                ["targetDocument"] = new JObject { ["title"] = target.Title ?? "", ["path"] = target.PathName ?? "" },
                ["sourceDocument"] = new JObject { ["title"] = source.Title ?? "", ["path"] = source.PathName ?? "" },
                ["sections"] = new JArray(sections),
                ["sectionStats"] = diffs.SectionStats,
                ["errors"] = diffs.Errors,
                ["notComparedSections"] = notCompared,
                ["totalDifferences"] = diffs.TotalDifferences,
                ["rowsReturned"] = diffs.Rows.Count,
                ["rowsTruncated"] = diffs.TotalDifferences > diffs.Rows.Count,
                ["maxRows"] = diffs.MaxRows,
                ["hint"] = "Rows list differences of the target active document compared with otherDocument (source → target). Sections marked compared=false with errors were not compared and must not be treated as matching; filter sections with sections=[...]; use the returned dataset for the full table.",
            };
            return RevitReadResult.FromTable(new RevitTable("Model fidelity comparison", new[] { "section", "change", "key", "field", "source", "target" }, diffs.Rows), extra);
        }
    }
}
