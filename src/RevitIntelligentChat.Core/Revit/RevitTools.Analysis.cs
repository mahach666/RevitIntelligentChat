using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using NetIntelligentChat.Core.Tools;
using static RevitIntelligentChat.Core.Revit.RevitSchema;

namespace RevitIntelligentChat.Core.Revit
{
    public sealed partial class RevitTools
    {
        private IEnumerable<ToolEntry> AnalysisEntries()
        {
            const string g = RevitToolGroups.Analysis;

            yield return ReadTool(g, "model_statistics",
                "Model composition: element and type counts grouped by categories (default), families, types or levels. Returns a set sN with columns group, instances, types. For large models specify categories or narrow the scope.",
                ToolArgs.Schema(new JObject
                {
                    ["by"] = Enum("Grouping", "category", "family", "type", "level"),
                    ["categories"] = Strs("Limit to categories"),
                    ["limit"] = Int("Number of groups to show (default 200)"),
                }),
                (args, ct) => ReadFromGateway("model_statistics", args, ct));

            yield return GatewayWrite(g, "manage_warnings",
                "Clear model warnings (best-effort): action=clear runs a temporary SketchPlane transaction with FailureHandlingOptions/IFailuresPreprocessor.DeleteAllWarnings while suppressing warning dialogs; no existing model element is modified. Returns committed status and before/after/removed counts; warnings that Revit keeps posted before or outside the transaction may remain (persistent count and note are returned). All write transactions suppress warnings raised in their own transaction via IFailuresPreprocessor and report them as warnings in results. Use only when the user explicitly asks to clear warnings; never use it to hide modeling errors?fix root causes first.",
                ToolArgs.Schema(new JObject
                {
                    ["action"] = Enum("Operation", "clear"),
                    ["dryRun"] = Bool("Show the plan without changing the model"),
                }, "action"));

            yield return ReadTool(g, "model_health",
                "Model health summary: warning count and top warnings, in-place families, imported CAD elements, unloaded links, counts of views, sheets, schedules and worksets, unplaced views and rooms. Returns compact JSON — start the model check with it, then dig deeper with list_warnings, audit_families, find_duplicates, parameter_fill_check.",
                ToolArgs.Schema(new JObject()),
                (args, ct) => ReadFromGateway("model_health", args, ct));

            yield return ReadTool(g, "parameter_fill_check",
                "Parameter completeness: for categories categories (and, if specified, parameters parameters and level level) counts total elements, filled and percent. Returns a set sN: category, parameter, total, filled, percent. If parameters is not specified, parameters available to category elements are used (at most 40 per category).",
                ToolArgs.Schema(new JObject
                {
                    ["categories"] = Strs("Categories: OST_Doors, Doors, “Doors”, etc."),
                    ["parameters"] = Strs("Parameter names, BuiltInParameter or GUID; default all available"),
                    ["level"] = Str("Level to filter elements by"),
                }, "categories"),
                (args, ct) => ReadFromGateway("parameter_fill_check", args, ct));

            yield return ReadTool(g, "find_duplicates",
                "Find duplicate values of parameter parameter (e.g. Mark, Number, Name) on elements of categories categories (or all matching). ignoreEmpty=true (default) skips empty values. Returns a set sN: value, count, elementIds.",
                ToolArgs.Schema(new JObject
                {
                    ["categories"] = Strs("Categories: OST_Doors, Doors, “Doors”, etc."),
                    ["parameter"] = Str("Parameter name, BuiltInParameter or GUID"),
                    ["ignoreEmpty"] = Bool("Skip empty values (default true)"),
                    ["limit"] = Int("Number of duplicate groups to show (default 100)"),
                }, "parameter"),
                (args, ct) => ReadFromGateway("find_duplicates", args, ct));

            yield return ReadTool(g, "audit_naming",
                "Naming check: kind=sheet|view|level|grid|family|type. Finds empty names, extra spaces, duplicate names and (if pattern is set — a .NET regular expression) names not matching the pattern. Returns a set sN: kind, id, name, issue.",
                ToolArgs.Schema(new JObject
                {
                    ["kind"] = Enum("What to check", "sheet", "view", "level", "grid", "family", "type"),
                    ["pattern"] = Str("Regular expression the name must match"),
                    ["limit"] = Int("Number of issues to show (default 200)"),
                }, "kind"),
                (args, ct) => ReadFromGateway("audit_naming", args, ct));

            yield return ReadTool(g, "find_untagged",
                "Find elements in view viewId (default active) that have no tag: in categories (if not specified — model categories that have tags in the view) or all matching. Returns a set sN: elementId, category, name. onlyVisible=true considers only elements visible in the view.",
                ToolArgs.Schema(new JObject
                {
                    ["viewId"] = Int("View ElementId; default active"),
                    ["categories"] = Strs("Categories to check"),
                    ["limit"] = Int("Number of elements to show (default 500)"),
                }),
                (args, ct) => ReadFromGateway("find_untagged", args, ct));

            yield return ReadTool(g, "get_quantities",
                "Volumes, areas and lengths of model materials: grouping groupBy=category|type|level|material (default category), filter by categories and level. Returns a set sN: group, elements, volume_m3, area_m2, length_m. Computed from Revit element geometry (GetMaterialVolume/GetMaterialArea), so for multilayer constructions volumes are distributed by material; with groupBy=material, group is the material name.",
                ToolArgs.Schema(new JObject
                {
                    ["categories"] = Strs("Categories: OST_Walls, Floors, “Walls”, etc."),
                    ["level"] = Str("Level name or id"),
                    ["groupBy"] = Enum("Grouping", "category", "type", "level", "material"),
                }),
                (args, ct) => ReadFromGateway("get_quantities", args, ct));

            yield return ReadTool(g, "clash_detection",
                "Find hard clashes (interferences) between two element sets: categories categoriesA/categoriesB or lists elementIdsA/elementIdsB. Returns a set sN: elementIdA, categoryA, nameA, elementIdB, categoryB, nameB. maxResults limits the number of pairs (default 100, up to 500).",
                ToolArgs.Schema(new JObject
                {
                    ["categoriesA"] = Strs("Categories of the first set"),
                    ["categoriesB"] = Strs("Categories of the second set"),
                    ["elementIdsA"] = Ids("ElementId of the first set"),
                    ["elementIdsB"] = Ids("ElementId of the second set"),
                    ["maxResults"] = Int("Number of pairs to return (default 100, up to 500)"),
                }),
                (args, ct) => ReadFromGateway("clash_detection", args, ct));

            yield return ReadTool(g, "get_geometry",
                "Element geometry (up to 50 ids, or elementIds): bounding box in mm (min, max, size), location (point or curve ends), curve length in mm, number of solids and faces, volume m³, area m², centroid, materials. Returns a JSON array per element.",
                ToolArgs.Schema(new JObject
                {
                    ["elementIds"] = Ids("ElementId of elements (up to 50)"),
                    ["includeSolids"] = Bool("Add solid and face details (default false)"),
                }, "elementIds"),
                (args, ct) => ReadFromGateway("get_geometry", args, ct));

            yield return ReadTool(g, "measure_distance",
                "Distance between two elements (fromElementId, toElementId — by nearest points of their bounding boxes and geometry) or between two points (from, to in mm). Returns distanceMm and the X/Y/Z difference in mm, and the nearest points.",
                ToolArgs.Schema(new JObject
                {
                    ["fromElementId"] = Int("ElementId of the first element"),
                    ["toElementId"] = Int("ElementId of the second element"),
                    ["from"] = Point("First point, mm"),
                    ["to"] = Point("Second point, mm"),
                }),
                (args, ct) => ReadFromGateway("measure_distance", args, ct));

            yield return ReadTool(g, "analyze_sheet_layout",
                "Sheet layout check: overlapping viewports/schedules, viewports/schedules outside title block bounds, missing bounds, sheets without viewports, unplaced views. sheetId limits the check to one sheet; otherwise all sheets are checked. Returns a set sN: sheetId, sheetNumber, sheetName, issue, viewportId, viewId, detail. Run after placing viewports/schedules and fix all overlaps and out-of-sheet placements before finishing.",
                ToolArgs.Schema(new JObject
                {
                    ["sheetId"] = Int("Sheet ElementId (optional)"),
                    ["limit"] = Int("Number of issues to show (default 300)"),
                }),
                (args, ct) => ReadFromGateway("analyze_sheet_layout", args, ct));
        }
    }
}
