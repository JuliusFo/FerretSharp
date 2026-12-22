# WP-104 Tabellenänderungen ins C#-Projekt, auch ohne Designer → Release 3.75.0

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

## Nachtrag: Code-Review (2026-12-05)
Unabhängiger Reviewer (`/branch-code-review`), kein S-Befund, sechs M, sechs K. Entscheidung des Nutzers: „Alle beheben, bei 6 und Button deine Empfehlung“.

- **#1 (M) Gleicher C#-Typ bei anderem Spaltentyp** (`VARCHAR2` → `NVARCHAR2`, `DATE` → `TIMESTAMP`): `Retype` endete still. Behoben: geht den Facetten-Weg (`Adjust`), ein Speichertyp mit anderem Grundtyp wird genannt.
- **#2 (M) `int` → `long` mit `HasPrecision`:** `Retype` entfernte den Aufruf, `Adjust` ersetzte die Zahl darin – überlappend, die Datei wurde nicht geschrieben. Behoben: `Adjust` lässt aus, was `Retype` entfernt.
- **#3 (M) Views:** Ein nullable gemeldeter Outer-Join wurde eine vorgewählte `int?`-Zeile, bei einer Entity auch auf einer Tabelle ein endloses Hin und Her. Behoben: NULL zählt auf Views nicht, der Zieltyp nimmt dort das NULL des Modells; eine View, deren Entity auch eine Tabelle hat, bekommt gar keine Zeilen (statt nur kein Umbenennen/Entfernen – alles für die View verschöbe auch die Tabelle).
- **#4 (M) Designer-Lauf nur mit Index/Kommentar** ließ ein leeres `ForTable` stehen, Leiste, Bericht und Meldung fielen aus. Behoben: `ForTable.ChangesColumns` an allen drei Stellen.
- **#5 (M) `[Column]` ohne `using`** beim Umbenennen ohne gefundene Konfiguration (CS0246). Behoben: `[Column]` nur, wo die Entity schon so arbeitet, sonst `HasColumnName` oder ein Hinweis.
- **#6 (M) Paare mit alten Spalten ohne Property:** Entscheidung (Empfehlung von Claude): Paare weiter vorschlagen, **vorgewählt nur, wenn die Spalte neu ist** (kam, während die App lief: `ClrModelMapping.NewColumns`, gesetzt beim Neuzuordnen nach DDL/Abgleich).
- **#7 (K) `<select>` ohne `@key`:** behoben; ohne Test (bUnit stellt das Verhalten des Browsers nicht nach).
- **#8 (K) Hinweis „`HasColumnType` von Hand“**, obwohl das Literal ersetzt wurde; `[Column(TypeName)]` fehlte. Behoben.
- **#9 (K) Modelldatei ohne Projekt:** Leiste und Meldung boten „Ins Projekt…“ an. Behoben: Leiste nur mit `Link`; die Meldung nennt die Tabellen weiter, nur ohne Links (Vorschlag, nicht bestätigt). Das gleiche Muster im Designer (seit WP-41) mitbehoben: der Abschnitt „C#“ nur mit verknüpftem Projekt – ohne Komponententest, nicht im E2E geprüft.
- **#10 (K) Bericht:** Button an jeder Zeile einer Tabelle mit Drift. Behoben: nur an Zeilen, die die Vorschau behandelt (`ModelDrift.Treats`).
- **#11 (K) `KeysOf` quadratisch:** behoben (einmal gruppiert), nicht gemessen.
- **#12 (K) Kommentare, `architecture.md`, bUnit-Test der Leiste:** nachgezogen (`ColumnsViewDriftTests`).
- **Button im Bericht:** Entscheidung (Empfehlung von Claude): kürzer, „Ins Projekt…“ / „Into project…“, mit Tooltip.

Zweiter Durchgang (Fix-Commits), sechs Restpunkte; Entscheidung des Nutzers: „Ja, alle beheben“.
- **M-a** Der Vergleich des Speichertyps aus #1 lief bei jeder Facetten-Änderung: `decimal(12,2)` für eine `NUMBER` bekam „von Hand“ und keine neue Zahl. Behoben: nur bei anderem Spaltentyp.
- **M-b** Speichertypen ohne Klammern (`"DATE"`, `"CLOB"`) blieben beim Typwechsel still. Behoben: Grundtyp ohne Zahlen vergleichen, vor dem Muster.
- **M-c** Protokoll, ADR-Nachtrag und Regeln: dieser Abschnitt.
- **M-d** (vorher schon da) `bool` ohne Konverter auf einer Textspalte („Konverter vergessen“) war eine vorgewählte Zeile, die `string` schreibt. Reproduziert, behoben: angeboten, nicht vorgewählt.
- **K-a** Aus #2: Wird aus `int` ein `decimal` (`NUMBER(20)`), blieb `HasPrecision(9)` stehen. Behoben: `Adjust` lässt nur aus, was der neue Typ nicht nimmt.
- **K-b** Bedingung der Schwere vertauscht (`>= Warning` traf Hinweise). Behoben (`not Hint`); ohne Test, weil der Zieltyp auf Views es schon abfing.
- **Bekannte Lücke (K-c):** Eine Spalte, die während eines laufenden Modell-Ladens kommt (~12 s nach einem Build), zählt nicht als neu – ihr Paar ist nicht vorgewählt (die sichere Richtung). `schemaChanged: true` beim Laden machte die Spalte einer im Code entfernten Property „neu“.

Dritter Durchgang (Fix-Commits), drei Punkte; Entscheidung des Nutzers: „Ja, alle drei“.
- **M-e** Aus M-a: Auf dem Weg über die Drift trägt die Spalte vorher schon den neuen Typ (`ModelColumn`), „Typ geändert“ war dort nie wahr – `HasColumnType("VARCHAR2(50)")` bekam für eine NVARCHAR2-Spalte still neue Zahlen. Behoben: immer gegen den Typ der Spalte vergleichen, Oracle-Synonyme vereinheitlicht (`DECIMAL`/`NUMERIC`/`INT` → `NUMBER`, `VARCHAR` → `VARCHAR2`, `REAL` → `FLOAT` …).
- **K-d** Typwechsel über die Drift (zu kleiner `int`) ließ `HasColumnType("NUMBER(9)")` mit Hinweis „von Hand“ stehen, der Designer schrieb `NUMBER(12)`. Behoben: `Retype` geht für den Speichertyp denselben Vergleich (gleicher Grundtyp: neue Zahlen, sonst Hinweis, auch für kein einfaches Literal).
- **K-e** Rest von M-d: Ein von Hand zugeordnetes Umbenennen eines `bool` ohne Konverter auf eine Textspalte schrieb den Typwechsel zu `string` mit. Behoben: eine nicht vorgewählte Typzeile kommt mit dem Umbenennen nicht mit, nur der Spaltenname wird geschrieben. Die erste Fassung des Tests bestand auch ohne Fix (die Property im Testmodell hatte noch J/N-Werte, `Retype` gab nur einen Hinweis) – korrigiert, Gegenprobe danach rot.

Vierter Durchgang (Fix-Commits): kein S- oder M-Befund mehr, zwei wahlweise K-Punkte; Entscheidung des Nutzers: „K-f beheben, pushen“.
- **K-f** Die nationalen Synonyme fehlten (`NCHAR VARYING`, `NATIONAL CHAR(ACTER) VARYING` → `NVARCHAR2`, `NATIONAL CHAR(ACTER)` → `NCHAR`). Behoben, ein Fall mehr im Test.
- **K-g** Ein Umbenennen per Hand mit vergessenem Konverter sagt in der Vorschau nicht, dass der Typ weiter nicht passt. Nicht behoben (Entscheidung des Nutzers): `Changes` liefert keine Hinweise, der Fall ist selten, die Abweichung bleibt im Modellbericht.

## Weitere Stellen im Code
Aus dem Index übernommen: `WorkspaceLifecycle.RefreshSchemaAsync`.
