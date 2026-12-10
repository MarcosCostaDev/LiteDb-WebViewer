using System.Globalization;
using System.Text;
using LiteDB;

namespace LiteDb.WebViewer.Services;

/// <summary>
/// Turns query results into grid cells and JSON text. Port of the desktop Studio's
/// <c>UIExtensions</c> and <c>GrdResult_CellFormatting</c>.
/// </summary>
public static class ResultFormatter
{
    /// <summary>Column used for non-document results.</summary>
    public const string ValueColumn = "[value]";

    /// <summary>Column used for empty documents.</summary>
    public const string RootColumn = "[root]";

    /// <summary>Formats a value for a grid cell.</summary>
    /// <param name="value">Cell value, or <c>null</c> when the document lacks the field.</param>
    /// <returns>Display text.</returns>
    public static string FormatCell(BsonValue? value)
    {
        if (value is null) return "";

        return value.Type switch
        {
            BsonType.MinValue => "-∞",
            BsonType.MaxValue => "+∞",
            BsonType.Boolean => value.AsBoolean ? "true" : "false",
            BsonType.DateTime => value.AsDateTime.ToString(CultureInfo.CurrentCulture),
            BsonType.Null => "(null)",
            BsonType.Binary => Convert.ToBase64String(value.AsBinary),
            BsonType.Int32 or BsonType.Int64 or BsonType.Double or BsonType.Decimal =>
                Convert.ToString(value.RawValue, CultureInfo.CurrentCulture) ?? "",
            BsonType.String => value.AsString,
            BsonType.ObjectId => value.AsObjectId.ToString(),
            BsonType.Guid => value.AsGuid.ToString(),
            _ => JsonSerializer.Serialize(value),
        };
    }

    /// <summary>Returns the CSS class describing a value's type (for alignment and muted nulls).</summary>
    /// <param name="value">Cell value.</param>
    /// <returns>A CSS class name, or an empty string.</returns>
    public static string CellClass(BsonValue? value) => value?.Type switch
    {
        null => "",
        BsonType.Null => "is-null",
        BsonType.Int32 or BsonType.Int64 or BsonType.Double or BsonType.Decimal => "is-number",
        BsonType.Boolean => "is-bool",
        BsonType.Document or BsonType.Array => "is-json",
        _ => "",
    };

    /// <summary>Converts result values into grid rows and an ordered column list.</summary>
    /// <param name="documents">Result values.</param>
    /// <returns>Rows and column names in order of first appearance.</returns>
    public static (List<ResultRow> Rows, List<string> Columns) ToGrid(IReadOnlyList<BsonValue> documents)
    {
        var rows = new List<ResultRow>(documents.Count);
        var columns = new List<string>();
        var seen = new HashSet<string>();

        for (var i = 0; i < documents.Count; i++)
        {
            var value = documents[i];
            var doc = value.IsDocument ? value.AsDocument : new BsonDocument { [ValueColumn] = value };
            var keys = doc.Keys.Count == 0 ? [RootColumn] : doc.Keys.ToList();

            foreach (var key in keys)
            {
                if (seen.Add(key)) columns.Add(key);
            }

            rows.Add(new ResultRow(i + 1, value, doc));
        }

        return (rows, columns);
    }

    /// <summary>Builds the "Text" view: each value as indented JSON, numbered when there are several.</summary>
    /// <param name="result">Query result.</param>
    /// <returns>JSON text.</returns>
    public static string ToText(QueryResult result)
    {
        var docs = result.Documents ?? [];

        if (docs.Count == 0) return "no result";

        var sb = new StringBuilder();

        using (var writer = new StringWriter(sb))
        {
            var json = new JsonWriter(writer) { Pretty = true, Indent = 2 };

            for (var i = 0; i < docs.Count; i++)
            {
                if (docs.Count > 1) writer.WriteLine($"/* {i + 1} */");

                json.Serialize(docs[i]);
                writer.WriteLine();
            }

            if (result.LimitExceeded)
            {
                writer.WriteLine();
                writer.WriteLine($"/* Limit exceeded: showing the first {DatabaseSession.ResultLimit} documents. Add LIMIT to read more. */");
            }
        }

        return sb.ToString();
    }

    /// <summary>Builds the "Parameters" view.</summary>
    /// <param name="result">Query result.</param>
    /// <returns>JSON text.</returns>
    public static string ToParametersText(QueryResult result) => ToJson(result.Parameters);

    /// <summary>Serializes a value as indented JSON.</summary>
    /// <param name="value">Value.</param>
    /// <returns>JSON text.</returns>
    public static string ToJson(BsonValue value)
    {
        var sb = new StringBuilder();

        using (var writer = new StringWriter(sb))
        {
            new JsonWriter(writer) { Pretty = true, Indent = 2 }.Serialize(value ?? BsonValue.Null);
        }

        return sb.ToString();
    }

    /// <summary>
    /// Builds the error text. For a syntax error, shows the SQL around the position with a caret
    /// (port of the desktop <c>BindErrorMessage</c>).
    /// </summary>
    /// <param name="sql">SQL that ran.</param>
    /// <param name="ex">Error.</param>
    /// <returns>Error text.</returns>
    public static string ToErrorText(string sql, Exception ex)
    {
        var sb = new StringBuilder();

        if (ex is not LiteException lex)
        {
            sb.AppendLine(ex.Message);
            sb.AppendLine();
            sb.AppendLine("===================================================");
            sb.AppendLine(ex.StackTrace);
            return sb.ToString();
        }

        sb.AppendLine(ex.Message);

        if (lex.ErrorCode == LiteException.UNEXPECTED_TOKEN && !string.IsNullOrEmpty(sql))
        {
            var text = sql.Trim();
            var p = (int)Math.Min(lex.Position, text.Length);
            var start = Math.Max(p - 30, 1) - 1;
            var end = Math.Min(p + 15, text.Length);
            var length = Math.Max(end - start, 0);

            var snippet = text.Substring(start, length).Replace('\n', ' ').Replace('\r', ' ');
            var caret = Math.Max(length - (end - p), 0);

            sb.AppendLine();
            sb.AppendLine(snippet);
            sb.AppendLine("".PadLeft(caret, '-') + "^");
        }

        return sb.ToString();
    }

    /// <summary>Formats a byte count (e.g. <c>1.4 MB</c>).</summary>
    /// <param name="bytes">Size in bytes.</param>
    /// <returns>Human-readable size.</returns>
    public static string FormatSize(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} B",
        < 1024 * 1024 => $"{bytes / 1024d:0.#} KB",
        < 1024L * 1024 * 1024 => $"{bytes / 1024d / 1024d:0.#} MB",
        _ => $"{bytes / 1024d / 1024d / 1024d:0.##} GB",
    };

    /// <summary>Formats elapsed time like the desktop status bar (<c>00:00:00.0123</c>).</summary>
    /// <param name="elapsed">Elapsed time.</param>
    /// <returns>Formatted time.</returns>
    public static string FormatElapsed(TimeSpan elapsed) => elapsed.ToString(@"hh\:mm\:ss\.ffff", CultureInfo.InvariantCulture);
}

/// <summary>One grid row.</summary>
/// <param name="Number">1-based row number.</param>
/// <param name="Value">Original result value.</param>
/// <param name="Document">Value as a document (wrapped when not a document).</param>
public sealed record ResultRow(int Number, BsonValue Value, BsonDocument Document)
{
    /// <summary>Returns the value of <paramref name="column"/>, or <c>null</c> when absent.</summary>
    /// <param name="column">Column name.</param>
    /// <returns>The value or <c>null</c>.</returns>
    public BsonValue? Get(string column)
    {
        if (column == ResultFormatter.RootColumn && Document.Keys.Count == 0) return "{}";
        return Document.TryGetValue(column, out var v) ? v : null;
    }

    /// <summary>Returns a sortable value (missing fields sort as MinValue).</summary>
    /// <param name="column">Column name.</param>
    /// <returns>The value.</returns>
    public BsonValue SortKey(string column) => Get(column) ?? BsonValue.MinValue;
}
