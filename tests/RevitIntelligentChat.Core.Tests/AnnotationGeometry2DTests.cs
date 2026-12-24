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
