using FerretSharp.Core.Connections;
using FerretSharp.Core.Display;
using FerretSharp.Core.IO;
using FerretSharp.Core.Resources;
using FerretSharp.Core.Settings;
using Microsoft.Extensions.Time.Testing;

namespace FerretSharp.Core.Tests.Display;

/// <summary>WP-31: the file of the display columns – read, written for colleagues to share, never broken by a write.</summary>
public sealed class DisplayColumnSourceTests : IDisposable
{
    private readonly TestFolder _folder = new();
    private readonly FakeTimeProvider _clock = new();
    private readonly List<DisplayColumnSource> _sources = [];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string DefaultPath => _folder.Combine("data", "display-columns.json");

    private (DisplayColumnSource Source, AppSettingsService Settings) Source(string? path = null, bool watch = false)
    {
        var settings = new AppSettingsService(new SettingsStore(_folder.Combine("settings.json")), AppSettings.Default with { DisplayColumnsPath = path });
        var source = new DisplayColumnSource(settings, DefaultPath, _clock, watch);
        _sources.Add(source);
        return (source, settings);
    }

    [Fact]
    public void Without_a_file_there_are_no_display_columns()
    {
        var (source, _) = Source("  ");

        var load = source.Current();

        Assert.Equal(DefaultPath, load.Path);
        Assert.False(load.Exists);
        Assert.Null(load.Error);
        Assert.Equal(0, load.Columns.Count);
    }

    /// <summary>Review 3.84.0 saved-state, GS1: a file that cannot be opened counted as none, and marking a column wrote a new one.</summary>
    [Fact]
    public async Task A_file_that_cannot_be_opened_is_an_error_and_not_none()
    {
        var (source, _) = Source(_folder.Path); // a folder: nothing File.Exists knows, and no "not found" either

        Assert.NotNull(source.Current().Error);
        await Assert.ThrowsAsync<RefusedException>(() => source.SetAsync("KUNDE", "NAME", Ct));
    }

    /// <summary>Deep review 3.84.0 settings-keys, SK10: a relative path meant the folder the app happened to start in – read and written there.</summary>
    [Fact]
    public async Task A_relative_path_is_refused()
    {
        var name = "relativ-" + Guid.NewGuid().ToString("N") + ".json";
        var (source, _) = Source(name);

        Assert.Contains(CoreText.PathNotFull, source.Current().Error, StringComparison.Ordinal);
        await Assert.ThrowsAsync<RefusedException>(() => source.SetAsync("KUNDE", "NAME", Ct));
        Assert.False(File.Exists(name));
    }

    [Fact]
    public async Task Marking_writes_one_sorted_entry_per_table()
    {
        var path = _folder.Combine("repo", "ferretsharp", "display-columns.json");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllTextAsync(path + ".tmp", "a colleague's notes", Ct); // review WP-77: never written through
        var (source, _) = Source(path);

        await source.SetAsync("STAAT", "BEZEICHNUNG", Ct);
        await source.SetAsync("KUNDE", "NAME", Ct);

        Assert.Equal(
            """
            {
              "version": 1,
              "displayColumns": {
                "KUNDE": "NAME",
                "STAAT": "BEZEICHNUNG"
              }
            }
            """.ReplaceLineEndings(),
            (await File.ReadAllTextAsync(path, Ct)).ReplaceLineEndings());
        Assert.Equal(["NAME"], source.Current().Columns.ColumnsOf("KUNDE"));
        Assert.NotEqual(DefaultPath, source.Current().Path);
        Assert.Equal("a colleague's notes", await File.ReadAllTextAsync(path + ".tmp", Ct));
    }

    /// <summary>Second code review of R19, 4: a read stuck on a silent share held a lock, and the UI thread waited for it at the next setting.</summary>
    [Fact]
    public async Task A_change_of_a_setting_does_not_wait_for_a_file_that_does_not_answer()
    {
        var (source, settings) = Source();
        using var answers = new ManualResetEventSlim();
        using var asked = new SemaphoreSlim(0);
        source.Looking = () =>
        {
            asked.Release();
            answers.Wait(Ct);
        };
        var stuck = Task.Run(source.Reload, Ct); // as the poll
        await asked.WaitAsync(Ct);
        using var ui = new UiThread();

        await ui.RunAsync(() => settings.UpdateAsync(s => s with { ShowDisplayNames = !s.ShowDisplayNames }, Ct)).WaitAsync(Wait.Limit, Ct);

        Assert.False(stuck.IsCompleted);
        answers.Set();
        await stuck;
    }

    /// <summary>
    /// Code review of R19: whether the folder of a new path exists was asked on the UI thread. Asked beside it, a change made before the
    /// watcher stands is still seen, and the late answer for an older path does not take the watcher away.
    /// </summary>
    [Fact]
    public async Task Another_path_does_not_wait_for_a_folder_that_does_not_answer()
    {
        Directory.CreateDirectory(_folder.Combine("repo"));
        var (silent, path) = (_folder.Combine("silent", "display-columns.json"), _folder.Combine("repo", "display-columns.json"));
        var (source, settings) = Source(watch: true);
        using var asked = new SemaphoreSlim(0);
        using var silentAnswers = new ManualResetEventSlim();
        using var repoAnswers = new ManualResetEventSlim();
        source.LookingAtFolder = folder =>
        {
            if (Path.GetFileName(folder) is "silent" or "repo")
            {
                asked.Release();
                (Path.GetFileName(folder) == "silent" ? silentAnswers : repoAnswers).Wait(Ct);
            }
        };
        using var ui = new UiThread();

        await ui.RunAsync(() => settings.UpdateAsync(s => s with { DisplayColumnsPath = silent }, Ct)).WaitAsync(Wait.Limit, Ct);
        await asked.WaitAsync(Ct);
        await ui.RunAsync(() => settings.UpdateAsync(s => s with { DisplayColumnsPath = path }, Ct)).WaitAsync(Wait.Limit, Ct);
        await asked.WaitAsync(Ct);
        Assert.Equal(0, source.Current().Columns.Count);
        await File.WriteAllTextAsync(path, """{ "version": 1, "displayColumns": { "KUNDE": "NAME" } }""", Ct); // read before, not watched yet
        repoAnswers.Set();
        await Wait.UntilAsync(() => source.Current().Columns.Count == 1, "the change made before the watcher stood"); // the clock stands: no poll helps

        silentAnswers.Set();
        source.Watch(silent);
        Assert.Equal(Path.GetDirectoryName(path), source.WatchedFolder);

        source.Dispose();
        source.Watch(path);
        Assert.Null(source.WatchedFolder);
    }

    /// <summary>
    /// Code review of R19, 2: on a share slower than the UI thread waits, a change took the display columns away until the next poll. And a
    /// change of others that is read late reports itself.
    /// </summary>
    [Fact]
    public async Task On_a_slow_share_columns_stay_and_a_late_answer_reports_itself()
    {
        var path = _folder.Combine("display-columns.json");
        var (source, _) = Source(path);
        source.Looking = () => Thread.Sleep(2 * CachedFileRead<int>.Patience);
        using var ui = new UiThread();
        using var answers = new ManualResetEventSlim();

        var after = await ui.RunAsync(async () =>
        {
            await source.SetAsync("KUNDE", "NAME", Ct);
            return source.Current();
        });
        Assert.Equal((null, 1), (after.Error, after.Columns.Count));

        await File.WriteAllTextAsync(path, """{ "version": 1, "displayColumns": { "KUNDE": "NAME", "STAAT": "CODE" } }""", Ct);
        var changed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        source.Changed += () => changed.TrySetResult();
        source.Looking = () => answers.Wait(Ct); // no sleep: under load the answer was there before the UI thread went on
        await ui.RunAsync(() =>
        {
            source.Reload();
            Assert.Equal(1, source.Current().Columns.Count); // not empty meanwhile
            return Task.CompletedTask;
        });
        answers.Set();
        await changed.Task.WaitAsync(Wait.Limit, Ct);
        Assert.Equal(2, source.Current().Columns.Count);
    }

    [Fact]
    public async Task Marking_keeps_what_others_wrote_meanwhile_and_what_a_newer_version_added()
    {
        var path = _folder.Combine("display-columns.json");
        var (source, _) = Source(path);
        await source.SetAsync("KUNDE", "NAME", Ct);
        Assert.Equal(1, source.Current().Columns.Count); // read and cached

        // A colleague's change arrived by git pull, with an entry of a future version.
        await File.WriteAllTextAsync(path, """
            {
              "version": 1,
              "displayColumns": { "KUNDE": "NAME", "ARTIKEL": "BEZ" },
              "virtualForeignKeys": [ { "from": "AUFTRAG.VERTRETER_ID" } ]
            }
            """, Ct);
        await source.SetAsync("STAAT", "BEZEICHNUNG", Ct);

        var text = await File.ReadAllTextAsync(path, Ct);
        Assert.Equal(["ARTIKEL", "KUNDE", "STAAT"], source.Current().Columns.All.Keys);
        Assert.Contains("virtualForeignKeys", text);
        Assert.Contains("AUFTRAG.VERTRETER_ID", text);
    }

    [Fact]
    public async Task Removing_a_mark_deletes_the_entry()
    {
        var (source, _) = Source(_folder.Combine("display-columns.json"));
        await source.SetAsync("KUNDE", "NAME", Ct);
        await source.SetAsync("STAAT", "BEZEICHNUNG", Ct);

        await source.SetAsync("KUNDE", null, Ct);

        Assert.Equal(["STAAT"], source.Current().Columns.All.Keys);
    }

    /// <summary>
    /// WP-65: several columns go into their own field, the first stays in the old one for older versions, and the version
    /// rises only then – older versions read such a file but do not write it.
    /// </summary>
    [Fact]
    public async Task Several_display_columns_are_written_beside_the_first_with_version_two()
    {
        var path = _folder.Combine("display-columns.json");
        var (source, _) = Source(path);
        await source.SetAsync("STAAT", "BEZEICHNUNG", Ct);
        await source.SetAsync("MITARBEITER", "NACHNAME", Ct);

        await source.AddAsync("MITARBEITER", "VORNAME", Ct);
        await source.AddAsync("MITARBEITER", "VORNAME", Ct); // once only

        Assert.Equal(
            """
            {
              "version": 2,
              "displayColumns": {
                "MITARBEITER": "NACHNAME",
                "STAAT": "BEZEICHNUNG"
              },
              "displayNames": {
                "MITARBEITER": [
                  "NACHNAME",
                  "VORNAME"
                ]
              }
            }
            """.ReplaceLineEndings(),
            (await File.ReadAllTextAsync(path, Ct)).ReplaceLineEndings());
        Assert.Equal(["NACHNAME", "VORNAME"], source.Current().Columns.ColumnsOf("MITARBEITER"));

        await source.RemoveAsync("MITARBEITER", "NACHNAME", Ct);

        Assert.Equal(
            """
            {
              "version": 1,
              "displayColumns": {
                "MITARBEITER": "VORNAME",
                "STAAT": "BEZEICHNUNG"
              }
            }
            """.ReplaceLineEndings(),
            (await File.ReadAllTextAsync(path, Ct)).ReplaceLineEndings());
    }

    [Fact]
    public async Task The_list_wins_over_the_single_column_and_marking_one_column_replaces_it()
    {
        var path = _folder.Combine("display-columns.json");
        await File.WriteAllTextAsync(path, """
            {
              "version": 2,
              "displayColumns": { "MITARBEITER": "NACHNAME", "KUNDE": "NAME" },
              "displayNames": { "MITARBEITER": [ "NACHNAME", " ", "VORNAME", "NACHNAME" ] }
            }
            """, Ct);
        var (source, _) = Source(path);

        Assert.Equal(["NACHNAME", "VORNAME"], source.Current().Columns.ColumnsOf("MITARBEITER")); // blank and repeated left out
        Assert.Equal(["NAME"], source.Current().Columns.ColumnsOf("KUNDE"));

        await source.SetAsync("MITARBEITER", "PERSONALNR", Ct);

        Assert.Equal(["PERSONALNR"], source.Current().Columns.ColumnsOf("MITARBEITER"));
        Assert.DoesNotContain("displayNames", await File.ReadAllTextAsync(path, Ct));
    }

    [Fact]
    public async Task A_broken_file_says_why_and_is_never_overwritten()
    {
        var path = _folder.Combine("display-columns.json");
        await File.WriteAllTextAsync(path, "{ \"displayColumns\": { \"KUNDE\": ", Ct); // a merge gone wrong
        var (source, _) = Source(path);

        var load = source.Current();
        var refused = await Assert.ThrowsAsync<RefusedException>(() => source.SetAsync("KUNDE", "NAME", Ct));

        Assert.Contains("kein gültiges JSON", load.Error);
        Assert.Equal(0, load.Columns.Count);
        Assert.Equal(load.Error, refused.Message);
        Assert.Equal("{ \"displayColumns\": { \"KUNDE\": ", await File.ReadAllTextAsync(path, Ct));
    }

    [Fact]
    public async Task A_file_of_a_newer_version_is_read_but_not_changed()
    {
        var path = _folder.Combine("display-columns.json");
        await File.WriteAllTextAsync(path, """{ "version": 3, "displayColumns": { "KUNDE": "NAME" } }""", Ct);
        var (source, _) = Source(path);

        var load = source.Current();
        var refused = await Assert.ThrowsAsync<RefusedException>(() => source.SetAsync("STAAT", "BEZEICHNUNG", Ct));

        Assert.Equal(["NAME"], load.Columns.ColumnsOf("KUNDE"));
        Assert.Contains("neueren FerretSharp", load.ReadOnly);
        Assert.Equal(load.ReadOnly, refused.Message);
    }

    [Fact]
    public async Task A_file_is_read_again_when_it_changed_on_disk()
    {
        var path = _folder.Combine("display-columns.json");
        await File.WriteAllTextAsync(path, """{ "version": 1, "displayColumns": { "KUNDE": "NAME" } }""", Ct);
        var (source, _) = Source(path);
        var first = source.Load(path);
        Assert.Same(first, source.Load(path)); // fresh: the file is not looked at

        await File.WriteAllTextAsync(path, """{ "version": 1, "displayColumns": { "KUNDE": "KURZNAME" } }""", Ct);
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(1));
        Assert.Equal(["NAME"], source.Load(path).Columns.ColumnsOf("KUNDE"));
        _clock.Advance(DisplayColumnSource.Fresh);

        Assert.Equal(["KURZNAME"], source.Load(path).Columns.ColumnsOf("KUNDE"));
        Assert.Equal(["NAME"], source.Current().Columns.ColumnsOf("KUNDE")); // views keep the last report until it is reported
        source.Reload();
        Assert.Equal(["KURZNAME"], source.Current().Columns.ColumnsOf("KUNDE"));
    }

    [Fact]
    public async Task A_broken_file_found_while_marking_is_refused_and_left_alone()
    {
        var path = _folder.Combine("display-columns.json");
        var (source, _) = Source(path);
        await File.WriteAllTextAsync(path, "<<<<<<< HEAD", Ct); // broke after the source last looked

        var refused = await Assert.ThrowsAsync<RefusedException>(() => source.SetAsync("KUNDE", "NAME", Ct));

        Assert.Contains("kein gültiges JSON", refused.Message);
        Assert.Equal("<<<<<<< HEAD", await File.ReadAllTextAsync(path, Ct));
    }

    /// <summary>Review of R8: the size limit of review 3.54.0, A12 held for loading only – marking read a huge file whole.</summary>
    [Fact]
    public async Task A_file_beyond_the_size_limit_is_neither_read_nor_changed()
    {
        var path = _folder.Combine("display-columns.json");
        var (source, _) = Source(path);
        await using (var file = File.Create(path))
        {
            file.SetLength(CachedFileRead<DisplayColumnLoad>.MaxBytes + 1);
        }

        var refused = await Assert.ThrowsAsync<RefusedException>(() => source.SetAsync("KUNDE", "NAME", Ct));

        Assert.Contains("größer als 4 MB", refused.Message);
        Assert.Equal(CachedFileRead<DisplayColumnLoad>.MaxBytes + 1, new FileInfo(path).Length);
    }

    [Fact]
    public async Task Changes_are_reported_once_and_only_when_something_changed()
    {
        var path = _folder.Combine("display-columns.json");
        var (source, settings) = Source(path);
        var reported = 0;
        source.Changed += () => reported++;

        await source.SetAsync("KUNDE", "NAME", Ct);
        Assert.Equal(1, reported);
        source.Reload(); // the watcher saw the own write: nothing new
        Assert.Equal(1, reported);

        await File.WriteAllTextAsync(path, """{ "version": 1, "displayColumns": { "KUNDE": "NAME", "STAAT": "BEZEICHNUNG" } }""", Ct);
        source.Reload();
        Assert.Equal(2, reported);

        await settings.UpdateAsync(s => s with { ShowDisplayNames = false }, Ct);
        Assert.Equal(3, reported);
        Assert.False(source.Enabled);
        Assert.Equal(0, source.Shown.Count);
        Assert.Equal(2, source.Current().Columns.Count);

        await settings.UpdateAsync(s => s with { DisplayColumnsPath = null }, Ct);
        Assert.Equal(4, reported);
        Assert.Equal(DefaultPath, source.Current().Path);
        Assert.Equal(4, source.Version);
    }

    [Fact]
    public void Lobs_raw_and_long_cannot_be_display_columns()
    {
        static Core.Schema.ColumnInfo Col(string type) => new("C", type, null, false, null, null, true, false, null, 1);

        Assert.Null(DisplayColumns.NotDisplayableReason(Col("VARCHAR2")));
        Assert.Null(DisplayColumns.NotDisplayableReason(Col("NUMBER")));
        Assert.Null(DisplayColumns.NotDisplayableReason(Col("DATE")));
        Assert.Contains("CLOB", DisplayColumns.NotDisplayableReason(Col("CLOB")));
        Assert.NotNull(DisplayColumns.NotDisplayableReason(Col("BLOB")));
        Assert.NotNull(DisplayColumns.NotDisplayableReason(Col("RAW")));
        Assert.NotNull(DisplayColumns.NotDisplayableReason(Col("LONG")));
        Assert.NotNull(DisplayColumns.NotDisplayableReason(Col("XMLTYPE")));
    }

    public void Dispose()
    {
        foreach (var source in _sources)
        {
            source.Dispose();
        }

        _folder.Dispose();
    }
}
