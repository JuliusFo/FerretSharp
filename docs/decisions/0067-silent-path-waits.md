# ADR 0067: Warten auf einer stillen Strecke – Explorer-Session ersetzen, sonst „Session trennen“ anbieten

- Status: akzeptiert (Einzelheiten unter „Vorschlag“ nicht bestätigt)
- Datum: 2026-12-14
- Paket: WP-101 (`docs/work-packages/wp-101-silent-vpn-cancel.md`), baut auf ADR 0041 (Breaks in-band) und R11 (Commit/Rollback abseits des Aufrufers) auf

## Kontext

Über das Kunden-VPN wird eine Verbindung ab und zu still: nichts kommt mehr an, TCP gibt erst nach Minuten auf. Ein Abbruch ist in ODP.NET ein Break über dieselbe Verbindung, den die stille Strecke schluckt (für `CommandTimeout` angenommen, nicht gemessen – die Grenze läuft deshalb in der App); der Aufruf kehrt erst zurück, wenn die Session geschlossen wird (`SessionGate` lässt nur dann los). SQL-Editor, LINQ-Konsole, Schreiben und Commit boten schon „Session trennen“ (`RunProgress`, `WorkspaceEditing.IsStuck`). Es fehlten: die Dictionary-Abfragen des Explorers (ohne Grenze, ohne Ausweg), das Lesen im Hintergrund auf der Session eines Workspaces (Agenten-Vorschlag, Export, Zeitreise-Zurücksetzen – „Abbrechen“ ohne Wirkung) und ein Abbruch des Treibers beim Verbinden, der als „getrennt“ erschien.

## Entscheidung

### Entschieden (Nutzer, 2026-12-14, „Ja, wie empfohlen“ auf den Plan)

- **Die Explorer-Session wird ohne Rückfrage ersetzt,** wenn ein Aufruf über seine Grenze läuft und den Abbruch nicht beantwortet; der Aufruf läuft einmal auf der neuen Session. Sie hält keine Transaktion, es geht nichts verloren.
- **Ein hängender Commit macht die Grid-Änderungen beim Trennen weiter wieder ausstehend** (wie bisher) – abweichend vom Vorschlag in der Roadmap. Der Text sagt, dass offen ist, ob der Commit ankam.
- Der Verlust einer Neben-Session (aus dem Review von WP-109) gehört nicht in dieses Paket.

### Vorschlag (nicht bestätigt) – so gebaut

- **Zeiten fest im Code** (`SessionWaits`, keine Einstellung): `CancelGrace` 5 s nach einem Abbruch, `StuckAfter` 5 s für Schreiben/Commit, `ExplorerCallLimit` 60 s je Dictionary-Aufruf. Die Grenzen brechen nur dort selbst ab, wo nichts verloren geht (Explorer); sonst bieten sie „Session trennen“ an.
- **`ExplorerSession`** hält die Session des Explorers und gibt `ISchemaReader` weiter: Jeder Dictionary-Aufruf läuft mit Grenze, danach Abbruch; antwortet die Session in `CancelGrace` nicht, wird sie aufgegeben (geschlossen im Hintergrund) und der Aufruf läuft einmal auf einer neuen (`OwnSession.OpenAsync`), weitere wartende Aufrufe ebenso. Hängt auch die neue oder öffnet keine, gilt die Verbindung als verloren (Banner wie bisher). Volltextsuche im Quelltext, Snapshot und Explain laufen ohne Grenze (sie sind abbrechbar und dürfen lange dauern), werden nach einem unbeantworteten Abbruch aber ebenso ersetzt. Das Aufgeben steht im Log (`ConnectActivityLog`).
- **Lesen im Hintergrund** (`BackgroundReads`): Ein abgebrochenes Lesen auf der Session eines Workspaces zeigt nach `CancelGrace` „Session trennen …“ in der Statusleiste (mit Rückfrage). Die Grenze des Agenten-Vorschlags bricht das Lesen wie der Knopf ab. Hängt das Zurücksetzen einer Zeitreise, gibt „Session trennen“ die Lese-Session und (nach Rückfrage) die Workspace-Session auf.
- **Ein Text für den Verlust** (`SessionLoss`): Laufanzeige, Statusleiste und Schließen-Dialog nennen dieselben Folgen (Zahl der Änderungen, Statements weg, Grid-Änderungen wieder ausstehend, sonst „es geht nichts verloren“); ein hängender Commit ergänzt den Hinweis, ein hängender Rollback wird ohne Rückfrage getrennt (er verwirft dasselbe).
- **Verbinden:** Eine `OperationCanceledException`, die niemand ausgelöst hat, ist ein Fehler mit Text („ohne Antwort der Datenbank … VPN“), nicht „getrennt“.

## Folgen

- Ein neuer Weg, der über die Explorer-Session liest, geht über `ActiveConnection.Schema` und bekommt Grenze und Ersatz mit; wer die Session selbst braucht, nimmt `ExplorerSession.Current` und muss mit einem Wechsel rechnen.
- Ein neues Lesen im Hintergrund auf einer Workspace-Session meldet sich bei `BackgroundReads` mit `workspaceId` an – dann bietet die Statusleiste den Ausweg von selbst.
- Ob ein Commit ankam, bleibt nach dem Trennen offen; die App prüft es nicht selbst.
