# WP-123 Beispiel-Solution, großes Modell und Setup-Skript → Release 3.85.0

Branch `wp/123-sample-solution`. Anlass (2026-12-25): Frage des Nutzers, ob sich ein Testprojekt für die C#-Integration lohnt. Das Modell in `samples/` gab es seit WP-11, aber keinen Anwendungscode, keine startbare App und keine eigene Solution. In mindestens zehn Protokollen steht „nicht geprüft“, weil die Testinstanz kein verknüpftes Projekt hatte, und fünfmal entstand eine Solution mit Anwendungscode von Hand im Scratchpad.

## Entscheidung des Nutzers (2026-12-25)
„Alles, auch groß“: Shop-Solution mit App, Services, Tests und Setup-Skript, dazu ein generiertes Modell mit rund 425 Entities für Laufzeiten. Den Zuschnitt in `Services`, `App`, `Tests` und `Reports` hat er nach dem Review bestätigt; weitere Projekte erst, wenn ein konkreter Fall fehlt.

## Gebaut
- **`samples/FerretSharp.SampleModel.slnx`** mit vier neuen Projekten: `Services` (Abfragen und Schreibzugriffe, je Fall der Verwendung im Code einer), `App` (Schleife über die Services mit Lazy Loading, zum Anhängen; schreibt nur mit `--write`), `Tests` (xUnit ohne DB), `Reports` (bleibt absichtlich ungebaut). Am Modell geändert sind nur zwei Navigationen von `Auftrag` (`virtual`). Die absichtlichen Fälle: `samples/README.md`.
- **`tools/large-model`:** erzeugt eine Solution mit 425 Entities, 4084 Properties und 676 Beziehungen (226 ohne FK) samt `schema.sql`. Erzeugt statt eingecheckt, ohne Zufall; Basisklasse, Converter, Namenskonvention und Paketversionen kommen aus `samples/`.
- **`tools/e2e/New-LinkedSample.ps1`:** Kopie von `samples/` als verknüpfter Git-Klon, Arbeits-Klon, Build, `connections.json` und `work-clones.json`; `-NewDb` legt den Container an, `-Large` das große Modell mit eigenem User. Lehnt `ferret-sample` (auch per ID), Port 1522, jeden Checkout und den Datenordner des Nutzers ab, prüft alles vor dem ersten Schreiben und überschreibt nichts.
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

## Nachtrag: Code-Review (2026-12-25)
Auto-Lauf von `/branch-code-review` (eigener Reviewer-Agent, Befunde nachgeprüft).

**Durchgang 1** (geprüft bis `28a58101`): kein S, 1× M, 4× K.
1. M Der Hinweistext der App nannte Port 1522 (`ferret-sample`), und sie schrieb ungefragt. **Behoben:** kein Port mehr im Text, Schreiben nur mit `--write`.
2. K `/name` oder eine Container-ID umging den Schutz von `ferret-sample`; Container und Port wurden nicht abgeglichen. **Behoben:** Es zählt der Name, den Docker nennt; der Container muss die DB auf dem Port veröffentlichen, das Passwort muss passen.
3. K Fehler der Datenbank kamen erst nach Kopie und Build, danach war `-Root` verbraucht. **Behoben:** Docker, Name, Port und ein vorhandener User `FERRET_LARGE` werden vorher geprüft.
4. K `09-shop.sql` scheiterte an vorhandenen Artikeln und ließ einen halben Stand zurück. **Behoben:** ergänzt nur Fehlendes, `ROLLBACK` bei einem Fehler.
5. K Aus einem Worktree wurde der Haupt-Checkout als `-Root` angenommen. **Behoben:** Jeder Ordner unter einer `FerretSharp.slnx` wird abgelehnt.

Skript und SQL haben keinen automatischen Test (für die PowerShell- und SQL-Skripte in `tools/` gibt es keine); jede Ablehnung und beide Fälle des SQL sind gegen einen eigenen Container geprüft, unter PowerShell 5.1 und 7. Vorher schon da und im Backlog: Fünf ältere Skripte der Beispiel-DB lassen nach einem Fehler einen halben Stand zurück, zwei ohne `ROLLBACK`, drei durch ihr DDL.

**Durchgang 2** (geprüft `28a58101..d236f4fd`): kein S, kein M, 2× K in der Doku (Ursache im Backlog-Eintrag, Satz über fehlende Tests in `tools/`). **Behoben**; diese letzten Korrekturen hat niemand unabhängig geprüft.

**Entscheidung des Nutzers (2026-12-25, „passt beides so“):** Die App liest nur, solange `--write` fehlt; der Zuschnitt der Beispielprojekte bleibt.
