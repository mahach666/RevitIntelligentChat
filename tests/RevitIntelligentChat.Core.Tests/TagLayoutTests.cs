using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using RevitIntelligentChat.Core.Revit;
using Xunit;
using Box = RevitIntelligentChat.Core.Revit.TagLayout.Box;
using Label = RevitIntelligentChat.Core.Revit.TagLayout.Label;
using Obstacle = RevitIntelligentChat.Core.Revit.TagLayout.Obstacle;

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
        public void LeaderMayExitContainingNoteButLabelMustClearIt()
        {
            var note = new Box(-30, -5, 30, 5);
            var labels = new[] { new Label(3, 0, 0, 10, 4) };
            var placed = Assert.Single(Plan(labels, notes: new[] { note }));
            Assert.False(note.Overlaps(placed.Bounds));
            Assert.Empty(Plan(labels, note, notes: new[] { note }));
        }

        [Fact]
        public void LeaderMayCrossGeometryButCannotCrossAnotherAnnotation()
        {
            var crop = new Box(0, -10, 20, 10);
            var barrier = new Box(1, -10, 2, 10);
            var labels = new[] { new Label(3, 0, 0, 10, 4) };
            Assert.Single(Plan(labels, crop, objects: new[] { barrier }));
            Assert.Empty(Plan(labels, crop, notes: new[] { new Box(-1, -1, 1, 1), barrier }));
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
            Assert.Equal(new long[] { 3, first, first + 1 }, positions.Select(p => p.Label.Id));
            Assert.False(positions[1].Bounds.Overlaps(positions[2].Bounds));
            Assert.NotEqual((positions[1].ElbowX, positions[1].ElbowY), (positions[2].ElbowX, positions[2].ElbowY));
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

        [Theory]
        [InlineData(30)]
        [InlineData(45)]
        [InlineData(135)]
        public void RotatedLabelKeepsItsPaperSizeAndCentre(int angle)
        {
            double r = angle * Math.PI / 180, c = Math.Cos(r), s = Math.Sin(r);
            double x = 20 * Math.Abs(c) + 4 * Math.Abs(s), y = 20 * Math.Abs(s) + 4 * Math.Abs(c);
            double w = x * Math.Abs(c) + y * Math.Abs(s), h = x * Math.Abs(s) + y * Math.Abs(c);
            var projected = new Box(30 - w / 2, 10 - h / 2, 30 + w / 2, 10 + h / 2);
            var box = TagLayout.LabelBounds(projected, new[] { c, s, 0 }, new[] { -s, c, 0 },
                new[] { x, y, 0 }, () => angle == 30 ? throw new InvalidOperationException() : (20, 4));
            Assert.Equal(20, box.Left, 6);
            Assert.Equal(40, box.Right, 6);
            Assert.Equal(8, box.Bottom, 6);
            Assert.Equal(12, box.Top, 6);
        }

        [Fact]
        public void ObliqueViewRecoversLabelFromThreeModelExtents()
        {
            double c = Math.Sqrt(0.5), s = Math.Sqrt(1.0 / 6);
            var box = TagLayout.LabelBounds(new Box(-15, -14, 15, 14),
                new[] { c, -c, 0 }, new[] { s, s, 2 * s },
                new[] { 20 * c + 4 * s, 20 * c + 4 * s, 8 * s }, () => null);
            Assert.Equal(10, box.Right, 6);
            Assert.Equal(2, box.Top, 6);
        }

        [Fact]
        public void InconsistentOrAmbiguousMeasurementsKeepConservativeBounds()
        {
            var box = new Box(-12, -12, 12, 12);
            double c = Math.Sqrt(0.5);
            var right = new[] { c, c, 0 };
            var up = new[] { -c, c, 0 };
            var size = new[] { 24 * c, 24 * c, 0 };
            Assert.Equal(box, TagLayout.LabelBounds(box, right, up, size, () => null));
            Assert.Equal(box, TagLayout.LabelBounds(box, right, up, size, () => (12, 3)));
        }

        [Theory]
        [InlineData(0, 0, 10, 6)]
        [InlineData(0, 90, 6, 10)]
        [InlineData(30, 0, 10, 6)]
        [InlineData(30, 90, 6, 10)]
        [InlineData(0, 30, 11.660254, 10.196152)]
        [InlineData(20, 10, 10.889966, 7.645328)]
        public void TurnedLabelIsEnclosedAlongTheViewAxes(int view, int label, double width, double height)
        {
            // A two-line label of 10 x 6 mm; Revit gives only its extents along the model axes.
            double v = view * Math.PI / 180, a = (view + label) * Math.PI / 180;
            double x = 10 * Math.Abs(Math.Cos(a)) + 6 * Math.Abs(Math.Sin(a)), y = 10 * Math.Abs(Math.Sin(a)) + 6 * Math.Abs(Math.Cos(a));
            var box = TagLayout.TurnedLabelBounds(new Box(-7, 3, 13, 23), new[] { Math.Cos(v), Math.Sin(v), 0 },
                new[] { -Math.Sin(v), Math.Cos(v), 0 }, new[] { x, y, 0 }, label * Math.PI / 180);
            Assert.True(box.HasValue);
            Assert.Equal(3 - width / 2, box.Value.Left, 5);
            Assert.Equal(3 + width / 2, box.Value.Right, 5);
            Assert.Equal(13 - height / 2, box.Value.Bottom, 5);
            Assert.Equal(13 + height / 2, box.Value.Top, 5);
        }

        [Fact]
        public void LabelAt45DegreesToTheModelHasNoKnownBounds()
        {
            double c = Math.Sqrt(0.5);
            Assert.Null(TagLayout.TurnedLabelBounds(new Box(-9, -9, 9, 9), new[] { c, c, 0 }, new[] { -c, c, 0 }, new[] { 16 * c, 16 * c, 0 }, 0));
        }

        [Fact]
        public void LocalFailureAllowsOnlyUnchangedSurvivorsOfTheConfirmedPlan()
        {
            var approved = JObject.Parse("{viewId:1,placements:[{elementId:2},{elementId:3,x:7}],problems:[]}");
            var retry = JObject.Parse("{viewId:1,placements:[{elementId:3,x:7}],problems:[{elementId:2}]}");
            var failed = new HashSet<long> { 2 };
            Assert.False(TagLayout.StillApproved(approved, retry, new HashSet<long>()));
            Assert.True(TagLayout.StillApproved(approved, retry, failed));
            retry["placements"][0]["x"] = 8;
            Assert.False(TagLayout.StillApproved(approved, retry, failed));
            retry["placements"][0]["x"] = 7;
            retry["viewId"] = 4;
            Assert.False(TagLayout.StillApproved(approved, retry, failed));
            Assert.False(TagLayout.StillApproved(approved, approved, failed));
        }

        [Theory]
        [InlineData(30)]
        [InlineData(45)]
        [InlineData(135)]
        public void OrientedObstacleRejectsActualIntersectionButNotItsEmptyBoundingBox(int angle)
        {
            double r = angle * Math.PI / 180, c = Math.Cos(r), s = Math.Sin(r);
            var obstacle = new Obstacle(new Box(-100, -2, 100, 2), c, s);
            Assert.True(obstacle.Overlaps(new Box(-1, -1, 1, 1)));
            // Far from the thin wall's axis, yet inside its inflated world-aligned enclosure.
            double x = -s * 20, y = c * 20;
            var label = new Box(x - 3, y - 2, x + 3, y + 2);
            Assert.False(obstacle.Overlaps(label));
            var enclosure = new Box(-100 * Math.Abs(c) - 2 * Math.Abs(s), -100 * Math.Abs(s) - 2 * Math.Abs(c),
                100 * Math.Abs(c) + 2 * Math.Abs(s), 100 * Math.Abs(s) + 2 * Math.Abs(c));
            Assert.True(enclosure.Overlaps(label));
        }

        [Theory]
        [InlineData(0)]
        [InlineData(30)]
        [InlineData(45)]
        public void TwentyFourDuctsOnRotatedPlanStillHaveFreeLabelPositions(int angle)
        {
            double r = angle * Math.PI / 180, c = Math.Cos(r), s = Math.Sin(r);
            var obstacles = new List<Obstacle>();
            var labels = new List<Label>();
            // A synthetic parallel network, with known free space between ducts.
            for (int i = 0; i < 24; i++)
            {
                double offset = (i - 11.5) * 28;
                obstacles.Add(new Obstacle(new Box(-110, offset - 2, 110, offset + 2), c, s));
                labels.Add(new Label(i + 1, -offset * s, offset * c, 12, 4));
            }
            var result = TagLayout.Plan(labels, null, obstacles, new List<Box>(), () => { });
            Assert.Equal(24, result.Count);
            Assert.All(result, p => Assert.DoesNotContain(obstacles, b => b.Overlaps(p.Bounds)));
            for (int i = 0; i < result.Count; i++)
                for (int j = i + 1; j < result.Count; j++)
                    Assert.False(result[i].Bounds.Overlaps(result[j].Bounds));
        }

        [Theory]
        [InlineData(0)]
        [InlineData(30)]
        [InlineData(45)]
        public void BuildsWallObstaclesFromFullModelWhenViewProvidesEmptySolids(int angle)
        {
            double r = angle * Math.PI / 180, c = Math.Cos(r), s = Math.Sin(r);
            var obstacles = new List<Obstacle>();
            var labels = new List<Label>();
            var oldObstacles = new List<Obstacle>();

            Obstacle Build(double offset, bool wall)
            {
                // Raw projected vertices and location curve, not a prebuilt OBB.
                (double X, double Y) Project(double a, double b) => (a * c - b * s, a * s + b * c);
                var vertices = new[] { Project(-110, offset - 2), Project(-110, offset + 2),
                    Project(110, offset - 2), Project(110, offset + 2) };
                // Revit model-axis bounds get projected into the view again.
                var bbox = vertices;
                var fallback = new Box(bbox.Min(p => p.X), bbox.Min(p => p.Y),
                    bbox.Max(p => p.X), bbox.Max(p => p.Y));
                TagLayout.GeometryStatus Solid(TagLayout.ModelObstacleBounds bounds)
                {
                    foreach (var p in vertices) bounds.Include(p.X, p.Y);
                    return TagLayout.GeometryStatus.Complete;
                }

                int fullReads = 0;
                var ob = TagLayout.BuildModelObstacle(fallback, 220 * c, 220 * s,
                    bounds => wall ? TagLayout.GeometryStatus.NoSolid : Solid(bounds),
                    bounds => { fullReads++; return Solid(bounds); },
                    out var refined, out var fullModel);
                Assert.True(refined);
                Assert.Equal(wall, fullModel);
                Assert.Equal(wall ? 1 : 0, fullReads);
                var centre = Project(0, offset);
                Assert.True(ob.Overlaps(new Box(centre.X - 1, centre.Y - 1, centre.X + 1, centre.Y + 1)));
                oldObstacles.Add(wall ? new Obstacle(fallback) : ob);
                return ob;
            }

            for (int i = 0; i < 24; i++)
            {
                double offset = (i - 11.5) * 42;
                obstacles.Add(Build(offset, false));
                labels.Add(new Label(i + 1, -offset * s, offset * c, 12, 4));
                if (i < 22) obstacles.Add(Build(offset + 21, true));
            }
            var result = TagLayout.Plan(labels, null, obstacles, new List<Box>(), () => { });
            Assert.Equal(24, result.Count);
            if (angle != 0) Assert.True(TagLayout.Plan(labels, null, oldObstacles, new List<Box>(), () => { }).Count < 24);
            Assert.All(result, p => Assert.DoesNotContain(obstacles, b => b.Overlaps(p.Bounds)));
        }

        [Fact]
        public void FullModelWallOutlineIncludesJoinedEndsAndViewCurves()
        {
            var obstacle = TagLayout.BuildModelObstacle(new Box(-110, -30, 110, 30), 100, 0,
                b => { b.Include(0, 4); return TagLayout.GeometryStatus.NoSolid; },
                b =>
                {
                    // Joined wall extends beyond both location-curve ends.
                    b.Include(-12, -2); b.Include(115, 2);
                    return TagLayout.GeometryStatus.Complete;
                }, out var refined, out var fullModel);
            Assert.True(refined);
            Assert.True(fullModel);
            Assert.True(obstacle.Overlaps(new Box(103, -1, 106, 1)));
            Assert.True(obstacle.Overlaps(new Box(-11, 3, -10, 3.5)));
            Assert.False(obstacle.Overlaps(new Box(4, 8, 9, 10)));
        }

        [Theory]
        [InlineData(1, 1, true)]
        [InlineData(1, 2, true)]
        [InlineData(2, 0, false)]
        public void IncompleteGeometryKeepsFallback(int viewStatus, int modelStatus, bool expectModel)
        {
            var fallback = new Box(-80, -80, 80, 80);
            int modelCalls = 0;
            var obstacle = TagLayout.BuildModelObstacle(fallback, 60, 60,
                b => { b.Include(0, 0); return (TagLayout.GeometryStatus)viewStatus; },
                b => { modelCalls++; b.Include(2, 3); return (TagLayout.GeometryStatus)modelStatus; },
                out var refined, out var fullModel);
            Assert.False(refined);
            Assert.False(fullModel);
            Assert.Equal(expectModel ? 1 : 0, modelCalls);
            Assert.True(obstacle.Overlaps(new Box(50, 50, 55, 55)));
        }

        [Theory]
        [InlineData(30)]
        [InlineData(45)]
        public void EmptyCurtainHostUsesEveryMemberBoxToRecoverRotatedPlan(int angle)
        {
            double radians = angle * Math.PI / 180, c = Math.Cos(radians), s = Math.Sin(radians);
            (double X, double Y) Project(double x, double y) => (x * c - y * s, x * s + y * c);
            var obstacles = new List<Obstacle>();
            var oldObstacles = new List<Obstacle>();
            var labels = new List<Label>();
            for (int n = 0; n < 24; n++)
            {
                double offset = (n - 11.5) * 42;
                var target = Project(0, offset);
                labels.Add(new Label(n + 1, target.X, target.Y, 12, 4));
                if (n >= 22) continue;
                double wall = offset + 21;
                // Physical member boxes in 3D model axes: the host returns no
                // solid in either view or full model. Panel and mullion IDs
                // are traversed through the same adapter as the real grid.
                var boxes = new Dictionary<long, (double X0, double X1, double Y0, double Y1, double Z0, double Z1)>
                {
                    [1] = (-110, 0, wall - 1, wall + 1, 0, 3),
                    [2] = (0, 110, wall - 1, wall + 1, 0, 3),
                    [3] = (-111, -109, wall - 2, wall + 2, 0, 3),
                    [4] = (109, 111, wall - 2, wall + 2, 0, 3)
                };
                var read = new List<long>();
                IEnumerable<(double X, double Y)> Read(long id)
                {
                    read.Add(id);
                    if (!boxes.TryGetValue(id, out var box)) return null;
                    // Eight points of each member's physical 3D bounding box,
                    // projected onto the actual rotated plan (Z drops out).
                    return Enumerable.Range(0, 8).Select(k =>
                        Project((k & 1) == 0 ? box.X0 : box.X1, (k & 2) == 0 ? box.Y0 : box.Y1));
                }
                var hostPoints = new[] { Project(-111, wall - 2), Project(-111, wall + 2),
                    Project(111, wall - 2), Project(111, wall + 2) };
                var fallback = new Box(hostPoints.Min(p => p.X), hostPoints.Min(p => p.Y),
                    hostPoints.Max(p => p.X), hostPoints.Max(p => p.Y));
                var ob = TagLayout.BuildModelObstacle(fallback, 222 * c, 222 * s,
                    _ => TagLayout.GeometryStatus.NoSolid,
                    b => TagLayout.MeasureCurtainMembers(b, true, new long[] { 1, 2 },
                        new long[] { 3, 4 }, Read), out bool refined, out bool model);
                Assert.True(refined && model);
                Assert.Equal(new long[] { 1, 2, 3, 4 }, read);
                var end = Project(110, wall);
                Assert.True(ob.Overlaps(new Box(end.X - 0.3, end.Y - 0.3, end.X + 0.3, end.Y + 0.3)));
                obstacles.Add(ob);
                oldObstacles.Add(new Obstacle(fallback));
            }
            var result = TagLayout.Plan(labels, null, obstacles, new List<Box>(), () => { });
            Assert.Equal(24, result.Count);
            Assert.True(TagLayout.Plan(labels, null, oldObstacles, new List<Box>(), () => { }).Count < 24);
            Assert.All(result, p => Assert.DoesNotContain(obstacles, b => b.Overlaps(p.Bounds)));
        }

        [Theory]
        [InlineData(0)]
        [InlineData(30)]
        [InlineData(45)]
        public void ConfirmedEmptyCurtainMemberDoesNotDiscardMeasuredAssembly(int angle)
        {
            double radians = angle * Math.PI / 180, c = Math.Cos(radians), s = Math.Sin(radians);
            (double X, double Y) Project(double x, double y) => (x * c - y * s, x * s + y * c);
            var fallback = new Box(-80, -80, 80, 80);
            var read = new List<long>();
            var obstacle = TagLayout.BuildModelObstacle(fallback, 40 * c, 40 * s,
                _ => TagLayout.GeometryStatus.NoSolid,
                b => TagLayout.MeasureCurtainMembers(b, true, new[] { 1L, 2L }, new[] { 3L }, id =>
                {
                    read.Add(id);
                    if (id == 1) return Array.Empty<(double X, double Y)>();
                    return Enumerable.Range(0, 8).Select(i => Project((i & 1) == 0 ? -20 : 20,
                        (i & 2) == 0 ? -1 : 1));
                }), out bool refined, out bool model);
            Assert.True(refined && model);
            Assert.Equal(new[] { 1L, 2L, 3L }, read);
            var p = Project(0, 0);
            Assert.True(obstacle.Overlaps(new Box(p.X - 0.5, p.Y - 0.5, p.X + 0.5, p.Y + 0.5)));
            p = Project(0, 20);
            Assert.False(obstacle.Overlaps(new Box(p.X - 0.5, p.Y - 0.5, p.X + 0.5, p.Y + 0.5)));
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void EmptyOrUnreadableCurtainNeverRefinesWithoutCompleteMeasuredMembers(bool allEmpty)
        {
            var fallback = new Box(-80, -80, 80, 80);
            var obstacle = TagLayout.BuildModelObstacle(fallback, 100, 100,
                _ => TagLayout.GeometryStatus.NoSolid,
                b => TagLayout.MeasureCurtainMembers(b, true, new[] { 1L, 2L, 3L }, Array.Empty<long>(),
                    id => allEmpty || id == 1 ? Array.Empty<(double X, double Y)>() :
                        id == 2 ? Enumerable.Range(0, 8).Select(i => (X: (double)i, Y: (double)i)) : null),
                out bool refined, out bool model);
            Assert.False(refined || model);
            Assert.True(obstacle.Overlaps(new Box(50, 50, 55, 55)));
        }

        [Theory]
        [InlineData(true, 0)]
        [InlineData(true, -1)]
        [InlineData(true, 2)]
        [InlineData(false, 1)]
        public void IncompleteOr3DCurtainUsesHostFallback(bool plan, long member)
        {
            var fallback = new Box(-80, -80, 80, 80);
            int calls = 0;
            var obstacle = TagLayout.BuildModelObstacle(fallback, 100, 100,
                _ => TagLayout.GeometryStatus.NoSolid,
                b => TagLayout.MeasureCurtainMembers(b, plan, new[] { 1L, member },
                    Array.Empty<long>(), id =>
                    {
                        calls++;
                        return id == 1 ? Enumerable.Range(0, 8).Select(k => (X: (double)k, Y: (double)k)) : null;
                    }), out bool refined, out bool model);
            Assert.False(refined || model);
            Assert.True(obstacle.Overlaps(new Box(50, 50, 55, 55)));
            Assert.Equal(plan && member == 2 ? 2 : 0, calls);
        }

        [Fact]
        public void CurtainMemberDeadlineAbortsInsteadOfReturningPartialOrFallback()
        {
            var read = new List<long>();
            Assert.Throws<TimeoutException>(() => TagLayout.BuildModelObstacle(new Box(-80, -80, 80, 80), 100, 100,
                _ => TagLayout.GeometryStatus.NoSolid,
                b => TagLayout.MeasureCurtainMembers(b, true, new long[] { 1, 2 }, new long[] { 3 },
                    id =>
                    {
                        read.Add(id);
                        return Enumerable.Range(0, 8).Select(k => (X: (double)k, Y: (double)k));
                    }, () =>
                    {
                        if (read.Count > 0) throw new TimeoutException("Preparation deadline");
                    }), out _, out _));
            Assert.Equal(new long[] { 1 }, read);
        }

        [Fact]
        public void ConservativeAlignedFallbackStillBlocksTheEnclosingRectangle()
        {
            var fallback = new Box(-50, -50, 50, 50);
            var label = new Label(1, 0, 0, 12, 4);
            Assert.Empty(TagLayout.Plan(new[] { label }, fallback, new List<Obstacle> { new Obstacle(fallback) },
                new List<Box>(), () => { }));
        }

        [Fact]
        public void BudgetExpiryInterruptsSearch()
        {
            Assert.Throws<TimeoutException>(() => TagLayout.Plan(new[] { new Label(1, 0, 0, 20, 4) }, null,
                new List<Box>(), new List<Box>(), () => throw new TimeoutException()));
        }
    }
}
