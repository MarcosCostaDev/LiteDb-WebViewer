namespace LiteDb.WebViewer.Components;

/// <summary>Tree menu actions that are not SQL snippets.</summary>
public enum TreeCommand
{
    /// <summary>Download a collection as a JSON file.</summary>
    ExportJson,

    /// <summary>Upload a JSON file and prepare an import query.</summary>
    ImportJson,
}

/// <summary>A tree menu action and the collection it applies to.</summary>
/// <param name="Command">The action.</param>
/// <param name="Collection">Collection name, or <c>null</c> for database-level actions.</param>
public sealed record TreeCommandArgs(TreeCommand Command, string? Collection);
