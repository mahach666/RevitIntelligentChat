using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Autodesk.Revit.ApplicationServices;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Architecture;
using Newtonsoft.Json.Linq;
using NetIntelligentChat.Core.Tools;
using RevitIntelligentChat.Core.Revit;

namespace RevitIntelligentChat.Plugin.Revit
{
    /// <summary>Shared gateway helpers: units, argument parsing, categories, parameters, element names.</summary>
    internal static class RevitHelpers
    {
        public const double MmPerFoot = 304.8;
        private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

        // ---- units and JSON ----

        public static double ToMm(double feet) => feet * MmPerFoot;
        public static double FromMm(double mm) => mm / MmPerFoot;
        public static double Round(double value, int digits = 3) => Math.Round(value, digits, MidpointRounding.AwayFromZero);

        public static XYZ ToXyz(JToken token, double defaultZ = 0)
        {
            if (token == null || token.Type == JTokenType.Null)
                throw new ToolFailure("Point is not specified (an {x, y, z} object in mm is required).");
            if (token is JArray arr)
            {
                if (arr.Count < 2)
                    throw new ToolFailure("Point must contain x and y (in mm).");
                var z0 = arr.Count > 2 ? arr[2].Value<double>() : defaultZ;
                return new XYZ(FromMm(arr[0].Value<double>()), FromMm(arr[1].Value<double>()), FromMm(z0));
            }
            var x = token["x"] != null ? token["x"].Value<double>() : double.NaN;
            var y = token["y"] != null ? token["y"].Value<double>() : double.NaN;
            if (double.IsNaN(x) || double.IsNaN(y))
                throw new ToolFailure("Point must contain x and y (in mm).");
            var z = token["z"] != null && token["z"].Type != JTokenType.Null ? token["z"].Value<double>() : defaultZ;
            return new XYZ(FromMm(x), FromMm(y), FromMm(z));
        }

        public static XYZ ToVector(JToken token)
        {
            var p = ToXyz(token, 0);
            return new XYZ(p.X, p.Y, p.Z);
        }

        public static bool TryToXyz(JToken token, out XYZ xyz)
        {
            xyz = null;
            if (token == null || token.Type == JTokenType.Null)
                return false;
            try
            {
                xyz = ToXyz(token, 0);
                return true;
            }
            catch (Exception ex) when (ex is ToolFailure || ex is FormatException || ex is InvalidCastException || ex is Newtonsoft.Json.JsonException)
            {
                return false;
            }
        }

        public static JObject PointJson(XYZ p)
        {
            if (p == null)
                return null;
            return new JObject { ["x"] = Round(ToMm(p.X)), ["y"] = Round(ToMm(p.Y)), ["z"] = Round(ToMm(p.Z)) };
        }

        // ---- arguments ----

        public static JObject Args(JObject args) => args ?? new JObject();

        public static string OptStr(JObject args, string name)
        {
            var token = args?[name];
            if (token == null || token.Type == JTokenType.Null)
                return null;
            return token.Type == JTokenType.String ? (string)token : token.ToString(Newtonsoft.Json.Formatting.None);
        }

        public static string Str(JObject args, string name, string fallback = null)
        {
            var value = OptStr(args, name);
            if (string.IsNullOrWhiteSpace(value))
                return fallback;
            return value.Trim();
        }

        public static string RequiredStr(JObject args, string name)
        {
            var value = Str(args, name);
            if (string.IsNullOrWhiteSpace(value))
                throw new ToolFailure("Argument \"" + name + "\" is not specified.");
            return value;
        }

        public static bool Bool(JObject args, string name, bool fallback = false)
        {
            var token = args?[name];
            if (token == null || token.Type == JTokenType.Null)
                return fallback;
            if (token.Type == JTokenType.Boolean)
                return (bool)token;
            var text = token.ToString();
            if (string.Equals(text, "true", StringComparison.OrdinalIgnoreCase) || text == "1" || text == "да")
                return true;
            if (string.Equals(text, "false", StringComparison.OrdinalIgnoreCase) || text == "0" || text == "нет")
                return false;
            return fallback;
        }

        public static int Int(JObject args, string name, int fallback)
        {
            var token = args?[name];
            if (token == null || token.Type == JTokenType.Null)
                return fallback;
            if (token.Type == JTokenType.Integer || token.Type == JTokenType.Float)
                return (int)Math.Round(token.Value<double>());
            int parsed;
            if (int.TryParse(token.ToString(), NumberStyles.Integer, Invariant, out parsed))
                return parsed;
            throw new ToolFailure("Argument \"" + name + "\" must be an integer.");
        }

        public static int? OptInt(JObject args, string name)
        {
            var token = args?[name];
            if (token == null || token.Type == JTokenType.Null || (token.Type == JTokenType.String && string.IsNullOrWhiteSpace((string)token)))
                return null;
            return Int(args, name, 0);
        }

        public static long? OptLong(JObject args, string name)
        {
            var token = args?[name];
            if (token == null || token.Type == JTokenType.Null || (token.Type == JTokenType.String && string.IsNullOrWhiteSpace((string)token)))
                return null;
            return ToLong(token, name);
        }

        public static double? OptNum(JObject args, string name)
        {
            var token = args?[name];
            if (token == null || token.Type == JTokenType.Null || (token.Type == JTokenType.String && string.IsNullOrWhiteSpace((string)token)))
                return null;
            if (token.Type == JTokenType.Integer || token.Type == JTokenType.Float)
                return token.Value<double>();
            double parsed;
            if (double.TryParse(token.ToString().Replace(',', '.'), NumberStyles.Float, Invariant, out parsed))
                return parsed;
            throw new ToolFailure("Argument \"" + name + "\" must be a number.");
        }

        public static double Num(JObject args, string name, double fallback) => OptNum(args, name) ?? fallback;

        public static long ToLong(JToken token, string name = null)
        {
            if (token == null || token.Type == JTokenType.Null)
                throw new ToolFailure("Missing" + (name == null ? " identifier" : " argument \"" + name + "\"") + ".");
            if (token.Type == JTokenType.Integer)
                return (long)token;
            long parsed;
            if (long.TryParse(token.ToString().Trim(), NumberStyles.Integer, Invariant, out parsed))
                return parsed;
            throw new ToolFailure("Value" + (name == null ? "" : " \"" + name + "\"") + " must be an integer (ElementId), not \"" + token + "\".");
        }

        public static List<long> Ids(JObject args, string name = "elementIds")
        {
            var result = new List<long>();
            var token = args?[name];
            if (token == null || token.Type == JTokenType.Null)
                return result;
            if (token.Type == JTokenType.Array)
            {
                foreach (var item in (JArray)token)
                {
                    if (item == null || item.Type == JTokenType.Null)
                        continue;
                    var id = ToLong(item, name);
                    if (!result.Contains(id))
                        result.Add(id);
                }
                return result;
            }
            if (token.Type == JTokenType.String)
            {
                foreach (var part in ((string)token).Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    long id;
                    if (!long.TryParse(part.Trim(), NumberStyles.Integer, Invariant, out id))
                        throw new ToolFailure("Argument \"" + name + "\" contains a non-numeric value: \"" + part + "\".");
                    if (!result.Contains(id))
                        result.Add(id);
                }
                return result;
            }
            result.Add(ToLong(token, name));
            return result;
        }

        public static List<string> Strings(JObject args, string name)
        {
            var result = new List<string>();
            var token = args?[name];
            if (token == null || token.Type == JTokenType.Null)
                return result;
            if (token.Type == JTokenType.Array)
            {
                foreach (var item in (JArray)token)
                {
                    if (item == null || item.Type == JTokenType.Null)
                        continue;
                    var text = item.Type == JTokenType.String ? (string)item : item.ToString(Newtonsoft.Json.Formatting.None);
                    if (!string.IsNullOrWhiteSpace(text))
                        result.Add(text.Trim());
                }
                return result;
            }
            if (token.Type == JTokenType.String)
            {
                foreach (var part in ((string)token).Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    if (!string.IsNullOrWhiteSpace(part))
                        result.Add(part.Trim());
                }
                return result;
            }
            var single = token.ToString();
            if (!string.IsNullOrWhiteSpace(single))
                result.Add(single.Trim());
            return result;
        }

        public static IEnumerable<JObject> Objects(JObject args, string name)
        {
            var token = args?[name];
            if (token == null || token.Type == JTokenType.Null)
                yield break;
            if (token is JArray array)
            {
                foreach (var item in array)
                {
                    if (item is JObject obj)
                        yield return obj;
                    else
                        throw new ToolFailure("Argument \"" + name + "\" must be an array of objects.");
                }
                yield break;
            }
            if (token is JObject single)
            {
                yield return single;
                yield break;
            }
            throw new ToolFailure("Argument \"" + name + "\" must be an array of objects.");
        }

        // ---- ElementId ----

        public static long IdValue(ElementId id)
        {
            if (id == null || id == ElementId.InvalidElementId)
                return -1;
#if REVIT2024_OR_LATER
            return id.Value;
#else
            return id.IntegerValue;
#endif
        }

        public static ElementId MakeId(long value)
        {
#if REVIT2024_OR_LATER
            return new ElementId(value);
#else
            if (value > int.MaxValue || value < int.MinValue)
                throw new ToolFailure("ElementId " + value + " is outside the range supported by this Revit version.");
            return new ElementId((int)value);
#endif
        }

        public static Element GetElement(Document doc, long id, bool required = true)
        {
            var element = id < 0 ? null : doc.GetElement(MakeId(id));
            if (element == null && required)
                throw new ToolFailure("Element with id " + id + " was not found in the active model.");
            return element;
        }

        public static Element GetElement(Document doc, ElementId id, bool required = false) =>
            id == null || id == ElementId.InvalidElementId ? null : GetElement(doc, IdValue(id), required);

        // ---- categories ----

        private static readonly Dictionary<string, BuiltInCategory> CategoryAliases = new Dictionary<string, BuiltInCategory>(StringComparer.OrdinalIgnoreCase)
        {
            ["walls"] = BuiltInCategory.OST_Walls, ["wall"] = BuiltInCategory.OST_Walls, ["стены"] = BuiltInCategory.OST_Walls, ["стена"] = BuiltInCategory.OST_Walls,
            ["doors"] = BuiltInCategory.OST_Doors, ["door"] = BuiltInCategory.OST_Doors, ["двери"] = BuiltInCategory.OST_Doors, ["дверь"] = BuiltInCategory.OST_Doors,
            ["windows"] = BuiltInCategory.OST_Windows, ["window"] = BuiltInCategory.OST_Windows, ["окна"] = BuiltInCategory.OST_Windows, ["окно"] = BuiltInCategory.OST_Windows,
            ["floors"] = BuiltInCategory.OST_Floors, ["floor"] = BuiltInCategory.OST_Floors, ["перекрытия"] = BuiltInCategory.OST_Floors, ["полы"] = BuiltInCategory.OST_Floors,
            ["ceilings"] = BuiltInCategory.OST_Ceilings, ["ceiling"] = BuiltInCategory.OST_Ceilings, ["потолки"] = BuiltInCategory.OST_Ceilings,
            ["roofs"] = BuiltInCategory.OST_Roofs, ["roof"] = BuiltInCategory.OST_Roofs, ["крыши"] = BuiltInCategory.OST_Roofs, ["кровля"] = BuiltInCategory.OST_Roofs,
            ["rooms"] = BuiltInCategory.OST_Rooms, ["room"] = BuiltInCategory.OST_Rooms, ["помещения"] = BuiltInCategory.OST_Rooms, ["помещение"] = BuiltInCategory.OST_Rooms,
            ["areas"] = BuiltInCategory.OST_Areas, ["area"] = BuiltInCategory.OST_Areas, ["зоны"] = BuiltInCategory.OST_Areas,
            ["spaces"] = BuiltInCategory.OST_MEPSpaces, ["space"] = BuiltInCategory.OST_MEPSpaces, ["пространства"] = BuiltInCategory.OST_MEPSpaces,
            ["furniture"] = BuiltInCategory.OST_Furniture, ["мебель"] = BuiltInCategory.OST_Furniture,
            ["columns"] = BuiltInCategory.OST_Columns, ["колонны"] = BuiltInCategory.OST_Columns,
            ["structural columns"] = BuiltInCategory.OST_StructuralColumns, ["несущие колонны"] = BuiltInCategory.OST_StructuralColumns,
            ["structural framing"] = BuiltInCategory.OST_StructuralFraming, ["beams"] = BuiltInCategory.OST_StructuralFraming, ["балки"] = BuiltInCategory.OST_StructuralFraming,
            ["structural foundation"] = BuiltInCategory.OST_StructuralFoundation, ["foundations"] = BuiltInCategory.OST_StructuralFoundation, ["фундаменты"] = BuiltInCategory.OST_StructuralFoundation,
            ["levels"] = BuiltInCategory.OST_Levels, ["level"] = BuiltInCategory.OST_Levels, ["уровни"] = BuiltInCategory.OST_Levels, ["уровень"] = BuiltInCategory.OST_Levels,
            ["grids"] = BuiltInCategory.OST_Grids, ["grid"] = BuiltInCategory.OST_Grids, ["оси"] = BuiltInCategory.OST_Grids, ["ось"] = BuiltInCategory.OST_Grids,
            ["pipes"] = BuiltInCategory.OST_PipeCurves, ["трубы"] = BuiltInCategory.OST_PipeCurves,
            ["ducts"] = BuiltInCategory.OST_DuctCurves, ["воздуховоды"] = BuiltInCategory.OST_DuctCurves,
            ["conduits"] = BuiltInCategory.OST_Conduit, ["лотки"] = BuiltInCategory.OST_Conduit,
            ["cable trays"] = BuiltInCategory.OST_CableTray, ["кабельные лотки"] = BuiltInCategory.OST_CableTray,
            ["generic models"] = BuiltInCategory.OST_GenericModel, ["обобщенные модели"] = BuiltInCategory.OST_GenericModel, ["обобщённые модели"] = BuiltInCategory.OST_GenericModel,
            ["rooms tags"] = BuiltInCategory.OST_RoomTags, ["room tags"] = BuiltInCategory.OST_RoomTags, ["марки помещений"] = BuiltInCategory.OST_RoomTags,
            ["title blocks"] = BuiltInCategory.OST_TitleBlocks, ["основные надписи"] = BuiltInCategory.OST_TitleBlocks,
            ["sheets"] = BuiltInCategory.OST_Sheets, ["листы"] = BuiltInCategory.OST_Sheets,
            ["views"] = BuiltInCategory.OST_Views, ["виды"] = BuiltInCategory.OST_Views,
            ["materials"] = BuiltInCategory.OST_Materials, ["материалы"] = BuiltInCategory.OST_Materials,
            ["import instances"] = BuiltInCategory.OST_ImportObjectStyles, ["импорт cad"] = BuiltInCategory.OST_ImportObjectStyles,
            ["rvt links"] = BuiltInCategory.OST_RvtLinks, ["связи revit"] = BuiltInCategory.OST_RvtLinks,
        };

        private static readonly object LabelGate = new object();
        private static Dictionary<string, BuiltInCategory> _englishCategoryLabels;

        private static Dictionary<string, BuiltInCategory> EnglishCategoryLabels()
        {
            lock (LabelGate)
            {
                if (_englishCategoryLabels != null)
                    return _englishCategoryLabels;
                var map = new Dictionary<string, BuiltInCategory>(StringComparer.OrdinalIgnoreCase);
                var english = typeof(LabelUtils).GetMethod("GetLabelFor", new[] { typeof(BuiltInCategory), typeof(LanguageType) });
                foreach (BuiltInCategory value in Enum.GetValues(typeof(BuiltInCategory)))
                {
                    try
                    {
                        string label = null;
                        if (english != null)
                            label = english.Invoke(null, new object[] { value, LanguageType.English_USA }) as string;
                        else
                            label = LabelUtils.GetLabelFor(value);
                        if (!string.IsNullOrWhiteSpace(label) && !map.ContainsKey(label))
                            map[label] = value;
                    }
                    catch (Exception)
                    {
                        // some values have no label — skip them
                    }
                }
                _englishCategoryLabels = map;
                return map;
            }
        }

        public static bool TryResolveCategory(Document doc, string text, out BuiltInCategory category)
        {
            category = default(BuiltInCategory);
            if (string.IsNullOrWhiteSpace(text))
                return false;
            var name = text.Trim();
            if (Enum.TryParse(name, true, out category))
                return true;
            if (CategoryAliases.TryGetValue(name, out category))
                return true;
            if (EnglishCategoryLabels().TryGetValue(name, out category))
                return true;
            if (doc != null)
            {
                try
                {
                    foreach (Category cat in doc.Settings.Categories)
                    {
                        if (cat == null)
                            continue;
                        if (string.Equals(cat.Name, name, StringComparison.OrdinalIgnoreCase))
                        {
                            category = (BuiltInCategory)IdValue(cat.Id);
                            return true;
                        }
                    }
                }
                catch (Exception)
                {
                    // enumerating document categories may have failed — return false
                }
            }
            return false;
        }

        public static BuiltInCategory ResolveCategory(Document doc, string text)
        {
            BuiltInCategory category;
            if (!TryResolveCategory(doc, text, out category))
                throw new ToolFailure("Category \"" + text + "\" was not found. Specify a BuiltInCategory (for example OST_Walls), an English or localized name; list_categories shows the available ones.");
            return category;
        }

        public static List<BuiltInCategory> ResolveCategories(Document doc, IEnumerable<string> names)
        {
            var result = new List<BuiltInCategory>();
            if (names == null)
                return result;
            foreach (var name in names)
            {
                var bic = ResolveCategory(doc, name);
                if (!result.Contains(bic))
                    result.Add(bic);
            }
            return result;
        }

        public static ElementId CategoryId(Document doc, BuiltInCategory bic)
        {
            try
            {
                var cat = Category.GetCategory(doc, bic);
                return cat?.Id ?? ElementId.InvalidElementId;
            }
            catch (Exception)
            {
                return ElementId.InvalidElementId;
            }
        }

        public static string CategoryName(Element element)
        {
            try
            {
                return element?.Category?.Name ?? "";
            }
            catch (Exception)
            {
                return "";
            }
        }

        public static string BuiltInCategoryName(Element element)
        {
            try
            {
                var cat = element?.Category;
                if (cat == null)
                    return "";
                return ((BuiltInCategory)IdValue(cat.Id)).ToString();
            }
            catch (Exception)
            {
                return "";
            }
        }

        // ---- element names and descriptions ----

        public static string SafeElementName(Element element)
        {
            if (element == null)
                return "";
            try
            {
                if (element is ElementType et)
                    return et.Name ?? "";
                if (element is Room room)
                    return room.Name ?? "";
                if (element is ViewSheet sheet)
                    return sheet.Name ?? "";
                if (element is View view)
                    return view.Name ?? "";
                if (element is Level level)
                    return level.Name ?? "";
                if (element is Grid grid)
                    return grid.Name ?? "";
                return element.Name ?? "";
            }
            catch (Exception)
            {
                return "";
            }
        }

        public static ElementType TypeOf(Document doc, Element element)
        {
            if (element == null)
                return null;
            if (element is ElementType et)
                return et;
            try
            {
                var typeId = element.GetTypeId();
                return typeId == null || typeId == ElementId.InvalidElementId ? null : doc.GetElement(typeId) as ElementType;
            }
            catch (Exception)
            {
                return null;
            }
        }

        public static string TypeName(Document doc, Element element)
        {
            if (element == null)
                return "";
            if (element is ElementType et)
                return et.Name ?? "";
            var type = TypeOf(doc, element);
            return type?.Name ?? "";
        }

        public static string FamilyName(Document doc, Element element)
        {
            if (element == null)
                return "";
            try
            {
                if (element is FamilyInstance fi)
                    return fi.Symbol?.Family?.Name ?? "";
                var type = element as ElementType ?? TypeOf(doc, element);
                if (type is FamilySymbol fs)
                    return fs.Family?.Name ?? "";
            }
            catch (Exception)
            {
            }
            return "";
        }

        public static string LevelName(Document doc, Element element)
        {
            if (element == null)
                return "";
            try
            {
                if (element is Level level)
                    return level.Name ?? "";
                var levelId = element.LevelId;
                if (levelId != null && levelId != ElementId.InvalidElementId)
                {
                    var lvl = doc.GetElement(levelId) as Level;
                    if (lvl != null)
                        return lvl.Name ?? "";
                }
            }
            catch (Exception)
            {
            }
            return "";
        }

        public static string Mark(Element element)
        {
            if (element == null)
                return "";
            try
            {
                var p = element.get_Parameter(BuiltInParameter.ALL_MODEL_MARK);
                if (p != null)
                    return ParameterText(p) ?? "";
            }
            catch (Exception)
            {
            }
            return "";
        }

        public static string UniqueId(Element element) => element?.UniqueId ?? "";

        public static JObject BBoxJson(Document doc, Element element)
        {
            BoundingBoxXYZ box = null;
            try
            {
                box = element?.get_BoundingBox(null);
            }
            catch (Exception)
            {
            }
            if (box == null)
                return null;
            var min = box.Min;
            var max = box.Max;
            return new JObject
            {
                ["min"] = PointJson(min),
                ["max"] = PointJson(max),
                ["size"] = new JObject
                {
                    ["x"] = Round(ToMm(max.X - min.X)),
                    ["y"] = Round(ToMm(max.Y - min.Y)),
                    ["z"] = Round(ToMm(max.Z - min.Z)),
                },
            };
        }

        // ---- parameters ----

        public sealed class ParameterMatch
        {
            public Parameter Parameter;
            public Element Owner;
            public bool IsTypeParameter;
            public string Error;
        }

        private static readonly Dictionary<string, BuiltInParameter> ParameterAliases = new Dictionary<string, BuiltInParameter>(StringComparer.OrdinalIgnoreCase)
        {
            ["Mark"] = BuiltInParameter.ALL_MODEL_MARK, ["Марка"] = BuiltInParameter.ALL_MODEL_MARK,
            ["Comments"] = BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS, ["Комментарии"] = BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS,
            ["Type Comments"] = BuiltInParameter.ALL_MODEL_TYPE_COMMENTS, ["Комментарии типа"] = BuiltInParameter.ALL_MODEL_TYPE_COMMENTS,
            ["Description"] = BuiltInParameter.ALL_MODEL_DESCRIPTION, ["Описание"] = BuiltInParameter.ALL_MODEL_DESCRIPTION,
            ["Manufacturer"] = BuiltInParameter.ALL_MODEL_MANUFACTURER, ["Производитель"] = BuiltInParameter.ALL_MODEL_MANUFACTURER,
            ["Model"] = BuiltInParameter.ALL_MODEL_MODEL, ["Модель"] = BuiltInParameter.ALL_MODEL_MODEL,
            ["URL"] = BuiltInParameter.ALL_MODEL_URL, ["Ссылка"] = BuiltInParameter.ALL_MODEL_URL,
            ["Cost"] = BuiltInParameter.ALL_MODEL_COST, ["Стоимость"] = BuiltInParameter.ALL_MODEL_COST,
            ["Keynote"] = BuiltInParameter.KEYNOTE_PARAM, ["Примечание ключа"] = BuiltInParameter.KEYNOTE_PARAM,
        };

        public static ParameterMatch FindParameter(Document doc, Element element, string key)
        {
            var match = new ParameterMatch { Owner = element };
            if (element == null)
            {
                match.Error = "Element not found.";
                return match;
            }
            if (string.IsNullOrWhiteSpace(key))
            {
                match.Error = "Parameter name is not specified.";
                return match;
            }
            key = key.Trim();
            var type = TypeOf(doc, element);
            var owners = new List<Tuple<Element, bool>>();
            if (element is ElementType)
                owners.Add(Tuple.Create((Element)element, false));
            else
            {
                owners.Add(Tuple.Create((Element)element, false));
                if (type != null && type.Id != element.Id)
                    owners.Add(Tuple.Create((Element)type, true));
            }

            BuiltInParameter bip;
            if (ParameterAliases.TryGetValue(key, out bip) || Enum.TryParse(key, true, out bip))
            {
                foreach (var pair in owners)
                {
                    Parameter p = null;
                    try
                    {
                        p = pair.Item1.get_Parameter(bip);
                    }
                    catch (Exception)
                    {
                    }
                    if (p != null)
                    {
                        match.Parameter = p;
                        match.Owner = pair.Item1;
                        match.IsTypeParameter = pair.Item2;
                        return match;
                    }
                }
            }

            Guid guid;
            if (Guid.TryParse(key, out guid) && guid != Guid.Empty)
            {
                foreach (var pair in owners)
                {
                    foreach (Parameter p in pair.Item1.Parameters)
                    {
                        if (p.Definition == null)
                            continue;
                        try
                        {
                            if (p.GUID == guid)
                            {
                                match.Parameter = p;
                                match.Owner = pair.Item1;
                                match.IsTypeParameter = pair.Item2;
                                return match;
                            }
                        }
                        catch (Exception)
                        {
                        }
                    }
                }
            }

            foreach (var pair in owners)
            {
                foreach (Parameter p in pair.Item1.Parameters)
                {
                    var definition = p.Definition;
                    if (definition == null)
                        continue;
                    var name = definition.Name;
                    if (string.Equals(name, key, StringComparison.OrdinalIgnoreCase))
                    {
                        match.Parameter = p;
                        match.Owner = pair.Item1;
                        match.IsTypeParameter = pair.Item2;
                        return match;
                    }
                    var internalDef = definition as InternalDefinition;
                    if (internalDef != null && string.Equals(internalDef.BuiltInParameter.ToString(), key, StringComparison.OrdinalIgnoreCase))
                    {
                        match.Parameter = p;
                        match.Owner = pair.Item1;
                        match.IsTypeParameter = pair.Item2;
                        return match;
                    }
                }
            }

            match.Error = "Parameter \"" + key + "\" was not found on element " + IdValue(element.Id) + ". Inspect its parameters via get_element or get_parameters.";
            return match;
        }

        public static string ParameterText(Parameter parameter)
        {
            if (parameter == null)
                return null;
            try
            {
                var display = parameter.AsValueString();
                if (!string.IsNullOrEmpty(display))
                    return display;
            }
            catch (Exception)
            {
            }
            try
            {
                switch (parameter.StorageType)
                {
                    case StorageType.String:
                        return parameter.AsString() ?? "";
                    case StorageType.Integer:
                        return parameter.AsInteger().ToString(Invariant);
                    case StorageType.Double:
                        return parameter.AsDouble().ToString("R", Invariant);
                    case StorageType.ElementId:
                        var id = parameter.AsElementId();
                        return id == null || id == ElementId.InvalidElementId ? "" : IdValue(id).ToString(Invariant);
                }
            }
            catch (Exception)
            {
            }
            return "";
        }

        public static JObject ParameterJson(Parameter parameter, bool isType, Document doc)
        {
            var definition = parameter.Definition;
            var obj = new JObject
            {
                ["name"] = definition?.Name ?? "",
                ["scope"] = isType ? "type" : "instance",
                ["storageType"] = parameter.StorageType.ToString(),
                ["value"] = ParameterText(parameter) ?? "",
                ["readOnly"] = parameter.IsReadOnly,
            };
            try
            {
                var internalDef = definition as InternalDefinition;
                if (internalDef != null && (int)internalDef.BuiltInParameter != -1)
                    obj["builtInParameter"] = internalDef.BuiltInParameter.ToString();
            }
            catch (Exception)
            {
            }
            try
            {
                if (parameter.GUID != Guid.Empty)
                    obj["sharedGuid"] = parameter.GUID.ToString("D");
            }
            catch (Exception)
            {
            }
            try
            {
                var internalDef = definition as InternalDefinition;
                if (internalDef != null)
                {
                    var groupProp = internalDef.GetType().GetProperty("ParameterGroup");
                    if (groupProp != null)
                        obj["group"] = groupProp.GetValue(internalDef)?.ToString() ?? "";
                }
            }
            catch (Exception)
            {
            }
            return obj;
        }

        public static JObject ParameterDefinitionJson(Parameter parameter, bool isType)
        {
            var obj = ParameterJson(parameter, isType, null);
            obj.Remove("value");
            obj.Remove("readOnly");
            return obj;
        }

        public static string NormalizeValueText(string text) =>
            string.IsNullOrEmpty(text) ? "" : text.Trim().Replace('\u00A0', ' ');

        /// <summary>Sets the parameter value (in project display units) and returns the actual value after writing.</summary>
        public static bool TrySetParameterValue(Parameter parameter, JToken valueToken, bool clear, out string before, out string after, out string error)
        {
            before = ParameterText(parameter) ?? "";
            after = before;
            error = null;
            if (parameter == null)
            {
                error = "Parameter not found.";
                return false;
            }
            if (parameter.IsReadOnly)
            {
                error = "parameter is read-only";
                return false;
            }
            string text = null;
            if (valueToken != null && valueToken.Type != JTokenType.Null)
                text = valueToken.Type == JTokenType.String ? (string)valueToken : valueToken.ToString(Newtonsoft.Json.Formatting.None);
            bool setterReported;
            if (clear || text == null)
            {
                setterReported = false;
                try
                {
                    setterReported = parameter.SetValueString("");
                }
                catch (Exception)
                {
                }
                if (!setterReported)
                {
                    try
                    {
                        switch (parameter.StorageType)
                        {
                            case StorageType.String:
                                parameter.Set("");
                                setterReported = true;
                                break;
                            case StorageType.Integer:
                                parameter.Set(0);
                                setterReported = true;
                                break;
                            case StorageType.Double:
                                parameter.Set(0.0);
                                setterReported = true;
                                break;
                            case StorageType.ElementId:
                                parameter.Set(ElementId.InvalidElementId);
                                setterReported = true;
                                break;
                        }
                    }
                    catch (Exception ex)
                    {
                        error = "failed to clear the value: " + ex.Message;
                        return false;
                    }
                }
                after = ParameterText(parameter) ?? "";
                if (!setterReported)
                {
                    error = "Revit failed to clear the parameter value.";
                    return false;
                }
                return true;
            }

            var trimmed = text.Trim();
            setterReported = false;
            try
            {
                setterReported = parameter.SetValueString(trimmed);
            }
            catch (Exception)
            {
            }
            if (!setterReported)
            {
                try
                {
                    switch (parameter.StorageType)
                    {
                        case StorageType.String:
                            parameter.Set(text);
                            setterReported = true;
                            break;
                        case StorageType.Integer:
                            int intValue;
                            bool boolValue;
                            if (int.TryParse(trimmed, NumberStyles.Integer, Invariant, out intValue))
                            {
                                parameter.Set(intValue);
                                setterReported = true;
                            }
                            else if (TryParseBool(trimmed, out boolValue))
                            {
                                parameter.Set(boolValue ? 1 : 0);
                                setterReported = true;
                            }
                            break;
                        case StorageType.Double:
                            double doubleValue;
                            if (double.TryParse(trimmed.Replace(',', '.'), NumberStyles.Float, Invariant, out doubleValue))
                            {
                                parameter.Set(doubleValue);
                                setterReported = true;
                            }
                            break;
                        case StorageType.ElementId:
                            long idValue;
                            if (long.TryParse(trimmed, NumberStyles.Integer, Invariant, out idValue))
                            {
                                parameter.Set(MakeId(idValue));
                                setterReported = true;
                            }
                            break;
                    }
                }
                catch (Exception ex)
                {
                    error = "value is not valid for the parameter: " + ex.Message;
                    return false;
                }
            }
            after = ParameterText(parameter) ?? "";
            if (!setterReported)
            {
                error = "Revit did not accept the value \"" + text + "\" for the parameter (units or value type do not match).";
                return false;
            }
            return true;
        }

        /// <summary>Sets a parameter to the exact raw Revit storage value (Double in internal units, Integer, String) without display-unit conversion.</summary>
        public static bool TrySetRawParameterValue(Parameter parameter, JToken valueToken, out string before, out string after, out string error)
        {
            before = ParameterText(parameter) ?? "";
            after = before;
            error = null;
            if (parameter == null) { error = "Parameter not found."; return false; }
            if (parameter.IsReadOnly) { error = "parameter is read-only"; return false; }
            if (valueToken == null || valueToken.Type == JTokenType.Null) { error = "raw value is missing"; return false; }
            try
            {
                switch (parameter.StorageType)
                {
                    case StorageType.Double:
                        {
                            double value;
                            if (valueToken.Type == JTokenType.Float || valueToken.Type == JTokenType.Integer)
                                value = valueToken.Value<double>();
                            else if (!double.TryParse(valueToken.ToString(), NumberStyles.Float, Invariant, out value))
                            {
                                error = "value is not a number for a Double parameter";
                                return false;
                            }
                            if (!parameter.Set(value))
                            {
                                error = "Revit rejected the raw value";
                                return false;
                            }
                            // Do not read back immediately: parameters with formula dependents or connector associations may return a cached value
                            // until the transaction commits. Parameter.Set returning false means Revit rejected the value.
                            after = value.ToString("G17", Invariant);
                            return true;
                        }
                    case StorageType.Integer:
                        {
                            int value;
                            if (valueToken.Type == JTokenType.Integer)
                                value = valueToken.Value<int>();
                            else if (valueToken.Type == JTokenType.Boolean)
                                value = valueToken.Value<bool>() ? 1 : 0;
                            else if (!int.TryParse(valueToken.ToString(), NumberStyles.Integer, Invariant, out value))
                            {
                                error = "value is not an integer for an Integer parameter";
                                return false;
                            }
                            if (!parameter.Set(value))
                            {
                                error = "Revit rejected the raw value";
                                return false;
                            }
                            after = value.ToString(Invariant);
                            return true;
                        }
                    case StorageType.String:
                        {
                            var value = valueToken.Type == JTokenType.String ? (string)valueToken : valueToken.ToString(Newtonsoft.Json.Formatting.None);
                            if (!parameter.Set(value))
                            {
                                error = "Revit rejected the raw value";
                                return false;
                            }
                            after = parameter.AsString() ?? "";
                            return true;
                        }
                    default:
                        error = "raw mode supports Double, Integer and String parameters";
                        return false;
                }
            }
            catch (Exception ex)
            {
                error = "raw value could not be set: " + ex.Message;
                return false;
            }
        }

        private static bool TryParseBool(string text, out bool value)
        {
            if (string.Equals(text, "true", StringComparison.OrdinalIgnoreCase) || text == "1" || string.Equals(text, "да", StringComparison.OrdinalIgnoreCase))
            {
                value = true;
                return true;
            }
            if (string.Equals(text, "false", StringComparison.OrdinalIgnoreCase) || text == "0" || string.Equals(text, "нет", StringComparison.OrdinalIgnoreCase))
            {
                value = false;
                return true;
            }
            value = false;
            return false;
        }

        public static JObject OkResult(params object[] pairs) => new JObject();

        public static JObject ToJObject(IEnumerable<KeyValuePair<string, object>> pairs)
        {
            var obj = new JObject();
            foreach (var pair in pairs)
                obj[pair.Key] = pair.Value == null ? JValue.CreateNull() : JToken.FromObject(pair.Value);
            return obj;
        }

        public static string HexColor(int r, int g, int b) => "#" + ClampByte(r).ToString("X2") + ClampByte(g).ToString("X2") + ClampByte(b).ToString("X2");
        /// <summary>The colour that will be applied, as a card line shows it.</summary>
        public static string CardColor(string hex)
        {
            byte r, g, b;
            return TryParseHexColor(hex, out r, out g, out b) ? SheetDrawingRules.CardColor(HexColor(r, g, b)) : hex;
        }

        private static int ClampByte(int v) => v < 0 ? 0 : v > 255 ? 255 : v;

        public static bool TryParseHexColor(string hex, out byte r, out byte g, out byte b)
        {
            r = g = b = 0;
            if (string.IsNullOrWhiteSpace(hex))
                return false;
            var text = hex.Trim();
            if (text.StartsWith("#", StringComparison.Ordinal))
                text = text.Substring(1);
            if (text.Length == 8) // AARRGGBB — alpha is not needed
                text = text.Substring(2);
            if (text.Length != 6)
                return false;
            return byte.TryParse(text.Substring(0, 2), NumberStyles.HexNumber, Invariant, out r)
                && byte.TryParse(text.Substring(2, 2), NumberStyles.HexNumber, Invariant, out g)
                && byte.TryParse(text.Substring(4, 2), NumberStyles.HexNumber, Invariant, out b);
        }
    }
}

