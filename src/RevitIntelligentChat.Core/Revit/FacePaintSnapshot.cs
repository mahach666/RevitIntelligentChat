using System;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace RevitIntelligentChat.Core.Revit
{
    public static class FacePaintSnapshot
    {
        // Tessellated edges are grouped into ordered loops. Group boundaries are part of the signature.
        public static string BoundaryHash(JArray boundaries)
        {
            using (var sha = SHA256.Create())
                return Convert.ToBase64String(sha.ComputeHash(Encoding.UTF8.GetBytes(boundaries.ToString(Formatting.None))));
        }
    }
}
