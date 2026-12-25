using System;
using System.Collections.Generic;
using System.Linq;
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

        // Raw mm values are stored in the approval payload, without PointJson display rounding.
        public static void EnsureOriginalPosition(JObject before, double x, double y, double z)
        {
            if (before == null) throw new ToolFailure("Missing original sheet item position; preview again.");
            var dx = Coordinate(before["x"]) - x;
            var dy = Coordinate(before["y"]) - y;
            var dz = Coordinate(before["z"]) - z;
            const double toleranceMm = 0.0003048; // one millionth of a foot, matching apply read-back
            var distanceSquared = dx * dx + dy * dy + dz * dz;
            if (double.IsNaN(distanceSquared) || distanceSquared > toleranceMm * toleranceMm)
                throw new ToolFailure("Sheet item position changed after preview; preview again.");
        }

        // Revit owns the viewport Z coordinate; only its sheet X/Y can be requested.
        // For schedules retain full point verification.
        public static void EnsureRequestedPosition(double dx, double dy, double dz, bool viewport)
        {
            const double tolerance = 1e-6; // internal feet
            var distanceSquared = dx * dx + dy * dy + (viewport ? 0 : dz * dz);
            if (double.IsNaN(distanceSquared) || distanceSquared > tolerance * tolerance)
                throw new ToolFailure("Revit did not place the item at the requested point.");
        }

        // Recover only from item errors when the subtransaction was conclusively rolled back.
        // Start/commit/rollback failures and fatal document errors escape to the outer transaction.
        public static bool TryMove<T>(
            Func<bool> start, Func<T> move, Func<bool> rollback, Func<bool> commit,
            Func<Exception, bool> isItemError, out T actual, out string problem)
        {
            actual = default(T);
            problem = null;
            if (!start()) throw new ToolFailure("Revit could not start the sheet move subtransaction.");
            try
            {
                actual = move();
            }
            catch (Exception ex) when (isItemError(ex))
            {
                if (!rollback()) throw new ToolFailure("Revit could not roll back the failed sheet move.");
                problem = ex.Message;
                return false;
            }
            if (!commit()) throw new ToolFailure("Revit did not commit the sheet move subtransaction.");
            return true;
        }

        /// <summary>
        /// First free place for a box on a sheet, searched from the top-left corner to the right and then down.
        /// Returns { left, top }, or null when there is none. Occupied boxes are { left, bottom, right, top }.
        /// </summary>
        public static double[] FindFreeTopLeft(double minX, double minY, double maxX, double maxY,
            double width, double height, double step, ICollection<double[]> occupied)
        {
            for (var top = maxY; top - height >= minY - 1e-9; top -= step)
                for (var left = minX; left + width <= maxX + 1e-9; left += step)
                    if (!occupied.Any(box => Math.Min(left + width, box[2]) - Math.Max(left, box[0]) > 1e-6
                        && Math.Min(top, box[3]) - Math.Max(top - height, box[1]) > 1e-6))
                        return new[] { left, top };
            return null;
        }

        /// <summary>A <c>#RRGGBB</c> colour for a card line. Decimal digits alone are an element id there, so such a colour gets its alpha: <c>#FF000000</c>.</summary>
        public static string CardColor(string hex) =>
            hex.Skip(1).All(c => c >= '0' && c <= '9') ? "#FF" + hex.Substring(1) : hex;

        public static string OverrideValueText(JToken value) =>
            value == null || value.Type == JTokenType.Null ? "unchanged" : value.ToString();

        public static bool ValidateOverride(JObject args)
        {
            var reset = args["reset"]?.Type == JTokenType.Boolean && (bool)args["reset"];
            var hasChange = false;
            foreach (var key in new[] { "color", "transparency", "halftone" })
                hasChange |= args[key] != null && args[key].Type != JTokenType.Null;
            if (reset == hasChange)
                throw new ToolFailure("Pass either reset=true or one or more of color, transparency and halftone.");
            var transparency = args["transparency"];
            if (transparency != null && transparency.Type != JTokenType.Null)
            {
                // JSON writers may emit an integral number as 50.0.
                if (transparency.Type != JTokenType.Integer && transparency.Type != JTokenType.Float)
                    throw new ToolFailure("Transparency must be an integer from 0 to 100.");
                var value = (double)transparency;
                if (double.IsNaN(value) || value < 0 || value > 100 || value != Math.Truncate(value))
                    throw new ToolFailure("Transparency must be an integer from 0 to 100.");
            }
            if (args["halftone"] != null && args["halftone"].Type != JTokenType.Null && args["halftone"].Type != JTokenType.Boolean)
                throw new ToolFailure("Halftone must be true or false.");
            return reset;
        }
    }
}
