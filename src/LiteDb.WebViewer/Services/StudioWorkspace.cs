using System.Globalization;

namespace LiteDb.WebViewer.Services;

/// <summary>
/// Ties the open database to browser storage: the recent list, "load last database on startup",
/// saving a copy after changes, and downloading the file.
/// </summary>
/// <param name="session">The database session.</param>
/// <param name="browser">Browser interop.</param>
/// <param name="logger">Logger.</param>
public sealed class StudioWorkspace(DatabaseSession session, BrowserInterop browser, ILogger<StudioWorkspace> logger)
{
    private const string LastIdKey = "lastId";
    private const string LoadLastKey = "loadLastOnStartup";
    private const string MaxRecentKey = "maxRecentItems";

    private readonly DatabaseSession _session = session ?? throw new ArgumentNullException(nameof(session));
    private readonly BrowserInterop _browser = browser ?? throw new ArgumentNullException(nameof(browser));
    private readonly ILogger<StudioWorkspace> _logger = logger ?? throw new ArgumentNullException(nameof(logger));

    /// <summary>Gets the id of the open database in the recent list (null when not stored, e.g. the sample).</summary>
    public string? RecentId { get; private set; }

    /// <summary>Gets the recent list, newest first.</summary>
    public IReadOnlyList<RecentDatabase> Recent { get; private set; } = [];

    /// <summary>Gets whether the last database opens on startup.</summary>
    public bool LoadLastOnStartup { get; private set; }

    /// <summary>Gets how many databases the recent list keeps.</summary>
    public int MaxRecentItems { get; private set; } = 10;

    /// <summary>Gets the error from the last browser-storage write, if it failed.</summary>
    public string? StorageError { get; private set; }

    /// <summary>Loads settings and the recent list.</summary>
    public async Task InitializeAsync()
    {
        LoadLastOnStartup = await _browser.GetSettingAsync(LoadLastKey) == "true";

        if (int.TryParse(await _browser.GetSettingAsync(MaxRecentKey), NumberStyles.Integer, CultureInfo.InvariantCulture, out var max))
        {
            MaxRecentItems = Math.Clamp(max, 1, 50);
        }

        await RefreshRecentAsync();
    }

    /// <summary>Re-reads the recent list from IndexedDB.</summary>
    public async Task RefreshRecentAsync()
    {
        try
        {
            Recent = await _browser.GetRecentAsync();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not read the recent database list.");
            Recent = [];
        }
    }

    /// <summary>Opens a file picked by the user and stores a copy in the recent list.</summary>
    /// <param name="fileName">File name.</param>
    /// <param name="bytes">File bytes.</param>
    /// <param name="readOnly">Open read-only.</param>
    public async Task OpenFileAsync(string fileName, byte[] bytes, bool readOnly)
    {
        _session.Open(fileName, bytes, readOnly);
        RecentId = Guid.NewGuid().ToString("N");
        await StoreAsync(bytes);
    }

    /// <summary>Opens a database from the recent list.</summary>
    /// <param name="entry">Recent entry.</param>
    /// <param name="readOnly">Open read-only (overrides how it was stored).</param>
    /// <exception cref="DatabaseOpenException">The stored copy is missing or unreadable.</exception>
    public async Task OpenRecentAsync(RecentDatabase entry, bool? readOnly = null)
    {
        var bytes = await _browser.GetRecentBytesAsync(entry.Id)
            ?? throw new DatabaseOpenException($"The stored copy of \"{entry.Name}\" is gone. It may have been cleared with the browser data.");

        _session.Open(entry.Name, bytes, readOnly ?? entry.ReadOnly);
        RecentId = entry.Id;

        await _browser.TouchRecentAsync(entry.Id);
        await _browser.SetSettingAsync(LastIdKey, entry.Id);
        await RefreshRecentAsync();
    }

    /// <summary>Creates a new empty database and stores it in the recent list.</summary>
    /// <param name="fileName">File name.</param>
    /// <param name="collation">Collation, or null for the default.</param>
    /// <param name="initialSizeMb">Initial size in MB.</param>
    public async Task CreateNewAsync(string fileName, string? collation, int initialSizeMb)
    {
        _session.CreateNew(fileName, collation, initialSizeMb);
        RecentId = Guid.NewGuid().ToString("N");
        await StoreAsync(_session.GetFileBytes());
    }

    /// <summary>Opens the sample database. It is not stored in the recent list.</summary>
    public Task OpenSampleAsync()
    {
        _session.CreateNew(SampleDatabase.FileName, null, 0);
        SampleDatabase.Populate(_session.Database);
        _session.GetFileBytes(); // checkpoint, so the sample starts with an empty log
        _session.AcceptChanges();
        RecentId = null;
        return Task.CompletedTask;
    }

    /// <summary>Opens the last database when "load last database on startup" is on.</summary>
    /// <returns><c>true</c> when a database was opened.</returns>
    public async Task<bool> TryOpenLastAsync()
    {
        if (!LoadLastOnStartup) return false;

        var lastId = await _browser.GetSettingAsync(LastIdKey);
        var entry = Recent.FirstOrDefault(r => r.Id == lastId) ?? Recent.FirstOrDefault();

        if (entry is null) return false;

        await OpenRecentAsync(entry);
        return true;
    }

    /// <summary>Saves a copy to browser storage when the data changed and no transaction is open.</summary>
    public async Task SaveToBrowserIfNeededAsync()
    {
        if (RecentId is null || !_session.IsOpen || !_session.NeedsBrowserSave || _session.InTransaction || _session.ReadOnly)
        {
            return;
        }

        await StoreAsync(_session.GetFileBytes());
    }

    /// <summary>Downloads the database file.</summary>
    public async Task DownloadAsync()
    {
        var bytes = _session.GetFileBytes();
        await _browser.DownloadAsync(_session.FileName, bytes);
        _session.MarkDownloaded();

        if (_session.NeedsBrowserSave && RecentId is not null)
        {
            await StoreAsync(bytes);
        }
    }

    /// <summary>Closes the database (the browser copy stays in the recent list).</summary>
    public async Task CloseAsync()
    {
        await SaveToBrowserIfNeededAsync();
        _session.Close();
        RecentId = null;
    }

    /// <summary>Removes one entry from the recent list.</summary>
    /// <param name="id">Entry id.</param>
    public async Task RemoveRecentAsync(string id)
    {
        await _browser.DeleteRecentAsync(id);

        if (RecentId == id) RecentId = null;

        await RefreshRecentAsync();
    }

    /// <summary>Removes every stored database.</summary>
    public async Task ClearRecentAsync()
    {
        await _browser.ClearRecentAsync();
        await _browser.SetSettingAsync(LastIdKey, null);
        RecentId = null;
        await RefreshRecentAsync();
    }

    /// <summary>Turns "load last database on startup" on or off.</summary>
    /// <param name="value">New value.</param>
    public async Task SetLoadLastOnStartupAsync(bool value)
    {
        LoadLastOnStartup = value;
        await _browser.SetSettingAsync(LoadLastKey, value ? "true" : "false");
    }

    /// <summary>Sets how many databases the recent list keeps.</summary>
    /// <param name="value">1 to 50.</param>
    public async Task SetMaxRecentItemsAsync(int value)
    {
        MaxRecentItems = Math.Clamp(value, 1, 50);
        await _browser.SetSettingAsync(MaxRecentKey, MaxRecentItems.ToString(CultureInfo.InvariantCulture));
    }

    private async Task StoreAsync(byte[] bytes)
    {
        if (RecentId is null) return;

        try
        {
            var entry = new RecentDatabase(RecentId, _session.FileName, bytes.Length, 0, _session.ReadOnly);
            await _browser.PutRecentAsync(entry, bytes, MaxRecentItems);
            await _browser.SetSettingAsync(LastIdKey, RecentId);
            _session.MarkBrowserSaved();
            StorageError = null;
        }
        catch (Exception ex)
        {
            // Quota exceeded or storage disabled: the database stays usable, only the copy is missing.
            _logger.LogWarning(ex, "Could not store the database in the browser.");
            StorageError = "This browser didn't let the studio keep a copy (storage full or disabled). Download the file to keep your changes.";
        }

        await RefreshRecentAsync();
    }
}
