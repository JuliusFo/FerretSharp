# Large model

Writes an EF Core solution of the size FerretSharp is used with – 425 entities, about 4,000 properties, 676 relationships, a
third of them without a foreign key – and the matching schema with 20 rows per table (WP-123). For run times: loading the
model, the explorer, the search, the report, the usage in the code.

```powershell
dotnet run --project tools/large-model -- --output <new folder> [--entities 425]
```

Usually `tools/e2e/New-LinkedSample.ps1 -Large` calls it, builds the result, loads `schema.sql` as a user of its own and adds
the connection.

- The same call always writes the same project: no random numbers. `--entities 75` gives the first three areas.
- It only writes into a new or empty folder and deletes nothing.
- Package versions, the base class, the converters and the naming convention come from `samples/`.
- Deliberate gaps: every 50th entity has a property `Zusatz` without a column (loading whole rows ends in ORA-00904), every
  60th table a column `ALTKENNZEICHEN` without a property.
- It loads faster than a real project of this size (WP-123: 3.8 s, nearly all of it `OnModelCreating`; the user's project with
  as many entities takes about 12 s). Use it to compare two versions of FerretSharp, not to predict the time of a project.
