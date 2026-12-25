using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using NetIntelligentChat.Core.Tools;
using Newtonsoft.Json.Linq;
using RevitIntelligentChat.Core.Revit;
using static RevitIntelligentChat.Plugin.Revit.RevitHelpers;
using Box = RevitIntelligentChat.Core.Revit.TagLayout.Box;
using Obstacle = RevitIntelligentChat.Core.Revit.TagLayout.Obstacle;

namespace RevitIntelligentChat.Plugin.Revit
{
    internal sealed partial class RevitGateway
    {
        private sealed class TagPlane
        {
            private readonly XYZ _origin, _right, _up;
            private readonly double _mmPerFoot;
            internal readonly Box? Crop;

            internal TagPlane(View view)
            {
                _origin = view.Origin;
                _right = view.RightDirection;
                _up = view.UpDirection;
                _mmPerFoot = MmPerFoot / view.Scale;
                if (view.CropBoxActive)
                {
                    if (view is ViewPlan)
                    {
                        using var region = view.GetCropRegionShapeManager();
                        if (region.ShapeSet || region.Split)
                            throw new ToolFailure("Auto layout requires a rectangular, unsplit crop.");
                    }
                    Crop = Project(view.CropBox ?? throw new ToolFailure("Cannot determine the crop bounds."));
                }
            }

            internal Box Measure(BoundingBoxXYZ box, Func<(double, double)?> alignedProbe)
            {
                var projected = Project(box);
                if (!box.Transform.IsIdentity) return projected;
                var size = (box.Max - box.Min) * _mmPerFoot;
                return TagLayout.LabelBounds(projected, new[] { _right.X, _right.Y, _right.Z },
                    new[] { _up.X, _up.Y, _up.Z }, new[] { size.X, size.Y, size.Z }, alignedProbe);
            }

            internal Box? Measure(BoundingBoxXYZ box, double angle)
            {
                var projected = Project(box);
                if (!box.Transform.IsIdentity) return projected;
                var size = (box.Max - box.Min) * _mmPerFoot;
                return TagLayout.TurnedLabelBounds(projected, new[] { _right.X, _right.Y, _right.Z },
                    new[] { _up.X, _up.Y, _up.Z }, new[] { size.X, size.Y, size.Z }, angle);
            }

            internal (double X, double Y) Project(XYZ point)
            {
                var d = point - _origin;
                return (d.DotProduct(_right) * _mmPerFoot, d.DotProduct(_up) * _mmPerFoot);
            }

            internal XYZ Shift(XYZ point, double dx, double dy) =>
                point + _right * (dx / _mmPerFoot) + _up * (dy / _mmPerFoot);

            private static IEnumerable<XYZ> Corners(BoundingBoxXYZ box)
            {
                for (int i = 0; i < 8; i++)
                    yield return box.Transform.OfPoint(new XYZ(
                        (i & 1) == 0 ? box.Min.X : box.Max.X,
                        (i & 2) == 0 ? box.Min.Y : box.Max.Y,
                        (i & 4) == 0 ? box.Min.Z : box.Max.Z));
            }

            // A missing model box alone does not prove an empty member. Only a
            // leaf family instance whose complete geometry can be read and contains
            // no primitives may be skipped. Nested curtain walls, unfamiliar
            // geometry and incomplete reads keep the conservative host bounds.
            private static bool IsEmptyCurtainMember(Element member, Action checkBudget)
            {
                if (!(member is FamilyInstance instance) || instance.GetSubComponentIds().Count != 0)
                    return false;
                using var options = new Options
                {
                    DetailLevel = ViewDetailLevel.Fine,
                    IncludeNonVisibleObjects = true
                };
                int objects = 0;
                bool IsEmpty(GeometryElement geometry, int depth)
                {
                    checkBudget?.Invoke();
                    if (geometry == null || depth > 16) return false;
                    foreach (GeometryObject obj in geometry)
                    {
                        checkBudget?.Invoke();
                        if (++objects > 512) return false;
                        if (obj is Solid solid && solid.Faces.Size == 0 && solid.Edges.Size == 0) continue;
                        if (obj is GeometryInstance nested && IsEmpty(nested.GetInstanceGeometry(), depth + 1)) continue;
                        return false;
                    }
                    return true;
                }
                return IsEmpty(member.get_Geometry(options), 0);
            }

            // Recover an enclosing rectangle along a straight element's projected axis.
            // Use actual solid edges, not a second projection of the world-aligned box.
            // Unsupported, curved or incomplete geometry deliberately keeps the old bound.
            internal Obstacle ModelObstacle(Element element, View view, Box fallback, out bool refined, out bool fromModel, Action checkBudget = null)
            {
                refined = false;
                fromModel = false;
                var axis = element.Location is LocationCurve location ? location.Curve as Line : null;
                if (axis == null || !axis.IsBound) return new Obstacle(fallback);
                var p0 = Project(axis.GetEndPoint(0));
                var p1 = Project(axis.GetEndPoint(1));
                double dx = p1.X - p0.X, dy = p1.Y - p0.Y;
                double length = Math.Sqrt(dx * dx + dy * dy);
                if (!(length > 0.01)) return new Obstacle(fallback);
                double u = dx / length, v = dy / length;
                // No second projection inflation when both the view and the run align with model axes.
                bool AxisAligned(XYZ direction) =>
                    Math.Max(Math.Abs(direction.X), Math.Max(Math.Abs(direction.Y), Math.Abs(direction.Z))) > 0.999999;
                if (AxisAligned(_right) && AxisAligned(_up) && Math.Max(Math.Abs(u), Math.Abs(v)) > 0.999999)
                    return new Obstacle(fallback);

                TagLayout.GeometryStatus Measure(TagLayout.ModelObstacleBounds bounds, Options options)
                {
                    int edges = 0;
                    var along = _right * bounds.U + _up * bounds.V;
                    var across = _right * -bounds.V + _up * bounds.U;
                    void Include(XYZ point, double rx = 0, double ry = 0)
                    {
                        var p = Project(point);
                        bounds.Include(p.X, p.Y, rx, ry);
                    }
                    bool CurveBounds(Curve curve)
                    {
                        if (++edges > 512) return false;
                        if (curve is Line line && line.IsBound)
                        {
                            Include(line.GetEndPoint(0)); Include(line.GetEndPoint(1));
                            return true;
                        }
                        if (curve is Arc arc)
                        {
                            // Full circle is an upper bound even if this is a trimmed arc.
                            double Extent(XYZ dir) => arc.Radius * _mmPerFoot *
                                Math.Sqrt(Math.Pow(arc.XDirection.DotProduct(dir), 2) + Math.Pow(arc.YDirection.DotProduct(dir), 2));
                            Include(arc.Center, Extent(along), Extent(across));
                            return true;
                        }
                        return false;
                    }

                    var objects = element.get_Geometry(options);
                    if (objects == null) return TagLayout.GeometryStatus.NoSolid;
                    BoundingBoxXYZ modelBox = null;
                    bool solidFound = false;
                    foreach (GeometryObject obj in objects)
                    {
                        if (obj is Solid solid)
                        {
                            if (solid.Faces.Size == 0) continue;
                            solidFound = true;
                            foreach (Face face in solid.Faces)
                            {
                                if (face is PlanarFace) continue;
                                if (!(face is CylindricalFace cylinder)) return TagLayout.GeometryStatus.Unsupported;
                                // Bound the complete cylinder using its radius and a conservative axial
                                // interval from the full model box. This also covers trimmed side faces.
                                modelBox = modelBox ?? element.get_BoundingBox(null);
                                if (modelBox == null) return TagLayout.GeometryStatus.Unsupported;
                                var direction = cylinder.Axis.Normalize();
                                var origin = cylinder.Origin;
                                var limits = Corners(modelBox).Select(p => (p - origin).DotProduct(direction)).ToArray();
                                var radius0 = cylinder.get_Radius(0);
                                var radius1 = cylinder.get_Radius(1);
                                double Radial(XYZ dir) => _mmPerFoot *
                                    Math.Sqrt(Math.Pow(radius0.DotProduct(dir), 2) + Math.Pow(radius1.DotProduct(dir), 2));
                                var rx = Radial(along); var ry = Radial(across);
                                Include(origin + direction * limits.Min(), rx, ry);
                                Include(origin + direction * limits.Max(), rx, ry);
                            }
                            foreach (Edge edge in solid.Edges)
                                if (!CurveBounds(edge.AsCurve())) return TagLayout.GeometryStatus.Unsupported;
                        }
                        else if (obj is Curve curve)
                        {
                            if (!CurveBounds(curve)) return TagLayout.GeometryStatus.Unsupported;
                        }
                        else return TagLayout.GeometryStatus.Unsupported;
                    }
                    return solidFound ? TagLayout.GeometryStatus.Complete : TagLayout.GeometryStatus.NoSolid;
                }

                try
                {
                    var curtain = (element as Wall)?.CurtainGrid;
                    // In 3D the wall can project edge-on or have an uncertain
                    // visible assembly extent. Keep the conservative host bound.
                    if (curtain != null && !(view is ViewPlan)) return new Obstacle(fallback);
                    Func<TagLayout.ModelObstacleBounds, TagLayout.GeometryStatus> measureModel = null;
                    if (element is Wall)
                    {
                        // A clipped wall may return only empty solids for Options.View.
                        // Query its complete solid before falling back to an inflated
                        // world-aligned box. No transaction, visibility change or
                        // guessed nominal width is needed, including at wall joins.
                        measureModel = bounds =>
                        {
                            using var options = new Options { DetailLevel = ViewDetailLevel.Fine };
                            var status = Measure(bounds, options);
                            if (curtain == null || status == TagLayout.GeometryStatus.Unsupported) return status;
                            // Curtain walls often report empty solids even with no
                            // View. Resolve the actual members through the curtain
                            // grid, including panels (possibly doors or nested
                            // curtain walls) and mullions. Use each member's full
                            // model bounding box, not just its visible solid.
                            return TagLayout.MeasureCurtainMembers(bounds, view is ViewPlan,
                                curtain.GetPanelIds().Select(IdValue), curtain.GetMullionIds().Select(IdValue),
                                id =>
                                {
                                    var member = element.Document.GetElement(MakeId(id));
                                    if (member == null || !member.IsValidObject || member is RevitLinkInstance) return null;
                                    var box = member.get_BoundingBox(null);
                                    if (box == null)
                                        return IsEmptyCurtainMember(member, checkBudget)
                                            ? Array.Empty<(double X, double Y)>() : null;
                                    if (!box.Enabled ||
                                        box.Min.X > box.Max.X || box.Min.Y > box.Max.Y || box.Min.Z > box.Max.Z)
                                        return null;
                                    return Corners(box).Select(Project).ToArray();
                                }, checkBudget);
                        };
                    }
                    using var viewOptions = new Options { View = view };
                    return TagLayout.BuildModelObstacle(fallback, dx, dy, bounds =>
                    {
                        var status = Measure(bounds, viewOptions);
                        // Even if a curtain host has some geometry, its member
                        // set must be measured before refining the enclosure.
                        return curtain != null && status == TagLayout.GeometryStatus.Complete
                            ? TagLayout.GeometryStatus.NoSolid : status;
                    },
                        measureModel, out refined, out fromModel);
                }
                catch (Exception ex) when (IsTagError(ex))
                {
                    return new Obstacle(fallback);
                }
            }

            internal Box Project(BoundingBoxXYZ box)
            {
                var min = box.Min;
                var max = box.Max;
                var transform = box.Transform;
                double left = double.MaxValue, bottom = double.MaxValue;
                double right = double.MinValue, top = double.MinValue;
                for (int i = 0; i < 8; i++)
                {
                    var corner = new XYZ((i & 1) == 0 ? min.X : max.X,
                        (i & 2) == 0 ? min.Y : max.Y, (i & 4) == 0 ? min.Z : max.Z);
                    var p = Project(transform.OfPoint(corner));
                    left = Math.Min(left, p.X);
                    right = Math.Max(right, p.X);
                    bottom = Math.Min(bottom, p.Y);
                    top = Math.Max(top, p.Y);
                }
                return new Box(left, bottom, right, top);
            }
        }

        private static readonly HashSet<long> TagObstacles = new HashSet<long>
        {
            (long)BuiltInCategory.OST_Walls, (long)BuiltInCategory.OST_Columns,
            (long)BuiltInCategory.OST_StructuralColumns, (long)BuiltInCategory.OST_StructuralFraming,
            (long)BuiltInCategory.OST_DuctCurves, (long)BuiltInCategory.OST_DuctFitting,
            (long)BuiltInCategory.OST_DuctAccessory, (long)BuiltInCategory.OST_DuctTerminal,
            (long)BuiltInCategory.OST_MechanicalEquipment, (long)BuiltInCategory.OST_PipeCurves
        };

        private static bool IsTagError(Exception ex) =>
            !(ex is Autodesk.Revit.Exceptions.RegenerationFailedException) &&
            (ex is Autodesk.Revit.Exceptions.ArgumentException || ex is Autodesk.Revit.Exceptions.InvalidOperationException ||
             ex is Autodesk.Revit.Exceptions.InternalException || ex is InvalidOperationException ||
             ex is ArgumentException || ex is ToolFailure);

        // Only the individual API operations are recoverable. A failed regeneration or
        // transaction boundary must abort the enclosing transaction.
        private static bool TryTag(Document doc, Action action, Action<string> skip)
        {
            using var sub = new SubTransaction(doc);
            if (sub.Start() != TransactionStatus.Started) throw new ToolFailure("Could not start tag operation.");
            try { action(); }
            catch (Exception ex) when (IsTagError(ex))
            {
                if (sub.RollBack() != TransactionStatus.RolledBack)
                    throw new ToolFailure("Could not roll back tag operation.");
                skip(ex.Message);
                return false;
            }
            if (sub.Commit() != TransactionStatus.Committed) throw new ToolFailure("Could not commit tag operation.");
            return true;
        }

        private static XYZ TagAnchor(View view, Element element, BoundingBoxXYZ box)
        {
            var point = element.Location is LocationCurve line && line.Curve.IsBound
                ? line.Curve.Evaluate(0.5, true) : (element.Location as LocationPoint)?.Point ?? box.Transform.OfPoint((box.Min + box.Max) / 2);
            if (view is ViewPlan plan && plan.GenLevel != null)
                return new XYZ(point.X, point.Y, plan.GenLevel.ProjectElevation);
            var normal = view.ViewDirection;
            return point - normal * (point - view.Origin).DotProduct(normal);
        }

        private static RevitWritePlan PrepareAutoTags(Document doc, JObject args, HashSet<long> failed = null)
        {
            if (args["tags"] != null || args["categories"] != null || args["tagTypeName"] != null ||
                !Bool(args, "onlyUntagged", true))
                throw new ToolFailure("autoLayout uses elementIds and tagTypeId only. It always skips existing tags in this view.");
            var ids = Ids(args, "elementIds");
            if (ids.Count == 0 || ids.Count > 24)
                throw new ToolFailure("For autoLayout, specify 1–24 distinct elementIds per call.");
            var typeId = OptLong(args, "tagTypeId") ?? throw new ToolFailure("autoLayout requires a loaded tagTypeId.");
            if (!(doc.GetElement(MakeId(typeId)) is FamilySymbol symbol) || symbol.Category?.IsTagCategory != true)
                throw new ToolFailure("tagTypeId must identify a loaded tag family type.");
            var view = ResolveView(doc, args);
            if (view == null || view.IsTemplate || view.Scale <= 0 ||
                (!(view is ViewPlan) && !(view is View3D { IsPerspective: false, IsLocked: true })))
                throw new ToolFailure("Use a plan or a locked orthographic 3D view for autoLayout.");

            // Revit API measurement is the slow part (creating/regenerating 24 trial tags
            // can take several seconds). Give it its own safety deadline; the solver gets
            // a fresh, independent time budget and is not charged for API calls.
            var preparationTimer = Stopwatch.StartNew();
            void CheckPreparationBudget()
            {
                if (preparationTimer.ElapsedMilliseconds > 60000)
                    throw new TimeoutException("Tag obstacle scan or measurement exceeded 60 seconds. Use a smaller view or selection.");
            }

            var plane = new TagPlane(view);
            var geometry = new List<Obstacle>();
            var annotations = new List<Box>();
            var visible = new Dictionary<long, XYZ>();
            var tagged = new HashSet<long>();
            var requested = new HashSet<long>(ids);
            var problems = new JArray();
            void Skip(long id, string reason) => problems.Add(new JObject { ["elementId"] = id, ["reason"] = reason });

            var rejected = new Dictionary<long, string>();
            void Failed(long id, string reason)
            {
                failed?.Add(id);
                Skip(id, reason);
            }
            foreach (var id in ids)
            {
                try
                {
                    var host = doc.GetElement(MakeId(id));
                    if (host == null) rejected[id] = "element not found";
                    else if (host is ElementType) rejected[id] = "element type, expected an instance";
                    else if (host.ViewSpecific) rejected[id] = "view-specific element";
                    else if (host is RevitLinkInstance) rejected[id] = "linked model instance";
                    else if (host.Category?.CategoryType != CategoryType.Model) rejected[id] = "not a model element";
                }
                catch (Exception ex) when (IsTagError(ex))
                {
                    failed?.Add(id);
                    rejected[id] = ex.Message;
                }
            }

            // Enumerate the view once. Never continue with a truncated obstacle list.
            int scanned = 0, refinedObstacles = 0, fullModelObstacles = 0;
            foreach (var element in new FilteredElementCollector(doc, view.Id).WhereElementIsNotElementType())
            {
                CheckPreparationBudget();
                if (++scanned > 20000 || geometry.Count + annotations.Count >= 5000)
                    throw new ToolFailure("Too many elements for autoLayout. Use a smaller view or detail.");
                if (element is IndependentTag existing)
                {
#if REVIT2022_OR_LATER
                    foreach (var host in existing.GetTaggedLocalElementIds()) tagged.Add(IdValue(host));
#else
                    var host = existing.TaggedLocalElementId;
                    if (host != null) tagged.Add(IdValue(host));
#endif
                }

                var id = IdValue(element.Id);
                var category = element.Category;
                bool target = requested.Contains(id) && !rejected.ContainsKey(id);
                bool annotation = element is IndependentTag || element is SpatialElementTag || element is TextNote || element is Dimension;
                if (!target && !annotation && (category == null || !TagObstacles.Contains(IdValue(category.Id)))) continue;
                try
                {
                    var box = element.get_BoundingBox(view);
                    if (box == null) continue;
                    var rect = plane.Project(box);
                    if (plane.Crop.HasValue && !plane.Crop.Value.Overlaps(rect)) continue;
                    if (annotation) annotations.Add(rect);
                    else
                    {
                        geometry.Add(plane.ModelObstacle(element, view, rect, out bool refined, out bool fromModel, CheckPreparationBudget));
                        CheckPreparationBudget();
                        if (refined) refinedObstacles++;
                        if (fromModel) fullModelObstacles++;
                    }
                    if (!target) continue;
                    var anchor = TagAnchor(view, element, box);
                    var p = plane.Project(anchor);
                    if (!plane.Crop.HasValue || plane.Crop.Value.Contains(p.X, p.Y)) visible.Add(id, anchor);
                    else rejected[id] = "anchor outside crop";
                }
                catch (Exception ex) when (target && IsTagError(ex))
                {
                    failed?.Add(id);
                    rejected[id] = ex.Message;
                }
            }

            var placements = new JArray();
            using (var tx = new Transaction(doc, "RevitIntelligentChat: measure tags"))
            {
                if (tx.Start() != TransactionStatus.Started) throw new ToolFailure("Could not start tag measurement.");
                try
                {
                    tx.SetFailureHandlingOptions(tx.GetFailureHandlingOptions().SetClearAfterRollback(true));
                    var trial = new Dictionary<long, (IndependentTag Tag, Box Bounds, string Text)>();
                    var labels = new List<TagLayout.Label>();
                    ViewPlan aligned = null;

                    // A diagonal plan cannot distinguish a wide tag from a tall one by its
                    // model extents alone. Measure a second copy in a temporary unrotated plan.
                    (double, double)? Probe(Element host, XYZ anchor, string text)
                    {
                        if (!(view is ViewPlan plan) || plan.GenLevel == null) return null;
                        (double, double)? result = null;
                        TryTag(doc, () =>
                        {
                            if (aligned == null || !aligned.IsValidObject)
                            {
                                aligned = ViewPlan.Create(doc, plan.GetTypeId(), plan.GenLevel.Id);
                                aligned.Scale = view.Scale;
                                doc.Regenerate();
                            }
                            if (aligned.Scale != view.Scale || Math.Abs(aligned.RightDirection.X) < 0.999999) return;
                            var copy = IndependentTag.Create(doc, symbol.Id, aligned.Id, new Reference(host),
                                false, TagOrientation.Horizontal, anchor);
                            doc.Regenerate();
                            var bounds = copy?.get_BoundingBox(aligned);
                            if (bounds == null || copy.TagText != text) return;
                            var rect = new TagPlane(aligned).Project(bounds);
                            result = (rect.Right - rect.Left, rect.Top - rect.Bottom);
                        }, _ => { }); // Missing probe: retain the enclosing rectangle.
                        return result;
                    }

                    foreach (var id in ids)
                    {
                        CheckPreparationBudget();
                        if (rejected.TryGetValue(id, out var reason)) { Skip(id, reason); continue; }
                        if (tagged.Contains(id)) { Skip(id, "already tagged in view"); continue; }
                        if (!visible.TryGetValue(id, out var anchor)) { Skip(id, "not visible in view"); continue; }
                        Element host = null;
                        IndependentTag tag = null;
                        BoundingBoxXYZ box = null;
                        string text = null;
                        if (!TryTag(doc, () =>
                        {
                            host = doc.GetElement(MakeId(id));
                            tag = IndependentTag.Create(doc, symbol.Id, view.Id, new Reference(host),
                                false, TagOrientation.Horizontal, anchor);
                            doc.Regenerate();
                            box = tag?.get_BoundingBox(view);
                            text = tag?.TagText;
                            if (box == null || string.IsNullOrWhiteSpace(text))
                                throw new ToolFailure("empty or unmeasurable tag");
                        }, error => Failed(id, error))) continue;
                        var rect = plane.Measure(box, () => Probe(host, anchor, text));
                        var p = plane.Project(anchor);
                        trial.Add(id, (tag, rect, text));
                        labels.Add(new TagLayout.Label(id, p.X, p.Y, rect.Right - rect.Left, rect.Top - rect.Bottom));
                    }
                    CheckPreparationBudget();
                    var searchTimer = Stopwatch.StartNew();
                    void CheckSearchBudget()
                    {
                        if (searchTimer.ElapsedMilliseconds > 4000)
                            throw new ToolFailure("Tag position search exceeded 4 seconds. Use a smaller selection or view.");
                    }
                    var moves = TagLayout.Plan(labels, plane.Crop, geometry, annotations, CheckSearchBudget);
                    // Trial positioning is Revit API work too, not part of the search.
                    preparationTimer.Restart();
                    foreach (var move in moves)
                    {
                        CheckPreparationBudget();
                        var id = move.Label.Id;
                        var (tag, original, text) = trial[id];
                        trial.Remove(id);
                        TryTag(doc, () =>
                        {
                            // The family insertion point need not be the centre of the printed label.
                            var head = plane.Shift(tag.TagHeadPosition, move.Bounds.Left - original.Left, move.Bounds.Bottom - original.Bottom);
                            var elbow = plane.Shift(visible[id], move.ElbowX - move.Label.X, move.ElbowY - move.Label.Y);
                            var entry = new JObject
                            {
                                ["elementId"] = id, ["host"] = doc.GetElement(MakeId(id)).UniqueId,
                                ["text"] = text, ["headPoint"] = PointJson(head),
                                ["leaderElbow"] = PointJson(elbow), ["leaderEnd"] = PointJson(visible[id])
                            };
                            PositionAutoTag(tag, entry);
                            doc.Regenerate();
                            VerifyAutoTag(tag, entry, plane);
                            placements.Add(entry);
                        }, error => Failed(id, error));
                    }
                    foreach (var id in trial.Keys.OrderBy(i => i)) Skip(id, "no clear position, review manually");
                    CheckPreparationBudget();
                }
                finally
                {
                    var status = tx.GetStatus();
                    if (status == TransactionStatus.Started) status = tx.RollBack();
                    if (status != TransactionStatus.RolledBack)
                        throw new ToolFailure("Revit did not roll back the tag measurement transaction.");
                }
            }

            var payload = new JObject
            {
                ["autoLayout"] = true, ["viewId"] = IdValue(view.Id), ["view"] = view.UniqueId,
                ["elementIds"] = ToJArray(ids), ["tagTypeId"] = typeId, ["type"] = symbol.UniqueId,
                ["viewName"] = view.Name, ["typeName"] = symbol.FamilyName + " / " + symbol.Name,
                ["scale"] = view.Scale, ["placements"] = placements, ["problems"] = problems
            };
            var lines = new List<string>
            {
                $"View #{IdValue(view.Id)} {view.Name}, 1:{view.Scale}. Type #{typeId} {symbol.FamilyName} / {symbol.Name}.",
                $"Create {placements.Count} horizontal tags with leaders. Skipped: {problems.Count}.",
                $"Model obstacles: {geometry.Count}; measured oriented outlines: {refinedObstacles} (full-model walls: {fullModelObstacles}); enclosing boxes: {geometry.Count - refinedObstacles}.",
                "Approximate bounds in this model only. Check linked backgrounds and final leaders visually."
            };
            foreach (JObject item in placements)
            {
                var head = (JObject)item["headPoint"];
                lines.Add(FormattableString.Invariant($"#{item["elementId"]} {item["text"]} at ({(double)head["x"]}, {(double)head["y"]}, {(double)head["z"]}) mm"));
            }
            foreach (JObject item in problems) lines.Add($"Skip #{item["elementId"]}: {item["reason"]}");
            return Plan("Auto layout tags: " + placements.Count, lines, payload,
                placements.Count == 0 ? string.Join("\n", lines) : null);
        }

        private static void PositionAutoTag(IndependentTag tag, JObject entry)
        {
            tag.TagHeadPosition = ToXyz(entry["headPoint"]);
            tag.HasLeader = true;
            tag.LeaderEndCondition = LeaderEndCondition.Free;
#if REVIT2022_OR_LATER
            var reference = tag.GetTaggedReferences().Single();
            tag.SetLeaderEnd(reference, ToXyz(entry["leaderEnd"]));
            tag.SetLeaderElbow(reference, ToXyz(entry["leaderElbow"]));
#else
            tag.LeaderEnd = ToXyz(entry["leaderEnd"]);
            tag.LeaderElbow = ToXyz(entry["leaderElbow"]);
#endif
        }

        // Revit may normalize depth along the view direction. Compare the printed positions.
        private static void VerifyAutoTag(IndependentTag tag, JObject entry, TagPlane plane)
        {
            bool Matches(XYZ actual, string key)
            {
                var point = plane.Project(actual);
                var expected = plane.Project(ToXyz(entry[key]));
                return Math.Abs(point.X - expected.X) <= 0.1 && Math.Abs(point.Y - expected.Y) <= 0.1;
            }
#if REVIT2022_OR_LATER
            var reference = tag.GetTaggedReferences().Single();
            var end = tag.GetLeaderEnd(reference);
#else
            var end = tag.LeaderEnd;
#endif
            if (tag.TagOrientation != TagOrientation.Horizontal || tag.TagText != (string)entry["text"] ||
                !Matches(tag.TagHeadPosition, "headPoint") || !Matches(end, "leaderEnd"))
                throw new ToolFailure("Revit changed the planned tag for element " + entry["elementId"] + ".");
        }

        private static JObject ApplyAutoTags(Document doc, JObject payload)
        {
            var failed = new HashSet<long>();
            var current = PrepareAutoTags(doc, payload, failed).Payload;
            if (!TagLayout.StillApproved(payload, current, failed))
                throw new ToolFailure("Tag layout changed after preview. Preview again before placing tags.");

            var created = new JArray();
            var placed = new JArray();
            var problems = (JArray)current["problems"];
            if (!current["placements"].Any())
                return new JObject
                {
                    ["applied"] = false, ["viewId"] = payload["viewId"], ["created"] = created,
                    ["placements"] = placed, ["problems"] = problems
                };
            var viewId = MakeId((long)payload["viewId"]);
            var typeId = MakeId((long)payload["tagTypeId"]);
            var plane = new TagPlane((View)doc.GetElement(viewId));
            InTransaction(doc, "RevitIntelligentChat: place tags with leaders", () =>
            {
                foreach (JObject item in current["placements"])
                {
                    var id = (long)item["elementId"];
                    TryTag(doc, () =>
                    {
                        var host = doc.GetElement(MakeId(id));
                        var tag = IndependentTag.Create(doc, typeId, viewId, new Reference(host),
                            false, TagOrientation.Horizontal, ToXyz(item["leaderEnd"]));
                        if (tag == null) throw new ToolFailure("Revit did not create the tag.");
                        doc.Regenerate();
                        PositionAutoTag(tag, item);
                        doc.Regenerate();
                        VerifyAutoTag(tag, item, plane);
                        created.Add(IdValue(tag.Id));
                        placed.Add(item);
                    }, reason => problems.Add(new JObject { ["elementId"] = id, ["reason"] = reason }));
                }
                return true;
            }, out var warnings);
            var result = new JObject
            {
                ["applied"] = created.Count > 0, ["viewId"] = payload["viewId"], ["created"] = created,
                ["placements"] = placed, ["problems"] = problems
            };
            AddWarnings(result, warnings);
            return result;
        }
    }
}
