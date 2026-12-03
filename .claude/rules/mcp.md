---
paths:
  - "src/FerretSharp.Mcp/**"
  - "src/FerretSharp.Core/Agent/**"
  - "src/FerretSharp.App/Services/McpPipe.cs"
  - "src/FerretSharp.UI/State/Connections/AgentConnections.cs"
  - "src/FerretSharp.UI/Components/Pages/AgentSettings.razor"
  - "src/FerretSharp.UI/Components/Shell/Agent*.razor"
  - "tests/FerretSharp.Core.Tests/Agent/**"
---

# Agenten über MCP (WP-99, ADR 0058)

Ein Agent ist **fremde Eingabe** wie ein Link (`links.md`), und alles, was er liest, geht an den Anbieter seines Modells. Deshalb:

- **Kein eigener Weg zur Datenbank.** Werkzeuge lesen, was die Scopes geladen haben (`IAgentConnections`), und das Data-Dictionary über `ISchemaReader`; Zeilen erst ab M2 über die bestehenden Lesewege (`ExecuteReaderAsync`, `QueryBuilder`), nie Schreib-, Schema- oder PL/SQL-Weg. `ReadOnlyTests.The_agent_tools_hold_nothing_that_reads_rows_or_writes` schlägt an, sobald `FerretSharp.Mcp` oder `Core.Agent` einen Typ hält, nimmt oder liefert, der Zeilen liest oder schreibt – ein Werkzeug für Daten (M2) erweitert die Liste dort bewusst, mit eigener Freigabestufe.
- **Was ein Werkzeug darf, entscheidet `AgentToolbox` (Core, getestet), nicht das Protokoll.** Verbindungen nur über `Resolve`: nur offene mit `AgentAccess != Off`; eine nicht freigegebene bekommt **wortgleich** die Meldung einer unbekannten (`AgentToolboxTests` vergleicht beide). Meldungen an den Agenten auf Englisch, ohne Pfade, Passwörter oder Connection-Strings.
- **Jede Liste und jeder Text hat eine Grenze** (Konstanten in `AgentToolbox`), jeder Aufruf die Zeitgrenze von `FerretMcpServer.CallTimeout`. Ein neues Werkzeug bekommt beides und einen Fall in `FerretMcpServerTests.ExpectedTools`.
- **Werkzeuge stehen ausgeschrieben in `AgentTools`** (Name, Beschreibung, JSON-Schema): keine Attribute/Reflection des SDK, damit die Beschreibung – Teil der Sicherheitsgrenze – im Diff steht. Argumente nur über `ToolArgs` (falscher Typ → `AgentException`, kommt als Werkzeugfehler zurück).
- **Protokoll:** `AgentCallLog` hält Werkzeug, Verbindung, Gegenstand (Objektname oder Suchtext, **nie ein Zeilenwert**), Dauer und Fehler nur im Speicher; die Logdatei nur Werkzeug, Verbindung, Ergebnis und Dauer. Ein Werkzeug ab M2 setzt als Gegenstand nie Filterwerte oder SQL mit Literalen von Prod.
- **Pipe** (`McpPipe`): `CurrentUserOnly` auf beiden Seiten, Name je Datenordner (`LinkPipe.HashOf`), nur solange `AppSettings.AgentServer` an ist; Ausschalten beendet die Sitzungen. `--mcp` wird in `Program.Main` vor der Einzelinstanz-Sperre ausgewertet und öffnet kein Fenster. Kein HTTP/Port ohne neues ADR.
- **Freigabe:** `ConnectionProfile.AgentAccess`, Standard aus; Import (`ConnectionImportPlan`) und Duplikat (`ConnectionForm.Duplicate`) setzen sie nie – sie gilt nur auf diesem Rechner.
- Im E2E den Server nur in der Scratch-Instanz einschalten (`--data-dir`) und das Relais mit demselben `--data-dir` starten; nie `claude mcp add` für den Nutzer ausführen – das schreibt in seine Claude-Konfiguration.
