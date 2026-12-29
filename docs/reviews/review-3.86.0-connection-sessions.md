# Tiefen-Review Verbindung: Sessions und stilles VPN 3.86.0 (2026-12-29)

Auftrag des Nutzers (2026-12-28, über die Session des Gesamt-Reviews): zwei Tiefen-Reviews im Auto-Modus, zuerst `connection-sessions`, danach `schema-objects`, „je mit eigenem R-Paket, eigenem Branch und eigenem offenen PR“. Zuletzt gelesen wurde der Ablauf am 2026-12-22 ([3.83.0](review-3.83.0-connection-sessions.md)). Schwerpunkt war, was seitdem dazukam: die Check-Session der Datenqualität (WP-43), die Schema-Prüfung im Hintergrund (WP-120) mit `ConnectionLost` (R36), `ConnectLife` und die Serverlast bei minimiertem Fenster (R35).

Zuerst entstand eine **Landkarte** (Anhang): 27 Eintrittspunkte, rund 9.900 Zeilen. Dann lasen vier parallele Agenten nach Blickwinkel, nur lesend, auf `568e1536` (3.86.0 plus R36):
- **CL** – Lebensdauer und Ressourcen
- **CS** – Zustand, Wettläufe, stille Strecke
- **CG** – Anmeldung, Schutz, Sicherheit
- **CT** – Tests, mit einer Mutations-Stichprobe in eigenen Worktrees

Doppelte Befunde sind zusammengeführt (alle IDs genannt). **Nachgeprüft** = von Hand im Code bestätigt. **Verdacht** = plausibel, nicht belegt. Nachgestellt wurde beim Beheben: Jeder Fix hat einen Test, der ohne ihn rot ist (Ausnahmen im Protokoll).

**Stand:** umgesetzt als R37 im Auto-Modus (Branch `wp/r37-review-connection-sessions`, Protokoll `docs/work-packages/r37-review-connection-sessions.md`). Was dabei ohne den Nutzer entschieden wurde und was offen blieb, steht am Ende.

Schwere: **S** falsche Daten, Datenverlust, Sicherheitslücke, Hänger, gesperrtes Konto · **M** falsches Verhalten in realistischen Fällen oder klare Wartungslast · **K** Kleinkram.

## Invarianten

| # | Invariante (bestätigt am 2026-12-22) | Ergebnis |
|---|---|---|
| 1 | Jede Session hat genau einen Besitzer, der sie aufgibt | hält nicht ganz: A4, A5, A10; Rand A12, A13. Kein Weg mit zwei Besitzern |
| 2 | Eine stille Strecke blockiert nie die UI, jedes Warten endet oder hat einen Ausweg | UI-Thread hält; der Ausweg fehlt: A2, A3, A4, A5, A6 |
| 3 | Eine abgelehnte Anmeldung wird nie ohne den Nutzer wiederholt | hält für die vier gemerkten Codes; nicht A7, A8, A9; Rand A1, A19, A20 |
| 4 | Verlust wird gemeldet, offene Arbeit verschwindet nie still | offene Arbeit: hält; die Meldung ist lückenhaft: A1, A6, A14 |
| 5 | Nichts von einer alten Session erreicht die neue | hält |
| 6 | Eine neue Session ist nie weniger geschützt als das Profil verlangt | hält auf allen Wegen, auch für `CheckReads` |

## Ohne Befund geprüft (Auszug)

- **Datenqualität:** Neuverbinden mitten im Schritt (`Gone()`), „Überspringen“ direkt nach „Abbrechen“, Nachsehen einer Sequenz während eines Laufs, zwei Fenster, Trennen. `_run`, `_step`, `_recheck` und der Halt werden in jedem Ausgang freigegeben; ein Halt überlebt ein Neuverbinden, ohne etwas zu schließen, das ihm nicht gehört.
- **Schema-Prüfung:** Ein Klick direkt nach `ExplorerIsIdle` wartet höchstens 20 s + 5 s und läuft dann einmal auf der neuen Session. `NotChecked` prüft vor dem Melden, ob das Schema noch das der Verbindung ist. Nach dem Aufwachen fällt die erste Runde aus.
- **Serverlast minimiert:** Jede Reihenfolge von Verbergen, Schließen nach 5 min und Zeigen führt zu einem Blick.
- **`ConnectLife`:** hält nur eine Zeit; eine späte Antwort trifft das Objekt des alten Verbindens.
- **Commit, Rollback, „Session trennen“, `AutoReconnect`:** Alte Läufe erkennen sich als veraltet, nach jedem `await` wird neu geprüft.
- **Schutz:** Read-only-Snapshot auf schreibgeschützten Profilen für jede Session eines Workspaces und jede Lese-Session, bei Agenten immer; auch nach Verlust, Reset, Neuverbinden und einer Profiländerung während des Öffnens. Gefragt wird nur `ReadOnly` und `IsProduction`.
- **Schemaweg hinter „Korrigieren …“ und „Aktivieren …“ (ADR 0019):** ausgeführt wird genau das Bestätigte, mit Rollback davor, nie in einer gesperrten Session.
- **Sicherheit, Quelle bis Senke:** Adresse, TNS-Alias und User werden beim Verbinden geprüft; Tabellen-, Spalten- und Sequenznamen gehen gequotet in SQL und DDL, Modellbeziehungen nur zwischen gefundenen Tabellen; Triggernamen nur als Text; `data-quality\{id}.json` enthält Namen, Zahlen und Zeitpunkte, keine Werte; Fehlertexte stehen auf Prod nur mit Codes im Log (Rand A21); Agenten bekommen Netzfehler ohne Server und Port; Passwörter stehen in keiner gelesenen Zeile.

## Teil A – Fehler und Sicherheit

`Core/` = `src/FerretSharp.Core/`, `UI/` = `src/FerretSharp.UI/`.

### Schwer

Keine.

### Mittel

| # | IDs | Ort | Befund | Sicherheit |
|---|---|---|---|---|
| A1 | CG3, CS1 | `UI/State/Model/QualityService.cs:390-423`, `Core/Connections/ReadSession.cs:439-486` | **Geht die Check-Session nicht auf, scheitert jeder übrige Eintrag einzeln, statt dass der Lauf endet.** Der Lauf endet nur bei Abbruch, neuem Schema oder gemeldetem Verlust; ein gescheitertes Öffnen ist nichts davon.<br>Ablauf: Das VPN wird im Scan still, „Überspringen“, der nächste Eintrag wartet 43 s auf eine neue Session, „Fehlgeschlagen“, und so weiter – ohne Keep-alive bis zum Ende (300 Einträge: rund 3,5 h, bis zu 1.500 Login-Versuche). Die alten Zahlen verschwinden, am Ende steht eine Dauer wie nach einem vollständigen Lauf.<br>Vorschlag: ein gescheitertes Öffnen beendet den Lauf, kein Fehler am Eintrag; Netz und Zeitgrenze beim Öffnen entscheidet `ReadSession` wie einen Verlust. | nachgeprüft |
| A2 | CS2 | `Core/Connections/ExplorerSession.cs:103-136`, `ActiveConnection.cs:484-529`, `ReadSession.cs:113-140` | **Hängt ein Ping, ersetzt sich weder die Explorer- noch eine Lese-Session.** Ein Ping hält das Gate, zählt aber nicht als Aufruf. Der Klick danach wartet 60 s am Gate, endet dort sofort als abgebrochen, und niemand gibt die Session auf. Jeder weitere Klick kostet wieder 60 s, bis TCP aufgibt; Zeitreise und Diff warten ohne Grenze.<br>Vorschlag: Ein Ping, der seinen Abbruch nicht beantwortet, gibt die Session auf wie ein Aufruf. | nachgeprüft |
| A3 | CS3 | `Core/Oracle/OracleSession.Transactions.cs:327-400`, `OracleSession.cs:399-405` | **Auf gesperrten Sessions (Standard bei Prod) bietet die Statusleiste nach einem Hänger kein „Session trennen“ an.** `CancelUnansweredSince` setzt nur ein laufendes Kommando. Der erste Roundtrip einer ersten Seite ist dort aber der Rollback des alten Snapshots, und der kennt das Token nicht. Rest von R13 A5.<br>Vorschlag: den Abbruch vermerken, sobald der Aufruf das Gate hat, nicht je Kommando. | gemessen (Oracle 23.26 hinter einem Proxy, der verstummt) |
| A4 | CL1, CS6 | `Core/Oracle/SessionGate.cs:56`, `UI/State/Connections/ServerLoadService.cs:781`, `Core/Connections/OwnSession.cs:66, 108` | **Ein Treiberaufruf, der synchron blockiert, umgeht Zeitgrenze und Aufgeben.** ODP.NET tut das auf stiller Strecke manchmal; abgesichert waren nur Explorer- und Lese-Sessions. In der Serverlast laufen die 2 min nicht an, und beim Verlassen der Seite warten die Seiten **aller** Verbindungen; „Abbrechen“ im Verbindungstest wirkt nicht; das Sperren nach dem Login hält Trennen und Neuverbinden auf.<br>Vorschlag: `SessionGate` startet die Arbeit auf dem Pool, die drei Stellen ebenso. | nachgeprüft und im Test nachgestellt (Arbeit, die im Aufruf blockiert); dass ODP.NET es an diesen Stellen tut, Verdacht |
| A5 | CL2 | `Core/Workspaces/WorkspaceManager.cs:302-318, 417-424`, `UI/State/Connections/ConnectionHub.cs:448` | **Trennen, Workspace schließen und Beenden geben die Sessions erst nach dem Speichern frei, und das hat keine Grenze.** Antwortet der Datenordner nicht (Freigabe hinter demselben VPN), bleiben Sessions und Sperren offen, „Neu verbinden“ hängt an „vorherige Verbindung schließen“, „Abbrechen“ wirkt nicht.<br>Vorschlag: Sessions sofort schließen, daneben speichern, mit Grenze (`SaveWithinAsync`, R28). | nachgeprüft; Voraussetzung selten |
| A6 | CS4 | `UI/State/Model/QualityService.cs:392-403` | **Ein Scan auf einer still gefallenen Leitung endet nie von selbst, auch wenn die Verbindung schon als verloren gilt.** Der Keep-alive überspringt belegte Sessions, `Lost` wird nur zwischen den Schritten gefragt.<br>Vorschlag: Der Lauf hört auf den Zustand der Verbindung. TCP-Keepalive für alle Sessions: siehe „Offen“. | nachgeprüft; Häufigkeit Verdacht |
| A7 | CG1 | `Core/Connections/ConnectionManager.cs:151` | **Nur vier Codes gelten als abgelehnte Anmeldung, bei allen anderen meldet sich jeder Zugriff neu an.** Es fehlen u. a. ORA-01005 (heute „Login denied due to invalid password“), 28040, 28041, 01035 und 01031 beim Login. Das ist A1 aus 3.83.0 mit anderem Code. Die Serverlast entscheidet schon umgekehrt: Sie hält bei allem an, was kein Netzfehler ist.<br>Vorschlag: eine Regel für alle – jede Antwort auf den Login, die weder Netz noch eine vorübergehende Grenze ist. | nachgeprüft; ob die Codes für die Kontosperre zählen, Verdacht |
| A8 | CG2 | `Core/Connections/OwnSession.cs:42-56`, `SessionOpening.cs:156-170` | **Eine Ablehnung, die nach dem Abbruch des Aufrufers eintrifft, merkt sich niemand.** ODP.NET bricht das Öffnen nicht ab, der Login zählt. Die Explorer-Session öffnet mit dem Token des einzelnen Aufrufers; Detailansichten und `SessionWatch` brechen ab und melden sich beim nächsten Mal wieder an.<br>Vorschlag: Jeder Versuch merkt sich seine Ablehnung selbst, sofern das Passwort noch dasselbe ist. | nachgeprüft; Häufigkeit Verdacht |
| A9 | CG4, CG7 | `Core/Connections/ConnectionManager.cs:158, 183` | **Das Gedächtnis gilt je Verbindung, nicht je Konto.** Mehrere Verbindungen mit gleicher Adresse und gleichem User (anderes Standardschema) melden sich nach einem Passwortwechsel jede für sich ab, beim automatischen Neuverbinden alle zugleich. | nachgeprüft; Entscheidung nötig, siehe „Offen“ |

### Klein

| # | IDs | Befund |
|---|---|---|
| A10 | CL3 | `UI/State/Schema/SinceLastVisitService.cs:611-624`: Beim Neuverbinden liest die Session der Struktur weiter, bis das neue Verbinden fertig ist; das alte Schema steht noch da. → Auch bei „nicht verbunden“ abbrechen. Nachgeprüft. |
| A11 | CL4 | `SinceLastVisitService.cs:579-598`: Schema-Stände getrennter Verbindungen räumt nur das nächste Verbinden auf, die einer gelöschten zum Teil niemand. → Auch bei der Prüfung im Hintergrund aufräumen, beim Löschen vergessen. Nachgeprüft. |
| A12 | CL5 | `ServerLoadService.cs:641-649`: Eine pausierte, sichtbare Serverlast hält eine Session, die niemand pingt; der erste Blick nach Stunden hängt. → In der Pause pingen. Wirkung hängt von der Firewall ab. |
| A13 | CL6 | `ServerLoadService.cs:317-394`: Beenden mit offener Serverlast in einem zweiten Fenster kann 8 s kosten. Im Test nachgestellt (`UiThread`), nicht an der laufenden App. |
| A14 | CS5 | `ActiveConnection.cs:520-525`, `ExplorerSession.cs`: Gibt die Hintergrundprüfung die Explorer-Session auf, öffnet niemand eine neue. Die Schema-Prüfung ruht dann, und stirbt eine Neben-Session, gilt die ganze Verbindung als verloren, obwohl die Workspaces leben. → Die offenen Workspace-Sessions fragen; die Hintergrundprüfung darf die Session ersetzen. Nachgeprüft. |
| A15 | CS7 | `UI/State/Connections/AutoReconnect.cs:230-248`: Die 10 min nach dem Verlust zählen den Ruhezustand mit; am Morgen gibt es nur einen Versuch, vor dem VPN. Siehe „Offen“. |
| A16 | CS8 | `Core/Quality/QualityReads.cs:47, 65`: Endet ein Scan auf Prod mit ORA-01555, läuft er bis zu dreimal neu. → Ohne Wiederholung lesen, wie der Daten-Diff (Review WP-44). Nachgeprüft. |
| A17 | CS9 | `Core/Connections/ConnectLife.cs:29-35`: Nach einer Lücke von über einer Stunde zählt keine Antwort mehr, auch für danach Gelesenes. → Nach der Lücke neu beginnen. Nachgeprüft. |
| A18 | CS10 | `ReportQuality.razor:22`: Ein Doppelklick auf „Überspringen“ überspringt zwei Einträge. → Die Nummer des gezeigten Schritts mitgeben. Nachgeprüft. |
| A19 | CG5 | `SinceLastVisitService.cs:628-656`: Nach dem Ändern von Adresse oder User liest die Hintergrundprüfung bis zu 5 min die neue Datenbank und verwirft alles. → Vorher prüfen. Nachgeprüft. |
| A20 | CG6 | `Core/Connections/ReconnectPolicy.cs:50-68`: Anmeldefehler des Treibers (ORA-50109, 50127, 50210, 50211, 50215) gelten als Netzfehler. → Ausnehmen. Bedeutung aus den Texten des Treibers. |
| A21 | CG8 | `ActiveConnection.cs:607`: Wird die Umgebung während des Öffnens Produktion, schreibt ein später Versuch noch den ganzen Fehlertext ins Log. → Das Profil von jetzt fragen. Nachgeprüft. |

## Teil B – Struktur und Wiederverwendung

Kein eigener Vorschlag. Was ein gescheitertes Öffnen heißt, stand an drei Stellen verschieden (`ExplorerSession`, `ReadSession`, `ServerLoadService`) und steht jetzt in `ReconnectPolicy.IsUnreachable` (A1).

## Teil C – Tests

Mutations-Stichprobe: 80 Brüche (60 in dem, was seit dem 2026-12-22 neu ist), je gegen Core.Tests (6307) und UI.Tests (2890). **44 fängt kein Unit-Test**: 35 neue Lücken, 8 unschädlich, 1 bekannt (Review 3.86.0, C9). Kein Bruch zeigte einen Fehler im heutigen Code. Für 28 Lücken gibt es einen Probetest, grün auf dem heutigen Code, rot mit dem Bruch.

| # | IDs | Befund / Vorschlag |
|---|---|---|
| C1 | CT1 | **M** Dass nur die Check-Session stirbt und nicht die Verbindung, prüft niemand (`ActiveConnection.cs:312, 503`). → `CheckReads` in die vorhandenen Fälle aufnehmen. |
| C2 | CT2 | **M** Die Verdrahtung in `Shell.razor` ist ungetestet: Ohne Zeile 380 ist A11 aus R36 wirkungslos, ohne Zeile 385 läuft die Schema-Prüfung nie. → Drei Fälle in `ShellTests`, einer für den Verlust beim Lesen der PL/SQL-Objekte. |
| C3 | CT3 | **M** „Abbrechen“ der Datenqualität auf dem UI-Thread und Enums auf der Session des Daten-Diffs fallen nicht auf. |
| C4 | CT4 | **M** Wechsel nur des Schemas bei gleichem Login: alte Ergebnisse der Datenqualität. |
| C5 | CT5 | **M** Auf Prod nur Codes im Log der Schema-Prüfung (`SinceLastVisitService.cs:459`): richtig, aber ungesichert. |
| C6 | CT6 | **M** `FreshOf` mit anderem Schema. |
| C7 | CT7 | **K** `SchemaWatch`: zwei Ticks zugleich, eine Prüfung hinter einer laufenden, Ende der App. |
| C8 | CT8 | **M** Serverlast: Ruhezeit nach dem Wiederherstellen (sonst alle 30 s eine Anmeldung); letzte sichtbare Seite verlassen. |
| C9 | CT9 | **M** `SessionGate`: Verbindung unter hängender Arbeit schließen; Fehler, der mit dem Schließen zusammenfällt. |
| C10 | CT10 | **M** `OwnSession`: stille Strecke direkt nach dem Login. |
| C11 | CT11 | **M** Ablehnungen nur mit ORA-01017 geprüft; „Automatisch neu verbinden“ in der Pause ausgeschaltet. |
| C12 | CT12 | **K** Check-Session nach „Korrigieren …“, wartende Einträge nach „Abbrechen“. |
| C13 | CT13 | **K** Später Verlust des alten Verbindens (`ConnectionKeepAlive.cs:104`). |
| C14 | CT14 | **K** `ReadSession`: zweimal verloren, Schließen unter einem Wartenden; `Race` nach der Grenze. |
| C15 | CT15 | **K** Fenster von Mikrosekunden (P20, Q01, Q12) und ein Handler je Strukturlesung (P54): bleiben ohne Test. |
| C16 | – | Regressionstests für die behobenen Befunde aus Teil A. |
| C17 | CT | Wacklig oder schwach: `LeavingTests.Disconnecting_does_not_leave_the_page_seconds_later`, `ConnectionKeepAliveTests.Waking_twice_in_a_row_pings_once`, `ExplorerSessionTests.A_call_started_shortly_after…`; zwei Tests, die ohne Grenze warten. |

### Überflüssig

`SessionGateTests.An_error_while_closing_is_the_closing_not_a_failure` prüft nicht, was er sagt (der Aufrufer ist schon los, bevor der Fehler kommt). → Durch den Fall aus C9 ersetzen.

### Mutations-Stichprobe

AC=`ActiveConnection`, RS=`ReadSession`, KA=`ConnectionKeepAlive`, ES=`ExplorerSession`, OS=`OwnSession`, SO=`SessionOpening`, CM=`ConnectionManager`, SG=`SessionGate`, WS=`WorkspaceSessions`, QS=`QualityService`, SW=`SchemaWatch`, SV=`SinceLastVisitService`, SL=`ServerLoadService`, AR=`AutoReconnect`, CH=`ConnectionHub`. „–“ = kein Test. Zeilen vom Stand `568e1536`.

| Nr. | Ort | Bruch | Inv. | Gefangen von |
|---|---|---|---|---|
| P01 | AC:312 | `CheckReads.Attach` fehlt | 1 | `Disconnecting_closes_all_sessions_side_by_side`, `ReportQualityTests` (hängt) |
| P02 | AC:312 | `CheckReads` ohne `LineGoneAsync` | 4 | – C1 |
| P03 | AC:589 | Schließen lässt `CheckReads` aus | 1 | `Disconnecting_closes_all_sessions…` |
| P04 | AC:503 | `CheckReads` nicht angepingt | 4 | – C1 |
| P05 | AC:314 | `Life` nur beim ersten Verbinden neu | 5 | `The_last_answer_is_that…`, `A_second_drop_counts…` |
| P06 | AC:490 | Antwort geht an das jetzige `Life` | 5 | – unschädlich |
| P07 | AC:488 | übersprungener Ping zählt als Antwort | 4 | `The_last_answer_is_that…` |
| P08 | AC:522 | alter Explorer ohne Session gilt als „alles weg“ | 5 | – C13 |
| P09 | AC:542 | Verlust auch nach Neuverbinden | 5 | `A_read_on_a_lost_side_session…("connected again")` |
| P10 | AC:527 | Nachfrage beim Explorer ohne Grenze | 2 | derselbe |
| P12 | RS:216 | erster beendeter Halt schließt | 1 | `The_session_closes_when_the_last_hold_ends` |
| P13 | RS:237 | Halt zählt doppelt | 1 | derselbe |
| P15 | RS:302 | `DetachAsync` vergisst das Profil nicht | 1 | `On_a_read_only_profile…closes_with_the_connection` |
| P16 | RS:494 | Wiederholung nach dem Trennen | 1, 5 | – C14 |
| P17 | RS:411 | zweiter Verlust endet als stiller Abbruch | 4 | – C14 |
| P18 | RS:385 | Warten auf den Zug ohne Token | 2 | `An_agent_read_given_up_on_while_it_waits…` |
| P20 | RS:549 | `CloseIfIdle` ohne Lesezähler | 1 | – C15 |
| P21 | QS:444 | `Gone` ohne Schemavergleich | 5 | – bekannt (3.86.0, C9) |
| P22 | QS:392 | Schleife ohne `Gone` | 5 | `Connecting_again_ends_the_run…(False)` |
| P24 | QS:398 | Schritt nicht an den Lauf gekoppelt | 2 | `A_second_start…`, `Cancelling_keeps…` |
| P25 | QS:422 | übersprungen gilt als vollständig | – | `Skipping_goes_on…` |
| P26 | QS:438 | `_waiting` bleibt nach Abbruch | 5 | – C12 |
| P28 | QS:530 | `Dispose` ohne `CancelRecheck` | 1 | – unschädlich |
| P29 | QS:260 | spätes Laden eines alten Schemas gilt | 5 | – C4 |
| P30 | QS:238 | `LoadAsync` lädt während eines Laufs | 5 | – C4 |
| P31 | QS:304 | Nachsehen ohne Halt | 1 | – C12 |
| P32 | QS:297 | zwei Nachsehen zugleich | – | `A_look_at_a_sequence…` |
| P33 | QS:148 | `CanStart` ohne `Lost` | 4 | `A_lost_connection_ends_the_run…` |
| P34 | QS:448 | Abbrechen auf dem UI-Thread | 2 | – C3 |
| P35 | QS:248 | nur Quelle, nicht Schema verglichen | 5 | – C4 |
| P36 | QS:502 | Sequenzen auf `Reads` | 2 | `A_look_at_a_sequence…` |
| P37 | QS:489 | Enums auf `Reads` | 2 | – C3 |
| P38 | SW:47 | Schlaf nicht erkannt | 2 | `The_watch_asks_one_connection…` |
| P39 | SW:37 | `_running` wirkt nicht | 2 | – C7 |
| P40 | SW:67 | `_running` bleibt gesetzt | – | 4 Tests |
| P41 | SW:79 | `Every` ohne Wirkung | – | `The_watch_asks_one_connection…` |
| P42 | SW:61 | unerwarteter Fehler nicht gefangen | – | – unschädlich |
| P43 | SW:87 | `Dispose` bricht nicht ab | 1 | – C7 |
| P44 | SW:46 | `_lastTick` nicht nachgeführt | – | 3 Tests |
| P45 | SW:47 | Einstellung ignoriert | – | `The_watch_asks_one_connection…` |
| P46 | SV:249 | wartet auf die laufende Prüfung | 2 | – C7 |
| P47 | SV:275 | Turn nicht freigegeben (`CheckAgain`) | 2 | mehrere |
| P48 | SV:137 | Turn nicht freigegeben (`Check`) | 2 | hängt |
| P49 | SV:443 | `StampLimit` fehlt | 2 | `A_question_without_an_answer…(True)` |
| P50 | SV:460 | Verlust ohne Schemavergleich | 5 | – unschädlich |
| P51 | SV:459 | Fehlertext statt Code im Prod-Log | Schutz | – C5 |
| P52 | SV:585 | zurückgestellte Uhr | – | `Connected_again_within_an_hour…(gone: -5)` |
| P53 | SV:590 | `FreshOf` ohne Schemavergleich | 5 | – C6 |
| P54 | SV:641 | `Changed` nicht abgemeldet | 1 | – C15 |
| P55 | SV:275 | `Asked` nicht gesetzt | – | `The_watch_asks_one_connection…` |
| P56 | SV:427 | Verlust beim Lesen der PL/SQL-Objekte nicht gemeldet | 4 | – C2 |
| P57 | Shell:380 | Shell hört die Schema-Prüfung nicht | 4 | – C2 |
| P58 | Shell:706 | Abmeldung fehlt | 1 | – C2 |
| P59 | Shell:385 | `SchemaWatch.Start` fehlt | – | – C2 |
| P61 | SL:254 | Meldung einer verlassenen Seite zählt | – | `Minimized_it_does_not_look…` |
| P62 | SL:272 | ein minimiertes von zwei Fenstern genügt | – | derselbe |
| P64 | SL:371 | verlassene Seite bleibt minimiert | – | derselbe |
| P65 | SL:376 | `Follow` nach Verlassen einer von zwei Seiten fehlt | 1 | – C8 |
| P66 | SL:646 | `closedAtRest` nicht gesetzt | – | `Minimized_for_long…(paused: True)` |
| P67 | SL:642 | Ruhezeit nicht zurückgesetzt | 1, 3 | – C8 |
| Q01 | SG:51 | zweite Prüfung auf `_closed` fehlt | 5 | – C15 |
| Q02 | SG:71 | Fehler beim Schließen gilt als Verlust | 5 | – C9 |
| Q03 | SG:138 | Schließen ohne Grenze | 2 | `Closing_takes_one_limit…` |
| Q04 | SG:121 | `closeUnderWork` fehlt | 1 | – C9 |
| Q06 | ES:117 | aufgegebener Aufruf zählt weiter | 2 | `A_call_that_answers_the_cancel…` |
| Q07 | ES:144 | Warten auf das Aufgeben ohne Grenze | 2 | `A_call_started_shortly_after…`, nicht immer (C17) |
| Q08 | OS:69 | `LockLimit` fehlt | 2 | – C10 |
| Q09 | OS:74 | Session nach `LockLimit` bleibt offen | 1 | – C10 |
| Q10 | OS:58 | `PasswordWorked` fehlt | 3 | – unschädlich |
| Q11 | SO:54 | Abbruchprüfung vor dem Versuch fehlt | 3 | – unschädlich |
| Q12 | SO:55 | Gewinner genau an der Grenze übersehen | 3 | – C15 |
| Q13 | SO:146 | `_latest` nach der Grenze bleibt | 3 | – C14 |
| Q14 | WS:223 | abgelehntes Sperren zeigt „gesperrt“ | 6 | `A_lock_the_session_refuses…` |
| Q15 | WS:268 | `CloseAsync` wirft | 1 | 4 Core-Tests, mehrere UI-Tests |
| Q16 | AR:163 | Ausschalten während der Pause wirkt nicht | 3 | – C11 |
| Q17 | AR:325 | `Dispose` lässt Timer laufen | 1 | – unschädlich |
| Q18 | AR:310 | `TakenOver` nicht gesetzt | – | `A_run_goes_on_in_the_page_loaded_anew(True)` |
| Q19 | KA:104 | später Verlust des alten Verbindens gilt | 5 | – C13 |
| Q21 | CM:151 | ORA-28000 gilt nicht als Ablehnung | 3 | – C11 |
| Q22 | CH:448 | erst schließen, dann speichern | 4 | – unschädlich |

Bekannte Lücken aus dem Review 3.86.0 (C9), die dieser Ablauf berührt, sind weiter offen: `NextDue` ohne `Lost` und die Schemavergleiche in `SinceLastVisitService`. Sie gehören zu `schema-objects`.

## Teil D – Doku und Regeln

`flows.md`: Zum Schließen gehört das Speichern der Workspaces (`WorkspaceSaver`), Pings belegen Explorer- und Lese-Sessions. `connections.md` bekommt nur, was als Falle wiederkommt, in vorhandenen Punkten.

## Offen – braucht eine Entscheidung

Entschieden am 2026-12-29: 1 und 2 wie vorgeschlagen, 3 erst über das VPN ausprobieren (Protokoll [R37](../work-packages/r37-review-connection-sessions.md)).

1. **A9, Gedächtnis je Konto:** Deine Entscheidung aus R13 heißt „alle Sessions der Verbindung“. Vorschlag: Schlüssel (Adresse, User), gesperrt nur bei demselben Passwort. Alternative: so lassen.
2. **A15, Ruhezustand:** „10 min nach dem Verlust“ ist entschieden, der Schlaf darin war nicht besprochen. Vorschlag: Beim Aufwachen beginnt die Frist neu. Alternative: so lassen, dann heißt es am Morgen „Neu verbinden“ von Hand.
3. **A6, TCP-Keepalive:** ODP.NET kann es je Verbindung (`OracleConnection.KeepAlive`, `KeepAliveTime`, `KeepAliveInterval`). Es fände eine still gefallene Leitung auch unter einem laufenden Scan, hielte aber Sessions auch dann offen, wenn das Keep-alive der App ausgeschaltet ist. Hinter dem Proxy der Tests nicht messbar. Vorschlag: über das VPN ausprobieren, dann einschalten.

## Anhang – Landkarte (Snapshot 568e1536)

Nach den Hinweisen der Agenten ergänzt: E13 und E9 nehmen das gespeicherte Profil (A19); E12 ist nach dem Aufgeben auch ein Öffnen (A8); Pings aus E17 belegen das Gate, ohne als Aufruf zu zählen (A2); zum Schließen (E23, E24, E27) gehören `WorkspaceSaver` und `WorkspaceStore` (A5); nach dem Verbinden prüft `SchemaAfterConnect` zuerst das Schema aus dem Cache (`CheckCachedSchemaAsync`); die Zeitgrenze der Agenten steht in `src/FerretSharp.Mcp/FerretMcpServer.cs`.

Pfade: `Core/` = `src/FerretSharp.Core/`, `UI/` = `src/FerretSharp.UI/`, `App/` = `src/FerretSharp.App/`.

### Träger und ihre Zustände
- `SessionOpening`/`Race` (`Core/Connections/SessionOpening.cs`): bis 5 Versuche (5, 5, 8, 10, 15 s), der erste gewinnt; späte Sessions schließen
- `OwnSession`: `OpenAsync` für jede Session neben der Hauptsession (Passwort, `RequireLoginAllowed`, Read-only mit `LockLimit`), `UseAsync` für kurzlebige, `Abandon`
- `OracleSession` + `SessionGate` (`Core/Oracle/`): offen → belegt → schließend → geschlossen, zurückgelassene Arbeit; Transaktion keine/ReadOnly/ReadWrite
- `ActiveConnection`: Disconnected → Connecting → Connected (`Lost`) / Failed; `_gate`; hält Explorer, `Reads`, `AgentReads`, `WatchReads`, **`CheckReads` (neu)**, `WorkspaceManager`; **`Life` (`ConnectLife`, neu, R35)**: je Verbinden ein Objekt mit der letzten Antwort des Keep-alive, bleibt nach dem Schließen stehen
- `ExplorerSession`: Current / aufgegeben (null) / öffnet / geschlossen; `IsIdle` (neu), Grenze 60 s, ersetzt sich selbst
- `ReadSession` ×4 mit `Lease` je Session: Zähler `Reads`, `CloseAfterReads`, `Idle`-Timer, `GivenUp`; `Hold`, `Reset`, `DetachAsync`, `ReadSchemaAsync` (neu), `ReadServerLoadAsync`, `ReadInTurnAsync`
- `WorkspaceSessions`/`WorkspaceManager`: je Workspace eine Session, vorab geöffnet / angehängt; gesperrt / freigeschaltet
- `ServerLoadService`/`ServerLoadView`: eigene Schleife und Session; **`Unseen`, `_minimized`, `_pages`, `CloseUnseenAfter` 5 min (neu, R35)**
- `QualityService` (neu, WP-43; scoped je Verbindung): kein Lauf / Lauf (`_run`, `_step`, `_current`, `_waiting`) / Nachsehen einer Sequenz (`_recheck`, `Rechecking`); geladen für (`_loadedFor`)
- `SchemaWatch` (neu, WP-120; Singleton): Timer 1 min, je Verbindung alle 15 min, `_running`
- `SinceLastVisitService` (Singleton): `_checking` (ein Semaphor je Verbindung), `_checks` (je `SchemaCache`), `_entries`, `_lastRead` (mit `ConnectLife`), `ConnectionLost` (neu, R36)
- `ConnectionKeepAlive` (2 min, 5 s nach dem Aufwachen), `AutoReconnect`/`ReconnectRun`, `BackgroundReads`, `ConnectionHub`/`ConnectionScope`, `SchemaCompareLoader`, `OracleConnectionTester`

### Eintrittspunkte
**Öffnen**
- E1 Verbinden durch den Nutzer: Seite, Umschalter, Menü, Kürzel, Vorlage, Passwortdialog, „Nochmal“, Link, gemerktes Fenster → `ShellState.Connect` → `WorkspaceLifecycle.ConnectAsync` → `Task.Run(ActiveConnection.ConnectAsync)` → `_gate` → `CloseAsync` → `SessionOpening` → `ExplorerSession` → `OpenAheadAsync` → Schema (Cache oder Lesen) → `AttachAsync` → `ReadSession.Attach` ×4 → `Life` → `Connected`
- E2 Verbinden im Hintergrund (Rollout) → `ConnectInBackgroundAsync`
- E3 Verbinden abbrechen → `CancelPendingConnect`
- E4 Workspace-Session: vorab oder beim ersten Zugriff → `WorkspaceSessions.GetOrOpen` → `OwnSession`
- E5 `Reads`: Daten-Diff, Zeitreise, SCN, FK-Zahlen, **Verlauf einer Zeile (WP-124, `WorkspaceLifecycle.RowHistory`)**, **Sequenz nachsehen während eines Laufs**
- E6 `WatchReads`: `StartWatch` (`Hold`) → `WatchRunner`/`FerretGrid`
- E7 `AgentReads`: MCP → `AgentToolbox` → `AgentRows`/`AgentDiagnostics` → `ReadInTurnAsync`
- E8 Serverlast: `ServerLoadPage` → `ShowAsync`/`RefreshAsync`/`SelectAsync`/`LoadSinceLoadAsync` → `RunAsync` → `WithinLimitAsync` → `OwnSession`; **`OnVisibility` → `SetMinimizedAsync` → `Follow`; ungesehen: Ruhe, nach 5 min Session zu**
- E9 Schema-Vergleich und Struktur lesen (`SinceLastVisitService.ReadAsync`, 5 min) → `SchemaCompareLoader` → `OwnSession`
- E10 Verbindungstest: `ConnectionDialog.TestAsync` → `OracleConnectionTester`
- **E11 Datenqualität:** `ReportQuality` „Prüfen“ → `QualityService.StartAsync` → `CheckReads.Hold()` → je Eintrag `RunDbAsync` → `CheckReads.ReadAsync`/`ReadSchemaAsync` (`QualityReads`) → Ende: Hold weg, `SaveAsync`. „Überspringen“ `Skip`, „Abbrechen“ `Cancel`. „Korrigieren …“ (`ReportPage`) → `RecheckAsync` (`CheckReads`, während eines Laufs `Reads`), `CorrectedAsync`, `CancelRecheck`. `LoadAsync` beim Zeigen und nach dem Verbinden. `Dispose` mit dem `ConnectionScope`

**Benutzen, Abbrechen, Verlust**
- E12 Dictionary-Aufruf → `ExplorerSession.RunAsync` (60 s, 5 s Gnade, `GiveUp`, neue Session); auch `SessionWatch` (2 s)
- **E13 Hintergrundprüfung:** `Shell.razor` `SchemaWatch.Start` → `TickAsync` (1 min; nach Schlaf nichts) → `NextDue` (`ExplorerIsIdle`, nicht `Lost`) → `SinceLastVisitService.CheckAgainAsync` → `StampsAsync` (Explorer-Session, 20 s) → ggf. E9 und `UnitsAsync`; nach jedem Verbinden `SchemaAfterConnect` → `CheckAsync`
- E14 Statement abbrechen: Token → `OracleSession.RunAsync` → `CancelInBackground` → `OracleCommand.Cancel`
- E15 „Session trennen“: `RunProgress`, Statusleiste, Verlassen-Dialog → `RequestResetSession` → `ResetSessionAsync` → `WorkspaceManager.ResetSessionAsync` → `WorkspaceEditing.SessionReset`; für Lese-Sessions `ResetReads`, `ResetWatchReads`, `LimitedAsync`
- E16 Verlust durch Aufruf: `DbCalls` → `ReportLost`; Neben-Session: `ReadSession` → `LineGoneAsync`
- E17 Verlust durch Keep-alive: Timer, Aufwachen → `PingIdleSessionsAsync` → `ConnectionLost` → `Shell.OnLostInBackground` → `ReportLost`; `Life.Answered`
- **E18 Verlust durch Schema-Prüfung:** `SinceLastVisitService.NotChecked` → `ConnectionLost` → `Shell.OnLostInBackground`
- E19 Commit, Rollback, Savepoint über stille Strecke → `OracleSession.Transactions`, `IsStuck` nach 5 s → E15

**Neu verbinden**
- E20 Banner „Neu verbinden“ → `ReconnectAsync` → `GuardReconnectAsync` (`LostWork`) → `DropLost` (`BeginReconnect`) → `ConnectAsync`
- E21 Automatisch: `ShellController.OnScopeChanged` → `AutoReconnect.Check` → `ReconnectByItselfAsync`; `TryNow`, `Stop`; aus Rollout und Schema-DDL `ReconnectInPlaceAsync`
- E22 Nach Profiländerung: `OfferReconnect(s)` → `ReconnectChangedAsync`

**Schließen**
- E23 Trennen: Menü, Umschalter, Statusleiste, Banner, Gruppe, Löschen → `GuardAsync` → `ConnectionHub.CloseAsync` → `ConnectionScope.DisposeAsync` → `ActiveConnection.DisconnectAsync`/`DisposeAsync`
- E24 Workspace schließen → `WorkspaceManager.CloseAsync`
- E25 Sperren und Freischalten → `LockAsync`/`UnlockAsync`
- E26 Leerlauf: `ReadSession.CloseIfIdle`, Ende des letzten Halts, Serverlast verlassen (`HideAsync`) oder ungesehen
- E27 Ende der App: `App.OnExit` → `CloseConnection` (`hub.DisposeAsync`) → `host.StopAsync`/`Dispose` (`ServerLoadService.DisposeAsync`, `SchemaWatch.Dispose`); Neustart für Update, nach Absturz

### Dateien
**Ganz lesen (rund 9.900 Zeilen):**
- `Core/Connections/`: `ActiveConnection` 712, `ReadSession` 583, `ExplorerSession` 406, `SessionOpening` 237, `LoggedErrors` 149, `OwnSession` 140, `ReadSessionData` 127, `ConnectionKeepAlive` 116, `DatabaseException` 82, `DatabaseConnector` 69, `ReconnectPolicy` 68, `SessionWaits` 37, `ConnectLife` 36, `AgentRows` 32, `UnobservedErrors` 30, `AgentDiagnostics` 24
- `Core/Oracle/`: `OracleSession` 526, `.Transactions` 460, `SessionGate` 171, `.Breaks` 122, `OracleErrors` 118, `.Streaming` 71, `OracleConnectionTester` 68, `OracleDatabaseConnector` 62
- `Core/Workspaces/WorkspaceSessions` 275, `Core/Compare/SchemaCompareLoader` 119
- `Core/Quality/`: `QualityReads` 159, `KeySequences` 149, `QualityStore` 149, `CheckedRelations` 61, `QualityDdl` 35, `CheckedColumns` 29, `QualityFilters` 23
- `UI/State/Model/QualityService` 542, `UI/State/Schema/SchemaWatch` 89
- `UI/State/Connections/`: `ServerLoadService` 872, `ConnectionHub` 467, `AutoReconnect` 331, `ConnectActivityLog` 112, `CancelableRun` 41
- `UI/State/Workspaces/`: `WorkspaceLifecycle.Connections` 487, `SessionWatch` 123, `LostWork` 109, `SessionLoss` 44, `WorkspaceLifecycle.Watch` 41, `WorkspaceLifecycle.RowHistory` 18
- `UI/State/Export/`: `BackgroundReads` 232, `BackgroundRuns` 85; `UI/State/Grid/WatchRunner` 256; `UI/State/Tabs/`: `TabWatch` 83, `TabData` 41; `UI/State/Shell/`: `DbCalls` 121, `CancelOffThread` 41
- `UI/Components/Sql/RunProgress` 277, `UI/Components/Shell/`: `SessionStuckStatus` 87, `ConnectionLostBanner` 58, `ConnectionNotReady` 58

**Nur die genannten Member:**
- `UI/State/Schema/SinceLastVisitService` (963): `ConnectionLost`, `CheckAsync` bis `NotChecked` (Z. 85–465), `RememberAsync` (nur Abbruch/Grenzen), `FreshOf`, `ReadAsync` (Z. 570–680), `Forget…`/Aufräumen; `SchemaAfterConnect`
- `UI/Components/Pages/ReportQuality` (Code-Teil und Knöpfe), `ReportPage`: `LoadAsync`-Aufrufe, Korrektur (Z. 480–575), Abbau
- `Core/Workspaces/WorkspaceManager`: `TransactionOf` … `UnlockAsync`, `LockAsync`, `OpenSessions`, `AttachAsync`, `OpenAheadAsync`, `DetachCoreAsync`, `CloseAsync`, `ResetSessionAsync`, `GetDataAsync` … `GetConnectionAsync`
- `Core/Connections/ConnectionManager`: Passwort und Ablehnung (`GetPassword`, `ForgetSessionPassword`, `PasswordWorked`, `LoginRefused`, `AllowLogin`, `RequireLoginAllowed`)
- `UI/State/Workspaces/WorkspaceEditing`: `TryBegin`/`RunAsync`, `HoldsSession`, `IsStuck`, `IsSilent`, `StuckIn`, `CommitAsync`, `RollbackAsync`, `SessionReset`, `Forget`, `RestorePending`
- `UI/State/Workspaces/WorkspaceLifecycle`: `UnlockAsync`, `ResetSessionAsync`, `ResetReads`, `RequestResetSession` …, `CloseWorkspaceAsync`, `LockAsync`, `GuardAsync`; `.TimeTravel`: `PointAsync`, `LimitedAsync`; `.DataDiff`: das Lesen; `.Schema`: `CheckCachedSchemaAsync`
- `UI/State/Shell/ShellController`: `OnHubChanged`, `OnScopeChanged`, `SyncWorkspaces`, Auf- und Abbau; `ShellState`: `Connect`, `RequestPassword`, `OfferReconnect(s)`, `ClearWorkspaces`
- `UI/State/Grid/FkCounts` (welche Session), `UI/State/Schema/SchemaCompareService` (Laden, Abbruch), `UI/Components/Connections/ConnectionDialog` (`TestAsync`, `SaveAsync`), `UI/Components/Grid/FerretGrid` (`IWatchedGrid`), `UI/Components/Pages/ServerLoadPage` (`OnVisibility`, Auf- und Abbau), `UI/Components/Shell/ExportStatus`, `WorkspaceActionsBar`, `LeaveDialog`, `Core/Oracle/OracleDataEditor` (Fehlerausgänge), `Core/Agent/AgentToolbox*` (Aufrufe, Zeitgrenze)
- `App/App.xaml.cs`: Registrierung, `WatchSleep`, `OnExit`, `CloseConnection`, `StartAgain`; `App/Services/MinimizedPage`; `UI/Shell.razor`: `OnLostInBackground`, Abonnement und Abbau
