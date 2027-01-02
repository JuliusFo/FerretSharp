# R37 Fehler und Tests nach dem Tiefen-Review der Sessions → Release (offen)
Die Befunde des Tiefen-Reviews (`docs/reviews/review-3.86.0-connection-sessions.md`), 2026-12-29, Branch `wp/r37-review-connection-sessions`, im Auto-Modus: Was Geschmackssache war, steht unten als Vorschlag, drei Punkte blieben offen.

## Was gebaut wurde
- **Pings (A2, A14):** `ExplorerSession.PingIfIdleAsync` gibt eine Session auf, deren Ping den Abbruch nicht beantwortet, und öffnet gleich die nächste. Öffnet keine, ist das der Verlust. Damit bleibt eine aufgegebene Explorer-Session nie länger als eine Runde des Keep-alive ohne Ersatz; ist er aus, fragt die Schema-Prüfung nach einer Frage ohne Antwort selbst (`ActiveConnection.FindLossAsync`). `ReadSession` gibt nur auf, die nächste öffnet das nächste Lesen.
- **`SessionGate` startet die Arbeit auf dem Pool (A4):** eine Stelle statt dreier `Task.Run`; jeder Aufruf an ODP.NET läuft durch das Gate.
- **Abbruch vermerkt der ganze Aufruf, nicht das Kommando (A3):** `OracleSession.ExclusiveAsync`, sobald er das Gate hat. Vorher blieb der Rollback des alten Snapshots unsichtbar.
- **Speichern neben dem Schließen (A5):** `WorkspaceManager.SaveWait` (3 s) gilt für Verbinden, Trennen, Workspace schließen und Beenden. Was bis dahin nicht auf der Platte ist, zählt wie bisher als ungespeichert.
- **Abgelehnte Anmeldung (A7, A8):** Jede Antwort auf den Login zählt, außer Netz und vorübergehenden Grenzen (`ConnectionManager.PassingErrors`). Gemerkt wird sie am einzelnen Versuch (`OwnSession.LogInAsync`), auch wenn niemand mehr wartet – und nur, wenn das Passwort noch dasselbe ist.
- **Datenqualität (A1, A6, A16, A18):** Ein Lauf endet, wenn keine Session aufgeht (`QualityService.Stopped`, am Kopf der Seite) oder die Verbindung verloren ist, auch mitten im Schritt. Minutenlange Scans (`QuerySpec.LongScan`) laufen nach ORA-01555 nicht noch einmal.
- **Serverlast (A12, A13):** Pausiert pingt sie ihre Session. Zeigen, Verlassen und Minimieren laufen der Reihe nach auf dem Pool.

## Geprüft
- **Gegenprobe:** jeden Fix einzeln zurückgenommen und die Brüche mit Testlücke wiederholt, 55 Fälle. Jeder wird jetzt gefangen, bis auf einen: dass ein Profil zwischen der Prüfung und dem Öffnen geändert wird (`SinceLastVisitService.ReadAsync`, die zweite Prüfung) – ein Fenster von Mikrosekunden.
- **Gemessen (Oracle 23.26):** A3 hinter einem Proxy, der verstummt: ohne den Fix ist der Rollback eines gesperrten Workspaces nicht als hängend zu sehen, mit ihm sofort.
- **An der laufenden App (eigene Instanz, eigener Container):** Ohne freie Session endet die Datenqualität sofort mit Meldung, die Zahlen davor bleiben, der nächste Lauf geht. Mit eingefrorenem Container (`docker pause`) kam das Banner nach 221 s ohne einen Klick: Ping, Aufgeben, fünf Versuche. Auf dem Endstand mit offener Tabelle nach 166 s, „Neu verbinden“ brachte sie mit allen Zeilen zurück.
- **Nicht mit echter Maus geprüft:** Windows nahm keine Eingabe an (Bildschirm gesperrt), bedient per CDP.
- **Nur im Test:** Trennen mit einem Datenordner, der nicht antwortet; Beenden mit der Serverlast in einem zweiten Fenster; die Pause der Serverlast über Stunden.

- **Nebenbei, in der CI gefunden:** `RowHistory.AfterDdl` (WP-124) hielt 5 s Abstand zu einem DDL. Gemessen ist ein Punkt danach erst nach 1 bis 6 s lesbar, je nachdem, wohin das DDL in der Zuordnung von Zeit zu SCN fällt. Jetzt 8 s.

## Abweichungen vom Review
- **A4:** nur im Gate, nicht zusätzlich an den drei Stellen.
- **A7:** Die Serverlast behält ihre strengere Regel: Sie hält auch bei ORA-02391 an, bis der Nutzer sie anstößt.
- **A14:** Zuerst wird die Explorer-Session ersetzt; nur wenn keine neue aufgeht, zählt, ob ein Workspace noch antwortet.

## Im Auto-Modus gebaut, vom Nutzer bestätigt (2026-12-29)
- **A7:** welche Codes vorübergehen (`ConnectionManager.PassingErrors`, aus Oracles Fehlertexten, nicht gemessen). Bei jedem anderen hilft erst Trennen und Verbinden oder ein neues Passwort, auch wenn er gar nicht das Konto betraf. Alternative: eine Liste der Ablehnungen wie bisher, nur länger, oder ein „Noch einmal versuchen“ ohne Trennen.
- **A1:** Der Lauf endet beim ersten gescheiterten Öffnen, auch wenn der Explorer noch antwortet. Alternative: einen zweiten Versuch je Lauf.
- **A5:** 3 s wie beim Verlassen. Alternative: länger, dann hängt das Trennen entsprechend länger.
- **A12:** pingen statt schließen, damit die Details eines Statements in der Pause gehen.

## Entscheidungen des Nutzers (2026-12-29)
A9 und A15 sind gebaut: [fix-login-account-sleep-body](fix-login-account-sleep-body.md).
- **A9:** Die abgelehnte Anmeldung gilt je Konto (Adresse und User), gesperrt nur für dasselbe Passwort. Ersetzt „je Verbindung“ aus R13.
- **A15:** Beim Aufwachen beginnt die Frist des automatischen Neuverbindens neu.
- **A6, TCP-Keepalive:** erst über das VPN ausprobieren, dann entscheiden.

Das TCP-Keepalive steht in `docs/backlog/connections.md`.

## Nachtrag: Code-Review (2026-12-29)
Ein eigener Reviewer am Stand `b687ccd9`: 0 S, 2 M, 9 K. Alle behoben (Auto-Modus).
- **1, M:** Ging nach dem Aufgeben keine neue Explorer-Session auf (Listener weg), galt die ganze Verbindung als verloren, obwohl die Workspaces lebten; „Neu verbinden“ hätte eine lebende Transaktion verworfen. Jetzt werden sie vorher gefragt (`ActiveConnection.WorkspaceAnswersAsync`).
- **2, M:** Ein vorübergehender Fehler beim Login (Logon-Trigger, Speicher, Wartung) sperrte alle weiteren Sessions. Die Liste ist länger; was nicht darin steht, sperrt weiter (siehe oben).
- **3, K:** `SessionGate` startete Arbeit noch, nachdem das Schließen begonnen hatte; ein DDL wäre nach „abgebrochen“ gelaufen.
- **4, K:** Einen Verlust in der Gnadenfrist eines Pings überhörte die Lese-Session.
- **5, K:** Nach einem gemeldeten Verlust öffnete jede Runde des Keep-alive wieder.
- **6, K:** Anmeldefehler des Treibers (A20) kamen mit ihrem Text beim Agenten an, der einen Pfad nennen kann. Er bekommt nur den Code.
- **7, K:** Trennen wartete hinter einer toten Freigabe zweimal 3 s.
- **8, K:** Changelog zur Serverlast und Regel zu ORA-01555 berichtigt; die Logzeile war es schon.
- **9, K:** „Vorzeitig beendet“ hat einen Test der Seite.

Durchgang 2 am Stand `f8d7a4ea`: 0 S, 3 M, 3 K. Alle behoben.
- **M:** Ein hängender Workspace galt als lebend, weil er belegt war; der Verlust wäre nie gemeldet worden. Wer einen Abbruch nicht beantwortet, zählt nicht.
- **M:** Schema-Prüfung und ein Klick im Explorer meldeten den Verlust weiter an den Workspaces vorbei. Die Frage steht jetzt an der einen Stelle, die den Verlust ausspricht (`ExplorerSession.SessionAsync`).
- **M:** Endete ein langsames Speichern erst, während die Sessions schlossen, gingen Tab-Änderungen von danach still verloren. Gefragt wird der Stand nach dem Schließen (`WorkspaceSaver.IsUnanswered`).
- **K:** Dieselbe Ursache ließ das Beenden manchmal doch 6 s warten; ein Testkommentar und ein Satz hier waren falsch. Ein Nein des Logon-Triggers kommt vermutlich als ORA-00604 an und sperrt dann nicht – wie vor R37, das Konto zählt es nicht (nicht gemessen).

Durchgang 3 am Stand `c1f024c3`: 0 S, 0 M, 3 K, alle behoben. Diese letzten Fixes hat niemand unabhängig geprüft.
- **K:** Fragten zwei kurz nacheinander nach den Workspaces, hielt die zweite Frage den toten für lebend. Sie teilen sich jetzt eine.
- **K:** Ein Abbruch wirkte nicht, solange die Workspaces gefragt wurden.
- **K:** Schleifen über Tabs, Tabellen oder Schemas hörten nur bei „verloren“ auf und warteten sonst je Eintrag 43 s (`ReconnectPolicy.IsUnreachable`).

Vorher schon da, im Backlog (`docs/backlog/connections.md`): Anlegen und Wiederöffnen eines Workspaces warten ohne Grenze auf die Datei; hängt der Ping eines Workspaces, bleiben die Neben-Sessions in dieser Runde ungepingt; ein gescheitertes Öffnen lässt jeden wartenden Explorer-Aufruf noch einmal 43 s öffnen.
