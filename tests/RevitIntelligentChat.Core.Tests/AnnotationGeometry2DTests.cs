using RevitIntelligentChat.Core.Revit;
using Xunit;

namespace RevitIntelligentChat.Core.Tests
{
    public sealed class AnnotationGeometry2DTests
    {
        [Theory]
        [InlineData(10, 3, -2, -2, 10)]
        [InlineData(10, 3, 15, 3, 15)]
        public void PlanElevationRange_IncludesViewDepthOnEitherSide(double top, double bottom, double depth, double expectedMin, double expectedMax)
        {
            var range = AnnotationGeometry2D.PlanElevationRange(top, bottom, depth);
            Assert.Equal(expectedMin, range.Item1);
            Assert.Equal(expectedMax, range.Item2);
        }

        [Fact]
        public void PlanElevationRange_UnknownOrUnlimitedDoesNotMakeFiniteBound()
        {
            Assert.Null(AnnotationGeometry2D.PlanElevationRange(10, 3, null));
            Assert.Null(AnnotationGeometry2D.PlanElevationRange(double.PositiveInfinity, 3, -2));
            Assert.Null(AnnotationGeometry2D.PlanElevationRange(10, double.NaN, -2));
        }

        [Fact]
        public void CandidateSearch_ExhaustingOneAnnotationDoesNotLimitTheNext()
        {
            int attempts = 0;
            var blocked = AnnotationGeometry2D.FindCandidate(1, 30, 2000, _ => { attempts++; return false; }, out var limitReached);
            Assert.Null(blocked);
            Assert.True(limitReached);
            Assert.Equal(2000, attempts);
            var free = AnnotationGeometry2D.FindCandidate(1, 30, 2000, point => point.X == 0 && point.Y == 1, out limitReached);
            Assert.True(free.HasValue);
            Assert.False(limitReached);
            Assert.Equal(1, free.Value.Y);
        }

        [Fact]
        public void CandidateSearch_AllOffsetsInRangeAreTriedWithinLimit()
        {
            var noMove = AnnotationGeometry2D.FindCandidate(1, 1, 100, _ => false, out var limitReached);
            Assert.Null(noMove);
            Assert.False(limitReached);
        }

        [Theory]
        [InlineData(1)]
        [InlineData(50)]
        [InlineData(100)]
        [InlineData(200)]
        public void ReadbackClearance_UsesPaperScaleAndPreservesPhysicalCollisions(int scale)
        {
            var paperMm = scale / 304.8;
            var clearance = paperMm;
            var actualClearance = AnnotationGeometry2D.ReadbackClearance(clearance, scale);
            Assert.Equal(0.999 * paperMm, actualClearance, 12);
            bool Boxes(double gap, double padding) => AnnotationGeometry2D.BoxesOverlap(
                0, 0, 10 * paperMm, 10 * paperMm, (10 + gap) * paperMm, 0, (20 + gap) * paperMm, 10 * paperMm, padding);
            bool Leader(double gap, double padding) => AnnotationGeometry2D.SegmentIntersectsRectangle(
                new AnnotationGeometry2D.Point((10 + gap) * paperMm, 2 * paperMm),
                new AnnotationGeometry2D.Point((10 + gap) * paperMm, 8 * paperMm),
                0, 0, 10 * paperMm, 10 * paperMm, padding);

            Assert.False(Boxes(1, actualClearance));
            Assert.False(Leader(1, actualClearance));
            Assert.True(Boxes(0.9995, clearance));
            Assert.True(Leader(0.9995, clearance));
            Assert.False(Boxes(0.9995, actualClearance));
            Assert.False(Leader(0.9995, actualClearance));
            Assert.True(Boxes(0.998, actualClearance));
            Assert.True(Leader(0.998, actualClearance));
            Assert.False(Boxes(1.001, actualClearance));
            Assert.False(Leader(1.001, actualClearance));

            var zero = AnnotationGeometry2D.ReadbackClearance(0, scale);
            Assert.Equal(0, zero);
            Assert.Equal(0, AnnotationGeometry2D.ReadbackClearance(0.0005 * paperMm, scale));
            Assert.True(Boxes(-0.0005, zero));
            Assert.True(Leader(-0.0005, zero));
            // Each pair counted using the same actual readback clearance as the move validation.
            var gaps = new[] { 1.001, 1.0, 0.9995, 0.998, -0.1 };
            Assert.Equal(2, System.Linq.Enumerable.Count(gaps, gap => Boxes(gap, actualClearance)));
            Assert.Equal(2, System.Linq.Enumerable.Count(gaps, gap => Leader(gap, actualClearance)));
        }

        [Fact]
        public void SegmentRectangle_DetectsCrossingAndClearanceWithoutTreatingBoundingBoxAsGeometry()
        {
            var a = new AnnotationGeometry2D.Point(0, 0);
            var b = new AnnotationGeometry2D.Point(10, 10);
            Assert.True(AnnotationGeometry2D.SegmentIntersectsRectangle(a, b, 4, 4, 6, 6, 0));
            Assert.False(AnnotationGeometry2D.SegmentIntersectsRectangle(a, b, 0, 8, 2, 10, 0));
            Assert.True(AnnotationGeometry2D.SegmentIntersectsRectangle(a, b, 4, 4.9, 4.5, 6, 0.3));
            Assert.False(AnnotationGeometry2D.SegmentIntersectsRectangle(a, b, 4, 8, 6, 9, 0.3));
        }

        [Theory]
        // The text is estimated as (-5,-2)..(5,2) around its head at 0,0.
        [InlineData(1, 0, 8, -8, false)] // elbow at the letter, the leader goes away from it
        [InlineData(1, 0, 1, -8, false)]
        [InlineData(1, 0, -8, -8, true)] // the leader turns back under the letter
        [InlineData(-3, 0, 4, -8, true)] // the elbow was left on the other side of the letter
        [InlineData(8, 0, 12, -8, false)] // elbow outside the text
        [InlineData(8, 0, -8, -1, true)]
        [InlineData(8, 0, -8, -20, false)] // turns back, but passes below the text
        [InlineData(0, 0, 8, -8, false)]
        [InlineData(1, 0, 1, 0, false)]
        public void LeaderAfterElbow_MustNotCrossItsOwnText(double elbowX, double elbowY, double endX, double endY, bool expected) =>
            Assert.Equal(expected, AnnotationGeometry2D.LeaderCrossesOwnText(new AnnotationGeometry2D.Point(0, 0),
                new AnnotationGeometry2D.Point(elbowX, elbowY), new AnnotationGeometry2D.Point(endX, endY), -5, -2, 5, 2));

        [Fact]
        public void LeaderSegments_DetectCrossingCollinearOverlapAndClearance()
        {
            var a = new AnnotationGeometry2D.Point(0, 0);
            var b = new AnnotationGeometry2D.Point(10, 0);
            Assert.True(AnnotationGeometry2D.SegmentsIntersect(a, b, new AnnotationGeometry2D.Point(5, -2), new AnnotationGeometry2D.Point(5, 2)));
            Assert.True(AnnotationGeometry2D.SegmentsIntersect(a, b, new AnnotationGeometry2D.Point(8, 0), new AnnotationGeometry2D.Point(12, 0)));
            Assert.False(AnnotationGeometry2D.SegmentsWithinDistance(a, b, new AnnotationGeometry2D.Point(0, 2), new AnnotationGeometry2D.Point(10, 2), 1));
            Assert.True(AnnotationGeometry2D.SegmentsWithinDistance(a, b, new AnnotationGeometry2D.Point(0, 0.5), new AnnotationGeometry2D.Point(10, 0.5), 1));
            var closest = AnnotationGeometry2D.ClosestPoint(a, b, new AnnotationGeometry2D.Point(15, 2));
            Assert.Equal(10, closest.X); Assert.Equal(0, closest.Y);
        }
    }
}
