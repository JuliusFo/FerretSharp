# Gesamt-Review 3.86.0 (2026-12-28)

Auftrag des Nutzers (2026-12-28): `/complete-code-review`, ohne eigenen Schwerpunkt. Ein Gesamt-Review über die ganze Solution mit denselben Punkten wie 3.83.0 – toter Code, Duplikate, Lesbarkeit, Architektur, Sicherheit, Projekt- und Ordnerstruktur, Tests, Doku. Seit 3.83.0 dazugekommen:
- R15 bis R35, WP-121 (Verbindungen in der Leiste), WP-80 (Beziehungsfilter), WP-45 (Mitschnitt mit Quellzeile), WP-123 (Beispiel-Solution) und rund ein Dutzend Fixes, größtenteils in Tiefen-Reviews gelesen
- neu in 3.86.0 und bisher nur in Branch-Reviews gelesen, deshalb hier der Schwerpunkt der Agenten: WP-43 (Datenqualität), WP-120 (Schema-Verlauf), WP-124 (Verlauf einer Zeile)

Acht parallele Agenten nach Themen, nur lesend, auf `87e4c290` (Tag v3.86.0): DB-Zugriff (DB), Zustand/Nebenläufigkeit (ST), UI/JS/CSS (UI), Host/Prozesse/Build (PH), Sicherheit (SE), Wiederverwendung/toter Code (RE), Tests (TE), Doku (DO). Befunde aus `docs/reviews/review-3.83.0.md`, den Tiefen-Reviews seither und dem Backlog wurden nur gemeldet, wenn ihre Umsetzung fehlt oder fehlerhaft ist. Doppelte Befunde sind zusammengeführt (alle IDs genannt). **Nachgeprüft** = zusätzlich von Hand im Code bestätigt; sonst die Einschätzung des Agenten.

**Stand:** umgesetzt mit R36 (Protokoll `docs/work-packages/r36-review-3.86.md`); D2, D7 und der Rest von C9 stehen in `docs/backlog/tests-tools.md`.

Schwere: **S** falsche Daten, Datenverlust, Sicherheitslücke, Hänger · **M** falsches Verhalten in realistischen Fällen oder klare Wartungslast · **K** Kleinkram.

Build und Tests auf dem Snapshot: `dotnet build -warnaserror` ohne Warnung; 9745 Tests (Core 6265, UI 2871 inkl. bUnit und JS, Integration 609 mit Docker), +2758 seit 3.83.0, alle grün. 7 übersprungen: sechsmal symbolische Links unter Windows, einmal ein nur ausdrücklich gestarteter Test. Coverage Zeilen 94,6 %, Zweige 89,4 % (Core 95,5/90,3 %, UI 93,0/87,4 %, Mcp 89,5/87,7 %, AppTrace 86,6/79,0 %).

Gegenproben (90 gezielt gewählte Brüche, ohne Integrationstests): Von den Brüchen in Fixes aus R16 bis R35 fielen 24 von 28 auf, von denen in WP-43, WP-120 und WP-124 nur 11 von 53. Die Folgen stehen in Teil C.

## Ohne Befund geprüft (Auszug)

- **Sperren (ADR 0006/0019/0021/0053):** `OracleCommand` entsteht weiter nur in `OracleSession`; WP-43, WP-120 und WP-124 bringen keinen neuen Ausführungsweg. Umgehungsversuche (Kommentar oder NUL in `FOR UPDATE`, vollbreite Zeichen, `q'…'`, `WITH FUNCTION`, zwei Statements, gequotetes Pragma) scheitern. Einzige Lücke: A8.
- **SQL und DDL am richtigen Ort,** Werte als Binds, Namen gequotet, PK → ROWID; `VERSIONS` sortiert bewusst in .NET (ADR 0079).
- **Transaktionen und Typen:** Flush mit Savepoint, DDL nur ohne offene Transaktion, NUMBER über 28 Stellen, TSTZ, TIMESTAMP(8/9), RAW, LOB. `ChangeTracker` nur in Auszügen gelesen (seit 3.85.0 unverändert).
- **Lebensdauern und stilles VPN:** Ereignisse werden abgemeldet, `JsModule` prüft nach dem Import, `ReadSession` gibt eine hängende Session selbst auf. Der Schema-Verlauf prüft höchstens einmal je Verbindung zugleich, seine Grenzen (20 s, 60 s, 5 min) greifen.
- **Persistenz:** alle JSON-Dateien über `AtomicJsonFile`/`VersionedJsonFile`, neuere nie überschrieben. Ausnahme wie dokumentiert: `.seen.json` und `.read.json` sind Cache.
- **Sicherheit:** Links mit Beziehungsfiltern, `report-exceptions.json`, Verlaufsdateien, Quellpfade aus PDB-Dateien und Agenten je von der Quelle bis zur Senke verfolgt; kein `MarkupString` aus Daten. Lücken: A2, A10.
- **Host:** Startreihenfolge, Pipes mit `CurrentUserOnly`, Prozesse mit `ArgumentList` und Zeitgrenze, SHA-Pins der Actions. Kein anfälliges Paket, Runtime 10.0.16 aktuell.
- **Bestandsaufnahme UI:** 5078 resx-Keys, keiner tot, Deutsch vollständig; 1301 CSS-Klassen, 123 JS-Exporte, 92 Icons, 60 Einstellungen, keine ohne Wirkung.
- **Doku:** rund 560 relative Links leben, 208 von 208 Regel-Globs treffen, ADR 0001–0079 lückenlos, 129 Tags mit CHANGELOG-Abschnitt, jede neue Funktion aus 3.85.0 und 3.86.0 steht in `docs/features.md`. Kein Verdacht auf Namen aus der Kundendatenbank.
- **Fixes aus 3.83.0 (R15) greifen:** A1–A3, A5–A8, A10–A28, A33 (bis auf B2 hier), B1, B2, C8, C12–C18, D1–D3, D5, D7, D9, D10, D13. Nur teilweise geprüft: A4, A9, D6, D12. Nur halb umgesetzt: B3 (A20 hier). Wiedergekehrt: D8 (D3 hier). Nicht einzeln nachgeprüft: C2–C6, C10, C11.

## Teil A – Fehler und Sicherheit

### Schwer

Keine.

### Mittel

| # | IDs | Ort | Befund | Sicherheit |
|---|---|---|---|---|
| A1 | ST1 | `UI/State/Model/QualityService.cs:383-413` | **Neuverbinden während einer Datenqualitäts-Prüfung markiert alle übrigen Einträge als „Fehlgeschlagen“.** Die Schleife endet nur bei Abbruch, anderem Schema oder `Lost`. `BeginReconnect` setzt `Lost` zurück, `Schema` wird erst null, wenn alle Sessions zu sind; `CheckReads` lehnt in dieser Zeit schon ab. Jede Ablehnung landet als Fehler am Eintrag, die alten Zahlen verschwinden, bis neu geprüft wird.<br>Vorschlag: `!active.IsConnected` beendet den Lauf; eine Ablehnung ohne Verbindung zählt nicht als Fehler des Eintrags. | nachgeprüft |
| A2 | SE1 | `Core/Query/SqlEditor/SqlRedaction.cs` (`CredentialPattern`, `HandsOverCredentials`) | **Passwörter in PL/SQL und Abfragen bleiben im SQL-Verlauf (auch Prod) und außerhalb von Prod im Log und Fehlerbericht.** Das Muster kennt nur `CREDENTIAL`, `PASSWORD`, `PASSWD`, `SET_AUTHENTICATION`. Durch gehen `utl_http.set_wallet(…, 'x')`, `utl_smtp.auth(…)`, `dbms_ldap.simple_bind_s(…)`, Variablen wie `v_passwort`, `p_pwd`, `kennwort`. Eine Abfrage (`SELECT f(p_password => 'x') FROM dual`) erreicht die Prüfung nie.<br>Vorschlag: Muster erweitern; in Abfragen und DML wie bei Triggern nur die Argumente des Aufrufs maskieren, damit `LIKE '%PASSWORD%'` lauffähig bleibt. → Frage 1. | nachgeprüft |
| A3 | PH1 | `ModelHost/FilterMembers.cs:22`, aus `ModelReader.cs:30` | **Mit EF Core 11 lädt kein C#-Modell.** Der ModelHost ruft `IReadOnlyEntityType.GetQueryFilter()` direkt auf; in 10.0.16 ist es veraltet, in 11.0.1 fehlt es. Das wirft `MissingMethodException` schon beim JIT, das `try` um den Aufruf hilft nicht. Trifft jedes Projekt auf EF Core 11, auch ohne Abfragefilter. Das Projekt des Nutzers läuft auf EF Core 8 und ist nicht betroffen.<br>Vorschlag: per Reflexion zuerst `GetDeclaredQueryFilters()`, sonst `GetQueryFilter()`; `EfMembers.txt` um 11 erweitern. Erledigt auch die benannten Abfragefilter aus EF Core 10 (Backlog). | nachgeprüft (Quelltext EF Core 10.0.16 und 11.0.1), Ladefehler abgeleitet |
| A4 | TE6 | `UI/Components/Sql/SqlView.Scripts.cs:470-560` | **Zwei Prüfungen der Skriptdatei überholen sich.** `CheckScriptFileAsync` läuft beim Öffnen und bei jeder Änderung der Bibliothek nebeneinander. Endet die ältere zuletzt, löscht sie mit ihrem alten Hash den Hinweis „Datei fehlt“; „Speichern“ fragt dann, ob eine nicht vorhandene Datei ersetzt werden soll. Der Test `Saving_makes_the_personal_folder_again` wackelt deshalb (mit Verzögerung rot in 14 von 24 Läufen).<br>Vorschlag: Prüfungen nummerieren, eine überholte verwirft ihr Ergebnis. | nachgeprüft |
| A5 | UI1 | `UI/Components/Pages/ReportQuality.razor:15-19, 211-222, 287-290` | **Was die Datenqualität gerade prüft, ist bei vielen Beziehungen nicht zu sehen und nicht zu überspringen.** Name, Laufzeit und „Überspringen“ stehen nur in der Zeile. Ab der 26. einer Gruppe, bei zugeklappter Gruppe, „nur Befunde“ oder Suche fehlt sie; der Kopf nennt nur „40 von 300“. Hängt ein Scan, bleibt nur der Abbruch des ganzen Laufs.<br>Vorschlag: laufenden Eintrag mit Laufzeit und „Überspringen“ in den Kopf. | nachgeprüft |
| A6 | RE1 | `Core/ClrModel/Report/ModelReport.cs:171`, `Core/Quality/CheckedRelations.cs:53`; vollständig: `UI/State/Schema/ModelConstraintOffer.cs:30` | **„Constraint anlegen“ steht dreimal, zweimal ohne Synonym-Prüfung.** Für eine Tabelle hinter einem Synonym graut die Ansicht „Constraints“ den Knopf aus, Bericht und Datenqualität bieten ihn an; Agenten lesen „a constraint could be created as it is“.<br>Vorschlag: `ModelConstraintOffers` nach `Core/Schema`, beide Stellen leiten daraus ab. | nachgeprüft |
| A7 | RE2 | `UI/State/Schema/SchemaHistoryView.cs:48`, `UI/Components/Shell/SchemaHistoryDialog.razor:157` | **Die Suche im Schema-Verlauf folgt nicht der gemeinsamen Suchregel.** „kunde adr“ findet `KUNDE_ADRESSE` im Explorer, im Verlauf steht „Nichts gefunden“ – das liest sich als „nichts geändert“. Muster von A17 (3.83.0).<br>Vorschlag: `TextSearch`. | nachgeprüft |

### Klein

| # | IDs | Befund |
|---|---|---|
| A8 | DB1 | `SqlClassifier.cs:111`: `ALTER MATERIALIZED VIEW … TRUNCATE/DROP PARTITION` läuft als normales DDL, dasselbe mit `ALTER TABLE` ist gesperrt. Ein Refresh holt die Zeilen nur zurück, wenn die Basiszeilen noch da sind. Einordnung nachgeprüft; ob Oracle das Statement so ausführt: Verdacht, vorher im Container messen. → Frage 2. |
| A9 | DB2 | `OracleDataAccess.cs:386-414`: Der Verlauf einer Zeile liest als einziger Weg mit ganzen Zeilen ohne `FetchRows`. Bei 73 Spalten und 500 Versionen gerechnet rund 35 Roundtrips statt 2. Vorschlag: `FetchRows(reader, MaxVersions + 1)` und ein Fall in `RoundTripTests`. (nachgeprüft, Zahl gerechnet) |
| A10 | SE2 | `FerretMcpServer.cs:266-290`: Antworten an Agenten markieren nur Zeichen der Kategorie Cf, Fehlertexte alle aus `VisibleText.IsHidden` (auch Variantenwähler, U+3164, U+2800). Versteckter Text in einem Wert kommt so unmarkiert beim Modell an. Vorschlag: `IsHidden` je Rune; Preis: `❤️` erscheint als `❤\uFE0F`. (nachgeprüft; Wirkung auf ein Modell Verdacht) → Frage 3. |
| A11 | ST2 | `SinceLastVisitService` (`StampsAsync`, `UnitsAsync`): Findet die Hintergrundprüfung die Verbindung verloren, steht das nur im Log. Ohne Keep-alive kommen Banner und Neuverbinden erst mit dem nächsten Klick. Vorschlag: wie der Keep-alive melden. |
| A12 | ST3 | `QualityService.SaveAsync`: Scheitert das Speichern der Prüfergebnisse, merkt es niemand; nach dem Neustart stehen die alten Zahlen da. Vorschlag: `LogWarning` wie im Schema-Verlauf. |
| A13 | UI2 | `RowHistoryDialog`, `QualityFixDialog`, `SchemaHistoryDialog`: Esc ist tot, nachdem der gedrückte Knopf verschwindet (der Fokus fällt auf die Seite). Vorschlag: einmal zentral in `dom.js trapFocus`, der Sonderweg der Serverlast entfällt. (Code nachgeprüft, nicht in der App) |
| A14 | UI3 | `RowHistoryDialog.razor:91-98`: Ein geänderter langer Wert ist abgeschnitten, der Tooltip nennt nur den vorherigen; markieren und kopieren geht nicht, auch nicht beim Fehlertext. Vorschlag: Tooltip „Jetzt … / Vorher …“, Text markierbar. |
| A15 | UI4 | Plaketten „eingefügt“/„neu“, UK und Synonym haben hell 2,7 bis 3,3 : 1 statt 4,5 : 1 (`--test`, `--dev` als Textfarbe; Lücke von R25 K4). Vorschlag: Text-Tokens, beide in `ContrastTests`. („neu“ nachgerechnet: 2,66 : 1 hell, 4,23 : 1 dunkel) |
| A16 | UI5 | Der Schema-Verlauf sagt „FerretSharp hält fest, was sich unterscheidet“, auch wenn „Änderungen seit dem letzten Besuch“ aus ist. Vorschlag: eigener Hinweis mit Link zur Einstellung. (nachgeprüft) |
| A17 | RE3 | „Verlauf der Zeile“ zeigt Spalten anders als „Zeilen vergleichen“: angeheftete nicht vorn, ohne Kennzeichen „unsichtbar“, ohne den Tooltip mit dem C#-Member. |
| A18 | RE4 | `ModelReportIssues.cs:86`: eigene `ShortName` ohne geschachtelte und generische Typen; „Neu seit …“ nennt eine Klasse anders als der Bericht. Vorschlag: `ClrModelMapping.ShortName(ClrType)`. |
| A19 | RE5 | ORA-41900 (fehlendes Recht in neuerem Oracle 23) kennt nur `DataDiffErrors`; ein `UPDATE` ohne Recht hieße „Oracle hat die Änderung abgelehnt“ statt „Keine Rechte“. **Verdacht**, im Container messen. |
| A20 | PH2 | `App.xaml.cs:535`: Auch nach einem WebView-Absturz steht „Restarting after the display failed“ im Log (R15 B3 nur halb). Vorschlag: neutral formulieren, den Grund loggt der Aufrufer. (nachgeprüft) |
| A21 | PH3 | Meldet ein späteres 10.0-SDK .NET 8 als ausgelaufen (NETSDK1138), bricht `-warnaserror` in jedem PR: ModelHost, Beispiel-App und `FakeEfApp` sind bewusst `net8.0`. Vorschlag: `CheckEolTargetFramework=false` in den drei Projekten. **Verdacht** (Zeitpunkt offen). |

## Teil B – Struktur und Wiederverwendung

| # | IDs | Vorschlag | Aufwand |
|---|---|---|---|
| B1 | DB3 | `Query` und `Compare` hängen seit WP-120 gegenseitig voneinander ab: `SqlAnalysis.DdlObjectsOf` samt `DdlModifiers` nach `Compare/OwnDdl`. | S |
| B2 | UI7, RE6 | „Heute Uhrzeit, sonst Datum und Uhrzeit“ steht in `QualityRows`, `ReportPage`, `NoticeStatus`, `ServerLoadPage` und `DataDiffRows.StartText` (dort an `TimeText` vorbei, der Wächter-Test sieht es nicht) → `TimeText.Short(at, now)`. | S |
| B3 | RE6 | Dieselbe Beziehung in zwei Schreibweisen auf der Berichtsseite → `QualityRows.Describe` für beide. Schlüsseltext dreimal (`RowForm`, `ChangeOverview`, `RowHistoryRows`): nur bei Gelegenheit. | S |
| B4 | RE7, UI7 | Tot, ohne Aufrufer: `FkNavigation.Inherited(table, rows, reference)`, `TableLink.Add(…, string)`, `RelatedTableLoader.EnsureAsync` ohne `tables`, `ReportExceptions.Tables`, `QuietTimer.Quiet`, `RelationDiagram.Options`, `FileEdits.Root`, `ModelDrift.Table`, `MenuButton.Disabled`, kaskadierte Parameter in `ConnectionsPage`, `ConnectionSwitcher`, `WorkspaceBadge`. Nur von Tests benutzt und zu löschen: `DisplayNames.Touches`, `RowComparison.Compare(TableDetails, …)`, `AuditView.BaseTable`; deren Tests auf den Weg der App umstellen. | S |
| B5 | RE8 | Falsche Kommentare: `cref` auf `ChangeTracker.LobsWrittenAt` (`FerretGrid.razor:788`) und `BindType` (`OracleTypeMapper.cs:22`), `ByTable` (`OracleSchemaReader.cs:125`), „Höchstwert nimmt Oracle selbst“ in `QualityDdl`/`DdlStep` (gilt nur bei `INCREMENT BY 1`). Dazu ein Test, der das Ziel jedes `cref` sucht. | S |
| B6 | ST4 | „Session trennen“ im Zeilenverlauf ist nur Millisekunden zu sehen, seit `ReadSession` hängende Sessions selbst aufgibt → Zweig streichen; beim reinen Daten-Vergleich vorher prüfen. | S |

Nicht aufgenommen: Umzug von `SequenceInfo`/`SequenceFacts` und Teilen langer Methoden – ohne konkreten Nutzen (RE).

## Teil C – Tests

| # | IDs | Befund / Vorschlag |
|---|---|---|
| C1 | TE1 | **M** Die Enum-Hälfte der Datenqualität ist oberhalb der Abfrage ungetestet (`CheckedColumns`, `ChooseEnums`, `QualityFilters.Values`). Zahl unbekannter Werte fest auf 0, wirkungslose Häkchen, falscher Filter: alles blieb grün. `QualityServiceTests` um ein Modell mit Enum an Tabelle und View, `ReportQualityTests` um „Zeilen zeigen“. |
| C2 | TE2 | **M** ↷ einer geschriebenen Löschung (`ChangeTracker.PendingOperations(batch)`) trifft kein Test. Fiele der Zweig weg, bliebe die Zeile still in der Datenbank. Fall in `UndoRedoTests` und `ChangeOverviewTests`. |
| C3 | TE3 | **M** „Eigenes DDL zählt nicht im Chip“ (Entscheidung des Nutzers, 2026-12-28) ist für PL/SQL ungeprüft (`OwnDdl.TakeOver`), auch für Trigger mit Kompilierfehler (`StatementRunner.cs:259`). `SinceLastVisitServiceTests` erweitern. |
| C4 | TE4 | **M** ↶, „Zurück bis …“ und ↷ eines Grid-Schreibvorgangs fragen, ob in einem anderen Fenster getippt wird – ohne Test. Drei `InlineData` in `TabSatelliteTests`. |
| C5 | TE5 | **M** Der SQL-Wächter in `ArchitectureTests` sucht zeilenweise und sieht mehrzeilige Raw Strings nicht (Gegenprobe blieb grün); `GRANT` und `REVOKE` fehlen im Muster. Heute kein Verstoß. |
| C6 | TE8 | **M** Ein LOB in eine neue Zeile (`GridEditing.cs:186-190`): Ginge der Text verloren, merkte es kein Test. |
| C7 | TE7 | Zwei weitere wacklige Tests, Ursache offen: `DataDiffTests.A_new_start_point_drops_…` (1 von 56 Läufen), `SqlViewScriptFileTests.Saving_while_the_file_is_overwritten_…` (hängt vielleicht an A4). |
| C8 | TE9 | Zeilenverlauf: „mehr als 500 Versionen“ ist nirgends geprüft; ohne den Hinweis wirkt der Verlauf vollständig. |
| C9 | TE10 | 16 Schutzstellen, deren Wegfall kein Test merkt. Zuerst: `ModelCache.cs:117` (Neu laden nach gescheitertem Export), Zwischenspeichern der Prüfung alle 30 s, während der Prüfung gelöschte Sequenz (`QualityReads`), Trigger mit gleichnamiger Sequenz eines anderen Schemas (`KeySequences`), dazu der Pfadschutz in `Core/AppTrace/AppCode.cs:159-162`. Der Rest: `QualityService.cs:387`, `SinceLastVisitService.cs:287, 318, 391`, `SchemaWatch.NextDue`, `SchemaHistoryView.Older`, `SchemaHistory.cs:75-77`, `RowHistory.cs:118`, `RowHistoryDialog.Dispose`, `ShellActions.cs:103`, `WorkspaceLifecycle.AfterAsync`, `BeginRestore`, `RolloutService.cs:753`, `RemoveFromDataDiff`. |
| C10 | TE11 | `CheckedRelationsTests.cs:70` vergleicht mit der Logik des Codes; `QueryBuilder.SinceDdlSql` fehlt in den geprüften Abfragetexten (`ReadOnlyTests` besser auf Konstanten in `Core.Query` ausweiten); `SchemaHistoryViewTests.Entries_are_grouped_by_the_day…` hängt an der Zeitzone der Maschine. |
| C11 | TE12 | Struktur: `AppCodeTests.cs` in drei Dateien; `ImportDeepReviewTests` und `ImportReviewTests` nach Verhalten benennen und aufteilen. Aufwand S. |
| C12 | TE | `LinqFilterTests.The_question_for_null_compiles…` braucht 9,6 s, weil jede Bedingung einzeln mit neu geladenen Referenzen übersetzt wird → eine Übersetzung. Die übrigen neun langsamsten Tests (12 bis 31 s) müssen im Wesentlichen so lang sein. |
| C13 | UI6 | Nur per CDP bedient, mit echter Maus zu prüfen: Schema-Verlauf (WP-120), Dialoge der Datenqualität (WP-43), Datei auf das Fenster ziehen (`pageGuard.js`, R32). |

### Überflüssig

| Test | Was tun | Fängt den Fehler danach |
|---|---|---|
| `QualityServiceTests.A_look_that_cannot_read_the_highest_key_is_an_error_and_leaves_the_finding` | streichen, `Assert.Null(…Rechecking)` in den Seitentest übernehmen | `ReportQualityTests.A_highest_key_that_cannot_be_read_is_shown_as_the_error_it_is` (Gegenprobe gemacht) |
| `KeySequencesTests.A_scalable_sequence_is_not_compared` | als `InlineData` in `A_descending_or_cycling_sequence_is_not_compared` | derselbe Fall in der Theory |

## Teil D – Doku und CLAUDE.md

| # | IDs | Befund / Vorschlag |
|---|---|---|
| D1 | DO1 | **M** `README.md:162`, `docs/features.md:674` und beide Landingpages versprechen beim Prod-Log mehr, als der Code hält: „neither bind values nor literals“ bzw. „keine Werte“. Maskiert werden nur Text-Literale, Kommentare und Namen, die für Werte stehen; `KONTO_NR = 1234567890` steht im Log. (nachgeprüft) → Frage 4. |
| D2 | DO2 | **M** `.claude/rules/` ist seit 3.83.0 von 190 auf 248 KB gewachsen (+31 %, nachgeprüft); D4 von damals liegt im Backlog. Eine UI-Datei lädt im Schnitt 24 KB, `TabView.razor` rund 50 KB. Kürzen: `oracle.md`, `ddl.md`, `ui-grid.md`, `clr-model.md`, `ui-windows.md`, `ui-statements.md`, `server-load.md`. Aufwand M. → Frage 5. |
| D3 | DO3 | `architecture.md` Abschnitt 3: `ReloadSchema` und `SchemaHistory` fehlen in der Tastentabelle, zum vierten Mal derselbe Befund. Je Zeile den Namen der Aktion nennen, dann kann `DocsTests` jede `ShortcutAction` prüfen. |
| D4 | DO4 | `architecture.md:73` (auf Prod bleiben nur die Oracle-Codes, nicht die Meldung), `:269` (acht statt zehn Tab-Ansichten); `CLAUDE.md` §4: `Quality/` fehlt in der Ordnerliste von Core. |
| D5 | DO5 | Regeln laden nicht, wo ihre Fallen liegen: `Core/Quality/**` in `oracle.md` und `ddl.md`, `Core/Oracle/AgentSql*` in `mcp.md`, `pageGuard.js` in `app-host.md`, `keyboard.js` in `ui.md`. |
| D6 | DO6 | Backlog: `tests-tools.md:7` und `:42` teils erledigt oder veraltet, `schema.md:16` (A23, A26) doppelt mit `connections.md`, `compare-designer-audit.md:51` gehört nach `grid.md`, drei Einträge zum selben fehlenden Testprojekt für `FerretSharp.App`. |
| D7 | DO7 | `docs/images/model-report-*.png` zeigt die Datenqualität nicht (README und Landingpages), `app-statements-*.png` ist älter als WP-45. In die Liste der zu erneuernden Bilder. |
| D8 | DO8 | `tools/sample-db/README.md:20` nennt den Ordner `samples/FerretSharp.SampleModel`, den es nicht mehr gibt. (nachgeprüft) |
| D9 | DO9 | `.claude/skills/deep-review/flows.md` kennt die Pakete aus 3.86.0 nicht, das nächste Tiefen-Review ließe sie aus. → Frage 6. |

## Fragen an den Nutzer

1. **A2** – Wortliste für Passwörter erweitern (`PASSWORT`, `KENNWORT`, `PWD`, `SET_WALLET`, `SIMPLE_BIND`, `UTL_SMTP.AUTH`), und in Abfragen und DML die Argumente solcher Aufrufe maskieren? Solche Einträge laufen dann nicht mehr unverändert aus dem Verlauf. Die vier bisherigen Wörter hast du zu A17 (3.83.0 SQL-Lauf) bestätigt. Vorschlag: ja.
2. **A8** – `ALTER MATERIALIZED VIEW … TRUNCATE/DROP PARTITION` in die Liste „nie ausführen“, falls die Messung es bestätigt? Vorschlag: ja.
3. **A10** – In Antworten an Agenten alle unsichtbaren Zeichen markieren statt nur Kategorie Cf (deine Entscheidung vom 2026-12-15)? Vorschlag: ja, wie in Fehlertexten.
4. **D1** – Text an den Code anpassen („Zahlen im Statement bleiben“) oder Zahlen im Prod-Log mit maskieren? Vorschlag: Text anpassen; ohne Zahlen verliert das Log viel von seinem Nutzen bei der Fehlersuche.
5. **D2** – Regeln jetzt mitkürzen oder als eigenes Thema? Und eine Obergrenze je Regel in `DocsTests`? Vorschlag: eigenes Thema direkt danach, mit Obergrenze.
6. **D9** – Zuordnung der neuen Pakete zu den Abläufen: `CheckReads` und Datenqualität zu `connection-sessions`, Schema-Verlauf zu `schema-objects`, Verlauf einer Zeile zu `copy-export-restore`? Vorschlag: ja.
7. **Umfang und Reihenfolge** – alles in einem Paket R36, wie bei R7 bis R15? Vorschlag: ja, ohne D2 (eigenes Thema), D7 (braucht neue Aufnahmen) und den zweiten Teil von C9 (Backlog).

## Entscheidungen des Nutzers (2026-12-28)

„Alles wie vorgeschlagen. Paket R36 mit allen Vorschlägen; Regeln kürzen, Bilder und Testreste bleiben draußen.“ Damit gelten die Vorschläge zu allen sieben Fragen:

1. **A2:** Wortliste erweitern, in Abfragen und DML die Argumente solcher Aufrufe maskieren.
2. **A8:** in die Liste „nie ausführen“, falls die Messung es bestätigt.
3. **A10:** in Antworten an Agenten alle unsichtbaren Zeichen markieren (erweitert die Entscheidung vom 2026-12-15).
4. **D1:** Text an den Code anpassen; Zahlen im Statement bleiben im Prod-Log.
5. **D2:** eigenes Thema direkt danach, mit einer Obergrenze je Regel in `DocsTests`.
6. **D9:** `CheckReads` und Datenqualität zu `connection-sessions`, Schema-Verlauf zu `schema-objects`, Verlauf einer Zeile zu `copy-export-restore`.
7. **Umfang:** ein Paket R36 ohne D2, D7 und den zweiten Teil von C9 (Backlog).
