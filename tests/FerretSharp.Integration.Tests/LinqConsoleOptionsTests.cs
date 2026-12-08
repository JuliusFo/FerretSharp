using FerretSharp.Core.ClrModel;

namespace FerretSharp.Integration.Tests;

/// <summary>
/// The LINQ console never reaches the database, also for contexts that bring their own connection string (review 3.31.0,
/// A1): with a design-time factory it takes the factory's options and adds its interceptors; a context that configures
/// itself in <c>OnConfiguring</c> is refused. The connection strings of tests/FerretSharp.FakeEfModel point at a port
/// nobody listens on – a command that got through would fail instead of being captured.
/// </summary>
public sealed class LinqConsoleOptionsTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_context_from_a_design_time_factory_gets_the_interceptors_and_never_connects()
    {
        var link = ModelHostTests.FakeEfModelLink("FactoryContext");
        await using var console = await ModelHostTests.Runner().StartConsoleAsync(link, BuildOutputLocator.Find(link), Ct);

        var delete = await console.RunAsync("return db.Things.Where(t => t.Id > 1).ExecuteDelete();", "", Ct);
        var read = await console.RunAsync("return await db.Things.ToListAsync(ct);", "", Ct);

        Assert.Null(delete.Exception);
        var command = Assert.Single(delete.Commands);
        Assert.Equal(LinqProtocol.NonQuery, command.Kind);
        Assert.Contains("DELETE FROM \"THINGS\"", command.Sql, StringComparison.Ordinal);
        Assert.Null(read.Exception);
        Assert.Equal(LinqProtocol.Reader, Assert.Single(read.Commands).Kind);
    }

    /// <summary>
    /// A script builds its own way to the database (R11 A8): a context from the factory, its own options, a context of
    /// its own, a connection opened past EF. Refused before the run, nothing captured.
    /// </summary>
    [Theory]
    [InlineData("using var own = new FactoryContextFactory().CreateDbContext([]); return own.Things.ExecuteDelete();", "FactoryContextFactory")]
    [InlineData("var options = new DbContextOptionsBuilder<FactoryContext>().Options; return 0;", "DbContextOptionsBuilder")]
    [InlineData("FactoryContext own = new(null!); return 0;", "FactoryContext")]
    [InlineData("var connection = db.Database.GetDbConnection(); connection.Open(); return 0;", "DbConnection.Open")]
    public async Task A_script_that_builds_its_own_way_to_the_database_does_not_run(string code, string named)
    {
        var link = ModelHostTests.FakeEfModelLink("FactoryContext");
        await using var console = await ModelHostTests.Runner().StartConsoleAsync(link, BuildOutputLocator.Find(link), Ct);

        var result = await console.RunAsync(code, "", Ct);

        var refused = Assert.Single(result.Diagnostics, d => d.Id == "FERRET01");
        Assert.Equal("error", refused.Severity);
        Assert.Equal(LinqProtocol.CodeSection, refused.Section);
        Assert.Contains(named, refused.Message, StringComparison.Ordinal);
        Assert.Empty(result.Commands);
        Assert.Null(result.Exception);
    }

    /// <summary>
    /// A method of the project builds its own context – no check before the run sees inside it (R11 A8). The guard on EF's
    /// diagnostics stops its connection; without it the provider would try the unreachable port (an ORA error).
    /// </summary>
    [Fact]
    public async Task A_project_method_with_its_own_context_is_stopped_before_it_connects()
    {
        var link = ModelHostTests.FakeEfModelLink("FactoryContext");
        await using var console = await ModelHostTests.Runner().StartConsoleAsync(link, BuildOutputLocator.Find(link), Ct);

        var stopped = await console.RunAsync("return ThingCleanup.DeleteAll();", "", Ct);
        var own = await console.RunAsync("return db.Things.ExecuteDelete();", "", Ct);

        Assert.NotNull(stopped.Exception);
        Assert.Contains("FactoryContext", stopped.Exception, StringComparison.Ordinal);
        Assert.Contains("hat das angehalten", stopped.Exception, StringComparison.Ordinal);
        Assert.DoesNotContain("ORA-", stopped.Exception, StringComparison.Ordinal);
        Assert.Null(own.Exception);
        Assert.Single(own.Commands);
    }

    [Fact]
    public async Task A_context_that_configures_itself_is_refused_by_the_console_but_its_model_is_read()
    {
        var link = ModelHostTests.FakeEfModelLink("SelfConfiguredContext");

        var failure = await Assert.ThrowsAsync<ClrModelException>(() => ModelHostTests.Runner("en-US").StartConsoleAsync(link, BuildOutputLocator.Find(link), Ct));
        var model = await ModelHostTests.Runner().ReadModelAsync(link, BuildOutputLocator.Find(link), Ct);

        Assert.Equal(ModelHostErrorKind.ConsoleNeedsOptions, failure.Kind);
        Assert.Contains("SelfConfiguredContext", failure.Message, StringComparison.Ordinal);
        Assert.Equal("parameterless", model.Model?.CreatedBy);
    }

    [Fact]
    public async Task The_model_of_a_factory_context_is_still_read_through_the_factory()
    {
        var link = ModelHostTests.FakeEfModelLink("FactoryContext");

        var model = await ModelHostTests.Runner().ReadModelAsync(link, BuildOutputLocator.Find(link), Ct);

        Assert.Equal("factory", model.Model?.CreatedBy);
    }
}
