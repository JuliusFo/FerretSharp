# WP-112 Zweites Fenster → Release 3.78.0, Fenstertitel: Release 3.81.0

Branch `wp/112-second-window` (von `main`), 2026-12-10. ADR 0065.

## Planung
Ziel: zwei Verbindungen gleichzeitig sehen, z. B. Prod auf dem zweiten Monitor neben Test. Entscheidungen des Nutzers vom 2026-12-07 und 2026-12-10 stehen vollständig unter „Entscheidungen im Einzelnen“ und in ADR 0065; kurz:

- Eigenes Fenster statt geteilter Ansicht, beliebig viele; eine Verbindung gehört genau einem Fenster und zieht mit Workspaces, Tabs und Transaktionen um.
- Hauptfenster besonders (Schließen beendet die App, Frage über alle Fenster); Nebenfenster selbstständig, Schließen gibt die Verbindungen zurück.
- Volle Oberfläche je Fenster, „in Fenster ‹Titel›“ mit Sprung, Titel aus den Verbindungen, Palette mit „Zu Fenster wechseln“ und Verschieben, „In neuem Fenster öffnen“ ohne Standardkürzel.
- Merken von Platz und Verbindungen, beim Start nur das Hauptfenster, Wiederöffnen beim Verbinden, Rückfall auf den Monitor des Hauptfensters.

Beim Start (2026-12-10, „Ja, loslegen“) bestätigt:
- Verschieben baut die Tabs im Zielfenster neu auf: Zeilen und Scrollstand laden neu; Filter, Ausstehendes, Undo und Transaktion bleiben; getippte, nicht übernommene Formularwerte werden vorher ausstehende Änderungen.
- Die Frage vor dem Neuladen nach einem Absturz (`CrashReload`) bleibt unverändert; ob sie entfallen kann, kommt in den Backlog.
- Eine noch nicht offene Verbindung, von außen geöffnet, geht an ihren gemerkten Fensterplatz, sonst an das zuletzt fokussierte Fenster; eine offene holt ihr Fenster nach vorn.

### Entscheidungen im Einzelnen (aus der Roadmap, Stand 2026-12-15)
**Entschieden (Nutzer, 2026-12-07):** ein zweites Fenster statt einer geteilten Ansicht im selben Fenster, auch wenn es mehr Arbeit ist.

**Ausgangslage im Code (2026-12-07):**
- `Shell.razor` legt seinen `ShellState` selbst an (`new()`). Eine zweite `Shell` in einem zweiten Fenster hätte also ihren eigenen.
- Gemeinsam bleiben die Singletons des Hosts: `ConnectionHub` (ein DI-Scope je offener Verbindung mit `ActiveConnection` und `WorkspaceManager`), `ConnectionManager`, die Stores, die Einstellungen und `ShortcutService`.
- `ShellState` hält aber auch, was für die ganze App gilt: die Tab-Modelle (`WorkspaceTabs`) aller Verbindungen, Meldungen und den Agenten-Eingang.
- Der Host kennt genau ein `MainWindow` (rund 17 Stellen: Besitzer der Dialoge, Theme, Beenden, Absturzschutz).

Bauplan (Vorschlag von Claude, vom Nutzer am 2026-12-10 als Ganzes bestätigt):
- **Eine Verbindung gehört genau einem Fenster** (entschieden, Nutzer 2026-12-07).
  - „In neuem Fenster öffnen“ gibt es im Verbindungsbaum und in der Befehlspalette. Die Verbindung zieht mit ihren Workspaces, Tabs und offenen Transaktionen um, nichts wird neu verbunden.
  - Die übrigen Fenster zeigen sie als „in Fenster ‹Titel›“ mit einem Sprung dorthin.
  - Damit gibt es nie zwei Tab-Modelle für denselben Workspace und keinen Abgleich zwischen Fenstern.
- **Zuschnitt des Zustands, als erste Stufe ohne sichtbare Änderung** (Refactoring, Tests grün, eigener Commit):
  - *für die ganze App:* offene Verbindungen, Workspaces und ihre Tabs, Meldungsverlauf (WP-110), Agenten-Eingang, `ExitGuard`;
  - *je Fenster:* Seite, aktuelle Verbindung, aktiver Workspace, Dock, Dialoge, Fokus.

  Das ist der Großteil der Arbeit. Danach erst das Fenster.
- **Host:**
  - Ein `IWindowService` liegt in UI, die Umsetzung in App. Jedes Fenster ist ein WPF-Fenster mit eigener BlazorWebView auf derselben WebView2-Umgebung: ein gemeinsamer Browserprozess, ein eigener Renderer je Fenster.
  - Dialoge, native Datei-Dialoge und Fehlerberichte gehören dem Fenster, aus dem sie kommen.
  - Dunkle Titelleiste (`WindowTheme`), Render- und Absturzschutz gibt es je Fenster.
  - Die Prüfliste des Forks (`app-host.md`) für zwei WebViews durchgehen.
- **Tastenkürzel** gelten im Fenster mit dem Fokus.
- **Kennzeichnung:** Der Fenstertitel nennt die Verbindungen, damit man die Fenster in der Taskleiste unterscheidet: `FerretSharp – Prod-ABC · Test-XYZ`, auch im Hauptfenster, bei vielen Verbindungen gekürzt; ohne Verbindung nur `FerretSharp`. Geändert (Nutzer, 2026-12-15): die angezeigte Verbindung vorn, der App-Name hinten (`Prod-ABC · Test-XYZ – FerretSharp`). Die Umgebung in Titelleiste und Taskleiste hat der Nutzer am 2026-11-19 abgelehnt, deshalb gibt es keine Farbe dort; die Kennzeichnung im Fenster selbst bleibt wie heute.
- **Schließen:**
  - Schließt man ein zweites Fenster, wandern seine Verbindungen ins Hauptfenster zurück. Keine Transaktion endet.
  - Beenden der App über das Hauptfenster fragt wie heute nach offenen Transaktionen, jetzt über alle Fenster.
- **Merken:** Position, Größe und Monitor jedes Fensters und welche Verbindungen es zeigte. Die App verbindet beim Start nichts von selbst, deshalb startet nur das Hauptfenster. Verbindet man eine Verbindung, die zuletzt in einem Nebenfenster war, öffnet dieses Fenster wieder an seinem Platz (kommt eine zweite Verbindung desselben Fensters dazu, geht sie in dasselbe Fenster). Leere Fenster nach dem Start gibt es nicht. Fehlt der Monitor, öffnet das Fenster auf dem Monitor des Hauptfensters.
- **Links und Agenten:** Links (ADR 0026) und `open_tab` (WP-99) öffnen in dem Fenster, das die Verbindung zeigt.
- **Entschieden (Nutzer, 2026-12-10), Verhalten der Fenster** (Vorschläge von Claude, alle übernommen):
  - **Hauptfenster:** bleibt besonders. Schließen beendet die App (Frage nach offenen Transaktionen über alle Fenster), die Nebenfenster schließen mit. Ein zweiter Start holt weiter das Hauptfenster nach vorn (`RunningInstance`); Updates und Absturzschutz hängen daran.
  - **Selbstständig:** Nebenfenster sind unabhängige Fenster ohne WPF-`Owner`, mit eigenem Taskleisten-Knopf, einzeln minimierbar und auch hinter dem Hauptfenster.
  - **Volle Oberfläche:** Jedes Fenster zeigt Explorer, Verbindungsbaum, Befehlspalette und Einstellungen. Der Verbindungsbaum zeigt alle Verbindungen; die eines anderen Fensters mit „in Fenster ‹Titel›“ und Sprung dorthin. Verbinden aus einem Fenster verbindet in diesem Fenster.
  - **Letzte Verbindung getrennt:** Das Nebenfenster bleibt offen und zeigt die Startseite; geschlossen wird es nur vom Nutzer.
  - **Kein Ziehen von Tabs** zwischen Fenstern, es wandert nur die ganze Verbindung.
  - **Einstellungen** gelten für die ganze App, eine Änderung wirkt sofort in allen Fenstern (z. B. Theme). Das **Dock** gilt je Fenster (eigenes offenes Panel); die Breite ist eine für alle, gespeichert wird die zuletzt gesetzte.
  - **Meldungen:** Ein Toast erscheint im Fenster seiner Verbindung, ohne Verbindung im Fenster mit dem Fokus. Meldungsverlauf und Agenten-Eingang gelten für die ganze App, ihre Zahl steht in jedem Fenster.
  - **Befehlspalette** je Fenster, dazu „Zu Fenster ‹Titel› wechseln“ und die beiden Befehle zum Verschieben.
  - **Tastenkürzel** für „In neuem Fenster öffnen“: standardmäßig keins, vergebbar unter Einstellungen › Tastenkürzel.
- **E2E:** zwei Fenster mit echter Windows-Eingabe prüfen (`docs/e2e-testing.md`), auch Ziehen zwischen Monitoren mit verschiedener DPI.
- **Entschieden (Nutzer, 2026-12-07), zu den offenen Fragen:**
  - **Anwendungsfall:** zwei unabhängige Arbeiten nebeneinander, kein Vergleich derselben Tabelle. Deshalb gibt es keinen „gleichen Filter im anderen Fenster“ und keine Kopplung zwischen den Fenstern. Einzige Ausnahme: ein Satellit-Fenster mit einem einzelnen Tab (WP-115, Nutzer 2026-12-09).
  - **Dieselbe Verbindung in zwei Fenstern:** nein. Eine Verbindung gehört genau einem Fenster (siehe oben).
  - **Geteilte Ansicht im selben Fenster:** eventuell später, als eigenes Paket nach WP-112, das auf denselben Zuschnitt des Zustands baut. Steht im Backlog.
- **Wie viele Fenster: beliebig viele** (entschieden, Nutzer 2026-12-07). Zur Frage des Nutzers, wie relevant das ist: Für den Aufwand kaum.
  - Ist der Zustand je Fenster getrennt, kostet ein N-tes Fenster im Code nicht mehr als das zweite. Eine Festlegung auf genau zwei spart nichts, schafft aber Sonderfälle („Fenster 2“).
  - Begrenzt ist die Zahl ohnehin durch die Verbindungen, weil jede genau einem Fenster gehört.
  - Spürbar ist nur der Speicher: ein Renderer-Prozess von WebView2 je Fenster.
  - Gebaut als Liste von Fenstern, ohne festes Limit. Menütexte (entschieden, Nutzer 2026-12-07): „In neuem Fenster öffnen“ und „In Fenster ‹Titel› verschieben“.
- **Satellit-Fenster für einen einzelnen Tab:** eigenes Paket WP-115 nach diesem. Die Regel „eine Verbindung gehört genau einem Fenster“ bleibt, der Satellit gehört zum Fenster seiner Verbindung (entschieden, Nutzer 2026-12-09).

## Gebaut
In Stufen, jede mit eigenem Commit:

1. **Zuschnitt des Zustands (ohne sichtbare Änderung):** `AppWork` (Singleton) hält Workspaces, Tabs, Schemas, Schreibvorgänge, Gates, Halte und Grid-Historie; `ShellWindow` den Zustand eines Fensters (`Current`/`Shown`/`Previous`, `Open`); `ConnectionHub` die Besitzer (`WindowOf`, `Move`, `OpenWindow`, `CloseWindow`, `FocusRequested`, `RememberedWindowOf`). Jedes Fenster hat eigenen `ShellState`, `ShellController`, `WorkspaceLifecycle`, `WorkspaceEditing`, `AutoReconnect`. Verbinden, Links, SQL-Tabs und Agenten-Anfragen gehen an das Fenster der Verbindung (`ShellState.OtherWindowOf`, `ShellController.HandleAgentRequest`); Halte filtert `WorkspaceEditing` je Fenster.
2. **Host:** `MainWindow` wird `ShellHostWindow` (für alle Fenster, Fenster-Id als Root-Parameter `Shell.WindowId`); `WindowHost` öffnet je `ShellWindow` ein natives Fenster, setzt den Titel (`WindowTitle`) und holt Fenster nach vorn; `WindowTheme` für alle Fenster; `WebViewCrashGuard` mit toten Seiten je WebView (`IsPageDead`, `Detach`); native Dialoge mit dem aktiven Fenster als Besitzer (`OwnerWindow`).
3. **UI:** „In neuem Fenster öffnen“ und „In Fenster ‹Titel› verschieben“ im Verbindungsmenü (Verbindungsseite, Umschalter); Kennzeichnung `WindowTag` („in Fenster ‹Titel›“, auf der Seite und im Menü mit Sprung); Palette mit Gruppe „Fenster“ (`QuickPaletteSearch.WindowCommands`); Aktion `ShortcutAction.OpenInNewWindow` ohne Standardkürzel; `WorkspaceLifecycle.OpenInNewWindow`/`MoveToWindow`/`MoveRefusal`.
4. **Merken:** `WindowLayout` (Core) mit `windows.json`; `WindowHost` speichert bei jedem Fensterwechsel einer Verbindung und beim Beenden, stellt den Platz des Hauptfensters her und öffnet Nebenfenster an ihrem Platz (Rückfall neben dem Hauptfenster); `ShellController.ConnectInRememberedWindow`; `ShellWindow.ConnectWhenShown` für eine Verbindung, die ein noch startendes Fenster verbinden soll.
5. **Links von außen:** Ein Link auf eine nicht offene Verbindung geht an ihr gemerktes Fenster (wieder geöffnet), sonst an das zuletzt benutzte (`ConnectionHub.LastFocused`, vom Host bei `Activated` gesetzt; `ShellState.HandOverLink`); was ein startendes Fenster tun soll, ist eine Warteschlange (`ShellWindow.WhenShown`). Agenten-Anfragen brauchen eine offene Verbindung und gehen an deren Fenster.
6. **E2E-Befunde:** verschobene Verbindung zeigt ihr Zielfenster mit dem Explorer und holt es nach vorn; leeres Hauptfenster heißt „Hauptfenster“; `IsUsable` nicht mehr in der Datei. E2E-Skripte: `cdp.mjs list` und `CDP_TARGET`, `Invoke-RealClick.ps1 -Window`.

- **Texte:** `SettingsText.ActionOpenInNewWindow`/`HintOpenInNewWindow`; `ConnectionViewText.ConnectionMenu_OpenInNewWindow`/`ConnectionMenu_MoveToWindow`/`Connection_TagInWindow`/`Connection_TagInWindowTitle`; `ShellText.Window_MoveRefusedBusy`/`Window_Main`/`Palette_GroupWindows`/`Palette_SwitchToWindow`/`Palette_MoveToWindow` – Englisch und Deutsch.
- **Tests:** UI `ShellWindowTests` (15: Besitz, Weiterleiten, Verschieben mit Tabs und Änderungen, Schließen, Ablehnen bei laufender Arbeit, Palette, Wiederöffnen, Link an das zuletzt benutzte Fenster), `WindowTitleTests`; Core `WindowLayoutTests`.

## Vorschläge (nicht bestätigt)
- **Wiederöffnen nur aus dem Hauptfenster:** Verbinden im Hauptfenster einer Verbindung, die zuletzt in einem Nebenfenster war, öffnet dieses; aus einem Nebenfenster verbindet man dort („Verbinden aus einem Fenster verbindet in diesem Fenster“).
- **Eine getrennte Verbindung bleibt ihrem Fenster zugeordnet**, bis sie in einem anderen offen ist; schließt der Nutzer ein Nebenfenster, gehen seine offenen Verbindungen ins Hauptfenster und verlassen den Platz.
- **Nicht verschieben**, solange auf einer Session der Verbindung etwas läuft, eine Frage zu einem Schreibproblem wartet oder ein Hintergrund-Lesen läuft – Meldung mit dem Namen.
- **Monitor fehlt** = die Mitte der Titelleiste liegt außerhalb des Rechtecks um alle Monitore.
- Ein neues Fenster öffnet 48 px rechts unter dem Hauptfenster in dessen Größe; eine verschobene Verbindung holt ihr Zielfenster nach vorn.
- Ein leeres Hauptfenster heißt in Menüs und Palette „Hauptfenster“.
- Einen Meldungsverlauf (WP-110) gibt es noch nicht: Toasts erscheinen im Fenster, dessen Shell sie meldet – bei Aktionen auf einer Verbindung das Fenster der Verbindung.

## E2E
Scratch-Instanz (`--data-dir`, Deutsch) gegen den eigenen Container `ferret-wp112` (Port 1563), zwei Verbindungen Dev-112 und Test-112, Maus mit echter Windows-Eingabe (`Invoke-RealClick.ps1 -Window`), Zustand je Fenster per CDP (`CDP_TARGET`):
- Rechtsklick auf Dev-112 (verbunden, Verbindungsseite) → „In neuem Fenster öffnen“: zweites Fenster „FerretSharp – Dev-112“ 48 px versetzt vorn; im Hauptfenster „in Fenster „Dev-112““; Klick darauf holt das zweite Fenster nach vorn.
- Test-112 im Hauptfenster per Doppelklick verbunden (Titel folgt); im Umschalter Rechtsklick → „In Fenster „Dev-112“ verschieben“: Titel „FerretSharp – Dev-112 · Test-112“, das Hauptfenster zeigt die Startseite mit beiden Kennzeichnungen.
- Befehlspalette im zweiten Fenster: „Zu Fenster … wechseln“ und „Verbindung in Fenster … verschieben“; Verschieben zurück ins Hauptfenster.
- Tabelle KUNDEN im zweiten Fenster geöffnet, Verbindung per Palette ins Hauptfenster verschoben: Tab mit, Zeilen neu geladen; leeres Nebenfenster zeigt die Startseite.
- Leeres Nebenfenster und eines mit Verbindung geschlossen: keine Frage, Verbindung zurück im Hauptfenster, das zeigt, was es zeigte.
- Dev-112 in eigenes Fenster, auf 260,140 1200×760 gestellt, App beendet: `windows.json` mit beiden Plätzen. Neustart: nur das Hauptfenster, an seinem Platz; Doppelklick auf Dev-112 im Hauptfenster öffnet das Nebenfenster an 260,140 in 1200×760, die Passwortfrage kommt dort, Tab KUNDEN wiederhergestellt.
- Ausstehende Änderung im Nebenfenster (Zelle per echtem Doppelklick bearbeitet), Hauptfenster geschlossen: Frage im Hauptfenster nennt den Workspace; „Abbrechen“ lässt die App offen, „Verwerfen“ beendet sie.
- Platz in `windows.json` auf x = −9000 gesetzt, Neustart, verbunden: Fenster 48 px rechts unter dem Hauptfenster in der gemerkten Größe 1200×760.
- Nebenfenster auf den linken Monitor gestellt: zeichnet, Startseite mit Kennzeichnung.
- Log: 0 ERR/WRN.
- Gefunden und behoben: Zielfenster blieb beim Verschieben hinten und auf der Verbindungsseite; `isUsable` in `windows.json`; leeres Hauptfenster hieß in der Palette „FerretSharp“.
- **Nicht geprüft:** ein Link von außen (zweiter Start mit Link) in ein Nebenfenster – nur als Unit-Test; Ziehen zwischen Monitoren mit verschiedener Skalierung (alle drei Monitore des Rechners haben 100 %); Taskleiste und Alt+Tab nur über die Fensterliste (eigene Titel, kein Owner), nicht im Bild; die Fork-Prüfliste aus `wp-95-hwnd-webview.md` nicht vollständig für zwei WebViews (gezeichnet, geklickt, Doppelklick, Schließen und Neustart geprüft; Maximieren, Ziehen aus dem Fenster und Ende des Browser-Prozesses nicht).

## Nachtrag: Code-Review (2026-12-10)
Eigener Reviewer-Agent, zwei Durchgänge und eine Nachprüfung. Der Nutzer: „Deine Vorschläge passen“ (alle 16 Befunde beheben; Schließen bei laufender Arbeit abbrechen; Bericht und Serverlast nur mit den Verbindungen des eigenen Fensters), zum zweiten Durchgang „Beenden, 17–22 fixen“.

1. Seite eines geschlossenen Fensters nicht entsorgt, nach einem Absturz neu geladen als Hauptfenster (Exit-Frage, Links) – behoben: `WebView.DisposeAsync` im `Closed`, `WebViewCrashGuard` lädt keine Seite eines geschlossenen Fensters, eine Shell mit unbekannter `WindowId` startet nichts. E2E: Seite nach dem Schließen weg.
2. Schließen umging die Prüfung des Verschiebens (getippte Werte verloren, laufende Arbeit im toten Fenster) – behoben: `WorkspaceLifecycle.CloseRefused`, das Fenster bleibt offen und meldet es (nicht beim Beenden der App). E2E mit laufendem PL/SQL-Block.
3. Verschieben in ein inzwischen geschlossenes Fenster – behoben (`Move` lehnt ab, `IsOpen`).
4. Jedes neue Fenster las Verbindungen und andere App-Dateien neu – behoben: nur das Hauptfenster liest.
5. Fehlende Tests (Agenten-Weiterleitung, Exit-Frage über Fenster, Verschieben aus drittem Fenster, Schreibproblem je Fenster, Shell eines geschlossenen Fensters) – ergänzt.
6. Zurückgegebene Verbindung beendete ihren LINQ-Host nie – behoben (`HiddenSince`).
7. Sprung zeigte im Zielfenster nicht den Explorer, schaltete das eigene um – behoben (`ShellWindow.Show`, Aufrufer nur für eigene Verbindungen).
8. `Show` nahm geschlossene Verbindungen und `Idle` – behoben.
9. Speichern beim Beenden konnte am Gate hängen – behoben: Schreiben auf dem Pool, nacheinander (zweiter Durchgang: Reihenfolge).
10. Verschieben während Auto-Neuverbinden – behoben: Verschieben und Schließen beenden das Neuverbinden wie „Stopp“ (Entscheidung des Nutzers; die erste Fassung lehnte ab und hielt bei VPN-Ausfall das Fenster bis zu 10 min offen).
11. Keine Obergrenze für Fensterplätze, gelöschte Verbindungen blieben in `windows.json` – behoben (`WindowPlace.Limit`, `known`; erst nach dem Lesen der Verbindungen, `ConnectionManager.IsLoaded`).
12. Absturz eines Nebenfensters fragt nach den Änderungen aller Fenster – nicht geändert (Entscheidung des Nutzers: `CrashReload` bleibt), Hinweis beim Backlog-Punkt.
13. Bericht und Serverlast listeten Verbindungen aller Fenster – behoben (nur eigene, Entscheidung des Nutzers).
14. Tooltip „Die angezeigte Verbindung …“ im Menü jeder Verbindung – behoben (eigener Text).
15. Ein Fehler beim Öffnen eines Fensters beendete das Hub-Ereignis – behoben (`try`, Verbindungen zurück ans Hauptfenster).
16. Start und Ende jeder Arbeit renderte das eigene Fenster zweimal – behoben (`AppWork.Changed` mit Herkunft).
17. Direktes `Lifecycle.ConnectAsync` für eine Verbindung eines anderen Fensters fragte im falschen Fenster nach dem Passwort – behoben (Weiterleitung).
18. Nachprüfung: Ein Verschieben, das nicht stattfand (Zielfenster inzwischen zu), beendete das Neuverbinden trotzdem – behoben (erst nach erfolgreichem `Move`).

## Nachtrag: Titel mit der angezeigten Verbindung vorn (2026-12-15)
Branch `feat/window-title-active-first`. Der Nutzer wollte die aktive Verbindung vorn im Titel; Claude hat bewertet und vorgeschlagen, zusätzlich den App-Namen ans Ende zu stellen (wie die Tab-Fenster aus WP-115). Der Nutzer: „Aktive vorn, App hinten“.

- **Gründe:** Bei mehr als drei Verbindungen verschwand die angezeigte im „+n“. In Taskleiste und Alt+Tab werden lange Titel abgeschnitten, und der Präfix `FerretSharp – ` belegte genau den Platz, der die Fenster unterscheidet.
- **Preis:** Der Titel ändert sich bei jedem Wechsel der Verbindung (auch Alt+O). Ein Fenster bleibt trotzdem an jedem seiner Namen erkennbar, weil jede Verbindung genau einem Fenster gehört.
- **Gebaut:** `WindowTitle.NamesOf` stellt `ShellWindow.Current` vor die übrigen (Reihenfolge des Öffnens), `Of` hängt ` – FerretSharp` an; ohne Verbindung bleibt `FerretSharp`. Menüs und Palette (`Label`) nennen das Fenster ebenso – sonst hieße dasselbe Fenster im Menü anders als in der Titelleiste. Neu setzen musste der Host nichts: `ShellWindow.ShowOwn` meldet den Wechsel schon über `ConnectionHub.Changed`.
- **Tests:** `WindowTitleTests` (Format, angezeigte vorn auch bei „+n“, Wechsel und Alt+O melden `Hub.Changed`, Umbenennen).
- **E2E** (Testinstanz, eigener Container, vier Verbindungen, echte Klicks): ohne Verbindung `FerretSharp`; nacheinander verbunden, der Titel folgte jedes Mal bis `E2E-D · E2E-A · E2E-B +1 – FerretSharp`; Alt+O hin und zurück; E2E-B in ein neues Fenster (`E2E-B – FerretSharp`, Hauptfenster ohne „+n“); die angezeigte umbenannt, Titel sofort neu; Nebenfenster geschlossen, E2E-B zurück im Hauptfenster. Log 0 ERR/WRN. Taskleiste und Alt+Tab nur über die Fensterliste, nicht im Bild.

## Nachtrag: Code-Review (2026-12-15)
Eigener Reviewer-Agent, zwei Durchgänge. Der Nutzer: „1, 2 und V1“.

1. Kein Test hielt fest, dass ein Wechsel (auch Alt+O) `Hub.Changed` meldet – darauf allein setzt der Host den Titel neu. Behoben: Der Test zählt die Meldungen; Gegenprobe ohne `RaiseChanged` in `ShowOwn` scheitert.
2. Nicht im echten Fenster geprüft – behoben: E2E oben.
3. (V1, vorher schon da seit 3.78.0) Nach dem Umbenennen einer offenen Verbindung blieb der alte Name im Titel bis zum nächsten Wechsel: Der Host las beim Speichern den Namen, bevor die offene Verbindung das gespeicherte Profil übernahm, und der Hub meldete danach nichts. Erst per Test nachgestellt, dann behoben: `ConnectionHub.UseSaved` meldet `Changed`, wenn sich das Profil einer offenen Verbindung ändert.
4. Zweiter Durchgang: Protokoll und CHANGELOG fehlten für die Fixes – nachgetragen.
