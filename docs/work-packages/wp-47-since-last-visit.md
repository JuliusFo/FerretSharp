# WP-47 Schema aus dem Cache und „Seit deinem letzten Besuch“ → Release offen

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

## Nicht geprüft

- Die Zeit, die der Cache über das VPN spart: nicht gemessen (WP-86).
- Neue Einträge des Modellberichts im E2E (kein C#-Projekt verknüpft); abgedeckt durch Unit-Tests von `ModelReportIssues` und `SinceLastVisit`, der Weg über `ClrModelManager.Changed` nur im Code.
