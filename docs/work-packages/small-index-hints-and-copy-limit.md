# Klein: „Kein Index“ an weiteren Stellen, „Index anlegen“, zu viele Zellen ohne Lesen → Release 3.85.0

Branch `feat/index-hints-and-copy-limit`, 2026-12-26. Zwei kleine Themen aus `docs/roadmap.md`, entschieden vom Nutzer am 2026-11-12: Nachtrag zu `small-usage-filter-without-index.md` (WP-40) und zu WP-58.

## Entscheidungen des Nutzers (2026-11-12)
- Die Spalten-Ansicht markiert gefilterte Spalten ohne Index wie „ungenutzt“, der Hinweis des Designers nennt sie, und der Hinweis bekommt einen Knopf „Index anlegen“, der einen Entwurf in der Index-Ansicht öffnet wie bei Fremdschlüsseln ohne Index.
- Ctrl+C auf markierte ganze Spalten: Ist die Zeilenzahl bekannt und Zeilen × Spalten über 100 000, wird nicht gelesen, sondern sofort gemeldet, mit einem Knopf zum Export. Bei unbekannter Zeilenzahl bleibt es wie vorher.

## In der Umsetzung entschieden (Vorschläge, nicht bestätigt)
**„Kein Index“**
- **Ein Knopf je Spalte**, neben ihrem Namen im Hinweis von „Verwendung“ – jeder Entwurf hat genau diese Spalte, weitere kommen in der Index-Ansicht dazu. Ein Knopf für alle zusammen hätte einen mehrspaltigen Index vorgeschlagen, der nur für die erste Spalte hilft. Keinen Knopf hat eine Spalte, auf die Oracle keinen Index anlegt (CLOB, JSON …).
- **Ein offener Entwurf bleibt:** Ist in der Index-Ansicht schon ein Entwurf offen, der mit einer anderen Spalte beginnt, wird er nicht ersetzt (er ist von „Verwendung“ aus nicht zu sehen); die Ansicht öffnet sich, eine Meldung sagt es. Beginnt er mit dieser Spalte, wird er nur gezeigt. Hat er noch keine Spalte, bekommt er sie; Name, UNIQUE und Tablespace bleiben. Der Knopf beim Fremdschlüssel ersetzt weiterhin: Dort steht der Entwurf daneben.
- **Der Designer** zeigt den Hinweis über den Spalten, ohne Knopf. Es ist ein Zustand der Tabelle, keine Folge des Entwurfs: Er zählt deshalb nicht als Warnung im Kopf und steht nicht in der Bestätigung. Die Hinweise beim Löschen und Umbenennen (`DropNotes`) bleiben, wie sie sind – dass eine Spalte keinen Index hat, sagt dort nichts. Eine Spalte, die der Entwurf löscht, nennt er nicht. Die Indizes liest der Designer ohnehin für seinen Plan.
- **Indizes lesen:** Die Spalten-Ansicht und „Verwendung“ teilen sich ein Lesen je Tab und `Version` (`CodeUsageIndexes`), unter den Bedingungen von bisher: Ansicht sichtbar, Code filtert nach einer Spalte, keine View. Neu ist, dass schon das Öffnen von „Spalten“ die drei Abfragen auslöst. Ein Lesefehler steht wie in „Verwendung“ über der Tabelle, markiert wird dann nichts.
- **Nur lesende Verbindungen und Prod:** wie bisher in der Index-Ansicht – der Entwurf lässt sich immer öffnen, das Ausführen sperrt bzw. bestätigt `DdlDraftPanel`. Ohne verknüpftes C#-Projekt erscheint nichts Neues.

**Zu viele Zellen**
- **Zwei Links statt eines Knopfs:** „Als CSV speichern …“ und „Als Excel-Datei speichern …“ unter der Meldung (`NoticeLink`, wie bei WP-104). Der Export hat keinen eigenen Dialog, in dem sich das Format wählen ließe; ein einzelner Knopf hätte es festgelegt. Sie tun dasselbe wie „Alle“ im Export des Zellmenüs, also alle gezeigten Spalten, nicht nur die markierten. Im Meldungsverlauf bleiben sie bedienbar, solange Verbindung und Workspace offen sind, in denen sie entstanden; nach einem neuen Verbinden nicht mehr.
- **Die IN-Liste ist ausgenommen:** Sie nimmt jeden Wert einmal, und viele Zeilen können wenige Werte haben (150 000 Zeilen, 71 Werte). „Als Tabelle“ und „Als Markdown“ gehen denselben Weg wie Ctrl+C und lesen auch nicht mehr.
- **Meldungen mit einem Link** stehen 12 statt 5 Sekunden, wie die mit Warnungen (`Notice.ShownFor`).
- Der Text nennt die Tabelle oder das Ergebnis (`Marks_ColumnsTooMany`). Nach einem Lesen mit unbekannter Zeilenzahl steht der bisherige (`Marks_TooMany`), weiter ohne Links.

## Gebaut
- Core: `IndexDesign.ForColumn`.
- UI: `CodeUsageIndexes` (aus `UsageView` herausgelöst), `UnindexedColumnsNote` („Verwendung“ und Designer), Markierung in `ColumnsView`, `TableTab.WantIndex`/`IndexWanted`, das die `IndexesView` nach dem Laden nimmt. `MarkedCells.Export` (`MarksExport`), `ExportActions.AllRowsLinks`; das Speichern aller Zeilen ist aus `ExportMatrix` nach `ExportActions` gezogen. `NoticeLink.Open` liefert jetzt eine `Task`, die der Klick abwartet.
- Tests: `IndexDesignTests`, `UnindexedColumnsTests` (im ganzen Tab: Markierung, ein Lesen für beide Ansichten, Lesefehler, ohne Projekt/Filter/View kein Lesen, Entwurf, offener Entwurf, Designer), `CellCopiesTests`, `FerretGridReadTests` (Link schreibt die Datei), `ResultPaneTests`. Gegenprobe: jedes Verhalten einmal zurückgenommen, die Tests scheiterten.

## E2E (2026-12-26)
In der laufenden App geprüft vom Koordinator des Laufs, am Stand `458429c1` (vor den Korrekturen des Code-Reviews), mit der Beispiel-Solution und Oracle 23:
- KUNDEN: NAME und GESPERRT sind in der Spalten-Ansicht und in „Verwendung“ markiert.
- „Index anlegen“ öffnet den Entwurf `IX_KUNDEN_NAME`. Nach dem Ausführen ist die Markierung an NAME weg, ohne F5; der Hinweis des Designers nennt die verbliebene Spalte.
- Ctrl+C auf eine ganze Spalte mit 150.000 gezählten Zeilen: Die Meldung kommt nach etwa 0,1 s, mit beiden Links. Ist die Zahl unbekannt, bleibt es wie vorher.

Nicht geprüft: der Klick auf die Links, das helle Theme.

## Nachtrag: Code-Review (2026-12-26)
Unabhängiger Reviewer über den Branch: kein S, 2× M, 5× K. Alle behoben; bis auf 7 hat jeder einen Test, der ohne den Fix scheitert. In der App sind die Korrekturen nicht geprüft.

**Zweiter Durchgang** (derselbe Reviewer, `458429c1..5254ca2f`): 1 bis 7 sind weg, 1× M durch die Korrektur zu 2 neu, 1× K.
- **8, M, behoben:** War nur der Workspace geschlossen, blieb der Link bedienbar und meldete nach der Dateiauswahl „abgebrochen“. Test vorhanden; diese Korrektur hat niemand unabhängig geprüft.
- **9, K, offen:** Öffnet der Entwurf während des Neulesens und bringt das Lesen einen Index desselben Namens, bleibt der Vorschlag stehen. Das Formular sagt, dass es den Namen schon gibt.

- **1, M:** Wurden die Indizes gerade neu gelesen (F5, nach `CREATE INDEX`, langsames VPN), war nach „Index anlegen“ bis zum Ende nichts zu sehen, und ein inzwischen begonnener Entwurf wurde ohne Hinweis ersetzt. Der Entwurf öffnet jetzt sofort aus den Indizes, die schon da sind, und beim Einlösen wird noch einmal geprüft, ob ein anderer offen ist.
- **2, M:** Nach Trennen und neuem Verbinden war der Link im Meldungsverlauf wieder verfügbar (gleiche Workspace-ID), las aber über die geschlossenen Sessions und endete nach der Dateiauswahl mit „Export abgebrochen“. Er hängt jetzt an der Verbindung, in der er entstand (`ConnectionHub.OwnerOf`).
- **3, K:** Der Toast fragte nicht, ob das Ziel eines Links noch da ist. Toast und Verlauf zeichnen Links jetzt über `NoticeLinks`.
- **4, K:** Die Meldung nannte keine Tabelle. Zwei Tabellen wurden im Verlauf ein Eintrag, mit den Links der letzten. Offen bleibt: Zwei Tabs derselben Tabelle ergeben weiter einen Eintrag.
- **5, K:** Aus einem zweiten Fenster angestoßen, meldete der Export Ergebnis und Fehler dort, auch wenn es zu war oder die Verbindung umgezogen. `ExportActions` fragt jetzt bei jeder Meldung, in welchem Fenster die Verbindung ist. Das gilt auch für die Exporte der Menüs, dort war es schon vorher so.
- **6, K:** Ein Entwurf ohne Spalten, aber mit getipptem Namen, UNIQUE oder Tablespace wurde ersetzt. Er bleibt und bekommt die Spalte.
- **7, K:** Links in Meldungen standen alle in Festbreitenschrift. Das gilt jetzt nur noch für die, die eine Tabelle nennen (`NoticeLink.NamesTable`).

## Fragen an den Nutzer
- Sind die zwei Links (CSV, Excel) recht, und sollen sie nur die markierten Spalten schreiben statt aller gezeigten?
- „Spaltenwerte kopieren“ im Kopfmenü (WP-57, eine Spalte ohne Markierung) liest über der Grenze weiter bis 100 000 und meldet dann „nichts kopiert“. Soll es ebenso sofort melden? Die Entscheidung nennt nur markierte Spalten.
- Soll der Hinweis auch im Designer einen Knopf „Index anlegen“ bekommen? Er würde den Entwurf des Designers verlassen (der bleibt im Tab).
