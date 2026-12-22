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

## connection (Verbindung, Fenster und stilles VPN)

**Proposal, not confirmed:** bounds, invariants and angles.

**Bounds:** from every way to connect (connections page, switcher, shortcut, template, link, agent, automatic reconnect) and the connection test in the dialog to the last session closed. Including all sessions of a connection (explorer, workspaces, read, watch, agents' reads, server load, compare), keep-alive, loss and reconnect, restoring workspaces and tabs, moving a connection to another window, tabs in windows of their own, disconnecting, quitting and a crashed page. Not part: what a statement does inside its transaction, locking and unlocking (write-path; here only that a move keeps the state and a disconnect or reconnect locks again), the content of the dictionary queries, the MCP protocol.

**Start at:** `ConnectionHub`, `ConnectionScope`, `ActiveConnection`, `SessionOpening`, `OwnSession`, `ExplorerSession`, `ReadSession`, `OracleSession` and `SessionGate` (cancelling, closing), `OracleConnectionTester`, `ConnectionKeepAlive`, `ReconnectPolicy`, `AutoReconnect`, `SessionWaits`, `WorkspaceManager`, `WorkspaceSessions`, `BackgroundReads`, `ServerLoadService`, `SchemaCompareLoader`, `AppWork`, `ShellWindow`, `ShellController`, `WorkspaceLifecycle` (`.Connections`, `.Windows`, `.Satellites`), `TabSatellites`, `ExitGuard`; in the host `WindowHost`, `WebViewCrashGuard`.

**Read first:** `docs/architecture.md` 1.1 and 1.2; rules `connections.md`, `oracle.md` (cancelling, the session's gate), `ui-windows.md`, `app-host.md`; ADRs 0005, 0008, 0041, 0064, 0065, 0066, 0067.

**Size:** the starting points with their neighbours and the connection components have about 15,000 lines (2026-12-22). The map must name members for the shared files, or the flow is split, e.g. into sessions (1, 2, 5) and windows (3, 4, 6).

**Invariants:**
1. Every session has an owner that gives it up: after a disconnect, a loss or the end of the app each one is released at once and closed in the background, also one that opens late or ignores the cancel.
2. A silent path never blocks the UI: no wait on the network on the UI thread, and every wait ends at a limit or offers a way out.
3. Uncommitted work never disappears silently: whoever ends a session or closes a tab, window or the app asks first, or says what is lost and what is pending again. Exception: a rollback that hangs is cut off without asking, and what it would have discarded is gone (ADR 0067, itself a proposal there).
4. A connection belongs to exactly one window and a tab stands in exactly one place; an action, dialog or notice reaches the connection it was meant for, also after an `await`, a move or a reconnect.
5. A refused login is never repeated without the user – otherwise the account gets locked.
6. Protection is never loosened on the way. Only the user unlocks a workspace; it stays unlocked until it is locked, closed, disconnected or reconnected, also across a move to another window (ADR 0008, 0065). An open connection whose environment is marked as production is protected at once; a change to another environment, or read-only set later, applies with the reconnect that is offered (ADR 0064, `connections.md`).

**Angles:** CL lifetimes and resources (instead of data: is every session, timer and subscription released? 1, 5), CS state, races and the silent path (2, 3), CW windows, ownership and guards (4, 6; outside sources: links, agents, imported connections, workspace, settings and window files, texts from the database), CT tests.
