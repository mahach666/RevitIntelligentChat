using Newtonsoft.Json.Linq;
using NetIntelligentChat.Core.Tools;
using RevitIntelligentChat.Core.Revit;
using Xunit;

namespace RevitIntelligentChat.Core.Tests
{
    public sealed class DuctRunRulesTests
    {
        [Theory]
        [InlineData("{'diameter':0}", true)]
        [InlineData("{'diameter':-10}", true)]
        [InlineData("{'diameter':'125'}", true)]
        [InlineData("{'diameter':125,'width':250}", true)]
        [InlineData("{'diameter':125}", false)]
        [InlineData("{'width':250}", true)]
        [InlineData("{'height':0}", false)]
        [InlineData("{'width':-20}", false)]
        public void InvalidDuctSizesAreRefused(string args, bool round) =>
            Assert.Throws<ToolFailure>(() => DuctRunRules.Dimensions(JObject.Parse(args), round));

        [Fact]
        public void NonFiniteDimensionsAreRefused()
        {
            Assert.Throws<ToolFailure>(() => DuctRunRules.Dimensions(new JObject { ["diameter"] = double.NaN }, true));
            Assert.Throws<ToolFailure>(() => DuctRunRules.Dimensions(new JObject { ["width"] = double.PositiveInfinity }, false));
        }

        [Fact]
        public void ValidDuctSizesSurvivePreviewAndNullMeansDefault()
        {
            var round = DuctRunRules.Dimensions(JObject.Parse("{'diameter':125.5}"), true);
            Assert.Equal(125.5, (double)round["diameter"]);
            var rectangular = DuctRunRules.Dimensions(JObject.Parse("{'width':250,'height':150}"), false);
            Assert.Equal(250, (double)rectangular["width"]);
            Assert.Equal(150, (double)rectangular["height"]);
            Assert.Empty(DuctRunRules.Dimensions(JObject.Parse("{'diameter':null}"), true));
        }

        [Fact]
        public void ActualSizeMustMatchAndNotBeDefaultOrNonFinite()
        {
            Assert.True(DuctRunRules.Matches(125, 125.0001));
            Assert.False(DuctRunRules.Matches(125, 126));
            Assert.False(DuctRunRules.Matches(125, double.NaN));
        }

        [Fact]
        public void ReadbackMustRecheckCurrentValuesAfterCommit()
        {
            var sizes = DuctRunRules.Dimensions(JObject.Parse("{'diameter':125}"), true);
            double? current = 125;
            Assert.Equal(125d, (double)DuctRunRules.VerifyReadback(sizes, _ => current)["diameter"]);
            current = 150;
            Assert.Throws<ToolFailure>(() => DuctRunRules.VerifyReadback(sizes, _ => current));
            current = null;
            Assert.Throws<ToolFailure>(() => DuctRunRules.VerifyReadback(sizes, _ => current));
        }

        [Fact]
        public void ConnectorDirectionIsDimensionlessWithSignedComponents()
        {
            var direction = DuctRunRules.Direction(0.6, -0.8, 0);
            Assert.Equal(0.6, (double)direction["x"]);
            Assert.Equal(-0.8, (double)direction["y"]);
            Assert.Equal(0.0, (double)direction["z"]);
        }
    }
}
