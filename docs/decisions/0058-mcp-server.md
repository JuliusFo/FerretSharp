# ADR 0058: FerretSharp als MCP-Server für Agenten

- Status: akzeptiert (Meilenstein M1 gebaut; M2–M4 Vorschlag)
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
| M3 | eine Stufe `Ui` darüber | `open_tab` (wie ein Link), `put_sql_in_editor` ohne Ausführung, `propose_changes` nur als ausstehende Änderungen | Schreiben, Commit, DDL und PL/SQL bleiben beim Nutzer |
| M4 | wie M2 | `app_statements`, `server_load`, `lock_waits` | Wege von WP-33/WP-75 |

## Folgen

- **Kein neuer Weg zur Datenbank.** M1 nutzt nur `ISchemaReader` (Data-Dictionary) und geladene Zustände. `ReadOnlyTests.The_agent_tools_hold_nothing_that_reads_rows_or_writes` hält fest, dass weder `FerretSharp.Mcp` noch `Core.Agent` einen Typ hält, nimmt oder liefert, der Zeilen liest, schreibt oder Statements ausführt, und dass Core dem MCP-Projekt keine Interna öffnet. Die Lesesperre bleibt unberührt; M2 kommt ohne neuen Weg aus (`ExecuteReaderAsync`), M3 über die bestehenden ausstehenden Änderungen.
- **Was der Agent sieht, verlässt den Rechner.** Die Freigabe ist die Entscheidung des Nutzers je Verbindung; FerretSharp schwärzt in M1 nichts (Struktur und Quelltext). Für M2 müssen Limits, Schwärzung auf Prod (wie `SqlRedaction`) und ausblendbare Spalten vor dem ersten Zeilenwert stehen.
- **Prompt Injection** über Kommentare und PL/SQL-Quelltext ist möglich; in M1 kann ein Agent damit nur weitere lesende Werkzeuge aufrufen. Ab M3 (Brücke zur Oberfläche) bestätigt der Nutzer jede Wirkung in der Oberfläche.
- **Kosten der App:** Der Server lebt im Prozess; ein Aufruf liest den Schema-Cache wie der Explorer und kann über das VPN Data-Dictionary-Roundtrips auslösen (DDL, Quelltext, Details). `column_usage` kann die Verwendung im Code erst aufbauen (wie das Panel).
- Neues Paket `ModelContextProtocol.Core` (mit `Microsoft.Extensions.*`-Abhängigkeiten, die die App schon hat) in `THIRD-PARTY-NOTICES.txt`; `FerretSharp.Mcp` in der Stack-Tabelle von `CLAUDE.md`.
- `compare_schemas` aus der Liste des Backlogs ist in M1 nicht gebaut (braucht zwei offene Verbindungen und den Vergleichsdienst) – Backlog.
