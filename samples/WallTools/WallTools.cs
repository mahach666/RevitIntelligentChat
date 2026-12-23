using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Newtonsoft.Json.Linq;
using NetIntelligentChat.Core.Extensibility;
using NetIntelligentChat.Core.Host;
using NetIntelligentChat.Core.Tools;
using RevitIntelligentChat.Extensibility;

namespace WallTools
{
    /// <summary>The add-in: it knows nothing about the chat except the contract, and works without it.</summary>
    public sealed class App : IExternalApplication
    {
        public Result OnStartup(UIControlledApplication application)
        {
            ChatToolSources.Register(new WallToolSource());
            return Result.Succeeded;
        }

        public Result OnShutdown(UIControlledApplication application) => Result.Succeeded;
    }

    public sealed class WallToolSource : IChatToolSource
    {
        public string Id => "walltools";
        public string Title => "Wall tools";
        public string Description => "Counts walls by type and writes a comment into the walls of a type. Wall type names go to the model.";

        public void DescribeTools(IChatToolBuilder tools) => tools
            .ReadRevit("count_by_type", "Number of walls of every wall type", ToolArgs.Schema(new JObject()),
                (revit, args) => Walls(revit.Document).GroupBy(w => w.Name).OrderBy(g => g.Key).Select(g => new { type = g.Key, count = g.Count() }).ToList())
            .WriteRevit("set_comment", "Writes a comment into all walls of one type",
                ToolArgs.Schema(new JObject { ["type"] = ToolArgs.Str("Wall type name"), ["comment"] = ToolArgs.Str("The new comment") }, "type", "comment"),
                (revit, args) => new ConfirmationRequest
                {
                    Title = "set the comment of walls",
                    Lines = new[] { "Type: " + (string)args["type"], "Walls: " + OfType(revit.Document, args).Length, "Comment: " + (string)args["comment"] },
                },
                (revit, args) =>
                {
                    var walls = OfType(revit.Document, args);
                    using (var transaction = new Transaction(revit.Document, "Wall comments"))
                    {
                        transaction.Start();
                        foreach (var wall in walls)
                            wall.get_Parameter(BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS).Set((string)args["comment"]);
                        if (transaction.Commit() != TransactionStatus.Committed)
                            throw new ToolFailure("Revit did not accept the comment.");
                    }
                    return new { changed = walls.Length };
                });

        private static Wall[] Walls(Document document) => new FilteredElementCollector(document).OfClass(typeof(Wall)).Cast<Wall>().ToArray();

        private static Wall[] OfType(Document document, JObject args)
        {
            var type = (string)args["type"];
            var walls = Walls(document).Where(w => w.Name == type).ToArray();
            return walls.Length > 0 ? walls : throw new ToolFailure("There are no walls of the type “" + type + "”.");
        }
    }
}
