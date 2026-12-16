using System;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;
using Autodesk.Revit.UI;

namespace RevitIntelligentChat.Plugin.Hosting
{
    /// <summary>
    /// Переводит вызовы Revit API на главный поток Revit через ExternalEvent. Агент вызывает инструменты с фонового потока,
    /// а Revit API можно трогать только в контексте Revit (Execute внешнего события).
    /// </summary>
    internal sealed class RevitApiExecutor : IExternalEventHandler
    {
        private sealed class WorkItem
        {
            public Func<UIApplication, object> Work;
            public TaskCompletionSource<object> Completion;
            public CancellationToken Cancellation;
        }

        private readonly ConcurrentQueue<WorkItem> _queue = new ConcurrentQueue<WorkItem>();
        private ExternalEvent _externalEvent;

        private RevitApiExecutor()
        {
        }

        /// <summary>Создаётся на главном потоке Revit (в команде открытия чата).</summary>
        public static RevitApiExecutor CreateOnUiThread()
        {
            var executor = new RevitApiExecutor();
            executor._externalEvent = ExternalEvent.Create(executor);
            return executor;
        }

        public async Task<T> InvokeAsync<T>(Func<UIApplication, T> work, CancellationToken cancellation)
        {
            if (work == null)
                throw new ArgumentNullException(nameof(work));
            var completion = new TaskCompletionSource<object>(TaskCreationOptions.RunContinuationsAsynchronously);
            var item = new WorkItem { Work = app => work(app), Completion = completion, Cancellation = cancellation };
            _queue.Enqueue(item);
            try
            {
                _externalEvent.Raise();
            }
            catch (Exception ex) when (ex is InvalidOperationException || ex is ObjectDisposedException)
            {
                throw new InvalidOperationException("Revit сейчас не может выполнить действие (окно Revit занято или закрывается).", ex);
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
                    var result = item.Work(app);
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
                    // Revit закрывается: оставшиеся вызовы получат отмену по своим токенам
                }
            }
        }

        public string GetName() => "RevitIntelligentChat";
    }
}
