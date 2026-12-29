# R37 Fehler und Tests nach dem Tiefen-Review der Sessions → Release (offen)
Die Befunde des Tiefen-Reviews (`docs/reviews/review-3.86.0-connection-sessions.md`), 2026-12-29, Branch `wp/r37-review-connection-sessions`, im Auto-Modus: Was Geschmackssache war, steht unten als Vorschlag, drei Punkte blieben offen.

## Was gebaut wurde
- **Pings (A2, A14):** `ExplorerSession.PingIfIdleAsync` gibt eine Session auf, deren Ping den Abbruch nicht beantwortet, und öffnet gleich die nächste. Öffnet keine, ist das der Verlust. Damit bleibt eine aufgegebene Explorer-Session nie länger als eine Runde des Keep-alive ohne Ersatz; ist er aus, fragt die Schema-Prüfung nach einer Frage ohne Antwort selbst (`ActiveConnection.FindLossAsync`). `ReadSession` gibt nur auf, die nächste öffnet das nächste Lesen.
- **`SessionGate` startet die Arbeit auf dem Pool (A4):** eine Stelle statt dreier `Task.Run`; jeder Aufruf an ODP.NET läuft durch das Gate.
- **Abbruch vermerkt der ganze Aufruf, nicht das Kommando (A3):** `OracleSession.ExclusiveAsync`, sobald er das Gate hat. Vorher blieb der Rollback des alten Snapshots unsichtbar.
- **Speichern neben dem Schließen (A5):** `WorkspaceManager.SaveWait` (3 s) gilt für Verbinden, Trennen, Workspace schließen und Beenden. Was bis dahin nicht auf der Platte ist, zählt wie bisher als ungespeichert.
- **Abgelehnte Anmeldung (A7, A8):** Jede Antwort auf den Login zählt, außer Netz und vorübergehenden Grenzen (`ConnectionManager.PassingLimits`). Gemerkt wird sie am einzelnen Versuch (`OwnSession.LogInAsync`), auch wenn niemand mehr wartet – und nur, wenn das Passwort noch dasselbe ist.
- **Datenqualität (A1, A6, A16, A18):** Ein Lauf endet, wenn keine Session aufgeht (`QualityService.Stopped`, am Kopf der Seite) oder die Verbindung verloren ist, auch mitten im Schritt. Minutenlange Scans (`QuerySpec.LongScan`) laufen nach ORA-01555 nicht noch einmal.
- **Serverlast (A12, A13):** Pausiert pingt sie ihre Session. Zeigen, Verlassen und Minimieren laufen der Reihe nach auf dem Pool.

## Geprüft
- **Gegenprobe:** jeden Fix einzeln zurückgenommen und die Brüche mit Testlücke wiederholt, 55 Fälle. Jeder wird jetzt gefangen, bis auf einen: dass ein Profil zwischen der Prüfung und dem Öffnen geändert wird (`SinceLastVisitService.ReadAsync`, die zweite Prüfung) – ein Fenster von Mikrosekunden.
- **Gemessen (Oracle 23.26):** A3 hinter einem Proxy, der verstummt: ohne den Fix ist der Rollback eines gesperrten Workspaces nicht als hängend zu sehen, mit ihm sofort.
- **An der laufenden App (eigene Instanz, eigener Container):** Ohne freie Session endet die Datenqualität sofort mit Meldung, die Zahlen davor bleiben, der nächste Lauf geht. Mit eingefrorenem Container (`docker pause`) kam das Banner nach 221 s ohne einen Klick: Ping, Aufgeben, fünf Versuche.
- **Nicht mit echter Maus geprüft:** Windows nahm keine Eingabe an (Bildschirm gesperrt), bedient per CDP.
- **Nur im Test:** Trennen mit einem Datenordner, der nicht antwortet; Beenden mit der Serverlast in einem zweiten Fenster; die Pause der Serverlast über Stunden.

## Abweichungen vom Review
- **A4:** nur im Gate, nicht zusätzlich an den drei Stellen.
- **A7:** Die Serverlast behält ihre strengere Regel: Sie hält auch bei ORA-02391 an, bis der Nutzer sie anstößt.
- **A14:** Statt der Workspace-Sessions wird die Explorer-Session ersetzt und gefragt; so braucht es keinen zweiten Weg.

## Ohne den Nutzer entschieden – Vorschlag, nicht bestätigt
- **A7:** welche Codes vorübergehen: ORA-00018, 00020, 00257, 02391, 04031. Alternative: eine Liste der Ablehnungen wie bisher, nur länger.
- **A1:** Der Lauf endet beim ersten gescheiterten Öffnen, auch wenn der Explorer noch antwortet. Alternative: einen zweiten Versuch je Lauf.
- **A5:** 3 s wie beim Verlassen. Alternative: länger, dann hängt das Trennen entsprechend länger.
- **A12:** pingen statt schließen, damit die Details eines Statements in der Pause gehen.

## Offen (siehe Review)
A9 Gedächtnis je Konto · A15 Ruhezustand in der Frist des automatischen Neuverbindens · TCP-Keepalive aus A6. Einträge in `docs/backlog/connections.md`.
