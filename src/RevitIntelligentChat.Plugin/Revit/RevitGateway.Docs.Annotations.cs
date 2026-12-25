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
            var levelNames = Strings(args, "levels");
            if (levelNames.Count > 0 && (Strings(args, "categories").Count == 0 || Ids(args, "elementIds").Count > 0 || Objects(args, "tags").Any()))
                throw new ToolFailure("levels works only with categories, without elementIds and tags.");
            var tagLevels = levelNames.Select(n => ResolveLevel(doc, n)).ToList();
            if (Bool(args, "autoLayout")) return PrepareAutoTags(doc, args);
            var explicitTags = Objects(args, "tags").ToList();
            if (explicitTags.Count > 0)
            {
                var payloadTags = new JArray();
                var previewTags = new List<string>();
                foreach (var item in explicitTags)
                {
                    var tagView = ResolveView(doc, item);
                    if (tagView == null) throw new ToolFailure("Could not determine the view for the tag.");
                    var itemElementId = OptLong(item, "elementId");
                    if (!itemElementId.HasValue) throw new ToolFailure("elementId is required for each item in tags.");
                    var element = doc.GetElement(MakeId(itemElementId.Value));
                    if (element == null) throw new ToolFailure("Element with id " + itemElementId.Value + " was not found.");
                    ElementType explicitTagType = null;
                    if (item["tagTypeId"] != null || !string.IsNullOrWhiteSpace(Str(item, "tagTypeName")))
                        explicitTagType = ResolveType(doc, item, typeof(ElementType), allowDefault: false, typeNameField: "tagTypeName", typeIdField: "tagTypeId", what: "tag type");
                    var entry = new JObject
                    {
                        ["viewId"] = IdValue(tagView.Id),
                        ["elementId"] = itemElementId.Value,
                    };
                    if (explicitTagType != null) entry["tagTypeId"] = IdValue(explicitTagType.Id);
                    if (item["headPoint"] != null)
                    {
                        PointForView(tagView, item["headPoint"]);
                        entry["headPoint"] = item["headPoint"].DeepClone();
                    }
                    var orientationText = Str(item, "orientation");
                    if (!string.IsNullOrWhiteSpace(orientationText))
                    {
                        if (element is Room)
                        {
                            SpatialElementTagOrientation roomOrientation;
                            if (!Enum.TryParse(orientationText, true, out roomOrientation))
                                throw new ToolFailure("orientation for a room tag must be Horizontal, Vertical, or Model.");
                            entry["roomOrientation"] = roomOrientation.ToString();
                        }
                        else
                        {
                            TagOrientation tagOrientation;
                            if (!Enum.TryParse(orientationText, true, out tagOrientation))
                                throw new ToolFailure("orientation must be Horizontal, Vertical, or AnyModelDirection.");
                            entry["orientation"] = tagOrientation.ToString();
                        }
                    }
                    if (item["rotationDeg"] != null && item["rotationDeg"].Type != JTokenType.Null)
                        entry["rotationRad"] = item["rotationDeg"].Value<double>() * Math.PI / 180.0;
                    else if (item["rotationRad"] != null && item["rotationRad"].Type != JTokenType.Null)
                        entry["rotationRad"] = item["rotationRad"].Value<double>();
                    if (item["hasLeader"] != null && item["hasLeader"].Type != JTokenType.Null)
                        entry["hasLeader"] = Bool(item, "hasLeader", false);
                    var endConditionText = Str(item, "leaderEndCondition");
                    if (!string.IsNullOrWhiteSpace(endConditionText))
                    {
                        LeaderEndCondition endCondition;
                        if (!Enum.TryParse(endConditionText, true, out endCondition))
                            throw new ToolFailure("leaderEndCondition must be Attached or Free.");
                        entry["leaderEndCondition"] = endCondition.ToString();
                    }
                    if (item["leaderEnd"] != null)
                    {
                        PointForView(tagView, item["leaderEnd"]);
                        entry["leaderEnd"] = item["leaderEnd"].DeepClone();
                    }
                    if (item["leaderElbow"] != null)
                    {
                        PointForView(tagView, item["leaderElbow"]);
                        entry["leaderElbow"] = item["leaderElbow"].DeepClone();
                    }
                    payloadTags.Add(entry);
                    previewTags.Add((explicitTagType != null ? explicitTagType.Name : "auto tag") + " for " + DescribeElement(doc, element) + " in view «" + tagView.Name + "»");
                }
                return Plan("Create tags: " + payloadTags.Count, previewTags.Take(20), new JObject { ["tags"] = payloadTags });
            }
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
                var tagged = new HashSet<long>(TaggedIdsOnView(doc, null).Select(IdValue));
                elements = elements.Where(e => !tagged.Contains(IdValue(e.Id))).ToList();
                if (elements.Count == 0)
                    return Plan("Tag elements", new[] { "All found elements already have tags in the project." }, new JObject(), "All found elements are already tagged in the project.");
            }
            // A plan also shows elements of other levels, for example windows of the floor below.
            var skippedLevels = new JArray();
            if (tagLevels.Count == 0 && elementIds.Count == 0 && view is ViewPlan plan && plan.GenLevel != null)
                tagLevels.Add(plan.GenLevel);
            string skippedText = null;
            if (tagLevels.Count > 0)
            {
                var other = elements.Select(e => new { Element = e, Level = ElementLevel(doc, e) })
                    .Where(x => x.Level != null && tagLevels.All(l => l.Id != x.Level.Id)).ToList();
                foreach (var group in other.GroupBy(x => IdValue(x.Level.Id)))
                    skippedLevels.Add(new JObject
                    {
                        ["level"] = group.First().Level.Name,
                        ["count"] = group.Count(),
                        ["elementIds"] = ToJArray(group.Take(100).Select(x => IdValue(x.Element.Id))),
                    });
                var otherIds = new HashSet<long>(other.Select(x => IdValue(x.Element.Id)));
                elements = elements.Where(e => !otherIds.Contains(IdValue(e.Id))).ToList();
                if (skippedLevels.Count > 0)
                    skippedText = "Skipped, on other levels: " + string.Join(", ", skippedLevels.Select(s => "«" + s["level"] + "» — " + s["count"])) +
                        ". Pass levels to tag them in this view.";
                if (elements.Count == 0)
                    return Plan("Tag elements", new[] { skippedText }, new JObject(), "No elements to tag on " + string.Join(", ", tagLevels.Select(l => "«" + l.Name + "»")) + ". " + skippedText);
            }
            ElementType tagType = null;
            if (args["tagTypeId"] != null || !string.IsNullOrWhiteSpace(Str(args, "tagTypeName")))
                tagType = ResolveType(doc, args, typeof(ElementType), allowDefault: false, typeNameField: "tagTypeName", typeIdField: "tagTypeId", what: "tag type");
            var lines = new List<string>
            {
                "View: «" + view.Name + "»",
                "Elements to tag: " + elements.Count,
                skippedText,
            };
            lines.AddRange(elements.Take(5).Select(e => DescribeElement(doc, e)));
            if (tagType != null) lines.Add("Tag type: " + (tagType.Name ?? ""));
            var payload = new JObject
            {
                ["viewId"] = IdValue(view.Id),
                ["elementIds"] = ToJArray(elements.Select(e => IdValue(e.Id))),
            };
            if (skippedLevels.Count > 0) payload["skippedOtherLevels"] = skippedLevels;
            if (tagType != null)
                payload["tagTypeId"] = IdValue(tagType.Id);
            return Plan("Tag elements: " + elements.Count, lines, payload);
        }

        /// <summary>The level an element belongs to, or null. LevelId is empty for beams, stairs and work-plane-based families.</summary>
        private static Level ElementLevel(Document doc, Element element)
        {
            if (doc.GetElement(element.LevelId) is Level own) return own;
            foreach (var id in new[] { BuiltInParameter.FAMILY_LEVEL_PARAM, BuiltInParameter.INSTANCE_REFERENCE_LEVEL_PARAM,
                BuiltInParameter.INSTANCE_SCHEDULE_ONLY_LEVEL_PARAM, BuiltInParameter.RBS_START_LEVEL_PARAM, BuiltInParameter.STAIRS_BASE_LEVEL_PARAM })
            {
                var parameter = element.get_Parameter(id);
                if (parameter != null && parameter.StorageType == StorageType.ElementId && doc.GetElement(parameter.AsElementId()) is Level level)
                    return level;
            }
            return null;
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
            if (Bool(payload, "autoLayout")) return ApplyAutoTags(doc, payload);
            var explicitItems = payload["tags"] as JArray;
            if (explicitItems != null)
            {
                var explicitIds = new JArray();
                var explicitProblems = new JArray();
                List<string> explicitWarnings;
                InTransaction(doc, "RevitIntelligentChat: create tags", () =>
                {
                    foreach (JObject item in explicitItems)
                    {
                        try
                        {
                            var tagView = doc.GetElement(MakeId((long)item["viewId"])) as View;
                            if (tagView == null) { explicitProblems.Add(new JObject { ["reason"] = "view not found" }); continue; }
                            var element = doc.GetElement(MakeId((long)item["elementId"]));
                            if (element == null) { explicitProblems.Add(new JObject { ["reason"] = "element not found", ["elementId"] = (long)item["elementId"] }); continue; }
                            var tagTypeId = item["tagTypeId"] != null ? MakeId((long)item["tagTypeId"]) : ElementId.InvalidElementId;
                            if (element is Room room)
                            {
                                var point = item["headPoint"] != null ? PointForView(tagView, item["headPoint"])
                                    : ((room.get_BoundingBox(null) is BoundingBoxXYZ rbox ? (rbox.Min + rbox.Max) / 2.0 : (room.Location as LocationPoint)?.Point) ?? XYZ.Zero);
                                var roomTag = doc.Create.NewRoomTag(new LinkElementId(room.Id), new UV(point.X, point.Y), tagView.Id);
                                if (roomTag == null) { explicitProblems.Add(new JObject { ["reason"] = "Revit did not create the room tag", ["elementId"] = (long)item["elementId"] }); continue; }
                                if (tagTypeId != ElementId.InvalidElementId && doc.GetElement(tagTypeId) is RoomTagType)
                                {
                                    try { roomTag.ChangeTypeId(tagTypeId); } catch (Exception) { }
                                }
                                if (item["headPoint"] != null) { try { roomTag.TagHeadPosition = point; } catch (Exception) { } }
                                if (item["roomOrientation"] != null)
                                {
                                    SpatialElementTagOrientation so;
                                    if (Enum.TryParse((string)item["roomOrientation"], true, out so))
                                    {
                                        try { roomTag.TagOrientation = so; } catch (Exception ex) { explicitProblems.Add(new JObject { ["elementId"] = (long)item["elementId"], ["what"] = "orientation", ["reason"] = ex.Message }); }
                                    }
                                }
#if REVIT2022_OR_LATER
                                if (item["rotationRad"] != null) { try { roomTag.RotationAngle = (double)item["rotationRad"]; } catch (Exception) { } }
#else
                                if (item["rotationRad"] != null && Math.Abs((double)item["rotationRad"]) > 1e-9) explicitProblems.Add(new JObject { ["elementId"] = (long)item["elementId"], ["what"] = "rotation", ["reason"] = "Room tag rotation requires Revit 2022 or later" });
#endif
                                if (item["hasLeader"] != null)
                                {
                                    try { roomTag.HasLeader = (bool)item["hasLeader"]; } catch (Exception ex) { explicitProblems.Add(new JObject { ["elementId"] = (long)item["elementId"], ["what"] = "hasLeader", ["reason"] = ex.Message }); }
                                    if (roomTag.HasLeader && item["leaderEnd"] != null) { try { roomTag.LeaderEnd = PointForView(tagView, item["leaderEnd"]); } catch (Exception) { } }
                                    if (roomTag.HasLeader && item["leaderElbow"] != null) { try { roomTag.LeaderElbow = PointForView(tagView, item["leaderElbow"]); } catch (Exception) { } }
                                }
                                explicitIds.Add(IdValue(roomTag.Id));
                                continue;
                            }
                            var reference = ReferenceForTag(element, tagView);
                            if (reference == null) { explicitProblems.Add(new JObject { ["elementId"] = (long)item["elementId"], ["reason"] = "no reference found for tagging" }); continue; }
                            XYZ tagPoint;
                            if (item["headPoint"] != null) tagPoint = PointForView(tagView, item["headPoint"]);
                            else
                            {
                                var box2 = element.get_BoundingBox(tagView) ?? element.get_BoundingBox(null);
                                tagPoint = box2 != null ? (box2.Min + box2.Max) / 2.0 : XYZ.Zero;
                                if (tagView is ViewPlan plan) tagPoint = new XYZ(tagPoint.X, tagPoint.Y, plan.GenLevel?.Elevation ?? 0);
                                else tagPoint = tagPoint - tagView.ViewDirection * (tagPoint - tagView.Origin).DotProduct(tagView.ViewDirection);
                            }
                            TagOrientation tagOrientation = TagOrientation.Horizontal;
                            if (item["orientation"] != null) Enum.TryParse((string)item["orientation"], true, out tagOrientation);
                            IndependentTag newTag;
                            if (tagTypeId != ElementId.InvalidElementId)
                                newTag = IndependentTag.Create(doc, tagTypeId, tagView.Id, reference, false, tagOrientation, tagPoint);
                            else
                                newTag = IndependentTag.Create(doc, tagView.Id, reference, false, TagMode.TM_ADDBY_CATEGORY, tagOrientation, tagPoint);
                            if (newTag == null) { explicitProblems.Add(new JObject { ["elementId"] = (long)item["elementId"], ["reason"] = "Revit did not create the tag" }); continue; }
                            if (item["headPoint"] != null) { try { newTag.TagHeadPosition = tagPoint; } catch (Exception) { } }
#if REVIT2022_OR_LATER
                            if (item["rotationRad"] != null) { try { newTag.RotationAngle = (double)item["rotationRad"]; } catch (Exception ex) { explicitProblems.Add(new JObject { ["elementId"] = (long)item["elementId"], ["what"] = "rotation", ["reason"] = ex.Message }); } }
#else
                            if (item["rotationRad"] != null && Math.Abs((double)item["rotationRad"]) > 1e-9) explicitProblems.Add(new JObject { ["elementId"] = (long)item["elementId"], ["what"] = "rotation", ["reason"] = "Tag rotation requires Revit 2022 or later" });
#endif
                            if (item["hasLeader"] != null)
                            {
                                try { newTag.HasLeader = (bool)item["hasLeader"]; } catch (Exception ex) { explicitProblems.Add(new JObject { ["elementId"] = (long)item["elementId"], ["what"] = "hasLeader", ["reason"] = ex.Message }); }
                                if (newTag.HasLeader && item["leaderEndCondition"] != null)
                                {
                                    LeaderEndCondition endCondition;
                                    if (Enum.TryParse((string)item["leaderEndCondition"], true, out endCondition))
                                    {
                                        try { newTag.LeaderEndCondition = endCondition; } catch (Exception ex) { explicitProblems.Add(new JObject { ["elementId"] = (long)item["elementId"], ["what"] = "leaderEndCondition", ["reason"] = ex.Message }); }
                                    }
                                }
#if REVIT2023_OR_LATER
                                Reference leaderRef = reference;
                                try { var refsList = newTag.GetTaggedReferences(); if (refsList != null && refsList.Count > 0) leaderRef = refsList[0]; } catch (Exception) { }
                                if (newTag.HasLeader && item["leaderEnd"] != null) { try { newTag.SetLeaderEnd(leaderRef, PointForView(tagView, item["leaderEnd"])); } catch (Exception ex) { explicitProblems.Add(new JObject { ["elementId"] = (long)item["elementId"], ["what"] = "leaderEnd", ["reason"] = ex.Message }); } }
                                if (newTag.HasLeader && item["leaderElbow"] != null) { try { newTag.SetLeaderElbow(leaderRef, PointForView(tagView, item["leaderElbow"])); } catch (Exception ex) { explicitProblems.Add(new JObject { ["elementId"] = (long)item["elementId"], ["what"] = "leaderElbow", ["reason"] = ex.Message }); } }
#else
                                if (newTag.HasLeader && item["leaderEnd"] != null) { try { newTag.LeaderEnd = PointForView(tagView, item["leaderEnd"]); } catch (Exception ex) { explicitProblems.Add(new JObject { ["elementId"] = (long)item["elementId"], ["what"] = "leaderEnd", ["reason"] = ex.Message }); } }
                                if (newTag.HasLeader && item["leaderElbow"] != null) { try { newTag.LeaderElbow = PointForView(tagView, item["leaderElbow"]); } catch (Exception ex) { explicitProblems.Add(new JObject { ["elementId"] = (long)item["elementId"], ["what"] = "leaderElbow", ["reason"] = ex.Message }); } }
#endif
                            }
                            explicitIds.Add(IdValue(newTag.Id));
                        }
                        catch (Exception ex)
                        {
                            explicitProblems.Add(new JObject { ["elementId"] = item["elementId"], ["reason"] = ex.Message });
                        }
                    }
                    return 0;
                }, out explicitWarnings);
                var explicitResult = new JObject { ["applied"] = explicitIds.Count > 0, ["created"] = explicitIds };
                if (explicitProblems.Count > 0) explicitResult["problems"] = new JArray(explicitProblems.Take(50));
                AddWarnings(explicitResult, explicitWarnings);
                return explicitResult;
            }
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
            if (payload["skippedOtherLevels"] != null) result["skippedOtherLevels"] = payload["skippedOtherLevels"].DeepClone();
            if (problems.Count > 0) result["problems"] = new JArray(problems.Take(50));
            AddWarnings(result, warnings);
            return result;
        }

        // ---- create_text_notes ----

        private static bool TryParseTextLeaderType(string text, out TextNoteLeaderTypes leaderType)
        {
            leaderType = TextNoteLeaderTypes.TNLT_STRAIGHT_L;
            if (string.IsNullOrWhiteSpace(text)) return true;
            switch (text.Trim().ToLowerInvariant())
            {
                case "straightleft": case "straight_l": case "left": leaderType = TextNoteLeaderTypes.TNLT_STRAIGHT_L; return true;
                case "straightright": case "straight_r": case "right": leaderType = TextNoteLeaderTypes.TNLT_STRAIGHT_R; return true;
                case "arcleft": case "arc_l": leaderType = TextNoteLeaderTypes.TNLT_ARC_L; return true;
                case "arcright": case "arc_r": leaderType = TextNoteLeaderTypes.TNLT_ARC_R; return true;
            }
            return Enum.TryParse(text, true, out leaderType);
        }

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
                var entry = new JObject
                {
                    ["viewId"] = IdValue(view.Id),
                    ["text"] = text,
                    ["point"] = item["point"].DeepClone(),
                    ["textTypeId"] = IdValue(textType.Id),
                };
                var hAlign = Str(item, "hAlign");
                if (!string.IsNullOrWhiteSpace(hAlign))
                {
                    HorizontalTextAlignment ha;
                    if (!Enum.TryParse(hAlign, true, out ha)) throw new ToolFailure("hAlign must be Left, Center, or Right.");
                    entry["hAlign"] = ha.ToString();
                }
                var vAlign = Str(item, "vAlign");
                if (!string.IsNullOrWhiteSpace(vAlign))
                {
                    VerticalTextAlignment va;
                    if (!Enum.TryParse(vAlign, true, out va)) throw new ToolFailure("vAlign must be Top, Middle, or Bottom.");
                    entry["vAlign"] = va.ToString();
                }
                if (item["rotationDeg"] != null && item["rotationDeg"].Type != JTokenType.Null)
                {
                    entry["rotationRad"] = item["rotationDeg"].Value<double>() * Math.PI / 180.0;
                }
                else if (item["rotationRad"] != null && item["rotationRad"].Type != JTokenType.Null)
                {
                    entry["rotationRad"] = item["rotationRad"].Value<double>();
                }
                if (item["keepRotatedTextReadable"] != null && item["keepRotatedTextReadable"].Type != JTokenType.Null)
                    entry["keepReadable"] = Bool(item, "keepRotatedTextReadable", true);
                var leaders = item["leaders"] as JArray;
                if (leaders != null && leaders.Count > 0)
                {
                    var leaderEntries = new JArray();
                    foreach (var leaderToken in leaders)
                    {
                        var leaderItem = leaderToken as JObject;
                        if (leaderItem == null) throw new ToolFailure("Each leader must be an object with end and optional elbow/type.");
                        TextNoteLeaderTypes lt;
                        if (!TryParseTextLeaderType(Str(leaderItem, "type"), out lt))
                            throw new ToolFailure("leaders type must be straightLeft, straightRight, arcLeft, arcRight or a TextNoteLeaderTypes name.");
                        var leaderEntry = new JObject { ["type"] = lt.ToString() };
                        if (leaderItem["end"] != null)
                        {
                            PointForView(view, leaderItem["end"]);
                            leaderEntry["end"] = leaderItem["end"].DeepClone();
                        }
                        if (leaderItem["elbow"] != null)
                        {
                            PointForView(view, leaderItem["elbow"]);
                            leaderEntry["elbow"] = leaderItem["elbow"].DeepClone();
                        }
                        leaderEntries.Add(leaderEntry);
                    }
                    entry["leaders"] = leaderEntries;
                }
                payloadItems.Add(entry);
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
                        TextNote note;
                        if (item["hAlign"] != null || item["vAlign"] != null || item["rotationRad"] != null || item["keepReadable"] != null)
                        {
                            var options = new TextNoteOptions { TypeId = MakeId((long)item["textTypeId"]) };
                            HorizontalTextAlignment ha;
                            if (item["hAlign"] != null && Enum.TryParse((string)item["hAlign"], true, out ha)) options.HorizontalAlignment = ha;
                            VerticalTextAlignment va;
                            if (item["vAlign"] != null && Enum.TryParse((string)item["vAlign"], true, out va)) options.VerticalAlignment = va;
                            if (item["rotationRad"] != null) options.Rotation = (double)item["rotationRad"];
                            if (item["keepReadable"] != null) options.KeepRotatedTextReadable = (bool)item["keepReadable"];
                            note = TextNote.Create(doc, view.Id, point, (string)item["text"], options);
                        }
                        else
                        {
                            note = TextNote.Create(doc, view.Id, point, (string)item["text"], MakeId((long)item["textTypeId"]));
                        }
                        if (note != null)
                        {
                            ids.Add(IdValue(note.Id));
                            var leaderItems = item["leaders"] as JArray;
                            if (leaderItems != null)
                            {
                                foreach (JObject leaderItem in leaderItems)
                                {
                                    TextNoteLeaderTypes lt;
                                    if (!TryParseTextLeaderType(leaderItem["type"] != null ? (string)leaderItem["type"] : null, out lt)) continue;
                                    var leader = note.AddLeader(lt);
                                    if (leader == null) continue;
                                    if (leaderItem["end"] != null) leader.End = PointForView(view, leaderItem["end"]);
                                    if (leaderItem["elbow"] != null) leader.Elbow = PointForView(view, leaderItem["elbow"]);
                                }
                            }
                        }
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

        private static GraphicsStyle ResolveLineStyle(Document doc, string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return null;
            var wanted = name.Trim();
            var styles = new FilteredElementCollector(doc).OfClass(typeof(GraphicsStyle)).Cast<GraphicsStyle>().ToList();
            return styles.FirstOrDefault(s => string.Equals(s.Name ?? "", wanted, StringComparison.OrdinalIgnoreCase))
                ?? styles.FirstOrDefault(s => s.GraphicsStyleCategory != null && string.Equals(s.GraphicsStyleCategory.Name ?? "", wanted, StringComparison.OrdinalIgnoreCase));
        }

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
                var arc = Bool(item, "arc", false);
                var fullCircle = Bool(item, "fullCircle", false);
                if (!fullCircle && (points == null || points.Count < 2)) throw new ToolFailure("A line must have at least two points (points, mm).");
                if (arc && !fullCircle && points.Count != 3) throw new ToolFailure("An arc must have exactly three points (start, middle, end).");
                if (points != null) foreach (var p in points) PointForView(view, p);
                var closed = Bool(item, "closed", false);
                var entry = new JObject
                {
                    ["viewId"] = IdValue(view.Id),
                    ["points"] = points != null ? points.DeepClone() : new JArray(),
                    ["closed"] = closed,
                    ["arc"] = arc,
                };
                if (fullCircle)
                {
                    if (item["center"] == null) throw new ToolFailure("fullCircle requires center (mm).");
                    if (item["radiusMm"] == null && item["radius"] == null) throw new ToolFailure("fullCircle requires radiusMm.");
                    ToXyz(item["center"]);
                    entry["fullCircle"] = true;
                    entry["center"] = item["center"].DeepClone();
                    entry["radiusMm"] = item["radiusMm"] != null ? item["radiusMm"].Value<double>() : item["radius"].Value<double>();
                }
                var styleName = Str(item, "lineStyleName");
                if (!string.IsNullOrWhiteSpace(styleName))
                {
                    var style = ResolveLineStyle(doc, styleName);
                    if (style == null) throw new ToolFailure("Line style not found: " + styleName);
                    entry["lineStyleId"] = IdValue(style.Id);
                }
                payloadItems.Add(entry);
                preview.Add((fullCircle ? "Circle" : arc ? "Arc" : "Line") + " with " + (points != null ? points.Count : 0) + " points" + (closed ? " (closed)" : "") + " in view «" + view.Name + "»");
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
                        var points = item["points"] != null ? ((JArray)item["points"]).Select(t => PointForView(view, t)).ToList() : new List<XYZ>();
                        GraphicsStyle style = item["lineStyleId"] != null ? doc.GetElement(MakeId((long)item["lineStyleId"])) as GraphicsStyle : null;
                        if (item["fullCircle"] != null && (bool)item["fullCircle"])
                        {
                            var center = ToXyz(item["center"]);
                            var radiusFeet = FromMm((double)item["radiusMm"]);
                            XYZ xDir = null, yDir = null;
                            try { xDir = view.RightDirection != null ? view.RightDirection.Normalize() : null; } catch (Exception) { }
                            try { yDir = view.UpDirection != null ? view.UpDirection.Normalize() : null; } catch (Exception) { }
                            if (xDir == null) xDir = XYZ.BasisX;
                            if (yDir == null) yDir = XYZ.BasisY;
                            Curve circleCurve;
                            try { circleCurve = Arc.Create(center, radiusFeet, 0, 2.0 * Math.PI, xDir, yDir); }
                            catch (Exception) { circleCurve = Ellipse.CreateCurve(center, radiusFeet, radiusFeet, xDir, yDir, 0, 2.0 * Math.PI); }
                            var detail = doc.Create.NewDetailCurve(view, circleCurve);
                            if (detail != null)
                            {
                                if (style != null) { try { detail.LineStyle = style; } catch (Exception) { } }
                                ids.Add(IdValue(detail.Id));
                            }
                            continue;
                        }
                        if (item["arc"] != null && (bool)item["arc"])
                        {
                            var curve = Arc.Create(points[0], points[1], points[2]);
                            var detail = doc.Create.NewDetailCurve(view, curve);
                            if (detail != null)
                            {
                                if (style != null) { try { detail.LineStyle = style; } catch (Exception) { } }
                                ids.Add(IdValue(detail.Id));
                            }
                            continue;
                        }
                        if (item["closed"] != null && (bool)item["closed"] && points.Count > 2)
                            points.Add(points[0]);
                        for (var i = 0; i < points.Count - 1; i++)
                        {
                            if (points[i].IsAlmostEqualTo(points[i + 1])) continue;
                            var curve = Line.CreateBound(points[i], points[i + 1]);
                            var detail = doc.Create.NewDetailCurve(view, curve);
                            if (detail != null)
                            {
                                if (style != null) { try { detail.LineStyle = style; } catch (Exception) { } }
                                ids.Add(IdValue(detail.Id));
                            }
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

        private RevitWritePlan PrepareCreateModelLines(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var lines = Objects(args, "lines").ToList();
            if (lines.Count == 0) throw new ToolFailure("No lines (lines) specified.");
            var payloadItems = new JArray();
            var preview = new List<string>();
            foreach (var item in lines)
            {
                var view = ResolveView(doc, item);
                if (view == null) throw new ToolFailure("Could not determine the view for the model line.");
                var points = item["points"] as JArray;
                if (points == null || points.Count < 2) throw new ToolFailure("A model line must have at least two points (points, mm).");
                foreach (var p in points) PointForView(view, p);
                var closed = Bool(item, "closed", false);
                var entry = new JObject
                {
                    ["viewId"] = IdValue(view.Id),
                    ["points"] = points.DeepClone(),
                    ["closed"] = closed,
                };
                var styleName = Str(item, "lineStyleName");
                if (!string.IsNullOrWhiteSpace(styleName))
                {
                    var style = ResolveLineStyle(doc, styleName);
                    if (style == null) throw new ToolFailure("Line style not found: " + styleName);
                    entry["lineStyleId"] = IdValue(style.Id);
                }
                else if (item["lineStyleId"] != null)
                {
                    entry["lineStyleId"] = item["lineStyleId"].DeepClone();
                }
                payloadItems.Add(entry);
                preview.Add("Model line with " + points.Count + " points" + (closed ? " (closed)" : "") + " in view " + view.Name);
            }
            return Plan("Create model lines: " + payloadItems.Count, preview.Take(20), new JObject { ["lines"] = payloadItems });
        }

        private JObject ApplyCreateModelLines(UIApplication app, JObject payload)
        {
            var doc = RequireDoc(app);
            var items = (payload["lines"] as JArray) ?? new JArray();
            var ids = new List<long>();
            var problems = new JArray();
            List<string> warnings;
            InTransaction(doc, "RevitIntelligentChat: model lines", () =>
            {
                foreach (JObject item in items)
                {
                    try
                    {
                        var view = doc.GetElement(MakeId((long)item["viewId"])) as View;
                        if (view == null) { problems.Add(new JObject { ["reason"] = "view not found" }); continue; }
                        var points = item["points"] != null ? ((JArray)item["points"]).Select(t => PointForView(view, t)).ToList() : new List<XYZ>();
                        GraphicsStyle style = item["lineStyleId"] != null ? doc.GetElement(MakeId((long)item["lineStyleId"])) as GraphicsStyle : null;
                        if (item["closed"] != null && (bool)item["closed"] && points.Count > 2)
                            points.Add(points[0]);
                        var viewNormal = view.ViewDirection.Normalize();
                        for (var i = 0; i < points.Count - 1; i++)
                        {
                            if (points[i].IsAlmostEqualTo(points[i + 1])) continue;
                            var curve = Line.CreateBound(points[i], points[i + 1]);
                            var xAxis = (points[i + 1] - points[i]).Normalize();
                            var yAxis = viewNormal.CrossProduct(xAxis).Normalize();
                            var plane = Plane.CreateByOriginAndBasis(points[i], xAxis, yAxis);
                            var sketchPlane = SketchPlane.Create(doc, plane);
                            var modelLine = doc.Create.NewModelCurve(curve, sketchPlane);
                            if (modelLine != null)
                            {
                                if (style != null) { try { modelLine.LineStyle = style; } catch (Exception) { } }
                                ids.Add(IdValue(modelLine.Id));
                            }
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
                if (type == null && !masking) type = allTypes.FirstOrDefault();
                if (type == null && allTypes.Count == 0) throw new ToolFailure("The project has no filled region types (FilledRegionType).");
                payloadItems.Add(new JObject
                {
                    ["viewId"] = IdValue(view.Id),
                    ["points"] = points.DeepClone(),
                    ["typeId"] = type != null ? IdValue(type.Id) : IdValue(ElementId.InvalidElementId),
                    ["masking"] = masking,
                });
                preview.Add((masking ? "Masking region" : "Filled region") + " with " + points.Count + " points, type «" + (type != null ? type.Name : "masking") + "» in view «" + view.Name + "»");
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
                        var regionTypeId = MakeId((long)item["typeId"]);
                        FilledRegion region = null;
                        try
                        {
                            region = FilledRegion.Create(doc, regionTypeId, view.Id, new List<CurveLoop> { loop });
                        }
                        catch (Exception ex)
                        {
                            if (item["masking"] != null && (bool)item["masking"] && regionTypeId == ElementId.InvalidElementId)
                            {
                                var fallback = new FilteredElementCollector(doc).OfClass(typeof(FilledRegionType)).Cast<FilledRegionType>()
                                    .FirstOrDefault(t => (t.Name ?? "").IndexOf("черн", StringComparison.OrdinalIgnoreCase) >= 0 || (t.Name ?? "").IndexOf("black", StringComparison.OrdinalIgnoreCase) >= 0)
                                    ?? new FilteredElementCollector(doc).OfClass(typeof(FilledRegionType)).Cast<FilledRegionType>().FirstOrDefault();
                                if (fallback != null) region = FilledRegion.Create(doc, fallback.Id, view.Id, new List<CurveLoop> { loop });
                                else throw new ToolFailure(ex.Message);
                            }
                            else throw;
                        }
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

        // ---- create_dimension_types ----

        private RevitWritePlan PrepareCreateDimensionTypes(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var types = Objects(args, "types").ToList();
            if (types.Count == 0) throw new ToolFailure("No dimension types (types) specified.");
            var payloadItems = new JArray();
            var preview = new List<string>();
            foreach (var item in types)
            {
                var name = RequiredStr(item, "name");
                if (string.IsNullOrWhiteSpace(name)) throw new ToolFailure("A dimension type requires name.");
                var entry = new JObject { ["name"] = name };
                var styleText = Str(item, "styleType");
                if (!string.IsNullOrWhiteSpace(styleText))
                {
                    DimensionStyleType style;
                    if (!Enum.TryParse(styleText, true, out style)) throw new ToolFailure("styleType must be a DimensionStyleType name.");
                    entry["styleType"] = style.ToString();
                }
                var baseId = OptLong(item, "baseTypeId");
                if (baseId.HasValue)
                {
                    var baseType = doc.GetElement(MakeId(baseId.Value)) as DimensionType;
                    if (baseType == null) throw new ToolFailure("Base dimension type with id " + baseId.Value + " not found.");
                    entry["baseTypeId"] = IdValue(baseType.Id);
                }
                var baseName = Str(item, "baseTypeName");
                if (!string.IsNullOrWhiteSpace(baseName)) entry["baseTypeName"] = baseName;
                if (item["unitsFormat"] is JObject uf) entry["unitsFormat"] = uf.DeepClone();
                if (item["alternateUnitsFormat"] is JObject af) entry["alternateUnitsFormat"] = af.DeepClone();
                if (item["alternateUnits"] != null && item["alternateUnits"].Type != JTokenType.Null) entry["alternateUnits"] = item["alternateUnits"].ToString();
                if (item["prefix"] != null) entry["prefix"] = item["prefix"].ToString();
                if (item["suffix"] != null) entry["suffix"] = item["suffix"].ToString();
                if (item["alternateUnitsPrefix"] != null) entry["alternateUnitsPrefix"] = item["alternateUnitsPrefix"].ToString();
                if (item["alternateUnitsSuffix"] != null) entry["alternateUnitsSuffix"] = item["alternateUnitsSuffix"].ToString();
                payloadItems.Add(entry);
                preview.Add("Dimension type «" + name + "»" + (string.IsNullOrWhiteSpace(styleText) ? "" : " (" + styleText + ")"));
            }
            return Plan("Create dimension types: " + payloadItems.Count, preview.Take(20), new JObject { ["types"] = payloadItems });
        }

        private static void ApplyFormatOptionsFromJson(DimensionType dt, JObject obj, bool alternate)
        {
            if (obj == null) return;
            var fo = alternate ? dt.GetAlternateUnitsFormatOptions() : dt.GetUnitsFormatOptions();
            if (obj["useDefault"] != null) fo.UseDefault = (bool)obj["useDefault"];
            if (!fo.UseDefault || obj.Count > 1)
            {
#if REVIT2022_OR_LATER
                if (obj["unitTypeId"] != null && !string.IsNullOrWhiteSpace((string)obj["unitTypeId"]))
                {
                    try { fo.SetUnitTypeId(new ForgeTypeId((string)obj["unitTypeId"])); } catch (Exception) { }
                }
                if (obj["symbolTypeId"] != null)
                {
                    var sym = (string)obj["symbolTypeId"];
                    if (!string.IsNullOrWhiteSpace(sym)) { try { fo.SetSymbolTypeId(new ForgeTypeId(sym)); } catch (Exception) { } }
                }
#endif
                if (obj["roundingMethod"] != null)
                {
                    RoundingMethod rm;
                    if (Enum.TryParse((string)obj["roundingMethod"], true, out rm)) fo.RoundingMethod = rm;
                }
                if (obj["useDigitGrouping"] != null) fo.UseDigitGrouping = (bool)obj["useDigitGrouping"];
                if (obj["usePlusPrefix"] != null) fo.UsePlusPrefix = (bool)obj["usePlusPrefix"];
                if (obj["suppressSpaces"] != null) fo.SuppressSpaces = (bool)obj["suppressSpaces"];
                if (obj["suppressLeadingZeros"] != null) fo.SuppressLeadingZeros = (bool)obj["suppressLeadingZeros"];
                if (obj["suppressTrailingZeros"] != null) fo.SuppressTrailingZeros = (bool)obj["suppressTrailingZeros"];
                if (obj["accuracy"] != null) fo.Accuracy = (double)obj["accuracy"];
            }
            if (alternate) dt.SetAlternateUnitsFormatOptions(fo);
            else dt.SetUnitsFormatOptions(fo);
        }

        private JObject ApplyCreateDimensionTypes(UIApplication app, JObject payload)
        {
            var doc = RequireDoc(app);
            var items = (payload["types"] as JArray) ?? new JArray();
            var created = new JArray();
            List<string> warnings;
            InTransaction(doc, "RevitIntelligentChat: dimension types", () =>
            {
                var allTypes = new FilteredElementCollector(doc).WhereElementIsElementType().Cast<ElementType>().OfType<DimensionType>().ToList();
                foreach (JObject item in items)
                {
                    var name = (string)item["name"];
                    DimensionStyleType style = DimensionStyleType.Linear;
                    var hasStyle = item["styleType"] != null && Enum.TryParse((string)item["styleType"], true, out style);
                    DimensionType existing = allTypes.FirstOrDefault(t => string.Equals(t.Name ?? "", name, StringComparison.OrdinalIgnoreCase) && (!hasStyle || t.StyleType == style));
                    DimensionType dt;
                    var wasCreated = false;
                    if (existing != null) dt = existing;
                    else
                    {
                        DimensionType baseType = null;
                        if (item["baseTypeId"] != null) baseType = doc.GetElement(MakeId((long)item["baseTypeId"])) as DimensionType;
                        if (baseType == null && item["baseTypeName"] != null)
                        {
                            var bn = (string)item["baseTypeName"];
                            baseType = allTypes.FirstOrDefault(t => string.Equals(t.Name ?? "", bn, StringComparison.OrdinalIgnoreCase) && (!hasStyle || t.StyleType == style))
                                ?? allTypes.FirstOrDefault(t => string.Equals(t.Name ?? "", bn, StringComparison.OrdinalIgnoreCase));
                        }
                        if (baseType == null && hasStyle)
                            baseType = allTypes.FirstOrDefault(t => t.StyleType == style && t.ParametersMap != null && t.ParametersMap.Size > 0)
                                ?? allTypes.FirstOrDefault(t => t.StyleType == style);
                        if (baseType == null)
                            baseType = allTypes.FirstOrDefault(t => t.StyleType == DimensionStyleType.Linear && t.ParametersMap != null && t.ParametersMap.Size > 0)
                                ?? allTypes.FirstOrDefault();
                        if (baseType == null) throw new ToolFailure("The project has no dimension types to duplicate.");
                        dt = baseType.Duplicate(name) as DimensionType;
                        if (dt == null) throw new ToolFailure("Revit did not duplicate the dimension type " + name + ".");
                        doc.Regenerate();
                        if (!string.Equals(dt.Name ?? "", name, StringComparison.Ordinal)) dt.Name = name;
                        doc.Regenerate();
                        wasCreated = true;
                    }
#if REVIT2022_OR_LATER
                    if (item["prefix"] != null) dt.Prefix = (string)item["prefix"];
                    if (item["suffix"] != null) dt.Suffix = (string)item["suffix"];
                    if (item["alternateUnitsPrefix"] != null) dt.AlternateUnitsPrefix = (string)item["alternateUnitsPrefix"];
                    if (item["alternateUnitsSuffix"] != null) dt.AlternateUnitsSuffix = (string)item["alternateUnitsSuffix"];
#endif
                    if (item["alternateUnits"] != null)
                    {
                        AlternateUnits au;
                        if (Enum.TryParse((string)item["alternateUnits"], true, out au)) dt.AlternateUnits = au;
                    }
                    ApplyFormatOptionsFromJson(dt, item["unitsFormat"] as JObject, false);
                    ApplyFormatOptionsFromJson(dt, item["alternateUnitsFormat"] as JObject, true);
                    var entry = new JObject { ["id"] = IdValue(dt.Id), ["name"] = dt.Name ?? name, ["styleType"] = dt.StyleType.ToString(), ["created"] = wasCreated };
                    created.Add(entry);
                    allTypes.Add(dt);
                }
                return 0;
            }, out warnings);
            var result = new JObject { ["applied"] = created.Count > 0, ["types"] = created };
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
                        // Revit accepts a face that is not square to the dimension, but the value is then wrong.
                        if (dimensionDirection != null && (normal == null || !DimensionRules.FaceIsSquare(normal.DotProduct(dimensionDirection))))
                            continue;
                        if (fallback == null)
                            fallback = face.Reference;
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
                    if (curve != null && curve.Reference != null && fallback == null &&
                        (dimensionDirection == null || (curve is Line line && DimensionRules.LineIsSquare(line.Direction.DotProduct(dimensionDirection)))))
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
                if (!DimensionRules.FaceIsSquare(Math.Max(ax, Math.Max(ay, az))))
                    return null;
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

        private static bool DatumIsSquare(Element datum, XYZ direction)
        {
            if (datum is Grid grid)
                return !(grid.Curve is Line line) || DimensionRules.LineIsSquare(line.Direction.DotProduct(direction));
            return DimensionRules.FaceIsSquare((datum is ReferencePlane plane ? plane.GetPlane().Normal : XYZ.BasisZ).DotProduct(direction));
        }

        private static bool IsRoundRun(MEPCurve run)
        {
            try { return run.ConnectorManager.Connectors.Cast<Connector>().Any(c => c.ConnectorType == ConnectorType.End && c.Shape == ConnectorProfileType.Round); }
            catch (Exception) { return false; }
        }

        /// <summary>The centre line of a round duct, pipe or conduit: its only flat faces are the ends.</summary>
        private static Reference RunAxisReference(MEPCurve run, View view, XYZ dimensionDirection)
        {
            var axis = (run.Location as LocationCurve)?.Curve as Line;
            if (axis == null || (dimensionDirection != null && !DimensionRules.LineIsSquare(axis.Direction.DotProduct(dimensionDirection))))
                return null;
            var geometry = run.get_Geometry(new Options { View = view, ComputeReferences = true, IncludeNonVisibleObjects = true });
            return geometry?.OfType<Line>().FirstOrDefault(l => l.Reference != null && l.Direction.CrossProduct(axis.Direction).GetLength() < 1e-6 &&
                (l.Origin - axis.Origin).CrossProduct(axis.Direction).GetLength() < 1e-3)?.Reference;
        }

        /// <summary>Two runs seen end-on are only points: Revit turns their dimension to the shortest distance on the next edit.</summary>
        private static bool RunsSeenEndOn(List<Element> elements, View view, XYZ direction)
        {
            var points = new List<XYZ>();
            foreach (var element in elements)
            {
                if (!(element is MEPCurve run) || !IsRoundRun(run) || !((run.Location as LocationCurve)?.Curve is Line line) || !DimensionRules.FaceIsSquare(line.Direction.DotProduct(view.ViewDirection)))
                    return false;
                points.Add(line.Origin);
            }
            return points.Any(p => (p - points[0]).DotProduct(view.ViewDirection.CrossProduct(direction)) is double off && Math.Abs(off) > FromMm(0.1));
        }

        private static Reference GetDimensionReference(Element element, View view, XYZ dimensionDirection = null)
        {
            // Datum elements (grids, levels, reference planes) are dimensioned via their element reference.
            if (element is Grid || element is Level || element is ReferencePlane)
            {
                if (dimensionDirection != null && !DatumIsSquare(element, dimensionDirection))
                    return null;
                try
                {
                    var datumReference = new Reference(element);
                    if (datumReference != null)
                        return datumReference;
                }
                catch (Exception)
                {
                }
            }
            // Along the run its ends are measured, like any other face.
            if (element is MEPCurve run && IsRoundRun(run) && RunAxisReference(run, view, dimensionDirection) is Reference axisReference)
                return axisReference;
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

        private static XYZ ElementCenter(Element element, View view = null)
        {
            if (element is Grid grid)
            {
                try
                {
                    Curve curve = null;
                    if (view != null)
                    {
                        var curves = grid.GetCurvesInView(DatumExtentType.Model, view);
                        if (curves == null || curves.Count == 0)
                            curves = grid.GetCurvesInView(DatumExtentType.ViewSpecific, view);
                        if (curves != null && curves.Count > 0)
                            curve = curves[0];
                    }
                    if (curve == null)
                        curve = grid.Curve;
                    if (curve != null)
                        return (curve.GetEndPoint(0) + curve.GetEndPoint(1)) / 2.0;
                }
                catch (Exception)
                {
                }
            }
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
                var referenceTokens = item["references"] as JArray;
                if (referenceTokens != null && referenceTokens.Count > 0)
                {
                    var stableRefs = new JArray();
                    foreach (var token in referenceTokens)
                    {
                        var s = token.Type == JTokenType.String ? (string)token : (token is JObject o && o["stable"] != null ? (string)o["stable"] : null);
                        if (string.IsNullOrWhiteSpace(s)) throw new ToolFailure("Each dimension reference must be a stable reference string or an object with stable.");
                        stableRefs.Add(s);
                    }
                    var kind = (Str(item, "kind") ?? "linear").ToLowerInvariant();
                    if (kind != "linear" && kind != "angular" && kind != "spot") throw new ToolFailure("Reference-based dimensions support kind=linear, kind=angular, or kind=spot.");
                    var refEntry = new JObject
                    {
                        ["viewId"] = IdValue(view.Id),
                        ["kind"] = kind,
                        ["references"] = stableRefs,
                    };
                    if (kind == "linear")
                    {
                        var lineObj = item["line"] as JObject;
                        JToken originToken = lineObj != null ? lineObj["origin"] : item["lineOrigin"];
                        JToken dirToken = lineObj != null ? lineObj["direction"] : item["lineDirection"];
                        if (originToken == null || dirToken == null) throw new ToolFailure("A linear reference dimension requires line {origin, direction} (mm).");
                        var refOrigin = ToXyz(originToken);
                        var refDirection = ToXyz(dirToken);
                        if (refDirection.GetLength() < 1e-9) throw new ToolFailure("Dimension line direction must be non-zero.");
                        refEntry["lineOrigin"] = originToken.DeepClone();
                        refEntry["lineDirection"] = dirToken.DeepClone();
                    }
                    else if (kind == "angular")
                    {
                        var arcObj = item["arc"] as JObject;
                        if (arcObj == null) throw new ToolFailure("An angular dimension requires arc {center, radiusMm, normal, xDir, startAngle, endAngle}.");
                        if (arcObj["center"] == null || arcObj["radiusMm"] == null || arcObj["normal"] == null || arcObj["xDir"] == null)
                            throw new ToolFailure("An angular dimension arc requires center, radiusMm, normal, and xDir.");
                        ToXyz(arcObj["center"]);
                        ToXyz(arcObj["normal"]);
                        ToXyz(arcObj["xDir"]);
                        if (arcObj["radiusMm"].Value<double>() <= 0) throw new ToolFailure("Angular dimension arc radiusMm must be positive.");
                        if (arcObj["startAngle"] == null || arcObj["endAngle"] == null) throw new ToolFailure("An angular dimension arc requires startAngle and endAngle (radians).");
                        refEntry["arc"] = arcObj.DeepClone();
                    }
                    else
                    {
                        if (stableRefs.Count != 1) throw new ToolFailure("A spot dimension requires exactly one reference.");
                        if (item["origin"] == null) throw new ToolFailure("A spot dimension requires origin (mm).");
                        ToXyz(item["origin"]);
                        foreach (var pn in new[] { "bend", "end", "refPt", "textPosition", "leaderEndPosition" })
                            if (item[pn] != null) ToXyz(item[pn]);
                        refEntry["origin"] = item["origin"].DeepClone();
                        if (item["bend"] != null) refEntry["bend"] = item["bend"].DeepClone();
                        if (item["end"] != null) refEntry["end"] = item["end"].DeepClone();
                        if (item["refPt"] != null) refEntry["refPt"] = item["refPt"].DeepClone();
                        if (item["textPosition"] != null) refEntry["textPosition"] = item["textPosition"].DeepClone();
                        if (item["leaderEndPosition"] != null) refEntry["leaderEndPosition"] = item["leaderEndPosition"].DeepClone();
                        refEntry["hasLeader"] = item["hasLeader"] != null && item["hasLeader"].Value<bool>();
                    }
                    var refDimTypeId = OptLong(item, "dimensionTypeId");
                    if (kind == "spot")
                    {
                        if (refDimTypeId.HasValue)
                        {
                            var sdt = doc.GetElement(MakeId(refDimTypeId.Value)) as SpotDimensionType;
                            if (sdt == null) throw new ToolFailure("Spot dimension type with id " + refDimTypeId.Value + " not found.");
                            refEntry["dimensionTypeId"] = IdValue(sdt.Id);
                        }
                        else
                        {
                            var refDimTypeName = Str(item, "dimensionTypeName");
                            if (!string.IsNullOrWhiteSpace(refDimTypeName))
                            {
                                var sdt = new FilteredElementCollector(doc).WhereElementIsElementType().Cast<ElementType>().OfType<SpotDimensionType>()
                                    .FirstOrDefault(t => string.Equals(t.Name, refDimTypeName, StringComparison.OrdinalIgnoreCase));
                                if (sdt == null) throw new ToolFailure("Spot dimension type «" + refDimTypeName + "» not found.");
                                refEntry["dimensionTypeId"] = IdValue(sdt.Id);
                            }
                        }
                    }
                    else if (refDimTypeId.HasValue)
                    {
                        var refDt = doc.GetElement(MakeId(refDimTypeId.Value)) as DimensionType;
                        if (refDt == null) throw new ToolFailure("Dimension type with id " + refDimTypeId.Value + " not found.");
                        refEntry["dimensionTypeId"] = IdValue(refDt.Id);
                    }
                    else
                    {
                        var refDimTypeName = Str(item, "dimensionTypeName");
                        if (!string.IsNullOrWhiteSpace(refDimTypeName))
                        {
                            var refDimType = new FilteredElementCollector(doc).WhereElementIsElementType().Cast<ElementType>().OfType<DimensionType>()
                                .FirstOrDefault(t => string.Equals(t.Name, refDimTypeName, StringComparison.OrdinalIgnoreCase));
                            if (refDimType == null) throw new ToolFailure("Dimension type «" + refDimTypeName + "» not found.");
                            refEntry["dimensionTypeId"] = IdValue(refDimType.Id);
                        }
                    }
                    payloadItems.Add(refEntry);
                    lines.Add("Reference dimension (" + stableRefs.Count + " references) in view «" + view.Name + "»");
                    continue;
                }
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

        private static Reference ParseDimensionReference(Document doc, string stable, List<string> refProblems)
        {
            Reference r = null;
            Element refElement = null;
            string parseError = null;
            var suffix = stable.IndexOf(':') > 0 ? stable.Substring(stable.IndexOf(':')) : "";
            var isEndpoint = stable.EndsWith("/0", StringComparison.Ordinal) || stable.EndsWith("/1", StringComparison.Ordinal);
            if (isEndpoint)
            {
                try
                {
                    var baseRef = Reference.ParseFromStableRepresentation(doc, stable.Substring(0, stable.Length - 2));
                    if (baseRef != null)
                    {
                        refElement = baseRef.ElementId != null && IdValue(baseRef.ElementId) > 0 ? doc.GetElement(baseRef.ElementId) : null;
                        if (refElement == null && stable.IndexOf(':') > 0)
                        {
                            try { refElement = doc.GetElement(stable.Substring(0, stable.IndexOf(':'))); } catch (Exception) { }
                        }
                        int endpointIndex = stable.EndsWith("/1", StringComparison.Ordinal) ? 1 : 0;
                        if (refElement is CurveElement baseCurve && baseCurve.GeometryCurve != null)
                        {
                            r = baseCurve.GeometryCurve.GetEndPointReference(endpointIndex);
                        }
                        else if (refElement != null)
                        {
                            var go = refElement.GetGeometryObjectFromReference(baseRef);
                            var edge = go as Edge;
                            Curve cv = null;
                            if (edge != null) { try { cv = edge.AsCurve(); } catch (Exception) { } }
                            else cv = go as Curve;
                            if (cv != null) r = cv.GetEndPointReference(endpointIndex);
                        }
                    }
                }
                catch (Exception ex) { parseError = ex.Message; }
            }
            if (r == null)
            {
                try { r = Reference.ParseFromStableRepresentation(doc, stable); }
                catch (Exception ex) { parseError = ex.Message; }
            }
            if (r == null)
            {
                refProblems.Add(parseError ?? ("null reference for " + stable));
                return null;
            }
            if (refElement == null)
                refElement = r.ElementId != null && IdValue(r.ElementId) > 0 ? doc.GetElement(r.ElementId) : null;
            if (refElement == null && stable.IndexOf(':') > 0)
            {
                try { refElement = doc.GetElement(stable.Substring(0, stable.IndexOf(':'))); } catch (Exception) { }
            }
            try
            {
                if (refElement is Grid || refElement is ReferencePlane)
                {
                    try { r = new Reference(refElement); } catch (Exception) { }
                }
                else if (refElement is CurveElement curveElement)
                {
                    try
                    {
                        var gc = curveElement.GeometryCurve;
                        if (gc != null)
                        {
                            if (suffix.EndsWith("/0", StringComparison.Ordinal)) r = gc.GetEndPointReference(0);
                            else if (suffix.EndsWith("/1", StringComparison.Ordinal)) r = gc.GetEndPointReference(1);
                            else if (suffix.IndexOf(":LINEAR", StringComparison.OrdinalIgnoreCase) >= 0) r = gc.Reference;
                        }
                    }
                    catch (Exception) { }
                }
                else if (refElement is CurtainGridLine cgl)
                {
                    try
                    {
                        var fc = cgl.FullCurve;
                        if (fc != null && suffix.IndexOf(":LINEAR", StringComparison.OrdinalIgnoreCase) >= 0) r = fc.Reference;
                    }
                    catch (Exception) { }
                }
            }
            catch (Exception) { }
            if (r == null) refProblems.Add("null reference for " + stable);
            return r;
        }

        private JObject ApplyCreateDimensions(UIApplication app, JObject payload)
        {
            var doc = RequireDoc(app);
            var items = (payload["dimensions"] as JArray) ?? new JArray();
            var ids = new List<long>();
            var problems = new JArray();
            var warnings = new List<string>();
            TransactionGroup group = null;
            Action ensureGroup = () =>
            {
                if (group == null)
                {
                    group = new TransactionGroup(doc, "RevitIntelligentChat: dimensions");
                    group.Start();
                }
            };
            try
            {
                foreach (JObject refItem in items.OfType<JObject>().Where(it => it["references"] != null))
                {
                    try
                    {
                        var view = doc.GetElement(MakeId((long)refItem["viewId"])) as View;
                        if (view == null) { problems.Add(new JObject { ["reason"] = "view not found" }); continue; }
                        var kind = refItem["kind"] != null ? ((string)refItem["kind"]).ToLowerInvariant() : "linear";
                        var refList = new List<Reference>();
                        var refProblems = new List<string>();
                        foreach (var token in (JArray)refItem["references"])
                        {
                            var rr = ParseDimensionReference(doc, (string)token, refProblems);
                            if (rr != null) refList.Add(rr);
                        }
                        var minRefs = kind == "spot" ? 1 : 2;
                        if (refList.Count < minRefs)
                        {
                            problems.Add(new JObject { ["reason"] = "fewer than " + minRefs + " valid references: " + string.Join("; ", refProblems.Take(3)) });
                            continue;
                        }
                        ensureGroup();
                        using (var refTx = new Transaction(doc, "RevitIntelligentChat: reference dimension"))
                        {
                            try
                            {
                                var refFailures = new RevitFailureCollector();
                                var refOptions = refTx.GetFailureHandlingOptions();
                                refOptions.SetFailuresPreprocessor(refFailures);
                                try { refOptions.SetForcedModalHandling(false); } catch (Exception) { }
                                try { refOptions.SetClearAfterRollback(true); } catch (Exception) { }
                                try { refOptions.SetDelayedMiniWarnings(false); } catch (Exception) { }
                                refTx.SetFailureHandlingOptions(refOptions);
                                refTx.Start();
                                Element createdDim = null;
                                if (kind == "linear")
                                {
                                    var refArray = new ReferenceArray();
                                    foreach (var rr in refList) refArray.Append(rr);
                                    var refOrigin = ToXyz(refItem["lineOrigin"]);
                                    var refDirection = ToXyz(refItem["lineDirection"]).Normalize();
                                    var refLine = Line.CreateUnbound(refOrigin, refDirection);
                                    var rdim = doc.Create.NewDimension(view, refLine, refArray);
                                    if (rdim == null) { refTx.RollBack(); problems.Add(new JObject { ["reason"] = "Revit did not create the dimension" }); continue; }
                                    if (refItem["dimensionTypeId"] != null)
                                    {
                                        try
                                        {
                                            var dt = doc.GetElement(MakeId((long)refItem["dimensionTypeId"])) as DimensionType;
                                            if (dt != null) rdim.DimensionType = dt;
                                        }
                                        catch (Exception ex) { problems.Add(new JObject { ["what"] = "dimensionType", ["reason"] = ex.Message }); }
                                    }
                                    createdDim = rdim;
                                }
                                else if (kind == "angular")
                                {
                                    var arcObj = (JObject)refItem["arc"];
                                    var center = ToXyz(arcObj["center"]);
                                    var xDir = ToXyz(arcObj["xDir"]).Normalize();
                                    var normal = ToXyz(arcObj["normal"]).Normalize();
                                    var yDir = normal.CrossProduct(xDir).Normalize();
                                    var radius = FromMm(arcObj["radiusMm"].Value<double>());
                                    var startAngle = arcObj["startAngle"].Value<double>();
                                    var endAngle = arcObj["endAngle"].Value<double>();
                                    var arc = Arc.Create(center, radius, startAngle, endAngle, xDir, yDir);
                                    DimensionType dt = null;
                                    if (refItem["dimensionTypeId"] != null)
                                        dt = doc.GetElement(MakeId((long)refItem["dimensionTypeId"])) as DimensionType;
                                    if (dt == null) { refTx.RollBack(); problems.Add(new JObject { ["reason"] = "angular dimensionType not found" }); continue; }
                                    var adim = AngularDimension.Create(doc, view, arc, refList, dt);
                                    if (adim == null) { refTx.RollBack(); problems.Add(new JObject { ["reason"] = "Revit did not create the angular dimension" }); continue; }
                                    createdDim = adim;
                                }
                                else if (kind == "spot")
                                {
                                    var origin = ToXyz(refItem["origin"]);
                                    var bend = refItem["bend"] != null ? ToXyz(refItem["bend"]) : origin;
                                    var end = refItem["end"] != null ? ToXyz(refItem["end"]) : bend;
                                    var refPt = refItem["refPt"] != null ? ToXyz(refItem["refPt"]) : origin;
                                    var hasLeader = refItem["hasLeader"] != null && refItem["hasLeader"].Value<bool>();
                                    var sd = doc.Create.NewSpotElevation(view, refList[0], origin, bend, end, refPt, hasLeader);
                                    if (sd == null) { refTx.RollBack(); problems.Add(new JObject { ["reason"] = "Revit did not create the spot dimension" }); continue; }
                                    if (refItem["dimensionTypeId"] != null)
                                    {
                                        try
                                        {
                                            var sdt = doc.GetElement(MakeId((long)refItem["dimensionTypeId"])) as SpotDimensionType;
                                            if (sdt != null) sd.SpotDimensionType = sdt;
                                        }
                                        catch (Exception ex) { problems.Add(new JObject { ["what"] = "spotDimensionType", ["reason"] = ex.Message }); }
                                    }
            #if REVIT2021_OR_LATER
                                    try { sd.HasLeader = hasLeader; } catch (Exception) { }
            #endif
                                    if (refItem["leaderEndPosition"] != null && hasLeader)
                                    {
                                        try { sd.LeaderEndPosition = ToXyz(refItem["leaderEndPosition"]); }
                                        catch (Exception ex) { problems.Add(new JObject { ["what"] = "leaderEndPosition", ["reason"] = ex.Message }); }
                                    }
                                    if (refItem["textPosition"] != null)
                                    {
                                        try { sd.TextPosition = ToXyz(refItem["textPosition"]); }
                                        catch (Exception ex) { problems.Add(new JObject { ["what"] = "textPosition", ["reason"] = ex.Message }); }
                                    }
                                    createdDim = sd;
                                }
                                var refStatus = refTx.Commit();
                                warnings.AddRange(refFailures.Warnings.Take(20));
                                if (refStatus != TransactionStatus.Committed)
                                {
                                    var reason = refFailures.Errors.Count > 0 ? string.Join("; ", refFailures.Errors.Take(3)) : "transaction rolled back by Revit (" + refStatus + ")";
                                    problems.Add(new JObject { ["reason"] = "Revit did not apply the dimension: " + reason });
                                    continue;
                                }
                                if (createdDim != null) ids.Add(IdValue(createdDim.Id));
                            }
                            catch (Exception ex)
                            {
                                try { if (refTx.GetStatus() == TransactionStatus.Started) refTx.RollBack(); } catch (Exception) { }
                                problems.Add(new JObject { ["reason"] = ex.Message });
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        problems.Add(new JObject { ["reason"] = ex.Message });
                    }
                }
                ensureGroup();
                List<string> elemWarnings;
                InTransaction(doc, "RevitIntelligentChat: dimensions", () =>
                {
                    foreach (JObject item in items.OfType<JObject>().Where(it => it["references"] == null))
                    {
                        try
                        {
                            var view = doc.GetElement(MakeId((long)item["viewId"])) as View;
                            if (view == null) { problems.Add(new JObject { ["reason"] = "view not found" }); continue; }
                            if (item["references"] != null)
                            {
                                var refArray = new ReferenceArray();
                                var refProblems = new List<string>();
                                foreach (var token in (JArray)item["references"])
                                {
                                    var stable = (string)token;
                                    try
                                    {
                                        var r = Reference.ParseFromStableRepresentation(doc, stable);
                                        if (r == null) refProblems.Add("null reference for " + stable);
                                        else
                                        {
                                            var refElement = r.ElementId != null && IdValue(r.ElementId) > 0 ? doc.GetElement(r.ElementId) : null;
                                            if (refElement is Grid || refElement is ReferencePlane)
                                            {
                                                try { r = new Reference(refElement); } catch (Exception) { }
                                            }
                                            refArray.Append(r);
                                        }
                                    }
                                    catch (Exception ex) { refProblems.Add(ex.Message); }
                                }
                                if (refArray.Size < 2)
                                {
                                    problems.Add(new JObject { ["reason"] = "fewer than two valid references: " + string.Join("; ", refProblems.Take(3)) });
                                    continue;
                                }
                                var refOrigin = ToXyz(item["lineOrigin"]);
                                var refDirection = ToXyz(item["lineDirection"]).Normalize();
                                var refLine = Line.CreateUnbound(refOrigin, refDirection);
                                var rdim = doc.Create.NewDimension(view, refLine, refArray);
                                if (rdim == null) { problems.Add(new JObject { ["reason"] = "Revit did not create the dimension" }); continue; }
                                if (item["dimensionTypeId"] != null)
                                {
                                    try
                                    {
                                        var dt = doc.GetElement(MakeId((long)item["dimensionTypeId"])) as DimensionType;
                                        if (dt != null) rdim.DimensionType = dt;
                                    }
                                    catch (Exception ex) { problems.Add(new JObject { ["what"] = "dimensionType", ["reason"] = ex.Message }); }
                                }
                                ids.Add(IdValue(rdim.Id));
                                continue;
                            }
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
                            var centers = dimElements.Select(e => ElementCenter(e, view)).ToList();
                            var firstCenter = centers[0];
                            var lastCenter = centers[centers.Count - 1];
                            XYZ direction = null;
                            var axis = item["axis"] != null ? ((string)item["axis"]).Trim().ToLowerInvariant() : "";
                            if (axis == "x")
                                direction = view.RightDirection.Normalize();
                            else if (axis == "y")
                                direction = view.UpDirection.Normalize();
                            if (direction == null)
                            {
                                // The dimension line lies in the view plane, whatever the elevations of the elements are.
                                var centerDelta = lastCenter - firstCenter;
                                centerDelta -= view.ViewDirection * centerDelta.DotProduct(view.ViewDirection);
                                // Parallel walls, grids, ducts and pipes are measured across, not along the diagonal between their centers.
                                var lines = dimElements.Select(e => (e is Grid grid ? grid.Curve : e is Wall || e is MEPCurve ? (e.Location as LocationCurve)?.Curve : null) as Line).ToList();
                                if (lines.All(l => l != null && DimensionRules.FaceIsSquare(l.Direction.DotProduct(lines[0]?.Direction ?? l.Direction))))
                                {
                                    var across = lines[0].Direction.CrossProduct(view.ViewDirection);
                                    if (across.GetLength() > 1e-6 && Math.Abs(across.Normalize().DotProduct(centerDelta)) > 1e-6)
                                        direction = across.Normalize();
                                }
                                if (direction == null && centerDelta.GetLength() >= 1e-6)
                                    direction = centerDelta.Normalize();
                                if (direction == null)
                                {
                                    problems.Add(new JObject { ["reason"] = "elements are at the same point" });
                                    continue;
                                }
                            }
                            if (RunsSeenEndOn(dimElements, view, direction))
                            {
                                problems.Add(new JObject { ["reason"] = "the round runs are seen end-on, so Revit would turn this dimension to the line between their centers; dimension two runs at a time without axis" });
                                continue;
                            }
                            var refs = new ReferenceArray();
                            foreach (var element in dimElements)
                            {
                                var reference = GetDimensionReference(element, view, direction);
                                if (reference == null)
                                {
                                    problems.Add(new JObject { ["elementId"] = IdValue(element.Id), ["reason"] = "no geometry reference square to the dimension; try another axis or omit it, or use references" });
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
                }, out elemWarnings);
                warnings.AddRange(elemWarnings);
                var groupStatus = group.Assimilate();
                if (groupStatus != TransactionStatus.Committed)
                    throw new ToolFailure("Revit did not apply the dimensions (" + groupStatus + ").");
                try { group.Dispose(); } catch (Exception) { }
                group = null;
            }
            catch (Exception)
            {
                if (group != null)
                {
                    try { group.RollBack(); } catch (Exception) { }
                    try { group.Dispose(); } catch (Exception) { }
                }
                throw;
            }
            var result = new JObject { ["applied"] = ids.Count > 0, ["created"] = ToJArray(ids) };
            if (problems.Count > 0) result["problems"] = new JArray(problems.Take(50));
            AddWarnings(result, warnings);
            return result;
        }

        // ---- create_filled_region_types ----

        private RevitWritePlan PrepareCreateFilledRegionTypes(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var types = Objects(args, "types").ToList();
            if (types.Count == 0) throw new ToolFailure("No filled region types (types) specified.");
            var payloadItems = new JArray();
            var preview = new List<string>();
            foreach (var item in types)
            {
                var name = RequiredStr(item, "name");
                if (string.IsNullOrWhiteSpace(name)) throw new ToolFailure("A filled region type requires name.");
                var entry = new JObject { ["name"] = name };
                var fg = Str(item, "foregroundPatternName");
                if (!string.IsNullOrWhiteSpace(fg))
                {
                    var pid = ResolveFillPattern(doc, fg);
                    if (pid == null) throw new ToolFailure("Fill pattern not found: " + fg);
                    entry["fgPatternId"] = IdValue(pid);
                }
                var bg = Str(item, "backgroundPatternName");
                if (!string.IsNullOrWhiteSpace(bg))
                {
                    var pid = ResolveFillPattern(doc, bg);
                    if (pid == null) throw new ToolFailure("Fill pattern not found: " + bg);
                    entry["bgPatternId"] = IdValue(pid);
                }
                var fgColor = item["foregroundColor"] as JArray;
                if (fgColor != null && fgColor.Count >= 3)
                    entry["fgColor"] = new JArray(Math.Max(0, Math.Min(255, fgColor[0].Value<int>())), Math.Max(0, Math.Min(255, fgColor[1].Value<int>())), Math.Max(0, Math.Min(255, fgColor[2].Value<int>())));
                var bgColor = item["backgroundColor"] as JArray;
                if (bgColor != null && bgColor.Count >= 3)
                    entry["bgColor"] = new JArray(Math.Max(0, Math.Min(255, bgColor[0].Value<int>())), Math.Max(0, Math.Min(255, bgColor[1].Value<int>())), Math.Max(0, Math.Min(255, bgColor[2].Value<int>())));
                if (item["lineWeight"] != null) entry["lineWeight"] = item["lineWeight"].Value<int>();
                if (item["isMasking"] != null) entry["isMasking"] = Bool(item, "isMasking", false);
                var baseName = Str(item, "baseTypeName");
                if (!string.IsNullOrWhiteSpace(baseName))
                {
                    var baseType = new FilteredElementCollector(doc).OfClass(typeof(FilledRegionType)).Cast<FilledRegionType>()
                        .FirstOrDefault(t => string.Equals(t.Name ?? "", baseName, StringComparison.OrdinalIgnoreCase));
                    if (baseType == null) throw new ToolFailure("Base filled region type not found: " + baseName);
                    entry["baseTypeId"] = IdValue(baseType.Id);
                }
                payloadItems.Add(entry);
                preview.Add("Filled region type «" + name + "»" + (string.IsNullOrWhiteSpace(baseName) ? "" : " based on «" + baseName + "»"));
            }
            return Plan("Create filled region types: " + payloadItems.Count, preview.Take(20), new JObject { ["types"] = payloadItems });
        }

        private JObject ApplyCreateFilledRegionTypes(UIApplication app, JObject payload)
        {
            var doc = RequireDoc(app);
            var items = (payload["types"] as JArray) ?? new JArray();
            var created = new JArray();
            List<string> warnings;
            InTransaction(doc, "RevitIntelligentChat: filled region types", () =>
            {
                var allTypes = new FilteredElementCollector(doc).OfClass(typeof(FilledRegionType)).Cast<FilledRegionType>().ToList();
                foreach (JObject item in items)
                {
                    var name = (string)item["name"];
                    var existing = allTypes.FirstOrDefault(t => string.Equals(t.Name ?? "", name, StringComparison.OrdinalIgnoreCase));
                    FilledRegionType ft;
                    var wasCreated = false;
                    if (existing != null) ft = existing;
                    else
                    {
                        FilledRegionType baseType = null;
                        if (item["baseTypeId"] != null) baseType = doc.GetElement(MakeId((long)item["baseTypeId"])) as FilledRegionType;
                        if (baseType == null) baseType = allTypes.FirstOrDefault(t => t.IsMasking) ?? allTypes.FirstOrDefault();
                        if (baseType == null) throw new ToolFailure("The project has no filled region types to duplicate.");
                        ft = baseType.Duplicate(name) as FilledRegionType;
                        if (ft == null) throw new ToolFailure("Revit did not duplicate the filled region type " + name + ".");
                        wasCreated = true;
                    }
                    if (item["fgPatternId"] != null) ft.ForegroundPatternId = MakeId((long)item["fgPatternId"]);
                    if (item["bgPatternId"] != null) ft.BackgroundPatternId = MakeId((long)item["bgPatternId"]);
                    if (item["fgColor"] != null) ft.ForegroundPatternColor = new Color((byte)(int)item["fgColor"][0], (byte)(int)item["fgColor"][1], (byte)(int)item["fgColor"][2]);
                    if (item["bgColor"] != null) ft.BackgroundPatternColor = new Color((byte)(int)item["bgColor"][0], (byte)(int)item["bgColor"][1], (byte)(int)item["bgColor"][2]);
                    if (item["lineWeight"] != null) ft.LineWeight = (int)item["lineWeight"];
                    if (item["isMasking"] != null)
                    {
                        try { ft.IsMasking = (bool)item["isMasking"]; } catch (Exception) { }
                    }
                    created.Add(new JObject { ["id"] = IdValue(ft.Id), ["name"] = name, ["created"] = wasCreated });
                }
                return 0;
            }, out warnings);
            var result = new JObject { ["applied"] = created.Count > 0, ["types"] = created };
            AddWarnings(result, warnings);
            return result;
        }

        // ---- create_line_styles ----

        private RevitWritePlan PrepareCreateLineStyles(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var styles = Objects(args, "styles").ToList();
            if (styles.Count == 0) throw new ToolFailure("No line styles (styles) specified.");
            var payloadItems = new JArray();
            var preview = new List<string>();
            foreach (var item in styles)
            {
                var name = RequiredStr(item, "name");
                if (string.IsNullOrWhiteSpace(name)) throw new ToolFailure("A line style requires name.");
                if (name.StartsWith("<")) throw new ToolFailure("Built-in line style names cannot be created: " + name);
                byte r = 0, g = 0, b = 0;
                var color = item["color"] as JArray;
                if (color != null && color.Count >= 3)
                {
                    r = (byte)Math.Max(0, Math.Min(255, color[0].Value<int>()));
                    g = (byte)Math.Max(0, Math.Min(255, color[1].Value<int>()));
                    b = (byte)Math.Max(0, Math.Min(255, color[2].Value<int>()));
                }
                var weight = item["weight"] != null ? item["weight"].Value<int>() : 1;
                if (weight < 1 || weight > 16) throw new ToolFailure("Line style weight must be between 1 and 16.");
                var entry = new JObject
                {
                    ["name"] = name,
                    ["r"] = r, ["g"] = g, ["b"] = b,
                    ["weight"] = weight,
                };
                var patternName = Str(item, "linePatternName");
                if (!string.IsNullOrWhiteSpace(patternName))
                {
                    var patternId = ResolveLinePattern(doc, patternName, item["linePattern"] as JObject);
                    if (patternId == null) throw new ToolFailure("Line pattern not found: " + patternName);
                    entry["patternId"] = IdValue(patternId);
                }
                payloadItems.Add(entry);
                preview.Add("Line style «" + name + "», color RGB(" + r + "," + g + "," + b + "), weight " + weight + (string.IsNullOrWhiteSpace(patternName) ? "" : ", pattern " + patternName));
            }
            return Plan("Create line styles: " + payloadItems.Count, preview.Take(20), new JObject { ["styles"] = payloadItems });
        }

        private JObject ApplyCreateLineStyles(UIApplication app, JObject payload)
        {
            var doc = RequireDoc(app);
            var items = (payload["styles"] as JArray) ?? new JArray();
            var created = new JArray();
            List<string> warnings;
            InTransaction(doc, "RevitIntelligentChat: line styles", () =>
            {
                var linesCat = doc.Settings.Categories.get_Item(BuiltInCategory.OST_Lines);
                if (linesCat == null) throw new ToolFailure("The Lines category was not found.");
                foreach (JObject item in items)
                {
                    var name = (string)item["name"];
                    Category sub = null;
                    foreach (Category existing in linesCat.SubCategories)
                    {
                        if (string.Equals(existing.Name ?? "", name, StringComparison.OrdinalIgnoreCase)) { sub = existing; break; }
                    }
                    var wasCreated = false;
                    if (sub == null)
                    {
                        sub = doc.Settings.Categories.NewSubcategory(linesCat, name);
                        if (sub == null) throw new ToolFailure("Revit did not create the line style " + name + ".");
                        wasCreated = true;
                    }
                    var color = new Color((byte)(int)item["r"], (byte)(int)item["g"], (byte)(int)item["b"]);
                    sub.LineColor = color;
                    sub.SetLineWeight((int)item["weight"], GraphicsStyleType.Projection);
                    if (item["patternId"] != null)
                        sub.SetLinePatternId(MakeId((long)item["patternId"]), GraphicsStyleType.Projection);
                    created.Add(new JObject { ["id"] = IdValue(sub.Id), ["name"] = name, ["created"] = wasCreated });
                }
                return 0;
            }, out warnings);
            var result = new JObject { ["applied"] = created.Count > 0, ["styles"] = created };
            AddWarnings(result, warnings);
            return result;
        }

        // ---- manage_revisions ----

        private RevitWritePlan PrepareManageRevisions(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var action = (RequiredStr(args, "action") ?? "").ToLowerInvariant();
            if (action != "create" && action != "add_to_sheets" && action != "remove_from_sheets" && action != "create_clouds")
                throw new ToolFailure("action must be create, add_to_sheets, remove_from_sheets, or create_clouds.");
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
            else if (action == "create_clouds")
            {
                var clouds = Objects(args, "clouds").ToList();
                if (clouds.Count == 0) throw new ToolFailure("No clouds (clouds) specified.");
                var cloudItems = new JArray();
                foreach (var cloud in clouds)
                {
                    var view = ResolveView(doc, cloud);
                    if (view == null) throw new ToolFailure("Could not determine the view for the revision cloud.");
                    var revisionId = OptLong(cloud, "revisionId");
                    if (!revisionId.HasValue) throw new ToolFailure("revisionId is required for a revision cloud.");
                    var revision = doc.GetElement(MakeId(revisionId.Value)) as Revision;
                    if (revision == null) throw new ToolFailure("Revision with id " + revisionId.Value + " not found.");
                    var curves = cloud["curves"] as JArray;
                    if (curves == null || curves.Count == 0) throw new ToolFailure("A revision cloud requires curves (line or arc).");
                    foreach (var curveToken in curves)
                    {
                        var curveItem = curveToken as JObject;
                        if (curveItem == null) throw new ToolFailure("Each revision cloud curve must be an object.");
                        var type = (Str(curveItem, "type", "line") ?? "line").ToLowerInvariant();
                        if (type == "line")
                        {
                            if (curveItem["start"] == null || curveItem["end"] == null) throw new ToolFailure("A line curve requires start and end (mm).");
                            PointForView(view, curveItem["start"]);
                            PointForView(view, curveItem["end"]);
                        }
                        else if (type == "arc")
                        {
                            if (curveItem["start"] == null || curveItem["mid"] == null || curveItem["end"] == null) throw new ToolFailure("An arc curve requires start, mid, and end (mm).");
                            PointForView(view, curveItem["start"]);
                            PointForView(view, curveItem["mid"]);
                            PointForView(view, curveItem["end"]);
                        }
                        else throw new ToolFailure("Unsupported revision cloud curve type: " + type + ".");
                    }
                    cloudItems.Add(new JObject
                    {
                        ["viewId"] = IdValue(view.Id),
                        ["revisionId"] = revisionId.Value,
                        ["curves"] = curves.DeepClone(),
                    });
                }
                payload["clouds"] = cloudItems;
                lines.Add("Create revision clouds: " + cloudItems.Count);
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
                if (action == "create_clouds")
                {
                    var cloudIds = new JArray();
                    var problems = new JArray();
                    foreach (JObject cloud in (JArray)payload["clouds"])
                    {
                        try
                        {
                            var view = doc.GetElement(MakeId((long)cloud["viewId"])) as View;
                            if (view == null) throw new ToolFailure("View not found.");
                            var curves = new List<Curve>();
                            foreach (JObject curveItem in (JArray)cloud["curves"])
                            {
                                var type = (curveItem["type"] != null ? (string)curveItem["type"] : "line").ToLowerInvariant();
                                if (type == "arc")
                                    curves.Add(Arc.Create(PointForView(view, curveItem["start"]), PointForView(view, curveItem["mid"]), PointForView(view, curveItem["end"])));
                                else
                                    curves.Add(Line.CreateBound(PointForView(view, curveItem["start"]), PointForView(view, curveItem["end"])));
                            }
                            var rc = RevisionCloud.Create(doc, view, MakeId((long)cloud["revisionId"]), curves);
                            if (rc != null) cloudIds.Add(IdValue(rc.Id));
                            else problems.Add(new JObject { ["reason"] = "Revit did not create the revision cloud" });
                        }
                        catch (Exception ex)
                        {
                            problems.Add(new JObject { ["reason"] = ex.Message });
                        }
                    }
                    result["created"] = cloudIds;
                    if (problems.Count > 0) result["problems"] = new JArray(problems.Take(50));
                    return 0;
                }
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
