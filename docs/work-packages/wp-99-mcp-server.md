# WP-99 FerretSharp als MCP-Server (Meilenstein M1: Host und Metadaten)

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
