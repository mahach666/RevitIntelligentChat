using System.Collections.Generic;
using System.Linq;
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

            yield return WriteTool(g, "create_family_document",
                "Create a new .rfa from an .rft template or copy an editable family loaded in the active project, preserving its parameters and GUIDs. Pass exactly one source. The output must be a new file. Returns the opened family document path.",
                ToolArgs.Schema(new JObject
                {
                    ["path"] = Str("Full output path to a new .rfa"),
                    ["template"] = Str("Full path to an .rft template"),
                    ["sourceFamily"] = Str("Exact name of an editable family in the active project"),
                    ["activate"] = Bool("Activate the new family in Revit (default true)"),
                    ["dryRun"] = Bool("Show the plan without creating a file"),
                }, "path"),
                async (args, ct) =>
                {
                    var copy = (JObject)args.DeepClone();
                    copy["path"] = await AuthorizeWriteFileAsync((string)copy["path"], ct).ConfigureAwait(false);
                    if (!string.IsNullOrWhiteSpace((string)copy["template"]))
                        copy["template"] = await AuthorizeReadFileAsync((string)copy["template"], ct).ConfigureAwait(false);
                    return await WriteAsync("create_family_document", copy, ct, ToolArgs.Bool(args, "dryRun")).ConfigureAwait(false);
                });

            yield return GatewayRead(g, "inspect_family_document",
                "Inspect an open RFA: category, family parameters with GUIDs and formulas, values by type, forms with IDs, and duct connector and parameter bindings. Use the exact path or title to inspect a background family.",
                ToolArgs.Schema(new JObject
                {
                    ["document"] = Str("Exact path or title of an open RFA; omit to use the active document"),
                }));

            yield return GatewayWrite(g, "edit_family_document",
                "Apply ordered family editor operations in one transaction. See the operation schemas for shapes and binding names. IDs from inspect_family_document or aliases from earlier operations can be used as connector hosts. Save the RFA separately.",
                ToolArgs.Schema(new JObject
                {
                    ["document"] = Str("Exact path or title of an open RFA; omit to use the active document"),
                    ["operations"] = FamilyOperationSchema(),
                    ["dryRun"] = Bool("Show the operation plan without changing the family"),
                }, "operations"));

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

        private static JObject FamilyOperationSchema()
        {
            JObject Op(string action, params KeyValuePair<string, JObject>[] fields)
            {
                var schema = Object(fields, fields.Select(f => f.Key).ToArray());
                ((JObject)schema["properties"])["op"] = Enum("Family editor operation", action);
                ((JArray)schema["required"]).Add("op");
                return schema;
            }

            JObject Optional(JObject schema, string key, JObject field)
            {
                ((JObject)schema["properties"])[key] = field;
                return schema;
            }

            var loop = new JObject
            {
                ["oneOf"] = new JArray(
                    Object(new[] { P("diameterMm", Num("Circle diameter")), P("center", Point("Optional center (default origin); only x and y are used")) }, "diameterMm"),
                    Object(new[] { P("points", Points("Polygon vertices in XY order; closes automatically; use for rectangles and other closed polygons")) }, "points"))
            };
            var extrusion = Op("extrusion", P("loops", Array(loop, "Closed XY profiles; inner loops create holes")), P("startMm", Num("Bottom offset from family origin")), P("endMm", Num("Top offset from family origin")));
            Optional(extrusion, "solid", Bool("Solid instead of void (default true)"));
            Optional(extrusion, "alias", Str("Batch alias for a connector host"));
            Optional(extrusion, "bindings", Object(new[]
            {
                P("start", Str("Length parameter for start")), P("end", Str("Length parameter for end")),
                P("visible", Str("Yes/no parameter for visibility")), P("material", Str("Material parameter")),
            }));

            var connector = Op("duct_connector", P("host", new JObject { ["oneOf"] = new JArray(Int("Extrusion ID"), Str("Earlier extrusion alias")) }),
                P("system", Enum("Duct system", "supply", "return", "exhaust")));
            Optional(connector, "face", Enum("Planar extrusion face; defaults to top", "top", "bottom"));
            Optional(connector, "direction", Enum("Flow direction; defaults to bidirectional", "in", "out", "bidirectional"));
            Optional(connector, "presetFlow", Bool("Use preset flow (default false)"));
            Optional(connector, "radiusMm", Num("Fixed radius if no radius parameter is bound"));
            Optional(connector, "bindings", Object(new[]
            {
                P("radius", Str("Length parameter for radius")), P("flow", Str("Air flow parameter")),
                P("pressureDrop", Str("Pressure parameter; sets specific loss method")),
            }));
            return Array(new JObject
            {
                ["oneOf"] = new JArray(
                    Op("category", P("name", Str("BuiltInCategory, for example OST_DuctTerminal"))),
                    Op("remove_elements", P("ids", Ids("Family form, connector or nested family instance IDs"))),
                    Op("remove_types", P("names", Strs("Exact type names"))),
                    Op("parameter", P("name", Str("New family parameter name")),
                        P("kind", Enum("Parameter type", "length", "yesNo", "integer", "number", "text", "material", "airFlow", "pressure")),
                        P("instance", Bool("Instance parameter; false for type"))),
                    Op("formula", P("name", Str("Existing parameter name")), P("value", Str("Revit formula"))),
                    Optional(Op("type", P("name", Str("Exact name to create or update"))), "values", Obj("Parameter name → value. Lengths in mm, airflow in m³/h, pressure in Pa, material by exact name, yes/no as boolean.")),
                    Op("material", P("name", Str("New material name")), P("rgb", Array(Int("Component 0–255"), "Red, green, blue"))),
                    extrusion,
                    connector)
            }, "Ordered operations; all changes roll back if any operation fails");
        }
    }
}
