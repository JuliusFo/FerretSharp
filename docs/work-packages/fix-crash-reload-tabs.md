# Fix: keine Tabs nach dem Neuladen durch den Crash-Guard → Release (offen)

Backlog „Bekannte Fehler und Lücken“, gefunden im E2E zu WP-95: Nach einem Neuladen der Seite durch `WebViewCrashGuard` (Renderer-Absturz) öffneten „+ SQL“ und der Doppelklick auf eine Tabelle keinen Tab mehr; die vorher offenen Tabs waren weg, die Shell sah sonst normal aus. Auf `main` vor WP-95 genauso. Auswahl des Nutzers nach der Backlog-Priorisierung vom 2026-12-03. Branch `fix/crash-reload-tabs`.

## Ursache
- Ein Neuladen baut die Shell und damit einen neuen `ShellState` auf; die Verbindungen bleiben im Singleton `ConnectionHub` offen (so gewollt, ADR 0054 / R9).
- Die Shell übernahm offene Verbindungen nur in `OnHubChanged`, also erst, wenn `Hub.Changed` feuert. Nach dem Neuladen ändert sich am Hub nichts: Der neue `ShellState` bekam keine Workspaces, `ActiveWorkspace` blieb `null`, und `OpenSql`/`OpenTable` brechen dann still ab. Der Explorer rendert direkt aus `Hub.Open` und sah deshalb richtig aus.

## Gebaut
- `Shell.OnInitializedAsync` ruft `OnHubChanged()` auf: Die Shell abonniert die schon offenen Verbindungen und übernimmt ihre Workspaces samt gespeicherter Tabs (`SyncWorkspaces`), auch die angezeigte Verbindung. Beim normalen Start ist der Hub leer, der Aufruf tut dann nichts.
- Falle in `.claude/rules/app-host.md` (Abschnitt Neuladen) ergänzt.

## Code-Review (2026-12-03)
- Der Aufruf stand am Ende, hinter fünf Ladevorgängen mit `await`: Blazor rendert schon beim ersten, der Explorer (aus `Hub.Open`) nahm dann Klicks ohne aktiven Workspace an, und eine Ausnahme beim Laden hätte die Übernahme ausgelassen. Jetzt direkt nach dem Abonnieren von `Hub.Changed`, vor dem ersten `await` (`_subscribed` verhindert doppelte Abos, falls der Hub dazwischen meldet).
- Der neue `ShellState` startet auf der Verbindungsliste; die übernommenen Tabs waren erst nach einem Klick zu sehen. Ist eine Verbindung angezeigt (`Hub.Current`), zeigt die Shell jetzt den Explorer. Einfachste Variante: Eine Seitenansicht (Einstellungen, Vergleich …) von vor dem Absturz kommt nicht zurück.
- Der Schlusssatz der neuen Falle in `app-host.md` („… ebenso beim Start einmal lesen“) ist als Vorschlag (nicht bestätigt) markiert.
- Offen, unverändert gegenüber 3.73.0: Nach „Schreiben und neu laden“ (`CrashReload`) liegen die geschriebenen Zeilen in der Transaktion, die neuen `ChangeTracker` kennen sie nicht – die Statusleiste zeigt die Transaktion, aber „0 geschrieben“. Commit und Rollback wirken.
- Regressionstest für die Übernahme folgt mit bUnit (WP-96, läuft in einer anderen Session).

## E2E nach dem Review (2026-12-03)
- Eigene Testinstanz und eigener Container, Absturz per CDP `Page.crash` mit offenen Tabs ADRESSE, KUNDEN, SQL 1. Nach dem Neuladen zeigt die Seite direkt den Explorer mit allen drei Tabs (aktiv wie vorher SQL 1), das Grid von ADRESSE lädt; „+ SQL“ öffnet SQL 2, ein Klick auf ARTIKEL einen neuen Tabellen-Tab.
- Im Log nur der Absturz (`[ERR] WebView process failed … RenderProcessExited`) und „Reloading the page once after a crash“. Klicks wieder per DOM-Event (Stufe 1).

## E2E (2026-12-03)
- Eigene Testinstanz und eigener Container, Absturz per CDP `Page.crash`. Ohne Fix nachgestellt: nach dem Neuladen keine Tabs, „+ SQL“ und Doppelklick ohne Wirkung, im Log nur Absturz und „Reloading the page once after a crash“.
- Mit Fix: Die Tabs von vor dem Absturz sind wieder da (SQL-Tabs, Tabellen-Tab), „+ SQL“ und eine neue Tabelle öffnen wie gewohnt; kein weiterer Fehler im Log.

## Nicht geprüft
- Kein Unit-Test: Die Shell ist eine Komponente ohne Testgerüst (bUnit steht im Backlog), der Fix ist ein Aufruf; geprüft nur per E2E.
- Ungeschriebene Grid-Änderungen vor dem Neuladen (Frage von `CrashReload`) und ein zweiter Absturz binnen 2 Minuten (native Frage nach dem Neustart) liefen in diesem E2E nicht – unverändert gegenüber 3.73.0.
- Klicks nur per DOM-Event (Stufe 1): Der Fehler lag im Zustand der Shell, nicht in der Eingabe.
