using Microsoft.JSInterop;

namespace LiteDb.WebViewer.Services;

/// <summary>
/// Typed wrapper over <c>wwwroot/js/studio.js</c>: downloads, IndexedDB storage, settings,
/// keyboard shortcuts and Monaco language setup.
/// </summary>
/// <param name="js">The JavaScript runtime.</param>
public sealed class BrowserInterop(IJSRuntime js) : IAsyncDisposable
{
    private readonly IJSRuntime _js = js ?? throw new ArgumentNullException(nameof(js));
    private IJSObjectReference? _module;

    /// <summary>Returns the studio module, importing it on first use.</summary>
    /// <returns>The module reference.</returns>
    public async ValueTask<IJSObjectReference> GetModuleAsync() =>
        _module ??= await _js.InvokeAsync<IJSObjectReference>("import", "./js/studio.js");

    /// <summary>Starts a browser download of <paramref name="bytes"/>.</summary>
    /// <param name="fileName">Suggested file name.</param>
    /// <param name="bytes">File content.</param>
    /// <param name="contentType">MIME type.</param>
    public async Task DownloadAsync(string fileName, byte[] bytes, string contentType = "application/octet-stream")
        => await (await GetModuleAsync()).InvokeVoidAsync("downloadBytes", fileName, bytes, contentType);

    /// <summary>Clicks an element by id (used to open hidden file inputs).</summary>
    /// <param name="id">Element id.</param>
    public async Task ClickAsync(string id) => await (await GetModuleAsync()).InvokeVoidAsync("clickElement", id);

    /// <summary>Waits until the browser has painted pending UI changes.</summary>
    public async Task NextPaintAsync() => await (await GetModuleAsync()).InvokeVoidAsync("nextPaint");

    /// <summary>Focuses the first element matching <paramref name="selector"/> after the next frame.</summary>
    /// <param name="selector">CSS selector.</param>
    public async Task FocusFirstAsync(string selector) => await (await GetModuleAsync()).InvokeVoidAsync("focusFirst", selector);

    /// <summary>Returns the viewport width and height.</summary>
    public async Task<(int Width, int Height)> GetViewportAsync()
    {
        var size = await (await GetModuleAsync()).InvokeAsync<int[]>("viewportSize");
        return (size[0], size[1]);
    }

    /// <summary>Lists stored databases, newest first.</summary>
    public async Task<IReadOnlyList<RecentDatabase>> GetRecentAsync()
        => await (await GetModuleAsync()).InvokeAsync<RecentDatabase[]>("recentList");

    /// <summary>Stores a database copy in IndexedDB.</summary>
    /// <param name="entry">Entry metadata.</param>
    /// <param name="bytes">Database bytes.</param>
    /// <param name="maxItems">Maximum entries to keep.</param>
    public async Task PutRecentAsync(RecentDatabase entry, byte[] bytes, int maxItems)
        => await (await GetModuleAsync()).InvokeVoidAsync("recentPut", entry.Id, entry.Name, entry.ReadOnly, bytes, maxItems);

    /// <summary>Moves an entry to the top of the recent list.</summary>
    /// <param name="id">Entry id.</param>
    public async Task TouchRecentAsync(string id) => await (await GetModuleAsync()).InvokeVoidAsync("recentTouch", id);

    /// <summary>Reads stored database bytes, or <c>null</c> if missing.</summary>
    /// <param name="id">Entry id.</param>
    public async Task<byte[]?> GetRecentBytesAsync(string id) => await (await GetModuleAsync()).InvokeAsync<byte[]?>("recentGet", id);

    /// <summary>Removes one stored database.</summary>
    /// <param name="id">Entry id.</param>
    public async Task DeleteRecentAsync(string id) => await (await GetModuleAsync()).InvokeVoidAsync("recentDelete", id);

    /// <summary>Removes every stored database.</summary>
    public async Task ClearRecentAsync() => await (await GetModuleAsync()).InvokeVoidAsync("recentClear");

    /// <summary>Reads a setting from localStorage.</summary>
    /// <param name="key">Setting key.</param>
    public async Task<string?> GetSettingAsync(string key) => await (await GetModuleAsync()).InvokeAsync<string?>("settingsGet", key);

    /// <summary>Writes (or removes, when <c>null</c>) a setting in localStorage.</summary>
    /// <param name="key">Setting key.</param>
    /// <param name="value">Value.</param>
    public async Task SetSettingAsync(string key, string? value) => await (await GetModuleAsync()).InvokeVoidAsync("settingsSet", key, value);

    /// <summary>Registers global keyboard shortcuts that call <c>OnShortcutAsync(string)</c> on the target.</summary>
    /// <typeparam name="T">Target type.</typeparam>
    /// <param name="target">Object reference exposing a JS-invokable <c>OnShortcutAsync</c>.</param>
    public async Task RegisterShortcutsAsync<T>(DotNetObjectReference<T> target) where T : class
        => await (await GetModuleAsync()).InvokeVoidAsync("registerShortcuts", target);

    /// <summary>Registers the LiteDB SQL language in Monaco.</summary>
    /// <param name="groups">Keyword groups.</param>
    public async Task RegisterSqlLanguageAsync(SqlKeywordGroups groups)
        => await (await GetModuleAsync()).InvokeVoidAsync("registerSqlLanguage", groups);

    /// <summary>Replaces the SQL completion list.</summary>
    /// <param name="items">Completion items.</param>
    public async Task SetCompletionItemsAsync(IEnumerable<SqlCompletionItem> items)
        => await (await GetModuleAsync()).InvokeVoidAsync("setCompletionItems", items);

    /// <summary>Applies the Monaco theme matching the current Fluent luminance.</summary>
    /// <param name="dark">Whether the dark theme is active.</param>
    public async Task ApplyMonacoThemeAsync(bool dark) => await (await GetModuleAsync()).InvokeVoidAsync("applyMonacoTheme", dark);

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (_module is { } module)
        {
            try
            {
                await module.InvokeVoidAsync("unregisterShortcuts");
                await module.DisposeAsync();
            }
            catch (JSDisconnectedException)
            {
            }
        }
    }
}

/// <summary>A database copy kept in browser storage.</summary>
/// <param name="Id">Stable id.</param>
/// <param name="Name">File name.</param>
/// <param name="Size">Size in bytes.</param>
/// <param name="SavedAt">Unix epoch milliseconds of the last save.</param>
/// <param name="ReadOnly">Whether it was opened read-only.</param>
public sealed record RecentDatabase(string Id, string Name, long Size, double SavedAt, bool ReadOnly)
{
    /// <summary>Gets the local time of the last save.</summary>
    public DateTime SavedAtLocal => DateTimeOffset.FromUnixTimeMilliseconds((long)SavedAt).LocalDateTime;
}
