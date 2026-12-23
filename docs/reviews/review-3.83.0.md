# Gesamt-Review 3.83.0 (2026-12-22)

Auftrag des Nutzers (2026-12-22): `/complete-code-review`, danach „die Punkte durchgehen und überlegen was die beste Lösung wäre und diese dann umsetzen“, iterativ mit `/branch-code-review`, ohne Aufsicht bis zum gemergten PR. Ein Gesamt-Review über die ganze Solution mit denselben Punkten wie 3.75.0 – toter Code, Duplikate, Lesbarkeit, Architektur, Sicherheit, Projekt- und Ordnerstruktur, Tests, Doku –, ohne eigenen Schwerpunkt. Seit 3.75.0 (R10 in 3.76.0) sind 18 Arbeitspakete, vier R-Pakete und rund ein Dutzend Fixes ohne Gesamt-Review dazugekommen:
- WP-113 (verknüpfter Tab), WP-114 (Detailbereich), WP-116 (Verbindungsvorlagen), WP-112 (mehrere Fenster), WP-115 (Tab-Fenster), WP-109 (Beobachten), WP-101 (stilles VPN), WP-100 (Prod-Log, Agenten)
- WP-118 (Rollout vorab), WP-87 (vermutete Beziehungen), WP-86 (Roundtrips), WP-88 (Spalten in der Schnellsuche), WP-106 (Filtern aus dem Zellmenü), WP-107 (HTML, Markdown), WP-111 (SQL formatieren), WP-108 (Schema-Hinweise), WP-110 (Meldungsverlauf), WP-119 (INVISIBLE-Spalten)
- R11 (Schreibweg), R12 (Struktur), R13 (Sessions), R14 (Fenster), Landingpage, Paket-Updates, Kleinkram

Acht parallele Agenten nach Themen, nur lesend, auf `ddff6c48` (3.83.0 plus Unreleased): DB-Zugriff (DB), Zustand/Nebenläufigkeit (ST), UI/JS/CSS (UI), Host/Prozesse/Build (PH), Sicherheit (SE), Wiederverwendung/toter Code (RE), Tests (TE), Doku (DO). Befunde aus `docs/reviews/review-3.75.0.md`, den Tiefen-Reviews seither und dem Backlog wurden nur gemeldet, wenn ihre Umsetzung fehlt oder fehlerhaft ist. Doppelte Befunde sind zusammengeführt (alle IDs genannt). **Nachgeprüft** = zusätzlich von Hand im Code bestätigt; sonst die Einschätzung des Agenten.

**Stand:** umgesetzt mit R15 (Protokoll `docs/work-packages/r15-review-3.83.md`, noch ohne Release); B4, B5, D4, D11 und der Rest von C4 stehen in `docs/backlog/tests-tools.md`.

Schwere: **S** falsche Daten, Datenverlust, Sicherheitslücke, Hänger · **M** falsches Verhalten in realistischen Fällen oder klare Wartungslast · **K** Kleinkram.

Build und Tests auf dem Snapshot: `dotnet build -warnaserror` ohne Warnung; 6987 Tests (Core 4591, UI 1918 inkl. bUnit und JS, Integration 478 mit Docker), +1282 seit 3.75, alle grün (4 übersprungen: symbolische Links unter Windows). Coverage Zeilen 92,4 %, Zweige 86,4 % (Core 94,3/88,6 %, UI 88,9/82,9 %, Mcp 91,8/86,0 %, AppTrace 79,7/64,5 %). Mutations-Stichprobe: 442 Brüche, 305 gefangen; die Überlebenden mit Folge stehen in Teil C.

## Ohne Befund geprüft (Auszug)

- **Sperren (ADR 0006/0019/0021/0053):** `OracleCommand` entsteht weiter nur in `OracleSession`, seit 3.75.0 kein neuer Ausführungsweg; `IWriteSession` ist `internal` und steht in `ReadOnlyTests`. Umgehungsversuche (Kommentare in `FOR UPDATE`, `;` in Literal und `q'[…]'`, `WITH FUNCTION`, zwei Statements, gequotete Schlüsselwörter, Pragma) scheitern. Lücke: A20.
- **SQL und DDL am richtigen Ort,** Werte als Binds, Namen gequotet, PK → ROWID; auch die neuen Dictionary-Abfragen (WP-86/87/88/119).
- **Transaktionen:** Flush mit Savepoint, Undo/Redo, Commit mit verlorener Session, DDL nur ohne offene Transaktion.
- **R13 und R14 halten:** `ReadSession`/`OwnSession`, Keep-alive nebeneinander, Neuverbinden, `GuardAsync`/`LeaveAsync`, `NativeExit`, `CrashedPages`, `ExitGuard`, `SessionEnd`. Lücken: A6 (LOB), A7 und A8 (laufende Abfrage, Export), Rückschritt A13.
- **Agenten:** unsichtbare Spalten nur auf Nennung, ausgeblendete nie; Links, Vorlagen und Importe lockern weder Freigabe noch Prod-Schutz. Lücke nur in Fehlertexten (A22).
- **Kein XSS-Weg:** kein `MarkupString` aus Daten, Monaco-Hover als untrusted Markdown, CSP-Hashes aller sieben Seiten nachgerechnet.
- **Persistenz:** alle JSON-Dateien über `AtomicJsonFile`/`VersionedJsonFile`, neuere nie überschrieben.
- **Host:** Startreihenfolge, Pipes mit `CurrentUserOnly` und Grenzen, Prozesse mit `ArgumentList` und Zeitgrenze, SHA-Pins der Actions. Kein anfälliges Paket, Runtime 10.0.16 aktuell.
- **Bestandsaufnahme UI:** 4550 resx-Keys (+311, einer tot: B1), Deutsch vollständig; 106 JS-Exporte und 45 `[JSInvokable]` alle genutzt; 91 Icons genutzt; 1243 CSS-Klassen, keine tot; 58 Einstellungen, jede wirkt.
- **Doku:** 361 relative Links leben, 187 von 187 Regel-Globs treffen, ADR 0001–0073 lückenlos, jede „Added“-Funktion seit 3.76 steht in `docs/features.md`.
- **Fixes aus 3.75.0 greifen:** A1–A5, A7–A25, A27, A28 (soweit prüfbar), B1–B7, D1, D4–D6, D8–D12. C1–C14 greifen (C4 nur unter Linux: C12). Nur teilweise: A26 (A33 hier), D2 (D3 hier), D3 (D4 hier), D7 (D8 hier). Aus R11: A1 und A4 nur teilweise (A4 hier).

## Teil A – Fehler und Sicherheit

`Core/` = `src/FerretSharp.Core/`, `UI/` = `src/FerretSharp.UI/`, `App/` = `src/FerretSharp.App/`.

### Schwer

| # | IDs | Ort | Befund | Sicherheit |
|---|---|---|---|---|
| A1 | RE1 | `Core/ClrModel/CodeGen/LinqFilter.cs:52`, `CSharpRows.cs:136, 144, 153` | **Ein Datenbankwert mit Zeilenumbruch wird zu C#-Code.** Übersprungene Filter und Spalten ohne Property stehen als `// …`-Kommentar im erzeugten Code; der Wert geht ungeschützt hinein, der Umbruch beendet den Kommentar.<br>Szenario: Ein Freitext enthält `x⏎}; <beliebiger Code>; //`, die Spalte hat keine Property. Per Zellmenü danach filtern (WP-106 übernimmt den Text samt Umbruch), „In der LINQ-Konsole öffnen“: Der Rest steht als Code da und läuft beim Ausführen mit den Rechten des Nutzers. Im Alltag: mehrzeilige Bemerkung, „Als C#-Objekt kopieren“ → kompiliert nicht.<br>`EntityCode` und `SqlComment` haben den Schutz, diese Stellen nicht. Vom Agenten als M gemeldet, hier S: fremder Text wird ausführbar.<br>Vorschlag: `CSharpCode.Comment(text)` an allen Stellen, auch U+2028/2029/0085. | nachgeprüft (Code); braucht den Klick auf „Ausführen“ |

### Mittel

| # | IDs | Ort | Befund | Sicherheit |
|---|---|---|---|---|
| A2 | SE3 | `Core/Query/SqlEditor/SqlRedaction.cs:20-50` | **Passwörter bleiben stehen**, gegen „Passwörter nirgends“ (`CLAUDE.md` §2). `GRANT … TO a, b IDENTIFIED BY geheim1, geheim2` behält das zweite, `BEGIN EXECUTE IMMEDIATE 'ALTER USER app IDENTIFIED BY geheim'; END;` das einzige – im SQL-Verlauf (auch Prod) und im Log. Vom Agenten als K gemeldet.<br>Vorschlag: weitere Geheimnisse nach dem Komma maskieren, Literale mit `IDENTIFIED BY` ganz maskieren. | nachgeprüft |
| A3 | DB1 | `Core/Query/ValueInput.cs:160`, `DateRange.cs`, `LinqFilter.cs` | **Filter „31.12.9999“ macht den Tab unbrauchbar.** `AddDays(1)` läuft über. Betroffen: `=`, `≠`, `>`, `≤`, „in“, „zwischen“ ohne Uhrzeit. Die Ausnahme landet in der ErrorBoundary; der Filter steht im Tab-Zustand, „Neu laden“ scheitert wieder. „Gültig bis unbegrenzt“ ist ein Alltagswert.<br>Gleiche Ursache: `01.01.0001 +01:00` (Filter, Zelle) und Runden in `WrittenKey` über `DateTime.MaxValue`.<br>Vorschlag: `DateRange` ohne obere Grenze am letzten Tag; die Nebenstellen melden den vorhandenen Fehlertext. | nachgeprüft |
| A4 | DB2 | `Core/Data/ChangeTracker.cs:868-884`, `WrittenKey.cs:64` | **Geschriebene Zeilen zeigen bei TSTZ, TIMESTAMP(8/9), LOB, INTERVAL, BINARY_* und großen Zahlen weiter falsche Werte** (Rest von R11 A1/A4). `Store` lässt diese Spalten weg.<br>Szenario: `ERSTELLT_AM TIMESTAMP WITH TIME ZONE DEFAULT SYSTIMESTAMP`, neue Zeile, Ctrl+S → das Grid zeigt NULL bis zum Commit; bewusst auf NULL setzen gilt als „unverändert“. Setzt ein Trigger die Spalte, meldet die nächste Änderung einen Konflikt mit sich selbst.<br>Vorschlag: Anzeige und Vergleich nehmen die gelesene Zeile ganz; `ExactlyWritable` entscheidet nur noch über das Zurückschreiben. | nachgeprüft |
| A5 | DB3 | `Core/Oracle/OracleDataAccess.cs:602-604` | **Ein TSTZ-Wert am Rand macht die Tabelle unlesbar.** `0001-01-01 00:00 +01:00` (typisch: `DateTime.MinValue` aus .NET), `9999-12-31 23:59:59 -05:00` und Offsets mit Sekunden passen nicht in `DateTimeOffset`; `ReadRow` wirft, der Tab geht in die ErrorBoundary.<br>Vorschlag: dann den Text als nicht editierbaren Wert liefern. | Code nachgeprüft; im Container zu messen |
| A6 | ST1 | `UI/Components/Grid/LobEditorDialog.razor:281` | **Das Lesen eines LOBs ist nie abbrechbar.** Dialog mit großem BLOB schließen: Das Lesen hält die Session des Workspaces weiter, alles dahinter wartet, ein Commit gilt nach 5 s als Hänger, „Session trennen“ rollt dann alles zurück. Bei stillem VPN fehlt der Ausweg ganz (R13 A5 zählt nur abgebrochene Aufrufe).<br>Vorschlag: Token des Dialogs, Abbruch in `Dispose`. | nachgeprüft |
| A7 | ST2 | `WorkspaceLifecycle.Satellites.cs:98`, `.Windows.cs:155` | **Verschieben und Abkoppeln brechen eine laufende Abfrage ab**, gegen ADR 0065/0066 („nicht, solange auf der Session etwas läuft“). `HoldsSession` kennt kein SELECT und keinen LINQ-Lauf; ein Skript `UPDATE; SELECT; UPDATE` bleibt halb gelaufen stehen.<br>Vorschlag: Läufe von SQL-Editor und LINQ-Konsole für ihre ganze Dauer anmelden, die Ablehnung fragt sie mit ab. | nachgeprüft |
| A8 | ST3 | `WorkspaceLifecycle.cs:221`, `.Connections.cs:195-245`, `LostWork.cs` | **Trennen, Workspace schließen, Löschen und Neuverbinden brechen einen Export ohne Frage ab.** Beenden fragt seit 3.44.0 A5, Verschieben lehnt ab.<br>Vorschlag: dieselbe Frage auch hier. | nachgeprüft |
| A9 | ST4 | `UI/Components/Sql/SqlView.razor:784, 889` | **„Ausführen“ mit neuem Bind wartet ohne Anzeige, Grenze und Abbruch** auf den Typvorschlag über die Explorer-Session (nach dem Verbinden 12–21 s, über eine stille Strecke Minuten); alle Knöpfe sind gesperrt.<br>Vorschlag: im Lauf nur den schon geladenen Typ nehmen, nichts lesen. | nachgeprüft |
| A10 | ST5 | `SqlView.razor:989` | **Während des Rollbacks vor DDL gilt der Tab als frei.** `_confirm` ist weg, `_starting` und `_running` sind falsch: Ein zweiter Start läuft danach neben dem DDL im selben Tab, „Abbrechen“ trifft nur einen Lauf. Ein Doppelklick in der Bestätigung liefe zweimal (Verdacht).<br>Vorschlag: die Bestätigung nur einmal annehmen, bis zum Ende als belegt führen. | nachgeprüft; Doppelklick Verdacht |
| A11 | UI1 | `UI/Components/Grid/TabView.razor:47, 807`, `SqlResultGrid.razor:816`, `ResultFooter.razor:58`, Hilfe im SQL-Tab | **„Formular“ im Tab-Fenster schaltet das Dock des Hauptfensters um** und speichert das; im Tab-Fenster passiert nichts. „?“ öffnet die Hilfe hinter dem Tab-Fenster.<br>Vorschlag: dort kein Formular anbieten; die Hilfe holt das Fenster nach vorn. | nachgeprüft |
| A12 | UI2 | `UI/Components/Schema/TableLink.razor:7`, `AuditStatusLine.razor:188`, `GrantListView.razor:385` | **Tabellen-Links im Tab-Fenster öffnen im falschen Workspace** – im aktiven der Verbindung statt in dem des Tabs: andere Session, andere Transaktion.<br>Vorschlag: `ShellState.OpenTable` ohne Workspace-Angabe wie die übrigen `Open*`. | nachgeprüft |
| A13 | PH1 | `App/Program.cs:50-62`, `App.xaml.cs:294` | **Neustart direkt nach dem Beenden: kein Fenster, keine Meldung** (Rückschritt durch R14 A17). Das Schließen über ein stilles VPN dauert Sekunden, die Link-Pipe nimmt „Fenster nach vorn“ noch an, der UI-Thread endet aber gerade. Ein Link geht ebenso verloren.<br>Vorschlag: Beim Beenden schließt die Pipe zuerst; der zweite Start wartet auf das Prozessende und startet dann normal. | nachgeprüft (Code) |
| A14 | SE1 | `Core/Connections/Transfer/ConnectionImportPlan.cs:188, 353` | **Import ohne Grenze für Verbindungen, Abgleich O(n²) im UI-Thread:** 20.000 Einträge (2,2 MB) = 13,7 s Stillstand aller Fenster, 16 MB über 10 min.<br>Vorschlag: Grenze, Abgleich über Schlüssel. | nachgeprüft; Zeiten vom Agenten gemessen |
| A15 | SE2 | `Core/Connections/OracleAddress.cs:32`, `UI/Shell.razor:435` | **Ein Link mit zu großem Port wirft** (`int.Parse`), entgegen „`Parse` wirft nie“. Beim Start per Link bricht die Initialisierung der Shell ab, Agenten-Anfragen nimmt danach niemand mehr an.<br>Vorschlag: `TryParse`, 1–65535; `TakeLinks` beim Start abgesichert. | nachgeprüft |
| A16 | RE2 | `Core/Compare/CompareExport.cs:58` | **Markdown des Schema-Vergleichs maskiert nur `\|`:** `CHECK (VON<BIS AND BIS>0)` steht im Ticket als `CHECK (VON0)`.<br>Vorschlag: die Regel aus WP-107 gemeinsam nutzen. | nachgeprüft |
| A17 | RE3 | `UI/State/Schema/QueryDesignEditor.cs:115`, `UI/Components/Schema/ColumnsView.razor:24` | **Zwei Spaltensuchen folgen nicht der gemeinsamen Regel:** „lieferort“ findet `LIEFER_ORT` in der Karte des Abfrage-Designers nicht, der Property-Name in „Spalten“ nichts. | nachgeprüft |
| A18 | RE4 | `UI/Components/Connections/ConnectionsPage.razor:170`, `ConnectionMenuBody.razor:36` | **Eine verlorene Verbindung heißt dort „verbunden“,** im Umschalter „Verbindung verloren“.<br>Vorschlag: eine Komponente für alle drei. | nachgeprüft |

### Klein

| # | IDs | Befund |
|---|---|---|
| A19 | DB4 | `OracleDataAccess.ReadByKeysAsync` liest breite Zeilen ohne `FetchRows` (WP-86): beim Kopieren von 5.000 Zeilen einer breiten Tabelle rund 35 statt 2 Roundtrips je Statement. |
| A20 | DB5 | Der Schemaweg nimmt `ALTER FLASHBACK ARCHIVE … PURGE` und `DROP FLASHBACK ARCHIVE` (löschen Historie ohne Papierkorb). → Entscheidung 2. |
| A21 | DB6 | Filter auf eine Zahl mit mehr als 28 Stellen sagt „keine Zahl“. → eigene Meldung. |
| A22 | SE4 | Fehlerantworten an Agenten (`FerretMcpServer.Failed`) gehen ohne `AnswerText`-Schutz hinaus: unsichtbare oder umdrehende Zeichen aus `RAISE_APPLICATION_ERROR` kommen roh an. |
| A23 | SE5 | „Als Tabelle kopieren“: lange Texte, die mit `+`, `-`, Leerzeichen oder Steuerzeichen vor `=` beginnen, verlieren Excels Textformat. (HTML sicher, Wirkung in Excel Verdacht) |
| A24 | SE6 | SQL formatieren: 400 offene Klammern (418 Zeichen) brauchen 4 s, 900 rund 12 s; die WebView steht so lange. → Tiefe und offene Klammern vorher über die Tokens prüfen. |
| A25 | ST6 | `SchemaCache.GetColumnsAsync`: Ein gescheitertes Lesen, auf das niemand wartet, bleibt im Cache; die nächste Spaltensuche zeigt den alten Fehler. |
| A26 | ST7 | `FilterPresetService` rechnet die neue Liste vor dem Warten: Zwei schnelle Änderungen überschreiben sich. |
| A27 | ST8 | `ExportStatus.ResetOwnSession` meldet ohne Verbindung (`on:`). |
| A28 | UI3 | `SessionStuckStatus` zeigt nach einem Workspace-Wechsel bis zu 2 s den Zustand des vorigen. |
| A29 | UI4 | `.palette-note`: Fehler der Spaltensuche mit Kontrast 2,5:1. |
| A30 | RE5 | `SqlCode` zerlegt SQL selbst und kennt weder `/* … */` noch `q'[…]'`: Ein Apostroph im Kommentar färbt den Rest als Text. |
| A31 | RE6 | Zwei Regeln für Markdown-Code-Spannen (`ScriptHeaderHelp`, `SqlSchemaHover`). |
| A32 | RE7 | `ModelFileCheck` lässt unsichtbare und umdrehende Zeichen in Anzeigenamen durch (`VisibleText` nicht). |
| A33 | UI5, RE11 | Zeiten an `TimeText` vorbei (zehn Stellen, Rest von 3.75.0 A26); gerades `"?"` in `SqlView_ColumnsNotRead`; „Ein View“ in `HelpText.de.resx`. |

## Teil B – Struktur und Wiederverwendung

| # | IDs | Vorschlag | Aufwand |
|---|---|---|---|
| B1 | RE8, UI5, PH3 | **Toter Code:** resx `UndoWrittenMeanwhile`, `SqlFormatResult.Nothing`, Parameter `ConditionBar.Details`, `Shell.Editing`, `@inject ConnectionGroups` in `RolloutDialog`, `ShellHostWindow.Shell`, `SatelliteHostWindow.Satellite`, `LetterIndexBar.KeyOf`, `GridAuditChanges.View`, `ProjectCodeChange.Request`, `SubgraphCopyDraft.Modes`. Nur von Tests genutzt: `ConnectionGroups.All`, `ShellState.OpenScript`, `QueryDesignEditor.Select`, `ListSelection.Clear`/`Count`, `SqlScript.Terminated`, `ShortcutMap.HasYielded`. | S |
| B2 | PH3, RE11 | **Fensteraufbau einmal:** WebView-Start, Absturzschutz, die Regel „nur https verlässt die App“ und `BringForward` stehen in `ShellHostWindow` und `SatelliteHostWindow` doppelt. | S |
| B3 | PH4, RE9, UI5 | **Kommentare:** Host-Kommentare aus der Zeit vor dem HWND-WebView (`DisplayWatch`, `UiStallMonitor`, `Program`), `StartAgain` nennt immer den Render-Thread; vier verrutschte `<summary>`, einer in `grid.js`. Dazu ein Test gegen zwei `<summary>` hintereinander. | S |
| B4 | RE10 | `AuditGroupTemplates` heißt nach einem von drei Nutzern, der Block steht dreimal im Markup. | S–M |
| B5 | RE11 | Kleine Kopien ohne Abweichung: `KindText(CompareKind)`, Adresse + „(TNS)“ fünfmal, Lade-Gerüst `GrantListView`/`SynonymListView`, Vervollständigung mit leerem Ergebnis. | je S |

Nicht aufgenommen: die Klone ohne Abweichung aus der Liste von RE (`StatementRunner` Write/PlSql, `ColumnMenu`/`ResultColumnMenu` u. a.) – bewusst getrennt oder ohne Gewinn.

## Teil C – Tests

| # | IDs | Befund / Vorschlag |
|---|---|---|
| C1 | TE1 | **M** Skript-Datei am SQL-Tab (`UI/Components/Sql/SqlView.Scripts.cs`): stilles Neuladen, Fragen und Überschreiben ohne Test – fällt eine Bedingung weg, ersetzt ein `git pull` den Text des Nutzers. → Entscheidung als State-Klasse nach `UI/State/Scripts`, dort testen. |
| C2 | TE2 | **M** „Schreiben“ und „Commit“ per Taste (`ShellActions.cs:66`, `SatelliteActions.cs:50`): Führte Ctrl+S in den Commit, bliebe alles grün. → Theory Aktion → Wirkung. |
| C3 | TE3 | **M** `SqlSchemaHintsTests.An_entity_name_is_fixed_to_its_table` und `A_property_name_is_fixed_to_its_column` bleiben ohne ihre Regel grün (die Editierdistanz findet dasselbe). → Namen, die weiter entfernt sind. |
| C4 | TE4 | **M** Fixes ohne Test, der ohne sie scheitert: WP-108 #2/#5/#11/#12 (`SqlView.razor:660-705`), R12 B12 (`WorkspaceEditing.cs:657`), R12 A6 (`WorkspaceLifecycle.PendingImport.cs:47, 74`), `QueryNodeEditor` mit Gruppe, R11 A13 (`WorkspaceEditing.cs:816`). |
| C5 | TE5 | **M** `EntityCodeChanges` schreibt in den Arbeits-Klon: Nullbarkeit ohne `NullableReferences` (`:617`), reine Längenänderung (`:372`), leere Klasse, Initialisierer nach NOT NULL ohne Test. |
| C6 | TE6, PH | `ModelHostProcessTests.A_crash_in_a_request…` flackert, weil `LinqConsoleHost.RequestAsync` die Fehlerausgabe liest, bevor sie da ist – in der App fehlt dann der Grund des Absturzes. → mit Grenze auf das Ende warten. (nachgestellt) |
| C7 | TE7 | Feste Pausen: `SessionLifetimeTests.cs:168, 202, 318`, `DbMeasureTests.cs:44`, `SpinWait` in `SqlSchemaHintsTests.cs:401`. |
| C8 | TE8 | `LinqFilterGroupTests.cs:122`, `LinqConsoleTests.cs:54, 259` verschweigen `result.Exception`. |
| C9 | TE9 | `OutOfBandBreakTests.cs:45`: 24,5 s, unter Last nahe an der Grenze. → kleinere Abfrage. |
| C10 | TE10 | Bedingungen, deren Wegfall niemand merkt: `FkLink.cs:42`, `TableDesign.cs:80, 83`, `RowWatch.cs:63`, `SqlNames.cs:158`, `CellCopies.cs:242`, `WatchRunner.cs:230`. |
| C11 | TE11 | `Twelve_silent_connections_are_all_pinged…` prüft „all pinged“ nicht. |
| C12 | PH2 | CI: Hang-Dump nur im Linux-Job (Rest von 3.75.0 C4). |

**Überflüssig**

| # | Test(s) | Vorschlag | Fängt den Fehler danach |
|---|---|---|---|
| C13 | `SessionLifetimeTests.A_lost_read_session_is_closed` | Assert übernehmen, streichen | `ReadSessionTests.A_lost_session_is_dropped_and_the_next_read_opens_a_new_one` |
| C14 | `SessionLifetimeTests.After_a_cancelled_read_that_hangs_the_next_one_gets_a_new_session` | Assert übernehmen, streichen | `A_read_waiting_behind_the_one_that_hung_runs_on_the_new_session` |
| C15 | `ShellWindowTests.Jumping_to_a_connection_of_another_window_shows_its_explorer_there` | Assert übernehmen, streichen | `Showing_a_connection_of_another_window_shows_it_there_and_brings_that_window_forward` |
| C16 | `ConnectionTemplateUiTests.A_password_typed_into_the_user_field…`, `Without_a_user_nothing_is_connected` | ein `[Theory]` | dieselben Fälle |
| C17 | `ConnectionStoreTests.Corrupt_file_raises_store_exception` | als `InlineData` | `Every_unreadable_file_raises_a_store_exception` |
| C18 | `SqlScriptPlanTests.Dml_on_a_read_only_workspace…`, `Ddl_on_a_read_only_workspace…` | ein `[Theory]` | dieselben Fälle |

## Teil D – Doku und CLAUDE.md

| # | IDs | Befund / Vorschlag |
|---|---|---|
| D1 | DO1 | **M** Möglicher Name aus der Kundendatenbank (Verdacht): das Beispiel für vermutete Beziehungen in `CHANGELOG.md` (3.81.0), `docs/features.md`, ADR 0068, `wp-87-inferred-relations.md`, `InferredRelations.cs` und Tests; der Anfang eines Spaltennamens in `fix-column-list-names.md`. → neutrale Namen. |
| D2 | DO2 | **M** `docs/features.md:114`: Der Anfang eines Satzes fehlt seit 3.82.0. |
| D3 | DO3 | **M** Sieben Protokolle ohne Release im Kopf (3.77.0, 3.77.1), zum dritten Mal. → setzen, `DocsTests` prüft es. |
| D4 | DO4 | **M** Regeln wieder 190 KB (+26 %): `oracle.md`, `connections.md`, `mcp.md`, `ddl.md`, `app-host.md`, `ui-monaco.md` nach dem Muster vom 2026-12-22 kürzen. |
| D5 | DO5 | **M** `connections.md:23` zählt den ganzen Bereich ORA-12150…12699 als Netzfehler; `ReconnectPolicy` nimmt seit R13 die Anmeldefehler darin aus. |
| D6 | DO6 | Backlog: `bugs.md:36`/`tests-tools.md:27` doppelt (und mit C6 erledigt), `tests-tools.md:4, 16` teils erledigt, `bugs.md:28` alter Name, `compare-designer-audit.md:9` doppelt mit WP-43. |
| D7 | DO7 | `architecture.md:93`: `HIDDEN_COLUMN = 'NO'` gilt seit WP-119 nicht mehr. |
| D8 | DO8 | Tastentabelle: `OpenInNewWindow`, `TabInOwnWindow` fehlen (dritter Fall). |
| D9 | DO9, DO10 | `architecture.md`: `unfinished-exit.json` in 1.7 und der Rollout fehlen. |
| D10 | DO11, DO12 | Globs: `connections.md` lädt nicht bei den kurzlebigen Sessions, `landing-page.md` nicht bei `pages/`. |
| D11 | DO13 | Screenshots: `query-builder` zeigt den Stand vor WP-97. |
| D12 | DO14, DO15 | README (Coverage-Module, Lizenz des sql-formatter), READMEs der Bibliotheken, `ui-css.md` doppelt, ADR 0073 in `flows.md`, ADR-Status uneinheitlich. |
| D13 | DO16 | `CLAUDE.md` 15,7 KB: zwei Hinweise in §3 stehen schon in Regeln (~0,5 KB). |

## Fragen

Der Nutzer hat die Entscheidungen an Claude übergeben („überlegen was die beste Lösung wäre und diese dann umsetzen“, „ich vertraue dir da“, 2026-12-22). Die Antworten unten sind deshalb **von Claude im Auftrag entschieden**, nicht vom Nutzer im Einzelnen bestätigt.

1. **Umfang** – alles in einem Paket?
2. **A20** – `ALTER FLASHBACK ARCHIVE … PURGE` und `DROP FLASHBACK ARCHIVE` in die Liste „nie ausführen“?
3. **A8** – Export: fragen oder ablehnen?
4. **A11** – Formular im Tab-Fenster: ausblenden oder das Hauptfenster nach vorn holen?
5. **D1** – Namen ersetzen? Auch im veröffentlichten Release-Text und in der Git-Historie?
6. **B4, B5, D4, D11** – jetzt oder später?

## Entscheidungen (von Claude im Auftrag des Nutzers, 2026-12-22)

1. **Umfang** – Teil A bis D in **einem** Paket R15, wie bei R7 bis R14. Kein Release, kein Tag.
2. **A20** – Ja: dieselbe Klasse wie die vom Nutzer entschiedene Liste (Zeilen unwiderruflich weg). **Vom Nutzer bestätigt (2026-12-23)**, ebenso die Grenze von 2.000 Verbindungen je Importdatei (A14).
3. **A8** – Fragen, mit demselben Dialog wie beim Beenden: Der Nutzer will ja weg, ein Ablehnen hielte ihn auf.
4. **A11** – Ausblenden: ADR 0066 sagt „kein Formular“. Die Hilfe bleibt und holt das Fenster nach vorn.
5. **D1** – Im Repo durch neutrale Namen ersetzen, das schadet auch dann nicht, wenn der Verdacht falsch ist. Der Release-Text auf GitHub und die Git-Historie bleiben unangetastet. **Antwort des Nutzers (2026-12-23):** Der Beispielname für vermutete Beziehungen war erfunden, es ist nichts zu bereinigen.
6. **B4, B5** – ins Backlog (kein Fehler, nur bei Gelegenheit), ebenso **D11** (braucht neue Aufnahmen mit der App). **D4** – die Regeln, die R15 ohnehin anfasst; der Rest ins Backlog.

Verdachtsfälle werden vor einer Änderung nachgestellt bzw. gemessen; was sich nicht bestätigt, kommt mit Begründung ins Protokoll.
