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
        private static Connector FittingConnector(Document doc, JObject specification, bool requireFree = true)
        {
            var elementId = OptLong(specification, "elementId");
            var connectorId = OptInt(specification, "connectorId");
            if (!elementId.HasValue || !connectorId.HasValue) throw new ToolFailure("Each connector requires elementId and connectorId.");
            var element = doc.GetElement(MakeId(elementId.Value));
            if (element == null) throw new ToolFailure("Element not found: " + elementId.Value);
            var connector = FindConnector(element, connectorId.Value);
            if (connector == null) throw new ToolFailure("Connector " + connectorId.Value + " not found on element " + elementId.Value + ".");
            if (connector.ConnectorType != ConnectorType.End) throw new ToolFailure("Only physical end connectors are supported.");
            if (requireFree && connector.IsConnected) throw new ToolFailure("Connector " + connectorId.Value + " on element " + elementId.Value + " is already connected.");
            if (connector.Domain != Domain.DomainHvac && connector.Domain != Domain.DomainPiping)
                throw new ToolFailure("Fittings support HVAC and piping connectors only.");
            return connector;
        }

        private static JArray FittingPoint(XYZ p) => new JArray(p.X, p.Y, p.Z);

        private static JObject FittingConnectorSnapshot(Connector c)
        {
            var result = new JObject { ["owner"] = c.Owner.UniqueId, ["typeId"] = IdValue(c.Owner.GetTypeId()),
                ["id"] = c.Id, ["domain"] = c.Domain.ToString(), ["shape"] = c.Shape.ToString(),
                ["point"] = FittingPoint(c.Origin), ["axis"] = FittingPoint(c.CoordinateSystem.BasisZ) };
            if (c.Shape == ConnectorProfileType.Round) result["radius"] = c.Radius;
            else if (c.Shape == ConnectorProfileType.Rectangular || c.Shape == ConnectorProfileType.Oval)
            {
                result["width"] = c.Width; result["height"] = c.Height;
                result["basisX"] = FittingPoint(c.CoordinateSystem.BasisX);
            }
            return result;
        }

        private static JObject FittingMainSnapshot(MEPCurve main)
        {
            var curve = (main.Location as LocationCurve)?.Curve;
            if (curve == null || !curve.IsBound) throw new ToolFailure("Takeoff main must have a bounded curve.");
            return new JObject { ["owner"] = main.UniqueId, ["typeId"] = IdValue(main.GetTypeId()),
                ["start"] = FittingPoint(curve.GetEndPoint(0)), ["mid"] = FittingPoint(curve.Evaluate(0.5, true)),
                ["end"] = FittingPoint(curve.GetEndPoint(1)),
                ["ports"] = new JArray(main.ConnectorManager.Connectors.Cast<Connector>()
                    .Where(c => c.ConnectorType == ConnectorType.End).OrderBy(c => c.Id).Select(FittingConnectorSnapshot)) };
        }

        private RevitWritePlan PrepareCreateMepFittings(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var items = Objects(args, "fittings").ToList();
            if (items.Count == 0 || items.Count > 100) throw new ToolFailure("Specify between 1 and 100 fittings.");
            var used = new HashSet<string>();
            var payload = new JArray();
            var lines = new List<string>();
            foreach (var item in items)
            {
                var kind = RequiredStr(item, "kind").ToLowerInvariant();
                if (!new[] { "elbow", "transition", "union", "tee", "takeoff" }.Contains(kind)) throw new ToolFailure("Unknown fitting kind: " + kind);
                var specs = Objects(item, "connectors").ToList();
                var required = kind == "tee" ? 3 : kind == "takeoff" ? 1 : 2;
                if (specs.Count != required) throw new ToolFailure(kind + " requires " + required + " connectors.");
                var connectors = new List<Connector>();
                foreach (var spec in specs)
                {
                    var key = OptLong(spec, "elementId") + ":" + OptInt(spec, "connectorId");
                    if (!used.Add(key)) throw new ToolFailure("A connector cannot be used more than once in a plan: " + key);
                    connectors.Add(FittingConnector(doc, spec));
                }
                if (connectors.Select(c => IdValue(c.Owner.Id)).Distinct().Count() != connectors.Count)
                    throw new ToolFailure("Each connector in a fitting must belong to a different element.");
                if (connectors.Any(c => c.Domain != connectors[0].Domain)) throw new ToolFailure("Connectors have different domains.");
                var entry = new JObject { ["kind"] = kind, ["connectors"] = new JArray(specs.Select(x => x.DeepClone())) };
                entry["connectorSnapshot"] = new JArray(connectors.Select(FittingConnectorSnapshot));
                var mainLabel = "";
                if (kind == "takeoff")
                {
                    var mainId = OptLong(item, "mainElementId");
                    var main = mainId.HasValue ? doc.GetElement(MakeId(mainId.Value)) as MEPCurve : null;
                    if (!(main is Autodesk.Revit.DB.Mechanical.Duct) && !(main is Autodesk.Revit.DB.Plumbing.Pipe))
                        throw new ToolFailure("A takeoff requires mainElementId of a duct or pipe.");
                    if (main.Id == connectors[0].Owner.Id) throw new ToolFailure("Branch and main must be different elements.");
                    if (!main.ConnectorManager.Connectors.Cast<Connector>().Any(c => c.Domain == connectors[0].Domain))
                        throw new ToolFailure("Main and branch have different domains.");
                    entry["mainElementId"] = IdValue(main.Id);
                    entry["mainSnapshot"] = FittingMainSnapshot(main);
                    mainLabel = " → main " + IdValue(main.Id);
                }
                payload.Add(entry);
                lines.Add(kind + ": " + string.Join(" → ", connectors.Select(c => IdValue(c.Owner.Id) + "/" + c.Id)) + mainLabel + " (" + connectors[0].Domain + ")");
            }
            return Plan("Create MEP fittings: " + payload.Count, lines.Take(20), new JObject { ["fittings"] = payload });
        }

        private static HashSet<long> ExistingFittingIds(Document doc, Domain domain)
        {
            var category = domain == Domain.DomainHvac ? BuiltInCategory.OST_DuctFitting : BuiltInCategory.OST_PipeFitting;
            return new HashSet<long>(new FilteredElementCollector(doc).OfCategory(category)
                .WhereElementIsNotElementType().ToElementIds().Select(IdValue));
        }

        // Only follow direct physical links or newly created two-port fittings (e.g. automatic reducers).
        // Never traverse an existing network, equipment or another pre-existing fitting.
        private static bool FittingPathTo(Connector start, long targetId, HashSet<long> priorFittings)
        {
            var domain = start.Domain;
            var queue = new Queue<Connector>();
            var seen = new HashSet<string>();
            queue.Enqueue(start);
            while (queue.Count > 0 && seen.Count < 32)
            {
                var source = queue.Dequeue();
                if (!seen.Add(IdValue(source.Owner.Id) + ":" + source.Id)) continue;
                foreach (Connector other in source.AllRefs)
                {
                    if (other.Owner == null || other.Owner.Id == source.Owner.Id ||
                        !SizePhysical(other, domain) || !source.IsConnectedTo(other)) continue;
                    var id = IdValue(other.Owner.Id);
                    if (id == targetId) return true;
                    if (priorFittings.Contains(id) || !SizeFitting(other.Owner)) continue;
                    var manager = ConnectorManagerOf(other.Owner);
                    if (manager == null) continue;
                    var ends = manager.Connectors.Cast<Connector>()
                        .Where(c => SizePhysical(c, domain) && c.ConnectorType == ConnectorType.End).ToList();
                    if (ends.Count != 2) continue;
                    var far = ends.SingleOrDefault(c => c.Id != other.Id);
                    if (far != null) queue.Enqueue(far);
                }
            }
            return false;
        }

        private JObject ApplyCreateMepFittings(UIApplication app, JObject payload)
        {
            var doc = RequireDoc(app);
            var created = new JArray();
            var problems = new JArray();
            List<string> warnings;
            InTransaction(doc, "RevitIntelligentChat: MEP fittings", () =>
            {
                var index = 0;
                foreach (JObject item in (JArray)payload["fittings"])
                {
                    using (var sub = new SubTransaction(doc))
                    {
                        if (sub.Start() != TransactionStatus.Started)
                            throw new ToolFailure("Could not start fitting subtransaction; batch aborted.");
                        JObject verified = null;
                        try
                        {
                            var c = Objects(item, "connectors").Select(x => FittingConnector(doc, x)).ToList();
                            if (!JToken.DeepEquals(item["connectorSnapshot"], new JArray(c.Select(FittingConnectorSnapshot))))
                                throw new ToolFailure("Connector geometry or identity changed after preview; prepare again.");
                            var kind = (string)item["kind"];
                            var priorFittings = ExistingFittingIds(doc, c[0].Domain);
                            var mainIdForCheck = (long?)null;
                            FamilyInstance fitting;
                            if (kind == "elbow") fitting = doc.Create.NewElbowFitting(c[0], c[1]);
                            else if (kind == "transition") fitting = doc.Create.NewTransitionFitting(c[0], c[1]);
                            else if (kind == "union") fitting = doc.Create.NewUnionFitting(c[0], c[1]);
                            else if (kind == "tee") fitting = doc.Create.NewTeeFitting(c[0], c[1], c[2]);
                            else if (kind == "takeoff")
                            {
                                var mainId = OptLong(item, "mainElementId");
                                var main = mainId.HasValue ? doc.GetElement(MakeId(mainId.Value)) as MEPCurve : null;
                                if (main == null || main.Id == c[0].Owner.Id ||
                                    (!(main is Autodesk.Revit.DB.Mechanical.Duct) && !(main is Autodesk.Revit.DB.Plumbing.Pipe)) ||
                                    !main.ConnectorManager.Connectors.Cast<Connector>().Any(x => x.Domain == c[0].Domain))
                                    throw new ToolFailure("Takeoff main is missing, invalid or incompatible with the branch.");
                                if (!JToken.DeepEquals(item["mainSnapshot"], FittingMainSnapshot(main)))
                                    throw new ToolFailure("Takeoff main changed after preview; prepare again.");
                                mainIdForCheck = IdValue(main.Id);
                                fitting = doc.Create.NewTakeoffFitting(c[0], main);
                            }
                            else throw new ToolFailure("Unknown fitting kind: " + kind);
                            if (fitting == null) throw new ToolFailure("Revit did not create the fitting.");
                            doc.Regenerate();
                            var id = IdValue(fitting.Id);
                            if (priorFittings.Contains(id)) throw new ToolFailure("Revit did not return a new fitting.");
                            var current = Objects(item, "connectors").Select(x => FittingConnector(doc, x, false)).ToList();
                            if (!current.All(x => FittingPathTo(x, id, priorFittings)))
                                throw new ToolFailure("Could not verify a physical path from every selected connector to the new fitting.");
                            if (mainIdForCheck.HasValue)
                            {
                                var manager = ConnectorManagerOf(doc.GetElement(MakeId(id)));
                                if (manager == null || !manager.Connectors.Cast<Connector>()
                                    .Where(x => SizePhysical(x, current[0].Domain))
                                    .Any(x => FittingPathTo(x, mainIdForCheck.Value, priorFittings)))
                                    throw new ToolFailure("Could not verify a physical connection from the takeoff to the selected main.");
                            }
                            verified = new JObject { ["index"] = index, ["kind"] = kind, ["id"] = id };
                        }
                        catch (Exception ex) when (!(ex is Autodesk.Revit.Exceptions.RegenerationFailedException))
                        {
                            if (sub.GetStatus() != TransactionStatus.Started || sub.RollBack() != TransactionStatus.RolledBack)
                                throw new ToolFailure("Fitting subtransaction could not be rolled back; batch aborted.");
                            problems.Add(new JObject { ["index"] = index, ["kind"] = item["kind"].DeepClone(), ["reason"] = ex.Message });
                        }
                        // Commit failures are not item failures: abort enclosing transaction.
                        if (verified != null)
                        {
                            if (sub.Commit() != TransactionStatus.Committed)
                                throw new ToolFailure("Fitting subtransaction commit failed; batch aborted.");
                            created.Add(verified);
                        }
                    }
                    index++;
                }
                return 0;
            }, out warnings);
            var result = new JObject { ["applied"] = created.Count > 0, ["created"] = created, ["problems"] = problems };
            AddWarnings(result, warnings);
            return result;
        }
    }
}
