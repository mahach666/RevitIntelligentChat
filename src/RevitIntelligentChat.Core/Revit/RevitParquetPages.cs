using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using NetIntelligentChat.Core.Data;
using NetIntelligentChat.Parquet;

namespace RevitIntelligentChat.Core.Revit
{
    // Keep the compressed buffer in the owning store. Readers have independent positions.
    internal sealed class RevitParquetPages : IDataSetPages, IDataSetScan
    {
        private readonly byte[] _buffer;

        // Called by the version-scoped NetIntelligentChat.SetIds fix for both storage formats.
        internal static int? CompareIntegers(object left, object right)
        {
            if (left is long a && right is long b)
                return a.CompareTo(b);
            if ((left is long || left is string) && (right is long || right is string) &&
                long.TryParse(Cells.Text(left), NumberStyles.Integer, CultureInfo.InvariantCulture, out var x) &&
                long.TryParse(Cells.Text(right), NumberStyles.Integer, CultureInfo.InvariantCulture, out var y))
                return x.CompareTo(y);
            return null;
        }

        internal static IDataSetPages Create(string[] columns, IReadOnlyList<object[]> rows)
        {
            // Revit schedules can contain blank or repeated headings. Preserve their positional cells.
            if (!ParquetTable.ShouldStore("auto", rows.Count) || columns.Any(string.IsNullOrEmpty) ||
                columns.Distinct(StringComparer.OrdinalIgnoreCase).Count() != columns.Length)
                return null;
            return new RevitParquetPages(columns, rows);
        }

        private RevitParquetPages(string[] columns, IReadOnlyList<object[]> rows)
        {
            using var output = new MemoryStream();
            ParquetTable.Write(output, columns, rows);
            _buffer = output.ToArray();
        }

        public List<object[]> Read(int offset, int limit, string[] columns)
        {
            using var input = new MemoryStream(_buffer, writable: false);
            return ParquetTable.Read(input, offset, limit, columns).Rows;
        }

        public IEnumerable<object[]> Scan(string[] columns)
        {
            using var input = new MemoryStream(_buffer, writable: false);
            foreach (var row in ParquetTable.Scan(input, columns))
                yield return row;
        }
    }
}
