# ADR 0066: Ein Tab in einem eigenen Fenster – Satellit des Fensters seiner Verbindung

- Status: akzeptiert (Einzelheiten unter „Vorschlag“ nicht bestätigt)
- Datum: 2026-12-10
- Paket: WP-115 (`docs/work-packages/wp-115-satellite-window.md`), baut auf ADR 0065 (WP-112) auf

## Kontext

Ein einzelner Tab soll auf einen zweiten Monitor, z. B. ein verknüpfter Tab (WP-113) neben seiner Quelle. ADR 0065 legt fest, dass eine Verbindung genau einem Fenster gehört und jedes Fenster einen eigenen `ShellState`, `WorkspaceLifecycle` und `WorkspaceEditing` auf dem gemeinsamen `AppWork` hat. Ein zweites vollwertiges Fenster für einen Tab hätte diese Regel gebrochen (zwei Fenster für eine Verbindung) oder die ganze Verbindung mitgenommen.

## Entscheidung

### Entschieden (Nutzer, 2026-12-09 und 2026-12-10)

- Ein Tab lässt sich in ein eigenes Fenster abkoppeln. **Die Verbindung gehört weiter genau einem Fenster;** der Satellit gehört zum Fenster seiner Verbindung und geht mit, wenn die Verbindung umzieht.
- **Bearbeitbar** wie der Tab selbst. Commit, Rollback und Sperren bleiben im Fenster der Verbindung; der Satellit zeigt den Zustand.
- **Getrennte Verbindung:** derselbe Zustand wie im Fenster der Verbindung, mit Hinweis und Knopf zum Verbinden. Im Code-Review bestätigt („Alle, wie vorgeschlagen“): auch nach einem Verbindungsverlust; nach dem Verbinden steht der Tab wieder im Satelliten.
- **Neue Tabs aus dem Satelliten** (Code-Review): in die Leiste des Fensters der Verbindung, das deren Workspace zeigt und nach vorn kommt. Zurückgeben, während eine Zelle bearbeitet wird, wird abgelehnt.
- Beim Start bestätigt (Plan, „Ja, loslegen“): genau ein Tab ohne Explorer, Tab-Leiste und Dock (kein Formular, kein Inspektor; der Detailbereich geht); Prod-Rahmen; Einstieg über „In eigenem Fenster öffnen“ im Tab-Menü und Ziehen aus dem Fenster; Schließen gibt den Tab an die Leiste zurück, Schließen des Tabs schließt den Satelliten; ein Satellit je Tab, beliebig viele; ein Vorschau-Tab wird fest. Dialoge, die über den `ShellState` angefordert werden, erscheinen im Fenster der Verbindung, das nach vorn kommt; Menüs und Dialoge der Komponenten selbst bleiben im Satelliten. Im Satelliten nur die Kürzel des Tabs (Filter anwenden, Neu laden, Spalte suchen, Skript ausführen/speichern, Bedingung, Schreiben), „Tab schließen“ gibt den Tab zurück (keine Standardtaste; Ctrl+W, wenn der Nutzer sie so belegt hat). Satelliten kommen nach einem Neustart nicht wieder; gemerkt wird ein Platz für den nächsten.

### Vorschlag (nicht bestätigt) – so gebaut

- **Kein eigener Zustand, nur eine Markierung am Tab:** `WorkspaceTab.Satellite` (nicht gespeichert); `InBar` ist false, solange er gesetzt ist. `WorkspaceTabs.Bar` sind die Tabs der Leiste; `ActiveTab` ist nie ein Satelliten-Tab. Ansichten fragen `ShellState.Shows(tab)` statt `ActiveTab == tab` – ein Satelliten-Tab ist nur auf seiner Seite gemountet, also immer zu sehen. Das Dock hängt weiter an `ActiveTab` und bleibt deshalb im Satelliten leer.
- **`TabSatellites` in `AppWork`** (`Open`, Ereignisse `Opened`/`Closed`/`FocusRequested`); der Satellit endet mit `WorkspaceTab.Leave` (Tab geschlossen, Workspace geschlossen). Getrennt oder verloren wartet er (`IsWaiting`, `ShellState.ClearWorkspaces`): Er merkt sich den Platz seines Tabs in der gespeicherten Liste des Workspaces, und beim Wiederherstellen (`SyncWorkspaces`) wird der dort wiederhergestellte Tab wieder seiner (gleiche Art und Tabelle/Einheit), sonst schließt er. `AppWork.Return` gibt den Tab über den `ShellState` des Fensters zurück, dem die Verbindung gerade gehört.
- **Seite `SatelliteShell`** (eigene Wurzel, Root-Parameter `SatelliteId`): kaskadiert `ShellWindow`, `ShellState`, `WorkspaceLifecycle` und `AutoReconnect` des Fensters der Verbindung und deren `ConnectionScopeView`, gekeyt auf dessen Controller – zieht die Verbindung um, baut sich die Seite neu auf. Inhalt aus `TabContent` (aus `Shell.razor` herausgezogen), Nicht-verbunden-Zustände aus `ConnectionNotReady`, Meldungen als `NoticeToast`. Statusleiste: Verbindung, Workspace, „gesperrt“, ausstehend/geschrieben, „Zum Fenster ‹Titel›“ (zeigt den Workspace dort) und „Zurück in die Tab-Leiste“.
- **Öffnen ohne Workspace-Angabe aus dem Satelliten:** Sprung, „Als SQL öffnen“ und die übrigen `Open*`-Wege ohne Workspace nehmen den Workspace und den Tab des Satelliten, der gerade den Fokus hat (`ShellState.FocusedSatellite`, gesetzt vom Controller) – implizit statt an rund 25 Aufrufstellen; ein neuer oder gezeigter Tab der Leiste bringt das Fenster der Verbindung mit seinem Workspace nach vorn (`Present`). Ein vorhandener Tab im Satelliten wird über `ShowOpen` gezeigt (dessen Fenster kommt nach vorn).
- **Dialoge nach vorn:** `ModalFrame` holt sein Fenster nach vorn, wenn es außerhalb eines Satelliten öffnet, während ein Satellit dieses Fensters den Fokus hat (`TabSatellites.FocusedIn`).
- **Nicht abkoppeln und nicht zurück, solange auf dem Workspace etwas läuft** (Session belegt, Halt, Hintergrund-Lesen) oder ein Formularwert ungültig ist; getippte Werte werden vorher ausstehend – wie beim Verschieben einer Verbindung (ADR 0065), denn die Ansicht entsteht neu.
- **Kürzel** über `SatelliteActions` (Tabelle wie `ShellActions`, aber nur Tab-Befehle).
- **Host:** `SatelliteHostWindow` (eigene BlazorWebView auf derselben Umgebung, ohne `Owner`, Theme und Absturzschutz wie die Fenster aus WP-112); `WindowHost` öffnet, schließt und holt es nach vorn. Titel `‹Tab› – ‹Verbindung› – FerretSharp`. Platz: beim Ziehen aus dem Fenster am Ablagepunkt, sonst der gemerkte (`WindowLayout.Satellite` in `windows.json`, ohne neue Dateiversion), sonst versetzt neben dem Fenster der Verbindung, kleiner als dieses.

## Folgen

- Neuer Code, der „den sichtbaren Tab“ braucht, fragt `ShellState.Shows(tab)`; was über die Leiste läuft (Schließen anderer, Wechseln, Tab-Leiste selbst), nimmt `Bar`/`BarTabs`, nicht `Tabs`.
- Ein Dialog, den ein Satelliten-Tab über den `ShellState` anfordert, erscheint im Fenster der Verbindung – ein neuer Dialog, der beim Tab bleiben soll, gehört in die Komponente.
- Die Seite eines Satelliten hängt am Controller des Fensters seiner Verbindung; schließt dieses Fenster (Verbindungen gehen ins Hauptfenster), baut sich der Satellit dort neu auf.
