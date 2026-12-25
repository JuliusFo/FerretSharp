using FerretSharp.SampleModel.Data;
using FerretSharp.SampleModel.Entities;
using Microsoft.EntityFrameworkCore;

namespace FerretSharp.SampleModel.Services;

public sealed class AuftragService(AppDbContext db)
{
    public Task<List<Auftrag>> OffeneAsync(int anzahl, CancellationToken cancellationToken) =>
        db.Auftraege
            .Where(a => a.Status == AuftragStatus.Offen)
            .OrderBy(a => a.AuftragId)
            .Take(anzahl)
            .ToListAsync(cancellationToken);

    /// <summary>With lazy loading one query per order (N+1) – on purpose, for "App statements".</summary>
    public decimal Gesamtmenge(IEnumerable<Auftrag> auftraege) =>
        auftraege.Sum(a => a.Positionen.Sum(p => p.Menge ?? 0));

    /// <summary>The same in one query.</summary>
    public Task<decimal> GesamtmengeAsync(IReadOnlyCollection<int> auftragIds, CancellationToken cancellationToken) =>
        db.AuftragPositionen
            .Where(p => auftragIds.Contains(p.AuftragId))
            .SumAsync(p => p.Menge ?? 0, cancellationToken);

    /// <summary>Over a navigation without a foreign key in the database (AUFTRAG.BEARBEITER_ID).</summary>
    public Task<List<string>> BearbeiterAsync(int kundeId, CancellationToken cancellationToken) =>
        db.Auftraege
            .Where(a => a.KundeId == kundeId && a.Bearbeiter != null)
            .Select(a => a.Bearbeiter!.Bezeichnung)
            .Distinct()
            .ToListAsync(cancellationToken);

    /// <summary>Raw SQL with LINQ on top.</summary>
    public Task<int> OhneBearbeiterAsync(CancellationToken cancellationToken) =>
        db.Auftraege
            .FromSqlRaw("SELECT * FROM AUFTRAG WHERE BEARBEITER_ID IS NULL")
            .CountAsync(a => a.Status != AuftragStatus.Storniert, cancellationToken);

    /// <summary>Loads, sets a property and saves: a setter as the write, <c>SaveChanges</c> as the origin.</summary>
    public async Task<bool> NotizSetzenAsync(int auftragId, string? notiz, CancellationToken cancellationToken)
    {
        if (await db.Auftraege.FirstOrDefaultAsync(a => a.AuftragId == auftragId, cancellationToken) is not { } auftrag)
        {
            return false;
        }

        auftrag.Notiz = notiz;
        await db.SaveChangesAsync(cancellationToken);
        return true;
    }
}
