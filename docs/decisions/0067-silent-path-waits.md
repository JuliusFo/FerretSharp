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

- **Zeiten fest im Code** (`SessionWaits`, keine Einstellung): `CancelGrace` 5 s nach einem Abbruch, `StuckAfter` 5 s für Schreiben/Commit, `ExplorerCallLimit` 60 s je Dictionary-Aufruf (erst nach dem Verbinden – das Verbinden hat sein eigenes „Abbrechen“, ein großes Schema darf dort langsam antworten). Die Grenzen brechen nur dort selbst ab, wo nichts verloren geht (Explorer); sonst bieten sie „Session trennen“ an.
- **`ExplorerSession`** hält die Session des Explorers und gibt `ISchemaReader` weiter: Jeder Dictionary-Aufruf läuft mit Grenze, danach Abbruch; antwortet die Session in `CancelGrace` nicht, wird sie aufgegeben (geschlossen im Hintergrund) und der Aufruf läuft einmal auf einer neuen (`OwnSession.OpenAsync`), weitere wartende Aufrufe ebenso – auch einer, dessen Warten hinter dem hängenden schon an der eigenen Grenze endete (er wartet bis zu `CancelGrace` auf das Aufgeben). Hängt auch die neue, meldet der Aufruf, die Datenbank habe nicht geantwortet. Öffnet keine neue – Netzfehler oder alle Versuche abgelaufen –, gilt die Verbindung als verloren (Banner wie bisher); antwortet die Datenbank mit einem Fehler, ist das ein Fehler, kein Verlust. Eine abgelehnte Anmeldung (jede Antwort außer Netz und vorübergehenden Grenzen, R37) gilt für Konto und Passwort, bis der Nutzer verbindet oder das Passwort neu eingibt, ohne weiteren Anmeldeversuch; eine vorübergehende Grenze (zu viele Sessions) versucht der nächste Aufruf neu. Trennen wartet nicht auf ein laufendes Öffnen, laufende Aufrufe enden als abgebrochen. Volltextsuche im Quelltext, Snapshot und Explain laufen ohne Grenze (sie sind abbrechbar und dürfen lange dauern), werden nach einem unbeantworteten Abbruch aber ebenso ersetzt. Das Aufgeben steht im Log (`ConnectActivityLog`).
- **Lesen im Hintergrund** (`BackgroundReads`): Ein abgebrochenes Lesen auf der Session eines Workspaces zeigt nach `CancelGrace` „Session trennen …“ in der Statusleiste (mit Rückfrage). Liest es für einen Zeitreise- oder beobachteten Tab, gibt der Knopf ohne Rückfrage die Lese- bzw. Watch-Session auf (`TabData.ResetOf`), nicht die des Workspaces. Die Grenze des Agenten-Vorschlags bricht das Lesen wie der Knopf ab. Hängt das Zurücksetzen einer Zeitreise, gibt „Session trennen“ zuerst die Lese-Session auf und fragt nur, wenn es danach in `CancelGrace` nicht endet, nach der Workspace-Session.
- **Ein Text für den Verlust** (`SessionLoss`): Laufanzeige, Statusleiste und Schließen-Dialog nennen dieselben Folgen (Zahl der Änderungen, Statements weg, Grid-Änderungen wieder ausstehend, sonst „es geht nichts verloren“); ein hängender Commit ergänzt den Hinweis, ein hängender Rollback wird ohne Rückfrage getrennt, und die App verwirft danach, was er verworfen hätte (geschriebene und ausstehende Änderungen) – der Rollback selbst endet auf der geschlossenen Session still als abgebrochen.
- **Verbinden:** Eine `OperationCanceledException`, die niemand ausgelöst hat, ist ein Fehler mit Text („ohne Antwort der Datenbank … VPN“), nicht „getrennt“.

### Nachtrag R37 (2026-12-29, Vorschlag, nicht bestätigt)

- **Auch ein Ping gibt auf:** Beantwortet er seinen Abbruch in `CancelGrace` nicht, wird die Session aufgegeben wie unter einem Aufruf, und die nächste geht gleich auf – ohne dass jemand klickt. Öffnet keine und antwortet auch kein Workspace mehr, meldet der Keep-alive den Verlust. Leben die Workspaces (Listener weg), versucht es die nächste Runde wieder; nach einem gemeldeten Verlust oder einer abgelehnten Anmeldung niemand. Ersetzen mehrere Verbindungen eines Kontos ihre Session zugleich, geht eine vor (`ConnectionManager.LogInInTurnAsync`; Entscheidung des Nutzers, 2027-01-02).

## Folgen

- Ein neuer Weg, der über die Explorer-Session liest, geht über `ActiveConnection.Schema` und bekommt Grenze und Ersatz mit; wer die Session selbst braucht, nimmt `ExplorerSession.Current` und muss mit einem Wechsel rechnen.
- Ein neues Lesen im Hintergrund auf einer Workspace-Session meldet sich bei `BackgroundReads` mit `workspaceId` an – dann bietet die Statusleiste den Ausweg von selbst; liest es für einen Tab, gibt es dazu `TabData.ResetOf` mit.
- Ob ein Commit ankam, bleibt nach dem Trennen offen; die App prüft es nicht selbst.

## Nachtrag (R13, 2026-12-22)

Aus dem Tiefen-Review 3.83.0 (A4–A6, A8), mit den Entscheidungen des Nutzers dort:

- Die Lese-Session (Zeitreise, Daten-Diff, Beobachten) gibt sich wie die Explorer-Session selbst auf, wenn ein abgebrochenes Lesen in `CancelGrace` nicht endet. „Session trennen“ erschien dort nie, weil der Aufrufer sofort losgelassen wird.
- Auf der Session eines Workspaces zählt jeder abgebrochene Aufruf, den die Datenbank nicht beantwortet, als Hänger (`CancelUnansweredSince`), auch Sperren und Freischalten nach `StuckAfter`. Statusleiste und Laufanzeige bieten dann „Session trennen …“ an.
- Kurzlebige Sessions schließen beim Abbruch sofort im Hintergrund (`OwnSession.UseAsync`). Das Sperren direkt nach dem Login hat eine Grenze: `SessionWaits.LockLimit`, 15 s (Vorschlag, nicht bestätigt).
- Der Keep-alive prüft alle Verbindungen nebeneinander.
