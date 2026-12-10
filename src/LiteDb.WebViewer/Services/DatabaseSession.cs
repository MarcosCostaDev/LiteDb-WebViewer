using System.Diagnostics;
using System.Globalization;
using LiteDB;
using LiteDB.Engine;

namespace LiteDb.WebViewer.Services;

/// <summary>
/// The open LiteDB database. The engine runs in-process over in-memory streams; the bytes come
/// from (and go back to) the user's disk or browser storage.
/// </summary>
public sealed class DatabaseSession : IDisposable
{
    /// <summary>Maximum documents read per query when the SQL has no LIMIT (same as desktop Studio).</summary>
    public const int ResultLimit = 1000;

    private LiteDatabase? _db;
    private TrackingMemoryStream? _data;
    private TrackingMemoryStream? _log;

    /// <summary>Raised after open, close and any statement that changes state.</summary>
    public event Action? StateChanged;

    /// <summary>Gets whether a database is open.</summary>
    public bool IsOpen => _db is not null;

    /// <summary>Gets the database file name.</summary>
    public string FileName { get; private set; } = "";

    /// <summary>Gets whether the database was opened read-only.</summary>
    public bool ReadOnly { get; private set; }

    /// <summary>Gets whether an explicit transaction (BEGIN) is open.</summary>
    public bool InTransaction { get; private set; }

    /// <summary>Gets whether the data changed since it was opened or last downloaded.</summary>
    public bool HasUnsavedChanges { get; private set; }

    /// <summary>Gets whether the data changed since the last copy was written to browser storage.</summary>
    public bool NeedsBrowserSave { get; private set; }

    /// <summary>Gets the current size of the data file plus its pending log, in bytes.</summary>
    public long Size => (_data?.Length ?? 0) + (_log?.Length ?? 0);

    /// <summary>Gets the collation of the open database (e.g. <c>en-US/IgnoreCase</c>).</summary>
    public string Collation { get; private set; } = "";

    /// <summary>Gets the open database, or throws when none is open.</summary>
    public LiteDatabase Database => _db ?? throw new InvalidOperationException("No database is open.");

    /// <summary>Opens a database from file bytes.</summary>
    /// <param name="fileName">File name shown to the user.</param>
    /// <param name="bytes">File content.</param>
    /// <param name="readOnly">Open without allowing writes.</param>
    /// <exception cref="DatabaseOpenException">The file cannot be opened in the browser.</exception>
    public void Open(string fileName, byte[] bytes, bool readOnly)
    {
        ArgumentNullException.ThrowIfNull(bytes);

        if (bytes.Length == 0)
        {
            throw new DatabaseOpenException($"\"{fileName}\" is empty. Choose a LiteDB data file, or create a new database instead.");
        }

        ValidateHeader(fileName, bytes);

        OpenCore(fileName, new TrackingMemoryStream(bytes), readOnly, null, 0);
    }

    private const int PageSize = 8192;
    private const string HeaderInfo = "** This is a LiteDB file **";

    /// <summary>
    /// Checks the file before handing it to the engine: LiteDB initializes anything shorter than a
    /// page as a new database, which would silently replace a wrong file with an empty one.
    /// </summary>
    private static void ValidateHeader(string fileName, byte[] bytes)
    {
        // Encrypted v5 files start with flag 1 followed by the salt; plain files start with page id 0.
        if (bytes[0] == 1)
        {
            throw DatabaseOpenException.From(fileName, new PlatformNotSupportedException("encrypted"));
        }

        if (bytes.Length >= PageSize &&
            System.Text.Encoding.UTF8.GetString(bytes, 32, HeaderInfo.Length) == HeaderInfo &&
            bytes[32 + HeaderInfo.Length] == 8)
        {
            return;
        }

        var head = System.Text.Encoding.UTF8.GetString(bytes, 0, Math.Min(bytes.Length, 128));

        if (head.Contains(HeaderInfo, StringComparison.Ordinal))
        {
            throw new DatabaseOpenException(
                $"\"{fileName}\" is from an older LiteDB version (v4). Upgrade it with the desktop LiteDB Studio (connection option \"Upgrade\") first.");
        }

        throw new DatabaseOpenException($"\"{fileName}\" is not a LiteDB data file. It doesn't start with a LiteDB v5 header.");
    }

    /// <summary>Creates a new, empty database.</summary>
    /// <param name="fileName">File name used when downloading.</param>
    /// <param name="collation">Collation such as <c>en-US/IgnoreCase</c>, or <c>null</c> for the browser culture.</param>
    /// <param name="initialSizeMb">Initial file size in MB (0 for none).</param>
    public void CreateNew(string fileName, string? collation, int initialSizeMb)
    {
        OpenCore(fileName, new TrackingMemoryStream(), false, collation, initialSizeMb);
    }

    private void OpenCore(string fileName, TrackingMemoryStream data, bool readOnly, string? collation, int initialSizeMb)
    {
        Close();

        var log = new TrackingMemoryStream();
        var settings = new EngineSettings
        {
            DataStream = data,
            LogStream = log,
            TempStream = new MemoryStream(),
            ReadOnly = readOnly,
            AutoRebuild = false,
        };

        if (!string.IsNullOrWhiteSpace(collation))
        {
            settings.Collation = new Collation(collation);
        }

        if (initialSizeMb > 0)
        {
            settings.InitialSize = initialSizeMb * 1024L * 1024L;
        }

        LiteDatabase? db = null;

        try
        {
            db = new LiteDatabase(new LiteEngine(settings));

            // Force the header to be read now, as the desktop Studio does.
            _ = db.UserVersion;
            Collation = db.Collation?.ToString() ?? "";

            if (!readOnly)
            {
                // Merge anything written while opening so the downloaded file is self-contained.
                db.Checkpoint();
            }
        }
        catch (Exception ex)
        {
            db?.Dispose();
            throw DatabaseOpenException.From(fileName, ex);
        }

        _db = db;
        _data = data;
        _log = log;
        FileName = fileName;
        ReadOnly = readOnly;
        InTransaction = false;
        HasUnsavedChanges = false;
        NeedsBrowserSave = false;
        data.ResetChanged();
        log.ResetChanged();

        StateChanged?.Invoke();
    }

    /// <summary>Closes the open database, discarding the in-memory copy.</summary>
    public void Close()
    {
        if (_db is null) return;

        try
        {
            _db.Dispose();
        }
        catch (Exception)
        {
            // Disposing a database with a pending transaction may throw; the memory is dropped anyway.
        }

        _db = null;
        _data = null;
        _log = null;
        FileName = "";
        Collation = "";
        InTransaction = false;
        HasUnsavedChanges = false;
        NeedsBrowserSave = false;

        StateChanged?.Invoke();
    }

    /// <summary>
    /// Runs one or more SQL statements, keeping the result of the last one (as the desktop Studio does).
    /// </summary>
    /// <param name="sql">SQL text.</param>
    /// <returns>The result, including any error.</returns>
    public QueryResult Execute(string sql)
    {
        var result = new QueryResult { Sql = sql };
        var sw = Stopwatch.StartNew();
        var text = sql.Trim();
        var reader = new PositionTextReader(text);
        var hasLimit = text.Contains("LIMIT ", StringComparison.OrdinalIgnoreCase);

        try
        {
            while (SkipTrivia(reader) && _db is not null)
            {
                var start = reader.Position;

                using (var data = _db.Execute(reader, result.Parameters))
                {
                    result.Read(data, hasLimit ? int.MaxValue : ResultLimit);
                }

                TrackTransaction(text, start);
            }
        }
        catch (Exception ex)
        {
            result.Documents = null;
            result.Exception = ex;
        }

        result.Elapsed = sw.Elapsed;
        AfterWrite();

        return result;
    }

    /// <summary>
    /// Updates one field of one document, only if it still holds <paramref name="current"/>
    /// (port of the desktop grid cell edit).
    /// </summary>
    /// <param name="collection">Collection name.</param>
    /// <param name="id">Document <c>_id</c>.</param>
    /// <param name="field">Field name.</param>
    /// <param name="current">Value the grid showed.</param>
    /// <param name="json">New value as JSON.</param>
    /// <returns>The value now stored.</returns>
    /// <exception cref="InvalidOperationException">The document changed since the query ran.</exception>
    public BsonValue UpdateField(string collection, BsonValue id, string field, BsonValue current, string json)
    {
        var value = JsonSerializer.Deserialize(json);

        if (current == value) return current;

        // Same guard as the desktop "UPDATE ... WHERE _id = @1 AND field = @2", through the
        // collection API so any field name works without quoting rules.
        var col = Database.GetCollection(collection);
        var doc = col.FindById(id);

        if (doc is null || doc[field] != current)
        {
            throw new InvalidOperationException("The document was not found or has changed. Run the query again.");
        }

        doc[field] = value;
        col.Update(doc);
        AfterWrite();

        return value;
    }

    /// <summary>Lists system and user collections.</summary>
    /// <returns>Collections, system first, each group sorted by name.</returns>
    public IReadOnlyList<CollectionInfo> GetCollections()
    {
        if (_db is null) return [];

        var system = _db.GetCollection("$cols")
            .Query()
            .Where("type = 'system'")
            .OrderBy("name")
            .ToDocuments()
            .Select(d => new CollectionInfo(d["name"].AsString, true));

        var user = _db.GetCollectionNames()
            .Order(StringComparer.OrdinalIgnoreCase)
            .Select(n => new CollectionInfo(n, false));

        return system.Concat(user).ToList();
    }

    /// <summary>
    /// Returns the complete data file. Runs a checkpoint first so the file holds every committed change.
    /// </summary>
    /// <returns>The database file bytes.</returns>
    /// <exception cref="InvalidOperationException">A transaction is open.</exception>
    public byte[] GetFileBytes()
    {
        if (_db is null || _data is null || _log is null) throw new InvalidOperationException("No database is open.");

        if (InTransaction)
        {
            throw new InvalidOperationException("A transaction is open. Run COMMIT or ROLLBACK before saving the file.");
        }

        if (!ReadOnly)
        {
            using (_data.SuspendTracking())
            using (_log.SuspendTracking())
            {
                _db.Checkpoint();
            }
        }

        return _data.ToArray();
    }

    /// <summary>Marks the current state as downloaded.</summary>
    public void MarkDownloaded()
    {
        HasUnsavedChanges = false;
        StateChanged?.Invoke();
    }

    /// <summary>Treats the current content as the clean baseline (used after generating the sample data).</summary>
    public void AcceptChanges()
    {
        _data?.ResetChanged();
        _log?.ResetChanged();
        HasUnsavedChanges = false;
        NeedsBrowserSave = false;
        StateChanged?.Invoke();
    }

    /// <summary>Marks the current state as stored in the browser.</summary>
    public void MarkBrowserSaved() => NeedsBrowserSave = false;

    /// <summary>Records writes made through <see cref="Database"/> outside <see cref="Execute"/>.</summary>
    public void AfterWrite()
    {
        if (_data is null || _log is null) return;

        if (_data.Changed || _log.Changed)
        {
            HasUnsavedChanges = true;
            NeedsBrowserSave = true;
            _data.ResetChanged();
            _log.ResetChanged();
        }

        StateChanged?.Invoke();
    }

    /// <inheritdoc />
    public void Dispose() => Close();

    private void TrackTransaction(string text, int start)
    {
        var verb = FirstWord(text, start);

        if (verb.Equals("BEGIN", StringComparison.OrdinalIgnoreCase))
        {
            InTransaction = true;
        }
        else if (verb.Equals("COMMIT", StringComparison.OrdinalIgnoreCase) ||
                 verb.Equals("ROLLBACK", StringComparison.OrdinalIgnoreCase))
        {
            InTransaction = false;
        }
    }

    private static string FirstWord(string text, int start)
    {
        var i = start;

        while (i < text.Length)
        {
            if (char.IsWhiteSpace(text[i]) || text[i] == ';')
            {
                i++;
            }
            else if (text[i] == '-' && i + 1 < text.Length && text[i + 1] == '-')
            {
                while (i < text.Length && text[i] != '\n') i++;
            }
            else
            {
                break;
            }
        }

        var end = i;
        while (end < text.Length && char.IsLetter(text[end])) end++;

        return text[i..end];
    }

    /// <summary>Skips whitespace, semicolons and line comments between statements.</summary>
    private static bool SkipTrivia(PositionTextReader reader)
    {
        while (true)
        {
            var c = reader.Peek();

            if (c < 0) return false;

            if (char.IsWhiteSpace((char)c) || c == ';')
            {
                reader.Read();
            }
            else if (c == '-' && reader.PeekAt(1) == '-')
            {
                while (reader.Peek() >= 0 && reader.Peek() != '\n') reader.Read();
            }
            else
            {
                return true;
            }
        }
    }

    /// <summary>A string reader that exposes its position, so each statement's text can be located.</summary>
    private sealed class PositionTextReader(string text) : TextReader
    {
        public int Position { get; private set; }

        public override int Peek() => Position < text.Length ? text[Position] : -1;

        public int PeekAt(int offset) => Position + offset < text.Length ? text[Position + offset] : -1;

        public override int Read() => Position < text.Length ? text[Position++] : -1;

        public override int Read(char[] buffer, int index, int count)
        {
            var n = Math.Min(count, text.Length - Position);
            if (n <= 0) return 0;
            text.CopyTo(Position, buffer, index, n);
            Position += n;
            return n;
        }

        public override string ReadToEnd()
        {
            var s = text[Position..];
            Position = text.Length;
            return s;
        }
    }
}

/// <summary>A collection in the database tree.</summary>
/// <param name="Name">Collection name.</param>
/// <param name="IsSystem">Whether it is a system collection (<c>$cols</c>, <c>$dump</c>, ...).</param>
public sealed record CollectionInfo(string Name, bool IsSystem);

/// <summary>The outcome of running SQL: documents, parameters, timing or error.</summary>
public sealed class QueryResult
{
    /// <summary>Gets the SQL that ran.</summary>
    public string Sql { get; init; } = "";

    /// <summary>Gets or sets the documents of the last statement, or <c>null</c> after an error.</summary>
    public List<BsonValue>? Documents { get; set; }

    /// <summary>Gets the parameters document (SQL may write into it).</summary>
    public BsonDocument Parameters { get; } = [];

    /// <summary>Gets or sets the collection the last statement read from.</summary>
    public string Collection { get; set; } = "";

    /// <summary>Gets or sets whether reading stopped at <see cref="DatabaseSession.ResultLimit"/>.</summary>
    public bool LimitExceeded { get; set; }

    /// <summary>Gets or sets the error, if any.</summary>
    public Exception? Exception { get; set; }

    /// <summary>Gets or sets the elapsed time.</summary>
    public TimeSpan Elapsed { get; set; }

    /// <summary>Reads a statement's documents, replacing previous ones.</summary>
    /// <param name="reader">Data reader.</param>
    /// <param name="limit">Maximum documents to read.</param>
    public void Read(IBsonDataReader reader, int limit)
    {
        Documents = [];
        LimitExceeded = false;
        Collection = reader.Collection;

        var index = 0;

        while (reader.Read())
        {
            if (index++ >= limit)
            {
                LimitExceeded = true;
                break;
            }

            Documents.Add(reader.Current);
        }
    }
}

/// <summary>A database file that cannot be opened in the browser, with a message for the user.</summary>
/// <param name="message">What went wrong and what to do.</param>
/// <param name="inner">Original exception.</param>
public sealed class DatabaseOpenException(string message, Exception? inner = null) : Exception(message, inner)
{
    /// <summary>Translates engine errors into a message the user can act on.</summary>
    /// <param name="fileName">File being opened.</param>
    /// <param name="ex">Engine error.</param>
    /// <returns>The translated exception.</returns>
    public static DatabaseOpenException From(string fileName, Exception ex)
    {
        var message = ex.Message;

        if (ex is PlatformNotSupportedException ||
            message.Contains("encrypted", StringComparison.OrdinalIgnoreCase) ||
            message.Contains("password", StringComparison.OrdinalIgnoreCase))
        {
            return new DatabaseOpenException(
                $"\"{fileName}\" is encrypted. Browsers can't decrypt LiteDB files (.NET has no AES support in WebAssembly). " +
                "Remove the password in the desktop LiteDB Studio first: REBUILD { password: null }.", ex);
        }

        if (ex is LiteException { ErrorCode: LiteException.INVALID_DATABASE } ||
            message.Contains("version", StringComparison.OrdinalIgnoreCase))
        {
            return new DatabaseOpenException(
                $"\"{fileName}\" is not a LiteDB v5 data file. LiteDB v4 files must be upgraded with the desktop LiteDB Studio. ({message})", ex);
        }

        if (ex is CultureNotFoundException)
        {
            return new DatabaseOpenException($"\"{fileName}\" uses a collation this browser doesn't know. ({message})", ex);
        }

        return new DatabaseOpenException($"\"{fileName}\" could not be opened: {message}", ex);
    }
}
