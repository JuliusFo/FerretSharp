# Tiefen-Review Schemaobjekte 3.84.0 (2026-12-27)

Der Ablauf wurde noch nie vollständig gelesen: was die App von einem Schema weiß und als Objekte zeigt – vom Lesen des Dictionarys über Cache, Explorer und Schnellsuche bis zu Rechten, Synonymen, PL/SQL-Ansichten und „Seit deinem letzten Besuch“. Auftrag des Nutzers: drei Tiefen-Reviews über Nacht für Bereiche, die noch keines hatten, je ein PR, kein Merge.

**Grenzen und Invarianten sind ein Vorschlag, nicht bestätigt.** Sie stehen in `.claude/skills/deep-review/flows.md` (`schema-objects`).

Vier Agenten nach Blickwinkel, nur lesend, am Stand `45144b15` (3.84.0 plus Unreleased):
- **OD** – Daten
- **OS** – Zustand und Nebenläufigkeit
- **OG** – Schranken und Last
- **OT** – Tests, mit einer Mutations-Stichprobe in eigenen Kopien

**Belege:**
- **Gemessen** = gegen Oracle 23 in einem eigenen Container.
- **Nachgestellt** = ein Test scheitert, sobald der Fix zurückgenommen ist.
- **Am Code** = im Code nachgeprüft, nicht ausgeführt.
- **Geschätzt** = Größenordnung aus dem Code.

Schwere: **S** falsche Daten, Datenverlust, Sicherheitslücke, Hänger · **M** falsches Verhalten in realistischen Fällen · **K** Kleinkram.

**Ergebnis:** kein S, 9× M, 20× K. Alle M behoben, von den K bleiben A26 und ein Teil von A23 (Backlog). Der Test-Agent fand 29 unbemerkte Brüche (Teil C). Umgesetzt als R29 (Branch `wp/r29-review-schema-objects`, Protokoll `docs/work-packages/r29-review-schema-objects.md`, Release 3.85.0).

Kein Weg an den Sperren, der Prod-Maskierung oder dem Quoten vorbei: Der Sicherheitsdurchgang fand nur A28.

## Invarianten

| # | Invariante (Vorschlag, nicht bestätigt) | Ergebnis vor R29 |
|---|---|---|
| 1 | Die Listen zeigen jedes sichtbare Objekt einmal, richtig benannt; Verdecktes oder nicht Gelesenes sieht nie wie „keine“ aus | Lücke: A3, A6, A7, A12, A18, A19 |
| 2 | Beziehungen und Schlüssel im Cache sind die der Datenbank; was aus der Datei kommt, ist markiert, und was darauf baut, wartet | Hält. Rand: A13, A16, A22 |
| 3 | Jede Antwort gehört zu ihrer Verbindung, ihrem Schema, Objekt und zur jüngsten Frage | Lücke: A1, A7, A11 |
| 4 | Was die Ansichten über Rechte und Synonyme sagen, stimmt, auch was ein REVOKE mitnimmt; es läuft genau das Bestätigte | Das Zweite hält. Lücke: A4, A11, A20, A29 |
| 5 | „Seit deinem letzten Besuch“ meldet jede Änderung einmal und nichts anderes | Lücke: A5, A10; Rand A15, A17, A22 |
| 6 | Die Suche findet ein Objekt unter jedem Namen, der dafür gezeigt wird; Öffnen führt genau dorthin | Lücke: A2 (Sprung), A6, A21 |
| 7 | Fremder Text erreicht SQL nur als Bind oder gequotet, die Seite nur als Text; eine kaputte Cache-Datei gilt als keine | Hält bis auf A28 |
| 8 | Tausende Objekte, Rechte und Zeilen halten die Oberfläche nicht auf | Lücke: A8, A9; Rand A23–A27 |

## Teil A – Befunde

Orte ab `src/`: `Core` = `FerretSharp.Core`, `UI` = `FerretSharp.UI`.

### Mittel

| # | IDs | Ort | Befund → Lösung | Beleg | Stand |
|---|---|---|---|---|---|
| A1 | OS1 | `UI/Components/Schema/{SynonymListView,SynonymsView,GrantsView,GrantListView,QueryDesignPanel}`, `Ddl/DdlDraftPanel` | **Ein laufendes GRANT, REVOKE oder DROP SYNONYM verlor Anzeige und Fehler.** „Löschen“ bzw. „Entziehen“ einer anderen Zeile blieb klickbar. Das Ende des ersten Laufs räumte den zweiten Entwurf samt Bestätigung ab; scheiterte der erste, erfuhr es niemand, und sein Hinweis stand unter dem zweiten. Ebenso beim Schließen des Tabs.<br>→ Jede Ansicht hält den Lauf selbst (`DdlRunState`), sperrt solange die Zeilen und meldet einen Fehler auch nach dem Schließen. | am Code | behoben |
| A2 | OD1 | `UI/State/Schema/PlSqlMarkers`, `UI/Components/PlSql/PlSqlErrorsView`, `PlSqlTabView` | **Fehlerzeile, Sprung und Markierung eines Triggers zeigten auf die falsche Zeile.** Oracle zählt bei Triggern ab dem Rumpf, `ALL_SOURCE` beginnt mit dem Kopf.<br>→ Umrechnung mit dem Quelltext (`TriggerDdl.SourcePositions`), für Liste, Sprung und Markierung dieselbe. | gemessen: `ALL_ERRORS` nennt Zeile 2, der Fehler steht in Zeile 6 | behoben |
| A3 | OD2 | `Core/Oracle/OracleSchemaReader.PlSql`, `UI/Components/PlSql/{PlSqlSourceView,PlSqlHeader}`, `Schema/Explorer` | **In einem fremden Schema erschien Verdecktes als „gibt es nicht“.** Trigger fehlten ganz, ein verdeckter Package-Body hieß „hat keinen Body“, leere Listen „das Schema hat keine …“. Betrifft jeden, der wie empfohlen mit einem reinen Lese-User arbeitet.<br>→ Trigger aus `ALL_TRIGGERS`, verglichen wird mit dem Login-User, leere Listen sagen es dazu. | am Code, Trigger gemessen in R19 | behoben |
| A4 | OD3 | `UI/State/Schema/GrantDraft` (`RevokeNotes`) | **REVOKE verschwieg die Kaskade,** wenn nicht die gewählte, sondern eine Geschwisterzeile die GRANT OPTION trug.<br>→ Der Hinweis fragt alle Zeilen, die das REVOKE mitnimmt. | gemessen: das weitergegebene Recht war weg | behoben |
| A5 | OD4 | `Core/Compare/SchemaChanges` | **Eine Materialized View galt nach gewöhnlicher DML als „ungültig geworden“** und zählte als Änderung seit dem letzten Besuch.<br>→ Der Status einer Materialized View zählt nicht mehr. | gemessen: `INVALID` nach einem INSERT, `VALID` nach dem Refresh | behoben |
| A6 | OD5 | `Core/Schema/SchemaCache` (`Merge`, `SynonymsOf`), `ObjectSearch` | **Ein zweites Synonym auf dasselbe Objekt war unauffindbar.** Das C#-Modell (`ToTable("KUNDEN")`), die Vervollständigung und die Suche fanden die Tabelle nicht.<br>→ Der Cache merkt sich die weiteren Synonyme (`OtherSynonym`); Suche, Modell und Editor nutzen sie, der Tooltip nennt sie. | am Code | behoben |
| A7 | OD6, OS2 | `UI/Components/Schema/Explorer` | **Nach einer abgebrochenen Quelltextsuche stand dort „Kein Quelltext enthält …“,** oder die Treffer der vorigen Suche unter dem neuen Text.<br>→ Text und Treffer gehören zusammen, ein Abbruch sagt sich an. | am Code | behoben |
| A8 | OG1 | `UI/Components/Schema/GrantListView` | **„Berechtigungen im Schema“ rechnete und zeichnete bei jeder Taste alle Rechte neu** (Rest von 3.70.0, A6).<br>→ Je Lesen und Filter einmal gerechnet, gezeichnet wird nur das Sichtbare. | am Code, Dauer geschätzt | behoben |
| A9 | OG2 | `Core/Schema/SchemaCache` (`GetSearchColumnsAsync`) | **Scheiterte das Lesen der Spalten eines fremden Schemas, fiel die ganze Spaltensuche aus,** auch für das eigene.<br>→ Das eigene zuerst, ein nicht lesbares wird ausgelassen und genannt. | am Code | behoben |

### Klein

| # | IDs | Befund | Beleg | Stand |
|---|---|---|---|---|
| A10 | OS3 | Ein kurz gesperrter „gesehener Stand“ galt als erster Besuch und wurde überschrieben; die gesammelten Änderungen waren weg. → Einmal nachfragen, sonst ohne Bericht und ohne Schreiben aufhören. | am Code | behoben |
| A11 | OS4 | Waren die Benutzer nicht gelesen (Fehler, F5 im falschen Moment), galten vorhandene Empfänger als Rollen: GRANT OPTION gesperrt, Synonym nicht angeboten. → Ohne bekannte Benutzer gilt niemand als Rolle. | am Code | behoben |
| A12 | OS5, OD7 | „Fehler“ sagte „Keine Kompilierfehler“, obwohl sie nicht gelesen werden konnten, und nahm den Status vom Öffnen des Tabs. → Nichts sagen, solange nichts gelesen ist; Status aus dem Kopf. | am Code | behoben |
| A13 | OS6 | Mehrere Neuladen des Schemas liefen nebeneinander: doppelt gelesen, doppelt gemeldet. → Nacheinander, Wartende teilen sich einen Lauf. | am Code | behoben |
| A14 | OS7 | Nach verlorener Verbindung verglich das Neuladen weiter Tab für Tab, je bis zu 43 s. → Abbrechen, sobald die Verbindung weg ist. | am Code | behoben |
| A15 | OS8 | Nach einem gescheiterten Abgleich blieb „Seit deinem letzten Besuch“ für dieses Verbinden aus. → Nachholen, sobald das Schema gelesen ist. | am Code | behoben |
| A16 | OS9 | „Schema nicht neu geladen“ blieb stehen, obwohl das Schema inzwischen neu war. → Der Fehler gilt nur für den Stand, bei dem er kam. | am Code | behoben |
| A17 | OS10 | Der Dialog „Seit deinem letzten Besuch“ war nach dem ersten Klick auf ein Objekt nicht mehr erreichbar. → Der Hinweis bleibt gedämpft stehen, bis er ausgeblendet wird. | am Code | behoben |
| A18 | OD8 | Eine Materialized View „verwendete“ sich selbst. → Auslassen. | gemessen | behoben |
| A19 | OD9 | Eine Abhängigkeit über einen Datenbank-Link erschien als „keine Abhängigkeiten“. → Mit `@LINK` zeigen. Gemessen: Oracle hält sie nur für PL/SQL fest, für Views gar nicht. | am Code | behoben |
| A20 | OD10 | „Objekte ohne Recht für X“ listete für den Eigentümer das ganze Schema. → Der Eigentümer hat alle. | am Code | behoben |
| A21 | OD11 | `OWNER.NAME`, wie die App es selbst kopiert, fand in der Schnellsuche nichts. → Auch über `OWNER.NAME`. | am Code | behoben |
| A22 | OD12 | Gespeichertes Schema und gesehener Stand überlebten das Umstellen der Verbindung auf eine andere Datenbank. → Adresse und Login stehen in beiden Dateien. | am Code | behoben |
| A23 | OG3 | Der Explorer jeder offenen Verbindung zeichnete seine ganze Liste, auch der nicht gezeigten. → Offene Tabs einmal je Rendern gesammelt; dass verborgene Listen gezeichnet werden, bleibt. | am Code | zum Teil, Backlog |
| A24 | OG4 | Der PL/SQL-Quelltext wurde bei jedem Rendern neu zusammengesetzt. → Einmal je Quelltext. | am Code | behoben |
| A25 | OG5 | Synonymziele kamen in kleinen Portionen über das VPN. → Große Portionen. | am Code | behoben |
| A26 | OG6 | „Seit deinem letzten Besuch“ hielt je Verbindung zwei ganze Schemas im Speicher. | am Code | Backlog |
| A27 | OG7 | Der Dialog dazu war ohne Grenze. → 300 je Teil, dann „… und N weitere“. | am Code | behoben |
| A28 | OG8 | Zwei Lücken in der Prüfung der Cache-Dateien (Name mit Anführungszeichen, `null` in Index-Spalten). → Beides geprüft. | am Code | behoben |
| A29 | OG9 | Mit `PUBLIC` als Schema fehlte der Hinweis „gilt für alle Benutzer“. → Hinweis am Synonym statt am Schalter. | am Code | behoben |

## Teil C – Tests (OT)

56 Brüche in eigenen Kopien, davon 3 Kontrollen; beide Unit-Test-Projekte liefen je Bruch ganz. **27 gefangen, 29 nicht** (2 davon ohne Folge). Dicht sind der Core und die Entwurfsklassen, offen war die Verdrahtung in den Razor-Dateien: 18 von 18 Brüchen blieben dort unbemerkt.

| # | Lücke | Stand |
|---|---|---|
| OT1 | Eine späte Antwort durfte die neuere überschreiben (`LoadingViewBase`, alle Detailansichten) | Test |
| OT2 | Die Sperre gegen das Entziehen des falschen Rechts war nur als Funktion geprüft, nicht im Panel | Test |
| OT3 | `SynonymsView` ohne Test: Schema des privaten Synonyms, einmalige Nachfrage aus dem Objektmenü | Test |
| OT4 | „Seit deinem letzten Besuch“: Einträge des Modellberichts, Ansehen im Dialog | Test |
| OT5 | Explorer: neues Objekt ohne Tabwechsel, „Im Explorer zeigen“, Treffer im Body, Fehler der Quelltextsuche | Test |
| OT6 | Vier Testfälle zur Cache-Datei scheiterten schon an der Versionsnummer und prüften nichts | behoben: Version aus dem Code, dazu eine gültige Datei |
| OT7 | Schnellsuche: gleiche Suche nach „Schema neu laden“ | Test |
| OT10 | Primärschlüssel fremder Schemas | Assert ergänzt |
| OT8, OT9, OT11–OT13 | Kleinere Verdrahtung (Rechte-Ansichten, PL/SQL-Tab, Dateien einer gelöschten Verbindung), Fälle der Integrationstests | Backlog |

## Ohne Befund geprüft (Auszug)
- **Dictionary:** Nested, Secondary, IOT-Overflow, Papierkorb, MView-Container; Trigger und Tabelle gleichen Namens; zusammengesetzte FKs über mehrere Owner; Überladungen und parameterlose Unterprogramme; View-Text über 4.000 Byte.
- **DDL:** Owner immer im Statement, nie `OR REPLACE`; `PUBLIC` nur als exakter Name Schlüsselwort; gesperrt an Knopf, `IsWritable` und Session; Prod im Dialog genannt; nach gescheitertem Synonym fällt das gelaufene GRANT aus dem Entwurf.
- **Zustand:** `Apply` neben dem Rendern, geteilte Lesungen über ein Neuladen, Modell gegen Neuladen, Wartende bei Erfolg, Fehler und Abbruch, Favoriten in zwei Fenstern, „Im Explorer zeigen“.
- **Suche:** überall invariante Kultur, 50er-Grenze mit „N weitere“, stabile Reihenfolge.

## Nicht oder nur in Teilen gelesen
- `OracleTypes`, das Innere von `SchemaDiff`, `DdlOwner`, `SuggestedFileName`; `QueryDesignPanel` nur das Anlegen der View; Index- und Constraint-Ansicht (gehören zu table-design).
- `AgentToolbox` nur Suche und Grenze.

## Anhang – Landkarte (Stand `45144b15`)
- **Kern:** `SchemaCache` (`Fill` aus der Datei → `LoadAsync` → `Apply`, oder `EndCheck`), `SchemaState`/`SchemaStateStore`, `SinceLastVisitService.Entry` (gesehen, jetzt, Bericht), `GrantDraft`/`SynonymDraft` → `DdlDraftPanel`, `LoadingViewBase`.
- **Eintrittspunkte:** Verbinden mit und ohne Cache; Abgleich und „seit deinem letzten Besuch“ danach (`SchemaAfterConnect`); „Schema neu laden“; Neuladen nach DDL; Explorer (Filter, Abschnitte, Quelltextsuche, Menüs, Favoriten, „Im Explorer zeigen“); Schnellsuche samt Spalten; Detailansichten und PL/SQL-Tab; Rechte und Synonyme je Objekt und je Schema; View aus dem Abfrage-Designer; Trennen, Neuverbinden, zweites Fenster.
- **Von den Agenten ergänzt:** Tab schließen während eines Laufs; „Synonym löschen“ aus dem Objektmenü währenddessen; `ClrModelMapping.Locate` und `SqlCompletion.Resolve` als Verbraucher von `FindSynonym`; `RefreshAuditTemplate` aus Grid und Bericht; Trigger ein- und ausschalten im Objektmenü.
