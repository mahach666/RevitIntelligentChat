using System;
using System.Collections.Generic;
using System.Linq;
using RevitIntelligentChat.Core.Revit;
using Xunit;
using Box = RevitIntelligentChat.Core.Revit.TagLayout.Box;
using Label = RevitIntelligentChat.Core.Revit.TagLayout.Label;

namespace RevitIntelligentChat.Core.Tests
{
    public sealed class TagLayoutTests
    {
        private static List<TagLayout.Placement> Plan(Label[] tags, Box? crop = null,
            Box[] objects = null, Box[] notes = null) =>
            TagLayout.Plan(tags, crop, objects?.ToList() ?? new List<Box>(),
                notes?.ToList() ?? new List<Box>(), () => { });

        [Fact]
        public void FullLabelClearsHostAndStaysWithinCrop()
        {
            var crop = new Box(0, 0, 180, 120);
            var host = new Box(65, 35, 90, 85);
            var result = Assert.Single(Plan(new[] { new Label(1, 80, 60, 22, 8) }, crop, new[] { host }));
            Assert.True(crop.Contains(result.Bounds));
            Assert.False(host.Overlaps(result.Bounds));
            Assert.Equal(22, result.Bounds.Right - result.Bounds.Left, 8);
            Assert.Equal(8, result.Bounds.Top - result.Bounds.Bottom, 8);
            Assert.True(result.ElbowX == result.Bounds.Left || result.ElbowX == result.Bounds.Right);
            Assert.Equal((result.Bounds.Top + result.Bounds.Bottom) / 2, result.ElbowY, 8);
        }

        [Fact]
        public void LayoutUsesFreeSideAndRespectsPaperUnits()
        {
            var label = new Label(42, 0, 0, 12, 4);
            var position = Assert.Single(Plan(new[] { label }, new Box(0, -10, 20, 10)));
            Assert.True(position.Bounds.Left > 0);
            Assert.Equal(5, Math.Sqrt(position.ElbowX * position.ElbowX + position.ElbowY * position.ElbowY), 7);
        }

        [Fact]
        public void LeadersCanCrossModelGeometryButNeverExistingText()
        {
            var host = new Box(-1, -1, 1, 1);
            var labels = new[] { new Label(3, 0, 0, 10, 4) };
            Assert.Single(Plan(labels, objects: new[] { host }));
            Assert.Empty(Plan(labels, notes: new[] { host }));
        }

        [Fact]
        public void CrowdedOrUnmeasurableLabelsAreLeftForReview()
        {
            Assert.Empty(Plan(new[] { new Label(1, 0, 0, 20, 4) }, new Box(-5, -5, 5, 5)));
            Assert.Empty(Plan(new[] { new Label(2, 0, 0, 0, 4) }));
        }

        [Fact]
        public void LargestLabelsWinAndEqualSizesUseStableWideIds()
        {
            const long first = 5000000000;
            var labels = new[] { new Label(first + 1, 20, 0, 10, 5),
                new Label(first, 20, 0, 10, 5), new Label(3, 0, 0, 20, 7) };
            var positions = Plan(labels);
            Assert.Equal(new long[] { 3, first }, positions.Select(p => p.Label.Id));
            Assert.False(positions[0].Bounds.Overlaps(positions[1].Bounds));
            Assert.Equal(positions.Select(p => p.ElbowX), Plan(labels.Reverse().ToArray()).Select(p => p.ElbowX));
        }

        [Theory]
        [InlineData(0, -5, 0, 5, true)]
        [InlineData(-5, 1, 5, 1, true)]
        [InlineData(-5, -5, -2, -2, false)]
        [InlineData(3, 0, 4, 0, false)]
        [InlineData(0, 0, 0, 0, true)]
        public void SegmentChecksAreFiniteAndHandleAxisAlignedEdges(double x, double y, double u, double v, bool hit)
        {
            Assert.Equal(hit, new Box(-1, -1, 1, 1).Hits(x, y, u, v));
        }

        [Fact]
        public void BudgetExpiryInterruptsSearch()
        {
            Assert.Throws<TimeoutException>(() => TagLayout.Plan(new[] { new Label(1, 0, 0, 20, 4) }, null,
                new List<Box>(), new List<Box>(), () => throw new TimeoutException()));
        }
    }
}
