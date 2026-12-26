# Klein: „Kein Index“ an weiteren Stellen, „Index anlegen“, zu viele Zellen ohne Lesen

Branch `feat/index-hints-and-copy-limit`, 2026-12-26. Zwei kleine Themen aus `docs/roadmap.md`, entschieden vom Nutzer am 2026-11-12: Nachtrag zu `small-usage-filter-without-index.md` (WP-40) und zu WP-58.

## Entscheidungen des Nutzers (2026-11-12)
- Die Spalten-Ansicht markiert gefilterte Spalten ohne Index wie „ungenutzt“, der Hinweis des Designers nennt sie, und der Hinweis bekommt einen Knopf „Index anlegen“, der einen Entwurf in der Index-Ansicht öffnet wie bei Fremdschlüsseln ohne Index.
- Ctrl+C auf markierte ganze Spalten: Ist die Zeilenzahl bekannt und Zeilen × Spalten über 100 000, wird nicht gelesen, sondern sofort gemeldet, mit einem Knopf zum Export. Bei unbekannter Zeilenzahl bleibt es wie vorher.

## In der Umsetzung entschieden (Vorschläge, nicht bestätigt)
**„Kein Index“**
- **Ein Knopf je Spalte**, neben ihrem Namen im Hinweis von „Verwendung“ – jeder Entwurf hat genau diese Spalte, weitere kommen in der Index-Ansicht dazu. Ein Knopf für alle zusammen hätte einen mehrspaltigen Index vorgeschlagen, der nur für die erste Spalte hilft. Keinen Knopf hat eine Spalte, auf die Oracle keinen Index anlegt (CLOB, JSON …).
- **Ein offener Entwurf bleibt:** Ist in der Index-Ansicht schon ein Entwurf offen, der mit einer anderen Spalte beginnt, wird er nicht ersetzt (er ist von „Verwendung“ aus nicht zu sehen); die Ansicht öffnet sich, eine Meldung sagt es. Beginnt er mit dieser Spalte, wird er nur gezeigt. Der Knopf beim Fremdschlüssel ersetzt weiterhin: Dort steht der Entwurf daneben.
- **Der Designer** zeigt den Hinweis über den Spalten, ohne Knopf. Es ist ein Zustand der Tabelle, keine Folge des Entwurfs: Er zählt deshalb nicht als Warnung im Kopf und steht nicht in der Bestätigung. Die Hinweise beim Löschen und Umbenennen (`DropNotes`) bleiben, wie sie sind – dass eine Spalte keinen Index hat, sagt dort nichts. Eine Spalte, die der Entwurf löscht, nennt er nicht. Die Indizes liest der Designer ohnehin für seinen Plan.
- **Indizes lesen:** Die Spalten-Ansicht und „Verwendung“ teilen sich ein Lesen je Tab und `Version` (`CodeUsageIndexes`), unter den Bedingungen von bisher: Ansicht sichtbar, Code filtert nach einer Spalte, keine View. Neu ist, dass schon das Öffnen von „Spalten“ die drei Abfragen auslöst. Ein Lesefehler steht wie in „Verwendung“ über der Tabelle, markiert wird dann nichts.
- **Nur lesende Verbindungen und Prod:** wie bisher in der Index-Ansicht – der Entwurf lässt sich immer öffnen, das Ausführen sperrt bzw. bestätigt `DdlDraftPanel`. Ohne verknüpftes C#-Projekt erscheint nichts Neues.

**Zu viele Zellen**
- **Zwei Links statt eines Knopfs:** „Als CSV speichern …“ und „Als Excel-Datei speichern …“ unter der Meldung (`NoticeLink`, wie bei WP-104). Der Export hat keinen eigenen Dialog, in dem sich das Format wählen ließe; ein einzelner Knopf hätte es festgelegt. Sie tun dasselbe wie „Alle“ im Export des Zellmenüs, also alle gezeigten Spalten, nicht nur die markierten. Im Meldungsverlauf bleiben sie bedienbar, solange der Workspace offen ist.
- **Die IN-Liste ist ausgenommen:** Sie nimmt jeden Wert einmal, und viele Zeilen können wenige Werte haben (150 000 Zeilen, 71 Werte). „Als Tabelle“ und „Als Markdown“ gehen denselben Weg wie Ctrl+C und lesen auch nicht mehr.
- **Meldungen mit einem Link** stehen 12 statt 5 Sekunden, wie die mit Warnungen (`Notice.ShownFor`).
- Der Text ist der bestehende (`Marks_TooMany`). Er steht auch nach einem Lesen mit unbekannter Zeilenzahl, dort weiter ohne Links.

## Gebaut
- Core: `IndexDesign.ForColumn`.
- UI: `CodeUsageIndexes` (aus `UsageView` herausgelöst), `UnindexedColumnsNote` („Verwendung“ und Designer), Markierung in `ColumnsView`, `TableTab.WantIndex`/`IndexWanted`, das die `IndexesView` nach dem Laden nimmt. `MarkedCells.ExportLinks`, `ExportActions.AllRowsLinks`; das Speichern aller Zeilen ist aus `ExportMatrix` nach `ExportActions` gezogen. `NoticeLink.Open` liefert jetzt eine `Task`, die der Klick abwartet.
- Tests: `IndexDesignTests`, `UnindexedColumnsTests` (im ganzen Tab: Markierung, ein Lesen für beide Ansichten, Lesefehler, ohne Projekt/Filter/View kein Lesen, Entwurf, offener Entwurf, Designer), `CellCopiesTests`, `FerretGridReadTests` (Link schreibt die Datei), `ResultPaneTests`. Gegenprobe: jedes Verhalten einmal zurückgenommen, die Tests scheiterten.

## Nicht geprüft
- Die laufende App: Markierung und Hinweis im Designer (hell, dunkel, schmal), der Weg von „Verwendung“ in die Index-Ansicht mit echter Datenbank, Meldung und Speichern-Dialog.

## Fragen an den Nutzer
- Sind die zwei Links (CSV, Excel) recht, und sollen sie nur die markierten Spalten schreiben statt aller gezeigten?
- „Spaltenwerte kopieren“ im Kopfmenü (WP-57, eine Spalte ohne Markierung) liest über der Grenze weiter bis 100 000 und meldet dann „nichts kopiert“. Soll es ebenso sofort melden? Die Entscheidung nennt nur markierte Spalten.
- Soll der Hinweis auch im Designer einen Knopf „Index anlegen“ bekommen? Er würde den Entwurf des Designers verlassen (der bleibt im Tab).
