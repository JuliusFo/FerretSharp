# WP-45 Mitschnitt mit Quellzeile → Release 3.85.0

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
- Mit dem Plan freigegeben (Nutzer, 2026-12-24, „Alles umsetzen, mit der Abweichung und den Stellen in der Serverlast“):
  - **Abweichung:** Code des Nutzers sind die Projekte aus der `deps.json` der laufenden App, nicht die der verknüpften Solution; Zeile und Sprung gibt es damit auch ohne verknüpftes Projekt. Geöffnet wird die Datei, die die PDB nennt: Der Nutzer debuggt aus einem Entwicklungs-Klon, verknüpft sind die Branch-Klone.
  - Eine Überschreibung von `SaveChanges` im eigenen DbContext wird übersprungen, wenn darunter noch ein Aufrufer steht.
  - Die Serverlast zeigt die gemessenen Stellen des laufenden Mitschnitts vor den geschätzten Kandidaten, gespeichert wird nichts.

## Gebaut
- **Core (`AppTrace`):**
  - `CallStack`/`StackCode`/`CodeFrame`: ein Stapel, der sofort mitkommt und später aufgelöst wird; höchstens drei Methoden. `CallSite`: der eigene Stapel eines Commands oder, wenn der nur etwas fortsetzt, der letzte bekannte seines DbContext. `CallerCounts`: Stellen je Statement mit Anzahl, nach der ganzen Kette, höchstens 100.
  - `StatementRecording`: `StatementTotals.Callers`/`UnknownCallers`, `RecordingSnapshot.CallerReading` (wird gelesen, fertig, unvollständig).
  - `JitMethods` (Adresse → Methode und IL-Offset), `AppCode` (eigener Code, Bibliothek oder Plattform; Stapel → Stelle), `BridgePayload` (Felder der EF-Events von Hand gelesen).
  - `ClrModel/Usage`: `AssemblyMethods` (Name und Zeile zu einem Metadaten-Token), dazu `Callers` und `SourcePoints` aus dem `IlUsageScanner` in `MethodSource.cs` herausgelöst.
- **AppTrace:** `EventPipeTraceSource` liest über `TraceLog`, dazu drei EF-Events und die Methoden der Runtime; `StackReader` reicht jeden Stapel einmal an `StackResolver` (Core); `MethodRundown` liest die vorher kompilierten Methoden in einer zweiten, kurzen Session.
- **UI:** `StatementCallers` (Liste der Stellen, aufklappbar) in den Details auf „Statements der App“ und in `CodeOrigins` der Serverlast; häufigste Stelle in der Liste unter dem SQL; `CodeUsageOpener.OpenBuiltAsync`; Hilfethema `AppStatementsHelp`.
- **Test-App:** `FakeEfApp --scenario callers` schickt Statements aus markierten Zeilen, der Integrationstest vergleicht sie auf SQLite und Oracle.

## Beim Bauen gefunden
- Wird eine `async`-Methode fortgesetzt, stehen unter ihr im Stapel Methoden, die sie nur aufgeweckt haben. Ohne Schnitt an der `AsyncStateMachineBox` nannte die Kette falsche Aufrufer – der Spike hatte nur die innerste Methode geprüft.
- Eine Bibliothek, die selbst abfragt (ASP.NET Core Identity), bekäme mit der Regel des Spikes die letzte Stelle des Contexts. Ihr Stapel ist erkennbar, sie bekommt keine.
- Ein `async`-Override, das `base.SaveChangesAsync()` aufruft, geht über eine vom Compiler erzeugte Methode (`<>n__0`), die als innerste Stelle erschien.
- Dynamische Assemblies (Lazy-Loading-Proxies) melden als Modul nur einen Namen; die Ausnahme daraus beendete den ganzen Mitschnitt.

## E2E (2026-12-24)
Testinstanz, eigener Oracle-Container, Kopie der Test-App im Scratchpad in einer Schleife; Auswahl, Aufklappen und Klick auf eine Stelle mit echter Windows-Eingabe.
- Gefunden und behoben: fehlendes Leerzeichen vor „· 1 weitere“ in der Liste.
- Nicht geprüft: das Öffnen in Visual Studio (die Quelldatei war absichtlich weg, damit kein Editor des Nutzers aufgeht; geprüft ist der Hinweis dazu, den Aufruf prüfen Unit-Tests), gemessene Stellen und Kandidaten zusammen in der Serverlast (die Testverbindung hatte kein verknüpftes Projekt).
- Offen, vor dem Release beim Nutzer: seine App unter F5 anhängen, am Breakpoint anhängen, weiterlaufen lassen; Dauer des Rundowns bei 425 Entities.

## Nachtrag: Code-Review (2026-12-24/25)
Review per `/branch-code-review` (eigener Reviewer-Agent, Befunde nachgeprüft). Entscheidung des Nutzers (2026-12-25): „Alle 14 Punkte beheben und den ersten Aufrufer neben gleiche Stellen schreiben“.
1. M Nach dem Trennen konnte der Lesethread freigegebene Metadaten lesen; das beendet den Prozess. **Behoben:** `StackResolver` liefert nach dem Ende keine Stelle mehr, `AssemblyMethods` wirft nach `Dispose`; Test.
2. M Ohne die Methodenliste der App bekam ein Statement die letzte Stelle seines DbContext. **Behoben:** `StackCode.Unknown`; hinter einer unbekannten Methode wird nichts mehr behauptet. Damit bleiben nach einem gescheiterten Rundown fast alle Stellen leer, auch die in später kompiliertem Code: Einige Methoden von .NET stehen in keiner Liste, sicher ist dann keine. Der Hinweis sagt das; Test.
3. M Trennen während des Rundowns ließ „folgen gleich“ stehen. **Behoben:** `StatementRecording.End` am Ende jedes Mitschnitts; Test.
4. M Der Test der angehaltenen App hielt sie nicht beim Rundown an. **Behoben:** `An_app_halted_while_it_lists_its_methods_goes_on_without_places` hält sie dort an und lässt sie weiterlaufen; drei Tests warten auf das erste EF-Event.
5. M (vorher schon da) Ein Anhängen, das die App erst nach dem Aufgeben beantwortete, blockierte ihren Diagnose-Port: Niemand las den Strom. **Behoben:** erst den Strom schließen, dann stoppen. Der Test dazu fand mehr: Das späte Ende der alten Session nimmt einer neueren die Event-Auswahl weg, sie blieb stumm. Ein neues Anhängen wartet jetzt darauf (`_givenUp`), ebenso nach einem späten Trennen.
6. K Ab der neunten wartenden Fortsetzung ging der Aufrufer verloren. **Behoben:** keine Grenze mehr, die Kette besteht nur bis zum Rundown; Test.
7. K Dieselbe Stelle stand in der Serverlast doppelt (LINQ und Lazy Loading). **Behoben:** `CallerRows.Merged` fasst zusammen; Test.
8. K Nach neuem Anhängen konnte die Serverlast Stellen des vorigen Mitschnitts zeigen. **Behoben:** Zwischenspeicher je Snapshot statt je Version, auch für die Liste; Test.
9. K „N weitere“ blieb beim Blättern offen. **Behoben:** `@key` je Statement; Test.
10. K `/\host\share` umging den Schutz vor fremden Freigaben. **Behoben** in `GitFolder.IsShare`, gilt für alle Aufrufer; Test.
11. K Der Name einer referenzierten Assembly ging ungeprüft in einen Pfad. **Behoben:** Namen mit Pfadzeichen werden nicht verfolgt (ohne eigenen Test).
12. K (Verdacht) Falsche Zeilen nach Hot Reload. **Nicht nachgestellt,** als Grenze in Hilfe und ADR genannt.
13. K Kein Komponententest für gemessene Stellen. **Behoben:** `CodeOriginsTests`.
14. K Kein Test für das Auflösen. **Behoben:** `StackResolver` im Core, `StackResolverTests`; der Integrationstest der Stellen läuft mit `MaxStacks = 3`, also über das Leeren hinweg.

Dazu beim Beheben gefunden: Aufrufe aus `async`-Lambdas und aus Lambdas in Top-Level-Statements hatten keine Stelle, weil der Name im Namen steckt (`<<Main>$>b__0`). Behoben in `Callers`, damit auch in „Verwendung“ (WP-40; Cache-Format 5).

Zweiter Durchgang (2026-12-25, derselbe Agent, nur die Fixes), Entscheidung des Nutzers: „Alle fünf“:
1. K Ruft dieselbe Methode aus zwei Zeilen auf, lasen sich die Stellen weiter gleich. **Behoben:** dann mit Zeile („← `Orders.Print:50`“); Test.
2. K Ohne Methodenliste nannte das Detail eine Bibliothek als Absender. **Behoben:** dort steht jetzt der Hinweis auf die fehlende Liste.
3. K Eine Ausnahme beim Aufräumen eines aufgegebenen Anhängens hätte jedes weitere an diesen Prozess verhindert. **Behoben:** abgefangen, das Warten schluckt sie (Ausnahme nicht nachgestellt).
4. K Eine lange Kette ohne Aufrufer lief quadratisch. **Behoben:** auch dann gekürzt; Test.
5. K Ein Test prüfte nur einen der beiden Zwischenspeicher. **Behoben.**

**Gleiche Stellen:** Liest sich eine Stelle wie eine andere (ein Repository, mehrere Aufrufer), stehen so viele Aufrufer daneben, wie sie zu unterscheiden braucht („`Repository.LoadAsync` ← `Reports.Print`“), aufgeklappt nicht mehr (`CallerRows.Distinguishing`).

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
