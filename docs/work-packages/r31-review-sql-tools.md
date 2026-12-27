# R31 Fehler, Tests und Doku nach dem Tiefen-Review der SQL-Werkzeuge → Release 3.85.0
Die Befunde des Tiefen-Reviews (`docs/reviews/review-3.84.0-sql-tools.md`) in **einem** Paket, 2026-12-27. Branch `wp/r31-review-sql-tools`. Alle Befunde sind behoben.

## Was gebaut wurde
- **Skriptdateien (A1, A2, A5–A11):** `MonacoEditor.SetTextAsync` merkt sich einen Text bis zum Anlegen des Editors. `CheckScriptFileAsync` fragt die Datei selbst; „fehlt“ legt neu an (`ScriptWriteMode.New`) und fragt, wenn sie doch da ist. `ScriptFiles` lehnt ab, was es nicht wieder lesen könnte, vergleicht direkt vor dem Ersetzen noch einmal und hält nur CR und LF für Zeilenumbrüche (`LineFeeds`).
- **Zellstart (A4, A12):** Zeilen ohne Schlüssel unterscheidet nur die Instanz; der Wert einer CHAR-Spalte wird beim Lauf als `Char` gebunden (`SqlBinds.FollowColumnsAsync`), die Variable behält den Typ aus dem Skript.
- **Formatieren (A13):** `SqlFormat.CaseCounts` nennt die Wörter, deren Schreibweise zählt; `AsWritten` setzt sie nach dem Formatieren zurück.
- **Vervollständigung (A15, A16, A23):** `SqlCompletion.TypedAt` sagt, welcher Text ersetzt wird, auch im Feld der SQL-Bedingung. Die Tabelle kommt aus der Abfrage am Cursor (`SqlNames.UsesFrom`), gelesen wird über `SqlDetailReads` mit gemeinsamer Zeitgrenze.
- **Pläne (A14, A17, A20, A24):** `ExecutionPlan.NotRun` an einer Stelle für Tabelle und Text; `Plans.Shown` wertet die `display_map` aus `OTHER_XML` aus.

## Messungen (Oracle 23, eigener Container)
- **JSON:** `JSON_OBJECT(name)` schreibt den Schlüssel `name`, `JSON_OBJECT(NAME)` schreibt `NAME`; `JSON_TABLE('{"name":"x"}', '$' COLUMNS (NAME))` liefert NULL.
- **CHAR:** `CHAR(3)` mit `'DE'` gegen einen VARCHAR2-Bind `'DE'`: 0 Zeilen.
- **Adaptiver Plan:** `PLAN_TABLE` hält neun Schritte, `DBMS_XPLAN` zeigt vier; die `display_map` sagt für jeden Schritt, ob, als welche Id und in welcher Tiefe er erscheint.
- **Herkunft (A21):** Für `SELECT … FROM (SELECT … FROM KUNDEN)` ohne Alias nennt ODP.NET keine Tabelle.
- **Parallel (A20):** nicht messbar, Oracle Free führt nichts parallel aus.

## Bekannte Grenzen
- **A8:** Zwischen dem letzten Vergleich und dem Ersetzen bleibt ein kurzer Moment.
- **A13:** Innerhalb der Klammern einer JSON-Funktion bleiben auch Schlüsselwörter, wie sie getippt sind.
- **A20:** Bei parallelen Plänen fehlen die Zahlen der PX-Server weiter.

## Nachtrag: Code-Review
Ein eigener Reviewer, Durchgang 1 am Stand `fef57e6f`: 0 S, 5 M, 7 K. Alles behoben.
- **M: Hinter einem Bind (`:von|`) oder einer Zahl ging die ganze Vorschlagsliste auf,** Enter machte daraus `:vonKUNDE_ID`. Dort wird nichts mehr angeboten.
- **M: Nach dem Start aus einer CHAR-Zelle galt das Skript als geändert,** und Speichern schrieb `char` in die gemeinsame Datei. Der Typ entsteht jetzt erst beim Binden.
- **M: A9 wirkte beim Speichern aus dem Tab nicht** – der Rumpf wurde aus den Zeilen neu zusammengesetzt. Jetzt wird er aus dem Text geschnitten.
- **M: Eine Datei, die gerade geschrieben wird, wurde halb gelesen.** Sie gilt wieder als „in Benutzung“ und wird erneut gefragt.
- **M: `NESTED … COLUMNS (name)`** behält die Schreibweise ebenso wie `JSON_TABLE` (gemessen).
- **K:** „Überschreiben“ und Strg+S nacheinander; Wiederholung auch, wenn erst das Nachladen scheitert; ein fehlender persönlicher Ordner wird beim Speichern wieder angelegt; der erste Zweig eines UNION und der gerade getippte Name zählen nicht als Tabellen der Abfrage; `USING` in den Argumenten einer Funktion ist keine Tabelle.

**Durchgang 2** am Stand `596bd637`: 0 S, 1 M, 3 K, alles behoben.
- **M: In `EXISTS (… UNION ALL … WHERE r.x = k.|)`** fehlten die Spalten der äußeren Abfrage, eine Folge der Korrektur aus Durchgang 1. Neben den anderen Zweigen steht nur ein Zweig auf der obersten Ebene.
- **K:** `TRANSLATE((…) USING NCHAR_CS)` ohne falsche Markierung; Tests für „Überschreiben“ mit Strg+S, die Datei in Benutzung beim Nachladen und den fehlenden persönlichen Ordner.

## E2E (eigene Testinstanz und Beispiel-DB, Eingabe per CDP)
Geprüft an einem gemeinsamen Stand von R29, R30 und R31, nicht mit echter Maus.
- **Vervollständigung:** Hinter `:von` und `12` öffnet nichts, Enter bleibt ein Zeilenumbruch. `"Mix` wird zu `"MixedCase"`, `e2e_nr#` und `n.wert$t` werden ganz ersetzt. Im zweiten Zweig eines UNION und in `EXISTS (… UNION ALL …)` kommen die Spalten der richtigen Tabelle.
- **Formatieren:** `JSON_TABLE (… COLUMNS (name …, type …))` behält die Schreibweise.
- **Skriptdatei:** Eine Änderung auf der Platte kommt im offenen Tab an, auch wenn FerretSharp dabei geschlossen war; mit eigenem Text fragt die Leiste, „Neu laden“ übernimmt.
- **Plan:** geschätzt und tatsächlich, mit Zeilen und Buffers.
- **Nicht geprüft:** Vervollständigung im Feld der SQL-Bedingung (nur Tests); adaptive und parallele Pläne im Dialog.

## Entscheidungen des Nutzers (2026-12-27)
Zuerst ohne ihn als Vorschlag gebaut, danach vorgelegt: Es bleibt bei allem, wie es gebaut ist; die Alternativen sind verworfen.

- **A7:** Eine Datei in Benutzung wird fünfmal im Abstand von 2 s erneut gefragt. Alternative: öfter oder bis sie frei ist.
- **A9:** Eine Datei mit ungültigen Bytes lässt sich nicht speichern, nur unter anderem Namen. Alternative: nachfragen und ersetzen.
- **A11:** 2 s Wartezeit auf Spaltentypen beim Speichern. Alternative: gar nicht warten; dann steht ein neuer Parameter evtl. als Text in der Datei.
- **A22:** Bei Unterabfragen, CTEs und Links gibt es ohne Alias keinen Enum-Hinweis und keinen Hover mehr. Alternative: die Spalten der Unterabfrage auswerten.
- **A23:** 3 s für alle Tabellen einer Vervollständigung (wie Hover). Alternative: andere Grenze.
