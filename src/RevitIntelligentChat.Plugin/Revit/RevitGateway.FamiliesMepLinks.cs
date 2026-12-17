using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Electrical;
using Autodesk.Revit.DB.Mechanical;
using Autodesk.Revit.DB.Plumbing;
using Autodesk.Revit.UI;
using Newtonsoft.Json.Linq;
using NetIntelligentChat.Core.Tools;
using RevitIntelligentChat.Core.Revit;
using static RevitIntelligentChat.Plugin.Revit.RevitHelpers;

namespace RevitIntelligentChat.Plugin.Revit
{
    internal sealed partial class RevitGateway
    {
        // ---- load_family / manage_family_types ----

        private RevitWritePlan PrepareLoadFamily(UIApplication app, JObject args)
        {
            RequireDoc(app);
            var path = RequiredStr(args, "path");
            if (!File.Exists(path))
                throw new ToolFailure("Family file not found: " + path);
            var lines = new List<string>
            {
                "Load family from file: " + path,
                "If a family with the same name is already loaded, Revit may update it or report that the family already exists.",
            };
            return Plan("Load family \"" + Path.GetFileName(path) + "\"", lines, new JObject { ["path"] = path });
        }

        private JObject ApplyLoadFamily(UIApplication app, JObject payload)
        {
            var doc = RequireDoc(app);
            var path = (string)payload["path"];
            Family family = null;
            List<string> warnings;
            InTransaction(doc, "RevitIntelligentChat: load family", () =>
            {
                doc.LoadFamily(path, out family);
                return 0;
            }, out warnings);
            if (family == null)
            {
                var baseName = Path.GetFileNameWithoutExtension(path);
                family = new FilteredElementCollector(doc).OfClass(typeof(Family)).Cast<Family>()
                    .FirstOrDefault(f => string.Equals(f.Name, baseName, StringComparison.OrdinalIgnoreCase));
            }
            if (family == null)
                throw new ToolFailure("Revit did not load the family from file " + path + " (the file may be corrupted or not a Revit family).");
            var types = new JArray();
            foreach (var id in family.GetFamilySymbolIds())
            {
                var symbol = doc.GetElement(id) as FamilySymbol;
                if (symbol != null)
                    types.Add(new JObject { ["id"] = IdValue(symbol.Id), ["name"] = symbol.Name ?? "" });
            }
            var result = new JObject
            {
                ["applied"] = true,
                ["familyId"] = IdValue(family.Id),
                ["familyName"] = family.Name ?? "",
                ["types"] = types,
            };
            AddWarnings(result, warnings);
            return result;
        }

        private RevitWritePlan PrepareManageFamilyTypes(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var action = (RequiredStr(args, "action") ?? "").ToLowerInvariant();
            if (action != "duplicate" && action != "rename" && action != "delete")
                throw new ToolFailure("action must be duplicate, rename, or delete.");
            var typeId = OptLong(args, "typeId");
            if (!typeId.HasValue) throw new ToolFailure("Family type typeId is not specified.");
            var type = doc.GetElement(MakeId(typeId.Value)) as ElementType;
            if (type == null) throw new ToolFailure("Type with id " + typeId.Value + " not found.");
            var newName = Str(args, "newName");
            var lines = new List<string>();
            if (action == "duplicate" || action == "rename")
            {
                if (string.IsNullOrWhiteSpace(newName)) throw new ToolFailure("newName is required for " + action + ".");
                if (action == "rename" && newName == type.Name)
                    return Plan("Rename type", new[] { "The name already matches." }, new JObject(), "The type name is already \"" + newName + "\".");
                lines.Add((action == "duplicate" ? "Duplicate type" : "Rename type") + " \"" + (type.Name ?? "") + "\" (id " + typeId.Value + ")" + (action == "duplicate" ? " to \"" + newName + "\"" : " → \"" + newName + "\""));
            }
            else
            {
                var count = 0;
                try
                {
                    count = new FilteredElementCollector(doc).OfClass(typeof(FamilyInstance)).Cast<FamilyInstance>().Count(fi => fi.GetTypeId() == type.Id);
                }
                catch (Exception)
                {
                }
                if (count > 0)
                    throw new ToolFailure("Cannot delete type \"" + (type.Name ?? "") + "\": the model contains instances of it (" + count + "). Change their type or delete them first.");
                lines.Add("Delete type \"" + (type.Name ?? "") + "\" (id " + typeId.Value + ")");
            }
            return Plan(action == "duplicate" ? "Duplicate family type" : action == "rename" ? "Rename family type" : "Delete family type", lines, new JObject
            {
                ["action"] = action,
                ["typeId"] = typeId.Value,
                ["newName"] = newName ?? "",
            });
        }

        private JObject ApplyManageFamilyTypes(UIApplication app, JObject payload)
        {
            var doc = RequireDoc(app);
            var action = (string)payload["action"];
            var typeId = MakeId((long)payload["typeId"]);
            var newName = (string)payload["newName"];
            List<string> warnings;
            var result = new JObject { ["applied"] = true, ["action"] = action };
            InTransaction(doc, "RevitIntelligentChat: family types", () =>
            {
                var type = doc.GetElement(typeId) as ElementType;
                if (type == null) throw new ToolFailure("Type not found.");
                if (action == "duplicate")
                {
                    var newType = type.Duplicate(newName);
                    if (newType == null) throw new ToolFailure("Revit could not create a type named \"" + newName + "\" (the name may already be in use).");
                    result["typeId"] = IdValue(newType.Id);
                    result["name"] = newType.Name ?? "";
                }
                else if (action == "rename")
                {
                    type.Name = newName;
                    result["typeId"] = IdValue(type.Id);
                    result["name"] = type.Name ?? "";
                }
                else
                {
                    doc.Delete(typeId);
                    result["deleted"] = true;
                }
                return 0;
            }, out warnings);
            AddWarnings(result, warnings);
            return result;
        }

        private RevitReadResult ListMepTypes(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var kind = (Str(args, "kind", "all") ?? "all").ToLowerInvariant();
            var filter = Str(args, "name");
            var groups = new Dictionary<string, Type>
            {
                ["duct"] = typeof(DuctType), ["pipe"] = typeof(PipeType),
                ["conduit"] = typeof(ConduitType), ["cabletray"] = typeof(CableTrayType),
                ["mechanicalsystem"] = typeof(MechanicalSystemType), ["pipingsystem"] = typeof(PipingSystemType),
            };
            if (kind != "all" && !groups.ContainsKey(kind)) throw new ToolFailure("Unknown MEP type group: " + kind);
            var rows = new List<object[]>();
            foreach (var group in groups.Where(g => kind == "all" || g.Key == kind))
            {
                foreach (var type in new FilteredElementCollector(doc).OfClass(group.Value).Cast<ElementType>())
                {
                    if (!string.IsNullOrWhiteSpace(filter) && (type.Name ?? "").IndexOf(filter, StringComparison.OrdinalIgnoreCase) < 0) continue;
                    var mechanical = type as MechanicalSystemType;
                    var piping = type as PipingSystemType;
                    var classification = mechanical != null ? mechanical.SystemClassification.ToString() : piping != null ? piping.SystemClassification.ToString() : "";
                    var duct = type as DuctType;
                    rows.Add(new object[] { group.Key, IdValue(type.Id), type.FamilyName ?? "", type.Name ?? "", classification, duct != null ? duct.Shape.ToString() : "" });
                }
            }
            return RevitReadResult.FromTable(new RevitTable("MEP types", new[] { "kind", "typeId", "family", "name", "systemClassification", "shape" }, rows));
        }

        // ---- create_mep_runs ----

        private RevitWritePlan PrepareCreateMepRuns(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var items = Objects(args, "runs").ToList();
            if (items.Count == 0) throw new ToolFailure("No runs specified.");
            var payloadItems = new JArray();
            var lines = new List<string>();
            foreach (var item in items)
            {
                var kind = RequiredStr(item, "kind").ToLowerInvariant();
                if (kind != "duct" && kind != "pipe" && kind != "conduit" && kind != "cabletray")
                    throw new ToolFailure("kind must be duct, pipe, conduit, or cableTray.");
                if (item["start"] == null || item["end"] == null) throw new ToolFailure("Each run requires start and end (mm).");
                var start = ToXyz(item["start"]);
                var end = ToXyz(item["end"]);
                if (start.IsAlmostEqualTo(end)) throw new ToolFailure("The start and end of the run are the same.");
                var level = string.IsNullOrWhiteSpace(Str(item, "level")) ? DefaultLevel(doc) : ResolveLevel(doc, Str(item, "level"));
                foreach (var dimension in new[] { "diameter", "width", "height" })
                    if (OptNum(item, dimension).HasValue && OptNum(item, dimension).Value <= 0)
                        throw new ToolFailure(dimension + " must be greater than zero.");
                if (kind == "duct" && OptNum(item, "diameter").HasValue && (OptNum(item, "width").HasValue || OptNum(item, "height").HasValue))
                    throw new ToolFailure("Specify duct diameter or width/height, not both.");
                var entry = new JObject
                {
                    ["kind"] = kind,
                    ["start"] = item["start"].DeepClone(),
                    ["end"] = item["end"].DeepClone(),
                    ["levelId"] = IdValue(level.Id),
                };
                ElementType type;
                if (kind == "duct")
                {
                    type = ResolveType(doc, item, typeof(DuctType), allowDefault: true, what: "duct type");
                    entry["typeId"] = IdValue(type.Id);
                    var systemType = (Str(item, "systemTypeId") != null || !string.IsNullOrWhiteSpace(Str(item, "systemTypeName")))
                        ? ResolveType(doc, item, typeof(MechanicalSystemType), allowDefault: true, typeNameField: "systemTypeName", typeIdField: "systemTypeId", what: "mechanical system type")
                        : new FilteredElementCollector(doc).OfClass(typeof(MechanicalSystemType)).Cast<ElementType>().FirstOrDefault();
                    if (systemType == null) throw new ToolFailure("The project has no mechanical system type.");
                    entry["systemTypeId"] = IdValue(systemType.Id);
                    if (OptNum(item, "diameter").HasValue) entry["diameter"] = OptNum(item, "diameter").Value;
                    if (OptNum(item, "width").HasValue) entry["width"] = OptNum(item, "width").Value;
                    if (OptNum(item, "height").HasValue) entry["height"] = OptNum(item, "height").Value;
                }
                else if (kind == "pipe")
                {
                    type = ResolveType(doc, item, typeof(PipeType), allowDefault: true, what: "pipe type");
                    entry["typeId"] = IdValue(type.Id);
                    var systemType = (Str(item, "systemTypeId") != null || !string.IsNullOrWhiteSpace(Str(item, "systemTypeName")))
                        ? ResolveType(doc, item, typeof(PipingSystemType), allowDefault: true, typeNameField: "systemTypeName", typeIdField: "systemTypeId", what: "piping system type")
                        : new FilteredElementCollector(doc).OfClass(typeof(PipingSystemType)).Cast<ElementType>().FirstOrDefault();
                    if (systemType == null) throw new ToolFailure("The project has no piping system type.");
                    entry["systemTypeId"] = IdValue(systemType.Id);
                    if (OptNum(item, "diameter").HasValue) entry["diameter"] = OptNum(item, "diameter").Value;
                }
                else if (kind == "conduit")
                {
                    type = ResolveType(doc, item, typeof(ConduitType), allowDefault: true, what: "conduit type");
                    entry["typeId"] = IdValue(type.Id);
                    if (OptNum(item, "diameter").HasValue) entry["diameter"] = OptNum(item, "diameter").Value;
                }
                else
                {
                    type = ResolveType(doc, item, typeof(CableTrayType), allowDefault: true, what: "cable tray type");
                    entry["typeId"] = IdValue(type.Id);
                    if (OptNum(item, "width").HasValue) entry["width"] = OptNum(item, "width").Value;
                    if (OptNum(item, "height").HasValue) entry["height"] = OptNum(item, "height").Value;
                }
                payloadItems.Add(entry);
                var systemName = entry["systemTypeId"] != null ? (doc.GetElement(MakeId((long)entry["systemTypeId"])) as ElementType)?.Name : null;
                lines.Add(kind + ": " + (type.Name ?? "") + " on level " + level.Name + (systemName == null ? "" : ", system " + systemName) + ", " + PointJson(start).ToString(Newtonsoft.Json.Formatting.None) + " → " + PointJson(end).ToString(Newtonsoft.Json.Formatting.None) + " mm");
            }
            return Plan("Create MEP runs: " + payloadItems.Count, lines.Take(20), new JObject { ["runs"] = payloadItems });
        }

        private JObject ApplyCreateMepRuns(UIApplication app, JObject payload)
        {
            var doc = RequireDoc(app);
            var items = (payload["runs"] as JArray) ?? new JArray();
            var created = new JArray();
            var problems = new JArray();
            List<string> warnings;
            InTransaction(doc, "RevitIntelligentChat: create MEP runs", () =>
            {
                foreach (JObject item in items)
                {
                    using (var sub = new SubTransaction(doc))
                    {
                    sub.Start();
                    try
                    {
                        var kind = (string)item["kind"];
                        var start = ToXyz(item["start"]);
                        var end = ToXyz(item["end"]);
                        var levelId = MakeId((long)item["levelId"]);
                        var typeId = MakeId((long)item["typeId"]);
                        Element element;
                        if (kind == "duct")
                            element = Duct.Create(doc, MakeId((long)item["systemTypeId"]), typeId, levelId, start, end);
                        else if (kind == "pipe")
                            element = Pipe.Create(doc, MakeId((long)item["systemTypeId"]), typeId, levelId, start, end);
                        else if (kind == "conduit")
                            element = Conduit.Create(doc, typeId, start, end, levelId);
                        else
                            element = CableTray.Create(doc, typeId, start, end, levelId);
                        if (element == null) throw new ToolFailure("Revit did not create the run.");
                        if (item["diameter"] != null)
                        {
                            var bip = kind == "pipe" ? BuiltInParameter.RBS_PIPE_DIAMETER_PARAM : kind == "duct" ? BuiltInParameter.RBS_CURVE_DIAMETER_PARAM : BuiltInParameter.RBS_CONDUIT_DIAMETER_PARAM;
                            var p = element.get_Parameter(bip);
                            if (p == null || p.IsReadOnly || !p.Set(FromMm((double)item["diameter"])))
                                throw new ToolFailure("Could not set diameter for this run type.");
                        }
                        if (item["width"] != null || item["height"] != null)
                        {
                            if (item["width"] != null)
                            {
                                var bip = kind == "duct" ? BuiltInParameter.RBS_CURVE_WIDTH_PARAM : BuiltInParameter.RBS_CABLETRAY_WIDTH_PARAM;
                                var p = element.get_Parameter(bip);
                                if (p == null || p.IsReadOnly || !p.Set(FromMm((double)item["width"]))) throw new ToolFailure("Could not set width for this run type.");
                            }
                            if (item["height"] != null)
                            {
                                var bip = kind == "duct" ? BuiltInParameter.RBS_CURVE_HEIGHT_PARAM : BuiltInParameter.RBS_CABLETRAY_HEIGHT_PARAM;
                                var p = element.get_Parameter(bip);
                                if (p == null || p.IsReadOnly || !p.Set(FromMm((double)item["height"]))) throw new ToolFailure("Could not set height for this run type.");
                            }
                        }
                        var createdId = IdValue(element.Id);
                        if (sub.Commit() != TransactionStatus.Committed) throw new ToolFailure("Revit rolled back this run.");
                        created.Add(new JObject { ["id"] = createdId, ["kind"] = kind });
                    }
                    catch (Exception ex)
                    {
                        if (sub.GetStatus() == TransactionStatus.Started) sub.RollBack();
                        problems.Add(new JObject { ["kind"] = item["kind"].DeepClone(), ["reason"] = ex.Message });
                    }
                    }
                }
                return 0;
            }, out warnings);
            var result = new JObject { ["applied"] = created.Count > 0, ["created"] = created };
            if (problems.Count > 0) result["problems"] = new JArray(problems.Take(50));
            AddWarnings(result, warnings);
            return result;
        }

        // ---- connect_mep_elements ----

        private static List<Connector> ConnectorsOf(Element element)
        {
            var list = new List<Connector>();
            var manager = ConnectorManagerOf(element);
            if (manager == null)
                return list;
            try
            {
                foreach (Connector connector in manager.Connectors)
                    list.Add(connector);
            }
            catch (Exception)
            {
            }
            return list;
        }

        private static Connector FindConnector(Element element, int? id)
        {
            var connectors = ConnectorsOf(element);
            if (id.HasValue)
                return connectors.FirstOrDefault(c => c.Id == id.Value);
            return connectors.FirstOrDefault();
        }

        private RevitWritePlan PrepareConnectMepElements(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var items = Objects(args, "connections").ToList();
            if (items.Count == 0) throw new ToolFailure("No connections specified.");
            var payloadItems = new JArray();
            var lines = new List<string>();
            foreach (var item in items)
            {
                var idA = OptLong(item, "elementId");
                var idB = OptLong(item, "otherElementId");
                if (!idA.HasValue || !idB.HasValue) throw new ToolFailure("A connection must include elementId and otherElementId.");
                var a = GetElement(doc, idA.Value);
                var b = GetElement(doc, idB.Value);
                var connectorsA = ConnectorsOf(a);
                var connectorsB = ConnectorsOf(b);
                if (connectorsA.Count == 0 || connectorsB.Count == 0)
                    throw new ToolFailure("Element " + (connectorsA.Count == 0 ? idA.Value : idB.Value) + " has no MEP connectors.");
                var caId = OptInt(item, "connectorId");
                var cbId = OptInt(item, "otherConnectorId");
                var candidatesA = connectorsA.Where(c => c.ConnectorType == ConnectorType.End && (!caId.HasValue || c.Id == caId.Value) && !c.IsConnected).ToList();
                var candidatesB = connectorsB.Where(c => c.ConnectorType == ConnectorType.End && (!cbId.HasValue || c.Id == cbId.Value) && !c.IsConnected).ToList();
                var pair = (from x in candidatesA from y in candidatesB
                            where x.Domain == y.Domain && x.ConnectorType == ConnectorType.End && y.ConnectorType == ConnectorType.End
                            orderby x.Origin.DistanceTo(y.Origin)
                            select new { A = x, B = y }).FirstOrDefault();
                if (pair == null)
                    throw new ToolFailure("No compatible free end connector pair found for elements " + idA.Value + " and " + idB.Value + ".");
                var ca = pair.A;
                var cb = pair.B;
                payloadItems.Add(new JObject
                {
                    ["elementIdA"] = idA.Value,
                    ["connectorIdA"] = ca.Id,
                    ["elementIdB"] = idB.Value,
                    ["connectorIdB"] = cb.Id,
                });
                lines.Add(DescribeElement(doc, a) + " (connector " + ca.Id + ", " + ca.Domain + ") ↔ " + DescribeElement(doc, b) + " (connector " + cb.Id + ", " + cb.Domain + ")");
            }
            return Plan("Connect MEP elements: " + payloadItems.Count, lines.Take(20), new JObject { ["connections"] = payloadItems });
        }

        private JObject ApplyConnectMepElements(UIApplication app, JObject payload)
        {
            var doc = RequireDoc(app);
            var items = (payload["connections"] as JArray) ?? new JArray();
            var applied = 0;
            var problems = new JArray();
            List<string> warnings;
            InTransaction(doc, "RevitIntelligentChat: connect MEP elements", () =>
            {
                foreach (JObject item in items)
                {
                    using (var sub = new SubTransaction(doc))
                    {
                    sub.Start();
                    try
                    {
                        var a = doc.GetElement(MakeId((long)item["elementIdA"]));
                        var b = doc.GetElement(MakeId((long)item["elementIdB"]));
                        var ca = FindConnector(a, (int)item["connectorIdA"]);
                        var cb = FindConnector(b, (int)item["connectorIdB"]);
                        if (ca == null || cb == null) throw new ToolFailure("Connector not found.");
                        if (ca.IsConnected || cb.IsConnected) throw new ToolFailure("A selected connector is no longer free.");
                        ca.ConnectTo(cb);
                        if (!ca.IsConnectedTo(cb)) throw new ToolFailure("Revit did not connect the selected connectors.");
                        if (sub.Commit() != TransactionStatus.Committed) throw new ToolFailure("Revit rolled back this connection.");
                        applied++;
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
            var result = new JObject { ["applied"] = applied > 0, ["connected"] = applied };
            if (problems.Count > 0) result["problems"] = new JArray(problems.Take(50));
            AddWarnings(result, warnings);
            return result;
        }

        // ---- manage_links / delete_cad_imports ----

        private RevitWritePlan PrepareManageLinks(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var action = RequiredStr(args, "action");
            var lines = new List<string>();
            var payload = new JObject { ["action"] = action };
            if (action == "linkRevit" || action == "linkCad" || action == "importCad")
            {
                var path = RequiredStr(args, "path");
                if (!File.Exists(path)) throw new ToolFailure("Link file not found: " + path);
                payload["path"] = path;
                if (action != "linkRevit")
                {
                    var view = ResolveView(doc, args);
                    if (view == null) throw new ToolFailure("No view available to place the CAD file.");
                    payload["viewId"] = IdValue(view.Id);
                    lines.Add("Placement view: \"" + view.Name + "\"");
                }
                lines.Insert(0, (action == "linkRevit" ? "Link Revit model: " : action == "linkCad" ? "Link CAD: " : "Import CAD: ") + path);
            }
            else if (action == "unload" || action == "reload" || action == "pin" || action == "unpin" || action == "remove")
            {
                var ids = RequiredIds(args);
                var elements = ResolveElements(doc, ids, false);
                if (elements.Count == 0) throw new ToolFailure("The specified link elements were not found.");
                payload["elementIds"] = ToJArray(elements.Select(e => IdValue(e.Id)));
                lines.Add("Links: " + string.Join(", ", elements.Take(8).Select(e => "#" + IdValue(e.Id) + " " + (e.Name ?? ""))) + (elements.Count > 8 ? " …" : ""));
                var verb = action == "unload" ? "Unload" : action == "reload" ? "Reload" : action == "pin" ? "Pin" : action == "unpin" ? "Unpin" : "Delete";
                lines.Insert(0, verb + " links: " + elements.Count);
            }
            else
                throw new ToolFailure("action must be linkRevit, linkCad, importCad, unload, reload, pin, unpin, or remove.");
            return Plan("Links: " + action, lines, payload);
        }

        private JObject ApplyManageLinks(UIApplication app, JObject payload)
        {
            var doc = RequireDoc(app);
            var action = (string)payload["action"];
            var result = new JObject { ["applied"] = true, ["action"] = action };
            List<string> warnings;
            if (action == "linkRevit" || action == "linkCad" || action == "importCad")
            {
                InTransaction(doc, "RevitIntelligentChat: add link", () =>
                {
                    var path = (string)payload["path"];
                    if (action == "linkRevit")
                    {
                        var modelPath = ModelPathUtils.ConvertUserVisiblePathToModelPath(path);
                        var linkOptions = new RevitLinkOptions(false);
                        var loadResult = RevitLinkType.Create(doc, modelPath, linkOptions);
                        if (loadResult == null || loadResult.ElementId == null || loadResult.ElementId == ElementId.InvalidElementId)
                            throw new ToolFailure("Revit did not create a Revit link from file " + path + ".");
                        var instance = RevitLinkInstance.Create(doc, loadResult.ElementId);
                        result["linkTypeId"] = IdValue(loadResult.ElementId);
                        if (instance != null) result["instanceId"] = IdValue(instance.Id);
                    }
                    else
                    {
                        var view = doc.GetElement(MakeId((long)payload["viewId"])) as View;
                        if (view == null) throw new ToolFailure("Placement view for CAD not found.");
                        var options = new DWGImportOptions { Placement = ImportPlacement.Origin };
                        ElementId createdId;
                        bool ok = action == "linkCad" ? doc.Link(path, options, view, out createdId) : doc.Import(path, options, view, out createdId);
                        if (!ok || createdId == null || createdId == ElementId.InvalidElementId)
                            throw new ToolFailure("Revit did not " + (action == "linkCad" ? "link" : "import") + " CAD from file " + path + ".");
                        result["elementId"] = IdValue(createdId);
                    }
                    return 0;
                }, out warnings);
            }
            else
            {
                InTransaction(doc, "RevitIntelligentChat: manage links", () =>
                {
                    foreach (var id in Ids(payload, "elementIds"))
                    {
                        var element = doc.GetElement(MakeId(id));
                        if (element == null) continue;
                        if (action == "unload" || action == "reload")
                        {
                            var type = element as RevitLinkType ?? doc.GetElement(element.GetTypeId()) as RevitLinkType;
                            if (type == null) continue;
                            if (action == "unload")
                                type.Unload(null);
                            else
                                type.Reload();
                        }
                        else if (action == "pin" || action == "unpin")
                            element.Pinned = action == "pin";
                        else if (action == "remove")
                        {
                            var deleted = doc.Delete(element.Id);
                            if (deleted != null) result["deletedCount"] = (int?)result["deletedCount"] + deleted.Count;
                        }
                    }
                    return 0;
                }, out warnings);
            }
            AddWarnings(result, warnings);
            return result;
        }

        private RevitWritePlan PrepareDeleteCadImports(UIApplication app, JObject args)
        {
            var doc = RequireDoc(app);
            var includeLinks = Bool(args, "includeLinks", false);
            var ids = new List<long>();
            foreach (ImportInstance import in new FilteredElementCollector(doc).OfClass(typeof(ImportInstance)).Cast<ImportInstance>())
            {
                if (!includeLinks && import.IsLinked)
                    continue;
                ids.Add(IdValue(import.Id));
            }
            if (ids.Count == 0)
                return Plan("Delete imported CAD", new[] { "No imported CAD elements found." }, new JObject(), "The model has no imported CAD elements" + (includeLinks ? "." : " (CAD links were not included: includeLinks=false)."));
            var lines = new List<string>
            {
                "CAD elements to be deleted: " + ids.Count + (includeLinks ? " (including CAD links)" : " (imports only, excluding CAD links)"),
            };
            if (ids.Count > 0) lines.Add("First ids: " + string.Join(", ", ids.Take(10)));
            return Plan("Delete imported CAD: " + ids.Count, lines, new JObject { ["elementIds"] = ToJArray(ids) });
        }

        private JObject ApplyDeleteCadImports(UIApplication app, JObject payload)
        {
            var doc = RequireDoc(app);
            var ids = Ids(payload, "elementIds").Select(MakeId).ToList();
            List<string> warnings;
            ICollection<ElementId> deleted = null;
            InTransaction(doc, "RevitIntelligentChat: delete imported CAD", () =>
            {
                deleted = doc.Delete(ids);
                return 0;
            }, out warnings);
            var result = new JObject { ["applied"] = true, ["deletedCount"] = deleted != null ? deleted.Count : ids.Count };
            AddWarnings(result, warnings);
            return result;
        }
    }
}
