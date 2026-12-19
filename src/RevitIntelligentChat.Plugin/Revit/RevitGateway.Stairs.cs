using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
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
        // ---- stairs / railings ----

        private sealed class StairsScopeFailures : IFailuresPreprocessor
        {
            public readonly List<string> Errors = new List<string>();
            public readonly List<string> Warnings = new List<string>();
            public FailureProcessingResult PreprocessFailures(FailuresAccessor accessor)
            {
                try
                {
                    var warningMessages = new List<FailureMessageAccessor>();
                    foreach (var message in accessor.GetFailureMessages())
                    {
                        try
                        {
                            var text = message.GetDescriptionText() ?? "";
                            if (message.GetSeverity() == FailureSeverity.Warning)
                            {
                                if (!Warnings.Contains(text)) Warnings.Add(text);
                                try { warningMessages.Add(message); } catch (Exception) { }
                            }
                            else
                            {
                                try
                                {
                                    var failing = message.GetFailingElementIds();
                                    if (failing != null && failing.Count > 0) text += " (elements: " + string.Join(", ", failing.Select(IdValue)) + ")";
                                }
                                catch (Exception) { }
                                if (!Errors.Contains(text)) Errors.Add(text);
                            }
                        }
                        catch (Exception) { }
                    }
                    foreach (var message in warningMessages)
                    {
                        try { accessor.DeleteWarning(message); } catch (Exception) { }
                    }
                }
                catch (Exception) { }
                return Errors.Count > 0 ? FailureProcessingResult.ProceedWithRollBack : FailureProcessingResult.Continue;
            }
        }

        private static bool SafeBool(Func<bool> f) { try { return f(); } catch (Exception) { return false; } }
        private static long SafeLong(Func<long> f) { try { return f(); } catch (Exception) { return -1; } }
        private static int SafeInt(Func<int> f) { try { return f(); } catch (Exception) { return -1; } }
        private static double SafeDouble(Func<double> f) { try { return f(); } catch (Exception) { return 0; } }

        private RevitWritePlan PrepareCreateStairs(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var items = Objects(args, "stairs").ToList();
            if (items.Count == 0) throw new ToolFailure("No stairs specified (stairs).");
            var payloadItems = new JArray();
            var lines = new List<string>();
            foreach (var item in items)
            {
                ElementType type = null;
                var requestedTypeId = OptLong(item, "typeId");
                if (requestedTypeId.HasValue)
                {
                    var el = doc.GetElement(MakeId(requestedTypeId.Value));
                    if (el is StairsType) type = el as StairsType;
                    else
                    {
                        var et = el as ElementType;
                        if (et != null && et.Category != null && IdValue(et.Category.Id) == (long)(int)BuiltInCategory.OST_Stairs)
                            throw new ToolFailure("Element " + requestedTypeId.Value + " is a legacy generic ElementType copy of a stairs type (not a StairsType); Revit cannot assign it to a Stairs element. Create a valid stairs type with manage_stairs_types action=duplicate from an existing StairsType and pass its typeId/typeName.");
                    }
                    if (type == null) throw new ToolFailure("Element " + requestedTypeId.Value + " is not a StairsType.");
                }
                else
                {
                    try { type = ResolveStairsType(doc, item, true); }
                    catch (ToolFailure)
                    {
                        var requestedName = Str(item, "typeName");
                        if (string.IsNullOrWhiteSpace(requestedName)) throw;
                        var stairsTypes = new FilteredElementCollector(doc).WhereElementIsElementType().Cast<ElementType>()
                            .Where(t => t.Category != null && IdValue(t.Category.Id) == (long)(int)BuiltInCategory.OST_Stairs).ToList();
                        var exact = stairsTypes.FirstOrDefault(t => string.Equals(t.Name ?? "", requestedName, StringComparison.OrdinalIgnoreCase));
                        if (exact == null)
                            throw new ToolFailure("Stairs type \"" + requestedName + "\" was not found. Available stairs types: " + string.Join(", ", stairsTypes.Select(t => (t.Name ?? "") + " (#" + IdValue(t.Id) + ")")));
                        if (!(exact is StairsType))
                            throw new ToolFailure("Stairs type \"" + requestedName + "\" (id " + IdValue(exact.Id) + ") is a legacy generic ElementType copy (not a StairsType) that Revit cannot assign to a Stairs element. Create a valid stairs type with manage_stairs_types action=duplicate from an existing StairsType.");
                        type = exact;
                    }
                }
                if (type == null) throw new ToolFailure("Stairs type not found.");
                RailingType railingType = null;
                if (item["railingTypeName"] != null || item["railingTypeId"] != null)
                    railingType = ResolveType(doc, item, typeof(RailingType), allowDefault: false, typeNameField: "railingTypeName", typeIdField: "railingTypeId", what: "railing type") as RailingType;
                RailingPlacementPosition railingPlacement = RailingPlacementPosition.Treads;
                var placementText = Str(item, "railingPlacement");
                if (!string.IsNullOrWhiteSpace(placementText) && !Enum.TryParse(placementText, true, out railingPlacement))
                    throw new ToolFailure("railingPlacement must be Treads, Stringer, or Undefined.");
                var baseLevel = ResolveLevel(doc, RequiredStr(item, "baseLevel"));
                var topLevel = ResolveLevel(doc, RequiredStr(item, "topLevel"));
                var startTopLevel = topLevel;
                if (baseLevel.Id == topLevel.Id)
                {
                    var higher = new FilteredElementCollector(doc).OfClass(typeof(Level)).Cast<Level>()
                        .Where(l => l.Elevation > baseLevel.Elevation + 1e-6).OrderBy(l => l.Elevation).FirstOrDefault();
                    if (higher == null) throw new ToolFailure("StairsEditScope requires a top level higher than the base level, and the model has no higher level for same-level stairs.");
                    startTopLevel = higher;
                }
                var baseOffset = OptNum(item, "baseOffset") ?? 0.0;
                var topOffset = OptNum(item, "topOffset") ?? 0.0;
                var desiredRisers = OptLong(item, "desiredRisersNumber");
                var actualTreadDepth = OptNum(item, "actualTreadDepth");
                var runsIn = item["runs"] as JArray;
                if (runsIn == null || runsIn.Count == 0) throw new ToolFailure("Stairs item requires at least one run (runs).");
                var runsOut = new JArray();
                var runRefs = new HashSet<string>(StringComparer.Ordinal);
                for (int i = 0; i < runsIn.Count; i++)
                {
                    var r = runsIn[i] as JObject;
                    if (r == null) throw new ToolFailure("runs[" + i + "] must be an object.");
                    if (r["start"] == null || r["end"] == null) throw new ToolFailure("runs[" + i + "] requires start and end.");
                    var start = ToXyz(r["start"]);
                    var end = ToXyz(r["end"]);
                    if (start.IsAlmostEqualTo(end)) throw new ToolFailure("runs[" + i + "] start and end coincide.");
                    var reference = Str(r, "reference");
                    if (string.IsNullOrWhiteSpace(reference)) reference = "run" + i;
                    if (!runRefs.Add(reference)) throw new ToolFailure("Duplicate run reference \"" + reference + "\".");
                    var justText = Str(r, "justification", "Center") ?? "Center";
                    StairsRunJustification just;
                    if (!Enum.TryParse(justText, true, out just)) throw new ToolFailure("Unknown run justification \"" + justText + "\".");
                    var ro = new JObject
                    {
                        ["reference"] = reference,
                        ["start"] = PointJson(start),
                        ["end"] = PointJson(end),
                        ["justification"] = just.ToString(),
                    };
                    var width = OptNum(r, "actualRunWidth");
                    if (width.HasValue)
                    {
                        if (width.Value <= 0) throw new ToolFailure("runs[" + i + "].actualRunWidth must be positive.");
                        ro["actualRunWidth"] = width.Value;
                    }
                    if (r["beginsWithRiser"] != null && r["beginsWithRiser"].Type != JTokenType.Null) ro["beginsWithRiser"] = (bool)r["beginsWithRiser"];
                    if (r["endsWithRiser"] != null && r["endsWithRiser"].Type != JTokenType.Null) ro["endsWithRiser"] = (bool)r["endsWithRiser"];
                    var extR = OptNum(r, "extensionBelowRiserBase");
                    if (extR.HasValue) ro["extensionBelowRiserBase"] = extR.Value;
                    var extT = OptNum(r, "extensionBelowTreadBase");
                    if (extT.HasValue) ro["extensionBelowTreadBase"] = extT.Value;
                    runsOut.Add(ro);
                }
                var landingsOut = new JArray();
                var landingsIn = item["landings"] as JArray;
                if (landingsIn != null)
                {
                    for (int i = 0; i < landingsIn.Count; i++)
                    {
                        var l = landingsIn[i] as JObject;
                        if (l == null) throw new ToolFailure("landings[" + i + "] must be an object.");
                        var kind = (Str(l, "kind", "automatic") ?? "automatic").Trim().ToLowerInvariant();
                        if (kind == "automatic")
                        {
                            var afterRun = Str(l, "afterRun");
                            var beforeRun = Str(l, "beforeRun");
                            if (string.IsNullOrWhiteSpace(afterRun) || string.IsNullOrWhiteSpace(beforeRun))
                                throw new ToolFailure("landings[" + i + "] automatic requires afterRun and beforeRun.");
                            if (!runRefs.Contains(afterRun) || !runRefs.Contains(beforeRun))
                                throw new ToolFailure("landings[" + i + "] references an unknown run.");
                            landingsOut.Add(new JObject { ["kind"] = "automatic", ["afterRun"] = afterRun, ["beforeRun"] = beforeRun });
                        }
                        else if (kind == "sketched")
                        {
                            var boundary = l["boundary"] as JArray;
                            if (boundary == null || boundary.Count < 3) throw new ToolFailure("landings[" + i + "] sketched requires boundary with at least three points.");
                            foreach (var p in boundary) ToXyz(p);
                            var lo = new JObject { ["kind"] = "sketched", ["boundary"] = boundary.DeepClone(), ["baseElevation"] = OptNum(l, "baseElevation") ?? 0.0 };
                            landingsOut.Add(lo);
                        }
                        else throw new ToolFailure("landings[" + i + "].kind must be automatic or sketched.");
                    }
                }
                var refText = Str(item, "reference");
                var entry = new JObject
                {
                    ["reference"] = string.IsNullOrWhiteSpace(refText) ? "" : refText,
                    ["typeId"] = IdValue(type.Id),
                    ["baseLevelId"] = IdValue(baseLevel.Id),
                    ["topLevelId"] = IdValue(topLevel.Id),
                    ["startTopLevelId"] = IdValue(startTopLevel.Id),
                    ["baseOffset"] = baseOffset,
                    ["topOffset"] = topOffset,
                    ["runs"] = runsOut,
                    ["landings"] = landingsOut,
                };
                if (desiredRisers.HasValue) entry["desiredRisersNumber"] = desiredRisers.Value;
                if (actualTreadDepth.HasValue) entry["actualTreadDepth"] = actualTreadDepth.Value;
                if (railingType != null)
                {
                    entry["railingTypeId"] = IdValue(railingType.Id);
                    entry["railingTypeName"] = railingType.Name ?? "";
                    entry["railingPlacement"] = railingPlacement.ToString();
                }
                payloadItems.Add(entry);
                lines.Add("Stairs: type \"" + (type.Name ?? "") + "\", " + baseLevel.Name + " -> " + topLevel.Name + ", runs " + runsOut.Count + ", landings " + landingsOut.Count
                    + (Math.Abs(baseOffset) > 1e-9 ? ", base offset " + baseOffset.ToString("0.###", CultureInfo.InvariantCulture) + " mm" : "")
                    + (Math.Abs(topOffset) > 1e-9 ? ", top offset " + topOffset.ToString("0.###", CultureInfo.InvariantCulture) + " mm" : "")
                    + (railingType != null ? ", railing type «" + (railingType.Name ?? "") + "» (" + railingPlacement + ")" : ""));
            }
            return Plan("Create stairs: " + payloadItems.Count, lines.Take(20), new JObject { ["stairs"] = payloadItems });
        }

        private JObject ApplyCreateStairs(UIApplication app, JObject payload)
        {
            var doc = RequireDoc(app);
            var items = payload["stairs"] as JArray ?? new JArray();
            var results = new JArray();
            var problems = new JArray();
            var warnings = new List<string>();
            foreach (JObject item in items)
            {
                var reference = item["reference"] != null ? (string)item["reference"] : "";
                var type = doc.GetElement(MakeId((long)item["typeId"])) as ElementType;
                if (type != null && !(type is StairsType) && (type.Category == null || IdValue(type.Category.Id) != (long)(int)BuiltInCategory.OST_Stairs))
                    type = null;
                var baseLevel = doc.GetElement(MakeId((long)item["baseLevelId"])) as Level;
                var topLevel = doc.GetElement(MakeId((long)item["topLevelId"])) as Level;
                var startTopLevel = item["startTopLevelId"] != null ? doc.GetElement(MakeId((long)item["startTopLevelId"])) as Level : topLevel;
                if (type == null || baseLevel == null || topLevel == null || startTopLevel == null)
                {
                    problems.Add(new JObject { ["reference"] = reference, ["reason"] = "stairs type, base level or top level not found" });
                    continue;
                }
                var runIdsByRef = new Dictionary<string, long>(StringComparer.Ordinal);
                var runRows = new JArray();
                var landingIds = new JArray();
                long stairsIdValue = 0;
                var scopeCommitted = false;
                try
                {
                    using (var scope = new StairsEditScope(doc, "RevitIntelligentChat: create stairs"))
                    {
                        if (!scope.IsPermitted) throw new ToolFailure("Stairs editing is not permitted in the current document state.");
                        ElementId stairsId = null;
                        try
                        {
                            stairsId = scope.Start(baseLevel.Id, startTopLevel.Id);
                            if (stairsId == null || IdValue(stairsId) <= 0) throw new ToolFailure("StairsEditScope.Start did not create stairs.");
                            stairsIdValue = IdValue(stairsId);
                            // setup type and offsets
                            List<string> setupWarnings;
                            InTransaction(doc, "RevitIntelligentChat: configure stairs", () =>
                            {
                                var st = doc.GetElement(stairsId) as Stairs;
                                if (st == null) throw new ToolFailure("Started stairs element not found.");
                                if (st.GetTypeId() != type.Id)
                                {
                                    st.ChangeTypeId(type.Id);
                                    st = doc.GetElement(stairsId) as Stairs;
                                    if (st == null || st.GetTypeId() != type.Id)
                                        throw new ToolFailure("Revit could not change stairs type to \"" + (type.Name ?? "") + "\".");
                                }
                                var pBase = st.get_Parameter(BuiltInParameter.STAIRS_BASE_OFFSET);
                                if (pBase != null && !pBase.IsReadOnly && item["baseOffset"] != null && Math.Abs((double)item["baseOffset"]) > 1e-9)
                                    pBase.Set(FromMm((double)item["baseOffset"]));
                                var pTop = st.get_Parameter(BuiltInParameter.STAIRS_TOP_OFFSET);
                                if (pTop != null && !pTop.IsReadOnly)
                                {
                                    var wantedTopOffsetMm = item["topOffset"] != null ? (double)item["topOffset"] : 0.0;
                                    double tempTopOffsetFt = FromMm(wantedTopOffsetMm);
                                    if (startTopLevel.Id != topLevel.Id)
                                        tempTopOffsetFt = (topLevel.Elevation + FromMm(wantedTopOffsetMm)) - startTopLevel.Elevation;
                                    if (Math.Abs(tempTopOffsetFt - pTop.AsDouble()) > 1e-9) pTop.Set(tempTopOffsetFt);
                                }
                                if (item["desiredRisersNumber"] != null)
                                {
                                    var desired = (int)item["desiredRisersNumber"];
                                    if (desired > 0 && st.DesiredRisersNumber != desired) st.DesiredRisersNumber = desired;
                                }
                                if (item["actualTreadDepth"] != null)
                                {
                                    var depthFt = FromMm((double)item["actualTreadDepth"]);
                                    if (Math.Abs(st.ActualTreadDepth - depthFt) > 1e-9) st.ActualTreadDepth = depthFt;
                                }
                                return 0;
                            }, out setupWarnings);
                            if (setupWarnings != null) warnings.AddRange(setupWarnings);

                            // runs
                            foreach (JObject r in (JArray)item["runs"])
                            {
                                var runRef = (string)r["reference"];
                                var start = ToXyz(r["start"]);
                                var end = ToXyz(r["end"]);
                                StairsRunJustification just;
                                if (!Enum.TryParse((string)r["justification"] ?? "Center", true, out just)) just = StairsRunJustification.Center;
                                long runId = 0;
                                List<string> runWarnings;
                                InTransaction(doc, "RevitIntelligentChat: create stairs run", () =>
                                {
                                    var line = Line.CreateBound(start, end);
                                    var run = StairsRun.CreateStraightRun(doc, stairsId, line, just);
                                    if (run == null) throw new ToolFailure("Revit did not create the straight run \"" + runRef + "\".");
                                    if (r["actualRunWidth"] != null) run.ActualRunWidth = FromMm((double)r["actualRunWidth"]);
                                    if (r["beginsWithRiser"] != null) run.BeginsWithRiser = (bool)r["beginsWithRiser"];
                                    if (r["endsWithRiser"] != null) run.EndsWithRiser = (bool)r["endsWithRiser"];
                                    if (r["extensionBelowRiserBase"] != null) run.ExtensionBelowRiserBase = FromMm((double)r["extensionBelowRiserBase"]);
                                    if (r["extensionBelowTreadBase"] != null) run.ExtensionBelowTreadBase = FromMm((double)r["extensionBelowTreadBase"]);
                                    runId = IdValue(run.Id);
                                    return 0;
                                }, out runWarnings);
                                if (runWarnings != null) warnings.AddRange(runWarnings);
                                runIdsByRef[runRef] = runId;
                                runRows.Add(new JObject { ["reference"] = runRef, ["id"] = runId });
                            }

                            // Re-apply the global stair layout after runs exist so Revit redistributes risers/treads when needed.
                            if (item["desiredRisersNumber"] != null || item["actualTreadDepth"] != null)
                            {
                                List<string> layoutWarnings;
                                InTransaction(doc, "RevitIntelligentChat: apply stairs layout", () =>
                                {
                                    var stL = doc.GetElement(stairsId) as Stairs;
                                    if (stL == null) throw new ToolFailure("Stairs element not found after runs.");
                                    if (item["desiredRisersNumber"] != null)
                                    {
                                        var desired = (int)item["desiredRisersNumber"];
                                        if (desired > 0)
                                        {
                                            if (stL.DesiredRisersNumber == desired && stL.ActualRisersNumber != desired)
                                            {
                                                try { stL.DesiredRisersNumber = desired + 1; } catch (Exception) { }
                                            }
                                            if (stL.DesiredRisersNumber != desired) stL.DesiredRisersNumber = desired;
                                        }
                                    }
                                    if (item["actualTreadDepth"] != null)
                                    {
                                        var depthFt = FromMm((double)item["actualTreadDepth"]);
                                        if (Math.Abs(stL.ActualTreadDepth - depthFt) > 1e-9) stL.ActualTreadDepth = depthFt;
                                    }
                                    return 0;
                                }, out layoutWarnings);
                                if (layoutWarnings != null) warnings.AddRange(layoutWarnings);
                            }

                            // landings
                            foreach (JObject l in (JArray)item["landings"])
                            {
                                var kind = (string)l["kind"];
                                if (kind == "automatic")
                                {
                                    var afterRun = (string)l["afterRun"];
                                    var beforeRun = (string)l["beforeRun"];
                                    if (!runIdsByRef.ContainsKey(afterRun) || !runIdsByRef.ContainsKey(beforeRun))
                                        throw new ToolFailure("Landing references an unknown run \"" + afterRun + "\" / \"" + beforeRun + "\".");
                                    List<string> lWarnings;
                                    InTransaction(doc, "RevitIntelligentChat: create automatic landing", () =>
                                    {
                                        IList<ElementId> created;
                                        try
                                        {
                                            created = StairsLanding.CreateAutomaticLanding(doc, MakeId(runIdsByRef[afterRun]), MakeId(runIdsByRef[beforeRun]));
                                        }
                                        catch (Exception lex)
                                        {
                                            var detail = new StringBuilder();
                                            try
                                            {
                                                var stNow = doc.GetElement(stairsId) as Stairs;
                                                if (stNow != null)
                                                {
                                                    detail.Append(" stairs[base=" + (stNow.BaseElevation * 304.8).ToString("0.0") + ",top=" + (stNow.TopElevation * 304.8).ToString("0.0") + ",desired=" + stNow.DesiredRisersNumber + ",risers=" + stNow.ActualRisersNumber + ",tread=" + (stNow.ActualTreadDepth * 304.8).ToString("0.0") + "]");
                                                    foreach (var srid in runIdsByRef.Values)
                                                    {
                                                        var rr = doc.GetElement(MakeId(srid)) as StairsRun;
                                                        if (rr != null) detail.Append(" run[" + srid + ":base=" + (rr.BaseElevation * 304.8).ToString("0.0") + ",top=" + (rr.TopElevation * 304.8).ToString("0.0") + ",w=" + (rr.ActualRunWidth * 304.8).ToString("0.0") + ",risers=" + rr.ActualRisersNumber + ",treads=" + rr.ActualTreadsNumber + "]");
                                                    }
                                                }
                                            }
                                            catch (Exception) { }
                                            throw new ToolFailure("Cannot create automatic landing between runs \"" + afterRun + "\" and \"" + beforeRun + "\": " + lex.Message + detail);
                                        }
                                        if (created == null || created.Count == 0) throw new ToolFailure("Revit did not create an automatic landing between runs \"" + afterRun + "\" and \"" + beforeRun + "\".");
                                        foreach (var id in created) landingIds.Add(IdValue(id));
                                        return 0;
                                    }, out lWarnings);
                                    if (lWarnings != null) warnings.AddRange(lWarnings);
                                }
                                else
                                {
                                    var boundary = l["boundary"] as JArray;
                                    var baseElevMm = l["baseElevation"] != null ? (double)l["baseElevation"] : 0.0;
                                    List<string> lWarnings;
                                    InTransaction(doc, "RevitIntelligentChat: create sketched landing", () =>
                                    {
                                        var st = doc.GetElement(stairsId) as Stairs;
                                        if (st == null) throw new ToolFailure("Stairs element not found for sketched landing.");
                                        var loop = LoopFromPoints(boundary, st.BaseElevation);
                                        var landing = StairsLanding.CreateSketchedLanding(doc, stairsId, loop, FromMm(baseElevMm));
                                        if (landing == null) throw new ToolFailure("Revit did not create the sketched landing.");
                                        landingIds.Add(IdValue(landing.Id));
                                        return 0;
                                    }, out lWarnings);
                                    if (lWarnings != null) warnings.AddRange(lWarnings);
                                }
                            }

                            var scopeFailures = new StairsScopeFailures();
                            scope.Commit(scopeFailures);
                            scopeCommitted = true;
                            warnings.AddRange(scopeFailures.Warnings);
                            if (scopeFailures.Errors.Count > 0)
                                throw new ToolFailure("Stairs commit reported errors: " + string.Join("; ", scopeFailures.Errors.Take(5)));
                            var committed = doc.GetElement(stairsId) as Stairs;
                            if (committed == null) throw new ToolFailure("Revit rolled back the stairs creation.");
                            if (startTopLevel.Id != topLevel.Id)
                            {
                                // Restore the requested same-level top level after the edit scope commit.
                                var restoreWarnings = new List<string>();
                                InTransaction(doc, "RevitIntelligentChat: set stairs top level", () =>
                                {
                                    var st2 = doc.GetElement(stairsId) as Stairs;
                                    if (st2 == null) throw new ToolFailure("Stairs not found after commit.");
                                    var pLevel = st2.get_Parameter(BuiltInParameter.STAIRS_TOP_LEVEL_PARAM);
                                    if (pLevel != null && !pLevel.IsReadOnly) pLevel.Set(topLevel.Id);
                                    var pTop2 = st2.get_Parameter(BuiltInParameter.STAIRS_TOP_OFFSET);
                                    if (pTop2 != null && !pTop2.IsReadOnly) pTop2.Set(FromMm(item["topOffset"] != null ? (double)item["topOffset"] : 0.0));
                                    return 0;
                                }, out restoreWarnings);
                                if (restoreWarnings != null) warnings.AddRange(restoreWarnings);
                                committed = doc.GetElement(stairsId) as Stairs;
                                if (committed == null) throw new ToolFailure("Stairs element disappeared after restoring top level.");
                            }
                            var railingIds = new JArray();
                            try { foreach (var rid in committed.GetAssociatedRailings()) railingIds.Add(IdValue(rid)); } catch (Exception) { }
                            if (item["railingTypeId"] != null)
                            {
                                var rType = doc.GetElement(MakeId((long)item["railingTypeId"])) as RailingType;
                                if (rType == null) throw new ToolFailure("RailingType not found for replacement.");
                                RailingPlacementPosition rPos = RailingPlacementPosition.Treads;
                                if (item["railingPlacement"] != null) Enum.TryParse((string)item["railingPlacement"], true, out rPos);
                                JArray newRailingIds = null;
                                List<string> rWarnings;
                                InTransaction(doc, "RevitIntelligentChat: replace stairs railings", () =>
                                {
                                    var stNow = doc.GetElement(MakeId(stairsIdValue)) as Stairs;
                                    if (stNow == null) throw new ToolFailure("Stairs not found before railing replacement.");
                                    var oldIds = new HashSet<long>();
                                    try { foreach (var rid in stNow.GetAssociatedRailings()) oldIds.Add(IdValue(rid)); } catch (Exception) { }
                                    foreach (Railing rr in new FilteredElementCollector(doc).OfClass(typeof(Railing)).Cast<Railing>())
                                    {
                                        try { if (rr.HasHost && IdValue(rr.HostId) == stairsIdValue) oldIds.Add(IdValue(rr.Id)); } catch (Exception) { }
                                    }
                                    foreach (var oldId in oldIds.ToList())
                                    {
                                        var el = doc.GetElement(MakeId(oldId));
                                        if (el != null) doc.Delete(el.Id);
                                    }
                                    var created = Railing.Create(doc, MakeId(stairsIdValue), rType.Id, rPos);
                                    if (created == null || created.Count == 0)
                                        throw new ToolFailure("Revit did not create replacement railings of type «" + (rType.Name ?? "") + "» on the stairs.");
                                    newRailingIds = new JArray(created.Select(rid => (object)IdValue(rid)));
                                    return 0;
                                }, out rWarnings);
                                if (rWarnings != null) warnings.AddRange(rWarnings);
                                if (newRailingIds != null) railingIds = newRailingIds;
                            }
                            var enrichedRuns = new JArray();
                            foreach (JObject rObj in runRows.OfType<JObject>())
                            {
                                var rOut = (JObject)rObj.DeepClone();
                                var runEl = doc.GetElement(MakeId((long)rObj["id"])) as StairsRun;
                                if (runEl != null)
                                {
                                    try { rOut["actualRunWidthMm"] = Round(ToMm(runEl.ActualRunWidth), 2); } catch (Exception) { }
                                    try { rOut["actualRisersNumber"] = runEl.ActualRisersNumber; } catch (Exception) { }
                                    try { rOut["actualTreadsNumber"] = runEl.ActualTreadsNumber; } catch (Exception) { }
                                    try { rOut["baseElevationMm"] = Round(ToMm(runEl.BaseElevation), 2); } catch (Exception) { }
                                    try { rOut["topElevationMm"] = Round(ToMm(runEl.TopElevation), 2); } catch (Exception) { }
                                }
                                enrichedRuns.Add(rOut);
                            }
                            var resultObj = new JObject
                            {
                                ["reference"] = reference,
                                ["stairsId"] = stairsIdValue,
                                ["typeId"] = IdValue(committed.GetTypeId()),
                                ["typeName"] = type.Name ?? "",
                                ["baseElevationMm"] = Math.Round(committed.BaseElevation * 304.8, 3),
                                ["topElevationMm"] = Math.Round(committed.TopElevation * 304.8, 3),
                                ["actualRisersNumber"] = SafeInt(() => committed.ActualRisersNumber),
                                ["actualTreadDepthMm"] = Round(ToMm(SafeDouble(() => committed.ActualTreadDepth)), 2),
                                ["runs"] = enrichedRuns,
                                ["landingIds"] = landingIds,
                                ["railingIds"] = railingIds,
                            };
                            if (item["railingTypeId"] != null) resultObj["railingTypeName"] = item["railingTypeName"] != null ? (string)item["railingTypeName"] : "";
                            results.Add(resultObj);
                        }
                        catch (Exception)
                        {
                            if (!scopeCommitted)
                            {
                                try { scope.Cancel(); } catch (Exception) { }
                            }
                            throw;
                        }
                    }
                }
                catch (Exception ex)
                {
                    var problem = new JObject { ["reference"] = reference, ["reason"] = ex.Message };
                    if (stairsIdValue > 0) problem["stairsId"] = stairsIdValue;
                    problems.Add(problem);
                }
            }
            var result = new JObject { ["applied"] = results.Count > 0, ["created"] = results };
            if (problems.Count > 0) result["problems"] = new JArray(problems.Take(50));
            AddWarnings(result, warnings);
            return result;
        }

        private static ElementId ResolveOptionalTypeId(Document doc, Type type, JObject o, string idField, string nameField, string what, out bool specified)
        {
            specified = false;
            var id = OptLong(o, idField);
            if (id.HasValue)
            {
                specified = true;
                if (id.Value <= 0) return ElementId.InvalidElementId;
                var e = doc.GetElement(MakeId(id.Value));
                if (e == null || !type.IsInstanceOfType(e)) throw new ToolFailure(what + " with id " + id.Value + " not found.");
                return e.Id;
            }
            var name = Str(o, nameField);
            if (!string.IsNullOrWhiteSpace(name))
            {
                specified = true;
                var all = new FilteredElementCollector(doc).WhereElementIsElementType().Cast<ElementType>().Where(t => type.IsInstanceOfType(t)).ToList();
                var match = all.FirstOrDefault(t => string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase));
                if (match == null) throw new ToolFailure(what + " \"" + name + "\" not found.");
                return match.Id;
            }
            return ElementId.InvalidElementId;
        }

        private static bool TryResolveFamilySymbolRef(Document doc, JObject o, string idField, string familyField, string typeField, string what, out FamilySymbol symbol)
        {
            symbol = null;
            var id = OptLong(o, idField);
            if (id.HasValue)
            {
                if (id.Value <= 0) return true;
                symbol = doc.GetElement(MakeId(id.Value)) as FamilySymbol;
                if (symbol == null) throw new ToolFailure(what + " FamilySymbol with id " + id.Value + " not found.");
                return true;
            }
            var familyName = Str(o, familyField);
            var typeName = Str(o, typeField);
            if (string.IsNullOrWhiteSpace(familyName) && string.IsNullOrWhiteSpace(typeName)) return false;
            var all = new FilteredElementCollector(doc).OfClass(typeof(FamilySymbol)).Cast<FamilySymbol>().ToList();
            var match = all.FirstOrDefault(s => string.Equals(s.Family != null ? s.Family.Name : "", familyName ?? "", StringComparison.OrdinalIgnoreCase)
                && (string.IsNullOrWhiteSpace(typeName) || string.Equals(s.Name, typeName, StringComparison.OrdinalIgnoreCase)));
            if (match == null) throw new ToolFailure(what + " FamilySymbol \"" + familyName + ": " + typeName + "\" not found.");
            symbol = match;
            return true;
        }

        private static CurveLoop PathLoopFromPoints(JArray points, double zFeet, bool closed)
        {
            if (points == null) throw new ToolFailure("Railing path points are missing.");
            var pts = new List<XYZ>();
            foreach (var token in points)
            {
                var p = ToXyz(token);
                var q = new XYZ(p.X, p.Y, zFeet);
                if (pts.Count == 0 || !pts[pts.Count - 1].IsAlmostEqualTo(q, 1e-5))
                    pts.Add(q);
            }
            if (closed && pts.Count > 1 && pts[0].IsAlmostEqualTo(pts[pts.Count - 1], 1e-5))
                pts.RemoveAt(pts.Count - 1);
            if (pts.Count < 2 || (closed && pts.Count < 3))
                throw new ToolFailure(closed ? "A closed railing path requires at least three distinct points." : "An open railing path requires at least two distinct points.");
            var loop = new CurveLoop();
            var count = pts.Count;
            var segmentCount = closed ? count : count - 1;
            for (var i = 0; i < segmentCount; i++)
            {
                var a = pts[i];
                var b = pts[(i + 1) % count];
                if (a.IsAlmostEqualTo(b)) continue;
                loop.Append(Line.CreateBound(a, b));
            }
            var actual = 0;
            foreach (Curve c in loop) actual++;
            if (actual == 0) throw new ToolFailure("Railing path has no valid segments.");
            return loop;
        }

        private RevitWritePlan PrepareCreateRailings(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var items = Objects(args, "items").ToList();
            if (items.Count == 0) throw new ToolFailure("No railings specified (items).");
            var payloadItems = new JArray();
            var lines = new List<string>();
            foreach (var item in items)
            {
                var kind = (Str(item, "kind", "stairs") ?? "stairs").Trim().ToLowerInvariant();
                var type = ResolveType(doc, item, typeof(RailingType), allowDefault: false, typeNameField: "railingTypeName", typeIdField: "railingTypeId", what: "railing type");
                if (kind == "stairs")
                {
                    var stairsId = OptLong(item, "stairsId");
                    if (!stairsId.HasValue) throw new ToolFailure("kind=stairs requires stairsId.");
                    var stairs = doc.GetElement(MakeId(stairsId.Value)) as Stairs;
                    if (stairs == null) throw new ToolFailure("Stairs with id " + stairsId.Value + " not found.");
                    var posText = Str(item, "placement", "Treads") ?? "Treads";
                    RailingPlacementPosition pos;
                    if (!Enum.TryParse(posText, true, out pos)) throw new ToolFailure("Unknown railing placement \"" + posText + "\".");
                    var po = new JObject
                    {
                        ["kind"] = "stairs",
                        ["stairsId"] = IdValue(stairs.Id),
                        ["typeId"] = IdValue(type.Id),
                        ["placement"] = pos.ToString(),
                        ["replaceExisting"] = Bool(item, "replaceExisting", false),
                    };
                    payloadItems.Add(po);
                    lines.Add("Stairs railings on stairs #" + IdValue(stairs.Id) + ": type \"" + (type.Name ?? "") + "\", placement " + pos + (Bool(item, "replaceExisting", false) ? ", replace existing" : ""));
                }
                else if (kind == "path")
                {
                    var path = item["path"] as JArray;
                    if (path == null || path.Count < 2) throw new ToolFailure("kind=path requires path with at least two points (open polyline) or three points for a closed loop.");
                    foreach (var p in path) ToXyz(p);
                    var closed = Bool(item, "closed", false);
                    if (path.Count >= 3)
                    {
                        var first = ToXyz(path[0]);
                        var last = ToXyz(path[path.Count - 1]);
                        if (first.IsAlmostEqualTo(last, 1e-4)) closed = true;
                    }
                    if (closed && path.Count < 3) throw new ToolFailure("A closed railing loop requires at least three points.");
                    var level = ResolveLevel(doc, RequiredStr(item, "level"));
                    payloadItems.Add(new JObject
                    {
                        ["kind"] = "path",
                        ["typeId"] = IdValue(type.Id),
                        ["levelId"] = IdValue(level.Id),
                        ["path"] = path.DeepClone(),
                        ["closed"] = closed,
                    });
                    lines.Add("Path railing on level " + level.Name + ": type \"" + (type.Name ?? "") + "\", " + path.Count + " points (" + (closed ? "closed loop" : "open path") + ")");
                }
                else throw new ToolFailure("kind must be stairs or path.");
            }
            return Plan("Create railings: " + payloadItems.Count, lines.Take(20), new JObject { ["items"] = payloadItems });
        }

        private JObject ApplyCreateRailings(UIApplication app, JObject payload)
        {
            var doc = RequireDoc(app);
            var items = payload["items"] as JArray ?? new JArray();
            var rows = new JArray();
            var problems = new JArray();
            var allCreated = new JArray();
            var warnings = new List<string>();
            int totalCreated = 0;
            foreach (JObject item in items)
            {
                var kind = (string)item["kind"];
                var row = new JObject { ["kind"] = kind };
                try
                {
                    if (kind == "stairs")
                    {
                        var stairsId = MakeId((long)item["stairsId"]);
                        var typeId = MakeId((long)item["typeId"]);
                        RailingPlacementPosition pos;
                        if (!Enum.TryParse((string)item["placement"], true, out pos)) pos = RailingPlacementPosition.Treads;
                        var replace = item["replaceExisting"] != null && (bool)item["replaceExisting"];
                        int removed = 0;
                        var createdIdsList = new List<ElementId>();
                        List<string> txWarnings;
                        InTransaction(doc, "RevitIntelligentChat: create stairs railings", () =>
                        {
                            var stairs = doc.GetElement(stairsId) as Stairs;
                            if (stairs == null) throw new ToolFailure("Stairs not found.");
                            if (replace)
                            {
                                var ids = new HashSet<long>();
                                try { foreach (var rid in stairs.GetAssociatedRailings()) ids.Add(IdValue(rid)); } catch (Exception) { }
                                foreach (Railing rr in new FilteredElementCollector(doc).OfClass(typeof(Railing)).Cast<Railing>())
                                {
                                    try { if (rr.HasHost && IdValue(rr.HostId) == IdValue(stairsId)) ids.Add(IdValue(rr.Id)); } catch (Exception) { }
                                }
                                foreach (var id in ids.ToList())
                                {
                                    var el = doc.GetElement(MakeId(id));
                                    if (el != null) { doc.Delete(MakeId(id)); removed++; }
                                }
                            }
                            var created = Railing.Create(doc, stairsId, typeId, pos);
                            if (created == null || created.Count == 0) throw new ToolFailure("Revit did not create railings on stairs #" + IdValue(stairsId) + ".");
                            createdIdsList.AddRange(created);
                            row["createdIds"] = new JArray(created.Select(IdValue));
                            row["count"] = created.Count;
                            foreach (var id in created) allCreated.Add(IdValue(id));
                            totalCreated += created.Count;
                            return 0;
                        }, out txWarnings);
                        if (txWarnings != null) warnings.AddRange(txWarnings);
                        var createdInfos = new JArray();
                        foreach (var cid in createdIdsList)
                        {
                            var rr = doc.GetElement(cid) as Railing;
                            if (rr == null) continue;
                            var info = new JObject { ["id"] = IdValue(rr.Id), ["flipped"] = rr.Flipped, ["hasHost"] = SafeBool(() => rr.HasHost), ["hostId"] = SafeLong(() => IdValue(rr.HostId)) };
                            var pathArr = new JArray();
                            try { foreach (Curve c in rr.GetPath()) pathArr.Add(new JObject { ["k"] = c is Line ? "L" : c.GetType().Name, ["a"] = PointJson(c.GetEndPoint(0)), ["b"] = PointJson(c.GetEndPoint(1)) }); } catch (Exception) { }
                            info["path"] = pathArr;
                            createdInfos.Add(info);
                        }
                        row["created"] = createdInfos;
                        row["stairsId"] = IdValue(stairsId);
                        row["removed"] = removed;
                        row["ok"] = true;
                    }
                    else
                    {
                        var typeId = MakeId((long)item["typeId"]);
                        var level = doc.GetElement(MakeId((long)item["levelId"])) as Level;
                        if (level == null) throw new ToolFailure("Level not found.");
                        var path = item["path"] as JArray;
                        var closed = item["closed"] != null && (bool)item["closed"];
                        long createdId = 0;
                        List<string> txWarnings;
                        InTransaction(doc, "RevitIntelligentChat: create path railing", () =>
                        {
                            var loop = PathLoopFromPoints(path, level.Elevation, closed);
                            var created = Railing.Create(doc, loop, typeId, level.Id);
                            if (created == null) throw new ToolFailure("Revit did not create the path railing.");
                            createdId = IdValue(created.Id);
                            return 0;
                        }, out txWarnings);
                        if (txWarnings != null) warnings.AddRange(txWarnings);
                        row["createdIds"] = new JArray(createdId);
                        row["count"] = 1;
                        row["closed"] = closed;
                        row["levelId"] = IdValue(level.Id);
                        row["ok"] = true;
                        allCreated.Add(createdId);
                        totalCreated++;
                    }
                }
                catch (Exception ex)
                {
                    row["ok"] = false;
                    row["reason"] = ex.Message;
                    problems.Add(new JObject { ["kind"] = kind, ["reason"] = ex.Message });
                }
                rows.Add(row);
            }
            var result = new JObject
            {
                ["applied"] = totalCreated > 0,
                ["createdCount"] = totalCreated,
                ["createdIds"] = allCreated,
                ["items"] = rows,
            };
            if (problems.Count > 0) result["problems"] = new JArray(problems.Take(50));
            AddWarnings(result, warnings);
            return result;
        }

        private RevitWritePlan PrepareConfigureRailingType(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var items = Objects(args, "types").ToList();
            if (items.Count == 0) throw new ToolFailure("No railing types specified (types).");
            var payloadItems = new JArray();
            var lines = new List<string>();
            foreach (var item in items)
            {
                var id = OptLong(item, "typeId");
                RailingType type = null;
                if (id.HasValue) type = doc.GetElement(MakeId(id.Value)) as RailingType;
                else
                {
                    var name = Str(item, "typeName");
                    if (!string.IsNullOrWhiteSpace(name))
                        type = new FilteredElementCollector(doc).OfClass(typeof(RailingType)).Cast<RailingType>().FirstOrDefault(t => string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase));
                }
                if (type == null) throw new ToolFailure("RailingType not found (typeId or typeName).");
                payloadItems.Add(new JObject { ["typeId"] = IdValue(type.Id), ["spec"] = item.DeepClone() });
                lines.Add("Configure RailingType \"" + (type.Name ?? "") + "\" (#" + IdValue(type.Id) + ")");
            }
            return Plan("Configure railing types: " + payloadItems.Count, lines.Take(20), new JObject { ["types"] = payloadItems });
        }

        private static void ApplyBalusterInfoSpec(Document doc, BalusterInfo info, JObject spec, string context, long typeId, List<JObject> problems)
        {
            if (info == null || spec == null) return;
            Action<Action> attempt = action =>
            {
                try { action(); }
                catch (Exception ex) { problems.Add(new JObject { ["typeId"] = typeId, ["context"] = context, ["reason"] = ex.Message }); }
            };
            attempt(() =>
            {
                FamilySymbol symbol;
                if (TryResolveFamilySymbolRef(doc, spec, "familySymbolId", "familyName", "typeName", context, out symbol))
                    info.BalusterFamilyId = symbol != null ? symbol.Id : ElementId.InvalidElementId;
            });
            if (spec["name"] != null) attempt(() => info.Name = (string)spec["name"]);
            if (spec["distanceFromPreviousOrSpace"] != null) attempt(() => info.DistanceFromPreviousOrSpace = FromMm((double)spec["distanceFromPreviousOrSpace"]));
            if (spec["offset"] != null) attempt(() => info.Offset = FromMm((double)spec["offset"]));
            if (spec["topOffset"] != null) attempt(() => info.TopOffset = FromMm((double)spec["topOffset"]));
            if (spec["baseOffset"] != null) attempt(() => info.BaseOffset = FromMm((double)spec["baseOffset"]));
            if (spec["baseReferenceName"] != null) attempt(() => info.BaseReferenceName = (string)spec["baseReferenceName"]);
            if (spec["topReferenceName"] != null) attempt(() => info.TopReferenceName = (string)spec["topReferenceName"]);
        }

        private JObject ApplyConfigureRailingType(UIApplication app, JObject payload)
        {
            var doc = RequireDoc(app);
            var items = payload["types"] as JArray ?? new JArray();
            var updated = new JArray();
            var problems = new JArray();
            var warnings = new List<string>();
            InTransaction(doc, "RevitIntelligentChat: configure railing types", () =>
            {
                foreach (JObject wrap in items)
                {
                    long typeId = (long)wrap["typeId"];
                    var type = doc.GetElement(MakeId(typeId)) as RailingType;
                    if (type == null) { problems.Add(new JObject { ["typeId"] = typeId, ["reason"] = "RailingType not found" }); continue; }
                    var spec = wrap["spec"] as JObject ?? new JObject();
                    var typeProblems = new List<JObject>();
                    Action<Action> attempt = action =>
                    {
                        try { action(); }
                        catch (Exception ex) { typeProblems.Add(new JObject { ["typeId"] = typeId, ["reason"] = ex.Message }); }
                    };
                    // top rail / handrails
                    attempt(() =>
                    {
                        bool specified;
                        var topId = ResolveOptionalTypeId(doc, typeof(TopRailType), spec, "topRailTypeId", "topRailTypeName", "TopRailType", out specified);
                        if (specified) type.TopRailType = topId;
                    });
                    if (spec["topRailHeight"] != null) attempt(() => type.TopRailHeight = FromMm((double)spec["topRailHeight"]));
                    attempt(() =>
                    {
                        bool specified;
                        var id = ResolveOptionalTypeId(doc, typeof(HandRailType), spec, "primaryHandrailTypeId", "primaryHandrailTypeName", "HandRailType", out specified);
                        if (specified) type.PrimaryHandrailType = id;
                    });
                    attempt(() =>
                    {
                        bool specified;
                        var id = ResolveOptionalTypeId(doc, typeof(HandRailType), spec, "secondaryHandrailTypeId", "secondaryHandrailTypeName", "HandRailType", out specified);
                        if (specified) type.SecondaryHandrailType = id;
                    });
                    if (spec["primaryHandrailPosition"] != null) attempt(() => type.PrimaryHandRailPosition = (HandRailPosition)Enum.Parse(typeof(HandRailPosition), (string)spec["primaryHandrailPosition"], true));
                    if (spec["secondaryHandrailPosition"] != null) attempt(() => type.SecondaryHandRailPosition = (HandRailPosition)Enum.Parse(typeof(HandRailPosition), (string)spec["secondaryHandrailPosition"], true));

                    // rail structure
                    var railsSpec = spec["railStructure"] as JArray;
                    if (railsSpec != null)
                    {
                        attempt(() =>
                        {
                            var rs = type.RailStructure;
                            for (int i = rs.GetNonContinuousRailCount() - 1; i >= 0; i--) rs.RemoveNonContinuousRail(i);
                            for (int i = 0; i < railsSpec.Count; i++)
                            {
                                var r = railsSpec[i] as JObject;
                                if (r == null) continue;
                                var name = Str(r, "name") ?? ("Rail " + (i + 1));
                                var heightMm = OptNum(r, "height") ?? 0.0;
                                var offsetMm = OptNum(r, "offset") ?? 0.0;
                                var info = rs.AddNonContinuousRail(name, FromMm(heightMm), FromMm(offsetMm));
                                if (info == null) { typeProblems.Add(new JObject { ["typeId"] = typeId, ["context"] = "railStructure[" + i + "]", ["reason"] = "AddNonContinuousRail returned null" }); continue; }
                                FamilySymbol prof;
                                if (TryResolveFamilySymbolRef(doc, r, "profileId", "profileFamilyName", "profileTypeName", "Rail profile", out prof))
                                    info.ProfileId = prof != null ? prof.Id : ElementId.InvalidElementId;
                                var matId = OptLong(r, "materialId");
                                if (matId.HasValue) info.MaterialId = matId.Value > 0 ? MakeId(matId.Value) : ElementId.InvalidElementId;
                                else if (!string.IsNullOrWhiteSpace(Str(r, "materialName")))
                                {
                                    var mat = new FilteredElementCollector(doc).OfClass(typeof(Material)).Cast<Material>().FirstOrDefault(m => string.Equals(m.Name, Str(r, "materialName"), StringComparison.OrdinalIgnoreCase));
                                    if (mat == null) throw new ToolFailure("Material \"" + Str(r, "materialName") + "\" not found.");
                                    info.MaterialId = mat.Id;
                                }
                            }
                        });
                    }
                    // baluster placement
                    attempt(() =>
                    {
                        var bp = type.BalusterPlacement;
                        if (bp == null) return;
                        if (spec["useBalusterPerTreadOnStairs"] != null) bp.UseBalusterPerTreadOnStairs = (bool)spec["useBalusterPerTreadOnStairs"];
                        if (spec["balusterPerTreadNumber"] != null) bp.BalusterPerTreadNumber = (int)spec["balusterPerTreadNumber"];
                        if (spec["balusterPerTreadFamilySymbolId"] != null || spec["balusterPerTreadFamilyName"] != null || spec["balusterPerTreadTypeName"] != null)
                        {
                            FamilySymbol sym;
                            if (TryResolveFamilySymbolRef(doc, spec, "balusterPerTreadFamilySymbolId", "balusterPerTreadFamilyName", "balusterPerTreadTypeName", "Baluster per tread", out sym))
                                bp.BalusterPerTreadFamilyId = sym != null ? sym.Id : ElementId.InvalidElementId;
                        }
                        var patSpec = spec["balusterPattern"] as JObject;
                        if (patSpec != null)
                        {
                            var pat = bp.BalusterPattern;
                            if (patSpec["patternAngle"] != null) pat.PatternAngle = (double)patSpec["patternAngle"] * Math.PI / 180.0;
                            if (patSpec["endSpace"] != null) pat.EndSpace = FromMm((double)patSpec["endSpace"]);
                            if (patSpec["excessLengthFillSpacing"] != null) pat.ExcessLengthFillSpacing = FromMm((double)patSpec["excessLengthFillSpacing"]);
                            if (patSpec["breakPattern"] != null) pat.BreakPattern = (BreakPatternCondition)Enum.Parse(typeof(BreakPatternCondition), (string)patSpec["breakPattern"], true);
                            if (patSpec["distributionJustification"] != null) pat.DistributionJustification = (PatternJustification)Enum.Parse(typeof(PatternJustification), (string)patSpec["distributionJustification"], true);
                            if (patSpec["excessLengthFillBalusterSymbolId"] != null || patSpec["excessLengthFillBalusterFamilyName"] != null || patSpec["excessLengthFillBalusterTypeName"] != null)
                            {
                                FamilySymbol sym;
                                if (TryResolveFamilySymbolRef(doc, patSpec, "excessLengthFillBalusterSymbolId", "excessLengthFillBalusterFamilyName", "excessLengthFillBalusterTypeName", "Excess length fill baluster", out sym))
                                    pat.ExcessLengthFillBalusterId = sym != null ? sym.Id : ElementId.InvalidElementId;
                            }
                            var balSpecs = patSpec["balusters"] as JArray;
                            if (balSpecs != null)
                            {
                                int desired = balSpecs.Count;
                                int current = pat.GetBalusterCount();
                                while (current > desired) { pat.RemoveBaluster(current - 1); current = pat.GetBalusterCount(); }
                                while (current < desired)
                                {
                                    if (current == 0) { typeProblems.Add(new JObject { ["typeId"] = typeId, ["reason"] = "Baluster pattern has no baluster to duplicate for adding new entries." }); break; }
                                    pat.DuplicateBaluster(current - 1);
                                    current = pat.GetBalusterCount();
                                }
                                for (int i = 0; i < desired && i < pat.GetBalusterCount(); i++)
                                    ApplyBalusterInfoSpec(doc, pat.GetBaluster(i), balSpecs[i] as JObject, "balusterPattern.balusters[" + i + "]", typeId, typeProblems);
                            }
                        }
                        var postSpec = spec["postPattern"] as JObject;
                        if (postSpec != null)
                        {
                            var post = bp.PostPattern;
                            if (post != null)
                            {
                                if (postSpec["cornerPostAngle"] != null) post.CornerPostAngle = (double)postSpec["cornerPostAngle"] * Math.PI / 180.0;
                                if (postSpec["cornerPostCondition"] != null) post.CornerPostCondition = (BreakCornerCondition)Enum.Parse(typeof(BreakCornerCondition), (string)postSpec["cornerPostCondition"], true);
                                ApplyBalusterInfoSpec(doc, post.StartPost, postSpec["startPost"] as JObject, "postPattern.startPost", typeId, typeProblems);
                                ApplyBalusterInfoSpec(doc, post.EndPost, postSpec["endPost"] as JObject, "postPattern.endPost", typeId, typeProblems);
                                ApplyBalusterInfoSpec(doc, post.CornerPost, postSpec["cornerPost"] as JObject, "postPattern.cornerPost", typeId, typeProblems);
                            }
                        }
                    });

                    foreach (var p in typeProblems) problems.Add(p);
                    updated.Add(new JObject { ["typeId"] = typeId, ["name"] = type.Name ?? "", ["problems"] = typeProblems.Count });
                }
                return 0;
            }, out warnings);
            var result = new JObject { ["applied"] = updated.Count > 0, ["updated"] = updated };
            if (problems.Count > 0) result["problems"] = new JArray(problems.Take(100));
            AddWarnings(result, warnings);
            return result;
        }

        private RevitWritePlan PrepareCreateStairsPaths(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var items = Objects(args, "items").ToList();
            if (items.Count == 0) throw new ToolFailure("No stairs paths specified (items).");
            var payloadItems = new JArray();
            var lines = new List<string>();
            foreach (var item in items)
            {
                var stairsId = OptLong(item, "stairsId");
                if (!stairsId.HasValue) throw new ToolFailure("Every item requires stairsId.");
                var stairs = doc.GetElement(MakeId(stairsId.Value)) as Stairs;
                if (stairs == null) throw new ToolFailure("Stairs with id " + stairsId.Value + " not found.");
                ViewPlan view = null;
                var viewId = OptLong(item, "planViewId");
                if (viewId.HasValue) view = doc.GetElement(MakeId(viewId.Value)) as ViewPlan;
                else
                {
                    var vname = Str(item, "planViewName");
                    if (!string.IsNullOrWhiteSpace(vname))
                    {
                        var matches = new FilteredElementCollector(doc).OfClass(typeof(ViewPlan)).Cast<ViewPlan>()
                            .Where(v => !v.IsTemplate && v.ViewType == ViewType.FloorPlan && string.Equals(v.Name, vname, StringComparison.OrdinalIgnoreCase)).ToList();
                        if (matches.Count == 1) view = matches[0];
                        else if (matches.Count > 1) throw new ToolFailure("FloorPlan view name \"" + vname + "\" is ambiguous.");
                    }
                }
                if (view == null || view.IsTemplate || view.ViewType != ViewType.FloorPlan)
                    throw new ToolFailure("planViewId or planViewName must reference a non-template FloorPlan view.");
                StairsPathType type;
                if (item["typeId"] != null || !string.IsNullOrWhiteSpace(Str(item, "typeName")))
                    type = ResolveType(doc, item, typeof(StairsPathType), allowDefault: false, what: "stairs path type") as StairsPathType;
                else
                    type = new FilteredElementCollector(doc).OfClass(typeof(StairsPathType)).Cast<StairsPathType>()
                        .OrderBy(t => FamilyName(doc, t) == "Fixed Up Direction" ? 0 : 1).ThenBy(t => IdValue(t.Id)).FirstOrDefault();
                if (type == null) throw new ToolFailure("No StairsPathType found in the model.");
                var entry = new JObject
                {
                    ["stairsId"] = IdValue(stairs.Id),
                    ["planViewId"] = IdValue(view.Id),
                    ["typeId"] = IdValue(type.Id),
                    ["viewName"] = view.Name ?? "",
                };
                if (item["upText"] != null) entry["upText"] = (string)item["upText"];
                if (item["downText"] != null) entry["downText"] = (string)item["downText"];
                if (item["showUpText"] != null) entry["showUpText"] = (bool)item["showUpText"];
                if (item["showDownText"] != null) entry["showDownText"] = (bool)item["showDownText"];
                if (item["upTextOffset"] != null) entry["upTextOffset"] = PointJson(ToXyz(item["upTextOffset"]));
                if (item["downTextOffset"] != null) entry["downTextOffset"] = PointJson(ToXyz(item["downTextOffset"]));
                if (item["pathOffset"] != null) entry["pathOffset"] = (double)item["pathOffset"];
                if (item["textOrientation"] != null)
                {
                    StairsTextOrientation orient;
                    if (!Enum.TryParse((string)item["textOrientation"], true, out orient)) throw new ToolFailure("Unknown textOrientation \"" + (string)item["textOrientation"] + "\".");
                    entry["textOrientation"] = orient.ToString();
                }
                payloadItems.Add(entry);
                lines.Add("StairsPath on stairs #" + IdValue(stairs.Id) + " in view '" + (view.Name ?? "") + "'" + (item["upText"] != null ? ", up '" + (string)item["upText"] + "'" : ""));
            }
            return Plan("Create stairs paths: " + payloadItems.Count, lines.Take(20), new JObject { ["items"] = payloadItems });
        }

        private JObject ApplyCreateStairsPaths(UIApplication app, JObject payload)
        {
            var doc = RequireDoc(app);
            var items = payload["items"] as JArray ?? new JArray();
            var created = new JArray();
            var problems = new JArray();
            var warnings = new List<string>();
            int createdCount = 0;
            foreach (JObject item in items)
            {
                try
                {
                    long createdId = 0;
                    List<string> txWarnings;
                    InTransaction(doc, "RevitIntelligentChat: create stairs path", () =>
                    {
                        var stairsId = MakeId((long)item["stairsId"]);
                        var viewId = MakeId((long)item["planViewId"]);
                        var typeId = MakeId((long)item["typeId"]);
                        var path = StairsPath.Create(doc, new LinkElementId(stairsId), typeId, viewId);
                        if (path == null) throw new ToolFailure("Revit did not create the StairsPath.");
                        Action<string, Action> applyProp = (name, act) => { try { act(); } catch (Exception ex) { throw new ToolFailure("cannot set " + name + ": " + ex.Message); } };
                        var wantUp = item["showUpText"] != null ? (bool)item["showUpText"] : true;
                        var wantDown = item["showDownText"] != null ? (bool)item["showDownText"] : true;
                        if (item["showUpText"] != null) applyProp("ShowUpText=true", () => path.ShowUpText = true);
                        if (item["showDownText"] != null) applyProp("ShowDownText=true", () => path.ShowDownText = true);
                        if (item["upText"] != null) applyProp("UpText", () => path.UpText = (string)item["upText"]);
                        if (item["downText"] != null) applyProp("DownText", () => path.DownText = (string)item["downText"]);
                        if (item["showUpText"] != null)
                        {
                            try { path.ShowUpText = wantUp; }
                            catch (Exception)
                            {
                                if (wantUp) throw;
                                applyProp("UpText clear", () => path.UpText = "");
                                applyProp("ShowUpText=false", () => path.ShowUpText = false);
                            }
                        }
                        if (item["showDownText"] != null) applyProp("ShowDownText", () => path.ShowDownText = wantDown);
                        if (item["upTextOffset"] != null)
                        {
                            var off = ToXyz(item["upTextOffset"]);
                            if (wantUp && off.GetLength() > 1e-9) applyProp("UpTextOffset", () => path.UpTextOffset = off);
                        }
                        if (item["downTextOffset"] != null)
                        {
                            var off = ToXyz(item["downTextOffset"]);
                            if (wantDown && off.GetLength() > 1e-9) applyProp("DownTextOffset", () => path.DownTextOffset = off);
                        }
                        if (item["pathOffset"] != null && Math.Abs((double)item["pathOffset"]) > 1e-9) applyProp("StairsPathOffset", () => path.StairsPathOffset = FromMm((double)item["pathOffset"]));
                        if (item["textOrientation"] != null) applyProp("TextOrientation", () => path.TextOrientation = (StairsTextOrientation)Enum.Parse(typeof(StairsTextOrientation), (string)item["textOrientation"], true));
                        createdId = IdValue(path.Id);
                        return 0;
                    }, out txWarnings);
                    if (txWarnings != null) warnings.AddRange(txWarnings);
                    created.Add(new JObject { ["id"] = createdId, ["stairsId"] = item["stairsId"].DeepClone(), ["planViewId"] = item["planViewId"].DeepClone(), ["viewName"] = item["viewName"] != null ? item["viewName"].DeepClone() : "" });
                    createdCount++;
                }
                catch (Exception ex)
                {
                    problems.Add(new JObject { ["stairsId"] = item["stairsId"], ["planViewId"] = item["planViewId"], ["reason"] = ex.Message });
                }
            }
            var result = new JObject { ["applied"] = createdCount > 0, ["createdCount"] = createdCount, ["created"] = created };
            if (problems.Count > 0) result["problems"] = new JArray(problems.Take(50));
            AddWarnings(result, warnings);
            return result;
        }
    }
}
