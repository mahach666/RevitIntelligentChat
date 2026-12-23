using System;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using NetIntelligentChat.Core.Tools;

namespace RevitIntelligentChat.Core.Revit
{
    public static class SheetDrawingRules
    {
        public static JArray ValidateItems(JObject args)
        {
            if (!(args["items"] is JArray items) || items.Count == 0 || items.Count > 100)
                throw new ToolFailure("Specify between 1 and 100 sheet items.");
            var ids = new HashSet<long>();
            var result = new JArray();
            foreach (var raw in items)
            {
                if (!(raw is JObject item) || item["itemId"]?.Type != JTokenType.Integer)
                    throw new ToolFailure("Each item requires integer itemId and point.");
                var id = (long)item["itemId"];
                if (!ids.Add(id)) throw new ToolFailure("Duplicate itemId: " + id);
                var point = item["point"];
                JToken x, y, z;
                if (point is JObject obj) { x = obj["x"]; y = obj["y"]; z = obj["z"]; }
                else if (point is JArray arr && (arr.Count == 2 || arr.Count == 3))
                { x = arr[0]; y = arr[1]; z = arr.Count == 3 ? arr[2] : null; }
                else throw new ToolFailure("Point requires two coordinates in mm.");
                var px = Coordinate(x);
                var py = Coordinate(y);
                if (z != null && Coordinate(z) != 0) throw new ToolFailure("A sheet point must have z=0.");
                result.Add(new JObject { ["itemId"] = id, ["point"] = new JObject { ["x"] = px, ["y"] = py } });
            }
            return result;
        }

        private static double Coordinate(JToken value)
        {
            if (value == null || (value.Type != JTokenType.Integer && value.Type != JTokenType.Float))
                throw new ToolFailure("Point coordinates must be finite numbers.");
            var n = (double)value;
            if (double.IsNaN(n) || double.IsInfinity(n)) throw new ToolFailure("Point coordinates must be finite numbers.");
            return n;
        }

        public static bool ValidateOverride(JObject args)
        {
            var reset = args["reset"]?.Type == JTokenType.Boolean && (bool)args["reset"];
            var hasChange = false;
            foreach (var key in new[] { "color", "transparency", "halftone" })
                hasChange |= args[key] != null && args[key].Type != JTokenType.Null;
            if (reset == hasChange)
                throw new ToolFailure("Pass either reset=true or one or more of color, transparency and halftone.");
            if (args["transparency"] != null && args["transparency"].Type != JTokenType.Null &&
                (args["transparency"].Type != JTokenType.Integer || (long)args["transparency"] < 0 || (long)args["transparency"] > 100))
                throw new ToolFailure("Transparency must be an integer from 0 to 100.");
            if (args["halftone"] != null && args["halftone"].Type != JTokenType.Null && args["halftone"].Type != JTokenType.Boolean)
                throw new ToolFailure("Halftone must be true or false.");
            return reset;
        }
    }
}
