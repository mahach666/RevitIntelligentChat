using System.Collections.Generic;

namespace RevitIntelligentChat.Core.Revit
{
    /// <summary>
    /// Russian translations of texts the Revit profile wrote in English: UI captions (keys), names and tooltips of tool groups.
    /// The key is an English string, the value is the translation. Other UI languages use the English values.
    /// </summary>
    public static class RevitRussian
    {
        public static readonly IReadOnlyDictionary<string, string> Entries = new Dictionary<string, string>
        {
            // Window
            ["Ask the agent about your Revit model…"] = "Спросите агента о модели Revit…",
            ["How can I help in Revit?"] = "Чем помочь в Revit?",
            ["The agent works with the active Revit document: it finds elements, reads and changes parameters, creates views, sheets and schedules. Changes happen only after your confirmation."] =
                "Агент работает с активным документом Revit: находит элементы, читает и меняет параметры, создаёт виды, листы и таблицы. Изменения происходят только после вашего подтверждения.",
            ["Model"] = "Модель",
            ["Revit model"] = "Модель Revit",
            ["The agent sees and changes the active Revit model on your behalf."] = "Агент видит и изменяет активную модель Revit от вашего имени.",
            ["Writing is on: the agent can change the Revit model. Every change is confirmed with a card; deletion, saving of files and export are always confirmed."] =
                "Запись включена: агент может менять модель Revit. Каждое изменение подтверждается карточкой; удаление, запись файлов, сохранение и экспорт подтверждаются всегда.",
            ["“Read only” mode: the agent has no tools that change the model."] = "Режим «Только чтение»: у агента нет инструментов, меняющих модель.",
            ["Any change to the Revit model happens only after your confirmation."] = "Любое изменение модели Revit выполняется только после вашего подтверждения.",
            ["Revit models where the chat is allowed (names separated by commas; empty: any model)"] = "Модели Revit, где чат разрешён (имена через запятую; пусто: любая модель)",
            ["Built-in agent (inside Revit, no external programs)"] = "Встроенный агент (внутри Revit, без внешних программ)",
            ["The chat is disabled for model “{0}”. Allowed models: {1}"] = "Чат отключён для модели «{0}». Разрешённые модели: {1}",
            ["What is in the model?"] = "Что в модели?",
            ["Elements by category, levels and warnings"] = "Элементы по категориям, уровни и предупреждения",
            ["Show the main element counts by category and the model warnings"] = "Покажи основные категории элементов, их количество и предупреждения модели",
            ["Selected elements"] = "Выбранные элементы",
            ["Parameters of what is selected now"] = "Параметры того, что выбрано сейчас",
            ["Show the parameters of the selected elements"] = "Покажи параметры выбранных элементов",
            ["Check the model"] = "Проверить модель",
            ["Health, parameter completeness and duplicates"] = "Здоровье модели, заполненность параметров и дубликаты",
            ["Check the model health, parameter fill and duplicate marks"] = "Проверь здоровье модели, заполненность параметров и дубликаты марок",
            ["Find elements"] = "Найти элементы",
            ["Search by category and parameters"] = "Поиск по категории и параметрам",
            ["Find all "] = "Найди все ",

            // Tool groups
            ["Read the Revit model: elements, parameters, views, sheets, schedules"] = "Чтение модели Revit: элементы, параметры, виды, листы, таблицы",
            ["Search and inspect elements and their parameters, categories, families and types, levels and grids, views, sheets, schedules, rooms, links and warnings. Read only."] =
                "Поиск и просмотр элементов и их параметров, категорий, семейств и типов, уровней и осей, видов, листов, таблиц, помещений, связей и предупреждений. Только чтение.",
            ["Change the Revit model: parameters, move, copy, delete, create elements"] = "Изменение модели Revit: параметры, перемещение, копирование, удаление, создание элементов",
            ["Write tools are visible only when “Ask first” or “No confirmations” is chosen under the input box. Every change is confirmed with a card; deletion, purging and destructive rebuilds are always confirmed. Revit transactions allow Ctrl+Z for the last change; multi-step tools may need several undo steps."] =
                "Инструменты записи видны, только когда под полем ввода выбран режим «С подтверждением» или «Без подтверждений». Каждое изменение подтверждается карточкой; удаление, очистка и разрушительные перестроения подтверждаются всегда. Отменить последнее изменение можно в Revit сочетанием Ctrl+Z; для многошаговых инструментов может понадобиться несколько отмен.",
            ["Drawings: views, templates, filters, tags, dimensions, sheets, schedules"] = "Оформление: виды, шаблоны, фильтры, марки, размеры, листы, таблицы",
            ["Create and configure views, view templates and filters, visibility and graphic overrides, annotations, sheets, viewports and schedules. Every change is confirmed with a card."] =
                "Создание и настройка видов, шаблонов и фильтров вида, видимости и переопределений графики, аннотаций, листов, видовых экранов и таблиц. Каждое изменение подтверждается карточкой.",
            ["Families and types: load, author, duplicate, rename, audit"] = "Семейства и типы: загрузка, создание, дублирование, переименование, аудит",
            ["Load families from allowed folders, create and edit family documents, manage family types in the project, audit unused and in-place families. Loading and changes are confirmed with a card."] =
                "Загрузка семейств из разрешённых папок, создание и редактирование документов семейств, управление типами семейств в проекте, аудит неиспользуемых и встроенных семейств. Загрузка и изменения подтверждаются карточкой.",
            ["Model checks: statistics, health, warnings, quantities, clashes, duplicates"] = "Проверки модели: статистика, здоровье, предупреждения, объёмы, коллизии, дубликаты",
            ["Counts, material quantities, warnings, parameter completeness, duplicate marks, naming checks, clash detection and geometry measurements. Read only; large results go to result sets."] =
                "Подсчёты, объёмы материалов, предупреждения, заполненность параметров, дубликаты марок, проверка именования, поиск пересечений и измерения геометрии. Только чтение; большие результаты попадают в наборы.",
            ["MEP: systems, connectors, networks, ducts, pipes and conduits"] = "Инженерные сети: системы, соединители, сети, воздуховоды, трубы и лотки",
            ["Read mechanical, piping and electrical systems and connectors, list MEP types, audit network sizes, create ducts, pipes, conduits and cable trays, add fittings and spaces from linked rooms. Creation is confirmed with a card."] =
                "Чтение механических, трубопроводных и электрических систем и соединителей, выбор типов, проверка размеров сетей, создание воздуховодов, труб, коробов, лотков, фасонных элементов и пространств по помещениям связанной модели. Создание подтверждается карточкой.",
            ["Links and coordination: Revit and CAD links, shared coordinates"] = "Связи и координация: связанные модели и CAD, общие координаты",
            ["List, add, unload, pin and remove Revit and CAD links, read shared coordinates, clean imported CAD. Changes are confirmed with a card."] =
                "Список, добавление, выгрузка, закрепление и удаление связей Revit и CAD, общие координаты, очистка импортированного CAD. Изменения подтверждаются карточкой.",
            ["Document and files: open, save, synchronize, export, purge, worksets"] = "Документ и файлы: открытие, сохранение, синхронизация, экспорт, очистка, рабочие наборы",
            ["Open, save, save as, close and synchronize the model; export PDF, DWG, DXF, DGN, DWF, DWFx, SAT, FBX, NWC, STL, OBJ, STEP, IFC, gbXML, PNG; purge unused content; manage worksets. Files are written only to folders allowed to the chat; write actions always require confirmation."] =
                "Открытие, сохранение, сохранение как, закрытие и синхронизация модели; экспорт PDF, DWG, DXF, DGN, DWF, DWFx, SAT, FBX, NWC, STL, OBJ, STEP, IFC, gbXML, PNG; очистка неиспользуемого; управление рабочими наборами. Файлы пишутся только в папки, разрешённые чату; операции записи всегда требуют подтверждения.",
        };
    }
}

