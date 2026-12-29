---
paths:
  - "src/FerretSharp.Core/Oracle/**"
  - "src/FerretSharp.Core/Data/ChangeTracker*"
  - "src/FerretSharp.Core/Data/RowIndex*"
  - "src/FerretSharp.Core/Data/DataEditing*"
  - "src/FerretSharp.Core/Data/EditHistory*"
  - "src/FerretSharp.Core/Data/WriteLog*"
  - "src/FerretSharp.Core/Workspaces/**"
  - "src/FerretSharp.Core/Design/**"
  - "src/FerretSharp.UI/State/Workspaces/**"
---

# Transaktionen, Sperren und DDL in Oracle

Modell der Änderungen (Pending → Flushed → Committed, Undo-Stapel, Schemaweg): `docs/architecture.md` 1.6, ADR 0006/0007/0018/0019.

## Transaktionen und Sperren
- Uncommittetes Update in Workspace A blockiert ein Update derselben Zeile in B. Ein normales `UPDATE` wartet unbegrenzt; `ORA-00054` gibt es nur bei `NOWAIT`. Deshalb `FOR UPDATE WAIT n` (→ `ORA-30006`, in Oracle 23 `ORA-00054`) und Schreibproblem-Dialog mit den Sperrhaltern (`GetLockHoldersAsync`: `V$LOCKED_OBJECT`/`V$SESSION`, falls Rechte vorhanden – ein Entwicklerbenutzer darf sie meist nicht lesen, ORA-00942).
- Concurrency-Check über die Werte, die das Sperr-SELECT liefert, verglichen in .NET (`OracleDataEditor`) – nicht über `ORA_ROWSCN` (nur zuverlässig bei `ROWDEPENDENCIES`-Tabellen).
- **Fremde Werte erkennt nur das erste Sperren einer Zeile.** Danach ist sie die eigene, und jeder gelesene Wert wird zur Referenz (`Adopt`), ein DELETE vergleicht nichts mehr. Was in derselben Zeile später noch geschrieben werden soll, gehört deshalb schon in den ersten Vergleich (`ChangeTracker.UpdateOf`; `fix-foreign-changes-overwritten.md`).
- LOBs im Sperr-SELECT: ganz nur, wenn ein ganzer Wert erwartet wird und die Länge stimmt, sonst Vorschau und Länge (`IWriteSession.LockAsync`).
- Lange offene Transaktionen halten Locks und Undo. Die Statusleiste zeigt „Tx seit X · N ausstehend · M geschrieben“ und warnt ab 10 min.
- Prod im gesperrten Zustand: `SET TRANSACTION READ ONLY` (Oracle erzwingt das selbst). Snapshot-Semantik, Entscheidung des Nutzers (WP-08, ADR 0006): Jede neue Abfrage (erste Seite: Tab öffnen, Filter, Sortierung, F5) startet einen neuen Snapshot, weitere Seiten bleiben darin; nach Rollback neu. Bei ORA-01555, ORA-01466 (DDL nach Snapshot-Beginn, auch noch ~1 s danach) und ORA-08176 (erstes Segment einer Tabelle mit verzögerter Segment-Erzeugung) automatisch neu starten und wiederholen; ein Scan von Minuten in eigenem Snapshot (`QuerySpec.LongScan`) nach ORA-01555 nicht.
- `SET TRANSACTION READ ONLY` nur innerhalb einer ODP.NET-Transaktion (`BeginTransaction`) – ohne sie committet ODP.NET sofort und der Schutz ist weg. DDL läuft auch in einer Read-only-Transaktion (implizites Commit), und autonome Transaktionen (`SELECT pkg.f() FROM dual` mit `PRAGMA AUTONOMOUS_TRANSACTION`) schreiben trotzdem (A26). Belegt in `TransactionBehaviorTests`.
- **`OracleTransaction.CommitAsync`/`RollbackAsync` (ODP.NET 23.26) machen den Roundtrip, bevor sie zurückkehren:** Auf einer stillen Strecke kam der Aufruf nach 15 s nicht zurück (`SilentPathTransactionTests`, `BreakProxy.Silent`; R11 A16). Jeder Aufruf am Transaktionsobjekt – Commit, Rollback, Dispose – läuft deshalb über `OracleSession.OffCaller` auf dem Pool (kehrt nach 0–3 ms zurück), nie mit dem Token des Aufrufers; der Aufrufer hält das Gate. Aufgeben der Session beendet das Warten nach `DisposeWait` (10 s).
- Der Row-Key einer Zeile kann sich im `ChangeTracker` ändern (INSERT, geschriebene PK-Änderung); wo welche Änderung steht, hält nur `RowIndex` (Regeln im Doc-Kommentar, R12 A12). Das Formular folgt dem `RowChange` der gezeigten Zeile (`FormCursor.Change`, WP-85), nicht ihrem alten Schlüssel – den kann in demselben Schreibvorgang eine andere Zeile übernommen haben; das Grid meldet nach dem Schreiben noch einmal mit den alten Blöcken. `KeyNow` ist der Rückfall, nur wenn der alte Schlüssel nicht mehr geladen ist – nach einem Rollback gilt er wieder (Review `small-pk-edit`). Wer eine Zeile über längere Zeit meint (Editor, Dialog), fragt `KeySince` mit dem Zeitpunkt, seit dem das Grid die Zeile zeigt (`RowBlocks.CameAt`), nicht dem des Öffnens: Der Schlüssel kann vorher einer anderen gehört haben, und direkt nach einem Schreiben zeigt das Grid noch den alten (Review 3.84.0 Schreibweg, A4; Code-Review R24).

## DDL gegen fremde offene Transaktionen (WP-22, ADR 0019)
- `DROP TABLE` auf einer Tabelle mit nicht committeter DML einer anderen Session scheitert sofort mit ORA-00054. `ALTER TABLE … ADD` dagegen **wartet** (`enq: TX - row lock contention`), bis die andere Transaktion endet – und weder `OracleCommand.Cancel()` noch `CommandTimeout` noch `Close()` beenden das Warten (`Close` blockiert); danach läuft das DDL trotzdem durch. Ein Test, der darauf wartet, hängt.
- Sofort ORA-00054: `MODIFY`, `DROP/RENAME COLUMN`, `ADD CONSTRAINT`, `CREATE INDEX`, `DROP TABLE`, `RENAME`. Kein Konflikt: `COMMENT`, `GRANT`, `CREATE VIEW`, `CREATE [OR REPLACE] TRIGGER`, `ALTER TRIGGER … ENABLE/DISABLE`, `DROP TRIGGER` (die nächste DML der offenen Transaktion feuert den neuen Trigger schon).
- `CREATE INDEX … ONLINE` und `ALTER INDEX … REBUILD ONLINE` warten genauso, auch über einen Abbruch hinweg (Oracle 23: 164 s, R9); ohne `ONLINE` sofort ORA-00054.
- Deshalb holt sich der Schemaweg vor `ALTER TABLE`, `CREATE INDEX` und `ALTER INDEX … ONLINE` (Tabelle aus `ALL_INDEXES`) die Tabelle mit `LOCK TABLE … IN EXCLUSIVE MODE NOWAIT` (scheitert bei fremder DML nach Millisekunden, braucht keine Rechte; ein DDL danach in derselben ODP.NET-Transaktion läuft, und `Rollback`/`Dispose` des Transaktionsobjekts danach schadet nicht).

## ALTER TABLE … MODIFY mit Daten (WP-23, gemessen gegen Oracle 23)
- Was ein Typwechsel braucht, steht nur in `OracleTypes.ChangeOf`: frei / frei, aber verändert Werte (`ChangesValues`: `TIMESTAMP` → `DATE` schneidet Sekundenbruchteile ab, `VARCHAR2` → `CHAR` füllt mit Leerzeichen auf – Designer und Vergleich warnen, Review 3.40.0 A9) / scheitert an zu langen Werten (ORA-01441) / nur bei leerer Spalte (ORA-01439, ORA-01440, ORA-30082) / nie per MODIFY bei LOB (ORA-22858, auch leer).
- Nicht naheliegend: `NUMBER(10)` → `NUMBER(10,2)` braucht eine leere Spalte (weniger Vorkommastellen), `TIMESTAMP` → `DATE` geht mit Daten (ohne Sekundenbruchteile), NVARCHAR2 → VARCHAR2 nicht; `MODIFY (x NULL)` auf eine schon nullable Spalte ist ORA-01451; Identity nur für neue Spalten (ORA-30673).
- Zählungen für die Prüfungen über den Leseweg (`TableDesign.CountAsync`), nie mit eigenem SQL.

## PL/SQL in einer offenen Transaktion (WP-94, gemessen gegen Oracle 23, `PlSqlBehaviorTests`)
- Der PL/SQL-Weg (`OracleSession.ExecutePlSqlAsync`, ADR 0053, Invariante in `CLAUDE.md` §2) hat drei Netze: davor die Textprüfung (`SqlPlSql`: kein COMMIT/ROLLBACK/SAVEPOINT/SET/TRUNCATE/DDL), `DISABLE COMMIT IN PROCEDURE`, danach der Vergleich der Transaktions-ID. Dynamisches SQL bleibt eine Lücke, die erst danach auffällt (aus `CLAUDE.md` hierher, Review 3.75.0, D11).
- `ALTER SESSION DISABLE COMMIT IN PROCEDURE` stoppt (ORA-00034) nur **gespeicherten** Code: COMMIT/ROLLBACK/SAVEPOINT in Prozeduren, auch mit `PRAGMA AUTONOMOUS_TRANSACTION`, und in Triggern mit eigener Transaktion. **Nicht** gestoppt: COMMIT/ROLLBACK/`ROLLBACK TO SAVEPOINT` im anonymen Block selbst (auch `EXECUTE IMMEDIATE 'COMMIT'`, `DBMS_TRANSACTION.COMMIT`), DDL aus PL/SQL (auch in einer Prozedur), ein Block, der `ENABLE COMMIT IN PROCEDURE` selbst setzt, und ein anonymer Block mit eigener `PRAGMA AUTONOMOUS_TRANSACTION` – dessen Commit lässt sogar die Transaktions-ID stehen; `SqlPlSql` lehnt die Pragma deshalb im Text ab (Review 3.75.0, A9, gemessen), auch mit dem Namen in Anführungszeichen – Oracle nimmt `"AUTONOMOUS_TRANSACTION"` (nur großgeschrieben, sonst PLS-00127; Code-Review R10 #5, gemessen). Eine Sperre, die ein Schlüsselwort im Text sucht, prüft auch die gequotete Form.
- Was durchrutscht, zeigt die vorher erzwungene Transaktions-ID (`DBMS_TRANSACTION.LOCAL_TRANSACTION_ID(TRUE)`): danach anders oder NULL, der Savepoint davor ist weg (ORA-01086).
- ORA-01013 nach einem Abbruch sagt nicht, was übrig ist: `DBMS_SESSION.SLEEP` ignoriert den Break, der Block läuft zu Ende, ODP.NET meldet trotzdem ORA-01013 – und seine Arbeit bleibt. Nach einem Abbruch zum Savepoint vor dem Block zurück (`PlSqlExecutionTests.A_cancelled_block_leaves_nothing_behind_…`).
- Session-Einstellungen (`DISABLE COMMIT`, `DBMS_OUTPUT.ENABLE`) bleiben an der Session – in Tests deshalb ohne Pooling verbinden.
- Endet die Transaktion außerhalb des Grids (dynamisches SQL im Block), ist offen, ob Oracle committet oder zurückgerollt hat: Grid-Schreibvorgänge vergessen (`ChangeTracker.ForgetFlushed`), nicht wie nach einem Sessionverlust wieder ausstehend machen (doppelt geschrieben) und nicht stehen lassen (der nächste Commit nähme sie zurück); Zeilen, deren Schlüssel geschrieben geändert wurde, mit verwerfen (Review WP-94).
