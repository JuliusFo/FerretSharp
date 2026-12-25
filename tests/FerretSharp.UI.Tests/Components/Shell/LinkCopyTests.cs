using Bunit;
using FerretSharp.Core.Links;
using FerretSharp.Core.Query;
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
}
