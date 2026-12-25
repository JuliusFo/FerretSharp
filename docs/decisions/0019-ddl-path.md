# ADR 0019: DDL im SQL-Editor – ein eigener enger Schemaweg neben dem Schreibweg

- Status: akzeptiert
- Datum: 2026-10-10

## Kontext

WP-22: Tabellen anlegen und ändern passend zum DB-first-Ablauf des Nutzers („erst die DB ändern, dann die Entity“). Bisher wies der SQL-Editor jedes DDL ab (ADR 0014), weil Oracle vor und nach DDL committet – auch die offene Transaktion des Workspaces, und zwar auch in einer READ-ONLY-Transaktion (`TransactionBehaviorTests`). Gegen DDL schützten nur die Statement-Schranken der Session (ADR 0006); die Lesesperre darf dafür nicht aufgeweicht werden.

Entscheidungen des Nutzers (2026-10-06 und 2026-10-10):
- DDL auf allen schreibbaren Workspaces – Profile ohne „Schreibgeschützt“ und Prod nach dem Freischalten (WP-10). Gesperrte Workspaces nie.
- FerretSharp führt das DDL aus, nicht nur kopieren.
- Ist eine Transaktion offen, wird sie nur nach Bestätigung verworfen; der Dialog zeigt, was verloren geht. „Abbrechen“ führt nichts aus.
- Weiter abgewiesen: PL/SQL-Blöcke, `CALL`/`EXEC`, `ALTER SESSION/SYSTEM`, `COMMIT`/`ROLLBACK` und `TRUNCATE` (löscht alle Zeilen ohne Rückweg). PL/SQL-Objekte (`CREATE [OR REPLACE] PROCEDURE/FUNCTION/PACKAGE/TRIGGER/TYPE`) bleiben vorerst abgewiesen – eigene Stufe vor bzw. mit WP-26.
- Bestätigung vor jedem DDL (auf Prod mit dem Namen der Verbindung), in Skripten eine für alle DDL-Statements; der Dialog sagt, dass DDL nicht rückgängig zu machen ist.
- Den DDL-Vorschlag des Schema-Vergleichs (WP-20) im SQL-Editor öffnen und dort ausführen.
- Kein Auto-Commit-Paket vorab (Backlog).

## Entscheidung

- **Ein eigener Weg, so eng wie der Schreibweg:** `OracleSession.ExecuteDdlAsync(sql)` ist `internal`, nimmt genau ein DDL-Statement (`IsDdlStatement` → `StatementGuard.IsDdl`) und läuft nur ohne offene Transaktion – also nie in einer gesperrten Session, die immer ihre READ-ONLY-Transaktion offen hat; beides wird zusätzlich mit eigener Meldung abgewiesen. Ohne ODP.NET-Transaktion committet Oracle das DDL selbst, wie jedes DDL.
- `IsReadOnlyStatement` und `IsWriteStatement` bleiben unverändert; der Schreibweg nimmt weiter nie DDL.
- **Was als DDL gilt, entscheidet dieselbe Einordnung wie im Editor** (`SqlScript.KindOf`): erstes Wort CREATE, ALTER (nicht SESSION/SYSTEM), DROP, RENAME, COMMENT, GRANT, REVOKE, ANALYZE, AUDIT, NOAUDIT, FLASHBACK, PURGE, ASSOCIATE, DISASSOCIATE. Eigene Arten für `TRUNCATE` und PL/SQL-Objekte (`CREATE` mit PROCEDURE/FUNCTION/PACKAGE/TRIGGER/TYPE/JAVA nach `OR REPLACE`, `EDITIONABLE` …). Die Schranke verlangt zusätzlich ein einzelnes Statement und keine Bind-Variablen (Oracle erlaubt in DDL keine, ORA-01027).
- Darüber `IDataEditor.ExecuteDdlAsync` (über dieselbe Semaphore wie Flush, Statement, Undo, Commit; leert die Aktionsliste, Undo gibt es für DDL nicht) und `WorkspaceManager.ExecuteDdlAsync` (prüft `IsWritable`, bevor die Session berührt wird).
- **Rollback vorher macht die UI, nach Bestätigung:** Der Dialog im SQL-Editor zeigt die DDL-Statements, auf Prod die Verbindung und – bei offener Arbeit – die Kompaktliste der offenen Änderungen (`OpenChangesList`, auch im Prod-Commit-Dialog). „Verwerfen und ausführen“ ruft den normalen Rollback (`WorkspaceEditing.RollbackAsync`), dann das DDL. Der Core weist DDL bei offener Transaktion ohnehin ab; ein Wettlauf führt also nie zu einem stillen Commit.
- **Skripte:** DML vor einem DDL-Statement wird vor dem Lauf abgewiesen (das DDL würde sie still committen). DDL zuerst und DML danach ist erlaubt (Tabelle anlegen, dann befüllen) – die DML bleibt in der Transaktion bis zum Commit des Nutzers.
- **Danach:** Schema-Cache neu laden, Tabs verschwundener Objekte schließen, Tabellen-Tabs mit geänderter Struktur neu aufbauen (`TableTab.StructureVersion`), das C#-Modell ohne Hilfsprozess neu abgleichen (`ClrModelManager.RemapAsync`) und neue „Spalten ohne Property“ nennen (`WorkspaceLifecycle.RefreshSchemaAsync`; „Schema neu laden“ im Explorer nutzt denselben Weg). Tabs mit nicht committeten Änderungen behalten ihre Struktur – die Änderungen adressieren Spalten nach Position – und werden genannt. Nachtrag 2026-12-25: ebenso ein Tab, in dem gerade ein Wert getippt wird, bis die Eingabe beendet ist (`TableTab.StructureHeld`, `fix-write-path-leftovers.md`).
- Verlauf: DDL wie DML, mit `SqlHistoryEntry.Ddl` (ältere Dateien lesen es als `false`).
- Nachtrag R4a (Entscheidung des Nutzers 2026-10-11): Die Bestätigung fragt nur bei einer offenen **Schreib-Transaktion**, und zurückgerollt wird nur sie (`WorkspaceEditing.RollbackTransactionAsync`): Statements sind danach weg, geschriebene Grid-Änderungen werden wieder ausstehend (wie nach einem gescheiterten Commit), ausstehende bleiben. Vorher zählten ausstehende Bearbeitungen als offene Arbeit, und „Verwerfen und ausführen“ leerte alle Tabs des Workspaces, obwohl das DDL sie nie committet hätte. Tabs, die wegen nicht committeter Änderungen die alte Struktur behalten (`TableTab.StructureStale`), bauen sich nach Commit oder Rollback selbst neu auf; ihre Ansichten nehmen die Struktur immer über `TableTab.UseStructure`, damit Änderungen nie gegen eine andere Spaltenliste laufen.
- Nachtrag R4a: Mehrere Statements (Designer) werden **alle vorab** gegen die Sperre geprüft (`SqlScript.DdlRejection`), bevor das erste läuft – sonst stoppte ein abgewiesenes Statement den Lauf, nachdem die davor schon committet waren. Die Zieltabelle von `ALTER TABLE` liest ein eigener DDL-Parser (jedes Wort ist ein Name, `IF [NOT] EXISTS` wird übersprungen); vorher wurde `ALTER TABLE log …` nicht erkannt und lief ohne `LOCK TABLE`.
- **Andere offene Transaktionen:** DDL auf einer Tabelle, in die eine andere Session geschrieben und nicht committet hat, scheitert sofort mit ORA-00054 (`MODIFY`, `DROP COLUMN`, `RENAME COLUMN`, `ADD CONSTRAINT`, `CREATE INDEX`, `DROP TABLE`, `RENAME`), läuft ohne Konflikt (`COMMENT`, `GRANT`, `CREATE VIEW`) oder wartet (`ALTER TABLE … ADD`, siehe Konsequenzen) – per Integrationstest gegen Oracle 23 ermittelt.
  - Nachtrag (Wunsch des Nutzers 2026-10-11): Vor jedem `ALTER TABLE` holt sich der Schemaweg die Tabelle mit `LOCK TABLE … IN EXCLUSIVE MODE NOWAIT` (in einer kurzen ODP.NET-Transaktion, die nicht als Workspace-Transaktion zählt) und hält sie bis zum DDL; dessen implizites Commit gibt sie frei. Hält eine andere Session die Tabelle, scheitert das nach Millisekunden mit ORA-00054, und das DDL startet nicht (`TableBusyException`). Braucht keine zusätzlichen Rechte. Lässt sich die Tabelle gar nicht sperren (gibt es nicht, Objekt von SYS), läuft das DDL und meldet seinen eigenen Fehler. Nur für `ALTER TABLE` (seit R9 auch `CREATE INDEX` und `ALTER INDEX … ONLINE`): `COMMENT`/`GRANT` kollidieren nicht und würden sonst unnötig abgewiesen.
  - Bei einer solchen Sperre (Vorabprüfung oder ORA-00054) zeigt der SQL-Editor, wer sie hält – Sessions aus `V$LOCKED_OBJECT`/`V$SESSION` wie im Schreibproblem-Dialog (`LockHolderList`), auch Sessions anderer Programme; ohne Leserechte darauf ein Hinweis. Die Zieltabelle liest `SqlScript.DdlTableOf` aus dem Statement.
  - Verworfen: die Vorabprüfung allein über `V$LOCKED_OBJECT` – der übliche Entwicklerbenutzer darf die Views nicht lesen (im Test-Container ORA-00942 mit `DB_DEVELOPER_ROLE`).
  - Zusätzlich nennt der Bestätigungsdialog andere Workspaces derselben Verbindung mit offener Schreib-Transaktion und ihre Tabellen (`WorkspaceLifecycle.OtherWriters`), damit man es vorher sieht.

- Nachtrag R4b (2026-10-11): Alle Statements des SQL-Editors, des Designers und der LINQ-Konsole laufen über einen Weg, den `StatementRunner` (`WorkspaceLifecycle.Statements`): Rollback vor DDL (`DiscardTransactionAsync`), Schemaweg je Statement, Sperrhalter, Verlauf, danach Schema neu laden (`FinishAsync`); `RunDdlAsync` liegt dort. Die Einordnung der Statements ist auf `SqlTokenizer`, `SqlSplitter`, `SqlClassifier` und `SqlAnalysis` verteilt (`SqlScript` bleibt die Fassade); die Schranken der Session (`StatementGuard`) hängen nur an Tokenizer und Classifier.

## Konsequenzen

- DDL lässt sich nicht zurücknehmen; die Bestätigung und die Abweisung bei offener Transaktion sind der Schutz. Die einzige Garantie gegen ungewolltes DDL bleibt ein DB-Benutzer ohne DDL-Rechte.
- `ALTER TABLE … ADD` wartet in Oracle 23 auf die offene Transaktion einer anderen Session (`enq: TX - row lock contention`) statt mit ORA-00054 abzubrechen. Das Warten lässt sich **nicht** abbrechen: `OracleCommand.Cancel()`, ein `CommandTimeout` und das Schließen der Connection (also auch „Session trennen“) beenden es nicht; sobald die andere Transaktion endet, läuft das DDL durch (Versuch gegen Oracle 23 Free in WP-22). Abhilfe ist nur, die andere Transaktion zu committen oder zu verwerfen – deshalb startet der Schemaweg `ALTER TABLE` nur, wenn er die Tabelle vorher sperren konnte. Ein Rest bleibt: Schreibt eine andere Session genau zwischen `LOCK` und dem impliziten Commit des DDL, kann das DDL doch warten (dafür bleibt der Hinweis in der Laufanzeige); andere DDL-Formen, die warten und hier nicht geprüft wurden, sind nicht abgedeckt.
- DDL verändert den Snapshot anderer gesperrter Workspaces (ORA-01466); deren Abfragen starten wie bisher einen neuen Snapshot und wiederholen.
- PL/SQL-Objekte, Trigger aus Vorlagen (WP-26) und PL/SQL ausführen brauchen eine eigene Entscheidung (Splitter für `/`-Blöcke, Kompilierfehler aus `ALL_ERRORS` statt ORA-24344).

## Nachtrag WP-26 (2026-10-12)

- Trigger auf Tabellen und Views nimmt der Schemaweg seit WP-26 an: ADR 0021. Procedures, Functions, Packages, Types, System-Trigger und PL/SQL-Blöcke bleiben abgewiesen.

## Nachtrag R5a (2026-10-13, Gesamt-Review 3.31.0, A9)
Entscheidung des Nutzers: Was wie TRUNCATE Zeilen ohne Rückweg entfernt, wird wie TRUNCATE nie ausgeführt (`SqlStatementKind.Truncate`, Leseweg, Schemaweg und SQL-Editor): `ALTER TABLE … TRUNCATE/DROP [SUB]PARTITION[S]`, `FLASHBACK TABLE … TO` einen Zeitpunkt, eine SCN oder einen Restore Point und `PURGE`. `FLASHBACK TABLE … TO BEFORE DROP` (holt eine gelöschte Tabelle zurück) bleibt DDL, ebenso `DROP TABLE … PURGE` (wie `DROP TABLE` mit Bestätigung).

## Nachtrag R6a (2026-10-17, Gesamt-Review 3.40.0, SE-8)
Entscheidung des Nutzers: Auch `DROP TABLE … PURGE` (am Papierkorb vorbei, kein `FLASHBACK … TO BEFORE DROP` mehr möglich) und `DROP USER … CASCADE` (ein Schema mit allen Objekten, ohne Papierkorb) werden wie TRUNCATE nie ausgeführt. Ein normales `DROP TABLE` und `DROP USER` ohne `CASCADE` (scheitert, solange dem User Objekte gehören) bleiben DDL. Grenze: Ist der Papierkorb abgeschaltet (`recyclebin = OFF` für Session oder System), ist auch ein normales `DROP TABLE` endgültig – das sieht FerretSharp dem Statement nicht an; `ALTER SESSION` führt der Editor ohnehin nicht aus.

## Nachtrag R9 (2026-11-12, Gesamt-Review 3.70.0, A3 und A17)
Entscheidung des Nutzers: Auch diese Formen werden wie TRUNCATE nie ausgeführt (gegen Oracle 23 gemessen):
- `ALTER TABLE … MOVE [ONLINE] INCLUDING ROWS WHERE …`, ebenso `SPLIT`/`MERGE PARTITION(S) … INCLUDING ROWS`: Nur die Zeilen der Bedingung bleiben, die anderen sind weg, ohne Eintrag im Papierkorb (10 Zeilen → 5).
- `DROP TYPE … FORCE`: Die Spalten dieses Typs in anderen Tabellen sind danach weg (unused). Ohne `FORCE` lehnt Oracle ab, solange eine Tabelle den Typ nutzt (ORA-02303).
- `ALTER TYPE … DROP ATTRIBUTE … CASCADE` und `… INVALIDATE`: Die Werte des Attributs sind in jeder Tabelle weg (auch nach erneutem `ADD ATTRIBUTE` NULL). Ohne eins von beiden lehnt Oracle ab, solange eine Tabelle den Typ nutzt (ORA-22312). `INVALIDATE` steht nicht in der Frage des Reviews, wirkt aber gemessen gleich – Vorschlag (nicht bestätigt).

Gemessen außerdem: `CREATE INDEX … ONLINE` und `ALTER INDEX … REBUILD ONLINE` warten wie `ALTER TABLE … ADD` auf jede offene Transaktion auf der Tabelle, auch über einen Abbruch hinweg (164 s). Der Schemaweg holt sich deshalb auch vor `CREATE INDEX` die Tabelle und vor `ALTER INDEX … ONLINE` die Tabelle des Index (`ALL_INDEXES`). Ohne `ONLINE` scheitern beide sofort mit ORA-00054.

## Nachtrag WP-83 (2026-11-10)
Entscheidung des Nutzers: Der DDL-Vorschlag des Schema-Vergleichs lässt sich **auch direkt im Vergleich** ausführen; „Im SQL-Editor öffnen“ bleibt (beim Start von WP-22 hieß es noch „im SQL-Editor öffnen statt direkt im Vergleich ausführen“). Der Weg ist derselbe wie im Designer: `DdlDraftPanel` → `StatementRunner.RunDdlAsync` → Schemaweg, mit der Bestätigung aus `DdlConfirmDialog` (Prod mit Namen, offene Schreib-Transaktion nur nach Rückfrage verworfen), gesperrte Workspaces nie. Es läuft im aktiven Workspace der Zielverbindung, ein Ziel je Lauf, und nur Schritte mit `IsExecutable` – Hinweise (Drops, Umbenennungen, Entscheidungen) bleiben dem SQL-Editor.

## Nachtrag (2026-12-23, Tiefen-Review 3.83.0 SQL-Lauf, A21)
Entscheidung des Nutzers: Auch `ALTER TABLE … NO FLASHBACK ARCHIVE` wird nie ausgeführt. Gemessen (Oracle 23.26): Die Historientabellen (`SYS_FBA_HIST_…`) sind sofort weg, wie bei `ALTER FLASHBACK ARCHIVE … PURGE`.

## Nachtrag (2026-12-24, Tiefen-Review 3.83.0 Schema-Vergleich und Audit, A3, A20–A23)

Der Lauf aus dem Schema-Vergleich gehört zur gelesenen Datenbank und zum Dienst, nicht zum Dialog:
- Jede Seite merkt sich, mit welcher Adresse und welchem User sie gelesen wurde (`SideResult.ReadWith`). Passt das gespeicherte Profil oder die offene Session nicht mehr dazu, läuft nichts, und der Dialog sagt, was zu tun ist.
- Fortschritt, Abbruch und Ergebnis hält `DdlRunState` im `SchemaCompareService`. Sie überstehen den Neuaufbau der Seite; nach Erfolg, Fehler, Abbruch und ungewissem Ende wird das Ziel neu gelesen.
- `StatementRunner.RunDdlAsync` lehnt einen Schritt ab, der nur ein Hinweis ist. Bis dahin hing das allein am Filter des Dialogs.
