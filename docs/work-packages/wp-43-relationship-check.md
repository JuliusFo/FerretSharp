# WP-43 Datenqualität der Beziehungen → Release 3.86.0

Branch `wp/43-relationship-check`. Ausgewählt mit dem Nutzer am 2026-10-14 aus einer Ideensammlung, am 2026-12-28 mit ihm auf den Stand nach WP-80, WP-87 und WP-109 gebracht. Baut auf dem Beziehungsgraphen auf (WP-42, released); erscheint als Bereich der Berichtsseite (WP-72, released). Die ganze Planung ist entschieden: Der Nutzer hat am 2026-12-28 auch die Vorschläge in den Abschnitten unten bestätigt („Alle bestätigen“). Offen ist nur, was unter „Zuerst messen“ steht.

## Planung

Bericht je Verbindung mit drei Blöcken: verwaiste Werte je Beziehung, unbekannte Enum-Werte, Sequenz-Drift.

**Entschieden (Nutzer, 2026-11-12):**
- **Den letzten Lauf je Verbindung speichern**, keine Historie – je Beziehung Zahl der Verwaisten und Zeitpunkt. Die Seite zeigt den letzten Stand sofort, ohne volle Scans über das VPN; ein neuer Lauf zeigt die Änderung zum vorigen („12 → 3“).

**Entschieden (Nutzer, 2026-12-28, zu den offenen Fragen):**
- **Auch ohne verknüpftes C#-Modell:** Die Berichtsseite zeigt dann weiter den Hinweis zum Verknüpfen und darunter „Datenqualität“; nur die Enum-Prüfung entfällt.
- **Vermutete Beziehungen (WP-87) werden mitgeprüft**, als eigene, gekennzeichnete Gruppe; verwaiste Werte zeigen dort auch, ob die Vermutung trägt. Tabellen sind vorausgewählt, Views als Quelle abgewählt und zuschaltbar.
- **Beziehungen der Audit-Tabellen auslassen** (Basiszeile und übernommene, `ForeignKeyInfo.Audit`): Verwaiste Werte sind dort normal, sobald eine Zeile gelöscht wurde. Eine Zeile im Bereich sagt, dass sie ausgelassen sind.
- **Von den Constraints nur Fremdschlüssel**, die nicht garantiert sind (DISABLED oder NOVALIDATE); PK, UK und CHECK nicht.
- **Eigene Session** wie bei den beobachteten Tabs (WP-109), offen nur während der Prüfung. Nicht `ActiveConnection.Reads`, wie WP-44 es vorsah: Daran hängen inzwischen auch Daten-Diff und Zeitreise, die hinter langen Scans warten würden.
- **Der Sequenz-Drift-Check gehört dazu**, als Block je Verbindung.
  - Zuordnung Sequenz → Spalte: Identity, `DEFAULT seq.NEXTVAL` und Trigger – ein Trigger nur, wenn er genau eine Sequenz benutzt und die Tabelle einen einspaltigen Zahlen-PK hat, als „vermutet“ gekennzeichnet. Die übrigen Sequenzen stehen als „nicht zugeordnet“ da; keine Zuordnung von Hand.
  - Die Warnung im Kopierdialog von WP-42 kommt später (`docs/backlog/grid.md`).

### Verwaiste Werte
- **Geprüft werden** Beziehungen des C#-Modells ohne Constraint, vermutete und nicht garantierte FKs. Welche FKs das sind, weiß der Schema-Cache schon (`ForeignKeyInfo.Enforced`); ob DISABLED oder NOVALIDATE, steht erst in den Details der Tabelle.
- **Zählen ohne neues SQL:** `IDataAccess.CountAsync` mit dem Beziehungsfilter „hat keine“ (WP-80, ADR 0076) und „ist nicht NULL“ auf allen Spalten des FK – ein FK mit NULL zählt beim Filter als „hat keine“. Dazu einige Beispielwerte.
- **„Zeilen zeigen“** öffnet einen Tab mit denselben Filtern (`ShellState.OpenFiltered`), ohne Grenze.
- **„Constraint anlegen“** bei 0 Verwaisten: Der Knopf steht für Beziehungen des Modells schon auf der Berichtsseite („Beziehungen nur im Modell“, `ReportPage.CreateConstraint` → `TableTab.RequestForeignKey`, `small-model-fk-constraint.md`), der Bericht nimmt denselben Weg. Er erkennt nur den Primärschlüssel als Gegenseite; Unique Keys liest der Schema-Cache nicht für das ganze Schema, sie bräuchten die Details der Zieltabelle. Nicht bei Views.
- **„Aktivieren …“** bei einem nicht garantierten FK mit 0 Verwaisten (Entscheidung des Nutzers, 2026-12-28, zum Mockup): `ALTER TABLE … ENABLE VALIDATE CONSTRAINT …`, neu in `OracleDdl`, über den Schemaweg mit Vorschau und Bestätigung wie die Sequenz-Korrektur. Oracle prüft dabei alle Zeilen noch einmal; ist inzwischen eine verwaiste dazugekommen, scheitert es (ORA-02298) und der FK bleibt, wie er war – die Bestätigung sagt es.

### Unbekannte Enum-Werte
- Die verschiedenen Werte der Spalte gegen `ValueTable` des Modells prüfen. Kombinationen eines Flags-Enums sind gültig, nicht nur seine einzelnen Werte; NULL ist kein Befund.
- „Zeilen zeigen“ filtert mit `IN` auf die gefundenen unbekannten Werte.

### Sequenz-Drift
- **Befund:** Der nächste Wert liegt nicht über `MAX(<Spalte>)` – nach Importen oder dem Teilgraph-Kopieren (WP-42 übernimmt Schlüssel 1:1); sonst kommt ORA-00001 erst beim nächsten INSERT der App. `MAX` über den PK-Index ist billig (`INDEX FULL SCAN (MIN/MAX)`).
- **Neu zu lesen**, heute liest FerretSharp Sequenzen nur für die Rechte: Stand und Schrittweite (`ALL_SEQUENCES`), Sequenz einer Identity-Spalte (`ALL_TAB_IDENTITY_COLS`), Abhängigkeit Trigger → Sequenz (`ALL_DEPENDENCIES`). `NEXTVAL` nie abfragen: Es zählt die Sequenz hoch.
- **Zuerst messen:** Was `LAST_NUMBER` bei Sequenzen mit Cache bedeutet (vermutlich das Ende des Cache-Blocks, nicht der nächste Wert) und ob ein Drift dadurch verborgen bleibt. Absteigende Sequenzen und `CYCLE` auslassen oder nennen.
- **Korrektur** als DDL über `OracleDdl` und den Schemaweg, von FerretSharp selbst ausgeführt nach Vorschau und Bestätigung, nicht nur als Skript gezeigt: `ALTER SEQUENCE … RESTART START WITH n` (18c+), bei Identity `ALTER TABLE … MODIFY … GENERATED … START WITH LIMIT VALUE`. Bei einer vermuteten Zuordnung sagt die Bestätigung, dass sie vermutet ist.

### Lauf, Speichern, Anzeige
- **Platz:** ein Bereich „Datenqualität“ der Berichtsseite (Idee des Nutzers 2026-11-03) mit eigenem „Prüfen“ – die übrigen Bereiche der Seite kosten keine Abfragen.
- **Kosten:** volle Scans großer Tabellen über das VPN – Auswahl der Schemas und Beziehungen, je Beziehung abbrechbar, Laufzeit sichtbar. Auf Prod erlaubt (nur lesend).
- **Gespeichert** werden nur Zahlen und Zeitpunkte, keine Werte; die Beispielwerte gelten bis zum Schließen der App, danach zeigt sie „Zeilen zeigen“ oder ein neuer Lauf. Eine eigene Datei je Verbindung; sie bekommt eine Zeile in `docs/architecture.md` 1.7 und gehört nicht in den Cache-Ordner: Die vorige Zahl lässt sich nicht neu lesen. Löschen der Verbindung löscht sie.
- Beim Bauen die Hinweise anpassen, dass WP-43 `Reads` übernimmt: Kommentar in `ReadSession.cs`, `docs/architecture.md` (Daten-Diff).

## Bauplan (Nutzer, 2026-12-28: „Plan umsetzen“)
Vor dem Start gemessen: `LAST_NUMBER` ist das Ende des Cache-Blocks, einen lesbaren Weg zum nächsten Wert gibt es nicht. Mit dem Plan bestätigt, abweichend von der Planung oben:
- Ein eigenes Statement je Beziehung statt `CountAsync`: Zahl und Beispiele aus einem Scan.
- Je ein Häkchen für den Enum- und den Sequenz-Block.
- Umgewandelte Bools werden wie Enums geprüft.
- Sequenzen nur im eigenen Schema; gemeldet wird nur ein sicherer Rückstand, der Hinweis auf den Cache steht unter der Liste.
- „vorher 12“ gibt es bis zum Schließen der App, gespeichert ist nur der letzte Stand.

## Gebaut (ADR 0077)
- **Core `Quality/`:** `CheckedRelations` (welche Beziehungen, ohne garantierte und ohne Audit-Tabellen), `CheckedColumns` (Enum-Spalten der Tabellen), `KeySequences` mit `SequenceFacts` und `SequenceFinding` (Zuordnung, „sicher zurück“, neuer Startwert), `QualityReads` (die Abfragen), `QualityFilters` („Zeilen zeigen“), `QualityDdl`, `QualityStore`.
- **Abfragen:** `QueryBuilder.Quality.cs` (`BuildOrphans`, `BuildDistinct`, `BuildMaxima` – bis 50 Tabellen je Statement, scheitert eines, Tabelle für Tabelle), `OracleSchemaReader.Sequences.cs` (`GetSequencesAsync`, drei Roundtrips).
- **Session:** `ActiveConnection.CheckReads`, `ReadSession.ReadSchemaAsync`.
- **DDL:** `OracleDdl.EnableConstraint`, `RestartSequence`, `RestartIdentity`; Schrittarten `EnableConstraint`, `RestartSequence`.
- **UI:** `QualityService` (scoped: Auswahl, Lauf, Ergebnisse, Speichern spätestens alle 30 s), `QualityRows`, `ReportView` (Suche, Schema, „nur Befunde“, Gruppen), `ReportQuality`, `QualityFixDialog` mit `DdlDraftPanel`; auf der `ReportPage` fünfte Kachel und Bereich, auch ohne Modell. Einträge mit Befund stehen oben, während eines Laufs bleibt die Reihenfolge.
- Abweichung vom Mockup: Ob ein FK abgeschaltet oder nur nie geprüft ist, steht nicht an der Zeile – der Schema-Cache kennt nur `Enforced`.

## Tests
- Core `CheckedRelationsTests`, `KeySequencesTests`, `QualityReadsTests`, `QualityStoreTests`; UI `QualityServiceTests`, `ReportQualityTests`; Integration `DataQualityTests` (die Zahl ist die des Filters – NULL im zusammengesetzten Schlüssel, `VARCHAR2` gegen `CHAR` –, Zuordnung samt Audit-Trigger, beide Korrekturen, Cache-Block).

## E2E (2026-12-28)
Eigene Instanz und eigener Container mit verknüpftem Beispielprojekt, dazu eine Verbindung ohne Modell und eine gesperrte als Prod.
- Geändert nach dem Ansehen: Abstände in den Zeilen, Innenabstand des Dialogs, lange Wörter in den schmaleren Kacheln.
- Mit echter Windows-Eingabe: Häkchen einer Zeile und einer Gruppe, Zuklappen, „nur Befunde“, „Zeilen zeigen“; die Dialoge per CDP. Nicht geprüft: Lauf über ein echtes VPN, ein Schema mit Hunderten Beziehungen.

## Nachtrag: Code-Review (2026-12-28)
Eigener Reviewer-Agent über `0f069193..e920a22f`, zwölf Befunde (einer S, zwei M, neun K); Nr. 7 war als M gemeldet und ist nach der Messung ein K, die übrigen sind am Code oder an der Datenbank bestätigt. Entscheidung des Nutzers: „Alle beheben – Alle zwölf mit Tests, danach zweiter Durchgang des Reviewers und Vorlage“.
1. S – „Korrigieren …“ rechnete mit den Zahlen der Prüfung und stellte eine inzwischen weitergesetzte Sequenz zurück: behoben, `QualityService.RecheckAsync` liest sie beim Klick neu (auf `Reads`, also auch neben einem Lauf), der Dialog nennt den Zeitpunkt; liegt sie nicht mehr zurück, kommt nur eine Meldung.
2. M – `LAST_NUMBER` wurde vor den Höchstwerten gelesen, auf Prod aus dem Snapshot des vorigen Scans (gemessen): behoben, ein Rückstand wird danach noch einmal gelesen, `ReadSession.ReadSchemaAsync` beginnt einen neuen Snapshot.
3. K – Angebot trotz einer nicht lesbaren Tabelle: behoben, `StartWith` ist dann null.
4. K – Skalierbare Sequenzen galten immer als zurück (gemessen: 1011770…01 bei `LAST_NUMBER` 21): behoben, nicht verglichen.
5. K – Der neue Start verließ die Zahlenreihe bei `INCREMENT BY` ungleich 1: behoben, auch bei Identity (dort mit ausgeschriebenem Start statt `LIMIT VALUE`).
6. K – „Aktivieren …“ für FKs von Views, das DDL scheitert dort immer (gemessen): behoben.
7. K – Die Identity-Korrektur setzt laut Oracle-Doku Schrittweite und Cache zurück; Oracle 23 behält sie (gemessen), 19c nicht gemessen: beide stehen jetzt im Statement, der Dialog nennt die Tabellensperre. `MINVALUE`/`MAXVALUE` und `ORDER` kamen im zweiten Durchgang dazu.
8. K – Fehler beim Lesen der Höchstwerte fehlten im Log: behoben.
9. K – Eine beim Laden gesperrte Datei verlor ihre alten Zahlen: behoben, zusammengeführt.
10. K – Kein Test hielt fest, dass Trennen `CheckReads` schließt: ergänzt.
11. K – `QualityService` fehlte in `ui-state.md`: ergänzt.
12. K – Zwei Kommentare am falschen Ort bzw. mit falschem Namen: behoben.

`SCALE_FLAG` in `ALL_SEQUENCES` ist nur gegen Oracle 23 geprüft; laut Oracle-Referenz gibt es die Spalte auch in 12.2 und 19c.

### Zweiter Durchgang (über die Fixes, sieben Befunde)
Entscheidung des Nutzers: „Alle beheben – Alle sieben mit Tests, dann dritter Durchgang nur über diese Korrekturen“.
- N1 (M) – „Korrigieren …“ las unsichtbar, ohne Abbruch und auf `Reads`, also hinter einem Daten-Diff: behoben, Anzeige mit „Abbrechen“ an der Zeile und im Dialog, Ende beim Verlassen der Seite. Gelesen wird auf der Check-Session; **Abweichung von der Entscheidung „nicht `ActiveConnection.Reads`“:** nur solange eine Prüfung läuft, die die Check-Session minutenlang halten kann, nimmt dieser eine kurze Blick `Reads`. Das zweite Lesen holt nur die Zahlen (`GetSequenceNumbersAsync`).
- N2 (K) – Gerettete Zahlen einer gesperrten Datei überlebten nur ein Speichern: behoben, der Store mischt sie bei jedem Schreiben bei, bis jemand die Datei wieder liest.
- N3 (K) – Ein nicht lesbarer Höchstwert hieß „liegt nicht mehr zurück“: behoben, der Fehler wird gezeigt, der Befund bleibt; eine gelöschte Sequenz wird als solche gemeldet.
- N4 (K) – Ein spätes Ergebnis ersetzte einen inzwischen offenen Dialog und brach dessen DDL ab: behoben, die übrigen Angebote sind solange gesperrt, ein offener Dialog wird nie ersetzt.
- N5 (K) – Der Startwert alterte im offenen Dialog weiter: behoben, `DdlDraftPanel.BeforeRun` fragt nach der Bestätigung noch einmal; passt das Statement nicht mehr, läuft nichts, und der Dialog zeigt das neue.
- N6 (K) – `MINVALUE`, `MAXVALUE` und `ORDER` einer Identity-Spalte: ausgeschrieben, wo sie vom Standard abweichen.
- N7 (K) – ADR und Architektur nannten `Reads` nicht: ergänzt.

### Dritter Durchgang (über N1–N7, drei Befunde, kein S oder M)
Entscheidung des Nutzers: „Beheben und pushen – Alle drei mit Tests beheben, dann pushen und die CI bis grün begleiten“.
- D1 (K) – Wer die Seite nach einer erfolgreichen Korrektur verließ, brach das Nachlesen ab, und die Sequenz stand weiter als zurück da: behoben, sie gilt mit dem Lauf als korrigiert (`QualityService.CorrectedAsync`), das Nachlesen frischt nur auf.
- D2 (K) – „Prüfen“ blieb klickbar, während eine Sequenz gelesen wird, die dann hinter dem ersten Scan wartete: behoben, solange gesperrt.
- D3 (K) – Schutzstellen ohne Test (geschlossener Dialog und gesperrter Workspace während `BeforeRun`, Abbruch beim Schließen und Verlassen): ergänzt.
