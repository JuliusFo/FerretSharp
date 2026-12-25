// The sample app: runs the services against the sample database (tools/sample-db), so that FerretSharp has a real app of the
// linked project to attach to ("App statements") and statements to find in the server load.
//
//   SAMPLE_CONNECTION          connection string (environment variable: the command line of a process is readable)
//   --loop <ms>                a round every <ms> until Ctrl+C; without it one round
//   --write                    two writes per round, committed: the note of one order, the lock flag of one customer. Off by
//                              default – only for a database made for this (tools/e2e/New-LinkedSample.ps1)
//   anything else              ignored (e.g. -environment=shop-test, which FerretSharp matches to a connection)
using FerretSharp.SampleModel.Data;
using FerretSharp.SampleModel.Entities;
using FerretSharp.SampleModel.Services;
using Microsoft.EntityFrameworkCore;

if (Environment.GetEnvironmentVariable("SAMPLE_CONNECTION") is not { Length: > 0 } connection)
{
    Console.Error.WriteLine("Set SAMPLE_CONNECTION to a sample database of its own; tools/e2e/New-LinkedSample.ps1 creates one and prints the value.");
    return 1;
}

var loop = Option("--loop") is { } every ? TimeSpan.FromMilliseconds(int.Parse(every, System.Globalization.CultureInfo.InvariantCulture)) : (TimeSpan?)null;
var writes = args.Contains("--write");
var options = new DbContextOptionsBuilder<AppDbContext>()
    .UseOracle(connection)
    .UseLazyLoadingProxies(p => p.IgnoreNonVirtualNavigations())
    .Options;

using var stop = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    stop.Cancel();
};

try
{
    for (var round = 1; ; round++)
    {
        await RoundAsync(round, stop.Token);
        if (loop is not { } pause)
        {
            return 0;
        }

        await Task.Delay(pause, stop.Token);
    }
}
catch (OperationCanceledException) when (stop.IsCancellationRequested)
{
    return 0;
}

async Task RoundAsync(int round, CancellationToken cancellationToken)
{
    await using var db = new AppDbContext(options);
    var kunden = new KundenService(db);
    var auftraege = new AuftragService(db);
    var artikel = new ArtikelService(db);

    var treffer = await kunden.SucheAsync("Kunde 1", cancellationToken);
    _ = await kunden.NameZuKuerzelAsync("001", cancellationToken);
    var offen = await kunden.MitOffenenAuftraegenAsync(cancellationToken);
    var arten = await kunden.UmsatzJeArtAsync(cancellationToken);

    var liste = await auftraege.OffeneAsync(15, cancellationToken);
    var menge = auftraege.Gesamtmenge(liste); // N+1
    var mengeInEinem = await auftraege.GesamtmengeAsync(liste.Select(a => a.AuftragId).ToList(), cancellationToken);
    _ = await auftraege.BearbeiterAsync(liste[0].KundeId, cancellationToken);
    _ = await auftraege.OhneBearbeiterAsync(cancellationToken);
    _ = await artikel.AktiveAsync(2, cancellationToken);
    _ = await artikel.BezeichnungAsync<Hersteller>(1, cancellationToken);

    if (writes)
    {
        await auftraege.NotizSetzenAsync(liste[0].AuftragId, $"Runde {round}", cancellationToken);
        await kunden.SperrenAsync(treffer[0].KundeId, round % 2 == 1, cancellationToken);
    }

    Console.WriteLine($"Round {round}: {treffer.Count} customers, {offen} with open orders, {arten.Count} kinds, quantity {menge} = {mengeInEinem}");
}

string? Option(string name) => Array.IndexOf(args, name) is var i and >= 0 && i + 1 < args.Length ? args[i + 1] : null;
