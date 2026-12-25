# WP-123 Beispiel-Solution, großes Modell und Setup-Skript

Branch `wp/123-sample-solution`. Anlass (2026-12-25): Frage des Nutzers, ob sich ein Testprojekt für die C#-Integration lohnt. Das Modell in `samples/` gab es seit WP-11, aber keinen Anwendungscode, keine startbare App und keine eigene Solution. In mindestens zehn Protokollen steht „nicht geprüft“, weil die Testinstanz kein verknüpftes Projekt hatte, und fünfmal entstand eine Solution mit Anwendungscode von Hand im Scratchpad.

## Entscheidung des Nutzers (2026-12-25)
„Alles, auch groß“: Shop-Solution mit App, Services, Tests und Setup-Skript, dazu ein generiertes Modell mit rund 425 Entities für Laufzeiten. Der Zuschnitt darunter ist Vorschlag (nicht bestätigt).

## Gebaut
- **`samples/FerretSharp.SampleModel.slnx`** mit vier neuen Projekten: `Services` (Abfragen und Schreibzugriffe, je Fall der Verwendung im Code einer), `App` (Schleife über die Services mit Lazy Loading, zum Anhängen), `Tests` (xUnit ohne DB), `Reports` (bleibt absichtlich ungebaut). Am Modell geändert sind nur zwei Navigationen von `Auftrag` (`virtual`). Die absichtlichen Fälle: `samples/README.md`.
- **`tools/large-model`:** erzeugt eine Solution mit 425 Entities, 4084 Properties und 676 Beziehungen (226 ohne FK) samt `schema.sql`. Erzeugt statt eingecheckt, ohne Zufall; Basisklasse, Converter, Namenskonvention und Paketversionen kommen aus `samples/`.
- **`tools/e2e/New-LinkedSample.ps1`:** Kopie von `samples/` als verknüpfter Git-Klon, Arbeits-Klon, Build, `connections.json` und `work-clones.json`; `-NewDb` legt den Container an, `-Large` das große Modell mit eigenem User. Lehnt `ferret-sample`, Port 1522, das Repo und den Datenordner des Nutzers ab und überschreibt nichts.
- **`tools/sample-db/09-shop.sql`:** Artikel und Positionen; ohne sie lädt Lazy Loading nur leere Listen.
- **Tests:** `SampleSolutionTests` baut beide Solutions aus einer Kopie und prüft die absichtlichen Fälle. `ModelReloadTests.CopyProject` ist dafür `internal`.

## Fallen
- `FerretSharp.SampleModel.Tests` darf nicht in `FerretSharp.slnx`: `dotnet test` des Repos führte es sonst mit aus.
- Ein ganzes `Kunde` lässt sich nicht laden (`Email` ohne Spalte, ORA-00904); Services und App projizieren deshalb.
- Mit EF Core 8 brauchen Lazy-Loading-Proxies `IgnoreNonVirtualNavigations()`, solange nicht jede Navigation `virtual` ist.

## E2E (2026-12-25)
Testinstanz aus dem Skript, eigener Container, Bedienung per CDP. Geprüft: Verwendung im Code, „Projekte bauen“, Abweichung in den Arbeits-Klon schreiben, LINQ-Konsole, „Statements der App“ mit N+1 und Quellzeilen, großes Modell mit Bericht.
- Gefunden und behoben: Zwei Abfragen der App lieferten mit den ersten Parametern keine Zeilen.
- Ladezeit des großen Modells: 3,8 s, davon 3,3 s `OnModelCreating` – schneller als das Projekt des Nutzers (~12 s). Es taugt zum Vergleich zweier Versionen, nicht als Vorhersage.
- Nicht geprüft: echte Windows-Eingabe, Sprung nach Visual Studio, Serverlast mit Herkunft im Code, die Verwendung im Code über alle 425 Entities (der Test liest sie mit 75).

## Offen
- LinqKit fehlt im Beispiel weiter, die Form mit `Invoke`/`Expand` (ADR 0040) ist also nur über den Text geprüft (Backlog).
