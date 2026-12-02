# WP-94 PL/SQL im SQL-Editor ausführen (Stufe 1: Blöcke und CALL)

Branch `wp/94-plsql-execute` (von `main`), 2026-12-02. ADR 0053.

## Planung
Feature-Wunsch an den Nutzer (2026-12-02); Backlog „SQL-Editor, PL/SQL, Explain-Plan“, Stufe *Ausführen*. Vorher wies der SQL-Editor anonyme Blöcke und `CALL`/`EXEC` ab.
- Entschieden (Nutzer, 2026-12-02), vor dem Spike:
  - **Variante (b):** in der Session des Workspaces, in deren offener Transaktion, mit `ALTER SESSION DISABLE COMMIT IN PROCEDURE` und Savepoint davor, als Aktion im Undo-Stapel. Keine eigene PL/SQL-Session.
  - Auch auf Prod nach dem Entsperren, wie DML; gesperrt lehnt der Weg ab.
  - `DBMS_OUTPUT` schon in Stufe 1, nur die ersten N Zeilen mit Hinweis.
- **Spike** (`PlSqlBehaviorTests`, 32 Fälle, Oracle 23 Free): Die Einstellung stoppt nur gespeicherten Code, nicht COMMIT/ROLLBACK im anonymen Block und nicht DDL; erkennbar über die erzwungene Transaktions-ID; nach einem Abbruch kann Arbeit bleiben. Einzelheiten: `docs/roadmap.md` (WP-94), `.claude/rules/oracle-transactions.md`.
- Entschieden (Nutzer, 2026-12-02), nach dem Spike: (b) bleibt, dazu **Vorprüfung des Texts** und **Vergleich der Transaktions-ID** nach jedem Block; nach einem Abbruch immer zurück zum Savepoint davor.
- Entschieden (Nutzer, 2026-12-02, an einem echten Skript): Ein **`COMMIT;` direkt vor dem letzten `END;`** wird abgelehnt, markiert und mit „Ohne COMMIT ausführen“ angeboten; committen bleibt der Commit-Knopf. Ein `COMMIT` an anderer Stelle bleibt ohne Angebot abgelehnt.
- „Stufe 1 starten“: anonyme Blöcke und `CALL` im SQL-Editor; Stufe 2 (Prozedur mit Parameter-Dialog) bleibt in der Roadmap.

## Gebaut
- **Core, Vorprüfung:**
  - `SqlPlSql` (`Query/SqlEditor`): `ProblemOf` findet `COMMIT`, `ROLLBACK`, `SAVEPOINT`, `SET`, `TRUNCATE` und die DDL-Wörter von `SqlClassifier` (jetzt `internal`) am Anfang einer Anweisung (nach `;`, `BEGIN`, `THEN`, `ELSE`, `LOOP`, `EXCEPTION`, einem Label) – nicht nach einem Punkt, nicht in Strings, Kommentaren und gequoteten Namen. `SqlBlockProblem` mit Stelle und `ClosingCommit`; `WithoutClosingCommit` liefert den Text ohne das abschließende `COMMIT [WORK];`.
  - `SqlStatementInfo.BlockProblem`, `IsPlSql` (Block oder `CALL`), `Writes` (DML oder PL/SQL). `SqlAnalysis.Rejection`: abschließendes COMMIT (`SqlRejectClosingCommit`), anderes Problem mit dem Wort (`SqlRejectBlockEndsTransaction`), `EXEC`/`EXECUTE` mit Hinweis (`SqlRejectExec`); ein sauberer Block und `CALL` laufen.
  - `SqlScriptPlan`: `PlanProblem.Mark` (Stelle im Block) und `WithoutClosingCommit`; PL/SQL im gesperrten Workspace → `SqlPlanReadOnlyPlSql`; Prod-Bestätigung und „kein Schreiben vor DDL“ über `Writes`.
- **Core, Ausführen:**
  - `OracleSession.ExecutePlSqlAsync` (`internal`, `OracleSession.PlSql.cs`): nur Block oder `CALL` (`IsPlSqlStatement`, `StatementGuard.IsPlSql`), nur in offener Schreibtransaktion. Ein Roundtrip davor (`DISABLE COMMIT IN PROCEDURE`, `DBMS_OUTPUT.ENABLE(NULL)`, Transaktions-ID erzwingen), der Block, ein Roundtrip danach – auch nach Fehler und Abbruch, ohne Token – (`ENABLE COMMIT IN PROCEDURE`, Transaktions-ID, Ausgabe als CLOB bis `MaxOutputLines`, `DBMS_OUTPUT.DISABLE`). Andere ID → neue Transaktion mit neuem Beginn, NULL → keine mehr. Fehler als `PlSqlException` mit Ausgabe, „abgeschnitten“ und `TransactionEnded`.
  - `IDataEditor.ExecutePlSqlAsync` / `OracleDataEditor`: Savepoint `FS_PLSQL_n`, nach Fehler oder Abbruch zurück dorthin, außer die Transaktion endete (dann Stapel leeren; Abbruch danach → `PlSqlCancelledAfterTransactionEnded`). Ergebnis `PlSqlRun` mit `WriteAction` (`WriteActionKind.PlSql`, „PL/SQL-Block“ bzw. „CALL NAME“).
  - `WorkspaceManager.ExecutePlSqlAsync` lehnt im gesperrten Workspace ab.
- **UI:**
  - `StatementRunner.PlSqlAsync` (wie `WriteAsync`), `StatementOutcome.PlSql`; `SqlRun` mit `Output`, `OutputCut`, `TransactionEnded`.
  - `SqlView`: Blöcke laufen wie DML (Bestätigung auf Prod, Neuladen der Tabs danach); „Ohne COMMIT ausführen“ neben der Ablehnung; Marker an der Stelle des Problems; Ergebnis-Chip „ausgeführt“ bzw. „Transaktion beendet“; Warnung, wenn die Transaktion endete.
  - `PlSqlOutput` (Ausgabe unter dem Ergebnis, auch nach einem Fehler, kopierbar, Hinweis bei mehr Zeilen), `WriteOutcome.Label`.
  - Hilfe-Thema `HelpTopic.PlSql` (`PlSqlHelp`, `ShellState.ShowPlSqlHelp`), verlinkt neben der Ausgabe und neben einer Ablehnung eines Blocks.
  - `WorkspaceEditing.RedoBlocker`: Ein PL/SQL-Block wird nicht wiederholt (`Editing_RedoPlSql`).
- **Texte:** `QueryText.SqlReject*`/`SqlPlanReadOnlyPlSql`, `OracleText.PlSqlCancelledAfterTransactionEnded`, `DataText.PlSqlBlockAction`, `SqlEditorText.PlSql_*`/`Run_PlSql*`, `GridText.Editing_RedoPlSql`, `HelpText.PlSql_*` – Englisch und Deutsch; `QueryText.SqlRejectPlSql` entfernt.
- **Tests:**
  - `ReadOnlyTests`: der PL/SQL-Weg nimmt Block und `CALL`, nichts anderes, und nichts, was die Transaktion beendet; nur er nimmt PL/SQL; `ExecutePlSqlAsync` ist `internal`; Sperre vor der Session.
  - `SqlPlSqlTests` (Erkennen, abschließendes COMMIT, Plan mit Stelle und Angebot, gesperrt, Binds, Prod, vor DDL).
  - Integration `PlSqlExecutionTests` (8): Ausgabe und Rücknahme, ORA-00034 behält die Transaktion, Fehler mit Ausgabe, dynamisches COMMIT mitten im und am Ende des Blocks, Abbruch ohne Rest, Ausgabe abgeschnitten, gesperrte Session.
  - `StatementRunnerTests` (3 Fälle PL/SQL), `FakeDataEditor.ExecutePlSqlAsync`.

## E2E (2026-12-02, eigener Container, Testinstanz)
- Geprüft: Block mit INSERT und `DBMS_OUTPUT` (leere Zeile bleibt leer), `CALL`, `COMMIT` mitten im Block (abgelehnt und markiert, ohne Angebot), `COMMIT;` vor `END;` mit `/`-Zeile (Angebot, läuft ohne, Transaktion bleibt offen), `EXECUTE IMMEDIATE 'COM' || 'MIT'` (Warnung, Stapel leer, neue Transaktion offen), ↶ eines Blocks und ↷ gesperrt mit Grund, Hilfe aus dem Link neben der Ausgabe. Log ohne `[WRN]`/`[ERR]`.
- **Gefunden:** Nach Ctrl+Enter blieben „Ausführen“, „Skript“ und „Ohne COMMIT ausführen“ deaktiviert, bis etwas anderes neu renderte – `StartOnceAsync` setzte `_starting` erst nach dem letzten Rendern zurück (schon vor WP-94, mit dem neuen Knopf aufgefallen: ein echter Klick kam nur als `pointerdown`/`pointerup` an). Behoben: neu rendern im `finally`.
- Nicht mit echter Eingabe: der Klick auf „Ohne COMMIT ausführen“ nach dem Fix (Windows holte das Fenster nicht nach vorn) – per CDP geprüft; ein gesperrter Prod-Workspace nur in den Unit-Tests.
- Leertext des Editors nennt jetzt PL/SQL-Blöcke.

## Vorschläge, bestätigt (Nutzer, 2026-12-02)
- Höchstens 10.000 Zeilen `DBMS_OUTPUT`.
- ↷ wiederholt keinen PL/SQL-Block.
- `EXEC`/`EXECUTE` abgelehnt statt umgeschrieben.

## Offen
- Stufe 2 (Prozedur aufrufen: Parameter-Dialog, OUT-Werte, `SYS_REFCURSOR`) und Kompilieren über den Schemaweg: `docs/roadmap.md`.
- Bekannte Lücke dynamisches SQL (ADR 0053, Hilfe).

## Zu testen
- Block mit `INSERT` und `DBMS_OUTPUT.PUT_LINE`: Ausgabe, Tabs neu, ↶ nimmt ihn zurück, ↷ sagt „neu ausführen“.
- Block mit `COMMIT;` am Ende: Ablehnung, Markierung, „Ohne COMMIT ausführen“, danach Commit über die Statusleiste.
- `EXECUTE IMMEDIATE 'COMMIT'` im Block: Warnung „Transaktion beendet“, Undo-Stapel leer.
- Gesperrter Prod-Workspace: Ablehnung mit Entsperren-Link; entsperrt: Prod-Bestätigung.
