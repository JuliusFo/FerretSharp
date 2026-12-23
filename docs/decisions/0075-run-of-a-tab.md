# ADR 0075: Ein Lauf gehört dem Tab und hält fest, womit er begann

- Status: akzeptiert (Einzelheiten unter „Vorschlag“ nicht bestätigt)
- Datum: 2026-12-23
- Paket: R17 (`docs/work-packages/r17-review-sql-run.md`), aus dem Tiefen-Review `docs/reviews/review-3.83.0-sql-run.md`

## Kontext

Ein Lauf in SQL-Editor und LINQ-Konsole besteht aus mehreren Schritten mit Wartezeiten: Text holen, Spaltentypen lesen, fragen, vor DDL zurückrollen, Statements ausführen, Schema neu lesen. Den Stand hielten einzelne Felder der Ansicht (`_starting`, `_running`, `_columns`, `_confirm`, `_stopAfterRollback`, je eigene Abbruch-Token), die Werte der Variablen las jeder Schritt neu aus dem Tab. Daraus kamen Befunde wie: Das DDL lief nach dem Schließen des Tabs trotzdem, ein Start aus einer Zelle auf einem belegten Tab zeigte neue Werte über alten Zeilen, ein während des Wartens geänderter Wert wurde geschrieben.

## Entscheidung

### Entschieden (Nutzer, 2026-12-23, „Vorschläge übernehmen“)

- **Der Tab hält seinen Lauf** (`SqlTab.Runs`, `LinqTab.Runs`: `RunSlot`). Damit ist A22 aus dem Struktur-Review 3.76.0 erledigt; die Abbildung des Ergebnisses (`SqlRunOutcome.Apply`) bleibt in der Ansicht, dort lag kein Befund.
- **Frei nach dem letzten Statement:** Das Neulesen des Schemas nach DDL gehört nicht mehr zum Lauf.
- **Start aus einer Zelle bei belegtem Tab:** ein neuer, nicht verbundener Tab.

### Vorschlag (nicht bestätigt) – so gebaut

- **Ein Token für den ganzen Lauf** (`TabRun`), vom Klick bis zum letzten Statement. „Abbrechen“ bricht es ab; Schließen des Tabs (`StopWork`) und Abbau der Ansicht geben den Platz zusätzlich sofort frei (`Abandon`).
- **Ein festgehaltener Start** (`SqlStart`): Text, Auswahl, Variablen und ihre Herkunft. Typen, Bindung, Kopfzeile und Verlauf nehmen nur ihn.
- **Der Stand der Ergebniszeilen** steht in `ResultRows`, wie `LoadedRows` bei Tabellen (ADR 0074). Eine gemeinsame Klasse lohnt nicht: Eine Tabelle zählt, lädt an Ort und Stelle neu und liest gescheiterte Blöcke nach, ein Ergebnis kennt eine schon gelesene erste Seite, Sortieren im Speicher und gehaltene Zeilen.

## Verworfen

- **Das Variablenfeld während eines Laufs sperren:** Man bereitet den nächsten Start vor, während der erste läuft.
- **Den Tab beim Schließen fragen lassen, ob das DDL noch laufen soll:** „Abbrechen“ im selben Moment verhindert es ohne Frage; Schließen soll nicht mehr tun.

## Folgen

- Ein neuer Schritt eines Laufs nimmt `TabRun.Token` und `SqlStart`, nie den Tab oder ein eigenes Token.
- Ein neuer Weg, der einen Tab startet oder umbaut, fragt `Runs.IsBusy`.
