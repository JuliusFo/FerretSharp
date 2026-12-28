---
paths:
  - "src/FerretSharp.UI/State/Workspaces/**"
  - "src/FerretSharp.UI/State/Tabs/**"
  - "src/FerretSharp.UI/State/Grid/**"
  - "src/FerretSharp.UI/State/Copy/**"
  - "src/FerretSharp.UI/State/Export/**"
  - "src/FerretSharp.UI/State/Schema/Rollout*"
  - "src/FerretSharp.UI/State/Shell/ShellState*"
  - "src/FerretSharp.UI/Components/Sql/**"
  - "src/FerretSharp.UI/Components/Ddl/**"
  - "src/FerretSharp.UI/Components/Grid/**"
  - "src/FerretSharp.UI/Components/Schema/QueryDesignPanel*"
  - "src/FerretSharp.UI/Components/Schema/RecordDiagramView*"
  - "src/FerretSharp.UI/Components/Shell/ChangesPanel*"
  - "src/FerretSharp.UI/Components/Shell/ExportStatus*"
  - "tests/FerretSharp.UI.Tests/State/Workspaces/**"
---

# Schreiben, Statements und Lesen auf Sessions

## Ausstehende Änderungen
- Einen Tracker legt nur `TableTab.TrackerFor(details, Editing.GateOf(workspaceId))` an: Er lehnt jede Bearbeitung ab, solange sein Workspace schreibt (`WriteGate`). Eine Prüfung vorher dient nur der Anzeige.
- Wer Ausstehendes ohne den Tracker verwirft (Tab schließen, Neuverbinden), prüft `GateOf(id).IsHeld` **vor und nach** der Rückfrage – ein laufender Flush schreibt es gerade.
- Was über ein `await` hinweg schreibt, holt den Editor nur über `WorkspaceEditing.EditorAsync(run)` und fragt nach jedem Warten `run.Stale`: Auch das Öffnen der Session ist ein Warten, und ein aufgegebener Lauf schrieb sonst in der nächsten (Review 3.84.0 Schreibweg, A9, A22).
- Was der Nutzer für einen Schreibversuch entscheidet („Überschreiben“, Schlüssel), gilt nur für ihn: Ein neuer Ausgang, an dem ein Versuch endet, geht durch `ContinueAsync`, das danach aufräumt (A10).
- Endet die Transaktion ohne Commit, geht jeder Weg durch `EndedWithoutCommit` (ausstehend machen, vergessen, **alle** Tabellen-Tabs neu lesen).
- `OpenTableIn` übergeht Tabs, die nur lesen (Zeitreise, beobachtet), weil das Geöffnete ausstehende Änderungen bekommt. Ein neuer nur lesender Tab-Zustand gehört in diese Bedingung.

## Statements
- Was auf der Session eines Workspaces läuft, beginnt über `WorkspaceEditing.TryBegin` (Matrix Schreiben/Statement/DDL/Export an einer Stelle). Was darin absichtlich länger läuft, nimmt `WriteRun.Budget`; jeder Aufruf darin, auch das Laden einer Tabellenstruktur, läuft im Zeitlimit. Der Timer der Statusleiste stellt sich neu, wenn er zu früh feuert.
- SQL-Editor, Designer und LINQ-Konsole laufen über **einen** Weg, den `StatementRunner` (`Lifecycle.Statements`), nie über ein eigenes `RunDbAsync`: `ReadAsync` (erste Seite), `WriteAsync` (Transaktion des Workspaces), `PlSqlAsync` (Block oder `CALL`, ADR 0053), `DdlAsync` (Schemaweg), `DiscardTransactionAsync` vor DDL nach der Bestätigung, `FinishAsync` danach, `RunDdlAsync` für mehrere DDL-Statements. Fehler stehen im `StatementOutcome` (Sperrhalter in `Lock`), nie als Ausnahme; in den Verlauf nur mit `StatementLog` (Bind-Werte nie auf Prod, Passwörter überall geschwärzt: `SqlRedaction`).
- **Ein Lauf gehört dem Tab (ADR 0075):** Wer in einem SQL- oder LINQ-Tab etwas startet, nimmt **vor dem ersten `await`** `Tab.Runs.TryStart()` und reicht dessen Token durch jeden Schritt (Typen lesen, Frage, Rollback vor DDL, Statements); kein eigenes Token, kein Feld „läuft“ in der Ansicht. Frei wird der Tab nach dem letzten Statement, nicht erst nach `FinishAsync`. Was ein Schritt braucht, steht in `SqlStart` (Text und Variablen des Starts), nie noch einmal aus dem Tab lesen – der Nutzer tippt weiter.
- Was über Geschriebenes gesagt wird („bleibt in der Transaktion“), entsteht beim Rendern aus `FateOf`, nie als fester Text am Ende des Laufs. Was in der LINQ-Konsole geschrieben wurde, steht je Kommando in `LinqTab.Written`.
- Laufende Statements zeigt `RunProgress` dort, wo das Ergebnis erscheint (Abbrechen, nach 5 s ohne Reaktion „Session trennen“ über `WorkspaceLifecycle.ResetSessionAsync`). Die LINQ-Konsole liest die erste Seite selbst und gibt sie dem Grid, damit Abbrechen greift. In einem Dialog außerhalb des `ConnectionScopeView` bekommt er `Workspaces` und `Active` der Zielverbindung als `CascadingValue` (`SubgraphCopyDialog`, `RolloutDialog`).
- **Eine Bestätigung vor DDL hält alles fest, was sie zeigt** – Schritte, Workspace, zurückzurollende Transaktion (`DdlDraftPanel.Confirmation`, `Question` im SQL-Editor, `RolloutRun`; `StatementRunner.WrittenSince` vergleicht mit dem Gezeigten, nie mit dem Stand beim Klick) –, und der Lauf nimmt genau das oder läuft nicht und sagt warum (`RolloutService.WhyNot`). Nie beim Klick neu aus Parametern oder über den aktiven Workspace holen: Eine Zählung oder ein zweites Fenster ändert beides, während der Nutzer liest (R18, A2/A4). Solange sie offen ist, wird nichts automatisch geprüft.
- Schritte aus Zahlen, die altern (Startwert einer Sequenz), prüft der Aufrufer über `DdlDraftPanel.BeforeRun` nach der Bestätigung noch einmal; passt es nicht mehr, zeigt er den neuen Stand, statt ihn still zu nehmen (Review WP-43).
- Der Plan eines Rollout-Ziels ist mit dem Lauf verbraucht (`Check = null`); neu geprüft wird erst nach dem ganzen Lauf, sonst hängt er an einer stillen Strecke ohne Ausweg.
- Solange DDL eines Panels läuft (`AppWork.DdlIn`, bis `Ended`), baut `RebuildChangedTabsAsync` keinen Tab dieses Workspaces neu auf und holt es danach nach: Der Neuaufbau bräche den Lauf ab und legte den Entwurf ohne Fortschritt um (Code-Review R18). Was den Entwurf von außen ändert, wartet ebenso (`ColumnsView`).
- `DdlRunResult.Uncertain`: Abgebrochen oder verloren heißt bei DDL nicht „lief nicht“. Danach immer das Schema lesen, `ProgressOf` fragt das Dictionary.

## Nachlesen für einen Tab
- Was Zeilen einer Markierung nachliest (Füllen, Kopieren, `CellCopies.RowsAsync`), prüft das Gelesene an einer geladenen Zeile im oder neben dem Bereich (Anker): Commits anderer Sessions verschieben die Positionen. Ohne Anker ablehnen, nicht blind lesen.
- Ein Lesen im Hintergrund nimmt mit der Session aus `TabData` auch deren Ausweg aus `TabData.ResetOf` (`BackgroundRead.ResetSession`): Zeitreise und beobachtete Tabs lesen nicht auf der Session ihres Workspaces, „Session trennen“ über die `WorkspaceId` kostete dort die Transaktion.
