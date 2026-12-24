# Tiefen-Review Schema-Vergleich und Audit 3.83.0 (2026-12-24)

Auftrag des Nutzers (2026-12-24): `/deep-review Schema-Vergleich und Audit`, zu Grenzen, Invarianten und Blickwinkeln „Passt so“ („Seit deinem letzten Besuch“, WP-47, bleibt draußen). Der Ablauf wurde noch nie vollständig gelesen; das Review des Tabellen-Designers hatte ihn ausdrücklich ausgelassen. Er hat zwei Hälften: den Vergleich von den gewählten Seiten bis zum gelaufenen DDL auf dem Ziel, und Audit von der Vorlage über Zeile, Plan und Trigger bis zur Lesesicht im Grid.

Zuerst entstand eine **Landkarte** (Anhang): 23 Eintrittspunkte, rund 8.600 Zeilen vollständig, dazu Teile geteilter Dateien. Dann lasen fünf parallele Agenten nach Blickwinkel, nur lesend, auf `9d0e2850` (3.83.0 plus Unreleased mit R13 bis R18):
- **AC** – Daten im Vergleich
- **AA** – Daten im Audit
- **AS** – Zustand und Wettläufe
- **AG** – Sperren, Prod, Sicherheit
- **AT** – Tests, mit einer Mutations-Stichprobe in eigenen Kopien

Doppelte Befunde sind zusammengeführt (alle IDs genannt). **Gemessen** = gegen Oracle 23 Free in einem eigenen Container (19c nicht geprüft). **Nachgestellt** = ein Test zeigt das falsche Verhalten; diese Tests werden Teil von R19 und sind vor dem Fix rot. **Nachgeprüft** = von Hand im Code bestätigt. Sonst gilt die Einschätzung des Agenten. In der laufenden App wurde für das Review nichts geprüft.

**Stand:** Entscheidungen des Nutzers unten; umgesetzt als R19 (Branch `wp/r19-review-schema-compare-audit`, Protokoll `docs/work-packages/r19-review-schema-compare-audit.md`, Release 3.84.0).

Schwere: **S** falsche Daten, Datenverlust, Sicherheitslücke, Hänger · **M** falsches Verhalten in realistischen Fällen oder klare Wartungslast · **K** Kleinkram.

## Invarianten

| # | Invariante (bestätigt am 2026-12-24) | Ergebnis |
|---|---|---|
| 1 | Die Matrix zeigt jeden echten Unterschied und keinen falschen | hält nicht: A10, A11, A13, A14, A17; Rand A39, A40, A43 |
| 2 | Der Vorschlag gleicht die Auswahl an, in lauffähiger Reihenfolge; Verlustbehaftetes ist nur ein Kommentar | hält nicht: **A4–A9**, A12, A15, A16, A19; Rand A38, A41, A42, A57. Drops, Umbenennungen und neu gebaute MViews laufen nie |
| 3 | Es läuft genau das Bestätigte, einmal, auf dem gewählten Ziel; danach wird neu gelesen | hält nicht: **A3**, A9, A20–A23. Sperre, Schemaweg und „genau diese Schritte“ halten auf allen Wegen |
| 4 | Späte, abgebrochene oder gescheiterte Lesungen ändern nichts an anderen Seiten | Der überholte Vergleich hält. Nicht: A22, A24; Rand A47, A52, A53, A56 |
| 5 | Es gilt die Vorlage der Verbindung; Fehler werden gemeldet; alle meinen dieselbe | Reihenfolge und Rollout halten. Nicht: A33, A34, A36 |
| 6 | „Aktuell“ stimmt | hält nicht: **A1**, **A2**, A26, A28–A31, A33–A35; Rand A48, A51 |
| 7 | Der Verlauf bleibt; der Trigger ist genau ein Statement aus der Vorlage | Kein DROP, Typen nur größer, DISABLE vor ENABLE halten. Nicht: A25, A27, A32; Rand A44, A45, A49 |
| 8 | Eine Audit-Tabelle liest sich wie ihre Basistabelle, ohne das Grid zu blockieren | Zuordnung, Vorversion und Lesewege halten. Nicht: A36, A37; Rand A50, A54, A55 |
| 9 | Fremder Text nur gequotet, als Literal oder als das eine Statement | Quoting, Log und Maskierung halten. Nicht: A18, A19, A32; Rand A46, A47 |

Vier Ursachen tragen die meisten Befunde:
- **Der Vergleich kennt nicht, was der Designer seit R18 weiß:** Regeln zu Schlüsseln, ihren Indizes und FKs stehen doppelt und laufen auseinander (A4–A8).
- **„Kein Schritt“, „nicht gelesen“ und „nicht sichtbar“ gelten als „gleich“, „fehlt“ oder „aktuell“** (A2, A12–A15, A26, A30, A34).
- **Der Lauf hängt am Dialog statt am Ziel:** Ergebnis, Abbruch und Herkunft der Daten gehen mit der Ansicht verloren (A3, A20–A24).
- **Die Audit-Zeile fragt zu selten nach:** Sie liest nur, wenn sich die Basistabelle ändert, und die Audit-Tabelle aus dem Cache (A33–A35).

## Ohne Befund geprüft (Auszug)

- **Schemaweg:** Jeder Weg des Ablaufs endet in `OracleSession.ExecuteDdlAsync`. Gesperrter Workspace, schreibgeschützte Verbindung und offene Transaktion werden abgelehnt, alle Statements vorab geprüft. Ein Doppelklick, ein geänderter Plan oder ein zweites Fenster führt nie zu einem zweiten Lauf.
- **Hinweise bleiben Hinweise:** Auskommentierte Schritte und Kopfzeilen bleiben bei jeder Art Zeilenumbruch Kommentar.
- **Snapshot:** Papierkorb, IOT-Overflow, geschachtelte Tabellen, MView-Container, LOB-Indizes, unsichtbare Spalten, gekürzte View-Texte.
- **Abgleich:** Zuordnung bei zwei und mehr Seiten, Schreibweisen, generierte Namen nach Inhalt, Identity-Default, `DEFAULT NULL`.
- **Audit:** Standardvorlage mit CHAR, LOB, virtuellen und unsichtbaren Spalten; Schleifen und Escapes des Parsers; gelöschte Spalten bleiben; ein ungültiger Trigger wird nie eingeschaltet; Vorversion vor dem Filter des Grids, zusammengesetzte Schlüssel, NULL.
- **Zustand:** Ein abgebrochener Vergleich, der spät endet, überschreibt nichts. `ComparisonStore` überschreibt keine kaputte, gesperrte oder neuere Datei. `GridAuditChanges` hält Generation, Abbruch und Dispose ein.
- **Log:** Auf Prod weder Werte noch Literale, Passwörter in keiner Senke gefunden.
- **Widerlegt (gemessen):** Unqualifizierte Namen einer View lösen sich im Schema der View auf, nicht in dem der Session (AG12). Eine View für ein fremdes Schema liest also nicht aus dem Schema des angemeldeten Users.

## Teil A – Fehler und Sicherheit

Pfade ab `src/`; `W` = `Core/Compare/DdlWriter.cs`, `Defs` = `Core/Compare/CompareDefinitions.cs`, `CC` = `Core/Ddl/ColumnChange.cs`, `Dienst` = `UI/State/Schema/SchemaCompareService.cs`, `Dialog` = `UI/Components/Pages/SchemaDdlDialog.razor`, `AP` = `Core/Audit/AuditPlanner.cs`, `AT` = `Core/Audit/AuditTemplate.cs`, `Zeile` = `UI/Components/Schema/AuditStatusLine.razor`.

### Schwer

| # | IDs | Ort | Befund | Sicherheit |
|---|---|---|---|---|
| A1 | AA1 | `AP:162`; Aufrufe `AuditStatus.cs:90`, `TableDesigner.razor:609`, `:873`, `RolloutPlanner.cs:109` | **Ein doppelter Spaltenname wirft statt zu warnen; der Entwurf im Designer kann verloren gehen.** Tabelle mit Audit-Tabelle und Spalte `STATUS`: Beim Tippen von `STATUS_ALT` wirft der Zwischenstand `STATUS` mitten im Rendern, der Tab zeigt nur noch den Fehler, auch nach „Neu laden“. Heißt eine Basisspalte wie eine eigene Spalte der Vorlage (`AUDIT_USER`), stürzt die Spaltenansicht dieser Tabelle bei jedem Öffnen ab.<br>→ `Questions` und `Review` prüfen dieselben Probleme wie `Plan`; `TableFor` meldet doppelte Basisspalten. | nachgestellt (Ausnahme); Folge in der UI nur gelesen |
| A2 | AA2 | `AP:258-287` | **„Aktuell“, und nach dem nächsten Abgleich scheitert jede DML der Tabelle.** Audit-Tabelle aus einer Vorlage mit Sequence (`AUDIT_ID NUMBER NOT NULL`), jetzt gilt die eingebaute Vorlage mit Identity: Ihr Trigger lässt `AUDIT_ID` weg. Der Plan vergleicht Identity und Default nie. Neue Spalte im Designer → Trigger neu geschrieben → ORA-01400 bei jedem INSERT, UPDATE und DELETE.<br>→ Füllt die Vorlage eine Spalte selbst und ist die vorhandene NOT NULL ohne Identity und Default: Problem. Ein fehlender Default lässt sich nachziehen. | nachgestellt, ORA-01400 gemessen |
| A3 | AS1, AG1, AC26 | `Core/Compare/SchemaCompareLoader.cs:56`, `Dialog:204`, `Dienst:378` | **Das DDL läuft auf einer anderen Datenbank als der verglichenen.** Gelesen wird mit dem gespeicherten Profil, ausgeführt auf der offenen Session. Adresse von Server A auf B geändert und „Neu verbinden?“ mit „Später“ beantwortet: Der Vergleich liest B, der Lauf ändert A – unter demselben Namen. Umgekehrt bleibt eine Matrix von A stehen, wenn das Profil danach auf B zeigt. Beim Standardschema steht sofort der neue Name über den alten Daten.<br>→ Adresse, User und Schema beim Lesen an der Seite festhalten, vor Lauf und „Im SQL-Editor öffnen“ mit der offenen Verbindung vergleichen, sonst sperren und den Grund nennen. Beschriftung aus dem Snapshot. | Beschriftung nachgestellt; Weg nachgeprüft. Selten, aber mit größtem Schaden |

### Mittel – Vergleich und DDL-Vorschlag

| # | IDs | Ort | Befund | Sicherheit |
|---|---|---|---|---|
| A4 | AC1 | `W:301-337` | **Geänderter Schlüssel: Das Skript löscht den Index des Schlüssels, den es gerade angelegt hat** → ORA-02429, alles danach fehlt. Trifft jeden benannten PK oder UK mit geänderten Spalten; bei nur anderem Index (REVERSE, INVISIBLE) dauerhaft.<br>→ Kein Schritt für den Index eines neu angelegten Schlüssels, sonst ein Hinweis. | nachgestellt, gemessen |
| A5 | AC2 | `W:290-295` | **`USING INDEX (CREATE …)`, obwohl es den Index im Ziel schon gibt** → ORA-00955. Weicht nur der Zustand des Schlüssels ab, ist der alte dann schon gelöscht: Das Ziel steht ohne Primärschlüssel da.<br>→ Vorhandenen Index nutzen (`IndexAdvice.BacksKey`). | nachgestellt, gemessen |
| A6 | AC3 | `W:347-366`, `:618` | **Schlüssel über einem nicht eindeutigen Index:** Der Vorschlag legt Schlüssel und Index getrennt an → ORA-01408, auch bei ganz neuen Tabellen.<br>→ dieselbe Regel wie A5. | nachgestellt, gemessen |
| A7 | AC4 | `Core/Ddl/DdlScript.cs:19` | **Der Schlüssel wird vor dem FK gelöscht, der auf ihn zeigt** → ORA-02273 beim ersten Statement, bei jedem Versuch. Der Designer löst das seit R18.<br>→ FKs in einer eigenen Stufe davor. | nachgestellt, gemessen |
| A8 | AC5, AC8 | `CC:248-252`, `W:255-273` | **Zwei Statements, die Oracle sicher ablehnt:** `MODIFY (… NULL)`, wenn NOT NULL nur vom Primärschlüssel kommt (ORA-01451), und `DROP CONSTRAINT` für den Schlüssel einer IOT (ORA-25188).<br>→ Hinweis statt Statement, wie im Designer. | nachgestellt, gemessen |
| A9 | AC7, AC23, AG5, AT3 | `W:269-273`, `Dialog:300` | **Die Bestätigung verschweigt Folgen, die der Vorschlag kennt.** `CREATE OR REPLACE VIEW` löscht INSTEAD-OF-Trigger, die View liest weiter im Schema der Referenz, ein Schlüssel wird gelöscht und neu angelegt: Alles steht nur im Skript, nicht in der Bestätigung, auch auf Prod. Ein Check `MENGE >= 0` → `> 0` wird erst gelöscht; scheitert das neue ADD an einer Zeile mit 0, gibt es gar keine Prüfung mehr.<br>→ Alle Warnungen ausführbarer Schritte in die Bestätigung; Checks wie im Designer erst neu, dann alt. | nachgestellt (Check), Rest nachgeprüft |
| A10 | AC6 | `SchemaDiff.cs:269`, `W:245` | **Gleicher Constraint mit anderem Namen gilt als fehlend und zusätzlich.** Das Skript legt ihn doppelt an: FK ORA-02275, UNIQUE ORA-02261, ein CHECK still ein zweites Mal. Deine Entscheidung zu WP-20 sagt „zählen nicht als Abweichung“, ein Test hält das Gegenteil fest.<br>→ Nach dem Namen auch benannte mit gleichem Inhalt paaren; im DDL ein Umbenennen-Hinweis. **Frage 1.** | nachgestellt, gemessen |
| A11 | AC9 | `Defs:49-122`, `CC:223` | **Defaults mit dem eigenen Schema: erst falsche Abweichung, nach dem Lauf falsche Gleichheit.** Oracle speichert `"ERP"."SEQ"."NEXTVAL"`. Gegen ERP_TEST gilt jede Spalte mit Sequence-Default als abweichend. Der Schritt läuft, und danach zieht ERP_TEST Nummern aus der Sequence von ERP – die Matrix sagt „gleich“.<br>→ Eigenes Schema beim Vergleich weglassen wie bei Views; weicht mehr ab, das Zielschema einsetzen oder nur ein Hinweis. | nachgestellt, Schreibweise gemessen |
| A12 | AC12 | `Core/Oracle/OracleSchemaReader.cs:160`, `Core/Ddl/OracleDdl.cs:149` | **Ein FK auf eine nicht sichtbare Tabelle lässt den ganzen Vorschlag ausfallen,** auch für alle anderen gewählten Objekte. Zwei solche FKs gelten als gleich, egal wohin sie zeigen. Trifft genau den reinen Lese-User, den wir für Prod empfehlen.<br>→ „Nicht verglichen“, im DDL ein Hinweis. | nachgestellt, Sichtbarkeit gemessen |
| A13 | AC14 | `OracleSchemaReader.cs:23-37` | **Objekte ohne Leserecht stehen als „fehlt“ in der Matrix,** der Vorschlag lautet `CREATE TABLE`.<br>→ Ist der User nicht der Owner, an der Seite und im Skript sagen, dass nur lesbare Objekte zählen. | gemessen |
| A14 | AC10 | `OracleSchemaReader.Snapshot.cs:123`, `ObjectDetails.cs:84` | **`NOT NULL ENABLE NOVALIDATE` ist unsichtbar:** Das Dictionary sagt „nullable“, der Check wird als „gehört zur Spalte“ weggefiltert. Die Matrix sagt „gleich“, eine neue Tabelle verliert die Regel. Ebenso ein unbenanntes `CHECK (X IS NOT NULL)`.<br>→ Nur wegfiltern, wenn die Spalte NOT NULL ist. | gemessen |
| A15 | AC11 | `SchemaDdl.cs:96-104`, `W:450` | **Der Dialog sagt „gleich“, obwohl die Matrix eine Abweichung zeigt** (nur andere Spaltentypen einer View, nicht verglichene Definition). Bei MViews stimmt auch die Begründung „folgt der Tabelle“ nicht: Der Container bleibt bei der alten Länge.<br>→ „Gleich“ nur ohne abweichende Zeile, sonst ein Hinweis mit Grund. | nachgestellt, MView gemessen |
| A16 | AC13 | `CC:98-101` | **Ein Kommentar im Ziel wird gelöscht, ohne dass die Matrix ihn je zeigt:** Weicht die Spalte aus anderem Grund ab, läuft `COMMENT … IS ''` mit. Das Protokoll zu `fix-compare-table-comment` beschreibt das Mitlaufen, nicht das Löschen.<br>→ Kein Kommentarschritt für vorhandene Spalten. | nachgestellt |
| A17 | AC15 | `OracleSchemaReader.cs:26-31` | **Log-Tabellen von MViews (`MLOG$_…`) und externe Tabellen gelten als normale Tabellen.** Der Vorschlag legt sie als solche an, danach „gleich“.<br>→ Logs auslassen, „extern“ als Merkmal wie IOT. | Dictionary gemessen, Rest nachgeprüft |
| A18 | AG3 | `SchemaDdl.cs:45` | **Ein Kommentar in einer View aus Datenbank A wird im Skript für B zu ausführbarem SQL.** `Script` macht aus CR, NEL, LS und PS echte Zeilenumbrüche. `-- alt<LS>; DROP TABLE X` ist für Oracle ein Kommentar, im SQL-Editor ein zweites Statement. Der direkte Lauf ist nicht betroffen, die Bestätigung im Editor zeigt es.<br>→ Nur `\n` ersetzen; steht so ein Zeichen in einem Kommentar, nur ein Hinweis. | nachgestellt, gemessen |
| A19 | AG4 | `W:515` | **Eine View mit `WITH FUNCTION` sperrt die ganze Auswahl** und zerfällt im SQL-Editor in Bruchstücke. Gültig in Oracle.<br>→ Jedes fertige Statement vorab durch die Schranke des Schemaweges; was sie ablehnt, wird ein Hinweis mit Grund. | nachgestellt, gemessen |
| A20 | AS2 | `Dienst:331`, `:633`, `Dialog:242` | **Reißt die Verbindung im Lauf, verschwindet, was gelaufen ist:** Das Neulesen scheitert, der Dialog schließt, „3 von 5 ausgeführt“ ist weg. Bei drei Seiten springt er auf ein anderes Ziel.<br>→ Ergebnis an der Seite halten und immer auch als Meldung mit Zielnamen. | nachgestellt |
| A21 | AS3, AG2, AT1 | `Dienst:331` | **Nach einem Abbruch beim ersten Statement wird das Ziel nicht neu gelesen,** obwohl es gelaufen sein kann. „Ausführen“ bietet es wieder an; ein unbenannter Check wird doppelt angelegt.<br>→ auch bei `Uncertain` lesen, wie der Designer. | nachgestellt, Check gemessen |
| A22 | AS4 | `Dienst:445-535` | **Ein Lauf auf einem zweiten Ziel wirft das erste still aus der Matrix,** solange es noch neu gelesen wird.<br>→ Jede Seite unabhängig lesen. | nachgestellt |
| A23 | AS5 | `Dialog:273`, `DdlDraftPanel` | **Wird die Seite während des Laufs neu gebaut, lässt er sich nicht mehr abbrechen:** kein „Abbrechen“, kein „Session trennen“, Dialog und Beenden gesperrt. Auslöser: Link, Trennen in einem anderen Fenster, WebView-Absturz.<br>→ Fortschritt und Abbruch im Dienst halten. | nachgeprüft |
| A24 | AS6 | `SchemaComparePage.razor:262`, `ViewDefinitionDialog.razor:78` | **Der Definitionsdialog stürzt ab oder nennt die falsche Verbindung,** wenn darunter eine Seite ausfällt: alte Zeile, neue Spaltenköpfe.<br>→ Beschriftungen beim Öffnen festhalten oder mit der Matrix schließen. | nachgeprüft |

### Mittel – Audit

| # | IDs | Ort | Befund | Sicherheit |
|---|---|---|---|---|
| A25 | AA3 | `AP:172` | **Eine Umbenennung in der Tabelle benennt eine eigene Spalte der Vorlage um.** Basisspalte `AUDIT_USER` → `BENUTZER`: Auch die Audit-Spalte heißt dann `BENUTZER`; wer früher geändert hat, steht dort und wird mit Basiswerten vermischt. Heute verdeckt A1 den Weg im Designer, der Rollout erreicht ihn.<br>→ Nur Kopien von Basisspalten umbenennen; zusammen mit A1. | nachgestellt |
| A26 | AA4, AT2 | `AuditStatus.cs:91` | **„Aktuell“, obwohl Werte still beschnitten werden:** `TIMESTAMP WITH TIME ZONE` in eine `DATE`-Spalte. Der Plan warnt, die Zeile nicht.<br>→ In Zeile und Details nennen. | nachgestellt |
| A27 | AA5 | `AP:98-104` | **Ob erst die Tabelle oder erst die Audit-Tabelle wächst, entscheidet das Alphabet.** Bei `ADRESSE` zuerst die Tabelle: Bricht der Lauf dazwischen ab, scheitert jede DML mit langen Werten im Trigger (ORA-12899).<br>→ Audit-Tabelle immer zuerst wachsen lassen. | nachgestellt |
| A28 | AA6 | `AT:221-226` | **Eine Vorlage mit `REFERENCING NEW AS n` ist für immer „veraltet“;** jeder Abgleich schreibt denselben Trigger neu.<br>→ Namen aus `REFERENCING` lesen, den fertigen Text prüfen. | nachgestellt |
| A29 | AA7 | `DefaultAuditTemplate.sql:42` | **Der Trigger übersieht echte Änderungen:** andere Zeitzone bei gleichem Zeitpunkt, und Groß-/Kleinschreibung, wenn die App `NLS_COMP=LINGUISTIC` setzt.<br>→ Zeitzonen-Typen über `UPDATING` prüfen; Text byteweise vergleichen. **Frage 2.** | gemessen |
| A30 | AA8 | `AuditLoader.cs:26`, `OracleSchemaReader.PlSql.cs:14` | **„Trigger fehlt“ beim reinen Lese-User, obwohl alles stimmt.** `ALL_OBJECTS` zeigt ihm den Trigger nicht, `ALL_TRIGGERS` schon.<br>→ Vorhandensein aus `ALL_TRIGGERS`; ist nur die Gültigkeit unbekannt, das sagen. | gemessen |
| A31 | AA10 | `AP:262-265` | **Virtuelle Audit-Spalte gilt als passend.** Der Trigger kompiliert, danach scheitert jede DML mit ORA-54013; die Zeile sagt „aktuell“. Ebenso `GENERATED ALWAYS`.<br>→ Problem melden. Vom Agenten als K gemeldet, nach der Messung M. | nachgestellt, gemessen (virtuell) |
| A32 | AG6 | `AT:244-262` | **Tabellen-, Trigger- und Typnamen können im Trigger zu Code werden** (Rest von A41 aus dem Tabellen-Review): Zeilenumbruch im Namen hinter `-- … {table}`, oder `'{table}'` bei einer Tabelle `O'NEIL`.<br>→ Steuerzeichen überall als Problem; Platzhalter für den Tabellennamen im Literal; `'` im Literal als Problem. | nachgestellt (Umbruch) |
| A33 | AS7 | `Zeile:153`, `TabView.razor:151` | **Die Zeile bleibt auf „aktuell“, auch nach `ALTER TRIGGER … DISABLE`, „Schema neu laden“ und F5.** Sie liest nur neu, wenn sich die Basistabelle ändert; als einzige F5-Ansicht bekommt `ColumnsView` keine `Version`.<br>→ `Version` durchreichen, bei neuem Schemastand oder neuer Vorlage lesen. | nachgeprüft |
| A34 | AS8 | `Zeile:178` | **Scheitert das Lesen, verschwindet die Zeile wortlos,** ebenso bei einer kaputten Vorlage.<br>→ „Nicht gelesen“ mit Grund und „Neu laden“. | nachgeprüft |
| A35 | AS9 | `AuditLoader.cs:21` | **Die Audit-Tabelle kommt aus dem Cache,** obwohl der Kommentar „fresh“ sagt; „Neu laden“ ändert daran nichts. Hat ein Kollege die Spalte schon ergänzt, scheitert der Plan mit ORA-01430, nachdem die Basistabelle geändert ist.<br>→ `RereadDetailsAsync`. | nachgeprüft |
| A36 | AG7, AS10 | `Core/IO/CachedFileRead.cs:55`; `FerretGrid.razor:344`, `TableDesigner.razor:35`, `Zeile:160`, `AuditSettings.razor`, `ConnectionDialog.razor:238` | **Die Vorlagendatei wird auf dem UI-Thread angesehen.** Liegt sie auf einer Freigabe und das VPN ist still, steht die App bei jedem Öffnen, Filtern und Sortieren **irgendeiner** Tabelle bis zum SMB-Timeout, nach 3 s wieder.<br>→ Beim Rendern den letzten Stand nehmen, im Hintergrund mit Zeitgrenze nachsehen. | Thread nachgeprüft, Dauer nicht gemessen |
| A37 | AS11 | `FerretGrid.razor:336`, `GridAuditChanges.cs:190` | **Nach der 10-s-Grenze ist die Hervorhebung nur bis zum nächsten Filter aus,** dann belegt sie die Session wieder 10 s. Entschieden war „für den Tab aus“, ADR 0036 sagt „plant neu“.<br>→ Am Tab merken, bis sich Vorlage, Einstellung oder Schema ändert. **Frage 3.** | nachgeprüft |

### Klein

| # | IDs | Befund und Vorschlag |
|---|---|---|
| A38 | AC16 | Der Index neben einem deaktivierten Schlüssel verschwindet ohne Schritt und Hinweis (`W:347`). |
| A39 | AC17, AC18 | Falsche Gleichheit: `q'[it's A]'` = `q'[it's a]'`, ein Apostroph in einem Kommentar, `"USER"` (Spalte) = `USER` (Funktion). → über den `SqlTokenizer`, `OracleIdentifier.NeedsQuotes`. Nachgestellt. |
| A40 | AC19 | Ist eine Seite unbekannt, verdeckt sie Abweichungen der übrigen untereinander (`SchemaDiff.cs:125`, `:417`). |
| A41 | AC20, AC21, AC22 | Abweichung ohne Hinweis: Spaltenreihenfolge nach einem ADD; View-Spalte in anderer Schreibweise, wenn das Ziel links steht; vorhandener Index mit anderer Eindeutigkeit. |
| A42 | AC24 | `TIMESTAMP` → `DATE` läuft ausführbar und schneidet Sekundenbruchteile ab, mit Warnung in der Bestätigung. Invariante 2 sagt „nur ein Kommentar“. **Frage 4.** |
| A43 | AC25 | Ausdrücke an der LONG-Grenze und nicht gelesene Defaults gelten als bekannt; `DROP INDEX` nimmt immer den Owner des Ziels. |
| A44 | AG8 | Tabelle oder Spalte `ENABLE`/`DISABLE`: Der Trigger wird sofort eingeschaltet angelegt (`TriggerDdl.cs:134`). Nachgestellt; dass Oracle solche Namen nimmt, gemessen. |
| A45 | AG9 | Schreibt die Vorlage selbst `ENABLE` in den Kopf oder ein festes `ON KUNDEN`, wird nichts gemeldet. **Frage 5.** |
| A46 | AG10 | Parsen einer großen falschen Datei: quadratische Laufzeit, ein Eintrag je Zeile. → Größengrenze, nach 50 Fehlern aufhören. |
| A47 | AG11 | `null` bei den Seiten in `comparisons.json` legt die Vergleichsseite bis zum Neustart lahm. Nachgestellt. |
| A48 | AA9, AA13 | Abgleich unnötig gesperrt: Primärschlüssel in der Audit-Tabelle; `NUMBER(10)` → `NUMBER(10,2)` gilt als „jede DML scheitert“, tatsächlich rundet Oracle (gemessen), und Verbreitern ginge. |
| A49 | AA11, AA12 | Vorlagendatei: Sonderzeichen in Literalen werden vor dem Parsen ersetzt (der Fix aus R12 wirkt nur im Test); eine ANSI-Datei landet mit `�` in der Datenbank. |
| A50 | AA14, AA15 | Hervorhebung: auf RAC kann `AUDIT_ID` gegen die Zeit laufen (Verdacht); bei einem Basisschlüssel `TIMESTAMP(8/9)` bleibt sie leer. |
| A51 | AA16 | Ein Objekttyp namens `TIMESTAMP_…` gilt als vergleichbar, der Trigger kompiliert nicht. |
| A52 | AS12, AS13 | Kurzes Fenster mit altem Skript, während die Matrix rechnet; eine unerwartete Ausnahme lässt den Stand von vor dem DDL stehen. |
| A53 | AS14 | `comparisons.json`: Überlappendes Speichern verliert eine Änderung; ein gescheitertes Löschen macht den Vergleich „ungespeichert“. Letzteres nachgestellt. |
| A54 | AS15 | `SchemaCache`: `ForeignKeys` vor `_outgoing` gesetzt; Audit-Beziehungen können bis zum nächsten Laden alt bleiben. |
| A55 | AS16 | Die Hervorhebung fragt auch für längst weggescrollte Blöcke, der sichtbare kommt zuletzt. |
| A56 | AS17, AS18, AS19 | Zwei Fenster öffnen beide die Bestätigung; die Auswahl wird nach überholtem Rechnen nicht ausgedünnt; zwei Profile auf dasselbe Schema: nur eines wird neu gelesen. |
| A57 | AT4 | Heißt der Primärschlüssel im Ziel anders, spricht der Hinweis von „nur anderer Schreibweise“ (`W:265`). Nachgestellt vom Agenten. |

## Teil B – Struktur

| # | IDs | Vorschlag | Aufwand |
|---|---|---|---|
| B1 | AC | **Eine Regel für Schlüssel, Index und FK-Reihenfolge:** `DdlWriter` nutzt `IndexAdvice.BacksKey` und die Reihenfolge des Designers statt eigener Kopien (`BackingIndex`, `SameColumns`). Trägt A4–A8. | M |
| B2 | AS | **Der Lauf gehört dem Dienst:** Ziel, Herkunft der Daten, Fortschritt, Abbruch und Ergebnis in `SchemaCompareService` statt im Panel. Trägt A3, A20–A23. | M |
| B3 | AC | **Ausdrücke normalisieren nur über den `SqlTokenizer`:** `CompareDefinitions.Normalize` und `ViewText.Normalize` zusammenlegen. Trägt A11, A39. | S |
| B4 | AG, AS | **Dateien, die beim Rendern gefragt werden, nur über einen Hintergrund-Blick:** `CachedFileRead` bekommt „letzter Stand, dann nachsehen“. Betrifft alle seine Nutzer. Trägt A36. | M |

## Teil C – Tests

Mutations-Stichprobe (AT): 51 Brüche, je gegen Core.Tests (4881) und UI.Tests (2157), zwei davon gleichwertig. Von den 49 übrigen fängt **31 kein Unit-Test**. Matrix, DDL-Texte, Audit-Planer und Vorlagen-Parser sind gut gesichert; offen ist die Verdrahtung.

| # | IDs | Lücke | Schwere |
|---|---|---|---|
| C1 | AT5 | **Kein Test rendert den DDL-Dialog oder die Vergleichsseite** (M12–M14, M49–M51). Am schwersten wiegt M12: Dass Hinweise wie ein auskommentiertes `DROP TABLE` nicht laufen, hängt an einem einzigen Filter im Dialog; `DesignPlan.Runnable` und `DdlDraftPanel` fragen `IsExecutable` nicht.<br>→ bUnit-Test mit drei Seiten, die linke gescheitert; dazu eine zweite Sperre in `Runnable` oder `RunDdlAsync`. | M |
| C2 | AT6, AT7 | **Wettläufe im Vergleich** (M19–M21, M23) und die Referenz nach einer gescheiterten Seite (M04). | M |
| C3 | AT8, AT9 | **Welche Vorlage gefragt wird:** Rollout, Grid und Zeile könnten die der Verbindung übergehen (M26–M28), eine kaputte ließe die alte weitergelten (M25), eine Änderung gleicher Länge bliebe ungelesen (M24). | M |
| C4 | AT10 | **„Aktuell“** trotz ausgeschaltetem Trigger, Trigger auf fremder Tabelle, ungültigem Trigger oder gescheitertem Lesen (M30–M33). `AuditLoader` und die Zeile haben keinen Unit-Test. | M |
| C5 | AT11 | Bekommt nur die Vorlage eine eigene Spalte, bliebe der Trigger alt (M35). | M |
| C6 | AT12 | Umbenannter Schlüssel oder Index: DROP + CREATE statt Hinweis (M06, M07). | M |
| C7 | AT13 | **`SchemaDdlTests` (Unit und Integration) laufen über einen Nachbau von `SchemaDiff`,** der Schlüssel nach Name paart und Kommentare zählt. Matrix → DDL gegen Oracle prüft für Tabellen niemand. Umstellen geht: 67 von 68 Unit-Tests bleiben grün. | M |
| C8 | AT14 | Hervorhebung auf der Zeitreise, kein `Clear` nach Commit und Rollback (M40, M41). | M |
| C9 | AT15 | Der Fehlertext einer Prod-Seite käme unmaskiert ins Log (M45). | M |
| C10 | AT16–AT18, AT20 | Kleinere Lücken: M09, M10, M22, M37; das Lesen einer View über 32 767 Zeichen auch nicht in der Integration. | K |
| C11 | AT | Schwache Tests: `Column_comment_is_set_or_cleared` (grün nur wegen des Nachbaus, C7); `A_cancelled_comparison_that_ends_late…` fängt weder M19 noch M21; `A_broken_template_is_reported…` prüft nur fehlende Dateien. | K |
| C12 | AT | Unter Last wacklig: sechs Tests mit Zeitgrenze (`SqlRedactionTests.Many_literals…`, `SqlScriptTests.A_long_line_of_divisions…`, `SqlFormatTests.Taking_an_edit_back…`, `SqlScriptPlanTests.A_block_of_many_statements…`, `ModelHostProcessTests.Disposing_the_console…`, `SessionLifetimeTests.A_cancelled_read_that_only_waited…`). Nicht Teil dieses Ablaufs, in den Backlog. | K |

**Überflüssig** (Gegenprobe gemacht): `SchemaCacheAuditTests.An_audit_table_of_an_audit_table_is_not_paired` und `…A_template_without_the_table_in_the_name_pairs_nothing` (beide fängt `AuditPlannerTests.A_name_two_tables_would_share_and_an_audit_table_of_an_audit_table_pair_nothing`). Nur gelesen: die zweite Prüfung in `AuditDesignRulesTests.A_template_that_turns_up_later…`.

### Mutationstabelle

| Nr | Inv. | Bruch | Gefangen |
|---|---|---|---|
| M01 | 1 | Nur die gekürzte Seite ist unbekannt, nicht die ganze Zeile | ja |
| M02 | 1 | FK-Ziel immer ohne Owner | ja |
| M03 | 1 | Eigenes Schema der Seite ignoriert | ja |
| M04 | 1 | Referenz nach gescheiterter Seite nicht umgerechnet | **niemand** |
| M05 | 1 | Unsichtbare Spalten zählen in der Reihenfolge | ja |
| M06 | 2 | Constraint umbenannt: DROP + ADD statt Hinweis | **niemand** |
| M07 | 2 | Index umbenannt: DROP + CREATE statt Hinweis | **niemand** |
| M08 | 2 | Virtuelle Spalten nicht zuletzt | ja |
| M09 | 2 | Neuer Constraint gilt immer als risikolos | **niemand** |
| M10 | 2 | COMPILE auch bei ungültiger Referenz | **niemand** |
| M11 | 2 | `ON DELETE SET NULL` fällt weg | ja |
| M12 | 3 | Hinweise gelten im Dialog als lauffähig | **niemand** |
| M13 | 3 | Neuer Vergleich baut den Vorschlag nicht neu | **niemand** |
| M14 | 3 | Ein Fehler erreicht den Dienst nicht | **niemand** |
| M15 | 3 | Nach Teil-Fehler nicht neu gelesen | ja |
| M16 | 3 | DDL trotz offener Transaktion | niemand (die Integration prüft es, nicht ausgeführt) |
| M17 | 3 | Sperre im Editor weg | gleichwertig (der Manager lehnt vorher ab) |
| M18 | 3 | Rollback gescheitert, DDL läuft trotzdem | ja |
| M19 | 4 | Alter Lauf setzt die Seiten des neuen zurück | **niemand** |
| M20 | 4 | Überholte Matrix wird übernommen | **niemand** |
| M21 | 4 | Abgelöster Lauf berechnet die Matrix trotzdem | **niemand** |
| M22 | 4 | Als gespeichert gezeigt, bevor geschrieben | **niemand** |
| M23 | 4 | Andere Seiten verwerfen die laufende Matrix nicht | **niemand** |
| M24 | 5 | Nur die Länge der Vorlagendatei entscheidet | **niemand** |
| M25 | 5 | Kaputte Vorlage: Die alte gilt weiter | **niemand** |
| M26 | 5 | Rollout fragt ohne Profil | **niemand** |
| M27 | 5 | Audit-Zeile fragt ohne Profil | **niemand** |
| M28 | 5 | Schema-Cache fragt ohne Profil | **niemand** |
| M29 | 5 | Kaputte Gruppen-Vorlage übergangen | ja |
| M30 | 6 | Ausgeschalteter Trigger zählt nicht | **niemand** |
| M31 | 6 | Trigger auf anderer Tabelle zählt nicht | **niemand** |
| M32 | 6 | Trigger gilt immer als gültig | **niemand** |
| M33 | 6 | Gescheitertes Lesen = „kein Audit“ (Zeile) | **niemand** |
| M34 | 6 | Gescheitertes Lesen = „kein Audit“ (Designer) | ja |
| M35 | 7 | Neue Audit-Spalte schreibt den Trigger nicht neu | **niemand** |
| M36 | 7 | Trigger ohne Statusprüfung eingeschaltet | ja |
| M37 | 7 | `{name}` nicht maskiert | **niemand** |
| M38 | 7 | Frühere Umbenennung vergessen | ja |
| M39 | 7 | Länge des Werts statt der größeren | ja |
| M40 | 8 | Hervorhebung auch auf der Zeitreise | **niemand** |
| M41 | 8 | Neuladen ohne `Clear` | **niemand** |
| M42 | 8 | Zeilen ohne Basisschlüssel mitgefragt | gleichwertig (NULL trifft keine Zeile) |
| M43 | 8 | Kopierte Beziehungen nicht markiert | ja |
| M44 | 8 | Audit-Tabelle gilt als die Entity | ja |
| M45 | 9 | Log ohne Maskierung | **niemand** |
| M46 | 9 | Default mit Bind oder `;` erlaubt | ja |
| M47 | 9 | Hinweis nur an LF auskommentiert | ja |
| M48 | 9 | Kein Umbruch nach `--` am Ausdrucksende | ja |
| M49 | 3 | Skript geht an die falsche Verbindung | **niemand** |
| M50 | 3 | Lauf auf der falschen Verbindung | **niemand** |
| M51 | 4 | Referenz rutscht beim Entfernen einer Seite | **niemand** |

## Teil D – Doku

| # | Vorschlag |
|---|---|
| D1 | `ddl.md`: Messwerte dieses Reviews (A4–A8, A10, A11, A14, A15, A31), eine Zeile je Regel. `plsql-dictionary.md`: `ALL_OBJECTS` zeigt fremde Trigger nicht, `ALL_TRIGGERS` schon. |
| D2 | `docs/audit-templates.md` („Basistabelle vor der Audit-Tabelle“) und der Kommentar an `AuditPlanner.Combine` („does not matter“) stimmen nach A27 nicht. |
| D3 | Kommentar an `AuditLoader.LoadAsync`: „fresh from the dictionary“ gilt nicht für die Audit-Tabelle (A35). |
| D4 | ADR 0036 und CHANGELOG widersprechen sich bei „für den Tab aus“ (A37). |
| D5 | Backlog `compare-designer-audit.md`: Der Markdown-Export maskiert seit R15 auch HTML; Kommentare schreibt der Vorschlag nicht nur für neue Tabellen (A16). |

## Fragen an den Nutzer

1. **A10:** Sollen Constraints und Indizes mit gleichem Inhalt und anderem Namen eine gemeinsame Zeile bekommen, ohne als Abweichung zu zählen? Vorschlag: ja, wie bei WP-20 entschieden; im Skript nur ein Umbenennen-Hinweis.
2. **A29:** Soll die eingebaute Vorlage geändert werden? Vorschlag: ja. Vorhandene Trigger bleiben, bis sie neu geschrieben werden, und gelten nicht als veraltet. Eigene Vorlagen ändert FerretSharp nicht.
3. **A37:** Hervorhebung nach der Zeitgrenze für den Tab aus lassen, bis sich etwas ändert? Vorschlag: ja.
4. **A42:** `TIMESTAMP` → `DATE` weiter ausführbar mit Warnung oder nur als Kommentar? Vorschlag: ausführbar lassen und die Invariante anpassen.
5. **A45:** Eine Vorlage mit `ENABLE` im Kopf oder fester Tabelle hinter `ON` als Fehler melden? Vorschlag: ja.
6. **Umfang und Reihenfolge:** Vorschlag: alles in einem Paket R19, erst B1 bis B4, dann Teil A nach Schwere mit Tests, dann C und D. Alternative: zuerst nur A1 bis A3 als kleiner Fix, der Rest danach.

## Entscheidungen des Nutzers (2026-12-24)

„Alles wie vorgeschlagen“: Teile A bis D in einem Paket (R19), die Fragen 1 bis 5 nach den Vorschlägen, nichts gepusht.

1. **A10:** Constraints und Indizes mit gleichem Inhalt und anderem Namen stehen in einer Zeile und zählen nicht als Abweichung; im Skript nur ein Umbenennen-Hinweis.
2. **A29:** Die eingebaute Vorlage wird geändert. Vorhandene Trigger bleiben, bis sie neu geschrieben werden, und gelten nicht als veraltet. Eigene Vorlagen ändert FerretSharp nicht.
3. **A37:** Nach der Zeitgrenze oder einem Fehler bleibt die Hervorhebung für den Tab aus, bis sich Vorlage, Einstellung oder Schema ändert.
4. **A42:** `TIMESTAMP` → `DATE` bleibt ausführbar, mit Warnung in der Bestätigung; Invariante 2 wird angepasst.
5. **A45:** `ENABLE`/`DISABLE` im Kopf und eine andere Tabelle hinter `ON` sind Fehler der Vorlage.

## Anhang – Landkarte (Snapshot `9d0e2850`)

### Kern: Typen und Zustände
**Vergleich**
- `CompareSide` (Verbindung, Schema) → `SideState` (UI: lädt, Schritt, Snapshot | Fehler | Passwort fehlt, `Run` = Lauf, dem die Seite gehört).
- `SchemaSnapshot` → `ObjectSnapshot` (Spalten, Constraints, Indizes, Kommentar, Definition, `DefinitionTruncated`, `Invalid`, `MView`, `DependsOn`), gelesen von `OracleSchemaReader.ReadSnapshotAsync`.
- `SchemaDiff.Compare` → `SchemaComparison` (Seiten, Optionen, `CompareRow` mit `CompareCell`: Same | Different | Missing | OtherCase | Unknown); Texte aus `CompareDefinitions` und `ViewText.Normalize`.
- `SchemaDdl.Align` → `DdlWriter` → `DdlProposal` (Schritte `DdlStep`, `Selected`, `Unchanged`, `Script`); Spalten über `ColumnChange` (`ChangeIntent.Unknown`), Texte aus `OracleDdl`, Reihenfolge `DdlScript.Order` mit `ViewRanks`.
- `SchemaCompareService` (Singleton, alle Fenster teilen ihn): `Current`, `Sides`, `Result`/`ResultSides`, `_chosen`, `_open`, `Search`, `ShownRows`, `Ddl` (`DdlChoice`: Referenz, Ziel, `Run`, `Failed`), `_runTarget`/`DdlRunning`, `_matrix` (Zähler der Berechnungen), `_cts`.
- `SavedComparison` ↔ `ComparisonStore` (`comparisons.json`).

**Audit**
- Quelle: `AuditTemplateSource.For(profile)` → `AuditTemplateLoad` (Vorlage | Fehler, Herkunft), Datei über `CachedFileRead`.
- `AuditTemplates.Parse` → `AuditTemplate` (`NamesFor`, `TableFor`, `TriggerFor`; `AuditPattern` = Text mit Platzhaltern und Schleifen).
- `AuditLoader.LoadAsync` → `AuditState` (Tabelle, Trigger, Kommentar); `AuditRead` (UI: liest | gelesen | ungelesen | ohne Vorlage, Generation).
- `AuditStatus.Of` → None | UpToDate | Outdated mit Gründen, fehlenden Spalten, `AuditColumnIssue`, `AuditChange`; `AuditStatus.Pairs` = Audit-Tabelle → Basistabelle.
- `AuditPlanner.Plan`/`Review`/`Combine`/`After` → `DesignPlan` über `TableDesign`.
- `AuditView`/`AuditVersions` → `GridAuditChanges` (Warteschlange, Generation, `_off`) → `AuditMarks`.
- `SchemaCache`: `_template`, `AuditTables`, `LinksOf`, `AuditBaseOf`.

### Gemeinsame Enden
- **(X) Ausführen:** `DdlDraftPanel` → `DdlConfirmDialog` → `StatementRunner.RunDdlAsync` → `DdlAsync` → `WorkspaceManager.ExecuteDdlAsync` → `OracleDataEditor.ExecuteDdlAsync` (Trigger: DISABLE, Status prüfen, ENABLE) → `OracleSession.ExecuteDdlAsync`.
- **(M) Matrix:** `ReadSidesAsync` → `SchemaCompareLoader.LoadAsync` → `ReadSnapshotAsync` → `RecomputeAsync` → `SchemaDiff.Compare`.

### Eintrittspunkte: Vergleich
1. **Seite öffnen und verlassen:** `Shell.razor:63` `ToggleSidePage(ShellPage.Compare)`, `ShellState.ShowCompare`, Zurück, Wechsel der Verbindung (Seite neu gebaut, `@key`), zweites Fenster → `EnsureLoadedAsync`.
2. **Seiten ändern:** Verbindung, Schema, hinzufügen, entfernen → `SetSides` → `ResetSides`.
3. **Gespeicherter Vergleich:** öffnen (`Open`), neu (`New`), speichern, Kopie, löschen → `ComparisonStore`.
4. **Vergleichen:** `CompareAsync()`; mit Passwort nachgereicht `CompareAsync(onlyMissing: true)` → (M).
5. **Abbrechen:** Knopf `Cancel`, oder durch 2, 3, 4.
6. **Optionen:** Referenz, Spaltenreihenfolge (neu berechnet), Nur Unterschiede, Arten, Suche, Aufklappen, Mehr anzeigen (nur Anzeige) → `SetOptionsAsync`, `Visible`.
7. **Objekte wählen:** Zeile, Kopf-Häkchen → `Choose`, `ChooseAll`, `Header`, `Waiting`.
8. **Definition einer View:** `ViewDefinitionDialog`.
9. **Markdown kopieren:** `CompareExport.Markdown`.
10. **DDL-Vorschlag:** `OpenDdl` → `SchemaDdlDialog.OnParametersSet` → `SchemaDdl.Align`; Ziel und Referenz tauschen `SetDdlColumns`; schließen `CloseDdl`.
11. **Ausführen auf dem Ziel:** `RunAsync` → `RequestRun` → verbinden, neu verbinden (`ReconnectInPlaceAsync`), zum Ziel wechseln (gesperrt im Hintergrund) → (X) → `RanAsync` → `CompareSideAsync` → (M).
12. **Lauf abbrechen, Session weg, Seite währenddessen neu gebaut:** `SetRunning`, `_runTarget`, `RunProgress`; Beenden (`CanExit`).
13. **Im SQL-Editor öffnen:** `SchemaComparePage.OpenInEditorAsync` → `ShellState.OpenSqlIn` → `ConnectAsync`. **Speichern …** im Panel: `SaveText`.
14. **Verbindung ändert sich, während der Vergleich steht:** Profil gelöscht, umbenannt, Schema oder Umgebung geändert (`Label`, `OwnerFor`, `TargetProfile`).

### Eintrittspunkte: Audit
15. **Vorlage setzen:** Einstellungen (global, je Gruppe, je Verbindung: `AuditSettings`, `AuditTemplateCheck`, `AuditGroupTemplates`), Verbindungsdialog, Gruppe umbenennen oder zusammenlegen (`ConnectionGroupRename`), Import (`ConnectionImportPlan`), Verbindungsvorlage, von Hand in den JSON-Dateien.
16. **Vorlage lesen:** `AuditTemplateSource.For`/`Load` → `CachedFileRead` → `AuditTemplates.Parse`; Datei ändert sich, fehlt, ist kaputt, liegt auf einer Freigabe.
17. **Audit-Zeile über den Spalten:** `AuditStatusLine.OnParametersSetAsync` → `AuditLoader` → `AuditStatus.Of`; Details, Audit-Tabelle öffnen, „Anlegen“/„Abgleichen“ → Designer.
18. **Plan im Designer:** `TableDesigner.LoadAuditAsync`, `WithAudit`, `CountAsync` (Audit-Teil), „Trigger neu schreiben“, `ReloadAuditAsync` → `AuditPlanner` → (X).
19. **Plan auf Rollout-Zielen:** `RolloutService` (liest den Zustand mit der Vorlage des Ziels), `RolloutPlanner.AuditQuestions`/`WithAudit`.
20. **Schema-Cache:** `ActiveConnection` → `UseAuditTemplate`; `RefreshAuditTemplate` beim Laden, aus dem Grid (erste Zeile), aus dem Modellbericht.
21. **Lesesicht einer Audit-Tabelle:** `LinksOf` in Grid, Formular, Zellmenü, Spaltenmenü, Inspektor, Filterleiste, Detailbereich, Anzeigespalten; `PresentationService.ModelTableOf` → `TablePresentation.Create(columnsOf)`; `AuditBaseOf` im Modellbericht.
22. **Hervorhebung:** `FerretGrid.PlanAuditChangesAsync` → `AuditView.Of` → `GridAuditChanges.Queue` je Block → `ReadAuditChangesAsync` → `QueryBuilder.BuildAuditChanges` → `MarksOf` → `GridRows` → `grid.js`.
23. **Hervorhebung endet:** `Clear` (F5, Commit, Rollback), Zeitgrenze 10 s, Fehler, Einstellung aus, Zeitreise, Tab zu; beobachteter Tab (`ReadSessionData`).

### Vollständig zu lesen (rund 8.600 Zeilen)
- `src/FerretSharp.Core/Compare/`: alle außer `SchemaChanges.cs`. `src/FerretSharp.Core/Audit/`: alle zwölf Dateien samt `DefaultAuditTemplate.sql`.
- `src/FerretSharp.Core/Oracle/OracleSchemaReader.Snapshot.cs`; `src/FerretSharp.Core/IO/CachedFileRead.cs`; `src/FerretSharp.Core/Schema/ViewOptions.cs`.
- `src/FerretSharp.Core/Ddl/`: `ColumnChange`, `DdlScript`, `DdlStep`, `OracleDdl`, `ViewText`, `TriggerDdl`.
- `src/FerretSharp.UI/State/Schema/`: `SchemaCompareService`, `AuditDesignRules`, `AuditGroupTemplates`, `AuditRead`, `AuditStatusSummary`, `AuditTemplateLabel`; `src/FerretSharp.UI/State/Grid/GridAuditChanges.cs`.
- `src/FerretSharp.UI/Components/Pages/`: `SchemaComparePage`, `SchemaDdlDialog`, `ViewDefinitionDialog`, `AuditSettings`, `AuditTemplateCheck`; `Components/Ddl/`: `DdlDraftPanel`, `DdlConfirmDialog`; `Components/Schema/AuditStatusLine.razor`.

### Geteilte Dateien, nur die genannten Teile
- `src/FerretSharp.Core/Schema/OracleTypes.cs`: 205–320 (`IsComparable`, `TryParse`), 345–634 (`ChangeOf`, `Stored`, `FitOf`, `Widened`, `DdlType`).
- `src/FerretSharp.Core/Oracle/OracleSchemaReader.cs`: die Select-Listen am Anfang und 394–554 (`InOrder`, `ReadColumn`, `ReadConstraint`, `ReadIndex`); `.PlSql.cs`: Trigger und ihre Spalten.
- `src/FerretSharp.Core/Schema/SchemaCache.cs`: 180–210, 525–688. `SchemaModel.cs`: `AuditRelation`, `ForeignKeyInfo`, `ColumnInfo`, `TableDetails`. `ObjectDetails.cs`: 20–125, 149–216.
- `src/FerretSharp.Core/Design/TableDesign.cs`: `Plan`, `PlanNew`, `Questions` und die Teile von `Writer`, die ein Audit-Plan durchläuft.
- `src/FerretSharp.Core/Query/QueryBuilder.cs`: 380–480. `src/FerretSharp.Core/Oracle/OracleDataAccess.cs`: 395–470. `OracleDataEditor.cs`: `ExecuteDdlAsync`. `OracleSession.Transactions.cs`: `ExecuteDdlAsync`.
- `src/FerretSharp.Core/ClrModel/TablePresentation.cs`. `src/FerretSharp.UI/State/Grid/PresentationService.cs`: 90–125.
- `src/FerretSharp.UI/State/Workspaces/StatementRunner.cs`: 54–110, 205–400. `WorkspaceLifecycle.Schema.cs`: `RefreshSchemaAsync`. `WorkspaceLifecycle.Connections.cs`: `ReconnectInPlaceAsync`, `CanExit`.
- `src/FerretSharp.UI/Components/Ddl/TableDesigner.razor`: 28–60, 245–262, 505–625, 720–740, 860–890. `RolloutPlanner.cs`: 95–115, 156–256. `RolloutService.cs`: 470–540.
- `src/FerretSharp.UI/Components/Grid/FerretGrid.razor`: 320–395, 470–490, 640–670, 1040–1065, 1135–1155, 1455–1469. `wwwroot/js/grid.js`: 755–780, 1425–1440.
- `src/FerretSharp.UI/State/Shell/ShellState.Pending.cs`: 135–180. `ShellState.Tabs.cs`: 25–50. `State/Connections/ConnectionGroups.cs`: 95–150. `src/FerretSharp.Core/Connections/ConnectionGroupRename.cs`, `ConnectionSearch.GroupEntry`, `Transfer/ConnectionImportPlan.cs`: 150–180, `ConnectionProfile.cs`: 90–214. `ActiveConnection.cs`: 245–265, 570–600.

### Von den Agenten ergänzt
- Verbindung bearbeiten und „Neu verbinden?“ mit „Später“ beantworten: gespeichertes Profil und offene Session laufen auseinander (A3).
- Vergleich mit einem User, der nicht der Owner ist (A12, A13, A30).
- Zweites Ziel im selben Dialog, während das erste neu gelesen wird (A22); zweites Fenster mit offener Vergleichsseite (A56).
- F5, „Schema neu laden“ und DDL aus einem anderen Tab, während die Audit-Zeile steht (A33).
- Vorlage beim Rendern: Hinweis im Verbindungsdialog, alle Pfade der Audit-Einstellungen (A36).
- Zählen für den Audit-Plan (`AuditPlanner.Questions`) ohne die Problemprüfung des Plans (A1).

### Nicht gelesen
Kein Agent las alles: AC ließ die Audit-Dateien aus, AA den Vergleich. Zusammen sind `Core/Compare`, `Core/Audit` und die Snapshot-Abfragen abgedeckt. Nur in Teilen gelesen: `TableDesign`, `TableDesigner`, `SchemaCache`, `FerretGrid`, `RolloutService`, `RolloutPlanner`, `WorkspaceLifecycle`, `StatementRunner`, `ConnectionImportPlan`, `AuditSettings`, `grid.js`. Frühere Reviews und Protokolle wurden überwiegend durchsucht, nicht ganz gelesen.
