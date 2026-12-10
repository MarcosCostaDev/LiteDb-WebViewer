using System.Text.RegularExpressions;
using System.Xml.Linq;
using LiteDB;

namespace LiteDb.WebViewer.Services;

/// <summary>Keyword groups used to build the Monaco tokenizer.</summary>
/// <param name="Keywords">SQL statement keywords.</param>
/// <param name="Methods">Expression methods and pragmas.</param>
/// <param name="Values">Literal keywords (TRUE, FALSE, NULL).</param>
/// <param name="WordOperators">Word operators (AND, OR, LIKE, ...).</param>
public sealed record SqlKeywordGroups(string[] Keywords, string[] Methods, string[] Values, string[] WordOperators);

/// <summary>A code-completion entry sent to Monaco.</summary>
/// <param name="Label">Inserted text.</param>
/// <param name="Kind">One of <c>method</c>, <c>keyword</c>, <c>collection</c>, <c>system</c>.</param>
/// <param name="Detail">Description shown next to the item.</param>
public sealed record SqlCompletionItem(string Label, string Kind, string? Detail);

/// <summary>
/// LiteDB SQL vocabulary: reads the original LiteDB Studio <c>SQL-Mode.xshd</c> syntax definition
/// (embedded resource) and LiteDB's <see cref="BsonExpression.Methods"/>, like the desktop
/// <c>SqlCodeCompletion</c> class did.
/// </summary>
public static partial class SqlLanguage
{
    private const string ResourceName = "LiteDb.WebViewer.Resources.SQL-Mode.xshd";

    private static readonly Lazy<SqlKeywordGroups> LazyGroups = new(Load);

    /// <summary>Gets the keyword groups.</summary>
    public static SqlKeywordGroups Groups => LazyGroups.Value;

    /// <summary>Builds the completion list: keywords, methods and, when given, the database collections.</summary>
    /// <param name="collections">Collections of the open database (may be empty).</param>
    /// <returns>Completion items.</returns>
    public static IReadOnlyList<SqlCompletionItem> BuildCompletion(IEnumerable<CollectionInfo> collections)
    {
        var items = new List<SqlCompletionItem>();

        foreach (var m in BsonExpression.Methods.OrderBy(x => x.Name))
        {
            var args = string.Join(", ", m.GetParameters().Select(p => p.Name));
            items.Add(new SqlCompletionItem(m.Name, "method", $"{m.Name}({args})"));
        }

        items.AddRange(Groups.Keywords.Order().Select(k => new SqlCompletionItem(k, "keyword", null)));

        foreach (var col in collections)
        {
            items.Add(new SqlCompletionItem(col.Name, col.IsSystem ? "system" : "collection",
                col.IsSystem ? "System collection" : "User collection"));
        }

        // Method overloads share a name: keep the first one of each label/kind.
        return items.DistinctBy(x => (x.Label, x.Kind)).ToList();
    }

    private static SqlKeywordGroups Load()
    {
        using var stream = typeof(SqlLanguage).Assembly.GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException($"Embedded resource '{ResourceName}' was not found.");

        var doc = XDocument.Load(stream);

        string[] Group(string name) => doc.Descendants("KeyWords")
            .Where(k => (string?)k.Attribute("name") == name)
            .Elements("Key")
            .Select(k => (string?)k.Attribute("word") ?? "")
            .Where(w => w.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        var methods = Group("SqlMethods")
            .Concat(BsonExpression.Methods.Select(m => m.Name))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        return new SqlKeywordGroups(
            Group("SqlKeywordsNormal"),
            methods,
            Group("ValueKeywords"),
            Group("ComparisonKeywords").Where(w => WordRegex().IsMatch(w)).ToArray());
    }

    [GeneratedRegex("^[A-Za-z]+$")]
    private static partial Regex WordRegex();
}
