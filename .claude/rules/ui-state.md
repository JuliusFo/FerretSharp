---
paths:
  - "src/FerretSharp.UI/State/**"
  - "src/FerretSharp.UI/Components/**"
  - "src/FerretSharp.UI/*.razor*"
  - "tests/FerretSharp.UI.Tests/**"
---

# UI – Zustand und Dienste

Muster der Komponenten: `ui.md`; Fenster, Satelliten, Tabs: `ui-windows.md`; Schreiben und Statements: `ui-statements.md`; Tests der State-Klassen: `tests-ui.md`.

- **Ordner:** `State/` hat Ordner je Bereich, der Namespace bleibt `FerretSharp.UI.State`. Neue Dateien in den passenden Ordner, sonst greifen die `paths` der Regeln nicht.
- **Testbare Logik** gehört in eine reine Klasse unter `State/` mit Tests in `tests/FerretSharp.UI.Tests`. Braucht sie die Komponente, bekommt sie ein schmales Interface, das die Komponente implementiert (`IDisplayNamesGrid`, `IFormGrid`).

## Dienste und Dialoge
- Dienste einer Verbindung (`ActiveConnection`, `WorkspaceManager`, `ClrModelManager`, `PresentationService`, `LinqConsoleService`, `CodeUsageService`, `QualityService`) sind **Scoped** und kommen als `[CascadingParameter]` über `ConnectionScopeView`, **nie per `@inject`/`[Inject]`** – sonst bekommt die Komponente eine Geisterverbindung (`ConnectionServiceInjectionTests`). `ShortcutService` ist nicht verbindungsgebunden.
- Explorer und Tab-Seiten jeder offenen Verbindung bleiben unter ihrem `ConnectionScopeView` gemountet. Leisten, Dialoge und Seiten hängen an `Window.Shown`, sind darauf gekeyt (Geschwister mit verschiedenen Keys) und entstehen bei jedem Verbindungswechsel neu: Was ihn überstehen soll (Suche, offener Dialog), liegt im Dienst.
- Dialoge und Bestätigungen fordern Komponenten über den kaskadierten `ShellState` an. Was mit Workspaces und ihren Änderungen passiert (Commit, Rollback, Sperren, Verbinden, Trennen, Tab schließen, „vorher fragen“ über `GuardAsync`), liegt im kaskadierten `WorkspaceLifecycle`; Leisten und `DialogHost` bekommen ihn als Parameter, damit sie mit der Shell neu rendern. Workspace einer beliebigen Verbindung: `ConnectionHub.OwnerOf(workspaceId)`.
- Die Dialoge des `DialogHost` bedienen nur die **angezeigte** Verbindung, sonst öffnet die Anfrage später ungefragt. Freischalten nur über `WorkspaceLifecycle.RequestUnlock` (zeigt den Workspace selbst); wer für einen anderen Dialog des `DialogHost` einen Workspace im Hintergrund bedient (Schema-Vergleich, Kopieren), zeigt ihn vorher (`Window.ShowWorkspace`).
- Die Workspace-Leiste (WP-121) steht außerhalb des `ConnectionScopeView` und hält Chips mehrerer Verbindungen: Ihre Teile bekommen die Verbindung als Parameter (`Connection`), nie kaskadiert. Welcher Workspace an welcher Stelle steht, sagt nur `WorkspacePlaces`.

## Fallen, die fast jede Komponente betreffen
- Ist eine Ansicht zu sehen? `Shell.Shows(tab)`, nicht `ActiveTab == tab` – sonst liest und rendert ein Tab in eigenem Fenster nicht.
- Was nach einem `await` einen Tab eines bestimmten Workspaces braucht, öffnet ihn über `ShellState.OpenTableIn(workspaceId, …)`/`FindWorkspace`, nie über `OpenTable`: Der folgt der angezeigten Verbindung, und der Nutzer kann gewechselt haben – ausstehende Änderungen landeten in einer anderen Datenbank.
- Verbindungen des eigenen Fensters sind `Window.Open`, `Hub.Open` sind die aller Fenster: Eine Seite, die zwischen den Verbindungen des eigenen Fensters wechseln lässt (Report, Serverlast), nimmt `Window.Open` (`ui-windows.md`).
- Filterzeilen eines Tabs nur über die Methoden von `TableTab` ändern (`SetFilterRows`, `AddFilterRow`, `MoveFilterRow` …), nie `FilterRows` direkt: Sie halten die Reihenfolge „ohne Gruppe, dann Gruppe für Gruppe“, der Index einer Zeile ist der ihrer Bedingung. Dahinter steht ein `FilterRowSet`; die Bedingungen eines Beziehungsfilters (WP-80) haben ihren eigenen.
- Wer Filterzeilen einzeln durchgeht (Werte nennen, Spalten prüfen, zählen), rechnet mit `FilterCondition.Relation`: `Column` ist dann leer, die Werte stehen in den inneren Bedingungen. Als Text immer `FilterText`. Ein neuer Weg, der mit `ReadFilter` liest, braucht vorher `RelatedTableLoader.EnsureAsync`, wenn der Tab nicht schon gezeigt ist. Gewartet wird, bevor sich am Tab etwas ändert: Nach einem Abbruch stünden sonst alte Zeilen unter dem neuen Filter (Review WP-80).

## DB-Aufrufe
- **Was niemand sieht, liest nicht:** Ein verborgener Tabellen-Tab ohne eigene Änderungen bekommt nach einem Schreiben `ReloadDue` statt des Befehls und liest beim Zeigen (`ShellState.ReloadTableTabs`, R35). Ausnahme: die Quelle eines verknüpften Tabs, der sonst die Zeilen zur alten Zeile zeigt. Ein neuer Weg, der „alle Tabs“ neu lesen lässt, geht darüber.
- Eine Ansicht, die das Dictionary selbst liest und offen bleibt, folgt dem neu gelesenen Schema über `SchemaFollower` (R38).
- Aus Komponenten über `Shell.RunDbAsync(Logger, Active, …)` (bzw. `CallDbAsync` auf dem UI-Thread) mit der kaskadierten `ActiveConnection`: einheitlich `DbResult` mit Fehler (geloggt, Verbindungsverlust an genau diese Verbindung), Ablehnung (`RefusedException` → Meldung) oder Abbruch (still). Fachliche Ablehnungen im Core sind `RefusedException`, Programmierfehler-Sperren `InvalidOperationException`.
- Der Aufruf in `RunDbAsync` läuft auf dem Threadpool: Darin nur lesen und sammeln, was er braucht vorher und was er ändert nachher auf dem UI-Thread. Zustand, den eine laufende Abfrage liest, als Momentaufnahme herausgeben – ein Kind bekommt ihn dann als `Func`, nicht als Wert vom letzten Zeichnen (Review WP-80).
- Eine Tabelle, die fehlt oder für die die Rechte fehlen, ist bei `GetDetailsAsync` kein Fehler, sondern `TableDetails` ohne Spalten: abfragen, bevor jemand `Columns[0]` nimmt (Review WP-80).
- Wer Fehler als Ergebnis zeigt statt wirft (Zählen, Nachschlagen), fängt alles außer Abbruch und Verbindungsverlust, nicht nur `DatabaseException`: Die Filterprüfung wirft vorher `QueryValidationException`.
- Was je Verbinden im Hintergrund liest (eigene Session), bricht ab, sobald `Active.Schema` wechselt, hat ein Zeitlimit und gibt beim Trennen frei, was es hält; „einmal je Verbinden“ merkt sich ein Singleton, nicht die Shell.
- Wer nur Verschlechterungen meldet („ungültig geworden“), übernimmt die Verbesserung trotzdem in den Vergleichsstand, sonst fällt die nächste Verschlechterung nicht auf (Review WP-120).
- Was schemaweit auf der Explorer-Session liest, wartet bei einem Schema aus dem Cache auf `SchemaCache.WhenCheckedAsync` – sonst verwirft der Abgleich das Gelesene, über das VPN das teuerste Lesen doppelt.
- Beziehungen des C#-Modells kommen erst nach dem Verbinden (`ClrModelPhase.Loaded`): Beim Wiederherstellen heißt „nicht gefunden“ nicht „weg“, sonst löscht es das nächste Speichern (`ShellState.ConfirmLinks`). Ebenso vermutete Beziehungen und die einer Audit-Tabelle, solange ihre Quelle nicht gelesen ist (`SchemaCache.KnowsRelationsLike`, R28).

## Meldungen (WP-110)
- `Notify` schreibt jede Meldung auch in den Verlauf. Was nach einem `await` oder im Hintergrund meldet, nennt seine Verbindung (`on: shell.SourceOf(workspaceId)`, `NoticeSource.Of(connection)`, `NoticeSource.App`) – sonst hängt der Eintrag an der angezeigten, und ein Prod-Text steht unmaskiert bei Dev.
- Text einer Ausnahme (auch `ConnectionError`): `error:` mitgeben – auf Prod bleiben dann nur die Codes, und ohne `level:` wird die Meldung ein Fehler. Text mit einem Wert (getippt, Filter, Schlüssel, Zelle): `masked:`. Warnungen mit Werten: `NotifyNamingValues`; bei fertigen Warnungen aus dem Core (`ExportText.Warnings`) an der Quelle nachlesen.
- Eine Ablehnung dort, wo der Nutzer gerade klickt, ist Info, kein Fehler. Ein Fehlerdialog, der von selbst aufgeht: `ShowFailed`; „Details“: `ShowError`.

## Dateien
- Einstellungen speichert eine Komponente (auch Breiten und Schalter) nur über `Shell.TrySaveSettingsAsync(…)`: Sie gelten sofort, scheitert die Datei, kommt „nicht gespeichert“ statt einer Ausnahme.
- Was ein einzelner Klick in eine eigene Datei schreibt (Favoriten), läuft nacheinander und rechnet die neue Liste erst nach dem Warten aus dem aktuellen Stand – sonst verliert ein zweiter Klick den ersten.
- `HistoryFileStore.AddAsync` liefert bei einer neueren oder gesperrten Datei nur den neuen Eintrag: mit der Liste im Speicher zusammenführen, weder ersetzen noch verwerfen.
- Bedingungen einer Verknüpfung (`TabLinkState`, `DetailPaneState`) aus einer Datei nur über `FilterCondition.FromFileOfLink` (ohne Gruppe, immer aktiv; war etwas zu reparieren, endet die Verknüpfung), eigene Filterzeilen über `FromFile`.
