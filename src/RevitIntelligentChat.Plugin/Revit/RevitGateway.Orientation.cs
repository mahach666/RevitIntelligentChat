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
        private static XYZ NormalizeVector(XYZ v)
        {
            if (v == null) return null;
            var len = v.GetLength();
            return len < 1e-12 ? null : v / len;
        }

        private static double[,] BasisMatrix(XYZ x, XYZ y, XYZ z)
        {
            return new[,] { { x.X, y.X, z.X }, { x.Y, y.Y, z.Y }, { x.Z, y.Z, z.Z } };
        }

        private static double[,] MatMul(double[,] a, double[,] b)
        {
            var r = new double[3, 3];
            for (var i = 0; i < 3; i++)
                for (var j = 0; j < 3; j++)
                    for (var k = 0; k < 3; k++)
                        r[i, j] += a[i, k] * b[k, j];
            return r;
        }

        private static double[,] MatTranspose(double[,] a)
        {
            var r = new double[3, 3];
            for (var i = 0; i < 3; i++)
                for (var j = 0; j < 3; j++)
                    r[i, j] = a[j, i];
            return r;
        }

        private static double[] RotationAxisAngle(double[,] r)
        {
            var tr = r[0, 0] + r[1, 1] + r[2, 2];
            var c = Math.Max(-1.0, Math.Min(1.0, (tr - 1.0) / 2.0));
            var angle = Math.Acos(c);
            if (angle < 1e-7)
                return null;
            if (Math.PI - angle < 1e-4)
            {
                // 180 degrees: R = 2 v v^T - I; take the largest column of R + I.
                double[] best = null; var bestLen = 0.0;
                for (var j = 0; j < 3; j++)
                {
                    var v = new[] { r[0, j] + (j == 0 ? 1 : 0), r[1, j] + (j == 1 ? 1 : 0), r[2, j] + (j == 2 ? 1 : 0) };
                    var len = Math.Sqrt(v[0] * v[0] + v[1] * v[1] + v[2] * v[2]);
                    if (len > bestLen) { bestLen = len; best = v; }
                }
                if (best == null || bestLen < 1e-8)
                    return null;
                return new[] { best[0] / bestLen, best[1] / bestLen, best[2] / bestLen, angle };
            }
            var s = Math.Sin(angle);
            var ax = new[] { r[2, 1] - r[1, 2], r[0, 2] - r[2, 0], r[1, 0] - r[0, 1] };
            var norm = Math.Sqrt(ax[0] * ax[0] + ax[1] * ax[1] + ax[2] * ax[2]);
            if (norm < 1e-10)
                return null;
            return new[] { ax[0] / norm, ax[1] / norm, ax[2] / norm, angle };
        }

        private RevitWritePlan PrepareOrientFamilyInstances(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var items = Objects(args, "items").ToList();
            if (items.Count == 0)
                throw new ToolFailure("No instances specified (items).");
            var payloadItems = new JArray();
            var lines = new List<string>();
            foreach (var item in items)
            {
                var id = OptLong(item, "elementId");
                if (!id.HasValue)
                    throw new ToolFailure("Each orientation item requires elementId.");
                var element = doc.GetElement(MakeId(id.Value));
                if (element == null || !(element is FamilyInstance))
                    throw new ToolFailure("Element " + id.Value + " is not a family instance.");
                var entry = new JObject { ["elementId"] = id.Value };
                if (item["basisX"] != null && item["basisY"] != null && item["basisZ"] != null)
                {
                    var bx = NormalizeVector(ToXyz(item["basisX"]));
                    var byRaw = NormalizeVector(ToXyz(item["basisY"]));
                    var bzRaw = NormalizeVector(ToXyz(item["basisZ"]));
                    if (bx == null || byRaw == null || bzRaw == null)
                        throw new ToolFailure("Basis vectors must be non-zero.");
                    if (Math.Abs(bx.DotProduct(byRaw)) > 1e-3 || Math.Abs(bx.DotProduct(bzRaw)) > 1e-3 || Math.Abs(byRaw.DotProduct(bzRaw)) > 1e-3)
                        throw new ToolFailure("Basis vectors must be mutually perpendicular.");
                    var handed = bx.DotProduct(byRaw.CrossProduct(bzRaw));
                    if (handed < 0.999)
                        throw new ToolFailure("Basis vectors must form a right-handed frame.");
                    // Gram-Schmidt removes small rounding error so the matrix is an exact rotation frame.
                    var by = NormalizeVector(byRaw - bx * bx.DotProduct(byRaw));
                    if (by == null)
                        throw new ToolFailure("Basis vectors must be mutually perpendicular.");
                    var bz = bx.CrossProduct(by);
                    entry["basisX"] = PointJson(bx);
                    entry["basisY"] = PointJson(by);
                    entry["basisZ"] = PointJson(bz);
                    if (lines.Count < 10)
                        lines.Add("#" + id.Value + " -> basis Z " + PointJson(bz).ToString(Newtonsoft.Json.Formatting.None));
                }
                else if (item["rotationDeg"] != null)
                {
                    var degOpt = OptNum(item, "rotationDeg");
                    if (!degOpt.HasValue)
                        throw new ToolFailure("rotationDeg must be a number.");
                    var deg = degOpt.Value;
                    var rad = deg * Math.PI / 180.0;
                    entry["basisX"] = PointJson(new XYZ(Math.Cos(rad), Math.Sin(rad), 0));
                    entry["basisY"] = PointJson(new XYZ(-Math.Sin(rad), Math.Cos(rad), 0));
                    entry["basisZ"] = PointJson(new XYZ(0, 0, 1));
                    if (lines.Count < 10)
                        lines.Add("#" + id.Value + " -> rotation " + Round(deg, 3) + " deg");
                }
                else
                    throw new ToolFailure("Each item requires basisX/basisY/basisZ or rotationDeg.");
                payloadItems.Add(entry);
            }
            return Plan("Orient family instances: " + payloadItems.Count, lines, new JObject { ["items"] = payloadItems });
        }

        private JObject ApplyOrientFamilyInstances(UIApplication app, JObject payload)
        {
            var doc = RequireDoc(app);
            var applied = 0; var skipped = 0;
            var problems = new JArray();
            List<string> warnings;
            InTransaction(doc, "RevitIntelligentChat: orient family instances", () =>
            {
                foreach (JObject item in (payload["items"] as JArray) ?? new JArray())
                {
                    var element = doc.GetElement(MakeId((long)item["elementId"]));
                    var fi = element as FamilyInstance;
                    if (fi == null)
                    {
                        problems.Add(new JObject { ["elementId"] = (long)item["elementId"], ["reason"] = "FamilyInstance not found" });
                        continue;
                    }
                    try
                    {
                        var tx = NormalizeVector(ToXyz(item["basisX"]));
                        var ty = NormalizeVector(ToXyz(item["basisY"]));
                        var tz = NormalizeVector(ToXyz(item["basisZ"]));
                        var tr = fi.GetTransform();
                        var cx = NormalizeVector(tr.BasisX);
                        var cy = NormalizeVector(tr.BasisY);
                        var cz = NormalizeVector(tr.BasisZ);
                        var cur = BasisMatrix(cx, cy, cz);
                        var tgt = BasisMatrix(tx, ty, tz);
                        var delta = MatMul(tgt, MatTranspose(cur));
                        var axisAngle = RotationAxisAngle(delta);
                        if (axisAngle == null)
                        {
                            skipped++;
                            continue;
                        }
                        var axis = new XYZ(axisAngle[0], axisAngle[1], axisAngle[2]);
                        var origin = tr.Origin;
                        ElementTransformUtils.RotateElement(doc, fi.Id, Line.CreateUnbound(origin, axis), axisAngle[3]);
                        var after = fi.GetTransform();
                        var ax2 = NormalizeVector(after.BasisX);
                        var ay2 = NormalizeVector(after.BasisY);
                        var az2 = NormalizeVector(after.BasisZ);
                        if (ax2 == null || ay2 == null || az2 == null ||
                            ax2.DotProduct(tx) < 0.999 || ay2.DotProduct(ty) < 0.999 || az2.DotProduct(tz) < 0.999)
                        {
                            problems.Add(new JObject { ["elementId"] = (long)item["elementId"], ["reason"] = "orientation verification failed after rotation" });
                        }
                        else applied++;
                    }
                    catch (Exception ex)
                    {
                        problems.Add(new JObject { ["elementId"] = (long)item["elementId"], ["reason"] = ex.Message });
                    }
                }
                return 0;
            }, out warnings);
            var result = new JObject
            {
                ["applied"] = applied > 0,
                ["oriented"] = applied,
                ["alreadyAligned"] = skipped,
            };
            if (problems.Count > 0) result["problems"] = new JArray(problems.Take(100));
            AddWarnings(result, warnings);
            return result;
        }

        // ---- mirror_family_instances ----

        private RevitWritePlan PrepareMirrorFamilyInstances(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var items = Objects(args, "items").ToList();
            if (items.Count == 0)
                throw new ToolFailure("No instances specified (items).");
            var payloadItems = new JArray();
            var lines = new List<string>();
            foreach (var item in items)
            {
                var id = OptLong(item, "elementId");
                if (!id.HasValue) throw new ToolFailure("Each mirror item requires elementId.");
                var element = doc.GetElement(MakeId(id.Value));
                if (element == null || !(element is FamilyInstance))
                    throw new ToolFailure("Element " + id.Value + " is not a family instance.");
                var entry = new JObject { ["elementId"] = id.Value };
                var axis = (Str(item, "axis", "localY") ?? "localY").Trim();
                if (axis != "localX" && axis != "localY" && axis != "localZ")
                    throw new ToolFailure("axis must be localX, localY, or localZ.");
                entry["axis"] = axis;
                if (item["planeNormal"] != null && item["planeNormal"].Type != JTokenType.Null)
                {
                    var normal = NormalizeVector(ToVector(item["planeNormal"]));
                    if (normal == null) throw new ToolFailure("planeNormal must be non-zero.");
                    entry["planeNormal"] = PointJson(normal);
                }
                if (item["temporaryParameters"] != null && item["temporaryParameters"].Type != JTokenType.Null)
                {
                    var temp = item["temporaryParameters"] as JObject;
                    if (temp == null || !temp.HasValues)
                        throw new ToolFailure("Each temporaryParameters value must be an object { parameterName: rawValue }.");
                    foreach (var prop in temp.Properties())
                    {
                        if (prop.Name.Length == 0)
                            throw new ToolFailure("temporaryParameters contains an empty parameter name.");
                        if (prop.Value.Type != JTokenType.Integer && prop.Value.Type != JTokenType.Float && prop.Value.Type != JTokenType.String && prop.Value.Type != JTokenType.Boolean)
                            throw new ToolFailure("temporaryParameters." + prop.Name + " must be a number, string, or boolean raw value.");
                    }
                    entry["temporaryParameters"] = temp.DeepClone();
                    if (lines.Count < 15)
                        lines.Add("#" + id.Value + " temporary parameters: " + string.Join(", ", temp.Properties().Select(p => p.Name)));
                }
                if (lines.Count < 15)
                    lines.Add("#" + id.Value + " mirror across " + (entry["planeNormal"] != null ? "plane " + entry["planeNormal"].ToString(Newtonsoft.Json.Formatting.None) : axis));
                payloadItems.Add(entry);
            }
            return Plan("Mirror family instances in place: " + payloadItems.Count, lines, new JObject { ["items"] = payloadItems });
        }

        private static Tuple<TransactionStatus, List<string>, List<string>> RunMirrorTransaction(Document doc, string name, Action body)
        {
            var col = new RevitFailureCollector();
            var status = TransactionStatus.Uninitialized;
            using (var tx = new Transaction(doc, name))
            {
                var options = tx.GetFailureHandlingOptions();
                options.SetFailuresPreprocessor(col);
                try { options.SetForcedModalHandling(false); } catch (Exception) { }
                try { options.SetClearAfterRollback(true); } catch (Exception) { }
                try { options.SetDelayedMiniWarnings(false); } catch (Exception) { }
                tx.SetFailureHandlingOptions(options);
                tx.Start();
                var bodyFailed = false;
                try { body(); }
                catch (Exception ex) { col.Errors.Add("EX: " + ex.Message); bodyFailed = true; }
                if (bodyFailed)
                {
                    try { if (tx.GetStatus() == TransactionStatus.Started) tx.RollBack(); } catch (Exception) { }
                    status = TransactionStatus.RolledBack;
                }
                else
                {
                    try { status = tx.GetStatus() == TransactionStatus.Started ? tx.Commit() : tx.GetStatus(); }
                    catch (Exception ex) { col.Errors.Add("COMMIT: " + ex.Message); status = tx.GetStatus(); }
                }
                if (tx.GetStatus() == TransactionStatus.Started || tx.GetStatus() == TransactionStatus.Pending)
                {
                    try { tx.RollBack(); } catch (Exception) { }
                    if (status != TransactionStatus.Committed) status = TransactionStatus.RolledBack;
                }
            }
            return Tuple.Create(status, col.Errors, col.Warnings);
        }

        private JObject ApplyMirrorFamilyInstances(UIApplication app, JObject payload)
        {
            var doc = RequireDoc(app);
            var items = ((payload["items"] as JArray) ?? new JArray()).Cast<JObject>().ToList();
            var mirrored = 0;
            var problems = new JArray();
            var allWarnings = new List<string>();
            // Resolve plane normal now; each batch runs in its own transaction so a rejected type is isolated by bisection
            // instead of rolling back all other instances in the call.
            var work = new List<Tuple<long, XYZ, JObject>>();
            foreach (var item in items)
            {
                var id = (long)item["elementId"];
                var fi = doc.GetElement(MakeId(id)) as FamilyInstance;
                if (fi == null)
                {
                    problems.Add(new JObject { ["elementId"] = id, ["reason"] = "FamilyInstance not found" });
                    continue;
                }
                try
                {
                    var tr = fi.GetTransform();
                    XYZ normal;
                    if (item["planeNormal"] != null)
                        normal = NormalizeVector(ToXyz(item["planeNormal"]));
                    else
                    {
                        var axis = (string)item["axis"] ?? "localY";
                        normal = NormalizeVector(axis == "localX" ? tr.BasisX : axis == "localZ" ? tr.BasisZ : tr.BasisY);
                    }
                    if (normal == null)
                    {
                        problems.Add(new JObject { ["elementId"] = id, ["reason"] = "plane normal is zero" });
                        continue;
                    }
                    if (!ElementTransformUtils.CanMirrorElement(doc, fi.Id))
                    {
                        problems.Add(new JObject { ["elementId"] = id, ["reason"] = "Revit cannot mirror this element/type" });
                        continue;
                    }
                    work.Add(Tuple.Create(id, normal, item["temporaryParameters"] as JObject));
                }
                catch (Exception ex)
                {
                    problems.Add(new JObject { ["elementId"] = id, ["reason"] = ex.Message });
                }
            }
            // Items with temporaryParameters run alone: apply overrides, mirror, then restore original raw values.
            foreach (var entry in work.Where(w => w.Item3 != null).ToList())
            {
                var id = entry.Item1;
                var fi0 = doc.GetElement(MakeId(id)) as FamilyInstance;
                if (fi0 == null) { problems.Add(new JObject { ["elementId"] = id, ["reason"] = "FamilyInstance not found" }); continue; }
                var originals = new JObject();
                var missing = false;
                foreach (var prop in entry.Item3.Properties())
                {
                    var match = FindParameter(doc, fi0, prop.Name);
                    var p = match != null ? match.Parameter : null;
                    if (p == null || p.IsReadOnly || match.Owner == null || match.Owner.Id != fi0.Id)
                    {
                        problems.Add(new JObject { ["elementId"] = id, ["reason"] = "temporary parameter \"" + prop.Name + "\" was not found as a writable instance parameter" });
                        missing = true; break;
                    }
                    if (p.StorageType == StorageType.Double) originals[prop.Name] = p.AsDouble();
                    else if (p.StorageType == StorageType.Integer) originals[prop.Name] = p.AsInteger();
                    else if (p.StorageType == StorageType.String) originals[prop.Name] = p.AsString() ?? "";
                    else { problems.Add(new JObject { ["elementId"] = id, ["reason"] = "temporary parameter \"" + prop.Name + "\" has unsupported storage type " + p.StorageType }); missing = true; break; }
                }
                if (missing) continue;
                var first = RunMirrorTransaction(doc, "RevitIntelligentChat: mirror family instances", () =>
                {
                    var fi = doc.GetElement(MakeId(id)) as FamilyInstance;
                    if (fi == null) throw new ToolFailure("FamilyInstance no longer exists");
                    foreach (var prop in entry.Item3.Properties())
                    {
                        var p = FindParameter(doc, fi, prop.Name).Parameter;
                        if (p == null) throw new ToolFailure("temporary parameter \"" + prop.Name + "\" was not found");
                        if (!TrySetRawParameterValue(p, prop.Value, out _, out _, out var err))
                            throw new ToolFailure("temporary parameter \"" + prop.Name + "\" could not be set: " + err);
                    }
                    var plane = Plane.CreateByNormalAndOrigin(entry.Item2, fi.GetTransform().Origin);
                    ElementTransformUtils.MirrorElements(doc, new List<ElementId> { fi.Id }, plane, false);
                });
                if (first.Item1 != TransactionStatus.Committed)
                {
                    var reason = first.Item2.Count > 0 ? string.Join("; ", first.Item2.Take(2)) : "transaction rolled back (" + first.Item1 + ")";
                    problems.Add(new JObject { ["elementId"] = id, ["reason"] = "mirror rejected by Revit: " + reason });
                    continue;
                }
                mirrored++;
                if (allWarnings.Count < 50)
                    foreach (var w in first.Item3.Take(5)) if (!allWarnings.Contains(w)) allWarnings.Add(w);
                var restore = RunMirrorTransaction(doc, "RevitIntelligentChat: restore mirrored instance parameters", () =>
                {
                    var fi = doc.GetElement(MakeId(id)) as FamilyInstance;
                    if (fi == null) throw new ToolFailure("FamilyInstance no longer exists");
                    foreach (var prop in originals.Properties())
                    {
                        var p = FindParameter(doc, fi, prop.Name).Parameter;
                        if (p == null) throw new ToolFailure("parameter \"" + prop.Name + "\" was not found");
                        if (!TrySetRawParameterValue(p, prop.Value, out _, out _, out var err))
                            throw new ToolFailure("parameter \"" + prop.Name + "\" could not be restored: " + err);
                    }
                });
                if (restore.Item1 != TransactionStatus.Committed)
                {
                    var reason = restore.Item2.Count > 0 ? string.Join("; ", restore.Item2.Take(2)) : "transaction rolled back (" + restore.Item1 + ")";
                    problems.Add(new JObject { ["elementId"] = id, ["reason"] = "instance was mirrored but temporary parameters could not be restored: " + reason });
                }
                else if (allWarnings.Count < 50)
                {
                    foreach (var w in restore.Item3.Take(5)) if (!allWarnings.Contains(w)) allWarnings.Add(w);
                }
            }
            work = work.Where(w => w.Item3 == null).ToList();
            var failedElements = new HashSet<long>();
            Action<int, int> processRange = null;
            processRange = (lo, hi) =>
            {
                if (lo >= hi) return;
                var col = new RevitFailureCollector();
                var added = 0;
                var lastError = "";
                var bodyFailed = false;
                var status = TransactionStatus.Uninitialized;
                using (var tx = new Transaction(doc, "RevitIntelligentChat: mirror family instances"))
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
                            var id = work[k].Item1;
                            if (failedElements.Contains(id))
                                continue;
                            try
                            {
                                var fi = doc.GetElement(MakeId(id)) as FamilyInstance;
                                if (fi == null)
                                {
                                    lastError = "FamilyInstance no longer exists";
                                    failedElements.Add(id);
                                    if (problems.Count < 200)
                                        problems.Add(new JObject { ["elementId"] = id, ["reason"] = lastError });
                                    continue;
                                }
                                var normal = work[k].Item2;
                                var plane = Plane.CreateByNormalAndOrigin(normal, fi.GetTransform().Origin);
                                ElementTransformUtils.MirrorElements(doc, new List<ElementId> { fi.Id }, plane, false);
                                added++;
                            }
                            catch (Exception ex)
                            {
                                lastError = ex.Message;
                                failedElements.Add(id);
                                if (problems.Count < 200)
                                    problems.Add(new JObject { ["elementId"] = id, ["reason"] = "mirror rejected by Revit: " + ex.Message });
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        lastError = ex.Message;
                        col.Errors.Add("EX: " + ex.Message);
                        bodyFailed = true;
                    }
                    if (bodyFailed)
                    {
                        try { if (tx.GetStatus() == TransactionStatus.Started) tx.RollBack(); } catch (Exception) { }
                        status = TransactionStatus.RolledBack;
                    }
                    else
                    {
                        try
                        {
                            status = tx.GetStatus() == TransactionStatus.Started ? tx.Commit() : tx.GetStatus();
                        }
                        catch (Exception ex)
                        {
                            col.Errors.Add("COMMIT: " + ex.Message);
                            status = tx.GetStatus();
                        }
                    }
                    if (tx.GetStatus() == TransactionStatus.Started || tx.GetStatus() == TransactionStatus.Pending)
                    {
                        try { tx.RollBack(); } catch (Exception) { }
                        if (status != TransactionStatus.Committed) status = TransactionStatus.RolledBack;
                    }
                }
                if (status == TransactionStatus.Committed)
                {
                    mirrored += added;
                    if (allWarnings.Count < 50)
                        foreach (var w in col.Warnings.Take(5)) if (!allWarnings.Contains(w)) allWarnings.Add(w);
                    return;
                }
                if (hi - lo <= 1)
                {
                    if (problems.Count < 200 && !failedElements.Contains(work[lo].Item1))
                    {
                        var reason = col.Errors.Count > 0 ? string.Join("; ", col.Errors.Take(2)) : (lastError.Length > 0 ? lastError : "transaction rolled back (" + status + ")");
                        problems.Add(new JObject { ["elementId"] = work[lo].Item1, ["reason"] = "mirror rejected by Revit: " + reason });
                        failedElements.Add(work[lo].Item1);
                    }
                    return;
                }
                var mid = lo + (hi - lo) / 2;
                processRange(lo, mid);
                processRange(mid, hi);
            };
            const int batchSize = 500;
            for (var start = 0; start < work.Count; start += batchSize)
                processRange(start, Math.Min(start + batchSize, work.Count));
            var result = new JObject
            {
                ["applied"] = mirrored > 0,
                ["mirrored"] = mirrored,
                ["requested"] = items.Count,
            };
            if (problems.Count > 0) result["problems"] = problems;
            AddWarnings(result, allWarnings);
            return result;
        }
    }
}
