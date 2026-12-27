# Tiefen-Review Schreibweg 3.84.0 (2026-12-25)

Auftrag des Nutzers: „Review Schreibweg – Auto-Lauf von deep-review: prüfen, beheben, offener PR, kein Merge“. Zweites Review dieses Ablaufs; das erste (`review-3.75.0-write-path.md`, R11) ist 17 Tage und acht Tiefen-Reviews alt. Seitdem kamen Tabs in eigenen Fenstern, verknüpfte Tabs, Vorschläge von Agenten und das Zurücksetzen aus dem Datenvergleich dazu.

**Die Grenzen** hat der Nutzer nach dem Lauf bestätigt (`.claude/skills/deep-review/flows.md`, `write-path`), die Invarianten stammen aus dem ersten Review. Wegen der Größe enger gefasst: Der Text der Statements, der ModelHost, der Planer der Kopie und die Werkzeuge der Agenten blieben draußen, sie hatten im Dezember eigene Tiefen-Reviews.

Zuerst entstand eine **Landkarte** (Anhang): 23 Eintrittspunkte, rund 9.500 Zeilen vollständig gelesen. Dann vier Agenten nach Blickwinkel, nur lesend, auf einer festen Kopie von `1df5e122` (3.84.0 plus Unreleased):
- **WD** – Daten
- **WS** – Zustand und Nebenläufigkeit
- **WI** – Schranken und Prod
- **WT** – Tests, mit einer Mutations-Stichprobe in eigenen Kopien

Doppelte Befunde sind zusammengeführt. Jeder ist im Code nachgeprüft.

**Belege:**
- **Nachgestellt** = ein Test zeigte das falsche Verhalten am alten Code, oder er scheitert, sobald der Fix zurückgenommen ist (Gegenprobe, Teil C).
- **Nachgestellt im Grid** = mit dem echten AG Grid 36.2 und `grid.js` im Browser, alter und neuer Stand.
- **Gemessen** = gegen Oracle 23 in einem eigenen Container.

**Ergebnis:** 4× S, 11× M, 14× K, alle behoben bis auf die zweite Hälfte von A16 (Backlog). Umgesetzt als R24 (Branch `wp/r24-review-write-path`, Protokoll `docs/work-packages/r24-review-write-path.md`, Release 3.85.0).

Schwere: **S** falsche Daten, Datenverlust, Sicherheitslücke, Hänger · **M** falsches Verhalten in realistischen Fällen · **K** Kleinkram.

## Invarianten

| # | Invariante | Ergebnis vor R24 |
|---|---|---|
| 1 | Was nach dem Commit in der Datenbank steht, ist genau das, was der Nutzer gesehen und bestätigt hat. Ausnahme: was die Datenbank selbst füllt; das steht danach in der Anzeige | Lücke: **A1**, **A3**; A5, A6, A12, A15; Rand A19, A24, A25 |
| 2 | Jede Änderung trifft genau die gemeinte Zeile; ist das nicht sicher, wird abgelehnt | Lücke: **A2**, **A4**; A10, A11. Sperre, Vergleich und „genau eine Zeile“ im Schreibvorgang selbst halten |
| 3 | Undo und Redo nehmen genau das zurück oder wieder auf, was die Anzeige nennt; Anzeige, Tracker und Datenbank stimmen auch nach Fehler, Abbruch und Teilerfolg überein | Lücke: A7, A8, A9, A13, A14; Rand A21–A23, A29 |
| 4 | Nichts wird außerhalb der Transaktion des Workspaces geschrieben oder committet; eine gesperrte Session schreibt nie | Hält |

Drei Ursachen tragen die meisten Befunde:
- **Eine Zeile wurde über etwas benannt, das sich bewegt:** Position im Grid (A2), Schlüssel, der früher einer anderen Zeile gehörte (A4), eine Zeile, die der Tracker nicht mehr führt (A6).
- **Eine Entscheidung galt länger als das, wofür sie getroffen wurde:** Überschreiben (A10), Klick (A11), Bestätigung (A12, A15), Lauf einer aufgegebenen Session (A9, A22).
- **Nur die Tabs, die selbst geschrieben hatten, wurden neu gelesen,** nicht die, die das Geschriebene zeigten (A13, A14).

## A. Befunde

Orte ab `src/`: `Core` = `FerretSharp.Core`, `UI` = `FerretSharp.UI`, `WE` = `UI/State/Workspaces/WorkspaceEditing`.

### Schwer

| # | Ort | Befund → Lösung | Beleg | Stand |
|---|---|---|---|---|
| A1 | `Core/Data/ChangeTracker` | **Eine als gelöscht gezeigte neue Zeile wurde eingefügt.** Neue Zeile schreiben, zum Löschen markieren, ↶: Der INSERT war zurückgenommen, die Löschmarke blieb. Das Grid zeigte die Zeile gelöscht, der nächste Commit fügte sie ein.<br>→ Eine solche Zeile gibt es nirgends (`RowChange.IsUnwanted`): Sie wird nicht geschrieben und nicht gezählt; nur ein Redo holt sie zurück. | nachgestellt | behoben |
| A2 | `UI/wwwroot/js/grid.js`, `UI/Components/Grid/FerretGrid`, `UI/State/Grid/GridEditing` | **Ein getippter Wert konnte in einer anderen Zeile landen.** AG Grid hält einen Editor über das Neulesen offen; rückten die Zeilen dabei, lag er auf der Zeile, die jetzt an der Position stand. Der Vergleich beim Schreiben merkt das nicht: Er prüft die falsche Zeile gegen ihren eigenen Stand.<br>→ Ein verschobener Editor schließt mit Hinweis. Jeder ändernde Aufruf nennt den Stand der Zeilen (`GridPage.Moves`), mit einem anderen lehnt .NET ab. | nachgestellt im Grid: Zeile 7 statt 6 | behoben |
| A3 | `grid.js`, `UI/Components/Grid/FormFieldView`, `UI/State/Grid/TableGridColumns` | **Eine Zelle öffnen und verlassen änderte ihren Wert.** Ein einzeiliges Feld entfernt Zeilenumbrüche, ein mehrzeiliges macht aus CRLF ein LF.<br>→ Werte mit Umbruch öffnen mehrzeilig, Unverändertes wird nicht geschrieben, Geändertes behält die Art seiner Umbrüche (`LineBreaks`). | nachgestellt im Grid: „Strasse 1Hinterhaus“ | behoben |
| A4 | `GridEditing.SetContentAsync`, `Core/Data/RowIndex` | **Der LOB-Editor konnte in eine andere Zeile schreiben,** wenn ein geänderter Primärschlüssel geschrieben, zurückgenommen oder von einer anderen Zeile übernommen war: Er folgte dem letzten bekannten Umzug, auch einem von vor dem Öffnen.<br>→ Er folgt nur, was seit dem Öffnen geschah (`ChangeTracker.KeySince`); eine gelöschte Zeile lehnt er ab. | nachgestellt | behoben |

### Mittel

| # | Ort | Befund → Lösung | Beleg | Stand |
|---|---|---|---|---|
| A5 | `TableGridColumns` | **Eine auf NULL gesetzte Zelle zeigte beim Öffnen wieder den alten Wert,** und das Verlassen verwarf die Änderung.<br>→ Der Editor beginnt mit dem ausstehenden Wert, auch wenn er NULL ist. | nachgestellt | behoben |
| A6 | `GridEditing`, `TabView` | **Der LOB-Text einer neuen Zeile ging verloren,** wenn sie bei offenem Editor committet wurde: Er kam in eine Änderung, die niemand mehr führt, gemeldet als Erfolg.<br>→ Er geht an die Zeile, die daraus wurde, sonst Ablehnung. | nachgestellt | behoben |
| A7 | `ChangeTracker.Adopt` | **Eine bearbeitete Zeile zeigte nach F5 in den übrigen Spalten den alten Stand;** ein Wert, den ein Kollege geändert hatte, ließ sich nicht einmal zurücktippen.<br>→ Die übrigen Spalten zeigen den gelesenen Stand, die bearbeitete vergleicht weiter mit dem Wert, auf dem sie bearbeitet wurde. | nachgestellt | behoben |
| A8 | `ChangeTracker.UndoFlush` | **↶ drehte die Reihenfolge neuer Zeilen um;** bei einer Tabelle, die auf sich selbst verweist, scheiterte das nächste Schreiben.<br>→ Reihenfolge wie angelegt. | nachgestellt | behoben |
| A9 | `WE` | **Ein Schreiben, das auf das Öffnen seiner Session wartete, lief in der nächsten weiter,** wenn man sie inzwischen trennte. Seine Zeilen blieben ausstehend und kamen beim nächsten Schreiben ein zweites Mal hinein.<br>→ Der Editor wird je Lauf einmal geholt, danach zählt `WriteRun.Stale`. | nachgestellt | behoben |
| A10 | `WE.ContinueAsync` | **„Überschreiben“ überlebte den Versuch, für den es gewählt war,** wenn er danach an etwas anderem scheiterte (Statement läuft, Formular, Export, Datenbankfehler). Ein späteres Schreiben nahm die Zeile ungeprüft.<br>→ Jeder Ausgang außer einer weiteren Frage räumt die Entscheidung weg. | nachgestellt, neun Wege | behoben |
| A11 | `WriteProblemDialog`, `KeyChangeDialog` | **Ein Doppelklick beantwortete auch die nächste Frage,** die an derselben Stelle erschien.<br>→ Der zweite Klick eines Doppelklicks zählt nicht, wie schon bei Commit und Verlassen. | nachgestellt | behoben |
| A12 | `UI/State/Workspaces/WorkspaceLifecycle` | **Ein bestätigter Rollback verwarf auch, was nach der Frage dazukam** (ein Tab in eigenem Fenster, ein Statement).<br>→ Der Stand beim Fragen gilt (`RollbackShown`), sonst wird erneut gefragt; der Dialog listet, was verworfen wird. | nachgestellt | behoben |
| A13 | `WE.CommitAsync` | **Nach einem Commit, den Oracle ablehnt (ORA-02091), blieben Tabs veraltet,** die Geschriebenes nur zeigten.<br>→ Ein Weg für jedes Ende ohne Commit (`EndedWithoutCommit`), alle Tabellen-Tabs lesen neu. | nachgestellt | behoben |
| A14 | `WE.Undo` | **Nach ↶ für einen geschlossenen Tab** zeigte ein anderer Tab derselben Tabelle weiter das Geschriebene.<br>→ Alle Tabs der Tabelle lesen neu, auch nach dem Schreiben. | nachgestellt | behoben |
| A15 | `SqlView`, `DdlConfirmDialog`, `DdlDraftPanel`, `StatementRunner` | **Die Bestätigung vor DDL hielt die Transaktion nicht fest, die sie zeigte:** Was danach geschrieben wurde, rollte sie ungesehen mit zurück.<br>→ Sie hält den Stand beim Fragen; mit mehr läuft nichts, mit Hinweis. | nachgestellt | behoben |

### Klein

| # | Befund → Lösung | Beleg | Stand |
|---|---|---|---|
| A16 | Ein verknüpfter Tab in eigenem Fenster las neu und verwarf eine offene Zelle. → Der Wert wird zuerst übernommen; ausstehend oder abgelehnt bleibt der Tab bei seinen Zeilen. Beim Schreiben des Tests zeigte sich ein zweiter Weg daran vorbei (jedes Zeichnen der Shell), ebenfalls behoben. | nachgestellt | behoben; der Strukturwechsel eines fremden Workspaces in `fix-write-path-leftovers.md` |
| A17 | Während ein Workspace gesperrt wurde, nahm das Grid noch Eingaben an. → Es ist solange nicht bearbeitbar. | nachgestellt | behoben |
| A18 | Scheiterte eine Kopie von Prod, standen Zeilenwerte im Meldungsverlauf der Zielverbindung. → Maskiert. | nachgestellt | behoben |
| A19 | Der Vorschlag eines Agenten zeigte „= NULL“, geschrieben wurde der Default. → NULL wird geschrieben. | nachgestellt | behoben |
| A20 | Die Frage, wer eine Zeile sperrt, lief ohne Zeitgrenze auf der Explorer-Session; das Schreibproblem erschien erst danach. → Höchstens 3 s, dann ohne Namen. | nachgestellt | behoben |
| A21 | Ctrl+S in einem eigenen Fenster verdrängte einen Commit, der auf eine Antwort wartete. → Abgelehnt mit Hinweis. | nachgestellt | behoben |
| A22 | Statement, PL/SQL, Kopie und Redo zählten als geschrieben, auch wenn ihre Session inzwischen aufgegeben war. → Sie gelten als abgebrochen. | nachgestellt | behoben |
| A23 | „Ausgang unbekannt“ auch dann, wenn das COMMIT nie gesendet wurde. → `DatabaseException.WasSent`; dann schlicht „nicht committet“. | nachgestellt | behoben |
| A24 | Ein im Formular getippter Wert verschwand still mit seiner Zeile. → Hinweis. | nachgestellt | behoben |
| A25 | Entf ließ markierte, nicht mehr geladene Zeilen still aus. → Es löscht nichts und sagt warum. | nachgestellt | behoben |
| A26 | „Ausstehendes als SQL“ zeigte andere Spalten im Lock, als das Schreiben vergleicht. → Dieselben. | nachgestellt | behoben |
| A27 | Emoji zählten in `VARCHAR2(n CHAR)` doppelt; ein passender Text wurde abgelehnt. → Gezählt wie in Oracle: `VARCHAR2`/`CHAR` nach Zeichen, `NVARCHAR2`/`NCHAR` nach UTF-16-Einheiten. | gemessen, nachgestellt | behoben |
| A28 | Eine Spalte wie `NUMBER(5,40)` führte beim Tippen zu einem Überlauf statt zu einer Meldung. → Abgelehnt mit Grund. | nachgestellt | behoben |
| A29 | Zeilen, die aufeinander verweisen, wurden nur beim Zurücksetzen in der richtigen Reihenfolge geschrieben. → Auf jedem Weg. | nachgestellt | behoben |

**Im Code-Review des Branches gefunden und behoben** (Einzelheiten im Protokoll): zwei mittlere Fehler in den Fixes selbst, darunter ein Rückschritt durch A7, und zwei mittlere von früher mit derselben Ursache: Was in einer Zelle oder im Formular über einem Wert getippt war, überschrieb ungefragt, was das Neulesen dort inzwischen gebracht hatte. Eine Zelle lehnt es jetzt mit Hinweis ab, im Formular wählt der Nutzer.

**Bekannte Grenze:** Zeilen mit ROWID-Schlüssel und zum Löschen markierte zeigen nach F5 weiter den gesehenen Stand (A7 gilt für sie nicht). Bei ihnen ist die ganze gesehene Zeile der Vergleich, Entscheidung aus R11 (A2).

## B. Struktur

Nicht umgesetzt, im Backlog (`docs/backlog/grid.md`):
- **B1 (M):** Entscheidungen (Überschreiben, Schlüssel) und Editor am `WriteAttempt` statt je Workspace. A10 wäre damit nicht möglich gewesen; heute räumt `ContinueAsync` auf.
- **B2 (M):** Eine Klasse für „Frage mit festgehaltenem Stand“: Commit, Rollback, Verlassen und DDL halten ihn je für sich.
- **B3 (S):** Ein gemeinsamer Rundlauf-Test für alle Zelleditoren (öffnen, nichts ändern, schließen: keine Änderung).

## C. Tests

WT hat 106 Brüche einzeln eingebaut, je gegen Core.Tests und UI.Tests. **51 fing kein Unit-Test:** 7 davon fangen Integrationstests, 10 sind gleichwertig zum Original, 34 waren echte Lücken. Eine davon war ein Fehler im Produkt (A10).

Dazu ist fast jeder Fix einmal zurückgenommen worden (51 Gegenproben). 13 fielen zuerst nicht auf; für 12 davon gibt es jetzt Tests, beim letzten (A9) sichern zwei Prüfungen dasselbe ab, und jede einzelne ist entbehrlich. Der Test zu A16 fand dabei den zweiten Weg.

Größte Ursache der Lücken: **Der Fake war freundlicher als die Session.** Er behielt nach einem gescheiterten Rollback die Transaktion, begann vor einem gescheiterten Schreiben keine und nahm ein COMMIT ohne Transaktion an. Er verhält sich jetzt wie `OracleSession`.

Die Lücken und was sie jetzt fängt (Tests in `FerretSharp.UI.Tests`, wenn nicht anders gesagt):

| Bruch | Jetzt gefangen von |
|---|---|
| Entscheidungen überleben ein gelungenes Schreiben; bestätigte Schlüssel bleiben | `KeyChangeQuestionTests.A_key_written_anyway_and_taken_back_is_asked_about_again`, `WorkspaceEditingTests.Overwrite_counts_for_the_attempt_it_was_chosen_in_and_no_other` |
| … überleben neue Zeilen oder einen Datenbankfehler | Code entfernt: `ContinueAsync` räumt an einer Stelle auf |
| „Überschreiben“ für eine Zeile gilt für alle | Core `OracleDataEditorTests.Overwriting_one_row_does_not_overwrite_the_next` |
| Formular: ungültiger Wert hält das Schreiben nicht auf, gültiger geht nicht mit | `FerretGridReadTests.A_write_takes_the_values_typed_in_the_form_or_says_why_not` |
| Commit und Verlassen auf Prod geben das Gezeigte nicht weiter (3 Brüche) | `WorkspaceLifecycleTests.A_commit_on_prod_goes_on_after_a_problem_only_with_what_its_question_showed` |
| Fortgesetzter Commit vergisst die verworfene Formulareingabe | `WorkspaceEditingTests.A_commit_goes_on_past_a_form_value_the_user_dropped` |
| Aufgegebener Rollback vor DDL verwirft Ausstehendes; Tabs lesen nicht neu | `WorkspaceEditingTests.Giving_up_a_hanging_rollback_keeps_the_edits_only_before_ddl` |
| Redo nimmt ein anderes Schreiben als das genannte | `WorkspaceEditingTests.A_redo_of_another_write_than_the_next_is_refused` |
| Bearbeitete Zeile sperrt das wartende Redo nicht | `WorkspaceEditingTests.An_edit_blocks_the_redo_of_the_write_that_still_waits` |
| Statement oder Kopie beendet Redo nicht (2 Brüche) | `WorkspaceEditingTests.A_new_statement_or_copy_forgets_the_writes_taken_back` |
| Undo einer aufgegebenen Session wirkt in der neuen | `WorkspaceEditingTests.An_undo_that_ends_after_its_session_was_given_up_changes_nothing` |
| Schlüsselfrage einer aufgegebenen Session erscheint in der neuen | `KeyChangeQuestionTests.Keys_counted_for_a_session_given_up_are_not_asked_about` |
| Zweiter Klick trifft die Frage des nächsten Workspaces | `WorkspaceEditingTests.A_second_click_does_not_answer_the_question_of_the_next_workspace` |
| Zweimal geschriebene Spalte behält den gelesenen Wert dazwischen | Core `EditingTests.A_column_written_again_no_longer_goes_by_the_row_read_before` |
| Gescheiterter Commit bei offener Transaktion leert den Verlauf | Core `OracleDataEditorTests.A_commit_that_fails_with_the_transaction_still_open_keeps_what_can_be_undone` |
| Tab-Leiste schließt Tabs, obwohl inzwischen ein Statement läuft | `WorkspaceLifecycleTests.The_tabs_of_a_failed_bar_stay_while_a_statement_begun_since_runs` |
| Workspace bleibt belegt, bis die aufgegebene Session geschlossen ist | `WorkspaceEditingTests.A_workspace_is_free_before_the_session_given_up_has_closed` |
| Vorschlag eines Agenten: nach der Rückfrage im anderen Fenster nicht erneut geprüft | `AgentWindowTests.A_proposal_is_not_applied_to_a_workspace_that_changed_while_its_window_was_asked` |
| Grid eines gesperrten Workspaces ist bearbeitbar | `FerretGridReadTests.The_grid_of_a_locked_workspace_is_not_editable` |
| Mit der Transaktion verworfene Eingaben werden nicht gemeldet | `StatementRunnerTests.Edits_dropped_with_the_transaction_a_block_ended_are_named` |
| Zustimmung zum Verwerfen deckt auch mehr Geschriebenes | `LostWorkTests.Agreeing_to_drop_written_rows_does_not_cover_more_of_them` |

Fünf weitere Brüche bleiben ungefangen, weil eine zweite Prüfung dasselbe leistet: die Zeilenzahl in `IsCoveredBy`, die Vorprüfung in `CommitAllAsync`, die doppelte Antwort auf „andere Zeilenzahl“, „Verwerfen“ im Redo und zwei Fragen für denselben Workspace (seit A21 nicht mehr möglich).

Überflüssig und entfernt: `Closing_the_bar_after_its_error_leaves_a_tab_in_its_own_window_open` (steckt jetzt in `Closing_the_bar_after_an_error_drops_only_what_its_own_tabs_hold`); zwei Tests `Commit_without_the_transaction…` sind eine Theorie.

## D. Doku

- ADR 0007 („Überschreiben“ gemerkt bis Commit) und ADR 0018 (Konflikt im Redo) beschrieben einen überholten Stand, berichtigt.
- `ui-windows.md` sagte, jede Frage bleibe offen, wenn eine getippte Zelle ihre Antwort aufhält; das gilt nur für vier. Berichtigt.

## Entscheidungen des Nutzers (2026-12-25)

Im Auto-Lauf festgelegt, danach vorgelegt und bestätigt („Bestätigen, Formular ändern“):

| Verhalten | Verworfene Alternative |
|---|---|
| Ein geänderter Text behält die Art seiner Zeilenumbrüche (CRLF bleibt CRLF) (A3) | speichern, wie das Feld ihn liefert (immer LF) |
| Rücken die Zeilen oder kommt die Zelle mit einem anderen Wert zurück, schließt der Zelleditor mit Hinweis, die Eingabe ist weg (A2, Code-Review) | offen lassen und den neuen Wert daneben zeigen |
| **Im Formular bleibt der getippte Text stehen,** der neue Wert erscheint darunter, der Nutzer wählt; bis dahin wird nichts geschrieben (geändert auf Vorschlag nach dem Auto-Lauf) | die Eingabe verwerfen wie im Grid |
| Eine bearbeitete Zeile zeigt nach F5 fremde Änderungen in den übrigen Spalten (A7) | alter Stand bis zum Commit |
| Rollback listet, was er verwirft, und fragt erneut, wenn etwas dazukam (A12) | ohne Liste, nur erneut fragen |
| Ctrl+S wird abgelehnt, solange eine Frage wartet (A21) | die Frage nach vorn holen |
| Entf löscht nichts, wenn ein Teil der Auswahl nicht geladen ist (A25) | die geladenen löschen und den Rest nennen |
| Ein Agent, der NULL vorschlägt, schreibt NULL statt des Defaults (A19) | der Dialog zeigt „Default“ |
| Ein verknüpfter Tab übernimmt den offenen Zellwert als ausstehend und bleibt stehen (A16) | erst folgen, wenn der Nutzer fertig ist |
| Wer sperrt, wird höchstens 3 s gesucht (A20) | länger warten |
| Die Grenzen des Ablaufs `write-path` in `flows.md` sind enger gefasst (siehe oben) | wie bisher |

## Ohne Befund geprüft (Auszug)

- **Schranken:** Schreib-, Schema- und PL/SQL-Weg nur wie in ADR 0006, 0019 und 0053; eine gesperrte Session beginnt keine Schreibtransaktion; Entsperren gilt je Workspace und nie über einen Neustart.
- **Schreibvorgang:** Jeder Einstieg läuft allein und hinter eigenem Savepoint, jeder Fehler geht dorthin zurück. Lock, Vergleich und „genau eine Zeile“ stehen bei jedem UPDATE und DELETE. Alle Werte sind Binds.
- **Prod:** Commit-Bestätigung, Verlassen und Beenden nach einem Absturz halten den gezeigten Stand, auch über ein Schreibproblem hinweg.
- **PL/SQL, das die Transaktion beendet:** wird erkannt, das Grid vergisst sein Geschriebenes.

## Verdacht, nicht nachgestellt

- `VARCHAR2(n BYTE)` in einer Datenbank mit 8-Bit-Zeichensatz: Die Länge wird als UTF-8 gerechnet, ein passender Text mit Umlauten würde abgelehnt. Keine falschen Daten; im Backlog.

## Anhang: Landkarte

Pfade relativ zu `src/`. Zustände einer Zelle im Tracker: Pending → Flushed (geschrieben, in der Transaktion) → Committed (Tracker geleert). Abkürzungen: Core = `FerretSharp.Core`, UI = `FerretSharp.UI`.

### Kern
- `IDataEditor` (Core/Data/DataEditing.cs), einzige Implementierung `OracleDataEditor` über die interne Naht `IWriteSession`/`OracleWriteSession`. Jede Aktion läuft durch `OneAtATimeAsync` hinter eigenem Savepoint (`FS_FLUSH_n`, `FS_COPY_n`, `FS_EXEC_n`, `FS_PLSQL_n`). `WriteLog`: Aktion ↔ Savepoint, Redo-Stapel. `Actions`/`Undone` sind leer, wenn keine schreibende Transaktion offen ist.
- `OracleSession` (.Transactions, .PlSql): Modi None/ReadOnly/ReadWrite; Begin, Savepoint, Commit, Rollback, `ExecuteNonQueryAsync` (einzeln und Array), `ExecuteLockingReaderAsync`, `ExecutePlSqlAsync`, `ExecuteDdlAsync`; `StatementGuard`.
- `DmlBuilder`: Lock, Update, Delete, Insert (RETURNING ROWID), Describe.
- `ChangeTracker` (+ `.Restore`) je Tabellen-Tab: `RowChange` (Original, pending, flushed, geladen), `RowIndex` (Schlüssel → Änderung, Umschlüsseln), `EditHistory` (Undo von Ungeschriebenem), `FlushBatch` (Undo eines Flushs), `WriteGate` (lehnt Bearbeitung ab, solange sein Workspace schreibt).
- `AppWork` (app-weit): `Writes` (`WorkspaceWrites` je Workspace: laufende `WriteRun`, Overwrite, KeysConfirmed), `Gates`, `Halts`, `GridWriteHistory`.
- `WorkspaceEditing` (`.cs`, `.Undo`, `.Keys`): `TryBegin`-Matrix, Flush/Commit/Rollback, Halt-Dialog (`FlushProblem`, `KeyChangeQuestion`), `ContinueAsync`, `RestorePending`, `SessionReset`, `TransactionEndedOutside`, `Finish`, `Forget`.
- `StatementRunner`: WriteAsync, PlSqlAsync, DdlAsync, DiscardTransactionAsync, RunDdlAsync.
- `WorkspaceLifecycle`: Bestätigungen (Prod), Verlassen (`GuardAsync`, `LeaveAsync`), Sperren/Freischalten, Redo-Fragen, Session trennen, `TypedElsewhereAsync`.

### Eintrittspunkte → Kette
1. Zelle tippen: `grid.js` (`commitEdit`, `ValidateEdit`, `OnCellEdit`) → `FerretGrid` → `GridEditing.Edit` → `ValueInput`/`OracleTypeMapper.Parse` → `ChangeTracker.SetValue` → Pending.
2. LOB/Inhalt: `FerretGrid.OnLobCell`/LOB-Editor → `GridEditing.SetContentAsync` → `ChangeTracker.SetContent`.
3. Formular: `RowFormPanel`/`FormFieldView` (State/Grid/`FormCursor`, `GridFormActions`) → Tracker; `ShellState.PrepareWrite`/`WorkspaceEditing.StoppedByForm` hält Flush und Commit auf.
4. Markierte Zellen, Einfügen, Ausfüllen, „Wert setzen“, Entf: `OnFillValue`, `OnPaste`, `OnClearMarks`, `OnFillDown`, `OnDeleteKey` → `GridEditing.PasteAsync`/`FillAsync`/`FillRows`/`DeleteKeyAsync` (Nachlesen nicht geladener Zeilen) → `ChangeTracker.SetCells`/`Delete`.
5. Neue Zeile, Zeile löschen, zurücksetzen: `AddRowAsync`, `ChangeRowsAsync`; Änderungsübersicht `ChangesPanel` (Zelle/Zeile/Tab verwerfen) → `Revert`/`DiscardPending`.
6. Ungeschriebenes Undo/Redo (Ctrl+Z/Y): `OnEditHistoryKey` → `ChangeTracker.UndoEdit`/`RedoEdit`.
7. Agentenvorschlag: `WorkspaceLifecycle.Agent` `ShowAgentProposal` → `AgentProposalDialog` → `AcceptAgentProposalAsync` → `ImportPendingAsync` (`.PendingImport`) → Pending.
8. Zurücksetzen aus dem Datenvergleich: `DataDiffView` → `WorkspaceLifecycle.RestoreAsync` (`.TimeTravel`) → `ImportPendingAsync` → `ChangeTracker.Restore` → Pending.
9. Flush: Ctrl+S (`ShellActions`, `SatelliteActions`), `WorkspaceActionsBar` → `Lifecycle.FlushAsync` (TypedElsewhere) → `WorkspaceEditing.FlushAsync` → `StoppedByForm` → `RunAsync` → `FlushCoreAsync` → je Tab `FlushTabAsync` (Schlüsselfrage → `IDataEditor.FlushAsync`) → `OracleDataEditor.FlushCoreAsync`: Begin, Savepoint, je Operation Lock+Vergleich+DML+`OneRow` bzw. Insert+`ReadBackAsync` → Fehler: Rollback zum Savepoint, Halt; Erfolg: `MarkFlushed`, `History.Written`, `KeepRedoable`, Reload → `Adopt`/`Store`.
10. Antwort auf ein Schreibproblem / eine Schlüsselfrage: `Lifecycle.ResolveProblemAsync`/`AnswerKeyQuestionAsync` (.Windows) → `ResolveAsync`/`AnswerKeyQuestionAsync` → `ContinueAsync` (Flush, Commit mit `Shown`/`ShownRows`, Redo).
11. Commit: `RequestCommitAsync` → Prod: `AskToCommit`/`CommitShown` → `CommitAsync(shown)` → `WorkspaceEditing.CommitAsync` → Flush → `IDataEditor.CommitAsync` → `Finish`.
12. Rollback: `RequestRollback` → `RollbackAsync` → `Finish`. Vor DDL: `RollbackTransactionAsync` (Geschriebenes wieder ausstehend).
13. Undo: ↶ `UndoLastAsync(shown)`, Panel `UndoToAsync(action, newest)` → `IDataEditor.UndoToAsync` → `UndoFlush`.
14. Redo: `RequestRedo` → Grid `RedoGridAsync` (Flush mit `RedoOf`); Statement/Kopie `ConfirmRedo` → `RedoStatementAsync` → `IDataEditor.RedoAsync`; andere Zeilenzahl → `ResolveRedoRowsAsync`.
15. DML im SQL-Editor: `SqlView` → `StatementRunner.WriteAsync` → `WorkspaceManager.ExecuteAsync` → `OracleDataEditor.ExecuteCoreAsync`.
16. PL/SQL: `StatementRunner.PlSqlAsync` → `ExecutePlSqlAsync` (Textprüfung, DISABLE COMMIT IN PROCEDURE, Transaktions-ID) → ggf. `TransactionEndedOutside`.
17. LINQ-Write: `LinqView` → `LinqStatements.ToQuery` → `StatementRunner.WriteAsync` (der Weg davor ist `sql-run`).
18. Kopie in eine andere Verbindung, ein Schreibvorgang: `SubgraphCopyDialog` → `WorkspaceEditing.CopyAsync` → `WorkspaceManager.CopyAsync` → `CopyCoreAsync` (der Plan davor ist `copy-export-restore`).
19. DDL im selben Workspace: `SqlView`, Designer, Rollout → `StatementRunner.RunDdlAsync`/`DdlAsync`, davor `DiscardTransactionAsync` (hier nur: was mit der Transaktion und dem Ausstehenden geschieht).
20. Verlassen: Workspace/Verbindung/Fenster schließen, Trennen, Beenden, Tab-Leiste nach Fehler → `GuardAsync` → `LeaveAsync`/`ContinueLeaveAsync`; abgestürzte Seite: App `WebViewCrashGuard`, UI `NativeExit`/`ExitGuard`/`CrashedPages` → `CommitAllAsync`.
21. Tab schließen mit Ausstehendem: `CloseTab`, `CloseTabConfirmed`, `CloseTabs`, `KeptForWrite`; Tab ersetzen (Vorschau, `ShellState.CanReplace`), Tab in eigenes Fenster und zurück.
22. Sperren/Freischalten: `Lifecycle.LockAsync`/`UnlockAsync`, `AskUnlockAsync`/`LockAgainAsync` (Rollout) → `WorkspaceManager` → `WorkspaceSessions.LockAsync`.
23. Session weg: „Session trennen“ `ResetSessionAsync` → `SessionReset`; Verlust/Neuverbinden (`ConnectionHub`, `AutoReconnect`, `TableTab`-Neuaufbau); Strukturwechsel nach DDL (`TableTab.UseStructure`, `DropStaleStructure`, `TrackerFor`).

### Vollständig zu lesen (Zeilen)
Core: `Oracle/OracleDataEditor.cs` 624, `Oracle/IWriteSession.cs` 115, `Oracle/OracleSession.Transactions.cs` 459, `Oracle/OracleSession.PlSql.cs` 233, `Oracle/StatementGuard.cs` 108, `Oracle/OracleTypeMapper.cs` 274, `Oracle/OracleParameters.cs` 121, `Data/ChangeTracker.cs` 1148, `Data/ChangeTracker.Restore.cs` 206, `Data/RowIndex.cs` 159, `Data/EditHistory.cs` 118, `Data/WriteLog.cs` 96, `Data/WriteGate.cs` 28, `Data/WrittenKey.cs` 109, `Data/CellFill.cs` 42, `Data/ClipboardCell.cs` 66, `Data/DataEditing.cs` 298, `Data/SelfReferenceOrder.cs` 112, `Data/ExactNumber.cs` 104, `Query/DmlBuilder.cs` 187, `Query/KeyChanges.cs` 75, `Query/ValueInput.cs` 219, `Forms/RowForm.cs` 224, `Workspaces/WorkspaceSessions.cs` 275.
UI/State: `Workspaces/WorkspaceEditing.cs` 1030, `.Undo.cs` 228, `.Keys.cs` 202, `Workspaces/GridWriteHistory.cs` 128, `Workspaces/AppWork.cs` 154, `Workspaces/LostWork.cs` 95, `Workspaces/SessionLoss.cs` 44, `Workspaces/ChangeOverview.cs` 82, `Workspaces/WorkspaceLifecycle.cs` 979, `.Agent.cs` 405, `.PendingImport.cs` 108, `Grid/GridEditing.cs` 410, `Tabs/CloseTabQuestion.cs` 93, `Shell/NativeExit.cs` 72, `Shell/ExitGuard.cs` 122.
UI/Components: `Shell/ChangesPanel.razor` 326.
Summe rund 9.500.

### Nur die genannten Teile
- `Workspaces/StatementRunner.cs`: WriteAsync, PlSqlAsync, DdlAsync, Begin, DiscardTransactionAsync, FinishAsync, RunDdlAsync.
- `WorkspaceLifecycle.TimeTravel.cs` ab `RestoreAsync` (Z. 180); `.Windows.cs` 97–215; `.Connections.cs`: Trennen, Beenden, Neuverbinden, soweit Schreibarbeit verloren geht.
- `Core/Workspaces/WorkspaceManager.cs`: Unlock/Lock, GetEditor, Execute/Copy/PlSql/Ddl, ResetSession, ActionsOf/UndoneOf/TransactionOf.
- `Tabs/TableTab.cs`: Tracker, Struktur, RowsDeferred. `Shell/ShellState*.cs`: PrepareWrite, ReloadTableTabs, RequestTabCommand, CloseTab, CanReplace.
- `Components/Grid/FerretGrid.razor`: Tracker, Schreibbarkeit, alle JSInvokable, die ändern, Laden der Blöcke mit `Adopt`/`Store`. `wwwroot/js/grid.js`: Editoren, commitEdit, OnCellEdit, reload, setEditable, finishEdit.
- `Components/Grid/RowFormPanel.razor`, `FormFieldView.razor`: Übernahme und Prüfung getippter Werte. `Components/Shell/DialogHost.razor`: Dialoge zu Commit, Rollback, Problem, Schlüsselfrage, Redo, Verlassen.
- `Core/Relations/SubgraphCopy.cs`: `CopyWrite`, `CopyStep`. `FerretSharp.App/Services/WebViewCrashGuard.cs`.

### Nicht Teil (eigene Tiefen-Reviews im Dezember)
Statement-Text, Binds, ModelHost und Script Guard (`sql-run`), Planer der Kopie und Inhalt des Datenvergleichs (`copy-export-restore`), Werkzeuge und Prüfung der Agenten (`outside-input`), Öffnen und Halten der Sessions (`connection-sessions`), DDL selbst (`table-design`, `schema-compare-audit`).

