using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using NetIntelligentChat.Core.Tools;
using static RevitIntelligentChat.Core.Revit.RevitSchema;

namespace RevitIntelligentChat.Core.Revit
{
    public sealed partial class RevitTools
    {
        private IEnumerable<ToolEntry> EditEntries()
        {
            const string g = RevitToolGroups.Edit;

            yield return GatewayWrite(g, "set_parameters",
                "Записать значения параметров у элементов (экземпляров или типов) одной транзакцией с карточкой подтверждения. Параметр ищется по имени, BuiltInParameter (например, ALL_MODEL_MARK) или GUID общего параметра; тип параметра определяется сам (экземпляр или тип). Значение — в единицах отображения проекта Revit (число или строка), clear=true очищает значение. После записи значения перечитываются; ответ содержит применённые и ошибки. Принимает items или набор sN с колонками elementId (id), parameter, value (и clear).",
                ToolArgs.Schema(new JObject
                {
                    ["items"] = Array(Object(new[]
                    {
                        P("elementId", Int("ElementId элемента или типа")),
                        P("parameter", Str("Имя параметра, BuiltInParameter или GUID общего параметра")),
                        P("value", new JObject { ["description"] = "Новое значение (строка, число, true/false); не задавай вместе с clear" }),
                        P("clear", Bool("Очистить значение параметра")),
                    }, "elementId", "parameter"), "Список изменений"),
                    ["set"] = Str("Id набора sN с колонками elementId, parameter, value (альтернатива items)"),
                    ["parameter"] = Str("Общий параметр для всех строк набора sN (если в наборе нет колонки parameter)"),
                    ["dryRun"] = Bool("Показать план без изменения модели"),
                }));

            yield return GatewayWrite(g, "modify_parameters",
                "Массово изменить один параметр у элементов, найденных по фильтру (категории, семейство, тип, уровень, filters параметров) или по списку elementIds / набору set. operation: set — присвоить value; prefix/suffix — добавить строку к значению; find_replace — заменить подстроку find на replace; clear — очистить. Показывает число элементов и примеры до/после; dryRun — без изменения. Одна транзакция, карточка, проверка чтением.",
                ToolArgs.Schema(new JObject
                {
                    ["elementIds"] = Ids("ElementId элементов (или используй set)"),
                    ["categories"] = Strs("Категории для отбора"),
                    ["family"] = Str("Семейство для отбора"),
                    ["type"] = Str("Тип для отбора"),
                    ["level"] = Str("Уровень для отбора"),
                    ["filters"] = Obj("Фильтры по параметрам, как в query_elements"),
                    ["parameter"] = Str("Имя параметра, BuiltInParameter или GUID"),
                    ["operation"] = Enum("Операция", "set", "prefix", "suffix", "find_replace", "clear"),
                    ["value"] = Str("Значение для set, prefix или suffix"),
                    ["find"] = Str("Что заменить для find_replace"),
                    ["replace"] = Str("На что заменить для find_replace"),
                    ["dryRun"] = Bool("Показать план без изменения модели"),
                }, "parameter", "operation"));

            yield return GatewayWrite(g, "transform_elements",
                "Преобразовать элементы одной операцией и одной карточкой подтверждения. action: move (смещение offset, мм); rotate (angle градусов вокруг оси axis x|y|z или прямой axisStart–axisEnd, центр center); copy (копии со смещением offset и/или на вид targetViewId); mirror (плоскость planeOrigin + planeNormal; mirrorCopies=true — создать зеркальные копии); array (линейные копии: count копий с шагом offset); pin/unpin. Список elementIds или набор set.",
                ToolArgs.Schema(new JObject
                {
                    ["elementIds"] = Ids("ElementId элементов (или используй set)"),
                    ["action"] = Enum("Операция", "move", "rotate", "copy", "mirror", "array", "pin", "unpin"),
                    ["offset"] = Vector("Смещение (move, copy) или шаг (array), мм"),
                    ["angle"] = Num("Угол поворота в градусах (rotate)"),
                    ["axis"] = Enum("Ось поворота (rotate)", "x", "y", "z"),
                    ["center"] = Point("Центр поворота (rotate), мм; по умолчанию центр габарита элементов"),
                    ["axisStart"] = Point("Начало произвольной оси поворота (rotate), мм"),
                    ["axisEnd"] = Point("Конец произвольной оси поворота (rotate), мм"),
                    ["targetViewId"] = Int("Вид назначения для copy"),
                    ["planeOrigin"] = Point("Точка плоскости зеркала (mirror), мм"),
                    ["planeNormal"] = Vector("Нормаль плоскости зеркала (mirror), мм"),
                    ["mirrorCopies"] = Bool("Для mirror: создать копии, оставив исходные элементы"),
                    ["count"] = Int("Для array: число копий (не считая исходные)"),
                    ["dryRun"] = Bool("Показать план без изменения модели"),
                }, "action"));

            yield return GatewayWrite(g, "delete_elements",
                "Удалить элементы из модели. Всегда подтверждается карточкой, даже в режиме «Без подтверждений». Показывает число элементов, их категории и предупреждения о зависимых элементах. Список elementIds или набор set; dryRun — только показать, что будет удалено.",
                ToolArgs.Schema(new JObject
                {
                    ["elementIds"] = Ids("ElementId элементов (или используй set)"),
                    ["dryRun"] = Bool("Показать, что будет удалено, без изменения модели"),
                }));

            yield return GatewayWrite(g, "change_element_type",
                "Сменить тип элементов на другой тип того же класса (typeId из list_families или typeName «Семейство: Тип» / имя типа). Несовместимые элементы пропускаются с причиной. Список elementIds или набор set.",
                ToolArgs.Schema(new JObject
                {
                    ["elementIds"] = Ids("ElementId элементов (или используй set)"),
                    ["typeId"] = Int("ElementId типа назначения"),
                    ["typeName"] = Str("Имя типа или «Семейство: Тип»"),
                    ["dryRun"] = Bool("Показать план без изменения модели"),
                }));

            yield return GatewayWrite(g, "create_levels",
                "Создать уровни: name, elevation (мм от нуля проекта), isBuildingStory, createPlanView (создать план этажа), createCeilingPlan. Возвращает id созданных уровней и видов.",
                ToolArgs.Schema(new JObject
                {
                    ["levels"] = Array(Object(new[]
                    {
                        P("name", Str("Имя уровня")),
                        P("elevation", Num("Отметка в мм от нуля проекта")),
                        P("isBuildingStory", Bool("Считать этажом (по умолчанию true)")),
                        P("createPlanView", Bool("Создать план этажа (по умолчанию true)")),
                        P("createCeilingPlan", Bool("Создать план потолка (по умолчанию false)")),
                    }, "name", "elevation"), "Создаваемые уровни"),
                    ["dryRun"] = Bool("Показать план без изменения модели"),
                }, "levels"));

            yield return GatewayWrite(g, "create_grids",
                "Создать оси по отрезкам на плане: name, start и end в мм (z — отметка), необязательные xExtentMin/xExtentMax/yExtentMin/yExtentMax для 3D-протяжённости. Имя не меняется, если ось с таким именем уже есть.",
                ToolArgs.Schema(new JObject
                {
                    ["grids"] = Array(Object(new[]
                    {
                        P("name", Str("Имя оси")),
                        P("start", Point("Начало оси, мм")),
                        P("end", Point("Конец оси, мм")),
                    }, "start", "end"), "Создаваемые оси"),
                    ["dryRun"] = Bool("Показать план без изменения модели"),
                }, "grids"));

            yield return GatewayWrite(g, "create_walls",
                "Создать стены по отрезкам: start и end в мм, typeName («Семейство: Тип» или имя типа) или typeId (если не указан — первый доступный тип стены), level (имя или id; по умолчанию уровень с отметкой 0), height мм (по умолчанию 3000), baseOffset мм, structural, flip.",
                ToolArgs.Schema(new JObject
                {
                    ["walls"] = Array(Object(new[]
                    {
                        P("start", Point("Начало стены, мм")),
                        P("end", Point("Конец стены, мм")),
                        P("typeName", Str("Имя типа стены или «Семейство: Тип»")),
                        P("typeId", Int("ElementId типа стены")),
                        P("level", Str("Имя или id уровня")),
                        P("height", Num("Высота стены, мм (по умолчанию 3000)")),
                        P("baseOffset", Num("Смещение от уровня, мм (по умолчанию 0)")),
                        P("structural", Bool("Несущая стена")),
                        P("flip", Bool("Развернуть стену")),
                    }, "start", "end"), "Создаваемые стены"),
                    ["dryRun"] = Bool("Показать план без изменения модели"),
                }, "walls"));

            yield return GatewayWrite(g, "create_floors",
                "Создать перекрытия по замкнутому контуру points (мм) на уровне level (имя или id): typeName или typeId типа перекрытия (по умолчанию первый доступный), offset мм (по умолчанию 0), structural. Контур замыкается автоматически.",
                ToolArgs.Schema(new JObject
                {
                    ["floors"] = Array(Object(new[]
                    {
                        P("points", Points("Замкнутый контур перекрытия, мм")),
                        P("level", Str("Имя или id уровня")),
                        P("typeName", Str("Имя типа перекрытия или «Семейство: Тип»")),
                        P("typeId", Int("ElementId типа перекрытия")),
                        P("offset", Num("Смещение от уровня, мм (по умолчанию 0)")),
                        P("structural", Bool("Несущее перекрытие")),
                    }, "points", "level"), "Создаваемые перекрытия"),
                    ["dryRun"] = Bool("Показать план без изменения модели"),
                }, "floors"));

            yield return GatewayWrite(g, "create_ceilings",
                "Создать потолки по замкнутому контуру points (мм) на уровне level (имя или id): typeName или typeId типа потолка (по умолчанию первый доступный), offset мм (по умолчанию 0). Контур замыкается автоматически.",
                ToolArgs.Schema(new JObject
                {
                    ["ceilings"] = Array(Object(new[]
                    {
                        P("points", Points("Замкнутый контур потолка, мм")),
                        P("level", Str("Имя или id уровня")),
                        P("typeName", Str("Имя типа потолка или «Семейство: Тип»")),
                        P("typeId", Int("ElementId типа потолка")),
                        P("offset", Num("Смещение от уровня, мм (по умолчанию 0)")),
                    }, "points", "level"), "Создаваемые потолки"),
                    ["dryRun"] = Bool("Показать план без изменения модели"),
                }, "ceilings"));

            yield return GatewayWrite(g, "create_rooms",
                "Создать помещения на уровне level в точке point (x, y в мм в пределах замкнутого контура стен на плане; z не важен). Можно сразу задать name и number. Возвращает id и признак размещения.",
                ToolArgs.Schema(new JObject
                {
                    ["rooms"] = Array(Object(new[]
                    {
                        P("level", Str("Имя или id уровня")),
                        P("point", Point("Точка внутри будущего помещения, мм")),
                        P("name", Str("Имя помещения (необязательно)")),
                        P("number", Str("Номер помещения (необязательно)")),
                    }, "level", "point"), "Создаваемые помещения"),
                    ["dryRun"] = Bool("Показать план без изменения модели"),
                }, "rooms"));

            yield return GatewayWrite(g, "create_family_instances",
                "Разместить экземпляры семейств. mode=point — точка point в мм (z — абсолютная отметка или отметка уровня + offset), rotation градусы; mode=line — отрезок start–end в мм для линейных семейств. typeName («Семейство: Тип» или имя типа) или typeId из list_families, level (имя или id). Возвращает id созданных экземпляров.",
                ToolArgs.Schema(new JObject
                {
                    ["instances"] = Array(Object(new[]
                    {
                        P("typeName", Str("Имя типа или «Семейство: Тип»")),
                        P("typeId", Int("ElementId типа")),
                        P("level", Str("Имя или id уровня")),
                        P("mode", Enum("Режим размещения", "point", "line")),
                        P("point", Point("Точка размещения для point, мм")),
                        P("start", Point("Начало для line, мм")),
                        P("end", Point("Конец для line, мм")),
                        P("rotation", Num("Поворот вокруг вертикальной оси в градусах (point)")),
                    }, "level"), "Размещаемые экземпляры"),
                    ["dryRun"] = Bool("Показать план без изменения модели"),
                }, "instances"));

            yield return GatewayWrite(g, "create_structural_members",
                "Создать несущие элементы: kind=column или foundation — по точке point на уровне level; kind=beam или brace — по отрезку start–end на уровне level. typeName («Семейство: Тип» или имя типа) или typeId несущего семейства.",
                ToolArgs.Schema(new JObject
                {
                    ["members"] = Array(Object(new[]
                    {
                        P("kind", Enum("Вид элемента", "column", "beam", "brace", "foundation")),
                        P("typeName", Str("Имя типа или «Семейство: Тип»")),
                        P("typeId", Int("ElementId типа")),
                        P("level", Str("Имя или id уровня")),
                        P("point", Point("Точка для column/foundation, мм")),
                        P("start", Point("Начало для beam/brace, мм")),
                        P("end", Point("Конец для beam/brace, мм")),
                    }, "kind", "level"), "Создаваемые несущие элементы"),
                    ["dryRun"] = Bool("Показать план без изменения модели"),
                }, "members"));

            yield return GatewayWrite(g, "create_material",
                "Создать материал (или скопировать существующий duplicateFrom): name, colorR/colorG/colorB (0–255), transparency (0–100), shininess (0–100), smoothness (0–100), description. Возвращает id созданного материала.",
                ToolArgs.Schema(new JObject
                {
                    ["materials"] = Array(Object(new[]
                    {
                        P("name", Str("Имя материала")),
                        P("duplicateFrom", Str("Имя существующего материала для копирования")),
                        P("colorR", Int("Красный 0–255")),
                        P("colorG", Int("Зелёный 0–255")),
                        P("colorB", Int("Синий 0–255")),
                        P("transparency", Int("Прозрачность 0–100")),
                        P("shininess", Int("Блеск 0–100")),
                        P("smoothness", Int("Гладкость 0–100")),
                        P("description", Str("Описание материала")),
                    }, "name"), "Создаваемые материалы"),
                    ["dryRun"] = Bool("Показать план без изменения модели"),
                }, "materials"));

            yield return GatewayWrite(g, "assign_material",
                "Назначить материал элементам (по elementIds или набору set): materialName или materialId. Материал назначается на элемент целиком; для многослойных конструкций (стены, перекрытия) используй параметры материалов или create_material с последующей проверкой.",
                ToolArgs.Schema(new JObject
                {
                    ["elementIds"] = Ids("ElementId элементов (или используй set)"),
                    ["materialName"] = Str("Имя материала"),
                    ["materialId"] = Int("ElementId материала"),
                    ["dryRun"] = Bool("Показать план без изменения модели"),
                }));

            yield return GatewayWrite(g, "set_element_phase",
                "Установить фазу создания (kind=created) или сноса (kind=demolished) элементам (elementIds или set): phase — имя, id фазы или «нет» для очистки фазы сноса.",
                ToolArgs.Schema(new JObject
                {
                    ["elementIds"] = Ids("ElementId элементов (или используй set)"),
                    ["phase"] = Str("Имя или id фазы; для сноса можно «нет»"),
                    ["kind"] = Enum("Какая фаза", "created", "demolished"),
                    ["dryRun"] = Bool("Показать план без изменения модели"),
                }, "phase"));

            yield return GatewayWrite(g, "manage_groups",
                "Управление группами модели: action=create — создать группу с именем name из элементов elementIds; action=ungroup — разгруппировать группу groupId (или groupName) и оставить элементы отдельными.",
                ToolArgs.Schema(new JObject
                {
                    ["action"] = Enum("Операция", "create", "ungroup"),
                    ["name"] = Str("Имя новой группы (create)"),
                    ["elementIds"] = Ids("ElementId элементов группы (create)"),
                    ["groupId"] = Int("ElementId группы (ungroup)"),
                    ["groupName"] = Str("Имя группы (ungroup)"),
                    ["dryRun"] = Bool("Показать план без изменения модели"),
                }, "action"));

            yield return GatewayWrite(g, "manage_join",
                "Соединить или разъединить геометрию элементов: action=join — соединить первый элемент с каждым следующим из elementIds (JoinGeometry); action=unjoin — разъединить. Все элементы — в объёмной геометрии модели.",
                ToolArgs.Schema(new JObject
                {
                    ["action"] = Enum("Операция", "join", "unjoin"),
                    ["elementIds"] = Ids("ElementId элементов: первый соединяется с остальными (не менее 2)"),
                    ["dryRun"] = Bool("Показать план без изменения модели"),
                }, "action", "elementIds"));
        }
    }
}
