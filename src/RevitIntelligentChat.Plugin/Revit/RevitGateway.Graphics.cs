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
        // ---- select_elements (выделение элементов в Revit) ----

        private RevitReadResult SelectElements(UIApplication app, JObject args)
        {
            var ui = app?.ActiveUIDocument;
            if (ui == null || ui.Document == null)
                throw new ToolFailure("В Revit не открыт документ.");
            var doc = ui.Document;
            var clear = Bool(args, "clear", false);
            var ids = Ids(args, "elementIds");
            if (ids.Count == 0)
                ids = Ids(args, "ids");
            if (clear || ids.Count == 0)
            {
                ui.Selection.SetElementIds(new List<ElementId>());
                return RevitReadResult.FromJson(new JObject
                {
                    ["cleared"] = true,
                    ["selected"] = new JArray(),
                    ["count"] = 0,
                });
            }
            var selected = new JArray();
            var invalid = new JArray();
            var elementIds = new List<ElementId>();
            foreach (var id in ids)
            {
                var element = doc.GetElement(MakeId(id));
                if (element == null)
                {
                    invalid.Add(id);
                    continue;
                }
                elementIds.Add(element.Id);
                selected.Add(id);
            }
            if (elementIds.Count > 0)
                ui.Selection.SetElementIds(elementIds);
            var result = new JObject
            {
                ["cleared"] = false,
                ["selected"] = selected,
                ["count"] = elementIds.Count,
            };
            if (invalid.Count > 0)
                result["invalidIds"] = invalid;
            return RevitReadResult.FromJson(result);
        }

        // ---- get_material_layers ----

        private RevitReadResult GetMaterialLayers(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var ids = Ids(args, "elementIds");
            var singleId = OptLong(args, "elementId");
            if (singleId.HasValue && !ids.Contains(singleId.Value))
                ids.Add(singleId.Value);
            if (ids.Count == 0)
                throw new ToolFailure("Укажи elementId или elementIds (типы или экземпляры стен, перекрытий, потолков, крыш).");
            var rows = new List<object[]>();
            var invalid = new JArray();
            var notCompound = new JArray();
            var noStructure = new JArray();
            foreach (var id in ids)
            {
                var element = doc.GetElement(MakeId(id));
                if (element == null)
                {
                    invalid.Add(id);
                    continue;
                }
                HostObjAttributes host = element as HostObjAttributes;
                if (host == null)
                {
                    var typeId = element.GetTypeId();
                    if (typeId != null && typeId != ElementId.InvalidElementId)
                        host = doc.GetElement(typeId) as HostObjAttributes;
                }
                if (host == null)
                {
                    notCompound.Add(id);
                    continue;
                }
                CompoundStructure cs = null;
                try { cs = host.GetCompoundStructure(); } catch (Exception) { }
                if (cs == null || cs.IsEmpty)
                {
                    noStructure.Add(id);
                    continue;
                }
                var layers = cs.GetLayers();
                var structuralIndex = -1;
                var variableIndex = -1;
                try { structuralIndex = cs.StructuralMaterialIndex; } catch (Exception) { }
                try { variableIndex = cs.VariableLayerIndex; } catch (Exception) { }
                for (var i = 0; i < layers.Count; i++)
                {
                    var layer = layers[i];
                    var material = layer.MaterialId != null && layer.MaterialId != ElementId.InvalidElementId
                        ? doc.GetElement(layer.MaterialId) as Material
                        : null;
                    rows.Add(new object[]
                    {
                        IdValue(host.Id), host.Name ?? "", i,
                        layer.Function.ToString(),
                        layer.MaterialId != null ? IdValue(layer.MaterialId) : -1,
                        material != null ? material.Name ?? "" : "",
                        Round(ToMm(layer.Width), 2),
                        i == structuralIndex,
                        i == variableIndex,
                    });
                }
            }
            var extra = new JObject();
            if (invalid.Count > 0) extra["invalidIds"] = invalid;
            if (notCompound.Count > 0) extra["notCompoundStructure"] = notCompound;
            if (noStructure.Count > 0) extra["noCompoundStructure"] = noStructure;
            return RevitReadResult.FromTable(new RevitTable(
                "Слои конструкций",
                new[] { "typeId", "typeName", "layerIndex", "function", "materialId", "materialName", "thickness_mm", "structural", "variable" },
                rows), extra.Properties().Any() ? extra : null);
        }

        // ---- inspect_view_graphics ----

        private static void AddColorToJson(JObject target, string key, Func<Color> getter)
        {
            try
            {
                var color = getter();
                if (color != null && color.IsValid)
                    target[key] = HexColor(color.Red, color.Green, color.Blue);
            }
            catch (Exception)
            {
            }
        }

        private static JObject OverrideSettingsJson(OverrideGraphicSettings ogs)
        {
            var obj = new JObject();
            if (ogs == null)
                return obj;
            AddColorToJson(obj, "projectionLineColor", () => ogs.ProjectionLineColor);
            AddColorToJson(obj, "cutLineColor", () => ogs.CutLineColor);
            try { if (ogs.ProjectionLineWeight >= 0) obj["projectionLineWeight"] = ogs.ProjectionLineWeight; } catch (Exception) { }
            try { if (ogs.CutLineWeight >= 0) obj["cutLineWeight"] = ogs.CutLineWeight; } catch (Exception) { }
            try { obj["transparency"] = ogs.Transparency; } catch (Exception) { }
            try { obj["halftone"] = ogs.Halftone; } catch (Exception) { }
            try { obj["detailLevel"] = ogs.DetailLevel.ToString(); } catch (Exception) { }
            try
            {
                obj["surfaceForegroundPatternVisible"] = ogs.IsSurfaceForegroundPatternVisible;
                if (ogs.SurfaceForegroundPatternId != null && ogs.SurfaceForegroundPatternId != ElementId.InvalidElementId)
                    obj["surfaceForegroundPatternId"] = IdValue(ogs.SurfaceForegroundPatternId);
            }
            catch (Exception) { }
            try
            {
                obj["surfaceBackgroundPatternVisible"] = ogs.IsSurfaceBackgroundPatternVisible;
                if (ogs.SurfaceBackgroundPatternId != null && ogs.SurfaceBackgroundPatternId != ElementId.InvalidElementId)
                    obj["surfaceBackgroundPatternId"] = IdValue(ogs.SurfaceBackgroundPatternId);
            }
            catch (Exception) { }
            try
            {
                obj["cutForegroundPatternVisible"] = ogs.IsCutForegroundPatternVisible;
                if (ogs.CutForegroundPatternId != null && ogs.CutForegroundPatternId != ElementId.InvalidElementId)
                    obj["cutForegroundPatternId"] = IdValue(ogs.CutForegroundPatternId);
            }
            catch (Exception) { }
            try
            {
                obj["cutBackgroundPatternVisible"] = ogs.IsCutBackgroundPatternVisible;
                if (ogs.CutBackgroundPatternId != null && ogs.CutBackgroundPatternId != ElementId.InvalidElementId)
                    obj["cutBackgroundPatternId"] = IdValue(ogs.CutBackgroundPatternId);
            }
            catch (Exception) { }
            AddColorToJson(obj, "surfaceForegroundColor", () => ogs.SurfaceForegroundPatternColor);
            AddColorToJson(obj, "surfaceBackgroundColor", () => ogs.SurfaceBackgroundPatternColor);
            AddColorToJson(obj, "cutForegroundColor", () => ogs.CutForegroundPatternColor);
            AddColorToJson(obj, "cutBackgroundColor", () => ogs.CutBackgroundPatternColor);
            return obj;
        }

        private static bool FilterPassesElement(Document doc, Element filterElement, Element element, out string reason)
        {
            reason = null;
            if (filterElement == null || element == null)
            {
                reason = "фильтр или элемент не найден";
                return false;
            }
            var pfe = filterElement as ParameterFilterElement;
            if (pfe != null)
            {
                try
                {
                    var categories = new HashSet<long>(pfe.GetCategories().Select(c => IdValue(c)));
                    if (element.Category == null || !categories.Contains(IdValue(element.Category.Id)))
                    {
                        reason = "категория элемента не входит в категории фильтра";
                        return false;
                    }
                    var elementFilter = pfe.GetElementFilter();
                    if (elementFilter == null)
                    {
                        reason = "у фильтра нет правил";
                        return false;
                    }
                    return elementFilter.PassesFilter(element);
                }
                catch (Exception ex)
                {
                    reason = ex.Message;
                    return false;
                }
            }
            var sfe = filterElement as SelectionFilterElement;
            if (sfe != null)
            {
                try
                {
                    return sfe.GetElementIds().Contains(element.Id);
                }
                catch (Exception ex)
                {
                    reason = ex.Message;
                    return false;
                }
            }
            reason = "неизвестный тип фильтра";
            return false;
        }

        private RevitReadResult InspectViewGraphics(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var view = ResolveView(doc, args);
            if (view == null)
                throw new ToolFailure("Не удалось определить вид.");
            var overridesAllowed = false;
            try { overridesAllowed = view.AreGraphicsOverridesAllowed(); } catch (Exception) { }
            var result = new JObject
            {
                ["viewId"] = IdValue(view.Id),
                ["viewName"] = view.Name ?? "",
                ["graphicsOverridesAllowed"] = overridesAllowed,
            };
            try
            {
                var templateId = view.ViewTemplateId;
                if (templateId != null && templateId != ElementId.InvalidElementId)
                {
                    var template = doc.GetElement(templateId) as View;
                    result["templateId"] = IdValue(templateId);
                    result["template"] = template != null ? template.Name ?? "" : "";
                }
            }
            catch (Exception)
            {
            }

            var categoriesJson = new JArray();
            foreach (var builtIn in ResolveCategories(doc, Strings(args, "categories")))
            {
                var category = Category.GetCategory(doc, builtIn);
                if (category == null)
                    continue;
                var item = new JObject
                {
                    ["id"] = IdValue(category.Id),
                    ["name"] = category.Name ?? "",
                    ["builtInCategory"] = builtIn.ToString(),
                };
                try { item["hidden"] = view.GetCategoryHidden(category.Id); } catch (Exception) { }
                try { item["overrides"] = OverrideSettingsJson(view.GetCategoryOverrides(category.Id)); } catch (Exception) { }
                categoriesJson.Add(item);
            }
            if (categoriesJson.Count > 0)
                result["categories"] = categoriesJson;

            var elementsJson = new JArray();
            var elementIds = Ids(args, "elementIds");
            foreach (var id in elementIds)
            {
                var element = doc.GetElement(MakeId(id));
                if (element == null)
                    continue;
                var item = new JObject
                {
                    ["id"] = id,
                    ["category"] = CategoryName(element),
                    ["name"] = SafeElementName(element),
                };
                try { item["overrides"] = OverrideSettingsJson(view.GetElementOverrides(MakeId(id))); } catch (Exception) { }
                elementsJson.Add(item);
            }
            if (elementIds.Count > 0)
                result["elements"] = elementsJson;

            var filtersJson = new JArray();
            IEnumerable<ElementId> filterIds;
#if REVIT2021_OR_LATER
            filterIds = view.GetOrderedFilters();
#else
            filterIds = view.GetFilters();
#endif
            foreach (var filterId in filterIds ?? new List<ElementId>())
            {
                var filterElement = doc.GetElement(filterId);
                if (filterElement == null)
                    continue;
                var pfe = filterElement as ParameterFilterElement;
                var sfe = filterElement as SelectionFilterElement;
                if (pfe == null && sfe == null)
                    continue;
                var item = new JObject
                {
                    ["id"] = IdValue(filterId),
                    ["name"] = filterElement.Name ?? "",
                    ["type"] = pfe != null ? "parameter" : "selection",
                };
                if (pfe != null)
                {
                    try
                    {
                        item["categories"] = new JArray(pfe.GetCategories().Select(id =>
                        {
                            var name = id != null ? id.ToString() : "";
                            try
                            {
                                var cat = id != null && id != ElementId.InvalidElementId ? Category.GetCategory(doc, id) : null;
                                if (cat != null && !string.IsNullOrEmpty(cat.Name))
                                    name = cat.Name;
                            }
                            catch (Exception)
                            {
                            }
                            return (object)name;
                        }));
                    }
                    catch (Exception) { }
                }
                if (sfe != null)
                {
                    try { item["elementIds"] = ToJArray(sfe.GetElementIds().Select(IdValue)); } catch (Exception) { }
                }
                try { item["visible"] = view.GetFilterVisibility(filterId); } catch (Exception) { }
#if REVIT2021_OR_LATER
                try { item["enabled"] = view.GetIsFilterEnabled(filterId); } catch (Exception) { }
#else
                item["enabled"] = true;
#endif
                try { item["overrides"] = OverrideSettingsJson(view.GetFilterOverrides(filterId)); } catch (Exception) { }
                filtersJson.Add(item);
            }
            result["filters"] = filtersJson;

            var filterIdOpt = OptLong(args, "filterId");
            if (filterIdOpt.HasValue && elementIds.Count > 0)
            {
                var filterElement = doc.GetElement(MakeId(filterIdOpt.Value));
                var passing = new JArray();
                var notPassing = new JArray();
                var invalid = new JArray();
                foreach (var id in elementIds)
                {
                    var element = doc.GetElement(MakeId(id));
                    if (element == null)
                    {
                        invalid.Add(id);
                        continue;
                    }
                    string reason;
                    if (FilterPassesElement(doc, filterElement, element, out reason))
                        passing.Add(id);
                    else
                        notPassing.Add(id);
                }
                result["filterTest"] = new JObject
                {
                    ["filterId"] = filterIdOpt.Value,
                    ["filterName"] = filterElement != null ? filterElement.Name ?? "" : "",
                    ["passing"] = passing,
                    ["notPassing"] = notPassing,
                    ["invalid"] = invalid,
                };
            }
            return RevitReadResult.FromJson(result);
        }

        // ---- copy_view_filters ----

        private RevitWritePlan PrepareCopyViewFilters(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            if (args["sourceViewId"] == null && string.IsNullOrWhiteSpace(Str(args, "sourceViewName")))
                throw new ToolFailure("Укажи sourceViewId или sourceViewName — вид-источник фильтров.");
            var source = ResolveView(doc, args, "sourceViewId", "sourceViewName");
            if (source == null)
                throw new ToolFailure("Не удалось определить вид-источник.");
            var targetIds = RequiredIds(args, "targetViewIds");
            var targets = new List<View>();
            foreach (var id in targetIds)
            {
                var view = doc.GetElement(MakeId(id)) as View;
                if (view == null)
                    throw new ToolFailure("Вид с id " + id + " не найден.");
                if (view.Id == source.Id)
                    continue;
                targets.Add(view);
            }
            if (targets.Count == 0)
                return Plan("Копировать фильтры вида", new[] { "Нет целевых видов, отличных от источника." }, new JObject(), "Все целевые виды совпадают с источником.");
            var filterIds = Ids(args, "filterIds");
            if (filterIds.Count == 0)
            {
                try { filterIds = source.GetFilters().Select(IdValue).ToList(); } catch (Exception) { filterIds = new List<long>(); }
            }
            var validFilters = new List<long>();
            var filterNames = new List<string>();
            foreach (var id in filterIds)
            {
                var filterElement = doc.GetElement(MakeId(id));
                if (filterElement is ParameterFilterElement || filterElement is SelectionFilterElement)
                {
                    validFilters.Add(id);
                    filterNames.Add(filterElement.Name ?? ("#" + id));
                }
            }
            if (validFilters.Count == 0)
                return Plan("Копировать фильтры вида", new[] { "У вида-источника нет применённых фильтров." }, new JObject(), "У вида «" + source.Name + "» нет применённых фильтров для копирования.");
            var lines = new List<string>
            {
                "Источник: «" + (source.Name ?? "") + "»",
                "Целевых видов: " + targets.Count + " (" + string.Join(", ", targets.Take(5).Select(v => "«" + v.Name + "»")) + (targets.Count > 5 ? "…" : "") + ")",
                "Фильтров: " + validFilters.Count + " (" + string.Join(", ", filterNames.Take(8)) + (filterNames.Count > 8 ? "…" : "") + ")",
                "Переносятся переопределения графики, видимость и включённость фильтров.",
            };
            return Plan("Скопировать фильтры вида: " + validFilters.Count + " → " + targets.Count + " вид(ов)", lines, new JObject
            {
                ["sourceViewId"] = IdValue(source.Id),
                ["targetViewIds"] = ToJArray(targets.Select(v => IdValue(v.Id))),
                ["filterIds"] = ToJArray(validFilters),
            });
        }

        private JObject ApplyCopyViewFilters(UIApplication app, JObject payload)
        {
            var doc = RequireDoc(app);
            var source = doc.GetElement(MakeId((long)payload["sourceViewId"])) as View;
            if (source == null)
                throw new ToolFailure("Вид-источник не найден.");
            var filterIds = Ids(payload, "filterIds");
            var added = 0;
            var problems = new JArray();
            List<string> warnings;
            InTransaction(doc, "RevitIntelligentChat: копирование фильтров вида", () =>
            {
                foreach (var targetId in Ids(payload, "targetViewIds"))
                {
                    var target = doc.GetElement(MakeId(targetId)) as View;
                    if (target == null)
                    {
                        problems.Add(new JObject { ["viewId"] = targetId, ["reason"] = "вид не найден" });
                        continue;
                    }
                    var allowed = false;
                    try { allowed = target.AreGraphicsOverridesAllowed(); } catch (Exception) { }
                    if (!allowed)
                    {
                        problems.Add(new JObject { ["viewId"] = targetId, ["reason"] = "вид не допускает переопределения графики" });
                        continue;
                    }
                    foreach (var filterId in filterIds)
                    {
                        var id = MakeId(filterId);
                        try
                        {
                            if (target.GetFilters().Contains(id))
                                target.RemoveFilter(id);
                            target.AddFilter(id);
                            try { target.SetFilterOverrides(id, source.GetFilterOverrides(id)); } catch (Exception) { }
                            try
                            {
                                var visible = source.GetFilterVisibility(id);
                                if (!visible)
                                    target.SetFilterVisibility(id, false);
                            }
                            catch (Exception) { }
#if REVIT2021_OR_LATER
                            try
                            {
                                var enabled = source.GetIsFilterEnabled(id);
                                if (!enabled)
                                    target.SetIsFilterEnabled(id, false);
                            }
                            catch (Exception) { }
#endif
                            added++;
                        }
                        catch (Exception ex)
                        {
                            problems.Add(new JObject { ["viewId"] = targetId, ["filterId"] = filterId, ["reason"] = ex.Message });
                        }
                    }
                }
                return 0;
            }, out warnings);
            var result = new JObject { ["applied"] = added > 0, ["added"] = added };
            if (problems.Count > 0) result["problems"] = new JArray(problems.Take(50));
            AddWarnings(result, warnings);
            return result;
        }

        // ---- isolate_elements ----

        private RevitWritePlan PrepareIsolateElements(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var view = ResolveView(doc, args);
            if (view == null)
                throw new ToolFailure("Не удалось определить вид.");
            var clear = Bool(args, "clear", false);
            var ids = Ids(args, "elementIds");
            if (clear || ids.Count == 0)
            {
                return Plan("Сбросить временную изоляцию вида", new[]
                {
                    "Вид: «" + (view.Name ?? "") + "»",
                    "Будет сброшен режим временной изоляции/скрытия элементов (Temporary Hide/Isolate).",
                }, new JObject
                {
                    ["viewId"] = IdValue(view.Id),
                    ["reset"] = true,
                    ["elementIds"] = new JArray(),
                });
            }
            var elements = ResolveElements(doc, ids, false);
            if (elements.Count == 0)
                throw new ToolFailure("Не найдено ни одного элемента для изоляции.");
            var lines = new List<string>
            {
                "Вид: «" + (view.Name ?? "") + "»",
                "Будет временно изолировано элементов: " + elements.Count + " (состояние не сохраняется в модель)",
            };
            lines.AddRange(DescribeElements(doc, elements, 5));
            return Plan("Временно изолировать элементы: " + elements.Count, lines, new JObject
            {
                ["viewId"] = IdValue(view.Id),
                ["reset"] = false,
                ["elementIds"] = ToJArray(elements.Select(e => IdValue(e.Id))),
            });
        }

        private JObject ApplyIsolateElements(UIApplication app, JObject payload)
        {
            var doc = RequireDoc(app);
            var view = doc.GetElement(MakeId((long)payload["viewId"])) as View;
            if (view == null)
                throw new ToolFailure("Вид не найден.");
            var reset = payload["reset"] != null && (bool)payload["reset"];
            var ids = Ids(payload, "elementIds").Select(MakeId).ToList();
            List<string> warnings;
            InTransaction(doc, "RevitIntelligentChat: временная изоляция элементов", () =>
            {
                if (view.IsTemporaryHideIsolateActive())
                    view.DisableTemporaryViewMode(TemporaryViewMode.TemporaryHideIsolate);
                if (!reset && ids.Count > 0)
                    view.IsolateElementsTemporary(ids);
                return 0;
            }, out warnings);
            var result = new JObject
            {
                ["applied"] = true,
                ["viewId"] = IdValue(view.Id),
                ["reset"] = reset,
                ["isolatedCount"] = reset ? 0 : ids.Count,
            };
            AddWarnings(result, warnings);
            return result;
        }

        // ---- create_room_elevations ----

        private static XYZ RoomInteriorPoint(Room room, View planView)
        {
            try
            {
                var box = room.get_BoundingBox(planView) ?? room.get_BoundingBox(null);
                if (box != null)
                {
                    var center = (box.Min + box.Max) / 2.0;
                    if (room.IsPointInRoom(center))
                        return center;
                }
            }
            catch (Exception)
            {
            }
            try
            {
                var options = new SpatialElementBoundaryOptions();
                foreach (var loop in room.GetBoundarySegments(options) ?? new List<IList<BoundarySegment>>())
                {
                    foreach (var segment in loop.OrderByDescending(s => s.GetCurve().Length))
                    {
                        var curve = segment.GetCurve();
                        var p0 = curve.GetEndPoint(0);
                        var p1 = curve.GetEndPoint(1);
                        var mid = (p0 + p1) / 2.0;
                        var direction = (p1 - p0).Normalize();
                        var inward = new XYZ(-direction.Y, direction.X, 0);
                        if (inward.GetLength() < 1e-6)
                            continue;
                        inward = inward.Normalize();
                        foreach (var sign in new[] { 1.0, -1.0 })
                        {
                            var candidate = mid + inward * (sign * 1.64);
                            if (room.IsPointInRoom(candidate))
                                return candidate;
                        }
                    }
                }
            }
            catch (Exception)
            {
            }
            return null;
        }

        private static ElementId DefaultElevationTypeId(Document doc)
        {
            try
            {
                var id = doc.GetDefaultElementTypeId(ElementTypeGroup.ViewTypeElevation);
                if (id != null && id != ElementId.InvalidElementId)
                    return id;
            }
            catch (Exception)
            {
            }
            var type = new FilteredElementCollector(doc).OfClass(typeof(ViewFamilyType)).Cast<ViewFamilyType>()
                .FirstOrDefault(v => v.ViewFamily == ViewFamily.Elevation);
            return type != null ? type.Id : ElementId.InvalidElementId;
        }

        private static double ElevationRotationForDirection(string direction)
        {
            double dx, dy;
            switch ((direction ?? "").Trim().ToLowerInvariant())
            {
                case "north": dx = 0; dy = 1; break;
                case "south": dx = 0; dy = -1; break;
                case "east": dx = 1; dy = 0; break;
                case "west": dx = -1; dy = 0; break;
                default: return double.NaN;
            }
            // Маркер без поворота с индексом 0 смотрит на юг (0, -1, 0); поворот вокруг Z против часовой стрелки.
            return Math.Atan2(dx, -dy);
        }

        private static string SetUniqueViewName(View view, string baseName)
        {
            if (view == null)
                return baseName;
            for (var i = 0; i <= 20; i++)
            {
                var candidate = i == 0 ? baseName : baseName + " (" + i + ")";
                try
                {
                    view.Name = candidate;
                    return view.Name ?? candidate;
                }
                catch (Exception)
                {
                }
            }
            return view.Name ?? baseName;
        }

        private static void AdjustElevationCropBox(Document doc, Room room, ViewSection view)
        {
            try
            {
                doc.Regenerate();
                var box = view.CropBox;
                if (box == null)
                    return;
                if (box.Max.Y - box.Min.Y >= 1.64)
                    return;
                var height = room.UnboundedHeight;
                if (height <= 0)
                    return;
                var top = room.Level != null ? room.Level.Elevation + height : box.Max.Z;
                var updated = new BoundingBoxXYZ
                {
                    Min = new XYZ(box.Min.X, box.Min.Y, box.Min.Z),
                    Max = new XYZ(box.Max.X, top, box.Max.Z),
                    Transform = box.Transform,
                };
                view.CropBox = updated;
            }
            catch (Exception)
            {
            }
        }

        private RevitWritePlan PrepareCreateRoomElevations(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            ViewPlan specifiedPlan = null;
            if (args["viewId"] != null || !string.IsNullOrWhiteSpace(Str(args, "viewName")))
            {
                var resolved = ResolveView(doc, args);
                specifiedPlan = resolved as ViewPlan;
                if (specifiedPlan == null)
                    throw new ToolFailure("viewId/viewName должен указывать на план этажа (ViewPlan).");
            }
            var scale = Int(args, "scale", 50);
            if (scale <= 0)
                throw new ToolFailure("scale должен быть положительным целым (например, 50).");
            var directions = new List<string>();
            var includeNorth = Bool(args, "includeNorth", true);
            var includeWest = Bool(args, "includeWest", true);
            var includeSouth = Bool(args, "includeSouth", true);
            var includeEast = Bool(args, "includeEast", true);
            if (includeNorth) directions.Add("North");
            if (includeWest) directions.Add("West");
            if (includeSouth) directions.Add("South");
            if (includeEast) directions.Add("East");
            if (directions.Count == 0)
                throw new ToolFailure("Выбери хотя бы одно направление (includeNorth/includeWest/includeSouth/includeEast).");
            var roomIds = Ids(args, "roomIds");
            var rooms = new List<Room>();
            if (roomIds.Count > 0)
            {
                var missing = new List<long>();
                foreach (var id in roomIds)
                {
                    var room = doc.GetElement(MakeId(id)) as Room;
                    if (room == null)
                        missing.Add(id);
                    else
                        rooms.Add(room);
                }
                if (missing.Count > 0)
                    throw new ToolFailure("Не найдены помещения с id: " + string.Join(", ", missing.Take(10)) + ". Список помещений: list_rooms.");
            }
            else
            {
                Level level = null;
                var levelText = Str(args, "level");
                if (!string.IsNullOrWhiteSpace(levelText))
                    level = ResolveLevel(doc, levelText);
                else if (specifiedPlan != null && specifiedPlan.GenLevel != null)
                    level = specifiedPlan.GenLevel;
                else if (doc.ActiveView is ViewPlan && ((ViewPlan)doc.ActiveView).GenLevel != null)
                    level = ((ViewPlan)doc.ActiveView).GenLevel;
                if (level == null)
                    throw new ToolFailure("Укажи roomIds или level (или открой план этажа).");
                rooms = new FilteredElementCollector(doc).OfCategory(BuiltInCategory.OST_Rooms).WhereElementIsNotElementType()
                    .Cast<SpatialElement>().OfType<Room>()
                    .Where(r => r.Level != null && r.Level.Id == level.Id && r.Area > 0)
                    .OrderBy(r => r.Number ?? "").ThenBy(r => r.Name ?? "").ToList();
                if (rooms.Count == 0)
                    throw new ToolFailure("На уровне «" + level.Name + "» нет размещённых помещений.");
            }
            var plans = new FilteredElementCollector(doc).OfClass(typeof(ViewPlan)).Cast<ViewPlan>()
                .Where(v => !v.IsTemplate && v.ViewType == ViewType.FloorPlan && v.GenLevel != null).ToList();
            var payloadItems = new JArray();
            var lines = new List<string>();
            var skipped = new List<string>();
            foreach (var room in rooms)
            {
                ViewPlan plan = specifiedPlan;
                if (plan == null && room.Level != null)
                    plan = plans.Where(v => v.GenLevel.Id == room.Level.Id).OrderBy(v => v.Name).FirstOrDefault();
                if (plan == null)
                {
                    skipped.Add("#" + IdValue(room.Id) + " «" + (room.Name ?? "") + "»: нет плана этажа");
                    continue;
                }
                var point = RoomInteriorPoint(room, plan);
                if (point == null)
                {
                    skipped.Add("#" + IdValue(room.Id) + " «" + (room.Name ?? "") + "»: не найдена точка внутри помещения");
                    continue;
                }
                payloadItems.Add(new JObject
                {
                    ["roomId"] = IdValue(room.Id),
                    ["roomName"] = room.Name ?? "",
                    ["viewPlanId"] = IdValue(plan.Id),
                    ["px"] = point.X,
                    ["py"] = point.Y,
                    ["pz"] = point.Z,
                    ["scale"] = scale,
                    ["directions"] = new JArray(directions),
                });
                lines.Add("Помещение «" + (room.Name ?? "") + "» (#" + IdValue(room.Id) + "): план «" + (plan.Name ?? "") + "», направления: " + string.Join(", ", directions));
            }
            if (skipped.Count > 0)
                lines.AddRange(skipped.Take(8));
            if (payloadItems.Count == 0)
                throw new ToolFailure("Не удалось подготовить помещения для видов разрезов: " + string.Join("; ", skipped.Take(5)));
            return Plan("Создать виды-разрезы помещений: " + payloadItems.Count + " пом. × " + directions.Count + " напр.", lines.Take(25), new JObject
            {
                ["items"] = payloadItems,
            });
        }

        private JObject ApplyCreateRoomElevations(UIApplication app, JObject payload)
        {
            var doc = RequireDoc(app);
            var items = (payload["items"] as JArray) ?? new JArray();
            var created = new JArray();
            var problems = new JArray();
            List<string> warnings;
            InTransaction(doc, "RevitIntelligentChat: виды-разрезы помещений", () =>
            {
                var elevationTypeId = DefaultElevationTypeId(doc);
                if (elevationTypeId == ElementId.InvalidElementId)
                    throw new ToolFailure("В проекте нет типа вида elevations (ViewFamilyType для Elevation).");
                foreach (JObject item in items)
                {
                    var roomId = (long)item["roomId"];
                    try
                    {
                        var room = doc.GetElement(MakeId(roomId)) as Room;
                        var plan = doc.GetElement(MakeId((long)item["viewPlanId"])) as ViewPlan;
                        if (room == null || plan == null)
                        {
                            problems.Add(new JObject { ["roomId"] = roomId, ["reason"] = "помещение или план этажа не найдены" });
                            continue;
                        }
                        var point = new XYZ((double)item["px"], (double)item["py"], (double)item["pz"]);
                        var scale = Int(item, "scale", 50);
                        foreach (var direction in Strings(item, "directions"))
                        {
                            var angle = ElevationRotationForDirection(direction);
                            if (double.IsNaN(angle))
                                continue;
                            try
                            {
                                // Для каждого направления — отдельный маркер с индексом 0, повёрнутый вокруг Z:
                                // это работает и в шаблонах, где тип марки допускает только один вид (MaximumViewCount == 1).
                                var marker = ElevationMarker.CreateElevationMarker(doc, elevationTypeId, point, scale);
                                if (marker == null)
                                {
                                    problems.Add(new JObject { ["roomId"] = roomId, ["direction"] = direction, ["reason"] = "Revit не создал маркер elevations" });
                                    continue;
                                }
                                if (Math.Abs(angle) > 1e-9)
                                    ElementTransformUtils.RotateElement(doc, marker.Id, Line.CreateUnbound(point, XYZ.BasisZ), angle);
                                var view = marker.CreateElevation(doc, plan.Id, 0);
                                if (view == null)
                                {
                                    problems.Add(new JObject { ["roomId"] = roomId, ["direction"] = direction, ["reason"] = "Revit не создал вид разреза" });
                                    continue;
                                }
                                var roomName = (string)item["roomName"];
                                var baseName = (string.IsNullOrWhiteSpace(roomName) ? "Помещение" : roomName) + " - " + direction;
                                var name = SetUniqueViewName(view, baseName);
                                AdjustElevationCropBox(doc, room, view);
                                created.Add(new JObject
                                {
                                    ["roomId"] = roomId,
                                    ["roomName"] = item["roomName"],
                                    ["direction"] = direction,
                                    ["viewId"] = IdValue(view.Id),
                                    ["name"] = name,
                                    ["markerId"] = IdValue(marker.Id),
                                });
                            }
                            catch (Exception ex)
                            {
                                problems.Add(new JObject { ["roomId"] = roomId, ["direction"] = direction, ["reason"] = ex.Message });
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        problems.Add(new JObject { ["roomId"] = roomId, ["reason"] = ex.Message });
                    }
                }
                return 0;
            }, out warnings);
            var result = new JObject { ["applied"] = created.Count > 0, ["created"] = created };
            if (problems.Count > 0) result["problems"] = new JArray(problems.Take(50));
            AddWarnings(result, warnings);
            return result;
        }
    }
}
