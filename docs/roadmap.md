# Roadmap – geplante Pakete und offene Fragen

Geplante Pakete mit den Entscheidungen des Nutzers. Eine Reihenfolge gibt es nicht: Welches Paket als Nächstes kommt, entscheidet der Nutzer jeweils selbst (Entscheidung des Nutzers, 2026-10-27); festgehalten werden nur Abhängigkeiten („braucht WP-NN“). Beim Start eines Pakets den Abschnitt lesen und den Plan mit dem Nutzer abstimmen. Ist das Paket released, wandert sein Abschnitt als „Planung“ in die Paketdatei unter `docs/work-packages/` (dort auch alle abgeschlossenen Pakete). Nicht eingeplante Ideen: `docs/backlog.md`.

## GitHub-Issues und Labels

Entscheidung des Nutzers (2026-10-09). Issues bekommen eine Art und einen Status.
- **Art:** `enhancement`, `bug`, `documentation`, `question`. Optional der Bereich: `area: grid`, `area: sql-editor`, `area: linq` oder `area: schema`.
- **Status**, je Issue genau einer:
  - `needs decision`: Das Issue hat offene Fragen. Die Antworten des Nutzers kommen beim Start des Pakets hierher in den Abschnitt des Pakets, danach wird das Label entfernt.
  - `planned`: Das Issue ist als Paket eingeplant. In der Überschrift des Pakets hier steht der Link zum Issue.
  - `done`: Das Issue ist umgesetzt und released. `planned` wird entfernt, dazu kommt ein Abschlusskommentar mit Version, Entscheidungen und dem, was offen bleibt (Backlog). Dann wird das Issue geschlossen.
- Labels setzen dürfen nur Leute mit Triage-Rechten. Wer ein Issue anlegt, setzt in der Regel keine Labels; das geschieht beim Einplanen.

## Geplant

Versionen: Minor-Releases 3.x (nichts Inkompatibles). Ein Paket bekommt seine Version erst beim Release (`CHANGELOG.md`, Spalte „Release“ im Index); die Roadmap legt keine fest, weil es keine feste Reihenfolge gibt und Fix-Releases dazwischenkommen (Entscheidung des Nutzers, 2026-10-14). Release-Stand und Historie: die Tags und das `CHANGELOG.md`.

### Pakete nach WP-36
Ausgewählt mit dem Nutzer am 2026-10-14 aus einer Ideensammlung (Bewertung des Nutzers je Paket in Klammern). Abhängigkeiten: WP-43 baut auf dem Beziehungsgraphen (WP-42, released); WP-45 braucht WP-44; WP-43 erscheint als Bereich der Berichtsseite (WP-72), braucht sie aber nicht zwingend. Die Abschnitte sind Vorschläge; „Offen“ wird beim Start mit dem Nutzer entschieden, dann wie üblich der Plan.

### WP-39 Workspaces anheften und wechseln
(Aus dem Backlog, dort als ein Paket vorgeschlagen.) Branch `wp/39-workspace-pins`.
- Workspaces pinnen, Varianten aus dem Backlog: a) fester Platz vorn in der Leiste, b) Schutz vor versehentlichem Schließen/Löschen, c) beim Verbinden immer mit öffnen; d) über Verbindungen hinweg ist größer (ein Workspace gehört heute genau einer Verbindung) – Vorschlag a–c, d bleibt im Backlog.
- Workspace-Übersicht je Verbindung (Tabs, offene Transaktion, zuletzt benutzt, Notizen) und Wechseln per Tastenkürzel.
- Entschieden (Nutzer, 2026-11-12):
  - **a und b**, c nur, wenn Workspaces beim Verbinden heute nicht ohnehin alle wiederhergestellt werden (beim Start prüfen). b als Rückfrage, keine Sperre.
  - **Ctrl+1 … 9 als Ausnahme** von „neue Aktionen bekommen keine Standardtaste“ (`docs/architecture.md` 3), in den Einstellungen änderbar; die angehefteten Workspaces stehen vorn und haben damit feste Tasten. Der Grund der Regel bleibt: Hat der Nutzer eine dieser Tasten schon einer anderen Aktion gegeben, behält er sie, und der Wechsel bekommt sie nicht.
  - **`Workspace.Notes` kommt mit**, als Feld in der Workspace-Übersicht.
  - Standardname „Workspace N“ mit der kleinsten freien Nummer bleibt (nach Umbenennen von „Workspace 1“ heißt der nächste wieder „Workspace 1“).
- Dazu (Nutzer, 2026-11-19, aus der UX-Ideensammlung): **Transaktion am Workspace-Chip** – Punkt mit Alter („● 12 min“) an jedem Chip und im Verbindungs-Umschalter je offener Verbindung (Backlog „Verbindungen, Sessions, Workspaces“). WP-92 ist gebaut, die Workspace-Übersicht öffnet also im Dock.

### WP-43 Datenqualität der Beziehungen
Branch `wp/43-relationship-check`.
- Bericht je Verbindung über den Graphen aus WP-42: für jede Beziehung **ohne** FK-Constraint die Zahl verwaister Werte (`NOT EXISTS`), mit Beispielwerten; Enum-Spalten mit Werten, die das C#-Enum nicht kennt; deklarierte Constraints im Zustand DISABLED/NOVALIDATE mit verletzenden Zeilen.
- Je Zeile: „Zeilen zeigen“ – das Filtermodell kennt kein `NOT EXISTS`, deshalb ein Tab mit `in`-Filter auf die verwaisten Werte (bis zu einer Grenze) oder die Abfrage im SQL-Editor; „Constraint anlegen“ bei 0 Verwaisten und PK/UK auf der Gegenseite, mit Index für den FK. Für Beziehungen aus dem C#-Modell gibt es den Weg schon (vorgezogen, `small-model-fk-constraint.md`): `TableDesignerDraft.AddForeignKey` und `TableTab.RequestForeignKey` (mit `OpenDesignerAt`) öffnen den Designer mit dem FK – der Bericht ruft denselben Weg auf und zeigt vorher die Zahl der Verwaisten.
- Kosten: volle Scans großer Tabellen über das VPN – Auswahl der Schemas/Beziehungen, je Beziehung abbrechbar, Laufzeit sichtbar, eigene Lese-Session (die Explorer-Session arbeitet einen Aufruf nach dem anderen ab). Auf Prod erlaubt (nur lesend).
- Platz in der Oberfläche: ein Bereich „Datenqualität“ der Berichtsseite (WP-72, Idee des Nutzers 2026-11-03), dort mit eigenem „Prüfen“ – die übrigen Bereiche der Seite kosten keine Abfragen.
- Entschieden (Nutzer, 2026-11-12): **den letzten Lauf je Verbindung speichern**, keine Historie – je Beziehung Zahl der Verwaisten und Zeitpunkt. Die Seite zeigt den letzten Stand sofort, ohne volle Scans über das VPN; ein neuer Lauf zeigt die Änderung zum vorigen („12 → 3“).
- Vorschlag (nicht bestätigt, Backlog-Priorisierung 2026-11-12): der **Sequenz-Drift-Check** aus dem Backlog („Schema-Vergleich, Designer, Audit“) als weiterer Block des Berichts – Sequenzen und Identity-Spalten, deren nächster Wert unter `MAX(<PK>)` liegt (billig über den PK-Index), Korrektur als DDL über `OracleDdl`. Beziehungen aus WP-87 (`Manual`, `Convention`) prüft der Bericht dann mit.

### WP-45 Mitschnitt mit Quellzeile und Datenänderungen
(braucht WP-40 und WP-44.) Branch `wp/45-recording-source-data`. Fortsetzung von WP-33 (ADR 0023).
- **Quellzeile je Statement:** EventPipe liefert zu Ereignissen den Aufrufstapel; der erste Rahmen außerhalb von EF Core/`System`/`Microsoft` ist die Methode des Nutzers, über den Index aus WP-40 mit Datei und Zeile. Aus „18× Lazy Loading `Auftrag.Positionen`“ wird „… aus `AuftragService.GetOffene`, `AuftragService.cs:142`“, ohne Code-Änderung und ohne `TagWithCallSite`. **Spike zuerst:** Stapel in Echtzeit inklusive Methoden-Rundown, Kosten für die App.
- **Datenänderungen (Daten-Diff Stufe 3):** „Aufzeichnen“ merkt die SCN der zugeordneten Verbindung; die Zieltabellen der INSERT/UPDATE/DELETE/MERGE-Statements des Mitschnitts bestimmen, welche Tabellen „Stopp“ per Flashback (WP-44) vergleicht. Ergebnis: alle Änderungen der App in allen betroffenen Tabellen, ohne vorher etwas auszuwählen. Audit-Tabellen (WP-26) auf Wunsch mit, weil ihre Trigger nicht im Mitschnitt stehen.
- Feldliste bleibt fest (ADR 0023): aus dem Stapel nur Methodennamen, nie Werte – Nachtrag zum ADR.
- Die Quellzeile erscheint in der Anzeige „Herkunft im Code“ aus WP-76 (Serverlast, seit 3.64.0) als sicherer Treffer vor den Kandidaten (Vorschlag, nicht bestätigt). Gelernte Zuordnungen `SQL_ID` → Datei:Zeile ließen sich speichern und in der Serverlast auch für Prod nachschlagen (gleicher Build → gleicher SQL-Text → gleiche `SQL_ID`).
- Entschieden (Nutzer, 2026-11-12): Umfang erst nach dem Spike festlegen. Bevorzugt: den Aufrufstapel je **eindeutigem Statement-Text** nur beim ersten Auftreten auflösen – alle Statements abgedeckt, Kosten wachsen mit den verschiedenen Statements statt mit den Ausführungen. „Nur Top-Statements“ nur, wenn schon das zu teuer ist.
- Offen: Ergebnis des Spikes.

### WP-47 Startseite „Seit deinem letzten Besuch“ mit Schema-Cache
Branch `wp/47-since-last-visit`.
- **Voraussetzung, aus dem Backlog („Reaktionszeit über das VPN“, Punkt 1):** letzten Schema-Stand je Verbindung speichern, den Explorer sofort daraus füllen und im Hintergrund abgleichen (stale-while-revalidate, sichtbares „Stand von …“). Vorher messen, wie dort vorgeschlagen.
- **Startseite nach dem Verbinden:** Unterschiede zum letzten Stand über den Schema-Vergleich (WP-20, zwei Snapshots derselben Verbindung) – neue/entfernte Tabellen und Spalten, geänderte Typen, neu ungültige Objekte –, neue Abweichungen zum C#-Modell (WP-27), offene Transaktionen anderer Workspaces, zuletzt benutzte Workspaces. Der Release-Check (Backlog, „später“) käme dort als weiterer Block dazu.
- Entschieden (Nutzer, 2026-11-12):
  - **Hinweis „3 Änderungen seit …“**, der die Seite öffnet; ohne Änderungen kein Hinweis. Keine Seite, die bei jedem Verbinden aufgeht (12+ Verbindungen).
  - **Vor dem Abgleich ist alles Lesende erlaubt** (Tabellen öffnen, filtern, navigieren – Daten sind ohnehin live; FK-Navigation über eine inzwischen gelöschte Beziehung scheitert mit Fehlermeldung). **Was auf dem Schema aufbaut, wartet auf den Abgleich:** Designer, DDL, Schema-Vergleich, Code-Generierung.
- Vorschlag (nicht bestätigt, 2026-11-12): Das „Vorher messen“ übernimmt WP-86; WP-47 baut den Cache dann auf dessen Zahlen auf.

### WP-80 Beziehungsfilter („hat … / hat keine …“)
(braucht WP-87 – manuelle Beziehungen gibt es noch nicht: `FkSource.Manual` hat bisher nur eine Beschriftung in `DiagramStyle`, keine Quelle, und „Beziehung anlegen…“ setzt den Dialog aus WP-87 voraus; festgestellt bei der Backlog-Priorisierung 2026-11-12.) Branch `wp/80-relation-filter`. Die geklickte Form desselben Falls wie WP-79 (`IN` auf eine andere Tabelle, verschachtelt; SQL-Bedingung, `docs/work-packages/wp-79-sql-where-filter.md`), aber im Filtermodell – also mit Link, Vorlage und LINQ. Braucht WP-79 nicht.
- Filter über einen **Beziehungspfad** wie bei der FK-Navigation (A → B → C), Quellen wie überall (`Declared`, `Manual`, `Convention`, `ClrModel`); Bedingungen mit der gewohnten Filterleiste auf der Zieltabelle, inklusive ODER-/NICHT-Gruppen (WP-50). Die Tiefe kommt über den Pfad, nicht über verschachtelte Gruppen (die bleiben eine Ebene, Entscheidung WP-50).
- SQL: `IN`/`EXISTS` je Stufe; Art „hat keine …“ als `NOT EXISTS` mit derselben NULL-Sorgfalt wie die NICHT-Gruppen. LINQ: Referenz `x.B.C.Status == …`, Collection `x.Bs.Any(b => b.Cs.Any(c => …))`; ohne Navigation im C#-Modell der ganze Beziehungsfilter als Kommentar (wie eine Gruppe ohne C#-Form).
- Links: neues Format (`v=3`), ältere FerretSharp lehnen ab.
- Erledigt nebenbei den Punkt „das Filtermodell kennt kein `NOT EXISTS`“ aus WP-43 („Zeilen zeigen“ ohne Grenze für verwaiste Werte).
- Entschieden (Nutzer, 2026-11-12, zu den Fragen vom 2026-11-09):
  - **Nur bekannte Beziehungen**, aus allen vier Quellen (also auch `Manual`). Ein Spaltenpaar ohne Beziehung geht über die SQL-Bedingung (WP-79); der Pfad-Auswähler bietet „Beziehung anlegen…“ an, damit der Filter als LINQ übersetzbar bleibt.
  - **Bedingungen zuerst nur am Ende des Pfads.** Bedingungen auf Zwischentabellen später; das Linkformat `v=3` sieht dafür schon eine Liste je Stufe vor, damit es nicht noch einmal bricht.

### Kleine Themen
Entschieden mit dem Nutzer am 2026-11-12 (vorher offene UX-Fragen), der Meldungsverlauf am 2026-11-19.
- **„Kein Index“ in Spalten-Ansicht und Designer, „Index anlegen“** (`small-usage-filter-without-index.md`): Die Spalten-Ansicht markiert gefilterte Spalten ohne Index wie „ungenutzt“; der Hinweis des Designers nennt sie; der Hinweis bekommt einen Knopf „Index anlegen“, der einen Entwurf in der Index-Ansicht öffnet wie bei Fremdschlüsseln ohne Index.
- **Meldungsverlauf** (`small-notice-history`, UX-Ideensammlung 2026-11-19, vom Nutzer gewünscht): die letzten Meldungen der Statusleiste mit Uhrzeit und Verbindung hinter einem Symbol in der Statusleiste (Backlog „Verbindungen, Sessions, Workspaces“). Vorschlag (nicht bestätigt): 50 Meldungen, nur für die Laufzeit, ungelesene Fehler markiert.
- **Ctrl+C auf markierte ganze Spalten über der Grenze** (WP-58): Ist die Zeilenzahl bekannt und Zeilen × Spalten über 100 000, wird nicht gelesen, sondern sofort gemeldet, dass es zu viele Zellen sind, mit einem Knopf zum Export. Bei unbekannter Zeilenzahl bleibt es wie heute (lesen bis zur Grenze, dann „nichts kopiert“).

## Vorschläge aus der Backlog-Priorisierung (2026-11-12)
Claude hat den Backlog am 2026-11-12 priorisiert; der Nutzer hat die Vorschläge hier eintragen lassen. **Zuschnitt und Inhalt sind Vorschlag (nicht bestätigt)** und werden beim Start wie üblich abgestimmt. Die Einzelheiten stehen weiter im Backlog, die Einträge dort verweisen hierher. Abhängigkeiten: WP-80 braucht WP-87; WP-47 baut auf den Messungen von WP-86 auf; WP-88 teilt die gelesenen Spalten mit dem Modellvergleich (WP-86 liest das Modell dafür ggf. über eine eigene Session). Einschätzung der Dringlichkeit (Vorschlag): WP-86 zuerst; WP-87 vor WP-80. Gebaut: die Fixes „Robustheit“ (`docs/work-packages/fix-robustness.md`) und WP-85 (`docs/work-packages/wp-85-key-edit-integrity.md`).

### WP-86 Reaktionszeit über das VPN: messen, dann weniger Roundtrips
Branch `wp/86-vpn-roundtrips`. Backlog „Reaktionszeit über das VPN“ (Messen, Punkte 2 und 3, „Hänger beim Verbinden“ a und b); der Schema-Cache (Punkt 1) bleibt bei WP-47.
- Messen: je Nutzeraktion (Verbinden, Tabelle öffnen, Block laden) Dauer, Roundtrips und Zeilen ins Log, zusammengefasst je Aktion; Integrationstests mit nachgestellter VPN-Latenz (Toxiproxy oder der TCP-Proxy aus „Abbrechen über VPN“, ~40 ms je Richtung).
- Danach nach den Zahlen: `GetDetailsAsync` mit weniger Roundtrips (Keys/IOT zusammen, Vorladen beim Auswählen im Explorer); Workspace-Session des aktiven Workspaces parallel zum Schema-Laden öffnen; Command-Timeout für Dictionary-Abfragen; C#-Modell über eine eigene Session lesen bzw. „Lade Struktur …“ mit Grund.
- Schalter für den Ladeumfang (Frage des Nutzers 2026-11-12, bei WP-88): erst mit den Zahlen entscheiden, welche Schritte beim Verbinden sich abschaltbar lohnen (Synonyme, PL/SQL-Objekte, FKs anderer Schemas, C#-Modell). Regel, Vorschlag (nicht bestätigt): Was nur auf Anforderung lädt, braucht keinen Schalter; ein Schalter nur für Kosten, die ohne Zutun anfallen (beim Verbinden, im Hintergrund), und je Verbindung bzw. Gruppe nur, wenn der globale Schalter nicht reicht.

### WP-87 Manuelle Beziehungen und Konventions-Vorschläge
Branch `wp/87-manual-relations`. Voraussetzung für WP-80; nützt WP-43 (Beziehungen ohne Constraint), FK-Navigation, Diagrammen und Anzeigespalten. Backlog „Grid, Filter, Formular, Editieren“ (virtuelle FKs, FK-Vorschläge per Namenskonvention).
- `FkSource.Manual`: Dialog zum Anlegen und Bearbeiten (auch mehrspaltig), Einstieg u. a. aus der Ansicht „Beziehungen“, dem Objektmenü und später aus dem Pfad-Auswähler von WP-80.
- `FkSource.Convention`: `KUNDE_ID` → `KUNDE`/`KUNDEN` mit einspaltigem PK über `Core/Design/ForeignKeyTargets` (wiederverwenden), als „vermutet“ navigierbar und als manuelle Beziehung übernehmbar.
- Offen: Speicherort – je Verbindung (Empfehlung aus WP-06, sie beschreiben das Schema) oder in der geteilten Datei der Anzeigespalten (WP-31, ADR 0022), damit Kollegen sie haben; Konventions-Vorschläge immer an oder per Schalter.

### WP-88 Spalten in der Schnellsuche
Branch `wp/88-column-quick-search`. Idee des Nutzers (2026-11-12), ausgearbeitet im Backlog („Schema und Explorer“, Spalten in der Schnellsuche): Spalten aller Tabellen und Views auch nach C#-Property-Namen finden, Enter öffnet die Tabelle mit Spaltensprung; `SchemaCache` hält die Spalten je Owner, Modellvergleich und Suche teilen sie. Dazu wahlweise die Suche in Spaltenkommentaren (Backlog, erweiterte Abfrage).
- Offen wie im Backlog: eigenes Präfix oder Gruppe „Spalten“; Anzeige `TABELLE.SPALTE` mit Typ und `Entity.Property`.
- Abschaltbar? (Frage des Nutzers 2026-11-12, um Ladezeit und Roundtrips zu sparen.) Einschätzung: Die Spalten laden erst bei der ersten Spaltensuche, ungenutzt kosten sie also nichts; ist ein C#-Projekt verknüpft, liest der Modellvergleich sie ohnehin. Mit eigenem Präfix lädt nie etwas ungefragt – dann braucht es keinen Schalter. Als Gruppe unter den Objekten löst die erste Suche je Verbindung das Laden aus (einige Sekunden auf `all_tab_cols`, ~1–2 MB): dann im Hintergrund laden, Objekte sofort zeigen, Spalten nachreichen, und ein Schalter „Spalten in der Schnellsuche“ (Standard an) als Ventil. Vorschlag (nicht bestätigt): Schalter nur bei der Gruppen-Variante; entscheidet sich mit der Präfix-Frage.
## Pakete aus der UX-Ideensammlung (2026-11-19)
Claude hat am 2026-11-19 Ideen zur Bedienung gesammelt; der Nutzer hat je Idee entschieden, die Mockups gesehen und den Zuschnitt in diese Pakete bestätigt. **Die Einzelheiten unter „Vorschlag“ sind nicht bestätigt** und werden beim Start abgestimmt. Abgelehnt („brauche ich erstmal nicht“): Umgebung in Windows-Titelleiste und Taskleiste, Zeilenvergleich über Verbindungen hinweg (Backlog). Abhängigkeiten: WP-92 ist gebaut; die Workspace-Übersicht von WP-39 gehört damit ins Dock, und WP-93 erweitert das Formular, das jetzt ein Panel des Docks ist.

### WP-90 Vorschau-Tabs bei FK-Sprüngen, Tabs wieder öffnen
Branch `wp/90-preview-tabs`. Backlog „Grid, Filter, Formular, Editieren“ (Vorschau-Tabs) und „Verbindungen, Sessions, Workspaces“ (Tabs wieder öffnen). Beide betreffen, wie Tabs entstehen und verschwinden (`ShellState.Tabs`, `TabState`).
- **Vorschau-Tabs:** Ein Tab aus einem FK-Sprung ist Vorschau (Titel kursiv); der nächste Sprung aus ihm ersetzt ihn, solange er nicht angefasst wurde. Ctrl+Klick auf einen Sprung öffnet immer einen festen Tab. Heute öffnet jeder Sprung einen neuen Tab (`ShellState.OpenFiltered`).
- **Spur über dem Grid:** die Kette der Sprünge (`KUNDEN 113 › AUFTRAG (12) › AUFTRAG_POSITION`), Glieder klickbar – Alt+←/→ gehen sie heute schon entlang (`Forward`).
- **Geschlossene Tabs wieder öffnen:** Eintrag im Tab-Kontextmenü und eine Aktion ohne Standardtaste (`docs/architecture.md` 3); der Tab kommt mit seinem `TabState` zurück (Filter, Ansicht, SQL-Text).
- Entschieden (Nutzer, 2026-11-19): Vorschau-Tabs **mit Einstellung zum Ein- und Ausschalten**.
- Vorschlag (nicht bestätigt): „Angefasst“ heißt Filter angewendet, Zelle bearbeitet, angeheftet oder Doppelklick auf den Titel; Standard der Einstellung an; einige geschlossene Tabs je Workspace, nur für die Laufzeit; die Rückfrage beim Schließen eines SQL-/LINQ-Tabs nur wegen Text entfällt, bei ausstehenden Änderungen bleibt sie.
- Offen: zählt ein Wechsel der Ansicht als „angefasst“; Spur auch bei ausgeschalteten Vorschau-Tabs; Sprünge aus Formular, SQL-Ergebnis und LINQ-Konsole.

### WP-93 Datensatz-Akte im Formular
Branch `wp/93-record-file`. Backlog „Grid, Filter, Formular, Editieren“ (Datensatz-Akte). Mockup: `docs/images/mockups/wp-93-record-file.png`.
- Unter den Feldern des Formulars Abschnitte „Verweist auf“ (Eltern mit Anzeigenamen, optional eine zweite Zeile mit deren Anzeigespalten) und „Referenziert von“ (je Kindtabelle die Anzahl, aufklappbar zu einer kleinen Liste, „Als Tab öffnen“ mit Filter).
- Entschieden (Nutzer, 2026-11-19): Mockup passt.
- Vorschlag (nicht bestätigt): zugeklappt als Standard; Zahlen wie heute über `FkCounts`; eine Liste liest erst beim Aufklappen, höchstens 10 Zeilen, Werte über die Präsentationsschicht; Audit-Tabellen (WP-63) gekennzeichnet; Quellen wie bei der FK-Navigation (auch `ClrModel`).
- Offen: auch im Formular von SQL-Ergebnis und LINQ-Konsole (Herkunft der Spalten, WP-48); welche Spalten die kleine Liste zeigt (Vorschlag: PK, Anzeigespalten, dann die ersten weiteren).

## Weitere Pakete

### WP-94 PL/SQL im SQL-Editor ausführen
Branch `wp/94-plsql-execute`. Feature-Wunsch an den Nutzer (2026-12-02); Backlog „SQL-Editor, PL/SQL, Explain-Plan“ (PL/SQL, Stufe *Ausführen*). Heute weist der SQL-Editor anonyme Blöcke und `CALL`/`EXEC` ab (`SqlAnalysis`, `QueryText.SqlRejectPlSql`), weil eine Prozedur selbst committen kann.
- Entschieden (Nutzer, 2026-12-02):
  - **Variante (b) aus dem Backlog:** PL/SQL läuft in der Workspace-Session, in deren offener Transaktion, mit `ALTER SESSION DISABLE COMMIT IN PROCEDURE` (COMMIT/ROLLBACK in PL/SQL → ORA-00034) und Savepoint davor, als Aktion im Undo-Stapel (ADR 0018). Keine eigene PL/SQL-Session (a): Die sähe die nicht committeten Änderungen des Workspaces nicht und wartete auf deren Sperren.
  - **Auch auf Prod nach dem Entsperren**, behandelt wie DML (keine zusätzliche Rückfrage). Gesperrt lehnt der Weg ab.
  - **`DBMS_OUTPUT` schon in Stufe 1:** vor dem Block einschalten (`ENABLE(NULL)`), danach mit `GET_LINES` abholen und im Ergebnisbereich zeigen; nur die ersten N Zeilen, Hinweis bei mehr.
  - ~~Bekannte Lücke akzeptiert: autonome Transaktion~~ – laut Spike gibt es diese Lücke unter der Einstellung nicht (siehe unten); die tatsächliche Lücke ist dynamisches SQL im anonymen Block.
- **Spike gelaufen (2026-12-02, Oracle 23 Free, ODP.NET managed):** `tests/FerretSharp.Integration.Tests/PlSqlBehaviorTests.cs`, reine Treiber-Tests wie `TransactionBehaviorTests`, alle 32 Fälle grün mit dem gemessenen Verhalten.
  - **Gestoppt** (ORA-00034, die Arbeit des Aufrufs geht zurück, die offene Transaktion bleibt): COMMIT/ROLLBACK in **gespeichertem** Code – Prozeduren (auch per `CALL`), Prozeduren mit `PRAGMA AUTONOMOUS_TRANSACTION`, Trigger mit eigener Transaktion; dort auch `SAVEPOINT` und `ROLLBACK TO SAVEPOINT`.
  - **Nicht gestoppt:** COMMIT/ROLLBACK im **anonymen Block selbst** (auch `EXECUTE IMMEDIATE 'COMMIT'`, `DBMS_TRANSACTION.COMMIT`); **DDL aus PL/SQL** (`EXECUTE IMMEDIATE`, `DBMS_SQL.PARSE`, auch in einer gespeicherten Prozedur) committet wie immer; `ROLLBACK TO SAVEPOINT` im anonymen Block auf einen Savepoint des Workspaces geht durch; der Block kann `ENABLE COMMIT IN PROCEDURE` selbst wieder einschalten. Die Einstellung schützt also genau den Hauptfall von Stufe 1 (anonymer Block im Editor) nicht.
  - **Erkennen:** Transaktions-ID vor dem Block erzwingen (`DBMS_TRANSACTION.LOCAL_TRANSACTION_ID(TRUE)`), danach vergleichen – nach Commit, Rollback oder DDL anders bzw. NULL, der Savepoint davor ist weg (ORA-01086). Ein `ROLLBACK TO SAVEPOINT` im Block auf einen älteren Savepoint sieht man so nicht.
  - `ALTER SESSION DISABLE COMMIT IN PROCEDURE` per `EXECUTE IMMEDIATE` im Block wirkt schon für den Rest dieses Blocks (kein eigener Roundtrip nötig). Ein Fehler im Block nimmt nur dessen eigene Arbeit zurück.
  - **Abbruch** (`OracleCommand.Cancel`): SQL und reines PL/SQL stoppen sofort, ORA-01013, Arbeit zurück. `DBMS_SESSION.SLEEP` ignoriert den Break, läuft zu Ende, ODP.NET meldet trotzdem ORA-01013 – und die Arbeit des Blocks **bleibt**. Eine Schleife kurzer Abfragen lief ebenfalls zu Ende (20 s), dann ORA-01013, Arbeit weg. Folge: nach einem Abbruch immer zum Savepoint vor dem Block zurück.
  - `DBMS_OUTPUT.GET_LINES` liefert die fertigen Zeilen einmal, auch die vor einem Fehler; eine angefangene Zeile (`PUT` ohne `NEW_LINE`) nicht.
- **Entschieden (Nutzer, 2026-12-02, nach dem Spike):** Variante (b) bleibt – sie schützt gespeicherten Code samt autonomer Transaktionen –, dazu zwei Netze:
  1. **Vorprüfung des Block-Texts** über den Tokenizer: lehnt `COMMIT`, `ROLLBACK`, `SAVEPOINT`, `ALTER SESSION` und DDL-Wörter außerhalb von Strings und Kommentaren ab. Dynamisches SQL (`EXECUTE IMMEDIATE` mit gebautem Text) bleibt eine Lücke – steht im ADR und in der Hilfe.
  2. **Nach jedem Block der Vergleich der Transaktions-ID:** Rutscht etwas durch, behandelt die App es wie einen Commit bzw. Rollback (Undo-Stapel leeren, offene Tabs neu laden, deutlich melden).
  - Nach einem Abbruch geht die App immer zum Savepoint vor dem Block zurück (ORA-01013 sagt nicht, was übrig ist).
  - **Abschließendes `COMMIT;` (Nutzer, 2026-12-02, an einem echten Skript):** Die Vorprüfung lehnt ab, nennt die Zeile und bietet „Ohne COMMIT ausführen“ an – nur für ein `COMMIT;` direkt vor dem letzten `END;` (Kommentare und Leerraum dazwischen zählen nicht). Die App führt den Block ohne diese Anweisung aus; festschreiben bleibt eine eigene Aktion des Nutzers über den Commit-Button. Ein `COMMIT` an anderer Stelle bleibt abgelehnt, ohne Angebot. Platzhalter wie `<NAME>` sind kein Bind – im Block `:name` schreiben, der Wert kommt aus den SQL-Variablen.
- **Stufe 1 gebaut** (anonyme Blöcke und `CALL` im SQL-Editor): Protokoll `docs/work-packages/wp-94-plsql-execute.md`, ADR 0053. Vorschläge aus Stufe 1, vom Nutzer am 2026-12-02 bestätigt: höchstens 10.000 Zeilen `DBMS_OUTPUT`; ↷ wiederholt keinen PL/SQL-Block (↶ nimmt ihn über seinen Savepoint zurück); `EXEC`/`EXECUTE` bleibt abgelehnt (Hinweis auf `BEGIN … END;`/`CALL`) statt umgeschrieben.
- Vorschlag (nicht bestätigt), danach:
  - **Stufe 2 – Prozedur aufrufen:** Parameter-Dialog aus `PlSqlSubprogram`, der Block entsteht in `Core/Query` mit Binds; OUT-Werte, `SYS_REFCURSOR` als Grid; zuerst nur skalare Typen. Läuft über denselben Weg (`ExecutePlSqlAsync`).
  - Kompilieren (`CREATE OR REPLACE PROCEDURE/PACKAGE…`) läuft über den Schemaweg ohne Transaktion und bleibt eine eigene Stufe im Backlog.

### WP-95 WebView ohne Aufnahme (HWND-WebView2 aus dem Scarlet-Fork)
Branch `wp/95-hwnd-webview`. Auftrag des Nutzers: „Ja, Paket planen“ (2026-12-02), nach dem Vergleich mit RepoBoard. Dort seit 1.2.0 umgesetzt: RepoBoard ADR 0020, Protokoll `wp-26-hwnd-webview.md` im RepoBoard-Repo. RepoBoard ADR 0020 sieht für FerretSharp einen eigenen ADR vor, „erst nachdem RepoBoard eine Weile so gelaufen ist“. Wann das Paket startet, entscheidet der Nutzer.
- **Ausgangslage:** Microsofts `BlazorWebView` (10.0.120) zeigt die Seite über `WebView2CompositionControl`, also über Aufnahme, geteilte Textur und `D3DImage`. Davon kommen die Umgehungen:
  - `WebViewCapture` (Neustart der Aufnahme, Front Buffer über RDP, private Member per Reflection) und `CopyFence`; dazu ADR 0038/0039 und WebView2, transitiv auf 1.0.4258.31 gepinnt;
  - `WebViewSizeWatch` (Größenkette der Aufnahme über RDP);
  - `HoldMouseWhileDragging` und die Neustart-Haken in `MainWindow` (aus minimiert) und `App.WatchSleep`.

  Offen im Backlog: die Render-Fehler am Dock (`UCEERR_RENDERTHREADFAILURE`), das RDP-Bild eine Größe hinterher, die Aufnahme, die im Leerlauf fortlaufend Bilder liefert. Der Fork `Scarlet.AspNetCore.Components.WebView.Wpf` (ScarletKuro, Apache-2.0) nimmt das HWND-basierte `WebView2`, ohne Aufnahme. Er behält Namespace und Assemblynamen, `MainWindow.xaml` bleibt also gleich. ADR 0038 hatte das HWND-Control verworfen, weil BlazorWebView es nicht anbietet; diesen Grund räumt der Fork aus.
- **Airspace geprüft (2026-12-02):** `MainWindow.xaml` enthält nur die `BlazorWebView`. In `FerretSharp.App` gibt es keine `Popup`s, Adorner oder transparenten Overlay-Fenster; Dialoge sind Blazor, Datei-Dialoge eigene Fenster.
- Vorschlag (nicht bestätigt), Plan:
  1. **Pakete** wie in RepoBoard:
     - den Fork statt `Microsoft.AspNetCore.Components.WebView.Wpf`;
     - `Microsoft.AspNetCore.Components.WebView` selbst auf den Stand von `Components.Web` gepinnt, weil der Fork nur 9.0.22 referenziert;
     - WebView2 auf die Mindestversion des Forks; der Pin auf 1.0.4258.31 fällt mit `WebViewCapture` weg.
  2. **Entfernen:** `WebViewCapture`, `CopyFence`, `WebViewSizeWatch`, `HoldMouseWhileDragging`, den Neustart aus minimiert und in `App.WatchSleep` den Teil für die Aufnahme. `ConnectionKeepAlive` nach dem Aufwachen bleibt.
  3. **Bleibt:**
     - `WindowTheme` (über `CoreWebView2`, `WEBVIEW2_DEFAULT_BACKGROUND_COLOR` gilt auch fürs HWND-Control; nach dem Erzeugen löschen wie in RepoBoard, damit von FerretSharp gestartete Prozesse sie nicht erben);
     - `DisplayWatch`, `UiHangWatch`, `UiStallMonitor`;
     - `WebViewCrashGuard`, prüfen mit dem anderen Control;
     - `RenderFailureNotice`; ob der Render-Fehler am Dock damit wegfällt, beobachten;
     - GPU-Schalter über RDP und `--rdp-software` (ADR 0043), wie in RepoBoard; sie wirken dann nur noch auf das, was WPF selbst zeichnet.
  4. **TFM `net10.0-windows`** statt `net10.0-windows10.0.19041.0`: WinRT nutzen nur `WebViewCapture` und `WebViewSizeWatch` (`Windows.Graphics`), beide fallen weg. Die Projektion (~24 MB) fällt aus jedem Paket; `CLAUDE.md` §3 und der Kommentar im csproj ändern sich mit.
  5. **Fallen des Hosts neu prüfen**, mit echter Eingabe, ob sie mit dem HWND-Control noch gelten:
     - das doppelte Mouse-down beim Doppelklick (`ui.md`: kein `@ondblclick`, Monaco-Dreifachklick in `ui-monaco.md`);
     - das fehlende `auxclick`;
     - AltGr im WebView (`e2e-testing.md`, nur mit echter Tastatur durch den Nutzer).

     Die Umgehungen schaden nicht: Sie bleiben, bis eine Prüfung zeigt, dass die Falle weg ist; die Regeln ändern sich nur mit Befund.
  6. **ADR 0053** (ersetzt ADR 0038/0039, ändert ADR 0004 und §3). Doku: `.claude/rules/app-host.md` (Absatz „Das Bild ist eine Aufnahme“), `ui.md`, `e2e-testing.md` (`PrintWindow` zeigt das Fenster mit Kindfenster, CDP nur die Seite), Backlog-Einträge zur Aufnahme, `CHANGELOG.md`.
- **Prüfliste** (aus RepoBoard WP-26, erweitert um das, was FerretSharp mehr hat; Testinstanz mit `--data-dir`, eigener Test-DB-Container):
  - Start hell und dunkel ohne Aufblitzen; Maximieren, Wiederherstellen, Minimieren (Viewport gleich Client-Größe); das erste Bild nach dem Wiederherstellen aus minimiert;
  - Hover und Klick (`Measure-PictureDelay` oder Vergleichbares) gegen den Stand mit ADR 0039, Tippen im Monaco im großen Fenster;
  - Ziehen mit echter Maus: Zellen markieren über den Fensterrand hinaus (WP-58), Gruppenköpfe und Verbindungen (WP-66), Spaltenbreite und -reihenfolge im AG Grid;
  - Monaco: Fokus, Tab, Tastenkürzel, Vorschlagsliste, Doppel-/Dreifachklick; Kontextmenüs und Auswahlfelder;
  - Datei-Dialoge, Zwischenablage, Absturz des Renderers (`WebViewCrashGuard`);
  - Ruhezustand, Sperren/Entsperren, RDP trennen und verbinden, Dock bzw. Monitorwechsel und DPI (soweit am Rechner des Nutzers möglich, sonst durch den Nutzer);
  - Neustart nach einem Update (Velopack-Testpaket).
- **Offen:**
  - **Version des Forks:** RepoBoard hat 1.2.2, 1.3.0 ist verfügbar (Backlog von RepoBoard, B13). Laut RepoBoard ADR 0001 haben beide Repos dieselben Versionen. Vorschlag: mit der Version starten, die RepoBoard dann hat; 1.3.0 in beiden zusammen heben, mit Release-Notizen und Prüfliste.
  - **Lizenzhinweise:** FerretSharp legt bisher keine `THIRD-PARTY-NOTICES.txt` ins Paket. Der Fork ist Apache-2.0 und verlangt eine Kopie der Lizenz; dasselbe gilt schon heute für Serilog (Apache-2.0) und die MIT-Teile (AG Grid, Monaco, Lucide, SpreadCheetah, .NET-Pakete …). Vorschlag: wie in RepoBoard, also eine Datei neben `FerretSharp.exe` und ein Test, der jedes ausgelieferte Paket mit Version darin verlangt. Die JS-Bibliotheken unter `wwwroot/lib` kommen mit dazu.
  - Soll `WebViewSizeWatch` ganz gehen, oder eine kleine Diagnose der Größen (Fenster → Controller → Seite) bleiben? Vorschlag: ganz entfernen, `DisplayWatch` loggt die Anzeigewechsel weiter.
  - Leeres erstes Bild: In RepoBoard kommt beim Zeigen aus dem Infobereich ein Bild in Themenfarbe, weil WebView2 die Seite beim Verstecken des Fensters auf `hidden` setzt; dort hingenommen. FerretSharp hat keinen Infobereich, beim Minimieren blieb die Seite in RepoBoard `visible`. Vermutlich also kein Thema; falls doch (z. B. nach dem Sperren), gilt dieselbe Grenze?

## Offene UX-Fragen
(keine)
