# R16 Fehler, Struktur, Tests und Doku nach dem Tiefen-Review des Lesewegs → Release 3.84.0
Teil A bis D des Tiefen-Reviews (`docs/reviews/review-3.83.0-read-path.md`) in **einem** Paket (Entscheidung 1 des Nutzers, 2026-12-23: „Vorschläge übernehmen“). Branch `wp/r16-review-read-path` mit dem Review vorne, 2026-12-23. Gebaut in einer Session ohne weitere Agenten. Begründung zum Ladestand: ADR 0074.

## Teil A – Fehler
Nachgestellt heißt: Der Test war vor dem Fix rot.

**Ladestand (A1, A2, A4–A7, A23–A25; B1)**
- `LoadedRows` (`TableTab.Loaded`) ersetzt `RowsLoaded`, `AllRowsLoaded`, `TotalCount`, `LastQueryTime`, `DataAsOf`, `SnapshotMoved`.
- **A1:** `gridBlocks.js` öffnet das Ende wieder, wenn ein voller Block es erreicht. Im echten Grid (AG Grid 36.2, Edge ohne Fenster): 10 → 1.010, 495 → 505, 800 → 1.300 vollständig.
- **A2:** Nach dem Leeren `setRowCount(1, false)`; ein leerer Block ohne vollen davor wird einmal gezählt. 150.000 gezählt, Filter 700: 2 statt 300 Abfragen, Fußzeile „700“.
- **A5:** `OnFailedShown`; im echten Grid genau eine Abfrage für den gescheiterten Block.
- **A6:** `PageSpec.NewSnapshot`. Im Ergebnis-Grid ist nur der Hinweis auf den Snapshot berichtigt.
- **A7:** `PageLoad.Superseded`. Bis der erste Block da ist, zeigt die Fußzeile keine Zahl.
- **A24** wie vorgeschlagen, ohne Test (das Fenster ließ sich nicht nachstellen).

**Werte (A10–A13, A17–A22; B2, B3)**
- **A11:** `ExactNumber` entscheidet für Lesen und Tippen. **Unterwegs gefunden:** `OracleDecimal.Parse` (ODP.NET 23.26) wirft bei 40 Stellen, also bei jedem `1/3` aus dem Grid; das traf auch Schlüssel mit so einem Wert. `OracleParameters.ToOracle` schreibt deshalb Oracles eigenes Format. Gemessen: 1/3, −100/3 und 38 Stellen werden wiedergefunden. Mehr als 20 Bytes Mantisse kann eine NUMBER nicht halten → abgelehnt.
- **A12:** `FilterRow` behält die Werte, aus denen sie entstand, bis der Nutzer Text oder Operator ändert.
- **A13:** `PastedList.Read` liefert Wert oder Grund. Auch Werte mit Leerzeichen am Rand aus einer IN-Liste werden abgelehnt.
- **A17:** `QueryBuilder.MaxFilterValues` = 10.000.
- **A18, B2:** Die Regel steht in `FkNavigation.FilterValue`. Sie gilt damit auch für Skript-Parameter und Datensatz-Diagramm.
- **A20, A21** wie vorgeschlagen.

**Views, Leerraum, Audit (A14–A16)**
- **A15:** `CellFormatter` zeigt Steuerzeichen, `cellText.js` und CSS die Leerzeichen am Rand; kopierter Text behält seine Leerzeichen, die Punkte zeichnet das Stylesheet.
- **A16:** nur für Views **ohne** Schlüssel. Hinter einem deklarierten Schlüssel nicht: Der Verlust ließ sich dort nicht nachstellen, und die längere Sortierung nähme Oracle den Index der Basistabelle.

**Bedienung (A3, A8, A9, A26–A28)**
- **A3:** `HeldPlaces` merkt sich, welche Zeilen beim Öffnen an ihren Plätzen standen; stehen dort andere, sagt es das Grid und ändert nichts. Statt der vorgeschlagenen Auflösung über den Schlüssel, weil eine Markierung auch nicht geladene Zeilen umfasst.
- **A8:** „Erneut versuchen“ und F5. **A9:** `CellCopies.RangeRowsAsync` auch zum Füllen.
- **A27:** `SqlRedaction.WithoutLiterals` maskiert Kommentare und gequotete Namen an der Stelle eines Werts; ein Name, der anderswo qualifiziert steht, bleibt.

## Teil C – Tests
- Neu: `LoadedRowsTests`, `FerretGridReadTests`, `TabViewReadTests`, `TypedFilterValueTests`, `FilterRowTests`, `ReadPathTests` (Integration), `gridBlocks.test.mjs`, `cellText.test.mjs`; Fälle in den vorhandenen Klassen.
- **C10:** `Every_reader_of_the_session_checks_its_text_first` liest den Quelltext.
- **C11:** beide wackeligen Tests entschärft. Ein eigener neuer Test hing unter Last (zwei Lesevorgänge tauschten die Plätze); er wartet jetzt auf den ersten.
- **C13** gestrichen; den Bruch fängt `Elsewhere_a_dot_stays_a_decimal_point` (Lauf V1 der Stichprobe).

### Gegenproben
79 Brüche: die 60, die im Review niemand bemerkte (soweit es die Stelle noch gibt), dazu neue an den neuen Stellen. Core.Tests und UI.Tests fangen **66**; zehn davon erst mit Tests, die nach dem ersten Lauf dazukamen (Nachlesen im neuen Snapshot, Zeilen hinter dem neuen Ende, „Wert setzen“ auf verschobene Zeilen, verknüpfter Tab, SQL-Anzeige bei ungültiger Zeile, Zeitreise, Sortierklick, geschriebene Zeile, Zählung vor dem Neuladen). Die übrigen 13:

| Bruch | Warum die Unit-Tests ihn nicht fangen |
|---|---|
| O2, O5, O6, O7, OP1, Q16 | Nur Oracle kann antworten: einzeln gegen Oracle 23 geprüft, fünf fängt Integration.Tests. **O7** (`AS OF` nach ORA-01555 wiederholt) fängt keiner, siehe `docs/backlog/grid.md` |
| N18, TF2, TV2 | Drei Stellen beenden eine alte Zählung, `LoadedRows.Version` verwirft sie ohnehin |
| FG1 | Ein verdrängter Block kehrt schon über `load.Superseded` zurück; `Loads.End` fängt nur den Fall, dass beides im selben Moment fertig wird |
| FG10 | Ob das Grid beim Beobachten den neuen Snapshot verlangt: kein Test (`WatchReadsTests` prüft nur den Weg selbst), siehe `docs/backlog/grid.md` |
| JS1, JS3 | `grid.js` am echten AG Grid, nur im Browser geprüft (Edge ohne Fenster, E2E) |

## Teil D
Wie vorgeschlagen. Offen gebliebenes steht in `docs/backlog/grid.md`.

## Prüfung
- `dotnet build -warnaserror` ohne Warnung; Core.Tests 4714, UI.Tests 2024, `node --test` 41, alle grün. Integration.Tests: 486, alle grün, keiner übersprungen.
- **E2E** (eigene Testinstanz, eigener Container, beide wieder entfernt; Log ohne Warnung und Fehler; Eingaben per CDP, nicht mit echter Maus):
  - 1.000 Zeilen per Skript in eine Tabelle mit 10: Der offene Tab zeigt 1.010 und scrollt bis ans Ende, nach dem Rollback wieder 10.
  - 30.000 Zeilen gezählt, dann auf 700 gefiltert, ans Ende: „700 Zeilen“ mit 2 Abfragen.
  - 46 Blöcke gescrollt, an den Anfang und zurück: Zellmenü und Zeilenzahl stimmen.
  - Leerraum: `·AB·`, `A→B`, zwei Leerzeichen bleiben zwei. `A;B` als Liste eingefügt wird mit Grund abgelehnt.
  - Nicht im E2E: Struktur erneut laden (A8), nur in Tests.

## Nachtrag: Code-Review (2026-12-23)
Neun Befunde, alle am Code bestätigt. Entscheidung des Nutzers: „Alle 9 beheben“. Jede Korrektur am Code einzeln zurückgenommen macht einen Test rot (elf Brüche); die Zeile in `grid.js` zu 7 hat keinen, nur ihr Signal aus .NET.

1. **S, behoben:** Neuladen, Scrollen, Abbruch oder Fehler: `OnFailedShown` beantwortete Blöcke, die AG Grid fallen ließ, mit den Werten von vor dem Rollback → `LoadedRows.IsCurrent`.
2. **M, behoben:** „Abbrechen“ überspringt nur noch, wenn der abgebrochene Block zum Neuladen gehört; Übersprungenes ist vergessen, sobald ein anderer Block gefragt wird.
3. **M, behoben:** Ein neues Ende vergisst auch gescheiterte Blöcke dahinter.
4. **M, behoben:** Prod-Log: `UPPER("Muster")` und `("Muster")` maskiert. Dabei gefunden: `BETWEEN UPPER("a") AND "b"` ließ `"b"` stehen.
5. **K, behoben:** Sortieren behält die gezählte Zahl und ein laufendes Zählen.
6. **K, behoben:** Eine Liste mit Funktionsaufruf oder fremdem Datumsformat und eine einzelne Zeile mit mehreren Spalten werden mit Grund abgelehnt.
7. **K, behoben:** Ein überholter Block gilt in `grid.js` nicht mehr als gescheitert (`GridPage.Dropped`).
8. **K, behoben:** Der LOB-Editor zeichnet die Zeile dort, wo sie jetzt steht.
9. **K, behoben:** Prod-Log-Regel in `CLAUDE.md` und `docs/architecture.md`, CHANGELOG zu kopiertem Text.

**Zweite Durchsicht** (derselbe Reviewer, nur die Korrekturen): alle neun erledigt, vier kleine Punkte. Entscheidung des Nutzers: „Ja, beheben“ zu N1, N3 und N4, N2 bleibt.
- **N1, behoben:** Das Prod-Log maskierte bei `INSERT` alle und bei `UPDATE` ab der zweiten die Spaltennamen; Spaltenliste und `SET`-Liste gelten jetzt als Namen.
- **N2, bleibt so:** Ein einzelner Wert mit echtem Tab wird als mehrere Spalten abgelehnt; von zwei Excel-Zellen ist er nicht zu unterscheiden.
- **N3, behoben:** veralteter Kommentar, `LoadedRows.IsFailed` entfernt.
- **N4, behoben, vorher schon da:** Der Primärschlüssel wurde geschrieben, während der LOB-Editor offen war: Der Text hing am alten Schlüssel → `KeyNow` wie im Formular. Nachgestellt am Tracker, nicht in der App.

**E2E dazu** (eigene Instanz und eigener Container, beide entfernt; View mit 1,5 s je Block; Log ohne Warnung):
- Alle Werte per Skript geändert, Rollback, während des Neuladens zu Zeile 10.100 gesprungen (AG Grid ließ drei wartende Blöcke fallen), abgebrochen, zurück: Die drei Blöcke werden gelesen und zeigen die Werte nach dem Rollback; die Meldung bleibt, bis alle gescheiterten nachgelesen sind.
- F5 zweimal während des Ladens: „Lädt …“ mit „Abbrechen“, danach die Zeilen ohne Fehler. Gezählt und sortiert: „Gesamt 30.000“ bleibt.
- `UPPER('a'), 'X'` und zwei Spalten in einer Zeile werden mit Grund abgelehnt, `'ALT', 'NEU'` wird zur Liste.

Schon vorher da, im Backlog (`docs/backlog/grid.md`): Kopieren aus fallen gelassenen Blöcken, `TO_DATE` ohne Format, Zellmenü bei Leerzeichen am Rand.
