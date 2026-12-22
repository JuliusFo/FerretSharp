# WP-94 PL/SQL im SQL-Editor ausführen (Stufe 1: Blöcke und CALL) → Release 3.73.0

Branch `wp/94-plsql-execute` (von `main`), 2026-12-02, Release 3.73.0. ADR 0053.

## Planung
Feature-Wunsch an den Nutzer (2026-12-02); Backlog „SQL-Editor, PL/SQL, Explain-Plan“, Stufe *Ausführen*. Vorher wies der SQL-Editor anonyme Blöcke und `CALL`/`EXEC` ab.
- Entschieden (Nutzer, 2026-12-02), vor dem Spike:
  - **Variante (b):** in der Session des Workspaces, in deren offener Transaktion, mit `ALTER SESSION DISABLE COMMIT IN PROCEDURE` und Savepoint davor, als Aktion im Undo-Stapel. Keine eigene PL/SQL-Session.
  - Auch auf Prod nach dem Entsperren, wie DML; gesperrt lehnt der Weg ab.
  - `DBMS_OUTPUT` schon in Stufe 1, nur die ersten N Zeilen mit Hinweis.
- **Spike** (`PlSqlBehaviorTests`, 32 Fälle, Oracle 23 Free): Die Einstellung stoppt nur gespeicherten Code, nicht COMMIT/ROLLBACK im anonymen Block und nicht DDL; erkennbar über die erzwungene Transaktions-ID; nach einem Abbruch kann Arbeit bleiben. Einzelheiten (bis R10 in der Roadmap; R10 kürzte den Spike auf die Fälle, die kein Test des eigenen Wegs abdeckt, Review 3.75.0 C14) und `.claude/rules/oracle-transactions.md`:
    - **Gestoppt** (ORA-00034, die Arbeit des Aufrufs geht zurück, die offene Transaktion bleibt): COMMIT/ROLLBACK in **gespeichertem** Code – Prozeduren (auch per `CALL`), Prozeduren mit `PRAGMA AUTONOMOUS_TRANSACTION`, Trigger mit eigener Transaktion; dort auch `SAVEPOINT` und `ROLLBACK TO SAVEPOINT`.
    - **Nicht gestoppt:** COMMIT/ROLLBACK im **anonymen Block selbst** (auch `EXECUTE IMMEDIATE 'COMMIT'`, `DBMS_TRANSACTION.COMMIT`); **DDL aus PL/SQL** (`EXECUTE IMMEDIATE`, `DBMS_SQL.PARSE`, auch in einer gespeicherten Prozedur) committet wie immer; `ROLLBACK TO SAVEPOINT` im anonymen Block auf einen Savepoint des Workspaces geht durch; der Block kann `ENABLE COMMIT IN PROCEDURE` selbst wieder einschalten. Die Einstellung schützt also genau den Hauptfall von Stufe 1 (anonymer Block im Editor) nicht.
    - **Erkennen:** Transaktions-ID vor dem Block erzwingen (`DBMS_TRANSACTION.LOCAL_TRANSACTION_ID(TRUE)`), danach vergleichen – nach Commit, Rollback oder DDL anders bzw. NULL, der Savepoint davor ist weg (ORA-01086). Ein `ROLLBACK TO SAVEPOINT` im Block auf einen älteren Savepoint sieht man so nicht.
    - `ALTER SESSION DISABLE COMMIT IN PROCEDURE` per `EXECUTE IMMEDIATE` im Block wirkt schon für den Rest dieses Blocks (kein eigener Roundtrip nötig). Ein Fehler im Block nimmt nur dessen eigene Arbeit zurück.
    - **Abbruch** (`OracleCommand.Cancel`): SQL und reines PL/SQL stoppen sofort, ORA-01013, Arbeit zurück. `DBMS_SESSION.SLEEP` ignoriert den Break, läuft zu Ende, ODP.NET meldet trotzdem ORA-01013 – und die Arbeit des Blocks **bleibt**. Eine Schleife kurzer Abfragen lief ebenfalls zu Ende (20 s), dann ORA-01013, Arbeit weg. Folge: nach einem Abbruch immer zum Savepoint vor dem Block zurück.
    - `DBMS_OUTPUT.GET_LINES` liefert die fertigen Zeilen einmal, auch die vor einem Fehler; eine angefangene Zeile (`PUT` ohne `NEW_LINE`) nicht.
- Entschieden (Nutzer, 2026-12-02), nach dem Spike: (b) bleibt, dazu **Vorprüfung des Texts** und **Vergleich der Transaktions-ID** nach jedem Block; nach einem Abbruch immer zurück zum Savepoint davor.
- Entschieden (Nutzer, 2026-12-02, an einem echten Skript): Ein **`COMMIT;` direkt vor dem letzten `END;`** wird abgelehnt, markiert und mit „Ohne COMMIT ausführen“ angeboten; committen bleibt der Commit-Knopf. Ein `COMMIT` an anderer Stelle bleibt ohne Angebot abgelehnt.
- „Stufe 1 starten“: anonyme Blöcke und `CALL` im SQL-Editor; Stufe 2 (Prozedur mit Parameter-Dialog) bleibt in der Roadmap.
- Vorschläge aus Stufe 1, vom Nutzer am 2026-12-02 bestätigt: höchstens 10.000 Zeilen `DBMS_OUTPUT`; ↷ wiederholt keinen PL/SQL-Block (↶ nimmt ihn über seinen Savepoint zurück); `EXEC`/`EXECUTE` bleibt abgelehnt (Hinweis auf `BEGIN … END;`/`CALL`) statt umgeschrieben.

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

## Nachtrag: Code-Review (2026-12-02)
Eigener Reviewer-Agent über den Branch, zwei Durchgänge über die Fixes. Entscheidung des Nutzers zu beiden Runden: „Alle beheben“ bzw. „Alle drei beheben“ – damit auch die Vorschläge zu 1 (Grid-Schreibvorgänge vergessen, Ausstehendes bleibt) und 3 (Grenze 1.000.000 Zeichen) angenommen.

- **1 (M) Grid-Schreibvorgänge nach dynamischem Ende der Transaktion:** Sie blieben als „geschrieben“ gezählt, obwohl offen ist, ob Oracle sie committet oder zurückgerollt hat – der nächste Commit arbeitete mit diesem falschen Stand weiter. Behoben: `ChangeTracker.ForgetFlushed`, `WorkspaceEditing.TransactionEndedOutside`; Ausstehendes an nur geänderten Zeilen bleibt (prüft gegen den geladenen Wert), an eingefügten und gelöschten Zeilen wird es verworfen und gezählt (`Editing_PendingDroppedWithTransaction`).
- **2 (M) `$END` der bedingten Kompilierung:** Ein `COMMIT` direkt danach wurde nicht erkannt. Behoben in `SqlPlSql.StartsStatement`, Fälle in `SqlPlSqlTests` und `ReadOnlyTests`.
- **3 (M) Zeilengrenze allein reichte nicht:** 10.000 Zeilen à 32.767 Byte ≈ 300 MB in einem nicht abbrechbaren Roundtrip. Behoben: zusätzlich 1.000.000 Zeichen (`PlSqlRun.MaxOutputChars`), abgeschnitten an einer ganzen Zeile, Hinweis nennt beide Grenzen.
- **4 (K) DDL über dynamisches SQL:** Explorer und Tabs kannten das neue Schema nicht. Behoben: Endet die Transaktion, lädt `SqlView` das Schema neu (`FinishAsync`). E2E: `CREATE TABLE` im Block → „Schema neu geladen“, Tabelle im Explorer.
- **5 (K) Doku:** ADR 0053 und Hilfe nennen Session-Einstellungen über dynamisches SQL (`ALTER SESSION`, `DBMS_APPLICATION_INFO`) als Lücke.
- **6 (K) Kommentar zu `MaxOutputLines`:** nannte die Grenze noch Vorschlag – korrigiert.
- Verdacht `\r` als Zeilenende in einem `--`-Kommentar: nicht geändert, Monaco vereinheitlicht Zeilenenden.
- **A (zweiter Durchgang, aus Fix 3) Emoji in der Ausgabe:** `WRITEAPPEND` zählt auf dem CLOB UTF-16-Einheiten, `LENGTH` Zeichen – die Zeile `a😀b` kam als `a😀` an (Integrationstest nachgestellt, kein Fehler, nur abgeschnitten). Behoben: `LENGTH2`, die Zeichengrenze zählt UTF-16-Einheiten wie .NET.
- **B (zweiter Durchgang, aus Fix 1) geschrieben geänderter Primärschlüssel:** Die Zeile blieb unter dem neuen Schlüssel mit Ausstehendem – nach einem Rollback unsichtbar, aber gezählt. Behoben: `RowChange.LoadedKey`, solche Zeilen werden verworfen und gezählt (Text der Meldung ergänzt).
- **C (zweiter Durchgang, aus Fix 1) doppeltes Neuladen:** Die Tabs luden in `TransactionEndedOutside` und im `FinishAsync` danach. Behoben: nur noch im `FinishAsync`; `StatementRunnerTests` zählt die Reload-Befehle.
- Vorher schon da (Redo-Sperre nur an den Knöpfen, kein Abbruch über ein hängendes VPN nach dem Block, Oracle-Fehlertext mit Werten im Prod-Log, `FinishAsync` fällt bei einer unerwarteten Ausnahme aus): auf Wunsch des Nutzers in `docs/backlog.md`.
- Nicht in der App geprüft: das Grid-Szenario von 1/B/C (nur Core- und UI-Tests); in der App geprüft: 4 und der Hinweis von 3.

## Offen
- Stufe 2 (Prozedur aufrufen: Parameter-Dialog, OUT-Werte, `SYS_REFCURSOR`) und Kompilieren über den Schemaweg: „Stufe 2“ am Ende dieser Datei.
- Bekannte Lücke dynamisches SQL (ADR 0053, Hilfe).

## Zu testen
- Block mit `INSERT` und `DBMS_OUTPUT.PUT_LINE`: Ausgabe, Tabs neu, ↶ nimmt ihn zurück, ↷ sagt „neu ausführen“.
- Block mit `COMMIT;` am Ende: Ablehnung, Markierung, „Ohne COMMIT ausführen“, danach Commit über die Statusleiste.
- `EXECUTE IMMEDIATE 'COMMIT'` im Block: Warnung „Transaktion beendet“, Undo-Stapel leer.
- Gesperrter Prod-Workspace: Ablehnung mit Entsperren-Link; entsperrt: Prod-Bestätigung.

## Stufe 2 – Prozedur aufrufen (geplant)
Vorschlag (nicht bestätigt):
- **Stufe 2 – Prozedur aufrufen:** Parameter-Dialog aus `PlSqlSubprogram`, der Block entsteht in `Core/Query` mit Binds; OUT-Werte, `SYS_REFCURSOR` als Grid; zuerst nur skalare Typen. Läuft über denselben Weg (`ExecutePlSqlAsync`).
- Kompilieren (`CREATE OR REPLACE PROCEDURE/PACKAGE…`) läuft über den Schemaweg ohne Transaktion und bleibt eine eigene Stufe im Backlog.
