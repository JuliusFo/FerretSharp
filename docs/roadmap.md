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
Claude hat den Backlog am 2026-11-12 priorisiert; der Nutzer hat die Vorschläge hier eintragen lassen. **Zuschnitt und Inhalt sind Vorschlag (nicht bestätigt)** und werden beim Start wie üblich abgestimmt. Die Einzelheiten stehen weiter im Backlog, die Einträge dort verweisen hierher. Abhängigkeiten: WP-80 braucht WP-87; WP-47 ist ohne die Messungen von WP-86 gebaut (Dauer im Log, `docs/work-packages/wp-47-since-last-visit.md`); WP-88 teilt die gelesenen Spalten mit dem Modellvergleich (WP-86 liest das Modell dafür ggf. über eine eigene Session). Einschätzung der Dringlichkeit (Vorschlag): WP-86 zuerst; WP-87 vor WP-80. Gebaut: die Fixes „Robustheit“ (`docs/work-packages/fix-robustness.md`) und WP-85 (`docs/work-packages/wp-85-key-edit-integrity.md`).

### WP-86 Reaktionszeit über das VPN: messen, dann weniger Roundtrips
Branch `wp/86-vpn-roundtrips`. Backlog „Reaktionszeit über das VPN“ (Messen, Punkte 2 und 3, „Hänger beim Verbinden“ a und b); der Schema-Cache (Punkt 1) ist mit WP-47 gebaut.
- Messen: je Nutzeraktion (Verbinden, Tabelle öffnen, Block laden) Dauer, Roundtrips und Zeilen ins Log, zusammengefasst je Aktion; Integrationstests mit nachgestellter VPN-Latenz (Toxiproxy oder der TCP-Proxy aus „Abbrechen über VPN“, ~40 ms je Richtung).
- Danach nach den Zahlen: `GetDetailsAsync` mit weniger Roundtrips (Keys/IOT zusammen, Vorladen beim Auswählen im Explorer); Workspace-Session des aktiven Workspaces parallel zum Schema-Laden öffnen; C#-Modell über eine eigene Session lesen bzw. „Lade Struktur …“ mit Grund. (Command-Timeout für Dictionary-Abfragen: Vorschlag 2026-12-04, nicht bestätigt, nach WP-101 verschieben – braucht keine Messung.)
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
Claude hat am 2026-11-19 Ideen zur Bedienung gesammelt; der Nutzer hat je Idee entschieden, die Mockups gesehen und den Zuschnitt in diese Pakete bestätigt. **Die Einzelheiten unter „Vorschlag“ sind nicht bestätigt** und werden beim Start abgestimmt. Abgelehnt („brauche ich erstmal nicht“): Umgebung in Windows-Titelleiste und Taskleiste, Zeilenvergleich über Verbindungen hinweg (Backlog). Abhängigkeiten: WP-92 ist gebaut (die Workspace-Übersicht von WP-39 ist ein Panel des Docks), und WP-93 erweitert das Formular, das jetzt ein Panel des Docks ist.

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

### WP-99 FerretSharp als MCP-Server
Branch `wp/99-mcp-server`. Backlog „Statements der App, Visual Studio“ (FerretSharp als MCP-Server, Ideensammlung 2026-10-14, ausgearbeitet 2026-12-03 – dort die Liste der Tools je Stufe). Lesender Zugriff für Claude Code und andere Agenten auf Schema, C#-Modell, Daten und Diagnose, über die bestehenden Wege (Lesesperre, ADR 0006).
- **M1 gebaut** (2026-12-03, `docs/work-packages/wp-99-mcp-server.md`, ADR 0058): Transport, Freigabe und Prod wie dort entschieden.
- **M2 gebaut** (2026-12-03, selbes Protokoll, Abschnitt „Meilenstein M2“): Stufe „Schema und Daten“, `query_table`, `count`, `run_select` (nie auf Prod, nie mit ausgeblendeten Spalten), `explain_plan`, eigene Read-only-Session, für Agenten ausgeblendete Spalten. Entschieden (Nutzer, 2026-12-03): Prod darf von Hand auf „Schema und Daten“, `run_select` bleibt dort gesperrt; `linq_to_sql` nicht in M2 (Backlog).
- **M3 gebaut** (2026-12-04, selbes Protokoll, Abschnitt „Meilenstein M3“): Schalter „Agenten dürfen im Fenster handeln“, `open_tab`, `put_sql_in_editor`, `propose_changes` (Dialog, erst nach Annahme ausstehend), `list_scripts`/`run_script`. Entscheidungen des Nutzers vom 2026-12-04 im ADR 0058, Nachtrag M3.
- **M4 gebaut** (2026-12-04, selbes Protokoll, Abschnitt „Meilenstein M4“): `server_load`, `lock_waits`, `app_statements` mit eigenem Schalter. Entscheidungen im ADR 0058, Nachtrag M4.
- Entschieden (Nutzer, 2026-12-03): **ein ADR für alle vier Stufen** – Freigabe-, Sicherheits- und Session-Modell einmal entworfen –, dann **ein Paket mit Meilensteinen M1–M4**, jeder für sich fertig (Tests, Texte, Doku, CHANGELOG) und releasbar; nach jedem Meilenstein kann der Nutzer anhalten.
- Vorschlag (nicht bestätigt), Meilensteine:
  - **M1 – Host und Metadaten:** MCP-Server in der App (Loopback oder Named Pipe, Token je Sitzung), Freigabe je Verbindung (Standard aus), Anzeige „Agent liest“ und Protokoll der Aufrufe in der App. Tools ohne Tabellendaten: `list_connections`, `find_objects` (auch über C#-Namen), `describe_table`, `relations`/`paths_between`, `get_ddl`, `plsql_source`/`search_plsql`, `model_report`, `column_usage`, `compare_schemas`.
  - **M2 – Daten lesen:** `query_table` über das Filtermodell und den `QueryBuilder`, `run_select` durch `ExecuteReaderAsync` (höchstens auf Nicht-Prod), `explain_plan`, `count`; Zeilen- und Zeichenlimits, ausblendbare Spalten, Werte über die Präsentationsschicht; eigene Session (`linq_to_sql` und „im Workspace X lesen“ im Backlog).
  - **M3 – Brücke zur Oberfläche:** `open_tab` (wie die Links aus ADR 0026), `put_sql_in_editor` ohne Ausführung, `propose_changes` nur als Pending – Schreiben und Commit bleiben beim Nutzer, kein neuer Schreib-, DDL- oder PL/SQL-Weg. Dazu lesende SQL-Skripte mit `@param`-Kopf als Tools.
  - **M4 – Diagnose:** `app_statements` (AppTrace), `server_load` mit Top-Statements, `lock_waits`. Entschieden (Nutzer, 2026-12-04): `server_load`/`lock_waits` brauchen „Schema und Daten“, gehen auch auf Prod, SQL immer ohne Literale, Sessions mit DB-User, Programm und Modul, ohne OS-User und Rechner; `app_statements` nur mit eigenem Schalter in Einstellungen › Agenten (Standard aus), nur für Apps, an die der Nutzer sich gehängt hat, SQL ohne Literale.

### WP-103 Frei definierbare Umgebungen, „Produktiv“ als Haken
Branch `wp/103-custom-environments`. Idee des Nutzers (2026-12-05): statt der festen Umgebungen Dev/Test/Prod/Sonstige eine frei definierbare Liste, Prod als zusätzlicher Haken. Keine Abhängigkeiten.
- **Ausgangslage:** `ConnectionKind` (Enum, im JSON `dev`/`test`/`prod`/`other`) mischt zwei Dinge – Bezeichnung/Aussehen und Schutzstufe. Wirkung hat nur `Prod`: etwa 15 Stellen fragen `Kind == ConnectionKind.Prod` ab (Read-only-Vorgabe `IsReadOnlyByDefault`, `MasksValues`, Freischalten mit eingetipptem Namen, Commit-/DDL-Bestätigungen in SQL- und LINQ-Ansicht, Warnungen beim Verlassen/Schließen in `WorkspaceLifecycle`, Agenten: `run_select` gesperrt, Warnung im Verbindungsdialog, `AgentConnections`, `AgentToolbox.Ui`; Import: „ein überschriebenes Prod bleibt Prod“). Dev/Test/Sonstige ändern nur Farbe (`kind-*`-Klassen), Kürzel (`ConnectionKindInfo.Short`), Sortierung (`ConnectionSearch`: Enum-Reihenfolge) und Suche (`Kind.ToString()`).
- Entschieden (Nutzer, 2026-12-05): Umgebungen frei definierbar, Prod ist ein Haken. Dazu, nach den Empfehlungen von Claude:
  - **Der Haken hängt an der Umgebung, nicht an der Verbindung.** Aussehen und Schutz passen dann immer zusammen – keine Verbindung mit Kürzel „PROD“ ohne Schutz und keine harmlos aussehende mit Schutz. Ist derselbe Typ bei einem Kunden produktiv, beim anderen nicht, sind das zwei Umgebungen (z. B. „Test (produktiv)“ mit Haken). Eine einzelne Verbindung absichern geht weiter über ihren eigenen Schalter „Schreibgeschützt“.
  - **Eine globale Liste**, keine je Gruppe oder Kunde – den Kunden trennt die Verbindungsgruppe („Kunde A › Abnahme“ und „Kunde B › Abnahme“ teilen sich „Abnahme“). **Eingebaut bleiben nur die heutigen vier**; weitere (Abnahme, Schulung, Integration …) legt der Nutzer selbst an.
  - **Farbe aus einer festen Palette** (etwa acht Design-Tokens, hell und dunkel geprüft) **ohne Rot**; Rot ist Umgebungen mit Haken vorbehalten: Was rot ist, ist produktiv, und umgekehrt. Fehlt eine Farbe, kommt sie in die Palette.
  - **„Sonstige“ bleibt eingebaut**, umbenennbar, aber **nicht löschbar** – neutrales Ziel des Imports, wenn der Name nichts verrät (`ConnectionKindGuess`, `ConnectionImportPlan`). Dev, Test und Prod sind löschbar, sobald keine Verbindung sie nutzt.
- Vorschlag (nicht bestätigt), Modell:
  - **Umgebung** als Record (`ConnectionEnvironment`: Id, Name, Kürzel, Farbe, `IsProduction`), Liste in fester Reihenfolge. Die Verbindung hält nur die Id (`Kind` wird zu `Environment`).
  - **Eine Stelle entscheidet „produktiv“:** alle heutigen `Kind == ConnectionKind.Prod`-Abfragen gehen über eine Methode (z. B. `ConnectionEnvironments.IsProduction(profile)`), keine Kopie der Regel an 15 Stellen. **Unbekannte Id → geschützt** (wie Prod behandelt, angezeigt als „Unbekannt“), damit eine fehlende oder kaputte Definition nie still den Schutz nimmt.
  - **Eingebaute Umgebungen** mit den heutigen Ids `dev`, `test`, `prod`, `other`: Alte `connections.json` lesen sich ohne Umbau (die Ids sind die heutigen Enum-Werte). Namen der eingebauten bleiben übersetzt (resx), solange der Nutzer sie nicht umbenennt; eigene sind Freitext. Eingebaute lassen sich umbenennen, umfärben und umsortieren; gelöscht wird eine Umgebung nur, wenn keine Verbindung sie nutzt („Sonstige“ nie, siehe oben).
  - **Speicherort:** in `connections.json` neben den Verbindungen (eine Datei, atomar geschrieben, Export/Import nehmen die Definitionen mit). `ConnectionStore.CurrentVersion` 1 → 2, sobald eine eigene Umgebung oder geänderte eingebaute gespeichert ist – eine ältere FerretSharp meldet dann „Datei aus neuerer Version“ statt an einer unbekannten Id zu scheitern.
- Vorschlag (nicht bestätigt), Schutz:
  - **Prod-Optik kommt vom Haken, nie von der Farbe:** roter Rahmen (`.app.is-prod`), Prod-Badge, rote Schrift des Kürzels. Eine produktive Umgebung ist immer rot; die Farbwahl ist für sie gesperrt (Palette ohne Rot, entschieden oben).
  - **Haken entfernen oder produktive Umgebung umhängen** braucht eine Bestätigung, die die betroffenen Verbindungen nennt; offene Sessions behalten ihren Schutz bis zum neuen Verbinden (wie heute `SessionDiffers`, dort zählt dann der Haken, nicht Name oder Farbe). Den Haken setzen wirkt wie heute „Art auf Prod“: neue Sessions schreibgeschützt, Maskierung ab sofort.
  - Agenten: `list_connections` nennt Name der Umgebung und `production: true/false` statt `Kind.ToString()`; alle Agenten-Regeln hängen am Haken.
- Vorschlag (nicht bestätigt), Import/Export:
  - FerretSharp-Datei: Umgebungen per Id und Name abgleichen; unbekannte werden angelegt (mit ihrem Haken) oder in der Vorschau einer vorhandenen zugeordnet. „Ein überschriebenes Prod bleibt Prod“ und „geraten → schreibgeschützt“ gelten weiter, jetzt über den Haken.
  - DBeaver/SQL Developer: Erkennung am Namen (`ConnectionKindGuess`) zielt auf die eingebauten Umgebungen; zusätzlich passen Name oder Kürzel einer eigenen Umgebung als Wort im Verbindungsnamen. DBeaver kennt eigene Verbindungstypen mit Namen und Farbe – sie als Umgebungen übernehmen: Backlog, nicht in diesem Paket.
- Vorschlag (nicht bestätigt), Oberfläche:
  - Verwalten über einen Dialog „Umgebungen verwalten…“ auf der Verbindungsseite (wie die Verbindungsgruppen): Liste mit Ziehen zum Sortieren, Name, Kürzel, Farbe, Haken „Produktiv“, Zahl der Verbindungen je Umgebung.
  - Verbindungsdialog: Auswahl wie heute, mit den definierten Umgebungen; daneben „Neue Umgebung…“.
  - Alle Stellen mit `ConnectionKindInfo` (Umschalter, Verbindungsmenü, Tabellenmenü „In … öffnen“, Spalten hinzufügen, Link-Dialog, App-Statements, Kopieren in eine andere Verbindung) zeigen Kürzel und Farbe der Umgebung; die Farbe kommt als CSS-Variable statt als feste `kind-*`-Klasse.
  - Sortierung innerhalb einer Gruppe nach der Reihenfolge der Liste, Suche über Name und Kürzel der Umgebung.
- Tests: Core – alte Datei liest sich unverändert, unbekannte Id ist geschützt, Haken steuert Read-only-Vorgabe und Maskierung, Import-Abgleich und „Prod bleibt Prod“, Sortierung/Suche; UI (bUnit) – Badge und Rahmen nach Haken bei beliebiger Farbe (`WorkspaceBadgeTests`), Bestätigung beim Entfernen des Hakens. `ReadOnlyTests` bleiben unberührt (kein neuer Weg zur Datenbank).
- Doku: ADR (Prod-Modell und Speicherformat ändern sich), `docs/architecture.md` (Verbindungs-Record, Sortierung), `docs/features.md`, CLAUDE.md-Invarianten sprechen weiter von „Prod“ – dort einmal festhalten, dass damit „Umgebung mit Haken Produktiv“ gemeint ist.

## Vorschläge aus der Backlog-Priorisierung (2026-12-04)
Claude hat den Backlog am 2026-12-04 erneut priorisiert (Maßstab: Invariante oder Sicherheit berührt, trifft den Alltag über das VPN, bremst jedes weitere Paket); der Nutzer hat die Vorschläge hier eintragen lassen. **Zuschnitt, Inhalt und Dringlichkeit sind Vorschlag (nicht bestätigt)** und werden beim Start wie üblich abgestimmt. Die Einzelheiten stehen weiter im Backlog, die Einträge dort verweisen hierher. Einschätzung der Dringlichkeit (Vorschlag): WP-100, dann WP-101 (WP-102 ist gebaut, `docs/work-packages/wp-102-integration-tests-windows.md`); danach die INVISIBLE-Spalten (Backlog „Bekannte Fehler und Lücken“, vom Nutzer am 2026-11-12 als eigenes Paket entschieden, noch ohne Nummer). Für die schon geplanten Pakete gilt weiter die Einschätzung vom 2026-11-12 (WP-86 zuerst, WP-87 vor WP-80). Keine Abhängigkeiten untereinander.

### WP-100 Nachlese zu WP-94 und WP-99: Prod-Log und Agenten
Branch `wp/100-prod-log-agents`. Offene Punkte aus den Reviews der beiden zuletzt gebauten Pakete, die an den Invarianten (Prod-Log ohne Werte) oder an der Verlässlichkeit hängen. Backlog „Bekannte Fehler und Lücken“ und „SQL-Editor, PL/SQL, Explain-Plan“ (aus dem Code-Review von WP-94).
- **Oracle-Fehlertexte im Prod-Log:** stehen auch auf Prod im Log (`QueryErrorLog`); mit PL/SQL können sie Werte tragen (`RAISE_APPLICATION_ERROR(-20001, 'x ' || wert)`). Vorschlag aus dem Backlog: auf Prod nur den Fehlercode loggen. Offen: auch der Fehlerdialog, oder nur das Log?
- **Zahlen im Agenten-Protokoll:** Der Gegenstand im Protokoll des Docks „Agenten“ hält das SQL von `run_select` ohne Text-Literale, Zahlen bleiben (`WHERE ID = 4711`); `.claude/rules/mcp.md` sagt „nie ein Zeilenwert“. Offen (Frage an den Nutzer): Zahl-Literale ebenfalls maskieren oder die Regel auf „keine Text-Literale“ fassen.
- **Agenten teilen eine Session:** Gibt ein Agent einen Aufruf auf, setzen `AgentRows`/`AgentDiagnostics` die Agenten-Session zurück, ein gleichzeitiger Aufruf eines anderen Agenten scheitert mit. Ausweg: eine Session je Agent oder Zurücksetzen nur, wenn kein anderer Aufruf läuft.
- **Skriptlauf nach unerwarteter Ausnahme:** In `SqlView.ExecuteAsync` (nur `finally`) fällt `FinishAsync` aus – Tabs und Schema laden nicht neu, auch nach DML.
- Wahlweise, klein: `RequestRedo` prüft den Sperrgrund selbst (`RefusedException` statt `InvalidOperationException`); JSON der Werkzeug-Antworten mit `UnsafeRelaxedJsonEscaping` (kein HTML, spart Zeichen).

### WP-101 Hänger über ein stilles VPN: jeder Wartepunkt abbrechbar
Branch `wp/101-silent-vpn-cancel`. Stellen, an denen eine still gewordene Verbindung die App warten lässt, bis TCP aufgibt – weder Zeitgrenze noch „Abbrechen“ helfen. Backlog „Bekannte Fehler und Lücken“, „Verbindungen, Sessions, Workspaces“ und „SQL-Editor, PL/SQL, Explain-Plan“. Braucht keine Messung aus WP-86.
- Lesen im Workspace ohne Break: Annehmen eines Agenten-Vorschlags und Zurücksetzen aus der Zeitreise lesen über die Session des Workspaces, `SessionGate` gibt einen laufenden Aufruf nur beim Schließen frei.
- Nach einem PL/SQL-Block (WP-94) und auf dem Schreibweg: Roundtrip danach, `RollBackFlushAsync` und `EndTransactionCoreAsync` ohne Abbruch.
- Dictionary-Abfragen ohne Command-Timeout („Hänger beim Verbinden“, Punkt b; aus WP-86 herübergenommen).
- `ActiveConnection.ConnectAsync`: Eine `OperationCanceledException` des Treibers ohne Abbruch durch den Nutzer zeigt still „getrennt“ statt eines Fehlers.
- Weg überall derselbe wie bei `RunProgress`: „Session trennen“ (`WorkspaceLifecycle.ResetSessionAsync`) anbieten, sobald ein Aufruf über die Zeitgrenze läuft. Test über `BreakProxy` (Integrationstests, „Abbrechen über VPN“), erweitert um einen Modus, der ab einem Zeitpunkt nichts mehr weiterreicht.
- Offen: Zeitgrenze je Art (Dictionary, Lesen, nach dem Schreiben) fest oder in den Einstellungen; was „Session trennen“ mitten in einer offenen Schreibtransaktion dem Nutzer sagt (die Transaktion ist dann weg).

## Offene UX-Fragen
(keine)
