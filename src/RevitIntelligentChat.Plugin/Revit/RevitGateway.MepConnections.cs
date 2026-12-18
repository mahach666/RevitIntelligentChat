using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Newtonsoft.Json.Linq;
using NetIntelligentChat.Core.Tools;
using RevitIntelligentChat.Core.Revit;
using static RevitIntelligentChat.Plugin.Revit.RevitHelpers;

namespace RevitIntelligentChat.Plugin.Revit
{
    internal sealed partial class RevitGateway
    {
        private RevitWritePlan PrepareManageMepConnections(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var action = (RequiredStr(args, "action") ?? "").Trim().ToLowerInvariant();
            if (action != "connect" && action != "disconnect")
                throw new ToolFailure("action must be connect or disconnect.");
            var pairs = Objects(args, "pairs").ToList();
            if (pairs.Count == 0)
                throw new ToolFailure("pairs array is empty.");
            var payloadPairs = new JArray();
            var lines = new List<string>();
            foreach (var item in pairs)
            {
                var id = OptLong(item, "elementId");
                var otherId = OptLong(item, "otherElementId");
                var connId = OptLong(item, "connectorId");
                var otherConnId = OptLong(item, "otherConnectorId");
                if (!id.HasValue || !otherId.HasValue || !connId.HasValue || !otherConnId.HasValue)
                    throw new ToolFailure("Each pair requires elementId, connectorId, otherElementId and otherConnectorId.");
                if (id.Value == otherId.Value && connId.Value == otherConnId.Value)
                    throw new ToolFailure("A connector cannot be paired with itself.");
                if (doc.GetElement(MakeId(id.Value)) == null)
                    throw new ToolFailure("Element " + id.Value + " was not found.");
                if (doc.GetElement(MakeId(otherId.Value)) == null)
                    throw new ToolFailure("Element " + otherId.Value + " was not found.");
                var ca = FindConnectorById(doc, id.Value, (int)connId.Value);
                if (ca == null)
                    throw new ToolFailure("Connector " + connId.Value + " was not found on element " + id.Value + ".");
                var cb = FindConnectorById(doc, otherId.Value, (int)otherConnId.Value);
                if (cb == null)
                    throw new ToolFailure("Connector " + otherConnId.Value + " was not found on element " + otherId.Value + ".");
                if (ca.Domain != cb.Domain)
                    throw new ToolFailure("Connectors #" + id.Value + ":" + connId.Value + " and #" + otherId.Value + ":" + otherConnId.Value + " belong to different domains (" + ca.Domain + " vs " + cb.Domain + ").");
                payloadPairs.Add(new JObject
                {
                    ["elementId"] = id.Value,
                    ["connectorId"] = connId.Value,
                    ["otherElementId"] = otherId.Value,
                    ["otherConnectorId"] = otherConnId.Value,
                });
                if (lines.Count < 20)
                    lines.Add((action == "connect" ? "Connect" : "Disconnect") + " #" + id.Value + ":" + connId.Value + " <-> #" + otherId.Value + ":" + otherConnId.Value);
            }
            if (pairs.Count > 20) lines.Add("... and " + (pairs.Count - 20) + " more pairs");
            return Plan((action == "connect" ? "Connect" : "Disconnect") + " MEP connector pairs: " + payloadPairs.Count, lines, new JObject
            {
                ["action"] = action,
                ["pairs"] = payloadPairs,
            });
        }

        private JObject ApplyManageMepConnections(UIApplication app, JObject payload)
        {
            var doc = RequireDoc(app);
            var action = (string)payload["action"] ?? "connect";
            var pairs = ((payload["pairs"] as JArray) ?? new JArray()).Cast<JObject>().ToList();
            var problems = new JArray();
            var allWarnings = new List<string>();
            int changed = 0, skipped = 0;
            Action<int, int> processRange = null;
            processRange = (lo, hi) =>
            {
                if (lo >= hi) return;
                var col = new RevitFailureCollector();
                int localChanged = 0, localSkipped = 0;
                var localProblems = new JArray();
                var bodyError = "";
                var status = TransactionStatus.Uninitialized;
                using (var tx = new Transaction(doc, action == "connect" ? "RevitIntelligentChat: connect MEP connectors" : "RevitIntelligentChat: disconnect MEP connectors"))
                {
                    var options = tx.GetFailureHandlingOptions();
                    options.SetFailuresPreprocessor(col);
                    try { options.SetForcedModalHandling(false); } catch (Exception) { }
                    try { options.SetClearAfterRollback(true); } catch (Exception) { }
                    try { options.SetDelayedMiniWarnings(false); } catch (Exception) { }
                    tx.SetFailureHandlingOptions(options);
                    tx.Start();
                    try
                    {
                        for (var k = lo; k < hi; k++)
                        {
                            var pair = pairs[k];
                            var id = (long)pair["elementId"]; var cid = (int)pair["connectorId"];
                            var oid = (long)pair["otherElementId"]; var ocid = (int)pair["otherConnectorId"];
                            var ca = FindConnectorById(doc, id, cid);
                            var cb = FindConnectorById(doc, oid, ocid);
                            if (ca == null || cb == null)
                            {
                                localProblems.Add(new JObject { ["elementId"] = id, ["connectorId"] = cid, ["otherElementId"] = oid, ["otherConnectorId"] = ocid, ["reason"] = "connector is no longer available" });
                                continue;
                            }
                            if (action == "connect")
                            {
                                if (ca.IsConnected && cb.IsConnected && ca.IsConnectedTo(cb)) { localSkipped++; continue; }
                                if (ca.IsConnected || cb.IsConnected)
                                {
                                    localProblems.Add(new JObject { ["elementId"] = id, ["connectorId"] = cid, ["otherElementId"] = oid, ["otherConnectorId"] = ocid, ["reason"] = "connector is already connected to another connector" });
                                    continue;
                                }
                                ca.ConnectTo(cb);
                                if (!ca.IsConnected || !cb.IsConnected || !ca.IsConnectedTo(cb))
                                    throw new ToolFailure("ConnectTo did not connect both connectors (" + id + ":" + cid + " <-> " + oid + ":" + ocid + ")");
                                localChanged++;
                            }
                            else
                            {
                                if (!ca.IsConnectedTo(cb) && !cb.IsConnectedTo(ca)) { localSkipped++; continue; }
                                ca.DisconnectFrom(cb);
                                if (ca.IsConnectedTo(cb) || cb.IsConnectedTo(ca))
                                    throw new ToolFailure("DisconnectFrom did not break the connection (" + id + ":" + cid + " <-> " + oid + ":" + ocid + ")");
                                localChanged++;
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        bodyError = ex.Message;
                    }
                    if (bodyError.Length > 0)
                    {
                        try { if (tx.GetStatus() == TransactionStatus.Started) tx.RollBack(); } catch (Exception) { }
                        status = TransactionStatus.RolledBack;
                        col.Errors.Add("EX: " + bodyError);
                    }
                    else
                    {
                        try { status = tx.GetStatus() == TransactionStatus.Started ? tx.Commit() : tx.GetStatus(); }
                        catch (Exception ex) { col.Errors.Add("COMMIT: " + ex.Message); status = tx.GetStatus(); }
                        if (tx.GetStatus() == TransactionStatus.Started || tx.GetStatus() == TransactionStatus.Pending)
                        {
                            try { tx.RollBack(); } catch (Exception) { }
                            if (status != TransactionStatus.Committed) status = TransactionStatus.RolledBack;
                        }
                    }
                }
                if (status == TransactionStatus.Committed)
                {
                    changed += localChanged;
                    skipped += localSkipped;
                    foreach (JObject p in localProblems) if (problems.Count < 300) problems.Add(p);
                    if (allWarnings.Count < 50)
                        foreach (var w in col.Warnings.Take(5)) if (!allWarnings.Contains(w)) allWarnings.Add(w);
                    return;
                }
                if (hi - lo <= 1)
                {
                    if (problems.Count < 300)
                    {
                        var pair = pairs[lo];
                        var reason = col.Errors.Count > 0 ? string.Join("; ", col.Errors.Take(2)) : ("transaction rolled back (" + status + ")");
                        problems.Add(new JObject
                        {
                            ["elementId"] = (long)pair["elementId"],
                            ["connectorId"] = (int)pair["connectorId"],
                            ["otherElementId"] = (long)pair["otherElementId"],
                            ["otherConnectorId"] = (int)pair["otherConnectorId"],
                            ["reason"] = (action == "connect" ? "connection rejected by Revit: " : "disconnect rejected by Revit: ") + reason,
                        });
                    }
                    return;
                }
                var mid = lo + (hi - lo) / 2;
                processRange(lo, mid);
                processRange(mid, hi);
            };
            const int batchSize = 500;
            for (var start = 0; start < pairs.Count; start += batchSize)
                processRange(start, Math.Min(start + batchSize, pairs.Count));
            var result = new JObject
            {
                ["applied"] = changed > 0,
                ["action"] = action,
                ["requested"] = pairs.Count,
                ["skipped"] = skipped,
            };
            result[action == "connect" ? "connected" : "disconnected"] = changed;
            if (problems.Count > 0) result["problems"] = problems;
            AddWarnings(result, allWarnings);
            return result;
        }

        // ---- bridge_mep_connectors ----

        private RevitWritePlan PrepareBridgeMepConnectors(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var items = Objects(args, "items").ToList();
            if (items.Count == 0)
                throw new ToolFailure("items array is empty.");
            var payloadItems = new JArray();
            var lines = new List<string>();
            foreach (var item in items)
            {
                var pipeId = OptLong(item, "pipeId");
                var startId = OptLong(item, "startElementId");
                var startConn = OptLong(item, "startConnectorId");
                var endId = OptLong(item, "endElementId");
                var endConn = OptLong(item, "endConnectorId");
                if (!pipeId.HasValue || !startId.HasValue || !startConn.HasValue || !endId.HasValue || !endConn.HasValue)
                    throw new ToolFailure("Each item requires pipeId, startElementId, startConnectorId, endElementId and endConnectorId.");
                var oldPipe = doc.GetElement(MakeId(pipeId.Value)) as Autodesk.Revit.DB.Plumbing.Pipe;
                if (oldPipe == null)
                    throw new ToolFailure("Element " + pipeId.Value + " is not a Pipe.");
                var ca = FindConnectorById(doc, startId.Value, (int)startConn.Value);
                if (ca == null) throw new ToolFailure("Connector " + startConn.Value + " was not found on element " + startId.Value + ".");
                var cb = FindConnectorById(doc, endId.Value, (int)endConn.Value);
                if (cb == null) throw new ToolFailure("Connector " + endConn.Value + " was not found on element " + endId.Value + ".");
                if (ca.Domain != cb.Domain)
                    throw new ToolFailure("Start and end connectors belong to different domains (" + ca.Domain + " vs " + cb.Domain + ").");
                payloadItems.Add(new JObject
                {
                    ["pipeId"] = pipeId.Value,
                    ["startElementId"] = startId.Value,
                    ["startConnectorId"] = startConn.Value,
                    ["endElementId"] = endId.Value,
                    ["endConnectorId"] = endConn.Value,
                });
                if (lines.Count < 20)
                    lines.Add("Replace pipe #" + pipeId.Value + " between #" + startId.Value + ":" + startConn.Value + " and #" + endId.Value + ":" + endConn.Value);
            }
            if (items.Count > 20) lines.Add("... and " + (items.Count - 20) + " more pipes");
            return Plan("Recreate MEP pipes between connectors: " + payloadItems.Count, lines, new JObject { ["items"] = payloadItems });
        }

        private JObject ApplyBridgeMepConnectors(UIApplication app, JObject payload)
        {
            var doc = RequireDoc(app);
            var items = ((payload["items"] as JArray) ?? new JArray()).Cast<JObject>().ToList();
            var bridged = 0;
            var created = new JArray();
            var problems = new JArray();
            var allWarnings = new List<string>();
            foreach (var item in items)
            {
                var pipeId = (long)item["pipeId"];
                var startId = (long)item["startElementId"];
                var startConn = (int)item["startConnectorId"];
                var endId = (long)item["endElementId"];
                var endConn = (int)item["endConnectorId"];
                JObject entry = null;
                try
                {
                    List<string> warnings = null;
                    InTransaction(doc, "RevitIntelligentChat: bridge MEP pipe", () =>
                    {
                        var oldPipe = doc.GetElement(MakeId(pipeId)) as Autodesk.Revit.DB.Plumbing.Pipe;
                        if (oldPipe == null) throw new ToolFailure("Pipe " + pipeId + " was not found.");
                        var typeId = oldPipe.GetTypeId();
                        var levelId = oldPipe.ReferenceLevel != null ? oldPipe.ReferenceLevel.Id : ElementId.InvalidElementId;
                        if (levelId == null || levelId == ElementId.InvalidElementId)
                            throw new ToolFailure("Pipe " + pipeId + " has no reference level.");
                        doc.Delete(oldPipe.Id);
                        var ca = FindConnectorById(doc, startId, startConn);
                        var cb = FindConnectorById(doc, endId, endConn);
                        if (ca == null || cb == null) throw new ToolFailure("Start or end connector is no longer available.");
                        if (ca.IsConnected || cb.IsConnected) throw new ToolFailure("Start and end connectors must be open after removing pipe " + pipeId + ".");
                        if (ca.Domain != cb.Domain) throw new ToolFailure("Start and end connectors belong to different domains.");
                        var newPipe = Autodesk.Revit.DB.Plumbing.Pipe.Create(doc, typeId, levelId, ca, cb);
                        if (newPipe == null) throw new ToolFailure("Revit did not create the replacement pipe.");
                        doc.Regenerate();
                        var ca2 = FindConnectorById(doc, startId, startConn);
                        var cb2 = FindConnectorById(doc, endId, endConn);
                        if (ca2 == null || cb2 == null || !ca2.IsConnected || !cb2.IsConnected)
                            throw new ToolFailure("Pipe " + IdValue(newPipe.Id) + " was created but not connected to both connectors.");
                        var length = newPipe.Location is LocationCurve lc && lc.Curve != null ? Math.Round(lc.Curve.Length * 304.8, 3) : 0.0;
                        entry = new JObject
                        {
                            ["oldPipeId"] = pipeId,
                            ["newPipeId"] = IdValue(newPipe.Id),
                            ["lengthMm"] = length,
                        };
                        return 0;
                    }, out warnings, deleteAllWarnings: true);
                    if (warnings != null)
                        foreach (var w in warnings.Take(10)) if (allWarnings.Count < 50 && !allWarnings.Contains(w)) allWarnings.Add(w);
                    if (entry != null)
                    {
                        bridged++;
                        created.Add(entry);
                    }
                }
                catch (Exception ex)
                {
                    problems.Add(new JObject { ["pipeId"] = pipeId, ["reason"] = ex.Message });
                }
            }
            var result = new JObject
            {
                ["applied"] = bridged > 0,
                ["requested"] = items.Count,
                ["bridged"] = bridged,
                ["items"] = created,
            };
            if (problems.Count > 0) result["problems"] = problems;
            AddWarnings(result, allWarnings);
            return result;
        }

        // ---- manage_flex_pipe_types ----

        private RevitWritePlan PrepareManageFlexPipeTypes(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var action = (RequiredStr(args, "action") ?? "").Trim().ToLowerInvariant();
            if (action != "ensure" && action != "delete")
                throw new ToolFailure("action must be ensure or delete.");
            var types = new FilteredElementCollector(doc).OfClass(typeof(Autodesk.Revit.DB.Plumbing.FlexPipeType)).Cast<Autodesk.Revit.DB.Plumbing.FlexPipeType>().ToList();
            if (action == "ensure")
            {
                var names = Strings(args, "names").Select(n => (n ?? "").Trim()).Where(n => n.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                if (names.Count == 0) throw new ToolFailure("names is required for ensure.");
                if (types.Count == 0) throw new ToolFailure("The document has no FlexPipeType to duplicate.");
                var existing = new HashSet<string>(types.Select(t => t.Name ?? ""), StringComparer.OrdinalIgnoreCase);
                var missing = names.Where(n => !existing.Contains(n)).ToList();
                var lines = new List<string>
                {
                    "FlexPipeType definitions: " + types.Count + "; requested names: " + names.Count + "; missing: " + missing.Count,
                };
                foreach (var n in names.Take(20)) lines.Add((existing.Contains(n) ? "exists: " : "create: ") + n);
                return Plan("Ensure FlexPipeType definitions: " + missing.Count + " to create", lines, new JObject { ["action"] = "ensure", ["names"] = new JArray(names.Cast<object>().ToArray()) }, missing.Count == 0 ? "All requested FlexPipeType names already exist." : null);
            }
            Autodesk.Revit.DB.Plumbing.FlexPipeType selected = null;
            var typeId = OptLong(args, "typeId");
            var typeName = (Str(args, "typeName") ?? "").Trim();
            if (typeId.HasValue) selected = doc.GetElement(MakeId(typeId.Value)) as Autodesk.Revit.DB.Plumbing.FlexPipeType;
            else if (typeName.Length > 0) selected = types.FirstOrDefault(t => string.Equals(t.Name ?? "", typeName, StringComparison.OrdinalIgnoreCase));
            if (selected == null) throw new ToolFailure("FlexPipeType not found (specify typeId or typeName).");
            var used = new FilteredElementCollector(doc).OfClass(typeof(Autodesk.Revit.DB.Plumbing.FlexPipe)).WhereElementIsNotElementType().Cast<Autodesk.Revit.DB.Plumbing.FlexPipe>().Any(fp => fp.GetTypeId() == selected.Id);
            if (used) throw new ToolFailure("Cannot delete FlexPipeType \"" + (selected.Name ?? "") + "\": it is used by flex pipes.");
            return Plan("Delete FlexPipeType \"" + (selected.Name ?? "") + "\"", new[] { "Delete unused FlexPipeType #" + IdValue(selected.Id) }, new JObject { ["action"] = "delete", ["typeId"] = IdValue(selected.Id) });
        }

        private JObject ApplyManageFlexPipeTypes(UIApplication app, JObject payload)
        {
            var doc = RequireDoc(app);
            var action = (string)payload["action"] ?? "ensure";
            if (action == "delete")
            {
                var typeId = MakeId((long)payload["typeId"]);
                List<string> warnings;
                InTransaction(doc, "RevitIntelligentChat: delete FlexPipeType", () =>
                {
                    doc.Delete(typeId);
                    return 0;
                }, out warnings, deleteAllWarnings: true);
                var delResult = new JObject { ["applied"] = true, ["action"] = "delete", ["typeId"] = IdValue(typeId), ["deleted"] = true };
                AddWarnings(delResult, warnings);
                return delResult;
            }
            var names = ((JArray)payload["names"]).Select(t => (string)t).ToList();
            var created = new JArray();
            var existing = new JArray();
            var problems = new JArray();
            List<string> allWarnings;
            InTransaction(doc, "RevitIntelligentChat: ensure FlexPipeType definitions", () =>
            {
                var types = new FilteredElementCollector(doc).OfClass(typeof(Autodesk.Revit.DB.Plumbing.FlexPipeType)).Cast<Autodesk.Revit.DB.Plumbing.FlexPipeType>().ToList();
                var baseType = types.FirstOrDefault();
                if (baseType == null) throw new ToolFailure("The document has no FlexPipeType to duplicate.");
                foreach (var n in names)
                {
                    var found = new FilteredElementCollector(doc).OfClass(typeof(Autodesk.Revit.DB.Plumbing.FlexPipeType)).Cast<Autodesk.Revit.DB.Plumbing.FlexPipeType>()
                        .FirstOrDefault(t => string.Equals(t.Name ?? "", n, StringComparison.OrdinalIgnoreCase));
                    if (found != null)
                    {
                        existing.Add(new JObject { ["id"] = IdValue(found.Id), ["name"] = found.Name ?? "" });
                        continue;
                    }
                    try
                    {
                        var dup = baseType.Duplicate(n) as Autodesk.Revit.DB.Plumbing.FlexPipeType;
                        if (dup == null) { problems.Add(new JObject { ["name"] = n, ["reason"] = "Revit did not create the type" }); continue; }
                        created.Add(new JObject { ["id"] = IdValue(dup.Id), ["name"] = dup.Name ?? "" });
                    }
                    catch (Exception ex) { problems.Add(new JObject { ["name"] = n, ["reason"] = ex.Message }); }
                }
                return 0;
            }, out allWarnings, deleteAllWarnings: true);
            var result = new JObject
            {
                ["applied"] = created.Count > 0,
                ["action"] = "ensure",
                ["created"] = created,
                ["existing"] = existing,
            };
            if (problems.Count > 0) result["problems"] = problems;
            AddWarnings(result, allWarnings);
            return result;
        }

        private static List<Tuple<string, StorageType, object>> SnapshotWritableParameters(FamilyInstance fitting)
        {
            var saved = new List<Tuple<string, StorageType, object>>();
            foreach (Parameter p in fitting.Parameters)
            {
                try
                {
                    if (p.IsReadOnly || p.Definition == null || string.IsNullOrEmpty(p.Definition.Name)) continue;
                    var idf = p.Definition as InternalDefinition;
                    if (idf != null && idf.BuiltInParameter == BuiltInParameter.INSTANCE_ELEVATION_PARAM) continue;
                    if (p.StorageType == StorageType.Double) saved.Add(Tuple.Create(p.Definition.Name, p.StorageType, (object)p.AsDouble()));
                    else if (p.StorageType == StorageType.Integer) saved.Add(Tuple.Create(p.Definition.Name, p.StorageType, (object)p.AsInteger()));
                    else if (p.StorageType == StorageType.String) saved.Add(Tuple.Create(p.Definition.Name, p.StorageType, (object)(p.AsString() ?? "")));
                }
                catch (Exception) { }
            }
            return saved;
        }

        private void CopyWritableParameters(Document doc, FamilyInstance target, List<Tuple<string, StorageType, object>> saved)
        {
            if (target == null || saved == null) return;
            foreach (var kv in saved)
            {
                try
                {
                    var np = FindParameter(doc, target, kv.Item1).Parameter;
                    if (np == null || np.IsReadOnly || np.StorageType != kv.Item2) continue;
                    if (kv.Item2 == StorageType.Double) np.Set((double)kv.Item3);
                    else if (kv.Item2 == StorageType.Integer) np.Set((int)kv.Item3);
                    else if (kv.Item2 == StorageType.String) np.Set((string)kv.Item3);
                }
                catch (Exception) { }
            }
        }

        private static double PointToSegmentDistance(XYZ a, XYZ b, XYZ p)
        {
            var ab = b - a;
            var len2 = ab.DotProduct(ab);
            if (len2 < 1e-12) return p.DistanceTo(a);
            var t = Math.Max(0.0, Math.Min(1.0, (p - a).DotProduct(ab) / len2));
            return p.DistanceTo(a + ab * t);
        }

        private Autodesk.Revit.DB.Plumbing.Pipe FindTakeoffBranchDonor(Document doc, FamilyInstance oldFitting, Connector branchConn, Autodesk.Revit.DB.Plumbing.Pipe trunk)
        {
            var wantDia = 2.0 * branchConn.Radius;
            var famName = oldFitting.Symbol != null && oldFitting.Symbol.Family != null ? (oldFitting.Symbol.Family.Name ?? "") : "";
            var symName = oldFitting.Symbol != null ? (oldFitting.Symbol.Name ?? "") : "";
            Autodesk.Revit.DB.Plumbing.Pipe best = null;
            var bestScore = 0;
            foreach (Autodesk.Revit.DB.Plumbing.Pipe p in new FilteredElementCollector(doc).OfClass(typeof(Autodesk.Revit.DB.Plumbing.Pipe)).WhereElementIsNotElementType().Cast<Autodesk.Revit.DB.Plumbing.Pipe>())
            {
                try
                {
                    if (p.ConnectorManager == null) continue;
                    if (Math.Abs(p.Diameter - wantDia) * 304.8 > 1.0) continue;
                    var score = 1;
                    foreach (Connector c in p.ConnectorManager.Connectors)
                    {
                        foreach (Connector r in c.AllRefs)
                        {
                            var fi = r.Owner as FamilyInstance;
                            if (fi == null || fi.Symbol == null) continue;
                            var fn = fi.Symbol.Family != null ? (fi.Symbol.Family.Name ?? "") : "";
                            var sn = fi.Symbol.Name ?? "";
                            if (string.Equals(fn, famName, StringComparison.OrdinalIgnoreCase) || string.Equals(sn, symName, StringComparison.OrdinalIgnoreCase) ||
                                fn.IndexOf("врез", StringComparison.OrdinalIgnoreCase) >= 0 || fn.IndexOf("ETL", StringComparison.OrdinalIgnoreCase) >= 0)
                                score = Math.Max(score, 3);
                        }
                    }
                    if (p.GetTypeId() == trunk.GetTypeId()) score += 1;
                    if (score > bestScore) { bestScore = score; best = p; }
                }
                catch (Exception) { }
            }
            return best;
        }

        private RevitWritePlan PrepareRecreateMepTakeoffs(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var items = Objects(args, "items").ToList();
            if (items.Count == 0)
                throw new ToolFailure("items array is empty.");
            var payloadItems = new JArray();
            var lines = new List<string>();
            foreach (var item in items)
            {
                var fittingId = OptLong(item, "fittingId");
                var branchId = OptLong(item, "branchElementId");
                var branchConn = OptLong(item, "branchConnectorId");
                var trunkId = OptLong(item, "trunkPipeId");
                if (!fittingId.HasValue || !trunkId.HasValue)
                    throw new ToolFailure("Each item requires fittingId and trunkPipeId (and optionally branchElementId + branchConnectorId).");
                if (branchId.HasValue != branchConn.HasValue)
                    throw new ToolFailure("branchElementId and branchConnectorId must be provided together.");
                var fitting = doc.GetElement(MakeId(fittingId.Value));
                if (fitting == null || !(fitting is FamilyInstance))
                    throw new ToolFailure("Element " + fittingId.Value + " is not a family instance.");
                var trunk = doc.GetElement(MakeId(trunkId.Value));
                if (trunk == null || !(trunk is Autodesk.Revit.DB.Plumbing.Pipe))
                    throw new ToolFailure("Trunk element " + trunkId.Value + " is not a Pipe.");
                var payload = new JObject
                {
                    ["fittingId"] = fittingId.Value,
                    ["trunkPipeId"] = trunkId.Value,
                };
                if (branchId.HasValue)
                {
                    var branch = doc.GetElement(MakeId(branchId.Value));
                    if (branch == null || !(branch is MEPCurve))
                        throw new ToolFailure("Branch element " + branchId.Value + " is not an MEP curve.");
                    var bc = FindConnectorById(doc, branchId.Value, (int)branchConn.Value);
                    if (bc == null)
                        throw new ToolFailure("Branch connector " + branchConn.Value + " was not found on element " + branchId.Value + ".");
                    if (bc.Domain != Domain.DomainPiping)
                        throw new ToolFailure("Branch connector " + branchConn.Value + " on element " + branchId.Value + " is not a piping connector.");
                    payload["branchElementId"] = branchId.Value;
                    payload["branchConnectorId"] = branchConn.Value;
                    if (lines.Count < 20)
                        lines.Add("Recreate takeoff #" + fittingId.Value + " from branch #" + branchId.Value + ":" + branchConn.Value + " on trunk pipe #" + trunkId.Value);
                }
                else
                {
                    if (trunkId.Value == fittingId.Value) throw new ToolFailure("fittingId and trunkPipeId must differ.");
                    if (lines.Count < 20)
                        lines.Add("Recreate dead-end takeoff #" + fittingId.Value + " on trunk pipe #" + trunkId.Value + " via a temporary branch pipe");
                }
                payload["autoTempBranch"] = !branchId.HasValue;
                payloadItems.Add(payload);
            }
            if (items.Count > 20) lines.Add("... and " + (items.Count - 20) + " more takeoffs");
            return Plan("Recreate MEP takeoff fittings: " + payloadItems.Count, lines, new JObject { ["items"] = payloadItems });
        }

        private JObject ApplyRecreateMepTakeoffs(UIApplication app, JObject payload)
        {
            var doc = RequireDoc(app);
            var items = ((payload["items"] as JArray) ?? new JArray()).Cast<JObject>().ToList();
            var recreated = 0;
            var created = new JArray();
            var problems = new JArray();
            var allWarnings = new List<string>();
            foreach (var item in items)
            {
                var fittingId = (long)item["fittingId"];
                var branchId = item["branchElementId"] != null ? (long)item["branchElementId"] : 0L;
                var branchConn = item["branchConnectorId"] != null ? (int)item["branchConnectorId"] : -1;
                var trunkId = (long)item["trunkPipeId"];
                JObject entry = null;
                try
                {
                    List<string> warnings = null;
                    InTransaction(doc, "RevitIntelligentChat: recreate MEP takeoff", () =>
                    {
                        var oldFitting = doc.GetElement(MakeId(fittingId)) as FamilyInstance;
                        if (oldFitting == null) throw new ToolFailure("Takeoff fitting " + fittingId + " was not found.");
                        var trunkPipe = doc.GetElement(MakeId(trunkId)) as Autodesk.Revit.DB.Plumbing.Pipe;
                        if (trunkPipe == null) throw new ToolFailure("Trunk pipe " + trunkId + " was not found.");
                        var saved = SnapshotWritableParameters(oldFitting);
                        FamilyInstance newFitting = null;
                        var afterTrunk = 0;
                        if (branchId != 0 && branchConn >= 0)
                        {
                            var branch = doc.GetElement(MakeId(branchId)) as MEPCurve;
                            if (branch == null) throw new ToolFailure("Branch MEP curve " + branchId + " was not found.");
                            var branchPipe = branch as Autodesk.Revit.DB.Plumbing.Pipe;
                            var branchCurve = (branchPipe != null && branchPipe.Location is LocationCurve) ? ((LocationCurve)branchPipe.Location).Curve : null;
                            var branchP0 = branchCurve != null ? branchCurve.GetEndPoint(0) : null;
                            var branchP1 = branchCurve != null ? branchCurve.GetEndPoint(1) : null;
                            var bc = FindConnectorById(doc, branchId, branchConn);
                            if (bc == null) throw new ToolFailure("Branch connector is no longer available.");
                            try
                            {
                                if (bc.IsConnected)
                                {
                                    var partners = new List<Connector>();
                                    foreach (Connector other in bc.AllRefs)
                                    {
                                        if (other == null || other.Owner == null) continue;
                                        if (IdValue(other.Owner.Id) == IdValue(oldFitting.Id) && other.Id != bc.Id) partners.Add(other);
                                    }
                                    foreach (var partner in partners) bc.DisconnectFrom(partner);
                                }
                            }
                            catch (Exception) { }
                            doc.Delete(oldFitting.Id);
                            doc.Regenerate();
                            var bc2 = FindConnectorById(doc, branchId, branchConn);
                            if (bc2 == null) throw new ToolFailure("Branch connector disappeared after removing takeoff " + fittingId + ".");
                            if (bc2.IsConnected) throw new ToolFailure("Branch connector " + branchConn + " is still connected to another element.");
                            var beforeTrunk = trunkPipe.ConnectorManager.Connectors.Size;
                            Exception firstError = null;
                            try
                            {
                                newFitting = doc.Create.NewTakeoffFitting(bc2, trunkPipe);
                                if (newFitting != null) doc.Regenerate();
                            }
                            catch (Exception ex)
                            {
                                firstError = ex;
                                newFitting = null;
                                try { doc.Regenerate(); } catch (Exception) { }
                            }
                            if (newFitting == null)
                            {
                                // Fallback for historical skew/offset takeoffs: temporarily move the trunk endpoint onto the branch axis,
                                // create the takeoff, then restore both the trunk and branch curves and reconnect the trunk neighbour.
                                if (branchPipe == null || branchCurve == null || branchP0 == null || branchP1 == null)
                                    throw new ToolFailure(firstError != null ? firstError.Message : "Revit did not create a takeoff fitting.");
                                var trunkCurve = (trunkPipe.Location as LocationCurve)?.Curve;
                                if (trunkCurve == null) throw new ToolFailure(firstError != null ? firstError.Message : "Revit did not create a takeoff fitting.");
                                var p0 = trunkCurve.GetEndPoint(0);
                                var p1 = trunkCurve.GetEndPoint(1);
                                var nearIsP1 = bc2.Origin.DistanceTo(p1) <= bc2.Origin.DistanceTo(p0);
                                var nearEnd = nearIsP1 ? p1 : p0;
                                var farEnd = nearIsP1 ? p0 : p1;
                                Connector nearConn = null;
                                foreach (Connector c in trunkPipe.ConnectorManager.Connectors)
                                {
                                    if (c.ConnectorType != ConnectorType.End) continue;
                                    if (nearConn == null || c.Origin.DistanceTo(nearEnd) < nearConn.Origin.DistanceTo(nearEnd)) nearConn = c;
                                }
                                var nearConnId = nearConn != null ? nearConn.Id : -1;
                                var partnerRefs = new List<Tuple<long, int>>();
                                if (nearConn != null && nearConn.IsConnected)
                                {
                                    foreach (Connector r in nearConn.AllRefs)
                                    {
                                        if (r == null || r.Owner == null || r.Owner.Id == nearConn.Owner.Id) continue;
                                        partnerRefs.Add(Tuple.Create(IdValue(r.Owner.Id), r.Id));
                                    }
                                    foreach (var pr in partnerRefs)
                                    {
                                        var partner = FindConnectorById(doc, pr.Item1, pr.Item2);
                                        if (partner != null) { try { nearConn.DisconnectFrom(partner); } catch (Exception) { } }
                                    }
                                    try { doc.Regenerate(); } catch (Exception) { }
                                }
                                var bdir = bc2.CoordinateSystem.BasisZ;
                                var t = (nearEnd - bc2.Origin).DotProduct(bdir);
                                var proj = bc2.Origin + bdir * t;
                                if (proj.DistanceTo(farEnd) * 304.8 < 1.0)
                                    throw new ToolFailure(firstError != null ? firstError.Message : "Revit did not create a takeoff fitting.");
                                ((LocationCurve)trunkPipe.Location).Curve = Line.CreateBound(nearIsP1 ? farEnd : proj, nearIsP1 ? proj : farEnd);
                                doc.Regenerate();
                                try
                                {
                                    newFitting = doc.Create.NewTakeoffFitting(bc2, trunkPipe);
                                    if (newFitting == null) throw new ToolFailure("Revit did not create a takeoff fitting.");
                                    doc.Regenerate();
                                    CopyWritableParameters(doc, newFitting, saved);
                                    doc.Regenerate();
                                    ((LocationCurve)trunkPipe.Location).Curve = Line.CreateBound(p0, p1);
                                    doc.Regenerate();
                                    ((LocationCurve)branchPipe.Location).Curve = Line.CreateBound(branchP0, branchP1);
                                    doc.Regenerate();
                                    var curFitting = doc.GetElement(newFitting.Id) as FamilyInstance;
                                    if (curFitting == null) throw new ToolFailure("Recreated takeoff disappeared while restoring pipe geometry.");
                                    CopyWritableParameters(doc, curFitting, saved);
                                    doc.Regenerate();
                                    if (partnerRefs.Count > 0)
                                    {
                                        var trNow = doc.GetElement(MakeId(trunkId)) as Autodesk.Revit.DB.Plumbing.Pipe;
                                        Connector tc = nearConnId >= 0 ? FindConnectorById(doc, trunkId, nearConnId) : null;
                                        if (tc == null && trNow != null)
                                        {
                                            foreach (Connector c in trNow.ConnectorManager.Connectors)
                                            {
                                                if (c.ConnectorType != ConnectorType.End) continue;
                                                if (tc == null || c.Origin.DistanceTo(nearEnd) < tc.Origin.DistanceTo(nearEnd)) tc = c;
                                            }
                                        }
                                        foreach (var pr in partnerRefs)
                                        {
                                            var pc = FindConnectorById(doc, pr.Item1, pr.Item2);
                                            if (tc == null || pc == null) continue;
                                            if (!tc.IsConnected && !pc.IsConnected)
                                            {
                                                try { tc.ConnectTo(pc); }
                                                catch (Exception)
                                                {
                                                    try { pc.ConnectTo(tc); } catch (Exception) { }
                                                }
                                            }
                                        }
                                        doc.Regenerate();
                                    }
                                    newFitting = doc.GetElement(curFitting.Id) as FamilyInstance;
                                }
                                catch (Exception ex2)
                                {
                                    throw new ToolFailure(ex2.Message);
                                }
                            }
                            afterTrunk = trunkPipe.ConnectorManager.Connectors.Size;
                            var bc3 = FindConnectorById(doc, branchId, branchConn);
                            if (newFitting == null || bc3 == null || !bc3.IsConnected || afterTrunk <= beforeTrunk)
                                throw new ToolFailure("Takeoff " + (newFitting != null ? IdValue(newFitting.Id).ToString() : "?") + " was created but not connected to branch and trunk.");
                            CopyWritableParameters(doc, newFitting, saved);
                            doc.Regenerate();
                        }
                        else
                        {
                            // Dead-end takeoff: create a temporary branch pipe at the open fitting connector so NewTakeoffFitting can
                            // add the pipe curve connector, then remove the temporary branch and keep the new takeoff attached to the trunk.
                            var oldCm = oldFitting.MEPModel != null ? oldFitting.MEPModel.ConnectorManager : null;
                            if (oldCm == null || oldCm.Connectors.Size < 2)
                                throw new ToolFailure("Dead-end takeoff fitting " + fittingId + " does not expose two connectors.");
                            var trunkCurve = (trunkPipe.Location as LocationCurve)?.Curve;
                            if (trunkCurve == null) throw new ToolFailure("Trunk pipe has no curve.");
                            var tp0 = trunkCurve.GetEndPoint(0);
                            var tp1 = trunkCurve.GetEndPoint(1);
                            Connector branchConnOld = null;
                            var farDist = -1.0;
                            foreach (Connector c in oldCm.Connectors)
                            {
                                var d = PointToSegmentDistance(tp0, tp1, c.Origin);
                                if (d > farDist) { farDist = d; branchConnOld = c; }
                            }
                            if (branchConnOld == null) throw new ToolFailure("No open branch connector found on dead-end fitting " + fittingId + ".");
                            if (branchConnOld.IsConnected) throw new ToolFailure("Dead-end fitting " + fittingId + " already has a connected branch connector; pass branchElementId and branchConnectorId instead.");
                            var branchOrigin = branchConnOld.Origin;
                            var branchDir = branchConnOld.CoordinateSystem.BasisZ.Normalize();
                            var targetDir = -branchDir;
                            var donor = FindTakeoffBranchDonor(doc, oldFitting, branchConnOld, trunkPipe);
                            if (donor == null) throw new ToolFailure("No donor branch pipe with matching diameter and takeoff routing preference was found.");
                            Connector donorConn = null;
                            foreach (Connector c in donor.ConnectorManager.Connectors)
                            {
                                if (donorConn == null || c.CoordinateSystem.BasisZ.Normalize().DotProduct(targetDir) > donorConn.CoordinateSystem.BasisZ.Normalize().DotProduct(targetDir)) donorConn = c;
                            }
                            if (donorConn == null) throw new ToolFailure("Donor branch pipe " + IdValue(donor.Id) + " has no connectors.");
                            var donorConnId = donorConn.Id;
                            var delta = branchOrigin - donorConn.Origin;
                            HashSet<long> idsBefore;
                            using (var collector = new FilteredElementCollector(doc))
                                idsBefore = new HashSet<long>(collector.WhereElementIsNotElementType().ToElementIds().Select(IdValue));
                            var copied = ElementTransformUtils.CopyElement(doc, donor.Id, delta);
                            if (copied == null || copied.Count == 0) throw new ToolFailure("Revit did not copy the donor branch pipe.");
                            var tmpId = IdValue(copied.First());
                            doc.Regenerate();
                            List<long> companionIds;
                            using (var collector = new FilteredElementCollector(doc))
                                companionIds = collector.WhereElementIsNotElementType().ToElementIds().Select(IdValue).Where(id => id != tmpId && !idsBefore.Contains(id)).ToList();
                            foreach (var cid in companionIds)
                            {
                                try
                                {
                                    var ce = doc.GetElement(MakeId(cid));
                                    if (ce is FamilyInstance || ce is Autodesk.Revit.DB.Plumbing.Pipe || ce is Autodesk.Revit.DB.Plumbing.FlexPipe || ce is Autodesk.Revit.DB.Plumbing.PipeInsulation)
                                        doc.Delete(MakeId(cid));
                                }
                                catch (Exception) { }
                            }
                            doc.Regenerate();
                            var tmpPipe = doc.GetElement(MakeId(tmpId)) as Autodesk.Revit.DB.Plumbing.Pipe;
                            if (tmpPipe == null) throw new ToolFailure("Temporary branch pipe disappeared while removing copied companions.");
                            var tmpConn = FindConnectorById(doc, tmpId, donorConnId);
                            if (tmpConn == null)
                            {
                                foreach (Connector c in tmpPipe.ConnectorManager.Connectors)
                                    if (tmpConn == null || c.Origin.DistanceTo(branchOrigin) < tmpConn.Origin.DistanceTo(branchOrigin)) tmpConn = c;
                            }
                            if (tmpConn == null) throw new ToolFailure("Temporary branch pipe has no connector.");
                            var v1 = tmpConn.CoordinateSystem.BasisZ.Normalize();
                            var v2 = targetDir;
                            var ang = v1.AngleTo(v2);
                            if (ang > 1e-4)
                            {
                                var axis = v1.CrossProduct(v2);
                                if (axis.GetLength() < 1e-9) axis = v1.CrossProduct(Math.Abs(v1.X) < 0.9 ? new XYZ(1, 0, 0) : new XYZ(0, 1, 0));
                                axis = axis.Normalize();
                                ElementTransformUtils.RotateElement(doc, MakeId(tmpId), Line.CreateBound(branchOrigin, branchOrigin + axis), ang);
                                doc.Regenerate();
                                tmpPipe = doc.GetElement(MakeId(tmpId)) as Autodesk.Revit.DB.Plumbing.Pipe;
                                tmpConn = FindConnectorById(doc, tmpId, tmpConn.Id) ?? FindConnectorById(doc, tmpId, donorConnId);
                                if (tmpPipe == null || tmpConn == null) throw new ToolFailure("Temporary branch pipe lost its connector after rotation.");
                            }
                            if (tmpConn.Origin.DistanceTo(branchOrigin) * 304.8 > 2.0 || tmpConn.CoordinateSystem.BasisZ.Normalize().DotProduct(targetDir) < 0.99)
                                throw new ToolFailure("Temporary branch pipe could not be aligned with the dead-end connector.");
                            if (oldFitting.MEPModel != null && oldFitting.MEPModel.ConnectorManager != null)
                            {
                                foreach (Connector c in oldFitting.MEPModel.ConnectorManager.Connectors)
                                {
                                    if (!c.IsConnected) continue;
                                    var partners = new List<Connector>();
                                    foreach (Connector r in c.AllRefs) if (r.Owner != null && r.Owner.Id != oldFitting.Id) partners.Add(r);
                                    foreach (var partner in partners) { try { c.DisconnectFrom(partner); } catch (Exception) { } }
                                }
                            }
                            doc.Delete(oldFitting.Id);
                            doc.Regenerate();
                            var tmpPipe2 = doc.GetElement(MakeId(tmpId)) as Autodesk.Revit.DB.Plumbing.Pipe;
                            var tmpConn2 = FindConnectorById(doc, tmpId, donorConnId);
                            if (tmpPipe2 == null || tmpConn2 == null) throw new ToolFailure("Temporary branch pipe disappeared after removing the old takeoff.");
                            var beforeTrunk = trunkPipe.ConnectorManager.Connectors.Size;
                            try
                            {
                                newFitting = doc.Create.NewTakeoffFitting(tmpConn2, trunkPipe);
                                if (newFitting == null) throw new ToolFailure("Revit did not create a dead-end takeoff fitting.");
                                doc.Regenerate();
                            }
                            catch (Exception ex)
                            {
                                throw new ToolFailure(ex.Message);
                            }
                            CopyWritableParameters(doc, newFitting, saved);
                            doc.Regenerate();
                            try { doc.Delete(MakeId(tmpId)); } catch (Exception) { }
                            doc.Regenerate();
                            var curFitting = doc.GetElement(newFitting.Id) as FamilyInstance;
                            if (curFitting == null) throw new ToolFailure("Recreated dead-end takeoff disappeared after removing the temporary branch pipe.");
                            CopyWritableParameters(doc, curFitting, saved);
                            doc.Regenerate();
                            newFitting = doc.GetElement(curFitting.Id) as FamilyInstance;
                            afterTrunk = trunkPipe.ConnectorManager.Connectors.Size;
                            Connector branchSide = null, tapSide = null;
                            if (newFitting != null && newFitting.MEPModel != null && newFitting.MEPModel.ConnectorManager != null)
                            {
                                foreach (Connector c in newFitting.MEPModel.ConnectorManager.Connectors)
                                {
                                    if (branchSide == null || c.Origin.DistanceTo(branchOrigin) < branchSide.Origin.DistanceTo(branchOrigin)) branchSide = c;
                                    if (tapSide == null || c.Origin.DistanceTo(tp0 + (tp1 - tp0) * 0.5) < tapSide.Origin.DistanceTo(tp0 + (tp1 - tp0) * 0.5)) tapSide = c;
                                }
                            }
                            if (newFitting == null || afterTrunk <= beforeTrunk || tapSide == null || !tapSide.IsConnected || (branchSide != null && branchSide.IsConnected))
                                throw new ToolFailure("Dead-end takeoff " + (newFitting != null ? IdValue(newFitting.Id).ToString() : "?") + " was created but its trunk connection is not clean (trunk connectors " + beforeTrunk + " -> " + afterTrunk + ").");
                        }
                        entry = new JObject
                        {
                            ["oldFittingId"] = fittingId,
                            ["newFittingId"] = IdValue(newFitting.Id),
                            ["family"] = newFitting.Symbol != null && newFitting.Symbol.Family != null ? newFitting.Symbol.Family.Name : "",
                            ["type"] = newFitting.Symbol != null ? newFitting.Symbol.Name : "",
                            ["trunkConnectorCount"] = afterTrunk,
                            ["mode"] = (branchId != 0 && branchConn >= 0) ? "branch" : "deadend",
                        };
                        return 0;
                    }, out warnings, deleteAllWarnings: true);
                    if (warnings != null)
                        foreach (var w in warnings.Take(10)) if (allWarnings.Count < 50 && !allWarnings.Contains(w)) allWarnings.Add(w);
                    if (entry != null)
                    {
                        recreated++;
                        created.Add(entry);
                    }
                }
                catch (Exception ex)
                {
                    problems.Add(new JObject { ["fittingId"] = fittingId, ["reason"] = ex.Message });
                }
            }
            var result = new JObject
            {
                ["applied"] = recreated > 0,
                ["requested"] = items.Count,
                ["recreated"] = recreated,
                ["items"] = created,
            };
            if (problems.Count > 0) result["problems"] = problems;
            AddWarnings(result, allWarnings);
            return result;
        }
    }
}
