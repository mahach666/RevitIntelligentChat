using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Events;
using Autodesk.Revit.UI;
using NetIntelligentChat.Core.Data;
using NetIntelligentChat.Core.Modules;
using NetIntelligentChat.Core.Tools;

namespace RevitIntelligentChat.Plugin.Hosting
{
    /// <summary>
    /// Runs the tools of other add-ins in a valid Revit API context (<c>HostCalls.RunAsync</c>). The action gets <c>object[] { UIApplication, Document }</c>,
    /// the document is the active one. A change is one entry in the Undo list; reading and preparing a card cannot change the model.
    /// </summary>
    internal sealed class RevitModuleCalls : IHostCallExecutor
    {
        /// <summary>
        /// The option for Save, SaveAs, synchronizing and other calls that Revit refuses inside a transaction group: nothing is put around the action,
        /// so the chat can neither undo it nor join it into one entry of the Undo list.
        /// </summary>
        public const string NoGroup = "no-transaction-group";

        private const int MaxNotes = 10;

        private readonly RevitApiExecutor _executor;
        private readonly DocumentGate<Document> _documents;
        private readonly Action<string, object> _log;
        private readonly ModuleCallGate _gate = new ModuleCallGate();
        // The document each tool prepared its card for, by conversation or script: cards of others must not replace it.
        private readonly ConditionalWeakTable<object, Dictionary<string, Document>> _shown = new ConditionalWeakTable<object, Dictionary<string, Document>>();

        public RevitModuleCalls(RevitApiExecutor executor, DocumentGate<Document> documents, Action<string, object> log)
        {
            _executor = executor ?? throw new ArgumentNullException(nameof(executor));
            _documents = documents ?? throw new ArgumentNullException(nameof(documents));
            _log = log;
        }

        public async Task<object> RunAsync(HostCall call, Func<object, object> action, string options, CancellationToken cancellation)
        {
            if (options != null && options != NoGroup)
                throw new ToolFailure("This chat does not know the option “" + options + "”. Update RevitIntelligentChat.");
            if (options == NoGroup && !call.MayChange)
                throw new ToolFailure("Only a write tool can work without a transaction group, and only after the confirmation.");
            if (_gate.TryRunInside(action, options, out var inner))
                return inner;

            var shown = _shown.GetOrCreateValue((object)DataSetScope.Current ?? this);
            return await _gate.InTurnAsync(async () =>
            {
                var watch = new Watch(call, options == NoGroup ? null : call.SourceTitle + ": " + call.Tool);
                // Revit cleans up what the action left open when the event handler returns, so nothing else may run in the same event.
                var result = await _executor.InvokeAsync((app, ct) =>
                    _documents.Run(() => app.ActiveUIDocument?.Document, false, () => Visit(app, call, action, options, watch, shown)), cancellation, endsPass: true).ConfigureAwait(false);
                if (!watch.Listening)
                    return result;
                // Revit reports success even if the action left a transaction group open, and then discards everything. Only the next event shows it.
                try
                {
                    await _executor.InvokeAsync((app, ct) => { watch.Stop(app); return true; }, CancellationToken.None).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    // Revit refused the event or is closing. The change itself was accepted, so this is not a failure of the tool.
                    watch.Abandon();
                    _log?.Invoke("module-check-failed", new { source = call.SourceId, tool = call.Tool, type = ex.GetType().Name });
                    call.AddNote("The chat could not check whether Revit kept the changes of this step: look at the model before you go on.");
                    return result;
                }
                if (watch.Discarded)
                    throw Lost(call, "a transaction group");
                return result;
            }, cancellation).ConfigureAwait(false);
        }

        private object Visit(UIApplication app, HostCall call, Func<object, object> action, string options, Watch watch, Dictionary<string, Document> shown)
        {
            var document = app.ActiveUIDocument?.Document;
            var tool = call.SourceId + "/" + call.Tool;
            if (call.Confirming)
            {
                shown[tool] = document;
            }
            else if (call.MayChange && shown.TryGetValue(tool, out var prepared))
            {
                shown.Remove(tool);
                if (!Equals(prepared, document))
                    throw new ToolFailure("The active document changed after the confirmation card was prepared. Nothing was done.");
            }
            var state = new object[] { app, document };
            if (document == null)
                return _gate.Run(action, state, options);
            if (call.MayChange && document.IsReadOnly)
                throw new ToolFailure("The document is read-only now, nothing can be changed.");
            if (document.IsModifiable)
                throw new ToolFailure("Another change of the document is in progress. Try again when it is finished.");

            watch.Start(app, document);
            var keep = false;
            try
            {
                var result = options == NoGroup || document.IsReadOnly
                    ? WithoutGroup(call, document, action, state, options)
                    : InGroup(call, document, action, state, watch);
                keep = call.MayChange && watch.Committed;
                return result;
            }
            finally
            {
                watch.Returned = true;
                if (!keep)
                    watch.Stop(app);
            }
        }

        private object WithoutGroup(HostCall call, Document document, Func<object, object> action, object state, string options)
        {
            var result = _gate.Run(action, state, options);
            // Revit then discards the transactions committed before it as well, although no group holds them together (checked in Revit 2024 and 2027).
            if (document.IsValidObject && document.IsModifiable)
                throw Lost(call, "a transaction");
            return result;
        }

        private object InGroup(HostCall call, Document document, Func<object, object> action, object state, Watch watch)
        {
            using (var group = new TransactionGroup(document, watch.GroupName))
            {
                if (group.Start() != TransactionStatus.Started)
                    throw new ToolFailure("Revit does not allow work with the document now. Finish the current command and try again.");
                object result;
                try
                {
                    result = _gate.Run(action, state, null);
                }
                catch (Exception)
                {
                    RollBack(group, call);
                    if (call.MayChange && watch.Committed)
                        call.AddNote("The changes this step had made to the model were undone.");
                    throw;
                }

                if (!call.MayChange)
                {
                    RollBack(group, call);
                    if (watch.Committed)
                        call.AddNote("The tool is declared as reading: the changes it made to the model were discarded.");
                    return result;
                }
                if (document.IsModifiable)
                {
                    RollBack(group, call);
                    throw Lost(call, "a transaction");
                }
                var status = group.Assimilate();
                if (status != TransactionStatus.Committed)
                    throw new ToolFailure("Revit did not keep the changes of this step (" + status + ").");
                return result;
            }
        }

        /// <summary>A failure here must not hide the reason for the rollback; Revit discards an open group itself when the event handler returns.</summary>
        private void RollBack(TransactionGroup group, HostCall call)
        {
            try
            {
                if (group.HasStarted() && !group.HasEnded())
                    group.RollBack();
            }
            catch (Exception ex)
            {
                _log?.Invoke("module-rollback-failed", new { source = call.SourceId, tool = call.Tool, type = ex.GetType().Name });
            }
        }

        private ToolFailure Lost(HostCall call, string left)
        {
            _log?.Invoke("module-left-open", new { source = call.SourceId, tool = call.Tool, left });
            // The note reaches the model also if the add-in swallows the exception.
            call.AddNote("Revit discarded the changes of this step: the add-in left " + left + " open. This is an error of the add-in.");
            return new ToolFailure("Nothing of this step is in the model.");
        }

        /// <summary>What Revit says about the document during one visit: failures, committed and discarded changes.</summary>
        private sealed class Watch
        {
            private readonly HostCall _call;
            private Document _document;
            private readonly List<string> _seen = new List<string>();
            private volatile bool _abandoned;

            public Watch(HostCall call, string groupName)
            {
                _call = call;
                GroupName = groupName;
            }

            /// <summary>null: the visit has no group of the chat.</summary>
            public string GroupName { get; }

            public bool Listening { get; private set; }
            public bool Committed { get; private set; }

            /// <summary>The visit is over. What Revit rolls back now is what the action left open; failures now belong to somebody else.</summary>
            public bool Returned { get; set; }

            /// <summary>Changes that were already in the model are gone again.</summary>
            public bool Discarded { get; private set; }

            public void Start(UIApplication app, Document document)
            {
                _document = document;
                app.Application.DocumentChanged += OnChanged;
                app.Application.FailuresProcessing += OnFailures;
                Listening = true;
            }

            /// <summary>The handlers cannot be removed outside a Revit event, but they do nothing from now on.</summary>
            public void Abandon() => _abandoned = true;

            public void Stop(UIApplication app)
            {
                if (!Listening)
                    return;
                Listening = false;
                app.Application.DocumentChanged -= OnChanged;
                app.Application.FailuresProcessing -= OnFailures;
            }

            private void OnChanged(object sender, DocumentChangedEventArgs e)
            {
                if (_abandoned || !Equals(e.GetDocument(), _document))
                    return;
                if (e.Operation == UndoOperation.TransactionCommitted)
                    Committed = true;
                else if (Returned && e.Operation == UndoOperation.TransactionGroupRolledBack && (GroupName == null || e.GetTransactionNames().Contains(GroupName)))
                    Discarded = true;
            }

            /// <summary>Without this Revit shows a dialog and waits for the user. The add-in's own failure handling comes first and is respected.</summary>
            private void OnFailures(object sender, FailuresProcessingEventArgs e)
            {
                var accessor = e.GetFailuresAccessor();
                if (Returned || !Equals(accessor.GetDocument(), _document))
                    return;
                var messages = accessor.GetFailureMessages();
                if (messages.Count == 0)
                    return;
                var errors = messages.Where(m => m.GetSeverity() != FailureSeverity.Warning).ToList();
                if (errors.Count > 0)
                {
                    Note("Revit rejected the transaction “" + accessor.GetTransactionName() + "”, its changes are not in the model: " + Texts(errors));
                    accessor.SetFailureHandlingOptions(accessor.GetFailureHandlingOptions().SetClearAfterRollback(true));
                    e.SetProcessingResult(FailureProcessingResult.ProceedWithRollBack);
                    return;
                }
                Note("Revit warned: " + Texts(messages));
                accessor.DeleteAllWarnings();
                e.SetProcessingResult(FailureProcessingResult.Continue);
            }

            private void Note(string text)
            {
                if (_seen.Contains(text))
                    return;
                _seen.Add(text);
                if (_seen.Count <= MaxNotes)
                    _call.AddNote(text);
                else
                    _call.AddNote("Revit reported more problems than are listed here.");
            }

            private static string Texts(IEnumerable<FailureMessageAccessor> messages)
            {
                var texts = messages.Select(m => m.GetDescriptionText()).Where(t => !string.IsNullOrWhiteSpace(t)).Distinct().ToList();
                return string.Join("; ", texts.Take(3)) + (texts.Count > 3 ? "; and " + (texts.Count - 3) + " more" : "");
            }
        }
    }
}
