using System;
using System.IO;
using NetIntelligentChat.Core.Tools;
using RevitIntelligentChat.Core.Revit;
using Xunit;

namespace RevitIntelligentChat.Core.Tests
{
    public sealed class DocumentExportTests : IDisposable
    {
        private readonly string _folder = Directory.CreateTempSubdirectory("ric-export-").FullName;

        public void Dispose() => Directory.Delete(_folder, true);

        private string Write(string name, string content = "export")
        {
            var path = Path.Combine(_folder, name);
            File.WriteAllText(path, content);
            return path;
        }

        [Fact]
        public void NamedSetupCannotFallBackToDefaults()
        {
            var selected = new object();
            Assert.Same(selected, DocumentExport.ResolveSetup("CAD", name => name == "CAD" ? selected : null));
            Assert.Throws<ToolFailure>(() => DocumentExport.ResolveSetup<object>("deleted", _ => null));
            Assert.NotNull(DocumentExport.ResolveSetup<object>(null, _ => throw new InvalidOperationException()));
        }

        [Fact]
        public void UnchangedFileAndConcurrentPrefixCollisionAreNotSuccess()
        {
            Write("A1.nwc");
            var output = new ExportOutput(_folder, "A1", "nwc", 0);
            Write("A10.nwc");
            Write("A1 - Other.nwc");
            Write("A1.txt");
            Assert.Throws<ToolFailure>(() => output.Verify(true));
        }

        [Fact]
        public void ChangedSizeCountsEvenWhenTimestampIsPreserved()
        {
            var file = Write("A1.ifc", "old");
            var timestamp = File.GetLastWriteTimeUtc(file);
            var output = new ExportOutput(_folder, "A1", "ifc", 0);
            Write("A1.ifc", "replacement");
            File.SetLastWriteTimeUtc(file, timestamp);
            Assert.Equal(file, Assert.Single(output.Verify(true)));
        }

        [Fact]
        public void SameSizeReplacementWithNewTimestampIsDetected()
        {
            var path = Write("A1.pdf", "old");
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddDays(-1));
            var output = new ExportOutput(_folder, "A1", "pdf", 2);
            Write("A1.pdf", "new");
            Write("A1 Other.pdf");
            Assert.Equal(path, Assert.Single(output.Verify(true)));
        }

        [Fact]
        public void ExporterMayKeepAnAlreadyPresentExtension()
        {
            var output = new ExportOutput(_folder, "A1.nwc", "nwc", 0);
            var path = Write("A1.nwc");
            Assert.Equal(path, Assert.Single(output.Verify(true)));
        }

        [Theory]
        [InlineData("pdf", "A1.pdf")]
        [InlineData("dwf", "A1-Sheet-A001-TitleSheet.dwf")]
        [InlineData("dwfx", "A1-Sheet-A001-TitleSheet.dwfx")]
        [InlineData("fbx", "A1.fbx")]
        public void PartialExportListsOnlyNewOrChangedPrimaryFiles(string format, string name)
        {
            var old = Write("A1 - Old." + format);
            var output = new ExportOutput(_folder, "A1", format, 2);
            var written = Write(name);
            var other = Write("A10." + format);
            var log = Write("A1.log");
            var failure = Assert.Throws<ToolFailure>(() => output.Verify(false));
            Assert.Contains(written, failure.Message);
            Assert.DoesNotContain(old, failure.Message);
            Assert.DoesNotContain(other, failure.Message);
            Assert.DoesNotContain(log, failure.Message);
        }

        [Fact]
        public void FailedExportDistinguishesOverwrittenAndEmptyFiles()
        {
            Write("A1-Sheet-A001-TitleSheet.dwf", "old");
            var output = new ExportOutput(_folder, "A1", "dwf", 3);
            var changed = Write("A1-Sheet-A001-TitleSheet.dwf", "replacement");
            var empty = Write("A1-Sheet-A101-SitePlan.dwf", "");
            var failure = Assert.Throws<ToolFailure>(() => output.Verify(false));
            Assert.Contains(changed, failure.Message);
            Assert.Contains(empty + " (empty)", failure.Message);
        }

        [Fact]
        public void FailedDgnWithoutOutputKeepsTheSeedHint()
        {
            var output = new ExportOutput(_folder, "A1", "dgn", 1);
            var failure = Assert.Throws<ToolFailure>(() => output.Verify(false));
            Assert.Contains("No new or changed", failure.Message);
            Assert.Contains("seed", failure.Message);
        }

        [Fact]
        public void PreviewRequiresPrintableViewsForDrawingAndShapeExporters()
        {
            foreach (var format in new[] { "pdf", "dwg", "dxf", "dgn", "dwf", "dwfx", "sat", "stl", "obj", "step" })
                Assert.True(DocumentExport.RequiresPrintableView(format), format);
            foreach (var format in new[] { "image", "nwc", "fbx", "ifc", "gbxml" })
                Assert.False(DocumentExport.RequiresPrintableView(format), format);
        }

        [Fact]
        public void FailedOrEmptyExportNeverReportsSuccess()
        {
            var output = new ExportOutput(_folder, "A1", "dwfx", 1);
            Write("A1.dwfx", "");
            Assert.Throws<ToolFailure>(() => output.Verify(true));
            Write("A1.dwfx");
            Assert.Throws<ToolFailure>(() => output.Verify(false));
        }

        [Fact]
        public void SnapshotFailureCannotMasqueradeAsAnEmptyDirectory()
        {
            var missing = Path.Combine(_folder, "missing");
            Assert.Throws<ToolFailure>(() => new ExportOutput(missing, "A1", "nwc", 0));
            Directory.CreateDirectory(missing);
            var output = new ExportOutput(missing, "A1", "nwc", 0);
            Directory.Delete(missing);
            Assert.Throws<ToolFailure>(() => output.Verify(true));
        }

        [Theory]
        [InlineData("dwg", "A1-Sheet - A001 - Title Sheet.dwg")]
        [InlineData("dxf", "A1-Floor Plan - Level 1.dxf")]
        [InlineData("dwf", "A1-Sheet-A001-TitleSheet.dwf")]
        [InlineData("dwfx", "A1-Sheet-A001-TitleSheet.dwfx")]
        [InlineData("sat", "A1 - 3D View - Solar Analysis.sat")]
        [InlineData("fbx", "A1.fbx")]
        public void RevitSetNamesRespectPrefixAndIgnoreStaleOrEmptyFiles(string format, string name)
        {
            Write("A1-Old." + format);
            var output = new ExportOutput(_folder, "A1", format, 2);
            Write("A10-Sheet." + format);
            Write("A1-Empty." + format, "");
            Write("A1-Sheet.log");
            Assert.Throws<ToolFailure>(() => output.Verify(true));
            Assert.Equal(Write(name), Assert.Single(output.Verify(true)));
        }

        [Fact]
        public void SheetSetIncludesSeparateDrawingsOfItsViews()
        {
            var output = new ExportOutput(_folder, "A1", "dwg", 2);
            var first = Write("A1-Sheet - A001 - Title Sheet.dwg");
            var second = Write("A1-Sheet - A101 - Site Plan.dwg");
            var view = Write("A1-Sheet - A101 - Site Plan-Floor Plan - Site.DWG");
            Write("A1-Sheet - A101 - Site Plan.txt");
            Assert.Equal(new[] { first, view, second }, output.Verify(true));
        }

        [Theory]
        [InlineData("dwg", "A-1-2-Floor Plan - Level 1.dwg")]
        [InlineData("dgn", "A-1-2-Floor Plan - Level 1.dgn")]
        [InlineData("dwf", "A-1-2-FloorPlan-Level1.dwf")]
        [InlineData("sat", "A-1-2 - 3D View - Solar Analysis.sat")]
        public void RevitReplacesDotsOfTheBaseNameInSets(string format, string name)
        {
            var output = new ExportOutput(_folder, "A.1.2", format, 2);
            Write("A-1-20-Other." + format);
            Assert.Equal(Write(name), Assert.Single(output.Verify(true)));
        }

        [Fact]
        public void SingleSheetIncludesSeparateDrawingsOfItsViews()
        {
            var output = new ExportOutput(_folder, "A1", "dwg", 1);
            var view = Write("A1-Floor Plan - Site.dwg");
            var sheet = Write("A1.dwg");
            Write("A10.dwg");
            Assert.Equal(new[] { view, sheet }, output.Verify(true));
        }

        [Fact]
        public void ImageMustMatchSelectedView()
        {
            var output = new ExportOutput(_folder, "A1", "image", 1, " - Floor Plan - Level 1");
            Write("A1.png");
            Write("A1 -  - Floor Plan - Level 1.png");
            Write("A1 - Floor Plan - Level 10.png");
            Write("A10 - Floor Plan - Level 1.png");
            var path = Write("A1 - Floor Plan - Level 1.png");
            Assert.Equal(path, Assert.Single(output.Verify(true)));
        }

        [Theory]
        [InlineData("gbxml", "xml")]
        [InlineData("step", "stp")]
        [InlineData("step", "step")]
        [InlineData("pdf", "PDF")]
        [InlineData("nwc", "nwc")]
        public void DetectsPrimaryFileWithDottedBaseName(string format, string extension)
        {
            var output = new ExportOutput(_folder, "A1.v2", format, 1);
            var path = Write("A1.v2." + extension);
            Assert.Equal(path, Assert.Single(output.Verify(true)));
        }
    }
}
