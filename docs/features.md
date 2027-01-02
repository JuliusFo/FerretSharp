# FerretSharp features

Everything FerretSharp does, by area. For the short tour, see the [README](../README.md); for what changed when, the
[changelog](../CHANGELOG.md).

> [!NOTE]
> This page is in English like the README; the other notes in `docs/` are German.

**Contents:** [Connections and navigation](#connections-and-navigation) ·
[Browse and filter data](#browse-and-filter-data) · [Copy and export](#copy-and-export) · [Diagrams](#diagrams) ·
[Schema objects](#schema-objects) · [Edit safely](#edit-safely) · [SQL](#sql) · [Schema comparison](#schema-comparison) ·
[.NET and EF Core](#net-and-ef-core) · [Install, updates and your data](#install-updates-and-your-data) ·
[Keyboard shortcuts](#keyboard-shortcuts)

## Connections and navigation

- Several connections open at once, one shown: switch from DEV to PROD and back (<kbd>Alt</kbd>+<kbd>O</kbd>) without
  disconnecting – tabs, grids and open transactions stay as they were.
- **Several windows**, for example production on the second monitor beside test: *Open in new window* in a connection's
  menu (or the command palette) moves it into a window of its own with its workspaces, tabs and open transactions –
  nothing connects anew. A connection belongs to one window; the others show it as "in window ‹title›", a click goes
  there. *Move to window ‹title›* and the palette's *Switch to window* go between them, and each window's title names its
  connections – the one it shows first –, so they can be told apart in the taskbar. Closing a window gives its connections back to the main window,
  without ending a transaction (while a write, commit or export runs on one of them, the window stays open and says so); closing the main window ends FerretSharp and asks about open work in all of them.
  FerretSharp starts with the main window only; connecting a connection that was in another window last opens that window
  again where it was. Give *Open the connection in a new window* a key under *Settings › Shortcuts* if you like.
- **Nothing open goes without a word.** Quitting, disconnecting, closing a workspace and deleting a connection name what
  would be lost, each workspace with its connection: changes to commit or discard, table drafts, values typed in a form or
  the LOB editor, the work of a lost connection. They wait for a statement or DDL still running, and on production the
  question lists what a commit makes visible. Windows signing out or shutting down waits for your answer as well; ended by
  force, FerretSharp says at the next start what is gone.
- **A tab in a window of its own**, for example a linked tab on the second monitor beside its source: *Open the tab in its
  own window* in the tab's menu (or the command palette), or drag the tab out of the window. The tab leaves the bar but stays in its
  workspace: edit it as before; commit, roll back and unlock in the window of its connection – its status bar shows the
  pending changes and goes there. Dialogs it asks for (the write problem, unlocking) open in that window, which comes to
  the front. Only the tab's own shortcuts work there; *Close tab* (if you gave it a key) or closing the window puts the tab back
  in the bar, closing the tab closes its window. It goes along when its connection moves to another window, and while work
  runs on its workspace it stays where it is and says so. Disconnected or lost, the window stays with a button to connect
  and shows the tab again once connected; a jump or a new tab from it opens in the window of its connection, which comes to
  the front. The next one opens where the last one was.
- **Environments of your own**: next to Dev, Test, Prod and Other add Acceptance, Training or whatever your customers
  run, with a name, short label and color, in the order you like (*Manage environments…* in the menu of the connections page or in the connection dialog). Production
  is a check box of the environment: connections there are red, start read-only, keep values out of the log and ask
  before commit and DDL – whatever the environment is called. Setting the check box protects open connections at once;
  taking it away first names the connections that lose this protection and applies when they connect again. Exports
  carry your environments along; an import matches one of the same name and check box with yours and never makes a
  connection less protected than its source or the connection it replaces.
- **Connection templates** for many users on one database: a template holds the address and settings but no user.
  Connect with it, type or pick the user (and the password, if none is saved yet), and FerretSharp makes an ordinary
  connection of its own for that user – named "Template · USER", with its own workspaces, password and history – and
  takes it again next time. The connections of a template sit folded under it; a search unfolds them. *Save as
  template…* in a connection's menu makes one from an existing connection, *New template…* in the menu of the
  connections page an empty one. A template made production or read-only takes its connections along; deleting
  a template keeps them.
- **Connection groups** to rename, merge, order and fold – drag a connection into another group – and a shortcut of your
  own per connection. A connection the VPN dropped can come back by itself (a setting, off by default): only when no
  uncommitted work or draft would be lost, with pauses between the attempts – for ten minutes, anew after the computer slept – and never after a refused login. *Reconnect*
  by hand names what would be lost and asks first. A refused login is not tried again by any session of any connection to
  that account, so an outdated password does not lock it.
- **When the VPN goes silent** – nothing arrives any more, and a cancel never gets an answer – nothing waits until the
  network gives up: the explorer's own session gives up a dictionary read that takes over a minute and reads once more on
  a new session. Where a session holds your work (a statement, writing, commit, an export or another read in the
  background), *Disconnect session …* comes up a few seconds after *Cancel* went unanswered, and the question says what
  is lost – the same words everywhere. It also comes up when an earlier read you cancelled still holds the session and
  everything after it waits; a hanging rollback is disconnected without a question and discards what it would
  have, a hanging commit says that nobody knows whether it arrived. A read of a time travel or watched tab disconnects only
  the session it reads on – your workspace's transaction stays.
- Explorer with letter index and search; tables, views, materialized views and objects reachable through synonyms –
  views on request in a section of their own. **Right-click an object** (or the head of its tab) to open it in a view,
  as `SELECT *` in the SQL editor, as its DbSet in the LINQ console, in the designer or on another connection, and to
  copy its name, `OWNER.NAME`, entity or link. A tab can be duplicated with its filters or shown in the explorer.
- **Quick open and command palette**: one box at the top of the window – type a name to open a table, view or PL/SQL
  (also by its C# entity name), or ">" to find an action with its shortcut. Empty, it offers your favorites, the open
  tabs and what you opened last on this connection, also tables whose tab is closed.
- **Reload schema** (the ↻ at the top of the explorer, or the command palette) reads tables, views and PL/SQL again, also
  the structure of open tabs – after a script or another tool changed the schema. <kbd>F5</kbd> reads only the rows of a tab.
- **Columns in the quick open box**: with a dot it finds columns of every table and view – `.city` all columns with
  "city", `customer.city` only those of the tables "customer" finds, both also by C# entity and property name. Each hit
  shows `TABLE.COLUMN`, `Entity.Property` and the type; Enter opens the table's data and scrolls to the column. The
  columns of a schema are read once, on the first dot, and shared with the C# model's comparison (reloading the model
  reads them again).
- **Favorites**: mark a table, view or PL/SQL unit with the heart beside it in the explorer (or in its object menu);
  it stays on top of the explorer's list – on every connection that has an object of that name.
- Drag tabs into the order you like; many tabs in one row that scrolls sideways or in several rows (*Settings ›
  Appearance*).
- **Reopen closed tab** from a tab's right-click menu or the command palette (give it a key under *Settings ›
  Shortcuts*): the last tab closed in the workspace comes back with its filters, view or text, on its old place – up to
  20 per workspace while FerretSharp runs. So a SQL or LINQ tab with text closes without asking; closing still asks for
  pending changes and for values typed but not taken yet.
- **Workspaces** – each with its own session and transaction – sit as chips above the tabs. **Pin** the ones you keep
  coming back to: they stay in front, and closing one asks first. <kbd>Ctrl</kbd>+<kbd>1</kbd> … <kbd>Ctrl</kbd>+<kbd>9</kbd>
  switch to the first to ninth workspace in the bar's order – unless you gave one of these keys to something else. A dot
  on a chip shows uncommitted work, with the age of the open transaction ("● 12 min", in warning color after ten
  minutes); the connection switcher shows the oldest per connection.
- **Open connections in the bar** (*Settings › Appearance*, off by default): with several connections open, the bar shows
  all of them side by side, each with its environment and its workspaces – one click switches to a workspace of another
  connection, and <kbd>Ctrl</kbd>+<kbd>1</kbd> … <kbd>9</kbd> count over the whole bar. The × of a connection's last
  workspace disconnects it, asking about uncommitted work first. When it gets narrow, the connections in the background
  fold up to their name and the age of their open transaction.
- **Workspace overview** in the dock: every workspace of the connection with its tabs, open transaction, last use and
  notes of your own – click a tab to go there, and switch, reopen, pin, close or delete from the same place.
- **Dock on the right**: a bar at the right edge opens one side panel at a time – the column inspector, the form, the
  open changes, the workspace overview or the help. It belongs to the window: it stays open when you switch tabs and shows the active tab's row
  and column.
- **Column inspector**: the column of the focused cell at a glance – type, C# property, comment, the row's value with its
  name, the relationships it is part of, every index with the column's place in it (and a warning when none starts with
  it), the optimizer statistics (distinct values, NULLs, last analyzed) and the methods of your code that use it, one
  click from Visual Studio. Filter by the cell's value or copy the column's name from there.
- **Connect without waiting for the dictionary**: the explorer starts with the schema as read last time ("As of … ·
  being read again") and checks it against the database in the background – tables, filters and foreign-key jumps work
  at once; DDL waits until the check is done. *Settings › Connection* switches it off.
- **Changes since your last visit**: the status bar says "3 changes since 1 Dec, 09:00" when tables, views, columns, keys,
  indexes or view queries changed, views or PL/SQL units became invalid (also a package that lost its body), PL/SQL units came or went, or the C# model report has
  new entries. A click lists them – each name opens the table or unit –, ✕ dismisses them; until you do either they keep
  counting, also across restarts. Once looked at, they stay in the status bar, muted, until you hide them. DDL you ran in
  FerretSharp does not count, but what became invalid by it does. Off in *Settings › Connection*.
- **Schema history**: every change found stays in the history of its connection, by day, with the time between the two checks
  and what was there before and after; a search finds what happened to a table, column or PL/SQL unit. Open it from the
  status bar, the command palette or the menu of the connection. While a connection is open, a short query asks about every
  15 minutes whether something moved in the schema, and only then its structure is read again (at most every 30 minutes) –
  the same after connecting. Explorer and tabs stay as they are until you reload the schema. Who made a change the database
  does not say, except for your own from FerretSharp; changed PL/SQL source is not noticed. *Look for changes in the
  background* in *Settings › Connection* turns the checks off while a connection is open.
- **Message history**: a bell in the status bar keeps the app's last 50 messages with time and connection – exports,
  connections lost in the background, errors – and counts the warnings and errors you have not seen. Opening the list
  marks them as read. In memory only; on production connections without values.
- **Fewer waits over a slow line**: a block of rows takes two round trips to the database however wide the table, opening
  a table two statements, and connecting opens the session of the active workspace while the schema is read. A tab that
  waits for its structure behind the C# model says so. The log names for connecting (per step), loading the C# model,
  opening a table and every block of rows how many statements, round trips (estimated) and rows it took and how long it
  waited for a busy session – to tell a slow VPN from a slow query.
- Drag the explorer wider or narrower (for every connection), the dock on the right too (one width for all its panels),
  and the SQL and LINQ editors taller or lower (each tab its own height) – kept after a restart; a double click on the
  edge goes back to the default.

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="images/column-inspector-dark.png">
  <img src="images/column-inspector-light.png" alt="Column inspector beside the grid: type, C# property, the relationship, a warning that no index starts with the column, and its optimizer statistics">
</picture>

## Browse and filter data

- Fast grid for large tables (blocks of 500 rows, server-side sorting, deterministic paging), `NULL` shown as such,
  blanks at the ends of a text as dots, tabs and control characters by a sign, exact numbers beyond `decimal`, LOB previews, pinned columns, column search (Ctrl+F). The row selection follows the
  keyboard as in the Windows Explorer: Shift+↑/↓, Ctrl+A, Space.
- `INVISIBLE` columns stay hidden like in `SELECT *` until *N invisible* above the grid shows them (per tab); one of the
  primary key or one a new row needs always shows. The form has them all. A copied table, CSV and Excel take what the grid
  shows, INSERT takes every column.
- Sort by a click on a header, by several columns with Shift+click. Alt+click sorts descending at once – newest first in
  one query instead of two clicks; *Ascending* and *Descending* in the header's right-click menu do the same and take the
  column out of the order again. Also in the results of the SQL editor (the LINQ console has the Alt+click).
- A table opens on the view of your choice – the data, one of the detail views, or the view you chose last in a table
  tab – and, if you like, without rows: set the filters first, then load (*Settings › Data view*).
- Composable filters in the style of TablePlus – column, operator, value – translated into bound SQL; see the generated
  statement (the grid's own or a short `SELECT t.*`) and its execution plan at any time. Combine rows with **OR** and **NOT** groups (NOT treats NULL as C# does,
  so the grid and a LINQ `Where` keep the same rows). A date without a time means the whole day; a time with time zone
  takes an offset (`2026-03-15 23:30 +05:00`, `Z`) and finds that instant, whatever offset the rows were stored with.
- **Filter from a cell**: right-click a cell for *= value* or *≠ value* (*is NULL* or *is not NULL* on an empty one) –
  the value as the grid shows it, an enum by its name; *≠* keeps the rows with NULL. Marked cells of one column add
  *In the marked values*: an `IN` list of their values, each once, rows not loaded read first – with NULL among them
  in an OR group with *is NULL*. The row goes into the filter bar and applies at once; with Shift+click it joins the
  filter the menu added last in an OR group, so *= Open*, then Shift *= Blocked* shows both. *≠* always combines with
  AND, so each click hides one more value. In the detail pane it goes into the pane's own filter bar. Not for a value
  not saved yet, for LOBs, for a type without an exact value (floats, INTERVAL, with time zone), or for a value with
  blanks at either end.
- **Relationship filter**: "customers that have an order with *STATUS = Open*", "customers that have no order" – pick a
  relationship under *+ Relationship*, go on table by table (up to five), and set conditions on the last one with the usual
  filter rows and groups. *has no* is about the whole path, so a customer without any order counts. It knows foreign keys,
  the relationships of the C# model and those inferred from column names, says when a foreign key on the way has no index,
  and works in presets, links, time travel and as LINQ (`x.Orders.Any(…)`). The data diff does not take it.
- **SQL condition**: filter a table tab by a condition you write, as in the WHERE field of SQL Developer –
  `ID IN (SELECT …)` on other tables, nested as deep as you like – with completion of the columns and tables, the
  conditions last applied to the table, and the filter bar's filter as a start. The tab stays a table tab: edit, jump
  along foreign keys, count and export as usual. A new tab can start with it (*Settings › Data view*).
- **Filter presets**: save the filter rows of a table, and its sort order, under a name ("Open orders") – a preset
  belongs to the table name, so it works on Dev, Test and Prod alike.
- **Links to a table view**: "Copy link" puts a link with table, filters, sort order and view on the clipboard – an https
  address Teams and tickets make clickable, never SQL. A click opens the table in FerretSharp after asking, on the
  connection that fits or one you choose. If the link filters over a relationship only the C# model knows, the tab waits
  until the model is loaded; *Do not wait* opens the table at once, with that filter off.
- Names beside foreign keys: mark a display column per table (`KUNDEN.NAME`) and every reference to it reads
  `4711 · PetersPizza`; a name can join several columns (`Müller - Hans`) and follow one more foreign key; a value
  without a referenced row says "not found". The same in the results of the SQL editor and the LINQ console, for
  columns read from a table. The display columns live in one file you
  can share with your team through your repository.
- Form view for wide tables: the focused row in the dock beside the grid, one field per column (searchable, empty ones hidden on
  request, editable like the grid); select several rows and compare them side by side with the differences marked
  (<kbd>Alt</kbd>+<kbd>Enter</kbd>). The same for the results of the SQL editor and the LINQ console.
- **Audit tables read like their base table**: its relationships, C# names and enums, the cells a version changed
  against the one before tinted, inserted and deleted rows marked.
- **Linked tabs follow the row you are on**: open a foreign-key jump *linked* (the footprints beside the jump, or
  <kbd>Shift</kbd>+click; from one row, not from a selection) and the new tab keeps the relationship instead of fixed values – move through the cars and it
  shows the manufacturer of the car with the focus, move through the manufacturers and it shows their cars. It works
  from table tabs and from the results of the SQL editor and the LINQ console, in both directions and for every kind of
  relationship (declared, from the C# model, an audit table's link to its base table); a linked tab can be the source of the next one. A bar
  in the tab says which tab it follows and the row's condition; your own filter rows narrow it further. It stays where it
  is – and says why – on a new row, a key typed but not written, a key that is NULL, or while it has pending changes of
  its own. *Unlink* (or closing the source) keeps the rows as ordinary filter rows. Saved with the workspace; a link along
  the C# model waits after a restart until the model is loaded.
- **Detail pane under the grid**: in a table tab, *Open linked* shows the relationship in a read-only pane under the grid
  instead of a new tab, so you click through the rows above and see the related rows below – the manufacturer of the car
  with the focus, or its sales. The pane reads once the focus rests (300 ms) and only while you see it; a list in its head
  switches to any other relationship of the table, both ways. *Filter* in its head unfolds a filter bar of the pane's own:
  its rows narrow the related rows, the relationship's condition always stays, and the head counts them while folded. They
  stay while the pane follows the next row and go with another relationship. Sort, resize columns and copy as in any grid; editing stays in
  the tab – *Open as tab* turns the pane into a linked tab, with the pane's filters as its filter rows. *Details* in the tab's head opens and closes it, it keeps its
  relationship and height per tab and is saved with the workspace. *Settings › Data view › Open linked in* chooses between
  the detail pane (default) and a new tab; from a SQL or LINQ result it always opens a tab.
- **Watch a tab**: *Watch* in a table tab's footer or menu reads the visible rows again every 5, 10 or 30 seconds and shows
  what changed without <kbd>F5</kbd> – changed cells light up, new rows are tinted, and the footer counts new, gone and
  changed since the start. Meant for watching your app or a job at work: the tab reads on a session of its own and shows
  only what is committed, so it is read only while watched. It pauses while the tab is not in front or the window is
  minimized and stops by itself after 15 minutes (*Go on* continues). Allowed on Prod.

<table>
  <tr>
    <td width="50%">
      <picture>
        <source media="(prefers-color-scheme: dark)" srcset="images/fk-navigation-dark.png">
        <img src="images/fk-navigation-light.png" alt="Context menu with foreign-key navigation, including a relationship from the C# model">
      </picture>
    </td>
    <td width="50%">
      <b>Foreign-key navigation</b><br><br>
      Right-click a cell: jump to the referenced row, or to the rows that reference it – with counts, loaded lazily.
      Each jump opens a tab with the filter already applied – a preview, its title in italics: the next jump out of it
      takes its place, so a chain five levels deep stays one tab. Touch it (filter, sort, another view, an edit, pin it
      or double-click its title) and it stays; <kbd>Ctrl</kbd>+click a jump for a tab that stays anyway, or switch
      previews off in *Settings › Data view*. A trail above the grid shows the chain (`KUNDEN › AUFTRAG (12) ›
      AUFTRAG_POSITION`), each link clickable; <kbd>Alt</kbd>+<kbd>←</kbd> / <kbd>Alt</kbd>+<kbd>→</kbd> walk it.
      Relationships that exist only as navigations in your DbContext are marked "from C# model". The same works in the
      results of the SQL editor and the LINQ console, for columns read from a table. In the "Constraints" view, "Create
      constraint" turns such a relationship into a real foreign key: the table designer opens with it filled in.<br><br>
      <b>Inferred relationships:</b> a column named like the single-column primary key of exactly one other table
      (`AUFTRAG.LAGER_ID` → `LAGER.LAGER_ID`) is navigable even without a constraint or a navigation in your model –
      marked "inferred", with an amber FK badge and a dashed amber line in the diagrams, so the gap stays visible. It goes
      away by itself once a foreign key or the model relates the column. Paths, linked tabs, the detail pane and display
      names follow it too; SQL scripts' <code>@target</code> does not. The rows behind an inferred
      incoming jump are counted only when the mouse rests on it.
    </td>
  </tr>
</table>

## Copy and export

- Copy rows as table, `INSERT` statements or C# object initializers; save as **Excel file**, CSV or SQL script. The Excel
  file has real numbers, dates and true/false (text stays text, nothing runs as a formula), a frozen header with a filter,
  and the labels and values of the grid – C# names, enum members, display columns. Save the selected rows or **all rows
  of the filter**: those are read in the background, with a cancel button in the status bar. The `INSERT` script runs in
  SQL*Plus as it stands, line breaks and long texts included; its header names what it leaves out and what to set first
  (`SET DEFINE OFF` for `&`, the character set for letters beyond ASCII).
- Copy the values of a column, one per line or as an `IN` list of Oracle literals – from the selected rows or from all
  rows of the filter.
- **Mark cells and whole columns** – drag across the grid (it scrolls on at the edge), Shift+click, Ctrl+click a header –
  and copy them as shown, as a table, as Markdown or as an `IN` list; rows not loaded are read in the background, with
  cancel. Up to 100,000 cells: whole columns known to have more are not read, the message offers all rows as CSV or Excel
  instead.
- **Copy as table for people**: *Copy as table* puts an HTML table beside the tab-separated text, so Teams, Outlook, Word
  and Confluence paste a real table – bold header, thin borders, numbers to the right, every value as plain text. Excel
  keeps text cells as text (`00123` stays `00123`). Up to 10,000 cells; a larger table goes as text only and the notice
  says so. Ctrl+C stays plain text. Give *Copy as table* a key of your own in *Settings › Shortcuts*.
- **Copy as Markdown** for tickets and pull requests (Azure DevOps, GitHub): a table with the headers, number columns
  aligned right, pipes and formatting characters escaped.
- Numbers go to the clipboard without the thousands separators the grid shows – Ctrl+C on a cell, *Copy value*, and
  text marked in a number cell alike (`324322`, not `324.322`). A whole-number column reads `324.322` as 324322 anyway –
  in the filter, a cell and the form.

## Diagrams

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="images/query-builder-dark.png">
  <img src="images/query-builder-light.png" alt="Relationship diagram of a table two levels deep, with a dashed relationship from the C# model, and the query built in it as LINQ">
</picture>

- **Relationship diagram**: the "Relationships" view of a table – parents left, children right, one or two levels, "+n"
  handles to go further, kinds of relationship to switch off, zoom, copy as Mermaid for a ticket.
- **Every way between two tables**: "Path to …" lists each chain of relationships to another table, shortest first and
  without a limit, in a diagram of all of them; leave out tables every way passes, and turn a way into a query. Drag the
  list's right edge to make it wider or narrower.
- **Build a query in the diagram**: click the relationships to its parents (and to children, of which one row is
  chosen by condition and order), click a table to tick its columns in a card at the table – with a search, and a
  choice of the way when the query reaches the table twice (customer and delivery customer) – and add conditions in
  the dock below: *Selection* lists every table of the query with its values, conditions and order. Get LINQ in the
  style of query extensions (an expression per value, LinqKit, a DTO or your own mapping lines), the SQL with the right
  joins, a preview of the rows or a view – over the whole width. LINQ and SQL find the same rows; the LINQ console runs
  it with its parameters. A relationship without a navigation in your model (only the FK property) is read through the
  context instead (`db.Customers.Where(c => c.Id == o.CustomerId)`), and the members that need it take the context as a
  parameter. Drag the dock's top edge to make it taller, or show it large without the diagram.
- **Record diagram**: marked rows with their parents and children over up to four levels, read relationship by
  relationship; a click opens a row filtered, marked rows go to another connection (below).

## Schema objects

- Object details per table: columns, constraints, indexes (with a hint for unindexed foreign keys), dependencies,
  synonyms, DDL – with *Without owner* the DDL and its GRANT statements leave the object's own schema out, to run them
  under another owner (the same switch serves the table designer's script). The DDL shows in a read-only editor with the SQL editor's search: Ctrl+F (the key of *Find
  column*) finds in it, F3 goes to the next hit; the DDL proposal and the view definitions of the schema comparison
  search the same way (in a dialog, Ctrl+F opens the search of its first editor). In views without a search, Ctrl+F says
  so instead of doing nothing.
- **Synonyms**: every table, view and PL/SQL unit lists the private and public synonyms on it – create one (private in
  the schema or public) or drop one, after the confirmation every schema change gets. "Synonyms of the schema" in the
  command palette lists the schema's private synonyms with their targets and marks those leading nowhere, to clean up.
- **Privileges**: every table, view and PL/SQL unit lists the object privileges on it – who has which, on which columns,
  granted by whom and whether with grant option. Grant one (to a user, a role or PUBLIC, on the whole object or on columns,
  optionally with a synonym in the user's schema) or revoke one; before a revoke it says what goes along (all columns, what was passed on). The DDL view adds the GRANT
  statements. "Privileges in the schema" in the command palette lists them for all objects, by grantee – and the objects
  a user has no privilege on yet, to grant it right there.
- PL/SQL to look at: packages, procedures, functions and triggers with their source (read-only, coloured, compile
  errors marked), parameters per subprogram and overload, compile errors and dependencies – and a search through all
  PL/SQL of the schema. Nothing is compiled; blocks and `CALL` run in the [SQL editor](#sql).

## Edit safely

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="images/changes-dark.png">
  <img src="images/changes-light.png" alt="Pending and written changes in the grid and in the open changes beside it, with undo up to an action">
</picture>

- **Sandbox editing**: changes are *pending* (local), then *written* (DML executed in the workspace's transaction,
  rows locked), then *committed* – each state visible in the grid.
- **Undo and redo** across the whole workspace: grid writes and statements from the SQL editor or the LINQ console share
  one history – take back the last one or everything up to an action, and apply it again (a PL/SQL block is not applied
  again – run it once more in the editor). Pending edits have their own
  <kbd>Ctrl</kbd>+<kbd>Z</kbd> / <kbd>Ctrl</kbd>+<kbd>Y</kbd> in the grid.
- **Open changes** in the dock on the right: everything the workspace has not committed – pending edits per tab, written actions
  with their SQL, what was taken back – one click from the counts in the status bar.
- **Read-only connections** (default for production) run in `SET TRANSACTION READ ONLY` – Oracle rejects DML. Unlock a
  single workspace on purpose by typing the connection's name.
- Lock conflicts are detected after a short wait (`SELECT … FOR UPDATE WAIT n`) and shown with the blocking session.
- Optimistic concurrency check on the changed columns – and on the whole row for a delete and for tables keyed by ROWID,
  since Oracle hands the ROWID of a deleted row on to a new one. After a write the row shows what the database stored
  (identity, defaults, trigger values, padded `CHAR`), and the next check compares with that. Insert and delete rows; edit CLOBs and BLOBs in a dialog
  (text in the code editor with line wrap, JSON/XML coloring and JSON indenting).
- **Change primary keys** of existing rows like any other value. Before writing, FerretSharp counts the rows that still
  point to the old key – along constraints and relationships without one (by convention, from the C# model) –
  and asks first if there are any; behind a constraint Oracle refuses the change, nothing is changed along.
- **One value for many cells**: type it into one of the marked cells and press <kbd>Ctrl</kbd>+<kbd>Enter</kbd>, or
  paste a copied value with <kbd>Ctrl</kbd>+<kbd>V</kbd> – into the marked cells, the selected rows or just the focused
  cell, no double click needed (a cell copied with <kbd>Ctrl</kbd>+<kbd>C</kbd> pastes back whole, line breaks and
  NULL included); <kbd>Del</kbd> sets marked cells to NULL, <kbd>Ctrl</kbd>+<kbd>D</kbd> fills them down –
  checked per column, pending like any edit, and one step for <kbd>Ctrl</kbd>+<kbd>Z</kbd>.
- **Data diff**: set a start point for a workspace and later see which rows of the chosen tables are new, changed or
  deleted since – whoever changed them (your app, a job, a colleague). Oracle compares the committed state with the
  state at the start (flashback query with `MINUS`), so only the rows that differ come over the line; changed cells
  show their value at the start. Start, compare and discard from the workspace's menu, add a table with its filter
  from the tab menu (*Compare this tab*). Reaches back as far as the database's undo does; tables of other owners need
  the right `FLASHBACK`. The start point can also lie at a time you choose (*Start comparison from…*), and ticked rows
  are set back to it as pending changes of the table's tab – a deleted row inserted again, a changed one with its old
  values, a new one deleted – written the usual way, one <kbd>Ctrl</kbd>+<kbd>Z</kbd> takes them back. Rows changed since
  the comparison are left alone and counted.
- **History of a row**: *History of the row…* in the cell menu, the command palette or a row of the data diff shows
  when it was inserted, changed or deleted and which values changed – without an audit table, also for a row that is
  gone. It reads what was committed as far back as the database's undo reaches (up to a day, or longer where the right on
  `V$UNDOSTAT` tells), or to the last DDL on the table, and always says since when. For tables with a primary key; tables of
  other owners need the right `FLASHBACK`. Oracle does not say who it was.
- **Time travel**: *Time travel…* in a table tab's menu shows the table as it was at a time you choose (quick choices
  5, 15, 60 minutes ago), with the tab's filter, read only, in a tab of its own – filter, sort, export, the form and FK
  jumps stay at that point. Reads committed data on a session of its own; the dialog says how far the database's undo
  reaches where the right on `V$UNDOSTAT` is there.
- **Copy rows to another connection**: the marked rows with their parents and the children you choose into a workspace
  of another connection – checked against its tables first, existing rows skipped, updated or the copy stopped, previewed
  as a table or a diagram, written as one action of its transaction (undo, commit as usual). Values the target would round
  are counted before; documents (LOBs) up to 200 MB in all. Inferred relationships are
  off there until you switch them on.

<table>
  <tr>
    <td width="50%">
      <picture>
        <source media="(prefers-color-scheme: dark)" srcset="images/designer-dark.png">
        <img src="images/designer-light.png" alt="Table designer in tabs: a changed and a new column, the head with the statements it will run and Run, Save and Close, and a C# tab for the new column">
      </picture>
    </td>
    <td width="50%">
      <b>Table designer</b><br><br>
      Change the columns, keys, checks and foreign keys of a table in tabs, add indexes (each column ascending or
      descending) or create a new table. Names read as in Oracle: typed without quotes they are upper case, in double
      quotes exactly as typed. Choose the tablespace of a new table, of a new index and of the indexes new keys
      and foreign keys bring along – suggested from where the table's or schema's others lie. Make a column invisible or visible. Rename
      existing constraints (a key takes its index along), give a check a new condition – added before the old one goes –
      or a foreign key another delete rule. A new foreign key finds its table in a searchable list (also by C# name, each
      table with its primary key) and suggests it from the column's name or a relationship of your C# model. You see the DDL before it runs – and the property and configuration lines
      for your entity – and what Oracle would refuse with the data at hand is reported up front. The confirmation names each
      statement that deletes data. DDL cannot be rolled back: if a run stops halfway, the designer goes on with exactly
      what did not run. Run, Save and Close stay
      in view at the top, and a locked workspace shows as a bar across the designer. <i>Without owner</i> beside
      <i>Save …</i> saves and copies the script without the table's schema, to run it on other databases with another
      owner (running it here keeps the owner).<br><br>
      <b>On to your other systems:</b> after the designer ran, <i>Other connections…</i> in the table's columns view
      brings the same change to the same table elsewhere – planned against each table there, so what is there already
      drops out and its own data, tablespaces and audit template count. A change that only extends (new column with NULL
      or a default, longer column, comment, new table) ticks the connections of its group, or the ones you picked last
      time; one that changes what is there ticks none. Connect in the background, see each one's DDL, run them one after
      the other with one confirmation – a failure stops only its own connection, and one that stopped halfway gets the
      rest the next time. Or choose them before the first run:
      <i>Run on …</i> beside <i>Run</i> opens the same dialog with this connection as its first row – it runs first, and
      unless it runs through, no other connection starts. Afterwards FerretSharp goes back to the table, and what the
      dialog unlocked (Prod) is locked again. After a run that stopped halfway, the other connections still get the whole
      change once the rest ran – as long as you did not edit the rest.<br><br>
      <b>Audit tables</b> and their trigger come from a template file (your company's pattern, or a built-in one) and
      follow the table's changes; a trigger is switched on only once it compiles. Each connection group – or a single
      connection – can have its own template.
    </td>
  </tr>
</table>

## SQL

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="images/sql-editor-dark.png">
  <img src="images/sql-editor-light.png" alt="SQL editor with bind variables and a result grid">
</picture>

- SQL editor (Monaco) per workspace: <kbd>Ctrl</kbd>+<kbd>Enter</kbd> runs the statement at the cursor (statements end
  at `;` or a line with only `/`),
  <kbd>Alt</kbd>+<kbd>X</kbd> the whole script, with progress and cancel; queries everywhere, `INSERT`/`UPDATE`/`DELETE`/
  `MERGE` only in writable workspaces, inside their transaction (and part of its undo history).
- **PL/SQL blocks and `CALL`** run in the workspace's transaction like a statement that writes: binds as usual, the
  `DBMS_OUTPUT` lines below the result (also after an error, up to 10,000 lines and 1,000,000 characters), undo back to before the block. A block that
  would commit, roll back or run DDL itself, or declares an autonomous transaction, is refused before it runs; one that ends with `COMMIT;` can run without it,
  so committing stays your step. Procedures and triggers it calls can't commit either. If dynamic SQL ends the
  transaction anyway, the editor says so, reloads the schema and open tables and forgets what the grid had written
  (pending edits stay). A help topic explains what is checked and what isn't.
- Bind variables (`:kundeId`) become typed input fields – values are bound, never pasted into the SQL.
- Completion for tables, views, synonyms and columns (with their C# names) – in lower case if you prefer
  (`SELECT * FROM kunden`, *Settings › Data view*) –, history per connection, export of results.
- **The editor knows your schema while you type:** hovering a table, view, synonym, alias or column shows what it is –
  type, NULL, comment, C# property, the table a foreign key refers to and the enum members by their database value. With
  a linked C# project the enum member stands in grey after a value (`STATUS = 'O'` *Offen*, also in `IN (…)` and `SET`).
  A table of your schema or a column behind an alias that the schema cache does not know gets a warning before the
  statement runs, without asking the database; the light bulb (<kbd>Ctrl</kbd>+<kbd>.</kbd>) offers the name you
  probably meant – the column of a C# property (`KundeId` → `KUNDE_ID`), an entity's table or the closest name. Both can
  be switched off in *Settings › Data view*.
- **Format SQL:** <kbd>Shift</kbd>+<kbd>Alt</kbd>+<kbd>F</kbd> lays out the statements of the selection, or the whole
  script without one, one step to undo (also *Format Document* / *Format Selection* in the editor's context menu) – each
  statement as a whole, keywords in upper case, lower case or as written, indent 2 or 4 (*Settings › Data view*). Header
  lines of a script, comments, `;`, `/` lines and blank lines stay as they are, and so do PL/SQL blocks and `CALL`. A
  statement changes only if its tokens stay the same, string literals, quoted names and binds exactly, and the script still
  splits into the same statements. Long SQL in the server load and on the *App statements* page has a *Formatted* switch
  beside its copy button.
- **What is it waiting for?** A statement that runs longer says when it waits for a lock – on which table, held by whom
  ("your workspace “Bug 3711”", with a button to go there, or another session with user, machine and program) – and shows
  long operations (full scans, sorts) as a progress bar with Oracle's estimate of the time left. Needs read access to
  `V$SESSION` and `V$SESSION_LONGOPS`.
- DDL (`CREATE`, `ALTER`, `DROP`, `COMMENT`, `GRANT` …) in writable workspaces, outside any transaction and after a
  confirmation; the explorer and open tabs follow the new schema. Triggers are switched on only once they compile,
  compile errors are marked in the editor.
- **SQL scripts:** save a window, a selection (also from the editor's right-click menu) or a history entry as a `.sql`
  file with a description and typed parameters in its head – in your personal folder, one per connection group or a general one (e.g. a shared
  repository). The explorer lists them as a tree (*Scripts*); a click opens one in a new tab without running it, and the
  panel beside the history inserts one at the cursor. A tab opened from a script saves only when asked and reloads when
  the file changes on disk (format: `docs/sql-scripts.md`). A script that names the column its parameter comes from
  (`-- @target customer_id CUSTOMER.CUSTOMER_ID`, typed at the top of the SQL tab) shows in the **right-click menu of a cell** of that column and of every
  column referring to it, and runs right away with the cell's value; a `list` parameter takes the values of all marked
  rows (`IN (:ids)`). Other parameters are asked for in a small dialog; a script that writes only opens.
- **Help on SQL scripts:** the editor completes header lines after `-- @` (directives, types, the SQL's binds, tables and
  columns of a target), explains a line on hover – for a `@target` also whether the connection has its column and in
  which cell menus the script shows – and marks lines that cannot be used while you type. The help button in the SQL
  tab's toolbar (also in the explorer's *Scripts*, the save dialog and the command palette) opens a short guide in the
  dock on the right.
- **Keep results:** *Keep result* above a query's result keeps it, with its rows as they were read, when the next
  statement runs – up to ten per tab, side by side in the bar above the grid, each named by its table and time (a double
  click renames it). A kept result never reads again: it sorts, copies and exports the rows it holds. Every result shows
  the statement and the variables it ran with, and *To the editor* selects that statement in the script or inserts it.
  *Load all rows* reads the rest of a result (up to 10,000 rows) before you keep it.
- Results know where their columns come from: C# names, enum members, names beside foreign keys and foreign-key jumps
  as in a table – also with the quoted aliases EF Core writes and through synonyms. Columns of a result can be pinned;
  the tab keeps them for every result it shows.
- Sort the results of the SQL editor and the LINQ console by a click on a header. Further rows load as you scroll;
  a block that takes longer shows a panel with *Cancel*, as in a table.
- Execution plans: estimated (`EXPLAIN PLAN`) or actual, with row counts from the real execution and misestimates flagged.

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="images/explain-plan-dark.png">
  <img src="images/explain-plan-light.png" alt="Execution plan dialog">
</picture>

## Schema comparison

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="images/schema-compare-dark.png">
  <img src="images/schema-compare-light.png" alt="Schema comparison of DEV, TEST and PROD in one matrix: a different default, a missing index, a shorter column, an extra column and a changed view definition">
</picture>

- Compare any number of connections or schemas – Dev, Test, Prod, customer databases – in one matrix: tables, views,
  columns (type, length, NULL, default, identity, invisible), keys, foreign keys, checks and indexes. Sides with the same definition
  share a colour; keys, checks and indexes with the same content but another name are the same. What a user with few rights
  cannot see is marked as not compared, never as missing.
- Views and materialized views compare by their query – spaces, comments, letter case and the own schema do not count –
  with `WITH READ ONLY`/`CHECK OPTION` or their refresh options, and by status (an invalid view is a difference). A click
  on the definition shows the text of each variant.
- "Forgot the ALTER on Test?": a DDL proposal aligns one side with another for the objects you tick in the matrix – views
  created or replaced in the order they build on each other, invalid ones compiled; drops, renames and recreating a
  materialized view only as commented-out hints – that runs on the target connection right from the dialog (with the usual
  confirmation, also on a connection in the background) or opens in its SQL editor. Comparisons can be saved and copied as
  Markdown; the search and the opened rows stay when you come back.
- Single columns to another database: pick them in the "Columns" view (or mark their headers in the grid) and right-click
  – `ALTER TABLE … ADD` with their comments and the foreign keys made only of them, to copy or to open in the SQL
  editor of another connection.

## .NET and EF Core

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="images/linq-console-dark.png">
  <img src="images/linq-console-light.png" alt="LINQ console with completion, the SQL EF Core generates and the result">
</picture>

Link a connection to your EF Core project (EF Core 8 or later) and FerretSharp loads the compiled model in a separate
process – using your project's runtime, provider and value converters. The model is cached until the build output
changes, and a new build is picked up automatically:

- **Names**: entity and property names next to tables and columns (or in front of them), searchable everywhere.
- **Values**: enum members and converted values (`Gewerbe (2)`, `true` for `'J'`), also as dropdowns in filters and
  when editing – flags enums as a list of check boxes – including `[Display]` names from your resources.
- **Relationships**: navigations without a foreign-key constraint become navigable relationships.
- **LINQ console**: paste a query from your code – unknown variables become suggested declarations, your context and
  cancellation token are recognized, and `using` lines at the top are taken along. FerretSharp shows the SQL EF Core
  would send and runs it in the workspace's session,
  so your uncommitted changes are visible. A script that builds a context or connection of its own, or takes a connection as a
  value, is refused – it would write past the workspace's transaction. Completion knows your DbSets, properties, enums and the LINQ/EF methods.
- **Code generation**: the grid's filters as a LINQ `Where`, rows as C# objects or `HasData` seed data – and, DB-first,
  the entity class and its `IEntityTypeConfiguration` for a table the model does not know yet (or the property and
  configuration line for a new column), in the style of your project.
- **Report**: one page shows how your model and the database fit – tables without entity, columns without property,
  entities and properties without counterpart, columns whose type, NULL, length or precision does not fit
  (`DateTimeOffset` on `DATE`, `HasMaxLength(200)` on `VARCHAR2(100)`, each with what will fail), relationships only in
  the model or only in the database, and columns no code uses. Tiles with the counts, sections that fold, and what to do
  about each entry: create the entity or the constraint, copy the property or navigation code, or mark a table as meant
  to have no entity – in a file you can share through your repository (audit tables are left out by themselves).
  Entities on tables that exist but are not in the connection's list have a group of their own, and the report says when
  the model or the code usage is out of date.
  With a linked project, the entries the preview can bring into it have *Into project…* next to them. Computed from what
  is loaded: no query of its own – except for *Data quality*.
- **Data quality**: a section of the report that looks at the rows, also without a C# model. *Check* counts orphaned values
  – rows whose foreign key leads nowhere – for every relationship no enabled and validated constraint vouches for: those
  only the C# model has, disabled or never validated foreign keys, and those inferred from a column name (views only if
  you tick them; audit tables are left out). *Show rows* opens the table with the filter that finds them; without orphans,
  *Create constraint* or *Enable…* makes it a guarantee. It also names values your enums have no member for (combinations
  of flags count as known) and sequences whose next value is not above the highest key, before an `INSERT` fails with
  ORA-00001 – through an identity column, a default or the one trigger that fills the key; *Correct…* shows the DDL
  first. Oracle only tells the end of the block a sequence has cached, so one that is behind by less than its cache is not
  found. The check reads one table after the other on a session of its own, goes on while you work elsewhere, and
  can be cancelled or skip a table; the head of the section says which one it is at. The numbers of the last check stay (no values), and the next one shows what changed.
- **Usage in the code**: per column, the methods of your solution that read or write its property or query the table,
  read from the compiled code – a click opens the line in Visual Studio. Properties no code uses are marked
  – "not checked" where the entity or its base class is outside the projects read –, and the designer warns before
  dropping a column the code still uses or EF Core itself needs. Uses open in your *work clone* of the connection group.
  Columns your code filters on (`Where`, `Any`, `First…`) without an index that starts with them are marked, in the list
  of columns too; the table designer names them, and *Create index* next to each opens a draft of the index.
  Projects not built or changed since their build are named; *Build projects* builds the solution and shows how many of
  its projects are done.
- **Designer changes into your project**: after the table designer ran its DDL, *Write to project* brings the entity
  along – a new column becomes a property and its configuration line, a changed length, precision or NULL adjusts what
  your project configures, a dropped column takes its property with it. A table without entity becomes new files where
  your entities and configurations lie, with its `DbSet` and registration. Each file is shown as a diff first and written
  only into the *work clone* of the connection group, never into the linked clone of a connection – nothing is built or
  committed. A rename writes the new column name (`HasColumnName` or `[Column]`, as the entity does it) and keeps the
  property's name – rename it with its uses in Visual Studio; a changed type replaces the property's C# type unless a
  converter or an enum mapping decides it.
- **Table changes into your project**: no matter where a table changed – SQL editor, schema compare, a migration, a
  colleague –, its *Columns* view shows a bar when the C# model of your linked project differs from it, and *Bring into
  project…* opens the same diff preview, built from the difference: a column without property, a property without
  column, a length, precision or NULL that differs, a type that does not fit. Each difference has a check box – adding, facets and type
  are on, removing a property never, since the database may just be behind your code; a `bool` on a text column without
  converter is offered unchecked, since a converter is more likely missing. A property without column and a
  column of matching type are offered as a rename – checked when the column came while FerretSharp ran, since an old
  column without property is rather one your code does not use; when more columns fit, you pick one. After DDL the
  status bar names the tables whose model differs in a new way, each with a link to its preview. Entities on views count
  too (a view of an entity that also maps a table is left to the table); with several entities on one table, the
  leading one is written and the others are named.
- **Model file**: can't build the project (packages from a private feed)? A colleague exports the model as a file, and
  you link that instead – names, enums and relationships without a build and without running the project's code.
- **App statements**: attach to your app while it runs (debugging in Visual Studio, `dotnet run`) – no code change – and
  see every statement it sends through EF Core, grouped by origin (LINQ, lazy loading, raw SQL, `SaveChanges` …), the
  most frequent and most expensive ones, and N+1 patterns. Each statement names the places in your code that sent it, with
  how often, file and line – measured on the call stack, a click opens the line in your editor, from the very files the
  running app was built from. Statements your app canceled are marked, and the page says how many are missing because
  their text is too long to be recorded. Look a statement up in V$SQL of the app's connection with its
  plan, or open it in the SQL editor. Local apps of your own user only, EF Core 7 or later for the origin.
- **Server load**: how busy the database server is – host CPU, active sessions against the CPUs, what the sessions
  wait for, a chart of up to the last hour – and its top statements by CPU, time, executions or reads, either for the time
  you watch or since each was loaded (like SQL Developer’s reports), with plan, Excel export and the sessions running
  right now. Only views outside the Diagnostics and Tuning Pack; needs `SELECT_CATALOG_ROLE` or grants on the V$ views.
  A statement's details open in a dialog with folding parts (SQL, origin in code, plan) and step through the list. With a
  linked C# project they name the methods of your solution that may send it – guessed from its tables and the columns it
  filters by, ranked, with a meter of how much of the statement each covers – and a click opens the line in Visual Studio.
  Projects of the solution that are not built are marked there, as their methods are missing, with *Build projects* at hand.
- **Agents (MCP)**: let Claude Code or another agent ask FerretSharp about your databases while it works on your code.
  Switch the MCP server on in *Settings › Agents*, copy the command shown there into a terminal once, and release a
  connection for agents in its dialog (*Schema only*; off by default, and an import or a duplicate never releases one).
  The agent then finds tables also by their entity name, describes a table with its entity, properties, enum values and
  mismatches, finds the ways between two tables over every kind of relationship, reads DDL and PL/SQL source, searches
  PL/SQL, and asks the model report and the usage of a column in your code – only for connections open in FerretSharp,
  read only. With *Schema and data* it also reads rows: a table through the filter model with filters, sort and columns
  (at most 500 rows), a count, the estimated plan of a query (not where columns are hidden) and – not on Production, not where columns are
  hidden and not where the database user sees a database link (only its own and public links count, a view of another schema over that schema's link is not caught) – a plain query of its own (it reads whatever the database user may read, the V$ views too), all on a read-only session of
  its own, never in your transaction; enum and bool values come as the grid shows them, every
  value and answer has a size limit. Columns you list under *Hidden from agents* (`*.EMAIL`, `CUSTOMER.IBAN`) never
  reach it: reading a table leaves them out, and that connection has no free queries (a view under another name still
  shows the value – hide its column as well). With *Schema and data* the agent can also list your SQL scripts (personal,
  group and general folders) and run those that are a single plain query, its values bound to the script's `@param`
  parameters – also on Production, not where columns are hidden or a database link is visible. Neither a query nor a
  script may hold a PL/SQL function of its own or an external table, and other text than ASCII and accented letters goes
  into a bind. Taking the release back, hiding a column or marking the connection as Production counts for a call that is
  still running, too. Tick *Agents may act in the window* in the connection
  dialog and the agent can open a table with filters in a new tab, put SQL into a new editor tab without running it, and
  propose changes: a dialog lists them with the agent's reason and how many rows would go, *Reject* is the default, and only *Accept as pending*
  makes them pending changes of the table's tab – writing and commit stay yours. Never on Production, never in a locked
  workspace or over pending changes of your own; tabs an agent opened carry a small robot, at most five at a time. With
  *Schema and data* the agent can also ask what loads the server – the top statements since loading and the sessions in
  a call – and who waits for whose lock, also on Production: SQL text without its string literals and comments, sessions with
  database user, program and module, never OS user or machine (an externally identified database user such as `OPS$…`
  names the OS account and comes as `(external user)`). Turn on *App statements for agents* in *Settings › Agents*
  and it also reads the statements of the app you attached on the *App statements* page (errors only as their ORA code, numbers masked where that app's connection hides columns).
  It reaches FerretSharp through
  `FerretSharp.exe --mcp` and a pipe only your Windows user can open; no port. The dock shows every call – SQL with its string
  literals, numbers and comments masked –, the status bar how many agents are connected. A help topic *Agents (MCP)* in the help dock explains setting up, each release level with
  its tools and limits, and what agents never do – linked from the agents' dock and from *Settings › Agents*. The help
  dock also opens beside a page such as the settings and without a connection – only beside the page it was opened on or
  that one of its links leads to.

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="images/model-report-dark.png">
  <img src="images/model-report-light.png" alt="Report on how the C# model and the database fit: tiles with counts, a relationship only in the model with Create constraint, and columns whose length or NULL does not fit, each with what will fail">
</picture>

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="images/app-statements-dark.png">
  <img src="images/app-statements-light.png" alt="Statements of a running app grouped by origin – lazy loading, LINQ, SaveChanges – with an N+1 pattern marked">
</picture>

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="images/server-load-dark.png">
  <img src="images/server-load-light.png" alt="Server load: host CPU, active sessions and what they wait for, a chart of the last minutes and the top statements by CPU">
</picture>

## Install, updates and your data

**Requirements**

- Windows 10 or 11, x64, with the WebView2 runtime (part of Windows 11; FerretSharp says so at the start if it is missing).
- Oracle Database 19c or later (12.2 should work). Plain TCP connections (host/port with service name or SID, or a TNS
  alias); no Oracle client installation needed.
- Optional, for the .NET features: an EF Core 8+ project that builds, and the .NET SDK.
- Third-party components and their licenses: `THIRD-PARTY-NOTICES.txt` next to `FerretSharp.exe`.

**Install**

1. Download `FerretSharp-win-Setup.exe` from the [latest release](https://github.com/JuliusFo/FerretSharp/releases/latest)
   and run it – it installs FerretSharp for your user (no admin rights) with shortcuts on the desktop and in the start
   menu. The installer is not signed, so Windows SmartScreen warns once: *More info › Run anyway*.
2. From then on FerretSharp checks for a new version at start and every 4 hours while it runs (*Settings › Updates*:
   hourly, daily, only at start, or off) and shows it in the status bar; *Download* fetches it, *Restart now* installs it – it asks first when other FerretSharp windows of the same installation are open, as
   installing ends them, and waits while a rollout or DDL run executes. Nothing is downloaded or installed without your
   click. The update dialog loads the images of the release notes from this repository on GitHub.

Without installing: `FerretSharp-win-Portable.zip` – unzip anywhere and start `FerretSharp.exe`; it updates itself the
same way.

Coming from the zip of 3.28 or older: run `FerretSharp-win-Setup.exe` once and delete the old folder by hand. Settings,
connections and workspaces stay where they are.

**Bring your connections along:** *Connections › Import…* finds DBeaver and SQL Developer on your computer (or takes a
file: DBeaver's `data-sources.json` or project export `.dbp`, SQL Developer's export, another FerretSharp's export or
`connections.json`). A preview shows each connection with its environment – guessed from the name where the source has
none, and read-only until you pick one –, the user, whether you have it already and what else it brings (default schema,
app environment, columns hidden from agents). A project that cannot be read is named, the others are imported; if a
connection changed in another window meanwhile, nothing is saved and the preview is shown again. Passwords are never imported; you
enter them on the first connect. *⋯ › Export…* (or *Export group…* on a group) passes connections on, without passwords.

Settings and workspaces live in `%APPDATA%\FerretSharp` (uninstalling keeps them); passwords are stored in the Windows
Credential Manager, never in files. Caches live in `%LOCALAPPDATA%\FerretSharp\cache`: the schema of each connection as read
last (production ones too), the C# model and the index of code use; switching off *Show the schema from last time at once* and
*Changes since your last visit* in the settings stops keeping the schema there. The schema history lies with the settings; it holds names and definitions, no values of rows. On production connections the log holds neither bind values nor text literals of a statement (a number written into it stays) and the SQL history no bind values; what looks like a password handed to a call is masked in both on every connection; of an Oracle error both keep only its codes (Oracle 23 puts values into the message); the workspace
files keep what you work on – SQL text, filter and variable values – like an open document. One FerretSharp runs per data folder: starting it again brings the open window to
the front.

> [!IMPORTANT]
> FerretSharp guards against accidental writes in many places, but the only real guarantee is on the database side – a
> read-only transaction stops neither DDL nor a function with an autonomous transaction that a SELECT calls:
> **for production, use a database user with SELECT grants only.**

## Keyboard shortcuts

The defaults – every one of them can be changed under *Settings › Shortcuts*, which also lists the fixed keys.

| Keys | Action |
|---|---|
| <kbd>Ctrl</kbd>+<kbd>Shift</kbd>+<kbd>O</kbd> | Switch connection |
| <kbd>Alt</kbd>+<kbd>O</kbd> | Back to the previous open connection (it stays connected in the background) |
| <kbd>Ctrl</kbd>+<kbd>1</kbd> … <kbd>Ctrl</kbd>+<kbd>9</kbd> | Switch to the first to ninth workspace (pinned first); a key you gave to another action or a connection stays there |
| <kbd>Ctrl</kbd>+<kbd>Enter</kbd> | Apply filters · run the statement at the cursor (SQL) · run the code (LINQ) |
| <kbd>F5</kbd> | Refresh |
| <kbd>Tab</kbd>, <kbd>←</kbd> <kbd>→</kbd>, <kbd>Enter</kbd> | Go to the tab bar, move along the tabs, show one; the same with <kbd>↑</kbd> <kbd>↓</kbd> for the connections on the start page |
| <kbd>Ctrl</kbd>+<kbd>F</kbd> | Find a column · search in the editor |
| <kbd>Alt</kbd>+<kbd>←</kbd> / <kbd>Alt</kbd>+<kbd>→</kbd> | Back / forward along foreign-key jumps |
| <kbd>Alt</kbd>+<kbd>Enter</kbd> | Form view of the focused row · compare the selected rows |
| <kbd>Alt</kbd>+<kbd>↑</kbd> / <kbd>Alt</kbd>+<kbd>↓</kbd> | Previous / next row in the form |
| <kbd>Ctrl</kbd>+<kbd>Z</kbd> / <kbd>Ctrl</kbd>+<kbd>Y</kbd> | Undo / redo a pending edit in the grid |
| <kbd>Ctrl</kbd>+<kbd>S</kbd> | Write pending changes (no commit) |
| <kbd>Ctrl</kbd>+<kbd>Shift</kbd>+<kbd>Enter</kbd> | Commit |
| <kbd>Ctrl</kbd>+<kbd>Shift</kbd>+<kbd>U</kbd> | Show or hide the open changes in the dock |
| <kbd>Ctrl</kbd>+<kbd>Shift</kbd>+<kbd>Q</kbd> / <kbd>Ctrl</kbd>+<kbd>Shift</kbd>+<kbd>L</kbd> | New SQL editor / new LINQ console |
| <kbd>Alt</kbd>+<kbd>X</kbd> | Run the whole SQL script |
