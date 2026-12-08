using Grably.Core.Library;
using Microsoft.Data.Sqlite;

namespace Grably.Tests.Core;

public sealed class LibraryRepositoryTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "grably-tests", Guid.NewGuid().ToString("N"));

    public LibraryRepositoryTests() => Directory.CreateDirectory(_folder);

    private string DbPath => Path.Combine(_folder, "library.db");

    public void Dispose()
    {
        SqliteConnection.ClearAllPools(); // release the file so the folder can be deleted
        Directory.Delete(_folder, recursive: true);
    }

    private LibraryItem Shot(string name, DateTime created, string? app = "code", string? window = null) => new()
    {
        Kind = LibraryItemKind.Screenshot,
        FilePath = Path.Combine(_folder, "Pictures", name + ".png"),
        Title = name,
        SourceApp = app,
        SourceTitle = window,
        CreatedUtc = created,
        Width = 800,
        Height = 600,
        Bytes = 12345,
    };

    [Fact]
    public void A_new_database_is_created_at_the_current_schema()
    {
        var repository = new LibraryRepository(DbPath);

        Assert.Equal(LibraryRepository.CurrentSchemaVersion, repository.SchemaVersion);
        Assert.Equal(0, repository.Count());
        Assert.Equal(LibraryRepository.CurrentSchemaVersion, new LibraryRepository(DbPath).SchemaVersion); // reopening does not migrate again
    }

    [Fact]
    public void A_database_from_a_newer_grably_is_refused()
    {
        using (var connection = new SqliteConnection($"Data Source={DbPath}"))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "PRAGMA user_version = 99;";
            command.ExecuteNonQuery();
        }

        Assert.Throws<NotSupportedException>(() => new LibraryRepository(DbPath));
    }

    [Fact]
    public void Items_round_trip_and_list_newest_first()
    {
        var repository = new LibraryRepository(DbPath);
        var older = Shot("older", new DateTime(2026, 11, 1, 8, 0, 0, DateTimeKind.Utc));
        var newer = Shot("newer", new DateTime(2026, 11, 2, 8, 0, 0, DateTimeKind.Utc)) with
        {
            ProjectPath = Path.Combine(_folder, "p.grably"),
            ThumbnailPath = Path.Combine(_folder, "t.jpg"),
            SourceTitle = "Inbox - Mail",
            OcrText = "invoice total",
        };

        var olderId = repository.Add(older);
        var newerId = repository.Add(newer);
        var all = repository.Query(new LibraryQuery());

        Assert.Equal([newerId, olderId], all.Select(i => i.Id));
        Assert.Equal(newer with { Id = newerId }, all[0]);
        Assert.Equal(DateTimeKind.Utc, all[0].CreatedUtc.Kind);
    }

    [Fact]
    public void Find_by_file_and_project_ignores_case()
    {
        var repository = new LibraryRepository(DbPath);
        var item = Shot("Case", DateTime.UtcNow) with { ProjectPath = Path.Combine(_folder, "Proj.grably") };
        var id = repository.Add(item);

        Assert.Equal(id, repository.FindByFile(item.FilePath!.ToUpperInvariant())?.Id);
        Assert.Equal(id, repository.FindByProject(item.ProjectPath!.ToLowerInvariant())?.Id);
        Assert.Null(repository.FindByFile(Path.Combine(_folder, "other.png")));
    }

    [Fact]
    public void The_same_file_cannot_be_added_twice()
    {
        var repository = new LibraryRepository(DbPath);
        var item = Shot("dup", DateTime.UtcNow);
        repository.Add(item);

        Assert.Throws<SqliteException>(() => repository.Add(item with { FilePath = item.FilePath!.ToUpperInvariant() }));
    }

    [Fact]
    public void An_item_needs_a_file_or_a_project()
    {
        var repository = new LibraryRepository(DbPath);

        Assert.Throws<SqliteException>(() => repository.Add(new LibraryItem { Title = "nothing", CreatedUtc = DateTime.UtcNow }));
        repository.Add(new LibraryItem { ProjectPath = Path.Combine(_folder, "only.grably"), CreatedUtc = DateTime.UtcNow });
        Assert.Equal(1, repository.Count());
    }

    [Theory]
    [InlineData("invoice", "receipt")]
    [InlineData("INV", "receipt")]           // prefix, case-insensitive
    [InlineData("outlook", "receipt")]       // source app
    [InlineData("quarterly", "receipt")]     // window title
    [InlineData("total invoice", "receipt")] // every word, any order
    [InlineData("cafe", "menu")]             // diacritics ignored ("Café")
    public void Search_matches_title_app_window_and_text(string text, string expected)
    {
        var repository = new LibraryRepository(DbPath);
        repository.Add(Shot("receipt", DateTime.UtcNow, "OUTLOOK", "Quarterly report") with { OcrText = "Invoice 42 total due" });
        repository.Add(Shot("menu", DateTime.UtcNow, "chrome", "Café de Paris"));
        repository.Add(Shot("other", DateTime.UtcNow, "notepad"));

        var found = repository.Query(new LibraryQuery(text));

        Assert.Equal([expected], found.Select(i => i.Title));
    }

    [Theory]
    [InlineData("\"")]
    [InlineData("AND OR NOT")]
    [InlineData("title:receipt*")]
    [InlineData("(((")]
    public void Search_text_with_fts_syntax_is_treated_as_words(string text)
    {
        var repository = new LibraryRepository(DbPath);
        repository.Add(Shot("receipt", DateTime.UtcNow));

        var found = repository.Query(new LibraryQuery(text)); // must not throw

        Assert.True(found.Count <= 1);
    }

    [Fact]
    public void Search_sees_updates_and_forgets_deleted_items()
    {
        var repository = new LibraryRepository(DbPath);
        var id = repository.Add(Shot("first", DateTime.UtcNow));

        repository.Update(repository.Get(id)! with { Title = "renamed" });
        Assert.Empty(repository.Query(new LibraryQuery("first")));
        Assert.Single(repository.Query(new LibraryQuery("renamed")));

        repository.Delete(id);
        Assert.Empty(repository.Query(new LibraryQuery("renamed")));
        Assert.Null(repository.Get(id));
        Assert.Throws<KeyNotFoundException>(() => repository.Update(new LibraryItem { Id = id, FilePath = "x.png", CreatedUtc = DateTime.UtcNow }));
    }

    [Fact]
    public void Kind_filter_paging_and_counts()
    {
        var repository = new LibraryRepository(DbPath);
        for (var i = 0; i < 5; i++)
        {
            repository.Add(Shot($"s{i}", DateTime.UtcNow.AddMinutes(i)));
        }

        repository.Add(new LibraryItem { Kind = LibraryItemKind.Recording, FilePath = Path.Combine(_folder, "v.mp4"), Title = "video", CreatedUtc = DateTime.UtcNow });

        Assert.Single(repository.Query(new LibraryQuery(Kind: LibraryItemKind.Recording)));
        Assert.Equal(["s4", "s3"], repository.Query(new LibraryQuery(Kind: LibraryItemKind.Screenshot, Limit: 2)).Select(i => i.Title));
        Assert.Equal(["s2", "s1"], repository.Query(new LibraryQuery(Kind: LibraryItemKind.Screenshot, Limit: 2, Offset: 2)).Select(i => i.Title));
        Assert.Equal(5, repository.Count(LibraryItemKind.Screenshot));
        Assert.Equal(6, repository.Count());
    }

    /// <summary>
    /// Four items that order differently by each sort: (title, kind, app, bytes, length in s, hours ago).
    /// </summary>
    private LibraryRepository SortSamples()
    {
        var repository = new LibraryRepository(DbPath);
        var now = new DateTime(2026, 11, 20, 12, 0, 0, DateTimeKind.Utc);
        (string Title, LibraryItemKind Kind, string? App, long Bytes, int? Seconds, int HoursAgo)[] samples =
        [
            ("banana", LibraryItemKind.Screenshot, "Code", 300, null, 1),
            ("Apple", LibraryItemKind.Recording, "chrome", 900, 60, 3),
            ("cherry", LibraryItemKind.Gif, null, 100, 5, 2),
            ("date", LibraryItemKind.Recording, "Excel", 500, 120, 4),
        ];
        foreach (var s in samples)
        {
            repository.Add(Shot(s.Title, now.AddHours(-s.HoursAgo), s.App) with
            {
                Kind = s.Kind,
                Bytes = s.Bytes,
                DurationMs = s.Seconds * 1000L,
                FilePath = Path.Combine(_folder, s.Title + (s.Kind == LibraryItemKind.Screenshot ? ".png" : ".mp4")),
            });
        }

        return repository;
    }

    [Theory]
    [InlineData(LibrarySort.Date, true, "banana cherry Apple date")]
    [InlineData(LibrarySort.Date, false, "date Apple cherry banana")]
    [InlineData(LibrarySort.Name, false, "Apple banana cherry date")] // case does not matter
    [InlineData(LibrarySort.Name, true, "date cherry banana Apple")]
    [InlineData(LibrarySort.Size, true, "Apple date banana cherry")]
    [InlineData(LibrarySort.Size, false, "cherry banana date Apple")]
    [InlineData(LibrarySort.Type, false, "cherry Apple date banana")] // Gif, Recording (newest first), Screenshot
    [InlineData(LibrarySort.App, false, "Apple banana date cherry")]  // chrome, Code, Excel, then no app
    [InlineData(LibrarySort.App, true, "date banana Apple cherry")]   // no app still last
    [InlineData(LibrarySort.Length, true, "date Apple cherry banana")]
    [InlineData(LibrarySort.Length, false, "cherry Apple date banana")] // no length still last
    public void Items_list_in_the_chosen_order(LibrarySort sort, bool descending, string expected)
    {
        var repository = SortSamples();

        var found = repository.Query(new LibraryQuery { Sort = sort, Descending = descending });

        Assert.Equal(expected, string.Join(' ', found.Select(i => i.Title)));
    }

    [Fact]
    public void Items_filter_by_app_ignoring_case_and_by_having_no_app()
    {
        var repository = new LibraryRepository(DbPath);
        repository.Add(Shot("one", DateTime.UtcNow.AddMinutes(-3), "chrome"));
        repository.Add(Shot("two", DateTime.UtcNow.AddMinutes(-2), "Chrome"));
        repository.Add(Shot("three", DateTime.UtcNow.AddMinutes(-1), null));
        repository.Add(Shot("four", DateTime.UtcNow, "")); // a process Windows would not name

        Assert.Equal(["two", "one"], repository.Query(new LibraryQuery { SourceApp = "CHROME" }).Select(i => i.Title));
        Assert.Equal(["four", "three"], repository.Query(new LibraryQuery { NoSourceApp = true }).Select(i => i.Title));
        Assert.Empty(repository.Query(new LibraryQuery(Kind: LibraryItemKind.Gif) { SourceApp = "chrome" }));
    }

    [Fact]
    public void Counts_by_kind_and_by_app_each_follow_the_other_filter()
    {
        var repository = SortSamples();
        repository.Add(Shot("elder", DateTime.UtcNow, "CODE"));

        var apps = repository.AppCounts();
        Assert.Equal(new LibraryAppCount("CODE", 2), apps[0]); // most items first; one entry whatever the case, named as the newest
        Assert.Equal(["chrome", "Excel", null], apps.Skip(1).Select(a => a.App));
        Assert.Equal(5, apps.Sum(a => a.Count));
        Assert.Equal([new LibraryAppCount("chrome", 1), new LibraryAppCount("Excel", 1)], repository.AppCounts(LibraryItemKind.Recording));

        var all = repository.KindCounts();
        Assert.Equal(2, all[LibraryItemKind.Screenshot]);
        Assert.Equal(2, all[LibraryItemKind.Recording]);
        Assert.Equal(1, all[LibraryItemKind.Gif]);
        var code = repository.KindCounts("code");
        Assert.Equal((2, 0, 0), (code[LibraryItemKind.Screenshot], code[LibraryItemKind.Recording], code[LibraryItemKind.Gif]));
        Assert.Equal(1, repository.KindCounts(noSourceApp: true)[LibraryItemKind.Gif]);
    }

    /// <summary>The first schema exactly as Grably 1.0 created it; a test fixture, never changed.</summary>
    private const string SchemaVersion1 = """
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
        INSERT INTO items (kind, file_path, title, source_app, source_title, created_utc, width, height, bytes)
        VALUES ('Screenshot', 'C:\old\shot.png', 'Old shot', 'chrome', 'Quarterly report', '2026-01-02T03:04:05.0000000Z', 800, 600, 1234);
        PRAGMA user_version = 1;
        """;

    [Fact]
    public void A_version_1_library_is_upgraded_and_keeps_its_items_and_search()
    {
        using (var connection = new SqliteConnection($"Data Source={DbPath}"))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = SchemaVersion1;
            command.ExecuteNonQuery();
        }

        var repository = new LibraryRepository(DbPath);

        Assert.Equal(LibraryRepository.CurrentSchemaVersion, repository.SchemaVersion);
        var item = Assert.Single(repository.Query(new LibraryQuery("quarterly")));
        Assert.Equal(("Old shot", "chrome", 800, 1234L), (item.Title, item.SourceApp, item.Width, item.Bytes));
        Assert.Null(item.SourceAppName);
        Assert.Null(item.ShareUrl);
        Assert.Null(item.Transcript);
        Assert.Equal(new LibraryAppCount("chrome", 1), Assert.Single(repository.AppCounts()));
        repository.Add(Shot("new", DateTime.UtcNow) with { SourceAppName = "Visual Studio Code" });
        Assert.Equal(["new", "Old shot"], repository.Query(new LibraryQuery()).Select(i => i.Title));
        Assert.Equal("new", Assert.Single(repository.Query(new LibraryQuery("visual studio"))).Title); // the rebuilt index has the name
        Assert.Equal("Old shot", Assert.Single(repository.Query(new LibraryQuery("chrome"))).Title); // and still the old items
    }

    [Fact]
    public void Words_said_in_a_recording_are_found_by_search_and_survive_a_rename()
    {
        var repository = new LibraryRepository(DbPath);
        var id = repository.Add(Shot("demo", DateTime.UtcNow) with { Kind = LibraryItemKind.Recording, FilePath = Path.Combine(_folder, "Videos", "demo.mp4") });
        repository.Add(Shot("other", DateTime.UtcNow));
        Assert.Empty(repository.Query(new LibraryQuery("invoice")));

        repository.SetTranscript(id, "Here is how the quarterly invoice is approved.");

        var found = Assert.Single(repository.Query(new LibraryQuery("invoice approv")));
        Assert.Equal("demo", found.Title);
        repository.Update(found with { Title = "renamed", FilePath = Path.Combine(_folder, "Videos", "renamed.mp4") });
        Assert.Equal("renamed", Assert.Single(repository.Query(new LibraryQuery("quarterly"))).Title);
        Assert.Equal("Here is how the quarterly invoice is approved.", repository.Get(id)!.Transcript);

        repository.SetTranscript(id, null);
        Assert.Empty(repository.Query(new LibraryQuery("invoice")));
    }

    [Fact]
    public void A_share_link_is_kept_and_survives_an_update()
    {
        var repository = new LibraryRepository(DbPath);
        var id = repository.Add(Shot("shared", DateTime.UtcNow));

        repository.SetShareUrl(id, "https://i.example.com/a.png");
        var stored = repository.FindByFile(Path.Combine(_folder, "Pictures", "shared.png"))!;
        Assert.Equal("https://i.example.com/a.png", stored.ShareUrl);

        repository.Update(stored with { Title = "renamed" });
        Assert.Equal("https://i.example.com/a.png", repository.FindByFile(stored.FilePath!)!.ShareUrl);

        repository.SetShareUrl(id, null);
        Assert.Null(repository.FindByFile(stored.FilePath!)!.ShareUrl);
    }

    [Fact]
    public void Sound_items_round_trip_and_filter_and_count_as_their_own_kind()
    {
        var repository = SortSamples();
        repository.Add(Shot("talk", DateTime.UtcNow, "chrome") with { Kind = LibraryItemKind.Audio, FilePath = Path.Combine(_folder, "talk.m4a"), Width = 0, Height = 0, DurationMs = 95_000 });

        var sound = Assert.Single(repository.Query(new LibraryQuery(Kind: LibraryItemKind.Audio)));
        Assert.Equal(("talk", LibraryItemKind.Audio, 95_000L), (sound.Title, sound.Kind, sound.DurationMs));
        Assert.Equal(1, repository.KindCounts()[LibraryItemKind.Audio]);
        Assert.Equal(1, repository.KindCounts("chrome")[LibraryItemKind.Audio]);
        Assert.Equal(new LibraryAppCount("chrome", 1), Assert.Single(repository.AppCounts(LibraryItemKind.Audio)));
        Assert.DoesNotContain(repository.WithoutText(10, []), i => i.Kind == LibraryItemKind.Audio); // never sent to text recognition
    }

    [Fact]
    public void Sorting_a_large_library_by_app_is_quick_named_or_not()
    {
        var repository = new LibraryRepository(DbPath);
        var now = DateTime.UtcNow;
        string[] apps = ["chrome", "Code", "EXCEL", "explorer", "ms-teams"];
        repository.AddRange(Enumerable.Range(0, 20_000).Select(i => Shot($"shot {i}", now.AddMinutes(-i), apps[i % apps.Length]) with
        {
            SourceAppName = i < 10 && i % apps.Length == 0 ? "Google Chrome" : null, // as right after an upgrade: few names
        }));

        var clock = System.Diagnostics.Stopwatch.StartNew();
        var found = repository.Query(new LibraryQuery(Limit: 20_000) { Sort = LibrarySort.App, Descending = false });
        clock.Stop();

        Assert.Equal(20_000, found.Count);
        Assert.Equal("Code", found[0].SourceApp);              // Code, EXCEL, explorer, Google Chrome (chrome), ms-teams
        Assert.Equal("chrome", found[12_000].SourceApp);
        Assert.InRange(clock.Elapsed, TimeSpan.Zero, TimeSpan.FromSeconds(3)); // once per item it took 10 s and more
    }

    [Fact]
    public void App_names_are_kept_searched_and_name_their_app_in_counts_and_order()
    {
        var repository = new LibraryRepository(DbPath);
        var now = DateTime.UtcNow;
        repository.Add(Shot("old code", now.AddHours(-3), "Code"));                                         // before names were saved
        repository.Add(Shot("named code", now.AddHours(-2), "code") with { SourceAppName = "Visual Studio Code" });
        repository.Add(Shot("newest code", now.AddHours(-1), "CODE"));                                     // a name could not be read
        repository.Add(Shot("zed", now, "zed") with { SourceAppName = "Archive Viewer" });

        var stored = repository.FindByFile(Path.Combine(_folder, "Pictures", "named code.png"))!;
        Assert.Equal("Visual Studio Code", stored.SourceAppName);
        repository.Update(stored with { SourceAppName = "VS Code" });
        Assert.Equal("VS Code", repository.FindByFile(stored.FilePath!)!.SourceAppName);

        Assert.Equal("named code", Assert.Single(repository.Query(new LibraryQuery("vs code"))).Title); // search sees the change
        Assert.Equal("zed", Assert.Single(repository.Query(new LibraryQuery("archive"))).Title);

        var apps = repository.AppCounts();
        Assert.Equal(new LibraryAppCount("CODE", 3, "VS Code"), apps[0]); // the newest item that has a name names the app
        Assert.Equal("VS Code", apps[0].Label);
        Assert.Equal(new LibraryAppCount("zed", 1, "Archive Viewer"), apps[1]);
        Assert.Equal("zed", new LibraryAppCount("zed", 1).Label);

        // By the app's name, not its process, and every item of an app under the same name (the unnamed ones too):
        // "Archive Viewer" comes before "VS Code" although "zed" is after "Code".
        Assert.Equal(
            ["zed", "newest code", "named code", "old code"],
            repository.Query(new LibraryQuery { Sort = LibrarySort.App, Descending = false }).Select(i => i.Title));
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("  ", null)]
    [InlineData("--!!", null)]
    [InlineData("hello world", "\"hello\"* \"world\"*")]
    [InlineData("a\"b", "\"a\"* \"b\"*")]
    public void Match_text_is_built_safely(string? text, string? expected) =>
        Assert.Equal(expected, LibraryRepository.BuildMatch(text));

    [Fact]
    public void Screenshots_wait_for_their_text_newest_first_and_become_searchable_once_read()
    {
        var repository = new LibraryRepository(DbPath);
        var older = repository.Add(Shot("older", DateTime.UtcNow.AddDays(-1)));
        var newer = repository.Add(Shot("newer", DateTime.UtcNow));
        repository.Add(Shot("video", DateTime.UtcNow) with { Kind = LibraryItemKind.Recording });
        repository.Add(new LibraryItem { ProjectPath = Path.Combine(_folder, "p.grably"), Title = "project only" });

        Assert.Equal([newer, older], repository.WithoutText(10, []).Select(i => i.Id));
        Assert.Equal([older], repository.WithoutText(10, [newer]).Select(i => i.Id));

        var waiting = repository.WithoutText(10, []).ToDictionary(i => i.Id);
        Assert.True(repository.SetText(waiting[newer], "Quarterly revenue by region"));
        Assert.True(repository.SetText(waiting[older], "")); // read, nothing found: not asked again

        Assert.Empty(repository.WithoutText(10, []));
        Assert.Equal(newer, Assert.Single(repository.Query(new LibraryQuery("revenue regi"))).Id);
    }

    [Fact]
    public void Text_read_from_an_image_that_was_saved_again_meanwhile_is_not_stored()
    {
        var repository = new LibraryRepository(DbPath);
        var id = repository.Add(Shot("shot", DateTime.UtcNow));
        var read = repository.WithoutText(10, []).Single();

        repository.Update(read with { Bytes = read.Bytes + 100, ThumbnailPath = "new-thumb.jpg" }); // the editor saved it

        Assert.False(repository.SetText(read, "old text"));
        Assert.Equal(id, repository.WithoutText(10, []).Single().Id); // still waiting for a fresh read
    }
}
