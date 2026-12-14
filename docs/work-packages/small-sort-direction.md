# Klein: Absteigend sortieren in einem Schritt → Release 3.80.0

Branch `feat/sort-direction` (von `main`), 2026-12-14.

## Anlass
Rückmeldung eines Kollegen: In vielen Tabellen will er die neuesten Daten sehen, also nach ID oder Zeit absteigend sortieren – heute zwei Klicks auf den Spaltenkopf (auf, dann ab), mit Wartezeit dazwischen. Vorschlag: Shift+ oder Strg+Klick, oder „Sortieren → Aufsteigend/Absteigend“ im Kontextmenü.

Bewertung: Shift+Klick ist die Mehrfachsortierung, Strg+Klick markiert seit WP-58 ganze Spalten (Entscheidung des Nutzers). Die Wartezeit entsteht, weil jeder Klick eine eigene Abfrage startet; der zweite verdrängt die erste (`Supersede`), wartet aber auf das Gate der Session, bis sie abgebrochen ist – über VPN und bei einer Sortierspalte ohne Index spürbar.

Entscheidungen des Nutzers (2026-12-14):
- Beides bauen: Alt+Klick für absteigend und Einträge im Spaltenmenü.
- Nach dem E2E bestätigt: „Aufsteigend“/„Absteigend“ im Menü ersetzen die Sortierung, ein umrandeter Eintrag nimmt seine Spalte heraus (Begründung unter „Fragen an den Nutzer“).

Ohne Rückfrage entschieden (einfachste Variante, Fragen unten):
- **Alt+Klick** setzt die Spalte absteigend als einzige Sortierung (`params.setSort('desc', false)`), **Alt+Shift+Klick** nahm sie absteigend zur bestehenden Sortierung dazu – nach dem Code-Review gestrichen (Nachtrag), ist jetzt ein Shift+Klick. Strg hat Vorrang (Markieren bleibt, wie es war). Gilt in allen Grids mit sortierbarem Kopf, auch in der LINQ-Konsole (ohne Kopfmenü).
- **Kopfmenü:** „Aufsteigend“ und „Absteigend“ vorn in der Schnellleiste von `ColumnMenu` und `ResultColumnMenu` (eine Komponente `SortQuickActions`, Icons Lucide `arrow-up-narrow-wide`/`arrow-down-wide-narrow`). Nicht aktiv: sortiert **nur** nach dieser Spalte (wie ein Klick). Aktiv (die Spalte sortiert schon in dieser Richtung, auch als eine von mehreren): umrandet, Beschriftung „Nicht mehr danach sortieren“, nimmt die Spalte aus der Sortierung, die anderen bleiben – wie das Umschalten von Anheften und Anzeigespalte. Kein eigener Eintrag „Sortierung aufheben“.
- **Alt+Klick auf eine Spalte, die schon so sortiert** (allein absteigend, mit Shift: absteigend unter mehreren), tut nichts – AG Grid läse die Zeilen sonst noch einmal (im E2E gefunden).
- **Ein Weg:** Die Menüeinträge gehen über `GridBase.SortAsync` → `GridBridge.SetSortsAsync` → `setSorts` (wie eine Filter-Vorlage, WP-37): verdrängt das laufende Laden, das Grid liest ab Zeile 0, `OnSortChanged` meldet sich wie nach einem Klick. Ausgangspunkt ist `GridBase.Sorts`, das Sort-Model, das AG Grid zuletzt gemeldet hat (`GetRows`, `OnSortChanged`) – derselbe Stand für Tabelle und Ergebnis, ohne `Tab.Sorts` (Namen) und `ResultOrder.Sorts` (Positionen) umzurechnen.
- **Nicht sortierbar:** Die Einträge sind gesperrt mit dem Grund des Kopfes – in der Tabelle der Typ (`Grid_NotSortable`), im Ergebnis `ResultOrder.HintOf` (erst nach dem Laden aller Zeilen, gar nicht möglich).
- **Hinweis auf Alt+Klick** im Tooltip von „Absteigend“, wie Strg+Klick im Tooltip von „Markieren“ – nicht im Tooltip des Kopfes (der trägt Kommentar und Typ).

## Gebaut
- UI: `grid.js` `FerretHeader` (Alt+Klick); `GridBase.Sorts`, `GridBase.SortAsync`; `SortAction` (`State/Grid`, die Regel), `SortQuickActions` (`Components/Grid`); `ColumnMenu`, `ResultColumnMenu` (Parameter `Sorts`, `OnSort`, im Ergebnis `SortUnavailable`), `TabView`, `SqlResultGrid`; Icons `SortAscending`, `SortDescending`; Texte `Caption_SortAscending/Descending`, `ColumnMenu_SortAscending/Descending(Title)`, `ColumnMenu_Unsort(Title)` en/de.
- Tests: `SortActionTests` (nicht aktiv → nur diese Spalte, auch umgedreht; aktiv → nur sie fällt weg); bUnit `ResultColumnMenuTests` (angeboten ohne Grund, gesperrt mit Grund – Fund aus dem E2E, Gegenprobe an beiden Stellen).
- Fix nebenbei: Die Sortiernummern im Kopf stimmten bei mehreren Spalten nicht (schon vorher): `FerretHeader` hörte auf das `sortChanged` der **Spalte**, das kommt, während AG Grid die übrigen Spalten noch umstellt – die erste Spalte behielt ihre „1“ nicht, eine dazukommende zeigte die falsche Nummer, nach `setSort` mit Shift `NaN`. Jetzt das `sortChanged` des Grids, die Nummer aus dem Column-State (seit dem Code-Review im reinen Modul `gridSort.js`).
- Werkzeug: `tools/e2e/Invoke-RealClick.ps1 -Alt`.
- Doku: `docs/features.md`, `docs/architecture.md` (Header-Klick), CHANGELOG.

## Prüfung
- `dotnet build -warnaserror` und `dotnet test` grün (der erste volle Lauf ohne Docker: Integrationstests übersprungen).
- E2E 2026-12-14 in einer Testinstanz gegen einen eigenen Container (`ferret-e2e-sort`, danach entfernt), Abfragen gezählt über `Rows 0+ of FERRET.AUFTRAG` im Log. Erst Stufe 2 (CDP; die Probe filterte eingeschleuste Eingaben zunächst), dann Stufe 3 mit echter Windows-Eingabe (`Invoke-RealClick.ps1 -Alt`), als die Probe durchkam.
  - Gefunden und behoben: Die Menüeinträge waren immer gesperrt, Tooltip wörtlich „Unavailable“ (`Unavailable="Unavailable"` an einem String-Parameter ist Text, kein Ausdruck – in `SortQuickActions` und `ResultColumnMenu`); ein zweiter Alt+Klick las noch einmal; die Sortiernummern (s. o., auch mit Shift+Klick ohne Alt).
  - Tabelle AUFTRAG (Stufe 2): Alt+Klick → ↓, 50.000 oben, eine Abfrage; noch einmal → keine; Alt+Shift+Klick → ↓1 ↓2, eine; Shift+Klick → ↑3; Alt+Klick auf eine andere Spalte → nur sie ↓; Strg+Klick markiert, keine Abfrage. Menü: „Absteigend“ → nur diese Spalte, eine Abfrage; danach umrandet als „Nicht mehr danach sortieren“, nimmt nur sie heraus, die andere Spalte bleibt; Klick auf einen Kopf bei offenem Menü schließt nur das Menü.
  - SQL-Ergebnis (`SELECT AUFTRAG_ID, KUNDE_ID, STATUS FROM AUFTRAG`, 50 000 Zeilen, sortiert über die Datenbank), Stufe 3: Alt+Klick → ↓, das Loslassen von Alt kommt als `keyup` in der Seite an, kein `blur` des Fensters (kein Menümodus), das folgende ↓ erreicht das Grid (Fokus in Zeile 0); Alt+Shift+Klick → ↓1 ↓2; Rechtsklick, „Absteigend“ → nur KUNDE_ID ↓; erneut geöffnet umrandet, Klick → Reihenfolge der Abfrage.
  - Log ohne `[ERR]`/`[WRN]`.
  - Nicht geprüft: helles Theme, Strg+Klick mit echter Maus (Weg unverändert, per CDP geprüft).

## Fragen an den Nutzer
- „Absteigend“ im Menü ersetzt die Sortierung (wie ein Klick). Soll es stattdessen ergänzen, wenn schon nach anderen Spalten sortiert ist? – Ersetzen (Entscheidung des Nutzers, 2026-12-14): „neueste zuerst“ braucht die Spalte als erste Sortierung, und ein Tab stellt seine gespeicherte Sortierung wieder her – ergänzt stünde sie hinter einer vergessenen. Ergänzen bleibt Shift+Klick (Alt+Shift+Klick seit dem Code-Review gestrichen).
- Aktiver Eintrag nimmt die Spalte aus der Sortierung – passt das, oder soll ein Klick darauf nichts tun? – Herausnehmen, wie gebaut (Entscheidung des Nutzers, 2026-12-14): wie Anheften und Anzeigespalte, eine Abfrage statt zweier Klicks auf den Kopf, kein eigener Eintrag „Sortierung aufheben“; die übrigen sortierten Spalten bleiben.

## Nachtrag: Code-Review (2026-12-14)

Unabhängiger Reviewer (ein Agent), zwei Durchgänge; kein S, keiner zur Sicherheit. Entscheidung des Nutzers: „Streich Alt+Shift+Klick und behebe alle Punkte“, im zweiten Durchgang „Beide beheben“.

- M, Verdacht: Links-Alt+Shift kann in Windows bei zwei Tastaturlayouts die Eingabesprache umschalten – Alt+Shift+Klick sortierte, stellte aber womöglich still auf ein anderes Layout. Hier nicht nachstellbar (nur `de-DE` installiert). → Geste gestrichen (Entscheidung des Nutzers): Alt mit Shift ist ein Shift+Klick; Tooltip en/de, `features.md`, `architecture.md`, CHANGELOG angepasst. Im E2E (CDP) geprüft: Alt+Shift+Klick → ↑2 wie Shift+Klick.
- K: Doc-Kommentar von `SqlResultGrid.PresentedColumn` war beim Einfügen von `SortUnavailable` verrutscht. → behoben.
- K: Doc von `SortQuickActions.OnSort` behauptete, die Komponente schließe das Menü. → richtiggestellt.
- K: Der Fix der Sortiernummern hatte keinen Test. → Rechnung ins reine Modul `gridSort.js` (`sortBadgeOf`, `sortsDescendingAlone`), Tests `tests/js/gridSort.test.mjs`; Gegenprobe mit der alten Formel und mit „mehrere Spalten zählen nicht“ scheitert.
- K (verworfen): „Aufsteigend“ sei im 300 px breiten Ergebnismenü zu breit – der Screenshot aus dem E2E zeigt keinen Überlauf.
- K (zweiter Durchgang): Eine Spalte ohne Sortierindex zählte als 0 und konnte links stehend die „1“ bekommen. → geht ans Ende (`?? Infinity`), gespiegelter Fall im Test, Gegenprobe scheitert.
- K (zweiter Durchgang): Regel und Doku nannten den Verdacht als Tatsache („auch mit einem Klick dazwischen“) und machten „keine Mausgeste mit Alt+Shift“ zur Regel. → abgeschwächt zu „kann umschalten, nicht nachgeprüft“; gestrichen ist nur diese Geste (Entscheidung des Nutzers), die allgemeine Regel steht als Vorschlag (nicht bestätigt).
- Vorher schon da, ohne Backlog-Eintrag: In der LINQ-Konsole (ohne Markieren) sortiert Strg+Klick wie ein Klick, AltGr+Klick (Strg+Alt) absteigend.
- E2E nach den Fixes (Stufe 3, echte Windows-Eingabe, Tabelle AUFTRAG, eigener Container, danach entfernt): Alt+Klick → ↓, eine Abfrage; noch einmal → keine; Alt+Shift+Klick → ↑2 wie Shift+Klick, eine; noch einer → ↑3; Alt+Klick auf die erste unter mehreren → nur sie ↓, eine; Strg+Klick markiert, keine; Klick → ↓ weg, Reihenfolge der Abfrage, eine. Log ohne `[ERR]`/`[WRN]`.
- Learnings: `ui-grid.md` lädt jetzt auch für `gridSort.js`; die Regelzeile zur Sortieranzeige nennt das Modul und die gestrichene Geste.
