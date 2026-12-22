# R14 Fehler, Struktur, Tests und Doku nach dem Tiefen-Review der Fenster
Teil A bis D des Tiefen-Reviews (`docs/reviews/review-3.83.0-connection-windows.md`) in **einem** Paket, Release zusammen mit WP-119 und R13 (Entscheidung 5 des Nutzers, 2026-12-22: „Vorschläge übernehmen“). Branch `wp/r14-review-connection-windows` mit dem Review vorne, 2026-12-22. Gebaut in einer Session ohne weitere Agenten. Entscheidungen und Begründung: ADR 0073.

## Teil A – Fehler und Sicherheit
Nachgestellt heißt: Der Test war vor dem Fix rot.

**Verlassen (A1, A2, A4–A8, A20, A22, A23; B1)**
- `WorkspaceLifecycle.GuardAsync(Leaving)` ersetzt `GuardLostAsync`/`GuardConnectedAsync`: Die Workspaces sind eine Funktion, jede Antwort geht noch einmal durch die Prüfung. `LostWork` sagt als Einziges, was verloren ginge.
- **A1:** `LeaveAsync` prüft nach jedem Commit oder Rollback, ob seine Frage noch steht; eine neuere Frage gewinnt.
- **A5:** Gültige getippte Werte werden vor der Frage ausstehend. Einen ungültigen nennt „Änderungen verwerfen?“; hat der Nutzer zugestimmt, hält er den Commit nicht mehr auf (`formsDropped`).
- **A6:** Die Frage erscheint mit „läuft noch“. Endet das DDL und bleibt nichts offen, gibt es nur „Weiter“ – die App geht nicht von selbst weiter.
- **A7:** Beenden fragt die Seiten aller Fenster und Tab-Fenster nach einer offenen Zelle (Grenze 2 s), automatisches Neuverbinden die der Verbindung. Der LOB-Dialog meldet sich wie das Formular und hält auch Ctrl+S und Verschieben auf.
- **A8, B3:** `ShellState.StateOf` leitet `PrepareWrite`, `HasTypedValues` und `RequestTabCommand` an das Fenster der Verbindung – an der Quelle statt an jedem Aufrufer.
- **A20:** `LeaveRequest.StillMeant`; „Löschen“ lässt eine inzwischen wieder geöffnete Verbindung stehen und sagt es.

**Absturz und Ende (A3, A9–A12, A28, A29; B2)**
- **A3:** `SessionEnd` im Host lehnt in `SessionEnding` ab, nennt Windows den Grund (`ShutdownBlockReasonCreate`) und fragt wie beim Schließen. `UnfinishedExit` hält Namen und Zahlen für den nächsten Start.
- **A9:** `ExitGuard.Decide`; die Antworten der alten Shell bleiben stehen, bis die nächste sie ersetzt. Dazu brechen Ansichten beim Abbau abseits des UI-Threads ab (`CancelOffThread.End`) – die Lücke hängt damit nicht mehr an der Datenbank. Ihre Dauer über das echte VPN ist nicht gemessen.
- **A10:** `CrashReload`, `PendingChanges` und `FlushAll` sind weg, die Seite lädt immer neu.
- **A11, A12, A28:** `NativeExit` und `CrashedPages`, aus dem Host herausgezogen und getestet.
- **A29 (nachgestellt):** `WorkspaceSaver.FlushAsync` speichert abseits des Aufrufers.

**Fenster (A13–A17, A21, A24–A27, A30, A32, A33)**
- **A13, B4:** `DisconnectAsync()` ohne Verbindung gibt es nicht mehr.
- **A14:** `ReconnectChangedAsync` verbindet im Fenster der Verbindung; `Hub.OpenIn` öffnet nie in einem geschlossenen.
- **A15:** `RequestUnlock` geht an das Fenster der Verbindung, `AsksAbout` hält sie dort, solange eine Frage offen ist.
- **A16:** Verlassen-Dialog mit Verbindung, Kennzeichen, Liste und rotem Knopf; die native Frage nennt dasselbe in Textform.
- **A17:** Ein zweiter Start schickt `LinkInbox.ShowWindow` über die Link-Pipe. Eine ältere laufende Version kennt das nicht und bleibt, wo sie ist.
- **A24:** Ein natives Fenster, das nicht aufgeht, wird geschlossen und gemeldet; verbunden wird im Hauptfenster.
- **A26:** Ein laufendes automatisches Neuverbinden übernimmt die neu geladene Seite (`AutoReconnect.TakeOver`).
- **A30:** Die Weiterleitung sitzt in `ConnectAsync` und nimmt ein wartendes Skript oder einen Link mit. **Ausgenommen:** Verbinden im Hintergrund für den Rollout – es öffnet weiter im Fenster, das fragt.

**Von Hand geänderte Dateien (A18, A19, A31)**
- **A18:** Eine Workspace-Datei, die nicht nach ihrer Id heißt, wird gemeldet und nicht geladen. Damit ist eine Id nie zweimal offen; der zweite Teil des Vorschlags (Schreiben über den Tab statt über die Id) ist nicht nötig und nicht gebaut.
- **A19:** `connections.json` mit einer Id zweimal wird wie andere kaputte Dateien abgelehnt, mit beiden Namen.
- **A31:** `VisibleText` für Import, Laden und Links.

## Teil C – Tests
- Die Proben des Reviews sind übernommen: `LeavingTests`, `WindowRoutingTests`, `ExitGuardTests`, `SatelliteShellTests`, `WindowDialogTests`, `tests/js/shortcuts.test.mjs` und Fälle in `ShellTests`, `TabSatelliteTests`, `LostWorkTests`, `ShellControllerTests`, `LockedWorkspaceTests`. Neu sind `CrashedPagesTests`, `NativeExitTests`, `LobEditorDialogTests`, `UnfinishedExitTests`, `VisibleTextTests`.
- **C5:** `EnvironmentFlagTests` ruft den Hub nicht mehr selbst auf.
- **C15, C16** gestrichen, `CrashReloadTests` mit `CrashReload`.
- **Ohne Test geblieben** (Stichprobe M06, M26, M101, M105, M106): geschlossene Scopes in `_owners`, das gemerkte Fenster nach vorn, ein Workspace-Wechsel vor einem Absturz, das Neuverbinden-Angebot des Verbindungsdialogs, „Trennen“ im Umschalter.
- **Fehler im Review:** Der Nachstell-Test zum getippten Formularwert (A5) war rot, weil er gar keinen Tab öffnete. Der Befund stimmt, der Test ist berichtigt.

### Gegenproben
30 Brüche im neuen Code, je einer; ein Test fängt jeden. „Nie in einem geschlossenen Fenster“ (A14) fing zuerst keiner, dafür kam `A_closed_window_opens_nothing` dazu.

## Prüfung
`dotnet build -warnaserror` ohne Fehler und Warnungen, Core.Tests 4584 (4 übersprungen), UI.Tests 1898, Integration.Tests 478, JavaScript 38, alle grün. Unter Linux (`Test-Linux.ps1`) Core 4584 (11 übersprungen) und UI 1898 (4 übersprungen), grün.

## E2E
Eigene Testinstanz (`tools/e2e`, `--data-dir` im Scratchpad, `--lang=de`), eigener Container `ferret-r14` (beide danach entfernt), Bedienung über CDP und Fensternachrichten; das Passwort lag nur für den Lauf in der App.
- **A3:** `WM_QUERYENDSESSION` mit offener Transaktion: abgelehnt, die Frage steht da, `unfinished-exit.json` liegt; `WM_ENDSESSION` mit 0 räumt sie weg. Prozess danach hart beendet: Der nächste Start nennt den Verlust. Ohne offene Arbeit endet die App geordnet.
- **A9–A11:** Renderer dreimal zum Absturz gebracht: Transaktion, ausstehende Zeile und Tabs bleiben, ohne Frage. Schließen mit toter Seite nennt die Arbeit, „Nein“ schließt.
- **A7, A16, A17:** Prod in Fenster 2 mit offenem Statement, Hauptfenster geschlossen: Frage mit Verbindung, Kennzeichen, Liste und rotem Knopf. Offene Zelle: Das Fenster bleibt, der Wert steht noch. Ein zweiter Start holt das Hauptfenster vor Fenster 2.
- **Gefunden und behoben:** Die Frage zählte SQL- und LINQ-Statements nicht mit („1 ausstehend“ neben einem UPDATE, sonst nur „offene Transaktion“).
- Nicht im E2E: ein echtes Herunterfahren samt Windows-Bildschirm, die 15-s-Grenze über eine stille Strecke, LOB-Editor, Rollout über zwei Fenster, Update-Neustart, das Kunden-VPN.
