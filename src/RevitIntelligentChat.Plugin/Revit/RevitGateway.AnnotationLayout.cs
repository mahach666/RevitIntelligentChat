using System;
using System.Diagnostics;
using System.Threading;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Newtonsoft.Json.Linq;
using NetIntelligentChat.Core.Tools;
using RevitIntelligentChat.Core.Revit;
using static RevitIntelligentChat.Plugin.Revit.RevitHelpers;
using Box = RevitIntelligentChat.Core.Revit.TagLayout.Box;
using P2 = RevitIntelligentChat.Core.Revit.AnnotationGeometry2D.Point;

namespace RevitIntelligentChat.Plugin.Revit
{
    internal sealed partial class RevitGateway
    {
        private sealed class AnnotationBox
        {
            public long Id;
            public int Segment;
            public string Kind;
            public double X0, Y0, X1, Y1;
            public bool Movable;
            public string Key => Id + ":" + Kind + ":" + Segment;
            public AnnotationBox Shift(double x, double y) => new AnnotationBox
            {
                Id = Id, Segment = Segment, Kind = Kind, Movable = Movable,
                X0 = X0 + x, X1 = X1 + x, Y0 = Y0 + y, Y1 = Y1 + y
            };
            public JObject Snapshot() => new JObject { ["id"] = Id, ["kind"] = Kind, ["segment"] = Segment,
                ["x0"] = X0, ["y0"] = Y0, ["x1"] = X1, ["y1"] = Y1, ["movable"] = Movable };
        }

        private static bool AnnotationOverlaps(AnnotationBox a, AnnotationBox b, double clearance)
        {
            return AnnotationGeometry2D.BoxesOverlap(a.X0, a.Y0, a.X1, a.Y1, b.X0, b.Y0, b.X1, b.Y1, clearance);
        }

        private static AnnotationBox AnnotationBoundingBox(Element element, View view)
        {
            var box = element.get_BoundingBox(view);
            if (box == null) return null;
            var corners = new List<XYZ>();
            foreach (var x in new[] { box.Min.X, box.Max.X })
            foreach (var y in new[] { box.Min.Y, box.Max.Y })
            foreach (var z in new[] { box.Min.Z, box.Max.Z }) corners.Add(box.Transform.OfPoint(new XYZ(x, y, z)));
            var xx = corners.Select(p => p.DotProduct(view.RightDirection)).ToList();
            var yy = corners.Select(p => p.DotProduct(view.UpDirection)).ToList();
            if (xx.Max() - xx.Min() < 1e-8 || yy.Max() - yy.Min() < 1e-8) return null;
            return new AnnotationBox { Id = IdValue(element.Id), X0 = xx.Min(), X1 = xx.Max(), Y0 = yy.Min(), Y1 = yy.Max() };
        }

        private static AnnotationBox DimensionTextBox(Dimension dimension, View view, int index, XYZ position, string value, bool movable)
        {
            var line = dimension.Curve as Line;
            if (line == null || position == null) return null;
            var size = dimension.DimensionType.get_Parameter(BuiltInParameter.TEXT_SIZE)?.AsDouble() ?? FromMm(2.5);
            if (size <= 0) size = FromMm(2.5);
            var scale = Math.Max(1, view.Scale);
            // Text glyph geometry is not exposed by the Revit dimension API. This is a conservative estimate.
            var width = size * scale * Math.Max(4, (value ?? "").Length * 1.1 + 2);
            var height = size * scale * 2.5;
            var direction = line.Direction;
            var dx = Math.Abs(direction.DotProduct(view.RightDirection));
            var dy = Math.Abs(direction.DotProduct(view.UpDirection));
            var halfX = (dx * width + dy * height) / 2;
            var halfY = (dy * width + dx * height) / 2;
            var cx = position.DotProduct(view.RightDirection); var cy = position.DotProduct(view.UpDirection);
            return new AnnotationBox { Id = IdValue(dimension.Id), Segment = index, Kind = "dimension", Movable = movable,
                X0 = cx - halfX, X1 = cx + halfX, Y0 = cy - halfY, Y1 = cy + halfY };
        }

        private static void AnnotationTagHead(Element element, out XYZ head, out string text, out double angle)
        {
            if (element is IndependentTag tag)
            {
                head = tag.TagHeadPosition; text = tag.TagText;
#if REVIT2022_OR_LATER
                angle = tag.RotationAngle;
#else
                angle = tag.TagOrientation == TagOrientation.Vertical ? Math.PI / 2 : 0;
#endif
            }
            else
            {
                var spatialTag = (SpatialElementTag)element;
                // When its leader is switched off, the tag returns into the element, but still reports the old head.
                head = (spatialTag.HasLeader ? null : spatialTag.Location as LocationPoint)?.Point ?? spatialTag.TagHeadPosition;
                text = spatialTag.TagText;
#if REVIT2022_OR_LATER
                angle = spatialTag.RotationAngle;
#else
                angle = spatialTag.TagOrientation == SpatialElementTagOrientation.Vertical ? Math.PI / 2 : 0;
#endif
            }
        }

        // The outline of each tag relative to its head position, in paper mm. The box of a tag with a leader covers
        // the leader too, so such a tag is measured on a temporary twin without one; the tag itself is not touched,
        // because in a workshared model that would check it out. A tag that is missing here keeps the estimated outline.
        private static Dictionary<long, Box> MeasureTagHeads(Document doc, View view, AnnotationBudget budget)
        {
            var heads = new Dictionary<long, Box>(); var withLeader = new List<Element>();
            var plane = new TagPlane(view);
            void Measure(Element tag, long id, string expectedText, double expectedAngle)
            {
                var box = tag.get_BoundingBox(view);
                AnnotationTagHead(tag, out var head, out var text, out var angle);
                if (box == null || head == null || text != expectedText || Math.Abs(angle - expectedAngle) > 1e-6) return;
                var outline = plane.Measure(box, angle);
                if (!outline.HasValue) return;
                var p = plane.Project(head);
                // Rounded, because the preview and the application measure separately and must agree.
                heads[id] = new Box(Math.Round(outline.Value.Left - p.X, 2), Math.Round(outline.Value.Bottom - p.Y, 2),
                    Math.Round(outline.Value.Right - p.X, 2), Math.Round(outline.Value.Top - p.Y, 2));
            }
            foreach (var element in new FilteredElementCollector(doc, view.Id).WhereElementIsNotElementType()
                .Where(e => e is IndependentTag || e is SpatialElementTag).Take(400))
            {
                budget.Check();
                try
                {
                    if ((element as IndependentTag)?.HasLeader ?? ((SpatialElementTag)element).HasLeader) { withLeader.Add(element); continue; }
                    AnnotationTagHead(element, out _, out var text, out var angle);
                    Measure(element, IdValue(element.Id), text, angle);
                }
                catch (Exception ex) when (!(ex is OperationCanceledException) && !(ex is ToolFailure)) { } // Keeps the estimated outline.
            }
            if (withLeader.Count == 0) return heads;
            using (var tx = new Transaction(doc, "RevitIntelligentChat: measure tags"))
            {
                if (tx.Start() != TransactionStatus.Started) throw new ToolFailure("Could not start tag measurement.");
                try
                {
                    tx.SetFailureHandlingOptions(tx.GetFailureHandlingOptions().SetClearAfterRollback(true));
                    var twins = new List<Tuple<Element, long, string, double>>();
                    foreach (var element in withLeader)
                    {
                        budget.Check();
                        TryTag(doc, () =>
                        {
                            AnnotationTagHead(element, out var head, out var text, out var angle);
                            Element twin;
                            // Revit copies tags of rooms, areas and spaces, but not tags of elements.
                            if (element is IndependentTag tag)
#if REVIT2022_OR_LATER
                            {
                                twin = IndependentTag.Create(doc, tag.GetTypeId(), view.Id, tag.GetTaggedReferences().First(), false, tag.TagOrientation, head);
                                if (tag.TagOrientation == TagOrientation.AnyModelDirection) ((IndependentTag)twin).RotationAngle = angle;
                            }
#else
                                twin = IndependentTag.Create(doc, tag.GetTypeId(), view.Id, tag.GetTaggedReference(), false, tag.TagOrientation, head);
#endif
                            else
                            {
                                twin = ElementTransformUtils.CopyElement(doc, element.Id, XYZ.Zero).Select(doc.GetElement).First(e => e is SpatialElementTag);
                                ((SpatialElementTag)twin).HasLeader = false;
                            }
                            twins.Add(Tuple.Create(twin, IdValue(element.Id), text, angle));
                        }, _ => { });
                    }
                    doc.Regenerate();
                    foreach (var twin in twins)
                    {
                        budget.Check();
                        try { Measure(twin.Item1, twin.Item2, twin.Item3, twin.Item4); }
                        catch (Exception ex) when (!(ex is OperationCanceledException) && !(ex is ToolFailure)) { } // Keeps the estimated outline.
                    }
                }
                finally
                {
                    var status = tx.GetStatus();
                    if (status == TransactionStatus.Started) status = tx.RollBack();
                    if (status != TransactionStatus.RolledBack)
                        throw new ToolFailure("Revit did not roll back the tag measurement transaction.");
                }
            }
            return heads;
        }

        private static AnnotationBox AnnotationTagHeadBox(Element element, View view, Dictionary<long, Box> heads)
        {
            AnnotationTagHead(element, out var head, out var text, out var angle);
            double? shelfMm = null; var below = false;
            if (element is IndependentTag)
            {
                var type = element.Document.GetElement(element.GetTypeId());
                var shelf = type?.LookupParameter("Длина полки") ?? type?.LookupParameter("Shelf Length");
                var enabled = type?.LookupParameter("Полка") ?? type?.LookupParameter("Shelf");
                if (shelf != null && shelf.StorageType == StorageType.Double && (enabled == null || enabled.StorageType != StorageType.Integer || enabled.AsInteger() != 0))
                {
                    var mm = ToMm(shelf.AsDouble());
                    if (mm > 0 && mm <= 60) shelfMm = mm;
                    below = new[] { "Расход воздуха снизу", "Имя системы снизу" }.Any(n =>
                    {
                        var p = type.LookupParameter(n); return p != null && p.StorageType == StorageType.Integer && p.AsInteger() != 0;
                    });
                }
            }
            if (head == null) return null;
            var scale = Math.Max(1, view.Scale);
            var x = head.DotProduct(view.RightDirection); var y = head.DotProduct(view.UpDirection);
            if (!shelfMm.HasValue && heads.TryGetValue(IdValue(element.Id), out var measured))
                return new AnnotationBox { Id = IdValue(element.Id), X0 = x + FromMm(scale * measured.Left), X1 = x + FromMm(scale * measured.Right),
                    Y0 = y + FromMm(scale * measured.Bottom), Y1 = y + FromMm(scale * measured.Top) };
            // Without a measured outline, and for tags with a shelf, whose families can hold invisible geometry,
            // approximate the footprint on paper.
            var paperWidth = Math.Max(10.0, Math.Min(45.0, (text ?? "").Length * 1.4));
            var x0 = shelfMm.HasValue ? Math.Min(0, (shelfMm.Value - paperWidth) / 2) : -paperWidth / 2;
            var x1 = shelfMm.HasValue ? Math.Max(shelfMm.Value, (shelfMm.Value + paperWidth) / 2) : paperWidth / 2;
            var y0 = shelfMm.HasValue ? (below ? -4.0 : 0.0) : -2.0;
            var y1 = shelfMm.HasValue ? 4.0 : 2.0;
            var corners = new List<P2>();
            foreach (var xx in new[] { x0, x1 }) foreach (var yy in new[] { y0, y1 })
                corners.Add(new P2(x + FromMm(scale * (xx * Math.Cos(angle) - yy * Math.Sin(angle))),
                    y + FromMm(scale * (xx * Math.Sin(angle) + yy * Math.Cos(angle)))));
            return new AnnotationBox { Id = IdValue(element.Id), X0 = corners.Min(p => p.X), X1 = corners.Max(p => p.X),
                Y0 = corners.Min(p => p.Y), Y1 = corners.Max(p => p.Y) };
        }

        private static List<AnnotationBox> CollectAnnotationBoxes(Document doc, View view, HashSet<long> selection,
            bool moveTags, bool moveDimensions, Dictionary<long, Box> heads, JArray skipped, AnnotationBudget budget)
        {
            var boxes = new List<AnnotationBox>();
            var elements = new FilteredElementCollector(doc, view.Id).WhereElementIsNotElementType()
                .Where(e => e is IndependentTag || e is SpatialElementTag || e is Dimension || e is TextNote)
                .Take(401).OrderBy(e => IdValue(e.Id)).ToList();
            if (elements.Count > 400) throw new ToolFailure("The view has more than 400 supported annotations; specify a smaller view or crop.");
            foreach (var element in elements)
            {
                budget.Check();
                var selected = selection == null || selection.Contains(IdValue(element.Id));
                if (element is Dimension dim)
                {
                    try
                    {
                        if (!(dim.Curve is Line)) throw new InvalidOperationException("Only linear dimension text is supported.");
                        if (dim.NumberOfSegments == 0)
                        {
                            var adjustable = dim.IsTextPositionAdjustable();
                            var text = (dim.Prefix ?? "") + (dim.ValueOverride ?? dim.ValueString ?? "") + (dim.Suffix ?? "") + (dim.Above ?? "") + (dim.Below ?? "");
                            var item = DimensionTextBox(dim, view, -1, dim.TextPosition, text, selected && moveDimensions && adjustable && !dim.Pinned);
                            if (item != null) boxes.Add(item); else throw new InvalidOperationException("Dimension text has no usable geometry.");
                        }
                        else
                        {
                            var index = 0;
                            foreach (DimensionSegment segment in dim.Segments)
                            {
                                budget.Check();
                                if (index >= 600) throw new ToolFailure("Too many segments on one dimension.");
                                var adjustable = segment.IsTextPositionAdjustable();
                                var text = (segment.Prefix ?? "") + (segment.ValueOverride ?? segment.ValueString ?? "") + (segment.Suffix ?? "") + (segment.Above ?? "") + (segment.Below ?? "");
                                var item = DimensionTextBox(dim, view, index++, segment.TextPosition, text, selected && moveDimensions && adjustable && !dim.Pinned);
                                if (item == null) throw new InvalidOperationException("Dimension segment has no usable geometry.");
                                boxes.Add(item);
                            }
                        }
                    }
                    catch (Exception ex) when (!(ex is OperationCanceledException) && !(ex is ToolFailure))
                    {
                        boxes.RemoveAll(b => b.Id == IdValue(dim.Id));
                        var fallback = AnnotationBoundingBox(dim, view);
                        if (fallback != null) { fallback.Kind = "fixedDimension"; fallback.Segment = -1; boxes.Add(fallback); }
                        skipped.Add(new JObject { ["id"] = IdValue(dim.Id), ["reason"] = ex.Message });
                    }
                    continue;
                }
                AnnotationBox box;
                try { box = element is TextNote ? AnnotationBoundingBox(element, view) : AnnotationTagHeadBox(element, view, heads); }
                catch (Exception ex) when (!(ex is OperationCanceledException) && !(ex is ToolFailure)) { skipped.Add(new JObject { ["id"] = IdValue(element.Id), ["reason"] = ex.Message }); continue; }
                if (box == null) { skipped.Add(new JObject { ["id"] = IdValue(element.Id), ["reason"] = "No visible bounding box." }); continue; }
                box.Kind = element is TextNote ? "note" : element is IndependentTag ? "tag" : "spatialTag";
                box.Segment = -1;
                box.Movable = !(element is TextNote) && selected && moveTags && !element.Pinned;
                boxes.Add(box);
            }
            return boxes;
        }

        private static int AnnotationOverlapCount(List<AnnotationBox> boxes, double clearance)
        {
            var count = 0;
            for (var i = 0; i < boxes.Count; i++)
                for (var j = i + 1; j < boxes.Count; j++)
                    if (AnnotationOverlaps(boxes[i], boxes[j], clearance)) count++;
            return count;
        }

        private static JArray AnnotationOverlapPairs(List<AnnotationBox> boxes, double clearance, int limit)
        {
            var result = new JArray();
            for (var i = 0; i < boxes.Count; i++)
                for (var j = i + 1; j < boxes.Count; j++)
                    if (AnnotationOverlaps(boxes[i], boxes[j], clearance) && result.Count < limit)
                        result.Add(new JObject { ["firstId"] = boxes[i].Id, ["firstSegment"] = boxes[i].Segment,
                            ["secondId"] = boxes[j].Id, ["secondSegment"] = boxes[j].Segment });
            return result;
        }

        private static JArray AnnotationXYZ(XYZ p) => new JArray(p.X, p.Y, p.Z);

        private static JObject AnnotationDimensionIdentity(Dimension d)
        {
            var line = (Line)d.Curve;
            // Text-only movement must preserve the defining line and its original ordered references.
            return new JObject { ["references"] = new JArray(d.References.Cast<Reference>().Select(r => r.ConvertToStableRepresentation(d.Document))),
                ["origin"] = AnnotationXYZ(line.Origin), ["direction"] = AnnotationXYZ(line.Direction),
                ["segments"] = d.NumberOfSegments, ["values"] = d.NumberOfSegments == 0 ? new JArray(d.Value) : new JArray(d.Segments.Cast<DimensionSegment>().Select(s => s.Value)) };
        }

        private static JObject AnnotationDimensionSnapshot(Document doc, IEnumerable<AnnotationBox> boxes)
        {
            var result = new JObject();
            foreach (var id in boxes.Where(b => b.Kind == "dimension").Select(b => b.Id).Distinct().OrderBy(id => id))
                result[id.ToString(System.Globalization.CultureInfo.InvariantCulture)] = AnnotationDimensionIdentity((Dimension)doc.GetElement(MakeId(id)));
            return result;
        }

        private static JArray AnnotationTagReferences(IEnumerable<AnnotationLeader> leaders) => new JArray(leaders
            .Where(l => l.StableReference != null).OrderBy(l => l.Id).ThenBy(l => l.ReferenceIndex)
            .Select(l => new JObject { ["id"] = l.Id, ["referenceIndex"] = l.ReferenceIndex, ["stableReference"] = l.StableReference }));

        private static JObject AnnotationViewSnapshot(View view)
        {
            var crop = AnnotationCrop(view);
            var range = AnnotationViewElevationRange(view.Document, view);
            return new JObject { ["elevationRange"] = range == null ? null : new JArray(range.Item1, range.Item2), ["scale"] = view.Scale, ["right"] = AnnotationXYZ(view.RightDirection), ["up"] = AnnotationXYZ(view.UpDirection),
                ["normal"] = AnnotationXYZ(view.ViewDirection), ["crop"] = crop?.Snapshot() };
        }

        private static AnnotationBox AnnotationCrop(View view)
        {
            if (!view.CropBoxActive || view.CropBox == null) return null;
            var b = view.CropBox; var pts = new List<XYZ>();
            var manager = view.GetCropRegionShapeManager();
            if (manager.ShapeSet || manager.GetCropShape().Count != 1) throw new ToolFailure("Non-rectangular or split crop is not supported.");
            foreach (var x in new[] { b.Min.X, b.Max.X }) foreach (var y in new[] { b.Min.Y, b.Max.Y })
                pts.Add(b.Transform.OfPoint(new XYZ(x, y, b.Min.Z)));
            return new AnnotationBox { X0 = pts.Min(p => p.DotProduct(view.RightDirection)), X1 = pts.Max(p => p.DotProduct(view.RightDirection)),
                Y0 = pts.Min(p => p.DotProduct(view.UpDirection)), Y1 = pts.Max(p => p.DotProduct(view.UpDirection)) };
        }

        private sealed class AnnotationBudget
        {
            private readonly Stopwatch _clock = Stopwatch.StartNew();
            private readonly CancellationToken _token;
            private readonly TimeSpan _limit;
            private readonly string _stage;
            public AnnotationBudget(CancellationToken token, TimeSpan limit, string stage)
            {
                _token = token; _limit = limit; _stage = stage;
            }
            public void Check()
            {
                _token.ThrowIfCancellationRequested();
                if (_clock.Elapsed > _limit)
                    throw new ToolFailure("Annotation " + _stage + " time limit reached. Try a smaller view or crop.");
            }
        }

        private RevitWritePlan PrepareArrangeAnnotations(UIApplication app, JObject args, CancellationToken ct) =>
            PrepareArrangeAnnotations(app, args, ct, out _);

        private RevitWritePlan PrepareArrangeAnnotations(UIApplication app, JObject args, CancellationToken ct, out Dictionary<long, Box> heads)
        {
            var doc = RequireDoc(app); var view = ResolveView(doc, args);
            if (view == null || view.IsTemplate || (!(view is ViewPlan) && view.ViewType != ViewType.DraftingView && view.ViewType != ViewType.Legend))
                throw new ToolFailure("Select a non-template plan, drafting or legend view.");
            var clearanceMm = OptNum(args, "clearanceMm") ?? 1.0; var maxMm = OptNum(args, "maxMoveMm") ?? 30.0;
            if (double.IsNaN(clearanceMm) || double.IsInfinity(clearanceMm) || double.IsNaN(maxMm) || double.IsInfinity(maxMm) || clearanceMm < 0 || clearanceMm > 10 || maxMm <= 0 || maxMm > 50) throw new ToolFailure("clearanceMm must be 0–10 and maxMoveMm > 0–50 paper mm.");
            var selection = args["elementIds"] == null ? null : new HashSet<long>(Ids(args, "elementIds")); var skipped = new JArray();
            // Regeneration is slow on a large plan, so the measurement does not use up the time of the search.
            heads = MeasureTagHeads(doc, view, new AnnotationBudget(ct, TimeSpan.FromSeconds(60), "measurement"));
            var budget = new AnnotationBudget(ct, TimeSpan.FromSeconds(30), "preview");
            var boxes = CollectAnnotationBoxes(doc, view, selection, Bool(args, "moveTags", true), Bool(args, "moveDimensions", true), heads, skipped, budget);
            if (boxes.Count > 600) throw new ToolFailure("Too many dimension segments on this view (maximum 600).");
            if (selection != null && selection.Any(id => !boxes.Any(b => b.Id == id))) throw new ToolFailure("One or more selected annotation IDs are not supported or visible on the requested view.");
            var snapshot = new JArray(boxes.Select(b => b.Snapshot()));
            var clearance = FromMm(clearanceMm * Math.Max(1, view.Scale));
            var step = FromMm(1 * Math.Max(1, view.Scale)); var max = FromMm(maxMm * Math.Max(1, view.Scale));
            var leaderSkipped = new JArray(); var leaders = CollectAnnotationLeaders(doc, view, leaderSkipped, budget);
            var leaderSnapshot = new JArray(leaders.Select(l => l.Snapshot()));
            var coordsX = boxes.SelectMany(b => new[] { b.X0, b.X1 }).Concat(leaders.SelectMany(l => new[] { l.Head.X, l.End.X, l.HasElbow ? l.Elbow.X : l.Head.X })).ToList();
            var coordsY = boxes.SelectMany(b => new[] { b.Y0, b.Y1 }).Concat(leaders.SelectMany(l => new[] { l.Head.Y, l.End.Y, l.HasElbow ? l.Elbow.Y : l.Head.Y })).ToList();
            var modelSkipped = new JArray();
            var model = coordsX.Count == 0 ? new List<AnnotationObstacle>() : CollectAnnotationObstacles(doc, view,
                new AnnotationBox { X0 = coordsX.Min() - max - clearance, X1 = coordsX.Max() + max + clearance,
                    Y0 = coordsY.Min() - max - clearance, Y1 = coordsY.Max() + max + clearance }, modelSkipped, budget);
            var modelSnapshot = new JArray(model.Select(o => o.Snapshot()));
            var dimensionSnapshot = AnnotationDimensionSnapshot(doc, boxes);
            var beforeIssues = AnnotationIssues(boxes, model, leaders, clearance, 10001, budget);
            if (beforeIssues.Count >= 10001) throw new ToolFailure("Too many annotation conflicts to evaluate safely.");
            var before = beforeIssues.Count; var crop = AnnotationCrop(view); var moves = new JArray();
            const int candidateLimitPerAnnotation = 2000;
            var limitedItems = 0;
            for (var i = 0; i < boxes.Count; i++)
            {
                budget.Check();
                var current = boxes[i]; if (leaderSkipped.Cast<JObject>().Any(s => (long?)s["id"] == current.Id)) continue;
                if (!current.Movable || !AnnotationItemHasIssue(current, boxes, model, leaders, clearance, false)) continue;
                var ownLeaders = leaders.Where(l => AnnotationSameOwner(current, l)).ToList();
                if ((current.Kind == "tag" || current.Kind == "spatialTag") && ownLeaders.Count == 0)
                {
                    skipped.Add(new JObject { ["id"] = current.Id, ["reason"] = "Cannot determine the tag leader or tagged element; no move planned." });
                    continue;
                }
                var addLeader = Bool(args, "addLeaders", true) && (current.Kind == "tag" || current.Kind == "spatialTag");
                // Only what the label can reach matters; checking the whole plan for each candidate exceeds the time limit.
                var reach = AnnotationReach(current, ownLeaders, max, clearance);
                var nearBoxes = boxes.Where(b => b != current && AnnotationBoxesNear(b, reach, 0)).ToList();
                var nearModel = model.Where(o => AnnotationBoxesNear(o.Box ?? AnnotationExtent(new[] { o.A, o.B }, o.Radius), reach, 0)).ToList();
                var nearLeaders = leaders.Where(l => !AnnotationSameOwner(current, l) && l.Visible &&
                    AnnotationBoxesNear(AnnotationExtent(l.Segments().SelectMany(s => new[] { s.Item1, s.Item2 }), 0), reach, 0)).ToList();
                var candidateOffset = AnnotationGeometry2D.FindCandidate(step, max, candidateLimitPerAnnotation, offset =>
                {
                    budget.Check();
                    var candidate = current.Shift(offset.X, offset.Y);
                    if (crop != null && (candidate.X0 < crop.X0 || candidate.X1 > crop.X1 || candidate.Y0 < crop.Y0 || candidate.Y1 > crop.Y1)) return false;
                    return !AnnotationItemHasIssue(candidate, nearBoxes, nearModel,
                        nearLeaders.Concat(ownLeaders.Select(l => l.WithHead(offset.X, offset.Y, addLeader))).ToList(), clearance, true);
                }, out var limitReached);
                if (!candidateOffset.HasValue)
                {
                    if (limitReached) limitedItems++;
                    skipped.Add(new JObject { ["id"] = current.Id, ["segment"] = current.Segment,
                        ["reason"] = limitReached ? "Per-annotation search limit reached." : "No safe candidate found." });
                    continue;
                }
                var dx = candidateOffset.Value.X; var dy = candidateOffset.Value.Y;
                moves.Add(new JObject { ["id"] = current.Id, ["kind"] = current.Kind, ["segment"] = current.Segment,
                    ["dx"] = dx, ["dy"] = dy, ["dxPaperMm"] = Math.Round(ToMm(dx) / Math.Max(1, view.Scale), 2),
                    ["dyPaperMm"] = Math.Round(ToMm(dy) / Math.Max(1, view.Scale), 2) });
                boxes[i] = current.Shift(dx, dy);
                leaders = leaders.Select(l => AnnotationSameOwner(current, l)
                    ? l.WithHead(dx, dy, Bool(args, "addLeaders", true) && (current.Kind == "tag" || current.Kind == "spatialTag")) : l).ToList();
            }
            var afterIssues = AnnotationIssues(boxes, model, leaders, clearance, 10001, budget);
            var after = afterIssues.Count;
            var arguments = (JObject)args.DeepClone(); arguments.Remove("dryRun"); arguments["viewId"] = IdValue(view.Id);
            var lines = new List<string> { "View: " + view.Name, "Approximate annotation/model/leader conflicts: " + before + " → " + after,
                "Planned text moves: " + moves.Count, "Model obstacles: " + model.Count,
                "Skipped/unsupported annotations: " + skipped.Count + "; leaders: " + leaderSkipped.Count + "; model elements: " + modelSkipped.Count(s => s["category"] == null),
                "Dimension text, some tag outlines and attached leader ends are estimated. After regeneration, unsafe moves are rolled back individually; the actual result can differ from this estimate.",
                Bool(args, "addLeaders", true) ? "A leader will be added to moved tags that lack one." : "Moved tags without leaders can appear detached from their elements." };
            var notChecked = modelSkipped.Where(s => s["category"] != null).Select(s => (string)s["category"]).ToList();
            if (notChecked.Count > 0) lines.Add("Not checked, text may cover them: " + string.Join(", ", notChecked));
            if (limitedItems > 0) lines.Add(limitedItems + " annotations reached their individual search limit; search continued for the others.");
            lines.AddRange(afterIssues.Cast<JObject>().Take(10).Select(i => "Remaining " + i["kind"] + ": #" + i["firstId"] + " / #" + i["secondId"] +
                ((long)i["secondLinkId"] > 0 ? " (link #" + i["secondLinkId"] + ")" : "")));
            lines.AddRange(moves.Cast<JObject>().Take(20).Select(m => "#" + m["id"] + " " + m["kind"] +
                ((int)m["segment"] >= 0 ? " segment " + m["segment"] : "") + ": paper dx=" + m["dxPaperMm"] + " mm, dy=" + m["dyPaperMm"] + " mm"));
            return Plan("Arrange annotations: " + moves.Count + " moves", lines,
                new JObject { ["arguments"] = arguments, ["snapshot"] = snapshot, ["dimensionSnapshot"] = dimensionSnapshot, ["viewSnapshot"] = AnnotationViewSnapshot(view), ["moves"] = moves,
                    ["leaderSnapshot"] = leaderSnapshot, ["tagReferences"] = AnnotationTagReferences(leaders), ["modelSnapshot"] = modelSnapshot,
                    ["before"] = before, ["after"] = after, ["skipped"] = skipped,
                    ["beforeIssueDetails"] = new JArray(beforeIssues.Take(100).Select(i => i.DeepClone())),
                    ["afterIssueDetails"] = new JArray(afterIssues.Take(100).Select(i => i.DeepClone())),
                    ["leaderSkipped"] = leaderSkipped, ["modelSkipped"] = modelSkipped });
        }

        private static void MoveAnnotation(Document doc, View view, JObject move, bool addLeader)
        {
            var element = doc.GetElement(MakeId((long)move["id"])); var index = (int)move["segment"];
            var delta = view.RightDirection.Multiply((double)move["dx"]) + view.UpDirection.Multiply((double)move["dy"]);
            // Revit leaves the elbow in place when the head moves, so the leader would cross the moved text.
            if (element is IndependentTag tag)
            {
#if REVIT2022_OR_LATER
                var elbows = !tag.HasLeader ? new List<Tuple<Reference, XYZ>>() : tag.GetTaggedReferences().Where(r => tag.HasLeaderElbow(r))
                    .Select(r => Tuple.Create(r, tag.GetLeaderElbow(r) + delta)).ToList();
#else
                var elbow = tag.HasLeader && tag.HasElbow ? tag.LeaderElbow + delta : null;
#endif
                if (addLeader && !tag.HasLeader) tag.HasLeader = true;
                tag.TagHeadPosition = tag.TagHeadPosition + delta;
#if REVIT2022_OR_LATER
                foreach (var elbow in elbows) tag.SetLeaderElbow(elbow.Item1, elbow.Item2);
#else
                if (elbow != null) tag.LeaderElbow = elbow;
#endif
            }
            else if (element is SpatialElementTag spatial)
            {
                var elbow = spatial.HasLeader && spatial.HasElbow ? spatial.LeaderElbow + delta : null;
                if (addLeader && !spatial.HasLeader) spatial.HasLeader = true;
                spatial.TagHeadPosition = spatial.TagHeadPosition + delta;
                if (elbow != null) spatial.LeaderElbow = elbow;
            }
            else if (element is Dimension dimension)
            {
                if (index < 0) dimension.TextPosition = dimension.TextPosition + delta;
                else { var segment = dimension.Segments.get_Item(index); segment.TextPosition = segment.TextPosition + delta; }
            }
            else throw new ToolFailure("Unsupported annotation kind.");
        }

        private JObject ApplyArrangeAnnotations(UIApplication app, JObject payload, CancellationToken ct)
        {
            var doc = RequireDoc(app); var args = (JObject)payload["arguments"];
            var fresh = PrepareArrangeAnnotations(app, args, ct, out var heads);
            if (!JToken.DeepEquals(fresh.Payload["dimensionSnapshot"], payload["dimensionSnapshot"]) || !JToken.DeepEquals(fresh.Payload["viewSnapshot"], payload["viewSnapshot"]) || !JToken.DeepEquals(fresh.Payload["snapshot"], payload["snapshot"]) || !JToken.DeepEquals(fresh.Payload["moves"], payload["moves"]) ||
                !JToken.DeepEquals(fresh.Payload["modelSnapshot"], payload["modelSnapshot"]) || !JToken.DeepEquals(fresh.Payload["leaderSnapshot"], payload["leaderSnapshot"]))
                throw new ToolFailure("Annotations or view geometry changed since preview; prepare again.");
            var view = ResolveView(doc, args); var selection = args["elementIds"] == null ? null : new HashSet<long>(Ids(args, "elementIds"));
            var clearance = FromMm((OptNum(args, "clearanceMm") ?? 1.0) * Math.Max(1, view.Scale));
            // The preview keeps the requested clearance. Allow only microscopic Revit rounding on regenerated geometry.
            // Use the same effective clearance for validation and the final conflict count.
            var readbackClearance = AnnotationGeometry2D.ReadbackClearance(clearance, view.Scale);
            if (((JArray)payload["moves"]).Count == 0) return new JObject { ["applied"] = false, ["message"] = "No safe moves planned." };
            var model = AnnotationObstaclesFromSnapshot((JArray)payload["modelSnapshot"]);
            var moved = new JArray(); var problems = new JArray(); List<string> warnings;
            // Revalidation/search and regeneration have independent limits; keep cancellation and rollback.
            var budget = new AnnotationBudget(ct, TimeSpan.FromSeconds(60), "application");
            var outcome = InTransaction(doc, "RevitIntelligentChat: arrange annotations", () =>
            {
                // Regeneration takes seconds on a large plan, so all moves share one. When some are unsafe,
                // everything is rolled back and the others are applied again without them.
                var pending = ((JArray)payload["moves"]).Cast<JObject>().ToList();
                while (pending.Count > 0)
                {
                    budget.Check();
                    using (var sub = new SubTransaction(doc))
                    {
                        if (sub.Start() != TransactionStatus.Started) throw new ToolFailure("Cannot start annotation move subtransaction.");
                        var failed = new Dictionary<JObject, string>();
                        foreach (var move in pending)
                        {
                            budget.Check();
                            try { MoveAnnotation(doc, view, move, Bool(args, "addLeaders", true)); }
                            catch (Exception ex) when (!(ex is OperationCanceledException) && !(ex is Autodesk.Revit.Exceptions.RegenerationFailedException)) { failed[move] = ex.Message; }
                        }
                        if (failed.Count == 0)
                        {
                            doc.Regenerate();
                            var current = CollectAnnotationBoxes(doc, view, selection, Bool(args, "moveTags", true), Bool(args, "moveDimensions", true), heads, new JArray(), budget);
                            var leaderSkipped = new JArray(); var currentLeaders = CollectAnnotationLeaders(doc, view, leaderSkipped, budget);
                            var references = AnnotationTagReferences(currentLeaders); var crop = AnnotationCrop(view);
                            foreach (var move in pending)
                            {
                                budget.Check();
                                try
                                {
                                    var id = (long)move["id"]; var kind = (string)move["kind"]; var index = (int)move["segment"];
                                    var target = current.FirstOrDefault(b => b.Id == id && b.Kind == kind && b.Segment == index);
                                    if (kind == "dimension" && !JToken.DeepEquals(AnnotationDimensionIdentity((Dimension)doc.GetElement(MakeId(id))), payload["dimensionSnapshot"][id.ToString(System.Globalization.CultureInfo.InvariantCulture)]))
                                        failed[move] = "Dimension reference or curve changed.";
                                    else if (!JToken.DeepEquals(new JArray(references.Where(r => (long)r["id"] == id)), new JArray(payload["tagReferences"].Where(r => (long)r["id"] == id))))
                                        failed[move] = "Tagged references changed.";
                                    else if (target == null || leaderSkipped.Cast<JObject>().Any(x => (long?)x["id"] == id) ||
                                        AnnotationItemHasIssue(target, current, model, currentLeaders, readbackClearance, true) ||
                                        (crop != null && (target.X0 < crop.X0 || target.X1 > crop.X1 || target.Y0 < crop.Y0 || target.Y1 > crop.Y1)))
                                        failed[move] = "Actual text or leader still intersects an annotation or checked model obstacle, or is outside crop.";
                                }
                                catch (Exception ex) when (!(ex is OperationCanceledException)) { failed[move] = ex.Message; }
                            }
                        }
                        budget.Check();
                        if (failed.Count == 0)
                        {
                            if (sub.Commit() != TransactionStatus.Committed) throw new ToolFailure("Annotation subtransaction commit failed; aborting the entire operation.");
                            break;
                        }
                        if (sub.RollBack() != TransactionStatus.RolledBack)
                            throw new ToolFailure("Annotation subtransaction rollback failed; aborting the entire operation.");
                        foreach (var item in failed) problems.Add(new JObject { ["id"] = item.Key["id"].DeepClone(), ["segment"] = item.Key["segment"].DeepClone(), ["reason"] = item.Value });
                        pending.RemoveAll(failed.ContainsKey);
                    }
                }
                foreach (var move in pending)
                    moved.Add(new JObject { ["id"] = move["id"].DeepClone(), ["kind"] = move["kind"].DeepClone(), ["segment"] = move["segment"].DeepClone(),
                        ["dxPaperMm"] = move["dxPaperMm"].DeepClone(), ["dyPaperMm"] = move["dyPaperMm"].DeepClone() });
                budget.Check();
                var skipped = new JArray(); var resultBoxes = CollectAnnotationBoxes(doc, view, selection, Bool(args, "moveTags", true), Bool(args, "moveDimensions", true), heads, skipped, budget);
                var leaderSkippedAfter = new JArray(); var resultLeaders = CollectAnnotationLeaders(doc, view, leaderSkippedAfter, budget);
                var issues = AnnotationIssues(resultBoxes, model, resultLeaders, readbackClearance, 10001, budget);
                if (!JToken.DeepEquals(AnnotationTagReferences(resultLeaders), payload["tagReferences"])) throw new ToolFailure("Tagged references changed; no changes committed.");
                if (!JToken.DeepEquals(AnnotationDimensionSnapshot(doc, resultBoxes), payload["dimensionSnapshot"])) throw new ToolFailure("Dimension references or witness line geometry changed; no changes committed.");
                budget.Check();
                var result = new JObject { ["applied"] = moved.Count > 0, ["moved"] = moved, ["problems"] = problems,
                    ["skipped"] = skipped, ["leaderSkipped"] = leaderSkippedAfter, ["modelSkipped"] = payload["modelSkipped"].DeepClone(),
                    ["overlapsBefore"] = payload["before"].DeepClone(), ["estimatedOverlapsAfter"] = payload["after"].DeepClone(),
                    ["overlapsAfter"] = issues.Count,
                    ["remainingOverlaps"] = new JArray(issues.Take(100).Select(x => x.DeepClone())), ["overlapsTruncated"] = issues.Count > 100,
                    ["limitations"] = "Dimension text, some tag outlines and attached leader ends are estimated; linked-model visibility and unhandled symbols require visual review. Leader contact with its own tagged element is allowed." };
                return result;
            }, out warnings);
            AddWarnings(outcome, warnings);
            return outcome;
        }
    }
}
