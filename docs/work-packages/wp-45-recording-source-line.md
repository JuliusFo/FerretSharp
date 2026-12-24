# WP-45 Mitschnitt mit Quellzeile (geplant)

Branch `wp/45-recording-source-line`. Fortsetzung von WP-33 (ADR 0023), braucht WP-40 (released). Die Datenänderungen eines Mitschnitts, bis 2026-12-24 Teil dieses Pakets, sind [WP-122](wp-122-recording-data-changes.md). Ausgewählt mit dem Nutzer am 2026-10-14 aus einer Ideensammlung. Zuschnitt und Inhalt sind Vorschlag, soweit nicht „Entschieden“ dabeisteht; „Offen“ wird beim Start mit dem Nutzer entschieden.

## Planung
- **Quellzeile je Statement:** EventPipe liefert zu Ereignissen den Aufrufstapel; der erste Rahmen außerhalb von EF Core/`System`/`Microsoft` ist die Methode des Nutzers, über den Index aus WP-40 mit Datei und Zeile. Aus „18× Lazy Loading `Auftrag.Positionen`“ wird „… aus `AuftragService.GetOffene`, `AuftragService.cs:142`“, ohne Code-Änderung und ohne `TagWithCallSite`. **Spike zuerst:** Stapel in Echtzeit inklusive Methoden-Rundown, Kosten für die App.
- Feldliste bleibt fest (ADR 0023): aus dem Stapel nur Methodennamen, nie Werte – Nachtrag zum ADR.
- Die Quellzeile erscheint in der Anzeige „Herkunft im Code“ aus WP-76 (Serverlast, seit 3.64.0) als sicherer Treffer vor den Kandidaten (Vorschlag, nicht bestätigt). Gelernte Zuordnungen `SQL_ID` → Datei:Zeile ließen sich speichern und in der Serverlast auch für Prod nachschlagen (gleicher Build → gleicher SQL-Text → gleiche `SQL_ID`).
- Entschieden (Nutzer, 2026-12-24, nach dem Spike): Die Quellzeile gibt es für **alle Statements**, aufgelöst **je Aufrufer** – je Statement alle Stellen mit ihrer Anzahl („15× aus `AuftragService.cs:142`, 3× aus `Export.cs:30`“). Ersetzt die Vorliebe vom 2026-11-12, den Stapel je eindeutigem Statement-Text nur beim ersten Auftreten aufzulösen: Das spart in der App nichts (EventPipe schickt den Stapel ohnehin mit) und verschweigt weitere Stellen mit demselben SQL.
- Entschieden (Nutzer, 2026-12-24), Methoden je Stelle:
  - Die Liste zeigt die innerste Methode aus dem Code des Nutzers, bis zu zwei weitere beim Aufklappen. Gezählt wird nach der ganzen angezeigten Kette, damit zwei Aufrufer desselben Repositories getrennt bleiben, soweit der Stapel sie kennt.
  - Code des Nutzers sind die Assemblies der verknüpften Solution. Ohne verknüpftes Projekt steht nur der Methodenname da.
- Entschieden (Nutzer, 2026-12-24), Anhängen:
  - Der Methoden-Rundown läuft immer mit, ohne Schalter, und im Hintergrund: Statements erscheinen sofort, die Stellen kommen kurz danach dazu.
  - Zeitlimit wie beim Anhängen (10 s). Klappt er nicht, läuft der Mitschnitt mit einem Hinweis weiter, ohne die Zeilen für schon kompilierten Code.
  - Die Pause bei sehr großen .NET-8-Apps (Spike: rund 0,5 s) steht nur in der Hilfe.
- Entschieden (Nutzer, 2026-12-24), VS-Debugger: Ein automatischer Test deckt den angehaltenen Prozess ab. Vor dem Release prüft der Nutzer einen Test-Build an seiner App (unter F5 anhängen, am Breakpoint anhängen, weiterlaufen lassen), dabei auch die Dauer des Rundowns.
- Offen: nichts, was den Start aufhält. Die Anzeige in „Herkunft im Code“ (oben) ist weiter ein Vorschlag.

## Spike: Quellzeile je Statement (2026-12-24)
Ergebnis: **geht**, in Echtzeit, für alle Statements und ohne Änderung an der App. Geprüft mit einer Wegwerf-App (EF Core 8 auf .NET 8 und .NET 10, Debug und Release, SQLite und Oracle 23, Oracle auch mit 15 ms Verzögerung je Paket) in 18 Aufrufmustern: synchron, `async` (auch nach einem früheren `await`), Lazy Loading in Schleife und Lambda, generisches Repository, lokale Funktion, `await foreach`, `SaveChanges`, `ExecuteUpdate`, Raw SQL, `Task.Run`, Transaktion, Split-Query. Vergleich gegen markierte Quellzeilen: Methode bei 1.252 von 1.252 Commands richtig, Zeile bei 1.247. Die 5 übrigen sind ein Muster im Release-Build (`var q = …; return q.Select(…).Count();`): Der Compiler fasst dort zusammen, die Zeile liegt am Anfang der Abfrage.

**Was dafür nötig ist:**
- **Der Stapel ist schon da:** EventPipe schickt ihn heute zu jedem Event mit (nur Adressen). Abschalten ginge erst ab .NET 9.
- **`CommandExecuted` reicht nicht:** Mit Oracle und `async` fehlt der Aufrufer dort immer, weil das Event nach einem echten `await` kommt; mit SQLite fällt das nicht auf. Dazu kommen `CommandExecuting`, `ConnectionOpening` und `SaveChangesStarting` (nur ContextId und CommandId). Regel: Ein Command nimmt den eigenen Aufrufer aus `CommandExecuting`, sonst den letzten bekannten seines DbContext aus diesen drei Events. `ConnectionOpening` allein genügt nicht: In einer Transaktion zeigt es auf `BeginTransaction`.
- **Adresse → Methode → Zeile:** `MethodLoadVerbose`, `MethodILToNativeMap` und `LoaderModuleLoad` live (Keywords Loader, Jit, NGen, `0x20000`), für schon kompilierten Code ein Rundown in einer zweiten, kurzen Session. IL-Offset → Zeile über die PDB. Rahmen des Nutzers sind die aus Assemblies der Solution (WP-40).

**Kosten in der App** (lokales SQLite, rund 80 µs je Abfrage, je drei Läufe mit 15.000 Abfragen): ohne Mitschnitt 81 µs, Mitschnitt heute 79, mit allem für die Quellzeile 91 – also rund 10 µs je Abfrage, bei einem Roundtrip über das VPN nicht spürbar. Kein Event verloren. Speicher auf unserer Seite bleibt bei 480.000 Events konstant (rund 12 MB).

**Kosten beim Anhängen** (einmal, Rundown):

| App | Dauer | längste Pause einer Abfrage |
|---|---|---|
| 13.000 Methoden, .NET 8 | 0,2 s | 36 ms (ohne Anhängen 26 ms) |
| 70.000 Methoden, .NET 8 | 1,2–1,3 s, 34 MB | **rund 0,5 s** (drei Läufe; ohne Anhängen 25 ms) |
| 62.000 Methoden, .NET 10 | 0,8 s, 30 MB | 35 ms (zwei Läufe) |

**Fallen:**
- `TraceLog.CreateFromEventPipeSession` ist nur für die Adressen des Stapels brauchbar: Die Felder der `DiagnosticSource`-Events dekodiert es nicht (Payload von Hand lesen: Quelle, Name, Anzahl, Schlüssel/Wert als UTF-16), IL-Offsets bleiben −1. Sein eigener Rundown wartet ohne Zeitlimit auf ein erstes Event – mit eigenem Rundown (`EventPipeRundownConfiguration.None()`, selbst starten, lesen, stoppen) entfällt das. `EventPipeEventSource` allein gibt den Stapel nicht öffentlich heraus.
- Im Rundown kommt die IL-Map **vor** ihrer Methode, live **danach**.
- Adressen im Stapel sind Rücksprungadressen: für die Zeile eins abziehen, sonst trifft man die nächste Anweisung.
- Nach einem echten `await` steht nur noch die Methode selbst im Stapel, nicht mehr ihr Aufrufer. Kommt die Abfrage aus einem generischen Repository, ist dann nur das Repository zu sehen.

**Nicht geprüft:** eine echte App des Nutzers, eine App unter dem VS-Debugger oder am Breakpoint (der Rundown braucht dasselbe Zeitlimit wie das Anhängen), Linux, EF Core 9/10, .NET 11.
