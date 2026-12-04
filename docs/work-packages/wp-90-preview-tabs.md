# WP-90 Vorschau-Tabs bei FK-Sprüngen, Tabs wieder öffnen → Release 3.74.0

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
  - Spur: `TableTab.Trail()` (Ursprünge, der Tab, Weg vorwärts), `IsReachable`/`PlaceOf` (offener Tab, auf dessen Platz ein Glied zurückkommt), `ShellState.GoToTrailLink` (setzt „Vor“ entlang der Kette).
  - Geschlossene Tabs: `WorkspaceTabs.Closed`/`RememberClosed`/`TakeClosed` (`ClosedTab` mit `TabState`, Platz, Ursprung; `ClosedLimit` 20) in `CloseTab`, `CloseTabs`, `CloseAllTabs`; `ShellState.ReopenClosedTab`, `CanReopenClosedTab`; `RestoreTab` aus `Restore` herausgelöst.
  - `CloseTabQuestion`: SQL-/LINQ-Tabs nur noch bei nicht gemeldeten Tasten (`EditorText`); `TabBar.CloseAsync` fragt `shortcuts.js` dafür jetzt bei jedem aktiven SQL-/LINQ-Tab.
  - `FkJumpClick` (Sprung und Ctrl) für `FkJumpItem`, `FkJumpSection`, `FormPanelFrame`, `FormFieldView`, `RowFormPanel`, `ResultFormPanel`; `RecordDiagramView` springt über `Jump`. Tooltip eines Sprungs nennt Ctrl+Klick (`GridText.FkJump_KeepOpenHint`).
  - `ShellActions`: `ReopenClosedTab` braucht den Explorer und einen geschlossenen Tab (`ShellActionContext.CanReopenClosedTab`, `ShellText.Palette_NoClosedTab`).
- **UI, Komponenten:** `TabBar` (Klasse `preview`, Tooltip `TabBar_PreviewTitle`, Doppelklick, Menüeintrag), `JumpTrail` (Spur statt ← → in `TabView`: `TrailLabel` mit Zeilenzahl, `TrailTitle`; Glieder vor dem Tab höchstens vier, davor „…“), `DataViewSettings` (Schalter), `SettingsCatalog` (`SettingKey.PreviewTabs`), CSS `.tab.preview`, `.jump-trail`, `.trail-*` (statt `.nav-btn`).
- **Texte:** `GridText.FkJump_KeepOpenHint`/`Trail_*`, `ShellText.TabBar_PreviewTitle`/`Palette_NoClosedTab`, `SettingsViewText.Settings_PreviewTabs*`, `SettingsText.*ReopenClosedTab`; `ShellText.Dialogs_CloseTabEditorText`/`Dialogs_CloseTabsEditorText` sprechen jetzt von zuletzt Getipptem – Englisch und Deutsch.
- **Tests:** `PreviewTabsTests` (Ersetzen mit Zurück/Vor, sieben Arten „angefasst“, Ctrl+Klick und Einstellung, Zurück aus angefasstem Tab, Spur mit ersetztem und geschlossenem Glied), `ReopenClosedTabTests` (Zustand und Platz samt Anheften, mehrere nacheinander, verschwundene nicht, Grenze 20); angepasst: `CloseTabTests`, `CloseTabsTests`, `ScriptTabsTests`, `QuickPaletteSearchTests`, `ShellActionsTests`.

## E2E
Testinstanz (`--lang=de`) gegen den eigenen Container `ferret-e2e-wp90` (Beispielschema, Port 1561); echte Windows-Eingabe (`Test-InjectedInput.ps1` ging durch), Tasten per CDP.
- Rechtsklick auf KUNDE_ID in AUFTRAG, Klick auf den Sprung: Vorschau KUNDEN (kursiv, Tooltip), Spur „AUFTRAG › KUNDEN“; Tooltip des Sprungs nennt Ctrl+Klick. Sprung aus der Vorschau zu ADRESSE nimmt ihren Platz ein.
- Klick auf das Spurglied KUNDEN holt es auf den Platz zurück, Alt+→/Alt+← tauschen hin und her bis AUFTRAG.
- **Gefunden und behoben:** Von AUFTRAG aus zeigte die Spur ADRESSE als nicht erreichbar, obwohl Alt+→ zweimal dorthin führt – ein Glied außerhalb der Leiste galt nur als erreichbar, wenn es auf den Platz des **aktuellen** Tabs zurück kann. Jetzt `TableTab.PlaceOf`: der offene Tab der Spur, auf dessen Platz es ersetzt wurde; `GoToTrailLink` holt es dorthin (Test im Spur-Fall von `PreviewTabsTests`).
- Echter Ctrl+Klick (`Invoke-RealClick.ps1 -Ctrl`, neu) öffnet einen festen Tab daneben, die Vorschau bleibt. Echter Doppelklick auf den Titel behält die Vorschau (kein Umbenennen). Klick auf einen Spaltenkopf (Sortieren) macht sie fest, der nächste Sprung öffnet daneben.
- Tab per echtem Klick schließen, Rechtsklick auf einen Tab → „Geschlossenen Tab wieder öffnen“: zurück an alter Stelle mit Filter und Spur. SQL-Tab mit getipptem Text schließt ohne Rückfrage, die Befehlspalette („> wieder öffnen“) bringt ihn samt Text zurück; direkt nach einer Taste geschlossen fragt er weiter („Was du zuletzt … getippt hast“).
- Einstellung „Aus“ (gespeichert als `previewTabs: false`): Sprünge öffnen feste Tabs nach dem aktiven, die Spur bleibt.
- Nach dem Neustart sind alle Tabs fest, der Ursprung bleibt (wie entschieden). Log ohne `[ERR]`/`[WRN]`.

## Offen
Beide Punkte und der Befund „vorher schon da“ aus dem Review stehen im Backlog (Entscheidung des Nutzers 2026-12-03).
- Spur ohne Zeilenzahlen, solange der Ursprung nicht gezählt hat (`TotalCount` leer) – in den Läufen stand nirgends eine Zahl; ob die Zahl dort überhaupt gebraucht wird, wäre eine Frage an den Nutzer.
- Ein Glied, das in einem **geschlossenen** Tab ersetzt wurde, bleibt nicht erreichbar, auch wenn „Wieder öffnen“ den Tab zurückbringt (der wiederhergestellte Tab bekommt den Ursprung, aber nicht die Markierung `ReplacedOrigin`; „Zurück“ springt deshalb zum nächsten offenen Ursprung).

## Nachtrag: Code-Review (2026-12-03)
Eigener Reviewer-Agent über `ae603b26..69054355`, danach zwei Durchgänge über die Fixes. Entscheidung des Nutzers: „1–6 beheben, #5 nur Text, README-Stichwort ja“; nach dem zweiten Durchgang „A, B und C beheben“.
- **#1 (M) behoben:** Alt+←/→ kannten ein ersetztes Glied nur auf dem Platz des aktuellen Tabs, die Spur über `PlaceOf` auch auf dem eines anderen – nach einem Klick aufs erste Glied tat Alt+→ nichts. `BackTarget`/`ForwardTarget` folgen `PlaceOf`, `GoBack`/`GoForward` laufen über `GoToTrailLink` (Test `Forward_after_a_click_on_the_first_link_…`).
- **#2 (M) im E2E reproduziert, behoben:** Alt+← mit offenem Zelleditor in einer Vorschau ersetzte sie, der Wert war ohne Rückfrage weg. `Bring` ersetzt keine Vorschau mit getipptem Wert (Formular, Zelleditor bzw. nicht gemeldete Tasten); die Spur liegt in `JumpTrail` und fragt `shortcuts.js typing` (Test `Back_from_a_preview_with_a_typed_value_…`, E2E für Alt+← und Spurklick).
- **#3 (K) behoben:** Zusammen geschlossene und wieder geöffnete Tabs zeigten auf die alten Objekte; `WorkspaceTabs.Reopened` hängt `Origin`/`Forward` um (Test `Reopened_tabs_lead_back_to_each_other`).
- **#4 (K) behoben:** Ein Zeitreise-Tab mit unpassendem Punkt und das Notschließen nach einem Fehler der Leiste landeten in den geschlossenen Tabs; `CloseTab`/`CloseAllTabs` mit `remember: false` (Assert in `TimeTravelTests`).
- **#5 (K) nur Text:** Tooltip „– nicht mehr offen“ statt „– geschlossen“ (stimmt auch für einen Tab, der außerhalb der Spur ersetzt wurde).
- **#6 (K) behoben:** Kommentar von `WorkspaceLifecycle.CloseTab`.
- **#7 (K):** README-Stichwort unter „Connections and navigation“.
- **A (M, durch den Fix #1 neu) behoben:** Alt+← über einen geschlossenen Ursprung setzte „Vor“ auf ihn, Alt+→ führte danach nirgends hin; `GoToTrailLink` verkettet nur erreichbare Glieder (Test `Forward_after_back_over_a_closed_tab_returns`).
- **B (K) behoben:** `Reopened` hängt auch ersetzte Tabs außerhalb der Leiste um (Test `A_replaced_tab_out_of_the_bar_leads_back_to_its_reopened_origin`).
- **C (K, Verdacht):** Spurklick fragt `typing` statt `cellEditing` wie das Tastenkürzel; im E2E mit dem Fix geprüft (SQL-Bedingung getippt, sofort Spurklick: Vorschau bleibt, Text vollständig), vor dem Fix nicht nachgestellt.
- Vorher schon da: Tabs außerhalb der Leiste, deren Tabelle inzwischen gelöscht wurde, kommen über Zurück/Spur zurück und zeigen den Fehler erst beim Laden (seit WP-90 etwas häufiger erreichbar, Wirkung gering).
