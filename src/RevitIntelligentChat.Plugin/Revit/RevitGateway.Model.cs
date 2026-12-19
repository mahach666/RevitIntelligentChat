using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Architecture;
using Autodesk.Revit.DB.Mechanical;
using Autodesk.Revit.UI;
using Newtonsoft.Json.Linq;
using NetIntelligentChat.Core.Tools;
using RevitIntelligentChat.Core.Revit;
using static RevitIntelligentChat.Plugin.Revit.RevitHelpers;

namespace RevitIntelligentChat.Plugin.Revit
{
    internal sealed partial class RevitGateway
    {
        private static UIDocument RequireUiDoc(UIApplication app)
        {
            var ui = app?.ActiveUIDocument;
            if (ui == null || ui.Document == null)
                throw new ToolFailure("No document is open in Revit. Open a model and try again.");
            return ui;
        }

        private static Document RequireDoc(UIApplication app) => RequireUiDoc(app).Document;

        private static string ViewTypeName(View view) => view == null ? "" : view.ViewType.ToString();

        // Not all views (sheets, schedules, browsers, etc.) have discipline/scale/detail level: those properties throw InvalidOperationException.
        private static string SafeViewDiscipline(View view)
        {
            try { return view == null ? "" : view.Discipline.ToString(); } catch (Exception) { return ""; }
        }

        private static string SafeViewDetailLevel(View view)
        {
            try { return view == null ? "" : view.DetailLevel.ToString(); } catch (Exception) { return ""; }
        }

        private static int SafeViewScale(View view)
        {
            try { return view == null ? 0 : view.Scale; } catch (Exception) { return 0; }
        }

        private static JObject ViewSummary(Document doc, View view)
        {
            if (view == null)
                return null;
            var obj = new JObject
            {
                ["id"] = IdValue(view.Id),
                ["name"] = view.Name ?? "",
                ["type"] = ViewTypeName(view),
                ["scale"] = SafeViewScale(view),
                ["detailLevel"] = SafeViewDetailLevel(view),
                ["discipline"] = SafeViewDiscipline(view),
                ["isTemplate"] = view.IsTemplate,
            };
            try
            {
                if (view.GenLevel != null)
                    obj["level"] = view.GenLevel.Name ?? "";
            }
            catch (Exception)
            {
            }
            try
            {
                var templateId = view.ViewTemplateId;
                if (templateId != null && templateId != ElementId.InvalidElementId)
                {
                    var template = doc.GetElement(templateId) as View;
                    if (template != null)
                    {
                        obj["template"] = template.Name ?? "";
                        obj["templateId"] = IdValue(template.Id);
                    }
                }
            }
            catch (Exception)
            {
            }
            try
            {
                var phaseParam = view.get_Parameter(BuiltInParameter.VIEW_PHASE);
                if (phaseParam != null)
                    obj["phase"] = ParameterText(phaseParam) ?? "";
            }
            catch (Exception)
            {
            }
            return obj;
        }

        private static JObject ElementBrief(Document doc, Element element)
        {
            if (element == null)
                return null;
            var obj = new JObject
            {
                ["id"] = IdValue(element.Id),
                ["uniqueId"] = UniqueId(element),
                ["category"] = CategoryName(element),
                ["builtInCategory"] = BuiltInCategoryName(element),
                ["family"] = FamilyName(doc, element),
                ["type"] = TypeName(doc, element),
                ["name"] = SafeElementName(element),
            };
            var mark = Mark(element);
            if (!string.IsNullOrEmpty(mark))
                obj["mark"] = mark;
            var level = LevelName(doc, element);
            if (!string.IsNullOrEmpty(level))
                obj["level"] = level;
            return obj;
        }

        private static Level ResolveLevel(Document doc, string text, bool required = true)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                if (required)
                    throw new ToolFailure("Level (level) was not specified.");
                return null;
            }
            var trimmed = text.Trim();
            long id;
            Element byId = null;
            if (long.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out id))
                byId = doc.GetElement(MakeId(id));
            if (byId is Level byIdLevel)
                return byIdLevel;
            var levels = new FilteredElementCollector(doc).OfClass(typeof(Level)).Cast<Level>().ToList();
            var exact = levels.FirstOrDefault(l => string.Equals(l.Name, trimmed, StringComparison.OrdinalIgnoreCase));
            if (exact != null)
                return exact;
            var partial = levels.FirstOrDefault(l => (l.Name ?? "").IndexOf(trimmed, StringComparison.OrdinalIgnoreCase) >= 0);
            if (partial != null)
                return partial;
            if (required)
                throw new ToolFailure("Level '" + text + "' was not found. Model levels: " + string.Join(", ", levels.Select(l => l.Name)));
            return null;
        }

        private static View ResolveView(Document doc, JObject args, string idName = "viewId", string nameName = "viewName")
        {
            var viewId = OptLong(args, idName);
            if (viewId.HasValue)
            {
                var view = doc.GetElement(MakeId(viewId.Value)) as View;
                if (view == null)
                    throw new ToolFailure("View with id " + viewId.Value + " was not found.");
                return view;
            }
            var name = Str(args, nameName);
            if (!string.IsNullOrWhiteSpace(name))
            {
                var views = new FilteredElementCollector(doc).OfClass(typeof(View)).Cast<View>().ToList();
                var exact = views.FirstOrDefault(v => string.Equals(v.Name, name, StringComparison.OrdinalIgnoreCase));
                if (exact != null)
                    return exact;
                var partial = views.Where(v => (v.Name ?? "").IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0).ToList();
                if (partial.Count == 1)
                    return partial[0];
                throw new ToolFailure("View '" + name + "' " + (partial.Count == 0 ? "was not found." : "is ambiguous: " + string.Join(", ", partial.Take(10).Select(v => v.Name))));
            }
            return doc.ActiveView;
        }

        private static ViewSchedule ResolveSchedule(Document doc, JObject args)
        {
            var scheduleId = OptLong(args, "scheduleId");
            if (scheduleId.HasValue)
            {
                var schedule = doc.GetElement(MakeId(scheduleId.Value)) as ViewSchedule;
                if (schedule == null)
                    throw new ToolFailure("Schedule with id " + scheduleId.Value + " was not found.");
                return schedule;
            }
            var name = Str(doc != null ? args : args, "scheduleName");
            if (string.IsNullOrWhiteSpace(name))
                throw new ToolFailure("Specify scheduleId or scheduleName.");
            var schedules = new FilteredElementCollector(doc).OfClass(typeof(ViewSchedule)).Cast<ViewSchedule>().ToList();
            var exact = schedules.FirstOrDefault(s => string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase));
            if (exact != null)
                return exact;
            var partial = schedules.Where(s => (s.Name ?? "").IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0).ToList();
            if (partial.Count == 1)
                return partial[0];
            throw new ToolFailure("Schedule '" + name + "' " + (partial.Count == 0 ? "was not found." : "is ambiguous: " + string.Join(", ", partial.Take(10).Select(s => s.Name))));
        }

        private static Phase ResolvePhase(Document doc, string text, bool required = true)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                if (required)
                    throw new ToolFailure("Phase (phase) was not specified.");
                return null;
            }
            var trimmed = text.Trim();
            long id;
            Element byId = null;
            if (long.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out id))
                byId = doc.GetElement(MakeId(id));
            if (byId is Phase byIdPhase)
                return byIdPhase;
            var phases = new FilteredElementCollector(doc).OfClass(typeof(Phase)).Cast<Phase>().ToList();
            var exact = phases.FirstOrDefault(p => string.Equals(p.Name, trimmed, StringComparison.OrdinalIgnoreCase));
            if (exact != null)
                return exact;
            var partial = phases.FirstOrDefault(p => (p.Name ?? "").IndexOf(trimmed, StringComparison.OrdinalIgnoreCase) >= 0);
            if (partial != null)
                return partial;
            if (required)
                throw new ToolFailure("Phase '" + text + "' was not found. Model phases: " + string.Join(", ", phases.Select(p => p.Name)));
            return null;
        }

        private static WorksheetInfo NotUsed() => null;
        private sealed class WorksheetInfo { }

        // ---- get_model_info ----

        private RevitReadResult GetModelInfo(UIApplication app)
        {
            var ui = app?.ActiveUIDocument;
            var doc = ui?.Document;
            if (doc == null)
                return RevitReadResult.FromJson(new JObject
                {
                    ["document"] = JValue.CreateNull(),
                    ["message"] = "No document is open in Revit. Open a model.",
                });
            var info = doc.ProjectInformation;
            var project = new JObject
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
            var parameters = new JArray();
            if (info != null)
            {
                foreach (Parameter p in info.Parameters)
                {
                    var text = ParameterText(p);
                    if (string.IsNullOrWhiteSpace(text))
                        continue;
                    parameters.Add(new JObject { ["name"] = p.Definition?.Name ?? "", ["value"] = text });
                }
            }
            project["parameters"] = parameters;

            long count(Func<FilteredElementCollector, FilteredElementCollector> build)
            {
                try
                {
                    return build(new FilteredElementCollector(doc)).GetElementCount();
                }
                catch (Exception)
                {
                    return -1;
                }
            }

            var result = new JObject
            {
                ["document"] = new JObject
                {
                    ["title"] = doc.Title ?? "",
                    ["path"] = doc.PathName ?? "",
                    ["isFamilyDocument"] = doc.IsFamilyDocument,
                    ["isWorkshared"] = doc.IsWorkshared,
                    ["isModified"] = doc.IsModified,
                    ["revitVersion"] = app.Application.VersionNumber ?? "",
                    ["revitBuild"] = app.Application.VersionBuild ?? "",
                },
                ["project"] = project,
                ["activeView"] = ViewSummary(doc, doc.ActiveView),
                ["counts"] = new JObject
                {
                    ["elements"] = count(c => c.WhereElementIsNotElementType()),
                    ["elementTypes"] = count(c => c.WhereElementIsElementType()),
                    ["views"] = count(c => c.OfClass(typeof(View))),
                    ["sheets"] = count(c => c.OfClass(typeof(ViewSheet))),
                    ["schedules"] = count(c => c.OfClass(typeof(ViewSchedule))),
                    ["families"] = count(c => c.OfClass(typeof(Family))),
                    ["levels"] = count(c => c.OfClass(typeof(Level))),
                    ["grids"] = count(c => c.OfClass(typeof(Grid))),
                    ["rooms"] = count(c => c.OfCategory(BuiltInCategory.OST_Rooms).WhereElementIsNotElementType()),
                    ["materials"] = count(c => c.OfClass(typeof(Material))),
                },
                ["phases"] = new JArray(new FilteredElementCollector(doc).OfClass(typeof(Phase)).Cast<Phase>()
                    .OrderBy(p => IdValue(p.Id)).Select(p => new JObject { ["id"] = IdValue(p.Id), ["name"] = p.Name ?? "" })),
            };
            try
            {
                var projectPoint = BasePoint.GetProjectBasePoint(doc);
                if (projectPoint != null)
                    result["projectBasePoint"] = PointJson(projectPoint.Position);
            }
            catch (Exception)
            {
            }
            try
            {
                var surveyPoint = BasePoint.GetSurveyPoint(doc);
                if (surveyPoint != null)
                    result["surveyPoint"] = PointJson(surveyPoint.Position);
            }
            catch (Exception)
            {
            }
            return RevitReadResult.FromJson(result);
        }

        // ---- get_active_context ----

        private RevitReadResult GetActiveContext(UIApplication app)
        {
            var ui = app?.ActiveUIDocument;
            var doc = ui?.Document;
            if (doc == null)
                return RevitReadResult.FromJson(new JObject
                {
                    ["document"] = JValue.CreateNull(),
                    ["message"] = "No document is open in Revit.",
                    ["openDocuments"] = DocumentsJson(app, null),
                });
            var selectedIds = new List<long>();
            try
            {
                foreach (var id in ui.Selection.GetElementIds())
                    selectedIds.Add(IdValue(id));
            }
            catch (Exception)
            {
            }
            var selected = new JArray();
            foreach (var id in selectedIds.Take(200))
            {
                var element = doc.GetElement(MakeId(id));
                if (element != null)
                    selected.Add(ElementBrief(doc, element));
                else
                    selected.Add(new JObject { ["id"] = id });
            }
            var result = new JObject
            {
                ["document"] = new JObject
                {
                    ["title"] = doc.Title ?? "",
                    ["path"] = doc.PathName ?? "",
                    ["isModified"] = doc.IsModified,
                    ["isWorkshared"] = doc.IsWorkshared,
                    ["isFamilyDocument"] = doc.IsFamilyDocument,
                },
                ["activeView"] = ViewSummary(doc, doc.ActiveView),
                ["selection"] = new JObject
                {
                    ["count"] = selectedIds.Count,
                    ["ids"] = new JArray(selectedIds),
                    ["elements"] = selected,
                },
                ["openDocuments"] = DocumentsJson(app, doc),
                ["revitVersion"] = app.Application.VersionNumber ?? "",
            };
            try
            {
                result["user"] = app.Application.Username ?? "";
            }
            catch (Exception)
            {
            }
            try
            {
                if (doc.IsWorkshared)
                {
                    var table = doc.GetWorksetTable();
                    if (table != null)
                    {
                        var activeWorksetId = table.GetActiveWorksetId();
                        var workset = activeWorksetId != null ? table.GetWorkset(activeWorksetId) : null;
                        if (workset != null)
                            result["activeWorkset"] = new JObject { ["id"] = workset.Id.IntegerValue, ["name"] = workset.Name ?? "" };
                    }
                }
            }
            catch (Exception)
            {
            }
            return RevitReadResult.FromJson(result);
        }

        private static JArray DocumentsJson(UIApplication app, Document active)
        {
            var list = new JArray();
            try
            {
                foreach (Document d in app.Application.Documents)
                {
                    var obj = new JObject
                    {
                        ["title"] = d.Title ?? "",
                        ["path"] = d.PathName ?? "",
                        ["isActive"] = active != null && d.Equals(active),
                        ["isModified"] = d.IsModified,
                        ["isFamilyDocument"] = d.IsFamilyDocument,
                        ["isWorkshared"] = d.IsWorkshared,
                    };
                    list.Add(obj);
                }
            }
            catch (Exception)
            {
            }
            return list;
        }

        private RevitReadResult ListDocuments(UIApplication app)
        {
            var active = app?.ActiveUIDocument?.Document;
            return RevitReadResult.FromJson(DocumentsJson(app, active));
        }

        // ---- list_categories ----

        private RevitReadResult ListCategories(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var includeEmpty = Bool(args, "includeEmpty", false);
            var instances = new Dictionary<long, int>();
            var types = new Dictionary<long, int>();
            foreach (Element e in new FilteredElementCollector(doc).WhereElementIsNotElementType())
            {
                var cat = e.Category;
                if (cat == null)
                    continue;
                var id = IdValue(cat.Id);
                int n;
                instances.TryGetValue(id, out n);
                instances[id] = n + 1;
            }
            foreach (Element e in new FilteredElementCollector(doc).WhereElementIsElementType())
            {
                var cat = e.Category;
                if (cat == null)
                    continue;
                var id = IdValue(cat.Id);
                int n;
                types.TryGetValue(id, out n);
                types[id] = n + 1;
            }
            var rows = new List<object[]>();
            var seen = new HashSet<long>();
            var keys = new HashSet<long>(instances.Keys);
            keys.UnionWith(types.Keys);
            foreach (var id in keys)
            {
                seen.Add(id);
                var bic = (BuiltInCategory)id;
                var cat = Category.GetCategory(doc, bic);
                if (cat == null)
                    continue;
                int inst, typ;
                instances.TryGetValue(id, out inst);
                types.TryGetValue(id, out typ);
                rows.Add(new object[] { IdValue(cat.Id), bic.ToString(), cat.Name ?? "", inst, typ });
            }
            if (includeEmpty)
            {
                foreach (Category cat in doc.Settings.Categories)
                {
                    if (cat == null)
                        continue;
                    var id = IdValue(cat.Id);
                    if (id <= 0 || seen.Contains(id))
                        continue;
                    var bic = (BuiltInCategory)id;
                    if (!Enum.IsDefined(typeof(BuiltInCategory), bic))
                        continue;
                    rows.Add(new object[] { id, bic.ToString(), cat.Name ?? "", 0, 0 });
                }
            }
            rows = rows.OrderByDescending(r => (int)r[3]).ThenBy(r => (string)r[2]).ToList();
            return RevitReadResult.FromTable(new RevitTable("Model categories", new[] { "id", "builtInCategory", "name", "instances", "types" }, rows));
        }

        // ---- list_levels ----

        private RevitReadResult ListLevels(UIApplication app)
        {
            var doc = RequireDoc(app);
            var levels = new FilteredElementCollector(doc).OfClass(typeof(Level)).Cast<Level>().OrderBy(l => l.Elevation).ToList();
            var plans = new FilteredElementCollector(doc).OfClass(typeof(ViewPlan)).Cast<ViewPlan>().Where(v => v.GenLevel != null).GroupBy(v => IdValue(v.GenLevel.Id)).ToDictionary(g => g.Key, g => g.ToList());
            var rows = new List<object[]>();
            foreach (var level in levels)
            {
                List<ViewPlan> levelViews;
                plans.TryGetValue(IdValue(level.Id), out levelViews);
                levelViews = levelViews ?? new List<ViewPlan>();
                rows.Add(new object[]
                {
                    IdValue(level.Id), level.Name ?? "", Round(ToMm(level.Elevation)), Round(ToMm(level.ProjectElevation)),
                    levelViews.Count, string.Join(",", levelViews.Select(v => IdValue(v.Id))),
                });
            }
            return RevitReadResult.FromTable(new RevitTable("Levels", new[] { "id", "name", "elevation_mm", "projectElevation_mm", "planViews", "planViewIds" }, rows));
        }

        // ---- list_grids ----

        private RevitReadResult ListGrids(UIApplication app)
        {
            var doc = RequireDoc(app);
            var rows = new List<object[]>();
            foreach (Grid grid in new FilteredElementCollector(doc).OfClass(typeof(Grid)).Cast<Grid>().OrderBy(g => g.Name))
            {
                var curve = grid.Curve;
                if (curve == null)
                    continue;
                var p0 = curve.GetEndPoint(0);
                var p1 = curve.GetEndPoint(1);
                rows.Add(new object[]
                {
                    IdValue(grid.Id), grid.Name ?? "", grid.IsCurved,
                    Round(ToMm(p0.X)), Round(ToMm(p0.Y)), Round(ToMm(p0.Z)),
                    Round(ToMm(p1.X)), Round(ToMm(p1.Y)), Round(ToMm(p1.Z)),
                    Round(ToMm(curve.Length)),
                });
            }
            return RevitReadResult.FromTable(new RevitTable("Grids", new[] { "id", "name", "isCurved", "start_x_mm", "start_y_mm", "start_z_mm", "end_x_mm", "end_y_mm", "end_z_mm", "length_mm" }, rows));
        }

        private static Dictionary<long, string> SheetNumbersByView(Document doc)
        {
            var map = new Dictionary<long, string>();
            foreach (ViewSheet sheet in new FilteredElementCollector(doc).OfClass(typeof(ViewSheet)).Cast<ViewSheet>())
            {
                try
                {
                    foreach (var viewId in sheet.GetAllPlacedViews())
                        map[IdValue(viewId)] = sheet.SheetNumber ?? "";
                }
                catch (Exception)
                {
                }
                try
                {
                    foreach (ScheduleSheetInstance inst in new FilteredElementCollector(doc, sheet.Id).OfClass(typeof(ScheduleSheetInstance)))
                    {
                        if (inst.ScheduleId != null && inst.ScheduleId != ElementId.InvalidElementId)
                            map[IdValue(inst.ScheduleId)] = sheet.SheetNumber ?? "";
                    }
                }
                catch (Exception)
                {
                }
            }
            return map;
        }

        // ---- list_views / list_view_templates ----

        private RevitReadResult ListViews(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var typeFilter = Str(args, "type");
            var nameFilter = Str(args, "name");
            var levelFilter = Str(args, "level");
            var sheets = SheetNumbersByView(doc);
            var activeId = doc.ActiveView != null ? IdValue(doc.ActiveView.Id) : -1;
            var rows = new List<object[]>();
            foreach (View view in new FilteredElementCollector(doc).OfClass(typeof(View)).Cast<View>())
            {
                if (view.IsTemplate)
                    continue;
                if (!string.IsNullOrEmpty(typeFilter) && (view.ViewType.ToString().IndexOf(typeFilter, StringComparison.OrdinalIgnoreCase) < 0))
                    continue;
                if (!string.IsNullOrEmpty(nameFilter) && (view.Name ?? "").IndexOf(nameFilter, StringComparison.OrdinalIgnoreCase) < 0)
                    continue;
                var level = "";
                try
                {
                    if (view.GenLevel != null)
                        level = view.GenLevel.Name ?? "";
                }
                catch (Exception)
                {
                }
                if (!string.IsNullOrEmpty(levelFilter) && level.IndexOf(levelFilter, StringComparison.OrdinalIgnoreCase) < 0)
                    continue;
                var template = "";
                try
                {
                    var tid = view.ViewTemplateId;
                    if (tid != null && tid != ElementId.InvalidElementId)
                    {
                        var t = doc.GetElement(tid) as View;
                        if (t != null)
                            template = t.Name ?? "";
                    }
                }
                catch (Exception)
                {
                }
                var phase = "";
                try
                {
                    var p = view.get_Parameter(BuiltInParameter.VIEW_PHASE);
                    if (p != null)
                        phase = ParameterText(p) ?? "";
                }
                catch (Exception)
                {
                }
                string sheetNumber;
                sheets.TryGetValue(IdValue(view.Id), out sheetNumber);
                rows.Add(new object[]
                {
                    IdValue(view.Id), view.Name ?? "", ViewTypeName(view), level, SafeViewScale(view), template,
                    SafeViewDetailLevel(view), SafeViewDiscipline(view), phase, IdValue(view.Id) == activeId, sheetNumber ?? "",
                });
            }
            rows = rows.OrderBy(r => (string)r[2]).ThenBy(r => (string)r[1]).Cast<object[]>().ToList();
            return RevitReadResult.FromTable(new RevitTable("Views", new[] { "id", "name", "type", "level", "scale", "template", "detailLevel", "discipline", "phase", "isActive", "sheet" }, rows));
        }

        private RevitReadResult ListViewTemplates(UIApplication app)
        {
            var doc = RequireDoc(app);
            var rows = new List<object[]>();
            foreach (View view in new FilteredElementCollector(doc).OfClass(typeof(View)).Cast<View>().Where(v => v.IsTemplate).OrderBy(v => v.Name))
            {
                rows.Add(new object[] { IdValue(view.Id), view.Name ?? "", ViewTypeName(view), SafeViewScale(view), SafeViewDetailLevel(view) });
            }
            return RevitReadResult.FromTable(new RevitTable("View templates", new[] { "id", "name", "type", "scale", "detailLevel" }, rows));
        }

        // ---- sheets ----

        private static JObject SheetContent(Document doc, ViewSheet sheet, bool includeContent)
        {
            var obj = new JObject
            {
                ["id"] = IdValue(sheet.Id),
                ["number"] = sheet.SheetNumber ?? "",
                ["name"] = sheet.Name ?? "",
            };
            Element titleBlock = null;
            try
            {
                titleBlock = new FilteredElementCollector(doc, sheet.Id).OfCategory(BuiltInCategory.OST_TitleBlocks).WhereElementIsNotElementType().FirstElement();
            }
            catch (Exception)
            {
            }
            if (titleBlock != null)
            {
                obj["titleBlock"] = TypeName(doc, titleBlock);
                obj["titleBlockTypeId"] = IdValue(titleBlock.GetTypeId());
            }
            var viewports = new JArray();
            try
            {
                foreach (Viewport vp in new FilteredElementCollector(doc, sheet.Id).OfClass(typeof(Viewport)).Cast<Viewport>())
                {
                    var view = doc.GetElement(vp.ViewId) as View;
                    var item = new JObject
                    {
                        ["viewportId"] = IdValue(vp.Id),
                        ["viewId"] = IdValue(vp.ViewId),
                        ["viewName"] = view?.Name ?? "",
                        ["viewType"] = view != null ? ViewTypeName(view) : "",
                    };
                    try { item["center"] = PointJson(vp.GetBoxCenter()); } catch (Exception) { }
                    try
                    {
                        var outline = vp.GetBoxOutline();
                        if (outline != null)
                            item["outline"] = new JObject { ["min"] = PointJson(outline.MinimumPoint), ["max"] = PointJson(outline.MaximumPoint) };
                    }
                    catch (Exception)
                    {
                    }
                    viewports.Add(item);
                }
            }
            catch (Exception)
            {
            }
            var schedules = new JArray();
            try
            {
                foreach (ScheduleSheetInstance inst in new FilteredElementCollector(doc, sheet.Id).OfClass(typeof(ScheduleSheetInstance)))
                {
                    var schedule = doc.GetElement(inst.ScheduleId) as ViewSchedule;
                    schedules.Add(new JObject
                    {
                        ["instanceId"] = IdValue(inst.Id),
                        ["scheduleId"] = IdValue(inst.ScheduleId),
                        ["name"] = schedule?.Name ?? "",
                        ["point"] = PointJson(inst.Point),
                    });
                }
            }
            catch (Exception)
            {
            }
            var revisions = new JArray();
            try
            {
                foreach (var revId in sheet.GetAllRevisionIds())
                {
                    var rev = doc.GetElement(revId) as Revision;
                    if (rev == null)
                        continue;
                    revisions.Add(new JObject
                    {
                        ["id"] = IdValue(rev.Id),
                        ["number"] = rev.RevisionNumber ?? "",
                        ["description"] = rev.Description ?? "",
                        ["date"] = rev.RevisionDate ?? "",
                    });
                }
            }
            catch (Exception)
            {
            }
            obj["viewportCount"] = viewports.Count;
            obj["scheduleCount"] = schedules.Count;
            obj["revisions"] = revisions;
            if (includeContent)
            {
                obj["viewports"] = viewports;
                obj["schedules"] = schedules;
            }
            return obj;
        }

        private RevitReadResult ListSheets(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var includeContent = Bool(args, "includeContent", false);
            var numberFilter = Str(args, "number");
            var nameFilter = Str(args, "name");
            var sheets = new FilteredElementCollector(doc).OfClass(typeof(ViewSheet)).Cast<ViewSheet>()
                .OrderBy(s => s.SheetNumber ?? "").ThenBy(s => s.Name ?? "").ToList();
            var content = new JArray();
            foreach (var sheet in sheets)
            {
                if (!string.IsNullOrEmpty(numberFilter) && (sheet.SheetNumber ?? "").IndexOf(numberFilter, StringComparison.OrdinalIgnoreCase) < 0)
                    continue;
                if (!string.IsNullOrEmpty(nameFilter) && (sheet.Name ?? "").IndexOf(nameFilter, StringComparison.OrdinalIgnoreCase) < 0)
                    continue;
                content.Add(SheetContent(doc, sheet, includeContent));
            }
            if (includeContent)
                return RevitReadResult.FromJson(new JObject { ["sheets"] = content });
            var rows = new List<object[]>();
            foreach (JObject s in content)
            {
                rows.Add(new object[]
                {
                    (long)s["id"], (string)s["number"], (string)s["name"], (string)s["titleBlock"] ?? "",
                    (int)s["viewportCount"], (int)s["scheduleCount"],
                    string.Join("; ", ((JArray)s["revisions"]).Cast<JObject>().Select(r => ((string)r["number"] + " " + (string)r["description"]).Trim())),
                });
            }
            return RevitReadResult.FromTable(new RevitTable("Sheets", new[] { "id", "number", "name", "titleBlock", "viewports", "schedules", "revisions" }, rows));
        }

        private RevitReadResult GetSheetContent(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var sheetId = OptLong(args, "sheetId");
            if (!sheetId.HasValue)
                throw new ToolFailure("sheetId was not specified.");
            var sheet = doc.GetElement(MakeId(sheetId.Value)) as ViewSheet;
            if (sheet == null)
                throw new ToolFailure("Sheet with id " + sheetId.Value + " was not found.");
            return RevitReadResult.FromJson(SheetContent(doc, sheet, true));
        }

        // ---- revisions ----

        private RevitReadResult ListRevisions(UIApplication app)
        {
            var doc = RequireDoc(app);
            var sheets = new FilteredElementCollector(doc).OfClass(typeof(ViewSheet)).Cast<ViewSheet>().ToList();
            var rows = new List<object[]>();
            var revisions = new FilteredElementCollector(doc).OfClass(typeof(Revision)).Cast<Revision>().OrderBy(r => r.SequenceNumber).ToList();
            foreach (var rev in revisions)
            {
                var sheetNumbers = new List<string>();
                foreach (var sheet in sheets)
                {
                    try
                    {
                        if (sheet.GetAllRevisionIds().Contains(rev.Id))
                            sheetNumbers.Add(sheet.SheetNumber ?? "");
                    }
                    catch (Exception)
                    {
                    }
                }
                rows.Add(new object[]
                {
                    IdValue(rev.Id), rev.RevisionNumber ?? "", rev.RevisionDate ?? "", rev.Description ?? "",
                    rev.IssuedBy ?? "", rev.IssuedTo ?? "", rev.Issued, rev.SequenceNumber, string.Join(", ", sheetNumbers),
                });
            }
            return RevitReadResult.FromTable(new RevitTable("Revisions", new[] { "id", "number", "date", "description", "issuedBy", "issuedTo", "issued", "sequence", "sheets" }, rows));
        }

        // ---- phases ----

        private RevitReadResult ListPhases(UIApplication app)
        {
            var doc = RequireDoc(app);
            var phases = new JArray();
            foreach (var phase in new FilteredElementCollector(doc).OfClass(typeof(Phase)).Cast<Phase>().OrderBy(p => IdValue(p.Id)))
                phases.Add(new JObject { ["id"] = IdValue(phase.Id), ["name"] = phase.Name ?? "" });
            var filters = new JArray();
            try
            {
                foreach (PhaseFilter pf in new FilteredElementCollector(doc).OfClass(typeof(PhaseFilter)).Cast<PhaseFilter>().OrderBy(p => p.Name))
                    filters.Add(new JObject { ["name"] = pf.Name ?? "" });
            }
            catch (Exception)
            {
            }
            var designOptions = new JArray();
            try
            {
                var options = new FilteredElementCollector(doc).OfClass(typeof(DesignOption)).Cast<DesignOption>().ToList();

                foreach (var option in options.OrderBy(o => o.Name))
                    designOptions.Add(new JObject
                    {
                        ["id"] = IdValue(option.Id),
                        ["name"] = option.Name ?? "",


                    });
            }
            catch (Exception)
            {
            }
            return RevitReadResult.FromJson(new JObject { ["phases"] = phases, ["phaseFilters"] = filters, ["designOptions"] = designOptions });
        }

        // ---- project info ----

        private static string UnitName(Units units, bool metricLength)
        {
            return "";
        }

        private RevitReadResult GetProjectInfo(UIApplication app)
        {
            var doc = RequireDoc(app);
            var info = doc.ProjectInformation;
            var project = new JObject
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
#else
                var docUnits = doc.GetUnits();
                units["length"] = docUnits.GetFormatOptions(UnitType.UT_Length).DisplayUnits.ToString();
                units["area"] = docUnits.GetFormatOptions(UnitType.UT_Area).DisplayUnits.ToString();
                units["volume"] = docUnits.GetFormatOptions(UnitType.UT_Volume).DisplayUnits.ToString();
                units["angle"] = docUnits.GetFormatOptions(UnitType.UT_Angle).DisplayUnits.ToString();
#endif
            }
            catch (Exception ex)
            {
                units["note"] = "Failed to read project units: " + ex.Message;
            }
            var result = new JObject { ["project"] = project, ["units"] = units };
            try
            {
                var pp = BasePoint.GetProjectBasePoint(doc);
                if (pp != null)
                    result["projectBasePoint"] = new JObject
                    {
                        ["position"] = PointJson(pp.Position),
                        ["sharedPosition"] = PointJson(pp.SharedPosition),
                        ["isShared"] = pp.IsShared,
                    };
            }
            catch (Exception)
            {
            }
            try
            {
                var sp = BasePoint.GetSurveyPoint(doc);
                if (sp != null)
                    result["surveyPoint"] = new JObject
                    {
                        ["position"] = PointJson(sp.Position),
                        ["sharedPosition"] = PointJson(sp.SharedPosition),
                        ["isShared"] = sp.IsShared,
                    };
            }
            catch (Exception)
            {
            }
            try
            {
                var sites = new JArray();
                foreach (SiteLocation site in new FilteredElementCollector(doc).OfClass(typeof(SiteLocation)).Cast<SiteLocation>())
                {
                    sites.Add(new JObject
                    {
                        ["id"] = IdValue(site.Id),
                        ["name"] = site.Name ?? "",
                        ["latitude"] = site.Latitude,
                        ["longitude"] = site.Longitude,
                        ["timeZone"] = site.TimeZone,
                    });
                }
                result["sites"] = sites;
            }
            catch (Exception)
            {
            }
            return RevitReadResult.FromJson(result);
        }

        // ---- keynotes ----

        private RevitReadResult ListKeynotes(UIApplication app)
        {
            var doc = RequireDoc(app);
            var rows = new List<object[]>();
            try
            {
                var table = KeynoteTable.GetKeynoteTable(doc);
                var entries = table?.GetKeyBasedTreeEntries();
                if (entries != null)
                {
                    var iterator = entries.GetKeyBasedTreeEntriesIterator();
                    while (iterator != null && !iterator.IsDone())
                    {
                        var entry = iterator.Current as KeynoteEntry;
                        if (entry != null)
                            rows.Add(new object[] { entry.Key ?? "", entry.KeynoteText ?? "", entry.ParentKey ?? "" });
                        iterator.MoveNext();
                    }
                }
            }
            catch (Exception ex)
            {
                rows.Add(new object[] { "", "Failed to read the keynote table: " + ex.Message, "" });
            }
            return RevitReadResult.FromTable(new RevitTable("Keynotes", new[] { "key", "description", "parentKey" }, rows));
        }

        // ---- schedules ----

        private RevitReadResult ListSchedules(UIApplication app)
        {
            var doc = RequireDoc(app);
            var sheets = SheetNumbersByView(doc);
            var rows = new List<object[]>();
            foreach (ViewSchedule schedule in new FilteredElementCollector(doc).OfClass(typeof(ViewSchedule)).Cast<ViewSchedule>().OrderBy(s => s.Name))
            {
                if (schedule.IsTitleblockRevisionSchedule)
                    continue;
                var def = schedule.Definition;
                var isNoteBlock = false;
                try { isNoteBlock = def != null && def.FamilyId != null && def.FamilyId != ElementId.InvalidElementId; } catch (Exception) { }
                var type = def != null && def.IsMaterialTakeoff ? "MaterialTakeoff" : def != null && def.IsKeySchedule ? "KeySchedule" : isNoteBlock ? "NoteBlock" : "Schedule";
                var category = "";
                try
                {
                    if (def != null && def.CategoryId != ElementId.InvalidElementId)
                    {
                        var cat = Category.GetCategory(doc, def.CategoryId);
                        category = cat?.Name ?? "";
                    }
                }
                catch (Exception)
                {
                }
                string sheetNumber;
                sheets.TryGetValue(IdValue(schedule.Id), out sheetNumber);
                rows.Add(new object[]
                {
                    IdValue(schedule.Id), schedule.Name ?? "", type, category,
                    def != null ? def.GetFieldCount() : 0, sheetNumber ?? "",
                });
            }
            return RevitReadResult.FromTable(new RevitTable("Schedules", new[] { "id", "name", "type", "category", "fields", "sheet" }, rows));
        }

        private RevitReadResult GetScheduleData(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var schedule = ResolveSchedule(doc, args);
            var offset = Math.Max(0, Int(args, "offset", 0));
            var limit = Math.Max(1, Math.Min(5000, Int(args, "limit", 500)));
            var table = schedule.GetTableData();
            var body = table.GetSectionData(SectionType.Body);
            var rows = new List<object[]>();
            var columns = new List<string>();
            if (body != null)
            {
                var firstRow = body.FirstRowNumber;
                var firstCol = body.FirstColumnNumber;
                var colCount = body.LastColumnNumber - firstCol + 1;
                var rowCount = body.LastRowNumber - firstRow + 1;
                for (var c = 0; c < colCount; c++)
                    columns.Add("col" + (c + 1));
                var start = Math.Min(rowCount, offset);
                var end = Math.Min(rowCount, start + limit);
                for (var r = start; r < end; r++)
                {
                    var row = new object[colCount];
                    for (var c = 0; c < colCount; c++)
                    {
                        var absRow = firstRow + r;
                        var absCol = firstCol + c;
                        string text = null;
                        try { text = body.GetCellText(absRow, absCol); } catch (Exception) { }
                        if (string.IsNullOrEmpty(text))
                        {
                            try { text = schedule.GetCellText(SectionType.Body, absRow, absCol); } catch (Exception) { }
                        }
                        if (string.IsNullOrEmpty(text) && r != absRow)
                        {
                            try { text = schedule.GetCellText(SectionType.Body, r, absCol); } catch (Exception) { }
                        }
                        if (string.IsNullOrEmpty(text) && c != absCol)
                        {
                            try { text = body.GetCellText(absRow, c); } catch (Exception) { }
                        }
                        row[c] = text ?? "";
                    }
                    rows.Add(row);
                }
            }
            var extra = new JObject
            {
                ["scheduleId"] = IdValue(schedule.Id),
                ["scheduleName"] = schedule.Name ?? "",
                ["offset"] = offset,
                ["truncated"] = body != null && offset + rows.Count < (body.LastRowNumber - body.FirstRowNumber + 1),
            };
            return RevitReadResult.FromTable(new RevitTable("Schedule data '" + schedule.Name + "'", columns.ToArray(), rows, previewRows: 25), extra);
        }

        private static string FilterTypeText(ScheduleFilter filter)
        {
            if (filter == null)
                return "";
            var text = filter.FilterType.ToString();
            try
            {
                if (filter.IsStringValue) text += " = \"" + filter.GetStringValue() + "\"";
                else if (filter.IsIntegerValue) text += " = " + filter.GetIntegerValue().ToString(CultureInfo.InvariantCulture);
                else if (filter.IsDoubleValue) text += " = " + filter.GetDoubleValue().ToString("R", CultureInfo.InvariantCulture);
                else if (filter.IsElementIdValue) text += " = " + IdValue(filter.GetElementIdValue()).ToString(CultureInfo.InvariantCulture);
            }
            catch (Exception)
            {
            }
            return text;
        }

        private RevitReadResult GetScheduleDefinition(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var schedule = ResolveSchedule(doc, args);
            var def = schedule.Definition;
            var fields = new JArray();
            for (var i = 0; i < def.GetFieldCount(); i++)
            {
                var field = def.GetField(i);
                if (field == null)
                    continue;
                var item = new JObject
                {
                    ["fieldId"] = field.FieldId.IntegerValue,
                    ["name"] = field.GetName() ?? "",
                    ["heading"] = field.ColumnHeading ?? "",
                    ["hidden"] = field.IsHidden,
                    ["fieldType"] = field.FieldType.ToString(),
                };
                try { item["parameterId"] = IdValue(field.ParameterId); } catch (Exception) { }
                fields.Add(item);
            }
            var filters = new JArray();
            for (var i = 0; i < def.GetFilterCount(); i++)
            {
                var filter = def.GetFilter(i);
                if (filter == null)
                    continue;
                filters.Add(new JObject { ["fieldId"] = filter.FieldId.IntegerValue, ["type"] = FilterTypeText(filter) });
            }
            var sorts = new JArray();
            for (var i = 0; i < def.GetSortGroupFieldCount(); i++)
            {
                var sort = def.GetSortGroupField(i);
                if (sort == null)
                    continue;
                sorts.Add(new JObject
                {
                    ["fieldId"] = sort.FieldId.IntegerValue,
                    ["order"] = sort.SortOrder.ToString(),
                    ["header"] = sort.ShowHeader,
                    ["footer"] = sort.ShowFooter,
                });
            }
            var category = "";
            try
            {
                if (def.CategoryId != ElementId.InvalidElementId)
                    category = Category.GetCategory(doc, def.CategoryId)?.Name ?? "";
            }
            catch (Exception)
            {
            }
            return RevitReadResult.FromJson(new JObject
            {
                ["id"] = IdValue(schedule.Id),
                ["name"] = schedule.Name ?? "",
                ["category"] = category,
                ["isItemized"] = def.IsItemized,
                ["isMaterialTakeoff"] = def.IsMaterialTakeoff,
                ["isKeySchedule"] = def.IsKeySchedule,
                ["includeLinkedFiles"] = def.IncludeLinkedFiles,
                ["showGrandTotal"] = def.ShowGrandTotal,
                ["showGrandTotalCount"] = def.ShowGrandTotalCount,
                ["fields"] = fields,
                ["filters"] = filters,
                ["sortGroup"] = sorts,
            });
        }

        // ---- materials ----

        private RevitReadResult ListMaterials(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var filter = Str(args, "filter");
            var rows = new List<object[]>();
            foreach (Material m in new FilteredElementCollector(doc).OfClass(typeof(Material)).Cast<Material>().OrderBy(m => m.Name))
            {
                if (!string.IsNullOrEmpty(filter) && (m.Name ?? "").IndexOf(filter, StringComparison.OrdinalIgnoreCase) < 0)
                    continue;
                var color = m.Color;
                var hex = color != null && color.IsValid ? HexColor(color.Red, color.Green, color.Blue) : "";
                var description = "";
                try
                {
                    var p = m.get_Parameter(BuiltInParameter.ALL_MODEL_DESCRIPTION);
                    if (p != null)
                        description = ParameterText(p) ?? "";
                }
                catch (Exception)
                {
                }
                rows.Add(new object[]
                {
                    IdValue(m.Id), m.Name ?? "", m.MaterialClass ?? "", hex,
                    m.Transparency, description,
                });
            }
            return RevitReadResult.FromTable(new RevitTable("Materials", new[] { "id", "name", "class", "color", "transparency", "description" }, rows));
        }

        // ---- rooms / areas / spaces ----

        private RevitReadResult ListRooms(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var kind = (Str(args, "kind", "room") ?? "room").ToLowerInvariant();
            var levelFilter = Str(args, "level");
            var includeUnplaced = Bool(args, "includeUnplaced", false);
            var rows = new List<object[]>();
            // Room/Area/Space cannot be passed to OfClass directly (throws "not in Revit's native object model"):
            // use the common native SpatialElement base and filter by type via LINQ.
            var spatialElements = new FilteredElementCollector(doc).OfClass(typeof(SpatialElement)).Cast<SpatialElement>().ToList();
            if (kind == "area")
            {
                foreach (Area area in spatialElements.OfType<Area>())
                {
                    var placed = area.Area > 0 && area.Level != null;
                    if (!includeUnplaced && !placed)
                        continue;
                    if (!string.IsNullOrEmpty(levelFilter) && (area.Level == null || (area.Level.Name ?? "").IndexOf(levelFilter, StringComparison.OrdinalIgnoreCase) < 0))
                        continue;
                    rows.Add(new object[]
                    {
                        IdValue(area.Id), area.Number ?? "", area.Name ?? "", area.Level?.Name ?? "",
                        Round(area.Area * 0.09290304, 3), "", Round(ToMm(area.Perimeter)), placed,
                    });
                }
            }
            else if (kind == "space")
            {
                foreach (Space space in spatialElements.OfType<Space>())
                {
                    var placed = space.Area > 0 && space.Level != null;
                    if (!includeUnplaced && !placed)
                        continue;
                    if (!string.IsNullOrEmpty(levelFilter) && (space.Level == null || (space.Level.Name ?? "").IndexOf(levelFilter, StringComparison.OrdinalIgnoreCase) < 0))
                        continue;
                    rows.Add(new object[]
                    {
                        IdValue(space.Id), space.Number ?? "", space.Name ?? "", space.Level?.Name ?? "",
                        Round(space.Area * 0.09290304, 3), Round(space.Volume * 0.028316846592, 3), Round(ToMm(space.Perimeter)), placed,
                    });
                }
            }
            else if (kind == "room")
            {
                foreach (Room room in spatialElements.OfType<Room>())
                {
                    var placed = room.Area > 0 && room.Level != null;
                    if (!includeUnplaced && !placed)
                        continue;
                    if (!string.IsNullOrEmpty(levelFilter) && (room.Level == null || (room.Level.Name ?? "").IndexOf(levelFilter, StringComparison.OrdinalIgnoreCase) < 0))
                        continue;
                    rows.Add(new object[]
                    {
                        IdValue(room.Id), room.Number ?? "", room.Name ?? "", room.Level?.Name ?? "",
                        Round(room.Area * 0.09290304, 3), Round(room.Volume * 0.028316846592, 3), Round(ToMm(room.Perimeter)), placed,
                    });
                }
            }
            else
            {
                throw new ToolFailure("kind must be room, area, or space.");
            }
            return RevitReadResult.FromTable(new RevitTable("Rooms (" + kind + ")", new[] { "id", "number", "name", "level", "area_m2", "volume_m3", "perimeter_mm", "placed" }, rows));
        }

        private RevitReadResult GetRoomBoundaries(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var roomId = OptLong(args, "roomId");
            if (!roomId.HasValue)
                throw new ToolFailure("roomId was not specified.");
            var element = GetElement(doc, roomId.Value);
            SpatialElement spatial = element as Room ?? (SpatialElement)(element as Area) ?? (element as Space);
            if (spatial == null)
                throw new ToolFailure("Element " + roomId.Value + " is not a room, area, or space.");
            var options = new SpatialElementBoundaryOptions();
            var loops = new JArray();
            foreach (var loop in spatial.GetBoundarySegments(options) ?? new List<IList<BoundarySegment>>())
            {
                var segments = new JArray();
                foreach (var segment in loop)
                {
                    var curve = segment.GetCurve();
                    segments.Add(new JObject
                    {
                        ["elementId"] = segment.ElementId != null ? IdValue(segment.ElementId) : -1,
                        ["start"] = PointJson(curve.GetEndPoint(0)),
                        ["end"] = PointJson(curve.GetEndPoint(1)),
                        ["length_mm"] = Round(ToMm(curve.Length)),
                    });
                }
                loops.Add(segments);
            }
            return RevitReadResult.FromJson(new JObject
            {
                ["id"] = IdValue(spatial.Id),
                ["number"] = spatial.Number ?? "",
                ["name"] = spatial.Name ?? "",
                ["loops"] = loops,
            });
        }

        // ---- warnings ----

        private RevitReadResult ListWarnings(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var filter = Str(args, "filter");
            var includeElements = Bool(args, "includeElements", false);
            var grouped = Bool(args, "grouped", !includeElements);
            var limit = Math.Max(1, Math.Min(2000, Int(args, "limit", 200)));
            var rows = new List<object[]>();
            var warnings = new List<FailureMessage>();
            try
            {
                warnings = doc.GetWarnings().ToList();
            }
            catch (Exception)
            {
            }
            if (grouped && !includeElements)
            {
                foreach (var group in warnings
                    .Where(w => string.IsNullOrEmpty(filter) || (w.GetDescriptionText() ?? "").IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0)
                    .GroupBy(w => w.GetDescriptionText() ?? "")
                    .OrderByDescending(g => g.Count())
                    .Take(limit))
                {
                    rows.Add(new object[] { group.Key, group.Count(), "" });
                }
                return RevitReadResult.FromTable(new RevitTable("Model warnings", new[] { "warning", "count", "elements" }, rows));
            }
            var count = 0;
            foreach (var warning in warnings)
            {
                var text = warning.GetDescriptionText() ?? "";
                if (!string.IsNullOrEmpty(filter) && text.IndexOf(filter, StringComparison.OrdinalIgnoreCase) < 0)
                    continue;
                if (count++ >= limit)
                    break;
                var ids = new List<long>();
                try
                {
                    foreach (var id in warning.GetFailingElements())
                        ids.Add(IdValue(id));
                }
                catch (Exception)
                {
                }
                rows.Add(new object[] { IdValue(warning.GetFailureDefinitionId() != null ? ElementId.InvalidElementId : ElementId.InvalidElementId), text, string.Join(",", ids) });
            }
            return RevitReadResult.FromTable(new RevitTable("Model warnings", new[] { "id", "warning", "elementIds" }, rows));
        }

        // ---- worksets ----

        private RevitReadResult ListWorksets(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            if (!doc.IsWorkshared)
                return RevitReadResult.FromJson(new JObject { ["isWorkshared"] = false, ["worksets"] = new JArray(), ["message"] = "The model is not workshared: there are no worksets." });
            var includeOwnership = Bool(args, "includeOwnership", false);
            var table = doc.GetWorksetTable();
            var worksets = new JArray();
            try
            {
                var filter = new WorksetKindFilter(WorksetKind.UserWorkset);
                foreach (Workset workset in new FilteredWorksetCollector(doc).WherePasses(filter))
                {
                    JObject item = new JObject
                    {
                        ["id"] = workset.Id.IntegerValue,
                        ["name"] = workset.Name ?? "",
                        ["isOpen"] = workset.IsOpen,
                        ["isEditable"] = workset.IsEditable,
                        ["owner"] = workset.Owner ?? "",
                    };
                    worksets.Add(item);
                }
            }
            catch (Exception ex)
            {
                return RevitReadResult.FromJson(new JObject { ["isWorkshared"] = true, ["message"] = "Failed to read worksets: " + ex.Message });
            }
            var result = new JObject { ["isWorkshared"] = true, ["worksets"] = worksets };
            if (includeOwnership)
            {
                var owned = new JArray();
                try
                {
                    foreach (Element e in new FilteredElementCollector(doc).WhereElementIsNotElementType())
                    {
                        if (owned.Count >= 100)
                            break;
                        try
                        {
                            var status = WorksharingUtils.GetCheckoutStatus(doc, e.Id);
                            if (status == CheckoutStatus.OwnedByCurrentUser || status == CheckoutStatus.OwnedByOtherUser)
                                owned.Add(new JObject { ["elementId"] = IdValue(e.Id), ["status"] = status.ToString(), ["owner"] = WorksharingUtils.GetWorksharingTooltipInfo(doc, e.Id).Owner ?? "" });
                        }
                        catch (Exception)
                        {
                        }
                    }
                }
                catch (Exception)
                {
                }
                result["ownership"] = owned;
            }
            return RevitReadResult.FromJson(result);
        }

        // ---- links ----

        private RevitReadResult ListLinks(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var kindFilter = Str(args, "kind");
            var rows = new List<object[]>();
            foreach (Element e in new FilteredElementCollector(doc).WhereElementIsNotElementType())
            {
                string kind = null, name = "", path = "";
                bool? loaded = null;
                bool pinned = false;
                try { pinned = e.Document != null && e.Pinned; } catch (Exception) { }
                try
                {
                    if (e is RevitLinkInstance rli)
                    {
                        kind = "RevitLink";
                        name = rli.Name ?? "";
                        var type = doc.GetElement(rli.GetTypeId()) as RevitLinkType;
                        if (type != null)
                        {
                            name = type.Name ?? name;
                            path = type.GetExternalFileReference()?.GetAbsolutePath()?.ToString() ?? "";
                            loaded = type.GetLinkedFileStatus() == LinkedFileStatus.Loaded;
                        }
                        else
                            loaded = null;
                    }
                    else if (e is ImportInstance ii)
                    {
                        kind = ii.IsLinked ? "CADLink" : "CADImport";
                        name = ii.Name ?? "";
                    }
                    else if (e is CADLinkType clt)
                    {
                        kind = "CADLink";
                        name = clt.Name ?? "";
                        path = clt.GetExternalFileReference()?.GetAbsolutePath()?.ToString() ?? "";
                    }
                    else if (e is ImageInstance image)
                    {
                        kind = "Image";
                        name = image.Name ?? "";
                    }
                }
                catch (Exception)
                {
                    continue;
                }
                if (kind == null)
                    continue;
                if (!string.IsNullOrEmpty(kindFilter) && kind.IndexOf(kindFilter, StringComparison.OrdinalIgnoreCase) < 0)
                    continue;
                rows.Add(new object[] { IdValue(e.Id), kind, name, path, loaded.HasValue ? (object)loaded.Value : "", pinned });
            }
            return RevitReadResult.FromTable(new RevitTable("Links and imports", new[] { "id", "kind", "name", "path", "loaded", "pinned" }, rows));
        }

        private RevitReadResult SharedCoordinates(UIApplication app)
        {
            var doc = RequireDoc(app);
            var result = new JObject();
            try
            {
                var pp = BasePoint.GetProjectBasePoint(doc);
                if (pp != null)
                    result["projectBasePoint"] = new JObject { ["position"] = PointJson(pp.Position), ["sharedPosition"] = PointJson(pp.SharedPosition), ["isShared"] = pp.IsShared };
            }
            catch (Exception)
            {
            }
            try
            {
                var sp = BasePoint.GetSurveyPoint(doc);
                if (sp != null)
                    result["surveyPoint"] = new JObject { ["position"] = PointJson(sp.Position), ["sharedPosition"] = PointJson(sp.SharedPosition), ["isShared"] = sp.IsShared };
            }
            catch (Exception)
            {
            }
            var links = new JArray();
            try
            {
                foreach (RevitLinkInstance link in new FilteredElementCollector(doc).OfClass(typeof(RevitLinkInstance)).Cast<RevitLinkInstance>())
                {
                    var tr = link.GetTransform();
                    var origin = tr?.Origin ?? XYZ.Zero;
                    links.Add(new JObject
                    {
                        ["id"] = IdValue(link.Id),
                        ["name"] = link.Name ?? "",
                        ["origin"] = PointJson(origin),
                        ["rotation"] = 0,
                        ["transform"] = new JArray { tr.BasisX.X, tr.BasisX.Y, tr.BasisX.Z, tr.BasisY.X, tr.BasisY.Y, tr.BasisY.Z, tr.BasisZ.X, tr.BasisZ.Y, tr.BasisZ.Z },
                    });
                }
            }
            catch (Exception)
            {
            }
            result["links"] = links;
            return RevitReadResult.FromJson(result);
        }

        // ---- view filters list ----

        private RevitReadResult ListViewFilters(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var viewId = OptLong(args, "viewId");
            View view = null;
            if (viewId.HasValue)
            {
                view = doc.GetElement(MakeId(viewId.Value)) as View;
                if (view == null)
                    throw new ToolFailure("View with id " + viewId.Value + " was not found.");
            }
            var rows = new List<object[]>();
            foreach (ParameterFilterElement filter in new FilteredElementCollector(doc).OfClass(typeof(ParameterFilterElement)).Cast<ParameterFilterElement>().OrderBy(f => f.Name))
            {
                var applied = false;
                if (view != null)
                {
                    try { applied = view.GetFilters().Contains(filter.Id); } catch (Exception) { }
                }
                var categories = "";
                try
                {
                    categories = string.Join(", ", filter.GetCategories().Select(id => doc.GetElement(id)?.Name ?? id.ToString()));
                }
                catch (Exception)
                {
                }
                rows.Add(new object[] { IdValue(filter.Id), filter.Name ?? "", categories, applied });
            }
            return RevitReadResult.FromTable(new RevitTable("View filters", new[] { "id", "name", "categories", "appliedToView" }, rows));
        }
    }
}

