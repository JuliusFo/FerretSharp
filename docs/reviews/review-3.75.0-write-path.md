# Tiefen-Review Schreibweg 3.75.0 (2026-12-08)

Auftrag des Nutzers (2026-12-08): „Ja, formulier den Auftrag für den Schreibweg“ und „Hier starten“. Anders als die Gesamt-Reviews liest dieses Review **einen** Bereich vollständig, entlang seiner Invarianten statt nach Ordnern. Grund: Der Schreibweg ist der älteste, kritischste Teil. In den Reviews 3.31 bis 3.54 hatte er die meisten Zustandsbefunde; seit 3.54 wurde er nur nebenbei betrachtet.

Zuerst entstand eine **Landkarte** (Anhang): 20 Eintrittspunkte, jeder mit seiner Kette bis zu Bind bzw. Savepoint. Dann lasen vier parallele Agenten nach Blickwinkel, nur lesend, auf einer festen Kopie von `c5bb40e1` (`main` nach R10, vor dessen Release):
- **WD** – Datenkorrektheit
- **WS** – Zustand und Nebenläufigkeit
- **WI** – Sperren, Invarianten, Prod
- **WT** – Tests, mit einer Mutations-Stichprobe in einer eigenen Kopie

Doppelte Befunde sind zusammengeführt (alle IDs genannt). **Nachgeprüft** = von Hand im Code bestätigt. **Nachgestellt** bzw. **gemessen** = mit einem Test bestätigt, der nur für das Review existierte (wieder entfernt; liegt für R11 im Scratchpad). Sonst gilt die Einschätzung des Agenten.

**Invarianten**, an denen alles gemessen wurde:
1. Was nach Commit in der DB steht, ist genau das, was der Nutzer gesehen und bestätigt hat – kein Wert fehlt, keiner kommt dazu.
2. Jede Änderung trifft genau die gemeinte Zeile; ist das nicht sicher, wird abgelehnt.
3. Undo und Redo nehmen genau das zurück bzw. wieder auf, was die Anzeige nennt; UI, Tracker und DB stimmen auch nach Fehler, Abbruch und Teilerfolg überein.
4. Nichts wird außerhalb der Workspace-Transaktion geschrieben oder committet; eine gesperrte Session schreibt nie.

**Stand:** Entscheidungen des Nutzers am Ende; umgesetzt als R11 (Branch `wp/r11-review-write-path`, Protokoll `docs/work-packages/r11-review-write-path.md`), Release mit R10 als 3.76.0. Offen nur A18 (Backlog).

Schwere: **S** falsche Daten, Datenverlust, Sicherheitslücke, Hänger · **M** falsches Verhalten in realistischen Fällen oder klare Wartungslast · **K** Kleinkram.

Mutations-Stichprobe (WT): 33 Brüche, davon 31 auswertbar, je gegen Core.Tests (4042) und UI.Tests (1305). **17 fängt kein Unit-Test.** Die Brüche in `OracleDataEditor` fangen höchstens Integrationstests; die Lücken in der UI liegen dort, wo der Fake anders reagiert als Oracle (Teil C).

## Ohne Befund geprüft (Auszug)

- **Sperren (ADR 0006/0019/0053):**
  - `ExecuteNonQueryAsync` läuft nur in offener Transaktion (`OracleSession.Transactions.cs:126-180`).
  - Begin wird in einer gesperrten Session oder bei schon offener Transaktion abgelehnt (`:69-84`); DDL nur ohne Transaktion (`:188-209`); `LOCK TABLE … NOWAIT` vor `ALTER TABLE`/Index.
  - Savepoints laufen als Commands über `RunAsync`.
  - Die Lesewege prüfen `GuardReadOnly`.
  - Außer `EXPLAIN PLAN` (GTT, Explorer-Session) gibt es keinen weiteren `OracleCommand`-Weg.
  - `ReadOnlyTests` decken Lese-, Schreib-, Schema- und PL/SQL-Sperre ab; die gequotete Pragma (R10 #5) ist drin.
- **`OracleDataEditor`:**
  - Jeder Einstieg läuft über `OneAtATimeAsync`, jeder Fehler geht zurück zum Savepoint, `OneRow` steht bei UPDATE und DELETE, Copy-Update prüft `Rows != 1`.
  - `ReadKeyAsync` fällt auf `WrittenKey` zurück; `_log.Clear` nur, wenn die Transaktion weg ist.
- **Werte:** `DmlBuilder` quotet, bindet alle Werte und nimmt PK-Werte aus `RowKey`. Nationale Typen, `BigNumber`, `PreciseTimestamp` und TSTZ werden richtig gebunden. `ValueInput` und der Bearbeitungstext passen zusammen, Ctrl+C/Ctrl+V gehen verlustfrei hin und zurück, `ExactlyWritable` gilt beim Zurücksetzen.
- **Zustand:**
  - `IsBusy` wird vor und nach dem letzten `await` geprüft bei: Agentenvorschlag, Zurücksetzen aus dem Diff, Füllen/Einfügen, Zelle, LOB, Formular, Undo/Redo-Edit, Verwerfen, neuer Zeile, Löschen.
  - Abgesichert sind außerdem: doppelter Commit, Commit neben laufendem Statement, Undo während eines Statements (`WrittenMeanwhile`).
  - Commit mit ORA-02091 oder Verbindungsverlust (A6 aus 3.40), `TransactionEndedOutside`, `SessionReset`, `LockAsync` mit offener Transaktion.
  - `WriteLog`/`GridWriteHistory`/`EditHistory` werden bei Schreiben, Undo, Commit und Rollback geleert.
  - Frühere Fixes wirken: 3.31 A3/A13/A14/A27/A28, 3.40 A1/A2/A6/A20, 3.44 A1–A3, 3.54 A2, 3.75 A9.
- **Prod:**
  - Bestätigungen fragen überall `IsProduction` ab, nirgends `Kind == Prod` (WP-103).
  - Der Commit-Dialog prüft die Liste `shown`.
  - LINQ und SQL-Editor bestätigen auf Prod.
  - Im Verlauf stehen auf Prod keine Binds; `QueryErrorLog` maskiert Binds und Literale.
  - Agentenvorschläge werden auf Prod, bei offenen Änderungen, laufender Arbeit und gesperrter Session abgelehnt und nur als Ganzes übernommen.

## Teil A – Fehler und Sicherheit

### Schwer

| # | IDs | Ort | Befund | Sicherheit |
|---|---|---|---|---|
| A1 | WD1, WS1 | `UI/State/Grid/GridRows.cs:36`, `Core/Data/ChangeTracker.cs:78-87` (`ValueOf`, `ExpectedOf`), `Oracle/OracleDataEditor.cs:575-581` (`ReadKeyAsync` verwirft die gelesene Zeile), auch `Forms/RowForm.cs:20`, `FerretGrid.razor:396-406` | **Eine geschriebene Zeile zeigt Tracker-Werte statt der DB-Werte.** `GridRows.Build` nimmt `change.ValueOf(i)`, sobald der Tracker die Zeile kennt, und übergeht die frisch geladenen Werte; auch F5 ändert daran nichts (der Doc-Kommentar „laid over the loaded ones“ und `architecture.md` 1.6 „danach die Zeile neu lesen“ versprechen anderes). Folgen bis zum Commit:<br>• Eine **eingefügte** Zeile zeigt NULL in jeder Spalte, die die DB gefüllt hat (Identity-PK, Default, Trigger), weil `Original` null ist. Das gilt in Grid, Formular, Kopieren, FK-Sprung und Anzeigenamen.<br>• Eine **geänderte** Zeile zeigt den getippten statt den gespeicherten Wert (CHAR aufgefüllt, Trigger `UPPER`, Rundung); von Triggern gesetzte Spalten bleiben auf dem Stand des ersten Ladens.<br>• Bearbeitungen auf dieser Grundlage gehen still verloren. Beispiel: `STATUS DEFAULT 'NEU'`, neue Zeile ohne STATUS schreiben – das Grid zeigt NULL, die DB hält `'NEU'`. Setzt der Nutzer STATUS bewusst auf NULL, gilt das als „gleich wie erwartet“ (`ExpectedOf` = null), es entsteht keine Änderung, und `'NEU'` wird committet, ohne dass er es je gesehen hat (Invariante 1).<br>Vorschlag: Nach dem Schreiben die gespeicherte Zeile als Basis übernehmen: bei INSERT/PK-Änderung aus `ReadKeyAsync` (liest sie ohnehin), sonst aus dem Reload in der Workspace-Session (`ChangeTracker.Reloaded(RowData)`, ohne zusätzlichen Roundtrip). `GridRows.Build` legt nur Ausstehendes über die geladenen Werte. Löst A4 mit. | **nachgestellt** (Unit: `ValueOf(ID)` = NULL nach dem INSERT; STATUS → NULL erzeugt 0 ausstehende Änderungen) |
| A2 | WD3 | `Oracle/OracleDataEditor.cs:516-521` (Delete sperrt ohne Spalten), `:526-539` (Update vergleicht nur geänderte Spalten), `Query/DmlBuilder.cs:179-181` | **Ein ROWID-Schlüssel kann eine andere Zeile treffen.** Oracle vergibt die ROWID einer gelöschten, committeten Zeile neu. Bei Tabellen ohne (validierten) PK ist sie der einzige Schlüssel; der Lock findet die neue Zeile, `OneRow` ist zufrieden.<br>**Gemessen** (eigener Container, Block fast voll, `PCTFREE 0`):<br>1. Zeile X zum Löschen markieren.<br>2. Eine andere Session löscht X, committet, fügt Y ein und committet – Y bekommt die ROWID von X (`…AAC`).<br>3. Flush und Commit **löschen Y**, ohne Meldung.<br>Bei UPDATE genügt, dass Y in den geänderten Spalten den alten Wert hat (typisch NULL → Wert). Ebenso betroffen: Zurücksetzen einer hinzugekommenen Zeile (Delete per ROWID). Mit wenig Füllgrad bekam Y eine neue ROWID, und der Flush meldete korrekt „Zeile gibt es nicht mehr“.<br>Vorschlag: Bei `RowKey.RowId` im Sperr-SELECT alle vergleichbaren Spalten lesen (LOB über `DBMS_LOB.GETLENGTH`, LONG/Objekt aus) und gegen `Original` bzw. `ExpectedOf` prüfen; Abweichung → Konflikt-Dialog. Ob DELETE auch bei PK-Tabellen prüfen soll, siehe Frage 2. | **gemessen** |

### Mittel

| # | IDs | Ort | Befund | Sicherheit |
|---|---|---|---|---|
| A3 | WS2 | `UI/State/Workspaces/WorkspaceLifecycle.cs:418-435` (`CloseTab`, `CloseTabs`), `State/Shell/ShellState.Tabs.cs:959-979` | **Ein Tab lässt sich schließen, während sein Schreibvorgang läuft.** Ablauf: Ctrl+S bzw. Commit hat die Operationen schon gebaut und wartet auf den Roundtrip (VPN). Der Nutzer schließt den Tab, `CloseTabQuestion` fragt „N ausstehende Änderungen verwerfen?“, er bestätigt. Danach landet `MarkFlushed` auf dem Tracker des geschlossenen Tabs, `History.Written` trägt ein, und der Commit (jetzt oder später) nimmt die Werte mit. Der Nutzer hat „verwerfen“ bestätigt, die DB hat sie trotzdem (Invariante 1). Vorschlag: Tabellen-Tabs nicht schließen, solange `Editing.IsBusy` gilt (wie `ChangesPanel.Discard`), mit Hinweis; nach der Rückfrage erneut prüfen. | nachgeprüft |
| A4 | WD2, WS1 | `Core/Data/ChangeTracker.cs:143-146` (`_flushed[column] = value`, roh), `Oracle/OracleDataEditor.cs:530-538` | **Nach dem eigenen Flush meldet der Concurrency-Check falsche Konflikte.** `Expected` einer schon geschriebenen Spalte ist der getippte Wert, das Sperr-SELECT liefert den gespeicherten. Beispiel: in `KZ CHAR(3)` „AB“ schreiben (gespeichert „AB␣“), dann „CD“ schreiben → `ValuesEqual("AB", "AB ")` ist false → der Dialog meldet „von anderen geändert“, nur „Überschreiben“ hilft. Ebenso: TIMESTAMP(0–6) mit mehr getippten Stellen, DATE mit Sekundenbruchteilen, FLOAT(p), jeder Trigger, der den Wert ändert. Verwandt (K): Eine unveränderte CHAR-Eingabe („AB“ gegen „AB␣“) oder eine Enum-Auswahl auf CHAR wird eine ausstehende Änderung und steht in der Prod-Bestätigung. Vorschlag: mit A1 (gespeicherter Stand als Basis); die Vergleiche in `Set` über die Normalisierung von `WrittenKey.AsRead`. | **nachgestellt** (Unit: `Expected(KZ)` = „AB“, DB „AB␣“) |
| A5 | WD4 | `Core/Data/ChangeTracker.Restore.cs:162-166`, `ChangeTracker.cs:686-691` (`InsertOf` filtert NULL) | **Zurücksetzen einer gelöschten Zeile schreibt den Default statt NULL.** Beispiel: Damals galt `BEMERKUNG = NULL` bei `DEFAULT 'k. A.'`. Das INSERT lässt die Spalte aus, danach steht `'k. A.'` in der DB. Kein Hinweis, auch nicht in `NotRestorable`. Vorschlag: Beim Zurücksetzen NULL in nullable Spalten ausdrücklich schreiben (Merkmal „ausdrücklich NULL“ am `RowChange`); nur NOT-NULL-Spalten (seit dem Startpunkt hinzugekommen) weiter auslassen. Zur neuen Grid-Zeile siehe Frage 3. | nachgeprüft |
| A6 | WD5 | `Core/Relations/SubgraphCopyPlanner.cs:316` (`Copyable` = `IsEditableType` ∨ LOB), `:262-266` | **Kopieren schneidet TIMESTAMP(8/9) und die TSTZ-Region still ab.** `…,123456789` kommt als `…,123456700` an. Steht die Spalte im PK, bekommt die Zielzeile einen anderen Schlüssel, und die Kinder tragen ihn ebenso im FK. `Europe/Berlin` wird zu `+01:00`. Das Zurücksetzen schließt das über `ExactlyWritable` aus, das Kopieren nicht. Vorschlag: Der Planer warnt nach derselben Regel; in einer PK-Spalte ist es ein Fehler (wie Identity ALWAYS im Schlüssel). | nachgeprüft |
| A7 | WD6 | `UI/State/Grid/GridEditing.cs:242-268`, `State/Export/CellCopies.cs:162-199`, `FerretGrid.razor:1217-1228` | **Werte für einen markierten Bereich können andere Zeilen treffen.** Nicht mehr geladene Teile liest das Grid per `OFFSET` in einer neuen Abfrage nach, ohne zu prüfen, ob es noch dieselben Zeilen sind. Beispiel: Bereich 0–9000, Block 0 verdrängt, eine andere Session committet 5 Zeilen, die vorne einsortiert werden → 5 markierte Zeilen bleiben unverändert, 5 Zeilen hinter dem Bereich bekommen den Wert (Invariante 2; sichtbar nur in der Übersicht). Vorschlag: den Übergang prüfen (eine Zeile vor der Lücke mitlesen, ihr Schlüssel muss passen), sonst ablehnen. | Verdacht |
| A8 | WI1 | `ModelHost/LinqConsole.cs:148-214`, `ContextFactory.cs:29-69` | **Die LINQ-Konsole schützt nur ihren eigenen Context.** Der Fix aus 3.31 A1 wirkt. Das Skript ist aber beliebiger C#-Code und kann sich selbst einen Context bauen: `new AppDbContext()` mit `OnConfiguring`, `new MyFactory().CreateDbContext(args)` oder `UseOracle("…")`. `SaveChanges()` oder `ExecuteDelete()` laufen dann ohne Workspace-Transaktion und ohne Prod-Bestätigung, sofort committet, und die Konsole zeigt kein SQL (Invariante 4). Praktisch: eine Gewohnheit aus dem eigenen Code (`using var db = new AppDbContext()`) in einem Klon, dessen Konfiguration auf Prod zeigt. Vorschlag: Roslyn-Prüfung vor dem Lauf, die `new` auf DbContext, Design-Time-Factory und `DbContextOptionsBuilder` ablehnt, und/oder ein Beobachter auf die EF-Diagnose (`ConnectionOpening`), der jede Verbindung außer der unterdrückten ablehnt; die Grenze in ADR 0011 festhalten. Siehe Frage 4. | sicher im Code; ob es praktisch vorkommt: Verdacht |
| A9 | WI2, WS4 | `UI/State/Workspaces/WorkspaceEditing.cs:368` (`ResolveAsync`), `WorkspaceEditing.Keys.cs:86` | **Ein fortgesetzter Commit prüft `shown` nicht mehr.** Ablauf: Auf Prod bestätigt der Nutzer den Commit mit der Liste. Beim Flush davor kommt der Schreibproblem- oder Schlüsselwechsel-Dialog. Nach der Antwort läuft `CommitAsync(workspace)` ohne `shown` weiter, und was inzwischen in die Transaktion kam, wird ungesehen committet. Die Dialoge sind modal, ein Auslöser ist daher nur vermutet (Redo oder Statement eines anderen Tabs). Vorschlag: `shown` in `FlushProblem`/`KeyChangeQuestion` mitführen und weitergeben. | sicher im Code; Auslöser: Verdacht |

### Klein

| # | IDs | Befund |
|---|---|---|
| A10 | WD7 | `OracleTypeMapper.cs:182-207`:<br>• `FLOAT(p)` mit kleiner Binärpräzision wird ohne Prüfung gerundet (`123456` → `123500`).<br>• `NUMBER(p,-s)` wird still auf Zehner bzw. Hunderter gerundet.<br>• `NUMBER(3,5)` (s > p) lehnt jeden Wert ab.<br>→ Bei FLOAT vor der Rundung warnen, die negative Skala prüfen, s > p über führende Nullen. |
| A11 | WD8 | Tabelle ohne PK mit `ENABLE ROW MOVEMENT`: Ändert ein UPDATE den Partitionsschlüssel, bekommt die Zeile eine neue ROWID, der Tracker führt sie unter der alten. Die Daten stimmen; Markierung „geschrieben“, Formular und Undo-Anzeige verlieren die Zeile. → Bei `RowKey.RowId` immer `RETURNING ROWID` und bei Abweichung neu verschlüsseln (Rekey) wie beim PK (Verdacht). |
| A12 | WS3 | `ChangeTracker.cs:727-732, 793-798`: `_asUndone` wird nur in `Clear`/`ForgetFlushed` geleert. Nach Undo → Redo einer Zeile blockiert ihr alter Eintrag später ein Redo (`Editing_RedoEditedSince`), obwohl es nichts damit zu tun hat. → Beim Redo die Zeilen des Batches entfernen. |
| A13 | WS5 | `WorkspaceEditing.Problem`/`KeyQuestion` gelten global, nicht je Workspace:<br>• Ein Problem in B überschreibt den wartenden Commit von A.<br>• Ein alter Lauf löscht nach `SessionReset` die Entscheidungen des neuen (`ClearDecisions`).<br>→ Je Workspace führen oder an einen Lauf koppeln (Verdacht). |
| A14 | WS6 | `AutoReconnect.AttemptAsync` prüft `HasWork` nur in `Check`. Hält ein Export die Session, kann der Nutzer währenddessen tippen, danach verwirft `DropLost` das ohne Rückfrage. → `HasWork` vor `reconnect` erneut prüfen (Verdacht). |
| A15 | WS7 | Ist ein Tab mit geschriebenen Zeilen geschlossen und scheitert der Commit (ORA-02091, Verbindungsverlust), werden die Werte auf dem unsichtbaren Tracker wieder ausstehend – ohne Meldung (Undo meldet `Editing_UndoneGridTabClosed`). → Denselben Hinweis zeigen. |
| A16 | WI3 | `OracleSession.Transactions.cs:101, 377`: COMMIT/ROLLBACK laufen über `OracleTransaction.CommitAsync`/`RollbackAsync`, nicht über `RunAsync` wie die Savepoints. ODP.NET 23.26 implementiert beide selbst (per Reflection geprüft), sie sind also wohl echt asynchron. Ob sie über ein stilles VPN den UI-Thread halten, ist nicht gemessen; der Abbruch erreicht sie nicht über das eigene Token. → Mit `BreakProxy` messen; bei Bedarf als Command über `RunAsync`. |
| A17 | WI4 | Oracle 23 setzt Werte schon bei normalem DML in den Fehlertext (ORA-00001 mit ORA-03301 „row with column values (ID:…)“, ORA-01722 mit dem String). Auf Prod stehen sie unmaskiert im Log (`QueryErrorLog.cs:15-17`) und im Verlauf (`StatementRunner.FailedAsync`). → Den Roadmap-Punkt „Oracle-Fehlertexte im Prod-Log“ (bisher nur PL/SQL) erweitern (Frage 5; Verdacht, gegen den Container messen). |
| A18 | WI5 | Die Nie-Liste lässt ein einfaches `DROP TABLE` durch, weil der Papierkorb es zurückholt. Bei `RECYCLEBIN=OFF` oder im SYSTEM-Tablespace ist es endgültig. → In Hilfe und `ddl.md` nennen, oder `RECYCLEBIN` lesen und den Bestätigungstext anpassen. |
| A19 | WS (Rand) | Verdacht, nicht nachgestellt:<br>• Scheitert `RollBackFlushAsync`, während die Verbindung lebt, bleiben Teile des Flushs in der Transaktion, die der Tracker nicht kennt.<br>• Ein Flush, der beim Neuladen nach einem WebView-Absturz noch läuft, schreibt in eine Transaktion, die kein Tracker mehr sieht (Sessions sind Singletons, `WorkspaceEditing` gehört zur Seite).<br>→ Im Container bzw. per Test nachstellen, bevor etwas geändert wird. |

## Teil B – Struktur und Wiederverwendung

| # | IDs | Vorschlag | Aufwand |
|---|---|---|---|
| B1 | WT2 | `OracleDataEditor` hängt direkt an `OracleSession`, Unit-Tests gibt es keine (nur Integration). Vorschlag: eine schmale interne Naht für Savepoint, NonQuery und LockingReader, dazu eine Fake-Session in `tests/Shared`. Damit gehen alle Fehlerausgänge (Verbindungsverlust, gescheiterter Rollback zum Savepoint, Abbruch, `Rows == 0` über `OneRow`, Copy mit `Rows != 1`, PL/SQL mit beendeter Transaktion) ohne Docker. | M |
| B2 | WT4 | `IDataEditor.UndoLastAsync` ruft die Produktion nicht auf: ↶ geht über `WorkspaceEditing.UndoLastAsync` → `UndoToAsync(last, expected)`. Die Prüfung von `expected` in `OracleDataEditor.cs:94-111` und ihr Integrationstest prüfen damit toten Code. → Methode streichen, die Integrationstests auf `UndoToAsync` umstellen. | S |

## Teil C – Tests

| # | IDs | Befund / Vorschlag |
|---|---|---|
| C1 | WT1 | **S** `tests/FerretSharp.UI.Tests/FakeDataEditor.cs:41, 43, 65, 98-120`, `TestApp.cs:386`: Der Fake bildet das Transaktionsmodell anders ab als Oracle:<br>• Er ist immer `ReadWrite`, nach `Ended` nie wieder offen.<br>• `Actions` bleiben ohne Transaktion sichtbar.<br>• `UndoToAsync` prüft nicht, ob geschrieben wird.<br>• Ein gesperrter Flush wirft rohes ORA-01456 statt `RefusedException`.<br>• `TestApp` leitet `TransactionOf` aus `Actions.Count` ab und widerspricht `editor.Transaction`.<br>Beleg: Mutation M27 (Modus vor dem Flush gemerkt → Commit einer frischen Transaktion committet nicht, meldet aber „committet“) fängt kein Test.<br>→ Den Fake an `WriteLog` und echte Modi koppeln (`None` → `ReadWrite` beim ersten Schreiben, `None` nach Commit/Rollback/Ende, neue Transaktion danach). Test „Commit mit nur ausstehenden Änderungen in frischer Transaktion“. |
| C2 | WT2 | **S** Fehlerausgänge von `OracleDataEditor` ohne Test (auch nicht in den Integrationstests):<br>• Verbindungsverlust im Flush und danach gescheiterter Rollback zum Savepoint<br>• Abbruch im Flush<br>• `RowGoneException` über `OneRow` (nur der Weg über das Lock-SELECT ist getestet)<br>• Copy mit `Rows != 1` (M14)<br>• PL/SQL-Fehler mit `TransactionEnded` (M23)<br>• `_log.Clear` in `BeginIfNeededAsync` (M05)<br>→ Mit B1 als Unit-Tests; Verbindungsverlust zusätzlich per `BreakProxy`. |
| C3 | WT3 | **S** `StatementRunner.cs:168`: Ein PL/SQL-**Fehler** mit beendeter Transaktion (`PlSqlException { TransactionEnded: true }`) ist nirgends getestet (M18). Der Fake kennt den Fall nicht. Ohne den Zweig bleiben Grid-Schreibvorgänge „geschrieben“, ein späterer Commit macht sie wieder ausstehend, erneutes Schreiben fügt doppelt ein (Review WP-94, 1). → UI-Test mit `FailPlSql(transactionEnded: true)`; Integrationstest „`EXECUTE IMMEDIATE 'COMMIT'`, dann `RAISE`“: `TransactionEnded`, leere `Actions`, Undo danach ohne ORA-01086. |
| C4 | WT4 | **S** ↶ ohne Prüfung von `expected` in der UI (M28) fängt kein Test. → UI-Test „↶ nennt A, Statement B ist inzwischen fertig → Ablehnung, B bleibt“ (Halt über `OnExecute`). |
| C5 | WT5 | **S** `StatementRunner.cs:154`: Die Busy-Prüfung für PL/SQL (M19) ist ungetestet, für DML fängt sie `A_writing_statement_is_refused_while_a_commit_runs`. → Dieser Test als `[Theory]` über DML und PL/SQL. |
| C6 | WT6 | **M** Formular als Schreibsperre: `StoppedByForm`/`ShellState.PrepareWrite`/`OnBeforeWrite` ohne Test (M31). → UI-Test mit einem `BeforeWrite`, der einen Grund liefert: Flush und Commit schreiben nichts, der Hinweis erscheint. |
| C7 | WT7 | **M** Flush über mehrere Tabs mit Teilerfolg: Tab 1 geschrieben, Tab 2 mit Lock-Konflikt oder Verbindungsverlust. Kein Test prüft den Zustand danach. → UI-Test: Tab 1 geschrieben mit History-Eintrag, Tab 2 ausstehend; „Erneut“ schreibt nur Tab 2. |
| C8 | WT8 | Schwache Asserts: `EditingTests.Row_deleted_meanwhile_is_reported`, `A_locked_session_cannot_flush`, `SubgraphCopyTests.A_locked_workspace_takes_no_copy` prüfen nur den Ausnahmetyp. → `Assert.Empty(Actions)`, Meldung `WorkspaceReadOnly`, DB-Stand. |
| C9 | WT9 | Timing: `Lock_conflict_between_workspaces_is_reported_after_the_wait` mit `InRange(1.5 s, 6 s)` gegen einen geteilten Container (Verdacht). `Concurrent_flush_and_statement_both_become_actions_of_one_transaction` trifft den Wettlauf nur zufällig → Halt im Fake bzw. Signal. |
| C10 | WT10 | `WriteFailedException` als Problem-Dialog (M33) ist in der UI ungetestet → ein Fall im bestehenden Problem-Dialog-Test. |
| C11 | – | Regressionstests für A1–A9, je mit Gegenprobe. A1 und A4 als Core-Tests am Tracker plus Integrationstest gegen eine Tabelle mit Identity, Default, CHAR und BEFORE-UPDATE-Trigger. A2 als Integrationstest wie gemessen (`PCTFREE 0`, Slot wiederverwendet). |

### Mutations-Stichprobe

Je Bruch liefen Core.Tests und UI.Tests ganz. Die Spalte „Integration“ ist nur gelesen, nicht ausgeführt. Pfade wie in Teil A.

| # | Bruch | Ort | Gefangen von (Unit) | Integration | Lücke |
|---|---|---|---|---|---|
| M01 | `OneRow` wirkungslos | `OracleDataEditor.cs:503` | – | `A_key_that_matches_several_rows_writes_nothing`; `Rows == 0` keiner | ja |
| M02 | Concurrency-Vergleich aus | `:535` | – | `Concurrent_change_of_the_same_column…`, `UnlockAndLobTests` | Unit |
| M03 | Rollback zum Savepoint im catch weg | `:69` | – | `A_failing_statement_rolls_back_the_whole_flush` | Unit |
| M04 | `UndoLastAsync` ohne `expected` | `:102` | – | toter Code (B2) | – |
| M05 | `_log.Clear` in `BeginIfNeededAsync` weg | `:472` | – | – | doppelt gesichert |
| M06 | `shown[^1].Id` umgedreht | `WorkspaceEditing.cs:233` | 3 Tests | – | nein |
| M07 | `RestorePending` im catch des Commits weg | `:262` | 2 Tests | – | nein |
| M08 | `MarkFlushed` ignoriert `Written` | `ChangeTracker.cs:749` | 2 Tests | – | nein |
| M09 | `RefuseWhileStatementRuns` im Commit weg | `WorkspaceEditing.cs:231` | 1 Test | – | nein |
| M10 | Busy in `StatementRunner.WriteAsync` weg | `StatementRunner.cs:116` | 1 Test | – | nein |
| M11 | Sperrprüfung `ExecuteCoreAsync` weg | `OracleDataEditor.cs:438` | – | – | Session hält auf |
| M12 | Sperrprüfung `CopyCoreAsync` weg | `:158` | – | Test prüft nur den Typ (C8) | Session hält auf |
| M13 | `ForgetFlushed` in `TransactionEndedOutside` weg | `WorkspaceEditing.cs:418` | 1 Test | – | nein |
| M14 | `Rows != 1` im Copy weg | `OracleDataEditor.cs:183` | – | – | **ja** (C2) |
| M15 | `PrimaryKeyEnforced` ignoriert | `QueryBuilder.cs:66` | 2 Tests | 1 Test | nein |
| M16 | `RestorePending` in `SessionReset` weg | `WorkspaceEditing.cs:399` | 2 Tests (C12) | – | nein |
| M17 | `RestorePending` bei „Transaktion weg“ weg | `:243` | 1 Test | – | nein |
| M18 | PL/SQL-Fehler mit `TransactionEnded` ignoriert | `StatementRunner.cs:168` | – | – | **ja** (C3) |
| M19 | Busy in `PlSqlAsync` weg | `:154` | – | – | **ja** (C5) |
| M20 | `MarkFlushed` mit neu gebauten Operationen | `WorkspaceEditing.cs:493` | 1 Test | – | nein |
| M21 | `RestorePending` in `RollbackTransactionAsync` weg | `:385` | 2 Tests | – | nein |
| M22 | `RefuseWhileStatementRuns` im Rollback weg | `:282` | 1 Test | – | nein |
| M23 | `_log.Clear` beim PL/SQL-Fehler mit `TransactionEnded` weg | `OracleDataEditor.cs:266` | – | – | **ja** (C2) |
| M24 | Commit auch bei `Mode != None` | `WorkspaceEditing.cs:252` | – | – | doppelt gesichert |
| M25 | `ClearDecisions` bei „Abbrechen“ weg | `:338` | 1 Test | – | nein |
| M26 | `UndoFlush` beim Undo weg | `WorkspaceEditing.Undo.cs:46` | 5 Tests | – | nein |
| M27 | Transaktionsmodus vor dem Flush gemerkt | `WorkspaceEditing.cs:247/252` | – (Fake immer ReadWrite) | – | **ja** (C1) |
| M28 | ↶ ignoriert `expected` | `WorkspaceEditing.Undo.cs:20` | – | – | **ja** (C4) |
| M29 | `Actions` auch ohne Transaktion | `OracleDataEditor.cs:36` | – | – | doppelt gesichert |
| M30 | `ClearDecisions` bei Nicht-Schreibproblem weg | `WorkspaceEditing.cs:466` | – | – | ja (K) |
| M31 | `StoppedByForm` aus | `:534` | – | – | **ja** (C6) |
| M32 | nach einem Problem weiter mit dem nächsten Tab | `:462` | 15 Tests | – | nein |
| M33 | `WriteFailedException` nicht als Problem | `:509` | – | – | ja (C10) |
### Überflüssig

| # | IDs | Test(s) | Vorschlag | Fängt den Fehler danach |
|---|---|---|---|---|
| C12 | WT | `WorkspaceEditingTests.A_session_given_up_makes_the_grid_writes_pending_again_and_forgets_their_history` | streichen; `Assert.False(History.Knows(…))` in den Lifecycle-Test übernehmen | `WorkspaceLifecycleTests.Giving_up_the_session_makes_the_written_changes_pending_again` (ganze Kette, M16) |
| C13 | WT | `A_redo_stopped_by_a_problem_stays_redoable`, `A_redo_that_fails_with_a_database_error_stays_redoable` | ein `[Theory]` mit Schalter (Problem / Datenbankfehler) | derselbe Test mit beiden Fällen |
| C14 | WT | `StatementRunnerTests.A_plsql_block_that_ended_the_transaction_leaves_nothing_to_undo` (prüft nur den Fake) | streichen; `Assert.Null(outcome.Written)` übernehmen | `Grid_writes_are_forgotten_when_a_plsql_block_ended…` (M13) |
| C15 | WT | Integration `EditingTests.Undo_takes_back_the_last_flush_only_and_rollback_everything` | streichen; „Rollback stellt den DB-Stand her“ übernehmen | `Undo_takes_back_the_newest_action_also_a_statement_after_a_grid_write` (mit B2 auf `UndoToAsync`) |

## Teil D – Doku und Regeln

| # | IDs | Befund / Vorschlag |
|---|---|---|
| D1 | A1 | `docs/architecture.md` 1.6 und der Doc-Kommentar von `FerretGrid.GridRow` beschreiben, was der Code nicht tut (gespeicherte Werte über geladene). Nach dem Fix: den Satz zur Basis nach dem Schreiben nachziehen. |
| D2 | A2 | `.claude/rules/oracle.md` › Row-Key: „Oracle vergibt die ROWID einer gelöschten, committeten Zeile neu (gemessen: Block fast voll); ein ROWID-Schlüssel braucht den Inhaltsvergleich.“ |
| D3 | A8 | ADR 0011 (LINQ-Konsole): Nachtrag zur Grenze (eigene Contexts im Skript) und zur gewählten Sperre. |
| D4 | A17, A18 | `docs/roadmap.md` (Fehlertexte im Prod-Log auch für normales DML unter Oracle 23); Hilfe und `ddl.md` zu `RECYCLEBIN=OFF`. |
| D5 | – | `.claude/rules/ui-state.md`: Regel „Wer Pending anlegt, prüft `IsBusy` vor und nach dem letzten `await`“ um das Gegenstück ergänzen – **wer Pending verwirft** (Tab schließen, Verwerfen, Neuverbinden), prüft genauso (A3, A14). |
| D6 | – | `.claude/rules/tests.md` › UI.Tests: Der `FakeDataEditor` muss das Transaktionsmodell der Session spiegeln (Modi, leere `Actions` ohne Transaktion), sonst sind Brüche unsichtbar (C1); dazu die Lernpunkte aus C12–C15 unter „Redundante Tests“. |

## Fragen an den Nutzer

1. **A1** – Nach dem Schreiben übernimmt der Tracker die gespeicherte Zeile als Basis: bei INSERT/PK-Änderung aus dem Lesen, das ohnehin läuft; sonst aus dem Reload des Tabs, ohne zusätzlichen Roundtrip. Bis zum nächsten Reload (Millisekunden bis zum Roundtrip) zeigt die Zeile weiter den getippten Wert. Einverstanden, oder soll jedes UPDATE die Zeile sofort mit `RETURNING`/Nachlesen holen (ein Roundtrip mehr je Zeile)?
2. **A2** – Bei ROWID-Tabellen vergleicht das Sperr-SELECT künftig den ganzen Inhalt. Soll auch ein **DELETE auf PK-Tabellen** prüfen, ob die Zeile seit dem Laden von anderen geändert wurde (heute löscht es ungefragt), mit demselben Konflikt-Dialog?
3. **A5** – Leert der Nutzer in einer **neuen** Grid-Zeile ein Feld wieder, setzt Oracle heute den Default ein (INSERT ohne die Spalte), ohne dass er es sieht (mit A1 sieht er es nach dem Schreiben). So lassen, oder dort wie beim Zurücksetzen ausdrücklich NULL schreiben?
4. **A8** – LINQ-Skripte, die selbst einen Context bauen: (a) ablehnen (Roslyn-Prüfung vor dem Lauf, plus Sperre auf EF-Diagnose), oder (b) als bewusste Handlung des Nutzers hinnehmen und nur in Hilfe und ADR 0011 nennen?
5. **A17** – Auf Prod unter Oracle 23 tragen schon DML-Fehler Werte im Text. Im Log nur den Fehlercode (Vorschlag aus dem Backlog), und im SQL-Verlauf ebenso? Der Fehlerdialog bleibt vollständig.
6. **Umfang und Reihenfolge** – Alles (Teil A bis D) in **einem** Paket R11, Branch `wp/r11-review-write-path` (Review-Commit vorne). Release zusammen mit R10 (noch nicht veröffentlicht) als 3.76.0, oder R10 vorher allein veröffentlichen?

## Entscheidungen des Nutzers (2026-12-08)

„Vorschläge übernehmen“:
1. **A1** – Nach dem Schreiben übernimmt der Tracker die gespeicherte Zeile als Basis: bei INSERT/PK-Änderung aus dem Lesen, das ohnehin läuft, sonst aus dem Reload des Tabs (kein zusätzlicher Roundtrip).
2. **A2** – Bei ROWID-Schlüsseln vergleicht das Sperr-SELECT den ganzen Inhalt, und auch ein **DELETE auf PK-Tabellen** prüft, ob die Zeile seit dem Laden von anderen geändert wurde – mit demselben Konflikt-Dialog.
3. **A5** – In einer neuen Grid-Zeile bleibt es dabei: ein geleertes Feld bekommt den Default (mit A1 nach dem Schreiben sichtbar). Nur das Zurücksetzen schreibt NULL ausdrücklich.
4. **A8** – LINQ-Skripte, die selbst einen Context bauen, werden abgelehnt (Prüfung vor dem Lauf und Sperre auf jede andere Verbindung).
5. **A17** – Auf Prod stehen im Log und im SQL-Verlauf von Oracle-Fehlern nur die Fehlercodes; der Fehlerdialog bleibt vollständig.
6. **Umfang** – Alles (Teil A bis D) in **einem** Paket R11; Release zusammen mit R10 als 3.76.0.

Für alle übrigen Punkte gelten die Vorschläge oben. Verdachtsfälle werden vor einer Änderung nachgestellt bzw. gemessen; was sich nicht bestätigt, kommt mit Begründung ins Protokoll.

## Anhang – Landkarte des Schreibwegs (Snapshot c5bb40e1)

Pfade relativ zu `src/`. Zustände einer Zelle im Tracker: Pending → Flushed (geschrieben, in der Transaktion) → Committed (Tracker geleert).

**Kern**
- `IDataEditor` (`Core/Data/DataEditing.cs:196`), einzige Implementierung `OracleDataEditor`. Jede Aktion läuft über `OneAtATimeAsync` hinter einem eigenen Savepoint (`FS_FLUSH_n`, `FS_COPY_n`, `FS_EXEC_n`, `FS_PLSQL_n`). `WriteLog` hält Aktion ↔ Savepoint und den Redo-Stapel. `BeginIfNeededAsync` leert das Log und beginnt die Transaktion, wenn keine offen ist.
- `OracleSession`: Begin/Savepoint/RollbackToSavepoint/Commit/Rollback, `ExecuteNonQueryAsync` (internal, nur in offener Transaktion), `ExecuteLockingReaderAsync` (`FOR UPDATE WAIT n`), `ExecutePlSqlAsync`; ein Gate je Session.
- `DmlBuilder` (Core/Query): `Lock`, `Update`, `Delete`, `Insert` (`RETURNING ROWID`), `Describe`.
- `ChangeTracker` je Tabellen-Tab:
  - `RowChange` mit Original, ausstehend, geschrieben, `_loaded`
  - `_byKey` und `_displaced` für das Neu-Verschlüsseln (Rekey)
  - `EditHistory` für Undo von Ungeschriebenem
  - `FlushBatch` für das Undo eines Flushes
- `WorkspaceManager`: Sessions je Workspace, `GetEditorAsync`, Execute/PlSql/Ddl, Sperren/Freischalten, `ResetSessionAsync`.
- UI:
  - `WorkspaceEditing` (`.cs`, `.Undo.cs`, `.Keys.cs`): Busy-Sperre, Flush/Commit/Rollback, Problem-Dialog, PK-Rückfrage, `RestorePending`, `SessionReset`, `TransactionEndedOutside`
  - `GridWriteHistory`
  - `StatementRunner`
  - `WorkspaceLifecycle`: Bestätigungen, Prod, Beenden, Redo, Zurücksetzen aus dem Diff

**Eintrittspunkte → Kette**
1. Zelle tippen: `FerretGrid` → `GridEditing.Edit` → `ChangeTracker.SetValue` → Pending.
2. LOB/Inhalt: `GridEditing.SetContentAsync` → `ChangeTracker.SetContent`.
3. Formular: `RowFormPanel`/`FormFieldView` → `RowForm` → Tracker; `PrepareWrite`/`StoppedByForm` hält Flush und Commit auf.
4. Einfügen/Füllen: `GridEditing.PasteAsync`/`FillAsync`/`FillRows` → `ChangeTracker.SetCells` (`CellFill`, `ClipboardCell`, `AllOrNone`).
5. Zeile neu/löschen: `AddRowAsync` → `AddRow`; `DeleteKeyAsync`/`ChangeRowsAsync` → `Delete`; `Revert`.
6. PK ändern: wie 1, davor `KeyQuestionAsync`; UPDATE mit `RETURNING ROWID` → `ReadKeyAsync` → `MarkFlushed(newKeys)` → Rekey.
7. Agentenvorschlag (MCP): `ShowAgentProposal` → Dialog → `AcceptAgentProposalAsync` → Zeilen lesen → Pending.
8. Zurücksetzen aus dem Diff: `DataDiffView` → `WorkspaceLifecycle.RestoreAsync` → `ChangeTracker.Restore` → Pending.
9. Flush: `WorkspaceEditing.FlushAsync` → `FlushCoreAsync` → je Tab `FlushTabAsync` → `OracleDataEditor.FlushCoreAsync`. Ablauf: Begin, Savepoint, dann `ApplyAsync`:
   - Delete: Lock + DELETE + `OneRow`
   - Update: Lock + Vergleich der Werte + UPDATE + `OneRow`
   - Insert: INSERT + `ReadKeyAsync`

   Fehler → zurück zum Savepoint → Problem-Dialog. Erfolg → `MarkFlushed` → `History.Written` → Reload.
10. Commit: `RequestCommitAsync` (Prod: Liste) → `WorkspaceEditing.CommitAsync(shown)` → Flush → `IDataEditor.CommitAsync` → `Finish`.
11. Rollback: `WorkspaceEditing.RollbackAsync` → `Finish`. Vor DDL: `RollbackTransactionAsync` (Geschriebenes wird wieder ausstehend).
12. Undo: ↶ → `UndoLastAsync(expected)` → `UndoToAsync` → `RollbackToSavepoint` → `UndoFlush`. Aus dem Panel: `UndoToAsync(actionId, newest)`.
13. Redo: Grid über einen Flush mit `RedoOf`; Statement/Copy: `RequestRedo` → `RedoStatementAsync` → `IDataEditor.RedoAsync`.
14. DML im SQL-Editor: `StatementRunner.WriteAsync` → `WorkspaceManager.ExecuteAsync` → `ExecuteCoreAsync`.
15. PL/SQL: `StatementRunner.PlSqlAsync` → `ExecutePlSqlAsync` (drei Netze, Transaktions-ID) → ggf. `TransactionEndedOutside`.
16. LINQ-Write: `LinqView` → ModelHost (`CommandCapture`, `ConnectionSuppressor`) → `LinqStatements.ToQuery` → `StatementRunner.WriteAsync`.
17. Kopieren: `SubgraphCopyDialog`/`TableMenuBody`/`ColumnValueCopies` → `WorkspaceEditing.CopyAsync` → `CopyCoreAsync` (Array-Insert, Update mit Lock und `Rows != 1`).
18. Beenden/Schließen/Trennen: `LeaveAsync`, `FinishAllAsync`, `GuardAsync`, `CloseWorkspaceAsync`, `ExitGuard`, `WebViewCrashGuard`.
19. Sperren/Freischalten: `WorkspaceLifecycle.LockAsync`/`UnlockAsync` → `WorkspaceManager`.
20. Session verloren/zurückgesetzt/neu verbunden: `ResetSessionAsync` → `SessionReset`; `ConnectionHub`, `AutoReconnect`.
