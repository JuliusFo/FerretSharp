# Backlog: Tests und Werkzeuge

## Testlücken und wacklige Tests

- Testlücken nach der Coverage-Reparatur (2026-10-14, `docs/work-packages/small-coverage.md`): `PresentationService`, `TableTab`, der Konsolen-Teil von `ClrActivityLog`.
- Aus R8 (Review 3.54.0) offen: Tests für `StoppedByForm`, das Abschalten des automatischen Neuverbindens während des Wartens, das Beenden in `ConnectionHub.StopIdleLinqHostsAsync` (die Auswahl `LinqIdle` ist getestet), die Fehlerzweige von `ConnectionGroups.RenameAsync`, die Sonderfälle des `SubgraphCopyPlanner` (Zeilenzyklus, keine Tabelle, nicht kopierbare Spalte, NULL im Unique-Key) und den Zielwechsel von `SubgraphCopyDraft` (C5); ein Import-Zip, dessen Header die Größe falsch angibt (C2).
- Testlücken und langsame Tests (R9, C6-Rest, C12, C13): `ExplainActualAsync` mit `AS OF` (Fix #7 von WP-78) und der Abbruch des Zurücksetzens ohne Test; langsame Tests (`LinqFilterGroupTests` mit ModelHost je Fall, `ServerLoadTests` per `command.Cancel()`, volles Excel-Blatt); ungetroffene Zweige in `DataDiffTab`, Persistenz des Diff-Tabs.
- Testlücken (R23): Kein Test prüft, dass `GridContextMenu` die Zahl der nicht mehr geladenen Zeilen an „Link auf diese Zeilen“ übergibt (OL6) (der Registry-Zugriff von `ProtocolRegistration`, OL10: Testprojekt für `FerretSharp.App`, `bugs.md`).
- Testlücken (R10, C6-Rest): Razor-Anbindungen ohne Komponententest laut Protokollen – R9 A1c/A7, WP-89, WP-90, WP-92, WP-94, WP-97, WP-105, WP-39. Nur dort einen bUnit-Test, wo die Komponente selbst entscheidet (`ui-component-tests.md`).
- Testlücken (Review 3.83.0, C4): R12 A6 (Workspace beginnt zwischen Prüfung und Übernahme zu schreiben: `WorkspaceLifecycle.PendingImport`), R11 A13 (Session während des Schreibens aufgegeben), `QueryNodeEditor` mit einer Bedingung in einer Gruppe.
- Testlücken (Review 3.84.0 Schemaobjekte, Teil C): `GrantDraftForm` nach gescheitertem Synonym, F5 in `GrantsView`, Rollen und Synonyme in `GrantListView`; Fehlerliste des PL/SQL-Tabs nach F5, Sprungstelle bei anderem Teil; `SchemaStateStore.Forget` beim Löschen einer Verbindung; Obergrenze der Favoriten. Integration: Synonym auf Materialized View, Prozedur und Funktion, `WITH HIERARCHY OPTION`, DDL einer Materialized View, Kompilierwarnungen, Nested Tables.
- Testlücken (Review 3.86.0, C9; Entscheidung des Nutzers: Backlog): Schutzstellen, deren Wegfall kein Test merkt (der Schema-Verlauf ist erledigt, R38): `RowHistory` (Zeile, die einen Schlüssel übernahm), `RowHistoryDialog.Dispose`, `ShellActions`, `WorkspaceLifecycle.AfterAsync`, `BeginRestore`, `RolloutService`, `RemoveFromDataDiff`. Orte in `docs/reviews/review-3.86.0.md`.
- Flackernder Test (R10, C1): Das Flackern von `AppTraceSourceTests` (Cursor verdrängt) ließ sich einzeln nicht nachstellen; der Test liest den Cursor jetzt, solange die App ihre Session hält – im vollen Lauf beobachten.
- Unter Last wacklig (R34): `TimePointDialogTests.A_time_in_the_future…`, zweimal rot neben sechs Suiten, allein nicht nachgestellt. Beim nächsten Mal die Meldung aufheben.
- Zufallsstichprobe (R34) wiederholen, wenn viel dazugekommen ist: 30 Brüche dauerten mit drei Kopien rund 45 Minuten; bisher ohne Komponenten und JavaScript.
- Unter Last wacklig (Tiefen-Review 3.83.0 Schema-Vergleich, C12, letzter Rest): `SessionLifetimeTests.A_cancelled_read_that_only_waited…`. In 40 Läufen unter Last nicht nachgestellt (`fix-flaky-tests.md`).

## E2E und echte Maus

- Aus R8 offen (C12): mit echter Maus noch nicht geprüft – Filterzeilen ziehen, Spaltenwahl Klick/Ctrl/Shift, Sortierköpfe, `ValuePicker`, Datensatzdiagramm, Kopie in eine andere Verbindung mit Fortschritt (A2).
- E2E (R9, C15): der Ziehgriff des Wege-Panels (`RelationPathsPanel`) mit echter Maus; die Auswahl in „Weg zu …“ nahm die Eingabe per CDP nicht an. Der Griff des Abfrage-Panels ist geprüft (460 → 580 px, gespeichert).
- E2E für den DDL-Vorschlag des Schema-Vergleichs: Die Beispiel-DB hat nur ein Schema; eine Option in `New-SampleDb.ps1` für weitere Benutzer mit abweichenden Tabellen gäbe vergleichbare Seiten ohne Handarbeit (in `small-compare-ddl-selection` per sysdba-Skript im Container von Hand angelegt).
- Absturzschutz (R9, A2): der Pfad „zweiter Absturz binnen 2 min → native Frage“ ist nur im Code geprüft, nicht im E2E (die Frage blockiert die Testinstanz).

## Struktur und Kleines

Umbauten ohne sichtbare Wirkung: am ehesten, wenn ein Schritt den Bereich ohnehin anfasst.

- Struktur (R12, Rest des Struktur-Reviews; Entscheidung des Nutzers 2026-12-08: nur, wenn ein Schritt den Bereich ohnehin anfasst; Einzelheiten je Nummer in `docs/reviews/review-3.76.0-structure.md`): A24 `create`-Closure in `grid.js` zerlegen; A25 `MonacoEditor.TryReplaceTextAsync`; A26 Klick außerhalb des Grids beendet die Zelleingabe (Verdacht, echte Maus); A27 `OracleDataEditor.InOwnSavepointAsync`; A28 `OracleLiteral.Of`; A29 `SharedUserJsonFile<T>`; A30 Kleinkram; B22-Rest Typvergleiche außerhalb von `OracleTypes`.
- Struktur (aus R5b, bewusst nicht gemacht): `DisplayName` an `TableSummary`/`PlSqlObjectSummary` (Synonym oder echter Name) umbenennen – rund 35 Dateien; `ValueMapping.DisplayName` steckt im Exportformat des ModelHost. `TabFooter` und `ResultFooter` als eine Komponente (seit R5b gleich formatiert, Inhalte verschieden).
- Aus R8 offen: die Rechtsklick-Menüs der Spaltenansicht und der Tab-Leiste als `ContextMenuHost` – er bräuchte Zugriff auf das Element des offenen Menüs und einen Hook beim Schließen (B2).
- Struktur (R9, B4-Rest): Erkennung von BOM und Kodierung bleibt bei Skripten (ANSI erlaubt) und C#-Dateien (abgelehnt) getrennt.
- Struktur (R10, B8, wahlweise): die An/Aus-Logik von `McpPipeServer` mit injizierbarer Listener-Fabrik nach `UI/State` ziehen und testen; heute kein Fehler bekannt.
- Struktur (R10, B6-Rest, wahlweise): `ConnectionKindInfo` heißt seit WP-103 nach der Umgebung, nicht nach der Art – Umbenennung in `EnvironmentInfo`.
- Kleine Kopien ohne Abweichung (Review 3.83.0, B4 und B5): `AuditGroupTemplates` heißt nach einem von drei Nutzern, sein Block steht dreimal im Markup; `KindText(CompareKind)` zweimal; Adresse + „(TNS)“ fünfmal; Lade-Gerüst `GrantListView`/`SynonymListView`.
- Rendern: Jede Zellbearbeitung rendert jeden besuchten Tab aller Verbindungen (R5b gemessen: ~0,07 ms je Tab und Bearbeitung, bei 26 Tabs ~2 ms). Falls es mit sehr vielen Tabs spürbar wird: `ShouldRender` an `TabFrame` mit einem Schlüssel je Tab (aktiv, `StructureVersion`, `Mode`, Schreibbarkeit, Änderungszähler am `ChangeTracker`) – Vorsicht bei Zurück/Vor und einem von außen geänderten Modus (`r5b-structure.md`).

## Doku und Bilder

- README-Bilder (zusammengelegt am 2026-12-25):
  - Veraltet (Review 3.83.0, D11): `query-builder-light/dark.png` zeigt das Panel vor WP-97, dem Zellmenü in `grid-*.png` und `fk-navigation-*.png` fehlen „Filtern“ (WP-106) und Markdown (WP-107).
  - Veraltet (Review 3.86.0, D7): `model-report-*.png` ohne Datenqualität (auch auf den Landingpages), `app-statements-*.png` vor WP-45.
  - Weitere Bilder (R9, D8): Synonyme, Rechte, Skripte, Tab-Leiste, „Weg zu …“ als eigenes Bild, Serverlast mit Code-Zuordnung (braucht eine Lösung mit Abfragen im Code); Idee: ein kurzes GIF (5–8 s) einer Kette von FK-Sprüngen mit Alt+← zurück. Aufnahme wie in `e2e-testing.md` › README-Screenshots (Bilder ohne fremde Prozesse oder echte Hosts).
- Regeln (R9, D2-Rest): `Core/Relations` hat keine eigene Regel.
- Regeln kürzen, als Nächstes nach R36 (Review 3.83.0, D4, und 3.86.0, D2; Entscheidung des Nutzers 2026-12-28: eigenes Thema, dazu eine Obergrenze je Regel in `DocsTests`): Seit 3.83.0 von 190 auf 248 KB gewachsen; eine UI-Datei lädt im Schnitt 24 KB, `TabView.razor` rund 50 KB. Zuerst `oracle.md`, `ddl.md`, `ui-grid.md`, `clr-model.md`, `ui-windows.md`, `ui-statements.md`, `server-load.md`, nach dem Muster vom 2026-12-22 (eine Anweisung je Punkt, Geschichte ins Protokoll). Eigene Session, weil jeder Satz gegen Code und Protokoll geprüft werden muss.

## Werkzeuge

- Web-Host (`FerretSharp.DevHost`, Blazor Server) mit Fake-Daten, um die UI im Browser mit Hot Reload zu entwickeln und automatisiert zu prüfen.
- Beispiel-Solution (Rest aus WP-123): LinqKit in `samples/` aufnehmen, damit die LINQ-Konsole den Code aus dem Diagramm mit `Invoke`/`Expand` (ADR 0040) wirklich ausführt; heute nur über den Text geprüft.

## Entscheidung offen

Braucht eine Antwort des Nutzers.

- NuGet-Lockfiles (Review WP-96, vorher schon da): Es gibt kein `packages.lock.json`, Restores sind nicht an Hashes gebunden (gilt für alle Pakete). Mit `RestorePackagesWithLockFile` und `--locked-mode` in der CI wären die transitiven Pakete samt Hash festgehalten. Nutzen mäßig (Versionen auf nuget.org sind unveränderlich und signiert, CPM legt die direkten fest), Aufwand spürbar: Lockfile je Projekt bei jedem Paket-Update mitpflegen, die App (`net10.0-windows`) wird nur unter Windows wiederhergestellt (Linux-Job), der ModelHost läuft auf .NET 8. Zu entscheiden: welche Projekte, `--locked-mode` in CI und Release.
- `SqlViewScriptFileTests` (`Saving_while_the_file_is_overwritten_waits_for_it`, `A_changed_file_in_use_while_it_is_read_is_read_later`) waren unter voller Last einzeln rot, ebenso `StatementRunnerTests.On_prod_the_history_keeps_no_values_and_without_a_log_nothing_goes_into_it` (wartet echt 1 s auf den Verlauf) und `LeavingTests.Disconnecting_does_not_leave_the_page_seconds_later` (`SaveTabs` läuft durch eine Liste, die ein anderer Thread ändert) (R38).
