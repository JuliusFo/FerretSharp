// A stand-in for a user's app (WP-33): EF Core 8 with lazy-loading proxies and no diagnostics code. The integration tests
// start it, attach to it from outside and compare what they read with the workload below.
//
//   --provider sqlite|oracle   SQLite file (--db <path>) or Oracle (connection string in FAKE_EF_CONNECTION: never on the
//                              command line, a trace reads that)
//   --rounds <n>               rounds of the workload (default 3)
//   --loop <ms>                no protocol: a round every <ms> until the process is ended (for trying the page by hand)
//   --scenario shapes          instead of the rounds: one query of each shape, and a lazy load that runs no query
//   --scenario missing         instead of the rounds: statements too long for an event of EventPipe, and one cancelled
//                              (with Oracle: while it runs, once by its token and once by the command timeout)
//   --scenario callers         instead of the rounds: statements from known lines (Callers.cs), run once before "ready" too, so
//                              most of their methods are compiled before a trace attaches
//   anything else              ignored (e.g. -environment=…, which the trace reads)
//
// Protocol on stdin/stdout: prints "ready" once the tables are there; "warm" runs a marker query (text with 'warm-up')
// every 50 ms until the next line; "go" runs the rounds, then it prints "done", and
// ends at "exit" or when stdin closes.
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;

var provider = Option("--provider") ?? "sqlite";
var rounds = int.Parse(Option("--rounds") ?? "3", System.Globalization.CultureInfo.InvariantCulture);
Action<DbContextOptionsBuilder> configure = provider == "oracle"
    ? o => o.UseOracle(Environment.GetEnvironmentVariable("FAKE_EF_CONNECTION"))
    : o => o.UseSqlite($"Data Source={Option("--db") ?? Path.Combine(Path.GetTempPath(), $"fake-ef-{Environment.ProcessId}.db")}");

using (var setup = new ShopContext(configure))
{
    foreach (var table in new[] { "TR_POSITION", "TR_AUFTRAG" })
    {
        try
        {
            setup.Database.ExecuteSqlRaw("DROP TABLE \"" + table + "\"");
        }
        catch (Exception)
        {
            // not there yet
        }
    }

    setup.GetService<IRelationalDatabaseCreator>().CreateTables();
    for (var i = 1; i <= 12; i++) // 12 orders: their lazy loads in one context are an N+1 (10 or more within 2 s)
    {
        var order = new Auftrag { Nummer = $"A-{i}" };
        for (var p = 1; p <= 3; p++)
        {
            order.Positionen.Add(new Position { Artikel = $"Artikel {i}.{p}", Menge = p });
        }

        setup.Auftraege.Add(order);
    }

    setup.SaveChanges();
}

var callers = Option("--scenario") == "callers" ? new Callers(configure) : null;
if (callers is not null)
{
    await callers.RunAsync(compiledBefore: true);
}

Console.WriteLine("ready");
var loop = Option("--loop") is { } every ? TimeSpan.FromMilliseconds(int.Parse(every, System.Globalization.CultureInfo.InvariantCulture)) : (TimeSpan?)null;
if (loop is null)
{
    var command = Console.ReadLine();
    if (command == "warm")
    {
        // A marker query every 50 ms until "go": the trace sees it once its session is live, then the test lets the
        // workload run – no fixed wait for the session (review of WP-33).
        using var warming = new CancellationTokenSource();
        var warm = Task.Run(() =>
        {
            using var db = new ShopContext(configure);
            while (!warming.IsCancellationRequested)
            {
                _ = db.Auftraege.Count(a => a.Nummer == "warm-up");
                Thread.Sleep(50);
            }
        });
        command = Console.ReadLine();
        warming.Cancel();
        warm.Wait();
    }

    if (command != "go")
    {
        return;
    }
}

if (callers is not null)
{
    await callers.RunAsync(compiledBefore: false);
    while (loop is { } wait)
    {
        await Task.Delay(wait);
        await callers.RunAsync(compiledBefore: true);
    }

    Console.WriteLine("done");
    while (Console.ReadLine() is { } callersLine && callersLine != "exit")
    {
    }

    return;
}

if (Option("--scenario") == "shapes")
{
    // One of each query shape, every one in a context of its own, for the row counts (WP-33 review). Then a lazy load of a
    // reference whose foreign key is NULL – EF raises NavigationLazyLoading but runs no query – before a SaveChanges.
    using (var db = new ShopContext(configure))
    {
        _ = db.Auftraege.OrderBy(a => a.Id).First();
    }

    using (var db = new ShopContext(configure))
    {
        _ = db.Auftraege.OrderBy(a => a.Id).Take(5).ToList();
    }

    using (var db = new ShopContext(configure))
    {
        _ = db.Auftraege.Single(a => a.Id == 1);
    }

    using (var db = new ShopContext(configure))
    {
        _ = db.Auftraege.Count();
    }

    using (var db = new ShopContext(configure))
    {
        var position = db.Positionen.OrderBy(p => p.Id).First();
        _ = position.Auftrag!.Nummer; // lazy load of a reference
    }

    using (var db = new ShopContext(configure))
    {
        var position = db.Positionen.OrderBy(p => p.Id).First();
        _ = position.Ersatz; // FK is NULL: the event comes, no query does
        position.Menge++;
        db.SaveChanges();
    }

    Console.WriteLine("done");
    while (Console.ReadLine() is { } shapesLine && shapesLine != "exit")
    {
    }

    return;
}

if (Option("--scenario") == "missing")
{
    // The runtime drops an event beyond 64 KB, that is a text from about 32,000 characters: a query with another statement
    // after it, then a raw statement as the last one of its context.
    var padding = "/* " + new string('x', 40_000) + " */";
    using (var db = new ShopContext(configure))
    {
        _ = db.Auftraege.FromSqlRaw("SELECT * FROM \"TR_AUFTRAG\" " + padding).ToList();
        _ = db.Auftraege.Count();
    }

    using (var db = new ShopContext(configure))
    {
        db.Database.ExecuteSqlRaw("UPDATE \"TR_POSITION\" SET \"MENGE\" = \"MENGE\" " + padding);
    }

    if (provider == "oracle")
    {
        // 36 rows to the sixth: runs until it is cancelled.
        var endless = Endless();
        using var db = new ShopContext(configure);
        using var cancelled = new CancellationTokenSource(TimeSpan.FromMilliseconds(500));
        try
        {
            _ = await db.Auftraege.FromSqlRaw(endless).ToListAsync(cancelled.Token);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"by its token: {ex.GetType().Name} {ex.Message.ReplaceLineEndings(" ")}");
        }

        db.Database.SetCommandTimeout(1);
        try
        {
            _ = db.Auftraege.FromSqlRaw(endless).ToList();
        }
        catch (Exception ex)
        {
            Console.WriteLine($"by its timeout: {ex.GetType().Name} {ex.Message.ReplaceLineEndings(" ")}");
        }

        static string Endless() => "SELECT * FROM \"TR_AUFTRAG\" WHERE (SELECT SUM(MOD(p1.\"ID\" * p2.\"ID\" + p3.\"ID\" * p4.\"ID\", 7) * p5.\"ID\" * p6.\"ID\") FROM "
            + string.Join(", ", Enumerable.Range(1, 6).Select(i => $"\"TR_POSITION\" p{i}")) + ") = -1";
    }
    else
    {
        using var db = new ShopContext(configure);
        using var cancelled = new CancellationTokenSource();
        await db.Database.OpenConnectionAsync(); // else opening it ends before the command begins
        cancelled.Cancel();
        try
        {
            _ = await db.Positionen.OrderBy(p => p.Menge).ToListAsync(cancelled.Token);
        }
        catch (OperationCanceledException)
        {
        }
    }

    Console.WriteLine("done");
    while (Console.ReadLine() is { } missingLine && missingLine != "exit")
    {
    }

    return;
}

for (var round = 1; round <= rounds || loop is not null; round++)
{
    if (loop is { } pause && round > 1)
    {
        Thread.Sleep(pause); // --loop <ms>: no protocol, a round every <ms> until the process is ended (E2E)
    }

    using var db = new ShopContext(configure);

    // LINQ, then lazy loading per order (N+1)
    var orders = db.Auftraege.OrderBy(a => a.Id).ToList();
    _ = orders.Sum(o => o.Positionen.Count);

    // FromSql as it is and with LINQ on top, then a raw statement
    _ = db.Positionen.FromSqlRaw("SELECT * FROM \"TR_POSITION\" WHERE \"MENGE\" >= {0}", 3).ToList();
    _ = db.Positionen.FromSqlRaw("SELECT * FROM \"TR_POSITION\" WHERE \"MENGE\" >= {0}", 2).Count();
    db.Database.ExecuteSqlRaw("UPDATE \"TR_POSITION\" SET \"MENGE\" = \"MENGE\" WHERE \"ID\" = {0}", 1);

    // SaveChanges, ExecuteUpdate and ExecuteDelete
    orders[0].Positionen.Add(new Position { Artikel = $"Nachtrag {round}", Menge = 1 });
    db.SaveChanges();
    db.Positionen.Where(p => p.Artikel.StartsWith("Nachtrag")).ExecuteUpdate(s => s.SetProperty(p => p.Menge, p => p.Menge + 1));
    db.Positionen.Where(p => p.Menge < 0).ExecuteDelete();
}

Console.WriteLine("done");
while (Console.ReadLine() is { } line && line != "exit")
{
}

string? Option(string name) => Array.IndexOf(args, name) is var i and >= 0 && i + 1 < args.Length ? args[i + 1] : null;

internal class ShopContext(Action<DbContextOptionsBuilder> provider) : DbContext
{
    public DbSet<Auftrag> Auftraege => Set<Auftrag>();

    public DbSet<Position> Positionen => Set<Position>();

    protected override void OnConfiguring(DbContextOptionsBuilder options)
    {
        provider(options);
        options.UseLazyLoadingProxies();
    }

    protected override void OnModelCreating(ModelBuilder model)
    {
        model.Entity<Auftrag>(e =>
        {
            e.ToTable("TR_AUFTRAG");
            e.Property(a => a.Id).HasColumnName("ID");
            e.Property(a => a.Nummer).HasColumnName("NUMMER").HasMaxLength(20);
        });
        model.Entity<Position>(e =>
        {
            e.ToTable("TR_POSITION");
            e.Property(p => p.Id).HasColumnName("ID");
            e.Property(p => p.Artikel).HasColumnName("ARTIKEL").HasMaxLength(50);
            e.Property(p => p.Menge).HasColumnName("MENGE");
            e.Property(p => p.AuftragId).HasColumnName("AUFTRAG_ID");
            e.Property(p => p.ErsatzFuerId).HasColumnName("ERSATZ_FUER_ID");
            e.HasOne(p => p.Ersatz).WithMany().HasForeignKey(p => p.ErsatzFuerId);
        });
    }
}

public class Auftrag
{
    public int Id { get; set; }

    public string Nummer { get; set; } = "";

    public virtual ICollection<Position> Positionen { get; set; } = new List<Position>();
}

public class Position
{
    public int Id { get; set; }

    public string Artikel { get; set; } = "";

    public int Menge { get; set; }

    public int AuftragId { get; set; }

    public virtual Auftrag? Auftrag { get; set; }

    /// <summary>An optional reference that is always NULL: its lazy load runs no query.</summary>
    public int? ErsatzFuerId { get; set; }

    public virtual Position? Ersatz { get; set; }
}
