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
            if (view == null) throw new ToolFailure("Could not determine the view.");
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
                throw new ToolFailure("Specify elementIds or categories.");
            if (elements.Count == 0)
                return Plan("Tag elements", new[] { "No suitable elements found." }, new JObject(), "There are no suitable elements to tag in the view.");
            var onlyUntagged = Bool(args, "onlyUntagged", true);
            if (onlyUntagged)
            {
                var tagged = new HashSet<long>(TaggedIdsOnView(doc, view).Select(IdValue));
                elements = elements.Where(e => !tagged.Contains(IdValue(e.Id))).ToList();
                if (elements.Count == 0)
                    return Plan("Tag elements", new[] { "All found elements already have tags in this view." }, new JObject(), "All found elements are already tagged in view «" + view.Name + "».");
            }
            ElementType tagType = null;
            if (args["tagTypeId"] != null || !string.IsNullOrWhiteSpace(Str(args, "tagTypeName")))
                tagType = ResolveType(doc, args, typeof(ElementType), allowDefault: false, what: "tag type");
            var lines = new List<string>
            {
                "View: «" + view.Name + "»",
                "Elements to tag: " + elements.Count,
            };
            lines.AddRange(elements.Take(5).Select(e => DescribeElement(doc, e)));
            if (tagType != null) lines.Add("Tag type: " + (tagType.Name ?? ""));
            var payload = new JObject
            {
                ["viewId"] = IdValue(view.Id),
                ["elementIds"] = ToJArray(elements.Select(e => IdValue(e.Id))),
            };
            if (tagType != null)
                payload["tagTypeId"] = IdValue(tagType.Id);
            return Plan("Tag elements: " + elements.Count, lines, payload);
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
            if (view == null) throw new ToolFailure("View not found.");
            var tagTypeId = payload["tagTypeId"] != null ? MakeId((long)payload["tagTypeId"]) : ElementId.InvalidElementId;
            var createdIds = new JArray();
            var problems = new JArray();
            List<string> warnings;
            InTransaction(doc, "RevitIntelligentChat: tag elements", () =>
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
                            else problems.Add(new JObject { ["elementId"] = id, ["reason"] = "Revit did not create the room tag" });
                            continue;
                        }
                        var reference = ReferenceForTag(element, view);
                        if (reference == null)
                        {
                            problems.Add(new JObject { ["elementId"] = id, ["reason"] = "no reference found for tagging" });
                            continue;
                        }
                        var box2 = element.get_BoundingBox(view) ?? element.get_BoundingBox(null);
                        var center = box2 != null ? (box2.Min + box2.Max) / 2.0 : XYZ.Zero;
                        // Tags live in the view annotation plane; a 3D element center above the view cut plane can be clipped.
                        if (view is ViewPlan plan)
                            center = new XYZ(center.X, center.Y, plan.GenLevel?.Elevation ?? 0);
                        else
                            center = center - view.ViewDirection * (center - view.Origin).DotProduct(view.ViewDirection);
                        IndependentTag tagNew;
                        if (tagTypeId != ElementId.InvalidElementId)
                            tagNew = IndependentTag.Create(doc, tagTypeId, view.Id, reference, false, TagOrientation.Horizontal, center);
                        else
                            tagNew = IndependentTag.Create(doc, view.Id, reference, false, TagMode.TM_ADDBY_CATEGORY, TagOrientation.Horizontal, center);
                        if (tagNew != null) createdIds.Add(IdValue(tagNew.Id));
                        else problems.Add(new JObject { ["elementId"] = id, ["reason"] = "Revit did not create the tag" });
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
            if (notes.Count == 0) throw new ToolFailure("No notes (notes) specified.");
            var payloadItems = new JArray();
            var lines = new List<string>();
            foreach (var item in notes)
            {
                var view = ResolveView(doc, item);
                if (view == null) throw new ToolFailure("Could not determine the view for the note.");
                var text = RequiredStr(item, "text");
                if (item["point"] == null) throw new ToolFailure("No point (mm) specified for the note.");
                var point = PointForView(view, item["point"]);
                var textType = ResolveType(doc, item, typeof(TextNoteType), allowDefault: true, typeNameField: "textTypeName", typeIdField: "textTypeId", what: "text type");
                payloadItems.Add(new JObject
                {
                    ["viewId"] = IdValue(view.Id),
                    ["text"] = text,
                    ["point"] = item["point"].DeepClone(),
                    ["textTypeId"] = IdValue(textType.Id),
                });
                lines.Add("«" + (text.Length > 60 ? text.Substring(0, 60) + "…" : text) + "» in view «" + view.Name + "» at " + PointJson(point).ToString(Newtonsoft.Json.Formatting.None));
            }
            return Plan("Create text notes: " + payloadItems.Count, lines.Take(20), new JObject { ["notes"] = payloadItems });
        }

        private JObject ApplyCreateTextNotes(UIApplication app, JObject payload)
        {
            var doc = RequireDoc(app);
            var items = (payload["notes"] as JArray) ?? new JArray();
            var ids = new List<long>();
            var problems = new JArray();
            List<string> warnings;
            InTransaction(doc, "RevitIntelligentChat: text notes", () =>
            {
                foreach (JObject item in items)
                {
                    try
                    {
                        var view = doc.GetElement(MakeId((long)item["viewId"])) as View;
                        if (view == null) { problems.Add(new JObject { ["reason"] = "view not found" }); continue; }
                        var point = PointForView(view, item["point"]);
                        var note = TextNote.Create(doc, view.Id, point, (string)item["text"], MakeId((long)item["textTypeId"]));
                        if (note != null) ids.Add(IdValue(note.Id));
                        else problems.Add(new JObject { ["reason"] = "Revit did not create the note" });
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
            if (lines.Count == 0) throw new ToolFailure("No lines (lines) specified.");
            var payloadItems = new JArray();
            var preview = new List<string>();
            foreach (var item in lines)
            {
                var view = ResolveView(doc, item);
                if (view == null) throw new ToolFailure("Could not determine the view for the line.");
                var points = item["points"] as JArray;
                if (points == null || points.Count < 2) throw new ToolFailure("A line must have at least two points (points, mm).");
                foreach (var p in points) PointForView(view, p);
                var closed = Bool(item, "closed", false);
                payloadItems.Add(new JObject
                {
                    ["viewId"] = IdValue(view.Id),
                    ["points"] = points.DeepClone(),
                    ["closed"] = closed,
                });
                preview.Add("Line with " + points.Count + " points" + (closed ? " (closed)" : "") + " in view «" + view.Name + "»");
            }
            return Plan("Create detail lines: " + payloadItems.Count, preview.Take(20), new JObject { ["lines"] = payloadItems });
        }

        private JObject ApplyCreateDetailLines(UIApplication app, JObject payload)
        {
            var doc = RequireDoc(app);
            var items = (payload["lines"] as JArray) ?? new JArray();
            var ids = new List<long>();
            var problems = new JArray();
            List<string> warnings;
            InTransaction(doc, "RevitIntelligentChat: detail lines", () =>
            {
                foreach (JObject item in items)
                {
                    try
                    {
                        var view = doc.GetElement(MakeId((long)item["viewId"])) as View;
                        if (view == null) { problems.Add(new JObject { ["reason"] = "view not found" }); continue; }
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
            if (regions.Count == 0) throw new ToolFailure("No regions (regions) specified.");
            var payloadItems = new JArray();
            var preview = new List<string>();
            foreach (var item in regions)
            {
                var view = ResolveView(doc, item);
                if (view == null) throw new ToolFailure("Could not determine the view for the region.");
                var points = item["points"] as JArray;
                if (points == null || points.Count < 3) throw new ToolFailure("A filled region requires at least three points (points, mm).");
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
                if (type == null) throw new ToolFailure("The project has no filled region types (FilledRegionType).");
                payloadItems.Add(new JObject
                {
                    ["viewId"] = IdValue(view.Id),
                    ["points"] = points.DeepClone(),
                    ["typeId"] = IdValue(type.Id),
                    ["masking"] = masking,
                });
                preview.Add((masking ? "Masking region" : "Filled region") + " with " + points.Count + " points, type «" + type.Name + "» in view «" + view.Name + "»");
            }
            return Plan("Create filled regions: " + payloadItems.Count, preview.Take(20), new JObject { ["regions"] = payloadItems });
        }

        private JObject ApplyCreateFilledRegions(UIApplication app, JObject payload)
        {
            var doc = RequireDoc(app);
            var items = (payload["regions"] as JArray) ?? new JArray();
            var ids = new List<long>();
            var problems = new JArray();
            List<string> warnings;
            InTransaction(doc, "RevitIntelligentChat: filled regions", () =>
            {
                foreach (JObject item in items)
                {
                    try
                    {
                        var view = doc.GetElement(MakeId((long)item["viewId"])) as View;
                        if (view == null) { problems.Add(new JObject { ["reason"] = "view not found" }); continue; }
                        var points = ((JArray)item["points"]).Select(t => PointForView(view, t)).ToList();
                        var curves = new List<Curve>();
                        for (var i = 0; i < points.Count; i++)
                        {
                            var a = points[i];
                            var b = points[(i + 1) % points.Count];
                            if (!a.IsAlmostEqualTo(b))
                                curves.Add(Line.CreateBound(a, b));
                        }
                        if (curves.Count < 3) { problems.Add(new JObject { ["reason"] = "degenerate outline" }); continue; }
                        var loop = CurveLoop.Create(curves);
                        var region = FilledRegion.Create(doc, MakeId((long)item["typeId"]), view.Id, new List<CurveLoop> { loop });
                        if (region != null) ids.Add(IdValue(region.Id));
                        else problems.Add(new JObject { ["reason"] = "Revit did not create the region (the outline intersects itself or extends beyond the view)" });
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

        private static Reference BestFaceReference(GeometryElement geometry, View view, XYZ dimensionDirection = null)
        {
            if (geometry == null)
                return null;
            // Vertical faces (horizontal normal) are the sides of walls; in a plan view these are the faces
            // the dimension is built to. Top/bottom faces (normal along Z) produce invalid references on regeneration.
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
                        // A plan view needs vertical faces (normal perpendicular to UpDirection): the long sides of walls.
                        var vertical = normal != null && Math.Abs(normal.DotProduct(up)) < 0.5;
                        var aligned = 0.0;
                        if (dimensionDirection != null && normal != null && dimensionDirection.GetLength() > 1e-6)
                            aligned = Math.Abs(normal.DotProduct(dimensionDirection.Normalize())) * 1e5;
                        var score = (vertical ? 1e6 : 0) + aligned + area;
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
                        var nestedRef = BestFaceReference(nested, view, dimensionDirection);
                        if (nestedRef != null && fallback == null)
                            fallback = nestedRef;
                    }
                }
            }
            return best ?? fallback;
        }

        private static Reference FamilyInstanceDimensionReference(Element element, XYZ dimensionDirection)
        {
            var instance = element as FamilyInstance;
            if (instance == null)
                return null;
            var types = new List<FamilyInstanceReferenceType>();
            if (dimensionDirection == null || dimensionDirection.GetLength() < 1e-6)
            {
                types.Add(FamilyInstanceReferenceType.StrongReference);
                types.Add(FamilyInstanceReferenceType.CenterLeftRight);
                types.Add(FamilyInstanceReferenceType.CenterFrontBack);
                types.Add(FamilyInstanceReferenceType.CenterElevation);
            }
            else
            {
                var local = dimensionDirection;
                try { local = instance.GetTransform().Inverse.OfVector(dimensionDirection); } catch (Exception) { }
                var ax = Math.Abs(local.X);
                var ay = Math.Abs(local.Y);
                var az = Math.Abs(local.Z);
                if (ax >= ay && ax >= az)
                {
                    types.Add(FamilyInstanceReferenceType.CenterLeftRight);
                    types.Add(FamilyInstanceReferenceType.StrongReference);
                    types.Add(FamilyInstanceReferenceType.Left);
                    types.Add(FamilyInstanceReferenceType.Right);
                }
                else if (ay >= ax && ay >= az)
                {
                    types.Add(FamilyInstanceReferenceType.CenterFrontBack);
                    types.Add(FamilyInstanceReferenceType.StrongReference);
                    types.Add(FamilyInstanceReferenceType.Front);
                    types.Add(FamilyInstanceReferenceType.Back);
                }
                else
                {
                    types.Add(FamilyInstanceReferenceType.CenterElevation);
                    types.Add(FamilyInstanceReferenceType.StrongReference);
                    types.Add(FamilyInstanceReferenceType.Top);
                    types.Add(FamilyInstanceReferenceType.Bottom);
                }
            }
            foreach (var type in types.Distinct())
            {
                try
                {
                    var refs = instance.GetReferences(type);
                    if (refs == null) continue;
                    foreach (Reference reference in refs)
                        if (reference != null) return reference;
                }
                catch (Exception)
                {
                }
            }
            return null;
        }

        private static Reference GetDimensionReference(Element element, View view, XYZ dimensionDirection = null)
        {
            // Family instances expose dimensionable center/side reference planes; raw face references from
            // nested symbol geometry point to the family symbol rather than the placed instance.
            var familyReference = FamilyInstanceDimensionReference(element, dimensionDirection);
            if (familyReference != null)
                return familyReference;
            // Face references obtained with Options.View are view-bound and remain valid when the view changes;
            // the variant without a view is a fallback (e.g., if the view does not provide element geometry).
            var attempts = new List<Options>
            {
                new Options { View = view, ComputeReferences = true },
                new Options { ComputeReferences = true },
            };
            foreach (var options in attempts)
            {
                try
                {
                    var reference = BestFaceReference(element.get_Geometry(options), view, dimensionDirection);
                    if (reference != null)
                    {
                        if (element is FamilyInstance && reference.ElementId != null && !reference.ElementId.Equals(element.Id))
                            return null;
                        return reference;
                    }
                }
                catch (Exception)
                {
                }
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
            if (dimensions.Count == 0) throw new ToolFailure("No dimensions (dimensions) specified.");
            var payloadItems = new JArray();
            var lines = new List<string>();
            foreach (var item in dimensions)
            {
                var view = ResolveView(doc, item);
                if (view == null) throw new ToolFailure("Could not determine the view for the dimension.");
                var elementIds = Ids(item, "elementIds");
                if (elementIds.Count < 2) throw new ToolFailure("A dimension requires at least two elements in elementIds.");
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
                    if (dimType == null) throw new ToolFailure("Dimension type «" + dimTypeName + "» not found.");
                    entry["dimensionTypeId"] = IdValue(dimType.Id);
                }
                var axis = Str(item, "axis");
                if (!string.IsNullOrWhiteSpace(axis))
                {
                    axis = axis.Trim().ToLowerInvariant();
                    if (axis != "x" && axis != "y") throw new ToolFailure("Dimension axis must be x or y.");
                    entry["axis"] = axis;
                }
                payloadItems.Add(entry);
                lines.Add("Dimension in view «" + view.Name + "» between: " + string.Join(", ", elements.Take(5).Select(e => "#" + IdValue(e.Id))));
            }
            return Plan("Create dimensions: " + payloadItems.Count, lines.Take(20), new JObject { ["dimensions"] = payloadItems });
        }

        private JObject ApplyCreateDimensions(UIApplication app, JObject payload)
        {
            var doc = RequireDoc(app);
            var items = (payload["dimensions"] as JArray) ?? new JArray();
            var ids = new List<long>();
            var problems = new JArray();
            List<string> warnings;
            InTransaction(doc, "RevitIntelligentChat: dimensions", () =>
            {
                foreach (JObject item in items)
                {
                    try
                    {
                        var view = doc.GetElement(MakeId((long)item["viewId"])) as View;
                        if (view == null) { problems.Add(new JObject { ["reason"] = "view not found" }); continue; }
                        var dimElements = new List<Element>();
                        foreach (var id in Ids(item, "elementIds"))
                        {
                            var element = doc.GetElement(MakeId(id));
                            if (element != null) dimElements.Add(element);
                        }
                        if (dimElements.Count < 2)
                        {
                            problems.Add(new JObject { ["reason"] = "fewer than two elements were found for the dimension" });
                            continue;
                        }
                        var centers = dimElements.Select(ElementCenter).ToList();
                        var firstCenter = centers[0];
                        var lastCenter = centers[centers.Count - 1];
                        XYZ direction = null;
                        var axis = item["axis"] != null ? ((string)item["axis"]).Trim().ToLowerInvariant() : "";
                        if (axis == "x")
                            direction = view.RightDirection.Normalize();
                        else if (axis == "y")
                            direction = view.UpDirection.Normalize();
                        else if (view is ViewPlan && dimElements.Count == 2)
                        {
                            // For two parallel walls dimension the distance across them, not the diagonal between wall centers.
                            var wallA = dimElements[0] as Wall;
                            var wallB = dimElements[1] as Wall;
                            var lineA = wallA != null ? (wallA.Location as LocationCurve)?.Curve as Line : null;
                            var lineB = wallB != null ? (wallB.Location as LocationCurve)?.Curve as Line : null;
                            if (lineA != null && lineB != null)
                            {
                                var dirA = (lineA.GetEndPoint(1) - lineA.GetEndPoint(0)).Normalize();
                                var dirB = (lineB.GetEndPoint(1) - lineB.GetEndPoint(0)).Normalize();
                                if (Math.Abs(dirA.DotProduct(dirB)) > 0.99)
                                {
                                    var perp = dirA.CrossProduct(view.UpDirection);
                                    if (perp.GetLength() > 1e-6)
                                    {
                                        perp = perp - view.ViewDirection * perp.DotProduct(view.ViewDirection);
                                        if (perp.GetLength() > 1e-6)
                                            direction = perp.Normalize();
                                    }
                                }
                            }
                        }
                        if (direction == null)
                        {
                            var centerDelta = lastCenter - firstCenter;
                            if (centerDelta.GetLength() < 1e-6)
                            {
                                problems.Add(new JObject { ["reason"] = "elements are at the same point" });
                                continue;
                            }
                            direction = centerDelta.Normalize();
                        }
                        var refs = new ReferenceArray();
                        foreach (var element in dimElements)
                        {
                            var reference = GetDimensionReference(element, view, direction);
                            if (reference == null)
                            {
                                problems.Add(new JObject { ["elementId"] = IdValue(element.Id), ["reason"] = "no geometry reference for the dimension" });
                                continue;
                            }
                            refs.Append(reference);
                        }
                        if (refs.Size < 2)
                        {
                            problems.Add(new JObject { ["reason"] = "fewer than two usable references for the dimension" });
                            continue;
                        }
                        XYZ linePoint;
                        if (item["linePoint"] != null)
                            linePoint = ToXyz(item["linePoint"]);
                        else
                        {
                            // Offset the dimension line in the view plane perpendicular to the direction between the elements.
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
                        if (startOnLine.IsAlmostEqualTo(endOnLine)) { problems.Add(new JObject { ["reason"] = "zero-length dimension line" }); continue; }
                        var dim = doc.Create.NewDimension(view, Line.CreateBound(startOnLine, endOnLine), refs);
                        if (dim == null) { problems.Add(new JObject { ["reason"] = "Revit did not create the dimension" }); continue; }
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
                throw new ToolFailure("action must be create, add_to_sheets, or remove_from_sheets.");
            var payload = new JObject { ["action"] = action };
            var lines = new List<string>();
            if (action == "create")
            {
                payload["description"] = Str(args, "description", "") ?? "";
                payload["issuedBy"] = Str(args, "issuedBy", "") ?? "";
                payload["issuedTo"] = Str(args, "issuedTo", "") ?? "";
                payload["date"] = Str(args, "date", "") ?? "";
                lines.Add("Create revision: " + ((string)payload["description"]).Trim() + (string.IsNullOrEmpty((string)payload["date"]) ? "" : ", date " + payload["date"]));
                var sheetIds = Ids(args, "sheetIds");
                if (sheetIds.Count > 0)
                {
                    payload["sheetIds"] = ToJArray(sheetIds);
                    lines.Add("Add to sheets: " + string.Join(", ", sheetIds));
                }
            }
            else
            {
                var revisionId = OptLong(args, "revisionId");
                if (!revisionId.HasValue) throw new ToolFailure("revisionId not specified.");
                var revision = doc.GetElement(MakeId(revisionId.Value)) as Revision;
                if (revision == null) throw new ToolFailure("Revision with id " + revisionId.Value + " not found.");
                var sheetIds = RequiredIds(args, "sheetIds");
                var sheets = sheetIds.Select(id => doc.GetElement(MakeId(id)) as ViewSheet).Where(s => s != null).ToList();
                if (sheets.Count == 0) throw new ToolFailure("Sheets not found.");
                payload["revisionId"] = revisionId.Value;
                payload["sheetIds"] = ToJArray(sheets.Select(s => IdValue(s.Id)));
                lines.Add((action == "add_to_sheets" ? "Add" : "Remove") + " revision «" + (revision.RevisionNumber ?? "") + " " + (revision.Description ?? "") + "» " +
                    (action == "add_to_sheets" ? "to sheets: " : "from sheets: ") + string.Join(", ", sheets.Select(s => s.SheetNumber + " " + s.Name)));
            }
            return Plan("Revisions", lines, payload);
        }

        private JObject ApplyManageRevisions(UIApplication app, JObject payload)
        {
            var doc = RequireDoc(app);
            var action = (string)payload["action"];
            List<string> warnings;
            var result = new JObject { ["applied"] = true, ["action"] = action };
            InTransaction(doc, "RevitIntelligentChat: revisions", () =>
            {
                Revision revision;
                if (action == "create")
                {
                    revision = Revision.Create(doc);
                    if (revision == null) throw new ToolFailure("Revit did not create the revision.");
                    if (!string.IsNullOrEmpty((string)payload["description"])) revision.Description = (string)payload["description"];
                    if (!string.IsNullOrEmpty((string)payload["issuedBy"])) revision.IssuedBy = (string)payload["issuedBy"];
                    if (!string.IsNullOrEmpty((string)payload["issuedTo"])) revision.IssuedTo = (string)payload["issuedTo"];
                    if (!string.IsNullOrEmpty((string)payload["date"])) revision.RevisionDate = (string)payload["date"];
                    result["revisionId"] = IdValue(revision.Id);
                }
                else
                {
                    revision = doc.GetElement(MakeId((long)payload["revisionId"])) as Revision;
                    if (revision == null) throw new ToolFailure("Revision not found.");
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
