# FerretSharp – Oracle explorer for .NET developers

> Projektanweisungen für Claude Code. Arbeitssprache mit dem Nutzer: **Deutsch**. Code, Kommentare und Commit-Messages: **Englisch**.
> Release-Stand und Historie: die Tags `vX.Y.Z` und `CHANGELOG.md`.

## Wo steht was

Diese Datei lädt in jede Session und enthält nur, was immer gilt. Die Fallen eines Bereichs stehen in `.claude/rules/` und laden, sobald eine passende Datei gelesen oder bearbeitet wird (`paths` im Kopf jeder Regel). Neue Fallen dort eintragen, wo sie gebraucht werden; eine neue Regel nur mit gültigem `paths`-Kopf (ohne lädt sie immer).

| Datei | Lesen … |
|---|---|
| `docs/architecture.md` – Domänenmodell, Query-Regeln, Änderungen, UI-Konzept, Shortcuts | vor Änderungen am jeweiligen Bereich |
| `docs/work-packages/` – je Paket eine Datei: erst Planung, dann Protokoll, mit den Entscheidungen des Nutzers; `README.md` ist der Index | bevor ein Bereich angefasst wird: Klassennamen im ganzen Ordner suchen (nur Dateinamen ausgeben) oder das Thema im Index, dann nur die passende Datei lesen |
| `docs/roadmap.md` (Übersicht der geplanten Pakete, kleine Themen, Labels, UX-Fragen), `docs/backlog.md` (Ideen: Einstieg, je Bereich eine Datei unter `docs/backlog/`) | beim Start eines Pakets; neue Ideen in die Backlog-Datei ihres Bereichs |
| `docs/release.md` – CI, Versionierung, Velopack | vor Änderungen an CI/Version und vor jedem Release |
| `docs/e2e-testing.md`, `docs/localization.md`, `docs/audit-templates.md`, `docs/sql-scripts.md` | vor E2E-Läufen, neuen Texten, Änderungen an `Core/Audit` bzw. `Core/Scripts` |
| `docs/reviews/` – Gesamt- und Tiefen-Reviews mit Befundnummern und Entscheidungen | wenn ein Kommentar oder Protokoll einen Befund nennt; vor einem neuen Review |
| `docs/decisions/` – ADRs | bei Stack- oder Architekturänderungen |

## 1. Ziel

Ein eigener **Oracle**-Editor, stärker auf den eigenen Arbeitsablauf zugeschnitten als DBeaver: Workspaces je Verbindung (eigene Connection und Transaktion), FK-Navigation, zusammenbaubare Filter, Sandbox-Editing (Commit/Rollback explizit, Prod markiert und standardmäßig read-only) und die Brücke zum eigenen EF-Core-Projekt (Namen, Enums, Navigations, LINQ-Konsole, Code-Generierung). Funktionen im Überblick: `README.md`, vollständig: `docs/features.md`.

Der Nutzer ist erfahrener .NET-Entwickler (Visual Studio, Blazor, SignalR). Erklärungen auf Senior-Niveau, keine Grundlagen. Versionen v1–v4 und alle Pakete: `docs/work-packages/README.md`.

## 2. Invarianten

„Prod“ meint in dieser Datei, in Regeln und Doku jede Umgebung mit Haken „Produktion“ (WP-103, ADR 0060); gefragt wird nur `ConnectionProfile.IsProduction`, nie `Kind == ConnectionKind.Prod`.

**Lesen und Schreiben sind getrennt (ADR 0006):**
- Leseweg: `OracleSession.ExecuteReaderAsync` lehnt alles außer reinen Abfragen ab (`IsReadOnlyStatement`: nach Leerraum/Kommentaren `SELECT`/`WITH`, kein `FOR UPDATE`, nur ein Statement) – eine Stolperfalle gegen Programmierfehler, kein SQL-Parser.
- Schreibweg: `OracleSession.ExecuteNonQueryAsync` ist `internal`, nimmt nur ein einzelnes INSERT/UPDATE/DELETE/MERGE (`IsWriteStatement`, nie DDL) und nur in einer offenen Transaktion. Transaktionssteuerung (Begin, Savepoint, Commit, Rollback) nur an `OracleSession`.
- Schemaweg (WP-22, ADR 0019): `OracleSession.ExecuteDdlAsync` ist `internal`, nimmt nur ein einzelnes DDL-Statement (`IsDdlStatement`: nichts, was Zeilen unwiderruflich entfernt – `TRUNCATE` und alles, was wirkt wie es, Liste in `ddl.md` –, keine Binds, kein PL/SQL außer Triggern auf Tabellen/Views, ADR 0021) und nur **ohne** offene Transaktion, also nie in einer gesperrten Session. Den Rollback vorher macht die UI nach Bestätigung.
- PL/SQL-Weg (WP-94, ADR 0053): `OracleSession.ExecutePlSqlAsync` ist `internal`, nimmt nur einen anonymen Block oder `CALL` und nur **in** einer offenen, nicht gesperrten Schreibtransaktion; Schutznetze und Lücke: `oracle-transactions.md`.
- Agenten (WP-99, ADR 0058): Der MCP-Server liest nur über die bestehenden Lesewege – kein eigener Weg zur Datenbank (`ReadOnlyTests`, `.claude/rules/mcp.md`).
- `ReadOnlyTests` halten das fest (Interfaces ohne Schreib-/Transaktionsmethoden, Schreib-, Schema- und PL/SQL-Weg `internal`, alle SELECT/WITH-Texte passieren die Lesesperre). **Die Lesesperre nie aufweichen** – ein neuer Weg bekommt eine eigene enge Methode, ein ADR und Tests.
- Keine Garantie auf Datenbankseite (ODP.NET committet ohne Transaktion sofort; `SET TRANSACTION READ ONLY` hält weder DDL noch `PRAGMA AUTONOMOUS_TRANSACTION` auf) → Empfehlung an den Nutzer: für Prod einen User mit reinen SELECT-Grants.
- Auf Prod enthält das Log weder Bind-Werte noch Text-Literale, Kommentare oder gequotete Namen, die für einen Wert stehen, der SQL-Verlauf keine Bind-Werte (Literale bleiben); Passwörter nirgends, auch nicht im Fehlerdialog (`SqlRedaction`). Die Workspace-Dateien halten den Arbeitsstand samt Werten (Entscheidungen des Nutzers, `docs/architecture.md` 1.2).

**C#-Modell als eigene Schicht:**
- Schema-Records bleiben reine DB-Sicht. Entity-/Property-Namen, CLR-Typen, Enum-Mappings kommen über die nach (Owner, Tabelle, Spalte) adressierte **Annotation-Schicht** (`ClrModelMapping`) – nicht durch Aufbohren von `TableDetails`/`ColumnInfo`.
- Anzeige und Eingabe von Zellwerten sowie Spaltenbeschriftungen laufen über die Präsentationsschicht (`TablePresentation`, in der UI `PresentationService`).
- FK-Quellen sind ein Enum (`Declared`, `Convention`, `ClrModel`), kein `bool IsVirtual`; manuelle Beziehungen gibt es nicht (Entscheidung des Nutzers, WP-87, ADR 0068).
- Das Filtermodell (Spalte, Operator, Werte) bleibt so einfach, dass es sich 1:1 in einen LINQ-`Where`-Ausdruck übersetzen lässt.

**Versionierung:** SemVer, `CHANGELOG.md` pflegen, Tag `vX.Y.Z` je Release – der Push des Tags veröffentlicht das Release, also erst taggen, wenn der CHANGELOG-Abschnitt steht (`docs/release.md`). Features späterer Pakete nicht vorziehen, sondern im Backlog notieren.

## 3. Stack (entschieden – Änderungen nur per ADR in `docs/decisions/`)

| Bereich | Entscheidung | Hinweise |
|---|---|---|
| Runtime | **.NET 10 (LTS)**, C# 14 | SDK per `global.json` (`rollForward: latestFeature`). |
| Solution | **`FerretSharp.slnx`**, Central Package Management (`Directory.Packages.props`) | Repo-lokales `nuget.config` (nur nuget.org; Source Mapping: `build-release.md`). |
| UI | **Blazor Hybrid**: WPF-Host mit `BlazorWebView` aus dem Fork **`Scarlet.AspNetCore.Components.WebView.Wpf`** (HWND-basiertes WebView2, ADR 0054), Komponenten in einer Razor Class Library (ADR 0004) | App-TFM `net10.0-windows`; Airspace und Heben des Forks: `app-host.md`. |
| Theme, UI-Zustand | eigenes CSS mit Design-Tokens (`ferretsharp.css`); Komponenten + schlanke State-/Service-Klassen | **Nicht verwenden:** WPF-UI, AvalonDock, CommunityToolkit.Mvvm, AvalonEdit, CSS-Frameworks, MVVM- oder Docking-Frameworks. |
| JS-Interop | ein ES-Modul pro Thema in `wwwroot/js` | JS bleibt dünn. **Keine Geschäftslogik in JS.** Einzige Ausnahme: SQL formatieren mit **sql-formatter 15.10.1**, nur einzelne Statements, Gerüst und Prüfung in C# (ADR 0070). |
| Hosting, Logging | `Microsoft.Extensions.Hosting`; **Serilog** (Datei unter `%APPDATA%\FerretSharp\logs`) | Die BlazorWebView nutzt den Service Provider des Hosts. |
| Grid, Editor | **AG Grid Community 36.2.0** (Infinite Row Model), **Monaco 0.57** (ADR 0011), beide lokal | Keine AG-Grid-Enterprise-Features. |
| Icons | **Lucide 1.55** als Pfade in `Icons.cs` (ADR 0035) | Kein Paket, keine Icon-Schrift; neue Icons aus derselben Version. |
| Excel-Export | **SpreadCheetah** (ADR 0028), nur in `Core/Data/XlsxExport` | Text bleibt Text, nie Formeln. |
| App-Mitschnitt | **EventPipe** + `TraceEvent`, nur in `FerretSharp.AppTrace` (ADR 0023) | Nie Connection-String oder Parameter (`EfEvents`). |
| Agenten (MCP) | **`ModelContextProtocol.Core`** 2.4, nur in `FerretSharp.Mcp` (ADR 0058) | Nur lesend, Freigabe je Verbindung; Pipe und Relais: `mcp.md`. |
| C#-Quelltext | **Roslyn**: `Microsoft.CodeAnalysis.CSharp` 5.13 im Core nur für Syntax (ADR 0050), 4.11 im ModelHost (Scripting, .NET 8) | Versionen getrennt halten (`code-edit.md`). |
| Oracle | `Oracle.ManagedDataAccess.Core` (23.x), Ziel **19c+** (12.2 sollte gehen) | Rein managed, async mit `CancellationToken`. `OFFSET/FETCH` ab 12c, kein ROWNUM-Fallback. |
| Tests | **xUnit v3** auf **Microsoft Testing Platform** + NSubstitute; **Testcontainers.Oracle**; **bUnit** für Komponenten (ADR 0055) | Kein VSTest; Regeln: `tests*.md`, `ui-component-tests.md`. |
| Persistenz | JSON (`System.Text.Json`): schreiben über `AtomicJsonFile`, lesen über `VersionedJsonFile` | Regel je Datei: `docs/architecture.md` 1.7. Polymorphie über `[JsonPolymorphic]`; keine `object`-Properties (werden zu `JsonElement`). |
| Texte, Secrets | typisierte resx, Englisch (Standard) und Deutsch (ADR 0017); Windows Credential Manager | Credential Manager nur im **App**-Projekt, Core kennt `ISecretStore`. Passwörter nie im JSON. |
| CI, Distribution | GitHub Actions; **Velopack** (ADR 0024) | `docs/release.md`. |

**Nicht** verwenden: Entity Framework für den generischen Zugriff (kennt das Schema nur über einen DbContext).

## 4. Solution-Struktur

```
src/FerretSharp.Core/       net10.0 – reine Logik, KEIN WPF, KEINE Windows-only-APIs, baut unter Linux
  Oracle/ Query/ (SqlEditor/, Search/) Schema/ Data/ Connections/ (Transfer/) Workspaces/ Settings/ IO/ Resources/ Ddl/
  Agent/ Design/ Compare/ Audit/ Display/ Forms/ AppTrace/ Links/ Relations/ ServerLoad/ Scripts/ Quality/ ClrModel/ (Host/ CodeGen/ Usage/ CodeEdit/ Report/) – Unterordner ohne eigenen Namespace
src/FerretSharp.UI/         net10.0 Razor Class Library, plattformneutral: Shell.razor, Resources/, Components/ (Ordner =
                            Namespace), State/ (Namespace `UI.State`), wwwroot/ (css, js als ES-Module, lib/)
src/FerretSharp.ModelHost/  Hilfsprozess im Kontext des C#-Projekts des Nutzers (.NET 8, ADR 0009)
src/FerretSharp.AppTrace/   an eine laufende App anhängen (EventPipe, ADR 0023), plattformneutral
src/FerretSharp.Mcp/        MCP-Server für Agenten (WP-99, ADR 0058): Werkzeuge und Protokoll, plattformneutral; Pipe im App-Host
src/FerretSharp.App/        net10.0-windows – schlanker WPF-Host (Generic Host, Serilog, Host-Dienste)
tests/                      Core.Tests, UI.Tests (ohne DB), Integration.Tests (Testcontainers), js/ (node:test), Stand-ins
                            FakeModelHost, FakeEfApp, FakeEfModel; Shared/
samples/                    Beispiel-Solution zur Beispiel-DB: Modell, Services, App zum Anhängen, Tests (WP-123)
pages/                      GitHub Pages: Landingpage Englisch/Deutsch und Weiterleitungsseite für Links (ADR 0026)
tools/                      icon/ (Icon generiert, nicht von Hand), sample-db/, coverage/, e2e/ (Testinstanz, verknüpftes Projekt, echte Klicks), linux/,
                            large-model/ (erzeugt ein Modell mit 425 Entities)
```

Regeln:
- `FerretSharp.Core` und `FerretSharp.UI` dürfen **kein** `System.Windows` und keine Windows-only-APIs referenzieren (CA1416). Was nur der Host kann (Credential Manager, native Datei-Dialoge, Fenster, Updates), definiert UI/Core als Interface; die Implementierung liegt in `FerretSharp.App`.
- Alles Oracle-Spezifische liegt hinter Interfaces (`ISchemaReader`, `IDataAccess`, `IDataEditor`), damit Unit-Tests mit Mocks laufen.
- SQL-Strings entstehen ausschließlich in `Core/Query/` und `Core/Oracle/`, DDL-Text nur in `Core/Ddl/` (`OracleDdl`; Vergleich, Designer und Audit bauen darauf, nur der Trigger-Text einer Audit-Vorlage kommt vom Nutzer). Komponenten in `FerretSharp.UI` enthalten kein SQL (Ausnahme: Anzeige eines erzeugten Statements).
- `QueryBuilder` kennt den Oracle-Treiber nicht: Er liefert eigene `QueryParameter`, das Mapping auf `OracleParameter` passiert in `Core/Oracle`.

## 5. Kernbegriffe (Details: `docs/architecture.md` 1.x)

Verbindung (`ConnectionProfile`, je offene ein `ConnectionScope`), Workspace (eigene Session und Transaktion, Tabs als `TabState`), Query (Binds, gequotete Namen, Sortierung PK → ROWID) und Änderungen (Pending → Flushed → Committed, Undo-Stapel ADR 0018, DDL außerhalb jeder Transaktion ADR 0019) sind dort beschrieben.

## 6. Arbeitsweise

- **Pakete:** eigener Branch `wp/NN-kurzname` (kleinere Themen `feat/…`, `fix/…`; reine Doku-Commits direkt auf `main`, ohne Branch und PR, vorher `DocsTests` laufen lassen: `dotnet test --project tests/FerretSharp.Core.Tests -- --filter-class FerretSharp.Core.Tests.DocsTests`); neue Arbeit immer von `main` abzweigen. Welches Paket als Nächstes kommt, entscheidet der Nutzer jeweils selbst – keine Reihenfolge planen, nur Abhängigkeiten festhalten („braucht WP-NN“). Vor dem Start den Plan nennen, dann umsetzen. Ein Paket zu Ende bringen, bevor andere Themen angefasst werden; Ideen unterwegs in den Backlog (`docs/backlog/`, Datei des Bereichs). Ist unklar, **welches** Element eine Bitte meint, vor dem Bauen einmal kurz nachfragen; ist nur unklar, **wie** es aussehen oder sich verhalten soll, die einfachste Variante bauen und als Frage in der Zusammenfassung bzw. in `docs/roadmap.md` notieren, nicht blockieren.
- **Entschieden ist nur, was der Nutzer entschieden hat.** Regeln, Verbote und Festlegungen, die Claude selbst vorschlägt, stehen in Doku, Regeln und ADRs als „Vorschlag (nicht bestätigt)“, bis der Nutzer zustimmt – sonst hält die nächste Session sie für gesetzt.
- **Fertig heißt:** `dotnet build -warnaserror` und `dotnet test` grün, jeder sichtbare Text in Englisch und Deutsch, eine sichtbare Funktion in `docs/features.md` (Englisch, wie das README; eine große zusätzlich als Stichwort in „What's inside“ im README – Entscheidung des Nutzers 2026-11-20), ADR bei nicht-trivialen Entscheidungen, Protokoll in `docs/work-packages/` (eigene Datei, Zeile im Index), Eintrag im `CHANGELOG.md`. Danach eine kurze Zusammenfassung auf Deutsch (was gebaut, was offen, was zu testen).
- **Commits** klein und thematisch, Conventional Commits (`feat:`, `fix:`, `test:`, `docs:`, `refactor:`).
- **PR-Titel und -Beschreibung** auf Englisch, auch wenn das Gespräch Deutsch ist. Titel im Conventional-Commit-Format, ein Paket in Klammern am Ende: `feat: in-app help on SQL scripts (WP-89)`, `fix: …`, Release `chore: release X.Y.Z`.
- **Core zuerst mit Tests, dann UI.** Unit-Tests laufen ohne DB (Mocks). Alles, was eine echte DB braucht, gehört in `FerretSharp.Integration.Tests` und muss sich ohne Docker sauber überspringen.
- **Ordner rekursiv löschen nur über `SafeDelete.DirectoryBelow(root, path)`** (nur strikt unter einer festen Wurzel), in Tests über `TestFolder`. Nie einen Pfad aus Einstellungen, Umgebung oder Eingaben ungeprüft löschen, keine `Remove-Item -Recurse`/`rm -r`/`RemoveDir` in Skripten (`SafeDeleteTests` sucht danach).
- **UI end-to-end prüfen, ohne echte Nutzerdaten anzufassen** (Ablauf und weitere Regeln: `docs/e2e-testing.md`): App nur mit `--data-dir=<scratch>`, eigene Test-DB-Container per Name. Der Container `ferret-sample` auf Port 1522 ist die Beispiel-DB des Nutzers – **nicht anfassen** (`New-SampleDb.ps1` nie ohne `-Name`). Mausinteraktionen mit echter Windows-Eingabe prüfen, nicht nur per CDP.

## 7. Kontext des Nutzers

- DB über Kunden-VPN (Roundtrips teuer, Verbindungen werden still), im Alltag 12+ Verbindungen.
- Eigenes .NET-Projekt mit EF Core 8, DB-first von Hand, Beziehungen ohne FK-Constraint häufig, 425 Entities – Details: `.claude/rules/clr-model.md`.
