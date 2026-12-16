using NetIntelligentChat.Core.Host;
using NetIntelligentChat.Core.Settings;

namespace RevitIntelligentChat.Core.Revit
{
    /// <summary>
    /// Настройки первого запуска чата в Revit. Чат открывается в режиме «С подтверждением»: инструменты записи сразу доступны модели,
    /// а каждое изменение подтверждается карточкой. Применяется только пока у пользователя нет файла настроек.
    /// </summary>
    public static class RevitDefaults
    {
        public static ChatSettings FirstRun() => new ChatSettings { DefaultWriteMode = WriteMode.ReadWrite };
    }
}
