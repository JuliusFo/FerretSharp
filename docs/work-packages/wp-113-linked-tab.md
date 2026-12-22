# WP-113 Verknüpfter Tab: folgt der Haupttabelle → Release 3.77.0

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
- **Texte:** `GridText.Link_*` (auch `Link_NoOwnFilter`), `GridText.FkJump_OpenLinked`/`FkJump_LinkedHint`, `ShellText.TabBar_LinkedTitle` – Englisch und Deutsch.
- **Tests:** Core `FkLinkTests` (Filter beider Richtungen, Wiederfinden, Zeilenquelle), `WorkspaceStoreTests` (Round-Trip, von Hand kaputte Verknüpfung); UI `LinkedTabTests` (Öffnen, Folgen, nur das zuletzt meldende Grid, Halten mit Grund, NULL-Schlüssel, Ergebnis als Quelle, Lösen und Schließen der Quelle, geschlossener verknüpfter Tab, keine SQL-Bedingung, Speichern und Wiederherstellen, nicht wiederherstellbare Verknüpfung, Wiederöffnen und Duplizieren, `CanLink`).

## E2E
Testinstanz (`--lang=de`) gegen den eigenen Container `ferret-e2e-wp113` (Beispielschema, Port 1563); echte Windows-Eingabe (`Test-InjectedInput.ps1` ging durch), Tasten und SQL-Text per CDP.
- Rechtsklick auf KUNDE_ID in AUFTRAG: neben jedem Sprung die Fußspuren, Tooltip nennt Shift+Klick. Echter Klick darauf öffnet KUNDEN verknüpft neben AUFTRAG: Leiste „Folgt AUFTRAG · KUNDE_ID = 8“, Symbol und Tooltip-Zeile am Tab.
- Andere Zeile in AUFTRAG angeklickt: KUNDEN liest nichts, solange verborgen; beim Wechsel genau eine Abfrage (Log) mit KUNDE_ID = 29.
- Echter Shift+Klick auf den eingehenden Sprung AUFTRAG im verknüpften KUNDEN-Tab: Kette AUFTRAG → KUNDEN → AUFTRAG; eine Zeilenwahl im ersten Tab kommt über KUNDEN im dritten an.
- „+ Zeile“ in der Quelle: „Bleibt stehen: Die Zeile im Quell-Tab ist neu …“. „Zum Quell-Tab“ und „Verknüpfung lösen“ per echtem Klick; gelöst steht die Bedingung als Filterzeile. Quell-Tab mit ✕ geschlossen: der verknüpfte Tab ist gelöst und behält seine Zeilen.
- SQL-Ergebnis als Quelle (Rechtsklick im Ergebnis, Fußspuren): folgt der Ergebniszeile; dieselbe Abfrage ohne KUNDE_ID neu ausgeführt: „… zeigt die Spalten der Beziehung nicht mehr“.
- Neustart: Verknüpfung zum SQL-Tab wieder da (Datei: Quelle als Index, FK, Richtung, Bedingungen) und folgt wieder.
- Formular (Alt+Enter): Fußspuren neben dem Sprung öffnen KUNDEN verknüpft.
- **Gefunden und behoben:** Die Filterleiste sagte im verknüpften Tab „Kein Filter – alle Zeilen“ – jetzt „Kein eigener Filter – die Zeilen der Verknüpfung“. Der Filtertext eines verborgenen verknüpften Tabs in der Tab-Leiste blieb beim Folgen stehen – jetzt zeichnet `ShellState.TabLabelsChanged` nur die Tab-Leiste neu (nicht die ganze Shell, das käme mit jeder Pfeiltaste). Im Formular rutschten die Fußspuren in eine eigene Zeile (`.ff-jump-row`). Eine Vorschau als Quelle wird beim verknüpften Öffnen fest, sonst ersetzte sie der nächste Sprung und die Verknüpfung endete still (beim Durchsehen gefunden, Test).
- Log der Testinstanz: 0 Warnungen/Fehler.

## Nachtrag: Code-Review (2026-12-09)
Separater Reviewer-Agent über `7ebd31b8..c99e82a8`; Sicherheitsdurchgang ohne Befund (gespeicherte Verknüpfung geprüft und nur verglichen, Bedingungen über `QueryBuilder` und Binds auf dem Leseweg, Anzeige kodiert). Entscheidung des Nutzers: „Alle.“
1. **M, behoben:** Eine Verknüpfung über eine Beziehung aus dem C#-Modell überstand keinen Neustart – wiederhergestellt wird beim Verbinden, die Modell-FKs kommen im Hintergrund danach; der Tab war gelöst, das nächste Speichern verlor die Verknüpfung. Jetzt wartet sie (`TabLink.Confirmed`, folgt nicht, wird mit Verknüpfung gespeichert) bis `ClrModelPhase.Loaded` (`ShellController.ConfirmLinks` → `ShellState.ConfirmLinks`): Beziehung da → folgt; fehlt sie → Filterzeilen. Ein gescheitertes Laden oder kein Projekt lässt sie warten. Vorschlag (nicht bestätigt): kein Hinweis in der Leiste, solange sie wartet. Test `A_link_along_the_csharp_model_waits_for_the_model_after_a_restart` (Gegenprobe: ohne den Zweig scheitern beide Fälle).
2. **K, behoben:** „Verknüpft öffnen“ aus einer Mehrfachauswahl zeigte die Zeilen der Auswahl nur bis zum ersten Folgen (und las zweimal). Jetzt nur bei Sprüngen von einer Zeile (`GridContextMenuRequest.OneJumpRow`, Zell- und Ergebnismenü); Test erweitert.
3. **K, behoben (zuerst per Test nachgestellt):** Ein Klick in ein Ergebnis, dessen Zeilenquellen noch ermittelt wurden, machte das Grid nicht zum Melder – seine Zeilen danach wurden verworfen, der Tab blieb auf der alten Zeile. Jetzt meldet ein Fokuswechsel auch ohne Zeile; ein abgebautes Grid wird vergessen (`RowFocus.Forget`, `GridBase.ForgetFocus` im Dispose) und hält seine Zeilen nicht mehr fest.
4. **K, behoben:** ADR 0062.
- Vorher schon da, in den Backlog: Filterbedingung mit `null` in einer von Hand bearbeiteten Workspace-Datei.
- Zweiter Durchgang (derselbe Reviewer über die Fixes): alle vier decken ihren Befund ab. Zwei neue K, behoben: (a) nach `Forget` nahm ein älteres Ergebnis-Grid ohne Fokuswechsel die Meldung „Zeilen geändert“ – ein Ergebnis-Grid entsteht auch bei „Behalten“/„Alle laden“ neu (`GridKey` mit Zeilenzahl); jetzt ein Platzhalter, nur ein Fokuswechsel übernimmt. (b) Die Verdrahtung über den Modell-Manager war ungetestet – `A_waiting_link_follows_again_once_the_model_reports_loaded` (echtes Laden über `RemapAsync`). Gegenprobe beider: ohne Aufruf in `OnModelChanged` bzw. mit `null` statt Platzhalter scheitern sie.

## Offen
- Leiste statt Chip, gesperrte SQL-Bedingung, kein Verknüpfen in Basistabellen, Nachladen erst beim Anzeigen: Vorschläge, siehe Planung.

## Weitere Stellen im Code
Aus dem Index übernommen: `GridBase.ReportFocus`.
