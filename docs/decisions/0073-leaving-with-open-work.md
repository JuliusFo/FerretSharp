# ADR 0073: Verlassen mit offener Arbeit – eine Prüfung, eine Antwort, auch gegenüber Windows

- Status: akzeptiert (Einzelheiten unter „Vorschlag“ nicht bestätigt)
- Datum: 2026-12-22
- Paket: R14 (`docs/work-packages/r14-review-connection-windows.md`), aus dem Tiefen-Review `docs/reviews/review-3.83.0-connection-windows.md`

## Kontext

Verlassen heißt: Verbindung trennen, Workspace oder Fenster schließen, löschen, neu verbinden, beenden. Was dabei verloren ginge, sagten fünf Stellen, jede anders: Beenden kannte weder Tabellen-Entwürfe noch getippte Werte noch die Arbeit einer verlorenen Verbindung, keine zählte laufendes DDL. Die Antwort galt für den Stand der Frage, obwohl diese nur ihr eigenes Fenster sperrt (ADR 0065), und „Abbrechen“ während eines hängenden Commits hielt nichts auf. Windows fragte die App beim Abmelden gar nicht: WPF schließt nach `SessionEnding` jedes Fenster und übergeht das „Nein“ im `Closing` (gemessen).

## Entscheidung

### Entschieden (Nutzer, 2026-12-22, „Vorschläge übernehmen“)

- **Windows meldet ab, fährt herunter oder startet neu:** Mit offener Arbeit lehnt FerretSharp ab und fragt wie beim Schließen; Windows nennt es als Grund. Endet die Sitzung trotzdem, sagt der nächste Start, was verloren ging.
- **Die Frage vor dem Neuladen nach einem Absturz entfällt.** Die Änderungen liegen seit ADR 0065 nicht mehr in der Seite. Ersetzt „erst einmal unverändert“ vom 2026-12-10.
- **Der Verlassen-Dialog nennt immer die Verbindung,** bei Prod mit Kennzeichen, Liste der Schreibvorgänge und rotem Knopf wie die Bestätigung des Commits.
- **Ohne Seite und ohne Antwort der Datenbank** bietet die native Frage nach 15 s an, die Sessions aufzugeben und zu beenden.
- Beenden fragt auch nach der Arbeit einer verlorenen Verbindung, nach Entwürfen und getippten Werten und wartet auf laufendes DDL.

### Vorschlag (nicht bestätigt) – so gebaut

- **`LostWork` ist die eine Quelle.** Es trennt, was sich noch committen lässt (`IsUnfinished`: Änderungen, offene Transaktion, laufende Arbeit → Verlassen-Dialog), von dem, was niemand mehr schreiben kann (`Of`: Arbeit einer verlorenen Verbindung, Entwürfe, getippte Werte → „Änderungen verwerfen?“). Beides kann nacheinander kommen.
- **Jede Antwort geht noch einmal durch die Prüfung** (`WorkspaceLifecycle.GuardAsync(Leaving)`), bis nichts mehr offen ist. Was der Nutzer verworfen hat, wird nicht noch einmal gefragt, weitere Änderungen und weitere Tabs schon (`LostWorkItem.Covers`); ein Entwurf, der danach nur wächst, gilt als derselbe. Eine Antwort gilt für das, was der Dialog zeigte: Kam in einem Workspace etwas dazu, wird es weder committet noch verworfen, die Frage kommt noch einmal und sagt es (`EditSummary.IsCoveredBy`). „Weiter“ committet nie. Beenden sieht nach jeder Antwort auch wieder nach Exporten, einem Rollout und einer offenen Zelle.
- **Nur die laufende Frage führt weiter:** Nach jedem Commit oder Rollback prüft `LeaveAsync`, ob seine Frage noch steht und der Workspace noch gemeint ist (`LeaveRequest.StillMeant`).
- **Der Host entscheidet nichts selbst:** `ExitGuard.Decide` sagt schließen, fragen oder nativ fragen; das Hauptfenster fragt auch ohne offene Arbeit erst die Shell, denn nur die Seiten wissen von einer offenen Zelle (Grenze 2 s). `CrashedPages` und `NativeExit` tragen, was nach einem Absturz gilt.
- **„Ohne Commit schließen“** (native Frage) ruft kein Rollback über die Leitung: Schließen rollt zurück.
- **`unfinished-exit.json`** hält für ein erzwungenes Ende Namen und Zahlen, keine Werte. Die Datei entsteht beim Ablehnen und verschwindet, wenn die Sitzung weitergeht oder die App geordnet endet.

## Verworfen

- **Nur ein Hinweis beim nächsten Start** statt abzulehnen: Die Arbeit wäre dann schon weg.
- **Alle Fenster während der Frage sperren:** Das zweite Fenster ist zum Weiterarbeiten da, und ein Commit kann Minuten hängen.

## Folgen

- Ein neuer Weg, der Workspaces verlässt, geht über `GuardAsync`; eine neue Art von Arbeit kommt in `LostWork`, nirgends sonst.
- Ein Neustart durch Windows Update wartet auf den Nutzer oder wird erzwungen.
- Nicht abgedeckt: Beim Ende der Windows-Sitzung ohne andere offene Arbeit geht ein Wert verloren, der gerade in einer Zelle getippt wird – die Antwort der Seite käme zu spät.
