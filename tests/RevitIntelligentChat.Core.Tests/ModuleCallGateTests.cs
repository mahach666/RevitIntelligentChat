using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using RevitIntelligentChat.Plugin.Hosting;
using Xunit;

namespace RevitIntelligentChat.Core.Tests
{
    public sealed class ModuleCallGateTests
    {
        private static object Inside(ModuleCallGate gate, Func<object, object> action, string options = null) =>
            gate.TryRunInside(action, options, out var result) ? result : "not inside";

        [Fact]
        public void WorkFromInsideRunsAtOnceWithTheSameState()
        {
            var gate = new ModuleCallGate();
            Assert.Equal("not inside", Inside(gate, s => s));
            Assert.Equal("state!", gate.Run(outer => Inside(gate, inner => inner + "!"), "state", null));
            Assert.Equal("not inside", Inside(gate, s => s));
        }

        [Fact]
        public void WorkFromInsideIsRefusedOnAnotherThread()
        {
            var gate = new ModuleCallGate();
            Exception error = null;
            gate.Run(outer =>
            {
                // Not Task.Run: a task somebody waits for may run on the waiting thread, and there it is allowed.
                var other = new Thread(() => error = Record.Exception(() => Inside(gate, s => s)));
                other.Start();
                other.Join();
                return null;
            }, "state", null);
            Assert.Contains("another thread", Assert.IsType<InvalidOperationException>(error).Message);
        }

        [Fact]
        public async Task ATaskThatOutlivesTheWorkTakesItsTurnAgain()
        {
            var gate = new ModuleCallGate();
            using var ended = new ManualResetEventSlim();
            Task<object> later = null;
            gate.Run(state =>
            {
                later = Task.Run(() => { ended.Wait(TimeSpan.FromSeconds(5)); return Inside(gate, s => s); });
                return null;
            }, "state", null);
            ended.Set();
            Assert.Equal("not inside", await later);
        }

        [Fact]
        public void AnOptionOfTheInnerCallMustBeTheOneOfTheOuter()
        {
            var gate = new ModuleCallGate();
            Assert.Throws<InvalidOperationException>(() => gate.Run(outer => Inside(gate, s => s, "special"), "state", null));
            Assert.Equal("state", gate.Run(outer => Inside(gate, s => s, "special"), "state", "special"));
        }

        [Fact]
        public void WorkThatReturnsATaskIsRefused()
        {
            var gate = new ModuleCallGate();
            Assert.Throws<InvalidOperationException>(() => gate.Run(state => Task.FromResult(1), "state", null));
            Assert.Equal("not inside", Inside(gate, s => s)); // the failed visit is over
        }

        [Fact]
        public async Task VisitsDoNotOverlapAndAWaitingOneCanBeCancelled()
        {
            var gate = new ModuleCallGate();
            var order = new List<string>();
            var finish = new TaskCompletionSource<object>(TaskCreationOptions.RunContinuationsAsynchronously);
            var first = gate.InTurnAsync(async () => { order.Add("first starts"); await finish.Task; order.Add("first ends"); return 1; }, CancellationToken.None);
            using var stop = new CancellationTokenSource();
            var cancelled = gate.InTurnAsync(() => { order.Add("cancelled ran"); return Task.FromResult<object>(2); }, stop.Token);
            var third = gate.InTurnAsync(() => { order.Add("third"); return Task.FromResult<object>(3); }, CancellationToken.None);
            stop.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cancelled);
            Assert.False(third.IsCompleted);
            finish.SetResult(null);
            Assert.Equal(1, await first.WaitAsync(TimeSpan.FromSeconds(5)));
            Assert.Equal(3, await third.WaitAsync(TimeSpan.FromSeconds(5)));
            Assert.Equal(new[] { "first starts", "first ends", "third" }, order);
        }

        [Fact]
        public async Task AFailedVisitLetsTheNextOneIn()
        {
            var gate = new ModuleCallGate();
            await Assert.ThrowsAsync<InvalidOperationException>(() => gate.InTurnAsync(() => throw new InvalidOperationException(), CancellationToken.None));
            Assert.Equal(1, await gate.InTurnAsync(() => Task.FromResult<object>(1), CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5)));
        }
    }
}
