---
paths:
  - "src/FerretSharp.UI/State/Shell/**"
  - "src/FerretSharp.UI/State/Tabs/**"
  - "src/FerretSharp.UI/State/Workspaces/**"
  - "src/FerretSharp.UI/State/Links/**"
  - "src/FerretSharp.UI/State/Connections/ConnectionHub*"
  - "src/FerretSharp.UI/State/Connections/ShellWindow*"
  - "src/FerretSharp.UI/Components/Shell/**"
  - "src/FerretSharp.UI/Components/Grid/TabView*"
  - "src/FerretSharp.UI/Components/Grid/DetailPaneView*"
  - "src/FerretSharp.UI/Components/Grid/ColumnInspector*"
  - "src/FerretSharp.UI/Components/Ddl/RolloutDialog*"
  - "src/FerretSharp.UI/Components/Ddl/TableDesigner*"
  - "src/FerretSharp.UI/State/Schema/Rollout*"
  - "src/FerretSharp.UI/*.razor*"
  - "tests/FerretSharp.UI.Tests/State/Shell/**"
  - "tests/FerretSharp.UI.Tests/State/Tabs/**"
  - "tests/FerretSharp.UI.Tests/State/Workspaces/**"
---

# Fenster, Satelliten und Tabs

## Mehrere Fenster (WP-112, ADR 0065)
- Ein modaler Dialog sperrt nur sein Fenster. Was ein Singleton während eines Laufs nicht ändern darf (Seiten des Vergleichs bei laufendem DDL), lehnt der Dienst selbst ab, und die Seite zeigt es in jedem Fenster (Code-Review R19).
- Was für die ganze App gilt (Workspaces, Tabs, Schreibvorgänge, Gates, Halte), liegt in `AppWork`; was einem Fenster gehört (Seite, angezeigte Verbindung, Dock, Dialoge), in dessen `ShellState`. Jede offene Verbindung gehört genau einem Fenster (`Hub.WindowOf`).
- Eine Aktion für eine Verbindung eines anderen Fensters geht an dessen Shell (`ShellState.OtherWindowOf`, `ShellController.HandleAgentRequest`), nie in die eigene. Vorschlag (nicht bestätigt): neue Wege, die eine Verbindung von außen öffnen (Links, Agenten), ebenso weiterleiten.
- Was über ein `await` hinweg läuft, fragt danach neu, in welchem Fenster die Verbindung jetzt ist (`WorkspaceLifecycle.ShellOf(scope)`), und rendert und meldet dort.
- Was die Ansichten einer Verbindung betrifft (getippte Werte, Neuladen eines Tabs), leitet `ShellState` selbst an deren Fenster (`StateOf`: `PrepareWrite`, `HasTypedValues`, `RequestTabCommand`): Beenden und Trennen laufen im fragenden Fenster, nicht in dem der Verbindung (Review 3.83.0 windows, A8). Eine neue Frage oder ein neues Kommando an Ansichten ebenso.
- Was eine Verbindung in ein anderes Fenster bringt (Verschieben, Schließen eines Nebenfensters), geht durch `WorkspaceLifecycle.Refusal`. Eine neue Rückfrage zu einem Workspace gehört in `AsksAbout`, sonst zieht die Verbindung unter ihr weg.
- Was in einer Ansicht länger läuft als ein Klick (SQL-Lauf, LINQ), meldet sich mit `AppWork.BeginRun` an: Verschieben und Abkoppeln bauen die Ansicht neu und brächen es ab. `TryBegin` reicht nicht, es kennt kein SELECT (Review 3.83.0, A7).
- **Verlassen nur über `WorkspaceLifecycle.GuardAsync` (ADR 0073):** Eine Rückfrage sperrt nur ihr Fenster. Wer nach der Antwort etwas verwirft oder committet, prüft den Stand neu – jeden Workspace gegen das, was der Dialog zeigte (`EditSummary.IsCoveredBy`), und alles andere, was vor der Frage geprüft wurde (Exporte, Rollout, offene Zelle; Code-Review R14). Ein Knopf, der nichts entscheidet („Weiter“), geht nie den Weg eines anderen. Was verloren ginge, sagt nur `LostWork`; dazu kommen Workspaces, die sich nicht speichern ließen (`Leaving.Closing`, `WorkspaceManager.Unsaved`): Wer eine Verbindung endgültig schließt, speichert zuerst (`SaveBeforeClosingAsync`), fragt **danach**, ob etwas getippt wird – sonst fällt weg, was in der Wartezeit getippt wurde –, und setzt `Closing` (R28). Nach einer beantworteten Frage fragt `GuardAsync` die Seiten erneut, ob etwas getippt wird (`Leaving.RefusedByTyping`; aus R26, 5). Dasselbe gilt für die Bestätigung eines Rollbacks (`RollbackShown`) und eines Commits auf Prod, auch wenn er an einem Schreibproblem anhielt (`WriteAttempt.ShownRows`): Was der Dialog zeigte, wird **beim Fragen** festgehalten (`CommitShown`, `LeaveRequest.Shown`), nicht beim Rendern: Jede Änderung in einem anderen Fenster zeichnet ihn neu, und verglichen mit dem letzten Rendern ist nie etwas neu (Review `fix-backlog-ui.md`). Ausnahme beim Verlassen: Geschriebenes zählt so, wie die Liste es jetzt zeigt, weil das Statement dazukommt, auf das der Dialog wartete (R14, 5). Nur mit `SnapshotOf`, nie `SummaryOf` (ohne die Zeilen zählt Ausstehendes immer als neu). Eine erneut gestellte Frage bekommt einen eigenen `@key`, sonst beantwortet sie der zweite Klick eines Doppelklicks; ein Dialog, an dessen Stelle nach der Antwort gleich der nächste stehen kann (Schreibproblem, Schlüsselfrage), nimmt keinen Klick mit `Detail > 1`.
- Eine Verbindung öffnet nie in einem geschlossenen Fenster (`Hub.OpenIn`), und wer sie neu verbindet, tut es in ihrem Fenster. `Hub.OpenWindow` kann ein Fenster liefern, das schon wieder zu ist (natives Fenster gescheitert): danach `IsOpen` fragen.
- Fragt das Hauptfenster etwas, das woanders ausgelöst wurde (Beenden, Update, Link), holt es sich nach vorn (`RequestFocus`).
- App-weite Dateien (Verbindungen, Recent, Gruppen …) liest nur die Shell des Hauptfensters – sonst ersetzt jedes neue Fenster, was nur im Speicher steht.

## Tab in eigenem Fenster (WP-115, ADR 0066)
- Ein Tab mit `Satellite` steht nicht in der Leiste (`InBar` false) und ist nie `ActiveTab`. Was über die Leiste läuft („Andere schließen“, Wechseln, Rückfall nach dem Schließen), nimmt `BarTabs`/`Workspace.Bar`, nicht `Tabs`.
- Was den Tab zeigen soll, geht über `ActivateTab`, `ShowTab` bzw. `ShowOpen` (holt das Fenster des Satelliten nach vorn), nie über `workspace.Activate`.
- Ein `Open*`-Weg ohne Workspace-Angabe nimmt `OpeningWorkspace`/`OpeningSource`, nie `ActiveWorkspace`/`ActiveTab` – sonst landet ein Sprung aus dem Satelliten im Workspace, den das Fenster gerade zeigt. Das gilt nur für den Klick selbst: Was nach einem Warten öffnet, merkt sich beim Klick, ob ein Satellit fokussiert war, und nennt seinen Workspace (`OpenPendingSql`).
- Eine Komponente, die mit den Workspaces ihrer Verbindung öffnet, nimmt `Shell.WorkspaceFor(Workspaces)`, nie `Workspaces.Active` (Review 3.83.0, A12). Was ins Dock gehört (Formular), bietet ein Tab ohne `InBar` nicht an; die Hilfe holt das Fenster der Verbindung nach vorn (A11).
- Getrennt oder verloren wartet der Satellit (`IsWaiting`): Wer Workspaces einer Verbindung leert, geht über `ClearWorkspaces` – beim Trennen direkt nach `SaveTabs`, ohne `await` dazwischen (die Fenster warten über den Index der gespeicherten Liste). Es beendet auch die Arbeit der Tabs (`StopWork`, nicht `Leave` – das schlösse die wartenden Fenster).
- Ein Dialog über den `ShellState` erscheint im Fenster der Verbindung; einer, der beim Tab bleiben soll, gehört in die Komponente. Ein Hinweis (`Notify`) erscheint in beiden.
- **Was die Grids eines Workspace neu liest, wirft einen offenen Zelleditor in einem anderen Fenster weg:** Schreiben, Commit, Rollback, Sperren, der Verlassen-Dialog, ↶ und ↷, Statements aus SQL-Editor und LINQ-Konsole, DDL (`RunDdlAsync`), Kopieren mit abhängigen Zeilen und die Antworten auf ein Schreibproblem fragen deshalb vorher `WorkspaceLifecycle.TypedElsewhereAsync` (lehnt mit Hinweis ab; von einem Satelliten aus mit `from`); ein neuer Weg ebenso. Ein Schreibproblem, eine Schlüsselfrage, die Frage nach der Zeilenzahl eines Redo und ein Agentenvorschlag bleiben offen, wenn ihre Antwort so abgelehnt wird; Commit, Rollback, Redo und Verlassen schließen ihre Frage. Nach dem Warten gilt die Antwort nur noch für dieselbe Frage. Wer nur einen Tab neu liest, fragt nur dessen Fenster (`TypedInOwnWindowAsync`). Was von selbst neu aufbaut (neue Tabellenstruktur, `RebuildChangedTabsAsync`), lehnt nicht ab, sondern wartet je Tab, bis nichts mehr getippt wird (`TableTab.StructureHeld`); was die Spalten eines Grids neu beschriftet, wartet auf jede offene Zelle, ebenso das Neulesen nach einem Statement (`TabCommand.ReloadAfterTyping`: Gefragt wurde vor dem Start, getippt wird währenddessen; R26); `updateColumns` beendet die Eingabe sonst doch (`UpdateColumnsAsync`, Review fix-write-path-leftovers). Ausnahme: „Session trennen“. Den Editor über das Neulesen offen zu halten, ist verworfen: Der Wert liegt dann auf einer Zeile, die niemand gesehen hat, und überschreibt ohne Konflikt, was ein Kollege dort inzwischen committet hat (fünf Durchgänge, `fix-night-review-followup.md`).
- Ein modaler Dialog der Shell sperrt den Satelliten nicht: Was der Dialog von einer Komponente übernimmt (Plan, Rückmeldungen), prüft beim Lauf, ob sie noch da ist und dasselbe zeigt (`RolloutSource.Valid`).

## Vorschau-Tab, Detailbereich und Tab-Zustand
- Einen Vorschau-Tab (WP-90) ersetzt nur, wer `ShellState.CanReplace` fragt – das Ersetzen baut die Ansicht ab wie das Schließen. Wege, die Tabs ohne Zutun des Nutzers schließen, rufen `CloseTab(…, remember: false)`, sonst kommen sie mit „Wieder öffnen“ zurück.
- `TableTab.KeepOpen()` meldet nichts, auch ein `MarkDirty` danach nicht: danach `NotifyChanged` rufen, sonst bleibt der Titel kursiv.
- Der Tab eines Detailbereichs (`TableTab.Detail.Tab`, WP-114) steht nicht in `WorkspaceTabs.TableTabs`: Was über alle Tabellen-Tabs läuft (neu laden nach Schreiben/Commit/Rollback, neue Struktur nach DDL, `ConfirmLinks`), nimmt ihn ausdrücklich mit oder erreicht ihn über den Host (`DetailPane.ReloadsOn`).
- Wer über `DetailPane.Open`/`Tab` entscheidet, hört auf `DetailPane.Changed` – `DetailPaneView` ändert den Zustand von innen und rendert nur sich selbst.
- Was ein Tab aus seiner Struktur liest und hält (`TableTab.Inspection`), verwirft `TableTab.UseStructure`: DDL lädt die Struktur neu, der Tab bleibt.
