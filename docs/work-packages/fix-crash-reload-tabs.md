# Fix: keine Tabs nach dem Neuladen durch den Crash-Guard → Release (offen)

Backlog „Bekannte Fehler und Lücken“, gefunden im E2E zu WP-95: Nach einem Neuladen der Seite durch `WebViewCrashGuard` (Renderer-Absturz) öffneten „+ SQL“ und der Doppelklick auf eine Tabelle keinen Tab mehr; die vorher offenen Tabs waren weg, die Shell sah sonst normal aus. Auf `main` vor WP-95 genauso. Auswahl des Nutzers nach der Backlog-Priorisierung vom 2026-12-03. Branch `fix/crash-reload-tabs`.

## Ursache
- Ein Neuladen baut die Shell und damit einen neuen `ShellState` auf; die Verbindungen bleiben im Singleton `ConnectionHub` offen (so gewollt, ADR 0054 / R9).
- Die Shell übernahm offene Verbindungen nur in `OnHubChanged`, also erst, wenn `Hub.Changed` feuert. Nach dem Neuladen ändert sich am Hub nichts: Der neue `ShellState` bekam keine Workspaces, `ActiveWorkspace` blieb `null`, und `OpenSql`/`OpenTable` brechen dann still ab. Der Explorer rendert direkt aus `Hub.Open` und sah deshalb richtig aus.

## Gebaut
- `Shell.OnInitializedAsync` ruft am Ende `OnHubChanged()` auf: Die Shell abonniert die schon offenen Verbindungen und übernimmt ihre Workspaces samt gespeicherter Tabs (`SyncWorkspaces`), auch die angezeigte Verbindung. Beim normalen Start ist der Hub leer, der Aufruf tut dann nichts.
- Falle in `.claude/rules/app-host.md` (Abschnitt Neuladen) ergänzt.

## E2E (2026-12-03)
- Eigene Testinstanz und eigener Container, Absturz per CDP `Page.crash`. Ohne Fix nachgestellt: nach dem Neuladen keine Tabs, „+ SQL“ und Doppelklick ohne Wirkung, im Log nur Absturz und „Reloading the page once after a crash“.
- Mit Fix: Die Tabs von vor dem Absturz sind wieder da (SQL-Tabs, Tabellen-Tab), „+ SQL“ und eine neue Tabelle öffnen wie gewohnt; kein weiterer Fehler im Log.

## Nicht geprüft
- Kein Unit-Test: Die Shell ist eine Komponente ohne Testgerüst (bUnit steht im Backlog), der Fix ist ein Aufruf; geprüft nur per E2E.
- Ungeschriebene Grid-Änderungen vor dem Neuladen (Frage von `CrashReload`) und ein zweiter Absturz binnen 2 Minuten (native Frage nach dem Neustart) liefen in diesem E2E nicht – unverändert gegenüber 3.73.0.
- Klicks nur per DOM-Event (Stufe 1): Der Fehler lag im Zustand der Shell, nicht in der Eingabe.
