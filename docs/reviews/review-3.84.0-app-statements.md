# Tiefen-Review Statements der App und Serverlast 3.84.0 (2026-12-26)

Der Ablauf wurde noch nie vollständig gelesen. Er umfasst zwei Seiten, die Statements messen: „Statements der App“ (WP-33, WP-45; eine laufende .NET-App von außen mitschneiden) und „Serverlast“ (WP-75, WP-76; Zähler des Datenbankservers und Top-Statements).

**Grenzen und Invarianten sind ein Vorschlag, nicht bestätigt.** Sie stehen in `.claude/skills/deep-review/flows.md` (`app-statements`).

Ein Agent las den ganzen Ablauf, nur lesend, am Stand `1caeafba` (3.84.0 plus Unreleased). Was .NET und EF Core tun, ist in deren Quelltext auf GitHub nachgesehen (runtime v8.0.0, efcore v8.0.0 und v9.0.0, diagnostics main).

**Belege:**
- **Nachgestellt** = ein Test zeigte das falsche Verhalten am alten Code, oder er scheitert, sobald der Fix zurückgenommen ist.
- **Gemessen** = an der Test-App (`FakeEfApp`) oder gegen Oracle 23 in einem eigenen Container.
- **Am Code** = im Code bestätigt.

**Ergebnis:** 8× M (davon einer mit unbelegtem Auslöser), 6× K, alle behoben. Kein Geheimnis verlässt den Mitschnitt, und das Anhängen friert die App nicht ein. Die meisten Befunde betreffen Invariante 3: Zahlen waren still falsch oder unvollständig. Umgesetzt als R27 (Branch `wp/r27-review-app-statements`, Protokoll `docs/work-packages/r27-review-app-statements.md`, Release 3.85.0).

Schwere: **S** falsche Daten, Datenverlust, Sicherheitslücke, Schaden an der App · **M** falsches Verhalten in realistischen Fällen · **K** Kleinkram.

## Invarianten

| # | Invariante (Vorschlag, nicht bestätigt) | Ergebnis vor R27 |
|---|---|---|
| 1 | Nichts Geheimes der mitgeschnittenen App verlässt den Mitschnitt: kein Connection-String, keine Parameterwerte auf Prod oder an Agenten, keine Benutzernamen und Pfade über das Nötige hinaus; ausgeblendete Spalten bleiben es | Hält. Fehlertexte können Werte nennen, stehen aber nur auf der Seite (ADR 0023). Zahlen ohne bekannte Verbindung bleiben offen (Entscheidung des Nutzers, 3.75.0 A14) |
| 2 | Anhängen schadet der App nie: kein Einfrieren, keine Session und kein Port bleiben nach Trennen, Absturz, Abbruch oder Ende einer Seite belegt; eine angehaltene App blockiert die Oberfläche nie | Hält. Rand: AS10, AS9 |
| 3 | Zahlen, Zeiten, N+1-Hinweise und Stellen stimmen oder sagen, dass sie es nicht tun | Lücke: AS1, AS2, AS3, AS5, AS6, AS8; Rand AS11, AS14. Neustart der Instanz, Planwechsel, Container, getrennte Contexts und unbekannte Stellen halten |
| 4 | Die Serverlast liest nur, sagt fehlende Rechte, kostet den Server wenig und läuft auf Prod nur auf eine Aktion des Nutzers; was sie über sich sagt, stimmt | Lesen, Rechte und Anmeldung halten. Lücke: AS4, AS7 (die Seite behauptete zu schauen und tat es nicht) |
| 5 | Speicher und Rendern bleiben in stundenlangen Aufzeichnungen begrenzt | Mitschnitt hält. Rand: AS12, AS13 |
| 6 | Text aus der App und vom Server erscheint und exportiert nur als Text | Hält: kein `MarkupString`, Excel als Text mit maskierten Steuerzeichen |

Zwei Ursachen tragen die meisten Befunde:
- **Was nicht ankam, fiel niemandem auf:** verlorene Ereignisse (AS1), ein nicht angefordertes Ereignis (AS2), ein unbekannter Name (AS3), ein leeres Schema (AS6).
- **Die Statuszeile beschrieb die Absicht, nicht den Zustand** (AS4, AS7, AS8).

## Befunde

Orte ab `src/`: `AT` = `FerretSharp.AppTrace`, `CA` = `FerretSharp.Core/AppTrace`, `SL` = `FerretSharp.Core/ServerLoad`, `UI` = `FerretSharp.UI`.

### Mittel

| # | Ort | Befund → Lösung | Beleg | Stand |
|---|---|---|---|---|
| AS1 | `AT/EventPipeTraceSource`, `CA/StatementRecording` | **Verlorene Ereignisse zeigte der Mitschnitt nie.** Die Runtime verwirft jedes Ereignis über 64 KB, also jedes Statement ab rund 32.000 Zeichen (lange `IN`-Liste, großer `SaveChanges`-Block), und alles, was nicht mehr in den Puffer passt. Summen und Anteile waren zu klein, oft fehlte das teuerste Statement.<br>→ Zählen, was begann und ohne Ergebnis endete, und es auf der Seite nennen. | gemessen an der Test-App | behoben |
| AS2 | `CA/EfEvents` | **Abgebrochene Commands fehlten ganz.** EF Core meldet `CommandCanceled` statt `CommandError`; das Ereignis stand nicht in der Feldliste. Oracles Provider meldet stattdessen einen Fehler (im Nachgang gefunden). Oft ist es das langsame Statement, wegen dem man sich anhängt.<br>→ Anfordern, als Lauf mit eigener Zahl zeigen. | gemessen an der Test-App | behoben |
| AS3 | `CA/StatementOrigin` | **`ExecuteDelete` erschien als „Unbekannt“** und konnte nach einem Lazy-Load-Ereignis ohne Abfrage als Lazy Loading zählen. EF hat dafür seit Version 7 einen eigenen Namen.<br>→ `ExecuteUpdate` und `ExecuteDelete` gehören zur selben Herkunft wie `BulkUpdate`. | gemessen an der Test-App | behoben |
| AS4 | `UI/State/Connections/ServerLoadService` | **Zwei Fenster mit „Serverlast“: Die Seite des ersten stand still und behauptete „alle 30 s“.** Der Dienst kannte nur eine Schleife; „Aktualisieren“ weckte niemanden.<br>→ Eine Schleife je gezeigter Verbindung. | nachgestellt | behoben |
| AS5 | `FerretSharp.Core/Oracle/OracleServerLoadReader` | **Von mehreren Schemas und Modulen eines Statements zählte nur das alphabetisch letzte.** Liegt dieselbe App in zwei Schemas, fand der Filter auf das erste nichts, auch für Agenten.<br>→ Alle lesen (begrenzt) und jedes filtern. | am Code; der neue Stand gemessen | behoben |
| AS6 | `SL/ServerLoadTracker` | **Ein Statement, dessen Cursor beim ersten Nachlesen verdrängt war, blieb für immer ohne Schema und Modul** und fiel aus jedem Filter, auch wenn es weiterlief.<br>→ Erneut fragen, wenn es wieder aktiv war. | nachgestellt | behoben |
| AS7 | `UI/State/Connections/ServerLoadService` | **Eine unerwartete Ausnahme beendete die Schleife ohne ein Wort,** und das Verlassen der Seite scheiterte an derselben Ausnahme. Denkbarer Auslöser: ein übergelaufener Zähler in `V$SQLSTATS` (`OverflowException`).<br>→ Anhalten mit Meldung; Zähler außerhalb des Bereichs zählen nicht. | Folge nachgestellt, Auslöser nicht belegt | behoben |
| AS8 | `UI/Components/Pages/ServerLoadPage` | **„Seit Laden“ zeigte eine alte Liste unter einem frischen „Stand“,** auch Stunden später beim Wiederöffnen und im Excel-Export.<br>→ Die Liste nennt ihre eigene Zeit und wird beim Wiederöffnen neu gelesen. | nachgestellt | behoben |

### Klein

| # | Befund → Lösung | Beleg | Stand |
|---|---|---|---|
| AS9 | „Erneut anhängen“ prüfte nicht, ob hinter der PID noch derselbe Prozess steht. → Startzeit vergleichen. | nachgestellt | behoben |
| AS10 | Scheitert der Stopp bei laufender App, bleibt ihre Session offen und jedes weitere Anhängen gesperrt. Nachgestellt: App angehalten, ein anderes Werkzeug hält ihre einzige Diagnose-Verbindung. → Den Strom schließen, die App beendet die Session dann selbst. | nachgestellt (Windows) | behoben |
| AS11 | Schnelles Umsortieren in „Seit Laden“ zeigte kurz die Zeilen der vorigen Sortierung. → Nur das jüngste Lesen zählt. | nachgestellt | behoben |
| AS12 | Das Zeitfenster hielt jede `SQL_ID` jedes Blicks eine Stunde lang; die Grenze von 20.000 galt nur für „seit Öffnen“. → Grenze auch dort. | nachgestellt, Größe geschätzt | behoben |
| AS13 | Die Liste zeichnete volle SQL-Texte, und die Serverlast rechnete alle `SQL_ID`s bei jedem Rendern neu. → Kürzen und merken. | nachgestellt (Zwischenspeicher), Dauer nicht gemessen | behoben |
| AS14 | Nach dem Ende der Sommerzeit am Server zählten „letzte 5/15/60 min“ bis zu eine Stunde zu viel. → Die Zeiten rücken mit der Uhr mit. | nachgestellt | behoben |

## Ohne Befund geprüft (Auszug)

**Mitschnitt**
- Reihenfolge der Kommandos an die App, Leerlesen aufgegebener Sessions, Warten auf das Ende der alten, Rundown mit Zeitgrenze und zu später Antwort.
- Trennen während des Rundowns und Lesen nach `Dispose`; DLL und PDB der App bleiben nicht offen, ein Build geht weiter.
- Ende der Kette an der `AsyncStateMachineBox`, unbekannte Methoden, Bibliotheken, `SaveChanges`-Override.
- N+1 je Context samt Aufräumen, Lazy Loading ohne Abfrage, Lesezeit, Zeilen, Pause mit offenem Reader.
- Agenten: Schalter, Literale, Kommentare, Fehler nur als Code, Zahlen bei mehreren passenden Verbindungen.

**Serverlast**
- Grundstand, Schlüssel je `SQL_ID` und Container, 30 s Überlappung, gescheiterter Blick zwischen Zählern und Statements, stündlicher Vollabgleich.
- Zeitgrenzen, Verlassen beim Öffnen, abgelehnte Anmeldung, Abbruch durch die Datenbank, Auswahl im Dialog.
- Sortierung aus fester Liste, Filter als Binds, `IN`-Listen fester Größe.

Bekannte Unschärfe, kein Befund: Wird ein Statement während einer langen Lücke neu geladen und überholt dabei den alten Stand, zählt nur die Differenz.

## Testlücken

Diese Brüche bemerkte kein Test:
- verlorene oder zu große Ereignisse, `CommandCanceled`, `ExecuteDelete` (die Theory kannte nur `BulkUpdate`);
- zwei zugleich gezeigte Serverlast-Seiten; Wiederöffnen im Modus „Seit Laden“; zwei überlappende Lesevorgänge;
- zwei Schemas oder Module mit derselben `SQL_ID`; ein Statement ohne Schema, das wieder aktiv wird;
- eine andere Ausnahme als `DatabaseException` in einem Blick;
- PID mit anderer Startzeit; ein gescheiterter Stopp bei lebender App;
- die Größe des Zeitfensters; eine zurückgestellte Serveruhr;
- die Statuszeilen von `AppStatementsPage` und `ServerLoadPage` (keine Komponententests).

## Anhang – Landkarte (Stand `1caeafba`)

### Kette
- **Mitschnitt:** `AppStatementsPage` → `AppTraceService` (Singleton) → `EventPipeTraceSource` (EventPipe-Session der App; `MethodRundown` als zweite, kurze) → `BridgePayload` und `StackReader`/`StackResolver` (`JitMethods`, `AppCode`, `AssemblyMethods`) → `StatementRecording` → `RecordingSnapshot`. Hinaus: `CallersOn`/`SqlIdsOn` (Serverlast), `AgentAppTrace` → `AgentToolbox.AppStatements`.
- **Serverlast:** `ServerLoadPage` → `ServerLoadService` → `ServerLoadMonitor` (ein Blick) → `OracleServerLoadReader`, `ServerLoadTracker` → Kacheln, `LoadChart`, Liste, `ServerLoadStatementDialog` mit `CodeOrigins`, `ServerLoadExport`. Agenten: `server_load`, `lock_waits`.

### Zustände
- `TraceStatus`: Idle, Attaching, Recording, Detached, Ended, Failed; dazu `Paused`, `Switching`. `CallerReading`: Reading, Ready, Partial.
- `ServerLoadStatus`: Idle, Connecting, Baseline, FullRead, Watching, Unavailable, Failed; dazu `Paused`, `Stopped`. Tracker: `NeedsBaseline`, `FullReadDue`.

### Eintrittspunkte
1. Seite „Statements der App“ öffnen, Prozessliste, Anhängen, erneut anhängen, andere App
2. Trennen, auch beim Anhängen, beim Rundown und bei einer angehaltenen App
3. App endet, wird getötet, startet neu
4. Pause, Leeren, Filter, Sortierung, Render-Timer (250 ms)
5. In der Datenbank nachsehen, im SQL-Editor öffnen, Stelle im Code öffnen
6. Seite „Serverlast“ öffnen und verlassen, Verbindung wechseln, zweites Fenster, Verbindung in ein anderes Fenster
7. Blick alle 30 s, stündlicher Vollabgleich, Neustart der Instanz, Lücke
8. Pausieren, Aktualisieren, Fenster, Filter, Sortierung, „Seit Laden“, Export, Dialog
9. Agenten: `app_statements`, `server_load`, `lock_waits`
10. Ende und Absturz von FerretSharp

### Dateien
- `FerretSharp.AppTrace/`, `FerretSharp.Core/AppTrace/`, `FerretSharp.Core/ServerLoad/`: alle Dateien
- `FerretSharp.Core`: `OracleServerLoadReader`, `OracleSchemaReader.Diagnostics`, `AgentToolbox.Diagnostics`, `IAgentAppTrace`, `AgentDiagnosticsResults`, `AssemblyMethods`
- `FerretSharp.UI`: `AppTraceService`, `AgentAppTrace`, `CallerRows`, `CodeUsageOpener`, `ServerLoadService`, `LoadChart`, `AppStatementsPage`, `ServerLoadPage`, `ServerLoadStatementDialog`, `CodeOrigins`, `StatementCallers`, `CursorDetails`, `PlanTable`, `SqlCode`

### Nicht oder nur in Teilen gelesen
- `CodeOriginFinder`, `SqlConditions`, `SqlDmlTarget`, `IlUsageScanner`, `Callers`, `SourcePoints`, `SessionOpening`, `GitFolder`, `OraclePlans`.
- `SqlRedaction`, `XlsxExport` und `App.xaml.cs` nur in Teilen; TraceEvent, ODP.NET und der Diagnose-Client nicht.
- Von den meisten Tests nur Namen und einzelne Fälle.
