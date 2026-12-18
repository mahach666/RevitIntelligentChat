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
        private static Connector FindPipingSystemMemberConnector(Document doc, long elementId, int connectorId)
        {
            var element = doc.GetElement(MakeId(elementId));
            var fi = element as FamilyInstance;
            if (fi == null || fi.Category == null)
                throw new ToolFailure("Element " + elementId + " is not a family instance.");
            var categoryId = IdValue(fi.Category.Id);
            if (categoryId != (long)BuiltInCategory.OST_MechanicalEquipment && categoryId != (long)BuiltInCategory.OST_PlumbingFixtures)
                throw new ToolFailure("Element " + elementId + " must be Mechanical Equipment or a Plumbing Fixture.");
            var manager = fi.MEPModel != null ? fi.MEPModel.ConnectorManager : null;
            if (manager == null)
                throw new ToolFailure("Element " + elementId + " has no connector manager.");
            foreach (Connector c in manager.Connectors)
                if (c.Id == connectorId)
                    return c;
            throw new ToolFailure("Connector " + elementId + ":" + connectorId + " was not found.");
        }

        private static bool PipingSystemMemberConnectorUsable(Connector connector)
        {
            try { return connector != null && connector.Domain == Domain.DomainPiping; }
            catch (Exception) { return false; }
        }

        private RevitWritePlan PrepareAssignPipingSystemMembers(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var groups = Objects(args, "groups").ToList();
            if (groups.Count == 0)
                throw new ToolFailure("No groups specified (groups).");
            var payloadGroups = new JArray();
            var lines = new List<string>();
            var names = new HashSet<string>(StringComparer.Ordinal);
            var systemTypeNames = new HashSet<string>(new FilteredElementCollector(doc).OfClass(typeof(PipingSystemType)).Cast<ElementType>().Select(t => t.Name ?? ""), StringComparer.Ordinal);
            var existingNames = new HashSet<string>(new FilteredElementCollector(doc).OfClass(typeof(PipingSystem)).Cast<PipingSystem>().Select(s => s.Name ?? ""), StringComparer.Ordinal);
            foreach (var group in groups)
            {
                var name = (Str(group, "name", "") ?? "").Trim();
                if (name.Length == 0) throw new ToolFailure("Each group requires a non-empty name.");
                if (!names.Add(name)) throw new ToolFailure("Duplicate system group name \"" + name + "\".");
                var systemType = (Str(group, "systemType", "") ?? "").Trim();
                if (systemType.Length > 0 && !systemTypeNames.Contains(systemType))
                    throw new ToolFailure("PipingSystemType \"" + systemType + "\" was not found for group \"" + name + "\".");
                if (systemType.Length == 0 && !existingNames.Contains(name))
                    throw new ToolFailure("Group \"" + name + "\" has no existing PipingSystem name and no systemType.");
                var connectorItems = Objects(group, "connectors").ToList();
                if (connectorItems.Count == 0)
                    throw new ToolFailure("Group \"" + name + "\" requires at least one connector.");
                var payloadConnectors = new JArray();
                var seen = new HashSet<string>(StringComparer.Ordinal);
                var elements = new HashSet<long>();
                foreach (var item in connectorItems)
                {
                    var elementId = OptLong(item, "elementId");
                    var connectorId = OptLong(item, "connectorId");
                    if (!elementId.HasValue || !connectorId.HasValue)
                        throw new ToolFailure("Each connector for group \"" + name + "\" requires elementId and connectorId.");
                    var key = elementId.Value + ":" + connectorId.Value;
                    if (!seen.Add(key)) continue;
                    var connector = FindPipingSystemMemberConnector(doc, elementId.Value, (int)connectorId.Value);
                    if (!PipingSystemMemberConnectorUsable(connector))
                        throw new ToolFailure("Connector " + key + " in group \"" + name + "\" is not a piping connector.");
                    elements.Add(elementId.Value);
                    payloadConnectors.Add(new JObject { ["elementId"] = elementId.Value, ["connectorId"] = connectorId.Value });
                }
                if (payloadConnectors.Count == 0)
                    throw new ToolFailure("Group \"" + name + "\" has no usable connectors.");
                lines.Add("\"" + name + "\" -> " + payloadConnectors.Count + " connector(s) / " + elements.Count + " element(s)" + (systemType.Length > 0 ? " (" + systemType + ")" : " (existing type)"));
                payloadGroups.Add(new JObject
                {
                    ["name"] = name,
                    ["systemType"] = systemType,
                    ["connectors"] = payloadConnectors,
                });
            }
            if (groups.Count > 20) lines.Add("... and " + (groups.Count - 20) + " more groups");
            lines.Insert(0, "Create/replace " + groups.Count + " PipingSystem equipment/fixture membership group(s) via NewPipingSystem; old same-named systems are replaced, pipes/fittings are not changed.");
            return Plan("Assign piping system members: " + groups.Count + " group(s)", lines, new JObject { ["groups"] = payloadGroups });
        }

        private JObject ApplyAssignPipingSystemMembers(UIApplication app, JObject payload)
        {
            var doc = RequireDoc(app);
            var groups = ((payload["groups"] as JArray) ?? new JArray()).Cast<JObject>().ToList();
            var results = new JArray();
            var problems = new JArray();
            var allWarnings = new List<string>();
            var typeByName = new Dictionary<string, ElementId>(StringComparer.Ordinal);
            foreach (var t in new FilteredElementCollector(doc).OfClass(typeof(PipingSystemType)).Cast<PipingSystemType>())
            {
                var nm = t.Name ?? "";
                if (nm.Length == 0) continue;
                typeByName[nm] = t.Id;
            }
            var baseSymbolCache = new Dictionary<string, List<FamilySymbol>>(StringComparer.Ordinal);
            Func<PipeSystemType, List<FamilySymbol>> baseSymbolsFor = pst =>
            {
                var key = pst.ToString();
                List<FamilySymbol> symbols;
                if (baseSymbolCache.TryGetValue(key, out symbols)) return symbols;
                symbols = new List<FamilySymbol>();
                var seenSymbols = new HashSet<long>();
                var cats = new[] { BuiltInCategory.OST_PlumbingFixtures, BuiltInCategory.OST_MechanicalEquipment };
                foreach (var bic in cats)
                {
                    foreach (FamilyInstance fi in new FilteredElementCollector(doc).OfCategory(bic).WhereElementIsNotElementType().OfType<FamilyInstance>())
                    {
                        if (fi.Symbol == null || seenSymbols.Contains(IdValue(fi.Symbol.Id))) continue;
                        try
                        {
                            var cm = fi.MEPModel != null ? fi.MEPModel.ConnectorManager : null;
                            if (cm == null) continue;
                            var match = false;
                            foreach (Connector c in cm.Connectors)
                            {
                                try { if (c.Domain == Domain.DomainPiping && c.PipeSystemType == pst) { match = true; break; } }
                                catch (Exception) { }
                            }
                            if (match) { seenSymbols.Add(IdValue(fi.Symbol.Id)); symbols.Add(fi.Symbol); }
                        }
                        catch (Exception) { }
                        if (symbols.Count >= 4) break;
                    }
                    if (symbols.Count >= 4) break;
                }
                baseSymbolCache[key] = symbols;
                return symbols;
            };

            foreach (var group in groups)
            {
                var name = (string)group["name"];
                var systemType = (string)group["systemType"] ?? "";
                var connItems = ((group["connectors"] as JArray) ?? new JArray()).Cast<JObject>().ToList();
                var applied = false;
                var lastStep = "resolve";
                var lastError = "";
                foreach (var rawMode in new[] { "full", "sequential" })
                {
                    var mode = rawMode;
                    var step = "resolve";
                    try
                    {
                        var groupResult = InTransaction(doc, "RevitIntelligentChat: assign piping system member " + name, () =>
                        {
                            var result = new JObject { ["name"] = name };
                            step = "resolveType";
                            ElementId targetTypeId = null;
                            if (systemType.Length > 0)
                            {
                                if (!typeByName.TryGetValue(systemType, out targetTypeId))
                                    throw new ToolFailure("PipingSystemType \"" + systemType + "\" was not found.");
                            }
                            else
                            {
                                var existing = new FilteredElementCollector(doc).OfClass(typeof(PipingSystem)).Cast<PipingSystem>().FirstOrDefault(s => string.Equals(s.Name, name, StringComparison.Ordinal));
                                if (existing == null || existing.GetTypeId() == ElementId.InvalidElementId)
                                    throw new ToolFailure("No PipingSystemType can be resolved for group \"" + name + "\".");
                                targetTypeId = existing.GetTypeId();
                            }
                            step = "resolveMembers";
                            var refs = new List<Tuple<long, int>>();
                            var seen = new HashSet<string>(StringComparer.Ordinal);
                            var requestedElements = new HashSet<long>();
                            foreach (var ci in connItems)
                            {
                                var eid = (long)ci["elementId"];
                                var cid = (int)ci["connectorId"];
                                if (!seen.Add(eid + ":" + cid)) continue;
                                var c = FindPipingSystemMemberConnector(doc, eid, cid);
                                if (!PipingSystemMemberConnectorUsable(c))
                                    throw new ToolFailure("Connector " + eid + ":" + cid + " is not a piping connector.");
                                refs.Add(Tuple.Create(eid, cid));
                                requestedElements.Add(eid);
                            }
                            if (refs.Count == 0)
                                throw new ToolFailure("The group has no usable connectors.");
                            // Connectors on unassigned equipment/fixtures can report UndefinedSystemType;
                            // the target PipingSystemType classification supplies the base connector type then.
                            var connectorType = PipeSystemType.UndefinedSystemType;
                            foreach (var r in refs)
                            {
                                var cpt = FindPipingSystemMemberConnector(doc, r.Item1, r.Item2).PipeSystemType;
                                if (cpt == PipeSystemType.UndefinedSystemType) continue;
                                if (connectorType == PipeSystemType.UndefinedSystemType) connectorType = cpt;
                                else if (cpt != connectorType)
                                    throw new ToolFailure("Connectors in group \"" + name + "\" mix piping system types " + connectorType + " and " + cpt + ".");
                            }
                            var basePst = connectorType;
                            var resolvedTypeElem = doc.GetElement(targetTypeId) as PipingSystemType;
                            if (resolvedTypeElem != null)
                            {
                                var targetClassification = resolvedTypeElem.SystemClassification;
                                PipeSystemType targetPst;
                                if (Enum.TryParse(targetClassification.ToString(), true, out targetPst))
                                {
                                    if (connectorType == PipeSystemType.UndefinedSystemType) basePst = targetPst;
                                    else if (targetPst != connectorType)
                                        throw new ToolFailure("Target PipingSystemType \"" + resolvedTypeElem.Name + "\" has classification " + targetClassification + " (" + targetPst + "), which does not match connector PipeSystemType " + connectorType + "; Revit cannot retype this system.");
                                }
                            }
                            // Prefer existing fixture symbols (known to place at origin), then member symbols.
                            var candidateSymbols = new List<FamilySymbol>();
                            foreach (var sym in baseSymbolsFor(basePst))
                                if (!candidateSymbols.Any(x => IdValue(x.Id) == IdValue(sym.Id)))
                                    candidateSymbols.Add(sym);
                            foreach (var r in refs)
                            {
                                var e = doc.GetElement(MakeId(r.Item1)) as FamilyInstance;
                                if (e != null && e.Symbol != null && !candidateSymbols.Any(x => IdValue(x.Id) == IdValue(e.Symbol.Id)))
                                    candidateSymbols.Add(e.Symbol);
                            }
                            step = "createTemp";
                            FamilyInstance tempInstance = null;
                            Connector tempBase = null;
                            foreach (var sym in candidateSymbols)
                            {
                                FamilyInstance temp = null;
                                try
                                {
                                    if (!sym.IsActive) { sym.Activate(); doc.Regenerate(); }
                                    temp = doc.Create.NewFamilyInstance(new XYZ(0, 0, 0), sym, StructuralType.NonStructural);
                                    doc.Regenerate();
                                    var cm = temp.MEPModel != null ? temp.MEPModel.ConnectorManager : null;
                                    if (cm != null)
                                    {
                                        foreach (Connector c in cm.Connectors)
                                        {
                                            try
                                            {
                                                if (c.Domain == Domain.DomainPiping && c.PipeSystemType == basePst) { tempBase = c; break; }
                                            }
                                            catch (Exception) { }
                                        }
                                    }
                                    if (tempBase != null) { tempInstance = temp; break; }
                                    doc.Delete(temp.Id);
                                    temp = null;
                                    doc.Regenerate();
                                }
                                catch (Exception)
                                {
                                    try { if (temp != null && temp.IsValidObject) doc.Delete(temp.Id); } catch (Exception) { }
                                }
                            }
                            if (tempInstance == null || tempBase == null)
                                throw new ToolFailure("Could not create a temporary base fixture with connector type " + basePst + ".");
                            step = "createSystem";
                            PipingSystem created = null;
                            long createdId = 0;
                            if (mode == "full")
                            {
                                var set = new ConnectorSet();
                                foreach (var r in refs)
                                {
                                    var c = FindPipingSystemMemberConnector(doc, r.Item1, r.Item2);
                                    if (!PipingSystemMemberConnectorUsable(c))
                                        throw new ToolFailure("Connector " + r.Item1 + ":" + r.Item2 + " became invalid.");
                                    set.Insert(c);
                                }
                                created = doc.Create.NewPipingSystem(tempBase, set, basePst);
                                if (created == null) throw new ToolFailure("Revit did not create the piping system.");
                                doc.Regenerate();
                                try { created.BaseEquipmentConnector = null; doc.Regenerate(); } catch (Exception) { }
                                createdId = IdValue(created.Id);
                            }
                            else
                            {
                                // Fallback: create from the first connector, then attach the rest one by one.
                                // NewPipingSystem / Add can pull in whole connected pipe-network groups, so
                                // connectors already belonging to the new system are skipped.
                                var startConn = FindPipingSystemMemberConnector(doc, refs[0].Item1, refs[0].Item2);
                                if (!PipingSystemMemberConnectorUsable(startConn))
                                    throw new ToolFailure("Connector " + refs[0].Item1 + ":" + refs[0].Item2 + " became invalid.");
                                var startSet = new ConnectorSet();
                                startSet.Insert(startConn);
                                created = doc.Create.NewPipingSystem(tempBase, startSet, basePst);
                                if (created == null) throw new ToolFailure("Revit did not create the piping system.");
                                doc.Regenerate();
                                try { created.BaseEquipmentConnector = null; doc.Regenerate(); } catch (Exception) { }
                                createdId = IdValue(created.Id);
                                var current = doc.GetElement(MakeId(createdId)) as PipingSystem;
                                if (current == null) throw new ToolFailure("The created piping system disappeared before adding members.");
                                foreach (var r in refs.Skip(1))
                                {
                                    Connector c;
                                    try { c = FindPipingSystemMemberConnector(doc, r.Item1, r.Item2); }
                                    catch (Exception) { continue; }
                                    if (!PipingSystemMemberConnectorUsable(c)) continue;
                                    if (ConnectorBelongsToSystem(c, createdId)) continue;
                                    var addSet = new ConnectorSet();
                                    addSet.Insert(c);
                                    try
                                    {
                                        current.Add(addSet);
                                        doc.Regenerate();
                                    }
                                    catch (Exception)
                                    {
                                        try { doc.Regenerate(); } catch (Exception) { }
                                    }
                                    current = doc.GetElement(MakeId(createdId)) as PipingSystem;
                                    if (current == null) throw new ToolFailure("The created piping system disappeared while adding members.");
                                    var associated = false;
                                    try { associated = ConnectorBelongsToSystem(FindPipingSystemMemberConnector(doc, r.Item1, r.Item2), createdId); } catch (Exception) { }
                                    if (!associated)
                                    {
                                        foreach (Element member in current.Elements)
                                            if (IdValue(member.Id) == r.Item1) { associated = true; break; }
                                    }
                                    if (!associated)
                                        throw new ToolFailure("Could not add connector " + r.Item1 + ":" + r.Item2 + " to the piping system.");
                                }
                            }
                            step = "removeTemp";
                            try { if (tempInstance != null && tempInstance.IsValidObject) doc.Delete(tempInstance.Id); } catch (Exception) { }
                            doc.Regenerate();
                            created = doc.GetElement(MakeId(createdId)) as PipingSystem;
                            if (created == null || !created.IsValidObject)
                                throw new ToolFailure("The created piping system is no longer valid after removing the temporary base fixture.");
                            step = "verifyCreated";
                            var createdIds = new HashSet<long>();
                            foreach (Element e in created.Elements) createdIds.Add(IdValue(e.Id));
                            var createdMissing = requestedElements.Where(id => !createdIds.Contains(id)).ToList();
                            var createdExtra = createdIds.Where(id => !requestedElements.Contains(id)).ToList();
                            if (createdMissing.Count > 0)
                                throw new ToolFailure("Created system is missing " + createdMissing.Count + " requested element(s).");
                            if (createdExtra.Count > 0)
                                throw new ToolFailure("Created system contains " + createdExtra.Count + " unexpected element(s).");
                            step = "changeType";
                            try
                            {
                                var changedTypeId = created.ChangeTypeId(targetTypeId);
                                doc.Regenerate();
                                if (changedTypeId != null && changedTypeId != ElementId.InvalidElementId) createdId = IdValue(changedTypeId);
                            }
                            catch (Exception ex) { throw new ToolFailure("Could not change system type to \"" + systemType + "\": " + ex.Message); }
                            created = doc.GetElement(MakeId(createdId)) as PipingSystem;
                            if (created == null) throw new ToolFailure("The created piping system disappeared after type change.");
                            step = "replaceOldSystems";
                            var oldSystemIds = new JArray();
                            var oldSystems = new FilteredElementCollector(doc).OfClass(typeof(PipingSystem)).Cast<PipingSystem>()
                                .Where(s => string.Equals(s.Name, name, StringComparison.Ordinal) && IdValue(s.Id) != createdId).ToList();
                            foreach (var old in oldSystems)
                            {
                                var oldId = IdValue(old.Id);
                                doc.Delete(old.Id);
                                oldSystemIds.Add(oldId);
                            }
                            doc.Regenerate();
                            created = doc.GetElement(MakeId(createdId)) as PipingSystem;
                            if (created == null) throw new ToolFailure("The created system disappeared before rename.");
                            step = "rename";
                            created.Name = name;
                            doc.Regenerate();
                            step = "verifyFinal";
                            var finalSys = doc.GetElement(MakeId(createdId)) as PipingSystem;
                            if (finalSys == null) throw new ToolFailure("The created piping system disappeared.");
                            var actualElements = new HashSet<long>();
                            foreach (Element e in finalSys.Elements) actualElements.Add(IdValue(e.Id));
                            var missing = requestedElements.Where(id => !actualElements.Contains(id)).ToList();
                            var extra = actualElements.Where(id => !requestedElements.Contains(id)).ToList();
                            if (missing.Count > 0)
                                throw new ToolFailure("System Elements is missing " + missing.Count + " requested element(s).");
                            if (extra.Count > 0)
                                throw new ToolFailure("System Elements contains " + extra.Count + " unexpected element(s).");
                            var typeElem = doc.GetElement(finalSys.GetTypeId()) as PipingSystemType;
                            var memberNames = new JObject();
                            foreach (var eid in requestedElements)
                            {
                                var e = doc.GetElement(new ElementId((int)eid));
                                if (e == null) continue;
                                try
                                {
                                    var p = e.get_Parameter(BuiltInParameter.RBS_SYSTEM_NAME_PARAM);
                                    if (p != null) memberNames[eid.ToString()] = p.AsString() ?? p.AsValueString() ?? "";
                                }
                                catch (Exception) { }
                            }
                            result["creationMode"] = mode;
                            result["systemId"] = IdValue(finalSys.Id);
                            result["systemType"] = typeElem != null ? (typeElem.Name ?? "") : "";
                            result["classification"] = typeElem != null ? typeElem.SystemClassification.ToString() : "";
                            result["requestedConnectors"] = refs.Count;
                            result["requestedElements"] = requestedElements.Count;
                            result["elements"] = finalSys.Elements.Size;
                            result["missingElements"] = new JArray(missing.Cast<object>().ToArray());
                            result["extraElements"] = new JArray(extra.Cast<object>().ToArray());
                            result["oldSystemIds"] = oldSystemIds;
                            result["baseEquipmentConnectorCleared"] = finalSys.BaseEquipmentConnector == null;
                            result["memberSystemNames"] = memberNames;
                            return result;
                        }, out var txWarnings, deleteAllWarnings: true);
                        allWarnings.AddRange(txWarnings ?? new List<string>());
                        results.Add(groupResult);
                        applied = true;
                        break;
                    }
                    catch (Exception ex)
                    {
                        lastStep = step;
                        lastError = ex.Message;
                    }
                }
                if (!applied)
                    problems.Add(new JObject { ["name"] = name, ["step"] = lastStep, ["reason"] = lastError });
            }
            var outcome = new JObject
            {
                ["applied"] = results.Count > 0,
                ["groups"] = results,
                ["problems"] = problems,
            };
            AddWarnings(outcome, allWarnings.Take(20).ToList());
            return outcome;
        }

        private static bool ConnectorBelongsToSystem(Connector connector, long systemId)
        {
            try
            {
                var system = connector != null ? connector.MEPSystem : null;
                return system != null && system.Id != null && IdValue(system.Id) == systemId;
            }
            catch (Exception) { return false; }
        }
    }
}
