# WP-115 Satellit-Fenster für einen Tab → Release 3.78.0

Branch `wp/115-satellite-window` (von `main` nach WP-112), 2026-12-10. ADR 0066.

## Planung
Ziel: ein einzelner Tab auf einem zweiten Monitor, z. B. ein verknüpfter Tab (WP-113) neben seiner Quelle. Entscheidungen des Nutzers vom 2026-12-09 und 2026-12-10 stehen vollständig in `docs/roadmap.md` (WP-115) und in ADR 0066; kurz:

- Die Verbindung gehört weiter genau einem Fenster (WP-112); der Satellit gehört zum Fenster seiner Verbindung und geht mit ihr um.
- Bearbeitbar wie der Tab selbst; Commit, Rollback und Sperren im Fenster der Verbindung. Getrennt: derselbe Zustand wie dort, mit Hinweis und Knopf zum Verbinden.
- Beim Start bestätigt („Ja, loslegen“): ein Tab ohne Explorer, Tab-Leiste und Dock; Einstieg über das Tab-Menü und Ziehen aus dem Fenster; Schließen gibt den Tab zurück, Schließen des Tabs schließt den Satelliten; Dialoge des `ShellState` im Fenster der Verbindung, das nach vorn kommt; nur die Kürzel des Tabs, „Tab schließen“ gibt zurück (ohne Standardtaste); ein Satellit je Tab, beliebig viele, Vorschau-Tab wird fest; nicht wiederhergestellt nach Neustart, ein gemerkter Platz.

## Gebaut
1. **Zustand:** `TabSatellite`/`TabSatellites` (in `AppWork`), `WorkspaceTab.Satellite`/`InBar`, `WorkspaceTabs.Bar`/`LeftBar`, `ShellState.BarTabs`/`Shows`/`ShowInOwnWindow`/`ReturnFromSatellite`, `AppWork.Return`. Leiste, Schließen anderer, Wechseln und Rückfall des aktiven Tabs nehmen nur Tabs der Leiste; `ActivateTab`/`ShowTab` auf einen Satelliten-Tab holen dessen Fenster nach vorn. Trennen beendet die Satelliten der Verbindung (`ClearWorkspaces`).
2. **Ansichten:** `TabContent` und `ConnectionNotReady` aus `Shell.razor` herausgezogen; Ansichten fragen `Shell.Shows(tab)` statt `ActiveTab == tab`; ein verknüpfter Tab im Satelliten liest erst, wenn der Fokus der Quelle ruht (`FollowDelay`, wie der Detailbereich). Menüeintrag „In eigenem Fenster öffnen“ im Tab-Menü, Aktion `ShortcutAction.TabInOwnWindow` ohne Standardkürzel (auch in der Palette).
3. **Seite und Host:** `SatelliteShell` (eigene Wurzel), `SatelliteActions` (Kürzel), `NoticeToast` (aus `DialogHost`), `ModalFrame` holt das Fenster der Verbindung nach vorn; App `SatelliteHostWindow`, `WindowHost` öffnet, schließt, platziert und benennt; `WindowLayout.Satellite`/`SaveSatelliteAsync`. Ablehnen bei laufender Arbeit über `WorkspaceLifecycle.ShowInOwnWindow`/`SatelliteCloseRefused`.
4. **Ziehen:** `dom.js dragTab` meldet ein Loslassen außerhalb des Fensters (`out:screenX:screenY`, `TabDrop.OutOfWindow`); das Fenster öffnet am Ablagepunkt.

- **Texte:** `ShellText.Satellite_*` (Ablehnen, Statusleiste, Zustände der Seite), `SettingsText.ActionTabInOwnWindow`/`HintTabInOwnWindow` – Englisch und Deutsch.
- **Tests:** UI `TabSatelliteTests` (Leiste, Rückgabe, Schließen, Trennen, Vorschau, Umzug der Verbindung, Ablehnen, Kürzel, Ablagepunkt); Core `WindowLayoutTests` (gemerkter Platz).

## E2E (2026-12-10, eigene Testinstanz und Container)
Mit echter Maus geprüft: Ziehen eines Tabs aus dem Fenster (öffnet am Ablagepunkt), „Zurück in die Tab-Leiste“, „Zum Fenster“. Per CDP: Abkoppeln über das Tab-Menü, Bearbeiten und Ctrl+S im Satelliten, Statusleiste mit ausstehend/geschrieben, Frage des Hauptfensters (Rollback) holt es nach vorn, während ein Satellit den Fokus hat, Umzug der Verbindung in ein neues Fenster mit offenem Satelliten, Trennen schließt ihn, Schließen über das native Fenster gibt den Tab zurück und merkt den Platz, nach dem Neustart stehen die Tabs in der Leiste. Gefunden und behoben:
- `ConnectionNotReady` (aus `Shell.razor` herausgezogen) hatte nur feste kaskadierte Werte und renderte deshalb nicht mit der Shell: „Verbinde mit …“ blieb nach dem Verbinden über dem Hauptfenster liegen. Die Verbindung ist jetzt ein Parameter.
- Nach dem Umzug der Verbindung in ein neues Fenster blieb der Satellit bei „Das Fenster der Verbindung startet“: Die Shell des neuen Fensters startet nach der Meldung des Umzugs. `ConnectionHub.ShellChanged` meldet Start und Ende einer Shell.
- „Tab schließen“ hat keine Standardtaste; Ctrl+W wirkt nur, wenn der Nutzer sie so belegt hat (Doku korrigiert).
- E2E-Werkzeug: `Invoke-RealClick.ps1 -EndInInstance` lässt das Ende eines Ziehens über einem anderen Fenster der Testinstanz zu (nie über fremden Fenstern).

Nicht im E2E: Ablehnen bei laufender Arbeit (Unit-Tests), ein verknüpfter Tab, der im Satelliten seiner Quelle folgt, und die Freischalt-Frage aus einem Satelliten (die Test-Verbindung war nicht schreibgeschützt; geprüft wurde das Nach-vorn-Holen mit der Rollback-Frage).

## Vorschläge (nicht bestätigt)
- Abkoppeln und Zurückgeben werden abgelehnt, solange auf dem Workspace etwas läuft (Session belegt, Halt, Hintergrund-Lesen) oder ein Formularwert ungültig ist – wie das Verschieben einer Verbindung (WP-112), denn die Ansicht entsteht neu. Getippte Formularwerte werden vorher ausstehend.
- Statusleiste des Satelliten: Verbindung, Workspace, „gesperrt“, ausstehend/geschrieben, „Zum Fenster ‹Titel›“ (zeigt den Workspace dort) und „Zurück in die Tab-Leiste“; Meldungen des Fensters der Verbindung erscheinen auch im Satelliten.
- Titel `‹Tab› – ‹Verbindung› – FerretSharp`, der Tab zuerst, damit die Taskleiste die Satelliten unterscheidet.
- Platz: beim Ziehen am Ablagepunkt (Größe des gemerkten), sonst der gemerkte, sonst versetzt neben dem Fenster der Verbindung (60 % × 70 % seiner Größe). Gemerkt wird beim Schließen des Satelliten, nicht beim Beenden der App.
- „Tab schließen“ bei laufender Zellbearbeitung tut nichts (der getippte Wert ginge sonst verloren).
