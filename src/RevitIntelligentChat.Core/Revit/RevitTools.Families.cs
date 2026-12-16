using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using NetIntelligentChat.Core.Mcp;
using NetIntelligentChat.Core.Tools;
using static RevitIntelligentChat.Core.Revit.RevitSchema;

namespace RevitIntelligentChat.Core.Revit
{
    public sealed partial class RevitTools
    {
        private IEnumerable<ToolEntry> FamilyEntries()
        {
            const string g = RevitToolGroups.Families;

            yield return GatewayRead(g, "list_families",
                "Families loaded into the project and their types: family, category, type, typeId, instance count, whether in-place. Returns a set sN. With includeTypes=false — one row per family with type and instance counts.",
                ToolArgs.Schema(new JObject
                {
                    ["category"] = Str("Category: OST_Doors, Doors, “Doors”, etc."),
                    ["name"] = Str("Part of the family or type name"),
                    ["includeTypes"] = Bool("Show each type as a separate row (default true)"),
                }));

            yield return GatewayRead(g, "get_family_details",
                "Family details: category, types (id, name, instance count), type parameters, family file path and size (if known), whether the family is in-place.",
                ToolArgs.Schema(new JObject
                {
                    ["family"] = Str("Family name"),
                    ["familyId"] = Int("ElementId of the family (Family)"),
                }));

            yield return WriteTool(g, "load_family",
                "Load a family from an .rfa file (path) into the project. The file must be in a folder allowed to the chat (the user can allow a folder outside the list with a card). Returns the family id and created/available types. The change is confirmed with a card.",
                ToolArgs.Schema(new JObject
                {
                    ["path"] = Str("Full path to the .rfa file"),
                    ["dryRun"] = Bool("Check the path and show the plan without loading"),
                }, "path"),
                async (args, ct) =>
                {
                    var copy = (JObject)args.DeepClone();
                    copy["path"] = await AuthorizeReadFileAsync((string)copy["path"], ct).ConfigureAwait(false);
                    return await WriteAsync("load_family", copy, ct, ToolArgs.Bool(args, "dryRun")).ConfigureAwait(false);
                });

            yield return GatewayWrite(g, "manage_family_types",
                "Manage family types in the project: action=duplicate — create a copy of type typeId named newName; action=rename — rename type typeId to newName; action=delete — delete type typeId (if it has no instances). The change is confirmed with a card.",
                ToolArgs.Schema(new JObject
                {
                    ["action"] = Enum("Operation", "duplicate", "rename", "delete"),
                    ["typeId"] = Int("ElementId of the type (FamilySymbol) from list_families"),
                    ["newName"] = Str("New type name (duplicate, rename)"),
                    ["dryRun"] = Bool("Show the plan without changing the model"),
                }, "action", "typeId"));

            yield return GatewayRead(g, "audit_families",
                "Family and type audit: unused families and types, in-place families, families with many types, duplicate type names. Returns a set sN with issues and recommendations.",
                ToolArgs.Schema(new JObject
                {
                    ["category"] = Str("Limit to a category"),
                    ["includeUnused"] = Bool("Find unused families and types (default true)"),
                    ["includeInPlace"] = Bool("Find in-place families (default true)"),
                }));
        }
    }
}
