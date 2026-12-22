# R12 Struktur nach dem Tiefen-Review 3.76.0 → Release 3.76.0
Teil A (A1–A21) und die Fehler aus Teil B des Struktur-Reviews (`docs/reviews/review-3.76.0-structure.md`) in **einem** Paket („Wie vorgeschlagen, aber alles in einem Paket.“, Entscheidung des Nutzers, 2026-12-08). Branch `wp/r12-review-structure` mit dem Review-Commit vorne, 2026-12-08. Gebaut in einer Session ohne weitere Agenten. Reihenfolge: Teil B, Schreibweg, Shell und Tabs, Grid, Core; Regeln und Doku je Schritt, E2E am Ende. Refactors ohne Verhaltensänderung nebenbei; wo sich etwas sichtbar ändert, steht es unten. Jeder neue Test mit Gegenprobe (Code zurückgedreht bzw. mutiert → rot).

## Teil B – Fehler nebenbei
- **B1:** Ein als Ganzes zurückgenommener Bearbeitungsschritt ließ einen geschriebenen Schlüssel bei der verdrängten Zeile. `Keep` lässt verdrängte Änderungen aus der Schlüsselbuchführung (später `RowIndex`, A12).
- **B5:** Der Designer öffnet die angelegte Tabelle im eigenen Workspace (`OpenTableIn`), nicht im gerade angezeigten.
- **B6:** Ein Explorer im Hintergrund markiert die Tabs seiner eigenen Verbindung.
- **B8:** Die Prod-Bestätigung des Commits nennt die Verbindung des Workspaces, nicht die angezeigte.
- **B18–B20:** veralteter Kommentar in `grid.js`, doppelte Summary, tote Tab-Klassen.
- **B21:** kein Fehler – „Rollback“ ist laut `docs/localization.md` Fachbegriff in beiden Sprachen.
- **B23:** Der Abfrage-Designer zerlegt einen Namen wie die Konvention des C#-Modells in Wörter (`PropertyCode.UpperSnake`: `XMLData` → `XML_DATA`). Das Beispiel „OrderID“ im Review war falsch – beide Regeln geben `ORDER_ID`; der Unterschied zeigt sich nur bei Akronym plus Wort.
- **B24:** Kommentar, warum Anzeigenamen exakte TIMESTAMP-Schlüssel (> 7 Stellen, Zone) nicht nachschlagen.
- **B16:** keine Änderung (Frage 7 unten).
- In den A-Schritten behoben: B2 (A1), B3 und B22 teilweise (A3), B4 (A17), B7 (A4), B9 (A10), B10/B11/B13 (A7), B12 (A6), B14 (A8), B15 (A16), B17 (A15), B19 Teil 2 (A9).

## Schreibweg
- **A2:** `WriteAttempt` trägt, womit ein angehaltener Schreibvorgang weiterläuft (Workspace, während Commit, Redo, gezeigte Liste); `FlushProblem` und `KeyChangeQuestion` teilen die Basis `WriteHalt`, ein Halt je Workspace, `ContinueAsync` statt zwei Kopien.
- **A7:** `WorkspaceWrites` je Workspace-Session (Läufe, Überschreiben, bestätigte Schlüssel); `SessionReset` ersetzt das Objekt (Identität statt Epoche). Läufe beginnen über `TryBegin(workspace, WorkKind)` mit **einer** Matrix (Schreiben, Statement, DDL, Export) und bekommen einen `WriteRun` (`Stale`, `Budget`). Behebt B10, B11 (neuer Text „Commit nach Zurücksetzen“), B13.
  - **Abweichung:** `GridWriteHistory` und die Halte bleiben außerhalb von `WorkspaceWrites` (die History liest man von außen, die Halte brauchen die Reihenfolge über alle Workspaces).
  - **Sichtbar:** DDL wird abgelehnt, solange im Workspace geschrieben, ein Statement ausgeführt oder exportiert wird (vorher wartete es still am Gate); ein Commit während DDL wird mit „wird geschrieben“ abgelehnt.
- **A6:** Der Tracker lehnt Bearbeitungen selbst ab, solange sein Workspace schreibt (`WriteGate`, `RefusedException`); vier Texte werden einer. B12: Verwerfen im Konfliktdialog fängt die Ablehnung.
- **A12:** Die Schlüsselbuchführung des Trackers ist eine eigene Klasse (`RowIndex`) mit einem Test, der einen ganzen Weg geht (verschieben, schreiben, Undo/Redo, zurücksetzen).
- **A20:** Zeilen, die als ausstehende Änderungen eingelesen werden (Agentenvorschlag, Zurücksetzen aus dem Diff), gehen durch ein Gerüst (`ImportPendingAsync`). **Abweichung:** Die Anzeige des Lesens bleibt beim Aufrufer (Statusleiste bzw. Abbrechen im Diff-Tab) – zusammengelegt hätte sich geändert, was der Nutzer sieht; die Backlog-Zeile „Session trennen“ für diese Lesevorgänge bleibt offen.

## Shell und Tabs
- **A4 (B7):** Verbinden nimmt immer das gespeicherte Profil (`WorkspaceLifecycle.Saved`), auch nach einem gescheiterten Versuch.
- **A10 (B9):** Die Tab-Liste eines Workspaces hält ihre Regeln selbst (`WorkspaceTabs`: aktivieren, auswählen, einfügen mit einer Pin-Regel, ersetzen, entfernen, verschieben). **Verbreiterung:** Ein Tab eines nicht aktiven Workspaces wird dort ausgewählt (vorher nichts).
- **A9 (B19 Teil 2, B21):** Was eine Tab-Art ist (Titel, Icon, Kommandos, Arbeit stoppen, verschwunden), steht in ihrer Klasse; Tab-Leiste, Dialog und Palette fragen dort. **Abweichung:** Tooltip bleibt in der Tab-Leiste, keine Registry für das Wiederherstellen (die Kette ist schon die eine Stelle, ein Test fängt eine vergessene Art).
- **A8 (B14):** Jeder Öffner nennt seinen Workspace, jedes Ersetzen eines Vorschau-Tabs fragt eine Prüfung (`CanReplace`) – auch `Jump`. **Abweichung:** Zwei Öffner bleiben (`OpenTable` für Klicks, `OpenTableIn` nach einem `await`), beide mit Workspace; der Compiler erzwingt ihn, ein ArchitectureTest ist unnötig.
- **A14:** Die Verdrahtung der Shell ist eine Klasse (`ShellController`), die die UI-Tests über `TestApp` mitlaufen lassen (`Pump`). `Shell.razor` 993 → 657 Zeilen (mit A18).
- **A18:** Jede globale Aktion sagt in einer Tabelle, wann sie läuft und was sie tut (`ShellActions`); Seitenleisten über `ToggleSidePage`. **Abweichung:** Der Name bleibt `ShellActions` (Review: `ShellCommands`).
- **A19:** Eine Einstellungszeile nimmt Beschriftung und Hinweis aus dem Katalog (`SettingsRow`, `SettingsSection`). Falle gefunden: `SettingsPage.s_part` ist statisch, Tests wählen Bereiche per Klick (Regel in `ui-component-tests.md`). Unterzeilen je Gruppe/Verbindung bleiben von Hand.
- **A23:** Entsperren fragen zeigt erst den Workspace (`WorkspaceLifecycle.RequestUnlock`). Offen bleibt der optionale eine Slot für alle Bestätigungen.

## Grid
- **A1 (B2, Entscheidung 4):** Das Ergebnis-Grid lädt spätere Blöcke wie das Tabellen-Grid über `GridBridge.Loads`: **Ladepanel nach 400 ms mit Abbrechen**, ein Sortierklick oder Schließen löst ab; abgebrochen zeigt die Fußzeile „abgebrochen“. Fähigkeiten als Flags (`GridOptions.ForTable`/`ForResult`); `GridContractTests` prüft, dass jede Grid-Komponente die Aufrufe ihrer Flags beantwortet.
- **A5:** Die Zelleditoren starten und schreiben über je eine Funktion (`cellTyping.startKeyOf`, `commitEdit`).
- **A16 (B15):** Die Fußzeile des Ergebnisses liest den Status des Grids selbst (`ResultPane`); kein `_grid = null` mehr in SQL- und LINQ-Ansicht.
- **A15 (B16, B17):** `GridFormActions` für beide Grids; Spalten, Startwerte der Editoren (eine Nachschlage-Stelle für gespeicherte und getippte Werte, B17) und Redraw-Mengen als State (`TableGridColumns`, `TableCellEdits`, `GridRedraw`); `GridBase` für das Gemeinsame. **Abweichungen:** Anzeigenamen bleiben je Grid (die Pläne unterscheiden sich), kein `GridPages` (Blöcke und `Loads` in der Basis sind das Gemeinsame), Kontextmenüs und Kopieren bleiben je Grid.

## Core
- **A3 (B3, B22 teilweise):** National gebunden wird über die verglichene Spalte, nicht über ein Flag der Variable: `SqlBinds.FollowColumnsAsync` nach dem Binden (Editor mit 5 s Grenze, Skripte, Agent); `SqlVariable.National` entfällt (alte Dateien lesen weiter). `BindUses` erkennt Binds in `UPPER`/`LOWER`/`TRIM`/`LTRIM`/`RTRIM`. Bindtypen in `OracleTypes.BindTypeOf`/`TextBindTypeOf`. **Abweichung:** ein Schritt nach `Bind`, nicht darin (`Bind` ist synchron).
- **A11:** Werte für die Parameter eines Skripts setzt nur `ScriptRun.Prepare` zusammen (Namensabgleich, NULL, Listen; Zellmenü und Agent). **Abweichung:** Der SQL-Editor bleibt, wie er ist (er bekommt die Variablen fertig). Der Agent meldet Ablehnungen vor fehlenden Werten.
- **A17 (B4):** Datumsbereich und CHAR-Auffüllung von Filtern einmal entschieden (`DateRange.Of`, `FilterSemantics.TrimsPadding`) für SQL und LINQ; das SQL ist byteweise gleich. **Behoben:** „endet mit“ auf einer CHAR-Spalte fand in LINQ keine aufgefüllten Werte (`.TrimEnd()`, Integrationstest gegen EF Core 8). **Abweichung:** `DateRange.Of` statt `FilterDate.Range`.
- **A21:** Ein Gerüst für Direktivzeilen von Skripten und Audit-Vorlagen (`DirectiveLines`, `LineError`). **Behoben:** Audit-Vorlagen trennen Zeilen jetzt wie Skripte und Editor (auch NEL, LS, FF, PS) – Fehlerzeilen nennen die Zeile, die der Editor zeigt.
- **A13 (vollständig, Frage 5):** `ProjectStyle` liest einmal, wie das Projekt schreibt (`?` an Referenztypen, Namenskonvention, `global using`, `[Column]` je Entity). `EntityCodeChanges` liest Attribute und Konfigurationsaufrufe einer Property einmal als Facetten; `Follow` entscheidet je Facette einmal und ersetzt `Adjust` und `Retype` samt ihrer Flags. Neue Tests: NULL-Änderung auf einem zu kleinen `int`, Hinweis bei einer Länge, die nichts konfiguriert. **Kleine Abweichung:** „Typ ersetzt“ steht in den Hinweisen jetzt vor denen zu Speichertyp und Zahlen. File-scoped Namespaces bleiben in `NewEntityCode.Place` (je Ordner).

## Regeln
Mit der Umsetzung gestrichen oder gekürzt (Teil D des Reviews): R1, R3, R4 (bis auf `CanReplace`), R5 (Teil), R7, R16, R17, R19–R21, R23, R24, R27, R29, `code-edit.md` (eine Spanne, Retype/Adjust → Facetten, `ProjectStyle`), `ui-grid.md:16`. Neu: `tests.md` (`TestApp.Pump`), `ui-component-tests.md` (statischer Bereich der Einstellungsseite), `app-host.md` (Start statt `OnInitializedAsync`).

## Fragen (ohne ausdrückliche Antwort, einfachste Variante gebaut)
- **Frage 5 (A13):** ganz umgesetzt (Facetten-Sicht und `ProjectStyle`).
- **Frage 6 (A20):** Das Gerüst nimmt die Zeitgrenze als Parameter (Agent 30 s); das Zurücksetzen aus dem Diff bleibt ohne.
- **Frage 7 (B16):** Beide Grids behalten ihr Verhalten beim Öffnen des Formulars (Tabelle ohne, Ergebnis mit Auswahl der Zeile).
- **Frage 8:** Die If-Kette in `Shell.razor` bleibt (kein `DynamicComponent`); die Messskripte kommen nicht ins Repo.

## E2E (2026-12-08, Testinstanz mit eigenem Container, echte Klicks)
- **A1, Ergebnis-Grid:** Eine langsame Abfrage zeigt nach dem Scrollen über Zeile 500 das Panel mit *Abbrechen*; ein echter Klick bricht ab („Laden der Zeilen abgebrochen.“). Den Tab mitten im Laden zu schließen gibt die Session sofort frei: Die nächste Abfrage kam rund 65 ms nach dem Schließen, der Block hätte noch etwa 3 s gebraucht. Ein Sortierklick während des Ladens löst das Laden ab, auf- und absteigend richtig.
- **A5, A15, Tabellen-Grid:** Tippen über eine Textzelle überschreibt (ausstehend). Backspace leert die Zelle und öffnet den Editor, „AB“ landet ausstehend in einer CHAR-Spalte. Klick und Shift+Klick markieren Zeilen, getippt und Ctrl+Enter setzt den Wert in allen markierten Zeilen der Spalte. Ctrl+C kopiert die markierten Zeilen mit Kopfzeile und den ausstehenden Werten. Alt+Enter vergleicht bei mehreren Zeilen (mit den ausstehenden Werten) und öffnet bei einer das Formular; der Fokus bleibt im Grid, und ↓ nimmt das Formular mit. Rollback mit Bestätigung stellt alles wieder her. Das Log blieb ohne Warnungen und Fehler.
- **Beobachtet, wie auf `main`:** Nach *Abbrechen* lädt erneutes Scrollen an dieselbe Stelle den Block nicht neu: AG Grid merkt sich den Block als fehlgeschlagen (`failCallback`), wie in der Tabelle. Nach dem Schließen des Vergleichs mit Esc liegt der Fokus nicht mehr im Grid. Beides steht im Backlog.
- **Nicht geprüft:** AltGr im Zelleditor, Enum- und Flags-Zellen (kein C#-Modell in der Testinstanz), Ctrl+C auf einem markierten Zellrechteck, Formular und Vergleich im Ergebnis-Grid, Einstellungsseite und Tabs der Shell.

## Offen
- A22, A24–A30: kein Schritt hat ihren Bereich berührt (A23 umgesetzt ohne den optionalen Slot).
- B22 Rest (`TableDesign`, `DesignColumn`, `OracleDataAccess`, `OracleTypeMapper`): kein Fehlverhalten, nicht angefasst.
- Backlog „Session trennen“ für die Lesevorgänge von A20.
- Nicht abgedeckt (defensiv): ein zweites „Schreiben“ der Code-Änderung, dessen Typ schon ersetzt ist.

## Nachtrag: Code-Review (2026-12-08)
Unabhängiger Reviewer über den ganzen Branch: 8 Befunde, keiner der Stufe S; der Sicherheitsdurchgang fand keine neue Senke. Entscheidung des Nutzers: „Alle beheben“, Nr. 1 wie vorgeschlagen (Schreiben wartet auf die Spaltentypen, eine Abfrage läuft mit Hinweis wie getippt).
1. **(M) Binds still VARCHAR2, wenn die Spaltentypen nicht in 5 s kamen:** behoben (`52799b09`). `SqlScriptPlan.FollowColumnsAsync(…, limit, …)`: Ein Skript, das schreibt, wartet ohne Grenze, eine Abfrage läuft nach 5 s wie getippt und sagt es (`SqlView_BindsAsTyped`). Das Lesen der Tabelle läuft im Schema-Cache weiter, der nächste Lauf hat die Typen.
2. **(M) Wert aus dem Zellmenü nicht mehr national, wenn das Skript ihn nicht direkt mit der Spalte vergleicht (`LIKE '%' || :p || '%'`):** behoben (`c36548e3`), ein Rückschritt durch A3. `ScriptTargetRun.ValuesFrom` nennt je Bind des Ziels die Spalte der Zelle, der SQL-Tab hält sie (`SqlTab.ValuesFrom`, nicht gespeichert), `FollowColumnsAsync` nimmt sie, wenn es keinen Vergleich findet – eine verglichene Spalte geht vor. Kein Flag an der Variable (A3 bleibt). **Abweichung von `main`:** Nach einem Neustart kennt ein wiederhergestellter Tab die Spalte nicht mehr (vorher hielt die Variable das Flag).
3. **(M) Commit nach Aufgeben der Session nur als Hinweis:** behoben (`e3fc3c64`). Jetzt ein Fehler, der stehen bleibt (`ShowFailure`); der Rollback in derselben Lage sagt, warum die Änderungen bleiben (`Editing_RollbackAfterReset`). Test-Attrappe `FakeDataEditor.HoldRollback`.
4. **(K) Seltene Zeilenumbrüche im Trigger einer Audit-Vorlage wurden zu LF:** behoben (`657d0db1`). Der Rumpf kommt aus dem Originaltext und trennt nur an CR/LF; `AuditPattern` zählt Zeilen weiter wie der Editor.
5. **(K) NCLOB-Filter bindet national ohne Test:** nicht geändert. Nicht erreichbar: LOB-Spalten bieten nur *enthält*, *beginnt mit*, *endet mit* und NULL, die über den LIKE-Zweig binden, der schon auf `main` national band (`A_text_search_in_an_nclob_binds_nationally`).
6. **(K, Verdacht) `_cts.Token` nach Dispose in `SqlResultGrid`:** nicht nachgestellt, nicht geändert. Ein bUnit-Test mit erster Seite nach dem Schließen erreichte den Weg (Sonde), aber `TraceAsync` läuft als eigener Task: Ein Fehler dort ginge über `RelabelAsync`/`GuardAsync` an die schon verworfene Komponente und wird nicht gemeldet. Zeile 256 liest das Token vor jedem echten `await`, `PlanLinksAsync` endet mit `_displayNames`, das zuerst entsorgt wird. Ebenso die Stellen, die schon vorher da waren (`:299`, `:365`).
7. **(K) Regel „`OpenTableIn` nach einem `await`“ beim Kürzen verloren:** wieder eingefügt (`85835a0e`).
8. **(K) `WriteGate` je Workspace nie freigegeben:** behoben (`788a11fe`), `Forget` entfernt es; ein Tracker, der das alte hält, fragt weiter die laufende Arbeit.

Zweiter Durchgang des Reviewers über die Fixes: vier neue Befunde, Entscheidung des Nutzers: „Alle wie vorgeschlagen“.

9. **(M) Das Warten eines schreibenden Skripts auf die Spaltentypen war unsichtbar und nicht abzubrechen; eine geschlossene Session beendete den Klick still:** behoben (`35255fc8`). Während des Wartens steht „Spaltentypen der Text-Binds werden gelesen …“ mit *Abbrechen*. Abgebrochen, mit der Session beendet oder gescheitert, läuft nichts, und der Editor sagt es (`SqlView_ColumnsCanceled`, `SqlView_ColumnsNotRead`). Der Aufruf läuft über `Shell.CallDbAsync`, also mit Log und Verbindungsverlust.
10. **(K–M) Ein Lesefehler der Spaltentypen band still VARCHAR2, auch beim Schreiben:** behoben (`f812f3b4`). Der Weg des Editors liest streng: Schreibendes läuft nicht und nennt den Fehler, eine Abfrage läuft wie getippt mit demselben Hinweis wie Nr. 1. Agent (`run_script`) und Typvorschläge bleiben nachsichtig.
11. **(K) Der Hinweis „wie getippt“ ging verloren, wenn das Skript danach stoppte, und sein Text passte nicht zu Binds mit Wert aus einer Zelle:** behoben (`35255fc8`). Die Hinweise eines Laufs stehen nebeneinander. Der Text nennt jetzt „Text-Binds ohne bekannte Spalte“ und deckt auch „nicht lesbar“ ab.
12. **(K) `TrimEnd` nahm ein LS oder FF am Zeilenende eines Literals im Trigger mit:** behoben (`a5570fe0`). Am Zeilenende wird nur Leerraum entfernt, der kein Zeilenumbruch ist.

Dritter Durchgang über 9–12: alle vier gedeckt. Dazu kam der fehlende Übersetzer-Kommentar an `SqlView_ColumnsNotRead` (`ResourceTests` rot); behoben (`2f506b88`), zusammen mit einem `finally`, das die Zeile mit *Abbrechen* auch nach einem Programmierfehler entfernt. Offen als Hinweis: Lässt sich eine Tabelle dauerhaft nicht lesen (fehlendes Recht auf das Dictionary), läuft DML mit Text-Bind gegen sie im Editor nicht mehr – einen nationalen Typ an der Variable gibt es seit A3 nicht. Tritt das im Alltag auf, braucht es eine Entscheidung des Nutzers.
