# Flows (deep-review)

One section per flow: what belongs to it, where the map starts, what must always hold, and the angles of the agents. Only what one does not want to work out again each time – no map, no findings. When each flow was last reviewed is in `docs/reviews/README.md`.

A new flow gets its section when it is first reviewed. What the user has not confirmed is marked "proposal, not confirmed"; the skill asks before the first agent starts.

## write-path (Schreibweg)

**Bounds** (proposal, not confirmed): from every way to change data (grid cell, form, LOB, paste and fill, SQL editor, PL/SQL, LINQ, copy, restore, agent proposal) to the row in the database, and back into tracker, history and display. Including flush, commit, rollback, undo and redo, locking and unlocking a workspace, and what happens to changes when a tab, workspace or session ends. Not part: DDL (only the rollback before it), opening sessions.

**Start at:** `ChangeTracker`, `WriteGate`, `IDataEditor`/`OracleDataEditor`, `DmlBuilder`, `OracleSession` (transactions, savepoints), `WorkspaceManager`, `WorkspaceSessions`, `WorkspaceEditing`, `StatementRunner`, `WorkspaceLifecycle`, `GridEditing`, `RowForm`; for LINQ `LinqConsoleService`, `LinqStatements` and, in the ModelHost, `LinqConsole`, `ScriptGuard`.

**Read first:** `docs/architecture.md` 1.5 and 1.6; rules `oracle-transactions.md`, `oracle.md`, `ui-statements.md`; ADRs 0006, 0007, 0008, 0011, 0018, 0053.

**Invariants** (from the review of 2026-12-08; the exception in 1 is a decision of the user from that review):
1. What the database holds after a commit is exactly what the user saw and confirmed – no value missing, none added. Except what the database fills in itself (default, also for a field emptied in a new row; identity, trigger): that is shown after the write.
2. Every change hits exactly the row it means; if that is not certain, it is refused.
3. Undo and redo take back or repeat exactly what the display names; UI, tracker and database agree also after an error, a cancel or a partial success.
4. Nothing is written or committed outside the workspace's transaction; a locked session never writes.

**Angles** (as in that review): WD data, WS state, WI guards and Prod, WT tests.

## connection-sessions (Verbindung: Sessions und stilles VPN)

**Bounds:** the life of every session, from opening it (all attempts, connection test included) over keep-alive, cancel, silent path, loss and reconnect to closing it on disconnect or at the end of the app. The sessions: explorer, one per workspace (also opened ahead), read, watch, agents' reads, server load, schema compare, connection test. Including what the UI does about it: connect progress and its cancel, banner, automatic reconnect, "Disconnect session …", and what becomes of uncommitted work when a session goes. Not part: windows, moving a connection, satellites, exit question and crashed page (connection-windows; here only that the sessions close at the end of the app), what a statement does inside its transaction (write-path), the content of the dictionary and server load queries, the MCP protocol, the LINQ helper process, managing profiles (groups, templates, import).

**Start at:** `SessionOpening`, `OwnSession`, `ActiveConnection`, `ExplorerSession`, `ReadSession`, `WorkspaceSessions` and the session members of `WorkspaceManager`, `OracleSession` (`.Breaks`, `.Streaming`; of `.Transactions` how begin, commit and rollback wait and end), `SessionGate`, `OracleErrors`, `OracleConnectionTester`, `ConnectionKeepAlive`, `ReconnectPolicy`, `SessionWaits`, `ConnectionHub` (open, close, dispose), `AutoReconnect`, `ServerLoadService` (its loop and session), `SchemaCompareLoader`, `BackgroundReads`, `SessionWatch`, `WorkspaceLifecycle` (`.Connections`, the "Disconnect session" members), `WorkspaceEditing` (`Forget`, `SessionReset`, `IsStuck`, `HoldsSession`), `RunProgress`, `ConnectionLostBanner`; in the host `App.xaml.cs` (waking up, `OnExit`).

**Read first:** `docs/architecture.md` 1.1 and 1.2; rules `connections.md`, `oracle.md` (sessions and concurrency); ADRs 0005, 0008, 0027, 0041, 0047, 0067.

**Size:** about 7,700 lines in full plus the named members of the shared files (2026-12-22).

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
