# ADR 0065: Mehrere Fenster – eine Verbindung gehört genau einem Fenster

- Status: akzeptiert (Einzelheiten unter „Vorschlag“ nicht bestätigt)
- Datum: 2026-12-10
- Paket: WP-112 (`docs/work-packages/wp-112-second-window.md`)

## Kontext

Der Nutzer will zwei Verbindungen gleichzeitig sehen, z. B. Prod auf dem zweiten Monitor neben Test. Bis WP-112 kannte der Host genau ein `MainWindow`, und `ShellState` hielt neben dem Zustand des Fensters (Seite, angezeigte Verbindung, Dock, Dialoge) auch das, was für die ganze App gilt: die Tab-Modelle aller Workspaces mit ihren `ChangeTracker`n, Schreibvorgänge, Gates und Halte. `ConnectionHub` (Singleton) führte zusätzlich `Current`/`Shown`/`Previous` – also den Zustand *eines* Fensters.

Zwei Fenster mit je eigenem `ShellState` hätten zwei Tab-Modelle für denselben Workspace bedeutet: ein Abgleich zwischen Fenstern, und ein `WriteGate` eines Trackers, dessen Closure die Schreibvorgänge des einen Zustands liest, während das andere Fenster schreibt.

## Entscheidung

### Entschieden (Nutzer, 2026-12-07 und 2026-12-10)

- **Ein eigenes Fenster** statt einer geteilten Ansicht; beliebig viele Fenster.
- **Eine Verbindung gehört genau einem Fenster.** Sie zieht mit Workspaces, Tabs und offenen Transaktionen um, nichts wird neu verbunden. Kein Ziehen einzelner Tabs, keine Kopplung zwischen Fenstern.
- **Hauptfenster besonders:** Schließen beendet die App (Frage nach Ungespeichertem über alle Fenster), die anderen schließen mit; ein zweiter Start holt das Hauptfenster nach vorn. **Nebenfenster** ohne WPF-`Owner`, mit eigenem Taskleisten-Knopf; Schließen gibt ihre Verbindungen dem Hauptfenster zurück, keine Transaktion endet.
- **Volle Oberfläche in jedem Fenster;** Verbindungen eines anderen Fensters „in Fenster ‹Titel›“ mit Sprung. Verbinden aus einem Fenster verbindet dort.
- **Titel** `FerretSharp – Prod-ABC · Test-XYZ`, gekürzt bei vielen; ohne Verbindung `FerretSharp`. **Geändert (Nutzer, 2026-12-15):** die angezeigte Verbindung vorn, der App-Name hinten – `Prod-ABC · Test-XYZ – FerretSharp`; die übrigen in der Reihenfolge des Öffnens, Menüs nennen das Fenster ebenso.
- **Merken:** Platz, Größe und Monitor jedes Fensters und seine Verbindungen; beim Start nur das Hauptfenster. Verbindet man eine Verbindung, die zuletzt in einem Nebenfenster war, öffnet es wieder an seinem Platz; fehlt der Monitor, auf dem des Hauptfensters.
- Einstellungen global, Dock je Fenster (Breite gemeinsam), Befehlspalette je Fenster mit „Zu Fenster ‹Titel› wechseln“ und Verschieben, „In neuem Fenster öffnen“ ohne Standardkürzel.
- Bauplan als Ganzes bestätigt (2026-12-10): zuerst der Zuschnitt des Zustands ohne sichtbare Änderung, dann der Host.

### Vorschlag (nicht bestätigt) – so gebaut

- **Geteilter Speicher statt Übergabe:** `AppWork` (Singleton) hält Workspaces und Tabs, aktiven Workspace je Verbindung, Schemas, Hintergrund-Lesevorgänge, Grid-Historie, Schreibvorgänge, Gates und Halte. Jedes Fenster hat einen eigenen `ShellState`, `ShellController`, `WorkspaceLifecycle`, `WorkspaceEditing` und `AutoReconnect` darauf und filtert auf seine Verbindungen. Verschieben heißt nur: der Besitzer wechselt; die Tabs bauen sich im neuen Fenster neu auf (Zeilen und Scrollstand laden neu, Filter, Ausstehendes, Undo und Transaktion bleiben).
- **`ShellWindow`** trägt den Zustand eines Fensters (`Current`/`Shown`/`Previous`, `Open`); `ConnectionHub` führt die Besitzer (`WindowOf`, `Move`, `OpenWindow`, `CloseWindow`, `FocusRequested`). Das Hauptfenster ist der Besitzer jeder Verbindung ohne Eintrag.
- **Weiterleiten statt doppelt bedienen:** Verbinden, Links, SQL-Tabs und Agenten-Anfragen für eine Verbindung eines anderen Fensters gehen an dessen `ShellState` bzw. Lifecycle (`OtherWindowOf`, `HandleAgentRequest`). Links nimmt nur das Hauptfenster entgegen. Die Frage beim Beenden stellt das Hauptfenster; sein Lifecycle sieht über `AppWork` alle Workspaces. Halte (Schreibproblem-Dialog) zeigt nur das Fenster der Verbindung.
- **Nicht verschieben**, solange auf einer Session der Verbindung etwas läuft, eine Frage wartet (bis R14 nur Schreibprobleme, seitdem jede Rückfrage zu einem ihrer Workspaces) oder ein Hintergrund-Lesen läuft (Meldung); getippte, nicht übernommene Formularwerte werden vorher ausstehende Änderungen.
- **Host:** `ShellHostWindow` für alle Fenster (die Shell bekommt die Fenster-Id als Root-Parameter), `WindowHost` öffnet je `ShellWindow` ein natives Fenster, holt es auf Anfrage nach vorn und setzt den Titel. `WindowTheme` bedient alle Fenster, `WebViewCrashGuard` führt abgestürzte Seiten je WebView (`BrowserGone` bleibt app-weit). Native Dialoge gehören dem aktiven Fenster (`OwnerWindow`).
- **`windows.json`** (`WindowLayout`): Platz des Hauptfensters, je Nebenfenster Id, Platz und Verbindungen. Eine Verbindung zählt zu ihrem Fenster, bis sie in einem anderen offen ist – auch getrennt. Gespeichert, wenn eine Verbindung das Fenster wechselt, und beim Beenden, bevor die Nebenfenster schließen. Kaputt = nichts gemerkt, neuer = Datei bleibt, Änderungen nur im Speicher.
- **Wiederherstellen nur aus dem Hauptfenster:** Verbinden im Hauptfenster einer Verbindung, die zuletzt in einem Nebenfenster war, öffnet dieses (oder nimmt es, wenn es offen ist); dessen Shell verbindet mit ihren Dialogen. Aus einem Nebenfenster verbindet man dort.
- **Monitor fehlt:** geprüft wird, ob die Mitte der Titelleiste im virtuellen Bildschirm liegt (Rechteck um alle Monitore), nicht je Monitor.
- Ein leeres Hauptfenster heißt in Menüs und Palette „Hauptfenster“; eine verschobene Verbindung zeigt ihr Zielfenster mit dem Explorer und holt es nach vorn.

## Folgen

- Neuer Code, der „die angezeigte Verbindung“ braucht, fragt das Fenster (`[CascadingParameter] ShellWindow Window`, `Window.Shown`), nicht den Hub. Was über alle Verbindungen läuft, nimmt `Hub.Open`; was nur das eigene Fenster betrifft, `Window.Open`.
- Was über alle Workspaces geht (Beenden, Halte), liegt in `AppWork` und ist für alle Fenster dasselbe; neue app-weite Zustände dorthin, Zustand eines Fensters in `ShellState`.
- Ein Neuladen der Seite (Absturz des Renderers) baut nur die Shell dieses Fensters neu; Tabs und Tracker liegen jetzt in `AppWork` und bleiben. Die Frage vor dem Neuladen ist seit R14 entfallen (ADR 0073).
- Der Satellit (WP-115) und eine geteilte Ansicht bauen auf demselben Zuschnitt.
