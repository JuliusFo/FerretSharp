# Arbeitspakete – Index

Was in den Paketen gebaut und entschieden wurde, mit Nachträgen, Fallen und E2E-Erkenntnissen: je Paket eine Datei (bis 3.31.1 eine gemeinsame `docs/work-packages.md`, im Gesamt-Review 3.31.0 aufgeteilt). Vor Änderungen an einem Bereich das Paket lesen, das ihn gebaut hat. Den Weg vom Code zum Paket findet eine Suche nach dem Klassennamen über alle Protokolle (`docs/work-packages/*.md`); die Übersicht unten nennt je Paket nur Thema und wichtigste Stellen. Geplante Pakete liegen auch hier (Überschrift mit „(geplant)“), aufgelistet in `docs/roadmap.md` und erst nach dem Bauen in der Übersicht unten; übergreifende Fallen: `.claude/rules/`, `docs/e2e-testing.md`. Begründungen der Entscheidungen: `docs/decisions/`.

„Abschnitt N“ in älteren Protokollen meint die `CLAUDE.md` zum Zeitpunkt des Pakets (bis 3.14.0: 5 Domänenmodell und 7 UI-Konzept → `docs/architecture.md`, 6 Oracle-Fallstricke → `.claude/rules/oracle.md` (bis 3.31.1 `src/FerretSharp.Core/CLAUDE.md`), 11 Arbeitsweise → `CLAUDE.md` bzw. `docs/e2e-testing.md`). „Oben“/„unten“ in einem Protokoll meint die frühere gemeinsame Datei; Pakete werden über ihre Nummer genannt.

## Versionen

| Version | Inhalt | Pakete |
|---|---|---|
| **v1 – Read-only Browser** (bis 1.7) | Connections, Schema, Grid, Filter, Workspaces, FK-Navigation, Export | WP-01 … WP-07 |
| **v2 – Sandbox-Editing** (1.8–2.0) | Transaktionsmodell, Editieren, Commit/Rollback, Lock-Handling, Prod-Freischaltung | WP-08 … WP-10 |
| **v3 – .NET-Integration** (2.1–3.0) | DbContext-Modell, Schema-Anreicherung, LINQ-Konsole, Explain-Plan, Code-Generierung | WP-11 … WP-15 |
| **v4 – Komfort & SQL** (3.x) | Alles seit dem SQL-Editor: Skripte, Schema-Vergleich, Tabellen-Designer, Audit, Diagramme, Import, Code-Verwendung, Serverlast, Agenten (MCP), mehrere Fenster | WP-16 … WP-124 |
| **Stabilisierung** | Fehlerbehebung und Struktur nach Reviews (a = Fehler, Patch-Release; b = Struktur; R7 bis R38 beides in einem Release) | R1 … R38 |

- v4: Pakete aus dem Backlog, nach v3 mit dem Nutzer ausgewählt (2026-10-05). Versionen: Minor-Releases 3.x (nichts Inkompatibles).

## Übersicht

Reihenfolge wie die Releases. Kleinere Releases ohne eigenes Paket (Fixes, Komfort) stehen nur im `CHANGELOG.md`.

| Paket | Inhalt | Bereiche | Release | ADR |
|---|---|---|---|---|
| [WP-01](v1.md) | Solution-Gerüst, Host, Theme, Testprojekte | `App` (Host, Serilog), `ferretsharp.css` | – | 0001–0004 |
| [WP-02](v1.md) | Connections, Credential Manager, `OracleSession` | Core/Connections, Oracle/`OracleSession`, App/`ISecretStore` | – | – |
| [WP-03](v1.md) | Schema-Cache, Explorer, Buchstabenleiste | Core/Schema (`SchemaCache`), Oracle/`OracleSchemaReader`, UI `Explorer` | – | – |
| [WP-04/04b](v1.md) | Grid (AG Grid), Paging, Filter, `QueryBuilder`; Views & Synonyme | Core/Query (`QueryBuilder`, `FilterRules`, seit R5b `ValueInput`), Oracle/`OracleDataAccess`, UI `FerretGrid`/`grid.js` | – | – |
| [WP-05](v1.md) | Workspaces (eigene Session je Workspace, Persistenz) | Core/Workspaces (`WorkspaceManager`, `WorkspaceStore`), UI `WorkspaceBar` | – | 0005 |
| [WP-06](v1.md) | FK-Navigation (deklarierte FKs, neuer Tab je Sprung) | Core/Query (`FkNavigation`), UI Kontextmenü | – | – |
| [WP-07](v1.md) | Export, Fehlerdialoge, Verbindungsabbruch | Core/Data (`DelimitedExport`), Query/`InsertExport`, `DatabaseException.IsConnectionLost`, UI Banner | 1.0.0 | – |
| [WP-08](wp-08-transactions.md) | Transaktionsmodell, Read-only-Snapshots | Oracle/`OracleSession` (Transaktionen), Core/Connections | 1.8.0 | 0006 |
| [WP-09](wp-09-editing.md) | Editieren, `ChangeTracker`, Sperrkonflikte | Core/Data (`ChangeTracker`), Oracle/`OracleDataEditor`, Query/`DmlBuilder`, UI Grid | 1.9.0 | 0007 |
| [WP-10](wp-10-unlock-lobs.md) | Prod-Freischaltung je Workspace, LOB-Editor | Core/Data (`LobContent`), UI `WorkspaceBadge`, LOB-Dialog | 2.0.0 | 0008 |
| [WP-11](wp-11-clr-model.md) | C#-Projekt verknüpfen, ModelHost (Hilfsprozess) | Core/ClrModel (`ClrModelManager`), `ModelHost` | 2.1.0 | 0009 |
| [WP-12](wp-12-model-enrichment.md) | C#-Namen, Enum-Werte, Navigations als FK-Quelle | Core/ClrModel (`ClrModelMapping`, `TablePresentation`), UI `PresentationService` | 2.2.0 | 0010 |
| [WP-13](wp-13-linq-console.md) | LINQ-Konsole (SQL abfangen, FerretSharp führt aus) | Core/ClrModel (`LinqConsoleHost`, `LinqConsoleService`), `ModelHost`, Monaco | 2.3.0 | 0011 |
| [WP-14](wp-14-explain-plan.md) | Explain-Plan (geschätzt/tatsächlich) | Oracle (Plan, `V$SQL`), Core/Schema, UI Plan-Ansicht | 2.4.0 | 0012 |
| [WP-15](wp-15-code-generation.md) | Code-Generierung (LINQ, Initializer, HasData) | Core/ClrModel (`CSharpCode`) | 3.0.0 | 0013 |
| [WP-16](wp-16-model-cache.md) | Modell-Cache | Core/ClrModel | 3.1.0 | – |
| [WP-17](wp-17-sql-editor.md) | Freier SQL-Editor | Core/Query (`SqlScript`, Tokenizer), Oracle (Leseweg), UI `SqlView`, `SqlResultGrid` | 3.2.0 | 0014 |
| [WP-18](wp-18-sql-script.md) | Skript ausführen, Verbindung löschen; Tabs umbenennen | Core/Query (`SqlSplitter`), UI SQL-Editor | 3.3.0–3.4.0 | – |
| [WP-19](wp-19-linq-completion.md) | LINQ-Autovervollständigung | Core/ClrModel, `ModelHost` (Roslyn) | 3.5.0 | 0015 |
| [R1](r1-stabilization.md) | Stabilisierung nach Code-Review, gemeinsamer Undo-Stapel | Core/Data (`WriteLog`), Oracle, ClrModel, UI | 3.6.0 | – |
| [R2](r2-structure.md) | Struktur-Refactoring (DB-Aufrufe, Dialoge, Shell, Session, Grid-Brücke) | UI (`RunDbAsync`, `ModalFrame`, `WorkspaceLifecycle`, `GridBridge`), Oracle/`OracleSession` | 3.6.1 | – |
| [WP-20](wp-20-schema-compare.md) | Schema-Vergleich: N Schemas als Matrix, gespeicherte Vergleiche, DDL-Vorschlag | Core/Compare (`SchemaComparison`, `DdlWriter`), Oracle/`OracleSchemaReader.Snapshot` | 3.7.0 | – |
| [WP-24](wp-24-open-connections.md) | Mehrere offene Verbindungen, eine sichtbar | UI State (`ConnectionHub`, `ConnectionScope`, `ConnectionScopeView`) | 3.8.0 | – |
| [Klein](small-multi-row-fk-jump.md) | FK-Sprung mit mehreren markierten Zeilen (`in`-Filter) | Core/Query (`FkNavigation`) | 3.9.0 | – |
| [WP-27](wp-27-model-type-check.md) | Abgleich C#-Modell ↔ DB: Typ, NULL, Länge, Stellen | Core/ClrModel, `ModelHost` | 3.10.0 | – |
| [WP-21](wp-21-form-view.md) | Formular einer Zeile, Vergleich markierter Zeilen | Core/Forms (`RowForm`, `RowComparison`), UI `RowFormPanel`, `FormCursor` | 3.11.0 | – |
| [R3a](r3a-fixes.md) | Fehler nach dem Review 3.14.0 | UI State, Oracle, Compare; `tests/FerretSharp.UI.Tests` | 3.14.1 | – |
| [R3b](r3b-structure.md) | Struktur nach dem Review 3.14.0 | Oracle (`OracleSchemaReader.*`, `SessionGate`, `OracleReading`), Schema/`OracleTypes`, UI (`FerretComponent`, `ExportActions`) | 3.15.0 | – |
| [WP-25](wp-25-shortcuts.md) | Tastenkürzel einstellbar | Core/Settings (`ShortcutMap`, `KeyChord`), UI `ShortcutService`, `shortcuts.js` | 3.16.0 | – |
| [WP-28](wp-28-plsql.md) | PL/SQL ansehen: Quelltext, Parameter, Fehler, Abhängigkeiten, Quelltextsuche | Core/Schema (`PlSqlObjects.cs`), Oracle, UI `PlSqlTabView`, Monaco nur lesend | 3.17.0 | (0011) |
| PR #3 | Schattenkopie der Build-Ausgabe für den ModelHost, Modell und LINQ-Konsole nach einem Build neu laden, Hänger-Diagnose als Einstellung (Beitrag von Phillip Ulbricht) | Core/ClrModel (`BuildOutputShadow`, `BuildOutputWatcher`), App/`UiStallMonitor` | 3.18.0 | 0016 |
| [WP-29](wp-29-english-ui.md) | Oberfläche auf Englisch und Deutsch (typisierte resx, `--lang`) | `Resources/` aller Projekte, `docs/localization.md` | 3.19.0 | 0017 |
| [WP-30](wp-30-change-overview.md) | Offene Änderungen, Undo bis zu einer Aktion, Redo (Issue #7) | Core/Data (`WriteLog`, Bearbeitungsverlauf), UI State, Änderungsübersicht | 3.20.0 | 0018 |
| [WP-22](wp-22-ddl.md) | DDL im SQL-Editor über den Schemaweg (Issue #9) | Oracle (`ExecuteDdlAsync`, `StatementGuard`), Query/`SqlClassifier`, UI `WorkspaceLifecycle.Schema` | 3.21.0 | 0019 |
| [WP-23](wp-23-table-designer.md) | Tabellen-Designer: Indizes, Spalten, Constraints, neue Tabelle, Entity aus Tabelle (Issue #10) | Core/Design (`TableDesign`, `IndexDesign`), Ddl, ClrModel (`EntityCode`, `PropertyCode`), UI `TableDesigner`, `NewTableView` | 3.22.0–3.24.0 | 0020 |
| [R4a](r4a-stabilization.md) | Fehler nach dem Review 3.24.0 | UI, Core/ClrModel, Settings | 3.24.1 | (0019) |
| [R4b](r4b-structure.md) | Struktur nach dem Review 3.24.0 | Core/Ddl, Query, UI State, `tests/FerretSharp.FakeModelHost` | 3.25.0 | (0019, 0020) |
| [WP-26](wp-26-history-tables.md) | Audit-Tabellen und Trigger aus einer Vorlage anlegen und abgleichen | Core/Audit (`AuditTemplate`, `AuditPlanner`), Oracle (Trigger auf dem Schemaweg), `docs/audit-templates.md` | 3.26.0 | 0021 |
| [WP-31](wp-31-display-columns.md) | Anzeigespalten: Namen neben FK-Werten (Issue #11) | Core/Display (`DisplayLinks`, `DisplayNames`), `QueryBuilder.BuildLookup`, UI `FerretGrid` (seit R5b `State/GridDisplayNames`) | 3.27.0 | 0022 |
| [WP-33](wp-33-app-statements.md) | Statements der laufenden App über EventPipe, N+1 (Issue #12) | `FerretSharp.AppTrace`, Core/AppTrace, UI `AppStatementsPage`, `AppTraceService`; `tests/FerretSharp.FakeEfApp` | 3.28.0 | 0023 |
| [WP-32](wp-32-installer.md) | Installer und Update-Hinweis mit Velopack, eine Instanz je Datenordner | App (`Program.Main`, `IAppUpdater`), UI `UpdateState`, `release.yml` | 3.29.0 | 0024 |
| [WP-34](wp-34-tab-pins-settings-nav.md) | Tabs anheften; Einstellungen mit Bereichsliste und Suche | UI State (`ShellState.Tabs`, `SettingsCatalog`, `SettingsFilter`), `TabBar`, `SettingsPage` | 3.30.0 | – |
| [WP-35](wp-35-connection-import.md) | Verbindungen importieren (FerretSharp, DBeaver, SQL Developer) und exportieren | Core/Connections/Transfer, UI Import-/Export-Dialog, `PasswordDialog` | 3.31.0 | 0025 |
| [R5a](r5a-review-3.31.md) | Fehler nach dem Gesamt-Review 3.31.0 | quer: ModelHost, Oracle, Data, Connections/Transfer, UI; `docs/reviews/review-3.31.0.md` | 3.31.1 | (0006, 0011, 0019) |
| [R5b](r5b-structure.md) | Struktur nach dem Gesamt-Review 3.31.0 | Core/IO, Oracle, Schema/`OracleTypes`, Connections, Query (`TextSearch`, `ValueInput`), Data; `tests/Shared/FakeDatabase` | 3.32.0 | (0022) |
| [Fixes](fixes-2026-10-14.md) | Buchstabenleiste je Verbindung, FK-Zählungen, Schritte beim Verbinden, Neustart-Frage nach dem Ruhezustand | UI `Explorer`, `FkCounts`, `ConnectProgress`; Core `ActiveConnection`, `SchemaCache`, `CommandLine`; App `Program`, `App` | 3.33.0 | – |
| [Klein](small-update-notes-all-versions.md) | Update-Dialog mit den Notizen aller Versionen dazwischen | UI State (`AppUpdate.From`, `ReleaseVersion`), `UpdateDialog`, App `VelopackUpdater` | 3.34.0 | (0024) |
| [WP-49](wp-49-changelog-images.md) | Bilder im Changelog, im Release und im Update-Dialog | UI State (`ReleaseNotes.IsOwnImage`), `UpdateDialog`, `release.yml`, Core.Tests `ChangelogTests`, `tests/Shared/Repository` | 3.34.0 | (0024) |
| [Klein](small-coverage.md) | Coverage-Messung der CI repariert, fehlende Tests | `tests/coverage.config`; UI.Tests `SchemaCompareServiceTests`, `WorkspaceLifecycleTests`, `ActivityLogTests` | – | – |
| [WP-36](wp-36-dependency-update.md) | Abhängigkeiten: AG Grid 36.2.0, NuGet, Actions | `wwwroot/lib/ag-grid`, `grid.js`, `ferretsharp.css`, `Directory.Packages.props`, `.github/workflows` | 3.34.1 | – |
| [WP-37](wp-37-filter-presets-links.md) | Filter-Vorlagen und Links `ferretsharp://` | Core/Query (`FilterPresets`), Core/Links, `FkNavigation.KeyFilters`, UI `PresetMenu`, `LinkOpenDialog` | 3.35.0, 3.35.1 | 0026 |
| [Klein](small-connection-group-label.md) | Gruppe vor dem Verbindungsnamen, abschaltbar | UI State, `ConnectionSwitcher`, `StatusBar`, Bestätigungsdialoge, Core `AppSettings.ShowConnectionGroup` | 3.35.2 | – |
| [Fixes](fixes-designer-columns-layout.md) | Spaltenliste und Designer: CHAR-Haken je Typ, feste Kopfzeile, Platz für Kommentare | UI State, `TableDesigner`, `ColumnsView`, `ferretsharp.css` | 3.35.3 | – |
| [Klein](small-link-choose-connection.md) | Verbindung für einen Link selbst wählen | Core `LinkConnectionMatch.Suggestions`, UI State `LinkTargetChoice`, `LinkOpenDialog` | 3.35.4 | (0026) |
| [WP-48](wp-48-sql-result-origin.md) | Herkunft der Ergebnisspalten: FK-Navigation und C#-Namen in SQL-Editor und LINQ-Konsole (Issue #14) | Data (`SqlColumnOrigin`), Oracle, Query, UI State (`SqlResultPresentation`), `SqlResultGrid`, `ResultMenu`, `FkJumpSection` | 3.36.0 | – |
| [WP-50](wp-50-filter-groups.md) | Filtergruppen ODER und NICHT | Core/Query, `LinqFilter`, `TableLink` (`g`, v2), UI State `TableTab` (`FilterRowGroup`), `FilterBar`, `dom.js dragToDrop` | 3.37.0 | 0026 (Nachtrag) |
| [Klein](small-filter-group-button.md) | „+ Gruppe“ neben den Vorlagen, Layout der Filterleiste | `FilterBar`, `ferretsharp.css` (`.filterbar`, `.filter-rows`, `.filter-more`) | 3.38.0 | – |
| [WP-51](wp-51-audit-template-per-group.md) | Audit-Vorlage je Verbindungsgruppe und Verbindung | Core/Audit, `OracleTypes.FitOf`, `SettingsMap`, `CachedFileRead` (mehrere Pfade), `ConnectionProfile.AuditTemplatePath` | 3.38.0 | – |
| [WP-52](wp-52-waits-and-progress.md) | Warten und Fortschritt laufender Statements: Sperrhalter, Longops | Core, UI State, `RunProgress`, `LockHolderList` | 3.39.0 | 0027 |
| [WP-53](wp-53-xlsx-export.md) | Export als Excel-Datei | Core/Data, Core/ClrModel (`PresentedExport`), UI | 3.40.0 | 0028 |
| [R6a](r6a-review-3.40.md) | Fehler nach dem Gesamt-Review 3.40.0 | quer: Oracle, Connections, Query, Schema/`OracleTypes`, Links, ClrModel (`ChildProcesses`); `docs/reviews/review-3.40.0.md` | 3.40.1 | (0019, 0026) |
| [R6b](r6b-review-3.40.md) | Struktur und Tests nach dem Gesamt-Review 3.40.0 | UI `Components/*/`, `State/*/`, Core `Query/SqlEditor`, `ClrModel/Host`, `ClrModel/CodeGen`; Build; Tests `tests/Shared` | 3.41.0 | – |
| [WP-54](wp-54-export-all-rows.md) | Alle Zeilen exportieren, im Hintergrund mit Abbrechen | Core Query (`BuildSelectAll`), Oracle, Data, Display, IO (`AtomicFile`); UI, Host | 3.42.0 | 0029 |
| [Klein](small-fk-jumps-base-tables.md) | FK-Verweise über Basistabellen („Referenziert über …“) | Core Schema, Oracle (`GetPrimaryKeysAsync`), Query, UI State `FkJumpLists.Groups`, `FkJumpSection`, `RowFormPanel` | 3.42.0 | – |
| [WP-38](wp-38-palette-quick-open.md) | Schnellsuche und Befehlspalette | Core Query, Settings; UI State, `QuickPalette`, `Highlight`, `Shell.RunAction` | 3.42.0 | – |
| [WP-40](wp-40-code-usage.md) | Verwendung im Code: IL und PDBs lesen, Zugriffe je Spalte, „ungenutzt“ | Core ClrModel/Usage, Host; App (`CodeEditorLauncher`); UI | 3.43.0 | 0030 |
| [Klein](small-grid-keyboard-selection.md) | Zeilenauswahl folgt dem Fokus (Pfeile, Shift) | `grid.js` (`followFocus`, `focusRow` mit `select`), `FerretGrid.FocusRowAsync`, `RowFormPanel`, Core `ShortcutMap.Fixed` | 3.44.0 | – |
| [Fixes](fixes-2026-10-21.md) | Diagnose nach Ruhezustand und Reconnect | Core `ActiveConnection` (`SessionOpenEnded`); UI State `Connections/ConnectActivityLog`; App `MainWindow`, `App` | 3.44.0 | – |
| [Klein](small-explorer-views.md) | Views als eigener Bereich im Explorer | UI State, `Explorer`, `AppearanceSettings`, Core `AppSettings.ViewsInOwnSection` | 3.44.0 | – |
| [Klein](small-tab-bar-scroll.md) | Volle Tab-Leiste: Mausrad, Scrollbar | `dom.js` (`scrollableTabs`), `TabBar`, `ferretsharp.css` (`.tabs`) | 3.44.0 | – |
| [WP-56](wp-56-result-form-compare.md) | Formular und Zeilenvergleich für SQL- und LINQ-Ergebnisse | Core ClrModel (`IColumnPresentation`), Forms; UI State, `grid.js` (`form`), `SqlResultGrid` (`IFormGrid`), `ResultFormPanel` | 3.44.0 | – |
| [Klein](small-grid-select-all.md) | Markier-Tasten im Grid (Ctrl+A, Shift+Pos1/Ende, Leertaste, Esc) | `grid.js`, UI State `GridSelection`/`ISelectionGrid`, `SelectionCount` in `TabFooter`/`ResultFooter`, Core `ShortcutMap.Fixed` | 3.44.0 | – |
| [WP-57](wp-57-copy-column-values.md) | Werte einer Spalte kopieren, als Liste oder IN-Liste | Core Query, Data, Oracle; UI State, `ExportMenuItems`, `ColumnValuesMenuItems`, `ColumnMenu`; App `ClipboardService` | 3.44.0 | – |
| [R7](r7-review-3.44.md) | Fehler, Struktur, Tests, Doku nach dem Gesamt-Review 3.44.0 | `State/Export`, `Query/Search`, `FormPanelFrame`, `OracleSession.Streaming`, `tests/js` | 3.45.0 | 0031, (0029) |
| [Klein](small-auto-reconnect.md) | Automatisch neu verbinden; Keep-alive | Core Connections, `AppSettings.AutoReconnect`; UI State `Connections/AutoReconnect`, `WorkspaceLifecycle.ReconnectInPlaceAsync` | 3.46.0 | – |
| [WP-58](wp-58-cell-selection.md) | Zellen und Spalten markieren und kopieren | Core Query, Data (`ChangeTracker.PendingIn`), Settings (`ShortcutMap.Fixed`); UI State, `grid.js`, `gridSelection.js` | 3.46.0 | – |
| [WP-59](wp-59-range-edit.md) | Wert für markierte Zellen setzen, Entf, Ctrl+D | Core Data, Settings; UI State, `grid.js`, `gridSelection.js` (`fillTargetOf`), `shortcuts.js`, `FerretGrid`, `GridContextMenu` | 3.46.0 | – |
| [Klein](small-enum-editor-typing.md) | Tippen im Enum- und Flags-Editor | `cellTyping.js` (`typedCharOf`, `pickTyped`), `grid.js`, `dom.js` (`typeInLists`), `FormPanelFrame` | 3.46.0 | – |
| [WP-42](wp-42-subgraph-copy.md) | Beziehungsgraph; Teilgraph in eine andere Verbindung kopieren | Core Relations, Query, Data, Oracle; UI State, `SubgraphCopyDialog`, `GridContextMenu` | 3.47.0 | 0032 |
| [WP-46](wp-46-relationship-diagram.md) | Beziehungsdiagramm im Tabellen-Tab | Core Relations, `TabMode.Relations`; UI State, `RelationsView`, `TabView`, `ferretsharp.css` (`.relations-*`) | 3.47.0 | 0033 |
| [WP-60](wp-60-record-diagram.md) | Datensatz-Diagramm als eigener Tab | Core Relations, `RowTraversal.FollowAsync` (Lesegrenze), Data; UI State, `RecordDiagramView`, `SubgraphCopyDialog` | 3.47.0 | 0034 |
| [Klein](small-header-lines-filter-sql.md) | Typ und NOT NULL im Spaltenkopf abschaltbar; Filter-SQL als `SELECT t.*` | Core `QueryBuilder.BuildSelectStar`, `AppSettings`; UI State `ColumnHeaderLines`, `PresentationService.Header`, `FilterStatement` | 3.47.0 | – |
| [Klein](small-sort-results-column-lists.md) | SQL-Ergebnisse und Spaltenlisten per Kopf sortieren | Core `SqlResultOrder`, `RowOrder`; UI State `ResultOrder`, `ListOrder`; `SqlResultGrid`, `SortHeader` | 3.48.0 | – |
| [Klein](small-usage-build-projects.md) | Verwendung im Code: nicht gebaute Projekte erkennen und bauen | Core `ProjectBuild.References`/`ReferencesUnknown`/`IsTestProject`; UI `UsageBuildNote` | 3.48.0 | 0030 |
| [Klein](small-column-add-ddl.md) | Gewählte Spalten als `ALTER TABLE … ADD` für eine andere Verbindung | Core `AddColumnsScript`; UI `AddColumnsMenuItems`; UI State `ListSelection`, `AddColumnsTargets` | 3.48.0, 3.60.0 | – |
| [WP-61](wp-61-context-menus.md) | Zell- und Spaltenmenüs: Schnellleiste, Filterfeld, Export-Matrix, FK-Sprünge | Core `FkJump.IsNull`/`Values`, `ColumnValuesFormat.DistinctLines`; UI State `MenuFilter`, `FkJumpLists.FoldNull`/`FoldIncoming` | 3.49.0 | – |
| [Klein](small-icons-lucide.md) | Alle Icons aus Lucide | `Icons`, `FormQuickAction`, `Shell`, rund 40 Komponenten mit Textzeichen, `ferretsharp.css` | 3.49.0 | 0035 |
| [WP-62](wp-62-record-depth.md) | Datensatz-Diagramm über mehrere Ebenen | Core Relations, `RecordTabState.Depth`, `Workspace.Normalized`; UI State, `RecordDiagramView` | 3.50.0 | 0034 |
| [Fixes](fixes-audit-status-grouped.md) | Audit-Zeile gruppiert, BYTE-/CHAR-Längen der Audit-Spalten | Core Schema, Audit; UI State (`AuditStatusSummary`), `AuditStatusLine` | 3.50.0, 3.50.1 | – |
| [Fixes](fixes-guard-cancel.md) | Abbruch in per `Fire` gestarteter Arbeit bleibt still | UI `FerretComponent` (`GuardAsync`) | 3.50.2 | – |
| [Fixes](fixes-oob-breaks.md) | Abbrechen über VPN: Session reißt am Break ab (OOB), Startschalter | Core `OracleSession.Breaks` (`SendBreaksInBand`), `CommandLine` (`DisableOob`, `Has`); App `Program`, `App` | 3.50.2 | – |
| [Fixes](fixes-update-latest.md) | Update lädt immer die neueste Version | UI State `Settings/UpdateState` (`NewestAsync`, `CheckSilentlyAsync`); App `VelopackUpdater` (gefundene Updates je Version) | 3.50.2 | – |
| [Klein](small-audit-sync-default.md) | Einstellung „Audit im Designer abgleichen“ | Core `AppSettings.SyncAuditInDesigner`; UI State `ColumnDesigner.AuditAtStart`, `SettingsCatalog` | 3.50.2 | – |
| [Klein](small-designer-tabs.md) | Tabellen-Designer in Reitern mit Kopf und Sperrleiste | Core Ddl, Design; UI State; `TableDesigner`, `DdlDraftPanel` (`Head`/`Body`), `WorkspaceLockedBanner`, `ConstraintsView` | 3.51.0 | – |
| [WP-63](wp-63-audit-view.md) | Audit-Tabellen lesen wie ihre Basistabelle, geänderte Zellen getönt | Core Audit, Schema, `AuditStatus.Pairs`, `TablePresentation.Create(…, columnsOf)`; UI State, `FerretGrid`, `FkJumpItem`, `grid.js` | 3.52.0 | 0036 |
| [WP-64](wp-64-model-file.md) | C#-Modell als Datei weitergeben | Core ClrModel, Connections; UI State, `ModelPage`, `StatusBar`, `ConnectionDialog` | 3.53.0 | 0037 |
| [WP-65](wp-65-composite-display-names.md) | Zusammengesetzte Anzeigenamen | Core Display, `QueryBuilder.BuildLookup`, `IRowLookup`; UI State, `ColumnMenu`, `ColumnsView`, `RecordDiagramView`, `grid.js` | 3.53.0 | 0022 |
| [Klein](small-audit-create-setting.md) | Einstellung „Audit-Tabellen anlegen“ | Core `AppSettings.CreateAuditTables`; UI State `ColumnDesigner.CanAudit`/`AuditAtStart`, `SettingsCatalog` | 3.54.0 | – |
| [Klein](small-audit-load-failure.md) | Audit-Haken gesperrt, wenn das Lesen der Audit-Tabelle scheitert | UI State `ColumnDesigner.HasAuditTable`/`CanAudit`/`AuditAtStart`/`AuditTakesPart` (`bool?`), `AuditRead`; `TableDesigner` | 3.54.0 | – |
| [Klein](small-enum-filter-any-value.md) | Werteauswahl im Enum-Filter mit Suche und unbekannten Werten | Core `ValueTable.TypedValue`; UI State `ValuePickerItems` (mit `MenuFilter`); `ValuePicker`, `ferretsharp.css` | 3.54.0 | – |
| [Klein](small-usage-filter-without-index.md) | Verwendung im Code: gefilterte Spalten ohne Index | Core `CodeUseKind.Filter`, `IlUsageScanner`; UI `ColumnUsageRow.Filtered`, `CodeUsageRows.FilteredWithoutIndex` | 3.54.0 | 0030 |
| [Fixes](fix-session-open-retry.md) | Hängendes Öffnen der Session über VPN: gestaffelte Versuche | Core Connections, Workspaces (`WorkspaceSessions`); UI State `WorkspaceLifecycle.ReconnectInPlaceAsync`, `ConnectActivityLog` | 3.54.0 | – |
| [WP-66](wp-66-connection-groups.md) | Verbindungsgruppen verwalten, Reihenfolge, Ziehen | Core Connections, `WorkClones.RenameGroupAsync`, Settings; UI State, `ConnectionMenuBody`, `ConnectionGroupMenuBody` | 3.54.0 | – |
| [R8](r8-review-3.54.md) | Fehler, Struktur, Tests, Doku nach dem Gesamt-Review 3.54.0 | `ConnectionHub.CloseAsync(scopes)`, `CancelOffThread`, `DiagramCanvas`, `KeyGroups`, `MermaidText`, `AuditDesignRules` | 3.55.0 | (0030) |
| [Klein](small-lob-editor-monaco.md) | LOB-Dialog mit Monaco, JSON/XML | Core `LobContent.DetectFormat`/`IndentJson`, `LobTextFormat`; UI `LobEditorDialog`, `MonacoEditor` | 3.56.0 | – |
| [Fixes](fix-webview-frozen-after-sleep.md) | Stehendes WebView-Bild nach dem Ruhezustand | App `WebViewCapture`, `App.WatchSleep`, `MainWindow`; `Directory.Packages.props` | 3.56.1 | 0038 |
| [Fixes](fix-icon-button-center.md) | Symbole kleiner Knöpfe mittig | `ferretsharp.css` (`.icon-btn`) | 3.57.0 | – |
| [Fixes](fix-typing-delay.md) | Getipptes erschien verspätet (WPF, GPU-Kopie) | App `CopyFence`, `WebViewCapture` | 3.57.0 | 0039 |
| [WP-67](wp-67-tablespaces-index-order.md) | Tablespaces und Sortierrichtung von Indizes im Designer | Core Ddl, Design, Schema; UI `TablespacePicker`, `IndexesView`, `TableDesigner`, `NewTableView`, `IndexDraftEditor` | 3.57.0 | – |
| [Klein](small-e2e-tools.md) | E2E-Hilfsskripte: Testinstanz, echte Maus, CDP | `tools/e2e/`, `docs/e2e-testing.md` | 3.57.0 | – |
| [WP-70](wp-70-explorer-tab-menus.md) | Objektmenü im Explorer und am Tab-Kopf | Core `QueryBuilder.SelectStarText`; UI State `ShellState.ShowTab`/`DuplicateTab`/`RevealInExplorer` | 3.57.0 | – |
| [WP-68](wp-68-synonyms.md) | Synonyme ansehen, anlegen, löschen | Core `SynonymDdl`, `OracleDdl.CreateSynonym`/`DropSynonym`; UI State `SynonymDraft`, `SynonymListTab` | 3.57.0 | – |
| [WP-71](wp-71-object-grants.md) | Berechtigungen ansehen, vergeben, entziehen | Core `GrantDdl`, `OracleDdl.Grant`/`Revoke`; UI State `GrantDraft`, `GrantListTab`; `GrantsView`, `GrantDraftForm` | 3.57.0 | – |
| [Fixes](fix-suggested-file-names.md) | Vorgeschlagene Dateinamen ohne Ordner und Gerätenamen | Core `IO/SuggestedFileName`, App `FileSaveService` | 3.57.1 | – |
| [Fixes](fix-code-usage-cache-name.md) | Cache-Datei der Code-Verwendung: Name ohne Ordner | Core `ClrModel/Usage/CodeUsageBuilder.CacheFileName`, `IO/SuggestedFileName` (`maxLength`) | 3.57.1 | – |
| [Fixes](fix-ui-hang-diagnostics.md) | Diagnose von UI-Hängern (RDP, Render-Thread) | App `UiHangWatch`, `DisplayWatch`, `App.StartAsync` | 3.57.1 | – |
| [Fixes](fix-grid-paste.md) | Ctrl+V auf Zellen ohne offenen Editor | Core `Data/ClipboardCell`, UI `GridEditing.PasteAsync`, `FerretGrid.OnPaste`, `grid.js` (`paste`) | 3.57.2 | – |
| [WP-69](wp-69-diagram-query.md) | Abfrage (LINQ, SQL) aus dem Beziehungsdiagramm bauen | Core Relations (`QueryDesign`), Query (`QueryBuilder.BuildDesign`), Ddl (`ViewDdl`); ModelHost (`LinqConsole.HoistUsings`) | 3.58.0 | 0040 |
| [Klein](small-model-fk-constraint.md) | Beziehung aus dem C#-Modell als Constraint anlegen | UI `TableDesignerDraft.AddForeignKey`/`UnknownReferences`, `ModelConstraintOffers`, `ReferencedTableLoads` | 3.58.0 | – |
| [Fixes](fix-oob-default.md) | Breaks standardmäßig in-band, `--enable-oob` | Core `OracleSession.Breaks`, `CommandLine` (`EnableOob`, `BreaksOutOfBand`); App `Program`, `App` | 3.58.0 | 0041 |
| [WP-73](wp-73-sql-editor-polish.md) | SQL-Editor: Fokus, Spalten anheften, Namen neben FK-Werten im Ergebnis | Core Display, Workspaces, Forms (`RowForm.ResultFields`); UI State, `SqlResultGrid`, `ResultMenu`, `ResultColumnMenu` | 3.59.0 | (0022) |
| [WP-72](wp-72-model-report.md) | Berichtsseite C#-Modell ↔ DB | Core ClrModel, `AppSettings.ReportExceptionsPath`/`ReportExceptionsGroups`; UI State, `ReportPage` und `Report*` | 3.59.0 | 0042 |
| [Fixes](fix-sql-split-at-semicolon.md) | SQL-Editor trennt nur an `;` und `/`-Zeile | Core/Query (`SqlSplitter`), UI `SqlView` | 3.59.0 | 0014 |
| [Fixes](fix-rdp-gpu.md) | Träges Tippen über RDP: WPF auf der GPU | Core `CommandLine` (`RdpSoftware`, `GpuInRemoteSession`); App `Program`, `DisplayWatch`, `WebViewCapture` | 3.59.0 | 0043 |
| [Fixes](fix-webview-session-switch.md) | WebView beim Wechsel von RDP an die Konsole | App `WebViewCapture` (`OnDisplaySettingsChanged`, `StartRebuild`/`RebuildNow`, `RestartSoon`), `App.WatchSleep` | 3.59.0 | 0038 |
| [Fixes](fix-insert-export-generated-columns.md) | „Als INSERT kopieren“ ohne Identity- und virtuelle Spalten | Core `InsertExport` (`Build`, `ForTable`), UI `ExportMatrix.CompleteInsertTable`, `ResultMenu` | 3.60.0 | – |
| [Klein](small-resizable-panels.md) | Explorer und Editoren mit ziehbarer Größe | Core `AppSettings.ExplorerWidth`, `SqlTabState`/`LinqTabState.EditorHeight`; UI State `PanelSizes`, `ResizeEdge` | 3.60.0 | – |
| [Klein](small-tab-open-options.md) | Ansicht beim Öffnen einer Tabelle, Zeilen auf Anforderung | Core `AppSettings.OpenView`/`LoadRows` (`RowLoadMode`); UI State `TableOpening` | 3.61.0 | – |
| [Klein](small-fk-target-picker.md) | Zieltabelle eines FK im Designer: Suche und Vorschlag | Core `Design/ForeignKeyTargets`; UI State `TableDesignerDraft.TargetsFor`/`Suggestions`/`FollowColumns` | 3.61.0 | – |
| [WP-74](wp-74-relation-paths.md) | Wege zwischen zwei Tabellen („Weg zu …“) | Core Relations, Settings, Workspaces (`TabState.PathTarget`); UI State, `RelationsView`, `RelationPathsPanel`, `PathTargetPicker` | 3.61.0 | 0044 |
| [Fixes](fix-webview-rdp-front-buffer.md) | Leeres Fenster über RDP (Front Buffer) | App `WebViewCapture` (`ShowWithoutFrontBuffer`, `WaitsForFrontBuffer`, `OnTierChanged`) | 3.62.0 | 0038 |
| [Fixes](fix-new-tabs-at-end.md) | Neue leere SQL-/LINQ-Tabs ganz rechts | UI State `ShellState.OpenSql`/`OpenLinq`/`AddAtEnd`/`Insert`; dom.js `scrollableTabs` (letzter Tab holt die Knöpfe ins Bild) | 3.62.0 | – |
| [Fixes](fix-webview-size-diagnostics.md) | Diagnose: WebView-Bild in alter Größe über RDP | App `WebViewSizeWatch`, `MainWindow` | 3.62.0 | – |
| [Klein](small-tab-bar-rework.md) | Tab-Leiste mehrzeilig, Tabs ziehen, breitere Scrollbars | Core `AppSettings.TabBar`/`TabBarLayout`; UI `ShellState.MoveTab`, `TabBar` (`DragAsync`); `dom.js`, `ferretsharp.css` | 3.62.0 | – |
| [Klein](small-settings-area-icons.md) | Icons vor den Einstellungsbereichen | `Icons` (`For(SettingsPart)`), `SettingsPage`, `ferretsharp.css` (`.settings-nav-item`) | 3.62.0 | (0035) |
| [Klein](small-pk-edit.md) | PK-Werte bestehender Zeilen ändern, verweisende Zeilen zählen | Core `OracleTypeMapper.NotEditableReason`; UI State `WorkspaceEditing.Keys` (`KeyQuestion`) | 3.63.0 | 0007 |
| [WP-75](wp-75-server-load.md) | Serverlast und Top-Statements ohne Diagnostics-Pack | Core ServerLoad, Oracle; UI State, `ServerLoadPage`, `CursorDetails`, `Icons.Gauge`; `PackViewTests` | 3.63.0 | 0045 |
| [Fixes](fix-server-load-plan-change.md) | Serverlast: Plan-Wechsel zählte Summen doppelt | Core `ServerLoadTracker` (`CursorKey`, `Statements`) | 3.63.1 | 0045 |
| [WP-76](wp-76-statement-code-origin.md) | Herkunft im Code für Top-Statements | Core `Query/SqlEditor/SqlConditions`, `ClrModel/Usage/CodeOriginFinder`; UI `CodeOrigins`, State `CodeOriginRows` | 3.64.0 | (0030) |
| [Klein](small-server-load-dialog.md) | Serverlast: Achse beschriftet, Statement-Details als Dialog | Core `CodeOriginFit` (`CodeOriginFinder`); UI State `LoadChart.RoundUp`, `CodeOriginRows`, `ServerLoadView.Neighbours` | 3.64.0 | (0045) |
| [WP-77](wp-77-sql-scripts.md) | SQL-Skripte als Dateien: persönlich, je Gruppe, allgemein, mit Parametern | Core `Scripts/`, `SqlScript.Insert`; UI `ScriptExplorer`, `SqlView.Scripts`; App `FileReveal` | 3.65.0 | 0046 |
| [Fixes](fix-script-editor-menu.md) | Rechtsklick-Menü der Monaco-Editoren, Auswahl als Skript speichern | UI `MonacoEditor`, `SqlView.Scripts` (`EditorActions`), `monaco.js` (`addAction`), `ferretsharp.css` | 3.65.1 | – |
| [WP-44](wp-44-data-diff.md) | Daten-Diff ab einem Startpunkt (`AS OF SCN`) | Core `QueryBuilder.Diff`, `Data/DataDiff`, `DataDiffErrors`; UI `WorkspaceLifecycle.DataDiff`, `DataDiffTab`, `DataDiffView` | 3.66.0 | 0047 |
| [WP-78](wp-78-time-travel.md) | Zeitreise: Tabellen-Tab zu einer gewählten Zeit | Core `QueryBuilder.AsOf`; UI `TabData` | 3.66.0 | 0048 |
| [Fixes](fix-dependency-update.md) | Abhängigkeiten: .NET-Runtime 10.0.14 (Brotli-CVE), NuGet | `Directory.Packages.props` | 3.66.0 | – |
| [Klein](small-code-origin-build-note.md) | Herkunft im Code: Hinweis auf nicht gebaute Projekte, Baufortschritt | Core `SolutionBuildProgress`/`SolutionBuildTracker`; UI `UsageBuildNote` (`MissingNote`) | 3.66.0 | (0030) |
| [WP-79](wp-79-sql-where-filter.md) | SQL-Bedingung als Filter eines Tabellen-Tabs | Core `RowFilter`, `WhereCondition`, `QueryBuilder.ConditionText`; UI `ConditionBar`, `TableTab` (SQL-Modus), `TabView` | 3.67.0 | 0049 |
| [Klein](small-ddl-without-owner.md) | DDL-Ansicht „Ohne Owner“ | Core `DdlOwner`, `AppSettings.DdlWithoutOwner`; UI `DdlView`, `GrantScript`, `DataViewSettings`, `SettingsCatalog` | 3.68.0 | – |
| [Klein](small-compare-ddl-selection.md) | Schema-Vergleich: Objekte für den DDL-Vorschlag wählen | Core `SchemaDdl.Align`, `DdlWriter` (`notCreated`); UI `SchemaCompareService.Chosen`/`Choose`, `SchemaComparePage` | 3.68.0 | – |
| [WP-81](wp-81-keep-results.md) | Ergebnisse im SQL-Editor behalten | Core `SqlScript.Find`; UI `ResultShelf`/`HeldRows` (`SqlTab.Results`), `SqlRun`, `ResultOrder` (gehaltene Zeilen) | 3.68.0 | – |
| [Klein](small-compare-ddl-dialog-header.md) | DDL-Vorschlag: Kopfzeile und Dialogbreite | UI `SchemaDdlDialog`, `SqlPreviewDialog`, `ErrorDialog`, `ferretsharp.css` (`.compare-ddl-sides`, `.sql-dialog-body`) | 3.68.1 | – |
| [Fixes](fix-compare-table-comment.md) | DDL-Vorschlag schreibt `COMMENT ON TABLE` | Core `Compare/DdlWriter`, `SchemaSnapshot` (`ObjectSnapshot.Comment`) | 3.68.1 | – |
| [Fixes](fix-cursor-plan-child.md) | Serverlast: Cursor ohne Plan (verdrängter Heap) | Core `CursorInfo`, `OraclePlans.CursorFigures`, UI `CursorDetails`, Integration.Tests `CursorPlans` | 3.69.0 | – |
| [WP-82](wp-82-compare-view-definitions.md) | Schema-Vergleich: View-Definitionen und Status | Core `Compare/`, `Ddl/`, `Schema/ViewOptions`; UI `SchemaComparePage`, `ViewDefinitionDialog` | 3.69.0 | – |
| [WP-83](wp-83-compare-ddl-run.md) | Schema-Vergleich: DDL-Vorschlag auf dem Ziel ausführen | UI `SchemaCompareService`, `SchemaDdlDialog`, `SchemaComparePage`, `DdlDraftPanel.OfferSqlEditor`, `ShellState.ActiveWorkspaceOf` | 3.69.0 | 0019 (Nachtrag) |
| [Fixes](fix-ci-concurrency.md) | CI: PR-Läufe nach PR-Nummer gruppiert | `.github/workflows/ci.yml` (`concurrency`), `docs/release.md` | 3.69.0 | – |
| [WP-84](wp-84-script-targets.md) | Skripte im Zellmenü (`@target`) | Core `Scripts/`, `Query/SqlEditor/SqlBindLists`; UI `ScriptTargetSection`, `ScriptParamsDialog`, `ScriptCellLaunch` | 3.70.0 | 0046 (Nachtrag) |
| [WP-41](wp-41-designer-to-code.md) | Designer-Änderungen ins C#-Projekt schreiben | Core `ClrModel/CodeEdit/`, `CodeGen/EntityCode.PropertyFor`; UI `ProjectCodeChange`, `ProjectCodeChangeView` | 3.70.0 | 0050 |
| [R9](r9-review-3.70.md) | Fehler, Struktur, Tests, Doku nach dem Gesamt-Review 3.70.0 | `OwnSession`, `ReadSession.Reset`, `WebViewCrashGuard`; Regeln `flashback.md`, `server-load.md`, `app-host.md` | 3.71.0 | 0019 (Nachtrag) |
| [Fixes](fix-line-endings.md) | CI: Zeilenenden prüfen, Coverage-Badge | `.github/workflows/ci.yml`, `.gitattributes`, `tools/linux/Test-Linux.ps1`, `docs/release.md` | 3.71.0 | – |
| [Fixes](fix-robustness.md) | Robustheit: EXPLAIN nur nach `SYS.PLAN_TABLE$`, unlesbare Einstellungen und Verbindungen | Oracle `OracleSession.Explain`; UI `GridPage.BeforeFirstRow` | 3.71.0 | 0012 (Nachtrag) |
| [WP-85](wp-85-key-edit-integrity.md) | Editieren mit Schlüsseln ohne Fehlzuordnung | Core Data, Oracle, Query, ClrModel `LinqFilter`; UI State `FormCursor`, `WorkspaceEditing.RedoGridAsync` | 3.71.0 | – |
| [Fixes](fix-script-header-in-editor.md) | Skript-Kopf im SQL-Editor tippen (`-- @…`) | Core `ScriptHeaders.ForSave`/`EditorText`/`ScriptSave`; UI `SqlView.Scripts` | 3.71.1 | (0046) |
| [WP-89](wp-89-in-app-help.md) | Hilfe in der App, Completion und Marker für Skript-Köpfe | Core `Scripts/ScriptHeaderHelp`, `ScriptTargets.ReachedBy`/`Find`; UI `Common/HelpPanel`, `Sql/ScriptHelp` | 3.72.0 | 0051 |
| [WP-92](wp-92-side-dock.md) | Dock rechts: Spalten-Inspektor, Formular, Änderungen, Hilfe | Core `AppSettings.Dock`/`DockWidth`, `ISchemaReader.GetColumnStatisticsAsync`; UI `ShellState.Dock`, `DockPanels` | 3.72.0 | 0052 |
| [WP-91](wp-91-favorites-recent.md) | Explorer-Favoriten und „Zuletzt geöffnet“ | Core `Schema/Favorites`, `Workspaces/RecentObjects` (`RecentObjectStore`); UI `FavoriteService`, `RecentObjects` | 3.72.0 | – |
| [WP-94](wp-94-plsql-execute.md) | PL/SQL-Blöcke und `CALL` im SQL-Editor (Stufe 1) | Core `SqlPlSql`, `SqlStatementInfo.BlockProblem`/`IsPlSql`/`Writes`; UI `StatementRunner.PlSqlAsync`, `Sql/PlSqlOutput` | 3.73.0 | 0053 |
| [WP-95](wp-95-hwnd-webview.md) | WebView ohne Aufnahme: Scarlet-Fork (HWND) | App `WindowTheme` (`DefaultBackgroundColor`), `THIRD-PARTY-NOTICES.txt`, `ThirdPartyNoticesTests` | 3.73.0 | 0054 |
| [Fixes](fix-crash-reload-tabs.md) | Tabs nach dem Neuladen durch `WebViewCrashGuard` | UI `Shell.razor` (`OnHubChanged`), Regel `app-host.md` | 3.74.0 | – |
| [WP-96](wp-96-bunit.md) | Komponententests mit bUnit | Tests `UI.Tests/Components/ComponentTest`, `TestApp.Services`, `TablePickerTests`; Regel `ui-component-tests.md` | 3.74.0 | 0055 |
| [WP-97](wp-97-query-designer-layout.md) | „Abfrage bauen“ neu angeordnet | UI `QueryNodeCard`, `QueryDesignPanel` (Dock), `QueryNodeEditor`, `RelationsView`; Core `AppSettings.QueryDockHeight` | 3.74.0 | 0040 |
| [WP-99 (M1–M4, Hilfe)](wp-99-mcp-server.md) | MCP-Server für Agenten, nur lesend, Freigabe je Verbindung | Core/Agent, Core `AgentRows`, `AgentDiagnostics`, `ActiveConnection.AgentReads`, `FerretSharp.Mcp`, App `McpPipe`; Regel `mcp.md` | 3.74.0 | 0058 |
| [Klein](small-script-help-several-targets.md) | Skript-Hilfe: mehrere `@target`-Zeilen | UI `HelpText.Scripts_CellOtherTable`, `ScriptHelp`; `docs/sql-scripts.md` | 3.74.0 | – |
| [WP-39](wp-39-workspace-pins.md) | Workspaces anheften und wechseln, Workspace-Übersicht | Core `Workspace.IsPinned`/`FitNotes`; UI `WorkspaceBar` | 3.74.0 | 0056 |
| [WP-90](wp-90-preview-tabs.md) | Vorschau-Tabs, Spur der Sprünge, geschlossene Tabs wieder öffnen | Core `AppSettings.PreviewTabs`; UI `ShellState.Jump`/`GoToTrailLink`/`ReopenClosedTab`/`KeepTab` | 3.74.0 | 0057 |
| [WP-98](wp-98-query-without-navigation.md) | Abfrage aus dem Diagramm ohne Navigationen | Core `QueryCodeBuilder`, `QueryCode.Joins`, `ClrModelMapping.EntitiesOf`; UI `QueryDesignPanel` (`.query-joins`) | 3.74.0 | 0040 (Nachtrag) |
| [WP-47](wp-47-since-last-visit.md) | Schema aus dem Cache, „Seit deinem letzten Besuch“ | Core `SchemaState`, `SchemaStateStore`; UI `SinceLastVisitService`, `SchemaAfterConnect` | 3.74.0 | 0059 |
| [WP-102](wp-102-integration-tests-windows.md) | Integrationstests unter Windows zuverlässig (ORA-12516) | Tests `OracleContainerFixture`, Paket `Microsoft.Testing.Extensions.HangDump`, CI `ci.yml`; Regel `tests-integration.md` | 3.75.0 | – |
| [WP-103](wp-103-custom-environments.md) | Frei definierbare Umgebungen, Produktion als Haken | Core `Connections/ConnectionKind`, `ConnectionEnvironment`; UI `EnvironmentsDialog`, `EnvironmentsDraft` | 3.75.0 | 0060 |
| [WP-104](wp-104-table-to-code.md) | Tabellenänderungen ins C#-Projekt aus dem Unterschied Modell ↔ DB | Core `ClrModel/CodeEdit/ModelDrift`; UI `CodeChangeRequest.ForDrift` | 3.75.0 | 0050 |
| [WP-105](wp-105-designer-rollout.md) | Designer-Änderung auf weitere Verbindungen ausrollen | Core `Design/TableRollout`, `OracleTypes.IsWidening`; UI `RolloutPlanner`, `RolloutService` | 3.75.0 | 0061 |
| [R10](r10-review-3.75.md) | Fehler, Struktur, Tests, Doku nach dem Gesamt-Review 3.75.0 | `AgentToolbox.RefuseWhereLinksAsync`, `ReadSession.ReadInTurnAsync`, `OtherInstances`, `UserListFile`; `ShellTests` (bUnit) | 3.76.0 | 0024, 0053 (Nachträge) |
| [R11](r11-review-write-path.md) | Fehler, Struktur, Tests, Doku nach dem Tiefen-Review des Schreibwegs | `IWriteSession`, `FlushResult.Stored`, `ChangeTracker.Reloaded`; `FakeWriteSession`, `FakeDataEditor` mit Transaktionsmodell | 3.76.0 | 0011 (Nachtrag) |
| [R12](r12-review-structure.md) | Struktur nach dem Tiefen-Review 3.76.0 | `WorkspaceWrites`/`WriteRun`, `RowIndex`; `GridBridge.Loads`, `GridBase`; `SqlBinds.FollowColumnsAsync`, `ScriptRun.Prepare` | 3.76.0 | – |
| [WP-113](wp-113-linked-tab.md) | Verknüpfter Tab folgt der Zeile der Haupttabelle | Core `Query/FkLink`, `SqlResultSources.SourceFor`; UI `RowFocus`, `TabLink` | 3.77.0 | 0062 |
| [WP-114](wp-114-detail-pane.md) | Detailbereich unter dem Grid | Core `TabState.Detail`/`DetailPaneState`, `AppSettings.LinkOpens`/`LinkTarget`; UI `DetailPane`, `FollowDelay` | 3.77.0 | 0063 |
| [WP-116](wp-116-connection-templates.md) | Verbindungsvorlagen, User beim Verbinden wählen | Core `ConnectionTemplates`, `ConnectionProfile.TemplateId`; UI `TemplateConnectChoice`, `TemplateConnectDialog` | 3.77.0 | 0064 |
| [Fixes](fix-rollback-reload.md) | Rollback lädt alle Tabellen-Tabs des Workspaces neu | UI `WorkspaceEditing.RollbackAsync`/`Finish` (`reloadAll`), `ShellState.ReloadTableTabs` (`except`) | 3.77.0 | – |
| [Fixes](fix-copy-target-kind.md) | `CopyTarget.Kind` entfernt (Prod-Schutz beim Kopieren) | UI `CopyTarget`, `CopyTargets` | 3.77.0 | – |
| [Fixes](fix-connection-menu-prod-badge.md) | Prod-Kürzel im Verbindungsmenü wieder rot | CSS `.kind-badge.env-prod`; Test `EnvironmentBadgeStyleTests` | 3.77.0 | – |
| [Fixes](fix-log-redaction.md) | Datenbankfehler im Log nur mit Fehlercodes | Core `LoggedErrors`, `DatabaseException.HasOracleCode`/`CodesIn`; UI `ErrorBoundaryLog`; App `RedactingLogSink` | 3.77.0 | – |
| [Fixes](fix-workspace-filter-normalize.md) | Kaputte Filter aus Workspace-Dateien reparieren | Core `FilterCondition.FromFile`, `SortSpec.FromFile`, `FilterRules.CountProblem`/`Offered`, `LinqFilter`, `TableLink.For` | 3.77.0 | – |
| [Fixes](fix-detail-pane-close.md) | ✕ schließt den Detailbereich sofort | UI `TabView`; Test `TabViewTests` (bUnit) | 3.77.1 | – |
| [Fixes](fix-clr-model-stale-load.md) | Überholtes Laden des C#-Modells | Core `ClrModelManager` (`Set`, Testnaht `LinkRead`); Test `ClrModelLoadingTests` | 3.77.1 | – |
| [WP-112](wp-112-second-window.md) | Mehrere Fenster, jede Verbindung in genau einem | Core `WindowLayout`, `AppPaths.WindowsFile`; UI `AppWork`, `ShellWindow`; App `ShellHostWindow`, `WindowHost` | 3.78.0, Fenstertitel 3.81.0 | 0065 |
| [WP-115](wp-115-satellite-window.md) | Satellit-Fenster für einen Tab | UI `TabSatellite`/`TabSatellites` (`AppWork`); Core `WindowLayout.Satellite` | 3.78.0, Review-Korrekturen 3.79.0 | 0066 |
| [Klein](small-feedback-copy-view-completion.md) | Zahlen kopieren und lesen, „Zuletzt gewählte Ansicht“, Vervollständigung | Core `CellFormatter.WithoutGrouping`/`IsGrouped`; UI `GridBase.OnCopyMarkedNumber` | 3.78.0 | – |
| [Fixes](fix-column-list-names.md) | Spaltenliste der Filterleiste kürzt Namen nicht mehr | CSS `.colpick-pop`, `.coljump-pop`; UI `ColumnList` (`Describe`, `RoomStyle`), `ColumnPicker`; `dom.js roomBeside` | 3.79.0 | – |
| [Fixes](fix-reconnect-gap.md) | Neu verbinden stellt nichts auf verlorenen Sessions her | Core `ActiveConnection.BeginReconnect` (statt `ClearLost`); UI `WorkspaceLifecycle.DropLost`; Test `ConnectionLostTests` | 3.79.0 | – |
| [Klein](small-ddl-search.md) | Suche in der DDL-Ansicht (`SqlViewer`) | UI `SqlViewer`, `CopyButton`, `MonacoEditor`, `monaco.js` (`fitHeight`, `replaceText`), `DdlView`, `TabView` | 3.79.0 | (0011) |
| [WP-109](wp-109-watch-tab.md) | Tab beobachten: Zeilen regelmäßig neu lesen | Core `ActiveConnection.WatchReads`; UI State `TabWatch` | 3.79.0 | 0047 (Nachtrag) |
| [WP-101](wp-101-silent-vpn-cancel.md) | Hänger über ein stilles VPN: Grenzen, Session ersetzen | Core `SessionWaits`; UI State `BackgroundReads.StuckIn`/`BackgroundRead.CancelledAt` | 3.80.0 | 0067 |
| [Klein](small-sort-direction.md) | Absteigend sortieren in einem Schritt (Alt+Klick) | UI `grid.js FerretHeader`, `GridBase.Sorts`/`SortAsync`; Test `SortActionTests`; `tools/e2e/Invoke-RealClick.ps1 -Alt` | 3.80.0 | – |
| [Klein](small-detail-pane-filters.md) | Filter im Detailbereich | Core `DetailPaneState.FilterRows`/`AppliedFilters`; UI `DetailPane`, `ShellState.OpenDetailAsTab`/`RestoreDetail` | 3.80.0 | (0063) |
| [Klein](small-designer-script-without-owner.md) | Designer-Skript „Ohne Owner“ | Core `DdlOwner.RemainsUnquoted`; UI `DdlDraftPanel.Owner` (Schalter, Cascade), `DdlDraftMessages` (`ScriptOf`, Cache) | 3.80.0 | – |
| [WP-100](wp-100-prod-log-agents.md) | Prod-Log und Agenten-Protokoll ohne Werte, Reste aus WP-94 und WP-99 | Mcp `AgentTools.Sql`, `FerretMcpServer.Json`; UI State `SqlRunEnd`, `WorkspaceLifecycle.RequestRedo`; `SqlView`; Regel `mcp.md` | 3.81.0 | – |
| [WP-118](wp-118-designer-rollout-upfront.md) | Designer: vor dem ersten Lauf auf weitere Verbindungen („Ausführen auf …“) | Core `TableDraft.SameAs`; UI `RolloutService`, `FirstRun`, `DdlDraftPanel`, `TableDesigner`, `RolloutDialog` | 3.81.0 | 0061 |
| [WP-87](wp-87-inferred-relations.md) | Vermutete Beziehungen über gleiche Spaltennamen | Core `InferredRelations`, `SchemaCache.CombineForeignKeys`; UI `ForeignKeyBadges`, `grid.js` | 3.81.0 | 0068 |
| [Klein](small-audit-default-template-layout.md) | Layout der Standard-Audit-Vorlage | Core `DefaultAuditTemplate.sql`, `AuditTemplate.FormerComments`/`KeepsComment`, `AuditTemplates.Default`, `AuditPlanner.Draft` | 3.81.0 | – |
| [Klein](small-designer-name-case.md) | Designer: Spaltennamen groß/klein wie in Oracle | Core `OracleIdentifier.AsTyped`; UI `DesignColumn.DictionaryName`, `ExistingConstraint`, `TableDesignerDraft`, `TableDesigner` | 3.81.1 | – |
| [WP-86](wp-86-vpn-roundtrips.md) | Reaktionszeit über das VPN: Roundtrips messen und senken | Core `DbMeasure`, `RoundTripEstimate`, `CountingReader`; UI `ConnectActivityLog`, `ClrActivityLog`, `TabView` | 3.82.0 | 0069 |
| [WP-88](wp-88-column-quick-search.md) | Spalten in der Schnellsuche (`.ort`, `kunde.ort`) | Core `ColumnQuickSearch`, `SchemaCache.GetColumnsAsync`/`GetSearchColumnsAsync`; UI `QuickPalette`, `TableTab.JumpToColumn` | 3.82.0 | – |
| [WP-106](wp-106-cell-menu-filter.md) | Filtern aus dem Zellmenü | UI `CellFilters`, `TableTab.AddCellFilter`, `CellFilterMenuItems`, `GridContextMenu.OnFilter`, `MenuEntry.OnPick` | 3.82.0 | – |
| [WP-107](wp-107-copy-html-markdown.md) | Kopieren als HTML-Tabelle und Markdown | Core `CopiedTable` (HTML, CF_HTML, Markdown), `CellValues` (Zellen); UI `IClipboardService.SetTextAndHtmlAsync`, `ExportActions` | 3.82.0 | – |
| [Fixes](fix-backlog-quick-fixes.md) | Fokus nach dem Zeilenvergleich, flackernde UI-Tests | UI State `GridFormActions.CloseComparisonAsync`; UI.Tests `TestApp.SettleModelAsync` | 3.82.0 | – |
| [WP-111](wp-111-sql-format.md) | SQL formatieren (sql-formatter) | Core `SqlFormat`, `ISqlFormatter`, `SqlFormatOptions`; UI `SqlFormatting`, `MonacoEditor.Format`/`OnFormat`, `SqlView.FormatAsync` | 3.83.0 | 0070 |
| [WP-108](wp-108-sql-schema-hints.md) | Schema-Hinweise im SQL-Editor: Hover, Enum-Werte, Warnungen mit Quick-Fix | Core `SqlNames`; UI `MonacoEditor.InlayHints`/`QuickFixes`/`EditorMarker.Fix` | 3.83.0 | 0071 |
| [Fixes](fix-connection-close-and-windows.md) | Beobachten, Trennen und Fenster: sechs Befunde aus einem Review | Core `ActiveConnection`; UI `ShellState.Tabs`, `WorkspaceLifecycle`, `ConnectionHub`, `TabSatellites`; App `ShellHostWindow` | 3.83.0 | – |
| [WP-110](wp-110-notice-history.md) | Meldungsverlauf (Glocke in der Statusleiste) | Core `LoggedErrors.WithoutValues`; UI `NoticeHistory`/`NoticeEntry`/`NoticeSource`/`NoticeLevel` (`AppWork.Notices`) | 3.83.0 | – |
| [Fixes](fix-package-updates.md) | Pakete Dezember 2026, CVE-Pins, Bewertung von .NET 11 | `Directory.Packages.props`, `samples/Directory.Packages.props` | 3.84.0 | – |
| [Klein](small-docs-check.md) | Doku, Test- und UI-Regeln aufgeteilt und gekürzt, `DocsTests` hält sie in Form | Core.Tests `DocsTests`; Skills `ship-wp`, `complete-code-review`, `deep-review`; Regeln `tests*.md`, `ui*.md` | – | – |
| [WP-119](wp-119-invisible-columns.md) | INVISIBLE-Spalten lesen, im Grid ausblenden, in die DDL schreiben | Core `ColumnInfo.IsInvisible`, `TableDetails.ShownByDefault`; UI `FerretGrid`, `TableDesigner` | 3.84.0 | 0072 |
| [R13](r13-review-connection-sessions.md) | Fehler, Struktur, Tests, Doku nach dem Tiefen-Review der Sessions | Core `ConnectionManager.RequireLoginAllowed`, `OwnSession.UseAsync`, `CancelUnansweredSince`; UI `LostWork`, `DropWorkQuestion`, `SessionStuckStatus` | 3.84.0 | 0005, 0067 |
| [R14](r14-review-connection-windows.md) | Fehler, Struktur, Tests, Doku nach dem Tiefen-Review der Fenster | Core `UnfinishedExit`, `VisibleText`; UI `LostWork`, `ExitGuard.Decide`, `CrashedPages`, `NativeExit`; App `SessionEnd` | 3.84.0 | 0073 |
| [R15](r15-review-3.83.md) | Fehler, Struktur, Tests, Doku nach dem Gesamt-Review 3.83.0 | Core `CSharpCode.Comment`, `DateRange`, `ChangeTracker`; UI `SqlView`, `WorkspaceLifecycle` | 3.84.0 | – |
| [R16](r16-review-read-path.md) | Fehler, Struktur, Tests, Doku nach dem Tiefen-Review des Lesewegs | Core `ExactNumber`, `PastedList.Read`, `PageSpec.NewSnapshot`; UI `LoadedRows`, `HeldPlaces`, `gridBlocks.js` | 3.84.0 | 0074 |
| [R17](r17-review-sql-run.md) | Fehler, Struktur, Tests, Doku nach dem Tiefen-Review von SQL-Editor und LINQ-Konsole | Core `SqlAnalysis`, `SqlSplitter`, `SqlRedaction`, `TriggerNotCheckedException`; UI `RunSlot`, `SqlStart`, `ResultRows` | 3.84.0 | 0075 |
| [R18](r18-review-table-design.md) | Fehler, Struktur, Tests, Doku nach dem Tiefen-Review von Tabellen-Designer und Rollout | Core `DesignProgress`, `DdlTarget`, `TableDesign.Projection`; UI `RolloutRun`, `DdlLosses` | 3.84.0 | 0020, 0061 |
| [R19](r19-review-schema-compare-audit.md) | Fehler, Struktur, Tests, Doku nach dem Tiefen-Review von Schema-Vergleich und Audit | Core `DdlWriter`, `SchemaDiff`, `AuditPlanner`, `TriggerDdl`, `CachedFileRead`; UI `DdlRunState`, `SchemaCompareService` | 3.84.0 | 0019, 0036 |
| [R20](r20-review-copy-export-restore.md) | Fehler, Struktur, Tests, Doku nach dem Tiefen-Review von Kopieren, Export und Datenvergleich | Core `OracleLiteral.Script`, `DataRestore`, `GraphLobs`; UI `SubgraphCopyDraft`, `DataDiffTab` | 3.84.0 | 0032, 0047, 0048 |
| [WP-121](wp-121-connections-in-bar.md) | Offene Verbindungen nebeneinander in der Workspace-Leiste (optional) | UI `WorkspacePlaces`, `WorkspaceBar`, `WorkspaceBarHead`, `WorkspaceChip`, `dom.js workspaceBar` | 3.85.0 | – |
| [WP-80](wp-80-relation-filter.md) | Beziehungsfilter „hat … / hat keine …“ in der Filterleiste | Core `RelationFilter`, `QueryBuilder.Relations`, `LinqFilter.Relations`; UI `FilterRowSet`, `RelationFilterBox`, `RelatedTableLoader` | 3.85.0 | 0076 |
| [WP-45](wp-45-recording-source-line.md) | Mitschnitt mit Quellzeile: welche Stellen im Code ein Statement schicken | Core `AppCode`, `CallSite`, `JitMethods`, `AssemblyMethods`; `StackResolver`; AppTrace `MethodRundown`; UI `StatementCallers` | 3.85.0 | 0023 |
| [WP-123](wp-123-sample-solution.md) | Beispiel-Solution, großes Modell und Setup-Skript für die C#-Integration | `samples/`, `tools/large-model`, `tools/e2e/New-LinkedSample.ps1`; Tests `SampleSolutionTests` | 3.85.0 | – |
| [Fixes](fix-flaky-tests.md) | Wacklige Tests und rote CI; drei Fehler dahinter | `OracleContainerFixture`, `tests/Shared/Growth`; `LinqConsoleHost`, `ServerLoadService`, `ActiveConnection` | 3.85.0 | – |
| [Fixes](fix-backlog-ui.md) | Bekannte Fehler der Oberfläche aus dem Backlog: Commit auf Prod, Auswahl, Tippen, Tabs | UI State (`WorkspaceEditing`, `WorkspaceLifecycle`, `FormCursor`, `RowBlocks`), `grid.js`, `ClipboardText` | 3.85.0 | – |
| [Fixes](fix-backlog-core.md) | Bekannte Fehler in Core und Oracle; Lücke in der Lesesperre | `StatementGuard`, `SqlTokenizer`, `SqlAnalysis`, `ExplorerSession`, `ReadSession`, `DdlWriter`, `TableDesign`; `tools/sample-db` | 3.85.0 | (0058) |
| [R21](r21-review-clr-model.md) | Fehler, Tests, Doku nach dem Tiefen-Review von C#-Modell und Verwendung im Code | Core `ClrModelMapping.Rank`, `CodeUseState`, `BuildOutputWatcher`, `SharedFile`; ModelHost `FilterMembers`; UI `CodeUsageRows` | 3.85.0 | – |
| [R22](r22-review-code-write.md) | Fehler, Tests, Doku nach dem Tiefen-Review „C#-Code erzeugen und ins Projekt schreiben“ | Core `PropertyCode`, `EntityCode`, `LinqFilter`, `CSharpCode`, `ConfigurationSites`, `CodeChangeWriter`; UI `ProjectCodeChange` | 3.85.0 | (0040, 0050) |
| [R23](r23-review-outside-input.md) | Fehler, Tests, Doku nach dem Tiefen-Review der Eingaben von außen (Agenten, Links, Import) | Core `AgentToolbox`, `ConnectionImportPlan`, `VisibleText`; Mcp `MessageLimitStream`; UI `TableTab.WaitsForModel` | 3.85.0 | (0026, 0058) |
| [R24](r24-review-write-path.md) | Fehler, Tests, Doku nach dem zweiten Tiefen-Review des Schreibwegs | Core `ChangeTracker.KeySince`, `RowIndex`, `LineBreaks`, `OracleTypes.LengthOf`; UI `WorkspaceEditing.EditorAsync`, `TableTab.HoldLink`; `grid.js` | 3.85.0 | (0007, 0018) |
| [Fixes](fix-connection-edits-two-windows.md) | Verbindung in zwei Fenstern bearbeiten: fremde Änderungen bleiben; Passwort im Feld „Benutzer“ | `ConnectionEdit`, `ConnectionManager`, `ConnectionDialog`, `ConnectionGroups` | 3.85.0 | – |
| [Fixes](fix-night-review-followup.md) | Nachprüfung des Nachtlaufs: letzte Korrekturen und App-Prüfungen; getippter Wert im anderen Fenster | Core `AgentSql`, `PropertyCode`, `ReadSession`; AppTrace `AppCommands`; UI `FerretGrid`, `LeaveDialog` | 3.85.0 | (0023, 0058) |
| [Fix](fix-model-export-no-database.md) | Das Lesen des C#-Modells geht über EF Core nicht mehr an die Datenbank des Projekts (MG-2) | ModelHost `Program.ReadModel`, `ScriptGuard.Guard` | 3.85.0 | (0009, 0011) |
| [Fixes](fix-backlog-input-selection.md) | Eingaben und Auswahl, die falsch enden; Abfrage eines Agenten endet mit ihm | Core `RowBlocks`, `AgentToolbox`; UI `WorkspaceLifecycle`, `LostWork`, `StatementRunner` | 3.85.0 | (0058, 0066, 0073) |
| [Fixes](fix-write-path-leftovers.md) | Zwei Reste aus R24: LOB-Text über fremder Änderung, Eingabe beim Neuaufbau eines Tabs | Core `RowChange.SetLoaded`; UI `WorkspaceLifecycle.RebuildChangedTabsAsync`, `TableTab.StructureHeld` | 3.85.0 | (0007) |
| [Fix](fix-lob-conflict-without-key.md) | Geänderte LOBs in Tabellen ohne Primärschlüssel werden auf Konflikt geprüft | Core `ChangeTracker.UpdateOf` | 3.85.0 | (0007, 0008) |
| [R25](r25-review-ui.md) | Oberfläche an der laufenden App geprüft: Tastatur, Kontrast, schmale Fenster, Texte | `keyboard.js`, `ModalFrame` (`dom.js openDialog`), Text-Tokens in `ferretsharp.css`, `TabBar`, `FkJumpLists.ColumnsOf`; `ContrastTests` | 3.85.0 | – |
| [Fixes](fix-foreign-changes-overwritten.md) | Fremde Änderungen, die ↷ oder eine Kopie ohne Frage überschrieb | Core `ChangeTracker.UpdateOf`, `IWriteSession.LockAsync`, `SubgraphCopy`; UI `FerretGrid.UpdateColumnsAsync` | 3.85.0 | (0007, 0018, 0032) |
| [R34](r34-review-tests.md) | Test-Review: wacklige Tests, Zufallsstichprobe mit 30 Brüchen | Tests `BunitSetup`; UI `SchemaCompareService`, `StatementRunner.HistoryWait`, `DetailPaneView.Time` | 3.85.0 | (0055) |
| [R32](r32-review-app-host.md) | Fehler, Tests, Doku nach dem Tiefen-Review des App-Hosts | App `HostPage`, `WindowHost`, `NativePlacement`; UI `WindowPlacement`, `ExitLimits`, `UpdateState`, `pageGuard.js`; Core `WindowPlace`, `UnfinishedExit` | 3.85.0 | (0054, 0065) |
| [R33](r33-review-settings-keys.md) | Fehler, Tests, Doku nach dem Tiefen-Review von Einstellungen und Tastenkürzeln | UI `ShortcutService.TakeEditFirst`, `ShownSettings`, `SettingsCatalog.ChoicesOf`, `shortcuts.js`; Core `ShortcutMap`, `KeyChord`, `PathInput.RequireFull` | 3.85.0 | (0056, 0066) |
| [R35](r35-review-long-run.md) | Fehler, Tests, Doku nach dem Tiefen-Review des Dauerbetriebs | UI `TableTab.ReloadDue`, `ServerLoadService`, `SessionWatch`, `ClosedTab`, `monaco.js`; Core `ModelCache.EnterAsync`, `ScriptLibrary`, `WorkspaceStore` | 3.85.0 | (0011, 0016, 0045) |
| [R28](r28-review-saved-state.md) | Fehler, Tests, Doku nach dem Tiefen-Review des gespeicherten Stands | Core `VersionedJsonFile`, `JsonFileWriter`, `StateFile`, `WorkspaceSaver`, `SchemaCache.KnowsRelationsLike`; UI `LostWork`, `WorkspaceLifecycle`, `DataFolderStart` | 3.85.0 | (0073) |
| [R29](r29-review-schema-objects.md) | Fehler, Tests, Doku nach dem Tiefen-Review der Schemaobjekte | Core `SchemaCache`, `SchemaStateStore`, `TriggerDdl.SourcePositions`, `ObjectSearch`; UI Rechte, Synonyme, `PlSqlTabView`, `Explorer` | 3.85.0 | (0059) |
| [R30](r30-review-relations.md) | Fehler, Tests, Doku nach dem Tiefen-Review der Beziehungen | Core `RowTraversal`, `RecordDiagram`, `RelationPathSearch`, `QueryBuilder.DesignWarnings`, `DisplayLinks`; UI `RecordDiagramState`, `QueryDesignEditor`, `GridDisplayNames` | 3.85.0 | (0034, 0040) |
| [R31](r31-review-sql-tools.md) | Fehler, Tests, Doku nach dem Tiefen-Review der SQL-Werkzeuge | Core `ScriptFiles`, `SqlFormat`, `SqlCompletion`, `SqlNames`, `ExecutionPlan`; UI `SqlView.Scripts`, `MonacoEditor`, `ScriptCellLaunch` | 3.85.0 | (0012, 0046, 0070, 0071) |
| [R27](r27-review-app-statements.md) | Fehler, Tests, Doku nach dem Tiefen-Review von Statements der App und Serverlast | Core `StatementRecording`, `ServerLoadTracker`, `StatementInfo.Users`; UI `ServerLoadService`; AppTrace `EventPipeTraceSource` | 3.85.0 | (0023, 0045) |
| [Klein](small-index-hints-and-copy-limit.md) | „Kein Index“ in Spalten-Ansicht und Designer, „Index anlegen“; zu viele Zellen ohne Lesen gemeldet | Core `IndexDesign.ForColumn`; UI `CodeUsageIndexes`, `UnindexedColumnsNote`, `CellCopies`, `ExportActions.AllRowsLinks` | 3.85.0 | – |
| [Klein](small-test-gaps.md) | Testlücken: Rundlauf der Zelleditoren, Agenten-Vorschläge, `ShellState` | `tests/js` (`cellEditors`, `fakePage`); UI.Tests `TableGridStateTests`, `AgentWindowTests`, `ShellStateTabsTests` | – | (0031) |
| [Klein](small-memory-log.md) | Speicherbedarf je Stunde im Log, zum Messen von LM4 bis LM7 (R35) | App `MemoryLog`; UI `AppCounts`, `ProcessTree` | 3.85.0 | – |
| [Fixes](fix-csharp-leftovers.md) | Reste zum C#-Modell: „Als C#“, neue FK-Spalten, `using`, Konfiguration, LINQ mit NULL | Core `CSharpRows`, `EntityCodeChanges`, `ConfigurationSites`, `LinqFilter`; `ModelReader`; UI `TableDesignerDraft` | 3.85.0 | (0009, 0050, 0076) |
| [R26](r26-review-unreleased.md) | Fehler, Tests, Doku nach dem Review aller Änderungen seit 3.84.0 | Core `ChangeTracker.SeeAgain`, `SqlRedaction`; UI `FerretGrid.ReloadAfterTypingAsync`, `GridEditing`, `FilterBar` | 3.85.0 | – |
| [WP-43](wp-43-relationship-check.md) | Datenqualität im Bericht: verwaiste Werte, unbekannte Enum-Werte, Sequenz-Rückstand | Core `Quality/`, `ActiveConnection.CheckReads`; UI `QualityService`, `ReportQuality` | 3.86.0 | 0077 |
| [WP-120](wp-120-schema-history.md) | Verlauf der Schema-Änderungen je Verbindung, auch im Hintergrund geprüft | Core `ObjectStamps`, `SchemaHistoryStore`, `OwnDdl`; UI `SinceLastVisitService`, `SchemaWatch`, `SchemaHistoryDialog` | 3.86.0 | 0078 |
| [WP-124](wp-124-row-history.md) | Verlauf einer Zeile ohne Audit-Tabelle (Flashback Version Query) | Core `QueryBuilder.Versions`, `RowHistory`; UI `RowHistoryDialog`, `RowHistoryRows` | 3.86.0 | 0079 |
| [R36](r36-review-3.86.md) | Fehler, Struktur, Tests, Doku nach dem Gesamt-Review 3.86.0 | Core `SqlRedaction`, `ModelConstraintOffers`, `OwnDdl`; ModelHost `FilterMembers`; UI `QualityService`, `SqlView.Scripts`, `keyboard.js keepFocus`, `TimeText.Short` | – | – |
| [R37](r37-review-connection-sessions.md) | Fehler und Tests nach dem zweiten Tiefen-Review der Sessions | Core `ExplorerSession`, `SessionGate`, `ConnectionManager`, `OwnSession`, `WorkspaceManager`; UI `QualityService`, `ServerLoadService` | – | (0067) |
| [R38](r38-review-schema-objects.md) | Fehler und Tests nach dem zweiten Tiefen-Review der Schemaobjekte | Core `OwnDdl`, `SchemaHistory`, `SinceLastVisitRows`; UI `SinceLastVisitService`, `OwnDdlNotes`, `SchemaFollower`, `SchemaHistoryDialog` | – | (0078) |
| [Fixes](fix-login-account-sleep-body.md) | Abgelehnte Anmeldung je Konto, Neuverbinden nach dem Ruhezustand, gelöschter Package-Body | Core `ConnectionManager.LogInInTurnAsync`, `SinceLastVisit.PlSqlChanges`; UI `AutoReconnect` | – | (0005, 0067, 0078) |

## Neues Protokoll

- Eine Datei je Paket, angelegt beim Einplanen (Überschrift `# WP-NN Titel (geplant)`, Zeile in `docs/roadmap.md`), Name wie der Branch ohne `wp/` (`wp-NN-kurzname.md`, `rNx-….md`), Überschrift `# WP-NN Titel → Release X.Y.Z`; nach dem Bauen Zeile in der Übersicht, dafür die in der Roadmap entfernen.
- Zeile in der Übersicht kurz halten: Thema in einem Halbsatz (etwa 120 Zeichen), dazu die wichtigsten Klassen oder Ordner (Entscheidung des Nutzers 2026-12-22). Einzelheiten und alle übrigen Klassennamen gehören ins Protokoll, dort findet sie die Suche.
- Inhalt: Auftrag/Planung mit den Entscheidungen des Nutzers, was gebaut wurde, Nachträge, Fallen. Fallen, die über das Paket hinaus gelten, zusätzlich in die passende Regel unter `.claude/rules/`.
- Keine Testzahlen (stehen im Build) und beim E2E nur, was gefunden oder nicht geprüft wurde – nicht jeden bestandenen Schritt.
