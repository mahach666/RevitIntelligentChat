using Newtonsoft.Json.Linq;
using NetIntelligentChat.Core.Tools;
using RevitIntelligentChat.Core.Revit;
using Xunit;

namespace RevitIntelligentChat.Core.Tests
{
    public class SheetDrawingRulesTests
    {
        [Theory]
        [InlineData("{'items':[]}")]
        [InlineData("{'items':[42]}")]
        [InlineData("{'items':[{'itemId':1,'point':[0,0]},{'itemId':1,'point':[1,1]}]}")]
        [InlineData("{'items':[{'itemId':1,'point':[1,2,3]}]}")]
        [InlineData("{'items':[{'itemId':1,'point':[1,2,0,0]}]}")]
        [InlineData("{'items':[{'itemId':1,'point':{'x':1}}]}")]
        [InlineData("{'items':[{'itemId':1,'point':{'x':'bad','y':0}}]}")]
        public void InvalidSheetMovesRejected(string json) =>
            Assert.Throws<ToolFailure>(() => SheetDrawingRules.ValidateItems(JObject.Parse(json)));

        [Fact]
        public void PointsNormalized()
        {
            var items = SheetDrawingRules.ValidateItems(JObject.Parse("{'items':[{'itemId':1,'point':[1,2]},{'itemId':2,'point':{'x':3,'y':4,'z':0}}]}"));
            Assert.Equal(2, items.Count);
            Assert.Equal(1d, (double)items[0]["point"]["x"]);
            Assert.Equal(4d, (double)items[1]["point"]["y"]);
        }

        [Theory]
        [InlineData("{}")]
        [InlineData("{'reset':true,'halftone':false}")]
        [InlineData("{'reset':false,'color':null}")]
        [InlineData("{'transparency':101}")]
        [InlineData("{'halftone':'false'}")]
        public void InvalidOverrideRejected(string json) =>
            Assert.Throws<ToolFailure>(() => SheetDrawingRules.ValidateOverride(JObject.Parse(json)));

        [Theory]
        [InlineData("{'reset':true}", true)]
        [InlineData("{'halftone':false}", false)]
        [InlineData("{'transparency':0}", false)]
        public void OverrideModes(string json, bool reset) =>
            Assert.Equal(reset, SheetDrawingRules.ValidateOverride(JObject.Parse(json)));
    }
}
