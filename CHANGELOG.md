# Changelog

All notable changes to this project are documented here.
The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/), versions follow [SemVer](https://semver.org/).

## [Unreleased]

### Security
- Passwords handed to further calls are masked in the SQL history and the log, too: `UTL_HTTP.SET_WALLET`, `UTL_SMTP.AUTH`, `DBMS_LDAP.SIMPLE_BIND_S`, and names with `PWD`, `PASSWORT` or `KENNWORT`; in queries and DML the arguments of such calls. An entry with one no longer runs as it was. Older entries stay as they are.
- Answers to agents mark every invisible character, not only format characters, so text hidden in a value of the database is visible to the model.

### Changed
- *Data quality*: the head of the section names the relationship, column or sequences being checked, with its time and *Skip* – also when its row is not shown.
- *Create constraint* on the report page is no longer offered for a table reached through a synonym, as in the *Constraints* view; it could not be created there.
- *History of the row*: the columns stand as in the grid, pinned ones in front, with the mark of an invisible one; the tooltip of a changed value holds both values, and values can be selected and copied.
- The search of the schema history finds every word in any order, like the explorer (`kunde adr` finds `KUNDE_ADRESSE`). With *Changes since your last visit* switched off, the dialog says that nothing is recorded.

### Fixed
- Schema history and *Changes since your last visit*: tables that come into sight or leave it with another right no longer count as new or removed, and a login that sees only a part of the schema is told what that means. DDL that ran in FerretSharp counts as yours on every connection to that database, also when it ended with the connection, and with it the foreign keys that follow a renamed or disabled key. Entries of a C# model that loads or is built later count, mended ones no longer do.
- Schema history: *changed* says what changed when it is the object itself (partitioned, a view in place of the table). Something that happened twice is listed twice, and a search says when entries do not hold all of their changes. Its file stays small when a whole schema is imported anew.
- An open tab of a PL/SQL unit and the lists of synonyms and grants of a schema follow DDL and *Reload schema*.
- Deleting a connection names files of the schema cache that could not be removed.
- An idle session whose line a firewall had dropped was not replaced: every click in the explorer waited 60 seconds, time travel and data diff without end. The keep-alive now opens a new one.
- *Disconnect session …* is offered for read-only workspaces, too, when their session no longer answers.
- Disconnecting, closing a workspace and quitting no longer wait for workspace files on a share that does not answer; the sessions close at once.
- After a refused login no session of any connection to that account tries again by itself with the same password, whatever the reason the database gives, except those that pass by themselves – and also when the answer comes after you left the view. Only a few codes counted, and each connection on its own, so an account could be locked. Connecting again by itself, one connection of an account goes ahead of the others.
- Connecting again by itself goes on for ten minutes after the computer woke up; after a night asleep there was one attempt, often before the VPN was up.
- Schema history and *Changes since your last visit*: a package whose body was dropped is told as invalid; it was never reported.
- A data quality check ends when no session can be opened or the connection is lost, and keeps the numbers of before; it went on for hours with every entry failed. A double click on *Skip* no longer skips two entries.
- On a read-only connection, a check that takes longer than the database's undo reaches is reported at once instead of running up to four times.
- *Server load*: after a long pause the first look no longer hangs, and one connection that does not answer no longer holds up the pages of the others without end.
- Connecting again while a data quality check ran marked everything not checked yet as failed and hid the numbers of the last check.
- The C# model of a project on EF Core 11 did not load. Columns used by the named query filters of EF Core 10 count as needed.
- The hint that a script file is gone could vanish, and *Save* asked whether to replace a file that is not there.
- A write without the right on the table says so with a newer Oracle 23, too (ORA-41900).
- When the check of the schema in the background finds the connection lost, the banner appears at once, also with the keep-alive switched off.
- Escape and Tab no longer leave a dialog when the button just pressed goes away.
- *New since …* names nested and generic classes as the report does.
- The labels of inserted rows, unique keys and synonyms are easier to read in the light theme.
- The history of a row of a wide table reads in two round trips instead of dozens. After DDL on the table it more often reaches back to that DDL instead of a shorter period.

### Internal
- The compiler checks every reference in documentation comments. A later .NET SDK that reports .NET 8 as out of support no longer breaks the build.

## [3.86.0] - 2026-12-28

### Added
- *Data quality* on the report page, also without a C# model: *Check* counts orphaned values of every relationship without an enabled and validated constraint, values your enums do not know and sequences that are not above their highest key. *Show rows* opens the table filtered to them, *Create constraint*, *Enable…* and *Correct…* offer the DDL that puts it right. It reads on a session of its own, goes on while you work elsewhere, and keeps the numbers of the last check (no values) to show what changed.
- *Schema history* of each connection: what changed in tables, views, columns, constraints, indexes and PL/SQL units, by day, with before and after and a search for a name. Open it from the status bar, the command palette or the menu of the connection.
- *Look for changes in the background* (*Settings › Connection*, on): while a connection is open, a short query asks about every 15 minutes whether something moved in the schema; only then its structure is read again. The status bar and the schema history show what changed.
- *History of the row…* in the cell menu, the command palette and the data diff: when a row was inserted, changed or deleted and which values changed, without an audit table. It reaches back as far as the database's undo does (or to the last DDL on the table) and says since when; for tables with a primary key, read only.

### Changed
- *Changes since your last visit*: connecting reads the structure of the schema only if something moved since it was read last. DDL that ran in FerretSharp no longer counts (what became invalid by it does); the schema history marks it. A PL/SQL unit or view that became valid again and then invalid once more counts again.

### Fixed
- Data diff and time travel on a table of another owner explain the missing right `FLASHBACK` with a newer Oracle 23, too (ORA-41900).
- Form: the tooltip of the footprints below "Referenced by" announced a linked tab even when they open the detail pane under the grid. All tooltips of the footprints follow at once when another window changes *Open linked in*.

### Internal
- A test of the MCP server no longer fails now and then: the last answer to an agent may still arrive when the agent is gone. It had stopped the first release run of 3.85.0.

## [3.85.0] - 2026-12-27

### Security
- A column hidden from agents by a synonym of its table was shown again once the table was listed by another synonym. Every synonym in the explorer's lists counts now; for a table of your own schema take its own name.
- Crash reports of the WebView2, which may hold what a window showed, are no longer sent to Microsoft.
- The SQL history of a connection whose environment was marked as production later loses the bind values of its older entries, too, with the next statement.
- Deleting a connection names files of it that stay in the data folder, such as copies of a broken history; they hold SQL and values.
- Values between typographic quotes (`’…’`, pasted from a document) stayed readable in the log of a production connection.
- Reading the C# model no longer sends anything to your project's own database through EF Core. Code in the constructor of the DbContext, in its design-time factory or in `OnModelCreating` that opened a connection or ran a command through EF Core did so for real, at each connect and after each build. It is stopped now; a project that cannot build its model without a database says so instead of loading, one that catches the error (a `DbException`) loads.
- The connection dialog no longer undoes what another window changed while it was open: a connection made read-only or taken back from agents in the meantime stays so. If both changed address, user, environment, protection or agents, nothing is saved and the dialog shows the current state; the production flag of its environment counts as well. Managing environments, renaming a group and moving a connection no longer write over another window's changes either.
- The connection dialog refuses a user that also holds a password (`app/secret`); it ended up in the connections file.
- Withdrawing an agent's access, hiding a column or marking a connection as production also applies to a call that is still running: its rows are no longer handed out.
- Numbers in the statements of the attached app are masked for agents if any of several connections that fit the app hides columns.
- An agent's proposal shows each part of a key on a line of its own and counts the deletions; invisible filler characters in it are refused.
- An import no longer undoes what another window changed while its preview was open: a connection made read-only or taken back from agents in the meantime stays so, and the preview is shown again.
- An imported environment called "Production" that is not marked as production no longer looks like the real one.
- The import refuses users and TNS aliases with invisible characters or marks that turn the writing direction, and a user that also holds a password. The password prompt shows user and address apart.
- The import preview shows of a JDBC URL only what reads as an address, so no password in an unusual one.
- Filler characters nobody sees (such as the Hangul filler) count as invisible in imported connections and environments, in links and in the connection dialogs.
- The import preview names the DbContext of a linked project beside its build configuration.
- A pattern for columns hidden from agents that holds an invisible character hid nothing, though it looked right. It hides the column that was meant, and saving such a pattern is refused.
- An agent's proposal draws blanks at the start and end of keys and values, and spaces that only look like blanks.
- A link with invisible characters in a column name or its address is refused, and such characters in its filter values are written out in the question before it opens.
- A free query of an agent could write outside production: a PL/SQL function hidden behind an unusual quote character (`q'…'` with, say, an emoji as its delimiter) got past the check for plain queries. Such delimiters and queries that declare a function are refused now, in the SQL editor with a message. `DBMS_XMLGEN` opened a second way. For agents, a query is refused if it declares a function, names a package that can run SQL given as text (`DBMS_…`, `UTL_…`, except a few that only work on values) or an external table, or holds characters other than ASCII and accented letters outside its comments; other text goes into a bind.
- Characters that are invisible or turn the writing direction are written as escapes in generated C#; the preview could show something else than the code said.
- *Into project*: the linked clone of a connection is recognized through a junction or symbolic link, too, and never written into. Git is not started in a work clone whose `.git` file or common folder (`commondir`) lies on a foreign network share – paths in the clone's Git configuration are not checked –, and project files that are links are not read.
- Credentials a trigger hands over (`utl_http.set_authentication('user', '…')`) no longer appear in the SQL history or the log.
- The build configuration of a linked project must be a plain name such as *Debug*. In an imported connection it could lead to a DLL outside the project shown, which then ran on connecting; the import preview shows it next to the project now.
- Agents get the source paths of a column's uses relative to the solution, no longer with the folders of the computer and the Windows user name.
- A project that a solution names on another computer is no longer looked up there; the code usage lists it as missing. The same goes for source folders the linked project names on a network share it is not on itself.
- An error of a copy from production into another connection no longer keeps row values in the notice history.

### Added
- *Settings › Appearance › Open connections in the bar* shows every open connection of the window side by side in the workspace bar, each with its environment and its workspaces; one click switches to a workspace of another connection. Ctrl+1 … 9 count over the whole bar, the × of a connection's last workspace disconnects it (asking about uncommitted work first), and a right-click on a connection's name opens its menu. Off by default. (WP-121)
- A filter over relationships: "customers that have an order with *STATUS = Open*", "customers that have no order". *+ Relationship* in the filter bar follows foreign keys, the relationships of the C# model and those inferred from column names, table by table; the last table gets conditions like any filter, with OR and NOT groups. It works in presets, links, time travel, as SQL condition and as LINQ, and says when a foreign key on the way has no index. A link with such a filter needs this version or newer. The data diff is not available while one applies. (WP-80)
- *App statements* names the places in your code that sent each statement, with how often, file and line – also for `async` queries, lazy loading and `SaveChanges`. Unfold a place for the methods that called it, click it to open the line in your editor. No change in the app and no linked project needed. The server load shows these places for the statements of the attached app before its estimated candidates. Attaching reads the app's compiled methods once: about a second for a very large app. (WP-45)
- Columns your code filters on without an index are marked *no index* in the *Columns* view, too, and the table designer names them. *Create index* next to each in *Usage* opens a draft in the *Indexes* view.
- *Reload schema* in the command palette, as the ↻ at the top of the explorer does; give it a key under *Settings › Shortcuts*.
- *App statements* marks statements your app canceled, with the time until then, and says how many are missing in the figures because their text is too long to be recorded (from about 32,000 characters) or the app sent more than could be read.

### Changed
- After a statement, commit or rollback only the table tab you see reads its rows again; the others do when you open them. With many tabs over a VPN the next statement no longer waits behind their reads.
- After a build of your C# project the model is read once for all connections linked to it, not once per connection.
- When a connection was gone for less than an hour, for example after a dropped VPN, FerretSharp no longer reads the whole structure again for *changes since your last visit*. What others changed meanwhile shows with the first connect after a longer break.
- *Server load* pauses while its window is minimized. A statement that runs for minutes is looked at less often.
- Copying whole columns with more than 100,000 cells says so at once if the number of rows is known, instead of reading up to the limit first, and offers to save all rows as CSV or Excel.
- The SQL history keeps at most 5 million characters beside its 500 statements; the oldest go first.
- Hints, table heads, column types and `NULL` are easier to read: text now has a contrast of at least 4.5:1 on the backgrounds of the app, in the light and the dark theme. The accent of the light theme is a little darker.
- Tabs, the connections on the start page and the rows of *Usage*, *App statements* and *Server load* can be used with the keyboard: Tab goes to them, the arrow keys move between tabs and connections, Enter opens.
- The cell menu names the column where two foreign keys lead to the same table.
- *Escape* closes the question about a refused or conflicting write like *Cancel*; the changes stay pending.
- *Close tabs* after an error of the tab bar names the pending changes of the tabs that close and drops only those; what is written stays in the transaction. It waits while a write or statement runs.
- Copying a link says when selected rows are no longer loaded and so not in it, and when it is so long that some browsers may not hand it over; the page behind https links says the latter, too.
- The question about a link names the foreign key columns of a relation filter, so two relationships to the same table can be told apart.
- The import preview shows the default schema, app environment and columns hidden from agents it brings, and says that a connection exists as production also when you add a copy.
- The notice of SQL an agent put into the editor says how many statements it holds and how many of them are more than a query.
- An agent's message may have at most 8 MB, at most 16 of its calls wait at once, and it gets at most 1,000 characters of a script's description.
- The server load's list *Since loaded* says when it was read, and is read again when you come back to the page.

### Fixed
- Starting a schema comparison right after canceling one or choosing other sides could leave the page without its result for a moment.
- Entries of the status bar no longer break into two lines when space is short; the notice of changes since the last visit is shortened and shown in full in its tooltip.
- While a grant, revoke, dropped synonym or new view was still running, opening the next row took the running one's error with it, and its end closed the row just opened. The other rows wait now. Closing the tab cancels what still runs, as in the table designer, and says how it ended.
- The *Errors* view, the jump to the source and the marker of a trigger pointed to a line in its header.
- In a schema that is not your own the explorer lists its triggers, a hidden package body no longer reads "has no body", and an empty list says that you may lack the rights.
- Before a revoke you are told that others lose the privilege, too, also if the grant option is on another row it takes along.
- An object reached through several synonyms is found by each of them: in the explorer, quick open, the SQL editor and the C# model.
- A canceled source search no longer says that nothing contains the text, or shows the hits of the search before.
- The column search of quick open no longer fails as a whole if one other schema cannot be read; it names it.
- *Changes since your last visit* no longer counts a materialized view whose table got new rows, no longer starts over when its file was in use for a moment, comes after a failed check once the schema is read, and stays in reach after you looked at it.
- After you point a connection at another database, the explorer no longer starts with the objects of the old one.
- After a start with the cached schema, known differences between the C# model and the database are no longer called new.
- Reloading the schema twice in a row no longer reads everything side by side, and stops comparing open tabs once the connection is lost.
- *Privileges in the schema* stays quick with many thousands of grants.
- Quick open finds `OWNER.NAME`. *Dependencies* of PL/SQL name what is behind a database link, and a materialized view no longer uses itself.
- A record diagram showed only one row of a view without a key and hung the neighbors of all others on it. It names the relationship now and offers to show the rows in a tab.
- An owned type used twice (delivery and billing address) crashed the record diagram, and the query designer joined over the column of the other address.
- One relationship that could not be read, or a cancel, kept the whole record diagram from opening, also after a restart. The others are shown now, with a line about what is missing. It also says when some of the rows it started from are gone. Copying rows to another connection names such relationships, too, instead of copying rows over columns of different types.
- After *Disconnect session* an open record diagram reads again; in a locked workspace F5 shows the rows as they are now; relationships of the C# model that come while it reads are no longer missing.
- The query designer asks for the columns again on F5: a column that allows NULL since was still joined so that rows went missing. It warns if a join may repeat rows or compares CHAR with VARCHAR2, asks before a way replaces a query with columns, and keeps line breaks in values as they are.
- *Paths* ends quickly also if there are only a few ways through a large schema, and agents get the ways found within five seconds.
- One table that could not be read took all names beside foreign keys until the tab was opened again. Names over disabled keys or `TIMESTAMP(9)` keys, which could be wrong, are gone.
- In a query result, the menu, the form and the key icons of an audit table follow the relationships of its base table, too, and lead to its base row. Names beside the values were shown already, but there was no jump to them.
- A right click on thousands of marked rows, a record diagram with many rows and tooltips of tables referenced by hundreds stay quick and readable.
- A script tab restored at the start could put its old text over a `git pull` with the next save, without asking. So could a tab whose bar said "no longer exists" although the file was there.
- Saving a script is refused if it could not be opened again (over 1 MB) or if the file holds bytes that are no text; form feeds and Unicode separators in values stay. A file in use for a moment is looked at again, and an error after the tab was closed is said.
- Started from cells of a view without a key, a script gets the values of all marked rows; the value of a CHAR cell is found again.
- Formatting keeps the case of names inside JSON functions and of passwords without quotes, where Oracle reads it.
- Completion replaces the whole name in quotes and behind `$` or `#`, offers the columns of the query the cursor is in, and no longer stays empty because one table cannot be read.
- Fewer wrong marks "not in the schema cache": expressions after `SEARCH` and `CYCLE`, `NTH_VALUE … FROM FIRST`, `TRANSLATE … USING`, `RECYCLEBIN` and others. Enum hints no longer guess the table of a column from a subquery, and long `IN` lists do not hold up typing.
- The actual plan keeps your hints also without a blank and as `--+`; steps that never ran are no misestimate; the estimated plan of an adaptive join shows one branch, as DBMS_XPLAN does.
- A file dragged onto the window was opened by Windows with its program – a script or program would have started. Files are refused now.
- Ctrl+R, and F5 once *Refresh* has another key, loaded the whole page anew and dropped what was typed without a question. These keys, printing and the browser's own search do nothing now unless you assign them.
- With monitors of different scales, windows did not come back to the monitor they were on. A window closed while minimized now opens maximized again if it was.
- Without the WebView2 runtime an empty window came up. FerretSharp now says at the start what is missing and where to get it.
- A downloaded update that could not be installed was offered again and again. A newer version now replaces it.
- A key held down a moment too long ran its action again and again – with Ctrl+Enter the same `INSERT` several times. One press now runs one action.
- <kbd>F5</kbd> while a cell was being edited dropped the typed value without a word. The value is taken first; if it is refused, the cell stays open.
- Ctrl+Enter sets the value in *Set value…* for long text, too.
- *Settings › Shortcuts* warns about more keys that fields, editors or the grid use themselves, and shows a key stored for two actions only at the one it runs.
- A setting changed in one window shows in the others at once, also in a tab's own window; tooltips there name the changed key.
- The search in the settings finds the choices of a setting, for example "dark".
- A relative path for the audit template, display columns or report exceptions is refused with the reason: it meant another folder depending on how FerretSharp was started.
- Closed SQL tabs stayed in memory, with their editor and all rows of their results.
- An export started in a second window that was closed, or whose connection moved, before it ended said its result or error there, where nobody saw it. It now says so in the window the connection is in.
- Started while its data folder could not be reached (a network share before the VPN is up), FerretSharp came up empty, and the next saved setting or connection replaced the files once the share was back. It now says so and offers to try again, and never replaces a file it could not find before.
- A workspace that could not be saved (disk full, file held by a backup) lost its tabs and SQL texts when the connection was reconnected or disconnected, or FerretSharp was closed. Reconnecting keeps them now; before disconnecting or quitting you are asked, with *Try again*. The status bar shows it for connections in the background, too.
- A detail pane with its filters, or a linked tab, along an inferred relationship or from an audit table was gone after a restart when the relationship could not be worked out at that moment.
- The window no longer stops for a moment with each statement, setting and tab while files are written; a long script with a full SQL history made it sluggish.
- A value typed in a tab's own window while a question about disconnecting, deleting or closing was open was lost with the answer.
- A workspace file held for a moment while connecting no longer leaves you with an empty *Workspace 1*; a deleted workspace no longer comes back; deleting a connection no longer stops at the first file in use.
- The order of connection groups, work clones and window places survive a start at which their file was in use.
- PL/SQL tabs of another schema come back after a restart.
- Quick open no longer drops the first letters typed right after the start.
- Single values edited by hand in settings, workspaces or the SQL history cost only themselves.
- *App statements* left out every statement the app canceled – often the slow one you were looking for –, showed it as an error with Oracle, and showed `ExecuteDelete` as unknown origin.
- *Attach again* could attach to another program that had got the process id of your app after it ended, and showed its statements under your app's name.
- After detaching from an app halted at a breakpoint, attaching to it could fail until you restarted FerretSharp, if another diagnostics tool was connected to it at that moment.
- With the server load open in two windows, the first one stopped looking but kept saying "every 30 s".
- The server load named only one schema and module of a statement that several run, and a filter on another one did not find it. A statement whose cursor was gone when it was first seen stayed without a schema for good.
- An unexpected error ended the looks at the server load without a word; it stops with a message now, and *Refresh* starts it again.
- Sorting the list *Since loaded* twice in a row showed the lines of the first sort for a moment.
- After daylight saving time ended on the database server, "last 5 min" counted up to an hour too much.
- The server load needs less memory over an hour with statements that hold literals, and the list of app statements stays quick with very long statements.
- A cell you were typing in closed without a word when a long statement or DDL of the workspace ended. The rows are read again once you are done.
- Right after a changed primary key was written, a value typed in the same row could be lost or go to another row. The row takes no value until it is read again.
- *Set value* on rows not loaded, and Ctrl+Y after *Refresh*, could keep somebody else's value although the grid showed yours.
- The CLOB/BLOB editor, open while another window wrote the same value, reported a conflict with yourself.
- Renaming a connection group failed if one of its connections had been saved before a newer check existed.
- Two writes of the same row taken back with ↶ and repeated with ↷: a value a colleague had changed in between was overwritten, or their row deleted, by the second ↷ without asking. The first one now asks.
- *Copy with related rows* in the mode *Update* replaced a CLOB or BLOB somebody had changed in the target since the preview without a word. The copy stops now and says so.
- Writing a CLOB or BLOB that somebody else had replaced by a very large one read all of it before asking.
- A C# model that finished loading or was built anew closed the cell you were typing in, and the text was gone. The columns wait for you now.
- After a column was dropped, a tab with pending changes showed ORA-00904 instead of its rows after every statement; only F5 still reads them again.
- *Copy as C#* wrote code that does not compile for a join table without a class, for a generic entity and for an abstract base class. The first two are right now; for an abstract class the menu says why there is none.
- The property of a new foreign key column gets the type of the key it references, in the designer and with *Into project*. It became `long` for a `NUMBER(10)` although the key in the project is an `int`, and EF Core then builds no model with a navigation over it.
- *Into project* adds the `using` for an enum or another type of your project that the class did not use yet, and after a dropped column names attributes of other entities that still refer to it (`[ForeignKey("KundeId")]`, `[InverseProperty]`).
- *Into project* wrote a second `[Column]` attribute when a column was renamed whose property already had one for its type.
- *Into project* no longer takes a `global using` of another project of the solution for one of the file it changes, and a new property keeps the blank lines the class has between its properties.
- Suggested configurations no longer use `HasConversion<T>()` for a converter that needs arguments, such as `BoolToStringConverter`, and write a converter inside a class with that class (`Kunde.JaNein`).
- LINQ from a filter over an optional parent left out rows whose column is NULL, with NOT or "≠", if the property in the C# model is not nullable.
- The C# model report, the status bar and *Columns* listed a difference of an inherited property once per derived class.
- The query from the relationship diagram that reads each child once no longer writes `x.x.Nr` for an entity that begins with X.
- In the table designer, a second column of a foreign key got the referenced key's only column again. It gets the column of its own name, or you are asked to choose one.
- After a menu, *Find column*, quick open or a dialog closed, the keyboard was dead until you clicked: the focus now goes back to the cell or editor it came from.
- Some dialogs (import, export, environments, copy) opened without the focus: Escape did nothing, and Enter pressed the button behind them.
- In a narrow window or beside an open dock, *Apply* of the filter bar ran under the bar at the right, and the footer of the grid was cut off.
- The row comparison showed every column with a wide gap.
- Smaller layout and wording fixes: a list without its top border in *Constraints*, headers wider than their page, *Create table* instead of *Edit table* for a new one, *Relationships* as the name of the view.
- A new row that was written, marked for deletion and then taken back with ↶ was inserted by the next commit although the grid showed it as deleted.
- A value typed in a cell while the grid was reading its rows again could land in another row, if the rows had moved. The editor closes now and says so, and *Del*, paste and fill wait for the rows as well.
- What you typed in a cell or in the form no longer replaces a value that somebody else wrote meanwhile and *Refresh* brought in; it was overwritten without asking. A cell says so and shows the new value. The form keeps your text, shows the new value below it and lets you choose; nothing is written until then.
- A CLOB or BLOB opened and edited a second time before it was written replaced what somebody else had written meanwhile without asking. Writing it asks now, as for any other cell.
- In a table without a primary key, a changed CLOB or BLOB replaced what somebody else had written meanwhile without asking. Writing it asks now.
- A CLOB filled by a trigger, edited after another column of its row was written, asked about somebody else's change after that write was taken back with ↶, although nobody had changed it.
- When a table changed – by DDL in another workspace, or found while the schema was read in the background –, its tabs were built anew under a value being typed in a cell, the form or the LOB editor, and the value was gone. Such a tab waits until you have finished and says so.
- Opening a cell with line breaks and leaving it again removed them, or turned Windows line breaks into Unix ones. An unchanged text stays as it is, an edited one keeps its kind of line breaks, and values with line breaks open in the box of several lines.
- The LOB editor could put its text into another row when the primary key had been changed or rolled back before; and the text for a new row that was committed while the editor was open was lost without a word.
- A cell set to NULL and not yet written showed its old value when opened again, and leaving it dropped the change.
- A row with a pending change shows what others changed in its other columns after *Refresh*; it kept the old values until you committed.
- After ↶, new rows stand in the order you added them, no longer reversed. Rows of a table that refers to itself are written and deleted in an order its foreign key takes.
- *Overwrite* in the question about a conflict counts only for that attempt; if it could not go on, a later write overwrote the row without looking again. A double click no longer answers the next question, too.
- *Rollback* and DDL ask again when something was written while their question was open – in a window of its own, for example –, instead of discarding it unseen. *Rollback* now lists what it discards.
- After a commit that Oracle refused, and after ↶ for a table whose tab had been closed, every open tab shows what is in the database again.
- A write that was waiting for a session you had disconnected no longer goes on in the next one.
- *Ctrl+S* in a window of its own no longer replaces a commit that waits for your answer.
- A form says when the row it shows is gone together with a value typed in it, or when you go to another row with one it could not take, and *Del* says when some of the selected rows are no longer loaded instead of leaving them out.
- A tab linked to another one takes the value being typed in one of its cells before it follows.
- Texts with emoji are measured and padded as Oracle does; before, some that fit were refused.
- *Pending changes as SQL* shows the columns the lock really compares.
- An agent's proposal that sets a column of a new row to NULL writes NULL, as its confirmation shows, not the default.
- A value being typed in a tab with a window of its own was also lost without a word when a statement of the SQL editor or the LINQ console wrote, by DDL and rollouts, by copying rows with their dependents into the workspace, by redo, by the answer to a write problem and by discarding changes in the change overview. These wait now, too, until you finish or discard the value.
- *Close tabs* after an error of the tab bar, answered with *Discard*, also dropped the changes of tabs that have a window of their own and stay open.
- Selected rows could turn into other rows: when a row above them was deleted while you had scrolled more than 20,000 rows away, the next row stood there selected after scrolling back – and *Del* took it. The selection is lifted now.
- After a commit made while the LOB editor was open, *Apply* showed the other columns of the row as they were before it.
- A query of an agent ends when you withdraw its access or when the agent ends; it went on loading the database for up to a minute.
- *Into project* says how to try again after a file could not be written.
- The model report of an empty schema no longer shows "100 %" in green.
- Closing a workspace while a value was being typed in one of its cells dropped the value without a word. It now asks you to finish or discard it first. (WP-121)
- An app halted at a breakpoint when you attached to it answered no later attach until you restarted it or FerretSharp, and a trace begun after detaching from a halted app could stay silent. (WP-45)
- A value being typed in a tab with a window of its own was lost without a word when you wrote, committed or rolled back in the main window. That now waits until you finish or discard the value, and says so. (WP-115)
- *Usage* and *Origin in code* named the wrong method for code in async lambdas and in lambdas of top-level statements. (WP-45)
- In a narrow window, many workspaces ran over the buttons at the right of the top bar. The bar now scrolls with the mouse wheel, and the chip in view stays in sight. (WP-121)
- Closing a connection, or FerretSharp, while the LINQ console was still sending a query left its helper process running, with its copy of your build output locked.
- *Refresh* on the server load page right after it had stopped (missing rights, a refused login) could do nothing at all.
- Connecting on a busy machine sometimes listed a step *Waiting for the previous attempt* although there was none.
- Typing fast could lose characters in search fields, the form, the column field of the filter bar and the name fields of the designers.
- The grantee filter of *Privileges in the schema* rewrote a known name in capitals while you were still typing; it now does so when you press Enter or leave the field.
- The form no longer shows another row without a word when the shown row was deleted, another one took its key and both were committed at once.
- The confirmation of a commit on production asks again when changes came in while it was open – from a tab in its own window or a value typed in the form –; they were committed without having been shown.
- *Copy link* says when a view has more filters or values than a link can hold, instead of copying a link nobody can open.
- A link that filters over a relationship of the C# model waits until the model is loaded, with a button to open the table at once; before, the filter was switched off for good, and the grid showed every row.
- A link that fits several connections by name only warns that its address is another one, as it did with a single match, and so does a link whose address cannot be read.
- The question about a link lies above a question that is already open, not below it with the keyboard focus.
- A link copied on a connection with an IPv6 address finds that connection again.
- A link to selected rows names their key as it is in the database, not one changed and not yet written.
- Removing the registration of `ferretsharp://` in the settings lasts; before, the next update registered it again.
- SQL with thousands of bind variables outside an `IN` list – also from an agent – froze the window.
- A script header with thousands of faulty lines reports the first 20 and how many more there are.
- A script started from the cell menu while its tab holds another text opens with its header; saved as a script from there, it had lost its target columns.
- *Close tabs* after an error of the tab bar no longer asks about drafts in tabs that have a window of their own and stay open.
- *Back* and the trail of jumps no longer bring back a tab whose table has been dropped meanwhile.
- A settings, connections or workspace file without the expected structure is no longer reported as empty.
- A settings or connections file whose version was written as text by hand loads again.
- Overwriting a connection with an import keeps its own default schema.
- One damaged DBeaver project or a single unreadable value no longer stops the whole import; the project left out is named. Files saved as ANSI are read, and a project path matters only if you take the paths over.
- The import tells users apart as Oracle does: `"App_a"` and `"APP_A"` are two, `app_a` and `"APP_A"` are one.
- The import refuses values of absurd length, a shared SQL script with thousands of header lines no longer freezes FerretSharp (at most 500 `@param` and 500 `@target` lines count), and a file of display columns names at most 100 per table.
- The setting *App statements for agents* says that comments are left out too, and numbers if the connection hides columns.
- The *Agents* dock shows cancelled calls as cancelled, and long gaps or invisible characters no longer push the rest of an agent's query out of sight.
- A number such as "1.500" from an agent for a column of whole numbers is refused instead of read as 1500.
- An agent can put scripts of more than 20,000 characters (up to 1 MB) into the editor.
- *Disconnect* in the status bar waits until a value being typed in a cell is finished or discarded; it could be lost without a word.
- A middle click on a tab of an overflowing tab bar only closes it and no longer starts scrolling.
- After a written delete, the row below no longer stands there selected (a second Del marked it for deletion too): selected rows and marked cells are cleared when their rows moved, and stay after any other Ctrl+S.
- Copying, filling or filtering by marked cells no longer mixes rows of two filters when another filter or sort order is applied while the rest is still being read; it says so and does nothing.
- In tables with more than about a million rows, the column search, a watched tab and coming back to a tab use the rows actually shown instead of rows far away.
- Double-clicking a flags cell no longer leaves a word of the cell marked behind the editor.
- A NUL character (`CHR(0)`) in a value no longer cuts off the copied text: it is left out and the notice says so; CSV and Excel files keep it.
- SQL editor: a text variable follows the right column in more statements – behind `FORALL … UPDATE`, in the later parts of a `UNION`, `INTERSECT` or `MINUS`, in `INSERT … SELECT` and in `column = (:p)`; before, characters like Ł could become `?` there.
- SQL editor: `SELECT 1dFROM …`, `U'…'`, `UQ'[…]'` and full-width signs are read as Oracle reads them.
- Saving another file for the display columns no longer freezes the app while its network share does not answer.
- A damaged schema cache file no longer keeps a connection from opening; the schema is read from the database instead.
- Schema comparison: an index the target lacks is created in the first run when the index that has its columns there is rebuilt on others in the same script; it was only a hint to rename until the second comparison.
- Table designer: when the audit template is replaced by one with other names while the designer is open, it says that the audit table is not read and offers *Reload*, instead of planning with what the old names had found.
- Table designer: a new constraint follows a column renamed after it, also in the columns a foreign key to the same table references; it kept the old name, and the draft was refused.
- Table designer: a new key on exactly the columns of a bitmap index is reported before the run instead of failing with ORA-01408, and a new foreign key on the columns of a key dropped in the same draft warns that its index may go with the key.
- Table designer: a foreign key to a table outside the list (a view, another schema) shows its name instead of the placeholder.
- Generated configuration no longer contains `HasDefaultValueSql` for required yes/no, number, enum and time span columns whose default is a fixed value: EF Core stored that default instead of `false` or `0`. A note names the default. **Please check configuration generated earlier for this line – but keep it where the default is a sequence (`NEXTVAL`) or another expression:** without it EF Core stores 0.
- Generated C#: a foreign key property has the type of the key it references – EF Core refused the whole model otherwise. Where that is impossible, or the referenced column has no property, a note says why there is no navigation.
- Generated C#: an entity for a table of another schema is mapped with that schema, a property the project stores as another type (an enum as text, a `TimeSpan` as ticks) keeps its `HasConversion<…>()`, and a new entity gets the `using` of its enums. Its name can no longer be that of a Windows device or contain invisible characters.
- Filters as LINQ and the C# of a diagram query find the same rows as the SQL in more cases: combinations of flags compile, conditions over an optional parent mind rows without one, and a condition on a `CHAR` column also works as a parameter. Parameter names and C# keywords no longer break the code.
- Generated C# says what it cannot do like the grid instead of finding other rows without a word: a column that allows NULL behind a property that does not, a required parent without a constraint, whose missing rows EF Core leaves out, and a sort column without property.
- Rows as C#: `HasData` with shadow properties builds, numbers beyond `decimal` and times of day in a `DateOnly` become comments instead of being cut, `required` members are set or named, and enums inside a class are written with it.
- *Into project*: deleting two neighbouring columns, or deleting the last one and adding another, no longer blocks the whole change with "touch the same text".
- *Into project*: a new property or configuration line stays inside its class or lambda when the closing brace is on the same line, and does not end up in a comment.
- *Into project*: if one file cannot be written, the files written before it are put back; one that cannot be is named. Nothing is written if the work clone changed its branch or was linked by a connection since the preview, and the preview is planned again if the C# model changes meanwhile.
- *Into project*: only configurations of the linked context are changed; one that belongs to another context of the work clone is named, also if it is the only one. An old copy of the class in another project or in a Git clone below is left alone. A column your code already maps under another property name gets no second property.
- *Into project*: configuration in a form FerretSharp does not change (a base class, a lambda without block, an extension method, code under `#if`) is named with file and line instead of "configures no length". Files that could not be read are named, too.
- *Into project*: a difference changes only what it names – a length no longer takes the `?` of a string along, a NULL change no longer changes the length. A property whose new type allows NULL loses `[Required]` or `IsRequired()`, and a renamed column keeps its property when a new column took its old name and was renamed too.
- C# model: `INTERVAL YEAR TO MONTH`, `BOOLEAN` and `TIMESTAMP WITH LOCAL TIME ZONE` columns no longer show a difference that cannot be resolved.
- When only a session beside the workspaces dies (watched tab, data diff, time travel, agent), the connection is no longer reported as lost: its next read opens a new session, and open transactions stay.
- Disconnecting over a VPN that went silent takes at most 10 seconds per session, not up to 20.
- Server load, *Since loading*: a statement with several execution plans shows their number; before, it was always one.
- Over a VPN that went silent, reading the schema could hang without *Cancel* or the time limit having any effect.
- An enum member or `false` that is stored as a blank stays that blank. Picking it, or just opening such a cell and pressing Enter, wrote NULL. It can be picked in a filter now, too.
- Where several entities share a table (a class hierarchy, a split table, a keyless type), the table is named after the one that reads all its rows. It was the first by name, so *Open in LINQ console* on vehicles could give `db.Autos`, which finds only the cars.
- The model report names a missing view also when the table beside it exists: every query of that entity fails. The same goes for a missing further table of an entity split over several.
- Agents find a table by the name of any entity on it, also a derived or an owned one.
- An entity whose table exists but is not in the list of tables (a grant without a synonym, a synonym over a database link) is no longer reported as missing; the report lists it in a group of its own.
- With a private and a public synonym of the same name, the C# model is matched to the table of the private one, as Oracle resolves it.
- Columns of a complex type or of an object stored as JSON, and further tables of a split entity, no longer count as missing in the C# model.
- A many-to-many relationship without a join class no longer keeps the C# model from being exported as a file, and its table is no longer called "Dictionary".
- A `bool` with `HasConversion<string>()` or `HasConversion<int>()` shows true and false.
- New builds and model files are noticed again after their folder or network share was gone for a moment, after the target framework changed, after another DbContext was chosen, and for the first build into an `artifacts` folder.
- A model file on a network share that does not answer no longer freezes the window when you disconnect, and a project whose build is still running no longer holds up the C# model and LINQ console of other connections.
- Changes to the schema also reach a C# model that was kept after a failed load or is loading at that moment. C# names no longer stay after the project was unlinked while its model was loading, and matching a very large model file ends when you disconnect.
- LINQ console: a query right after a build restarted it twice, and a build made while it was starting went unnoticed until the first query had used the old one. Cancelling its start no longer takes two seconds, and opening a LINQ tab or disconnecting no longer makes the window wait for it.
- A project file with merge conflict marks gives the LINQ tab a clear message instead of an unexpected error and "starting" forever.
- The log of a failed *Rebuild* or *Build projects* no longer stays on screen after a newer build made elsewhere or after another project was linked.
- "Unused" in the code usage no longer marks columns the code does use through an owned type, a derived type or another entity on the same table, and the designer warns before dropping them. Columns EF Core reads itself (query filter, concurrency token, discriminator) are not marked either, and a property whose entity or base class is outside the projects read says "not checked". The designer names such columns, too, before you drop or rename them.
- The code usage says when projects changed after their build, or when no solution was found and only the linked project was read.
- The code usage finds queries through an interface of the context (`IAppDbContext`) and many-to-many navigations, and opens source files of a submodule or behind a `PathMap` of your own.
- After a build, the column inspector and the table designer read the code usage again, and the report says when the model or the usage is out of date.
- A damaged assembly or project file in the solution costs only its own uses; it could end the app or the whole index.
- Reading your project, its solution and its clones no longer gets in the way of a save in Visual Studio or a `git checkout` at the same moment.

### Internal
- One line per hour in the log tells how much memory FerretSharp, its pages and its helper processes use, and how many connections and tabs are open. Numbers only, no names.
- `samples/` is a whole solution now: services, an app to attach to, tests and a project left unbuilt around the sample model. `tools/e2e/New-LinkedSample.ps1` sets up a test instance with it – database, linked clone, work clone, connections –, and `tools/large-model` generates a model with 425 entities for run times. (WP-123)
- The download is about 8 MB smaller (unpacked): helper files for other processor types are no longer included.

## [3.84.0] - 2026-12-24

### Security
- Generated C# (copied objects, filters as LINQ, the LINQ console) kept a value with a line break in a comment only up to the break; what followed was code. Text from the database could run as code when you ran the console.
- An `INSERT` script with a line break in a value ran parts of the value as commands in SQL*Plus. Line breaks are written as `CHR(10)`, long lines are wrapped (SQL*Plus left them out), text over 4,000 bytes as a CLOB, and a saved script says how to run it with letters beyond ASCII.
- A line break other than LF in a comment of a view could turn the rest of the comment into a statement in the proposed script.
- A table name with a line break or an apostrophe could end up as code in the trigger of an audit table.
- Passwords stayed in the SQL history and the log in three cases: the second one of `GRANT … IDENTIFIED BY a, b`, one inside `EXECUTE IMMEDIATE '…'` in a PL/SQL block, and one in a commented-out line.
- Of a password typed without the quotes it needs (`IDENTIFIED BY 2024Winter`), only the first part was masked in log and history.
- A PL/SQL block or `CALL` that hands over credentials (`DBMS_CREDENTIAL`, `UTL_HTTP.SET_AUTHENTICATION`, a variable for a password) goes into the SQL history and the log without its literals.
- On production, the log leaves out comments and names in double quotes that stand for a value in a statement that failed.
- Copying from production into another connection could write values into the log if the target failed.
- Error texts of the database no longer reach the log of a production connection when connecting, reconnecting and comparing; only their codes do.
- Hidden and reversing characters in an error text of the database are shown to agents as escapes, as in their answers.
- Names of imported connections lose invisible characters, and a link with such a name is refused.

### Added
- Columns that are `INVISIBLE` in Oracle. The data view hides them like `SELECT *` does; *N invisible* above the grid shows them, per tab and without reading again. A column of the primary key and one a new row needs always show. The form, the comparison of rows, the columns view, filters and the column search have them with a badge. Copying as a table, CSV and Excel take what the grid shows, INSERT takes all. (WP-119)
- The table designer makes a column invisible or visible, also an identity or virtual one, and warns that a column made visible goes to the end of the column order. (WP-119)
- Agents see in `describe_table` which columns are invisible; `query_table` reads such a column when it is named. One an agent must not read belongs under *Hidden from agents* of the connection, like any other. (WP-119)
- *Disconnect session …* in the status bar and in the grid also when a read you cancelled earlier still holds the session of a workspace – a count, a LOB, locking or unlocking over a VPN gone silent. Before, everything after it waited, and only cancelling was offered.
- Signing out of Windows, shutting down or a restart for Windows updates no longer drops open work: FerretSharp holds it up and asks as when you close it. If Windows ends it all the same, the next start says what is gone.
- *Try again* beside a table whose structure could not be read, and F5 there; before, only closing the tab helped.
- An audit template can compare text byte by byte (`{each text}`) and write the table's name into a literal (`{table_name}`).

### Changed
- Rows of a data diff that changed after the comparison are left alone when you set rows back, and counted; before, they were overwritten or deleted without a word. In a table with row movement and no primary key only changed rows can be set back.
- *Cancel*, × and Esc in *Copy to another connection* cancel a copy that is writing; before, they closed the dialog and the rows went in all the same. Applying a copy or statement again can be cancelled in the status bar.
- A copy to another connection counts values the target would round or cut, shows production as such among the targets, says when selected rows have changes not written yet, and asks to read again once the target connected again or was written to. Documents (LOBs) are limited to 200 MB per copy.
- `INSERT` from a query result leaves out columns the table does not have (expressions, `ROWID`, a name that comes twice) and names them in the script.
- An export into a file another export is writing is refused.
- The schema comparison takes a constraint or index with the same content but another name as the same: one row, no difference, a note in the script. Before, the proposal created it a second time.
- The built-in audit template also records a change of the time zone alone, and of letter case alone where the application sets `NLS_COMP=LINGUISTIC`. Triggers you have stay as they are until they are written anew and do not count as outdated; templates of your own are not changed.
- An audit template with `ENABLE` or `DISABLE` in the head of its trigger, or with a fixed table behind `ON`, is reported as faulty; so is a file that is not UTF-8 or larger than 256 KB.
- The highlighting of an audit table stays off for the tab once it failed or took too long, until the template, the setting or the schema changes. Before, every filter tried again and held the session for up to 10 s.
- The audit table is changed before its table, so a run that stops in between leaves nothing that fails in the trigger.
- The table designer names what Oracle would refuse before the first statement runs, not after half of them were committed: a second identity column or one that is no number, a foreign key that exists already or connects different types (`VARCHAR2` and `CHAR`, `DATE` and `TIMESTAMP`), a key on a LOB, JSON or `TIMESTAMP WITH TIME ZONE`, the base of a virtual column, a type change under a function-based index, a check that names a renamed column, names another table of the schema has, a default with an open quote or a comma.
- The confirmations of the designer and of *Run on …* name every statement that deletes data; *Run on …* also names the workspace, shows the DDL and lists the changes it rolls back. A connection that did not start says why.
- Conditions, defaults and comments of several lines keep their lines in the table designer.
- While its DDL runs, the draft in the table designer is locked. Afterwards the designer says that the schema is being read, instead of showing the last statement as still running.
- After several runs of the table designer, each change stays offered for the other connections until it ran there or you put it away; before, the second replaced the first.
- After DDL in the SQL editor the tab is free at once; before, it stayed disabled for as long as the schema was read again, without saying why.
- A script started from a cell whose tab is still running opens another tab with the new values.
- On Prod, the LINQ console asks with the statement it is going to run, and says when an `ExecuteUpdate` or `ExecuteDelete` hits every row; the SQL editor's question counts every write of a script.
- `ALTER TABLE … NO FLASHBACK ARCHIVE` is refused like `TRUNCATE`: Oracle drops the table's history at once.
- *Reconnect*, *Disconnect* and closing a workspace of a lost connection ask first if changes not written yet, table drafts or typed values would be dropped, and name them; the banner says so too. Before, they went without a word. If a commit was on its way, the question says that nobody knows whether it arrived.
- Once the database has refused a login (wrong password, locked or expired account), no session of that connection logs in again by itself until you enter another password or connect again.
- After sleep and every two minutes, all open connections are checked at the same time instead of one after another; with twelve connections over a silent VPN the last one was looked at after six minutes.
- Reconnecting by itself also leaves a connection alone that holds a table draft or a value typed in the form.
- Audit tables take the invisible columns of their table too: an existing audit table of such a table shows as outdated until it is brought up to date. (WP-119)
- *Since your last visit* starts over once after this update. (WP-119)
- Updated libraries: the Oracle driver 23.26.401, the MCP SDK 2.4.1, SpreadCheetah (Excel export) 1.29.0, Windows Credential Manager access 3.0.14, Roslyn 5.13.
- Quitting, *Disconnect*, closing a workspace and deleting a connection also ask about a table draft and a value typed in a form or the LOB editor, and wait for a statement or DDL still running. Quitting also names the work of a lost connection. Before, all of that went without a word.
- The question before leaving always names the connection. On production it carries the mark, lists the writes and has a red button, as the confirmation of a commit does; before, it could say no more than *Workspace 1*. *Rollback* and *Disconnect session* name the connection too.
- After a crash of the display the page loads anew without asking: changes not written yet stay. The question said they would be lost, and *discard* discarded nothing.
- Connecting from a menu, the schema comparison or the app statements opens a connection in the window it was in last, as the connections page does.
- Blanks at the start and end of a text show as dots in the grid, several blanks in a row stay, and tabs and control characters have a sign of their own: `AB  12` and `AB 12` looked the same. Ctrl+C and the copy menus still give the text as it is stored; text marked with the mouse inside a cell comes with the signs shown.
- A filter takes numbers with all 40 digits Oracle stores, so the value copied from `1/3` finds its row. A cell refuses a number it would have to round; before, it wrote the rounded one.
- At most 10,000 values in the filter of a table; Oracle needs minutes for more and refuses 65,536.

### Fixed
- After a new filter or F5 the grid had other rows selected – those at the same position – and copied, exported or deleted them. The selection is now dropped.
- *Set back* in a data diff deleted a row that had only moved into the filter since the start. Now such rows get their old values, and those that left the filter can be set back too.
- Rows of a table that references itself could not be set back in one write, and a deleted row of a table without primary key came back twice if set back twice.
- The data diff did not see a change of the time zone alone. A result stood under another filter or the time of another table's comparison.
- A comparison or time travel from a chosen time started later than chosen, by as long as opening the session took.
- *Copy to another connection* missed a conflict in a unique key that is partly empty, and failed for keys padded with blanks.
- An export or copy from a time travel or watched tab blocked commit and rollback of the workspace.
- A copied `IN` list with long values can be pasted into a list filter again.
- Excel files: text like `_x0041_` and control characters arrive as they are; the characters U+FFFE and U+FFFF no longer break the file. *Copy as table* keeps several blanks in a row.
- Saving an `INSERT` script, a LOB or an export of connections over an existing file replaces it only once the new one is complete.
- *Save all rows* says when changes not written yet are missing in the file.
- The schema comparison ran its DDL on another database than the one compared, if the address of a connection had been changed and *Later* chosen for reconnecting. Now nothing runs until you compare again or reconnect.
- The DDL proposal of the schema comparison failed in Oracle, or left a table without its primary key, when a key had other columns or another index, a foreign key referred to it, or an index backed it that existed already. A replaced check goes only once the new one is in.
- The confirmation of the proposal names what a statement brings along: `INSTEAD OF` triggers dropped with a view, a key dropped and created anew.
- The schema comparison compared a default with a sequence of the own schema as different, and its DDL then drew numbers from the sequence of the other schema.
- The schema comparison said *the same* for `NOT NULL … NOVALIDATE`, for quoted texts and names that differ only in case, and for foreign keys to tables you may not see; it took tables you may not read as missing, logs of materialized views and external tables as ordinary tables, and deleted column comments without showing them. What it cannot compare it now says.
- One foreign key, view or statement FerretSharp does not run no longer stops the whole DDL proposal: it is a note with the reason, the rest runs.
- What ran on the target of a comparison stays readable when the connection breaks off, the target is read again also after a cancelled first statement, a run on a second target no longer drops the first from the matrix, and a run can be cancelled after the page was built anew.
- A saved comparison with damaged sides no longer blocks the comparison page, and saving twice at once no longer loses one of them.
- Typing a column name another column has took the table designer down for a table with an audit table; a column named like one of the audit template took down its columns view.
- *Audit up to date* where the trigger would have failed: an audit table made by another template whose number nobody fills, or an audit column that takes no values. Both now are a problem of the plan, before anything runs.
- The audit line above the columns kept its first answer after `ALTER TRIGGER … DISABLE`, F5 or a new template, vanished when reading failed, said *trigger missing* to a user who may not see it, and hid that values arrive cut.
- Renaming a column of a table could rename a column of the audit template itself.
- A trigger of an audit template with `REFERENCING NEW AS …` was always outdated.
- With the audit template on a network share and the VPN silent, opening, filtering or sorting any table froze FerretSharp.
- After a run of the table designer that stopped halfway, what was left could delete data. With *drop B, rename A to B*, the rest dropped B – by then the data of A. A key dropped and added anew was dropped again, swapped names stayed half swapped, and a column someone else had made longer was cut back.
- *Run on …* a second time dropped a column the change had replaced – with the rows filled since. A change is now recognised as done there; one that went through is no longer ticked.
- *Run on …* rolled back the open transaction of another workspace if you had switched to it in a second window meanwhile, and ran there. It now runs in the workspace the confirmation named, or not at all.
- The table designer ran the script as it was when you clicked, not as you had read it. If a count had taken the last statement out, nothing ran, the run counted as successful and the draft was gone.
- A connection where a run had stopped after `CREATE TABLE` or before the audit table counted as *there already*; it now gets the rest. Identity columns, keys and a default taken away are recognised as done.
- *Run on …* gave two connections to the same schema the change twice.
- A workspace unlocked from *Run on …* could stay unlocked, on production too: when the dialog closed while the unlocking was on its way, or when two workspaces had changes to ask about.
- Dropping a primary key and its *NOT NULL* failed with ORA-01451 after the key was gone; dropping only the key left the column nullable although the designer showed *NOT NULL*.
- A DDL statement whose session was given up or lost counted as not run. The designer now reads the table again and offers only what is missing.
- *Check again* and the rest of a draft used the columns as they were when the schema was read.
- A new table whose `CREATE TABLE` ran but whose schema could not be read again closed its tab, with the rest of the draft and the error.
- Counting NULLs in the table designer saw changes that were rolled back before the DDL, and never counted again.
- An index left over when only its foreign key had been created, and the renaming of a column in the audit table, were missing from the rest of a draft.
- Closing a table tab while its DDL runs ends the run and says what stayed; before, it went on and nobody heard of an error. The draft of a new index is asked about like that of a table.
- *Load all rows* after a click on a column header mixed two orders: rows came twice, others were missing, and the footer called it all. Keeping, copying and exporting took that over.
- Ctrl+Enter, F5 and Alt+X from a variable's field ran with the value before the one the field showed.
- A value changed while a run waited for the type of its column was written; the result's header and the history named values a statement of a script had not run with.
- Ctrl+Enter behind a comment at the end of a line (`SELECT …; -- note`) ran the statement below.
- `NOT IN`, `NOT LIKE` and `NOT BETWEEN` compared a variable with a `CHAR` column without its padding: a `DELETE … NOT IN (:k)` also deleted the row it should have kept.
- A text variable in `INSERT … VALUES (…)`, behind `NOT` or in a PL/SQL block went into an `NVARCHAR2` column as `?` where the database has no Unicode character set; an empty number or date of an `INSERT` ran as NULL instead of being asked for.
- `GRANT CREATE PROCEDURE …` and `GRANT CREATE TRIGGER …` could not be run, nor a block with a label in one line.
- Closing a tab while its transaction was rolled back before DDL did not stop the DDL.
- The LINQ console offered a command it had already written again after you looked at another one.
- LINQ with a `;` inside its SQL (`FromSqlRaw("SELECT …;")`) made the tab unusable until a restart; it now says why it does not run.
- *Changes already written stay in the transaction* also stood there when the transaction was gone.
- Taking a statement from the SQL history emptied variables of the same name, on Prod always.
- A query with an object type or a collection in its result failed as a whole; a `VECTOR` showed the name of a .NET type.
- Rows read later stood under the wrong headers when a column had been dropped since; the result now asks you to run the query again.
- A failed block with tens of thousands of literals froze the window on Prod for many seconds.
- Smaller ones in the SQL editor: a trigger that exists but could not be checked is reported as created, an error stays when its marker fails, *Load all rows* of another result can be cancelled, the known number of rows no longer goes back to *≥*, `DELETE` without `FROM` and keys of `JSON_OBJECT('id':name)` are understood (beside a variable, where the Oracle driver fails with them, the editor says how to write them), a ROWID sorts as in Oracle.
- Rows were missing after a table was read again and had grown past 500, 1,000 … rows – after a script inserted some, after writing new rows, after a rollback: the grid ended where it had before until F5. A watched tab never showed another new row from then on.
- The footer called a wrong number *all rows* after a filter when you went straight to the end (149,500 instead of 700, after 300 queries), and after a table had shrunk since the tab was saved.
- The counted total stayed after writing, commit and rollback.
- A block of rows that failed or was cancelled stayed empty without a word once the next one arrived; the footer now goes on saying so, and the block is read when you come back to it. *Cancel* while the rows are read again ends all of it.
- Back at the top after scrolling through more than 20,000 rows, copying and the cell menu did nothing for the rows below, and a read-only tab mixed two points in time without saying so.
- F5 or a filter while rows were loading showed neither that it loads nor a way to cancel, and the numbers of the query before.
- *Set value* and *Delete rows* hit other rows if the tab was read again while the dialog or menu was open.
- A view without a key lost rows while scrolling, and showed others twice, if they differ only in a large text or a time zone.
- Reading rows for *Set value*, Del and pasting into a large marked range can be cancelled in the status bar.
- A filter on a time with digits of another script in its offset – from a link, for instance – broke the tab for good.
- A filter from a foreign key, a link or an agent whose value ends with a blank or contains `;` meant another value as soon as you applied it again.
- A text saved in the LOB editor after the primary key of its row had been written meanwhile went to a row that no longer exists.
- Pasting into *in list*: several columns, values with `;` and functions such as `UPPER('a')` or a date in another format became other values, or one value that finds nothing; they are refused with a reason.
- Jumps along a `TIMESTAMP(8)` or `(9)` found nothing without a word; they say that they cannot.
- Numbers in a column such as `NUMBER(10,-3)` can be typed as the grid shows them; `12.34,5` is refused instead of read as 1234.5; so are fractions of a second on a `DATE`.
- A watched tab missed a time whose offset alone changed, and marked the changes of an audit table against an older state on production.
- A date before Christ in a `TIMESTAMP(9)` key made the table unreadable.
- *Time travel* showed the whole table if you applied a SQL condition while its point in time was looked up. A link that sorts by a column this table does not have says so.
- A filter on *31.12.9999* – valid without end, in many tables – broke its tab for good, also after a restart.
- One `TIMESTAMP WITH TIME ZONE` value that .NET cannot hold (`0001-01-01 00:00 +01:00`, an unset time saved by a .NET app), or a date before Christ, made the whole table unreadable. Such a value shows as text now and is not editable.
- After writing, columns with a time zone, nanoseconds, a LOB, an interval or more than 28 digits went on showing the value from before a default or trigger filled them – a new row NULL. Editing such a time next was called a conflict with someone else.
- Closing the LOB editor while it reads a large value now ends the read; before, it held up everything else in the workspace, a commit too.
- Moving a tab or a connection to another window no longer cancels a query, a script or a LINQ run on its way; it is refused until that ends.
- *Disconnect*, closing a workspace, deleting and reconnecting a changed connection ask before they cancel an export.
- Running SQL with a new variable while the schema is still being checked shows what it waits for, with *Cancel*; before, every button was dead for up to 20 seconds. A query that goes on without the type of a variable left empty says that it ran as NULL.
- A large text or binary value written twice in one transaction and taken back twice was called a conflict with someone else.
- While the open transaction is rolled back before DDL, the SQL editor shows it and starts nothing else.
- In a tab's own window, *Form* opened the form in the main window beside another tab; it is not offered there any more. A table clicked there opens in the workspace of the tab, not in the one the main window shows, and help brings the main window forward.
- Starting FerretSharp again right after quitting over a VPN gone silent did nothing at all; it now waits for the old one to end and starts, with its link if it was given one.
- A connection file with thousands of connections froze all windows; at most 2,000 are taken.
- A link with an impossible port stopped the start halfway: agents could no longer open anything in the window.
- The schema comparison copied as Markdown lost what looks like an HTML tag (`VON<BIS AND BIS>0`).
- The column searches of *Columns* and of the query in the diagram follow the same rule as all others: words in any order, underscores left out, C# names.
- The connections page and a connection's menu said *connected* of a connection that was lost.
- Copying rows to another connection and *Reset* read wide rows in a few round trips instead of dozens.
- `ALTER FLASHBACK ARCHIVE … PURGE` and `DROP FLASHBACK ARCHIVE` are refused like `TRUNCATE`.
- A number with more than 28 digits in a filter is no longer called "not a number".
- Copying as a table: a long text that starts with `+`, `-` or a blank and could be a formula keeps Excel's text format.
- Formatting SQL with unclosed or very deeply nested parentheses no longer freezes the window.
- *Helper process crashed* in the LINQ console now always says why.
- Smaller ones: a column search went on showing the failure of a read long over; two filter presets changed at once lost one; *Disconnect session* showed for a moment for the wrong workspace; an apostrophe in a comment coloured the rest of the SQL as text.
- The C# model report said an insert through EF fails for every NOT NULL column without property, also for one with a default. (WP-119)
- A new row could not be written in a table with a mandatory invisible column (ORA-01400 on a column the grid did not show). (WP-119)
- Copying rows to another connection, INSERT scripts and bringing deleted rows back left out the values of invisible columns without a word; the data diff did not see their changes. (WP-119)
- The schema comparison did not see invisible columns and wrote views that have one with too short a column list. (WP-119)
- The C# model report called a property on an invisible column a property without column, and the SQL editor marked the column's name as unknown. (WP-119)
- With an outdated saved password, loading a grid again after *Disconnect session* logged in once per block and could lock the account.
- Leaving the server load page while it was connecting left its session open, reading, until the app ended.
- *Cancel* in the schema comparison and the connection test had no effect over a VPN gone silent, and a comparison cancelled that way could later overwrite the result of the next one. The check since your last visit held its session the same way.
- After a cancelled read that hung, a time travel tab or data diff waited behind it for every further read; the read session now gives itself up after five seconds.
- Disconnecting or reconnecting a read-only connection could hang if the VPN went silent right after a login.
- A connection found lost only after the check had given up waiting was not reported until the next click.
- Reconnecting by itself tried once more with the saved password after you had connected by hand and been refused.
- An import that made an open connection production or read-only left its sessions unprotected without a word; it now offers to reconnect.
- *Unlock* that failed while the session was being replaced could leave a session without Oracle's own read-only protection, although the workspace was shown as locked.
- An environment marked as production while a connection was connecting did not apply until the next connect.
- *Cancel* in the question before quitting or disconnecting now cancels while a commit hangs. Before, FerretSharp committed the next workspace and quit once the commit came back.
- What you change in another window while the question before quitting or disconnecting is open is asked about too, instead of going without a word. An answer counts only for what the question showed; if other or more changes have come up, it asks again (a table draft you agreed to drop may go on growing). An export or a schema rollout started meanwhile holds up quitting as well.
- A commit or rollback started from another window – by quitting or disconnecting there – takes the values typed in the forms along and reloads the tabs.
- *Disconnect* in the banner of a tab's own window disconnects the lost connection, not the one its main window shows.
- *Reconnect* after changing a connection keeps it in its window.
- *Open in new window* by its key and quitting wait while a value is being typed in a cell; reconnecting by itself does too.
- *Unlock* for a connection of another window asks in that window, and a connection stays where it is while a question about it is open.
- Questions of the main window – before quitting for an update, a link from the browser – come to the front, also with another window before it. So does the main window on a second start.
- With a crashed display and a VPN gone silent, FerretSharp could not be closed any more; after 15 seconds it now offers to give up the sessions. While the display loads anew after a crash, closing no longer skips the question about open work.
- A second window whose display crashed while such a question was open stayed white.
- A workspace file copied by hand with the id of the original could make a tab write into the other connection's database, and *connections.json* with one id twice opened the wrong connection. Both are refused with a reason now.
- A link or script no longer opens by itself after you cancelled connecting; a window that cannot be opened is said, and its connection connects in the main window.

## [3.83.0] - 2026-12-22

### Added
- Shift+Alt+F in the SQL editor formats the statements of the selection, or the whole script without one, as one step to undo; *Format Document* and *Format Selection* in the editor's context menu do the same. Each statement is laid out as a whole: header lines of a script, comments, `;`, `/` lines and blank lines between statements stay as they are, and so do PL/SQL blocks, `CALL` and statements over 200,000 characters. A statement is only changed if its tokens stay the same – string literals, quoted names and binds exactly – and the script still splits into the same statements; comments keep their text as written. One the formatter cannot read stays as written, and the status bar says how many did. (WP-111)
- *Formatted* beside the copy button shows long SQL laid out in the server load's statement dialog and on the *App statements* page; copying still takes it as written. (WP-111)
- *Settings › Data view* chooses how formatted SQL writes keywords, data types and built-in functions (upper case, lower case, as written) and the indent (2 or 4 blanks). (WP-111)
- Hovering a name in the SQL editor tells what it is: a table, view or synonym with its target and C# entity, the table behind an alias, or a column with its type, NULL, comment, C# property, the table its foreign key refers to and the enum members by their database value. A table's structure is read for it once if the schema cache does not hold it yet. (WP-108)
- With a linked C# project the SQL editor shows the enum member after a value in grey: `STATUS = 'O'` *Offen*, also in `IN ('O', 'G')`, with `<>`, in `SET` and with the value on the left. (WP-108)
- The SQL editor marks a table of your schema and a column behind an alias (`k.NAME`) that the schema cache does not know, while you type and without asking the database – a warning, since the cache may be old. A column is checked once its table's structure was read (by completion, hover or the enum members); nothing is read for a mark. Synonyms, common table expressions, database links, Oracle's own views (`DUAL`, `ALL_…`, `V$…`), pseudo columns and PL/SQL are left alone. The light bulb (Ctrl+.) offers the name you probably meant: the column of a C# property (`KundeId` → `KUNDE_ID`), the table of an entity, or the closest name. (WP-108)
- *Settings › Data view* switches the enum members and the marks of the SQL editor off; both are on by default. (WP-108)
- A bell in the status bar keeps the last 50 messages of the app, newest first, with time, connection and environment: exports, copies, saves that failed, connections lost or connected again – also those in the background – and errors whose dialog opened by itself. It counts the warnings and errors you have not seen yet; opening the list marks them as read, in every window. The same message several times in a row is one line with ×N, and the links of a message work as long as their target is there. The list is kept in memory only; on production connections it holds no values, and of a database error only its code. (WP-110)

### Fixed
- Closing another window (Alt+F4) while a value is being typed in a cell no longer drops the value: the window stays open and says so, as a tab's own window does. The same goes for a value being typed in a tab's own window whose connection belongs to the closing window.
- A watched table tab whose connection was lost or disconnected says after connecting again that watching has ended, with *Go on*. Before, it came back unwatched without a word.
- Disconnecting closes the sessions of a connection side by side. Over a VPN gone silent they closed one after another, up to ten seconds each, before the next connect began.
- While its connection is being disconnected, a tab in its own window shows the connection's state instead of *This tab is no longer open*.
- A schema refresh or check that ends after its connection has moved to another window updates that window and shows its notice there.
- A LINQ tab in its own window keeps its LINQ host while the connection itself is in the background; it was stopped after 15 minutes.

## [3.82.0] - 2026-12-21

### Added
- A cell's right-click menu filters by its value: *= value* and *≠ value* (*is NULL* and *is not NULL* on an empty cell), and for marked cells of one column *In the marked values* – an `IN` list of their values, each once, with NULL among them in an OR group with *is NULL*. The row goes into the filter bar and applies at once; Shift+click puts it into an OR group with the filter the menu added last, so *= Open*, then Shift *= Blocked* shows both. *≠* keeps the rows with NULL, as in the filter bar, and always combines with AND: each click hides one more value. In the detail pane the row goes into the pane's own filter bar. A value not saved yet, a LOB, and a type that cannot be compared exactly (floats, INTERVAL) offer no filter. (WP-106)
- *Copy as table* puts an HTML table on the clipboard beside the text, so Teams, Outlook, Word and Confluence paste a real table – bold header, thin borders, numbers to the right, no colour. Excel keeps text cells as text (`00123` stays `00123`). Up to 10,000 cells; a larger table goes as text only, and the notice says so. Ctrl+C stays plain text. (WP-107)
- *Copy as Markdown* in a cell menu's export and for marked cells: a Markdown table for tickets and pull requests, number columns aligned right, pipes and formatting characters escaped. (WP-107)
- *Copy as table* can get a key of its own in *Settings › Shortcuts* (none by default): in the grid it copies the marked cells, else the selected rows or the focused cell's row. (WP-107)
- The quick open box finds columns: type a dot – `.city` finds the columns with "city" in every table and view, `customer.city` only those of the tables "customer" finds, also by C# entity and property name. A hit shows `TABLE.COLUMN`, the C# name and the type; Enter opens the table's data and scrolls to the column, also in a tab that is open already. The columns of a schema are read once, on the first dot – meanwhile the box says *Loading columns …* – and shared with the C# model's comparison; reloading the model or a new build reads them again, so a column added outside FerretSharp reaches both. A table or view whose quoted name has a dot (`"A.B"`) is still found when you type it. (WP-88)
- The log says what connecting, checking a schema shown from the cache against the database, loading the C# model, opening a table and every block of rows cost on the database: statements, round trips (estimated – the driver counts none), rows, sessions opened and the time spent waiting for a session that was busy. Connecting and the check list it per step. Over a slow VPN this tells a line that is slow from an action that asks too often. No values, only numbers and table names. (WP-86)
- A table tab that waits for its structure while the C# model reads the columns of the schema says so: *Loading structure … the C# model is reading the columns of the schema first*. (WP-86)

### Changed
- A block of rows in the grid takes two round trips to the database, however wide the table. Before, a table with many columns took up to 35 for a block of 500 rows – about three seconds over a VPN. Pages of the SQL editor's results are read the same way. (WP-86)
- Opening a table reads its keys, the IOT flag and a view's query in one statement, and the columns in one more fetch; a view's query up to 4000 bytes comes along. A table with 80 columns took four statements and more than ten round trips before, now two statements and three round trips. (WP-86)
- Connecting opens the session of the workspace that becomes active while the schema is read, when that workspace has tabs – its first tab no longer waits for a session to open afterwards. (WP-86)

### Fixed
- *Filter by this value* in the column inspector no longer offers a value with blanks at either end: the filter bar trimmed them and the row looked for another value. (WP-106)
- Closing the row comparison with Escape or ✕ puts the keyboard back in the grid, on the cell it was on – in a table tab and in a query result. Before, the focus fell to the page, and arrow keys and shortcuts did nothing until you clicked the grid.

## [3.81.1] - 2026-12-16

### Changed
- The table designer reads a column name the way Oracle does: typed without quotes it is upper case (`new_column` → `NEW_COLUMN`), in double quotes it stays exactly as typed (`"new_column"`). Before, a name typed in lower case was created in lower case and had to be quoted in every query. An existing column whose name is not upper case shows in quotes and stays as it is; typing it without quotes renames it to upper case.

### Fixed
- An existing constraint whose name is not upper case no longer counts as renamed in the table designer as soon as it opens. Before, a designer run on such a table also renamed the constraint to upper case – a key with its index – unless you spotted the step in the script.

## [3.81.0] - 2026-12-15

### Added
- Inferred relationships: a column named like the single-column primary key of exactly one other table (`AUFTRAG.LAGER_ID` → `LAGER.LAGER_ID`) can be followed like a foreign key even when neither a constraint nor your C# model relates it. It is marked *inferred* – an amber FK badge in the header, a note in menus, form and detail pane, a dashed amber line in the diagrams – so the missing constraint stays visible, and it goes away by itself once a foreign key or the model covers the column. Paths, linked tabs and display names follow it; a SQL script's `@target` does not, the rows behind an inferred incoming jump are counted only on hover, and a copy to another connection leaves inferred relationships off until you switch them on. Connecting reads one more, small list from the dictionary for it. (WP-87)
- The table designer brings a change to other connections before its first run: *Run on …* beside *Run* opens the dialog of *Other connections …* with this connection as its first row, ticked for good. It runs first; when it fails or you cancel it, no other connection starts and the designer stays open with what is left. Afterwards FerretSharp goes back to the table tab, and what the dialog unlocked is locked again – also when the dialog came from the bar in the columns view. (WP-118)

### Changed
- A window's title starts with the connection it shows and ends with the app's name – `Prod-ABC · Test-XYZ – FerretSharp` instead of `FerretSharp – Test-XYZ · Prod-ABC`. A title cut off in the taskbar or Alt+Tab keeps what tells the windows apart, and with more than three connections the one you work in is no longer counted away in the *+n*. *Move to window …* and the palette name a window the same way. (WP-112)
- After a designer run that stopped halfway, *Other connections …* offers the whole change of the first run, as long as you did not edit what is left – before, it offered nothing. (WP-118)
- The built-in audit template writes the trigger with one column per line – in the column list and in the values of both INSERTs – so a wide table's trigger stays readable. Existing triggers keep their layout until they are written again. New audit tables get *Sequence number of the audit row* as the comment of `AUDIT_ID` instead of *Running number of the audit row*. Existing audit tables keep the old comment and stay up to date – the new wording does not mark them outdated.
- The agents' dock shows the SQL of a call without its numbers and comments too, not only without its string literals: a number can be a value of a row (`WHERE ID = ***`). (WP-100)
- Agents get the answers of FerretSharp's tools with umlauts, quotes and angle brackets as they are instead of escaped (`\u00FC`) – shorter and easier for the model to read. Invisible characters (zero width, bidi overrides) from the database stay escaped, so hidden or reversed text stays marked. (WP-100)

### Fixed
- Renaming an open connection renames its window's title at once – before, the old name stayed until you switched connections. (WP-112)
- *Other connections …* sets a connection to the same database and schema as the changed one apart (*same table as the source*) instead of running the change there a second time. (WP-118)
- A SQL editor run that an unexpected error stopped no longer leaves the open table tabs and the schema behind: they are reloaded as after a normal run – the statement that was running counted as if it had written – and the error is shown as before. (WP-100)
- Redo of a PL/SQL block – reachable only with a click just as the button was redrawn – is refused with the usual notice instead of an error dialog. (WP-100)
- The Linux test run (`tools/linux/Test-Linux.ps1`) mounts nothing of the host any more: the working tree goes into the container as an archive (`docker cp`). The repository mount made Docker Desktop ask for file sharing on every new worktree. File names outside ASCII stop the run with a message instead of being left out silently; a container left behind by a closed terminal is removed by the next run.

## [3.80.0] - 2026-12-14

### Added
- A silent VPN no longer holds FerretSharp until the network gives up (WP-101). A read of the explorer that takes over a minute and does not answer its cancel gives its session up and runs once more on a new one – the explorer has no transaction to lose. Connecting waits for a slow dictionary as before; disconnecting no longer waits for a new explorer session to open. An export or another read in the background on a workspace's session (an agent's proposal, restoring from a time travel) offers *Disconnect session …* a few seconds after *Cancel* went unanswered – in the status bar, for a restore in the time travel tab, which gives up the read session first and asks about the workspace's only if that did not end it. A read in the background of a time travel or watched tab disconnects the session it reads on, without a question – the workspace's transaction stays.
- Filters in the detail pane: *Filter* in the pane's head unfolds a filter bar of its own. Its rows narrow the related rows – the relationship's condition always stays – and while folded the head counts them. They stay while the pane follows the next row and go when you switch to another relationship; they are saved with the workspace, and *Open as tab* takes them along as the linked tab's filter rows. Presets, SQL, plan and the SQL condition stay with the tab.
- The table designer's script without owner: *Without owner* beside *Save …* leaves the table's schema out of the script shown, copied and saved – for running the same change on other databases with another owner. It is the setting of the *DDL* view's switch. *Run* and *Open in SQL editor* keep the owner: they run on this connection. When the script still names the owner without quotes – the trigger of an audit template writes it so – a warning in the designer’s head says to change that by hand.
- Sort descending in one step: Alt+click on a column header sorts by it descending at once – the newest rows first with one query instead of two clicks and two waits. The right-click menu of a header (table and SQL editor result) has *Ascending* and *Descending*; while the column sorts so, the action is outlined and takes it out of the order again. Ctrl+click still selects the column.

### Changed
- *Disconnect session?* says what is lost in the same words as the SQL editor's run: how many changes of the open transaction, statements gone, grid changes pending again – or that nothing is lost. With a commit on its way it adds that nobody knows whether it arrived; a hanging rollback is disconnected without a question and everything it would have discarded is discarded – written and pending changes.

### Fixed
- Connecting that ended without an answer of the database although nobody cancelled it showed the connection as disconnected, without a word. It now fails with a message that names the network (VPN) as a likely cause.
- The numbers of a sort by several columns in the headers were wrong: after Shift+click the first column lost its 1 and the column joining it showed another number. They now follow the order the grid sorts by.
- In the connection dialog *Manage environments…* sits flush under the environment choice with a little space, small and muted, and the shortcut starts where every other field starts instead of at the right edge.

### Internal
- The Linux test run reads its file list through the repository mount instead of mounting the file on its own: on a PC whose Docker Desktop checks each bind mount, it asked for file sharing of that file on every run.

## [3.79.0] - 2026-12-14

### Added
- Watch a tab (WP-109): *Watch* in a table tab's footer or menu reads the visible rows again every 5, 10 or 30 seconds on a session of its own and shows what others committed – changed cells light up, new rows are tinted, the footer counts new, gone and changed rows since the start. The tab is read only meanwhile; watching pauses while the tab is not in front or the window is minimized and ends by itself after 15 minutes.
- Search in the DDL: the *DDL* view of a table or view shows the statement in a read-only editor like the SQL editor's, and Ctrl+F (the key of *Find column*) opens its search – with the number of hits, F3 to the next one, case, whole word and regular expressions. *Without owner* keeps an open search. A long DDL takes the view's height and scrolls inside, long lines wrap, the GRANT statements stay below it. The DDL proposal and the view definitions of the schema comparison show their SQL the same way. In these dialogs and in the editor for a LOB's text, Ctrl+F opens the search of the (first) editor also without a click into the text first.

### Changed
- Ctrl+F in a view without a search (constraints, indexes, privileges … of a table; parameters, errors … of a PL/SQL unit) says “Not in this tab” instead of doing nothing – in the DDL view, when the DDL could not be read, it says so – and the command palette greys *Find column* out there. Every other key that cannot run now stays silent as before. In a tab's own window, Ctrl+F tells the same.

### Fixed
- *Reconnect* after a lost connection could restore the workspaces' tabs once more on the lost sessions, for a moment, before connecting – and a tab's own window then showed its tab without a workspace behind it. The connection now counts as connecting as soon as the banner goes.
- The column list of the filter bar (and of *Find column*) cut the column names short – down to `D.` – while long types like `DateTimeOffset? · TIMESTAMP(6) WITH TIME ZONE` stayed whole. The list now grows with its longest row, up to the window's edge, and in a narrow list the type gives way first, then the C# name; a row's tooltip shows the full type beside the column's comment.
- Tabs in a window of their own (WP-115), from the review that did not make it into 3.78.0:
  - A foreign-key jump, *Open as SQL* and the like in a tab's own window took the workspace the connection's window showed – maybe another connection's, which then read the same table from its database. They now open in the tab's workspace, and the connection's window comes to the front. Opening a table (explorer, palette, object menu) whose tab is in a window of its own brings that window to the front instead of doing nothing.
  - Disconnecting closed a tab's own window, and so did connecting again after the connection was lost. The window now stays with the connection's state and a button to connect, and shows its tab again once connected; dialogs opened from it meanwhile (edit the connection, the password) come to the front.
  - *Back to the tab bar*, the window's ✕ and the shortcut to open a tab in its own window lost a value being typed in a cell. They now wait for it or refuse with a notice; a window whose page does not answer gives the tab back after two seconds.
  - Reordering tabs a few pixels into the title bar opened a window of its own; a tab now tears off only well beyond the window's edge.
  - An error of the tab bar also closed the tabs shown in windows of their own; it now closes only the tabs of the bar.

### Internal
- The Linux test run keeps its file list in the ignored `obj` folder: a list in `%TEMP%` made Docker Desktop ask for file sharing on every run.

## [3.78.0] - 2026-12-10

### Added
- Several windows (WP-112): *Open in new window* in a connection's menu – on the connections page and in the switcher – or in the command palette moves the connection into a window of its own, with its workspaces, tabs and open transactions; nothing connects anew. A connection belongs to one window: the others mark it “in window ‹title›” with a jump there, and *Move to window ‹title›* or the palette's *Switch to window* go between them. Each window's title names its connections (“FerretSharp – Prod · Test”). Closing another window gives its connections back to the main window without ending a transaction (while work runs on one of them, it stays open and says so); closing the main window ends FerretSharp and asks about uncommitted work in every window. FerretSharp still starts with the main window only, now where it was last; connecting a connection that was in another window last opens that window again at its place (beside the main window if its monitor is gone), and a link for it opens there. Where the windows were is kept in `windows.json`. *Open the connection in a new window* has no key by default; give it one under *Settings › Shortcuts*.
- A tab in a window of its own (WP-115): *Open the tab in its own window* in a tab's menu or the command palette, or dragging the tab out of the window, shows it alone in a window of its own – a linked tab on the second monitor beside its source, say. It stays in its workspace and can be edited as before; commit, rollback and unlocking stay in the window of its connection, whose state the tab's status bar shows (*To window ‹title›* goes there), and dialogs the tab asks for open there and bring that window to the front. Only the tab's own shortcuts work in it; *Close tab* (if it has a key) or closing the window puts the tab back in its bar, closing the tab closes the window, and it goes along when its connection moves to another window. While work runs on its workspace it neither leaves nor comes back, and says so. The next one opens where the last one closed (kept in `windows.json`); after a restart the tabs are back in their bars. The command has no key by default; give it one under *Settings › Shortcuts*.
- *View when opening a table* (*Settings › Data view*) has a new entry, *Last chosen view*: a table then opens on the view you last picked at a table tab's view switch – *Columns*, say, instead of the data. It applies everywhere and is kept across restarts; *Data* stays the default.
- *Completion in lower case* (*Settings › Data view*, off by default): the completion of the SQL editor and the SQL condition inserts tables, views and columns as `kunden` instead of `KUNDEN`. Names in quotes keep their case, keywords stay upper case.

### Fixed
- Text marked with the mouse in a number cell (a double click in a read-only grid, say) went to the clipboard with the thousands separators the grid shows – `324.322` pasted into a filter then looked for 324.322. Ctrl+C now copies it as `324322`, like Ctrl+C on the cell and *Copy value* already did. A whole-number column now reads `324.322` as 324322 – in the filter as well as typed or pasted into a cell or the form (before, a cell refused it as not a whole number, and the filter looked for 324.322). So `1.000` there now means 1000, as the grid shows that value – before it meant 1, also in saved filters.

## [3.77.1] - 2026-12-10

### Fixed
- The ✕ in the head of the detail pane closes it at once; before, it stayed until the tab rendered for something else (a right-click).
- Relationships from the C# model no longer vanish when the linked project is changed quickly while connecting: a model load that a newer one had already replaced could still take away the newer one's relationships, so foreign-key jumps, the detail pane and the diagram missed them until the next load.
- Linking another C# project or model file that cannot be loaded (no build, a missing file) no longer leaves the relationships of the model linked before: the model page showed no model any more, but its navigations stayed in foreign-key jumps, the detail pane and the diagram.

## [3.77.0] - 2026-12-10

### Security
- An unexpected error that carries a database error no longer writes the database's text into the log file: Oracle 23 puts column values into the message of plain DML errors. Wherever FerretSharp logs an error without knowing its connection – an action that failed, a component's error boundary, the last-resort handlers of the app – only the Oracle error codes remain, with type and stack trace (R11).

### Added
- Linked tabs (WP-113): “Open linked” beside a foreign-key jump (or <kbd>Shift</kbd>+click on it) opens a tab that follows the focused row of its source – a table tab or a result of the SQL editor or the LINQ console – along the relationship, in both directions. A bar in the tab names the source and the row's condition and offers *Unlink*; it holds (and says why) on a new row, a typed key, a NULL key or its own pending changes. Closing the source or unlinking keeps the rows as filter rows; the link is saved with the workspace.
- Detail pane in table tabs (WP-114): “Open linked” in a table tab now shows the relationship in a read-only pane under the grid – click through the rows above, see the related rows below. It reads once the focus rests and only while it is seen, switches to any relationship of the table in its head, keeps its relationship and height per tab and offers *Open as tab* to edit. *Settings › Data view › Open linked in* chooses the detail pane (default) or a new tab; from a SQL or LINQ result it always opens a tab.
- Connection templates (WP-116): many schemas with their own user on one database no longer need a connection each by hand. A template holds the address and settings without a user; connecting with it asks for the user – picked from the ones used before or typed – and the password if none is saved, then makes an ordinary connection “Template · USER” with its own workspaces, password and history, and takes that one again next time. The connections sit folded under their template on the connections page and in the switcher. *Save as template…* in a connection's menu, *New template…* on the connections page; deleting a template keeps its connections. A template made production or read-only takes its connections along (open ones are offered to reconnect); nothing is loosened. `connections.json` becomes version 3 once a template exists – older versions of FerretSharp then refuse to read it.

### Fixed
- Saving a connection in its dialog no longer clears the solution chosen for its code usage (when several contain the project); a copy and a template made from it keep it too.
- A rollback reloads every table tab of its workspace: after a statement of the SQL editor (no grid edits), the open tabs kept showing the rolled back values. A time travel tab is left as it is.
- The short name of a production connection is red in the head of its menu too, as everywhere else – and so is that of a production template.
- A filter condition broken by hand in a workspace file (no column, no values, an unknown operator or group kind) no longer breaks its tab, and no row is lost: a missing column or value is empty and the filter bar names the error; an unknown operator or group kind becomes a known one and the row or group comes disabled. Before, opening the tab threw, a linked tab failed on every row change, and the C# export of the filter failed. The same holds for the conditions of a link, a detail pane, the data diff, a query built in the diagram (a disabled condition says so there and turns on when changed) and the filter presets; a sort entry without column is left out, and a link leaves out a row without column. The operator select of the filter bar and of the query diagram keeps showing a row's operator its column does not take (also after a column changed its type), instead of showing another one.

### Internal
- `CopyTarget.Kind` is gone: nothing read it, and a later production check on it would have missed the “Production” flag of custom environments; copying is guarded by the target workspace’s write lock.

## [3.76.0] - 2026-12-08

### Security
- Releases bundle the .NET 10.0.16 runtime (security release).

### Changed
- Results of the SQL editor and the LINQ console load further rows like a table: a block that takes longer shows a panel with *Cancel*, a sort click or closing the result stops it, and a cancelled load says so in the footer (R12).
- A schema change (DDL) is refused while a write, a statement or an export runs in its workspace, instead of waiting behind it unseen; a commit is refused while DDL runs, and leaving or reconnecting counts a running DDL as work (R12).
- Parameters of scripts – from their header, the cell menu and the agents' `run_script` – bind as national text when the statement compares them with an `NCHAR`/`NVARCHAR2`/`NCLOB` column, also inside `UPPER`/`LOWER`/`TRIM` – and a value from the cell menu when its cell's column is national, wherever the script uses it; before, characters outside the database's character set became “?”. A script that writes waits for the column types of its binds, shown with *Cancel*, and does not run if they cannot be read; a query that ran without them (5 s, or not readable) says so (R12).
- Agents get no free query (`run_select`) and no script (`run_script`) on a connection whose database user sees a database link: measured, a read-only snapshot neither keeps the rows on the other side from being read nor a function there from writing (R10). It is asked once per login; a link created while connected counts after reconnecting. Only links the database user sees count – a view of another schema over its own link still reads through, as the help says. `explain_plan` is no longer offered where columns are hidden from agents – the estimated rows tell how their values are spread. The help also names virtual columns computed from a hidden one.
- `app_statements` masks numbers too when the connection of the recording hides columns from agents – its saved connection, open or not –, as `server_load` does. Agents are told that script names, environment names and Oracle's error texts are data, not instructions; their errors no longer name a path or server, and the log file names only a connection that is open.
- A PL/SQL block that declares an autonomous transaction (also with the name in quotes) is refused before it runs: it commits past the protection, and the transaction id does not show it. The help names the remaining gap (`ROLLBACK TO SAVEPOINT` inside a block).
- Installing an update asks first when other FerretSharp windows of the same installation are open – installing ends them. Quitting or installing waits while a rollout or a DDL run of the schema comparison executes.
- Dates and times in the agents' dock, the SQL history, the model page, the schema comparison and the changes panel follow your language settings; a call's duration reads “1.2 s” instead of “1200 ms”.
- A written row shows what the database stored – identity, defaults, trigger values, padded `CHAR` – instead of what was typed, and the next write compares with that: an edit back to NULL of a default you never saw is a change again, and a second edit of a `CHAR` value no longer reports a conflict with yourself (R11).
- A delete, and an update of a table keyed by ROWID, compare the whole row with what you saw before writing: Oracle hands the ROWID of a deleted, committed row on to a new one. The conflict dialog then says the row was deleted or changed and offers “Delete anyway”.
- On production connections the log and the SQL history keep only the codes of an Oracle error – Oracle 23 writes column values into the message of plain DML errors. The error dialog stays complete.
- The LINQ console refuses a script that builds a context or a connection of its own, takes a connection as a value or loads code with `#load`/`#r`, and stops any other context at run time – it would have written past the workspace’s transaction, committed at once. The console’s own connection points nowhere, also when your design-time factory brings the real one; reading the SQL of `CreateDbCommand()` still works.
- Number input says what Oracle would round (`FLOAT(p)`, negative scale) and takes values of `NUMBER(p,s)` with s > p.
- Copying rows warns where a value is cut when read (`TIMESTAMP(8/9)`, time zone regions); in a key column it is an error.

### Fixed
- The LINQ filter of “ends with” on a `CHAR` column finds padded values, as the grid does (R12).
- Errors in an audit template name the line the editor shows, also with unusual line breaks; such a break inside the trigger stays as written (R12).
- Connecting after a failed attempt takes the connection as saved since; the designer opens the table it created in its own workspace; a background explorer marks the tabs of its own connection; the production commit confirmation names the connection of its workspace (R12).
- A jump from a preview tab no longer replaces it while a cell is being edited; the result footer keeps its row count when the view renders again (R12).
- A commit of a session given up that comes back after all says in an error message that it went through and the changes shown as pending again are already stored; a rollback in that case says why the changes stay; a redo running while its session is given up leaves no stray entry. Edits taken back as a whole leave a written key with the row that took it over; the query designer splits names like `XMLData` into words like the C# model's convention (R12).
- A rollout no longer checks a connection again that another pass has just checked; Esc in its confirmation goes back to the list instead of closing it.
- Two saves of your connections at once – such as yours while the code index stores a solution in the background – keep both changes.
- A script picked in the palette or the scripts panel opens in the workspace it was picked in, also when you switch connections while it loads.
- `list_scripts` searches like the scripts panel (every word, accents ignored); the agents' chip in the status bar opens their calls where they can be seen.
- An agent call given up on while it waits no longer cancels the running read of another agent.
- `--MCP` in any case is recognised as the agents' relay and opens no window.
- A build folder of a project below the linked one no longer makes the project count as out of date.
- The note after a PL/SQL block ended the transaction counts one row or many; English texts use typographic quotes and apostrophes throughout.
- A table tab with pending changes no longer closes while a write of its workspace runs – the write had taken them already and the commit took what you had just discarded.
- A deleted row set back to its start point gets its NULLs back instead of the column defaults.
- A marked range whose rows are read again must join the loaded ones, else nothing is set or copied – rows committed meanwhile by others no longer shift the values onto other rows. A range with no loaded row in it or next to it is refused: nothing could check what is read.
- A row of a partitioned table that moves to another partition by an update goes on under its new ROWID.
- A commit continued after a write problem or a key question commits only the list you confirmed and what its own save wrote before it stopped; write problems and key questions wait per workspace.
- A row redone and edited again no longer blocks the redo of another write.
- Reconnecting by itself stops when you typed something while the connection was lost; the banner says why. A failed commit says when written rows of a closed tab were discarded.
- Commit and rollback no longer hold FerretSharp on a connection gone silent.
- A save in a locked workspace says it is read-only, as a copy or a statement does.

### Internal
- The full review of 3.75.0, implemented as R10: favorites and filter presets share one list-file base, one matcher for `*` name patterns, the sort of app statements lives in Core; new tests for the agents' arguments, tools and window proposals, the shell's start (bUnit) and fixes of earlier reviews; unit tests write a hang dump in CI; PL/SQL spike tests covered by tests of FerretSharp's own path were dropped.
- The deep review of the write path, implemented as R11: the data editor writes through a narrow internal session seam and its error exits have unit tests; the UI tests' fake data editor holds a transaction like the session; races of a flush with a statement or a commit are tested by holding one step instead of by chance; tests covered by others were dropped.

## [3.75.0] - 2026-12-07

### Added
- **Designer changes to your other systems** (WP-105): after the table designer ran a change, the *Columns* view offers *Other connections…*. The dialog lists your other connections, those of the same group first, and plans the change against the same table on each – what is there already drops out, a column it changes but that is missing there stops that connection, counts, tablespaces and the audit template are each connection's own. A change that only extends (a new column with NULL or a default, a longer column, a comment, a new table) ticks the connections of its group – or the ones you ticked last time from that group –, one that changes what is there (drop, rename, other or shorter type, NOT NULL, default, foreign key, check) ticks none and comes with your release. Connect the ticked ones in the background, look at each one's DDL, and run them one after the other with one confirmation in each connection's active workspace: a locked production workspace is unlocked first, uncommitted changes are rolled back only where you say so, and a failure stops only its own connection.
- **Table changes into your C# project** (WP-104): no matter where a table changed – SQL editor, schema compare, a migration, a colleague –, its *Columns* view shows a bar when your C# model differs and *Bring into project…* opens the diff preview built from the difference: one check box per new column, property without column, differing length, precision or NULL and type that does not fit. Adding, facets and type are preselected, removing a property never – and a `bool` on a text column without converter is offered, not preselected (a converter is more likely missing). A property without column and a column of matching type are offered as a rename, checked when the column came while FerretSharp ran; when more columns fit, you pick one. The model report links the preview (*Into project…*) from the entries it can bring into your project.
- **Environments of your own** (WP-103): besides Dev, Test, Prod and Other, define environments such as Acceptance or Training with a name, short label, color and order under *Manage environments…* on the connections page or in the connection dialog. Production is a check box of the environment – connections there are red, start read-only, mask values in the log and ask before commit and DDL. Dev, Test and Other are never production, Prod always is. Setting the check box protects open connections at once; taking it away names the connections that lose their protection first, and open sessions keep it until you connect again. Exports carry the environments, an import matches one of the same name and check box with yours and never loosens protection, and the name guess on import also finds your own environments. Agents see the environment's name and whether it is production.

### Changed
- After DDL or reloading the schema, the status bar names the tables whose C# model differs in a new way – each with a link to its preview – instead of only new columns without property. A table whose designer change is not yet written is left out.
- Renames and type changes are written into your project, from the designer too: a rename writes the new column name (`HasColumnName` or `[Column]`, as the entity does it) and keeps the property's name – rename it with its uses in Visual Studio (Ctrl+R, R); a type change replaces the property's C# type unless a converter or an enum mapping decides it, and your build names the uses that no longer fit. The designer's *C#* section needs a linked project now; with only a model file there is nothing to write into.
- Within a group, connections are sorted in the order of your environments; the search also finds an environment's name and short label. `connections.json` stays at version 1 as long as you keep the built-in environments unchanged – older FerretSharp versions read it as before.

### Fixed
- The *Relationships* section of the model report keeps its two lists apart: with long table and property names, the left list ran into the right one (*Create constraint* landed between the foreign keys) and *Copy navigation* stuck out of the section. Each row now shows the relationship with its navigation or reason below it, long names wrap, and below 900 px of section width the lists stack.

### Internal
- Integration tests no longer fail locally in bursts with ORA-50201 (WP-102): inside was ORA-12516 – the listener estimates the sessions it handed over and, with many short sessions, refused new ones for some seconds far below the container's `processes=200`. Outside CI the test container now runs with `processes=1000`.
- A hanging integration test in CI names itself (WP-102): after 10 minutes without a test starting or ending, a hang dump ends the run, the job log lists the running tests, and the dump is kept as an artifact.

## [3.74.1] - 2026-12-04

### Fixed
- The query dock below the relationship diagram (*Selection*, *LINQ*, *SQL*, *Preview*) spans the whole width and reaches the bottom of a table's *Relations* tab, as 3.74.0 described; it stopped at 1100 px, 26 px above the bottom. The tables under *Selection* and the view under *SQL* lose their extra space below and their 1100 px limit as well.

### Internal
- The lock-wait and waiting-session tests of the server load look only at their own sessions; they failed in CI when other tests waited or slept at the same time.

## [3.74.0] - 2026-12-04

FerretSharp as an MCP server for agents such as Claude Code (WP-99), preview tabs for foreign-key jumps (WP-90),
pinned workspaces with an overview (WP-39), and the schema from last time at once with the changes since your last
visit (WP-47).

### Security
- CI jobs that never push (Linux, Windows, line endings) check out without persisting the workflow token in `.git/config`, so build and test code from packages can't read it.

### Added
- Connecting shows the schema as read last time and checks it in the background (WP-47): the explorer is there without waiting for the dictionary over the VPN, marked "As of … · being read again" until the check is done. Reading, filtering and foreign-key jumps work at once; DDL waits for the check. *Settings › Connection › Show the schema from last time at once* switches it off.
- Changes since your last visit (WP-47): after connecting, the status bar shows "N changes since …" when tables, views, columns, keys, indexes or view queries changed, views or PL/SQL units became invalid, PL/SQL units came or went, or the C# model report has new entries. A click lists them – each name opens the table or unit –, ✕ dismisses them; until then they keep counting, also across restarts. The first connect only remembers. *Settings › Connection › Changes since your last visit* switches it off; it reads the structure once per connect on a session of its own and gives up after five minutes or when you disconnect.
- FerretSharp as an MCP server for agents such as Claude Code (WP-99, first stage):
  - Switch it on in *Settings › Agents* and run the command shown there once; the agent starts `FerretSharp.exe --mcp`, which talks to the running window over a pipe only your Windows user can open – no port, nothing listens while the server is off.
  - Release a connection for agents in its dialog (*Agents (MCP)* › *Schema only*); it is off by default, Production warns, and an import, an export or a duplicate never carries a release over.
  - The agent can list the open released connections, find tables and PL/SQL by name or entity name, describe a table with its entity, properties and enum values, find the ways between two tables, read DDL and PL/SQL source, search PL/SQL, and ask the model report and where a column is used in your code. Read only and no rows; every list and text has a limit.
  - The dock on the right lists the agents' calls of this run (tool, connection, what it was about, time, error); the status bar shows the agents connected and the number of calls.
  - Rows, second stage: release a connection for *Schema and data* and the agent can read a table through the filter model (`query_table`: filters, sort, columns, at most 500 rows), count rows, get the estimated plan of a query and – not on Production and not where columns are hidden – run a plain query of its own (`run_select`). It reads on a session of its own, each call in a fresh read-only snapshot, never in your transaction; values come as numbers, text and ISO dates, enum and bool columns as the grid shows them, LOBs as preview and length, every value at most 2,000 characters and every answer about 200,000.
  - SQL scripts, third stage: with *Schema and data* the agent can list your SQL scripts and run those that are a single plain query (SELECT or WITH), its values always bound to the parameters of the script's header – also on Production, not on a connection with hidden columns.
  - *Agents may act in the window*, a switch of its own in the connection dialog (off by default, never carried by an import, an export or a duplicate): the agent can open a table with filters and sort in a new tab, put SQL into a new editor tab without running it – never over your own text – and propose changes. A dialog lists the proposed changes with the agent's reason, *Reject* has the focus; only *Accept as pending* makes them pending changes of the table's tab, all or none, and writing and commit stay with you. Not on Production, not in a locked workspace and not while the workspace has pending changes of its own. Tabs an agent opened carry a robot in the tab bar, at most five at a time.
  - Diagnosis, fourth stage: with *Schema and data* the agent can ask what loads the server – the top statements since they were loaded, sorted by elapsed or CPU time, executions, buffer gets and more, and the sessions in a call now – and who waits for whose lock, also a blocker that holds an open transaction without running anything. Also on Production. SQL text always without its string literals and comments (and numbers where columns are hidden); sessions with database user, program and module, never the OS user or the machine – an externally identified database user (`OPS$…`, or a name with `@` or `\`) names the OS account and comes as `(external user)`.
  - *App statements for agents* in *Settings › Agents* (off by default): the agent can read the statements of the app you attached on the *App statements* page – how often, how long, rows, N+1 – each text without its string literals and comments, errors only as their ORA code, never the app's command line.
  - A help topic *Agents (MCP)* in the help dock: setting up, the release per connection, what each level lets an agent do with which tools, what agents never do and where their calls show. Linked from the agents' dock and from *Settings › Agents*; the help dock now also opens beside a page such as the settings and without a connection – only beside the page it was opened on or that one of its links leads to.
  - *Hidden from agents* in the connection dialog: columns an agent never reads (`*.EMAIL`, `CUSTOMER.IBAN`, `*` for any characters). Reading a table leaves them out of the statement, and they cannot be filtered or sorted by; a connection with hidden columns has no free queries, since a query could reach a column without naming it. A view under another name still shows the value – hide its column as well. The call log names tables and filtered columns, never a filter's value, and keeps a query without its text literals.
- Preview tabs for foreign-key jumps (WP-90):
  - A jump opens a preview tab, its title in italics. The next jump out of it takes its place, so following a chain five levels deep leaves one tab instead of five; <kbd>Alt</kbd>+<kbd>←</kbd> brings the replaced one back, <kbd>Alt</kbd>+<kbd>→</kbd> goes forward again.
  - A preview stays once you touch it – apply a filter or SQL condition, sort, switch the view, edit a cell, pin it or double-click its title. <kbd>Ctrl</kbd>+click a jump for a tab that stays anyway; *Settings › Data view* switches previews off.
  - A trail above the grid shows the chain of jumps (`KUNDEN › AUFTRAG (12) › AUFTRAG_POSITION`) in place of the back and forward buttons; each link goes there.
- *Reopen closed tab* in a tab's right-click menu and the command palette (a key of your choice under *Settings › Shortcuts*): the last tab closed in the workspace comes back with its filters, view or text, on its old place – up to 20 per workspace while FerretSharp runs (WP-90).
- Pinned workspaces and a workspace overview (WP-39):
  - Pin a workspace from its chip's *⋯* menu: pinned workspaces stand first on the bar with a pin, and closing one (✕ or middle click) asks first.
  - <kbd>Ctrl</kbd>+<kbd>1</kbd> … <kbd>Ctrl</kbd>+<kbd>9</kbd> switch to the first to ninth workspace in the bar's order, also from a page like the settings. A key you already gave to another action or a connection stays there; the switch then has none (*Settings › Shortcuts*).
  - A dot on a workspace chip shows uncommitted work, with the age of the open transaction ("● 12 min", in warning color after ten minutes); the connection switcher shows the oldest transaction of each open connection.
  - *Workspaces* in the dock on the right: every workspace of the connection with its tabs, open transaction, last use and notes of your own – a click on a tab goes there, and you can switch, reopen, pin, close or delete from the same place.

### Changed
- Closing a SQL or LINQ tab no longer asks because of its text – *Reopen closed tab* brings it back. It still asks while the editor holds keys it has not taken yet, and for pending changes and values typed but not confirmed (WP-90).
- Query from the relationship diagram without navigations (WP-98): a relationship your C# model has no navigation for – only the FK property, only the other side, or not configured at all – no longer drops its table and values from the LINQ. The code reads it through the context instead: a parent as `db.Customers.Where(c => c.Id == o.CustomerId).FirstOrDefault()`, a chosen child as `db.Positions.Where(p => p.OrderId == o.Id && …)`, also in the query that reads each child once. Every member that needs it takes the context as a parameter (`.Select(OrderQueries.Projection(db))`), and a line above the code names each such step. A query whose relationships all have navigations is written exactly as before. The navigation is now also found when two entities share the table or two keys run over the same columns.
- *Build query* in the relationship view (WP-97): a click on a table opens a card at it to tick its columns – with a search, *chosen only*, the next relationship to take and, for a table the query reaches over several ways, a choice of the way; a table not yet in the query offers the ways into it. The side panel is gone: a dock below the diagram spans the whole width with *Selection* (every table of the query with its values and their names, conditions and order), LINQ, SQL and the preview. Drag its top edge to make it taller, or show it large without the diagram. The table itself opens from the context menu while building a query.
- The help on SQL scripts now explains that a column with the same values in another table reaches a script's target only through a relationship – equal column names do not link two columns – and that a parameter may have several `@target` lines instead.

### Fixed
- After the page reloaded itself following a crash of its renderer, no tab opened any more (*+ SQL*, opening a table) and the tabs open before were gone. The page now takes over the open connections with their workspaces and tabs.
- Query from the relationship diagram: what the generated C# leaves out (a relationship without navigation, a table without entity, an invalid name) now shows in a warning box above the code instead of a faint line below it – the same box marks the notes of the design and the conditions a view leaves out.

### Internal
- Component tests with bUnit (WP-96): the table picker's keyboard and focus, the Prod badge (a click only asks to unlock) and the settings page following changes while it is shown are now tested by rendering the components – checked by hand until now.

## [3.73.0] - 2026-12-03

PL/SQL blocks and `CALL` in the SQL editor (WP-94), and a page that draws into its own window – faster hover and
clicks, a smaller package (WP-95).

### Added
- PL/SQL in the SQL editor (WP-94): anonymous blocks (`BEGIN`/`DECLARE` … `END;`) and `CALL` run in the workspace's transaction like a statement that writes – with bind variables, on Prod only when unlocked and after the usual confirmation.
  - Before a block runs, its text is checked: `COMMIT`, `ROLLBACK`, `SAVEPOINT`, `SET TRANSACTION`, `TRUNCATE` and DDL as statements of the block are refused and marked in the editor. A block ending with `COMMIT;` right before its last `END;` is offered *Run without COMMIT* – committing stays the status bar's button.
  - Stored procedures, functions and triggers the block calls can't commit or roll back (ORA-00034); the block fails and is taken back.
  - If dynamic SQL ends the transaction anyway (`EXECUTE IMMEDIATE 'COMMIT'`, DDL), the editor notices it afterwards and says so; the undo history ends there, the schema and open table tabs reload, and what the grid had written before no longer counts as written. Pending edits stay – except on rows that were inserted, deleted or given another key, which the editor counts in its notice.
  - A block that fails or is cancelled is taken back to the point before it. `DBMS_OUTPUT` lines show below the result, also after an error (up to 10,000 lines and 1,000,000 characters), and can be copied.
  - A block is one action in the undo history: ↶ takes it back, ↷ does not run it again.
  - A help topic *PL/SQL blocks* explains what is checked and the gap of dynamic SQL; it opens next to the output and next to a refused block.
  - `EXEC`/`EXECUTE` stays refused, now with a hint to write `BEGIN name; END;` or `CALL name()`.
- `THIRD-PARTY-NOTICES.txt` next to `FerretSharp.exe` lists every third-party component in the package with its version and license (WP-95).

### Changed
- The page now draws into its own window (WP-95): FerretSharp uses the classic HWND-based WebView2 again, through a community fork of Blazor's WPF control, instead of Microsoft's capture-based one. Hover and clicks show about twice as fast, and the workarounds for a frozen or late picture (after sleep, over Remote Desktop, while typing) are gone with the capture they worked around.
- Double-click and triple-click in the SQL editor select a word and a line without the filter for the host's repeated mouse-down, which the new control no longer sends (WP-95).
- The package is about 24 MB smaller: the app no longer needs the Windows SDK projection (WP-95).

### Fixed
- After running a statement with Ctrl+Enter, the SQL editor’s *Run* and *Script* buttons stayed disabled until something else redrew the tab.

## [3.72.0] - 2026-11-30

Help on SQL scripts in the editor (WP-89), a dock on the right with a column inspector (WP-92), and favorites and recently
opened objects (WP-91).

### Added
- Help on SQL scripts (WP-89):
  - The SQL editor completes a script’s header lines after `-- @`: the directives, the types of `@param` and `list`, the binds of the SQL, and the tables and columns of a `@target`.
  - Hovering a header line explains it; on a `@target` it also says whether the connection has the column and in which cell menus the script shows.
  - Header lines that cannot be used are marked while typing – a target without its bind, a typo like `@tagret`, a `@param` below the header, a table or column the connection does not have – not only after saving.
  - A help panel explains folders, the header, scripts in the cell menu and saving; it opens from the SQL tab’s toolbar, the notice after saving, the save dialog, the explorer’s *Scripts* and the command palette (*Help: SQL scripts*, no default key).
- Dock on the right (WP-92): a bar at the right edge opens one side panel at a time – the column inspector, the form, the open changes or the help. The dock belongs to the window: it stays open when another tab is activated and shows that tab’s row and column; a tab without the panel (the form in a PL/SQL tab) shows none and the bar keeps the choice. One width for all panels, kept after a restart.
- Column inspector (WP-92): the column of the focused cell – type, C# property, comment, the row’s value with its name, the relationships it is part of, every index with the column’s place in it and a warning when no usable index starts with it, the optimizer statistics (distinct values, NULLs, histogram, last analyzed) and the methods of the linked project that use it. “Filter by this value” adds a filter row; *Show/hide column inspector* in the command palette (no default key).
- Favorites in the explorer (WP-91): the heart beside an entry (on hover) or in its object menu marks a table, view or PL/SQL unit. Favorites stay on top of the explorer's list and hold on every connection with an object of that name – mark `KUNDEN` on Test, and it is a favorite on Prod too.
- The empty quick open (WP-91) offers your favorites, the open tabs and the tables and PL/SQL opened last on this connection – also those whose tab is closed. Kept per connection, only the names.

### Changed
- The line above a result, its chips and the SQL history show a statement without the script’s header lines at its start; what runs is unchanged.
- The form, the open changes and the help on SQL scripts are panels of the dock (WP-92): one at a time, for the whole window. The form no longer opens per tab – a form left open in a tab before this version does not open again by itself; the open changes come back as they were, with their width. The help opens beside any tab, no SQL tab is opened for it any more. A value typed into the form that cannot be taken when the form leaves the dock is named in the status bar.

## [3.71.1] - 2026-11-13

A fix for SQL scripts: header lines typed in the SQL editor are saved as the script’s header.

### Fixed
- SQL scripts: header lines typed at the top of a SQL tab (`-- @target`, `-- @param`, `-- @description`) are saved as the script's header. Before, they ended up in the SQL below it, and a `@target` written in FerretSharp was never read. A tab opened from a script now shows its targets (and header lines FerretSharp does not know) above the SQL, where they are changed or deleted; header lines that cannot be used are reported right after saving.

## [3.71.0] - 2026-11-13

Fixes, structure, tests and docs after the review of 3.70.0 (R9), robustness fixes from the backlog, and editing by key without
silent mix-ups (WP-85).

### Security
- The estimated plan (EXPLAIN) always writes into Oracle's session-private plan table `SYS.PLAN_TABLE$`. A `PLAN_TABLE` of the schema (an old `utlxplan.sql`) hid it, and FerretSharp committed the plan rows into that table – also on Prod. Without access to `SYS.PLAN_TABLE$` the plan is refused with the grant to ask for.
- DDL that drops rows or the data of a type is never run, like TRUNCATE: `ALTER TABLE … MOVE/SPLIT/MERGE … INCLUDING ROWS WHERE`, `DROP TYPE … FORCE` and `ALTER TYPE … DROP ATTRIBUTE … CASCADE` (and `INVALIDATE`, which loses the values the same way).
- A password typed for this run and refused by the database is forgotten everywhere: "Refresh" on the server load page sent it again and could lock the account.
- "Usage" looks for a moved class only in files really below the work clone, never behind a junction or symbolic link.

### Changed
- A setting FerretSharp cannot read (a value of a newer version, a hand edit) gets its default alone; before, the whole settings file was dropped. The file is kept as a copy, and the start notice names the settings.
- "Test connection" tries again when opening hangs, like connecting (up to 43 s); before, it waited about 20 s on a hanging VPN.
- "Disconnect session" in a time travel tab gives up the connection's read session – before, it rolled back the workspace's transaction and the tab kept hanging. The diff tab offers the same once cancelled, and looking up a point in time ends after 30 s.
- If the display (the WebView2 renderer) crashes, FerretSharp loads it again once; a second crash shortly after asks whether to restart. Closing with uncommitted changes while the display is gone asks natively: commit, roll back or keep open.
- `CREATE INDEX` and `ALTER INDEX … REBUILD ONLINE` are not started while another session has uncommitted changes on the table: an online build waited for them, also past a cancel.
- "Build" on the model page says when it waits for another build of FerretSharp, and can be cancelled.
- The server load shows times in your culture and filters schema and module like every search box.
- A self-contained publish stops if the .NET SDK would bundle a runtime without its security fixes.

### Fixed
- Editing by key (WP-85):
  - The form follows its row when one write swaps keys (A 1 → 9, B 2 → 1); it showed the other row without a word.
  - A row a policy (VPD) hides after the write keeps its primary key; it got its ROWID, and the change hung on no row after the reload.
  - A grid redo stopped by something other than a write problem (a lost connection, a refusal) stays redoable; the redo button said the tab was closed.
  - A table keyed by a `TIMESTAMP(8)` or `(9)` can be edited: its key kept only seven digits, and writing said "deleted meanwhile".
  - A filter on `TIMESTAMP WITH TIME ZONE` takes an offset (`2026-03-15 23:30 +05:00`, `Z`) – in the grid and in the LINQ form; the placeholder names it.
  - The form on a row deleted while another row takes its key in the same write no longer shows that other row after the reload.
- A file of FerretSharp saved by hand in another encoding than UTF-8 is reported as not readable instead of stopping the start.
- A `connections.json` that cannot be read says why (line and position) in a notice and in the log, not only in the status bar's tooltip.
- A LINQ console helper that ends at start is reported at once with its exit code, not after the start timeout.
- The grid no longer queries rows before the first one (seen once as "Rows -500+", with "0 rows" in the footer).
- "Reload" after an error no longer logs unhandled errors of the old page's components and brings the error bar back.
- An aborted socket operation ODP.NET leaves after a connection timeout is logged as a warning, not as an error.
- A link asking for the "Usage" view opens the data when no C# project is linked.
- A dimmed settings area turns full on hover; Esc in a menu button's menu gives the button the focus; the note under the DDL says the grants follow below; the left resize handle of the change overview and the form no longer lies on the grid's scrollbar.
- A script keeps the line break most of its lines have; one pasted CRLF line made the whole file CRLF.
- A line break in a script's parameter name no longer moves header text into the SQL.
- Writing a WP-41 plan: a click right after a change no longer writes the old plan, and closing the view no longer stops between two files.
- The schema compare no longer offers to run the same DDL again when its page is built anew during a run.
- An untracked file in the work clone gets the "not committed" warning; paths with umlauts are read correctly.
- Hidden grant and synonym tabs no longer render with every change.
- ORA-22924 (a LOB's older version is gone) is explained like the other undo errors; the scripts' group tooltip, the mark of the time dialog's preset and a false hang warning while closing are fixed.

### Internal
- One building block opens every session beside the main one (`OwnSession`); one folder walk without links (`UserFolderPaths.SourceFiles`); one line-break rule for scripts and C# files; `QuietTimer` and `FileWatch` for the three file watchers; `CodeProject`, `GrantActions`, `TableKinds.ObjectType`.
- New tests for WP-41's guards and change paths, restoring rows, the script library's limits, the server load's list since loading and the WebView crash path; four groups of tests merged into theories, one removed. Every English text with a placeholder has a comment for the translator (test).
- Rules: `flashback.md`, `server-load.md`, `app-host.md`; the release skill sets the release state of the packages.
- CI: a job fails on text files with CRLF in the repository (also `tools/linux/Test-Linux.ps1`, read-only); the coverage badge no longer stops on a dirty checkout; Markdown files are text in `.gitattributes`.

## [3.70.0] - 2026-11-12

Write the designer's changes of a mapped table into your C# project, and run SQL scripts from a cell: scripts that name a column as their target show in the cell menu and run with the cell's value or the marked rows' values.

### Added
- *Designer changes into the C# project*: the designer's *C#* tab previews what a change of a mapped table means for the entity and its configuration; once the DDL ran, the *Columns* view offers it with *Write to project* – compared with the table as it is then, so a run that stopped halfway brings what ran, and several runs before writing come together. A new column becomes a property behind the last one and – if it says more than its name – a configuration line written like the others; a changed length, precision, scale or NULL adjusts `HasMaxLength`, `HasPrecision`, `HasColumnType`, `IsRequired`, the attributes and the `?` of the type, and adds nothing your project does not configure; a dropped column takes its property and its configuration lines with it, and what still names it (an index, a key, a navigation) is listed. Renames and type changes are only named for now. *Entity from table* writes a table without entity as two new files where most of your entities and configurations lie – folder, namespace, file-scoped or block namespace, encoding, line ending and indentation as there –, adds its `DbSet` in the style of the context's last one and registers the configuration where the context registers them one by one. Every file is shown as a diff first. FerretSharp writes only into the connection group's work clone, only one that holds the linked project and never the linked clone of a connection; it warns when the work clone is on the branch of a connection's linked clone or a file has uncommitted changes, writes a file only if it is unchanged since the preview, never overwrites an existing one, and builds and commits nothing.
- *Scripts in the cell menu*: a SQL script can name the column a parameter takes its value from – `-- @target customer_id CUSTOMER.CUSTOMER_ID` in its head. Right-clicking a cell of that column, or of any column that refers to it through a known relationship (foreign key, manual, by convention, from the C# model, also over several steps), shows the script under *Scripts*; a click opens it in a SQL tab of the same workspace with the cell's value and runs it at once if it only reads – also on Prod. Other parameters are asked for in a small dialog (*Run* or *Open in editor*), and their values come back next time until FerretSharp ends. A script with INSERT, UPDATE, DELETE or MERGE only opens. The scripts started last come first; five show, the rest behind *N more*, and the menu's filter finds them by name, description and folder.
- *List parameters*: `-- @param ids number list` marks a bind that stands alone in `IN ( … )`. Started from several marked rows, it takes the column's values of all of them, each once and without NULL, as one bind per value (up to 1000); the tab then is not linked to the file. With one value it stays a plain bind. A script that would grow too long by spreading the values says so instead of running.

### Internal
- Unit tests cover the script header's targets and list parameters, the search for scripts over relationships, the order of recently started scripts, the spreading of list binds (also with taken names and the size limit) and the start of a script from a cell.
- The Core reads and edits C# files with Roslyn (`Microsoft.CodeAnalysis.CSharp` 5.9, syntax only – no compilation, no workspace; ADR 0050). The ModelHost keeps Roslyn 4.11 for its scripting, since later versions do not load on .NET 8.
- Unit tests cover planning and writing designer changes into the C# project: the changes of an entity and its configuration, new entity files, the work clone as target, the diff preview and writing only unchanged files.
- The test for a hanging session opening holds every opening until its time limit is seen – it failed on main when the opening finished at once and set no timer.

## [3.69.0] - 2026-11-10

Compare views by their definition in the schema comparison, and run its DDL proposal right on the target.

### Added
- *Schema comparison*: views and materialized views now compare by their definition. Each gets a *Definition* row – its query with `WITH READ ONLY`/`WITH CHECK OPTION` or, for a materialized view, its refresh options; spaces, comments, letter case and the prefix of the own schema do not count, so `ERP.KUNDE` on Dev equals `ERP_TEST.KUNDE` on Test – and a *Status* row, where an invalid view counts as a difference. A click on the definition row shows the text of each variant and the sides that have it.
- The columns of an invalid view (type `UNDEFINED` after a failed compile, as after a Data Pump import) are no longer reported as differences; the status row shows the cause.
- The DDL proposal writes views instead of pointing to the DDL view: a missing view is created with the reference’s query, column list, option and comments, a different one is replaced (`CREATE OR REPLACE`: grants stay, a warning says that its INSTEAD OF triggers go), an invalid one compiled. Views run after the views they select from. A missing materialized view is created with its refresh options (with a note that it fills on creation); one with other refresh or query rewrite options is altered in place; one with another query only as a commented-out `DROP` and `CREATE`, since dropping it removes its rows. Warnings appear when the query names the reference’s schema or selects from a view the target lacks and the choice leaves out.
- An invalid view’s status cell explains that Oracle marks a view invalid after DDL on its tables and compiles it on its next use.
- *Schema comparison › DDL proposal › Run …*: runs the proposal on the target side, in the active workspace of its connection, with the confirmation every DDL gets (Prod named, an open write transaction rolled back only if you agree, a locked workspace never). A target connected in the background runs without switching to it; one not connected yet is connected first. Hints – drops, renames, what you decide – never run; a line says how many stay in the script for the SQL editor. After the run the target is read again and the dialog shows what is left; a failure stays in the dialog with the statements that ran. The dialog stays open while the DDL runs. A locked workspace of a target in the background (Prod) first needs switching to it to unlock; a lost target offers to reconnect. *Open in SQL editor* stays as before.

### Changed
- *Schema comparison*: the search, the opened rows, *Show more* and an open DDL proposal now stay when you come back to the comparison – before, they were gone after *Open in SQL editor* or switching connections.
- The selects and text fields of the schema comparison, its DDL proposal, *Copy to another connection* and *App statements* look like every other field.
- Running DDL from the table designer, the index, synonym and grant drafts or the schema comparison shows the rollback of the workspace's open write transaction before the first statement, with time and *Cancel* – the rollback finishes, no DDL runs after it; a rollback that hangs offers *Disconnect session*. *Close* stays off from the confirmation on.

### Fixed
- *Server load* and *App statements*: when Oracle has already freed a statement's plan from the shared pool (it keeps the figures longer), the statement's details say so and that the next run brings the plan back – before, they showed an empty plan with the hint about GATHER_PLAN_STATISTICS. For a statement that never has a plan (a PL/SQL block such as EF’s `SaveChanges`, `CALL`, `ALTER SESSION`, most DDL) they say that instead.

### Internal
- CI: runs of a pull request are grouped by its number. A run GitHub started for a push shortly before the merge only after the merge landed in main's group and cancelled main's run of the merge commit.
- The schema snapshot reads view texts from `TEXT_VC` and only those longer than 4000 bytes as LONG. Integration tests cover a long view, a column list with `CHECK OPTION`, a view on a view and an invalid view, and run the proposed view DDL through the schema path in a schema of their own.
- The integration tests that look up another session's cursor run the statement once more when Oracle has freed its plan meanwhile (the server load test failed so in CI); a new test frees the plan with `DBMS_SHARED_POOL.PURGE` and checks figures without plan and the plan after the next run, another one a PL/SQL block found without plan.

## [3.68.1] - 2026-11-10

Fixes for the SQL dialogs – the DDL proposal’s header, the intended width and scrolling – and the table comment in the schema comparison’s DDL proposal.

### Fixed
- *Schema comparison › DDL proposal*: with long connection names the header ran past the dialog and cut off *Open in SQL editor* and Close. The two sides (*Align … to …*) now have a row of their own below the title and wrap in a narrow window; the buttons stay top right as in every dialog.
- The DDL proposal, the SQL preview and the error dialog are now as wide as intended: up to 900 px instead of 640 px, so long statements wrap less.
- The same three dialogs scroll below their header when they are taller than the window – a long list of bind variables or the DDL proposal's notes in a low window no longer cut off the end.
- *Schema comparison*: the DDL proposal for a table the target lacks writes the table's comment (`COMMENT ON TABLE`) along with the column comments – before, only the column comments came along. Comments still do not count as a difference.

### Internal
- A test finds a rule for one dialog's class that the general dialog rules further down in the stylesheet silently override – as with the SQL dialogs' width.

## [3.68.0] - 2026-11-10

Keep a result in the SQL editor while the next statement runs, copy DDL without the owner, and choose the objects of the schema comparison’s DDL proposal.

### Added
- *Keep result* in the SQL editor: a result stays, with its rows as they were read, when the next statement runs – also the same statement again – like pinning in SQL Developer. Up to ten per tab stand in the bar above the grid with a camera, named by the table (or the statement's first word) and the time; a double click renames one, ✕ closes it, *Let go* leaves it until the next run replaces it. A kept result never runs its query again: scrolling, sorting (in memory), copying column values and exporting take the rows it holds (*Kept rows · N rows* in the menus), the form and comparison work as before. It keeps the rows loaded so far, at most 10,000; *Load all rows* in the footer reads the rest of a result first. A result read while the workspace had uncommitted changes says so. Kept results live in memory only. Keeping or letting go has a shortcut action without a default key (*Keep or let go of result*).
- Every query result of the SQL editor has a header with the statement it came from and the time it ran; unfolded it shows the whole statement and the values of its bind variables. *To the editor* selects that statement in the script if it is still there exactly so, or inserts it at the cursor.
- *Without owner* in the DDL view: the `CREATE` statement and the GRANT statements leave the object's own schema out (`CREATE TABLE "ORDERS"` instead of `CREATE TABLE "SHOP"."ORDERS"`), so you can copy them into a database with another owner without editing. References into other schemas stay, and so do string literals, comments and unquoted names in the source of a view. The switch is kept for the next time and is also under *Settings › Data view › DDL without owner*.

### Changed
- *Schema comparison*: the DDL proposal covers only the objects you tick in the matrix – nothing is ticked at first, and *DDL proposal (n) …* waits for a choice. The box in the header ticks every object the filters and the search let through (also those behind *Show more*); objects alike on all sides cannot be ticked. The choice stays while you filter and over a new comparison of the same sides – objects that are now alike drop out – and is not saved with a comparison. A foreign key to a table the target lacks and the choice leaves out is marked in the script (it would fail with ORA-00942); chosen objects that are alike on the two sides of the proposal are named in the dialog.

### Internal
- The server load integration test waits up to the statistics lag for `V$SQLSTATS` to count every execution, compares the page with what the server counted and says what it saw when it times out.

## [3.67.0] - 2026-11-09

Filter a table by a SQL condition you write – subqueries on other tables included – and keep editing, jumping and exporting as in any table tab.

### Added
- *SQL condition*: a table tab filters by a condition you write instead of its filter rows, as in the WHERE field of SQL Developer – `ID IN (SELECT …)` on other tables with another `IN` inside, whatever the database understands. *SQL condition* in the filter bar starts with the current filter written as SQL (values as literals); <kbd>Enter</kbd> applies, <kbd>Shift</kbd>+<kbd>Enter</kbd> starts a new line, and the field completes the table's columns and other tables like the SQL editor. *Recent* offers the last ten conditions applied to the table (they are kept with their values, like the SQL editor's history). *Filter bar* goes back to the filter rows – without asking if the condition is still the one it started with. The tab stays a table tab: editing, FK jumps, display columns, counting, export, *SQL* and the plan use the condition. A condition is checked before it runs: parentheses closed, nothing that would change the statement around it (`ORDER BY`, `UNION`, `FOR UPDATE`, `;` outside parentheses), no bind variables; anything else is the database's own error at the field.
- A condition is not a filter row: links, presets, LINQ, *Time travel* and *Data diff* take only filter rows and say so for a tab with a condition. A time travel tab has no SQL condition.
- *Settings › Data view › Filter starts with*: a table opened from the explorer can start with the SQL condition. FK jumps, links and presets bring filter rows and open in the filter bar either way. Switching has a shortcut action without a default key (*Filter bar ↔ SQL condition*).

## [3.66.0] - 2026-11-09

See what changed in the database since a point in time – new, changed and deleted rows of the tables you choose, whoever changed them. Look at a table as it was earlier, and set rows back to that state.

### Security
- FerretSharp ships with the .NET runtime 10.0.14, which fixes an out-of-bounds write in the Brotli decoder (CVE-2026-111497) and completes the fix for `SocketAsyncEventArgs` (CVE-2026-70197).

### Added
- *Data diff*: *Start comparison* in a workspace's menu remembers the database's state now; *Compare* later shows, in the tab *Data diff*, which rows of the chosen tables are new, changed or deleted since – also those your app, a job or a colleague changed and committed. The database compares the state now with the state at the start (a flashback query with `MINUS`), so only the rows that differ come over the line; a changed cell is marked and shows its value at the start in its tooltip, *Only changed columns* hides the others. The table of the active tab joins with its filter when you start; *Compare this tab* in a tab's menu adds another (or takes its new filter), *+ Table* in the diff tab a whole table. The start point stays with the workspace across restarts (only the database's change number and the tables, never values); the results are kept in memory only. A chip on the workspace shows the start time and compares on a click.
- The comparison reads in a session of its own, never the workspace's: it sees what is committed, not your uncommitted changes, and does not wait behind your statements. It reaches back as far as the database's undo does (often a few hours); tables of other owners need the right `FLASHBACK`, and both are explained if they stop a comparison. At most 10,000 differing rows per table are shown. A table without primary key is compared by ROWID. LONG, XMLTYPE and object columns are not compared; CLOBs by their first 200 characters and length, BLOBs by length.
- *Time travel*: *Time travel…* in a table tab's menu (also in the command palette; no default key) opens the table as it was at a time you choose – date and time to the second, or 5, 15 or 60 minutes ago – with the tab's filter and sort order, read only, in a tab of its own with a banner and the time in the tab. Filter, sort, copy, export, the form and the LOB dialog read that state, FK jumps lead to the same point, *Open as it is now* back to the present. It reads committed data on the connection's own read session. The dialog says how far the database's undo reaches about (where you may read `V$UNDOSTAT`); a time too far back is explained.
- *Data diff*: the start point can lie at a chosen time (*Start comparison from…*, *Start point from…*), and *State at start point* opens a table of the diff as it was then. Tick rows and *Set back to …* makes them pending changes of the table's tab: a deleted row is inserted again with its old values (CLOBs and BLOBs whole), a changed one gets its old values, a new one is deleted. Nothing is written until you write; one <kbd>Ctrl</kbd>+<kbd>Z</kbd> takes them all back, and the reading can be cancelled. Not on a locked workspace or while it writes or commits, not for deleted rows of a table with `GENERATED ALWAYS AS IDENTITY` (their old id cannot be inserted) or of a table compared by ROWID with row movement (a moved row would be doubled). A row is left alone and counted if a value would not come back exactly – a LONG or XMLTYPE, a type the grid does not write such as INTERVAL, a time zone region, fractions of a second beyond 7 digits – or if a LOB is larger than 100 MB.
- A time travel tab shows its data only: its menu greys out the designer, the other views, building a query and the LINQ console.
- *Server load*: *Origin in code* marks projects of the solution that are not built – their methods are missing, so the list may be incomplete or empty – and offers *Build projects* right there.
- *Build projects* shows how far the build is: a bar with the solution's projects built so far and the one finished last.

### Changed
- *Data diff*: the start point is taken exactly from `V$DATABASE` where you may read it (otherwise mapped from the time, as before), and it belongs to its database: a start point of another database – a profile switched, a test database set up anew – is dropped with a notice. None of this needs the Diagnostics or Tuning Pack.
- Updated libraries: ASP.NET Core components and hosting 10.0.14, the Oracle driver 23.26.400, Windows Credential Manager access 3.0.10.

## [3.65.1] - 2026-11-08

The right-click menu of the code editors looks like a menu again and saves the selection as a script; the script dialog's description box shows two lines.

### Fixed
- *SQL scripts*: the editor's right-click menu had no way to save; it now has *Save selection as script…* (without a selection, the statement at the cursor).
- The right-click menu of every code editor (SQL, LINQ, PL/SQL source, LOB text) had no background, border or separators – its entries floated over the text.
- *Save as script*, description: the box was one line high with its text at the top edge and in a monospace font; it now shows two lines in the font of the other fields.

## [3.65.0] - 2026-11-08

Save queries as SQL scripts in your own, a group’s or a shared folder and get them back from the explorer, the SQL editor and the quick open.

### Added
- *SQL scripts*: save queries as `.sql` files and get them back. In the SQL editor, *Save* stores the window as a script (or into the script file the tab shows); the menu beside it saves the selection, and a history entry has *Save as script* too. A dialog asks for name, folder, subfolder and a description; the variables of the tab go into the file’s head as parameters with their type – never with a value. Scripts live in three folders side by side: your personal one (`scripts` in the data folder, or a folder of your choice), one per connection group (the scripts of a product, seen only by its connections) and a general one for every connection, e.g. in a shared repository – FerretSharp writes there too, committing is up to you (*Settings › SQL scripts*). The explorer has a section *Scripts* with the folders as a tree and a name search; a click opens a script in a new SQL tab with its parameters as typed variables, and nothing runs. The right-click menu inserts it into the current SQL tab, shows the file or deletes it. The panel *Scripts* beside *History* searches name, description and folder and inserts a script at the cursor. The quick open finds scripts by name.
- A SQL tab opened from a script is named after it and marked with a dot while it differs from the file; it is saved only when you say so, and an unchanged one closes without asking. When the file changes outside FerretSharp (a `git pull`), an unchanged tab reloads it quietly, a changed one asks, and saving over a file changed since asks first. The action *Save SQL script* has no default key; assign one in the shortcuts.

### Fixed
- Display columns, the report’s exceptions and exported model files in a shared folder: saving wrote through a file named `….tmp` beside them – a link of that name in the repository sent the content to a file outside it, and a file of yours of that name was replaced. They are now written beside the file under a name of their own.

## [3.64.0] - 2026-11-08

The server load page names the methods of your C# project that may send a top statement, and a statement’s details open in a dialog with folding sections.

### Added
- *Server load*, details of a statement: with a linked C# project, *Origin in code* names the methods of your solution that may send the statement, best fit first – read from the compiled code, without your app running and without a change to it. A method fits by the statement’s tables it queries or reaches over a navigation (`Include`, lazy loading), by the columns both filter by and, for an `UPDATE` or `INSERT`, by the properties it writes that the statement sets; why is shown beside it, and a click opens the line in Visual Studio. These are candidates, not a sure match: each shows its rank (candidates the score cannot tell apart share it, marked “=”) and a meter of how much of the statement it covers – its tables, filter columns and set columns; green only when it covers all of it and filters by nothing more. The tooltip names what is missing and what the method has beyond the statement. Statements on no table of the model show nothing, and the solution is only read for the others.

### Changed
- *Server load*: a statement’s details open in a dialog instead of below the list, so a long list need not be scrolled to its end. The head shows the statement’s figures from the list, ↑ ↓ step to the previous or next statement, and the SQL text, the origin in code and the plan with the figures since loading fold – the SQL text open at first; what you open stays open for the next statement. The charts name their values on the y axis, and the scale of the active sessions ends at a round number.

## [3.63.1] - 2026-11-07

The top statements of the server load page no longer count a statement many times over when its plan changes with its bind values.

### Fixed
- *Server load*, top statements while the page was watching: a statement whose plan changes with its bind values (adaptive cursor sharing) counted all its figures since it was loaded once more with every plan it had not used before – millions of executions within a few minutes. The figures are now kept per statement, whatever plan Oracle shows for it.

## [3.63.0] - 2026-11-07

A server load page with the top statements of the database without management packs, primary keys of existing rows can be edited, and cancelling a query inside Oracle’s own lookups stops cleanly.

### Added
- *Server load*, a page at the top right: how busy the database server of the shown connection is and which statements make it so. Tiles show the host CPU, the average active sessions against the number of CPUs, the share of database time on CPU, executions per second and what the sessions wait for most; two charts show how it went while the page was watching, up to the last hour. The top statements come in two views: what they did while the page was watching (since it was opened, or the last 5, 15 or 60 minutes) or, like the reports of SQL Developer, since each was loaded into the shared pool – sortable by CPU, time, executions, buffer gets and more, also per execution, filtered by schema and module, saved as an Excel file. A click shows the whole statement with its figures and plan, statements your app runs are marked, and the sessions running a call right now are listed with what they wait for. The page reads only views outside the Diagnostics and Tuning Pack (no ASH, AWR or SQL monitor), on a session of its own every 30 s while it is shown; it needs `SELECT_CATALOG_ROLE` or grants on the V$ views.
- Primary key values of existing rows can be edited in the grid and the form, also with one value for many cells. Before writing, the rows that still point to the old key are counted along every relationship into the changed columns – foreign key constraints as well as manual ones, ones by convention and those of the C# model. If there are any, or a count does not finish, a dialog lists them with their numbers and asks whether to write anyway; with a constraint behind it Oracle refuses the change, rows referencing without one point nowhere afterwards. After the write the row goes on with its new key, and undo gives it the old one back.

### Fixed
- Cancelling a query that was just inside one of Oracle’s own lookups (for example a query over `ALL_OBJECTS`) could end in an error message such as ORA-22303 instead of simply stopping: the cancel came further down Oracle’s error stack and was not recognized.

## [3.62.0] - 2026-11-07

Drag tabs to another place and show the tab bar in several rows, icons for the sections of the settings page, the side panels of the relationship view can be dragged wider, and the window no longer goes empty over Remote Desktop.

### Added
- Drag a tab to another place in the tab bar: before or after another tab, the pinned ones among themselves. Near an end the bar scrolls along; the order is kept with the workspace.
- The tab bar can show several rows (*Settings › Appearance › Tab bar*): the tabs wrap in their order and no row moves when you switch tabs; past three rows the bar scrolls up and down. One row that scrolls sideways stays the default.
- The log notes the sizes along the way from the page to the screen whenever the window changes size or state – window, browser, page, the last picture captured and the picture shown –, and when the picture shown takes a new size. Over Remote Desktop the window sometimes stayed empty after the start or showed the picture of the previous size until it was minimized; these lines show where the size gets stuck.

### Changed
- Scrollbars are easier to grab: the thumb is twice as wide (8px instead of 4px), in the explorer, the grid and everywhere else. The tab bar's thumb, shown while the mouse is over the bar, now really shows – before it stayed invisible in the app.
- Each section in the list of the settings page has an icon in front of its name, so a section is found at a glance.
- The list of ways beside the diagram of *Relations › Path to …* and the side panel of *Relations › Build query* can be made wider or narrower like the other side panels: drag the edge toward the diagram, a double click goes back to the default. Each width holds for every relationship view and is kept after a restart.
- A new empty SQL or LINQ tab ("+ SQL", "+ LINQ" and their shortcuts) opens at the end of the tab list, beside the buttons, instead of after the active tab. One opened with a statement or code – "Open in SQL editor", a query from the diagram – still opens after the active tab. When the bar is full, it scrolls far enough to keep the buttons in view.

### Fixed
- Over RDP the window could go empty for good after switching between the remote desktop and other windows on the PC, also after minimizing and restoring: without WPF's front buffer the WebView's picture is now shown in software, so it comes back after every restart of the capture. The log notes when the front buffer goes and when the render tier changes.

## [3.61.0] - 2026-11-06

Every way between two tables in the relationship view, a searchable list with suggestions for the table of a new foreign key, and a table can open on another view or without rows.

### Added
- Every way between two tables (*Relations › Path to …*): pick a table, and the view lists each chain of relationships from this table to it – over parents and children, every table at most once, the shortest first, “1 : 1” for ways over parents only. There is no limit: ways come in blocks of 50 while the search runs in the background, “More ways” goes on, “Cancel” stops it. A diagram shows all ways found, a way under the mouse lights up. “Not via this table” leaves out tables every way would pass, like who created a row – kept per connection. A way becomes the query of “Build query” (replacing it or added to it), or is copied as text or Mermaid.
- Choose the view a table opens on (*Settings › Data view*): the data, as before, or one of the detail views – columns, constraints, DDL and the others. It applies to tables opened from the explorer, the command palette, a diagram or a column header's menu; a jump to referencing or referenced rows still opens the data, a link its own view, a tab restored with its workspace its saved view. Without a linked C# project, "Usage" opens the data.
- A new foreign key in the table designer picks its referenced table from a list with a search field – ranked like the command palette, underscores may be left out, also by C# entity name, each table with its primary key beside it; ↑ ↓ and Enter work from the field. With the first key column chosen the designer suggests the table: a relationship of the C# model without constraint on exactly these columns, a table whose single-column primary key has the column's name (`KUNDE_NR`), or one the column is named after (`KUNDE_ID`, `KUNDEID`, `ID_KUNDE` → `KUNDE`, `KUNDEN`, also after a prefix like `T_`). One clear suggestion is taken at once with its key, shown as "suggested" until you pick a table yourself; several stand on top of the list while they match the search as well as any other table. Nothing of this needs a round trip. "Path to …" in the relationship view picks its table with the same list.
- Rows on request (*Settings › Data view*): a newly opened table shows its columns without rows until "Load" in the footer, reloading, applying the filters or a click on a column header asks for them – so a big table or view can be filtered first. Jumps to referencing or referenced rows, links and restored tabs load at once; counting the rows works before loading.

### Changed
- A table tab reads its rows only once its data view is shown: a tab opened on another view – the columns from a link in the designer, the synonyms or privileges from the object menu – ran the grid's query in the background.

### Internal
- `tools/linux/Test-Linux.ps1` builds and runs the unit tests under Linux in Docker like the first CI job, on the working tree; `ship-wp` runs it before the push, and the test rules name the Linux traps.

## [3.60.0] - 2026-11-05

Drag the explorer wider and the SQL and LINQ editors taller, foreign keys come along in the column ADD script, and INSERT exports leave out identity ALWAYS and virtual columns.

### Added
- The explorer can be made wider or narrower: drag its right edge. The SQL editor and the LINQ console's query editor can be made taller or lower: drag the line between the editor and its results. The explorer's width holds for every connection; each SQL and LINQ tab keeps its own editor height, saved with the workspace. Both are kept after a restart. In a small window the editor gives way, so its results and the drag line stay in view. The statement history beside the SQL editor is as tall as the editor; its list scrolls.
- A double click on a drag handle – also those of the form and of the change overview – goes back to the default size.

### Changed
- `ALTER TABLE … ADD` for columns on another database (right-click in the "Columns" view or on a column header) brings along the foreign keys made only of the picked columns, after the columns and with their `ON DELETE` rule; a referenced table of the source's owner is the one in the target's owner. A foreign key whose columns all get a value at once (a default) warns that it checks the existing rows; one on a picked key column of its own table warns that the key is not in the script; one whose parent table cannot be read is named as a note. While the menu reads the constraints it says so, and Escape still closes it; the script goes to the clipboard also when the window is no longer in front. Should the constraints not be readable, the script says it has no foreign keys.

### Fixed
- Notes and warnings of a DDL script (schema comparison, designer, columns for another database) stay comments when a quoted name holds an unusual line break (a lone carriage return, NEL, LS or PS): the SQL editor broke the line there, and the rest of the name became a statement of the script.
- "Copy as INSERT" and the SQL script leave out identity columns `GENERATED ALWAYS` and virtual columns: Oracle refuses any value for them (ORA-32795, ORA-54013), so the script failed on every row; it now runs, and Oracle assigns new keys. The header names each column left out and, for a primary key, that references to the old keys do not follow; a table of only such an identity gets `VALUES (DEFAULT)`. In the SQL editor the result's columns take this from the table's structure. An identity column `BY DEFAULT` keeps its values, and the header no longer claims it rejects them – it notes that the sequence does not advance. "Copy as C# objects" leaves these columns out too (EF Core would send a key set in the initializer); the `HasData` seed keeps the key, which it needs.

## [3.59.0] - 2026-11-03

A report page on how the C# model and the database fit, with a file of tables meant to have no entity; names beside foreign key values and pinned columns in SQL and LINQ results; the SQL editor splits only at `;` and `/` lines; and typing over Remote Desktop no longer lags.

### Added
- The results of the SQL editor and the LINQ console show the names beside foreign key values, as a table does: a column read from a foreign key column of a table whose target has display columns reads `4711 · PetersPizza`, also in the form and in the Excel export (of the selected rows and of all rows, looked up anew while reading).
- Pin columns of a result to the left: from the column header's menu (SQL editor), the cell menu or by dragging, as in a table. The pins belong to the tab and apply to every result it shows – a script's results keep theirs –, by column name; a name the result has twice (`ID` of a join) is pinned per column. They are saved with the tab, at most 30, and go with it. Form and row comparison show the pinned columns first.
- The report (button in the top bar): how the shown connection's C# model and its database fit, on one page. Tiles count tables with and without entity (coverage), columns without property, the model without counterpart, differing columns by severity, relationships only in the model or only in the database and – once read – unused columns; a click opens the section. Each section folds, filters and lists the first 25 entries: tables without entity with their relationships ("Create entity" opens "Entity from table"), columns without property by table with NOT NULL columns without default marked ("Copy property code"), relationships only in the model ("Create constraint" where the other side is the primary key) and foreign keys only in the database ("Copy navigation"), and the entities with their table, properties and value converters. The report uses only what is loaded – no query of its own – and names the state of each source. Switch the connection at the top.
- Tables meant to have no entity: "Mark as exception…" notes a table, or a pattern like `AUD_*`, with a reason in `report-exceptions.json` – in the data folder, or a file of your own in Settings › C# model, also per connection group, e.g. in the company's repository. One line per entry, other and unknown content is kept, and a file that is no valid JSON is reported and never overwritten. Audit tables by the connection's audit template are left out by themselves; hidden tables are counted and can be shown.

### Changed
- The SQL editor separates statements only at `;` and at a line with only `/`, no longer at a blank line: a statement laid out with blank lines – a view with a `PIVOT` below its subquery – was cut apart, and Ctrl+Enter ran only a piece of it. Statements written one below the other now need their `;`; only a trigger or another PL/SQL object starts a statement of its own without one behind a statement that is no block, and a `BEGIN` block behind a statement without `;` is refused with a hint instead of being cut apart. A statement taken from the history ends the script's last one and itself.
- The model page keeps where the model comes from, loading, building and the export; its lists – matching, differing columns, unused columns, the table of entities – moved to the report. "Show in the report" in the LINQ console (after ORA-00904) opens the report at the model without counterpart.
- A newly opened SQL editor tab takes the focus, with the cursor at the end of its text – also when it opens from a menu with a statement ("Open in SQL editor", `SELECT *` from the explorer). Tabs restored with their workspace do not take it.

### Fixed
- Ctrl+C on a cell of a new row, not yet written, copies its value. Before, it copied nothing, and a following Ctrl+V pasted whatever was copied earlier. In an open cell editor Ctrl+C is left to the editor, as Ctrl+V is: without marked text it no longer replaces the clipboard with the cell's stored value.
- Typing over Remote Desktop no longer lags: WPF drew the window in software in a remote session and read every picture of the page back from the graphics card first; it now uses the graphics card there too. The start option `--rdp-software` goes back to software, should a remote session show the window wrongly; the log notes at the start whether the graphics card is used in a remote session.
- Coming back to the computer from Remote Desktop (or the other way) no longer shows "Unexpected error" and a picture that stands still until the window is minimized: rebuilding the picture of the page failed while Windows was still setting up the screen; it is now tried again until it works, and the picture is rebuilt a few seconds after every switch or unlock.

## [3.58.0] - 2026-11-03

Build a query in the relationship diagram as LINQ and SQL, create a foreign key constraint from a relationship of the C# model, and cancelling sends breaks in band by default.

### Added
- Build a query in the relationship diagram: "Build query" in the view "Relations" (or in the right-click menu of a table) turns a click on an edge into a step of the query – to a parent, over several levels, or to the children, of which one row is chosen by its conditions and order (the first by the primary key without one). The same table can come in twice over different relationships (invoice and delivery customer). A side panel shows the query as a tree; for each node you tick its columns, give a value its own name, add conditions as in the filter bar and, for a chosen child, its order. The query is kept with the tab.
- The query as LINQ in the style of hand-written query extensions: an expression per value over the root entity (`a.Kunde.Name`, optional navigations with `!`, value types through them nullable), a chosen child as an expression of its own that the values use through LinqKit's `Invoke`, the conditions of the root and its parents as a filter – a method once a condition is marked "as parameter" –, a projection and the DTO. Names, namespace, `record` or `class`, the DTO itself and LinqKit can be chosen; your own mapping library gets its lines from a template (head, a line per value, foot). The choice is kept per linked project. "Open in LINQ console" runs it with the parameters as variables. When a chosen child has several values, the panel also offers the query that reads it once (`SelectMany … Take(1).DefaultIfEmpty()`) – with an expression per value the SQL reads it once per value; which is faster depends on the data.
- The query as SQL: parents join INNER where an enabled and validated constraint on NOT NULL columns guarantees them, LEFT otherwise; a chosen child is an `OUTER APPLY … FETCH FIRST 1 ROW ONLY`. Conditions keep the grid's NULL rules, so LINQ and SQL find the same rows. A preview shows the first rows; the SQL opens in the SQL editor, or "Create view…" creates a view after the usual confirmation (values written into it, conditions marked as parameters left out with a note, never `OR REPLACE`).
- The LINQ console takes `using` lines at the start of the code.
- "Create constraint" at each relationship of the C# model in the "Constraints" view: the designer opens on its constraints tab with the relationship as a new foreign key – its columns, the referenced table and columns, a suggested name and an index on its columns –, checked and run like one added by hand. An incoming relationship opens the table it starts at, where the foreign key belongs. Greyed out unless both sides are tables (not a view, not a table reached through a synonym); where the referenced columns are not the primary key, the tooltip says that Oracle needs a unique key on them, and the designer checks it once it has loaded the table. Values without a match in the referenced table still make it fail (ORA-02298) – counting them first is planned with the relationship check (WP-43).

### Changed
- Cancelling no longer loses the connection over a VPN that mishandles out-of-band breaks: breaks now always go to the server in band, as `--disable-oob` did since 3.50.2 (which is no longer needed and ignored). The start option `--enable-oob` goes back to the driver's default; the log notes it at the start, and a lost connection's history then ends with "out-of-band breaks allowed".

### Fixed
- In the table designer, a foreign key to a table dropped since the schema was read no longer breaks the tab ("Something went wrong in this tab"): its referenced column stays empty, and the designer says the key does not fit.
- In the table designer, columns added to a new foreign key before its referenced table had loaded now get their referenced column too – before, they had to be chosen by hand. A referenced column filled in takes the primary key's next column not used yet.

## [3.57.2] - 2026-11-02

Ctrl+V pastes a value into grid cells without opening the editor.

### Fixed
- Ctrl+V on a cell that is not being edited pastes the copied value – before, it did nothing unless a double click had opened the editor. With marked cells it goes into all of them, with several selected rows into the focused column of each, as Ctrl+Enter does; checked like a typed value and one step for Ctrl+Z. A value copied from Excel loses its line break and quotes; a cell copied here with Ctrl+C or "Copy value" comes back whole, line breaks and NULL included. Ctrl+C on one marked cell now copies it like Ctrl+C on the cell – its value, not the enum member shown and not in quotes. Several cells or other text over several lines are not pasted this way yet, and a clipboard without text (a picture) sets nothing; a notice says so.

## [3.57.1] - 2026-11-02

Suggested file names and the code usage cache no longer pick their folder, and the log notes when the window stops responding.

### Security
- The file name a "Save as" dialog suggests no longer picks the folder. It comes from names in the database – a table, column, synonym or grantee –, and a quoted name with `\`, `/` or `..` made the dialog start in another folder; one with `%APPDATA%` was saved into that folder, as the dialog expands environment variables. Such characters now become `_`, as do characters that show a name reversed, and a device name like `NUL` gets a leading `_`.
- The cache file of the code usage no longer takes its folder from the assembly name of the linked project: a name with `..\` wrote it outside the cache folder, one with `:` or a device name like `NUL` kept it from being written. Usual names stay as they are, so existing cache files stay valid.

### Added
- The log notes when the window stops responding for 5 seconds or more – when it started and, once it responds again, how long it took –, also without the setting "Log UI stalls". Next to it stand what the graphics output runs on (remote session, monitors, render tier) and every change of the display settings and of the Windows session (RDP connected or disconnected, locked), to find out what froze the window.

## [3.57.0] - 2026-11-01

Object privileges and synonyms in the explorer, right-click menus on objects and tabs, tablespaces in the designer, and typing without delay.

### Added
- Synonyms: tables, views, materialized views, packages, procedures and functions have a view "Synonyms" with the private and public synonyms on them. "Create synonym" suggests the object's name, says at once if the name is taken (a table, view, sequence, PL/SQL unit or synonym of the schema has it) and creates a private synonym in the browsed schema or a public one; a row's "Drop" removes it. Both run after the confirmation every schema change gets (a public synonym is for every user of the database, it says), can go to the SQL editor instead, and name the missing privilege when Oracle refuses (`CREATE PUBLIC SYNONYM` …).
- "Synonyms of the schema" in the command palette: the schema's private synonyms with their targets and whether those are there – "target missing" (dropped, owner gone), "missing or no access" (Oracle does not tell which), "over DB link" – to find and drop those leading nowhere; "Only without target" narrows the list.
- The right-click menu of an object reached through a synonym can drop that synonym.
- Privileges: tables, views, materialized views, packages, procedures and functions have a view "Privileges" with the object privileges on them – grantee, privilege, columns, who granted it and whether with grant option. "Grant privilege" offers the privileges that fit the kind of object, suggests users, the roles seen on the object and PUBLIC, and can grant INSERT, UPDATE and REFERENCES on single columns; for a user it can also create a private synonym in that user's schema, so it can name the object without the schema (or give the statement to copy, where creating it there takes a privilege you lack). A row's "Revoke" says beforehand what goes along – Oracle revokes per object only, so the privilege goes on every column, and whoever got it passed on loses it too. Both run after the confirmation every schema change gets and explain the usual refusals (no grant option on another schema's object, a view over tables the owner may not pass on, granted by someone else, foreign keys over REFERENCES). On another schema's objects Oracle shows only the privileges your session takes part in; the view says so.
- The DDL view lists the object's GRANT statements below its DDL, also where `DBMS_METADATA` needs a role the user lacks.
- "Privileges in the schema" in the command palette: the privileges on all objects of the schema, filtered by grantee, and with "Only objects without a privilege for it" the tables, views, sequences and PL/SQL units a user has no privilege on – directly or through PUBLIC –, to grant it right there.
- Right-click menus in the explorer: a table, view or PL/SQL object opens in one of its views, as `SELECT *` in a new SQL tab, as its DbSet in the LINQ console or in the designer, and on another connection (connecting if need be). Its name, `OWNER.NAME`, entity and DbSet can be copied, and a trigger can be enabled or disabled through the SQL editor. The head says what the object is: behind which synonym, from which schema, its entity, invalid or disabled.
- The right-click menu of a table or PL/SQL tab has the same actions, acting on that tab – SQL and LINQ with its filters and sort order –, plus "Duplicate tab" (a second tab with the same filters, sort order and view, right after it) and "Show in explorer" (switches the explorer to the object's section, clears the search and scrolls to it). Both are also in the command palette and can get a shortcut of their own.
- Each column of a new index can be sorted descending ("ASC"/"DESC" next to the column), for queries that order by several columns in different directions. The draft warns if all columns are descending: an ascending index serves the same orders and also backs foreign keys.
- Tablespaces in the designer: a new table, a new index and the indexes that new primary keys, unique keys and foreign keys bring along can go into a tablespace of their own. The choice starts at the schema's default; a suggestion names where most of the table's indexes (or the schema's indexes and tables) lie, "Take" chooses it. The field for the indexes appears below the new constraints once the draft creates an index, and names them. A key that an existing index already backs keeps using it – Oracle would refuse the tablespace there – and the designer says so. A new audit table goes into the tablespace of its table. Temporary tables keep their indexes in the temporary tablespace and are offered none.

### Fixed
- After DDL that opens or closes no tab – a synonym, a view created in the SQL editor – the explorer kept showing the old list until something else changed.
- Typed characters often showed up only with the next key or caret blink, up to two seconds late, and the caret blinked unevenly – mostly in a large window. The window could show a picture of the page before it was completely drawn; it now waits for it.
- An index whose first column is descending no longer counts as the index of a foreign key: Oracle still locks the whole child table when a parent row is deleted. The Indexes view now suggests an index for such a foreign key, and the designer creates one with a new foreign key.
- The ✕ and other symbols on small buttons sit in the middle again instead of slightly to the right – in the table designer's rows, the menu of a connection, the filter presets and the list of changes.

## [3.56.1] - 2026-10-30

The window no longer freezes after sleep or stops at an intermediate picture, and the table designer keeps its column head in view.

### Fixed
- After waking from sleep the window could stay frozen on its last picture: the cursor still changed over buttons, but clicks seemed to do nothing. FerretSharp now captures the page anew after waking (WebView2 1.0.4258.31, which also recovers after a change of the displays). Should it still happen, minimizing and restoring the window brings the picture back.
- The window could keep showing an intermediate state until the next click: the LOB dialog stayed at "Loading …" with large CLOBs, rows after jumping along a foreign key stayed empty, a SQL tab showed only its first line after switching to it. The last picture of a quick series of changes was dropped while the previous one was still being drawn; it now waits until it can be shown.
- In the table designer the head row of the columns (and of the constraints) stays in view again while scrolling, right below the designer's head with its actions – it scrolled away since the designer got its tabs. In a narrow window rows no longer show through to the right of the head.

## [3.56.0] - 2026-10-30

The LOB dialog edits text in the code editor.

### Added
- "Wrap lines" in the LOB dialog wraps long lines at the edge of the box – only the view, the value gets no line breaks. Text without line breaks starts wrapped; for other text the switch is kept for the next dialog.
- JSON and XML in a CLOB are colored, picked by the first character and switchable (Text, JSON, XML). "Indent" puts JSON one member per line; strings and numbers stay exactly as they are, invalid JSON shows the line and position of the error. On a read-only workspace it only changes the view. A result over the dialog's 10 MB is not shown; the dialog says so.

### Changed
- The LOB dialog shows the text of a CLOB in the code editor: a double click selects a word (it selected the whole text), Escape closes the dialog also from inside the text, find works with Ctrl+F, and Ctrl+Enter inserts a line below. With a change, Escape keeps the dialog open and says how to discard or keep it. New line breaks are saved as `\n`, as before; a text with `\r\n` keeps it.

## [3.55.0] - 2026-10-29

Fixes, structure, tests and docs after the full review of 3.54.0.

### Security
- "Open with the default program" and the other ways to open a source file of the code usage take a path from the build's debug information only below the repository root and never on a network share – a crafted `#line` made FerretSharp sign in to a foreign host just by checking whether the file exists. `//host/share` paths are refused like `\\host\share`.
- The release workflow no longer keeps its write token in the checkout while building and testing with code from NuGet packages.
- "Copy as Mermaid" keeps line breaks and `%%` of table names and values inside their label; a DDL script's and an INSERT script's header comment every line of a table or column name with a line break, as do the bind values of the change overview's "Copy as SQL".

### Changed
- "Disconnect all" of a group takes all its connections away at once and closes them side by side; one after the other, over a dropped VPN, the later ones stayed open and shown for seconds.
- Copying rows into another connection shows the write's time, "Cancel" and, after 5 s, "Disconnect session" for the target in the dialog – an insert waits without end for a key another session holds uncommitted.
- Copying marked cells with rows not loaded reads them in the background, with the rows and "Cancel" in the status bar; no commit or write runs in the workspace meanwhile.
- The highlighting of an audit table's changes stops its query when the grid reads anew, and switches itself off for the tab when one takes longer than 10 s once it has the session – waiting behind another statement does not count (an index on the base table's key in the audit table would help).
- One project build at a time: a second build of the same solution from another connection waits for the first.
- The right-click menus filter like every search box: accents do not count ("anderung" finds "Änderungen"), and a jump's table is found without its underscores. A group's heading stays exactly while one of its entries does.
- The table designer checks new and renamed constraint and index names against the other tables of the schema, not only its own – the index a new primary or unique key creates too; a table or view may still share an index's name. "Create index" checks its name against the other tables' indexes too. Before, the run stopped with ORA-02264 or ORA-00955 after its first steps.
- `ALTER DATABASE LINK` runs in the SQL editor again, like `ALTER PUBLIC DATABASE LINK`.
- An identity column `GENERATED ALWAYS` is written as such in DDL ("ALTER TABLE … ADD" for another connection), and the schema comparison tells it from `BY DEFAULT`, with a hint in the DDL proposal.
- A display columns file or audit template larger than 4 MB is not read, nor is a display columns file changed then.
- The node menus of the relationship and the record diagram work with ↑ ↓ like the other right-click menus.

### Fixed
- Closing the copy dialog while it reads stops the read (it went on, and checked against the target after the dialog was gone); the dialog finds the target's schema after the target reconnected.
- Automatic reconnecting no longer renders the whole window every 2 s while it waits for a busy session.
- A build that runs past its time limit shows why and what it wrote up to then instead of "exit code -1".
- Marked cells and pending values show their colour in rows of an audit table and in rows marked for deletion.
- The relationship and record diagrams no longer render while hidden.
- In the value list of an enum filter, ↑ ↓ scroll the highlighted entry into view and leave the search field's text cursor alone.
- Warning badges ("no index") and warning chips have enough contrast in the light theme.
- Dragging the width of the form beside the grid ends when the mouse capture is lost; a cell drag ends when its grid goes away.

### Internal
- `DiagramCanvas` and `DiagramZoomBar` for all diagrams, `ContextMenuHost` for the diagram menus, one background read loop, `KeyGroups`, `CancelOffThread`, `TableDesignerDraft` with `AuditDesignRules`; dead code removed.
- Tests for the write path's guards, the import limits, a session that cannot be locked again and "Disconnect all"; ten settings tests merged into two, polling instead of fixed waits, slow tests made quick.
- Rules `connections.md` and `code-usage.md`, a shorter `CLAUDE.md`, README with the functions since 3.46, neutral names in tests and ADR 0022.

## [3.54.0] - 2026-10-29

Connection groups are managed from their menus and by dragging, connections get their own keys, and a hanging session open is tried again.

### Added
- Settings › Audit tables › "Create audit tables" (on by default): switched off, FerretSharp keeps showing existing audit tables and bringing them up to date in the table designer, but never creates new ones – "Create audit…" above the columns disappears, and the audit box in the designer of a table without audit table or of a new table is locked. Where only the trigger is left and its audit table is missing, the line says creating is switched off instead of offering "Bring up to date".
- The value picker of an enum column in the filter bar has a search field: it finds members by name, C# member and value, and a typed value that is no member of the C# enum (`1`, where the grid shows it red) can be picked as it is, to filter for rows the model does not know. With "in" Enter picks and keeps the list open; Esc clears the search, then closes the list.
- "Usage" warns about columns the code filters by without an index: a condition of `Where`, `Any`, `First`, `Single`, `Count` … (also `FirstOrDefaultAsync` and the other async operators) is now told apart from other LINQ and shown as "filters". If application code filters by a column and no index starts with it, a note above the columns names it and its row is marked "no index": its queries may read the whole table (full table scan). The marks come from the code alone; only the execution plan tells for sure.
- Connection groups can be renamed in one step: "Rename group…" in the menu of a group changes every connection in it, and the group keeps its audit template, its work clone, its place and whether it is collapsed. A name another group has merges both after saying so; the target keeps its spelling and its audit template.
- Collapsed groups and their order are kept over a restart, the same in the connection switcher and on the connections page. On the connections page, drag a group head before or after another group, or drag a connection into another group (also "No group"); "Up" and "Down" in the menu of a group do the same by keyboard. Groups without a place follow alphabetically, "No group" stays last.
- The "⋯" menus of a connection and of a group are built like the cell menus: what the connection is at the top (kind, address, user, read-only, group, last used, connected), its actions as icons (connect or show, edit, duplicate, copy address, export, disconnect), the groups to move it to as chips (also a new group) and "Delete…". The group's menu renames it, adds a connection to it, exports it, moves it up or down, opens its audit template in the settings and disconnects all its open connections at once. A right-click on a connection or a group head opens the same menu, on the connections page and in the switcher. ↑ ↓ and Enter work in all "⋯" menus.
- A connection can have a shortcut: set it in the connection's dialog under "Shortcut". The key shows the connection from anywhere in FerretSharp, connecting it first if needed. It follows the rules of the other shortcuts and is listed under Settings › Shortcuts › Connections; a key an action or another connection has is taken from it after asking. The key of a deleted connection is dropped. There is no default key.

### Changed
- The code usage index is read again once from the solution's assemblies.

### Fixed
- Table designer: when reading the table's audit table and trigger failed (connection lost), the designer took it as "no audit table" – opened from the audit line, its script tried to create the existing audit table and failed with ORA-00955 after the table's own steps had run. The audit box is now locked with a hint and "Reload", the audit tab has a yellow dot and the designer warns that the script does not bring the audit up to date; while the audit is read there is no script yet. The same holds for a template that becomes readable while the designer is open.
- Opening a session no longer hangs for 20 s when the network swallows the first attempt (seen over VPN): when an attempt takes longer than 5 s, another one starts, with growing limits (5, 5, 8, 10 and 15 s), for the explorer and for each workspace; whichever opens first is used. The connect progress shows the attempt (“Opening the session (attempt 2 of 5)”). A refused login is never tried again. If no attempt opens, the message names the last network error.
- A new name, group or project path of an open connection applies at once – the group's audit template and work clone, the name in the status bar and dialogs. Before, they did only after connecting again. Kind, address, user, schema and read-only still need a new connection, which the dialog offers.
- Dragging on the connections page works with the mouse: dropping a group head before or after another group, or a connection into another group, did nothing (the line showed, but the order stayed). Releasing the button ended the drag before it reached the page. The same held for dragging a filter row into a filter group.
- The question about uncommitted changes names each workspace with its connection when they belong to several ("Team › Alpha › Workspace 1"), as when quitting or with "Disconnect all" of a group – before, every connection's first workspace was just "Workspace 1".

## [3.53.0] - 2026-10-27

Names beside foreign keys combine several columns, and the C# model travels as a file.

### Added
- Names beside foreign keys can be made of several columns: in the header menu of a column, "Add to the name" puts it after the table's display column (`4711 · Müller - Hans`), "Take out of the name" removes it again; the headers number the parts ("Name 1", "Name 2"). A display column that is a foreign key itself shows the name of the row it points to (`4711 · Deutschland - PetersPizza`), one level deep. The shared file keeps working for colleagues on older versions: they see the first column and cannot change a file with names of several columns.
- The C# model can be passed on as a file, for colleagues who cannot build the project (packages from a private feed, for example): the model page of a connection with a project saves the loaded model with "Export as file …" (`<Project>.ferretmodel.json`, with the Git branch and commit it came from). In the connection dialog the project field also takes such a model file: names, enums and relationships work as with the project, without a build and without running the project's code. The LINQ console, code usage and building need the project itself. A new export copied over the file loads by itself; the model page and the status bar say when it was exported and from where. Enum display names are in the exporter's language.

### Changed
- The cached C# models are read again once from their projects (the model now records the language of its enum display names).

### Fixed
- The tables on the model page ("Types, NULL and lengths", the entities, unused columns) wrap long entity, property, column and converter names instead of pushing the table out of its section; the effect of a mismatch keeps room to read.
- Long values wrap in the dialog of a concurrency conflict and in the bind values of the error dialog and the SQL preview instead of scrolling the dialog sideways.

## [3.52.0] - 2026-10-27

Audit tables read like their base table and show what each version changed.

### Added
- Audit tables read like their base table: the grid of an audit table has the base table's foreign keys – jumps, badges and the names beside the values – and shows its enum members and C# names; nothing points into the audit table. A jump "main row" leads from an audit row to the row of the base table.
- The grid of an audit table tints the values that changed against the version before of the same row, and tints the rows of an insert green and of a delete red. The version before counts even when the filter leaves it out, whatever the sort order. It needs two new lines in the audit template, which the built-in template has: `-- @version-order AUDIT_ID` and `-- @action AUDIT_TRANS insert=I update=U delete=D`. Settings › Audit tables › "Highlight changes in audit tables" switches it off (one query more per 500 rows).

## [3.51.0] - 2026-10-26

The table designer is laid out in tabs below a head with its actions that stays in view, and it renames constraints, gives a check a new condition and a foreign key another delete rule.

### Added
- Existing constraints can be renamed in the table designer; a primary or unique key takes its index of the same name along (can be unticked).

  ![The table designer’s Constraints tab: the primary key SYS_C008750 renamed to PK_ARTIKEL with “Rename index too” ticked, a foreign key set to ON DELETE SET NULL, and the head above with 4 statements, 2 warnings, Run, Open in SQL editor, Save and Close.](docs/images/changelog/3.51.0-designer-constraints.png)

- A check can get a new condition: the new check is added first and checks the rows, the old one goes only after it – rows that break the new condition leave the old check in place.
- A foreign key can get another delete rule (dropped and added again).
- "Edit" in the Constraints view opens the table designer at its constraints.

### Changed
- The table designer (Columns › Edit) is laid out in tabs – columns, constraints, audit, the C# of new columns and the script – below a head that stays in view while you scroll: what the DDL comes to (statements, warnings, problems; a click shows the script) and Run, Open in SQL editor, Save and Close. No more scrolling to the bottom to close it.
- Another type for a new column in the table designer drops a size or scale the type cannot take: a new column starts as VARCHAR2(50), and as a NUMBER the 50 used to stay as a precision Oracle refuses. A size or scale out of range is named with its field, value and allowed range – also a text length or FLOAT precision, which only Oracle refused before.
- A locked workspace shows as a bar across the table designer and the index draft, with "Unlock workspace …", instead of a small grey note above the buttons; Run carries a lock while it is locked.

## [3.50.2] - 2026-10-26

Cancelling the loading of a grid no longer ends in an error dialog, an update installs the newest release, and a start option tries cancelling over a VPN that loses the session. The table designer's audit box can start unticked.

### Fixed
- Cancelling the loading of a grid – "Cancel", a new sort order or filter, F5, closing the tab – no longer shows an "Unexpected error" dialog nor logs an unhandled exception on the UI thread. Cancelled work started outside an event handler is now dropped quietly, as it was meant to be.
- An update reported a while ago no longer installs a version that is outdated by then: "Download" checks once more and takes the newest release, with its notes in the dialog – or the one reported if GitHub cannot be reached. While an update is available, the checks while FerretSharp runs go on quietly, so the status bar names the newest version too. A failed "Check now" no longer drops the update reported before from the status bar.

### Added
- Start option `--disable-oob` to try cancelling over a VPN that loses the session on a cancel: breaks go to the server in band instead of as TCP urgent data, which some network paths drop – the cancel then waits for the server – or pass on as ordinary data, which ends the session. The log notes the option at the start, and a lost connection's history ends with "breaks in band" while it is on.
- Settings › Audit tables › "Bring audit up to date in the designer": off, the table designer starts with its audit box unticked also for a table that has an audit table, so a column change does not touch the audit table unless you tick it. On by default, as before; opened from the audit line above the columns, the box is ticked either way.

## [3.50.1] - 2026-10-26

The audit line says what bringing an audit table up to date would change.

### Changed
- An outdated audit line no longer just says "types or comments differ": it counts what "Bring up to date" changes while keeping every value – audit columns that grow, that become nullable, comments taken over – and "Details" lists each with its old and new type or its new comment.

## [3.50.0] - 2026-10-26

The record diagram loads several levels at once, the schema comparison no longer freezes the window and shows the group of each connection, and the audit line of an outdated audit table is one line with details to unfold – an audit column that counts bytes now takes the values it can hold, or grows.

### Added
- The record diagram loads more than one level: "Levels" (1–4) in its header sets how far opening, "Reset" and the "+n" handles go, and stays with the tab. A level is one step along a relationship in either direction – a customer's addresses, then their country. A path may turn from children to parents but never back down, so a country does not bring in every address of the country nor a customer all other orders. Each level reads once per relationship for all its rows, and the progress names the level, counted over both sides when opening; groups and the limit of 2 000 rows stay – a relationship too large for all rows of a level is still offered on each of them. Changing the levels of a diagram nothing was done in yet opens it again, keeping the one shown until the new one is read; otherwise they apply to the next handles. One relationship from the context menu still goes one level.

### Changed
- The audit line above the columns of a table whose audit table was not kept up stays one line: it counts the audit columns that cannot take every value and, beyond three, the missing columns, instead of a sentence with the same advice for each. "Details" unfolds a table of those columns – their type in the audit table, the type of the values and what fails – with the advice once below it, and the list of missing columns.
- The schema comparison shows the group of a connection: the list of a side reads "Kunde A › DEV" and is ordered like the connection switcher – by group (connections without one last), then kind and name –, and the column headers of the matrix and its export carry the group too, so two groups' connections of the same name stay apart. The list to choose the connection of an app's statements from does the same: the suggested connections first, then all others by group. With "Group before the connection name" off, all of them show the bare name as before.
- The connection switcher is wider (720 instead of 560 pixels), so the group in front of the name of an open or recent connection is cut less often.
- The "+n" handles of the relationship and record diagrams show chevrons pointing to where the tables or rows appear, in the colour of the relationships behind them – constraint, C# model or other, like the edges –, neutral if they mix kinds. Their tooltip counts the relationships per kind ("Relationships: Constraints 2 · C# model 1").

### Fixed
- An audit column that counts bytes no longer blocks bringing the audit up to date when it has four bytes per character of the table's column – `VARCHAR2(40)` takes every value of `VARCHAR2(10 CHAR)`, as an audit table sized for AL32UTF8 has it. A text audit column shorter than the table's values can be now grows when the audit is brought up to date – `VARCHAR2(30)` for `VARCHAR2(10 CHAR)` becomes `VARCHAR2(30 CHAR)`, keeping its values –; only where no length holds both is it reported as too short ("a longer value would make its DML fail") instead of "the trigger would make every DML on the table fail".
- The progress of the record diagram says "1 row so far" instead of "1 rows so far".
- The schema comparison no longer freezes the window. Its sessions were opened and read on the UI thread, where the driver's synchronous steps (the session settings after logging in) held the window for a round trip per connection – over a slow VPN a second or more –, and the matrix was computed there too; both now run in the background. Turning on "Only differences" or a kind filter no longer computes the matrix again. A large matrix shows its first 300 objects and adds 300 more per click, with the number of the others below.

## [3.49.0] - 2026-10-25

The menus of a cell and a column header are rebuilt – a bar of icons, a filter field to type into, the export as a table of formats, the values of a column as chips –, the column header menu says what the column is and adds it to another database, and all icons are redrawn from Lucide.

### Changed
- The right-click menu of a cell – in a table and in a query result – is rebuilt; it had grown to some 40 lines. The single actions are icons in a bar at the top, named in their tooltips: copy the value, copy it as C# value, open a LOB, pin the column, form or comparison, connected records, copy to another connection, link to the rows, link to the view. Typing goes straight into a filter field below and narrows actions, formats and foreign keys; ↑ ↓ move through the entries, Enter runs one, Esc clears the filter, then closes the menu. The export is a small table of formats – table, CSV, Excel, Excel with raw values, INSERT, C# objects, HasData – by copy, save the selected rows and save all rows of the filter, with a dash where there is no such combination. The values of the clicked column are chips beside it: lines, IN list, distinct. Foreign keys take one line each, with the key's value or the number of rows referencing; those without a value fold into "3 more are NULL" and a long list of tables referencing into its first eight and "… more" – a click opens them, the jumps over the clicked column always stay in sight. Editing rows and marked cells stay lines below the filter.

  ![The new cell menu: the cell at the top, a bar of icons, the filter field, “Delete row”, the export as a table of formats by copy, one row and all rows, the column’s values as chips, and the foreign keys on one line each with three NULL ones folded.](docs/images/changelog/3.49.0-cell-menu.png)

- The menu of a column header shows what the column is: NULL allowed or NOT NULL, primary key, the tables its foreign keys point to (relationships of the C# model too), its C# property with its type, and its comment. Below come Pin, Select, Display (the table's display column, outlined when it is one) and Name, which copies the column's name, then all values of the filter as chips (lines, IN list, distinct), and the tables its foreign keys point to, opened with a click. A query result's column header has Select, Name and the chips.

  ![The new menu of a column header: name and type, NULL allowed, the foreign key to MITARBEITER, the C# property and the comment, buttons for Pin, Select, Display and Name, chips for its values, ALTER TABLE … ADD with the other connections, and MITARBEITER to open.](docs/images/changelog/3.49.0-column-menu.png)

- All icons are redrawn from [Lucide](https://lucide.dev) – the shapes are clearer at their small size and come from one set. Comparing the selected rows has its own icon (two linked points) instead of the one of the schema comparison, which is now a sheet with a diff; the link to the view is a bookmark beside the chain of the link to the rows, and the row as a form a sheet with lines. Buttons and marks that were characters of the font – close, fold, "more", arrows, undo and redo, run, warnings, zoom and the handles and buttons of filter rows (✕ ▾ ⋯ ← → ↶ ↷ ▶ ⚠ ⠿ − +) – are icons of the same set; a stored procedure is now a square with a play sign, as "Run" keeps the plain one. Nothing is loaded from outside: the shapes are part of the app, under Lucide's ISC license.

### Added
- "distinct" copies the values of a column each once, one per line in the order they first come, without NULL – in the cell menu from the selected rows, in the column menu all values of the filter or the result (a table reads them with `SELECT DISTINCT`).
- The column header menu of a table adds the column to the same table on another database, like the "Columns" view: "Copy" gives its `ALTER TABLE … ADD`, a connection opens it in a SQL tab there. With whole columns selected (Ctrl+click on the headers) it takes all of them. The menu of the "Columns" view is built the same way and gets a filter field for the connections when there are more than eight.

## [3.48.0] - 2026-10-23

Query results and the columns and usage views can be sorted by their headers, columns can be added to the same table on another database, and "Usage" says when projects that are not built make "unused" uncertain – and builds them.

### Added
- The result of the SQL editor and the LINQ console can be sorted by a click on a column header, Shift+click adds a column, as in a table. Once every row is loaded – a result of up to 500 rows at once –, the rows are sorted in memory, without reading them again, in the order Oracle gives them (text by its characters, NULL last ascending); rows with the same value keep the query's own order. Before that the query is read again sorted by the column: in front of its own ORDER BY, which then breaks ties, and around the query when it limits its rows with `FETCH FIRST` or `OFFSET` – then only those rows are sorted. A query that limits its rows and has two columns of the same name can only be sorted once all its rows are loaded; the header says so. Copying all values of a column, marked cells and exporting all rows follow the order.
- The "Columns" and "Usage" views of a table sort their rows by a click on a header: ascending, descending, then back to the table's own order. Rows without a value (a column without property or comment) stay last; "Usage" sorts by the reads and writes in the application's code, then in tests.
- Columns of a table can be added to the same table on another database: pick rows in the "Columns" view (click, Ctrl+click, Shift+click) and right-click. "Copy as ALTER TABLE … ADD" copies one `ALTER TABLE … ADD` per column – type, default, identity or virtual expression, `NOT NULL` – and `COMMENT ON COLUMN` for their comments; a mandatory column without default carries the warning that it fails on a table with rows. Below, the other connections: one opens a SQL tab there with the script, connecting if need be, and nothing runs until you run it (with the confirmation of DDL as always). The script names the table as it is found there – same owner, same name in that connection's schema, or a synonym –, so Test and Prod may have different schema names; a connection that is not open yet gets the name in the schema it shows.
- "Usage" and the report of unused properties say when "unused" may be wrong: projects of the solution that can use the model (they reference the project with the entities, directly or through others) but are not built have no uses to read. "Build projects" beside the note runs `dotnet build` of the solution in the linked configuration and reads the new builds afterwards – also after a failed build, which shows its output. "Cancel" beside the running build stops `dotnet build` and reads what was built until then. Projects that cannot reach the entities (a tool, an installer) no longer count: not built, they cannot make "unused" wrong. Neither do test projects not built – "unused" leaves tests out anyway; they are known from the project file (`IsTestProject`, or a package of xUnit, NUnit, MSTest, TUnit or the test SDK). The "unused" mark says the same in its tooltip.

## [3.47.1] - 2026-10-23

Fixes for the connected-records diagram, and more in the log about a lost connection.

### Fixed
- Connected records: a tab opened or restored before the C# model was loaded showed no rows along the model's relationships on a side that had none without it (a header row without its positions, say), also after the model came – the expansion of that side was not remembered, and the tab was saved that way. It is now, and so is every step that has nothing to do when the tab is read again (a row deleted for now, a relationship not loaded yet), so it comes back with the row or the model.
- Connected records: "+3" on a row with several relationships on that side could crash the tab ("The given key … was not present in the dictionary") while the rows were read – the rows of the first relationship were drawn before they had a place in the diagram. They now appear when the read ends.

### Changed
- The log says more about a lost connection: how long the session had been idle, when it last cancelled a command on the server and how that command ended, and how many commands followed – to tell a network drop from a session a cancel left out of step. A look at a running statement that is cancelled when the statement ends is logged too, and so is a connection the keep-alive ping found lost. No statement text or values go into it.

## [3.47.0] - 2026-10-23

Rows can be copied into another connection together with everything that hangs on them, a table's relationships and a row's connected records show as diagrams, and the type and NOT NULL lines of the column headers can be switched off.

### Added
- Copy rows into another connection, with what hangs on them (cell menu › "Copy to another connection…"): the selected rows go into a workspace of another open connection – customer 4711 from Prod into Test, say –, together with every row they reference, up the whole chain (the order's customer, the clerk, the clerk's manager …), and the rows that reference them along the relationships you tick, up to three levels deep (by default the children one level down). Both are trees in the dialog: switch off a parent relationship whose rows the target has already (master data, say) – the check then looks them up there –, and after reading each strand shows how many rows it brought. Relationships of the C# model count like constraints. "Read rows" collects them and checks them against the target before anything is written: the tables of your schema go to the target connection's schema, columns are matched by name, columns the target lacks or types that differ are named (values of another type are converted as if typed into the grid; one that does not convert stops the copy), an identity `GENERATED ALWAYS` key or a `NOT NULL` column only the target has stops the copy, and triggers that will fire are mentioned. Rows the target has already are skipped – or, per table, updated or the copy aborted; one whose other columns differ there is named, since it may be another record under the same ID, and a new row that a unique key of the target holds under another ID stops the copy before anything is written. The copy is one action in the target workspace's transaction, parents before children (an employee's manager first), inserted 500 rows at a time in one round trip: ↶ takes it back as a whole, and nothing is committed until you commit. A locked Prod workspace has to be unlocked first; Prod as the source is fine, it is only read. At most 10,000 rows.
- A table tab has a new view, "Relations": the table in the middle, the tables it references to the left, those that reference it to the right, as a diagram – nothing is read from the database for it. Lines are colored by kind (constraint, C# model) and dashed without a constraint; hovering a table brings out its relationships, a line's tooltip names its columns. "+3" on either side of a table shows its hidden neighbors there, a click on the name opens the table, the right-click menu puts it in the middle. "Levels" shows one or two levels, more than 12 new tables on one side become one node until you show them, and a kind of relationship can be switched off. Zoom with − and +; "Copy as Mermaid" gives an `erDiagram` for documentation and tickets. What you expanded stays when you reload (F5) or the C# model arrives.
- Connected records as a diagram (cell menu › "Show connected records"): a new tab shows the selected rows with the rows they reference to the left and those that reference them to the right – order 4711 with its customer and clerk, its positions and invoices –, each row with its table (or entity) name, its key and the value of the display column. "+3" on either side of a row loads the rows along its relationships there, the right-click menu follows one relationship at a time; more than 12 new rows along one relationship become one node ("POSITION ×200") until you show them, and a relationship that leads to more than 2,000 rows is not read but offered as a filtered tab. A click on the name opens the row's table filtered on it. Click rows to mark them and copy them – rows of one table – to another connection with what hangs on them. The tab is read in its workspace's session (uncommitted rows included), "Copy as Mermaid" gives a flowchart with the values shown, and the tab is saved with the workspace: the start rows and what you expanded come back after a restart, read again.
- The preview of "Copy to another connection…" can be shown as a diagram too: the tables in the order the rows go in, each with its rows, new and existing ones and the conflict mode, the border in the color of the worst finding of the check.
- Settings › Data view: the Oracle type and `NOT NULL` in the column headers can each be switched off – in the grid of a table and in the result of a query. With both off the header loses that line and gets lower; what it hides shows in the header's tooltip.
- "SQL" in the filter bar can show `SELECT t.*` with the filter and the sorting only (Settings › Data view › SQL of a filter) instead of the grid's own statement with ROWID, each column, LOB previews and the first page – shorter to read and to go on with in the SQL editor. A table without primary key still ends the order with `t.ROWID`, so the SQL editor reads every row exactly once when it pages. The grid's statement stays the default.

## [3.46.0] - 2026-10-22

Cells and whole columns can be marked and copied in the grid, one value set for many cells at once (with Del for NULL and Ctrl+D to fill down), and a lost connection can be reconnected automatically.

### Added
- Reconnect automatically (Settings › Connection, off by default): a lost connection is connected again by itself and its workspaces are restored where you are – FerretSharp neither switches to it nor jumps to the explorer, and one in the background is reconnected too. While the network or the database is away (the VPN after sleep, a restarting instance), it tries again after 5, 15 and 30 seconds, then every minute, for up to 10 minutes after the loss: the connection shows "Connection lost" with the time to the next attempt, "Try now" and "Stop trying", the switcher marks it "reconnecting". It only does so when no workspace of the connection had uncommitted changes – when some were lost, the banner says so and waits for "Reconnect" as before –, waits for a running write or export to end first, and never tries again after a refused login (another wrong password could lock the account). Workspaces unlocked for writing are read-only again; the notice after reconnecting names them.
- After the computer wakes from sleep, idle connections are checked after a few seconds instead of up to two minutes later, so a connection that died meanwhile shows up (or is reconnected) before the next click.
- Select cells and whole columns in the grid, like in Excel – AG Grid has this only in its paid edition. Dragging from one cell into another selects the cells between (beyond the edge the grid scrolls on, the faster the farther out), Shift+← → selects from the focused cell, then Shift+↑ ↓ and Shift+Page↑/↓ extend it, as does Shift+click; a click still selects the row, Esc clears. Ctrl+click on a column header selects the whole column instead of sorting, Ctrl+Shift+click the columns up to it, and the header menu has "Select column" (tables and SQL editor). Ctrl+C copies the cells tab-separated as shown, pending changes included; the cell menu offers them also as a table with headers and – for one column – as an IN list. Rows of a range that were never loaded are read first; selected columns mean all rows and are read again in the background like "Copy values" – up to 100,000 cells. The footer shows "3 × 4 cells selected" or "2 columns selected · all rows".
- Pasting into an "in list" filter value turns lines (a column copied from the grid or Excel) or an SQL IN list (`'A', 'B'`, as "Copy as IN list" gives it) into the list's values. Before, the IN list became one value in quotes and found nothing, and lines ran together.
- Copying all values of a column says when the tab has pending changes in it that the database does not have yet. A SQL result whose rows are all loaded gives its values without running the query again.
- One value for many cells at once (“bulk update”): type it into one of the marked cells – or into a cell of several selected rows – and press Ctrl+Enter, and it goes into all of them (with selected rows into that column). Del sets marked cells to NULL, Ctrl+D fills them down with the top row’s values, like in Excel; the cell menu has the same as “Set value…”, “Set to NULL” and “Fill down”. Each column checks the value once – one that does not fit sets nothing –, columns that cannot take it (primary key, NOT NULL for NULL, LOBs) and rows marked for deletion are left out and named in the status bar. It all stays pending until you write it, and Ctrl+Z takes it back in one step. Whole marked columns only once all their rows are loaded; at most 10,000 rows at a time.

### Fixed
- Ctrl+Enter in a cell editor applied the filters: the grid reloaded and the typed value was lost. It now takes the value like Enter (or sets it for the marked cells).
- Deleting several rows with Del, or deleting or reverting them from the cell menu, is one step for Ctrl+Z instead of one per row.
- A table whose rows take a while to load says so: after a moment the grid shows "Loading rows" with a clock and "Cancel" (and, like a running statement, what the session waits for and "Disconnect session…" if a cancel goes unanswered); the footer says "Loading …" instead of "≥ 0 rows". Before, the grid stayed empty until the rows came – after removing a filter or opening a big table sometimes for minutes – and nothing could stop the query.
- A new query (filter, sort, F5) cancels the rows of the previous one still loading instead of waiting behind it, and closing the tab stops its query.
- A drag with the mouse that leaves the window ends where the button is released, also outside: the window did not hold the mouse, so it never learned of the release out there.
- A double click in the SQL editor, the LINQ console and PL/SQL source selects the word again (e.g. a name inside quotes) instead of the whole line; a triple click still selects the line.
- Enum and bool cells of a C# model can be typed into: the value picks its member (`0` for "New (0)", `1` `0` for 10), the start of the name does too (`Ne`); the same letter again goes to the next member with it. The key that starts editing counts – before, it only opened the list and was lost, and the list searched its labels only, so numbers found nothing.
- Flags cells can be typed into too: digits set the value itself (`5` ticks the flags 1 and 4; bits no flag stands for get a ticked box of their own, as when the value comes from the database, and stay when another flag is ticked), letters go to the flag whose name starts with them, Space ticks as before.
- The enum lists of the form (Alt+Enter) take typing the same way (`0`, `1` `0`, `Ne`; numbers by value, so `01` finds 1): a typed pick is kept like typed text – Enter, leaving the list, saving or another row take it, Esc drops it.
- Characters typed with AltGr (`@ € \ { } [ ] ~ |` on a German keyboard) start editing a cell like any other key and land in it: before, AltGr+Q opened the cell with `q` instead of `@` (the window passes AltGr on as the plain key), and in other cases only a double click, Enter or F2 started editing.

## [3.45.0] - 2026-10-21

Fixes, structure and tests from the third review of the whole code (R7).

### Security
- "Open with the default program" (usage in the code) opens source files only: a path from a PDB pointing at a `.bat`, `.lnk` or `.url` would have been run, and a path leading out of the repository is no longer followed.
- Importing connections never replaces the TNS_ADMIN folder of an overwritten TNS connection – also when it had none of its own (the environment's): a `tnsnames.ora` from the imported file could have sent the saved password to another listener.
- A Git working copy whose `.git` file points to a folder on a foreign share is no longer followed – FerretSharp read on that share every few seconds.
- `DROP TABLESPACE … INCLUDING CONTENTS`, `DROP CLUSTER … INCLUDING TABLES` and `DROP PLUGGABLE DATABASE … INCLUDING DATAFILES` are refused like `TRUNCATE` (they delete past the recycle bin), `ALTER DATABASE` and `ALTER PLUGGABLE DATABASE` like `ALTER SYSTEM`.
- Leaving a Prod workspace with "Commit" commits only what had been written when the question was asked: a statement finishing in between is no longer committed unseen.

### Fixed
- A write from the SQL editor or the LINQ console that hangs on a silent network (VPN) can be given up like a hanging grid write: the status bar and the dialog when leaving offer "Disconnect session…". Before, commit and rollback were refused and FerretSharp could not be closed until the network gave up.
- While an export of all rows (or a copy of all values of a column) reads in a workspace, writing, committing, undo and statements there are refused with the export's name – instead of waiting, looking stuck after five seconds and offering to disconnect, which cancelled the export and rolled the transaction back.
- Closing FerretSharp or restarting into an update asks before it cancels running exports, and leaves no temporary file behind.
- The cell menu of a table closes when the rows reload (a script of the workspace, undo): "Delete rows" and "Revert" could hit other rows.
- The form of a result: Ctrl+F searches its fields instead of opening the editor's search. A form over a result or filter without rows says so instead of loading for ever (also the table's form).
- Usage in the code: a solution chosen while the index builds is read afterwards – the view no longer lists one solution with the uses of the other.
- "Actual plan" of a whole result counts the rows without fetching their LOBs over the network.
- Table designer and schema comparison: changing `CHAR` to `VARCHAR2` warns that the values keep their trailing blanks (a comparison with the trimmed text no longer finds them); a shorter `CHAR` names the padding too.
- "Copy column as IN list" leaves out the blanks of `CHAR` values, so the list also finds them in a `VARCHAR2` column. Read with `SELECT DISTINCT`, the status bar no longer counts the tab's rows as its total. Copying stops at 20 million characters with a message, not only at 100,000 values.
- Every export (INSERT script, CSV, Excel, clipboard) says when fractions of `TIMESTAMP(8)`/`TIMESTAMP(9)` are cut to 100 ns; before, only the IN list did.
- A failed save of a workspace is tried again after 30 seconds instead of waiting for the next change. A row count finishing just before the footer was reset no longer brings the old number back.
- Choosing a work clone or a solution while the file is locked (backup, sync) keeps the choice and says it was not saved, instead of an "unexpected error". Finding the Git root of a clone on a share no longer freezes the window.
- Setting the clipboard no longer freezes the window for seconds while another program holds it; looking for the Visual Studio instance with the solution gives each instance two seconds.
- Builds of the C# project run without build servers: a compiler server started by FerretSharp ended with it, in the middle of other builds.
- Quick open and command palette keep the focus like a dialog: Tab no longer leaves the box and Enter no longer works on the button behind it. The same holds in dialogs whose last field is a search box.
- Settings › Shortcuts lists Shift+PageUp/PageDown of the row selection, and warns when a shortcut would take the grid's jumps to the first or last row or its Ctrl+A.
- Small ones: "Shadow" and the entity tooltip of a tab are translated, the usage view no longer renders while hidden.

### Changed
- The model and code usage caches live in `%LOCALAPPDATA%\FerretSharp\cache` instead of the roaming profile (the former folder is removed at start); the code usage cache is written compact, keeps the three most recently used builds of an assembly, and two solutions on one build no longer overwrite each other.
- The explorer's table and PL/SQL filters find what the quick open finds: underscores may be left out (`lieferort` finds `LIEFER_ORT`), and the C# entity name counts. The list keeps its order.
- Connecting reads the primary and foreign keys of all schemas in one round trip each, not two per schema.
- Under the hood: one form frame for tables and results, one snapshot retry for both readers, one background run for all rows and all values, sorted folders for exports and search, tests mirror the source folders, and new tests for the keyboard selection (JavaScript, run by `dotnet test`), the link queue, the error copy, the retry rule and a tripwire for SQL text outside the query and Oracle layers. Details: `docs/work-packages/r7-review-3.44.md`.

## [3.44.0] - 2026-10-21

Form and row comparison for SQL and LINQ results, copying the values of a column, a grid selection that follows the keyboard like the Windows Explorer, and views as an explorer section of their own.

### Added
- Form and row comparison for query results (WP-56): the result of the SQL editor and the LINQ console has the form beside it, as tables have – Alt+Enter, "As form" in the context menu or the "Form" switch in the result's footer. It shows every column of the focused row one below the other, read-only, with ▲ ▼ (Alt+↑/↓), the field search and "Hide empty". Columns traced back to their tables carry the C# names, enum members and FK links of the table grid, and the rows referencing the shown one are listed below with their counts. With several rows selected, Alt+Enter or "Compare selected" shows them side by side, deviating values marked; a row's heading opens it in the form. Whether the form is open, its width and "Hide empty" are saved with the tab.
- Table and result grids: the selection follows the focus like in the Windows Explorer. ↑ ↓, PageUp/PageDown and Ctrl+↑/↓ select just the row they move to (a selection made with Ctrl+click goes), Shift+↑ ↓ and Shift+PageUp/PageDown select from the row clicked last to the focused one and shrink again on the way back. Moving into a new row at the top clears the selection, and the form's ▲ ▼ and the jump from the change overview select the row too. Del, Ctrl+C and Alt+Enter now act on what you see, no longer on rows clicked earlier. Clicks select as before.
- Table and result grids: Ctrl+A selects all rows (before, it did nothing). Shift+Home/End and Ctrl+Shift+↑/↓ select from that row up to the first or last row, and Space selects or deselects the focused row. Rows that only load as you scroll on are selected too after Ctrl+A or a selection up to the last row, until you click, press Space, sort or filter. Esc clears the selection. Inside a cell editor Ctrl+A, Space and Esc stay the editor's.
- Table and result footers show how many rows are selected, from two on ("500 selected"). After Ctrl+A or a selection up to the last row while not every row is loaded, it says "(loaded rows)": deleting, copying and saving take only those, "All rows" in the context menu takes every one.
- Copy the values of a column (WP-57): "Copy column X" in the cell menu of tables, SQL results and the LINQ console copies the column's values from the selected rows, one per line, as shown (enum members, pending changes) – NULL as an empty line. "Copy column X as IN list" gives Oracle literals for an IN list instead (`'A', 'B'`, dates as `TO_DATE(…)`): the database values, each once, without NULL, with a note from 1,000 values on (ORA-01795). The column header menu of a table copies all values of the column under the tab's filter and sort order, the header menu of a SQL editor result runs the query again: read in the background with the rows and a cancel button in the status bar, copied when done – also when you have switched to Excel meanwhile. More than 100,000 values copy nothing; for that many, save all rows as CSV or Excel. A shortcut for the cell menu entry can be set in Settings › Shortcuts ("Copy the column's values", no default key). Not for LOB and LONG columns.
- Explorer: views and materialized views can have a section of their own, "Tables | Views | PL/SQL" (Settings › Appearance › "Views as a section of their own", off by default). The Views section counts invalid views like PL/SQL does. The name search still filters the section shown and names the hits in each other section ("2 hits in views", a click switches).
- "Usage" view, "Columns" sub-tab: a filter "All · Read · Write" beside the sub-tabs, and the uses column split into "R" (reads, LINQ included) and "W" (writes), each with those in tests in brackets. With "Read" or "Write" only columns with such a use are listed, and only those uses when expanded; mapping code is neither and shows under "All" only. The filter stays while the tab is open.

### Changed
- Code usage: the property an `ExecuteUpdate` sets (`s.SetProperty(c => c.Email, …)`, EF Core 7–9) counts as a write, no longer as a LINQ read; the value expression still reads. The index reads every assembly once more after the update (new cache format).
- The log tells more when FerretSharp seems to stop after sleep: when opening a session ended and after how long (measured apart from the UI thread), and who closed the main window (the user, the app, after the question about uncommitted changes) or that Windows ended the session.

### Fixed
- Tab bar: with many tabs open, the ones beyond the right edge could only be reached with Shift+mouse wheel, as the bar hid its scrollbar. The mouse wheel now scrolls the bar sideways, a tab that becomes active (opened, FK jump, shortcut) is scrolled into view next to the pinned tabs, and a thin scrollbar under the tabs shows while the mouse is over the bar.
- Table grid: pressing Del on a new row also marked the loaded row selected last for deletion (usually the one clicked before adding new rows), because new rows at the top are never selected themselves. Del on a new row now removes only that row; with the focus on loaded rows it marks the selected ones as before.
- "Usage" view: a foreign key column used only through its navigation (`order.Customer`, `customer.Orders`) listed only its mapping code, although it was not marked unused. The column now lists the uses of its navigations too, marked "via navigation Order.Customer", and counts them; a shadow foreign key shows them as well. The "Queries" sub-tab lists the navigations that load the table's rows ("Through navigations", counted in the header). Dropping such a column in the designer names the navigations: the build does not break over them, their queries fail at run time.

## [3.43.0] - 2026-10-20

Usage in the code: where the C# solution reads, writes and queries each column, with a jump into Visual Studio, and a work clone per connection group.

### Added
- Usage in the code (WP-40): a table tab of a connection with a linked C# project has a "Usage" view. It has two sub-tabs: "Columns" lists, per column, the methods of the solution that read or write its property or use it in LINQ, and "Queries" where code queries the table (`Set<T>()`, the DbSet property) – with file and line, and the number of unused columns and of queries in the tab headers – read from the compiled code and its PDBs, so build first. Uses through a base class or an interface count, mapping code (`IEntityTypeConfiguration`, `OnModelCreating`) and test projects are shown apart. A click opens the place in Visual Studio – in the instance that has the solution open, at the line –, in VS Code or in the Windows default program (Settings › C# model › "Open code in"); the menu copies path, path:line or the name. Accesses by string, reflection and raw SQL are not found.
- Unused properties: the columns view marks mapped properties no code uses outside tests and mapping code, the model page lists them all ("Unused in the code"). Keys and shadow properties are never marked; a foreign key also counts as used through its navigations.
- The table designer warns before dropping or renaming a column the code uses, with the first places, also in the confirmation.
- Work clone: the clone you develop in, per connection group, chosen in the status bar ("⎇ folder (branch)") or with "Switch work clone" in the command palette (no default key). Uses open there, at the same path as in the connection's linked clone, and the status bar says when a clone does not contain the connection's project. Several solutions containing the linked project: the "Usage" view lets you choose, per connection.

## [3.42.0] - 2026-10-19

Quick open and command palette, export of all rows of a filter in the background, and jumps through base tables.

### Added
- Jumps through base tables: when a table extends another one over the same primary key (table per type, e.g. `PKW` extends `FAHRZEUG` over `FAHRZEUG_ID`), what references the base table now shows for the extension's rows as well – in the cell menu, the menu of a query result and the form, as a group of its own ("Referenced via FAHRZEUG"), with counts and the jump as usual. The other extension tables of the same base are left out. Relationships of the C# model count too. Connecting reads the primary keys of all tables for it (one more query per schema).
- Quick open and command palette (WP-38): one box at the top of the window, opened with the magnifier in the top bar or a shortcut of your choice (Settings › Shortcuts: “Go to table, view or PL/SQL” and “Command palette”, no default key). Type a name to find tables, views and PL/SQL of the shown connection – also by C# entity name, when C# names are shown – and press Enter to open it; the typed words are marked in the hits, and an empty box lists the open tabs. Type “>” first to search the actions with their shortcuts; actions that would do nothing right now are greyed out with the reason (no tab open, the workspace is read-only …). A shortcut and its entry in the palette follow the same rule.

  ![Quick open: typing “kunde” finds the table KUNDEN with its entity name Kunde, the view V_KUNDEN_AUFTRAEGE and the function KUNDE_UMSATZ, the typed word marked.](docs/images/changelog/3.42.0-quick-open.png)

  ![Command palette: the actions with their shortcuts, those that would do nothing right now greyed out with the reason.](docs/images/changelog/3.42.0-command-palette.png)

- Export all rows of a filter (WP-54): the cell menu of a table has "All rows of the filter" with CSV and Excel – not only the selected rows the grid has loaded, but every row that the filters and sort order of the tab return. The SQL editor offers the same for all rows of a result ("All rows of the result"; the query runs again). The rows are read again in the workspace's session, block by block: written changes are included, pending ones are not, and the workspace waits until the export ends. In Excel files, the names beside foreign keys (display columns) are looked up for every row. LOBs are exported as before, as a preview with a warning.

### Changed
- Saving rows as a file asks where first and then writes the file in the background (review 3.40.0, A13): the status bar shows the file with the rows written so far and a "Cancel" button, also while another tab or connection is shown. A cancelled or failed export leaves no half-written file, and a file chosen to be replaced stays as it was. Before, the file was built in the window's thread before the dialog opened, without a way to cancel.
- Excel export: the column widths come from the first 1,000 rows.
- Connecting reads the foreign keys of a schema in far fewer round trips (larger fetch size): noticeable over a slow VPN with many relationships.

### Fixed
- Connection dialog: with a linked C# project, "Test" showed neither the spinner nor "Cancel test" while the connection was tested, and a second click started a second test that ended in an error in the log (`NullReferenceException`, since 3.40.1). The spinner now shows at once, and only one test runs at a time. "Save" is disabled as soon as it is clicked, also while the project is checked.

## [3.41.0] - 2026-10-17

Structure after the review of the whole code (R6b): sorted folders, shared building blocks, stronger tests – no new features.

### Changed
- The open changes count the other workspaces' writes as such ("0 pending · 1 action open") – the number counts write actions, not rows.
- Excel export: infinity is written as in the CSV export.
- The installation is smaller: the model host no longer brings the language files of 13 cultures the app never shows.
- Under the hood: the UI's components and state and parts of the core are sorted into folders by area, the settings page is built from sections, menus, the export entries of the cell and result menus and grid editing are shared building blocks, and the tests check more against Oracle (filter groups through EF Core, progress of running statements). Details: `docs/work-packages/r6b-review-3.40.md`.

## [3.40.1] - 2026-10-17

Fixes from a second review of the whole code (R6a).

### Security
- Commit and rollback wait for a running statement of the workspace: an UPDATE of the SQL editor waiting for a lock was committed unseen together with a confirmed Prod commit (or taken back unseen by a rollback). Commit and Rollback are disabled meanwhile and say why; a statement started while a commit runs is refused.
- A connection imported from a file can no longer redirect the login: a host, service name or SID with `(`, `)` or `=` added an address of its own to the connect descriptor, and Oracle could fail over to it with the saved password. Such values are refused when saving and importing, and for connections saved before when connecting.
- The error dialog hides the bind values of a Prod statement also while another connection is shown, and neither shows nor copies passwords (`IDENTIFIED BY …`). On Prod the log also leaves out the text literals of a statement; the SQL history keeps them.
- `DROP TABLE … PURGE` and `DROP USER … CASCADE` are refused like `TRUNCATE`; a plain `DROP TABLE` stays possible (the recycle bin keeps it).
- Model host, LINQ console and builds end with FerretSharp, also after a crash.
- The app page has a content security policy, and the release workflow runs one release at a time with its actions pinned.

### Fixed
- A write or commit that hangs on a silent network (VPN) can be given up: after a few seconds the status bar offers "Disconnect session…", and the dialog before disconnecting or closing offers it too – its Cancel and Escape always work now.
- "Cancel" of a running statement and "Disconnect session" no longer freeze the window when the network does not answer; the keep-alive goes on with the other connections when one of them hangs.
- A connection lost while committing says that the outcome is unknown, instead of showing the changes as not written: check before writing them again.
- A tab on a table of another schema (opened by a foreign key jump) stayed open after DDL or "Reload schema" and is restored at the next start; a tab with changes is never closed by a schema refresh.
- Changing a column from `TIMESTAMP` to `DATE` (which cuts the fractional seconds) or from `VARCHAR2` to `CHAR` (which pads the values) warns in the table designer and the schema comparison.
- Running statements: only real lock waits are shown as locks (not log file sync or buffer waits), the progress bar belongs to the running statement, and the lock conflict dialog no longer names the waiting workspace itself.
- The SQL editor fetches only the preview of LOB columns – pages of results with large CLOBs load much faster, also further down.
- A table over a database link (`kunden@prod`) no longer offers foreign key jumps to this database's rows.
- Links: a link cut off on the way (a mail in plain text, a ticket field) is reported as incomplete instead of opening other rows; a new link waits until the open one is answered.
- The connection dialog checks typed paths in the background – typing a path on a share no longer stutters at every key.
- "Open in SQL editor" for a connection that is not connected no longer opens hours later after a cancelled password or a failed connect.
- Dialogs keep the focus: Tab no longer reaches the buttons behind them. The workspace menus stay inside the window and close with Escape.
- Smaller ones: "contains" on an NCLOB column finds characters outside the database character set, one rule for pasted paths in quotes, the preset tooltip shows C# enum names like the tab header, `UPDATE`, `INSERT` and `ALTER` are highlighted in the change overview, a saved comparison never replaces the others after a read that failed, errors in the editor's completion and in result pages are reported instead of lost, and a link pipe taken by another user no longer fills the log.

## [3.40.0] - 2026-10-17

Save rows as an Excel file.

### Added
- Save as Excel file: the cell menu of table grids and of results in the SQL editor and the LINQ console saves the selected rows as an `.xlsx` file. Numbers, dates and true/false go in as real Excel values (no more decimal comma guessing as with CSV), text stays text (a value starting with `=` is not run as a formula), and NULL is an empty cell. The header row is bold and frozen, has a filter, and columns are as wide as their content. Labels and values are as in the grid: C# names, enum members, and the names of display columns in a column next to the foreign key. If the grid shows any of these, a second entry "(database names, raw values)" saves the columns as the database has them. Values Excel would change are saved as text: numbers with more than 15 significant digits, timestamps finer than milliseconds, dates before 1 March 1900, and values with a time zone. Texts longer than an Excel cell holds (32,767 characters) are shortened, with a warning.

## [3.39.0] - 2026-10-17

See what a running statement waits for.

### Added
- Running statements say what they wait for. After three seconds, the run panel of the SQL editor, the LINQ console and the table designer shows when the statement waits for a lock: on which table and held by whom – "your workspace “Bug 3711”" with a button to go there and commit or roll back, or another session with user, machine and program. Long operations Oracle reports (full table scans, hash joins, sorts) show as a progress bar with Oracle's estimate of the time left. This needs read access to `V$SESSION` and `V$SESSION_LONGOPS` (`SELECT_CATALOG_ROLE` or grants). Without it, a writing statement names the other workspaces with uncommitted changes instead.
- Lock conflict dialog: a session of one of your own workspaces is named as such, also in another open connection.

## [3.38.0] - 2026-10-17

An audit template for each connection group and connection.

### Added
- Audit tables: each connection group can have its own audit template (Settings › Audit tables), and a single connection its own (connection dialog). The connection's template goes first, then its group's, then the one for all connections, then the built-in one. A template file that is missing or broken is reported, not passed over. A group no connection has any more keeps its entry until you remove it. The tooltip of the audit line names the template that applies.

### Changed
- Filter bar: "+ Group" sits next to "Presets" instead of in a line of its own below the filter rows. The area to drop a row out of its group shows only while you drag one. In a narrow window the buttons move to a line of their own instead of covering a group.

### Fixed
- Table designer: an audit column of another template no longer blocks bringing the audit table up to date. An `AUDIT_TIME` of type `TIMESTAMP WITH TIME ZONE` against `DATE` in the template is a warning now (the audit table probably comes from another template), and date and time columns that take the values only with a loss of fractions or time zone are a warning too. Messages say whether the type comes from the template or the table – before, they always said "of the table".

## [3.37.0] - 2026-10-16

Combine filter rows with OR and NOT.

### Added
- Filter groups: combine filter rows with OR or NOT. "+ Group" in the filter bar adds an OR group (at least one row applies) or a NOT group (none applies); groups combine with each other and the other rows by AND. Move a row into a group or out of it from its "⋯" menu or by dragging its grip; the ✕ of a group ends it and keeps its rows. NOT treats NULL as C# does: `!(x.Kbez == "NA")` keeps the rows where KBEZ is NULL, and so does the grid. The SQL preview, the LINQ export, presets, links and the tab title carry the groups; a link with groups needs FerretSharp 3.37.0 or newer to open.

### Fixed
- Explorer: the "+" (new table) and the reload button sit at the same height – the "+" is an icon now, and icons in icon buttons no longer ride up on the text baseline.

## [3.36.0] - 2026-10-15

Jump along foreign keys from the results of the SQL editor and the LINQ console.

### Added
- SQL editor and LINQ console: the result knows where its columns come from ([#14](https://github.com/JuliusFo/FerretSharp/issues/14)). Right-click a row to jump along foreign keys as in a table – "Points to" from FK columns, "Referenced by" when the table's key is in the result, from several selected rows too, relationships of the C# model included. Columns read from a table show its C# name and type, enum members by name and the FK badge; the header tooltip names the table column. Works with the quoted aliases EF Core writes (`"a"`, `"k"`) and through synonyms. Columns from expressions, `WITH`, `UNION` and inline views have no origin and stay as they are.

### Fixed
- SQL editor completion: when a private and a public synonym share a name but lead to different objects, the columns of the private one are offered – the one Oracle uses – instead of whichever came first alphabetically.

## [3.35.4] - 2026-10-15

Open a link on the connection you choose.

### Added
- Links: choose the connection a link opens on. When none of your connections fits a link – a colleague's connection under another name and address – the dialog lists your connections to pick from, with a search and suggestions first (connections that fit, then those reading the link's schema). When one fits, "Change…" opens it elsewhere, e.g. in another environment of the same application. Nothing is picked for you, and the dialog says when a link opens on another connection than the one it points at.

## [3.35.3] - 2026-10-15

A steadier table designer: the right CHAR box, a header that stays, room for comments.

### Fixed
- Table designer: the CHAR box of a column whose type has no length semantics (NUMBER, DATE …) showed the choice of a text column, ticked and greyed out. It is now clear for such types and ticked for NVARCHAR2/NCHAR, which always count characters; switching back to VARCHAR2 or CHAR brings the choice back.
- The header of the column list stays in sight while you scroll through a table with many columns – in the Columns view and in the designer, and also in the lists of constraints and indexes.
- Comments get more room: the column list and the designer use up to 1600 px instead of 1100 px, a comment column is at least 280 px wide, and in the designer the comment field takes the room the other fields leave.

## [3.35.2] - 2026-10-15

See at a glance which group a connection belongs to.

### Added
- A connection's group in front of its name (`Kunde A › DEV`) wherever the group heading is not in sight: the connection switcher button, its "Open" and "Recent" rows, the status bar, the password prompt, the confirmations before running on production, DDL, unlocking and redo, the link dialog and the app statements page. Helps when several groups have a DEV, TEST or PROD. A long group is cut, the name stays readable. On by default; Settings › Appearance › "Group before the connection name" turns it off. Typing the name to unlock production stays the bare name.

## [3.35.1] - 2026-10-15

Links you can click in Teams and Azure DevOps.

### Changed
- Links (WP-37) are copied as https addresses, so Teams, Azure DevOps and other chats and tickets make them clickable: `https://juliusfo.github.io/FerretSharp/open/#…` opens a small page that hands the link to FerretSharp, which still asks before it opens anything. Everything after `#` stays in your browser – it is never sent to a server. `ferretsharp://` links keep working.

## [3.35.0] - 2026-10-15

Filter presets and links: name the filters you use again and again, and send a table view to a colleague as a link.

### Added
- Filter presets (WP-37): save the filter rows of a table, and optionally its sort order, under a name such as "Open orders" and apply them again from "Presets ▾" in the filter bar. A preset belongs to the table name, so it works on every connection (Test and Prod have the same schema). A click replaces the filter rows, "+" adds the preset's rows to the current ones; presets can be renamed and deleted. Rows on columns a table does not have come disabled, with a note. The button names the preset applied last and says "changed" once the filter rows or its sort order differ from it; its menu then offers to go back to the preset or to save the current rows into it.
- Links to a table view (WP-37): "Copy link" in the tab menu, and in the grid menu for the view or the selected rows, puts a `ferretsharp://` link on the clipboard – table, filters, sort order and view, never SQL. A click on such a link, from a colleague or in a ticket, opens the table in a new tab of the connection's last active workspace, after asking: FerretSharp shows what the link opens and on which connection, connects first if needed, and lets you choose when several connections fit – and warns when a connection was found by name only while the link points at another address. Filters and a sort order on columns the table does not have (another version of the schema) come disabled or are left out, as with presets. A link to selected rows filters on their primary key. On production, copying a link with filter values says which values it contains. Installing FerretSharp registers `ferretsharp://` for your Windows user, and so does this update unless another copy of FerretSharp is registered; a portable copy or your own build does so in Settings › Connection › "Links (ferretsharp://)". Links are never written to the log.

## [3.34.1] - 2026-10-14

Up-to-date libraries: the data grid moves to AG Grid 36.

### Changed
- The data grid uses AG Grid Community 36.2.0 (before: 34.3.1, without fixes since 2025). It looks and behaves as before; an empty result still shows only "0 rows" in the footer, no extra "No Rows" message.
- Updated libraries: ASP.NET Core components and hosting 10.0.13, Windows Credential Manager access 3.0.5.

## [3.34.0] - 2026-10-14

The update dialog shows what is new in every version you skip, and release notes can show images.

### Added
- Release notes can contain images (WP-49): the update dialog shows them from this repository on GitHub, below the point they belong to; a click opens one in the browser. Offline, or from anywhere else, the dialog shows the image's description instead. Like the notes of every version, this takes effect from the update after this release.

### Changed
- The update dialog shows the notes of every version between yours and the new one, newest first under its version, instead of the new version's only. This takes effect from the update after this release, as the dialog belongs to the installed version. Where the versions between are not known (the portable zip, or a release without a delta package), it shows the new version's notes and says so.

### Fixed
- App statements: "Clear" was only offered while the trace was running; once the app has ended or was detached, the recording can now be cleared as well.

## [3.33.0] - 2026-10-14

Fixes from daily work: foreign key counts that held up jumps, a connect that seemed to hang, the letter bar in further connections and error messages after sleep at a dock.

### Added
- Setting "Count incoming foreign keys": immediately (as before) or only on hover. The counts run on the workspace's session one after the other, so a jump to another table waits until the running count has ended – with "On hover" for one count at most.
- Connecting shows what it is doing and for how long ("Opening the session", "Reading synonyms", "Reading foreign keys of APP (2 of 5)" …), below the spinner and in the status bar. The log has each step and, at the end, the durations of all of them.

### Fixed
- Cancel while connecting took effect only when opening the session gave up (15 s against an unreachable address); it now returns at once.
- After waking up at a dock, an "Unexpected error" (UCEERR_RENDERTHREADFAILURE) came several times in a row. Windows resets the graphics output then; FerretSharp now explains it once and offers a restart (asking about uncommitted changes first, as when closing).
- The letter bar of the explorer jumped only in the first opened connection; in the others a click did nothing.
- A foreign key jump from the form waited until all incoming foreign keys of the row were counted.

## [3.32.1] - 2026-10-14

Security update of a library the Oracle driver brings.

### Security
- `System.Security.Cryptography.Pkcs`, which the Oracle driver brings, is updated to 8.0.2 (CVE-2026-84008, CVE-2026-70162: denial of service).

## [3.32.0] - 2026-10-14

Structure after the review of the whole code (R5b): shared building blocks instead of copies, more tests. No new features; where a copy behaved differently, all now behave like the best one.

### Changed
- Every search box finds by words in any order, ignoring case and accents, like the settings search: in the explorer "kunde adr" now finds `KUNDE_ADRESSE`, and "muller" finds "Müller". The schema comparison and the model mismatches got a clear button and Escape.
- Durations read the same everywhere ("12 ms", "1,4 s", "2 min 5 s"), and both footers show the snapshot time in your format.
- Both DDL confirmations show up to five statements (the SQL editor showed three).
- The designer warns about reserved words as names (`DATE`, `INDEX`); index name problems name the index.
- A few texts that said the same in different words now say it once; German "In SQL-Editor öffnen" is "Im SQL-Editor öffnen" everywhere.
- Colors of warnings, pending and written values, new rows, keys, display columns and the Prod badge follow dark mode; the display column badge was hard to read there.

### Fixed
- SQL editor variables compared with an NVARCHAR2 or NCHAR column are bound in the national character set, like filters since 3.31.1 – characters missing in the database character set no longer turn into "?". The LINQ console binds EF's NCHAR parameters blank-padded, and display columns work for NCHAR keys.
- The DDL proposal of the schema comparison could name an index longer than Oracle allows (128 bytes, with umlauts: ORA-00972) or like another index of the table.
- An audit template file locked for a moment (an editor saving it) said "cannot be read" until the file changed.
- Settings, workspace and comparison files of a newer FerretSharp with something this version does not know were reported as broken instead of newer. The recent connections of a newer version are no longer overwritten.
- A workspace file with lists set to `null` by hand no longer fails to restore its tabs.
- A broken SQL history is kept as a copy (`….json.bad-…`) before a new one replaces it.
- The LINQ console labelled a query with `TagWith` as "--"; the change overview named PL/SQL tabs with nothing.
- The error dialog copies like the rest of the app and says when the clipboard is not available.
- `--lang` given twice takes the first like every other option.

### Internal
- Shared blocks: versioned JSON files, cached file reads, the time limit of lookups, Oracle names, addresses, type checks, literals, text search, JS modules, copying, the display names of a grid, durations, the command line options.
- Tests: Prod opens locked in the UI tests, writes and DDL on a locked workspace are covered, the public surface of the database session is pinned, integration tests skip with a reason when the container or .NET 8 is missing, the build watcher tests no longer wait for real time.

## [3.31.1] - 2026-10-13

Fixes from a review of the whole code (R5a).

### Security
- LINQ console: a project with a design-time factory (or a DbContext that sets its connection string in `OnConfiguring`) ran `ExecuteDelete`, `ExecuteUpdate` or `SaveChanges` against the project's own database – without FerretSharp's transaction and without read-only protection. The console now always keeps EF away from the database; a context it cannot hand its options to is refused with an explanation.
- Import: a FerretSharp file brought the C# project, script folder and TNS_ADMIN folder of the other computer along, unseen – connecting then loaded that project's code. These paths are shown in the preview and taken only when you tick "Take the paths of the source computer". An export without local paths leaves out TNS_ADMIN too.
- Import: overwriting a saved Prod connection kept it read-only but made it Dev (as the source said) – and with that dropped the Prod confirmations and the masked log. It stays Prod unless you pick another kind in the preview.
- Editing an open connection (to Prod, read-only, another address or user) now offers to reconnect – until then its sessions kept working with the old settings.
- Passwords in SQL text (`CREATE/ALTER USER … IDENTIFIED BY`, database links) no longer go into the SQL history or the log.
- `ALTER TABLE … TRUNCATE/DROP PARTITION`, `FLASHBACK TABLE … TO` a point in time and `PURGE` are refused like `TRUNCATE`.
- Only web links leave the app; a file dropped on the window is no longer opened.

### Fixed
- A table whose primary key is disabled (or not validated) and holds duplicates: one grid change updated or deleted every row with that key. Such tables address their rows by ROWID now, and a change that would hit more than one row writes nothing.
- Values typed while a write or a commit was still running could be lost (marked written without being sent, or cleared by the commit). The grid, the form and the change overview take no edits until it is done and say so.
- A table whose primary key is on an INVISIBLE column could not be opened. Rows whose key has more than 28 digits could not be written.
- A mistyped password in the password prompt was saved with "Save" checked and never asked for again. It is saved only once a connection worked with it. The schema comparison uses the same session passwords and asks again after a wrong one.
- Disconnecting froze the window when the network had gone silent while the connection was idle (VPN). Sessions close in the background, side by side.
- `connections.json` edited by hand (an address without "type", a missing list) could be overwritten by the next new connection with only that one. Every unreadable file is now refused for saving, and settings, recent connections and SQL history set to `null` by hand no longer stop the start. A broken workspace file is reported only for its own connection.
- "Overwrite" after a conflict no longer carries over to a later write after cancel; resolving a stopped redo writes only the redo.
- Committing after the transaction ended is refused also when only a closed tab had written; undoing such a write says its changes are discarded. A tab kept on the old structure by DDL takes the new one as soon as its changes are gone.
- Names beside foreign key values follow "Reload schema" (a renamed display column failed with ORA-00904).
- Copying in the grid (Ctrl+C, context menu, exports) takes the pending value shown, like the form. Ctrl+C in a SQL or LINQ result says what it could not copy.
- Filters bind NVARCHAR2/NCHAR in the national character set; "ends with" on CHAR and foreign key jumps from CHAR values ignore the padding.
- Attaching to an app halted at a breakpoint can be cancelled and gives up after 10 seconds; closing the connection during a LINQ run no longer shows the error bar.
- The connection and C# menus stay inside the window and close with Escape; a lookup on the app statements page ends when the password prompt is cancelled.
- Smaller ones: a busy workspace says so instead of ignoring the click, a quick reconnect no longer loses the tabs, the app shuts down cleanly, a restart after an update keeps a relative `--data-dir`, stale tooltips, grid editors that failed to load their value, the statistics hint of the actual plan behind a comment, a damaged DBeaver project export, file dialogs on a share behind a lost VPN.

## [3.31.0] - 2026-10-13

Import and export connections (WP-35); update checks while FerretSharp runs.

### Added
- Import connections (WP-35): *Connections › Import…* finds DBeaver (all projects) and SQL Developer (the newest version) on your computer, or reads a file – DBeaver's `data-sources.json` or project export (`.dbp`), SQL Developer's export or `connections.json`, a FerretSharp export or another installation's `connections.json`; the kind of file is told by its content. The preview lists each Oracle connection with environment, address, user and status: new, already there (same address and user – overwrite it or add a copy; skipped unless you select it, also by "all"), twice in the file, or not supported (TNS, OS authentication, Kerberos, proxy, SYSDBA, invalid values – with the reason). Overwriting keeps the saved connection's id, password, workspaces, default schema and paths, and never makes it writable: a saved Prod or read-only connection stays read-only. Where the source names no environment (SQL Developer, own DBeaver types) it is guessed from the name and the connection stays read-only until you pick one; Prod is always read-only. DBeaver's users come from its encrypted credentials file; passwords are never imported. Connections without a group get one you choose (default: the source); DBeaver folders and projects become groups.
- Export connections: *⋯ › Export…* on the connections page, *⋯ › Export group…* on a group. Pick connections by group, search, all/none; the file has no passwords and – unless you ask for it – no paths of this computer (C# project, script folder).
- Connecting to a connection without a saved password asks for it instead of failing: saved in the Credential Manager, or – unchecked – only until FerretSharp ends. A wrong one for this run is asked for again.
- Updates: FerretSharp checks for a newer version while it runs too, not only at start – Settings › Updates › "While FerretSharp runs": never, hourly, every 4 hours (default) or daily, counted from the last check. Only with automatic checks on; as before it only reports, downloading and installing wait for your click.

### Changed
- Connection dialog: editing or duplicating a connection no longer requires a password – without one, it is asked for when connecting. A duplicate takes over only a saved password.
- Settings › Updates: "Check at start" is called "Check automatically".

## [3.30.0] - 2026-10-13

Pinned tabs and a quicker way through the settings (WP-34); pause and clear in the app statements.

### Added
- Pin tabs: right-click a tab › "Pin tab" (or a shortcut under Settings › Shortcuts, no key by default). Pinned tabs stand at the left with a pin in place of ✕ – a click on it unpins the tab –, new tabs open after them, and "Close others", "Close to the right" and "Close all" leave them open; middle click does not close them. When the tab bar is full, pinned tabs narrow to their icon and a short name (the tooltip has the full one) and widen again once there is room; when the bar scrolls, pinned tabs stay at the left. The pin is saved with the workspace.
- Settings: the sections are a list at the left – one section at a time, the page opens where you left it – with a search above it over every setting and shortcut (label, hint, section, key; case and accents ignored). "Shortcuts" is an entry of that list now instead of a switch at the top.
- App statements: *Pause* stays attached but leaves out new statements until *Resume*; what was recorded stays. Pause, *Clear*, resume gives a clean starting point.

### Changed
- App statements: "Reset" is called *Clear* now.
- Releases: the plain zip (`FerretSharp-x.y.z-win-x64.zip`) is gone, as announced with 3.29.0 – `FerretSharp-win-Setup.exe` or `FerretSharp-win-Portable.zip`, both update themselves.

## [3.29.0] - 2026-10-13

Install once, update from the app (WP-32).

### Added
- `FerretSharp-win-Setup.exe`: installs FerretSharp for your user (no admin rights) with shortcuts on the desktop and in the start menu. The installer is not signed, so Windows SmartScreen warns once. `FerretSharp-win-Portable.zip` is the same without installing and updates itself too. Coming from the zip: run the setup once and delete the old folder; connections, workspaces and settings stay in `%APPDATA%\FerretSharp`.
- Update notice: at start FerretSharp asks GitHub whether a newer version is out and shows it in the status bar ("Update 3.x.y available"); the dialog shows what is new. *Download* fetches it (with progress, can be canceled); *Restart now* – in the dialog or the status bar – installs it and starts the new version, asking about uncommitted changes first, as when closing the window. Nothing is downloaded or installed without your click.
- Settings › Updates: the installed version, "Check at start" (on by default) and "Check now". A check that fails (offline, VPN) is a note there, nothing more. A FerretSharp that was not installed (the plain zip, a build) does not check.
- One FerretSharp per data folder: starting it again brings the open window to the front instead of a second instance that would overwrite the first one's workspaces and settings. An instance with its own `--data-dir` still runs beside it.

### Changed
- Releases are packed with Velopack: setup, portable zip and the update packages. The plain zip is there for this release once more.

## [3.28.0] - 2026-10-13

App statements: see what your running app sends to the database (WP-33).

### Added
- App statements (WP-33, issue #12; the pulse button at the top right): attach to a .NET app running on your computer – debugging in Visual Studio, `dotnet run`, Rider – and see the statements it sends through EF Core, without changing the app. Grouped by origin (LINQ, lazy loading, `FromSql`, `ExecuteSql`, `SaveChanges`, `ExecuteUpdate`/`ExecuteDelete`) with runs, time and share of time, rows; as a list sortable by runs, time, average, longest and rows; an N+1 badge when a statement runs 10 times or more within 2 s in one DbContext, with the navigation for lazy loading. EF Core 7 or later shows the origin; older versions show "Unknown".
- Per statement: look it up in the database of the app's connection – the V$SQL figures (executions, rows, buffer gets, time) and the plan of its cursor, connecting first if needed (needs read access to V$SQL like the actual plan) – or open it in the SQL editor.
- The app is matched to a connection by its `-environment=…` argument (new field "App environment" in the connection dialog) or by the database address; if several fit, choose one and remember the environment at it.
- Reset and detach; the recording stays when the app ends or you leave the page. Build tools (MSBuild, compiler server, dotnet CLI) are hidden in the list of apps.

### Changed
- The plan table is one component for the plan dialog and the app statements.

## [3.27.1] - 2026-10-12

One fix for the connections page without connections.

### Fixed
- Without any connection, "+ New connection" at the top right of the connections page opens the dialog: the welcome text in the middle covered the page head and swallowed the click.

## [3.27.0] - 2026-10-12

Display columns: names beside foreign key values (WP-31); closing several tabs at once.

### Added
- Right-click on a tab: close it, the others, the tabs to the right of it, or all. If tabs would lose something (pending changes, a value typed but not confirmed, a table draft, the text of a SQL or LINQ tab), one question lists them: discard and close all, keep these open and close the rest, or cancel.
- Shortcuts for "Close other tabs" and "Close all tabs" (Settings › Shortcuts, no key by default).
- Display columns (WP-31, issue #11): mark one column per table as its display column (right-click a column header › "Use as display column"), and every foreign key to that table shows its value beside the key in the grid – `4711 · PetersPizza`. A value no row of the referenced table has reads "not found", which shows dangling references of relationships without a constraint. The form shows the name too; filter, sort, edit, copy and export keep the raw values. A "Name" badge marks the display column in the header and in the Columns view.
- The display columns live in one file (Settings › Display columns), e.g. in your team's repository so colleagues see the same names; without a path in `display-columns.json` in the data folder. One sorted entry per table, keyed by table name without owner; changes on disk (a `git pull`) are picked up at once, a file that is not valid JSON is reported and never overwritten. Names beside foreign keys can be switched off there.
- Names are looked up after each block of rows, over the referenced table's primary or unique key only, with IN lists filled up to a few fixed sizes (few statements in the shared pool) and a 5 s timeout; a lookup that fails or times out switches the names of that column off for the tab and says why.

### Changed
- The status bar no longer repeats what the top bar shows: connection name, the active workspace and its read-only/unlocked state with "Unlock …"/"Lock" are gone (switcher, workspace chips and the badge at the top right show and switch them), as is "Reconnect" on a lost connection (the banner has it). It now shows the connection state, the open changes with write/undo/commit/rollback, the C# model, Oracle version and schema, problems and "Disconnect".

### Fixed
- With the change overview open, the switch between Data, Columns, Constraints … of a table tab no longer breaks into two lines and covers the object name; the name gives way instead.

## [3.26.0] - 2026-10-12

Audit tables and triggers from a template (WP-26).

### Added
- Audit tables from a template: the designer creates a table's audit table and trigger with it, or brings them up to date with its changes (new columns, renames; columns the table no longer has stay in the audit table, types only grow, column comments follow). Above the columns a line shows the state – a grey "Create audit…" for a table without one, the names when up to date, a warning with the reasons when outdated, with "Bring up to date".
- The template is a file (Settings → Audit tables), e.g. in the company's repository; without one a built-in template is used (audit table `AUDIT_<table>` with user, I/U/D, time and session, trigger `<table>_AUDIT`). Its syntax is a few directives and column loops, see `docs/audit-templates.md`; errors are shown with their line.
- The SQL editor and the designer create triggers on tables and views: switched off first, checked, and switched on only if they compile – a trigger with errors never stops DML on its table. Compile errors are marked in the SQL editor.

### Changed
- The SQL editor keeps a PL/SQL block (trigger, procedure, `BEGIN … END;`) together up to a line with only `/`; a `;` or a blank line inside no longer cuts it.
- Triggers on the database or a schema (`ON DATABASE`, `ON SCHEMA`) are refused with their own message; procedures, functions, packages and types still are.

## [3.25.0] - 2026-10-11

Internal restructuring after the review of 3.24.0 (R4b), as preparation for history tables with triggers (WP-26).

### Changed
- Internal restructuring without new features: one DDL writer for the schema comparison and the designer, the SQL editor's statement analysis in parts, one way for SQL editor, designer and LINQ console to run statements, the undo/redo bookkeeping of grid writes and the restart of the LINQ console for a new build in classes of their own, the logic of the designer's constraint rows and of a new index out of the views, the grid's colors from the design tokens, one bar for write/commit/rollback in the status bar and the change overview. New tests for all of it, among them the helper process of the C# model against a stand-in that fails in every way the real one can.
- The DDL proposal of the schema comparison writes its statements in the designer's order: constraints it recreates are dropped first, changed columns come before new ones, comments after the indexes. The statements and warnings are the same.
- The DDL proposal says when a type change only works on an empty column (`NUMBER(10)` → `NUMBER(10,2)`, `NVARCHAR2` → `VARCHAR2`, fewer fractional seconds); before it said "may fail on existing data". Changes that work with any data (more digits on both sides, BYTE → CHAR, DATE → TIMESTAMP) no longer warn, a shorter length says that values too long for it fail.

### Fixed
- When the LINQ console's helper process ended while starting or did not answer in time, the console showed an unexpected error and stayed "starting" instead of saying why.
- With several connections open, every cell edit rendered the table list of each connection's explorer again; now only opening, closing or switching tabs does.

## [3.24.1] - 2026-10-11

Fixes from the review of 3.24.0 (R4a).

### Security
- Values in the grid are shown as text: a cell value with HTML in it (`<img onerror=…>`) ran script in the window.
- The LINQ console's pipe accepts only the own Windows user (terminal servers).
- `CREATE MLE MODULE`/`ENV` (JavaScript, 23ai) and `CREATE LIBRARY` are refused like PL/SQL objects.
- A workspace whose lock was refused (a statement began writing at that moment) stays unlocked instead of showing locked while its session could write; statements on a locked workspace are refused before the session is touched.

### Fixed
- After DDL that changed a table, an edit in its open tab could be written to the wrong column (the tab kept the change list of the old structure). A tab held to the old structure by uncommitted changes now shows the new one after commit or rollback.
- DDL from the SQL editor or the designer rolls back only the open transaction: pending edits stay, written grid changes become pending again. Before, *Discard and run* cleared the pending edits of every tab of the workspace.
- Ctrl+S and commit take the value of an open cell editor first; before, it was lost. Ending an edit while the editor is still loading the cell's text (a click elsewhere right after opening it) no longer writes NULL.
- Designer: a default or check with a `;`, a bind variable or unmatched brackets is reported before anything runs (it used to stop the run halfway with an unexpected error); renames that chain or swap names run in an order Oracle accepts; dropping a column warns of indexes over several columns that Oracle drops with it; after a successful run the tab no longer reopens in edit mode with an old error.
- `ALTER TABLE log …`, `app.log` or `IF EXISTS`: the table is taken before the ALTER again, so it cannot wait endlessly for another session.
- Defaults and checks that end in a `-- comment` (as Oracle keeps them) no longer break generated DDL.
- A `settings.json` that cannot be read (broken, or from a newer version) is kept as `settings.json.bad-<time>` and FerretSharp says so at start; before, the next save replaced it with defaults, shortcuts and all. A `connections.json` that cannot be read is never overwritten.
- Resetting a shortcut whose key another action has meanwhile asks first instead of leaving both on the key.
- Commit refuses grid writes whose transaction is gone (connection lost during rollback) instead of reporting them committed; the Prod confirmation commits only the writes it listed.
- Redo of two grid writes of the same row taken back together works; undoing a write keeps a delete marked after it.
- *C# · Entity*: virtual, identity and default columns get `HasComputedColumnSql`, `ValueGeneratedOnAdd` or `HasDefaultValueSql`; columns like `NR#` or `BETRAG$` give names that compile; a property renamed to be unique keeps its type.
- The model cache no longer stores an old model under a build that finished during the export.
- Closing a connection while its model loads or the LINQ console starts leaves no watcher or helper process behind.
- A failed start shows a message and ends instead of leaving a process without window; errors in grid callbacks and shell shortcuts are logged and shown instead of being swallowed.
- Text typed in the last moment before a SQL or LINQ editor closes is kept; type suggestions for SQL variables no longer get mixed up while typing.

## [3.24.0] - 2026-10-11

### Added
- *New table* (WP-23 stage 3, issue #10): the + in the explorer opens a tab for a table to create – name, comment, columns, keys, checks and foreign keys in the same designer as *Edit*. It runs as `CREATE TABLE` followed by the constraints, the indexes of new foreign keys and the comments; afterwards the table opens on its columns. If a statement after `CREATE TABLE` fails, the rest of the draft goes on in the table's tab. The draft is not saved with the workspace; closing its tab asks first.
- *C# · Entity* in the *Columns* view of a table the C# model has no entity for: the entity class and its `IEntityTypeConfiguration` in the style of the project – a property per column (names, types and converters as for the same column elsewhere in the project, or by the type), the key, a navigation for each foreign key to a table the model maps, `ToTable` only if the project does not name tables by convention. The entity name follows the plural pattern of the project's tables (`ADRESSEN` → `Adresse` where the project has `KUNDEN` → `Kunde`) and can be changed.

### Changed
- Closing a table tab in edit mode asks first if its draft has changes.

### Fixed
- The property line of a new column took name and type of a column of the same name elsewhere in the project even if its type did not fit (a `CHAR(1)` flag got a plain `bool` like a `NUMBER(1)` column elsewhere); now the project's yes/no converter is used.

## [3.23.0] - 2026-10-11

### Added
- *Edit* in the *Columns* view of a table (WP-23 stage 2, issue #10): change the table's columns and constraints and see the DDL before it runs.
  - Columns: rename, type with size and scale, BYTE or CHAR, NOT NULL, default and DEFAULT ON NULL, comment, delete, add new ones (also identity).
  - Keys and constraints: delete existing ones, add primary and unique keys, checks and foreign keys (referenced table and columns, ON DELETE); a new foreign key gets its index unless one covers it.
  - What Oracle would refuse is said beforehand, with numbers from the table: NOT NULL with NULL values, a new mandatory column without default on a filled table, type changes that need an empty column or cannot be done by MODIFY, NULL in the primary key, deleting a column others reference, a second primary key, a foreign key without a key to reference. A shorter length or new constraints on existing rows are warnings.
  - The DDL runs one statement after the other like DDL in the SQL editor (confirmation, uncommitted changes, lock holders), or opens in the SQL editor or is saved. If a statement fails, what ran stays, and the draft keeps only what is left, with the error.
  - New columns of a table the C# model maps get their property and configuration line to copy, in the style of the project: name and type of the same column elsewhere, the project's own yes/no converter for one-character columns, `HasColumnName` only if the project does not name columns by convention.
- *C#* beside a column without property in the *Columns* view: its property and configuration line.

## [3.22.0] - 2026-10-11

### Added
- *Create index* in the *Indexes* view of a table (WP-23 stage 1, issue #10): choose the columns and their order, optionally UNIQUE; the name is suggested (`IX_<TABLE>_<COLUMNS>`) and can be changed. The `CREATE INDEX` is shown below as you go.
  - A foreign key without index offers *Create index for it*: the draft comes with the key's columns.
  - Checked beforehand: an index on exactly these columns already exists (Oracle would refuse it), an existing index already starts with these columns (usually enough), names longer than 128 bytes or needing quotes, columns that cannot be indexed (LOBs).
  - *Run* works like DDL in the SQL editor: confirmed first, uncommitted changes of the workspace are discarded only after showing them, a table another session has written to is reported with who holds it. On a read-only workspace only after unlocking.
  - *Open in SQL editor* and *Save …* as a `.sql` file; the save dialog starts in the folder last used for the connection. Copy with the icon of the script.

### Fixed
- Creating a workspace could end in *Unexpected error* (the bar at the bottom of the window): the name field was focused before it existed. The app then also no longer closed normally.

## [3.21.0] - 2026-10-11

### Added
- DDL in the SQL editor (WP-22, issue #9): `CREATE`, `ALTER`, `DROP`, `COMMENT`, `GRANT` … run on writable workspaces – also on Production once unlocked, never on a read-only workspace.
  - Every DDL statement is confirmed first (a script: once for all of them); the dialog says that DDL is committed at once and cannot be undone, on Production with the connection's name.
  - If the workspace has uncommitted changes, the dialog lists them: *Discard and run* rolls them back first – DDL would commit them otherwise –, *Cancel* runs nothing.
  - Scripts may create a table and then fill it; DML before a DDL statement is refused before anything runs, because the DDL would commit it silently.
  - Afterwards the explorer, completion and open table tabs show the new structure, and the C# model is matched again without rebuilding it – new columns without property are named. A tab with uncommitted changes keeps its old structure and says so.
  - Still refused: `TRUNCATE` (deletes every row without a way back – use `DELETE`), PL/SQL objects (`CREATE PROCEDURE/FUNCTION/PACKAGE/TRIGGER/TYPE`), PL/SQL blocks and DDL with bind variables.
  - DDL on a table another session has written to and not committed is not run: `ALTER TABLE` first takes the table (Oracle would otherwise make it wait, without a way to cancel it), `DROP` and the like fail at once. The SQL editor shows who holds the table – another workspace, SQL*Plus, your own application … (needs read access to `V$SESSION`, e.g. `SELECT_CATALOG_ROLE`). The confirmation names other workspaces of the connection with uncommitted changes and their tables beforehand.
  - DDL statements go into the history (*schema changed*).
- *Open in SQL editor* in the DDL proposal of the schema comparison: the script opens in a SQL tab of the target connection (connecting it if need be) and runs there with the usual confirmation.
- *Close tab* as a shortcut action. It has no key yet: assign one under *Settings › Shortcuts*, e.g. Ctrl+W. Contributed by @ulbpccc.

### Changed
- *Reload schema* in the explorer also rebuilds open table tabs whose structure changed and matches the C# model against the new schema.
- Closing a tab also asks first if the text of a SQL or LINQ tab would be lost, or a value typed but not confirmed in the form.
- New shortcut actions come without a key from now on, so they never take one you already use for something else.
- Flags enums (`[Flags]`, stored as their number) are edited as a drop-down list of check boxes instead of a single-choice list, in the grid and in the form. NULL is a check box of its own where allowed; bits no member stands for stay ticked as a line of their own. Contributed by @ulbpccc.
- Cells of a flags enum list every flag set (`Stammkunde, Lastschrift (5)`), also for a value that has a member of its own (`Premium = Stammkunde | Lastschrift`); the tooltip shows one flag per line. Members that combine others are no flags of their own. `0` without a member is a valid value, not marked.
- Sample model: `Kunde.Merkmale` (flags enum `Kundenmerkmale`) with `tools/sample-db/08-clr-flags.sql`.
- All tooltips look the same and follow the app theme (light or dark) – those of buttons, headers and the status bar as well as those of grid cells.

### Fixed
- Closing a table tab with ✕ while a grid cell was being edited dropped the typed value without asking.
- Cell tooltips with several lines (a value without member, the C# member behind a display text) ran their lines together; they now keep their line breaks.
- Tooltips near the bottom of the window (status bar, footers of tabs and results) opened below the pointer and, with the window maximized, behind the Windows taskbar; they now open above it where there is no room below. Contributed by @ulbpccc.

## [3.20.0] - 2026-10-09

### Added
- *Open changes* beside the tabs (WP-30, issue #7): click the counts in the status bar to see everything the active workspace has not committed.
  - *Pending* changes per tab with the row key and each changed column old → new; discard a single value, a row or the whole tab; jump to the row; show them as SQL.
  - *Written, not committed* actions, newest first, with time, where they came from (grid table, SQL or LINQ tab – click to go there) and the full SQL with bind values.
  - *Undo up to here* takes back an action and every later one in one go (a savepoint takes back everything after it) – they are marked before you click. Grid changes become pending again.
  - *Undone* actions can be redone in order (↷, also in the status bar), as long as nothing new was written: grid changes are written again with the usual lock and conflict check; a SQL or LINQ statement runs again with the same bind values after you confirm – if it changes another number of rows than the first time, you choose to keep or undo it.
  - Other workspaces with open transactions are listed and one click away.
  - Ctrl+Shift+U opens and closes it (changeable). Drag its left edge to make it wider; the width and whether it is open are kept for the next start.
- Ctrl+Z / Ctrl+Y in the grid take back or apply again single pending edits (cells, new rows, deletion marks, discards) – the editors keep their own undo. Changeable under *Settings › Shortcuts*.
- The commit confirmation on Production lists the actions and pending changes that will be committed.

### Changed
- The status bar's tooltip list of uncommitted actions and its "SQL" button are replaced by the change overview.

## [3.19.0] - 2026-10-09

### Added
- The user interface speaks English and German (WP-29). English is the default – also for existing installations –, German can be chosen under *Settings › General › Language* and applies after a restart. Numbers and dates keep their current format; enum names from a linked C# project stay in the language of its resources. `--lang=en|de` overrides the language for one session (screenshots, tests).
- The editors' own texts (find widget, context menu) and the C# compiler messages of the LINQ console follow the chosen language.

### Fixed
- German texts that used the plural for a single item ("1 Felder", "1 Sekunden"), "committed" spelled two ways, and a few typos.

## [3.18.1] - 2026-10-09

### Fixed
- Sharp on every monitor: on a second monitor with a different display scale the window was blurry and drop-down lists (e.g. enum values in the grid) opened too small. The app is now per-monitor DPI aware.
- Error messages in native dialogs have current Windows buttons instead of the classic look.

## [3.18.0] - 2026-10-09

### Fixed
- The linked C# project can be built while FerretSharp is connected and a LINQ console is open: the model host now runs from a copy of the build output instead of locking its DLLs ("The file is locked by: .NET Host"). After the first start, a new build only copies the files it changed.
- Reloading the model after a build no longer makes the window stutter or holds up typing in the LINQ editor: the model and the new console load one after the other, at lower priority, and only the views of tables whose entities actually changed render again (open grids fetch their rows again only then).
- The window no longer freezes for seconds right after the LINQ console has loaded a new build: the previous helper process is ended directly instead of searching all processes of the system for its children (very slow under a debugger).
- Opening a LINQ tab no longer freezes the window: the console starts in the background with visible steps ("Kopiere die Build-Ausgabe", "Starte den Hilfsprozess", "Baue das Modell") and can be cancelled.

### Changed
- A new build of the linked project is picked up automatically: the status bar shows "Build geändert – Modell wird neu geladen", entities, properties, enums and navigations are reloaded, and the LINQ console restarts in the background – the previous model and console keep working until the new ones are ready. No reconnecting needed.
- Copies of build outputs that no FerretSharp has used for a week are removed at start (projects no longer linked, builds long replaced).
- New setting *Einstellungen › Allgemein › Hänger der Oberfläche protokollieren* (off by default): UI stalls over 300 ms are logged with what caused them (UI work, garbage collection, memory); stalls over 1.5 s also get the stacks of all threads in the log folder if the `dotnet-stack` tool is installed. The steps of loading the C# model and the LINQ console are always logged.

## [3.17.0] - 2026-10-08

### Added
- Packages, procedures, functions and triggers can be looked at (WP-28, view only – nothing is run or compiled):
  - The explorer switches between "Tabellen" and "PL/SQL". Invalid objects are red (the switch counts them), disabled triggers grey; the name search tells when the other section has hits ("3 Treffer unter PL/SQL").
  - A PL/SQL tab shows a header (status of specification and body, dates, AUTHID; for a trigger its timing, event, table and WHEN condition) and the views Spezifikation/Quelltext, Body, Parameter, Fehler and Abhängigkeiten. F5 reloads.
  - Source in a read-only editor with PL/SQL colouring, line numbers, Ctrl+F and the compile errors underlined; wrapped code shows a notice instead of its unreadable text.
  - Parameters per procedure and function, overloads separately: direction, type (e.g. `KUNDEN%ROWTYPE`, `SYS_REFCURSOR`) and whether there is a default.
  - Compile errors and warnings with line and column; a click shows the place in the source.
  - "Quelltext" next to the search field searches all PL/SQL of the schema (Enter; up to 500 lines, cancellable); a hit opens the object at its line.
  - Packages, procedures and functions of other schemas reached through synonyms appear like tables do. The body of another schema's package is only visible with the DEBUG privilege on it – the tab says so.
- Dependencies (of tables, views and PL/SQL) link to packages, procedures, functions and triggers; a package body opens the body.
- `tools/sample-db/07-plsql.sql`: PL/SQL for the sample database.

## [3.16.0] - 2026-10-08

### Added
- Keyboard shortcuts can be changed (WP-25): *Einstellungen › Tastenkürzel* lists every shortcut – "Ändern" and press the new keys, "Zurücksetzen", "Alle zurücksetzen" – and the fixed ones greyed out, so it doubles as the overview of all keys. Keys Windows takes (Alt+F4, AltGr = Ctrl+Alt) or that would block typing are refused; a key another action has can be taken over; a warning tells when the editors lose one of theirs (Ctrl+Z, Ctrl+Space …). Changes apply at once; tooltips, key hints on buttons and messages show the keys in effect.

### Changed
- The settings page has two sections, "Allgemein" and "Tastenkürzel".
- FerretSharp's own JSON files keep umlauts and "+" readable instead of escaping them.
- Folders are only ever deleted below a fixed root: the model host's temp folders and all test folders go through one guarded helper that refuses a drive root, the root itself or a path outside it; a test keeps code, tests and scripts from deleting folders any other way.

## [3.15.0] - 2026-10-08

### Changed
- Internal restructuring for stability and maintainability (R3b), without new features: the schema reader split by topic with shared column lists, Oracle type rules in one place, the session's gate unit-tested, sturdier handling of the C# model's helper processes, shared building blocks for menus, export actions, FK jumps and SQL/LINQ write results, the SQL editor's variables and history as components of their own, and the form's row following unit-tested.
- The search field of the SQL history is a search box like all others (✕ clears it, Escape too).

### Fixed
- Errors in work started outside a click (grid callbacks, shortcuts, background counts) now show in the tab instead of disappearing.
- Building the linked C# project ("Neu bauen") is cancelled when the connection closes, leaves no MSBuild processes behind, and a build that times out shows its output.
- The model host no longer waits for its timeout when the project's code leaves threads running; temp folders a killed host left behind are removed on a later start.
- A NUMBER with more than 28 decimal places is shown exactly (was 0).
- Opening the same connection twice in quick succession could open it twice.
- The SQL history says "1 Zeile".

## [3.14.1] - 2026-10-08

### Fixed
- Several open connections: a lost session is now tracked per connection. Before, a connection lost in the background showed the banner on the healthy one shown – whose "Neu verbinden" then dropped its open transaction without asking –, and after one "Neu verbinden" closing, locking, disconnecting or quitting no longer asked about uncommitted changes at all.
- Quitting with uncommitted changes in a connection in the background failed with an error instead of asking.
- Reloading the schema of one connection closed tabs of another connection whose tables it does not have.
- The column picker of the filter bar never showed C# property names.
- SQL editor: pressing Ctrl+Enter (or Alt+X, or the button) again right after starting could run the statements twice.
- Writing in the grid while a SQL or LINQ statement of the same workspace was running could fail ("bereits eine Transaktion offen") or lose a step of the undo list; ↶ during a running statement could take back the wrong step. ↶ now takes back exactly what its tooltip names, or says that something was written meanwhile.
- Undo and writing no longer freeze the window on a connection that went silent; a connection lost during a writing transaction is reported as lost on undo and commit.
- Schema comparison: `NUMBER(*,2)` and `NUMBER` counted as equal; indexes from automatic indexing (`SYS_AI_…`) got rename hints or copied generated names in the DDL proposal.
- "In SQL-Editor öffnen" for a statement on a TIMESTAMP WITH TIME ZONE column: the value became a text variable. Date variables now also take an offset (`2026-10-08 12:00:00 +02:00`).
- LOB dialog: a file that cannot be written or read (open in another program, no permission) is reported in the dialog instead of replacing the tab with an error.
- Quitting with several open connections: the workspaces of all of them are saved before the sessions close, so one hanging connection no longer keeps the others' tabs from being saved.
- A slow commit in one workspace no longer blocks writing and committing in the others.
- Saved schema comparisons of a newer FerretSharp version are no longer overwritten.

## [3.14.0] - 2026-10-08

### Added
- Run progress where the result will appear, in the SQL editor and the LINQ console: what runs, for how long (ticking each second), in a script "Statement 3 von 7", and a prominent "Abbrechen". After pressing it the panel says "Wird abgebrochen …"; if Oracle has not reacted after 5 seconds (e.g. a VPN swallowed the cancel), "Session trennen …" closes the workspace's session and lets the statement go at once – after saying what is discarded (statement changes of the open transaction; grid changes already written become pending again). The next access opens a new session.
- Durations: the statements of a script (chips) and "N Zeilen geändert" show how long they took; a cancelled statement is marked "abgebrochen" instead of "Fehler".
- Every SQL block has a copy button in its top right corner: view definition, DDL, the SQL of the LINQ console, SQL preview, DDL proposal of the schema comparison, statements in confirmations and the error dialog. It replaces the "Kopieren" buttons of the DDL view, the SQL preview and the DDL proposal.

### Fixed
- The detail views Constraints, Indizes, Abhängigkeiten and DDL stayed empty, and the object header lacked its details (since 3.8.0): they asked an empty connection instead of the tab's.
- LINQ console: "Abbrechen" stopped only the translation of the C# code, not the query itself.
- Closing a workspace or disconnecting while a statement hung on a connection that had gone silent could freeze the window; such a connection now closes in the background.

## [3.13.0] - 2026-10-08

### Added
- Search fields with a ✕ that clears them and leaves the cursor in the field: table search in the explorer, connection overview, connection switcher, column search (<kbd>Ctrl</kbd>+<kbd>F</kbd>), column filter of the structure view, form search and the row comparison. <kbd>Esc</kbd> in a field with text clears it; only the next <kbd>Esc</kbd> closes the switcher, the column search or the comparison (before, the first one closed them and the text was lost).

### Fixed
- The red frame of a Prod connection was hidden once connected: it was drawn below the top bar, explorer, tabs and status bar, so at most a strip beside an empty tab area remained (since 1.0.0). It now lies on top of everything, also over dialogs and menus, and follows the shown connection when switching.

## [3.12.0] - 2026-10-08

### Added
- Editing `TIMESTAMP WITH TIME ZONE` and `TIMESTAMP WITH LOCAL TIME ZONE` columns, in the grid and the form (excluded since 1.9.0). Values with time zone take an offset at the end – `08.10.2026 12:00:00 +02:00`, `-0530`, `Z` or ISO `2026-10-08T12:00:00+02:00` – and keep it as given; without one the time zone of this computer applies, as Oracle takes the session's time zone. The same instant with another offset counts as a change. Values stored with a region name (`Europe/Berlin`) show and keep it until edited; an edited value is stored with its offset. `LOCAL TIME ZONE` values are times in the session's time zone, without offset (as Oracle shows them).

### Fixed
- Timestamps typed as the grid shows them, with a decimal comma (`08.10.2026 12:00:00,5`), were rejected as "kein Zeitstempel" when editing and as "kein Datum" in filters – only a decimal point was accepted. Both work now.

## [3.11.1] - 2026-10-08

### Fixed
- Connection switcher: in the rows of open connections the "Trennen" button was cut off and the "⋯" menu slipped into the line below, over the next heading or row (since 3.8.0).

## [3.11.0] - 2026-10-08

### Added
- Form view of a row: "Formular" in the tab toolbar, <kbd>Alt</kbd>+<kbd>Enter</kbd> in the grid or "Als Formular" in the context menu shows the row of the focused cell beside the grid, one field per column – handy for wide tables. Each field shows the column (and the C# property with its type, if a project is linked), the Oracle type, NOT NULL, PK/UK/FK badges and differences to the C# model; the column comment is the label's tooltip. Enum and bool values read as their members. The form follows the grid: arrow keys in the grid, ▲ ▼ or <kbd>Alt</kbd>+<kbd>↑</kbd>/<kbd>↓</kbd> in the form move through the rows, also into blocks not loaded yet; the column focused in the grid is highlighted. Search the fields (also by C# name, <kbd>Ctrl</kbd>+<kbd>F</kbd> while in the form), hide empty fields (remembered per tab) or show only changed ones. Foreign keys are links that open the referenced row in a new tab (with the value just typed, if changed); referencing tables are listed below with their row counts. LOB fields open the LOB editor. The panel's width can be dragged and is remembered per tab, as is whether it is open.
- Editing in the form on writable workspaces, like in the grid: <kbd>Enter</kbd> or leaving a field checks the value and keeps it as a pending change (the grid shows it at once), <kbd>Esc</kbd> drops the typed text, enum and bool columns pick from their members. A value typed but not yet confirmed is taken along by <kbd>Ctrl</kbd>+<kbd>S</kbd> or commit; an invalid one stops writing with the reason at the field. "+ Zeile" with the form open fills the new row in the form. On locked workspaces, views and rows marked for deletion the form only shows the values.
- Compare selected rows: with several rows selected, <kbd>Alt</kbd>+<kbd>Enter</kbd> or "Markierte vergleichen" in the context menu shows them side by side (up to 20), one line per column, with the values that deviate from the others marked (compared on the values as stored, including pending changes). "Nur Unterschiede", hiding columns that are empty in all rows and a search; a row's heading leads back to the grid and opens that row in the form.

### Fixed
- LOB editor: "Übernehmen" on a loaded row kept the new value as a pending change but did not show it in the grid until the rows were reloaded (since 3.6.1).

## [3.10.0] - 2026-10-08

### Added
- C# model comparison also checks types, NULL, lengths and precision: a new section "Typen, NULL und Längen" on the model page lists every property whose column does not fit it, with C# type, Oracle type and the consequence, as error (every query fails, e.g. `DateTimeOffset` on `DATE`, `bool` without J/N converter on `CHAR(1)`), warning (fails or loses data for some values: a nullable column for a required property – EF Core throws on reading NULL; a NOT NULL column for an optional property – ORA-01400, not for strings and byte arrays: Oracle stores an empty value as NULL, so a required one would not help either; `HasMaxLength(200)` on `VARCHAR2(100)` – ORA-12899; too many digits or decimals) or hint (differs without an error to expect, e.g. BYTE semantics with the same length). It compares what the database stores (after the converter) and only facets the project configures (`HasMaxLength`, `HasPrecision`, `HasColumnType`, required/nullable), so provider defaults raise nothing; nullability follows EF's own view of the column (TPH, owned types); views are checked for reading only. Filter by severity and search; the column links open the table's "Spalten" view, which marks the column with the same messages. The status bar counts errors and warnings with the other differences. The model cache is read once more from the project after the update (new export format).
- Connection dialog: the linked C# project is checked as soon as its file is entered – a missing project, a too old framework or a project without EF Core (e.g. the entities project instead of the one with the DbContext) is reported right away instead of failing later with "Could not load Microsoft.EntityFrameworkCore". A project that is not built yet is accepted. Contributed by @ulbpccc.

## [3.9.0] - 2026-10-07

### Added
- FK navigation from several selected rows: with more than one row selected, "Verweist auf"/"Referenziert von" in the context menu jump from all of them at once – the new tab filters the key with `in (…)` over their distinct values (e.g. select some orders → "KUNDEN" shows their customers; select customers → "AUFTRAG" shows all their orders), editable in the filter bar and saved with the workspace. The headings show the number of rows, the counts of referencing rows cover all of them. Rows without a key value are skipped (named in the tooltip); rows no longer loaded are not included (noted in the menu). Rows that all share one key jump with `=` as before. Keys over several columns jump from several rows only if all rows share the key (the filter has no tuple `in`); at most 1,000 distinct values. Also for relations from the C# model.

## [3.8.0] - 2026-10-07

### Added
- Several connections open at once, one shown: switching to another connection no longer disconnects the current one – its explorer, tabs, grids, sessions and open transactions stay as they were in the background (e.g. developing on DEV while looking something up on PROD). <kbd>Alt</kbd>+<kbd>O</kbd> jumps back to the connection shown before. The connection switcher lists the open connections with their state and a "Trennen" button each; uncommitted work in a connection in the background is shown in the status bar; a connection lost in the background is marked and shown with the reconnect banner when you switch to it. Quitting asks about uncommitted work of all connections. LINQ helper processes of connections that stay in the background for 15 minutes are ended and start again when needed.

## [3.7.0] - 2026-10-07

### Added
- Schema comparison: compare any number of connections or schemas (e.g. Dev, Test, Prod) in one matrix – tables, views and materialized views with their columns (type, length with BYTE/CHAR, precision, NULL, default, identity, virtual), primary keys, unique, foreign key and check constraints, and indexes. Sides with the same definition share a colour; optionally one side is the reference the others are measured against. Names that exist only in another letter case are marked; constraints and indexes Oracle named (`SYS_C…`) are matched by content; defaults and conditions compare without regard to letter case outside literals (`sysdate` = `SYSDATE`). Each side loads in its own short-lived session, in parallel; a side that fails does not stop the others. Filters (only differences, kind, search), copy as Markdown, and comparisons can be saved to open again ("ERP: Dev/Test/Prod").
- DDL proposal from the comparison: the statements that make one side look like another, to copy. Drops, renames and changes that need care are only commented out, with a warning. FerretSharp does not run them.

## [3.6.1] - 2026-10-07

Internal restructuring (R2) without new features; a few things behave more consistently now.

### Changed
- LINQ console: on a Prod workspace, `ExecuteUpdate`/`ExecuteDelete` asks once more before writing ("Ändern auf Produktion"), like DML in the SQL editor. A running write can be cancelled with "Abbrechen".
- SQL editor: an error while scrolling to later rows of a result offers "Details" in the footer, like the LINQ console.

### Fixed
- A lost connection while writing grid changes now shows the reconnect banner instead of a write error.
- A block of rows that fails to load (e.g. after the connection was lost) no longer leaves an "Unobserved task exception" in the log.
- After clicking next to a confirmation or dialog, Esc closes it again.
- A JSON file (connections, settings, workspaces, SQL history) that could not be written completely no longer leaves a `.tmp` file behind.

## [3.6.0] - 2026-10-06

Stability release after a code review, with one undo for all writes of a workspace.

### Changed
- An error inside a tab now replaces only that tab with "In diesem Tab ist etwas schiefgelaufen" and offers "Neu laden" and "Tab schließen"; filters, SQL text and pending changes are kept. Before, any such error closed all tabs and dropped unsaved changes without asking.
- Undo (↶) takes back the last write of the workspace, whoever made it: a grid write or a statement from the SQL editor or the LINQ console. They share the workspace's transaction, and undoing an older grid write used to take every later statement along without saying so. The status bar shows how many writes are not committed yet ("2 Aktionen nicht committet", the list as tooltip, newest first), ↶ names what it takes back, and the SQL editor and LINQ console say when their statement was taken back.
- Read-only workspaces: a tab whose later rows come from a newer snapshot than its first page – because another tab of the workspace started a new query meanwhile – says so in its footer ("Stand hat sich geändert"); F5 or running again reads everything from one snapshot.
- Keyboard shortcuts do nothing while any dialog is open – also the dialogs a tab opens itself (SQL preview, plan, LOB editor). Before, Ctrl+S could write behind the LOB editor and F5 reload behind the plan dialog.

### Fixed
- Tables with a RAW primary key (GUIDs as EF Core stores them): after a reload, pending changes no longer matched their rows; editing a row again could write it twice and report a false conflict.
- Closing a workspace, disconnecting or quitting while a query ran could close the connection under the running statement; the statement is now cancelled first.
- A commit that Oracle rolls back (a deferred constraint failing at commit) no longer leaves FerretSharp believing the transaction is open; the written changes become pending again.
- A write that failed with an unexpected error is now always rolled back completely; a lost connection during that rollback shows the reconnect banner.
- A read-only (Prod) workspace stays in its read-only snapshot after a failed snapshot restart, and a lost connection there is reported as such.
- Comments, `q'[…]'` literals and quoted names no longer make a valid query look like two statements or like `FOR UPDATE`; EF Core queries with `TagWith()` comments run in the LINQ console.
- Loading the C# model or starting the LINQ console no longer hangs at "Lädt …"/"Starte …" when the build output is being rewritten or `dotnet` cannot start; the error is shown instead.
- Cancelling one request (e.g. an abandoned completion) no longer cancels other tabs loading the same table's columns.
- Workspace saving keeps changes for the next attempt on any error, and tab changes made while disconnecting are saved too.
- The SQL history is no longer overwritten when its file is locked for a moment or comes from a newer FerretSharp.
- Closing a SQL or LINQ tab while its statement runs, or a table tab while its grid starts, no longer raises an error.
- LINQ console: with the generated SQL shown, the result's footer could cover the status bar in smaller windows; the SQL now shrinks and scrolls instead.
- INSERT export: the sizes in the comments for LOBs that were not exported followed the Windows number format (`2,048 Bytes` on an English system); they are German now like all other texts.

## [3.5.0] - 2026-10-06

### Added
- Completion in the LINQ console, from your project's compiled model: after `db.` the DbSets, after `k.` in a lambda the entity's properties with their types, after `db.Kunden.` the LINQ and EF Core methods (`Where`, `Include`, `ToListAsync` …), after `Kundenart.` the enum members with their values, in `new Kunde { … }` the properties not set yet; otherwise your variables, the project's types and C# keywords. Works in the query and in the variables, also in copied code using `_context`. Ctrl+Space opens the list; nothing is suggested in strings and comments or while naming a new variable.

## [3.4.0] - 2026-10-06

### Added
- Rename SQL and LINQ tabs: double-click the tab, or click the title in the tab's toolbar. Enter or leaving the field keeps the name, Esc cancels; up to 40 characters. The name is saved with the workspace.

## [3.3.1] - 2026-10-06

### Changed
- SQL editor completion: at the end of a line, tables, views, synonyms and clause keywords (`WHERE`, `ORDER BY`, `IS NOT NULL` …) are inserted with a space after them, so you can type on right away. Columns, values and functions (`NULL`, `DESC`, `NVL` …) stay without one – a comma, parenthesis or operator usually follows – and nothing gets a space when text already follows on the line.

## [3.3.0] - 2026-10-06

### Added
- Run a whole script: Alt+X or "▶▶ Skript" in the SQL editor runs all statements – or the selected ones – one after the other. Everything is checked first (allowed statements, a writable workspace for INSERT/UPDATE/DELETE/MERGE, values for all variables): if something does not fit, nothing runs and the message names the statement. One confirmation covers the whole script on Prod or for UPDATE/DELETE without WHERE. The script stops at the first error; what it already wrote stays in the workspace's transaction. Each statement gets a result chip; a query shows the rows as they were when it ran, also if a later statement of the script changed them.

### Changed
- "Abbrechen" in the SQL editor now also stops a long-running query (Ctrl+Enter and scripts read the first page themselves).

### Fixed
- "Löschen" in the connection dialog deleted only the connection: its workspaces and SQL history stayed behind, and deleting the active connection left FerretSharp connected to it. It now works like "Löschen …" in the "⋯" menu – confirm, disconnect first (asking about uncommitted changes), remove workspaces and history.
- Results of a SQL script could close all tabs: a result grid replaced while it was still starting raised an error.
- "1 Zeilen" in the SQL editor's results.

## [3.2.0] - 2026-10-06

### Added
- SQL editor: "+ SQL" in the tab bar or Ctrl+Shift+Q opens a workspace tab for your own SQL. Separate statements with `;`, a blank line or a line with only `/`; Ctrl+Enter (or F5) runs the statement at the cursor – or the selection – in the workspace's session. The tab is saved with the workspace, script and variables included.
- Queries run everywhere (on read-only workspaces in their snapshot) and show their result in a grid with row count, time and "Plan". INSERT, UPDATE, DELETE and MERGE run only on writable workspaces, in their transaction – commit or roll back in the status bar. On Prod, and for UPDATE/DELETE without WHERE, FerretSharp asks first. DDL, PL/SQL blocks, COMMIT/ROLLBACK, ALTER SESSION and FOR UPDATE are refused with the reason.
- Bind variables: `:kundeId` gets a field below the editor with a type (text, text for CHAR columns, number, date, hex, NULL) – suggested from the column it is compared with – and values typed as in the filter bar. Values are bound, never pasted into the SQL.
- Completion (Ctrl+Space, or after `alias.`): tables, views and synonyms with their entity after FROM/JOIN/INTO/UPDATE, the columns of a table or alias in schema order with type and C# property, names quoted where Oracle needs it.
- History per connection: the last 500 statements with time, rows or error; a click adds the statement to the script with its variables (on Prod connections without values).
- Result grids (SQL editor and LINQ console) get a context menu: copy the value, copy the rows as table or as INSERT (when the query reads one table), save as CSV.
- "In SQL-Editor öffnen" in the SQL preview of a table tab: the grid's statement in a new SQL tab, its bind values as variables.

### Changed
- Free queries (SQL editor, LINQ console) show CLOB/BLOB values as preview with length, like the table grid.

## [3.1.0] - 2026-10-05

### Added
- Model cache: the C# model of a linked project is kept after it was read and reused on the next connect as long as the build output is unchanged (assemblies, deps.json, satellite assemblies, UI language) – no helper process, no `OnModelCreating` run; only the column comparison with the database remains. The model page shows "aus dem Cache · exportiert …". "Neu laden" and "Neu bauen" always read the project again.

### Fixed
- Disconnecting while a table tab was open could raise an unexpected error (the grid reacted to the model being unloaded while it was closing).

## [3.0.0] - 2026-10-05

Completes v3 – the bridge to your C#/EF Core project: model, names and enums in the grid, LINQ console, execution plans and now code generation.

### Added
- "C# ▾" at the filter bar (tables with an entity): "Als LINQ kopieren" turns the filters into `.Where(x => …)` over the entity – property names, enum members and `true`/`false` instead of database values (`x.Kundenart == Kundenart.Gewerbe && !x.Gesperrt`). The expression finds the same rows as the grid: text searches ignore case (`x.Name.ToUpper().Contains("MEIER")`), a date without time covers the whole day, "≠" includes NULL. "In LINQ-Konsole öffnen" opens a new LINQ tab with `db.Kunden.Where(…)`, ready to run.
- Grid context menu: "Als C#-Objekte kopieren" writes the selected rows as object initializers (`var kunde = new Kunde { … };`, several rows as `List<Kunde> kunden = [ new() { … } ];`, NULL values left out), "Als HasData kopieren" as `builder.HasData(…)` seed for an `IEntityTypeConfiguration`, "Als C#-Wert kopieren" a single cell (`Kundenart.Gewerbe`, `1234.50m`, `new DateTime(2026, 10, 5)`).
- What has no C# form – a column without property, a value without enum member, a value of another custom converter, a CLOB loaded only as preview – stays in the code as a comment, and the message lists it.

### Changed
- The model export carries each entity's `DbSet` name (used for `db.Kunden` and list names).

### Fixed
- The grid's context menu could reach below the window when opened low on the screen; it now moves up.

## [2.4.0] - 2026-10-05

### Added
- Execution plans: "Plan" next to "SQL" in the filter bar (the grid's query with its filters and sorting) and in the LINQ console (the captured command with the bind values from your code).
- "Geschätzt": the optimizer's plan via `EXPLAIN PLAN`, without running the query – also on Prod connections (it writes only to the session's own `PLAN_TABLE`). Bind values are unknown to it; the dialog says so.
- "Tatsächlich": the query runs again in the workspace's session with `GATHER_PLAN_STATISTICS` – the first 500 rows or, switched on, the whole result – and the dialog shows the plan Oracle used with actual rows, starts, time and buffers. Needs read access to `V$SQL`/`V$SQL_PLAN_STATISTICS_ALL` (e.g. `SELECT_CATALOG_ROLE`); without it the dialog names the grant.
- Marks: estimates off by a factor of ten or more (the usual reason for a bad plan), full table scans; steps an adaptive plan did not run are dimmed. Access and filter predicates per step. "Als Text kopieren" gives the plan in the familiar `DBMS_XPLAN` layout.

## [2.3.0] - 2026-10-05

### Added
- LINQ console (Ctrl+Shift+L or "+ LINQ" in the tab bar, with a linked C# project): a workspace tab with a C# editor (Monaco) for a query and the variables it uses. FerretSharp turns the code into exactly the SQL your project's EF Core would send – with your converters, enums and extension methods – and runs it in the workspace's session, so your own uncommitted changes are visible and locked workspaces stay read-only. The result appears in a grid, the SQL with its typed parameters beside it.
- Queries copied from code: names for the context (`_context`, `db`, `dbContext` …) and the cancellation token (`ct`, `cancellationToken`) are recognised automatically; other unknown names come back as declarations typed from how they are used (`int customerId = 0;`, `var request = new { From = DateTime.Today };`, `List<int> ids = new List<int> { };`), to adopt into the variables with one click.
- Compiler errors (in German) are marked in the editor and listed below it; a click jumps to the spot. A missing column (ORA-00904) offers the model comparison.
- `ExecuteUpdate`/`ExecuteDelete`: shown as SQL first; "Im Workspace ausführen" runs it in the workspace's transaction (commit or roll back in the status bar), only on writable workspaces.
- LINQ tabs are saved with the workspace. The console's helper process starts in the background when a LINQ tab opens and again after a new build.

### Changed
- FerretSharp ships Roslyn 4.11 and Monaco 0.57 (ADR 0011).

## [2.2.1] - 2026-10-05

### Added
- Enum members with `[Display(Name = …)]` show that text instead of the member name: "Fertigungsauftrag (0)". With `ResourceType` the text comes from the project's resources in FerretSharp's UI language (satellite assemblies such as `de\…resources.dll` included). The member name stays in the cell tooltip (`Auftragsart.ProductionOrder`), in the filter's member list and in the "Spalten" view.

### Fixed
- "+ Filter" picked an enum column as the first text column with "enthält", so its member list did not appear; it now prefers text columns without members and starts enum columns with "=".
- The member list of an enum filter sat lower than the rest of the filter row while no value was picked (since 2.2.0).

## [2.2.0] - 2026-10-05

### Added
- C# names: with a linked project, the explorer shows each table's entity and the grid header each column's property and C# type (`KundeId · int`) beside the Oracle names. New setting "C#-Namen: Aus · Daneben · Vorne" ("Vorne" puts the C# names first). The tab tooltip names the entity.
- The column search (Ctrl+F), the filter's column picker and the explorer search also find property and entity names.
- Enum and converted bool columns show their members: "Gewerbe (2)", `true`/`false`. Values without a member stay as stored and are marked (wavy underline, tooltip).
- Filtering such a column offers its members (`=`, `≠`, "in Liste" with several); the filter queries the stored values, so the SQL is the same as before. Tab titles and tooltips show the member names.
- Editing such a column: the cell editor is a list of the members (Enter or a mouse pick takes the value); FerretSharp writes the stored value.
- Relationships of the C# model without a FK constraint in the database: navigable from the cell context menu like declared foreign keys (marked "aus C#-Modell"), shown as FK badge in the grid header and the "Spalten" view, and listed in the "Constraints" view under "Beziehungen aus dem C#-Modell". A declared constraint over the same columns takes precedence.
- Sample model: `Auftrag.Bearbeiter` → `Mitarbeiter`, a relationship without constraint (`tools/sample-db/06-clr-relations.sql`).

## [2.1.2] - 2026-10-05

### Changed
- C# model: the comparison with the database reads the column names of a whole schema in one query instead of three queries per table – for a model with 425 entities over a VPN that was several minutes.
- While the model loads, the model page and the status bar show the current step ("Baue das Modell (OnModelCreating)", "Lese die Spaltennamen (…)") with its running time; afterwards the model page lists how long each step took.

## [2.1.1] - 2026-10-05

### Fixed
- C# model: an entity mapped to a view (`ToView`) was reported as "Tabelle … gibt es nicht" when a naming convention also gave it a table name. EF Core queries the view in that case (the table only serves SaveChanges), so FerretSharp now matches the view first, with the view's column names, and counts such an entity once.

## [2.1.0] - 2026-10-05

### Added
- C# model (start of v3): link a connection to the .NET project with your DbContext ("C#-Modell" in the connection dialog). FerretSharp reads the EF Core model (EF Core 8 or newer) from the existing build – with your own conventions and value converters, without running your application's start-up code and without a database connection. It runs in a helper process with your project's runtime, EF Core and Oracle provider.
- Model page (status bar "C# · N Entities"): project, build, DbContext and EF Core version; "Neu laden" and "Neu bauen" (`dotnet build`); a hint when the source code is newer than the build.
- Comparison with the database: entities without table, properties without column, columns without property, names differing only in case – the drift after changing a table before its entity. Each with a link to the table.
- "Spalten" view: entity name, and per column its property, C# type and converter; enum members with their stored values as tooltip.
- `samples/FerretSharp.SampleModel`: an EF Core 8 sample project for the sample database (naming convention in code, own converters for J/N and enum codes); `tools/sample-db/05-clr-model.sql` adds the columns it needs.

## [2.0.0] - 2026-10-05

### Added
- Unlock a workspace of a "Schreibgeschützt" connection (Prod by default) for writing: via the READ-ONLY badge, "Freischalten …" in the status bar or the workspace's "⋯" menu. On Prod you confirm by typing the connection's name. Only that workspace is unlocked – the others stay protected by Oracle – and it is never saved: closing the workspace, disconnecting or reconnecting locks it again. "Sperren" locks it manually after asking to commit or discard open changes.
- An unlocked workspace is unmistakable: striped "PROD · FREIGESCHALTET" badge, open padlock on its workspace chip, "freigeschaltet" in the status bar. Its tabs reload on unlock, since they showed the read-only snapshot.
- LOB editor for CLOB, NCLOB and BLOB cells (double-click, Enter or "Inhalt öffnen …" in the context menu): the whole value, not just the grid preview. Texts up to 10 MB can be edited directly; any LOB up to 100 MB can be saved to a file or replaced from a file (text files as UTF-8, UTF-16 or Windows-1252), or set to NULL. BLOBs show a hex view and images (PNG, JPEG, GIF, BMP, WebP) as a preview. On locked workspaces the editor opens read-only – handy to read a long CLOB or save a BLOB.
- LOB changes are pending changes like cell edits (write, commit, undo, rollback); the concurrency check compares the whole value as it was when the editor opened.

### Changed
- Long values in SQL previews, error dialogs and logs are shortened (texts after 500 characters, binary values after 64 bytes, with their full length).

### Fixed
- Double-clicking a cell of a new row (pinned at the top) did not start editing in the app (since 1.9.0).
- The status bar no longer wraps into two cramped lines in narrower windows: entries stay on one line, connection, workspace, server version and schema are shortened with "…" (full text as tooltip), and server version and schema give way entirely when space runs out.
- The window cannot be made smaller than 960 × 560.

## [1.9.0] - 2026-10-05

### Added
- Editing on connections without "Schreibgeschützt" (badge BEARBEITBAR): double-click a cell or start typing, Enter checks the value (length, number, date, hex) and keeps the editor open with a message if it is invalid. "+ Zeile" adds a row at the top, Del (or the context menu) marks rows for deletion, "Ausstehende Änderungen verwerfen" reverts them.
- Changes are pending (yellow) until "Schreiben" (Ctrl+S) writes them into the workspace's transaction (blue): rows are then locked and still invisible to other workspaces and users until "Commit" (Ctrl+Shift+Enter, writes pending changes first; on Prod with confirmation). "Rollback" discards everything, "↶" takes back the last write, "SQL" shows the statements of the pending changes.
- Each write is all or nothing. Rows locked by another session are waited for up to 3 seconds (configurable in the settings), then a dialog explains the lock and offers to retry; the locking session is named if the user may read V$SESSION. If someone changed a value you edited in the meantime, a dialog shows load time, database and your value and lets you overwrite or drop your change. Rejected writes (constraint violations etc.) explain the Oracle error and leave everything pending.
- Status bar with the transaction age (warning after 10 minutes), pending/written counts and the buttons; a dot on tabs with changes.
- No silent loss of uncommitted work: closing a tab with pending changes asks; closing a workspace, disconnecting, switching or deleting the connection and quitting FerretSharp offer to commit or discard first.
- Not editable (tooltip explains why): views, tables without row key, virtual and identity columns, primary key values of existing rows, LOB/LONG and other special types.

### Fixed
- The SQL preview now closes with Escape right away.

## [1.8.0] - 2026-10-04

### Added
- Connections marked "Schreibgeschützt" (Prod by default) are now protected by Oracle itself: the workspace sessions run in a `SET TRANSACTION READ ONLY` transaction, so the database rejects any change (ORA-01456) – not only FerretSharp's own checks.
- On such connections the tab footer shows the data snapshot ("Stand 14:02:13"). Every new query (opening a tab, filter, sort, F5) gets current data; further pages of the same query stay in the same snapshot, so paging neither repeats nor skips rows while others change the table.
- If a snapshot can no longer read a table (changed or newly filled meanwhile, or the undo is too old), FerretSharp starts a new snapshot and repeats the query instead of showing an error.
- Status bar: "schreibgeschützt (Oracle)" for such connections; the READ-ONLY badge explains which protection applies.
- Transaction groundwork for editing (v2): transactions with savepoints, commit and rollback, and a single internal write path that accepts only INSERT/UPDATE/DELETE inside a transaction (never DDL). Nothing uses it yet.

## [1.7.0] - 2026-10-03

### Added
- Detail views next to "Daten": Spalten | Constraints | Indizes | Abhängigkeiten | DDL, below a header with the table comment, status, creation and last DDL time, row count of the optimizer statistics and tablespace. Views stay loaded per tab; F5 reloads them.
  - Spalten: column comments, VIRTUAL and DEFAULT ON NULL.
  - Constraints: primary/unique/foreign keys and check constraints with condition, ON DELETE rule and state (disabled, not validated, deferrable); the system NOT NULL checks stay with the columns.
  - Indizes: columns, function-based expressions, DESC, uniqueness, state (UNUSABLE, invisible); a hint lists foreign keys without a supporting index.
  - Abhängigkeiten: what the object uses and what uses it (views, packages, triggers, synonyms), with invalid ones marked.
  - DDL from DBMS_METADATA, with copy button (shown only, never executed).
- Invalid views and materialized views are red in the explorer; the tooltip explains what that means for each kind.
- Column comments as tooltips in the grid header and the column lists.
- `tools/sample-db/04-object-details.sql`: comments, check constraints, indexes, an invalid view and statistics for the sample database.

### Changed
- "Struktur" is now "Spalten"; keys and foreign keys moved to "Constraints".

## [1.6.0] - 2026-10-03

### Added
- "Zurück" after FK jumps: a tab opened by a jump shows "← <table>" in its toolbar; that button or Alt+Left activates the tab the jump came from (or the nearest open one further back if it was closed), Alt+Right goes forward again. The origin is saved with the workspace.
- Ctrl+F in the structure view filters the column table (same matching as the column search); Escape clears the filter.
- Keep-alive: sessions idle for a minute are pinged every 2 minutes, so a lost connection shows the reconnect banner at once instead of on the next click, and firewalls do not drop idle connections. Can be switched off in the settings ("Verbindung im Leerlauf prüfen").

### Changed
- When a table is open in several tabs (e.g. after FK jumps), the tab titles show a short form of their filters, e.g. "KUNDEN KUNDE_ID = 4711".

## [1.5.0] - 2026-10-03

### Added
- Ctrl+F (or "Spalte" in the tab toolbar) finds a column by name and jumps to it: the grid scrolls there, highlights the column and focuses its cell in the first visible row. The browser's own search could not find columns the grid had not rendered.

### Changed
- The column of a filter row is chosen in a search field instead of a drop-down: typing filters the columns (several words, underscores optional, e.g. "liefer ort" or "lieferort"), arrow keys choose, Enter or Tab takes the column, Escape keeps the previous one. "+ Filter" puts the cursor there right away.

### Fixed
- After switching a filter row to a column of another type, the operator list could show a different operator than the one actually used (e.g. "enthält" while filtering with "=").

## [1.4.0] - 2026-10-02

### Added
- Pin columns to the left of the grid: right-click a column header ("Spalte links anheften" / "Spalte lösen"), use the same entry in the cell menu, or drag a column into the pinned area. Pinned columns follow the primary key, which always stays pinned at the very left, and are saved per tab with the workspace.

### Changed
- The edge of the pinned area is drawn as a stronger line.

## [1.3.0] - 2026-10-02

### Added
- Ctrl+C in the grid copies the value of the focused cell, or the selected rows as a table (tab-separated with header, pastes into Excel) when several rows are selected. Text marked inside a cell is copied as usual.

### Changed
- "Wert kopieren" copies the full value instead of the shortened display text (long texts were cut after 1,000 characters and line breaks became ⏎; numbers no longer contain thousands separators).
- Shift+click in the grid no longer marks text across the cells.

## [1.2.0] - 2026-10-02

### Added
- App icon: "FS" monogram (F dark, S blue) on a light rounded tile, in the exe, title bar and taskbar. Generated by `tools/icon/New-AppIcon.ps1`.
- "⋯" menu on workspace chips with Umbenennen, Schließen and Neuer Workspace (like the menu of the connections). Double click, × and middle click still work.

## [1.1.1] - 2026-10-02

### Fixed
- Double click did nothing with a real mouse (renaming a workspace, connecting from the connections page): the WPF host passes the second mouse-down to the WebView twice, so the browser never raises a double-click event. Double clicks are now detected from the click count.
- Renaming a workspace selects the whole name, so typing replaces it.

## [1.1.0] - 2026-10-02

### Added
- Settings page (icon in the top bar) with the color scheme: System, Light or Dark – switches immediately, including the title bar, and is saved in `settings.json`. `--theme=dark|light` still overrides it for a session.

## [1.0.1] - 2026-10-02

### Fixed
- Primary and red (delete) buttons lost their background on hover, leaving the text unreadable (light text on the light hover color, dark text on the dark one).
- Red buttons in dark mode had poor contrast (white on light red, 2.8:1); they now use dark text (6.8:1).

## [1.0.0] - 2026-10-02

First release: read-only Oracle browser (v1).

### Added
- Export of selected rows (Ctrl/Shift multi-selection): copy as tab-separated table (pastes into Excel) or as INSERT statements, save as CSV (semicolon, UTF-8 with BOM) or as SQL script. INSERT scripts use exact Oracle literals and are never executed; LOB values that were only loaded as preview are left out with a warning.
- Error dialog for database errors with ORA code, message, the failing statement and its bind variables; bind values of Prod connections are masked there and in the log.
- Connection loss (killed session, idle timeout, network) is recognized: banner and status bar offer "Neu verbinden", which restores all workspaces, tabs and filters.
- Notices (export done, warnings) as toasts.
- Read-only guard: sessions refuse every statement that is not a plain query (no DML, DDL, PL/SQL or `FOR UPDATE`), backed by architecture tests.
- Solution scaffold (`FerretSharp.slnx`, .NET 10, central package management).
- Blazor Hybrid shell: thin WPF host with `BlazorWebView`, platform-neutral Razor UI library (`FerretSharp.UI`) with design tokens for light/dark, native title bar following the theme, `--theme=dark|light` override.
- Generic host with DI and Serilog file logging (`%APPDATA%\FerretSharp\logs`), global exception handlers.
- Unit test project and Oracle integration test project (Testcontainers, skipped without Docker).
- Connections: add/edit/delete Oracle connection profiles (host/port with service name or SID, or TNS alias with `TNS_ADMIN`), environment kind with color coding, read-only default for Prod, connection test showing duration, server version and ORA error codes.
- Connection groups (e.g. project/customer), connection switcher popover with search, collapsible groups and keyboard navigation (`Ctrl+Shift+O`), and a connections overview page with edit, duplicate (reuses the original's password) and delete with confirmation.
- Passwords are stored in the Windows Credential Manager, never in `connections.json`.
- Read-only `OracleSession` (pooling off, `V$SESSION` module/action/client info, serialized and cancellable queries).
- `--data-dir=<path>` redirects connections and logs to another folder.
- Connect/disconnect with progress, cancellation and an error view showing the ORA code; recently used connections in the switcher and on the overview page; red frame while a Prod connection is active.
- Schema explorer: tables, views and materialized views of the connection's schema with search and A–Z letter index; object list and foreign keys load on connect, column details lazily.
- Table structure view: columns with types, defaults, identity and PK/UK/FK markers, keys, row key, incoming and outgoing foreign keys with navigation.
- Data grid (AG Grid Community 34.3.1, vendored): tables open as tabs, rows load in blocks of 500 while scrolling, server-side sorting (multi-sort with Shift), German formatting, explicit NULL, CLOB preview, exact NUMBER(38), placeholders for unsupported types.
- TablePlus-style filter bar: per-column operators, German/ISO value parsing with validation, case-insensitive contains with literal `%`/`_`, whole-day date semantics, IN lists, enable/disable per row, `Ctrl+Enter` to apply, SQL preview with bind variables.
- Row count on demand (cancellable), `F5` reloads the grid.
- View and materialized view definitions (highlighted SQL) in the structure view.
- Synonyms: tables, views and materialized views of other schemas reached through private or public synonyms appear in the explorer (tag "SYN") and open like own objects; foreign keys of those schemas are loaded too.
- Workspaces per connection: chips in the top bar to create, rename (double-click), close (also middle-click), reopen and delete workspaces. Each open workspace queries on its own Oracle session (`V$SESSION` ACTION = workspace name); tabs, filters (including unapplied edits), sort order and scroll position are saved automatically and restored after a restart.
- Foreign key navigation: right-click a cell to jump to the referenced row or to the referencing rows (with counts, cancelled after 5 s), including composite keys and RAW(16)/GUID keys; every jump opens a new filtered tab. "Copy value" in the same menu.
- RAW columns can be filtered by hex value (`=`, `≠`, `in`).

### Fixed
- Sorting followed the Windows locale (`NLS_SORT=GERMAN`); sessions now sort and compare binary.
- Middle-click on a tab did nothing; it now closes the tab.
- A foreign key jump without referencing rows covered the whole context menu and swallowed clicks.
- Non-ASCII characters in a session's ACTION or CLIENT_INFO (e.g. a workspace named "Prüfung") made ODP.NET lose the connection (ORA-12537); they are now transliterated to ASCII.
