using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using NetIntelligentChat.Core.Tools;
using static RevitIntelligentChat.Core.Revit.RevitSchema;

namespace RevitIntelligentChat.Core.Revit
{
    public sealed partial class RevitTools
    {
        private static JObject RailingBalusterInfoSchema(string label)
        {
            return Object(new[]
            {
                P("name", Str(label + " name (optional)")),
                P("familySymbolId", Int("ElementId of the baluster FamilySymbol (use -1 to clear)")),
                P("familyName", Str("Baluster family name (alternative to familySymbolId)")),
                P("typeName", Str("Baluster type name (alternative to familySymbolId)")),
                P("distanceFromPreviousOrSpace", Num("Distance from previous baluster or space in mm (pattern balusters only)")),
                P("offset", Num("Offset in mm")),
                P("topOffset", Num("Top offset in mm")),
                P("baseOffset", Num("Base offset in mm")),
                P("baseReferenceName", Str("Base reference name, for example Host")),
                P("topReferenceName", Str("Top reference name")),
            });
        }

        private IEnumerable<ToolEntry> StairEntries()
        {
            const string g = RevitToolGroups.Edit;

            yield return GatewayWrite(g, "create_stairs",
                "Create stairs with straight runs and automatic or sketched landings in a StairsEditScope. stairs array of {reference?, typeName or typeId of the stairs type (any loaded/duplicated StairsType is resolved by id, exact/partial name or Family: Type; use manage_stairs_types to create types with exact max riser/min tread/min run width; default first available), baseLevel (name or id), topLevel (name or id), baseOffset mm (optional Base Offset From Level), topOffset mm (optional Top Offset From Level), desiredRisersNumber (optional), actualTreadDepth mm (optional instance tread depth used to lay out runs), railingTypeName/railingTypeId (optional: replace the automatically created hosted railings with this RailingType), railingPlacement?: Treads|Stringer|Undefined (default Treads), runs: [{reference?, start {x,y,z} mm, end {x,y,z} mm ? center line from bottom to top at the run base elevation, actualRunWidth mm (optional), justification=Center|Left|Right|LeftExterior|RightExterior (default Center), beginsWithRiser?, endsWithRiser?, extensionBelowRiserBase mm?, extensionBelowTreadBase mm?}], landings?: [{kind: automatic (default) | sketched, afterRun (reference of the run ending at an automatic landing), beforeRun (reference of the run starting at an automatic landing), boundary: [{x,y}] closed loop in mm projected to the stairs base elevation (sketched), baseElevation mm relative to the stairs base elevation (sketched, default 0)}]}. Revit creates hosted railings on the stairs automatically at commit; when railingTypeName/railingTypeId is specified the automatic railings are replaced in the same call, otherwise their ids are returned in railingIds and can be replaced with create_railings replaceExisting=true. Returns created stairs ids with actual risers/treads, run widths/elevations, landing ids and problems. Inspect returned problems and verify actual risers/treads/landings and railing type against the requested layout.",
                ToolArgs.Schema(new JObject
                {
                    ["stairs"] = Array(Object(new[]
                    {
                        P("reference", Str("Optional caller reference returned in the result")),
                        P("typeName", Str("Stairs type name or Family: Type")),
                        P("typeId", Int("ElementId of the stairs type")),
                        P("baseLevel", Str("Base level name or id")),
                        P("topLevel", Str("Top level name or id")),
                        P("baseOffset", Num("Base Offset From Level, mm (optional)")),
                        P("topOffset", Num("Top Offset From Level, mm (optional)")),
                        P("desiredRisersNumber", Int("Desired Number of Risers (optional)")),
                        P("actualTreadDepth", Num("Actual tread depth in mm (optional instance tread depth)")),
                        P("railingTypeName", Str("Optional RailingType name to replace the automatically created stairs railings")),
                        P("railingTypeId", Int("Optional RailingType ElementId to replace the automatically created stairs railings")),
                        P("railingPlacement", Enum("Stairs railing placement position when railingType is specified", "Treads", "Stringer", "Undefined")),
                        P("runs", Array(Object(new[]
                        {
                            P("reference", Str("Run reference used by landings (default run0, run1, ...)")),
                            P("start", Point("Run center-line start (bottom) in model mm at the run base elevation")),
                            P("end", Point("Run center-line end (top) in model mm at the run base elevation")),
                            P("actualRunWidth", Num("Actual run width in mm (optional)")),
                            P("justification", Enum("Location line justification", "Center", "Left", "Right", "LeftExterior", "RightExterior")),
                            P("beginsWithRiser", Bool("Run begins with riser (optional)")),
                            P("endsWithRiser", Bool("Run ends with riser (optional)")),
                            P("extensionBelowRiserBase", Num("Extension below riser base in mm (optional)")),
                            P("extensionBelowTreadBase", Num("Extension below tread base in mm (optional)")),
                        }, "start", "end"), "Straight runs in creation order")),
                        P("landings", Array(Object(new[]
                        {
                            P("kind", Enum("Landing kind", "automatic", "sketched")),
                            P("afterRun", Str("Reference of the run whose end connects to an automatic landing")),
                            P("beforeRun", Str("Reference of the run whose start connects to an automatic landing")),
                            P("boundary", Points("Closed landing boundary loop in mm (sketched); projected to the stairs base elevation")),
                            P("baseElevation", Num("Sketched landing base elevation relative to the stairs base elevation in mm (optional)")),
                        }, "kind"), "Landings to create after runs")),
                    }, "baseLevel", "topLevel", "runs"), "Stairs to create"),
                    ["dryRun"] = Bool("Show the plan without changing the model"),
                }, "stairs"));

            yield return GatewayWrite(g, "create_stairs_paths",
                "Create StairsPath annotations in existing floor plan views for stairs. items array of {stairsId (ElementId of existing Stairs), planViewId or planViewName (non-template FloorPlan view), typeName or typeId (StairsPathType; default the first Fixed Up Direction / Standard stairs path type), upText?, downText?, showUpText?, showDownText?, upTextOffset? {x,y,z} mm, downTextOffset? {x,y,z} mm, pathOffset? mm, textOrientation?: Horizontal|Vertical}. Creates StairsPath with LinkElementId(stairsId) and applies the properties inside one transaction per item. Returns created path ids with stairs/view and problems.",
                ToolArgs.Schema(new JObject
                {
                    ["items"] = Array(Object(new[]
                    {
                        P("stairsId", Int("ElementId of an existing Stairs")),
                        P("planViewId", Int("ElementId of a non-template FloorPlan view")),
                        P("planViewName", Str("FloorPlan view name (alternative to planViewId)")),
                        P("typeName", Str("StairsPathType name")),
                        P("typeId", Int("StairsPathType ElementId")),
                        P("upText", Str("Up text (empty string allowed)")),
                        P("downText", Str("Down text")),
                        P("showUpText", Bool("Show up text")),
                        P("showDownText", Bool("Show down text")),
                        P("upTextOffset", Point("Up text offset in mm")),
                        P("downTextOffset", Point("Down text offset in mm")),
                        P("pathOffset", Num("Stairs path offset in mm")),
                        P("textOrientation", Enum("Text orientation", "Horizontal", "Vertical")),
                    }, "stairsId"), "StairsPath annotations to create"),
                    ["dryRun"] = Bool("Show the plan without changing the model"),
                }, "items"));

            yield return GatewayWrite(g, "create_railings",
                "Create railings. items array of {kind: stairs (default) | path, stairsId (existing Stairs, kind=stairs), replaceExisting?: bool (delete existing hosted railings of the stairs first, default false), placement?: Treads|Stringer|Undefined (placement position for stairs railings, default Treads), path: [{x,y}] polyline in mm (kind=path; default open path, set closed=true to close it into a loop; at least 2 points for an open path, 3 for a closed loop), level (name or id, kind=path), railingTypeName or railingTypeId}. Hosted stairs railings are created by Railing.Create on the stairs element and usually produce one railing per side; path railings are standalone railings on a level (open paths are supported; closed workarounds are no longer required). Returns created railing ids, counts, open/closed flag, removed counts and problems.",
                ToolArgs.Schema(new JObject
                {
                    ["items"] = Array(Object(new[]
                    {
                        P("kind", Enum("Railing kind", "stairs", "path")),
                        P("stairsId", Int("ElementId of an existing Stairs (kind=stairs)")),
                        P("replaceExisting", Bool("Delete existing hosted railings of this stairs before creating new ones")),
                        P("placement", Enum("Stairs railing placement position", "Treads", "Stringer", "Undefined")),
                        P("path", Points("Railing path polyline in mm: open by default, or closed loop when closed=true (kind=path)")),
                        P("closed", Bool("Close the path polyline into a loop (default false)")),
                        P("level", Str("Base level name or id (kind=path)")),
                        P("railingTypeName", Str("Railing type name")),
                        P("railingTypeId", Int("ElementId of the RailingType")),
                    }, "kind"), "Railings to create"),
                    ["dryRun"] = Bool("Show the plan without changing the model"),
                }, "items"));

            yield return GatewayWrite(g, "configure_railing_type",
                "Configure RailingType properties that are not regular parameters: top rail type and height, primary/secondary handrail types and positions, baluster placement (use baluster per tread on stairs, per-tread number and family symbol, baluster pattern length/angle/end space/break pattern/justification/excess fill and the ordered baluster list), post pattern (start/end/corner posts, corner angle/condition) and non-continuous rail structure (name, height, offset, profile FamilySymbol and material). types array of {typeId or typeName, ...}. Lengths are in mm, angles in degrees. Returns updated type ids and problems.",
                ToolArgs.Schema(new JObject
                {
                    ["types"] = Array(Object(new[]
                    {
                        P("typeId", Int("ElementId of a RailingType")),
                        P("typeName", Str("RailingType name")),
                        P("topRailTypeName", Str("TopRailType name")),
                        P("topRailTypeId", Int("TopRailType ElementId")),
                        P("topRailHeight", Num("Top rail height in mm")),
                        P("primaryHandrailTypeName", Str("Primary HandRailType name")),
                        P("primaryHandrailTypeId", Int("Primary HandRailType ElementId")),
                        P("secondaryHandrailTypeName", Str("Secondary HandRailType name")),
                        P("secondaryHandrailTypeId", Int("Secondary HandRailType ElementId")),
                        P("primaryHandrailPosition", Enum("Primary handrail position", "None", "Left", "Right", "LeftAndRight")),
                        P("secondaryHandrailPosition", Enum("Secondary handrail position", "None", "Left", "Right", "LeftAndRight")),
                        P("useBalusterPerTreadOnStairs", Bool("Use baluster per tread on stairs")),
                        P("balusterPerTreadNumber", Int("Baluster per tread number")),
                        P("balusterPerTreadFamilySymbolId", Int("FamilySymbol id for baluster per tread")),
                        P("balusterPerTreadFamilyName", Str("Family name for baluster per tread")),
                        P("balusterPerTreadTypeName", Str("Type name for baluster per tread")),
                        P("balusterPattern", Object(new[]
                        {
                            P("patternAngle", Num("Pattern angle in degrees")),
                            P("endSpace", Num("End space in mm")),
                            P("excessLengthFillSpacing", Num("Excess length fill spacing in mm")),
                            P("breakPattern", Enum("Break pattern condition", "EachSegmentEnd", "AnglesGreaterThan", "Never")),
                            P("distributionJustification", Enum("Pattern justification", "Beginning", "End", "Center", "SpreadPatternToFit")),
                            P("excessLengthFillBalusterSymbolId", Int("FamilySymbol id for excess length fill baluster (-1 to clear)")),
                            P("excessLengthFillBalusterFamilyName", Str("Family name for excess length fill baluster")),
                            P("excessLengthFillBalusterTypeName", Str("Type name for excess length fill baluster")),
                            P("balusters", Array(RailingBalusterInfoSchema("Baluster"), "Ordered baluster pattern entries")),
                        })),
                        P("postPattern", Object(new[]
                        {
                            P("cornerPostAngle", Num("Corner post angle in degrees")),
                            P("cornerPostCondition", Enum("Corner post condition", "EachSegmentEnd", "AnglesGreaterThan", "Never")),
                            P("startPost", RailingBalusterInfoSchema("Start post")),
                            P("endPost", RailingBalusterInfoSchema("End post")),
                            P("cornerPost", RailingBalusterInfoSchema("Corner post")),
                        })),
                        P("railStructure", Array(Object(new[]
                        {
                            P("name", Str("Rail name")),
                            P("height", Num("Rail height in mm")),
                            P("offset", Num("Rail offset in mm")),
                            P("profileId", Int("Profile FamilySymbol id")),
                            P("profileFamilyName", Str("Profile family name")),
                            P("profileTypeName", Str("Profile type name")),
                            P("materialId", Int("Material ElementId")),
                            P("materialName", Str("Material name")),
                        }, "name"), "Non-continuous rail structure entries")),
                    }), "Types to configure"),
                    ["dryRun"] = Bool("Show the plan without changing the model"),
                }, "types"));
        }
    }
}
