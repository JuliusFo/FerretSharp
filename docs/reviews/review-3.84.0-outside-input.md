# Tiefen-Review Eingaben von außen 3.84.0 (2026-12-25)

Teil eines Nachtlaufs. Der Nutzer hat am 2026-12-25 vorab freigegeben, alle Befunde ohne Rückfragen zu beheben. Der Ablauf wurde noch nie vollständig gelesen. Er umfasst alles, was ein anderes Programm oder ein anderer Mensch der laufenden App übergibt: Aufrufe von Agenten über MCP, Links `ferretsharp://`, importierte Verbindungen und Dateien aus geteilten Ordnern.

**Grenzen, Invarianten und Blickwinkel sind ein Vorschlag, nicht bestätigt.** Sie stehen in `.claude/skills/deep-review/flows.md` (`outside-input`).

Zuerst entstand eine **Landkarte** (Anhang): zehn Gruppen von Eintrittspunkten, rund 7.700 Zeilen. Dann lasen drei Agenten nach Blickwinkel, nur lesend:
- **OA** – Agenten (Invarianten 1, 2 und 5)
- **OL** – Links und Seiten (2, 3, 5 und 6)
- **OI** – Import und Dateien anderer (4 und 6)

Tests bewertet die Mutations-Stichprobe unten. Gelesen wurde `3bd7d945` (3.84.0 plus Unreleased).

**Belege:**
- **Nachgestellt** = ein Test zeigte das falsche Verhalten am alten Code, oder er scheitert, sobald der Fix zurückgenommen ist.
- **Gemessen** = gegen Oracle 23 in einem eigenen Container, am MCP-SDK oder als Aufwand bei n und 8n.
- **Am Code** = im Code bestätigt; der Test entstand erst mit dem Fix oder prüft nur einen Teil.

**Ergebnis:** 2× S, 12× M, 23× K, alle behoben; OA2 galt zuerst als widerlegt und hat sich beim Code-Review bestätigt. Umgesetzt als R23 (Branch `wp/r23-review-outside-input`, Protokoll `docs/work-packages/r23-review-outside-input.md`, Release 3.85.0). Vier Befunde sind anderswo behoben: OA1 im Kern und OA2 in `fix/backlog-core`, OA9 und OI2 in R21.

Schwere: **S** falsche Daten, Datenverlust, Sicherheitslücke, Hänger · **M** falsches Verhalten in realistischen Fällen · **K** Kleinkram.

## Invarianten

| # | Invariante (Vorschlag, nicht bestätigt) | Ergebnis vor R23 |
|---|---|---|
| 1 | Ein Agent liest nur auf freigegebenen Verbindungen, nur über die vorhandenen Lesewege, und sieht nirgends eine ausgeblendete Spalte, einen Bind oder ein Literal, das nicht für ihn ist; auf Prod keine freien Abfragen | Lücke: OA3 (Freigabe nur am Anfang geprüft), OA4, OA9. Verbindungen, ausgeblendete Spalten und Fehlertexte halten |
| 2 | Nichts von außen schreibt, führt etwas Änderndes aus, ändert eine Einstellung oder öffnet eine Session, ohne dass der Nutzer auf das klickt, was er gesehen hat | Lücke: **OA1**, **OA2**; OL4, OL10; Rand OA7, OA8, OA12 |
| 3 | Ein Link öffnet genau, was er nennt, auf der bestätigten Verbindung, oder sagt, warum nicht; Werte sind Binds, Namen geprüft | Lücke: OL1, OL2, OL3; Rand OL6–OL9, OL11. Binds und geprüfte Namen halten |
| 4 | Ein Import zeigt vorher, was kommt; nichts lockert still einen Schutz; Passwörter nur im Credential Manager; eine beschädigte Datei kostet ihren Eintrag, nicht die App | Lücke: OI1–OI4, OI6, OI7; Rand OI8–OI14. Passwortfelder halten; ein Passwort in einem fremden Feld nicht (OI5, OI9) |
| 5 | Nur Programme desselben Benutzers erreichen die Pipes; Größe, Zeit und Zahl der Anfragen sind begrenzt, ein kaputter Client blockiert weder App noch Session | Zugang, Zeit und Sessions halten. Lücke: OA10 (Größe und Zahl) |
| 6 | Text von außen erscheint als Text: Kein Steuer-, Umkehr- oder unsichtbares Zeichen ändert, was der Nutzer zu bestätigen glaubt, und keins kommt als etwas anderes ins Log | Lücke: OI5; Rand OA6, OA7, OL5. Name, Gruppe, Umgebung, Host und Dienst halten |

Vier Ursachen tragen die meisten Befunde:
- **Geprüft wurde ein Stand, gehandelt mit einem anderen:** die Freigabe vor dem Lesen (OA3), das Modell vor dem Laden (OL1), die Verbindungen beim Öffnen der Vorschau (OI1).
- **Eine Schranke verließ sich darauf, Text so zu lesen wie die Gegenseite** (OA1; im Kleinen OA8, OI13, OL7).
- **Ein kaputter Teil kostete das Ganze** (OI6, OI10).
- **Der Text, den ein Mensch beurteilen soll, war nicht der, der wirkt** (OA6, OA7, OA12, OL5, OL11, OI3, OI5, OI11, OI12).

## Befunde

Orte ab `src/`: `AG` = `FerretSharp.Core/Agent`, `MCP` = `FerretSharp.Mcp`, `CT` = `FerretSharp.Core/Connections/Transfer`, `Core` = `FerretSharp.Core`, `UI` = `FerretSharp.UI`. Die Zeilen in den Berichten galten dem gelesenen Stand und sind hier weggelassen.

### Schwer

| # | Ort | Befund → Lösung | Beleg | Stand |
|---|---|---|---|---|
| OA1 | `Core/Query/SqlEditor/SqlTokenizer`, `Core/Oracle/StatementGuard` | **Ein Agent konnte mit `run_select` außerhalb von Prod schreiben.** `q'X…X'` nimmt in Oracle fast jedes Zeichen als Trenner; der Tokenizer las einige anders, hielt den Rest des Texts für ein Literal und sah die Funktion mit autonomer Transaktion darin nicht.<br>→ Der Tokenizer liest wie Oracle, die Sperre lehnt Abfragen mit eigener Funktion ab. Für Agenten gilt dazu eine Regel, die an keinem Ende eines Literals hängt (`AgentSql`): `WITH` und `FUNCTION` oder `PROCEDURE` stehen nicht beide im Text, und er enthält nur ASCII und Buchstaben mit Akzent.<br>R23 ergänzt vollbreite Zeichen am Anfang eines Tokens und lehnt für Agenten Inline External Tables ab. | nachgestellt und gemessen: die Funktion schrieb | behoben in `fix/backlog-core`, ergänzt in R23 |
| OA2 | `Core/Oracle/StatementGuard` | **Ein Agent konnte die schreibende Funktion in einem Literal mitbringen,** das ein Datenbank-Package als SQL ausführt; die Wortregeln für Agenten sehen zerteilte Literale nicht.<br>→ Für Agenten sind Packages gesperrt, die SQL als Text ausführen können (`DBMS_…`, `UTL_…` bis auf wenige harmlose). | gemessen am 2026-12-25: `DBMS_XMLGEN.GETXML` mit Text nimmt keine Funktion (ORA-32034), über `DBMS_XMLGEN.NEWCONTEXT` lief sie und schrieb | behoben in PR 3 (`fix/backlog-core`) |

### Mittel

| # | Ort | Befund → Lösung | Beleg | Stand |
|---|---|---|---|---|
| OA3 | `AG/AgentToolbox` | **Freigabe, ausgeblendete Spalten und Prod galten nur am Anfang eines Aufrufs.** Wer sie während eines langsamen Lesens verschärfte, sah die Zeilen trotzdem an den Anbieter des Modells gehen.<br>→ `StillReleased` nach jedem Lesen und vor jedem Statement, das gewartet hat; auch bei Struktur, DDL, Quelltext, Verwendung, Last und Sperren. | nachgestellt | behoben |
| OL1 | `UI/Components/Grid/TabView`, `Core/ClrModel/ClrModelManager` | **Ein Link mit einem Filter über eine Beziehung aus dem C#-Modell zeigte alle Zeilen,** wenn das Modell noch lud: Der Filter ging für immer aus, mit falscher Begründung.<br>→ Der Tab wartet auf das Modell, mit Hinweis und Knopf „Nicht warten“; bis dahin keine Abfrage. | nachgestellt | behoben |
| OL2 | `UI/State/Links/LinkTargetChoice` | **Passten mehrere Verbindungen nur über den Namen, fehlte die Warnung vor der anderen Adresse;** bei einem Treffer kam sie.<br>→ Warnung vor und nach der Wahl. | nachgestellt | behoben |
| OL3 | `UI/State/Links/LinkCopy`, `pages/open` | **Lange Links kommen vermutlich nicht an:** Browser geben externe Protokolle wohl nur bis rund 2.048 Zeichen weiter, die Seite nannte den falschen Grund.<br>→ Der Link wird kopiert, mit Hinweis; die Seite sagt dasselbe. Der zweite Teil des Befunds (eigene Grenze ungeprüft) war beim Umsetzen schon behoben (`fix-backlog-ui.md`) und hat jetzt einen Test. | am Code; die Grenze der Browser ist **nicht gemessen** | behoben |
| OL4 | `UI/Components/Shell/DialogHost` | **Der Dialog eines Links lag unter einer offenen Frage und nahm ihr den Fokus:** Enter oder Esc beantwortete, was niemand sah.<br>→ Er steht im `DialogHost` zuletzt, also oben. | nachgestellt | behoben |
| OI1 | `CT/ConnectionImportPlan`, `Core/Connections/ConnectionManager` | **Der Import schrieb den Stand vom Öffnen der Vorschau zurück.** Eine inzwischen in einem anderen Fenster entzogene Freigabe oder ein gesetzter Schreibschutz ging still verloren.<br>→ Die Profile entstehen im Schreibvorgang aus der aktuellen Liste. Hat sich eine geändert, wird nichts gespeichert und die erneuerte Vorschau gezeigt. | nachgestellt | behoben |
| OI2 | `Core/ClrModel/Host/BuildOutput`, Import | **Die Build-Konfiguration einer importierten Verbindung führte zu einer DLL außerhalb des gezeigten Projekts.** Derselbe Befund wie MG-1 des Reviews `clr-model`.<br>→ Nur ein einfacher Name. Seit OI10 prüft die Vorschau sie erst, wenn „Pfade übernehmen“ angehakt ist; ohne den Haken kommt sie nicht mit. | siehe MG-1 | behoben in R21 |
| OI3 | `CT/ConnectionImportPlan` | **Eine fremde Umgebung „Produktion“ ohne Haken sah in der Vorschau aus wie die eingebaute;** gespeichert wurde eine beschreibbare Verbindung ohne Schutz.<br>→ Eingebaute zählen mit ihrem angezeigten Namen, die fremde heißt „Produktion (2)“; ein nachgemachter Zusatz „· Prod“ fällt weg. | nachgestellt | behoben |
| OI4 | `CT/ConnectionImportPlan` | **Überschreiben ersetzte still das Standardschema,** gegen ADR 0025.<br>→ Das eigene bleibt; nur wo keins steht, kommt das der Datei, und die Vorschau zeigt es. | nachgestellt | behoben |
| OI5 | `Core/Connections`, `UI/Components/Connections/PasswordDialog` | **User und TNS-Alias behielten unsichtbare und umkehrende Zeichen,** ein User `name/passwort` brachte sein Passwort nach `connections.json`.<br>→ Beides wird mit Grund abgelehnt; die Passwortabfrage zeigt User und Adresse in getrennten Elementen. | nachgestellt; wie die WebView solche Zeichen zeichnet, nicht angesehen | behoben |
| OI6 | `CT` (`ImportJson`, `ConnectionInstallations`, `DbeaverConnections`) | **Ein unlesbarer Wert oder ein beschädigtes DBeaver-Projekt verhinderte den ganzen Import.**<br>→ Der Wert zählt als fehlend, das Projekt wird genannt und ausgelassen, eine als ANSI gespeicherte Datei gelesen. | nachgestellt | behoben |
| OI7 | `Core/Scripts/ScriptHeader` | **Ein geteiltes Skript mit Tausenden Kopfzeilen hielt alle Fenster an;** beim Umsetzen fanden sich zwei weitere Stellen mit quadratischem Aufwand (Beschreibung, behaltene Zeilen).<br>→ Höchstens 500 `@param` und 500 `@target`, der Rest wird gemeldet und bleibt erhalten; ein Durchgang. | nachgestellt, gemessen: 8-fache Größe kostete das 68- bzw. 87-Fache | behoben |

### Klein

| # | Befund → Lösung | Beleg | Stand |
|---|---|---|---|
| OA4 | `app_statements` zeigte Zahlen, wenn mehrere Verbindungen zur App passen und eine Spalten ausblendet. → Ein Kandidat mit Mustern genügt. | nachgestellt | behoben |
| OA5 | Ein abgebrochener Aufruf stand als beantwortet im Dock. → „Cancelled …“. | nachgestellt | behoben |
| OA6 | Lange Lücken und unsichtbare Zeichen schoben den Rest einer Abfrage im Dock aus dem Bild. → Leerraum wird ein Zeichen, Unsichtbares erscheint als `\uXXXX`. | nachgestellt | behoben |
| OA7 | Im Vorschlagsdialog waren Schlüssel nicht eindeutig zu lesen, einige unsichtbare Zeichen gingen durch, ein Löschen weit unten fiel nicht auf. → Schlüssel je Spalte in eigener Zeile mit Leerraum, Zählzeile mit den Löschungen zuerst, Füllzeichen abgelehnt. | nachgestellt | behoben |
| OA8 | „1.500“ eines Agenten wurde in ganzzahligen Spalten 1500. → Abgelehnt in Filter, Wert und Schlüssel. | nachgestellt | behoben |
| OA9 | `column_usage` gab Agenten volle Quellpfade samt Benutzernamen. → Relativ zur Solution. | siehe R21 | behoben in R21 |
| OA10 | Größe einer Nachricht und Zahl wartender Aufrufe waren unbegrenzt; das SDK hat selbst keine Grenze. → 8 MB, dann endet die Sitzung; höchstens 16 wartende Aufrufe; Dock und Statusleiste rendern je Schwall einmal. | gemessen: 64 MB ohne Zeilenende ganz gelesen, 50 Rendervorgänge bei 50 Aufrufen | behoben |
| OA11 | Die Grenze von 1 MB für `put_sql_in_editor` war unerreichbar, schon ab 20.000 Zeichen wurde abgelehnt. → Eigene Grenze je Argument; Protokoll von R17 berichtigt. | nachgestellt | behoben |
| OA12 | Ein zweites Statement weit rechts im Editor war nicht zu sehen. → Der Hinweis nennt die Zahl der Statements und wie viele keine reine Abfrage sind. | nachgestellt | behoben |
| OL5 | Spalten, Werte und Adresse eines Links wurden mit unsichtbaren Zeichen angezeigt, Fehlertexte gaben fremden Text ungekürzt wieder. → Namen und Adresse abgelehnt, in Werten sichtbar geschrieben, Fehlertexte höchstens 100 Zeichen. | nachgestellt | behoben |
| OL6 | „Link auf diese Zeilen“ ließ nicht mehr geladene Zeilen still weg. → Hinweis. | am Code; dass das Menü die Zahl übergibt, prüft kein Test | behoben |
| OL7 | Eine Verbindung mit IPv6-Adresse fand ihr eigener Link nicht. → `OracleAddress.Parse` liest sie, auch für die Zuordnung einer App. | nachgestellt | behoben |
| OL8 | Eine unlesbare Adresse im Link galt als „keine“, die Warnung fehlte. → Zählt als andere Adresse und wird genannt. | nachgestellt | behoben |
| OL9 | Ein Link auf eine Zeile mit geändertem, nicht geschriebenem Schlüssel zeigte ins Leere. → Der Schlüssel, mit dem die Zeile gelesen wurde. | nachgestellt | behoben |
| OL10 | Ein Update registrierte `ferretsharp://` wieder, nachdem der Nutzer es entfernt hatte. → „Entfernen“ bleibt vermerkt. | am Code; nur die Regel hat einen Test, der Zugriff auf die Registry nicht | behoben |
| OL11 | Zwei Beziehungen zur selben Tabelle sahen im Link-Dialog gleich aus. → Mit FK-Spalten. | nachgestellt | behoben |
| OI8 | Werte einer Verbindung hatten keine Längengrenze. → 300 Zeichen, sonst „nicht unterstützt“. | nachgestellt; Dauer in der WebView nicht gemessen | behoben |
| OI9 | Die Vorschau zeigte Passwörter aus ungewöhnlichen JDBC-URLs. → Gezeigt wird nur, was sich als Adresse liest (seit dem Code-Review; vorher fielen nur Teile weg). | nachgestellt | behoben |
| OI10 | Pfade, die der Import verwirft, ließen ihn trotzdem scheitern. → Geprüft werden sie erst mit dem Haken „Pfade übernehmen“. | nachgestellt | behoben |
| OI11 | Schema, App-Umgebung und ausgeblendete Spalten kamen mit, ohne in der Vorschau zu stehen. → Eigene Zeile. | nachgestellt | behoben |
| OI12 | „Als Kopie“ verschwieg, dass dieselbe Datenbank schon als Produktion da ist. → Der Hinweis bleibt. | nachgestellt | behoben |
| OI13 | Der Import verglich User anders als Oracle. → `"App_a"` und `"APP_A"` sind zwei, `app_a` und `"APP_A"` einer. | nachgestellt | behoben |
| OI14 | Anzeigespalten je Tabelle ohne Grenze. → 100. | nachgestellt; Dauer nicht gemessen | behoben |

**Beim Umsetzen gefunden oder außerhalb des Ablaufs, behoben:**
- Eine eigene Datei, deren `version` von Hand als Text geschrieben ist, ließ das Laden mit einer Ausnahme scheitern (`VersionedJsonFile`; nachgestellt).
- `list_scripts` gab Beschreibungen aus geteilten Ordnern ohne Längengrenze weiter. Der Hinweis der OI-Lesung, sie gingen mit unsichtbaren Zeichen hinaus, trifft nicht zu: `AnswerText` schreibt sie sichtbar.
- Inline External Tables (`FROM EXTERNAL (…)`) galten als reine Abfrage. Mit Rechten auf ein Directory schreiben sie Logdateien auf dem Server. Gemessen: Oracle nimmt den Text auch ohne `LOCATION` an und scheitert erst am fehlenden Directory. Für Agenten abgelehnt.

## Widerlegt und nicht behoben

- **Widerlegt, Teil von OA1:** Ein einzelnes CR beendet für Oracle keinen `--`-Kommentar.
- **Offen, Rest von OA1:** Eine Datenbank mit 8-Bit-Zeichensatz wandelt manche Zeichen in Anführungszeichen, Kommentarzeichen oder Buchstaben um (gemessen mit WE8MSWIN1252). Für Agenten schließt die Regel das aus. Die Sperre der Session, also SQL-Editor und Skripte aus der Zelle, kennt diese Zeichen nicht. Der Text kommt dort vom Nutzer selbst oder aus einem geteilten Skript, siehe „Zu entscheiden“ im Protokoll.
- **Nicht gemessen:** alles zur Lesesperre auf Oracle 19c; die Grenze der Browser für lange Links (OL3); ob eine External Table über `PREPROCESSOR` wirklich ein Programm startet.

## Ohne Befund geprüft (Auszug)

**Agenten**
- Ausgeblendete Spalten über Filter, Sortierung, Zählung, Schlüssel und Fehlertext: kein Rückschluss.
- Eine nicht freigegebene Verbindung bekommt wortgleich die Meldung einer unbekannten.
- Pipe nur für denselben Windows-Benutzer; fünfter Client, Abbruch mitten in der Zeile, Server aus, Verbindung zu.
- Import, Export, Duplikat und Vorlage tragen die Freigabe nicht weiter.

**Links**
- Nach dem Link zählt kein Argument der Kommandozeile mehr; das Log nennt nur die Länge.
- Die Weiterleitungsseite zeigt nichts vom Link und lädt nichts nach, ihre CSP-Hashes stimmen.
- Die Adresse im Link dient nur der Zuordnung, nie zum Verbinden.

**Import und Dateien**
- Gespeichert wird ganz oder gar nicht; Pfade aus einem Archiv erreichen nie die Platte.
- Passwörter aus DBeaver und SQL Developer werden nicht übernommen; ein eingegebenes kommt erst nach gelungener Anmeldung in den Credential Manager.
- Beim Öffnen eines geteilten Skripts läuft nichts.

## Mutations-Stichprobe

Ein eigener Agent hat 100 Brüche in einem Build einzeln eingeschaltet (Stand nach den Korrekturen des ersten Code-Reviews). **27 fing kein Test**, davon jetzt 26 mit neuen oder erweiterten Tests; der letzte ist gleichwertig zum Original. Ein Fehler im Produktcode war nicht darunter. Größte Lücke: Dass eine entzogene Freigabe auch den laufenden Aufruf stoppt, war nur bei drei von elf Werkzeugen geprüft.
- Nicht gebrochen: Pfadprüfungen, `SafeDelete`, Credential Manager und die Teile im App-Projekt (`McpPipe`, `LinkPipe`, `ProtocolRegistration`).

Die Überlebenden:

| Mutation | Ort | Jetzt gefangen von |
|---|---|---|
| Längengrenze der Abfrage weg | `AgentSql` | `ReadOnlyTests.A_query_of_an_agent_has_a_longest_length` |
| Hints gehen mit den Kommentaren verloren | `AgentSql` | `ReadOnlyTests.Hints_stay_in_a_query_of_an_agent` |
| EXTERNAL MODIFY erlaubt | `AgentSql` | `ReadOnlyTests.A_query_of_an_agent_holds_no_function_clause_and_nothing_that_may_be_read_otherwise` |
| interne Pakete (KUPC$ …) erlaubt | `AgentSql` | `ReadOnlyTests.A_query_of_an_agent_holds_no_function_clause_and_nothing_that_may_be_read_otherwise` |
| get_ddl prüft die Freigabe danach nicht | `AgentToolbox` | `AgentToolboxTests.What_was_read_while_the_release_was_taken_back_is_not_handed_out` |
| plsql_source prüft die Freigabe danach nicht | `AgentToolbox` | `AgentToolboxTests.What_was_read_while_the_release_was_taken_back_is_not_handed_out` |
| search_plsql prüft die Freigabe danach nicht | `AgentToolbox` | `AgentToolboxTests.What_was_read_while_the_release_was_taken_back_is_not_handed_out` |
| column_usage prüft die Freigabe danach nicht | `AgentToolbox` | `AgentToolboxTests.What_was_read_while_the_release_was_taken_back_is_not_handed_out` |
| describe_table prüft die Freigabe danach nicht | `AgentToolbox` | `AgentToolboxTests.What_was_read_while_the_release_was_taken_back_is_not_handed_out` |
| query_table: Freigabe vor dem Lesen nicht geprüft | `AgentToolbox.Data` | `AgentDataToolsTests.A_table_is_not_read_once_the_release_was_tightened` |
| count: Freigabe vor dem Lesen nicht geprüft | `AgentToolbox.Data` | `AgentDataToolsTests.A_table_is_not_read_once_the_release_was_tightened` |
| run_select: Freigabe nach dem Lesen nicht geprüft | `AgentToolbox.Data` | `AgentDataToolsTests.Rows_read_while_the_user_tightened_the_release_are_not_handed_out` |
| Vorschlag über einen ausgeblendeten Schlüssel | `AgentToolbox.Ui` | `AgentUiToolsTests.A_proposal_that_does_not_fit_the_table_is_refused` |
| server_load: Freigabe danach nicht geprüft | `AgentToolbox.Diagnostics` | `AgentDiagnosticsToolsTests.The_load_read_while_the_release_was_taken_back_is_not_handed_out` |
| lock_waits: Freigabe danach nicht geprüft | `AgentToolbox.Diagnostics` | `AgentDiagnosticsToolsTests.The_load_read_while_the_release_was_taken_back_is_not_handed_out` |
| Skript mit Fehlern im Kopf läuft | `AgentToolbox.Scripts` | `AgentScriptToolsTests.A_script_that_is_not_one_query_or_values_that_do_not_fit_are_refused` |
| run_script: Freigabe vor dem Lesen nicht geprüft | `AgentToolbox.Scripts` | `AgentScriptToolsTests.A_script_stops_once_the_release_was_tightened` |
| run_script: Freigabe nach dem Lesen nicht geprüft | `AgentToolbox.Scripts` | `AgentScriptToolsTests.A_script_stops_once_the_release_was_tightened` |
| Protokoll wächst unbegrenzt | `AgentCallLog` | `AgentCallLogTests.Only_the_latest_calls_are_kept_newest_first` |
| Überschreiben einer Prod-Verbindung mit anderer Umgebung ohne Schreibschutz | `ConnectionImportPlan` | `ImportReviewTests.Overwriting_a_prod_connection_changes_its_kind_only_when_picked_on_purpose` |
| Import bringt „Agenten dürfen im Fenster handeln“ mit | `ConnectionImportPlan` | `ConnectionImportPlanTests.Export_reads_back_with_new_ids` |
| Import ersetzt die eigene Audit-Vorlage | `ConnectionImportPlan` | `ImportReviewTests.Local_paths_of_another_computer_do_not_replace_the_own_ones` |
| geänderter Schreibschutz seit der Vorschau nicht bemerkt | `ConnectionImportPlan` | gleichwertig, nicht getestet |
| Kerberos-Verbindung als normale übernommen | `SqlDeveloperConnections` | `ImportReaderTests.SQL_Developer_logins_of_another_kind_are_shown_with_the_reason` |
| zwei passende Umgebungen: nicht die mit Produktion | `ConnectionKindGuess` | `ImportReaderTests.A_guess_finds_the_users_own_environments_too` |
| Umbruch im Namen eines @target | `ScriptHeader` | `ScriptHeadersTests.A_line_break_in_a_header_line_never_reaches_the_body` |
| Variantenwähler (U+E0100…) gelten als sichtbar | `VisibleText` | `VisibleTextTests.A_filler_is_hidden_and_an_emoji_keeps_its_selector_only_where_asked` |

## Anhang – Landkarte (Stand `3bd7d945`)

### Kette
- **Agenten:** Client → Relais `FerretSharp.exe --mcp` → Named Pipe (`McpPipe`) → `FerretMcpServer` (Protokoll, Grenzen, Log) → `AgentTools` → `AgentToolbox` (Freigabe, ausgeblendete Spalten, Grenzen, Maskierung) → Schema-Cache, `AgentRows`/`ReadSession`, Diagnose, Skripte, `IAgentUi` (`AgentUiInbox`) → Antwort und `AgentCallLog`.
- **Links:** `ferretsharp://`, Seite `pages/open` oder zweiter Start → `Program` → `LinkPipe` → `LinkInbox` → `TableLink.Parse` → `LinkConnectionMatch` → `LinkTargetChoice`, `LinkOpenDialog` → Tab. Hinaus: `LinkCopy` → `TableLink.For`/`ToUri`.
- **Import:** Dialog → `ConnectionInstallations` oder gewählte Datei → `ConnectionImportReader` → Leser je Format → `ImportFile` → `ConnectionImportPlan` → Vorschau → `ConnectionManager` und Credential Manager. Hinaus: `ConnectionExportDialog` → `FerretSharpConnections`.

### Eintrittspunkte
1. Jedes Werkzeug in `AgentTools`
2. Zweiter Client, ein hängender, eine riesige oder kaputte Zeile, Ende mittendrin; Relais ohne App oder mit anderer Version
3. Freigabe geändert, Verbindung geschlossen oder als Produktion markiert, während ein Aufruf läuft
4. Skripte, Statements der App und Serverlast für Agenten
5. Vorschläge: gezeigt, angenommen, überholt
6. Link aus Browser, Chat, Seite oder zweitem Start, auch mit `--data-dir`; App zu, im Start, mit offenem Dialog
7. Link auf eine unbekannte, mehrdeutige, produktive oder geschlossene Verbindung
8. Import aus jedem Format, auch von Hand geändert und über vorhandene Verbindungen
9. Export
10. Skripte, Anzeigespalten, Audit-Vorlagen in geteilten Ordnern. Filter-Vorlagen gehören nicht dazu, sie liegen nur im Datenordner

**Von den Agenten ergänzt:**
- Agenten: `ShellController.HandleAgentRequest`, `AgentStatus`, `AgentHelp`, `AgentAppTrace`, `AppConnectionMatch`, `AgentRows`, `AgentDiagnostics`, `OracleSession.Explain`; `StatementGuard` und `SqlTokenizer` als eigentliche Grenze für freies SQL
- Links: `ShellState.TakeLinks`, `PendingOpen`, `ShellController.HandOverLink`, `FilterPresets.Fit`, `TableMenuBody.OpenInAsync`, `ProtocolCommand`, `CommandLine`
- Import: `ConnectionManager.SaveManyAsync`, `ConnectionProfile`, `ConnectionEnvironment`, `OracleAddress`, `PasswordDialog`, `BuildOutputLocator`, `ShellState.OpenScriptIn`

### Dateien
- `pages/open/index.html`
- `FerretSharp.App`: `Program`, `LinkPipe`, `McpPipe`, `ProtocolRegistration`, `RunningInstance`
- `FerretSharp.Core/Agent/`, `Connections/Transfer/`, `Links/`: alle Dateien
- `FerretSharp.Mcp/`: `AgentTools`, `FerretMcpServer`
- `FerretSharp.UI/Components/`: `ConnectionExportDialog`, `ConnectionImportDialog`, `AgentProposalDialog`, `AgentsPanel`, `LinkOpenDialog`
- `FerretSharp.UI/State/`: `AgentConnections`, `ConnectionTransfer`, `HostRules`, `Links/`, `AgentUiInbox`, `WorkspaceLifecycle.Agent`
- Nur die genannten Teile: `SqlRedaction`, `ReadSession`, `ScriptFiles`, `ScriptLibrary`, `ConnectionProfileValidator`, `VisibleText`, `WorkspaceLifecycle.Windows`, Einstellungen für Agenten

### Nicht oder nur in Teilen gelesen
- Quelltext des MCP-SDK, Monaco und ODP.NET.
- `AuditTemplates`, `AuditPattern`, `AuditPlanner`, `DisplayLinks`, `DisplayNames`, `ScriptUsage`, `ScriptLink`, `ScriptHeaderHelp`; `SqlView.Scripts` nur zum Teil.
- `ChangeTracker`, `SqlView`, `OracleServerLoadReader`, `ShellHostWindow`, `ConnectionHub`, `QueryBuilder` und `ValueInput` nur über ihre Aufrufer oder in Teilen.
- Von den Tests meist nur Namen und einzelne Fälle.
