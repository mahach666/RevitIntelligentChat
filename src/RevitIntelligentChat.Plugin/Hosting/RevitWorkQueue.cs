using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace RevitIntelligentChat.Plugin.Hosting
{
    internal sealed class RevitWorkQueue<TContext> : IDisposable
    {
        private sealed class WorkItem
        {
            public Func<TContext, CancellationToken, object> Work;
            public CancellationToken Cancellation;
            public bool EndsPass;
            public LinkedListNode<WorkItem> Node;
            public readonly TaskCompletionSource<object> Completion =
                new TaskCompletionSource<object>(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        private readonly object _gate = new object();
        private readonly LinkedList<WorkItem> _pending = new LinkedList<WorkItem>();
        private readonly Func<Action, Task> _postToUi;
        private readonly Action _raise;
        private bool _scheduled;
        private bool _disposed;

        public RevitWorkQueue(Func<Action, Task> postToUi, Action raise)
        {
            _postToUi = postToUi ?? throw new ArgumentNullException(nameof(postToUi));
            _raise = raise ?? throw new ArgumentNullException(nameof(raise));
        }

        /// <param name="endsPass">Nothing else runs in the same event after this work: Revit gets the chance to clean up what the work left open.</param>
        public async Task<T> InvokeAsync<T>(Func<TContext, CancellationToken, T> work, CancellationToken cancellation, bool endsPass = false)
        {
            if (work == null)
                throw new ArgumentNullException(nameof(work));
            cancellation.ThrowIfCancellationRequested();

            var item = new WorkItem { Work = (context, token) => work(context, token), Cancellation = cancellation, EndsPass = endsPass };
            bool schedule;
            lock (_gate)
            {
                if (_disposed)
                    throw new ObjectDisposedException(nameof(RevitWorkQueue<TContext>));
                item.Node = _pending.AddLast(item);
                schedule = !_scheduled;
                _scheduled = true;
            }

            using (cancellation.Register(() => CancelPending(item)))
            {
                if (schedule)
                    _ = ScheduleAsync();
                return (T)await item.Completion.Task.ConfigureAwait(false);
            }
        }

        private async Task ScheduleAsync()
        {
            try
            {
                await _postToUi(() =>
                {
                    lock (_gate)
                    {
                        if (_pending.Count == 0)
                        {
                            _scheduled = false;
                            return;
                        }
                        // Raise on the UI dispatcher after any prior ExternalEvent handler has returned.
                        _raise();
                    }
                }).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                lock (_gate)
                    FailPending(new InvalidOperationException("Revit could not schedule the action.", ex));
            }
        }

        private void CancelPending(WorkItem item)
        {
            lock (_gate)
            {
                // Once claimed by Execute, only the running operation can decide whether it stopped.
                if (item.Node.List == null)
                    return;
                _pending.Remove(item.Node);
                item.Completion.TrySetCanceled();
            }
        }

        public void Execute(TContext context)
        {
            while (true)
            {
                WorkItem item;
                lock (_gate)
                {
                    if (_pending.Count == 0)
                    {
                        _scheduled = false;
                        return;
                    }
                    item = _pending.First.Value;
                    _pending.RemoveFirst();
                }

                try
                {
                    item.Cancellation.ThrowIfCancellationRequested();
                    var result = item.Work(context, item.Cancellation);
                    item.Completion.TrySetResult(result);
                }
                catch (OperationCanceledException) when (item.Cancellation.IsCancellationRequested)
                {
                    item.Completion.TrySetCanceled();
                }
                catch (Exception ex)
                {
                    item.Completion.TrySetException(ex);
                }

                if (!item.EndsPass)
                    continue;
                lock (_gate)
                {
                    if (_pending.Count == 0)
                    {
                        _scheduled = false;
                        return;
                    }
                }
                _ = ScheduleAsync();
                return;
            }
        }

        public void Dispose()
        {
            lock (_gate)
            {
                _disposed = true;
                FailPending(new ObjectDisposedException(nameof(RevitWorkQueue<TContext>)));
            }
        }

        private void FailPending(Exception error)
        {
            foreach (var item in _pending)
                item.Completion.TrySetException(error);
            _pending.Clear();
            _scheduled = false;
        }
    }
}
