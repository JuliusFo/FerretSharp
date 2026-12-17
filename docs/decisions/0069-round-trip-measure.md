# ADR 0069: Roundtrips je Aktion schätzen und im Log nennen

- Status: Vorschlag (nicht bestätigt) – der Nutzer hat den Plan freigegeben („Ja, so umsetzen“, 2026-12-16), nicht die Einzelheiten unten
- Datum: 2026-12-16
- Paket: WP-86 (`docs/work-packages/wp-86-vpn-roundtrips.md`)

## Kontext

Über das Kunden-VPN kostet jeder Roundtrip etwa 80 ms. Ob eine Aktion langsam ist, weil sie viele Roundtrips braucht, viele Zeilen liest oder hinter einem anderen Aufrufer auf die Session wartet, sagte bisher nichts; das Log hatte nur Dauern. WP-86 soll erst messen und dann die Roundtrips senken.

ODP.NET managed (23.26) zählt keine Roundtrips, die keiner abfragen kann. Das interne OpenTelemetry-Tracing (`OracleActivitySource.EnableDBRoundTripTracing`) ist nicht öffentlich. `RecordsAffected` eines Readers ist -1. Die Datenbank zählt sie (`V$MYSTAT`, Statistik `SQL*Net roundtrips to/from client`), aber das Abfragen kostet selbst einen Roundtrip und braucht ein Recht auf eine V$-View, das ein Entwicklerbenutzer meist nicht hat.

## Entscheidung (Vorschlag)

- **Eine Messklammer je Nutzeraktion** (`DbMeasure`, Core): Verbinden, Abgleich eines Schemas aus dem Cache, C#-Modell laden, Struktur einer Tabelle, Block eines Grids. Sie fließt über `AsyncLocal` mit der Arbeit der Aktion, auch in Arbeit, die sie startet, und in die Session eines anderen Aufrufers. Sie zählt Statements, geschätzte Roundtrips, gelesene Zeilen, geöffnete Sessions und die Wartezeit am Gate der Session. Eine verschachtelte Klammer zählt auch für die äußere. Was nach ihrem Ende ankommt, zählt nicht.
- **Roundtrips geschätzt statt gezählt** (`RoundTripEstimate`): Das Execute bringt die ersten Zeilen mit, die Hälfte eines Fetches und höchstens 20. Jeder weitere Fetch bringt `FetchSize / RowSize` Zeilen. Mit einer LONG-Spalte in der Zeile bringt das Execute keine Zeilen, und auch ein leeres Ergebnis kostet einen Fetch. Gemessen gegen `V$MYSTAT` (Oracle 23 Free), festgehalten in `RoundTripEstimateTests` und `RoundTripTests`. Die Schätzung ist keine Zählung: Oracle füllt einen Fetch nach den tatsächlichen Bytes. 500 Zeilen einer Tabelle mit 73 Spalten kosteten 35 Roundtrips, geschätzt waren 39. Das Log schreibt deshalb „~“.
- **Gezählt am Reader der Session** (`CountingReader`): Jeder Leseweg von `OracleSession` reicht diesen Wrapper weiter. Oracle-eigene Getter laufen über `OracleReading.Oracle(reader)`. Commit und Rollback zählen je einen Roundtrip. DML, DDL und PL/SQL zählen als Statement mit einem Roundtrip.
- **Im Log, nie übersetzt:**
  - Beim Verbinden je Schritt in Klammern, am Ende die Summe („on the database: …“).
  - Beim Laden des C#-Modells je Schritt.
  - Für die Struktur einer Tabelle als Debug-Zeile, wenn sie etwas gelesen oder ≥ 50 ms gedauert hat.
  - Je Block eines Grids hinter der bestehenden Zeile „Rows … of …“.
  - Keine Werte, nur Zahlen und, wie bisher, Tabellennamen.
- **Die UI fragt nur, wofür die Explorer-Session gerade läuft** (`OracleSession.HeldFor`, `ActiveConnection.ExplorerHeldFor`). „Lade Struktur …“ nennt damit den Grund, wenn das C#-Modell die Session hält.

## Verworfen

- **Internes OpenTelemetry-Tracing von ODP.NET** über Reflection: kein Vertrag, und es bricht beim nächsten Treiber-Update still.
- **`V$MYSTAT` zur Laufzeit:** Es kostet je Messung einen Roundtrip, braucht ein Recht und misst genau das, was es verteuert. Es bleibt den Integrationstests vorbehalten (über eine Session von SYSTEM auf `V$SESSTAT`).
- **`OracleCommand.RowsToFetchPerRoundTrip`** für Grid-Blöcke (spart gegenüber der Fetch-Größe nach dem Execute noch einen Roundtrip): Einmal an einem Command gesetzt, änderte es das Abrufen aller späteren Reader derselben Verbindung (gemessen, ODP.NET 23.26). Das ist undokumentiert, und die Schätzung hielte nicht mehr. Stattdessen setzt `OracleReading.FetchRows` die Fetch-Größe nach dem Execute: ein Block kostet zwei Roundtrips statt bis zu 35.

## Folgen

- Ein neuer Leseweg an `OracleSession` gibt den `CountingReader` weiter. Wer `OracleDataReader` braucht, holt ihn über `OracleReading.Oracle`, nie per Cast.
- Eine neue Nutzeraktion, die man im Log sehen will, beginnt ihre eigene `DbMeasure`.
- Ein Treiber-Update kann die gemessenen Fälle verschieben. `RoundTripTests` zeigt das gegen die Datenbank.
