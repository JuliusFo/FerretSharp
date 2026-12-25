# Fixes: Verbindung in zwei Fenstern bearbeiten

Branch `fix/connection-edits-two-windows`, 2026-12-25. Siebter Teil des Nachtlaufs (Auftrag: `fix-flaky-tests.md`): Themen, die beim Tiefen-Review der Eingaben von außen (R23) daneben auffielen. Der Nutzer hatte freigestellt, weitere Themen aufzunehmen.

## Verbindungsdialog schrieb den alten Stand zurück
Der Dialog speicherte die ganze Verbindung, wie sie beim Öffnen war. Machte ein anderes Fenster sie inzwischen schreibgeschützt oder nahm die Freigabe für Agenten zurück, kam beim Speichern beides wieder, ohne dass der Dialog es zeigte (nachgestellt).
- `ConnectionEdit` vergleicht drei Stände je Feld: wie geöffnet, wie getippt, wie jetzt gespeichert. Ein Feld, das nur der andere geändert hat, behält dessen Wert; haben beide es geändert, gilt der Dialog. Projekt und Modelldatei zählen als ein Feld.
- Die Felder kommen per Reflexion, ein neues Feld in `ConnectionProfile` ist damit gedeckt; der Test verlangt einen Wert dafür.
- Dasselbe gilt für Vorlagen.
- Gruppe umbenennen, Verbindung verschieben und „Umgebung der App merken“ schreiben auf den Stand im Moment des Schreibens (`SetGroupAsync`, `SetAppEnvironmentAsync`).

## Passwort im Feld „Benutzer“
`app_a/geheim`, wie SQL*Plus es nimmt, landete samt Passwort in `connections.json`. Der Dialog lehnt es ab, wie schon Vorlagen und Import. Die Prüfung steht nur im Formular: Im Validator hielte eine schon so gespeicherte Verbindung das Umbenennen ihrer ganzen Gruppe auf. `/` allein (Anmeldung des Betriebssystems) bleibt erlaubt.

## Tests
Die ersten Vorschläge der LINQ-Konsole brauchten in den Integrationstests unter Last manchmal mehr als 10 s. Die Tests geben jetzt eine eigene Grenze vor (`ModelHostRunner.CompleteTimeout`), die der App bleibt.
Zwei Tests scheiterten unter Volllast je einmal in 113 Läufen (gefunden bei der Mutations-Stichprobe von R21) und warten jetzt auf das, was sie prüfen: `The_matrix_that_waited_for_a_run_…` und `A_cancelled_read_that_only_waited_…`.

## Ohne den Nutzer entschieden – Vorschlag, nicht bestätigt
- Kein Hinweis, wenn der andere etwas geändert hat; beide Änderungen gelten. Alternative: nicht speichern und die Verbindung neu zeigen, wie der Import es tut.
- Wurde die Verbindung inzwischen gelöscht, legt Speichern sie wieder an, wie bisher.

## E2E (2026-12-25)
Testinstanz mit zwei Fenstern: Dialog in Fenster 1 offen, in Fenster 2 dieselbe Verbindung schreibgeschützt gemacht, dann in Fenster 1 umbenannt und gespeichert. Name und Schreibschutz stehen beide in `connections.json`. `ferret/geheim` als Benutzer wurde abgelehnt.
- Nicht geprüft: Vorlagen und das Umbenennen einer Gruppe (Unit-Tests).
