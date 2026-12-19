using System.Collections.Generic;
using System.Linq;
using NetIntelligentChat.Core.Tools;
using Newtonsoft.Json.Linq;
using RevitIntelligentChat.Core.Revit;
using Xunit;

namespace RevitIntelligentChat.Core.Tests
{
    public class RevitFidelityDiffTests
    {
        private static Dictionary<string, JObject> Map(params object[] pairs)
        {
            var map = new Dictionary<string, JObject>();
            for (var i = 0; i + 1 < pairs.Length; i += 2)
                map[(string)pairs[i]] = (JObject)pairs[i + 1];
            return map;
        }

        [Fact]
        public void CompareMaps_ReportsMissingExtraChangedAndStats()
        {
            var source = Map(
                "same", new JObject { ["v"] = "1" },
                "changed", new JObject { ["v"] = "old", ["keep"] = "x" },
                "missing", new JObject { ["v"] = "m" });
            var target = Map(
                "same", new JObject { ["v"] = "1" },
                "changed", new JObject { ["v"] = "new", ["keep"] = "x" },
                "extra", new JObject { ["v"] = "e" });
            var diff = new RevitFidelityDiff(100);
            diff.CompareMaps("levels", source, target);

            Assert.Equal(3, diff.TotalDifferences);
            Assert.Equal(3, diff.Rows.Count);
            Assert.Contains(diff.Rows, r => (string)r[0] == "levels" && (string)r[1] == "missing in target" && (string)r[2] == "missing");
            Assert.Contains(diff.Rows, r => (string)r[1] == "extra in target" && (string)r[2] == "extra");
            Assert.Contains(diff.Rows, r => (string)r[1] == "changed" && (string)r[2] == "changed" && (string)r[3] == "v" && (string)r[4] == "old" && (string)r[5] == "new");
            var stats = (JObject)diff.SectionStats["levels"];
            Assert.True((bool)stats["compared"]);
            Assert.Equal(3, (int)stats["sourceCount"]);
            Assert.Equal(3, (int)stats["targetCount"]);
            Assert.Equal(1, (int)stats["missingInTarget"]);
            Assert.Equal(1, (int)stats["extraInTarget"]);
            Assert.Equal(1, (int)stats["changedFields"]);
        }

        [Fact]
        public void CompareMaps_NoDifferences_StillReportsComparedStats()
        {
            var source = Map("a", new JObject { ["v"] = "1" });
            var target = Map("a", new JObject { ["v"] = "1" });
            var diff = new RevitFidelityDiff(100);
            diff.CompareMaps("materials", source, target);
            Assert.Equal(0, diff.TotalDifferences);
            Assert.Empty(diff.Rows);
            var stats = (JObject)diff.SectionStats["materials"];
            Assert.True((bool)stats["compared"]);
            Assert.Equal(1, (int)stats["sourceCount"]);
            Assert.Equal(0, (int)stats["changedFields"]);
        }

        [Fact]
        public void MaxRows_CapsRowsButCountsAllDifferences_AndClampsLimit()
        {
            var source = new Dictionary<string, JObject>();
            for (var i = 0; i < 25; i++) source["k" + i] = new JObject { ["v"] = i };
            var diff = new RevitFidelityDiff(5);
            diff.CompareMaps("families", source, new Dictionary<string, JObject>());
            Assert.Equal(25, diff.TotalDifferences);
            Assert.Equal(5, diff.Rows.Count);
            Assert.Equal(5, diff.MaxRows);

            var low = new RevitFidelityDiff(0);
            Assert.Equal(1, low.MaxRows);
            var high = new RevitFidelityDiff(999999);
            Assert.Equal(RevitFidelityDiff.HardMaxRows, high.MaxRows);
        }

        [Fact]
        public void ResolveSections_HandlesAllEmptyCaseAndUnknown()
        {
            Assert.Equal(RevitFidelityDiff.Sections.Length, RevitFidelityDiff.ResolveSections(null).Count);
            Assert.Equal(RevitFidelityDiff.Sections.Length, RevitFidelityDiff.ResolveSections(new[] { "all" }).Count);
            Assert.Equal(new[] { "levels" }, RevitFidelityDiff.ResolveSections(new[] { "LEVELS", "levels" }).ToArray());
            var ex = Assert.Throws<ToolFailure>(() => RevitFidelityDiff.ResolveSections(new[] { "levels", "bogus" }));
            Assert.Contains("bogus", ex.Message);
        }

        [Fact]
        public void SectionError_MarksNotCompared_AndIsNotOverwrittenByCompare()
        {
            var diff = new RevitFidelityDiff(100);
            diff.AddSectionError("sheets", "source: boom");
            Assert.False((bool)diff.SectionStats["sheets"]["compared"]);
            Assert.Single((JArray)diff.SectionStats["sheets"]["errors"]);
            Assert.Single(diff.Errors);
            diff.CompareMaps("sheets", Map("a", new JObject { ["v"] = "1" }), Map("b", new JObject { ["v"] = "2" }));
            Assert.False((bool)diff.SectionStats["sheets"]["compared"]);
            Assert.Equal(0, diff.TotalDifferences);
        }

        [Fact]
        public void UniqueKey_AppendsOrdinalSuffix()
        {
            var map = new Dictionary<string, JObject> { ["Level 1"] = new JObject() };
            Assert.Equal("Level 1 #2", RevitFidelityDiff.UniqueKey(map, "Level 1"));
            map["Level 1 #2"] = new JObject();
            Assert.Equal("Level 1 #3", RevitFidelityDiff.UniqueKey(map, "Level 1"));
            Assert.Equal("Level 2", RevitFidelityDiff.UniqueKey(map, "Level 2"));
        }
    }
}
