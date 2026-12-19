using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using NetIntelligentChat.Core.Tools;

namespace RevitIntelligentChat.Core.Revit
{
    /// <summary>Section-level snapshot diff engine used by compare_models (pure JObject logic, covered by Core tests).</summary>
    public sealed class RevitFidelityDiff
    {
        public const int DefaultMaxRows = 2000;
        public const int HardMaxRows = 20000;

        public static readonly string[] Sections =
        {
            "project", "phases", "levels", "materials", "families", "categories",
            "views", "sheets", "schedules", "rooms", "warnings",
        };

        public readonly List<object[]> Rows = new List<object[]>();
        public readonly JObject SectionStats = new JObject();
        public readonly JArray Errors = new JArray();
        public readonly int MaxRows;
        public int TotalDifferences { get; private set; }

        public RevitFidelityDiff(int maxRows)
        {
            MaxRows = Math.Max(1, Math.Min(maxRows, HardMaxRows));
        }

        /// <summary>Resolves the sections argument; empty or "all" means all sections.</summary>
        public static List<string> ResolveSections(IEnumerable<string> requested)
        {
            var list = (requested ?? Enumerable.Empty<string>())
                .Select(x => (x ?? "").Trim().ToLowerInvariant())
                .Where(x => x.Length > 0)
                .ToList();
            if (list.Count == 0 || list.Contains("all")) return Sections.ToList();
            var result = new List<string>();
            foreach (var raw in list)
            {
                var canonical = Sections.FirstOrDefault(s => string.Equals(s, raw, StringComparison.OrdinalIgnoreCase));
                if (canonical == null)
                    throw new ToolFailure("Unknown fidelity section \"" + raw + "\". Sections: " + string.Join(", ", Sections) + ", all.");
                if (!result.Contains(canonical)) result.Add(canonical);
            }
            return result;
        }

        public static string UniqueKey(IDictionary<string, JObject> map, string baseKey)
        {
            var key = baseKey ?? "";
            if (map == null || !map.ContainsKey(key)) return key;
            var index = 2;
            while (map.ContainsKey(key + " #" + index)) index++;
            return key + " #" + index;
        }

        public void Add(string section, string change, string key, string field, string source, string target)
        {
            TotalDifferences++;
            if (Rows.Count < MaxRows)
                Rows.Add(new object[] { section, change, key ?? "", field ?? "", source ?? "", target ?? "" });
        }

        public void AddSectionError(string section, string error)
        {
            var stats = SectionStats[section] as JObject ?? new JObject();
            stats["compared"] = false;
            var errors = stats["errors"] as JArray ?? new JArray();
            errors.Add(error ?? "unknown error");
            stats["errors"] = errors;
            SectionStats[section] = stats;
            Errors.Add(new JObject { ["section"] = section, ["error"] = error ?? "unknown error" });
        }

        public void CompareMaps(string section, IDictionary<string, JObject> source, IDictionary<string, JObject> target)
        {
            source = source ?? new Dictionary<string, JObject>(StringComparer.Ordinal);
            target = target ?? new Dictionary<string, JObject>(StringComparer.Ordinal);
            var stats = SectionStats[section] as JObject ?? new JObject();
            if (stats["compared"] != null && !(bool)stats["compared"]) return;
            var allKeys = new HashSet<string>(source.Keys, StringComparer.Ordinal);
            allKeys.UnionWith(target.Keys);
            var missing = 0;
            var extra = 0;
            var changed = 0;
            foreach (var key in allKeys.OrderBy(k => k, StringComparer.Ordinal))
            {
                JObject sObj;
                JObject tObj;
                var hasS = source.TryGetValue(key, out sObj);
                var hasT = target.TryGetValue(key, out tObj);
                if (hasS && !hasT)
                {
                    missing++;
                    Add(section, "missing in target", key, "", Compact(sObj), "");
                    continue;
                }
                if (!hasS && hasT)
                {
                    extra++;
                    Add(section, "extra in target", key, "", "", Compact(tObj));
                    continue;
                }
                var fields = new HashSet<string>((sObj ?? new JObject()).Properties().Select(p => p.Name), StringComparer.Ordinal);
                fields.UnionWith((tObj ?? new JObject()).Properties().Select(p => p.Name));
                foreach (var field in fields.OrderBy(f => f, StringComparer.Ordinal))
                {
                    var sv = sObj != null && sObj[field] != null ? sObj[field].ToString() : "";
                    var tv = tObj != null && tObj[field] != null ? tObj[field].ToString() : "";
                    if (string.Equals(sv, tv, StringComparison.Ordinal)) continue;
                    changed++;
                    Add(section, "changed", key, field, sv, tv);
                }
            }
            stats["compared"] = true;
            stats["sourceCount"] = source.Count;
            stats["targetCount"] = target.Count;
            stats["missingInTarget"] = missing;
            stats["extraInTarget"] = extra;
            stats["changedFields"] = changed;
            SectionStats[section] = stats;
        }

        public static string Compact(JObject obj)
        {
            return obj == null ? "" : obj.ToString(Newtonsoft.Json.Formatting.None);
        }
    }
}
