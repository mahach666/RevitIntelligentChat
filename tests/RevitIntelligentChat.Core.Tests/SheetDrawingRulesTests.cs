using System;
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

        // Working area 100 x 50 with its bottom-left corner at 0,0; boxes are {left, bottom, right, top}.
        [Fact]
        public void FreeSheetPositionTakesTheTopLeftCornerOfAnEmptySheet() =>
            Assert.Equal(new[] { 0d, 50d }, SheetDrawingRules.FindFreeTopLeft(0, 0, 100, 50, 30, 20, 10, new double[0][]));

        [Fact]
        public void FreeSheetPositionGoesPastOccupiedPlacesAndStaysInside()
        {
            Assert.Equal(new[] { 40d, 50d }, SheetDrawingRules.FindFreeTopLeft(0, 0, 100, 50, 60, 50, 10, new[] { new[] { 0d, 0d, 40d, 50d } }));
            Assert.Equal(new[] { 0d, 20d }, SheetDrawingRules.FindFreeTopLeft(0, 0, 100, 50, 30, 20, 10, new[] { new[] { 0d, 20d, 100d, 50d } }));
        }

        [Fact]
        public void FreeSheetPositionIsNullWhenTheItemIsTooTallOrNothingIsFree()
        {
            Assert.Null(SheetDrawingRules.FindFreeTopLeft(0, 0, 100, 50, 30, 51, 10, new double[0][]));
            Assert.Null(SheetDrawingRules.FindFreeTopLeft(0, 0, 100, 50, 101, 20, 10, new double[0][]));
            Assert.Null(SheetDrawingRules.FindFreeTopLeft(0, 0, 100, 50, 30, 20, 10, new[] { new[] { 0d, 0d, 100d, 50d } }));
        }

        [Fact]
        public void PointsNormalized()
        {
            var items = SheetDrawingRules.ValidateItems(JObject.Parse("{'items':[{'itemId':1,'point':[1,2]},{'itemId':2,'point':{'x':3,'y':4,'z':0}}]}"));
            Assert.Equal(2, items.Count);
            Assert.Equal(1d, (double)items[0]["point"]["x"]);
            Assert.Equal(4d, (double)items[1]["point"]["y"]);
        }

        [Fact]
        public void StaleOriginalPositionRejectsMovement()
        {
            var before = new JObject { ["x"] = 10.123456, ["y"] = 20.987654, ["z"] = 0 };
            SheetDrawingRules.EnsureOriginalPosition(before, 10.123456, 20.987654, 0);
            SheetDrawingRules.EnsureOriginalPosition(before, 10.123556, 20.987654, 0);
            Assert.Throws<ToolFailure>(() => SheetDrawingRules.EnsureOriginalPosition(before, 10.124, 20.987654, 0));
            Assert.Throws<ToolFailure>(() => SheetDrawingRules.EnsureOriginalPosition(null, 0, 0, 0));
        }

        [Fact]
        public void VerifyViewportPositionIgnoresRevitOwnedZButNotSheetCoordinates()
        {
            var z = 10.36 / 304.8; // observed native viewport box center height in feet
            SheetDrawingRules.EnsureRequestedPosition(0, 0, z, true);
            SheetDrawingRules.EnsureRequestedPosition(0.5e-6, 0.5e-6, z, true);
            Assert.Throws<ToolFailure>(() => SheetDrawingRules.EnsureRequestedPosition(2e-6, 0, z, true));
            Assert.Throws<ToolFailure>(() => SheetDrawingRules.EnsureRequestedPosition(0, 2e-6, z, true));
            Assert.Throws<ToolFailure>(() => SheetDrawingRules.EnsureRequestedPosition(0, 0, z, false));
            SheetDrawingRules.EnsureRequestedPosition(0, 0, 0, false);
        }

        [Theory]
        [InlineData("#000000", "#FF000000")]
        [InlineData("#808080", "#FF808080")]
        [InlineData("#E64B35", "#E64B35")]
        [InlineData("#00000F", "#00000F")]
        public void CardColorIsNeverSpelledLikeAnElementId(string hex, string expected) => Assert.Equal(expected, SheetDrawingRules.CardColor(hex));

        [Fact]
        public void CardsTreatHashNumbersAsElementIds() => Assert.True(RevitProfile.Create().HashNumbersAreIds);

        [Fact]
        public void OverrideCardMarksMissingAndExplicitNullAsUnchanged()
        {
            var args = JObject.Parse("{'color':null,'transparency':null,'halftone':false}");
            Assert.Equal("unchanged", SheetDrawingRules.OverrideValueText(args["color"]));
            Assert.Equal("unchanged", SheetDrawingRules.OverrideValueText(args["transparency"]));
            Assert.Equal("unchanged", SheetDrawingRules.OverrideValueText(args["missing"]));
            Assert.Equal("False", SheetDrawingRules.OverrideValueText(args["halftone"]));
            Assert.False(SheetDrawingRules.ValidateOverride(args));
        }

        [Fact]
        public void RecoverableMoveFailureRequiresSuccessfulRollback()
        {
            var rolledBack = false;
            var committed = false;
            var applied = SheetDrawingRules.TryMove<int>(() => true, () => throw new ToolFailure("item"),
                () => rolledBack = true, () => committed = true, ex => ex is ToolFailure, out _, out var reason);
            Assert.False(applied);
            Assert.True(rolledBack);
            Assert.False(committed);
            Assert.Equal("item", reason);
            Assert.Throws<ToolFailure>(() => SheetDrawingRules.TryMove<int>(() => true, () => throw new ToolFailure("item"),
                () => false, () => committed = true, ex => ex is ToolFailure, out _, out _));
            Assert.False(committed);
        }

        [Fact]
        public void FatalMoveErrorIsNotRecoveredAndDoesNotCommit()
        {
            var fatal = new InvalidOperationException("fatal");
            var rolledBack = false;
            var committed = false;
            var error = Assert.Throws<InvalidOperationException>(() => SheetDrawingRules.TryMove<int>(
                () => true, () => throw fatal, () => rolledBack = true,
                () => committed = true, ex => ex is ToolFailure, out _, out _));
            Assert.Same(fatal, error);
            Assert.False(rolledBack);
            Assert.False(committed);
        }

        [Fact]
        public void FailedStartOrCommitAbortsRatherThanBecomingItemError()
        {
            var moved = false;
            var recovered = false;
            Assert.Throws<ToolFailure>(() => SheetDrawingRules.TryMove(
                () => false, () => moved = true, () => recovered = true,
                () => true, _ => true, out _, out _));
            Assert.False(moved);
            Assert.False(recovered);
            Assert.Throws<ToolFailure>(() => SheetDrawingRules.TryMove(
                () => true, () => moved = true, () => recovered = true,
                () => false, _ => true, out _, out _));
            Assert.True(moved);
            Assert.False(recovered);
        }

        [Theory]
        [InlineData("{}")]
        [InlineData("{'reset':true,'halftone':false}")]
        [InlineData("{'reset':false,'color':null}")]
        [InlineData("{'transparency':101}")]
        [InlineData("{'transparency':50.5}")]
        [InlineData("{'transparency':-1.0}")]
        [InlineData("{'transparency':100.01}")]
        [InlineData("{'transparency':'50'}")]
        [InlineData("{'halftone':'false'}")]
        public void InvalidOverrideRejected(string json) =>
            Assert.Throws<ToolFailure>(() => SheetDrawingRules.ValidateOverride(JObject.Parse(json)));

        [Theory]
        [InlineData("{'reset':true}", true)]
        [InlineData("{'halftone':false}", false)]
        [InlineData("{'transparency':0}", false)]
        [InlineData("{'transparency':50.0}", false)]
        [InlineData("{'transparency':100.0}", false)]
        public void OverrideModes(string json, bool reset) =>
            Assert.Equal(reset, SheetDrawingRules.ValidateOverride(JObject.Parse(json)));
    }
}
