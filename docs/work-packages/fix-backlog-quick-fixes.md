# Fix: Fokus nach dem Zeilenvergleich, SQL-Lauf nach gescheitertem Aufblinken, flackernde UI-Tests → Release 3.82.0

Auftrag des Nutzers (2026-12-17): die kleinen Probleme aus `docs/backlog.md` angehen – die zwei Fehler mit klarer Abhilfe und die drei flackernden UI-Tests. Branch `fix/backlog-quick-fixes`, PR #264.

## Fehler
- **Fokus nach dem Zeilenvergleich** (E2E R12): Esc oder ✕ setzten nur den Vergleich zurück, der Fokus fiel auf die Seite. `GridFormActions.CloseComparisonAsync` fokussiert die Zelle, die das Grid vorher hatte (ohne eine die erste verglichene Zeile), `keepFocus: false`, die Markierung bleibt – Tabelle und Ergebnis.
- **SQL-Editor hängt auf „läuft“** (Code-Review WP-100): `FlashAsync` steht jetzt im `try` von `SqlView.ExecuteAsync`. In der App war der Fehler kaum zu sehen – die Ausnahme erreichte die ErrorBoundary des Tabs, „Neu laden“ baute eine neue Ansicht –, deshalb kein CHANGELOG-Eintrag.

## Flackernde Tests
- **`LinkedTabTests` (`linked.Link` null):** nicht der `ShellController`, wie im Backlog vermutet. Verbinden startet das Laden des C#-Modells per `Task.Run`; ohne Projekt setzt es die Modell-Beziehungen auf `[]` – unter Last erst nach dem `SetForeignKeys(ClrModel, …)` des Tests. `TestApp.SettleModelAsync` löst dieses Laden ab und wartet ein eigenes ab; auch in `DetailPaneTests` und `DetailPaneViewTests`. Nachgestellt mit Verzögerung im Laden und Pause zwischen Setzen und `ConfirmLinks`.
- **`TableDesignerTests` (`UnknownEventHandlerIdException`):** Der Designer rendert nach dem Erscheinen dreimal aus Lesevorgängen im Hintergrund. `ComponentTest.FireAsync` findet und löst in einem Schritt auf dem Dispatcher aus. Nicht nachstellbar: bUnit frischt gefundene Elemente auf, das Fenster liegt zwischen Lesen der Handler-ID und Zustellen.
- **`DetailPaneViewTests.One_reload_of_several_tabs_reads_the_pane_once`:** F5 des Hosts als Marker statt fester 100 ms.

## E2E
Fokus nach dem Vergleich in Tabelle und SQL-Ergebnis: Esc (CDP) und ✕ (echter Klick), „Schließen“ und Klick auf den Hintergrund (CDP-Maus – Windows holte die Testinstanz im zweiten Lauf nicht nach vorn); danach ↓ im Grid wirksam.

## Nachtrag: Code-Review (2026-12-17)
Nutzer: „Alle“ (alle drei Befunde beheben).
- K1 behoben: Der Fake in `GridFormActionsTests` hält `keepFocus` fest, Formular- und Vergleichstests prüfen es (Gegenprobe: mit `keepFocus: true` scheitern beide Fälle).
- K2 behoben: `The_head_offers_relationships_that_come_after_the_schema` hatte schon ein eigenes `LoadAsync`; nur noch `SettleModelAsync`.
- K3 erledigt ohne Code-Änderung: „Schließen“ und Klick auf den Hintergrund in Tabelle und Ergebnis nachgeprüft (siehe E2E).
- Zweiter Durchgang des Reviewers über die Fix-Commits: keine neuen Befunde.
- Keine neue Regel: K1 und K2 waren Ausrutscher im Test, keine Falle des Bereichs.
