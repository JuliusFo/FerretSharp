# ADR 0071: Hinweise im SQL-Editor aus dem Schema-Cache, ohne Roundtrip

- Status: akzeptiert – der Nutzer hat den Plan von WP-108 mit den fünf Vorschlägen bestätigt (2026-12-21); Einzelheiten, die erst beim Bauen entstanden, sind als „Vorschlag (nicht bestätigt)“ markiert
- Datum: 2026-12-21
- Paket: WP-108 (`docs/work-packages/wp-108-sql-schema-hints.md`)

## Kontext

Der SQL-Editor kannte das Schema bisher nur in der Vervollständigung (WP-17/18, `SqlCompletion`). Einen Tippfehler im Namen einer Tabelle oder Spalte meldete erst Oracle (ORA-00942, ORA-00904), also nach einem Roundtrip über das Kunden-VPN, und in einem Skript erst, nachdem die Statements davor schon in der Transaktion gelaufen waren. Was ein Wert wie `'O'` in einer Enum-Spalte bedeutet, stand nur im C#-Projekt.

Die Frage war, wie viel der Editor beim Tippen über das Schema sagen darf, ohne dass ihn die Datenbank bremst oder dass er Fehlalarme gibt.

## Entscheidung

- **Hover, Enum-Hinweise und Marker kommen aus dem Schema-Cache.** Die Auflösung der Namen ist dieselbe wie bei der Vervollständigung (`SqlCompletion.Resolve`: Owner, private und öffentliche Synonyme, WP-48). Die Logik liegt in Core (`SqlNames`, `SqlSchemaHover`, `SqlEnumHints`, `SqlNameMarkers` unter `Core/Query/SqlEditor`); `monaco.js` registriert nur die Provider und reicht weiter.
- **Wer Tabellenstrukturen lesen darf** (Entscheidung des Nutzers):
  - Hover und Enum-Hinweise dürfen die Struktur einer Tabelle lesen, die das Statement nennt – eine Dictionary-Abfrage je Tabelle, im Cache geteilt wie bei der Vervollständigung. Das Hover und jeder Hinweis-Abruf warten höchstens 3 s für alle Tabellen zusammen (`SqlSchemaHover.ReadLimit`, `SqlDetailReads`; Review WP-108, 3); das Lesen läuft weiter und steht beim nächsten Mal im Cache. Ist das Lesen einer Struktur gescheitert – auch abgebrochen –, lesen die Hinweise (Monaco fragt sie von selbst nach jeder Pause) sie erst wieder, wenn ein Lesen genau dieser Tabelle gelingt (Hover, Vervollständigung, Tab) oder das Schema neu geladen wird (`SchemaCache.DetailsFailed`, Review WP-108, 4 und 13; Vorschlag (nicht bestätigt)). Ein schlicht geschriebenes Wort, das SQL reserviert (`AND`, `FROM`), schlägt das Hover nicht als Spalte nach; Wörter, die nur PL/SQL reserviert (`TYPE`, `END`), sind Spaltennamen (`OracleIdentifier.IsSqlReserved`, Review WP-108, 10).
  - **Marker lesen nie.** Sie nehmen nur, was schon im Cache liegt (`SchemaCache.TryGetLoadedDetails`). Haben Hover, Hinweise oder Vervollständigung eine Tabelle gelesen, bekommt sie danach auch Marker.
- **Marker sind Warnungen, keine Fehler**, und die Meldung sagt „nicht im Schema-Cache“: Ein Cache von der Platte kann veraltet sein, und FerretSharp liest SQL nicht wie Oracle.
- **Was markiert wird** (Entscheidung des Nutzers: Spalten nur qualifiziert):
  - Tabellen nur des eigenen Schemas (ohne Owner oder mit dem eigenen) und erst, wenn das Schema geladen ist. Nie ein Synonym, eine CTE, ein DB-Link, eine Tabellenfunktion (Name vor `(`) oder ein Objekt, das Oracle selbst verwaltet (`DUAL`, `ALL_…`, `USER_…`, `V$…` und weitere, Liste in `SqlNameMarkers`) – der Cache listet keines davon.
  - Spalten nur mit Qualifier (`k.NAME`), der genau eine Tabelle meint (ein Alias in zwei Unterabfragen für verschiedene Tabellen zählt nicht), und nur, wenn deren Struktur schon im Cache liegt.
  - Nie in PL/SQL, DDL oder etwas anderem als Abfragen und DML, nie eine Pseudospalte (`ROWID`, `NEXTVAL` …), nie ein Name in Anführungszeichen mit Kleinbuchstaben.
  - Das ganze Skript, nicht nur das Statement am Cursor, bis 200 000 Zeichen (`SqlNameMarkers.MaxLength`, Entscheidung des Nutzers).
- **Quick-Fix** als Monaco-Code-Action am Marker: zuerst ein C#-Name (`KundeId` → `KUNDE_ID`, Entity oder DbSet → Tabelle), sonst der nächste Name nach Editierdistanz (höchstens eine Änderung bei Namen bis vier Zeichen, sonst zwei). Die Schreibweise des Geschriebenen bleibt: klein geschrieben wird klein ersetzt.
- **Zwei Einstellungen**, beide standardmäßig an (Entscheidung des Nutzers): Enum-Werte anzeigen, unbekannte Namen markieren.
- **Provider je Modell** (Regel aus WP-111): Inlay-Hints und Code-Actions gelten nur für das Modell des eigenen Editors, nicht für die Sprache `sql` – sonst bekämen das Feld der SQL-Bedingung und andere SQL-Editoren dieselben Provider.

## Verworfen

- **Fehler-Marker per Probe-Statement** (z. B. `EXPLAIN PLAN` oder ein `SELECT … WHERE 1 = 0` nach jeder Pause): genau der Roundtrip, den das Paket vermeiden soll.
- **Marker dürfen Spaltenlisten nachladen:** eine Dictionary-Abfrage je Tabelle über das VPN, nur für eine Warnung (Entscheidung des Nutzers).
- **Unqualifizierte Spalten markieren:** zu viele Fehlalarme ohne Parser – Spaltenaliase in `ORDER BY`, benannte Argumente, Funktionen ohne Klammern, Spalten einer äußeren Abfrage in einer Unterabfrage. Hover und Enum-Hinweise gibt es für sie trotzdem (Backlog).
- **Nur das Statement am Cursor markieren:** Marker, die beim Bewegen des Cursors verschwinden, wirken kaputt; ohne Roundtrip kostet das ganze Skript nur Tokenisieren.

## Folgen

- **Bekannte Lücken des Caches, die zu falschen Markern führen können** (Vorschlag (nicht bestätigt): als Warnung hinnehmen, abschaltbar):
  - Private Synonyme auf eigene Tabellen und Synonym-Ketten liest `OracleSchemaReader` nicht (`table_owner <> :owner`, nur Tabellen, Views und PL/SQL als Ziel).
  - Öffentliche Synonyme auf Objekte, die der User nicht sieht, oder über DB-Links.
  - Eine Tabelle, die nach dem letzten Lesen des Schemas angelegt wurde (die Meldung nennt „Schema neu laden“).
  - INVISIBLE-Spalten: Die Spaltenliste liest nur `hidden_column = 'NO'`, `k.UNSICHTBAR` bekommt deshalb eine Warnung (Review WP-108, 8). Erledigt mit WP-119 (ADR 0072).
- Die Marker rechnen nach jeder Tipp-Pause über das ganze Skript, auf dem Threadpool (`SqlView`), nach Hinweisen nur, wenn seitdem eine Struktur gelesen wurde (`SchemaCache.DetailsRead`); Vorschläge rechnet ein Lauf je Name einmal (Review WP-108, 2), Synonyme schlägt `SchemaCache.FindSynonym` nach (privat vor öffentlich), und ein überholter Lauf bricht ab (Review WP-108, 11). Ein Quick-Fix wird nur angeboten, solange an der Stelle noch der Text steht, für den er berechnet wurde (Review WP-108, 5).
- Neue Monaco-Provider des SQL-Editors folgen dem Muster `selectorOf(editor)` in `monaco.js` und entsorgen sich in `destroy`.
- `SqlTableReference` bleibt ohne Positionen; wer Positionen braucht, nimmt `SqlAnalysis.TableUsesOf` (intern) bzw. `SqlNames`.
