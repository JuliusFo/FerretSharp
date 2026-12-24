# R13 Fehler, Struktur, Tests und Doku nach dem Tiefen-Review der Sessions → Release 3.84.0
Teil A bis D des Tiefen-Reviews (`docs/reviews/review-3.83.0-connection-sessions.md`) in **einem** Paket, Release zusammen mit WP-119 (Entscheidung 5 des Nutzers, 2026-12-22: „Vorschläge übernehmen“). Branch `wp/r13-review-connection-sessions` mit dem Review vorne, 2026-12-22. Gebaut in einer Session ohne weitere Agenten.

## Teil A – Fehler und Sicherheit
- **A1/B1 (nachgestellt, Entscheidung 1):** Der `ConnectionManager` merkt sich eine abgelehnte Anmeldung je Verbindung (Adresse, User, Fehler). `OwnSession` fragt vor jedem Login und wirft `LoginRefusedBeforeException` mit dem Code der Ablehnung. Gelöscht durch ein neues Passwort, eine gelungene Anmeldung und „Verbinden“ des Nutzers; das automatische Neuverbinden (`byUser: false`) löscht nichts. Die eigenen Gedächtnisse von `ExplorerSession` und `ReadSession` sind weg, die Serverlast behält nur ihr Anhalten der Schleife: „Aktualisieren“ meldet sich nach einer Ablehnung nicht mehr an.
  - **Sichtbar:** Eine Lese-Session merkt sich nur noch abgelehnte Anmeldungen, nicht mehr jeden anderen Fehler beim Öffnen (ORA-02391 galt bis zum nächsten Verbinden).
- **A2 (nachgestellt, Entscheidung 2):** `LostWork` sammelt, was eine verlorene Verbindung noch hält (ausstehend, geschrieben, Entwürfe, getippte Werte, Commit unterwegs). „Neu verbinden“ im Banner und in den Dialogen (Rollout, Schema-DDL), „Trennen“, Löschen und das Schließen eines Workspaces nennen es und fragen (`WorkspaceLifecycle.ConfirmDrop`). Kommt die Verbindung vor der Antwort zurück, passiert nichts. Der Banner sagt es vorher und nennt eine verlorene Transaktion auch in einem Workspace, der nicht der aktive ist.
  - **Nicht geändert:** Das Beenden der App fragt für verlorene Verbindungen weiter nicht (`Work_of_a_lost_connection_does_not_block_exiting` hält das fest; gehört zu `connection-windows`, Backlog).
- **A3 (nachgestellt):** `WithinLimitAsync` geht beim Verlassen der Seite denselben Weg wie bei der Zeitgrenze: abbrechen, schließen, die Arbeit abwarten, noch einmal schließen.
- **A4/B2 (nachgestellt):** `OwnSession.UseAsync` für Vergleich, letzten Besuch und Verbindungstest: Ein Abbruch endet sofort, die Session schließt im Hintergrund. `SideState.Run` hält fest, welcher Lauf eine Seite lädt; ein abgebrochener schreibt nichts mehr hinein.
- **A5/B3 (nachgestellt, Entscheidung 3):**
  - **Lese-Session:** je Session ein `Lease` (Öffnen, Lesezähler, Leerlauf-Timer). Ein abgebrochenes Lesen, das in `CancelGrace` nicht endet, gibt sie auf; eines, das nur wartete, nicht.
  - **Workspace:** `OracleSession.CancelUnansweredSince` sagt, seit wann ein abgebrochener Aufruf die Session hält. `WorkspaceEditing.StuckIn` zählt es mit, `SessionStuckStatus` (Statusleiste, alle 2 s) und `RunProgress` bieten „Session trennen …“ an. Sperren und Freischalten laufen als `WorkKind.Lock` und zählen nach 5 s als Hänger. Die Fußzeile lässt ein abgebrochenes Zählen sofort los.
- **A6 (nachgestellt):** Das Sperren direkt nach dem Login hat eine Grenze (`SessionWaits.LockLimit`, 15 s – Vorschlag, nicht bestätigt) und beachtet den Abbruch.
- **A7 (nachgestellt):** Eine entsorgte `ActiveConnection` verbindet nicht mehr; `DisposeAsync` wartet am Gate auf ein laufendes Verbinden.
- **A8 (nachgestellt, Entscheidung 4):** Der Keep-alive prüft alle Verbindungen nebeneinander, jede auf dem Pool. Ein verlassener Ping meldet seinen Verlust später, solange dieselbe Verbindung steht. `CheckSoon` während einer Runde hängt eine an.
- **A9 (nachgestellt):** `AutoReconnect.HasWork` zählt Entwürfe und getippte Werte mit.
- **A10 (nachgestellt):** Nach einer Pause verbindet es nur, wenn der jetzige Fehler noch ein Netzfehler ist.
- **A11 (nachgestellt):** Der Import bietet „Neu verbinden“ an, wenn er eine offene Verbindung strenger macht (`ShellState.OfferReconnects`, auch für Vorlagen).
- **A12 (nachgestellt):** Ein gescheitertes Freischalten verwirft eine Session ohne Read-only-Transaktion.
- **A13 (nachgestellt):** Nach dem Warten auf das Schließen gilt das gespeicherte Profil; `UseSaved` und das Ende des Verbindens teilen sich eine Sperre.
- **A14 (nachgestellt):** mit B3 erledigt; `Reset` beendet auch das Öffnen. Der Profilvergleich nach Wert ist mit dem eigenen Gedächtnis entfallen.
- **A15:** `Forget` läuft vor dem Schließen der Session.
- **A16:** Ein fremder Abbruch zeigt „Die Datenbank hat den Blick … abgebrochen“, die Schleife läuft weiter.
- **A17:** Auf Prod nur Codes im Log (`AutoReconnect`, Öffnen-Versuche, Vergleich, letzter Besuch, Schema-Prüfung). Eine Vergleichsseite, deren Profil fehlt, gilt als Prod.
- **A18:** ORA-12631, 12638, 12649, 12650 und 12660 gelten nicht mehr als Netzfehler. Aus Oracles Fehlertexten, nicht gemessen; welche Codes zählen, ist ein Vorschlag (nicht bestätigt).
- **A19:** `LimitedAsync` gibt die Lese-Session nicht mehr selbst auf; hängt die Abfrage, tut es die Session (A5).
- **A20 (nachgestellt):** „Jetzt versuchen“ neben dem Timer startet nur noch einen Versuch.

## Teil B – Struktur
B1 bis B3 siehe oben. **B4 – anders als vorgeschlagen:** keine gemeinsame Attrappe „hängende Session“. Jeder Test hängt an einer anderen Stelle (Öffnen, Sperren, Lesen, Schließen); eine Attrappe für alle wäre ein zweites `SessionGate`. Stattdessen: `TestApp.Time` ist jetzt auch die Uhr der Verbindungen, `TestApp` hält Schließen, Freischalten und Zählen an (`OnClose`, `HangUnlock`, `OnCount`, `SilentSince`), im Core nehmen die Tests `SessionGate` selbst. Regel in `tests.md`.

## Teil C – Tests
- **C1–C12:** `SessionLifetimeTests` (Core), `LostWorkTests`, `SilentSessionTests`, `HubSessionsTests`, `ConnectionLostBannerTests`, `SessionStuckStatusTests`, `ConnectionImportDialogTests` und Fälle in `AutoReconnectTests`, `ServerLoadServiceTests`, `SchemaCompareServiceTests`, `ShellTests`, `TabFooterTests`. Grundlage waren die 18 Nachstell-Tests und 23 Probetests des Reviews.
  - **C9** steckt in „zwölf stille Verbindungen“ (A8).
  - **Nicht ergänzt aus C12:** `ExplorerSession.GiveUp` und `WorkspaceSessions.LockAsync` für die eigene Session – `SessionGate` macht aus einem Nachzügler einen Abbruch, der Fall ließe sich nur mit einem Fake nachstellen, der anders reagiert als die echte Session. Der Fall zu `ReadSession.cs:429` ist mit der Stelle entfallen.
  - **Offen aus C10:** `WorkspaceSessions.GetOrOpen` auf dem Pool hat weiter keinen eigenen Test.
- **C13:** `SessionGateTests` warten mit Grenze.
- **C15:** `A_session_the_open_returned_is_not_closed_at_its_end` gestrichen.
- **Integration:** `SilentPathReadTests` misst `CancelUnansweredSince` auf einer verstummten Strecke und die Gegenprobe mit beantwortetem Abbruch.

### Gegenproben
18 Brüche im neuen Code, je einer; ein Test fängt jeden: Gedächtnis beim Verbinden (A1), Rückfrage, späte Antwort und Banner (A2), Aufgeben der Lese-Session (fehlt; auch beim bloßen Warten), Hänger in Status und Statusleiste, Freischalten als Arbeit und Fußzeile (A5), entsorgte Verbindung (A7), Prüfung nach dem Aufwachen (A8), Import (A11), `Forget` (A15), fremder Abbruch (A16), Log (A17), zwei Versuche (A20). Die übrigen Nachstell-Tests waren vor dem Fix rot.

## Teil D – Doku
D1 ADR 0005 Nachtrag, D2/D4 `connections.md`, D3 `architecture.md`, D5 `tests.md`; dazu ADR 0067 Nachtrag, `features.md`, zwei Einträge im Backlog (Änderungen über das Neuverbinden retten, Beenden mit verlorener Verbindung).

## Prüfung
- `dotnet build -warnaserror` ohne Warnung; Core 4568, UI 1775, Integration 478 ausgeführte Fälle grün (Integration nach den Korrekturen des Code-Reviews, vor dem letzten Fix aus dem zweiten Durchgang); `tools/linux/Test-Linux.ps1` mit dem letzten Stand grün. E2E vor dem Code-Review. Vorher: Core 4540, UI 1739.

## E2E
Eigene Testinstanz (`tools/e2e`, `--data-dir` im Scratchpad, `--lang=de`), eigener Container `ferret-r13` hinter einem TCP-Proxy, der auf Kommando verstummt (beide danach entfernt), Bedienung über CDP. Das Testpasswort lag für A1 kurz im Credential Manager und ist wieder gelöscht.
- **A2:** neue Zeile ausstehend, alle Sessions beendet: Der Banner sagt, dass „Neu verbinden“ sie verwirft; der Dialog nennt „Workspace 1 – 1 ausstehend“; Abbrechen lässt alles stehen, „Verwerfen und neu verbinden“ verbindet.
- **A5:** Strecke still, „Zeilen zählen“ und „Abbrechen“: Die Fußzeile ist sofort frei, nach 5 s steht „Die Session antwortet nicht · Session trennen …“ in der Statusleiste. Nach dem Trennen lädt der Tab auf einer neuen Session.
- **A1:** Passwort in der Datenbank geändert, Session getrennt: eine Ablehnung; der nächste Tab meldet „hat diese Anmeldung schon abgewiesen“, ohne neue Anmeldung. Trennen und Verbinden mit dem richtigen Passwort geht wieder.
- **A3:** Serverlast bei stiller Strecke gezeigt und verlassen: danach nur die Sessions „Explorer“ und „Workspace 1“ in `V$SESSION`.
- Log der Instanz: vier `[WRN]`, alle erwartet (Verlust, Ablehnung), kein `[ERR]`.
- Nicht im E2E: A4, A6–A16 – Unit-Tests; das echte Kunden-VPN.

## Nachtrag: Code-Review (2026-12-22)
Review des Branches durch einen eigenen Reviewer-Agenten, acht Befunde (1 M, 7 K) und ein älterer Punkt, alle im Code nachgeprüft. Entscheidung des Nutzers: „Alle beheben“.
- **#1 (M) – behoben:** Die Statusleiste nannte jedes DDL über 5 s eine Session, die nicht antwortet; „Session trennen“ hätte es abgebrochen. Sie fragt jetzt `IsSilent` (unbeantworteter Abbruch); langes Sperren und Freischalten hat einen eigenen, neutralen Text.
- **#2 (K) – behoben:** Ein Lauf, der hinter einem hängenden Aufruf wartet, behält „Abbrechen“ neben „Session trennen …“. Der Test zeigte einen Rest: Nach „Abbrechen“ verschwand „Session trennen …“ noch einmal für 5 s.
- **#3 (K) – behoben:** Die Serverlast nennt nach einer abgelehnten Anmeldung den Weg, der hilft, statt „Aktualisieren“ (`ServerLoadView.StoppedHint`).
- **#4 (K) – behoben:** Sperren auf einer verlorenen Verbindung fragt nicht mehr nach einem Verwerfen, das nicht stattfindet.
- **#5 (K) – behoben:** Gibt sich die Lese-Session auf, läuft ein Lesen, das nur dahinter wartete, einmal auf der neuen. Es hatte das Gate nie, also auch noch keine Zeilen weitergegeben.
- **#6 (K) – behoben:** Getippte Formularwerte beantwortet das Fenster der Verbindung.
- **#7 (K) – behoben, ohne Test:** Die Grenze beim Sperren endet immer als `SessionOpenTimeoutException`. Der Wettlauf (Ende genau beim Ablauf) lässt sich nicht anhalten.
- **#8 (K) – behoben, ohne Test:** Eine Prüfung nach dem Aufwachen, die ins Ende einer Runde fällt, folgt danach. Dasselbe Hindernis.
- **#9 (K, vorher schon da) – behoben:** Das nächste Angebot zum Neuverbinden wartet, bis die Rückfrage zum vorigen beantwortet ist (`WorkspaceLifecycle.ReconnectOffer`).
- **Zweiter Durchgang** (derselbe Reviewer, nur die Korrekturen): decken ihren Befund, nichts kaputt; zwei Restfenster (K), beide behoben. Ein Export, der schon Zeilen weitergegeben hat, beginnt nach #5 nicht von vorn (`ReadSessionData.ReadBlocksAsync`, Test); das Nachsehen aus #8 hat eine volle Speicherbarriere.
- **Gegenproben:** #1 bis #6 und #9 je einmal zurückgedreht, der neue Test scheitert.
