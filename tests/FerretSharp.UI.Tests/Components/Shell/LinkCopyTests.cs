using Bunit;
using FerretSharp.Core.Links;
using FerretSharp.Core.Query;
using FerretSharp.Core.Resources;
using FerretSharp.UI.Resources;
using FerretSharp.UI.State;

namespace FerretSharp.UI.Tests.Components.Shell;

/// <summary>"Copy link" as far as the clipboard; what the note names on production: <c>LinkOpenTests</c>, <c>NoticeStatusTests</c>.</summary>
public sealed class LinkCopyTests : ComponentTest
{
    /// <summary>
    /// Code review WP-80: a view with more filters than a link may have was copied without a word, and only the receiver was told that
    /// the link cannot be opened. The conditions of a relation filter count like rows.
    /// </summary>
    [Theory]
    [InlineData(TableLink.MaxFilters - 1, true)]
    [InlineData(TableLink.MaxFilters, false)]
    public async Task A_link_nobody_could_open_is_not_copied(int conditions, bool copied)
    {
        Dom.Setup<bool>("copyText", _ => true).SetResult(true);
        var profile = TestApp.Profile("Test");
        await App.OpenAsync(profile);
        var step = new RelationFilterStep(null, "AUFTRAG", ToChild: true, ["ID"], ["KUNDE_ID"]);
        var relation = new RelationFilter(RelationMatch.Has, [step], [.. Enumerable.Range(0, conditions).Select(i => FilterCondition.Of($"C{i}", FilterOperator.IsNull))]);
        var link = TableLink.For(profile, new("APP", "KUNDEN"), [FilterCondition.Over(relation)], [], Core.Workspaces.TabMode.Data);

        await LinkCopy.CopyAsync(App.Shell, new DomModule(JSInterop.JSRuntime), profile, link);

        Assert.Equal(copied ? 1 : 0, Dom.Invocations["copyText"].Count);
        Assert.Equal(copied ? "Link kopiert." : "Link nicht kopiert: Der Link hat mehr als 50 Filter.", App.Shell.Notice?.Text);
        Assert.Equal(copied ? NoticeLevel.Info : NoticeLevel.Warning, App.Shell.Work.Notices.Entries[0].Level);
    }

    /// <summary>An IN list on the key as "Link to these rows" builds it, of values as long as a GUID.</summary>
    private static TableLink Rows(Core.Connections.ConnectionProfile profile, int count) => TableLink.For(profile, new("APP", "KUNDEN"),
        [FilterCondition.Of("ID", FilterOperator.In, [.. Enumerable.Range(0, count).Select(i => i.ToString("X32", System.Globalization.CultureInfo.InvariantCulture))])],
        [], Core.Workspaces.TabMode.Data);

    /// <summary>
    /// Deep review 3.84.0 outside-input, OL3: within the limit of values a link may be longer than a receiver takes. One that browsers may
    /// not hand over is copied, and the note says so.
    /// </summary>
    [Theory]
    [InlineData(TableLink.MaxValues, false, false)]
    [InlineData(200, true, true)]
    [InlineData(10, true, false)]
    public async Task A_long_link_is_refused_or_copied_with_a_note(int rows, bool copied, bool noted)
    {
        Dom.Setup<bool>("copyText", _ => true).SetResult(true);
        var profile = TestApp.Profile("Test");
        await App.OpenAsync(profile);
        var link = Rows(profile, rows);

        await LinkCopy.CopyAsync(App.Shell, new DomModule(JSInterop.JSRuntime), profile, link, rowsOnly: true);

        Assert.Equal(copied ? 1 : 0, Dom.Invocations["copyText"].Count);
        Assert.Equal(noted ? [TextFormat.Format(ShellText.Link_Long, link.ToUri().Length)] : [], App.Shell.Notice!.Warnings);
        Assert.Equal(copied && !noted ? NoticeLevel.Info : NoticeLevel.Warning, App.Shell.Work.Notices.Entries[0].Level);
    }

    /// <summary>OL6: selected rows the grid no longer holds were left out of the link without a word.</summary>
    [Fact]
    public async Task Rows_no_longer_loaded_are_named_as_missing_in_the_link()
    {
        Dom.Setup<bool>("copyText", _ => true).SetResult(true);
        var profile = TestApp.Profile("Prod", Core.Connections.ConnectionKind.Prod);
        await App.OpenAsync(profile);

        await LinkCopy.CopyAsync(App.Shell, new DomModule(JSInterop.JSRuntime), profile, Rows(profile, 3), rowsOnly: true, missingRows: 2);

        Assert.Equal("Link kopiert.", App.Shell.Notice?.Text);
        Assert.Equal(["2 Zeilen der Auswahl nicht mehr geladen – nicht im Link."], App.Shell.Notice!.Warnings);
    }
}
