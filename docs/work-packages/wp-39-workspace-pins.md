# WP-39 Workspaces anheften und wechseln → noch nicht released

Branch `wp/39-workspace-pins` (von `main`), 2026-12-03. ADR 0056.

## Planung
Aus dem Backlog, in der Priorisierung vom 2026-10-14 ausgewählt; Entscheidungen des Nutzers am 2026-11-12, die Transaktion am Chip am 2026-11-19 (UX-Ideensammlung). Plan über `/ship-wp wp-39`, freigegeben mit „Ja, umsetzen“ (2026-12-03). Bis dahin in `docs/roadmap.md`, mit dem Paket hierher verschoben.
- **Entschieden (Nutzer, 2026-11-12):**
  - Anheften mit **a) festem Platz vorn** und **b) Rückfrage beim Schließen**, keine Sperre. **c) „beim Verbinden mit öffnen“** nur, wenn offene Workspaces beim Verbinden nicht ohnehin wiederkommen – sie kommen wieder (`docs/architecture.md` 1.2, „Beim Verbinden: offene Workspaces laden“), c entfällt. **d) über Verbindungen hinweg** bleibt im Backlog.
  - **Ctrl+1 … 9 als Ausnahme** von „neue Aktionen bekommen keine Standardtaste“, änderbar; eine Taste, die der Nutzer schon einer anderen Aktion gegeben hat, behält er (ADR 0056).
  - **`Workspace.Notes`** als Feld in der Workspace-Übersicht.
  - Standardname „Workspace N“ mit der kleinsten freien Nummer bleibt.
- **Dazu (Nutzer, 2026-11-19):** Transaktion am Workspace-Chip – Punkt mit Alter („● 12 min“) an jedem Chip und im Verbindungs-Umschalter je offener Verbindung. Die Übersicht öffnet im Dock (WP-92).
- **Mit dem Plan:** Ctrl+N geht zum N-ten offenen Workspace in der Reihenfolge der Leiste, angeheftete zuerst; die Übersicht als neues Dock-Panel (Tabs, Transaktion, zuletzt benutzt, Notizen; wechseln, wieder öffnen, anheften, schließen, löschen).
- **Vorschläge (nicht bestätigt):** Notizen höchstens 2000 Zeichen; die Übersicht zeigt nur die angezeigte Verbindung; keine eigene Rückfrage beim Löschen eines geschlossenen angehefteten Workspaces (die Lösch-Rückfrage gilt für alle); Warnfarbe der Transaktion ab 10 min wie in der Statusleiste.

## Gebaut
- **Core** (`0c2e0b34`):
  - `Workspace.IsPinned`, `Workspace.MaxNotesLength` (2000) und `FitNotes` (schneidet nie in einem Surrogatpaar; `Normalized` wendet es beim Laden an).
  - `WorkspaceManager.OpenOrdered` stellt angeheftete vor die übrigen; `SetPinned` setzt einen neu angehefteten ans Ende der angehefteten, einen gelösten an den Anfang der übrigen (über `Order`); `SetNotes` speichert gesammelt nach 1 s und nur bei einer Änderung.
  - `ShortcutAction.ToggleWorkspaces` (ohne Taste) und `SwitchWorkspace1` … `SwitchWorkspace9` mit Ctrl+1 … 9 als **nachgebende** Vorgabe (`ShortcutDefinition.Yields`, `ShortcutMap.HasYielded`, ADR 0056); `ShortcutMap.SwitchWorkspace`/`WorkspacePosition`.
- **UI** (`04e74ba6`):
  - `WorkspaceBar`: angeheftete Chips zuerst mit Pin-Symbol, Taste im Tooltip, „Workspace anheften/lösen“ und „Workspace-Übersicht“ im Menü „⋯“; ✕ und Mittelklick gehen über `WorkspaceLifecycle.RequestCloseWorkspaceAsync` – ein angehefteter fragt (`ConfirmClosePinned`, Dialog im `DialogHost`). Punkt bei nicht committeter Arbeit (ausstehend bzw. geschrieben) mit dem Alter der Schreibtransaktion, Tooltip mit den Zahlen; neu gezeichnet alle 30 s. `Lifecycle` ist jetzt Parameter statt kaskadiert (rendert mit der Shell neu, wie `StatusBar`).
  - `ConnectionSwitcher`: je offener Verbindung die älteste Schreibtransaktion ihrer Workspaces („● 12 min“, Warnfarbe ab 10 min).
  - `TransactionAge` (State): Alter nur einer Schreibtransaktion (die Lese-Momentaufnahme eines gesperrten Workspaces hält keine Sperren), Text, Grenze und die Zeile der Zahlen – Statusleiste und Änderungs-Panel nutzen es jetzt auch (vorher je eine Kopie).
  - `WorkspaceOverview` (Dock-Panel `DockPanel.Workspaces`, Icon Lucide `layout-list`): je offenem Workspace Platz und Taste, Pin, Name (wechselt), Schließen, aktiv/Tabs/zuletzt benutzt, Transaktion, Tabs (ein Klick wählt den Tab in seinem Workspace, `ShellState.SelectInWorkspace`, und wechselt), Notizen; darunter die geschlossenen mit Öffnen und Löschen.
  - Shell: Ctrl+1 … 9 über `ShellActions` (ohne Verbindung oder ohne Workspace an der Stelle tut die Taste nichts, wie jede globale Taste ohne Ziel; den Grund nennt nur die Befehlspalette, in der die neun nicht stehen), zeigen den Explorer auch von einer Seite aus; nicht in der Befehlspalette.
- **Tests:** Core – Reihenfolge beim Anheften/Lösen, Notizen (Grenze, Speichern nach der Verzögerung nur bei Änderung, Surrogatpaar), Round-Trip mit `IsPinned`, nachgebende Tasten (andere Aktion, Verbindung, eigene Abweichung). UI – `WorkspaceLifecycleTests` (angeheftet fragt, gelöst schließt sofort), `ShellActionsTests` (Taste braucht einen Workspace an der Stelle), `TransactionAgeTests`; bUnit `WorkspaceBarTests` (Reihenfolge, Pin, Taste, ✕ fragt, Mittelklick schließt, Punkt) und `WorkspaceOverviewTests` (Tab eines anderen Workspaces, Notizen und Pin, geschlossener Workspace).
- **Gegenproben:** ✕ direkt schließen statt fragen (`WorkspaceBar.CloseAsync`), Punkt entfernt, `SelectInWorkspace` entfernt – jeweils scheitert der passende Test.
- **Doku:** ADR 0056; `docs/architecture.md` 1.2 (Modell, Anheften, Übersicht, Transaktion am Chip) und 3 (Ausnahme, zwei Zeilen); `.claude/rules/ui.md` (Ausnahme); `docs/features.md`, README (Stichwort, Tastenzeile); Glossar in `docs/localization.md`; Roadmap-Abschnitt und Backlog-Zeile „Transaktion am Workspace-Chip“ entfernt.

## E2E (2026-12-03)
Testinstanz mit eigener Test-DB (`ferret-wp39`), Mausaktionen mit echter Windows-Eingabe, Tasten per CDP.
- **Gefunden und behoben:** Nach einem `UPDATE` aus dem SQL-Editor sagte der Tooltip am Chip „Tx seit < 1 min · 0 ausstehend · 0 geschrieben“ – als gäbe es nichts zu committen; die Statusleiste nannte die Aktion getrennt. Chip und Übersicht zeigen jetzt dieselbe Zeile mit „· 1 Aktion nicht committet“ (`TransactionAge.Line`).
- **Nachgeben im Update-Fall:** `settings.json` mit Ctrl+2 für „Workspace-Übersicht“ vor dem Start – Ctrl+2 öffnet die Übersicht, „Zu Workspace 2 wechseln“ steht als „nicht belegt“ ohne „geändert“, der zweite Chip hat keine Taste.
- Angeheftet, Reihenfolge und Notizen (mit Umbruch und Umlauten) überstehen den Neustart; der Zeilenumbruch kam nur mit echter Enter-Taste an (CDP-`rawKeyDown` ohne `text` fügt keinen ein – kein Fehler der App).

## Nachtrag: Code-Review (2026-12-03)
Unabhängiger Reviewer über den Branch, zweiter Durchgang über die Fixes: alle Befunde abgedeckt, zwei neue Kleinigkeiten (Test, Protokoll) gleich mit behoben. Entscheidung des Nutzers: „Alle :)“ – Nr. 3 still (Vorschlag), dazu der fest kodierte Minuten-Text.
1. M – Eine später an eine Aktion oder Verbindung vergebene Ctrl+N speicherte für den Wechsel „keine Taste“; er bekam sie nie zurück: **behoben** (`a1c37d37`), `ShortcutMap.With` speichert für eine nachgebende Vorgabe ohne eigenen Eintrag nichts, `Losing` für Verbindungstasten. Gegenprobe: ohne die Bedingung scheitert `A_workspace_key_given_away_later_comes_back_when_it_is_free_again`.
2. M – Jedes Zeichen in den Notizen löste `WorkspaceManager.Changed` aus (Shell, alle Tabs, Grids, SQL-Tabs rendern neu): **behoben** (`7e94ec49`), `SetNotes` ohne Ereignis; Test zählt `Changed`.
3. K – „An Stelle N …“ erschien nie, das Protokoll behauptete eine Meldung: **Protokoll korrigiert**, die Taste bleibt still wie jede globale Taste ohne Ziel.
4. K – Tooltip „Anheften“ nannte Ctrl+1 … 9 als festen Text: **behoben** (`2cf52e8b`).
5. K – Ungültige Verbindungseinträge (keine GUID) ließen einen Wechsel nachgeben: **behoben** (`a1c37d37`).
6. K – Lösch-Rückfrage in Leiste und Übersicht doppelt: **behoben** (`abc567ff`), `WorkspaceLifecycle.RequestDeleteWorkspace` und Dialog im `DialogHost`.
7. K – Punkt im Verbindungs-Umschalter immer „ausstehend“: **behoben** (`2cf52e8b`), Farbe wie am Chip.
8. K – `HasYielded` ohne Verwender in der Oberfläche, ADR klang anders: **ADR angepasst**.
9. K – „colour“, konstanter Assert in einer Theory: **behoben** (Assert jetzt im Palettentest).
- Vorher schon da, mit behoben: „< 1 min“/„N min“ fest im Code statt aus resx (`2cf52e8b`).
- Zweiter Durchgang: ein Testeintrag (abgelehnte Verbindungstaste), der nicht scheitern konnte, entfernt; Protokoll-Nachtrag ergänzt.
- Beim vollen Testlauf scheiterten einmal zwei Fälle von `SqlConditionTests` (Integration) nach 2 ms; allein und im zweiten vollen Lauf grün – Flackern, nicht aus diesem Paket.
