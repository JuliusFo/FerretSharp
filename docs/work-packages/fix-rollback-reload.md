# Fix: Rollback lädt jeden Tabellen-Tab des Workspaces neu → Release 3.77.0

Gefunden im E2E zu WP-114 (2026-12-09), älter als das Paket und auch in normalen Tabellen-Tabs: `UPDATE AUFTRAG SET STATUS = 'X' WHERE AUFTRAG_ID = 2` im SQL-Editor, dann „Rollback“ in der Statusleiste – der offene Tab AUFTRAG zeigte weiter 'X', kein Grid rief `refreshInfiniteCache`. Undo (↶) desselben Statements lud richtig neu. Branch `fix/rollback-reload` von `main`.

## Ursache
- `WorkspaceEditing.RollbackAsync` → `Finish` lud nur Tabs mit Tracker (`Changes is not null`) neu.
- Während der Rollback läuft, sieht `FerretGrid.OnWorkspacesChanged` `CanEdit` falsch (`WriteRunning`) und wirft einen leeren Tracker weg (`TableTab.DropEmptyTracker`). Ein Tab ohne Grid-Änderungen hat beim `Finish` also keinen Tracker – und ein Statement kann Zeilen jedes Tabs geändert haben.
- Undo eines Statements nimmt dagegen `ShellState.ReloadTableTabs` („any table tab may show rows a statement had changed“).

## Gebaut
- `RollbackAsync` merkt sich, ob in der Datenbank zurückgerollt wurde (Transaktion `ReadWrite`), und gibt das an `Finish(workspace, reloadAll)`: Dann lädt jeder Tabellen-Tab des Workspaces neu, ein Zeitreise-Tab nicht (wie `ReloadTableTabs`), und jeder nur einmal – die Tabs mit Tracker, die `Finish` schon neu lädt (oder nach DDL neu aufbaut), nimmt `ReloadTableTabs(workspaceId, except)` aus.
- Ohne Transaktion (nur ausstehende Änderungen verworfen) bleibt es bei den Tabs mit Änderungen: In der Datenbank hat sich nichts geändert, ein Neuladen wäre eine unnötige Runde über das VPN.
- Commit bleibt, wie er ist: Was committet wird, zeigen die Tabs schon.
- Ein Detailbereich (WP-114, `DetailPane.ReloadsOn`) folgt dem Neuladen seines Tabs und ist damit abgedeckt, sobald der Tab neu lädt.

## Tests
- `WorkspaceEditingTests.A_rollback_of_a_statement_reloads_every_table_tab_once`: ein Tab mit geschriebener Grid-Änderung, einer ohne Tracker, ein Zeitreise-Tab, dazu ein Statement (`TestApp.WriteAsync`); nach dem Rollback je einmal `TabCommand.Reload` für die beiden ersten, keins für den Zeitreise-Tab. Ohne Fix scheitert er am Tab ohne Tracker (0 statt 1).
- `A_rollback_without_a_transaction_reloads_only_the_tabs_with_edits`: hält fest, dass ohne Transaktion nur der Tab mit Änderungen neu lädt.

## E2E (2026-12-09)
- Eigene Testinstanz und eigener Container mit dem Beispielschema: Tab AUFTRAG offen, im SQL-Editor `UPDATE AUFTRAG SET STATUS = 'X' WHERE AUFTRAG_ID = 2` (der Tab zeigt danach 'X'), dann „Rollback“ in der Statusleiste und „Alles verwerfen“. Der Tab zeigt wieder den alten Status, im Log genau eine Abfrage `Rows 0+ of FERRET.AUFTRAG` mehr; kein `[ERR]`/`[WRN]`.

## Nicht geprüft
- Klicks per DOM-Event bzw. CDP-Eingabe (Stufe 1/2): Der Fehler lag im Zustand nach dem Rollback, nicht in der Eingabe.
- Rollback mit Grid-Änderung und Statement zugleich und mit Zeitreise-Tab nur im Unit-Test, nicht im E2E.
