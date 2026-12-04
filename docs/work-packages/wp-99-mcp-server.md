# WP-99 FerretSharp als MCP-Server (Meilenstein M1: Host und Metadaten) → Release 3.74.0

Branch `wp/99-mcp-server` (von `main`), 2026-12-03. ADR 0058.

## Planung
Frage des Nutzers „Was könnte man über ein FerretSharp-MCP anbieten?“ (2026-12-03); Ideen in den Backlog, daraus das Paket in `docs/roadmap.md`.
- Entschieden (Nutzer, 2026-12-03): **ein ADR für alle vier Stufen, ein Paket mit Meilensteinen M1–M4**, jeder für sich releasbar („Mittelweg mit Meilensteinen“ statt vier Pakete oder eines am Stück).
- Entschieden (Nutzer, 2026-12-03, „Ja, so bauen“ zum Plan):
  - **Transport:** `FerretSharp.exe --mcp` als stdio-Relais auf eine Named Pipe der laufenden App, `CurrentUserOnly` – kein HTTP, kein Port, kein Token.
  - **Prod** darf von Hand auf „Nur Schema“ gestellt werden, mit Warnung im Dialog.
  - **Nur in der App offene Verbindungen** sind erreichbar.
  - **Dieser Lauf:** ADR 0058 (alle Stufen) und M1 (Metadaten, keine Zeilen).

## Gebaut
- **Core (`Core/Agent`, eigener Namespace):**
  - `AgentAccess` (`Off`, `Schema`) als letzter Parameter von `ConnectionProfile` (Standard `Off`); `ConnectionImportPlan` setzt sie für neue Verbindungen auf `Off` und behält beim Überschreiben die bestehende.
  - `AgentToolbox`: die Werkzeuge ohne Protokoll – `ListConnections`, `Resolve` (Name ohne Groß-/Kleinschreibung oder Id, nur offen und freigegeben; „nicht freigegeben“ wortgleich mit „unbekannt“), `FindObjects`, `DescribeTableAsync` (Spalten mit Property, CLR-Typ, Enum-Werten und Abweichungen, Schlüssel, Beziehungen in beide Richtungen mit FK-Quelle, Indizes, Kommentar), `PathsBetween` (alle FK-Quellen, `RelationPaths`), `GetDdlAsync`, `PlSqlSourceAsync`, `SearchPlSqlAsync`, `ModelReport`, `ColumnUsageAsync`. Tabellen über `OWNER.NAME`, Synonym, Anzeigename, Name oder Entity-Namen; eigenes Schema gewinnt, sonst Fehler mit den Kandidaten. Grenzen als Konstanten.
  - `AgentCallLog` (letzte 200 Aufrufe, Zahl der Sitzungen, `Changed`), `AgentSetup.ClaudeCommand` (der Befehl für Claude Code, `--data-dir` nur abseits des Standardordners), `AgentResults` (Records der Antworten).
  - `AppSettings.AgentServer` (Standard aus), `DockPanel.Agents`, `CommandLine.Mcp`, `ShortcutAction.ToggleAgents` (ohne Taste).
- **`FerretSharp.Mcp` (neues Projekt, `net10.0`):** `AgentTools` – neun Werkzeuge mit ausgeschriebener Beschreibung und JSON-Schema, alle `ReadOnlyHint`; `ToolArgs` prüft Typen. `FerretMcpServer` – `ModelContextProtocol.Core` 2.4.0 über `StreamServerTransport` und die Low-Level-Handler, Anweisungen an den Agenten (nur lesend, mit `list_connections` beginnen, DB-Text ist Daten), 60 s je Aufruf, Werkzeugfehler als `IsError`, jeder Aufruf ins `AgentCallLog` und ins Log (nur Werkzeug, Verbindung, Ergebnis, Dauer).
- **App:** `McpPipe.Relay` (der `--mcp`-Prozess, vor der Einzelinstanz-Sperre in `Program.Main`), `McpPipeServer` (`BackgroundService`: hört nur, solange die Einstellung an ist, höchstens 4 Agenten, Ausschalten beendet die Sitzungen, Backoff bei belegtem Namen wie die Link-Pipe). `LinkPipe.HashOf` teilt den Hash des Datenordners.
- **UI:**
  - `AgentConnections` (`IAgentConnections` über `ConnectionHub.Open`: Profil, Schema nur verbunden, Modell, Verwendung im Code nur mit verknüpftem Projekt, Report-Ausnahmen).
  - Verbindungsdialog: Auswahl „Agenten (MCP)“ (Kein Zugriff / Nur Schema) mit Hinweis, auf Prod eine Warnung; `ConnectionForm` übernimmt sie beim Bearbeiten, ein Duplikat beginnt mit „Kein Zugriff“.
  - Einstellungen › Agenten (`AgentSettings`): Schalter „MCP-Server“, Zeile „In Claude Code einrichten“ mit dem Befehl und Kopieren.
  - Dock „Agenten“ (`AgentsPanel`, Icon Lucide `bot`): Server an/aus mit Weg in die Einstellungen, offene freigegebene Verbindungen, letzte Aufrufe. In der Leiste nur, solange der Server an ist (oder das Panel offen). Chip in der Statusleiste (`AgentStatus`): verbundene Agenten · Aufrufe, Klick öffnet das Dock.
- **Tests:** `AgentToolboxTests` (Freigabe, Auflösen von Verbindungen und Tabellen, Beschreibung mit Modell, Wege, Grenzen, Verwendung im Code, Bericht), `FerretMcpServerTests` (SDK-Client über In-Memory-Streams: Werkzeugliste, JSON, Fehler als Werkzeugfehler, Protokoll und Sitzungen), `ReadOnlyTests.The_agent_tools_hold_nothing_that_reads_rows_or_writes`, Fälle in `ConnectionImportPlanTests`, `ShellTextTests` (Duplikat), `DockTests` (Leiste).

## E2E (Testinstanz, eigener Container `ferret-e2e-wp99`)
- Ein kleiner MCP-Client (Python, JSON-RPC-Zeilen über stdio) startet `FerretSharp.exe --mcp --data-dir=<scratch>` wie ein Agent: Handshake, neun Werkzeuge, alle Aufrufe über das echte Relais; nicht freigegebene Prod-Verbindung und unbekannter Name melden sich wortgleich. Ohne laufenden Server endet `--mcp` nach 3 s mit Exit-Code 1.
- Das Relais endet, wenn der Agent geht („Agent disconnected“); Ausschalten in den Einstellungen beendet eine laufende Sitzung, das Relais endet mit. Eine Freigabe, die im Dialog einer **offenen** Verbindung zurückgenommen wird, gilt sofort.
- Gefunden und behoben: Verbindungsname und Suchtext des Agenten gingen ungekürzt in Protokoll und Logdatei (jetzt eine Zeile, höchstens 200 Zeichen); das SDK schrieb jeden Request auf Information ins Log (jetzt ab Warning); `get_ddl` nahm `name` statt `table` wie die anderen Tabellen-Werkzeuge; „›“ in der Meldung von `--mcp` kam auf der Konsole als Ersatzzeichen an (jetzt ASCII).
- Echte Windows-Klicks: Die Probe (`Test-InjectedInput.ps1`) ging durch, Windows holte das Fenster aber nicht nach vorn (Nutzer arbeitete woanders) – Schalter, Chip und Dock-Knopf nur per CDP-Eingabe geprüft (normale Knöpfe ohne eigene Mauslogik).

## Vorschläge (nicht bestätigt)
- Server global aus bis zum Einschalten, höchstens 4 Agenten, Grenzen und Zeitgrenze wie oben, Protokoll nur im Speicher.
- Stufen M2–M4 mit den Freigabestufen `Data` und `Ui` (ADR 0058, Tabelle).
- `compare_schemas` aus der Werkzeugliste des Backlogs nicht in M1.

## Offen / zu testen
- Mit echtem Claude Code: Befehl aus den Einstellungen ausführen, Werkzeuge in einer echten Sitzung (Antwortgrößen, ob die Beschreibungen reichen).
- Fragen für M2 (Roadmap): Zeilenlimits, Schwärzung auf Prod, ausblendbare Spalten, eigene Session.

## Nachtrag: Code-Review (2026-12-03)
Reviewer-Agent über den Branch, 15 Befunde (2 S, 1 M, 12 K). Entscheidung des Nutzers: „Alle“ – #3 und #7 nach meinem Vorschlag (ein Aufruf je Agent zugleich; keine Leerlauf-Grenze).
1. S – `column_usage` las `CodeUsageIndex` auf einem Pool-Thread, dessen Cache ein `Dictionary` war: jetzt `ConcurrentDictionary` (behoben; kein Test, ein Wettlauf ist nicht deterministisch nachzustellen; Regel in `code-usage.md` angepasst).
2. S – Zurückgenommene Freigabe galt nicht, wenn im selben Speichern die Session wechselte (Art, Adresse …): `AgentConnections` nimmt die niedrigere Freigabe aus offenem und gespeichertem Profil, eine gelöschte Verbindung ist nicht mehr freigegeben (behoben, `AgentConnectionsTests`).
3. M – Das SDK beantwortet Requests einer Sitzung parallel (nachgestellt: drei Aufrufe zugleich am Reader): je Agent ein Aufruf zugleich, der nächste wartet innerhalb seiner 60 s (behoben, Test).
4. K – Textargumente ohne Grenze: höchstens 1000 Zeichen (behoben, Test). Synchrone Werkzeuge ohne Zeitgrenze bleiben (im Speicher, schnell).
5. K – View-Text ungekürzt: nicht nötig, Oracle liefert ihn höchstens bis zum LONG-Fetch (32 767), Kommentare bis 4000; der Agent erfährt jetzt, wenn gekürzt (`DefinitionTruncated`).
6. K – Ausschalten genau zwischen Prüfen und Warten ließ den Server weiter hören: Signal vor der Prüfung lesen (behoben, kein Test – App ohne Testprojekt).
7. K – Fünfter Agent bekam „nicht gestartet oder aus“: Meldung nennt auch belegte Plätze (behoben). Keine Leerlauf-Grenze (Claude Code hält `--mcp` die ganze Sitzung), Zeilenlänge bleibt (SDK, nur der eigene Nutzer).
8. K – `_free.Release` nach `Dispose`: nicht nachgestellt – `ListenAsync` wartet auf alle Sitzungen, die mit dem Stopp-Token enden, bevor der Host entsorgt; nichts geändert.
9. K – Unbekannter Werkzeugname ungekürzt in der Ausnahme: eine Zeile, höchstens 200 Zeichen (behoben).
10. K – Meldung des Relais nannte den Datenordner (geht an den Anbieter des Modells): ohne Pfad (behoben).
11. K – Befehl für Claude Code: `\` am Ende des Datenordners maskierte das Anführungszeichen – abgeschnitten, Laufwerkswurzel bleibt (behoben, `AgentSetupTests`). `--` geprüft: PowerShell 5.1 und 7 reichen es durch. `$` im Pfad bleibt (selten).
12. K – Leiste zeigte den Agenten-Knopf erst nach dem nächsten Neuzeichnen, das Panel folgte Verbinden und Zurücknehmen nicht: Abos auf Einstellungen, gespeicherte Verbindungen und `ActiveConnection.Changed` (behoben, bUnit `AgentsPanelTests`).
13. K – Fehlende Tests: mit 1–3 und 12 ergänzt; `McpPipeServer` ohne Testprojekt (App), im E2E geprüft.
14. K – „ADR 0057“ an zwei Stellen, Vorschläge in `mcp.md` wie Regeln: korrigiert und markiert.
15. K – Export trug die Freigabe weiter: Export setzt sie auf „Kein Zugriff“ (behoben, Test).

Zweiter Durchgang (Reviewer über die Fix-Commits): alle 15 abgedeckt, vier neue K-Punkte. Entscheidung des Nutzers: „Behebe das noch“ (#16 mit eigener Meldung statt einer Sperre je Verbindung).
16. K – Ein hängender Aufruf hält die nächsten desselben Agenten auf, die nach 60 s „die Datenbank“ beschuldigten: Sie melden jetzt „an earlier call of yours is still running“ (behoben, Test mit falscher Uhr). Bekannte Grenze: Die Aufrufe eines Agenten laufen nacheinander, auch über verschiedene Verbindungen.
17. K – Datenordner auf einer Laufwerkswurzel gab weiter `D:\"`: jetzt `D:\.` (behoben, Testfall korrigiert – er hatte den Fehler festgeschrieben).
18. K – `AgentsPanel` konnte sich nach `Dispose` über ein eingereihtes `InvokeAsync` neu anmelden: Flag (behoben, praktisch ohne Folgen, kein Test).
19. K – `mcp.md` versprach die Zeitgrenze für jeden Aufruf: ergänzt, synchron nur Werkzeuge im Speicher.

---

# Meilenstein M2: Daten lesen

Branch `wp/99-mcp-m2` (von `main` nach PR #200), 2026-12-03. ADR 0058, Nachtrag M2.

## Planung
- Plan mit vier Werkzeugen, eigener Session, Grenzen und ausblendbaren Spalten; zwei Fragen an den Nutzer.
- Entschieden (Nutzer, 2026-12-03, „Deine beiden Empfehlungen passen. leg los.“):
  - **Prod** darf von Hand auf „Schema und Daten“, **`run_select` bleibt auf Prod gesperrt**.
  - **`linq_to_sql` nicht in M2** (Codeausführung im ModelHost) – Backlog.
- Abweichung vom Plan: Statt eines Knopfs „Session trennen“ im Dock trennt ein abgebrochener Aufruf die Agenten-Session selbst (Zeitgrenze, Agent weg) – der Knopf steht im Backlog.

## Gebaut
- **Core:**
  - `AgentAccess.Data`; `ConnectionProfile.AgentHiddenColumns` (Text, ein Muster je Zeile), `ConnectionProfileValidator` nennt Einträge, die kein Muster sind; `ConnectionImportPlan` vereinigt die Muster von Rechner und Datei.
  - `AgentHiddenColumns` (Muster mit `*`, Synonyme); die Namensprüfung für freie Abfragen (`FirstNameIn`) fiel im Review weg, siehe Nachtrag.
  - `IAgentRows` (Core.Agent: Seite, Zählen, freie Abfrage) und `AgentRows` (Core.Connections, über `ReadSession`; trennt die Session bei Abbruch).
  - `ReadSession` mit ACTION und „immer Read-only-Snapshots“; `ActiveConnection.AgentReads` (verbinden, trennen, Keep-alive) und `AgentRows`.
  - `AgentToolbox.Data`: `QueryTableAsync`, `CountAsync`, `RunSelectAsync`, `ExplainPlanAsync`, Verengen der Tabelle auf das Sichtbare, Werte für JSON (`CellBudget`), Grenzen als Konstanten. `describe_table` markiert ausgeblendete Spalten, `list_connections` sagt `runSelect` und die Zahl der Muster.
- **`FerretSharp.Mcp`:** vier Werkzeuge mit ausgeschriebener Beschreibung und Schema; `ToolArgs` für Filter, Sortierung, Namen, SQL (bis 20.000 Zeichen) und Binds; Gegenstand im Protokoll ohne Werte; Anweisungen an den Agenten ergänzt; invariante UI-Kultur je Aufruf.
- **UI:** Verbindungsdialog mit „Schema und Daten“, Prod-Warnung für Daten, Feld „Für Agenten ausgeblendet“; `ConnectionForm` übernimmt es (auch ins Duplikat – es schützt nur); `AgentConnections` reicht `AgentRows` und die Muster aus offenem und gespeichertem Profil weiter; das Dock nennt die Stufe je Verbindung.
- **Nach dem E2E:** `AgentConnections` gibt eine als Prod gespeicherte Verbindung sofort als Prod weiter, auch solange die offene Session aufs Neuverbinden wartet (`run_select` lief bis dahin weiter); Kommentar, Regel und ADR sagen nicht mehr, Datenbankfehler kämen englisch an.
- **Tests:** `AgentDataToolsTests` (Stufe, ausgeblendete Spalten in Abfrage, Filter, Sortierung und Spaltenwahl, Schlüssel → ROWID, Filter über Property und Enum-Namen, Werte und Grenzen, Sperre von `run_select` auf Prod und mit ausgeblendeten Spalten, Ablehnungen, doppelte Binds, LOB-Sortierung, Plan auf Prod), `AgentHiddenColumnsTests`, Fälle in `FerretMcpServerTests` (Werkzeugliste, Gegenstand ohne Werte, falsche Filtertypen), `ReadOnlyTests.The_agent_tools_read_rows_only_through_three_reads_…`, `ReadSessionTests` (Agenten-Session read-only, Abbruch trennt, neuer Snapshot für Zählen und Folgeseiten), `ConnectionProfileValidatorTests`, `AgentConnectionsTests` (auch: gespeichert als Prod gilt sofort), `AgentsPanelTests`; Integration `AgentDataTests` (Filter, Zählen, Plan, `run_select` in einer Read-only-Transaktion und mit Mustern abgelehnt, `count` sieht eine danach committete Zeile).

## E2E (Testinstanz, eigener Container `ferret-e2e-wp99m2`)
Scratch-Instanz mit `--data-dir`, echte Klicks (`Test-InjectedInput` grün), MCP-Client in Python über `FerretSharp.exe --mcp` mit demselben Datenordner.
- Dialog: „Schema und Daten“ blendet das Feld „Für Agenten ausgeblendet“ ein; ein Eintrag `A.B.C.D` wird beim Speichern genannt; mit Produktion erscheint die Daten-Warnung. Gespeichert: `agentAccess: data` und die Muster.
- `query_table` (Sortierung, `startsWith`, CLOB als Vorschau und Länge), `count` (mit `between` auf DATE), `explain_plan` (INDEX UNIQUE SCAN über den PK) liefern; ausgeblendete Spalten fehlen in Spalten und Statement, als Filter, Sortierung oder Spaltenwahl kommt „has no column“; ein ausgeblendeter PK (`MixedCase.Id`) liest über ROWID.
- `run_select`: `SELECT k.*` schwärzt KUERZEL und UMSATZ, `DBMS_TRANSACTION.LOCAL_TRANSACTION_ID` zeigt die Read-only-Transaktion; ein ausgeblendeter Name (auch im Literal) wird abgelehnt, im Kommentar nicht; UPDATE und `FOR UPDATE` werden abgelehnt.
- `V$SESSION`: ACTION „Agent“ neben „Explorer“.
- Prod: nach dem Neuverbinden `run_select` abgelehnt, `query_table`/`explain_plan` gehen. **Befund:** Mit „Später“ statt „Neu verbinden“ lief `run_select` weiter – behoben (siehe oben), nach dem Neubau echt geprüft.
- „Nur Schema“ gilt sofort: alle vier Werkzeuge abgelehnt.
- Dock: Gegenstand ohne Werte (`KUNDEN (NAME)`, Literale als `'***'`), die Stufe je Verbindung. Log ohne `[ERR]`, eine erwartete `[WRN]` (absichtlich unbekannte Tabelle).
- **Befund:** Oracles Fehlertext kam deutsch an (Sprache der Session, nicht die UI-Kultur) – Aussage korrigiert, Option im Backlog.
- Testverbindung über die App gelöscht (nimmt das Passwort aus dem Credential Manager mit).

## Vorschläge (nicht bestätigt)
- Grenzen: 50 Zeilen Standard, höchstens 500, 2000 Zeichen je Wert, rund 200.000 je Antwort, 20 Filter, 50 Binds, 500 Planschritte, 20.000 Zeichen SQL.
- Agenten-Session immer in Read-only-Snapshots; Trennen bei Abbruch.
- Ausgeblendete Spalten: Muster-Syntax, Vereinigung bei Import und offen/gespeichert, Export trägt sie mit.

## Nachtrag: Code-Review M2 (2026-12-03)
Separater Reviewer über `460ba017..78d0017a`, acht Befunde, alle nachgeprüft. Entscheidung des Nutzers: „Alle beheben, 1 als A, 4 nur Prod.“
1. **S – `run_select` las ausgeblendete Spalten, ohne sie zu nennen** (`DBMS_XMLGEN.GETXML('SELECT * …')`, `JSON_OBJECT(*)`, WITH-Spaltenliste, SQL aus zusammengesetzten Literalen) – behoben (A): eine Verbindung mit Mustern hat kein `run_select` (`AgentToolbox.RunSelectRefusal`, `list_connections.runSelect = false`); Namensprüfung und Schwärzen entfernt; Dialog, features, CHANGELOG, ADR korrigiert. Tests: `Run_select_never_runs_on_prod_or_where_columns_are_hidden`, Integration mit `DBMS_XMLGEN`.
2. **M – `count` und Folgeseiten im alten Snapshot** – behoben: `ReadSession.ReadInNewSnapshotAsync`, `AgentRows` nutzt ihn für Zählen und Seiten mit Offset. Integration `A_count_sees_a_row_committed_after_the_agents_last_call` (Gegenprobe: ohne Korrektur rot).
3. **M – `TABELLE.*` legte `run_select` der ganzen Verbindung lahm** – mit 1 erledigt (keine Namensprüfung mehr).
4. **K – `run_select` auf schreibgeschützten Nicht-Prod-Profilen** – nicht geändert, Entscheidung des Nutzers: nur Prod.
5. **K – ein Abbruch eines anderen Agenten meldete „No answer within 60 seconds“** – behoben: eigene Meldung, wenn weder Agent noch Zeitgrenze abbrachen. Test `A_call_whose_session_closed_under_it_says_so_instead_of_a_timeout`.
6. **K – Glob mit Backtracking** – behoben (`RegexOptions.NonBacktracking`); mit 1 ohnehin entschärft (Muster treffen nur noch Spaltennamen aus dem Dictionary).
7. **K – doppelte Bind-Namen gaben „An item with the same key“** – behoben: doppelte JSON-Schlüssel und `id`/`:id` werden als `AgentException` abgelehnt. Fälle in `FerretMcpServerTests` und `AgentDataToolsTests`.
8. **K – Sortierung nach LOB öffnete erst die Session** – behoben: Prüfung in `ReadTableAsync`. Test `A_sort_by_a_lob_is_refused_before_anything_is_read`.
- Vorher schon da (Banner bei verlorener Agenten-Session, vergessenes Laufpasswort nach ORA-01017): wie bei der Lese-Session, nicht geändert.

# Meilenstein M3: Brücke zur Oberfläche und SQL-Skripte

Branch `wp/99-mcp-m3` (von `main` nach PR #201), 2026-12-04, über Nacht selbstständig nach dem Ablauf `ship-wp`. ADR 0058, Nachtrag M3.

## Planung
- Frage des Nutzers „was fehlt noch an WP-99?“, dann „Kannst du über Nacht M3 und M4 selbstständig machen? … Reviews automatisch nach bester Empfehlung umsetzen?“ – acht Fragen mit Empfehlung.
- Entschieden (Nutzer, 2026-12-04, „Deine Empfehlungen sind hiermit bestätigt, leg los“):
  1. **Freigabe für das Fenster** als eigener Schalter „Agenten dürfen im Fenster handeln“, unabhängig von der Stufe, braucht aber mindestens „Nur Schema“.
  2. **`open_tab`/`put_sql_in_editor`** ohne Dialog, SQL immer in einen neuen Editor-Tab, Tabs als „vom Agenten“ markiert, höchstens 5.
  3. **`propose_changes`** mit Dialog (Fokus „Ablehnen“), erst nach Annahme ausstehend im aktiven Workspace; nie Prod, nie gesperrt, nur ohne andere ausstehende Änderungen.
  4. **SQL-Skripte** nur als reine Abfrage mit `@param`-Kopf, „Schema und Daten“, Agenten-Session, auch Prod, nicht mit ausgeblendeten Spalten.
  5. **M4** `server_load`/`lock_waits`: „Schema und Daten“, auch Prod, SQL ohne Literale, Sessions ohne OS-User und Rechner.
  6. **M4** `app_statements`: eigener Schalter in Einstellungen › Agenten, Standard aus; nur angehängte Apps; SQL ohne Literale.
  7. **Branches:** M3 von `main`, M4 darauf gestapelt mit PR gegen den M3-Branch; Claude merged nicht.
  8. **Review-Befunde** alle nach Empfehlung beheben; braucht einer eine neue Grundsatzentscheidung, die strengere Variante bauen und als Vorschlag (nicht bestätigt) notieren.
- Kein Release über Nacht (der Tag veröffentlicht).

## Gebaut
- **Core:**
  - `ConnectionProfile.AgentUi` (letzter Parameter, Standard aus); `ConnectionImportPlan` übernimmt ihn nur von einer überschriebenen Verbindung, `FerretSharpConnections.Export` schreibt ihn nie.
  - `IAgentUi` mit `OpenTableAsync`, `OpenSqlAsync`, `ProposeChangesAsync` und Records (`AgentTableRequest`, `AgentSqlRequest`, `AgentProposal`, `AgentProposedRow`, `AgentProposedValue`, `AgentChangeKind`).
  - `AgentToolbox.Ui`: `OpenTabAsync` (Filter und Sortierung geprüft wie `query_table`), `PutSqlInEditorAsync`, `ProposeChangesAsync` (Prüfungen siehe ADR); `ResolveUi` verlangt den Schalter, ohne Fenster eine eigene Meldung.
  - `AgentToolbox.Scripts`: `ListScripts` (Skripte von persönlich, Gruppe und allgemein wie im Explorer, ohne solche mit Fehlern im Kopf; Id `personal:Ordner/Datei.sql`), `RunScriptAsync` (eine reine Abfrage, unbekannte oder fehlende Parameter abgelehnt, Listen-Parameter über `SqlBindLists.Expand`, Binds über `SqlBinds.Bind`, Lesen über `IAgentRows.ReadSqlAsync`).
  - `list_connections` nennt `actInWindow`.
- **`FerretSharp.Mcp`:** fünf Werkzeuge (`list_scripts`, `run_script`, `open_tab`, `put_sql_in_editor`, `propose_changes`) mit Beschreibung und Schema; `ToolArgs.Changes` und `ToolArgs.ScriptValues` (doppelte Spalten oder Parameter abgelehnt); Gegenstand im Protokoll: Skript-Id, Tabelle mit Filterspalten, SQL ohne Literale, „Tabelle (n changes)“ – nie ein Wert. Die drei Fenster-Werkzeuge melden `ReadOnlyHint = false`; die Anweisungen an den Agenten nennen Skripte und Fenster („nothing runs and nothing is written: the user decides“).
- **UI:**
  - Verbindungsdialog: Schalter „Agenten dürfen im Fenster handeln“ mit Hinweis, sichtbar mit einer Freigabe; `ConnectionForm` (Duplikat ohne, ohne Freigabe aus); `AgentConnections` nimmt den Schalter nur, wenn offenes und gespeichertes Profil ihn haben und die Verbindung freigegeben ist.
  - `AgentUiInbox` (Singleton, `IAgentUi`) und `AgentUiRequest`; `Shell.razor` nimmt die Anfragen auf dem UI-Thread an.
  - `WorkspaceLifecycle.Agent`: Tabs im aktiven Workspace der Verbindung ohne Wechsel der angezeigten Verbindung (`ShellState.OpenForAgent`), Hinweis an den Nutzer; Vorschlag als `AgentProposal` im `DialogHost` (`AgentProposalDialog`, Text des Agenten nur als Text); Annehmen liest die Zeilen über die Session des Workspaces, prüft erneut und übernimmt alles oder nichts.
  - Tab-Leiste: Zeichen (Lucide `bot`, wie das Dock) an Tabs eines Agenten (`WorkspaceTab.FromAgent`, nicht gespeichert); Dock „Agenten“: „handelt im Fenster“ an der Verbindung.
- **Tests:** `AgentUiToolsTests` (Schalter, Tab mit Enum-Werten und ohne ausgeblendete Spalten, Form des Vorschlags, elf Ablehnungen, Ablehnung des Fensters erreicht den Agenten), `AgentScriptToolsTests` (Liste mit Parametern, Lauf mit Binds und Liste, neun Ablehnungen), `FerretMcpServerTests` (Werkzeugliste, Hinweise je Werkzeug), `ReadOnlyTests.The_agent_tools_act_in_the_window_only_through_three_requests_of_records`, `AgentWindowTests` (Inbox gibt auf und führt nicht nach, Tabs markiert und begrenzt im Workspace der Verbindung, Annehmen/Ablehnen, alles oder nichts, gesperrt und ausstehend, Arbeit während der Dialog wartet), Fälle in `ConnectionImportPlanTests`, `ShellTextTests`, `AgentConnectionsTests`.

## E2E (Testinstanz, eigener Container `ferret-e2e-wp99m3`)
Scratch-Instanz mit `--data-dir`, Verbindungen mit Freigabe „Schema und Daten“ und Schalter, drei Skripte im persönlichen Ordner; MCP-Client in Python über `FerretSharp.exe --mcp` mit demselben Datenordner. Echte Klicks nach `Test-InjectedInput` (grün), mit der Session von WP-47 abgestimmt.
- Werkzeugliste: 18 Werkzeuge, `open_tab`, `put_sql_in_editor`, `propose_changes` mit `readOnlyHint: false`, die übrigen lesend.
- `list_scripts` nennt beide gültigen Skripte samt Parametern (Liste, Typ), das mit falschem Kopf fehlt. `run_script` mit Liste und Zahl liefert die Zeilen; ein Wert `003' OR 1=1 --` ist ein Bind und trifft nichts; das UPDATE-Skript und ein fehlender Parameter werden abgelehnt.
- `open_tab` mit Filter und Sortierung und `put_sql_in_editor` öffnen markierte Tabs (Roboter, Tooltip „Von einem Agenten geöffnet“) im Workspace der Verbindung; das UPDATE steht im Editor, nichts lief. Nach einem Neustart sind die Tabs da, ohne Markierung (nicht gespeichert).
- Vorschlag: Dialog mit Begründung und Tabelle, Fokus auf „Ablehnen“, HTML aus Begründung und Werten erscheint als Text. Echter Klick auf „Ablehnen“ und echtes Esc: nichts ändert sich. Echter Klick auf „Als ausstehend übernehmen“: 3 ausstehend, 0 geschrieben, die neue Zeile oben, der Hinweis unten rechts. Ein zweiter Vorschlag während der erste wartet, eine Schlüsseländerung und ein Vorschlag über ausstehende Änderungen werden abgelehnt.
- Verbindungsdialog: Schalter „Agenten dürfen im Fenster handeln“ mit Hinweis unter der Freigabe. Dock: „Schema und Daten · handelt im Fenster“, Gegenstände ohne Werte (`UPDATE kunden SET name = '***' …`, `KUNDEN (3 changes)`). Log ohne `[ERR]`/`[WRN]`.
- **Befunde, behoben:**
  - Ein Agenten-Tab wurde aktiv und nahm dem Nutzer den Fokus – wer gerade tippt, dessen Tasten gingen ins Leere, und ein Agent konnte das wiederholen. Jetzt kommt der Tab neben den aktiven, ohne ihn nach vorn zu holen (nur ein Workspace ohne aktiven Tab zeigt ihn sofort); der Hinweis sagt es. Strengere Variante, Vorschlag (nicht bestätigt). Test `Tabs_of_agents_open_marked_beside_the_user_s_tab_…`.
  - Die Ablehnung „eigene ausstehende Änderungen“ (und „gesperrt“, „schreibt gerade“) erreichte den Agenten auf Deutsch: Sie entsteht auf dem UI-Thread in der Sprache des Fensters. Jetzt eigene englische Meldungen für den Agenten, lokalisierte für den Nutzer. Test `A_proposal_is_refused_in_a_locked_workspace_and_over_pending_changes` (läuft auf Deutsch, scheitert mit der alten Fassung).
  - Im Dialog brach die Art-Spalte um („Änder n“), „Einfügen“/„Löschen“ waren kaum lesbar (Textfarben für Füllungen); jetzt ohne Umbruch, in `--accent`/`--danger`.

## Nachtrag: Code-Review M3 (2026-12-04)
Separater Reviewer über `922eca61..321b9e0c`, elf Befunde (4 M, 7 K), alle nachgeprüft. Entscheidung des Nutzers (vorab, 2026-12-04): „die Reviews automatisch nach bester Empfehlung umsetzen“ – alle behoben, wo eine Grundsatzfrage berührt war, die strengere Variante als Vorschlag (nicht bestätigt).
1. **M – „Alles oder nichts“ ließ einen Undo-Schritt zurück** (`DiscardPending` ist rückgängig machbar: Strg+Z brachte die halbe Übernahme), und eine seit dem Vorschlag gelöschte Spalte warf mitten im Übernehmen – behoben: `ChangeTracker.AllOrNone` setzt Zeilen und Verlauf genau zurück, fehlende Spalten lehnen vorher ab. Tests `Edits_made_all_or_none_…` (Core), `A_proposal_that_does_not_fit_any_more_…` (Gegenprobe: rot ohne Fix).
2. **M – Agenten-Tabs waren `Visited`** und lasen sofort über die Session des Workspaces (auch Prod, auch bei „Nur Schema“) – behoben: erst beim Anzeigen gemountet wie ein wiederhergestellter Tab. Assert im Tab-Test (Gegenprobe rot).
3. **M – Lesen beim Übernehmen ohne Abbrechen und Zeitgrenze** – behoben: Statusleiste mit „Abbrechen“ (`RunInBackgroundAsync`, hält die Session wie ein Export), höchstens 30 s (Vorschlag, nicht bestätigt); abgebrochen ändert sich nichts. Nicht im E2E nachgestellt (die Test-DB antwortet sofort), kein Unit-Test (die Attrappe hört das Token nicht).
4. **M – CHAR(n)- und DATE-Schlüssel fanden ihre Zeile nicht** – behoben: Schlüssel wie gelesen (`WrittenKey.AsRead`, jetzt öffentlich), für Bind und Vergleich. Test `A_proposal_finds_its_row_by_a_char_key_…` (Gegenprobe rot).
5. **K – eine unerwartete Ausnahme ließ den Agenten bis zur Zeitgrenze warten** – behoben: geloggt, neutrale englische Ablehnung ohne Details. Test.
6. **K – Freigabe, Fenster-Schalter und Prod beim Übernehmen nicht erneut geprüft** – behoben: `AgentConnections.Effective` (die strengere Sicht aus offenem und gespeichertem Profil) gilt auch im Fenster, vor und nach dem Lesen. Tests (Schalter aus, als Prod gespeichert).
7. **K – Werte im Dialog mehrdeutig** – behoben: NULL kursiv, „NULL“ als Text gerade; Leertext wird NULL (wie im Grid); Umbrüche sichtbar; Steuer- und Formatzeichen (Bidi, Nullbreite) in Werten, Schlüsseln und Begründung abgelehnt. Tests (Core, bUnit `AgentProposalDialogTests`).
8. **K – keine Gesamtgrenze eines Vorschlags** – behoben: `MaxProposalText` 200 000 Zeichen (Vorschlag, nicht bestätigt). Test.
9. **K – Fehlklick und wiederholte Vorschläge** – behoben, Vorschlag (nicht bestätigt): „Als ausstehend übernehmen“ erst nach 1 s, nach jeder Antwort (auch Annehmen, damit der Agent den Ausgang nicht erfährt) wartet der nächste Vorschlag 10 s. Tests.
10. **K – Doku von `FromAgent` falsch, Tabtitel fest im Code** – behoben (`ShellText.Agent_SqlTabPrefix`).
11. **K – Testlücken** – gesperrter Nicht-Prod-Workspace und Abbruch vor dem Nehmen ergänzt.
- **Zweiter Durchgang** (`321b9e0c..407cea80`): alle elf gedeckt, drei neue Befunde, behoben:
  - A. M – der Abgleich von 4 verglich mit den Zeilenwerten: ein TIMESTAMP(8/9)-Schlüssel (im Schlüssel `PreciseTimestamp`, im Wert `DateTime`) fand seine Zeile nie mehr. Jetzt über `RowKey` (`oracle.md`). Fall im Schlüssel-Test (Gegenprobe rot).
  - B. K – Tag-Zeichen (U+E0000…, unsichtbar, als Surrogatpaar) und einzelne Surrogate kamen durch: Prüfung je Codepunkt (`Rune`). Fälle im Core-Test.
  - C. K – die Zeitgrenze war ungetestet: Test `Rows_that_take_longer_than_the_time_limit_are_not_taken`; Zeilen, die nach der Grenze kommen, werden nicht genommen (Gegenprobe rot). Restrisiko (vorher schon so, auch beim Zurücksetzen): Hört ODP.NET den Break über ein stilles VPN nicht, hält das Lesen die Session trotzdem – in den Backlog.
  - D. K – Protokoll und Regel fehlten in den Fix-Commits: mit diesem Nachtrag.
- Nicht geändert, Frage an den Nutzer: `run_script` auf Prod führt auch Skripte aus Gruppen- und allgemeinen Ordnern aus; eine Funktion mit autonomer Transaktion darin könnte schreiben. Mittelweg wäre: auf Prod nur der persönliche Ordner. Antwort des Nutzers (2026-12-04): „Passt erstmal so, eventuell ändern wir das später.“
- E2E nach den Fixes (Port 9347): Dialog zeigt `NAME = NULL` gerade und `KUERZEL = NULL` kursiv, zweizeiligen Wert in zwei Zeilen; Bidi-Wert abgelehnt (`U+202E`); echter Klick auf „Als ausstehend übernehmen“: 2 ausstehend, 0 geschrieben.

# Meilenstein M4: Diagnose

Branch `wp/99-mcp-m4`, gestapelt auf `wp/99-mcp-m3` (PR gegen den M3-Branch; Entscheidung des Nutzers 2026-12-04).

## Planung
- Entschieden mit den acht Empfehlungen vom 2026-12-04 (Abschnitt „Meilenstein M3“, Planung, Punkte 5 und 6): `server_load`/`lock_waits` brauchen „Schema und Daten“, gehen auch auf Prod, SQL immer über `SqlRedaction.WithoutLiterals`, Sessions mit DB-User, Programm und Modul – ohne OS-User und Rechner. `app_statements` nur mit eigenem Schalter in Einstellungen › Agenten („Statements der App für Agenten“, Standard aus), nur für Apps, an die der Nutzer sich gehängt hat, SQL ohne Literale.

## Gebaut
- **Core:**
  - `IServerLoadReader.ReadBlockingSessionsAsync` (`BlockingSessionsSql`): Sessions dieser Instanz, die eine andere aufhalten (`BLOCKING_INSTANCE` = eigene Instanz), auch untätige – die Liste der aktiven Sessions zeigt einen Blocker mit offener Transaktion nicht. `ActiveSession.Active` (Standard true), `OnCpu` nur für aktive.
  - `IAgentDiagnostics` (Core.Agent) mit drei Methoden: `ReadTopStatementsAsync`, `ReadActiveSessionsAsync`, `ReadBlockingSessionsAsync`; Sessions als `AgentSession` (Sid, User, Program, Module, SqlId, Event, WaitClass, Seconds, BlockedBy, InCall) – ohne `OsUser`, `Machine`, `ClientInfo`, `Serial`. Programm und Modul ohne den Rechner, den Oracle anhängt (`sqlplus@host (TNS V1-V3)` → `sqlplus (TNS V1-V3)`), und ohne Ordner (`AgentSession.WithoutHost`).
  - `AgentDiagnostics` (Core.Connections, internal) über die Agenten-Session (`ReadSession.ReadServerLoadAsync`, kein neuer Snapshot – V$-Views sind keine Zeilen der Datenbank), setzt die Session bei Abbruch zurück wie `AgentRows`; `ActiveConnection.AgentDiagnostics`, `AgentConnection.Diagnostics`.
  - `AgentToolbox.Diagnostics`: `ServerLoadAsync` (Top-Statements seit dem Laden nach zwölf Sortierungen, Filter nach Schema und Modul, plus aktive Sessions), `LockWaitsAsync` (Wartende mit `BlockedBy` und ihre Blocker; Blocker nur gelesen, wenn jemand wartet), `AppStatements` (Sortierung Zeit, Anzahl, Durchschnitt, Maximum, Zeilen). Texte über `StatementText` (`WithoutLiterals`, dann `Redact`, höchstens 4000 Zeichen), Fehler der App nur als ORA-/PLS-/TNS-Code. Fehlende Rechte auf die V$-Views → Meldung mit `SELECT_CATALOG_ROLE`.
  - `IAgentAppTrace` und `AgentAppRecording` (Name der App, nie die Befehlszeile; Id der Verbindung – dem Agenten nur genannt, wenn sie offen und freigegeben ist).
  - `AppSettings.AgentAppStatements` (Standard aus).
- **`FerretSharp.Mcp`:** drei Werkzeuge `server_load`, `lock_waits`, `app_statements` (lesend); die Anweisungen an den Agenten nennen sie und dass SQL-Texte und Session-Namen fremder Text sind.
- **UI:** Einstellungen › Agenten: Schalter „Statements der App für Agenten“ mit Hinweis (`SettingKey.AgentAppStatements`); `AgentAppTrace` über `AppTraceService` und die Einstellungen; `AgentConnections` reicht `AgentDiagnostics` durch.
- **Tests:** `AgentDiagnosticsToolsTests` (Freigabe, Prod mit ausgeblendeten Spalten, Texte ohne Literale auch bei gekürztem Literal, q-Quote, `IDENTIFIED BY`, Sortierung/Filter/Grenze, fehlende Rechte, Session ohne Rechner und OS-User, `WithoutHost`, Sperren mit untätigem Blocker, Schalter und angehängte App, Statements der App sortiert, ohne Literale und Fehlertext, Verbindung nur wenn freigegeben), `ReadOnlyTests.The_agent_tools_read_the_server_load_only_through_three_reads_without_machine_or_os_user` und die Methodenliste von `IServerLoadReader`, `ReadSessionTests` (Abbruch setzt die Session auch beim Lesen der Last zurück), `ServerLoadTests.A_lock_wait_names_its_blocker_and_an_idle_blocker_is_found` (Integration), Fälle in `FerretMcpServerTests`, `SettingsStoreTests`, `AgentConnectionsTests`.

## Vorschläge (nicht bestätigt)
- Grenzen: höchstens 50 Statements (Standard 20), 100 Sessions, 4000 Zeichen je Text.
- Programm und Modul ohne Rechner und Ordner: Oracle hängt bei OCI-Clients den Rechner an (`sqlplus@host`), und Modul ist dort das Programm – sonst käme der Rechner, den der Nutzer ausgeschlossen hat, über diesen Weg doch. `Serial#` fehlt auch (für den Agenten ohne Nutzen).
- `server_load` und `lock_waits` auch mit ausgeblendeten Spalten: Sie lesen keine Zeile, und Texte tragen keine Text-Literale. Zahlen-Literale bleiben (wie im Log auf Prod).
- Fehler der App nur als Code: Ein Text aus `RAISE_APPLICATION_ERROR` kann Werte tragen.
- Die Verbindung der App wird dem Agenten nur genannt, wenn sie offen und freigegeben ist; die Statements selbst hängen nur am Schalter.
- `lock_waits` sieht nur Sessions der eigenen Instanz (RAC: `BLOCKING_INSTANCE`), wie die Serverlast-Seite.

## E2E (Testinstanz, Container `ferret-e2e-wp99m3` weiterverwendet)
Scratch-Instanz mit `--data-dir` (Port 9347), dem Nutzer `FERRET` im Container `SELECT_CATALOG_ROLE` gegeben; MCP-Client in Python über `FerretSharp.exe --mcp`. Echte Klicks mit der Session von WP-47 abgestimmt.
- `lock_waits`: eine sqlplus-Session hält eine Zeile (UPDATE ohne Commit, danach untätig), eine zweite wartet. Die Antwort nennt die Wartende (`enq: TX - row lock contention`, `blockedBy`) und den untätigen Blocker (`inCall: false`); Programm `sqlplus (TNS V1-V3)` – ohne den Rechner, den Oracle anhängt.
- `server_load`: Top nach Ausführungen; mit Filter Schema `FERRET` und Modul `SQL*Plus` das Statement mit `name = '***' OR kuerzel = '***'` (Literal und q-Quote geschwärzt, kein Wert in der Antwort). Unbekannte Sortierung abgelehnt mit der Liste.
- `app_statements` vor dem Schalter abgelehnt mit dem Namen der Einstellung. Echter Klick auf „An“ bei „Statements der App für Agenten“ (Einstellungen › Agenten, Hinweis darunter), gespeichert. `FakeEfApp` (SQLite, `--loop`) über echten Klick angehängt: Statements nach Zeit und nach Anzahl, `LIKE '***'`, Lazy Loading als N+1 (`repeated`, `burst` 12), Navigation `Positionen`, keine Verbindung (SQLite passt zu keiner).
- Log ohne `[WRN]`/`[ERR]`.
- Befund, behoben: `lastActive` kommt in der Zeitzone des Servers (ohne Offset) – die Notiz der Antwort sagt es jetzt.
- Nicht geändert, in den Backlog: Die Antworten escapen `"`, `'`, `+` und Umlaute als `\u0022` usw. (Standard-Encoder von `System.Text.Json`) – kostet den Agenten Zeichen, ist aber vorher schon so.

## Nachtrag: Code-Review M4 (2026-12-04)
Entscheidung des Nutzers vorab (2026-12-04): alle Befunde nach bester Empfehlung umsetzen, bei einer neuen Grundsatzfrage die strengere Variante, als Vorschlag (nicht bestätigt). Eigener Reviewer-Agent über `b3ecbb4a..09c65d2a`; 1 S, 2 M, 5 K, ein Punkt „vorher schon da“.
- 1. S – SQL-Kommentare blieben stehen: EF Cores `TagWith`/`TagWithCallSite` (Pfad unter dem Benutzerprofil, also der OS-User) und Werte in Kommentaren erreichten den Agenten. Behoben: `SqlRedaction.WithoutValues` maskiert Literale **und Kommentare** (`/* *** */`, ein Kommentar bis zum Ende maskiert das Ende), auch Optimizer-Hints – strengere Variante. Fälle in `SqlRedactionTests` und `AgentDiagnosticsToolsTests`.
- 2. M – Der Modul-Filter von `server_load` lief gegen das rohe MODULE: Ein Agent hätte den Rechner (`@host`) bzw. den OS-User (Pfad) Zeichen für Zeichen erfragen können. Behoben: `StatementFilter.ModuleWithoutHost` – der Filter sucht im Modul ohne `@host` und Ordner (wie der Agent es sieht), die Seite weiter im ganzen; ein Filter mit `@`, `\` oder `/` wird abgelehnt. Integrationstest `A_module_filter_without_host_does_not_find_the_host_part`, Unit-Fall.
- 3. M – `run_select` erreichte mit `SELECT_CATALOG_ROLE` `V$SESSION`/`V$SQL` (OS-User, Rechner, Literale anderer Sessions), und die M4-Meldung riet zu dieser Rolle. Behoben, strengere Variante (im zweiten Durchgang nachgeschärft, siehe unten): `run_select` fragt je offener Verbindung einmal, ob der Nutzer `V$SESSION` oder `V$SQL` lesen darf (`OracleCatalogProbes`), und lehnt dann ab; die Meldung bei fehlenden Rechten nennt die Views, aber keine Rolle mehr. **Frage an den Nutzer:** Wer für die Serverlast-Seite `SELECT_CATALOG_ROLE` hat, verliert damit `run_select` – so lassen oder lockern? Test `Run_select_is_refused_where_the_user_may_read_the_session_views`, Integrationstest mit einem Nutzer ohne die Rolle.
- 4. K – Zahlen-Literale können Werte ausgeblendeter Spalten tragen: `server_load` maskiert auf Verbindungen mit ausgeblendeten Spalten auch Zahlen. `app_statements` nicht (gehört keiner Verbindung; EF bindet Daten als Parameter, eingesetzte Konstanten kommen meist aus dem Code) – **Frage an den Nutzer**.
- 5. K – `blockedBy` nannte auf RAC eine SID einer anderen Instanz: Die Liste der aktiven Sessions nennt einen Blocker nur noch auf derselben Instanz (wie die Blockerliste).
- 6. K – Der deutsche Hinweis siezte: du-Form, auch im Hinweis zum MCP-Server aus M1.
- 7. K – Ein extern identifizierter DB-User (`OPS$JDOE`, `JDOE@CORP`) ist der OS-User: nicht geändert, „DB-User ja“ ist entschieden – **Frage an den Nutzer**.
- 8. K – Ein gefilterter `server_load` gruppiert ganz `V$SQL`: Die Werkzeugbeschreibung sagt es und bittet, ihn sparsam zu nutzen (keine Drosselung gebaut).
- Vorher schon da, in den Backlog: Ein Abbruch eines Agenten setzt die gemeinsame Agenten-Session zurück und trifft einen gleichzeitigen Aufruf eines anderen Agenten.

Zweiter Durchgang (derselbe Reviewer über `09c65d2a..75a11268`): Befunde 1, 2, 4–6 und 8 gedeckt, 7 bleibt Frage. Neu:
- A. M – Die Prüfung von `run_select` merkte sich auch „nicht lesbar“, je `AgentRows` – das überlebt ein Neuverbinden mit anderem DB-User, und ein Grant während der offenen Verbindung blieb unbemerkt. Behoben: Gemerkt wird nur „lesbar“, für Adresse und User; „nicht lesbar“ wird bei jedem Aufruf neu gefragt (ein Roundtrip je Prüf-View, `WHERE 1 = 0`). Test: erst nicht lesbar → läuft, dann Grant → abgelehnt, Neuverbinden als anderer User → wieder gefragt.
- B. K – `list_connections` meldete `runSelect: true`, wo die Prüfung schon abgelehnt hatte: meldet jetzt `false`, sobald das bekannt ist (ohne Roundtrip; `true` verspricht nichts, das sagt die Beschreibung des Felds).
- C. K – Gleichzeitige Aufrufe teilten die Prüfung samt Abbruch-Token des ersten: Jeder Aufruf prüft jetzt selbst (erledigt mit A).
- D. K – Die Sperre deckt nur die geprüften Views: Ein Nutzer mit `AUDIT_VIEWER` ohne Katalogrolle las `UNIFIED_AUDIT_TRAIL` (OS-User, Rechner, SQL samt Binds) – die View ist jetzt mitgeprüft (strengere Variante). Weiter offen, **Frage an den Nutzer:** `run_select` liest über `SYS_CONTEXT('USERENV', 'OS_USER' / 'HOST' / 'IP_ADDRESS')` OS-User, Rechner und IP der **eigenen** Session, ohne jedes Recht – gilt „nie OS-User/Rechner“ auch dafür? Eine Namensprüfung hält es nicht auf (dynamisches SQL); die strenge Antwort wäre `run_select` nur auf ausdrücklichen Wunsch.
- Nebenbei (Linux-Lauf): `AgentProposalDialogTests` klickte als einziger Komponententest mit `Click()` statt `await ClickAsync(…)` – unter Linux lief der Handler nach dem Assert. Umgestellt.

## Nachtrag: Antworten des Nutzers auf die Fragen aus M4 (2026-12-04)
- 3./A–D (`run_select` mit Rechten auf die V$-Views): „Nein, das sollte erlaubt sein. Wir können dafür nicht extra einen User anlegen.“ – Sperre samt Prüfung entfernt (`OracleCatalogProbes`, `ReadsSessionViewsAsync`, Meldung, Tests); `run_select` liest, was der DB-User lesen darf, auch V$-Views und Audit-Trail. Es bleibt: nie auf Prod, nie mit ausgeblendeten Spalten. Integrationstest liest jetzt `V$SESSION` mit `SELECT_CATALOG_ROLE`.
- 4. (Zahlen in `app_statements`): „Empfehlung passt.“ – bleiben unmaskiert.
- 7. (extern identifizierte DB-User): „Empfehlung passt.“ – maskiert: `AgentSession.DatabaseUser` gibt für `OPS$…`, Namen mit `@` (Kerberos) oder `\` (Windows-Konto) `(external user)` aus, für Sessions und das Parsing-Schema der Top-Statements. Der Schema-Filter von `server_load` sucht in dem, was der Agent sieht (`StatementFilter.AsAgentsSee`, vorher `ModuleWithoutHost`, `OracleServerLoadReader.ExternalUserSql`), sonst buchstabierte er den Namen. Erkennt nur das Standard-Präfix `OPS$`; ein Name im SQL-Text (`FROM OPS$JDOE.T`) bleibt stehen (Bezeichner, kein Literal). Über `run_select` sind diese Namen ohnehin lesbar (Antwort 3), die Maskierung wirkt also vor allem auf Prod und mit ausgeblendeten Spalten. Tests: `A_database_user_naming_an_os_account_comes_as_external`, `Sessions_and_statements_of_an_external_user_do_not_name_it` (Gegenprobe rot), Integrationstest `A_schema_filter_as_agents_see_it_does_not_find_an_external_users_name`.
- D. (`SYS_CONTEXT` der eigenen Session): „Ist das nicht das selbe wie 1? Würde sagen hinnehmen“ – hingenommen, nichts gebaut.

# Hilfe: Agenten (MCP)
Auftrag des Nutzers (2026-12-04): „Bau die Hilfe-Seite für den MCP“ – nach dem Vorschlag im Backlog (Thema im Hilfe-Dock, gegliedert nach Freigabe). Branch `wp/99-mcp-help`, gestapelt auf M4.

## Gebaut
- `HelpTopic.Agents`, `AgentHelp` (Komponente in `Components/Shell`), `ShellState.ShowAgentHelp`; Texte in `HelpText` (Englisch, Deutsch in Du-Form). Abschnitte: Einrichten (Link zu Einstellungen › Agenten), Freigabe je Verbindung samt ausgeblendeten Spalten, Nur Schema, Schema und Daten (Grenzen von `run_select`), Diagnose (`app_statements` mit eigenem Schalter), Im Fenster handeln, Was Agenten nie tun, Was Agenten gefragt haben (Link ins Dock „Agenten“). Unter jedem Abschnitt die Werkzeuge als Code.
- Links: im Dock „Agenten“ und unter Einstellungen › Agenten – dort nur mit verbundener Verbindung, der Link wechselt in den Explorer und öffnet die Hilfe: Das Dock gibt es nur neben den Tabs (`Shell.razor`), auf Seiten wie den Einstellungen nicht (im E2E gefunden: der erste Link öffnete nichts Sichtbares).
- `AgentHelpTests`: Die Hilfe nennt jedes Werkzeug des Servers genau einmal (gegen `AgentTools.All`; dafür kennt `FerretSharp.UI.Tests` jetzt `FerretSharp.Mcp`, `InternalsVisibleTo`) – ein neues Werkzeug ohne Platz in der Hilfe scheitert dort; die Links führen zu Einstellungen und Dock. Gegenprobe: ein Werkzeug aus der Liste genommen → rot.

## E2E (Testinstanz, eigener Container `ferret-e2e-help`, danach entfernt)
- Echte Klicks, Deutsch: Einstellungen › Agenten › „Hilfe zu Agenten“ → Explorer mit der Hilfe im Dock; „Anfragen der Agenten zeigen“ → Dock „Agenten“, dort „Hilfe zu Agenten“ → zurück zur Hilfe. Ohne Verbindung öffnete der erste Link nichts Sichtbares (siehe oben, behoben).
- Gefunden und behoben: Nach „Werkzeuge:“ fehlte das Leerzeichen (Razor schluckt Leerraum vor `@for`), ein Satz zu den App-Statements hatte kein Verb, im Englischen holperte „–,“.
- Englisch nach dem Fix angesehen. Log beider Läufe ohne Warnungen und Fehler.
- Nebenbei gesehen (vorher schon so): Das Hilfe-Dock bleibt über einen Neustart offen, das Thema fällt auf „SQL-Skripte“ zurück (`HelpTopic` wird nicht gespeichert).

## Entscheidungen des Nutzers (2026-12-04)
- „Hilfe auch ohne Verbindung erreichbar machen“ – gebaut, siehe unten.
- Kein Link im Verbindungsdialog: „Das passt erstmal so.“
- Aktion in der Befehlspalette: „In den Backlog passt.“ (`backlog.md`, bei WP-99 und „Hilfe in der App“).

## Nachtrag: Hilfe ohne Verbindung
- `Shell.razor`: Ist die Workarea nicht zu sehen (Seite wie Einstellungen oder Verbindungen, keine verbundene Verbindung), steht das Hilfe-Dock neben `main` statt neben den Tabs (`WorkareaShown`). Gilt für jedes Hilfe-Thema, also auch für SQL-Skripte und PL/SQL. Die anderen Docks brauchen die Tabs einer Verbindung und bleiben, wo sie waren. In der versteckten Workarea bleibt die Hilfe gemountet wie die anderen Docks (zwei Instanzen im DOM, eine sichtbar) – überholt durch das Review (Befund 8): die Workarea-Hilfe rendert nur noch, wenn die Workarea zu sehen ist.
- Der Link unter Einstellungen › Agenten öffnet nur noch die Hilfe (bleibt auf der Seite); „Anfragen der Agenten zeigen“ in der Hilfe nur mit verbundener Verbindung – er wechselt in den Explorer.
- CSS: `.settings-label` hat `min-width: 220px`, sonst wurde die Beschriftung neben einem langen Pfad schmal, sobald die Hilfe neben den Einstellungen steht.
- `AgentHelpTests`: mit Verbindung führen beide Links weiter, ohne bietet die Hilfe keinen Weg ins Dock „Agenten“.
- E2E (echte Klicks, eigener Container, danach entfernt): ohne Verbindung Hilfe neben Verbindungsliste und Einstellungen (Agenten, SQL-Skripte), Schließen; mit Verbindung Einstellungen › Agenten › Hilfe neben der Seite, „Anfragen der Agenten zeigen“ → Explorer mit Dock „Agenten“, dort „Hilfe zu Agenten“ → Hilfe neben den Tabs, Schließen. Log ohne Warnungen.
- Folge: Ein über den Neustart offenes Hilfe-Dock steht jetzt auch auf der Startseite (Thema wie bisher „SQL-Skripte“, `HelpTopic` wird nicht gespeichert). Überholt durch das Review (Befund 3, Variante a): Die Hilfe steht nur neben der Seite, auf der sie geöffnet wurde; die Startseite bleibt nach dem Neustart frei, und neben der Verbindungsliste gibt es keinen Einstieg mehr.

## Nachtrag: Code-Review (2026-12-04)
Review über das, was `wp/99-mcp-help` auf M4 setzt (Reviewer-Agent, Befunde gegen den Code geprüft). Entscheidung des Nutzers: „a, alle Punkte beheben“ (a = zu Befund 3 „nur dort, wo geöffnet“).
1. M – Die Hilfe versprach „schreiben nie“, eine Funktion mit autonomer Transaktion in `run_select` oder einem Skript schreibt aber: behoben, Agenten gehen nur über die Lesewege, „nie“ meint PL/SQL-Blöcke, Satz zu autonomen Transaktionen samt Empfehlung „für Prod ein User mit reinen SELECT-Rechten“.
2. M – Ausgeblendete Spalten: Feld und Muster nicht genannt, der View-Vorbehalt fehlte: behoben, wortgleich zum Verbindungsdialog.
3. M – Ein offenes Hilfe-Dock stand neben jeder Seite und nach dem Neustart neben der Startseite: behoben mit Variante a (`ShellState.HelpPage`, `HelpBesidePage`), Test `DockTests.The_help_stands_beside_a_page_only_where_it_was_opened`.
4. K – `app_statements` hängt an keiner Freigabe: behoben, Halbsatz in der Hilfe.
5. K – „Nur im Speicher“ und „nie ein Zeilenwert“ stimmten nicht (Logdatei, Zahlen im SQL): behoben, Text nennt die Logdatei und „SQL ohne Text-Literale“.
6. K – `explain_plan` auf der Explorer-Session, Skripte ohne Pflicht-Kopf, Einrichtung nur für Claude Code: behoben, Texte genauer.
7. K – Der Link zu den Anfragen der Agenten folgte dem Verbindungsstatus nicht: behoben, `AgentHelp` abonniert `Active.Changed`, Test `The_way_to_the_agents_calls_goes_when_the_connection_goes` (Gegenprobe rot).
8. K – Zwei Hilfe-Panels im DOM, das sichtbare außerhalb der `ErrorBoundary`: behoben, Workarea-Hilfe nur bei sichtbarer Workarea, Seiten-Variante mit eigener `ErrorBoundary`.
9. K – Gerade Anführungszeichen im Englischen: behoben.
10. K – Architektur und ADR 0052 beschrieben die Ausnahme nicht, ein State-Test lag bei den Komponententests: behoben, Nachtrag in beiden, Test nach `DockTests`.

Zweiter Durchgang (Fixes `d1898602..2a865b6c`): alle zehn gedeckt, fünf neue Befunde. Entscheidung des Nutzers: „Alle beheben“.
- A. M – Die eigenen Links der Hilfe (Einstellungen › Agenten, Skript-Ordner) ließen sie mit Variante a verschwinden, gerade als der Leser ihnen folgte: behoben, `ShellState.ShowSettingsFromHelp` nimmt die Hilfe mit; Fall in `DockTests`, `AgentHelpTests` prüft den Link (Gegenprobe: drei Tests rot).
- B. K – Doku nannte noch „neben der Verbindungsliste“, das Protokoll den alten Stand: behoben (Architektur, ADR 0052, dieses Protokoll, CHANGELOG/features: „oder auf die Seite, zu der einer ihrer Links führt“).
- C. K – Der Dock-Test prüfte einen unmöglichen Zustand und ließ die echten Pfade aus: behoben, Fälle für verlorene Verbindung, Rückkehr in den Explorer, Öffnen über die Leiste (deckt die Zuweisung in `SetDock`, Gegenprobe rot), bedingter Assert entfernt.
- D. K – Die `ErrorBoundary` der Seiten-Hilfe hielt einen Fehler über Themen- und Verbindungswechsel: behoben, `@key="(Shown, HelpTopic)"`.
- E. K – „Nie schreiben über FerretSharp“ las sich gegen den `run_select`-Absatz wie ein Widerspruch: behoben, „über den Schreibweg von FerretSharp“ mit Verweis auf `run_select`.

Vorher schon da: Der Gegenstand im Agenten-Protokoll verliert nur Text-Literale, `mcp.md` sagt „nie ein Zeilenwert“ – in den Backlog.
Frage aus M3 (`run_script` auf Prod nur aus dem persönlichen Ordner?), Antwort des Nutzers 2026-12-04: „Passt erstmal so, eventuell ändern wir das später.“ – bleibt bei allen Ordnern, Mittelweg im Backlog.
E2E (echte Klicks, eigener Container, danach entfernt): ohne Verbindung Hilfe neben den Einstellungen, „Zurück“ → weg; mit Verbindung Hilfe im Dock neben den Tabs, Serverlast ohne Hilfe, zurück → wieder im Dock; Neustart mit offenem Dock → Startseite frei, nach dem Verbinden im Dock; „Trennen“ neben den Einstellungen → Verbindungsliste ohne Hilfe. Log ohne Warnungen.
E2E nach dem zweiten Durchgang (frischer Container, danach entfernt): Skript-Hilfe im Explorer, „Ordner festlegen“ → Einstellungen › SQL-Skripte mit der Hilfe daneben, „Zurück“ → Hilfe im Dock neben den Tabs. Log ohne Warnungen. Gesehen: Danach steht die Hilfe auch neben den Einstellungen, wenn man sie über die Topbar öffnet (`HelpPage` bleibt die Seite, auf die der Link führte) – einfachste Variante gelassen; Entscheidung des Nutzers 2026-12-04: „Passt so, lass es wie es ist“.

## Nachtrag: CI rot nach 3.74.0 und Code-Review des Fixes (2026-12-04) → Release 3.74.1
`ServerLoadTests.A_lock_wait_names_its_blocker_and_an_idle_blocker_is_found` (M4) scheiterte in der Linux-CI auf `main` (Sperrhalter `SNAP_MAIN` statt `ORACLE`): Der Test nahm die erste wartende Session aus `V$SESSION`, die eines parallel laufenden Snapshot-Tests. Fix auf `fix/lock-wait-test`: Halter und Wartender über ihre SID (`SidAsync`), Regelzeile in `tests.md`. Review (Reviewer-Agent, Befunde gegen den Code geprüft), Entscheidung des Nutzers: „Alle, inkl. Hänger“.
1. K – Der Schwester-Test `A_waiting_session_is_listed_with_its_wait_…` nahm ebenso die erste Session mit einem Timer-Wait (andere Tests schlafen parallel per `DBMS_SESSION.SLEEP`): behoben, SID der eigenen Session, `Single` statt `First`.
2. K – `global::System.Globalization.CultureInfo` statt des vorhandenen `using`: behoben.
3. K (vorher schon da, Verdacht) – Hänger beim Entsorgen der wartenden Verbindung vor dem Rollback: nicht nachgestellt (Probe: Entsorgen bei gehaltener Sperre sofort fertig), nichts geändert.

Zweiter Durchgang: beide Fixes gedeckt, ein neuer Befund – 4. K, `SidAsync` stand zwischen den Tests statt bei den Hilfsmethoden: behoben (Entscheidung des Nutzers „Ja, beides“). Lokale Läufe scheiterten dabei zeitweise mit ORA-50201 beim Verbindungsaufbau – nicht dieser Fix, in den Backlog („Tests und Werkzeuge“).
