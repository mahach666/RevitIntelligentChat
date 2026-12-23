using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using RevitIntelligentChat.Plugin.Hosting;
using Xunit;

namespace RevitIntelligentChat.Core.Tests
{
    public sealed class RevitWorkQueueTests
    {
        [Fact]
        public async Task RejectedSignalFailsPendingWorkAndAllowsRetry()
        {
            var callbacks = new Queue<Action>();
            var reject = true;
            var executed = new List<int>();
            using var queue = new RevitWorkQueue<int>(callback =>
            {
                var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                callbacks.Enqueue(() =>
                {
                    try
                    {
                        callback();
                        completion.SetResult(true);
                    }
                    catch (Exception ex)
                    {
                        completion.SetException(ex);
                    }
                });
                return completion.Task;
            }, () =>
            {
                if (reject)
                    throw new InvalidOperationException("Denied");
            });

            var first = queue.InvokeAsync((context, ct) => { executed.Add(1); return 1; }, CancellationToken.None);
            var second = queue.InvokeAsync((context, ct) => { executed.Add(2); return 2; }, CancellationToken.None);
            Assert.Single(callbacks);
            callbacks.Dequeue()();
            var failed = await Assert.ThrowsAsync<InvalidOperationException>(() => first.WaitAsync(TimeSpan.FromSeconds(5)));
            Assert.Equal("Denied", failed.InnerException.Message);
            await Assert.ThrowsAsync<InvalidOperationException>(() => second.WaitAsync(TimeSpan.FromSeconds(5)));
            queue.Execute(0);
            Assert.Empty(executed);

            reject = false;
            var third = queue.InvokeAsync((context, ct) => { executed.Add(3); return context; }, CancellationToken.None);
            callbacks.Dequeue()();
            queue.Execute(42);
            Assert.Equal(42, await third.WaitAsync(TimeSpan.FromSeconds(5)));
            Assert.Equal(new[] { 3 }, executed);
        }

        [Fact]
        public async Task CancelPendingWorkDoesNotRunIt()
        {
            using var cancellation = new CancellationTokenSource();
            using var queue = new RevitWorkQueue<int>(callback => { callback(); return Task.CompletedTask; }, () => { });
            var ran = false;
            var pending = queue.InvokeAsync((context, ct) => { ran = true; return context; }, cancellation.Token);
            cancellation.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
            queue.Execute(42);
            Assert.False(ran);
        }

        [Fact]
        public async Task CancelRunningWorkWaitsForItsActualResult()
        {
            using var cancellation = new CancellationTokenSource();
            using var queue = new RevitWorkQueue<int>(callback => { callback(); return Task.CompletedTask; }, () => { });
            using var started = new ManualResetEventSlim();
            using var finish = new ManualResetEventSlim();
            var result = queue.InvokeAsync((context, ct) =>
            {
                started.Set();
                if (!finish.Wait(TimeSpan.FromSeconds(5)))
                    throw new TimeoutException();
                return context;
            }, cancellation.Token);
            var running = Task.Run(() => queue.Execute(42));
            try
            {
                Assert.True(started.Wait(TimeSpan.FromSeconds(5)));
                cancellation.Cancel();
                Assert.False(result.IsCompleted);
            }
            finally
            {
                finish.Set();
            }

            Assert.Equal(42, await result.WaitAsync(TimeSpan.FromSeconds(5)));
            await running;
        }

        [Fact]
        public async Task WorkThatEndsThePassLeavesTheRestToTheNextEvent()
        {
            var raised = 0;
            var executed = new List<int>();
            using var queue = new RevitWorkQueue<int>(callback => { callback(); return Task.CompletedTask; }, () => raised++);
            var first = queue.InvokeAsync((context, ct) => { executed.Add(1); return 1; }, CancellationToken.None, endsPass: true);
            var second = queue.InvokeAsync((context, ct) => { executed.Add(2); return 2; }, CancellationToken.None);
            Assert.Equal(1, raised);
            queue.Execute(0);
            Assert.Equal(1, await first.WaitAsync(TimeSpan.FromSeconds(5)));
            Assert.Equal(new[] { 1 }, executed);
            Assert.Equal(2, raised);
            queue.Execute(0);
            Assert.Equal(2, await second.WaitAsync(TimeSpan.FromSeconds(5)));

            // The last one of a pass: the next work has to raise the event itself.
            var third = queue.InvokeAsync<int>((context, ct) => throw new InvalidOperationException("failed"), CancellationToken.None, endsPass: true);
            queue.Execute(0);
            await Assert.ThrowsAsync<InvalidOperationException>(() => third.WaitAsync(TimeSpan.FromSeconds(5)));
            var fourth = queue.InvokeAsync((context, ct) => 4, CancellationToken.None);
            Assert.Equal(4, raised);
            queue.Execute(0);
            Assert.Equal(4, await fourth.WaitAsync(TimeSpan.FromSeconds(5)));
        }

        [Fact]
        public async Task ShutdownFailsQueuedAndNewCalls()
        {
            var queue = new RevitWorkQueue<int>(callback => { callback(); return Task.CompletedTask; }, () => { });
            var pending = queue.InvokeAsync((context, ct) => context, CancellationToken.None);
            queue.Dispose();
            await Assert.ThrowsAsync<ObjectDisposedException>(() => pending);
            await Assert.ThrowsAsync<ObjectDisposedException>(() =>
                queue.InvokeAsync((context, ct) => context, CancellationToken.None));
        }
    }
}
