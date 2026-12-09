# WP-113 Verknüpfter Tab: folgt der Haupttabelle → Release offen

Branch `wp/113-linked-tab` (von `main`), 2026-12-09.

## Planung
Feedback eines Kollegen bei der Vorstellung des Tools (2026-12-09): Beim FK-Sprung (AUTO → HERSTELLER) braucht man für jeden Datensatz der Haupttabelle einen neuen Tab, weil der Sprung feste Werte in den Filter schreibt. Gewünscht ist ein Tab, der die **Beziehung** hält. Erste von drei Stufen (WP-114 Detailbereich, WP-115 Satellit-Fenster bauen darauf).

- Entschieden (Nutzer, 2026-12-09): Der verknüpfte Tab folgt der **Zeile mit dem Fokus** in der Quelle, wie das Formular im Dock.
- Entschieden (Nutzer, 2026-12-09, „Ja, mit aufnehmen“): Auch **SQL- und LINQ-Ergebnisse** sind Quelle, nicht nur Tabellen-Tabs – über die Zeilenquellen des Ergebnisses (`SqlResultSources`, WP-48).
- Vorschlag (nicht bestätigt), so gebaut:
  - Die Bedingung der Verknüpfung steht in einer **Leiste über der Filterleiste** („Folgt AUTO · HERSTELLER_ID = 3“, Knöpfe „Zum Quell-Tab“ und „Verknüpfung lösen“), nicht als Chip in der Filterleiste.
  - Die **SQL-Bedingung** (WP-79) ist im verknüpften Tab gesperrt (Knopf grau, Tooltip „erst Verknüpfung lösen“): Ein Filter ist Zeilen **oder** SQL (`RowFilter`), die Verknüpfung liefert Zeilen.
  - Kein „Verknüpft öffnen“ bei Sprüngen in eine **Basistabelle** („Referenziert über“, `FkJump.Inherited`): die Verknüpfung folgt genau einer Beziehung.
  - **Zeitreise:** Der verknüpfte Tab übernimmt beim Öffnen die SCN eines Tabellen-Tabs als Quelle; die SCN eines Tabs ändert sich nie, ein Folgen ist nicht nötig.
  - **Nachladen nur, wenn gezeigt:** Quelle und verknüpfter Tab sind nie zugleich zu sehen (ein Tab je Fenster). Der verknüpfte Tab merkt sich beim Folgen nur die neuen Bedingungen (`RowsStale`) und liest, sobald er angezeigt wird – Durchklicken in der Quelle liest gar nichts, eine Verzögerung (300 ms aus der Planung) entfällt. Mit WP-115 (Satellit) neu prüfen.

## Gebaut
- **Core:**
  - `FkLink` (FK und Richtung): Tabelle der Zeile (`RowTable`), Ziel, Spalten der Zeile, `For(table, row)` baut den Sprung über `FkNavigation`; `In(outgoing, incoming)` findet die Beziehung im aktuellen Schema wieder (Vergleich über Name, Tabellen, Quelle und Spalten – `ForeignKeyInfo` vergleicht Listen sonst per Referenz).
  - `SqlResultSource.Name` (Alias bzw. Tabellenname) und `SqlResultSources.SourceFor(link, name)`: die Zeilenquelle eines Ergebnisses, die die Spalten der Beziehung zeigt, bevorzugt die benannte.
  - `FilterCondition.SameAs`/`Same` (strukturell, `FilterPresets.Differs` nutzt es jetzt auch).
  - `TabState.Link` (`TabLinkState`: Index des Quell-Tabs, FK, Richtung, letzte Bedingungen, Zeilenquelle); `Normalized` macht eine von Hand kaputte Verknüpfung ungültig (`SourceTab = -1`), die Bedingungen bleiben.
- **UI, State:**
  - `RowFocus` an jedem `WorkspaceTab` (`Focus`): die Fokus-Zeile, gemeldet von `GridBase` (`FocusTarget`, `FocusedRowNow`) bei jedem Fokuswechsel und wenn sich die Zeilen ändern (neu geladen, geschrieben, Zeilenquellen da) – Letzteres nur vom Grid, das zuletzt gemeldet hat. `FerretGrid` meldet `FocusedTableRow` (Zeile mit ausstehenden Werten), `SqlResultGrid` `FocusedResultRow` erst, wenn die Zeilenquellen bekannt sind.
  - `TabLink` (Quelle, `FkLink`, Zeilenquelle, Bedingungen, `Hold`): `Follow` baut die Bedingungen der Fokus-Zeile oder hält mit Grund (`LinkHoldReason`: neue Zeile, Schlüssel getippt, kein Schlüsselwert/NULL, Ergebnis zeigt die Spalten nicht mehr, eigene ausstehende Änderungen).
  - `TableTab.Link`, `LinkTo`, `FollowLink`, `Unlink`, `KeepFilters`, `LinkChanged`, `RowsStale`; `ShownFilters`/`WithLink`: die Bedingungen der Verknüpfung hinter den eigenen Filterzeilen (Index einer Zeile bleibt der ihres Fehlers) – `ReadFilter`, `EditedFilter`, Filterzahl, Tooltip-Texte, LINQ, SQL-Vorschau, Plan, Links, Export, Datenvergleich, Zeitreise nehmen sie damit mit.
  - `WorkspaceTab.Leave` (statt `StopWork` in `WorkspaceTabs`): beendet den Fokus – verknüpfte Tabs lösen sich, die letzten Bedingungen werden Filterzeilen.
  - `ShellState.OpenLinked` (neben der Quelle, nie Vorschau, aus einem Tabellen-Tab mit `Origin` und SCN), `CanLink`; Wiederherstellen über `RestoreLink` (Quelle muss passen: Tabellen-Tab der Zeilentabelle oder SQL/LINQ; Beziehung im aktuellen Schema), sonst Filterzeilen. Wieder geöffnete und duplizierte verknüpfte Tabs filtern selbst.
- **UI, Komponenten:** `LinkBar` (Leiste), `TabView` (liest neu, wenn angezeigt; `OnParametersSet` → `FollowWhenShown`), `FkJumpItem` (Knopf mit Fußspuren neben dem Sprung, Shift+Klick, Hinweis im Tooltip), `FkJumpSection` (`LinkSource`, `ResultSourceOf`), `GridContextMenu`, `ResultMenu`, `RowFormPanel`, `ResultFormPanel`, `FormPanelFrame`, `FormFieldView`, `FilterBar` (SQL-Bedingung gesperrt, LINQ mit Verknüpfung), `TabBar` (Symbol und Tooltip-Zeile), `Icons.LinkedTab` (Lucide `footprints`), CSS `.link-bar`, `.tab-linked`, `.ctx-jump-row`, `.ctx-link`, `.ff-link`.
- **Texte:** `GridText.Link_*`, `GridText.FkJump_OpenLinked`/`FkJump_LinkedHint`, `ShellText.TabBar_LinkedTitle` – Englisch und Deutsch.
- **Tests:** Core `FkLinkTests` (Filter beider Richtungen, Wiederfinden, Zeilenquelle), `WorkspaceStoreTests` (Round-Trip, von Hand kaputte Verknüpfung); UI `LinkedTabTests` (Öffnen, Folgen, nur das zuletzt meldende Grid, Halten mit Grund, NULL-Schlüssel, Ergebnis als Quelle, Lösen und Schließen der Quelle, geschlossener verknüpfter Tab, keine SQL-Bedingung, Speichern und Wiederherstellen, nicht wiederherstellbare Verknüpfung, Wiederöffnen und Duplizieren, `CanLink`).

## Offen
- Leiste statt Chip, gesperrte SQL-Bedingung, kein Verknüpfen in Basistabellen, Nachladen erst beim Anzeigen: Vorschläge, siehe Planung.
