# Klein: Doku aufgeteilt und gekürzt, geprüft per Test → kein Release (nur Doku und Tests)
Auftrag (2026-12-22): Roadmap und Backlog sollen nicht je eine große Datei sein; danach die Frage, was am Ablauf zu ändern ist, damit das Aufräumen nicht immer wieder von Hand nötig wird.

## Gebaut
- Roadmap: die Planung je Paket steht in der Datei des Pakets, `docs/roadmap.md` ist nur noch die Übersicht. Backlog: je Bereich eine Datei unter `docs/backlog/`. Reviews: `docs/reviews/` mit eigener Übersicht.
- Paket-Index: eine kurze Zeile je Paket (Richtwert 120 Zeichen für das Thema, Entscheidung des Nutzers). Klassennamen, die nur im Index standen, stehen in den Protokollen unter „Weitere Stellen im Code“; gesucht wird im ganzen Ordner.
- Ursache des Wachstums (Index 17 → 114 KB, Backlog 43 → 96 KB seit Mitte Oktober): Die Regeln standen in der Doku, geprüft hat sie niemand. `DocsTests` (Core.Tests) prüft jetzt: Indexzeile höchstens 300 Zeichen; jede Paketdatei steht im Index oder, mit „(geplant)“ in der Überschrift, in der Roadmap, nie in beiden (nur ein Link auf einen Abschnitt darf bleiben, WP-94 Stufe 2); relative Links, Bilder und Anker in `docs/`, `README.md` und `CLAUDE.md` (Markdown und HTML) führen in genau dieser Schreibweise zu etwas im Repo.
- `ship-wp`: Backlog beim Abschluss nachziehen. `complete-code-review`: Der Doku-Agent prüft jeden Backlog-Eintrag gegen den Code.

## Test-Regeln gekürzt (2026-12-22, `test/shorter-test-rules`)
Freigabe des Nutzers: „So übernehmen“.
- `.claude/rules/tests.md` von 20 auf knapp 7 KB, dazu `tests-integration.md` (Container, ORA-50201) und `tests-ui.md` (`TestApp`, `FakeDataEditor`), die nur in ihrem Testprojekt laden.
- Gestrichen: Entstehungsgeschichten (welcher Test wann rot war, Gegenproben) – sie stehen in den Protokollen der Reviews und Pakete oder in den Commits der Fixes (`git log -- .claude/rules/tests.md`). Die Anweisungen blieben, „Redundante Tests“ ist von 18 auf 8 Punkte zusammengefasst.
- `complete-code-review`: Ein Learning kommt in die passende Zeile der Regel, das Beispiel ins Protokoll – das verlangte Beispiel je Learning ließ die Regel wachsen.
- Tests, die Funde sammeln, zeigen sie ungekürzt über `Findings.AssertNone` (`tests/Shared`); zwei veraltete Kommentare (`ActiveConnection`, `ColumnMenu`) berichtigt.

## UI-Regeln gekürzt (2026-12-22, `docs/shorter-ui-rules`)
Auftrag des Nutzers: „UI-Regeln kürzen“, Freigabe: „So übernehmen“.
- `.claude/rules/ui.md` und `ui-state.md` von zusammen 31 auf gut 14 KB. Was nur einen Teil der UI betrifft, steht in eigenen Regeln, die nur dort laden: `ui-menus.md`, `ui-settings.md`, `ui-windows.md`, `ui-statements.md`. Eine `.razor`- oder `.cs`-Datei der UI lädt im Schnitt knapp 17 statt 27 KB Regeln.
- Gestrichen: Fundgeschichten, Verweise auf Review-Befunde und Aufzählungen, die der Code zeigt; nachzulesen mit `git log -p -- .claude/rules/ui.md .claude/rules/ui-state.md`. ADRs, Entscheidungen des Nutzers und „Vorschlag (nicht bestätigt)“ blieben.
- Ergänzt: `CodeUsageService` fehlte in der Liste der Dienste einer Verbindung (`ConnectionServiceInjectionTests` prüft ihn schon).
- Kommentare zum Doppelklick berichtigt, die noch das Verhalten vor ADR 0054 beschrieben (`ConnectionsPage`, `TabBar`, `WorkspaceBar`, `ResizeClick`, `SqlView`, `ResizeClickTests`).

## Skill für Tiefen-Reviews (2026-12-22, `docs/deep-review-skill`)
Auftrag des Nutzers: „Ja, so bauen“.
- Anlass: `complete-code-review` geht in die Breite und sieht vor allem Neues. Das Tiefen-Review des Schreibwegs fand einen Tag nach dem Gesamt-Review 3.75.0 noch 19 Befunde in Teil A, zwei davon schwer; A19 (klein) ließ sich später nicht nachstellen.
- `deep-review` ist ein allgemeiner Skill mit dem Ablauf als Argument, das Vorgehen folgt dem Review `3.75.0-write-path`. `flows.md` hält je Ablauf Grenzen, Einstieg, Invarianten und Blickwinkel, bewusst keine Landkarte (veraltet mit jedem Paket).
- Zwei Abläufe: `write-path` und `connection`. Vorschlag (nicht bestätigt) sind dessen Grenzen, Invarianten und Blickwinkel, die Grenzen von `write-path` und der Richtwert von 10.000 Zeilen je Agent. Der Skill legt die aus `flows.md` vor dem ersten Lauf vor, der Richtwert steht in `SKILL.md`.
- `release` und `complete-code-review` meinen mit dem letzten Review jetzt das letzte Gesamt-Review – sonst verschiebt jedes Tiefen-Review ihren Bezugspunkt.
- `docs/reviews/README.md` zeigt, welcher Ablauf wann zuletzt geprüft wurde.

## Bewusst nicht
- Größengrenzen für Backlog und Protokolle: Ausführliche Einträge sind dort gewollt, gelesen wird nur die Datei des Bereichs.
- `CHANGELOG.md` aufteilen: Release-Workflow und Update-Dialog lesen es.

## Fallen
- Reine Doku-Commits gehen ohne PR auf `main`, die CI meldet einen Fehler dort erst nach dem Push – `DocsTests` deshalb vorher lokal laufen lassen (`CLAUDE.md`, Abschnitt 6).
- Backlog am 2026-12-22 einmal ganz gegen den Code geprüft (201 Einträge, einer ganz gestrichen, sonst erledigte Teilpunkte, Doppelungen und alte Namen); das nächste Gesamt-Review wiederholt es.
- Eine Regel aufteilen: Für jede verschobene Falle die Verwendungsstellen im Code suchen und mit `paths` abgleichen. Bei den UI-Regeln fehlten so über 20 Dateien; was fast überall gilt, bleibt als kurzer Satz in der Regel, die überall lädt.

## Nachtrag: Code-Review (2026-12-22)
Entscheidung des Nutzers: „Alle beheben“.
- 1 (M) Meldungen waren auf 50 Zeichen gekürzt (`Assert.Empty`): behoben, auch in `ChangelogTests`.
- 2 (M) HTML-Verweise (`src`, `srcset`, `href`, also alle Screenshots im README) ungeprüft: behoben; der Doku-Agent prüft Links wieder dort, wo `DocsTests` nicht hinsieht.
- 3 (M) Falsche Groß-/Kleinschreibung war unter Windows grün und erst in der Linux-CI rot: behoben, die Namen werden wie geschrieben verglichen.
- 4 (M, Sicherheit) `//host/share/a.md` in einem Link wurde zum Netzwerkpfad (SMB-Anmeldung beim Testen eines fremden PRs): behoben, Ziele außerhalb des Repos werden vor jedem Dateizugriff gemeldet.
- 5 (K) Gebautes Paket noch in der Roadmap fiel nicht auf: behoben.
- 6 (K) Umbenannte Überschrift „Übersicht“ schaltete die Längenprüfung ab: behoben, fehlende Paketzeilen sind ein Fehler.
- 7 (K) `DocsTests` unter „Nie weg“ in `.claude/rules/tests.md`: vom Nutzer bestätigt.
- Verworfen: 300 Zeichen je Indexzeile als eigene Festlegung – stand im Vorschlag, den der Nutzer freigegeben hat.

## Nachtrag: Code-Review der Test-Regeln (2026-12-22)
Entscheidung des Nutzers: „Alle beheben“.
- 1 (K) Fünf weitere Testdateien kürzten ihre Funde (`ResourceTests` in Core und UI, `ModelHostResourceTests`, `PackViewTests`, `DialogStyleTests`): behoben mit dem Helfer `Findings`, den auch die schon umgestellten Tests nutzen.
- 2 (K) „`SettingsStoreTests` prüft alle“ stimmte nicht für `SettingsMap`: Ausnahme steht in der Regel.
- 3 (K) `CountingTimeProvider` und die Zähler des `BuildOutputWatcher` fehlten: ergänzt.
- 4 (K) Dass `processes=1000` manche Tests bremst, war mit der Messung weggefallen: Satz und Verweis auf R10 zurück.
- 5 (K) `branch-code-review` hängte weiter je Learning eine Zeile an: gleiche Vorgabe wie in `complete-code-review`; der Satz dazu steht im Kopf von `tests.md`.
- 6 (K) Satz zu `FakeDatabase` missverständlich und nur für UI.Tests geladen: umformuliert, jetzt in `tests.md`.
- Vorher schon da: Schließen einer stummen Session kann laut Code bis knapp 20 s statt 10 s dauern (nicht nachgestellt, Backlog `connections.md`); die Kommentare in `ActiveConnection` nennen keine Zahl mehr.
- Zweiter Durchgang: 7–9 (K), drei ungenaue Formulierungen aus den Fixes (Bremse durch `processes=1000`, Bezug bei `SessionOpening`, Zahl im Kommentar von `CloseAsync`) – behoben („Beheben und pushen“).

## Nachtrag: Code-Review der UI-Regeln (2026-12-22)
Entscheidung des Nutzers: „Alle beheben“.
- 1 (M) Menü-, Export- und Zwischenablage-Regeln luden an über 20 Verwendungsstellen nicht: zwei kurze Punkte in `ui.md`, Details in `ui-menus.md`.
- 2 (M) `ui-statements.md` lud nicht in `QueryDesignPanel`, `RecordDiagramView`, `ChangesPanel`, `ExportStatus`: `paths` ergänzt.
- 3 (M) Filterzeilen und `Window.Open`/`Hub.Open` stehen jetzt in `ui-state.md`; `ui-windows.md` lädt auch bei `ColumnInspector`, `TableDesigner` und Rollout.
- 4 (M) „Einstellungen nur über `TrySaveSettingsAsync`“ lud nur bei den Einstellungsseiten: Satz in `ui-state.md`.
- 5 (K, vorher schon da) Die Regel nannte `cellEditing()` statt `typing()`: berichtigt.
- 6 (K) Passwörter schwärzt der Verlauf überall, nicht nur auf Prod: Wortlaut berichtigt.
- 7 (K) „Workspace vorher zeigen“ gilt nur für andere Dialoge des `DialogHost`: Einschränkung zurück.
- 8 (K) `error:` ohne `level:` macht die Meldung zum Fehler: ergänzt.
- 9 (K) Verweise in `AddColumnsMenuItems` und ADR 0058 zeigten auf die alte Regel: umgestellt.
- 10 (K) Veraltete Kommentare in `SqlView` und `ResizeClickTests` berichtigt; der in `grid.js` ist nicht nachgestellt (Backlog `grid.md`).
- 11 (K) Durchschnitt der geladenen Regeln falsch gemessen (JS-Bibliotheken und Tests zählten mit): Zahl berichtigt.
- 12 (K) Zeile zu globalen Tasten nennt jetzt auch die Lösung (`ShortcutService.LocalCombos`).
- 13 (K, vorher schon da) `StatementRunner.PlSqlAsync` fehlte in der Aufzählung: ergänzt.
- Zweiter Durchgang: 14–15 (K), zwei Sätze aus den Fixes waren weiter gefasst als der Code (`Window.Open` für jede Auswahl, `ExportActions` für jede Kopie) – behoben („Beheben und pushen“).

## Nachtrag: Code-Review von `deep-review` (2026-12-22)
Entscheidung des Nutzers: „Alle beheben“.
- 1 (M) Der Skill änderte `flows.md`, bevor er einen sauberen Baum verlangte: Branch-Prüfung zuerst, eigener Commit vor dem Snapshot.
- 2 (M) Ein Tiefen-Review galt in `release` und `complete-code-review` als „letztes Review“: beide nennen jetzt das Gesamt-Review.
- 3 (M) Invariante 6 von `connection` widersprach ADR 0008 und 0064: neu gefasst.
- 4 (M) Worktree des Test-Agenten ohne Ende, Nachstellen ohne Ort: beides festgelegt, Messungen nur in einem eigenen Container.
- 5 (M) Mutationen ohne Schranken: Zeitgrenze, verbotene Stellen, sauberer Stand vor jedem Bruch. Dass ein Bruch von `SafeDelete` fremde Ordner löscht, stimmt für den vorhandenen Test nicht (er trifft nur seinen Testordner); die Schranke steht trotzdem.
- 6 (K) „Nur lesen, nicht bauen“ steht jetzt in jedem Auftrag.
- 7 (K) Der Sicherheitsdurchgang gilt für jeden Ablauf, nicht nur für die ohne eigene Blickwinkel.
- 8 (K) `connection` ist mit rund 15.000 Zeilen größer als gedacht: Richtwert, Auswahl der Member, Hinweis zum Teilen.
- 9 (K), 10 (K) Fehlende Einstiege, Typen und ADRs in beiden Abläufen ergänzt.
- 11 (K) Drei Invarianten waren strenger als das gewollte Verhalten: Ausnahmen genannt.
- 12 (K) Tippfehler im Namen legte einen neuen Ablauf an: Nachfrage, feste Form der Kennung.
- 13 (K) Kennzeichnung der Vorschläge vervollständigt, Zahl im Protokoll berichtigt.
- Zweiter Durchgang: 14–18 (K), ungenaue Sätze aus den Fixes (Freischalten nach dem Neuverbinden, sofortiger Schutz nur über den Haken der Umgebung, zu weites Verbot bei Zugangsdaten, zwei Sätze hier) und das Vorgehen beim Teilen eines Ablaufs – behoben („Beheben, auf main“).
