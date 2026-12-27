# Fixes: Wacklige Tests und rote CI → Release 3.85.0

Branch `fix/ci-flaky-tests`, 2026-12-25. Erster Teil eines Nachtlaufs. Auftrag des Nutzers: „über Nacht möglichst viel Review- und Test- bzw. Fix-Arbeit“; Zuschnitt in sechs PRs als Kette, von ihm bestätigt („Alle sechs PRs“).

## Anlass
Die CI war am 2026-12-24 viermal rot, dreimal davon auf `main`: einmal ORA-12516, zweimal `RelationFilterBoxTests` (seit `081080aa` behoben), einmal `SessionOpeningTests`. Dazu die wackligen Tests im Backlog.

## Fehler in der App, die hinter wackligen Tests steckten
- **LINQ-Konsole (`LinqConsoleHost.DisposeAsync`):** Wurde sie beendet, während noch eine Anfrage geschrieben wurde (Verbindung schließen, App beenden), lehnte der `StreamWriter` den Shutdown mit `InvalidOperationException` ab. Sie entkam vor dem `Kill()`: Der Hilfsprozess lief weiter und hielt seine Kopie der Build-Ausgabe, ein zweites Dispose tat nichts mehr. Jetzt wird der Shutdown nur zwischen zwei Anfragen geschrieben, sonst sofort beendet.
- **Serverlast (`ServerLoadService.RefreshAsync`):** „Aktualisieren“, während die gestoppte Schleife gerade erst auslief, hielt sie für eine laufende. Danach sah niemand mehr nach.
- **Verbinden (`ActiveConnection.ConnectAsync`):** Der Schritt „Warte auf den vorigen Versuch“ erschien auch ohne vorigen Versuch, wenn der Rechner kurz ausgelastet war. Er zählt nur noch, wenn wirklich gewartet wurde.

## Tests
- **ORA-12516 (`OracleContainerFixture`):** Die Ursache steht in WP-102: Der Listener zählt übergebene Sessions selbst und erfährt die echte Zahl erst beim nächsten Abgleich. Jetzt meldet sich die Instanz jede Sekunde (`ALTER SYSTEM REGISTER`). Gemessen mit zwei Containern nebeneinander, 8 Schleifen mit Sessions von 200 ms, 20 s: **528 Abweisungen ohne, 0 mit**. `processes=1000`, der Neustart dafür und die Ausnahme für die CI entfallen; damit ist auch die Frage nach 400 aus R10 (C11) erledigt. Bei weit mehr Last (24 Schleifen mit 50 ms) weist der Listener auch so ab.
- **ORA-00060:** `SELECT_CATALOG_ROLE` vergibt nur noch die Fixture, einmal je Lauf.
- **Grenzen in Sekunden:** `Growth.AssertLinear` vergleicht den Aufwand bei n und 8n. Der erste Anlauf nahm die Uhr und scheiterte unter Last öfter als die alten Grenzen, weil ein langer Lauf viel öfter unterbrochen wird als ein kurzer. Es zählt deshalb die CPU-Zeit des Threads.
- **Wettläufe:** `SessionOpeningTests` und `Twelve_silent_connections…` spulten die Uhr vor, bevor der Fehler bzw. die Pings angekommen waren. `On_a_slow_share_columns_stay…` hing an einem `Sleep`.

Nachgestellt mit zwölf Core-Testläufen zugleich unter niedriger Priorität.

## Nachtrag: Code-Review (2026-12-25)
Eigener Reviewer-Agent, geprüft bis `3bd7d945`: kein S, 1× M, 8× K, alle behoben.
- M: Eine einmal gescheiterte Rollenvergabe galt für den ganzen Lauf; der Nächste versucht es jetzt neu.
- K: „Aktualisieren“ der Serverlast wartete außerhalb der Sperre: Ein Doppelklick oder eine inzwischen verlassene Seite ließen dieselbe Lücke offen. Jetzt ein Zug unter der Sperre.
- K: `Kill()` der LINQ-Konsole steht im `finally`. Die Session, die den Listener auffrischt, startet neu, wenn sie endet; die Probe darauf erkannte eine Fehlermeldung als Erfolg. `Growth` misst den kleinen Lauf dreimal, bevor es entscheidet; `FilterRulesTests` nutzt es auch. Doku: Rest im Backlog, Vermerk „nicht bestätigt“.
- Gelassen: `DataDiffTests.TimeTravel` prüft je nach Reihenfolge den Fall mit oder ohne Rolle (vorher schon so).

## Nachtrag: roter Release-Lauf von 3.85.0 (2026-12-27)
`FerretMcpServerTests.A_query_ends_with_the_agent_that_asked_for_it` hielt das Release beim ersten Versuch auf. `FerretMcpServer` bricht die Abfrage ab, sobald `MessageLimitStream` das Ende der Leitung sieht, also kurz vor dem SDK; in dieser Lücke geht die letzte Antwort („The session ended.“) manchmal noch hinaus. Der Test verlangte beim Client eine Ausnahme und lässt jetzt auch diesen Fehler als Antwort zu. Nachgestellt mit einer Pause in der Lücke; in rund 4200 Wiederholungen ohne sie kam es nicht vor. Am Verhalten der App ändert sich nichts. Branch `fix/flaky-agent-gone-test`, kein Release (nur Test).

## Offen
- `SessionLifetimeTests.A_cancelled_read_that_only_waited…` (im Backlog als wacklig geführt) scheiterte in keinem der Läufe und blieb unverändert.
