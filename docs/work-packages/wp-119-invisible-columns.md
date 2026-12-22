# WP-119 INVISIBLE-Spalten (geplant)

Branch `wp/119-invisible-columns`. Größe: groß (Schätzung von Claude): Der Kern ist klein, die neue Eigenschaft berührt aber fast jeden Verbraucher der Spaltenliste. Eigenes Paket (Entscheidung des Nutzers, 2026-11-12, beim Start von WP-85). Braucht kein anderes Paket. Befund A17 aus dem Gesamt-Review 3.31.0.

Zuschnitt, Regeln und Empfehlungen sind Vorschlag (nicht bestätigt), soweit sie nicht unter „Entschieden“ stehen.

## Planung

### Ausgangslage (am Code geprüft, 2026-12-22)
Drei Abfragen filtern `hidden_column = 'NO'`: `ColumnsSelect` und `KeyNamedColumnsSql` (`OracleSchemaReader.cs`), `SchemaColumnsSql` (`OracleSchemaReader.Snapshot.cs`). Alles andere liest `TableDetails.Columns` bzw. `ObjectSnapshot.Columns`. Folgen heute:
- **Neue Zeile scheitert:** Ist die unsichtbare Spalte NOT NULL ohne Default, endet jedes INSERT aus dem Grid mit ORA-01400 auf eine Spalte, die FerretSharp nicht zeigt.
- **Werte gehen still verloren:** Kopieren in eine andere Verbindung (WP-42), INSERT-Export und Zurückholen gelöschter Zeilen (WP-78) lassen die Spalte ohne Hinweis weg; Daten-Diff und beobachtete Tabs sehen ihre Änderungen nicht.
- **Vergleich und DDL sind falsch:** Der Vergleich meldet zwei Tabellen als gleich, obwohl die Spalte fehlt. Für eine View mit unsichtbarer Spalte schreibt er ein `CREATE VIEW` mit zu wenigen Namen in der Spaltenliste.
- **Fehlalarme:** Eine Property auf eine unsichtbare Spalte gilt als „Spalte fehlt“ (`PropertyWithoutColumn`), im SQL-Editor bekommt der Name eine Warnung (ADR 0071). FK-Sprünge über die Spalte sind gesperrt (`FkColumnMissing`).
- **Audit:** Änderungen an der Spalte protokolliert eine Audit-Tabelle nicht, und nichts sagt es.

### Gemessen gegen Oracle 23 (eigener Container, 2026-12-22)
- **`USER_GENERATED = 'YES'` ist der richtige Filter.** Mit `NO` stehen dort: Spalten nach `SET UNUSED` (`SYS_C…$`), funktionsbasierte und DESC-Indizes, erweiterte Statistiken, Objekt- und XMLTYPE-Speicher, `ORA_ARCHIVE_STATE` (Row Archival), die Spalten von `PERIOD FOR` und die von Immutable Tables. `HIDDEN_COLUMN` allein reicht also nie. Ältere Versionen sind nicht gemessen.
- `COLUMN_ID` ist NULL, `INTERNAL_COLUMN_ID` gesetzt. `VISIBLE` hängt die Spalte **ans Ende** der Reihenfolge, auch wenn sie vorher vorne stand.
- `SELECT *`, `%ROWTYPE`, `INSERT` ohne Spaltenliste und `CREATE TABLE … AS SELECT *` sehen sie nicht; ausdrücklich genannt geht alles, auch `:new.B` im Trigger, PK, FK, Index und Kommentar.
- Wortstellung: `INVISIBLE` steht direkt hinter dem Typ, vor `DEFAULT`, `GENERATED …` und `NOT NULL` (sonst ORA-00907 bzw. ORA-03076). `MODIFY` der Sichtbarkeit geht nur allein (ORA-54046), auch für Identity- und virtuelle Spalten; mehrere Spalten in einem `MODIFY` gehen. Typ, Default und Name lassen sich danach getrennt ändern, die Spalte bleibt unsichtbar.
- Grenzen: mindestens eine sichtbare Spalte (ORA-54039), keine temporären Tabellen (ORA-54042). Eine View bekommt die Eigenschaft nur in ihrer Spaltenliste (`CREATE VIEW v (a, b INVISIBLE)`), im Text der Abfrage steht sie nicht; `ALTER VIEW` kann sie nicht ändern.
- Nach einem Wechsel der Sichtbarkeit scheitert `AS OF` auf einen Stand davor (ORA-01466) – wie nach anderem DDL.

### Kern
- **Eine Liste, ein Kennzeichen:** `ColumnInfo.IsInvisible`, gelesen über `user_generated = 'YES'`. Keine zweite Liste: Jeder Verbraucher sieht die Spalte, und nur wer sie nicht zeigen will, filtert. Umgekehrt fiele jeder vergessene Verbraucher wieder still aus.
- **Reihenfolge:** Tabellen erst die sichtbaren nach `COLUMN_ID`, dann die unsichtbaren nach `INTERNAL_COLUMN_ID`; „#“ zeigt für sie „–“. Views nach `INTERNAL_COLUMN_ID`, weil die Spaltenliste zur Abfrage passen muss.
- **Eine Regel für „zeigt man sie von sich aus?“** an einer Stelle im Core: ja, wenn sie zum Primärschlüssel gehört oder Pflicht ist (NOT NULL ohne Default, nicht Identity oder virtuell), sonst nein. Grid, Formular, Agent und Modell-Bericht fragen dieselbe Regel.
- **Zeilenschlüssel:** Ein PK über eine unsichtbare Spalte wird wieder Row-Key statt ROWID (`GetDetailsAsync`; `A_table_whose_primary_key_is_on_an_invisible_column_…` ändert sich entsprechend).

### Verbraucher

| Bereich | Vorschlag |
|---|---|
| Grid (`TableGridColumns`, `ColumnPinning`) | Ausgeblendete Spalten gehen gar nicht erst an AG Grid; die IDs `c0…` bleiben Schema-Indizes. So bleiben Markieren, Kopieren und Tasten unberührt. Gelesen werden sie immer mit (Umschalten ohne Abfrage, Vergleich der ganzen Zeile bei ROWID). |
| Kopf, Inspektor, Ansicht „Spalten“ | Kennzeichen „unsichtbar“; die Ansicht „Spalten“ zeigt immer alle, `INVISIBLE` unter den Eigenschaften. |
| Filter, Sortierung, Spaltensuche | Bieten sie gekennzeichnet an; der Sprung zu einer ausgeblendeten Spalte blendet sie ein. |
| Formular, Zeilenvergleich | Zeigen sie immer, am Ende und gekennzeichnet. |
| Tabelle kopieren, CSV, Excel | Nur, was das Grid zeigt; INSERT immer alle. Übertragen aus der Entscheidung zu „Spalten ausblenden“ (`docs/backlog/grid.md`). |
| Kopieren in andere Verbindung, Daten-Diff, Zurückholen | Nehmen sie mit; Nachtrag zu ADR 0048. |
| „Im SQL-Editor öffnen“ | Aus der Filterleiste `SELECT t.*, t."B"`, wenn der Tab die Spalte zeigt. Das Explorer-Menü bleibt bei `SELECT *` (kennt die Spalten nicht). |
| Vervollständigung, Hover, Marker | Kommen über die Liste von selbst, mit „unsichtbar“ im Detail; die Lücke in ADR 0071 entfällt. |
| Vergleich (`CompareDefinitions`, `SchemaDiff`, `DdlWriter`) | `INVISIBLE` in der Definition; zählt nicht zur Spaltenreihenfolge. View-DDL mit `INVISIBLE` in der Spaltenliste. |
| DDL (`OracleDdl`, `ColumnChange`, `DdlScript.Stage`) | `INVISIBLE` hinter dem Typ; eigener Schritt für die Sichtbarkeit nach `AddColumn` (sonst ORA-54039, wenn die letzte sichtbare Spalte ersetzt wird). Warnung bei `VISIBLE`: Die Spalte steht danach am Ende. |
| Rollout (`TableRollout`) | Regel in `Onto`, `Take`, `SameDefinition`, `Describe` und `Reach`: Ein Wechsel der Sichtbarkeit ist „ändernd“, er bricht `SELECT *` und `INSERT` ohne Spaltenliste. Eine neue unsichtbare Spalte mit NULL oder Default bleibt „erweiternd“. |
| Vermutete Beziehungen (WP-87) | `KeyNamedColumnsSql` mit demselben Filter; keine neue Version des Schema-Caches nötig. |

### Fallen
- **„Seit dem letzten Besuch“ (WP-47):** Der gesehene Stand hält `ColumnInfo` in `schema/<id>.seen.json`. Nach dem Update gälte jede unsichtbare Spalte einmal als neu. Vorschlag: einen gesehenen Stand der alten Version einmal verwerfen, mit eigener Versionsnummer – der Schema-Cache daneben bleibt gültig.
- **Kopien aus `new ColumnInfo(…)`** verlieren das Kennzeichen still: `DesignColumn.ToColumn`, `AuditTemplate.TableFor` (dort gewollt), `InsertExport.ForTable`. Dazu `DesignColumn.Same`/`CopyFrom` und `TableRollout.SameDefinition`: Ohne die neue Eigenschaft gilt eine Änderung als keine.
- **Pflichtspalte und Kopierplan:** `SubgraphCopyPlanner` meldet eine unsichtbare Pflichtspalte des Ziels künftig vorher statt mit ORA-01400.
- **Nicht teilbar in „lesen“ und „DDL“:** Sobald die Liste die Spalten liest, schriebe der Vergleich sie ohne Kennzeichen als sichtbar. Kleiner wird das Paket nur ohne Umschalten im Designer (Entscheidung 2: mit Umschalten).

### Entschieden (Nutzer, 2026-12-22)
1. **Grid:** Unsichtbare Spalten sind ausgeblendet, mit einem Schalter „N unsichtbar“ neben der Spaltensuche (nur bei Tabellen mit solchen Spalten), je Tab gespeichert. Schlüssel und Pflichtspalten sind immer sichtbar.
2. **Designer:** Ein Häkchen „unsichtbar“ je Spalte, auch für Identity und virtuelle; gesperrt bei temporären Tabellen, Problem statt DDL bei der letzten sichtbaren Spalte.
3. **Audit:** Unsichtbare Spalten der Basistabelle werden mitgeschrieben, als gewöhnliche sichtbare Spalten der Audit-Tabelle. Bestehende Audit-Tabellen solcher Tabellen gelten nach dem Update als veraltet.
4. **C#-Modell:** Eine unsichtbare Spalte ohne Property wird nur gemeldet, wenn sie Pflicht ist (dann scheitert ein INSERT über EF); sonst weder im Bericht noch in „C#-Modell weicht ab“, und „Entity aus Tabelle“ lässt sie als Kommentar weg. Eine Property, die es gibt, wird in jedem Fall zugeordnet.
5. **Agenten:** `describe_table` nennt die Spalte mit Kennzeichen, `query_table` liefert sie nur, wenn der Agent sie nennt oder sie Schlüssel oder Pflicht ist; „Spalten ausblenden“ der Verbindung gilt unverändert zuerst.

### Nicht dabei
- `ORA_ARCHIVE_STATE` und andere vom System versteckte Spalten anzeigen.
- „Spalten ausblenden“ nach Wahl (`docs/backlog/grid.md`). Der Weg im Grid (nur gezeigte Spalten übergeben) wird aber so gebaut, dass es darauf aufsetzen kann.

### Reihenfolge und Prüfung
1. Core: lesen, Kennzeichen, Regel, Reihenfolge; DDL, Vergleich, Designer-Plan, Rollout, Audit; Export, Kopieren, Agent, Modell.
2. UI: Grid mit Schalter, Kopf und Inspektor, Formular, Ansicht „Spalten“, Designer; Texte in Englisch und Deutsch.
3. Integrationstests: eine Tabelle je Art versteckter Systemspalte (keine darf auftauchen), PK über eine unsichtbare Spalte, neue Zeile mit unsichtbarer Pflichtspalte, View mit unsichtbarer Spalte in der Mitte, das erzeugte DDL einmal ausgeführt und zurückgelesen.
4. Doku: neues ADR (eine Liste mit Kennzeichen, `USER_GENERATED`), Nachträge zu ADR 0048 und 0071, `docs/architecture.md` 1.3, die Zeile „Row-Key“ in `.claude/rules/oracle.md`, `docs/features.md`, `CHANGELOG.md`.
