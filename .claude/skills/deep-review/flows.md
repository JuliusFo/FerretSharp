# Flows (deep-review)

One section per flow: what belongs to it, where the map starts, what must always hold, and the angles of the agents. Only what one does not want to work out again each time – no map, no findings. When each flow was last reviewed is in `docs/reviews/README.md`.

A new flow gets its section when it is first reviewed. What the user has not confirmed is marked "proposal, not confirmed"; the skill asks before the first agent starts.

## write-path (Schreibweg)

**Bounds** (confirmed by the user on 2026-12-25): from every way to change data (grid cell with the cell editors of `grid.js`, form, LOB, paste and fill, SQL editor, PL/SQL, LINQ, copy, restore, agent proposal, a linked tab that reads over an open cell) to the row in the database, and back into tracker, history and display. Including flush, commit, rollback, undo and redo, locking and unlocking a workspace, and what happens to changes when a tab, workspace or session ends. Not part: DDL (only the confirmation and the rollback before it), opening sessions, the text and binds of statements and the ModelHost (sql-run), the planner of a copy and the content of the data compare (copy-export-restore), the agents' tools (outside-input).

**Start at:** `ChangeTracker`, `RowIndex`, `WriteGate`, `IDataEditor`/`OracleDataEditor`, `DmlBuilder`, `OracleSession` (transactions, savepoints), `WorkspaceManager`, `WorkspaceSessions`, `WorkspaceEditing`, `StatementRunner`, `WorkspaceLifecycle`, `GridEditing`, `GridRows`, `RowForm`, `FerretGrid` and `grid.js` (editors, reload), `TabView` (LOB dialog, linked tab), `DialogHost`.

**Size:** about 9,500 lines in full plus the named members of the shared files (2026-12-25).

**Read first:** `docs/architecture.md` 1.5 and 1.6; rules `oracle-transactions.md`, `oracle.md`, `ui-statements.md`; ADRs 0006, 0007, 0008, 0011, 0018, 0053.

**Invariants** (from the review of 2026-12-08; the exception in 1 is a decision of the user from that review):
1. What the database holds after a commit is exactly what the user saw and confirmed – no value missing, none added. Except what the database fills in itself (default, also for a field emptied in a new row; identity, trigger): that is shown after the write.
2. Every change hits exactly the row it means; if that is not certain, it is refused.
3. Undo and redo take back or repeat exactly what the display names; UI, tracker and database agree also after an error, a cancel or a partial success.
4. Nothing is written or committed outside the workspace's transaction; a locked session never writes.

**Angles** (as in that review): WD data, WS state, WI guards and Prod, WT tests.

## connection-sessions (Verbindung: Sessions und stilles VPN)

**Bounds:** the life of every session, from opening it (all attempts, connection test included) over keep-alive, cancel, silent path, loss and reconnect to closing it on disconnect or at the end of the app. The sessions: explorer, one per workspace (also opened ahead), read, watch, check (data quality, WP-43: `CheckReads`, the run of `QualityService` – what it counts and offers as well), agents' reads, server load, schema compare, connection test. Including what the UI does about it: connect progress and its cancel, banner, automatic reconnect, "Disconnect session …", and what becomes of uncommitted work when a session goes. Not part: windows, moving a connection, satellites, exit question and crashed page (connection-windows; here only that the sessions close at the end of the app), what a statement does inside its transaction (write-path), the content of the dictionary and server load queries, the MCP protocol, the LINQ helper process, managing profiles (groups, templates, import).

**Start at:** `SessionOpening`, `OwnSession`, `ActiveConnection`, `ExplorerSession`, `ReadSession`, `WorkspaceSessions` and the session members of `WorkspaceManager`, `OracleSession` (`.Breaks`, `.Streaming`; of `.Transactions` how begin, commit and rollback wait and end), `SessionGate`, `OracleErrors`, `OracleConnectionTester`, `ConnectionKeepAlive`, `ReconnectPolicy`, `SessionWaits`, `ConnectionHub` (open, close, dispose), `AutoReconnect`, `ServerLoadService` (its loop and session), `SchemaCompareLoader`, `SinceLastVisitService` and `SchemaWatch` (on the explorer session), `WorkspaceSaver` (saves before the sessions close), `BackgroundReads`, `SessionWatch`, `WorkspaceLifecycle` (`.Connections`, the "Disconnect session" members), `WorkspaceEditing` (`Forget`, `SessionReset`, `IsStuck`, `HoldsSession`), `RunProgress`, `ConnectionLostBanner`; of the data quality `Core/Quality`, `QualityService`, `ReportQuality`; in the host `App.xaml.cs` (waking up, `OnExit`).

**Read first:** `docs/architecture.md` 1.1 and 1.2; rules `connections.md`, `oracle.md` (sessions and concurrency); ADRs 0005, 0008, 0027, 0041, 0047, 0067, 0077.

**Size:** about 9,900 lines in full plus the named members of the shared files (2026-12-29).

**Invariants** (confirmed by the user on 2026-12-22):
1. Every session has exactly one owner that gives it up: after a disconnect, a loss, a reset or the end of the app it is released at once and closed in the background, also one that opens late or ignores the cancel. At the end of the app only within its time limit.
2. A silent path never blocks the UI: no wait on the network on the UI thread, and every wait ends at a limit or offers a way out.
3. A refused login is never repeated without the user, on no session and in no loop – otherwise the account gets locked. Except within one opening: a refusal that arrives after the first limit finds the next attempt started.
4. A lost session is reported, and uncommitted work never disappears silently with it: the app asks before it gives a session up, or says what is lost and what is pending again; the automatic reconnect leaves a connection with uncommitted work alone. Exception: a rollback that hangs is cut off without asking, and what it would have discarded is gone (ADR 0067, itself a proposal there).
5. Nothing of an old session reaches the new one: a late result, error, loss report or cancel after a reset, replacement or reconnect changes neither the state nor the tabs of the session that followed.
6. A new session is never less protected than the profile asks: on a read-only profile the sessions of workspaces, reads and watched tabs start in a read-only transaction, the agents' always; a reconnect locks an unlocked workspace again (a reset of only its session does not). Explorer, server load and schema compare open without one and only read.

**Angles:** CL lifetimes and resources (instead of data: is every session, attempt, timer, token and subscription released? 1), CS state, races and the silent path (2, 4, 5), CG guards (3, 6; redaction; outside sources: profiles with address, TNS alias and user, passwords, error texts from the database, agents that trigger reads), CT tests.

## connection-windows (Verbindung: Fenster und Beenden)

**Bounds:** which window a connection and a tab belong to, from every way to connect or show (connections page, switcher, shortcut, template, link, agent) to the last window closed: restoring workspaces and tabs, moving a connection to another window, tabs in windows of their own, disconnecting, quitting and a crashed page. Not part: opening, holding and closing the sessions (connection-sessions), locking and unlocking (write-path; here only that a move keeps the state).

**Start at:** `ConnectionHub`, `ConnectionScope`, `ShellWindow`, `ShellController`, `AppWork`, `WorkspaceManager`, `WorkspaceLifecycle` (`.Connections`, `.Windows`, `.Satellites`), `TabSatellites`, `SatelliteShell`, `ExitGuard`, `LostWork`, `LeaveDialog`, `DialogHost`; in the host `WindowHost`, `ShellHostWindow`, `WebViewCrashGuard`, `App.xaml.cs` (`SessionEnding`, `OnExit`).

**Read first:** `docs/architecture.md` 1.1 and 1.2; rules `connections.md`, `ui-windows.md`, `app-host.md`; ADRs 0005, 0008, 0064, 0065, 0066, 0073.

**Size:** about 9,000 lines in full plus about 1,000 of named members of the shared files (2026-12-22).

**Invariants** (confirmed by the user on 2026-12-22):
1. Uncommitted work never disappears silently: whoever closes a tab, window or the app asks first, or says what is lost.
2. A connection belongs to exactly one window and a tab stands in exactly one place; an action, dialog or notice reaches the connection it was meant for, also after an `await`, a move or a reconnect.
3. Protection is never loosened on the way. Only the user unlocks a workspace; it stays unlocked until it is locked, closed, disconnected or reconnected, also across a move to another window (ADR 0008, 0065). An open connection whose environment is marked as production is protected at once; a change to another environment, or read-only set later, applies with the reconnect that is offered (ADR 0064, `connections.md`).

**Angles:** WL lifetimes and resources (instead of data), WS state and races, WG ownership and guards (outside sources: links, agents, imported connections, workspace, settings and window files, texts from the database), WT tests.

## read-path (Leseweg)

**Bounds**: the rows of a table tab, from every way to set what is read (filter bar, SQL condition, preset, link, cell menu, foreign key jump, linked tab and detail pane, sort click, time travel, restored tab) through the statement and its binds to the shown cell, and back into row count, footer and tab header. Including loading further blocks, reload, count, cancel, errors, a watched tab, pending changes laid over the read rows, the highlighting of an audit table, and the menus and dialogs that keep rows while the tab reads anew ("Set value", LOB editor, cell menu). Not part: results of the SQL editor and the LINQ console, copy and export (each a flow of its own later), display names, enum labels and counts at foreign keys, whole LOB values, data diff and restore, how a change is written or read back (write-path), opening and losing sessions (connection-sessions), what an agent may read (only that its filters take the same way).

**Start at:** `RowFilter`, `FilterRules`/`FilterCondition`, `ValueInput`, `DateRange`, `PastedList`, `WhereCondition`, `FkNavigation`, `FkLink`, `QueryBuilder` (without `.Design`, `.Diff`), `IDataAccess`/`OracleDataAccess` (page, count, `ReadRow`, `ReadValue`, `AsOf`), `OracleTypeMapper`, `OracleParameters`, `CellFormatter`, `RowBlocks`, `RowWatch`, `Snapshots`; in the UI `TableTab` (filters, condition, link, sorts, load state), `TabView` (apply, refresh, condition), `FerretGrid` (`GetRowsCoreAsync`, refresh, columns, watch), `GridBase`, `GridBridge`, `PageLoads`, `GridRows`, `CellFilters`, `TabLink`, `DetailPane`, `WatchRunner`, `FilterBar`, `ConditionBar`, `ValuePicker`, `TabFooter`, `grid.js` (datasource, sort, `renderCell`).

**Read first:** `docs/architecture.md` 1.4 and 1.5; rules `oracle.md`, `ui-grid.md`, `flashback.md`; ADRs 0006, 0048, 0049, 0062, 0063, 0069, 0072.

**Size:** about 8,200 lines in full plus about 1,800 of named members of the shared files (estimate, 2026-12-23).

**Invariants** (confirmed by the user on 2026-12-23):
1. The grid holds exactly the rows the applied filter, sort order and point in time mean: none missing, none twice, none extra, also across blocks. Exception: without a read-only snapshot blocks can come from different moments, when others commit in between; when a snapshot was replaced while scrolling, the footer says so.
2. A cell shows the value of the database, or it can be seen that it does not (NULL, preview, cut off, type only, pending change). Never silently another value, and no single value makes a row or table unreadable. Exception: TIMESTAMP(8/9) shows seven digits.
3. What the tab says about its rows – filter, sort order, count, "all loaded", time – belongs to the rows that are shown. An input that cannot be applied is refused with a message, never read as something else.
4. The last request wins: a late block, count or watch round of an older one changes nothing. After an error or a cancel the tab says so and can be loaded again; every read can be cancelled.
5. Reading changes nothing: only through the read guard, with values as binds and names checked against the schema (exception: the SQL condition the user writes, ADR 0049), always in the session the tab belongs to (its workspace's; time travel in the read session, a watched tab in the watch session), and pending changes survive every reload. No value reaches the log on Prod.

**Angles**: RD data (1, 2), RS state (3, 4), RG guards (5; outside sources: links, presets, clipboard, workspace files, agents' filters, the SQL condition, names and values from the database), RT tests.

## sql-run (SQL-Editor und LINQ-Konsole: vom Start bis zum Ergebnis)

**Bounds:** from every way to start statements in a SQL or LINQ tab (key, button, selection, script, "Run without COMMIT", start from a cell, the button below a LINQ write) through splitting, kind, variables and their types, checks and confirmation to the statement on the workspace's session, and back into result, output, messages, error marker, history, reloaded tabs and schema. Including how text and variables get into the tab (typed, script file and its header, history, SQL the app or an agent opens), scripts that stop halfway, cancel, later pages, sorting, "Load all rows", kept results, and the DDL way of the editor down to Oracle. For LINQ: from the code to the SQL and parameters the helper process hands over. Not part: completion, hover, hints, name markers and formatting; saving script files; the explain plan; copy and export; labels, enum texts and jumps from the origin of a column; starting, restarting and ending the helper process; how a write is tracked, undone and committed (write-path); opening and losing sessions (connection-sessions); designer, comparison and rollout, which only share `StatementRunner`; what an agent may read (only that its scripts bind the same way).

**Start at:** `SqlSplitter`, `SqlTokenizer`, `SqlClassifier`, `SqlAnalysis`, `SqlScript`, `SqlScriptPlan`, `SqlBinds`, `SqlBindLists`, `SqlPlSql`, `SqlDmlTarget`, `SqlDetailReads`, `SqlResultOrder`, `ScriptRun`, `ScriptTargetRun`, `ScriptCellLaunch`; `LinqStatements`, `LinqConsoleHost`, `LinqConsoleService` (run and cancel), `LinqProtocol` and, in the ModelHost, `LinqConsole`, `CommandCapture`, `ContextFactory`, `ScriptGuard`; `OracleDataAccess.ReadSqlAsync`, `OracleDataEditor` (execute, PL/SQL, DDL), `OracleSession` (`StatementGuard`, `.PlSql`, `ExecuteDdlAsync`), `WorkspaceManager` (the four ways); in the UI `StatementRunner`, `SqlRunEnd`, `ResultShelf`, `HeldRows`, `ResultOrder`, `RowOrder`, `SqlTab`, `LinqTab`, `SqlRun`, `SqlView` (run, confirmation, results), `LinqView`, `ResultPane`, `SqlResultGrid`, `ResultFooter`, `ResultHeader`, `RunProgress`, `PlSqlOutput`, `WriteOutcome`, `SqlVariablesEditor`, `RunSlot`, `SqlStart`, `ResultRows`; at the edges `shortcuts.js` (keys outside the editor), `ValueInput`, `OracleParameters`, `TriggerDdl`, `ErrorReport`/`ErrorDialog`, `TabFrame` ("Reload").

**Read first:** `docs/architecture.md` 1.4 and 1.6; rules `ui-statements.md`, `oracle.md`, `oracle-transactions.md`, `ddl.md`, `ui-monaco.md`, `clr-model.md`; ADRs 0006, 0011, 0014, 0019, 0021, 0046, 0053.

**Size:** about 8,800 lines in full plus about 2,300 of named members of the shared files (2026-12-23).

**Invariants** (confirmed by the user on 2026-12-23):
1. What runs is exactly what the user started: the statements of the text at that moment, each whole, in order and once, with the values and types their variables show. What is typed meanwhile changes nothing. What cannot be decided is refused before the first statement runs. Exception: a script that only reads runs with text binds when the column types do not come in time, and says so.
2. Every statement takes the way of its kind with that way's guard: a locked workspace only reads, and nothing is written before a DDL statement of the same run. What needs a confirmation (DDL and UPDATE/DELETE without WHERE always, every write on Prod, in the LINQ console every write) runs only after it, and exactly what it showed. The helper process only translates, it never reaches a database. Known limits: ADR 0011 (no sandbox), 0014 (functions with an autonomous transaction), 0053 (dynamic SQL).
3. One run at a time per tab, and each can be cancelled. After the end, an error, a cancel or a partial success the tab says what ran, what did not, what stands in the transaction and what is committed – and tabs, schema and transaction display follow, also after an unexpected exception.
4. A result shows the rows of its own statement and run: columns, values, order, row count and "all loaded" belong together, and a value cut off can be seen to be. A later run, a sort or another chosen result never mixes them. Exception: later pages run the query again, so commits of others can shift them; kept and fully loaded rows stay as they were read.
5. No password reaches log, history or messages; on Prod no bind value reaches log or history and no literal the log.

**Angles:** QD data (1, 4), QS state (3), QG guards (2, 5; outside sources: script files and their header, SQL from agents, the traced app and the server load, workspace and history files, the user's C# project and its answers, error texts and `DBMS_OUTPUT` from the database), QT tests.

## table-design (Tabellen-Designer und Rollout)

**Bounds:** from every way to change the structure of a table in the interface ("Edit" in the columns and constraints views, new table, "Create constraint", "Create audit …", "Create index …") through draft, checks, counts and DDL steps to the confirmation, the run on the workspace's session and the changed table – and back into designer, tab, schema cache and the offer for other connections. Including the rest of a draft after a run that stopped halfway, the audit table and trigger that go along, the script as shown, copied, saved and opened in the SQL editor, and the whole rollout: targets, check, unlocking, confirmation, run, locking again, remembered choice. Not part: schema comparison, synonyms, grants and views, which only share `DdlDraftPanel` (a flow of their own later); how an audit template is read, edited and assigned, and the audit status outside the designer (only that what it yields takes the way of the plan); DDL typed in the SQL editor and what the schema path accepts (sql-run); opening and losing sessions (connection-sessions); moving windows and leaving with a draft (connection-windows); changes and entities written into the C# project.

**Start at:** `TableDesign` (`.Constraints`), `TableDraft`, `ColumnChange`, `OracleDdl`, `DdlStep`, `DdlScript`, `TriggerDdl`, `DdlOwner`, `OracleTypes` (`ChangeOf`, `IsWidening`), `IndexDesign`, `IndexAdvice`, `ForeignKeyTargets`, `Tablespaces`, `AuditPlanner`, `AuditLoader`, `TableRollout` (`Stand`), `DesignProgress`, `OracleSchemaReader` (columns, constraints, indexes); in the UI `TableDesigner`, `TableDesignerDraft` (`Rebase`, `TakeOverReplacement`), `DesignerSession`, `FirstRun`, `DesignColumn`, `ExistingConstraint`, `NewTableView`, `IndexesView`, `IndexDraftEditor`, `DdlDraftPanel`, `DdlConfirmDialog`, `RolloutService`, `RolloutPlanner`, `RolloutDialog`; of the shared files `StatementRunner` (`RunDdlAsync`, `DdlAsync`, `FinishAsync`), `WorkspaceLifecycle` (`RefreshSchemaAsync`, `OpenTransactionOf`, `OtherWriters`, `CanExit`, `LockAgainAsync`), `OracleDataEditor` and `OracleSession` (their DDL members), `SchemaCache` (`WhenCheckedAsync`, details), `ConnectionGroupState` (remembered targets), `ColumnsView` (designer, offer), `TableTab` (`Designer`, `Rollouts`, `IndexDraft`, `UseStructure`), `NewTableTab`, `AuditTemplate` (names, trigger text).

**Read first:** `docs/architecture.md` 1.6; rules `ddl.md`, `oracle-transactions.md`, `ui-statements.md`; ADRs 0019, 0020, 0021, 0061.

Entry points easily missed (review 3.83.0): commit or rollback in a tab with an old structure (`DropStaleStructure`), a table dropped elsewhere (`RemoveVanishedTabs`), a view built anew during a run, a target reconnecting by itself, "Run on …" from a second window.

**Size:** about 9,100 lines in full plus about 1,400 of named members of the shared files (estimate, 2026-12-24).

**Invariants** (confirmed by the user on 2026-12-24):
1. The DDL says exactly what the draft shows: every change once, in an order Oracle takes, and nothing the user did not draft. What goes along (index of a foreign key, renamed index, audit table and trigger) can be seen before the run. After it, the table is as the draft showed it.
2. What Oracle would refuse for certain is a problem before the first statement; what can fail or change values is a warning, and so is what could not be read or counted – never taken for "fine". Exception: what others change in the table between check and run only shows as Oracle's error.
3. What runs is exactly what the confirmation showed: these statements, on this connection and workspace, once. It runs only through the schema path, never in a locked workspace, and an open write transaction is rolled back only if the confirmation said so. A plan that is no longer the one shown does not run.
4. DDL cannot be taken back, so after the end, an error, a cancel or a partial success designer, tab, schema and dialog say what ran and what did not. The rest holds only what is still missing, nothing runs twice, and a draft never disappears silently.
5. Another connection gets the intent, not the script: only what the change touched, planned against its own table, data, tablespaces and audit template. What does not fit there is a conflict or a named difference, never silently dropped. The source's own table is never a target, and extending or changing is told by the user's rule (ADR 0061).
6. The rollout runs only on ticked and confirmed targets, one after the other, the source first; without its success no target starts, and a failure stops only its own target. A remembered choice only ticks. Only the user unlocks; what was unlocked from the dialog is locked again after the run or on closing.
7. Names, comments and values from the user, the dictionary or another connection reach the DDL only quoted or as literals; only expressions (default, check, virtual column) and the trigger of a template are SQL, and each stays one statement. On Prod no literal of the DDL reaches the log.

**Angles:** DD data (1, 2, 5), DS state (4; of 3 and 6: stale plans, two runs at once, cancel), DG guards (3, 6, 7; outside sources: names, defaults, comments and conditions from the dictionary, also of other connections, audit templates, the C# model's relationships, remembered targets in `connection-groups.json`, error texts from the database), DT tests.

## schema-compare-audit (Schema-Vergleich und Audit)

**Bounds** (confirmed by the user on 2026-12-24): two ways to hold a schema against a pattern and to bring it in line. *Comparison:* from the sides chosen on the page (or a saved comparison) through the snapshot of each side to matrix, filters, definition dialog and Markdown, and on through the choice of objects to the DDL proposal, its run on the target or in the SQL editor, and the target read again. *Audit:* from the template of a connection (own file, group, settings, built-in) through parsing, names and state of the audit table and trigger to the audit line, the plan and its trigger text, and on the reading side to the relationships and names an audit table takes from its base table and the highlighted changes in the grid. Not part: the designer around the audit plan and the rollout (table-design; here only that they ask for the right template and state), "Since your last visit" and the schema history (WP-47, WP-120; they only share the snapshot and `SchemaDiff`), synonyms, grants and views, which only share `DdlDraftPanel`, opening and losing the comparison's sessions (connection-sessions), what the schema path accepts and the SQL editor's run (sql-run), the blocks of the grid (read-path), the C# model report.

**Start at:** `SchemaCompareLoader`, `OracleSchemaReader.Snapshot`, `SchemaSnapshot`, `CompareDefinitions`, `SchemaDiff`, `SchemaComparison`, `SchemaDdl`, `DdlWriter`, `CompareExport`, `ComparisonStore`, `ColumnChange`, `OracleDdl`, `DdlScript`, `DdlStep`, `ViewText`; `AuditTemplateSource`, `AuditTemplates`, `AuditPattern`, `AuditTemplate`, `AuditLoader`, `AuditPlanner`, `AuditStatus`, `AuditView`, `TriggerDdl`, `CachedFileRead`; in the UI `SchemaCompareService`, `SchemaComparePage`, `SchemaDdlDialog`, `ViewDefinitionDialog`, `DdlDraftPanel`, `DdlConfirmDialog`, `AuditStatusLine`, `AuditStatusSummary`, `AuditDesignRules`, `AuditRead`, `AuditSettings`, `AuditTemplateCheck`, `AuditGroupTemplates`, `GridAuditChanges`; of the shared files `OracleTypes` (`ChangeOf`, `FitOf`, `Widened`, `IsComparable`, `TryParse`), `SchemaCache` (`LinksOf`, `AuditBaseOf`, `RefreshAuditTemplate`), `QueryBuilder.BuildAuditChanges`, `OracleDataAccess.ReadAuditChangesAsync`, `TablePresentation` (`columnsOf`), `FerretGrid` and `TableDesigner` (their audit members), `StatementRunner` (`RunDdlAsync`, `DdlAsync`), `ConnectionGroupRename`, `ConnectionImportPlan` and `ConnectionDialog` (template path).

**Read first:** `docs/audit-templates.md`, `docs/architecture.md` 1.6; rules `ddl.md`, `oracle.md`, `oracle-transactions.md`, `ui-statements.md`; ADRs 0019, 0021, 0036; protocols WP-20, 26, 51, 63, 82, 83.

Entry points easily missed (review 3.83.0): a profile edited while its connection stays open ("Later"), a user who is not the owner of the schema, a second target while the first is read again, a second window on the comparison page, F5 or DDL from another tab while the audit line stands, the template file asked for while rendering.

**Size:** about 8,600 lines in full plus about 1,000 of named members of the shared files (estimate, 2026-12-24).

**Invariants** (confirmed by the user on 2026-12-24):
1. The matrix shows every difference of what the comparison covers and none that is not one: a cell is the definition of its own side, in its own column. What was not read, is cut off or unknown never counts as alike. Exception, by decision: comments, storage, tablespaces and names Oracle generated do not count, renamed constraints and indexes are only named.
2. The DDL proposal makes the chosen objects of the target like the reference, in an order Oracle takes, and nothing else. What would lose data or needs a decision (dropping what the reference lacks, a rename, a type `MODIFY` cannot change, a materialized view built anew) is only a comment with its reason, never a statement that runs; what can fail or lose something else is warned about. Exception, by decision of the user (2026-12-24): `TIMESTAMP` → `DATE` runs although it cuts fractions of a second, with a warning in the confirmation.
3. What runs is exactly what the confirmation showed, on the side chosen as target, once, through the schema path and never in a locked workspace; a run asked for on one target never carries over to another. After the end, an error or a cancel the target is read again before anything else is proposed, and the dialog says what ran.
4. The state on the page belongs to its sides: a late, cancelled or failed read changes neither the matrix nor the choice of other sides, and never looks current. A saved comparison opens as it was saved, and a file that could not be read is never overwritten.
5. The template that counts is the connection's own – file, group, settings, built-in, in that order. One that is missing or broken is reported and never skipped for the next, and everyone who asks (line, designer, rollout, grid) means the same audit table and trigger.
6. An audit line that says "up to date" is right: the trigger is valid, on, on this table and writes every column the template covers, and no value makes DML on the base table fail or is cut off silently. What could not be read is not "none" and not "up to date".
7. The audit plan keeps the history: no column and no value of an audit table goes, types only grow, and a trigger is switched on only once it compiled. The trigger is exactly one statement from the template, with names, types and comments of the table as identifiers or literals and never as code.
8. An audit table reads like its base table, but nothing takes that for the database's own: copied relationships only on the reading ways, marks only on cells that differ from the version before of the same base row, and a slow or failed query never blocks or empties the grid.
9. Foreign text (dictionary of any side, template file, saved file) reaches SQL only quoted, as a literal or as the one statement it is meant to be; view texts and expressions are SQL and each stays one statement. Reading only reads, and on Prod neither values nor literals reach the log.

**Angles:** AC comparison data (1, 2: snapshot, difference, proposal), AA audit data (6, 7, 8: template, plan, trigger, versions; a second data angle, because the two halves share little), AS state (3, 4, 5: late answers, two actions at once, cancel, partial success, changed template), AG guards (3, 9, and 7 for the trigger text; outside sources: names, defaults, conditions, comments and view texts from the dictionary of every side, template files, `comparisons.json`, template paths from settings, groups and imported profiles, error texts from the database), AT tests.

## copy-export-restore (Kopieren, Export, Datenvergleich und Wiederherstellen)

**Bounds** (confirmed by the user on 2026-12-24): rows that leave their grid, and rows that come back from another place or time. *Out:* from every command that copies or saves values of a table tab or a query result (Ctrl+C, "Copy as table", cell and column menu, marked cells and columns, export matrix, all rows) through the rows it means – selected, loaded, read again – to the text on the clipboard or the file: tab-separated, HTML, Markdown, CSV, Excel, INSERT, value lists. Including progress, cancel, limits and what the notice says. *Across:* "Copy to another connection" from the selected rows (cell menu, record diagram) through collected parents and children, the check against the target and the conflict modes to the one write in the target's transaction. *Back in time:* the data diff from its start point through comparison and result to rows set back as pending changes, and a chosen time turned into a point that belongs to its database; the history of a row (WP-124) from its command to the versions shown. Not part: rows as C# and LINQ (code generation), the exports of connections, model, schema comparison and server load, links; what a grid reads and shows (read-path, also a time travel tab once its point is found) and what a query returns (sql-run); how pending changes are flushed, undone and committed (write-path; here only that the copy is one write and that set-back rows are ordinary pending changes); pasting; opening and losing sessions (connection-sessions); the record diagram itself.

**Start at:** `RowExport`, `DelimitedExport`, `ExportNotation`/`ExportWarnings`, `XlsxExport`, `ExportColumn`, `PresentedExport`, `InsertExport`, `CopiedTable`, `MarkdownText.Cell`, `ColumnValues`, `CellValues`, `AtomicFile.WriteExportAsync`; in the UI `ExportMatrix`, `ExportActions`, `AllRowsExports`, `CellCopies`, `ColumnValueCopies`, `BackgroundReads`/`BackgroundRuns`, `ExportStatus`, `AllValueChips`, `MarkedCellsMenuItems`, `ResultMenu`; in the App `ClipboardService`, `FileSaveService`. `SubgraphCopyDraft`, `SubgraphCopyDialog`, `CopyTargets`, `RowTraversal`, `RowGraph`, `KeyGroups`, `SubgraphCopyPlanner`, `SubgraphCopyPlan`, `ColumnMapping`. `QueryBuilder.BuildDiff`, `DataDiff`, `DataDiffErrors`, `DataRestore`, `ChangeTracker.Restore`, `TimePoints`, `TimeChoice`, `RowHistory`, `RowHistoryRows`, `RowHistoryDialog`, `WorkspaceLifecycle.DataDiff`/`.TimeTravel`/`.PendingImport`, `DataDiffTab`, `DataDiffView`, `DataDiffRows`, `TimePointDialog`. Of the shared files `QueryBuilder` (`BuildSelectAll`, `BuildColumnValues`, `BuildRowsByKeys`, `ProjectionOf`), `OracleDataAccess` (reads of all rows, by keys, diff, point), `OracleSession.Streaming`, the array-bound `ExecuteNonQueryAsync`, `OracleDataEditor.CopyAsync`, `DmlBuilder.InsertBatch`, `WorkspaceEditing.CopyAsync`, `ReadSession`, `FerretGrid`/`SqlResultGrid` (their copy members), `grid.js` (Ctrl+C), `LobEditorDialog` (save).

**Read first:** `docs/architecture.md` 1.4 to 1.6; rules `ui-menus.md`, `ui-statements.md`, `flashback.md`, `oracle.md`; ADRs 0028, 0029, 0032, 0047, 0048, 0072, 0079; `docs/backlog/export.md`.

**Size:** about 7,800 lines in full plus about 1,800 of named members of the shared files (estimate, 2026-12-24).

**Invariants** (confirmed by the user on 2026-12-24):
1. What leaves the app is exactly the rows and columns the command names, in the grid's order: none missing, none twice, none extra – selected and marked rows with their pending changes as shown, all rows as the session sees them. What is left out, cut off or refused is said, and a cut result never looks complete.
2. Every value arrives as it is, in the notation of the format, or a warning names what was lost. NULL is empty in text and Excel (by decision not told from an empty text). In Excel, HTML, Markdown and INSERT no value becomes a formula, markup, another cell or code; in CSV and tab-separated text a formula stays as it is (decision of the user, review 3.31.0 A38).
3. An INSERT script runs on Oracle as it stands and gives the rows it names; what it cannot give (preview of a LOB, new keys) it says itself.
4. A file is whole or not there, and an existing one stays as it was until then. Every read in the background can be cancelled, ends with a notice, and neither blocks another workspace nor lets a write or commit slip into its rows.
5. A copy to another connection writes exactly what the preview showed: these rows and values, parents first, on this target, and overwrites only what the user chose to overwrite. It is one write – whole or not at all, taken back in one step, never committed – and only in a workspace that may write. What cannot arrive as it is, is said before.
6. A comparison shows every committed difference since its start point in the compared columns, each with the values then and now, and nothing else. What is not compared, cut off or uncertain is said. Known limits (ADR 0047): a CLOB beyond its first 200 characters at the same length, a BLOB of the same length, a start point some seconds early.
7. A point in time belongs to its database; one that does not is dropped, never read as another time. Rows set back become exactly as they were then, only as pending changes, never over the user's own pending work and never silently over what changed after the comparison; what cannot be set back is counted.
8. Reading takes the read guard with values as binds and names checked, on the session it belongs to. No value reaches the log on Prod, no row value a saved file of the app, and nothing runs on another connection or workspace than the one shown.

**Angles:** ED data out (1, 2, 3), ER data across and back (5, 6, 7), ES state (4; of 1, 5 and 7: stale choices, two actions at once, cancel, silent VPN), EG guards (8; outside sources: values, names and comments from the database, sheet and file names, the clipboard, the saved start point in the workspace file, the target connection's schema), ET tests.

## clr-model (C#-Modell und Verwendung im Code)

**Bounds** (proposal, not confirmed): *Model:* from linking a project or model file to a connection, through finding its build, the copy it runs from, the helper process that reads the model, cache and model file, to the model laid over the schema, and from there to every name, type, enum text, relationship and mismatch the app shows; and how all of that follows a new build, another link, DDL, a reload of the schema and the end of the connection. Including "Rebuild" and "Build projects". *Usage:* from the solution of the linked project through its built assemblies and PDBs to the places on a column, table or statement, "unused", "filtered without index" and origin in code; work clones, the branch beside them and opening a place in the editor. *Helper processes:* starting, restarting and ending them, also the LINQ console's. Not part: what a LINQ run executes (sql-run), generated C# and changes to the project (code-write), attaching to a running app, how a cell shows or takes a value once its mapping is known (read-path, write-path).

**Start at:** `ClrModelManager`, `ClrModelMapping`, `ColumnTypeCheck`, `ValueTable`, `TablePresentation`, `ModelTableSignatures`; `BuildOutput`/`BuildOutputLocator`, `BuildOutputShadow`, `BuildOutputWatcher`, `ModelHostRunner`, `DotNetCli`, `ChildProcesses`, `ModelCache`, `ModelFile`, `ModelFileCheck`, `ModelExport`; in the ModelHost `Program`, `ModelReader`, `ContextFactory`; `LinqConsoleHost` (start and end), `LinqConsoleService` (start, stop), `LinqConsoleRestart`; `CodeUsageService`, `CodeUsageBuilder`, `CodeUsageIndex`, `IlUsageScanner`, `AssemblyMethods`, `MethodSource`, `CodeOriginFinder`, `SolutionFile`, `GitFolder`, `WorkClones`, `WorkCloneMapping`; in the UI `PresentationService`, `CodeUsageRows`, `CodeUsageOpener`, `CodeOriginRows`, `ModelPage`, `UsageView`, `UsageBuildNote`, `WorkCloneDialog`; in the App `CodeEditorLauncher`, `ChildJob`.

**Read first:** `docs/architecture.md` (C# model); rules `clr-model.md`, `code-usage.md`; ADRs 0009, 0010, 0016, 0030, 0037; `docs/backlog/clr-model.md`.

Entry points easily missed (review 3.84.0): `BeginReconnect` (raises `Changed` on the UI thread), `SchemaAfterConnect`, a new target framework, another DbContext of the same project, the connection dialog while typing (`PathProbe`), the table designer and the agents as readers of the index, the model in quick search, SQL hints and audit tables.

**Size:** about 11,300 lines in full plus named members of the shared files (2026-12-25) – above the guide of 10,000. Usage in the code could become a flow of its own (proposal, not confirmed).

**Invariants** (proposal, not confirmed):
1. What the app shows of the model is what the build of the linked project says for this table and column: names, types, enum texts, relationships. What does not match the schema is said, and nothing is guessed silently.
2. Model, relationships, usage, console and page always belong to the same link, build and connection. An older load never replaces a newer one, a failed one keeps the last good model and says so, and after a new build, DDL or another link nothing old stays without a hint.
3. "Unused" and "no index" are said only when it is certain; what could make it wrong (project not built, stale, not readable, no PDB) is said. Every place leads to the right file and line, in the clone the user works in.
4. The user's project is only read: no build is blocked, no file of it changed or deleted, nothing built without asking, and no code of it ever reaches a real database.
5. Every helper process ends with its console, connection or the app, its copy is let go, and neither the UI thread nor another connection waits for it.
6. Files from outside (model file, build output, solution, PDB, Git folder) cannot run code beyond what linking a project means, reach paths elsewhere, or break the app when damaged.

**Angles** (proposal, not confirmed): MD data (1, 3), MS state (2, 5), MG guards (4, 6; outside sources: model file, deps.json and runtimeconfig, answers of the helper process, solution and project files, assemblies and PDBs, `.git`, settings of work clones), MT tests.

## code-write (C#-Code erzeugen und ins Projekt schreiben)

**Bounds** (proposal, not confirmed): *Generated:* rows as C# objects and `HasData`, filters and relationship filters as LINQ, the query from the relationship diagram, an entity or property from a table – from the command to the text on the clipboard, in the LINQ console or in a preview. *Written:* from a column, table or mismatch through the plan of changes, preview and diff to the files in the work clone, and what happens when something changed meanwhile. Including the report page as the place where mismatches start. Not part: reading the model and the usage (clr-model), running LINQ (sql-run), DDL.

**Start at:** `CSharpCode`, `CSharpRows`, `LinqFilter`, `QueryCode`, `QueryCodeStyle`, `EntityCode`, `PropertyCode`; `CodeTarget`, `CodeProject`, `ProjectStyle`, `CodeFile`, `CodeScan`, `EntityCodeChanges`, `ConfigurationSites`, `NewEntityCode`, `ColumnChanges`, `ModelDrift`, `LineDiff`, `CodeChangePlan`, `CodeChangeWriter`; `ModelReport`, `ReportExceptionSource`; in the UI `ProjectCodeChange`, `ProjectCodeChangeView`, `QueryDesignEditor`, `QueryDesignPanel`, `LinqMenu`, `ReportPage`.

**Read first:** rules `code-edit.md`, `clr-model.md`; ADRs 0040, 0050 and those `code-edit.md` names; protocols of WP-15, WP-23, WP-41, WP-69, WP-98, WP-104.

Entry points easily missed (review 3.84.0): the object menu into the LINQ console (`ObjectMenuFacts.LinqOf`), "read a child once" in the diagram, the designer's C# tab (preview only, `TableDesigner.PropertyLines`), the entity preview after a new table, copying suggestions (`PropertySuggestions`), `WorkCloneDialog` as the source of the target, writing the file of report exceptions.

**Size:** about 8,300 lines in full plus named members of the shared files (2026-12-25).

**Invariants** (proposal, not confirmed):
1. Generated code compiles in the user's project (or says what is missing) and means exactly what the grid, filter or diagram showed: the same rows, values, NULLs and order; what cannot be expressed is left out visibly, never changed silently.
2. No text from the database, a filter, a name or a model file becomes code: literals, identifiers and comments are escaped for their place.
3. Only the files and lines the preview showed are written, exactly so, only in the chosen work clone, and only while they are as they were when it was made. Encoding, line ends and everything else in the file stay. All or nothing, and an error leaves no half-written file.
4. What the tool does not understand (partial classes, other styles, attributes, several contexts) is refused or named, never overwritten or doubled.
5. A mismatch is reported only where model and database really differ in what the project configured, and the change offered for it removes it.

**Angles** (proposal, not confirmed): GD data and meaning (1, 5), GW writing and state (3, 4), GG guards (2, 3 paths; outside sources: names and values from the database, filter text, model file, source files of the project), GT tests.

## outside-input (Eingaben von außen: Agenten, Links, Import)

**Bounds** (proposal, not confirmed): everything another program or person hands to a running FerretSharp. *Agents:* from the pipe and the relay through the MCP server and its tools to what is read, shown, proposed and logged, with release per connection, hidden columns, limits and masking. *Links:* from `ferretsharp://`, the redirect page and the second start through the pipe to the tab, connection and filter that open, and what a copied link holds. *Connections:* import from FerretSharp files, DBeaver, SQL Developer and JDBC URLs, with what happens to their passwords, and export. *Files others write:* scripts, display columns and audit templates in shared folders, only as far as they reach the same sinks. Not part: the model file (clr-model), the traced app, what a read shows once it runs (read-path).

**Start at:** `FerretMcpServer`, `MessageLimitStream`, `AgentTools`, `AgentToolbox`, `AgentConnections`, `AgentRows`, `AgentCallLog`, `AgentUiInbox`; `StatementGuard` and `SqlTokenizer` (the real limit for free SQL); in the App `McpPipe`, `LinkPipe`, `ProtocolRegistration`, `Program`; `TableLink`, `LinkConnectionMatch`, `LinkTargetChoice`, `LinkOpenDialog`, `LinkInbox`, `LinkCopy`, `pages/open`; `ImportFile`, `ImportJson`, the readers in `Core/Connections/Transfer`, `ConnectionImportPlan`, `ConnectionTransfer`, the export; `ScriptFiles`, `ScriptHeader`, `VisibleText`.

**Read first:** rules `mcp.md`, `links.md`, `connection-transfer.md`, `connections.md`, `user-files.md`; ADRs 0025, 0026, 0046, 0058 and those the rules name; `docs/backlog/app-statements.md`.

Entry points easily missed (review 3.84.0): a release, a hidden column or the production flag changed while a call runs; the C# model still loading when a link's tab opens (`FilterPresets.Fit`); a link that comes while another question is open; another window changing connections while the import preview is open (`ConnectionManager.SaveManyAsync`); the password prompt after an import; the update hook that registers the protocol; opening a shared script (`ShellState.OpenScriptIn`).

**Size:** about 7,700 lines in full plus named members of the shared files (2026-12-25).

**Invariants** (proposal, not confirmed):
1. An agent reads only on connections the user released, only through the existing read ways, and sees no hidden column, bind or literal it is not meant to – in no answer, error text, statement or proposal. On production free queries stay closed.
2. Nothing from outside writes, runs a statement that changes something, changes a setting or opens a session without the user's click on what they were shown.
3. A link opens exactly what it names on the connection the user confirms, or says why not; values reach the database as binds, names checked, and a link holds nothing the user was not told.
4. An import shows what comes in before anything is stored; nothing weakens a protection silently (production, read-only, release for agents), a password reaches only the Credential Manager, and a damaged or hostile file costs its entry, not the app.
5. Only programs of the same user reach the pipes; size, time and number of requests are limited, and a broken or hanging client never blocks the app or a user's session.
6. Text from outside is shown as text: no control, reversing or invisible character changes what the user thinks they confirm, and none reaches the log as something else.

**Angles** (proposal, not confirmed): OA agents (1, 2, 5), OL links and pages (2, 3, 5, 6), OI import and files (4, 6), OT tests.

## saved-state (Gespeicherter Stand: Datenordner, Workspaces, Einstellungen)

**Bounds** (proposal, not confirmed): everything the app keeps in its data folder and brings back – workspaces with their tabs, window layout, settings, shortcuts, histories, favorites, presets, comparisons, connections and groups as files – from the change in the UI to the bytes on disk and back after a restart, crash, reconnect or update. Including the start without a reachable folder and the exit that waits for saving. Not part: files in the user's folders beyond how they are read and written (outside-input), what an import brings (outside-input), the caches beyond their being caches, credentials.

**Start at:** `AtomicFile`, `AtomicJsonFile`, `VersionedJsonFile`, `UserListFile`, `HistoryFileStore`, `CachedFileRead`, `InstanceLock`; `WorkspaceStore`, `WorkspaceSaver`, `WorkspaceManager` (attach, detach, save), `Workspace.Normalized`, `WindowLayout`, `UnfinishedExit`; `SettingsStore`, `AppSettingsService`; `ConnectionStore`, `ConnectionManager`, `ConnectionGroupState`, `RecentConnections`, `WorkClones`, `ScriptUsage`, `FavoriteStore`, `FilterPresetStore`, `ComparisonStore`, `SchemaStateStore`; in the UI `ShellState` (`MarkDirty`, `SyncWorkspaces`, `RestoreTab`, `ConfirmLinks`), `ToState` of every tab, `WorkspaceLifecycle.SaveTabs` and `.Connections`, `LostWork`, `ConnectionHub.DisposeAsync`; in the App `Program`, `App.OnExit`, `WindowHost`, `SessionEnd`.

**Read first:** `docs/architecture.md` 1.2 and 1.7; rules `user-files.md`, `ui-settings.md`, `ui-state.md`, `ui-windows.md`; protocols of R4a and R5b.

Entry points easily missed (review 3.84.0): a file that cannot be reached instead of missing (`File.Exists` says no to both); reconnecting while a save fails; relationships that come from a source of their own (C# model, key-named columns, audit template) while tabs are restored – the shell saves right after; the cleanup after a change of the connections (`ConnectionGroups`); the history written after each statement.

**Size:** about 6,000 lines in full plus named members of the shared files (2026-12-26).

**Invariants** (proposal, not confirmed):
1. Nothing the user made is lost silently. A file that is damaged, newer, locked or out of reach is never replaced by an empty or older state, and the user is told.
2. Writes are whole or not at all, and in order: the newest state wins, also with two windows, on exit and during a restore.
3. Restoring brings back what was there, each tab on its connection and workspace; what does not fit now is kept or named, not dropped by the next save.
4. A newer app reads every older file; an older one does not destroy a newer file.
5. No password in any file; histories and workspace files keep what `CLAUDE.md` §2 says about production.
6. A value changed by hand or by another program cannot stop the start, blow up memory, or lead writing or deleting outside the data folder.
7. Saving never blocks the UI thread noticeably.

**Angles** (proposal, not confirmed; the first review had one reader): GF files and order (1, 2, 4, 7), GR restore and state (1, 3), GG guards (5, 6), GT tests.

## relations (Beziehungen: Diagramme, Pfade, Abfrage-Designer, Anzeigenamen)

**Bounds** (proposal, not confirmed): what the app makes of relationships between tables and rows. *Diagrams:* the relationship diagram of a table (expand, groups, kinds of relationship), the ways between two tables, the record diagram with its rows, steps and restored state, their layout and Mermaid text. *Query designer:* from the nodes chosen in the diagram or a way through columns, conditions, order and chosen child to the SELECT, its binds or literals, preview, SQL editor and the text of a view. *Names and jumps:* which columns name a row (file, settings, C# model), planning and looking up the names beside foreign keys in grid, form, results and menus; the jumps from a cell or rows to parents and children with their conditions and counts. Not part: where relationships come from (schema-objects, clr-model), the filter over relationships (read in review 3.84.0 unreleased; here only the shared parts), LINQ from the design (code-write), the copy of a subgraph (copy-export-restore; here only the traversal it shares), the blocks of the grid (read-path), creating the view (schema-objects).

**Start at:** `RelationGraph`, `RelationDiagram`, `DiagramLayout`, `RelationPaths` (`RelationPathSearch`), `PathDiagram`, `RecordDiagram`, `RowTraversal`, `RowGraph`, `KeyGroups`, `RecordKeys`, `RelationMermaid`, `RecordMermaid`, `QueryDesign`, `QueryBuilder.Design`, `FkNavigation`, `FkLink`, all of `Core/Display`; in the UI `RelationsView`, `RelationsDiagramState`, `RelationPathsState`, `RelationPathsPanel`, `RecordDiagramView`, `RecordDiagramState`, `QueryDesignPanel`, `QueryDesignEditor`, `QueryNodeCard`, `QueryNodeEditor`, `DiagramCanvas`, `GridDisplayNames`, `PresentationService`, `FkJumpSection`, `FkJumpItem`, `FkJumpLists`, `FkCounts`.

**Read first:** `docs/architecture.md` 1.2, 1.4; rules `oracle.md`, `ui.md`, `ui-state.md`, `ui-grid.md`, `user-files.md`; ADRs 0022, 0033, 0034, 0040, 0044, 0068; protocols of WP-31, WP-46, WP-60, WP-62, WP-65, WP-69, WP-74, WP-87.

**Size:** about 10,000 lines in full plus named members of the shared files (2026-12-27).

**Invariants** (proposal, not confirmed):
1. A diagram shows exactly the relationships and rows that are there for its options; what is hidden, cut off, unreadable or not followed is said, never shown as "none".
2. The rows behind a jump, a node or a way are exactly the related ones: all columns of a composite key, NULL never matches, CHAR padding, types that differ on both sides, self references in the direction meant. What cannot be compared safely is refused with its reason.
3. The designer's SELECT returns each row of the root table once, with the columns, conditions, order and child chosen; preview, SQL editor and view mean the same query, and what cannot be expressed is said and never silently left out.
4. A name beside a value is the one of the row that value points to; "not found", "failed", "still loading" and NULL look different; names follow writes, F5 and changed display columns.
5. Every answer belongs to its tab, connection, schema and latest question; a late, cancelled or failed read changes nothing else, and a restored diagram or design is what was saved, or says what is missing.
6. Reading stays on the read path of the workspace's session, cancellable and bounded (rows, keys, depth, ways, nodes), and holds up neither the UI thread nor the workspace for long.
7. Foreign text (names, values, display column files, workspace files) reaches SQL only as bind, literal or quoted name, and Mermaid, SVG and page only as text; on production no value reaches the log.

**Angles** (proposal, not confirmed): BD data (1–4), BS state (4, 5, 6), BG guards and load (3, 6, 7), BT tests.

## sql-tools (SQL-Werkzeuge: Skriptdateien, Editor-Hilfe, Formatieren, Explain-Plan)

**Bounds** (proposal, not confirmed): what helps with SQL before and after it runs. *Script files:* the three kinds of folders, listing and watching them, header lines (parameters, targets), opening, saving, saving as and deleting, the conflict with a file changed meanwhile, scripts offered at a cell and the parameter dialog up to the start. *Editor help:* completion, hover, name markers with quick fix, enum hints, header help, and what `MonacoEditor` hands over. *Formatting:* the script cut into statements, the formatter and the check that takes its text back or not. *Results:* which table column a result column comes from. *Plans:* estimated and actual plan, their figures, marks and text. Not part: running statements, binds and variables (sql-run), the guards of agents and `run_script` (outside-input), the filter bar's completion, jumps and names built on the origin of a result (relations), cursors of the server load (app-statements), saving workspaces (saved-state).

**Start at:** all of `Core/Scripts`; `SqlView.Scripts`, `ScriptSaveDialog`, `ScriptSaveDraft`, `ScriptExplorer`, `ScriptTree`, `SqlScriptsPanel`, `ScriptSettings`, `ScriptCellLaunch`, `ScriptTargetSection`, `ScriptParamsDialog`; `SqlCompletion`, `SqlNames`, `SqlNameMarkers`, `SqlSchemaHover`, `SqlEnumHints`, `SqlDetailReads`, `MonacoEditor`, `monaco.js`; `SqlFormat`, `SqlFormatting`, `sqlFormat.js`, `SqlCode`, `SqlViewer`; `SqlResultOrigins`, `SqlResultSources`; `ExecutionPlan`, `OraclePlans`, `OracleSession.Explain`, `PlanDialog`, `PlanTable`, `CursorDetails`; the shared base `SqlTokenizer`, `SqlSplitter`, `SqlAnalysis` as far as these use them.

**Read first:** `docs/sql-scripts.md`, `docs/architecture.md` 1.8 and 3; rules `ui-monaco.md`, `user-files.md`, `oracle.md`; ADRs 0012, 0014, 0046, 0051, 0070, 0071; protocols of WP-14, WP-17, WP-48, WP-77, WP-84, WP-89, WP-108, WP-111.

**Size:** about 8,500 lines in full plus named members of the shared files (2026-12-27).

**Invariants** (proposal, not confirmed):
1. A script file holds what the user saved, whole or not at all, in its encoding and line breaks; a change by someone else is never overwritten or deleted without asking, and lines the app does not know stay.
2. Nothing is read, written or deleted outside the script folders, never through a link; what a folder of others holds is shown and started only as text the user sees.
3. The tab, its link to the file and "changed" are true after opening, saving, saving as, failing, closing and restarting; no text of the user is lost on the way.
4. Formatting never changes what a statement does: same tokens, same cuts between statements, comments, hints and literals untouched; otherwise the text stays and that is said.
5. Completion, hover, markers and hints name what Oracle would resolve or say nothing: no warning on a right name, no insert that means something else, right quoting and case.
6. A result column names a table column only if it is certain, and a plan shows the plan and figures of exactly that statement and run.
7. Help while typing never blocks typing, reads the dictionary only within its limit and never shows an answer to an older text at a wrong place; watching folders over a share stays bounded.

**Angles** (proposal, not confirmed): TF files, state and guards (1, 2, 3, 7), TE editor help, formatting, origins, plans (4–7), TT tests.

## app-host (App-Host: Start, Fenster, WebView, Updates, Ende)

**Bounds** (proposal, not confirmed): everything the WPF host does around the shell. From the process start (Velopack hooks, arguments, instance lock, second start, link, `--mcp` relay, restart) over the native windows and their WebView2 (settings, navigation, crash, theme, place on the monitors) and the host's services (dialogs, clipboard, editor, Explorer, credential store, protocol registration, pipes, watches) to updates and the end of the process, also by Windows. Not part: which window a connection belongs to and what the exit question asks (connection-windows), closing the sessions (connection-sessions), the content of links and the agents' tools (outside-input), the files of the data folder (saved-state), the release workflow except as the source of updates.

**Start at:** `Program`, `App.xaml.cs`, `WindowHost`, `HostPage`, `ShellHostWindow`, `SatelliteHostWindow`, `WebViewCrashGuard`, `SessionEnd`, `VelopackUpdater`, `LinkPipe`, `McpPipe`, `RunningInstance`, `ProtocolRegistration`, `WindowTheme`, `ChildJob`; `UI/State/Host/`; `UpdateState`, `ReleaseNotes`; `ExitGuard`, `CrashedPages`, `NativeExit`; `InstanceLock`, `CommandLine`, `WindowLayout`, `UnfinishedExit`.

**Size:** about 5,700 lines in full (2026-12-27).

**Read first:** rules `app-host.md`, `ui-windows.md`, `build-release.md`; `docs/release.md`; ADRs 0024, 0026, 0043, 0054, 0065, 0066, 0073; the source of the WebView fork for what it does with navigation, new windows and errors.

**Invariants** (proposal, not confirmed):
1. A start shows a window, hands over to the running instance, or says why not – also with a link, an unreachable data folder, a missing WebView2 runtime, or an instance that is just ending.
2. The end loses nothing and leaves nothing behind: no process, pipe, lock or half-written file; every wait has a limit, and together they stay below what a second start and the updater wait.
3. A dead page is noticed and loaded anew or reported; loading anew costs only what the page alone held, and never happens by accident.
4. Updates come only from the project's own releases, install only on the user's click and after the question about open work, and a failed one can be overcome from within the app.
5. A window appears visibly, on the monitor and in the size it was remembered with – also with different scales or a monitor that is gone.
6. Nothing from outside gets in unchecked (arguments, pipes, dropped files), only checked addresses leave the app, and no program starts from outside data.
7. Secrets stand only in the Credential Manager; the log and every file of the host, the WebView2 folder included, hold no values.

**Angles:** one agent for all; with several: AS start and end, AW WebView and windows, AG guards (arguments, pipes, navigation, drop, processes, update source), AT tests.

## settings-keys (Einstellungen und Tastenkürzel)

**Bounds** (proposal, not confirmed): *Settings:* from the settings page, a switch elsewhere or a hand edit of `settings.json` to every place that reads the value – in every window, open tab and background service, now and after a restart – with search, texts, defaults and ranges. *Keys:* from the key event to the one action it runs: recording, conflicts, global keys, those of the grid, the form, Monaco and the browser, keys of connections, the window of a tab, and every place that shows a key. Not part: how the file is written and kept (saved-state), what an action does once it runs, updates and release notes, command-line arguments, what agents may read (outside-input).

**Start at:** `AppSettings`, `AppSettingsService`, `SettingsStore` (`Normalized`, `WithoutUnreadable`), `SettingsMap`, `KeyChord`, `ShortcutMap`; `SettingsCatalog`, `SettingsFilter`, `SettingsOptions`, `SettingsSaving`, `SettingsPage` and all `*Settings` sections; `ShortcutService`, `ShellActions`, `SatelliteActions`, `ShellController.RunAction`, `Shell.OnShortcut`, `SatelliteShell.OnShortcut`, `ConnectionShortcutField`, `Kbd`; `shortcuts.js`, `keyboard.js`, the key handlers of `grid.js`, `monaco.js`, `dom.js`, `cellTyping.js`; every `@onkeydown`; in the App `HostPage` (WebView2 settings).

**Read first:** `docs/architecture.md` 1.7 and 3; rules `ui-settings.md`, `ui.md`, `ui-monaco.md`, `ui-windows.md`; ADRs 0056, 0066; protocols of WP-25, WP-34, WP-39, WP-59, WP-66, WP-115.

Entry points easily missed (review 3.84.0): a key held down; a key while a cell editor is open; keys the browser takes when no action has them; a dialog's own key that is a global one as well; a setting switched outside the settings page; a second window and the window of a tab.

**Size:** about 5,000 lines in full plus named members of the shared files (estimate, 2026-12-27).

**Invariants** (proposal, not confirmed):
1. A setting takes effect as soon as it is set, everywhere – other windows, open tabs, background services – and after a restart; one that needs a restart says so.
2. Every setting can be reached on the page, found by the search with the words the page shows, and is described correctly in English and German.
3. A default stands in one place. A value out of range or unreadable costs only itself, is named, and never throws where it is used.
4. One press of a key runs exactly one action, once, where the focus is, and loses nothing typed; the browser's own keys never act.
5. No shortcut fires while typing or with AltGr, in cells, fields, editors and dialogs.
6. A conflict – action, connection, editor, grid, browser, Windows – is said before a key is taken; an update never takes a key the user gave.
7. The key shown is the key that works there, and no setting that protects (agents, production) is loosened silently.

**Angles** (proposal, not confirmed; the first review had one reader): KS settings and their effect (1, 2, 3), KK keys and typing (4, 5, 6, 7), KG guards (3, 7; outside sources: `settings.json` by hand, shared files, paths), KT tests.

## long-run (Dauerbetrieb: Speicher, Prozesse und Hintergrundarbeit über Tage)

**Bounds** (proposal, not confirmed): what the app holds, starts and repeats while it runs for days – 12 and more connections with thousands of objects each, dozens of tabs, several windows, a linked project with 425 entities, schema and model read again and again, connections closed and opened anew. *Memory:* every collection, cache, history and subscription of the app's singletons and of a connection's scope, what a tab keeps while hidden and after it closed, what the page holds (grids, editors, DOM), the helper processes. *Time:* timers, polls, watchers and loops, renders and reads for what nobody sees, sleep and wake-up, files that grow. Not part: whether a single action is right (its own flow), opening and closing sessions as such (connection-sessions), the memory inside ODP.NET, WebView2 and AG Grid beyond what the app asks them to keep.

**Start at:** the registrations in `App.xaml.cs`; `ConnectionScope`, `ConnectionHub`, `ShellController`, `AppWork`, `WorkspaceTabs`, `ResultShelf`, `RowBlocks`, `GridDisplayNames`, `NoticeHistory`; `SchemaCache`, `SchemaAfterConnect`, `SinceLastVisitService`, `SchemaCompareService`; `ClrModelManager`, `ModelCache`, `PresentationService`, `CodeUsageService`, `LinqConsoleService`, in the ModelHost `LinqConsole`; `ServerLoadService`, `AppTraceService`, `SessionWatch`, `ConnectionKeepAlive`, `ScriptLibrary`, `WorkspaceSaver`; `ShellState.ReloadTableTabs`, `WorkspaceLifecycle.Schema`; `create`/`destroy` in `grid.js` and `monaco.js`; everything found by searching for `event`, `+=`, `static`, `CreateTimer`, `PeriodicTimer`, `FileSystemWatcher`, `CancellationTokenSource`.

**Size:** no closed set of files: the lists above in full, the rest by search (2026-12-27).

**Read first:** `docs/architecture.md` 1.1, 1.2, 1.7; rules `ui-state.md`, `ui-grid.md`, `ui-monaco.md`, `connections.md`, `clr-model.md`, `server-load.md`; ADRs 0009, 0011, 0016, 0045, 0054, 0062. For Monaco and AG Grid the delivered source under `wwwroot/lib` says what `dispose` really releases – not the documentation.

**Invariants** (proposal, not confirmed):
1. Nothing grows without a limit with time or with the number of actions: every collection that lives longer than a tab has a stated limit or an owner that empties it.
2. What is closed is let go: a tab, result, workspace, window or connection leaves no reference in a singleton, an event, a closure of a notice or a map in JavaScript.
3. What is the same is held and computed once: schema, C# model and code index of several connections or tabs share their work, and a comparison keeps a fingerprint, not a copy.
4. What nobody looks at costs little: hidden tabs, connections in the background, minimized windows and pages left neither read nor compute until they are seen.
5. Every timer, poll, watcher, loop and process has an owner that ends it, runs once however often its page is built, and survives sleep and a silent VPN without piling up.
6. Files the app writes by itself have a limit in number, size or age, and are written no more often than they change.

**Angles** (proposal, not confirmed): LM memory (1–3, 6), LB background work and renders (3–5). What the code cannot answer is measured: a scripted day against the test instance, heap of app and page before and after.

## app-statements (Statements der App und Serverlast)

**Bounds** (proposal, not confirmed): *App statements:* from the list of processes through attaching, the EventPipe session and the listing of the methods to the recording, its places in the code, the look-up in the database and what agents get of it; detaching, the end of the app and of FerretSharp. *Server load:* from the page through its own session and the looks to the tiles, chart, lists, statement dialog, Excel file and the agents' `server_load` and `lock_waits`. Including the measured places in "Origin in code". Not part: the estimated candidates and the code index (clr-model), opening sessions (connection-sessions), the protocol of the agents (outside-input), SQL opened in the editor (sql-run).

**Start at:** `EventPipeTraceSource`, `MethodRundown`, `StackReader`, `AppCommands`, `ProcessCommandLine`; all of `Core/AppTrace`; `AssemblyMethods`; `AppTraceService`, `AgentAppTrace`, `CallerRows`, `AppStatementsPage`; all of `Core/ServerLoad`; `OracleServerLoadReader`, `ServerLoadService`, `LoadChart`, `ServerLoadPage`, `ServerLoadStatementDialog`, `CodeOrigins`; `AgentToolbox.Diagnostics`; the stand-in `FakeEfApp`.

**Read first:** rules `app-trace.md`, `server-load.md`, `connections.md`; ADRs 0023, 0045; protocols of WP-33, WP-45, WP-75, WP-76; `docs/backlog/app-statements.md`. What a runtime or EF Core event does is looked up in their source, not remembered.

Entry points easily missed (review 3.84.0): the page in a second window (`ShellWindow`); showing the page again with a mode kept in the view; "Attach again" after the app restarted; an event EF Core raises instead of the one expected (`CommandCanceled`); an exception in a look that is no `DatabaseException`.

**Size:** about 5,500 lines in full (2026-12-26).

**Invariants** (proposal, not confirmed):
1. Nothing of the traced app's secrets leaves the recording: no connection string, no parameter values on production or to agents, no user names or paths beyond what is needed; hidden columns stay hidden.
2. Attaching never harms the traced app: no freeze, no session or port left behind after detach, cancel, crash or the end of either side; a halted app never blocks the UI.
3. Counts, times, N+1 hints and places are right, or say they are not: lost events, async statements that overlap, several contexts, restarts, cursors evicted from the cache, counters reset, several plans, schemas and modules per statement.
4. The server load only reads, says which rights are missing, costs the server little and never runs on production without the user's action. What the page says about itself (as of, every 30 s, stopped) is true.
5. Memory and rendering stay bounded in a recording of hours.
6. Text from the traced app or the server is shown and exported as text only.

**Angles** (proposal, not confirmed): one agent read all of it (2026-12-26). For more than one: AT recording and places (1–3, 5), AL server load (3–6), AX tests.

## schema-objects (Schemaobjekte: Explorer, Cache, Rechte, Synonyme, PL/SQL-Ansichten)

**Bounds** (confirmed by the user on 2026-12-29): what the app knows of a schema and shows as objects. *Reading:* from connecting, "Reload schema", DDL and the check of a cached schema through the dictionary statements to the lists, keys, relationships and structures in the schema cache and its file. *Finding and showing:* explorer with its sections, filter, source search and favorites, quick open box with column search and recent objects, object menu and header, the detail views of a table (dependencies, DDL, privileges, synonyms; indexes and constraints belong to table-design) and the views of a PL/SQL unit, "since your last visit" with the schema history and its background check (WP-120). *Changing:* granting and revoking, creating and dropping synonyms, a view from the query designer from its name on – up to the confirmation. Not part: the panel, confirmation and run of DDL (table-design), the designer, the schema comparison and the snapshot's content (schema-compare-audit), relationships as diagrams and the query designer itself (relations), the explorer session's life (connection-sessions), completion and markers of the SQL editor (sql-tools), the C# model.

**Start at:** `SchemaCache`, `SchemaState`, `SchemaStateStore`, `OracleSchemaReader` (all parts but `.Snapshot` and `.Diagnostics`), `InferredRelations`, `BaseTables`, `Grants`, `Synonyms`, `PlSqlObjects`, `PlSqlArguments`; `GrantDdl`, `SynonymDdl`, `ViewDdl`; `ObjectSearch`, `NameRank`, `ColumnQuickSearch`, `TextSearch`, `ColumnSearch`; `SchemaChanges`; in the UI `Explorer`, `ExplorerList`, `QuickPalette`, `QuickPaletteSearch`, `FavoriteService`, `RecentObjects`, `SinceLastVisitService`, `SinceLastVisitStatus`, `SchemaWatch`, `SchemaHistoryStore`, `SchemaHistoryView`, `SchemaHistoryDialog`, `ObjectStamps`, `OwnDdl`, `OwnDdlNotes`, `SchemaFollower`, `SchemaAfterConnect`, `GrantDraft`, `SynonymDraft`, the views of both, `PlSqlTabView` and its views, `DetailViewBase`; of the shared files `WorkspaceLifecycle.Schema` and the opening members of `ShellState.Tabs`.

**Read first:** `docs/architecture.md` 1.2, 1.3, 2; rules `oracle.md`, `plsql-dictionary.md`, `ui-state.md`, `connections.md`; ADRs 0059, 0068, 0078; protocols of WP-28, WP-38, WP-47, WP-68, WP-70, WP-71, WP-87, WP-88, WP-91.

**Size:** about 10,700 lines in full plus named members of the shared files (2026-12-27).

**Invariants** (confirmed by the user on 2026-12-29):
1. The lists show every object the session can see that belongs there, once, with its right name, kind, synonym and state. What could not be read or is hidden for want of rights never looks like "none".
2. Relationships and keys in the cache are the database's; other sources only add what no declared key covers. What comes from a file is marked as such, what builds on the schema waits for the check, and a failed read keeps what was known.
3. Every answer belongs to its connection, schema, object and latest question: a late, cancelled or failed read neither overwrites a newer one nor looks current, and never opens something in another connection or workspace.
4. What the views say about privileges and synonyms is true, also what a REVOKE or DROP takes along. The statement names owner, object and grantee exactly as the dictionary does and is the one confirmed; nothing is replaced or dropped that was not named.
5. "Since your last visit" reports every change once and none that is not one; nothing counts as seen before the user could see it.
6. Searching finds an object by every name shown for it, in one rule everywhere, best hit first; opening leads to exactly the object named.
7. Foreign text (dictionary names, comments, source, cache files, typed names) reaches SQL only as a bind or quoted and the page only as text; a broken cache file counts as none.
8. Thousands of objects, grants, public synonyms and source lines neither block the UI nor grow without limit.

**Angles** (confirmed by the user on 2026-12-29): OD data (1, 2, 4, 5, 6), OS state (2, 3, 5), OG guards and load (4, 7, 8), OT tests.
