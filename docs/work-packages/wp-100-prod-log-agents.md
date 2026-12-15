# WP-100 Nachlese zu WP-94 und WP-99: Prod-Log und Agenten → Release (offen)

Branch `wp/100-prod-log-agents` (von `main`), 2026-12-14. Kein ADR (kein neuer Weg zur Datenbank).

## Planung
Aus der Roadmap (Backlog-Priorisierung 2026-12-04):

Branch `wp/100-prod-log-agents`. Offene Punkte aus den Reviews der beiden zuletzt gebauten Pakete, die an den Invarianten (Prod-Log ohne Werte) oder an der Verlässlichkeit hängen. Backlog „Bekannte Fehler und Lücken“ und „SQL-Editor, PL/SQL, Explain-Plan“ (aus dem Code-Review von WP-94).
- ~~Oracle-Fehlertexte im Prod-Log~~ – erledigt in R11 (Review 3.75.0 Schreibweg, A17; Entscheidung des Nutzers 2026-12-08).
- **Zahlen im Agenten-Protokoll:** Der Gegenstand im Protokoll des Docks „Agenten“ hält das SQL von `run_select` ohne Text-Literale, Zahlen bleiben (`WHERE ID = 4711`); `.claude/rules/mcp.md` sagt „nie ein Zeilenwert“. Offen (Frage an den Nutzer): Zahl-Literale ebenfalls maskieren oder die Regel auf „keine Text-Literale“ fassen.
- **Agenten teilen eine Session:** Gibt ein Agent einen Aufruf auf, setzen `AgentRows`/`AgentDiagnostics` die Agenten-Session zurück, ein gleichzeitiger Aufruf eines anderen Agenten scheitert mit.
- **Skriptlauf nach unerwarteter Ausnahme:** In `SqlView.ExecuteAsync` (nur `finally`) fällt `FinishAsync` aus – Tabs und Schema laden nicht neu, auch nach DML.
- Wahlweise, klein: `RequestRedo` prüft den Sperrgrund selbst (`RefusedException` statt `InvalidOperationException`); JSON der Werkzeug-Antworten mit `UnsafeRelaxedJsonEscaping` (kein HTML, spart Zeichen).

## Bestandsaufnahme beim Start
- „Agenten teilen eine Session“ war schon behoben: R10 A10 (Commit `7b1a517f`) führte `ReadSession.ReadInTurnAsync` ein – Agenten einer Verbindung lesen nacheinander, zurückgesetzt wird nur, wenn der aufgegebene Aufruf die Session selbst hält; ein wartender Aufruf lässt den laufenden eines anderen Agenten in Ruhe. Nur aus Roadmap und Backlog ausgetragen.
- Die übrigen drei Punkte waren im Code noch offen.

## Entscheidungen
**Entschieden (Nutzer, 2026-12-14):**
- Zahlen im Agenten-Protokoll werden maskiert (nicht die Regel aufgeweicht), zusammen mit Kommentaren: `SqlRedaction.WithoutValues(sql, numbers: true)` wie die Diagnose auf Verbindungen mit ausgeblendeten Spalten. Gilt für alle Werkzeuge, deren Gegenstand SQL ist (`run_select`, `explain_plan`, `put_sql_in_editor`). Dafür steht auch eine Grenze wie `FETCH FIRST 10` als `***` im Dock.
- Plan mit allen Punkten freigegeben, auch die beiden wahlweisen.

**Vorschlag (nicht bestätigt), so gebaut:**
- `SqlRunEnd` (UI State, `State/Tabs`) entscheidet, was nach einem Lauf des SQL-Editors folgt (`Wrote`, `SchemaChanged` für den Hinweis, `ReloadSchema` für `FinishAsync`). Nach einer unerwarteten Ausnahme zählt das Statement, das gerade lief, als hätte es getan, was seine Art kann: DML oder PL/SQL hat womöglich geschrieben, DDL oder PL/SQL womöglich das Schema geändert; eine Abfrage nichts. `SqlView` fängt die Ausnahme, setzt den Laufzustand zurück, ruft `StatementRunner.FinishAfterErrorAsync` (zählt das laufende Statement, ruft `FinishAsync`; scheitert das, nur ein Log-Eintrag) und wirft die ursprüngliche Ausnahme weiter (`ExceptionDispatchInfo`) – der Fehlerdialog bleibt wie bisher. Den Hinweis „Skript angehalten“ gibt es in diesem Fall nicht, der Fehlerdialog sagt genug.
- `WorkspaceLifecycle.RequestRedo` sagt den Sperrgrund (`RedoBlocker`) als Hinweis, statt die Rückfrage zu öffnen; `WorkspaceEditing.RedoStatementAsync` prüft ihn und ob die Aktion noch die nächste ist (Statement oder Kopie) selbst und lehnt mit `RefusedException` ab – auch eine Bestätigung, die offen war, während sich die Historie änderte, erreicht den Editor nicht mehr.
- `FerretMcpServer` schreibt JSON mit `JavaScriptEncoder.UnsafeRelaxedJsonEscaping`: Umlaute, `'`, `+`, `<`, `&` kommen unverändert, Steuerzeichen und `"` bleiben escaped. Unsichtbare Format-Zeichen (Cf: U+200B, U+202E, U+00AD) escaped `FerretMcpServer.AnswerText` nach dem Serialisieren selbst – Entscheidung des Nutzers 2026-12-15 (Code-Review, zweiter Durchgang).

## Gebaut
- Core/Mcp: `AgentTools.Sql` über `SqlRedaction.WithoutValues(…, numbers: true)`; `FerretMcpServer.Json` mit dem entspannten Encoder (für den Test `internal`).
- UI: `SqlRunEnd`, `StatementRunner.FinishAfterErrorAsync`, `SqlView.ExecuteAsync`, `WorkspaceLifecycle.RequestRedo`, `WorkspaceEditing.RedoStatementAsync`.
- Werkzeug, nebenbei (kein Thema des Pakets, aber beim Linux-Lauf aufgefallen): `tools/linux/Test-Linux.ps1` mountet nichts mehr vom Host – Windows' `tar.exe` packt den Arbeitsstand in ein temporäres Archiv, `docker cp` bringt es in den Container. Der Repo-Mount ließ Docker Desktop bei jedem neuen Worktree nach der Dateifreigabe fragen (die drei Fixes davor hatten nur die zusätzlichen Mounts der Dateiliste entfernt). Dateinamen außerhalb von ASCII lehnt das Skript ab: `tar.exe` liest die Liste in der ANSI-Codepage und ließe sie still weg.
- Hilfe zu Agenten (Englisch/Deutsch), `docs/features.md`, `.claude/rules/mcp.md`, Roadmap, Backlog, `CHANGELOG.md`.
- Tests: `FerretMcpServerTests` (Gegenstand mit Zahl und Kommentar für `run_select` und `explain_plan`, Antwort ohne HTML-Escapes), `SqlRunEndTests`, `StatementRunnerTests.After_an_exception_left_a_run_the_statement_in_flight_still_reloads_the_tabs` (Gegenprobe: `catch` in `FinishAfterErrorAsync` entfernt – der Fall mit scheiterndem Nachladen scheitert), `StatementRunnerTests.A_plsql_block_runs_in_the_transaction_with_its_output_and_is_undone_but_not_redone` erweitert (Redo über `RequestRedo` und `RedoStatementAsync` abgelehnt; Gegenprobe: Prüfung in `RedoStatementAsync` entfernt – der Test scheitert).

## E2E (2026-12-14)
Testinstanz mit eigenem Container (`ferret-wp100`), Klicks per `SendInput` (`Test-InjectedInput.ps1` grün), Agent als kleiner Python-Client über `FerretSharp.exe --mcp --data-dir=…`.
- `run_select` mit `'Müller <A+B> & O''Brien'`, `4711` und Kommentar: Die Antwort trägt Umlaut, `<`, `+`, `&` und `'` ungeescaped. Das Dock „Agenten“ zeigt `SELECT '***' AS t, *** AS n FROM DUAL WHERE *** = *** /* *** */`, `explain_plan` ebenso ohne Zahlen.
- SQL-Editor, Skript UPDATE + SELECT: Ergebnis wie bisher, der offene Tab ADRESSE zeigt danach den neuen Wert.
- ↶ und ↷ eines Statements: Die Rückfrage „Statement erneut ausführen“ kommt wie bisher, danach ist der Wert zurück.
- PL/SQL-Block ausgeführt und zurückgenommen: ↷ gesperrt mit „Ein PL/SQL-Block wird nicht wiederholt – im SQL-Editor neu ausführen.“
- Nicht im E2E: der Weg nach einer unerwarteten Ausnahme im Skriptlauf und der Klick beim Neuzeichnen (beides lässt sich von außen nicht auslösen) – nur in den Unit-Tests (`SqlRunEndTests`, `StatementRunnerTests`).
- Gesehen am Rand (vorher schon so): Eine `settings.json` ohne die erwartete Struktur meldet im Log „ist leer“, obwohl sie Inhalt hat.

## Nachtrag: Code-Review (2026-12-15)
Eigener Reviewer-Agent über `d27175c1..851f6d9f`: keine S- oder M-Befunde, vier K. Entscheidung des Nutzers: „Alle, #2 als (a)“.
1. K – Linux-Lauf: `tar.exe` liest die Dateiliste in der ANSI-Codepage, ein Name mit Umlaut fiel still aus dem Archiv, der Exit-Code von tar ging in der Pipeline verloren (nachgestellt) → behoben: Archiv erst in eine Temp-Datei, Exit-Code geprüft, `docker cp` statt stdin; Namen außerhalb von ASCII stoppen den Lauf mit Meldung.
2. K – Der entspannte Encoder lässt unsichtbare Format- und Bidi-Zeichen aus Datenbankwerten roh durch (gemessen) → zunächst so gelassen (Variante a), mit der Begründung „das Modell liest dieselben Zeichen“; der zweite Durchgang zeigte, dass das nicht stimmt (siehe unten).
3. K – Fehlerweg in `SqlView.ExecuteAsync` ohne Test → behoben: `StatementRunner.FinishAfterErrorAsync` mit Test.
4. K – Kleinigkeiten (Leerzeichen im Test, verunglückter Satz in der Roadmap, Leerzeilen im Backlog, Linux-Fix fehlte unter „Gebaut“) → behoben.

Zweiter Durchgang über die Fix-Commits: alle vier Befunde abgedeckt, drei neue K. Entscheidung des Nutzers: „Alle drei, #5 als (b)“.
5. K – Die Begründung zu Punkt 2 war falsch: Die Werkzeugantwort ist JSON als Text, der Client entpackt ihn nicht – vorher las das Modell `\u202E`, jetzt das Zeichen selbst → behoben: `FerretMcpServer.AnswerText` schreibt Zeichen der Kategorie Cf als `\uXXXX` (Gegenprobe: ohne das Escapen scheitert `An_answer_keeps_umlauts_and_signs_as_they_are_and_escapes_what_json_must_or_hides`).
6. K – Die ASCII-Prüfung im Linux-Lauf nahm `-match` (ohne Groß/Klein, KELVIN SIGN rutschte durch; tar hätte es trotzdem abgefangen) → behoben: `-cmatch`.
7. K – Ohne `--rm` blieb ein Container liegen, wenn das Terminal geschlossen wurde → behoben: Label `ferretsharp-linux-test`, der nächste Lauf entfernt gestoppte Reste (laufende nicht – die können zu einem anderen Worktree gehören).

- Vorher schon da, in den Backlog: `FlashAsync` vor dem `try` in `SqlView.ExecuteAsync`; Oracles Fehlertext im Agenten-Protokoll kann Bezeichner des Agenten enthalten.

## Offen
- Nichts aus dem Paket. `run_script` auf Prod bleibt, wie der Nutzer am 2026-12-04 entschieden hat (Backlog).
