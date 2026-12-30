# Tools of your add-in in the chat

Your Revit add-in can give its functions to the chat. The agent then calls them like the chat's own tools: it reads what your add-in knows and, after a confirmation card, lets it change the model. The add-in needs no reference to the chat. It loads in any order and works without the chat.

## Quick start

```powershell
dotnet add package RevitIntelligentChat.Contracts
dotnet add package Newtonsoft.Json
```

The package adds C# source files (C# 7.3 or later) and no assembly. Use Newtonsoft.Json 9.0.1 or later. Reference the Revit API the way you do now, and do not copy `RevitAPI.dll` next to your add-in.

```csharp
using Autodesk.Revit.DB;
using Newtonsoft.Json.Linq;
using NetIntelligentChat.Core.Extensibility;   // IChatToolSource, ChatToolSources
using NetIntelligentChat.Core.Host;            // ConfirmationRequest
using NetIntelligentChat.Core.Tools;           // ToolArgs, ToolFailure
using RevitIntelligentChat.Extensibility;      // ReadRevit, WriteRevit

public sealed class WallTools : IChatToolSource
{
    public string Id => "walltools";          // the tool prefix: walltools_count
    public string Title => "Wall tools";      // in the settings, on the cards and in the Undo list
    public string Description => "Counts walls and writes comments into them.";

    public void DescribeTools(IChatToolBuilder tools) => tools
        .ReadRevit("count", "Number of walls in the model", ToolArgs.Schema(new JObject()),
            (revit, args) => new FilteredElementCollector(revit.Document).OfClass(typeof(Wall)).GetElementCount())
        .WriteRevit("set_comment", "Writes a comment into a wall",
            ToolArgs.Schema(new JObject { ["id"] = ToolArgs.Str("Element id"), ["comment"] = ToolArgs.Str("The comment") }, "id", "comment"),
            (revit, args) => new ConfirmationRequest { Title = "set a wall comment", Lines = new[] { "Wall " + args["id"], "Comment: " + args["comment"] } },
            (revit, args) => SetComment(revit.Document, args));   // with a Transaction of your own
}

// in OnStartup:
ChatToolSources.Register(new WallTools());
```

A complete add-in is in [samples/WallTools](https://github.com/mahach666/RevitIntelligentChat/tree/main/samples/WallTools). Build it with `dotnet build -p:RevitYear=2022` and copy what is in `bin\2022` to `%APPDATA%\Autodesk\Revit\Addins\2022`.

The user opens a chat, sees that a new module offers its tools and switches it on in **Settings → Access → Connected modules**. The rules for identifiers, names, results and errors are the same in every application with this chat, see the [NetIntelligentChat guide](https://github.com/mahach666/NetIntelligentChat/blob/main/docs/extensibility.md).

## The three kinds of tools

| Method | For | What the chat does around it |
|---|---|---|
| `ReadRevit` | Reading | Discards every change of the model. A transaction for a trial is fine |
| `WriteRevit` | Changing the model | Card before the call. Everything the call does is one entry in the Undo list. If the tool throws, nothing of it stays in the model |
| `WriteRevitWithoutGroup` | What Revit refuses inside a transaction group: `Save`, `SaveAs`, synchronizing, loading and unloading links | Card before the call, also in the **No confirmations** mode. The chat cannot undo it if it fails halfway |

`revit` holds `Application` (`UIApplication`), `Document` (the active document, it can be another one at the next call) and `Cancellation`.

## Rules

- **Finish before you return.** The code runs on the Revit thread and Revit waits for it. Do not keep `revit` and do not return a task: the Revit API is not available afterwards.
- **Prepare slow work outside.** Use `Read` and `Write` of the builder for work without Revit (a database, a web service) and call `HostCalls.RunAsync(state => …RevitCall.From(state, ct)…, ct)` for the part that needs it. Several such calls in one tool are separate visits: the user may change the model between them, and each is an Undo entry of its own.
- **Do not open dialogs.** The agent's answer would wait for the user.
- **Close your transactions.** If a tool leaves a `Transaction` or a `TransactionGroup` open, Revit discards all changes of the call, also those already committed, and the chat reports it as an error of the add-in.
- **Check `Commit()`.** Warnings are removed and passed to the model. An error rolls your transaction back without a dialog, `Commit()` returns `RolledBack`, and the model is told what Revit rejected. A failure handler of your own transaction comes first.
- **Other documents are yours.** The Undo entry, the discarded changes of a reading tool and the handling of failures cover only the document that was active when the tool started.
- **Time.** A call may take 120 seconds, the wait for Revit included. If Revit is busy that long (a dialog is open), the work is withdrawn and nothing is changed. Work that has begun is not interrupted.
- **Names.** `Id` is 2 to 20 lowercase Latin letters, digits and hyphens and starts with a letter. With another id, an underscore for example, `Register` throws, and Revit reports that the add-in could not start. The model sees `id_name`. If the chat has a tool with that name (`list_levels`), it wins and yours is hidden, so choose an id that names your add-in.
- **Long identifiers.** Return element ids as strings. An `ElementId` is a 64-bit number from Revit 2024 on, and a script of the agent cannot hold all of them exactly.

A tool is refused if the user switched to another document and the agent has not looked at it yet, if the active document changed after the confirmation card was prepared, if the document is read-only (for a change) or if another change is in progress.

## Without the package

`HostCalls.RunAsync(state => …, ct)` from `NetIntelligentChat.Contracts` gives you `state` as `object[] { UIApplication, Document }`. `Document` is `null` if no document is open. The option `"no-transaction-group"` leaves out the transaction group.

## Trust

An add-in runs in the Revit process with the rights of the user, and the chat cannot protect against a malicious one. It protects against mistakes: a module is off until the user switches it on, the permission belongs to the assembly it was given for, and changes are confirmed. The tools of modules go to the built-in agent and the external engines of the chat. [External MCP](usage.md#external-mcp) clients do not get them.
