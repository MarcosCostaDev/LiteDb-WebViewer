namespace LiteDb.WebViewer.Components;

/// <summary>A file read from the user's disk.</summary>
/// <param name="Name">File name.</param>
/// <param name="Bytes">Content.</param>
public sealed record PickedFile(string Name, byte[] Bytes);
