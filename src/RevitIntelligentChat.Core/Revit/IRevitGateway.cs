using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace RevitIntelligentChat.Core.Revit
{
    /// <summary>
    /// Шлюз к открытому документу Revit. Все вызовы приходят с фонового потока агента; реализация сама переводит их на UI-поток Revit
    /// (ExternalEvent) и не вызывает Revit API из чужого потока. Операции называются по имени инструмента.
    /// </summary>
    public interface IRevitGateway
    {
        /// <summary>Выполняет read-инструмент. Ошибки для модели: <see cref="NetIntelligentChat.Core.Tools.ToolFailure"/> или <see cref="RevitToolException"/>.</summary>
        Task<RevitReadResult> ReadAsync(string tool, JObject arguments, CancellationToken cancellation);

        /// <summary>
        /// Готовит изменение: проверяет аргументы по текущему документу, разрешает имена в id, считает строки карточки подтверждения.
        /// Модель ещё не меняется — можно вызвать в режиме dryRun.
        /// </summary>
        Task<RevitWritePlan> PrepareWriteAsync(string tool, JObject arguments, CancellationToken cancellation);

        /// <summary>Применяет ранее подготовленный план одной транзакцией Revit и возвращает итог (applied, id, проверка значений и т. п.).</summary>
        Task<JObject> ApplyWriteAsync(string tool, RevitWritePlan plan, CancellationToken cancellation);
    }
}
