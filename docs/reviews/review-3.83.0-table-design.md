# Tiefen-Review Tabellen-Designer und Rollout 3.83.0 (2026-12-24)

Auftrag des Nutzers (2026-12-24): `/deep-review` mit „Schlag was vor, was noch sinnvoll wäre“, dann „Designer und Rollout“ und zu Grenzen, Invarianten und Blickwinkeln: „Okay, du kannst loslegen. […] Nachdem du die Befunde geprüft hast, setze die beste Lösung direkt selbstständig um. Das ganze auch (iterativ) bei den anschließenden Code-Reviews.“ Der Ablauf wurde noch nie vollständig gelesen; Schreibweg und SQL-Lauf hatten ihn ausdrücklich ausgelassen. Er reicht von jedem Weg, in der Oberfläche die Struktur einer Tabelle zu ändern, über Entwurf, Prüfungen, DDL und Bestätigung bis zur geänderten Tabelle, dazu der ganze Rollout auf andere Verbindungen.

Zuerst entstand eine **Landkarte** (Anhang): 23 Eintrittspunkte, rund 9.200 Zeilen vollständig, dazu etwa 1.500 aus geteilten Dateien. Dann lasen vier parallele Agenten nach Blickwinkel, nur lesend, auf `cc424bda` (3.83.0 plus Unreleased mit R13 bis R17):
- **DD** – Daten
- **DS** – Zustand und Wettläufe
- **DG** – Sperren, Prod, Sicherheit
- **DT** – Tests, mit einer Mutations-Stichprobe in einer eigenen Kopie

Doppelte Befunde sind zusammengeführt (alle IDs genannt). **Gemessen** = gegen Oracle 23.26 in einem eigenen Container. **Nachgeprüft** = von Hand im Code bestätigt. **Nachgestellt** = ein Test zeigt das falsche Verhalten; diese Tests sind Teil von R18 und vor dem Fix rot. In der laufenden App wurde für das Review nichts geprüft.

**Stand:** Der Nutzer hat die Umsetzung vorab freigegeben („setze die beste Lösung direkt selbstständig um“). Umgesetzt als R18 (Branch `wp/r18-review-table-design`, Protokoll `docs/work-packages/r18-review-table-design.md`, Release 3.84.0). Was dabei Geschmackssache war, steht am Ende unter „Ohne den Nutzer entschieden“ – dort gilt: Vorschlag, nicht bestätigt.

Schwere: **S** falsche Daten, Datenverlust, Sicherheitslücke, Hänger · **M** falsches Verhalten in realistischen Fällen oder klare Wartungslast · **K** Kleinkram.

## Invarianten

| # | Invariante (bestätigt am 2026-12-24) | Ergebnis |
|---|---|---|
| 1 | Das DDL sagt genau, was der Entwurf zeigt | Der erste Lauf hält, bis auf Ränder (A9, A24, A25). Der Rest nach einem halben Lauf nicht: **A1**, A5 |
| 2 | Was Oracle sicher ablehnt, ist vorher ein Problem; Ungewisses ist eine Warnung | hält nicht: A9, A10, A18, A23, A24, A26–A29; Rand A33, A40, A41 |
| 3 | Es läuft genau das Bestätigte, auf dieser Verbindung und diesem Workspace, einmal | hält nicht: **A2**, **A4**, A15, A21. Schemaweg und Sperre halten auf allen Wegen |
| 4 | Danach ist klar, was lief; der Rest enthält nur, was fehlt; kein Entwurf verschwindet still | hält nicht: **A1**, **A2**, A5, A11–A14, A16, A17, A19, A30, A31; Rand A32, A34–A36, A39 |
| 5 | Andere Verbindungen bekommen die Absicht, geplant gegen ihre eigene Tabelle | hält nicht: **A3**, A7, A8, A21, A23; Rand A42. Quelle, Tablespaces und Vorlage des Ziels halten |
| 6 | Rollout nur auf angehakte, bestätigte Ziele, die Quelle zuerst; Entsperrtes wird wieder gesperrt | Reihenfolge und Quelle halten. Nicht: **A4**, A6, A20; Rand A37 |
| 7 | Namen und Texte nur gequotet oder als Literal; auf Prod kein Literal im Log | Log, Verlauf, Vorlagen und Dateinamen halten. Nicht: A24; Rand A41 |

Vier Ursachen tragen die meisten Befunde:
- **Der Rest wird aus Namen geraten**, statt aus dem abgeleitet, was lief (A1, A3, A5, A30, A31).
- **Die Bestätigung hält zu wenig fest**: Sie zeigt den laufenden Plan bzw. nur das Ziel (A2, A4, A14, A15).
- **Entwurf und Dictionary werden in zwei Schreibweisen verglichen**: neue Namen gegen alte, `NULL` als Text, Identity als Default (A8, A9, A10).
- **Was nicht gelesen wurde, gilt als in Ordnung** (A6, A7, A12, A18, A23).

## Ohne Befund geprüft (Auszug)

- **Schemaweg:** Ein gesperrter Workspace führt nie DDL aus (`WorkspaceManager`, `OracleDataEditor`, `OracleSession` prüfen je selbst). Abgelehntes DDL stoppt vor dem ersten Statement und vor dem Rollback; eine nach der Bestätigung begonnene Transaktion führt zur Ablehnung, nicht zum stillen Commit.
- **Reihenfolge** der Stufen in `DdlScript`, Ketten und Tausch von Namen im ersten Lauf, BYTE/CHAR, Scale, Kommentare und Hochkommas, das Ersetzen eines Checks (neu vor alt).
- **Rollout:** Die Quelle läuft zuerst, ohne ihren Erfolg startet kein Ziel, ein zweiter Start wird abgewiesen, ein neu geprüftes Ziel läuft nicht mit dem alten Plan. Die gemerkte Auswahl hakt nur an; `connection-groups.json` von Hand geändert richtet nichts an.
- **Sicherheitsdurchgang:** Kein Weg gefunden, auf dem ein Text aus Datenbank A auf Datenbank B ein zweites oder andersartiges Statement wird. Die Audit-Vorlage muss genau ein Trigger-Statement mit ihrem Namen sein. Fehlertexte kommen nur als Text ins WebView. Der Dateiname beim Speichern ist bereinigt.
- **Log und Verlauf:** DDL auf Prod ohne Text-Literale, vom Fehler nur Codes; der Rollout maskiert nach dem Profil des Ziels.
- **Widerlegt (gemessen):** `INTEGER` ↔ `NUMBER(38)` geht mit Daten; `DEFAULT ON NULL FOR INSERT AND UPDATE` überlebt einen neuen Default; Oracle 23 benennt auch die Basisspalte einer virtuellen Spalte um.

## Teil A – Fehler und Sicherheit

Pfade ab `src/`; `TD` = `Core/Design/TableDesign*.cs`, `TR` = `Core/Design/TableRollout.cs`, `Draft` = `UI/State/Schema/TableDesignerDraft.cs`, `RS` = `UI/State/Schema/RolloutService.cs`, `RP` = `UI/State/Schema/RolloutPlanner.cs`, `Designer` = `UI/Components/Ddl/TableDesigner.razor`, `Panel` = `UI/Components/Ddl/DdlDraftPanel.razor`, `Runner` = `UI/State/Workspaces/StatementRunner.cs`.

### Schwer

| # | IDs | Ort | Befund | Sicherheit |
|---|---|---|---|---|
| A1 | DS1, DD2 | `Draft` `Rebase` | **Der Rest nach einem halben Lauf kann löschen, was der Lauf gerade gerettet oder angelegt hat.** `Rebase` erkennt nur am Namen, was erledigt ist.<br>• `B` löschen, `A` → `B`, danach scheitert ein Constraint: Der Rest lautet `DROP COLUMN "B"` – das sind die Daten von `A`.<br>• `UK_X` löschen und auf anderen Spalten neu, danach scheitert ein FK: Der Rest löscht den neuen Schlüssel.<br>• Tausch `A` ↔ `B`, gestoppt nach `FS_RENAME_1`: „keine Änderungen“, die Tabelle bleibt halb umbenannt.<br>• Auch ohne Lauf, wenn nur die Ansicht neu gebaut wird (Tab in eigenes Fenster): Tausch, Kette und „löschen + gleichnamig neu“ gehen still verloren.<br>→ Die Schritte tragen, was sie ändern; der Rest entsteht aus den gelaufenen Schritten, ohne Lauf zählt nur der Name in der Tabelle. | nachgeprüft |
| A2 | DS2, DG3 | `Panel:270`, `:496`; `Runner:301`; `Designer:533` | **Es läuft der Plan im Moment des Klicks, nicht der gelesene; ein leerer Plan gilt als Erfolg und verwirft den Entwurf.** „NOT NULL“ anhaken und gleich „Ausführen“: Die Bestätigung ist offen, die Zählung meldet 12 NULL-Werte, der Schritt fällt weg. „Ausführen“ führt nichts aus, meldet Erfolg, der Designer schließt, der Entwurf ist weg, und die Leiste bietet die nie gelaufene Änderung anderen Verbindungen an. War eine Transaktion offen, wurde sie dafür zurückgerollt. Ebenso, wenn die Zieltabelle eines FK nachgeladen wird.<br>→ Schritte beim Öffnen festhalten, beim Klick vergleichen; eine leere Liste ist kein Lauf; solange gezählt wird, gibt es kein „Ausführen“. | nachgeprüft |
| A3 | DD1 | `TR:127–197`, `RS` | **Ein zweiter Rollout-Lauf löscht die neue Spalte samt Daten.** `STATUS NUMBER` löschen und `STATUS VARCHAR2(20)` neu anlegen (der Weg, den der Designer für Typwechsel selbst empfiehlt). Nach dem Lauf auf TEST prüft der Dialog neu, hält die **neue** Spalte für die alte und plant wieder `DROP` und `ADD`; das Ziel bleibt angehakt. Beim nächsten Lauf für PROD löscht TEST die inzwischen gefüllte Spalte. Ebenso „`B` löschen, `A` → `B`“, wenn es dort schon gemacht ist.<br>→ Freigegebene und neu vergebene Namen gesondert erkennen; ist es nicht zu unterscheiden, ein Konflikt; ein erfolgreich gelaufenes Ziel ist nicht mehr angehakt. | nachgeprüft |
| A4 | DG1, DS12 | `RS:541`, `:608–624` | **Der Rollout rollt eine Transaktion zurück, die niemand bestätigt hat.** Die Bestätigung hält Ziel und Plan fest, nicht Workspace und Transaktion. Liegt die Zielverbindung in einem zweiten Fenster und wechselt der Nutzer dort während des Laufs den Workspace, rollt der Rollout dessen offene Arbeit zurück und läuft dort. Auch weitere Schreibvorgänge nach der Bestätigung gehen ungenannt verloren.<br>→ Workspace und gezeigter Stand der Transaktion gehören zur Bestätigung (`EditSummary.IsCoveredBy`, Regel aus ADR 0073); passt es nicht mehr, wird das Ziel ausgelassen und der Grund genannt. | nachgeprüft |

### Mittel

| # | IDs | Ort | Befund | Sicherheit |
|---|---|---|---|---|
| A5 | DD3, DS14 | `Draft`, `DesignColumn.CopyFrom` | **Unberührtes wird Teil des Entwurfs.** `Rebase` kopiert ganze Zeilen: Hat ein anderer Tab `NAME` von 50 auf 100 verlängert, plant der Entwurf `MODIFY … VARCHAR2(50)`; eine woanders gelöschte Spalte kommt als `ADD` zurück. Oracle schreibt Check-Bedingungen beim Umbenennen um (Kommentare fallen weg), der nie angefasste Check gilt dann als geändert (ORA-00904).<br>→ Nur übernehmen, was vom alten Stand abweicht; Verschwundenes nennen. | nachgeprüft, gemessen |
| A6 | DS3, DS13 | `RS:329–397`, `:628` | **Der alte Plan eines Ziels bleibt lauffähig, wenn die Nachprüfung scheitert; die Nachprüfung hängt im Lauf ohne Ausweg.** Nach einem Verbindungsverlust wiederholt der nächste Lauf Statement 1. Auf einem stillen VPN lässt sich das Prüfen nicht abbrechen, eine Ausnahme darin beendet die ganze Schleife.<br>→ Jeder Lauf und jede Prüfung verwirft den Plan; geprüft wird erst nach dem Lauf; ein Fehler betrifft nur sein Ziel. | nachgeprüft |
| A7 | DD7, DS4 | `TR:245`, `RP:141` | **Ein halb fertiges Ziel gilt als „schon da“.** Lief `CREATE TABLE` und scheiterte der FK, vergleicht die Neuprüfung nur Spalten: Schlüssel, Index, Kommentar und Audit fehlen für immer. Ebenso, wenn die Spalte lief, aber nicht die Audit-Tabelle – ein alter Trigger ist dann nach einem Umbenennen ungültig, jede DML dort scheitert.<br>→ Constraints, FK-Indizes und Kommentare mitvergleichen, den Audit-Teil vor der Entscheidung planen. | nachgeprüft |
| A8 | DD6, DD17 | `TR:382` | **„Erledigt“ wird oft nicht erkannt.** Identity (`"O"."ISEQ$$_n".nextval`), PK-Spalten ohne Haken, `DEFAULT ON NULL`, ein entfernter Default (Text `NULL`) und `FLOAT` stehen im Dictionary anders als im Entwurf: „andere Spalten“, falsche Probleme oder ein ewiges `MODIFY`. Ein geänderter, von Oracle benannter Check meldet nach Erfolg einen Konflikt.<br>→ Eine Normalform an einer Stelle. | gemessen |
| A9 | DD4 | `TD` `NullChange` | **NOT NULL, das nur vom Primärschlüssel kommt.** PK löschen und Haken entfernen: `MODIFY (… NULL)` → ORA-01451, der PK ist da schon weg. Nur den PK löschen: Die Spalte ist danach nullable, obwohl der Haken gesetzt blieb. Neue Tabelle, deren FK scheiterte: Der ganze Rest ist gesperrt.<br>→ Den Grund für NOT NULL aus den Constraints ableiten. | gemessen |
| A10 | DD5 | `TD.Constraints` | **Neue Namen werden gegen alte geprüft.** `KUNDE` → `KUNDE_ID` mit neuem FK: Der vorhandene Index wird nicht erkannt → ORA-01408 am Ende des Laufs. Ein UK auf einer umbenannten Spalte → ORA-02261 nach dem Umbenennen. Umgekehrt falsche Probleme bei Selbstreferenz und neuem PK.<br>→ Gegen den Zustand prüfen, den die Tabelle nach den Schritten davor hat. | gemessen |
| A11 | DS6 | `Runner`, `Designer:519` | **„Abgebrochen“ heißt immer „nicht gelaufen“.** Nach „Session trennen“ oder Verbindungsverlust mitten im DDL ist das unbekannt. Das Schema wird dann nicht neu gelesen, der Entwurf bietet alles wieder an.<br>→ Eigener Ausgang „unbekannt“, danach immer neu lesen. | nachgeprüft |
| A12 | DS7 | `SchemaCache.GetDetailsAsync` | **„Erneut prüfen“ und der Rest lesen die Spalten aus dem Cache.** Hat ein Kollege die Spalte schon angelegt, plant der Rollout sie endlos wieder (ORA-01430). Scheitert das Neulesen, liegt der Rest über den alten Spalten.<br>→ Designer und Rollout lesen frisch; scheitert es, sperrt der Designer und nennt den Grund. | nachgeprüft |
| A13 | DS8 | `Designer:640` | **Neue Tabelle, halber Lauf, Schema nicht lesbar:** Der Tab schließt trotzdem, Rest-Entwurf und Fehler sind weg.<br>→ Nur schließen, wenn die Tabelle geöffnet wurde. | nachgeprüft |
| A14 | DS9 | `Designer` | **Der Entwurf bleibt während des Laufs bearbeitbar.** Bei Erfolg gelten die neuen Eingaben als gelaufen: Die Leiste bietet eine Spalte an, die es nicht gibt, der Entwurf selbst ist verworfen.<br>→ Felder bis zum Ende sperren, das Angebot beim Start festhalten. | nachgeprüft |
| A15 | DS10 | `Panel:496` | **Ein Doppelklick in der Bestätigung startet zwei Läufe.** Der zweite wird abgelehnt, räumt aber Fortschritt und „Abbrechen“ des ersten weg. Der SQL-Editor hat dafür eine Wache. | nachgeprüft |
| A16 | DS11 | `Runner:338`, `Panel`, `RS` | **Nach dem letzten Statement zeigt der Fortschritt es weiter als laufend**, bis das Schema gelesen ist (beim Nutzer 12–21 s): „wartet auf andere Sessions“, „Abbrechen“ ohne Wirkung, „Session trennen“ für die falsche Session.<br>→ „Schema wird neu gelesen“. | nachgeprüft |
| A17 | DS15 | `Panel`, `Designer:501` | **Tab während des Laufs geschlossen:** Die übrigen Statements laufen ohne Anzeige weiter, ein Fehler erreicht niemanden.<br>→ Schließen beendet den Lauf, das Ergebnis kommt als Meldung. | nachgeprüft |
| A18 | DS16, DD15 | `Designer:705` | **Zählungen sind alt oder zählen Verworfenes mit.** NULLs per UPDATE gefüllt, nicht committet: Die Zählung sieht 0, der Lauf rollt die Transaktion zurück und scheitert mit ORA-02296. Umgekehrt bleibt der Designer gesperrt, wenn der Nutzer die NULLs inzwischen gefüllt hat.<br>→ Bei offener Transaktion warnen; beim Zurückkehren in den Tab neu zählen. | nachgeprüft |
| A19 | DS17 | `Designer:542` | **Ein zweiter Lauf verdrängt das Angebot des ersten.** Spalte A, dann Spalte B: Die Leiste bringt nur B auf andere Verbindungen. Der Nutzer hat entschieden, dass sie bis zu einem Lauf oder ihrem ✕ bleibt (ADR 0061).<br>→ Je Änderung eine Zeile. | nachgeprüft |
| A20 | DG2, DS20 | `RS:225–267` | **Im Dialog Entsperrtes bleibt auf mehreren Wegen offen, auch Prod.** Dialog geschlossen, während das Entsperren über das VPN noch läuft; Frage erst nach dem Schließen beantwortet; zwei Ziele mit ausstehender Arbeit. Jedes Sperren wird genau einmal versucht und dann vergessen.<br>→ Merken, bis es gesperrt ist; nacheinander; was offen bleibt, wird gesagt. | nachgeprüft |
| A21 | DG6 | `RS:219` | **Dieselbe Tabelle bekommt die Änderung zweimal.** `SameTable` vergleicht das Schema, nicht die Tabelle: über ein Synonym (`DATA.T` von APP aus) oder als zwei Profile auf dasselbe Schema. Meist ORA-01430, ein Namenstausch wird zurückgetauscht.<br>→ Adresse und Zieltabelle vergleichen, auch der Ziele untereinander. | nachgeprüft |
| A22 | DG7 | `RolloutDialog:44`, `DdlStatementList` | **Die Bestätigungen nennen nicht, was verloren geht.** Der Rollout zeigt für `DROP COLUMN` auf Prod „1 Statement · ändert Bestehendes“. Der Designer zeigt fünf Statements, ein `DROP COLUMN` an sechster Stelle steckt in „… weitere“.<br>→ Schritte mit Datenverlust immer namentlich, das DDL je Ziel aufklappbar. | nachgeprüft |
| A23 | DD10, DG3 | `TD.Constraints:475`, `RS` `ReadAsync` | **FK auf eine Tabelle, die es am Ziel nicht gibt, läuft ohne ein Wort los:** `CREATE TABLE` committet, dann ORA-00942. Im Designer fehlt jeder Hinweis, solange die Zieltabelle nicht gelesen ist.<br>→ Fehlt = Problem, nicht gelesen = Warnung. | nachgeprüft |
| A24 | DG5 | `Core/Ddl/OracleDdl.cs:360` | **„Passt in ein Statement“ übersieht offene Quotes und Kommentare sowie ein Komma.** Default `'offen` oder `0,5` scheitert erst nach dem committeten `DROP COLUMN` davor; `0, "Y" NUMBER` legt eine zweite Spalte an, die niemand sieht. | gemessen |
| A25 | DG4, DD18 | `Designer` (Eingabefelder) | **Mehrzeilige Bedingungen verlieren still ihren zweiten Teil.** Ein einzeiliges Feld streicht Umbrüche: Aus `MENGE > 0 -- nur positiv⏎AND PREIS > 0` wird beim ersten Tastendruck ein Check, der den Preis nicht mehr prüft. Oracle nimmt ihn an.<br>→ Mehrzeilige Felder. | gemessen |
| A26 | DD11 | `TD:574–666` | **Spalten hinter virtuellen Spalten und Funktionsindizes.** Löschen oder Typwechsel der Basisspalte → ORA-54031, Typwechsel unter einem Funktions- oder DESC-Index → ORA-30556, beides nach committeten Schritten. Beide zusammen löschen scheitert an der Reihenfolge.<br>→ Vorher ein Problem; virtuelle Spalten zuerst löschen. | gemessen |
| A27 | DD12 | `TD.Constraints:255` | **PK und eigener FK (Selbstreferenz) lassen sich nicht zusammen löschen**, und die Reihenfolge wäre falsch (ORA-02273). | gemessen |
| A28 | DD13 | `TD` | **Sichere Ablehnungen, die der Plan nicht nennt:** Identity auf `VARCHAR2` (ORA-30675), zweite Identity (ORA-30669), derselbe FK noch einmal (ORA-02275), `TIMESTAMP(50)` (ORA-30088), Schlüssel auf LOB, JSON, `TIMESTAMP WITH TIME ZONE` (ORA-02329), FK auf einer temporären Tabelle (ORA-14455), PK einer IOT löschen (ORA-25188), Schlüssel mit dem Namen eines eigenen Index (ORA-00955). FK zwischen `VARCHAR2`, `CHAR`, `NVARCHAR2` oder `DATE`, `TIMESTAMP` gelten als passend, Oracle lehnt sie ab (ORA-02267). | gemessen |
| A29 | DD14 | `TD:281` | **Neue Tabelle: Constraint- und Indexnamen des Schemas werden nicht geprüft** (für bestehende seit 3.54.0, A14). `CREATE TABLE` committet, dann ORA-02264. | nachgeprüft |
| A30 | DD8, DS5 | `Core/Audit/AuditPlanner.cs:159` | **Umbenennen in der Audit-Tabelle geht nach einem halben Lauf verloren:** neue Spalte statt Umbenennung, der Verlauf ist auf zwei Spalten verteilt.<br>→ Gelaufene Umbenennungen am Entwurf behalten. | nachgeprüft |
| A31 | DD9 | `Draft:410` | **Der Index eines neuen FK fällt aus dem Rest**, wenn der FK lief und nur der Index scheiterte: „keine Änderungen“. | nachgeprüft |

### Klein

| # | IDs | Befund |
|---|---|---|
| A32 | DD16 | Ein FK mit neuer Löschregel verliert nach halbem Lauf `DEFERRABLE`, `DISABLE`, `NOVALIDATE`. |
| A33 | DD18 | Bedingung eines Checks nennt eine im selben Entwurf umbenannte oder gelöschte Spalte: ORA-00904 ohne Hinweis vorab. |
| A34 | DS18 | Scheiterte nur `ALTER TRIGGER … ENABLE`, enthält der Rest nichts mehr; der Audit-Trigger bleibt aus. |
| A35 | DS19 | „Session trennen“ während des Rollbacks meldet „nicht zurückgerollt“, obwohl die Transaktion weg ist. |
| A36 | DS21 | Der Index-Entwurf lebt nur in der Ansicht; Schließen oder Neubau verwirft ihn ohne Frage. |
| A37 | DS22 | Ein bestätigtes Ziel, das nicht starten durfte, wird wortlos übersprungen („2 von 2“ bei drei bestätigten). |
| A38 | DS23 | „Ausführen auf …“ aus einem zweiten Fenster ersetzt eine offene, nicht laufende Sitzung samt Haken. |
| A39 | DS24 | Eine Zählung, die vor dem Umlegen begann, schreibt danach ihre alten Werte. |
| A40 | DD19 | `NOT NULL DEFAULT NULL` gilt als erweiternd; ein Index auf `XMLTYPE`, `JSON` oder `VECTOR` ist kein Problem (ORA-02327). |
| A41 | DG8 | Objekttypen stehen ohne Owner und Quotes im DDL der Audit-Tabelle (ORA-00902, gemessen); ein Spaltenname mit Umbruch in einem Kommentar einer eigenen Vorlage macht den Rest zu PL/SQL. |
| A42 | DD17 | Abweichungen am Ziel (Default, NULL, Kommentar, dritte Check-Bedingung) werden überschrieben, ohne genannt zu werden; nur der Typ wird genannt. |
| A43 | DS | Wird die Tabelle woanders gelöscht, schließt ihr Tab samt Entwurf ohne ein Wort. |

## Teil B – Struktur

| # | IDs | Vorschlag | Aufwand |
|---|---|---|---|
| B1 | DS1, DD2 | **Strukturierte Schritte:** `DdlStep` nennt, welches Objekt es wie ändert. Der Rest entsteht aus den gelaufenen Schritten (A1, A3, A5, A30, A31). | M |
| B2 | DD5, DD6 | **Projektion und Normalform:** Der Plan prüft gegen den Zustand nach den Schritten davor; eine Spalte hat eine Schreibweise „wie im Dictionary“ (A8, A9, A10). | M |
| B3 | DS | **Ein Lauf hält fest, was bestätigt wurde:** Schritte, Workspace, Transaktion, Angebot – im Designer wie im Rollout (A2, A4, A11, A14–A17). | M |

## Teil C – Tests

Mutations-Stichprobe (DT): 68 Brüche, je gegen Core.Tests (4794) und UI.Tests (2084). **42 fängt kein Test**, davon 31 in der UI. Planer, Entwurf und Reihenfolge des Rollouts sind gut gesichert; offen ist die Verdrahtung dazwischen.

| # | IDs | Lücke | Schwere |
|---|---|---|---|
| C1 | DT5 | **Lauf im Designer** (U13–U19): Kein Test klickt „Ausführen“. Der bestätigte Rollback, ein zweiter Lauf, der gesperrte Workspace, Teil-Erfolg und Fehlermeldung können wegfallen. | M |
| C2 | DT6 | **`TableDesigner`** (U20–U26): Zählen, Rest nach dem Lauf, Angebot, ungültige Zahl, veralteter Plan für „Ausführen auf …“. | M |
| C3 | DT7 | **Offene Transaktion auf einem Rollout-Ziel** (U04, U05, U27). | M |
| C4 | DT8 | **Was am Ziel gelesen wird** (U07–U10, U12): Zählungen, Namen, eingehende FKs, Tablespace. Ursache: Die Attrappe liefert dafür fest leere Werte. | M |
| C5 | DT9 | **`TableRollout` lässt still etwas weg** (C19, C20, C23, C24): beide Spalten da, FK-Owner einer neuen Tabelle, BYTE/CHAR, andere Löschregel. | M |
| C6 | DT10 | **Constraint-Merkmale** (C05, C11, C12, U01, U02): Alle Test-Constraints sind aktiviert, validiert und nicht DEFERRABLE. | M |
| C7 | DT11 | **„Unbekannt“ gilt als „in Ordnung“** (C03, C26, C27). | M |
| C8 | DT15 | **Integration:** Teil-Lauf und Rest, Namenstausch, ersetzter Check und Rollout fehlen gegen echtes Oracle. | M |
| C9 | DT12 | Kleinere Lücken: anderes Schema derselben DB (U06), Abbruch zwischen zwei Zielen (U11), Esc in der Bestätigung (U28), `IndexesView` (U29, U30), Angebot nach dem Rollout (U31). | K |
| C10 | DT14 | Falscher Grund: `Combined_with_the_designer_the_table_changes_before_its_audit_table…` erwartet das Gegenteil seines Namens; `NewTableTabTests` prüft eine Kopie von `NewTableView.SetName`. | K |

**Überflüssig** (Gegenprobe gemacht): `TriggerDdlTests.Enable_names_the_trigger_quoted_with_its_owner` (es fängt `Enable_and_disable_name_the_trigger_with_its_owner`); `TableDesignTests.A_taken_constraint_name_counts_up` (es fangen `TableDesignerDraftTests.A_suggested_name_avoids_the_names_existing_constraints_get` und `Constraints_get_names_by_kind_and_columns_until_one_is_typed`).

### Mutationstabelle

| Nr | Bruch | Gefangen |
|---|---|---|
| C01 | Löschen aller sichtbaren Spalten kein Problem mehr | ja |
| C02 | Gelöschte Spalte in zweispaltigem Constraint kein Problem | ja |
| C03 | NOT NULL, NULLs nicht gezählt: Warnung weg | **niemand** |
| C04 | Typwechsel, Werte nicht gezählt: Warnung weg | ja |
| C05 | Neu angelegter FK auf die eigene Tabelle nennt den alten Spaltennamen | **niemand** |
| C06 | Alter Check geht vor dem neuen | ja |
| C07 | Vergebener Indexname beim Umbenennen kein Problem | ja |
| C08 | Index umbenannt trotz abgewähltem Haken | ja |
| C09 | Neuer Schlüssel, Indexname im Schema vergeben: kein Problem | ja |
| C10 | FK-Index ohne gewählten Tablespace | ja |
| C11 | Neu angelegter FK verliert DEFERRABLE/DISABLE/NOVALIDATE | **niemand** |
| C12 | Ersetzter Check verliert dasselbe | **niemand** |
| C13 | Spaltenkommentar nicht maskiert | ja |
| C14 | Bind-Variable im Ausdruck erlaubt | ja |
| C15 | Neuer Constraint nimmt den neuen Namen eines umbenannten | ja |
| C16 | Umbenannte Constraints/Indizes erst nach den Adds | niemand (praktisch gleichwertig) |
| C17 | MakeInvisible zu früh (ORA-54039) | ja |
| C18 | Namenstausch über einen vorhandenen Namen | ja |
| C19 | Ziel hat beide Spalten: kein Konflikt | **niemand** |
| C20 | Neue Tabelle dort: FK zeigt auf den Owner der Quelle | **niemand** |
| C21 | Gleicher Constraint-Name, anderer Inhalt: still übergangen | ja |
| C22 | Andere Sichtbarkeit gilt als erweiternd | ja |
| C23 | Typwechsel verliert BYTE/CHAR | **niemand** |
| C24 | FK mit anderem ON DELETE gilt als erledigt | **niemand** |
| C25 | Neue Tabelle im Tablespace der Quelle | ja |
| C26 | Audit-Probleme erreichen den Plan nicht | **niemand** |
| C27 | Audit-Pflichtspalte, Zeilen nicht gezählt: Warnung weg | **niemand** |
| C28 | Tablespace auf temporärer Tabelle kein Problem | ja |
| U01 | Halb ersetzter Check mit Oracle-Namen falsch benannt | **niemand** |
| U02 | Halb neu angelegter FK auf die eigene Tabelle: alter Spaltenname | **niemand** |
| U03 | `Rebase` vergisst referenzierte Tabellen | ja |
| U04 | Offene Transaktion am Ziel sperrt nicht | **niemand** |
| U05 | Angehakter Rollback am Ziel nicht ausgeführt | **niemand** |
| U06 | Anderes Schema derselben DB gilt als Quelltabelle | **niemand** |
| U07 | Prüfung läuft trotz Schemawechsel weiter | **niemand** |
| U08 | Zählungen des Ziels erreichen den Plan nicht | **niemand** |
| U09 | Namen anderer Tabellen des Ziels fehlen im Plan | **niemand** |
| U10 | Index-Tablespace der Quelle geht ans Ziel | **niemand** |
| U11 | Nach Abbruch startet das nächste Ziel | **niemand** |
| U12 | Eingehende FKs des Ziels fehlen im Plan | **niemand** |
| U13 | Rollback gescheitert, DDL läuft trotzdem | **niemand** |
| U14 | „Ausführen“ im gesperrten Workspace frei | **niemand** |
| U15 | „Ausführen“ während des Laufs frei | **niemand** |
| U16 | Bestätigter Rollback nicht ausgeführt | **niemand** |
| U17 | Designer erfährt vom Fehler nichts | **niemand** |
| U18 | Teil-Erfolg nicht mehr genannt | **niemand** |
| U19 | Bestätigung verliert den Workspace zum Zurückrollen | **niemand** |
| U20 | Skript schon vor Ende der Zählung | **niemand** |
| U21 | Feld ohne Zahl sperrt nicht | **niemand** |
| U22 | Gescheiterte Zählung gilt als 0 | **niemand** |
| U23 | Nach Teil-Lauf kein `Rebase` | **niemand** |
| U24 | Kein Angebot nach dem Lauf | **niemand** |
| U25 | Geänderter Entwurf macht den Plan nicht ungültig | **niemand** |
| U26 | Rest-Entwurf wird als Änderung angeboten | **niemand** |
| U27 | Bestätigung nennt den Rollback am Ziel nicht | **niemand** |
| U28 | Esc in der Bestätigung schließt den Dialog | **niemand** |
| U29 | Indexansicht prüft Namen anderer Tabellen nicht | **niemand** |
| U30 | Index-Entwurf bleibt nach dem Lauf offen | **niemand** |
| U31 | Angebot bleibt nach dem Rollout stehen | **niemand** |
| U32 | Manager lässt DDL im gesperrten Workspace durch | niemand (die Session fängt es) |
| X1–X8 | Acht Kontrollen an Stellen, die als getestet galten (anderer Plan als bestätigt, Wiedersperren, Quelle zuerst, Warnung zum Owner …) | alle ja |

## Teil D – Doku

| # | Vorschlag |
|---|---|
| D1 | `ddl.md` und `ui-statements.md`: wie der Rest entsteht, Normalform, was eine Bestätigung festhält, die neuen Messwerte. |
| D2 | ADR 0020 und 0061: Nachträge zu A1, A3, A4, A7, A19, A21. |
| D3 | Kommentar in `AuditPlanner.Combine` stimmt nicht: Sortiert wird nach Stufe, dann nach Objektname, die Audit-Tabelle kann vor ihrer Basistabelle stehen. |

## Ohne den Nutzer entschieden

Der Auftrag lautete, die beste Lösung selbst umzusetzen. Das hier war dabei Geschmackssache – **Vorschlag, nicht bestätigt**:

1. **A19:** Mehrere gelaufene Änderungen stehen als mehrere Leisten untereinander, nicht als eine zusammengefasste.
2. **A17:** Tab schließen während eines DDL-Laufs bricht das laufende Statement ab und startet keines mehr, wie im SQL-Editor. Die Alternative wäre, das Schließen abzulehnen.
3. **A3:** Ein Ziel, das durchlief, verliert seinen Haken. Vertauschte Namen gleichen Typs lassen sich dort nicht als erledigt erkennen.
4. **A4:** Kamen seit der Bestätigung Schreibvorgänge dazu, wird das Ziel ausgelassen statt noch einmal gefragt.
5. **A18:** Bei offener Transaktion wird gewarnt, nicht gesperrt.
6. **A25:** Bedingung, Default und Kommentar sind mehrzeilige Felder; Enter fügt darin eine Zeile ein.
7. **A38** (zweites Fenster ersetzt eine offene Sitzung) und der Rest von **A41** (Objekttypen eines fremden Owners) sind nicht umgesetzt, sie stehen im Backlog.

## Anhang – Landkarte (Snapshot `cc424bda`)

### Kern: Typen und Zustände
- `TableDraft` (Core): `ColumnDraft` (Original | neu | gelöscht), `ConstraintDraft` (neu), `ConstraintEdit` (geändert), gelöschte Namen, `IndexTablespace`. `NewTable`: neue Tabelle.
- `DesignContext` + `DataFacts` (Zählungen zu `DataQuestion`) → `TableDesign.Plan`/`PlanNew` → `DesignPlan` (Schritte, Probleme, Warnungen, `NewIndexes`); mit Audit über `AuditPlanner.Plan` → `Combine`.
- `ColumnChange` (`Steps`, `Renames`, `InAddOrder`) auf `OracleTypes.ChangeOf`; `OracleDdl` schreibt jeden Text; `DdlStep` (Art, Risiko, Warnung), `DdlScript` (Reihenfolge `Stage`/`Order`, `Render`), `DdlOwner` (ohne Owner), `TriggerDdl` (DISABLE/ENABLE).
- `IndexDesign`/`IndexDraft` (eigener Index), `IndexAdvice` (trägt ein Index den Schlüssel?), `ForeignKeyTargets` (Vorschläge), `Tablespaces`.
- `TableDesignerDraft` (UI): Zeilen `DesignColumn`, `ExistingConstraint`, `DesignConstraint` → `ToDraft`; `Rebase` + `TakeOverReplacements` nach einem halben Lauf. `DesignerSession` am `TableTab` (Entwurf, Fehler, `FirstRun`), `NewTableTab` (Entwurf, Fehler).
- `TableDesigner`: lädt (`LoadAsync`, `LoadAuditAsync`, `LoadTablespacesAsync`, `LearnAsync`), zählt (`CountAsync`), plant bei **jedem** Rendern neu; `_shown` = gezeigte Schritte; `_ran`, `_firstOfNew`.
- `DdlDraftPanel`: `_confirm` → `_busy`/`_rollingBack`/`_running` → `_result`.
- `StatementRunner.RunDdlAsync` → `DdlRunResult` (Ran, Failed, Error, Lock, Cancelled, NotDiscarded, Total).
- `TableChange` (Tabelle vorher, Constraints, Entwurf, Audit) → `RolloutOffer`; `TableRollout.Onto`/`NewOnto`/`Reach`; `RolloutPlanner.Check` → `RolloutCheck` (ToDo | Same | Conflict | TableMissing | Different).
- `RolloutService` (Singleton): `RolloutSession` (Quelle, Ziele, `Confirmed`, `Running`, `Unlocking`, `Origin`), `RolloutTarget` (gewählt, Prüfung, Lauf, Ergebnis), `RolloutBlock`.

### Gemeinsame Enden
- **(P) Plan:** `ToDraft` → `TableDesign.Plan`/`PlanNew` → `WithAudit` → Schritte/Probleme/Warnungen.
- **(X) Ausführen:** `StatementRunner.RunDdlAsync`: alle `DdlRejection` → Rollback (`DiscardTransactionAsync`) → je Statement `DdlAsync` (`TryBegin(Ddl)`, `WhenCheckedAsync`) → `WorkspaceManager.ExecuteDdlAsync` (`IsWritable`) → `OracleDataEditor.ExecuteDdlAsync` (Trigger in zwei Schritten) → `OracleSession.ExecuteDdlAsync` (Sperre, keine Transaktion, `LOCK TABLE … NOWAIT`) → `ended` → `FinishAsync` (`RefreshSchemaAsync`, Tabs neu, Meldung).

### Eintrittspunkte
1. **„Bearbeiten“ in den Spalten:** `ColumnsView` `_editing` → `TableDesigner.OnInitializedAsync` → `LoadAsync`.
2. **„Bearbeiten“ in den Constraints:** `ConstraintsView.OnEdit` → `TabView.OpenDesigner` → `TableTab.OpenDesignerAt` → `ColumnsView.OnParametersSet`.
3. **„Als Constraint anlegen“:** `ConstraintsView`, `TabView:629`, `ReportPage:547` → Beziehungen am Tab → `TakeForeignKeys` → `TableDesignerDraft.AddForeignKey`.
4. **Objektmenü „Designer“:** `TableMenuBody:39` → `ShellState.ShowTab(…, designer)`.
5. **Audit anlegen/abgleichen:** `AuditStatusLine` → `ColumnsView._startWithAudit` → Audit-Reiter.
6. **Neue Tabelle:** `Explorer:20` → `ShellState.OpenNewTable` → `NewTableTab` → `NewTableView` → `TableDesigner` (`NewTab`).
7. **Index anlegen** (auch für einen FK ohne Index): `IndexesView.StartDraftAsync` → `IndexDraftEditor` → `IndexDesign.Check` → `DdlDraftPanel`.
8. **Entwurf ändern:** Felder und Knöpfe der Reiter Spalten, Constraints, Audit; `TablespacePicker` → (P).
9. **Lesen für den Plan:** `OnAfterRender` → `CountAsync` (Tabelle, Audit-Tabelle), `LearnAsync` (Zieltabellen), Tablespaces, `ReloadAuditAsync`.
10. **Ausführen:** `DdlDraftPanel` → `DdlConfirmDialog` (Prod, offene Transaktion, andere Schreiber) → `RunAsync` → (X).
11. **Skript:** Reiter „Skript“, kopieren, speichern, „Ohne Owner“, „Im SQL-Editor öffnen“.
12. **Abbrechen, „Session trennen“, Verbindungsverlust** während Rollback oder DDL: `RunProgress`, `WorkspaceLifecycle.ResetSessionAsync`.
13. **Ende des Laufs:** `Ended` (vor dem Neuladen) → `OnRanAsync` | `OnFailedAsync` → `LoadAsync` → `Rebase`; neue Tabelle: `OpenCreated`.
14. **Ansicht weg oder neu:** Tab neu gebaut (`StructureVersion`), geschlossen, verschoben, eigenes Fenster; Entwurf am Tab, nicht gespeichert (`LostWork.IsDraft`).
15. **Schema ändert sich von außen**, während ein Entwurf offen ist: DDL eines anderen Tabs, „Schema neu laden“, Prüfung des Caches, F5.
16. **„Ausführen auf …“** vor dem ersten Lauf: `TableDesigner.RunOn` → `RolloutService.Open` mit `RolloutSource`.
17. **Leiste „Weitere Verbindungen …“** nach dem Lauf: `ColumnsView.OpenRollout` → `RolloutService.Open`.
18. **Verbinden und prüfen:** `RolloutDialog` `ConnectAsync`/`ConnectAll`, `ReconnectInPlaceAsync`, `CheckAllAsync` (je Rendern), `CheckAgainAsync` → `CheckAsync` → `ReadAsync` → `RolloutPlanner`.
19. **Ziele wählen:** Haken, Vorauswahl (`Suggested`, `connection-groups.json`), „Zurückrollen“.
20. **Entsperren und wieder sperren:** `RolloutService.RequestUnlock` → `WorkspaceLifecycle.RequestUnlock`; `LockAgainAsync`.
21. **Bestätigen und zurück:** `Confirm`, `Unconfirm`, Esc.
22. **Rollout-Lauf:** `RolloutService.RunAsync` → je Ziel (X) → `CheckAsync`; Quelle mit `Ended`/`After`; `SetRolloutTargetsAsync`; `ShowOrigin`.
23. **Rollout abbrechen, schließen, beenden:** `Cancel`, `CloseAsync`, `WorkspaceLifecycle.CanExit`.

### Vollständig zu lesen (rund 9.200 Zeilen)
- `src/FerretSharp.Core/Design/`: alle fünf Dateien.
- `src/FerretSharp.Core/Ddl/`: `ColumnChange`, `DdlScript`, `DdlStep`, `OracleDdl`, `TriggerDdl`, `DdlOwner`.
- `src/FerretSharp.Core/Audit/`: `AuditPlanner`, `AuditLoader`, `AuditStatus`, `AuditColumnIssue`.
- `src/FerretSharp.Core/Schema/`: `OracleTypes`, `Tablespaces`.
- `src/FerretSharp.UI/Components/Ddl/`: alle elf Dateien.
- `src/FerretSharp.UI/State/Schema/`: `RolloutService`, `RolloutPlanner`, `TableDesignerDraft`, `DesignColumn`, `DesignConstraint`, `DesignerSection`, `ConstraintBadges`, `ExistingConstraint`, `ModelConstraintOffer`, `AuditDesignRules`, `AuditRead`, `IndexDraftEditor`, `ScriptWithoutOwner`, `ReferencedTableLoads`, `SuggestedName`.
- `src/FerretSharp.UI/Components/Schema/IndexesView.razor`.

### Geteilte Dateien, nur die genannten Teile (rund 1.500 Zeilen)
- `src/FerretSharp.UI/State/Workspaces/StatementRunner.cs`: 54–85, 185–385. `WorkspaceLifecycle.Schema.cs`: 60–310. `WorkspaceLifecycle.Ddl.cs`. `WorkspaceLifecycle.Connections.cs`: 243–265. `WorkspaceLifecycle.cs`: `RequestUnlock`, `LockAsync`. `WorkspaceEditing.cs`: `TryBegin`, `RollbackTransactionAsync`. `LostWork.cs`.
- `src/FerretSharp.Core/Oracle/OracleSession.Transactions.cs`: 185–300. `OracleDataEditor.cs`: 290–425. `src/FerretSharp.Core/Workspaces/WorkspaceManager.cs`: 580–600.
- `src/FerretSharp.Core/Schema/ObjectDetails.cs`: `ConstraintInfo`, `IndexInfo`, `IndexAdvice`, `SchemaNames`. `SchemaCache.cs`: 80–345 (Prüfung des Caches, Details).
- `src/FerretSharp.Core/Audit/AuditTemplate.cs`: 92–311 (Namen, Tabelle, Trigger).
- `src/FerretSharp.Core/Connections/ConnectionGroupState.cs`: 55–100, 155–235 (gemerkte Ziele).
- `src/FerretSharp.Core/Query/SqlEditor/SqlAnalysis.cs`: 200–360 (`DdlRejection`, `DdlTableOf`, `OnlineIndexOf`).
- `src/FerretSharp.UI/Components/Schema/ColumnsView.razor`: 55–125, 355–460. `ConstraintsView.razor`: „Als Constraint anlegen“. `src/FerretSharp.UI/Components/Grid/TabView.razor`: 605–640.
- `src/FerretSharp.UI/State/Tabs/TableTab.cs`: 850–1010. `WorkspaceTab.cs`: 490–560. `src/FerretSharp.UI/State/Shell/ShellState.Tabs.cs`: 740–760, 1000–1030.
- `src/FerretSharp.UI/Components/Sql/RunProgress.razor` (nur, was es für DDL anbietet).

### Von den Agenten ergänzt
- `DropStaleStructure`: Commit oder Rollback in einem Tab mit alter Struktur baut die Ansicht neu und legt den Entwurf um. `RemoveVanishedTabs`: Die Tabelle wurde woanders gelöscht (A43).
- Ein Rollout-Ziel verbindet sich von selbst neu; „Ausführen auf …“ aus einem zweiten Fenster (A38).
- `OracleSchemaReader` (Dictionary → `ColumnInfo`, `ConstraintInfo`, `IndexInfo`): A8, A9 und A41 hängen daran.
- Weitere Nutzer von `DdlDraftPanel` (Schema-Vergleich, Synonyme, Grants, Views) betrifft A2 mit.

### Nicht gelesen
Von keinem Agenten vollständig: `ForeignKeyTargets`, `AuditTemplate`, `ObjectDetails`, `SchemaCache`, `ConnectionGroupState`, `ColumnsView`, `ConstraintsView`, `WorkspaceTab`, `TableTab`, `LostWork`. Frühere Reviews und Protokolle wurden überwiegend durchsucht, nicht ganz gelesen.

