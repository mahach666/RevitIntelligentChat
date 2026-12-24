using System;
using System.Threading;
using System.Threading.Tasks;
using NetIntelligentChat.Core.Tools;
using RevitIntelligentChat.Core.Revit;
using Xunit;

namespace RevitIntelligentChat.Core.Tests
{
    public sealed class BackgroundCalculationTests
    {
        [Theory]
        [InlineData(0)]
        [InlineData(3)]
        public async Task RunsOnceAfterTheCalculationEnds(int busyAttempts)
        {
            var attempts = 0;
            var result = await DocumentExport.WhenCalculatedAsync(
                () => Task.FromResult(attempts++ < busyAttempts ? (true, null) : (false, "done")), 10, TimeSpan.Zero, CancellationToken.None);

            Assert.Equal("done", result);
            Assert.Equal(busyAttempts + 1, attempts);
        }

        [Fact]
        public async Task GivesUpWhenTheCalculationDoesNotEnd()
        {
            var attempts = 0;
            var error = await Assert.ThrowsAsync<ToolFailure>(() => DocumentExport.WhenCalculatedAsync(
                () => { attempts++; return Task.FromResult((true, "unused")); }, 3, TimeSpan.Zero, CancellationToken.None));

            Assert.Contains("still calculating", error.Message);
            Assert.Equal(3, attempts);
        }

        [Fact]
        public async Task DoesNotRepeatAFailedOperation()
        {
            var attempts = 0;
            await Assert.ThrowsAsync<ToolFailure>(() => DocumentExport.WhenCalculatedAsync<string>(
                () => { attempts++; throw new ToolFailure("export failed"); }, 3, TimeSpan.Zero, CancellationToken.None));

            Assert.Equal(1, attempts);
        }

        [Fact]
        public async Task StopsWaitingWhenCancelled()
        {
            using var cancellation = new CancellationTokenSource();
            var waiting = DocumentExport.WhenCalculatedAsync(() => Task.FromResult((true, "unused")), 10, TimeSpan.FromMinutes(1), cancellation.Token);
            cancellation.Cancel();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting);
        }

        [Theory]
        [InlineData("dwg", true)]
        [InlineData("pdf", true)]
        [InlineData("nwc", true)]
        [InlineData("ifc", false)]
        [InlineData("image", false)]
        public void OnlyFormatsRefusedByRevitWait(string format, bool waits) =>
            Assert.Equal(waits, DocumentExport.WaitsForCalculation(format));
    }
}
