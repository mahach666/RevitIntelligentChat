using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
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
            if (!IsAbsolutePath(path) || !string.Equals(Path.GetExtension(path), ".rfa", StringComparison.OrdinalIgnoreCase))
                throw new ToolFailure("Pass a full .rfa output path.");
            if (template != null && (!IsAbsolutePath(template) || !string.Equals(Path.GetExtension(template), ".rft", StringComparison.OrdinalIgnoreCase)))
                throw new ToolFailure("Pass a full .rft template path.");
            if (args["activate"] != null && args["activate"].Type != JTokenType.Boolean)
                throw new ToolFailure("activate must be a boolean.");
        }

        private static bool IsAbsolutePath(string path)
        {
            if (!RevitTemplatePaths.IsRooted(path)) return false;
            var backslash = (char)92;
            if (Path.DirectorySeparatorChar != backslash) return true;
            // Drive-relative and current-drive rooted paths are not fully qualified.
            return path.StartsWith(new string(backslash, 2), StringComparison.Ordinal)
                || (path.Length >= 3 && char.IsLetter(path[0]) && path[1] == ':'
                    && (path[2] == backslash || path[2] == '/'));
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
            Text(args, "document", false);
            if (!(args?["operations"] is JArray rows) || rows.Count == 0 || rows.Count > 100)
                throw new ToolFailure("Pass 1–100 family editor operations.");
            for (var i = 0; i < rows.Count; i++)
            {
                if (!(rows[i] is JObject op) || op["op"]?.Type != JTokenType.String || !Operations.Contains((string)op["op"]))
                    throw new ToolFailure("Unknown family editor operation at index " + (i + 1) + ".");
                ValidateOperation(op);
            }
            return rows;
        }

        private static void Keys(JObject obj, params string[] allowed)
        {
            foreach (var property in obj.Properties())
                if (!allowed.Contains(property.Name, StringComparer.Ordinal))
                    throw new ToolFailure("Unsupported family operation field: " + property.Name);
        }

        private static JArray List(JObject row, string key, JTokenType itemType)
        {
            if (!(row[key] is JArray items) || items.Count == 0 || items.Any(t => t.Type != itemType))
                throw new ToolFailure(key + " must be a non-empty array of " + itemType + " values.");
            return items;
        }

        private static void Flag(JObject row, string key, bool required = false)
        {
            if (row[key] == null && !required) return;
            if (row[key]?.Type != JTokenType.Boolean) throw new ToolFailure(key + " must be a boolean.");
        }

        private static void Number(JObject row, string key, bool required = true)
        {
            var token = row[key];
            if (token == null && !required) return;
            if (token == null || (token.Type != JTokenType.Integer && token.Type != JTokenType.Float)
                || double.IsNaN((double)token) || double.IsInfinity((double)token))
                throw new ToolFailure(key + " must be a finite number.");
        }

        private static void Bindings(JObject row, params string[] keys)
        {
            if (row["bindings"] == null) return;
            if (!(row["bindings"] is JObject bindings)) throw new ToolFailure("bindings must be an object.");
            Keys(bindings, keys);
            foreach (var binding in bindings.Properties()) Text(bindings, binding.Name, true);
        }

        private static void Choice(JObject obj, string key, bool required, params string[] choices)
        {
            var text = Text(obj, key, required);
            if (text != null && !choices.Contains(text, StringComparer.Ordinal))
                throw new ToolFailure("Unsupported " + key + ": " + text);
        }

        private static void ValidateOperation(JObject op)
        {
            switch ((string)op["op"])
            {
                case "category":
                    Keys(op, "op", "name"); Text(op, "name", true); break;
                case "remove_elements":
                    Keys(op, "op", "ids"); List(op, "ids", JTokenType.Integer); break;
                case "remove_types":
                    Keys(op, "op", "names"); List(op, "names", JTokenType.String); break;
                case "parameter":
                    Keys(op, "op", "name", "kind", "instance"); Text(op, "name", true);
                    Choice(op, "kind", true, "length", "yesNo", "integer", "number", "text", "material", "airFlow", "pressure");
                    Flag(op, "instance", true); break;
                case "formula":
                    Keys(op, "op", "name", "value"); Text(op, "name", true); Text(op, "value", true); break;
                case "type":
                    Keys(op, "op", "name", "values"); Text(op, "name", true);
                    if (op["values"] != null && !(op["values"] is JObject)) throw new ToolFailure("values must be an object.");
                    break;
                case "material":
                    Keys(op, "op", "name", "rgb"); Text(op, "name", true);
                    var rgb = List(op, "rgb", JTokenType.Integer);
                    if (rgb.Count != 3 || rgb.Any(v => (long)v < 0 || (long)v > 255))
                        throw new ToolFailure("rgb must have three integer components in 0-255.");
                    break;
                case "extrusion":
                    Keys(op, "op", "loops", "startMm", "endMm", "solid", "alias", "bindings");
                    Number(op, "startMm"); Number(op, "endMm"); Flag(op, "solid"); Text(op, "alias", false);
                    foreach (JObject loop in List(op, "loops", JTokenType.Object))
                    {
                        if (loop["diameterMm"] != null)
                        {
                            Keys(loop, "diameterMm", "center"); Number(loop, "diameterMm");
                            if (loop["center"] != null) Point(loop["center"]);
                        }
                        else
                        {
                            Keys(loop, "points"); foreach (var point in List(loop, "points", JTokenType.Object)) Point(point);
                        }
                    }
                    Bindings(op, "start", "end", "visible", "material"); break;
                case "duct_connector":
                    Keys(op, "op", "host", "system", "face", "direction", "presetFlow", "radiusMm", "diameterMm", "bindings");
                    if (op["host"]?.Type != JTokenType.Integer) Text(op, "host", true);
                    Choice(op, "system", true, "supply", "return", "exhaust");
                    Choice(op, "face", false, "top", "bottom");
                    Choice(op, "direction", false, "in", "out", "bidirectional");
                    Flag(op, "presetFlow"); Number(op, "radiusMm", false);
                    Number(op, "diameterMm", false);
                    Bindings(op, "radius", "diameter", "flow", "pressureDrop");
                    if (op["radiusMm"] != null && op["diameterMm"] != null)
                        throw new ToolFailure("Specify only radiusMm or diameterMm.");
                    if (op["bindings"]?["radius"] != null && op["bindings"]?["diameter"] != null)
                        throw new ToolFailure("Bind either radius or diameter, not both.");
                    if ((op["radiusMm"] != null || op["diameterMm"] != null)
                        && (op["bindings"]?["radius"] != null || op["bindings"]?["diameter"] != null))
                        throw new ToolFailure("Choose a fixed round connector size or a size binding, not both.");
                    foreach (var key in new[] { "radiusMm", "diameterMm" })
                        if (op[key] != null && (double)op[key] <= 0)
                            throw new ToolFailure(key + " must be positive.");
                    break;
            }
        }

        private static void Point(JToken token)
        {
            if (!(token is JObject point)) throw new ToolFailure("A profile point must be an object.");
            Keys(point, "x", "y", "z"); Number(point, "x"); Number(point, "y"); Number(point, "z", false);
        }
    }

    // Conservative session-wide revision. DocumentChanged covers commits, undo and redo;
    // rejecting an unrelated document change is safer than applying a stale destructive plan.
    internal sealed class FamilyEditRevision
    {
        private long _revision;
        private int _enabled;
        internal void Start() { Interlocked.Increment(ref _revision); Volatile.Write(ref _enabled, 1); }
        internal void Stop() { Volatile.Write(ref _enabled, 0); Interlocked.Increment(ref _revision); }
        internal void MarkChanged() => Interlocked.Increment(ref _revision);
        internal long Capture()
        {
            if (Volatile.Read(ref _enabled) == 0)
                throw new ToolFailure("Family editing is unavailable because the change monitor is not active.");
            return Interlocked.Read(ref _revision);
        }

        internal void RequireUnchanged(long expected)
        {
            if (Capture() != expected)
                throw new ToolFailure("A Revit document changed after the family plan was prepared. Preview again.");
        }
    }
}