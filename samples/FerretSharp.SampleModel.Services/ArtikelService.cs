using FerretSharp.SampleModel.Data;
using FerretSharp.SampleModel.Entities;
using Microsoft.EntityFrameworkCore;

namespace FerretSharp.SampleModel.Services;

public sealed class ArtikelService(AppDbContext db)
{
    /// <summary>Properties of the base class <see cref="Stammdaten"/>, used through a derived entity.</summary>
    public Task<List<string>> AktiveAsync(int herstellerId, CancellationToken cancellationToken) =>
        db.Artikel
            .Where(a => a.Aktiv && a.HerstellerId == herstellerId)
            .Select(a => a.Bezeichnung)
            .ToListAsync(cancellationToken);

    /// <summary>A generic method: the use belongs to every master data entity.</summary>
    public Task<string?> BezeichnungAsync<T>(int id, CancellationToken cancellationToken)
        where T : Stammdaten =>
        db.Set<T>().Where(s => s.Id == id).Select(s => s.Bezeichnung).FirstOrDefaultAsync(cancellationToken);

    /// <summary>Writes through an object initializer; KategorieId is written, but never read.</summary>
    public async Task AnlegenAsync(int id, string bezeichnung, int kategorieId, CancellationToken cancellationToken)
    {
        db.Artikel.Add(new Artikel { Id = id, Bezeichnung = bezeichnung, Aktiv = true, KategorieId = kategorieId });
        await db.SaveChangesAsync(cancellationToken);
    }
}
