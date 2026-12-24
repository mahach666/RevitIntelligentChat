using System.Collections.Generic;
using System.Linq;
using NetIntelligentChat.Core.Host;
using NetIntelligentChat.Core.Localization;

namespace RevitIntelligentChat.Core.Revit
{
    /// <summary>Revit tool groups: each is toggled by its own checkbox in the chat settings (the “Access” tab).</summary>
    public static class RevitToolGroups
    {
        /// <summary>Reading the model: context, search and element card, parameters, categories, families, levels, views, sheets, schedules, materials, rooms, warnings.</summary>
        public const string Read = "read";

        /// <summary>Editing the model: parameters, move, copy, delete, create elements. Write mode only, each change via a confirmation card.</summary>
        public const string Edit = "edit";

        /// <summary>Documentation: views, templates, filters, overrides, tags, dimensions, notes, sheets, title block, schedules.</summary>
        public const string Documentation = "documentation";

        /// <summary>Families and types: loading families, types, family audit.</summary>
        public const string Families = "families";

        /// <summary>Model checks: statistics, health, parameter completeness, duplicates, naming, clashes, quantities.</summary>
        public const string Analysis = "analysis";

        /// <summary>MEP: systems, connectors, network analysis, creation of ducts, pipes, cable trays and connectors.</summary>
        public const string Mep = "mep";

        /// <summary>Links and coordination: Revit and CAD links, shared coordinates, link management, cleaning imports.</summary>
        public const string Links = "links";

        /// <summary>Document and files: open, save, synchronize, export, purge unused, worksets.</summary>
        public const string Documents = "documents";

        public static IReadOnlyList<ChatToolGroup> Declared { get; } = new[]
        {
            new ChatToolGroup(Read, Loc.K("Read the Revit model: elements, parameters, views, sheets, schedules"),
                Loc.K("Search and inspect elements and their parameters, categories, families and types, levels and grids, views, sheets, schedules, rooms, links and warnings. Read only."), true),
            new ChatToolGroup(Edit, Loc.K("Change the Revit model: parameters, move, copy, delete, create elements"),
                Loc.K("Write tools are visible only when “Ask first” or “No confirmations” is chosen under the input box. Every change is confirmed with a card; deletion, purging and destructive rebuilds are always confirmed. Revit transactions allow Ctrl+Z for the last change; multi-step tools may need several undo steps."), true),
            new ChatToolGroup(Documentation, Loc.K("Drawings: views, templates, filters, tags, dimensions, sheets, schedules"),
                Loc.K("Create and configure views, view templates and filters, visibility and graphic overrides, annotations, sheets, viewports and schedules. Every change is confirmed with a card."), true),
            new ChatToolGroup(Families, Loc.K("Families and types: load, author, duplicate, rename, audit"),
                Loc.K("Load families from allowed folders, create and edit family documents, manage family types in the project, audit unused and in-place families. Loading and changes are confirmed with a card."), true),
            new ChatToolGroup(Analysis, Loc.K("Model checks: statistics, health, warnings, quantities, clashes, duplicates"),
                Loc.K("Counts, material quantities, warnings, parameter completeness, duplicate marks, naming checks, clash detection and geometry measurements. Read only; large results go to result sets."), true),
            new ChatToolGroup(Mep, Loc.K("MEP: systems, connectors, networks, ducts, pipes and conduits"),
                Loc.K("Read mechanical, piping and electrical systems and connectors, list MEP types, audit network sizes, create ducts, pipes, conduits and cable trays, add fittings and spaces from linked rooms. Creation is confirmed with a card."), true),
            new ChatToolGroup(Links, Loc.K("Links and coordination: Revit and CAD links, shared coordinates"),
                Loc.K("List, add, unload, pin and remove Revit and CAD links, read shared coordinates, clean imported CAD. Changes are confirmed with a card."), true),
            new ChatToolGroup(Documents, Loc.K("Document and files: open, save, synchronize, export, purge, worksets"),
                Loc.K("Open, save, save as, close and synchronize the model; export PDF, DWG, DXF, DGN, DWF, DWFx, SAT, FBX, NWC, STL, OBJ, STEP, IFC, gbXML, PNG; purge unused content; manage worksets. Files are written only to folders allowed to the chat; write actions always require confirmation."), true),
        };

        public static string TitleOf(string id) => Declared.FirstOrDefault(g => g.Id == id)?.Title ?? id;
    }
}
