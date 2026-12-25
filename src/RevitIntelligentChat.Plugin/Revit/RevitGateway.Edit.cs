using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Architecture;
using Autodesk.Revit.DB.Mechanical;
using Autodesk.Revit.DB.Plumbing;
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
                    ["raw"] = Bool(item, "raw", false),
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
                    var raw = item["raw"] != null && (bool)item["raw"];
                    var ok = raw && !clear
                        ? TrySetRawParameterValue(match.Parameter, valueToken, out before, out after, out error)
                        : TrySetParameterValue(match.Parameter, valueToken, clear, out before, out after, out error);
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
            var activeView = doc.ActiveView;
            if (elements.Any(e => e is Level) || (activeView != null && elements.Any(e => e.Id == activeView.Id)))
                lines.Add("Deleting the active level or active view switches Revit to another available view before deleting.");
            lines.Add("Along with the elements, Revit may delete dependent tags, dimensions, and hosted elements.");
            var payload = new JObject { ["elementIds"] = ToJArray(elements.Select(e => IdValue(e.Id))) };
            return Plan("Delete elements: " + elements.Count, lines, payload);
        }

        private JObject ApplyDeleteElements(UIApplication app, JObject payload)
        {
            var doc = RequireDoc(app);
            var ids = Ids(payload, "elementIds").Select(MakeId).ToList();
            var deleted = new List<ElementId>();
            var problems = new JArray();
            var warnings = new List<string>();
            var previousView = doc.ActiveView;
            var levelIdSet = new HashSet<long>(ids.Where(id => doc.GetElement(id) is Level).Select(IdValue));
            var deletingActiveView = previousView != null && ids.Any(id => id == previousView.Id);
            if (app.ActiveUIDocument != null && (deletingActiveView || levelIdSet.Count > 0))
            {
                Level activeLevel = null;
                try { activeLevel = previousView != null ? previousView.GenLevel : null; } catch (Exception) { }
                if (deletingActiveView || (activeLevel != null && levelIdSet.Contains(IdValue(activeLevel.Id))))
                {
                    View safe = null;
                    try
                    {
                        safe = new FilteredElementCollector(doc).OfClass(typeof(View3D)).Cast<View3D>()
                            .FirstOrDefault(v => !v.IsTemplate && !ids.Any(id => IdValue(id) == IdValue(v.Id)));
                        if (safe == null)
                            safe = new FilteredElementCollector(doc).OfClass(typeof(View)).Cast<View>()
                                .FirstOrDefault(v => !v.IsTemplate && !ids.Any(id => IdValue(id) == IdValue(v.Id)) && (v.GenLevel == null || !levelIdSet.Contains(IdValue(v.GenLevel.Id))));
                    }
                    catch (Exception)
                    {
                    }
                    if (safe != null)
                    {
                        try { app.ActiveUIDocument.ActiveView = safe; } catch (Exception ex) { warnings.Add("Could not switch away from the active view: " + ex.Message); }
                    }
                }
            }
            var batchOk = false;
            var skipBatch = ids.Any(id => { var el = doc.GetElement(id); return el is Level || el is View; });
            if (!skipBatch)
            {
                try
                {
                    List<string> batchWarnings;
                    InTransaction(doc, "RevitIntelligentChat: delete elements", () =>
                    {
                        var batch = doc.Delete(ids);
                        if (batch != null) deleted.AddRange(batch);
                        return 0;
                    }, out batchWarnings);
                    warnings.AddRange(batchWarnings);
                    batchOk = true;
                }
                catch (Exception)
                {
                    batchOk = false;
                    deleted.Clear();
                }
            }
            if (!batchOk)
            {
                // Levels with dependent views and similar elements may fail in the collection overload:
                // delete each element in its own transaction so independent deletions succeed and failures are reported per id.
                foreach (var id in ids)
                {
                    using (var tx = new Transaction(doc, "RevitIntelligentChat: delete element"))
                    {
                        try
                        {
                            var opt = tx.GetFailureHandlingOptions();
                            opt.SetFailuresPreprocessor(new WarningClearPreprocessor());
                            try { opt.SetForcedModalHandling(false); } catch (Exception) { }
                            try { opt.SetClearAfterRollback(true); } catch (Exception) { }
                            tx.SetFailureHandlingOptions(opt);
                            tx.Start();
                            var single = doc.Delete(id);
                            if (single != null) deleted.AddRange(single);
                            var status = tx.Commit();
                            if (status != TransactionStatus.Committed)
                                problems.Add(new JObject { ["elementId"] = IdValue(id), ["reason"] = "transaction status " + status });
                        }
                        catch (Exception ex)
                        {
                            try { if (tx.GetStatus() == TransactionStatus.Started) tx.RollBack(); } catch (Exception) { }
                            problems.Add(new JObject { ["elementId"] = IdValue(id), ["reason"] = ex.Message });
                        }
                    }
                }
            }
            if (previousView != null && app.ActiveUIDocument != null && previousView.IsValidObject)
            {
                var viewDeleted = deleted.Any(d => IdValue(d) == IdValue(previousView.Id));
                var levelDeleted = false;
                try
                {
                    var previousLevel = previousView.GenLevel;
                    if (previousLevel != null)
                        levelDeleted = deleted.Any(d => IdValue(d) == IdValue(previousLevel.Id));
                }
                catch (Exception)
                {
                }
                if (!viewDeleted && !levelDeleted)
                {
                    try { app.ActiveUIDocument.ActiveView = previousView; } catch (Exception) { }
                }
            }
            var result = new JObject
            {
                ["applied"] = deleted.Count > 0,
                ["deletedCount"] = deleted.Count,
            };
            if (deleted.Count > 0)
                result["deletedIds"] = ToJArray(deleted.Take(300).Select(IdValue));
            if (problems.Count > 0) result["problems"] = problems;
            AddWarnings(result, warnings);
            return result;
        }

        // ---- change_element_type ----

        private static bool IsViewFamilyTypeFor(View view, ViewFamilyType vft)
        {
            if (view == null || vft == null) return false;
            if (string.Equals(view.ViewType.ToString(), vft.ViewFamily.ToString(), StringComparison.Ordinal)) return true;
            if (view.ViewType == ViewType.ThreeD) return vft.ViewFamily == ViewFamily.ThreeDimensional;
            if (view.ViewType == ViewType.DrawingSheet) return vft.ViewFamily == ViewFamily.Sheet;
            return false;
        }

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
                var viewFamilyCompatible = element is View && target is ViewFamilyType && IsViewFamilyTypeFor((View)element, (ViewFamilyType)target);
                if (!viewFamilyCompatible && (catId == ElementId.InvalidElementId || catId != targetCatId))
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

        private static void DetachWallJoinsNear(Document doc, Wall wall)
        {
            try
            {
                var lc = wall.Location as LocationCurve;
                if (lc == null || lc.Curve == null) return;
                var a = lc.Curve.GetEndPoint(0);
                var b = lc.Curve.GetEndPoint(1);
                foreach (var other in new FilteredElementCollector(doc).OfClass(typeof(Wall)).Cast<Wall>())
                {
                    if (other == null || other.Id == wall.Id) continue;
                    var olc = other.Location as LocationCurve;
                    if (olc == null || olc.Curve == null) continue;
                    var c = olc.Curve.GetEndPoint(0);
                    var d = olc.Curve.GetEndPoint(1);
                    bool nearC = c.DistanceTo(a) < 0.5 || c.DistanceTo(b) < 0.5;
                    bool nearD = d.DistanceTo(a) < 0.5 || d.DistanceTo(b) < 0.5;
                    bool otherMoved = false;
                    try
                    {
                        if (nearC) { WallUtils.DisallowWallJoinAtEnd(other, 0); otherMoved = true; }
                        if (nearD) { WallUtils.DisallowWallJoinAtEnd(other, 1); otherMoved = true; }
                        if (otherMoved)
                        {
                            bool nearA = a.DistanceTo(c) < 0.5 || a.DistanceTo(d) < 0.5;
                            bool nearB = b.DistanceTo(c) < 0.5 || b.DistanceTo(d) < 0.5;
                            if (nearA) WallUtils.DisallowWallJoinAtEnd(wall, 0);
                            if (nearB) WallUtils.DisallowWallJoinAtEnd(wall, 1);
                        }
                    }
                    catch (Exception) { }
                }
            }
            catch (Exception) { }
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
                        // Wall joins can block a wall type change (for example changing a basic wall to a curtain wall type):
                        // temporarily disallow joins at both ends before changing the type.
                        if (element is Wall && targetType is WallType)
                        {
                            try
                            {
                                DetachWallJoinsNear(doc, (Wall)element);
                                WallUtils.DisallowWallJoinAtEnd((Wall)element, 0);
                                WallUtils.DisallowWallJoinAtEnd((Wall)element, 1);
                            }
                            catch (Exception) { }
                        }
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
                var topText = Str(item, "topLevel");
                var topLevel = string.IsNullOrWhiteSpace(topText) ? null : ResolveLevel(doc, topText);
                var topOffset = Num(item, "topOffset", 0);
                if (topLevel == null && topOffset != 0) throw new ToolFailure("topOffset needs topLevel.");
                if (topLevel != null)
                {
                    if (item["height"] != null && item["height"].Type != JTokenType.Null)
                        throw new ToolFailure("Pass either height or topLevel for a wall, not both.");
                    height = (topLevel.Elevation - level.Elevation) * 304.8 + topOffset - baseOffset;
                    if (height <= 0) throw new ToolFailure("The top of the wall (" + topLevel.Name + ") must be above its base (" + level.Name + ").");
                }
                var lineText = Str(item, "locationLine");
                string locationLine = null;
                if (!string.IsNullOrWhiteSpace(lineText))
                {
                    locationLine = RevitToolLogic.WallLocationLines.FirstOrDefault(l => string.Equals(l, lineText.Trim(), StringComparison.OrdinalIgnoreCase));
                    if (locationLine == null) throw new ToolFailure("locationLine must be one of: " + string.Join(", ", RevitToolLogic.WallLocationLines) + ".");
                    if (wallType.Kind != WallKind.Basic || wallType.GetCompoundStructure() == null)
                        throw new ToolFailure("locationLine works only with basic walls; \"" + wallType.Name + "\" is not one.");
                }
                payloadItems.Add(new JObject
                {
                    ["start"] = item["start"].DeepClone(),
                    ["end"] = item["end"].DeepClone(),
                    ["topLevelId"] = topLevel != null ? IdValue(topLevel.Id) : (long?)null,
                    ["topOffset"] = topOffset,
                    ["locationLine"] = locationLine,
                    ["typeId"] = IdValue(wallType.Id),
                    ["levelId"] = IdValue(level.Id),
                    ["height"] = height,
                    ["baseOffset"] = baseOffset,
                    ["structural"] = Bool(item, "structural", false),
                    ["flip"] = Bool(item, "flip", false),
                    ["join"] = Bool(item, "join", true),
                });
                lines.Add("Wall " + PointJson(start).ToString(Newtonsoft.Json.Formatting.None) + " → " + PointJson(end).ToString(Newtonsoft.Json.Formatting.None) +
                    " mm, type " + (wallType.Name ?? "") + ", level " + level.Name + ", height " + height.ToString("0.###", CultureInfo.InvariantCulture) + " mm" +
                    (topLevel != null ? " up to " + topLevel.Name + (topOffset != 0 ? " " + topOffset.ToString("+0.###;-0.###", CultureInfo.InvariantCulture) + " mm" : "") : "") +
                    (locationLine != null ? ", location line " + locationLine : ""));
            }
            if (defaultTypeUsed) lines.Add("No type was specified for some walls — the first available wall type was used.");
            return Plan("Create walls: " + payloadItems.Count, lines.Take(20), new JObject { ["walls"] = payloadItems });
        }

        private sealed class WallCreationFailures : IFailuresPreprocessor
        {
            public readonly List<string> Warnings = new List<string>();
            public readonly List<string> Errors = new List<string>();
            public int ResolvedJoins;

            public FailureProcessingResult PreprocessFailures(FailuresAccessor accessor)
            {
                try
                {
                    var snapshot = new List<FailureMessageAccessor>();
                    var warningMessages = new List<FailureMessageAccessor>();
                    foreach (var message in accessor.GetFailureMessages()) snapshot.Add(message);
                    foreach (var message in snapshot)
                    {
                        try
                        {
                            var text = message.GetDescriptionText() ?? "";
                            if (message.GetSeverity() == FailureSeverity.Warning)
                            {
                                if (!Warnings.Contains(text)) Warnings.Add(text);
                                try { warningMessages.Add(message); } catch (Exception) { }
                                continue;
                            }
                            if (text.IndexOf("Can't keep elements joined", StringComparison.OrdinalIgnoreCase) >= 0)
                            {
                                try
                                {
                                    if (accessor.IsFailureResolutionPermitted(message))
                                    {
                                        accessor.ResolveFailure(message);
                                        ResolvedJoins++;
                                        if (!Warnings.Contains(text)) Warnings.Add(text);
                                        continue;
                                    }
                                }
                                catch (Exception) { }
                            }
                            try
                            {
                                var failing = message.GetFailingElementIds();
                                if (failing != null && failing.Count > 0)
                                    text += " (elements: " + string.Join(", ", failing.Select(IdValue)) + ")";
                            }
                            catch (Exception) { }
                            Errors.Add(text);
                        }
                        catch (Exception) { }
                    }
                    if (Errors.Count == 0)
                    {
                        foreach (var message in warningMessages)
                        {
                            try { accessor.DeleteWarning(message); } catch (Exception) { }
                        }
                        return FailureProcessingResult.Continue;
                    }
                    return FailureProcessingResult.ProceedWithRollBack;
                }
                catch (Exception)
                {
                    return FailureProcessingResult.Continue;
                }
            }
        }

        private static void SetWallConstraints(Document doc, Wall wall, JObject item)
        {
            if (item["topLevelId"] != null && item["topLevelId"].Type != JTokenType.Null
                && (!wall.get_Parameter(BuiltInParameter.WALL_HEIGHT_TYPE).Set(MakeId((long)item["topLevelId"]))
                    || !wall.get_Parameter(BuiltInParameter.WALL_TOP_OFFSET).Set(FromMm((double)item["topOffset"]))))
                throw new ToolFailure("The wall was created, but Revit did not set its top constraint.");
            var line = (string)item["locationLine"];
            if (line == null) return;
            if (!wall.get_Parameter(BuiltInParameter.WALL_KEY_REF_PARAM).Set((int)Enum.Parse(typeof(WallLocationLine), line)))
                throw new ToolFailure("The wall was created, but Revit did not set its location line.");
            // Revit places a new wall by its centre line. Measure the exterior face and move the wall so that the requested line is on start-end.
            doc.Regenerate();
            var face = HostObjectUtils.GetSideFaces(wall, ShellLayerType.Exterior)
                .Select(r => wall.GetGeometryObjectFromReference(r)).OfType<PlanarFace>().FirstOrDefault();
            if (face == null) throw new ToolFailure("The wall was created by its centre line: its exterior face could not be measured.");
            var structure = wall.WallType.GetCompoundStructure();
            var fromExterior = RevitToolLogic.WallLineFromExterior(line, structure.GetLayers().Select(l => l.Width).ToList(),
                structure.GetFirstCoreLayerIndex(), structure.GetLastCoreLayerIndex());
            var shift = fromExterior - (face.Origin - ToXyz(item["start"])).DotProduct(face.FaceNormal);
            if (Math.Abs(shift) > 1e-6) ElementTransformUtils.MoveElement(doc, wall.Id, face.FaceNormal * shift);
        }

        private JObject ApplyCreateWalls(UIApplication app, JObject payload)
        {
            var doc = RequireDoc(app);
            var items = (payload["walls"] as JArray) ?? new JArray();
            var ids = new List<long>();
            var problems = new JArray();
            var failures = new WallCreationFailures();
            using (var tx = new Transaction(doc, "RevitIntelligentChat: create walls"))
            {
                var options = tx.GetFailureHandlingOptions();
                options.SetFailuresPreprocessor(failures);
                try { options.SetForcedModalHandling(false); } catch (Exception) { }
                try { options.SetClearAfterRollback(true); } catch (Exception) { }
                try { options.SetDelayedMiniWarnings(false); } catch (Exception) { }
                tx.SetFailureHandlingOptions(options);
                tx.Start();
                foreach (JObject item in items)
                {
                    try
                    {
                        var wall = Wall.Create(doc, Line.CreateBound(ToXyz(item["start"]), ToXyz(item["end"])),
                            MakeId((long)item["typeId"]), MakeId((long)item["levelId"]),
                            FromMm((double)item["height"]), FromMm((double)item["baseOffset"]),
                            item["flip"] != null && (bool)item["flip"], item["structural"] != null && (bool)item["structural"]);
                        if (wall != null)
                        {
                            if (item["join"] != null && !(bool)item["join"])
                            {
                                try { WallUtils.DisallowWallJoinAtEnd(wall, 0); }
                                catch (Exception ex) { failures.Warnings.Add("Wall #" + IdValue(wall.Id) + ": could not disallow join at end 0: " + ex.Message); }
                                try { WallUtils.DisallowWallJoinAtEnd(wall, 1); }
                                catch (Exception ex) { failures.Warnings.Add("Wall #" + IdValue(wall.Id) + ": could not disallow join at end 1: " + ex.Message); }
                            }
                            ids.Add(IdValue(wall.Id));
                            try { SetWallConstraints(doc, wall, item); }
                            catch (Exception ex) { problems.Add(new JObject { ["elementId"] = IdValue(wall.Id), ["reason"] = ex.Message }); }
                        }
                        else
                            problems.Add(new JObject { ["reason"] = "Revit did not create the wall" });
                    }
                    catch (Exception ex)
                    {
                        problems.Add(new JObject { ["reason"] = ex.Message });
                    }
                }
                var status = tx.Commit();
                if (status != TransactionStatus.Committed)
                {
                    var reason = failures.Errors.Count > 0 ? string.Join("; ", failures.Errors.Take(3)) : "transaction rolled back by Revit (" + status + ")";
                    throw new ToolFailure("Revit did not apply the change: " + reason);
                }
            }
            var result = new JObject { ["applied"] = ids.Count > 0, ["created"] = ToJArray(ids) };
            if (failures.ResolvedJoins > 0) result["resolvedJoinFailures"] = failures.ResolvedJoins;
            if (problems.Count > 0) result["problems"] = new JArray(problems.Take(50));
            AddWarnings(result, failures.Warnings);
            return result;
        }

        private RevitWritePlan PrepareSetWallJoins(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var action = (RequiredStr(args, "action") ?? "").Trim().ToLowerInvariant();
            if (action != "disallow" && action != "allow") throw new ToolFailure("action must be disallow or allow.");
            var ids = RequiredIds(args);
            var ends = new List<int>();
            if (args["ends"] is JArray endsArr)
            {
                foreach (var t in endsArr)
                {
                    if (t == null || t.Type == JTokenType.Null)
                        throw new ToolFailure("Wall end index must be 0 or 1.");
                    int e;
                    if (t.Type == JTokenType.Integer)
                    {
                        var raw = t.Value<long>();
                        if (raw != 0 && raw != 1) throw new ToolFailure("Wall end index must be 0 or 1.");
                        e = (int)raw;
                    }
                    else if (t.Type == JTokenType.Float)
                    {
                        var value = t.Value<double>();
                        if (double.IsNaN(value) || double.IsInfinity(value) || value != Math.Floor(value) || (value != 0 && value != 1))
                            throw new ToolFailure("Wall end index must be 0 or 1.");
                        e = value == 1 ? 1 : 0;
                    }
                    else if (!int.TryParse(t.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out e))
                        throw new ToolFailure("Wall end index must be 0 or 1.");
                    if (e != 0 && e != 1) throw new ToolFailure("Wall end index must be 0 or 1.");
                    if (!ends.Contains(e)) ends.Add(e);
                }
            }
            if (ends.Count == 0) { ends.Add(0); ends.Add(1); }
            var wallIds = new List<long>();
            var skipped = new JArray();
            foreach (var id in ids)
            {
                var element = doc.GetElement(MakeId(id));
                if (element is Wall wall)
                    wallIds.Add(IdValue(wall.Id));
                else
                    skipped.Add(id);
            }
            if (wallIds.Count == 0) throw new ToolFailure("No walls were found among elementIds.");
            var payload = new JObject
            {
                ["action"] = action,
                ["wallIds"] = ToJArray(wallIds),
                ["ends"] = ToJArray(ends.Select(x => (long)x)),
                ["skipped"] = skipped,
            };
            var lines = new List<string>
            {
                (action == "disallow" ? "Disallow" : "Allow") + " automatic end joins on " + wallIds.Count + " wall(s), ends: " + string.Join(", ", ends),
                "Walls: " + string.Join(", ", wallIds.Take(10)) + (wallIds.Count > 10 ? " ..." : ""),
            };
            if (skipped.Count > 0)
                lines.Add("Skipped non-wall or missing element(s): " + string.Join(", ", skipped.Take(10)) + (skipped.Count > 10 ? " ..." : ""));
            return Plan("Wall end joins: " + action + " " + wallIds.Count, lines, payload);
        }

        private JObject ApplySetWallJoins(UIApplication app, JObject payload)
        {
            var doc = RequireDoc(app);
            var action = (string)payload["action"];
            var wallIds = Ids(payload, "wallIds");
            var ends = Ids(payload, "ends").Select(x => (int)x).ToList();
            if (ends.Count == 0) { ends.Add(0); ends.Add(1); }
            int count = 0;
            var problems = new JArray();
            List<string> warnings;
            InTransaction(doc, "RevitIntelligentChat: wall end joins", () =>
            {
                foreach (var id in wallIds)
                {
                    var wall = doc.GetElement(MakeId(id)) as Wall;
                    if (wall == null) { problems.Add(new JObject { ["elementId"] = id, ["reason"] = "wall not found" }); continue; }
                    foreach (var end in ends)
                    {
                        try
                        {
                            if (action == "disallow") WallUtils.DisallowWallJoinAtEnd(wall, end);
                            else WallUtils.AllowWallJoinAtEnd(wall, end);
                            count++;
                        }
                        catch (Exception ex)
                        {
                            problems.Add(new JObject { ["elementId"] = id, ["end"] = end, ["reason"] = ex.Message });
                        }
                    }
                }
                return 0;
            }, out warnings);
            var result = new JObject
            {
                ["applied"] = count > 0,
                ["action"] = action,
                ["changed"] = count,
                ["skipped"] = payload["skipped"] != null ? payload["skipped"].DeepClone() : new JArray(),
            };
            if (problems.Count > 0) result["problems"] = new JArray(problems.Take(50));
            AddWarnings(result, warnings);
            return result;
        }

        // ---- create_floors / create_ceilings ----

        private RevitWritePlan PrepareCreateRoofs(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var items = Objects(args, "roofs").ToList();
            if (items.Count == 0) throw new ToolFailure("No roofs specified (roofs).");
            var payloadItems = new JArray();
            var lines = new List<string>();
            foreach (var item in items)
            {
                var kind = (Str(item, "kind", "footprint") ?? "footprint").Trim().ToLowerInvariant();
                if (kind != "footprint" && kind != "extrusion")
                    throw new ToolFailure("roof kind must be footprint or extrusion.");
                if (kind == "extrusion")
                {
                    var profileIn = item["profile"] as JArray ?? item["points"] as JArray;
                    if (profileIn == null || profileIn.Count < 2)
                        throw new ToolFailure("Extrusion roof requires profile (or points): an open polyline of 3D points in model mm (at least two points; three non-collinear points unless plane is specified).");
                    var raw = new List<XYZ>();
                    foreach (var token in profileIn) raw.Add(ToXyz(token));
                    if (raw.Count > 1 && raw[0].IsAlmostEqualTo(raw[raw.Count - 1], 1e-4))
                        throw new ToolFailure("Extrusion roof profile must be an open polyline. Do not close the profile (do not repeat the first point) and do not pass the closed roof cross-section loop; pass the top profile chain (for example eave → ridge → eave).");
                    // remove consecutive duplicates
                    var cleaned = new List<XYZ>();
                    foreach (var p in raw) if (cleaned.Count == 0 || !cleaned[cleaned.Count - 1].IsAlmostEqualTo(p, 1e-4)) cleaned.Add(p);
                    if (cleaned.Count < 2) throw new ToolFailure("Extrusion roof profile must contain at least two distinct points.");
                    raw = cleaned;
                    XYZ normal;
                    XYZ origin;
                    XYZ xAxis;
                    XYZ yAxis;
                    var planeSpec = item["plane"] as JObject;
                    if (planeSpec != null)
                    {
                        origin = ToXyz(planeSpec["origin"] != null ? planeSpec["origin"] : throw new ToolFailure("plane.origin is required."));
                        xAxis = ToVector(planeSpec["xAxis"] != null ? planeSpec["xAxis"] : throw new ToolFailure("plane.xAxis is required.")).Normalize();
                        yAxis = planeSpec["yAxis"] != null ? ToVector(planeSpec["yAxis"]).Normalize() : XYZ.BasisZ;
                        if (xAxis.GetLength() < 1e-9 || yAxis.GetLength() < 1e-9 || xAxis.CrossProduct(yAxis).GetLength() < 1e-6)
                            throw new ToolFailure("plane.xAxis and plane.yAxis must be non-zero and non-parallel.");
                        if (Math.Abs(xAxis.Z) > 0.02)
                            throw new ToolFailure("plane.xAxis must be horizontal (profile plane parallel to the vertical Z axis).");
                        normal = xAxis.CrossProduct(yAxis).Normalize();
                        if (Math.Abs(normal.Z) > 0.02)
                            throw new ToolFailure("The extrusion profile plane must be vertical (normal horizontal).");
                    }
                    else
                    {
                        if (raw.Count < 3) throw new ToolFailure("Extrusion roof profile needs at least three points or an explicit plane {origin, xAxis, yAxis} when only two points are specified.");
                        var normalSum = XYZ.Zero;
                        for (var i = 0; i < raw.Count; i++)
                        {
                            var cur = raw[i];
                            var next = raw[(i + 1) % raw.Count];
                            normalSum += new XYZ((cur.Y - next.Y) * (cur.Z + next.Z), (cur.Z - next.Z) * (cur.X + next.X), (cur.X - next.X) * (cur.Y + next.Y));
                        }
                        if (normalSum.GetLength() < 1e-8) throw new ToolFailure("Extrusion roof profile points are collinear; specify plane {origin, xAxis, yAxis} or add a non-collinear point.");
                        normal = normalSum.Normalize();
                        if (Math.Abs(normal.Z) > 0.02)
                            throw new ToolFailure("Extrusion roof profile must lie in a vertical plane parallel to the Z axis (its plane normal must be horizontal).");
                        origin = raw[0];
                        yAxis = XYZ.BasisZ;
                        xAxis = yAxis.CrossProduct(normal).Normalize();
                        normal = xAxis.CrossProduct(yAxis).Normalize();
                    }
                    var tol = FromMm(1.5);
                    foreach (var p in raw)
                    {
                        var dist = Math.Abs((p - origin).DotProduct(normal));
                        if (dist > tol)
                            throw new ToolFailure("Extrusion roof profile points are not coplanar with the profile plane (maximum deviation " + Round(ToMm(dist), 2) + " mm).");
                    }
                    var projected = raw.Select(p => p - normal * (p - origin).DotProduct(normal)).ToList();
                    var extrusionStart = Num(item, "extrusionStart", 0);
                    if (item["extrusionEnd"] == null)
                        throw new ToolFailure("Extrusion roof requires extrusionEnd (offset in mm along the reference plane normal).");
                    var extrusionEnd = Num(item, "extrusionEnd", 0);
                    if (Math.Abs(extrusionEnd - extrusionStart) < 1e-6)
                        throw new ToolFailure("Extrusion roof extrusionStart and extrusionEnd must differ.");
                    var level = string.IsNullOrWhiteSpace(Str(item, "level")) ? DefaultLevel(doc) : ResolveLevel(doc, Str(item, "level"));
                    var type = ResolveType(doc, item, typeof(RoofType), allowDefault: true, what: "roof type");
                    var entry = new JObject
                    {
                        ["kind"] = "extrusion",
                        ["typeId"] = IdValue(type.Id),
                        ["levelId"] = IdValue(level.Id),
                        ["profile"] = new JArray(projected.Select(PointJson)),
                        ["planeOrigin"] = PointJson(origin),
                        ["planeX"] = PointJson(xAxis),
                        ["planeY"] = PointJson(yAxis),
                        ["planeNormal"] = PointJson(normal),
                        ["extrusionStart"] = extrusionStart,
                        ["extrusionEnd"] = extrusionEnd,
                    };
                    if (item["baseOffset"] != null) entry["baseOffset"] = Num(item, "baseOffset", 0);
                    payloadItems.Add(entry);
                    lines.Add("Extrusion roof: open profile " + projected.Count + " points, vertical plane origin " + PointJson(origin).ToString(Newtonsoft.Json.Formatting.None) + ", extrusion " + extrusionStart.ToString("0.###", CultureInfo.InvariantCulture) + " → " + extrusionEnd.ToString("0.###", CultureInfo.InvariantCulture) + " mm, type " + (type.Name ?? "") + ", level " + level.Name);
                    continue;
                }
                var points = item["points"] as JArray;
                var loops = item["loops"] as JArray;
                if (loops != null && loops.Count > 0)
                {
                    foreach (JArray loopPoints in loops)
                    {
                        if (loopPoints == null || loopPoints.Count < 3) throw new ToolFailure("The roof loop must contain at least three points.");
                        foreach (var p in loopPoints) ToXyz(p);
                    }
                }
                else if (points == null || points.Count < 3) throw new ToolFailure("The roof footprint must contain at least three points.");
                else foreach (var p in points) ToXyz(p);
                var level2 = string.IsNullOrWhiteSpace(Str(item, "level")) ? DefaultLevel(doc) : ResolveLevel(doc, Str(item, "level"));
                var type2 = ResolveType(doc, item, typeof(RoofType), allowDefault: true, what: "roof type");
                var slope = Num(item, "slopeAngle", 0);
                var slopeEdges = (Str(item, "slopeEdges", "all") ?? "all").Trim().ToLowerInvariant();
                if (slopeEdges != "all" && slopeEdges != "longest" && slopeEdges != "shortest")
                    throw new ToolFailure("slopeEdges must be all, longest, or shortest.");
                var overhang = Num(item, "overhang", 0);
                var baseOffset = Num(item, "baseOffset", 0);
                var edgeSlopes = item["edgeSlopes"] as JArray;
                JArray edgeSlopesOut = null;
                if (edgeSlopes != null && edgeSlopes.Count > 0)
                {
                    edgeSlopesOut = new JArray();
                    foreach (JObject es in edgeSlopes)
                    {
                        if (es == null || es["a"] == null || es["b"] == null) throw new ToolFailure("Every edgeSlopes entry requires a and b points.");
                        var ea = ToXyz(es["a"]);
                        var eb = ToXyz(es["b"]);
                        var defines = es["definesSlope"] == null || (bool)es["definesSlope"];
                        var edgeAngle = Num(es, "slopeAngle", 0);
                        if (defines && edgeAngle <= 1e-9) throw new ToolFailure("edgeSlopes entry with definesSlope=true requires a positive slopeAngle in degrees.");
                        var eo = new JObject
                        {
                            ["a"] = new JArray(Math.Round(ea.X * 304.8, 3), Math.Round(ea.Y * 304.8, 3)),
                            ["b"] = new JArray(Math.Round(eb.X * 304.8, 3), Math.Round(eb.Y * 304.8, 3)),
                            ["definesSlope"] = defines,
                        };
                        if (defines) eo["slopeAngle"] = edgeAngle;
                        edgeSlopesOut.Add(eo);
                    }
                }
                var entry2 = new JObject
                {
                    ["kind"] = "footprint",
                    ["typeId"] = IdValue(type2.Id),
                    ["levelId"] = IdValue(level2.Id),
                    ["slopeAngle"] = slope,
                    ["slopeEdges"] = slopeEdges,
                    ["overhang"] = overhang,
                    ["baseOffset"] = baseOffset,
                };
                if (edgeSlopesOut != null) entry2["edgeSlopes"] = edgeSlopesOut;
                if (loops != null && loops.Count > 0) entry2["loops"] = loops.DeepClone();
                else entry2["points"] = points.DeepClone();
                payloadItems.Add(entry2);
                var pointCount = loops != null && loops.Count > 0 ? loops.Sum(l => ((JArray)l).Count) : points.Count;
                lines.Add("Roof: " + pointCount + " footprint points" + (loops != null && loops.Count > 0 ? " in " + loops.Count + " loops" : "") + ", type " + (type2.Name ?? "") + ", level " + level2.Name
                    + (Math.Abs(slope) > 1e-9 ? ", slope " + slope.ToString("0.###", CultureInfo.InvariantCulture) + " deg (" + slopeEdges + " edges)" : "")
                    + (Math.Abs(overhang) > 1e-9 ? ", overhang " + overhang.ToString("0.###", CultureInfo.InvariantCulture) + " mm" : "")
                    + (Math.Abs(baseOffset) > 1e-9 ? ", base offset " + baseOffset.ToString("0.###", CultureInfo.InvariantCulture) + " mm" : ""));
            }
            return Plan("Create roofs: " + payloadItems.Count, lines.Take(20), new JObject { ["roofs"] = payloadItems });
        }

        private static List<XYZ> ReadLoopPoints(JArray points)
        {
            var pts = new List<XYZ>();
            foreach (var p in points)
            {
                var xyz = ToXyz(p);
                pts.Add(new XYZ(xyz.X, xyz.Y, 0));
            }
            // remove duplicate closing point if present
            if (pts.Count > 1 && pts[0].IsAlmostEqualTo(pts[pts.Count - 1])) pts.RemoveAt(pts.Count - 1);
            return pts;
        }

        private static double SignedArea(List<XYZ> pts)
        {
            double area = 0;
            for (var i = 0; i < pts.Count; i++)
            {
                var a = pts[i];
                var b = pts[(i + 1) % pts.Count];
                area += a.X * b.Y - b.X * a.Y;
            }
            return area;
        }

        private JObject ApplyCreateRoofs(UIApplication app, JObject payload)
        {
            var doc = RequireDoc(app);
            var items = payload["roofs"] as JArray ?? new JArray();
            var ids = new List<long>();
            var problems = new JArray();
            List<string> warnings;
            InTransaction(doc, "RevitIntelligentChat: create roofs", () =>
            {
                foreach (JObject item in items)
                {
                    var stage = "start";
                    try
                    {
                        var level = doc.GetElement(MakeId((long)item["levelId"])) as Level;
                        var roofType = doc.GetElement(MakeId((long)item["typeId"])) as RoofType;
                        if (level == null || roofType == null)
                        {
                            problems.Add(new JObject { ["reason"] = "level or roof type not found" });
                            continue;
                        }
                        if (item["kind"] != null && string.Equals((string)item["kind"], "extrusion", StringComparison.OrdinalIgnoreCase))
                        {
                            var extrusion = CreateExtrusionRoof(doc, item, level, roofType);
                            ids.Add(IdValue(extrusion.Id));
                            continue;
                        }
                        var loopsJson = item["loops"] as JArray;
                        var loopPointLists = new List<List<XYZ>>();
                        if (loopsJson != null && loopsJson.Count > 0)
                        {
                            foreach (JArray loopArr in loopsJson)
                            {
                                var lp = ReadLoopPoints(loopArr);
                                if (lp.Count >= 3) loopPointLists.Add(lp);
                            }
                        }
                        else
                        {
                            var lp = ReadLoopPoints((JArray)item["points"]);
                            if (lp.Count >= 3) loopPointLists.Add(lp);
                        }
                        if (loopPointLists.Count == 0)
                        {
                            problems.Add(new JObject { ["reason"] = "no valid roof loop" });
                            continue;
                        }
                        // outer loop positive area; openings negative area
                        for (int k = 0; k < loopPointLists.Count; k++)
                        {
                            var a = SignedArea(loopPointLists[k]);
                            if (k == 0 && a < 0) loopPointLists[k].Reverse();
                            if (k > 0 && a > 0) loopPointLists[k].Reverse();
                        }
                        FootPrintRoof roof = null;
                        var holesSkipped = false;
                        var attempts = new List<List<List<XYZ>>>();
                        attempts.Add(loopPointLists);
                        if (loopPointLists.Count > 1) attempts.Add(new List<List<XYZ>> { loopPointLists[0] });
                        Exception lastEx = null;
                        foreach (var attempt in attempts)
                        {
                            try
                            {
                                var curves = new CurveArray();
                                var lengths = new List<double>();
                                var loopLengths = new List<List<double>>();
                                foreach (var lp in attempt)
                                {
                                    var ll = new List<double>();
                                    for (var i = 0; i < lp.Count; i++)
                                    {
                                        var a = lp[i];
                                        var b = lp[(i + 1) % lp.Count];
                                        var line = Line.CreateBound(a, b);
                                        curves.Append(line);
                                        lengths.Add(line.Length);
                                        ll.Add(line.Length);
                                    }
                                    loopLengths.Add(ll);
                                }
#pragma warning disable 618
                                ModelCurveArray profile = new ModelCurveArray();
                                stage = "NewFootPrintRoof";
                                roof = doc.Create.NewFootPrintRoof(curves, level, roofType, out profile);
#pragma warning restore 618
                                if (roof != null)
                                {
                                    stage = "profile";
                                    var modelCurves = new List<ModelCurve>();
                                    foreach (ModelCurve mc in profile) modelCurves.Add(mc);
                                    if (modelCurves.Count > 0)
                                    {
                                        var slope = item["slopeAngle"] != null ? (double)item["slopeAngle"] : 0;
                                        var mode = item["slopeEdges"] != null ? (string)item["slopeEdges"] : "all";
                                        var edgeSlopes = item["edgeSlopes"] as JArray;
                                        if (edgeSlopes != null && edgeSlopes.Count > 0)
                                        {
                                            var used = new HashSet<int>();
                                            foreach (JObject es in edgeSlopes)
                                            {
                                                var ea = (JArray)es["a"]; var eb = (JArray)es["b"];
                                                double ax = (double)ea[0], ay = (double)ea[1], bx = (double)eb[0], by = (double)eb[1];
                                                bool defines = es["definesSlope"] == null || (bool)es["definesSlope"];
                                                double edgeAngle = es["slopeAngle"] != null ? (double)es["slopeAngle"] : 0;
                                                int best = -1; double bestDist = double.MaxValue;
                                                for (var mi = 0; mi < modelCurves.Count; mi++)
                                                {
                                                    if (used.Contains(mi)) continue;
                                                    Curve mc0;
                                                    try { mc0 = modelCurves[mi].GeometryCurve; } catch (Exception) { continue; }
                                                    if (mc0 == null) continue;
                                                    var p0 = mc0.GetEndPoint(0); var p1 = mc0.GetEndPoint(1);
                                                    double x0 = p0.X * 304.8, y0 = p0.Y * 304.8, x1 = p1.X * 304.8, y1 = p1.Y * 304.8;
                                                    double dForward = Math.Sqrt(Math.Pow(x0 - ax, 2) + Math.Pow(y0 - ay, 2)) + Math.Sqrt(Math.Pow(x1 - bx, 2) + Math.Pow(y1 - by, 2));
                                                    double dReverse = Math.Sqrt(Math.Pow(x0 - bx, 2) + Math.Pow(y0 - by, 2)) + Math.Sqrt(Math.Pow(x1 - ax, 2) + Math.Pow(y1 - ay, 2));
                                                    double d = Math.Min(dForward, dReverse);
                                                    if (d < bestDist) { bestDist = d; best = mi; }
                                                }
                                                if (best >= 0 && bestDist <= 2.0)
                                                {
                                                    used.Add(best);
                                                    try
                                                    {
                                                        roof.set_DefinesSlope(modelCurves[best], defines);
                                                        if (defines) roof.set_SlopeAngle(modelCurves[best], Math.Tan(edgeAngle * Math.PI / 180.0));
                                                    }
                                                    catch (Exception ex) { problems.Add(new JObject { ["reason"] = "edgeSlopes: failed for edge (" + ax + "," + ay + ")-(" + bx + "," + by + "): " + ex.Message }); }
                                                }
                                                else
                                                {
                                                    problems.Add(new JObject { ["reason"] = "edgeSlopes entry not matched to footprint curves: (" + ax + "," + ay + ")-(" + bx + "," + by + ")" });
                                                }
                                            }
                                        }
                                        else if (slope > 1e-9 && modelCurves.Count == lengths.Count)
                                        {
                                            var maxLen = lengths.Max();
                                            var minLen = lengths.Min();
                                            var ratio = Math.Tan(slope * Math.PI / 180.0);
                                            for (var i = 0; i < modelCurves.Count; i++)
                                            {
                                                var selected = mode == "all" || (mode == "longest" && lengths[i] >= maxLen * 0.99) || (mode == "shortest" && lengths[i] <= minLen * 1.01);
                                                try
                                                {
                                                    roof.set_DefinesSlope(modelCurves[i], selected);
                                                    if (selected) roof.set_SlopeAngle(modelCurves[i], ratio);
                                                }
                                                catch (Exception) { }
                                            }
                                        }
                                        var overhang = item["overhang"] != null ? (double)item["overhang"] : 0;
                                        if (Math.Abs(overhang) > 1e-9)
                                        {
                                            foreach (var mc in modelCurves)
                                            {
                                                try { roof.set_Offset(mc, FromMm(overhang)); } catch (Exception) { }
                                            }
                                        }
                                    }
                                    if (item["baseOffset"] != null && Math.Abs((double)item["baseOffset"]) > 1e-9)
                                    {
                                        try
                                        {
                                            var off = roof.get_Parameter(BuiltInParameter.ROOF_LEVEL_OFFSET_PARAM);
                                            if (off != null && !off.IsReadOnly) off.Set(FromMm((double)item["baseOffset"]));
                                        }
                                        catch (Exception) { }
                                    }
                                    break;
                                }
                            }
                            catch (Exception ex)
                            {
                                lastEx = ex;
                                roof = null;
                                if (attempt == attempts[attempts.Count - 1]) throw;
                                holesSkipped = true;
                            }
                        }
                        if (roof == null)
                        {
                            problems.Add(new JObject { ["reason"] = stage + ": " + (lastEx != null ? lastEx.Message : "Revit did not create the roof") });
                            continue;
                        }
                        ids.Add(IdValue(roof.Id));
                    }
                    catch (Exception ex)
                    {
                        problems.Add(new JObject { ["reason"] = stage + ": " + ex.GetType().Name + ": " + ex.Message });
                    }
                }
                return 0;
            }, out warnings);
            var result = new JObject { ["applied"] = ids.Count > 0, ["created"] = ToJArray(ids) };
            if (problems.Count > 0) result["problems"] = new JArray(problems.Take(50));
            AddWarnings(result, warnings);
            return result;
        }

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
                var loops = item["loops"] as JArray;
                if (loops != null && loops.Count > 0)
                {
                    foreach (JArray loopPoints in loops)
                    {
                        if (loopPoints == null || loopPoints.Count < 3) throw new ToolFailure("The " + (ceiling ? "ceiling" : "floor") + " loop must contain at least three points.");
                        foreach (var p in loopPoints) ToXyz(p);
                    }
                }
                else if (points == null || points.Count < 3) throw new ToolFailure("The " + (ceiling ? "ceiling" : "floor") + " outline must contain at least three points.");
                else foreach (var p in points) ToXyz(p);
                var level = string.IsNullOrWhiteSpace(Str(item, "level")) ? DefaultLevel(doc) : ResolveLevel(doc, Str(item, "level"));
                ElementType type = ceiling
                    ? ResolveType(doc, item, typeof(CeilingType), allowDefault: true, what: "ceiling type")
                    : ResolveType(doc, item, typeof(FloorType), allowDefault: true, what: "floor type");
                var offset = Num(item, "offset", 0);
                var payloadItem = new JObject
                {
                    ["typeId"] = IdValue(type.Id),
                    ["levelId"] = IdValue(level.Id),
                    ["offset"] = offset,
                    ["structural"] = Bool(item, "structural", false),
                    ["ceiling"] = ceiling,
                };
                if (loops != null && loops.Count > 0) payloadItem["loops"] = loops.DeepClone();
                else payloadItem["points"] = points.DeepClone();
                payloadItems.Add(payloadItem);
                var pointCount = loops != null && loops.Count > 0 ? loops.Sum(l => ((JArray)l).Count) : points.Count;
                lines.Add((ceiling ? "Ceiling" : "Floor") + ": " + pointCount + " points" + (loops != null && loops.Count > 0 ? " in " + loops.Count + " loops" : "") + ", type " + (type.Name ?? "") + ", level " + level.Name + (Math.Abs(offset) > 1e-9 ? ", offset " + offset.ToString("0.###", CultureInfo.InvariantCulture) + " mm" : ""));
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
                        var z = level != null ? level.Elevation : 0.0;
                        var loopsJson = item["loops"] as JArray;
                        var loops = new List<CurveLoop>();
                        if (loopsJson != null && loopsJson.Count > 0)
                        {
                            foreach (JArray loopPoints in loopsJson)
                                loops.Add(LoopFromPoints(loopPoints, z));
                        }
                        else
                        {
                            loops.Add(LoopFromPoints((JArray)item["points"], z));
                        }
                        Element created;
#if REVIT2022_OR_LATER
                        if (ceiling)
                            created = Ceiling.Create(doc, loops, typeId, MakeId((long)item["levelId"]));
                        else
                            created = Floor.Create(doc, loops, typeId, MakeId((long)item["levelId"]));
#else
                        var curves = new CurveArray();
                        foreach (Curve c in loops[0])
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
            var problems = new JArray();
            List<string> warnings;
            InTransaction(doc, "RevitIntelligentChat: create rooms", () =>
            {
                foreach (JObject item in items)
                {
                    var level = doc.GetElement(MakeId((long)item["levelId"])) as Level;
                    if (level == null)
                    {
                        problems.Add(new JObject { ["levelId"] = item["levelId"], ["reason"] = "level not found" });
                        continue;
                    }
                    var uv = new UV(FromMm((double)item["x"]), FromMm((double)item["y"]));
                    var room = doc.Create.NewRoom(level, uv);
                    if (room == null)
                    {
                        problems.Add(new JObject { ["level"] = level.Name, ["reason"] = "Revit did not create the room" });
                        continue;
                    }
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
                    var info = RoomDiagnosticsJson(room);
                    created.Add(info);
                    if (!(info["placed"] != null && (bool)info["placed"]))
                    {
                        problems.Add(new JObject
                        {
                            ["roomId"] = IdValue(room.Id),
                            ["name"] = room.Name ?? "",
                            ["reason"] = "Room is unplaced at the requested point (the point is outside a closed boundary or walls have gaps). Add walls/room separation lines and recreate the room with repair_rooms.",
                        });
                    }
                }
                return 0;
            }, out warnings);
            var result = new JObject { ["applied"] = created.Count > 0, ["created"] = created };
            if (problems.Count > 0) result["problems"] = new JArray(problems.Take(50));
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

        private static void ParseBasisVectors(JObject item, out XYZ bx, out XYZ by, out XYZ bz)
        {
            if (item["basisX"] == null || item["basisY"] == null || item["basisZ"] == null)
                throw new ToolFailure("basisX, basisY, and basisZ must all be specified together.");
            bx = NormalizeVector(ToXyz(item["basisX"]));
            by = NormalizeVector(ToXyz(item["basisY"]));
            bz = NormalizeVector(ToXyz(item["basisZ"]));
            if (bx == null || by == null || bz == null)
                throw new ToolFailure("Basis vectors must be non-zero.");
            if (Math.Abs(bx.DotProduct(by)) > 0.01 || Math.Abs(bx.DotProduct(bz)) > 0.01 || Math.Abs(by.DotProduct(bz)) > 0.01)
                throw new ToolFailure("Basis vectors must be mutually perpendicular.");
            var det = bx.X * (by.Y * bz.Z - by.Z * bz.Y) - bx.Y * (by.X * bz.Z - by.Z * bz.X) + bx.Z * (by.X * bz.Y - by.Y * bz.X);
            if (det < 0.9)
                throw new ToolFailure("Basis vectors must form a right-handed frame.");
        }

        private static View ReferencePlaneView(Document doc)
        {
            var active = doc.ActiveView;
            if (active != null && !active.IsTemplate &&
                (active.ViewType == ViewType.FloorPlan || active.ViewType == ViewType.CeilingPlan || active.ViewType == ViewType.EngineeringPlan || active.ViewType == ViewType.ThreeD))
                return active;
            var v = new FilteredElementCollector(doc).OfClass(typeof(View)).Cast<View>()
                .FirstOrDefault(x => !x.IsTemplate && x.ViewType == ViewType.FloorPlan)
                ?? new FilteredElementCollector(doc).OfClass(typeof(View)).Cast<View>()
                .FirstOrDefault(x => !x.IsTemplate && x.ViewType == ViewType.ThreeD)
                ?? new FilteredElementCollector(doc).OfClass(typeof(View)).Cast<View>()
                .FirstOrDefault(x => !x.IsTemplate);
            return v;
        }

        private static XYZ PointForLevel(Level level, JToken token)
        {
            var p = ToXyz(token);
            var hasZ = token is JObject o && o["z"] != null && o["z"].Type != JTokenType.Null;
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
                var placementType = symbol.Family != null ? symbol.Family.FamilyPlacementType : FamilyPlacementType.Invalid;
                if (placementType == FamilyPlacementType.ViewBased || placementType == FamilyPlacementType.CurveBasedDetail)
                {
                    if (item["viewId"] == null && string.IsNullOrWhiteSpace(Str(item, "viewName")))
                        throw new ToolFailure("viewId or viewName is required for view-based and curve-based detail family instances.");
                    var targetView = ResolveView(doc, item);
                    if (targetView == null) throw new ToolFailure("Could not determine the view for the family instance.");
                    var viewEntry = new JObject
                    {
                        ["typeId"] = IdValue(symbol.Id),
                        ["levelId"] = IdValue(level.Id),
                        ["mode"] = mode,
                        ["viewId"] = IdValue(targetView.Id),
                        ["placementType"] = placementType.ToString(),
                    };
                    if (placementType == FamilyPlacementType.CurveBasedDetail)
                    {
                        if (item["start"] == null || item["end"] == null) throw new ToolFailure("A curve-based detail family instance requires start and end (mm).");
                        var cs = ToXyz(item["start"]);
                        var ce = ToXyz(item["end"]);
                        if (cs.IsAlmostEqualTo(ce)) throw new ToolFailure("Curve-based detail family instance start and end coincide.");
                        viewEntry["start"] = item["start"].DeepClone();
                        viewEntry["end"] = item["end"].DeepClone();
                    }
                    else
                    {
                        if (item["point"] == null) throw new ToolFailure("A view-based family instance requires point (mm).");
                        ToXyz(item["point"]);
                        viewEntry["point"] = item["point"].DeepClone();
                        viewEntry["rotation"] = Num(item, "rotation", 0);
                    }
                    if (item["facingFlipped"] != null && item["facingFlipped"].Type != JTokenType.Null) viewEntry["facingFlipped"] = Bool(item, "facingFlipped", false);
                    if (item["handFlipped"] != null && item["handFlipped"].Type != JTokenType.Null) viewEntry["handFlipped"] = Bool(item, "handFlipped", false);
                    if (item["reference"] != null && item["reference"].Type != JTokenType.Null) viewEntry["reference"] = item["reference"].ToString();
                    if (item["parameters"] != null && (item["parameters"].Type == JTokenType.Object || item["parameters"].Type == JTokenType.Array)) viewEntry["parameters"] = item["parameters"].DeepClone();
                    payloadItems.Add(viewEntry);
                    lines.Add((placementType == FamilyPlacementType.CurveBasedDetail ? "Linear detail component " : "View-based instance ") + FamilyName(doc, symbol) + ": " + (symbol.Name ?? "") + " in view «" + targetView.Name + "»");
                    continue;
                }
                var entry = new JObject
                {
                    ["typeId"] = IdValue(symbol.Id),
                    ["levelId"] = IdValue(level.Id),
                    ["mode"] = mode,
                };
                if (item["reference"] != null && item["reference"].Type != JTokenType.Null)
                    entry["reference"] = item["reference"].ToString();
                if (item["parameters"] != null && (item["parameters"].Type == JTokenType.Object || item["parameters"].Type == JTokenType.Array))
                    entry["parameters"] = item["parameters"].DeepClone();
                var hostId = OptLong(item, "hostId");
                if (hostId.HasValue)
                {
                    if (mode == "line")
                        throw new ToolFailure("hostId is supported only for point placement.");
                    var hostElement = doc.GetElement(MakeId(hostId.Value));
                    if (hostElement == null)
                        throw new ToolFailure("Host element with id " + hostId.Value + " was not found.");
                    entry["hostId"] = IdValue(hostElement.Id);
                }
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
                    var hasBasis = item["basisX"] != null || item["basisY"] != null || item["basisZ"] != null;
                    entry["point"] = item["point"].DeepClone();
                    if (hasBasis)
                    {
                        if (hostId.HasValue)
                            throw new ToolFailure("basisX/basisY/basisZ orientation is supported only for unhosted point instances.");
                        if (Math.Abs(rotation) > 1e-9)
                            throw new ToolFailure("Specify either rotation or basisX/basisY/basisZ, not both.");
                        XYZ bx, by, bz;
                        ParseBasisVectors(item, out bx, out by, out bz);
                        entry["basisX"] = PointJson(bx);
                        entry["basisY"] = PointJson(by);
                        entry["basisZ"] = PointJson(bz);
                        lines.Add("Instance " + FamilyName(doc, symbol) + ": " + (symbol.Name ?? "") + " on level " + level.Name + " at " + PointJson(p).ToString(Newtonsoft.Json.Formatting.None)
                            + ", basis X=" + PointJson(bx).ToString(Newtonsoft.Json.Formatting.None) + " Y=" + PointJson(by).ToString(Newtonsoft.Json.Formatting.None) + " Z=" + PointJson(bz).ToString(Newtonsoft.Json.Formatting.None));
                    }
                    else
                    {
                        entry["rotation"] = rotation;
                        lines.Add("Instance " + FamilyName(doc, symbol) + ": " + (symbol.Name ?? "") + " on level " + level.Name + " at " + PointJson(p).ToString(Newtonsoft.Json.Formatting.None) + (Math.Abs(rotation) > 1e-9 ? ", rotation " + rotation.ToString("0.###", CultureInfo.InvariantCulture) + "°" : ""));
                    }
                }
                payloadItems.Add(entry);
            }
            return Plan("Place family instances: " + payloadItems.Count, lines.Take(20), new JObject { ["instances"] = payloadItems });
        }

        private static void ApplyRawParameterValues(Element element, JToken parameters)
        {
            if (element == null || parameters == null) return;
            var entries = new List<JObject>();
            if (parameters is JArray arr)
            {
                foreach (var t in arr) { var o = t as JObject; if (o != null) entries.Add(o); }
            }
            else if (parameters is JObject obj)
            {
                foreach (var prop in obj.Properties())
                    entries.Add(new JObject { ["name"] = prop.Name, ["value"] = prop.Value.DeepClone() });
            }
            foreach (var entry in entries)
            {
                try
                {
                    var name = entry["name"] != null ? entry["name"].ToString() : "";
                    Parameter p = null;
                    var bipName = entry["builtInParameter"] != null ? entry["builtInParameter"].ToString() : "";
                    if (!string.IsNullOrEmpty(bipName))
                    {
                        BuiltInParameter bip;
                        if (Enum.TryParse(bipName, out bip))
                        {
                            try { p = element.get_Parameter(bip); } catch (Exception) { }
                        }
                    }
                    var guidStr = entry["guid"] != null ? entry["guid"].ToString() : "";
                    if (p == null && !string.IsNullOrEmpty(guidStr))
                    {
                        Guid g;
                        if (Guid.TryParse(guidStr, out g))
                        {
                            try { p = element.get_Parameter(g); } catch (Exception) { }
                        }
                    }
                    if (p == null && !string.IsNullOrEmpty(name))
                    {
                        try { p = element.LookupParameter(name); } catch (Exception) { }
                    }
                    if (p == null || p.IsReadOnly) continue;
                    var token = entry["value"];
                    if (token == null) continue;
                    if (p.StorageType == StorageType.Double)
                    {
                        double d;
                        if (token.Type == JTokenType.Float || token.Type == JTokenType.Integer) d = (double)token;
                        else if (!double.TryParse(token.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out d)) continue;
                        p.Set(d);
                    }
                    else if (p.StorageType == StorageType.Integer)
                    {
                        int iv;
                        if (token.Type == JTokenType.Integer) iv = (int)token;
                        else if (!int.TryParse(token.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out iv)) continue;
                        p.Set(iv);
                    }
                    else if (p.StorageType == StorageType.String)
                    {
                        p.Set(token.Type == JTokenType.Null ? "" : token.ToString());
                    }
                }
                catch (Exception)
                {
                }
            }
            try { element.Document.Regenerate(); } catch (Exception) { }
        }

        private static FamilyInstance CreateFamilyInstanceForItem(Document doc, JObject item)
        {
            var symbol = doc.GetElement(MakeId((long)item["typeId"])) as FamilySymbol;
            var level = doc.GetElement(MakeId((long)item["levelId"])) as Level;
            if (symbol == null) throw new ToolFailure("Family type not found.");
            if (level == null) throw new ToolFailure("Level not found.");
            if (!symbol.IsActive)
            {
                symbol.Activate();
                doc.Regenerate();
            }
            var familyPlacementType = symbol.Family != null ? symbol.Family.FamilyPlacementType : FamilyPlacementType.Invalid;
            if (familyPlacementType == FamilyPlacementType.ViewBased || familyPlacementType == FamilyPlacementType.CurveBasedDetail)
            {
                var targetView = doc.GetElement(MakeId((long)item["viewId"])) as View;
                if (targetView == null) throw new ToolFailure("View not found for a view-based family instance.");
                FamilyInstance viewInstance;
                XYZ rotPoint;
                if (familyPlacementType == FamilyPlacementType.CurveBasedDetail)
                {
                    var start = ToXyz(item["start"]);
                    var end = ToXyz(item["end"]);
                    var viewNormal = targetView.ViewDirection;
                    var viewOrigin = targetView.Origin;
                    start = start - viewNormal * (start - viewOrigin).DotProduct(viewNormal);
                    end = end - viewNormal * (end - viewOrigin).DotProduct(viewNormal);
                    if (start.IsAlmostEqualTo(end)) throw new ToolFailure("Curve-based detail family instance start and end coincide in the view plane.");
                    viewInstance = doc.Create.NewFamilyInstance(Line.CreateBound(start, end), symbol, targetView);
                    rotPoint = start;
                }
                else
                {
                    var point = ToXyz(item["point"]);
                    viewInstance = doc.Create.NewFamilyInstance(point, symbol, targetView);
                    rotPoint = point;
                }
                if (viewInstance != null)
                {
                    doc.Regenerate();
                    var wantFacing = item["facingFlipped"] != null && (bool)item["facingFlipped"];
                    var wantHand = item["handFlipped"] != null && (bool)item["handFlipped"];
                    try { if (viewInstance.CanFlipFacing && viewInstance.FacingFlipped != wantFacing) viewInstance.flipFacing(); } catch (Exception) { }
                    try { if (viewInstance.CanFlipHand && viewInstance.HandFlipped != wantHand) viewInstance.flipHand(); } catch (Exception) { }
                    if (familyPlacementType == FamilyPlacementType.ViewBased)
                    {
                        var rotation = item["rotation"] != null ? (double)item["rotation"] : 0;
                        if (Math.Abs(rotation) > 1e-9)
                        {
                            var axis = targetView.RightDirection.CrossProduct(targetView.UpDirection);
                            if (axis.GetLength() < 1e-9) axis = -targetView.ViewDirection;
                            axis = axis.Normalize();
                            ElementTransformUtils.RotateElement(doc, viewInstance.Id, Line.CreateUnbound(rotPoint, axis), rotation * Math.PI / 180.0);
                        }
                    }
                    if (item["parameters"] != null)
                        ApplyRawParameterValues(viewInstance, item["parameters"]);
                }
                return viewInstance;
            }
            FamilyInstance instance;
            if ((string)item["mode"] == "line")
            {
                var curve = Line.CreateBound(PointForLevel(level, item["start"]), PointForLevel(level, item["end"]));
                instance = doc.Create.NewFamilyInstance(curve, symbol, level, Autodesk.Revit.DB.Structure.StructuralType.NonStructural);
            }
            else
            {
                var point = PointForLevel(level, item["point"]);
                XYZ bx = null, by = null, bz = null;
                var hasBasis = item["basisX"] != null && item["basisY"] != null && item["basisZ"] != null;
                if (hasBasis)
                    ParseBasisVectors(item, out bx, out by, out bz);
                if (item["hostId"] != null && item["hostId"].Type != JTokenType.Null)
                {
                    var host = doc.GetElement(MakeId((long)item["hostId"]));
                    if (host == null) throw new ToolFailure("Host element not found.");
                    instance = doc.Create.NewFamilyInstance(point, symbol, host, level, Autodesk.Revit.DB.Structure.StructuralType.NonStructural);
                    var hostRotation = item["rotation"] != null ? (double)item["rotation"] : 0;
                    if (instance != null && Math.Abs(hostRotation) > 1e-9)
                        ElementTransformUtils.RotateElement(doc, instance.Id, Line.CreateUnbound(point, XYZ.BasisZ), hostRotation * Math.PI / 180.0);
                }
                else if (symbol.Family != null && symbol.Family.FamilyPlacementType == FamilyPlacementType.WorkPlaneBased)
                {
                    if (!hasBasis)
                    {
                        var wpRotation = item["rotation"] != null ? (double)item["rotation"] : 0;
                        var wpRad = wpRotation * Math.PI / 180.0;
                        bx = new XYZ(Math.Cos(wpRad), Math.Sin(wpRad), 0);
                        by = new XYZ(-Math.Sin(wpRad), Math.Cos(wpRad), 0);
                        bz = XYZ.BasisZ;
                    }
                    var refView = ReferencePlaneView(doc);
                    if (refView == null)
                        throw new ToolFailure("No view is available to host an oriented reference plane for WorkPlaneBased family placement.");
                    var refPlane = doc.Create.NewReferencePlane2(point, point + bx * 2.0, point + by * 2.0, refView);
                    if (refPlane == null)
                        throw new ToolFailure("Revit did not create a reference plane for WorkPlaneBased family placement.");
                    instance = doc.Create.NewFamilyInstance(refPlane.GetReference(), point, bx, symbol);
                }
                else
                {
                    var placedPoint = new XYZ(point.X, point.Y, point.Z - level.Elevation);
                    instance = doc.Create.NewFamilyInstance(placedPoint, symbol, level, Autodesk.Revit.DB.Structure.StructuralType.NonStructural);
                    if (instance != null)
                    {
                        if (hasBasis)
                        {
                            var axisAngle = RotationAxisAngle(BasisMatrix(bx, by, bz));
                            if (axisAngle != null)
                            {
                                var axis = new XYZ(axisAngle[0], axisAngle[1], axisAngle[2]);
                                ElementTransformUtils.RotateElement(doc, instance.Id, Line.CreateUnbound(point, axis), axisAngle[3]);
                            }
                        }
                        else
                        {
                            var rotation = item["rotation"] != null ? (double)item["rotation"] : 0;
                            if (Math.Abs(rotation) > 1e-9)
                                ElementTransformUtils.RotateElement(doc, instance.Id, Line.CreateUnbound(point, XYZ.BasisZ), rotation * Math.PI / 180.0);
                        }
                    }
                }
            }
            if (item["parameters"] != null && instance != null)
                ApplyRawParameterValues(instance, item["parameters"]);
            return instance;
        }

        private JObject ApplyCreateFamilyInstances(UIApplication app, JObject payload)
        {
            var doc = RequireDoc(app);
            var items = (payload["instances"] as JArray) ?? new JArray();
            var ids = new List<long>();
            var problems = new JArray();
            var createdRefs = new JArray();
            var warnings = new List<string>();
            var chunkOk = true;
            try
            {
                InTransaction(doc, "RevitIntelligentChat: place family instances", () =>
                {
                    var tempIds = new List<long>();
                    var tempRefs = new JArray();
                    foreach (JObject item in items)
                    {
                        var instance = CreateFamilyInstanceForItem(doc, item);
                        if (instance == null) throw new ToolFailure("Revit did not create the instance.");
                        tempIds.Add(IdValue(instance.Id));
                        if (item["reference"] != null && item["reference"].Type != JTokenType.Null)
                            tempRefs.Add(new JObject { ["reference"] = item["reference"].ToString(), ["id"] = IdValue(instance.Id) });
                    }
                    ids.AddRange(tempIds);
                    createdRefs = tempRefs;
                    return 0;
                }, out warnings);
            }
            catch (Exception)
            {
                chunkOk = false;
                ids.Clear();
                createdRefs = new JArray();
                warnings = new List<string>();
            }
            if (!chunkOk)
            {
                foreach (JObject item in items)
                {
                    var reference = item["reference"] != null ? (string)item["reference"] : null;
                    try
                    {
                        long createdId = 0;
                        List<string> itemWarnings;
                        InTransaction(doc, "RevitIntelligentChat: place family instance", () =>
                        {
                            var instance = CreateFamilyInstanceForItem(doc, item);
                            if (instance == null) throw new ToolFailure("Revit did not create the instance.");
                            createdId = IdValue(instance.Id);
                            return 0;
                        }, out itemWarnings);
                        ids.Add(createdId);
                        if (reference != null) createdRefs.Add(new JObject { ["reference"] = reference, ["id"] = createdId });
                        foreach (var w in itemWarnings) if (!warnings.Contains(w)) warnings.Add(w);
                    }
                    catch (Exception ex)
                    {
                        problems.Add(new JObject { ["reason"] = ex.Message, ["reference"] = reference });
                    }
                }
            }
            var result = new JObject { ["applied"] = ids.Count > 0, ["created"] = ToJArray(ids) };
            if (createdRefs.Count > 0) result["createdRefs"] = createdRefs;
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
                foreach (var key in new[] { "materialClass", "keywords", "url", "appearanceAssetName", "appearanceAssetDuplicateName" })
                {
                    var value = Str(item, key);
                    if (!string.IsNullOrWhiteSpace(value)) entry[key] = value;
                }
                if (item["useRenderAppearanceForShading"] != null && item["useRenderAppearanceForShading"].Type != JTokenType.Null)
                    entry["useRenderAppearanceForShading"] = (bool)item["useRenderAppearanceForShading"];
                var assetId = OptLong(item, "appearanceAssetId");
                if (assetId.HasValue)
                {
                    var asset = doc.GetElement(MakeId(assetId.Value)) as AppearanceAssetElement;
                    if (asset == null) throw new ToolFailure("AppearanceAssetElement with id " + assetId.Value + " not found.");
                    entry["appearanceAssetId"] = assetId.Value;
                }
                var assetName = Str(item, "appearanceAssetName");
                if (!string.IsNullOrWhiteSpace(assetName))
                {
                    var asset = AppearanceAssetElement.GetAppearanceAssetElementByName(doc, assetName)
                        ?? new FilteredElementCollector(doc).OfClass(typeof(AppearanceAssetElement)).Cast<AppearanceAssetElement>().FirstOrDefault(a => string.Equals(a.Name ?? "", assetName, StringComparison.OrdinalIgnoreCase));
                    if (asset == null) throw new ToolFailure("AppearanceAssetElement \"" + assetName + "\" not found.");
                    entry["appearanceAssetId"] = IdValue(asset.Id);
                }
                var duplicateAppearanceFrom = Str(item, "duplicateAppearanceFrom");
                if (!string.IsNullOrWhiteSpace(duplicateAppearanceFrom))
                {
                    var sourceMaterial = new FilteredElementCollector(doc).OfClass(typeof(Material)).Cast<Material>().FirstOrDefault(m => string.Equals(m.Name ?? "", duplicateAppearanceFrom, StringComparison.OrdinalIgnoreCase));
                    if (sourceMaterial != null)
                    {
                        if (sourceMaterial.AppearanceAssetId == null || sourceMaterial.AppearanceAssetId == ElementId.InvalidElementId)
                            throw new ToolFailure("Source material \"" + duplicateAppearanceFrom + "\" has no appearance asset to duplicate.");
                        entry["duplicateAppearanceSourceAssetId"] = IdValue(sourceMaterial.AppearanceAssetId);
                    }
                    else
                    {
                        var sourceAsset = AppearanceAssetElement.GetAppearanceAssetElementByName(doc, duplicateAppearanceFrom)
                            ?? new FilteredElementCollector(doc).OfClass(typeof(AppearanceAssetElement)).Cast<AppearanceAssetElement>().FirstOrDefault(a => string.Equals(a.Name ?? "", duplicateAppearanceFrom, StringComparison.OrdinalIgnoreCase));
                        if (sourceAsset == null) throw new ToolFailure("Appearance asset or material \"" + duplicateAppearanceFrom + "\" not found for duplicateAppearanceFrom.");
                        entry["duplicateAppearanceSourceAssetId"] = IdValue(sourceAsset.Id);
                    }
                }
                foreach (var pair in new[]
                {
                    Tuple.Create("surfaceForegroundPatternName", "surfaceForegroundPatternId"),
                    Tuple.Create("surfaceBackgroundPatternName", "surfaceBackgroundPatternId"),
                    Tuple.Create("cutForegroundPatternName", "cutForegroundPatternId"),
                    Tuple.Create("cutBackgroundPatternName", "cutBackgroundPatternId"),
                })
                {
                    var patternName = Str(item, pair.Item1);
                    if (string.IsNullOrWhiteSpace(patternName)) continue;
                    var pid = ResolveFillPattern(doc, patternName);
                    if (pid == null) throw new ToolFailure("Fill pattern not found: " + patternName + ". Create it with manage_patterns first.");
                    entry[pair.Item2] = IdValue(pid);
                }
                foreach (var key in new[] { "surfaceForegroundColor", "surfaceBackgroundColor", "cutForegroundColor", "cutBackgroundColor" })
                {
                    var c = ParseColorToken(item, key);
                    if (c != null) entry[key] = new JArray(c.Red, c.Green, c.Blue);
                }
                payloadItems.Add(entry);
                lines.Add("Material \"" + name + "\"" + (string.IsNullOrWhiteSpace(Str(item, "duplicateFrom")) ? "" : " (copy of \"" + Str(item, "duplicateFrom") + "\")") + (string.IsNullOrWhiteSpace(Str(item, "materialClass")) ? "" : ", class " + Str(item, "materialClass")) + (entry["duplicateAppearanceSourceAssetId"] != null || entry["appearanceAssetId"] != null ? ", render appearance" : ""));
            }
            return Plan("Create materials: " + payloadItems.Count, lines, new JObject { ["materials"] = payloadItems });
        }

        private static Color ColorFromJson(JToken token)
        {
            var arr = token as JArray;
            if (arr == null || arr.Count < 3) return null;
            return new Color((byte)(int)arr[0], (byte)(int)arr[1], (byte)(int)arr[2]);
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
                        var existing = new FilteredElementCollector(doc).OfClass(typeof(Material)).Cast<Material>()
                            .FirstOrDefault(m => string.Equals(m.Name, name, StringComparison.Ordinal));
                        if (existing != null && string.IsNullOrWhiteSpace(duplicateFrom))
                        {
                            material = existing;
                        }
                        else if (!string.IsNullOrWhiteSpace(duplicateFrom))
                        {
                            var source = new FilteredElementCollector(doc).OfClass(typeof(Material)).Cast<Material>()
                                .FirstOrDefault(m => string.Equals(m.Name, duplicateFrom, StringComparison.OrdinalIgnoreCase));
                            if (source == null)
                            {
                                problems.Add(new JObject { ["name"] = name, ["reason"] = "source material \"" + duplicateFrom + "\" not found" });
                                continue;
                            }
                            material = existing ?? source.Duplicate(name) as Material;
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
                        if (item["useRenderAppearanceForShading"] != null)
                        {
                            try { material.UseRenderAppearanceForShading = (bool)item["useRenderAppearanceForShading"]; }
                            catch (Exception ex) { problems.Add(new JObject { ["name"] = name, ["field"] = "useRenderAppearanceForShading", ["reason"] = ex.Message }); }
                        }
                        else if (item["colorR"] != null || item["colorG"] != null || item["colorB"] != null || item["transparency"] != null || item["shininess"] != null || item["smoothness"] != null)
                        {
                            try { material.UseRenderAppearanceForShading = false; } catch (Exception) { }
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
                                if (dp != null && !dp.IsReadOnly) dp.Set(description);
                                else problems.Add(new JObject { ["name"] = name, ["field"] = "description", ["reason"] = "The material description parameter is not available or read-only." });
                            }
                            catch (Exception ex) { problems.Add(new JObject { ["name"] = name, ["field"] = "description", ["reason"] = ex.Message }); }
                        }
                        var materialClass = (string)item["materialClass"];
                        if (!string.IsNullOrWhiteSpace(materialClass))
                        {
                            try { material.MaterialClass = materialClass; }
                            catch (Exception ex) { problems.Add(new JObject { ["name"] = name, ["field"] = "materialClass", ["reason"] = ex.Message }); }
                        }
                        var url = (string)item["url"];
                        if (!string.IsNullOrWhiteSpace(url))
                        {
                            try
                            {
                                var up = material.get_Parameter(BuiltInParameter.ALL_MODEL_URL);
                                if (up != null && !up.IsReadOnly) up.Set(url);
                                else problems.Add(new JObject { ["name"] = name, ["field"] = "url", ["reason"] = "The material URL parameter is not available or read-only." });
                            }
                            catch (Exception ex) { problems.Add(new JObject { ["name"] = name, ["field"] = "url", ["reason"] = ex.Message }); }
                        }
                        var keywords = (string)item["keywords"];
                        if (!string.IsNullOrWhiteSpace(keywords))
                        {
                            try
                            {
                                Parameter kp = null;
                                try { kp = material.get_Parameter(BuiltInParameter.PROPERTY_SET_KEYWORDS); } catch (Exception) { }
                                if (kp == null)
                                {
                                    foreach (Parameter p in material.Parameters)
                                    {
                                        if (p != null && p.Definition != null && string.Equals(p.Definition.Name, "Keywords", StringComparison.OrdinalIgnoreCase)) { kp = p; break; }
                                    }
                                }
                                if (kp != null && !kp.IsReadOnly) kp.Set(keywords);
                                else problems.Add(new JObject { ["name"] = name, ["field"] = "keywords", ["reason"] = "No writable Keywords parameter was found on the material." });
                            }
                            catch (Exception ex) { problems.Add(new JObject { ["name"] = name, ["field"] = "keywords", ["reason"] = ex.Message }); }
                        }
                        try
                        {
                            if (item["surfaceForegroundPatternId"] != null) material.SurfaceForegroundPatternId = MakeId((long)item["surfaceForegroundPatternId"]);
                            if (item["surfaceBackgroundPatternId"] != null) material.SurfaceBackgroundPatternId = MakeId((long)item["surfaceBackgroundPatternId"]);
                            if (item["cutForegroundPatternId"] != null) material.CutForegroundPatternId = MakeId((long)item["cutForegroundPatternId"]);
                            if (item["cutBackgroundPatternId"] != null) material.CutBackgroundPatternId = MakeId((long)item["cutBackgroundPatternId"]);
                            var c1 = ColorFromJson(item["surfaceForegroundColor"]); if (c1 != null) material.SurfaceForegroundPatternColor = c1;
                            var c2 = ColorFromJson(item["surfaceBackgroundColor"]); if (c2 != null) material.SurfaceBackgroundPatternColor = c2;
                            var c3 = ColorFromJson(item["cutForegroundColor"]); if (c3 != null) material.CutForegroundPatternColor = c3;
                            var c4 = ColorFromJson(item["cutBackgroundColor"]); if (c4 != null) material.CutBackgroundPatternColor = c4;
                        }
                        catch (Exception ex) { problems.Add(new JObject { ["name"] = name, ["field"] = "patterns", ["reason"] = ex.Message }); }
                        try
                        {
                            if (item["duplicateAppearanceSourceAssetId"] != null)
                            {
                                var sourceAsset = doc.GetElement(MakeId((long)item["duplicateAppearanceSourceAssetId"])) as AppearanceAssetElement;
                                if (sourceAsset == null) throw new ToolFailure("Source appearance asset not found.");
                                var dupName = (string)item["appearanceAssetDuplicateName"];
                                if (string.IsNullOrWhiteSpace(dupName)) dupName = name + " Appearance";
                                var dup = sourceAsset.Duplicate(dupName);
                                if (dup == null) throw new ToolFailure("Revit could not duplicate the appearance asset.");
                                material.AppearanceAssetId = dup.Id;
                            }
                            else if (item["appearanceAssetId"] != null)
                            {
                                var asset = doc.GetElement(MakeId((long)item["appearanceAssetId"])) as AppearanceAssetElement;
                                if (asset == null) throw new ToolFailure("Appearance asset not found.");
                                material.AppearanceAssetId = asset.Id;
                            }
                        }
                        catch (Exception ex) { problems.Add(new JObject { ["name"] = name, ["field"] = "appearanceAsset", ["reason"] = ex.Message }); }
                        var outObj = new JObject
                        {
                            ["id"] = IdValue(material.Id),
                            ["name"] = material.Name ?? "",
                            ["updated"] = existing != null,
                            ["color"] = HexColor(material.Color.Red, material.Color.Green, material.Color.Blue),
                            ["transparency"] = material.Transparency,
                            ["materialClass"] = material.MaterialClass ?? "",
                            ["appearanceAssetId"] = material.AppearanceAssetId != null ? IdValue(material.AppearanceAssetId) : -1,
                        };
                        if (material.AppearanceAssetId != null && material.AppearanceAssetId != ElementId.InvalidElementId)
                        {
                            var appliedAsset = doc.GetElement(material.AppearanceAssetId) as AppearanceAssetElement;
                            outObj["appearanceAssetName"] = appliedAsset != null ? appliedAsset.Name ?? "" : "";
                        }
                        created.Add(outObj);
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
            if (string.IsNullOrWhiteSpace(name)) name = Str(args, "name");
            if (string.IsNullOrWhiteSpace(name))
                throw new ToolFailure("Specify materialName (name) or materialId.");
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

        private GroupType FindGroupType(Document doc, long? typeId, string typeName)
        {
            GroupType gt = null;
            if (typeId.HasValue) gt = doc.GetElement(MakeId(typeId.Value)) as GroupType;
            if (gt == null && !string.IsNullOrWhiteSpace(typeName))
                gt = new FilteredElementCollector(doc).OfClass(typeof(GroupType)).Cast<GroupType>()
                    .FirstOrDefault(t => string.Equals(t.Name, typeName.Trim(), StringComparison.OrdinalIgnoreCase));
            return gt;
        }

        private RevitWritePlan PrepareManageGroups(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var action = (RequiredStr(args, "action") ?? "").ToLowerInvariant();
            var groupTypeId = OptLong(args, "groupTypeId");
            var groupTypeName = Str(args, "groupTypeName");
            if (action == "create" || action == "definetype")
            {
                var ids = RequiredIds(args);
                var elements = ResolveElements(doc, ids, true);
                if (elements.Count < 1) throw new ToolFailure("At least one element is required for a group.");
                var name = Str(args, "name");
                var lines = new List<string> { (action == "create" ? "Create group" : "Define unplaced group type") + (string.IsNullOrWhiteSpace(name) ? "" : " \"" + name + "\"") + ": " + elements.Count + " elements" };
                lines.AddRange(DescribeElements(doc, elements, 5));
                if (action == "definetype") lines.Add("The group is created and immediately ungrouped; members stay separate and the GroupType definition is kept unplaced.");
                return Plan((action == "create" ? "Create group from " : "Define GroupType from ") + elements.Count + " elements", lines, new JObject
                {
                    ["action"] = action == "definetype" ? "defineType" : "create",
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
                    "The group elements will become individual model elements; the GroupType definition stays in the document.",
                }, new JObject { ["action"] = "ungroup", ["groupId"] = IdValue(group.Id) });
            }
            if (action == "place")
            {
                var gt = FindGroupType(doc, groupTypeId, groupTypeName);
                if (gt == null) throw new ToolFailure("GroupType not found: specify groupTypeId or groupTypeName.");
                var pointToken = args["point"];
                var point = pointToken != null && pointToken.Type != JTokenType.Null ? ToXyz(pointToken) : XYZ.Zero;
                return Plan("Place group instance of \"" + (gt.Name ?? "") + "\"", new[]
                {
                    "GroupType: " + gt.Name + " #" + IdValue(gt.Id) + "; placed groups now: " + gt.Groups.Size,
                    "Placement point (mm): " + Round(point.X * 304.8, 2) + ", " + Round(point.Y * 304.8, 2) + ", " + Round(point.Z * 304.8, 2),
                }, new JObject { ["action"] = "place", ["groupTypeId"] = IdValue(gt.Id), ["point"] = new JArray(Round(point.X * 304.8, 4), Round(point.Y * 304.8, 4), Round(point.Z * 304.8, 4)) });
            }
            if (action == "duplicatetype")
            {
                var gt = FindGroupType(doc, groupTypeId, groupTypeName);
                if (gt == null) throw new ToolFailure("GroupType not found: specify groupTypeId or groupTypeName.");
                var newName = RequiredStr(args, "newName").Trim();
                if (newName.Length == 0) throw new ToolFailure("newName is required for duplicateType.");
                return Plan("Duplicate GroupType \"" + (gt.Name ?? "") + "\" as \"" + newName + "\"", new[] { "Source: " + gt.Name + " #" + IdValue(gt.Id) + "; new name: " + newName },
                    new JObject { ["action"] = "duplicateType", ["groupTypeId"] = IdValue(gt.Id), ["newName"] = newName });
            }
            if (action == "renametype")
            {
                var gt = FindGroupType(doc, groupTypeId, groupTypeName);
                if (gt == null) throw new ToolFailure("GroupType not found: specify groupTypeId or groupTypeName.");
                var name = RequiredStr(args, "name").Trim();
                if (name.Length == 0) throw new ToolFailure("name is required for renameType.");
                return Plan("Rename GroupType \"" + (gt.Name ?? "") + "\" to \"" + name + "\"", new[] { "GroupType #" + IdValue(gt.Id) + ": " + gt.Name + " -> " + name },
                    new JObject { ["action"] = "renameType", ["groupTypeId"] = IdValue(gt.Id), ["name"] = name });
            }
            if (action == "deletetype")
            {
                var gt = FindGroupType(doc, groupTypeId, groupTypeName);
                if (gt == null) throw new ToolFailure("GroupType not found: specify groupTypeId or groupTypeName.");
                if (gt.Groups.Size > 0)
                    throw new ToolFailure("GroupType \"" + (gt.Name ?? "") + "\" cannot be deleted: " + gt.Groups.Size + " placed group instance(s) reference it. Ungroup them first.");
                return Plan("Delete unused GroupType \"" + (gt.Name ?? "") + "\"", new[] { "GroupType #" + IdValue(gt.Id) + " has no placed instances; its definition will be deleted." },
                    new JObject { ["action"] = "deleteType", ["groupTypeId"] = IdValue(gt.Id) });
            }
            throw new ToolFailure("action must be create, defineType, place, duplicateType, renameType, deleteType or ungroup.");
        }

        private JObject ApplyManageGroups(UIApplication app, JObject payload)
        {
            var doc = RequireDoc(app);
            var action = (string)payload["action"];
            List<string> warnings;
            var result = new JObject { ["applied"] = true, ["action"] = action };
            InTransaction(doc, "RevitIntelligentChat: groups", () =>
            {
                if (action == "create" || action == "defineType")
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
                        var typeId = group.GroupType != null ? group.GroupType.Id : ElementId.InvalidElementId;
                        result["groupId"] = IdValue(group.Id);
                        if (typeId != ElementId.InvalidElementId) result["groupTypeId"] = IdValue(typeId);
                        if (action == "defineType")
                        {
                            var members = group.UngroupMembers();
                            if (members != null) result["memberIds"] = ToJArray(members.Select(IdValue));
                            result["defined"] = true;
                            result["groupTypeName"] = payload["name"] != null ? (string)payload["name"] : "";
                        }
                    }
                    else
                        throw new ToolFailure("Revit did not create a group from the specified elements.");
                }
                else if (action == "ungroup")
                {
                    var group = doc.GetElement(MakeId((long)payload["groupId"])) as Group;
                    if (group == null)
                        throw new ToolFailure("Group not found.");
                    var members = group.UngroupMembers();
                    if (members != null)
                        result["memberIds"] = ToJArray(members.Select(IdValue));
                }
                else if (action == "place")
                {
                    var gt = doc.GetElement(MakeId((long)payload["groupTypeId"])) as GroupType;
                    if (gt == null) throw new ToolFailure("GroupType not found.");
                    var point = ToXyz(payload["point"]);
                    var group = doc.Create.PlaceGroup(point, gt);
                    if (group == null) throw new ToolFailure("Revit did not place the group instance.");
                    result["groupId"] = IdValue(group.Id);
                    result["groupTypeId"] = IdValue(gt.Id);
                    result["memberCount"] = group.GetMemberIds().Count;
                }
                else if (action == "duplicateType")
                {
                    var gt = doc.GetElement(MakeId((long)payload["groupTypeId"])) as GroupType;
                    if (gt == null) throw new ToolFailure("GroupType not found.");
                    var dup = gt.Duplicate((string)payload["newName"]) as GroupType;
                    if (dup == null) throw new ToolFailure("Revit did not duplicate the GroupType.");
                    result["groupTypeId"] = IdValue(dup.Id);
                    result["groupTypeName"] = dup.Name ?? "";
                }
                else if (action == "renameType")
                {
                    var gt = doc.GetElement(MakeId((long)payload["groupTypeId"])) as GroupType;
                    if (gt == null) throw new ToolFailure("GroupType not found.");
                    gt.Name = (string)payload["name"];
                    result["groupTypeId"] = IdValue(gt.Id);
                    result["groupTypeName"] = gt.Name ?? "";
                }
                else if (action == "deleteType")
                {
                    var gt = doc.GetElement(MakeId((long)payload["groupTypeId"])) as GroupType;
                    if (gt == null) throw new ToolFailure("GroupType not found.");
                    if (gt.Groups.Size > 0) throw new ToolFailure("GroupType has placed instances.");
                    var gtid = gt.Id;
                    doc.Delete(gtid);
                    result["groupTypeId"] = IdValue(gtid);
                    result["deleted"] = true;
                }
                else throw new ToolFailure("Unknown action.");
                return 0;
            }, out warnings);
            AddWarnings(result, warnings);
            return result;
        }

        private RevitWritePlan PrepareManageAssemblies(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var action = (RequiredStr(args, "action") ?? "").ToLowerInvariant();
            if (action == "create")
            {
                var idLongs = RequiredIds(args);
                var ids = idLongs.Select(MakeId).ToList();
                var elements = ResolveElements(doc, idLongs, true);
                if (elements.Count < 1) throw new ToolFailure("At least one element is required for an assembly.");
                var catText = Str(args, "namingCategory");
                ElementId catId = null;
                if (!string.IsNullOrWhiteSpace(catText))
                    catId = new ElementId(ResolveCategory(doc, catText.Trim()));
                else if (elements[0].Category != null)
                    catId = elements[0].Category.Id;
                if (catId == null || catId == ElementId.InvalidElementId)
                    throw new ToolFailure("Cannot determine the naming category: specify namingCategory (BuiltInCategory or category name).");
                if (!AssemblyInstance.IsValidNamingCategory(doc, catId, ids))
                    throw new ToolFailure("Naming category #" + IdValue(catId) + " is not valid for these elements (it must match a member category).");
                if (!AssemblyInstance.AreElementsValidForAssembly(doc, ids, catId))
                    throw new ToolFailure("The specified elements cannot be assembled (they must be valid, in the same model and not already in an assembly).");
                var name = Str(args, "name");
                var lines = new List<string> { "Create assembly" + (string.IsNullOrWhiteSpace(name) ? "" : " \"" + name + "\"") + ": " + elements.Count + " elements", "Naming category: " + doc.GetElement(catId)?.Name };
                lines.AddRange(DescribeElements(doc, elements, 5));
                return Plan("Create assembly from " + elements.Count + " elements", lines, new JObject
                {
                    ["action"] = "create",
                    ["elementIds"] = ToJArray(elements.Select(e => IdValue(e.Id))),
                    ["namingCategoryId"] = IdValue(catId),
                    ["name"] = name ?? "",
                });
            }
            var assemblyId = OptLong(args, "assemblyId");
            if (!assemblyId.HasValue) throw new ToolFailure("assemblyId is required for " + action + ".");
            var ai = doc.GetElement(MakeId(assemblyId.Value)) as AssemblyInstance;
            if (ai == null) throw new ToolFailure("AssemblyInstance " + assemblyId.Value + " was not found.");
            if (action == "addelements")
            {
                var idLongs2 = RequiredIds(args);
                var elements = ResolveElements(doc, idLongs2, true);
                if (elements.Count < 1) throw new ToolFailure("elementIds is required for addElements.");
                return Plan("Add " + elements.Count + " element(s) to assembly #" + assemblyId.Value, DescribeElements(doc, elements, 5).ToList(),
                    new JObject { ["action"] = "addElements", ["assemblyId"] = assemblyId.Value, ["elementIds"] = ToJArray(elements.Select(e => IdValue(e.Id))) });
            }
            if (action == "removeelements")
            {
                var idsLong = Ids(args, "removeElementIds").Concat(Ids(args, "elementIds")).Distinct().ToList();
                if (idsLong.Count == 0) throw new ToolFailure("removeElementIds is required for removeElements.");
                var ids = idsLong.Select(MakeId).ToList();
                if (!AssemblyInstance.CanRemoveElementsFromAssembly(ai, ids))
                    throw new ToolFailure("The specified elements cannot be removed from assembly #" + assemblyId.Value + ".");
                return Plan("Remove " + idsLong.Count + " element(s) from assembly #" + assemblyId.Value, idsLong.Select(id => "Remove #" + id).ToList(),
                    new JObject { ["action"] = "removeElements", ["assemblyId"] = assemblyId.Value, ["elementIds"] = ToJArray(idsLong) });
            }
            if (action == "setmembers")
            {
                var idLongs3 = RequiredIds(args);
                var elements = ResolveElements(doc, idLongs3, true);
                if (elements.Count < 1) throw new ToolFailure("elementIds is required for setMembers.");
                return Plan("Set members of assembly #" + assemblyId.Value + " to " + elements.Count + " element(s)", DescribeElements(doc, elements, 5).ToList(),
                    new JObject { ["action"] = "setMembers", ["assemblyId"] = assemblyId.Value, ["elementIds"] = ToJArray(elements.Select(e => IdValue(e.Id))) });
            }
            if (action == "rename")
            {
                var name = RequiredStr(args, "name").Trim();
                if (name.Length == 0) throw new ToolFailure("name is required for rename.");
                return Plan("Rename assembly #" + assemblyId.Value + " to \"" + name + "\"", new[] { "Current name: " + (ai.AssemblyTypeName ?? "") },
                    new JObject { ["action"] = "rename", ["assemblyId"] = assemblyId.Value, ["name"] = name });
            }
            if (action == "disassemble")
            {
                return Plan("Disassemble assembly #" + assemblyId.Value, new[] { "Assembly members (" + ai.GetMemberIds().Count + ") will become individual elements." },
                    new JObject { ["action"] = "disassemble", ["assemblyId"] = assemblyId.Value });
            }
            throw new ToolFailure("action must be create, addElements, removeElements, setMembers, rename or disassemble.");
        }

        private JObject ApplyManageAssemblies(UIApplication app, JObject payload)
        {
            var doc = RequireDoc(app);
            var action = (string)payload["action"];
            var result = new JObject { ["applied"] = true, ["action"] = action };
            if (action == "create")
            {
                List<string> createWarnings;
                var newId = ElementId.InvalidElementId;
                InTransaction(doc, "RevitIntelligentChat: create assembly", () =>
                {
                    var ids = Ids(payload, "elementIds").Select(MakeId).ToList();
                    var catId = MakeId((long)payload["namingCategoryId"]);
                    var ai = AssemblyInstance.Create(doc, ids, catId);
                    if (ai == null) throw new ToolFailure("Revit did not create the assembly instance.");
                    newId = ai.Id;
                    return 0;
                }, out createWarnings);
                AddWarnings(result, createWarnings);
                if (newId == ElementId.InvalidElementId) throw new ToolFailure("Revit did not return the new assembly instance id.");
                result["assemblyId"] = IdValue(newId);
                var name = payload["name"] != null ? (string)payload["name"] : "";
                if (!string.IsNullOrWhiteSpace(name))
                {
                    List<string> renameWarnings;
                    InTransaction(doc, "RevitIntelligentChat: name assembly", () =>
                    {
                        var ai = doc.GetElement(newId) as AssemblyInstance;
                        if (ai == null) throw new ToolFailure("Created assembly instance was not found after commit.");
                        var at = doc.GetElement(ai.GetTypeId()) as AssemblyType;
                        if (at == null) throw new ToolFailure("Created assembly has no AssemblyType.");
                        at.Name = name;
                        return 0;
                    }, out renameWarnings);
                    foreach (var w in renameWarnings) if (!createWarnings.Contains(w)) createWarnings.Add(w);
                    AddWarnings(result, createWarnings);
                }
                var created = doc.GetElement(newId) as AssemblyInstance;
                if (created == null) throw new ToolFailure("Created assembly instance was not found.");
                result["typeId"] = IdValue(created.GetTypeId());
                result["typeName"] = created.AssemblyTypeName ?? "";
                result["memberCount"] = created.GetMemberIds().Count;
                return result;
            }
            List<string> warnings;
            InTransaction(doc, "RevitIntelligentChat: assemblies", () =>
            {
                var ai = doc.GetElement(MakeId((long)payload["assemblyId"])) as AssemblyInstance;
                if (ai == null) throw new ToolFailure("AssemblyInstance not found.");
                if (action == "addElements")
                {
                    var ids = Ids(payload, "elementIds").Select(MakeId).ToList();
                    ai.AddMemberIds(ids);
                    result["assemblyId"] = IdValue(ai.Id);
                    result["memberCount"] = ai.GetMemberIds().Count;
                }
                else if (action == "removeElements")
                {
                    var ids = Ids(payload, "elementIds").Select(MakeId).ToList();
                    if (!AssemblyInstance.CanRemoveElementsFromAssembly(ai, ids))
                        throw new ToolFailure("The specified elements cannot be removed from the assembly.");
                    ai.RemoveMemberIds(ids);
                    result["assemblyId"] = IdValue(ai.Id);
                    result["memberCount"] = ai.GetMemberIds().Count;
                }
                else if (action == "setMembers")
                {
                    var ids = Ids(payload, "elementIds").Select(MakeId).ToList();
                    var id = ai.Id;
                    try { ai.SetMemberIds(ids); }
                    catch (Exception ex) { throw new ToolFailure("Revit rejected setMembers: " + ex.Message); }
                    var after = (doc.GetElement(id) as AssemblyInstance);
                    result["assemblyId"] = IdValue(id);
                    result["memberCount"] = after != null ? after.GetMemberIds().Count : ids.Count;
                }
                else if (action == "rename")
                {
                    var at = doc.GetElement(ai.GetTypeId()) as AssemblyType;
                    if (at == null) throw new ToolFailure("AssemblyType not found.");
                    at.Name = (string)payload["name"];
                    result["assemblyId"] = IdValue(ai.Id);
                    result["typeId"] = IdValue(at.Id);
                    result["typeName"] = at.Name ?? "";
                }
                else if (action == "disassemble")
                {
                    var id = ai.Id;
                    var released = ai.Disassemble();
                    result["assemblyId"] = IdValue(id);
                    result["disassembled"] = true;
                    if (released != null) result["memberIds"] = ToJArray(released.Select(IdValue));
                }
                else throw new ToolFailure("Unknown action.");
                return 0;
            }, out warnings);
            AddWarnings(result, warnings);
            return result;
        }

        private RevitWritePlan PrepareRecreateGroupTypeDefinitions(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var defs = Objects(args, "definitions").ToList();
            if (defs.Count == 0) throw new ToolFailure("definitions array is empty.");
            var payloadDefs = new JArray();
            var lines = new List<string>();
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var d in defs)
            {
                var name = (RequiredStr(d, "name") ?? "").Trim();
                if (name.Length == 0) throw new ToolFailure("Each definition requires a non-empty name.");
                if (!names.Add(name)) throw new ToolFailure("Duplicate definition name: " + name + ".");
                var items = Objects(d, "items").ToList();
                if (items.Count == 0) throw new ToolFailure("Definition \"" + name + "\" has no items.");
                var replace = Bool(d, "replaceExisting", false);
                var existing = new FilteredElementCollector(doc).OfClass(typeof(GroupType)).Cast<GroupType>()
                    .FirstOrDefault(t => string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase));
                if (existing != null)
                {
                    if (existing.Groups.Size > 0)
                        throw new ToolFailure("GroupType \"" + name + "\" has " + existing.Groups.Size + " placed instance(s) and cannot be recreated.");
                    if (!replace)
                        throw new ToolFailure("GroupType \"" + name + "\" already exists; set replaceExisting=true to replace it.");
                }
                var copy = (JObject)d.DeepClone();
                copy["name"] = name;
                copy["replaceExisting"] = replace;
                payloadDefs.Add(copy);
                if (lines.Count < 25)
                    lines.Add((existing != null ? "Replace " : "Create ") + "GroupType \"" + name + "\": " + items.Count + " temporary member(s)");
            }
            return Plan("Recreate GroupType definitions: " + payloadDefs.Count, lines, new JObject { ["definitions"] = payloadDefs });
        }

        private FamilyInstance PlaceExtractedFamilyInstance(Document doc, FamilySymbol symbol, Level level, XYZ point, XYZ bx, XYZ by, XYZ bz)
        {
            if (!symbol.IsActive)
            {
                symbol.Activate();
                doc.Regenerate();
            }
            if (symbol.Family != null && symbol.Family.FamilyPlacementType == FamilyPlacementType.WorkPlaneBased)
            {
                var refView = ReferencePlaneView(doc);
                if (refView == null)
                    throw new ToolFailure("No view is available to host an oriented reference plane for WorkPlaneBased family placement.");
                var refPlane = doc.Create.NewReferencePlane2(point, point + bx * 2.0, point + by * 2.0, refView);
                if (refPlane == null)
                    throw new ToolFailure("Revit did not create a reference plane for WorkPlaneBased family placement.");
                return doc.Create.NewFamilyInstance(refPlane.GetReference(), point, bx, symbol);
            }
            var placedPoint = new XYZ(point.X, point.Y, point.Z - level.Elevation);
            var instance = doc.Create.NewFamilyInstance(placedPoint, symbol, level, StructuralType.NonStructural);
            if (instance != null)
            {
                var axisAngle = RotationAxisAngle(BasisMatrix(bx, by, bz));
                if (axisAngle != null)
                {
                    var axis = new XYZ(axisAngle[0], axisAngle[1], axisAngle[2]);
                    ElementTransformUtils.RotateElement(doc, instance.Id, Line.CreateUnbound(point, axis), axisAngle[3]);
                }
            }
            return instance;
        }

        private static readonly HashSet<long> CenterLineCategoryIds = new HashSet<long>(
            Enum.GetValues(typeof(BuiltInCategory)).Cast<BuiltInCategory>()
                .Where(c => c.ToString().IndexOf("CenterLine", StringComparison.Ordinal) >= 0)
                .Select(c => (long)c));

        private JObject ApplyRecreateGroupTypeDefinitions(UIApplication app, JObject payload)
        {
            var doc = RequireDoc(app);
            var defs = ((payload["definitions"] as JArray) ?? new JArray()).Cast<JObject>().ToList();
            var createdDefs = new JArray();
            var problems = new JArray();
            var allWarnings = new List<string>();
            foreach (var def in defs)
            {
                var name = (string)def["name"] ?? "";
                var replace = def["replaceExisting"] != null && (bool)def["replaceExisting"];
                TransactionGroup group = null;
                try
                {
                    group = new TransactionGroup(doc, "RevitIntelligentChat: recreate GroupType " + name);
                    group.Start();
                    var existing = new FilteredElementCollector(doc).OfClass(typeof(GroupType)).Cast<GroupType>()
                        .FirstOrDefault(t => string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase));
                    if (existing != null)
                    {
                        if (existing.Groups.Size > 0)
                            throw new ToolFailure("GroupType \"" + name + "\" has placed instances.");
                        if (!replace)
                            throw new ToolFailure("GroupType \"" + name + "\" already exists.");
                        var existingId = existing.Id;
                        List<string> delWarnings;
                        InTransaction(doc, "RevitIntelligentChat: remove old GroupType", () =>
                        {
                            doc.Delete(existingId);
                            return 0;
                        }, out delWarnings);
                        foreach (var w in delWarnings) if (!allWarnings.Contains(w)) allWarnings.Add(w);
                    }
                    long groupTypeId = 0;
                    var releasedIds = new List<long>();
                    var createdCount = 0;
                    var keyCount = 0;
                    List<string> warnings;
                    InTransaction(doc, "RevitIntelligentChat: recreate GroupType " + name, () =>
                    {
                        var items = ((JArray)def["items"]).Cast<JObject>().ToList();
                        long maxIdBefore = 0;
                        using (var collector = new FilteredElementCollector(doc))
                        {
                            foreach (var eid in collector.WhereElementIsNotElementType().ToElementIds())
                            {
                                var idValue = IdValue(eid);
                                if (idValue > maxIdBefore) maxIdBefore = idValue;
                            }
                        }
                        var systemTypeId = new FilteredElementCollector(doc).OfClass(typeof(PipingSystemType)).Cast<ElementType>().FirstOrDefault()?.Id;
                        var keyToId = new Dictionary<long, ElementId>();
                        var groupMemberIds = new List<ElementId>();
                        // first create family instances and pipes (insulations are hosted on them)
                        foreach (var it in items)
                        {
                            var kind = ((string)it["kind"] ?? "").Trim().ToLowerInvariant();
                            if (kind == "insulation") continue;
                            var typeId = MakeId((long)it["typeId"]);
                            var levelText = it["level"] != null ? (string)it["level"] : "";
                            var level = string.IsNullOrWhiteSpace(levelText) ? DefaultLevel(doc) : ResolveLevel(doc, levelText, true);
                            if (kind == "family")
                            {
                                var symbol = doc.GetElement(typeId) as FamilySymbol;
                                if (symbol == null) throw new ToolFailure("FamilySymbol #" + IdValue(typeId) + " was not found.");
                                var point = ToXyz(it["point"]);
                                var bx = NormalizeVector(ToXyz(it["basisX"]));
                                var by = NormalizeVector(ToXyz(it["basisY"]));
                                var bz = NormalizeVector(ToXyz(it["basisZ"]));
                                if (bx == null || by == null || bz == null) throw new ToolFailure("Invalid family basis vectors for type #" + IdValue(typeId) + ".");
                                var inst = PlaceExtractedFamilyInstance(doc, symbol, level, point, bx, by, bz);
                                if (inst == null) throw new ToolFailure("Revit did not place family type #" + IdValue(typeId) + ".");
                                groupMemberIds.Add(inst.Id);
                                createdCount++;
                                if (it["key"] != null) { keyToId[(long)it["key"]] = inst.Id; keyCount++; }
                            }
                            else if (kind == "pipe")
                            {
                                if (systemTypeId == null) throw new ToolFailure("No PipingSystemType exists in the document.");
                                var start = ToXyz(it["start"]);
                                var end = ToXyz(it["end"]);
                                var pipe = Pipe.Create(doc, systemTypeId, typeId, level.Id, start, end);
                                if (pipe == null) throw new ToolFailure("Revit did not create a pipe for definition \"" + name + "\".");
                                var diaToken = it["diameter"] ?? it["diameterMm"];
                                if (diaToken != null)
                                {
                                    var dp = pipe.get_Parameter(BuiltInParameter.RBS_PIPE_DIAMETER_PARAM);
                                    if (dp != null && !dp.IsReadOnly) dp.Set(FromMm((double)diaToken));
                                }
                                groupMemberIds.Add(pipe.Id);
                                createdCount++;
                                if (it["key"] != null) { keyToId[(long)it["key"]] = pipe.Id; keyCount++; }
                            }
                            else throw new ToolFailure("Unknown item kind \"" + kind + "\".");
                        }
                        // hosted insulations
                        foreach (var it in items)
                        {
                            var kind = ((string)it["kind"] ?? "").Trim().ToLowerInvariant();
                            if (kind != "insulation") continue;
                            if (it["hostKey"] == null) throw new ToolFailure("Insulation item has no hostKey.");
                            long hostKey = (long)it["hostKey"];
                            ElementId hostId;
                            if (!keyToId.TryGetValue(hostKey, out hostId)) throw new ToolFailure("Insulation host key " + hostKey + " was not created.");
                            ElementId insTypeId = it["typeId"] != null ? MakeId((long)it["typeId"]) : ElementId.InvalidElementId;
                            if (insTypeId == ElementId.InvalidElementId)
                            {
                                var typeName = it["typeName"] != null ? ((string)it["typeName"] ?? "").Trim() : "";
                                var found = new FilteredElementCollector(doc).OfClass(typeof(PipeInsulationType)).Cast<ElementType>()
                                    .FirstOrDefault(t => string.Equals(t.Name ?? "", typeName, StringComparison.OrdinalIgnoreCase));
                                if (found == null) throw new ToolFailure("PipeInsulationType \"" + typeName + "\" was not found.");
                                insTypeId = found.Id;
                            }
                            double th = it["thicknessMm"] != null ? (double)it["thicknessMm"] : 0;
                            if (th <= 0) throw new ToolFailure("Insulation thicknessMm must be positive.");
                            var ins = PipeInsulation.Create(doc, hostId, insTypeId, FromMm(th));
                            if (ins == null) throw new ToolFailure("Revit did not create pipe insulation on host #" + IdValue(hostId) + ".");
                            createdCount++;
                        }
                        if (groupMemberIds.Count == 0) throw new ToolFailure("No family/pipe members were created for definition \"" + name + "\".");
                        if (def["targetMemberCount"] != null)
                        {
                            int targetMembers = (int)def["targetMemberCount"];
                            int desiredCl = targetMembers - createdCount;
                            if (desiredCl >= 0)
                            {
                                doc.Regenerate();
                                var newCl = new FilteredElementCollector(doc).WhereElementIsNotElementType().Cast<Element>()
                                    .Where(e => IdValue(e.Id) > maxIdBefore && e.Category != null && CenterLineCategoryIds.Contains(IdValue(e.Category.Id))).ToList();
                                int totalCl = newCl.Count;
                                if (totalCl > desiredCl)
                                {
                                    int remove = totalCl - desiredCl;
                                    var fittingCl = newCl.Where(e => IdValue(e.Category.Id) == (long)BuiltInCategory.OST_PipeFittingCenterLine).ToList();
                                    var otherCl = newCl.Where(e => IdValue(e.Category.Id) != (long)BuiltInCategory.OST_PipeFittingCenterLine).ToList();
                                    foreach (var cl in fittingCl)
                                    {
                                        if (remove <= 0) break;
                                        try { doc.Delete(cl.Id); remove--; } catch (Exception ex) { problems.Add(new JObject { ["name"] = name, ["elementId"] = IdValue(cl.Id), ["reason"] = "center line delete failed: " + ex.Message }); }
                                    }
                                    for (int i = otherCl.Count - 1; i >= 0 && remove > 0; i--)
                                    {
                                        try { doc.Delete(otherCl[i].Id); remove--; } catch (Exception ex) { problems.Add(new JObject { ["name"] = name, ["elementId"] = IdValue(otherCl[i].Id), ["reason"] = "center line delete failed: " + ex.Message }); }
                                    }
                                    doc.Regenerate();
                                }
                            }
                        }
                        var group = doc.Create.NewGroup(groupMemberIds);
                        if (group == null) throw new ToolFailure("Revit did not create a group for definition \"" + name + "\".");
                        group.GroupType.Name = name;
                        groupTypeId = IdValue(group.GroupType.Id);
                        var members = group.UngroupMembers();
                        if (members != null) releasedIds.AddRange(members.Select(IdValue));
                        return 0;
                    }, out warnings);
                    if (warnings != null) foreach (var w in warnings.Take(10)) if (!allWarnings.Contains(w)) allWarnings.Add(w);
                    // delete released temporary members in a separate transaction (keeps the hidden GroupType definition)
                    var deletedCount = 0;
                    var deleteProblems = new JArray();
                    if (releasedIds.Count > 0)
                    {
                        List<string> delWarnings;
                        InTransaction(doc, "RevitIntelligentChat: delete temporary group members", () =>
                        {
                            var ids = releasedIds.Select(MakeId).ToList();
                            try
                            {
                                var batch = doc.Delete(ids);
                                if (batch != null) deletedCount = batch.Count;
                            }
                            catch (Exception)
                            {
                                foreach (var id in ids)
                                {
                                    try
                                    {
                                        var single = doc.Delete(id);
                                        if (single != null) deletedCount += single.Count;
                                    }
                                    catch (Exception ex) { deleteProblems.Add(new JObject { ["elementId"] = IdValue(id), ["reason"] = ex.Message }); }
                                }
                            }
                            return 0;
                        }, out delWarnings);
                        foreach (var w in delWarnings) if (!allWarnings.Contains(w)) allWarnings.Add(w);
                    }
                    var gtCheck = doc.GetElement(MakeId(groupTypeId)) as GroupType;
                    if (gtCheck == null || gtCheck.Groups.Size != 0)
                        throw new ToolFailure("GroupType \"" + name + "\" was not kept unplaced after removing temporary members.");
                    var groupStatus = group.Assimilate();
                    if (groupStatus != TransactionStatus.Committed)
                        throw new ToolFailure("Revit did not apply the GroupType transaction group (" + groupStatus + ").");
                    try { group.Dispose(); } catch (Exception) { }
                    group = null;
                    var entry = new JObject
                    {
                        ["name"] = name,
                        ["groupTypeId"] = groupTypeId,
                        ["createdMembers"] = createdCount,
                        ["keyedMembers"] = keyCount,
                        ["releasedMembers"] = releasedIds.Count,
                        ["deletedMembers"] = deletedCount,
                        ["unplaced"] = true,
                    };
                    if (deleteProblems.Count > 0) entry["deleteProblems"] = deleteProblems;
                    createdDefs.Add(entry);
                }
                catch (Exception ex)
                {
                    if (group != null)
                    {
                        string rollbackError = null;
                        try { group.RollBack(); } catch (Exception rbex) { rollbackError = rbex.Message; }
                        finally { try { group.Dispose(); } catch (Exception) { } }
                        problems.Add(new JObject { ["name"] = name, ["reason"] = ex.Message + (rollbackError != null ? "; transaction group rollback failed: " + rollbackError : "") });
                    }
                    else
                    {
                        problems.Add(new JObject { ["name"] = name, ["reason"] = ex.Message });
                    }
                }
            }
            var result = new JObject
            {
                ["applied"] = createdDefs.Count > 0,
                ["requested"] = defs.Count,
                ["recreated"] = createdDefs.Count,
                ["definitions"] = createdDefs,
            };
            if (problems.Count > 0) result["problems"] = problems;
            AddWarnings(result, allWarnings);
            return result;
        }

        // ---- manage_join ----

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
