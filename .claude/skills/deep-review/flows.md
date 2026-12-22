# Flows (deep-review)

One section per flow: what belongs to it, where the map starts, what must always hold, and the angles of the agents. Only what one does not want to work out again each time – no map, no findings. When each flow was last reviewed is in `docs/reviews/README.md`.

A new flow gets its section when it is first reviewed. What the user has not confirmed is marked "proposal, not confirmed".

## write-path (Schreibweg)

**Bounds:** from every way to change data (grid cell, form, LOB, paste and fill, SQL editor, PL/SQL, LINQ, copy, restore, agent proposal) to the row in the database, and back into tracker, history and display. Including flush, commit, rollback, undo and redo, and what happens to changes when a tab, workspace or session ends. Not part: DDL (only the rollback before it), opening sessions.

**Start at:** `ChangeTracker`, `WriteGate`, `IDataEditor`/`OracleDataEditor`, `DmlBuilder`, `OracleSession` (transactions, savepoints), `WorkspaceManager`, `WorkspaceEditing`, `StatementRunner`, `WorkspaceLifecycle`, `GridEditing`, `RowForm`.

**Read first:** `docs/architecture.md` 1.5 and 1.6; rules `oracle-transactions.md`, `oracle.md`, `ui-statements.md`; ADRs 0006, 0018, 0053.

**Invariants** (from the review of 2026-12-08):
1. What the database holds after a commit is exactly what the user saw and confirmed – no value missing, none added.
2. Every change hits exactly the row it means; if that is not certain, it is refused.
3. Undo and redo take back or repeat exactly what the display names; UI, tracker and database agree also after an error, a cancel or a partial success.
4. Nothing is written or committed outside the workspace's transaction; a locked session never writes.

**Angles:** WD data, WS state, WI guards and Prod, WT tests.

## connection (Verbindung, Fenster und stilles VPN)

**Bounds:** from every way to connect (connections page, switcher, shortcut, template, link, agent, automatic reconnect) to the last session closed. Including all sessions of a connection (explorer, workspaces, read, watch, server load, compare), keep-alive, loss and reconnect, restoring workspaces and tabs, moving a connection to another window, tabs in windows of their own, disconnecting, quitting and a crashed page. Not part: what a statement does inside its transaction (write-path), the content of the dictionary queries, the MCP protocol.

**Start at:** `ConnectionHub`, `ConnectionScope`, `ActiveConnection`, `SessionOpening`, `OwnSession`, `ExplorerSession`, `ReadSession`, `ConnectionKeepAlive`, `ReconnectPolicy`, `AutoReconnect`, `SessionWaits`, `WorkspaceManager`, `AppWork`, `ShellWindow`, `ShellController`, `WorkspaceLifecycle` (`.Connections`, `.Windows`, `.Satellites`), `TabSatellites`, `ExitGuard`; in the host `WindowHost`, `WebViewCrashGuard`.

**Read first:** `docs/architecture.md` 1.1 and 1.2; rules `connections.md`, `oracle.md` (cancelling, the session's gate), `ui-windows.md`, `app-host.md`; ADRs 0041, 0065, 0066, 0067.

**Invariants** (proposal, not confirmed):
1. Every session has an owner that closes it: after a disconnect, a loss or the end of the app none is left open, also not one that opens late.
2. A silent path never blocks the UI: no wait on the network on the UI thread, and every wait ends at a limit or offers a way out.
3. Uncommitted work never disappears silently: whoever ends a session or closes a tab, window or the app asks first, or says what is lost and what is pending again.
4. A connection belongs to exactly one window and a tab stands in exactly one place; an action, dialog or notice reaches the connection it was meant for, also after an `await`, a move or a reconnect.
5. A refused login is never repeated without the user – otherwise the account gets locked.
6. Protection is never loosened on the way: reconnecting, moving, restoring or a crashed page leaves no connection less protected than its profile says.

**Angles:** CL lifetimes and resources (1, 5), CS state, races and the silent path (2, 3), CW windows, ownership and guards (4, 6; with the security pass for links and agents), CT tests.
