using System.Collections.Generic;
using System.Linq;
using NetIntelligentChat.Core.Host;
using NetIntelligentChat.Core.Localization;

namespace RevitIntelligentChat.Core.Revit
{
    /// <summary>Группы инструментов Revit: каждая включается своим флажком в настройках чата (вкладка «Доступ»).</summary>
    public static class RevitToolGroups
    {
        /// <summary>Чтение модели: контекст, поиск и карточка элементов, параметры, категории, семейства, уровни, виды, листы, таблицы, материалы, помещения, предупреждения.</summary>
        public const string Read = "read";

        /// <summary>Изменение модели: параметры, перемещение, копирование, удаление, создание элементов. Только в режиме записи, каждое изменение по карточке.</summary>
        public const string Edit = "edit";

        /// <summary>Оформление: виды, шаблоны, фильтры, переопределения, марки, размеры, примечания, листы, основная надпись, таблицы.</summary>
        public const string Documentation = "documentation";

        /// <summary>Семейства и типы: загрузка семейств, типы, аудит семейств.</summary>
        public const string Families = "families";

        /// <summary>Проверки модели: статистика, здоровье, заполненность параметров, дубликаты, именование, коллизии, объёмы.</summary>
        public const string Analysis = "analysis";

        /// <summary>Инженерные сети: системы, соединители, анализ сети, создание воздуховодов, труб, лотков и соединителей.</summary>
        public const string Mep = "mep";

        /// <summary>Связи и координация: связанные модели и CAD, общие координаты, управление связями, очистка импорта.</summary>
        public const string Links = "links";

        /// <summary>Документ и файлы: открытие, сохранение, синхронизация, экспорт, очистка неиспользуемого, рабочие наборы.</summary>
        public const string Documents = "documents";

        public static IReadOnlyList<ChatToolGroup> Declared { get; } = new[]
        {
            new ChatToolGroup(Read, Loc.K("Read the Revit model: elements, parameters, views, sheets, schedules"),
                Loc.K("Search and inspect elements and their parameters, categories, families and types, levels and grids, views, sheets, schedules, rooms, links and warnings. Read only."), true),
            new ChatToolGroup(Edit, Loc.K("Change the Revit model: parameters, move, copy, delete, create elements"),
                Loc.K("Write tools are visible only when “Ask first” or “No confirmations” is chosen under the input box. Every change is confirmed with a card; deletion and purging are always confirmed. Revit transactions allow Ctrl+Z for the last change."), true),
            new ChatToolGroup(Documentation, Loc.K("Drawings: views, templates, filters, tags, dimensions, sheets, schedules"),
                Loc.K("Create and configure views, view templates and filters, visibility and graphic overrides, annotations, sheets, viewports and schedules. Every change is confirmed with a card."), true),
            new ChatToolGroup(Families, Loc.K("Families and types: load, duplicate, rename, audit"),
                Loc.K("Load families from folders the user allowed to the chat, manage family types in the project, audit unused and in-place families. Loading and changes are confirmed with a card."), true),
            new ChatToolGroup(Analysis, Loc.K("Model checks: statistics, health, warnings, quantities, clashes, duplicates"),
                Loc.K("Counts, material quantities, warnings, parameter completeness, duplicate marks, naming checks, clash detection and geometry measurements. Read only; large results go to result sets."), true),
            new ChatToolGroup(Mep, Loc.K("MEP: systems, connectors, networks, ducts, pipes and conduits"),
                Loc.K("Read mechanical, piping and electrical systems and connectors, trace networks, create ducts, pipes, conduits and cable trays. Creation is confirmed with a card."), true),
            new ChatToolGroup(Links, Loc.K("Links and coordination: Revit and CAD links, shared coordinates"),
                Loc.K("List, add, unload, pin and remove Revit and CAD links, read shared coordinates, clean imported CAD. Changes are confirmed with a card."), true),
            new ChatToolGroup(Documents, Loc.K("Document and files: open, save, synchronize, export, purge, worksets"),
                Loc.K("Open, save, save as, close and synchronize the model; export PDF, DWG, DXF, IFC, gbXML and images; purge unused content; manage worksets. Files are written only to folders allowed to the chat; every action is always confirmed with a card."), true),
        };

        public static string TitleOf(string id) => Declared.FirstOrDefault(g => g.Id == id)?.Title ?? id;
    }
}
