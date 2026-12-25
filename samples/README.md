# Sample EF Core solution

`FerretSharp.SampleModel.slnx` stands in for a user's own .NET solution when trying out and testing the C# integration
(WP-11, ADR 0009; app, services and tests since WP-123). It is written like a real "database first, by hand" project with
EF Core 8 and `Oracle.EntityFrameworkCore`, and it maps the sample database (`tools/sample-db`).

| Project | What it is for |
|---|---|
| `…Entities` | Entity classes with doc comments, enums, a base class for master data |
| `…Data` | `AppDbContext(DbContextOptions options)`, one `IEntityTypeConfiguration` per entity, a generic base configuration, own value converters (bool ↔ `'J'`/`'N'`, enum ↔ upper-case name), a naming convention in code (`KundeId` → `KUNDE_ID`, tables upper case) |
| `…Services` | Queries and writes for the usage in the code: filters with and without index, `ExecuteUpdate`, setters, object initializers, raw SQL, a generic method |
| `…App` | A console app that runs the services in a loop, with lazy loading: attach to it in *App statements*, find its statements in the server load. Reads only; `--write` adds two committed writes per round |
| `…Tests` | xUnit tests without a database: a use in here does not count as used |
| `…Reports` | Left unbuilt by the setup script: FerretSharp names it as not built and offers *Build projects* |

## Deliberate cases

- Drift for the comparison: `Kunde.Email` has no column (loading a whole `Kunde` ends in ORA-00904, the services project),
  `KUNDEN.ANZAHL` no property, `Newsletter` no table, `Artikel.Bezeichnung` is longer in the model than in the database.
- `Auftrag.Bearbeiter` → `Mitarbeiter`: a navigation without FK constraint in the database (WP-12, "from C# model").
- `KundeAuftraegeView` on the view V_KUNDEN_AUFTRAEGE (`ToView` plus key); the convention gives it a table name too.
- `KundenService.SucheAsync` filters by KUNDEN.NAME, which has no index; `NameZuKuerzelAsync` by an indexed column.
- `AuftragService.Gesamtmenge` loads the positions order by order (N+1), `GesamtmengeAsync` in one query.
- `GeaendertAm` is unused until `Reports` is built; `ErstelltAm` of master data is used only in tests.

`SampleSolutionTests` (integration tests) builds a copy and checks these cases. The folder has its own
`Directory.Build.props`/`Directory.Packages.props`, so it inherits nothing from FerretSharp's build. `Tests` is not in
`FerretSharp.slnx`: `dotnet test` of the repository would run it too.

## Trying it

With a test instance, a database and a work clone of its own – nothing of yours is touched:

```powershell
powershell -ExecutionPolicy Bypass -File tools/e2e/New-LinkedSample.ps1 -Root <scratch>\e2e -Container ferret-shop -Port 1545 -NewDb
```

It prints the password and the commands for the test instance and the app. `-Large` adds a generated project with 425
entities (`tools/large-model`).

By hand: build the solution, then in FerretSharp edit the connection to the sample database and enter
`samples\FerretSharp.SampleModel.Data\FerretSharp.SampleModel.Data.csproj` under “C# model”. A sample database created before
WP-123 lacks the rows of `09-shop.sql` (`tools/sample-db/README.md`).
