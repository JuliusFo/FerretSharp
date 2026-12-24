# Tiefen-Review Verbindung: Sessions und stilles VPN 3.83.0 (2026-12-22)

Auftrag des Nutzers (2026-12-22): `/deep-review` mit „Was würdest du vorschlagen?“, dann „Sessions zuerst“ und zu Grenzen, Invarianten und Blickwinkeln „Passt so, starten“. Der Ablauf „Verbindung“ wurde noch nie vollständig gelesen; er ist jetzt geteilt, die Fenster (`connection-windows`) folgen als eigenes Review.

Zuerst entstand eine **Landkarte** (Anhang): 24 Eintrittspunkte, rund 7.700 Zeilen, die jeder Agent lesen konnte. Dann lasen vier parallele Agenten nach Blickwinkel, nur lesend, auf `46ecaa77` (3.83.0 plus Unreleased):
- **CL** – Lebensdauer und Ressourcen
- **CS** – Zustand, Wettläufe, stille Strecke
- **CG** – Anmeldung, Schutz, Sicherheit
- **CT** – Tests, mit einer Mutations-Stichprobe in einer eigenen Kopie

Doppelte Befunde sind zusammengeführt (alle IDs genannt). **Nachgestellt** = ein Test, der nur für das Review existiert, zeigt das falsche Verhalten (rot auf dem heutigen Code; liegt für R13 im Scratchpad). **Gemessen** = gegen einen eigenen Oracle-Container hinter einem Proxy, der verstummt. **Nachgeprüft** = von Hand im Code bestätigt. Sonst gilt die Einschätzung des Agenten.

**Stand:** Entscheidungen des Nutzers am Ende; umgesetzt als R13 (Branch `wp/r13-review-connection-sessions`, Protokoll `docs/work-packages/r13-review-connection-sessions.md`, Release 3.84.0).

Schwere: **S** falsche Daten, Datenverlust, Sicherheitslücke, Hänger, gesperrtes Konto · **M** falsches Verhalten in realistischen Fällen oder klare Wartungslast · **K** Kleinkram.

## Invarianten

| # | Invariante (bestätigt am 2026-12-22) | Ergebnis |
|---|---|---|
| 1 | Jede Session hat genau einen Besitzer, der sie aufgibt | hält nicht: A3, A4, A6, A7, A14 |
| 2 | Eine stille Strecke blockiert nie die UI, jedes Warten endet oder hat einen Ausweg | UI-Thread hält; der Ausweg fehlt: A4, A5, A6 |
| 3 | Eine abgelehnte Anmeldung wird nie ohne den Nutzer wiederholt | hält nicht: **A1**, A10; Rand A18 |
| 4 | Verlust wird gemeldet, offene Arbeit verschwindet nie still | hält nicht: **A2**, A8, A9 |
| 5 | Nichts von einer alten Session erreicht die neue | hält für alles, was durch `SessionGate` läuft; daneben nicht: A3, A4, A15 |
| 6 | Eine neue Session ist nie weniger geschützt als das Profil verlangt | hält auf allen normalen Wegen; nicht A11, Rand A12, A13 |

## Ohne Befund geprüft (Auszug)

- **Öffnen:** `SessionOpening.Race` schließt späte Gewinner und beobachtet späte Fehler; eine späte Ablehnung beendet sofort; nach Abbruch oder Netzfehler des jüngsten Versuchs startet kein weiterer Login. `OwnSession` schließt eine Session, die sich nicht sperren lässt.
- **`SessionGate` und `OracleSession`:** Schließen lässt laufende und wartende Aufrufer sofort los, zurückgelassene Arbeit behält das Gate. Jeder Fehler nach dem Schließen wird zum Abbruch – darum braucht `ReportLost` keine Session-Identität. Doppeltes `DisposeAsync` ist unschädlich, Commit und Rollback laufen abseits des Aufrufers.
- **`ExplorerSession`:** Ersetzen, Schließen während des Öffnens, wartende Aufrufe, gemerkte Ablehnung.
- **`ReadSession`:** `Drop`, `CloseIfIdle`, `Reset` und `Hold` treffen nur die eigene Session (Rand: A14).
- **`AutoReconnect`:** Zustand nur auf dem UI-Thread, genau ein Versuch nach einer Ablehnung im eigenen Lauf.
- **`WorkspaceEditing` nach „Session trennen“:** Alte Läufe erkennen sich als veraltet (Flush, Commit, Rollback).
- **Schutz:** Read-only-Snapshot nach Fehlern, Rollback, Neuverbinden und bei der vorab geöffneten Session. Explorer, Serverlast und Vergleich lesen nur (Ausnahme `EXPLAIN PLAN`, ADR 0012). Nirgends `Kind == Prod` als Schutzfrage.
- **Sicherheit, Quelle bis Senke:** Adresse, Alias und User werden beim Verbinden erneut geprüft bzw. gehen über den Builder; Passwörter stehen in keiner gelesenen Logzeile; Workspace-Namen werden für ACTION bereinigt; Agenten bekommen Netzfehler ohne Server und Port; Links verbinden erst nach dem Dialog.
- **App-Ende:** erst speichern, dann schließen, abseits des Dispatchers und mit Grenzen.

## Teil A – Fehler und Sicherheit

`Core/` = `src/FerretSharp.Core/`, `UI/` = `src/FerretSharp.UI/`.

### Schwer

| # | IDs | Ort | Befund | Sicherheit |
|---|---|---|---|---|
| A1 | CG1 | `Core/Workspaces/WorkspaceSessions.cs:77-91`, `Core/Connections/OwnSession.cs:35-41`; Verstärker `wwwroot/js/grid.js:1385-1387`, `UI/State/Grid/FkCounts.cs:104-111` | **Workspace-Sessions melden sich nach einer Ablehnung bei jedem Zugriff neu an und können das Konto sperren.** `GetOrOpen` öffnet neu, sobald der letzte Versuch gescheitert ist, ohne auf den Grund zu sehen. Ein gespeichertes Passwort bleibt nach ORA-01017 stehen.<br>Ablauf: Die Verbindung ist seit Tagen offen, das Passwort wurde inzwischen woanders geändert. Ein Statement hängt, der Nutzer klickt „Session trennen“. Der Tab lädt alle Grid-Blöcke im Cache neu (bis 40, nacheinander), **jeder Block ist eine Anmeldung**. Zehn genügen beim Oracle-Standard für die Sperre. Ebenso die FK-Zahlen: eine Anmeldung je Beziehung.<br>Die Öffner teilen ihr Wissen auch sonst nicht: Explorer, drei Lese-Sessions und Serverlast ergeben zusammen bis zu fünf weitere Anmeldungen.<br>Vorschlag: ein gemeinsames Gedächtnis im `ConnectionManager` (Profil, abgelehntes Passwort, Fehler), das `OwnSession` vor jeder Anmeldung fragt. Gelöscht durch ein neues Passwort, eine gelungene Anmeldung und ausdrückliches Verbinden (Frage 1). | **nachgestellt** (10 Zugriffe → 10 Anmeldungen); die Kette ab „Session trennen“ nachgeprüft |
| A2 | CS1 | `UI/State/Workspaces/WorkspaceLifecycle.Connections.cs:94-149`, `UI/Components/Shell/ConnectionLostBanner.razor:11-27`, `Ddl/RolloutDialog.razor:379`, `Pages/SchemaDdlDialog.razor:207, 247`, `WorkspaceLifecycle.cs:393` | **„Neu verbinden“ verwirft ausstehende Änderungen, ohne es zu sagen.** Nur die Transaktion ist mit der Verbindung verloren; ausstehende Grid-Änderungen liegen noch im Speicher und gehen erst in `DropLost` weg.<br>• **Banner** (automatisches Neuverbinden aus, der Standard): Es sagt nur „stellt alle Workspaces mit ihren Tabs und Filtern wieder her“. Eine offene Transaktion nennt es nur für den aktiven Workspace.<br>• **Rollout und Schema-DDL** verbinden neu, ohne zu prüfen oder zu fragen; bei Schema-DDL hat der Nutzer das Neuverbinden nicht einmal verlangt.<br>• **Commit unterwegs:** Er endet beim Neuverbinden als stiller Abbruch, das Banner sagt „Änderungen sind weg“ – er kann aber angekommen sein, neu getippte Zeilen stünden doppelt.<br>• **„Trennen“** einer verlorenen Verbindung verwirft ebenso still.<br>Vorschlag: eine gemeinsame Prüfung vor `DropLost` für Banner, Dialoge und Trennen. Gibt es Arbeit in irgendeinem Workspace, fragen und sie nennen; läuft ein Commit, dazusagen, dass sein Ausgang offen ist (Frage 2). | **nachgestellt** (Banner ohne Hinweis; `ReconnectInPlaceAsync` verwirft ohne Frage und ohne Meldung); Commit und Trennen nachgeprüft |

### Mittel

| # | IDs | Ort | Befund | Sicherheit |
|---|---|---|---|---|
| A3 | CL1, CS3 | `UI/State/Connections/ServerLoadService.cs:582-606`, `:446-465`, `:557-564` | **Verlässt man die Serverlast-Seite beim Verbinden, bleibt die Session offen und liest weiter.** `WithinLimitAsync` behandelt nur die Zeitgrenze: Beim Verlassen wird das innere Token entsorgt, bevor der Abbruch es erreicht. Das Öffnen läuft weiter, liest den Grundstand aller Cursor, und niemand schließt die Session – auch nicht beim Trennen oder am Ende der App. Kommt der Nutzer gleich zurück, schreiben zwei Läufe in dieselbe Ansicht.<br>Vorschlag: beim Abbruch denselben Weg wie bei der Zeitgrenze (abbrechen, schließen, Arbeit abwarten); `view.Connection` nur setzen, solange der Lauf der laufende ist. | **nachgestellt** (Öffnen nicht abgebrochen, 3 Lesungen nach dem Verlassen, Session offen) |
| A4 | CL2, CS5 | `Core/Compare/SchemaCompareLoader.cs:85-111`, `UI/State/Schema/SchemaCompareService.cs:475-534`, `SinceLastVisitService.cs:77-113`, `Core/Oracle/OracleConnectionTester.cs:26-28` | **Abbrechen gibt kurzlebige Sessions auf stiller Strecke nicht frei.** Der Aufruf kehrt erst zurück, wenn die Session schließt, und die schließt erst nach dem Aufruf.<br>• **Schema-Vergleich:** Die Seiten drehen weiter. Endet der alte Lauf Minuten später mit ORA-12570, **überschreibt er das Ergebnis des neuen**.<br>• **„Seit dem letzten Besuch“** (startet nach jedem Verbinden von selbst): Weder Trennen noch die Grenze von 5 min wirkt.<br>• **Verbindungstest:** „Abbrechen“ wirkt im Ping nicht.<br>Vorschlag: B2; dazu übernimmt `ReadSidesAsync` Ergebnisse nur vom laufenden Lauf. | **nachgestellt** (alle drei Teile: Loader, Test, Überschreiben) |
| A5 | CS2 | `UI/Components/Sql/RunProgress.razor`, `Core/Oracle/SessionGate.cs:35-46`, `Core/Connections/ReadSession.cs:335-339`, `UI/Components/Grid/TabFooter.razor:158-193`, `WorkspaceLifecycle.cs:76, 219` | **Hinter einem hängenden Lesen erscheint „Session trennen“ nie.** Der Ausweg kommt nur, wenn der abgebrochene Aufruf selbst 5 s weiterläuft.<br>• **Workspace:** Hängt ein Zählen, ein LOB, eine FK-Zahl oder das Sperren/Freischalten, wartet F5 dahinter. „Abbrechen“ beendet nur dieses Warten sofort, das nächste F5 wartet wieder – bis TCP aufgibt.<br>• **Zeitreise, Daten-Diff:** Ein abgebrochenes Lesen kehrt immer sofort zurück, der Ausweg kommt also auch beim ersten Hänger nicht; jedes weitere Lesen wartet hinter ihm.<br>Vorschlag: Die Lese-Session gibt sich nach 5 s ohne Antwort selbst auf (sie hält nichts). Der Workspace merkt sich, seit wann ein abgebrochener Aufruf die Session hält; Grid, Fußzeile und Statusleiste bieten dann „Session trennen …“ an (Frage 3). | **nachgestellt** (Lese-Session: das nächste Lesen kommt nicht dran); Workspace nachgeprüft |
| A6 | CL3 | `Core/Connections/OwnSession.cs:49-58`, Folge `Core/Connections/ActiveConnection.cs:211, 433, 455-463` | **Wird die Strecke direkt nach dem Login still, hängen Trennen und Neuverbinden** – auf schreibgeschützten Profilen, also Prod. Die Session kennt in diesem Moment nur `OwnSession`, und deren `SET TRANSACTION READ ONLY` endet nicht; `CloseAsync` wartet darauf. „Abbrechen“ wirkt nicht. Das Fenster ist kurz (ein Roundtrip).<br>Vorschlag: das Sperren mit dem Token und einer Grenze abwarten, sonst die Session im Hintergrund schließen (B2). | **nachgestellt** |
| A7 | CL4 | `Core/Connections/ActiveConnection.cs:191-199, 354-372, 445-449`, `WorkspaceLifecycle.Connections.cs:51, 84, 106, 128` | **Ein spät startendes Verbinden öffnet Sessions auf einer schon getrennten Verbindung.** `ConnectAsync` läuft per `Task.Run`; startet es erst nach „Trennen“, prüft es nicht, ob die Verbindung noch gebraucht wird. Ihre Sessions schließt niemand mehr. Braucht einen beschäftigten Thread-Pool.<br>Vorschlag: „geschlossen“ merken und unter dem Gate prüfen; `DisposeAsync` nimmt das Gate. | **nachgestellt** (am Aufruf; wie oft es vorkommt, ist offen) |
| A8 | CS6 | `Core/Connections/ConnectionKeepAlive.cs:38-87`, `ActiveConnection.cs:411-427` | **Ein Verlust über das stille VPN wird spät oder gar nicht gemeldet.**<br>• Ein Ping über 30 s wird verlassen; gibt TCP danach auf, hört niemand das Ergebnis.<br>• Die Verbindungen laufen nacheinander: 12 stille brauchen 6 min, bis alle geprüft sind.<br>• `CheckSoon` nach dem Aufwachen fällt aus, wenn schon eine Runde läuft (Verdacht).<br>Vorschlag: das späte Ergebnis weiter beobachten und melden, wenn die Session noch zur Verbindung gehört; Verbindungen nebeneinander prüfen; `CheckSoon` vormerken (Frage 4). | **nachgestellt** (später Verlust ungemeldet; 12 × 30 s); `CheckSoon` Verdacht |
| A9 | CS4 | `UI/State/Connections/AutoReconnect.cs` (`HasWork`), `UI/State/Tabs/CloseTabQuestion.cs` | **Automatisches Neuverbinden verwirft Tabellen-Entwürfe und getippte Formularwerte still.** `HasWork` kennt nur Zeilenänderungen und Transaktion; beim Schließen eines Tabs fragt die App nach beidem. Deine Entscheidung war „nur, wenn dabei nichts verloren geht“.<br>Vorschlag: dieselbe Frage wie beim Schließen (`CloseTabQuestion.For`) je Tab, auch für A2. | **nachgestellt** (Entwurf einer neuen Tabelle weg) |
| A10 | CS7 | `UI/State/Connections/AutoReconnect.cs` (`AttemptAsync`) | **Automatisches Neuverbinden wiederholt eine Anmeldung, die gerade von Hand abgelehnt wurde.** Wartet es nach einem Netzfehler, und der Nutzer verbindet selbst und bekommt ORA-01017, meldet sich der Timer mit dem gespeicherten Passwort noch einmal an. Genau einmal.<br>Vorschlag: im Warten nur fortfahren, wenn `ReconnectPolicy.IsWorthRetrying` für den jetzigen Fehler gilt. | **nachgestellt** |
| A11 | CG2 | `UI/State/Connections/ConnectionTransfer.cs:36-41`, `Components/Connections/ConnectionImportDialog.razor:290-303` | **Ein Import macht eine offene Verbindung zu Prod, die Sessions bleiben ungeschützt, und niemand sagt es.** Überschreibt der Import eine offene Verbindung mit Umgebung Prod und Schreibschutz, zeigt die Liste Prod; offen bleibt sie ohne roten Rahmen, ohne Commit-Rückfrage, mit Werten im Log. Verbindungsdialog und Vorlagen bieten „Neu verbinden“ an, der Import nicht.<br>Vorschlag: `ConnectionTemplates.ToReconnect` → `OfferReconnect` an einer Stelle für alle, die mehrere Profile speichern. | **nachgestellt** (über `SaveManyAsync`; der Dialog nachgeprüft) |

### Klein

| # | IDs | Befund |
|---|---|---|
| A12 | CG3, CL7, CS11 | `WorkspaceManager.cs:125-147`: Scheitert ein Freischalten, während „Session trennen“ schon eine neue Session geöffnet hat, zeigt die App „gesperrt“, die Session ist aber ohne Read-only-Transaktion offen. Die App lehnt Schreiben weiter ab, nur Oracles zweites Netz fehlt. → Im Fehlerfall die jetzige Session verwerfen, wie `LockAsync`. **Nachgestellt.** |
| A13 | CG5 | `ActiveConnection.cs:191-205`: Wird die Umgebung als Produktion markiert, während ein Verbinden auf das Schließen der alten Sessions wartet, überschreibt es das mit dem alten Stand. → Nach dem Gate das gespeicherte Profil nehmen. **Nachgestellt.** |
| A14 | CL6, CT | `ReadSession.cs:207-219, 319-371`: Nach `Reset` während des Öffnens laufen die Login-Versuche weiter, und der Leerlauf-Timer der nächsten Session wird nie gestellt; sie bleibt bis zum nächsten Lesen offen. Dazu vergleicht `:429` das Profil nach Wert, eine Ablehnung von vor dem Neuverbinden kann also die neue Verbindung sperren (Verdacht). → B3. **Nachgestellt** (Timer). |
| A15 | CS8 | `WorkspaceLifecycle.cs` (`CloseWorkspaceAsync`): `Forget` läuft erst nach dem Schließen der Session. Öffnet der Nutzer den Workspace solange wieder und schreibt, verliert der neue Stand seine Schreibhistorie. → `Forget` davor. Nachgeprüft. |
| A16 | CS10 | `ServerLoadService.cs:465-545`: Ein Abbruch, der nicht vom eigenen Token kommt, beendet die Schleife still; die Seite zeigt weiter „Verbindet“ bzw. „Beobachtet“. → Wie einen Datenbankfehler behandeln (Regel in `connections.md`). Nachgeprüft. |
| A17 | CG4 | Auf Prod stehen Fehlertexte der Datenbank im Log statt nur der Codes: `AutoReconnect.cs:101, 179, 207`, `ConnectActivityLog.cs:56`, `SinceLastVisitService.cs:118`, `SchemaCompareService.cs:487`, `WorkspaceLifecycle.Schema.cs:210`. Werte wurden darin nicht gefunden. → `error.LogText(profile.MasksValues)`. Nachgeprüft. |
| A18 | CG6 | `ReconnectPolicy.cs:45-53`: Der Netzbereich ORA-12150…12699 enthält auch Fehler der Authentifizierung und Verschlüsselung (12631, 12638, 12650, 12660). Automatisches Neuverbinden versucht das 10 min lang. → Ausnehmen, Kommentar berichtigen. Bereich nachgeprüft, Bedeutung der Codes aus der Oracle-Doku bestätigen. |
| A19 | CL | `WorkspaceLifecycle.TimeTravel.cs:56-67` (`LimitedAsync`): Wartet eine SCN-Abfrage 30 s nur **hinter** einem Export auf derselben Lese-Session, gibt die Grenze die Session auf und bricht den Export ab. → Vorher `IsBusy` prüfen. Nachgeprüft. |
| A20 | CL | `AutoReconnect.TryNow` in dem Moment, in dem der Timer feuert, startet zwei Versuche (Verdacht; der zweite bricht den ersten ab). |

## Teil B – Struktur und Wiederverwendung

| # | IDs | Vorschlag | Aufwand |
|---|---|---|---|
| B1 | CG1 | **Ein Gedächtnis für abgelehnte Anmeldungen** im `ConnectionManager` statt vier verschiedener (`ExplorerSession._refused`, `ReadSession._refused`, `ServerLoadView.Stopped`, keins bei Workspaces). Behebt A1 und die Summe über alle Öffner. | S–M |
| B2 | CL2, CL3 | **Kurzlebige Sessions über einen Helfer** (`OwnSession.UseAsync`): Arbeit mit Token und Grenze abwarten, sonst im Hintergrund schließen und die zurückgelassene Arbeit beobachten. Für Vergleich, letzten Besuch, Verbindungstest und das Sperren nach dem Login (A4, A6). | S–M |
| B3 | CL6, CS2 | **`ReadSession`: je Session ein Objekt** mit eigenem Token, Lesezähler und „seit wann abgebrochen“. Behebt A5 (Lese-Teil) und A14. | M |
| B4 | CT17 | **Gemeinsame Attrappe „hängende Session“** in `tests/Shared`, die beim Schließen loslässt wie `SessionGate`. Heute antworten Fakes nach dem Schließen weiter, öffnen sofort und ignorieren das Token; Fehler wie A3 bis A6 sind damit unsichtbar. `TestApp` reicht seine Uhr nicht an `ActiveConnection` weiter. | S–M |

## Teil C – Tests

Mutations-Stichprobe: 77 Brüche, je gegen Core.Tests (4540) und UI.Tests (1739). **33 fängt kein Unit-Test**; 7 davon sind unschädlich, weil eine zweite Stelle dasselbe absichert, 26 sind Lücken. Kein Bruch zeigte einen Fehler im heutigen Code. Für 23 Lücken gibt es einen Probetest: grün auf dem heutigen Code, rot mit dem Bruch (Scratchpad, für R13; 22 davon noch einmal gebaut und grün gelaufen, der für `ShellTests` liegt nur als Methode vor).

| # | IDs | Befund / Vorschlag |
|---|---|---|
| C1 | CT1 | **M** „Trennen“ einer **einzelnen** Verbindung: Fällt die Rückfrage nach offener Arbeit weg, merkt es kein Test (`WorkspaceLifecycle.Connections.cs:174`). Getestet sind Gruppe, Löschen, Ändern und Beenden. → Fall „ausstehend, `DisconnectAsync`, `PendingLeave` gesetzt, noch offen“. |
| C2 | CT2 | **M** Der Weg vom Keep-alive zum Banner (`Shell.razor:589`) ist ungetestet. → Fall in `ShellTests`. |
| C3 | CT3 | **M** Serverlast nach abgelehnter Anmeldung: Seite verlassen und wieder zeigen (`ServerLoadService.cs:254`). → `A_refused_login_is_not_tried_again_by_itself` erweitern. |
| C4 | CT4 | **M** Automatisches Neuverbinden nimmt das inzwischen gespeicherte Profil (`:121`); ohne das öffnet ein neu schreibgeschütztes Profil ungeschützt. → Fall in `EnvironmentFlagTests`. |
| C5 | CT5 | **M** Dass `ActiveConnection.AgentReads` immer schreibgeschützt ist, prüft nur ein Test an einer selbst gebauten `ReadSession`. → Fall über die echte Verbindung. |
| C6 | CT6 | **M** Verbinden endet nach dem Login (Abbruch beim Schema-Lesen, unerwarteter Fehler): Ob die Sessions schließen, prüft niemand (`ActiveConnection.cs:254, 283`). → `[Theory]` mit `Schema_load_failure_closes_the_session`. |
| C7 | CT7 | **M** Trennen, während etwas öffnet: ungetestet für Lese-Session, laufendes Verbinden und vorab geöffnete Session. Ohne den Abbruch wartet das Trennen bis 43 s. |
| C8 | CT8 | **M** `ExplorerSession` beim Ersetzen: späte Session nach dem Schließen, zwei wartende Aufrufe teilen eine neue (`:197, :235`). |
| C9 | CT9 | **M** Eine hängende Verbindung darf das Prüfen der anderen nicht beenden (`ConnectionKeepAlive.cs:68`); der Test hat nur eine Verbindung. |
| C10 | CT10 | **M** „Nie auf dem UI-Thread“ beim Verbinden und Abbrechen (`WorkspaceLifecycle.Connections.cs:51`, `ActiveConnection.cs:361`, `WorkspaceSessions.cs:85`). → Tests mit `UiThread`. |
| C11 | CT11 | **M** `ConnectionHub` schließt nebeneinander und am Ende der App überhaupt (`:383, :431`). → `[Theory]` mit zwei hängenden Verbindungen. |
| C12 | CT12–CT15 | **K** Fehlende Asserts und Fälle: verlorene Lese-Session wird geschlossen; Lese-, Agenten- und Watch-Session werden angepingt; Nachzügler der alten Session (`ReadSession.cs:393, 429`, `DropLost` ohne `Forget`, `ExplorerSession.cs:256`, `WorkspaceSessions.cs:222`); 3-s-Grenze beim Beenden mit hängendem Export. |
| C13 | CT16 | **K** `SessionGateTests.Closing_lets_waiting_callers_go_at_once` wartet ohne Grenze: Ein Rückschritt hängt den Lauf 5 min, statt rot zu werden. → `.WaitAsync(Wait.Limit, Ct)`. |
| C14 | – | Regressionstests für A1–A11 und die nachgestellten kleinen Befunde aus den Nachstell-Tests des Reviews. |

### Überflüssig

| # | IDs | Test | Vorschlag | Fängt den Fehler danach |
|---|---|---|---|---|
| C15 | CT | `SessionOpeningTests.A_session_the_open_returned_is_not_closed_at_its_end` | streichen | 18 andere Tests (Gegenprobe gemacht) |

### Mutations-Stichprobe

„–“ = kein Unit-Test fängt den Bruch. Dateien ohne Pfad wie in Teil A; `WL.C` = `WorkspaceLifecycle.Connections.cs`. M44 baute nicht und wurde durch N44 ersetzt. Nicht gebrochen: `OracleSession` und `App.xaml.cs` (kein Unit-Test kommt dorthin). Integrationstests, nur gelesen: `SilentPathExplorerTests` (M09), `SilentPathTransactionTests` (M24), `UnlockAndLobTests` und `SessionTransactionTests` (M52).

| Nr. | Bruch | Ort | Inv. | Gefangen von | Lücke |
|---|---|---|---|---|---|
| M01 | ungenutzter Gewinner bleibt offen | `SessionOpening:158` | 1 | `A_session_winning_as_the_open_ends…` | nein |
| M02 | späte Session bleibt offen | `SessionOpening:184` | 1 | 8 Tests | nein |
| M03 | Sperren scheitert, Session bleibt offen | `OwnSession:56` | 1 | `A_session_that_cannot_be_locked_is_closed…` | nein |
| M04 | Schließen lässt `WatchReads` aus | `ActiveConnection:458` | 1 | `Disconnecting_closes_all_sessions_side_by_side` | nein |
| M05 | nacheinander schließen | `ActiveConnection:457` | 1, 2 | derselbe | nein |
| M06 | Abbruch beim Schema-Lesen schließt nicht | `ActiveConnection:254` | 1 | – | C6 |
| M07 | spät geöffnete Explorer-Session bleibt offen | `ExplorerSession:237` | 1 | – | C8 |
| M08 | `DisposeAsync` ohne Abbruch | `ExplorerSession:278` | 1, 2 | `Closing_returns_at_once…` | nein |
| M09 | `GiveUp` schließt nicht | `ExplorerSession:263` | 1 | `A_call_past_its_limit…` | nein |
| M10 | `DetachAsync` ohne Abbruch | `ReadSession:227` | 1, 2 | – | C7 |
| M11 | `Drop` schließt nicht | `ReadSession:401` | 1 | – | C12 |
| M12 | `Detach` ohne Abbruch | `WorkspaceSessions:67` | 1, 2 | `Detaching_while_a_session_opens…` | nein |
| M13 | verworfene Session bleibt offen | `WorkspaceSessions:228` | 1 | `A_session_that_cannot_be_locked_again…` | nein |
| M14 | `StopAsync` ohne zweites Schließen | `ServerLoadService:458` | 1 | – | nein, doppelt gesichert |
| M15 | `StopAsync` ohne erstes Schließen | `ServerLoadService:455` | 1, 2 | – | nein, doppelt gesichert |
| M16 | nach der Grenze geöffnete Session | `ServerLoadService:560` | 1 | – | nein, `SessionOpening` schließt |
| M17 | App-Ende schließt keine Verbindung | `ConnectionHub:431` | 1 | – | C11 |
| M18 | Hub schließt nacheinander | `ConnectionHub:383` | 2 | – | C11 |
| M19 | Verbindung bleibt bis zum Ende in `Open` | `ConnectionHub:369` | 4 | `Disconnecting_a_group_takes_all…` | nein |
| M20 | Keep-alive ohne Grenze um das Warten | `ConnectionKeepAlive:64` | 2 | `A_ping_that_ignores_its_cancel…` | nein |
| M21 | Runde endet nach dem ersten Hänger | `ConnectionKeepAlive:68` | 2 | – | C9 |
| M22 | Abbrechen auf dem Aufrufer-Thread | `ActiveConnection:361` | 2 | – | C10 |
| M23 | Gate lässt Wartende nicht los | `SessionGate:35` | 2 | hängt | nein (C13) |
| M24 | Gate lässt den Laufenden nicht los | `SessionGate:57` | 2 | `Work_that_ignores_the_cancel…`, hängt | nein (C13) |
| M25 | Lesen wartet trotz Abbruch | `ReadSession:339` | 2 | 3 Tests | nein |
| M26 | Schließen nicht auf dem Pool | `ReadSession:416` | 2 | – | nein, `OracleSession` verlagert selbst |
| M27 | Verbinden auf dem UI-Thread | `WL.C:51` | 2 | – | C10 |
| M28 | Workspace öffnet auf dem Aufrufer-Thread | `WorkspaceSessions:85` | 2 | – | C10 |
| M29 | Beenden mit Export ohne Grenze | `BackgroundReads:191` | 2 | – | C12 |
| M30 | Lese-Sessions nicht angepingt | `ActiveConnection:407` | 4 | – | C12 |
| M31 | Ablehnung beendet das Öffnen nicht | `SessionOpening:204` | 3 | `A_refused_login_answered_past_the_limit…` | nein |
| M32 | Explorer merkt die Ablehnung nicht | `ExplorerSession:229` | 3 | `When_no_new_session_opens…` | nein |
| M33 | Lese-Session merkt sie nicht | `ReadSession:431` | 3 | `A_refused_login_is_not_tried_again_until…` | nein |
| M34 | ORA-01017 vergisst das Passwort nicht | `OwnSession:39` | 3 | `A_wrong_typed_password_is_forgotten…` | nein |
| M35 | dasselbe beim Verbinden | `ActiveConnection:271` | 3 | `Wrong_password_for_this_run…` | nein |
| M36 | Serverlast versucht weiter | `ServerLoadService:523` | 3 | `A_refused_login_is_not_tried_again_by_itself` | nein |
| M37 | `IsWorthRetrying` immer wahr | `ReconnectPolicy:39` | 3 | `Stops_on_everything_else` | nein |
| M38 | `AutoReconnect` fragt sie nicht | `AutoReconnect:193` | 3 | `A_refused_login_is_not_tried_again` | nein |
| M39 | `Check` ohne `HasWork` | `AutoReconnect:93` | 4 | – | nein, `AttemptAsync` prüft |
| M40 | `AttemptAsync` ohne `HasWork` | `AutoReconnect:141` | 4 | `Work_typed_while_holding…` | nein |
| M41 | `SessionReset` ersetzt den Schreibzustand nicht | `WorkspaceEditing:666` | 5 | 5 Tests | nein |
| M42 | `SessionReset` ohne `RestorePending` | `WorkspaceEditing:673` | 4 | `Giving_up_the_session…` | nein |
| M43 | „Trennen“ ohne Rückfrage | `WL.C:175` | 4 | – | C1 |
| M45 | Netzfehler gilt nicht als Verlust | `ExplorerSession:222` | 4 | `When_no_new_session_opens…` | nein |
| M46 | `BeginReconnect` setzt den Status nicht | `ActiveConnection:182` | 5 | `Beginning_to_reconnect_removes…` | nein |
| M47 | `ReportLost` ohne `IsConnected` | `ActiveConnection:156` | 5 | `Lost_session_is_ignored…` | nein |
| M48 | `GiveUp` trifft die neue Session | `ExplorerSession:256` | 1, 5 | – | C12 |
| M49 | `Drop` trifft die neue Session | `ReadSession:393` | 5 | – | C12 |
| M50 | alte Ablehnung sperrt neue Verbindung | `ReadSession:429` | 5 | – | C12 |
| M51 | `IsCurrent` nach dem Versuch fehlt | `AutoReconnect:171` | 5 | – | nein, der nächste Versuch prüft |
| M52 | Workspace-Session ohne Read-only | `WorkspaceSessions:262` | 6 | 4 Tests | nein |
| M53 | Agenten-Session nicht immer read-only | `ActiveConnection:127` | 6 | – | C5 |
| M54 | Lese-Session ignoriert das Profil | `ReadSession:423` | 6 | `On_a_read_only_profile…` | nein |
| M55 | Trennen lässt die Freischaltung stehen | `WorkspaceSessions:70` | 6 | `Disconnecting_or_closing_the_workspace_locks…` | nein |
| M56 | Freischalten nimmt die Marke nicht zurück | `WorkspaceManager:140` | 6 | `A_failed_unlock_leaves…` | nein |
| M57 | nicht sperrbare Session bleibt in Benutzung | `WorkspaceSessions:222` | 6 | `A_session_that_cannot_be_locked_again…` | nein |
| M58 | ungeschützte Session wird benutzt | `OwnSession:54` | 6 | `A_session_that_cannot_be_locked_is_closed…` | nein |
| M59 | Aufruf meldet den Verlust nicht | `DbCalls:63` | 4 | `Lost_session_of_a_background_connection…` | nein |
| N01 | `Attach` ersetzt die Lebensdauer der Vorab-Session | `WorkspaceSessions:27` | 1, 2 | – | C7 |
| N02 | Vergleich schließt die Session nicht | `SchemaCompareLoader:86` | 1 | `Sides_of_one_connection_share…` | nein |
| N03 | Verbindungstest schließt nicht | `OracleConnectionTester:26` | 1 | `A_hanging_open_is_tried_again…` | nein |
| N04 | unerwarteter Fehler schließt nicht | `ActiveConnection:283` | 1 | – | C6 |
| N05 | Trennen bricht das Verbinden nicht ab | `ActiveConnection:432` | 1, 2 | – | C7 |
| N06 | automatisch neu mit altem Profil | `WL.C:121` | 6 | – | C4 |
| N07 | Versuch trotz laufender Arbeit | `AutoReconnect:150` | 4 | `Waits_while_a_write_holds…` | nein |
| N08 | zurückgelassene Arbeit gibt das Gate frei | `SessionGate:63` | 2, 5 | `Work_that_ignores_the_cancel…` | nein |
| N09 | weiterer Versuch nach Netzfehler | `SessionOpening:147` | 3 | `After_the_latest_attempt_failed…` | nein |
| N10 | Seite erneut zeigen meldet neu an | `ServerLoadService:254` | 3 | – | C3 |
| N11 | `DropLost` ohne `Forget` | `WL.C:141` | 5 | – | C12 |
| N12 | „Session trennen“ fragt nie | `WorkspaceLifecycle:277` | 4 | `A_hanging_commit_can_be_given_up…` | nein |
| N13 | alter Lesevorgang fasst neue Session an | `ReadSession:352` | 5 | – | nein, `CloseIfIdle` prüft |
| N14 | `LockAsync` verwirft eine fremde Session | `WorkspaceSessions:222` | 5 | – | C12 |
| N15 | Haken „Produktion“ wirkt nicht sofort | `ActiveConnection:540` | 6 | `The_flag_set_applies…` | nein |
| N16 | Neuverbinden nach Änderung ohne Rückfrage | `WL.C:163` | 4 | `Reconnecting_after_an_edit_asks…` | nein |
| N17 | Serverlast schließt beim Verlassen gar nicht | `ServerLoadService:455, 458` | 1 | `The_shown_page_looks…` | nein |
| N18 | zwei Aufrufe öffnen zwei Sessions | `ExplorerSession:197` | 1 | – | C8 |
| N44 | Keep-alive-Verlust nicht gemeldet | `Shell.razor:591` | 4 | – | C2 |

## Teil D – Doku und Regeln

| # | IDs | Befund / Vorschlag |
|---|---|---|
| D1 | A1 | ADR 0005 („Ein fehlgeschlagenes Öffnen wird nicht gecacht“): Nachtrag, dass eine abgelehnte Anmeldung gemerkt wird. `connections.md`: der Absatz über eigene Schleifen verweist auf das gemeinsame Gedächtnis. |
| D2 | A4, A6 | `connections.md`: Wer eine kurzlebige Session öffnet, wartet ihre Arbeit mit Token und Grenze ab und schließt sie sonst im Hintergrund – `await using` allein hängt mit. |
| D3 | A2, A9 | `small-auto-reconnect.md` nennt das Verwerfen beim Neuverbinden, die Oberfläche nicht. Nach dem Fix `docs/architecture.md` 1.2 nachziehen. |
| D4 | A11 | `connections.md` nennt die Pflicht zu `OfferReconnect` schon; nach dem Fix auf die eine Stelle verweisen. |
| D5 | B4 | `.claude/rules/tests.md`: Attrappen einer Session lassen beim Schließen los und beachten das Token beim Öffnen. |

## Nicht bestätigt

- **CL5 – viele stille Sessions blockieren den Thread-Pool:** 36 Sessions in Read-only-Transaktion auf stiller Strecke gleichzeitig geschlossen. Neue Arbeit wartete höchstens 1,0 s, mit 32 wie mit 8 Kernen; nach 10,2 bzw. 10,7 s waren alle freigegeben. Vor dem Schließen hatte der Pool schon 38 Threads, ein kalter Pool ist nicht gemessen.
- **CS9 – Abbrechen eines Öffnens friert die UI ein:** Der Abbruch kehrt nach 0 ms zurück. ODP.NET beachtet ihn nicht, das Öffnen endet erst mit seiner eigenen Grenze (ORA-50000 nach 15 s) – wie in `connections.md` beschrieben. Gemessen für eine Strecke, die von Anfang an still ist.

## Fragen an den Nutzer

1. **A1 – Weg zurück nach einer Ablehnung:** Nach ORA-01017, gesperrtem Konto oder abgelaufenem Passwort meldet sich keine Session dieser Verbindung mehr an, bis du ein neues Passwort speicherst oder ausdrücklich „Neu verbinden“ bzw. „Verbinden“ klickst. Einverstanden?
2. **A2 – „Neu verbinden“ mit ausstehenden Änderungen:** Vorschlag: fragen und die Änderungen je Workspace nennen („Verwerfen und neu verbinden“ / „Abbrechen“). Die Alternative, sie über das Neuverbinden zu retten, wäre ein eigenes Paket – ins Backlog?
3. **A5 – Hängendes Lesen:** Die Lese-Session (Zeitreise, Daten-Diff) gibt sich nach 5 s ohne Antwort auf einen Abbruch ohne Rückfrage auf. Beim Workspace erscheint „Session trennen …“ mit der üblichen Rückfrage. Einverstanden?
4. **A8 – Keep-alive:** Alle Verbindungen nebeneinander prüfen statt nacheinander (je Verbindung weiter eine Session nach der anderen). Bei 12 Verbindungen sind das bis zu 12 Pings zugleich. Einverstanden?
5. **Umfang:** Alles (Teil A bis D) in **einem** Paket R13, Branch `wp/r13-review-connection-sessions`, Release zusammen mit WP-119 als 3.84.0? Oder A1 und A2 vorab als Patch 3.83.1?

## Entscheidungen des Nutzers (2026-12-22)

„Vorschläge übernehmen“:
1. **A1** – Nach einer abgelehnten Anmeldung meldet sich keine Session der Verbindung mehr an, bis der Nutzer ein neues Passwort speichert oder eingibt oder ausdrücklich verbindet.
2. **A2** – „Neu verbinden“ mit ausstehenden Änderungen fragt vorher und nennt sie. Sie über das Neuverbinden zu retten, steht im Backlog.
3. **A5** – Die Lese-Session gibt sich nach 5 s ohne Antwort auf einen Abbruch selbst auf; beim Workspace erscheint „Session trennen …“ mit der üblichen Rückfrage.
4. **A8** – Der Keep-alive prüft alle Verbindungen nebeneinander.
5. **Umfang** – Alles (Teil A bis D) in **einem** Paket R13; Release zusammen mit WP-119 als 3.84.0.

Für alle übrigen Punkte gelten die Vorschläge oben. Verdachtsfälle werden vor einer Änderung nachgestellt; was sich nicht bestätigt, kommt mit Begründung ins Protokoll.

## Anhang – Landkarte (Snapshot 46ecaa77)

Nach den Hinweisen der Agenten ergänzt. Pfade: `Core/` = `src/FerretSharp.Core/`, `UI/` = `src/FerretSharp.UI/`, `App/` = `src/FerretSharp.App/`.

### Träger und ihre Zustände

| Typ | Rolle | Zustände |
|---|---|---|
| `SessionOpening` / `Race` (`Core/Connections/SessionOpening.cs`) | bis zu 5 Versuche (5, 5, 8, 10, 15 s), der erste gewinnt | läuft → Gewinner / Ablehnung / Netzfehler / abgelaufen / abgebrochen; späte Sessions schließen |
| `OwnSession` | Session neben der Hauptsession: Passwort, `SessionOpening`, ORA-01017 → Passwort vergessen, Read-only auf Wunsch | – |
| `OracleSession` + `SessionGate` (`Core/Oracle/`) | eine Connection, ein Aufrufer zur Zeit; Abbruch über Pool-Thread | offen → belegt → schließend (`BeginCloseAsync`) → geschlossen, mit zurückgelassener Arbeit; Transaktion: keine / ReadOnly / ReadWrite |
| `ActiveConnection` | eine Verbindung: Explorer, drei `ReadSession`, `WorkspaceManager`; `_gate` serialisiert Verbinden/Trennen | Disconnected → Connecting → Connected (`Lost` gesetzt/leer) / Failed |
| `ExplorerSession` | Dictionary-Aufrufe mit Grenze, ersetzt sich selbst | Current / aufgegeben (null) / öffnet / abgelehnt (`_refused`) / geschlossen |
| `ReadSession` (×3: `Reads`, `AgentReads`, `WatchReads`) | öffnet bei Bedarf, schließt nach 5 min bzw. letztem Hold | nicht verbunden / zu / öffnet / offen (Zähler `_reads`, `_holds`, `_closeAfterReads`) / abgelehnt |
| `WorkspaceSessions` / `WorkspaceManager` | je Workspace eine Session, Freischaltung nur im Speicher | nicht angehängt / vorab geöffnet / angehängt; Session: keine / öffnet / offen / gescheitert; gesperrt / freigeschaltet |
| `ServerLoadService` / `ServerLoadView` | eigene Schleife mit eigener Session, eine Seite zur Zeit | Idle / Connecting / Baseline / FullRead / Watching / Failed / Unavailable; `Paused`, `Stopped` |
| `SchemaCompareLoader` | eine Session je Verbindung und Lauf | – |
| `OracleConnectionTester` | Testen im Verbindungsdialog | – |
| `ConnectionKeepAlive` | alle 2 min ein Ping, 5 s nach dem Aufwachen | läuft / übersprungen |
| `AutoReconnect` / `ReconnectRun` | verlorene Verbindung selbst neu verbinden | Holding / Connecting / Waiting |
| `BackgroundReads` | Lesen im Hintergrund, Ausweg nach `CancelGrace` | läuft / abgebrochen (`CancelledAt`) / hängt / beendet |
| `ConnectionHub` / `ConnectionScope` | offene Verbindungen, Schließen nebeneinander | offen / entfernt, schließt noch |

### Eintrittspunkte

**Öffnen**
- **E1 Verbinden durch den Nutzer:** Verbindungsseite, Umschalter, Menü, Tastenkürzel, Vorlage (`TemplateConnectDialog`), Passwortdialog, „Nochmal versuchen“ (`ConnectionNotReady`), Link (`ShellController`, `LinkOpenDialog`), Seiten (`AppStatementsPage`, `SchemaComparePage`, `SchemaDdlDialog`, `TableMenuBody`, `AddColumnsMenuItems`), gemerktes Fenster und Übergabe (`ConnectInRememberedWindow`, `HandOverLink`) → `ShellState.Connect` → `ConnectRequested` → `WorkspaceLifecycle.ConnectAsync` (`.Connections.cs:18`) → `window.Show` → `Task.Run(ActiveConnection.ConnectAsync)` (`ActiveConnection.cs:191`) → `_gate` → `CloseAsync` der alten Sessions → `SessionOpening.OpenAsync` → `OracleDatabaseConnector` → `OracleSession.OpenAsync` → `ExplorerSession` → `WorkspaceManager.OpenAheadAsync` → Schema → `AttachAsync` → `ReadSession.Attach` ×3 → `Connected`.
- **E2 Verbinden im Hintergrund:** Rollout (`RolloutDialog.razor:457`) → `ConnectInBackgroundAsync` → wie E1 ohne Anzeigen.
- **E3 Verbinden abbrechen:** `ConnectionNotReady` „Abbrechen“ → `CancelPendingConnect` → Token auf dem Pool → `SessionOpening` endet, `Race.End`.
- **E4 Workspace-Session:** vorab (`OpenAheadAsync`) oder beim ersten Zugriff (`GetDataAsync`/`GetEditorAsync` → `GetConnectionAsync` → `WorkspaceSessions.GetOrOpen` → `OwnSession`, Read-only je Profil und Freischaltung). Auslöser vieler Zugriffe: Neuladen aller Grid-Blöcke (`ReloadTableTabs`), FK-Zahlen (`FkJumpSection`, `RowFormPanel`, `ResultFormPanel`), Rollout-Zählungen, Audit-Markierung, LOB-Dialog, Schlüssel-Zählung.
- **E5 Lese-Session `Reads`:** Daten-Diff, Zeitreise, SCN-Abfragen, FK-Zahlen (`TabData.GetAsync`, `WorkspaceLifecycle.TimeTravel/.DataDiff`, `FkCounts`) → `ReadSession.ReadOnSessionAsync` → `OwnSession`.
- **E6 Beobachten `WatchReads`:** `WorkspaceLifecycle.StartWatch` → `TableTab.StartWatch` (`Hold`) → `WatchRunner`/`FerretGrid` (`ReadInNewSnapshotAsync`, `GiveUpSession`) → Ende des Halts schließt.
- **E7 Agenten `AgentReads`:** MCP-Werkzeug → `AgentToolbox` → `AgentRows`/`AgentDiagnostics` → `ReadInTurnAsync` → `ReadSession`.
- **E8 Serverlast:** `ServerLoadPage` → `ShowAsync`/`RefreshAsync` → `RunAsync` (Schleife, 30 s) → `WithinLimitAsync` → `OwnSession`; dazu `LoadSinceLoadAsync`, `SelectAsync`.
- **E9 Schema-Vergleich und „Seit dem letzten Besuch“:** `SchemaCompareService`, `SinceLastVisitService` (5 min Grenze, startet nach jedem Verbinden von selbst) → `SchemaCompareLoader.LoadAsync` → `OwnSession`.
- **E10 Verbindungstest:** `ConnectionDialog.TestAsync` → `CancelableRun` → `OracleConnectionTester` → `SessionOpening`.

**Benutzen, Abbrechen, Verlust**
- **E11 Dictionary-Aufruf:** `ActiveConnection.Schema`/`SchemaCache` → `ExplorerSession.Reader` → `RunAsync` (60 s, dann Abbruch, 5 s Gnade, `GiveUp`, neue Session über `SessionAsync`). Auch `SessionWatch` (alle 2 s) und Sperrhalter.
- **E12 Statement abbrechen:** Token (UI) → `OracleSession.RunAsync` → `CancelInBackground` → `CommandTrace.Cancel` → `OracleCommand.Cancel`.
- **E13 „Session trennen“:** `RunProgress`, Statusleiste (`WorkspaceActionsBar`, `ExportStatus`), Verlassen-Dialog → `RequestResetSession` (Rückfrage, außer nur Rollback) → `ResetSessionAsync` → `WorkspaceManager.ResetSessionAsync` (`Drop`) → `WorkspaceEditing.SessionReset`. Für Lese-/Watch-Session: `ResetReads`, `ResetWatchReads`, `RequestResetRestore`, `BackgroundRead.ResetSession`; ohne Nutzer `LimitedAsync` (30 s, Zeitreise).
- **E14 Verlust durch Aufruf:** `DbCalls.CallDbAsync` fängt `DatabaseException` → `ActiveConnection.ReportLost` → Banner; `ReadSession.Drop`; `ExplorerSession` meldet Netzfehler beim Ersetzen als Verlust. Aufrufer ohne `RunDbAsync` (Hintergrundarbeit, `SchemaCache`) prüfen.
- **E15 Verlust durch Keep-alive:** Timer, Aufwachen (`App.xaml.cs` `WatchSleep` → `CheckSoon`) → `TickAsync` → `PingIdleSessionsAsync` → `ConnectionLost` → `Shell.razor` `OnKeepAliveLost` → `ReportLost`.
- **E16 Commit, Rollback, Savepoint über stille Strecke:** `WorkspaceEditing` → `OracleDataEditor` → `OracleSession.Transactions` (`OffCaller`), `IsStuck` nach 5 s → E13.

**Neu verbinden**
- **E17 Banner „Neu verbinden“:** `Lifecycle.Reconnect` → `DropLost` (`Forget`, `SaveTabs`, `BeginReconnect`, `ClearWorkspaces`) → `ConnectAsync`.
- **E18 Automatisch:** `ShellController.OnScopeChanged` → `AutoReconnect.Check` → `AttemptAsync` → `ReconnectInPlaceAsync`; `TryNow`, `Stop`. Auch aus `RolloutDialog.razor:379`, `SchemaDdlDialog.razor:207, 247` (dort ohne `AutoReconnect`).
- **E19 Nach Profiländerung** (Dialog, Vorlage, Umgebungen; **nicht** der Import, A11): `ShellState.OfferReconnect` → `DialogHost` → `ReconnectChangedAsync` → `GuardAsync` → `DisconnectCoreAsync` → `ConnectAsync`.

**Schließen**
- **E20 Trennen:** Menü, Umschalter, Statusleiste, Banner, Gruppe (`DisconnectAllAsync`), Verbindung löschen → `GuardAsync` → `DisconnectCoreAsync` → `ConnectionHub.CloseAsync` → `ConnectionScope.DisposeAsync` → `ActiveConnection.DisconnectAsync` → `CloseAsync` (alle nebeneinander) → `OracleSession.DisposeAsync`; danach `_scope.DisposeAsync` → `ActiveConnection.DisposeAsync`.
- **E21 Workspace schließen:** `CloseWorkspaceAsync` → `WorkspaceManager.CloseAsync` → `Remove` → `CloseAsync`.
- **E22 Sperren und Freischalten:** `WorkspaceManager.LockAsync`/`UnlockAsync`; eine nicht sperrbare Session wird verworfen. Auch über `RolloutService.LockAgainAsync`. Umbenennen: `SetActionAsync` ohne Token.
- **E23 Leerlauf:** `ReadSession.CloseIfIdle` (5 min), Ende des letzten Halts, Verlassen der Serverlast-Seite (`HideAsync`).
- **E24 Ende der App:** `App.OnExit` → `CloseConnection` (`hub.DisposeAsync`, 5 s) → `host.StopAsync`/`Dispose` (8 s, darin `ServerLoadService.DisposeAsync`); auch Neustart für ein Update und nach Absturz (`StartAgain`).

### Dateien

**Ganz lesen (rund 7.700 Zeilen):**
- `Core/Connections/`: `ActiveConnection` 562, `ReadSession` 438, `ExplorerSession` 417, `SessionOpening` 237, `LoggedErrors` 149, `ConnectionKeepAlive` 88, `ReadSessionData` 80, `DatabaseException` 76, `DatabaseConnector` 63, `OwnSession` 60, `ReconnectPolicy` 54, `AgentRows` 32, `SessionWaits` 31, `AgentDiagnostics` 24, `IConnectionTester` 16
- `Core/Oracle/`: `OracleSession` 543, `.Transactions` 459, `.Breaks` 122, `.Streaming` 71, `SessionGate` 113, `OracleErrors` 105, `OracleConnectionTester` 64, `OracleDatabaseConnector` 60
- `Core/Workspaces/WorkspaceSessions` 263, `Core/Compare/SchemaCompareLoader` 113
- `UI/State/Connections/`: `ServerLoadService` 669, `ConnectionHub` 449, `AutoReconnect` 246, `ConnectActivityLog` 105, `AgentConnections` 69, `CancelableRun` 41
- `UI/State/Workspaces/`: `WorkspaceLifecycle.Connections` 319, `SessionWatch` 113, `WorkspaceLifecycle.Watch` 41, `SessionLoss`
- `UI/State/Export/`: `BackgroundReads` 198, `BackgroundRuns` 84; `UI/State/Tabs/`: `TabWatch` 83, `TabData` 41; `UI/State/Shell/DbCalls` 114
- `UI/Components/`: `Sql/RunProgress` 266, `Shell/ExportStatus` 107, `Shell/WorkspaceActionsBar` 90, `Shell/LeaveDialog` 78, `Shell/ConnectionNotReady` 58, `Shell/ConnectionLostBanner` 54, `Connections/TemplateConnectDialog` 119, `Connections/PasswordDialog` 84, `Connections/ConnectProgress` 68, `Connections/ReconnectWaiting` 46, `Connections/ReconnectCountdown` 20

**Nur die genannten Member:**
- `Core/Workspaces/WorkspaceManager`: `TransactionOf` … `UnlockAsync`, `LockAsync`, `OpenSessions`, `AttachAsync`, `OpenAheadAsync`, `DetachCoreAsync`, `CloseAsync`, `ResetSessionAsync`, `GetDataAsync` … `GetConnectionAsync`
- `Core/Connections/ConnectionManager`: `GetPassword`, `HasPassword`, `ForgetSessionPassword`, `PasswordWorked` und was Passwörter eines Laufs hält
- `UI/State/Workspaces/WorkspaceEditing`: `TryBegin`/`RunAsync`, `HoldsSession`, `IsStuck`, `StuckIn`, `OnlyRollingBack`, `RollingBackAll`, `CommitAsync`, `RollbackAsync`, `SessionReset`, `Forget`, `RestorePending`
- `UI/State/Workspaces/WorkspaceLifecycle`: `UnlockAsync`, `ResetSessionAsync`, `ResetReads`, `RequestResetRestore`, `CloseWorkspaceAsync`, `LockAsync`, `RequestResetSession` … `ConfirmResetAsync`, `GuardAsync`; `.TimeTravel`: `PointAsync`, `LimitedAsync`, `RestoreAsync` (nur das Lesen)
- `UI/State/Shell/ShellController`: `OnHubChanged`, `OnScopeChanged`, `SyncWorkspaces`, Aufbau und Abbau; `UI/State/Shell/ShellState`: `Connect`, `RequestPassword`, `OfferReconnect`, `ClearWorkspaces`
- `UI/State/Schema/SinceLastVisitService` (Öffnen, Grenze, Abbruch), `SchemaCompareService` (Laden, Abbruch); `UI/Components/Connections/ConnectionDialog` (`TestAsync`, `SaveAsync`); `UI/Components/Grid/FerretGrid` (`IWatchedGrid`, Zeile 1280 ff.) mit `WatchRunner`; `Core/Oracle/OracleDataEditor` (Fehlerausgänge); `Core/Agent/AgentToolbox*` (Aufrufe von `AgentRows`/`AgentDiagnostics`, Zeitgrenze)
- `App/App.xaml.cs`: Registrierung, `WatchSleep`, `OnExit`, `CloseConnection`, `StartAgain`; `UI/Shell.razor`: `OnKeepAliveLost`, Abonnement und Abbau
