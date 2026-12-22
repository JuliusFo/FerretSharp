# WP-115 Satellit-Fenster für einen Tab → Release 3.78.0, Review-Korrekturen: Release 3.79.0

Branch `wp/115-satellite-window` (von `main` nach WP-112), 2026-12-10. ADR 0066.

## Planung
Ziel: ein einzelner Tab auf einem zweiten Monitor, z. B. ein verknüpfter Tab (WP-113) neben seiner Quelle. Entscheidungen des Nutzers vom 2026-12-09 und 2026-12-10 stehen vollständig unter „Entscheidungen im Einzelnen“ und in ADR 0066; kurz:

- Die Verbindung gehört weiter genau einem Fenster (WP-112); der Satellit gehört zum Fenster seiner Verbindung und geht mit ihr um.
- Bearbeitbar wie der Tab selbst; Commit, Rollback und Sperren im Fenster der Verbindung. Getrennt: derselbe Zustand wie dort, mit Hinweis und Knopf zum Verbinden.
- Beim Start bestätigt („Ja, loslegen“): ein Tab ohne Explorer, Tab-Leiste und Dock; Einstieg über das Tab-Menü und Ziehen aus dem Fenster; Schließen gibt den Tab zurück, Schließen des Tabs schließt den Satelliten; Dialoge des `ShellState` im Fenster der Verbindung, das nach vorn kommt; nur die Kürzel des Tabs, „Tab schließen“ gibt zurück (ohne Standardtaste); ein Satellit je Tab, beliebig viele, Vorschau-Tab wird fest; nicht wiederhergestellt nach Neustart, ein gemerkter Platz.

### Entscheidungen im Einzelnen (aus der Roadmap, Stand 2026-12-10)
**Entschieden (Nutzer, 2026-12-09):**
- Ein Tab lässt sich in ein eigenes Fenster abkoppeln, z. B. ein verknüpfter Tab auf den zweiten Monitor.
- Die Regel aus WP-112 bleibt: **Eine Verbindung gehört genau einem Fenster.** Der Satellit ist kein vollwertiges Fenster mit eigener Verbindung, sondern gehört zum Fenster seiner Verbindung.

**Entschieden (Nutzer, 2026-12-10):**
- **Bearbeitbar:** Der Satellit ist bearbeitbar wie der Tab selbst, nicht nur lesend wie der Detailbereich. Commit und Rollback liegen ohnehin im Fenster seiner Verbindung.
- **Getrennte Verbindung:** Der Satellit zeigt denselben Zustand wie der Tab im Fenster seiner Verbindung, mit Hinweis und Knopf zum Verbinden.

**Entschieden (Nutzer, 2026-12-10, Plan beim Start bestätigt):** die Vorschläge zu Inhalt, Einstieg, Zurück, Transaktion, Host und Merken, mit diesen Einzelheiten:
- **Inhalt:** genau ein Tab, ohne Explorer, ohne Tab-Leiste und ohne Dock (kein Formular, kein Inspektor; der Detailbereich geht). Kennzeichnung der Umgebung wie im Hauptfenster (Prod-Rahmen), Titel nennt Tab und Verbindung.
- **Einstieg:** Tab aus der Leiste aus dem Fenster ziehen, dazu „In eigenem Fenster öffnen“ im Tab-Menü. Ein Satellit je Tab, beliebig viele. Ein Vorschau-Tab wird beim Abkoppeln fest.
- **Zurück:** Schließt man den Satelliten, kehrt der Tab in die Tab-Leiste seines Fensters zurück (er wird nicht geschlossen). Schließt man den Tab, schließt der Satellit. Zieht die Verbindung in ein anderes Fenster (WP-112), gehört der Satellit danach zu diesem.
- **Transaktion:** Der Tab bleibt im Workspace seines Fensters, mit dessen Session und Transaktion. Commit, Rollback und Sperren laufen weiter über das Fenster der Verbindung. Der Satellit zeigt den Zustand (ausstehende Änderungen, gesperrt).
- **Dialoge:** Was über den `ShellState` angefordert wird, erscheint im Fenster der Verbindung, das nach vorn kommt; Menüs und Dialoge der Komponenten selbst bleiben im Satelliten.
- **Tastenkürzel:** im Satelliten nur die des Tabs (Filter anwenden, Neu laden, Zellbearbeitung, Schreiben mit Ctrl+S); „Tab schließen“ gibt den Tab zurück. Kein Commit, Rollback, keine Palette, kein Verbindungswechsel. (Beim Bau festgestellt: „Tab schließen“ hat keine Standardtaste, Ctrl+W wirkt nur, wenn der Nutzer sie so belegt hat.)
- **Host:** eine eigene BlazorWebView auf derselben WebView2-Umgebung wie die Fenster aus WP-112, auf demselben WPF-Dispatcher mit denselben Zustandsobjekten; die kaskadierten Werte in einer eigenen Wurzel. Prüfliste des Forks (`app-host.md`) wie in WP-112.
- **Merken:** Satelliten kommen nach einem Neustart nicht wieder. Gemerkt wird ein Platz für den nächsten Satelliten, nicht einer je Tab.

**Entschieden (Nutzer, 2026-12-10, Code-Review „Alle, wie vorgeschlagen“):**
- **Neue Tabs aus dem Satelliten** (FK-Sprung, „Als SQL öffnen“, „Verknüpft öffnen“, Tabelle aus dem Spaltenmenü) kommen in die Leiste des Fensters der Verbindung; das Fenster zeigt deren Workspace und kommt nach vorn.
- **Getrennt oder Verbindung verloren:** Der Satellit bleibt offen und zeigt den Zustand mit Hinweis und Knopf zum Verbinden; nach dem Verbinden steht der Tab wieder darin.
- **Zurückgeben, während eine Zelle bearbeitet wird,** wird abgelehnt (wie das Kürzel „Tab schließen“), mit Hinweis.

## Gebaut
1. **Zustand:** `TabSatellite`/`TabSatellites` (in `AppWork`), `WorkspaceTab.Satellite`/`InBar`, `WorkspaceTabs.Bar`/`LeftBar`, `ShellState.BarTabs`/`Shows`/`ShowInOwnWindow`/`ReturnFromSatellite`, `AppWork.Return`. Leiste, Schließen anderer, Wechseln und Rückfall des aktiven Tabs nehmen nur Tabs der Leiste; `ActivateTab`/`ShowTab` auf einen Satelliten-Tab holen dessen Fenster nach vorn. Trennen und Verbindungsverlust lassen die Satelliten warten (`IsWaiting`), nach dem Verbinden steht der Tab wieder darin (Code-Review, M2).
2. **Ansichten:** `TabContent` und `ConnectionNotReady` aus `Shell.razor` herausgezogen; Ansichten fragen `Shell.Shows(tab)` statt `ActiveTab == tab`; ein verknüpfter Tab im Satelliten liest erst, wenn der Fokus der Quelle ruht (`FollowDelay`, wie der Detailbereich). Menüeintrag „In eigenem Fenster öffnen“ im Tab-Menü, Aktion `ShortcutAction.TabInOwnWindow` ohne Standardkürzel (auch in der Palette).
3. **Seite und Host:** `SatelliteShell` (eigene Wurzel), `SatelliteActions` (Kürzel), `NoticeToast` (aus `DialogHost`), `ModalFrame` holt das Fenster der Verbindung nach vorn; App `SatelliteHostWindow`, `WindowHost` öffnet, schließt, platziert und benennt; `WindowLayout.Satellite`/`SaveSatelliteAsync`. Ablehnen bei laufender Arbeit über `WorkspaceLifecycle.ShowInOwnWindow`/`SatelliteCloseRefused`.
4. **Ziehen:** `dom.js dragTab` meldet ein Loslassen außerhalb des Fensters (`out:screenX:screenY`, `TabDrop.OutOfWindow`); das Fenster öffnet am Ablagepunkt.

- **Texte:** `ShellText.Satellite_*` (Ablehnen, Statusleiste, Zustände der Seite), `SettingsText.ActionTabInOwnWindow`/`HintTabInOwnWindow` – Englisch und Deutsch.
- **Tests:** UI `TabSatelliteTests` (Leiste, Rückgabe, Schließen, Trennen, Vorschau, Umzug der Verbindung, Ablehnen, Kürzel, Ablagepunkt); Core `WindowLayoutTests` (gemerkter Platz).

## E2E (2026-12-10, eigene Testinstanz und Container)
Mit echter Maus geprüft: Ziehen eines Tabs aus dem Fenster (öffnet am Ablagepunkt), „Zurück in die Tab-Leiste“, „Zum Fenster“. Per CDP: Abkoppeln über das Tab-Menü, Bearbeiten und Ctrl+S im Satelliten, Statusleiste mit ausstehend/geschrieben, Frage des Hauptfensters (Rollback) holt es nach vorn, während ein Satellit den Fokus hat, Umzug der Verbindung in ein neues Fenster mit offenem Satelliten, Trennen schloss ihn (so gebaut, entgegen der Entscheidung des Nutzers; im Code-Review korrigiert), Schließen über das native Fenster gibt den Tab zurück und merkt den Platz, nach dem Neustart stehen die Tabs in der Leiste. Gefunden und behoben:
- `ConnectionNotReady` (aus `Shell.razor` herausgezogen) hatte nur feste kaskadierte Werte und renderte deshalb nicht mit der Shell: „Verbinde mit …“ blieb nach dem Verbinden über dem Hauptfenster liegen. Die Verbindung ist jetzt ein Parameter.
- Nach dem Umzug der Verbindung in ein neues Fenster blieb der Satellit bei „Das Fenster der Verbindung startet“: Die Shell des neuen Fensters startet nach der Meldung des Umzugs. `ConnectionHub.ShellChanged` meldet Start und Ende einer Shell.
- „Tab schließen“ hat keine Standardtaste; Ctrl+W wirkt nur, wenn der Nutzer sie so belegt hat (Doku korrigiert).
- E2E-Werkzeug: `Invoke-RealClick.ps1 -EndInInstance` lässt das Ende eines Ziehens über einem anderen Fenster der Testinstanz zu (nie über fremden Fenstern).

Nicht im E2E: Ablehnen bei laufender Arbeit (Unit-Tests), ein verknüpfter Tab, der im Satelliten seiner Quelle folgt, und die Freischalt-Frage aus einem Satelliten (die Test-Verbindung war nicht schreibgeschützt; geprüft wurde das Nach-vorn-Holen mit der Rollback-Frage).

## Nachtrag: Code-Review (2026-12-10)
Unabhängiger Reviewer (eigener Agent), alle Befunde am Code nachgeprüft. Entscheidung des Nutzers: „Alle, wie vorgeschlagen“.
- **S1 behoben:** Ein FK-Sprung (ebenso „Als SQL öffnen“, „Jetzt öffnen“, Sprung aus dem Datensatz-Diagramm) im Satelliten nahm Workspace und aktiven Tab des Fensters der Verbindung – zeigte es eine andere Verbindung, las der neue Tab dieselbe Tabelle aus deren Datenbank. Wege ohne Workspace-Angabe nehmen jetzt den Tab des fokussierten Satelliten (`FocusedSatellite`), der neue Tab kommt in die Leiste des Fensters der Verbindung, das ihn zeigt und nach vorn kommt; die Spur über dem Grid sucht im Workspace des Tabs.
- **M1 behoben:** Explorer, Palette und Objektmenü fanden den Tab einer Tabelle im Satelliten, konnten ihn nicht aktivieren und taten nichts; jetzt kommt dessen Fenster nach vorn (`ShowOpen`).
- **M2 behoben:** Trennen schloss den Satelliten (entgegen der Entscheidung), und „Neu verbinden“ nach einem Verlust schloss ihn unter dem Mauszeiger. Er wartet jetzt mit Hinweis und Knopf zum Verbinden; der wiederhergestellte Tab wird wieder seiner.
- **M3 behoben:** „Zurück in die Tab-Leiste“, das ✕ des Fensters und das Kürzel zum Abkoppeln fragten nicht nach einer Zelleingabe – der getippte Wert ging verloren. Die Seite wird gefragt (`TabSatellite.Typing`), das native Schließen wartet auf die Antwort; abgelehnt mit Hinweis. Der Teil zum ✕ war ein Verdacht und wurde nicht vorher nachgestellt, sondern im E2E nach der Korrektur geprüft.
- **K1 behoben:** Ein Ziehen wenige Pixel über die Titelleiste öffnete einen Satelliten; jetzt erst 40 px außerhalb (`dom.js tornOff`, node-Test).
- **K2 nicht nachgestellt:** Ablagepunkt bei Monitoren mit verschiedener Skalierung (Chromium- und WPF-Koordinaten). Die Testmaschine hat einen Monitor; nichts geändert, im Backlog.
- **K3 behoben:** Nach einem Fehler der Tab-Leiste schloss `CloseAllTabs` auch Tabs in Satelliten; jetzt nur die der Leiste.
- **K4 behoben:** Zeile zu `windows.json` in `docs/architecture.md` 1.7 ergänzt.

Zweiter Durchgang (derselbe Reviewer, nur die Korrekturen): Die Befunde oben sind abgedeckt; sechs neue, alle nachgeprüft. Entscheidung des Nutzers: „9–12 beheben“.
- **#9 behoben:** SQL, das auf seine Verbindung wartet („DDL im Ziel öffnen“ des Schema-Vergleichs, Spalten hinzufügen in einer anderen Verbindung, App-Statements), folgte nach S1 dem fokussierten Satelliten – klickte der Nutzer während des Verbindens in den Satelliten einer anderen Verbindung, stand die DDL in deren Workspace. Es öffnet jetzt im angezeigten Workspace; das Fenster kommt nach vorn, wenn beim Klick ein Satellit fokussiert war (dritter Durchgang: ohne das blieb ein SQL-Tab aus dem Spaltenmenü des Satelliten unsichtbar im Hauptfenster).
- **#10 behoben:** Ein wartender Satellit (Verbindung baut auf oder ist gescheitert) zählte für kein Fenster, weil sein Workspace dann nicht geladen ist (im Test nachgestellt): Dialoge aus ihm (Verbindung bearbeiten, Passwort) öffneten unsichtbar im Fenster der Verbindung. Er zählt jetzt für das Fenster der Verbindung, auf die er wartet; Tabs öffnen aus ihm keine.
- **#11 behoben:** Der Titel eines wartenden Satelliten verlor beim Abgleich des Hosts kurz den Verbindungsnamen; Host und Seite nehmen ihn jetzt gleich (`TabSatellite.ConnectionName`).
- **#12 behoben (Verdacht, im Test nachgestellt):** Die Frage „wird getippt?“ an die Seite hatte kein Zeitlimit; eine hängende Seite hielt das Fenster für immer offen. Nach 2 s geht der Tab zurück.
- **#13 abgelehnt, im Backlog:** Ein wartender Satellit findet seinen Tab über den Index in der gespeicherten Liste und die Tabelle; verschiebt der Nutzer Tabs in den Sekunden des Trennens, kann er bei zwei Tabs derselben Tabelle den anderen nehmen (Verdacht, selten; eine sichere Lösung bräuchte einen Schlüssel je Tab im gespeicherten Zustand).
- **Dritter Durchgang:** #10–#12 abgedeckt. Neu: #9 holte auch ein SQL nicht nach vorn, das direkt im Klick aus dem Satelliten öffnet (Ziel im selben Fenster) – behoben, der Fokus wird beim Klick gemerkt; dazu Tests, dass ein wartender Satellit keine Öffnungswege umlenkt und der Test zu #12 rot wird statt zu hängen.
- **#14 abgelehnt:** Zeitreise und angenommener Agenten-Vorschlag öffnen nach einem Lesen; ist inzwischen ein Satellit desselben Workspaces fokussiert, steht der neue Tab hinter dessen Tab, und der Agenten-Tab holt das Hauptfenster nach vorn. Kein falscher Workspace, nur Platz und Fokus.

Nachtrag 2026-12-11: PR 236 wurde mit dem Stand vor dem Review gemergt (`ef8f72be`); die Korrekturen oben lagen nur lokal auf dem Branch und fehlen in 3.78.0. Sie kommen mit eigenem PR (`fix/wp-115-review`) nach; CHANGELOG unter „Fixed“ gegenüber 3.78.0.

## Vorschläge (nicht bestätigt)
- Abkoppeln und Zurückgeben werden abgelehnt, solange auf dem Workspace etwas läuft (Session belegt, Halt, Hintergrund-Lesen) oder ein Formularwert ungültig ist – wie das Verschieben einer Verbindung (WP-112), denn die Ansicht entsteht neu. Getippte Formularwerte werden vorher ausstehend.
- Statusleiste des Satelliten: Verbindung, Workspace, „gesperrt“, ausstehend/geschrieben, „Zum Fenster ‹Titel›“ (zeigt den Workspace dort) und „Zurück in die Tab-Leiste“; Meldungen des Fensters der Verbindung erscheinen auch im Satelliten.
- Titel `‹Tab› – ‹Verbindung› – FerretSharp`, der Tab zuerst, damit die Taskleiste die Satelliten unterscheidet.
- Platz: beim Ziehen am Ablagepunkt (Größe des gemerkten), sonst der gemerkte, sonst versetzt neben dem Fenster der Verbindung (60 % × 70 % seiner Größe). Gemerkt wird beim Schließen des Satelliten, nicht beim Beenden der App.
- Ablehnen bei Zellbearbeitung mit dem Hinweis „Erst die Eingabe abschließen (Enter) oder verwerfen (Esc).“ – auch für das Kürzel „Tab schließen“, das vorher still nichts tat.
- Wartender Satellit: „‹Tab› wartet auf die Verbindung ‹Name›“, beim Verbinden der Zustand von `ConnectionNotReady`; „Verbinden“ verbindet wie das Fenster, in dem die Verbindung zuletzt war, und holt es nach vorn, wenn es nach dem Passwort fragt. Ein wartender Satellit endet, wenn der Tab nicht wiederkommt (Workspace geschlossen, Tabelle weg) oder die Verbindung gelöscht wird.
- Abreißen erst 40 px außerhalb der Seite (über die Titelleiste hinaus).

## Weitere Stellen im Code
Aus dem Index übernommen: `WorkspaceLifecycle.Satellites`.
