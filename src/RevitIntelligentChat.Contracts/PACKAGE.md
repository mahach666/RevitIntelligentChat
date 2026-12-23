# RevitIntelligentChat.Contracts

Gives the tools of your Revit add-in to the AI chat of [RevitIntelligentChat](https://github.com/mahach666/RevitIntelligentChat).

```powershell
dotnet add package RevitIntelligentChat.Contracts
dotnet add package Newtonsoft.Json
```

```csharp
using Autodesk.Revit.DB;
using Newtonsoft.Json.Linq;
using NetIntelligentChat.Core.Extensibility;
using NetIntelligentChat.Core.Tools;
using RevitIntelligentChat.Extensibility;

public sealed class WallTools : IChatToolSource
{
    public string Id => "walls";
    public string Title => "Wall tools";
    public string Description => "Counts the walls of the model.";

    public void DescribeTools(IChatToolBuilder tools) => tools
        .ReadRevit("count", "Number of walls in the model", ToolArgs.Schema(new JObject()),
            (revit, args) => new FilteredElementCollector(revit.Document).OfClass(typeof(Wall)).GetElementCount());
}

// in OnStartup of the add-in:
ChatToolSources.Register(new WallTools());
```

The user switches the module on in the chat settings (**Access**). The package adds C# source files (C# 7.3 or later) and no assembly. The add-in works in any load order and without the chat.

[Guide](https://github.com/mahach666/RevitIntelligentChat/blob/main/docs/addin-tools.md) · [Sample add-in](https://github.com/mahach666/RevitIntelligentChat/tree/main/samples/WallTools)
