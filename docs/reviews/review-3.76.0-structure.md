# Tiefen-Review Struktur 3.76.0 (2026-12-08)

Auftrag des Nutzers (2026-12-08): ein Tiefen-Review der Struktur – Wiederverwendung, Schnitt der Klassen, Verteilung der Aufgaben – gezielt nach Hotspots statt flächig. Das Gesamt-Review hat dafür nur einen Agenten unter acht (RE), der lokale Doppelungen mit Aufwand S findet; die großen Schnitte sah bisher niemand an. Gesucht sind Umbauten, die künftige Pakete billiger und künftige Review-Befunde seltener machen, keine Umbauten um ihrer selbst willen. „Start without tag“: Das Review lief vor dem Release 3.76.0 auf dem Stand, den es veröffentlichen wird.

Ablauf wie `/complete-code-review`, mit zwei Abweichungen. Zuerst kam eine **Messung** in der Hauptsession (Anhang A). Danach lasen vier Agenten nach **Bereich** statt nach Thema, nur lesend, auf `5ee118d9` (`main` nach R10 und R11, vor dem Release 3.76.0):
- **SW** – Schreibweg und Workspace-Zustand
- **GC** – Grid- und Editor-Komponenten, ES-Module
- **SH** – Shell, Tabs, Dienste, Agenten-Weg in der UI
- **CQ** – Core-Querschnitt und Doppelungssuche über das ganze Repo

Jeder Agent hat zuerst seinen Bereich kartiert (Anhang B) und erst dann Vorschläge gemacht. Doppelte Vorschläge sind zusammengeführt (alle IDs genannt). **Nachgeprüft** heißt: von Hand im Code bestätigt; das gilt für jeden Vorschlag mit Nutzen „hoch“ und jeden M-Befund. **Nachgestellt** heißt: mit einem Test bestätigt, der nur für das Review existierte (SW, in einer eigenen Kopie, wieder entfernt).

**Woran ein Vorschlag gemessen wurde:**
1. **K1** – Er macht eine Regelzeile der Form „wer X tut, prüft auch Y“ überflüssig (Liste R1–R34, Anhang A.5).
2. **K2** – Er beseitigt die Ursache einer Klasse von Review-Befunden, nicht einen Befund.
3. **K3** – Er verkleinert den Änderungsradius: Ein neues Feature dieser Art berührt danach weniger Dateien.
4. **K4** – Er macht Logik ohne Rendern testbar.

Nicht gesucht: Aufteilen nur wegen der Zeilenzahl, Frameworks und Muster, die `CLAUDE.md` §3 ausschließt, Änderungen an den Invarianten aus §2, Umbenennungen ohne Nutzen.

**Stand:** Entscheidungen des Nutzers am Ende (vor Anhang A); Umsetzung als R12 (Branch `wp/r12-review-structure`, Protokoll `docs/work-packages/r12-review-structure.md`), Release 3.76.0. Umgesetzt: Teil B und A1–A21 sowie A23 (ohne den optionalen Slot); offen A22, A24–A30 (kein Schritt berührte den Bereich) und der Rest von B22 (Backlog, `docs/backlog/tests-tools.md`).

## Ergebnis in Kürze

Die Größe allein ist selten das Problem. Fünf Ursachen erzeugen den Großteil der Regelzeilen und der wiederkehrenden Befunde:

1. **Prüfungen, die jeder Aufrufer selbst macht, statt dass der Zustand sie erzwingt.** „Busy“ wird an 17 Stellen in 8 Dateien geprüft, mit vier Texten für denselben Grund. Der Schreibzustand eines Workspaces liegt in 8 Strukturen, eine Epoche an 9 Stellen, `Forget` muss 6 davon leeren (SW).
2. **Zwei Grids, ein Ablauf.** 23 der 45 Commits an `SqlResultGrid` haben auch `FerretGrid` geändert. Das Ergebnis-Grid hinkt seit 3.31 regelmäßig nach (GC).
3. **Die Tab-Art wird an ~14 Stellen in 9 Dateien abgefragt.** Eine neue Art berührt 9 Dateien, kein Test merkt eine vergessene Stelle. Öffner folgen still der *angezeigten* Verbindung (SH).
4. **Ein Ablauf in drei Kopien, die auseinanderlaufen:** Skriptlauf vorbereiten (Editor, Zellmenü, Agent), Filter → SQL und Filter → LINQ, Attribut und Fluent in `EntityCodeChanges` (CQ).
5. **Spiegelzustand, den eine Razor-Komponente pflegt:** `Shell.razor` gleicht Hub → Shell per Event ab, `TestApp` kopiert diesen Abgleich von Hand (SH).

Aus diesen Ursachen kommen auch die Fehler nebenbei (Teil B): Das Ergebnis-Grid liest ohne Abbruch (Ursache 2). Ein Öffner nach einem `await` landet in der falschen Verbindung (3). Skriptparameter aus dem Kopf und vom Agenten binden nie national, und LINQ trimmt CHAR bei „endet mit“ nicht, das SQL schon (4).

## Teil A – Vorschläge

Sortiert nach Nutzen zu Aufwand. Nutzen nach den Kriterien K1–K4; Aufwand S/M/L. Jeder Vorschlag besteht aus Schritten, die einzeln lieferbar sind.

### Billig und wirksam (S, Nutzen mittel bis hoch)

| # | IDs | Vorschlag | Nutzen | Aufwand |
|---|---|---|---|---|
| A1 | GC2, GC3, GC1 Schritt 1 | **Ergebnis-Grid lädt wie das Tabellen-Grid, Fähigkeiten als Flags.**<br>• `GridBridge` bekommt `PageLoads` und typisierte `RefreshAsync`/`ReloadAsync`/`SetSortsAsync`; `DisposeAsync` ruft vorher `Supersede`, `CallAsync` lehnt diese Namen ab. Damit fallen die vier Aufrufe von Hand weg (`FerretGrid.razor:474/485/496/1334`), und das Ergebnis-Grid bekommt Abbrechen, Ladepanel und Supersede (behebt B2).<br>• `GridOptions` bekommt Flags (`Edit`, `ScrollReport`, `SortReport`, `Form`, `HeaderMenu`, `Pinning`, `MarkColumns`) über `ForTable`/`ForResult`. `grid.js` liest nur diese, heute steuert `table` elf Stellen.<br>• Neuer `GridContractTests`: liest die `invokeMethodAsync`-Namen aus `grid.js` und prüft je Fähigkeit das passende `[JSInvokable]`. Heute bleibt ein fehlender Name still (`callFailed` → `console.debug`).<br>Grundlage: R19, R20; 3.44.0 B7, 3.54.0 B9; Fix 3.45.1/3.46.0. Risiko: `PageLoadsTests`; ein neuer `GridBridge`-Test mit Fake-`IJSRuntime`; Tastenwege nur im E2E.<br>Entfällt: **R19**, **R20** (bleibt eine Zeile „Fähigkeit = Flag + JSInvokable, Test prüft“). | hoch (K1, K2) – **nachgeprüft** | S |
| A2 | SW2 | **Ein Schreibversuch als Record (`WriteAttempt`), eine Fortsetzung.**<br>• `WriteAttempt(WorkspaceId, DuringCommit, RedoOf, Shown)` ersetzt 3–4 Einzelparameter durch `FlushCoreAsync` → `FlushTabAsync` → `KeyQuestionAsync`.<br>• `FlushProblem` und `KeyChangeQuestion` tragen den Versuch.<br>• Ein `ContinueAsync(attempt)` statt zweier Kopien der Weiche (`WorkspaceEditing.cs:401-412`, `.Keys.cs:108-118`).<br>• Ein Halt-Slot je Workspace statt zweier globaler Listen. Heute können Problem und Schlüsselfrage desselben Workspaces nebeneinander stehen (`DialogHost.razor:70-77`).<br>Grundlage: die Befundklasse „die Fortsetzung verliert ein Merkmal des Versuchs“ – 3.31 A14 (Redo schrieb alles), R11 A9 (`shown` verloren), Code-Review R11 #2 (eigener Flush galt als fremd). Risiko: `KeyChangeQuestionTests`, `WorkspaceEditingTests`. | mittel bis hoch (K2, K3) | S |
| A3 | CQ2 | **National und Bindtyp folgen dem Gebrauch, nicht einer gespeicherten Variable.**<br>• `SqlBinds.Bind` leitet National je Bind aus `BindUses` ab (welche Spalte wird verglichen). `SqlVariable.National` bleibt im JSON lesbar, wird aber ignoriert.<br>• `OracleTypes.BindTypeOf(dataType)` ersetzt `OracleTypeMapper.BindType` (`:149-165`) und die Ternärform in `QueryBuilder.cs:695`.<br>Grundlage: National wird heute an vier Stellen gesetzt, an zwei fehlt er (B3); R24 ist eine Regel gegen genau diese Streuung. Risiko: `SqlBindsTests`, `QueryBuilderTests`, `ScriptTargetsTests`. Die Wirkung zeigt sich nur mit einem Nicht-Unicode-Zeichensatz, der Testcontainer ist AL32UTF8 – dort nur den `OracleDbType` am Parameter prüfen.<br>Entfällt: **R24** zweiter Teil („national binden überall …“). | hoch (K1, K2) – **nachgeprüft** | S–M |
| A4 | SH6 | **Verbinden nimmt immer das gespeicherte Profil.** `WorkspaceLifecycle.ConnectAsync` schlägt das gespeicherte Profil selbst nach (`Saved(profile)`); die vier Nachschlag-Kopien in `WorkspaceLifecycle.Connections.cs` (`:57, 87, 107, 148`) fallen in diese eine Methode. Behebt B7. Risiko: `WorkspaceLifecycleTests`.<br>Entfällt: **R27**. | mittel (K1, K2) – **nachgeprüft** | S |
| A5 | GC6 | **Basis für die Zelleditoren in `grid.js`.** `startKeyOf(eventKey)` wird reine Funktion in `cellTyping.js` (in node testbar). Dazu ein gemeinsames `commit(value, fill)`: `fillAll` → `validateEdit` → `stopEditing` oder Fehler. Heute steht es dreimal: `FerretSelectEditor.commit:357-366`, `FerretFlagsEditor.commit:525-535`, inline in `FerretCellEditor:280-291`. Grundlage: `small-enum-editor-typing.md` (zwei Editoren verloren die Taste), WP-59. Risiko: `tests/js/cellTyping.test.mjs`; AltGr nur mit echter Tastatur.<br>Entfällt: **R21**. | mittel (K1, K3, K4) | S |

### Die großen Hebel (M, Nutzen hoch)

| # | IDs | Vorschlag | Nutzen | Aufwand |
|---|---|---|---|---|
| A6 | SW3 | **Der Tracker lehnt selbst ab, solange sein Workspace schreibt (`WriteGate`).**<br>• Core-Typ `WriteGate` je Workspace, den jeder `ChangeTracker` des Workspaces bei der Anlage bekommt.<br>• Nutzerseitige Mutationen lehnen bei gehaltenem Gate mit **einem** Text ab: `SetValue`, `SetContent`, `AddRow`, `Delete`, `SetCells`, `Revert`, `DiscardPending`, `UndoEdit`/`RedoEdit`, `AllOrNone`, `Restore`. Schreibseitige Methoden bleiben offen (`MarkFlushed`, `UndoFlush`, `Adopt`, `Clear`, `ForgetFlushed`).<br>• `WorkspaceEditing` hält das Gate für jeden Lauf.<br>• `TableTab.Changes` bekommt einen privaten Setter, `TableTab.TrackerFor(details)` legt an und prüft „gleiche Spalten“. Heute entsteht der Tracker an 7 Stellen (`FerretGrid.razor:126, 586, 590`, `TableTab.cs:622, 641`, `WorkspaceLifecycle.Agent.cs:218`, `.TimeTravel.cs:227`).<br>• Je Workspace, nicht je Tracker: Ein Tab, den Agent oder Restore während eines Commits öffnet, bekäme sonst einen freien Tracker (vgl. 3.31 A3).<br>Grundlage: R1; 17 Prüfstellen in 8 Dateien, eine davon vergessen (B12); vier Texte `Grid_WriteRunning`, `Editing_Busy`, `Restore_Busy`, `AgentProposal_Busy`. Befunde: 3.31 A3, Schreibweg A3/A14, WP-78, WP-99 M3, 3.75 C2 (diese Prüfungen wurden nie getroffen). Risiko: Core `EditingTests`, `CellFillTests`, `UndoRedoTests`, `DataRestoreTests`, `KeyChangeTests`; UI `GridEditingTests`, `AgentWindowTests`, `TimeTravelTests`, `WorkspaceLifecycleTests`, `WorkspaceEditingTests`. Das sichtbare Sperren im Grid prüft nur das E2E.<br>Schritte: Gate und Prüfung im Tracker mit Tests → `WorkspaceEditing` hält das Gate → Nachher-Prüfungen streichen, vier Texte zu einem → `TrackerFor`.<br>Entfällt: **R1** größtenteils (`ui-state.md:29` „Wer ausstehende Änderungen anlegt, prüft `Editing.IsBusy` vorher und nach dem letzten `await` …“) und der entsprechende Teil in `mcp.md`. Es bleiben Tab schließen und Neuverbinden. | hoch (K1, K2, K3, K4) – **nachgeprüft** | M |
| A7 | SW1 | **Schreibzustand je Workspace als ein Objekt, Lauf-Ticket statt Epoche.**<br>• `WorkspaceWrites` hält Läufe, Entscheidungen (Überschreiben, bestätigte Schlüssel), den Halt aus A2 und den Grid-Verlauf; `GridWriteHistory` bleibt als Typ. Heute sind es 8 Strukturen in `WorkspaceEditing`.<br>• `SessionReset` **ersetzt** das Objekt, `Forget` entfernt es; Objektidentität ersetzt die Epoche (heute an 9 Stellen).<br>• `TryBegin(workspace, WorkKind)` liefert einen `WriteRun` (`Stale`, `Budget(TimeSpan)` statt `SetCounting`) oder einen Grund. Die Matrix „Art × was läuft (Schreiben / Statement / Export / DDL)“ steht an einer Stelle; `StatementRunner.WriteAsync`/`PlSqlAsync`/`DdlAsync` nutzen sie (behebt B13).<br>Grundlage: 3.31 A13, A31, R4b, 3.40 A1, 3.44 A1/A2, `small-pk-edit` 4/12, R11 A13; B10, B11, B13. `WorkspaceEditing` hat 41 Commits und die meisten Befund-Nennungen (Anhang A.3). Risiko: `WorkspaceEditingTests` (35), `KeyChangeQuestionTests`, `StatementRunnerTests`, `WorkspaceLifecycleTests`, `GridWriteHistoryTests`, `LockedWorkspaceTests`, `DdlRunTests`. „Session trennen“ über eine echt stille Strecke prüft nur das E2E (den Core-Teil `SilentPathTransactionTests`).<br>Schritte: Dicts hineinziehen, `Forget` → `Remove` → Identität statt Epoche, `Stale` auch nach Commit/Rollback/Undo → `TryBegin` mit Matrix, DDL als Art → `Budget`.<br>Entfällt: **R7** (`ui-state.md:32`, Teil „verschiebt `Work.Started` um sein Budget“). | hoch (K1, K2, K3, K4) – **nachgeprüft** | M |
| A8 | SH3, SW4 (Teil) | **Öffner mit ausdrücklichem Ziel-Workspace, Ersetzen nur über eine Prüfung.**<br>• Jeder Öffner nimmt den Workspace; `OpenTableIn` wird der einzige Weg. Die Varianten, die still der angezeigten Verbindung folgen, entfallen; `Shell.OpenTable(` steht heute 19×.<br>• Ein Prädikat `CanReplace(tab)` (keine Zelleingabe, kein `HasTypedValues`) prüft jedes Ersetzen eines Vorschau-Tabs: `Jump`, `Bring`, `GoToTrailLink`. Heute prüft `Bring`, `Jump` nicht (B14).<br>• Danach ein ArchitectureTest, der `Shell.OpenTable(` in `Components/` verbietet.<br>Grundlage: R3 gibt es nur, weil der Standard falsch ist; B5 bricht ihn trotz Regel. R4; Review WP-78 (Änderungen in falscher DB), WP-90. Risiko: `ShellStateTabsTests`, `Tabs/Preview`, `PendingOpenTests`; Klickwege mit mehreren Verbindungen nur im E2E.<br>Schritte: `CanReplace` in `Jump` (behebt B14) → `OpenTableIn` auf allen `await`-Pfaden (behebt B5) → `OpenTable(summary)` `[Obsolete]` → entfernen + Test.<br>Entfällt: **R3**; **R4** bis auf einen Verweis. | hoch (K1, K2, K4) – **nachgeprüft** | M |
| A9 | SH1 | **Die Tab-Art an einer Stelle.**<br>• `WorkspaceTab` bekommt virtuelle Member `Caption`, `Icon`, `KindClass`, `Tooltip`, `Handles(TabCommand)`, `StopWork()`, `IsVanished(SchemaCache)`, `ListedIn`. TabBar (22 Typprüfungen), DialogHost:224 und `ShellActions` (Listen `:54-63`) lesen daraus.<br>• Wiederherstellen über eine Registry `TabState → Fabrik` statt der If-Kette `ShellState.Tabs.cs:1206-1246`; `TabState` in Core bleibt unverändert.<br>• Zuletzt und optional: `ViewType` + `DynamicComponent` statt der If-Kette in `Shell.razor:104-139`.<br>• Ein Test per Reflection: Jede konkrete Unterklasse hat Caption, Icon und ViewType. Heute prüft `TabCaptionTests` 5 von 9 Arten.<br>Durchgang: Eine neue Art (Beispiel `GrantListTab`, WP-71) berührt heute 9 Dateien und ~14 Switch-/`is`-Stellen. Danach Klasse + View + Fabrik, 3–4 Dateien.<br>Grundlage: WP-38-Review (Palette und Views liefen auseinander), Caption-Fix R5b, B9 (`CloseAllTabs` ohne `StopWork`), B20 (tote CSS-Klassen), B21. Risiko: `ShellActionsTests`, `Tabs/*` (~70), `ShellStateTabsTests`, `TabCaptionTests`, `DockTests`; der DynamicComponent-Schritt nur im E2E.<br>Schritte: Beschriftung und Icon → `Handles` → `StopWork`/`IsVanished`/`ListedIn` → Registry → (DynamicComponent).<br>Entfällt: keine geschriebene Regelzeile, aber die stille Pflicht „neue Art an allen Stellen nachziehen“ wird Compiler- bzw. Test-Pflicht. | hoch (K2, K3, K4) – **nachgeprüft** | M |
| A10 | SH2 | **`WorkspaceTabs` hält seine Invarianten selbst.**<br>• `Tabs` wird `IReadOnlyList`, `ActiveTab` bekommt einen privaten Setter; heute ist `public List<WorkspaceTab> Tabs` frei veränderbar.<br>• `Insert` (Gepinnte zuerst; die Regel steht heute viermal), `Replace`, `Remove(tab, remember)` mit `StopWork`, `Clear`, `Move`, `Pin`, `Activate`. `Activate` setzt `Visited` zentral, heute 32× von Hand in `ShellState.Tabs.cs`.<br>• `ShowTab`/`ActivateTab`/`SelectInWorkspace` fallen auf eine Methode zusammen.<br>Grundlage: B9; 3.44.0 B9 wollte die Datei verkleinern, R7 lagerte nur aus, danach wuchs sie von 600 auf 1248 Zeilen. Risiko: gering; `Tabs/CloseTab`, `CloseTabs`, `Preview`, `Reopen`, `Pinned`, `Move`, `AgentWindowTests`. Passt vor A9. | mittel bis hoch (K2, K3, K4) – **nachgeprüft** | S–M |
| A11 | CQ1 | **Ein Baustein „Skriptlauf vorbereiten“ (`ScriptRun.Prepare`).**<br>• Eine Core-Funktion übernimmt Namensabgleich (mit `:`), Null-Typ, Listen-Expand mit den übrigen Parametern, das Anlegen der Variablen und National (mit A3).<br>• Zellmenü (`ScriptTargetRun.Of:30-90`), Agent (`AgentToolbox.Scripts.cs:86-123`) und Editor (`SqlScriptPlan:40-75`) werden Aufrufer. Freigaben, Grenzen und Meldungen bleiben beim Agenten, „remembered“ und Nachfragen beim Editor; Ablehnungen kommen als Codes zurück.<br>Grundlage: Die drei Kopien laufen schon auseinander (National, Null-Typ nur im Agenten, `TrimStart(':')` nur im Agenten). Befundklasse „Agentenweg vergessen“ (3.75 D3). Risiko: `ScriptTargetsTests`, `ScriptHeadersTests`, `SqlBindsTests`, `SqlScriptPlanTests`, `AgentToolboxTests`; Zellmenü mit Mehrfachmarkierung nur im E2E.<br>Entfällt: **R29** (`user-files.md:22` „Wer Kopf, Analyse oder Binds ändert, ändert auch diesen Weg“); `mcp.md` „SQL-Skripte (M3)“ schrumpft auf die Freigaberegeln. | hoch (K1, K2, K3, K4) – **nachgeprüft** | M |
| A12 | SW5 | **Schlüsselbuch aus dem `ChangeTracker` lösen (`RowIndex`).** Eine interne Klasse hält `_byKey`, `_newRows`, `_displaced`, `_movedFrom`. Nach außen nur `Place`, `Vacate`, `Rekey`, `Keep`, `Release`, `KeyNow`, `Find`, `IsTracked`, `All`. Wertschichten, Operationen, Verlauf und Restore bleiben im Tracker.<br>Grundlage: `_byKey` steht 27× direkt im Tracker. Geschrieben wird es auch außerhalb von `Place`/`Vacate` (`Keep :1127/1131`, `Forget :1139`, `Clear :975`, `ForgetFlushed :997/1003`); die Regel hält der Code selbst nicht, und genau dort entsteht B1. Befunde: `small-pk-edit` 3/5/11, R11 A11, WP-94. Risiko: `KeyChangeTests`, `EditingTests`, `UndoRedoTests`, `DataRestoreTests`, `CellFillTests`, `FormCursorTests`; dazu ein neuer Invariantentest (jede Änderung genau einmal in `All`).<br>Entfällt: `oracle-transactions.md` „`_byKey` nur über `Place`/`Vacate` belegen …“ – wird Doc-Kommentar der Klasse. | mittel bis hoch (K1, K2, K4) – **nachgeprüft** | M |
| A13 | CQ4 | **Facetten-Sicht in `EntityCodeChanges`, dazu `ProjectStyle`.**<br>• Je Property eine Liste `Facet { Kind: Length/Precision/StoreType/Required/ColumnName, Attribute?, FluentCall?, Span }`, gebaut mit **einer** Attributschleife (heute viermal: `:226, 343, 438, 481`). Ein Durchgang entscheidet je Facette einmal und schreibt je Spanne genau einen Edit. `Retype` und `Adjust` stimmen sich dann nicht mehr über Flags ab (`rewritten`, `lengthGone`, `precisionGone`, `tooSmall`).<br>• `ProjectStyle` aus einem Scan (nullable refs, Konvention, `[Column]`-Nutzung, globale Usings, file-scoped). Heute ist das verstreut: `EntityCodeChanges:58/448/828`, `NewEntityCode:99`, `CodeScan:322`, `PropertyCode:72`, `EntityCode:125`.<br>Grundlage: drei Review-Durchgänge in WP-104 zur Abstimmung Retype/Adjust. **Achtung:** 3.70 hat `EntityCodeChanges` bewusst nicht geschnitten; das hier ist ein Wechsel der Datenform, kein Schnitt nach Größe (Frage 5). Risiko: `EntityCodeChangesTests`, `EntityCodeChangeAttributeTests`, `NewEntityCodeTests`, `EntityCodeTests`, `PropertyCodeTests`, `ModelDriftTests`.<br>Schritte: `ProjectStyle` (S) → Facetten lesend für `Adjust` → `Retype`, Flags weg → ein Edit je Spanne erzwingen.<br>Entfällt: `code-edit.md` „`Retype` und `Adjust` teilen sich die Aufrufe“, der größte Teil von „Eine Spanne nur einmal anfassen“; die `[Column]`-Zeile wird eine Eigenschaft von `ProjectStyle`. | hoch für CodeEdit (K1, K2, K3) – **nachgeprüft** | M |
| A14 | SH4 | **Shell-Steuerung als State-Klasse.** Aus `Shell.razor @code` (686 Zeilen, 117 Commits) wandern in `State/Shell/ShellController`:<br>• der Aufbau von Editing/Lifecycle/AfterConnect/Reconnect (`:391-475`)<br>• die ~12 Event-Abos und der Abgleich Hub → Shell (`OnHubChanged :763-793`, `OnScopeChanged :820-845`)<br>• `ExitGuard`, die Übernahme nach Crash-Reload und `Dispose`<br>`TestApp` nutzt **dieselbe** Klasse statt der Handkopie (`TestApp.cs:146-160`, „what Shell.razor does on events“). Das deckt auch den unbestätigten Vorschlag in `app-host.md`.<br>Grundlage: vier Start-Fixes in der Historie; `ShellTests` hat einen Test; jeder UI-Test mit Verbindung läuft über die Kopie. Risiko: mittel; echter WebView-Reload und Exit-Guard nur im E2E. | mittel bis hoch (K2, K4) – **nachgeprüft** | M |
| A15 | GC1 (Rest) | **Ein Kern für Tabellen- und Ergebnis-Grid.**<br>• `State/Grid/GridPages`: Blöcke, `PageLoads` und Zählstand; `TableTab` hält den Zählstand als einen Wert.<br>• `TableGridColumns.Of` (heute `FerretGrid:164-197`), die Lookups der Zelleditoren (`:645-705`, darin B17) und die Redraw-Mengen (vier Varianten) nach State, mit Tests.<br>• `GridFormActions` für Formular-Taste, Vergleich, Öffnen, Schließen (behebt die Drift B16).<br>• Eine abstrakte `GridBase : FerretComponent` trägt die gemeinsamen `[JSInvokable]` (Auswahl, Fokus, Kopieren, Kontextmenü, Markierung nachlesen, Anzeigenamen, Kopfzeilen) und `GetRows` als Template-Methode.<br>Grundlage: 23 von 45 gemeinsamen Commits; Doppelungstabelle in Anhang B.2. Die Befundklasse „Ergebnis-Grid hinkt nach“: 3.31 A20, 3.40 A29, Review R8 (`_closing`), WP-73 (Pins), WP-81 (Status), B2. Risiko: Für `FerretGrid`, `SqlResultGrid` und `TabView` gibt es keine bUnit-Tests; JSInvokable auf einer Basisklasse prüft nur das E2E – deshalb zuerst A1 mit dem Vertragstest.<br>Schritte: (A1) → `GridFormActions` → Spalten/Lookups/Redraw nach State → `GridBase` → Anzeigenamen in die Basis. | hoch (K2, K3, K4) – **nachgeprüft** | L (in Schritten S–M) |

### Nutzen mittel

| # | IDs | Vorschlag | Aufwand |
|---|---|---|---|
| A16 | GC4 | **Der Status gehört dem Ergebnis-Grid.** `SqlResultGrid` hält `Status` samt Ereignis, `ResultFooter` liest daraus. Ein `ResultPane` ersetzt den doppelten Block in `SqlView:202-210` und `LinqView:158-174`; alle `_grid = null` entfallen (behebt B15). Neue Ergebnis-Stellen (Agent, Rollout-Vorschau) nehmen die Pane. Entfällt: `ui-grid.md:16` zweiter Satz (Status nur verwerfen, wenn das Grid neu aufgebaut wird). bUnit für `ResultPane` angemessen. | S–M |
| A17 | CQ3 Schritte 1–2 (+ K3) | **Filter → SQL und Filter → LINQ entscheiden die Semantik einmal.** Zuerst nur:<br>(1) Tagesbereich als `FilterDate.Range` an allen Stellen – heute `QueryBuilder.cs:621-657` und `Add(FilterDate)`, `LinqFilter.cs:337-360` und `:367-438`.<br>(2) `Like` mit `trimPadding` für CHAR (behebt B4).<br>Der volle Zwischenbaum (`Range`, `Like`, `NotEqualsOrNull`, `In`, `Not`) erst, wenn ein neuer Operator kommt (M–L). Grundlage: Invariante §2 „1:1 in LINQ übersetzbar“ hält heute nur der Integrationstest `LinqFilterGroupTests`. SQL-Text muss byteweise gleich bleiben (`QueryBuilderTests*`). | S (Schritte 1–2) |
| A18 | SH5 | **Aktionen als Tabelle: verfügbar und ausführen an einer Stelle.** `ShellCommands` mit `Unavailable(ctx)` und `Run(ctx)` je `ShortcutAction` ersetzt `Shell.RunAction` (`:613-730`) und den `ShellActions`-Switch; doppelte Guards (`:647`, `:671`) entfallen. Die Seitennavigation (`:861-921`, `_pageBefore`) wandert nach `ShellState`. Ein Test „jede Aktion hat `Run`“ ersetzt den stillen No-op. Entfällt: **R17** Teil „global in `Shell.OnShortcut`“. | S–M |
| A19 | SH7 | **Einstellungszeile aus dem Katalog.** `SettingsRow`/`SettingsChoice` nehmen nur den `Key`; Label, Hint, `HideClass` und `data-key` kommen aus `SettingsCatalog.Entries`. Ein gemeinsames `UpdateSettingsAsync` ersetzt die zehn privaten Kopien. Ein bUnit-Test prüft: Jeder `SettingKey` erscheint genau einmal auf der Seite. Heute stehen ~33 Handzeilen gegen ~29 Katalogzeilen, die Texte doppelt. Entfällt: **R16** bis auf „Key in den Katalog“. | S–M |
| A20 | SW4 | **„Gelesene Zeilen als ausstehend übernehmen“ einmal.** `AcceptAgentProposalAsync` (`WorkspaceLifecycle.Agent.cs:147-229`) und `RestoreAsync` (`.TimeTravel.cs:158-263`, die längste Methode der UI-State-Klassen) haben dasselbe Gerüst. Daraus wird `PendingImport.RunAsync`: lesen mit Grenze und Abbruch → erneut prüfen → Tab im Workspace → Tracker → anwenden → Reload. Die Kopien weichen schon ab: Nur Restore aktiviert den Workspace, nur der Agent hat eine Zeitgrenze (Frage 6). Damit lässt sich Backlog-Zeile 19 (kein „Session trennen“) einmal lösen. Risiko: `AgentWindowTests`, `TimeTravelTests`, `DataDiffTests`. | S–M |
| A21 | CQ5 | **Gemeinsames Gerüst für Direktivzeilen.** `DirectiveLines.Read(text)` mit **einer** Zeilentrennung und **einem** Regex. Heute ist der Regex identisch in `ScriptHeader.cs:553` und `AuditTemplates.cs:464`, die Zeilentrennung aber verschieden: `ScriptHeaderHelp.Lines` trennt auch NEL, LS, PS, FF, Audit nicht. Dazu ein `LineError` statt `ScriptHeaderError`/`AuditTemplateError` und das Namensmuster als Konstante (heute fünf Textkopien). Macht das Backlog-Paket „Hover und Marker für Audit-Vorlagen“ (`backlog.md:148`) billiger. Parser bleiben linear (3.44 DB12). | S–M |
| A22 | GC5 | **Lauf-Klammer und Ergebnis-Abbildung von SqlView/LinqView als State.**<br>• `RunSlot` mit synchronem `TryStart()`, das die Vorbereitung abdeckt, dazu `Begin(phase)`, `Token`, `Cancel`, `End`.<br>• `SqlRunOutcome.Apply` aus `SqlView.RunOneAsync:881-936`.<br>• `SqlScriptEnd.Of` für den Stopp-Hinweis.<br>LinqView prüft `_running` heute vor zwei `await`s (`:421`). Grundlage: Kommentar `SqlView:354-357` (zweiter Start führte DML doppelt aus), E2E WP-94. | M |
| A23 | SH8, SW (Überschneidung) | **Dialoganfragen an den Workspace binden.** `RequestUnlock(workspaceId)` zeigt den Workspace selbst (heute von Hand, z. B. `RolloutDialog.razor:441-442`). Optional: die ~14 Bestätigungen des Lifecycle als **ein** Slot (geschlossene Record-Hierarchie); dann entfällt die Handliste `CancelConfirmation` (`WorkspaceLifecycle.cs:215-220`, 8 Felder von Hand). Entfällt: **R5** Teil „vorher `Hub.ShowWorkspace`“. | S (Unlock) / M (Slot) |
| A24 | GC7 | **`create`-Closure in `grid.js` zerlegen.** `rowSelection(api)` (`:813-937`), `cellMarks` (`:689-711`, `:939-1139`) und ein reines `gridKeys.js` mit `keyActionOf(e, ctx)` (`:1143-1329`), in node mit einem Fake-`api` testbar. JS bleibt dünn: Werte, Füllen und Einfügen entscheidet weiter .NET. Grundlage: 69 Commits; die Tastenbefunde wurden meist erst im E2E gefunden. | M |

### Nutzen gering oder nur bei Gelegenheit

| # | IDs | Vorschlag | Aufwand |
|---|---|---|---|
| A25 | GC8 | `MonacoEditor.TryReplaceTextAsync(expected, text)`: ersetzt nur, wenn der Editor noch den alten Text hält. Sechs Aufrufer in SqlView, `SqlView.Scripts.cs` und LinqView. Entfällt: **R22** erste Hälfte. | S |
| A26 | GC9 | `pointerdown`-Capture beendet eine Zelleingabe außerhalb des Grids, bevor der Klick ankommt. Entfällt: **R18** zur Hälfte. **Verdacht:** Ob die Nachricht JS → .NET vor dem Blazor-Klick ankommt, ist nur mit echter Maus zu klären. | S |
| A27 | SW6 | `OracleDataEditor.InOwnSavepointAsync(prefix, body)` statt vier Kopien des Savepoint-Gerüsts (Flush, Copy, PL/SQL, Execute). R11 C8 war genau eine Abweichung zwischen diesen Kopien. | S |
| A28 | CQ7 | `OracleLiteral.Of(value, column)` für `QueryBuilder.Literal` (`:723`) und `InsertExport.Literal` (`:98`). **Rückfall** gegenüber 3.31 B12 (mit WP-69 kam die zweite Stelle wieder). | S |
| A29 | CQ6 | `SharedUserJsonFile<T>` für `DisplayColumnSource` und `ReportExceptionSource` (fast zeilengleich, je vier resx-Sätze). | S |
| A30 | SH (Kleinkram) | • **R8:** `RolloutDialog.razor:219-225` und `SubgraphCopyDialog.razor:136-141` kaskadieren von Hand → ein `ConnectionScopeView Scope=…` macht `ui-state.md:34` letzten Satz überflüssig.<br>• **R10:** `TableTab.FilterRows` als `IReadOnlyList` → der Compiler ersetzt `ui-state.md:22`.<br>• **Dienstliste einmal:** App, TestApp, `ConnectionScope` und `ConnectionServiceInjectionTests` nutzen eine Liste (heute fünf Stellen).<br>• **R34:** ArchitectureTest gegen `_ =` in `Components/`.<br>• **R6:** ein Token je Verbinden an `ActiveConnection` (nicht ausgearbeitet). | je S |

## Teil B – Fehler nebenbei

Schwere: **S** falsche Daten, Datenverlust, Sicherheitslücke, Hänger · **M** falsches Verhalten in realistischen Fällen oder klare Wartungslast · **K** Kleinkram. Keiner ist S.

### Mittel

| # | IDs | Ort | Befund | Sicherheit |
|---|---|---|---|---|
| B1 | SW F1 | `Core/Data/ChangeTracker.cs:955-966` (`AllOrNone`) → `:1047` (`Apply`) → `:1127` (`Keep`) | **Ein gescheiterter Agentenvorschlag verschiebt das Schlüsselbuch.**<br>1. Zeile 3 löschen, bei Zeile 1 den PK auf 3 ändern, Ctrl+S: Die Löschung wandert nach `_displaced`, `_byKey[3]` ist die verschobene Zeile.<br>2. Einen Agentenvorschlag für dieselbe Tabelle annehmen, der an einer Zeile scheitert.<br>3. `AllOrNone` wendet alle alten Zustände wieder an, `Keep` setzt `_byKey[3]` auf die Löschung.<br>Folgen: Das Grid zeigt die Zeile als gelöscht, Bearbeiten wird abgelehnt, `Adopt` übernimmt die gespeicherten Werte nicht, die Übersicht nennt die Löschung doppelt. Die DB bleibt richtig (Savepoints).<br>Vorschlag: In `AllOrNone` nur geänderte Zustände anwenden, `Apply` nach der Regel von `Place`; mit A12. | **nachgestellt** (SW, Core-Test in eigener Kopie); Weg nachgeprüft |
| B2 | GC F1 | `UI/Components/Sql/SqlResultGrid.razor:248`, `:491-493`; `wwwroot/js/grid.js:1399` | **Das Ergebnis-Grid liest spätere Blöcke ohne Abbruch.** Spätere Blöcke und der DB-sortierte erste Block lesen mit `CancellationToken.None`, ohne `PageLoads`: kein Abbrechen, kein Ladepanel, kein Supersede, Dispose bricht nicht ab. Beispiel: Eine Abfrage braucht 40 s je Seite (OFFSET führt sie neu aus), der Nutzer scrollt auf Zeile 600 und schließt den SQL-Tab. Ein F5 in einem Tabellen-Tab desselben Workspaces wartet hinter dem Session-Gate. Das ist der vor 3.45.1 im Tabellen-Grid behobene Fehler. Vorschlag: A1. | nachgeprüft |
| B3 | CQ M1 | `Core/Scripts/ScriptHeader.cs:474, 491`; `UI/Components/Sql/SqlView.razor:645`; `Core/Agent/AgentToolbox.Scripts.cs:117, 121`; `Core/Scripts/ScriptTargetRun.cs:80` | **Skriptparameter aus dem Kopf und vom Agenten binden nie national.** `AddTo` legt Variablen ohne National an, `Apply` setzt bei Typwechsel `National = false`, und die Vorschläge der UI gelten nur für neue Binds. `run_script` setzt National nie, das Zellmenü nur für den Zielparameter. Folge auf einer DB mit Nicht-Unicode-Zeichensatz bei einer NVARCHAR2-Spalte: Zeichen außerhalb des Zeichensatzes werden zu „?“, der Filter findet nichts oder Falsches (wie 3.40 A18). Vorschlag: A3. | sicher im Code; Wirkung hängt vom Zeichensatz ab |
| B4 | CQ M2 | `Core/ClrModel/CodeGen/LinqFilter.cs:299` gegen `Core/Query/QueryBuilder.cs:584-586` | **„Endet mit“ auf CHAR trimmt in LINQ nicht.** Das SQL nimmt `RTRIM` (3.31 A32), der erzeugte LINQ-Code `x.ToUpper().EndsWith("AB")`. Der Grid-Filter findet `'XAB  '` in CHAR(5), LINQ-Code und Konsole wohl nicht – abhängig davon, wie der Oracle-EF-Provider `EndsWith` übersetzt. `LinqFilterGroupTests` deckt den Fall nicht ab. Vorschlag: A17 Schritt 2 bzw. `.TrimEnd()` bei `IsFixedChar`, mit einem Integrationsfall. | sicher im Code; Ergebnis Verdacht |
| B5 | SH F1 | `UI/Components/Ddl/TableDesigner.razor:575` (`OpenCreated`, nach dem DDL-`await` aus `:487`/`:751`) | **Der Designer öffnet die neue Tabelle in der angezeigten Verbindung** (`Shell.OpenTable`, bricht R3). Wechselt der Nutzer während CREATE TABLE Verbindung oder Workspace, öffnet der Tab dort, samt `Designer = rest` und `Rollout`. Bei Klonen (gleicher Owner und Tabelle auf Test und Prod) liefen übrige DDL bzw. der Rollout aus dem falschen Tab. Vorschlag: `OpenTableIn(created.WorkspaceId, …)`; A8. | Weg nachgeprüft; Folgeschaden Verdacht |
| B6 | SH F2 | `UI/Components/Schema/Explorer.razor:269-288` (`ShellKey`), `:560-562` (`IsOpen`) | **Versteckte Explorer rendern bei jedem Tabwechsel neu.** Beide lesen `Shell.Tabs`/`Shell.ActiveTab` der **angezeigten** Verbindung. Jeder Tabwechsel ändert den Key aller gemounteten Explorer; bei 12+ Verbindungen rendern alle versteckten komplett neu, und ihr „offen“ zeigt die Tabs der falschen Verbindung. Vorschlag: `ActiveWorkspaceOf(Scope.Id)`. | nachgeprüft; Kosten nicht gemessen |
| B7 | SH F3 | `UI/Shell.razor:237-248`; `WorkspaceLifecycle.Connections.cs:17-40` | **„Erneut versuchen“ verbindet mit dem alten Profil.** `failed` ist `Active.Profile`, und `ConnectAsync` schlägt das gespeicherte Profil nicht nach. Ablauf: Verbindung scheitert, „Bearbeiten“, Adresse korrigieren, das Angebot zum Neuverbinden ablehnen, „Erneut versuchen“ → alte Adresse bzw. alter User. Bricht R27. Vorschlag: A4. | nachgeprüft |

### Klein

| # | IDs | Befund |
|---|---|---|
| B8 | SW F5, SH F6 | `DialogHost.razor:160`: Die Prod-Bestätigung des Commits nennt `Active.Profile` (die angezeigte Verbindung), Redo dagegen `Hub.ScopeOf(…)` (`:180`). Commit aus einem Hintergrund-Workspace → falscher Verbindungsname neben „Commit auf Prod“ (Verdacht; Code nachgeprüft). → `Hub.ScopeOf(commitTabs)`. |
| B9 | SH F4 | `ShellState.Tabs.cs:1017-1026`: `CloseAllTabs` (Fehlergrenze der Leiste) leert die Liste ohne `StopWork` – ein laufender Datenvergleich läuft weiter und ist nicht mehr abbrechbar (nachgeprüft). → A10. |
| B10 | SW F2 | `WorkspaceEditing.Undo.cs:125-132`: Wird die Session während eines Redo aufgegeben, legt das `finally` (`RedoStopped`) den Schreibvorgang in den frisch geleerten Verlauf der neuen Session – ein verwaister Eintrag bis zum nächsten Schreiben. → A7 behebt das von selbst. |
| B11 | SW F3 | `WorkspaceEditing.cs:300-318, 330-333`: Nach `editor.CommitAsync`/`RollbackAsync` prüft niemand die Epoche. Kommt ein Commit der alten Session doch normal zurück (Rennen mit „Session trennen“), leert `Finish` auch Bearbeitungen nach dem Trennen (Verdacht). → A7. |
| B12 | SW F4 | `WorkspaceEditing.cs:391-397`: „Verwerfen“ im Problem-Dialog ändert den Tracker ohne Busy-Prüfung (R1 nicht befolgt). Ein Auslöser ist nicht gefunden, der Dialog ist modal (Verdacht). Beleg dafür, dass R1 an jeder Stelle einzeln hängt. → A6. |
| B13 | SW F6 | `StatementRunner.cs:198-223`: DDL läuft auf der Workspace-Session, zählt aber nicht als Arbeit. Das sehen weder `HoldsSession` (Verlassen-Dialog `DialogHost.razor:87`) noch `AutoReconnect.cs:231`; ein Commit aus dem Verlassen-Dialog wartet still hinter dem Gate (Verdacht, analog 3.44 A1). → A7. |
| B14 | SH F5 | `RowFormPanel.razor:368-372` + `ShellState.Tabs.cs:205` (`Jump`): FK-Sprung aus dem Formular eines Vorschau-Tabs mit ungültigem Entwurf → `Jump` prüft weder `HasTypedValues` noch die Zelleingabe, der Text ist weg (R4, Verdacht). → A8. |
| B15 | GC F2 | `SqlView.razor:1050-1054` (`CloseResult`), `:1158-1163` (`SelectRun`): `_grid = null`, obwohl das gezeigte Grid denselben `@key` behält → die Fußzeile ist bis zum nächsten Block leer, sind alle Zeilen geladen, für immer (gegen `ui-grid.md:16`). → A16. |
| B16 | GC F3 | `TabView.razor:727-734` gegen `SqlResultGrid.razor:842`: „Formular öffnen“ aus Menü bzw. Vergleich – die Tabelle fokussiert ohne `select`, das Ergebnis wählt die Zeile (Frage 7). |
| B17 | GC F5 | `FerretGrid.razor:663-683`: `GetFlagsEdit` und `GetFlagsEditOf` unterscheiden sich nur in der Textquelle. → A15. |
| B18 | GC F4 | `grid.js:1221-1222`: Der Kommentar sagt, der Host löse nie `dblclick` aus; seit ADR 0054 tut er es. Harmlos, Kommentar falsch. |
| B19 | SH F7, F10 | `ShellState.Tabs.cs:1097-1101`: doppelter `<summary>` (3.44.0 B7 nicht erledigt). `DialogHost.razor:224` kopiert die Caption-Logik (→ A9). |
| B20 | SH F8 | `TabBar.razor:268-278`: `KindClass` liefert `plsql`/`records`/`synonyms`/`grants`/`diff`, CSS gibt es nur für `.tab.linq`/`.tab.sql` → tote Klassen. |
| B21 | SH F9, F11 | `DialogHost.razor:128`: Titel „Rollback“ fest im Markup (Verdacht, evtl. als Fachbegriff gewollt). `TabCaptionTests.Every_kind_of_tab_has_its_name` prüft 5 von 9 Arten. |
| B22 | CQ K1 | Typvergleiche außerhalb von `OracleTypes` (gegen R24): `TableDesign.cs:465`, `UI/State/Schema/DesignColumn.cs:82, 84, 161`, `OracleDataAccess.cs:258-264`, `OracleTypeMapper.cs:149-165, 189, 224`. Bisher ohne Fehlverhalten. |
| B23 | CQ K2 | Zwei `UpperSnake` mit verschiedenen Regeln (`PropertyCode.cs:122` mit Akronym-Regel, `QueryBuilder.Design.cs:116` ohne). `OrderID` wird je nach Regel zu verschiedenen Namen (Verdacht auf sichtbare Abweichung). |
| B24 | CQ K4 | `DisplayNames.cs:499-508` (`KeyOf`) gibt für `PreciseTimestamp` und `DateTimeOffset` null zurück, `RowTraversal.KeyText` (`:288-300`) kann beide → bei TIMESTAMP-Schlüsseln schlagen Anzeigenamen nie nach. Vielleicht gewollt (Präzision); dann fehlt ein Kommentar. |

## Teil C – Bewusst so lassen

Groß oder oft geändert, aber gut geschnitten:
- **Reine State- und Core-Klassen, die Vorbild für die Vorschläge sind:**
  - Grid: `GridEditing`, `GridRows`, `FormCursor`, `GridDisplayNames`, `GridAuditChanges`, `PageLoads`, `ResultOrder`, `SqlResultPresentation`
  - Schreibweg: `WriteLog`, `EditHistory`, `GridWriteHistory`, `RowChange`
  - Shell: `DockPanels`, `PendingOpen<>`, `CloseTabQuestion`, `TabData`
- **`StatementRunner` und `OracleDataEditor`:** ein Weg mit Ergebnis-Record; Gate und Savepoint je Aktion, seit R11 B1 testbar. Nur die Zulassung wandert (A7).
- **`ChangeTracker` ohne das Schlüsselbuch:** Operationen, Bearbeitungsverlauf und `.Restore` hängen zusammen und sind gut getestet (nur A12).
- **`WorkspaceLifecycle`-Partials nach Thema:** Eigene Klassen für DataDiff, TimeTravel und Agent hätten dieselben Abhängigkeiten, und keine Regel entfiele. Nur das gemeinsame Gerüst lohnt (A20).
- **`ShellState` als eine Kaskade:** Es ist kein Gott-Objekt, sondern ein Sammelbecken mit drei Ursachen (A8, A9, A14). Eine Aufteilung brächte mehr `[CascadingParameter]` (heute 290× in 124 Dateien) und Render-Kopplung, aber keine Regel weniger.
- **`TableTab`:** groß, aber nach Thema gegliedert; nur `FilterRows` read-only (A30).
- **Agenten-Weg** (`IAgentUi` mit drei Record-Methoden, `AgentUiInbox`, `WorkspaceLifecycle.Agent`, ausgeschriebene `AgentTools`): Die Reibung ist die Sicherheitsgrenze (§2, ADR 0058). Nur `OpenForAgent` soll die Regeln aus A10 übernehmen.
- **Markierung in JS:** Entscheidung WP-58; die Rechnung liegt rein und getestet in `gridSelection.js`.
- **RelationsView, TableDesigner:** Die Logik liegt schon in State-Klassen; der Rest ist Verdrahtung bzw. RenderFragments. Optional `DataFactCounts` für die doppelte Zählbuchhaltung im Designer.
- **Menüs:** `GridContextMenu` und `ResultMenu` bauen auf denselben Bausteinen; die gemeinsame Fußzeile steht im Backlog (3.40.0 B12).
- **Core-Querschnitt:**
  - **Persistenz:** `IO` (`VersionedJsonFile`, `AtomicJsonFile`, `UserListFile`).
  - **Notation:** `ExportNotation`/`CellFormatter`, `FkNavigation.FilterValue` (mit Rundreise-Test).
  - **SQL-Text:** die `SqlScript`-Fassade über Tokenizer, Classifier, Splitter und Analysis; `SqlRedaction` als eigene Sicherheitsgrenze.
  - **Linear gelassene Parser:** `AuditTemplates.Parse`/`AuditPattern.Parse` (3.44 DB12), `NewEntityCode.Plan`.
  - **Fremde Grenzen je Quelle:** Links 50/1000, Agent 20; eine gemeinsame Prüfung lohnt erst bei einer dritten Quelle.
- **Regelzeilen ohne zentrale Lösung:**
  - **R12 (`_disposed`):** Die Brücken (`GridBridge`, `JsModule`, `MonacoEditor.CallAsync`) decken den JS-Teil schon ab. Die übrigen Prüfungen gelten Nicht-JS-Folgen, eine Basis kann Fortsetzungen nicht abbrechen; `FerretComponent.Closing` spart nur Boilerplate.
  - **R14 (`Changed`-Abos):** Ein Aufteilen von `Changed` nach Thema ist erst nach A14 zu erwägen, sonst ist das Risiko fehlender Neurender zu hoch.
- **Frühere Teil-B-Befunde:** Die Doppelungsbefunde 3.31 B2/B3/B7/B8, 3.40 B6, 3.54 B4 und 3.75 B1 sind umgesetzt; Rückfälle sind nur 3.31 B12 (A28) und 3.44.0 B7 (B19).

## Teil D – Regeln und Doku

- **Regelzeilen, die mit der Umsetzung entfallen oder schrumpfen** (in derselben Änderung streichen, `CLAUDE.md` §6):

  | Regel | entfällt mit |
  |---|---|
  | R1 `ui-state.md:29` (IsBusy vorher und nachher) + Teil in `mcp.md` | A6 |
  | R3 `ui-state.md:29` (`OpenTableIn`, nie `OpenTable`) | A8 |
  | R4 `ui-state.md:20` (Prüfung wie `CloseTabQuestion` beim Ersetzen) | A8 (bis auf Verweis) |
  | R5 `ui-state.md:19` (`Hub.ShowWorkspace` vor Dialog) | A23 (Teil) |
  | R7 `ui-state.md:32` (Budget verschieben `Work.Started`) | A7 |
  | R8 `ui-state.md:34` letzter Satz (Kaskade von Hand) | A30 |
  | R10 `ui-state.md:22` (Filterzeilen nur über Methoden) | A30 (Compiler) |
  | R16 `ui.md:37` (neue Einstellung an 3–4 Stellen) | A19 (bis auf „Key in den Katalog“) |
  | R17 `ui.md:39` Teil „global in `Shell.OnShortcut`“ | A18 |
  | R18 `ui.md:40` (`cellEditing()` je Knopf) | A26 (halb, Verdacht) |
  | R19, R20 `ui-grid.md:15, 20` | A1 |
  | R21 `ui-grid.md:25` (jeder Editor `eventKey`, `fillAll`) | A5 |
  | R22 `ui-monaco.md:17` erste Hälfte | A25 |
  | R23 `oracle-transactions.md:24` erster Satz (`_byKey`) | A12 (wird Doc-Kommentar) |
  | R24 `oracle.md:36` (national binden überall) | A3 |
  | R27 `connections.md:21` zweiter Satz (gespeichertes Profil) | A4 |
  | R29 `user-files.md:22` (auch `run_script` ändern) + `mcp.md` „SQL-Skripte (M3)“ | A11 |
  | `code-edit.md:25, 27` (eine Spanne, Retype/Adjust) | A13 |
  | `ui-grid.md:16` zweiter Satz (Status des Ergebnis-Grids) | A16 |

- **Regeln, die der Code heute selbst nicht hält** (Beleg für K1): R1 (B12), R3 (B5), R4 (B14), R23 (B1), R24 (B3, B22), R27 (B7), `ui-grid.md:16` (B15). Bis zur Umsetzung bleiben die Regeln stehen; die Fehler gehören in den ersten Schritt.
- **`app-host.md`:** Der Vorschlag (nicht bestätigt) „vor dem ersten `await` übernehmen“ wird mit A14 ein Test statt einer Regel.
- **`grid.js:1221`:** veralteter Kommentar zu `dblclick` (B18).
- **Messung wiederholbar machen?** Die Skripte der Messung (Anhang A) liegen nur im Scratchpad. Vorschlag (nicht bestätigt): als `tools/hotspots/` ins Repo, damit spätere Struktur-Reviews dieselben Zahlen vergleichen können (Frage 8).

## Fragen an den Nutzer

1. **Welche Vorschläge?** Empfehlung: A1–A15 (die billigen und die großen Hebel), aus dem mittleren Teil A16–A21. A22–A30 nur bei Gelegenheit bzw. wenn ein Paket den Bereich ohnehin anfasst.
2. **Wie viele Pakete, in welcher Reihenfolge?** Vorschlag (Bezeichnungen entscheidest du):
   - **zuerst die Fehler aus Teil B** als Patch (B1–B7 mit Tests, dazu die kleinen), ohne Umbau;
   - **Schreibweg:** A2 → A7 → A6 → A12 → A20 (dichteste Befundgeschichte, R1/R7);
   - **Shell und Tabs:** A4 → A10 → A9 → A8 → A14 → A18 → A19 → A23 (meistgeänderte Dateien);
   - **Grid:** A1 → A5 → A16 → A15 → A22 → A24;
   - **Core:** A3 → A11 → A17 → A21 → A13 → A28/A29.

   Je Bereich ein Branch von `main`; Razor-Umbauten mit E2E-Lauf.
3. **Fehler als eigener Patch vorab** oder jeweils im ersten Schritt des passenden Bereichs?
4. **A1/A15: Das Ergebnis-Grid bekommt Ladepanel und Abbrechen wie das Tabellen-Grid.** Das ist eine sichtbare Änderung – einverstanden?
5. **A13:** 3.70 hat `EntityCodeChanges` bewusst nicht geschnitten. Soll es jetzt den Wechsel auf eine Facetten-Sicht geben, oder nur `ProjectStyle` (Schritt 1)?
6. **A20:** Soll auch das Zurücksetzen aus dem Diff (Zeitreise) eine Zeitgrenze bekommen wie der Agentenvorschlag (30 s)?
7. **B16:** Soll „Formular öffnen“ aus Menü und Vergleich die Zeile auch in der Tabelle auswählen (wie im Ergebnis-Grid) oder nur fokussieren?
8. **A9 letzter Schritt** (`DynamicComponent` statt der If-Kette in `Shell.razor`) – mitnehmen oder die If-Kette lassen? Und: Die Messskripte als `tools/hotspots/` ins Repo?

## Entscheidungen des Nutzers (2026-12-08)

„Wie vorgeschlagen, aber alles in einem Paket.“
1. **Umfang:** A1–A21 (die billigen, die großen Hebel und der mittlere Teil). A22–A30 nur, wenn ein Schritt den Bereich ohnehin anfasst.
2. **Ein Paket** (R12) statt fünf, in der vorgeschlagenen Reihenfolge: zuerst die Fehler aus Teil B, dann Schreibweg, Shell und Tabs, Grid, Core; Regeln und Doku je Schritt, E2E am Ende.
3. **Fehler:** im selben Paket, als erster Schritt (Frage 3 erledigt durch „ein Paket“).
4. **A1/A15:** Das Ergebnis-Grid bekommt Ladepanel und Abbrechen wie das Tabellen-Grid (Frage 4 war als Vorschlag gestellt).

Ohne ausdrückliche Antwort, deshalb die einfachste Variante ohne Verhaltensänderung, als Frage im Protokoll (`CLAUDE.md` §6):
- **Frage 5 (A13):** wie vorgeschlagen ganz – A13 gehört zu A1–A15.
- **Frage 6 (A20):** Das gemeinsame Gerüst nimmt eine Zeitgrenze als Parameter; das Zurücksetzen aus dem Diff bleibt ohne, wie heute.
- **Frage 7 (B16):** Beide Grids behalten ihr heutiges Verhalten beim Öffnen des Formulars; `GridFormActions` nimmt es als Parameter.
- **Frage 8:** Die If-Kette in `Shell.razor` bleibt (der `DynamicComponent`-Schritt war als optional markiert); die Messskripte kommen nicht ins Repo.

## Anhang A – Messung (Snapshot `5ee118d9`)

Die Historie beginnt am 2026-10-01 (~2.800 Commits); „letzte sechs Monate“ ist damit die ganze Historie. Gezählt ohne `Resources/`, `wwwroot/lib/`, `*.Designer.cs`; Commits über Umbenennungen zusammengefasst.

### A.1 Größe

| Datei | Zeilen | davon `@code` | Mitglieder |
|---|---|---|---|
| `wwwroot/js/grid.js` | 1659 | – | `create` allein 805 Zeilen |
| `Grid/FerretGrid.razor` | 1349 | 1316 | 144 |
| `Sql/SqlView.razor` (+ `.Scripts.cs`) | 1324 (1876) | 999 | 152 |
| `State/Shell/ShellState.Tabs.cs` (Gruppe 4 Dateien) | 1248 (1952) | – | 193 |
| `Core/Data/ChangeTracker.cs` (+ `.Restore`) | 1143 (1337) | – | 110 |
| `Ddl/TableDesigner.razor` | 1025 | 891 | 77 |
| `Shell.razor` | 994 | 686 | 56 |
| `Grid/TabView.razor` | 954 | 706 | 77 |
| `Sql/SqlResultGrid.razor` | 891 | 835 | 105 |
| `ClrModel/CodeGen/QueryCode.cs` | 868 | – | 75 |
| `ClrModel/CodeEdit/EntityCodeChanges.cs` | 864 | – | 37 |
| `State/Tabs/TableTab.cs` | 789 | – | 103 |
| `WorkspaceLifecycle*` (7) / `WorkspaceEditing*` (3) | 2027 / 1164 | – | 135 / 83 |

Längste Methoden: `grid.js create` 805, `AuditTemplates.Parse` 184, `AgentToolbox.ProposeChangesAsync` 162, `App.StartAsync` 149, `AuditPattern.Parse` 138, `NewEntityCode.Plan` 132, `Shell.RunAction` 118, `WorkspaceLifecycle.RestoreAsync` 106.

### A.2 Änderungshäufigkeit (Commits)

`ferretsharp.css` 265 · `Shell.razor` 117 · `FerretGrid.razor` 90 · `TabView.razor` 85 · `App.xaml.cs` 76 · `grid.js` 69 · `ShellState.Tabs.cs` 66 · `SqlView.razor` 66 · `ShellState.cs` 58 · `TableTab.cs` 49 · `AppSettings.cs` 48 · `GridContextMenu.razor` 46 · `dom.js` 45 · `SqlResultGrid.razor` 44 · `TableDesigner.razor`, `ColumnsView.razor` 43 · `DialogHost.razor` 42 · `WorkspaceEditing.cs` 41.

### A.3 Befunddichte

Nennungen in `docs/reviews/review-*.md` und den Review-Abschnitten der Protokolle (grob über Dateinamen): `WorkspaceEditing` 42 · `Explorer` 42 · `ShellState` 35 · `WorkspaceLifecycle` 24 · `OracleSession` 23 · `OracleDataEditor` 22 · `ChangeTracker` 22 · `FerretGrid` 18 · `StatementRunner` 17 · `ConnectionHub` 15 · `RunProgress` 15. Je kLoC am dichtesten: `QueryErrorLog`, `DomModule`, `ModalFrame`, `SqlScript`, `PopoverMenu` – klein und stark beansprucht, kein Strukturproblem.

### A.4 Änderungsradius

Dateien unter `src/` ohne Resources, je Merge-PR:

| Paket | src | Core | UI | Tests |
|---|---|---|---|---|
| WP-105 Designer-Rollout | 16 | 3 | 12 | 5 |
| WP-104 Entity aus Tabelle | 21 | 6 | 15 | 8 |
| WP-103 eigene Umgebungen | 51 | 18 | 32 | 29 |
| WP-99 M3 Agent im Fenster | 52 | 24 | 24 | 19 |
| WP-99 M4 Diagnose | 32 | 15 | 13 | 12 |

In drei bis fünf dieser Pakete berührt: `ferretsharp.css`, `ShellState.cs`, `ShellState.Tabs.cs`, `Shell.razor`, `DialogHost.razor`, `SettingsCatalog.cs`, `App.xaml.cs`, `ActiveConnection.cs`, Agenten-Dateien. WP-103 zeigt den Radius einer Querschnittseigenschaft: `IsProduction` wird heute an 49 Stellen in 23 Dateien gefragt.

### A.5 Regelzeilen „wer X tut, prüft auch Y“

34 Zeilen (R1–R34) in `.claude/rules/`, Liste mit Aufrufstellen in der Messdatei der Session. Die wichtigsten mit Zählung:
- R1 IsBusy vorher und nachher – 17 Prüfstellen in 8 Dateien
- R3 `OpenTableIn` – `Shell.OpenTable(` 19×
- R12 `_disposed` – 204× in 48 Dateien
- R14 `MarkDirty` – 52× in 19 Dateien
- R16 neue Einstellung – 3 von 5 Paketen berührten `SettingsCatalog`
- R19 `Supersede` – 7× in 2 Dateien
- R24 national binden – 4 Stellen gesetzt, 2 fehlen
- R33/R34 `RunDbAsync` 65× in 34 Dateien, `Fire(` 108× in 40

## Anhang B – Karten (Auszug)

### B.1 Schreibweg (SW)

- **Commit:** `WorkspaceActionsBar` → `WorkspaceLifecycle.RequestCommitAsync` (auf Prod `ConfirmCommit`; DialogHost rechnet `shown` beim Rendern) → `WorkspaceEditing.CommitAsync`.<br>Dort: `RunAsync` (Busy, Export, Work) → `RefuseWhileStatementRuns` → Prüfung von `shown` → Transaktion noch da? → `FlushCoreAsync` (Epoche).<br>Je Tab `FlushTabAsync`: Schlüsselfrage (Zählen verschiebt `Work.Started`) oder `editor.FlushAsync` → `Stale`? → `MarkFlushed` → `History.Written` → `KeepRedoable`; bei einem Fehler `SetProblem`.<br>Danach `editor.CommitAsync` → `Finish`.
- **Fortsetzen:** `ResolveAsync` mit der Weiche Redo / Commit mit `shown` / Flush; dieselbe Weiche als Kopie in `AnswerKeyQuestionAsync`.
- **Undo-Zustand in drei Ebenen** (WriteLog, `GridWriteHistory`, `_asUndone`), an 6 Stellen von Hand abgeglichen.
- **Zustand je Workspace in 8 Strukturen:** `History` (3), `_overwrite`, `_keysConfirmed`, `_running`, `_problems`, `_keyQuestions`, `_sessionEpochs`. Dazu: `shown` an 18 Stellen in 4 Dateien, `RedoOf` an 8, `Forget` mit 7 Aufrufern leert 6 Strukturen.

### B.2 Grid (GC)

Doppelungen Tabellen- ↔ Ergebnis-Grid (Zeilen `FerretGrid` / `SqlResultGrid`):
- Auswahl `748/761` · Fokus `734/747` · Ctrl+C Markierung `1236/738` · `MenuOf` `1191/691`
- Markierung nachlesen `1212/713` · Kontextmenü `1171/672` · Kopieren `1253, 1285/563, 578`
- GetRows-Prolog `1054/463` · Anzeigenamen `268-311/327-390` · Kopfzeilen `254/199` · Redraw `411/393` (+ drei Varianten)
- Formular-Aktionen `TabView:720-775` / `SqlResultGrid:769-873` (Drift B16)
- Laden mit Panel und Abbruch nur bei der Tabelle (B2)

SqlView ↔ LinqView: Lauf-Klammer, Editorhöhe, FindColumn, Ergebnisbereich, RunProgress je Phase.

### B.3 Shell und Tabs (SH)

- **Neue Tab-Art:** Persistenz (`Core/Workspaces/Workspace.cs`), Klasse, `Caption`-Switch, Öffner, Restore, ggf. Verschwunden/StopWork/Liste, `ShellActions`, Ansicht und `RunAction` in `Shell.razor`, `TabBar` (Tooltip, Icon, CSS-Klasse), Abo der View, Shortcut, Texte – **9 Dateien, ~14 Stellen**.
- **Neuer Dialog:** an der Shell Property + Request/Close + Block im DialogHost; als Bestätigung des Lifecycle zusätzlich ein Eintrag in die Handliste `CancelConfirmation` (3 Dateien, 5 Stellen).
- **Neue Aktion:** Enum + `Definitions` + Texte + `ShellActions.Unavailable` (Test erzwingt das) + `Shell.RunAction` (fehlt der Fall, bleibt die Aktion still wirkungslos).
- **Spiegelzustand:** `ShellState.CurrentConnection` ≙ `Hub.Current`, `_activeByConnection` ≙ `WorkspaceManager.Active`, `_schemas` ≙ `Active.Schema`; abgeglichen in `Shell.razor`, kopiert in `TestApp.OpenAsync`.

### B.4 Core-Querschnitt (CQ)

| Ablauf | Stellen | auseinander? |
|---|---|---|
| Tagesbereich | `QueryBuilder.cs:621-657` (+ `Add(FilterDate)`), `LinqFilter.cs:337-360`, `:367-438` | nein (noch) |
| „endet mit“ auf CHAR | `QueryBuilder.cs:584-586` / `LinqFilter.cs:299` | **ja** (B4) |
| National beim Binden | `QueryBuilder:674/695`, `SqlBinds.For:107-119`, `ScriptTargetRun:69` / fehlt in `ScriptHeader:474/491`, `AgentToolbox.Scripts:117/121` | **ja** (B3) |
| Skriptlauf vorbereiten | `ScriptTargetRun.Of`, `AgentToolbox.Scripts:86-123`, `SqlScriptPlan:40-75` | **ja** |
| Direktivzeile | `ScriptHeader.cs:553` = `AuditTemplates.cs:464`; Zeilentrennung verschieden | **ja** |
| Attribut ↔ Fluent | `EntityCodeChanges` Adjust `:197-284` / Retype `:302-394` | über Flags abgestimmt |
| Wert → SQL-Literal | `QueryBuilder.cs:723` / `InsertExport.cs:98` | nein (Rückfall 3.31 B12) |
| Schlüssel als Text | `DisplayNames.KeyOf:499` / `RowTraversal.KeyText:288` | **ja** (B24) |
