# WP-104 Tabellenänderungen ins C#-Projekt, auch ohne Designer → Release offen

Wunsch des Nutzers (2026-12-05): eine geänderte Tabelle ins Modell übertragen, egal wo sie geändert wurde. Fortsetzung von WP-41 (ADR 0050, Nachtrag WP-104), Backlog „Designer-Änderungen ins C#-Projekt (nach WP-41)“. Branch `wp/104-table-to-code`.

## Planung (aus `docs/roadmap.md`)
- **Ausgangslage:** WP-41 schrieb nur, was der Tabellen-Designer geändert hatte (`ColumnChanges.Of(table, draft)` → `EntityCodeChanges.Plan` → `ProjectCodeChangeView`, Einstieg `TableTab.CodeChange`). DDL aus dem SQL-Editor (WP-22), aus dem Schema-Vergleich (WP-83), aus Flyway oder von Kollegen erreichte das Projekt nicht. Umbenennen und Typwechsel nannte auch der Designer nur als Hinweis.
- **Kern:** „Modell an die Tabelle angleichen“ aus dem Unterschied Modell ↔ Datenbank, nicht aus der Geschichte der Änderung: `ColumnWithoutProperty` → hinzufügen, `PropertyWithoutColumn` → entfernen, `ColumnTypeCheck` (`Nullability`/`Length`/`Precision`) → Facetten, `Type` → Typwechsel. Daraus dieselben `ColumnChange`s wie beim Designer; Scan, Vorschau, Arbeits-Klon, Hash-Prüfung und Schreiben bleiben die aus WP-41.
- **Richtung ist nicht eindeutig:** „DB ist weiter“ oder „DB ist hinter dem Code“ (Migration noch nicht gelaufen, Arbeits-Klon auf neuerem Branch) – deshalb je Unterschied ein Häkchen.
- **Einstiege:** Leiste in der Spaltenansicht, Meldung nach DDL, Modellbericht; der Designer bleibt bei seinem Weg und bekommt Umbenennen und Typwechsel mit.
- Wahlweise, klein (bleibt im Backlog, Entscheidung des Nutzers): Collection der Gegenseite einer neuen Navigation, neue Dateien in einen neuen Ordner.

## Entscheidungen des Nutzers
- 2026-12-05, beim Planen (nach den Empfehlungen von Claude):
  - **Vorauswahl: hinzufügen und Facetten an, entfernen nie.** Das Projekt ist DB-first von Hand, die Datenbank gibt meist den Ton an; „Property ohne Spalte“ heißt eher „falsche Verbindung“ oder „DB älter als der Code“ – ein voreiliges Entfernen löscht Code, ein vergessenes Häkchen kostet einen Klick.
  - **Umbenennen nur als `HasColumnName` bzw. `[Column]`, die Property behält ihren Namen.** Deklaration und Konfiguration allein umzubenennen ließe das Projekt bis zum Nachziehen aller Verwendungen nicht bauen; die Vorschau nennt Ctrl+R, R in Visual Studio.
  - **Meldung nach DDL nur in der Statusleiste, kein Dialog**, nur für gemappte Tabellen mit **neuen** Unterschieden (vorher/nachher verglichen). Ein Klick öffnet die Spaltenansicht mit der Vorschau.
- 2026-12-05, zum Start (`/ship-wp`, „Jo, passt“ zu den sieben Empfehlungen):
  - Vorgewählt sind auch **Typ und ein eindeutiges Umbenennen-Paar**.
  - Ein **Paar zählt**, wenn Typ, Länge und Stellen passen; NULL darf abweichen, die Facette kommt dann mit.
  - **Mehrdeutige Paare:** Auswahl „umbenannt zu …“ in der Zeile der Property.
  - **Typwechsel:** den C#-Typ ersetzen, wenn weder Konverter noch Enum-Mapping ihn bestimmen, sonst nur Hinweis; kaputte Verwendungen meldet der Build.
  - **Mehrere Entities auf einer Tabelle:** nur in die führende (`EntityOf`) schreiben, die anderen nennen.
  - **Die Meldung ersetzt die alte Warnung** „neue Spalten ohne Property“, behält ihre 12 s; Leiste und Bericht bleiben die dauerhaften Einstiege. Eine Tabelle mit noch nicht geschriebener Designer-Änderung fehlt in der Meldung (ihre Spaltenansicht zeigt die schon).
  - **Entities auf Views** zählen mit. Die Leiste erscheint nur ab einem Unterschied.

## Gebaut
- **Core** `ClrModel/CodeEdit/ModelDrift.cs`: `ModelDrift.Of(mapping, table)` sammelt Spalten ohne Property, Properties ohne Spalte und Abweichungen der führenden Entity, schlägt eindeutige Umbenennen-Paare vor (`SuggestedRenames`), liefert Zeilen (`DriftRow`, Art, Häkchen) und `ColumnChange`s für eine Auswahl (`DriftChoice`: Häkchen je Zeilen-Id, Zuordnung Property → Spalte). `KeysOf`/`NewIn` vergleichen den Stand vor und nach DDL. Eine Facetten-Zeile nur, wenn sich im Code eine Zahl ändern würde (`ColumnChanges.FacetsDiffer` gegen die Spalte, wie das Modell sie sieht); eine ganzzahlige Stellen-Abweichung ohne Konverter, bei der sich `PropertyCode.DefaultType` ändert, wird ein Typwechsel.
- **`EntityCodeChanges`:** `Rename` ersetzt vorhandene `HasColumnName`-/`[Column]`-Literale oder ergänzt sie im Stil der Entity, nichts bei passender Namenskonvention (`PropertyCode.UsesConvention`); `Retype` ersetzt Typ und Initialisierer, entfernt `[MaxLength]`/`[StringLength]`/`[Precision]` und `HasMaxLength`/`HasPrecision`, nennt `HasColumnType` als Handarbeit. Beides gilt auch für den Designer.
- **UI:** `CodeChangeRequest.ForDrift` (Tabelle, Auswahl); `ProjectCodeChangeView` zeigt die Zeilen mit Häkchen und „umbenannt zu …“ und gibt die neue Auswahl über `OnRequestChanged` zurück. `ColumnsView` zeigt die Leiste „C#-Modell weicht ab“ oder die Vorschau. `ShellState.OpenModelDrift`, `Notice.Links`/`NoticeLink` (Buttons im Toast), `RefreshSchemaAsync(scope, workspaceId)` mit `NewModelDrift` und Links in den Workspace, der das DDL lief. Modellbericht: „Ins Projekt übernehmen…“ in Spalten, Abweichungen und Modell (Property ohne Spalte), nur mit verknüpftem Projekt.
- **Tests:** Core `ModelDriftTests` (Vorauswahl, Paare, Stile, mehrdeutig, Facetten, Typ, Konverter, mehrere Entities, vorher/nachher), `EntityCodeChangesTests` (Designer-Umbenennen schreibt den Spaltennamen); UI `SchemaRefreshTests` (Meldung, Links, Designer-Tabelle fehlt), bUnit `ProjectCodeChangeViewTests` (Häkchen, Zuordnung; Gegenprobe gemacht).

## E2E (2026-12-05)
Eigener Container `ferret-wp104`, das Beispielprojekt als zwei Git-Klone im Scratchpad (verknüpft auf `dev`, Arbeits-Klon auf `feature/wp104-e2e`), Klicks mit echter Windows-Eingabe (`Invoke-RealClick.ps1`), Zustand per CDP.
- Geprüft: Leiste in der Spaltenansicht von KUNDEN (ANZAHL neu vorgewählt, `Email` entfernen nicht); `ALTER TABLE … ADD E_MAIL` im SQL-Editor → Meldung nennt KUNDEN mit Link, der Link öffnet die Spaltenansicht mit dem vorgewählten Paar EMAIL → E_MAIL (`HasColumnName("E_MAIL")` in der Konfiguration, Hinweis Ctrl+R, R); Häkchen per Klick ab und wieder an ändert den Diff; Schreiben ändert nur die zwei Dateien im Arbeits-Klon, der verknüpfte Klon bleibt unberührt. Zweites DDL (`ADRESSE_ID NUMBER(18)`, `UMSATZ NUMBER(14,2)`): Typ `int?` → `long?` und `HasPrecision(14, 2)`; ANZAHL und das Umbenennen werden nicht doppelt geschrieben (geschriebene, noch nicht gebaute Property erkannt, Literal schon gleich). Der Arbeits-Klon baut nach beiden Schreibvorgängen. Bericht: „Ins Projekt übernehmen…“ in den Abweichungen (auch ARTIKEL), öffnet die Spaltenansicht. Hell und dunkel angesehen, Log ohne `[ERR]`/`[WRN]`.
- **Gefunden (aus WP-41, nicht behoben, Backlog):** Eine Konfiguration über eine generische Basisklasse (`ArtikelConfiguration`, Zeilen in `ConfigureEntity`) findet der Scan nicht; die Vorschau sagt dann „konfiguriert keine Länge“.
- Nicht geprüft: Schema-Vergleich als DDL-Quelle (gleicher Weg `FinishAsync`, Unit-Test), Entity auf einer View mit Unterschied, mehrere Entities auf einer Tabelle in der App (Unit-Tests).

## Abweichungen vom Plan (Vorschläge, nicht bestätigt)
- **Typ-Hinweise, die keine Fehler sind** (Zeitzone, RAW-Länge), ergeben keine Zeile; eine Facetten-Abweichung ohne Zahl im Code (Hinweis auf BYTE-Semantik) ebenso.
- **Der Bericht verlinkt in drei Abschnitten** (Spalten ohne Property, Abweichungen, Properties ohne Spalte), nicht in einer eigenen Liste.
- **Die Aktionsspalte der Abweichungen im Bericht** macht die Spalte „Folge“ schmaler (im E2E sechs bis sieben Zeilen je Eintrag) – offen, ob der Button kürzer oder die Spalte breiter werden soll.
- **Auch „Schema neu laden“ und die Prüfung des zwischengespeicherten Schemas** nennen neue Unterschiede mit Links (gleicher Weg wie nach DDL); ohne Workspace des DDL öffnet der Link im aktiven Workspace der Verbindung.
