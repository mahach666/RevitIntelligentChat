using System;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;
using Autodesk.Revit.UI;

namespace RevitIntelligentChat.Plugin.Hosting
{
    /// <summary>
    /// Dispatches Revit API calls to the Revit main thread via ExternalEvent. The agent invokes tools from a background thread,
    /// while the Revit API may only be touched inside the Revit context (the external event's Execute).
    /// </summary>
    internal sealed class RevitApiExecutor : IExternalEventHandler
    {
        private sealed class WorkItem
        {
            public Func<UIApplication, CancellationToken, object> Work;
            public TaskCompletionSource<object> Completion;
            public CancellationToken Cancellation;
        }

        private readonly ConcurrentQueue<WorkItem> _queue = new ConcurrentQueue<WorkItem>();
        private ExternalEvent _externalEvent;

        private RevitApiExecutor()
        {
        }

        /// <summary>Created on the Revit main thread (in the command that opens the chat).</summary>
        public static RevitApiExecutor CreateOnUiThread()
        {
            var executor = new RevitApiExecutor();
            executor._externalEvent = ExternalEvent.Create(executor);
            return executor;
        }

        public async Task<T> InvokeAsync<T>(Func<UIApplication, CancellationToken, T> work, CancellationToken cancellation)
        {
            if (work == null)
                throw new ArgumentNullException(nameof(work));
            var completion = new TaskCompletionSource<object>(TaskCreationOptions.RunContinuationsAsynchronously);
            var item = new WorkItem { Work = (app, token) => work(app, token), Completion = completion, Cancellation = cancellation };
            _queue.Enqueue(item);
            try
            {
                _externalEvent.Raise();
            }
            catch (Exception ex) when (ex is InvalidOperationException || ex is ObjectDisposedException)
            {
                throw new InvalidOperationException("Revit cannot execute the action right now (the Revit window is busy or closing).", ex);
            }
            using (cancellation.CanBeCanceled ? cancellation.Register(() => completion.TrySetCanceled()) : default(CancellationTokenRegistration))
            {
                var result = await completion.Task.ConfigureAwait(false);
                return result == null ? default(T) : (T)result;
            }
        }

        public void Execute(UIApplication app)
        {
            WorkItem item;
            while (_queue.TryDequeue(out item))
            {
                if (item.Completion.Task.IsCompleted)
                    continue;
                if (item.Cancellation.IsCancellationRequested)
                {
                    item.Completion.TrySetCanceled();
                    continue;
                }
                try
                {
                    var result = item.Work(app, item.Cancellation);
                    item.Completion.TrySetResult(result);
                }
                catch (Exception ex)
                {
                    item.Completion.TrySetException(ex);
                }
            }
            if (!_queue.IsEmpty)
            {
                try
                {
                    _externalEvent.Raise();
                }
                catch (Exception ex) when (ex is InvalidOperationException || ex is ObjectDisposedException)
                {
                    // Revit is closing: remaining calls will be cancelled via their tokens
                }
            }
        }

        public string GetName() => "RevitIntelligentChat";
    }
}
