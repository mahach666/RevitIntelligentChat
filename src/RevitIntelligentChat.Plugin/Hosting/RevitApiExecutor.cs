using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using Autodesk.Revit.UI;

namespace RevitIntelligentChat.Plugin.Hosting
{
    /// <summary>Dispatches Revit API calls through ExternalEvent from the chat to Revit's UI thread.</summary>
    internal sealed class RevitApiExecutor : IExternalEventHandler, IDisposable
    {
        private readonly RevitWorkQueue<UIApplication> _queue;
        private readonly ExternalEvent _externalEvent;

        private RevitApiExecutor(Dispatcher ui)
        {
            _queue = new RevitWorkQueue<UIApplication>(callback => ui.InvokeAsync(callback).Task, Raise);
            _externalEvent = ExternalEvent.Create(this);
        }

        /// <summary>Created on the Revit main thread in a valid Revit API context.</summary>
        public static RevitApiExecutor CreateOnUiThread() => new RevitApiExecutor(Dispatcher.CurrentDispatcher);

        /// <param name="endsPass">Nothing else runs in the same external event after this work.</param>
        public Task<T> InvokeAsync<T>(Func<UIApplication, CancellationToken, T> work, CancellationToken cancellation, bool endsPass = false) =>
            _queue.InvokeAsync(work, cancellation, endsPass);

        private void Raise()
        {
            var request = _externalEvent.Raise();
            if (request != ExternalEventRequest.Accepted && request != ExternalEventRequest.Pending)
                throw new InvalidOperationException("Revit refused the external event request (" + request + ").");
        }

        public void Execute(UIApplication app) => _queue.Execute(app);

        public string GetName() => "RevitIntelligentChat";

        public void Dispose()
        {
            _queue.Dispose();
            _externalEvent.Dispose();
        }
    }
}
