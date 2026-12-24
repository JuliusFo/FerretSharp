# Tiefen-Review SQL-Editor und LINQ-Konsole 3.83.0 (2026-12-23)

Auftrag des Nutzers (2026-12-23): `/deep-review sql-run ("SQL-Editor und LINQ-Konsole: vom Start bis zum Ergebnis")` und zu Grenzen, Invarianten und Blickwinkeln „Passt so, starten“. Der Ablauf wurde noch nie vollständig gelesen; das Leseweg-Review vom selben Tag hatte ihn ausdrücklich ausgelassen. Er reicht vom Start eines Statements oder Skripts über Zerlegen, Variablen, Prüfung und Bestätigung bis zu Ergebnis, Meldungen, Verlauf und Neuladen, für LINQ vom Code bis zum SQL aus dem Hilfsprozess. Dazu gehört der DDL-Weg des Editors, den das Schreibweg-Review ausgelassen hatte. Mitgeprüft: ob sich A22 aus dem Struktur-Review 3.76.0 lohnt (B2).

Zuerst entstand eine **Landkarte** (Anhang): 27 Eintrittspunkte, rund 8.750 Zeilen vollständig, dazu etwa 2.300 aus geteilten Dateien. Dann lasen vier parallele Agenten nach Blickwinkel, nur lesend, auf `9f55d296` (3.83.0 plus Unreleased mit R13 bis R16):
- **QD** – Daten
- **QS** – Zustand und Wettläufe
- **QG** – Sperren, Prod, Sicherheit
- **QT** – Tests, mit einer Mutations-Stichprobe in vier eigenen Kopien

Doppelte Befunde sind zusammengeführt (alle IDs genannt). **Nachgestellt** = ein Test, der nur für das Review existiert, zeigt das falsche Verhalten (rot auf dem heutigen Code; liegt für R17 im Scratchpad). **Gemessen** = gegen Oracle 23.26 in einem eigenen Container. **Nachgeprüft** = von Hand im Code bestätigt. Sonst gilt die Einschätzung des Agenten. In der laufenden App wurde nichts geprüft.

**Stand:** Entscheidungen des Nutzers am Ende; umgesetzt als R17 (Branch `wp/r17-review-sql-run`, Protokoll `docs/work-packages/r17-review-sql-run.md`, Release 3.84.0).

Schwere: **S** falsche Daten, Datenverlust, Sicherheitslücke, Hänger · **M** falsches Verhalten in realistischen Fällen oder klare Wartungslast · **K** Kleinkram.

## Invarianten

| # | Invariante (bestätigt am 2026-12-23) | Ergebnis |
|---|---|---|
| 1 | Es läuft genau das Gestartete: jedes Statement ganz, einmal, in Reihenfolge, mit den gezeigten Werten und Typen | hält nicht: **A2**, A3, A4, A5, A6, A7, A11; Rand A32–A35. Reihenfolge und Einmaligkeit halten, ein Doppelstart ist nicht möglich |
| 2 | Jedes Statement nimmt den Weg seiner Art mit dessen Sperre; bestätigt wird genau das Gezeigte | Die Sperren halten auf allen Wegen, Lücke in der Liste: A21. Bestätigung: im SQL-Editor hält sie, in der LINQ-Konsole nicht (A20); Rand A22 |
| 3 | Ein Lauf je Tab, immer abbrechbar; danach sagt der Tab, was lief und was wo steht | Ein Lauf je Tab: hält. Nicht: A12, A13, A14, A15, A18; Rand A25–A29 |
| 4 | Ein Ergebnis zeigt die Zeilen seines eigenen Laufs, alles passt zusammen | hält nicht: **A1**, A3, A8, A9; Rand A24, A31. Grenzen der Seiten, eigene Sortierung und Kürzungen halten |
| 5 | Keine Passwörter in Log, Verlauf, Meldungen; auf Prod keine Bind-Werte und keine Literale im Log | Bind-Werte und Literale: hält. Passwörter nicht: A16, A17 |

Zwei Ursachen tragen mehrere Befunde: Was ein Lauf braucht (Variablen), wird unterwegs neu aus dem Tab gelesen (A3, B1), und den Lauf kennt nur die Ansicht, nicht der Tab (A11, A13, A15, A20, B2).

## Ohne Befund geprüft (Auszug)

- **Sperren:** Kein Text gefunden, den die Analyse des Editors durchlässt und `StatementGuard` ablehnt, und keiner, der auf einem Weg mehr tut als seine Art (Kommentare, Hints, `q'[…]'`, gequotete Schlüsselwörter, Labels, `$IF`, `WITH FUNCTION`, `CALL`). Bekannte Grenzen: ADR 0011, 0014, 0053.
- **DDL-Weg:** Vor dem Statement ist nie eine Transaktion des Workspaces offen; die eigene für `LOCK TABLE` endet nach Fehler und Abbruch. Trigger entstehen ausgeschaltet und werden erst nach der Statusprüfung eingeschaltet.
- **Bestätigung im SQL-Editor:** läuft einmal und mit der gezeigten Liste; ein inzwischen gesperrter Workspace und eine neue Transaktion werden abgelehnt; gefragt wird nur nach `IsProduction`.
- **Zerlegen:** Literale, Kommentare, unbeendete Literale, Division gegen `/`-Zeile, CRLF, PL/SQL bis zur `/`-Zeile, Statement am Cursor (Ausnahme A6), WHERE nur auf oberster Ebene.
- **Werte:** Namen in anderer Schreibweise, exakte Zahlen, Leerzeichen bei Text und CHAR, Offset, Sekundenbruchteile, Hex, gespreizte Listen; LINQ-Parameter mit Typ und Wert.
- **Ergebnis:** genau 500 Zeilen, `SqlResultOrder` mit `UNION`, `FETCH`, Kommentar am Ende und doppelten Namen, NULL-Ordnung und Zahlen über `decimal`; ein verdrängter Block wird verworfen.
- **Zustand:** `TryBegin`-Matrix, `FateOf` nach ↶, Commit, Rollback und Trennen, Abbruch zwischen zwei Statements, neuer Build während eines LINQ-Laufs, hängendes Skript (Ende nach 45 s).
- **Agenten und fremdes SQL:** Nichts, was ein Agent, der Mitschnitt oder die Serverlast öffnet, läuft von selbst; F5 geht durch dieselben Prüfungen.
- **WebView:** `DBMS_OUTPUT`, Fehlertexte, Kompilierfehler, Marker und Spaltennamen kommen als Text an; Ausgabe und Listen haben Grenzen.
- **Prod-Log und Verlauf:** Binds, Literale, Kommentare maskiert, von Fehlern nur die Codes.

## Teil A – Fehler und Sicherheit

Orte unter `src/`; `UI` = `FerretSharp.UI`, `Core` = `FerretSharp.Core`.

### Schwer

| # | IDs | Ort | Befund | Sicherheit |
|---|---|---|---|---|
| A1 | QD1, QS1 | `UI/Components/Sql/SqlResultGrid.razor:678-703` (`Hold`, `LoadAllAsync`), `UI/State/Tabs/ResultShelf.cs:26-55` | **„Alle Zeilen laden“ mischt zwei Reihenfolgen: Zeilen doppelt, andere fehlen, als vollständig gemeldet.** Ergebnis mit mehr als 500 Zeilen, Klick auf einen Kopf, dann „Alle Zeilen laden“, solange der sortierte Block noch lädt oder nachdem er abgebrochen wurde. `Hold` nimmt die erste Seite in der Reihenfolge der Abfrage, der Rest kommt ab Zeile 500 aus der sortierten Abfrage. Ebenso ohne Wettlauf nach mehr als 40 Blöcken. Sortieren, Behalten, Kopieren und Export nehmen das Gemisch.<br>Vorschlag: `Hold` sagt, ob der Rückfall griff; dann von vorn mit der gezeigten Sortierung lesen (mit B3). | nachgestellt (1.000 Zeilen, 500 verschiedene) |
| A2 | QD2 | `UI/Components/Sql/SqlVariablesEditor.razor:28`, `UI/wwwroot/js/shortcuts.js:70-106` | **Ctrl+Enter, F5 und Alt+X aus dem Variablenfeld laufen mit dem alten Wert, das Feld zeigt den neuen.** Das Feld meldet erst beim Verlassen (`onchange`), das Kürzel verlässt es nicht. `DELETE … WHERE kunde_id = :id` mit 1 gelaufen, „2“ getippt, Ctrl+Enter: Gelöscht wird 1. Mit WHERE fragt der Editor nur auf Prod, und auch dort nennt die Frage keine Werte. Der Knopf „Ausführen“ ist nicht betroffen.<br>Vorschlag: bei jeder Eingabe übernehmen (`oninput`), ohne je Taste die Shell zu rendern. | nachgestellt (Komponente; echte Tasten in Chromium mit `shortcuts.js`), nicht in der App |

### Mittel

| # | IDs | Ort | Befund | Sicherheit |
|---|---|---|---|---|
| A3 | QS2, QS3, QD3, QT13 | `UI/Components/Sql/SqlView.razor:1002, 1318` | **Die Werte eines Laufs werden zweimal zu spät gelesen.** (a) Wartet der Start auf Spaltentypen, bindet er, was danach im Feld steht: `:id` 5 gestartet, während des Wartens auf 6 geändert – geschrieben wird 6. (b) Kopfzeile und Verlauf nennen die Werte beim Start des einzelnen Statements, gebunden sind die vom Start des Skripts; ein Verlaufseintrag eines `UPDATE` nennt dann die falsche Zeile.<br>Vorschlag: B1. | nachgestellt (beide) |
| A4 | QD4 | `Core/Query/SqlEditor/SqlAnalysis.cs:567-611` | **Nach `NOT` erkennt die Analyse die Spalte nicht** (`NOT LIKE`, `NOT IN`, `NOT BETWEEN`): kein Typvorschlag, kein nationaler Zeichensatz. `DELETE … WHERE kuerzel NOT IN (:k)` auf `CHAR(5)` löscht auch die Zeile, die bleiben sollte; auf NVARCHAR2 vergleicht es in einer Datenbank ohne Unicode mit „?“.<br>Vorschlag: `NOT` vor der Spalte überspringen. | nachgestellt; CHAR gemessen |
| A5 | QD5 | ebenda, `Core/Query/SqlEditor/SqlBinds.cs:186-209` | **`INSERT … VALUES (:p)` hat keine Spalten:** In eine NVARCHAR2-Spalte wird in einer Datenbank ohne Unicode still „?“ gespeichert (`UPDATE` ist richtig); eine leere Zahl oder ein leeres Datum läuft als NULL statt nachgefragt zu werden. Der Backlog nennt nur `LIKE '%' \|\| :p \|\| '%'`.<br>Vorschlag: nach der Position in der Spaltenliste zuordnen, auch im INSERT von `MERGE`. | Zuordnung nachgestellt; „?“ gelesen (Container hat AL32UTF8) |
| A6 | QD6 | `Core/Query/SqlEditor/SqlSplitter.cs:112-118, 200` | **Ctrl+Enter hinter einem Kommentar führt das nächste Statement aus.** `SELECT 1 FROM dual; -- prüfen` und darunter `DELETE FROM t WHERE id = 1;`: Der Cursor am Ende der ersten Zeile startet das DELETE, ohne Rückfrage außer auf Prod.<br>Vorschlag: Ein Kommentar auf der Zeile des `;` gehört nicht zum nächsten Statement. | nachgestellt |
| A7 | QD7 | `SqlSplitter.cs:103-110, 173` | **`GRANT CREATE PROCEDURE …`, `GRANT CREATE TRIGGER …` und `REVOKE …` werden zerschnitten**; das zweite Stück verschluckt alles bis zur nächsten `/`-Zeile. Nicht ausführbar, mit falscher Begründung. Kein Datenschaden.<br>Vorschlag: nicht trennen, wenn das Statement mit `GRANT`, `REVOKE`, `AUDIT` oder `NOAUDIT` beginnt. | nachgestellt |
| A8 | QD8 | `SqlResultGrid.razor:523-530, 700, 762`, `ResultShelf.cs:62-73` | **Spätere Seiten prüfen die Spalten nicht.** `SELECT * FROM t`, woanders `DROP COLUMN a`, weiterscrollen: Ab Zeile 501 steht B unter A. Der Export prüft genau das und lehnt ab.<br>Vorschlag: Spaltennamen an einer Stelle vergleichen, Meldung wie beim Export (B3). | nachgestellt |
| A9 | QD10 | `Core/Oracle/OracleDataAccess.cs:201-215, 646-668` | **Ein Objekttyp im Ergebnis bricht die ganze Abfrage als Programmfehler ab** (`SELECT * FROM t` mit SDO_GEOMETRY oder einer Collection): ODP.NET wirft `InvalidOperationException` (ORA-50071). `VECTOR` zeigt „System.Single[]“. `oracle.md` verlangt Text, nie einen Absturz.<br>Vorschlag: unbekannte Typen als Marker wie im Tabellenweg, VECTOR als Text. | gemessen |
| A10 | QD9, QT14 | `SqlView.razor:1663-1664` | **Übernehmen aus dem Verlauf löscht getippte Werte.** Hat der Eintrag keinen Wert – auf Prod immer –, fällt die gleichnamige Variable des Tabs weg und kommt leer zurück; als Text läuft sie dann als NULL.<br>Vorschlag: nur ersetzen, wofür der Eintrag einen Wert hat. | nachgestellt |
| A11 | QS4 | `UI/State/Shell/ShellState.Tabs.cs:489-517`, `SqlView.razor:494, 904` | **Skript aus einer Zelle, während dessen Tab noch läuft:** Der Tab bekommt die neuen Werte, der Start fällt still aus, und das Ergebnis des alten Laufs erscheint unter den neuen Werten.<br>Vorschlag: Frage 2, mit B2. | nachgestellt |
| A12 | QS5 | `SqlView.razor:1291-1298` | **„Was schon geschrieben ist, bleibt in der Transaktion“ steht auch da, wenn sie weg ist:** nach einem Block, der sie beendet hat, nach einem Verbindungsverlust und wenn während eines SELECT im Skript committet wurde.<br>Vorschlag: den Satz aus `FateOf` ableiten, sonst einen eigenen. | nachgestellt (Block, Verlust); Commit gelesen |
| A13 | QS6 | `SqlView.razor:1182-1229, 1755` | **Tab während des Rollbacks vor DDL geschlossen: Das DDL läuft danach trotzdem.** „Abbrechen“ im selben Moment verhindert es, das Schließen nicht.<br>Vorschlag: ein Token für den ganzen Lauf (B2). | nachgestellt |
| A14 | QS7 | `UI/Components/Sql/LinqView.razor:429, 495` | **Die LINQ-Konsole vergisst, was sie geschrieben hat,** und bietet dasselbe Kommando wieder an: nach dem Wechsel zu einem anderen Kommando und zurück, nach einem abgebrochenen Neustart, nach dem Neuaufbau der Ansicht. `SET x = x + 1` liefe zweimal.<br>Vorschlag: den Schreibvorgang je Kommando im `LinqTab` halten, bis ein neuer Lauf da ist. | nachgestellt (Wechsel) |
| A15 | QS8 | `SqlView.razor:1182-1198, 1305` | **Nach DDL ist der Tab gesperrt, bis das Schema neu gelesen ist** (beim Nutzer 12–21 s), ohne Anzeige und Abbruch. Rückschritt durch den Fix 3.83.0 A10.<br>Vorschlag: Frage 4. | nachgestellt |
| A16 | QG1 | `Core/Query/SqlEditor/SqlRedaction.cs:34-53` | **Vom Passwort nach `IDENTIFIED BY` wird nur das erste Token maskiert:** `2024Winter` → `***Winter`, `Geheim!2024` → `***!2024`, ebenso nach `REPLACE`. Oracle lehnt solche Statements ab, der Text steht in Log und Verlauf, auch auf Prod.<br>Vorschlag: bis zum nächsten Leerraum, Komma oder `;` maskieren. | nachgestellt; Ablehnung gemessen |
| A17 | QG4 | `SqlRedaction.cs:26` | **Passwörter in PL/SQL stehen im Verlauf, auch auf Prod:** `DBMS_CREDENTIAL.CREATE_CREDENTIAL('C1','app','…')`, `UTL_HTTP.SET_AUTHENTICATION`, eine Variable vor `EXECUTE IMMEDIATE '… IDENTIFIED BY ' \|\| pw`.<br>Vorschlag: Frage 3. | nachgestellt |
| A18 | QG3 | `Core/ClrModel/LinqStatements.cs:25-26`, `LinqView.razor:307` | **LINQ-SQL mit `;` im Inneren macht den Tab unbrauchbar.** `FromSqlRaw("SELECT …;")` gilt als Abfrage, die Lesesperre wirft, der Tab landet in der Fehlergrenze, und „Neu laden“ führt dasselbe wieder aus. `ExecuteSqlRaw` mit zwei Statements bekommt den Knopf zum Schreiben und scheitert als Programmfehler. Geschrieben wird nichts.<br>Vorschlag: nur anbieten, was die Sperre nimmt, sonst mit Begründung ablehnen (B4). | nachgestellt (Fake mit der echten Sperre) |
| A19 | QG8 | `SqlRedaction.cs:182-196, 281-294` | **Maskieren fürs Prod-Log ist quadratisch und läuft auf dem UI-Thread:** ein gescheiterter Block mit 40.000 Literalen (1,3 MB) hielt 21 s auf (Maschine unter Last).<br>Vorschlag: in einem Durchgang aufbauen wie `Redact`. | nachgestellt |
| A20 | QG6, QS10 | `LinqView.razor:213-221, 417, 532-558` | **Die Prod-Rückfrage der LINQ-Konsole zeigt das Statement nicht und hält es nicht fest.** Kein SQL, kein Hinweis auf „alle Zeilen“ bei `ExecuteDelete()` ohne `Where`. F5 und sofort der Schreibknopf: Bestätigt wird das alte, geschrieben das neue Kommando (Fenster von Millisekunden).<br>Vorschlag: das Kommando in der Frage halten und zeigen, synchron belegen. | nachgestellt (Kommando ersetzt); der Weg dahin gelesen |

### Klein

| # | IDs | Befund |
|---|---|---|
| A21 | QG5 | `ALTER TABLE … NO FLASHBACK ARCHIVE` läuft als normales DDL, Oracle löscht die Historientabellen sofort (gemessen). Gleiche Wirkung wie die Formen aus 3.83.0 A20. → Frage 5. |
| A22 | QG7 | Die Prod-Rückfrage zeigt nur Statements ohne WHERE, sobald es eines gibt; vier weitere `UPDATE` erscheinen weder als Text noch als „N weitere“ (nachgestellt). → alle zählen, die ohne WHERE zuerst. |
| A23 | QG9 | `SqlSplitter.AloneOnLine` ist quadratisch bei einer langen Zeile mit vielen `/`: 100.000 Zeichen brauchten 2,6 s je Zerlegen, auf dem UI-Thread nach jeder Tipp-Pause (nachgestellt). SQL von Agenten hat keine Längengrenze. |
| A24 | QD12, QS13 | Fußzeile fällt nach mehr als 40 Blöcken und Zurückscrollen von „20.500“ auf „≥ 20.500“ und bietet „Alle Zeilen laden“ wieder an (nachgestellt). |
| A25 | QS9 | „Alle Zeilen laden“ läuft nach Wechsel des Ergebnisses oder Schließen ohne Anzeige und Abbruch weiter und hält die Session (nachgeprüft). |
| A26 | QS11 | Scheitert die Markierung im Editor, verschwindet der Oracle-Fehler samt Statement; nach einer unerwarteten Ausnahme sagt der Tab nicht, welches Statement offen blieb (nachgeprüft). |
| A27 | QS12 | Trigger angelegt, aber Statusabfrage oder Einschalten scheitert: gilt als „nichts geändert“, kein Neuladen, kein Hinweis auf den ausgeschalteten Trigger (nachgeprüft). |
| A28 | QS14 | „Session trennen“ ohne vorheriges Abbrechen: LINQ zeigt gar nichts; vor DDL heißt es „nicht zurückgerollt“, obwohl die Transaktion mit der Session weg ist (nachgeprüft). |
| A29 | QS15 | Nach Abbruch oder Zeitlimit meldet die LINQ-Konsole „bereit“, obwohl der Hilfsprozess beendet ist (nachgeprüft). |
| A30 | QD11 | Es zählt nur die erste Verwendung eines Binds, und Tabellen werden ohne Rücksicht auf die Tiefe durchsucht: `vc = :p OR nvc = :p` bindet nicht national (nachgeprüft). |
| A31 | QD13 | ROWID sortiert im Speicher nach ASCII, Oracle anders: 256 von 300 Zeilen standen woanders (gemessen). → ROWID aus der Sortierung im Speicher nehmen. |
| A32 | QD14 | `<<l>> BEGIN …; …; END;` in einer Zeile und `WITH FUNCTION …` zerfallen; Ctrl+Enter auf dem inneren `DELETE` führt nur dieses aus (nachgestellt). |
| A33 | QD15 | `DELETE t WHERE …` ohne `FROM`: Der Backlog sagt „ohne Wirkung“, im Editor fehlt aber der Typvorschlag; auf CHAR trifft es als Text keine Zeile (gemessen). |
| A34 | QD16 | `JSON_OBJECT('id':dummy)` macht `:dummy` zur Variablen; Oracle liest es als Spalte (nachgestellt, gemessen). |
| A35 | QD17 | „In SQL-Editor öffnen“ macht aus einer Zahl über 28 Stellen eine Textvariable (nachgestellt). |

## Teil B – Struktur und Wiederverwendung

| # | IDs | Vorschlag | Aufwand |
|---|---|---|---|
| B1 | QD, QS | **Ein festgehaltener Start:** Text, Auswahl, Variablen und `ValuesFrom` in einem Record aus `PrepareAsync`; Typen, Bindung, Kopfzeile und Verlauf nehmen nur ihn. Behebt A3. | S |
| B2 | QS, QT | **Der Lauf gehört dem Tab (`RunSlot`), das ist der lohnende Teil von A22 aus 3.76.0:** `TryStart()` synchron, ein Token vom Start bis zum letzten Statement, die Phase (Vorbereiten, Typen, Frage, Rollback, Lauf), `Cancel`, `End`; für `SqlTab` und `LinqTab`. Behebt A13 und das Fenster in A20, trägt A11 und A15, macht C2 bis C4 ohne Rendern prüfbar. Dazu das Ende eines Laufs mit `WriteFate` (A12). **Nicht** lohnend: die Ergebnis-Abbildung (`SqlRunOutcome.Apply`) – kein Befund liegt dort. | M |
| B3 | QD, QS | **Ein Stand der Zeilen für das Ergebnis,** nach dem Vorbild von `LoadedRows` (ADR 0074): Ordnung, Zahl, Ende und Spalten gehören zusammen. Behebt A1, A8, A24. | M |
| B4 | QG | **Eine Frage „nimmt dieser Weg den Text?“** für SQL-Editor und LINQ-Konsole, dazu ein Test: Was die Analyse annimmt, nimmt auch `StatementGuard`. Behebt A18. | S |

## Teil C – Tests

Mutations-Stichprobe: 117 Brüche, je gegen Core.Tests (4714) und UI.Tests (2024). **51 fängt ein Test, 66 keiner.** Von den 66 sind vier (fast) ohne Wirkung und zwei fängt vermutlich ein Integrationstest (gelesen, nicht gelaufen). Wie im Leseweg-Review sitzt die Lücke in der Verdrahtung, nicht in den Regeln: Von 41 Brüchen in den Komponenten fängt ein Test drei.

| # | IDs | Befund / Vorschlag |
|---|---|---|
| C1 | QT1 | **M, zuerst** Welcher Text läuft, prüft in den Ansichten kein Test: Auswahl ignoriert, immer das erste Statement, entprellter statt aktueller Text, „Ohne COMMIT“ mit altem Text. Der Aufbau liefert immer Cursor 0. → `SqlViewRunTests` mit einstellbarem Editor. |
| C2 | QT2 | **M** Rückfragen der Ansichten: Prod in SQL- und LINQ-Tab, zweite Leseprüfung beim Start aus einer Zelle, Abbruch während des Rollbacks vor DDL, gewähltes LINQ-Kommando. |
| C3 | QT3 | **M** „Abbrechen“ ist auf keinem Weg bis zur Session geprüft: Alle vier Wege des `StatementRunner`, beide Knöpfe und das Schließen dürfen das Token verlieren. → Theory über die Wege, bUnit mit Klick und mit Schließen. |
| C4 | QT4 | **M** Klammer und Ende eines Laufs: zweiter Start, `FinishAsync` nach dem Lauf, Hinweis auf die Transaktion, alte Ergebnisse. `LinqView` hat keinen Komponententest. |
| C5 | QT5 | **M** Division: Ohne die Regel zerfiele `UPDATE t SET a = a / 2 WHERE id = 1` in ein UPDATE ohne WHERE, kein Test merkt es. |
| C6 | QT6 | **M** Zeilen des Ergebnisses: Sortierung und Offset späterer Seiten, verdrängter Block, Abschneiden bei 10.000, „Alle Zeilen laden“; Tests vergleichen nur Anzahlen. |
| C7 | QT7 | **M** Start aus einer Zelle: Ziel-Workspace (der Test hat nur einen), Kommando an den gezeigten Tab, „nur öffnen“. |
| C8 | QT8 | **M** Bind-Typen bei mehreren Tabellen (Alias); PL/SQL wartet auf die Spaltentypen. |
| C9 | QT9 | **M** Verlauf auf Prod nur mit Fehlercodes – fürs Log geprüft, für den Verlauf nicht. |
| C10 | QT10 | **M** `TRUNCATE`/`DROP SUBPARTITIONS` (Mehrzahl) in der Sperrliste. |
| C11 | QT11 | **M** Gescheitertes oder abgebrochenes DML geht zum Savepoint zurück – für Flush und PL/SQL geprüft, für `ExecuteAsync` nicht. |
| C12 | QT12 | **K** INSERT/MERGE aus LINQ, TSTZ-Parameter, zwei gleichzeitige LINQ-Läufe, „in offener Transaktion gelesen“, Texte von `PlSqlOutput` und `WriteOutcome`, Marker bei Auswahl. |
| C13 | QT15 | **K** `SqlViewScriptFileTests.Saving_over_a_file…` wackelt unter Last (Datei in Benutzung) – derselbe Grund wie C11 im Leseweg-Review, dort nur im Nachbartest behoben. |
| C14 | QT16 | **K** `ScriptGuard`: `CreateDbCommand().ExecuteNonQuery()` ohne Test (gelesen). |
| C15 | QT | **K** Schwache Aussagen: `DdlRunTests.Cancelling_during_the_rollback…` (Token schon vorher abgebrochen), `ScriptCellLaunchTests.A_query_runs_at_once…` (prüft nur die Vormerkung), `RowOrderTests.Equal_rows_keep_their_order…` (vier Zeilen sortiert auch `List.Sort` stabil). |
| C16 | QT | **K** Attrappen anders als Oracle: `TestApp.ReadSql` kennt weder Offset noch Anzahl, `FakeDataEditor` ignoriert das Token und öffnet die Transaktion erst bei Erfolg. Voraussetzung für C3 und C6. |
| C17 | – | Regressionstests für die nachgestellten Befunde aus den Nachstell-Tests des Reviews (39 Fälle). |

### Überflüssig

| # | IDs | Test | Vorschlag | Fängt den Fehler danach |
|---|---|---|---|---|
| C18 | QT | `The_classifier_tells_the_kind…("TRUNCATE TABLE t")` | Zeile streichen, nach Gegenprobe | derselbe Text in `Kinds` (`SqlScriptTests`) |

### Mutations-Stichprobe

„–“ = kein Test fängt den Bruch. „(+n)“ = weitere rote Tests. Die Spalte „Lücke“ nennt die Zeile in Teil C.

| Nr. | Bruch | Ort | Inv. | gefangen von | Lücke |
|---|---|---|---|---|---|
| T1 | Doppeltes Hochkomma ('') beendet das Literal | `SqlTokenizer` | 1 | `Literals_comments_quoted_names_and_binds_are_si…` (+2) | nein |
| T2 | Offener Kommentar /* endet nach zwei Zeichen, der Rest gilt als Code | `SqlTokenizer` | 1 | `A_condition_that_would_change_the_statement_is_…` (+1) | nein |
| S1 | „/“ trennt auch mitten in der Zeile | `SqlSplitter` | 1 | – | C5 |
| S2 | BEGIN hinter Statement ohne ; wird nicht als Block erkannt | `SqlSplitter` | 1 | `Terminated_ends_an_open_last_statement` (+5) | nein |
| S3 | CREATE TRIGGER hinter Statement ohne ; beginnt kein eigenes | `SqlSplitter` | 1 | `A_block_ends_only_at_a_slash_line` (+1) | nein |
| S4 | StatementAt ignoriert die Auswahl | `SqlSplitter` | 1 | `A_selection_runs_as_written` | nein |
| S5 | StatementAt: Cursor hinter Leerzeile nimmt trotzdem das Statement davor | `SqlSplitter` | 1 | `The_statement_at_the_cursor` | nein |
| S6 | StatementAt: Auswahl liefert Position ohne Versatz | `SqlSplitter` | 1 | – | C12 |
| S7 | StatementsIn: Auswahl liefert Positionen ohne Versatz | `SqlSplitter` | 1 | `A_script_runs_the_selected_statements_or_all_wi…` | nein |
| K1 | TRUNCATE/DROP SUBPARTITIONS (Mehrzahl) gilt als normale DDL | `SqlClassifier` | 2 | – | C10 |
| K2 | Trigger ON SCHEMA/DATABASE gilt als DML-Trigger | `SqlClassifier` | 2 | `Queries_dml_and_ddl_run_others_say_why` (+10) | nein |
| A1 | WHERE einer Unterabfrage zählt als eigenes WHERE | `SqlAnalysis` | 2 | `Where_counts_only_at_the_top_level` | nein |
| A2 | RunsIntoBlock nie gesetzt | `SqlAnalysis` | 1 | `A_block_behind_a_statement_without_semicolon_is…` | nein |
| A3 | PL/SQL zählt nicht als Schreiben | `SqlAnalysis` | 2 | `Blocks_and_call_run_exec_does_not` (+2) | nein |
| A4 | BETWEEN :a AND :b – zweiter Bind bekommt keine Spalte | `SqlAnalysis` | 1 | `Binds_compared_with_columns_suggest_their_types` | nein |
| P1 | Schreibschutz im Plan nur für DML (nicht DDL, PL/SQL) | `SqlScriptPlan` | 2 | `A_change_on_a_read_only_workspace_asks_for_unlo…` (+1) | nein |
| P2 | DML vor DDL im Skript wird nicht abgelehnt | `SqlScriptPlan` | 2 | `Ddl_runs_before_dml_but_not_after_it` (+1) | nein |
| P3 | DDL ohne Bestätigung | `SqlScriptPlan` | 2 | `Confirmation` (+2) | nein |
| P4 | PL/SQL auf Prod ohne Bestätigung | `SqlScriptPlan` | 2 | `A_block_is_asked_on_prod_and_never_runs_before_…` | nein |
| P5 | PL/SQL-Block mit Text-Bind wartet nicht auf die Spaltentypen (läuft nach 5 s „wie getippt“) | `SqlScriptPlan` | 1 | – | C8 |
| P6 | Abbruch während „Spaltentypen lesen“: Abfrage läuft trotzdem | `SqlScriptPlan` | 3 | – | C3 |
| B1 | Fehlende Variable wird NULL statt Ablehnung | `SqlBinds` | 1 | `A_bind_without_variable_is_an_error` (+2) | nein |
| B2 | Bind-Typ aus irgendeiner Tabelle statt der des Alias | `SqlBinds` | 1 | – | C8 |
| B3 | Spalten-Merker ohne Alias: a.X und b.X gelten als dieselbe Spalte | `SqlBinds` | 1 | – | C8 |
| B4 | Listen-Bind nur an der ersten Fundstelle gespreizt | `SqlBindLists` | 1 | `Each_use_in_an_in_list_becomes_one_bind_per_val…` (+1) | nein |
| B5 | Nicht lesbare Tabelle beim Lauf still „wie getippt“ | `SqlBinds` | 1 | `A_table_that_cannot_be_read_stops_a_write_and_l…` (+2) | nein |
| L1 | COMMIT nach $END im Block nicht erkannt | `SqlPlSql` | 2 | `A_statement_that_ends_the_transaction_is_found` (+1) | nein |
| L2 | PRAGMA AUTONOMOUS_TRANSACTION nicht erkannt | `SqlPlSql` | 2 | `A_statement_that_ends_the_transaction_is_found` (+3) | nein |
| G1 | Lesesperre lässt FOR UPDATE durch | `StatementGuard` | 2 | `Lock_selects_the_compared_columns_and_waits_at_…` (+5) | nein |
| G2 | Sperren lassen mehrere Statements durch | `StatementGuard` | 2 | `The_nested_reads_of_an_export_refuse_anything_b…` (+9) | nein |
| G3 | Schemaweg nimmt Binds | `StatementGuard` | 2 | `Schema_path_refuses_truncate_plsql_binds_and_ev…` | nein |
| G4 | PL/SQL-Weg prüft COMMIT/DDL im Block nicht | `StatementGuard` | 2 | `PlSql_path_refuses_what_ends_the_transaction_an…` (+8) | nein |
| R1 | Verkettetes Literal nach IDENTIFIED BY bleibt lesbar | `SqlRedaction` | 5 | `The_password_after_identified_by_is_masked` (+1) | nein |
| R2 | Weitere Passwörter eines GRANT … a, b bleiben lesbar | `SqlRedaction` | 5 | `The_password_after_identified_by_is_masked` | nein |
| R3 | Log auf Prod: Bind-Werte nicht maskiert | `QueryErrorLog` | 5 | `On_prod_neither_binds_nor_literals_nor_password…` | nein |
| R4 | Log auf Prod: Text ohne Passwort-Maske | `QueryErrorLog` | 5 | `On_prod_neither_binds_nor_literals_nor_password…` | nein |
| R5 | Log auf Prod: volle Oracle-Meldung (mit Werten) | `QueryErrorLog` | 5 | `On_prod_neither_binds_nor_literals_nor_password…` | nein |
| R6 | SQL-Verlauf auf Prod: volle Oracle-Meldung (mit Werten) | `StatementRunner` | 5 | – | C9 |
| R7 | SQL-Verlauf auf Prod mit Variablenwerten | `StatementRunner` | 5 | `On_prod_the_history_keeps_no_values_and_without…` | nein |
| R8 | SQL-Verlauf mit Passwort im Text | `StatementRunner` | 5 | `A_password_in_the_text_does_not_go_into_the_his…` | nein |
| Y1 | Verlauf: gleicher Text ersetzt den letzten Eintrag nicht | `SqlHistory` | 5 | `Newest_first_repeats_replace_their_last_entry_a…` | nein |
| C1 | Gespreizter Name darf den eines anderen Parameters nehmen | `ScriptRun` | 1 | `A_spread_name_leaves_the_other_parameters_alone` | nein |
| C2 | Zellstart: ein lesendes Statement genügt für „nur lesend“ | `ScriptTargetRun` | 2 | `Only_a_script_of_plain_queries_runs_at_once` | nein |
| C3 | Zellstart: schreibendes Skript läuft sofort | `ScriptCellLaunch` | 2 | `A_list_of_values_opens_an_unlinked_tab_and_a_sc…` | nein |
| C4 | Zellstart: verlinkter Tab mit geändertem Text wird genommen | `ShellState.Tabs` | 2 | `A_linked_tab_with_another_text_is_left_alone_an…` | nein |
| C5 | Zellstart „nur öffnen“: vorhandener Tab merkt RunOnOpen | `ShellState.Tabs` | 1 | – | C7 |
| C6 | Zellstart: ein schon gezeigter Tab bekommt kein Startkommando | `ShellState.Tabs` | 1 | – | C7 |
| C7 | Zellstart öffnet im gerade aktiven statt im Ausgangs-Workspace | `ShellState.Tabs` | 1 | – | C7 |
| N1 | Abfrage: Abbruch erreicht die Session nicht | `StatementRunner` | 3 | – | C3 |
| N2 | DML: Abbruch erreicht die Session nicht | `StatementRunner` | 3 | – | C3 |
| N3 | PL/SQL: Abbruch erreicht die Session nicht | `StatementRunner` | 3 | – | C3 |
| N4 | DDL: Abbruch erreicht die Session nicht | `StatementRunner` | 3 | – | C3 |
| N5 | DDL: Warten auf die Schemaprüfung nicht abbrechbar | `StatementRunner` | 3 | – | C3 |
| N6 | PL/SQL gibt den Workspace nach dem Lauf nicht frei | `StatementRunner` | 3 | `Grid_writes_are_forgotten_when_a_plsql_block_en…` (+1) | nein |
| N7 | Nach reiner DDL laden die Tabellen-Tabs nicht neu | `StatementRunner` | 3 | `A_schema_reload_that_ends_after_a_move_reports_…` | nein |
| N8 | Nach PL/SQL, das die Transaktion beendet: Grid-Schreibvorgänge bleiben verfolgt | `StatementRunner` | 3 | `Grid_writes_are_forgotten_when_a_plsql_block_en…` (+1) | nein |
| N9 | DDL startet neben einem laufenden Statement | `WorkspaceEditing` | 2 | – | ohne Wirkung: Session lehnt ab |
| E1 | Unterbrochener PL/SQL-Block lädt das Schema nicht neu | `SqlRunEnd` | 3 | `The_statement_in_flight_when_an_exception_left_…` | nein |
| H1 | Neuer Lauf wirft auch behaltene Ergebnisse weg | `ResultShelf` | 4 | `Closing_while_a_run_starts_shows_the_last_kept_…` (+1) | nein |
| H2 | Bei 10.000 Zeilen abgeschnitten, trotzdem „vollständig“ | `ResultShelf` | 4 | – | C6 |
| H3 | „Alle Zeilen laden“ hängt die neuen Zeilen vorn an | `ResultShelf` | 4 | – | C6 |
| H4 | „Alle Zeilen laden“ immer „vollständig“ | `ResultShelf` | 4 | `Rows_loaded_later_from_another_snapshot_say_so` | nein |
| H5 | Lücke im Block-Cache: Zeilen gelten als vollständig | `ResultShelf` | 4 | `The_rows_loaded_from_the_first_on_are_held` | nein |
| O1 | Sortiert geladene Zeilen gelten als Reihenfolge der Abfrage | `ResultOrder` | 4 | `Rows_loaded_while_sorted_are_not_kept_as_the_qu…` | nein |
| O2 | Gleiche Schlüssel: Reihenfolge der Abfrage geht verloren (instabil) | `RowOrder` | 4 | – | C6 |
| O3 | OFFSET auf oberster Ebene gilt nicht als Begrenzung | `SqlResultOrder` | 4 | `A_query_that_limits_its_rows_is_wrapped` | nein |
| Q1 | INSERT/MERGE aus der LINQ-Konsole wird als Schreibkommando angeboten | `LinqStatements` | 2 | – | C12 |
| Q2 | TIMESTAMP WITH TIME ZONE bindet als TIMESTAMP | `LinqStatements` | 1 | – | C12 |
| Q3 | LINQ-Lauf: Abbruch erreicht die Konsole nicht | `LinqConsoleService` | 3 | – | C3 |
| Q4 | LINQ-Läufe nicht mehr nacheinander | `LinqConsoleService` | 3 | – | C12 |
| D1 | Gescheitertes DML: kein Rollback zum Savepoint | `OracleDataEditor` | 3 | – | C11 |
| D2 | Gescheiterter PL/SQL-Block: kein Rollback zum Savepoint | `OracleDataEditor` | 3 | `A_plsql_block_that_fails_or_ends_the_transactio…` | nein |
| D3 | Block beendete die Transaktion: Undo-Stapel bleibt | `OracleDataEditor` | 3 | `A_plsql_block_that_fails_or_ends_the_transactio…` | nein |
| D4 | DDL in gesperrter Session: Prüfung des Editors fehlt | `OracleDataEditor` | 2 | – | ohne Wirkung: Session lehnt ab |
| D5 | Transaktions-ID: neue Transaktion nach dynamischem COMMIT nicht erkannt | `OracleSession.PlSql` | 3 | – | Integration, gelesen |
| D6 | Seite voll = „letzte Seite nein“, obwohl Ende erreicht | `OracleDataAccess` | 4 | – | Integration, gelesen |
| V1 | Zweiter Start neben einem laufenden (Busy-Prüfung weg) | `SqlView` | 3 | – | C4 |
| V2 | Offene Bestätigung zählt nicht als beschäftigt | `SqlView` | 3 | – | C4 |
| V3 | Bestätigung: zweiter Klick läuft noch einmal | `SqlView` | 2 | `A_confirmed_write_runs_once` | nein |
| V4 | Prod zählt bei der Rückfrage nicht: DML mit WHERE läuft ohne Bestätigung | `SqlView` | 2 | – | C2 |
| V5 | Zellstart: Text im Editor wird nicht noch einmal auf „nur lesend“ geprüft | `SqlView` | 2 | – | C2 |
| V6 | „Ohne COMMIT ausführen“ bleibt nach Tippen stehen (alter Text) | `SqlView` | 1 | – | C1 |
| V7 | „Ohne COMMIT ausführen“ im Skript ersetzt jedes Statement durch den Block | `SqlView` | 1 | – | C1 |
| V8 | Skript aus Auswahl: ganzer Text läuft | `SqlView` | 1 | – | C1 |
| V9 | Ctrl+Enter: Cursor und Auswahl ignoriert, immer erstes Statement | `SqlView` | 1 | – | C1 |
| V10 | Lauf nimmt den (entprellten) Text des Tabs statt des Editors | `SqlView` | 1 | – | C1 |
| V11 | Gesperrter Workspace: Skript läuft bis zum ersten Schreiben statt vorher abzulehnen | `SqlView` | 2 | – | C2 |
| V12 | „Abbrechen“ tut nichts | `SqlView` | 3 | – | C3 |
| V13 | Tab geschlossen: laufendes Statement läuft weiter | `SqlView` | 3 | – | C3 |
| V14 | Rollback vor DDL gescheitert: DDL läuft trotzdem | `SqlView` | 3 | – | ohne Wirkung: Session lehnt ab |
| V15 | Abbruch während Rollback vor DDL: DDL läuft trotzdem | `SqlView` | 3 | – | C2 |
| V16 | Skript läuft nach einem Fehler weiter | `SqlView` | 3 | `A_query_whose_columns_cannot_be_read_runs_as_ty…` | nein |
| V17 | Nach unerwarteter Ausnahme: laufendes Statement unbekannt | `SqlView` | 3 | – | C4 |
| V18 | Nach dem Lauf folgen Tabs, Schema, Statusleiste nicht | `SqlView` | 3 | – | C4 |
| V19 | Abfrage in offener Transaktion wird nicht vermerkt | `SqlView` | 4 | – | C12 |
| V20 | Meldung sagt nicht, dass Geschriebenes in der Transaktion steht | `SqlView` | 3 | – | C4 |
| V21 | Neuer Lauf: alte Ergebnisse bleiben in der Leiste | `SqlView` | 3 | – | C4 |
| V22 | „Alle laden“: Ergebnis landet nicht im Tab | `SqlView` | 4 | – | C6 |
| LV1 | LINQ-Schreiben auf Prod ohne Rückfrage | `LinqView` | 2 | – | C2 |
| LV2 | LINQ-Schreiben nimmt immer das erste Kommando | `LinqView` | 2 | – | C2 |
| LV3 | LINQ: altes Ergebnis bleibt beim Wechsel des Kommandos | `LinqView` | 4 | – | C6 |
| LV4 | LINQ: nach dem Schreiben folgen Tabs und Statusleiste nicht | `LinqView` | 3 | – | C4 |
| LV5 | LINQ läuft mit entprelltem altem Code | `LinqView` | 1 | – | C1 |
| LV6 | LINQ: „Abbrechen“ tut nichts | `LinqView` | 3 | – | C3 |
| X1 | Andere Sortierung: erste Seite der alten Reihenfolge wird gezeigt | `SqlResultGrid` | 4 | – | fast ohne Wirkung |
| X2 | Überholter Block wird trotzdem übernommen | `SqlResultGrid` | 4 | – | C6 |
| X3 | Nach der ersten Seite gilt alles als geladen | `SqlResultGrid` | 4 | `A_later_block_still_loading_stops_when_the_resu…` | nein |
| X4 | Spätere Seiten ohne die Sortierung gelesen | `SqlResultGrid` | 4 | – | C6 |
| X5 | Spätere Seiten beginnen wieder bei Zeile 0 | `SqlResultGrid` | 4 | – | C6 |
| X6 | „Alle laden“ ohne die gezeigte Sortierung | `SqlResultGrid` | 4 | – | C6 |
| X7 | „Alle laden“ liest von vorn (Zeilen doppelt) | `SqlResultGrid` | 4 | – | C6 |
| X8 | Neu gelesener erster Block zählt Zeilen doppelt | `SqlResultGrid` | 4 | – | C6 |
| X9 | Verdrängte Blöcke: Teil der Zeilen gilt als alle (Sortieren verliert Zeilen) | `SqlResultGrid` | 4 | – | C6 |
| X10 | Gehaltene, unvollständige Zeilen: Fuß sagt „alle“ | `SqlResultGrid` | 4 | – | C6 |
| F1 | Fuß ohne „≥“ bei nicht vollständigem Ergebnis | `ResultFooter` | 4 | – | C6 |
| F2 | PlSqlOutput sagt nicht, dass die Ausgabe abgeschnitten ist | `PlSqlOutput` | 3 | – | C12 |
| F3 | WriteOutcome: „zurückgenommen“ erscheint als „beendet“ | `WriteOutcome` | 3 | – | C12 |

## Teil D – Doku und Regeln

| # | Vorschlag |
|---|---|
| D1 | `oracle.md`: ODP.NET wirft bei Objekttypen und Collections ohne Mapping `InvalidOperationException` (ORA-50071), `VECTOR` kommt als `float[]`; ROWID sortiert Oracle nicht nach ASCII; Oracle 23 maskiert das Passwort in ORA-03049 selbst (gemessen). |
| D2 | `SqlSplitter.cs:43`: „`CREATE` is reserved, it never continues one“ stimmt für Systemrechte nicht (A7). |
| D3 | `LinqView.razor:309` „mounted again (workspace switch)“: Ein Workspace-Wechsel baut die Ansicht nicht mehr ab. |
| D4 | Backlog: `bugs.md` zu `DELETE` ohne `FROM` (A33); `tests-tools.md` zu A22 nach dem Urteil in B2. |
| D5 | `flows.md`, sql-run: Startpunkte ergänzen (`shortcuts.js`, `ValueInput`, `OracleParameters`, `TriggerDdl`, `ErrorReport`/`ErrorDialog`, `TabFrame`); Größe rund 11.000 Zeilen. |
| D6 | Skill `deep-review`: frische Worktrees brauchen vor dem ersten Lauf `dotnet restore` für `src/FerretSharp.App`, sonst ist `ThirdPartyNoticesTests` rot. |

## Nicht bestätigt

- **QG2** (Oracle nennt das Passwort im Fehlertext, der ungeschwärzt in Log, Verlauf und Dialog geht): gemessen mit vierzehn Statements auf Oracle 23.26. Wo die Meldung die Stelle zitiert (ORA-03049), steht dort `IDENTIFIED BY ******`; die übrigen Meldungen (meist ORA-00922) nennen das Passwort nicht. Andere Versionen sind nicht geprüft.
- **QG3**, Teil „EF lässt das `;` in der Unterabfrage stehen“: nicht gemessen; `SqlQueryRaw` und `ExecuteSqlRaw` mit zwei Statements trifft es unabhängig davon.

## Fragen an den Nutzer

1. **Umfang:** alles in einem Paket R17 (Teil A bis D)? Vorschlag: ja, B1 bis B3 zuerst, weil sie neun Befunde tragen. Damit wäre auch A22 entschieden (B2, ohne die Ergebnis-Abbildung).
2. **A11, Skript aus einer Zelle bei belegtem Tab:** neuer, nicht verbundener Tab mit den neuen Werten (wie heute bei abweichendem Text) oder nur eine Meldung und nichts ändern? Vorschlag: neuer Tab; er wartet, bis der laufende die Session freigibt.
3. **A17, Passwörter in PL/SQL:** in Blöcken und `CALL` alle Literale maskieren, wenn ein Name mit `CREDENTIAL`, `PASSWORD`, `PASSWD` oder `SET_AUTHENTICATION` vorkommt oder ein Literal `IDENTIFIED BY` enthält? Ein solcher Eintrag lässt sich dann nicht mehr unverändert aus dem Verlauf starten. Vorschlag: ja.
4. **A15, nach DDL:** den Tab nach dem letzten Statement freigeben, während das Schema neu gelesen wird, oder gesperrt lassen und es anzeigen? Vorschlag: freigeben.
5. **A21, `NO FLASHBACK ARCHIVE`:** ablehnen wie `PURGE` und `DROP FLASHBACK ARCHIVE`? Vorschlag: ja.

## Entscheidungen des Nutzers (2026-12-23)

„Vorschläge übernehmen und als R17 umsetzen“, also:
1. Alles in **einem** Paket R17 (Teil A bis D), B1 bis B3 zuerst; A22 aus 3.76.0 ist damit entschieden (B2, ohne die Ergebnis-Abbildung).
2. A11: Skript aus einer Zelle bei belegtem Tab öffnet einen neuen, nicht verbundenen Tab mit den neuen Werten.
3. A17: In Blöcken und `CALL` alle Literale maskieren, wenn ein Name mit `CREDENTIAL`, `PASSWORD`, `PASSWD` oder `SET_AUTHENTICATION` vorkommt oder ein Literal `IDENTIFIED BY` enthält; der Eintrag läuft dann nicht mehr unverändert aus dem Verlauf.
4. A15: Der Tab ist nach dem letzten Statement frei, während das Schema neu gelesen wird.
5. A21: `ALTER TABLE … NO FLASHBACK ARCHIVE` ablehnen.

## Anhang – Landkarte (Snapshot 9f55d296)

### Kern: Typen und Zustände
- `SqlTab`: `Text`, `Variables` (`SqlVariable`: Name, Typ, Wert als Text), `Results` (`ResultShelf`), `ValuesFrom`, `RunOnOpen`, `Script`. `LinqTab`: `Code`, `Variables`, `LastRun` (`LinqRunResult`), `SelectedCommand`.
- `SqlTokenizer` → `SqlSplitter` (`SqlStatement`: Text, Start, Length) → `SqlClassifier`/`SqlAnalysis` (`SqlStatementInfo`: Art, `IsQuery`/`Writes`/`IsDdl`/`IsPlSql`, `AffectsAllRows`, Binds, `BindUses`, Tabellen, `Rejection`, `BlockProblem`).
- `SqlScriptPlan`: Statements geprüft und gebunden **oder** ein `PlanProblem`; `FollowColumnsAsync` macht Text-Binds national; `NeedsConfirmation`.
- `SqlBinds`: `Reconcile`, `SuggestLoaded`/`SuggestAsync`, `Bind` (→ `QuerySpec` mit `QueryParameter`), `FollowColumnsAsync`. `ScriptRun.Prepare`/`ScriptTargetRun.Of`: Werte eines Skripts aus Zelle oder Agent.
- `SqlView`: `_starting` → `_columns` (Typen lesen) → `_confirm` → `_rollingBack` → `_running`/`_current`; `Busy` = `_starting || _running || _confirm`. `_error`/`_notice`/`_needsUnlock`/`_withoutCommit` für den letzten Start.
- `LinqView`: `_running` mit `RunPhase` Translating → Reading | Writing; `_confirmWrite`; `_query`/`_firstPage`/`_failure`/`_written`.
- `StatementRunner`: ein Statement → `StatementOutcome` (Seite | Schreibvorgang | PL/SQL | DDL | Fehler | abgelehnt | abgebrochen); Matrix in `WorkspaceEditing.TryBegin`.
- `SqlRun` (ein Statement mit Ergebnis) → `ResultShelf`: letzter Lauf | behalten | losgelassen; `HeldRows` = eingefrorene Zeilen. `SqlRunEnd`: was danach folgt.
- `SqlResultGrid`: `_firstPage` → Blöcke (`RowBlocks`, `Bridge.Loads`), `_rowsLoaded`, `_allLoaded`, `_dataAsOf`, `Status` (`SqlGridStatus`); `ResultOrder`: Reihenfolge der Abfrage | im Speicher | über die Datenbank (`SqlResultOrder`).
- ModelHost: `LinqConsole` (Roslyn-Skript) mit `ContextFactory`, `CommandCapture`, `ScriptGuard` → `LinqProtocol` → `LinqConsoleHost` → `LinqConsoleService` (ein Lauf zur Zeit).

### Gemeinsame Enden
- **(S) Start im SQL-Tab:** `StartOnceAsync` → `PrepareAsync` (`getRunContext`: Text, Auswahl; `FollowBinds`) → `StartAsync` → `TypesKnownAsync` → `SqlScriptPlan.Prepare` → `NationalBindsAsync` → Problem | Bestätigung | (X).
- **(X) Ausführen:** `ExecuteAsync` (`AppWork.BeginRun`, `Results.StartRun`) → je Statement `RunOneAsync` → `StatementRunner.ReadAsync`/`WriteAsync`/`PlSqlAsync`/`DdlAsync` → (O) → `Results.Add` → `FinishAsync` bzw. `FinishAfterErrorAsync`.
- **(O) Oracle:** Lesen `WorkspaceManager.ReadSqlAsync` → `OracleDataAccess.ReadSqlAsync` → `OracleSession.ExecuteReaderAsync` (`GuardReadOnly`). DML `ExecuteAsync` → `OracleDataEditor.ExecuteCoreAsync` (Savepoint) → `ExecuteNonQueryAsync`. PL/SQL `ExecutePlSqlAsync` → `OracleSession.PlSql`. DDL `ExecuteDdlAsync` → `RunDdlAsync`/`CreateTriggerAsync` → `OracleSession.ExecuteDdlAsync` (`HoldForDdlCoreAsync`).

### Eintrittspunkte
1. **Ein Statement** (Ctrl+Enter, F5, Knopf; `ShellActions`, `SatelliteActions`, Palette → `TabCommand.ApplyFilters`/`Refresh`): `RunAsync` → `RunCoreAsync` (`SqlScript.StatementAt`) → (S).
2. **Skript** (Alt+X, Knopf, Palette, `SatelliteActions` → `TabCommand.RunScript`): `RunScriptCoreAsync` (`StatementsIn`) → (S).
3. **Start aus einer Zelle** (WP-84): `GridContextMenu` → `TabView.RunScriptAsync` → `ScriptCellLaunch.PrepareAsync`/`StartAsync` → `ShellState.OpenScriptRun` → `RunOnOpen` bzw. `TabCommand.RunFromCell` → `RunFromCellCoreAsync` (`ScriptTargetRun.IsReadOnly`) → (S).
4. **„Ohne COMMIT ausführen“**: `_withoutCommit` → `RunWithoutCommitAsync` → `StartAsync`.
5. **Bestätigung**: `ConfirmDialog`/`DdlStatementList`/`DdlWarnings` → `ConfirmAsync` → bei DDL `DiscardAsync` → `StatementRunner.DiscardTransactionAsync` → `WorkspaceEditing.RollbackTransactionAsync` → (X); Abbrechen des Dialogs.
6. **Abfrage** im Lauf: `ReadAsync` → (O) → erste Seite → `ResultPane`/`SqlResultGrid.StartAsync`.
7. **DML** im Lauf: `WriteAsync` (`TryBegin(Statement)`) → (O) → `NoteStatement`, `WriteOutcome`/`FateOf`.
8. **PL/SQL und CALL** im Lauf: `PlSqlAsync` → (O) → `TransactionEndedOutside`, `PlSqlOutput`.
9. **DDL** im Lauf: `DdlAsync` (`WhenCheckedAsync`) → (O) → `LockOfAsync`, `TriggerCompileException`, Schema neu.
10. **Abbrechen**: `RunProgress` → `_cts`; `_columns`; `_stopAfterRollback`; `_loadingAll`; LINQ `_cts`; „Session trennen“ (`WorkspaceLifecycle.ResetSessionAsync`).
11. **Ansicht oder Session weg**: Tab schließen, Tab-Fenster, Verschieben (`AppWork.BeginRun`), Trennen, Verbindungsverlust, Neuverbinden; `DisposeAsync`/`Dispose`; `escaped` → `FinishAfterErrorAsync`.
12. **Verlauf**: `StatementRunner.LogAsync` → `SqlHistoryStore.AddAsync` (`SqlRedaction.Redact`, `WithoutValues`); zurück `SqlHistoryPanel` → `AdoptAsync` (Text und Variablen).
13. **Weitere Seiten**: AG Grid → `GridBase.GetRows` → `GetRowsCoreAsync` (Abfrage neu ausgeführt, `skip`).
14. **Sortieren**: Klick/Kopfmenü → `ResultOrder.Apply` → im Speicher (`RowOrder`) oder `SqlResultOrder.Sorted`.
15. **„Alle Zeilen laden“**: `LoadAllAsync` → `SqlResultGrid.LoadAllAsync` → `HeldRows.With` → `Results.Update`.
16. **Behalten, loslassen, schließen, umbenennen, auswählen** (Knöpfe, `TabCommand.KeepResult`): `Keep`/`ToggleKeep`/`Release`/`CloseResult`/`SelectRun` → `ResultShelf`; `NoteTransaction`.
17. **„In den Editor übernehmen“**: `TakeToEditorAsync` (`SqlScript.Find`/`InsertionPoint`/`Insert`).
18. **Variablen**: `SqlVariablesEditor` → `SetVariables`; `FollowBinds`/`SuggestTypesAsync` beim Tippen; `Reconcile`.
19. **Skriptdatei**: `OpenScriptIn` (Explorer, Palette), `InsertScriptAsync`, `ReloadAsync`, Speichern → `ScriptHeaders.Apply`/`AddTo` ändern Text und Variablen (auch während eines Laufs).
20. **SQL von der App**: `OpenSql` (`TabView`, `QueryDesignPanel`, `DdlDraftPanel`, `TableMenuBody`, `PlSqlMenuBody`; Variablen über `SqlBinds.FromParameter`), `OpenSqlIn` (`AppStatementsPage`, `ServerLoadStatementDialog`, `SchemaComparePage`, `AddColumnsMenuItems`; wartet auf die Verbindung).
21. **SQL vom Agenten**: `AgentToolbox.Ui` → `AgentUiInbox` → `WorkspaceLifecycle.Agent` (`OpenForAgent`, läuft nicht von selbst). `AgentToolbox.Scripts.run_script` nutzt nur `ScriptRun`/`SqlBinds`.
22. **Wiederherstellen**: `SqlTabState`/`LinqTabState` → `SqlTab.Restore`/`LinqTab.Restore`; Ansicht neu gemountet (Workspace-Wechsel, Tab-Fenster): Ergebnisse aus `Results`, LINQ liest mit `ShowCommandAsync` neu.
23. **LINQ ausführen** (Ctrl+Enter, F5, Knopf): `LinqView.RunAsync` → `RunningAsync` → `LinqConsoleService.RunAsync` → `LinqConsoleHost` → ModelHost → `LinqRunResult` (Diagnosen, unbekannte Namen, Kommandos) → `ShowCommandAsync` → `LinqStatements.ToQuery` → `StatementRunner.ReadAsync`.
24. **LINQ-Kommando wählen**: `SelectCommandAsync` → `ShowCommandAsync`.
25. **LINQ schreiben**: Knopf → `RequestWriteAsync` (Prod: `_confirmWrite`) → `WriteAsync` → `StatementRunner.WriteAsync` → `FinishAsync`.
26. **LINQ-Code von außen**: `OpenLinq` (`LinqMenu`, `QueryDesignPanel`, `TableMenuBody`), `AdoptDeclarationsAsync`.
27. **Fehlertexte und Marker**: `MarkAsync` (`LocateError`, `TriggerDdl.ErrorOffset`), `ShowError`, `QueryErrorLog`, `Notify`.

### Vollständig zu lesen (rund 8.750 Zeilen)
Core/Query/SqlEditor: `SqlBinds` 277, `SqlBindLists` 120, `SqlClassifier` 219, `SqlAnalysis` 688, `SqlDetailReads` 65, `SqlDmlTarget` 205, `SqlPlSql` 138, `SqlRedaction` 298, `SqlResultOrder` 94, `SqlScript` 69, `SqlScriptPlan` 175, `SqlSplitter` 352, `SqlTokenizer` 225.
Core: `Scripts/ScriptRun` 101, `Scripts/ScriptTargetRun` 137, `ClrModel/Host/LinqConsoleHost` 332, `ClrModel/Host/LinqConsoleService` 504, `ClrModel/Host/LinqProtocol` 90, `ClrModel/LinqStatements` 86, `Data/RowOrder` 104, `Oracle/StatementGuard` 102, `Oracle/OracleSession.PlSql` 233, `Workspaces/SqlHistory` 52.
ModelHost: `LinqConsole` 428, `CommandCapture` 107, `ContextFactory` 140, `ScriptGuard` 173.
UI: `State/Workspaces/StatementRunner` 384, `State/Tabs/ResultShelf` 237, `State/Tabs/SqlRunEnd` 37, `State/Scripts/ScriptCellLaunch` 87, `State/Grid/ResultOrder` 106, `Components/Grid/GridBase` 164; `Components/Sql/`: `LinqView` 612, `SqlResultGrid` 855, `ResultPane` 102, `ResultFooter` 107, `ResultHeader` 92, `RunProgress` 277, `PlSqlOutput` 66, `WriteOutcome` 34, `SqlVariablesEditor` 73.

### Geteilte Dateien, nur die genannten Teile vollständig (rund 2.300 Zeilen)
- `UI/Components/Sql/SqlView.razor`: 1–535, 779–1375, 1389–1656, 1702–1741, 1755–1772 (nicht: Hover, Marker, Hinweise, Vervollständigung, Formatieren).
- `UI/Components/Sql/SqlView.Scripts.cs`: 113–135, 318–336, 366–395, 476–535 (was Text und Variablen ändert).
- `UI/State/Tabs/WorkspaceTab.cs`: 148–285, 503–563. `UI/State/Shell/ShellState.Tabs.cs`: 375–522. `UI/State/Shell/ShellState.Pending.cs`: 140–170. `UI/State/Shell/ShellActions.cs`: 60–182. `UI/State/Tabs/SatelliteActions.cs`: 20–81.
- `UI/State/Workspaces/WorkspaceEditing.cs`: 40–330 (`WriteFate`, `WorkKind`, `WriteRun`, `TryBegin`), 470–500, 690–760, `NoteStatement`. `WorkspaceLifecycle.cs`: 100–125, 180–200. `WorkspaceLifecycle.Schema.cs`: 75–120, 280–310. `WorkspaceLifecycle.Agent.cs`: 95–110. `AppWork.cs`: `BeginRun`.
- `UI/State/Shell/DbCalls.cs`, `QueryErrorLog.cs`; `UI/Components/Ddl/DdlStatementList.razor`, `DdlWarnings.razor`; `UI/Components/Sql/SqlHistoryPanel.razor`.
- `UI/Components/Sql/MonacoEditor.razor`: 235–345; `wwwroot/js/monaco.js`: `getRunContext`, `setOffsetMarkers`, Melden des Textes (entprellt); `wwwroot/js/grid.js`: Datenquelle und Sortieren, soweit das Ergebnis-Grid sie nutzt.
- `Core/Oracle/OracleDataAccess.cs`: 78–215, 593–719 (`ReadValue`; im Leseweg-Review gelesen, hier nur, was freie Abfragen anders machen). `OracleDataEditor.cs`: 215–480. `OracleSession.cs`: 195–300, 470–530. `OracleSession.Transactions.cs`: 60–150, 180–350.
- `Core/Workspaces/WorkspaceManager.cs`: 535–600. `Core/Workspaces/HistoryFileStore.cs`. `Core/Workspaces/Workspace.cs`: `SqlTabState`, `LinqTabState`, `Normalized`. `Core/Data/DataModel.cs`: `SqlColumn`, `SqlPage`. `Core/Scripts/ScriptHeader.cs`: 440–495 (`Apply`, `AddTo`, `ParametersOf`), 515–557.
- `Core/Agent/AgentToolbox.Scripts.cs`: 75–147. `ModelHost/Program.cs`: Annahme und Ablauf eines Laufs.

### Von den Agenten ergänzt
- Tasten mit dem Fokus **außerhalb** des Editors (Variablenfeld): `wwwroot/js/shortcuts.js` (A2). Letzte Stationen eines Werts: `ValueInput`, `OracleParameters`.
- `SqlResultGrid.ReadRowsAsync` (markierte, nicht geladene Zeilen) führt die Abfrage ebenfalls neu aus (A8).
- Commit und Rollback aus Statusleiste und Kürzel zwischen den Statements eines Skripts (A12); „Session trennen“ aus Statusleiste und Verlassen-Dialog.
- `TabFrame` „Neu laden“ nach einer Ausnahme: Ansicht neu, Tab-Zustand alt (A18). „Geschlossenen Tab wieder öffnen“.
- Senken für Statement und Meldung: `ErrorReport`, `ErrorDialog`, `LoggedErrors`, `NoticeHistory`; `TriggerDdl` vollständig.

### Nicht gelesen
Von keinem Agenten vollständig: `ModelHost/Program.cs`, `LinqConsoleHost`, `SqlDetailReads`, `HistoryFileStore`, `SatelliteActions`, `ShellActions`, `AppWork`, Teile von `OracleSession*`, `grid.js` und `monaco.js` außer den genannten Funktionen. Frühere Reviews und Protokolle wurden überwiegend durchsucht, nicht ganz gelesen.
