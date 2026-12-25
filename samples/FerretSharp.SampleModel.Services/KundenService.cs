using FerretSharp.SampleModel.Data;
using FerretSharp.SampleModel.Entities;
using Microsoft.EntityFrameworkCore;

namespace FerretSharp.SampleModel.Services;

public sealed record KundeZeile(int KundeId, string Name, decimal? Umsatz);

public sealed record UmsatzJeArt(Kundenart Kundenart, int Anzahl, decimal? Umsatz);

/// <summary>
/// Queries on customers. They all project: <see cref="Kunde.Email"/> has no column (drift), so loading a whole
/// <see cref="Kunde"/> ends in ORA-00904.
/// </summary>
public sealed class KundenService(AppDbContext db)
{
    /// <summary>Filters by KUNDEN.NAME, which has no index: marked in the usage view.</summary>
    public Task<List<KundeZeile>> SucheAsync(string anfang, CancellationToken cancellationToken) =>
        db.Kunden
            .Where(k => k.Name.StartsWith(anfang))
            .OrderBy(k => k.KundeId)
            .Take(20)
            .Select(k => new KundeZeile(k.KundeId, k.Name, k.Umsatz))
            .ToListAsync(cancellationToken);

    /// <summary>Filters by KUNDEN.KUERZEL, which has a unique index: not marked.</summary>
    public Task<string?> NameZuKuerzelAsync(string kuerzel, CancellationToken cancellationToken) =>
        db.Kunden.Where(k => k.Kuerzel == kuerzel).Select(k => k.Name).FirstOrDefaultAsync(cancellationToken);

    /// <summary>A relationship filter and a converted enum in one query.</summary>
    public Task<int> MitOffenenAuftraegenAsync(CancellationToken cancellationToken) =>
        db.Kunden.CountAsync(k => k.Auftraege.Any(a => a.Status == AuftragStatus.Offen), cancellationToken);

    /// <summary>The bool converter (J/N) as a filter, grouped by an enum stored as a number.</summary>
    public Task<List<UmsatzJeArt>> UmsatzJeArtAsync(CancellationToken cancellationToken) =>
        db.Kunden
            .Where(k => !k.Gesperrt)
            .GroupBy(k => k.Kundenart)
            .Select(g => new UmsatzJeArt(g.Key, g.Count(), g.Sum(k => k.Umsatz)))
            .ToListAsync(cancellationToken);

    /// <summary>Writes without loading: <c>ExecuteUpdate</c> counts as a write of Gesperrt.</summary>
    public Task<int> SperrenAsync(int kundeId, bool gesperrt, CancellationToken cancellationToken) =>
        db.Kunden
            .Where(k => k.KundeId == kundeId)
            .ExecuteUpdateAsync(s => s.SetProperty(k => k.Gesperrt, gesperrt), cancellationToken);

    /// <summary>Code on a property without a column (drift); the app never calls it.</summary>
    public Task<bool> EmailVergebenAsync(string email, CancellationToken cancellationToken) =>
        db.Kunden.AnyAsync(k => k.Email == email, cancellationToken);
}
