# R19 Fehler, Struktur, Tests und Doku nach dem Tiefen-Review von Schema-Vergleich und Audit → Release 3.84.0
Teil A bis D des Tiefen-Reviews (`docs/reviews/review-3.83.0-schema-compare-audit.md`) in **einem** Paket. Auftrag des Nutzers (2026-12-24): „Alles wie vorgeschlagen — Teile A bis D in einem Paket, Fragen 1 bis 5 nach meinen Vorschlägen; nichts gepusht“. Branch `wp/r19-review-schema-compare-audit` mit dem Review vorne. Die Entscheidungen zu den Fragen stehen im Review.

## Teil A und B
**Der Vorschlag läuft so, wie Oracle ihn nimmt (A4–A9, A12, A16, A18, A19, A38, A41–A43, A57; B1)**
- `DdlWriter` neu aufgebaut: Er führt den Zustand der Indizes mit, nutzt einen vorhandenen Index für einen Schlüssel (`IndexAdvice.BacksKey`) und schreibt `KEEP INDEX`/`DROP INDEX` ausdrücklich. Fremdschlüssel fallen in einer eigenen ersten Stufe (`DdlStepKind.DropForeignKey`).
- Ein geänderter Check kommt erst unter vorläufigem Namen dazu; der alte geht erst danach, dann wird umbenannt. Verletzt eine Zeile den neuen, bleibt der alte.
- Jedes fertige Statement fragt vorab die Schranke des Schemaweges. Was sie ablehnt, ist ein Hinweis mit Grund und hält den Rest nicht auf.
- Für vorhandene Spalten schreibt der Vorschlag keine Kommentare mehr: Die Matrix zeigt sie nicht, und einer nur im Ziel ging still verloren.

**Die Matrix sagt nicht mehr „gleich“, wo sie es nicht weiß (A10, A11, A13–A15, A17, A39, A40; B3)**
- `SchemaDiff` paart Constraints und Indizes nach Namen, dann nach Inhalt. Ausdrücke normalisiert nur noch `ViewText.Normalize` über den `SqlTokenizer`, ohne den eigenen Owner.
- `SchemaSnapshot.Partial`, `ObjectSnapshot.External`, `ConstraintInfo.IsUnresolved`: Was der User nicht sehen darf, ist „nicht verglichen“.
- **Folge:** Der gemerkte Stand für „Seit deinem letzten Besuch“ beginnt nach dem Update einmal neu (`CurrentSeenVersion` 3), und ein nur umbenannter Constraint erscheint dort nicht mehr.

**Der Lauf gehört zur gelesenen Datenbank und zum Dienst (A3, A20–A24, A47, A52, A53, A56; B2)**
- `DdlRunState` hält Fortschritt, Abbruch und Ergebnis; `SideResult.ReadWith` hält Adresse und User des Lesens. Passt beides nicht zusammen, läuft nichts (ADR 0019, Nachtrag).
- Jede Seite wird unabhängig gelesen; ein Lauf auf einem zweiten Ziel wirft das erste nicht mehr hinaus.
- `ComparisonStore.UpdateAsync` ändert statt zu überschreiben und räumt beschädigte Seiten aus.

**Audit: „aktuell“ stimmt, und nichts scheitert erst im Trigger (A1, A2, A25–A35, A44–A46, A48–A51)**
- `AuditPlanner.ProblemsOf` steht vor allem, was Spalten nach Namen nachschlägt: Ein doppelter Name im Designer ist ein Problem, keine Ausnahme.
- Neue Probleme des Plans: eine Pflichtspalte, die niemand füllt, und eine Spalte, die keine Werte annimmt.
- `TriggerDdl` liest Spalten, Tabelle und Kopf aus dem fertigen Trigger-Text statt aus der Vorlage.
- Neu in der Vorlagensprache: `{table_name}` und `{each text}`. Die eingebaute Vorlage erkennt damit auch reine Änderungen der Zeitzone und, unter `NLS_COMP=LINGUISTIC`, der Schreibweise.
- Die Audit-Zeile liest neu bei F5, neuem Schemastand und neuer Vorlage. Sie sagt, was sie nicht lesen konnte.

**Vorlagendatei und Hervorhebung (A36, A37, A54, A55; B4)**
- `CachedFileRead` wartet im UI-Thread höchstens 100 ms, zeigt sonst den letzten Stand und meldet eine Änderung über `Changed`. Das gilt für alle seine Nutzer, auch die Anzeigespalten.
- Die Hervorhebung bleibt nach einem Fehler für den Tab aus (`TableTab.AuditChangesOff`) und fragt den zuletzt gelesenen Block zuerst.

## Teil C – Tests
- `TestComparison` läuft über das echte `SchemaDiff` statt über einen Nachbau.
- Erste Tests, die die Vergleichsseite, den DDL-Dialog und die Audit-Zeile rendern; dazu Tests für `AuditLoader`, für die Vorlage je Verbindung (Rollout, Schema-Cache, Zeile) und für die Wettläufe im Vergleich.
- Neu gegen Oracle (`SchemaCompareRulesTests`): zwei Schemas, die sich in Schlüsseln, Indizes, Checks und Fremdschlüsseln unterscheiden – Matrix, Vorschlag, Lauf, und danach bleibt nichts übrig. Dazu ein User nur mit SELECT-Rechten und eine View über 32 767 Zeichen. `AuditTests` prüft den neuen Trigger auf Zeitzone und Schreibweise.
- Gestrichen: zwei doppelte Tests in `SchemaCacheAuditTests` und eine doppelte Prüfung in `AuditDesignRulesTests`.
- Die sechs unter Last wackligen Tests (C12) stehen im Backlog.

## Teil D
D1–D5 umgesetzt. Invariante 2 des Ablaufs in `flows.md` nennt jetzt die Ausnahme `TIMESTAMP` → `DATE` (Frage 4).

## Offen
- Alles gemessen gegen Oracle 23 Free, nichts gegen 19c.
- A50: Dass `AUDIT_ID` auf RAC gegen die Zeit laufen kann, bleibt ein Verdacht und steht so in `docs/audit-templates.md`.

## Prüfung
- `dotnet build -warnaserror` ohne Warnung. Core.Tests 4986, UI.Tests 2192 (nach dem vierten Code-Review), Integration.Tests 502 gegen Oracle 23.26, alle grün. Unter Linux nur in der CI.
- **E2E** (eigene Testinstanz, eigener Container mit zwei Schemas, echte Windows-Klicks; das Log ohne Warnung und Fehler):
  - Schlüssel um eine Spalte erweitert, FK darauf, geänderter Check, andere Länge, andere View: neun Statements laufen durch, danach bleibt nur das auskommentierte `DROP TABLE`. Die Bestätigung nennt alle Folgen.
  - Audit angelegt; eine Änderung nur der Zeitzone schreibt eine Zeile, ein Update ohne Änderung keine. `ALTER TRIGGER … DISABLE` von außen steht nach F5 in der Audit-Zeile.
  - Im Designer `STATUS`, dann `STATUS_ALT` getippt: Zwischendurch stehen Probleme da, der Tab bleibt.
  - Adresse der Zielverbindung geändert und „Später“ gewählt: Matrix und Dialog sagen es, „Ausführen“ und „Im SQL-Editor öffnen“ sind aus.
  - Nicht im E2E: Verbindungsverlust während des Laufs, drei Seiten, zweites Fenster, Vorlage auf einer stillen Freigabe, Hervorhebung nach der Zeitgrenze (Unit-Tests).

## Nachtrag: Code-Review (2026-12-24)
Eigener Reviewer, 12 Befunde (5 mittel, 7 klein), alle am Code nachgeprüft. Entscheidung des Nutzers: „Alle zwölf beheben und die drei älteren Funde in den Backlog schreiben“. Die fünf mittleren waren erst durch dieses Paket entstanden.

1. **Behoben:** Ein Check oder Index wurde gelöscht, obwohl sein Ersatz nur ein Hinweis war. Zusammengehörige Schritte (`StepGroup`) laufen gemeinsam oder gar nicht, auch ein Schlüssel und die FKs darauf.
2. **Behoben:** Nach dem Schreiben auf eine langsame Freigabe verschwanden die Anzeigespalten. `CachedFileRead.Forget` behält den letzten Stand, geschrieben und gelesen wird im Pool, `Changed` erreicht jetzt auch Anzeigespalten, Bericht und Designer. Beim Verbinden und beim Rollout wird die Vorlage im Pool gelesen. Der Verdacht zu „Seit deinem letzten Besuch“ ist nicht nachgestellt; dort wird jetzt ebenfalls im Pool gelesen.
3. **Behoben:** NOT NULL bleibt nur auf Schlüsselspalten der Audit-Tabelle. Gemessen: ORA-01400 bei jedem DELETE.
4. **Behoben:** Während DDL läuft, ist die Vergleichsseite in jedem Fenster gesperrt, und der Dienst lehnt andere Seiten und einen neuen Vergleich ab.
5. **Behoben:** Der Lauf endet nach dem letzten Statement, nicht erst nach dem Neulesen; das Ende des ersten beendet keinen zweiten.
6. **Behoben:** Die Audit-Zeile zeichnet sich neu, wenn die Vorlage spät antwortet.
7. **Behoben:** Heißt im Ziel schon ein anderer Index wie der des Schlüssels, wird erst dieser ersetzt; den Schlüssel bringt der nächste Lauf. Gemessen: vorher ORA-01408.
8. **Behoben:** Ein nicht gelesener Default steht als Warnung an der neuen Tabelle, ein abgeschnittener Check ist nur ein Hinweis.
9. **Behoben:** Hat das Ziel den Inhalt schon unter anderem Namen, gibt es nur Hinweise. Gemessen: vorher ORA-02275 nach dem Löschen.
10. **Behoben:** Ein eben erst angelegter Trigger ist ganz bekannt, „nicht sichtbar“ nur ohne Status.
11. **Behoben:** Die Regel in `ddl.md` ist berichtigt; dass das Ziel unvollständig gelesen wurde, steht auch in der Bestätigung.
12. **Behoben:** Zwei schwache Tests geschärft, die fehlenden ergänzt.

Gegenprobe: Zehn Brüche an den neuen Stellen, alle gefangen. Vorher schon da und im Backlog: fehlender Index erst im zweiten Lauf, geänderter Fremdschlüssel bei verletzenden Zeilen (`compare-designer-audit.md`), `Directory.Exists` ohne Zeitgrenze (`grid.md`).

### Zweiter Durchgang
Derselbe Reviewer über die Fixes: neun der zwölf ganz abgedeckt, 1, 2 und 5 nur teilweise; sieben Punkte (4 mittel, 3 klein). Entscheidung des Nutzers: „Alle sieben beheben, mit Tests; dann alle Suiten, auch Oracle, und eine dritte Prüfung“.

1. **Behoben:** Ein FK oder Schlüssel wurde gelöscht, obwohl sein Ersatz scheitern musste (Tabelle nicht gewählt, kein Schlüssel, Spalte nicht angelegt, gleicher Schlüssel bleibt stehen). `WhyNot` prüft jetzt für jede Gruppe, was sie braucht. Gemessen: ORA-02270 auch bei deaktiviertem Schlüssel, nicht bei anderer Spaltenreihenfolge; ORA-02261.
2. **Behoben:** War `CREATE` nur ein Hinweis, liefen Kommentare, Constraints und Indizes des Objekts trotzdem und hielten den Rest auf (ORA-00942). Ebenso Views, die daraus lesen.
3. **Behoben (durch den Fix zu 5 entstanden):** Fällt während eines Laufs eine Seite des Dialogs aus, bleiben Matrix und Dialog bis zum Ende stehen. Solange die Referenz neu gelesen wird, ist „Ausführen“ aus.
4. **Behoben:** Die Anzeigespalten werden außerhalb jeder Sperre gelesen; eine andere Einstellung fragt die Datei gar nicht, und höchstens ein Poll wartet auf sie.
5. **Behoben:** Ein `UNIQUE` anstelle des Primärschlüssels wird nicht mehr zum Umbenennen vorgeschlagen.
6. **Behoben:** Der Verbindungsdialog hört eine späte Antwort; beim Verbinden geht sie nicht mehr verloren.
7. **Behoben:** Tests für die Nutzer von `CachedFileRead` aus dem UI-Thread heraus (`UiThread`, `CachedFileRead.Looking` spielt die langsame Freigabe) und für den Hinweis in der Bestätigung. Ohne Test bleiben der Verbindungsdialog und „Seit deinem letzten Besuch“.

Gegenprobe: 15 Brüche an den neuen Stellen; zwei fing zuerst niemand (Bericht-Ausnahmen, Rollout), die Tests dazu sind geschärft.

### Dritter Durchgang
Fünf der sieben Punkte ganz abgedeckt, 1 und 2 bis auf eine gemeinsame Lücke; sechs Punkte (1 mittel, 5 klein). Entscheidung des Nutzers: „Alle beheben, mit Tests und allen Suiten, danach prüft derselbe Reviewer noch einmal“.

1. **Behoben:** Ein Objekt, das von Anfang an nur ein Hinweis war (extern, nicht lesbar, MView auf einer Tabelle), galt als vorhanden, ebenso eines, das es im Ziel nur in anderer Schreibweise gibt. Fremdschlüssel darauf wurden gelöscht und Views darüber angelegt.
2. **Behoben:** Index- und virtuelle Ausdrücke warten auf die Spalten, die sie nennen (`ViewText.NamesIn`).
3. **Behoben:** Der Vorschlag war quadratisch: 1000 Tabellen mit je 40 kommentierten Spalten brauchen 0,24 s statt 3,9 s.
4. **Behoben:** Ein deaktivierter Fremdschlüssel nimmt einen deaktivierten Schlüssel (gemessen).
5. **Behoben:** Die zurückgehaltene Matrix kommt nach jedem Ende des Laufs.
6. **Behoben:** Ein Check auf ein Attribut eines Objekttyps blieb ein Hinweis: `ALL_CONS_COLUMNS` nennt `"ADR"."ORT"` (gemessen).

Gegenprobe: neun Brüche, alle gefangen. Vorher schon da und im Backlog: neue Fremdschlüssel und Views auf eine nicht gewählte, fehlende Tabelle.

### Vierter Durchgang
Alle sechs Punkte abgedeckt, ein kleiner Befund. Entscheidung des Nutzers: „Punkt samt Tests beheben, alle Suiten, aufräumen, dann pushen und den PR öffnen“.

1. **Behoben:** Constraint- und Indexnamen gelten im ganzen Schema. War der neue Name im Ziel an eine andere Tabelle vergeben, wurde das Alte gelöscht und das Neue abgelehnt (gemessen: ORA-02264, ORA-00955). Beides ist dann ein Hinweis, auch bei ganz neuen Constraints und Indizes.

Im Backlog: eine View über einer Tabelle, die nur ein Hinweis ist, und das Ziel nach einer unerwarteten Ausnahme im Lauf.
