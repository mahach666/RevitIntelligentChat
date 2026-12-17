using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using NetIntelligentChat.Core.Tools;
using static RevitIntelligentChat.Core.Revit.RevitSchema;

namespace RevitIntelligentChat.Core.Revit
{
    public sealed partial class RevitTools
    {
        private IEnumerable<ToolEntry> EditEntries()
        {
            const string g = RevitToolGroups.Edit;

            yield return GatewayRead(g, "list_paintable_faces",
                "Inspect direct solid faces of an element and return stable face references, area, planar normal and existing painted material. Geometry instances are omitted and reported. Use returned references with paint_faces; references can change when geometry changes.",
                ToolArgs.Schema(new JObject { ["elementId"] = Int("ElementId to inspect") }, "elementId"));

            yield return GatewayWrite(g, "paint_faces",
                "Paint or remove paint on explicit face references returned by list_paintable_faces. action=paint requires materialId or materialName; action=remove removes existing paint. This changes actual face materials, not view graphics. Use dryRun to inspect the plan.",
                ToolArgs.Schema(new JObject
                {
                    ["elementId"] = Int("Owner element id"),
                    ["faceReferences"] = Strs("Stable face references from list_paintable_faces"),
                    ["action"] = Enum("Operation", "paint", "remove"),
                    ["materialId"] = Int("Material id for paint"),
                    ["materialName"] = Str("Material name for paint"),
                    ["dryRun"] = Bool("Show the plan without changing the model"),
                }, "elementId", "faceReferences", "action"));

            yield return GatewayWrite(g, "set_parameters",
                "Write parameter values on elements (instances or types) in one transaction with a confirmation card. The parameter is searched by name, BuiltInParameter (e.g. ALL_MODEL_MARK) or shared parameter GUID; the parameter type is detected automatically (instance or type). The value is in Revit project display units (number or string), clear=true clears the value. After writing, values are read back; the answer contains applied items and errors. Accepts items or a set sN with columns elementId (id), parameter, value (and clear).",
                ToolArgs.Schema(new JObject
                {
                    ["items"] = Array(Object(new[]
                    {
                        P("elementId", Int("ElementId of the element or type")),
                        P("parameter", Str("Parameter name, BuiltInParameter or shared parameter GUID")),
                        P("value", new JObject { ["description"] = "New value (string, number, true/false); do not specify together with clear" }),
                        P("clear", Bool("Clear the parameter value")),
                    }, "elementId", "parameter"), "List of changes"),
                    ["set"] = Str("Id of a set sN with columns elementId, parameter, value (alternative to items)"),
                    ["parameter"] = Str("Common parameter for all rows of the set sN (if the set has no parameter column)"),
                    ["dryRun"] = Bool("Show the plan without changing the model"),
                }));

            yield return GatewayWrite(g, "modify_parameters",
                "Modify one parameter in bulk on elements found by filter (categories, family, type, level, parameter filters) or by elementIds list / set set. operation: set — assign value; prefix/suffix — add a string to the value; find_replace — replace substring find with replace; clear — clear. Shows the element count and before/after examples; dryRun — without changing. One transaction, confirmation card, read-back verification.",
                ToolArgs.Schema(new JObject
                {
                    ["elementIds"] = Ids("ElementId of elements (or use set)"),
                    ["categories"] = Strs("Categories to select"),
                    ["family"] = Str("Family to select"),
                    ["type"] = Str("Type to select"),
                    ["level"] = Str("Level to select"),
                    ["filters"] = Obj("Parameter filters, same as in query_elements"),
                    ["parameter"] = Str("Parameter name, BuiltInParameter or GUID"),
                    ["operation"] = Enum("Operation", "set", "prefix", "suffix", "find_replace", "clear"),
                    ["value"] = Str("Value for set, prefix or suffix"),
                    ["find"] = Str("Substring to replace for find_replace"),
                    ["replace"] = Str("Replacement for find_replace"),
                    ["dryRun"] = Bool("Show the plan without changing the model"),
                }, "parameter", "operation"));

            yield return GatewayWrite(g, "transform_elements",
                "Transform elements with one operation and one confirmation card. action: move (offset in mm); rotate (angle in degrees around axis axis x|y|z or line axisStart–axisEnd, center center); copy (copies with offset and/or on view targetViewId); mirror (plane planeOrigin + planeNormal; mirrorCopies=true — create mirrored copies); array (linear copies: count copies with step offset); pin/unpin. elementIds list or set set.",
                ToolArgs.Schema(new JObject
                {
                    ["elementIds"] = Ids("ElementId of elements (or use set)"),
                    ["action"] = Enum("Operation", "move", "rotate", "copy", "mirror", "array", "pin", "unpin"),
                    ["offset"] = Vector("Offset (move, copy) or step (array), mm"),
                    ["angle"] = Num("Rotation angle in degrees (rotate)"),
                    ["axis"] = Enum("Rotation axis (rotate)", "x", "y", "z"),
                    ["center"] = Point("Rotation center (rotate), mm; default bounding box center of the elements"),
                    ["axisStart"] = Point("Start of a custom rotation axis (rotate), mm"),
                    ["axisEnd"] = Point("End of a custom rotation axis (rotate), mm"),
                    ["targetViewId"] = Int("Target view for copy"),
                    ["planeOrigin"] = Point("Mirror plane point (mirror), mm"),
                    ["planeNormal"] = Vector("Mirror plane normal (mirror), mm"),
                    ["mirrorCopies"] = Bool("For mirror: create copies while keeping the original elements"),
                    ["count"] = Int("For array: number of copies (not counting the originals)"),
                    ["dryRun"] = Bool("Show the plan without changing the model"),
                }, "action"));

            yield return GatewayWrite(g, "delete_elements",
                "Delete elements from the model. Always confirmed with a card, even in “No confirmations” mode. Shows the element count, their categories and warnings about dependent elements. elementIds list or set set; dryRun — only show what will be deleted.",
                ToolArgs.Schema(new JObject
                {
                    ["elementIds"] = Ids("ElementId of elements (or use set)"),
                    ["dryRun"] = Bool("Show what will be deleted without changing the model"),
                }));

            yield return GatewayWrite(g, "change_element_type",
                "Change the type of elements to another type of the same class (typeId from list_families or typeName “Family: Type” / type name). Incompatible elements are skipped with a reason. elementIds list or set set.",
                ToolArgs.Schema(new JObject
                {
                    ["elementIds"] = Ids("ElementId of elements (or use set)"),
                    ["typeId"] = Int("ElementId of the target type"),
                    ["typeName"] = Str("Type name or “Family: Type”"),
                    ["dryRun"] = Bool("Show the plan without changing the model"),
                }));

            yield return GatewayWrite(g, "create_levels",
                "Create levels: name, elevation (mm from project zero), isBuildingStory, createPlanView (create a floor plan), createCeilingPlan. Returns ids of created levels and views.",
                ToolArgs.Schema(new JObject
                {
                    ["levels"] = Array(Object(new[]
                    {
                        P("name", Str("Level name")),
                        P("elevation", Num("Elevation in mm from project zero")),
                        P("isBuildingStory", Bool("Treat as a building story (default true)")),
                        P("createPlanView", Bool("Create a floor plan (default true)")),
                        P("createCeilingPlan", Bool("Create a ceiling plan (default false)")),
                    }, "name", "elevation"), "Levels to create"),
                    ["dryRun"] = Bool("Show the plan without changing the model"),
                }, "levels"));

            yield return GatewayWrite(g, "create_grids",
                "Create grids from segments on a plan: name, start and end in mm (z is the elevation), optional xExtentMin/xExtentMax/yExtentMin/yExtentMax for 3D extents. The name is not changed if a grid with that name already exists.",
                ToolArgs.Schema(new JObject
                {
                    ["grids"] = Array(Object(new[]
                    {
                        P("name", Str("Grid name")),
                        P("start", Point("Start of the grid, mm")),
                        P("end", Point("End of the grid, mm")),
                    }, "start", "end"), "Grids to create"),
                    ["dryRun"] = Bool("Show the plan without changing the model"),
                }, "grids"));

            yield return GatewayWrite(g, "create_walls",
                "Create walls from segments: start and end in mm, typeName (“Family: Type” or type name) or typeId (if omitted — the first available wall type), level (name or id; default level with elevation 0), height mm (default 3000), baseOffset mm, structural, flip.",
                ToolArgs.Schema(new JObject
                {
                    ["walls"] = Array(Object(new[]
                    {
                        P("start", Point("Start of the wall, mm")),
                        P("end", Point("End of the wall, mm")),
                        P("typeName", Str("Wall type name or “Family: Type”")),
                        P("typeId", Int("ElementId of the wall type")),
                        P("level", Str("Level name or id")),
                        P("height", Num("Wall height, mm (default 3000)")),
                        P("baseOffset", Num("Offset from the level, mm (default 0)")),
                        P("structural", Bool("Structural wall")),
                        P("flip", Bool("Flip the wall")),
                    }, "start", "end"), "Walls to create"),
                    ["dryRun"] = Bool("Show the plan without changing the model"),
                }, "walls"));

            yield return GatewayWrite(g, "create_floors",
                "Create floors from a closed loop points (mm) on level level (name or id): typeName or typeId of the floor type (default first available), offset mm (default 0), structural. The loop is closed automatically.",
                ToolArgs.Schema(new JObject
                {
                    ["floors"] = Array(Object(new[]
                    {
                        P("points", Points("Closed floor loop, mm")),
                        P("level", Str("Level name or id")),
                        P("typeName", Str("Floor type name or “Family: Type”")),
                        P("typeId", Int("ElementId of the floor type")),
                        P("offset", Num("Offset from the level, mm (default 0)")),
                        P("structural", Bool("Structural floor")),
                    }, "points", "level"), "Floors to create"),
                    ["dryRun"] = Bool("Show the plan without changing the model"),
                }, "floors"));

            yield return GatewayWrite(g, "create_ceilings",
                "Create ceilings from a closed loop points (mm) on level level (name or id): typeName or typeId of the ceiling type (default first available), offset mm (default 0). The loop is closed automatically.",
                ToolArgs.Schema(new JObject
                {
                    ["ceilings"] = Array(Object(new[]
                    {
                        P("points", Points("Closed ceiling loop, mm")),
                        P("level", Str("Level name or id")),
                        P("typeName", Str("Ceiling type name or “Family: Type”")),
                        P("typeId", Int("ElementId of the ceiling type")),
                        P("offset", Num("Offset from the level, mm (default 0)")),
                    }, "points", "level"), "Ceilings to create"),
                    ["dryRun"] = Bool("Show the plan without changing the model"),
                }, "ceilings"));

            yield return GatewayWrite(g, "create_rooms",
                "Create rooms on level level at point point (x, y in mm inside a closed wall loop on the plan; z is ignored). name and number can be set immediately. Returns the id and placement status.",
                ToolArgs.Schema(new JObject
                {
                    ["rooms"] = Array(Object(new[]
                    {
                        P("level", Str("Level name or id")),
                        P("point", Point("Point inside the future room, mm")),
                        P("name", Str("Room name (optional)")),
                        P("number", Str("Room number (optional)")),
                    }, "level", "point"), "Rooms to create"),
                    ["dryRun"] = Bool("Show the plan without changing the model"),
                }, "rooms"));

            yield return GatewayWrite(g, "create_family_instances",
                "Place family instances. mode=point — point point in mm (z is the absolute elevation or the level elevation + offset), rotation in degrees; mode=line — segment start–end in mm for line-based families. typeName (“Family: Type” or type name) or typeId from list_families, level (name or id). Returns ids of created instances.",
                ToolArgs.Schema(new JObject
                {
                    ["instances"] = Array(Object(new[]
                    {
                        P("typeName", Str("Type name or “Family: Type”")),
                        P("typeId", Int("ElementId of the type")),
                        P("level", Str("Level name or id")),
                        P("mode", Enum("Placement mode", "point", "line")),
                        P("point", Point("Placement point for point, mm")),
                        P("start", Point("Start for line, mm")),
                        P("end", Point("End for line, mm")),
                        P("rotation", Num("Rotation around the vertical axis in degrees (point)")),
                    }, "level"), "Instances to place"),
                    ["dryRun"] = Bool("Show the plan without changing the model"),
                }, "instances"));

            yield return GatewayWrite(g, "create_structural_members",
                "Create structural members: kind=column or foundation — at point point on level level; kind=beam or brace — along segment start–end on level level. typeName (“Family: Type” or type name) or typeId of the structural family.",
                ToolArgs.Schema(new JObject
                {
                    ["members"] = Array(Object(new[]
                    {
                        P("kind", Enum("Element kind", "column", "beam", "brace", "foundation")),
                        P("typeName", Str("Type name or “Family: Type”")),
                        P("typeId", Int("ElementId of the type")),
                        P("level", Str("Level name or id")),
                        P("point", Point("Point for column/foundation, mm")),
                        P("start", Point("Start for beam/brace, mm")),
                        P("end", Point("End for beam/brace, mm")),
                    }, "kind", "level"), "Structural members to create"),
                    ["dryRun"] = Bool("Show the plan without changing the model"),
                }, "members"));

            yield return GatewayWrite(g, "create_material",
                "Create a material (or copy an existing one with duplicateFrom): name, colorR/colorG/colorB (0–255), transparency (0–100), shininess (0–100), smoothness (0–100), description. Returns the id of the created material.",
                ToolArgs.Schema(new JObject
                {
                    ["materials"] = Array(Object(new[]
                    {
                        P("name", Str("Material name")),
                        P("duplicateFrom", Str("Name of an existing material to copy")),
                        P("colorR", Int("Red 0–255")),
                        P("colorG", Int("Green 0–255")),
                        P("colorB", Int("Blue 0–255")),
                        P("transparency", Int("Transparency 0–100")),
                        P("shininess", Int("Shininess 0–100")),
                        P("smoothness", Int("Smoothness 0–100")),
                        P("description", Str("Material description")),
                    }, "name"), "Materials to create"),
                    ["dryRun"] = Bool("Show the plan without changing the model"),
                }, "materials"));

            yield return GatewayWrite(g, "assign_material",
                "Assign a material to elements (by elementIds or set set): materialName or materialId. The material is assigned to the whole element; for multilayer constructions (walls, floors) use material parameters or create_material followed by verification.",
                ToolArgs.Schema(new JObject
                {
                    ["elementIds"] = Ids("ElementId of elements (or use set)"),
                    ["materialName"] = Str("Material name"),
                    ["materialId"] = Int("ElementId of the material"),
                    ["dryRun"] = Bool("Show the plan without changing the model"),
                }));

            yield return GatewayWrite(g, "set_element_phase",
                "Set the created (kind=created) or demolished (kind=demolished) phase for elements (elementIds or set set): phase — phase name or id, or “none” to clear the demolished phase.",
                ToolArgs.Schema(new JObject
                {
                    ["elementIds"] = Ids("ElementId of elements (or use set)"),
                    ["phase"] = Str("Phase name or id; for demolition “none” is allowed"),
                    ["kind"] = Enum("Which phase", "created", "demolished"),
                    ["dryRun"] = Bool("Show the plan without changing the model"),
                }, "phase"));

            yield return GatewayWrite(g, "manage_groups",
                "Manage model groups: action=create — create a group named name from elements elementIds; action=ungroup — ungroup group groupId (or groupName) and leave the elements separate.",
                ToolArgs.Schema(new JObject
                {
                    ["action"] = Enum("Operation", "create", "ungroup"),
                    ["name"] = Str("New group name (create)"),
                    ["elementIds"] = Ids("ElementId of group elements (create)"),
                    ["groupId"] = Int("ElementId of the group (ungroup)"),
                    ["groupName"] = Str("Group name (ungroup)"),
                    ["dryRun"] = Bool("Show the plan without changing the model"),
                }, "action"));

            yield return GatewayWrite(g, "manage_join",
                "Join or unjoin element geometry: action=join — join the first element with each subsequent one from elementIds (JoinGeometry); action=unjoin — unjoin. All elements must have solid geometry in the model.",
                ToolArgs.Schema(new JObject
                {
                    ["action"] = Enum("Operation", "join", "unjoin"),
                    ["elementIds"] = Ids("ElementId of elements: the first is joined with the rest (at least 2)"),
                    ["dryRun"] = Bool("Show the plan without changing the model"),
                }, "action", "elementIds"));
        }
    }
}
