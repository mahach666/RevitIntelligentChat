using Newtonsoft.Json;

namespace Newtonsoft.Json.Linq
{
    /// <summary>
    /// Compatibility with Newtonsoft.Json 13.0.1–13.0.3, which are already loaded in Revit 2023–2027
    /// (and by other add-ins) under the same assembly identity 13.0.0.0.
    /// These versions removed the overloaded ToString(Formatting), which was restored only in 13.0.4;
    /// the extension method is called by the compiler instead and forwards the call to ToString(Formatting, JsonConverter[]),
    /// which is present in all 13.x versions. The assembly is compiled against Newtonsoft.Json 13.0.3.
    /// </summary>
    internal static class JTokenCompatExtensions
    {
        public static string ToString(this JToken token, Formatting formatting)
        {
            return token.ToString(formatting, null);
        }
    }
}
