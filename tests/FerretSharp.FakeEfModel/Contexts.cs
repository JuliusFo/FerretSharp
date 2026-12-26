using System.Data;
using System.Data.Common;
using System.Diagnostics.CodeAnalysis;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using Oracle.ManagedDataAccess.Client;

namespace FerretSharp.FakeEfModel;

public sealed class Thing
{
    public int Id { get; set; }

    public string Name { get; set; } = "";
}

/// <summary>An enum inside its class and required members (deep review 3.84.0 code-write, GD14, GD19).</summary>
public sealed class Parcel
{
    public enum Size
    {
        Small,
        Large,
    }

    public int Id { get; set; }

    public required string Label { get; set; }

    public Size ParcelSize { get; set; }

    public required Thing Content { get; set; }

    public bool Fragile { get; set; }

    public bool Insured { get; set; }

    public bool Heavy { get; set; }

    /// <summary>A class around a converter nobody outside can name.</summary>
    private static class Inner
    {
        public sealed class YesNo() : ValueConverter<bool, string>(b => b ? "Y" : "N", s => s == "Y");
    }

    public static ValueConverter Unreachable => new Inner.YesNo();

    /// <summary>A converter inside its class.</summary>
    public sealed class YesNo() : ValueConverter<bool, string>(b => b ? "Y" : "N", s => s == "Y");
}

/// <summary>A class no object can be created of, over one table with its derived class.</summary>
public abstract class Carrier
{
    public int Id { get; set; }
}

public sealed class Ship : Carrier
{
    public int Decks { get; set; }
}

/// <summary>Split over two views.</summary>
public sealed class Reading
{
    public int Id { get; set; }

    public int Weight { get; set; }

    public string? Remark { get; set; }
}

public class ParcelContext(DbContextOptions<ParcelContext> options) : DbContext(options)
{
    public DbSet<Parcel> Parcels => Set<Parcel>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Parcel>().Property(p => p.Fragile).HasConversion<Parcel.YesNo>();
        modelBuilder.Entity<Parcel>().Property(p => p.Insured).HasConversion(new BoolToStringConverter("N", "Y"));
        modelBuilder.Entity<Parcel>().Property(p => p.Heavy).HasConversion(Parcel.Unreachable);
        modelBuilder.Entity<Carrier>();
        modelBuilder.Entity<Ship>();
        modelBuilder.Entity<Reading>().ToView("V_READING").SplitToView("V_READING_REMARK", v => v.Property(r => r.Remark));
    }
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

public class Vehicle
{
    public int Id { get; set; }

    public string Kind { get; set; } = "";

    public int Tenant { get; set; }

    public string Site { get; set; } = "";

    public int Version { get; set; }

    public int OwnerId { get; set; }

    public Thing? Owner { get; set; }

    public string Colour { get; set; } = "";

    public List<Thing> Extras { get; set; } = [];
}

public class Truck : Vehicle
{
    public int Load { get; set; }
}

/// <summary>Columns EF Core reads itself (deep review 3.84.0 clr-model, MD3): token, discriminator, query filter.</summary>
public class FilteredContext(DbContextOptions<FilteredContext> options) : DbContext(options)
{
    private readonly int _tenant = 1;

    public DbSet<Vehicle> Vehicles => Set<Vehicle>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Vehicle>(e =>
        {
            e.HasDiscriminator(v => v.Kind).HasValue<Vehicle>("V").HasValue<Truck>("T");
            e.Property(v => v.Version).IsConcurrencyToken();
            e.HasMany(v => v.Extras).WithMany().UsingEntity("VehicleExtra");
            e.HasQueryFilter(v => v.Tenant == _tenant && EF.Property<string>(v, "Site") != "" && v.Owner!.Name != "");
        });
    }
}

/// <summary>Configures itself in <c>OnConfiguring</c>; there is no constructor taking options.</summary>
public class SelfConfiguredContext : DbContext
{
    public DbSet<Thing> Things => Set<Thing>();

    protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder) => optionsBuilder.UseOracle(Unreachable.ConnectionString);

    protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.Entity<Thing>().ToTable("THINGS");
}

/// <summary>
/// What a model can hold beside plain entities, for the export (deep review 3.84.0 clr-model, MD10, MD11, MD15): columns no
/// property of the entity shows, entities whose CLR type says nothing, a conversion given by its target type.
/// </summary>
public class ShapesContext(DbContextOptions<ShapesContext> options) : DbContext(options)
{
    public DbSet<Article> Articles => Set<Article>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Article>(e =>
        {
            e.ToTable("ARTICLE");
            e.SplitToTable("ARTICLE_TEXT", t =>
            {
                t.Property(a => a.Id).HasColumnName("ARTICLE_ID");
                t.Property(a => a.Description);
            });
            e.Property(a => a.Id).HasColumnName("ID");
            e.Property(a => a.Description).HasColumnName("DESCRIPTION");
            e.ComplexProperty(a => a.Size, s =>
            {
                s.Property(p => p.Width).HasColumnName("SIZE_WIDTH");
                s.ComplexProperty(p => p.Unit).Property(u => u.Code).HasColumnName("SIZE_UNIT");
            });
            e.Property<string?>("_note");
            e.Property(a => a.Locked).HasConversion<string>();
            e.Property(a => a.Sold).HasConversion<int>();
            e.OwnsOne(a => a.Extra, o => o.ToJson("EXTRA"));
            e.HasMany(a => a.Tags).WithMany(t => t.Articles).UsingEntity(j => j.ToTable("ARTICLE_TAG"));
        });
        modelBuilder.Entity<Entry<int>>().ToTable("ENTRY");
        modelBuilder.Entity<Audit<int>.Line>().ToTable("AUDIT_LINE");
        modelBuilder.Entity<Audit<int>.Change<string>>().ToTable("AUDIT_CHANGE");
    }
}

public sealed class Article
{
    private string? _note;

    public int Id { get; set; }

    public string? Description { get; set; }

    public bool Locked { get; set; }

    public bool Sold { get; set; }

    public bool Plain { get; set; }

    public Dimensions Size { get; set; } = new();

    public Extra Extra { get; set; } = new();

    public List<Tag> Tags { get; } = [];

    public void Remember(string? note) => _note = note ?? _note;
}

public sealed class Dimensions
{
    public int Width { get; set; }

    public Unit Unit { get; set; } = new();
}

public sealed class Unit
{
    public string Code { get; set; } = "";
}

public sealed class Extra
{
    public string? Note { get; set; }
}

public sealed class Tag
{
    public int Id { get; set; }

    public List<Article> Articles { get; } = [];
}

public sealed class Entry<T>
{
    public int Id { get; set; }

    public T Value { get; set; } = default!;
}

/// <summary>Entities inside a generic class: generic types whose name may say nothing of it (code review of R21, 2).</summary>
public static class Audit<TKey>
{
    public sealed class Line
    {
        public int Id { get; set; }

        public TKey Key { get; set; } = default!;
    }

    public sealed class Change<TValue>
    {
        public int Id { get; set; }

        public TKey Key { get; set; } = default!;

        public TValue Value { get; set; } = default!;
    }
}

/// <summary>
/// Reaches for the project's database while its model is read (deep review 3.84.0 clr-model, MG-2), as project code does it: in the
/// constructor or with a context of its own in <c>OnModelCreating</c>. Created by its factory with a connection string of its own.
/// </summary>
public abstract class TouchingContext : DbContext
{
    protected TouchingContext(DbContextOptions options) : base(options)
    {
    }

    public DbSet<Thing> Things => Set<Thing>();

    protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.Entity<Thing>().ToTable("THINGS");

    protected static DbContextOptions<T> Options<T>() where T : DbContext => new DbContextOptionsBuilder<T>().UseOracle(Unreachable.ConnectionString).Options;
}

public sealed class TouchingInConstructor : TouchingContext, IDesignTimeDbContextFactory<TouchingInConstructor>
{
    public TouchingInConstructor() : base(Options<TouchingInConstructor>())
    {
    }

    private TouchingInConstructor(DbContextOptions options) : base(options) => Database.ExecuteSqlRaw("DELETE FROM THINGS");

    public TouchingInConstructor CreateDbContext(string[] args) => new(Options<TouchingInConstructor>());
}

public sealed class TouchingThroughAnother : TouchingContext, IDesignTimeDbContextFactory<TouchingThroughAnother>
{
    public TouchingThroughAnother() : base(Options<TouchingThroughAnother>())
    {
    }

    public TouchingThroughAnother CreateDbContext(string[] args) => new();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        try
        {
            ThingCleanup.DeleteAll();
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException("Settings not read.", ex); // the reason only inside
        }

        base.OnModelCreating(modelBuilder);
    }
}

/// <summary>On a thread of its own, where nobody catches it.</summary>
public sealed class TouchingOnAThread : TouchingContext, IDesignTimeDbContextFactory<TouchingOnAThread>
{
    public TouchingOnAThread() : base(Options<TouchingOnAThread>())
    {
    }

    public TouchingOnAThread CreateDbContext(string[] args)
    {
        var thread = new Thread(() => ThingCleanup.DeleteAll()); // not in OnModelCreating: EF builds one model at a time
        thread.Start();
        thread.Join();
        return new();
    }
}

/// <summary>Asks whether the database is there and goes on without; the model then fails at something else.</summary>
public sealed class TouchingThenFailing : TouchingContext, IDesignTimeDbContextFactory<TouchingThenFailing>
{
    public TouchingThenFailing() : base(Options<TouchingThenFailing>())
    {
    }

    public TouchingThenFailing CreateDbContext(string[] args) => new();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        using var other = new FactoryContextFactory().CreateDbContext([]);
        if (!other.Database.CanConnect())
        {
            modelBuilder.Entity<Dimensions>(); // no key
        }
    }
}

/// <summary>In a converter, which the export runs for the values of a <c>bool</c>.</summary>
public sealed class TouchingInConverter : TouchingContext, IDesignTimeDbContextFactory<TouchingInConverter>
{
    public TouchingInConverter() : base(Options<TouchingInConverter>())
    {
    }

    public TouchingInConverter CreateDbContext(string[] args) => new();

    protected override void OnModelCreating(ModelBuilder modelBuilder) =>
        modelBuilder.Entity<Flag>().Property(f => f.On).HasConversion(on => Write(on), text => text == "J");

    private static string Write(bool on) => ThingCleanup.DeleteAll() == 0 && on ? "J" : "N";

    public sealed class Flag
    {
        public int Id { get; set; }

        public bool On { get; set; }
    }
}

/// <summary>Does without the database if it is not there, as such code usually does.</summary>
public sealed class TouchingWithCare : TouchingContext, IDesignTimeDbContextFactory<TouchingWithCare>
{
    public TouchingWithCare() : base(Options<TouchingWithCare>())
    {
    }

    public TouchingWithCare CreateDbContext(string[] args) => new();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        try
        {
            ThingCleanup.DeleteAll();
        }
        catch (DbException)
        {
            modelBuilder.Entity<Thing>().ToTable("WITHOUT_DATABASE");
        }
    }
}
