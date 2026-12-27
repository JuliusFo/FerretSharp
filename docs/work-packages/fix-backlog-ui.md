# Fixes: Bekannte Fehler der Oberfläche → Release 3.85.0

Branch `fix/backlog-ui`, 2026-12-25. Zweiter Teil des Nachtlaufs (Auftrag: `fix-flaky-tests.md`): die „bekannten Fehler“ der Oberfläche aus dem Backlog nachstellen und beheben. Ein Agent prüfte jeden Eintrag zuerst nur lesend, drei Agenten behoben sie in eigenen Worktrees, jeweils mit einem Test, der vorher scheiterte.

## Behoben
- **Commit auf Prod:** Was nach dem Öffnen der Bestätigung dazukam (Tab in eigenem Fenster, Wert im Formular), wurde ungesehen committet. Jetzt fragt der Dialog neu, mit dem Fokus auf „Abbrechen“. Hielt der Commit an einem Schreibproblem oder an der Frage nach geänderten Schlüsseln, ging er danach mit allem Ausstehenden weiter; jetzt nur mit den gezeigten Zeilen, sonst ein Hinweis.
- **Auswahl im Grid:** Nach einem geschriebenen Löschen stand die nächste Zeile markiert, ein zweites Entf merkte sie zum Löschen vor. `RowBlocks.Moved` vergleicht gelesene mit gehaltenen Zeilen.
- **Markierte Zellen:** Kopieren, Ausfüllen und „In den markierten Werten“ mischten Zeilen zweier Filter oder Sortierungen (`MarkedCells.IsCurrent`).
- **Tippen:** 15 Eingabefelder verloren bei schnellem Tippen Zeichen; `TypedFieldTests` findet jedes weitere.
- **Formular:** Wurde die gezeigte Zeile gelöscht und übernahm eine andere ihren Schlüssel, zeigte es nach dem Commit still die andere (`RowChange.IsGone`).
- **Tabs:** „Zurück“ auf eine gelöschte Tabelle, die Rückfrage bei „Tabs schließen“ nach einem Fehler, Mittelklick in der überlaufenden Leiste, Tabs neuerer Art, Zielzeilen eines Skripts.
- **Kleineres:** „Trennen“ bei offener Zelleingabe, Link über den Grenzen, NUL auf der Zwischenablage, sichtbare Zeile ab gut einer Million Zeilen, markiertes Wort hinter dem Flags-Editor, zwei falsche Texte, Bedingungen einer Verknüpfung aus einer von Hand geänderten Datei.

## Ohne den Nutzer entschieden – Vorschlag, nicht bestätigt
- Haben sich Zeilen verschoben, wird die Auswahl **aufgehoben**. Alternative: dieselben Zeilen nach ihrem Schlüssel wieder markieren (Backlog).
- „Trennen“ bei offener Zelleingabe **lehnt ab** wie das ✕ in der Workspace-Leiste. Alternative: wie bisher trennen.
- Ein NUL-Zeichen wird beim Kopieren **weggelassen**, mit Hinweis. Alternative: nur den Hinweis.
- Der Empfängerfilter der Rechte schreibt einen bekannten Namen erst bei Enter oder Verlassen groß.
- Ein ungültiger Wert im Formular wird schon beim Anfordern des Commits genannt, der Dialog geht dann nicht auf.

## Nachtrag: Code-Review (2026-12-25)
Eigener Reviewer-Agent, geprüft bis `2448f77f`: kein S, 1× M, 6× K; dazu fünf ältere Punkte.
- **M:** Die neue Nachfrage vor dem Commit auf Prod griff in der App meist nicht. Der Dialog nahm den Stand zum Vergleichen aus seinem letzten Rendern, und jede Änderung in einem anderen Fenster zeichnet ihn neu. Der Test war grün, weil er das Zeichnen nicht auslöste. **Behoben:** `CommitShown` hält den Stand beim Fragen fest; ebenso beim Verlassen (`LeaveRequest.Shown`, vorher schon so). `WorkspaceEditing.CommitAsync` prüft die gezeigten Zeilen selbst, also für jeden Aufrufer.
- K, behoben: Die Auswahl oberhalb der ersten verschobenen Zeile bleibt (`MovedFrom`); eine Verknüpfung ganz ohne lesbare Bedingung endet; Löschen und „Neu verbinden“ fragen auch nach getippten Werten; `DBMS_OUTPUT` kopieren lässt NUL weg; Rückgängig während der Bestätigung führte zu einer falschen Ablehnung; ein beim Verlassen verworfener Formularwert hielt den Commit nach „Erneut versuchen“ doch auf.
- Zweiter Durchgang (bis `0c3c8866`): kein S, kein M, 5× K, behoben: „nichts mehr offen“ im Verlassen-Dialog trotz ausstehender Zeilen, das Angebot „Neu verbinden“ bleibt nach einer Ablehnung stehen, fehlende Tests, ein Text. Was beim Verlassen inzwischen **geschrieben** wurde, geht weiter ohne neue Frage mit; die Liste zeigt es (R14, 5). Diese letzten Korrekturen hat niemand unabhängig geprüft.
- Ins Backlog: markierte Zeile in einem verdrängten Block (Verdacht), „Tabs schließen“ nach einem Fehler fragt auch nach Änderungen, die nur in eigenen Fenstern stehen.

## Nicht angefasst
- Abgebrochener Block im **SQL-Ergebnis** (ADR 0075 nennt das Nachlesen als Unterschied zur Tabelle), Tasten vor dem Laden des Zelltexts, eine Grenze für kopierte Zeilen (sperrte Dinge, die heute gehen): bleiben im Backlog.

## E2E (2026-12-25)
Testinstanz mit eigener DB, Bedienung per CDP, dazu das echte `grid.js` mit AG Grid in einem Browser. Geprüft: Löschen, Ctrl+S und zweites Entf; schnelles Tippen in Explorer-Suche, Filterzeile, Formular und Empfängerfilter; „Trennen“ bei offener Zelle (der Wert zählt mit, die normale Rückfrage nennt ihn). Mit echter Windows-Eingabe: Mittelklick auf einen Tab der vollen Leiste und „Trennen“ bei offener Zelle (Hinweis, der Wert bleibt stehen).
- Nicht geprüft: Commit auf Prod mit zwei Fenstern (Unit-Tests), Zeitreise-Dialog, Tabellen über einer Million Zeilen in der App.
