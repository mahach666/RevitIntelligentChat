using System;
using Newtonsoft.Json.Linq;
using NetIntelligentChat.Core.Tools;

namespace RevitIntelligentChat.Core.Revit
{
    public static class DuctRunRules
    {
        public static JObject Dimensions(JObject item, bool round)
        {
            var sizes = new JObject();
            foreach (var name in new[] { "diameter", "width", "height" })
            {
                var token = item[name];
                if (token == null || token.Type == JTokenType.Null) continue;
                if (token.Type != JTokenType.Integer && token.Type != JTokenType.Float)
                    throw new ToolFailure(name + " must be a finite positive number in mm.");
                double value = (double)token;
                if (double.IsNaN(value) || double.IsInfinity(value) || value <= 0)
                    throw new ToolFailure(name + " must be a finite positive number in mm.");
                sizes[name] = value;
            }
            if (sizes["diameter"] != null && (sizes["width"] != null || sizes["height"] != null))
                throw new ToolFailure("Specify duct diameter or width/height, not both.");
            if (sizes["diameter"] != null && !round)
                throw new ToolFailure("Diameter requires a round duct type.");
            if (round && (sizes["width"] != null || sizes["height"] != null))
                throw new ToolFailure("Round ducts require diameter, not width/height.");
            return sizes;
        }

        public static bool Matches(double expectedMm, double actualMm) =>
            !double.IsNaN(actualMm) && !double.IsInfinity(actualMm) &&
            Math.Abs(expectedMm - actualMm) <= 0.0003048; // 1e-6 internal feet

        public static JObject VerifyReadback(JObject sizes, Func<string, double?> read)
        {
            var result = new JObject();
            foreach (var size in sizes.Properties())
            {
                var actual = read(size.Name);
                if (!actual.HasValue || !Matches((double)size.Value, actual.Value))
                    throw new ToolFailure("Revit did not retain requested duct " + size.Name + ".");
                result[size.Name] = actual.Value;
            }
            return result;
        }

        public static JObject Direction(double x, double y, double z) =>
            new JObject { ["x"] = Math.Round(x, 6), ["y"] = Math.Round(y, 6), ["z"] = Math.Round(z, 6) };
    }
}
