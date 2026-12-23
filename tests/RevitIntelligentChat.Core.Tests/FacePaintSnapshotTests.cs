using Newtonsoft.Json.Linq;
using RevitIntelligentChat.Core.Revit;
using Xunit;

namespace RevitIntelligentChat.Core.Tests
{
    public sealed class FacePaintSnapshotTests
    {
        [Fact]
        public void MovingAnInnerLoopChangesSignatureEvenWhenAreaAndOuterBoundsAreUnchanged()
        {
            var before = JArray.Parse("[[[[0,0,0],[10,0,0]],[[10,0,0],[10,10,0]],[[10,10,0],[0,10,0]],[[0,10,0],[0,0,0]]],[[[2,2,0],[3,2,0]],[[3,2,0],[3,3,0]],[[3,3,0],[2,3,0]],[[2,3,0],[2,2,0]]]]");
            var after = JArray.Parse("[[[[0,0,0],[10,0,0]],[[10,0,0],[10,10,0]],[[10,10,0],[0,10,0]],[[0,10,0],[0,0,0]]],[[[4,4,0],[5,4,0]],[[5,4,0],[5,5,0]],[[5,5,0],[4,5,0]],[[4,5,0],[4,4,0]]]]");
            Assert.Equal(FacePaintSnapshot.BoundaryHash(before), FacePaintSnapshot.BoundaryHash((JArray)before.DeepClone()));
            Assert.NotEqual(FacePaintSnapshot.BoundaryHash(before), FacePaintSnapshot.BoundaryHash(after));
        }
    }
}
