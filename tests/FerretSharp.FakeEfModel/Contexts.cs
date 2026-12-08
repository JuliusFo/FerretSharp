using System.Data;
using System.Data.Common;
using System.Diagnostics.CodeAnalysis;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Oracle.ManagedDataAccess.Client;

namespace FerretSharp.FakeEfModel;

public sealed class Thing
{
    public int Id { get; set; }

    public string Name { get; set; } = "";
}

/// <summary>Nothing listens there: a command that reaches it fails at once instead of waiting.</summary>
internal static class Unreachable
{
    public const string ConnectionString = "Data Source=127.0.0.1:9/NOWHERE;User Id=nobody;Password=none;Connection Timeout=3";
}

/// <summary>Created through its design-time factory, which configures the provider and the connection string.</summary>
public class FactoryContext(DbContextOptions<FactoryContext> options) : DbContext(options)
{
    public DbSet<Thing> Things => Set<Thing>();

    protected override void OnModelCreating(ModelBuilder modelBuilder) =>
        modelBuilder.Entity<Thing>(e =>
        {
            e.ToTable("THINGS");
            e.Property(t => t.Id).HasColumnName("ID");
            e.Property(t => t.Name).HasColumnName("NAME");
        });
}

public sealed class FactoryContextFactory : IDesignTimeDbContextFactory<FactoryContext>
{
    public FactoryContext CreateDbContext(string[] args) =>
        new(new DbContextOptionsBuilder<FactoryContext>().UseOracle(Unreachable.ConnectionString).Options);
}

/// <summary>A method of the project that builds its own context, as project code often does (R11 A8).</summary>
public static class ThingCleanup
{
    public static int DeleteAll()
    {
        using var context = new FactoryContextFactory().CreateDbContext([]);
        return context.Things.ExecuteDelete();
    }
}

/// <summary>
/// Takes the connection of a context inside a method of the project, as an extension of Dapper would before opening it
/// (code review R11 #1): no check before the run sees inside, and EF's diagnostics do not see a connection opened past EF.
/// </summary>
public static class ConnectionPeek
{
    public static string ConnectionStringOf(this DbContext context) => context.Database.GetDbConnection().ConnectionString;

    /// <summary>What the options hold – a method of the project could build its own connection from it (code review R11 #6).</summary>
    public static string OptionsConnectionStringOf(this DbContext context) =>
        context.GetService<IDbContextOptions>().Extensions.OfType<RelationalOptionsExtension>().Single().ConnectionString ?? "(none)";
}

/// <summary>
/// Its factory hands over a connection object the project shares (code review R11 #7): the console must not write onto
/// it – open, it would throw – but drop it from the options.
/// </summary>
public class SharedConnectionContext(DbContextOptions<SharedConnectionContext> options) : DbContext(options)
{
    public DbSet<Thing> Things => Set<Thing>();

    protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.Entity<Thing>().ToTable("THINGS");
}

public sealed class SharedConnectionContextFactory : IDesignTimeDbContextFactory<SharedConnectionContext>
{
    private static readonly OracleConnection Shared = new(Unreachable.ConnectionString);

    /// <summary>The shared object's connection string, as text – a script may not hold the connection itself.</summary>
    public static string SharedConnectionString => Shared.ConnectionString;

    public SharedConnectionContext CreateDbContext(string[] args) =>
        new(new DbContextOptionsBuilder<SharedConnectionContext>().UseOracle(Shared).Options);
}

/// <summary>
/// Takes the console's options but sets a connection of its own in <c>OnConfiguring</c>, already open (code review R11
/// #10). It cannot be opened against <see cref="Unreachable"/>, so it only says it is open – the console must refuse
/// before it would point it elsewhere.
/// </summary>
public class OwnOpenConnectionContext(DbContextOptions<OwnOpenConnectionContext> options) : DbContext(options)
{
    public DbSet<Thing> Things => Set<Thing>();

    protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder) => optionsBuilder.UseOracle(new OpenConnection());

    protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.Entity<Thing>().ToTable("THINGS");

    private sealed class OpenConnection : DbConnection
    {
        private readonly string _connectionString = Unreachable.ConnectionString;

        /// <summary>Like any ADO.NET connection: an open one does not take a new string.</summary>
        [AllowNull]
        public override string ConnectionString
        {
            get => _connectionString;
            set => throw new InvalidOperationException("The connection is open.");
        }

        public override string Database => "NOWHERE";

        public override string DataSource => "NOWHERE";

        public override string ServerVersion => "19.0";

        public override ConnectionState State => ConnectionState.Open;

        public override void ChangeDatabase(string databaseName) => throw new NotSupportedException();

        public override void Close() => throw new NotSupportedException();

        public override void Open() => throw new NotSupportedException();

        protected override DbTransaction BeginDbTransaction(IsolationLevel isolationLevel) => throw new NotSupportedException();

        protected override DbCommand CreateDbCommand() => throw new NotSupportedException();
    }
}

/// <summary>
/// Takes the console's options but sets a closed connection object of its own in <c>OnConfiguring</c> (code review R11
/// #10): the options then keep the placeholder while the object holds the project's string.
/// </summary>
public class OwnClosedConnectionContext(DbContextOptions<OwnClosedConnectionContext> options) : DbContext(options)
{
    public DbSet<Thing> Things => Set<Thing>();

    protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder) =>
        optionsBuilder.UseOracle(new OracleConnection(Unreachable.ConnectionString));

    protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.Entity<Thing>().ToTable("THINGS");
}

/// <summary>Configures itself in <c>OnConfiguring</c>; there is no constructor taking options.</summary>
public class SelfConfiguredContext : DbContext
{
    public DbSet<Thing> Things => Set<Thing>();

    protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder) => optionsBuilder.UseOracle(Unreachable.ConnectionString);

    protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.Entity<Thing>().ToTable("THINGS");
}
