using System;
using System.IO;
using NetIntelligentChat.Core.Tools;

namespace RevitIntelligentChat.Core.Revit
{
    /// <summary>Shared validation and containment rules for Revit template paths (Core wrappers and the Plugin).</summary>
    public static class RevitTemplatePaths
    {
        public static bool IsRooted(string path, string what = "Template")
        {
            if (string.IsNullOrWhiteSpace(path))
                return false;
            try
            {
                return Path.IsPathRooted(path);
            }
            catch (Exception)
            {
                throw new ToolFailure(what + " contains invalid path characters.");
            }
        }

        public static bool ContainsTraversalOrSeparator(string relativeName)
        {
            if (string.IsNullOrWhiteSpace(relativeName))
                return false;
            return relativeName.IndexOf("..", StringComparison.Ordinal) >= 0
                || relativeName.IndexOf('\\') >= 0
                || relativeName.IndexOf('/') >= 0
                || relativeName.IndexOf(':') >= 0
                || relativeName.IndexOfAny(Path.GetInvalidPathChars()) >= 0;
        }

        public static void ValidateTemplateArgument(string template, bool rooted)
        {
            if (string.IsNullOrWhiteSpace(template) || rooted)
                return;
            if (ContainsTraversalOrSeparator(template))
                throw new ToolFailure("template must be a file name in the Revit templates folder or a full path to an existing template file.");
        }

        public static bool IsUnderRoot(string fullPath, string root)
        {
            var rootFull = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
            return fullPath.StartsWith(rootFull, StringComparison.OrdinalIgnoreCase);
        }
    }
}
