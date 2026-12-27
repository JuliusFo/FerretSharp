# Tiefen-Review SQL-Werkzeuge 3.84.0 (2026-12-27)

Der Ablauf wurde noch nie vollständig gelesen: Skriptdateien (öffnen, speichern, außen geändert, aus einer Zelle gestartet), die Hilfe beim Schreiben (Vervollständigung, Hinweise, Marker, Hover), Formatieren, die Herkunft von Ergebnisspalten und Ausführungspläne. Auftrag des Nutzers: drei Tiefen-Reviews über Nacht für Bereiche, die noch keines hatten, je ein PR, kein Merge.

**Grenzen und Invarianten sind ein Vorschlag, nicht bestätigt.** Sie stehen in `.claude/skills/deep-review/flows.md` (`sql-tools`).

Zwei Agenten nach Bereich, nur lesend, am Stand `717c713d` (3.84.0 plus Unreleased):
- **TF** – Skriptdateien
- **TE** – Hilfe im Editor, Formatieren, Herkunft, Pläne

**Belege:**
- **Gemessen** = gegen Oracle 23 in einem eigenen Container.
- **Test** = ein Test für den Fall ist dazugekommen.
- **Am Code** = im Code nachgeprüft, nicht ausgeführt.

Schwere: **S** falsche Daten, Datenverlust, Sicherheitslücke, Hänger · **M** falsches Verhalten in realistischen Fällen · **K** Kleinkram.

**Ergebnis:** 2× S, 11× M, 10× K, ein Verdacht nicht bestätigt (A21). Alle behoben; A20 nur nach Oracles Doku, weil Oracle Free nichts parallel ausführt. Umgesetzt als R31 (Branch `wp/r31-review-sql-tools`, Protokoll `docs/work-packages/r31-review-sql-tools.md`, Release 3.85.0).

## Invarianten

| # | Invariante (Vorschlag, nicht bestätigt) | Ergebnis vor R31 |
|---|---|---|
| 1 | Speichern ersetzt nie ungefragt, was jemand anders geschrieben hat | **Verletzt:** A1, A2; Rand A6, A7, A8 |
| 2 | Eine Datei behält Kodierung, Umbrüche und jedes Zeichen, das der Nutzer nicht geändert hat | Lücke: A9; A5 |
| 3 | Aus einer Zelle bekommt ein Skript genau die Werte der markierten Zeilen, und nichts Schreibendes läuft von selbst | Das Zweite hält. Lücke: A4, A12 |
| 4 | Formatieren ändert nichts an der Bedeutung | Lücke: A13 |
| 5 | Vorschläge, Hinweise und Marker nennen, was Oracle dort auflöst; unsicher heißt still | Lücke: A15, A16, A18, A22 |
| 6 | Herkunft und Pläne sagen, was wahr ist, oder nichts | Herkunft hält. Pläne: A14, A17, A20, A24 |
| 7 | Tippen wartet nie; alles hat eine Grenze | Lücke: A3, A11, A19, A23 |

## Teil A – Befunde

Orte ab `src/`: `Core` = `FerretSharp.Core`, `UI` = `FerretSharp.UI`.

### Schwer

| # | IDs | Ort | Befund → Lösung | Beleg | Stand |
|---|---|---|---|---|---|
| A1 | TF1 | `UI/Components/Sql/MonacoEditor` (`SetTextAsync`), `SqlView.Scripts` | **Nach dem Start überschrieb das nächste Speichern still einen `git pull`.** Lud der Tab die geänderte Datei nach, bevor Monaco stand, ging der neue Text verloren: Der Editor zeigte den alten, der Tab hielt ihn für den der Datei.<br>→ Ein Text, der vor dem Editor kommt, wird gemerkt und nach dem Anlegen gesetzt. | Test | behoben |
| A2 | TF2 | `SqlView.Scripts` | **„Gibt es nicht mehr“ stand auch an vorhandenen Dateien, und Speichern ersetzte sie ohne Frage:** in Ordnern über der Listengrenze immer, und nach „Meine behalten“, wenn die Datei zwischendurch weg war (Branch-Wechsel).<br>→ Gefragt wird die Datei selbst, nicht die Liste. „Neu anlegen“ ersetzt nie, sondern fragt. | Test | behoben |

### Mittel

| # | IDs | Ort | Befund → Lösung | Beleg | Stand |
|---|---|---|---|---|---|
| A3 | TF3 | `Core/Scripts/ScriptLibrary` | **Alle zehn Sekunden öffnete die Liste jede Datei der Freigabe,** nur um zu sehen, ob sie ein Link ist. → Nur, was einer sein kann. | am Code | behoben |
| A4 | TF4 | `UI/State/Scripts/ScriptCellLaunch` | **Aus einer View ohne Schlüssel bekam ein Listen-Parameter nur die angeklickte Zeile,** alle anderen galten als dieselbe. | Test | behoben |
| A5 | TF5 | `Core/Scripts/ScriptFiles` | **Über 1 MB ließ sich ein Skript speichern und danach nie wieder öffnen.** → Vorher ablehnen. | Test | behoben |
| A13 | TE1 | `Core/Query/SqlEditor/SqlFormat` | **Formatieren änderte die Schreibweise dort, wo Oracle sie liest:** Schlüssel in `JSON_TABLE`/`JSON_OBJECT` (Spalten wurden still NULL) und Kennwörter ohne Anführungszeichen.<br>→ Dort bleibt sie, wie sie war. | gemessen, auch in `NESTED … COLUMNS`: `(name)` liefert `x`, `(NAME)` nichts | behoben |
| A14 | TE2 | `Core/Query/ExecutionPlan` (`WithStatistics`) | **Der tatsächliche Plan lief ohne den Hint des Nutzers** (`/*+FULL(k)` ohne Leerzeichen, `--+`). | Test | behoben |
| A15 | TE3 | `SqlCompletion.TypedAt`, `monaco.js` | **Ein Vorschlag in `"…"` oder hinter `$`/`#` ergab kaputtes SQL** (`""Auftrag"`, `KUNDE#KUNDE#NR`). → .NET sagt, was ersetzt wird; in Anführungszeichen immer der genaue Name. | Test, in der App geprüft (Protokoll) | behoben |
| A16 | TE4 | `SqlCompletion`, `SqlNames.UsesFrom` | **`k.` bot die Spalten der ersten Tabelle im Text,** auch im anderen Zweig eines UNION, für eine CTE und über einen Datenbank-Link. → Die Tabelle der eigenen Abfrage. | Test | behoben |
| A17 | TE5 | `ExecutionPlan.IsMisestimate` | **Nie gelaufene Planschritte galten als Fehlschätzung.** | Test | behoben |
| A18 | TE6 | `SqlAnalysis`, `SqlNameMarkers`, `SqlNames` | **Falsche Warnungen „Tabelle nicht im Schema-Cache“:** CTE hinter `SEARCH`/`CYCLE`, `FROM FIRST`, `TRANSLATE … USING`, `RECYCLEBIN` und andere, `schema.package.funktion(…)`. | Test | behoben |
| A19 | TE7 | `SqlNames.ColumnComparedWith`, `SqlView` | **Eine lange IN-Liste hielt nach jeder Tipp-Pause die Oberfläche an** (Aufwand mit dem Quadrat der Länge, im UI-Thread). → Ein Durchgang, auf dem Threadpool. | Test (Aufwand) | behoben |
| A20 | TE10 | `ExecutionPlan.NotRun`, `PlanTable` | **In parallelen Plänen erschienen die Schritte der PX-Server als „nicht gelaufen“.** → Nicht mehr so genannt; die Zahlen bleiben die des Koordinators. | nach Oracles Doku, nicht messbar | behoben |

### Klein

| # | IDs | Befund | Beleg | Stand |
|---|---|---|---|---|
| A6 | TF6 | Ein zweites Speichern, während das erste noch schrieb, fragte nach einer Änderung „auf der Platte“. → Nacheinander. | am Code | behoben |
| A7 | TF7 | War die Datei beim Prüfen gesperrt (der Pull schrieb noch), wurde die Änderung nie nachgeladen. → Bis zu fünfmal erneut fragen. | am Code | behoben |
| A8 | TF8 | Zwischen Prüfen und Ersetzen lag eine Lücke, und jeder Lesefehler galt als „Datei fehlt“. → Direkt vor dem Ersetzen noch einmal vergleichen; nur „nicht gefunden“ heißt fehlt, eine Datei in Arbeit wird nicht halb gelesen. | Test | behoben |
| A9 | TF9 | Ungültige Bytes in einer Datei mit BOM wurden beim Speichern zu „�“, Seitenvorschub und Unicode-Trenner zu Zeilenumbrüchen. | Test | behoben |
| A10 | TF10 | Scheiterte das Speichern, nachdem der Tab geschlossen war, erfuhr es niemand. → Meldung. | am Code | behoben |
| A11 | TF11 | Speichern konnte ohne Grenze auf das Dictionary warten. → Höchstens 2 s. | am Code | behoben |
| A12 | TF12 | Der Wert einer CHAR-Zelle an `@param … text` fand nichts. → Als CHAR gebunden. | gemessen: 0 Zeilen mit VARCHAR2-Bind | behoben |
| A21 | TE12 | Verdacht: falsche Herkunft bei einer Unterabfrage ohne Alias. | gemessen: ODP.NET nennt dort keine Tabelle | kein Fehler, Test hält es fest |
| A22 | TE8 | Enum-Hinweis und Hover nahmen bei einer Spalte ohne Alias die falsche Tabelle (Unterabfrage, CTE, nicht lesbare Tabelle). → Still. | Test | behoben |
| A23 | TE9 | Eine nicht lesbare Tabelle nahm die ganze Vervollständigung weg, eine langsame hielt sie ohne Grenze auf. | Test | behoben |
| A24 | TE11 | Adaptive Pläne zeigten geschätzt beide Zweige ineinander; die Textform kennzeichnete nicht Gelaufenes nicht. → Wie DBMS_XPLAN. | gemessen: neun Zeilen in `PLAN_TABLE` für einen Plan aus vier | behoben |
