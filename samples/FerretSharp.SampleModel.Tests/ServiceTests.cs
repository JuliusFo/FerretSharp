using FerretSharp.SampleModel.Data;
using FerretSharp.SampleModel.Entities;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace FerretSharp.SampleModel.Tests;

/// <summary>No database: the queries are only translated.</summary>
public sealed class ServiceTests
{
    private static AppDbContext Context() =>
        new(new DbContextOptionsBuilder<AppDbContext>().UseOracle("User Id=nobody;Data Source=nowhere").Options);

    [Fact]
    public void Columns_follow_the_naming_convention()
    {
        using var db = Context();

        Assert.Contains("\"BEARBEITER_ID\"", db.Auftraege.Where(a => a.BearbeiterId == 1).ToQueryString());
    }

    /// <summary>ErstelltAm of a master data table is used here and nowhere else: still "unused", as tests do not count.</summary>
    [Fact]
    public void Master_data_can_be_sorted_by_creation()
    {
        using var db = Context();

        Assert.Contains("ORDER BY", db.Hersteller.OrderBy(h => h.ErstelltAm).ToQueryString());
    }

    [Fact]
    public void Premium_is_a_combination_of_flags() =>
        Assert.True(new Kunde { Merkmale = Kundenmerkmale.Premium }.Merkmale.HasFlag(Kundenmerkmale.Lastschrift));
}
