using System;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;

namespace RevitIntelligentChat.Core.Revit
{
    /// <summary>Таблица, которую инструмент отдаёт набором результатов разговора (s1, s2, …), а не строками в контекст модели.</summary>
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

    /// <summary>Картинка ответа инструмента (снимок вида): уходит модели как изображение, если модель его понимает.</summary>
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
    /// Ответ read-инструмента Revit. Обычный ответ — <see cref="Json"/>; табличный — <see cref="Table"/> (ядро кладёт строки в набор
    /// разговора и отдаёт модели первые строки). <see cref="Extra"/> добавляет поля к ответу-таблице, <see cref="Images"/> — картинки.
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
    /// План изменения модели: что именно будет сделано и что увидит пользователь в карточке подтверждения.
    /// <see cref="Payload"/> — данные плана для <see cref="IRevitGateway.ApplyWriteAsync"/> (ядра Revit не касаются).
    /// </summary>
    public sealed class RevitWritePlan
    {
        public string Title { get; set; }
        public string[] Lines { get; set; } = new string[0];
        public string NothingToDo { get; set; }
        public JObject Payload { get; set; }
    }

    /// <summary>Ошибка инструмента Revit с коротким кодом для журнала (текст безопасен для журнала и модели).</summary>
    public sealed class RevitToolException : Exception
    {
        public RevitToolException(string message, string code = null) : base(message)
        {
            Code = code;
        }

        public string Code { get; }
    }
}
