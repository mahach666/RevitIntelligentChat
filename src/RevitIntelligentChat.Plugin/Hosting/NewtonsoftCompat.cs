using Newtonsoft.Json;

namespace Newtonsoft.Json.Linq
{
    /// <summary>
    /// Совместимость с Newtonsoft.Json 13.0.1–13.0.3, которые уже загружены в Revit 2023–2027
    /// (и другими надстройками) под той же идентичностью сборки 13.0.0.0.
    /// В этих версиях удалён перегруженный ToString(Formatting), возвращённый только в 13.0.4;
    /// расширение вызывается компилятором вместо него и переводит вызов в ToString(Formatting, JsonConverter[]),
    /// присутствующий во всех версиях 13.x. Сборка компилируется против Newtonsoft.Json 13.0.1.
    /// </summary>
    internal static class JTokenCompatExtensions
    {
        public static string ToString(this JToken token, Formatting formatting)
        {
            return token.ToString(formatting, null);
        }
    }
}
