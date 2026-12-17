using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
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
        private static ConnectorManager AlignConnectorManager(Element element)
        {
            try
            {
                if (element is Pipe pipe) return pipe.ConnectorManager;
                if (element is FamilyInstance fi && fi.MEPModel != null) return fi.MEPModel.ConnectorManager;
            }
            catch (Exception) { }
            return null;
        }

        private static List<Connector> AlignConnectors(Element element)
        {
            var result = new List<Connector>();
            var manager = AlignConnectorManager(element);
            if (manager == null) return result;
            try
            {
                foreach (Connector c in manager.Connectors) result.Add(c);
            }
            catch (Exception) { }
            return result;
        }

        private static Connector AlignFindConnector(Document doc, long elementId, int connectorId)
        {
            var element = doc.GetElement(MakeId(elementId));
            if (element == null) return null;
            foreach (var c in AlignConnectors(element))
                if (c.Id == connectorId) return c;
            return null;
        }

        private static Connector AlignNearestOpenConnector(Document doc, long elementId, XYZ near, double toleranceMm)
        {
            var element = doc.GetElement(MakeId(elementId));
            if (element == null) return null;
            Connector best = null;
            var bestDistance = double.MaxValue;
            foreach (var c in AlignConnectors(element))
            {
                if (c.IsConnected) continue;
                var distance = c.Origin.DistanceTo(near);
                if (distance < bestDistance)
                {
                    bestDistance = distance;
                    best = c;
                }
            }
            return best != null && bestDistance * 304.8 <= toleranceMm ? best : null;
        }

        private static double[] AlignNorm(double[] v)
        {
            var len = Math.Sqrt(v[0] * v[0] + v[1] * v[1] + v[2] * v[2]);
            return len > 1e-15 ? new[] { v[0] / len, v[1] / len, v[2] / len } : new[] { 0.0, 0.0, 0.0 };
        }

        private static double AlignDot(double[] a, double[] b)
        {
            return a[0] * b[0] + a[1] * b[1] + a[2] * b[2];
        }

        private static double[] AlignCross(double[] a, double[] b)
        {
            return new[] { a[1] * b[2] - a[2] * b[1], a[2] * b[0] - a[0] * b[2], a[0] * b[1] - a[1] * b[0] };
        }

        private static double[][] AlignOrtho(double[][] columns)
        {
            var bx = AlignNorm(columns[0]);
            var by0 = columns[1];
            var d = AlignDot(by0, bx);
            var by = AlignNorm(new[] { by0[0] - d * bx[0], by0[1] - d * bx[1], by0[2] - d * bx[2] });
            var bz0 = columns[2];
            var dx = AlignDot(bz0, bx);
            var dy = AlignDot(bz0, by);
            var bz = AlignNorm(new[] { bz0[0] - dx * bx[0] - dy * by[0], bz0[1] - dx * bx[1] - dy * by[1], bz0[2] - dx * bx[2] - dy * by[2] });
            return new[] { bx, by, bz };
        }

        private static void AlignRelativeRotation(double[][] targetBasis, double[][] currentBasis, out double angleDegrees, out double[] axis)
        {
            var images = new double[3][];
            for (var j = 0; j < 3; j++)
            {
                var w = new double[3];
                for (var k = 0; k < 3; k++)
                {
                    var component = currentBasis[k][j];
                    for (var i = 0; i < 3; i++) w[i] += targetBasis[k][i] * component;
                }
                images[j] = w;
            }
            var m = new double[3][];
            for (var i = 0; i < 3; i++) m[i] = new[] { images[0][i], images[1][i], images[2][i] };
            var trace = m[0][0] + m[1][1] + m[2][2];
            angleDegrees = Math.Acos(Math.Max(-1.0, Math.Min(1.0, (trace - 1.0) / 2.0))) * 180.0 / Math.PI;
            axis = null;
            var sin = Math.Sin(angleDegrees * Math.PI / 180.0);
            if (angleDegrees > 1e-4 && Math.Abs(sin) > 1e-6)
            {
                var ax = new[] { (m[2][1] - m[1][2]) / (2 * sin), (m[0][2] - m[2][0]) / (2 * sin), (m[1][0] - m[0][1]) / (2 * sin) };
                var norm = Math.Sqrt(AlignDot(ax, ax));
                if (norm > 1e-8) axis = new[] { ax[0] / norm, ax[1] / norm, ax[2] / norm };
            }
        }

        private static string AlignConnectorKey(long aId, int aConn, long bId, int bConn)
        {
            return (aId < bId || (aId == bId && aConn <= bConn)) ? aId + ":" + aConn + "-" + bId + ":" + bConn : bId + ":" + bConn + "-" + aId + ":" + aConn;
        }

        private RevitWritePlan PrepareAlignMepGeometry(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var instances = Objects(args, "instances").ToList();
            var pipes = Objects(args, "pipes").ToList();
            var preserveConnections = Bool(args, "preserveConnections", false);
            if (instances.Count == 0 && pipes.Count == 0)
                throw new ToolFailure("Provide at least one instance or pipe to align.");
            var payloadItems = new JArray();
            var payloadPipes = new JArray();
            var lines = new List<string>();
            foreach (var item in instances)
            {
                var id = OptLong(item, "elementId");
                if (!id.HasValue) throw new ToolFailure("Each instance requires elementId.");
                var element = doc.GetElement(MakeId(id.Value));
                if (element == null || !(element is FamilyInstance))
                    throw new ToolFailure("Element " + id.Value + " is not a family instance.");
                if (item["origin"] == null || item["basisX"] == null || item["basisY"] == null || item["basisZ"] == null)
                    throw new ToolFailure("Each instance requires origin, basisX, basisY and basisZ.");
                var origin = ToXyz(item["origin"]);
                var bx = NormalizeVector(ToVector(item["basisX"]));
                var by = NormalizeVector(ToVector(item["basisY"]));
                var bz = NormalizeVector(ToVector(item["basisZ"]));
                if (bx == null || by == null || bz == null)
                    throw new ToolFailure("Basis vectors for element " + id.Value + " must be non-zero.");
                if (Math.Abs(bx.DotProduct(by)) > 0.02 || Math.Abs(bx.DotProduct(bz)) > 0.02 || Math.Abs(by.DotProduct(bz)) > 0.02)
                    throw new ToolFailure("Basis vectors for element " + id.Value + " must be mutually perpendicular.");
                var det = bx.X * (by.Y * bz.Z - by.Z * bz.Y) - bx.Y * (by.X * bz.Z - by.Z * bz.X) + bx.Z * (by.X * bz.Y - by.Y * bz.X);
                if (det < 0.9)
                    throw new ToolFailure("Basis vectors for element " + id.Value + " must form a right-handed frame.");
                var mirrorCopy = Bool(item, "mirrorCopy", false);
                if (preserveConnections && mirrorCopy)
                    throw new ToolFailure("mirrorCopy cannot be combined with preserveConnections=true: mirror copies replace the instance and its connections.");
                payloadItems.Add(new JObject
                {
                    ["elementId"] = id.Value,
                    ["origin"] = new JArray(ToMm(origin.X), ToMm(origin.Y), ToMm(origin.Z)),
                    ["basisX"] = new JArray(bx.X, bx.Y, bx.Z),
                    ["basisY"] = new JArray(by.X, by.Y, by.Z),
                    ["basisZ"] = new JArray(bz.X, bz.Y, bz.Z),
                    ["mirrorCopy"] = mirrorCopy,
                });
                if (lines.Count < 12)
                    lines.Add("#" + id.Value + " -> " + PointJson(origin).ToString(Newtonsoft.Json.Formatting.None) + (mirrorCopy ? " (mirror-copy rotation)" : ""));
            }
            foreach (var item in pipes)
            {
                var id = OptLong(item, "elementId");
                if (!id.HasValue) throw new ToolFailure("Each pipe requires elementId.");
                var element = doc.GetElement(MakeId(id.Value));
                if (element == null || !(element is Pipe))
                    throw new ToolFailure("Element " + id.Value + " is not a pipe.");
                if (item["start"] == null || item["end"] == null)
                    throw new ToolFailure("Pipe " + id.Value + " requires start and end points.");
                var start = ToXyz(item["start"]);
                var end = ToXyz(item["end"]);
                if (start.DistanceTo(end) <= doc.Application.ShortCurveTolerance)
                    throw new ToolFailure("Pipe " + id.Value + " start and end are too close.");
                payloadPipes.Add(new JObject
                {
                    ["elementId"] = id.Value,
                    ["start"] = new JArray(ToMm(start.X), ToMm(start.Y), ToMm(start.Z)),
                    ["end"] = new JArray(ToMm(end.X), ToMm(end.Y), ToMm(end.Z)),
                });
                if (lines.Count < 20)
                    lines.Add("Pipe #" + id.Value + " -> " + PointJson(start).ToString(Newtonsoft.Json.Formatting.None) + " .. " + PointJson(end).ToString(Newtonsoft.Json.Formatting.None));
            }
            if (preserveConnections) lines.Add("Preserve existing MEP connections (no disconnect/reconnect).");
            if (instances.Count + pipes.Count > 20) lines.Add("... and " + (instances.Count + pipes.Count - 20) + " more targets");
            return Plan("Align MEP geometry: " + instances.Count + " instance(s), " + pipes.Count + " pipe(s)", lines, new JObject { ["instances"] = payloadItems, ["pipes"] = payloadPipes, ["preserveConnections"] = preserveConnections });
        }

        private JObject ApplyAlignMepGeometry(UIApplication app, JObject payload)
        {
            var doc = RequireDoc(app);
            var instanceItems = ((payload["instances"] as JArray) ?? new JArray()).Cast<JObject>().ToList();
            var pipeItems = ((payload["pipes"] as JArray) ?? new JArray()).Cast<JObject>().ToList();
            var preserveConnections = payload["preserveConnections"] != null && (bool)payload["preserveConnections"];
            var affected = new HashSet<long>();
            foreach (var item in instanceItems) affected.Add((long)item["elementId"]);
            foreach (var item in pipeItems) affected.Add((long)item["elementId"]);

            var pairs = new List<long[]>();
            var seenPairs = new HashSet<string>();
            var skippedPartnerPairs = 0;
            if (!preserveConnections)
            foreach (var elementId in affected)
            {
                var element = doc.GetElement(MakeId(elementId));
                if (element == null) continue;
                foreach (var connector in AlignConnectors(element))
                {
                    if (!connector.IsConnected) continue;
                    try
                    {
                        foreach (Connector other in connector.AllRefs)
                        {
                            if (other == null || other.Owner == null) continue;
                            var otherId = IdValue(other.Owner.Id);
                            if (otherId == elementId) continue;
                            var otherElement = doc.GetElement(other.Owner.Id);
                            if (otherElement is PipeInsulation) continue;
                            if (!(otherElement is Pipe) && !(otherElement is FamilyInstance))
                            {
                                skippedPartnerPairs++;
                                continue;
                            }
                            if (!seenPairs.Add(AlignConnectorKey(elementId, connector.Id, otherId, other.Id))) continue;
                            pairs.Add(new[] { elementId, (long)connector.Id, otherId, (long)other.Id });
                        }
                    }
                    catch (Exception) { }
                }
            }

            var result = new JObject();
            List<string> warnings;
            result = InTransaction(doc, "RevitIntelligentChat: align MEP geometry", () =>
            {
                var disconnected = 0;
                if (!preserveConnections)
                foreach (var pair in pairs)
                {
                    var ca = AlignFindConnector(doc, pair[0], (int)pair[1]);
                    var cb = AlignFindConnector(doc, pair[2], (int)pair[3]);
                    if (ca == null || cb == null) continue;
                    if (!ca.IsConnectedTo(cb) && !cb.IsConnectedTo(ca)) continue;
                    ca.DisconnectFrom(cb);
                    disconnected++;
                }

                var replacements = new Dictionary<long, long>();
                var replacementJson = new JArray();
                var alignedInstances = 0;
                var temporarilyPinned = new List<ElementId>();
                foreach (var item in instanceItems)
                {
                    var id = (long)item["elementId"];
                    var fi = doc.GetElement(MakeId(id)) as FamilyInstance;
                    if (fi == null) throw new ToolFailure("FamilyInstance " + id + " is no longer available.");
                    var targetOrigin = ToXyz(item["origin"]);
                    var tb = AlignOrtho(new[] { Vec(item["basisX"]), Vec(item["basisY"]), Vec(item["basisZ"]) });
                    var current = fi.GetTransform();
                    var ab = AlignOrtho(new[] { new[] { current.BasisX.X, current.BasisX.Y, current.BasisX.Z }, new[] { current.BasisY.X, current.BasisY.Y, current.BasisY.Z }, new[] { current.BasisZ.X, current.BasisZ.Y, current.BasisZ.Z } });
                    double angle;
                    double[] axis;
                    AlignRelativeRotation(tb, ab, out angle, out axis);
                    var translation = targetOrigin - current.Origin;
                    var translationMm = translation.GetLength() * 304.8;
                    var mirrorCopy = item["mirrorCopy"] != null && (bool)item["mirrorCopy"];
                    if (preserveConnections)
                    {
                        // Moving/rotating a takeoff fitting drags its connected trunk-pipe network unless the host trunk is pinned
                        // during the transform. The tap connector (id > 1 on the pipe) identifies the host trunk pipe.
                        foreach (var connector in AlignConnectors(fi))
                        {
                            if (!connector.IsConnected) continue;
                            try
                            {
                                foreach (Connector other in connector.AllRefs)
                                {
                                    if (other == null || other.Owner == null || other.Owner.Id == fi.Id) continue;
                                    if (other.Id <= 1) continue;
                                    if (!(other.Owner is Pipe)) continue;
                                    var host = doc.GetElement(other.Owner.Id);
                                    if (host != null && !host.Pinned)
                                    {
                                        host.Pinned = true;
                                        temporarilyPinned.Add(host.Id);
                                    }
                                }
                            }
                            catch (Exception) { }
                        }
                    }
                    if (mirrorCopy && angle > 0.005 && axis != null)
                    {
                        var u = Math.Abs(axis[0]) < 0.9 ? new[] { 1.0, 0.0, 0.0 } : new[] { 0.0, 1.0, 0.0 };
                        var du = AlignDot(u, axis);
                        u = AlignNorm(new[] { u[0] - du * axis[0], u[1] - du * axis[1], u[2] - du * axis[2] });
                        var v = AlignCross(axis, u);
                        var half = angle * Math.PI / 360.0;
                        var n1 = u;
                        var n2 = AlignNorm(new[] { Math.Cos(half) * u[0] + Math.Sin(half) * v[0], Math.Cos(half) * u[1] + Math.Sin(half) * v[1], Math.Cos(half) * u[2] + Math.Sin(half) * v[2] });
                        var p1 = Plane.CreateByNormalAndOrigin(new XYZ(n1[0], n1[1], n1[2]), targetOrigin);
                        var copied1 = ElementTransformUtils.MirrorElements(doc, new List<ElementId> { fi.Id }, p1, true);
                        if (copied1 == null || copied1.Count == 0) throw new ToolFailure("Mirror copy for element " + id + " was not created.");
                        var firstCopyId = copied1.First();
                        var p2 = Plane.CreateByNormalAndOrigin(new XYZ(n2[0], n2[1], n2[2]), targetOrigin);
                        var copied2 = ElementTransformUtils.MirrorElements(doc, new List<ElementId> { firstCopyId }, p2, true);
                        if (copied2 == null || copied2.Count == 0) throw new ToolFailure("Second mirror copy for element " + id + " was not created.");
                        var finalId = copied2.First();
                        var finalInstance = doc.GetElement(finalId) as FamilyInstance;
                        if (finalInstance == null) throw new ToolFailure("Mirror-replaced instance " + id + " is not available.");
                        var finalDelta = targetOrigin - finalInstance.GetTransform().Origin;
                        if (finalDelta.GetLength() * 304.8 > 0.0001)
                            ElementTransformUtils.MoveElement(doc, finalId, finalDelta);
                        doc.Delete(firstCopyId);
                        doc.Delete(fi.Id);
                        replacements[id] = IdValue(finalId);
                        replacementJson.Add(new JObject { ["oldId"] = id, ["newId"] = IdValue(finalId), ["mirrorCopies"] = 2 });
                        alignedInstances++;
                        continue;
                    }
                    if (translationMm > 0.001)
                        ElementTransformUtils.MoveElement(doc, fi.Id, translation);
                    if (angle > 0.005 && axis != null)
                    {
                        var ax = new XYZ(axis[0], axis[1], axis[2]);
                        ElementTransformUtils.RotateElement(doc, fi.Id, Line.CreateUnbound(targetOrigin, ax), angle * Math.PI / 180.0);
                    }
                    alignedInstances++;
                }

                var alignedPipes = 0;
                foreach (var item in pipeItems)
                {
                    var id = (long)item["elementId"];
                    var pipe = doc.GetElement(MakeId(id)) as Pipe;
                    if (pipe == null) throw new ToolFailure("Pipe " + id + " is no longer available.");
                    var location = pipe.Location as LocationCurve;
                    if (location == null) throw new ToolFailure("Pipe " + id + " has no location curve.");
                    location.Curve = Line.CreateBound(ToXyz(item["start"]), ToXyz(item["end"]));
                    alignedPipes++;
                }
                doc.Regenerate();

                foreach (var pinnedId in temporarilyPinned)
                {
                    try
                    {
                        var host = doc.GetElement(pinnedId);
                        if (host != null) host.Pinned = false;
                    }
                    catch (Exception) { }
                }

                var restored = 0;
                var reconnectSkipped = 0;
                var reconnectFailures = new JArray();
                var fallbackUsed = 0;
                if (!preserveConnections)
                foreach (var pair in pairs)
                {
                    var aId = replacements.ContainsKey(pair[0]) ? replacements[pair[0]] : pair[0];
                    var bId = replacements.ContainsKey(pair[2]) ? replacements[pair[2]] : pair[2];
                    var ca = AlignFindConnector(doc, aId, (int)pair[1]);
                    var cb = AlignFindConnector(doc, bId, (int)pair[3]);
                    if (ca == null && cb != null)
                    {
                        ca = AlignNearestOpenConnector(doc, aId, cb.Origin, 2.0);
                        if (ca != null) fallbackUsed++;
                    }
                    else if (cb == null && ca != null)
                    {
                        cb = AlignNearestOpenConnector(doc, bId, ca.Origin, 2.0);
                        if (cb != null) fallbackUsed++;
                    }
                    if (ca == null || cb == null)
                    {
                        reconnectSkipped++;
                        reconnectFailures.Add(new JObject { ["elementId"] = pair[0], ["connectorId"] = pair[1], ["otherElementId"] = pair[2], ["otherConnectorId"] = pair[3], ["reason"] = "connector is no longer available" });
                        continue;
                    }
                    try
                    {
                        if (ca.IsConnected && cb.IsConnected && ca.IsConnectedTo(cb)) { restored++; continue; }
                        if (ca.IsConnected || cb.IsConnected)
                        {
                            reconnectSkipped++;
                            reconnectFailures.Add(new JObject { ["elementId"] = pair[0], ["connectorId"] = pair[1], ["otherElementId"] = pair[2], ["otherConnectorId"] = pair[3], ["reason"] = "connector is already connected to another connector" });
                            continue;
                        }
                        ca.ConnectTo(cb);
                        if (ca.IsConnectedTo(cb)) restored++;
                        else
                        {
                            reconnectSkipped++;
                            reconnectFailures.Add(new JObject { ["elementId"] = pair[0], ["connectorId"] = pair[1], ["otherElementId"] = pair[2], ["otherConnectorId"] = pair[3], ["reason"] = "ConnectTo did not connect the pair" });
                        }
                    }
                    catch (Exception ex)
                    {
                        reconnectSkipped++;
                        reconnectFailures.Add(new JObject { ["elementId"] = pair[0], ["connectorId"] = pair[1], ["otherElementId"] = pair[2], ["otherConnectorId"] = pair[3], ["reason"] = ex.Message });
                    }
                }
                return new JObject
                {
                    ["applied"] = true,
                    ["instancesAligned"] = alignedInstances,
                    ["pipesAligned"] = alignedPipes,
                    ["replacements"] = replacementJson,
                    ["connections"] = new JObject
                    {
                        ["pairs"] = pairs.Count,
                        ["preserved"] = preserveConnections,
                        ["disconnected"] = disconnected,
                        ["restored"] = restored,
                        ["unrestored"] = reconnectSkipped,
                        ["fallbackConnectors"] = fallbackUsed,
                        ["skippedPartnerPairs"] = skippedPartnerPairs,
                        ["unrestoredDetails"] = new JArray(reconnectFailures.Take(50)),
                    },
                };
            }, out warnings);
            AddWarnings(result, warnings);
            return result;
        }

        private static double[] Vec(JToken token)
        {
            if (token is JArray arr && arr.Count >= 3)
                return new[] { arr[0].Value<double>(), arr[1].Value<double>(), arr[2].Value<double>() };
            return new[] { token["x"].Value<double>(), token["y"].Value<double>(), token["z"].Value<double>() };
        }
    }
}
