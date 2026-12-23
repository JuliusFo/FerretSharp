# R17 Fehler, Struktur, Tests und Doku nach dem Tiefen-Review von SQL-Editor und LINQ-Konsole
Teil A bis D des Tiefen-Reviews (`docs/reviews/review-3.83.0-sql-run.md`) in **einem** Paket (Entscheidung 1 des Nutzers, 2026-12-23: „Vorschläge übernehmen und als R17 umsetzen“). Branch `wp/r17-review-sql-run` mit dem Review vorne, 2026-12-23. Gebaut in einer Session ohne weitere Agenten. Begründung zum Lauf am Tab: ADR 0075.

## Teil A – Fehler
Nachgestellt heißt: Der Test war vor dem Fix rot.

**Was läuft (A2–A7, A10, A30, A32–A35; B1)**
- **A2:** Das Variablenfeld meldet jede Eingabe (`oninput`).
- **A3, B1:** `SqlStart` hält Text, Auswahl und Variablen des Starts; `SqlRun.Variables` entsteht beim Planen, nicht beim Ausführen.
- **A4, A5, A30:** `SqlAnalysis` überspringt `NOT`, ordnet Binds eines INSERT nach der Position zu (auch `INSERT ALL`, `MERGE`, in Blöcken) und merkt sich die Klammertiefe; `SqlBinds` nimmt die nächstgelegene Tabelle, und eine nationale Verwendung genügt. **Unterwegs gefunden:** `UPDATE t` in einem PL/SQL-Block nannte seine Tabelle nicht, Text-Binds darin blieben nie national; behoben. Ohne Spaltenliste (`INSERT INTO t VALUES (…)`) bleibt es wie bisher (Backlog).
- **A6:** Ein Kommentar auf der Zeile des `;` gehört zu keinem Statement.
- **A7:** `CREATE` hinter `GRANT`, `REVOKE`, `AUDIT`, `NOAUDIT`, `PRIVILEGES`, `ACTIONS` oder einem Komma darin beginnt nichts Neues. Ein vergessenes `;` vor `CREATE TRIGGER` trennt weiter.
- **A10:** `SqlStart.WithValues`.
- **A32:** Ein Label vor `BEGIN`/`DECLARE` macht den Block zu PL/SQL (Nachtrag in ADR 0053, gegen Oracle geprüft). `WITH FUNCTION` bleibt ganz und wird mit eigenem Grund abgelehnt.
- **A33:** `DELETE t` nennt seine Tabelle. **A34:** `'id':name` ist kein Bind, mit und ohne Leerzeichen (gegen Oracle geprüft).
- **A35:** Eine Zahl-Variable bindet wie der Filter jede Stelle einer NUMBER. **Abweichung:** Vorher lehnte sie über 28 Stellen ab; ohne das hülfe der richtige Typ nichts.

**Ergebnis (A1, A8, A9, A24, A25, A31; B3)**
- **A1, A8, A24, B3:** `ResultRows`. „Alle Zeilen laden“ liest von vorn, wenn in der gezeigten Sortierung nichts geladen ist. „Behalten“ nimmt dann weiter die erste Seite in der Reihenfolge der Abfrage (WP-81).
- **A9:** Objekttypen und Collections werden Marker, `VECTOR` wird Text. **A31:** Der Treiber nennt ROWID `VARCHAR2`; das Schema des Readers weiß es besser (`IsRowID`).
- **A25:** Schließen bricht das Laden ab, bei anderen Ergebnissen steht es mit „Abbrechen“ in der Fußzeile.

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
- **A19, A23:** ein Durchgang statt quadratisch. SQL von Agenten: höchstens 1.048.576 Zeichen, wie die Grenze einer Skriptdatei (Vorschlag, nicht bestätigt).
- **A21** wie entschieden; Nachtrag in ADR 0019.

@@C@@

## Teil D
D1–D6 umgesetzt.

@@P@@
