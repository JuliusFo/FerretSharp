using FerretSharp.Core.ClrModel;
using FerretSharp.Core.Connections;
using FerretSharp.Core.IO;
using FerretSharp.Core.Settings;
using Microsoft.Extensions.Time.Testing;

namespace FerretSharp.Core.Tests.ClrModel.Report;

/// <summary>WP-72: the report's exceptions file – shared through a repository, so foreign input, and never broken by a write.</summary>
public sealed class ReportExceptionSourceTests : IDisposable
{
    private readonly TestFolder _folder = new();
    private readonly FakeTimeProvider _clock = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string DefaultPath => _folder.Combine("data", "report-exceptions.json");

    private ReportExceptionSource Source(AppSettings settings) =>
        new(new AppSettingsService(new SettingsStore(_folder.Combine("settings.json")), settings), DefaultPath, _clock);

    private static ConnectionProfile Profile(string? group) =>
        new(Guid.NewGuid(), "DEV", ConnectionKind.Dev, new HostPortAddress("db", 1521, "FREE", null), "shop", null, ReadOnly: false, Group: group);

    [Fact]
    public void A_name_wins_over_a_pattern_and_blank_or_overlong_entries_are_ignored()
    {
        var exceptions = ReportExceptions.From(new Dictionary<string, string?>
        {
            ["IMPORT_*"] = "staging",
            ["IMPORT_KUNDE"] = " read by the nightly job ",
            ["  "] = "blank",
            [new string('X', ReportExceptions.MaxNameLength + 1)] = "too long",
            ["NOTE"] = new string('r', ReportExceptions.MaxReasonLength + 10),
        });

        Assert.Equal(("IMPORT_KUNDE", "read by the nightly job"), (exceptions.Match("IMPORT_KUNDE")!.Table, exceptions.Match("IMPORT_KUNDE")!.Reason));
        Assert.Equal("IMPORT_*", exceptions.Match("IMPORT_ARTIKEL")!.Table);
        Assert.Null(exceptions.Match("KUNDE"));
        Assert.Equal(3, exceptions.Count);
        Assert.Equal(ReportExceptions.MaxReasonLength, exceptions.Match("NOTE")!.Reason.Length);
    }

    /// <summary>Code review of R19, 2: the page asks while it renders and does not wait for a slow share – after a change it has it all the same.</summary>
    [Fact]
    public async Task On_a_slow_share_an_exception_just_added_is_there()
    {
        var source = Source(AppSettings.Default with { ReportExceptionsPath = _folder.Combine("report-exceptions.json") });
        Assert.Equal(0, source.For(null).Exceptions.Count); // the page showed it
        source.Looking = () => Thread.Sleep(2 * CachedFileRead<int>.Patience);
        using var ui = new UiThread();

        var load = await ui.RunAsync(async () =>
        {
            await source.SetAsync(null, "AUD_*", "Audit tables", Ct);
            return source.For(null);
        });

        Assert.Equal((null, 1), (load.Error, load.Exceptions.Count));
    }

    [Fact]
    public async Task Exceptions_are_written_one_sorted_line_each_and_unknown_parts_are_kept()
    {
        var path = _folder.Combine("repo", "report-exceptions.json");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllTextAsync(path, """{ "version": 1, "tablesWithoutEntity": { "ZZ_OLD": "" }, "columnsWithoutProperty": { "X": "later" } }""", Ct);
        await File.WriteAllTextAsync(path + ".tmp", "a colleague's notes", Ct); // review WP-77: never written through
        var source = Source(AppSettings.Default with { ReportExceptionsPath = path });

        await source.SetAsync(null, "AUD_*", "Audit tables", Ct);
        await source.SetAsync(null, "zz_old", "renamed", Ct);
        await source.RemoveAsync(null, "nothing", Ct);

        Assert.Equal(
            """
            {
              "version": 1,
              "tablesWithoutEntity": {
                "AUD_*": "Audit tables",
                "zz_old": "renamed"
              },
              "columnsWithoutProperty": {
                "X": "later"
              }
            }
            """.ReplaceLineEndings(),
            (await File.ReadAllTextAsync(path, Ct)).ReplaceLineEndings());
        Assert.Equal(2, source.For(null).Exceptions.Count);
        Assert.Equal("a colleague's notes", await File.ReadAllTextAsync(path + ".tmp", Ct));
    }

    [Fact]
    public async Task Invalid_json_is_reported_and_never_overwritten()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(DefaultPath)!);
        await File.WriteAllTextAsync(DefaultPath, "{ broken", Ct);
        var source = Source(AppSettings.Default);

        var load = source.For(null);
        var refused = await Assert.ThrowsAsync<RefusedException>(() => source.SetAsync(null, "X", null, Ct));

        Assert.True(load.IsDefault);
        Assert.Contains("kein gültiges JSON", load.Error, StringComparison.Ordinal);
        Assert.Contains("kein gültiges JSON", refused.Message, StringComparison.Ordinal);
        Assert.Equal("{ broken", await File.ReadAllTextAsync(DefaultPath, Ct));
    }

    [Fact]
    public async Task A_file_of_a_newer_version_is_read_but_not_changed()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(DefaultPath)!);
        await File.WriteAllTextAsync(DefaultPath, """{ "version": 2, "tablesWithoutEntity": { "TMP_*": "" } }""", Ct);
        var source = Source(AppSettings.Default);

        var load = source.For(null);

        Assert.NotNull(load.ReadOnly);
        Assert.NotNull(load.Exceptions.Match("TMP_A"));
        await Assert.ThrowsAsync<RefusedException>(() => source.SetAsync(null, "X", null, Ct));
    }

    [Fact]
    public async Task A_group_has_its_own_file_and_the_others_take_the_global_one()
    {
        var global = _folder.Combine("global.json");
        var erp = _folder.Combine("erp.json");
        var source = Source(AppSettings.Default with
        {
            ReportExceptionsPath = global,
            ReportExceptionsGroups = SettingsMap.From([new("ERP", erp)]),
        });

        await source.SetAsync(Profile(" erp "), "ERP_TMP", null, Ct);
        await source.SetAsync(Profile("Kasse"), "KASSE_TMP", null, Ct);

        Assert.Equal(("ERP", erp), (source.For(Profile("ERP")).Group, source.For(Profile("ERP")).Path));
        Assert.Equal(global, source.For(Profile(null)).Path);
        Assert.NotNull(source.For(Profile("ERP")).Exceptions.Match("ERP_TMP"));
        Assert.Null(source.For(Profile("ERP")).Exceptions.Match("KASSE_TMP"));
        Assert.NotNull(source.For(Profile("Kasse")).Exceptions.Match("KASSE_TMP"));
    }

    /// <summary>Review of WP-72: a huge or hostile file from a shared repository must not stall the report.</summary>
    [Fact]
    public void Entries_beyond_the_limit_and_patterns_with_too_many_stars_are_ignored_and_counted()
    {
        var entries = Enumerable.Range(0, ReportExceptions.MaxEntries + 5).ToDictionary(i => $"T{i:D5}", _ => (string?)"");
        entries["*A*B*C*D*E"] = "too many stars";

        var exceptions = ReportExceptions.From(entries);

        Assert.Equal(ReportExceptions.MaxEntries, exceptions.Count);
        Assert.Equal(6, exceptions.Ignored);
    }

    /// <summary>Review of WP-72: marking a table must not cut or drop what colleagues wrote.</summary>
    [Fact]
    public async Task Setting_an_exception_keeps_every_other_line_as_written()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(DefaultPath)!);
        var longReason = new string('r', ReportExceptions.MaxReasonLength + 20);
        var tooLong = new string('X', ReportExceptions.MaxNameLength + 1);
        await File.WriteAllTextAsync(DefaultPath, $$"""{ "version": 1, "tablesWithoutEntity": { "OLD": "{{longReason}}", "{{tooLong}}": "", "*A*B*C*D*E": "" } }""", Ct);
        var source = Source(AppSettings.Default);

        await source.SetAsync(null, "NEW", "mine", Ct);
        // A pattern the report would ignore is not written (second review pass).
        await Assert.ThrowsAsync<ArgumentException>(() => source.SetAsync(null, "*A*B*C*D*E*", null, Ct));

        var text = await File.ReadAllTextAsync(DefaultPath, Ct);
        Assert.Contains(longReason, text, StringComparison.Ordinal);
        Assert.Contains(tooLong, text, StringComparison.Ordinal);
        Assert.Contains("*A*B*C*D*E", text, StringComparison.Ordinal);
        Assert.Contains("\"NEW\": \"mine\"", text, StringComparison.Ordinal);
        Assert.Equal(2, source.For(null).Exceptions.Ignored);
    }

    public void Dispose() => _folder.Dispose();
}
