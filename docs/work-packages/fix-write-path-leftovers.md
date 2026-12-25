# Fixes: Zwei Reste aus R24

Branch `fix/write-path-leftovers`, 2026-12-25. Auftrag des Nutzers: den Grid-Backlog in Gruppen gliedern und danach die beiden Einträge beheben, bei denen Daten verloren gehen. Beide stammen aus dem Tiefen-Review des Schreibwegs (`r24-review-write-path.md`).

## Behoben
- **LOB-Text über einer fremden Änderung:** Öffnet man eine Zelle mit ausstehendem LOB-Text erneut, zeigt der Editor den ausstehenden Text, liest aber den heutigen Wert der Datenbank. `RowChange.SetLoaded` nahm ihn als Referenz des Konflikts, und was ein Kollege dazwischen geschrieben hatte, wurde ohne Frage überschrieben. Jetzt behält die Spalte den Wert, auf dem sie zuerst bearbeitet wurde (`_editedOn`, wie `SeeAgain` nach F5). Ist der gelesene Wert derselbe, ersetzt er wie bisher die Vorschau aus dem Grid.
- **Eingabe beim Neuaufbau eines Tabs (A16, zweite Hälfte):** DDL oder ein Neulesen des Schemas baute einen Tab mit geänderter Struktur neu auf, während darin getippt wurde. `RebuildChangedTabsAsync` fragt jetzt die Seite des Tabs und `HasTypedValues`; der Tab merkt sich `StructureStale` und `StructureHeld` und fragt jede Sekunde nach (`RebuildAfterTypingAsync`), weil Esc nichts meldet. Wird aus der Eingabe eine ausstehende Änderung, hält sie die alte Struktur wie jede andere bis Commit oder Rollback.
- Über den Eintrag hinaus: Dasselbe galt im Fenster der Verbindung (das Schema wird auch im Hintergrund gelesen), im Formular und im LOB-Editor.

## Ohne den Nutzer entschieden – Vorschlag, nicht bestätigt
- Der Tab **wartet** und sagt es im selben Hinweis wie bei nicht committeten Änderungen. Alternative wie in den anderen Fällen: DDL ablehnen – das ginge aber nicht, wenn die Änderung von außen kommt.
- Der LOB-Editor sagt beim Öffnen nicht, dass sich der Wert in der Datenbank geändert hat; die Frage kommt beim Schreiben.

## Nicht geprüft
- Kein E2E in der App, nur Tests; ohne die Fixes scheitern sie. Kein unabhängiges Code-Review.
