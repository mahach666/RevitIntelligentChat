using System;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Newtonsoft.Json.Serialization;
using NetIntelligentChat.Core.Extensibility;
using NetIntelligentChat.Core.Host;
using NetIntelligentChat.Core.Tools;

namespace RevitIntelligentChat.Extensibility
{
    /// <summary>What a tool gets in Revit. Use it only until the tool returns: afterwards the Revit API is not available.</summary>
    public sealed class RevitCall
    {
        private RevitCall(UIApplication application, Document document, CancellationToken cancellation)
        {
            Application = application;
            Document = document;
            Cancellation = cancellation;
        }

        public UIApplication Application { get; }

        /// <summary>The document of the chat. It is the active document while the tool runs.</summary>
        public Document Document { get; }

        /// <summary>Fires when the user stops the chat. Work that has begun is not interrupted; a long loop may look at it.</summary>
        public CancellationToken Cancellation { get; }

        /// <summary>For <see cref="HostCalls.RunAsync"/> used directly: <paramref name="state"/> is what the chat passes to the action.</summary>
        public static RevitCall From(object state, CancellationToken cancellation)
        {
            var parts = state as object[];
            if (parts == null || parts.Length < 2 || parts[0] == null)
                throw new ToolFailure("The chat passed something unexpected to the tool. Update the add-in or RevitIntelligentChat.");
            var application = parts[0] as UIApplication;
            if (application == null)
                throw new ToolFailure("The add-in uses a RevitAPIUI.dll of its own (" + Place(typeof(UIApplication)) + "). Remove RevitAPI.dll and RevitAPIUI.dll from its folder.");
            if (parts[1] == null)
                throw new ToolFailure("No document is open in Revit.");
            var document = parts[1] as Document;
            if (document == null)
                throw new ToolFailure("The add-in uses a RevitAPI.dll of its own (" + Place(typeof(Document)) + "). Remove RevitAPI.dll and RevitAPIUI.dll from its folder.");
            return new RevitCall(application, document, cancellation);
        }

        private static string Place(Type type)
        {
            try
            {
                return type.Assembly.Location;
            }
            catch (NotSupportedException)
            {
                return type.Assembly.FullName;
            }
        }
    }

    /// <summary>
    /// Tools that work with the Revit API. The chat of RevitIntelligentChat runs them on the Revit thread in a valid API context.
    /// <code>
    /// public void DescribeTools(IChatToolBuilder tools) => tools
    ///     .ReadRevit("count", "Number of walls", ToolArgs.Schema(new JObject()),
    ///         (revit, args) => new FilteredElementCollector(revit.Document).OfClass(typeof(Wall)).GetElementCount());
    /// </code>
    /// </summary>
    public static class RevitToolBuilder
    {
        /// <summary>The option of <see cref="HostCalls.RunAsync"/> for work that Revit refuses inside a transaction group.</summary>
        public const string NoTransactionGroup = "no-transaction-group";

        /// <summary>A tool that reads the model. Changes it makes are discarded, so a transaction for a trial is fine.</summary>
        public static IChatToolBuilder ReadRevit(this IChatToolBuilder tools, string name, string description, JObject schema, Func<RevitCall, JObject, object> run)
        {
            Require(run, "run");
            return tools.Read(name, description, schema, (args, ct) => HostCalls.RunAsync(state => Finished(run(RevitCall.From(state, ct), args)), ct));
        }

        /// <summary>
        /// A tool that changes the model with transactions of its own. Everything it does is one entry in the Undo list; if it throws, nothing of it stays in the model.
        /// </summary>
        /// <param name="confirm">Describes the change for the card. It may read the model; the user has not agreed yet.</param>
        public static IChatToolBuilder WriteRevit(this IChatToolBuilder tools, string name, string description, JObject schema,
            Func<RevitCall, JObject, ConfirmationRequest> confirm, Func<RevitCall, JObject, object> run)
        {
            return Write(tools, name, description, schema, confirm, run, null);
        }

        /// <summary>
        /// A tool for what Revit refuses inside a transaction group: Save, SaveAs, synchronizing, loading links. The chat cannot undo it if it fails halfway,
        /// and the card is shown in the “No confirmations” mode as well.
        /// </summary>
        public static IChatToolBuilder WriteRevitWithoutGroup(this IChatToolBuilder tools, string name, string description, JObject schema,
            Func<RevitCall, JObject, ConfirmationRequest> confirm, Func<RevitCall, JObject, object> run)
        {
            return Write(tools, name, description, schema, confirm, run, NoTransactionGroup);
        }

        private static IChatToolBuilder Write(IChatToolBuilder tools, string name, string description, JObject schema,
            Func<RevitCall, JObject, ConfirmationRequest> confirm, Func<RevitCall, JObject, object> run, string options)
        {
            Require(confirm, "confirm");
            Require(run, "run");
            return tools.Write(name, description, schema,
                async (args, ct) =>
                {
                    var card = (ConfirmationRequest)await HostCalls.RunAsync(state => confirm(RevitCall.From(state, ct), args), ct).ConfigureAwait(false);
                    if (card != null && options != null)
                        card.AlwaysAsk = true;
                    return card;
                },
                (args, ct) => HostCalls.RunAsync(state => Finished(run(RevitCall.From(state, ct), args)), ct, options));
        }

        // The same rules as in SharedToolSources: a result looks the same whichever way it takes.
        private static readonly JsonSerializerSettings ResultSettings = new JsonSerializerSettings
        {
            ContractResolver = new DefaultContractResolver { NamingStrategy = new CamelCaseNamingStrategy { ProcessDictionaryKeys = false } },
            NullValueHandling = NullValueHandling.Ignore,
            Formatting = Formatting.None,
        };

        /// <summary>A result may hold a query that still reads the model, so it is written down while the Revit API is available. The chat refuses a task itself.</summary>
        private static object Finished(object result) =>
            result == null || result is string || result is Task ? result : new JRaw(JsonConvert.SerializeObject(result, ResultSettings));

        private static void Require(object value, string name)
        {
            if (value == null)
                throw new ArgumentNullException(name);
        }
    }
}
