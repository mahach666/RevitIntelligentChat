using System.Collections.Generic;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using NetIntelligentChat.Core.Tools;
using static RevitIntelligentChat.Core.Revit.RevitSchema;

namespace RevitIntelligentChat.Core.Revit
{
    public sealed partial class RevitTools
    {
        private IEnumerable<ToolEntry> LinkEntries()
        {
            const string g = RevitToolGroups.Links;

            yield return ReadTool(g, "list_links",
                "Linked and imported model files: id, type (RevitLink, CADLink, CADImport, IFC, Image, PointCloud), name, path, loaded, pinned, offset and rotation, instance count, status (whether the file is found). Returns a set sN.",
                ToolArgs.Schema(new JObject
                {
                    ["kind"] = Str("Filter by type: RevitLink, CADLink, CADImport, IFC, Image, PointCloud or part of it"),
                }),
                (args, ct) => ReadFromGateway("list_links", args, ct));

            yield return WriteTool(g, "manage_links",
                "Manage links and imports: action=linkRevit|linkCad|importCad — add from path (for Revit links optional origin in mm and rotationDeg around the vertical axis place the link instance; the path must be in a folder allowed to the chat; for CAD you can specify viewId); action=unload|reload — unload/reload a Revit link (elementIds — ids of link instances or types); action=pin|unpin — pin/unpin (elementIds); action=remove — delete a link or import (elementIds). The change is confirmed with a card; files outside allowed folders are confirmed by the user with an access card.",
                ToolArgs.Schema(new JObject
                {
                    ["action"] = Enum("Operation", "linkRevit", "linkCad", "importCad", "unload", "reload", "pin", "unpin", "remove"),
                    ["path"] = Str("Full path to the .rvt, .dwg, .dxf, etc. file"),
                    ["origin"] = Point("Link instance origin in mm (linkRevit, default 0,0,0)"),
                    ["rotationDeg"] = Num("Link instance rotation around vertical Z axis in degrees (linkRevit, default 0)"),
                    ["elementIds"] = Ids("ElementId of links/imports or their types"),
                    ["viewId"] = Int("View to place the CAD import on (default active)"),
                    ["name"] = Str("Link name (optional)"),
                    ["dryRun"] = Bool("Show the plan without changing the model"),
                }, "action"),
                async (args, ct) =>
                {
                    var copy = (JObject)args.DeepClone();
                    var action = (string)copy["action"];
                    if (action == "linkRevit" || action == "linkCad" || action == "importCad")
                        copy["path"] = await AuthorizeReadFileAsync((string)copy["path"], ct).ConfigureAwait(false);
                    return await WriteAsync("manage_links", copy, ct, ToolArgs.Bool(args, "dryRun")).ConfigureAwait(false);
                });

            yield return ReadTool(g, "shared_coordinates",
                "Model shared coordinates: project base point, survey point, sites, offset and rotation of linked models relative to the shared coordinate system. Returns JSON.",
                ToolArgs.Schema(new JObject()),
                (args, ct) => ReadFromGateway("shared_coordinates", args, ct));

            yield return GatewayWrite(g, "delete_cad_imports",
                "Delete imported CAD elements (ImportInstance) from the model; includeLinks=true also deletes CAD links (CADLink). Always confirmed with a card; dryRun shows the list and count.",
                ToolArgs.Schema(new JObject
                {
                    ["includeLinks"] = Bool("Also delete CAD links (default false)"),
                    ["dryRun"] = Bool("Show what will be deleted without changing the model"),
                }));
        }
    }
}
