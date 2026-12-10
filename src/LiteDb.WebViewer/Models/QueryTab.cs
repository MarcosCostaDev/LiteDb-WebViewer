using BlazorMonaco;
using BlazorMonaco.Editor;
using LiteDb.WebViewer.Services;

namespace LiteDb.WebViewer.Models;

/// <summary>Which result view is shown under the editor.</summary>
public enum ResultView
{
    /// <summary>Documents as a grid.</summary>
    Grid,

    /// <summary>Documents as JSON text.</summary>
    Text,

    /// <summary>The parameters document.</summary>
    Parameters,
}

/// <summary>
/// One query tab: its editor model, cursor and last result. Port of the desktop Studio's <c>TaskData</c>.
/// </summary>
public sealed class QueryTab
{
    private string? _text;
    private string? _parameters;

    /// <summary>Initializes a tab.</summary>
    /// <param name="number">Sequence number used for the default title.</param>
    /// <param name="fileName">Loaded .sql file name, if any.</param>
    public QueryTab(int number, string? fileName)
    {
        Number = number;
        FileName = fileName;
    }

    /// <summary>Gets the DOM/tab id.</summary>
    public string Id { get; } = "q" + Guid.NewGuid().ToString("N")[..8];

    /// <summary>Gets the sequence number.</summary>
    public int Number { get; }

    /// <summary>Gets or sets the .sql file name (set after Load or first Save).</summary>
    public string? FileName { get; set; }

    /// <summary>Gets the tab title.</summary>
    public string Title => FileName ?? $"Query {Number}";

    /// <summary>Gets or sets the Monaco model holding the SQL.</summary>
    public TextModel? Model { get; set; }

    /// <summary>Gets or sets the initial content until the model is created.</summary>
    public string InitialContent { get; set; } = "";

    /// <summary>Gets or sets the saved cursor position.</summary>
    public Position? Position { get; set; }

    /// <summary>Gets or sets the selected result view.</summary>
    public ResultView View { get; set; } = ResultView.Grid;

    /// <summary>Gets or sets whether a query is running.</summary>
    public bool Executing { get; set; }

    /// <summary>Gets the last result.</summary>
    public QueryResult? Result { get; private set; }

    /// <summary>Gets a token that changes with every result (used to reset the grid).</summary>
    public int ResultVersion { get; private set; }

    /// <summary>Gets the result as JSON text (built on first use).</summary>
    public string Text => _text ??= Result is null ? "" :
        Result.Exception is not null ? ResultFormatter.ToErrorText(Result.Sql, Result.Exception) : ResultFormatter.ToText(Result);

    /// <summary>Gets the parameters as JSON text (built on first use).</summary>
    public string ParametersText => _parameters ??= Result is null ? "" :
        Result.Exception is not null ? ResultFormatter.ToErrorText(Result.Sql, Result.Exception) : ResultFormatter.ToParametersText(Result);

    /// <summary>Stores a new result and clears cached views.</summary>
    /// <param name="result">Result.</param>
    public void SetResult(QueryResult? result)
    {
        Result = result;
        ResultVersion++;
        _text = null;
        _parameters = null;
    }
}
