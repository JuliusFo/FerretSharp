# WP-101 Hänger über ein stilles VPN: jeder Wartepunkt abbrechbar → Release 3.80.0

Branch `wp/101-silent-vpn-cancel` (von `main`), 2026-12-14. ADR 0067.

## Planung
Aus der Roadmap (Backlog-Priorisierung 2026-12-04, Vorschläge zu den offenen Fragen 2026-12-14):

Branch `wp/101-silent-vpn-cancel`. Stellen, an denen eine still gewordene Verbindung die App warten lässt, bis TCP aufgibt – weder Zeitgrenze noch „Abbrechen“ helfen. Backlog „Bekannte Fehler und Lücken“, „Verbindungen, Sessions, Workspaces“ und „SQL-Editor, PL/SQL, Explain-Plan“. Braucht keine Messung aus WP-86.
- Lesen im Workspace ohne Break: Annehmen eines Agenten-Vorschlags und Zurücksetzen aus der Zeitreise lesen über die Session des Workspaces, `SessionGate` gibt einen laufenden Aufruf nur beim Schließen frei.
- Nach einem PL/SQL-Block (WP-94) und auf dem Schreibweg: Roundtrip danach, `RollBackFlushAsync` und `EndTransactionCoreAsync` ohne Abbruch.
- Dictionary-Abfragen ohne Command-Timeout („Hänger beim Verbinden“, Punkt b; aus WP-86 herübergenommen).
- `ActiveConnection.ConnectAsync`: Eine `OperationCanceledException` des Treibers ohne Abbruch durch den Nutzer zeigt still „getrennt“ statt eines Fehlers.
- Weg überall derselbe wie bei `RunProgress`: „Session trennen“ (`WorkspaceLifecycle.ResetSessionAsync`) anbieten, sobald ein Aufruf über die Zeitgrenze läuft. Test über `BreakProxy` (Integrationstests, „Abbrechen über VPN“), erweitert um einen Modus, der ab einem Zeitpunkt nichts mehr weiterreicht.
- Offen: Zeitgrenze je Art (Dictionary, Lesen, nach dem Schreiben) fest oder in den Einstellungen; was „Session trennen“ mitten in einer offenen Schreibtransaktion dem Nutzer sagt (die Transaktion ist dann weg).
- **Vorschlag zu den offenen Fragen (Claude, 2026-12-14, nicht bestätigt):**
  - *Zeitgrenzen fest im Code, nicht in den Einstellungen.* Eine Grenze bricht nichts selbst ab, sie bietet nur „Session trennen“ an (wie `RunProgress.StuckAfter`); ist sie zu kurz, wartet der Nutzer weiter. Werte an einer Stelle im Core; wird es doch einstellbar, dann eine globale Einstellung statt einer je Art.
    - Lesen mit „Abbrechen“ (Agenten-Vorschlag, Zeitreise): 5 s nach dem Abbrechen wie `RunProgress`, „Session trennen“ mit Rückfrage.
    - Nach dem Schreiben, Rollback, Commit (kein Abbrechen möglich): nach etwa 10 s, „Session trennen“ mit Rückfrage.
    - Dictionary-Abfragen (Explorer-Session): großzügig, etwa 60 s (`all_tab_cols` braucht über das VPN auch ohne Störung einige Sekunden); dort ohne Rückfrage trennen und neu öffnen, die Explorer-Session hält keine Transaktion.
    - Annahme, im Paket mit dem Proxy-Test zu prüfen: `CommandTimeout` von ODP.NET schickt wie „Abbrechen“ einen Break über dieselbe Verbindung, den ein stilles VPN ebenso schluckt. Die Grenze läuft deshalb in der App: abbrechen, ohne Antwort die Session aufgeben.
  - *„Session trennen“ in einer Schreibtransaktion:* den vorhandenen Text aus `RunProgress` (`LossText`: Zahl der verworfenen Änderungen, Zeilen gesperrt, bis der Server die Trennung bemerkt, Statement-Änderungen weg, Grid-Änderungen wieder ausstehend) herausziehen und überall verwenden (Statusleiste, Schließen-Dialog, neue Wartepunkte).
    - Sonderfall Commit: Hängt der Commit selbst, ist unbekannt, ob er auf dem Server ankam. Text „Ob der Commit durchging, ist unbekannt – bitte die Daten prüfen“ statt „wird verworfen“; Grid-Änderungen dann nicht still wieder ausstehend machen, sonst schreibt der nächste Flush sie womöglich zweimal.
    - Hängt ein Rollback, verwirft das Trennen dasselbe: keine Rückfrage, nur ein Hinweis.

## Bestandsaufnahme beim Start
- Schreiben, Commit, Rollback und PL/SQL waren seit R11 schon abgedeckt: Commit und Rollback laufen abseits des Aufrufers (`OracleSession.OffCaller`, `SilentPathTransactionTests`), und `WorkspaceEditing.IsStuck` bietet nach 5 s „Session trennen …“ in Statusleiste und Schließen-Dialog (Reviews 3.40.0, 3.44.0). SQL-Editor und LINQ-Konsole haben `RunProgress`.
- Offen waren: Dictionary-Aufrufe der Explorer-Session (keine Grenze, kein Ausweg), Lesen im Hintergrund auf einer Workspace-Session (Agenten-Vorschlag mit 30-s-Grenze, Export, Zeitreise-Zurücksetzen – „Abbrechen“ ohne Wirkung), der stille Abbruch beim Verbinden und ein einheitlicher Text für das, was das Trennen verliert.

## Entscheidungen
**Entschieden (Nutzer, 2026-12-14, „Ja, wie empfohlen“ auf den Plan):**
- Die Explorer-Session wird ohne Rückfrage ersetzt, der Aufruf einmal wiederholt.
- Ein hängender Commit macht die Grid-Änderungen beim Trennen weiter wieder ausstehend (Abweichung vom Roadmap-Vorschlag: Der Concurrency-Check fängt ein doppeltes UPDATE/DELETE ab); der Text sagt, dass offen ist, ob der Commit ankam.
- Der Verlust einer Neben-Session aus dem Review von WP-109 bleibt draußen (eigenes kleines Thema).

**Vorschlag (nicht bestätigt), so gebaut:**
- Zeiten fest in `SessionWaits` (Core): `CancelGrace` 5 s, `StuckAfter` 5 s, `ExplorerCallLimit` 60 s. `RunProgress` und `WorkspaceEditing` nehmen sie von dort.
- `ExplorerSession` (Core) statt der nackten Explorer-Session in `ActiveConnection`: Grenze je Dictionary-Aufruf, Abbruch, nach `CancelGrace` ohne Antwort aufgeben und einmal auf einer neuen Session (`OwnSession.OpenAsync`) wiederholen; Aufrufe, die hinter dem hängenden warteten, laufen ebenfalls auf der neuen. Hängt auch die zweite, „die Datenbank hat nicht geantwortet“; öffnet keine (Netzfehler, Grenzen abgelaufen), „Verbindung verloren“ (Banner wie bisher). Nachträge aus dem Review siehe unten. Quelltextsuche, Snapshot und Explain ohne Grenze, aber mit Ersatz nach unbeantwortetem Abbruch. Im Log steht jedes Aufgeben (`ConnectActivityLog`).
- `ActiveConnection.ConnectAsync`: eine `OperationCanceledException`, die niemand ausgelöst hat, wird `Failed` mit `ConnectEndedUnasked` statt `Disconnected`.
- `BackgroundRead.Cancel` merkt sich den Zeitpunkt (thread-sicher, auch vom Timer der Grenze); `BackgroundReads.StuckIn` sagt, wann ein abgebrochenes Lesen einer Workspace-Session als hängend gilt. `ExportStatus` zeigt dann „Session trennen …“ (mit Rückfrage über `WorkspaceLifecycle.RequestResetSession`), sonst „Wird abgebrochen …“. Die Grenze des Agenten-Vorschlags läuft über `RunInBackgroundAsync(…, stopAt:)` und bricht wie der Knopf ab.
- Zeitreise: Hängt das Zurücksetzen (`Restoring` und `Cancelling`), gibt „Session trennen …“ in der Ansicht die Lese-Session auf und fragt erst nach `CancelGrace` ohne Ende für die Workspace-Session (`RequestResetRestore`, Review 9).
- `SessionLoss` (UI State): ein Text für den Verlust, aus `RunProgress.LossText` herausgezogen, auch im Dialog „Session trennen?“ (statt des festen Textes über Schreiben und Commit); ohne Änderungen „es geht nichts verloren“. `WriteRun.Ending` merkt sich Commit oder Rollback: Ein Commit ergänzt den Hinweis (`ResetMeetsCommit`), ein Rollback allein wird ohne Rückfrage getrennt (`OnlyRollingBack`), und ein „Rollback“ verwirft danach alles (`RollingBackAll`, Review 5).

## Tests
- Core: `ExplorerSessionTests` (Grenze und Ersatz, auch zweimal hängend; unbeantworteter Abbruch des Aufrufers; wartender zweiter Aufruf; beantworteter Abbruch behält die Session; neue Session öffnet nicht → verloren), `ActiveConnectionTests.A_cancel_nobody_asked_for_fails_the_connect_with_a_message`.
- UI: `ExportStatusTests` (Abbrechen → „Wird abgebrochen …“ → nach der Gnadenfrist „Session trennen …“ mit Rückfrage; ohne Workspace nur „Wird abgebrochen …“), `AgentWindowTests.Rows_that_take_longer_…` (Grenze bricht ab, danach hängend), `WorkspaceEditingTests` (hängender Commit: Rückfrage mit Verlust und Commit-Hinweis; hängender Rollback: ohne Rückfrage). Gegenprobe: `OnlyRollingBack` abgeschaltet – der Rollback-Test scheitert.
- Integration: `SilentPathExplorerTests` – Dictionary-Lesen über `BreakProxy.Silent`, Grenze und Frist auf falscher Uhr, Ersatz-Session nach Ende der Stille liefert die Tabellen. Lokal grün (die ganze Suite: 458 Tests).

## E2E (Testinstanz, eigener Container, echte Windows-Eingabe)
- Aufbau: View `V_SLOW` über `KUNDEN` (150 000 Zeilen) mit einer Funktion, die je Zeile `DBMS_SESSION.SLEEP` aus einer Steuertabelle schläft – der Schlaf ignoriert den Abbruch wie ein stilles VPN (`docs/e2e-testing.md`, Kniffe).
- Spaltenmenü von `WERT` › „Alle Zeilen des Filters“ › „Zeilen“ (Werte in die Zwischenablage): die Statusleiste zeigt das Lesen mit „Abbrechen“; nach „Abbrechen“ erst „Wird abgebrochen …“, nach 5 s „Session trennen …“ (rot, Tooltip mit dem VPN-Hinweis).
- Ohne offene Transaktion fragt der Dialog mit „… es geht nichts verloren“; nach „Session trennen“ endet das Lesen („Kopieren der Werte von WERT abgebrochen.“), der Tab lädt auf einer neuen Session neu (936 ms).
- Mit einem UPDATE aus dem SQL-Editor in der Transaktion nennt der Dialog „(1 Änderung) wird verworfen … Was ein Statement geändert hat, ist danach weg“; nach dem Trennen ist die Transaktion aus der Statusleiste weg und die Zeile in der DB unverändert. Log ohne Warnungen und Fehler.
- Nicht im E2E: Ersatz der Explorer-Session (60 s Grenze, braucht eine stille Strecke – `SilentPathExplorerTests`), hängender Commit/Rollback (Unit-Tests), Zeitreise-Zurücksetzen.

## Offen
- Ob 60 s für Dictionary-Aufrufe über das VPN passen (Vorschlag; `all_tab_cols` braucht dort ohne Störung einige Sekunden).
- Ob ein hängender Commit ankam, prüft die App nicht selbst.

## Nachtrag: Code-Review (2026-12-14)
Unabhängiger Reviewer-Agent über afbbe6a1..106bd8b4, zwölf Befunde, alle nachgeprüft. Entscheidung des Nutzers: „Alle, wie vorgeschlagen“ – also auch die beiden Vorschläge zu den Fragen (hängendes Rollback: ohne Rückfrage trennen, danach alles verwerfen; beim Verbinden keine Grenze).
1. S – Trennen und Neu verbinden warteten hinter einem Neuöffnen der Explorer-Session über das stille VPN (bis 43 s je wartendem Aufruf): behoben, eigenes Lebensdauer-Token, `DisposeAsync` nimmt die Sperre nicht mehr (`ExplorerSessionTests.Closing_returns_at_once_…`).
2. M – Ein Aufruf beim Trennen endete mit `ObjectDisposedException` statt Abbruch: behoben (derselbe Test, beide Fälle).
3. M – Keep-alive pingte nichts, solange die Explorer-Session aufgegeben war: behoben, die übrigen Sessions werden gepingt (`ConnectionKeepAliveTests.With_the_explorer_session_given_up_…`).
4. M – „Session trennen …“ in der Statusleiste traf bei Zeitreise- und beobachteten Tabs die Workspace-Session: behoben, `BackgroundRead.ResetSession` aus `TabData.ResetOf`, ohne Rückfrage (`ExportStatusTests`, `TimeTravelTests`, `WatchedTabTests`). Deckt den Punkt „vorher schon da“ (abgebrochenes Lesen auf der Lese-Session ohne Ausweg) mit ab.
5. M – Ein hängendes „Rollback“ machte nach dem Trennen die Grid-Änderungen wieder ausstehend: behoben, die App verwirft danach alles und sagt es (`TransactionEnding.RollbackBeforeDdl` trennt den Rollback vor DDL ab; `WorkspaceEditingTests.Giving_up_a_hanging_rollback_…`).
6. M – Aufrufe, die kurz nach dem hängenden begannen, meldeten „zu lange“ statt auf der neuen Session zu laufen: behoben, sie warten bis `CancelGrace` auf das Aufgeben (`ExplorerSessionTests.A_call_started_shortly_after_…`).
7. M – Jeder Fehler beim Neuöffnen galt als Verbindungsverlust: behoben, nur Netzfehler und abgelaufene Versuche (Theory mit ORA-12170/02391/01017).
8. M – Eine abgelehnte Anmeldung wurde bei jedem Explorer-Aufruf wiederholt: behoben, gemerkt bis zum nächsten Verbinden (`ExplorerRefused`).
9. M (Verdacht, nachgestellt) – Zurücksetzen aus der Zeitreise fragte sofort nach der Workspace-Session: behoben, erst Lese-Session, Rückfrage nur nach der Frist (`TimeTravelTests.A_hanging_restore_…`).
10. K – Die 60-s-Grenze galt beim Verbinden: behoben, `ExplorerSession.Limited` erst nach dem Verbinden (`ActiveConnectionTests.Connecting_waits_for_a_slow_dictionary_…`).
11. K – Doku widersprach dem Code (zweite hängende Session, `SessionWaits`, Thread von `GivenUp`): korrigiert.
12. K (Verdacht, nachgestellt) – Ein Timeout beim Öffnen ging mit Treibertext an den Agenten: behoben, `MessageFor` nennt dann nur „nicht erreicht“ (`FerretMcpServerTests`).
Gegenprobe je Fix: zurückgenommen, scheiterte der zugehörige Test.

Zweiter Durchgang über die Fix-Commits: alle zwölf Fixes decken ihre Befunde. Neu, Entscheidung des Nutzers „Ja, beides wie vorgeschlagen“:
- A. M – `SilentPathExplorerTests` setzte `Limited` nicht und lief mit Docker immer in seine Zeitgrenze (Folge von Fix 10): behoben, mit Container grün.
- B. K – Die gemerkte Ablehnung kam als `RefusedException`, das Nachschlagen der Sperrhalter fängt nur `DatabaseException` – statt des Sperrkonflikt-Dialogs kam die Ablehnung: behoben, jetzt `DatabaseException` mit dem Code der Datenbank.
- C. K – Gemerkt wurde jede Ablehnung, auch eine vorübergehende Grenze (ORA-02391): jetzt nur abgelehnte Anmeldungen (ORA-01017, 28000, 28001, 01045; welche Codes: Vorschlag, nicht bestätigt), alles andere versucht der nächste Aufruf neu.

## Weitere Stellen im Code
Aus dem Index übernommen: `ExplorerGivenUp`, `BackgroundRuns`, `WorkspaceEditing.IsCommitting`, `ResetLoss`, `DataDiffView`, `DialogHost`.
