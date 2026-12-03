# WP-90 Vorschau-Tabs bei FK-Sprüngen, Tabs wieder öffnen

Branch `wp/90-preview-tabs` (von `main`), 2026-12-03. ADR 0057.

## Planung
Aus der UX-Ideensammlung (2026-11-19); Backlog „Grid, Filter, Formular, Editieren“ (Vorschau-Tabs) und „Verbindungen, Sessions, Workspaces“ (Tabs wieder öffnen). Beide betreffen, wie Tabs entstehen und verschwinden (`ShellState.Tabs`, `TabState`).
- Entschieden (Nutzer, 2026-11-19): Vorschau-Tabs **mit Einstellung zum Ein- und Ausschalten**; Geschlossene Tabs wieder öffnen.
- Entschieden (Nutzer, 2026-12-03, Plan „Ja, so bauen“):
  1. Ein Sprung öffnet eine Vorschau; ein Sprung **aus** einer unberührten Vorschau nimmt deren Platz ein. „Zurück“ holt den ersetzten Tab mit seinem Zustand auf denselben Platz zurück, „Vor“ tauscht wieder hin. Ctrl+Klick öffnet immer einen festen Tab.
  2. **„Angefasst“** = Filter angewendet, Sortierung geändert, Ansicht gewechselt, Zelle bearbeitet, angeheftet, Doppelklick auf den Titel; ein Tab mit ausstehenden Änderungen oder offenem Designer wird nie ersetzt. Scrollen und Markieren zählen nicht.
  3. Titel kursiv mit Tooltip; Doppelklick auf den Titel eines Tabellen-Tabs behält ihn (bei SQL/LINQ bleibt er „Umbenennen“).
  4. **Spur** über dem Grid ersetzt die Knöpfe ← →; Glieder klickbar; auch bei ausgeschalteten Vorschau-Tabs.
  5. Geschlossene Tabs: je Workspace bis zu 20 als `TabState`, nur zur Laufzeit, über den Weg des Starts hergestellt, möglichst an der alten Stelle; Aktion `ReopenClosedTab` ohne Standardtaste, Eintrag im Tab-Kontextmenü, Befehlspalette. Nicht für verschwundene Objekte und durch Vorschau ersetzte Tabs.
  6. Einstellung „Vorschau-Tabs bei FK-Sprüngen“ unter „Datenansicht“, Standard an.
  7. Die Rückfrage beim Schließen eines SQL-/LINQ-Tabs nur wegen Text entfällt; bei ausstehenden Änderungen, Designer-Entwurf und eingegebenen Werten bleibt sie.
  8. Sprünge aus Formular, SQL-Ergebnis, LINQ-Konsole und Datensatz-Diagramm verhalten sich gleich; aus SQL/LINQ wie bisher ohne Rückweg in den SQL-Tab.
  - Bewusst einfach: `IsPreview` nicht gespeichert; A → P, zurück, A → Q lässt P offen; ein Klick auf ein Glied weiter hinten setzt den Weg vorwärts.

## Gebaut
- **Core:** `AppSettings.PreviewTabs` (Standard an); `ShortcutAction.ReopenClosedTab` mit `SettingsText.ActionReopenClosedTab`/`HintReopenClosedTab`, ohne Standardtaste.
- **UI, State:**
  - `ShellState.Jump(table, filters, keepOpen)` für FK-Sprünge (ersetzt `OpenFiltered` dort; `OpenFiltered` bleibt für „Jetzt öffnen“ der Zeitreise, gemeinsamer Teil `FilteredTab`). Ersetzen an derselben Stelle der Leiste, `TableTab.ReplacedOrigin`.
  - `TableTab.IsPreview`, `StartPreview`, `KeepOpen`, `LeavePreviewIfTouched` (Vergleich mit dem Stand beim Sprung: Filter-Referenz, Sortierung, Ansicht, angewendete SQL-Bedingung, Änderungen, Designer, angeheftet); `ShellState.NotifyChanged` und `MarkDirty` prüfen und halten fest (`MarkDirty` rendert dann neu, damit die Kursive verschwindet); `ShellState.KeepTab` (Doppelklick).
  - „Zurück“/„Vor“ über `Bring`: ein ersetzter Tab kommt auf den Platz einer Vorschau zurück, neben einen angefassten Tab sonst. `TableTab.BackTarget`/`ForwardTarget` kennen ersetzte Tabs (`Restorable`, `InLineage`); `ToState` speichert weiter den nächsten **offenen** Ursprung (`OpenOrigin`).
  - Spur: `TableTab.Trail()` (Ursprünge, der Tab, Weg vorwärts), `IsReachable`, `ShellState.GoToTrailLink` (setzt „Vor“ entlang der Kette).
  - Geschlossene Tabs: `WorkspaceTabs.Closed`/`RememberClosed`/`TakeClosed` (`ClosedTab` mit `TabState`, Platz, Ursprung; `ClosedLimit` 20) in `CloseTab`, `CloseTabs`, `CloseAllTabs`; `ShellState.ReopenClosedTab`, `CanReopenClosedTab`; `RestoreTab` aus `Restore` herausgelöst.
  - `CloseTabQuestion`: SQL-/LINQ-Tabs nur noch bei nicht gemeldeten Tasten (`EditorText`); `TabBar.CloseAsync` fragt `shortcuts.js` dafür jetzt bei jedem aktiven SQL-/LINQ-Tab.
  - `FkJumpClick` (Sprung und Ctrl) für `FkJumpItem`, `FkJumpSection`, `FormPanelFrame`, `FormFieldView`, `RowFormPanel`, `ResultFormPanel`; `RecordDiagramView` springt über `Jump`. Tooltip eines Sprungs nennt Ctrl+Klick (`GridText.FkJump_KeepOpenHint`).
  - `ShellActions`: `ReopenClosedTab` braucht den Explorer und einen geschlossenen Tab (`ShellActionContext.CanReopenClosedTab`, `ShellText.Palette_NoClosedTab`).
- **UI, Komponenten:** `TabBar` (Klasse `preview`, Tooltip `TabBar_PreviewTitle`, Doppelklick, Menüeintrag), `TabView` (Spur statt ← →: `TrailOf`, `TrailLabel` mit Zeilenzahl, `TrailTitle`; Glieder vor dem Tab höchstens vier, davor „…“), `DataViewSettings` (Schalter), `SettingsCatalog` (`SettingKey.PreviewTabs`), CSS `.tab.preview`, `.jump-trail`, `.trail-*` (statt `.nav-btn`).
- **Texte:** `GridText.FkJump_KeepOpenHint`/`Trail_*`, `ShellText.TabBar_PreviewTitle`/`Palette_NoClosedTab`, `SettingsViewText.Settings_PreviewTabs*`, `SettingsText.*ReopenClosedTab`; `ShellText.Dialogs_CloseTabEditorText`/`Dialogs_CloseTabsEditorText` sprechen jetzt von zuletzt Getipptem – Englisch und Deutsch.
- **Tests:** `PreviewTabsTests` (Ersetzen mit Zurück/Vor, sieben Arten „angefasst“, Ctrl+Klick und Einstellung, Zurück aus angefasstem Tab, Spur mit ersetztem und geschlossenem Glied), `ReopenClosedTabTests` (Zustand und Platz samt Anheften, mehrere nacheinander, verschwundene nicht, Grenze 20); angepasst: `CloseTabTests`, `CloseTabsTests`, `ScriptTabsTests`, `QuickPaletteSearchTests`, `ShellActionsTests`.

## Offen
- (nach dem E2E ergänzen)
