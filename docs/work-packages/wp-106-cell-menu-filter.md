# WP-106 Filtern aus dem Zellmenü → Release 3.82.0

Branch `wp/106-cell-menu-filter`. Aus der UX-Ideensammlung vom 2026-12-06. Vorher ging „nach diesem Wert filtern“ nur im Spalten-Inspektor (`ColumnInspection.FilterOf`, WP-92); in DBeaver und TablePlus ist es der häufigste Griff im Zellmenü.

## Planung und Entscheidungen des Nutzers (2026-12-17)
- Plan wie in der Roadmap vorgeschlagen, mit eigener Gruppe „Filtern“ oben im Zellmenü.
- **„≠ dieser Wert“ und NULL:** keine Entscheidung nötig – das „≠“ der Filterleiste nimmt NULL-Zeilen schon mit (`NotEqualsIncludingNull`, WP-50), das Menü nutzt dieselbe Zeile.
- **Shift:** Shift+Klick hängt an die Zeile, die das Zellmenü zuletzt hinzugefügt hat, solange sie unverändert in der Leiste steht – in ihre ODER-Gruppe, oder beide in eine neue. Eine getippte Zeile wird nie in eine Gruppe gezogen; ohne solche Zeile entsteht eine ODER-Gruppe nur mit der neuen, die der nächste Shift-Klick füllt. (Vorschlag von Claude, vom Nutzer bestätigt; erste Fassung „letzte Zeile ohne Gruppe“ verworfen, weil sie getippte Zeilen still umdeuten konnte.)
- **Sofort anwenden:** wie „Anwenden“ – auch schon getippte, noch nicht angewendete Zeilen gelten mit; eine ungültige zeigt ihren Fehler, und nichts wird gelesen. (Vorschlag von Claude, vom Nutzer bestätigt; verworfen: sperren, solange die Leiste ungespeicherte Änderungen hat, oder nur die neue Zeile anwenden.)
- **SQL-Ergebnis mit bekannter Herkunft** (gefilterter Tabellen-Tab): später, im Backlog.
- **Nach dem Code-Review** (Entscheidung des Nutzers „Alle, mit deinen Empfehlungen“): „≠“ und „ist nicht NULL“ ignorieren Shift und hängen immer per UND an (in einer ODER-Gruppe ließen sie jede Zeile durch); markierte Werte mit NULL darunter ergeben IN-Liste bzw. „=“ und „ist NULL“ in einer ODER-Gruppe – der Filter zeigt genau die markierten Werte.

## Gebaut
- **`CellFilters`** (UI State, rein): `Of`/`Refusal` – `IS NULL` oder `=` mit dem Text aus `FkNavigation.FilterValue`, nichts für einen ausstehenden Wert, einen nicht genau vergleichbaren Typ (wie der Inspektor) und neu für einen Wert mit Leerzeichen am Rand: Die Filterleiste kürzt den Wert einer Zeile (`FilterRow.ToCondition`), die Zeile suchte einen anderen. Der Inspektor nutzt dieselbe Regel und bietet solche Werte nicht mehr an. `Opposite` (≠, ist nicht NULL). `InList` für markierte Zellen: in der markierten Reihenfolge, jeder Wert einmal, ein Wert als „=“, nur NULL als „ist NULL“; NULL neben Werten als „ist NULL“ dazu, für eine ODER-Gruppe. `ColumnRefusal` sperrt „In den markierten Werten“ für eine Spalte ohne genauen Text vor dem Lesen, `Narrows` sagt, welche Zeilen Shift in eine ODER-Gruppe nimmt, `Accepts` prüft nach dem Lesen, ob der Tab noch nach Zeilen filtert. Abgelehnt mit Hinweis: ein ausstehender Wert, mehr als 1000 Werte (`FkNavigation.MaxValues`), ein Wert mit `;` (die Leiste trennte ihn).
- **`MarkedAsync`**: liest die markierten Zeilen wie das Kopieren (`CellCopies.RangeRowsAsync`, aus `CopyAsync` herausgezogen: geladene sofort, Lücken im Hintergrund mit Anker, Zahl und „Abbrechen“ in der Statusleiste), aber die Zeilen **wie die Datenbank sie hat** (`Blocks.At` statt `Shown`); den Stand jedes Werts fragt sie den Tracker – auch für gelesene Zeilen.
- **`TableTab.AddCellFilter`** mit der Shift-Regel; die zuletzt hinzugefügte Zeile nur im Speicher, nicht gespeichert.
- **`CellFilterMenuItems`** (wie `MarkedCellsMenuItems`): die Gruppe im Zellmenü, Wert wie angezeigt (Enum mit Namen, auf 40 Zeichen gekürzt), gesperrte Einträge mit Grund. `MenuEntry.OnPick` reicht mit, ob Shift gedrückt war.
- **`GridContextMenu.OnFilter`**: die Gruppe nur mit Empfänger und wenn `CellFilters.Offered` (kein SQL-Modus, keine Zeitreise, kein LOB). `TabView` fügt hinzu und wendet an; `DetailPaneView` in die eigene Leiste des Bereichs, die dafür aufklappt.
- „In den markierten Werten“ nur für einen Bereich in einer Spalte, nicht für ganze Spalten (alle Werte filtern nichts) und nicht im SQL-Ergebnis (`MarksMenu.FilterRows` null).

## E2E (2026-12-17)
- Gefunden: Der Hinweis zu NULL in markierten Werten riet zu „ist NULL“ mit Shift+Klick – nach dem Filtern ist keine NULL-Zelle mehr zu sehen. Seit dem Code-Review kommt NULL als „ist NULL“ mit, der Hinweis entfällt.
- Shift+Enter in der Tastaturnavigation des Menüs nur per CDP-Taste geprüft (keine echte Tastatur); Klicks und Shift+Klicks mit echter Maus.
- Nicht geprüft: Beschriftung eines Enum-Werts mit Namen (die Beispiel-DB lief ohne C#-Modell); die Beschriftung ist der Text, den das Grid zeigt.

## Nachtrag: Code-Review (2026-12-17)
Entscheidung des Nutzers: „Alle, mit deinen Empfehlungen“ – ≠ und „ist nicht NULL“ ignorieren Shift; NULL unter markierten Werten als „ist NULL“ mit in eine ODER-Gruppe (statt Hinweis).
1. (M) Shift+„≠ A“, dann Shift+„≠ B“ ergab `(≠ A) ODER (≠ B)` – jede Zeile. Behoben: ≠ und „ist nicht NULL“ hängen immer per UND an, Shift zieht sie nie in eine Gruppe (`CellFilters.Narrows`); Tooltip ohne Shift-Hinweis.
2. (K) „In den markierten Werten“ las bei BINARY_DOUBLE, INTERVAL, TIMESTAMP(9) … erst über das VPN, dann kam „nicht vergleichbar“. Behoben: an der Spalte gesperrt (`CellFilters.ColumnRefusal`; Zahlen wie `ReadValue` über `OracleTypes.IsDecimalNumber`). Zweiter Durchgang: TIMESTAMP(8/9) war zuerst offen gelassen, mit falscher Begründung – auch eine Schlüsselspalte liest ihre Zellen als `DateTime`, nur der `RowKey` hält die Nanosekunden; jetzt gesperrt.
3. (K) Wechsel zur SQL-Bedingung während des Nachlesens: Die Zeile landete in der verborgenen Leiste. Behoben: `CellFilters.Accepts` nach dem Lesen, sonst Hinweis (Tab) bzw. nichts (Detailbereich).
4. (K) Shift hängte an eine abgeschaltete ODER-Gruppe und zog eine von Hand herausgenommene Zeile zurück. Behoben: nur eingeschaltete Gruppen; „unverändert“ prüft auch die Gruppe.
5. (K) Hinweis „Filterliste“ auch bei nur einem Wert neben NULL: mit 2. der Entscheidung entfallen – NULL kommt als „ist NULL“ mit, Hinweis und Text `CellFilter_NullLeftOut` gestrichen.
6. (K) „=“/„≠“ fest im Markup: jetzt `OperatorLabels.Label`, wie die Filterleiste.
7. (K) Regel `ui-grid.md`, `architecture.md` (Aufbau des Zellmenüs) und `features.md` nachgezogen.
- Verworfen: Statusleiste nennt den Oracle-Namen der Spalte statt „n × 1 Zellen“ – wie das Kopieren der Werte einer Spalte; der Name sagt, wonach gefiltert wird.
- Vorher schon da (Backlog): Ein neuer Filter während des Nachlesens markierter Zeilen liest unter dem neuen Filter weiter (Kopieren ebenso); meist greift die Ankerprüfung.

## Weitere Stellen im Code
Aus dem Index übernommen: `FerretGrid`, `DetailPaneView.FilterByCellAsync`.
