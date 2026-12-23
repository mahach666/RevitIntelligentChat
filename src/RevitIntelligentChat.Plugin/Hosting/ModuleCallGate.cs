using System;
using System.Threading;
using System.Threading.Tasks;

namespace RevitIntelligentChat.Plugin.Hosting
{
    /// <summary>
    /// Order and nesting of the work other add-ins do in Revit for the chat. One visit at a time, including the check that follows it. Work that asks for
    /// more work from inside runs at once: it would otherwise wait for a queue that waits for it.
    /// </summary>
    internal sealed class ModuleCallGate
    {
        private sealed class Visit
        {
            public int Thread;
            public object State;
            public string Options;
            public volatile bool Running;
        }

        // Flows into tasks the work starts, so a wait for more work from another thread is recognized too.
        private readonly AsyncLocal<Visit> _inside = new AsyncLocal<Visit>();
        private readonly SemaphoreSlim _turn = new SemaphoreSlim(1, 1);

        /// <summary>Runs the action at once if it was asked for from inside running work. false: it was not, the action has to take its turn.</summary>
        public bool TryRunInside(Func<object, object> action, string options, out object result)
        {
            result = null;
            var visit = _inside.Value;
            if (visit == null || !visit.Running)
                return false;
            if (visit.Thread != Environment.CurrentManagedThreadId)
                throw new InvalidOperationException("Work that runs in Revit asked for more work from another thread. Revit would wait for itself: call it from the same thread or do it in one piece.");
            if (options != null && options != visit.Options)
                throw new InvalidOperationException("The option “" + options + "” belongs to the outer call of HostCalls.RunAsync.");
            result = Finished(action(visit.State));
            return true;
        }

        /// <summary>Lets one visit in at a time. While it waits, <paramref name="cancellation"/> cancels it.</summary>
        public async Task<object> InTurnAsync(Func<Task<object>> visit, CancellationToken cancellation)
        {
            await _turn.WaitAsync(cancellation).ConfigureAwait(false);
            try
            {
                return await visit().ConfigureAwait(false);
            }
            finally
            {
                _turn.Release();
            }
        }

        /// <summary>Runs the action of a visit on the current thread.</summary>
        public object Run(Func<object, object> action, object state, string options)
        {
            var outer = _inside.Value;
            var visit = new Visit { Thread = Environment.CurrentManagedThreadId, State = state, Options = options, Running = true };
            _inside.Value = visit;
            try
            {
                return Finished(action(state));
            }
            finally
            {
                visit.Running = false;
                _inside.Value = outer;
            }
        }

        private static object Finished(object result) => result is Task
            ? throw new InvalidOperationException("The work in Revit returned a task. It has to finish before it returns: the Revit API is not available afterwards.")
            : result;
    }
}
