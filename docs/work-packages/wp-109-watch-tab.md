# WP-109 Tab beobachten → Release (offen)

Branch `wp/109-watch-tab` (von `main`), 2026-12-13.

## Planung
Aus der Roadmap (UX-Ideensammlung 2026-12-06):

Branch `wp/109-watch-tab`. Größe: klein bis mittel. Für die Fehlersuche in der eigenen App oder in Jobs: Man lässt einen gefilterten Tab offen und sieht, was sich ändert, ohne F5. Das Paket ergänzt den Daten-Diff (WP-44), der zwei Zeitpunkte vergleicht.

Vorschlag (nicht bestätigt):
- **Einschalten:** „Beobachten“ im Tab-Menü bzw. in der Fußzeile, mit Intervall. Vorschlag: 5, 10 oder 30 Sekunden, mindestens 5.
- **Lesen:** Der Tab liest den ersten bzw. sichtbaren Block neu. C# vergleicht die Zeilen über PK bzw. ROWID mit dem vorigen Stand und gibt `grid.js` nur die geänderten Zellen. `grid.js` lässt sie über `flashCells` aufleuchten (Community, schon im Einsatz). Neue Zeilen werden markiert. Verschwundene Zeilen zählt die Fußzeile („−3 seit Beginn“). Keine Logik in JS.
- **Pausen:**
  - wenn der Tab nicht sichtbar oder das Fenster minimiert ist,
  - wenn der Tab ausstehende Änderungen hat oder eine Zelle bearbeitet wird,
  - wenn der Workspace gerade einen anderen Aufruf ausführt (`SessionGate`): Das Lesen steht dann nicht an.
- **Ende:** von selbst nach einer Weile, Vorschlag: 15 Minuten, mit Hinweis und „weiter“. Kein Beobachten über einen Neustart hinweg.
- **Prod:** erlaubt, nur lesend.

**Entschieden (Nutzer, 2026-12-13):**
- **Eigene Lese-Session, eine je Verbindung:** Beobachtet wird, was andere schreiben (die App des Nutzers, Jobs), also nur Committetes. Die Session geht beim ersten beobachteten Tab einer Verbindung auf, alle beobachteten Tabs der Verbindung teilen sie, mit dem letzten schließt sie. Die Workspace-Session bleibt frei: kein Streit am `SessionGate` mit Bearbeiten, Flush und Commit, und ein langes Statement oder eine gesperrte Session hält das Beobachten nicht an. Geflushte, nicht committete eigene Änderungen sieht der Tab nicht – die Fußzeile sagt „zeigt nur Committetes“.
- **Zuerst nur Tabellen-Tabs.** SQL-Ergebnisse nicht: Ohne Zeilenschlüssel bliebe nur ein Vergleich nach Position (eine eingefügte Zeile oben ändert scheinbar alle darunter), und jeder Lauf führte das ganze Statement neu aus. Als Folge im Backlog („SQL-Editor, PL/SQL, Explain-Plan“).

- Entschieden (Nutzer, 2026-12-13, beim Start, auf Claudes Vorschlag): **Ein beobachteter Tab ist nur lesend** – statt der Pausen bei ausstehenden Änderungen und beim Bearbeiten. Ein Tab mit eigenen Änderungen lässt sich nicht beobachten („erst übernehmen oder verwerfen“); zum Bearbeiten beendet man das Beobachten. Solange beobachtet wird, liest der Tab **alles** (Runden, Scrollen, F5, Zählen, Formular, Export) auf der Beobachtungs-Session, wie ein Zeitreise-Tab über `TabData` – Grid und Vergleich sehen denselben Stand.
- Vorschlag (nicht bestätigt), so gebaut:
  - Start im Tab-Menü und in der Fußzeile („Beobachten“), Intervall 10 s; in der Fußzeile umstellbar auf 5, 10, 30 s (eine neue Wahl wartet sofort neu).
  - Jede Runde liest die sichtbaren Zeilen und je 50 darüber und darunter (höchstens 400) in einem neuen Snapshot. Gleiche Schlüssel an gleicher Stelle → nur die geänderten Zellen neu (Aufleuchten über AG Grids `flashCells`); sonst lädt das Grid die gehaltenen Blöcke neu (`refreshInfiniteCache`, bleibt stehen), die geänderten Zellen leuchten nach dem Ankommen über ihren Schlüssel auf.
  - „Neu“ ist ein Schlüssel, den der Tab seit Beginn nie gesehen hat (weder in einer Runde noch in einem geladenen Block) – neue Zeilen bleiben bis zum Ende eingefärbt. „Weg“ ist eine sichtbare Zeile, deren Schlüssel die Runde nirgends mehr las (gelöscht oder nicht mehr im Filter). Die Fußzeile zählt beides und die geänderten Zellen seit Beginn.
  - Pause, solange der Tab nicht zu sehen ist (anderer Tab vorn, andere Ansicht als Daten), das Fenster minimiert ist (`document.visibilityState`) oder die vorige Runde noch läuft. Ende nach 15 min Wanduhr seit Beginn, bei einem Lesefehler mit dem Grund; „Weiter“ startet neu mit demselben Intervall. „Session trennen“ der Ladeanzeige gibt die Beobachtungs-Session auf.

## Gebaut
- **Core:** `ActiveConnection.WatchReads` (eigene `ReadSession`, ACTION `Watch`, Keep-alive, schließt mit der Verbindung); `ReadSession.Current` (Leseweg des committeten Stands), `ReadSession.Hold` (schließt mit dem letzten Halter), `ReadInNewSnapshotAsync` öffentlich und auch für ein schreibgeschütztes Profil; `RowWatch` (Vergleich einer Runde, Zähler, gesehene und neue Schlüssel); `RowBlocks.Replace`.
- **UI, State:** `TabWatch` (Intervall, Beginn, `RowWatch`, Aufleuchten nach dem Neuladen), `TabWatchEnd`, `TableTab.Watch`/`WatchEnd`/`WatchUnavailable`/`StartWatch`/`StopWatch` (Ende mit `StopWork`), `TabData` (beobachtet → `WatchReads.Current`), `WatchRunner` mit `IWatchedGrid` (Takt, Pausen, Ende, Runde), `WorkspaceLifecycle.StartWatch`/`StopWatch`/`ResetWatchReads`, `GridRows.MarkWatched` (`__w`, `__wf`), `GridBridge.VisibleRowsAsync`.
- **UI, Komponenten:** `FerretGrid` (implementiert `IWatchedGrid`, `CanEdit` nie beim Beobachten, folgt Start und Ende mit Neuladen), `TabFooter` (Start, Intervall, Zähler, Beenden; Ende mit „Weiter“), `TabBar` (Menüeintrag), `grid.js` (`visibleRows`, `flashWatched`, Zeilenklasse `fs-watch-new`), `ferretsharp.css`.
- **Texte:** `GridText.Watch_*` – Englisch und Deutsch.
- **Tests:** Core `RowWatchTests`, `ReadSessionTests` (neuer Snapshot auf schreibgeschütztem Profil, Halten), `RowBlocksTests`; UI `WatchRunnerTests`, `WatchedTabTests`, `GridRowsTests`, `TabFooterTests`; Integration `WatchReadsTests` (Prod-Snapshot gegen Oracle).
- **App:** `MinimizedPage` blendet die WebView aus, solange ihr Fenster minimiert ist (Hauptfenster, Nebenfenster, Satellit).
- **ADR:** Nachtrag zu 0047 (zweite Lese-Session).

## E2E
Scratch-Instanz (`--data-dir`, Deutsch) gegen den eigenen Container `ferret-e2e-wp109`, Maus mit echter Windows-Eingabe; Änderungen per sqlplus aus einer zweiten Session.
- Gefunden und behoben: **Minimiert blieb `document.visibilityState` auf `visible`** – das HWND-basierte WebView2 meldet das Minimieren nicht, die Runden liefen weiter. Jetzt blendet der Host die WebView aus, solange das Fenster minimiert ist (`MinimizedPage`); WebView2 setzt die Seite dann auf `hidden`, die Runde pausiert und holt die Änderung nach dem Wiederherstellen nach. Vorschlag (nicht bestätigt): für alle Fenster, nicht nur beim Beobachten – die Seite zeichnet minimiert ohnehin nicht.
- Hinter einem anderen Tab ruht die Watch-Session (`V$SESSION.LAST_CALL_ET` wächst), zurück auf dem Tab läuft die nächste Runde im Takt; nicht sofort beim Zeigen (offen, ob das gewünscht ist).
- Mit dem Ende des letzten beobachteten Tabs einer Verbindung schließt deren Watch-Session (Prod beendet: zwei → eine).

## Offen
- Beobachten von SQL-Ergebnissen: Backlog („SQL-Editor, PL/SQL, Explain-Plan“, Entscheidung des Nutzers 2026-12-13).
