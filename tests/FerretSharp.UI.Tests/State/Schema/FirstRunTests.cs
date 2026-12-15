using FerretSharp.Core.Design;
using FerretSharp.Core.Schema;
using FerretSharp.UI.State;

namespace FerretSharp.UI.Tests.State;

/// <summary>
/// WP-118, backlog of WP-105: after a run that stopped halfway, other connections get the change the first run started –
/// while the rest of the draft is not edited.
/// </summary>
public sealed class FirstRunTests
{
    private static readonly TableDetails Kunden = new(new TableSummary("APP", "KUNDEN", TableKind.Table),
        [new ColumnInfo("ID", "NUMBER", null, false, 10, 0, false, false, null, 1)], ["ID"], [], false);

    private static TableDraft Rest(bool nullable = true) => new(
    [
        new ColumnDraft("ID", Kunden.Columns[0]),
        new ColumnDraft(null, new ColumnInfo("FAX", "VARCHAR2", 30, true, null, null, nullable, false, null, 0)),
    ]);

    private static readonly RolloutOffer Offer = new(new TableChange(Kunden, [], Rest()), "APP");

    [Fact]
    public void The_first_change_stands_while_the_rest_is_as_it_was_laid()
    {
        var first = new FirstRun(Offer);

        Assert.Null(first.OfferFor(Rest(), null)); // not laid over the table yet
        var laid = first.Laid(Rest(), null);
        Assert.Same(Offer, laid.OfferFor(Rest(), null)); // built anew, the same items
        Assert.Null(laid.OfferFor(Rest(nullable: false), null)); // edited: neither the first change nor the rest
        Assert.Null(laid.OfferFor(Rest(), true)); // the audit box switched: an edit too, not in the draft (review WP-118)
    }

    [Fact]
    public void The_rest_is_taken_once()
    {
        var laid = new FirstRun(Offer).Laid(Rest(), null);

        // The tab rebuilt after an edit lays the edited rest over the table again: it must not become the reference.
        Assert.Same(laid, laid.Laid(Rest(nullable: false), true));
        Assert.Null(laid.OfferFor(Rest(nullable: false), true));
    }
}
