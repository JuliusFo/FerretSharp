# Fix: Datenbankfehler im Log der Sammelstellen nur mit Fehlercodes → Release 3.77.0

Aus dem Backlog, Abschnitt „Aus dem Schreibweg-Review 3.75.0 offen (R11)“ (Code-Review R11, vorher schon da): Eine `DatabaseException`, die an `RunDbAsync` vorbei bis zum `LogError` der Shell durchschlägt, loggte auf Prod den vollen Text – Oracle 23 schreibt Spaltenwerte in die Meldung (R11 A17). Auftrag des Nutzers 2026-12-09 („Ja, R11 fixen“). Branch `fix/shell-log-redaction` von `main`.

## Befund
Nicht nur die Shell: Jede Stelle, die eine Ausnahme ohne ihre Verbindung loggt, schrieb `Exception.ToString()` samt Meldung und innerer Treiber-Ausnahme ins Log.
- `Shell.Failed` (Aktionen, Tastenkürzel, Befehlspalette).
- Die ErrorBoundary eines Tabs: Blazors `WebViewErrorBoundaryLogger` schreibt den ganzen Text als **Meldung** (nicht als Ausnahme) – an jeder Schwärzung vorbei, die nur die Ausnahme ansieht.
- Die letzten Netze im App-Host: `DispatcherUnhandledException`, `TaskScheduler.UnobservedTaskException`, `AppDomain.UnhandledException`, dazu rund 60 weitere `Log…(ex, …)`.

Ein Weg mit Zeilenwerten dorthin ist heute nicht bekannt; `RunDbAsync`/`QueryErrorLog` und der `StatementRunner` schwärzen auf Prod schon.

## Gebaut
- `Core/Connections/LoggedErrors.ForLog(exception)`: gibt die Ausnahme selbst zurück, wenn keine Meldung der Kette aus der Datenbank stammt; sonst einen Stellvertreter, dessen Text (`ToString`, das schreibt Serilog) Typen und Stacktraces der ganzen Kette hält, bei einer Meldung aus der Datenbank nur deren Codes. „Aus der Datenbank“: eine `DatabaseException` mit Code oder jede Meldung mit `ORA-nnnnn`/`PLS-nnnnn` (Treiber-Ausnahme, `OracleStatementException`). Eine andere Meldung der Kette, die den Text einer solchen `DatabaseException` wiederholt (Wrapper, `AggregateException`), bekommt an dessen Stelle die Codes – `OracleErrors.Translate` nimmt das Präfix `ORA-nnnnn:` ab, eine Kopie trägt also keinen Code (Code-Review, s. Nachtrag). Ein Stellvertreter kommt unverändert zurück (Boundary loggt, die Senke sieht ihn noch einmal).
- App: `RedactingLogSink` vor der Log-Datei – jede geloggte Ausnahme läuft durch `ForLog`, egal wer loggt. Die Datei-Senke ist ein eigener innerer Logger (`MinimumLevel.Verbose`, die Stufen filtert der äußere), die Senke entsorgt ihn.
- UI: `ErrorBoundaryLog` ersetzt Blazors `IErrorBoundaryLogger` (`Services.Replace` nach `AddWpfBlazorWebView`) und loggt die Ausnahme als Ausnahme, nicht als Text.
- `DatabaseException.HasOracleCode`/`CodesIn` (intern) für dieselbe Erkennung wie `LogText`.

**Entscheidung des Nutzers (2026-12-09, „Überall lassen“):** Die Sammelstellen schwärzen auf **jeder** Verbindung, nicht nur auf Prod – sie kennen die Verbindung nicht. Auf Test geht dort also der Text eines Datenbankfehlers verloren (Code, Typ und Stack bleiben). Fehlgeschlagene Statements mit Verbindung (`QueryErrorLog`, SQL-Verlauf) loggen auf Test weiter den ganzen Text. Verworfen: die Fehler an der Session als „Prod“ markieren und nur markierte schwärzen – das ginge durch jeden Weg, der eine Session öffnet, und eine vergessene Markierung ließe auf Prod still wieder Werte ins Log.

## Nicht geändert
- Log-Zeilen, die eine Fehlermeldung als **Parameter** schreiben (`AutoReconnect`, `SchemaCompareService`, `SinceLastVisitService`, `WorkspaceLifecycle.Schema`): Verbindungs- und Dictionary-Fehler, keine Zeilenwerte. Die Senke sieht nur die Ausnahme, nicht den Text der Meldung.
- Meldung in der Statusleiste (`Shell.Failed` → `Notify(ex.Message)`) und der Fehlerdialog: bleiben vollständig (Entscheidung des Nutzers zu R11 A17: Dialog vollständig).

## Tests
- `LoggedErrorsTests` (Core): Codes statt Text mit Stacktrace; Kette aus Wrapper mit kopierter Meldung, `DatabaseException` und Treiber-Ausnahme; Wrapper und `AggregateException` mit der Meldung in der Form von `Translate` (ohne Präfix, über `CleanMessage`) und einem anderen Fehler; Fehler ohne Datenbanktext unverändert; Stellvertreter unverändert.
- `ErrorBoundaryLogTests` (UI): Die Boundary loggt einen Datenbankfehler als Ausnahme und ohne Werte, weder in Meldung noch Ausnahme.
- `RedactingLogSink` ohne Unit-Test (kein Testprojekt für die App, Backlog); geprüft: App mit `--data-dir` gestartet und beendet, das Log schreibt über die Senke wie vorher.

## Nicht geprüft
- Ein echter Datenbankfehler, der bis zur Shell oder Boundary durchschlägt, im E2E – es gibt keinen bekannten Weg dorthin.

## Nachtrag: Code-Review (2026-12-10)
Unabhängiger Reviewer, Befunde nachgeprüft. Entscheidung des Nutzers: alle Punkte beheben.
- **#1 (S) – behoben:** `OracleErrors.Translate` nimmt das Präfix `ORA-nnnnn:` ab; eine Hülle, die die Meldung kopiert (`AggregateException` aus `UnobservedTaskException`, `new X("…: " + db.Message, db)`), trug den Wert (ORA-01722 auf Oracle 23) ohne erkennbaren Code ins Log, auf jeder Verbindung. `LoggedErrors` ersetzt jetzt jede wörtliche Kopie der Meldung einer `DatabaseException` der Kette durch deren Codes (längste zuerst, Platzhalter, danach Code-Prüfung des Rests). Die Tests bauten die Meldung mit Präfix – eine Form, die `Translate` nie erzeugt; jetzt über `CleanMessage`, beide neuen Fälle scheitern ohne den Fix.
- **#2 (K) – behoben:** `RedactingLogSink` übernimmt `TraceId`/`SpanId` des Events.
- **#3 (K) – behoben:** Die Falle steht auch in `.claude/rules/connections.md` (lädt für `Core/Connections`).
- **#4 (K) – behoben:** Verweis in `r11-review-write-path.md` zeigt auf dieses Protokoll.
- **Zweiter Durchgang** (derselbe Reviewer): #1–#4 decken ihren Befund, nichts kaputt; Überlappung, Verschachtelung und Kopien von `Display` nachgestellt. Neu: Platzhalter als rohe Private-Use-Zeichen im Quelltext – behoben (`\uE000`-Escapes). Bleibt: eine gekürzte oder umformatierte Kopie erkennt die Ersetzung nicht; heute gibt es keine.
