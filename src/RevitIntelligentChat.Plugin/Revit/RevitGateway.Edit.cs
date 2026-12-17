using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Architecture;
using Autodesk.Revit.DB.Mechanical;
using Autodesk.Revit.DB.Structure;
using Autodesk.Revit.UI;
using Newtonsoft.Json.Linq;
using NetIntelligentChat.Core.Tools;
using RevitIntelligentChat.Core.Revit;
using static RevitIntelligentChat.Plugin.Revit.RevitHelpers;

namespace RevitIntelligentChat.Plugin.Revit
{
    internal sealed partial class RevitGateway
    {
        // ---- set_parameters / modify_parameters ----

        private RevitWritePlan PrepareSetParameters(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var items = Objects(args, "items").ToList();
            if (items.Count == 0)
                throw new ToolFailure("No changes provided (items): specify elementId, parameter, and value/clear.");
            if (items.Count > 5000)
                throw new ToolFailure("A single call can modify at most 5000 parameters.");
            var payloadItems = new JArray();
            var problems = new JArray();
            var lines = new List<string>();
            var shown = 0;
            var parameterNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in items)
            {
                var id = OptLong(item, "elementId");
                var parameter = Str(item, "parameter");
                var clear = Bool(item, "clear", false);
                var valueToken = item["value"];
                if (!id.HasValue)
                {
                    problems.Add(new JObject { ["elementId"] = 0, ["parameter"] = parameter ?? "", ["reason"] = "elementId is not specified" });
                    continue;
                }
                if (string.IsNullOrWhiteSpace(parameter))
                {
                    problems.Add(new JObject { ["elementId"] = id.Value, ["parameter"] = "", ["reason"] = "parameter is not specified" });
                    continue;
                }
                var element = doc.GetElement(MakeId(id.Value));
                if (element == null)
                {
                    problems.Add(new JObject { ["elementId"] = id.Value, ["parameter"] = parameter, ["reason"] = "element not found" });
                    continue;
                }
                var match = FindParameter(doc, element, parameter);
                if (match.Parameter == null)
                {
                    problems.Add(new JObject { ["elementId"] = id.Value, ["parameter"] = parameter, ["reason"] = match.Error ?? "parameter not found" });
                    continue;
                }
                if (match.Parameter.IsReadOnly)
                {
                    problems.Add(new JObject { ["elementId"] = id.Value, ["parameter"] = parameter, ["reason"] = "parameter is read-only" });
                    continue;
                }
                var before = ParameterText(match.Parameter) ?? "";
                var afterPreview = clear ? "(clear)" : (valueToken == null || valueToken.Type == JTokenType.Null ? "\"\"" : (valueToken.Type == JTokenType.String ? "\"" + (string)valueToken + "\"" : valueToken.ToString(Newtonsoft.Json.Formatting.None)));
                var pname = match.Parameter.Definition?.Name ?? parameter;
                parameterNames.Add(pname);
                if (shown < 15)
                {
                    lines.Add(DescribeElement(doc, element) + (match.IsTypeParameter ? " [type]" : "") + ": \"" + pname + "\" was \"" + before + "\" → " + afterPreview);
                    shown++;
                }
                var payloadItem = new JObject
                {
                    ["elementId"] = id.Value,
                    ["parameter"] = parameter,
                    ["clear"] = clear,
                };
                if (valueToken != null && valueToken.Type != JTokenType.Null)
                    payloadItem["value"] = valueToken.DeepClone();
                payloadItems.Add(payloadItem);
            }
            if (payloadItems.Count == 0)
            {
                var firstReason = problems.Count > 0 ? (string)problems[0]["reason"] : "no valid changes";
                throw new ToolFailure("Nothing to change: " + firstReason + ".");
            }
            if (payloadItems.Count > shown)
                lines.Add("…and " + (payloadItems.Count - shown) + " more changes");
            if (problems.Count > 0)
                lines.Add("Skipped: " + problems.Count + " (reason: " + (string)problems[0]["reason"] + ")");
            var title = parameterNames.Count == 1
                ? "Set parameter \"" + parameterNames.First() + "\": " + payloadItems.Count + " values"
                : "Set parameters: " + payloadItems.Count + " values";
            var payload = new JObject();
            payload["items"] = payloadItems;
            if (problems.Count > 0)
                payload["skipped"] = problems;
            return Plan(title, lines, payload);
        }

        private RevitWritePlan PrepareModifyParameters(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var parameter = RequiredStr(args, "parameter");
            var operation = (RequiredStr(args, "operation") ?? "").ToLowerInvariant();
            if (operation != "set" && operation != "prefix" && operation != "suffix" && operation != "find_replace" && operation != "clear")
                throw new ToolFailure("operation must be set, prefix, suffix, find_replace, or clear.");
            var value = Str(args, "value", "");
            if (operation == "set" && args["value"] == null)
                throw new ToolFailure("operation=set requires value.");
            var find = Str(args, "find", "");
            var replace = Str(args, "replace", "");
            if (operation == "find_replace" && find.Length == 0)
                throw new ToolFailure("operation=find_replace requires a non-empty find.");

            var ids = Ids(args, "elementIds");
            List<Element> elements;
            bool truncated = false;
            if (ids.Count > 0)
                elements = ResolveElements(doc, ids, false);
            else
                elements = CollectMatchingElements(doc, args, 20000, out truncated);
            if (elements.Count == 0)
                throw new ToolFailure("No elements found: check elementIds or the selection criteria (categories, family, type, level, filters).");
            var payloadItems = new JArray();
            var problems = new JArray();
            var lines = new List<string>();
            var missing = 0;
            var readOnly = 0;
            var unchanged = 0;
            var shown = 0;
            foreach (var element in elements)
            {
                var match = FindParameter(doc, element, parameter);
                if (match.Parameter == null)
                {
                    missing++;
                    continue;
                }
                if (match.Parameter.IsReadOnly)
                {
                    readOnly++;
                    continue;
                }
                var before = ParameterText(match.Parameter) ?? "";
                string after;
                bool clear = false;
                switch (operation)
                {
                    case "set": after = value; break;
                    case "prefix": after = value + before; break;
                    case "suffix": after = before + value; break;
                    case "find_replace":
                        if (find.Length > 0 && before.IndexOf(find, StringComparison.OrdinalIgnoreCase) >= 0)
                            after = System.Text.RegularExpressions.Regex.Replace(before, System.Text.RegularExpressions.Regex.Escape(find), replace ?? "", System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);
                        else
                            after = before;
                        break;
                    default: after = ""; clear = true; break;
                }
                if (!clear && after == before)
                {
                    unchanged++;
                    continue;
                }
                if (clear && string.IsNullOrWhiteSpace(before))
                {
                    unchanged++;
                    continue;
                }
                if (shown < 10)
                {
                    lines.Add(DescribeElement(doc, element) + (match.IsTypeParameter ? " [type]" : "") + ": \"" + before + "\" → \"" + (clear ? "(clear)" : after) + "\"");
                    shown++;
                }
                var item = new JObject
                {
                    ["elementId"] = IdValue(element.Id),
                    ["parameter"] = parameter,
                    ["clear"] = clear,
                };
                if (!clear)
                    item["value"] = after;
                payloadItems.Add(item);
            }
            if (payloadItems.Count == 0)
            {
                return Plan("Set parameter \"" + parameter + "\"", new[] { "No matching elements to modify." }, new JObject(),
                    "No elements have a modifiable parameter \"" + parameter + "\" (" + (missing > 0 ? "not found: " + missing + ", " : "") + (readOnly > 0 ? "read-only: " + readOnly + ", " : "") + "unchanged: " + unchanged + ").");
            }
            if (payloadItems.Count > shown)
                lines.Add("…and " + (payloadItems.Count - shown) + " more elements");
            if (missing > 0) lines.Add("Skipped (parameter not found): " + missing);
            if (readOnly > 0) lines.Add("Skipped (read-only): " + readOnly);
            if (unchanged > 0) lines.Add("Unchanged: " + unchanged);
            if (truncated) lines.Add("Checked the first 20000 matching elements: narrow the criteria.");
            var payload = new JObject { ["items"] = payloadItems };
            return Plan("Set parameter \"" + parameter + "\": " + payloadItems.Count + " elements", lines, payload);
        }

        private JObject ApplyParameterItems(UIApplication app, JObject payload)
        {
            var doc = RequireDoc(app);
            var items = (payload["items"] as JArray) ?? new JArray();
            var problems = new JArray((payload["skipped"] as JArray) ?? new JArray());
            var unverified = new JArray();
            var applied = 0;
            var failed = 0;
            List<string> warnings;
            var outcome = InTransaction(doc, "RevitIntelligentChat: parameters", () =>
            {
                foreach (JObject item in items)
                {
                    var id = (long)item["elementId"];
                    var parameter = (string)item["parameter"];
                    var clear = item["clear"] != null && (bool)item["clear"];
                    var valueToken = item["value"];
                    var element = doc.GetElement(MakeId(id));
                    if (element == null)
                    {
                        failed++;
                        problems.Add(new JObject { ["elementId"] = id, ["parameter"] = parameter, ["reason"] = "element disappeared before applying" });
                        continue;
                    }
                    var match = FindParameter(doc, element, parameter);
                    if (match.Parameter == null || match.Parameter.IsReadOnly)
                    {
                        failed++;
                        problems.Add(new JObject { ["elementId"] = id, ["parameter"] = parameter, ["reason"] = match.Error ?? "parameter is read-only" });
                        continue;
                    }
                    string before, after, error;
                    var ok = TrySetParameterValue(match.Parameter, valueToken, clear, out before, out after, out error);
                    if (!ok)
                    {
                        failed++;
                        problems.Add(new JObject { ["elementId"] = id, ["parameter"] = parameter, ["reason"] = error ?? "failed to write" });
                        continue;
                    }
                    applied++;
                    var expected = clear ? "" : (valueToken == null || valueToken.Type == JTokenType.Null ? "" : (valueToken.Type == JTokenType.String ? (string)valueToken : valueToken.ToString(Newtonsoft.Json.Formatting.None)));
                    var verified = clear
                        ? string.IsNullOrWhiteSpace(after)
                        : string.Equals(after.Trim(), expected.Trim(), StringComparison.OrdinalIgnoreCase) || after != before || NumbersEqual(after, expected);
                    if (!verified)
                        unverified.Add(new JObject { ["elementId"] = id, ["parameter"] = parameter, ["expected"] = expected, ["actual"] = after });
                }
                return applied;
            }, out warnings);
            var result = new JObject
            {
                ["applied"] = applied,
                ["failed"] = failed,
                ["verified"] = unverified.Count == 0,
            };
            if (problems.Count > 0)
                result["problems"] = new JArray(problems.Take(50));
            if (unverified.Count > 0)
                result["unverified"] = new JArray(unverified.Take(50));
            AddWarnings(result, warnings);
            return result;
        }

        private static bool NumbersEqual(string a, string b)
        {
            double na, nb;
            return TryNumber(a, out na) && TryNumber(b, out nb) && Math.Abs(na - nb) <= Math.Max(1e-9, Math.Abs(na) * 1e-9);
        }

        // ---- transform_elements ----

        private RevitWritePlan PrepareTransformElements(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var ids = RequiredIds(args);
            var elements = ResolveElements(doc, ids, true);
            var action = (RequiredStr(args, "action") ?? "").ToLowerInvariant();
            var payload = new JObject
            {
                ["action"] = action,
                ["elementIds"] = ToJArray(ids),
            };
            var lines = new List<string>();
            string title;
            switch (action)
            {
                case "move":
                    if (args["offset"] == null) throw new ToolFailure("move requires offset ({x,y,z} in mm).");
                    var moveOffset = ToVector(args["offset"]);
                    if (moveOffset.GetLength() < 1e-9) throw new ToolFailure("offset is zero.");
                    payload["offset"] = args["offset"].DeepClone();
                    title = "Move elements: " + ids.Count;
                    lines.Add("Offset, mm: " + Round(ToMm(moveOffset.X), 2) + "; " + Round(ToMm(moveOffset.Y), 2) + "; " + Round(ToMm(moveOffset.Z), 2));
                    break;
                case "rotate":
                    var angle = OptNum(args, "angle");
                    if (!angle.HasValue) throw new ToolFailure("rotate requires angle (degrees).");
                    payload["angle"] = angle.Value;
                    var axis = (Str(args, "axis", "z") ?? "z").ToLowerInvariant();
                    if (axis != "x" && axis != "y" && axis != "z") throw new ToolFailure("axis must be x, y, or z.");
                    payload["axis"] = axis;
                    if (args["center"] != null && args["center"].Type != JTokenType.Null)
                    {
                        ToXyz(args["center"]);
                        payload["center"] = args["center"].DeepClone();
                    }
                    if (args["axisStart"] != null && args["axisEnd"] != null)
                    {
                        var a = ToXyz(args["axisStart"]);
                        var b = ToXyz(args["axisEnd"]);
                        if (a.IsAlmostEqualTo(b)) throw new ToolFailure("axisStart and axisEnd coincide.");
                        payload["axisStart"] = args["axisStart"].DeepClone();
                        payload["axisEnd"] = args["axisEnd"].DeepClone();
                        lines.Add("Rotation axis: from " + PointJson(a).ToString(Newtonsoft.Json.Formatting.None) + " to " + PointJson(b).ToString(Newtonsoft.Json.Formatting.None) + " mm");
                    }
                    else
                        lines.Add("Rotation axis: " + axis.ToUpperInvariant());
                    lines.Add("Angle: " + angle.Value.ToString("0.###", CultureInfo.InvariantCulture) + "°");
                    title = "Rotate elements: " + ids.Count;
                    break;
                case "copy":
                    if (args["offset"] != null && args["offset"].Type != JTokenType.Null)
                    {
                        ToVector(args["offset"]);
                        payload["offset"] = args["offset"].DeepClone();
                    }
                    var targetViewId = OptLong(args, "targetViewId");
                    if (targetViewId.HasValue)
                    {
                        if (!(doc.GetElement(MakeId(targetViewId.Value)) is View))
                            throw new ToolFailure("Target view " + targetViewId.Value + " not found.");
                        payload["targetViewId"] = targetViewId.Value;
                    }
                    if (payload["offset"] == null && !targetViewId.HasValue)
                        throw new ToolFailure("copy requires offset or targetViewId.");
                    title = "Copy elements: " + ids.Count;
                    if (payload["offset"] != null) lines.Add("Copy offset: " + args["offset"].ToString(Newtonsoft.Json.Formatting.None));
                    if (targetViewId.HasValue) lines.Add("Target view: " + targetViewId.Value);
                    break;
                case "mirror":
                    if (args["planeOrigin"] == null || args["planeNormal"] == null)
                        throw new ToolFailure("mirror requires planeOrigin and planeNormal.");
                    var origin = ToXyz(args["planeOrigin"]);
                    var normal = ToVector(args["planeNormal"]);
                    if (normal.GetLength() < 1e-9) throw new ToolFailure("planeNormal cannot be zero.");
                    payload["planeOrigin"] = args["planeOrigin"].DeepClone();
                    payload["planeNormal"] = args["planeNormal"].DeepClone();
                    var mirrorCopies = Bool(args, "mirrorCopies", false);
                    payload["mirrorCopies"] = mirrorCopies;
                    title = (mirrorCopies ? "Mirror with copies: " : "Mirror elements: ") + ids.Count;
                    lines.Add("Plane: point " + PointJson(origin).ToString(Newtonsoft.Json.Formatting.None) + ", normal " + PointJson(normal).ToString(Newtonsoft.Json.Formatting.None));
                    break;
                case "array":
                    var count = Int(args, "count", 0);
                    if (count < 1 || count > 200) throw new ToolFailure("count for array must be between 1 and 200.");
                    if (args["offset"] == null) throw new ToolFailure("array requires offset — the step between copies in mm.");
                    var step = ToVector(args["offset"]);
                    if (step.GetLength() < 1e-9) throw new ToolFailure("Array step cannot be zero.");
                    payload["count"] = count;
                    payload["offset"] = args["offset"].DeepClone();
                    title = "Create linear array: " + ids.Count + " × " + count + " copies";
                    lines.Add("Step, mm: " + PointJson(step).ToString(Newtonsoft.Json.Formatting.None));
                    break;
                case "pin":
                    title = "Pin elements: " + ids.Count;
                    break;
                case "unpin":
                    title = "Unpin elements: " + ids.Count;
                    break;
                default:
                    throw new ToolFailure("action must be move, rotate, copy, mirror, array, pin, or unpin.");
            }
            lines.InsertRange(0, DescribeElements(doc, elements, 5));
            return Plan(title, lines, payload);
        }

        private JObject ApplyTransformElements(UIApplication app, JObject payload)
        {
            var doc = RequireDoc(app);
            var action = (string)payload["action"];
            var ids = Ids(payload, "elementIds").Select(MakeId).ToList();
            var newIds = new List<long>();
            List<string> warnings;
            var outcome = InTransaction(doc, "RevitIntelligentChat: " + action, () =>
            {
                switch (action)
                {
                    case "move":
                        ElementTransformUtils.MoveElements(doc, ids, ToVector(payload["offset"]));
                        break;
                    case "rotate":
                        {
                            var angle = (double)payload["angle"] * Math.PI / 180.0;
                            Line axisLine;
                            if (payload["axisStart"] != null && payload["axisEnd"] != null)
                                axisLine = Line.CreateBound(ToXyz(payload["axisStart"]), ToXyz(payload["axisEnd"]));
                            else
                            {
                                var axis = (string)payload["axis"] ?? "z";
                                var direction = axis == "x" ? XYZ.BasisX : axis == "y" ? XYZ.BasisY : XYZ.BasisZ;
                                XYZ center;
                                if (payload["center"] != null)
                                    center = ToXyz(payload["center"]);
                                else
                                {
                                    var sum = XYZ.Zero;
                                    var count = 0;
                                    foreach (var eid in ids)
                                    {
                                        var el = doc.GetElement(eid);
                                        var box = el?.get_BoundingBox(null);
                                        if (box == null) continue;
                                        sum += (box.Min + box.Max) / 2.0;
                                        count++;
                                    }
                                    center = count > 0 ? sum / count : XYZ.Zero;
                                }
                                axisLine = Line.CreateUnbound(center, direction);
                            }
                            ElementTransformUtils.RotateElements(doc, ids, axisLine, angle);
                            break;
                        }
                    case "copy":
                        {
                            var offset = payload["offset"] != null ? ToVector(payload["offset"]) : XYZ.Zero;
                            ICollection<ElementId> copied;
                            if (payload["targetViewId"] != null)
                            {
                                var targetView = doc.GetElement(MakeId((long)payload["targetViewId"])) as View;
                                if (targetView == null) throw new ToolFailure("Target view not found.");
                                var sourceView = doc.ActiveView;
                                if (sourceView == null) throw new ToolFailure("No active view for copying.");
                                copied = ElementTransformUtils.CopyElements(sourceView, ids, targetView, Transform.CreateTranslation(offset), new CopyPasteOptions());
                            }
                            else
                                copied = ElementTransformUtils.CopyElements(doc, ids, offset);
                            if (copied != null)
                                foreach (var id in copied) newIds.Add(IdValue(id));
                            break;
                        }
                    case "mirror":
                        {
                            var plane = Plane.CreateByNormalAndOrigin(ToVector(payload["planeNormal"]).Normalize(), ToXyz(payload["planeOrigin"]));
                            var copies = payload["mirrorCopies"] != null && (bool)payload["mirrorCopies"];
                            var result = ElementTransformUtils.MirrorElements(doc, ids, plane, copies);
                            if (result != null)
                                foreach (var id in result) newIds.Add(IdValue(id));
                            break;
                        }
                    case "array":
                        {
                            var count = (int)payload["count"];
                            var step = ToVector(payload["offset"]);
                            for (var i = 1; i <= count; i++)
                            {
                                var copied = ElementTransformUtils.CopyElements(doc, ids, step * i);
                                if (copied != null)
                                    foreach (var id in copied) newIds.Add(IdValue(id));
                            }
                            break;
                        }
                    case "pin":
                    case "unpin":
                        {
                            var pin = action == "pin";
                            foreach (var eid in ids)
                            {
                                var element = doc.GetElement(eid);
                                if (element != null)
                                    element.Pinned = pin;
                            }
                            break;
                        }
                }
                return 0;
            }, out warnings);
            var answer = new JObject
            {
                ["applied"] = true,
                ["action"] = action,
                ["count"] = ids.Count,
            };
            if (newIds.Count > 0)
                answer["newElementIds"] = ToJArray(newIds);
            AddWarnings(answer, warnings);
            return answer;
        }

        // ---- delete_elements ----

        private RevitWritePlan PrepareDeleteElements(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var ids = RequiredIds(args);
            var elements = ResolveElements(doc, ids, false);
            if (elements.Count == 0)
                throw new ToolFailure("None of the specified elements were found.");
            var lines = new List<string> { "Elements to delete: " + elements.Count };
            lines.AddRange(DescribeElements(doc, elements, 8));
            lines.Add("Along with the elements, Revit may delete dependent tags, dimensions, and hosted elements.");
            var payload = new JObject { ["elementIds"] = ToJArray(elements.Select(e => IdValue(e.Id))) };
            return Plan("Delete elements: " + elements.Count, lines, payload);
        }

        private JObject ApplyDeleteElements(UIApplication app, JObject payload)
        {
            var doc = RequireDoc(app);
            var ids = Ids(payload, "elementIds").Select(MakeId).ToList();
            List<string> warnings;
            ICollection<ElementId> deleted = null;
            InTransaction(doc, "RevitIntelligentChat: delete elements", () =>
            {
                deleted = doc.Delete(ids);
                return 0;
            }, out warnings);
            var result = new JObject
            {
                ["applied"] = true,
                ["deletedCount"] = deleted != null ? deleted.Count : ids.Count,
            };
            if (deleted != null)
                result["deletedIds"] = ToJArray(deleted.Take(300).Select(IdValue));
            AddWarnings(result, warnings);
            return result;
        }

        // ---- change_element_type ----

        private RevitWritePlan PrepareChangeElementType(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var ids = RequiredIds(args);
            var elements = ResolveElements(doc, ids, true);
            var target = ResolveType(doc, args, typeof(ElementType), allowDefault: false, what: "type");
            var valid = new List<Element>();
            var skipped = new JArray();
            foreach (var element in elements)
            {
                if (element is ElementType)
                {
                    skipped.Add(new JObject { ["elementId"] = IdValue(element.Id), ["reason"] = "this is a type, not an instance" });
                    continue;
                }
                var catId = element.Category != null ? element.Category.Id : ElementId.InvalidElementId;
                var targetCatId = target.Category != null ? target.Category.Id : ElementId.InvalidElementId;
                if (catId == ElementId.InvalidElementId || catId != targetCatId)
                {
                    skipped.Add(new JObject { ["elementId"] = IdValue(element.Id), ["reason"] = "category does not match the category of type \"" + (target.Name ?? "") + "\"" });
                    continue;
                }
                var currentTypeId = element.GetTypeId();
                if (currentTypeId != null && currentTypeId == target.Id)
                {
                    skipped.Add(new JObject { ["elementId"] = IdValue(element.Id), ["reason"] = "already this type" });
                    continue;
                }
                valid.Add(element);
            }
            if (valid.Count == 0)
                throw new ToolFailure("No element can be changed to type \"" + (target.Name ?? "") + "\": " + (skipped.Count > 0 ? (string)skipped[0]["reason"] : "no suitable elements") + ".");
            var lines = new List<string>
            {
                "New type: " + FamilyName(doc, target) + (string.IsNullOrEmpty(FamilyName(doc, target)) ? "" : ": ") + (target.Name ?? "") + " (id " + IdValue(target.Id) + ")",
                "Elements to change: " + valid.Count,
            };
            lines.AddRange(DescribeElements(doc, valid, 5));
            if (skipped.Count > 0)
                lines.Add("Skipped: " + skipped.Count);
            var payload = new JObject
            {
                ["elementIds"] = ToJArray(valid.Select(e => IdValue(e.Id))),
                ["typeId"] = IdValue(target.Id),
            };
            return Plan("Change element type: " + valid.Count, lines, payload);
        }

        private JObject ApplyChangeElementType(UIApplication app, JObject payload)
        {
            var doc = RequireDoc(app);
            var typeId = MakeId((long)payload["typeId"]);
            var ids = Ids(payload, "elementIds");
            var changed = 0;
            var problems = new JArray();
            List<string> warnings;
            InTransaction(doc, "RevitIntelligentChat: change type", () =>
            {
                // The new family type must be activated; otherwise ChangeTypeId returns InvalidElementId.
                var targetType = doc.GetElement(typeId) as ElementType;
                var targetSymbol = targetType as FamilySymbol;
                if (targetSymbol != null && !targetSymbol.IsActive)
                {
                    try { targetSymbol.Activate(); doc.Regenerate(); } catch (Exception) { }
                }
                foreach (var id in ids)
                {
                    var element = doc.GetElement(MakeId(id));
                    if (element == null)
                    {
                        problems.Add(new JObject { ["elementId"] = id, ["reason"] = "element not found" });
                        continue;
                    }
                    try
                    {
                        // ChangeTypeId returns InvalidElementId both when the type change succeeds (without recreating the element)
                        // and when it fails, so check the element's actual type after the call.
                        element.ChangeTypeId(typeId);
                        var after = doc.GetElement(MakeId(id));
                        if (after != null && after.GetTypeId() != null && after.GetTypeId() == typeId)
                            changed++;
                        else
                            problems.Add(new JObject { ["elementId"] = id, ["reason"] = "Revit did not change the type" });
                    }
                    catch (Exception ex)
                    {
                        problems.Add(new JObject { ["elementId"] = id, ["reason"] = ex.Message });
                    }
                }
                return 0;
            }, out warnings);
            var result = new JObject { ["applied"] = changed > 0, ["changed"] = changed, ["failed"] = problems.Count };
            if (problems.Count > 0) result["problems"] = new JArray(problems.Take(50));
            AddWarnings(result, warnings);
            return result;
        }

        // ---- create_levels ----

        private RevitWritePlan PrepareCreateLevels(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var levels = Objects(args, "levels").ToList();
            if (levels.Count == 0) throw new ToolFailure("No levels specified (levels).");
            var payloadItems = new JArray();
            var lines = new List<string>();
            foreach (var item in levels)
            {
                var name = RequiredStr(item, "name");
                var elevation = OptNum(item, "elevation");
                if (!elevation.HasValue) throw new ToolFailure("Level \"" + name + "\" has no elevation specified (mm).");
                var createPlan = Bool(item, "createPlanView", true);
                var createCeiling = Bool(item, "createCeilingPlan", false);
                var isStory = Bool(item, "isBuildingStory", true);
                payloadItems.Add(new JObject
                {
                    ["name"] = name,
                    ["elevation"] = elevation.Value,
                    ["isBuildingStory"] = isStory,
                    ["createPlanView"] = createPlan,
                    ["createCeilingPlan"] = createCeiling,
                });
                lines.Add("Level \"" + name + "\": elevation " + elevation.Value.ToString("0.###", CultureInfo.InvariantCulture) + " mm" +
                    (createPlan ? ", create floor plan" : "") + (createCeiling ? ", create ceiling plan" : ""));
            }
            return Plan("Create levels: " + payloadItems.Count, lines, new JObject { ["levels"] = payloadItems });
        }

        private JObject ApplyCreateLevels(UIApplication app, JObject payload)
        {
            var doc = RequireDoc(app);
            var items = (payload["levels"] as JArray) ?? new JArray();
            var created = new JArray();
            var views = new JArray();
            List<string> warnings;
            InTransaction(doc, "RevitIntelligentChat: create levels", () =>
            {
                ViewFamilyType floorPlanType = null, ceilingPlanType = null;
                foreach (var vft in new FilteredElementCollector(doc).OfClass(typeof(ViewFamilyType)).Cast<ViewFamilyType>())
                {
                    if (vft.ViewFamily == ViewFamily.FloorPlan) floorPlanType = floorPlanType ?? vft;
                    if (vft.ViewFamily == ViewFamily.CeilingPlan) ceilingPlanType = ceilingPlanType ?? vft;
                }
                foreach (JObject item in items)
                {
                    var level = Level.Create(doc, FromMm((double)item["elevation"]));
                    if (level == null) throw new ToolFailure("Failed to create level \"" + (string)item["name"] + "\".");
                    level.Name = (string)item["name"];
                    try
                    {
                        var storyParam = level.get_Parameter(BuiltInParameter.LEVEL_IS_BUILDING_STORY);
                        if (storyParam != null && !storyParam.IsReadOnly)
                            storyParam.Set(item["isBuildingStory"] != null && (bool)item["isBuildingStory"] ? 1 : 0);
                    }
                    catch (Exception)
                    {
                    }
                    created.Add(new JObject { ["id"] = IdValue(level.Id), ["name"] = level.Name ?? "", ["elevation_mm"] = (double)item["elevation"] });
                    if (item["createPlanView"] != null && (bool)item["createPlanView"] && floorPlanType != null)
                    {
                        var view = ViewPlan.Create(doc, floorPlanType.Id, level.Id);
                        if (view != null)
                            views.Add(new JObject { ["id"] = IdValue(view.Id), ["name"] = view.Name ?? "", ["levelId"] = IdValue(level.Id), ["type"] = "FloorPlan" });
                    }
                    if (item["createCeilingPlan"] != null && (bool)item["createCeilingPlan"] && ceilingPlanType != null)
                    {
                        var view = ViewPlan.Create(doc, ceilingPlanType.Id, level.Id);
                        if (view != null)
                            views.Add(new JObject { ["id"] = IdValue(view.Id), ["name"] = view.Name ?? "", ["levelId"] = IdValue(level.Id), ["type"] = "CeilingPlan" });
                    }
                }
                return 0;
            }, out warnings);
            var result = new JObject { ["applied"] = true, ["created"] = created, ["views"] = views };
            AddWarnings(result, warnings);
            return result;
        }

        // ---- create_grids ----

        private RevitWritePlan PrepareCreateGrids(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var grids = Objects(args, "grids").ToList();
            if (grids.Count == 0) throw new ToolFailure("No grids specified (grids).");
            var payloadItems = new JArray();
            var lines = new List<string>();
            foreach (var item in grids)
            {
                if (item["start"] == null || item["end"] == null)
                    throw new ToolFailure("A grid must have start and end (mm).");
                var start = ToXyz(item["start"]);
                var end = ToXyz(item["end"]);
                if (start.IsAlmostEqualTo(end))
                    throw new ToolFailure("Grid start and end coincide.");
                payloadItems.Add(new JObject
                {
                    ["name"] = Str(item, "name") ?? "",
                    ["start"] = item["start"].DeepClone(),
                    ["end"] = item["end"].DeepClone(),
                });
                lines.Add("Grid \"" + (Str(item, "name") ?? "") + "\": " + PointJson(start).ToString(Newtonsoft.Json.Formatting.None) + " → " + PointJson(end).ToString(Newtonsoft.Json.Formatting.None) + " mm");
            }
            return Plan("Create grids: " + payloadItems.Count, lines.Take(20), new JObject { ["grids"] = payloadItems });
        }

        private JObject ApplyCreateGrids(UIApplication app, JObject payload)
        {
            var doc = RequireDoc(app);
            var items = (payload["grids"] as JArray) ?? new JArray();
            var ids = new List<long>();
            var problems = new JArray();
            List<string> warnings;
            InTransaction(doc, "RevitIntelligentChat: create grids", () =>
            {
                foreach (JObject item in items)
                {
                    try
                    {
                        var grid = Grid.Create(doc, Line.CreateBound(ToXyz(item["start"]), ToXyz(item["end"])));
                        if (grid == null)
                        {
                            problems.Add(new JObject { ["name"] = (string)item["name"], ["reason"] = "Revit did not create the grid" });
                            continue;
                        }
                        var name = (string)item["name"];
                        if (!string.IsNullOrWhiteSpace(name))
                        {
                            try { grid.Name = name; } catch (Exception) { }
                        }
                        ids.Add(IdValue(grid.Id));
                    }
                    catch (Exception ex)
                    {
                        problems.Add(new JObject { ["name"] = (string)item["name"], ["reason"] = ex.Message });
                    }
                }
                return 0;
            }, out warnings);
            var result = new JObject { ["applied"] = ids.Count > 0, ["created"] = ToJArray(ids) };
            if (problems.Count > 0) result["problems"] = new JArray(problems.Take(50));
            AddWarnings(result, warnings);
            return result;
        }

        // ---- create_walls ----

        private RevitWritePlan PrepareCreateWalls(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var walls = Objects(args, "walls").ToList();
            if (walls.Count == 0) throw new ToolFailure("No walls specified (walls).");
            var payloadItems = new JArray();
            var lines = new List<string>();
            var defaultTypeUsed = false;
            foreach (var item in walls)
            {
                if (item["start"] == null || item["end"] == null)
                    throw new ToolFailure("A wall must have start and end (mm).");
                var start = ToXyz(item["start"]);
                var end = ToXyz(item["end"]);
                if (start.IsAlmostEqualTo(end)) throw new ToolFailure("Wall start and end coincide.");
                WallType wallType;
                if (item["typeId"] == null && string.IsNullOrWhiteSpace(Str(item, "typeName")))
                {
                    // By default, use a Basic wall rather than the first curtain or compound wall alphabetically.
                    var wallTypes = new FilteredElementCollector(doc).OfClass(typeof(WallType)).Cast<WallType>().ToList();
                    wallType = wallTypes.Where(t => { try { return t.Kind == WallKind.Basic; } catch (Exception) { return false; } })
                        .OrderBy(t => t.Name).FirstOrDefault()
                        ?? wallTypes.OrderBy(t => t.Name).FirstOrDefault();
                    if (wallType == null) throw new ToolFailure("The model has no wall types.");
                    defaultTypeUsed = true;
                }
                else
                {
                    wallType = ResolveType(doc, item, typeof(WallType), allowDefault: false, what: "wall type") as WallType;
                    if (wallType == null) throw new ToolFailure("The specified type is not a wall type.");
                }
                var level = string.IsNullOrWhiteSpace(Str(item, "level")) ? DefaultLevel(doc) : ResolveLevel(doc, Str(item, "level"));
                var height = Num(item, "height", 3000);
                if (height <= 0) throw new ToolFailure("Wall height must be greater than zero.");
                var baseOffset = Num(item, "baseOffset", 0);
                payloadItems.Add(new JObject
                {
                    ["start"] = item["start"].DeepClone(),
                    ["end"] = item["end"].DeepClone(),
                    ["typeId"] = IdValue(wallType.Id),
                    ["levelId"] = IdValue(level.Id),
                    ["height"] = height,
                    ["baseOffset"] = baseOffset,
                    ["structural"] = Bool(item, "structural", false),
                    ["flip"] = Bool(item, "flip", false),
                });
                lines.Add("Wall " + PointJson(start).ToString(Newtonsoft.Json.Formatting.None) + " → " + PointJson(end).ToString(Newtonsoft.Json.Formatting.None) +
                    " mm, type " + (wallType.Name ?? "") + ", level " + level.Name + ", height " + height.ToString("0.###", CultureInfo.InvariantCulture) + " mm");
            }
            if (defaultTypeUsed) lines.Add("No type was specified for some walls — the first available wall type was used.");
            return Plan("Create walls: " + payloadItems.Count, lines.Take(20), new JObject { ["walls"] = payloadItems });
        }

        private JObject ApplyCreateWalls(UIApplication app, JObject payload)
        {
            var doc = RequireDoc(app);
            var items = (payload["walls"] as JArray) ?? new JArray();
            var ids = new List<long>();
            var problems = new JArray();
            List<string> warnings;
            InTransaction(doc, "RevitIntelligentChat: create walls", () =>
            {
                foreach (JObject item in items)
                {
                    try
                    {
                        var wall = Wall.Create(doc, Line.CreateBound(ToXyz(item["start"]), ToXyz(item["end"])),
                            MakeId((long)item["typeId"]), MakeId((long)item["levelId"]),
                            FromMm((double)item["height"]), FromMm((double)item["baseOffset"]),
                            item["flip"] != null && (bool)item["flip"], item["structural"] != null && (bool)item["structural"]);
                        if (wall != null)
                            ids.Add(IdValue(wall.Id));
                        else
                            problems.Add(new JObject { ["reason"] = "Revit did not create the wall" });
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

        // ---- create_floors / create_ceilings ----

        private RevitWritePlan PrepareCreateFloors(UIApplication app, JObject args, bool ceiling)
        {
            var doc = RequireDoc(app);
#if !REVIT2022_OR_LATER
            if (ceiling)
                throw new ToolFailure("Creating ceilings through the Revit API is available starting with Revit 2022. In this version, add the ceiling manually or use a different element.");
#endif
            var arrayName = ceiling ? "ceilings" : "floors";
            var items = Objects(args, arrayName).ToList();
            if (items.Count == 0) throw new ToolFailure("No " + arrayName + " specified.");
            var payloadItems = new JArray();
            var lines = new List<string>();
            foreach (var item in items)
            {
                var points = item["points"] as JArray;
                if (points == null || points.Count < 3) throw new ToolFailure("The " + (ceiling ? "ceiling" : "floor") + " outline must contain at least three points.");
                foreach (var p in points) ToXyz(p);
                var level = string.IsNullOrWhiteSpace(Str(item, "level")) ? DefaultLevel(doc) : ResolveLevel(doc, Str(item, "level"));
                ElementType type = ceiling
                    ? ResolveType(doc, item, typeof(CeilingType), allowDefault: true, what: "ceiling type")
                    : ResolveType(doc, item, typeof(FloorType), allowDefault: true, what: "floor type");
                var offset = Num(item, "offset", 0);
                payloadItems.Add(new JObject
                {
                    ["points"] = points.DeepClone(),
                    ["typeId"] = IdValue(type.Id),
                    ["levelId"] = IdValue(level.Id),
                    ["offset"] = offset,
                    ["structural"] = Bool(item, "structural", false),
                    ["ceiling"] = ceiling,
                });
                lines.Add((ceiling ? "Ceiling" : "Floor") + ": " + points.Count + " points, type " + (type.Name ?? "") + ", level " + level.Name + (Math.Abs(offset) > 1e-9 ? ", offset " + offset.ToString("0.###", CultureInfo.InvariantCulture) + " mm" : ""));
            }
            return Plan((ceiling ? "Create ceilings: " : "Create floors: ") + payloadItems.Count, lines.Take(20), new JObject { ["items"] = payloadItems });
        }

        private JObject ApplyCreateFloors(UIApplication app, JObject payload)
        {
            var doc = RequireDoc(app);
            var items = (payload["items"] as JArray) ?? new JArray();
            var ids = new List<long>();
            var problems = new JArray();
            List<string> warnings;
            InTransaction(doc, "RevitIntelligentChat: create floors and ceilings", () =>
            {
                foreach (JObject item in items)
                {
                    try
                    {
                        var ceiling = item["ceiling"] != null && (bool)item["ceiling"];
                        var level = doc.GetElement(MakeId((long)item["levelId"])) as Level;
                        var typeId = MakeId((long)item["typeId"]);
                        var offset = (double)item["offset"];
                        var points = (JArray)item["points"];
                        var z = level != null ? level.Elevation : 0.0;
                        var loop = LoopFromPoints(points, z);
                        Element created;
#if REVIT2022_OR_LATER
                        var loops = new List<CurveLoop> { loop };
                        if (ceiling)
                            created = Ceiling.Create(doc, loops, typeId, MakeId((long)item["levelId"]));
                        else
                            created = Floor.Create(doc, loops, typeId, MakeId((long)item["levelId"]));
#else
                        var curves = new CurveArray();
                        foreach (Curve c in loop)
                            curves.Append(c);
                        if (ceiling)
                            throw new ToolFailure("Creating ceilings through the Revit API is available starting with Revit 2022.");
                        var floorType = doc.GetElement(typeId) as FloorType;
                        created = doc.Create.NewFloor(curves, floorType, level, item["structural"] != null && (bool)item["structural"]);
#endif
                        if (created == null)
                        {
                            problems.Add(new JObject { ["reason"] = "Revit did not create the element" });
                            continue;
                        }
                        if (Math.Abs(offset) > 1e-9)
                        {
                            try
                            {
                                var bip = ceiling ? BuiltInParameter.CEILING_HEIGHTABOVELEVEL_PARAM : BuiltInParameter.FLOOR_HEIGHTABOVELEVEL_PARAM;
                                var p = created.get_Parameter(bip);
                                if (p != null && !p.IsReadOnly)
                                    p.Set(FromMm(offset));
                            }
                            catch (Exception)
                            {
                            }
                        }
                        ids.Add(IdValue(created.Id));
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

        // ---- create_rooms / create_spaces ----

        private RevitWritePlan PrepareCreateRooms(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var items = Objects(args, "rooms").ToList();
            if (items.Count == 0) throw new ToolFailure("No rooms specified (rooms).");
            var payloadItems = new JArray();
            var lines = new List<string>();
            foreach (var item in items)
            {
                var level = string.IsNullOrWhiteSpace(Str(item, "level")) ? DefaultLevel(doc) : ResolveLevel(doc, Str(item, "level"));
                if (item["point"] == null) throw new ToolFailure("Room point is not specified (point, mm).");
                var p = ToXyz(item["point"]);
                payloadItems.Add(new JObject
                {
                    ["levelId"] = IdValue(level.Id),
                    ["x"] = Round(ToMm(p.X), 2),
                    ["y"] = Round(ToMm(p.Y), 2),
                    ["name"] = Str(item, "name") ?? "",
                    ["number"] = Str(item, "number") ?? "",
                });
                lines.Add("Room on level " + level.Name + " at " + Round(ToMm(p.X), 0) + "; " + Round(ToMm(p.Y), 0) + " mm" +
                    (string.IsNullOrEmpty(Str(item, "name")) ? "" : ", name \"" + Str(item, "name") + "\""));
            }
            return Plan("Create rooms: " + payloadItems.Count, lines, new JObject { ["rooms"] = payloadItems });
        }

        private JObject ApplyCreateRooms(UIApplication app, JObject payload)
        {
            var doc = RequireDoc(app);
            var items = (payload["rooms"] as JArray) ?? new JArray();
            var created = new JArray();
            List<string> warnings;
            InTransaction(doc, "RevitIntelligentChat: create rooms", () =>
            {
                foreach (JObject item in items)
                {
                    var level = doc.GetElement(MakeId((long)item["levelId"])) as Level;
                    if (level == null) continue;
                    var uv = new UV(FromMm((double)item["x"]), FromMm((double)item["y"]));
                    var room = doc.Create.NewRoom(level, uv);
                    if (room == null) continue;
                    var name = (string)item["name"];
                    var number = (string)item["number"];
                    if (!string.IsNullOrWhiteSpace(name))
                    {
                        try { room.Name = name; } catch (Exception) { }
                    }
                    if (!string.IsNullOrWhiteSpace(number))
                    {
                        try { room.Number = number; } catch (Exception) { }
                    }
                    created.Add(new JObject { ["id"] = IdValue(room.Id), ["name"] = room.Name ?? "", ["number"] = room.Number ?? "" });
                }
                return 0;
            }, out warnings);
            var result = new JObject { ["applied"] = created.Count > 0, ["created"] = created };
            AddWarnings(result, warnings);
            return result;
        }

        private RevitWritePlan PrepareCreateSpaces(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var items = Objects(args, "spaces").ToList();
            if (items.Count == 0) throw new ToolFailure("No spaces specified (spaces).");
            var payloadItems = new JArray();
            var lines = new List<string>();
            foreach (var item in items)
            {
                var level = string.IsNullOrWhiteSpace(Str(item, "level")) ? DefaultLevel(doc) : ResolveLevel(doc, Str(item, "level"));
                if (item["point"] == null) throw new ToolFailure("Space point is not specified (point, mm).");
                var p = ToXyz(item["point"]);
                payloadItems.Add(new JObject
                {
                    ["levelId"] = IdValue(level.Id),
                    ["x"] = Round(ToMm(p.X), 2),
                    ["y"] = Round(ToMm(p.Y), 2),
                    ["name"] = Str(item, "name") ?? "",
                    ["number"] = Str(item, "number") ?? "",
                });
                lines.Add("Space on level " + level.Name + " at " + Round(ToMm(p.X), 0) + "; " + Round(ToMm(p.Y), 0) + " mm");
            }
            return Plan("Create spaces: " + payloadItems.Count, lines, new JObject { ["spaces"] = payloadItems });
        }

        private JObject ApplyCreateSpaces(UIApplication app, JObject payload)
        {
            var doc = RequireDoc(app);
            var items = (payload["spaces"] as JArray) ?? new JArray();
            var created = new JArray();
            List<string> warnings;
            InTransaction(doc, "RevitIntelligentChat: create spaces", () =>
            {
                foreach (JObject item in items)
                {
                    var level = doc.GetElement(MakeId((long)item["levelId"])) as Level;
                    if (level == null) continue;
                    var space = doc.Create.NewSpace(level, new UV(FromMm((double)item["x"]), FromMm((double)item["y"])));
                    if (space == null) continue;
                    var name = (string)item["name"];
                    var number = (string)item["number"];
                    if (!string.IsNullOrWhiteSpace(name))
                    {
                        try { space.Name = name; } catch (Exception) { }
                    }
                    if (!string.IsNullOrWhiteSpace(number))
                    {
                        try { space.Number = number; } catch (Exception) { }
                    }
                    created.Add(new JObject { ["id"] = IdValue(space.Id), ["name"] = space.Name ?? "", ["number"] = space.Number ?? "" });
                }
                return 0;
            }, out warnings);
            var result = new JObject { ["applied"] = created.Count > 0, ["created"] = created };
            AddWarnings(result, warnings);
            return result;
        }

        // ---- create_family_instances ----

        private static XYZ PointForLevel(Level level, JToken token)
        {
            var p = ToXyz(token);
            var hasZ = (token is JObject o && o["z"] != null && o["z"].Type != JTokenType.Null) ||
                (token is JArray a && a.Count > 2 && a[2].Type != JTokenType.Null);
            if (!hasZ)
                return new XYZ(p.X, p.Y, level != null ? level.Elevation : 0);
            return p;
        }

        private RevitWritePlan PrepareCreateFamilyInstances(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var items = Objects(args, "instances").ToList();
            if (items.Count == 0) throw new ToolFailure("No instances specified (instances).");
            var payloadItems = new JArray();
            var lines = new List<string>();
            foreach (var item in items)
            {
                var symbol = ResolveType(doc, item, typeof(FamilySymbol), allowDefault: false, what: "family type") as FamilySymbol;
                var level = string.IsNullOrWhiteSpace(Str(item, "level")) ? DefaultLevel(doc) : ResolveLevel(doc, Str(item, "level"));
                var mode = (Str(item, "mode", "point") ?? "point").ToLowerInvariant();
                if (mode != "point" && mode != "line") throw new ToolFailure("mode must be point or line.");
                var entry = new JObject
                {
                    ["typeId"] = IdValue(symbol.Id),
                    ["levelId"] = IdValue(level.Id),
                    ["mode"] = mode,
                };
                if (mode == "line")
                {
                    if (item["start"] == null || item["end"] == null) throw new ToolFailure("mode=line requires start and end (mm).");
                    var s = PointForLevel(level, item["start"]);
                    var e = PointForLevel(level, item["end"]);
                    if (s.IsAlmostEqualTo(e)) throw new ToolFailure("Linear instance start and end coincide.");
                    entry["start"] = item["start"].DeepClone();
                    entry["end"] = item["end"].DeepClone();
                    lines.Add("Linear instance " + FamilyName(doc, symbol) + ": " + (symbol.Name ?? "") + " on level " + level.Name + " from " + PointJson(s).ToString(Newtonsoft.Json.Formatting.None) + " to " + PointJson(e).ToString(Newtonsoft.Json.Formatting.None));
                }
                else
                {
                    if (item["point"] == null) throw new ToolFailure("mode=point requires point (mm).");
                    var p = PointForLevel(level, item["point"]);
                    var rotation = Num(item, "rotation", 0);
                    entry["point"] = item["point"].DeepClone();
                    entry["rotation"] = rotation;
                    lines.Add("Instance " + FamilyName(doc, symbol) + ": " + (symbol.Name ?? "") + " on level " + level.Name + " at " + PointJson(p).ToString(Newtonsoft.Json.Formatting.None) + (Math.Abs(rotation) > 1e-9 ? ", rotation " + rotation.ToString("0.###", CultureInfo.InvariantCulture) + "°" : ""));
                }
                payloadItems.Add(entry);
            }
            return Plan("Place family instances: " + payloadItems.Count, lines.Take(20), new JObject { ["instances"] = payloadItems });
        }

        private JObject ApplyCreateFamilyInstances(UIApplication app, JObject payload)
        {
            var doc = RequireDoc(app);
            var items = (payload["instances"] as JArray) ?? new JArray();
            var ids = new List<long>();
            var problems = new JArray();
            List<string> warnings;
            InTransaction(doc, "RevitIntelligentChat: place family instances", () =>
            {
                foreach (JObject item in items)
                {
                    using (var sub = new SubTransaction(doc))
                    {
                    sub.Start();
                    try
                    {
                        var symbol = doc.GetElement(MakeId((long)item["typeId"])) as FamilySymbol;
                        var level = doc.GetElement(MakeId((long)item["levelId"])) as Level;
                        if (symbol == null || level == null) throw new ToolFailure("Type or level not found.");
                        if (!symbol.IsActive)
                        {
                            symbol.Activate();
                            doc.Regenerate();
                        }
                        FamilyInstance instance;
                        if ((string)item["mode"] == "line")
                        {
                            var curve = Line.CreateBound(PointForLevel(level, item["start"]), PointForLevel(level, item["end"]));
                            instance = doc.Create.NewFamilyInstance(curve, symbol, level, StructuralType.NonStructural);
                        }
                        else
                        {
                            var point = PointForLevel(level, item["point"]);
                            instance = doc.Create.NewFamilyInstance(point, symbol, level, StructuralType.NonStructural);
                            var rotation = item["rotation"] != null ? (double)item["rotation"] : 0;
                            if (instance != null && Math.Abs(rotation) > 1e-9)
                                ElementTransformUtils.RotateElement(doc, instance.Id, Line.CreateUnbound(point, XYZ.BasisZ), rotation * Math.PI / 180.0);
                        }
                        if (instance == null) throw new ToolFailure("Revit did not create the instance.");
                        var id = IdValue(instance.Id);
                        if (sub.Commit() != TransactionStatus.Committed) throw new ToolFailure("Revit rolled back this instance.");
                        ids.Add(id);
                    }
                    catch (Exception ex)
                    {
                        if (sub.GetStatus() == TransactionStatus.Started) sub.RollBack();
                        problems.Add(new JObject { ["reason"] = ex.Message });
                    }
                    }
                }
                return 0;
            }, out warnings);
            var result = new JObject { ["applied"] = ids.Count > 0, ["created"] = ToJArray(ids) };
            if (problems.Count > 0) result["problems"] = new JArray(problems.Take(50));
            AddWarnings(result, warnings);
            return result;
        }

        // ---- create_structural_members ----

        private static StructuralType StructuralTypeOf(string kind)
        {
            switch (kind)
            {
                case "column": return StructuralType.Column;
                case "beam": return StructuralType.Beam;
                case "brace": return StructuralType.Brace;
                default: return StructuralType.Footing;
            }
        }

        private RevitWritePlan PrepareCreateStructuralMembers(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var items = Objects(args, "members").ToList();
            if (items.Count == 0) throw new ToolFailure("No members specified (members).");
            var payloadItems = new JArray();
            var lines = new List<string>();
            foreach (var item in items)
            {
                var kind = (RequiredStr(item, "kind") ?? "").ToLowerInvariant();
                if (kind != "column" && kind != "beam" && kind != "brace" && kind != "foundation")
                    throw new ToolFailure("kind must be column, beam, brace, or foundation.");
                var symbol = ResolveType(doc, item, typeof(FamilySymbol), allowDefault: false, what: "structural member type") as FamilySymbol;
                var level = string.IsNullOrWhiteSpace(Str(item, "level")) ? DefaultLevel(doc) : ResolveLevel(doc, Str(item, "level"));
                var entry = new JObject { ["kind"] = kind, ["typeId"] = IdValue(symbol.Id), ["levelId"] = IdValue(level.Id) };
                if (kind == "beam" || kind == "brace")
                {
                    if (item["start"] == null || item["end"] == null) throw new ToolFailure("For " + kind + ", start and end are required (mm).");
                    var s = PointForLevel(level, item["start"]);
                    var e = PointForLevel(level, item["end"]);
                    entry["start"] = item["start"].DeepClone();
                    entry["end"] = item["end"].DeepClone();
                    lines.Add(kind + ": " + FamilyName(doc, symbol) + " " + (symbol.Name ?? "") + " " + PointJson(s).ToString(Newtonsoft.Json.Formatting.None) + " → " + PointJson(e).ToString(Newtonsoft.Json.Formatting.None));
                }
                else
                {
                    if (item["point"] == null) throw new ToolFailure("For " + kind + ", point is required (mm).");
                    var p = PointForLevel(level, item["point"]);
                    entry["point"] = item["point"].DeepClone();
                    lines.Add(kind + ": " + FamilyName(doc, symbol) + " " + (symbol.Name ?? "") + " at " + PointJson(p).ToString(Newtonsoft.Json.Formatting.None));
                }
                payloadItems.Add(entry);
            }
            return Plan("Create structural members: " + payloadItems.Count, lines.Take(20), new JObject { ["members"] = payloadItems });
        }

        private JObject ApplyCreateStructuralMembers(UIApplication app, JObject payload)
        {
            var doc = RequireDoc(app);
            var items = (payload["members"] as JArray) ?? new JArray();
            var ids = new List<long>();
            var problems = new JArray();
            List<string> warnings;
            InTransaction(doc, "RevitIntelligentChat: structural members", () =>
            {
                foreach (JObject item in items)
                {
                    try
                    {
                        var kind = (string)item["kind"];
                        var symbol = doc.GetElement(MakeId((long)item["typeId"])) as FamilySymbol;
                        var level = doc.GetElement(MakeId((long)item["levelId"])) as Level;
                        if (symbol == null || level == null)
                        {
                            problems.Add(new JObject { ["reason"] = "type or level not found" });
                            continue;
                        }
                        if (!symbol.IsActive)
                        {
                            symbol.Activate();
                            doc.Regenerate();
                        }
                        FamilyInstance instance;
                        var structuralType = StructuralTypeOf(kind);
                        if (kind == "beam" || kind == "brace")
                            instance = doc.Create.NewFamilyInstance(Line.CreateBound(PointForLevel(level, item["start"]), PointForLevel(level, item["end"])), symbol, level, structuralType);
                        else
                            instance = doc.Create.NewFamilyInstance(PointForLevel(level, item["point"]), symbol, level, structuralType);
                        if (instance != null) ids.Add(IdValue(instance.Id));
                        else problems.Add(new JObject { ["reason"] = "Revit did not create the element" });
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

        // ---- create_material / assign_material ----

        private RevitWritePlan PrepareCreateMaterial(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var items = Objects(args, "materials").ToList();
            if (items.Count == 0) throw new ToolFailure("No materials specified (materials).");
            var payloadItems = new JArray();
            var lines = new List<string>();
            foreach (var item in items)
            {
                var name = RequiredStr(item, "name");
                var entry = new JObject
                {
                    ["name"] = name,
                    ["duplicateFrom"] = Str(item, "duplicateFrom") ?? "",
                    ["description"] = Str(item, "description") ?? "",
                };
                foreach (var key in new[] { "colorR", "colorG", "colorB", "transparency", "shininess", "smoothness" })
                {
                    var value = OptInt(item, key);
                    if (value.HasValue)
                        entry[key] = value.Value;
                }
                payloadItems.Add(entry);
                lines.Add("Material \"" + name + "\"" + (string.IsNullOrWhiteSpace(Str(item, "duplicateFrom")) ? "" : " (copy of \"" + Str(item, "duplicateFrom") + "\")"));
            }
            return Plan("Create materials: " + payloadItems.Count, lines, new JObject { ["materials"] = payloadItems });
        }

        private JObject ApplyCreateMaterial(UIApplication app, JObject payload)
        {
            var doc = RequireDoc(app);
            var items = (payload["materials"] as JArray) ?? new JArray();
            var created = new JArray();
            var problems = new JArray();
            List<string> warnings;
            InTransaction(doc, "RevitIntelligentChat: materials", () =>
            {
                foreach (JObject item in items)
                {
                    var name = (string)item["name"];
                    try
                    {
                        Material material = null;
                        var duplicateFrom = (string)item["duplicateFrom"];
                        if (!string.IsNullOrWhiteSpace(duplicateFrom))
                        {
                            var source = new FilteredElementCollector(doc).OfClass(typeof(Material)).Cast<Material>()
                                .FirstOrDefault(m => string.Equals(m.Name, duplicateFrom, StringComparison.OrdinalIgnoreCase));
                            if (source == null)
                            {
                                problems.Add(new JObject { ["name"] = name, ["reason"] = "source material \"" + duplicateFrom + "\" not found" });
                                continue;
                            }
                            material = source.Duplicate(name) as Material;
                        }
                        else
                        {
                            var createdId = Material.Create(doc, name);
                            material = createdId != null && createdId != ElementId.InvalidElementId ? doc.GetElement(createdId) as Material : null;
                        }
                        if (material == null)
                        {
                            problems.Add(new JObject { ["name"] = name, ["reason"] = "Revit did not create the material" });
                            continue;
                        }
                        var r = item["colorR"] != null && item["colorR"].Type != JTokenType.Null ? (int)item["colorR"] : (int?)null;
                        var g = item["colorG"] != null && item["colorG"].Type != JTokenType.Null ? (int)item["colorG"] : (int?)null;
                        var b = item["colorB"] != null && item["colorB"].Type != JTokenType.Null ? (int)item["colorB"] : (int?)null;
                        if (r.HasValue || g.HasValue || b.HasValue)
                            material.Color = new Color((byte)(r ?? 0), (byte)(g ?? 0), (byte)(b ?? 0));
                        if (item["transparency"] != null && item["transparency"].Type != JTokenType.Null) material.Transparency = Math.Max(0, Math.Min(100, (int)item["transparency"]));
                        if (item["shininess"] != null && item["shininess"].Type != JTokenType.Null) material.Shininess = Math.Max(0, Math.Min(100, (int)item["shininess"]));
                        if (item["smoothness"] != null && item["smoothness"].Type != JTokenType.Null) material.Smoothness = Math.Max(0, Math.Min(100, (int)item["smoothness"]));
                        var description = (string)item["description"];
                        if (!string.IsNullOrWhiteSpace(description))
                        {
                            try
                            {
                                var dp = material.get_Parameter(BuiltInParameter.ALL_MODEL_DESCRIPTION);
                                if (dp != null && !dp.IsReadOnly)
                                    dp.Set(description);
                            }
                            catch (Exception)
                            {
                            }
                        }
                        created.Add(new JObject { ["id"] = IdValue(material.Id), ["name"] = material.Name ?? "" });
                    }
                    catch (Exception ex)
                    {
                        problems.Add(new JObject { ["name"] = name, ["reason"] = ex.Message });
                    }
                }
                return 0;
            }, out warnings);
            var result = new JObject { ["applied"] = created.Count > 0, ["created"] = created };
            if (problems.Count > 0) result["problems"] = new JArray(problems.Take(50));
            AddWarnings(result, warnings);
            return result;
        }

        private Material ResolveMaterial(Document doc, JObject args)
        {
            var materialId = OptLong(args, "materialId");
            if (materialId.HasValue)
            {
                var byId = doc.GetElement(MakeId(materialId.Value)) as Material;
                if (byId == null) throw new ToolFailure("Material with id " + materialId.Value + " not found.");
                return byId;
            }
            var name = Str(args, "materialName");
            if (string.IsNullOrWhiteSpace(name))
                throw new ToolFailure("Specify materialName or materialId.");
            var all = new FilteredElementCollector(doc).OfClass(typeof(Material)).Cast<Material>().ToList();
            var exact = all.FirstOrDefault(m => string.Equals(m.Name, name, StringComparison.OrdinalIgnoreCase));
            if (exact != null) return exact;
            var partial = all.Where(m => (m.Name ?? "").IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0).ToList();
            if (partial.Count == 1) return partial[0];
            throw new ToolFailure("Material \"" + name + "\" " + (partial.Count == 0 ? "not found." : "is ambiguous: " + string.Join(", ", partial.Take(8).Select(m => m.Name))));
        }

        private RevitWritePlan PrepareAssignMaterial(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var ids = RequiredIds(args);
            var material = ResolveMaterial(doc, args);
            var elements = ResolveElements(doc, ids, false);
            var valid = new List<Element>();
            var skipped = 0;
            foreach (var element in elements)
            {
                Parameter p = null;
                try { p = element.get_Parameter(BuiltInParameter.MATERIAL_ID_PARAM); } catch (Exception) { }
                if (p == null || p.IsReadOnly)
                {
                    skipped++;
                    continue;
                }
                valid.Add(element);
            }
            if (valid.Count == 0)
                throw new ToolFailure("No element can be assigned a material through the MATERIAL_ID_PARAM parameter (for walls and floors, material is defined by the construction layers).");
            var lines = new List<string>
            {
                "Material: \"" + (material.Name ?? "") + "\" (id " + IdValue(material.Id) + ")",
                "Elements to change: " + valid.Count,
            };
            lines.AddRange(DescribeElements(doc, valid, 5));
            if (skipped > 0) lines.Add("Skipped (material is not assigned by parameter): " + skipped);
            return Plan("Assign material: " + valid.Count, lines, new JObject
            {
                ["elementIds"] = ToJArray(valid.Select(e => IdValue(e.Id))),
                ["materialId"] = IdValue(material.Id),
            });
        }

        private JObject ApplyAssignMaterial(UIApplication app, JObject payload)
        {
            var doc = RequireDoc(app);
            var materialId = MakeId((long)payload["materialId"]);
            var ids = Ids(payload, "elementIds");
            var applied = 0;
            var failed = 0;
            List<string> warnings;
            InTransaction(doc, "RevitIntelligentChat: assign material", () =>
            {
                foreach (var id in ids)
                {
                    var element = doc.GetElement(MakeId(id));
                    var p = element?.get_Parameter(BuiltInParameter.MATERIAL_ID_PARAM);
                    if (p == null || p.IsReadOnly)
                    {
                        failed++;
                        continue;
                    }
                    try
                    {
                        p.Set(materialId);
                        applied++;
                    }
                    catch (Exception)
                    {
                        failed++;
                    }
                }
                return 0;
            }, out warnings);
            var result = new JObject { ["applied"] = applied, ["failed"] = failed };
            AddWarnings(result, warnings);
            return result;
        }

        // ---- set_element_phase ----

        private RevitWritePlan PrepareSetElementPhase(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var ids = RequiredIds(args);
            var phaseText = RequiredStr(args, "phase");
            var kind = (Str(args, "kind", "created") ?? "created").ToLowerInvariant();
            if (kind != "created" && kind != "demolished")
                throw new ToolFailure("kind must be created or demolished.");
            Phase phase = null;
            var clear = kind == "demolished" && (string.Equals(phaseText, "нет", StringComparison.OrdinalIgnoreCase) || string.Equals(phaseText, "none", StringComparison.OrdinalIgnoreCase) || phaseText == "-");
            if (!clear)
                phase = ResolvePhase(doc, phaseText);
            var bip = kind == "created" ? BuiltInParameter.PHASE_CREATED : BuiltInParameter.PHASE_DEMOLISHED;
            var elements = ResolveElements(doc, ids, false);
            var valid = new List<Element>();
            foreach (var element in elements)
            {
                Parameter p = null;
                try { p = element.get_Parameter(bip); } catch (Exception) { }
                if (p == null || p.IsReadOnly)
                    continue;
                valid.Add(element);
            }
            if (valid.Count == 0)
                throw new ToolFailure("The phase cannot be changed for any of the elements (" + (kind == "created" ? "created" : "demolished") + ").");
            var lines = new List<string>
            {
                "Phase " + (kind == "created" ? "created" : "demolished") + ": " + (clear ? "clear" : (phase.Name ?? "")),
                "Elements: " + valid.Count,
            };
            lines.AddRange(DescribeElements(doc, valid, 5));
            return Plan("Set element phase: " + valid.Count, lines, new JObject
            {
                ["elementIds"] = ToJArray(valid.Select(e => IdValue(e.Id))),
                ["phaseId"] = clear ? -1L : IdValue(phase.Id),
                ["clear"] = clear,
                ["kind"] = kind,
            });
        }

        private JObject ApplySetElementPhase(UIApplication app, JObject payload)
        {
            var doc = RequireDoc(app);
            var kind = (string)payload["kind"];
            var clear = payload["clear"] != null && (bool)payload["clear"];
            var phaseId = clear ? ElementId.InvalidElementId : MakeId((long)payload["phaseId"]);
            var bip = kind == "created" ? BuiltInParameter.PHASE_CREATED : BuiltInParameter.PHASE_DEMOLISHED;
            var ids = Ids(payload, "elementIds");
            var applied = 0;
            var failed = 0;
            List<string> warnings;
            InTransaction(doc, "RevitIntelligentChat: element phase", () =>
            {
                foreach (var id in ids)
                {
                    var p = doc.GetElement(MakeId(id))?.get_Parameter(bip);
                    if (p == null || p.IsReadOnly)
                    {
                        failed++;
                        continue;
                    }
                    try
                    {
                        p.Set(phaseId);
                        applied++;
                    }
                    catch (Exception)
                    {
                        failed++;
                    }
                }
                return 0;
            }, out warnings);
            var result = new JObject { ["applied"] = applied, ["failed"] = failed };
            AddWarnings(result, warnings);
            return result;
        }

        // ---- manage_groups ----

        private RevitWritePlan PrepareManageGroups(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var action = (RequiredStr(args, "action") ?? "").ToLowerInvariant();
            if (action == "create")
            {
                var ids = RequiredIds(args);
                var elements = ResolveElements(doc, ids, true);
                if (elements.Count < 1) throw new ToolFailure("At least one element is required for a group.");
                var name = Str(args, "name");
                var lines = new List<string> { "Create group" + (string.IsNullOrWhiteSpace(name) ? "" : " \"" + name + "\"") + ": " + elements.Count + " elements" };
                lines.AddRange(DescribeElements(doc, elements, 5));
                return Plan("Create group from " + elements.Count + " elements", lines, new JObject
                {
                    ["action"] = "create",
                    ["elementIds"] = ToJArray(elements.Select(e => IdValue(e.Id))),
                    ["name"] = name ?? "",
                });
            }
            if (action == "ungroup")
            {
                Group group = null;
                var groupId = OptLong(args, "groupId");
                if (groupId.HasValue)
                    group = doc.GetElement(MakeId(groupId.Value)) as Group;
                var groupName = Str(args, "groupName");
                if (group == null && !string.IsNullOrWhiteSpace(groupName))
                {
                    group = new FilteredElementCollector(doc).OfClass(typeof(Group)).Cast<Group>()
                        .FirstOrDefault(g => string.Equals(g.GroupType?.Name, groupName, StringComparison.OrdinalIgnoreCase) || string.Equals(SafeElementName(g), groupName, StringComparison.OrdinalIgnoreCase));
                }
                if (group == null)
                    throw new ToolFailure("Group not found: specify groupId (the ElementId of the group instance) or groupName.");
                return Plan("Ungroup group", new[]
                {
                    "Group: " + DescribeElement(doc, group) + (group.GroupType != null ? " (type \"" + group.GroupType.Name + "\")" : ""),
                    "The group elements will become individual model elements.",
                }, new JObject { ["action"] = "ungroup", ["groupId"] = IdValue(group.Id) });
            }
            throw new ToolFailure("action must be create or ungroup.");
        }

        private JObject ApplyManageGroups(UIApplication app, JObject payload)
        {
            var doc = RequireDoc(app);
            var action = (string)payload["action"];
            List<string> warnings;
            var result = new JObject { ["applied"] = true, ["action"] = action };
            InTransaction(doc, "RevitIntelligentChat: groups", () =>
            {
                if (action == "create")
                {
                    var ids = Ids(payload, "elementIds").Select(MakeId).ToList();
                    var group = doc.Create.NewGroup(ids);
                    if (group != null)
                    {
                        var name = (string)payload["name"];
                        if (!string.IsNullOrWhiteSpace(name))
                        {
                            try { group.GroupType.Name = name; } catch (Exception) { }
                        }
                        result["groupId"] = IdValue(group.Id);
                        if (group.GroupType != null)
                            result["groupTypeId"] = IdValue(group.GroupType.Id);
                    }
                    else
                        throw new ToolFailure("Revit did not create a group from the specified elements.");
                }
                else
                {
                    var group = doc.GetElement(MakeId((long)payload["groupId"])) as Group;
                    if (group == null)
                        throw new ToolFailure("Group not found.");
                    var members = group.UngroupMembers();
                    if (members != null)
                        result["memberIds"] = ToJArray(members.Select(IdValue));
                }
                return 0;
            }, out warnings);
            AddWarnings(result, warnings);
            return result;
        }

        // ---- manage_join ----

        private RevitWritePlan PrepareManageJoin(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var action = (RequiredStr(args, "action") ?? "").ToLowerInvariant();
            if (action != "join" && action != "unjoin") throw new ToolFailure("action must be join or unjoin.");
            var ids = RequiredIds(args);
            if (ids.Count < 2) throw new ToolFailure("Joining requires at least two elements in elementIds.");
            var elements = ResolveElements(doc, ids, true);
            var lines = new List<string>
            {
                (action == "join" ? "Join geometry" : "Unjoin geometry") + ": elements " + elements.Count,
                "The first element is joined to each of the following elements.",
            };
            lines.AddRange(DescribeElements(doc, elements, 5));
            return Plan((action == "join" ? "Join elements: " : "Unjoin elements: ") + elements.Count, lines, new JObject
            {
                ["action"] = action,
                ["elementIds"] = ToJArray(elements.Select(e => IdValue(e.Id))),
            });
        }

        private JObject ApplyManageJoin(UIApplication app, JObject payload)
        {
            var doc = RequireDoc(app);
            var action = (string)payload["action"];
            var ids = Ids(payload, "elementIds");
            var applied = 0;
            var problems = new JArray();
            List<string> warnings;
            InTransaction(doc, "RevitIntelligentChat: join geometry", () =>
            {
                var first = doc.GetElement(MakeId(ids[0]));
                if (first == null) throw new ToolFailure("The first element was not found.");
                for (var i = 1; i < ids.Count; i++)
                {
                    var other = doc.GetElement(MakeId(ids[i]));
                    if (other == null)
                    {
                        problems.Add(new JObject { ["elementId"] = ids[i], ["reason"] = "element not found" });
                        continue;
                    }
                    try
                    {
                        if (action == "join")
                            JoinGeometryUtils.JoinGeometry(doc, first, other);
                        else
                            JoinGeometryUtils.UnjoinGeometry(doc, first, other);
                        applied++;
                    }
                    catch (Exception ex)
                    {
                        problems.Add(new JObject { ["elementId"] = ids[i], ["reason"] = ex.Message });
                    }
                }
                return 0;
            }, out warnings);
            var result = new JObject { ["applied"] = applied > 0, ["joined"] = applied, ["failed"] = problems.Count };
            if (problems.Count > 0) result["problems"] = new JArray(problems.Take(50));
            AddWarnings(result, warnings);
            return result;
        }
    }
}
