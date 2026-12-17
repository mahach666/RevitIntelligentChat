using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using NetIntelligentChat.Core.Tools;
using static RevitIntelligentChat.Core.Revit.RevitSchema;

namespace RevitIntelligentChat.Core.Revit
{
    public sealed partial class RevitTools
    {
        private IEnumerable<ToolEntry> MepEntries()
        {
            const string g = RevitToolGroups.Mep;

            yield return GatewayRead(g, "list_mep_types",
                "List loaded duct, pipe, conduit and cable tray types and mechanical/piping system types, including duct shape and system classification. Use ids to choose the correct run and system type before creating MEP runs.",
                ToolArgs.Schema(new JObject
                {
                    ["kind"] = Enum("Type group (default all)", "all", "duct", "pipe", "conduit", "cableTray", "mechanicalSystem", "pipingSystem"),
                    ["name"] = Str("Optional name substring"),
                }));

            yield return ReadTool(g, "list_mep_systems",
                "MEP systems and zones in the model: domain=all|mechanical|piping|electrical (default all). Returns a set sN: id, name, domain, systemType, elementsCount, elements (first ids).",
                ToolArgs.Schema(new JObject
                {
                    ["domain"] = Enum("System domain", "all", "mechanical", "piping", "electrical"),
                }),
                (args, ct) => ReadFromGateway("list_mep_systems", args, ct));

            yield return ReadTool(g, "get_mep_connectors",
                "Connectors of MEP elements (elementIds, up to 50): elementId, connectorId, domain (HVAC/Piping/Electrical), shape, dimensions in mm, origin in mm, dimensionless direction, flow, system, connected element and connector. Returns a JSON array per element.",
                ToolArgs.Schema(new JObject
                {
                    ["elementIds"] = Ids("ElementId of MEP elements (up to 50)"),
                }, "elementIds"),
                (args, ct) => ReadFromGateway("get_mep_connectors", args, ct));

            yield return ReadTool(g, "analyze_mep_network",
                "Trace an MEP network from element elementId through connected connectors (depth maxDepth, default 6): list of network elements, their connectors and detected breaks (unconnected connectors). Returns JSON; skippedCount reports incomplete reads.",
                ToolArgs.Schema(new JObject
                {
                    ["elementId"] = Int("ElementId of the MEP element to start from"),
                    ["maxDepth"] = Int("Traversal depth (default 6)"),
                }, "elementId"),
                (args, ct) => ReadFromGateway("analyze_mep_network", args, ct));

            yield return ReadTool(g, "find_mep_issues",
                "Find MEP network issues: unconnected connectors, dead ends, elements in broken systems. Returns a set sN: elementId, category, system, issue, connectorId, detail.",
                ToolArgs.Schema(new JObject
                {
                    ["domain"] = Enum("Domain", "all", "mechanical", "piping", "electrical"),
                    ["limit"] = Int("Number of issues to show (default 200)"),
                }),
                (args, ct) => ReadFromGateway("find_mep_issues", args, ct));

            yield return GatewayRead(g, "check_mep_network_sizes",
                "Audit the physically connected duct or pipe network starting at elementId. Checks tees and taps for a branch larger than the run, oversized tees behind reducers, isolated narrowing/widening, unexpected changes along known flow, disconnected ends and connector size/gap mismatches. Supports round, rectangular and flat oval sections. Does not resize elements. Classification and flow direction can be unknown; nearby equipment/accessories are reported as exceptions, not silently ignored. Inspect skipped, truncated and limitations.",
                ToolArgs.Schema(new JObject
                {
                    ["elementId"] = Int("Id of a duct, pipe, fitting or connected MEP component in the network"),
                    ["domain"] = Enum("Choose duct or pipe for equipment with both domains; auto requires an unambiguous domain", "auto", "duct", "pipe"),
                    ["maxElements"] = Int("Maximum network elements to inspect, default 2000, maximum 10000"),
                    ["limit"] = Int("Maximum detailed issues and exceptions returned, default 200, maximum 1000"),
                    ["tolerancePercent"] = Num("Relative cross-sectional area tolerance in percent, default 5"),
                    ["accessoryDistanceMm"] = Num("A short connecting duct/pipe up to this length is considered near equipment/accessory, default 1000 mm"),
                    ["flowPolicy"] = Enum("auto infers supply/collecting orientation from system classification; unknown directions remain unverified", "auto", "increaseAlongFlow", "decreaseAlongFlow", "off"),
                    ["stopAtEquipment"] = Bool("Stop traversal at equipment and terminals to avoid joining unrelated networks; default true"),
                }, "elementId"));

            yield return GatewayWrite(g, "create_mep_runs",
                "Create MEP runs: kind=duct|pipe|conduit|cableTray, start and end in mm, level (name or id), typeName/typeId — run type (duct/pipe/cable tray/conduit), systemTypeName/systemTypeId — system type (if omitted, the first available). Optional diameter (mm, for round duct/pipe/conduit), width/height (mm, for rectangular duct/cableTray) are set via a parameter if the type has it. Returns ids of created elements and warnings.",
                ToolArgs.Schema(new JObject
                {
                    ["runs"] = Array(Object(new[]
                    {
                        P("kind", Enum("Run type", "duct", "pipe", "conduit", "cableTray")),
                        P("start", Point("Start of the run, mm")),
                        P("end", Point("End of the run, mm")),
                        P("level", Str("Level name or id")),
                        P("typeName", Str("Run type name")),
                        P("typeId", Int("ElementId of the run type")),
                        P("systemTypeName", Str("System type name")),
                        P("systemTypeId", Int("ElementId of the system type")),
                        P("diameter", Num("Diameter, mm (round duct, pipe, conduit)")),
                        P("width", Num("Width, mm (duct, cableTray)")),
                        P("height", Num("Height, mm (duct, cableTray)")),
                    }, "kind", "start", "end", "level"), "Runs to create"),
                    ["dryRun"] = Bool("Show the plan without changing the model"),
                }, "runs"));

            yield return GatewayWrite(g, "connect_mep_elements",
                "Connect MEP elements: connections — an array of {elementId, connectorId?, otherElementId, otherConnectorId?}. If connectorId/otherConnectorId are not specified, the nearest free connectors of a matching domain are used. Returns the outcome for each pair.",
                ToolArgs.Schema(new JObject
                {
                    ["connections"] = Array(Object(new[]
                    {
                        P("elementId", Int("ElementId of the first element")),
                        P("connectorId", Int("Connector id of the first element")),
                        P("otherElementId", Int("ElementId of the second element")),
                        P("otherConnectorId", Int("Connector id of the second element")),
                    }, "elementId", "otherElementId"), "Connections"),
                    ["dryRun"] = Bool("Show the plan without changing the model"),
                }, "connections"));

            yield return GatewayWrite(g, "create_mep_fittings",
                "Create physical MEP fittings between explicit free end connectors: elbow, transition and union require two connectors; tee requires three, with the branch connector last; takeoff requires one branch connector and mainElementId of the main duct or pipe. First inspect connectors and geometry. Revit routing preferences and loaded fitting families must support the fitting. Each item reports its created id or an error.",
                ToolArgs.Schema(new JObject
                {
                    ["fittings"] = Array(Object(new[]
                    {
                        P("kind", Enum("Fitting type", "elbow", "transition", "union", "tee", "takeoff")),
                        P("connectors", Array(Object(new[]
                        {
                            P("elementId", Int("Owner element id")),
                            P("connectorId", Int("Free end connector id")),
                        }, "elementId", "connectorId"), "Two connectors; three for a tee, branch last; one branch connector for a takeoff")),
                        P("mainElementId", Int("Main duct or pipe id for a takeoff")),
                    }, "kind", "connectors"), "Fittings to create"),
                    ["dryRun"] = Bool("Show the plan without changing the model"),
                }, "fittings"));

            yield return GatewayWrite(g, "create_spaces",
                "Create MEP spaces on level level at points point (x, y in mm inside a closed loop): optional name and number. Returns ids and placement status.",
                ToolArgs.Schema(new JObject
                {
                    ["spaces"] = Array(Object(new[]
                    {
                        P("level", Str("Level name or id")),
                        P("point", Point("Point inside the future space, mm")),
                        P("name", Str("Space name")),
                        P("number", Str("Space number")),
                    }, "level", "point"), "Spaces to create"),
                    ["dryRun"] = Bool("Show the plan without changing the model"),
                }, "spaces"));

            yield return GatewayWrite(g, "create_spaces_from_linked_rooms",
                "Create MEP spaces from an explicit list of placed rooms in a room-bounding Revit link. Supply the host level and phase explicitly. Room locations are transformed into host coordinates; duplicate spaces and area mismatches abort the whole transaction. Space numbers are assigned by Revit. No airflows are inferred.",
                ToolArgs.Schema(new JObject
                {
                    ["linkInstanceId"] = Int("Host RevitLinkInstance id"),
                    ["roomIds"] = Ids("Explicit room ids in the linked document, 1–100"),
                    ["level"] = Str("Host level name or id"),
                    ["phaseId"] = Int("Host phase element id"),
                    ["worksetName"] = Str("Optional existing host workset name"),
                    ["dryRun"] = Bool("Show the plan without changing the model"),
                }, "linkInstanceId", "roomIds", "level", "phaseId"));
        }
    }
}
