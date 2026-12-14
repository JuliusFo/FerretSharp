# Klein: Absteigend sortieren in einem Schritt → Release offen

Branch `feat/sort-direction` (von `main`), 2026-12-14.

## Anlass
Rückmeldung eines Kollegen: In vielen Tabellen will er die neuesten Daten sehen, also nach ID oder Zeit absteigend sortieren – heute zwei Klicks auf den Spaltenkopf (auf, dann ab), mit Wartezeit dazwischen. Vorschlag: Shift+ oder Strg+Klick, oder „Sortieren → Aufsteigend/Absteigend“ im Kontextmenü.

Bewertung: Shift+Klick ist die Mehrfachsortierung, Strg+Klick markiert seit WP-58 ganze Spalten (Entscheidung des Nutzers). Die Wartezeit entsteht, weil jeder Klick eine eigene Abfrage startet; der zweite verdrängt die erste (`Supersede`), wartet aber auf das Gate der Session, bis sie abgebrochen ist – über VPN und bei einer Sortierspalte ohne Index spürbar.

Entscheidungen des Nutzers (2026-12-14):
- Beides bauen: Alt+Klick für absteigend und Einträge im Spaltenmenü.

Ohne Rückfrage entschieden (einfachste Variante, Fragen unten):
- **Alt+Klick** setzt die Spalte absteigend als einzige Sortierung (`params.setSort('desc', false)`), **Alt+Shift+Klick** nimmt sie absteigend zur bestehenden Sortierung dazu. Ist sie schon so sortiert, passiert nichts (AG Grid meldet keine Änderung). Strg hat Vorrang (Markieren bleibt, wie es war). Gilt in allen Grids mit sortierbarem Kopf, auch in der LINQ-Konsole (ohne Kopfmenü).
- **Kopfmenü:** „Aufsteigend“ und „Absteigend“ vorn in der Schnellleiste von `ColumnMenu` und `ResultColumnMenu` (eine Komponente `SortQuickActions`, Icons Lucide `arrow-up-narrow-wide`/`arrow-down-wide-narrow`). Nicht aktiv: sortiert **nur** nach dieser Spalte (wie ein Klick). Aktiv (die Spalte sortiert schon in dieser Richtung, auch als eine von mehreren): umrandet, Beschriftung „Nicht mehr danach sortieren“, nimmt die Spalte aus der Sortierung, die anderen bleiben – wie das Umschalten von Anheften und Anzeigespalte. Kein eigener Eintrag „Sortierung aufheben“.
- **Ein Weg:** Die Menüeinträge gehen über `GridBase.SortAsync` → `GridBridge.SetSortsAsync` → `setSorts` (wie eine Filter-Vorlage, WP-37): verdrängt das laufende Laden, das Grid liest ab Zeile 0, `OnSortChanged` meldet sich wie nach einem Klick. Ausgangspunkt ist `GridBase.Sorts`, das Sort-Model, das AG Grid zuletzt gemeldet hat (`GetRows`, `OnSortChanged`) – derselbe Stand für Tabelle und Ergebnis, ohne `Tab.Sorts` (Namen) und `ResultOrder.Sorts` (Positionen) umzurechnen.
- **Nicht sortierbar:** Die Einträge sind gesperrt mit dem Grund des Kopfes – in der Tabelle der Typ (`Grid_NotSortable`), im Ergebnis `ResultOrder.HintOf` (erst nach dem Laden aller Zeilen, gar nicht möglich).
- **Hinweis auf Alt+Klick** im Tooltip von „Absteigend“, wie Strg+Klick im Tooltip von „Markieren“ – nicht im Tooltip des Kopfes (der trägt Kommentar und Typ).

## Gebaut
- UI: `grid.js` `FerretHeader` (Alt+Klick); `GridBase.Sorts`, `GridBase.SortAsync`; `SortAction` (`State/Grid`, die Regel), `SortQuickActions` (`Components/Grid`); `ColumnMenu`, `ResultColumnMenu` (Parameter `Sorts`, `OnSort`, im Ergebnis `SortUnavailable`), `TabView`, `SqlResultGrid`; Icons `SortAscending`, `SortDescending`; Texte `Caption_SortAscending/Descending`, `ColumnMenu_SortAscending/Descending(Title)`, `ColumnMenu_Unsort(Title)` en/de.
- Tests: `SortActionTests` (nicht aktiv → nur diese Spalte, auch umgedreht; aktiv → nur sie fällt weg).
- Werkzeug: `tools/e2e/Invoke-RealClick.ps1 -Alt`.
- Doku: `docs/features.md`, `docs/architecture.md` (Header-Klick), CHANGELOG.

## Prüfung
- `dotnet build -warnaserror` und `dotnet test` grün (Integrationstests ohne Docker übersprungen: die Docker-Engine startete nicht).
- E2E: offen, siehe unten.

## Fragen an den Nutzer
- „Absteigend“ im Menü ersetzt die Sortierung (wie ein Klick). Soll es stattdessen ergänzen, wenn schon nach anderen Spalten sortiert ist? Ergänzen geht heute mit Alt+Shift+Klick.
- Aktiver Eintrag nimmt die Spalte aus der Sortierung – passt das, oder soll ein Klick darauf nichts tun?
