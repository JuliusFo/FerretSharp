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
    [InlineData("return db.Things.Where(t => t.Id > 1).CreateDbCommand().ExecuteNonQuery();", "DbCommand.ExecuteNonQuery")] // deep review 3.83.0 SQL run, C14
    // A connection as a value: an extension method (Dapper's Execute) would open it past EF (code review R11 #1).
    [InlineData("return db.Database.GetDbConnection().State.ToString();", "DbConnection")]
    [InlineData("System.Data.IDbConnection connection = db.Database.GetDbConnection(); return 0;", "DbConnection")]
    // Code the check would not see.
    [InlineData("#load \"other.csx\"\nreturn 0;", "#load")]
    [InlineData("#r \"Other.dll\"\nreturn 0;", "#r")]
    public async Task A_script_that_builds_its_own_way_to_the_database_does_not_run(string code, string named)
    {
        var link = ModelHostTests.FakeEfModelLink("FactoryContext");
        await using var console = await ModelHostTests.Runner().StartConsoleAsync(link, BuildOutputLocator.Find(link), Ct);

        var result = await console.RunAsync(code, "", Ct);

        var refused = result.Diagnostics.Where(d => d.Id == "FERRET01").ToList();
        Assert.Contains(refused, d => d.Message.Contains(named, StringComparison.Ordinal));
        Assert.All(refused, d =>
        {
            Assert.Equal("error", d.Severity);
            Assert.Equal(LinqProtocol.CodeSection, d.Section);
        });
        Assert.Empty(result.Commands);
        Assert.Null(result.Exception);
    }

    /// <summary>
    /// The factory brings the project's connection string or a connection object; a method of the project takes the
    /// console's connection as Dapper's extensions do (code review R11 #1), or builds one from the options (#6). Both carry
    /// the placeholder, so nothing reaches a database – and a connection object the project shares is left as it was (#7).
    /// </summary>
    [Theory]
    [InlineData("FactoryContext", "ConnectionStringOf")]
    [InlineData("FactoryContext", "OptionsConnectionStringOf")]
    [InlineData("SharedConnectionContext", "ConnectionStringOf")]
    [InlineData("SharedConnectionContext", "OptionsConnectionStringOf")]
    public async Task The_console_s_connection_points_nowhere_also_when_a_factory_brings_a_real_one(string context, string peek)
    {
        var link = ModelHostTests.FakeEfModelLink(context);
        await using var console = await ModelHostTests.Runner().StartConsoleAsync(link, BuildOutputLocator.Find(link), Ct);

        var result = await console.RunAsync($"throw new InvalidOperationException(db.{peek}());", "", Ct);
        var shared = await console.RunAsync("throw new InvalidOperationException(SharedConnectionContextFactory.SharedConnectionString);", "", Ct);
        var own = await console.RunAsync("return db.Things.ExecuteDelete();", "", Ct);

        Assert.NotNull(result.Exception);
        Assert.Contains("ferretsharp-model-only", result.Exception, StringComparison.Ordinal);
        Assert.DoesNotContain("NOWHERE", result.Exception, StringComparison.Ordinal);
        Assert.Contains("NOWHERE", shared.Exception, StringComparison.Ordinal);
        Assert.Null(own.Exception);
        Assert.Single(own.Commands);
    }

    /// <summary>
    /// A command as a value only shows the SQL – running it stays refused (code review R11 #8): EF's
    /// <c>CreateDbCommand</c> is how a script reads the statement with its parameters.
    /// </summary>
    [Fact]
    public async Task A_script_may_read_the_command_ef_would_send()
    {
        var link = ModelHostTests.FakeEfModelLink("FactoryContext");
        await using var console = await ModelHostTests.Runner().StartConsoleAsync(link, BuildOutputLocator.Find(link), Ct);

        var result = await console.RunAsync("return db.Things.Where(t => t.Id > 1).CreateDbCommand().CommandText;", "", Ct);

        Assert.DoesNotContain(result.Diagnostics, d => d.Id == "FERRET01");
        Assert.Null(result.Exception);
        Assert.Empty(result.Commands);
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

    /// <summary>
    /// A context that sets a connection object of its own in <c>OnConfiguring</c> keeps the interceptors and the
    /// placeholder in its options, but the object holds the project's string (code review R11 #10). EF writes the
    /// placeholder onto it while it sets the context up: closed, the console's connection then points nowhere; open, it does
    /// not take it – refused with a message naming the cause. The stand-in throws as an open ADO.NET connection does.
    /// </summary>
    [Fact]
    public async Task A_context_with_an_open_connection_of_its_own_is_refused_by_the_console()
    {
        var link = ModelHostTests.FakeEfModelLink("OwnOpenConnectionContext");

        var failure = await Assert.ThrowsAsync<ClrModelException>(() => ModelHostTests.Runner().StartConsoleAsync(link, BuildOutputLocator.Find(link), Ct));

        Assert.Equal(ModelHostErrorKind.ConsoleNeedsOptions, failure.Kind);
        Assert.Contains("OwnOpenConnectionContext ließ sich für die LINQ-Konsole nicht einrichten: The connection is open.", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_context_with_a_closed_connection_of_its_own_gets_the_placeholder()
    {
        var link = ModelHostTests.FakeEfModelLink("OwnClosedConnectionContext");
        await using var console = await ModelHostTests.Runner().StartConsoleAsync(link, BuildOutputLocator.Find(link), Ct);

        var result = await console.RunAsync("throw new InvalidOperationException(db.ConnectionStringOf());", "", Ct);

        Assert.NotNull(result.Exception);
        Assert.Contains("ferretsharp-model-only", result.Exception, StringComparison.Ordinal);
        Assert.DoesNotContain("NOWHERE", result.Exception, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_model_of_a_factory_context_is_still_read_through_the_factory()
    {
        var link = ModelHostTests.FakeEfModelLink("FactoryContext");

        var model = await ModelHostTests.Runner().ReadModelAsync(link, BuildOutputLocator.Find(link), Ct);

        Assert.Equal("factory", model.Model?.CreatedBy);
    }
}
