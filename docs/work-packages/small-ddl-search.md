# Klein: Suche in der DDL-Ansicht → Release 3.79.0

Branch `feat/ddl-search` (von `main`), 2026-12-11.

## Anlass
In der DDL-Ansicht einer Tabelle ging keine Suche: Strg+F (die globale Aktion `FindColumn`) wirkte nur in den Ansichten Daten und Struktur, im SQL-Editor und im PL/SQL-Quelltext. Im Modus DDL kam der Befehl an (`TableTab.Handles` sagte ja) und tat still nichts.

Entscheidungen des Nutzers (2026-12-11):
- Kein Arbeitspaket, ein kleines Thema.
- Die DDL in einem schreibgeschützten Monaco wie der PL/SQL-Quelltext (WP-28) statt einer eigenen Suche im `SqlCode`-Block; dieselbe Umstellung im DDL-Vorschlag und in den View-Definitionen des Schema-Vergleichs.
- In Ansichten ohne Suche meldet Strg+F „Nicht in diesem Tab“ statt nichts zu tun; keine Suchfelder für die kurzen Listen (Constraints, Indizes …).

Ohne Rückfrage entschieden (einfachste Variante, Fragen unten):
- **Eine Komponente `SqlViewer`** (Monaco, Sprache `sql` wie der SQL-Editor, nur lesen) mit Kopfzeile: Überschrift und Schalter des Blocks links, der Kopierknopf rechts – oben rechts im Editor öffnet Monaco seine Suchleiste, ein Knopf dort läge darüber. Kurze SQL-Blöcke (Vorschauen, Hilfe, Fehler) bleiben `SqlCode`; der Kopierknopf beider ist jetzt `CopyButton`.
- **Höhe:** `monaco.js fitHeight` setzt den Editor auf die Höhe seiner Zeilen (wie das Feld der Bedingung, WP-79), mindestens die Zeilen bis 160 px. In der DDL-Ansicht schrumpft er per Flex auf die Höhe der Ansicht und scrollt dann selbst; die GRANT-Statements darunter behalten ihre Größe. In Dialogen hört er bei 55vh auf (wie `pre.sql`). Ein Editor so hoch wie der ganze Text in einer scrollenden Seite ginge nicht: Monacos Suche zeigt einen Treffer nur durch Scrollen im Editor, die Seite bliebe stehen.
- **„Ohne Owner“** ersetzt den Text, ohne den Editor neu anzulegen (`replaceText`: `model.setValue`, das `executeEdits` von `SetTextAsync` tut im Nur-Lesen nichts) – eine offene Suche bleibt offen und zählt neu. Nichts geht an .NET, und Tab-Schließen danach gilt nicht als Tippen.
- **Strg+F in Dialogen:** Steht der Fokus im Editor, gehört die Taste Monaco (`shortcuts.js editorKeys`, wie im LOB-Dialog). Steht er daneben, öffnet sie die Suche des ersten Editors im vordersten Dialog (`findInDialog`, Nachtrag unten) – vorher ignorierte .NET die Taste hinter dem Dialog. Es ist Monacos eigene Taste Strg+F, auch wenn „Spalte suchen“ anders belegt ist.
- **PL/SQL-Tabs:** Strg+F gilt nur noch in Quelltext und Body; Parameter, Fehler, Abhängigkeiten … melden „Nicht in diesem Tab“ wie die Ansichten einer Tabelle.
- **Der Hinweis nur für Strg+F:** Ein Kürzel, das gerade nicht geht, tut in der App absichtlich nichts (die Palette graut es aus, `ShellController.RunAction`). Nur Strg+F meldet jetzt den Grund (`ShellActions.ToldWhenPressed`), und nur mit einem Tab – ohne Tab und auf anderen Seiten bleibt es still. Im Tab-Fenster (Satellit, WP-115) meldet es dasselbe (`SatelliteActions`, Entscheidung des Nutzers im Review, s. u.).
- **Umbruch und Abstand:** Der Viewer bricht lange Zeilen um wie vorher `SqlCode` (`pre-wrap`) und hat oben und unten 8 px Innenabstand; ohne Umbruch fehlte im DDL-Vorschlag das Ende langer Kommentare und CHECKs, ein Einzeiler (View-Definition) war 20 px hoch.

## Gebaut
- UI: `SqlViewer` (`Components/Sql`), `CopyButton` (`Components/Common`, aus `SqlCode` herausgelöst); `MonacoEditor.FitHeight`, `ReplaceTextAsync`; `monaco.js` `fitHeight`, `replaceText`, Abstand und Rand für `fitHeight`; `DdlView.FindAsync`, `TabView` leitet `FindColumn` im Modus DDL weiter; `TableTab.Handles`/`PlSqlTab.Handles` je Ansicht; `ShellActions.ToldWhenPressed`, `ShellController.RunAction` meldet ihn; `DdlView` meldet Strg+F ohne lesbare DDL (Text `Ddl_NothingToFind` en/de, Review); `SchemaDdlDialog`, `ViewDefinitionDialog` mit `SqlViewer`; Text `Monaco_ReadOnlySql` en/de; CSS `.sql-viewer*`, Layout der DDL-Ansicht über `.structure:has(> .ddl-section)`.
- Tests: `ShellActionsTests.Find_only_in_the_views_that_have_something_to_find` (alle Modi einer Tabelle, alle Ansichten einer PL/SQL-Einheit), `ShellControllerTests.Find_where_nothing_is_found_says_so_other_keys_stay_silent`, bUnit `DdlViewTests`, `SqlViewerTests` (Review); Gegenprobe je Fix.
- Regeln: `ui-monaco.md` (Monacos Suche zeigt Treffer nur durch Scrollen im Editor, Mausrad, `ReplaceTextAsync`), `ui.md` (`SqlViewer` neben `SqlCode`), `ui-state.md` (Hinweis aus dem Tab-Fenster in beiden Fenstern).

## Prüfung
E2E in einer Testinstanz gegen einen eigenen Container (zwei Schemata, eines mit geänderter View und fehlender Spalte), Tasten per CDP (Stufe 2). Eingeschleuste Windows-Eingaben filterte der Rechner (`Test-InjectedInput.ps1`), Klicks liefen als DOM-Events – Maus spielt hier keine eigene Rolle.
- Gefunden und behoben: Strg+F in „Constraints“ blieb still – nicht `Handles`, sondern `RunAction` schweigt bei jedem Kürzel, das nicht geht (Hinweis jetzt nur für Strg+F, s. o.); im DDL-Vorschlag fehlte ohne Umbruch das Ende langer Zeilen; Einzeiler der View-Definition gedrängt.
- Esc im Dialog nach einer Suche: das erste schließt die Suchleiste, das zweite hebt die Markierung des Treffers auf, erst das dritte schließt den Dialog – Monacos eigenes Verhalten, wie die Regel zu Esc es beschreibt.
- Nicht geprüft: helles Theme, der Kopierknopf (CDP-Klicks sind keine Nutzergeste, die Zwischenablage verweigert; Code unverändert aus `SqlCode`), echte Tastatur.

## Fragen an den Nutzer
- Sollen die GRANT-Statements unter der DDL in denselben Editor (eine Suche über beides) oder eigene Editoren bekommen? – Nein, eigener Block wie bisher; „DDL samt Grants kopieren“ in den Backlog (Entscheidung des Nutzers, 2026-12-11).
- Strg+F in einem Dialog, solange der Fokus nicht im Editor steht: die Suche des ersten Editors öffnen? – Ja (Entscheidung des Nutzers, 2026-12-11), Nachtrag unten.

## Nachtrag: Strg+F im Dialog (2026-12-11)
- `shortcuts.js findInDialog`: Strg+F mit offenem Dialog, Fokus nicht in dessen Editor → der vorderste sichtbare `.modal` mit einem `.monaco-host` bekommt die Suche seines ersten Editors (`monaco.js find`, per `import('./monaco.js')` dieselbe Modulinstanz wie die der Komponenten). Ohne Editor im vordersten Dialog läuft die Taste wie bisher. Betroffen: DDL-Vorschlag, View-Definitionen, LOB-Editor; keiner davon belegt Strg+F selbst.
- E2E (Fokus auf dem Dialog, nicht im Editor; Tasten per CDP): DDL-Vorschlag – Suche offen mit Fokus im Feld, „VERTRAG“ 1 von 14, dreimal Esc schließt; View-Definition mit zwei Editoren – die Suche öffnet im ersten; LOB-Dialog mit Text – „Lager“ 1 von 1, Schließen ohne Rückfrage (Suchen zählt nicht als Bearbeiten); LOB-Dialog mit NULL (kein Editor) – nichts passiert; Strg+F im DDL-Tab ohne Dialog wie vorher. Log ohne neue Warnung.

## Nachtrag: Code-Review (2026-12-11)
Eigener Reviewer-Agent über den Branch, danach zweiter Durchgang über die Fix-Commits. Entscheidung des Nutzers: „Alle beheben“.
1. M – Mausrad über einem `SqlViewer` erreichte die Seite bzw. den Dialog darunter nie (Monacos Standard `alwaysConsumeMouseWheel`): behoben, `scrollbar.alwaysConsumeMouseWheel: false` für `fitHeight`. Im E2E per CDP: neuer Editor live `true`, der Viewer `false`; an beiden Enden geht das Rad jetzt durch, dazwischen scrollt der Editor. Regel in `ui-monaco.md`.
2. K (Verdacht) – ausgeblendet breche der Viewer die DDL je Zeichen um (Monaco misst 5 px): nicht nachgestellt – beim Wechsel in einen anderen Modus (bis 3 s gewartet) und in einen anderen Tab blieb der Host bei 1818 px (`clientWidth` 0), danach unverändert. Nichts geändert.
3. K – Strg+F in der DDL-Ansicht blieb still, wenn GET_DDL scheiterte (ORA-31603): behoben, Hinweis „Keine DDL zum Durchsuchen – sie ließ sich nicht lesen.“; beim Laden weiter nichts (die Ansicht sagt „lädt“). Test `DdlViewTests`.
4. K – `docs/architecture.md` (Absatz zu `Unavailable`, Zeile Strg+F) nachgezogen.
5. K – eigene Bauvorgabe in `ui-monaco.md` stand als gesetzt: als „Vorschlag (nicht bestätigt)“ markiert, die Falle bleibt.
6. K – kein Test für den Textwechsel des Viewers: `SqlViewerTests` (neuer Text nach und während des Anlegens), Gegenprobe je Weg.
7. K (zweiter Durchgang) – im Tab-Fenster blieb Strg+F ohne Suche still, der DDL-Hinweis kam dagegen (in beiden Fenstern): Entscheidung des Nutzers „Dort auch melden“ – `SatelliteActions` meldet „Nicht in diesem Tab“ wie das Fenster der Verbindung; der Hinweis erscheint dort und im Fenster der Verbindung (Satelliten zeigen die Hinweise ihres Verbindungsfensters). Test `TabSatelliteTests.Find_in_a_tab_s_window_searches_or_says_there_is_nothing_to_find`, Gegenprobe gemacht.

## Weitere Stellen im Code
Aus dem Index übernommen: `ferretsharp.css`.
