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
        private static ViewFamilyType FindViewFamilyType(Document doc, ViewFamily family)
        {
            return new FilteredElementCollector(doc).OfClass(typeof(ViewFamilyType)).Cast<ViewFamilyType>()
                .FirstOrDefault(v => v.ViewFamily == family);
        }

        private static View ResolveTemplate(Document doc, JObject args, string idField, string nameField)
        {
            var id = OptLong(args, idField);
            if (id.HasValue)
            {
                var byId = doc.GetElement(MakeId(id.Value)) as View;
                if (byId == null || !byId.IsTemplate)
                    throw new ToolFailure("Шаблон вида с id " + id.Value + " не найден.");
                return byId;
            }
            var name = Str(args, nameField);
            if (string.IsNullOrWhiteSpace(name))
                return null;
            var templates = new FilteredElementCollector(doc).OfClass(typeof(View)).Cast<View>().Where(v => v.IsTemplate).ToList();
            var exact = templates.FirstOrDefault(v => string.Equals(v.Name, name, StringComparison.OrdinalIgnoreCase));
            if (exact != null)
                return exact;
            var partial = templates.Where(v => (v.Name ?? "").IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0).ToList();
            if (partial.Count == 1)
                return partial[0];
            throw new ToolFailure("Шаблон вида «" + name + "» " + (partial.Count == 0 ? "не найден." : "неоднозначен: " + string.Join(", ", partial.Take(8).Select(v => v.Name))));
        }

        private static ViewDetailLevel ParseDetailLevel(string text)
        {
            switch ((text ?? "").Trim().ToLowerInvariant())
            {
                case "fine": return ViewDetailLevel.Fine;
                case "medium": return ViewDetailLevel.Medium;
                default: return ViewDetailLevel.Coarse;
            }
        }

        private static ViewDiscipline ParseDiscipline(string text)
        {
            ViewDiscipline value;
            if (!Enum.TryParse(text, true, out value))
                throw new ToolFailure("discipline должен быть Architectural, Structural, Mechanical, Electrical, Plumbing или Coordination.");
            return value;
        }

        // ---- create_view ----

        private RevitWritePlan PrepareCreateView(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var items = Objects(args, "views").ToList();
            if (items.Count == 0) throw new ToolFailure("Не заданы виды (views).");
            var payloadItems = new JArray();
            var lines = new List<string>();
            foreach (var item in items)
            {
                var kind = RequiredStr(item, "kind");
                var name = Str(item, "name");
                var entry = new JObject { ["kind"] = kind, ["name"] = name ?? "" };
                var scale = OptInt(item, "scale");
                if (scale.HasValue)
                {
                    if (scale.Value < 1) throw new ToolFailure("scale должен быть положительным числом (1:N).");
                    entry["scale"] = scale.Value;
                }
                var detail = Str(item, "detailLevel");
                if (!string.IsNullOrWhiteSpace(detail))
                {
                    ParseDetailLevel(detail);
                    entry["detailLevel"] = detail;
                }
                var template = ResolveTemplate(doc, item, "templateId", "templateName");
                if (template != null)
                    entry["templateId"] = IdValue(template.Id);
                string line;
                if (string.Equals(kind, "FloorPlan", StringComparison.OrdinalIgnoreCase) || string.Equals(kind, "CeilingPlan", StringComparison.OrdinalIgnoreCase))
                {
                    var level = string.IsNullOrWhiteSpace(Str(item, "level")) ? DefaultLevel(doc) : ResolveLevel(doc, Str(item, "level"));
                    entry["levelId"] = IdValue(level.Id);
                    line = kind + " на уровне «" + level.Name + "»" + (string.IsNullOrEmpty(name) ? "" : " с именем «" + name + "»");
                }
                else if (string.Equals(kind, "ThreeD", StringComparison.OrdinalIgnoreCase))
                    line = "3D-вид (изометрия)" + (string.IsNullOrEmpty(name) ? "" : " «" + name + "»");
                else if (string.Equals(kind, "DraftingView", StringComparison.OrdinalIgnoreCase))
                    line = "Чертежный вид" + (string.IsNullOrEmpty(name) ? "" : " «" + name + "»");
                else if (string.Equals(kind, "Section", StringComparison.OrdinalIgnoreCase))
                {
                    if (item["bboxMin"] == null || item["bboxMax"] == null)
                        throw new ToolFailure("Для Section нужны bboxMin и bboxMax (мм) — объём области разреза.");
                    var min = ToXyz(item["bboxMin"]);
                    var max = ToXyz(item["bboxMax"]);
                    var direction = (Str(item, "direction", "south") ?? "south").ToLowerInvariant();
                    if (direction != "north" && direction != "south" && direction != "east" && direction != "west")
                        throw new ToolFailure("direction должен быть north, south, east или west.");
                    entry["bboxMin"] = item["bboxMin"].DeepClone();
                    entry["bboxMax"] = item["bboxMax"].DeepClone();
                    entry["direction"] = direction;
                    line = "Разрез " + direction + ": " + PointJson(min).ToString(Newtonsoft.Json.Formatting.None) + " — " + PointJson(max).ToString(Newtonsoft.Json.Formatting.None) + " мм";
                }
                else if (string.Equals(kind, "Elevation", StringComparison.OrdinalIgnoreCase))
                {
                    if (item["point"] == null) throw new ToolFailure("Для Elevation нужна точка point (мм) на плане.");
                    ToXyz(item["point"]);
                    var direction = (Str(item, "direction", "north") ?? "north").ToLowerInvariant();
                    if (direction != "north" && direction != "south" && direction != "east" && direction != "west")
                        throw new ToolFailure("direction должен быть north, south, east или west.");
                    entry["point"] = item["point"].DeepClone();
                    entry["direction"] = direction;
                    line = "Фасад " + direction + " в точке " + item["point"].ToString(Newtonsoft.Json.Formatting.None);
                }
                else
                    throw new ToolFailure("kind должен быть FloorPlan, CeilingPlan, Section, Elevation, ThreeD или DraftingView.");
                lines.Add(line);
                payloadItems.Add(entry);
            }
            return Plan("Создать виды: " + payloadItems.Count, lines.Take(20), new JObject { ["views"] = payloadItems });
        }

        private JObject ApplyCreateView(UIApplication app, JObject payload)
        {
            var doc = RequireDoc(app);
            var items = (payload["views"] as JArray) ?? new JArray();
            var created = new JArray();
            var problems = new JArray();
            List<string> warnings;
            InTransaction(doc, "RevitIntelligentChat: создание видов", () =>
            {
                foreach (JObject item in items)
                {
                    try
                    {
                        var kind = ((string)item["kind"] ?? "").ToLowerInvariant();
                        View view = null;
                        if (kind == "floorplan")
                        {
                            var vft = FindViewFamilyType(doc, ViewFamily.FloorPlan);
                            var level = doc.GetElement(MakeId((long)item["levelId"])) as Level;
                            if (vft == null || level == null) throw new ToolFailure("Нет типа вида «План этажа» или уровня.");
                            view = ViewPlan.Create(doc, vft.Id, level.Id);
                        }
                        else if (kind == "ceilingplan")
                        {
                            var vft = FindViewFamilyType(doc, ViewFamily.CeilingPlan);
                            var level = doc.GetElement(MakeId((long)item["levelId"])) as Level;
                            if (vft == null || level == null) throw new ToolFailure("Нет типа вида «План потолка» или уровня.");
                            view = ViewPlan.Create(doc, vft.Id, level.Id);
                        }
                        else if (kind == "threed")
                        {
                            var vft = FindViewFamilyType(doc, ViewFamily.ThreeDimensional);
                            if (vft == null) throw new ToolFailure("В проекте нет типа 3D-вида.");
                            view = View3D.CreateIsometric(doc, vft.Id);
                        }
                        else if (kind == "draftingview")
                        {
                            var vft = FindViewFamilyType(doc, ViewFamily.Drafting);
                            if (vft == null) throw new ToolFailure("В проекте нет типа чертёжного вида.");
                            view = ViewDrafting.Create(doc, vft.Id);
                        }
                        else if (kind == "section")
                        {
                            var vft = FindViewFamilyType(doc, ViewFamily.Section);
                            if (vft == null) throw new ToolFailure("В проекте нет типа разреза.");
                            var min = ToXyz(item["bboxMin"]);
                            var max = ToXyz(item["bboxMax"]);
                            var center = (min + max) / 2.0;
                            var width = Math.Abs(max.X - min.X);
                            var height = Math.Abs(max.Z - min.Z);
                            var depth = Math.Max(Math.Abs(max.Y - min.Y), 1.0);
                            var direction = (string)item["direction"] ?? "south";
                            XYZ right, up, viewDir;
                            switch (direction)
                            {
                                case "south": right = -XYZ.BasisX; up = XYZ.BasisZ; viewDir = XYZ.BasisY; break;
                                case "east": right = XYZ.BasisY; up = XYZ.BasisZ; viewDir = -XYZ.BasisX; break;
                                case "west": right = -XYZ.BasisY; up = XYZ.BasisZ; viewDir = XYZ.BasisX; break;
                                default: right = XYZ.BasisX; up = XYZ.BasisZ; viewDir = -XYZ.BasisY; break;
                            }
                            var transform = Transform.Identity;
                            transform.Origin = center - viewDir * (depth / 2.0);
                            transform.BasisX = right;
                            transform.BasisY = up;
                            transform.BasisZ = viewDir;
                            var bb = new BoundingBoxXYZ
                            {
                                Min = new XYZ(-width / 2.0, -height / 2.0, 0),
                                Max = new XYZ(width / 2.0, height / 2.0, depth),
                                Transform = transform,
                            };
                            view = ViewSection.CreateSection(doc, vft.Id, bb);
                        }
                        else if (kind == "elevation")
                        {
                            var vft = FindViewFamilyType(doc, ViewFamily.Elevation);
                            if (vft == null) throw new ToolFailure("В проекте нет типа фасада.");
                            var ownerPlan = doc.ActiveView as ViewPlan;
                            if (ownerPlan == null || ownerPlan.IsTemplate)
                                ownerPlan = new FilteredElementCollector(doc).OfClass(typeof(ViewPlan)).Cast<ViewPlan>().FirstOrDefault(v => !v.IsTemplate && v.ViewType == ViewType.FloorPlan);
                            if (ownerPlan == null) throw new ToolFailure("Для создания фасада нужен план этажа в проекте.");
                            var origin = ToXyz(item["point"]);
                            if (!(item["point"] is JObject po && po["z"] != null))
                                origin = new XYZ(origin.X, origin.Y, ownerPlan.GenLevel != null ? ownerPlan.GenLevel.Elevation : 0);
                            var scale = item["scale"] != null ? (int)item["scale"] : 100;
                            var marker = ElevationMarker.CreateElevationMarker(doc, vft.Id, origin, scale);
                            if (marker == null) throw new ToolFailure("Revit не создал марку фасада.");
                            var dir = (string)item["direction"] ?? "north";
                            var index = dir == "east" ? 1 : dir == "south" ? 2 : dir == "west" ? 3 : 0;
                            view = marker.CreateElevation(doc, ownerPlan.Id, index);
                        }
                        if (view == null)
                        {
                            problems.Add(new JObject { ["kind"] = item["kind"], ["reason"] = "Revit не создал вид" });
                            continue;
                        }
                        var name = (string)item["name"];
                        if (!string.IsNullOrWhiteSpace(name))
                        {
                            try { view.Name = name; } catch (Exception ex) { problems.Add(new JObject { ["name"] = name, ["reason"] = "не удалось задать имя: " + ex.Message }); }
                        }
                        if (item["scale"] != null)
                        {
                            try { view.Scale = (int)item["scale"]; } catch (Exception) { }
                        }
                        if (item["detailLevel"] != null)
                        {
                            try { view.DetailLevel = ParseDetailLevel((string)item["detailLevel"]); } catch (Exception) { }
                        }
                        if (item["templateId"] != null)
                        {
                            try { view.ViewTemplateId = MakeId((long)item["templateId"]); } catch (Exception) { }
                        }
                        created.Add(new JObject { ["id"] = IdValue(view.Id), ["name"] = view.Name ?? "", ["type"] = ViewTypeName(view) });
                    }
                    catch (Exception ex)
                    {
                        problems.Add(new JObject { ["kind"] = item["kind"], ["reason"] = ex.Message });
                    }
                }
                return 0;
            }, out warnings);
            var result = new JObject { ["applied"] = created.Count > 0, ["created"] = created };
            if (problems.Count > 0) result["problems"] = new JArray(problems.Take(50));
            AddWarnings(result, warnings);
            return result;
        }

        // ---- duplicate_view ----

        private RevitWritePlan PrepareDuplicateView(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var ids = RequiredIds(args, "viewIds");
            var views = ids.Select(id => doc.GetElement(MakeId(id)) as View).Where(v => v != null).ToList();
            if (views.Count == 0) throw new ToolFailure("Указанные виды не найдены.");
            var option = (Str(args, "option", "withDetailing") ?? "withDetailing").ToLowerInvariant();
            if (option != "duplicate" && option != "dependent" && option != "withdetailing")
                throw new ToolFailure("option должен быть duplicate, dependent или withDetailing.");
            var name = Str(args, "name");
            if (!string.IsNullOrWhiteSpace(name) && views.Count != 1)
                throw new ToolFailure("name можно задать только для одного вида; для нескольких используй prefix/suffix.");
            var prefix = Str(args, "prefix", "");
            var suffix = Str(args, "suffix", "");
            var lines = new List<string>
            {
                "Дублировать видов: " + views.Count + ", способ: " + option,
            };
            lines.AddRange(views.Take(5).Select(v => "«" + v.Name + "» (" + ViewTypeName(v) + ") → " + (!string.IsNullOrWhiteSpace(name) ? "«" + name + "»" : "«" + prefix + v.Name + suffix + "»")));
            if (views.Count > 5) lines.Add("…и ещё " + (views.Count - 5));
            return Plan("Дублировать виды: " + views.Count, lines, new JObject
            {
                ["viewIds"] = ToJArray(views.Select(v => IdValue(v.Id))),
                ["option"] = option,
                ["name"] = name ?? "",
                ["prefix"] = prefix ?? "",
                ["suffix"] = suffix ?? "",
            });
        }

        private JObject ApplyDuplicateView(UIApplication app, JObject payload)
        {
            var doc = RequireDoc(app);
            var optionText = (string)payload["option"];
            var option = optionText == "duplicate" ? ViewDuplicateOption.Duplicate : optionText == "dependent" ? ViewDuplicateOption.AsDependent : ViewDuplicateOption.WithDetailing;
            var name = (string)payload["name"];
            var prefix = (string)payload["prefix"] ?? "";
            var suffix = (string)payload["suffix"] ?? "";
            var created = new JArray();
            var problems = new JArray();
            List<string> warnings;
            InTransaction(doc, "RevitIntelligentChat: дублирование видов", () =>
            {
                foreach (var id in Ids(payload, "viewIds"))
                {
                    var view = doc.GetElement(MakeId(id)) as View;
                    if (view == null)
                    {
                        problems.Add(new JObject { ["viewId"] = id, ["reason"] = "вид не найден" });
                        continue;
                    }
                    try
                    {
                        var newId = view.Duplicate(option);
                        var newView = doc.GetElement(newId) as View;
                        if (newView == null)
                        {
                            problems.Add(new JObject { ["viewId"] = id, ["reason"] = "Revit не создал вид" });
                            continue;
                        }
                        var targetName = !string.IsNullOrWhiteSpace(name) ? name : prefix + (view.Name ?? "") + suffix;
                        if (!string.IsNullOrWhiteSpace(targetName))
                        {
                            try { newView.Name = targetName; } catch (Exception) { }
                        }
                        created.Add(new JObject { ["sourceViewId"] = id, ["id"] = IdValue(newView.Id), ["name"] = newView.Name ?? "" });
                    }
                    catch (Exception ex)
                    {
                        problems.Add(new JObject { ["viewId"] = id, ["reason"] = ex.Message });
                    }
                }
                return 0;
            }, out warnings);
            var result = new JObject { ["applied"] = created.Count > 0, ["created"] = created };
            if (problems.Count > 0) result["problems"] = new JArray(problems.Take(50));
            AddWarnings(result, warnings);
            return result;
        }

        // ---- apply_view_template / create_view_template ----

        private RevitWritePlan PrepareApplyViewTemplate(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var ids = RequiredIds(args, "viewIds");
            var views = ids.Select(id => doc.GetElement(MakeId(id)) as View).Where(v => v != null).ToList();
            if (views.Count == 0) throw new ToolFailure("Указанные виды не найдены.");
            var action = (Str(args, "action", "") ?? "").ToLowerInvariant();
            View template = ResolveTemplate(doc, args, "templateId", "templateName");
            if (action == "remove" || (action.Length == 0 && template == null))
            {
                return Plan("Снять шаблон вида с " + views.Count + " видов", views.Take(5).Select(v => "«" + v.Name + "»").ToList(), new JObject
                {
                    ["viewIds"] = ToJArray(views.Select(v => IdValue(v.Id))),
                    ["remove"] = true,
                });
            }
            if (template == null)
                throw new ToolFailure("Укажи templateId или templateName шаблона (или action=remove, чтобы снять шаблон).");
            var lines = new List<string> { "Шаблон: «" + template.Name + "» (id " + IdValue(template.Id) + ")", "Видов: " + views.Count };
            lines.AddRange(views.Take(5).Select(v => "«" + v.Name + "» (" + ViewTypeName(v) + ")"));
            return Plan("Применить шаблон вида: " + views.Count, lines, new JObject
            {
                ["viewIds"] = ToJArray(views.Select(v => IdValue(v.Id))),
                ["remove"] = false,
                ["templateId"] = IdValue(template.Id),
            });
        }

        private JObject ApplyApplyViewTemplate(UIApplication app, JObject payload)
        {
            var doc = RequireDoc(app);
            var remove = payload["remove"] != null && (bool)payload["remove"];
            var templateId = remove ? ElementId.InvalidElementId : MakeId((long)payload["templateId"]);
            var applied = 0;
            var problems = new JArray();
            List<string> warnings;
            InTransaction(doc, "RevitIntelligentChat: шаблон вида", () =>
            {
                foreach (var id in Ids(payload, "viewIds"))
                {
                    var view = doc.GetElement(MakeId(id)) as View;
                    if (view == null)
                    {
                        problems.Add(new JObject { ["viewId"] = id, ["reason"] = "вид не найден" });
                        continue;
                    }
                    try
                    {
                        view.ViewTemplateId = templateId;
                        applied++;
                    }
                    catch (Exception ex)
                    {
                        problems.Add(new JObject { ["viewId"] = id, ["reason"] = ex.Message });
                    }
                }
                return 0;
            }, out warnings);
            var result = new JObject { ["applied"] = applied, ["failed"] = problems.Count };
            if (problems.Count > 0) result["problems"] = new JArray(problems.Take(50));
            AddWarnings(result, warnings);
            return result;
        }

        private RevitWritePlan PrepareCreateViewTemplate(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var sourceId = OptLong(args, "sourceViewId");
            if (!sourceId.HasValue) throw new ToolFailure("Не задан sourceViewId.");
            var source = doc.GetElement(MakeId(sourceId.Value)) as View;
            if (source == null) throw new ToolFailure("Вид-образец с id " + sourceId.Value + " не найден.");
            if (source.IsTemplate) throw new ToolFailure("Вид " + sourceId.Value + " уже является шаблоном.");
            var name = RequiredStr(args, "templateName");
            return Plan("Создать шаблон вида «" + name + "»", new[] { "Из вида «" + source.Name + "» (" + ViewTypeName(source) + ")" }, new JObject
            {
                ["sourceViewId"] = sourceId.Value,
                ["templateName"] = name,
            });
        }

        private JObject ApplyCreateViewTemplate(UIApplication app, JObject payload)
        {
            var doc = RequireDoc(app);
            var source = doc.GetElement(MakeId((long)payload["sourceViewId"])) as View;
            if (source == null) throw new ToolFailure("Вид-образец не найден.");
            List<string> warnings;
            View template = null;
            InTransaction(doc, "RevitIntelligentChat: создание шаблона вида", () =>
            {
                template = source.CreateViewTemplate();
                if (template == null) throw new ToolFailure("Revit не создал шаблон вида из «" + (source.Name ?? "") + "».");
                template.Name = (string)payload["templateName"];
                return 0;
            }, out warnings);
            var result = new JObject { ["applied"] = true, ["templateId"] = IdValue(template.Id), ["name"] = template.Name ?? "" };
            AddWarnings(result, warnings);
            return result;
        }

        // ---- set_view_properties ----

        private RevitWritePlan PrepareSetViewProperties(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var view = ResolveView(doc, args);
            if (view == null) throw new ToolFailure("Не удалось определить вид.");
            var payload = new JObject { ["viewId"] = IdValue(view.Id) };
            var lines = new List<string>();
            var name = Str(args, "name");
            if (!string.IsNullOrWhiteSpace(name)) { payload["name"] = name; lines.Add("Имя: «" + view.Name + "» → «" + name + "»"); }
            var scale = OptInt(args, "scale");
            if (scale.HasValue) { if (scale.Value < 1) throw new ToolFailure("scale должен быть положительным (1:N)."); payload["scale"] = scale.Value; lines.Add("Масштаб: 1:" + scale.Value); }
            var detail = Str(args, "detailLevel");
            if (!string.IsNullOrWhiteSpace(detail)) { ParseDetailLevel(detail); payload["detailLevel"] = detail; lines.Add("Детализация: " + detail); }
            var discipline = Str(args, "discipline");
            if (!string.IsNullOrWhiteSpace(discipline)) { ParseDiscipline(discipline); payload["discipline"] = discipline; lines.Add("Дисциплина: " + discipline); }
            var phaseText = Str(args, "phase");
            if (!string.IsNullOrWhiteSpace(phaseText))
            {
                var phase = ResolvePhase(doc, phaseText);
                payload["phaseId"] = IdValue(phase.Id);
                lines.Add("Фаза: " + phase.Name);
            }
            foreach (var flag in new[] { "cropActive", "cropVisible" })
            {
                if (args[flag] != null && args[flag].Type != JTokenType.Null)
                {
                    var value = Bool(args, flag);
                    payload[flag] = value;
                    lines.Add((flag == "cropActive" ? "Область обрезки включена: " : "Показывать обрезку: ") + (value ? "да" : "нет"));
                }
            }
            if (args["sectionBoxMin"] != null || args["sectionBoxMax"] != null)
            {
                if (args["sectionBoxMin"] == null || args["sectionBoxMax"] == null)
                    throw new ToolFailure("Для секущего бокса нужны обе точки: sectionBoxMin и sectionBoxMax.");
                if (!(view is View3D)) throw new ToolFailure("Секущий бокс можно задать только 3D-виду.");
                var min = ToXyz(args["sectionBoxMin"]);
                var max = ToXyz(args["sectionBoxMax"]);
                payload["sectionBoxMin"] = args["sectionBoxMin"].DeepClone();
                payload["sectionBoxMax"] = args["sectionBoxMax"].DeepClone();
                lines.Add("Секущий бокс: " + PointJson(min).ToString(Newtonsoft.Json.Formatting.None) + " — " + PointJson(max).ToString(Newtonsoft.Json.Formatting.None) + " мм");
            }
            if (lines.Count == 0) throw new ToolFailure("Не задано ни одного свойства вида.");
            lines.Insert(0, "Вид: «" + view.Name + "» (" + ViewTypeName(view) + ", id " + IdValue(view.Id) + ")");
            return Plan("Изменить свойства вида", lines, payload);
        }

        private JObject ApplySetViewProperties(UIApplication app, JObject payload)
        {
            var doc = RequireDoc(app);
            var view = doc.GetElement(MakeId((long)payload["viewId"])) as View;
            if (view == null) throw new ToolFailure("Вид не найден.");
            var changed = new JArray();
            List<string> warnings;
            InTransaction(doc, "RevitIntelligentChat: свойства вида", () =>
            {
                if (payload["name"] != null) { view.Name = (string)payload["name"]; changed.Add("name"); }
                if (payload["scale"] != null) { view.Scale = (int)payload["scale"]; changed.Add("scale"); }
                if (payload["detailLevel"] != null) { view.DetailLevel = ParseDetailLevel((string)payload["detailLevel"]); changed.Add("detailLevel"); }
                if (payload["discipline"] != null) { view.Discipline = ParseDiscipline((string)payload["discipline"]); changed.Add("discipline"); }
                if (payload["phaseId"] != null)
                {
                    var p = view.get_Parameter(BuiltInParameter.VIEW_PHASE);
                    if (p != null && !p.IsReadOnly)
                    {
                        p.Set(MakeId((long)payload["phaseId"]));
                        changed.Add("phase");
                    }
                }
                if (payload["cropActive"] != null) { view.CropBoxActive = (bool)payload["cropActive"]; changed.Add("cropActive"); }
                if (payload["cropVisible"] != null) { view.CropBoxVisible = (bool)payload["cropVisible"]; changed.Add("cropVisible"); }
                if (payload["sectionBoxMin"] != null && payload["sectionBoxMax"] != null && view is View3D)
                {
                    var min = ToXyz(payload["sectionBoxMin"]);
                    var max = ToXyz(payload["sectionBoxMax"]);
                    var box = new BoundingBoxXYZ { Min = min, Max = max, Transform = Transform.Identity };
                    ((View3D)view).SetSectionBox(box);
                    changed.Add("sectionBox");
                }
                return 0;
            }, out warnings);
            var result = new JObject { ["applied"] = true, ["viewId"] = IdValue(view.Id), ["changed"] = changed };
            AddWarnings(result, warnings);
            return result;
        }

        // ---- manage_view_visibility ----

        private RevitWritePlan PrepareManageViewVisibility(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var view = ResolveView(doc, args);
            if (view == null) throw new ToolFailure("Не удалось определить вид.");
            var payload = new JObject { ["viewId"] = IdValue(view.Id) };
            var lines = new List<string>();
            List<long> ResolveCategoryIds(string name, string label)
            {
                var ids = new List<long>();
                foreach (var text in Strings(args, name))
                {
                    var bic = ResolveCategory(doc, text);
                    var id = CategoryId(doc, bic);
                    if (id == ElementId.InvalidElementId || !ids.Contains(IdValue(id)))
                        ids.Add(IdValue(id));
                }
                if (ids.Count > 0) lines.Add(label + ": " + string.Join(", ", ids.Select(id => ((BuiltInCategory)id).ToString())));
                return ids;
            }
            var hideCats = ResolveCategoryIds("hideCategories", "Скрыть категории");
            var showCats = ResolveCategoryIds("showCategories", "Показать категории");
            if (hideCats.Count > 0) payload["hideCategories"] = ToJArray(hideCats);
            if (showCats.Count > 0) payload["showCategories"] = ToJArray(showCats);
            var hideElements = Ids(args, "hideElements");
            var showElements = Ids(args, "showElements");
            if (hideElements.Count > 0) { payload["hideElements"] = ToJArray(hideElements); lines.Add("Скрыть элементов: " + hideElements.Count); }
            if (showElements.Count > 0) { payload["showElements"] = ToJArray(showElements); lines.Add("Показать элементов: " + showElements.Count); }
            if (doc.IsWorkshared)
            {
                foreach (var pair in new[] { Tuple.Create("hideWorksets", "hideWorksets", "Скрыть рабочие наборы"), Tuple.Create("showWorksets", "showWorksets", "Показать рабочие наборы") })
                {
                    var names = Strings(args, pair.Item1);
                    if (names.Count == 0) continue;
                    var ids = new List<long>();
                    var table = doc.GetWorksetTable();
                    foreach (var n in names)
                    {
                        var ws = new FilteredWorksetCollector(doc).WherePasses(new WorksetKindFilter(WorksetKind.UserWorkset)).ToWorksets()
                            .FirstOrDefault(w => string.Equals(w.Name, n, StringComparison.OrdinalIgnoreCase) || w.Id.IntegerValue.ToString(CultureInfo.InvariantCulture) == n);
                        if (ws == null) throw new ToolFailure("Рабочий набор «" + n + "» не найден.");
                        ids.Add(ws.Id.IntegerValue);
                    }
                    payload[pair.Item2] = ToJArray(ids);
                    lines.Add(pair.Item3 + ": " + string.Join(", ", names));
                }
            }
            foreach (var pair in new[] { Tuple.Create("addFilters", "addFilters", "Добавить фильтры"), Tuple.Create("removeFilters", "removeFilters", "Убрать фильтры") })
            {
                var names = Strings(args, pair.Item1);
                if (names.Count == 0) continue;
                var ids = new List<long>();
                var filters = new FilteredElementCollector(doc).OfClass(typeof(ParameterFilterElement)).Cast<ParameterFilterElement>().ToList();
                foreach (var n in names)
                {
                    var f = filters.FirstOrDefault(x => string.Equals(x.Name, n, StringComparison.OrdinalIgnoreCase))
                        ?? filters.FirstOrDefault(x => (x.Name ?? "").IndexOf(n, StringComparison.OrdinalIgnoreCase) >= 0);
                    if (f == null) throw new ToolFailure("Фильтр «" + n + "» не найден. Список: list_view_filters.");
                    ids.Add(IdValue(f.Id));
                }
                payload[pair.Item2] = ToJArray(ids);
                lines.Add(pair.Item3 + ": " + string.Join(", ", names));
            }
            if (lines.Count == 0) throw new ToolFailure("Не задано ни одного изменения видимости.");
            lines.Insert(0, "Вид: «" + view.Name + "» (id " + IdValue(view.Id) + ")");
            return Plan("Видимость на виде «" + view.Name + "»", lines, payload);
        }

        private JObject ApplyManageViewVisibility(UIApplication app, JObject payload)
        {
            var doc = RequireDoc(app);
            var view = doc.GetElement(MakeId((long)payload["viewId"])) as View;
            if (view == null) throw new ToolFailure("Вид не найден.");
            var changes = 0;
            List<string> warnings;
            InTransaction(doc, "RevitIntelligentChat: видимость вида", () =>
            {
                foreach (var id in Ids(payload, "hideCategories")) { view.SetCategoryHidden(MakeId(id), true); changes++; }
                foreach (var id in Ids(payload, "showCategories")) { view.SetCategoryHidden(MakeId(id), false); changes++; }
                var hideElements = Ids(payload, "hideElements");
                if (hideElements.Count > 0) { view.HideElements(hideElements.Select(MakeId).ToList()); changes++; }
                var showElements = Ids(payload, "showElements");
                if (showElements.Count > 0) { view.UnhideElements(showElements.Select(MakeId).ToList()); changes++; }
                if (doc.IsWorkshared)
                {
                    foreach (var id in Ids(payload, "hideWorksets")) { view.SetWorksetVisibility(new WorksetId((int)id), WorksetVisibility.Hidden); changes++; }
                    foreach (var id in Ids(payload, "showWorksets")) { view.SetWorksetVisibility(new WorksetId((int)id), WorksetVisibility.Visible); changes++; }
                }
                foreach (var id in Ids(payload, "addFilters")) { view.AddFilter(MakeId(id)); changes++; }
                foreach (var id in Ids(payload, "removeFilters")) { view.RemoveFilter(MakeId(id)); changes++; }
                return 0;
            }, out warnings);
            var result = new JObject { ["applied"] = true, ["changes"] = changes };
            AddWarnings(result, warnings);
            return result;
        }

        // ---- переопределения графики ----

        private static OverrideGraphicSettings BuildOverrideSettings(JObject obj)
        {
            var ogs = new OverrideGraphicSettings();
            if (obj == null)
                return ogs;
            var colorText = Str(obj, "color");
            byte r, g, b;
            if (!string.IsNullOrWhiteSpace(colorText) && TryParseHexColor(colorText, out r, out g, out b))
            {
                var color = new Color(r, g, b);
                ogs.SetProjectionLineColor(color);
                ogs.SetCutLineColor(color);
                ogs.SetSurfaceForegroundPatternColor(color);
                ogs.SetCutForegroundPatternColor(color);
            }
            if (obj["transparency"] != null && obj["transparency"].Type != JTokenType.Null)
                ogs.SetSurfaceTransparency(Math.Max(0, Math.Min(100, Int(obj, "transparency", 0))));
            if (obj["halftone"] != null && obj["halftone"].Type != JTokenType.Null)
                ogs.SetHalftone(Bool(obj, "halftone", false));
            return ogs;
        }

        private static long ResolveParameterId(Document doc, IEnumerable<BuiltInCategory> categories, string parameterName)
        {
            if (string.IsNullOrWhiteSpace(parameterName))
                throw new ToolFailure("Не задан parameter для правила фильтра.");
            BuiltInCategory? sampleCategory = categories != null ? categories.Cast<BuiltInCategory?>().FirstOrDefault() : null;
            Element sample = null;
            if (sampleCategory.HasValue)
            {
                sample = new FilteredElementCollector(doc).OfCategory(sampleCategory.Value).WhereElementIsNotElementType().FirstElement();
            }
            else
                sample = new FilteredElementCollector(doc).WhereElementIsNotElementType().FirstElement();
            if (sample == null)
                throw new ToolFailure("Нет элементов для определения параметра «" + parameterName + "»: добавь категорию с элементами.");
            var match = FindParameter(doc, sample, parameterName);
            if (match.Parameter == null)
                throw new ToolFailure("Параметр «" + parameterName + "» не найден у элементов категории " + CategoryName(sample) + ".");
            return IdValue(match.Parameter.Id);
        }

        private static FilterRule BuildParameterFilterRule(Document doc, IEnumerable<BuiltInCategory> categories, JObject rule)
        {
            var parameter = RequiredStr(rule, "parameter");
            var op = NormalizeOp(Str(rule, "op", "equals"));
            var paramId = MakeId(ResolveParameterId(doc, categories, parameter));
            if (op == "has_value") return ParameterFilterRuleFactory.CreateHasValueParameterRule(paramId);
            if (op == "no_value") return ParameterFilterRuleFactory.CreateHasNoValueParameterRule(paramId);
            var value = Str(rule, "value", "") ?? "";
#if REVIT2023_OR_LATER
            switch (op)
            {
                case "equals": return ParameterFilterRuleFactory.CreateEqualsRule(paramId, value);
                case "not_equals": return ParameterFilterRuleFactory.CreateNotEqualsRule(paramId, value);
                case "contains": return ParameterFilterRuleFactory.CreateContainsRule(paramId, value);
                case "not_contains": return ParameterFilterRuleFactory.CreateNotContainsRule(paramId, value);
                case "starts_with": return ParameterFilterRuleFactory.CreateBeginsWithRule(paramId, value);
                case "ends_with": return ParameterFilterRuleFactory.CreateEndsWithRule(paramId, value);
                case "gt": return ParameterFilterRuleFactory.CreateGreaterRule(paramId, value);
                case "gte": return ParameterFilterRuleFactory.CreateGreaterOrEqualRule(paramId, value);
                case "lt": return ParameterFilterRuleFactory.CreateLessRule(paramId, value);
                case "lte": return ParameterFilterRuleFactory.CreateLessOrEqualRule(paramId, value);
                default: throw new ToolFailure("Неизвестное условие фильтра: " + op);
            }
#else
            switch (op)
            {
                case "equals": return ParameterFilterRuleFactory.CreateEqualsRule(paramId, value, false);
                case "not_equals": return ParameterFilterRuleFactory.CreateNotEqualsRule(paramId, value, false);
                case "contains": return ParameterFilterRuleFactory.CreateContainsRule(paramId, value, false);
                case "not_contains": return ParameterFilterRuleFactory.CreateNotContainsRule(paramId, value, false);
                case "starts_with": return ParameterFilterRuleFactory.CreateBeginsWithRule(paramId, value, false);
                case "ends_with": return ParameterFilterRuleFactory.CreateEndsWithRule(paramId, value, false);
                case "gt": return ParameterFilterRuleFactory.CreateGreaterRule(paramId, value, false);
                case "gte": return ParameterFilterRuleFactory.CreateGreaterOrEqualRule(paramId, value, false);
                case "lt": return ParameterFilterRuleFactory.CreateLessRule(paramId, value, false);
                case "lte": return ParameterFilterRuleFactory.CreateLessOrEqualRule(paramId, value, false);
                default: throw new ToolFailure("Неизвестное условие фильтра: " + op);
            }
#endif
        }

        // ---- manage_view_filters ----

        private RevitWritePlan PrepareManageViewFilters(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var action = (RequiredStr(args, "action") ?? "").ToLowerInvariant();
            if (action != "create" && action != "apply" && action != "remove" && action != "delete")
                throw new ToolFailure("action должен быть create, apply, remove или delete.");
            var payload = new JObject { ["action"] = action };
            var lines = new List<string>();
            if (action == "create")
            {
                var name = RequiredStr(args, "name");
                var categories = ResolveCategories(doc, Strings(args, "categories"));
                if (categories.Count == 0) throw new ToolFailure("Укажи categories фильтра.");
                var rules = Objects(args, "rules").ToList();
                if (rules.Count == 0) throw new ToolFailure("Укажи хотя бы одно правило rules ({parameter, op, value}).");
                var view = ResolveView(doc, args, "viewId", "viewName");
                payload["name"] = name;
                payload["categories"] = ToJArray(categories.Select(c => (long)(int)c));
                payload["rules"] = new JArray(rules.Select(r => r.DeepClone()));
                if (view != null) payload["viewId"] = IdValue(view.Id);
                if (args["override"] is JObject o) payload["override"] = o.DeepClone();
                lines.Add("Создать фильтр «" + name + "»");
                lines.Add("Категории: " + string.Join(", ", categories.Select(c => Category.GetCategory(doc, c)?.Name ?? c.ToString())));
                lines.Add("Правил: " + rules.Count + (view != null ? ", применить к виду «" + view.Name + "»" : ""));
            }
            else
            {
                ParameterFilterElement filter = null;
                var filterId = OptLong(args, "filterId");
                if (filterId.HasValue)
                    filter = doc.GetElement(MakeId(filterId.Value)) as ParameterFilterElement;
                var filterName = Str(args, "filterName");
                if (filter == null && !string.IsNullOrWhiteSpace(filterName))
                    filter = new FilteredElementCollector(doc).OfClass(typeof(ParameterFilterElement)).Cast<ParameterFilterElement>()
                        .FirstOrDefault(f => string.Equals(f.Name, filterName, StringComparison.OrdinalIgnoreCase))
                        ?? new FilteredElementCollector(doc).OfClass(typeof(ParameterFilterElement)).Cast<ParameterFilterElement>()
                        .FirstOrDefault(f => (f.Name ?? "").IndexOf(filterName, StringComparison.OrdinalIgnoreCase) >= 0);
                if (filter == null)
                    throw new ToolFailure("Фильтр не найден: укажи filterId (ElementId) или filterName. Список: list_view_filters.");
                payload["filterId"] = IdValue(filter.Id);
                lines.Add("Фильтр: «" + filter.Name + "» (id " + IdValue(filter.Id) + ")");
                if (action != "delete")
                {
                    var view = ResolveView(doc, args);
                    if (view == null) throw new ToolFailure("Не удалось определить вид.");
                    payload["viewId"] = IdValue(view.Id);
                    lines.Add("Вид: «" + view.Name + "»");
                    if (action == "apply" && args["override"] is JObject o) payload["override"] = o.DeepClone();
                }
            }
            var title = action == "create" ? "Создать фильтр вида" : action == "apply" ? "Применить фильтр к виду" : action == "remove" ? "Убрать фильтр с вида" : "Удалить фильтр из проекта";
            return Plan(title, lines, payload);
        }

        private JObject ApplyManageViewFilters(UIApplication app, JObject payload)
        {
            var doc = RequireDoc(app);
            var action = (string)payload["action"];
            List<string> warnings;
            var result = new JObject { ["applied"] = true, ["action"] = action };
            InTransaction(doc, "RevitIntelligentChat: фильтры вида", () =>
            {
                if (action == "create")
                {
                    var categories = Ids(payload, "categories").Select(c => MakeId(c)).ToList();
                    var rules = new List<FilterRule>();
                    foreach (JObject rule in (JArray)payload["rules"])
                        rules.Add(BuildParameterFilterRule(doc, categories.Select(id => (BuiltInCategory)IdValue(id)), rule));
                    var filter = ParameterFilterElement.Create(doc, (string)payload["name"], categories, new ElementParameterFilter(rules));
                    if (filter == null) throw new ToolFailure("Revit не создал фильтр (возможно, имя занято или правило несовместимо с категорией).");
                    result["filterId"] = IdValue(filter.Id);
                    if (payload["viewId"] != null)
                    {
                        var view = doc.GetElement(MakeId((long)payload["viewId"])) as View;
                        if (view == null) throw new ToolFailure("Вид не найден.");
                        view.AddFilter(filter.Id);
                        if (payload["override"] is JObject o)
                            view.SetFilterOverrides(filter.Id, BuildOverrideSettings(o));
                    }
                }
                else if (action == "apply")
                {
                    var view = doc.GetElement(MakeId((long)payload["viewId"])) as View;
                    var filter = doc.GetElement(MakeId((long)payload["filterId"])) as ParameterFilterElement;
                    if (view == null || filter == null) throw new ToolFailure("Вид или фильтр не найдены.");
                    view.AddFilter(filter.Id);
                    if (payload["override"] is JObject o)
                        view.SetFilterOverrides(filter.Id, BuildOverrideSettings(o));
                }
                else if (action == "remove")
                {
                    var view = doc.GetElement(MakeId((long)payload["viewId"])) as View;
                    if (view == null) throw new ToolFailure("Вид не найден.");
                    view.RemoveFilter(MakeId((long)payload["filterId"]));
                }
                else if (action == "delete")
                {
                    doc.Delete(MakeId((long)payload["filterId"]));
                    result["deleted"] = true;
                }
                return 0;
            }, out warnings);
            AddWarnings(result, warnings);
            return result;
        }

        // ---- override_graphics / color_by_parameter ----

        private RevitWritePlan PrepareOverrideGraphics(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var view = ResolveView(doc, args);
            if (view == null) throw new ToolFailure("Не удалось определить вид.");
            var elementIds = Ids(args, "elementIds");
            var categories = ResolveCategories(doc, Strings(args, "categories"));
            if (elementIds.Count == 0 && categories.Count == 0)
                throw new ToolFailure("Укажи elementIds и/или categories.");
            if (args["color"] != null)
            {
                byte r, g, b;
                if (args["color"].Type != JTokenType.Null && !TryParseHexColor((string)args["color"], out r, out g, out b))
                    throw new ToolFailure("color должен быть в виде #RRGGBB.");
            }
            var lines = new List<string> { "Вид: «" + view.Name + "»" };
            if (elementIds.Count > 0) lines.Add("Элементов: " + elementIds.Count);
            if (categories.Count > 0) lines.Add("Категорий: " + string.Join(", ", categories.Select(c => Category.GetCategory(doc, c)?.Name ?? c.ToString())));
            lines.Add("Переопределение: цвет " + (Str(args, "color") ?? "не менять") + ", прозрачность " + (args["transparency"] != null ? args["transparency"].ToString() : "не менять") + ", полутон " + (args["halftone"] != null ? args["halftone"].ToString() : "не менять"));
            return Plan("Переопределить графику на виде", lines, new JObject
            {
                ["viewId"] = IdValue(view.Id),
                ["elementIds"] = ToJArray(elementIds),
                ["categories"] = ToJArray(categories.Select(c => (long)(int)c)),
                ["settings"] = new JObject
                {
                    ["color"] = args["color"] != null ? args["color"].DeepClone() : JValue.CreateNull(),
                    ["transparency"] = args["transparency"] != null ? args["transparency"].DeepClone() : JValue.CreateNull(),
                    ["halftone"] = args["halftone"] != null ? args["halftone"].DeepClone() : JValue.CreateNull(),
                },
            });
        }

        private JObject ApplyOverrideGraphics(UIApplication app, JObject payload)
        {
            var doc = RequireDoc(app);
            var view = doc.GetElement(MakeId((long)payload["viewId"])) as View;
            if (view == null) throw new ToolFailure("Вид не найден.");
            var ogs = BuildOverrideSettings((JObject)payload["settings"]);
            var appliedElements = 0;
            var appliedCategories = 0;
            List<string> warnings;
            InTransaction(doc, "RevitIntelligentChat: переопределения графики", () =>
            {
                foreach (var id in Ids(payload, "elementIds"))
                {
                    if (doc.GetElement(MakeId(id)) == null) continue;
                    view.SetElementOverrides(MakeId(id), ogs);
                    appliedElements++;
                }
                foreach (var id in Ids(payload, "categories"))
                {
                    view.SetCategoryOverrides(MakeId(id), ogs);
                    appliedCategories++;
                }
                return 0;
            }, out warnings);
            var result = new JObject { ["applied"] = true, ["elements"] = appliedElements, ["categories"] = appliedCategories };
            AddWarnings(result, warnings);
            return result;
        }

        private static readonly string[] DefaultPalette = { "#E64B35", "#4DBBD5", "#00A087", "#3C5488", "#F39B7F", "#8491B4", "#91D1C2", "#DC0000", "#7E6148", "#B09C85" };

        private RevitWritePlan PrepareColorByParameter(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var view = ResolveView(doc, args);
            if (view == null) throw new ToolFailure("Не удалось определить вид.");
            var categories = ResolveCategories(doc, Strings(args, "categories"));
            if (categories.Count == 0) throw new ToolFailure("Укажи categories.");
            var parameter = RequiredStr(args, "parameter");
            var palette = Strings(args, "palette");
            if (palette.Count == 0) palette = DefaultPalette.ToList();
            foreach (var p in palette)
            {
                byte r, g, b;
                if (!TryParseHexColor(p, out r, out g, out b))
                    throw new ToolFailure("Цвет палитры «" + p + "» не в формате #RRGGBB.");
            }
            bool truncated;
            var query = new JObject { ["categories"] = new JArray(categories.Select(c => (string)c.ToString())) };
            var elements = CollectMatchingElements(doc, query, 20000, out truncated);
            var groups = new Dictionary<string, List<long>>(StringComparer.OrdinalIgnoreCase);
            foreach (var element in elements)
            {
                var match = FindParameter(doc, element, parameter);
                if (match.Parameter == null) continue;
                var value = (ParameterText(match.Parameter) ?? "").Trim();
                if (value.Length == 0) continue;
                List<long> list;
                if (!groups.TryGetValue(value, out list)) { list = new List<long>(); groups[value] = list; }
                list.Add(IdValue(element.Id));
            }
            if (groups.Count == 0) throw new ToolFailure("У найденных элементов нет значений параметра «" + parameter + "».");
            var mapping = new JArray();
            var payloadGroups = new JArray();
            var lines = new List<string> { "Вид: «" + view.Name + "», параметр: «" + parameter + "»" };
            var index = 0;
            foreach (var group in groups.OrderByDescending(g => g.Value.Count))
            {
                var color = palette[index % palette.Count];
                index++;
                payloadGroups.Add(new JObject { ["value"] = group.Key, ["color"] = color, ["elementIds"] = ToJArray(group.Value) });
                mapping.Add(new JObject { ["value"] = group.Key, ["color"] = color, ["elements"] = group.Value.Count });
                if (lines.Count < 15) lines.Add("«" + group.Key + "» → " + color + " (" + group.Value.Count + " эл.)");
            }
            if (truncated) lines.Add("Обработаны первые 20000 элементов категорий.");
            return Plan("Раскрасить по параметру «" + parameter + "»: " + groups.Count + " значений", lines, new JObject
            {
                ["viewId"] = IdValue(view.Id),
                ["groups"] = payloadGroups,
            });
        }

        private JObject ApplyColorByParameter(UIApplication app, JObject payload)
        {
            var doc = RequireDoc(app);
            var view = doc.GetElement(MakeId((long)payload["viewId"])) as View;
            if (view == null) throw new ToolFailure("Вид не найден.");
            var mapping = new JArray();
            List<string> warnings;
            InTransaction(doc, "RevitIntelligentChat: раскраска по параметру", () =>
            {
                foreach (JObject group in (JArray)payload["groups"])
                {
                    byte r, g, b;
                    TryParseHexColor((string)group["color"], out r, out g, out b);
                    var color = new Color(r, g, b);
                    var ogs = new OverrideGraphicSettings();
                    ogs.SetProjectionLineColor(color);
                    ogs.SetCutLineColor(color);
                    ogs.SetSurfaceForegroundPatternColor(color);
                    ogs.SetCutForegroundPatternColor(color);
                    var count = 0;
                    foreach (var id in Ids(group, "elementIds"))
                    {
                        view.SetElementOverrides(MakeId(id), ogs);
                        count++;
                    }
                    mapping.Add(new JObject { ["value"] = group["value"], ["color"] = group["color"], ["elements"] = count });
                }
                return 0;
            }, out warnings);
            var result = new JObject { ["applied"] = true, ["mapping"] = mapping };
            AddWarnings(result, warnings);
            return result;
        }
    }
}

