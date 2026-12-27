using Microsoft.EntityFrameworkCore;

// --scenario callers (WP-45): statements sent from places the test knows. Each query is tagged with its name, and the line
// that sends it carries the same name in a comment "// @name"; AppTraceSourceTests reads this file and compares.
internal sealed class Callers(Action<DbContextOptionsBuilder> configure)
{
    public async Task RunAsync(bool compiledBefore)
    {
        if (!compiledBefore)
        {
            Late(); // compiled only now, after the trace attached
        }

        Sync();
        LazyInLambda();
        await AfterAwaitAsync();
        await ExportAsync();
        for (var i = 0; i < 2; i++)
        {
            await PrintAsync();
        }

        await SplitInTransactionAsync();
        await SaveAsync();
        await Task.Run(OnThePoolAsync);
    }

    private void Late()
    {
        using var db = new AuditedContext(configure);
        _ = db.Auftraege.TagWith("late").Count(); // @late
    }

    private void Sync()
    {
        using var db = new AuditedContext(configure);
        _ = db.Auftraege.TagWith("sync").Where(a => a.Id > 1).ToList(); // @sync
    }

    private void LazyInLambda()
    {
        using var db = new AuditedContext(configure);
        var orders = db.Auftraege.TagWith("orders").ToList(); // @orders
        _ = orders.Sum(o => o.Positionen.Count); // @lazy
    }

    /// <summary>Resumed after a real await: only this method is left on the stack.</summary>
    private async Task AfterAwaitAsync()
    {
        await using var db = new AuditedContext(configure);
        await Task.Yield(); // always resumes anew; a delay of 1 ms may be over before it is awaited
        _ = await db.Auftraege.TagWith("await1").ToListAsync(); // @await1
        _ = await db.Positionen.TagWith("await2").CountAsync(); // @await2
    }

    private async Task ExportAsync()
    {
        await using var db = new AuditedContext(configure);
        _ = await new Repository<Position>(db).LoadAsync(); // @export
    }

    private async Task PrintAsync()
    {
        await using var db = new AuditedContext(configure);
        _ = await new Repository<Position>(db).LoadAsync(); // @print
    }

    /// <summary>The connection is open already, and the second query follows the first without a caller on its stack.</summary>
    private async Task SplitInTransactionAsync()
    {
        await using var db = new AuditedContext(configure);
        await using var transaction = await db.Database.BeginTransactionAsync();
        _ = await db.Auftraege.TagWith("split").Include(a => a.Positionen).AsSplitQuery().ToListAsync(); // @split
        await transaction.CommitAsync();
    }

    private async Task SaveAsync()
    {
        await using var db = new AuditedContext(configure);
        db.Positionen.Add(new Position { Artikel = "Neu", Menge = 1, AuftragId = 1 });
        await db.SaveChangesAsync(); // @save
    }

    private async Task OnThePoolAsync()
    {
        await using var db = new AuditedContext(configure);
        _ = await db.Auftraege.TagWith("pool").AnyAsync(); // @pool
    }
}

internal sealed class Repository<T>(ShopContext db)
    where T : class
{
    public async Task<List<T>> LoadAsync() => await db.Set<T>().TagWith("repository").ToListAsync(); // @repository
}

/// <summary>An override every save goes through: not the place to show.</summary>
internal sealed class AuditedContext(Action<DbContextOptionsBuilder> provider) : ShopContext(provider)
{
    public override async Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default) =>
        await base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
}
