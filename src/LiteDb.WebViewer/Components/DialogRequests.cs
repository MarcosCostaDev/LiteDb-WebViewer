namespace LiteDb.WebViewer.Components;

/// <summary>Data for the Open database dialog (port of the desktop ConnectionForm).</summary>
public sealed class OpenDatabaseRequest
{
    /// <summary>Gets or sets whether to open read-only.</summary>
    public bool ReadOnly { get; set; }

    /// <summary>Gets or sets the picked file (set when the dialog closes).</summary>
    public PickedFile? File { get; set; }
}

/// <summary>Data for the New database dialog.</summary>
public sealed class NewDatabaseRequest
{
    /// <summary>Gets or sets the file name.</summary>
    public string FileName { get; set; } = "database.db";

    /// <summary>Gets or sets the culture name, or empty for the browser culture.</summary>
    public string Culture { get; set; } = "";

    /// <summary>Gets or sets the CompareOptions name, or empty for the default (IgnoreCase).</summary>
    public string Sort { get; set; } = "";

    /// <summary>Gets or sets the initial file size in MB.</summary>
    public int InitialSizeMb { get; set; }

    /// <summary>Gets the collation string, or <c>null</c> for LiteDB's default.</summary>
    public string? Collation => string.IsNullOrEmpty(Culture)
        ? null
        : string.IsNullOrEmpty(Sort) ? Culture : $"{Culture}/{Sort}";
}

/// <summary>Data for the page debugger dialog.</summary>
public sealed class PageDebuggerRequest
{
    /// <summary>Gets or sets the first page to show.</summary>
    public int StartPage { get; set; }
}
