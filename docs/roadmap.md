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
- **Meldungsverlauf:** seit 2026-12-06 ein eigenes Paket, WP-110 (unten).
- **Ctrl+C auf markierte ganze Spalten über der Grenze** (WP-58): Ist die Zeilenzahl bekannt und Zeilen × Spalten über 100 000, wird nicht gelesen, sondern sofort gemeldet, dass es zu viele Zellen sind, mit einem Knopf zum Export. Bei unbekannter Zeilenzahl bleibt es wie heute (lesen bis zur Grenze, dann „nichts kopiert“).

## Vorschläge aus der Backlog-Priorisierung (2026-11-12)
Claude hat den Backlog am 2026-11-12 priorisiert; der Nutzer hat die Vorschläge hier eintragen lassen. **Zuschnitt und Inhalt sind Vorschlag (nicht bestätigt)** und werden beim Start wie üblich abgestimmt. Die Einzelheiten stehen weiter im Backlog, die Einträge dort verweisen hierher. Abhängigkeiten: WP-80 braucht WP-87; WP-47 ist ohne die Messungen von WP-86 gebaut (Dauer im Log, `docs/work-packages/wp-47-since-last-visit.md`); WP-88 teilt die gelesenen Spalten mit dem Modellvergleich (WP-86 liest das Modell dafür ggf. über eine eigene Session). Einschätzung der Dringlichkeit (Vorschlag): WP-86 zuerst; WP-87 vor WP-80. Gebaut: die Fixes „Robustheit“ (`docs/work-packages/fix-robustness.md`) und WP-85 (`docs/work-packages/wp-85-key-edit-integrity.md`).

### WP-86 Reaktionszeit über das VPN: messen, dann weniger Roundtrips
Branch `wp/86-vpn-roundtrips`. Backlog „Reaktionszeit über das VPN“ (Messen, Punkte 2 und 3, „Hänger beim Verbinden“ a und b); der Schema-Cache (Punkt 1) ist mit WP-47 gebaut.
- Messen: je Nutzeraktion (Verbinden, Tabelle öffnen, Block laden) Dauer, Roundtrips und Zeilen ins Log, zusammengefasst je Aktion; Integrationstests mit nachgestellter VPN-Latenz (Toxiproxy oder der TCP-Proxy aus „Abbrechen über VPN“, ~40 ms je Richtung).
- Danach nach den Zahlen: `GetDetailsAsync` mit weniger Roundtrips (Keys/IOT zusammen, Vorladen beim Auswählen im Explorer); Workspace-Session des aktiven Workspaces parallel zum Schema-Laden öffnen; C#-Modell über eine eigene Session lesen bzw. „Lade Struktur …“ mit Grund. (Grenze für Dictionary-Abfragen: gebaut in WP-101, `docs/work-packages/wp-101-silent-vpn-cancel.md`.)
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
- Entschieden (Nutzer, 2026-12-09, beim Start von WP-114): Die aufklappbare Liste unter „Referenziert von“ entfällt; stattdessen „Im Detailbereich zeigen“ (WP-114, `ShellState.OpenLinkedWhereSet` bzw. `DetailPane.Show`), Zahlen und „Als Tab öffnen“ bleiben. Damit fallen auch die Vorschläge zur Liste (erst beim Aufklappen lesen, höchstens 10 Zeilen, welche Spalten) weg.
- Offen: auch im Formular von SQL-Ergebnis und LINQ-Konsole (Herkunft der Spalten, WP-48) – dort ohne Detailbereich, also nur Zahlen und „Als Tab öffnen“.

## Weitere Pakete

### WP-94 PL/SQL im SQL-Editor ausführen – Stufe 2
Branch `wp/94-plsql-execute`. Stufe 1 (anonyme Blöcke und `CALL` im SQL-Editor) ist gebaut: Protokoll `docs/work-packages/wp-94-plsql-execute.md` mit Entscheidungen und Spike, ADR 0053.
- Vorschlag (nicht bestätigt):
  - **Stufe 2 – Prozedur aufrufen:** Parameter-Dialog aus `PlSqlSubprogram`, der Block entsteht in `Core/Query` mit Binds; OUT-Werte, `SYS_REFCURSOR` als Grid; zuerst nur skalare Typen. Läuft über denselben Weg (`ExecutePlSqlAsync`).
  - Kompilieren (`CREATE OR REPLACE PROCEDURE/PACKAGE…`) läuft über den Schemaweg ohne Transaktion und bleibt eine eigene Stufe im Backlog.

## Vorschläge aus der Backlog-Priorisierung (2026-12-04)
Claude hat den Backlog am 2026-12-04 erneut priorisiert (Maßstab: Invariante oder Sicherheit berührt, trifft den Alltag über das VPN, bremst jedes weitere Paket); der Nutzer hat die Vorschläge hier eintragen lassen. **Zuschnitt, Inhalt und Dringlichkeit sind Vorschlag (nicht bestätigt)** und werden beim Start wie üblich abgestimmt. Die Einzelheiten stehen weiter im Backlog, die Einträge dort verweisen hierher. Einschätzung der Dringlichkeit (Vorschlag): WP-100 (WP-101 und WP-102 sind gebaut, `docs/work-packages/wp-101-silent-vpn-cancel.md`, `docs/work-packages/wp-102-integration-tests-windows.md`); danach die INVISIBLE-Spalten (Backlog „Bekannte Fehler und Lücken“, vom Nutzer am 2026-11-12 als eigenes Paket entschieden, noch ohne Nummer). Für die schon geplanten Pakete gilt weiter die Einschätzung vom 2026-11-12 (WP-86 zuerst, WP-87 vor WP-80). Keine Abhängigkeiten untereinander.

### WP-100 Nachlese zu WP-94 und WP-99: Prod-Log und Agenten
Branch `wp/100-prod-log-agents`. Offene Punkte aus den Reviews der beiden zuletzt gebauten Pakete, die an den Invarianten (Prod-Log ohne Werte) oder an der Verlässlichkeit hängen. Backlog „Bekannte Fehler und Lücken“ und „SQL-Editor, PL/SQL, Explain-Plan“ (aus dem Code-Review von WP-94).
- ~~Oracle-Fehlertexte im Prod-Log~~ – erledigt in R11 (Review 3.75.0 Schreibweg, A17; Entscheidung des Nutzers 2026-12-08): Oracle 23 trägt schon bei normalem DML Werte im Fehlertext, deshalb halten Log und SQL-Verlauf auf Prod nur die Fehlercodes (`DatabaseException.LogText`); der Fehlerdialog bleibt vollständig.
- **Zahlen im Agenten-Protokoll:** Der Gegenstand im Protokoll des Docks „Agenten“ hält das SQL von `run_select` ohne Text-Literale, Zahlen bleiben (`WHERE ID = 4711`); `.claude/rules/mcp.md` sagt „nie ein Zeilenwert“. Offen (Frage an den Nutzer): Zahl-Literale ebenfalls maskieren oder die Regel auf „keine Text-Literale“ fassen.
- **Agenten teilen eine Session:** Gibt ein Agent einen Aufruf auf, setzen `AgentRows`/`AgentDiagnostics` die Agenten-Session zurück, ein gleichzeitiger Aufruf eines anderen Agenten scheitert mit. Ausweg: eine Session je Agent oder Zurücksetzen nur, wenn kein anderer Aufruf läuft.
- **Skriptlauf nach unerwarteter Ausnahme:** In `SqlView.ExecuteAsync` (nur `finally`) fällt `FinishAsync` aus – Tabs und Schema laden nicht neu, auch nach DML.
- Wahlweise, klein: `RequestRedo` prüft den Sperrgrund selbst (`RefusedException` statt `InvalidOperationException`); JSON der Werkzeug-Antworten mit `UnsafeRelaxedJsonEscaping` (kein HTML, spart Zeichen).

## Pakete aus der UX-Ideensammlung (2026-12-06)
Claude hat am 2026-12-06 die UI/UX-Arbeit durchgesehen und Ideen gesammelt. Der Nutzer hat sechs davon als Pakete eintragen lassen: vier neue Ideen, dazu den Meldungsverlauf (bisher kleines Thema) und das Formatieren aus dem Backlog. Am 2026-12-07 kam das zweite Fenster als WP-112 dazu. **Zuschnitt und Inhalt sind Vorschlag (nicht bestätigt)** und werden beim Start wie üblich abgestimmt. Die Größen sind Schätzungen von Claude.

Die Pakete hängen nicht voneinander ab. WP-108 und WP-111 bauen aber beide Monaco-Provider in `monaco.js` und `SqlView.razor` und sollten deshalb nacheinander laufen, nicht gleichzeitig.

Nicht eingetragene Ideen derselben Sammlung (Entscheidung offen): Merkliste für Testdatensätze, Oracle-Fehler mit Aktion, Grid-Dichte und Zoom, Diagramme als SVG/PNG, FK-Vorschau beim Hovern.

### WP-106 Filtern aus dem Zellmenü
Branch `wp/106-cell-menu-filter`. Größe: klein. Heute geht „nach diesem Wert filtern“ nur im Spalten-Inspektor (`ColumnInspection.FilterOf`, WP-92). In DBeaver und TablePlus ist das der häufigste Griff im Zellmenü.

Vorschlag (nicht bestätigt):
- **Neue Einträge im Zellmenü** (`GridContextMenu`): „= dieser Wert“, „≠ dieser Wert“, „ist NULL“ bzw. „ist nicht NULL“. Die Filterzeile entsteht über `FilterOf` und wird sofort angewendet, wie „Anwenden“ im Inspektor.
- **Markierte Zellen einer Spalte:** zusätzlich „in markierten Werten“. Die Werte kommen aus demselben Lesen wie `MarksCopy.InList`.
- **Kombination:** Eine neue Zeile hängt sich per UND an den bestehenden Filter. Mit Shift landet sie in einer ODER-Gruppe (WP-50).
- **Auch im Detailbereich** (seit `feat/detail-pane-filters` hat er eine eigene Filterleiste): Die Zeile landet in seiner Leiste, nicht in der des Tabs.
- **Wo es fehlt:** nur in Tabellen-Tabs. Nicht im SQL-Modus, nicht in der Zeitreise (wie beim Inspektor) und nicht bei LOB-Spalten.
- **Werte:** über die Präsentationsschicht, also das Enum mit Namen.
- Offen:
  - Soll „≠ dieser Wert“ die NULL-Zeilen mit einschließen? Oracle-`<>` schließt sie aus, das überrascht oft.
  - Im SQL-Ergebnis bei bekannter Herkunft (`SqlResultOrigins`) einen gefilterten Tabellen-Tab öffnen – hier mitnehmen oder später?

### WP-107 Kopieren für Menschen: HTML und Markdown
Branch `wp/107-copy-html-markdown`. Größe: klein. Fortsetzung von WP-58 („Als Tabelle kopieren“, `CellCopies`, `MarksCopy.Table`).

Vorschlag (nicht bestätigt):
- **„Als Tabelle kopieren“ mit HTML:** Neben dem Text liegt zusätzlich HTML auf der Zwischenablage. Teams, Outlook, Confluence und Word fügen dann eine echte Tabelle ein, mit Kopfzeile und rechtsbündigen Zahlen.
- **Neuer Eintrag „Als Markdown kopieren“** für Tickets in Azure DevOps und GitHub. `|` und Zeilenumbrüche werden maskiert, wie im Markdown-Export des Schema-Vergleichs.
- **Wo der Code liegt:**
  - Den Text von HTML-Tabelle und CF_HTML-Kopf (Offsets in UTF-8-Bytes) baut Core, rein und testbar.
  - Die App legt beides über WPF `DataObject` auf die Zwischenablage (`DataFormats.Html` und `UnicodeText`). `IClipboardService` bekommt dafür eine Methode für mehrere Formate.
  - Kein Paket nötig.
- **Sicherheit:** Jeder Zellwert ist fremder Text und wird HTML-kodiert. Es gibt keine Links und kein Markup aus Werten.
- **Grenze:** dieselbe wie Ctrl+C (WP-58, 100 000 Zellen). Ab einer kleineren Grenze kommt nur noch Text, Vorschlag: 10 000 Zellen.
- **Excel-Falle:** Liegt HTML auf der Zwischenablage, nimmt Excel das HTML statt des Texts. Werte wie `00123` oder lange Zahlen wandelt Excel dann um, und Text, der mit `=` beginnt, kann als Formel ankommen (Backlog „Formeln entschärfen“). Deshalb kommt HTML nur bei „Als Tabelle kopieren“ dazu, Ctrl+C bleibt reiner Text. Textzellen bekommen `mso-number-format:"\@"`, das Verhalten in Excel ist beim Start zu prüfen.
- Offen: Soll die HTML-Tabelle die Farbe der Umgebung tragen oder neutral sein? Vorschlag: neutral.

### WP-108 Der SQL-Editor kennt das Schema beim Tippen
Branch `wp/108-sql-schema-hints`. Größe: mittel. Fortsetzung von WP-17 und WP-18. Die Vervollständigung (`SqlCompletion`) kennt Tabellen, Aliase und Spalten samt C#-Namen schon. Hover gibt es bisher nur für den Skriptkopf (`ScriptHeaderHelp.HoverAsync`). Fehler-Marker kommen erst nach ORA-00904 oder ORA-00942, also nach einem Roundtrip.

Vorschlag (nicht bestätigt):
- **Hover** über Tabelle, View, Synonym, Spalte oder Alias. Er zeigt:
  - Typ, NULL und Kommentar,
  - Entity und Property mit CLR-Typ,
  - FK-Ziel,
  - bei Enum-Spalten die Werte mit Namen.

  Die Auflösung ist dieselbe wie bei der Vervollständigung (Owner, Synonyme, Aliase, WP-48).
- **Inlay-Hints für Enum-Werte:** Hinter `STATUS = 'O'` und in `IN ('O', 'G')` steht grau `Offen` bzw. `Gesperrt`. Die Werte kommen aus dem C#-Modell (`ClrModelMapping`). Abschaltbar in den Einstellungen.
- **Marker für unbekannte Namen:** aus dem Schema-Cache, ohne Roundtrip, als Warnung und nicht als Fehler.
  - Eine Tabelle wird nur markiert, wenn die Objekte ihres Owners geladen sind und weder ein Synonym noch eine CTE passt.
  - Eine Spalte wird nur markiert, wenn ihre Tabelle eindeutig aufgelöst ist und ihre Spalten schon im Cache liegen. Es gibt kein Nachladen nur für Marker.
  - Nie markiert werden PL/SQL-Blöcke, DB-Links, Funktionen, Pseudospalten (`ROWID`, `LEVEL`, `NEXTVAL`) und Namen hinter Anführungszeichen mit Kleinbuchstaben, solange der Cache sie nicht kennt.
- **Quick-Fix „Meintest du …?“** als Monaco-Code-Action. Er nimmt den nächsten Namen nach Editierdistanz. Ist das Geschriebene ein C#-Property- oder Entity-Name (`KundeId`), ersetzt er es durch den Spaltennamen (`KUNDE_ID`).
- **Wo der Code liegt:** Die Logik steht in C# unter `Core/Query/SqlEditor`, auf `SqlTokenizer` und der Objektauflösung von `SqlCompletion`. `monaco.js` registriert nur die Provider (`registerHoverProvider` gibt es, dazu `registerInlayHintsProvider`, `registerCodeActionProvider` und `setModelMarkers`) und reicht an .NET weiter. Kein Paket nötig.
- **Kosten:** Monaco fragt bei jeder Änderung. Marker und Hints laufen deshalb verzögert (Vorschlag: 300 ms Ruhe) und nur für das Statement am Cursor bzw. den sichtbaren Bereich.
- Offen:
  - Gilt das auch für den LINQ-Konsolen-Editor? Vorschlag: nein, der hat Roslyn (Backlog).
  - Sollen Marker für Spalten nachladen dürfen? Das wäre eine Dictionary-Abfrage je Tabelle über das VPN.

### WP-109 Tab beobachten
Gebaut (Branch `wp/109-watch-tab`), Planung, Entscheidungen und Vorschläge: `docs/work-packages/wp-109-watch-tab.md`, Nachtrag zu ADR 0047.

### WP-110 Meldungsverlauf
Branch `wp/110-notice-history`. Größe: klein. Bisher ein kleines Thema (`small-notice-history`), vom Nutzer gewünscht (UX-Ideensammlung 2026-11-19); Backlog „Verbindungen, Sessions, Workspaces“. Meldungen der Statusleiste (`ShellState.Notice`, z. B. `FillNotice`, Export fertig, Neuverbinden, Verbindung im Hintergrund verloren, Fehler im Hintergrund) sind flüchtig: Die nächste Meldung ersetzt die vorige.

Vorschlag (nicht bestätigt):
- **Speicher:** `ShellState` hält die letzten 50 Meldungen, nur für die Laufzeit. Jede hat Uhrzeit, Verbindung (mit Farbe der Umgebung) und Warnungen.
- **Statusleiste:** ein Symbol mit Zähler für ungelesene Fehler und Warnungen. Ein Klick öffnet die Liste, neueste oben. Das Öffnen setzt alles auf gelesen.
- **Links** einer Meldung (`Notice.Links`) bleiben klickbar, solange ihr Ziel noch existiert, sonst grau.
- **Fehlerdialoge** (`ErrorReport`) kommen mit ihrem Titel in die Liste, ohne Stapel und ohne SQL.
- **Prod:** Meldungen ohne Bind-Werte und Text-Literale, wie das Log (`SqlRedaction`). Das ist die offene Frage aus dem Backlog. Vorschlag: dieselbe Regel wie im Log, angewendet beim Eintragen in die Liste.
- Offen: Fehler beim Verbinden, die der Verbindungsbaum heute schon zeigt, zusätzlich in die Liste aufnehmen? Vorschlag: ja, eine Zeile je Fehlschlag.

### WP-111 SQL formatieren
Branch `wp/111-sql-format`. Größe: klein bis mittel. Backlog „SQL-Editor, PL/SQL, Explain-Plan“ (Fortsetzung von WP-17/18: Formatieren, Einrücken, Großschreibung der Schlüsselwörter).

Vorschlag (nicht bestätigt):
- **Bedienung:** Shift+Alt+F (Monacos Standard „Dokument formatieren“) formatiert das ganze Fenster oder die Markierung. Das geht als ein Schritt auf den Undo-Stapel von Monaco.
- **Einstellungen:** Schreibweise der Schlüsselwörter (groß, klein, wie geschrieben) und Einrückung (2 oder 4 Leerzeichen).
- **Was bleiben muss:** String-Literale, Bezeichner in Anführungszeichen, Kommentare, die Kopfzeilen eines Skripts (`-- @param`, WP-77/89), Binds `:name`, Trennzeilen `/` und Leerzeilen zwischen Statements. Ein Test prüft je Beispiel, dass die Tokenfolge ohne Leerraum gleich bleibt.
- **Auch für angezeigtes SQL:** Langes einzeiliges SQL aus Serverlast (WP-76), Mitschnitt (WP-33) und Agenten-Protokoll bekommt einen Knopf „formatiert anzeigen“.
- **Offen: woher der Formatierer kommt.** Das entscheidet ein ADR.
  - (a) **[`sql-formatter`](https://github.com/sql-formatter-org/sql-formatter):** MIT, Dialekt `plsql`, Version 15.8.x, lokal als ES-Modul wie Monaco. Das ist Logik in JS, also eine Ausnahme von der Stack-Regel. Tests über `tests/js` (node:test). Größe und Umgang mit PL/SQL-Blöcken beim Start prüfen.
  - (b) **Eigener Formatierer in `Core/Query` auf `SqlTokenizer`:** in C# testbar und auch ohne WebView nutzbar (MCP, Log), aber deutlich mehr Arbeit, vor allem für PL/SQL.

  Vorschlag von Claude: (a) für den Editor. Braucht Core später einen Formatierer, kommt (b) als eigene Stufe dazu.

### WP-112 Zweites Fenster
Gebaut (Branch `wp/112-second-window`), Protokoll mit Vorschlägen und E2E: `docs/work-packages/wp-112-second-window.md`, ADR 0065. Für WP-115 wichtig: Ein eigenes `IWindowService` gibt es nicht – die Fenster führt der `ConnectionHub` (`ShellWindow`, `OpenWindow`, `FocusRequested`), der Host folgt ihm (`WindowHost`); ein Satellit-Fenster braucht dort eine zweite Art Fenster.

Branch `wp/112-second-window`. Größe: groß, mit ADR. Ziel: zwei Verbindungen gleichzeitig sehen, z. B. Prod auf dem zweiten Monitor neben Test.

**Entschieden (Nutzer, 2026-12-07):** ein zweites Fenster statt einer geteilten Ansicht im selben Fenster, auch wenn es mehr Arbeit ist.

**Ausgangslage im Code (2026-12-07):**
- `Shell.razor` legt seinen `ShellState` selbst an (`new()`). Eine zweite `Shell` in einem zweiten Fenster hätte also ihren eigenen.
- Gemeinsam bleiben die Singletons des Hosts: `ConnectionHub` (ein DI-Scope je offener Verbindung mit `ActiveConnection` und `WorkspaceManager`), `ConnectionManager`, die Stores, die Einstellungen und `ShortcutService`.
- `ShellState` hält aber auch, was für die ganze App gilt: die Tab-Modelle (`WorkspaceTabs`) aller Verbindungen, Meldungen und den Agenten-Eingang.
- Der Host kennt genau ein `MainWindow` (rund 17 Stellen: Besitzer der Dialoge, Theme, Beenden, Absturzschutz).

Bauplan (Vorschlag von Claude, vom Nutzer am 2026-12-10 als Ganzes bestätigt):
- **Eine Verbindung gehört genau einem Fenster** (entschieden, Nutzer 2026-12-07).
  - „In neuem Fenster öffnen“ gibt es im Verbindungsbaum und in der Befehlspalette. Die Verbindung zieht mit ihren Workspaces, Tabs und offenen Transaktionen um, nichts wird neu verbunden.
  - Die übrigen Fenster zeigen sie als „in Fenster ‹Titel›“ mit einem Sprung dorthin.
  - Damit gibt es nie zwei Tab-Modelle für denselben Workspace und keinen Abgleich zwischen Fenstern.
- **Zuschnitt des Zustands, als erste Stufe ohne sichtbare Änderung** (Refactoring, Tests grün, eigener Commit):
  - *für die ganze App:* offene Verbindungen, Workspaces und ihre Tabs, Meldungsverlauf (WP-110), Agenten-Eingang, `ExitGuard`;
  - *je Fenster:* Seite, aktuelle Verbindung, aktiver Workspace, Dock, Dialoge, Fokus.

  Das ist der Großteil der Arbeit. Danach erst das Fenster.
- **Host:**
  - Ein `IWindowService` liegt in UI, die Umsetzung in App. Jedes Fenster ist ein WPF-Fenster mit eigener BlazorWebView auf derselben WebView2-Umgebung: ein gemeinsamer Browserprozess, ein eigener Renderer je Fenster.
  - Dialoge, native Datei-Dialoge und Fehlerberichte gehören dem Fenster, aus dem sie kommen.
  - Dunkle Titelleiste (`WindowTheme`), Render- und Absturzschutz gibt es je Fenster.
  - Die Prüfliste des Forks (`app-host.md`) für zwei WebViews durchgehen.
- **Tastenkürzel** gelten im Fenster mit dem Fokus.
- **Kennzeichnung:** Der Fenstertitel nennt die Verbindungen, damit man die Fenster in der Taskleiste unterscheidet: `FerretSharp – Prod-ABC · Test-XYZ`, auch im Hauptfenster, bei vielen Verbindungen gekürzt; ohne Verbindung nur `FerretSharp`. Die Umgebung in Titelleiste und Taskleiste hat der Nutzer am 2026-11-19 abgelehnt, deshalb gibt es keine Farbe dort; die Kennzeichnung im Fenster selbst bleibt wie heute.
- **Schließen:**
  - Schließt man ein zweites Fenster, wandern seine Verbindungen ins Hauptfenster zurück. Keine Transaktion endet.
  - Beenden der App über das Hauptfenster fragt wie heute nach offenen Transaktionen, jetzt über alle Fenster.
- **Merken:** Position, Größe und Monitor jedes Fensters und welche Verbindungen es zeigte. Die App verbindet beim Start nichts von selbst, deshalb startet nur das Hauptfenster. Verbindet man eine Verbindung, die zuletzt in einem Nebenfenster war, öffnet dieses Fenster wieder an seinem Platz (kommt eine zweite Verbindung desselben Fensters dazu, geht sie in dasselbe Fenster). Leere Fenster nach dem Start gibt es nicht. Fehlt der Monitor, öffnet das Fenster auf dem Monitor des Hauptfensters.
- **Links und Agenten:** Links (ADR 0026) und `open_tab` (WP-99) öffnen in dem Fenster, das die Verbindung zeigt.
- **Entschieden (Nutzer, 2026-12-10), Verhalten der Fenster** (Vorschläge von Claude, alle übernommen):
  - **Hauptfenster:** bleibt besonders. Schließen beendet die App (Frage nach offenen Transaktionen über alle Fenster), die Nebenfenster schließen mit. Ein zweiter Start holt weiter das Hauptfenster nach vorn (`RunningInstance`); Updates und Absturzschutz hängen daran.
  - **Selbstständig:** Nebenfenster sind unabhängige Fenster ohne WPF-`Owner`, mit eigenem Taskleisten-Knopf, einzeln minimierbar und auch hinter dem Hauptfenster.
  - **Volle Oberfläche:** Jedes Fenster zeigt Explorer, Verbindungsbaum, Befehlspalette und Einstellungen. Der Verbindungsbaum zeigt alle Verbindungen; die eines anderen Fensters mit „in Fenster ‹Titel›“ und Sprung dorthin. Verbinden aus einem Fenster verbindet in diesem Fenster.
  - **Letzte Verbindung getrennt:** Das Nebenfenster bleibt offen und zeigt die Startseite; geschlossen wird es nur vom Nutzer.
  - **Kein Ziehen von Tabs** zwischen Fenstern, es wandert nur die ganze Verbindung.
  - **Einstellungen** gelten für die ganze App, eine Änderung wirkt sofort in allen Fenstern (z. B. Theme). Das **Dock** gilt je Fenster (eigenes offenes Panel); die Breite ist eine für alle, gespeichert wird die zuletzt gesetzte.
  - **Meldungen:** Ein Toast erscheint im Fenster seiner Verbindung, ohne Verbindung im Fenster mit dem Fokus. Meldungsverlauf und Agenten-Eingang gelten für die ganze App, ihre Zahl steht in jedem Fenster.
  - **Befehlspalette** je Fenster, dazu „Zu Fenster ‹Titel› wechseln“ und die beiden Befehle zum Verschieben.
  - **Tastenkürzel** für „In neuem Fenster öffnen“: standardmäßig keins, vergebbar unter Einstellungen › Tastenkürzel.
- **E2E:** zwei Fenster mit echter Windows-Eingabe prüfen (`docs/e2e-testing.md`), auch Ziehen zwischen Monitoren mit verschiedener DPI.
- **Entschieden (Nutzer, 2026-12-07), zu den offenen Fragen:**
  - **Anwendungsfall:** zwei unabhängige Arbeiten nebeneinander, kein Vergleich derselben Tabelle. Deshalb gibt es keinen „gleichen Filter im anderen Fenster“ und keine Kopplung zwischen den Fenstern. Einzige Ausnahme: ein Satellit-Fenster mit einem einzelnen Tab (WP-115, Nutzer 2026-12-09).
  - **Dieselbe Verbindung in zwei Fenstern:** nein. Eine Verbindung gehört genau einem Fenster (siehe oben).
  - **Geteilte Ansicht im selben Fenster:** eventuell später, als eigenes Paket nach WP-112, das auf denselben Zuschnitt des Zustands baut. Steht im Backlog.
- **Wie viele Fenster: beliebig viele** (entschieden, Nutzer 2026-12-07). Zur Frage des Nutzers, wie relevant das ist: Für den Aufwand kaum.
  - Ist der Zustand je Fenster getrennt, kostet ein N-tes Fenster im Code nicht mehr als das zweite. Eine Festlegung auf genau zwei spart nichts, schafft aber Sonderfälle („Fenster 2“).
  - Begrenzt ist die Zahl ohnehin durch die Verbindungen, weil jede genau einem Fenster gehört.
  - Spürbar ist nur der Speicher: ein Renderer-Prozess von WebView2 je Fenster.
  - Gebaut als Liste von Fenstern, ohne festes Limit. Menütexte (entschieden, Nutzer 2026-12-07): „In neuem Fenster öffnen“ und „In Fenster ‹Titel› verschieben“.
- **Satellit-Fenster für einen einzelnen Tab:** eigenes Paket WP-115 nach diesem. Die Regel „eine Verbindung gehört genau einem Fenster“ bleibt, der Satellit gehört zum Fenster seiner Verbindung (entschieden, Nutzer 2026-12-09).

## Folgen statt springen: verknüpfte Tabs (2026-12-09)
Feedback eines Kollegen bei der Vorstellung des Tools (2026-12-09): Beim FK-Sprung (z. B. AUTO → HERSTELLER) braucht man für jeden Datensatz der Haupttabelle einen neuen Tab, weil der Sprung feste Werte in den Filter schreibt. Gewünscht ist ein Tab, der die **Beziehung** hält und der Auswahl in der Haupttabelle folgt. Claude hat die Idee am 2026-12-09 gegen WP-112, das Dock und den FK-Sprung geprüft. Der Nutzer hat drei Stufen als Pakete eintragen lassen. Damit ist auch die Idee „Master-Detail im Tabellen-Tab“ aus der UX-Ideensammlung vom 2026-12-06 eingeplant.

Abhängigkeiten: WP-114 und WP-115 brauchen WP-113. WP-115 braucht zusätzlich WP-112. WP-114 überschneidet sich mit WP-93 („Referenziert von“ im Formular); abgeglichen beim Start von WP-114, Entscheidung unter WP-93.

### WP-113 Verknüpfter Tab: folgt der Haupttabelle
Gebaut (Branch `wp/113-linked-tab`), Entscheidungen und offene Vorschläge: `docs/work-packages/wp-113-linked-tab.md`. Für WP-114/WP-115 wichtig: Quelle und verknüpfter Tab sind heute nie zugleich zu sehen, deshalb liest ein verknüpfter Tab erst beim Anzeigen – ein Detailbereich oder Satellit braucht das Lesen bei sichtbarem Ziel (mit Verzögerung, wie geplant).

### WP-114 Detailbereich im Tabellen-Tab
Gebaut (Branch `wp/114-detail-pane`), Entscheidungen und offene Vorschläge: `docs/work-packages/wp-114-detail-pane.md`, ADR 0063. Für WP-115 wichtig: Der Detailbereich liest verzögert (`FollowDelay`, 300 ms nach dem letzten Fokuswechsel) und nur, solange er zu sehen ist – dasselbe passt für den Satelliten.

### WP-115 Satellit-Fenster für einen Tab
Gebaut (Branch `wp/115-satellite-window`), Protokoll mit Vorschlägen: `docs/work-packages/wp-115-satellite-window.md`, ADR 0066.

Branch `wp/115-satellite-window`. Größe: mittel (Schätzung von Claude). Braucht WP-112 (`IWindowService`, Zustand je Fenster) und WP-113.

**Entschieden (Nutzer, 2026-12-09):**
- Ein Tab lässt sich in ein eigenes Fenster abkoppeln, z. B. ein verknüpfter Tab auf den zweiten Monitor.
- Die Regel aus WP-112 bleibt: **Eine Verbindung gehört genau einem Fenster.** Der Satellit ist kein vollwertiges Fenster mit eigener Verbindung, sondern gehört zum Fenster seiner Verbindung.

**Entschieden (Nutzer, 2026-12-10):**
- **Bearbeitbar:** Der Satellit ist bearbeitbar wie der Tab selbst, nicht nur lesend wie der Detailbereich. Commit und Rollback liegen ohnehin im Fenster seiner Verbindung.
- **Getrennte Verbindung:** Der Satellit zeigt denselben Zustand wie der Tab im Fenster seiner Verbindung, mit Hinweis und Knopf zum Verbinden.

**Entschieden (Nutzer, 2026-12-10, Plan beim Start bestätigt):** die Vorschläge zu Inhalt, Einstieg, Zurück, Transaktion, Host und Merken, mit diesen Einzelheiten:
- **Inhalt:** genau ein Tab, ohne Explorer, ohne Tab-Leiste und ohne Dock (kein Formular, kein Inspektor; der Detailbereich geht). Kennzeichnung der Umgebung wie im Hauptfenster (Prod-Rahmen), Titel nennt Tab und Verbindung.
- **Einstieg:** Tab aus der Leiste aus dem Fenster ziehen, dazu „In eigenem Fenster öffnen“ im Tab-Menü. Ein Satellit je Tab, beliebig viele. Ein Vorschau-Tab wird beim Abkoppeln fest.
- **Zurück:** Schließt man den Satelliten, kehrt der Tab in die Tab-Leiste seines Fensters zurück (er wird nicht geschlossen). Schließt man den Tab, schließt der Satellit. Zieht die Verbindung in ein anderes Fenster (WP-112), gehört der Satellit danach zu diesem.
- **Transaktion:** Der Tab bleibt im Workspace seines Fensters, mit dessen Session und Transaktion. Commit, Rollback und Sperren laufen weiter über das Fenster der Verbindung. Der Satellit zeigt den Zustand (ausstehende Änderungen, gesperrt).
- **Dialoge:** Was über den `ShellState` angefordert wird, erscheint im Fenster der Verbindung, das nach vorn kommt; Menüs und Dialoge der Komponenten selbst bleiben im Satelliten.
- **Tastenkürzel:** im Satelliten nur die des Tabs (Filter anwenden, Neu laden, Zellbearbeitung, Schreiben mit Ctrl+S); „Tab schließen“ gibt den Tab zurück. Kein Commit, Rollback, keine Palette, kein Verbindungswechsel. (Beim Bau festgestellt: „Tab schließen“ hat keine Standardtaste, Ctrl+W wirkt nur, wenn der Nutzer sie so belegt hat.)
- **Host:** eine eigene BlazorWebView auf derselben WebView2-Umgebung wie die Fenster aus WP-112, auf demselben WPF-Dispatcher mit denselben Zustandsobjekten; die kaskadierten Werte in einer eigenen Wurzel. Prüfliste des Forks (`app-host.md`) wie in WP-112.
- **Merken:** Satelliten kommen nach einem Neustart nicht wieder. Gemerkt wird ein Platz für den nächsten Satelliten, nicht einer je Tab.

**Entschieden (Nutzer, 2026-12-10, Code-Review „Alle, wie vorgeschlagen“):**
- **Neue Tabs aus dem Satelliten** (FK-Sprung, „Als SQL öffnen“, „Verknüpft öffnen“, Tabelle aus dem Spaltenmenü) kommen in die Leiste des Fensters der Verbindung; das Fenster zeigt deren Workspace und kommt nach vorn.
- **Getrennt oder Verbindung verloren:** Der Satellit bleibt offen und zeigt den Zustand mit Hinweis und Knopf zum Verbinden; nach dem Verbinden steht der Tab wieder darin.
- **Zurückgeben, während eine Zelle bearbeitet wird,** wird abgelehnt (wie das Kürzel „Tab schließen“), mit Hinweis.

## Verbindungsvorlagen: Änderungen weitergeben (2026-12-10)
Wunsch des Nutzers nach WP-116 (2026-12-10): Ändert sich die Verbindung einer Vorlage, muss heute jede daraus angelegte Verbindung einzeln nachgezogen werden. Nach einem Umzug der Adresse ist es noch schlechter: „Mit Vorlage verbinden“ nimmt eine Verbindung nur bei gleicher Adresse wieder (Review WP-116) und legt eine neue an. Passwort, Workspaces und Verlauf bleiben dann an der alten Verbindung.

### WP-117 Änderungen einer Vorlage an ihre Verbindungen geben
Branch `wp/117-template-propagation`. Größe: klein bis mittel (Schätzung von Claude). Braucht WP-116 (released, 3.77.0). Baut auf ADR 0064 auf, Nachtrag dort.

**Entschieden (Nutzer, 2026-12-10):**
- **Nachfragen beim Speichern statt dauernd vererben:** Hat sich mit dem Speichern einer Vorlage etwas geändert, das ihre Verbindungen beim Anlegen übernommen haben, fragt FerretSharp, ob die Änderung auch an die Verbindungen geht („Übernehmen“ / „Nur Vorlage“), mit der Liste der Änderungen („Adresse: db01:1521/ORCL → db02:1521/ORCL“). Abgeleitet heißt weiter kopiert (ADR 0064).
- **Nur was sich mit diesem Speichern geändert hat** (vorher → nachher), und nur bei Verbindungen, die in dem Feld noch den **alten Wert der Vorlage** haben. Ein eigener Wert einer Verbindung bleibt; die Abfrage nennt, welche Verbindungen ein Feld behalten („2 Verbindungen haben einen eigenen Skriptordner und behalten ihn“).
- **Gelockerter Schutz geht mit:** Wird die Vorlage von Produktion auf eine andere Umgebung gestellt oder der Schreibschutz abgeschaltet, gilt das nach „Übernehmen“ auch für die Verbindungen – die Bestätigung ist ausdrücklich. Die Zeile in der Abfrage ist hervorgehoben („lockert den Schutz“). „Gelockert wird nie“ aus WP-116 bleibt für das Weitergeben ohne Nachfrage.
- **Alle oder keine:** keine Auswahl einzelner Verbindungen (Häkchen je Verbindung im Backlog).

Vorschlag (nicht bestätigt):
- **Felder:** die, die `ConnectionTemplates.Derive` kopiert – Adresse, Umgebung, Schreibschutz, Gruppe, C#-Projekt bzw. Modelldatei und Solution, Skriptordner, Audit-Vorlage. User, Passwort, Standardschema, Tastenkürzel, App-Umgebung und Agenten-Freigabe gehen nie mit; die Id bleibt, also auch Workspaces, Verlauf, Favoriten und Passwort im Credential Manager.
- **Name:** Trägt eine Verbindung noch ihren automatischen Namen („Lager · APP_B“), wird sie beim Umbenennen der Vorlage mit umbenannt.
- **Ein Schreibvorgang** in `ConnectionManager.SaveTemplateAsync` (Vorlage und Verbindungen zusammen); die Abfrage im `ConnectionDialog` vor dem Speichern, die Rechnung im Core neben `ConnectionTemplates.Protected`.
- **Offene Verbindungen** bekommen wie nach WP-116 das Angebot, neu zu verbinden (`ConnectionTemplates.ToReconnect`).
- **„Nur Vorlage“** verhält sich wie heute: strengerer Schutz geht trotzdem weiter (Entscheidung aus WP-116).
- Offen:
  - Verbindungen, die nach einem früheren Umzug an der alten Adresse stehen geblieben sind, und neuere an der neuen Adresse für denselben User: Nach „Übernehmen“ stünden zwei an derselben Adresse. Vorschlag: die alte bleibt unverändert, die Abfrage nennt sie.
  - Keine Verbindung hat das Feld noch auf dem alten Wert: keine Abfrage, oder eine mit dem Hinweis, dass alle ihren eigenen Wert behalten? Vorschlag: keine Abfrage.

## Designer-Änderung schon vor dem Lauf ausrollen (2026-12-14)
Frage des Nutzers nach WP-105 (2026-12-14): Heute bietet die Spaltenansicht den Rollout erst an, nachdem der Designer die Änderung auf der Quelle ausgeführt hat (Leiste „Weitere Verbindungen …“). Gewünscht ist, die Ziele schon vor dem ersten Lauf zu wählen und alles zusammen auszuführen. Technisch liegt das nahe: `TableChange` (Tabelle vorher, Constraints, Entwurf) hat der Designer schon vor dem Lauf, `TableRollout.Onto` und `TableDesign.Plan` planen ohnehin je Ziel neu. „Zusammen“ heißt nicht atomar: DDL committet in Oracle implizit, eine verteilte Transaktion für DDL gibt es nicht.

### WP-118 Designer: vor dem ersten Lauf auf weitere Verbindungen
Branch `wp/118-designer-rollout-upfront`. Größe: mittel (Schätzung von Claude). Baut auf WP-105 auf (released, 3.75.0), Nachtrag zu ADR 0061.

**Entschieden (Nutzer, 2026-12-14):**
- **Eigenes Paket**, kein kleines Thema.
- **Einstieg im Designer:** „Ausführen auf …“ neben „Ausführen“ öffnet den bestehenden `RolloutDialog` vor dem ersten Lauf. Die Quelle steht als erste Zeile darin, fest angehakt und nicht abwählbar; Prüfen, Verbinden, Freischalten, Bestätigen und Lauf wie in WP-105. Der heutige Weg über die Leiste in der Spaltenansicht bleibt für den Fall, dass man erst hinterher merkt, dass die Änderung woanders auch hin soll.
- **Vorauswahl wie heute:** erweiternd die gemerkte Auswahl der Gruppe der Quelle, ohne gemerkte Auswahl alle Verbindungen dieser Gruppe; ändernd nur die Quelle, die übrigen Zeilen gelb – der Knopf bleibt trotzdem da (bewusst TEST mitnehmen). Gemerkt wird wie heute erst nach dem Lauf und nur bei einer erweiternden Änderung.
- **Reihenfolge und Fehler:** Die Quelle läuft zuerst. Scheitert sie oder wird während ihres Laufs abgebrochen, startet kein Ziel (die Quelle ist die Referenz). Scheitert danach ein Ziel, stoppt nur dieses, wie heute. Ein Konflikt auf einem Ziel blockiert die Quelle nicht: Das Ziel ist nicht lauffähig und steht nicht in der Bestätigung (die Bestätigung hält Ziele und Plan fest, die Quelle eingeschlossen).
- **Nach dem Lauf:** zurück zum Tab der Quelle (dort Ergebnis und „Ins Projekt schreiben“, WP-41). Was der Rollout freigeschaltet hat, wird danach wieder gesperrt (`WorkspaceSessions.LockAsync`); eine Verbindung, die schon vorher freigeschaltet war, bleibt es. Das Wiedersperren gilt auch für den Weg über die Leiste und beantwortet die offene Frage aus WP-105 (`wp-105-designer-rollout.md`, „Entsperren …“).
- **Der Designer schließt erst, wenn die Quelle durchgelaufen ist.** Scheitert sie, bleibt er mit dem Rest-Entwurf offen, wie bei einem normalen Lauf.

Vorschlag (nicht bestätigt):
- **Technik:** Der Designer übergibt seinen `TableChange` vor dem Lauf an `RolloutService`; die Sitzung kennt die Quelle als festes erstes Ziel und führt sie wie die übrigen über `StatementRunner.RunDdlAsync` im aktiven Workspace aus (Schemaweg, ADR 0019). Gemerkt wird, welche Workspaces der Rollout selbst freigeschaltet hat.
- **Mitnehmen beim Start entscheiden:** den Backlog-Punkt „Designer-Änderung nach einem gescheiterten Lauf auf weitere Verbindungen“ – der Tab behält dafür ohnehin den Stand vor dem ersten Lauf.
- **Prüfen:** Tests für Reihenfolge, Stopp nach Fehler auf der Quelle, Wiedersperren nur des selbst Freigeschalteten; E2E mit echten Klicks: Prod mitten im Ablauf freischalten, Rückkehr zum Quell-Tab, Prod danach gesperrt, Fehler auf der Quelle.

## Offene UX-Fragen
(keine)
