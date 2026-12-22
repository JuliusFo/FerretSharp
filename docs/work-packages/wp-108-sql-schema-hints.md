# WP-108 Der SQL-Editor kennt das Schema beim Tippen → Release 3.83.0

Branch `wp/108-sql-schema-hints`. Aus der UX-Ideensammlung vom 2026-12-06, Fortsetzung von WP-17 und WP-18. ADR 0071.

## Planung und Entscheidungen des Nutzers (2026-12-21)
Der Nutzer hat den Plan mit diesen fünf Vorschlägen von Claude bestätigt („Ja, so umsetzen“):
1. **Spalten-Marker nur für qualifizierte Spalten** (`k.KUNDE_IDD`). Unqualifizierte bekommen Hover und Enum-Hinweise, aber keine Marker (Backlog).
2. **Wer Tabellenstrukturen lesen darf:** Hover und Enum-Hinweise dürfen die Struktur einer genannten Tabelle lesen (eine Dictionary-Abfrage je Tabelle und Session, im Cache geteilt, höchstens 3 s Warten). Marker lesen nie. Damit ist die offene Frage der Roadmap („Sollen Marker für Spalten nachladen dürfen?“) mit Nein beantwortet.
3. **Zwei Einstellungen**, beide standardmäßig an: „SQL-Editor: Enum-Werte hinter Werten“ und „SQL-Editor: unbekannte Namen markieren“.
4. **Marker für das ganze Skript** bis 200 000 Zeichen, nicht nur für das Statement am Cursor. Hinweise fragt Monaco ohnehin nur für den sichtbaren Bereich ab.
5. **Nicht im Paket:** die LINQ-Konsole (hat Roslyn), Enum-Hinweise in `INSERT … VALUES` und in `CASE spalte WHEN` (Backlog).

## Gebaut
- **Core** (`Core/Query/SqlEditor`):
  - `SqlNames` (intern): Namen eines Statements mit Positionen – Tabellenverweise mit Name-, Owner- und Alias-Token, CTE-Namen (`WITH x AS (…)`, auch mit Spaltenliste), Inline-Views, Auflösung eines Qualifiers zu genau einer Tabelle (`TableOf`), Spalte eines Vergleichs mit einem Literal (`ColumnComparedWith`), Wert eines Literals (`LiteralValue`, auch `N'…'` und `q'[…]'`).
  - `SqlAnalysis.TableUsesOf` und `CteNamesOf` (intern): Die Tabellenverweise kennen jetzt ihre Tokens; `SqlTableReference` bleibt unverändert.
  - `SqlSchemaContext`: Cache, Präsentation (C#-Namen, Enum-Werte), Entity einer Tabelle, C#-Modell.
  - `SqlSchemaHover`: Tabelle, View, Synonym (Art, Synonym-Ziel, Entity, Hinweis auf ungültige View), Alias und Qualifier (Tabelle dahinter), Spalte (Typ, NULL, Kommentar, `Entity.Property` mit CLR-Typ, FK-Ziele mit Quelle, Enum-Werte bis 20). Eine unqualifizierte Spalte zeigt jede Tabelle des Statements, die sie hat (höchstens drei). Namen und Werte stehen als Code, Kommentare und Anzeigenamen mit maskiertem Markdown.
  - `SqlEnumHints`: `spalte = 'O'`, `<>`, `!=`, `^=`, Literal links, `[NOT] IN (…)`, `SET spalte = …`. Die Spalte wird über ihren Qualifier aufgelöst, sonst über die eine Tabelle des Statements, die sie hat (zwei → kein Hinweis).
  - `SqlNameMarkers` mit Quick-Fix, Regeln wie in ADR 0071.
  - `SchemaCache.TryGetLoadedDetails`: Struktur nur, wenn schon geladen; startet nie ein Lesen.
  - `SqlCompletion.KindText`: der Text „Tabelle“/„View“/„Synonym für …“ für Vervollständigung und Hover.
  - `ScriptHeaderHelp.Distance` ist intern geworden und wird für den Quick-Fix mitbenutzt.
- **UI:**
  - `MonacoEditor.InlayHints` (`OnInlayHints`, `RefreshInlayHintsAsync`), `QuickFixes`, `EditorMarker.Fix`/`FixTitle`, Owner `NameMarkers`.
  - `monaco.js`: `registerInlayHintsProvider` und `registerCodeActionProvider` nur für das Modell des eigenen Editors (`selectorOf`); `setOffsetMarkers` merkt sich die Fixes je Owner; der Code-Action-Provider ordnet einen Marker über Bereich und Meldung seinem Fix zu.
  - `SqlView`: Hover zuerst für den Skriptkopf, dann aus dem Schema; Enum-Hinweise nur mit C#-Modell und Einstellung; Marker nach jeder Textänderung, beim Anlegen des Editors, nach dem Laden des Schemas und nach jedem Hinweis-Abruf (der kann Strukturen gelesen haben). Ändern sich die beiden Einstellungen oder das C#-Modell, fragt der Editor Hinweise und Marker neu.
  - Einstellungen › Datenansicht: die beiden Schalter.
- **Tests:** `SqlSchemaHintsTests` (Core, 60 Fälle: Namen, Literale, `TryGetLoadedDetails`, Hover, Hinweise, Marker, Editierdistanz); Standardwerte in `SettingsStoreTests`.

## E2E (2026-12-21)
Testinstanz mit eigenem Datenordner, eigener Container mit dem Beispielschema, verknüpftes Beispielmodell (Kopie im Scratchpad). Eingeschleuste Eingabe kam an (`Test-InjectedInput.ps1`).
- Enum-Hinweise: `a.STATUS = 'OFFEN'` → *Offen*, `k.KUNDENART IN (1, 3)` → *Privat*, *Behörde*; in einem zweiten SQL-Tab nur dessen eigene Hinweise (Provider je Modell).
- Marker: `k.NAMEE` (Meintest du NAME?), `KUNDN` (Meintest du KUNDEN?), `k.KundeId` (KUNDE_ID über die C#-Property), `a.stauts` klein geschrieben → Vorschlag `status`; `DUAL` ohne Marker.
- Hover mit echter Maus (zwei Bewegungen): Spalte mit Typ, Kommentar, Property und Enum-Werten; Tabelle mit Art und Entity.
- Quick-Fix: Strg+. (CDP-Taste) zeigt „Durch KUNDE_ID ersetzen“, echter Klick ersetzt, der Marker verschwindet.
- Einstellungen: beide Schalter per echtem Klick aus → Hinweise und Marker weg, ohne den Text zu ändern; wieder an → zurück.
- Log der Testinstanz: keine Warnungen oder Fehler.

## Vorschläge beim Bauen (nicht bestätigt)
- Oracle-eigene Namen, die nie markiert werden: `DUAL`, `DICT`, `DICTIONARY`, `TAB`, `TABS`, `COLS`, `CAT`, `OBJ`, `SYN`, `SEQ`, `IND`, `CLU`, `PLAN_TABLE`, `GLOBAL_NAME`, `PRODUCT_COMPONENT_VERSION` und die Präfixe `ALL_`, `USER_`, `DBA_`, `CDB_`, `V$`, `GV$`, `V_$`, `GV_$`, `X$`, `NLS_`, `SESSION_`, `ROLE_`.
- Pseudospalten, die nie markiert und nie nachgeschlagen werden: `ROWID`, `ROWNUM`, `LEVEL`, `NEXTVAL`, `CURRVAL`, `ORA_ROWSCN`, `COLUMN_VALUE`, `OBJECT_VALUE`, `OBJECT_ID`, `SYSDATE`, `SYSTIMESTAMP`, `USER`, `UID`, `CURRENT_DATE`, `CURRENT_TIMESTAMP`, `LOCALTIMESTAMP`, `DBTIMEZONE`, `SESSIONTIMEZONE`, `CONNECT_BY_ISLEAF`, `CONNECT_BY_ISCYCLE`, `NULL`, `TRUE`, `FALSE`.
- Grenze der Editierdistanz: eine Änderung bei Namen bis vier Zeichen, sonst zwei; Vertauschen zählt einfach.
- Bekannte Lücken des Caches (private Synonyme auf eigene Tabellen, Synonym-Ketten, unsichtbare Ziele öffentlicher Synonyme, INVISIBLE-Spalten) werden als Warnung hingenommen; der Schalter in den Einstellungen ist der Ausweg.
- Die Hinweise erscheinen nur mit verknüpftem C#-Modell (ohne Modell gibt es keine Enum-Werte).

## Offene Fragen
- Sollen unqualifizierte Spalten markiert werden, wenn das Statement genau eine Tabelle ohne Unterabfragen liest? (Backlog)
- Soll der Cache private Synonyme auf eigene Tabellen mitlesen, damit die Marker sie kennen? (Backlog)

## Nachtrag: Code-Review (2026-12-21)
Separater Reviewer (`/branch-code-review`), zwei Durchgänge plus Nachprüfung. Entscheidung des Nutzers: „Alle beheben“, nach dem zweiten Durchgang „Alle vier beheben“.
1. M – `EXTRACT(YEAR FROM SYSDATE)`/`TRIM(… FROM x)` galten als Tabellenverweis (Marker auf `SYSDATE`): behoben, `FROM` direkt in der Klammer von `EXTRACT`/`TRIM` beginnt keinen Verweis (betraf vorher schon Vervollständigung und Binds).
2. M – Marker kosteten im UI-Thread bis 0,7 s je Lauf (199 000 Zeichen, 17 000 Einträge): behoben – ein Zerlegen statt zwei, Vorschläge je Lauf einmal, Threadpool mit Versionszähler, nach Hinweisen nur bei neu gelesener Struktur (`SchemaCache.DetailsRead`), Hinweise ab 200 000 Zeichen aus.
3. M – die 3-s-Grenze galt je Tabelle: behoben, eine Frist je Hover bzw. Hinweis-Abruf (`SqlDetailReads`); SQL-reservierte Wörter liest das Hover nicht nach.
4. M – gescheiterte Strukturen las jeder Hinweis-Abruf neu: behoben, `SchemaCache.DetailsFailed` bis zum Erfolg genau dieser Tabelle oder „Schema neu laden“ (Vorschlag, nicht bestätigt).
5. K – Quick-Fix konnte nach einer Änderung falsche Zeichen ersetzen: behoben (`EditorMarker.FixFor`), im E2E nachgestellt.
6. K – unbeobachtete Fehler nach abgelaufener Wartezeit: behoben, das Laden wird beobachtet und entfernt sich bei Fehler selbst.
7. K – Autolinks aus Kommentaren im Hover, Code-Spans mit Backticks: behoben (jedes ASCII-Satzzeichen maskiert, Zaun länger als jede Backtick-Folge).
8. K – INVISIBLE-Spalten werden als unbekannt markiert: als bekannte Lücke in ADR 0071.
9. K – verrutschter Doc-Kommentar: behoben.
10. K (Regression aus 3) – unqualifizierte Spalte `TYPE` ohne Hover: behoben, nur SQL-reservierte Wörter (`OracleIdentifier.IsSqlReserved`).
11. K – Restkosten der Synonym-Suche, überholte Läufe rechneten zu Ende: behoben (`SchemaCache.FindSynonym`, Abbruch des alten Laufs).
12. K – mit ausgeschalteten Markern holte jeder Hinweis-Abruf den Text: behoben.
13. K – ADR ungenau zum gemerkten Fehlschlag: behoben.

Vorher schon da (nicht geändert): Hover und Vervollständigung hängen weiter an der Sprache und bekommen kein Abbruch-Token.

## Weitere Stellen im Code
Aus dem Index übernommen: `DataViewSettings`.
