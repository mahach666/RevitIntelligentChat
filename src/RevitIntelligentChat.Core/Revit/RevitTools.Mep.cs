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

            yield return ReadTool(g, "list_mep_systems",
                "MEP systems and zones in the model: domain=all|mechanical|piping|electrical (default all). Returns a set sN: id, name, domain, systemType, elementsCount, elements (first ids).",
                ToolArgs.Schema(new JObject
                {
                    ["domain"] = Enum("System domain", "all", "mechanical", "piping", "electrical"),
                }),
                (args, ct) => ReadFromGateway("list_mep_systems", args, ct));

            yield return ReadTool(g, "get_mep_connectors",
                "Connectors of MEP elements (elementIds, up to 50): elementId, connectorId, domain (HVAC/Piping/Electrical), shape, dimensions in mm, origin and direction in mm, flow, system, connected element and connector. Returns a JSON array per element.",
                ToolArgs.Schema(new JObject
                {
                    ["elementIds"] = Ids("ElementId of MEP elements (up to 50)"),
                }, "elementIds"),
                (args, ct) => ReadFromGateway("get_mep_connectors", args, ct));

            yield return ReadTool(g, "analyze_mep_network",
                "Trace an MEP network from element elementId through connected connectors (depth maxDepth, default 6): list of network elements, their connectors and detected breaks (unconnected connectors). Returns JSON.",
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

            yield return GatewayWrite(g, "create_mep_runs",
                "Create MEP runs: kind=duct|pipe|conduit|cableTray, start and end in mm, level (name or id), typeName/typeId — run type (duct/pipe/cable tray/conduit), systemTypeName/systemTypeId — system type (if omitted, the first available). Optional diameter (mm, for pipe/conduit), width/height (mm, for duct/cableTray) are set via a parameter if the type has it. Returns ids of created elements and warnings.",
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
                        P("diameter", Num("Diameter, mm (pipe, conduit)")),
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
        }
    }
}
