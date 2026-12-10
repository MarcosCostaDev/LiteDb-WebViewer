using System.Text;
using BlazorMonaco;
using BlazorMonaco.Editor;
using LiteDB;
using LiteDb.WebViewer.Components;
using LiteDb.WebViewer.Models;
using LiteDb.WebViewer.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.FluentUI.AspNetCore.Components;
using Microsoft.JSInterop;

namespace LiteDb.WebViewer.Pages;

/// <summary>
/// The studio screen: database tree, query tabs, editor and results. Port of the desktop
/// LiteDB Studio <c>MainForm</c>.
/// </summary>
public partial class Studio : IAsyncDisposable
{
    private const string ImportFolder = "/tmp/import";

    private readonly List<QueryTab> _tabs = [];
    private IReadOnlyList<CollectionInfo> _collections = [];
    private StandaloneCodeEditor? _sqlEditor;
    private bool _editorReady;
    private string? _activeTabId;
    private int _tabCounter;
    private int _cursorLine = 1;
    private int _cursorColumn = 1;
    private bool _startReadOnly;
    private string? _pendingSampleSql;
    private DotNetObjectReference<Studio>? _self;

    [Inject] private DatabaseSession Session { get; set; } = default!;

    [Inject] private StudioWorkspace Workspace { get; set; } = default!;

    [Inject] private BrowserInterop Browser { get; set; } = default!;

    [Inject] private ThemeState Theme { get; set; } = default!;

    [Inject] private IDialogService Dialogs { get; set; } = default!;

    [Inject] private IToastService Toasts { get; set; } = default!;

    [Inject] private IJSRuntime JS { get; set; } = default!;

    [Inject] private ILogger<Studio> Logger { get; set; } = default!;

    private static string LiteDbVersion { get; } =
        typeof(LiteDatabase).Assembly.GetName().Version is { } v ? $"{v.Major}.{v.Minor}.{v.Build}" : "5";

    private QueryTab? ActiveTab => _tabs.FirstOrDefault(t => t.Id == _activeTabId);

    private string FileState =>
        Workspace.StorageError is not null && Session.HasUnsavedChanges ? "error" :
        Session.InTransaction ? "tx" :
        Session.HasUnsavedChanges ? "changed" :
        Session.ReadOnly ? "readonly" : "clean";

    private string FileStateText => FileState switch
    {
        "error" => "Not kept in browser",
        "tx" => "Transaction open",
        "changed" => "Modified",
        "readonly" => "Read-only",
        _ => "No changes",
    };

    private string FileStateTooltip => FileState switch
    {
        "error" => Workspace.StorageError ?? "",
        "tx" => "COMMIT or ROLLBACK before downloading the file.",
        "changed" when Workspace.RecentId is null => "Changed since it was opened. Download the file to keep the changes.",
        "changed" => "Changed since it was opened or downloaded. A copy with the changes is kept in this browser; download the file to save it to disk.",
        "readonly" => "Opened read-only: statements that write will fail.",
        _ => "Matches the file you opened or last downloaded.",
    };

    /// <inheritdoc />
    protected override void OnInitialized()
    {
        Session.StateChanged += OnSessionChanged;
        Theme.Changed += OnThemeChanged;
    }

    /// <inheritdoc />
    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (!firstRender) return;

        _self = DotNetObjectReference.Create(this);

        await Browser.ApplyMonacoThemeAsync(Theme.IsDark);
        await Browser.RegisterSqlLanguageAsync(SqlLanguage.Groups);
        await Browser.SetCompletionItemsAsync(SqlLanguage.BuildCompletion([]));
        await Browser.RegisterShortcutsAsync(_self);
        await Workspace.InitializeAsync();

        try
        {
            if (await Workspace.TryOpenLastAsync())
            {
                await AfterOpenAsync();
            }
        }
        catch (Exception ex)
        {
            await ShowErrorAsync(ex.Message);
        }

        StateHasChanged();
    }

    /// <summary>Keyboard shortcut from studio.js.</summary>
    /// <param name="action"><c>run</c> or <c>save-sql</c>.</param>
    [JSInvokable]
    public async Task OnShortcutAsync(string action)
    {
        if (!Session.IsOpen) return;

        switch (action)
        {
            case "run":
                await RunAsync();
                break;
            case "save-sql":
                await SaveSqlAsync();
                break;
        }

        StateHasChanged();
    }

    // ------------------------------------------------------------------ open / close

    private async Task OnStartFilePickedAsync(PickedFile file) => await OpenPickedAsync(file, _startReadOnly);

    private async Task OpenFileDialogAsync()
    {
        if (!await ConfirmLeaveTransactionAsync()) return;

        var dialog = await Dialogs.ShowDialogAsync<OpenDatabaseDialog, OpenDatabaseRequest>(
            new OpenDatabaseRequest { ReadOnly = _startReadOnly },
            new DialogParameters
            {
                Title = "Open database",
                PrimaryAction = null,
                SecondaryAction = "Cancel",
                Width = "520px",
            });

        var result = await dialog.Result;

        if (!result.Cancelled && result.Data is OpenDatabaseRequest { File: { } file } request)
        {
            await OpenPickedAsync(file, request.ReadOnly);
        }
    }

    private async Task OpenPickedAsync(PickedFile file, bool readOnly)
    {
        await RunOpenAsync(() => Workspace.OpenFileAsync(file.Name, file.Bytes, readOnly));
    }

    private async Task OpenRecentAsync(RecentDatabase entry)
    {
        if (!await ConfirmLeaveTransactionAsync()) return;
        await RunOpenAsync(() => Workspace.OpenRecentAsync(entry));
    }

    private async Task OpenSampleAsync()
    {
        if (!await ConfirmLeaveTransactionAsync()) return;
        _pendingSampleSql = SampleDatabase.StarterSql;
        await RunOpenAsync(Workspace.OpenSampleAsync);
    }

    private async Task NewDatabaseDialogAsync()
    {
        if (!await ConfirmLeaveTransactionAsync()) return;

        var dialog = await Dialogs.ShowDialogAsync<NewDatabaseDialog, NewDatabaseRequest>(
            new NewDatabaseRequest(),
            new DialogParameters
            {
                Title = "New database",
                PrimaryAction = "Create",
                SecondaryAction = "Cancel",
                Width = "560px",
            });

        var result = await dialog.Result;

        if (result.Cancelled || result.Data is not NewDatabaseRequest request) return;

        var name = string.IsNullOrWhiteSpace(request.FileName) ? "database.db" : request.FileName.Trim();
        await RunOpenAsync(() => Workspace.CreateNewAsync(name, request.Collation, request.InitialSizeMb));
    }

    private async Task RunOpenAsync(Func<Task> open)
    {
        try
        {
            await DisposeTabsAsync();
            await open();
            await AfterOpenAsync();
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "Open failed.");
            _pendingSampleSql = null;
            await ShowErrorAsync(ex is DatabaseOpenException ? ex.Message : $"The database could not be opened: {ex.Message}");
        }
    }

    private async Task AfterOpenAsync()
    {
        RefreshTree();
        await UpdateCompletionAsync();

        var sql = _pendingSampleSql ?? string.Empty;
        _pendingSampleSql = null;

        _tabCounter = 0;
        _tabs.Clear();
        var tab = new QueryTab(++_tabCounter, null) { InitialContent = sql };
        _tabs.Add(tab);
        _activeTabId = null;

        if (_editorReady)
        {
            // Switching databases: the editor stays mounted, so give it the new tab's model.
            await ActivateTabAsync(tab.Id);
        }
        else
        {
            // The editor is created by the next render; OnSqlEditorInitAsync attaches the model.
            _activeTabId = tab.Id;
        }

        StateHasChanged();
    }

    private async Task CloseDatabaseAsync()
    {
        if (!await ConfirmLeaveTransactionAsync()) return;

        await DisposeTabsAsync();
        await Workspace.CloseAsync();
        _collections = [];
        await UpdateCompletionAsync();
    }

    private async Task<bool> ConfirmLeaveTransactionAsync()
    {
        if (!Session.IsOpen) return true;

        if (Session.InTransaction)
        {
            var dialog = await Dialogs.ShowConfirmationAsync(
                "A transaction is open. Leaving this database discards its uncommitted changes.",
                "Discard and continue", "Stay", "Uncommitted transaction");
            var result = await dialog.Result;
            return !result.Cancelled;
        }

        if (Workspace.RecentId is null && Session.HasUnsavedChanges)
        {
            var dialog = await Dialogs.ShowConfirmationAsync(
                $"\"{Session.FileName}\" has changes that aren't downloaded or kept in this browser. Leaving it discards them.",
                "Discard and continue", "Stay", "Unsaved changes");
            var result = await dialog.Result;
            return !result.Cancelled;
        }

        return true;
    }

    private async Task DownloadAsync()
    {
        try
        {
            await Workspace.DownloadAsync();
            Toasts.ShowSuccess($"Downloaded {Session.FileName}.");
        }
        catch (InvalidOperationException ex)
        {
            Toasts.ShowWarning(ex.Message);
        }
        catch (Exception ex)
        {
            await ShowErrorAsync($"The file could not be created: {ex.Message}");
        }
    }

    private async Task RemoveRecentAsync(RecentDatabase entry)
    {
        await Workspace.RemoveRecentAsync(entry.Id);
    }

    private async Task ClearRecentAsync()
    {
        var dialog = await Dialogs.ShowConfirmationAsync(
            $"Remove all {Workspace.Recent.Count} database copies from this browser? Files on your disk are not affected.",
            "Clear list", "Cancel", "Clear recent databases");
        var result = await dialog.Result;

        if (!result.Cancelled) await Workspace.ClearRecentAsync();
    }

    // ------------------------------------------------------------------ tree

    private void RefreshTree()
    {
        try
        {
            _collections = Session.GetCollections();
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "Could not list collections.");
        }
    }

    private async Task UpdateCompletionAsync() =>
        await Browser.SetCompletionItemsAsync(SqlLanguage.BuildCompletion(_collections));

    private async Task OnTreeCommandAsync(TreeCommandArgs args)
    {
        switch (args.Command)
        {
            case TreeCommand.ExportJson when args.Collection is not null:
                await ExportCollectionAsync(args.Collection);
                break;
            case TreeCommand.ImportJson:
                await Browser.ClickAsync("json-file");
                break;
        }
    }

    private async Task ExportCollectionAsync(string collection)
    {
        try
        {
            var json = BuildCollectionJson(collection);
            await Browser.DownloadAsync($"{collection}.json", Encoding.UTF8.GetBytes(json), "application/json");
        }
        catch (Exception ex)
        {
            await ShowErrorAsync($"{collection} could not be exported: {ex.Message}");
        }
    }

    /// <summary>Serializes every document of a collection as an indented JSON array (in-memory writer).</summary>
    private string BuildCollectionJson(string collection)
    {
        var sb = new StringBuilder();

        using (var writer = new StringWriter(sb))
        {
            var json = new JsonWriter(writer) { Pretty = true, Indent = 2 };
            writer.Write('[');
            var first = true;

            foreach (var doc in Session.Database.GetCollection(collection).FindAll())
            {
                writer.WriteLine(first ? "" : ",");
                first = false;
                json.Serialize(doc);
            }

            writer.WriteLine();
            writer.Write(']');
        }

        return sb.ToString();
    }

    /// <summary>
    /// The desktop "Import from JSON" snippet reads <c>$file('C:/temp/file.json')</c>. Here the uploaded file
    /// is written to the WebAssembly in-memory file system and the snippet points at it.
    /// </summary>
    private async Task OnJsonFileChosenAsync(InputFileChangeEventArgs e)
    {
        try
        {
            var safeName = string.Concat(Path.GetFileName(e.File.Name).Select(c => char.IsLetterOrDigit(c) || c is '.' or '-' or '_' ? c : '_'));
            var path = $"{ImportFolder}/{safeName}";

            Directory.CreateDirectory(ImportFolder);

            await using (var input = e.File.OpenReadStream(512L * 1024 * 1024))
            await using (var output = File.Create(path))
            {
                await input.CopyToAsync(output);
            }

            var collection = new string(Path.GetFileNameWithoutExtension(safeName).Where(c => char.IsLetterOrDigit(c) || c == '_').ToArray());
            if (collection.Length == 0 || char.IsDigit(collection[0])) collection = "imported_" + collection;

            await AddSqlSnippetAsync($"SELECT $\n  INTO {collection}\n  FROM $file('{path}');");
        }
        catch (Exception ex)
        {
            await ShowErrorAsync($"\"{e.File.Name}\" could not be read: {ex.Message}");
        }
    }

    // ------------------------------------------------------------------ tabs and editor

    private StandaloneEditorConstructionOptions SqlEditorOptions(StandaloneCodeEditor editor) => new()
    {
        Language = "litedb-sql",
        Theme = "litedb",
        AutomaticLayout = true,
        Minimap = new EditorMinimapOptions { Enabled = false },
        ScrollBeyondLastLine = false,
        FontSize = 13,
        FontFamily = "'Cascadia Code', 'Cascadia Mono', Consolas, monospace",
        LineNumbersMinChars = 3,
        TabSize = 2,
        RenderLineHighlight = "line",
        WordBasedSuggestions = false,
        SuggestOnTriggerCharacters = true,
        FixedOverflowWidgets = true,
        Padding = new EditorPaddingOptions { Top = 8 },
    };

    private async Task OnSqlEditorInitAsync()
    {
        _editorReady = true;

        foreach (var tab in _tabs)
        {
            await EnsureModelAsync(tab);
        }

        if (ActiveTab is { Model: { } model } && _sqlEditor is not null)
        {
            await _sqlEditor.SetModel(model);
            await _sqlEditor.Focus();
        }
    }

    private async Task EnsureModelAsync(QueryTab tab)
    {
        if (tab.Model is not null) return;
        tab.Model = await Global.CreateModel(JS, tab.InitialContent, "litedb-sql", $"inmemory://query/{tab.Id}.sql");
    }

    private async Task AddTabAsync(string content, string? fileName)
    {
        var tab = new QueryTab(++_tabCounter, fileName) { InitialContent = content };
        _tabs.Add(tab);
        await ActivateTabAsync(tab.Id);
    }

    private async Task OnTabChangedAsync(string? id)
    {
        if (id is null || id == _activeTabId) return;
        await ActivateTabAsync(id);
    }

    private async Task ActivateTabAsync(string id)
    {
        if (_editorReady && _sqlEditor is not null && ActiveTab is { } previous)
        {
            previous.Position = await _sqlEditor.GetPosition();
        }

        _activeTabId = id;

        if (!_editorReady || _sqlEditor is null || ActiveTab is not { } tab) return;

        await EnsureModelAsync(tab);
        await _sqlEditor.SetModel(tab.Model!);

        if (tab.Position is { } position)
        {
            await _sqlEditor.SetPosition(position, "tab");
            _cursorLine = position.LineNumber;
            _cursorColumn = position.Column;
        }
        else
        {
            _cursorLine = _cursorColumn = 1;
        }

        await _sqlEditor.Focus();
    }

    private async Task OnTabCloseAsync(FluentTab closed)
    {
        var tab = _tabs.FirstOrDefault(t => t.Id == closed.Id);
        if (tab is null) return;

        var index = _tabs.IndexOf(tab);
        _tabs.Remove(tab);

        if (tab.Model is not null) await tab.Model.DisposeModel();

        if (_tabs.Count == 0)
        {
            _activeTabId = null;
            await AddTabAsync(string.Empty, null);
        }
        else if (tab.Id == _activeTabId)
        {
            _activeTabId = null;
            await ActivateTabAsync(_tabs[Math.Min(index, _tabs.Count - 1)].Id);
        }
    }

    private async Task DisposeTabsAsync()
    {
        foreach (var tab in _tabs)
        {
            if (tab.Model is null) continue;

            try
            {
                await tab.Model.DisposeModel();
            }
            catch (JSException)
            {
                // The model may already be gone with the editor.
            }
        }

        _tabs.Clear();
        _activeTabId = null;
    }

    private void OnCursorChanged(CursorPositionChangedEvent e)
    {
        _cursorLine = e.Position.LineNumber;
        _cursorColumn = e.Position.Column;
    }

    private void OnResultViewChanged(string? id)
    {
        if (ActiveTab is { } tab && Enum.TryParse<ResultView>(id, out var view)) tab.View = view;
    }

    /// <summary>Desktop "AddSqlSnippet": fill an empty editor, otherwise open a new tab.</summary>
    private async Task AddSqlSnippetAsync(string sql)
    {
        if (ActiveTab is { Model: { } model } && string.IsNullOrWhiteSpace(await model.GetValue(EndOfLinePreference.LF, null)))
        {
            await model.SetValue(sql);
            if (_sqlEditor is not null) await _sqlEditor.Focus();
            return;
        }

        await AddTabAsync(sql, null);
    }

    // ------------------------------------------------------------------ run

    private async Task<string> GetEditorSqlAsync()
    {
        if (_sqlEditor is null || ActiveTab?.Model is not { } model) return string.Empty;

        var selection = await _sqlEditor.GetSelection();

        if (selection is not null &&
            (selection.StartLineNumber != selection.EndLineNumber || selection.StartColumn != selection.EndColumn))
        {
            return await model.GetValueInRange(selection, EndOfLinePreference.LF);
        }

        return await model.GetValue(EndOfLinePreference.LF, null);
    }

    private async Task RunAsync(string? sql = null)
    {
        if (!Session.IsOpen || ActiveTab is not { Executing: false } tab) return;

        sql ??= await GetEditorSqlAsync();

        if (string.IsNullOrWhiteSpace(sql)) return;

        tab.Executing = true;
        StateHasChanged();
        await Browser.NextPaintAsync();

        QueryResult result;

        try
        {
            result = Session.Execute(sql);
        }
        finally
        {
            tab.Executing = false;
        }

        tab.SetResult(result);

        if (result.Exception is not null) tab.View = ResultView.Text;

        RefreshTree();
        await UpdateCompletionAsync();
        await Workspace.SaveToBrowserIfNeededAsync();
    }

    private BsonValue UpdateCell(ResultRow row, string column, string json)
    {
        var tab = ActiveTab ?? throw new InvalidOperationException("No query tab is active.");
        var collection = tab.Result?.Collection ?? throw new InvalidOperationException("Run the query again.");
        var id = row.Get("_id") ?? throw new InvalidOperationException("The row has no _id.");

        var value = Session.UpdateField(collection, id, column, row.Get(column) ?? BsonValue.Null, json);

        _ = InvokeAsync(async () =>
        {
            await Workspace.SaveToBrowserIfNeededAsync();
            StateHasChanged();
        });

        return value;
    }

    // ------------------------------------------------------------------ .sql files

    private async Task LoadSqlAsync() => await Browser.ClickAsync("sql-file");

    private async Task OnSqlFileChosenAsync(InputFileChangeEventArgs e)
    {
        try
        {
            using var reader = new StreamReader(e.File.OpenReadStream(16 * 1024 * 1024));
            var content = await reader.ReadToEndAsync();
            await AddTabAsync(content, e.File.Name);
        }
        catch (Exception ex)
        {
            await ShowErrorAsync($"\"{e.File.Name}\" could not be read: {ex.Message}");
        }
    }

    private async Task SaveSqlAsync()
    {
        if (ActiveTab is not { Model: { } model } tab) return;

        tab.FileName ??= $"Query{tab.Number}.sql";
        var content = await model.GetValue(EndOfLinePreference.LF, null);
        await Browser.DownloadAsync(tab.FileName, Encoding.UTF8.GetBytes(content), "application/sql");
    }

    // ------------------------------------------------------------------ debugger, theme, misc

    private async Task OpenDebuggerAsync()
    {
        await Dialogs.ShowDialogAsync<PageDebuggerDialog, PageDebuggerRequest>(
            new PageDebuggerRequest { StartPage = 0 },
            new DialogParameters
            {
                Title = "Pages",
                PrimaryAction = null,
                SecondaryAction = "Close",
                Width = "min(1480px, 96vw)",
                Height = "88vh",
                TrapFocus = true,
            });
    }

    private void ToggleTheme() => Theme.SetMode(Theme.IsDark ? DesignThemeModes.Light : DesignThemeModes.Dark);

    private static string DocumentCount(QueryResult r)
    {
        var count = r.Documents?.Count ?? 0;
        return count switch
        {
            0 => "no documents",
            1 => "1 document",
            _ => $"{count:N0}{(r.LimitExceeded ? "+" : "")} documents",
        };
    }

    private async Task ShowErrorAsync(string message)
    {
        await Dialogs.ShowErrorAsync(message, "Can't do that");
    }

    private void OnSessionChanged() => _ = InvokeAsync(StateHasChanged);

    private void OnThemeChanged()
    {
        _ = InvokeAsync(async () =>
        {
            await Browser.ApplyMonacoThemeAsync(Theme.IsDark);
            StateHasChanged();
        });
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        Session.StateChanged -= OnSessionChanged;
        Theme.Changed -= OnThemeChanged;
        _self?.Dispose();
        await Task.CompletedTask;
    }
}
