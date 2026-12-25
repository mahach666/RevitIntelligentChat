using System;
using RevitIntelligentChat.Core.Revit;
using Xunit;

namespace RevitIntelligentChat.Core.Tests
{
    public sealed class DimensionRulesTests
    {
        [Theory]
        [InlineData(0, true)]
        [InlineData(0.1, true)]
        [InlineData(180, true)]
        [InlineData(0.3, false)]
        [InlineData(2, false)]
        [InlineData(90, false)]
        public void OnlyReferencesSquareToTheDimensionAreAccepted(double degreesOff, bool expected)
        {
            var angle = degreesOff * Math.PI / 180;
            Assert.Equal(expected, DimensionRules.FaceIsSquare(Math.Cos(angle)));
            Assert.Equal(expected, DimensionRules.LineIsSquare(Math.Sin(angle)));
        }
    }
}
