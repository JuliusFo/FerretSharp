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

## Nachtrag: Code-Review (2026-12-14)
Separater Reviewer-Agent über den Branch, zwei Durchgänge. Entscheidung des Nutzers: „Ja, alle fixen, so wie vorgeschlagen“ (beide Male).
- M1 behoben: Eine Runde, die abbricht, ohne dass der Runner abbrach (Session getrennt), beendete die Schleife still – die Fußzeile zeigte weiter „Beobachtet“. Jetzt beendet jede Ausnahme mit Grund.
- M2 behoben: Runden ohne Zeitgrenze hingen über ein stilles VPN. Jetzt Intervall + 60 s, danach Session aufgegeben und Ende mit „Datenbank antwortet nicht“ (N2: 60 statt 30 s, länger als das gestaffelte Öffnen).
- M3 behoben: Zurücksetzen aus dem Diff und Agenten-Vorschläge legten Ausstehendes in einen beobachteten Tab; `OpenTableIn` übergeht ihn jetzt.
- M4 behoben (Verdacht, per CDP nachgestellt): Bei offener Zelleingabe startet „Beobachten“/„Weiter“ nicht, sondern sagt, erst abzuschließen; der leere Tracker geht beim Start sofort.
- M5 behoben: Das Ende der Beobachtung schloss die Session unter einem laufenden Export oder einer Zählung; jetzt erst nach der letzten Lesung.
- M6 behoben (Verdacht): Keine Runde, solange das Grid lädt; nach einer Runde mit Neuladen setzt die nächste einmal aus (N4).
- M7 behoben: Beim Beobachten keine Snapshot-Zeit und keine Warnung „mehrere Snapshots“ in der Fußzeile.
- M8 behoben: Ein beobachteter Vorschau-Tab bleibt (`KeepOpen`).
- K1 behoben: Fehler einer Runde ins Log, in der Fußzeile ein allgemeiner Text statt einer rohen Ausnahme.
- K2 behoben: Ohne Zeilenschlüssel (Struktur erst später bekannt) endet die Beobachtung mit Grund.
- K3 verworfen: „nur Committetes“ sichtbar in der Fußzeile ist keine Entscheidung des Nutzers, der Tooltip sagt es.
- K4 behoben: Eine Runde ab Zeile 0 startet keinen zweiten Snapshot.
- K5 offen: Tastaturfokus nach dem Wiederherstellen eines minimierten Fensters (`MinimizedPage`) nicht mit echter Tastatur geprüft – Windows holte die Testinstanz nicht nach vorn.
- K6 behoben: `docs/architecture.md` beschreibt die Watch-Session.
- K7 behoben: Vorgemerktes Aufleuchten eines verdrängten Neuladens verfällt mit der nächsten Runde.
- N1 behoben: Das Rundenlimit zählte das Warten hinter fremden Lesungen der geteilten Session mit und gab sie darunter auf; Runden starten erst, wenn die Session frei ist (`ReadSession.IsBusy`).
- N3 behoben: Die nach dem Zeitlimit abgehängte Runde wird beobachtet (kein „Unobserved task exception“ im Log).
- N5 behoben: Tests für Tracker beim Start, Hinweis bei offener Zelleingabe, Snapshot ab Zeile 0 und erneutes Halten während einer Lesung.
- Vorschlag des Reviewers, auf Claudes Empfehlung beibehalten: „Session trennen“ beendet alle beobachteten Tabs der Verbindung mit Grund, statt weiterzulaufen.
- Vorher schon da (Backlog): `visibleRows`/`firstVisibleRow` rechnen Pixel ÷ Zeilenhöhe, bei sehr vielen Zeilen streckt AG Grid die Höhe; ein Verbindungsverlust einer Neben-Session meldet die ganze Verbindung als verloren.

## Offen
- Tastaturfokus nach dem Wiederherstellen eines minimierten Fensters mit echter Tastatur prüfen (Review K5).
- Beobachten von SQL-Ergebnissen: Backlog („SQL-Editor, PL/SQL, Explain-Plan“, Entscheidung des Nutzers 2026-12-13).
