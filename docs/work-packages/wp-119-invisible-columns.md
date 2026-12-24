# WP-119 INVISIBLE-Spalten → Release 3.84.0

Branch `wp/119-invisible-columns`. Größe: groß (Schätzung von Claude): Der Kern ist klein, die neue Eigenschaft berührt aber fast jeden Verbraucher der Spaltenliste. Eigenes Paket (Entscheidung des Nutzers, 2026-11-12, beim Start von WP-85). Braucht kein anderes Paket. Befund A17 aus dem Gesamt-Review 3.31.0.

ADR 0072. Der Nutzer hat die fünf Entscheidungen und den Bauplan am 2026-12-22 bestätigt, dazu drei Festlegungen: Tabelle kopieren, CSV und Excel nehmen, was das Grid zeigt (INSERT alle Spalten); ein Wechsel der Sichtbarkeit ist beim Rollout „ändernd“; Formular und Zeilenvergleich zeigen unsichtbare Spalten immer, am Ende und gekennzeichnet.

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

## Gebaut
- **Core, lesen:** `ColumnInfo.IsInvisible` und `NeedsValue`, `TableDetails.ShownByDefault`/`ShownColumns`; `OracleSchemaReader` liest über `USER_GENERATED = 'YES'`, `InOrder` sortiert (Tabelle: unsichtbare hinten, View: Reihenfolge der Abfrage).
- **Core, DDL:** `OracleDdl.ColumnDefinition`/`ModifyVisibility`/`CreateView` mit `INVISIBLE` in der Spaltenliste, `DdlStepKind.MakeVisible`/`MakeInvisible`, `ColumnChange.Steps`; `CompareDefinitions`, `SchemaDiff` und `DdlWriter` (eine View, die sich nur in der Sichtbarkeit unterscheidet, wird ersetzt; unsichtbare Spalten zählen nicht zur Reihenfolge); `TableDesign` (Probleme für die letzte sichtbare Spalte und temporäre Tabellen, Warnungen), `TableRollout`.
- **Core, Verbraucher:** `DelimitedExport`, `CopiedTable`, `ExportColumn.Raw` und `PresentedExport` nehmen die gezeigten Spalten; `QueryBuilder.BuildSelectStar` nennt gezeigte unsichtbare Spalten hinter `t.*`; `ClrModelMapping`, `EntityCode`, `AgentToolbox` nach den Entscheidungen; `SchemaStateStore.CurrentSeenVersion`.
- **UI:** `GridColumn.Hidden`/`Invisible`, `TableTab.ShowInvisible` (gespeichert in `TabState`), Schalter in `TabView`, `FerretGrid.ShowInvisibleAsync`; `updateColumns` in `grid.js` blendet ein und aus; `InvisibleBadge` in Spaltenliste, Formular, Zeilenvergleich und Inspektor; Häkchen in `TableDesigner`/`DesignColumn`.
- **Tests:** Core `InvisibleColumnTests`, UI `InvisibleGridColumnsTests` und `TabViewTests`, Integration `InvisibleColumnTests` (das DDL von Designer und Vergleich ausgeführt und zurückgelesen).

## Abweichungen und Vorschläge (nicht bestätigt)
- **Das Grid bekommt alle Spalten und blendet aus** (AG Grids `hide`), statt nur die gezeigten zu bekommen wie geplant: Umschalten braucht so keine Abfrage, und Markieren, Kopieren und Tasten in `grid.js` rechnen ohnehin mit den angezeigten Spalten.
- **„Im SQL-Editor öffnen“ im Explorer-Menü** nennt unsichtbare Spalten, wenn ein Tab der Tabelle sie zeigt (geplant war nur die Filterleiste).
- **Sortierung nach einer Spalte, die danach ausgeblendet wird,** bleibt; der Kopf mit dem Pfeil ist dann nicht zu sehen.
- **Nicht gekennzeichnet:** Abfrage-Entwurf, Index- und Constraint-Auswahl zeigen unsichtbare Spalten wie jede andere.

## E2E (2026-12-22, Testinstanz mit eigenem Container)
- **Befunde, behoben:**
  - Wurde eine Spalte ausgeblendet, während eine Zelle in ihr bearbeitet wurde, ging der getippte Wert verloren → `FerretGrid.ShowInvisibleAsync` beendet die Eingabe vorher (`finishEdit`); wird der Wert abgelehnt, bleiben die Spalten stehen.
  - Eine markierte Spalte blieb nach dem Ausblenden markiert, Ctrl+C nahm sie statt der gewählten Zeilen → `clearMarksAfterHiding` in `grid.js`.
  - Mit der Spalte „INVISIBLE“ lag das ✕ im Designer bei 1440 px außerhalb des Bildes → Kommentarspalte darf schmaler werden.
- Mit echtem Mausklick geprüft: der Schalter; das Übrige per CDP. Nicht im E2E: Rollout, Vergleich, Audit, Export in Dateien und der MCP-Server (dort nur Unit- und Integrationstests).

## Nachtrag: Code-Review (2026-12-22)
Getrennter Reviewer (Agent), zwei Durchgänge. Entscheidung des Nutzers zu beiden: „Alle beheben“, also auch die Empfehlungen zu den Fragen: keine Property für eine entbehrliche unsichtbare Spalte im Designer (3), der Schalter zählt bei einem Vorschau-Tab als berührt (5).

**Erster Durchgang**
1. M – Alle sichtbaren Spalten löschen und im selben Lauf eine andere sichtbar machen oder anlegen scheiterte mitten im Lauf (ORA-12983), nachdem gelöschte Constraints schon committet waren. Behoben: Problem im Designer (`VisibleColumnStays`), auch für „alle löschen und neue anlegen“ (vorher schon so).
2. M – Eine sichtbare virtuelle Spalte wurde vor der unsichtbaren angelegt, aus der sie rechnet (ORA-00904). Behoben: `ColumnChange.InAddOrder` in `AddColumnsScript` und `DdlWriter`. `CREATE TABLE` nimmt den Vorwärtsbezug (gemessen).
3. K – Der Designer bot eine Property für eine entbehrliche unsichtbare Spalte an. Behoben: `ColumnInfo.CanStayUnknown`, `ColumnChange.ConcernsProject`, Notiz statt Property.
4. K – Der Schalter, geklickt während das Grid entsteht, blieb ohne Wirkung. Behoben: Abgleich nach dem Erzeugen.
5. K – Ein Vorschau-Tab mit umgelegtem Schalter wurde vom nächsten Sprung ersetzt. Behoben.
6. K – Bei Views standen unsichtbare Spalten in Formular und Zeilenvergleich nicht am Ende. Behoben in `ColumnPinning.DisplayOrder`, also auch im Grid.
7. K – Ein CSS-Kommentar stand über der falschen Regel. Behoben.
8. K – Der CHANGELOG sagte nicht, dass sensible unsichtbare Spalten für Agenten auszublenden sind. Ergänzt.
- Verworfen: Materialized Views mit unsichtbarer Spalte. Oracle 23 lehnt jeden Weg dorthin ab (`ALTER MATERIALIZED VIEW` und Spaltenliste ORA-00907, `ALTER TABLE` auf den Container ORA-54042, `ON PREBUILT TABLE` ORA-42067).
- Vorher schon da: `ModelReport` und `SubgraphCopyPlanner` nehmen `NeedsValue` statt eigener Regeln; `ModelHostProcessTests` flackert gelegentlich (Backlog, Tests und Werkzeuge).

**Zweiter Durchgang** (nur die Fixes)
1. M – Das Lesen des ganzen Schemas lässt den Text der Defaults weg: Der Modell-Bericht hielt jede NOT-NULL-Spalte mit Default für eine, die ein INSERT braucht, auch sichtbare (vorher schon so). Behoben: `DEFAULT_LENGTH` und `ColumnInfo.DefaultNotRead`. Dazu zählt ein per `DEFAULT NULL` entfernter Default (Text `null`) nicht mehr als Default. **Offen:** Beim Lesen des ganzen Schemas ist dieser Fall nicht zu erkennen.
2. K – Der Abgleich aus 4 konnte ein nötiges Neuladen nach dem C#-Modell verschlucken. Behoben: Er läuft vor den anderen Abgleichen (ohne eigenen Test).
3. K – Der Reiter „C#“ des Designers zählte Spalten ohne Property mit. Behoben.
4. K – Eine gelöste angeheftete Spalte einer View stand im Grid anders als nach dem nächsten Öffnen. Behoben: `releasedAt` in `gridSelection.js`.

**CI:** Rot war zuerst ein alter Test in `DetailPaneViewTests`: Er klickte „neu laden“, während das zweite Laden noch lief. Mit verlangsamtem Laden nachgestellt, er wartet jetzt auf dessen Ende.
