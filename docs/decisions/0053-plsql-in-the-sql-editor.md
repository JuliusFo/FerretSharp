# ADR 0053: PL/SQL-Blöcke und CALL im SQL-Editor – eigener enger Weg in der Transaktion des Workspaces

- Status: akzeptiert
- Datum: 2026-12-02
- Paket: WP-94 (`docs/work-packages/wp-94-plsql-execute.md`)

## Kontext

Der SQL-Editor wies anonyme Blöcke und `CALL`/`EXEC` ab (`QueryText.SqlRejectPlSql`): PL/SQL kann selbst committen, zurückrollen und DDL ausführen, und keiner der drei Wege aus ADR 0006/0019 nimmt es an. Der Nutzer hat Debug-Blöcke wie „Zeile einfügen, Ergebnis mit `DBMS_OUTPUT` ausgeben, `COMMIT;`“, die er bisher in einem anderen Werkzeug laufen ließ.

Der Spike (`PlSqlBehaviorTests`, Oracle 23 Free, ODP.NET managed, 32 Fälle; Ergebnisse in `docs/work-packages/wp-94-plsql-execute.md` und `.claude/rules/oracle-transactions.md`) zeigte:
- `ALTER SESSION DISABLE COMMIT IN PROCEDURE` stoppt mit ORA-00034 nur **gespeicherten** Code (Prozeduren, auch mit `PRAGMA AUTONOMOUS_TRANSACTION`, Trigger mit eigener Transaktion).
- **Nicht** gestoppt werden COMMIT/ROLLBACK im anonymen Block selbst, auch dynamisch, und DDL aus PL/SQL.
- Was durchrutscht, zeigt die vor dem Block erzwungene Transaktions-ID: Danach ist sie anders oder NULL.
- Nach einem Abbruch (ORA-01013) kann die Arbeit des Blocks bleiben (`DBMS_SESSION.SLEEP` ignoriert den Break).

## Entscheidung (Entscheidungen des Nutzers, 2026-12-02)

- **Variante (b):** Der Block läuft in der Session des Workspaces, in dessen offener Schreibtransaktion – er sieht deren nicht committete Änderungen und wartet nicht auf ihre Sperren. Keine eigene PL/SQL-Session.
- **Ein vierter Weg:** `OracleSession.ExecutePlSqlAsync` ist `internal` wie Schreib- und Schemaweg und nimmt nur einen anonymen Block (`BEGIN`/`DECLARE`) oder ein `CALL` ohne `;` (`IsPlSqlStatement`), nur in einer offenen, nicht gesperrten Transaktion. Lese-, Schreib- und Schemaweg nehmen kein PL/SQL; `ReadOnlyTests` halten beides fest. Die Lesesperre bleibt unberührt.
- **Drei Netze:**
  1. **Vorprüfung des Texts** (`SqlPlSql.ProblemOf`, über den Tokenizer): `COMMIT`, `ROLLBACK`, `SAVEPOINT`, `SET`, `TRUNCATE` und die DDL-Wörter des Klassifizierers (auch `ALTER`, damit `ALTER SESSION`) am Anfang einer Anweisung des Blocks werden abgelehnt – nicht in Strings, Kommentaren, gequoteten Namen und nicht nach einem Punkt (`DBMS_TRANSACTION.COMMIT` ist ein Aufruf und fällt unter Netz 3).
  2. **`DISABLE COMMIT IN PROCEDURE`** in einem Roundtrip vor dem Block (mit `DBMS_OUTPUT.ENABLE(NULL)` und der erzwungenen Transaktions-ID), `ENABLE COMMIT IN PROCEDURE` in einem Roundtrip danach – auch nach Fehler und Abbruch, mit `CancellationToken.None`.
  3. **Vergleich der Transaktions-ID** nach jedem Block: anders → die Session führt eine neue Transaktion (neuer Beginn), NULL → keine offene mehr. Der Editor leert dann den Undo-Stapel, lädt die offenen Tabs neu und meldet deutlich, dass die Transaktion endete. Geschriebene Grid-Änderungen verfolgt die App danach nicht mehr (`ChangeTracker.ForgetFlushed`): ob sie festgeschrieben oder verworfen sind, weiß niemand – wieder ausstehend würden sie doppelt geschrieben. Ausstehendes an nur geänderten Zeilen bleibt und prüft beim Schreiben gegen die geladenen Werte. Das Schema lädt neu, weil DDL eine der Ursachen sein kann (Review WP-94).
- **Abschließendes `COMMIT;`:** Steht es direkt vor dem letzten `END;` und ist es das einzige Problem, lehnt die Vorprüfung ab, markiert es und bietet „Ohne COMMIT ausführen“ an; festschreiben bleibt der Commit-Knopf. Ein `COMMIT` an anderer Stelle bleibt abgelehnt, ohne Angebot.
- **Savepoint davor, Rücknahme nach Fehler und Abbruch:** Der Editor setzt `FS_PLSQL_n` vor dem Block. Scheitert der Block oder wird er abgebrochen, geht er dorthin zurück (ORA-01013 sagt nicht, was übrig ist) – außer die Transaktion endete im Block; dann ist der Savepoint weg und der Stapel wird geleert.
- **Wie DML behandelt:** auch auf Prod nach dem Entsperren, ohne zusätzliche Rückfrage über die von DML hinaus (Prod-Bestätigung für Schreibendes, kein DML/PL/SQL vor DDL im selben Lauf); ein gesperrter Workspace lehnt ab.
- **`DBMS_OUTPUT`** schon in Stufe 1: nach dem Block in einem Roundtrip abgeholt (`GET_LINE`-Schleife in ein CLOB), auch nach einem Fehler, unter dem Ergebnis gezeigt, kopierbar.
- **Binds** über die SQL-Variablen, nur IN. Platzhalter wie `<NAME>` sind kein Bind.

Vorschläge von Claude, vom Nutzer am 2026-12-02 bestätigt:
- **Höchstens 10.000 Zeilen** `DBMS_OUTPUT` (`PlSqlRun.MaxOutputLines`), der Rest wird verworfen und das gesagt. Dazu (Review WP-94, mit „Alle beheben“ angenommen) **höchstens 1.000.000 Zeichen** (`MaxOutputChars`): Eine Zeile kann 32.767 Byte halten, die Zeilengrenze allein ließ rund 300 MB durch den Roundtrip danach, den niemand abbrechen kann.
- **Im Undo-Stapel als eigene Aktion** (`WriteActionKind.PlSql`, ohne Zeilenzahl): ↶ nimmt sie über ihren Savepoint zurück wie ein Statement, ↷ wiederholt sie **nicht** (ein Block kann bei der Wiederholung anderes tun; „im Editor neu ausführen“).
- **`EXEC`/`EXECUTE` werden abgelehnt** mit dem Hinweis auf `BEGIN … END;` oder `CALL`, statt sie wie SQL*Plus umzuschreiben.

## Folgen

- **Bekannte Lücke: dynamisches SQL.** Was der Block erst zur Laufzeit baut (`EXECUTE IMMEDIATE`, `DBMS_SQL`, `DBMS_TRANSACTION`) und DDL in aufgerufenen Prozeduren sieht die Vorprüfung nicht; Netz 3 merkt es erst danach – was davor in der Transaktion stand, ist dann festgeschrieben oder verworfen. Ebenso unsichtbar: ein dynamisches `ROLLBACK TO SAVEPOINT` auf einen älteren Savepoint des Workspaces (die ID bleibt gleich). Hilfe (`HelpTopic.PlSql`) und Meldung nennen das; für Prod bleibt die Empfehlung eines Users mit reinen SELECT-Grants.
- **Session-Einstellungen:** Dynamisches SQL kann auch die Session selbst ändern (`ALTER SESSION SET NLS_SORT/CURRENT_SCHEMA`, `DBMS_APPLICATION_INFO.SET_CLIENT_INFO` – dann erkennt die App den Workspace nicht mehr als Sperrhalter, ADR 0027). Undo nimmt das nicht zurück; die Hilfe sagt es (Review WP-94).
- Jeder Block kostet drei Roundtrips (davor, Block, danach) plus den Savepoint.
- Stufe 2 (Prozedur mit Parameter-Dialog, OUT-Werte, `SYS_REFCURSOR`) und Kompilieren über den Schemaweg bleiben eigene Stufen (`docs/work-packages/wp-94-plsql-execute.md`).

## Nachtrag (2026-12-07, Gesamt-Review 3.75.0, A9): autonome anonyme Blöcke

Gemessen (`PlSqlBehaviorTests.An_autonomous_anonymous_block_commits_past_disabled_commit_and_the_transaction_id_stays`): Ein anonymer Block darf selbst `PRAGMA AUTONOMOUS_TRANSACTION` deklarieren. Sein `COMMIT` (auch `EXECUTE IMMEDIATE 'COMMIT'`) läuft an `DISABLE COMMIT IN PROCEDURE` vorbei, und die Transaktions-ID des Workspaces bleibt gleich – Netz 3 sieht nichts, der Block stünde als rücknehmbar im Undo-Stapel, obwohl sein `DELETE` fest ist.
- Die Vorprüfung (`SqlPlSql.ProblemOf`) lehnt `PRAGMA AUTONOMOUS_TRANSACTION` irgendwo im Blocktext ab, auch in einer im Block deklarierten Prozedur; eigene Meldung (`SqlRejectAutonomousBlock`). Gespeicherter Code mit der Pragma bleibt wie bisher (ORA-00034 bei Commit).
- Die Hilfe nennt jetzt auch die Lücke `ROLLBACK TO SAVEPOINT` auf einen älteren Savepoint (`PlSql_Undo`).

## Nachtrag (2026-12-23, Tiefen-Review 3.83.0 SQL-Lauf, A32): Labels
Ein Block darf mit Labels beginnen (`<<name>> BEGIN …`, auch mehrere): Oracle nimmt ihn, der Editor zerschnitt ihn an seinen inneren `;`, und Ctrl+Enter führte ein Stück davon aus. `SqlClassifier.KindOf` sieht jetzt hinter die Labels; nur `BEGIN` und `DECLARE` dahinter sind PL/SQL, alles andere bleibt unbekannt. Die Vorprüfung des Texts gilt unverändert.
