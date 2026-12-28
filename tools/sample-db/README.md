# Sample database

A local Oracle 23 Free in Docker with a schema for trying out FerretSharp by hand (the integration tests create
their own containers and do not need this).

```powershell
powershell -ExecutionPolicy Bypass -File tools/sample-db/New-SampleDb.ps1
```

Creates the container `ferret-sample` on `127.0.0.1:1522` (service `FREEPDB1`, user `FERRET`), loads the scripts and
prints the password. The container restarts with Docker, so the port and a saved connection stay valid. `-Force`
recreates it (all data is lost), `-Port`, `-Name` and `-Password` override the defaults.

| Script | Content |
|---|---|
| `01-schema.sql` | KUNDEN, AUFTRAG, positions and deliveries (composite FK), RECHNUNG, quoted identifiers (`"MixedCase"`, `"notizen"`), an IOT, views, a materialized view, ~30 master data tables, a dropped table in the recycle bin |
| `02-data.sql` | 150,000 customers (umlauts, `&`, `%`, `_`, NULLs), 50,000 orders with some CLOBs |
| `03-vertrag.sql` | VERTRAG: 71 columns, 20,000 rows, several FKs |
| `04-object-details.sql` | comments, check constraints (one disabled), indexes (function-based, descending), a view on VERTRAG, an invalid view, optimizer statistics |
| `05-clr-model.sql` | KUNDEN.GESPERRT (`J`/`N`) and KUNDEN.KUNDENART for the C# sample model (`samples/FerretSharp.SampleModel.Data`, WP-11) |
| `06-clr-relations.sql` | AUFTRAG.BEARBEITER_ID → MITARBEITER without FK constraint: a relationship only the C# sample model knows (WP-12) |
| `07-plsql.sql` | PL/SQL to look at (WP-28): PKG_RECHNUNG with overloads, a function and a procedure, PKG_ALT whose body does not compile, a wrapped procedure, PKG_KONSTANTEN with 6,000 lines, a trigger on RECHNUNG and a disabled one on AUFTRAG |
| `08-clr-flags.sql` | KUNDEN.MERKMALE, a flags enum of the C# sample model stored as the sum of its flags |
| `09-shop.sql` | Items with manufacturer and category, positions for the first 5,000 orders: rows for the sample app (WP-123) |

`04-object-details.sql` to `09-shop.sql` can also be added to an existing sample database (same commands with the other file name).
They add only what is missing: run again, they go on where a run stopped and leave values and comments changed since alone (`07-plsql.sql` replaces its PL/SQL objects):

```powershell
docker cp tools/sample-db/04-object-details.sql ferret-sample:/tmp/
docker exec ferret-sample bash -c "NLS_LANG=GERMAN_GERMANY.AL32UTF8 sqlplus -s ferret/<password>@FREEPDB1 @/tmp/04-object-details.sql"
```

Remove it with `docker rm -f ferret-sample`.
