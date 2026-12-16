using System;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;

namespace RevitIntelligentChat.Core.Revit
{
    /// <summary>Table returned by a tool as a conversation result set (s1, s2, …) instead of rows in the model context.</summary>
    public sealed class RevitTable
    {
        public RevitTable(string title, string[] columns, IList<object[]> rows, string note = null, bool truncated = false, int previewRows = 25)
        {
            Title = title ?? "";
            Columns = columns ?? throw new ArgumentNullException(nameof(columns));
            Rows = rows ?? new List<object[]>();
            Note = note;
            Truncated = truncated;
            PreviewRows = previewRows;
        }

        public string Title { get; }
        public string[] Columns { get; }
        public IList<object[]> Rows { get; }
        public string Note { get; }
        public bool Truncated { get; }
        public int PreviewRows { get; }
    }

    /// <summary>Image returned by a tool (a view snapshot): sent to the model as an image if the model supports images.</summary>
    public sealed class RevitImage
    {
        public RevitImage(string mimeType, byte[] data, string caption = null)
        {
            MimeType = mimeType;
            Data = data;
            Caption = caption;
        }

        public string MimeType { get; }
        public byte[] Data { get; }
        public string Caption { get; }
    }

    /// <summary>
    /// Result of a Revit read tool. A regular result is <see cref="Json"/>; a tabular one is <see cref="Table"/> (the core puts the rows into a conversation
    /// set and gives the model the first rows). <see cref="Extra"/> adds fields to a table result, <see cref="Images"/> adds images.
    /// </summary>
    public sealed class RevitReadResult
    {
        public JToken Json { get; set; }
        public RevitTable Table { get; set; }
        public JObject Extra { get; set; }
        public IList<RevitImage> Images { get; set; }

        public static RevitReadResult FromJson(JToken json) => new RevitReadResult { Json = json };

        public static RevitReadResult FromTable(RevitTable table, JObject extra = null) => new RevitReadResult { Table = table, Extra = extra };
    }

    /// <summary>
    /// Model change plan: what exactly will be done and what the user will see in the confirmation card.
    /// <see cref="Payload"/> is the plan data for <see cref="IRevitGateway.ApplyWriteAsync"/> (the Revit cores do not touch it).
    /// </summary>
    public sealed class RevitWritePlan
    {
        public string Title { get; set; }
        public string[] Lines { get; set; } = new string[0];
        public string NothingToDo { get; set; }
        public JObject Payload { get; set; }
    }

    /// <summary>Revit tool error with a short log code (the text is safe for logs and the model).</summary>
    public sealed class RevitToolException : Exception
    {
        public RevitToolException(string message, string code = null) : base(message)
        {
            Code = code;
        }

        public string Code { get; }
    }
}
