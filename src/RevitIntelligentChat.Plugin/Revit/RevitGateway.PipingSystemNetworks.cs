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
        [ThreadStatic]
        private static List<string> _pipingNetworkSoftErrors;

        private static void SoftCatch(Exception ex)
        {
            var list = _pipingNetworkSoftErrors;
            if (list == null)
                return; // soft errors are collected only during ApplyAssignPipingSystemNetworks
            var message = ex == null ? "unknown error" : ex.GetType().Name + ": " + ex.Message;
            if (!list.Contains(message) && list.Count < 50) list.Add(message);
        }

        private sealed class PipingNetworkSeedPlan
        {
            public List<long> ComponentElements = new List<long>();
            public List<long> MemberElements = new List<long>();
            public long SeedElementId;
            public int SeedConnectorId;
            public bool BreakConnection;
            public long MateElementId;
            public int MateConnectorId;
            public FamilyInstance TempFixture;
            public ElementId TempReferencePlaneId;
            public Connector TempConnector;
            public int MemberCount;
            public bool HasBoundary;
        }

        private static List<Connector> PipingNetworkPipingConnectors(Element element)
        {
            var result = new List<Connector>();
            if (element == null) return result;
            try
            {
                ConnectorManager manager = null;
                var pipe = element as Pipe;
                if (pipe != null) manager = pipe.ConnectorManager;
                else
                {
                    var fi = element as FamilyInstance;
                    if (fi != null && fi.MEPModel != null) manager = fi.MEPModel.ConnectorManager;
                }
                if (manager != null)
                    foreach (Connector c in manager.Connectors)
                    {
                        try { if (c.Domain == Domain.DomainPiping) result.Add(c); }
                        catch (Exception ex) { SoftCatch(ex); }
                    }
            }
            catch (Exception ex) { SoftCatch(ex); }
            return result;
        }

        private static bool IsPipingNetworkTerminalElement(Element element)
        {
            if (element == null || element.Category == null) return false;
            var cat = IdValue(element.Category.Id);
            return cat == (long)BuiltInCategory.OST_MechanicalEquipment || cat == (long)BuiltInCategory.OST_PlumbingFixtures;
        }

        private static bool IsPipingNetworkElement(Element element)
        {
            if (element == null) return false;
            if (element is PipingSystem) return false;
            if (element is Pipe) return true;
            if (element is FamilyInstance)
            {
                var fi = (FamilyInstance)element;
                if (fi.Category == null) return false;
                var cat = IdValue(fi.Category.Id);
                return cat == (long)BuiltInCategory.OST_PipeFitting
                    || cat == (long)BuiltInCategory.OST_PipeAccessory
                    || cat == (long)BuiltInCategory.OST_MechanicalEquipment
                    || cat == (long)BuiltInCategory.OST_PlumbingFixtures
                    || cat == (long)BuiltInCategory.OST_FlexPipeCurves;
            }
            return false;
        }

        private static XYZ PipingNetworkConnectorAxis(Connector connector)
        {
            try
            {
                var d = connector.CoordinateSystem.BasisZ;
                if (d != null && d.GetLength() > 1e-9) return d.Normalize();
            }
            catch (Exception ex) { SoftCatch(ex); }
            return new XYZ(0, 0, -1);
        }

        private static XYZ RotatePipingNetworkVector(XYZ v, XYZ axisUnit, double angle)
        {
            double cos = Math.Cos(angle);
            double sin = Math.Sin(angle);
            return v * cos + axisUnit.CrossProduct(v) * sin + axisUnit * (axisUnit.DotProduct(v) * (1.0 - cos));
        }

        private static PipeSystemType? PipingNetworkConnectorType(MEPSystemClassification classification)
        {
            PipeSystemType pst;
            if (Enum.TryParse(classification.ToString(), true, out pst) && pst != PipeSystemType.UndefinedSystemType)
                return pst;
            return null;
        }

        private static FamilySymbol FindPipingNetworkFixtureSymbol(Document doc, PipeSystemType pst)
        {
            foreach (var bic in new[] { BuiltInCategory.OST_PlumbingFixtures, BuiltInCategory.OST_MechanicalEquipment })
            {
                foreach (FamilyInstance fi in new FilteredElementCollector(doc).OfCategory(bic).WhereElementIsNotElementType().OfType<FamilyInstance>())
                {
                    try
                    {
                        if (fi.Symbol == null) continue;
                        var has = PipingNetworkPipingConnectors(fi).Any(c => c.PipeSystemType == pst);
                        if (!has) continue;
                        if (fi.Symbol.Family != null && fi.Symbol.Family.FamilyPlacementType == FamilyPlacementType.WorkPlaneBased)
                            return fi.Symbol;
                        if (fi.Symbol.Family == null) continue;
                    }
                    catch (Exception ex) { SoftCatch(ex); }
                }
            }
            // Fallback: any symbol with the connector type, even if not WorkPlaneBased.
            foreach (var bic in new[] { BuiltInCategory.OST_PlumbingFixtures, BuiltInCategory.OST_MechanicalEquipment })
            {
                foreach (FamilyInstance fi in new FilteredElementCollector(doc).OfCategory(bic).WhereElementIsNotElementType().OfType<FamilyInstance>())
                {
                    try
                    {
                        if (fi.Symbol != null && PipingNetworkPipingConnectors(fi).Any(c => c.PipeSystemType == pst))
                            return fi.Symbol;
                    }
                    catch (Exception ex) { SoftCatch(ex); }
                }
            }
            return null;
        }

        private static Tuple<XYZ, XYZ> MeasurePipingNetworkFixtureFrame(Document doc, FamilySymbol symbol, PipeSystemType pst)
        {
            if (!symbol.IsActive) { symbol.Activate(); doc.Regenerate(); }
            var view = ReferencePlaneView(doc);
            if (view == null) throw new ToolFailure("No view is available to host a temporary reference plane.");
            var refPlane = doc.Create.NewReferencePlane2(new XYZ(0, 0, 0), new XYZ(2, 0, 0), new XYZ(0, 2, 0), view);
            if (refPlane == null) throw new ToolFailure("Could not create a temporary reference plane.");
            FamilyInstance instance = null;
            try
            {
                instance = doc.Create.NewFamilyInstance(refPlane.GetReference(), new XYZ(0, 0, 0), new XYZ(1, 0, 0), symbol);
                doc.Regenerate();
                var connector = PipingNetworkPipingConnectors(instance).FirstOrDefault(c => c.PipeSystemType == pst);
                if (connector == null) throw new ToolFailure("The temporary fixture symbol \"" + symbol.Name + "\" has no piping connector of type " + pst + ".");
                var offset = connector.Origin;
                var dir = PipingNetworkConnectorAxis(connector);
                return Tuple.Create(offset, dir);
            }
            finally
            {
                try { if (instance != null && instance.IsValidObject) doc.Delete(instance.Id); } catch (Exception ex) { SoftCatch(ex); }
                try { if (refPlane != null && refPlane.IsValidObject) doc.Delete(refPlane.Id); } catch (Exception ex) { SoftCatch(ex); }
            }
        }

        private static FamilyInstance PlacePipingNetworkFixture(Document doc, FamilySymbol symbol, Connector seed, Tuple<XYZ, XYZ> localFrame, PipeSystemType pst, out ElementId refPlaneId, out Connector placedConnector)
        {
            refPlaneId = ElementId.InvalidElementId;
            placedConnector = null;
            if (!symbol.IsActive) { symbol.Activate(); doc.Regenerate(); }
            var view = ReferencePlaneView(doc);
            if (view == null) throw new ToolFailure("No view is available to host a temporary reference plane.");
            var localOffset = localFrame.Item1;
            var localDir = localFrame.Item2;
            var desired = (-PipingNetworkConnectorAxis(seed)).Normalize();
            double dot = Math.Max(-1.0, Math.Min(1.0, localDir.DotProduct(desired)));
            var axis = localDir.CrossProduct(desired);
            double angle;
            if (axis.GetLength() < 1e-8)
            {
                if (dot > 0) { axis = new XYZ(1, 0, 0); angle = 0; }
                else
                {
                    var perp = localDir.CrossProduct(new XYZ(1, 0, 0));
                    if (perp.GetLength() < 1e-8) perp = localDir.CrossProduct(new XYZ(0, 1, 0));
                    axis = perp.Normalize();
                    angle = Math.PI;
                }
            }
            else
            {
                axis = axis.Normalize();
                angle = Math.Acos(dot);
            }
            var worldX = RotatePipingNetworkVector(new XYZ(1, 0, 0), axis, angle);
            var worldY = RotatePipingNetworkVector(new XYZ(0, 1, 0), axis, angle);
            var worldZ = RotatePipingNetworkVector(new XYZ(0, 0, 1), axis, angle);
            var worldOffset = worldX * localOffset.X + worldY * localOffset.Y + worldZ * localOffset.Z;
            var location = seed.Origin - worldOffset;
            var refPlane = doc.Create.NewReferencePlane2(location, location + worldX * 2.0, location + worldY * 2.0, view);
            if (refPlane == null) throw new ToolFailure("Could not create a temporary reference plane for a fixture seed.");
            refPlaneId = refPlane.Id;
            var instance = doc.Create.NewFamilyInstance(refPlane.GetReference(), location, worldX, symbol);
            if (instance == null) throw new ToolFailure("Could not place a temporary fixture seed.");
            doc.Regenerate();
            placedConnector = PipingNetworkPipingConnectors(instance).FirstOrDefault(c => c.PipeSystemType == pst);
            if (placedConnector == null)
                throw new ToolFailure("The placed temporary fixture has no connector of type " + pst + ".");
            return instance;
        }

        private static bool ContainsPipingSystemName(string paramValue, string name)
        {
            if (string.IsNullOrEmpty(paramValue) || string.IsNullOrEmpty(name)) return false;
            foreach (var part in paramValue.Split(','))
                if (string.Equals(part.Trim(), name, StringComparison.Ordinal)) return true;
            return false;
        }

        private static string PipingNetworkSystemName(Element element)
        {
            try
            {
                var p = element != null ? element.get_Parameter(BuiltInParameter.RBS_SYSTEM_NAME_PARAM) : null;
                return p != null ? (p.AsString() ?? p.AsValueString() ?? "") : "";
            }
            catch (Exception ex) { SoftCatch(ex); return ""; }
        }

        private static List<PipingNetworkSeedPlan> PlanPipingNetworkSeeds(Document doc, HashSet<long> memberIds, HashSet<string> memberConnectorKeys, HashSet<string> boundaryNodeKeys)
        {
            var memberElements = new List<Element>();
            foreach (var id in memberIds)
            {
                var e = doc.GetElement(MakeId(id));
                if (e == null) throw new ToolFailure("Member element " + id + " was not found.");
                if (PipingNetworkPipingConnectors(e).Count == 0)
                    throw new ToolFailure("Member element " + id + " has no piping connectors.");
                memberElements.Add(e);
            }
            // Connector node graph: key = elementId:connectorId.
            var queue = new Queue<Tuple<long, int>>();
            var visited = new HashSet<string>(StringComparer.Ordinal);
            var components = new List<PipingNetworkSeedPlan>();
            // Collect all start connector refs from requested members, allowing optional explicit connector selection.
            var starts = new List<Tuple<long, int>>();
            foreach (var e in memberElements)
                foreach (var c in PipingNetworkPipingConnectors(e))
                {
                    var key = IdValue(e.Id) + ":" + c.Id;
                    if (memberConnectorKeys.Count > 0 && !memberConnectorKeys.Contains(key)) continue;
                    starts.Add(Tuple.Create(IdValue(e.Id), c.Id));
                }
            if (starts.Count == 0)
                throw new ToolFailure("No selected piping connectors were found on the member elements.");
            foreach (var start in starts)
            {
                var startKey = start.Item1 + ":" + start.Item2;
                if (visited.Contains(startKey)) continue;
                var plan = new PipingNetworkSeedPlan();
                var compElementSet = new HashSet<long>();
                var compNodeObjects = new List<Tuple<Element, Connector>>();
                queue.Enqueue(start);
                visited.Add(startKey);
                while (queue.Count > 0)
                {
                    var item = queue.Dequeue();
                    var owner = doc.GetElement(MakeId(item.Item1));
                    if (owner == null || !IsPipingNetworkElement(owner)) continue;
                    var connector = PipingNetworkPipingConnectors(owner).FirstOrDefault(c => c.Id == item.Item2);
                    if (connector == null) continue;
                    if (boundaryNodeKeys != null && boundaryNodeKeys.Contains(item.Item1 + ":" + item.Item2)) plan.HasBoundary = true;
                    compElementSet.Add(item.Item1);
                    compNodeObjects.Add(Tuple.Create(owner, connector));
                    if (!IsPipingNetworkTerminalElement(owner))
                    {
                        foreach (var sibling in PipingNetworkPipingConnectors(owner))
                        {
                            if (sibling.Id == connector.Id) continue;
                            var skey = item.Item1 + ":" + sibling.Id;
                            if (visited.Add(skey)) queue.Enqueue(Tuple.Create(item.Item1, sibling.Id));
                        }
                    }
                    List<Connector> refs;
                    try { refs = connector.AllRefs.Cast<Connector>().ToList(); } catch (Exception ex) { SoftCatch(ex); refs = new List<Connector>(); }
                    foreach (var mate in refs)
                    {
                        if (mate == null) continue;
                        Element mateOwner = null;
                        try { mateOwner = mate.Owner; } catch (Exception ex) { SoftCatch(ex); }
                        if (mateOwner == null || !IsPipingNetworkElement(mateOwner)) continue;
                        var mateOwnerId = IdValue(mateOwner.Id);
                        if (!memberIds.Contains(mateOwnerId)) continue;
                        var mkey = mateOwnerId + ":" + mate.Id;
                        if (!visited.Add(mkey)) continue;
                        queue.Enqueue(Tuple.Create(IdValue(mateOwner.Id), mate.Id));
                    }
                }
                plan.ComponentElements = compElementSet.OrderBy(x => x).ToList();
                plan.MemberElements = compElementSet.Where(memberIds.Contains).OrderBy(x => x).ToList();
                // Prefer an open connector on a member element, then an open connector anywhere in the component.
                Tuple<Element, Connector> open = null;
                foreach (var pair in compNodeObjects)
                {
                    if (!memberIds.Contains(IdValue(pair.Item1.Id))) continue;
                    try { if (!pair.Item2.IsConnected) { open = pair; break; } } catch (Exception ex) { SoftCatch(ex); }
                }
                if (open == null)
                {
                    foreach (var pair in compNodeObjects)
                    {
                        try { if (!pair.Item2.IsConnected) { open = pair; break; } } catch (Exception ex) { SoftCatch(ex); }
                    }
                }
                if (open != null)
                {
                    plan.SeedElementId = IdValue(open.Item1.Id);
                    plan.SeedConnectorId = open.Item2.Id;
                }
                else
                {
                    // Closed component: temporarily break one existing piping connection and seed one freed connector.
                    Tuple<Element, Connector, Connector> pairToBreak = null;
                    foreach (var pair in compNodeObjects)
                    {
                        Connector c = pair.Item2;
                        bool connected = false;
                        try { connected = c.IsConnected; } catch (Exception ex) { SoftCatch(ex); }
                        if (!connected) continue;
                        List<Connector> refs;
                        try { refs = c.AllRefs.Cast<Connector>().ToList(); } catch (Exception ex) { SoftCatch(ex); refs = new List<Connector>(); }
                        foreach (var mate in refs)
                        {
                            Element mo = null;
                            try { mo = mate.Owner; } catch (Exception ex) { SoftCatch(ex); }
                            if (mo == null || !IsPipingNetworkElement(mo)) continue;
                            if (IdValue(mo.Id) == IdValue(pair.Item1.Id)) continue;
                            pairToBreak = Tuple.Create(pair.Item1, c, mate);
                            break;
                        }
                        if (pairToBreak != null) break;
                    }
                    if (pairToBreak == null)
                        throw new ToolFailure("Could not find an open connector or an existing connection to seed a component with " + plan.MemberElements.Count + " member element(s).");
                    plan.SeedElementId = IdValue(pairToBreak.Item1.Id);
                    plan.SeedConnectorId = pairToBreak.Item2.Id;
                    plan.BreakConnection = true;
                    plan.MateElementId = IdValue(pairToBreak.Item3.Owner.Id);
                    plan.MateConnectorId = pairToBreak.Item3.Id;
                }
                plan.MemberCount = plan.MemberElements.Count;
                components.Add(plan);
            }
            return components;
        }

        private sealed class PipingNetworkSlot
        {
            public long ElementId;
            public int ConnectorId;
            public FlowDirectionType Flow = FlowDirectionType.Bidirectional;
            public XYZ Direction = new XYZ(0, 0, -1);
            public PipingNetworkSlot(long elementId, int connectorId) { ElementId = elementId; ConnectorId = connectorId; }
        }

        private static bool PipingNetworkSlotsCompatible(PipingNetworkSlot a, PipingNetworkSlot b, bool strict)
        {
            if (a.Flow == FlowDirectionType.Bidirectional || b.Flow == FlowDirectionType.Bidirectional) return true;
            if (a.Flow != b.Flow) return true;
            return !strict;
        }

        private static bool PickPipingNetworkLinkSlots(List<PipingNetworkSlot> pool, List<PipingNetworkSlot> incoming, out PipingNetworkSlot poolSlot, out PipingNetworkSlot newSlot)
        {
            foreach (var strict in new[] { true, false })
            {
                int bestI = -1, bestJ = -1;
                double bestScore = double.NegativeInfinity;
                for (int i = 0; i < pool.Count; i++)
                {
                    for (int j = 0; j < incoming.Count; j++)
                    {
                        if (!PipingNetworkSlotsCompatible(pool[i], incoming[j], strict)) continue;
                        double score = -pool[i].Direction.DotProduct(incoming[j].Direction);
                        if (score > bestScore) { bestScore = score; bestI = i; bestJ = j; }
                    }
                }
                if (bestI >= 0)
                {
                    poolSlot = pool[bestI]; newSlot = incoming[bestJ];
                    pool.RemoveAt(bestI); incoming.RemoveAt(bestJ);
                    return true;
                }
            }
            poolSlot = null; newSlot = null;
            return false;
        }

        private static List<PipingNetworkSlot> CollectPipingNetworkOpenSlots(Document doc, IEnumerable<long> componentElementIds, HashSet<long> preferIds)
        {
            var result = new List<PipingNetworkSlot>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var eid in componentElementIds.OrderBy(x => preferIds != null && preferIds.Contains(x) ? 0 : 1).ThenBy(x => x))
            {
                var e = doc.GetElement(MakeId(eid));
                if (e == null) continue;
                foreach (var c in PipingNetworkPipingConnectors(e))
                {
                    bool connected;
                    try { connected = c.IsConnected; } catch (Exception ex) { SoftCatch(ex); continue; }
                    if (connected) continue;
                    var key = eid + ":" + c.Id;
                    if (!seen.Add(key)) continue;
                    var slot = new PipingNetworkSlot(eid, c.Id);
                    try { slot.Flow = c.Direction; } catch (Exception ex) { SoftCatch(ex); }
                    try { slot.Direction = PipingNetworkConnectorAxis(c); } catch (Exception ex) { SoftCatch(ex); }
                    result.Add(slot);
                }
            }
            return result;
        }

        private static bool PipingNetworkPairInComponent(Document doc, PipingNetworkSeedPlan comp, out PipingNetworkSlot a, out PipingNetworkSlot b, out Connector connA, out Connector connB)
        {
            a = null; b = null; connA = null; connB = null;
            var compSet = new HashSet<long>(comp.ComponentElements);
            var seenPair = new HashSet<string>(StringComparer.Ordinal);
            foreach (var eid in comp.ComponentElements.OrderBy(x => x))
            {
                var e = doc.GetElement(MakeId(eid));
                if (e == null) continue;
                foreach (var c in PipingNetworkPipingConnectors(e))
                {
                    bool connected;
                    try { connected = c.IsConnected; } catch (Exception ex) { SoftCatch(ex); continue; }
                    if (!connected) continue;
                    List<Connector> refs;
                    try { refs = c.AllRefs.Cast<Connector>().ToList(); } catch (Exception ex) { SoftCatch(ex); refs = new List<Connector>(); }
                    foreach (var mate in refs)
                    {
                        Element mo = null;
                        try { mo = mate.Owner; } catch (Exception ex) { SoftCatch(ex); }
                        if (mo == null || !IsPipingNetworkElement(mo)) continue;
                        var meid = IdValue(mo.Id);
                        if (meid == eid) continue;
                        if (!compSet.Contains(meid)) continue;
                        var key = Math.Min(eid, meid) + ":" + (eid < meid ? c.Id : mate.Id) + "-" + Math.Max(eid, meid) + ":" + (eid < meid ? mate.Id : c.Id);
                        if (!seenPair.Add(key)) continue;
                        // Prefer a pair inside the member part of the component.
                        if (comp.MemberElements.Contains(eid) || comp.MemberElements.Contains(meid))
                        {
                            a = new PipingNetworkSlot(eid, c.Id); b = new PipingNetworkSlot(meid, mate.Id); connA = c; connB = mate;
                            return true;
                        }
                        if (a == null) { a = new PipingNetworkSlot(eid, c.Id); b = new PipingNetworkSlot(meid, mate.Id); connA = c; connB = mate; }
                    }
                }
            }
            return a != null;
        }

        private static JObject ConnectPipingNetworkTempLink(Document doc, PipingNetworkSlot a, PipingNetworkSlot b)
        {
            var ea = doc.GetElement(MakeId(a.ElementId));
            var eb = doc.GetElement(MakeId(b.ElementId));
            var ca = PipingNetworkPipingConnectors(ea).FirstOrDefault(c => c.Id == a.ConnectorId);
            var cb = PipingNetworkPipingConnectors(eb).FirstOrDefault(c => c.Id == b.ConnectorId);
            if (ca == null || cb == null || ca.IsConnected || cb.IsConnected)
                throw new ToolFailure("A temporary network link endpoint was not open (" + a.ElementId + ":" + a.ConnectorId + " <-> " + b.ElementId + ":" + b.ConnectorId + ").");
            try
            {
                ca.ConnectTo(cb);
                doc.Regenerate();
            }
            catch (Exception ex)
            {
                throw new ToolFailure("Could not create temporary network link " + a.ElementId + ":" + a.ConnectorId + " <-> " + b.ElementId + ":" + b.ConnectorId + ": " + ex.Message);
            }
            Connector caFresh = null, cbFresh = null;
            try
            {
                caFresh = PipingNetworkPipingConnectors(doc.GetElement(MakeId(a.ElementId))).FirstOrDefault(c => c.Id == a.ConnectorId);
                cbFresh = PipingNetworkPipingConnectors(doc.GetElement(MakeId(b.ElementId))).FirstOrDefault(c => c.Id == b.ConnectorId);
            }
            catch (Exception ex) { SoftCatch(ex); }
            if (caFresh == null || cbFresh == null || !caFresh.IsConnected || !cbFresh.IsConnected)
                throw new ToolFailure("Temporary network link did not connect both endpoints (" + a.ElementId + ":" + a.ConnectorId + " <-> " + b.ElementId + ":" + b.ConnectorId + ").");
            return new JObject { ["elementId"] = a.ElementId, ["connectorId"] = a.ConnectorId, ["otherElementId"] = b.ElementId, ["otherConnectorId"] = b.ConnectorId };
        }

        private static JArray DetectPipingNetworkBoundaries(Document doc, HashSet<long> memberIds)
        {
            var result = new JArray();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var mid in memberIds.OrderBy(x => x))
            {
                var e = doc.GetElement(MakeId(mid));
                if (e == null) continue;
                foreach (var c in PipingNetworkPipingConnectors(e))
                {
                    bool connected;
                    try { connected = c.IsConnected; } catch (Exception ex) { SoftCatch(ex); continue; }
                    if (!connected) continue;
                    List<Connector> refs;
                    try { refs = c.AllRefs.Cast<Connector>().ToList(); } catch (Exception ex) { SoftCatch(ex); refs = new List<Connector>(); }
                    foreach (var mate in refs)
                    {
                        Element mo = null;
                        try { mo = mate.Owner; } catch (Exception ex) { SoftCatch(ex); }
                        if (mo == null || !IsPipingNetworkElement(mo)) continue;
                        var meid = IdValue(mo.Id);
                        if (memberIds.Contains(meid) || meid == mid) continue;
                        var key = mid + ":" + c.Id + "-" + meid + ":" + mate.Id;
                        if (!seen.Add(key)) continue;
                        result.Add(new JObject { ["elementId"] = mid, ["connectorId"] = c.Id, ["otherElementId"] = meid, ["otherConnectorId"] = mate.Id });
                    }
                }
            }
            return result;
        }

        private RevitWritePlan PrepareAssignPipingSystemNetworks(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var systems = Objects(args, "systems").ToList();
            if (systems.Count == 0) throw new ToolFailure("No systems specified (systems).");
            var typeNames = new HashSet<string>(new FilteredElementCollector(doc).OfClass(typeof(PipingSystemType)).Cast<PipingSystemType>().Select(t => t.Name ?? ""), StringComparer.Ordinal);
            var existingNames = new HashSet<string>(new FilteredElementCollector(doc).OfClass(typeof(PipingSystem)).Cast<PipingSystem>().Select(s => s.Name ?? ""), StringComparer.Ordinal);
            var names = new HashSet<string>(StringComparer.Ordinal);
            var payload = new JArray();
            var lines = new List<string>();
            foreach (var system in systems)
            {
                var name = (Str(system, "name", "") ?? "").Trim();
                if (name.Length == 0) throw new ToolFailure("Each network system requires a non-empty name.");
                if (!names.Add(name)) throw new ToolFailure("Duplicate network system name \"" + name + "\".");
                var systemType = (Str(system, "systemType", "") ?? "").Trim();
                if (systemType.Length > 0 && !typeNames.Contains(systemType))
                    throw new ToolFailure("PipingSystemType \"" + systemType + "\" was not found for system \"" + name + "\".");
                if (systemType.Length == 0 && !existingNames.Contains(name))
                    throw new ToolFailure("System \"" + name + "\" has no existing PipingSystem name and no systemType.");
                var elementIds = new JArray();
                var memberIds = new HashSet<long>();
                var idItems = system["elementIds"] as JArray;
                if (idItems != null)
                {
                    foreach (var tok in idItems)
                    {
                        var id = (long)tok;
                        if (memberIds.Add(id)) elementIds.Add(id);
                    }
                }
                var connectorItems = new JArray();
                var connectorSeen = new HashSet<string>(StringComparer.Ordinal);
                if (system["connectors"] is JArray connectors)
                {
                    foreach (var ci in connectors.OfType<JObject>())
                    {
                        var eid = OptLong(ci, "elementId");
                        var cid = OptLong(ci, "connectorId");
                        if (!eid.HasValue || !cid.HasValue)
                            throw new ToolFailure("Each connector for system \"" + name + "\" requires elementId and connectorId.");
                        var e = doc.GetElement(MakeId(eid.Value));
                        if (e == null) throw new ToolFailure("Element " + eid.Value + " was not found for system \"" + name + "\".");
                        if (!PipingNetworkPipingConnectors(e).Any(c => c.Id == (int)cid.Value))
                            throw new ToolFailure("Element " + eid.Value + " has no piping connector " + cid.Value + ".");
                        var key = eid.Value + ":" + cid.Value;
                        if (connectorSeen.Add(key))
                        {
                            connectorItems.Add(new JObject { ["elementId"] = eid.Value, ["connectorId"] = cid.Value });
                            if (memberIds.Add(eid.Value)) elementIds.Add(eid.Value);
                        }
                    }
                }
                if (elementIds.Count == 0)
                    throw new ToolFailure("System \"" + name + "\" requires elementIds and/or connectors.");
                lines.Add("\"" + name + "\" -> " + elementIds.Count + " member element(s)" + (connectorItems.Count > 0 ? ", " + connectorItems.Count + " explicit seed connector(s)" : "") + (systemType.Length > 0 ? " (" + systemType + ")" : " (existing type)"));
                payload.Add(new JObject
                {
                    ["name"] = name,
                    ["systemType"] = systemType,
                    ["elementIds"] = elementIds,
                    ["connectors"] = connectorItems,
                });
            }
            lines.Insert(0, "Create " + systems.Count + " PipingSystem network membership group(s) using temporary fixture seeds; seeds/connections are removed after commit, physical pipe/fitting geometry is not changed.");
            return Plan("Assign piping system networks: " + systems.Count + " system(s)", lines, new JObject { ["systems"] = payload });
        }

        private JObject ApplyAssignPipingSystemNetworks(UIApplication app, JObject payload)
        {
            _pipingNetworkSoftErrors = new List<string>();
            try
            {
                return ApplyAssignPipingSystemNetworksCore(app, payload);
            }
            finally
            {
                _pipingNetworkSoftErrors = null;
            }
        }

        private JObject ApplyAssignPipingSystemNetworksCore(UIApplication app, JObject payload)
        {
            var doc = RequireDoc(app);
            var systems = ((payload["systems"] as JArray) ?? new JArray()).Cast<JObject>().ToList();
            var results = new JArray();
            var problems = new JArray();
            var allWarnings = new List<string>();
            var allComponentElementIds = new HashSet<long>();
            var typeByName = new Dictionary<string, ElementId>(StringComparer.Ordinal);
            var typeClassByName = new Dictionary<string, MEPSystemClassification>(StringComparer.Ordinal);
            foreach (var t in new FilteredElementCollector(doc).OfClass(typeof(PipingSystemType)).Cast<PipingSystemType>())
            {
                var nm = t.Name ?? "";
                if (nm.Length == 0) continue;
                typeByName[nm] = t.Id;
                try { typeClassByName[nm] = t.SystemClassification; } catch (Exception ex) { SoftCatch(ex); }
            }
            var symbolByPst = new Dictionary<PipeSystemType, ElementId>();
            var frameBySymbolPst = new Dictionary<string, Tuple<XYZ, XYZ>>();
            var baselineSystemIds = new HashSet<long>(new FilteredElementCollector(doc).OfClass(typeof(PipingSystem)).Cast<PipingSystem>().Select(x => IdValue(x.Id)));

            foreach (var system in systems)
            {
                var name = (string)system["name"] ?? "";
                var systemType = (string)system["systemType"] ?? "";
                var memberIds = new HashSet<long>();
                foreach (var tok in (system["elementIds"] as JArray) ?? new JArray()) memberIds.Add((long)tok);
                var connectorKeys = new HashSet<string>(StringComparer.Ordinal);
                foreach (JObject ci in ((system["connectors"] as JArray) ?? new JArray()).OfType<JObject>())
                {
                    connectorKeys.Add((long)ci["elementId"] + ":" + (int)ci["connectorId"]);
                    memberIds.Add((long)ci["elementId"]);
                }
                var step = "resolve";
                var existingSystemIds = new HashSet<long>(new FilteredElementCollector(doc).OfClass(typeof(PipingSystem)).Cast<PipingSystem>().Select(x => IdValue(x.Id)));
                TransactionGroup group = null;
                try
                {
                    group = new TransactionGroup(doc, "RevitIntelligentChat: assign piping network system " + name);
                    group.Start();
                    // Transaction 1: seed temporary fixtures, create system, type/delete/rename.
                    var tx1 = InTransaction(doc, "RevitIntelligentChat: assign piping network system " + name, () =>
                    {
                        step = "resolveType";
                        ElementId targetTypeId;
                        if (systemType.Length > 0)
                        {
                            if (!typeByName.TryGetValue(systemType, out targetTypeId))
                                throw new ToolFailure("PipingSystemType \"" + systemType + "\" was not found.");
                        }
                        else
                        {
                            var existing = new FilteredElementCollector(doc).OfClass(typeof(PipingSystem)).Cast<PipingSystem>().FirstOrDefault(s => string.Equals(s.Name, name, StringComparison.Ordinal));
                            if (existing == null || existing.GetTypeId() == ElementId.InvalidElementId)
                                throw new ToolFailure("No PipingSystemType can be resolved for system \"" + name + "\".");
                            targetTypeId = existing.GetTypeId();
                        }
                        var targetType = doc.GetElement(targetTypeId) as PipingSystemType;
                        if (targetType == null) throw new ToolFailure("Target PipingSystemType was not found for system \"" + name + "\".");
                        var pst = PipingNetworkConnectorType(targetType.SystemClassification);
                        if (!pst.HasValue) throw new ToolFailure("PipingSystemType \"" + targetType.Name + "\" has unsupported classification " + targetType.SystemClassification + ".");
                        step = "planSeeds";
                        // Check member connectors for existing foreign system memberships (avoid corrupting other systems).
                        var conflicts = new List<string>();
                        foreach (var mid in memberIds)
                        {
                            var me = doc.GetElement(MakeId(mid));
                            if (me == null) throw new ToolFailure("Member element " + mid + " was not found.");
                            foreach (var c in PipingNetworkPipingConnectors(me))
                            {
                                if (connectorKeys.Count > 0 && !connectorKeys.Contains(mid + ":" + c.Id)) continue;
                                MEPSystem ms = null;
                                try { ms = c.MEPSystem; } catch (Exception ex) { SoftCatch(ex); }
                                if (ms != null && !string.Equals(ms.Name, name, StringComparison.Ordinal))
                                {
                                    conflicts.Add(mid + ":" + c.Id + " -> '" + ms.Name + "'");
                                    if (conflicts.Count >= 6) break;
                                }
                            }
                            if (conflicts.Count >= 6) break;
                        }
                        if (conflicts.Count > 0)
                            throw new ToolFailure("Member connector(s) already belong to another PipingSystem: " + string.Join(", ", conflicts) + ".");
                        step = "checkBoundaries";
                        var boundaryPairs = DetectPipingNetworkBoundaries(doc, memberIds);
                        var boundaryNodeKeys = new HashSet<string>(StringComparer.Ordinal);
                        foreach (JObject bp in boundaryPairs.Cast<JObject>())
                            boundaryNodeKeys.Add((long)bp["elementId"] + ":" + (int)bp["connectorId"]);
                        step = "planSeeds";
                        var plannedComponents = PlanPipingNetworkSeeds(doc, memberIds, connectorKeys, boundaryNodeKeys);
                        var components = plannedComponents.Where(c => !c.HasBoundary).ToList();
                        var blockedComponents = plannedComponents.Where(c => c.HasBoundary).ToList();
                        if (components.Count == 0)
                            throw new ToolFailure("Every requested network component has connected piping boundary connection(s) to elements outside the group (" + boundaryPairs.Count + " boundary pair(s)). Revit propagates a PipingSystem through physically connected networks and restoring the connections after creation merges the systems; include the connected elements in the same system or leave this mixed legacy network as a shell. First: " + (boundaryPairs.Count > 0 ? boundaryPairs[0].ToString(Newtonsoft.Json.Formatting.None) : "(none)"));
                        var blockedBoundaryPairs = new JArray();
                        if (blockedComponents.Count > 0)
                        {
                            var blockedElementSet = new HashSet<long>(blockedComponents.SelectMany(c => c.ComponentElements));
                            foreach (JObject bp in boundaryPairs.Cast<JObject>())
                                if (blockedElementSet.Contains((long)bp["elementId"]))
                                    blockedBoundaryPairs.Add(bp.DeepClone());
                        }
                        step = "fixtureSymbol";
                        FamilySymbol symbol;
                        if (!symbolByPst.TryGetValue(pst.Value, out var symId))
                        {
                            symbol = FindPipingNetworkFixtureSymbol(doc, pst.Value);
                            if (symbol == null) throw new ToolFailure("No temporarily usable fixture symbol was found with piping connector type " + pst.Value + ".");
                            symbolByPst[pst.Value] = symbol.Id;
                        }
                        else
                        {
                            symbol = doc.GetElement(symId) as FamilySymbol;
                            if (symbol == null) throw new ToolFailure("The temporary fixture symbol disappeared.");
                        }
                        if (!symbol.IsActive) { symbol.Activate(); doc.Regenerate(); }
                        var frameKey = IdValue(symbol.Id) + ":" + pst.Value;
                        Tuple<XYZ, XYZ> frame;
                        if (!frameBySymbolPst.TryGetValue(frameKey, out frame))
                        {
                            frame = MeasurePipingNetworkFixtureFrame(doc, symbol, pst.Value);
                            frameBySymbolPst[frameKey] = frame;
                        }
                        step = "connections";
                        var tempFixtureIds = new JArray();
                        var tempRefPlaneIds = new JArray();
                        var tempLinks = new JArray();
                        var brokenPairs = new JArray();
                        var memberConnectorSet = new ConnectorSet();
                        var memberFixtures = new List<FamilyInstance>();
                        var preferMembers = new HashSet<long>(memberIds);
                        Action<int, PipingNetworkSlot> placeFixtureAt = (ci, slot) =>
                        {
                            if (slot == null) throw new ToolFailure("No connector slot was selected for a temporary fixture.");
                            step = "placeSeedFixtures";
                            var owner = doc.GetElement(MakeId(slot.ElementId));
                            var seedConn = PipingNetworkPipingConnectors(owner).FirstOrDefault(c => c.Id == slot.ConnectorId);
                            if (seedConn == null) throw new ToolFailure("Seed connector " + slot.ElementId + ":" + slot.ConnectorId + " was not found.");
                            ElementId rpId;
                            Connector placedConn;
                            var tempFixture = PlacePipingNetworkFixture(doc, symbol, seedConn, frame, pst.Value, out rpId, out placedConn);
                            if (tempFixture == null || placedConn == null) throw new ToolFailure("Could not place a temporary fixture seed.");
                            if (rpId != null && rpId != ElementId.InvalidElementId) tempRefPlaneIds.Add(IdValue(rpId));
                            tempFixtureIds.Add(IdValue(tempFixture.Id));
                            var seedNow = PipingNetworkPipingConnectors(doc.GetElement(MakeId(slot.ElementId))).FirstOrDefault(c => c.Id == slot.ConnectorId);
                            if (seedNow == null) throw new ToolFailure("Seed connector disappeared before connecting the temporary fixture.");
                            try
                            {
                                if (!placedConn.IsConnected)
                                {
                                    placedConn.ConnectTo(seedNow);
                                    doc.Regenerate();
                                }
                            }
                            catch (Exception ex) { throw new ToolFailure("Could not connect a temporary fixture to seed connector " + slot.ElementId + ":" + slot.ConnectorId + ": " + ex.Message); }
                            if (!placedConn.IsConnected || !seedNow.IsConnected)
                                throw new ToolFailure("Seed connector " + slot.ElementId + ":" + slot.ConnectorId + " did not become connected to the temporary fixture.");
                            memberConnectorSet.Insert(placedConn);
                            memberFixtures.Add(tempFixture);
                        };
                        if (components.Count == 1)
                        {
                            var comp = components[0];
                            if (comp.BreakConnection)
                            {
                                step = "breakConnection";
                                var se = doc.GetElement(MakeId(comp.SeedElementId));
                                var sc = PipingNetworkPipingConnectors(se).FirstOrDefault(c => c.Id == comp.SeedConnectorId);
                                var me = doc.GetElement(MakeId(comp.MateElementId));
                                var mc = PipingNetworkPipingConnectors(me).FirstOrDefault(c => c.Id == comp.MateConnectorId);
                                if (sc == null || mc == null) throw new ToolFailure("A connector selected to break was not found.");
                                sc.DisconnectFrom(mc);
                                doc.Regenerate();
                                brokenPairs.Add(new JObject { ["elementId"] = comp.SeedElementId, ["connectorId"] = comp.SeedConnectorId, ["otherElementId"] = comp.MateElementId, ["otherConnectorId"] = comp.MateConnectorId });
                            }
                            placeFixtureAt(0, new PipingNetworkSlot(comp.SeedElementId, comp.SeedConnectorId));
                        }
                        else
                        {
                            // Multiple disconnected networks cannot all be kept by one PipingSystem in this creation path.
                            // Link the components temporarily with pipes into a single physical network, attach the system
                            // to one temporary fixture, commit, then remove the temporary pipes/fixture in the cleanup transaction.
                            step = "collectSlots";
                            var slotsByComp = new List<List<PipingNetworkSlot>>();
                            for (int ci = 0; ci < components.Count; ci++)
                            {
                                var comp = components[ci];
                                var slots = CollectPipingNetworkOpenSlots(doc, comp.ComponentElements, preferMembers);
                                if (slots.Count == 0)
                                {
                                    PipingNetworkSlot pa, pb; Connector ca, cb;
                                    if (!PipingNetworkPairInComponent(doc, comp, out pa, out pb, out ca, out cb))
                                        throw new ToolFailure("A network component has no open connector and no internal physical connection that could be temporarily freed.");
                                    var caNow = PipingNetworkPipingConnectors(doc.GetElement(MakeId(pa.ElementId))).FirstOrDefault(c => c.Id == pa.ConnectorId);
                                    var cbNow = PipingNetworkPipingConnectors(doc.GetElement(MakeId(pb.ElementId))).FirstOrDefault(c => c.Id == pb.ConnectorId);
                                    if (caNow == null || cbNow == null) throw new ToolFailure("A connector selected for temporary release was not found.");
                                    caNow.DisconnectFrom(cbNow);
                                    doc.Regenerate();
                                    brokenPairs.Add(new JObject { ["elementId"] = pa.ElementId, ["connectorId"] = pa.ConnectorId, ["otherElementId"] = pb.ElementId, ["otherConnectorId"] = pb.ConnectorId });
                                    slots = CollectPipingNetworkOpenSlots(doc, comp.ComponentElements, preferMembers);
                                }
                                slotsByComp.Add(slots);
                            }
                            int neededSlots = 2 * components.Count - 1;
                            int totalSlots = slotsByComp.Sum(x => x.Count);
                            while (totalSlots < neededSlots)
                            {
                                bool freed = false;
                                foreach (var ci in Enumerable.Range(0, components.Count).OrderByDescending(i => components[i].ComponentElements.Count).ToList())
                                {
                                    var comp = components[ci];
                                    PipingNetworkSlot pa, pb; Connector ca, cb;
                                    if (!PipingNetworkPairInComponent(doc, comp, out pa, out pb, out ca, out cb)) continue;
                                    var caNow = PipingNetworkPipingConnectors(doc.GetElement(MakeId(pa.ElementId))).FirstOrDefault(c => c.Id == pa.ConnectorId);
                                    var cbNow = PipingNetworkPipingConnectors(doc.GetElement(MakeId(pb.ElementId))).FirstOrDefault(c => c.Id == pb.ConnectorId);
                                    if (caNow == null || cbNow == null || !caNow.IsConnected) continue;
                                    caNow.DisconnectFrom(cbNow);
                                    doc.Regenerate();
                                    brokenPairs.Add(new JObject { ["elementId"] = pa.ElementId, ["connectorId"] = pa.ConnectorId, ["otherElementId"] = pb.ElementId, ["otherConnectorId"] = pb.ConnectorId });
                                    slotsByComp[ci] = CollectPipingNetworkOpenSlots(doc, comp.ComponentElements, preferMembers);
                                    totalSlots = slotsByComp.Sum(x => x.Count);
                                    freed = true;
                                    break;
                                }
                                if (!freed) break;
                            }
                            if (totalSlots < neededSlots)
                                throw new ToolFailure("Only " + totalSlots + " open connector slot(s) are available for " + components.Count + " network components; at least " + neededSlots + " are required to link them temporarily.");
                            int fixtureComp = 0;
                            for (int ci = 1; ci < components.Count; ci++)
                                if (slotsByComp[ci].Count > slotsByComp[fixtureComp].Count) fixtureComp = ci;
                            var fixtureSlot = slotsByComp[fixtureComp][0];
                            slotsByComp[fixtureComp].RemoveAt(0);
                            var pool = new List<PipingNetworkSlot>();
                            foreach (var s0 in slotsByComp[fixtureComp]) pool.Add(s0);
                            var attachOrder = Enumerable.Range(0, components.Count).Where(i => i != fixtureComp).OrderByDescending(i => slotsByComp[i].Count).ToList();
                            var links = new List<Tuple<PipingNetworkSlot, PipingNetworkSlot>>();
                            foreach (var ci in attachOrder)
                            {
                                if (pool.Count == 0) throw new ToolFailure("Temporary network linking could not connect every component (not enough open connectors).");
                                var list = slotsByComp[ci];
                                if (list.Count == 0) throw new ToolFailure("A network component has no connector slot available for temporary linking.");
                                PipingNetworkSlot pa, pb;
                                if (!PickPipingNetworkLinkSlots(pool, list, out pa, out pb))
                                {
                                    pa = pool[pool.Count - 1]; pool.RemoveAt(pool.Count - 1);
                                    pb = list[0]; list.RemoveAt(0);
                                }
                                links.Add(Tuple.Create(pa, pb));
                                for (int k = 0; k < list.Count; k++) pool.Add(list[k]);
                            }
                            step = "linkComponents";
                            foreach (var link in links)
                            {
                                var linkObj = ConnectPipingNetworkTempLink(doc, link.Item1, link.Item2);
                                tempLinks.Add(linkObj);
                            }
                            placeFixtureAt(fixtureComp, fixtureSlot);
                        }

                        step = "createSystem";
                        // Base fixture is unconnected and removed immediately after creating the system.
                        var baseFixture = doc.Create.NewFamilyInstance(new XYZ(0, 0, 0), symbol, StructuralType.NonStructural);
                        doc.Regenerate();
                        var baseConn = PipingNetworkPipingConnectors(baseFixture).FirstOrDefault(c => c.PipeSystemType == pst.Value) ?? PipingNetworkPipingConnectors(baseFixture).FirstOrDefault();
                        if (baseConn == null) throw new ToolFailure("Could not find a base connector on the temporary fixture.");
                        PipingSystem created = null;
                        try
                        {
                            if (memberFixtures.Count == 0) throw new ToolFailure("No temporary member fixtures were placed.");
                            var firstConn = PipingNetworkPipingConnectors(memberFixtures[0]).FirstOrDefault(c => c.PipeSystemType == pst.Value);
                            if (firstConn == null) throw new ToolFailure("The first temporary member fixture has no connector of type " + pst.Value + ".");
                            var firstSet = new ConnectorSet();
                            firstSet.Insert(firstConn);
                            created = doc.Create.NewPipingSystem(baseConn, firstSet, pst.Value);
                            if (created == null) throw new ToolFailure("Revit did not create the piping system.");
                            doc.Regenerate();
                            if (memberFixtures.Count > 1)
                            {
                                for (int i = 1; i < memberFixtures.Count; i++)
                                {
                                    var mcNow = PipingNetworkPipingConnectors(memberFixtures[i]).FirstOrDefault(c => c.PipeSystemType == pst.Value);
                                    if (mcNow == null) throw new ToolFailure("A temporary member fixture has no connector of type " + pst.Value + ".");
                                    var addSet = new ConnectorSet();
                                    addSet.Insert(mcNow);
                                    try
                                    {
                                        created.Add(addSet);
                                        doc.Regenerate();
                                    }
                                    catch (Exception ex)
                                    {
                                        throw new ToolFailure("Could not add a temporary member fixture for another network component: " + ex.Message);
                                    }
                                }
                            }
                            try { created.BaseEquipmentConnector = null; doc.Regenerate(); } catch (Exception ex) { SoftCatch(ex); }
                        }
                        finally
                        {
                            try { if (baseFixture != null && baseFixture.IsValidObject) doc.Delete(baseFixture.Id); } catch (Exception ex) { SoftCatch(ex); }
                            try { doc.Regenerate(); } catch (Exception ex) { SoftCatch(ex); }
                        }
                        if (created == null || !created.IsValidObject) throw new ToolFailure("The created piping system became invalid.");
                        var createdId = IdValue(created.Id);
                        step = "changeType";
                        try
                        {
                            var changed = created.ChangeTypeId(targetTypeId);
                            doc.Regenerate();
                            if (changed != null && changed != ElementId.InvalidElementId) createdId = IdValue(changed);
                        }
                        catch (Exception ex) { throw new ToolFailure("Could not change system type to \"" + targetType.Name + "\": " + ex.Message); }
                        created = doc.GetElement(MakeId(createdId)) as PipingSystem;
                        if (created == null) throw new ToolFailure("The created piping system disappeared after type change.");
                        step = "replaceOld";
                        var oldIds = new JArray();
                        var olds = new FilteredElementCollector(doc).OfClass(typeof(PipingSystem)).Cast<PipingSystem>()
                            .Where(s => string.Equals(s.Name, name, StringComparison.Ordinal) && IdValue(s.Id) != createdId).ToList();
                        foreach (var old in olds)
                        {
                            oldIds.Add(IdValue(old.Id));
                            doc.Delete(old.Id);
                        }
                        doc.Regenerate();
                        created = doc.GetElement(MakeId(createdId)) as PipingSystem;
                        if (created == null) throw new ToolFailure("The created piping system disappeared before rename.");
                        step = "rename";
                        created.Name = name;
                        doc.Regenerate();
                        var result = new JObject
                        {
                            ["systemId"] = createdId,
                            ["components"] = components.Count,
                            ["requestedElements"] = memberIds.Count,
                            ["tempFixtureIds"] = tempFixtureIds,
                            ["tempRefPlaneIds"] = tempRefPlaneIds,
                            ["tempLinks"] = tempLinks,
                            ["brokenPairs"] = brokenPairs,
                            ["oldSystemIds"] = oldIds,
                            ["componentElements"] = new JArray(components.SelectMany(c => c.ComponentElements).Distinct().Cast<object>().ToArray()),
                            ["blockedComponents"] = new JArray(blockedComponents.Select(c => (object)new JObject
                            {
                                ["elementIds"] = ToJArray(c.ComponentElements),
                                ["memberElementIds"] = ToJArray(c.MemberElements),
                            }).ToArray()),
                            ["blockedBoundaryPairs"] = blockedBoundaryPairs,
                        };
                        return result;
                    }, out var tx1Warnings, deleteAllWarnings: true);
                    allWarnings.AddRange(tx1Warnings ?? new List<string>());
                    var createdSystemId = (long)tx1["systemId"];
                    var tempFixtureIdsList = ((JArray)tx1["tempFixtureIds"]).Select(t => (long)t).ToList();
                    var tempRefPlanesList = ((JArray)tx1["tempRefPlaneIds"]).Select(t => (long)t).ToList();
                    var tempLinksList = ((JArray)tx1["tempLinks"]).Cast<JObject>().ToList();
                    var brokenPairsList = ((JArray)tx1["brokenPairs"]).Cast<JObject>().ToList();
                    var componentElementIds = ((JArray)tx1["componentElements"]).Select(t => (long)t).ToList();
                    var tx1Blocked = (tx1["blockedComponents"] as JArray) ?? new JArray();
                    if (tx1Blocked.Count > 0)
                    {
                        var blockedText = "System \"" + name + "\": skipped " + tx1Blocked.Count + " network component(s) with connected piping boundaries outside the group (elements: "
                            + string.Join(", ", tx1Blocked.Cast<JObject>().SelectMany(c => (c["elementIds"] as JArray) ?? new JArray()).Take(20)) + "); see blockedComponents/blockedBoundaryPairs.";
                        if (!allWarnings.Contains(blockedText)) allWarnings.Add(blockedText);
                    }
                    // Transaction 2: remove temporary fixtures/reference planes and restore temporarily broken original pairs.
                    step = "cleanup";
                    var tx2 = InTransaction(doc, "RevitIntelligentChat: finalize piping network system " + name, () =>
                    {
                        foreach (var id in tempFixtureIdsList)
                        {
                            var e = doc.GetElement(MakeId(id));
                            if (e != null) doc.Delete(e.Id);
                        }
                        foreach (var id in tempRefPlanesList)
                        {
                            var e = doc.GetElement(MakeId(id));
                            if (e != null) doc.Delete(e.Id);
                        }
                        foreach (var link in tempLinksList)
                        {
                            var le = doc.GetElement(MakeId((long)link["elementId"]));
                            var lo = doc.GetElement(MakeId((long)link["otherElementId"]));
                            var lc = le != null ? PipingNetworkPipingConnectors(le).FirstOrDefault(c => c.Id == (int)link["connectorId"]) : null;
                            var loc = lo != null ? PipingNetworkPipingConnectors(lo).FirstOrDefault(c => c.Id == (int)link["otherConnectorId"]) : null;
                            if (lc != null && lc.IsConnected) lc.DisconnectFrom(loc);
                        }
                        doc.Regenerate();
                        int restored = 0;
                        foreach (var bp in brokenPairsList)
                        {
                            var eid = (long)bp["elementId"];
                            var cid = (int)bp["connectorId"];
                            var oeid = (long)bp["otherElementId"];
                            var ocid = (int)bp["otherConnectorId"];
                            var e = doc.GetElement(MakeId(eid));
                            var oe = doc.GetElement(MakeId(oeid));
                            var c = e != null ? PipingNetworkPipingConnectors(e).FirstOrDefault(x => x.Id == cid) : null;
                            var oc = oe != null ? PipingNetworkPipingConnectors(oe).FirstOrDefault(x => x.Id == ocid) : null;
                            if (c == null || oc == null) throw new ToolFailure("A connector selected for connection restore was not found (" + eid + ":" + cid + " <-> " + oeid + ":" + ocid + ").");
                            if (!c.IsConnected)
                            {
                                try { c.ConnectTo(oc); doc.Regenerate(); }
                                catch (Exception ex) { throw new ToolFailure("Could not restore connection " + eid + ":" + cid + " <-> " + oeid + ":" + ocid + ": " + ex.Message); }
                            }
                            if (!c.IsConnected || !oc.IsConnected)
                                throw new ToolFailure("Connection restore did not connect " + eid + ":" + cid + " <-> " + oeid + ":" + ocid + ".");
                            restored++;
                        }
                        return new JObject { ["deletedTempFixtures"] = tempFixtureIdsList.Count, ["deletedTempRefPlanes"] = tempRefPlanesList.Count, ["disconnectedTempLinks"] = tempLinksList.Count, ["restoredConnections"] = restored };
                    }, out var tx2Warnings, deleteAllWarnings: true);
                    allWarnings.AddRange(tx2Warnings ?? new List<string>());
                    var groupStatus = group.Assimilate();
                    if (groupStatus != TransactionStatus.Committed)
                        throw new ToolFailure("Revit did not apply the piping network transaction group (" + groupStatus + ").");
                    try { group.Dispose(); } catch (Exception) { }
                    group = null;
                    allComponentElementIds.UnionWith(componentElementIds);
                    // Remove only automatic stray systems that are empty or contain only this call's component elements;
                    // systems with other content are left untouched.
                    step = "removeStraySystems";
                    var strayIds = new List<long>();
                    var straySkippedIds = new List<long>();
                    var componentElementSet = new HashSet<long>(componentElementIds);
                    foreach (var ps in new FilteredElementCollector(doc).OfClass(typeof(PipingSystem)).Cast<PipingSystem>())
                    {
                        var sid = IdValue(ps.Id);
                        if (existingSystemIds.Contains(sid) || sid == createdSystemId) continue;
                        var safe = false;
                        try
                        {
                            var elements = new List<long>();
                            foreach (Element element in ps.Elements)
                                if (element != null) elements.Add(IdValue(element.Id));
                            safe = elements.Count == 0 || elements.All(componentElementSet.Contains);
                        }
                        catch (Exception ex) { SoftCatch(ex); }
                        if (safe) strayIds.Add(sid);
                        else straySkippedIds.Add(sid);
                    }
                    JObject strayResult = null;
                    if (strayIds.Count > 0 || straySkippedIds.Count > 0)
                    {
                        try
                        {
                            strayResult = InTransaction(doc, "RevitIntelligentChat: remove stray piping systems", () =>
                            {
                                var deletedStrayIds = new List<long>();
                                foreach (var sid in strayIds)
                                {
                                    var sp = doc.GetElement(MakeId(sid));
                                    if (sp == null) continue;
                                    try { doc.Delete(sp.Id); deletedStrayIds.Add(sid); } catch (Exception ex) { SoftCatch(ex); }
                                }
                                return new JObject
                                {
                                    ["detected"] = strayIds.Count + straySkippedIds.Count,
                                    ["removed"] = deletedStrayIds.Count,
                                    ["ids"] = ToJArray(deletedStrayIds),
                                    ["skipped"] = ToJArray(straySkippedIds),
                                };
                            }, out var tx3Warnings, deleteAllWarnings: true);
                            allWarnings.AddRange(tx3Warnings ?? new List<string>());
                        }
                        catch (Exception ex)
                        {
                            strayResult = new JObject
                            {
                                ["detected"] = strayIds.Count + straySkippedIds.Count,
                                ["removed"] = 0,
                                ["ids"] = new JArray(),
                                ["skipped"] = ToJArray(straySkippedIds),
                                ["error"] = ex.Message,
                            };
                        }
                    }
                    // Verify after all transactions have committed.
                    step = "verify";
                    var finalSys = doc.GetElement(MakeId(createdSystemId)) as PipingSystem;
                    var result = new JObject { ["name"] = name };
                    if (strayResult != null)
                    {
                        var straySummary = new JObject
                        {
                            ["detected"] = strayResult["detected"],
                            ["removed"] = strayResult["removed"],
                            ["ids"] = strayResult["ids"] ?? new JArray(),
                            ["skipped"] = strayResult["skipped"] ?? new JArray(),
                        };
                        if (strayResult["error"] != null) straySummary["error"] = strayResult["error"];
                        result["straySystems"] = straySummary;
                    }
                    result["components"] = tx1["components"];
                    result["requestedElements"] = memberIds.Count;
                    result["oldSystemIds"] = tx1["oldSystemIds"];
                    result["blockedComponents"] = tx1["blockedComponents"] ?? new JArray();
                    result["blockedBoundaryPairs"] = tx1["blockedBoundaryPairs"] ?? new JArray();
                    result["cleanup"] = tx2;
                    if (finalSys == null)
                    {
                        result["missing"] = true;
                        results.Add(result);
                        continue;
                    }
                    var typeElem = doc.GetElement(finalSys.GetTypeId()) as PipingSystemType;
                    result["systemId"] = createdSystemId;
                    result["systemType"] = typeElem != null ? typeElem.Name ?? "" : "";
                    result["classification"] = typeElem != null ? typeElem.SystemClassification.ToString() : "";
                    var missing = new List<long>();
                    var extra = new List<long>();
                    var matched = 0;
                    foreach (var mid in memberIds.OrderBy(x => x))
                    {
                        var e = doc.GetElement(MakeId(mid));
                        if (e == null) { missing.Add(mid); continue; }
                        var param = PipingNetworkSystemName(e);
                        bool memberByConnector = false;
                        foreach (var c in PipingNetworkPipingConnectors(e))
                        {
                            try
                            {
                                var ms = c.MEPSystem;
                                if (ms != null && IdValue(ms.Id) == createdSystemId) { memberByConnector = true; break; }
                            }
                            catch (Exception ex) { SoftCatch(ex); }
                        }
                        if (ContainsPipingSystemName(param, name) || memberByConnector) matched++;
                        else missing.Add(mid);
                    }
                    foreach (var cid in componentElementIds.Distinct())
                    {
                        if (memberIds.Contains(cid)) continue;
                        var e = doc.GetElement(MakeId(cid));
                        if (e == null) continue;
                        bool belongs = false;
                        foreach (var c in PipingNetworkPipingConnectors(e))
                        {
                            try { var ms = c.MEPSystem; if (ms != null && IdValue(ms.Id) == createdSystemId) { belongs = true; break; } } catch (Exception ex) { SoftCatch(ex); }
                        }
                        if (!belongs && ContainsPipingSystemName(PipingNetworkSystemName(e), name)) belongs = true;
                        if (belongs) extra.Add(cid);
                    }
                    var memberConnectors = new HashSet<long>();
                    foreach (var mid in memberIds)
                    {
                        var e = doc.GetElement(MakeId(mid));
                        if (e == null) continue;
                        foreach (var c in PipingNetworkPipingConnectors(e))
                        {
                            try { var ms = c.MEPSystem; if (ms != null && IdValue(ms.Id) == createdSystemId) memberConnectors.Add(IdValue(e.Id)); } catch (Exception ex) { SoftCatch(ex); }
                        }
                    }
                    result["elements"] = finalSys.Elements.Size;
                    result["elementsMatched"] = matched;
                    result["missingElements"] = new JArray(missing.Take(50).Cast<object>().ToArray());
                    result["extraElements"] = new JArray(extra.Take(50).Cast<object>().ToArray());
                    result["extraElementCount"] = extra.Count;
                    result["memberConnectorElements"] = memberConnectors.Count;
                    results.Add(result);
                }
                catch (Exception ex)
                {
                    string rollbackError = null;
                    if (group != null)
                    {
                        try { group.RollBack(); }
                        catch (Exception rbex) { rollbackError = rbex.Message; }
                        finally { try { group.Dispose(); } catch (Exception) { } }
                    }
                    problems.Add(new JObject
                    {
                        ["name"] = name,
                        ["step"] = step,
                        ["reason"] = ex.Message + (rollbackError != null ? "; transaction group rollback failed: " + rollbackError : ""),
                    });
                }
            }
            // Final sweep: remove any auto-created PipingSystems outside the original catalog and the systems created by this call.
            var createdTargetIds = new HashSet<long>();
            foreach (var rg in results.Cast<JObject>())
            {
                if (rg["systemId"] == null || rg["systemId"].Type != JTokenType.Integer) continue;
                createdTargetIds.Add((long)rg["systemId"]);
            }
            var finalStrayIds = new List<long>();
            var finalSkippedIds = new List<long>();
            foreach (var ps in new FilteredElementCollector(doc).OfClass(typeof(PipingSystem)).Cast<PipingSystem>())
            {
                var sid = IdValue(ps.Id);
                if (baselineSystemIds.Contains(sid) || createdTargetIds.Contains(sid)) continue;
                var safe = false;
                try
                {
                    var elements = new List<long>();
                    foreach (Element element in ps.Elements)
                        if (element != null) elements.Add(IdValue(element.Id));
                    safe = elements.Count == 0 || elements.All(allComponentElementIds.Contains);
                }
                catch (Exception ex) { SoftCatch(ex); }
                if (safe) finalStrayIds.Add(sid);
                else finalSkippedIds.Add(sid);
            }
            JObject finalStrayResult = null;
            if (finalStrayIds.Count > 0 || finalSkippedIds.Count > 0)
            {
                try
                {
                    finalStrayResult = InTransaction(doc, "RevitIntelligentChat: final stray piping system cleanup", () =>
                    {
                        var deletedFinalIds = new List<long>();
                        foreach (var sid in finalStrayIds)
                        {
                            var sp = doc.GetElement(MakeId(sid));
                            if (sp == null) continue;
                            try { doc.Delete(sp.Id); deletedFinalIds.Add(sid); } catch (Exception ex) { SoftCatch(ex); }
                        }
                        return new JObject
                        {
                            ["detected"] = finalStrayIds.Count + finalSkippedIds.Count,
                            ["removed"] = deletedFinalIds.Count,
                            ["ids"] = ToJArray(deletedFinalIds),
                            ["skipped"] = ToJArray(finalSkippedIds),
                        };
                    }, out var fsWarnings, deleteAllWarnings: true);
                    allWarnings.AddRange(fsWarnings ?? new List<string>());
                }
                catch (Exception ex)
                {
                    finalStrayResult = new JObject
                    {
                        ["detected"] = finalStrayIds.Count + finalSkippedIds.Count,
                        ["removed"] = 0,
                        ["ids"] = new JArray(),
                        ["skipped"] = ToJArray(finalSkippedIds),
                        ["error"] = ex.Message,
                    };
                }
            }
            var softWarnings = _pipingNetworkSoftErrors;
            if (softWarnings != null)
            {
                foreach (var soft in softWarnings.Take(20))
                {
                    var warning = "Ignored API error: " + soft;
                    if (!allWarnings.Contains(warning)) allWarnings.Add(warning);
                }
            }
            var outcome = new JObject
            {
                ["applied"] = results.Count > 0,
                ["systems"] = results,
                ["problems"] = problems,
            };
            if (finalStrayResult != null) outcome["finalStraySystems"] = finalStrayResult;
            AddWarnings(outcome, allWarnings.Take(20).ToList());
            return outcome;
        }
    }
}
