using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using NetIntelligentChat.Core.Tools;
using static RevitIntelligentChat.Core.Revit.RevitSchema;

namespace RevitIntelligentChat.Core.Revit
{
    public sealed partial class RevitTools
    {
        private IEnumerable<ToolEntry> DocumentationEntries()
        {
            const string g = RevitToolGroups.Documentation;

            yield return GatewayWrite(g, "create_view",
                "Create views in one call: kind=FloorPlan or CeilingPlan (requires level); kind=ThreeD (isometric); kind=Section (bboxMin and bboxMax in mm — the volume captured by the section, and direction — where the view looks: north/south/east/west, default south); kind=Elevation (point — the elevation marker point on the plan in mm and direction — cardinal direction); kind=DraftingView. Optional name, scale (1:N), detailLevel, templateName/templateId. Returns ids of created views.",
                ToolArgs.Schema(new JObject
                {
                    ["views"] = Array(Object(new[]
                    {
                        P("kind", Enum("View type", "FloorPlan", "CeilingPlan", "Section", "Elevation", "ThreeD", "DraftingView")),
                        P("name", Str("View name")),
                        P("level", Str("Level name or id (FloorPlan, CeilingPlan)")),
                        P("bboxMin", Point("Minimum point of the section region, mm (Section)")),
                        P("bboxMax", Point("Maximum point of the section region, mm (Section)")),
                        P("point", Point("Elevation marker point on the plan, mm")),
                        P("direction", Enum("View direction or cardinal direction", "north", "south", "east", "west")),
                        P("scale", Int("Scale 1:N, e.g. 100")),
                        P("detailLevel", Enum("Detail level", "Coarse", "Medium", "Fine")),
                        P("templateName", Str("View template name")),
                        P("templateId", Int("ElementId of the view template")),
                    }, "kind"), "Views to create"),
                    ["dryRun"] = Bool("Show the plan without changing the model"),
                }, "views"));

            yield return GatewayWrite(g, "duplicate_view",
                "Duplicate views (viewIds): option=duplicate (without detailing), dependent (dependent view), withDetailing (with detailing, default). For a single view you can specify name; for several — prefix and/or suffix for the name. Returns ids of the new views.",
                ToolArgs.Schema(new JObject
                {
                    ["viewIds"] = Ids("ElementId of views to duplicate"),
                    ["option"] = Enum("Duplication method", "duplicate", "dependent", "withDetailing"),
                    ["name"] = Str("New view name (for a single view)"),
                    ["prefix"] = Str("Prefix for new view names"),
                    ["suffix"] = Str("Suffix for new view names"),
                    ["dryRun"] = Bool("Show the plan without changing the model"),
                }, "viewIds"));

            yield return GatewayWrite(g, "apply_view_template",
                "Apply a view template (templateId or templateName) to views viewIds; action=remove removes the template from views (templateId not needed).",
                ToolArgs.Schema(new JObject
                {
                    ["viewIds"] = Ids("View ElementId"),
                    ["action"] = Enum("Operation", "apply", "remove"),
                    ["templateId"] = Int("ElementId of the view template"),
                    ["templateName"] = Str("View template name"),
                    ["dryRun"] = Bool("Show the plan without changing the model"),
                }, "viewIds"));

            yield return GatewayWrite(g, "create_view_template",
                "Create view template templateName from existing view sourceViewId (view settings are copied). Returns the template id.",
                ToolArgs.Schema(new JObject
                {
                    ["sourceViewId"] = Int("ElementId of the sample view"),
                    ["templateName"] = Str("New template name"),
                    ["dryRun"] = Bool("Show the plan without changing the model"),
                }, "sourceViewId", "templateName"));

            yield return GatewayWrite(g, "set_view_properties",
                "Change view properties (viewId; default active view): name, scale (1:N), detailLevel, discipline, phase (phase name or id), cropActive, cropVisible, cropBoxMin/cropBoxMax (view crop box corners in model coordinates, mm), viewRangeTopOffset/viewRangeCutOffset/viewRangeBottomOffset/viewRangeDepthOffset (for floor plan views, offsets from the view level, mm), annotationCropActive, annotationCropVisible, sectionBoxMin/sectionBoxMax (for a 3D view, mm). Only the specified properties are changed.",
                ToolArgs.Schema(new JObject
                {
                    ["viewId"] = Int("View ElementId; default active"),
                    ["name"] = Str("New view name"),
                    ["scale"] = Int("Scale 1:N"),
                    ["detailLevel"] = Enum("Detail level", "Coarse", "Medium", "Fine"),
                    ["discipline"] = Enum("Discipline", "Architectural", "Structural", "Mechanical", "Electrical", "Plumbing", "Coordination"),
                    ["phase"] = Str("Phase name or id"),
                    ["cropActive"] = Bool("Crop region enabled"),
                    ["cropVisible"] = Bool("Show crop region"),
                    ["cropBoxMin"] = Point("View crop box minimum corner in model coordinates, mm"),
                    ["cropBoxMax"] = Point("View crop box maximum corner in model coordinates, mm"),
                    ["viewRangeTopOffset"] = Num("Floor plan top clip plane offset from the view level, mm"),
                    ["viewRangeCutOffset"] = Num("Floor plan cut plane offset from the view level, mm"),
                    ["viewRangeBottomOffset"] = Num("Floor plan bottom clip plane offset from the view level, mm"),
                    ["viewRangeDepthOffset"] = Num("Floor plan view depth offset from the view level, mm"),
                    ["annotationCropActive"] = Bool("Annotation crop enabled"),
                    ["annotationCropVisible"] = Bool("Show annotation crop"),
                    ["sectionBoxMin"] = Point("Minimum of the 3D view section box, mm"),
                    ["sectionBoxMax"] = Point("Maximum of the 3D view section box, mm"),
                    ["dryRun"] = Bool("Show the plan without changing the model"),
                }));

            yield return GatewayWrite(g, "manage_view_visibility",
                "Permanently hide or show on the view (viewId; default active): categories (hideCategories/showCategories), elements (hideElements/showElements), worksets (hideWorksets/showWorksets), view filters (addFilters/removeFilters — filter names). The specified lists are applied in one transaction.",
                ToolArgs.Schema(new JObject
                {
                    ["viewId"] = Int("View ElementId; default active"),
                    ["hideCategories"] = Strs("Categories: OST_..., English or localized names"),
                    ["showCategories"] = Strs("Categories"),
                    ["hideElements"] = Ids("ElementId of elements"),
                    ["showElements"] = Ids("ElementId of elements"),
                    ["hideWorksets"] = Strs("Workset names"),
                    ["showWorksets"] = Strs("Workset names"),
                    ["addFilters"] = Strs("View filter names"),
                    ["removeFilters"] = Strs("View filter names"),
                    ["dryRun"] = Bool("Show the plan without changing the model"),
                }));

            yield return ReadTool(g, "list_view_filters",
                "View filters: all project filters (if viewId is not specified) or those applied to view viewId: id, name, categories, whether applied to the view, overrides (color, transparency, visibility). Returns a set sN.",
                ToolArgs.Schema(new JObject
                {
                    ["viewId"] = Int("View ElementId; without it — all project filters"),
                }),
                (args, ct) => ReadFromGateway("list_view_filters", args, ct));

            yield return ReadTool(g, "inspect_view_graphics",
                "View graphics (active or viewId/viewName): template, whether overrides are allowed; category overrides (categories), element overrides (elementIds) and view filter overrides (order, type, categories/elements, visibility, enabled state, colors and hatches). If filterId and elementIds are given, checks which elements pass the filter (filterTest).",
                ToolArgs.Schema(new JObject
                {
                    ["viewId"] = Int("View ElementId; default active"),
                    ["viewName"] = Str("View name or part of it"),
                    ["categories"] = Strs("Categories to check category overrides"),
                    ["elementIds"] = Ids("ElementId of elements to check overrides and filter"),
                    ["filterId"] = Int("ElementId of the filter to test elementIds against"),
                }),
                (args, ct) => ReadFromGateway("inspect_view_graphics", args, ct));

            yield return GatewayWrite(g, "manage_view_filters",
                "View filters: action=create — create filter name for categories with rules [{parameter, op, value}] and, if viewId is given, apply it to the view; action=apply — apply filter filterId/filterName to view viewId; action=remove — remove the filter from the view; action=delete — delete the filter from the project. Optional override: {color:#RRGGBB, transparency:0-100, visible:true/false, halftone:true/false} — filter graphic overrides on the view (for create/apply).",
                ToolArgs.Schema(new JObject
                {
                    ["action"] = Enum("Operation", "create", "apply", "remove", "delete"),
                    ["name"] = Str("Filter name (create)"),
                    ["categories"] = Strs("Filter categories"),
                    ["rules"] = Array(Object(new[]
                    {
                        P("parameter", Str("Parameter name, BuiltInParameter or GUID")),
                        P("op", Enum("Condition", "equals", "not_equals", "contains", "not_contains", "starts_with", "ends_with", "gt", "gte", "lt", "lte", "has_value", "no_value")),
                        P("value", Str("Value")),
                    }, "parameter", "op"), "Filter rules"),
                    ["filterId"] = Int("ElementId of the filter (apply, remove, delete)"),
                    ["filterName"] = Str("Filter name (apply, remove, delete)"),
                    ["viewId"] = Int("View ElementId"),
                    ["override"] = Obj("Graphic overrides: {color, transparency, visible, halftone}"),
                    ["dryRun"] = Bool("Show the plan without changing the model"),
                }, "action"));

            yield return GatewayWrite(g, "override_graphics",
                "Override graphics of elements or categories on the view (viewId; default active): color (“#RRGGBB”), transparency (0–100), halftone (true/false). Specify elementIds (or set) and/or categories.",
                ToolArgs.Schema(new JObject
                {
                    ["viewId"] = Int("View ElementId; default active"),
                    ["elementIds"] = Ids("ElementId of elements (or use set)"),
                    ["categories"] = Strs("Categories"),
                    ["color"] = Str("Color as #RRGGBB"),
                    ["transparency"] = Int("Transparency 0–100"),
                    ["halftone"] = Bool("Halftone (faded)"),
                    ["dryRun"] = Bool("Show the plan without changing the model"),
                }));

            yield return GatewayWrite(g, "copy_view_filters",
                "Copy filters of the source view (sourceViewId/sourceViewName) to other views targetViewIds with their graphic overrides, visibility and enabled state. filterIds — which filters to copy (default all applied to the source).",
                ToolArgs.Schema(new JObject
                {
                    ["sourceViewId"] = Int("ElementId of the source view"),
                    ["sourceViewName"] = Str("Source view name"),
                    ["targetViewIds"] = Ids("ElementId of target views"),
                    ["filterIds"] = Ids("ElementId of filters; empty — all filters of the source"),
                    ["dryRun"] = Bool("Show the plan without changing the model"),
                }, "targetViewIds"));

            yield return GatewayWrite(g, "isolate_elements",
                "Temporarily isolate elements in the view (Temporary Hide/Isolate, state is not saved to the model): elementIds or clear=true to reset isolation. viewId — view (default active).",
                ToolArgs.Schema(new JObject
                {
                    ["viewId"] = Int("View ElementId; default active"),
                    ["viewName"] = Str("View name"),
                    ["elementIds"] = Ids("ElementId of elements (or set)"),
                    ["clear"] = Bool("Reset temporary isolation/hiding in the view"),
                    ["dryRun"] = Bool("Show the plan without changing the model"),
                }));

            yield return GatewayWrite(g, "color_by_parameter",
                "Color elements of categories on the view (viewId; default active) by values of parameter parameter: each value gets its own color from palette (list of #RRGGBB) or an automatic palette. Returns value → color mapping. Elements without a value are not changed.",
                ToolArgs.Schema(new JObject
                {
                    ["viewId"] = Int("View ElementId; default active"),
                    ["categories"] = Strs("Categories"),
                    ["parameter"] = Str("Parameter name, BuiltInParameter or GUID"),
                    ["palette"] = Strs("Colors #RRGGBB in order"),
                    ["dryRun"] = Bool("Show the plan without changing the model"),
                }, "categories", "parameter"));

            yield return GatewayWrite(g, "tag_elements",
                "Tag elements in the view (viewId; default active). You can specify elementIds (or set) or categories — then all matching elements in the view are tagged. onlyUntagged=true (default) skips already tagged elements. tagTypeName/tagTypeId — tag type; if omitted, the first matching tag type of the category is used. Returns the number of tags and skipped elements.",
                ToolArgs.Schema(new JObject
                {
                    ["viewId"] = Int("View ElementId; default active"),
                    ["elementIds"] = Ids("ElementId of elements (or use set)"),
                    ["categories"] = Strs("Categories to tag all view elements"),
                    ["tagTypeName"] = Str("Tag type name"),
                    ["tagTypeId"] = Int("ElementId of the tag type"),
                    ["onlyUntagged"] = Bool("Do not tag already tagged elements (default true)"),
                    ["dryRun"] = Bool("Show the plan without changing the model"),
                }));

            yield return GatewayWrite(g, "create_text_notes",
                "Create text notes: viewId (optional), text, point (mm in view coordinates), textTypeName (optional). Returns the note ids. For notes on a sheet specify the sheet viewId and the point in its coordinates.",
                ToolArgs.Schema(new JObject
                {
                    ["notes"] = Array(Object(new[]
                    {
                        P("viewId", Int("View ElementId; default active")),
                        P("text", Str("Note text")),
                        P("point", Point("Insertion point, mm")),
                        P("textTypeName", Str("Text type name")),
                    }, "text", "point"), "Notes"),
                    ["dryRun"] = Bool("Show the plan without changing the model"),
                }, "notes"));

            yield return GatewayWrite(g, "create_detail_lines",
                "Create detail lines in the view: points — 2 or more points in mm (segment or polyline), lineStyleName — line style name (optional), closed=true closes the polyline. Returns ids of created lines.",
                ToolArgs.Schema(new JObject
                {
                    ["lines"] = Array(Object(new[]
                    {
                        P("viewId", Int("View ElementId; default active")),
                        P("points", Points("Polyline points in mm (2+)")),
                        P("lineStyleName", Str("Line style name")),
                        P("closed", Bool("Close the contour")),
                    }, "points"), "Lines"),
                    ["dryRun"] = Bool("Show the plan without changing the model"),
                }, "lines"));

            yield return GatewayWrite(g, "create_filled_regions",
                "Create filled regions in the view: points — a closed loop in mm, filledRegionTypeName — filled region type name (default first available), masking=true — masking region. Returns region ids.",
                ToolArgs.Schema(new JObject
                {
                    ["regions"] = Array(Object(new[]
                    {
                        P("viewId", Int("View ElementId; default active")),
                        P("points", Points("Closed loop in mm")),
                        P("filledRegionTypeName", Str("Filled region type name")),
                        P("masking", Bool("Masking region")),
                    }, "points"), "Regions"),
                    ["dryRun"] = Bool("Show the plan without changing the model"),
                }, "regions"));

            yield return GatewayWrite(g, "create_dimensions",
                "Create linear dimensions between elements in the view (viewId; default active): elementIds - 2 or more elements, linePoint - point the dimension line passes through (mm; default offset from the midpoint), dimensionTypeName - dimension type (optional), axis - optional dimension direction in the view plane (x or y) to keep dimensions orthogonal for elements whose centers are not aligned (for example parallel walls of different lengths). For multiple dimensions pass the dimensions array. Returns dimension ids and warnings.",
                ToolArgs.Schema(new JObject
                {
                    ["dimensions"] = Array(Object(new[]
                    {
                        P("viewId", Int("View ElementId; default active")),
                        P("elementIds", Ids("ElementId of elements to dimension (2+)")),
                        P("linePoint", Point("Point on the dimension line, mm")),
                        P("dimensionTypeName", Str("Dimension type name")),
                        P("axis", Enum("Optional dimension direction in the view plane", "x", "y")),
                    }, "elementIds"), "Dimensions"),
                    ["dryRun"] = Bool("Show the plan without changing the model"),
                }, "dimensions"));

            yield return GatewayWrite(g, "create_room_elevations",
                "Create room elevation views (interior elevations): for each room an elevation marker on the floor plan and North/West/South/East views (includeNorth/includeWest/includeSouth/includeEast, default all). roomIds — specific rooms (otherwise all placed rooms of level level or of the active/specified view viewId plan with scale scale, default 50). Returns ids and names of created views.",
                ToolArgs.Schema(new JObject
                {
                    ["roomIds"] = Ids("ElementId of rooms (from list_rooms)"),
                    ["level"] = Str("Level name or id to select rooms"),
                    ["viewId"] = Int("ElementId of the floor plan (ViewPlan) where the marker is placed"),
                    ["viewName"] = Str("Floor plan name"),
                    ["scale"] = Int("View scale 1:N (default 50)"),
                    ["includeNorth"] = Bool("Create the North view"),
                    ["includeWest"] = Bool("Create the West view"),
                    ["includeSouth"] = Bool("Create the South view"),
                    ["includeEast"] = Bool("Create the East view"),
                    ["dryRun"] = Bool("Show the plan without changing the model"),
                }));

            yield return GatewayWrite(g, "manage_revisions",
                "Revisions and sheets: action=create — create a revision (description, issuedBy, issuedTo, date “YYYY-MM-DD”); action=add_to_sheets — add revision revisionId to sheets sheetIds; action=remove_from_sheets — remove the revision from sheets (revisionId, sheetIds). Returns the revision id and the outcome.",
                ToolArgs.Schema(new JObject
                {
                    ["action"] = Enum("Operation", "create", "add_to_sheets", "remove_from_sheets"),
                    ["description"] = Str("Revision description"),
                    ["issuedBy"] = Str("Issued by"),
                    ["issuedTo"] = Str("Issued to"),
                    ["date"] = Str("Revision date, YYYY-MM-DD"),
                    ["revisionId"] = Int("Revision ElementId"),
                    ["sheetIds"] = Ids("Sheet ElementIds"),
                    ["dryRun"] = Bool("Show the plan without changing the model"),
                }, "action"));

            yield return GatewayWrite(g, "create_sheets",
                "Create sheets: number (unique number), name, titleBlockName or titleBlockTypeId — title block type (if omitted — the first available). Returns sheet ids.",
                ToolArgs.Schema(new JObject
                {
                    ["sheets"] = Array(Object(new[]
                    {
                        P("number", Str("Sheet number")),
                        P("name", Str("Sheet name")),
                        P("titleBlockName", Str("Title block type name or “Family: Type”")),
                        P("titleBlockTypeId", Int("ElementId of the title block type")),
                    }, "number", "name"), "Sheets to create"),
                    ["dryRun"] = Bool("Show the plan without changing the model"),
                }, "sheets"));

            yield return GatewayWrite(g, "update_sheets",
                "Change sheet number and/or name: sheets — an array of {sheetId, number?, name?}.",
                ToolArgs.Schema(new JObject
                {
                    ["sheets"] = Array(Object(new[]
                    {
                        P("sheetId", Int("Sheet ElementId")),
                        P("number", Str("New number")),
                        P("name", Str("New name")),
                    }, "sheetId"), "Sheets to update"),
                    ["dryRun"] = Bool("Show the plan without changing the model"),
                }, "sheets"));

            yield return GatewayWrite(g, "duplicate_sheets",
                "Duplicate sheets sheetIds: copies copies of each sheet, duplicateViews — duplicate placed views together with detailing (otherwise views are placed on the new sheet again), numberPrefix/numberSuffix — added to the sheet number (default “-1”, “-2” for multiple copies), viewNameSuffix — suffix for new view names. Returns ids of new sheets and their views.",
                ToolArgs.Schema(new JObject
                {
                    ["sheetIds"] = Ids("Sheet ElementIds"),
                    ["copies"] = Int("Number of copies of each sheet (default 1)"),
                    ["duplicateViews"] = Bool("Duplicate placed views (default true)"),
                    ["numberPrefix"] = Str("Prefix for new sheet numbers"),
                    ["numberSuffix"] = Str("Suffix for new sheet numbers"),
                    ["viewNameSuffix"] = Str("Suffix for new view names"),
                    ["dryRun"] = Bool("Show the plan without changing the model"),
                }, "sheetIds"));

            yield return GatewayWrite(g, "place_views_on_sheet",
                "Place views on sheets: placements — an array of {sheetId, viewId, point?}. point — viewport center in mm from the bottom-left corner of the sheet; if omitted, the tool finds a free spot in a grid on the sheet itself. Returns viewport ids.",
                ToolArgs.Schema(new JObject
                {
                    ["placements"] = Array(Object(new[]
                    {
                        P("sheetId", Int("Sheet ElementId")),
                        P("viewId", Int("View ElementId")),
                        P("point", Point("Viewport center on the sheet, mm from the bottom-left corner (z not needed)")),
                    }, "sheetId", "viewId"), "View placements"),
                    ["dryRun"] = Bool("Show the plan without changing the model"),
                }, "placements"));

            yield return GatewayWrite(g, "place_schedules_on_sheet",
                "Place schedules on sheets: placements - an array of {sheetId, scheduleId or scheduleName, point?}. point - the top-left corner of the schedule on the sheet in mm from the bottom-left corner; if omitted, the schedule is placed automatically. Returns schedule instance ids.",
                ToolArgs.Schema(new JObject
                {
                    ["placements"] = Array(Object(new[]
                    {
                        P("sheetId", Int("Sheet ElementId")),
                        P("scheduleId", Int("Schedule ElementId")),
                        P("scheduleName", Str("Schedule name (instead of scheduleId)")),
                        P("point", Point("Top-left corner on the sheet, mm from the bottom-left corner")),
                    }, "sheetId"), "Schedule placements"),
                    ["dryRun"] = Bool("Show the plan without changing the model"),
                }, "placements"));

            yield return GatewayWrite(g, "align_viewports",
                "Align viewports on sheet sheetId relative to source viewport sourceViewportId: align=left|right|top|bottom|centerHorizontal|centerVertical|center — align targetViewportIds by the corresponding coordinate or center of the source.",
                ToolArgs.Schema(new JObject
                {
                    ["sheetId"] = Int("Sheet ElementId"),
                    ["sourceViewportId"] = Int("ElementId of the source viewport"),
                    ["targetViewportIds"] = Ids("ElementId of viewports to align"),
                    ["align"] = Enum("How to align", "left", "right", "top", "bottom", "centerHorizontal", "centerVertical", "center"),
                    ["dryRun"] = Bool("Show the plan without changing the model"),
                }, "sheetId", "sourceViewportId", "targetViewportIds", "align"));

            yield return ReadTool(g, "list_schedulable_fields",
                "Fields available for a schedule of category category (for create_schedule): field name, field type, units. Returns a set sN. First call this tool, then create_schedule with the required field names.",
                ToolArgs.Schema(new JObject
                {
                    ["category"] = Str("Category: OST_Doors, Doors, “Doors”, etc."),
                }, "category"),
                (args, ct) => ReadFromGateway("list_schedulable_fields", args, ct));

            yield return GatewayWrite(g, "create_schedule",
                "Create a schedule: name, category, scheduleType=regular|materialTakeoff, fields — field names from list_schedulable_fields, filters — [{field, op, value}], sort — [{field, descending, group, header, footer}]. Returns the schedule id.",
                ToolArgs.Schema(new JObject
                {
                    ["name"] = Str("Schedule name"),
                    ["category"] = Str("Category: OST_Doors, Doors, “Doors”, etc."),
                    ["scheduleType"] = Enum("Schedule type", "regular", "materialTakeoff"),
                    ["fields"] = Strs("Field names from list_schedulable_fields"),
                    ["filters"] = Array(Object(new[]
                    {
                        P("field", Str("Field name")),
                        P("op", Enum("Condition", "equals", "not_equals", "contains", "not_contains", "gt", "gte", "lt", "lte", "has_value", "no_value")),
                        P("value", Str("Value")),
                    }, "field", "op"), "Schedule filters"),
                    ["sort"] = Array(Object(new[]
                    {
                        P("field", Str("Field name")),
                        P("descending", Bool("Descending")),
                        P("group", Bool("Group by field")),
                        P("header", Str("Group header")),
                        P("footer", Str("Group footer")),
                    }, "field"), "Sorting and grouping"),
                    ["dryRun"] = Bool("Show the plan without changing the model"),
                }, "name", "category"));

            yield return GatewayWrite(g, "modify_schedule",
                "Modify a schedule (scheduleId or scheduleName): add fields addFields, filters addFilters [{field, op, value}], sorting/grouping addSort [{field, descending, group, header, footer}], clear filters clearFilters=true and/or sorting clearSort=true. Formatting: columnWidths - column widths from left to right in mm; showGridLines - show schedule grid lines; bodyTextStyle/headerTextStyle/titleTextStyle - names of text types (TextNoteType) used for schedule body, headers and title.",
                ToolArgs.Schema(new JObject
                {
                    ["scheduleId"] = Int("Schedule ElementId"),
                    ["scheduleName"] = Str("Schedule name or part of it"),
                    ["addFields"] = Strs("Names of fields to add"),
                    ["addFilters"] = Array(Object(new[]
                    {
                        P("field", Str("Field name")),
                        P("op", Enum("Condition", "equals", "not_equals", "contains", "not_contains", "gt", "gte", "lt", "lte", "has_value", "no_value")),
                        P("value", Str("Value")),
                    }, "field", "op"), "Filters to add"),
                    ["addSort"] = Array(Object(new[]
                    {
                        P("field", Str("Field name")),
                        P("descending", Bool("Descending")),
                        P("group", Bool("Group")),
                        P("header", Str("Group header")),
                        P("footer", Str("Group footer")),
                    }, "field"), "Sorting to add"),
                    ["clearFilters"] = Bool("Clear all filters"),
                    ["clearSort"] = Bool("Clear sorting and grouping"),
                    ["columnWidths"] = Array(Num("Column width, mm"), "Optional column widths from left to right, mm"),
                    ["showGridLines"] = Bool("Show schedule grid lines"),
                    ["bodyTextStyle"] = Str("Text type name for schedule body text (for example 2.5 mm Arial)"),
                    ["headerTextStyle"] = Str("Text type name for schedule column headers"),
                    ["titleTextStyle"] = Str("Text type name for the schedule title"),
                    ["itemize"] = Bool("Itemize every instance (false groups identical rows and makes Count meaningful)"),
                    ["dryRun"] = Bool("Show the plan without changing the model"),
                }));

            yield return GatewayWrite(g, "duplicate_schedule",
                "Duplicate a schedule (scheduleId or scheduleName) under new name newName. Returns the new schedule id.",
                ToolArgs.Schema(new JObject
                {
                    ["scheduleId"] = Int("Schedule ElementId"),
                    ["scheduleName"] = Str("Schedule name or part of it"),
                    ["newName"] = Str("New schedule name"),
                    ["dryRun"] = Bool("Show the plan without changing the model"),
                }, "newName"));

            yield return GatewayWrite(g, "delete_schedule",
                "Delete a schedule (scheduleId or scheduleName). Always confirmed with a card; dryRun shows what will be deleted.",
                ToolArgs.Schema(new JObject
                {
                    ["scheduleId"] = Int("Schedule ElementId"),
                    ["scheduleName"] = Str("Schedule name or part of it"),
                    ["dryRun"] = Bool("Show what will be deleted without changing the model"),
                }));
        }
    }
}
