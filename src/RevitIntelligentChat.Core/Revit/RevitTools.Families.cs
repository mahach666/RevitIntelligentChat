using System.Collections.Generic;
using System.IO;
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
                "Load a family from an .rfa file (path) into the project. The file must be in a folder allowed to the chat (the user can allow a folder outside the list with a card). If a family of the same name is already loaded, the family is updated; existing type parameter values are overwritten only when overwriteParameterValues=true (default false; the plan states it). Returns the family id and created/available types. The change is confirmed with a card.",
                ToolArgs.Schema(new JObject
                {
                    ["path"] = Str("Full path to the .rfa file"),
                    ["overwriteParameterValues"] = Bool("Overwrite existing type parameter values from the file when the family is already loaded (default false)"),
                    ["dryRun"] = Bool("Check the path and show the plan without loading"),
                }, "path"),
                async (args, ct) =>
                {
                    var copy = (JObject)args.DeepClone();
                    copy["path"] = await AuthorizeReadFileAsync((string)copy["path"], ct).ConfigureAwait(false);
                    return await WriteAsync("load_family", copy, ct, ToolArgs.Bool(args, "dryRun")).ConfigureAwait(false);
                });

            yield return ReadTool(g, "get_family_definition",
                "Read a Revit family file (.rfa) without modifying it and return a full family definition: category and placement type, parameters (types, groups, formulas, shared GUIDs, built-ins), family types and raw parameter values plus element-id value names, reference planes, curves (model, symbolic, detail), geometry forms (extrusions, blends, revolutions, sweeps, swept blends), connectors with associations, nested and profile family definitions, filled regions, texts and other extracted elements. The path must be in a folder allowed to the chat. The returned JSON can be passed to create_family (definition or written to a file for definitionPath) to recreate the family from scratch.",
                ToolArgs.Schema(new JObject
                {
                    ["path"] = Str("Full path to an .rfa file"),
                    ["includeGeometry"] = Bool("Include geometry and curve data (default true)"),
                    ["summaryOnly"] = Bool("Return only counts and metadata without geometry (default false)"),
                }, "path"),
                async (args, ct) =>
                {
                    var copy = (JObject)args.DeepClone();
                    var path = copy["path"] != null && copy["path"].Type == JTokenType.String ? (string)copy["path"] : null;
                    if (!string.IsNullOrWhiteSpace(path))
                        copy["path"] = await AuthorizeReadFileAsync(path, ct).ConfigureAwait(false);
                    return await ReadFromGateway("get_family_definition", copy, ct).ConfigureAwait(false);
                });

            yield return WriteTool(g, "create_family",
                "Create a new family (.rfa) from any Revit family template and optionally load it into the active project. Supports type/instance parameters (Text, Number, Integer, Length, Area, Volume, Angle, YesNo, plus raw spec/group type IDs) with default values and formulas, a type name, and solid geometry from boxes, cylinders and prism extrusions; set void=true on a cut. Also supports full definition-driven recreation from get_family_definition output/JSON file: parameters and formulas, family types and values (including element-id values resolved by name), reference planes, curves, extrusion/blend/revolution/sweep/swept-blend geometry, connectors (with associated parameters; hidden helper faces are used when a connector plane has no model face), nested family instances, profile families and texts. Legacy filled regions, annotation labels, dimension constraints and groups that the family document API cannot recreate are reported through warnings/problems. template is a .rft path or a name to search in the Revit family templates folder (for example \"Metric Furniture.rft\" or \"Furniture\"; default: inferred from the definition category, otherwise \"Metric Generic Model.rft\"). The family is saved to path (must be in a folder allowed to the chat); with overwrite=true it replaces an existing file (default false; the plan states when a file will be overwritten), loaded when load=true (default) and the result includes the family id and types. Use load_family for existing .rfa files.",
                ToolArgs.Schema(new JObject
                {
                    ["name"] = Str("Family name"),
                    ["path"] = Str("Full path to the new .rfa file"),
                    ["template"] = Str("Family template name or full path to a .rft file (default Metric Generic Model.rft)"),
                    ["definition"] = Obj("Full family definition object returned by get_family_definition"),
                    ["definitionPath"] = Str("Path to a JSON file with a family definition returned by get_family_definition"),
                    ["overwrite"] = Bool("Overwrite an existing file (default false)"),
                    ["typeName"] = Str("Family type name to set (default: family name or definition current type)"),
                    ["load"] = Bool("Load the family into the active project after saving (default true)"),
                    ["parameters"] = Array(Object(new[]
                    {
                        P("name", Str("Parameter name")),
                        P("type", Enum("Parameter type", "Text", "Number", "Integer", "Length", "Area", "Volume", "Angle", "YesNo")),
                        P("instance", Bool("True for an instance parameter, false for a type parameter (default false)")),
                        P("value", Str("Default value: Length in mm, Area in m², Volume in m³, Angle in degrees; numbers or text")),
                        P("formula", Str("Optional Revit formula")),
                    }, "name", "type"), "Family parameters"),
                    ["shapes"] = Array(Object(new[]
                    {
                        P("type", Enum("Shape type", "box", "cylinder", "prism")),
                        P("void", Bool("True to cut a void extrusion instead of a solid (default false)")),
                        P("min", Point("Box minimum corner in mm")),
                        P("max", Point("Box maximum corner in mm")),
                        P("center", Point("Cylinder base center in mm")),
                        P("radius", Num("Cylinder radius in mm")),
                        P("height", Num("Cylinder height in mm")),
                        P("points", Points("Prism profile points in XY, mm (z is ignored)")),
                        P("baseZ", Num("Prism base elevation in mm (default 0)")),
                    }, "type"), "Geometry shapes in family coordinates (mm)"),
                    ["dryRun"] = Bool("Show the plan without changing the model"),
                }, "name", "path"),
                async (args, ct) =>
                {
                    var copy = (JObject)args.DeepClone();
                    copy["path"] = await AuthorizeWriteFileAsync((string)copy["path"], ct).ConfigureAwait(false);
                    var template = copy["template"] != null && copy["template"].Type == JTokenType.String ? (string)copy["template"] : null;
                    var rooted = RevitTemplatePaths.IsRooted(template);
                    RevitTemplatePaths.ValidateTemplateArgument(template, rooted);
                    if (!string.IsNullOrWhiteSpace(template) && rooted)
                        copy["template"] = await AuthorizeReadFileAsync(template, ct).ConfigureAwait(false);
                    var definitionPath = copy["definitionPath"] != null && copy["definitionPath"].Type == JTokenType.String ? (string)copy["definitionPath"] : null;
                    if (!string.IsNullOrWhiteSpace(definitionPath))
                        copy["definitionPath"] = await AuthorizeReadFileAsync(definitionPath, ct).ConfigureAwait(false);
                    return await WriteAsync("create_family", copy, ct, ToolArgs.Bool(args, "dryRun")).ConfigureAwait(false);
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

            yield return GatewayWrite(g, "expose_family_parameters",
                "Make read-only connector-driven family parameters editable: opens matching loaded families with EditFamily, finds connector element parameters (Radius, Width, Height, Diameter, Angle) associated with family parameters, adds editable instance proxy parameters <proxyPrefix><name> (default proxyPrefix RIC_, so RIC_<name>), copies each family type's current default value into the proxy, sets the original parameter formula to the proxy (<proxyPrefix><name>) and reloads the modified families into the project. familyNames restricts exact family names (default all editable loaded families with connectors); parameterNames restricts original parameter names. Existing proxies are reused. Reloading overwrites existing project type parameter values from the edited family (the plan states this). Returns mapping family -> { originalName: proxyName } for use with set_parameters; problems list ineligible families/parameters.",
                ToolArgs.Schema(new JObject
                {
                    ["familyNames"] = Strs("Optional exact family names to process"),
                    ["parameterNames"] = Strs("Optional original family parameter names to expose"),
                    ["proxyPrefix"] = Str("Prefix for created proxy instance parameters (default RIC_)"),
                    ["dryRun"] = Bool("Show the plan without changing the model"),
                }));

            yield return GatewayRead(g, "audit_families",
                "Family and type audit: unused families and types, in-place families, families with many types, duplicate type names. Returns a set sN with issues and recommendations.",
                ToolArgs.Schema(new JObject
                {
                    ["category"] = Str("Limit to a category"),
                    ["includeUnused"] = Bool("Find unused families and types (default true)"),
                    ["includeInPlace"] = Bool("Find in-place families (default true)"),
                }));

            yield return WriteTool(g, "export_families",
                "Export loaded project families to .rfa files in folder (the folder must be allowed by the file policy): optional categories filter (OST_PipeFitting, OST_TitleBlocks, ...), optional familyNames filter, overwrite (default true). Uses EditFamily and SaveAs. Returns saved files and problems. Always confirmed with a card.",
                ToolArgs.Schema(new JObject
                {
                    ["folder"] = Str("Target folder for .rfa files"),
                    ["categories"] = Strs("Optional category filter, e.g. OST_PipeFitting"),
                    ["familyNames"] = Strs("Optional exact family names to export"),
                    ["document"] = Str("Optional open document title or path (or substring); default active document"),
                    ["overwrite"] = Bool("Overwrite existing .rfa files (default true)"),
                    ["dryRun"] = Bool("Show the plan without changing files"),
                }, "folder"),
                async (args, ct) =>
                {
                    var copy = (JObject)args.DeepClone();
                    copy["folder"] = await AuthorizeWriteFolderAsync((string)copy["folder"], ct).ConfigureAwait(false);
                    return await WriteAsync("export_families", copy, ct, ToolArgs.Bool(args, "dryRun")).ConfigureAwait(false);
                });
        }
    }
}
