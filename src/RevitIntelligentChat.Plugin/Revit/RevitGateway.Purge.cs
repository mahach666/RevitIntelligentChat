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
        private static readonly string[] AllPurgeTargets = { "types", "materials", "fillPatterns", "linePatterns", "viewTemplates", "views", "filters", "schedules" };

        // "all" deliberately excludes views and schedules: for those targets "unused" means "not placed on a sheet",
        // which would delete ordinary working views and unplaced schedules. They remain explicit opt-in targets.
        private static readonly string[] DefaultAllPurgeTargets = { "types", "materials", "fillPatterns", "linePatterns", "viewTemplates", "filters" };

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

        private static List<ElementId> PurgeCategoryIds(Document doc)
        {
            var ids = new List<ElementId>();
            var seen = new HashSet<long>();
            VisitCategories(doc.Settings.Categories, c =>
            {
                try
                {
                    var id = c.Id;
                    if (id == null || id == ElementId.InvalidElementId) return;
                    if (seen.Add(IdValue(id))) ids.Add(id);
                }
                catch (Exception) { }
            });
            return ids;
        }

        private static bool PurgeViewSupportsGraphicOverrides(View v)
        {
            if (v == null || v is ViewSchedule) return false;
            var vt = v.ViewType;
            return vt != ViewType.ProjectBrowser && vt != ViewType.SystemBrowser && vt != ViewType.Internal && vt != ViewType.Report;
        }

        private sealed class PurgePatternReferences
        {
            public readonly HashSet<long> Fill = new HashSet<long>();
            public readonly HashSet<long> Line = new HashSet<long>();
        }

        private static void AddOverrideGraphicPatterns(OverrideGraphicSettings ogs, HashSet<long> fill, HashSet<long> line)
        {
            if (ogs == null) return;
            if (fill != null)
            {
                try { AddPatternId(fill, ogs.SurfaceForegroundPatternId); } catch (Exception) { }
                try { AddPatternId(fill, ogs.SurfaceBackgroundPatternId); } catch (Exception) { }
                try { AddPatternId(fill, ogs.CutForegroundPatternId); } catch (Exception) { }
                try { AddPatternId(fill, ogs.CutBackgroundPatternId); } catch (Exception) { }
            }
            if (line != null)
            {
                try { AddPatternId(line, ogs.ProjectionLinePatternId); } catch (Exception) { }
                try { AddPatternId(line, ogs.CutLinePatternId); } catch (Exception) { }
            }
        }

        /// <summary>
        /// Collects fill and line patterns referenced by view filters, category overrides in views (including templates)
        /// and element overrides in views. Both pattern sets are gathered in one pass so targets=all does not scan
        /// every view twice.
        /// </summary>
        private static PurgePatternReferences CollectViewOverridePatternReferences(Document doc)
        {
            var result = new PurgePatternReferences();
            var categoryIds = PurgeCategoryIds(doc);
            var views = new FilteredElementCollector(doc).OfClass(typeof(View)).Cast<View>().ToList();
            foreach (var v in views)
            {
                if (v == null || !PurgeViewSupportsGraphicOverrides(v)) continue;
                try
                {
                    foreach (var fid in v.GetFilters())
                    {
                        try { AddOverrideGraphicPatterns(v.GetFilterOverrides(fid), result.Fill, result.Line); } catch (Exception) { }
                    }
                }
                catch (Exception) { }
                // Category overrides: scan all project categories (values are defaults for categories without overrides).
                foreach (var cid in categoryIds)
                {
                    try { AddOverrideGraphicPatterns(v.GetCategoryOverrides(cid), result.Fill, result.Line); } catch (Exception) { }
                }
                // Element overrides: only non-template views keep per-element overrides; collect visible elements on demand.
                if (v.IsTemplate) continue;
                List<ElementId> elementIds;
                try { elementIds = new FilteredElementCollector(doc, v.Id).WhereElementIsNotElementType().ToElementIds().ToList(); }
                catch (Exception) { continue; }
                foreach (var eid in elementIds)
                {
                    try { AddOverrideGraphicPatterns(v.GetElementOverrides(eid), result.Fill, result.Line); } catch (Exception) { }
                }
            }
            return result;
        }

        private static void AddTypeOrFamilyReference(Document doc, HashSet<long> used, ElementId id, int depth = 0)
        {
            if (id == null || id == ElementId.InvalidElementId) return;
            AddValidId(used, id);
            if (depth > 2) return;
            try
            {
                var el = doc.GetElement(id);
                var family = el as Family;
                if (family != null)
                {
                    foreach (var sid in family.GetFamilySymbolIds() ?? new HashSet<ElementId>()) AddValidId(used, sid);
                    return;
                }
                var railType = el as ContinuousRailType;
                if (railType != null) AddTypeOrFamilyReference(doc, used, railType.ProfileId, depth + 1);
            }
            catch (Exception) { }
        }

        /// <summary>Baluster/post families and rail profiles of railing types are not reachable through element parameters.</summary>
        private static void AddRailingTypeReferences(Document doc, HashSet<long> used)
        {
            foreach (RailingType rt in new FilteredElementCollector(doc).OfClass(typeof(RailingType)).Cast<RailingType>())
            {
                try { AddTypeOrFamilyReference(doc, used, rt.TopRailType); } catch (Exception) { }
                try { AddTypeOrFamilyReference(doc, used, rt.PrimaryHandrailType); } catch (Exception) { }
                try { AddTypeOrFamilyReference(doc, used, rt.SecondaryHandrailType); } catch (Exception) { }
                try
                {
                    var placement = rt.BalusterPlacement;
                    if (placement == null) continue;
                    AddTypeOrFamilyReference(doc, used, placement.BalusterPerTreadFamilyId);
                    var balusterPattern = placement.BalusterPattern;
                    if (balusterPattern != null)
                    {
                        var count = balusterPattern.GetBalusterCount();
                        for (var i = 0; i < count; i++)
                        {
                            var info = balusterPattern.GetBaluster(i);
                            if (info != null) AddTypeOrFamilyReference(doc, used, info.BalusterFamilyId);
                        }
                        AddTypeOrFamilyReference(doc, used, balusterPattern.ExcessLengthFillBalusterId);
                    }
                    var postPattern = placement.PostPattern;
                    if (postPattern != null)
                    {
                        if (postPattern.StartPost != null) AddTypeOrFamilyReference(doc, used, postPattern.StartPost.BalusterFamilyId);
                        if (postPattern.EndPost != null) AddTypeOrFamilyReference(doc, used, postPattern.EndPost.BalusterFamilyId);
                        if (postPattern.CornerPost != null) AddTypeOrFamilyReference(doc, used, postPattern.CornerPost.BalusterFamilyId);
                    }
                }
                catch (Exception) { }
                try
                {
                    var railStructure = rt.RailStructure;
                    if (railStructure == null) continue;
                    var count = railStructure.GetNonContinuousRailCount();
                    for (var i = 0; i < count; i++)
                    {
                        var rail = railStructure.GetNonContinuousRail(i);
                        if (rail != null) AddTypeOrFamilyReference(doc, used, rail.ProfileId);
                    }
                }
                catch (Exception) { }
            }
        }

#if REVIT2024_OR_LATER
        private static HashSet<long> TryGetRevitUnused(Document doc)
        {
            try
            {
                var ids = doc.GetUnusedElements(new HashSet<ElementId>());
                if (ids == null) return new HashSet<long>();
                var set = new HashSet<long>();
                foreach (var id in ids)
                {
                    if (id == null || id == ElementId.InvalidElementId) continue;
                    var v = IdValue(id);
                    if (v != 0) set.Add(v);
                }
                return set;
            }
            catch (Exception) { return null; }
        }
#endif

        private static bool PurgeTargetUsesRevitUnused(string target)
        {
            return target == "types" || target == "materials" || target == "fillPatterns" || target == "linePatterns" || target == "viewTemplates";
        }

        private static List<Element> PurgeRevitUnusedCandidates(Document doc, string target, HashSet<long> revitUnused)
        {
            var list = new List<Element>();
            switch (target)
            {
                case "types":
                    foreach (FamilySymbol e in new FilteredElementCollector(doc).OfClass(typeof(FamilySymbol)).Cast<FamilySymbol>().OrderBy(t => t.Name))
                        if (revitUnused.Contains(IdValue(e.Id))) list.Add(e);
                    break;
                case "materials":
                    foreach (Material e in new FilteredElementCollector(doc).OfClass(typeof(Material)).Cast<Material>().OrderBy(m => m.Name))
                        if (revitUnused.Contains(IdValue(e.Id))) list.Add(e);
                    break;
                case "fillPatterns":
                    foreach (FillPatternElement e in new FilteredElementCollector(doc).OfClass(typeof(FillPatternElement)).Cast<FillPatternElement>().OrderBy(f => f.Name))
                        if (revitUnused.Contains(IdValue(e.Id))) list.Add(e);
                    break;
                case "linePatterns":
                    foreach (LinePatternElement e in new FilteredElementCollector(doc).OfClass(typeof(LinePatternElement)).Cast<LinePatternElement>().OrderBy(l => l.Name))
                        if (revitUnused.Contains(IdValue(e.Id))) list.Add(e);
                    break;
                case "viewTemplates":
                    foreach (View e in new FilteredElementCollector(doc).OfClass(typeof(View)).Cast<View>().Where(v => v.IsTemplate).OrderBy(v => v.Name))
                        if (revitUnused.Contains(IdValue(e.Id))) list.Add(e);
                    break;
            }
            return list;
        }

        private static List<Element> PurgeCandidates(Document doc, string target, HashSet<long> revitUnused = null, PurgePatternReferences patternRefs = null)
        {
            if (revitUnused != null && PurgeTargetUsesRevitUnused(target))
                return PurgeRevitUnusedCandidates(doc, target, revitUnused);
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
                    AddRailingTypeReferences(doc, used);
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
#if REVIT2022_OR_LATER
                        foreach (ColorFillScheme scheme in new FilteredElementCollector(doc).OfClass(typeof(ColorFillScheme)).Cast<ColorFillScheme>())
                        {
                            try
                            {
                                foreach (var entry in scheme.GetEntries() ?? new List<ColorFillSchemeEntry>())
                                {
                                    if (entry != null) AddPatternId(referenced, entry.FillPatternId);
                                }
                            }
                            catch (Exception) { }
                        }
#endif
                        if (patternRefs == null) patternRefs = CollectViewOverridePatternReferences(doc);
                        referenced.UnionWith(patternRefs.Fill);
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
                        if (patternRefs == null) patternRefs = CollectViewOverridePatternReferences(doc);
                        referenced.UnionWith(patternRefs.Line);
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
                        var isKeySchedule = false;
                        try { isKeySchedule = s.Definition != null && s.Definition.IsKeySchedule; } catch (Exception) { }
                        if (isKeySchedule) continue;
                        if (placed.Contains(IdValue(s.Id))) continue;
                        list.Add(s);
                    }
                    break;
                }
            }
            return list;
        }

        private const int PurgeCardPreviewLimit = 25;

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
                targets.AddRange(DefaultAllPurgeTargets);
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
            HashSet<long> revitUnused = null;
#if REVIT2024_OR_LATER
            if (targets.Any(PurgeTargetUsesRevitUnused)) revitUnused = TryGetRevitUnused(doc);
#endif
            // On Revit 2020-2023 (or if Revit's unused list is unavailable) scan view overrides once for both
            // fill and line pattern targets instead of rescanning all views for each target.
            PurgePatternReferences patternRefs = null;
            if (revitUnused == null && (targets.Contains("fillPatterns") || targets.Contains("linePatterns")))
                patternRefs = CollectViewOverridePatternReferences(doc);
            var payload = new JObject();
            var lines = new List<string>();
            var total = 0;
            foreach (var target in targets)
            {
                var candidates = PurgeCandidates(doc, target, revitUnused, patternRefs);
                payload[target] = ToJArray(candidates.Select(e => IdValue(e.Id)));
                total += candidates.Count;
                var preview = candidates.Take(PurgeCardPreviewLimit).Select(e => ElementLabelForPurge(doc, e)).ToList();
                var suffix = candidates.Count > PurgeCardPreviewLimit ? ", … and " + (candidates.Count - PurgeCardPreviewLimit) + " more" : "";
                lines.Add(target + ": " + candidates.Count + (candidates.Count == 0 ? "" : " — " + string.Join(", ", preview) + suffix));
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
            var cascadeIds = new List<long>();
            var cascadeSet = new HashSet<long>();
            var cascadeDeleted = new JArray();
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
                        // Capture labels of dependent elements before deletion, because after the transaction
                        // cascade they cannot be looked up anymore.
                        var dependentLabels = new Dictionary<long, string>();
                        try
                        {
                            var dependents = el.GetDependentElements(null);
                            if (dependents != null)
                            {
                                foreach (var depId in dependents)
                                {
                                    if (depId == null) continue;
                                    var dv = IdValue(depId);
                                    if (dv == 0 || dv == id || dependentLabels.ContainsKey(dv)) continue;
                                    try
                                    {
                                        var depEl = doc.GetElement(depId);
                                        if (depEl != null) dependentLabels[dv] = ElementLabelForPurge(doc, depEl);
                                    }
                                    catch (Exception) { }
                                }
                            }
                        }
                        catch (Exception) { }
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
                            foreach (var removedId in removed)
                            {
                                if (removedId == null) continue;
                                var rv = IdValue(removedId);
                                if (rv == 0 || rv == id || !cascadeSet.Add(rv)) continue;
                                cascadeIds.Add(rv);
                                string label;
                                dependentLabels.TryGetValue(rv, out label);
                                cascadeDeleted.Add(new JObject
                                {
                                    ["target"] = target,
                                    ["requestedId"] = id,
                                    ["id"] = rv,
                                    ["label"] = label ?? "",
                                });
                            }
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
                ["cascadeDeletedCount"] = cascadeIds.Count,
                ["cascadeDeletedIds"] = ToJArray(cascadeIds),
                ["cascadeDeleted"] = cascadeDeleted,
            };
            if (problems.Count > 0) result["problems"] = new JArray(problems.Take(100));
            AddWarnings(result, warnings);
            return result;
        }
    }
}
