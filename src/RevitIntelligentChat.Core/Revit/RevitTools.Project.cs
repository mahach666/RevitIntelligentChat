using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using NetIntelligentChat.Core.Tools;
using static RevitIntelligentChat.Core.Revit.RevitSchema;

namespace RevitIntelligentChat.Core.Revit
{
    public sealed partial class RevitTools
    {
        private IEnumerable<ToolEntry> ProjectEntries()
        {
            // ---- project setup and cleanup (Documents) ----

            yield return GatewayWrite(RevitToolGroups.Documents, "manage_phases",
                "Manage project phases and phase filters. action=renamePhase attempts to rename phaseId/phaseName to newName (Revit 2022+ rejects Phase.Name assignment as read-only, so this action reports the API limitation; the Revit API exposes no phase creation, deletion or reordering — manage phase filters and assignments instead). action=createPhaseFilter creates a phase filter name with status presentations presentations {existing, new, demolished, temporary}: DontShow | ShowByCategory | ShowOverriden (ShowOverridden also accepted; default New=ShowByCategory and others=ShowOverriden). action=updatePhaseFilter updates names/presentations of filterId/filterName (newName optional). action=deletePhaseFilter deletes filterId/filterName (assigned views fall back to the default filter). Returns ids, names, presentations and problems. Always confirmed with a card.",
                ToolArgs.Schema(new JObject
                {
                    ["action"] = Enum("Operation", "renamePhase", "createPhaseFilter", "updatePhaseFilter", "deletePhaseFilter"),
                    ["phaseId"] = Int("Phase ElementId (renamePhase)"),
                    ["phaseName"] = Str("Phase name (renamePhase; alternative to phaseId)"),
                    ["filterId"] = Int("PhaseFilter ElementId (updatePhaseFilter/deletePhaseFilter)"),
                    ["filterName"] = Str("PhaseFilter name (updatePhaseFilter/deletePhaseFilter; alternative to filterId)"),
                    ["name"] = Str("New phase filter name (createPhaseFilter) or new filter name (updatePhaseFilter with newName)"),
                    ["newName"] = Str("New name (renamePhase/updatePhaseFilter)"),
                    ["presentations"] = Obj("Phase status presentations: {existing, new, demolished, temporary} with PhaseStatusPresentation values DontShow, ShowByCategory, ShowOverriden (ShowOverridden also accepted)"),
                    ["dryRun"] = Bool("Show the plan without changing the model"),
                }, "action"));

            yield return GatewayWrite(RevitToolGroups.Documents, "set_project_units",
                "Set project display units and formatting. units object with optional keys length, area, volume, angle, slope; each value is either a unit name (Millimeters, Centimeters, Meters, Feet, Inches, SquareMeters, SquareFeet, CubicMeters, CubicFeet, Degrees, Radians, SlopeDegrees, …) or an object {unit, accuracy, rounding: Nearest|Up|Down, digitGrouping, plusPrefix, suppressSpaces, suppressLeadingZeros, suppressTrailingZeros, useDefault}. Unspecified project units keep their current settings. Returns the applied settings and project units read back from get_project_info. Always confirmed with a card.",
                ToolArgs.Schema(new JObject
                {
                    ["units"] = Obj("Units to set: {length, area, volume, angle, slope}, each a unit name or a format object"),
                    ["dryRun"] = Bool("Show the plan without changing the model"),
                }, "units"));

            yield return GatewayWrite(RevitToolGroups.Documents, "manage_project_location",
                "Manage shared coordinates and project/survey points. action=moveProjectBasePoint|moveSurveyPoint moves the point by offset {x,y,z} mm (relative translation in project coordinates) and optionally sets clipped; action=setClippedProjectBasePoint/setClippedSurveyPoint sets clipped; action=acquireCoordinates acquires shared coordinates from a linked model instance linkId; action=rotateProjectBasePoint rotates the project base point around its position by angleDeg around the vertical axis; action=updateSite updates a SiteLocation (siteId or unique siteName; default the only site): latitudeDeg, longitudeDeg, timeZone, placeName. Returns the point positions and shared coordinates. Moving the base point changes all model coordinates, so this tool is always confirmed with a card.",
                ToolArgs.Schema(new JObject
                {
                    ["action"] = Enum("Operation", "moveProjectBasePoint", "moveSurveyPoint", "setClippedProjectBasePoint", "setClippedSurveyPoint", "acquireCoordinates", "rotateProjectBasePoint", "updateSite"),
                    ["offset"] = Vector("Translation offset in mm (move actions)"),
                    ["clipped"] = Bool("Clipped state for setClipped actions"),
                    ["angleDeg"] = Num("Rotation angle in degrees around the vertical axis"),
                    ["linkId"] = Int("ElementId of a linked Revit model instance (acquireCoordinates)"),
                    ["siteId"] = Int("SiteLocation ElementId (updateSite)"),
                    ["siteName"] = Str("SiteLocation name (updateSite; alternative to siteId)"),
                    ["latitudeDeg"] = Num("Site latitude in degrees (updateSite)"),
                    ["longitudeDeg"] = Num("Site longitude in degrees (updateSite)"),
                    ["timeZone"] = Num("Site time zone value (updateSite)"),
                    ["placeName"] = Str("Site place name (updateSite)"),
                    ["dryRun"] = Bool("Show the plan without changing the model"),
                }, "action"));

            yield return GatewayWrite(RevitToolGroups.Edit, "manage_stairs_types",
                "Create and configure stairs types (StairsType). action=duplicate copies base typeId/typeName to newName; action=update configures typeId/typeName; action=rename renames typeId/typeName to newName; action=delete deletes an unused type. Parameters: maxRiserHeightMm (Max Riser Height), minTreadDepthMm (Minimum Tread Depth), minRunWidthMm (Minimum Run Width), runTypeName/runTypeId (StairsRunType), landingTypeName/landingTypeId (StairsLandingType), endConnectionType (StairsEndConnectionType name), hasMiddleSupports, middleSupportsNumber, middleSupportTypeName/middleSupportTypeId, leftSideSupportTypeName/Id, rightSideSupportTypeName/Id, leftLateralOffsetMm, rightLateralOffsetMm, notchExtensionMm, notchHorizontalGapMm, notchThicknessMm, notchVerticalGapMm. Returns the type id, name and read-back values. Always confirmed with a card.",
                ToolArgs.Schema(new JObject
                {
                    ["action"] = Enum("Operation", "duplicate", "update", "rename", "delete"),
                    ["typeId"] = Int("ElementId of the StairsType (base type for duplicate)"),
                    ["typeName"] = Str("StairsType name (alternative to typeId)"),
                    ["newName"] = Str("New type name (duplicate/rename)"),
                    ["maxRiserHeightMm"] = Num("Max Riser Height, mm"),
                    ["minTreadDepthMm"] = Num("Minimum Tread Depth, mm"),
                    ["minRunWidthMm"] = Num("Minimum Run Width, mm"),
                    ["runTypeName"] = Str("StairsRunType name"),
                    ["runTypeId"] = Int("StairsRunType ElementId"),
                    ["landingTypeName"] = Str("StairsLandingType name"),
                    ["landingTypeId"] = Int("StairsLandingType ElementId"),
                    ["endConnectionType"] = Str("StairsEndConnectionType name (e.g. Angle, NoConnection, HorizontalCut, VerticalCut)"),
                    ["hasMiddleSupports"] = Bool("Has middle supports"),
                    ["middleSupportsNumber"] = Int("Number of middle supports"),
                    ["middleSupportTypeName"] = Str("StairsSupportType/type name for middle support"),
                    ["middleSupportTypeId"] = Int("Middle support type ElementId"),
                    ["leftSideSupportTypeName"] = Str("Left side support type name"),
                    ["leftSideSupportTypeId"] = Int("Left side support type ElementId"),
                    ["rightSideSupportTypeName"] = Str("Right side support type name"),
                    ["rightSideSupportTypeId"] = Int("Right side support type ElementId"),
                    ["leftLateralOffsetMm"] = Num("Left lateral offset, mm"),
                    ["rightLateralOffsetMm"] = Num("Right lateral offset, mm"),
                    ["notchExtensionMm"] = Num("Notch extension, mm"),
                    ["notchHorizontalGapMm"] = Num("Notch horizontal gap, mm"),
                    ["notchThicknessMm"] = Num("Notch thickness, mm"),
                    ["notchVerticalGapMm"] = Num("Notch vertical gap, mm"),
                    ["dryRun"] = Bool("Show the plan without changing the model"),
                }, "action"));

            // ---- site, rooms and boundaries (Edit) ----

            yield return GatewayWrite(RevitToolGroups.Edit, "create_topography",
                "Create topography: items [{points: [{x,y,z}] in model mm (at least 3 non-collinear), name?, level?, typeName?, typeId?, kind?: Toposolid|TopographySurface}]. Duplicate points are skipped. In Revit 2020-2023 (and kind=TopographySurface) creates a TopographySurface from the points. In Revit 2024+ kind=Toposolid (default) creates a Toposolid using typeName/typeId or the first ToposolidType and level (default level closest to the point elevations). Returns created ids, kinds, point counts and bounding boxes.",
                ToolArgs.Schema(new JObject
                {
                    ["items"] = Array(Object(new[]
                    {
                        P("points", Points("Topography points in model coordinates, mm (x,y,z); at least 3 non-collinear")),
                        P("name", Str("Optional name for the topography element")),
                        P("kind", Enum("Topography kind (Revit 2024+; older versions always create TopographySurface)", "Toposolid", "TopographySurface")),
                        P("level", Str("Level name or id (Toposolid)")),
                        P("typeName", Str("ToposolidType name (Toposolid)")),
                        P("typeId", Int("ToposolidType ElementId (Toposolid)")),
                    }, "points"), "Topography elements to create"),
                    ["dryRun"] = Bool("Show the plan without changing the model"),
                }, "items"));

            yield return GatewayWrite(RevitToolGroups.Edit, "create_building_pads",
                "Create building pads: items [{level: level name or id, points?: closed loop points in mm, loops?: array of closed loops (first outer, rest openings), typeName/typeId?: BuildingPadType (if omitted uses the first available or creates a default BuildingPadType)}]. Points are projected to the level elevation. Returns created pad ids, types and warnings.",
                ToolArgs.Schema(new JObject
                {
                    ["items"] = Array(Object(new[]
                    {
                        P("level", Str("Level name or id")),
                        P("points", Points("Closed pad boundary loop, mm (when loops is omitted)")),
                        P("loops", Array(Points("Closed loop points, mm"), "Closed loops: first outer boundary, others openings")),
                        P("typeName", Str("BuildingPadType name or “Family: Type”")),
                        P("typeId", Int("BuildingPadType ElementId")),
                    }, "level"), "Building pads to create"),
                    ["dryRun"] = Bool("Show the plan without changing the model"),
                }, "items"));

            yield return GatewayWrite(RevitToolGroups.Edit, "create_room_separation_lines",
                "Create room separation lines (Room Separation category) on a level plan view: items [{level, viewId?/viewName?: FloorPlan view on the level (default the level floor plan), paths: [[{x,y},...], ...] (each path is an open polyline in mm; z is ignored and set to the level elevation)}]. Returns created curve ids, views and problems.",
                ToolArgs.Schema(new JObject
                {
                    ["items"] = Array(Object(new[]
                    {
                        P("level", Str("Level name or id")),
                        P("viewId", Int("FloorPlan view ElementId on the level (optional)")),
                        P("viewName", Str("FloorPlan view name (optional)")),
                        P("paths", Array(Points("Open polyline points on the plan, mm"), "Room separation polylines")),
                    }, "level", "paths"), "Room separation groups"),
                    ["dryRun"] = Bool("Show the plan without changing the model"),
                }, "items"));

            yield return GatewayWrite(RevitToolGroups.Edit, "repair_rooms",
                "Recreate rooms at corrected placement points (for unplaced rooms, rooms absorbing area from adjacent spaces or rooms needing new boundaries after separation lines). items [{roomId: existing Room ElementId, point: new point {x,y} in mm inside the closed boundary, name?/number?: optional overrides (default keeps the existing values), level?: optional level override (default keeps the existing level)}]. Replaces the room in a subtransaction (removes the old room, creates the replacement, copies writable room parameters such as department, occupancy, limits/offsets and custom values, preserves the phase when Revit allows it); if the replacement is not placed or fails, the subtransaction rolls back and the existing room is kept. Returns removed id, new room id, placed, area, perimeter, loop count, copied parameter count, phase flag and problems. Always confirmed with a card.",
                ToolArgs.Schema(new JObject
                {
                    ["items"] = Array(Object(new[]
                    {
                        P("roomId", Int("ElementId of the existing room to replace")),
                        P("point", Point("New placement point inside the closed boundary, mm (x,y)")),
                        P("name", Str("Optional new room base name (default keeps the existing base name; Revit displays base name + number)")),
                        P("number", Str("Optional new room number (default keeps the existing number)")),
                        P("level", Str("Optional level name or id (default keeps the existing room level)")),
                    }, "roomId", "point"), "Rooms to recreate"),
                    ["dryRun"] = Bool("Show the plan without changing the model"),
                }, "items"));

            // ---- roofs, curtains, mullions ----

            yield return GatewayWrite(RevitToolGroups.Edit, "manage_curtain_mullions",
                "Add, remove or retype mullions on curtain wall grids or sloped glazing roof curtain grids. items [{wallId or roofId (+ gridIndex for roofs), gridLineIds?: explicit CurtainGridLine ids, which?: all|u|v (default all), indices?: optional zero-based indices among the selected grid lines, mullionTypeName/mullionTypeId, replaceExisting?: bool (replace existing mullions on the selected grid lines before adding, default false; the item runs in a subtransaction and existing mullions are restored if fewer replacements are created than existed), oneSegmentOnly?: bool (default false = all segments)}]. action=add adds mullions to the selected grid lines via CurtainGridLine.AddMullions; action=remove deletes mullions on selected grid lines (or all mullions on the host when no grid lines are specified); action=setType changes the MullionType of existing mullions in the selection. Returns per-host counts and problems. Always confirmed with a card.",
                ToolArgs.Schema(new JObject
                {
                    ["action"] = Enum("Operation", "add", "remove", "setType"),
                    ["items"] = Array(Object(new[]
                    {
                        P("wallId", Int("Curtain wall ElementId (wallId or roofId)")),
                        P("roofId", Int("FootPrintRoof ElementId with CurtainGrids")),
                        P("gridIndex", Int("Curtain grid index on a roof (default 0)")),
                        P("gridLineIds", Ids("Explicit CurtainGridLine ElementIds (optional)")),
                        P("which", Enum("Grid line direction when gridLineIds is omitted", "all", "u", "v")),
                        P("indices", Array(Int("Zero-based index among the selected grid lines"), "Optional indices among the selected grid lines")),
                        P("mullionTypeName", Str("MullionType name (add/setType)")),
                        P("mullionTypeId", Int("MullionType ElementId (add/setType)")),
                        P("replaceExisting", Bool("Delete existing mullions on the selected grid lines before adding (default false)")),
                        P("oneSegmentOnly", Bool("Add mullions only to one segment (default false = all segments)")),
                    }), "Mullion operations per host"),
                    ["dryRun"] = Bool("Show the plan without changing the model"),
                }, "action", "items"));

            yield return ReadTool(RevitToolGroups.Read, "get_curtain_grid",
                "Inspect a curtain wall or sloped glazing roof: host id/type, curtain grids (gridIndex, U/V grid line ids and curves in mm, panel count/types, mullion ids/types) and total panels, mullions and grid lines. Specify wallId or roofId (+ optional gridIndex for roofs).",
                ToolArgs.Schema(new JObject
                {
                    ["wallId"] = Int("Curtain wall ElementId"),
                    ["roofId"] = Int("FootPrintRoof ElementId"),
                    ["gridIndex"] = Int("Optional roof curtain grid index (default all roofs grids or 0)"),
                }),
                async (args, ct) => await ReadFromGateway("get_curtain_grid", args, ct).ConfigureAwait(false));

            // ---- view templates, patterns, graphics, title blocks ----

            yield return GatewayWrite(RevitToolGroups.Documentation, "manage_view_templates",
                "Manage view templates: action=duplicate copies templateId/templateName to newName; action=rename renames it to newName; action=delete deletes an unused or used template (views using it lose the template; the plan lists affected views). Use create_view_template to create a template from a view/settings, apply_view_template / set_view_properties to apply or change it, and set_parameters on the template view id to edit any template-level parameter. Returns template id/name and affected views.",
                ToolArgs.Schema(new JObject
                {
                    ["action"] = Enum("Operation", "duplicate", "rename", "delete"),
                    ["templateId"] = Int("View template ElementId"),
                    ["templateName"] = Str("View template name (alternative to templateId)"),
                    ["newName"] = Str("New template name (duplicate/rename)"),
                    ["dryRun"] = Bool("Show the plan without changing the model"),
                }, "action"));

            yield return GatewayWrite(RevitToolGroups.Documentation, "manage_patterns",
                "Create or update line patterns and fill patterns. linePatterns: [{name, segments: [{type: Dash|Space|Dot, lengthMm}]}] (the existing pattern with the same name is updated in place). fillPatterns: [{name, target: Drafting|Model, orientation: ToView|AsText|ToHost, angleDeg, spacing1Mm (line spacing), spacing2Mm (second direction spacing, optional; creates a cross hatch), shiftMm?}] (existing pattern with the same name is updated in place; a missing pattern is created; changing target is allowed only when the existing pattern has no references — if it is used by materials, filled region types, color fill schemes, parameters or view overrides, the tool reports the references and leaves it unchanged; an unreferenced target change is recreated atomically with rollback on failure). Returns created/updated pattern ids, names, kinds and problems; use list_materials/get_schedule_data/set_parameters/inspect_view_graphics to verify usage. Always confirmed with a card.",
                ToolArgs.Schema(new JObject
                {
                    ["linePatterns"] = Array(Object(new[]
                    {
                        P("name", Str("Line pattern name")),
                        P("segments", Array(Object(new[]
                        {
                            P("type", Enum("Segment type", "Dash", "Space", "Dot")),
                            P("lengthMm", Num("Segment length in mm")),
                        }, "type", "lengthMm"), "Ordered dash/space/dot segments")),
                    }, "name", "segments"), "Line patterns to create or update"),
                    ["fillPatterns"] = Array(Object(new[]
                    {
                        P("name", Str("Fill pattern name")),
                        P("target", Enum("Fill pattern target", "Drafting", "Model")),
                        P("orientation", Enum("Host orientation", "ToView", "AsText", "ToHost")),
                        P("angleDeg", Num("Grid angle in degrees")),
                        P("spacing1Mm", Num("Line spacing in mm")),
                        P("spacing2Mm", Num("Second direction spacing in mm (optional; forms a cross pattern)")),
                        P("shiftMm", Num("Shift along the grid lines in mm (optional)")),
                    }, "name"), "Fill patterns to create or update"),
                    ["dryRun"] = Bool("Show the plan without changing the model"),
                }));

            yield return GatewayWrite(RevitToolGroups.Documentation, "manage_graphics_styles",
                "Configure object styles (project-wide category graphics) and material surface/cut patterns. objectStyles: [{category: BuiltInCategory name (OST_Walls) or category name, subcategory?: subcategory path/name, projectionLineWeight?, cutLineWeight?: 1-16, lineColor?: #RRGGBB or [r,g,b], projectionLinePatternName?, cutLinePatternName?}]. materials: [{name or materialId, color?: #RRGGBB or [r,g,b], surfaceForegroundPatternName?, surfaceBackgroundPatternName?, cutForegroundPatternName?, cutBackgroundPatternName?, surfaceForegroundColor?, surfaceBackgroundColor?, cutForegroundColor?, cutBackgroundColor?}]. Returns updated category/material ids and read-back values. Use manage_patterns to create patterns first. Always confirmed with a card.",
                ToolArgs.Schema(new JObject
                {
                    ["objectStyles"] = Array(Object(new[]
                    {
                        P("category", Str("BuiltInCategory name (OST_Walls) or category name")),
                        P("subcategory", Str("Optional subcategory name or path “Parent/Subcategory”")),
                        P("projectionLineWeight", Int("Projection line weight 1-16")),
                        P("cutLineWeight", Int("Cut line weight 1-16")),
                        P("lineColor", new JObject { ["description"] = "Line color as #RRGGBB or [r,g,b]" }),
                        P("projectionLinePatternName", Str("Projection line pattern name or solid")),
                        P("cutLinePatternName", Str("Cut line pattern name or solid")),
                    }, "category"), "Object style changes"),
                    ["materials"] = Array(Object(new[]
                    {
                        P("name", Str("Material name")),
                        P("materialId", Int("Material ElementId")),
                        P("color", new JObject { ["description"] = "Shading color as #RRGGBB or [r,g,b]" }),
                        P("surfaceForegroundPatternName", Str("Surface foreground fill pattern name")),
                        P("surfaceBackgroundPatternName", Str("Surface background fill pattern name")),
                        P("cutForegroundPatternName", Str("Cut foreground fill pattern name")),
                        P("cutBackgroundPatternName", Str("Cut background fill pattern name")),
                        P("surfaceForegroundColor", new JObject { ["description"] = "Surface foreground color as #RRGGBB or [r,g,b]" }),
                        P("surfaceBackgroundColor", new JObject { ["description"] = "Surface background color as #RRGGBB or [r,g,b]" }),
                        P("cutForegroundColor", new JObject { ["description"] = "Cut foreground color as #RRGGBB or [r,g,b]" }),
                        P("cutBackgroundColor", new JObject { ["description"] = "Cut background color as #RRGGBB or [r,g,b]" }),
                    }), "Material style changes"),
                    ["dryRun"] = Bool("Show the plan without changing the model"),
                }));

            yield return WriteTool(RevitToolGroups.Families, "create_title_block",
                "Create a title block family (.rfa) from a Revit metric title block template and load it into the project: name (family name), path (.rfa output path; authorized by the file policy), size=A0|A1|A2|A3|A4|NewSize (template Titleblocks\\<size> metric.rft; default A1 — A1 sheets are 841x594 mm), typeName? (default size name), template? (optional explicit title block template file name/path), overwrite?, load? (default true). Returns the saved path, family id and loaded title block types; use the returned type name/family name with create_sheets to get sheets of that size. Always confirmed with a card. Note: the Revit API exposes no label-bound title block geometry editor; use a matching template (A0–A4) or create_family definition/curves to author custom geometry.",
                ToolArgs.Schema(new JObject
                {
                    ["name"] = Str("Title block family name"),
                    ["path"] = Str("Full path to the new .rfa file"),
                    ["size"] = Enum("Title block template size", "A0", "A1", "A2", "A3", "A4", "NewSize"),
                    ["typeName"] = Str("Title block type name (default: size label or family name)"),
                    ["template"] = Str("Optional explicit title block template name or .rft path (overrides size)"),
                    ["overwrite"] = Bool("Overwrite an existing .rfa file (default false)"),
                    ["load"] = Bool("Load the family into the active project after saving (default true)"),
                    ["dryRun"] = Bool("Show the plan without changing files"),
                }, "name", "path"),
                async (args, ct) =>
                {
                    var copy = (JObject)args.DeepClone();
                    copy["path"] = await AuthorizeWriteFileAsync((string)copy["path"], ct).ConfigureAwait(false);
                    var template = copy["template"] != null && copy["template"].Type == JTokenType.String ? (string)copy["template"] : null;
                    if (!string.IsNullOrWhiteSpace(template) && RevitTemplatePaths.IsRooted(template))
                        copy["template"] = await AuthorizeReadFileAsync(template, ct).ConfigureAwait(false);
                    return await WriteAsync("create_title_block", copy, ct, ToolArgs.Bool(args, "dryRun")).ConfigureAwait(false);
                });

            yield return GatewayRead(RevitToolGroups.Read, "list_appearance_assets",
                "Appearance assets (render appearance) in the project: id, name, asset title/type/schema, connected property count. Returns a set sN.",
                ToolArgs.Schema(new JObject
                {
                    ["filter"] = Str("Part of the appearance asset name"),
                }));

            yield return GatewayWrite(RevitToolGroups.Edit, "manage_appearance_assets",
                "Manage render appearance assets. action=duplicate copies sourceAssetId/sourceAssetName or the appearance asset of sourceMaterialName/sourceMaterialId to newName and optionally assigns it to assignMaterialName/assignMaterialId; action=assign assigns assetId/assetName to materialId/materialName; action=update sets properties {propertyName: value} on assetId/assetName (values: #RRGGBB or [r,g,b] for color properties, booleans, numbers, strings; property names are exact Revit asset schema property names such as generic_diffuse (search nested connected assets by name; a not-found problem lists available property names); colors can be #RRGGBB or [r,g,b]; numeric values are passed as-is in the asset property's internal unit) and returns updated property names/readback. Returns asset id/name, material assignment and problems. Always confirmed with a card.",
                ToolArgs.Schema(new JObject
                {
                    ["action"] = Enum("Operation", "duplicate", "assign", "update"),
                    ["sourceAssetId"] = Int("Source AppearanceAssetElement ElementId (duplicate)"),
                    ["sourceAssetName"] = Str("Source AppearanceAssetElement name (duplicate)"),
                    ["sourceMaterialName"] = Str("Material whose appearance asset is duplicated (duplicate)"),
                    ["sourceMaterialId"] = Int("Material ElementId whose appearance asset is duplicated (duplicate)"),
                    ["newName"] = Str("New appearance asset name (duplicate)"),
                    ["assignMaterialName"] = Str("Material name to assign the duplicated asset to"),
                    ["assignMaterialId"] = Int("Material ElementId to assign the duplicated asset to"),
                    ["materialId"] = Int("Material ElementId (assign)"),
                    ["materialName"] = Str("Material name (assign)"),
                    ["assetId"] = Int("AppearanceAssetElement ElementId (assign/update)"),
                    ["assetName"] = Str("AppearanceAssetElement name (assign/update)"),
                    ["properties"] = Obj("Asset properties to set: {propertyName: value} (#RRGGBB/[r,g,b], bool, number, string)"),
                    ["dryRun"] = Bool("Show the plan without changing the model"),
                }, "action"));

            yield return GatewayRead(RevitToolGroups.Read, "list_color_fill_schemes",
                "Project color fill schemes: id, name, title, category, parameter, range storage, entry count. Returns a set sN.",
                ToolArgs.Schema(new JObject
                {
                    ["category"] = Str("Optional category filter: OST_Rooms, Rooms, etc."),
                }));

            yield return GatewayWrite(RevitToolGroups.Documentation, "manage_color_fill_schemes",
                "Manage color fill schemes and color fill legends. action=duplicate copies sourceId/sourceName to name; action=update updates schemeId/name (title, isByRange, entries [{caption, color (#RRGGBB or [r,g,b]), patternName?, value?: string/number, visible?: bool}], replaceEntries default true): entries with matching values are updated and new values are added; with replaceEntries=true existing entries not listed are removed when Revit allows it (entries in use by the model may remain); with replaceEntries=false unlisted existing entries are kept; action=delete deletes schemeId/name; action=apply applies schemeId/name to viewId for category (View.SetColorFillSchemeId); action=createLegend creates ColorFillLegend on viewId at origin {x,y} mm for category with schemeId/name. The Revit API cannot create a color fill scheme from scratch: duplicate requires an existing source scheme in the project (for example from a template or another model); if none exists the tool reports that.",
                ToolArgs.Schema(new JObject
                {
                    ["action"] = Enum("Operation", "duplicate", "update", "delete", "apply", "createLegend"),
                    ["schemeId"] = Int("ColorFillScheme ElementId"),
                    ["name"] = Str("Scheme name (target for duplicate/update/delete/apply, alternative to schemeId)"),
                    ["sourceId"] = Int("Source ColorFillScheme ElementId (duplicate)"),
                    ["sourceName"] = Str("Source ColorFillScheme name (duplicate)"),
                    ["title"] = Str("Scheme title (update)"),
                    ["isByRange"] = Bool("Scheme is defined by range (update)"),
                    ["entries"] = Array(Object(new[]
                    {
                        P("caption", Str("Entry caption")),
                        P("color", new JObject { ["description"] = "Entry color as #RRGGBB or [r,g,b]" }),
                        P("patternName", Str("Fill pattern name")),
                        P("value", new JObject { ["description"] = "Entry value (string, integer or number depending on the scheme storage type)" }),
                        P("visible", Bool("Entry visible (default true)")),
                    }), "Entries to set (existing entries with matching values are updated; others are added)"),
                    ["replaceEntries"] = Bool("Remove existing entries not present in entries when Revit allows it (default true; entries in use may not be removable)"),
                    ["viewId"] = Int("View ElementId (apply/createLegend)"),
                    ["category"] = Str("Category: OST_Rooms, Rooms, etc."),
                    ["origin"] = Point("Legend origin in the view, mm (createLegend)"),
                    ["dryRun"] = Bool("Show the plan without changing the model"),
                }, "action"));
        }
    }
}
