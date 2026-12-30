using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace RevitIntelligentChat.Core.Revit
{
    /// <summary>
    /// Gateway to the open Revit document. All calls come from the agent's background thread; the implementation marshals them to the Revit UI thread
    /// (ExternalEvent) itself and never calls the Revit API from a foreign thread. Operations are named after the tools.
    /// </summary>
    public interface IRevitGateway
    {
        /// <summary>How often the document the agent works in became another one. Element ids read before the last change belong to an earlier document.</summary>
        int DocumentChanges { get; }

        /// <summary>Runs a read tool. Errors for the model: <see cref="NetIntelligentChat.Core.Tools.ToolFailure"/> or <see cref="RevitToolException"/>.</summary>
        Task<RevitReadResult> ReadAsync(string tool, JObject arguments, CancellationToken cancellation);

        /// <summary>
        /// Prepares a change: validates arguments against the current document, resolves names to ids, builds the confirmation card lines.
        /// The model is not changed yet — can be called in dryRun mode.
        /// </summary>
        Task<RevitWritePlan> PrepareWriteAsync(string tool, JObject arguments, CancellationToken cancellation);

        /// <summary>Applies a previously prepared plan in a single Revit transaction and returns the outcome (applied, ids, value checks, etc.).</summary>
        Task<JObject> ApplyWriteAsync(string tool, RevitWritePlan plan, CancellationToken cancellation);
    }
}
