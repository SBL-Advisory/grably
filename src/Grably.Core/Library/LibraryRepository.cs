using System.Globalization;
using System.Text;
using Microsoft.Data.Sqlite;

namespace Grably.Core.Library;

/// <summary>
/// The capture library in SQLite (%LocalAppData%\Grably\library.db). Full-text search over title, app, window
/// title, recognised text and what was said in recordings uses FTS5, kept in sync with the items table by triggers. The schema version lives in
/// PRAGMA user_version; <see cref="Migrations"/> upgrades older databases in place.
/// </summary>
public sealed class LibraryRepository
{
    private const string Columns =
        "id, kind, file_path, project_path, thumb_path, title, source_app, source_title, created_utc, width, height, duration_ms, bytes, ocr_text, source_app_name, share_url, transcript";

    /// <summary>Index = the version the step upgrades to (step 0 creates version 1).</summary>
    private static readonly string[] Migrations =
    [
        """
        CREATE TABLE items (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            kind TEXT NOT NULL,
            file_path TEXT,
            project_path TEXT,
            thumb_path TEXT,
            title TEXT NOT NULL DEFAULT '',
            source_app TEXT,
            source_title TEXT,
            created_utc TEXT NOT NULL,
            width INTEGER NOT NULL DEFAULT 0,
            height INTEGER NOT NULL DEFAULT 0,
            duration_ms INTEGER,
            bytes INTEGER NOT NULL DEFAULT 0,
            ocr_text TEXT,
            CHECK (file_path IS NOT NULL OR project_path IS NOT NULL));
        CREATE INDEX ix_items_created ON items(created_utc DESC);
        CREATE UNIQUE INDEX ix_items_file ON items(file_path COLLATE NOCASE) WHERE file_path IS NOT NULL;
        CREATE INDEX ix_items_project ON items(project_path COLLATE NOCASE) WHERE project_path IS NOT NULL;
        CREATE VIRTUAL TABLE items_fts USING fts5(
            title, source_app, source_title, ocr_text,
            content='items', content_rowid='id', tokenize='unicode61 remove_diacritics 2');
        CREATE TRIGGER items_ai AFTER INSERT ON items BEGIN
            INSERT INTO items_fts(rowid, title, source_app, source_title, ocr_text)
            VALUES (new.id, new.title, new.source_app, new.source_title, new.ocr_text);
        END;
        CREATE TRIGGER items_ad AFTER DELETE ON items BEGIN
            INSERT INTO items_fts(items_fts, rowid, title, source_app, source_title, ocr_text)
            VALUES ('delete', old.id, old.title, old.source_app, old.source_title, old.ocr_text);
        END;
        CREATE TRIGGER items_au AFTER UPDATE ON items BEGIN
            INSERT INTO items_fts(items_fts, rowid, title, source_app, source_title, ocr_text)
            VALUES ('delete', old.id, old.title, old.source_app, old.source_title, old.ocr_text);
            INSERT INTO items_fts(rowid, title, source_app, source_title, ocr_text)
            VALUES (new.id, new.title, new.source_app, new.source_title, new.ocr_text);
        END;
        """,
        """
        CREATE INDEX ix_items_kind ON items(kind);
        CREATE INDEX ix_items_app ON items(source_app COLLATE NOCASE);
        """,

        // The app's name as people know it, also searchable: an FTS5 table cannot gain a column, so it is made again.
        """
        ALTER TABLE items ADD COLUMN source_app_name TEXT;
        DROP TRIGGER items_ai;
        DROP TRIGGER items_ad;
        DROP TRIGGER items_au;
        DROP TABLE items_fts;
        CREATE VIRTUAL TABLE items_fts USING fts5(
            title, source_app, source_app_name, source_title, ocr_text,
            content='items', content_rowid='id', tokenize='unicode61 remove_diacritics 2');
        CREATE TRIGGER items_ai AFTER INSERT ON items BEGIN
            INSERT INTO items_fts(rowid, title, source_app, source_app_name, source_title, ocr_text)
            VALUES (new.id, new.title, new.source_app, new.source_app_name, new.source_title, new.ocr_text);
        END;
        CREATE TRIGGER items_ad AFTER DELETE ON items BEGIN
            INSERT INTO items_fts(items_fts, rowid, title, source_app, source_app_name, source_title, ocr_text)
            VALUES ('delete', old.id, old.title, old.source_app, old.source_app_name, old.source_title, old.ocr_text);
        END;
        CREATE TRIGGER items_au AFTER UPDATE ON items BEGIN
            INSERT INTO items_fts(items_fts, rowid, title, source_app, source_app_name, source_title, ocr_text)
            VALUES ('delete', old.id, old.title, old.source_app, old.source_app_name, old.source_title, old.ocr_text);
            INSERT INTO items_fts(rowid, title, source_app, source_app_name, source_title, ocr_text)
            VALUES (new.id, new.title, new.source_app, new.source_app_name, new.source_title, new.ocr_text);
        END;
        INSERT INTO items_fts(items_fts) VALUES ('rebuild');
        """,
        """
        ALTER TABLE items ADD COLUMN share_url TEXT;
        """,

        // What was said in a recording (its captions), searchable like recognised text.
        """
        ALTER TABLE items ADD COLUMN transcript TEXT;
        DROP TRIGGER items_ai;
        DROP TRIGGER items_ad;
        DROP TRIGGER items_au;
        DROP TABLE items_fts;
        CREATE VIRTUAL TABLE items_fts USING fts5(
            title, source_app, source_app_name, source_title, ocr_text, transcript,
            content='items', content_rowid='id', tokenize='unicode61 remove_diacritics 2');
        CREATE TRIGGER items_ai AFTER INSERT ON items BEGIN
            INSERT INTO items_fts(rowid, title, source_app, source_app_name, source_title, ocr_text, transcript)
            VALUES (new.id, new.title, new.source_app, new.source_app_name, new.source_title, new.ocr_text, new.transcript);
        END;
        CREATE TRIGGER items_ad AFTER DELETE ON items BEGIN
            INSERT INTO items_fts(items_fts, rowid, title, source_app, source_app_name, source_title, ocr_text, transcript)
            VALUES ('delete', old.id, old.title, old.source_app, old.source_app_name, old.source_title, old.ocr_text, old.transcript);
        END;
        CREATE TRIGGER items_au AFTER UPDATE ON items BEGIN
            INSERT INTO items_fts(items_fts, rowid, title, source_app, source_app_name, source_title, ocr_text, transcript)
            VALUES ('delete', old.id, old.title, old.source_app, old.source_app_name, old.source_title, old.ocr_text, old.transcript);
            INSERT INTO items_fts(rowid, title, source_app, source_app_name, source_title, ocr_text, transcript)
            VALUES (new.id, new.title, new.source_app, new.source_app_name, new.source_title, new.ocr_text, new.transcript);
        END;
        INSERT INTO items_fts(items_fts) VALUES ('rebuild');
        """,
    ];

    /// <summary>An item's app, with an empty name (a process Windows would not name) counted as none.</summary>
    private const string AppExpression = "NULLIF(source_app, '')";

    /// <summary>
    /// The name of the app <paramref name="app"/> (a process name expression): the name on its newest item that has
    /// one, so every item of an app goes by the same name, including older ones saved without it. Null when none has.
    /// </summary>
    /// <summary>
    /// The same names for every app at once (<c>app_names(app, name)</c>), for sorting by app. With a single max(),
    /// SQLite takes the name from the newest named item of each app.
    /// </summary>
    private const string AppNamesTable = """
        WITH app_names AS (
            SELECT source_app AS app, source_app_name AS name, MAX(created_utc) FROM items
            WHERE NULLIF(source_app_name, '') IS NOT NULL GROUP BY source_app COLLATE NOCASE)
        """;

    private static string AppNameOf(string app) => $"""
        (SELECT named.source_app_name FROM items named
         WHERE named.source_app = {app} COLLATE NOCASE AND NULLIF(named.source_app_name, '') IS NOT NULL
         ORDER BY named.created_utc DESC LIMIT 1)
        """;

    private readonly string _connectionString;

    public LibraryRepository(string databasePath)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(databasePath))!);
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Private,
            Pooling = true,
        }.ToString();
        Initialize();
    }

    public static int CurrentSchemaVersion => Migrations.Length;

    public int SchemaVersion
    {
        get
        {
            using var connection = Open();
            return ReadVersion(connection);
        }
    }

    public long Add(LibraryItem item)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO items (kind, file_path, project_path, thumb_path, title, source_app, source_app_name, source_title,
                               created_utc, width, height, duration_ms, bytes, ocr_text)
            VALUES ($kind, $file, $project, $thumb, $title, $app, $appName, $window, $created, $width, $height, $duration, $bytes, $ocr);
            SELECT last_insert_rowid();
            """;
        Bind(command, item);
        return (long)command.ExecuteScalar()!;
    }

    /// <summary>Adds many items in one transaction, skipping any whose file is already in the library.</summary>
    /// <returns>How many were added.</returns>
    public int AddRange(IEnumerable<LibraryItem> items)
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        var added = 0;
        foreach (var item in items)
        {
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                INSERT OR IGNORE INTO items (kind, file_path, project_path, thumb_path, title, source_app, source_app_name, source_title,
                                             created_utc, width, height, duration_ms, bytes, ocr_text)
                VALUES ($kind, $file, $project, $thumb, $title, $app, $appName, $window, $created, $width, $height, $duration, $bytes, $ocr);
                """;
            Bind(command, item);
            added += command.ExecuteNonQuery();
        }

        transaction.Commit();
        return added;
    }

    /// <summary>SQLite's quick integrity check. A damaged file can open fine and only fail when its pages are read.</summary>
    public bool IsIntact()
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA quick_check;";
        return command.ExecuteScalar() is string result && result == "ok";
    }

    /// <summary>Screenshots whose text has not been read yet, newest first (the ones people search for first).</summary>
    public IReadOnlyList<LibraryItem> WithoutText(int limit, IReadOnlyCollection<long> skip)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        var exclude = skip.Count == 0 ? "" : $"AND id NOT IN ({string.Join(',', skip)})";
        command.CommandText = $"""
            SELECT {Columns} FROM items
            WHERE ocr_text IS NULL AND kind = 'Screenshot' AND file_path IS NOT NULL {exclude}
            ORDER BY created_utc DESC, id DESC LIMIT $limit;
            """;
        command.Parameters.AddWithValue("$limit", limit);
        return Read(command);
    }

    /// <summary>
    /// Stores the text found in an item's image (empty when there is none), which makes it searchable. Only when the
    /// item is unchanged since <paramref name="item"/> was read: a save meanwhile (new image, new thumbnail) asks for a
    /// fresh read, and stale text must not answer it.
    /// </summary>
    /// <returns>Whether the text was stored.</returns>
    public bool SetText(LibraryItem item, string text)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            UPDATE items SET ocr_text = $text
            WHERE id = $id AND ocr_text IS NULL AND file_path IS $file AND thumb_path IS $thumb AND bytes = $bytes;
            """;
        command.Parameters.AddWithValue("$text", text);
        command.Parameters.AddWithValue("$id", item.Id);
        command.Parameters.AddWithValue("$file", item.FilePath is null ? DBNull.Value : Path.GetFullPath(item.FilePath));
        command.Parameters.AddWithValue("$thumb", (object?)item.ThumbnailPath ?? DBNull.Value);
        command.Parameters.AddWithValue("$bytes", item.Bytes);
        return command.ExecuteNonQuery() == 1;
    }

    /// <summary>Replaces every field of the item with this id.</summary>
    public void Update(LibraryItem item)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            UPDATE items SET kind = $kind, file_path = $file, project_path = $project, thumb_path = $thumb,
                title = $title, source_app = $app, source_app_name = $appName, source_title = $window, created_utc = $created, width = $width,
                height = $height, duration_ms = $duration, bytes = $bytes, ocr_text = $ocr, share_url = $share,
                transcript = $transcript
            WHERE id = $id;
            """;
        Bind(command, item);
        command.Parameters.AddWithValue("$id", item.Id);
        if (command.ExecuteNonQuery() == 0)
        {
            throw new KeyNotFoundException($"There is no library item {item.Id}.");
        }
    }

    /// <summary>Keeps the link an upload gave (null forgets it).</summary>
    public void SetShareUrl(long id, string? url)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "UPDATE items SET share_url = $url WHERE id = $id;";
        command.Parameters.AddWithValue("$url", (object?)url ?? DBNull.Value);
        command.Parameters.AddWithValue("$id", id);
        command.ExecuteNonQuery();
    }

    /// <summary>Keeps what was said in a recording, for search (null forgets it). Never logged.</summary>
    public void SetTranscript(long id, string? text)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "UPDATE items SET transcript = $text WHERE id = $id;";
        command.Parameters.AddWithValue("$text", (object?)text ?? DBNull.Value);
        command.Parameters.AddWithValue("$id", id);
        command.ExecuteNonQuery();
    }

    public void Delete(long id)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM items WHERE id = $id;";
        command.Parameters.AddWithValue("$id", id);
        command.ExecuteNonQuery();
    }

    public LibraryItem? Get(long id) => QuerySingle("id = $value", id);

    /// <summary>The item for an image or video file (paths compare case-insensitively, as on Windows).</summary>
    public LibraryItem? FindByFile(string path) => QuerySingle("file_path = $value COLLATE NOCASE", Path.GetFullPath(path));

    public LibraryItem? FindByProject(string path) => QuerySingle("project_path = $value COLLATE NOCASE", Path.GetFullPath(path));

    public IReadOnlyList<LibraryItem> Query(LibraryQuery query)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        var where = new List<string>();
        AddKind(command, where, query.Kind);
        AddApp(command, where, query.SourceApp, query.NoSourceApp);
        var match = BuildMatch(query.Text);
        if (match is not null)
        {
            where.Add("id IN (SELECT rowid FROM items_fts WHERE items_fts MATCH $match)");
            command.Parameters.AddWithValue("$match", match);
        }

        // Sorting by app needs each app's name: worked out once per app here, not once per item (seconds on a big library).
        var byApp = query.Sort == LibrarySort.App;
        command.CommandText = $"""
            {(byApp ? AppNamesTable : "")}
            SELECT {Columns} FROM items
            {(byApp ? "LEFT JOIN app_names ON app_names.app = items.source_app COLLATE NOCASE" : "")}
            {Where(where)}
            ORDER BY {OrderBy(query.Sort, query.Descending)}
            LIMIT $limit OFFSET $offset;
            """;
        command.Parameters.AddWithValue("$limit", Math.Clamp(query.Limit, 1, 100_000));
        command.Parameters.AddWithValue("$offset", Math.Max(0, query.Offset));
        return Read(command);
    }

    public int Count(LibraryItemKind? kind = null)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = kind is null ? "SELECT COUNT(*) FROM items;" : "SELECT COUNT(*) FROM items WHERE kind = $kind;";
        if (kind is { } k)
        {
            command.Parameters.AddWithValue("$kind", k.ToString());
        }

        return Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    /// <summary>How many items of each kind there are, among those from one app when one is given.</summary>
    public IReadOnlyDictionary<LibraryItemKind, int> KindCounts(string? sourceApp = null, bool noSourceApp = false)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        var where = new List<string>();
        AddApp(command, where, sourceApp, noSourceApp);
        command.CommandText = $"SELECT kind, COUNT(*) FROM items {Where(where)} GROUP BY kind;";
        var counts = Enum.GetValues<LibraryItemKind>().ToDictionary(k => k, _ => 0);
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            if (Enum.TryParse<LibraryItemKind>(reader.GetString(0), out var kind))
            {
                counts[kind] += reader.GetInt32(1);
            }
        }

        return counts;
    }

    /// <summary>
    /// The apps items came from, most items first, then by name, with one entry (app null) for the items that have
    /// none last. Apps whose process names differ only in case are one app, spelled as on its newest item, and named
    /// as on its newest item that has a name (of any kind: older captures have none). Only items of
    /// <paramref name="kind"/> count when it is given.
    /// </summary>
    public IReadOnlyList<LibraryAppCount> AppCounts(LibraryItemKind? kind = null)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        var where = new List<string>();
        AddKind(command, where, kind);

        // With a single max() in the query, SQLite takes the other columns from the row that has it: the newest.
        command.CommandText = $"""
            SELECT g.app, g.n, {AppNameOf("g.app")} AS name
            FROM (SELECT {AppExpression} AS app, COUNT(*) AS n, MAX(created_utc) FROM items {Where(where)}
                  GROUP BY app COLLATE NOCASE) g
            ORDER BY g.n DESC, (g.app IS NULL), COALESCE(name, g.app) COLLATE NOCASE;
            """;
        var counts = new List<LibraryAppCount>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            counts.Add(new LibraryAppCount(
                reader.IsDBNull(0) ? null : reader.GetString(0), reader.GetInt32(1), reader.IsDBNull(2) ? null : reader.GetString(2)));
        }

        return counts;
    }

    private static void AddKind(SqliteCommand command, List<string> where, LibraryItemKind? kind)
    {
        if (kind is { } k)
        {
            where.Add("kind = $kind");
            command.Parameters.AddWithValue("$kind", k.ToString());
        }
    }

    private static void AddApp(SqliteCommand command, List<string> where, string? sourceApp, bool noSourceApp)
    {
        if (!string.IsNullOrEmpty(sourceApp))
        {
            where.Add("source_app = $app COLLATE NOCASE");
            command.Parameters.AddWithValue("$app", sourceApp);
        }
        else if (noSourceApp)
        {
            where.Add($"{AppExpression} IS NULL");
        }
    }

    private static string Where(List<string> where) =>
        where.Count > 0 ? "WHERE " + string.Join(" AND ", where) : string.Empty;

    /// <summary>
    /// The ORDER BY for a sort, from fixed text only. Items without a value (no app, no length) come last either
    /// way; ties go newest first, then by id so the order is stable between refreshes.
    /// </summary>
    private static string OrderBy(LibrarySort sort, bool descending)
    {
        var direction = descending ? "DESC" : "ASC";
        return sort switch
        {
            LibrarySort.Name => $"title COLLATE NOCASE {direction}, created_utc DESC, id DESC",
            LibrarySort.Size => $"bytes {direction}, created_utc DESC, id DESC",
            LibrarySort.Type => $"kind {direction}, created_utc DESC, id DESC",
            LibrarySort.App => $"({AppExpression} IS NULL), COALESCE(app_names.name, {AppExpression}) COLLATE NOCASE {direction}, created_utc DESC, id DESC",
            LibrarySort.Length => $"(duration_ms IS NULL), duration_ms {direction}, created_utc DESC, id DESC",
            _ => $"created_utc {direction}, id {direction}",
        };
    }

    /// <summary>
    /// Turns what the user typed into an FTS5 query: every word must match, each as a prefix ("scre" finds
    /// "Screenshot"). Words are quoted, so FTS syntax in the text (AND, NOT, quotes, colons) is just text.
    /// Returns null when there is nothing to search for.
    /// </summary>
    public static string? BuildMatch(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var words = new List<string>();
        var current = new StringBuilder();
        foreach (var c in text)
        {
            if (char.IsLetterOrDigit(c))
            {
                current.Append(c);
            }
            else if (current.Length > 0)
            {
                words.Add(current.ToString());
                current.Clear();
            }
        }

        if (current.Length > 0)
        {
            words.Add(current.ToString());
        }

        return words.Count == 0 ? null : string.Join(' ', words.Select(w => $"\"{w}\"*"));
    }

    private void Initialize()
    {
        using var connection = Open();
        using (var pragma = connection.CreateCommand())
        {
            pragma.CommandText = "PRAGMA journal_mode = WAL;";
            pragma.ExecuteNonQuery();
        }

        var version = ReadVersion(connection);
        if (version > Migrations.Length)
        {
            throw new NotSupportedException(
                $"The library was created by a newer Grably (schema {version}); update Grably to open it.");
        }

        for (; version < Migrations.Length; version++)
        {
            using var transaction = connection.BeginTransaction();
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = Migrations[version] + $"\nPRAGMA user_version = {version + 1};";
            command.ExecuteNonQuery();
            transaction.Commit();
        }
    }

    private SqliteConnection Open()
    {
        var connection = new SqliteConnection(_connectionString);
        connection.Open();
        using var pragma = connection.CreateCommand();
        pragma.CommandText = "PRAGMA busy_timeout = 3000;";
        pragma.ExecuteNonQuery();
        return connection;
    }

    private static int ReadVersion(SqliteConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA user_version;";
        return Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    private LibraryItem? QuerySingle(string condition, object value)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = $"SELECT {Columns} FROM items WHERE {condition} LIMIT 1;";
        command.Parameters.AddWithValue("$value", value);
        return Read(command).FirstOrDefault();
    }

    private static void Bind(SqliteCommand command, LibraryItem item)
    {
        static object Db(object? value) => value ?? DBNull.Value;
        command.Parameters.AddWithValue("$kind", item.Kind.ToString());
        command.Parameters.AddWithValue("$file", Db(item.FilePath is null ? null : Path.GetFullPath(item.FilePath)));
        command.Parameters.AddWithValue("$project", Db(item.ProjectPath is null ? null : Path.GetFullPath(item.ProjectPath)));
        command.Parameters.AddWithValue("$thumb", Db(item.ThumbnailPath));
        command.Parameters.AddWithValue("$title", item.Title);
        command.Parameters.AddWithValue("$app", Db(item.SourceApp));
        command.Parameters.AddWithValue("$appName", Db(item.SourceAppName));
        command.Parameters.AddWithValue("$window", Db(item.SourceTitle));
        command.Parameters.AddWithValue("$created", item.CreatedUtc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));
        command.Parameters.AddWithValue("$width", item.Width);
        command.Parameters.AddWithValue("$height", item.Height);
        command.Parameters.AddWithValue("$duration", Db(item.DurationMs));
        command.Parameters.AddWithValue("$bytes", item.Bytes);
        command.Parameters.AddWithValue("$ocr", Db(item.OcrText));
        if (command.CommandText.Contains("$share", StringComparison.Ordinal))
        {
            command.Parameters.AddWithValue("$share", Db(item.ShareUrl));
        }

        if (command.CommandText.Contains("$transcript", StringComparison.Ordinal))
        {
            command.Parameters.AddWithValue("$transcript", Db(item.Transcript));
        }
    }

    private static List<LibraryItem> Read(SqliteCommand command)
    {
        var items = new List<LibraryItem>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            items.Add(new LibraryItem
            {
                Id = reader.GetInt64(0),
                Kind = Enum.TryParse<LibraryItemKind>(reader.GetString(1), out var kind) ? kind : LibraryItemKind.Screenshot,
                FilePath = reader.IsDBNull(2) ? null : reader.GetString(2),
                ProjectPath = reader.IsDBNull(3) ? null : reader.GetString(3),
                ThumbnailPath = reader.IsDBNull(4) ? null : reader.GetString(4),
                Title = reader.GetString(5),
                SourceApp = reader.IsDBNull(6) ? null : reader.GetString(6),
                SourceTitle = reader.IsDBNull(7) ? null : reader.GetString(7),
                CreatedUtc = DateTime.Parse(reader.GetString(8), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
                Width = reader.GetInt32(9),
                Height = reader.GetInt32(10),
                DurationMs = reader.IsDBNull(11) ? null : reader.GetInt64(11),
                Bytes = reader.GetInt64(12),
                OcrText = reader.IsDBNull(13) ? null : reader.GetString(13),
                SourceAppName = reader.IsDBNull(14) ? null : reader.GetString(14),
                ShareUrl = reader.IsDBNull(15) ? null : reader.GetString(15),
                Transcript = reader.IsDBNull(16) ? null : reader.GetString(16),
            });
        }

        return items;
    }
}
