using System;
using NetIntelligentChat.Core.Tools;

namespace RevitIntelligentChat.Plugin.Hosting
{
    /// <summary>
    /// Lets the agent work only in the document it knows. The chat goes on when Revit switches to another document, but ids and sets read before belong to the
    /// earlier one: they could hit other elements in the new one. A switch made by the agent itself does not stop it. After a switch made by the user every call is
    /// refused until the agent has looked at the new document. Used on the Revit thread only.
    /// </summary>
    internal sealed class DocumentGate<T> where T : class
    {
        private readonly Func<T, bool> _isOpen;
        private readonly Func<T, string> _nameOf;
        private readonly Func<string, bool> _isAllowed;
        private readonly Func<bool> _canLook;
        private bool _used;
        private T _known;
        private string _knownName;
        private volatile int _changes;

        /// <param name="isAllowed">Whether the user allows the chat in a document with this name.</param>
        /// <param name="canLook">Whether the agent has the tool that shows the active document. If the user switched it off, the refusal itself tells the document.</param>
        public DocumentGate(Func<T, bool> isOpen, Func<T, string> nameOf, Func<string, bool> isAllowed, Func<bool> canLook)
        {
            _isOpen = isOpen;
            _nameOf = nameOf;
            _isAllowed = isAllowed;
            _canLook = canLook;
        }

        /// <summary>How often the known document became another one. Can be read on any thread.</summary>
        public int Changes => _changes;

        /// <summary>Whether the user allows the chat in this document. Tools that find another open document by its name have to ask.</summary>
        public bool IsAllowed(T document) => _isAllowed(_nameOf(document));

        /// <param name="active">The active document, null: none. Asked again after the work, which may have switched.</param>
        /// <param name="looks">The call tells the agent which document is active.</param>
        public TResult Run<TResult>(Func<T> active, bool looks, Func<TResult> work)
        {
            var now = active();
            if (now != null && !IsAllowed(now))
                throw new ToolFailure("The user does not allow the chat in the active document " + Name(now) + ". Nothing was done. The allowed documents are listed in the chat settings (Access).");
            if (_used && !looks && !IsKnown(now))
            {
                var before = _knownName;
                var canLook = _canLook();
                if (!canLook)
                    Remember(now);
                throw new ToolFailure("The active document is now " + Name(now) + ", before it was " + before + ". Nothing was done. Element ids, views and sets read before belong to the earlier document. " +
                    (canLook ? "Call get_active_context, then read" : "Read") + " again what you need, or ask the user if the task belongs to the earlier document.");
            }
            var result = work();
            Remember(active());
            return result;
        }

        private void Remember(T document)
        {
            if (_used && !IsKnown(document))
                _changes++; // written on the Revit thread only
            _known = document;
            _knownName = Name(document);
            _used = true;
        }

        private bool IsKnown(T now) => _known == null ? now == null : _isOpen(_known) && _known.Equals(now);

        private string Name(T document) => document == null ? "none" : "“" + _nameOf(document) + "”";
    }
}
