using System.Collections.Generic;
using Newtonsoft.Json.Linq;

namespace RevitIntelligentChat.Core.Revit
{
    /// <summary>Короткие конструкторы JSON-схем аргументов инструментов Revit.</summary>
    internal static class RevitSchema
    {
        public static JObject Str(string description) => new JObject { ["type"] = "string", ["description"] = description };
        public static JObject Int(string description) => new JObject { ["type"] = "integer", ["description"] = description };
        public static JObject Num(string description) => new JObject { ["type"] = "number", ["description"] = description };
        public static JObject Bool(string description) => new JObject { ["type"] = "boolean", ["description"] = description };
        public static JObject Obj(string description) => new JObject { ["type"] = "object", ["description"] = description };
        public static JObject Enum(string description, params string[] values) => new JObject
        {
            ["type"] = "string",
            ["description"] = description + " (" + string.Join("|", values) + ")",
            ["enum"] = new JArray(values),
        };

        public static JObject Array(JObject items, string description) => new JObject
        {
            ["type"] = "array",
            ["items"] = items,
            ["description"] = description,
        };

        public static JObject Ids(string description) => Array(Int("ElementId"), description);
        public static JObject Strs(string description) => Array(Str("Значение"), description);

        public static JObject Point(string description) => new JObject
        {
            ["type"] = "object",
            ["description"] = description + " в миллиметрах: {x, y, z}; z можно не указывать (0)",
            ["properties"] = new JObject { ["x"] = Num("X, мм"), ["y"] = Num("Y, мм"), ["z"] = Num("Z, мм") },
            ["required"] = new JArray("x", "y"),
        };

        public static JObject Vector(string description) => new JObject
        {
            ["type"] = "object",
            ["description"] = description + " в миллиметрах: {x, y, z}",
            ["properties"] = new JObject { ["x"] = Num("X, мм"), ["y"] = Num("Y, мм"), ["z"] = Num("Z, мм") },
            ["required"] = new JArray("x", "y"),
        };

        public static JObject Points(string description) => Array(Point("Точка"), description);

        public static JObject Object(IEnumerable<KeyValuePair<string, JObject>> properties, params string[] required)
        {
            var props = new JObject();
            foreach (var pair in properties)
                props[pair.Key] = pair.Value;
            return new JObject
            {
                ["type"] = "object",
                ["properties"] = props,
                ["required"] = new JArray(required ?? new string[0]),
            };
        }

        public static KeyValuePair<string, JObject> P(string name, JObject schema) => new KeyValuePair<string, JObject>(name, schema);
    }
}
