# ADR 0023: Statements der laufenden App – EventPipe von außen, feste Feldliste, eigenes Projekt

- Status: akzeptiert
- Datum: 2026-10-13
- Paket: WP-33 (Issue #12)

## Kontext

Beim Debuggen einer App mit EF Core sieht man nicht, welche Statements sie wirklich an die Datenbank schickt – wie viele eine Anfrage auslöst, wie viel davon Lazy Loading ist (N+1), welche langsam sind und welchen Plan sie haben –, ohne Code zu ändern (Logging, Interceptor). Gewünscht (Idee des Nutzers, 2026-10-12): eine Übersicht nach Herkunft mit Anzahl und Zeitanteil, die häufigsten und teuersten Statements, ohne VS-Extension.

Der naheliegende Weg über die Datenbank (`V$SQL`, `V$SESSION`) reicht nicht: `V$SQL` zählt je Cursor für die ganze Instanz, nicht je Session, und ob ein Statement aus Lazy Loading, LINQ oder Raw SQL stammt, steht nicht im SQL-Text. Genauer ginge es nur über Session-Traces (Dateien auf dem Server) oder ASH (Diagnostics-Pack-Lizenz).

Entscheidungen des Nutzers (2026-10-13, `docs/roadmap.md`): eigene Seite wie Einstellungen und Schema-Vergleich; Prozesse als Liste auf Klick; Umgebung aus der Kommandozeile über den Schlüssel `environment`; N+1 ab 10 gleichen Statements in 2 s, für Lazy Loading und Schleifen.

## Entscheidung

**Mitschnitt von außen über EventPipe.** EF Core meldet jedes Command an einen `DiagnosticListener`. Die Runtime jeder .NET-App (ab Core 3.0) öffnet einen Diagnose-Port; `Microsoft.Diagnostics.NETCore.Client` startet darüber eine EventPipe-Session mit dem Provider `Microsoft-Diagnostics-DiagnosticSource`, der die Events dieses Listeners mit den angeforderten Feldern serialisiert; `TraceEvent` liest den Strom. Die App braucht keine Änderung; der Port bedient nur Prozesse desselben Benutzers auf demselben Rechner. Belegt im Spike (2026-10-12) und in den Integrationstests: 9.000 Abfragen ohne Verlust und ohne messbaren Unterschied je Abfrage; ein angehaltener Prozess (wie am Breakpoint) verliert nichts.

**Feste Feldliste** (`EfEvents.PayloadSpecs`, Core): `CommandExecuted`/`CommandError` mit SQL-Text, `CommandSource`, `ExecuteMethod`, `Result`, Dauer, ContextId, CommandId, `DataSource` (und die Fehlermeldung), `DataReaderDisposing` mit `ReadCount` und Dauer, `NavigationLazyLoading` mit Navigation und ContextId. **Nie** der Connection-String (ODP.NET entfernt das Passwort nach dem Öffnen nur ohne `Persist Security Info=true`), nie Parameter (über diesen Weg ohnehin nicht lesbar), nie die Entity selbst (ihr `ToString` kann Werte ausgeben). Ein Test prüft die Liste. Ganz ohne Werte ist sie nicht (Nachtrag Review): `Result` ist bei `ExecuteScalar` der Wert selbst, und die Fehlermeldung kann bei manchen Providern Werte nennen (Constraint-Verletzungen). Beides bleibt im Speicher und kommt nie ins Log; `Result` wird nur bei `ExecuteNonQuery` als Zeilenzahl gelesen, sonst verworfen (die Feldliste kann es nicht je Methode anfordern).

**Auswertung** (`StatementRecording`, Core): Herkunft aus `CommandSource` (ab EF Core 7; `BulkUpdate` = `ExecuteUpdate`/`ExecuteDelete`, `FromSqlQuery` nur ohne LINQ darauf); Lazy Loading, weil EF `NavigationLazyLoading` direkt vor dem Command im selben Context meldet – aber nur, wenn das Command eine Abfrage ist, die höchstens 250 ms nach dem Event beginnt (Nachtrag Review: eine Referenz mit FK `NULL` meldet das Event ohne Abfrage, sonst wurde das nächste `SaveChanges` zum Lazy Load). Zeit = Ausführung (`CommandExecuted` endet, wenn der Reader zurückkommt) plus Lesezeit aus `DataReaderDisposing`; Zeilen = `ReadCount` − 1 (der letzte `Read()` zählt mit; EF liest auch bei `First`, `Single`, `Count` bis zum Ende, gemessen), bei `SaveChanges` = `ReadCount` (die zurückgelesenen Werte, einer je geschriebener Zeile). Summen je Herkunft und je SQL-Text, höchstens 2.000 verschiedene Statements. **N+1 je DbContext:** Die Regel des Nutzers (10 in 2 s) zählt die Läufe eines Statements in einem Context (einer Anfrage). Abweichend vom Plan, beim E2E gefunden: Global gezählt bekam bei einer App unter Last oder einem Polling-Job jedes Statement das Abzeichen.

**Zuordnung zur Verbindung** (`AppConnectionMatch`): neues optionales Feld `ConnectionProfile.AppEnvironment`; erst über den Umgebungsnamen der Kommandozeile (`-environment=x`, `--environment x`, `/environment=x`, Groß-/Kleinschreibung egal), sonst über `DataSource` (EZConnect, Connect-Descriptor oder TNS-Alias gegen Host/Port/Service bzw. Alias) – nur wenn genau eine passt, sonst wählt der Nutzer und kann die Umgebung an der Verbindung merken. Umgebungsvariablen (`ASPNETCORE_ENVIRONMENT`) sind von außen nicht lesbar.

**Nachsehen in der Datenbank** (`ISchemaReader.GetCursorAsync`): `V$SQL` per `SQL_ID`, die FerretSharp aus dem exakten Text berechnet (ADR 0012), summiert über alle Children, und der Plan des zuletzt benutzten Child aus `V$SQL_PLAN_STATISTICS_ALL` – auf der Explorer-Session, reines SELECT (Lesesperre, `ReadOnlyTests`). Ohne Rechte ein Hinweis mit dem Grant. Die UI sagt, dass `V$SQL` instanzweit zählt und gemessene Zahlen je Schritt nur mit Statistik da sind.

**Eigenes Projekt `FerretSharp.AppTrace`** (net10.0, plattformneutral) für die EventPipe-Quelle (`EventPipeTraceSource`) und das Lesen der Kommandozeile (Windows `NtQueryInformationProcess`, Linux `/proc`; `DiagnosticsClient.GetProcessInfo` ist nicht öffentlich). Der Core kennt nur `IAppTraceSource` und die rohen Events, die App registriert die Quelle. Gründe: TraceEvent (rund 8 MB mit nativen Teilen) kommt nicht in Core und UI; die echten Prozess-Tests (eine Test-App mit EF Core 8 starten, anhängen, `V$SQL` prüfen – `tests/FerretSharp.FakeEfApp`) laufen auch in der Linux-CI, die `FerretSharp.App` (WPF) nicht baut.

**UI:** `AppTraceService` (Singleton, nicht je Verbindung – ein Mitschnitt läuft weiter, während der Nutzer woanders ist) meldet Events höchstens alle 250 ms (eine App schickt Tausende Statements je Sekunde), alles andere sofort. Seite `AppStatementsPage` wie der Schema-Vergleich. Build-Werkzeuge (MSBuild, Compiler-Server, dotnet-CLI) sind in der Prozessliste ausgeblendet.

## Konsequenzen

- Nur lokale Prozesse des eigenen Benutzers. Apps auf dem Server bräuchten `dotnet-monitor` o. Ä. (Backlog). Eine App mit `DOTNET_EnableDiagnostics=0` lässt sich nicht anhängen (klare Meldung).
- Man sieht, was ab dem Anhängen passiert. Eine hart beendete App (Debuggen beenden) bricht den Strom mitten im Block ab – das gilt als Ende, nicht als Fehler.
- Trennen hängt nicht an der App (Nachtrag Review): Eine App am Breakpoint beantwortet den Stopp erst, wenn sie weiterläuft. Der Stopp läuft deshalb mit 3 s Zeitlimit, danach geht der Rest im Hintergrund weiter: FerretSharp liest den Strom bis zu seinem Ende und verwirft die Ereignisse, die Session wird entsorgt, sobald der Stopp zurückkommt. Den Strom nicht selbst schließen (so war es bis 2026-12-25): Die Runtime der App beendet die Session dann von sich aus, manchmal erst nach der Antwort auf den Stopp, und nimmt dem nächsten Mitschnitt die Ereignisauswahl weg; er bleibt für immer stumm (unter Linux nachgestellt, selten). Was auf eine angehaltene App wartet, läuft auf eigenen Threads (`BlockingWork`), nie im Pool: Vier angehaltene Apps zugleich blockierten sonst auch das Trennen. Kommandos an dieselbe App laufen nacheinander (`AppCommands`): Warteten zwei zugleich, während sie stand, beantwortete sie danach kein Anhängen mehr. Anhängen, Trennen und Beenden laufen in `AppTraceService` nacheinander, jeder Mitschnitt schreibt in seine eigene Auswertung.
- SQL-Texte können Literale enthalten (Raw SQL mit eingesetzten Werten): Sie bleiben im Speicher, nie im Log.
- `V$SQL`-Zahlen enthalten andere Sessions, die dasselbe Statement ausführen.
- EF Core vor 7 hat kein `CommandSource`: Herkunft „Unbekannt“, Lazy Loading und Zeiten funktionieren. .NET Framework (kein EventPipe) geht nicht.
- Ein Projekt mehr in der Solution; CI baut es auf Linux mit, Coverage zählt es.
- Nicht geprüft: Anhängen an eine App unter dem echten VS-Debugger (im Spike nur `NtSuspendProcess`, strenger als ein Breakpoint), zwei Sessions auf denselben Prozess.

## Nachtrag WP-45 (2026-12-24): die Stelle im Code

Zu jedem Statement zeigt der Mitschnitt die Stellen im Code der App, die es geschickt haben, mit Anzahl, Datei und Zeile. Spike, Messwerte und Entscheidungen des Nutzers: `docs/work-packages/wp-45-recording-source-line.md`.

- **Der Aufrufstapel kommt mit den Events** (EventPipe schickt ihn ohnehin mit, als Adressen). Gelesen wird er an `CommandExecuting`, `ConnectionOpening` und `SaveChangesStarting`, die dafür mit ContextId und CommandId zur festen Feldliste kommen: An `CommandExecuted` fehlt der Aufrufer, sobald der Treiber wirklich wartet.
- **Aus dem Stapel gehen nur Typ, Methode, Datei und Zeile weiter,** und nur von Projekten der App, nie Werte.
- **Methoden der Runtime:** Die Session verlangt zusätzlich die Ereignisse zu kompilierten Methoden, eine zweite, kurze Session beim Anhängen die schon kompilierten (Rundown). Er läuft immer, im Hintergrund und mit dem Zeitlimit des Anhängens.
- **Eigener Code** sind die Projekte aus der `deps.json` neben der App, Zeilen kommen aus ihren PDB-Dateien. FerretSharp liest dafür Dateien aus dem Ordner der App, lädt aber keine.
- **`TraceLog` statt `EventPipeEventSource`:** Nur darüber gibt TraceEvent den Stapel öffentlich heraus. Verworfen: der interne Zeiger auf das Rohereignis (bricht mit jeder Version) und ein eigener Leser des Formats.
- **Kosten:** rund 10 µs je Abfrage; beim Anhängen 0,2 s bei 13.000 Methoden, gut 1 s bei 70.000. Unter .NET 8 stand eine App dieser Größe dabei einmal rund 0,5 s, unter .NET 10 nicht auffällig.
- **Lieber keine Stelle als eine falsche:** Nennt die App ihre Methoden nicht (angehalten am Breakpoint), bekommt ein Statement mit einer unbekannten Methode auf dem Stapel keine Stelle.
- **Dateien der App** liest FerretSharp dort, wo die App läuft, auch von einer Netzwerkfreigabe: Von da hat der Nutzer sie gestartet. Pfade aus der PDB und Namen aus Metadaten führen dagegen nie auf eine Freigabe.
- **Grenzen:** Nach einem echten `await` ist der Aufrufer der Methode nicht mehr bekannt. Nach Hot Reload oder „Bearbeiten und Fortfahren“ können Zeilen geänderter Methoden falsch sein (nicht nachgestellt). Native AOT, Single-File-Apps und Code ohne PDB liefern keine Zeilen.

## Nachtrag R27 (2026-12-26): verlorene, abgebrochene und gelöschte

Befunde AS1–AS3, AS9 und AS10 in `docs/reviews/review-3.84.0-app-statements.md`. Wie die Seite es zeigt, ist ein Vorschlag (nicht bestätigt).

- **Feldliste:** neu `CommandCanceled` (wie `CommandError`, ohne Fehlermeldung) und `ContextDisposed` (nur ContextId). Weiter kein Connection-String, keine Parameter.
- **`CommandCanceled` kommt statt `CommandError`,** wenn die App ein Command abbricht, nie zusätzlich. Es zählt als Lauf mit seiner Zeit.
- **Oracles Provider hält sich nicht daran** (Oracle.EntityFrameworkCore 8, gemessen): Ein Abbruch per Token kommt als `CommandError` mit einer `TaskCanceledException`, ein abgelaufenes Zeitlimit mit ORA-01013. Neu in der Feldliste ist deshalb `Exception.HResult`, eine reine Zahl. Als Abbruch zählt 0x8013153B oder ORA-01013, nie der Text, der in der Sprache der App kommt.
- **`ExecuteDelete` hat eine eigene `CommandSource`.** Nur `ExecuteUpdate` ist ein anderer Name für `BulkUpdate`; oben unter „Auswertung“ stand beides unter `BulkUpdate`.
- **Grenze von EventPipe:** Die Runtime verwirft ein Ereignis über 64 KB, also ein Statement ab etwa 32.000 Zeichen, und was nicht mehr in den Puffer passt. Der Mitschnitt erkennt es daran, dass ein Command begann und nie endete, und nennt die Zahl. Kommt das Ende doch noch, nimmt er sie zurück. Die Aussage „9.000 Abfragen ohne Verlust“ oben gilt für kurze Texte.
- **Gescheiterter Stopp:** Lebt die App und kam der Stopp nicht durch, schließt FerretSharp den Strom doch selbst. Sonst liefe die Session weiter, und kein Anhängen käme mehr durch.
- **Prozess statt PID:** Angehängt wird nur, wenn die Startzeit zur Liste passt.
