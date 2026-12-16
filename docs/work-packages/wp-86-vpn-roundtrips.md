# WP-86 Reaktionszeit über das VPN: messen, dann weniger Roundtrips

Aus der Backlog-Priorisierung 2026-11-12: Backlog „Reaktionszeit über das VPN“, Messen und die Punkte 2 und 3, „Hänger beim Verbinden“ a. Begründung der Messung: ADR 0069 (Vorschlag). Branch `wp/86-vpn-roundtrips`.

## Entscheidungen des Nutzers
- 2026-12-16, zum Start (`/ship-wp wp-86`, „Ja, so umsetzen“) gab der Nutzer den Plan frei:
  - **Messen:** je Aktion (Verbinden, Tabelle öffnen/Struktur, Block laden, C#-Modell lesen) Statements, geschätzte Roundtrips, Zeilen und Wartezeit auf die Session, eine Logzeile je Aktion, keine Werte. Integrationstests zählen echte Roundtrips über `V$SESSTAT`.
  - **Verbessern:** Keys und IOT in einem Statement; die Session des aktiven Workspaces parallel zum Schema öffnen; „Lade Struktur …“ mit Grund, wenn das C#-Modell die Explorer-Session hält.
  - **Nicht in diesem Paket:** eine eigene Session für das C#-Modell, Schalter für den Ladeumfang, Keyset-Paging.

## Gemessen (Oracle 23 Free im Container, ODP.NET managed 23.26, `V$MYSTAT`)
- Standard-`FetchSize` 256 KB. Zeilen je Fetch = `FetchSize / RowSize`, und `RowSize` ist die größtmögliche Zeile. Eine LONG-Spalte (`DATA_DEFAULT` in `ALL_TAB_COLS`) zählt mit 32 767 Byte: Die Spalten einer Tabelle kamen sieben je Roundtrip, die 73 Spalten von VERTRAG brauchten 11 Roundtrips.
- Mit einer LONG-Spalte in der Zeile bringt das Execute keine Zeilen mit. Die Spalten einer View mit einer einzigen Spalte kosten deshalb zwei Roundtrips, ihre Keys einen.
- **Grid-Block:** 500 Zeilen einer Tabelle mit 73 Spalten (`RowSize` 18 817) kosteten 35 Roundtrips, über das VPN rund 3 s. Mit der Fetch-Größe nach dem Execute auf den Block gesetzt sind es zwei.
- Eine große `FetchSize` reserviert nichts vorab (8–75 KB mehr gemessen).
- `OracleCommand.RowsToFetchPerRoundTrip` holt einen Block in einem einzigen Roundtrip, ändert aber danach still das Abrufen der ganzen Verbindung. Deshalb nicht verwendet (ADR 0069).

## Gebaut
- Core:
  - `DbMeasure`/`DbUse`/`DbAction` (`Core/Data`): Messklammer über `AsyncLocal`. Zähler für Statements, geschätzte Roundtrips, Zeilen, geöffnete Sessions und die Wartezeit am Gate. Verschachtelt zählt jede Ebene. Was nach dem Ende ankommt, zählt nicht.
  - `RoundTripEstimate`, `CountingReader` (`Core/Oracle`): Der Reader jeder Abfrage zählt Zeilen und schätzt beim Schließen die Fetches. `OracleReading.Oracle(reader)` ersetzt die Casts auf `OracleDataReader`.
  - `OracleSession`:
    - zählt Statements (`RunAsync`), Commit und Rollback, das Öffnen der Session und die Wartezeit am Gate.
    - `HeldFor` sagt, für welche Aktion die Session gerade läuft.
  - `OracleSchemaReader.GetDetailsAsync`:
    - Keys, IOT-Typ und View-Text in einem Statement (`KeysAndKindSql`, UNION ALL). Eine View bis 4000 Byte nimmt `TEXT_VC` mit, nur eine längere liest den LONG-Text.
    - Die Spalten einer Tabelle holt nach dem Execute ein Fetch (`FetchRows`, bis 1000 Zeilen). Struktur einer Tabelle mit 80 Spalten: 2 Statements und 3 Roundtrips statt 4 Statements und über zehn Roundtrips allein für die Spalten.
  - `OracleDataAccess.ReadPageAsync`/`ReadSqlAsync`: Der Block (bzw. die Seite samt übersprungener Zeilen) kommt nach dem Execute in einem Fetch (`OracleReading.FetchRows`, gedeckelt auf 16 MB).
  - `ActiveConnection`: Messklammer „Connect“; jeder Schritt bekommt `LoadStep.Db`. Nach dem Öffnen der Explorer-Session öffnet `WorkspaceManager.OpenAheadAsync` die Session des Workspaces, der aktiv wird, während das Schema gelesen wird. Das geschieht nur, wenn er Tabs hat. `AttachAsync` übernimmt sie, `DetachAsync` schließt sie, wenn das Verbinden ohne Attach endet.
  - `ClrModelManager`: Messklammer „ModelLoad“ beim Laden und Neu-Zuordnen, je Schritt `LoadStep.Db`.
- UI:
  - `ConnectActivityLog`: „connect took … ms – Schritt 812 ms (1 session opened), … ; on the database: …“.
  - `ClrActivityLog`: „C# model load took … ms – Schritte“.
  - `TabView`: „Lade Struktur … das C#-Modell liest zuerst die Spalten des Schemas“, solange die Explorer-Session für das Modell läuft (alle 300 ms gefragt). Dazu eine Debug-Zeile „Structure of …“.
  - `FerretGrid`: Die Debug-Zeile „Rows … of …“ nennt dahinter die Nutzung.
- Tests:
  - `DbMeasureTests`, `RoundTripEstimateTests` (nur gemessene Fälle, in denen die Schätzung genau ist).
  - `WorkspaceManagerTests` (Session vorab geöffnet, nur mit Tabs, von `AttachAsync` übernommen, von `DetachAsync` geschlossen).
  - `TabViewTests.The_structure_wait_names_the_model_…`.
  - Integration `RoundTripTests`: Schätzung gegen `V$SESSTAT`, Grid-Block, Struktur einer breiten Tabelle, View-Text kurz und über 4000 Byte.

## E2E (Testinstanz gegen den eigenen Container, echte Klicks)
- Erstes Verbinden: „connect took 4080 ms – … Lese Schlüssel und Fremdschlüssel von FERRET 2437 ms (2 statements, ~4 round trips, 61 rows) …; on the database: 8 statements, ~12 round trips, 178 rows, 1 session opened“. Die Zeile zeigt, wo eine langsame Abfrage statt vieler Roundtrips liegt.
- VERTRAG geöffnet: „Structure of FERRET.VERTRAG: … 2 statements, ~3 round trips“. Jeder Block „Rows 0+/500+/1000+ … 1 statement, ~2 round trips, 500 rows“ (vorher 35 je Block). Der erste Block nannte „1 session opened“.
- Nach einem Neustart mit dem Tab im Workspace: Verbinden aus dem Cache in 320 ms. Der erste Block öffnet keine Session mehr, sie war schon während des Verbindens offen.
- Danach im Log weder Fehler noch Warnungen. „1 ms waiting for the session“ war Rauschen: Wartezeiten unter 10 ms nennt das Log seitdem nicht mehr.
- Nicht in der Testinstanz geprüft: „Lade Struktur … das C#-Modell …“. Lokal liest das Modell die Spalten in Millisekunden. Den Text prüft `TabViewTests`.

## Nicht gebaut, mit Grund
- **Details beim Auswählen im Explorer vorladen:** Ein einfacher Klick öffnet die Tabelle schon (`Explorer.razor`). Es gibt keinen Moment der Auswahl, in dem man vorladen könnte. Überfahren mit der Maus wäre einer, lädt aber auch Tabellen, die man nicht öffnet. Erst mit Zahlen aus dem Alltag entscheiden.
- **Latenz-Proxy in den Tests:** Die Tests zählen Roundtrips über `V$SESSTAT`, statt sie über einen langsamen Proxy zu messen. Das ist genauer und braucht keine Uhr.
- **Eigene Session für das C#-Modell, Schalter für den Ladeumfang:** wie entschieden, erst mit den Zahlen aus dem Log des Nutzers.

## Offen
- Die Zahlen über das echte VPN fehlen. Die Logzeilen liefern sie beim nächsten Verbinden: „connect took …“, „C# model load took …“, „Structure of …“, „Rows … of …“.
- Vorschlag (nicht bestätigt): Die Spalten einer Tabelle ohne die LONG-Spalte `DATA_DEFAULT` lesen (z. B. `DATA_DEFAULT_VC` ab 12.2) und so den zweiten Roundtrip sparen. Das braucht einen Blick auf die Länge und die Spalten, die heute `DATA_DEFAULT` weitergeben.

## Nachtrag: Code-Review (2026-12-16)
Branch-Review mit eigenem Agenten: keine S-Befunde, keine M-Befunde, sieben K-Befunde. Entscheidung des Nutzers: „Alle beheben“.

1. **Behoben.** Eine beendete Messung blieb in Arbeit, die ihre Aktion überlebt, als `DbMeasure.Current` stehen. Die Session nannte so noch das C#-Modell als Grund des Wartens, und neue Messungen hingen sich an die beendete Kette. `Current`, `Begin` und `Dispose` überspringen jetzt beendete Messungen (`DbMeasureTests.An_ended_measure_is_not_current_in_work_that_outlives_it`).
2. **Nicht reproduziert, nicht geändert.** Befund: `CountingReader.Count` fängt nur `InvalidOperationException`. Im Probe-Test gegen Oracle 23 wurde die Session mitten im Lesen beendet (ORA-12537). `FetchSize` und `GetDataTypeName` lieferten danach weiter Werte, der ursprüngliche Fehler kam unverändert an. Ein geschlossener Reader wirft `ObjectDisposedException`, und die ist eine `InvalidOperationException`.
3. **Behoben.** War nur eine Wartezeit unter 10 ms gemessen, beschrieb sich die Nutzung als leerer Text. Im Log stand dann „; “ am Zeilenende. Jetzt steht dort „no statements“ (neuer Fall in `The_use_names_what_happened`).
4. **Behoben.** Warf das Lesen der Struktur, fragte der Tab weiter alle 300 ms, bis er geschlossen wurde. Das Ende steht jetzt im `finally`. Ohne Test: Den Wurf kann man nachstellen, denn `RunDbAsync` gibt nur Abbruch, Datenbankfehler und Ablehnungen als Ergebnis zurück. Dass der Timer endet, sieht man aber nicht von außen (zweiter Review-Durchgang). Kein Befund im zweiten Durchgang außer diesem Satz.
5. **Behoben.** Welcher Workspace aktiv wird, legten `AttachAsync` und das Öffnen vorab je selbst fest. Jetzt entscheidet eine Regel (`WillBeActive`). Die Workspace-Dateien werden weiter zweimal gelesen: Das ist lokales JSON, und ein Zwischenspeicher bräuchte eigenen Zustand.
6. **Nicht reproduziert, nicht geändert.** Befund: Eine View ohne `TEXT_LENGTH` verlöre ihre Definition. Im Container gibt es 8526 Views (Oracle 23), keine mit `TEXT_LENGTH` NULL oder 0 und keine mit leerem `TEXT_VC` bei höchstens 4000 Byte. Ohne Zeile in `ALL_VIEWS` gibt es die View nicht, und auch das alte LONG-Lesen lieferte dann nichts.
7. **Behoben (Test).** Neu geprüft wird, dass das Anhängen eines anderen Profils eine vorab geöffnete Session schließt. Dazu wurde der Fact zur Theory `A_session_opened_ahead_closes_when_its_profile_is_not_attached` (Gegenprobe mit verfälschter Bedingung: scheitert).
