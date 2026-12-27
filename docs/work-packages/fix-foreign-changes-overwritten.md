# Fixes: Fremde Änderungen, die ohne Frage überschrieben wurden → Release 3.85.0

Branch `fix/foreign-changes-overwritten`, 2026-12-26. Erster Teil des zweiten Nachtlaufs. Auftrag des Nutzers: Fehler und Reviews in vier Blöcken, jeder als eigener PR, kein Merge. Die Punkte stammen aus dem Grid-Backlog (Code-Reviews von `fix-write-path-leftovers.md` und `fix-lob-conflict-without-key.md`).

## Behoben
- **Zweites ↷ überschreibt einen fremden Wert (M, Datenverlust):** Zwei Schreibvorgänge derselben Zeile mit ↶ zurückgenommen, ein Kollege ändert, was der zweite schrieb, und committet. Das erste ↷ sperrte die Zeile und verglich nur seine eigenen Spalten. Danach gilt die Zeile als selbst geschrieben, der fremde Wert wurde zur Referenz, und das zweite ↷ überschrieb ihn ohne Frage. Jetzt vergleicht das erste Schreiben einer Zeile auch, was in ihr sonst noch aussteht (`ChangeTracker.UpdateOf`).
- **Dasselbe mit einem zurückgenommenen Löschen** (beim Beheben gefunden): Ist die Zeile geschrieben, vergleicht ihr DELETE nichts mehr. Folgt ein Löschen, vergleicht das ↷ davor die ganze Zeile.
- **Teilgraph kopieren, „Aktualisieren“:** Die Kopie vergleicht beim Sperren jetzt auch die LOBs der Zielzeile, über Vorschau und Länge aus dem Plan. Grenze: Eine Änderung gleicher Länge hinter der Vorschau (bei BLOB: gleicher Länge) bleibt unbemerkt.
- **Sperre liest einen riesigen LOB ganz:** `IWriteSession.LockAsync` bekommt die erwarteten Werte. Ein LOB kommt nur ganz, wenn ein ganzer Wert erwartet wird und die Länge stimmt. Das Vorabladen ist auf die erwartete Länge begrenzt; bei gleicher Länge bleibt es bei einem Roundtrip.
- **Neubeschriften beendet eine Eingabe:** Kommt das C#-Modell, während eine Zelle offen ist, wartet das Grid und fragt jede Sekunde nach (`UpdateColumnsAfterEditing`, `WorkspaceLifecycle.WhenNotTypingAsync`).
- **ORA-00904 nach DDL:** Ein Tab, den Änderungen oder eine Eingabe bei der alten Struktur halten, wird nicht neu gelesen, wenn der Tabelle eine seiner Spalten fehlt (`TableTab.LacksColumns`). Kam nur eine Spalte dazu, liest er wie bisher.

## Ohne den Nutzer entschieden – Vorschlag, nicht bestätigt
- Die Konfliktfrage kommt schon beim ersten ↷, auch wenn dessen eigene Spalte niemand geändert hat. „Überschreiben“ gilt dann für die ganze Zeile, also auch für das zweite. Alternative: erst beim zweiten fragen – dafür müsste sich der Tracker je Spalte merken, was beim Sperren dort stand.
- Der Tab ohne die gelöschte Spalte zeigt seine alten Zeilen, bis seine Änderungen committet, zurückgerollt oder verworfen sind.

## Nicht gebaut, bleibt im Backlog
- Nach einem gescheiterten Rollback liest das zweite nur Tabs mit eigenen Änderungen neu: praktisch nur bei verlorener Verbindung, dann liest das Neuverbinden ohnehin alles.

## Tests
- `EditingTests` (Core und Oracle), `UndoRedoTests`: Der alte Test zu zwei zurückgenommenen Schreibvorgängen hielt den Fehler fest und ist angepasst.
- `UnlockAndLobTests`, `SubgraphCopyTests` (Oracle), `SchemaRefreshTests`, `FerretGridReadTests`.

## E2E (2026-12-26)
Testinstanz mit eigener DB und verknüpftem Beispielprojekt.
- **↷:** `NAME` und danach `UMSATZ` einer Zeile geschrieben, beides mit ↶ zurückgenommen, `UMSATZ` von außen geändert und committet. Das erste ↷ fragt; „Überschreiben“, das zweite ↷ und Commit schreiben beide Werte.
- **Dabei gefunden und behoben:** Der Dialog nannte die Spalte des zweiten Schreibvorgangs „unverändert“. Er zeigt jetzt dessen Wert bzw. „wird gelöscht“ (`WriteProblemDialog.YourChange`).
- **Neubeschriften:** Eine Property im Beispielprojekt umbenannt und gebaut, während eine Zelle offen war: Der Text blieb, die Spaltenköpfe wechselten nach Esc.
- Nicht in der App geprüft: das zurückgenommene Löschen, die Kopie mit geändertem LOB und der Tab mit gelöschter Spalte (nur Tests).

## Nachtrag: Code-Review (2026-12-26)
Zusammen mit R26 geprüft, Befunde und Korrekturen: `r26-review-unreleased.md`. Zu diesem Branch gehören 3 (Neulesen umging die Sperre) und die Grenze 5 (Zeitstempel eines wiederholten eigenen Statements).
