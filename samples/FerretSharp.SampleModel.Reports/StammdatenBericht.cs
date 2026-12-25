using FerretSharp.SampleModel.Data;
using Microsoft.EntityFrameworkCore;

namespace FerretSharp.SampleModel.Reports;

/// <summary>The only code that uses <c>GeaendertAm</c>: "unused" until this project is built.</summary>
public sealed class StammdatenBericht(AppDbContext db)
{
    public Task<List<string>> ZuletztGeaendertAsync(DateTime seit, CancellationToken cancellationToken) =>
        db.Artikel
            .Where(a => a.GeaendertAm >= seit)
            .OrderByDescending(a => a.GeaendertAm)
            .Select(a => a.Bezeichnung)
            .ToListAsync(cancellationToken);
}
