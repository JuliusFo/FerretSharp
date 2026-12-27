# Fixes: Verbindung in zwei Fenstern bearbeiten → Release 3.85.0

Branch `fix/connection-edits-two-windows`, 2026-12-25. Siebter Teil des Nachtlaufs (Auftrag: `fix-flaky-tests.md`): Themen, die beim Tiefen-Review der Eingaben von außen (R23) daneben auffielen. Der Nutzer hatte freigestellt, weitere Themen aufzunehmen.

## Verbindungsdialog schrieb den alten Stand zurück
Der Dialog speicherte die ganze Verbindung, wie sie beim Öffnen war. Machte ein anderes Fenster sie inzwischen schreibgeschützt oder nahm die Freigabe für Agenten zurück, kam beim Speichern beides wieder, ohne dass der Dialog es zeigte (nachgestellt).
- `ConnectionEdit` vergleicht drei Stände: wie geöffnet, wie getippt, wie jetzt gespeichert. Name, Gruppe und Pfade behalten je Feld die Änderung dessen, der sie gemacht hat; haben beide dasselbe Feld geändert, gilt der Dialog. Projekt und Modelldatei zählen als ein Feld.
- **Was die Verbindung schützt und welche sie ist** (Umgebung, Adresse, Benutzer, Schema, Schreibschutz, Freigabe für Agenten, ausgeblendete Spalten) zählt als **eine** Gruppe: Hat nur einer daran etwas geändert, gilt seine ganze Gruppe. Haben es beide, wird nichts gespeichert; der Dialog zeigt den aktuellen Stand mit Hinweis und behält die übrigen Eingaben. Dasselbe gilt, wenn ein Passwort getippt ist und der andere Benutzer oder Adresse geändert hat.
- Der Dialog öffnet immer den gespeicherten Stand, nicht das Profil der offenen Session.
- Die Felder kommen per Reflexion, ein neues Feld in `ConnectionProfile` ist damit gedeckt; der Test verlangt einen Wert dafür.
- Dasselbe gilt für Vorlagen.
- Gruppe umbenennen, Verbindung verschieben und „Umgebung der App merken“ schreiben auf den Stand im Moment des Schreibens (`SetGroupAsync`, `SetAppEnvironmentAsync`).

**Umgebungen verwalten** schreibt die ganze Liste. Hat ein anderes Fenster sie inzwischen geändert (etwa den Haken „Produktion“), wird nichts gespeichert und die Liste neu gezeigt.

## Passwort im Feld „Benutzer“
`app_a/geheim`, wie SQL*Plus es nimmt, landete samt Passwort in `connections.json`. Der Dialog lehnt es ab, wie schon Vorlagen und Import. Die Prüfung steht nur im Formular: Im Validator hielte eine schon so gespeicherte Verbindung das Umbenennen ihrer ganzen Gruppe auf. `/` allein (Anmeldung des Betriebssystems) bleibt erlaubt.

## Tests
Die ersten Vorschläge der LINQ-Konsole brauchten in den Integrationstests unter Last manchmal mehr als 10 s. Die Tests geben jetzt eine eigene Grenze vor (`ModelHostRunner.CompleteTimeout`), die der App bleibt.
Zwei Tests scheiterten unter Volllast je einmal in 113 Läufen (gefunden bei der Mutations-Stichprobe von R21) und warten jetzt auf das, was sie prüfen: `The_matrix_that_waited_for_a_run_…` und `A_cancelled_read_that_only_waited_…`.

## Ohne den Nutzer entschieden – Vorschlag, nicht bestätigt
- Ändert ein anderes Fenster nur Name, Gruppe oder Pfade, oder nur einer den Schutz, sagt der Dialog nichts; beide Änderungen gelten. Alternative: immer nachfragen.
- Wurde die Verbindung inzwischen gelöscht, legt Speichern sie wieder an, wie bisher.

## E2E (2026-12-25)
Testinstanz mit zwei Fenstern: Dialog in Fenster 1 offen, in Fenster 2 dieselbe Verbindung schreibgeschützt gemacht, dann in Fenster 1 umbenannt und gespeichert. Name und Schreibschutz stehen beide in `connections.json`. `ferret/geheim` als Benutzer wurde abgelehnt.
- Nicht geprüft: Vorlagen und das Umbenennen einer Gruppe (Unit-Tests).

## Nachtrag: Code-Review (2026-12-25)
Eigener Reviewer-Agent: 4× M, 4× K, alle behoben.
- **M:** Die erste Fassung mischte jedes Feld einzeln. Zwei je für sich geschützte Stände konnten einen ungeschützten ergeben (Test und beschreibbar, Datenfreigabe ohne ausgeblendete Spalte). Jetzt zählt der Schutz als eine Gruppe.
- **M:** Änderten beide dasselbe Schutzfeld, ging der Schutz des anderen ohne Hinweis verloren. Jetzt wird nichts gespeichert.
- **M:** Mit dem Profil einer offenen Session geöffnet, zeigte der Dialog alte Einstellungen, und Speichern ließ andere stehen.
- **M:** „Umgebungen verwalten“ schrieb die Liste vom Öffnen zurück (vorher schon so).
- K: Passwort bei fremdem Benutzer; `AgentUi` ohne Freigabe; `"app"/"geheim"` als Benutzer; Testlücken.

Zweiter Durchgang, nur die Korrektur: 1× M, 3× K, alle behoben.
- **M:** „Umgebungen verwalten“ zählte die Verbindungen vom Öffnen: Eine, die ein anderes Fenster inzwischen dorthin gestellt hatte, verlor ihren Schutz, ohne genannt zu werden. Gezählt wird jetzt bei jedem Zeichnen, und der Klick prüft noch einmal.
- K: Ein getipptes Passwort bleibt nach einem Konflikt stehen, wenn die Anmeldung dieselbe ist; sonst sagt der Hinweis, dass es weg ist. Duplikat und neue Vorlage gehen vom gespeicherten Stand aus. Fehlende Tests für Passwort, Vorlagen und Umgebungen.
