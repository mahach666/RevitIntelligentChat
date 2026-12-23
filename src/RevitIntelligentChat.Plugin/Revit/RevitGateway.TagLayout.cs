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

            internal (double X, double Y) Project(XYZ point)
            {
                var d = point - _origin;
                return (d.DotProduct(_right) * _mmPerFoot, d.DotProduct(_up) * _mmPerFoot);
            }

            internal XYZ Shift(XYZ point, double dx, double dy) =>
                point + _right * (dx / _mmPerFoot) + _up * (dy / _mmPerFoot);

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

        private static RevitWritePlan PrepareAutoTags(Document doc, JObject args)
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

            var timer = Stopwatch.StartNew();
            void CheckBudget()
            {
                if (timer.ElapsedMilliseconds > 4000)
                    throw new ToolFailure("Tag layout exceeded its time budget. Use a smaller selection or view.");
            }

            var plane = new TagPlane(view);
            var geometry = new List<Box>();
            var annotations = new List<Box>();
            var visible = new Dictionary<long, XYZ>();
            var tagged = new HashSet<long>();
            var requested = new HashSet<long>(ids);
            var problems = new JArray();
            void Skip(long id, string reason) => problems.Add(new JObject { ["elementId"] = id, ["reason"] = reason });

            // Enumerate the view once. Never continue with a truncated obstacle list.
            int scanned = 0;
            foreach (var element in new FilteredElementCollector(doc, view.Id).WhereElementIsNotElementType())
            {
                CheckBudget();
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
                bool target = requested.Contains(id) && !element.ViewSpecific && category?.CategoryType == CategoryType.Model
                    && !(element is RevitLinkInstance);
                bool annotation = element is IndependentTag || element is SpatialElementTag || element is TextNote || element is Dimension;
                if (!target && !annotation && (category == null || !TagObstacles.Contains(IdValue(category.Id)))) continue;
                var box = element.get_BoundingBox(view);
                if (box == null) continue;
                var rect = plane.Project(box);
                if (plane.Crop.HasValue && !plane.Crop.Value.Overlaps(rect)) continue;
                (annotation ? annotations : geometry).Add(rect);
                if (!target) continue;

                var anchor = element.Location is LocationCurve line && line.Curve.IsBound
                    ? line.Curve.Evaluate(0.5, true) : (element.Location as LocationPoint)?.Point ?? box.Transform.OfPoint((box.Min + box.Max) / 2);
                var p = plane.Project(anchor);
                if (!plane.Crop.HasValue || plane.Crop.Value.Contains(new Box(p.X, p.Y, p.X, p.Y))) visible.Add(id, anchor);
            }

            var placements = new JArray();
            using (var tx = new Transaction(doc, "RevitIntelligentChat: measure tags"))
            {
                if (tx.Start() != TransactionStatus.Started) throw new ToolFailure("Could not start tag measurement.");
                try
                {
                    tx.SetFailureHandlingOptions(tx.GetFailureHandlingOptions().SetClearAfterRollback(true));
                    var trial = new Dictionary<long, IndependentTag>();
                    foreach (var id in ids)
                    {
                        CheckBudget();
                        if (tagged.Contains(id)) { Skip(id, "already tagged in view"); continue; }
                        if (!visible.TryGetValue(id, out var anchor)) { Skip(id, "not visible or anchor outside crop"); continue; }
                        try
                        {
                            trial.Add(id, IndependentTag.Create(doc, symbol.Id, view.Id,
                                new Reference(doc.GetElement(MakeId(id))), false, TagOrientation.Horizontal, anchor));
                        }
                        catch (Autodesk.Revit.Exceptions.ArgumentException) { Skip(id, "incompatible tag type or reference"); }
                    }
                    doc.Regenerate();
                    var labels = new List<TagLayout.Label>();
                    var measured = new Dictionary<long, Box>();
                    foreach (var pair in trial)
                    {
                        var box = pair.Value.get_BoundingBox(view);
                        if (box == null || string.IsNullOrWhiteSpace(pair.Value.TagText))
                        {
                            Skip(pair.Key, "empty or unmeasurable tag");
                            continue;
                        }
                        var rect = plane.Project(box);
                        var p = plane.Project(visible[pair.Key]);
                        measured.Add(pair.Key, rect);
                        labels.Add(new TagLayout.Label(pair.Key, p.X, p.Y, rect.Right - rect.Left, rect.Top - rect.Bottom));
                    }
                    foreach (var move in TagLayout.Plan(labels, plane.Crop, geometry, annotations, CheckBudget))
                    {
                        var id = move.Label.Id;
                        var tag = trial[id];
                        var original = measured[id];
                        // The family insertion point need not be the centre of the printed label.
                        var head = plane.Shift(tag.TagHeadPosition, move.Bounds.Left - original.Left, move.Bounds.Bottom - original.Bottom);
                        var elbow = plane.Shift(visible[id], move.ElbowX - move.Label.X, move.ElbowY - move.Label.Y);
                        var entry = new JObject
                        {
                            ["elementId"] = id, ["host"] = doc.GetElement(MakeId(id)).UniqueId,
                            ["text"] = tag.TagText, ["headPoint"] = PointJson(head),
                            ["leaderElbow"] = PointJson(elbow), ["leaderEnd"] = PointJson(visible[id])
                        };
                        PositionAutoTag(tag, entry);
                        placements.Add(entry);
                        measured.Remove(id);
                    }
                    foreach (var id in measured.Keys.OrderBy(i => i)) Skip(id, "no clear position, review manually");
                    doc.Regenerate();
                    foreach (JObject entry in placements) VerifyAutoTag(trial[(long)entry["elementId"]], entry, plane);
                    CheckBudget();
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
                "Approximate bounds in this model only. Check linked backgrounds and final leaders visually."
            };
            foreach (JObject item in placements)
            {
                var head = (JObject)item["headPoint"];
                lines.Add($"#{item["elementId"]} {item["text"]} at ({head["x"]}, {head["y"]}, {head["z"]}) mm");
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
            var current = PrepareAutoTags(doc, payload);
            if (!JToken.DeepEquals(current.Payload, payload))
                throw new ToolFailure("Tag layout changed after preview. Preview again before placing tags.");

            var created = new JArray();
            var viewId = MakeId((long)payload["viewId"]);
            var typeId = MakeId((long)payload["tagTypeId"]);
            var plane = new TagPlane((View)doc.GetElement(viewId));
            InTransaction(doc, "RevitIntelligentChat: place tags with leaders", () =>
            {
                var tags = new List<(IndependentTag Tag, JObject Entry)>();
                foreach (JObject item in payload["placements"])
                {
                    var host = doc.GetElement(MakeId((long)item["elementId"]));
                    var tag = IndependentTag.Create(doc, typeId, viewId, new Reference(host),
                        false, TagOrientation.Horizontal, ToXyz(item["leaderEnd"]));
                    tags.Add((tag, item));
                }
                doc.Regenerate();
                foreach (var pair in tags) PositionAutoTag(pair.Tag, pair.Entry);
                doc.Regenerate();
                foreach (var pair in tags)
                {
                    VerifyAutoTag(pair.Tag, pair.Entry, plane);
                    created.Add(IdValue(pair.Tag.Id));
                }
                return true;
            }, out var warnings);
            var result = new JObject
            {
                ["applied"] = true, ["viewId"] = payload["viewId"], ["created"] = created,
                ["placements"] = payload["placements"], ["problems"] = payload["problems"]
            };
            AddWarnings(result, warnings);
            return result;
        }
    }
}
