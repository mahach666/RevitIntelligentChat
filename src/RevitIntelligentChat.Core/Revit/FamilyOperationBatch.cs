using System;
using System.Collections.Generic;
using System.IO;
using NetIntelligentChat.Core.Tools;
using Newtonsoft.Json.Linq;

namespace RevitIntelligentChat.Core.Revit
{
    internal static class FamilyOperationBatch
    {
        private static readonly HashSet<string> Operations = new HashSet<string>(StringComparer.Ordinal)
        {
            "category", "remove_elements", "remove_types", "parameter", "formula", "type", "material", "extrusion", "duct_connector",
        };

        internal static void ValidateCreate(JObject args)
        {
            var path = Text(args, "path", true);
            var template = Text(args, "template", false);
            var source = Text(args, "sourceFamily", false);
            if ((template == null) == (source == null))
                throw new ToolFailure("Pass exactly one of template or sourceFamily.");
            if (!RevitTemplatePaths.IsRooted(path) || !string.Equals(Path.GetExtension(path), ".rfa", StringComparison.OrdinalIgnoreCase))
                throw new ToolFailure("Pass a full .rfa output path.");
            if (template != null && (!RevitTemplatePaths.IsRooted(template) || !string.Equals(Path.GetExtension(template), ".rft", StringComparison.OrdinalIgnoreCase)))
                throw new ToolFailure("Pass a full .rft template path.");
            if (args["activate"] != null && args["activate"].Type != JTokenType.Boolean)
                throw new ToolFailure("activate must be a boolean.");
        }

        private static string Text(JObject args, string key, bool required)
        {
            var token = args?[key];
            if (token == null && !required) return null;
            if (token?.Type != JTokenType.String || string.IsNullOrWhiteSpace((string)token))
                throw new ToolFailure(key + " must be a non-empty string.");
            return (string)token;
        }

        internal static JArray Validate(JObject args)
        {
            if (!(args?["operations"] is JArray rows) || rows.Count == 0 || rows.Count > 100)
                throw new ToolFailure("Pass 1–100 family editor operations.");
            for (var i = 0; i < rows.Count; i++)
            {
                if (!(rows[i] is JObject op) || op["op"]?.Type != JTokenType.String || !Operations.Contains((string)op["op"]))
                    throw new ToolFailure("Unknown family editor operation at index " + (i + 1) + ".");
            }
            return rows;
        }
    }
}