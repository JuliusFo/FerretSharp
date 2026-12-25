# ADR 0058: FerretSharp als MCP-Server für Agenten

- Status: akzeptiert (Meilensteine M1–M4 gebaut)
- Datum: 2026-12-03
- Paket: WP-99 (`docs/work-packages/wp-99-mcp-server.md`)

## Kontext

Claude Code und andere Agenten fragen beim Arbeiten am Projekt des Nutzers nach dem Schema: Spalten, Beziehungen ohne FK-Constraint, welches Entity zu welcher Tabelle gehört, wo eine Spalte im Code benutzt wird. FerretSharp hat das alles schon geladen – Schema-Cache, C#-Modell mit Navigations, Verwendung im Code, Modellbericht –, der Agent sieht es aber nicht und rät aus dem Quelltext oder fragt den Nutzer. Das Model Context Protocol (MCP) ist der verbreitete Weg, einem Agenten Werkzeuge zu geben.

Ein Agent ist fremde Eingabe wie ein Link (ADR 0026), und was er liest, geht an den Anbieter seines Modells. Deshalb ein Entwurf für alle Stufen – Freigabe, Sicherheit, Sessions –, bevor die erste gebaut wird (Entscheidung des Nutzers, 2026-12-03: ein ADR, ein Paket mit Meilensteinen M1–M4, jeder releasbar).

## Entscheidung

### Entschieden (Nutzer, 2026-12-03: „Ja, so bauen“ zum Plan)

- **Transport: stdio-Relais auf eine Named Pipe der laufenden App.** Der Agent startet `FerretSharp.exe --mcp` (`CommandLine.Mcp`); dieser Prozess öffnet kein Fenster, verbindet sich mit `FerretSharp.Mcp.<Hash des Datenordners>` und reicht Standard-Ein- und -Ausgabe durch (`McpPipe.Relay`). Die Pipe ist `PipeOptions.CurrentUserOnly` auf beiden Seiten – nur der eigene Windows-Benutzer erreicht sie, der Client prüft auch den Server. Kein HTTP, kein Port, kein Token. Ohne laufende App oder mit ausgeschaltetem Server endet `--mcp` mit Exit-Code 1 und einer Meldung auf Standard-Fehler. `--mcp` wird vor der Einzelinstanz-Sperre ausgewertet.
- **Nur Verbindungen, die in der App offen sind.** Der Server öffnet keine eigenen Verbindungen und fragt keine Passwörter ab; er liest, was die Scopes am `ConnectionHub` schon geladen haben (`IAgentConnections`).
- **Freigabe je Verbindung, Standard aus** (`ConnectionProfile.AgentAccess`: `Off`, `Schema`; im Verbindungsdialog). Auch Prod darf von Hand auf „Nur Schema“ gestellt werden; der Dialog warnt dann, dass Struktur und PL/SQL-Quelltext an den Anbieter des Modells gehen.
- **Dieser Lauf: das ADR und Meilenstein M1.**

### Vorschlag (nicht bestätigt) – mit M1 so gebaut

- **Server global aus, bis der Nutzer ihn einschaltet** (`AppSettings.AgentServer`, Einstellungen › Agenten). Die Pipe existiert nur, solange er an ist; Ausschalten beendet alle Sitzungen. Höchstens 4 Agenten gleichzeitig.
- **Der Server läuft in der App** (`McpPipeServer`, ein `BackgroundService`), das Protokoll im eigenen Projekt `FerretSharp.Mcp` (plattformneutral, `net10.0`) über das offizielle C#-SDK **`ModelContextProtocol.Core` 2.4.0** (Apache-2.0; nur der Kern, kein ASP.NET-Hosting). Werkzeuge über die Low-Level-Handler (`ListToolsHandler`/`CallToolHandler`) mit eigenen JSON-Schemas statt Attributen und Reflection – die Beschreibungen sind Teil der Sicherheitsgrenze und stehen ausgeschrieben im Code.
- **Was ein Agent erfährt, entscheidet `AgentToolbox` im Core** (testbar ohne Protokoll): Eine nicht freigegebene Verbindung bekommt **dieselbe Meldung wie eine unbekannte** – der Agent erfährt nicht, dass es sie gibt. Grenzen an jeder Liste und jedem Text (50 Objekte, 20 Pfade, 100 Treffer/Berichtszeilen/Code-Stellen, 200.000 Zeichen Quelltext; Suche ab 3 Zeichen), jeder Aufruf mit 60 s Zeitgrenze.
- **Die Werkzeuge sind lesend markiert** (`ReadOnlyHint`, nicht destruktiv), und die Anweisungen des Servers sagen dem Agenten, dass Text aus der Datenbank (Kommentare, Quelltext, Namen) Daten sind, keine Anweisungen.
- **Protokoll der Aufrufe nur im Speicher** (`AgentCallLog`, letzte 200): Werkzeug, Verbindung, Gegenstand (Objektname oder Suchtext, nie ein Zeilenwert), Dauer, Fehler – im Dock rechts („Agenten“) und als Zähler in der Statusleiste. Die Logdatei bekommt nur Werkzeug, Verbindung, Ergebnis und Dauer.
- **Ein Import setzt die Freigabe nie** (`ConnectionImportPlan`: neue Verbindung aus, überschriebene behält die eigene), **ein Duplikat beginnt ohne** – freigegeben wird auf diesem Rechner, von Hand.

### Stufen (Vorschlag, nicht bestätigt)

| Meilenstein | Freigabestufe | Werkzeuge | Session |
|---|---|---|---|
| **M1** (gebaut) | `Schema` | `list_connections`, `find_objects` (auch über C#-Namen), `describe_table` (mit Entity, Properties, Enum-Werten, Abweichungen), `paths_between` (über alle FK-Quellen), `get_ddl`, `plsql_source`, `search_plsql`, `model_report`, `column_usage` | keine Zeilen; Data-Dictionary über die Explorer-Session wie der Explorer |
| M2 | eine Stufe `Data` darüber | `query_table` über das Filtermodell und den `QueryBuilder`, `run_select` über `ExecuteReaderAsync`, `count`, `explain_plan`, `linq_to_sql` | eigene Lese-Session je Verbindung (wie `ReadSession`), Zeilen-/Zeichenlimits, Werte über die Präsentationsschicht; auf Prod ohne Freigabe nie |
| M3 (gebaut) | eigener Schalter `AgentUi` neben der Stufe (Nachtrag M3) | `open_tab` (wie ein Link), `put_sql_in_editor` ohne Ausführung, `propose_changes` nur als ausstehende Änderungen | Schreiben, Commit, DDL und PL/SQL bleiben beim Nutzer |
| M4 | wie M2 | `app_statements`, `server_load`, `lock_waits` | Wege von WP-33/WP-75 |

## Folgen

- **Kein neuer Weg zur Datenbank.** M1 nutzt nur `ISchemaReader` (Data-Dictionary) und geladene Zustände. `ReadOnlyTests.The_agent_tools_hold_nothing_that_reads_rows_or_writes` hält fest, dass weder `FerretSharp.Mcp` noch `Core.Agent` einen Typ hält, nimmt oder liefert, der Zeilen liest, schreibt oder Statements ausführt, und dass Core dem MCP-Projekt keine Interna öffnet. Die Lesesperre bleibt unberührt; M2 kommt ohne neuen Weg aus (`ExecuteReaderAsync`), M3 über die bestehenden ausstehenden Änderungen.
- **Was der Agent sieht, verlässt den Rechner.** Die Freigabe ist die Entscheidung des Nutzers je Verbindung; FerretSharp schwärzt in M1 nichts (Struktur und Quelltext). Für M2 müssen Limits, Schwärzung auf Prod (wie `SqlRedaction`) und ausblendbare Spalten vor dem ersten Zeilenwert stehen.
- **Prompt Injection** über Kommentare und PL/SQL-Quelltext ist möglich; in M1 kann ein Agent damit nur weitere lesende Werkzeuge aufrufen. Ab M3 (Brücke zur Oberfläche) bestätigt der Nutzer jede Wirkung in der Oberfläche.
- **Kosten der App:** Der Server lebt im Prozess; ein Aufruf liest den Schema-Cache wie der Explorer und kann über das VPN Data-Dictionary-Roundtrips auslösen (DDL, Quelltext, Details). `column_usage` kann die Verwendung im Code erst aufbauen (wie das Panel).
- Neues Paket `ModelContextProtocol.Core` (mit `Microsoft.Extensions.*`-Abhängigkeiten, die die App schon hat) in `THIRD-PARTY-NOTICES.txt`; `FerretSharp.Mcp` in der Stack-Tabelle von `CLAUDE.md`.
- `compare_schemas` aus der Liste des Backlogs ist in M1 nicht gebaut (braucht zwei offene Verbindungen und den Vergleichsdienst) – Backlog.

## Nachtrag: Meilenstein M2 – Daten lesen (2026-12-03)

### Entschieden (Nutzer, 2026-12-03: „Deine beiden Empfehlungen passen“)
- **Prod darf von Hand auf „Schema und Daten“** gestellt werden (Warnung im Dialog), **`run_select` bleibt auf Prod immer gesperrt**: Eine Funktion in der Abfrage kann über eine autonome Transaktion schreiben, das hält kein Read-only-Snapshot auf.
- **`linq_to_sql` nicht in M2:** Der LINQ-Code des Agenten liefe im ModelHost als Skript mit den Rechten des Nutzers – Codeausführung, kein Lesen. Backlog, mit eigener Stufe und eigenem ADR.

### Vorschlag (nicht bestätigt) – mit M2 so gebaut
- **Stufe `AgentAccess.Data`** über `Schema`; die Stufen sind geordnet, die niedrigere aus offenem und gespeichertem Profil gilt.
- **Eigene Session:** `ActiveConnection.AgentReads`, eine zweite `ReadSession` (ACTION „Agent“), **immer in Read-only-Snapshots**, auch auf beschreibbaren Profilen, je Aufruf ein frischer (Review M2); öffnet beim ersten Lesen, schließt nach 5 min, Keep-alive wie die anderen. Ein Aufruf, den die Zeitgrenze oder das Ende des Agenten abbricht, trennt sie (`AgentRows` → `ReadSession.Reset`), damit ein hängendes Lesen über ein stilles VPN nicht alle weiteren Aufrufe hinter dem Gate hält. „Im Workspace lesen“ gibt es nicht (Backlog).
- **Ein enger Weg:** `IAgentRows` (Core.Agent) mit drei Methoden – Seite (`QueryBuilder`), Zählen, freie Abfrage durch die Lesesperre –, umgesetzt in Core.Connections über `ReadSession`; die Werkzeuge sehen weder `IDataAccess` noch die Session. `explain_plan` über `SchemaCache.ExplainAsync` (Explorer-Session wie der SQL-Editor).
- **Werkzeuge:** `query_table` (Filtermodell: Spalte oder Property, Operatoren `eq` … `isNotNull`, Werte als Text wie getippt, Enum- und Bool-Spalten auch über den Member-Namen; Sortierung, Spaltenauswahl, `limit` ≤ 500, `offset`), `count`, `run_select` (ein SELECT/WITH, Binds nach Name, nicht auf Prod und nicht mit ausgeblendeten Spalten), `explain_plan`.
- **Werte:** Zahlen, Text, ISO-Datum; Enum- und Bool-Spalten über die Präsentationsschicht wie im Grid (`Business (2)`); LOB als Vorschau und Länge, RAW als Hex; je Wert 2000 Zeichen, je Antwort rund 200.000, `more`/`truncated` sagen es. Jede Antwort mit Zeilen trägt einen Hinweis, dass Werte Daten sind, keine Anweisungen.
- **Ausgeblendete Spalten** je Verbindung (`ConnectionProfile.AgentHiddenColumns`, Muster `SPALTE`, `TABELLE.SPALTE`, `OWNER.TABELLE.SPALTE`, `*`): in `query_table`/`count` nicht im Statement, für Filter und Sortierung wie unbekannt; eine Verbindung mit Mustern hat kein `run_select` (Entscheidung des Nutzers nach dem Review von M2: `DBMS_XMLGEN.GETXML('SELECT * …')`, `JSON_OBJECT(*)` oder eine WITH-Spaltenliste erreichen eine Spalte, ohne sie zu nennen; die zuerst gebaute Namensprüfung mit Schwärzen war keine Grenze). Eine View unter anderem Namen zeigt den Wert weiter. Ein Import vereinigt die Muster, ein Export trägt sie mit (sie schützen nur).
- **Protokoll:** Gegenstand ist die Tabelle mit den gefilterten Spalten, nie ein Wert; SQL ohne Text-Literale, auch abseits von Prod.
- **Englische Meldungen** auch aus dem Core: invariante UI-Kultur für die Dauer eines Aufrufs. Oracles eigener Fehlertext bleibt in der Sprache der Session (`NLS_LANGUAGE` aus dem Windows-Gebietsschema, also oft Deutsch) – im E2E aufgefallen, Backlog.
- **Prod gilt sofort:** Ist eine Verbindung als Prod gespeichert, während die offene Session noch aufs Neuverbinden wartet, sehen die Werkzeuge sie schon als Prod (kein `run_select`) – wie Freigabe und Muster gilt das Strengere beider Profile (im E2E aufgefallen).

## Nachtrag: Meilenstein M3 – Brücke zur Oberfläche und SQL-Skripte (2026-12-04)

### Entschieden (Nutzer, 2026-12-04: „Deine Empfehlungen sind hiermit bestätigt“)
- **Eigener Schalter statt Stufe:** „Agenten dürfen im Fenster handeln“ (`ConnectionProfile.AgentUi`) im Verbindungsdialog, unabhängig von „Nur Schema“/„Schema und Daten“, braucht aber eine Freigabe (ohne sie aus). Import, Export und Duplikat tragen ihn nie weiter, wie die Freigabe.
- **`open_tab` und `put_sql_in_editor` ohne Dialog:** Tabellen öffnen in einem neuen Tab im aktiven Workspace der Verbindung, SQL immer in einem **neuen** Editor-Tab – nie über Text des Nutzers. Tabs eines Agenten tragen ein Zeichen in der Tab-Leiste; höchstens 5 sind gleichzeitig offen.
- **`propose_changes`:** Ein Dialog zeigt die Änderungen (Tabelle, Schlüssel, Spalte, neuer Wert, Begründung des Agenten), Fokus auf „Ablehnen“. Erst „Als ausstehend übernehmen“ macht sie zu ausstehenden Änderungen im Tab der Tabelle im aktiven Workspace; Schreiben und Commit bleiben beim Nutzer. Nie auf Prod, nie in einem gesperrten Workspace, nur wenn der Workspace keine anderen ausstehenden Änderungen hat.
- **SQL-Skripte als Werkzeuge:** nur Skripte, die genau eine reine Abfrage sind (SELECT/WITH), Parameter aus dem `@param`-Kopf immer gebunden; brauchen „Schema und Daten“, laufen auf der Agenten-Session, auch auf Prod (der Text ist der des Nutzers), nicht auf Verbindungen mit ausgeblendeten Spalten (ein Skript könnte sie erreichen wie `run_select`).
- **Review-Befunde mit neuer Grundsatzfrage:** die strengere Variante bauen und hier als Vorschlag (nicht bestätigt) notieren.

### Vorschlag (nicht bestätigt) – mit M3 so gebaut
- **Ein enger Weg ins Fenster:** `IAgentUi` (Core.Agent) mit drei Methoden, die nur Records tragen (`AgentTableRequest`, `AgentSqlRequest`, `AgentProposal`) – kein Delegat, keine Session; `ReadOnlyTests.The_agent_tools_act_in_the_window_only_through_three_requests_of_records`. `AgentToolbox` prüft vorher gegen das Schema (Filter wie `query_table`, ausgeblendete Spalten wie unbekannte, ein Vorschlag nur über den vollständigen Primärschlüssel, keine Schlüsseländerung, keine LOBs, Werte geparst wie im Grid, Enum-Member-Namen als Werte, höchstens 100 Änderungen, Begründung höchstens 2000 Zeichen).
- **`AgentUiInbox`** (UI) reicht die Anfragen an den UI-Thread wie die Link-Inbox; nimmt das Fenster eine Anfrage nicht binnen 10 s an, gibt das Werkzeug sie auf, und sie wird auch später nicht ausgeführt. Eine Anfrage, die der UI-Thread schon genommen hat, wird zu Ende beantwortet.
- **Annehmen liest neu:** Die Zeilen der Updates und Deletes liest der Workspace über seine eigene Session nach dem Schlüssel; fehlt eine, oder lehnt das Grid einen Wert ab, wird nichts übernommen (alles oder nichts). Prüfungen auf Sperre, laufendes Schreiben und ausstehende Änderungen vor und nach dem Lesen (`ui-statements.md`). Der Agent erfährt nicht, ob der Nutzer annimmt.
- **Werkzeuge im Fenster sind nicht `ReadOnlyHint`:** `open_tab`, `put_sql_in_editor`, `propose_changes` melden `ReadOnlyHint = false`, `DestructiveHint = false` – ein Client fragt dann eher nach.
- Die Tabs eines Agenten werden nicht gespeichert-markiert: Das Zeichen gilt nur in diesem Lauf.
- **Ein Agenten-Tab wird nicht aktiv** (E2E M3): Er kommt neben den aktiven Tab des Workspaces, ohne ihn nach vorn zu holen – wer gerade tippt, behält den Fokus, und ein Agent kann ihn nicht wiederholt wegnehmen; der Hinweis sagt, was geöffnet wurde. Nur ein Workspace ohne aktiven Tab zeigt ihn sofort.
- **Meldungen an den Agenten auch aus dem Fenster englisch:** Was `WorkspaceLifecycle.Agent` ablehnt, entsteht auf dem UI-Thread in der Sprache des Fensters – eigene englische Texte, der Nutzer bekommt die lokalisierten.
- **Nach dem Review von M3** (Vorschlag, nicht bestätigt): Ein Vorschlag trägt höchstens 200 000 Zeichen und keine Steuer- oder Formatzeichen (Bidi, Nullbreite) – der Dialog zeigt, was ausstehend wird; Leertext ist NULL. „Als ausstehend übernehmen“ geht erst nach 1 s, nach jeder Antwort wartet der nächste Vorschlag 10 s (auch nach Annehmen, damit der Agent den Ausgang nicht erfährt). Das Lesen beim Annehmen steht mit „Abbrechen“ in der Statusleiste und endet nach 30 s; Freigabe, Schalter und Prod prüft das Fenster erneut (strengere Sicht aus offenem und gespeichertem Profil). Agenten-Tabs lesen erst, wenn sie gezeigt werden.

## Nachtrag: Meilenstein M4 – Diagnose (2026-12-04)

### Entschieden (Nutzer, 2026-12-04: „Deine Empfehlungen sind hiermit bestätigt“)
- **`server_load` und `lock_waits`** brauchen „Schema und Daten“ und gehen auch auf Prod. SQL-Text immer ohne Text-Literale (`SqlRedaction.WithoutLiterals`). Sessions mit DB-User, Programm und Modul – ohne OS-User und Rechner.
- **`app_statements`** nur mit eigenem Schalter in Einstellungen › Agenten („Statements der App für Agenten“, Standard aus), nur für Apps, an die der Nutzer sich gehängt hat; SQL ohne Literale.

### Vorschlag (nicht bestätigt) – mit M4 so gebaut
- **Ein enger Weg zur Last:** `IAgentDiagnostics` (Core.Agent) mit drei Methoden – Top-Statements, aktive Sessions, blockierende Sessions –, implementiert nur von `AgentDiagnostics` (Core.Connections) über die Agenten-Session; `ReadOnlyTests` hält Methoden, Konstruktor und die Form von `AgentSession` fest. Sessions verlassen Core.Connections nur als `AgentSession` ohne OS-User, Rechner, Client-Info und Serial; Programm und Modul ohne den Rechner, den Oracle anhängt (`sqlplus@host`), und ohne Ordner.
- **Blocker auch untätig:** Ein neuer Leseweg am `IServerLoadReader` (`ReadBlockingSessionsAsync`, nur eigene Instanz) findet die Session mit offener Transaktion, die die Liste der aktiven nicht hat.
- **Texte:** ohne Text-Literale, dann ohne Passwort nach `IDENTIFIED BY`, höchstens 4000 Zeichen; Zahlen-Literale bleiben. Fehler der App nur als Oracle-Code. Grenzen 50 Statements, 100 Sessions.
- **Ausgeblendete Spalten** halten `server_load`/`lock_waits` nicht auf (keine Zeile, keine Text-Literale).
- **`app_statements`** nennt die Verbindung der App nur, wenn sie offen und freigegeben ist, und nie die Befehlszeile der App (sie kann einen Connection-String tragen).
- **Nach dem Review von M4** (Vorschlag, nicht bestätigt): Texte für Agenten ohne Literale **und ohne Kommentare** (`SqlRedaction.WithoutValues`; `TagWithCallSite` trägt einen Pfad unter dem Benutzerprofil), auf Verbindungen mit ausgeblendeten Spalten auch ohne Zahlen. Der Modul-Filter sucht im Modul ohne Rechner und Ordner.
- **Antworten des Nutzers auf die Fragen aus M4 (2026-12-04):** `run_select` auch mit Rechten auf `V$SESSION`, `V$SQL` und den Audit-Trail – kein eigener DB-User nur für Agenten (die im Review gebaute Sperre ist wieder entfernt; es bleiben Prod und ausgeblendete Spalten). Zahlen in `app_statements` bleiben. Ein extern identifizierter DB-User (`OPS$…`, `@`, `\`) erreicht Agenten als `(external user)`, auch als Parsing-Schema und im Schema-Filter. OS-User und Rechner der eigenen Session über `SYS_CONTEXT` werden hingenommen.

## Nachtrag: Lesesperre für freies SQL (2026-12-25)
Eine Funktion in der Abfrage selbst (`WITH FUNCTION … PRAGMA AUTONOMOUS_TRANSACTION`) hielt bisher nur das `;` in ihrem Rumpf auf. Hinter einem ungewöhnlichen Trennzeichen (`q'…'` mit Emoji oder geschütztem Leerzeichen) sah der Tokenizer es nicht, und `run_select` schrieb außerhalb von Prod (gemessen). Die Sperre lehnt jetzt jede Abfrage mit eigener Funktion und jedes Literal ab, dessen Ende der Server anders lesen könnte. Für freies SQL von Agenten kommen Regeln dazu, die nicht davon abhängen, wo ein Literal endet: `WITH` und `FUNCTION` oder `PROCEDURE` stehen nicht beide als eigene Wörter im Text, egal wo; er nennt keinen Namen aus einer Liste von Paketen und Typen, die SQL als Text ausführen oder andere Server ansprechen (`DBMS_…`, `UTL_…` bis auf wenige, `HTTPURITYPE` …; gemessen gegen das Testimage, die Namen von APEX und Spatial stammen aus der Oracle-Doku), und keine External Table; außerhalb der Kommentare enthält er nur ASCII und Buchstaben mit Akzent (anderer Text als Bind). Geprüft und ausgeführt wird derselbe Text, ohne Kommentare (Vorschlag, nicht bestätigt). Der Grund für die Pakete: `DBMS_XMLGEN` führt eine Abfrage aus einem Literal aus, über `NEWCONTEXT` auch mit eigener Funktion (gemessen auf Oracle 23; `GETXML` allein lehnt ab), und ein Literal lässt sich zusammensetzen. Nicht geschlossen ist, was der DB-User an eigenen Funktionen ausführen darf, und ein Synonym, das jemand für ein solches Paket unter anderem Namen angelegt hat; das schließt nur ein User mit reinen SELECT-Rechten aus.

## Nachtrag: Tiefen-Review „Eingaben von außen“ (R23, 2026-12-25)
Vorschlag, nicht bestätigt; so gebaut.
- **Eine strengere Freigabe gilt auch für den laufenden Aufruf.** Bisher prüften die Werkzeuge nur am Anfang. Jetzt vergleicht `AgentToolbox.StillReleased` nach jedem Lesen, und vor einem Statement, das gewartet hat. Ist die Verbindung zu, die Freigabe niedriger, neu Prod oder eine Spalte neu ausgeblendet, bekommt der Agent nichts.
- **Keine External Table in SQL von Agenten:** `EXTERNAL` zusammen mit `DIRECTORY`, `LOCATION`, `ACCESS` oder `MODIFY` wird abgelehnt, wieder nach Wörtern im ganzen Text. Oracle nimmt `FROM EXTERNAL (…)` in einer Abfrage an (gemessen); mit Rechten auf ein Directory schreibt sie Logdateien auf dem Server.
- **Datenbanken mit 8-Bit-Zeichensatz** machen aus manchen Zeichen ein Anführungszeichen, ein Kommentarzeichen oder einen Buchstaben (gemessen mit WE8MSWIN1252). Das ist der Grund für „nur ASCII und Buchstaben mit Akzent“. Die Sperre der Session kennt diese Zeichen nicht; sie bleibt eine Stolperfalle, keine Grenze.
- **Grenzen des Transports:** eine Nachricht höchstens 8 MB, sonst endet die Sitzung (das SDK hat keine Grenze); höchstens 16 wartende Aufrufe je Agent; Beschreibungen von Skripten höchstens 1.000 Zeichen.
