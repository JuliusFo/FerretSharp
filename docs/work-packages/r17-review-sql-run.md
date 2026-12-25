# R17 Fehler, Struktur, Tests und Doku nach dem Tiefen-Review von SQL-Editor und LINQ-Konsole → Release 3.84.0
Teil A bis D des Tiefen-Reviews (`docs/reviews/review-3.83.0-sql-run.md`) in **einem** Paket (Entscheidung 1 des Nutzers, 2026-12-23: „Vorschläge übernehmen und als R17 umsetzen“). Branch `wp/r17-review-sql-run` mit dem Review vorne, 2026-12-23. Gebaut in einer Session ohne weitere Agenten. Begründung zum Lauf am Tab: ADR 0075.

## Teil A – Fehler
Nachgestellt heißt: Der Test war vor dem Fix rot.

**Was läuft (A2–A7, A10, A30, A32–A35; B1)**
- **A2:** Das Variablenfeld meldet jede Eingabe, gebunden (`@bind:event="oninput"`). **Im E2E gefunden:** Mein erster Fix (`value` mit `@oninput`, Zuordnung über die Instanz der Variable) verlor schnell getippte Zeichen – aus „abc“ wurde „a“. bUnit merkt das nicht, dort rendert jede Eingabe sofort.
- **A3, B1:** `SqlStart` hält Text, Auswahl und Variablen des Starts; `SqlRun.Variables` entsteht beim Planen, nicht beim Ausführen.
- **A4, A5, A30:** `SqlAnalysis` überspringt `NOT`, ordnet Binds eines INSERT nach der Position zu (auch `INSERT ALL`, `MERGE`, in Blöcken) und merkt sich, in welcher Abfrage ein Bind steht (`SqlScopes`; Klammern wie `IN (:p)` zählen nicht, in einem Block jede Anweisung für sich); `SqlBinds` nimmt die nächstgelegene Tabelle, und eine nationale Verwendung genügt. **Unterwegs gefunden:** `UPDATE t` in einem PL/SQL-Block nannte seine Tabelle nicht, Text-Binds darin blieben nie national; behoben. Ohne Spaltenliste (`INSERT INTO t VALUES (…)`) bleibt es wie bisher (Backlog).
- **A6:** Ein Kommentar auf der Zeile des `;` gehört zu keinem Statement.
- **A7:** `CREATE` hinter `GRANT`, `REVOKE`, `AUDIT`, `NOAUDIT`, `PRIVILEGES`, `ACTIONS` oder einem Komma darin beginnt nichts Neues. Ein vergessenes `;` vor `CREATE TRIGGER` trennt weiter.
- **A10:** `SqlStart.WithValues`.
- **A32:** Ein Label vor `BEGIN`/`DECLARE` macht den Block zu PL/SQL (Nachtrag in ADR 0053, gegen Oracle geprüft). `WITH FUNCTION` bleibt ganz und wird mit eigenem Grund abgelehnt.
- **A33:** `DELETE t` nennt seine Tabelle. **A34:** `'id':name` ist kein Bind, mit und ohne Leerzeichen. **Von den Integrationstests gefunden:** Steht daneben ein echter Bind, sucht ODP.NET selbst nach Platzhaltern und scheitert mit ORA-50028, in jeder Schreibweise mit Doppelpunkt. Der Editor lehnt das deshalb vorher ab und nennt `KEY 'id' VALUE name`; Ablehnung und Treiber gehen im Test gleich.
- **A35:** Eine Zahl-Variable bindet wie der Filter jede Stelle einer NUMBER. **Abweichung:** Vorher lehnte sie über 28 Stellen ab; ohne das hülfe der richtige Typ nichts.

**Ergebnis (A1, A8, A9, A24, A25, A31; B3)**
- **A1, A8, A24, B3:** `ResultRows`. „Alle Zeilen laden“ liest von vorn, wenn in der gezeigten Sortierung nichts geladen ist. „Behalten“ nimmt dann weiter die erste Seite in der Reihenfolge der Abfrage (WP-81).
- **A9:** Objekttypen und Collections werden Marker, `VECTOR` wird Text. **A31:** Der Treiber nennt ROWID `VARCHAR2`; das Schema des Readers weiß es besser (`IsRowID`).
- **A25:** Schließen bricht das Laden ab, zeigt der Tab ein anderes Ergebnis, steht es mit „Abbrechen“ darüber, auch über einem UPDATE oder einem Fehler.

**Lauf und Meldungen (A11–A15, A18, A20, A22, A26–A29; B2, B4)**
- **A11, A13, A15, B2:** `RunSlot`/`TabRun`. **A15:** auch das Anmelden des Laufs (`AppWork.BeginRun`) endet mit dem letzten Statement.
- **A12:** Der Satz über Geschriebenes entsteht beim Rendern aus `FateOf`; ist die Transaktion beendet, sagt er das neutral, weil der Grund (Commit, Rollback, Sessionverlust) nicht bekannt ist.
- **A14:** `LinqTab.Written` je Kommando, bis ein neuer Lauf da ist.
- **A18, B4:** `LinqStatements.KindOf` fragt `Rejection`; der Test prüft jedes angenommene Kommando gegen die Sperre der Session.
- **A20:** Die Frage hält das Kommando und zeigt es, mit dem Satz zu „alle Zeilen“ (auch ohne Prod über dem Knopf).
- **A26:** Erst in die Liste, dann markieren; ein Statement, das eine unerwartete Ausnahme unterbrach, steht als „Wirkung nicht bekannt“ da.
- **A27:** `TriggerNotCheckedException`. **A22, A28, A29** wie vorgeschlagen.

**Sperre, Maskierung, Laufzeit (A16, A17, A19, A21, A23)**
- **A17:** Das Literal mit `IDENTIFIED BY` bleibt bis dorthin lesbar, alle anderen des Blocks verschwinden.
- **A19, A23:** ein Durchgang statt quadratisch. SQL, das ein Agent in den Editor legt: höchstens 1.048.576 Zeichen, wie die Grenze einer Skriptdatei (Vorschlag, nicht bestätigt). Freie Abfragen und Ausführungspläne von Agenten haben keine Grenze. **Nachtrag (R23, OA11):** Das stimmte nicht. `ToolArgs.MaxSql` begrenzt sie auf 20.000 Zeichen, und bis R23 galt das auch für SQL im Editor.
- **A21** wie entschieden; Nachtrag in ADR 0019.

## Teil C – Tests
- Neu: `SqlViewRunTests` und `LinqViewTests` (ein Lauf vom Klick bis zum Ende), `RunSlotTests`, `ResultRowsTests`, `OutcomeTextTests`; Fälle in den vorhandenen Klassen, auch in Integration.Tests (Objekttypen, VECTOR, JSON-Schlüssel, ROWID, lange Zahlen, Block mit Label, `ExecuteNonQuery` in der LINQ-Konsole).
- **C16:** Die Attrappen verhalten sich wie Oracle: `ReadSqlPage` mit Offset und Anzahl, `FakeDataEditor` beachtet das Token und öffnet die Transaktion vor dem Statement.
- **C18** gestrichen.

### Gegenproben
47 Brüche in den Ansichten und im State, die meisten aus der Liste des Reviews, die dort niemand bemerkte, dazu neue an den neuen Stellen. UI.Tests fangen **44**, zwei davon, indem der Test hängt („Abbrechen“ ohne Wirkung; spätere Seiten unsortiert). Einen weiteren (Zahl der Statements in der Prod-Frage) fängt der Test seit dem Lauf mit einem Statement mehr. Die übrigen zwei ändern nichts Sichtbares:

| Bruch | Warum kein Test ihn fängt |
|---|---|
| Prüfung auf Abbruch nach dem Rollback entfällt | Das DDL danach bekommt dasselbe abgebrochene Token und läuft ohnehin nicht |
| Ein überholter Block wird nicht verworfen | Sein Token ist abgebrochen, er liefert keine Zeilen; `Loads.End` fängt nur den Fall, dass beides im selben Moment endet (wie FG1 in R16) |

## Teil D
D1–D6 umgesetzt. Offen gebliebenes steht in `docs/backlog/bugs.md` (INSERT ohne Spaltenliste, Eingabefelder mit `value` und `@oninput`).

## Prüfung
- `dotnet build -warnaserror` ohne Warnung; Core.Tests 4794, UI.Tests 2084, Integration.Tests 496, alle grün (Core: 4 übersprungen, ohne Recht auf symbolische Links).
- **E2E** (eigene Testinstanz, eigener Container, beide wieder entfernt; im Log nur die erwartete ORA-01031; Eingaben per CDP, nicht mit echter Tastatur):
  - Variable tippen, Ctrl+Enter ohne Verlassen des Felds: läuft mit dem Getippten, auch bei 23 Zeichen ohne Pause.
  - Cursor hinter `-- note` auf der Zeile des `;`: das Statement davor läuft.
  - 1.200 Zeilen, absteigend sortiert, „Alle Zeilen laden“: 1.200 bis 1, keine doppelt.
  - Collection, `VECTOR`, `JSON_OBJECT('id':dummy)`, ROWID in einem Ergebnis; `GRANT CREATE PROCEDURE` kommt ganz bei Oracle an; `NO FLASHBACK ARCHIVE` wird abgelehnt.
  - LINQ-Konsole auf Prod: `ExecuteUpdate` ohne `Where` fragt mit dem Statement und dem Satz zu allen Zeilen; `FromSqlRaw("…;")` mit `Where` nennt den Grund, danach läuft der Tab weiter.
  - Nicht im E2E, nur in Tests: Schließen während des Rollbacks (A13), Tab frei während des Schema-Ladens (A15), Start aus einer Zelle bei belegtem Tab (A11).

## Nachtrag: Code-Review (2026-12-23)
Unabhängiger Reviewer auf `57295537`: zwei M, sechs K. Entscheidung des Nutzers: „Alle beheben“. Jeder Fix im Code mit Test.

1. **M, neu durch A30:** Die „nächste Tabelle“ zählte Klammern statt Abfragen; hinter `IN (:p)` oder `UPPER(:p)` gewann die Tabelle einer fremden Unterabfrage. → `SqlScopes`. Tabellen anderer Anweisungen eines Blocks zählen nicht mehr.
2. **M, neu durch A6:** „In den Editor übernehmen“ zerschnitt einen Kommentar hinter `;`. → dahinter einfügen.
3. **K, neu durch A16:** Das alte Passwort blieb bei `"neu"REPLACE "alt"` lesbar. → behoben.
4. **K, durch A7:** Eine Tabelle namens `ACTIONS` oder `PRIVILEGES` vor einem `CREATE TRIGGER` ohne `;`. → Das Statement muss selbst ein `GRANT`, `REVOKE`, `AUDIT` … sein.
5. **K:** „Session trennen“ während der Trigger-Prüfung meldete „Abgebrochen“. → „angelegt, aber nicht geprüft“.
6. **K:** „Alle Zeilen laden“ war über einem UPDATE, DDL oder Block nicht zu sehen. → Anzeige über dem Ergebnis statt in dessen Fußzeile.
7. **K:** Protokoll berichtigt.
8. **K:** Der Rat „ohne `;`“ kommt nur noch, wenn das Kommando sonst liefe.

**Zweiter Durchgang** auf `8cf0890f`: alle acht bestätigt, vier Ränder (K), gleich mit behoben: Laufzeit bei Blöcken mit Tausenden Anweisungen (Tabellen einmal je Abfrage gruppiert, 10.000 Anweisungen vorher 4 s), `neu/**/REPLACE alt`, die Ladeanzeige bei einem abgelehnten Start, die Zahlen hier. Diese vier hat niemand mehr unabhängig geprüft.

Vorher schon da und offen: `UNION` und `INSERT … SELECT` als eine Abfrage, Zugangsdaten in einem `CREATE TRIGGER` und `UPDATE` hinter `FORALL` (`docs/backlog/bugs.md`).
