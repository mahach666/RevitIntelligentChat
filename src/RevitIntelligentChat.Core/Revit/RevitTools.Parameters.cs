using System;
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
        private IEnumerable<ToolEntry> ParameterEntries()
        {
            var g = RevitToolGroups.Edit;

            yield return GatewayRead(g, "get_project_parameters",
                "List project parameter bindings (shared/project parameters bound to categories): name, GUID, data type, instance/type binding, parameter group and bound categories.",
                ToolArgs.Schema(new JObject { }));

            yield return WriteTool(g, "manage_project_parameters",
                "Manage project parameter bindings: action=bind creates shared parameter definitions in a shared parameter file and binds them to categories (updating existing definitions by name/GUID and bindings as needed); action=unbind removes project parameter bindings whose names are listed in names. For bind: Each parameter: name, parameterType (Text, Integer, Number, Length, Area, Volume, Angle, URL, MultilineText, YesNo, PipeSize, PipingSlope, ...), binding (instance or type), categories (BuiltInCategory names or category names), group (BuiltInParameterGroup such as PG_DATA, PG_TEXT, PG_IDENTITY_DATA; default PG_DATA), optional guid, description, userModifiable, hideWhenNoValue. Reuses definitions already present in the shared parameter file. Always confirmed with a card.",
                ToolArgs.Schema(new JObject
                {
                    ["action"] = Enum("Operation", "bind", "unbind"),
                    ["sharedParametersFile"] = Str("Path to the shared parameters file (.txt); required for action=bind, created if missing"),
                    ["groupName"] = Str("Definition group in the shared parameter file (default RevitIntelligentChat)"),
                    ["parameters"] = Array(Object(new[]
                    {
                        P("name", Str("Shared parameter name")),
                        P("parameterType", Enum("Parameter data type", "Text", "Integer", "Number", "Length", "Area", "Volume", "Angle", "URL", "MultilineText", "YesNo", "PipeSize", "PipingSlope", "Mass", "MassPerUnitLength", "AreaForce", "Force", "HVACAirflow", "HVACVelocity", "HVACTemperature", "HVACPressure", "HVACPower", "ForcePerLength", "Moment", "Currency", "Image")),
                        P("binding", Enum("Binding scope", "instance", "type")),
                        P("categories", Strs("Categories to bind (BuiltInCategory names such as OST_PipeFitting, English or localized category names)")),
                        P("group", Str("BuiltInParameterGroup name (default PG_DATA)")),
                        P("guid", Str("Optional shared parameter GUID")),
                        P("description", Str("Optional description")),
                        P("userModifiable", Bool("Editable in the UI (default true)")),
                        P("hideWhenNoValue", Bool("Hide in the properties palette when it has no value (default false)")),
                    }, "name", "parameterType", "binding", "categories"), "Parameters to define and bind"),
                    ["names"] = Strs("Parameter names to unbind (action=unbind)"),
                    ["dryRun"] = Bool("Show the plan without changing the model"),
                }, "action"),
                async (args, ct) =>
                {
                    var copy = (JObject)args.DeepClone();
                    var action = args["action"] != null ? args["action"].ToString().Trim().ToLowerInvariant() : "";
                    if (action.Length == 0)
                        throw new ToolFailure("Argument \"action\" is not specified.");
                    if (action != "bind" && action != "unbind")
                        throw new ToolFailure("action must be bind or unbind.");
                    if (action == "bind")
                    {
                        var file = copy["sharedParametersFile"] != null && copy["sharedParametersFile"].Type != JTokenType.Null ? copy["sharedParametersFile"].ToString() : null;
                        if (string.IsNullOrWhiteSpace(file))
                            throw new ToolFailure("sharedParametersFile is required for action=bind.");
                        copy["sharedParametersFile"] = await AuthorizeWriteFileAsync(file, ct).ConfigureAwait(false);
                    }
                    return await WriteAsync("manage_project_parameters", copy, ct, ToolArgs.Bool(args, "dryRun")).ConfigureAwait(false);
                });
        }
    }
}
