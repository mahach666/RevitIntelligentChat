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
        private static readonly string[] AllPurgeTargets = { "types", "materials", "fillPatterns", "linePatterns", "viewTemplates", "views", "filters", "schedules" };

        private static void VisitCategories(CategoryNameMap map, Action<Category> visit)
        {
            if (map == null) return;
            foreach (Category c in map)
            {
                if (c == null) continue;
                visit(c);
                VisitCategories(c.SubCategories, visit);
            }
        }

        private static void AddValidId(HashSet<long> set, ElementId id)
        {
            if (id == null || id == ElementId.InvalidElementId) return;
            var v = IdValue(id);
            if (v != 0) set.Add(v);
        }

        private static void AddPatternId(HashSet<long> set, ElementId id)
        {
            if (id == null || id == ElementId.InvalidElementId) return;
            var v = IdValue(id);
            if (v != 0) set.Add(v);
        }

        private static string ElementLabelForPurge(Document doc, Element e)
        {
            if (e == null) return "";
            var family = "";
            var type = "";
            try { family = FamilyName(doc, e) ?? ""; } catch (Exception) { }
            try { type = TypeName(doc, e) ?? ""; } catch (Exception) { }
            var name = SafeName(e);
            var label = !string.IsNullOrEmpty(family) && !string.IsNullOrEmpty(type) ? family + ": " + type : (!string.IsNullOrEmpty(type) ? type : name);
            if (!string.IsNullOrEmpty(name) && name != label) label = label + " («" + name + "»)";
            return "#" + IdValue(e.Id) + " " + (label ?? "");
        }

        private static List<Element> PurgeCandidates(Document doc, string target)
        {
            var list = new List<Element>();
            switch (target)
            {
                case "types":
                {
                    var used = new HashSet<long>();
                    var symbols = new HashSet<long>();
                    foreach (var sym in new FilteredElementCollector(doc).OfClass(typeof(FamilySymbol)).Cast<FamilySymbol>())
                        symbols.Add(IdValue(sym.Id));
                    var allElements = new FilteredElementCollector(doc).WhereElementIsNotElementType().ToElements()
                        .Concat(new FilteredElementCollector(doc).WhereElementIsElementType().ToElements()).ToList();
                    foreach (var e in allElements)
                    {
                        if (e == null) continue;
                        try
                        {
                            // every instance (not only FamilyInstance: walls, railings, stairs, panels, ...) references its type
                            var tid = e.GetTypeId();
                            if (tid != null && tid != ElementId.InvalidElementId) AddValidId(used, tid);
                        }
                        catch (Exception) { }
                        try
                        {
                            // types and instances can reference types through parameters (balusters, profiles, curtain panels, etc.)
                            foreach (Parameter prm in e.Parameters)
                            {
                                if (prm == null || prm.StorageType != StorageType.ElementId) continue;
                                var pid = prm.AsElementId();
                                if (pid == null || pid == ElementId.InvalidElementId) continue;
                                var v = IdValue(pid);
                                if (symbols.Contains(v)) used.Add(v);
                            }
                        }
                        catch (Exception) { }
                    }
                    foreach (FamilySymbol symbol in new FilteredElementCollector(doc).OfClass(typeof(FamilySymbol)).Cast<FamilySymbol>().OrderBy(t => t.Name))
                    {
                        if (!used.Contains(IdValue(symbol.Id))) list.Add(symbol);
                    }
                    break;
                }
                case "materials":
                case "fillPatterns":
                case "linePatterns":
                {
                    var referenced = new HashSet<long>();
                    var paramReferenced = new HashSet<long>();
                    var all = new FilteredElementCollector(doc).WhereElementIsNotElementType().ToElements()
                        .Concat(new FilteredElementCollector(doc).WhereElementIsElementType().ToElements()).ToList();
                    foreach (var e in all)
                    {
                        if (e == null) continue;
                        try
                        {
                            foreach (var mid in e.GetMaterialIds(true)) AddValidId(referenced, mid);
                        }
                        catch (Exception) { }
                        try
                        {
                            var host = e as HostObjAttributes;
                            if (host != null)
                            {
                                var cs = host.GetCompoundStructure();
                                if (cs != null)
                                {
                                    foreach (var layer in cs.GetLayers())
                                        if (layer != null) AddValidId(referenced, layer.MaterialId);
                                }
                            }
                        }
                        catch (Exception) { }
                        try
                        {
                            foreach (Parameter p in e.Parameters)
                            {
                                if (p == null || p.StorageType != StorageType.ElementId) continue;
                                var pid = p.AsElementId();
                                if (pid == null || pid == ElementId.InvalidElementId) continue;
                                var v = IdValue(pid);
                                if (v != 0) paramReferenced.Add(v);
                            }
                        }
                        catch (Exception) { }
                    }
                    if (target == "materials")
                    {
                        VisitCategories(doc.Settings.Categories, c =>
                        {
                            try { if (c.Material != null) referenced.Add(IdValue(c.Material.Id)); } catch (Exception) { }
                        });
                        foreach (Material mat in all.OfType<Material>())
                        {
                            try
                            {
                                AddValidId(paramReferenced, mat.AppearanceAssetId);
                            }
                            catch (Exception) { }
                        }
                        // materials may be referenced by parameters anywhere
                        foreach (var id in paramReferenced)
                        {
                            var el = doc.GetElement(MakeId(id));
                            if (el is Material) referenced.Add(id);
                        }
                        // materials referenced by material takeoff? keep materials used by all material-bearing elements above
                        foreach (Material mat in new FilteredElementCollector(doc).OfClass(typeof(Material)).Cast<Material>().OrderBy(m => m.Name))
                        {
                            if (!referenced.Contains(IdValue(mat.Id))) list.Add(mat);
                        }
                    }
                    else if (target == "fillPatterns")
                    {
                        foreach (Material mat in new FilteredElementCollector(doc).OfClass(typeof(Material)).Cast<Material>())
                        {
                            try
                            {
                                AddPatternId(referenced, mat.SurfaceForegroundPatternId);
                                AddPatternId(referenced, mat.SurfaceBackgroundPatternId);
                                AddPatternId(referenced, mat.CutForegroundPatternId);
                                AddPatternId(referenced, mat.CutBackgroundPatternId);
                            }
                            catch (Exception) { }
                        }
                        foreach (FilledRegionType frt in new FilteredElementCollector(doc).OfClass(typeof(FilledRegionType)).Cast<FilledRegionType>())
                        {
                            try
                            {
                                AddPatternId(referenced, frt.ForegroundPatternId);
                                AddPatternId(referenced, frt.BackgroundPatternId);
                            }
                            catch (Exception) { }
                        }
                        foreach (var id in paramReferenced)
                        {
                            if (doc.GetElement(MakeId(id)) is FillPatternElement) referenced.Add(id);
                        }
                        foreach (View v in new FilteredElementCollector(doc).OfClass(typeof(View)).Cast<View>())
                        {
                            try
                            {
                                foreach (var fid in v.GetFilters())
                                {
                                    var ogs = v.GetFilterOverrides(fid);
                                    if (ogs == null) continue;
                                    AddPatternId(referenced, ogs.SurfaceForegroundPatternId);
                                    AddPatternId(referenced, ogs.SurfaceBackgroundPatternId);
                                    AddPatternId(referenced, ogs.CutForegroundPatternId);
                                    AddPatternId(referenced, ogs.CutBackgroundPatternId);
                                }
                            }
                            catch (Exception) { }
                        }
                        foreach (FillPatternElement fpe in new FilteredElementCollector(doc).OfClass(typeof(FillPatternElement)).Cast<FillPatternElement>().OrderBy(f => f.Name))
                        {
                            if (!referenced.Contains(IdValue(fpe.Id))) list.Add(fpe);
                        }
                    }
                    else
                    {
                        VisitCategories(doc.Settings.Categories, c =>
                        {
                            try
                            {
                                AddPatternId(referenced, c.GetLinePatternId(GraphicsStyleType.Projection));
                                AddPatternId(referenced, c.GetLinePatternId(GraphicsStyleType.Cut));
                            }
                            catch (Exception) { }
                        });
                        try { AddPatternId(referenced, LinePatternElement.GetSolidPatternId()); } catch (Exception) { }
                        foreach (var id in paramReferenced)
                        {
                            if (doc.GetElement(MakeId(id)) is LinePatternElement) referenced.Add(id);
                        }
                        foreach (View v in new FilteredElementCollector(doc).OfClass(typeof(View)).Cast<View>())
                        {
                            try
                            {
                                foreach (var fid in v.GetFilters())
                                {
                                    var ogs = v.GetFilterOverrides(fid);
                                    if (ogs == null) continue;
                                    AddPatternId(referenced, ogs.ProjectionLinePatternId);
                                    AddPatternId(referenced, ogs.CutLinePatternId);
                                }
                            }
                            catch (Exception) { }
                        }
                        foreach (LinePatternElement lpe in new FilteredElementCollector(doc).OfClass(typeof(LinePatternElement)).Cast<LinePatternElement>().OrderBy(l => l.Name))
                        {
                            if (!referenced.Contains(IdValue(lpe.Id))) list.Add(lpe);
                        }
                    }
                    break;
                }
                case "viewTemplates":
                {
                    var used = new HashSet<long>();
                    foreach (View v in new FilteredElementCollector(doc).OfClass(typeof(View)).Cast<View>())
                    {
                        if (v.IsTemplate) continue;
                        try { if (v.ViewTemplateId != null && v.ViewTemplateId != ElementId.InvalidElementId) used.Add(IdValue(v.ViewTemplateId)); } catch (Exception) { }
                    }
                    foreach (ViewFamilyType vft in new FilteredElementCollector(doc).OfClass(typeof(ViewFamilyType)).Cast<ViewFamilyType>())
                    {
                        try { if (vft.DefaultTemplateId != null && vft.DefaultTemplateId != ElementId.InvalidElementId) used.Add(IdValue(vft.DefaultTemplateId)); } catch (Exception) { }
                    }
                    foreach (View t in new FilteredElementCollector(doc).OfClass(typeof(View)).Cast<View>().Where(v => v.IsTemplate).OrderBy(v => v.Name))
                    {
                        if (!used.Contains(IdValue(t.Id))) list.Add(t);
                    }
                    break;
                }
                case "views":
                {
                    var placed = new HashSet<long>();
                    foreach (ViewSheet sheet in new FilteredElementCollector(doc).OfClass(typeof(ViewSheet)).Cast<ViewSheet>())
                    {
                        try { foreach (var vid in sheet.GetAllPlacedViews()) placed.Add(IdValue(vid)); } catch (Exception) { }
                    }
                    var activeId = doc.ActiveView != null ? IdValue(doc.ActiveView.Id) : 0;
                    var views = new FilteredElementCollector(doc).OfClass(typeof(View)).Cast<View>().ToList();
                    var count3d = views.Count(v => v.ViewType == ViewType.ThreeD && !v.IsTemplate);
                    foreach (var v in views.Where(v => !v.IsTemplate).OrderBy(v => v.Name))
                    {
                        if (v is ViewSheet) continue;
                        if (v is ViewSchedule) continue;
                        if (v.ViewType == ViewType.ProjectBrowser || v.ViewType == ViewType.SystemBrowser || v.ViewType == ViewType.Internal || v.ViewType == ViewType.Report) continue;
                        if (IdValue(v.Id) == activeId) continue;
                        if (placed.Contains(IdValue(v.Id))) continue;
                        var hasDependents = false;
                        try { hasDependents = v.GetDependentViewIds() != null && v.GetDependentViewIds().Count > 0; } catch (Exception) { }
                        if (hasDependents) continue;
                        if (v.ViewType == ViewType.ThreeD && (count3d <= 1 || string.Equals(v.Name ?? "", "{3D}", StringComparison.OrdinalIgnoreCase))) continue;
                        list.Add(v);
                    }
                    break;
                }
                case "filters":
                {
                    var used = new HashSet<long>();
                    foreach (View v in new FilteredElementCollector(doc).OfClass(typeof(View)).Cast<View>())
                    {
                        try { foreach (var fid in v.GetFilters()) used.Add(IdValue(fid)); } catch (Exception) { }
                    }
                    foreach (ParameterFilterElement f in new FilteredElementCollector(doc).OfClass(typeof(ParameterFilterElement)).Cast<ParameterFilterElement>().OrderBy(f => f.Name))
                    {
                        if (!used.Contains(IdValue(f.Id))) list.Add(f);
                    }
                    break;
                }
                case "schedules":
                {
                    var placed = new HashSet<long>();
                    foreach (ScheduleSheetInstance inst in new FilteredElementCollector(doc).OfClass(typeof(ScheduleSheetInstance)).Cast<ScheduleSheetInstance>())
                    {
                        try { if (inst.ScheduleId != null && inst.ScheduleId != ElementId.InvalidElementId) placed.Add(IdValue(inst.ScheduleId)); } catch (Exception) { }
                    }
                    foreach (ViewSchedule s in new FilteredElementCollector(doc).OfClass(typeof(ViewSchedule)).Cast<ViewSchedule>().OrderBy(s => s.Name))
                    {
                        if (s.IsTitleblockRevisionSchedule) continue;
                        if (s.IsTemplate) continue;
                        if (placed.Contains(IdValue(s.Id))) continue;
                        list.Add(s);
                    }
                    break;
                }
            }
            return list;
        }

        private RevitWritePlan PreparePurgeUnused(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var requested = Strings(args, "targets").Select(t => (t ?? "").Trim()).Where(t => t.Length > 0).ToList();
            var wantAll = false;
            if (requested.Any(t => string.Equals(t, "all", StringComparison.OrdinalIgnoreCase) || string.Equals(t, "everything", StringComparison.OrdinalIgnoreCase)))
                wantAll = true;
            var targets = new List<string>();
            if (wantAll)
            {
                targets.AddRange(AllPurgeTargets);
            }
            else if (requested.Count == 0)
            {
                targets.Add("types");
            }
            else
            {
                foreach (var raw in requested)
                {
                    var canonical = AllPurgeTargets.FirstOrDefault(t => string.Equals(t, raw, StringComparison.OrdinalIgnoreCase));
                    if (canonical == null)
                        throw new ToolFailure("Unknown purge target \"" + raw + "\". Targets: " + string.Join(", ", AllPurgeTargets) + ", all.");
                    if (!targets.Contains(canonical)) targets.Add(canonical);
                }
            }
            var payload = new JObject();
            var lines = new List<string>();
            var total = 0;
            foreach (var target in targets)
            {
                var candidates = PurgeCandidates(doc, target);
                payload[target] = ToJArray(candidates.Select(e => IdValue(e.Id)));
                total += candidates.Count;
                lines.Add(target + ": " + candidates.Count + (candidates.Count == 0 ? "" : " — " + string.Join(", ", candidates.Take(6).Select(e => ElementLabelForPurge(doc, e))) + (candidates.Count > 6 ? ", …" : "")));
            }
            if (total == 0)
                return Plan("Purge unused assets", new[] { "No unused assets found for: " + string.Join(", ", targets) }, new JObject(), "No unused assets found for the selected targets (" + string.Join(", ", targets) + ").");
            return Plan("Purge unused assets: " + total, lines, payload);
        }

        private JObject ApplyPurgeUnused(UIApplication app, JObject payload)
        {
            var doc = RequireDoc(app);
            var deletedByTarget = new JObject();
            var problems = new JArray();
            var allDeleted = new List<long>();
            var warnings = new List<string>();
            foreach (var target in AllPurgeTargets)
            {
                var ids = Ids(payload, target);
                if (ids.Count == 0) continue;
                var deleted = new JArray();
                foreach (var id in ids)
                {
                    try
                    {
                        var el = doc.GetElement(MakeId(id));
                        if (el == null)
                        {
                            problems.Add(new JObject { ["target"] = target, ["elementId"] = id, ["reason"] = "element not found" });
                            continue;
                        }
                        ICollection<ElementId> removed = null;
                        var txWarnings = new List<string>();
                        try
                        {
                            InTransaction(doc, "RevitIntelligentChat: purge " + target, () =>
                            {
                                removed = doc.Delete(MakeId(id));
                                return 0;
                            }, out txWarnings);
                        }
                        catch (Exception ex)
                        {
                            problems.Add(new JObject { ["target"] = target, ["elementId"] = id, ["reason"] = ex.Message });
                            continue;
                        }
                        if (removed != null && removed.Count > 0)
                        {
                            deleted.Add(id);
                            allDeleted.Add(id);
                        }
                        else
                            problems.Add(new JObject { ["target"] = target, ["elementId"] = id, ["reason"] = "Revit did not delete the element" });
                    }
                    catch (Exception ex)
                    {
                        problems.Add(new JObject { ["target"] = target, ["elementId"] = id, ["reason"] = ex.Message });
                    }
                }
                deletedByTarget[target] = deleted;
            }
            var result = new JObject
            {
                ["applied"] = allDeleted.Count > 0,
                ["deletedCount"] = allDeleted.Count,
                ["deletedIds"] = ToJArray(allDeleted),
                ["deletedByTarget"] = deletedByTarget,
            };
            if (problems.Count > 0) result["problems"] = new JArray(problems.Take(100));
            AddWarnings(result, warnings);
            return result;
        }
    }
}
