# WP-47 Schema aus dem Cache und „Seit deinem letzten Besuch“ → Release 3.74.0

Branch `wp/47-since-last-visit`, ADR 0059.

## Auftrag und Entscheidungen

Aus der Roadmap: Startseite „Seit deinem letzten Besuch“ mit Schema-Cache als Voraussetzung (Backlog „Reaktionszeit über das VPN“, Punkt 1).

- Entschieden (Nutzer, 2026-11-12): Hinweis „N Änderungen seit …“, der die Änderungen öffnet; ohne Änderungen kein Hinweis, keine Seite bei jedem Verbinden. Vor dem Abgleich ist alles Lesende erlaubt; was auf dem Schema aufbaut, wartet.
- Entschieden (Nutzer, 2026-12-04, zum Start):
  - mit Option zum Ausschalten – **zwei Schalter**, beide standardmäßig an;
  - Baseline **„bis du sie gesehen hast“** (Öffnen oder Wegklicken);
  - **voller Snapshot** über den Schema-Vergleich;
  - zusätzlich **neue Einträge des Modellberichts**, keine Workspace-Blöcke.

## Gebaut

- Core:
  - `SchemaState` (Listen des Explorers), `SchemaCache.Fill`/`State`/`CachedAt`/`IsFromCache`/`IsChecking`/`WhenCheckedAsync`/`EndCheck`/`Loaded`; `LoadAsync` baut den Zustand und übergibt ihn an `Loaded`.
  - `SchemaStateStore` (zwei Dateien je Verbindung unter `cache/schema`, `SeenState`, Prüfung auf Vollständigkeit, `Forget`), `AppPaths.SchemaCacheDirectory`.
  - `ActiveConnection` füllt den Cache aus der Datei (Schritt „Lese das Schema vom letzten Mal“) oder liest wie bisher und speichert.
  - `SinceLastVisit` (Objekte über `SchemaDiff`, PL/SQL neu/weg/neu ungültig, neue Modell-Einträge), `SchemaChanges`, `ModelReportIssues` (Einträge des Modellberichts mit stabilem Schlüssel).
  - `AppSettings.SchemaFromCache`, `SinceLastVisit`.
- UI:
  - `WorkspaceLifecycle.CheckCachedSchemaAsync` (Abgleich = „Schema neu laden“), `SchemaAfterConnect` (einmal je Verbindung und Schema: erst Abgleich, dann Snapshot), `StatementRunner.DdlAsync` wartet auf den Abgleich.
  - `SinceLastVisitService` (Bericht je Verbindung, gesehen/ungesehen, Modell kommt nach), `SinceLastVisitRows`, `SinceLastVisitStatus` (Chip in der Statusleiste mit ✕, Dialog mit Objekten, PL/SQL und Modell).
  - Hinweis „Stand vom … · wird neu gelesen“ im Explorer, zwei Einstellungen unter *Verbindung*.

## Abweichungen und offene Fragen (Vorschlag, nicht bestätigt)

- **Nur DDL wartet auf den Abgleich**, nicht Schema-Vergleich und Code-Generierung: Sie lesen Spalten und Schlüssel live, nur die Listen kommen aus dem Cache (ADR 0059).
- **Dialog statt Seite** für die Änderungen.
- Der Snapshot läuft bei jedem Verbinden (eigene Session). Ob er bei 12+ Verbindungen stört, zeigt das Log („Changes since the last visit of …“); sonst nur auf Anforderung.
- Was die Zählung „N Änderungen“ zählt: je Objekt, PL/SQL-Einheit und Modell-Eintrag eins (eine Tabelle mit drei neuen Spalten ist eine Änderung).

## E2E

- Gefunden: Die Logzeile nannte die Dauer des Snapshots nicht (das ADR verspricht sie) – nachgetragen.
- Lokal ohne VPN: Abgleich des Caches 170–1400 ms nach dem Verbinden.
- Nach den Review-Fixes noch einmal über CDP (ohne echte Klicks): Hinweis aus dem Cache, Abgleich nach 268 ms, Chip „2 Änderungen seit …“ mit der Lesezeit des gesehenen Snapshots, Dialog mit beiden neuen Tabellen, gesehener Stand geschrieben, Log ohne Warnungen.

## Nicht geprüft

- Die Zeit, die der Cache über das VPN spart: nicht gemessen (WP-86).
- Neue Einträge des Modellberichts im E2E (kein C#-Projekt verknüpft); abgedeckt durch Unit-Tests von `ModelReportIssues` und `SinceLastVisit`, der Weg über `ClrModelManager.Changed` nur im Code.

## Nachtrag: Code-Review (2026-12-04)

Entscheidung des Nutzers (zum Start, er schlief während des Reviews): „Wenn du im Code-Review also Probleme findest, setze die beste Empfehlung selbstständig um.“ Alle elf nachgeprüften Befunde umgesetzt:

1. M – Das C#-Modell ordnete sich den Listen aus dem Cache zu, eine neue Tabelle blieb ohne Entity: `ClrModelManager` wartet vor dem Zuordnen auf den Abgleich. Behoben, Test `ModelFileLoadingTests.The_model_maps_the_schema_read_again_not_the_cached_lists`.
2. M – Eine View, die Oracle beim nächsten Gebrauch still wieder gültig machte, zählte als Änderung: wie bei PL/SQL nur „wurde ungültig“. Behoben, Theorie in `SinceLastVisitTests`; Features und CHANGELOG nennen jetzt ungültige Views.
3. M – Der Snapshot hatte kein Zeitlimit und lief nach dem Trennen weiter: fünf Minuten, Abbruch bei Trennen/neu verbinden. Behoben, Theorie `Reading_the_structure_gives_up_…`.
4. K – „Gesehen“ war die Uhr beim Klick statt der Lesezeit: Änderungen dazwischen gingen verloren. Behoben (`ReadAt` des Snapshots), Asserts im ersten Service-Test.
5. K – Zwei Schreibvorgänge des gesehenen Stands konnten sich überholen: nacheinander, mit dem Stand nach dem Warten. Behoben, ohne eigenen Test (Rennen nur im Code).
6. K – Ein abgebrochener Abgleich (`SchemaRefreshResult.None`) ließ „wird neu gelesen“ stehen: jetzt „nicht neu gelesen“. Behoben, nur im Code (Abbruch während des Lesens im Test nicht nachgestellt).
7. K – Berichte und Abos auf das Modell blieben nach dem Trennen: Trennen nimmt sie mit. Behoben, Test `A_disconnect_drops_the_report`.
8. K – DDL, das vor dem Abgleich gebaut wird, nutzt Schlüssel aus dem Cache: im ADR unter „Folgen“ festgehalten (meist ein Oracle-Fehler beim Ausführen), nicht geändert.
9. K – `IsComplete` ließ leere Namen und FKs mit ungleich vielen Spalten durch. Behoben, zwei Fälle in `SchemaStateStoreTests`.
10. K – Kein Test für `SchemaAfterConnect` und den gescheiterten Abgleich: `After_connect_a_cached_schema_is_checked_first_once_per_connect`, `A_failed_check_keeps_the_cached_schema_and_compares_nothing` (dafür `TestApp.FailSchemaRead`).
11. K – „Einmal je Verbinden“ hing an der Shell: jetzt `SinceLastVisitService.TryStart` (eins je App). Behoben, im Test aus 10 mit einer zweiten Shell.

Neue Regeln: `clr-model.md` (Modell wartet auf den Abgleich), `ui-state.md` (Hintergrundarbeit je Verbinden).

Zweiter Durchgang (derselbe Review-Agent, nur die Fix-Commits): Die Fixes decken ihre Befunde. Drei neue K-Befunde, umgesetzt:

- „Einmal je Verbinden“ wurde beim Herausgeben der Arbeit markiert, nicht beim Start: Lud eine Shell neu, bevor die eingereihte Arbeit lief, lief der Abgleich nie – seit Befund 1 warteten dann auch Modell und DDL. Jetzt markiert erst der Start (`SchemaAfterConnect.RunAsync`), herausgeben fragt nur `HasStarted`; das Modell zeigt währenddessen den Schritt „Warte, bis das Schema neu gelesen ist“. Test aus 10 angepasst (zweite Shell vor dem Start).
- Den gesehenen Stand schrieb `MarkSeenAsync` im UI-Thread (Snapshot serialisieren): jetzt über `Task.Run`. Ohne Test.
- Fehlende Tests: der abgebrochene Abgleich ist jetzt ein Fall von `A_failed_or_cancelled_check_…` (Stand aus dem Cache bleibt, keine Meldung); dass der Explorer dabei neu rendert (`NotifyChanged`), prüft er nicht. Weiter ohne Test: zwei überlappende Schreibvorgänge (Befund 5) und die Modell-Einträge über `ClrModelManager.Changed` im Dienst.

## Weitere Stellen im Code
Aus dem Index übernommen: `.schema-cached`.
