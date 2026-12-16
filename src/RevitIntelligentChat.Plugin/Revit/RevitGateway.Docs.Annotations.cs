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
        private static XYZ PointForView(View view, JToken token)
        {
            var p = ToXyz(token);
            var hasZ = token is JObject o && o["z"] != null && o["z"].Type != JTokenType.Null;
            if (!hasZ && view is ViewPlan plan && plan.GenLevel != null)
                return new XYZ(p.X, p.Y, plan.GenLevel.Elevation);
            return p;
        }

        // ---- tag_elements ----

        private RevitWritePlan PrepareTagElements(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var view = ResolveView(doc, args);
            if (view == null) throw new ToolFailure("Не удалось определить вид.");
            var elementIds = Ids(args, "elementIds");
            var categories = ResolveCategories(doc, Strings(args, "categories"));
            var elements = new List<Element>();
            if (elementIds.Count > 0)
                elements = ResolveElements(doc, elementIds, false);
            else if (categories.Count > 0)
            {
                var catIds = categories.Select(c => CategoryId(doc, c)).Where(id => id != ElementId.InvalidElementId).ToList();
                if (catIds.Count > 0)
                    elements = new FilteredElementCollector(doc, view.Id).WhereElementIsNotElementType()
                        .WherePasses(new ElementMulticategoryFilter(catIds)).ToElements().Where(e => e is Room || !(e is ElementType)).ToList();
            }
            else
                throw new ToolFailure("Укажи elementIds или categories.");
            if (elements.Count == 0)
                return Plan("Поставить марки", new[] { "Подходящих элементов не найдено." }, new JObject(), "На виде нет подходящих элементов для маркировки.");
            var onlyUntagged = Bool(args, "onlyUntagged", true);
            if (onlyUntagged)
            {
                var tagged = new HashSet<long>(TaggedIdsOnView(doc, view).Select(IdValue));
                elements = elements.Where(e => !tagged.Contains(IdValue(e.Id))).ToList();
                if (elements.Count == 0)
                    return Plan("Поставить марки", new[] { "Все найденные элементы уже имеют марки на этом виде." }, new JObject(), "Все найденные элементы уже маркированы на виде «" + view.Name + "».");
            }
            ElementType tagType = null;
            if (args["tagTypeId"] != null || !string.IsNullOrWhiteSpace(Str(args, "tagTypeName")))
                tagType = ResolveType(doc, args, typeof(ElementType), allowDefault: false, what: "тип марки");
            var lines = new List<string>
            {
                "Вид: «" + view.Name + "»",
                "Будет промаркировано элементов: " + elements.Count,
            };
            lines.AddRange(elements.Take(5).Select(e => DescribeElement(doc, e)));
            if (tagType != null) lines.Add("Тип марки: " + (tagType.Name ?? ""));
            var payload = new JObject
            {
                ["viewId"] = IdValue(view.Id),
                ["elementIds"] = ToJArray(elements.Select(e => IdValue(e.Id))),
            };
            if (tagType != null)
                payload["tagTypeId"] = IdValue(tagType.Id);
            return Plan("Поставить марки: " + elements.Count, lines, payload);
        }

        private static Reference ReferenceForTag(Element element, View view)
        {
            try
            {
                var reference = new Reference(element);
                if (reference != null)
                    return reference;
            }
            catch (Exception)
            {
            }
            try
            {
                var options = new Options { View = view, ComputeReferences = true };
                var geometry = element.get_Geometry(options);
                if (geometry != null)
                {
                    foreach (var obj in geometry)
                    {
                        var solid = obj as Solid;
                        if (solid != null)
                        {
                            foreach (Face face in solid.Faces)
                            {
                                if (face.Reference != null)
                                    return face.Reference;
                            }
                        }
                        var curve = obj as Curve;
                        if (curve != null && curve.Reference != null)
                            return curve.Reference;
                    }
                }
            }
            catch (Exception)
            {
            }
            return null;
        }

        private JObject ApplyTagElements(UIApplication app, JObject payload)
        {
            var doc = RequireDoc(app);
            var view = doc.GetElement(MakeId((long)payload["viewId"])) as View;
            if (view == null) throw new ToolFailure("Вид не найден.");
            var tagTypeId = payload["tagTypeId"] != null ? MakeId((long)payload["tagTypeId"]) : ElementId.InvalidElementId;
            var createdIds = new JArray();
            var problems = new JArray();
            List<string> warnings;
            InTransaction(doc, "RevitIntelligentChat: марки элементов", () =>
            {
                foreach (var id in Ids(payload, "elementIds"))
                {
                    var element = doc.GetElement(MakeId(id));
                    if (element == null) continue;
                    try
                    {
                        if (element is Room room)
                        {
                            var box = room.get_BoundingBox(null);
                            var point = box != null ? (box.Min + box.Max) / 2.0 : (room.Location as LocationPoint)?.Point ?? XYZ.Zero;
                            var tag = doc.Create.NewRoomTag(new LinkElementId(room.Id), new UV(point.X, point.Y), view.Id);
                            if (tag != null)
                            {
                                if (tagTypeId != ElementId.InvalidElementId && doc.GetElement(tagTypeId) is RoomTagType)
                                {
                                    try { tag.ChangeTypeId(tagTypeId); } catch (Exception) { }
                                }
                                createdIds.Add(IdValue(tag.Id));
                            }
                            else problems.Add(new JObject { ["elementId"] = id, ["reason"] = "Revit не создал марку помещения" });
                            continue;
                        }
                        var reference = ReferenceForTag(element, view);
                        if (reference == null)
                        {
                            problems.Add(new JObject { ["elementId"] = id, ["reason"] = "не найдена ссылка для марки" });
                            continue;
                        }
                        var box2 = element.get_BoundingBox(view) ?? element.get_BoundingBox(null);
                        var center = box2 != null ? (box2.Min + box2.Max) / 2.0 : XYZ.Zero;
                        IndependentTag tagNew;
                        if (tagTypeId != ElementId.InvalidElementId)
                            tagNew = IndependentTag.Create(doc, tagTypeId, view.Id, reference, false, TagOrientation.Horizontal, center);
                        else
                            tagNew = IndependentTag.Create(doc, view.Id, reference, false, TagMode.TM_ADDBY_CATEGORY, TagOrientation.Horizontal, center);
                        if (tagNew != null) createdIds.Add(IdValue(tagNew.Id));
                        else problems.Add(new JObject { ["elementId"] = id, ["reason"] = "Revit не создал марку" });
                    }
                    catch (Exception ex)
                    {
                        problems.Add(new JObject { ["elementId"] = id, ["reason"] = ex.Message });
                    }
                }
                return 0;
            }, out warnings);
            var result = new JObject { ["applied"] = createdIds.Count > 0, ["created"] = createdIds };
            if (problems.Count > 0) result["problems"] = new JArray(problems.Take(50));
            AddWarnings(result, warnings);
            return result;
        }

        // ---- create_text_notes ----

        private RevitWritePlan PrepareCreateTextNotes(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var notes = Objects(args, "notes").ToList();
            if (notes.Count == 0) throw new ToolFailure("Не заданы примечания (notes).");
            var payloadItems = new JArray();
            var lines = new List<string>();
            foreach (var item in notes)
            {
                var view = ResolveView(doc, item);
                if (view == null) throw new ToolFailure("Не удалось определить вид для примечания.");
                var text = RequiredStr(item, "text");
                if (item["point"] == null) throw new ToolFailure("У примечания не задана точка point (мм).");
                var point = PointForView(view, item["point"]);
                var textType = ResolveType(doc, item, typeof(TextNoteType), allowDefault: true, typeNameField: "textTypeName", typeIdField: "textTypeId", what: "тип текста");
                payloadItems.Add(new JObject
                {
                    ["viewId"] = IdValue(view.Id),
                    ["text"] = text,
                    ["point"] = item["point"].DeepClone(),
                    ["textTypeId"] = IdValue(textType.Id),
                });
                lines.Add("«" + (text.Length > 60 ? text.Substring(0, 60) + "…" : text) + "» на виде «" + view.Name + "» в " + PointJson(point).ToString(Newtonsoft.Json.Formatting.None));
            }
            return Plan("Создать текстовые примечания: " + payloadItems.Count, lines.Take(20), new JObject { ["notes"] = payloadItems });
        }

        private JObject ApplyCreateTextNotes(UIApplication app, JObject payload)
        {
            var doc = RequireDoc(app);
            var items = (payload["notes"] as JArray) ?? new JArray();
            var ids = new List<long>();
            var problems = new JArray();
            List<string> warnings;
            InTransaction(doc, "RevitIntelligentChat: текстовые примечания", () =>
            {
                foreach (JObject item in items)
                {
                    try
                    {
                        var view = doc.GetElement(MakeId((long)item["viewId"])) as View;
                        if (view == null) { problems.Add(new JObject { ["reason"] = "вид не найден" }); continue; }
                        var point = PointForView(view, item["point"]);
                        var note = TextNote.Create(doc, view.Id, point, (string)item["text"], MakeId((long)item["textTypeId"]));
                        if (note != null) ids.Add(IdValue(note.Id));
                        else problems.Add(new JObject { ["reason"] = "Revit не создал примечание" });
                    }
                    catch (Exception ex)
                    {
                        problems.Add(new JObject { ["reason"] = ex.Message });
                    }
                }
                return 0;
            }, out warnings);
            var result = new JObject { ["applied"] = ids.Count > 0, ["created"] = ToJArray(ids) };
            if (problems.Count > 0) result["problems"] = new JArray(problems.Take(50));
            AddWarnings(result, warnings);
            return result;
        }

        // ---- create_detail_lines ----

        private RevitWritePlan PrepareCreateDetailLines(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var lines = Objects(args, "lines").ToList();
            if (lines.Count == 0) throw new ToolFailure("Не заданы линии (lines).");
            var payloadItems = new JArray();
            var preview = new List<string>();
            foreach (var item in lines)
            {
                var view = ResolveView(doc, item);
                if (view == null) throw new ToolFailure("Не удалось определить вид для линии.");
                var points = item["points"] as JArray;
                if (points == null || points.Count < 2) throw new ToolFailure("У линии должно быть не менее двух точек (points, мм).");
                foreach (var p in points) PointForView(view, p);
                var closed = Bool(item, "closed", false);
                payloadItems.Add(new JObject
                {
                    ["viewId"] = IdValue(view.Id),
                    ["points"] = points.DeepClone(),
                    ["closed"] = closed,
                });
                preview.Add("Линия из " + points.Count + " точек" + (closed ? " (замкнута)" : "") + " на виде «" + view.Name + "»");
            }
            return Plan("Создать линии детализации: " + payloadItems.Count, preview.Take(20), new JObject { ["lines"] = payloadItems });
        }

        private JObject ApplyCreateDetailLines(UIApplication app, JObject payload)
        {
            var doc = RequireDoc(app);
            var items = (payload["lines"] as JArray) ?? new JArray();
            var ids = new List<long>();
            var problems = new JArray();
            List<string> warnings;
            InTransaction(doc, "RevitIntelligentChat: линии детализации", () =>
            {
                foreach (JObject item in items)
                {
                    try
                    {
                        var view = doc.GetElement(MakeId((long)item["viewId"])) as View;
                        if (view == null) { problems.Add(new JObject { ["reason"] = "вид не найден" }); continue; }
                        var points = ((JArray)item["points"]).Select(t => PointForView(view, t)).ToList();
                        if (item["closed"] != null && (bool)item["closed"] && points.Count > 2)
                            points.Add(points[0]);
                        for (var i = 0; i < points.Count - 1; i++)
                        {
                            if (points[i].IsAlmostEqualTo(points[i + 1])) continue;
                            var curve = Line.CreateBound(points[i], points[i + 1]);
                            var detail = doc.Create.NewDetailCurve(view, curve);
                            if (detail != null) ids.Add(IdValue(detail.Id));
                        }
                    }
                    catch (Exception ex)
                    {
                        problems.Add(new JObject { ["reason"] = ex.Message });
                    }
                }
                return 0;
            }, out warnings);
            var result = new JObject { ["applied"] = ids.Count > 0, ["created"] = ToJArray(ids) };
            if (problems.Count > 0) result["problems"] = new JArray(problems.Take(50));
            AddWarnings(result, warnings);
            return result;
        }

        // ---- create_filled_regions ----

        private RevitWritePlan PrepareCreateFilledRegions(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var regions = Objects(args, "regions").ToList();
            if (regions.Count == 0) throw new ToolFailure("Не заданы области (regions).");
            var payloadItems = new JArray();
            var preview = new List<string>();
            foreach (var item in regions)
            {
                var view = ResolveView(doc, item);
                if (view == null) throw new ToolFailure("Не удалось определить вид для области.");
                var points = item["points"] as JArray;
                if (points == null || points.Count < 3) throw new ToolFailure("Для залитой области нужно не менее трёх точек (points, мм).");
                foreach (var p in points) PointForView(view, p);
                var typeName = Str(item, "filledRegionTypeName");
                FilledRegionType type = null;
                var allTypes = new FilteredElementCollector(doc).OfClass(typeof(FilledRegionType)).Cast<FilledRegionType>().ToList();
                if (!string.IsNullOrWhiteSpace(typeName))
                    type = allTypes.FirstOrDefault(t => string.Equals(t.Name, typeName, StringComparison.OrdinalIgnoreCase))
                        ?? allTypes.FirstOrDefault(t => (t.Name ?? "").IndexOf(typeName, StringComparison.OrdinalIgnoreCase) >= 0);
                var masking = Bool(item, "masking", false);
                if (type == null && masking)
                    type = allTypes.FirstOrDefault(t => (t.Name ?? "").IndexOf("mask", StringComparison.OrdinalIgnoreCase) >= 0 || (t.Name ?? "").IndexOf("маск", StringComparison.OrdinalIgnoreCase) >= 0);
                if (type == null) type = allTypes.FirstOrDefault();
                if (type == null) throw new ToolFailure("В проекте нет типов залитых областей (FilledRegionType).");
                payloadItems.Add(new JObject
                {
                    ["viewId"] = IdValue(view.Id),
                    ["points"] = points.DeepClone(),
                    ["typeId"] = IdValue(type.Id),
                    ["masking"] = masking,
                });
                preview.Add((masking ? "Маскирующая область" : "Залитая область") + " из " + points.Count + " точек, тип «" + type.Name + "» на виде «" + view.Name + "»");
            }
            return Plan("Создать залитые области: " + payloadItems.Count, preview.Take(20), new JObject { ["regions"] = payloadItems });
        }

        private JObject ApplyCreateFilledRegions(UIApplication app, JObject payload)
        {
            var doc = RequireDoc(app);
            var items = (payload["regions"] as JArray) ?? new JArray();
            var ids = new List<long>();
            var problems = new JArray();
            List<string> warnings;
            InTransaction(doc, "RevitIntelligentChat: залитые области", () =>
            {
                foreach (JObject item in items)
                {
                    try
                    {
                        var view = doc.GetElement(MakeId((long)item["viewId"])) as View;
                        if (view == null) { problems.Add(new JObject { ["reason"] = "вид не найден" }); continue; }
                        var points = ((JArray)item["points"]).Select(t => PointForView(view, t)).ToList();
                        var curves = new List<Curve>();
                        for (var i = 0; i < points.Count; i++)
                        {
                            var a = points[i];
                            var b = points[(i + 1) % points.Count];
                            if (!a.IsAlmostEqualTo(b))
                                curves.Add(Line.CreateBound(a, b));
                        }
                        if (curves.Count < 3) { problems.Add(new JObject { ["reason"] = "контур вырожден" }); continue; }
                        var loop = CurveLoop.Create(curves);
                        var region = FilledRegion.Create(doc, MakeId((long)item["typeId"]), view.Id, new List<CurveLoop> { loop });
                        if (region != null) ids.Add(IdValue(region.Id));
                        else problems.Add(new JObject { ["reason"] = "Revit не создал область (контур пересекается или выходит за пределы вида)" });
                    }
                    catch (Exception ex)
                    {
                        problems.Add(new JObject { ["reason"] = ex.Message });
                    }
                }
                return 0;
            }, out warnings);
            var result = new JObject { ["applied"] = ids.Count > 0, ["created"] = ToJArray(ids) };
            if (problems.Count > 0) result["problems"] = new JArray(problems.Take(50));
            AddWarnings(result, warnings);
            return result;
        }

        // ---- create_dimensions ----

        private static Reference BestFaceReference(GeometryElement geometry, View view)
        {
            if (geometry == null)
                return null;
            // Вертикальные грани (нормаль горизонтальна) — боковые стороны стен; в плане это именно те грани,
            // к которым строится размер. Верх/низ (нормаль вдоль Z) дают недействительные ссылки при регенерации.
            var up = XYZ.BasisZ;
            Reference best = null, fallback = null;
            double bestScore = double.NegativeInfinity;
            foreach (var obj in geometry)
            {
                var solid = obj as Solid;
                if (solid != null)
                {
                    foreach (Face face in solid.Faces)
                    {
                        if (face.Reference == null)
                            continue;
                        if (fallback == null)
                            fallback = face.Reference;
                        double area = 0;
                        try { area = face.Area; } catch (Exception) { }
                        XYZ normal = null;
                        try
                        {
                            var planar = face as PlanarFace;
                            if (planar != null)
                                normal = planar.FaceNormal;
                        }
                        catch (Exception)
                        {
                        }
                        // Для плана нужны вертикальные грани (нормаль перпендикулярна UpDirection): длинные стороны стен.
                        var vertical = normal != null && Math.Abs(normal.DotProduct(up)) < 0.5;
                        var score = (vertical ? 1e6 : 0) + area;
                        if (score > bestScore)
                        {
                            bestScore = score;
                            best = face.Reference;
                        }
                    }
                }
                else
                {
                    var curve = obj as Curve;
                    if (curve != null && curve.Reference != null && fallback == null)
                        fallback = curve.Reference;
                    var instance = obj as GeometryInstance;
                    if (instance != null)
                    {
                        GeometryElement nested = null;
                        try { nested = instance.GetInstanceGeometry(); } catch (Exception) { }
                        var nestedRef = BestFaceReference(nested, view);
                        if (nestedRef != null && fallback == null)
                            fallback = nestedRef;
                    }
                }
            }
            return best ?? fallback;
        }

        private static Reference GetDimensionReference(Element element, View view)
        {
            // Ссылки граней, полученные с Options.View, привязаны к виду и остаются валидными при изменении вида;
            // вариант без вида — запасной (например, если вид не даёт геометрию элемента).
            var attempts = new List<Options>
            {
                new Options { View = view, ComputeReferences = true },
                new Options { ComputeReferences = true },
            };
            foreach (var options in attempts)
            {
                try
                {
                    var reference = BestFaceReference(element.get_Geometry(options), view);
                    if (reference != null)
                        return reference;
                }
                catch (Exception)
                {
                }
            }
            try
            {
                if (element is FamilyInstance fi)
                {
                    var refs = fi.GetReferences(FamilyInstanceReferenceType.StrongReference);
                    if (refs != null)
                    {
                        foreach (var r in refs)
                            if (r != null) return r;
                    }
                }
            }
            catch (Exception)
            {
            }
            return null;
        }

        private static XYZ ElementCenter(Element element)
        {
            var box = element?.get_BoundingBox(null);
            if (box != null)
                return (box.Min + box.Max) / 2.0;
            var lp = element?.Location as LocationPoint;
            if (lp != null) return lp.Point;
            var lc = element?.Location as LocationCurve;
            if (lc != null && lc.Curve != null)
                return (lc.Curve.GetEndPoint(0) + lc.Curve.GetEndPoint(1)) / 2.0;
            return XYZ.Zero;
        }

        private RevitWritePlan PrepareCreateDimensions(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var dimensions = Objects(args, "dimensions").ToList();
            if (dimensions.Count == 0) throw new ToolFailure("Не заданы размеры (dimensions).");
            var payloadItems = new JArray();
            var lines = new List<string>();
            foreach (var item in dimensions)
            {
                var view = ResolveView(doc, item);
                if (view == null) throw new ToolFailure("Не удалось определить вид для размера.");
                var elementIds = Ids(item, "elementIds");
                if (elementIds.Count < 2) throw new ToolFailure("Для размера нужно не менее двух элементов в elementIds.");
                var elements = ResolveElements(doc, elementIds, true);
                var entry = new JObject
                {
                    ["viewId"] = IdValue(view.Id),
                    ["elementIds"] = ToJArray(elements.Select(e => IdValue(e.Id))),
                };
                if (item["linePoint"] != null)
                {
                    ToXyz(item["linePoint"]);
                    entry["linePoint"] = item["linePoint"].DeepClone();
                }
                var dimTypeName = Str(item, "dimensionTypeName");
                if (!string.IsNullOrWhiteSpace(dimTypeName))
                {
                    var dimType = new FilteredElementCollector(doc).OfClass(typeof(DimensionType)).Cast<DimensionType>()
                        .FirstOrDefault(t => string.Equals(t.Name, dimTypeName, StringComparison.OrdinalIgnoreCase));
                    if (dimType == null) throw new ToolFailure("Тип размера «" + dimTypeName + "» не найден.");
                    entry["dimensionTypeId"] = IdValue(dimType.Id);
                }
                payloadItems.Add(entry);
                lines.Add("Размер на виде «" + view.Name + "» между: " + string.Join(", ", elements.Take(5).Select(e => "#" + IdValue(e.Id))));
            }
            return Plan("Создать размеры: " + payloadItems.Count, lines.Take(20), new JObject { ["dimensions"] = payloadItems });
        }

        private JObject ApplyCreateDimensions(UIApplication app, JObject payload)
        {
            var doc = RequireDoc(app);
            var items = (payload["dimensions"] as JArray) ?? new JArray();
            var ids = new List<long>();
            var problems = new JArray();
            List<string> warnings;
            InTransaction(doc, "RevitIntelligentChat: размеры", () =>
            {
                foreach (JObject item in items)
                {
                    try
                    {
                        var view = doc.GetElement(MakeId((long)item["viewId"])) as View;
                        if (view == null) { problems.Add(new JObject { ["reason"] = "вид не найден" }); continue; }
                        var refs = new ReferenceArray();
                        XYZ firstCenter = null, lastCenter = null;
                        foreach (var id in Ids(item, "elementIds"))
                        {
                            var element = doc.GetElement(MakeId(id));
                            if (element == null) continue;
                            var reference = GetDimensionReference(element, view);
                            if (reference == null)
                            {
                                problems.Add(new JObject { ["elementId"] = id, ["reason"] = "нет ссылки геометрии для размера" });
                                continue;
                            }
                            refs.Append(reference);
                            var center = ElementCenter(element);
                            if (firstCenter == null) firstCenter = center;
                            lastCenter = center;
                        }
                        if (refs.Size < 2 || firstCenter == null || lastCenter == null)
                        {
                            problems.Add(new JObject { ["reason"] = "меньше двух пригодных ссылок для размера" });
                            continue;
                        }
                        var direction = lastCenter - firstCenter;
                        if (direction.GetLength() < 1e-6)
                        {
                            problems.Add(new JObject { ["reason"] = "элементы находятся в одной точке" });
                            continue;
                        }
                        direction = direction.Normalize();
                        XYZ linePoint;
                        if (item["linePoint"] != null)
                            linePoint = ToXyz(item["linePoint"]);
                        else
                        {
                            // Смещаем размерную линию в плоскости вида перпендикулярно направлению между элементами.
                            var offsetDir = view.UpDirection - direction * view.UpDirection.DotProduct(direction);
                            if (offsetDir.GetLength() < 0.1)
                                offsetDir = view.RightDirection - direction * view.RightDirection.DotProduct(direction);
                            if (offsetDir.GetLength() < 0.1)
                                offsetDir = view.UpDirection.CrossProduct(direction);
                            if (offsetDir.GetLength() < 0.1)
                                offsetDir = new XYZ(0, 1, 0);
                            linePoint = (firstCenter + lastCenter) / 2.0 + offsetDir.Normalize() * FromMm(1000);
                        }
                        var projected = linePoint - direction * (linePoint.DotProduct(direction));
                        var startOnLine = projected + direction * (firstCenter.DotProduct(direction));
                        var endOnLine = projected + direction * (lastCenter.DotProduct(direction));
                        if (startOnLine.IsAlmostEqualTo(endOnLine)) { problems.Add(new JObject { ["reason"] = "нулевая длина размерной линии" }); continue; }
                        var dim = doc.Create.NewDimension(view, Line.CreateBound(startOnLine, endOnLine), refs);
                        if (dim == null) { problems.Add(new JObject { ["reason"] = "Revit не создал размер" }); continue; }
                        if (item["dimensionTypeId"] != null)
                        {
                            try
                            {
                                var dt = doc.GetElement(MakeId((long)item["dimensionTypeId"])) as DimensionType;
                                if (dt != null) dim.DimensionType = dt;
                            }
                            catch (Exception)
                            {
                            }
                        }
                        ids.Add(IdValue(dim.Id));
                    }
                    catch (Exception ex)
                    {
                        problems.Add(new JObject { ["reason"] = ex.Message });
                    }
                }
                return 0;
            }, out warnings);
            var result = new JObject { ["applied"] = ids.Count > 0, ["created"] = ToJArray(ids) };
            if (problems.Count > 0) result["problems"] = new JArray(problems.Take(50));
            AddWarnings(result, warnings);
            return result;
        }

        // ---- manage_revisions ----

        private RevitWritePlan PrepareManageRevisions(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var action = (RequiredStr(args, "action") ?? "").ToLowerInvariant();
            if (action != "create" && action != "add_to_sheets" && action != "remove_from_sheets")
                throw new ToolFailure("action должен быть create, add_to_sheets или remove_from_sheets.");
            var payload = new JObject { ["action"] = action };
            var lines = new List<string>();
            if (action == "create")
            {
                payload["description"] = Str(args, "description", "") ?? "";
                payload["issuedBy"] = Str(args, "issuedBy", "") ?? "";
                payload["issuedTo"] = Str(args, "issuedTo", "") ?? "";
                payload["date"] = Str(args, "date", "") ?? "";
                lines.Add("Создать ревизию: " + ((string)payload["description"]).Trim() + (string.IsNullOrEmpty((string)payload["date"]) ? "" : ", дата " + payload["date"]));
                var sheetIds = Ids(args, "sheetIds");
                if (sheetIds.Count > 0)
                {
                    payload["sheetIds"] = ToJArray(sheetIds);
                    lines.Add("Добавить на листы: " + string.Join(", ", sheetIds));
                }
            }
            else
            {
                var revisionId = OptLong(args, "revisionId");
                if (!revisionId.HasValue) throw new ToolFailure("Не задан revisionId.");
                var revision = doc.GetElement(MakeId(revisionId.Value)) as Revision;
                if (revision == null) throw new ToolFailure("Ревизия с id " + revisionId.Value + " не найдена.");
                var sheetIds = RequiredIds(args, "sheetIds");
                var sheets = sheetIds.Select(id => doc.GetElement(MakeId(id)) as ViewSheet).Where(s => s != null).ToList();
                if (sheets.Count == 0) throw new ToolFailure("Листы не найдены.");
                payload["revisionId"] = revisionId.Value;
                payload["sheetIds"] = ToJArray(sheets.Select(s => IdValue(s.Id)));
                lines.Add((action == "add_to_sheets" ? "Добавить" : "Убрать") + " ревизию «" + (revision.RevisionNumber ?? "") + " " + (revision.Description ?? "") + "» " +
                    (action == "add_to_sheets" ? "на листы: " : "с листов: ") + string.Join(", ", sheets.Select(s => s.SheetNumber + " " + s.Name)));
            }
            return Plan("Ревизии", lines, payload);
        }

        private JObject ApplyManageRevisions(UIApplication app, JObject payload)
        {
            var doc = RequireDoc(app);
            var action = (string)payload["action"];
            List<string> warnings;
            var result = new JObject { ["applied"] = true, ["action"] = action };
            InTransaction(doc, "RevitIntelligentChat: ревизии", () =>
            {
                Revision revision;
                if (action == "create")
                {
                    revision = Revision.Create(doc);
                    if (revision == null) throw new ToolFailure("Revit не создал ревизию.");
                    if (!string.IsNullOrEmpty((string)payload["description"])) revision.Description = (string)payload["description"];
                    if (!string.IsNullOrEmpty((string)payload["issuedBy"])) revision.IssuedBy = (string)payload["issuedBy"];
                    if (!string.IsNullOrEmpty((string)payload["issuedTo"])) revision.IssuedTo = (string)payload["issuedTo"];
                    if (!string.IsNullOrEmpty((string)payload["date"])) revision.RevisionDate = (string)payload["date"];
                    result["revisionId"] = IdValue(revision.Id);
                }
                else
                {
                    revision = doc.GetElement(MakeId((long)payload["revisionId"])) as Revision;
                    if (revision == null) throw new ToolFailure("Ревизия не найдена.");
                }
                if (payload["sheetIds"] != null)
                {
                    foreach (var sheetId in Ids(payload, "sheetIds"))
                    {
                        var sheet = doc.GetElement(MakeId(sheetId)) as ViewSheet;
                        if (sheet == null) continue;
                        var ids = sheet.GetAdditionalRevisionIds().ToList();
                        if (action == "remove_from_sheets")
                            ids.RemoveAll(id => id == revision.Id);
                        else if (!ids.Contains(revision.Id))
                            ids.Add(revision.Id);
                        sheet.SetAdditionalRevisionIds(ids);
                    }
                }
                return 0;
            }, out warnings);
            AddWarnings(result, warnings);
            return result;
        }
    }
}
