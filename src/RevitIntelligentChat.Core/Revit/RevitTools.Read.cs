using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using NetIntelligentChat.Core.Tools;
using static RevitIntelligentChat.Core.Revit.RevitSchema;

namespace RevitIntelligentChat.Core.Revit
{
    public sealed partial class RevitTools
    {
        private IEnumerable<ToolEntry> ReadEntries()
        {
            const string g = RevitToolGroups.Read;

            yield return GatewayRead(g, "get_model_info",
                "Information about the active Revit document: file name and path, Revit version, project units, active view, phases, project points, and counts of elements, views, sheets and families. Start exploring the model with this tool and get_active_context.",
                ToolArgs.Schema(new JObject()));

            yield return GatewayRead(g, "get_active_context",
                "What is currently open and selected for the user: active document and view (id, name, type, scale, level, template), selected elements (id, category, name), open documents, current workset, user. The words “selected”, “this view”, “this” refer to this answer.",
                ToolArgs.Schema(new JObject()));

            yield return GatewayRead(g, "list_documents",
                "Documents open in Revit: id, name, path, whether active, family or project, and whether there are unsaved changes.",
                ToolArgs.Schema(new JObject()));

            yield return GatewayRead(g, "compare_models",
                "Full-fidelity verification: compare the active document (target) with another open project document (source). otherDocument is a project document name or part of its path; if omitted and exactly one other open project document is open it is used. Linked documents opened for links and family documents are ignored and rejected as source. Optional sections filter [project, phases, levels, materials, families, categories, views, sheets, schedules, rooms, warnings, all] (default all); maxRows caps returned difference rows (default 2000, maximum 20000). Compares project information/units/points/sites, phase names/order, level elevations, materials (class/color/transparency/shininess/smoothness/description/URL/appearance asset/patterns), family types and system element types (walls/floors/roofs/stairs/pipes etc.) with instance counts, category instance counts, views and view templates (type/scale/detail/discipline/template/phase/phase filter), sheets (title block, placed views and schedules), schedules (fields/field names/key/template), room name/level/placement/area/perimeter and warning counts by text. Returns a dataset sN of differences (section, change, key, field, source, target) plus source/target info, per-section counts and errors; a section whose read failed is marked compared=false in sectionStats with its errors instead of being reported as matching. Use set_view/set_export for the full list. Read-only; open both documents first.",
                ToolArgs.Schema(new JObject
                {
                    ["otherDocument"] = Str("Name or part of path of the comparison (source) project document; default the only other open project document (linked and family documents are ignored)"),
                    ["sections"] = Strs("Sections to compare: project, phases, levels, materials, families, categories, views, sheets, schedules, rooms, warnings, all"),
                    ["maxRows"] = Int("Maximum difference rows returned in the dataset (default 2000, maximum 20000)"),
                }));

            yield return GatewayRead(g, "query_elements",
                "Find model elements by categories, family, type, level, view, workset, phase, parameter values and bounding box in mm. Returns a set sN (first 25 rows in the answer, the rest via set_view, set_transform, set_export). Do not iterate over elements one by one and do not print set rows into the conversation. Categories: BuiltInCategory (OST_Walls), English or localized name. Parameter filters (filters): an object {parameter: value} or an array {parameter, op, value}, where op: equals, not_equals, contains, not_contains, starts_with, ends_with, gt, gte, lt, lte, has_value, no_value; the parameter name is a name, BuiltInParameter or shared parameter GUID.",
                ToolArgs.Schema(new JObject
                {
                    ["categories"] = Strs("Categories: OST_Walls, Doors, “Walls”, etc."),
                    ["family"] = Str("Family name or part of it"),
                    ["type"] = Str("Type name or part of it"),
                    ["level"] = Str("Level name or id"),
                    ["view"] = Str("View name or id: only elements visible in this view"),
                    ["workset"] = Str("Workset name or id"),
                    ["phase"] = Str("Phase name or id"),
                    ["filters"] = Obj("Parameter filters: {parameter: value} or an array of conditions {parameter, op, value}"),
                    ["bboxMin"] = Point("Lower corner of the bounding box search area"),
                    ["bboxMax"] = Point("Upper corner of the bounding box search area"),
                    ["includeTypes"] = Bool("Include element types (ElementType); default false"),
                    ["fields"] = Strs("Table columns: id, uniqueId, category, family, type, typeId, level, name, workset, phase. Default id, category, family, type, name, level"),
                    ["sort"] = Str("Sort column (from fields)"),
                    ["descending"] = Bool("Sort descending"),
                    ["limit"] = Int("Maximum number of rows to collect in the set (default 5000, up to 20000)"),
                }));

            yield return GatewayRead(g, "get_element",
                "Detailed card of an element or several elements (up to 50): category, family, type, level, host, room, workset, phase, pinned, instance and type parameters (name, BuiltInParameter, shared parameter GUID, value, units, read-only), bounding box in mm, location, materials and relations. Specify id, uniqueId or an ids list.",
                ToolArgs.Schema(new JObject
                {
                    ["id"] = Int("ElementId of the element"),
                    ["uniqueId"] = Str("Unique element GUID (UniqueId)"),
                    ["ids"] = Ids("Multiple ElementIds (up to 50)"),
                    ["uniqueIds"] = Strs("Multiple UniqueIds (up to 50)"),
                    ["include"] = Strs("What to include: parameters, typeParameters, geometry, relations, materials. Default all"),
                }));

            yield return GatewayRead(g, "get_parameters",
                "Parameter definitions for a category or for an element/type: name, BuiltInParameter, shared parameter GUID, group, data type, scopes (instance/type), read-only. Helps find the exact parameter name for query_elements and set_parameters, independent of the Revit UI language.",
                ToolArgs.Schema(new JObject
                {
                    ["category"] = Str("Category: OST_Doors, Doors, “Doors”, etc."),
                    ["elementId"] = Int("ElementId of the element or type"),
                }));

            yield return GatewayRead(g, "list_categories",
                "Model categories: BuiltInCategory, localized name, instance and type counts. Returns a set sN. Useful for choosing categories in query_elements.",
                ToolArgs.Schema(new JObject
                {
                    ["includeEmpty"] = Bool("Show categories without elements (default false)"),
                }));

            yield return GatewayRead(g, "list_levels",
                "Project levels: id, name, elevation in mm, whether it is a building story, floor plan ids, number of instances on the level. Returns a set sN.",
                ToolArgs.Schema(new JObject()));

            yield return GatewayRead(g, "list_grids",
                "Project grids: id, name, endpoint coordinates in mm, length in mm, whether the grid is curved. Returns a set sN.",
                ToolArgs.Schema(new JObject()));

            yield return GatewayRead(g, "list_views",
                "Project views: id, name, view type, level, scale (1:N), view template, detail level, discipline, phase, whether active, sheet (if placed). Returns a set sN. Filter by type and name to avoid pulling all views.",
                ToolArgs.Schema(new JObject
                {
                    ["type"] = Str("View type or part of it: FloorPlan, CeilingPlan, Section, Elevation, ThreeD, DraftingView, Schedule, Legend, AreaPlan…"),
                    ["name"] = Str("Part of the view name"),
                    ["level"] = Str("Level name or id"),
                }));

            yield return GatewayRead(g, "list_view_templates",
                "Project view templates: id, name, view type, scale, detail level. Returns a set sN.",
                ToolArgs.Schema(new JObject()));

            yield return GatewayRead(g, "list_sheets",
                "Project sheets: id, number, name, title block, viewport and schedule counts, revisions; with includeContent=true — placed views and schedules with positions. Returns a set sN.",
                ToolArgs.Schema(new JObject
                {
                    ["includeContent"] = Bool("Show the contents of each sheet (views, schedules, their positions)"),
                    ["number"] = Str("Filter by sheet number (part)"),
                    ["name"] = Str("Filter by sheet name (part)"),
                }));

            yield return GatewayRead(g, "get_sheet_content",
                "What is placed on the sheet: viewports (id, viewId, view name and type, center and bounds in mm), schedules (id, scheduleId, name, position), title block, revisions.",
                ToolArgs.Schema(new JObject
                {
                    ["sheetId"] = Int("Sheet ElementId"),
                }, "sheetId"));

            yield return GatewayRead(g, "list_schedules",
                "Project schedules: id, name, type (Schedule, MaterialTakeoff, SheetList, ViewList, NoteBlock, KeynoteLegend…), category, number of fields, sheet (if placed). Returns a set sN.",
                ToolArgs.Schema(new JObject()));

            yield return GatewayRead(g, "get_schedule_data",
                "Displayed schedule values (headers and rows) into a set sN. Specify scheduleId from list_schedules or scheduleName. To export data, use set_export (CSV, XLSX, JSON) on this set.",
                ToolArgs.Schema(new JObject
                {
                    ["scheduleId"] = Int("Schedule ElementId"),
                    ["scheduleName"] = Str("Schedule name or part of it"),
                    ["offset"] = Int("Row to start from (default 0)"),
                    ["limit"] = Int("Number of rows to read (default 500, up to 5000)"),
                }));

            yield return GatewayRead(g, "get_schedule_definition",
                "Schedule structure: fields (name, header, fieldId, hidden, sort/group/totals), filters, sorting, grouping, itemize, grand totals, schedule category and type.",
                ToolArgs.Schema(new JObject
                {
                    ["scheduleId"] = Int("Schedule ElementId"),
                    ["scheduleName"] = Str("Schedule name or part of it"),
                }));

            yield return GatewayRead(g, "list_materials",
                "Project materials: id, name, class, RGB color, transparency, description. Returns a set sN.",
                ToolArgs.Schema(new JObject
                {
                    ["filter"] = Str("Part of the material name"),
                }));

            yield return GatewayRead(g, "list_rooms",
                "Rooms (kind=room), areas (area) or MEP spaces (space): id, number, name, level, area m², volume m³, perimeter mm, whether placed, whether boundaries are closed. Returns a set sN.",
                ToolArgs.Schema(new JObject
                {
                    ["kind"] = Enum("What to read", "room", "area", "space"),
                    ["level"] = Str("Level name or id"),
                    ["includeUnplaced"] = Bool("Show unplaced rooms/areas"),
                }));

            yield return GatewayRead(g, "get_room_boundaries",
                "Boundaries of a room, area or space: one or more loops, segment points in mm, boundary type and elementId, hatch? Specify roomId (from list_rooms).",
                ToolArgs.Schema(new JObject
                {
                    ["roomId"] = Int("ElementId of the room, area or space"),
                }, "roomId"));

            yield return GatewayRead(g, "list_warnings",
                "Revit model warnings: with grouped=true (default) — groups by text with a count; with includeElements=true — individual warnings with element ids and categories. Returns a set sN.",
                ToolArgs.Schema(new JObject
                {
                    ["filter"] = Str("Part of the warning text"),
                    ["includeElements"] = Bool("Show individual warnings with elements"),
                    ["grouped"] = Bool("Group by text (default true if includeElements=false)"),
                    ["limit"] = Int("Maximum number of rows (default 200)"),
                }));

            yield return GatewayRead(g, "list_worksets",
                "Worksets of a workshared model: id, name, owner, whether open, element count. With includeOwnership=true — owned and borrowed elements (first 100). For a non-workshared model reports that there are no worksets.",
                ToolArgs.Schema(new JObject
                {
                    ["includeOwnership"] = Bool("Show owned and borrowed elements"),
                }));

            yield return GatewayRead(g, "list_phases",
                "Project phases, phase filters and design options: id, name, description, related elements.",
                ToolArgs.Schema(new JObject()));

            yield return GatewayRead(g, "get_project_info",
                "Project parameters (Project Information), project units (length, area, volume, angles), project base point and survey point, sites.",
                ToolArgs.Schema(new JObject()));

            yield return GatewayRead(g, "list_keynotes",
                "Keynote table (keynotes): code, description, parent; assembly codes table, if any. Returns a set sN.",
                ToolArgs.Schema(new JObject()));

            yield return GatewayRead(g, "get_element_relations",
                "Element relations: host and hosted elements, joins and cuts, supports and supported elements, group and assembly, room, MEP system, dependent elements.",
                ToolArgs.Schema(new JObject
                {
                    ["elementId"] = Int("ElementId of the element"),
                }, "elementId"));

            yield return GatewayRead(g, "list_revisions",
                "Project revisions: id, description, date, author/issued by/issued to, sheet number, sheets. Returns a set sN.",
                ToolArgs.Schema(new JObject()));

            yield return GatewayRead(g, "capture_view",
                "Snapshot of a Revit view (active or specified viewId/viewName) in PNG or JPEG: returned as an image that an image-capable model can see. Use it when you need to look at a plan, section or 3D view. pixelSize is the image size in pixels along the long side (400–4000, default 1600).",
                ToolArgs.Schema(new JObject
                {
                    ["viewId"] = Int("View ElementId; default active view"),
                    ["viewName"] = Str("View name (or part of it) if viewId is not specified"),
                    ["pixelSize"] = Int("Image size in pixels (400–4000, default 1600)"),
                    ["format"] = Enum("Image format", "png", "jpg"),
                }));

            yield return GatewayRead(g, "select_elements",
                "Select elements in the Revit window (only the UI selection changes, the model is not modified): elementIds or clear=true to clear the selection. Returns selected and invalid ids. Useful for showing found elements to the user.",
                ToolArgs.Schema(new JObject
                {
                    ["elementIds"] = Ids("ElementId of elements to select"),
                    ["clear"] = Bool("Clear the current selection"),
                }));

            yield return GatewayRead(g, "get_material_layers",
                "Layers of multilayer walls, floors, ceilings and roofs: type id and name, layer number, function, material (id and name), thickness in mm, structural and variable layer. Accepts elementId or elementIds of types/instances. Returns a set sN; invalid ids go to extra.",
                ToolArgs.Schema(new JObject
                {
                    ["elementId"] = Int("ElementId of the type or instance"),
                    ["elementIds"] = Ids("ElementIds of types or instances"),
                }));
        }
    }
}
