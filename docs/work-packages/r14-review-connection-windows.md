# R14 Fehler, Struktur, Tests und Doku nach dem Tiefen-Review der Fenster → Release 3.84.0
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
`dotnet build -warnaserror` ohne Fehler und Warnungen, Core.Tests 4591 (4 übersprungen), UI.Tests 1918, Integration.Tests 478, JavaScript 38, alle grün; Core und UI auch unter Linux (`Test-Linux.ps1`). Stand nach dem Code-Review.

## E2E
Eigene Testinstanz (`tools/e2e`, `--data-dir` im Scratchpad, `--lang=de`), eigener Container `ferret-r14` (beide danach entfernt), Bedienung über CDP und Fensternachrichten; das Passwort lag nur für den Lauf in der App.
- **A3:** `WM_QUERYENDSESSION` mit offener Transaktion: abgelehnt, die Frage steht da, `unfinished-exit.json` liegt; `WM_ENDSESSION` mit 0 räumt sie weg. Prozess danach hart beendet: Der nächste Start nennt den Verlust. Ohne offene Arbeit endet die App geordnet.
- **A9–A11:** Renderer dreimal zum Absturz gebracht: Transaktion, ausstehende Zeile und Tabs bleiben, ohne Frage. Schließen mit toter Seite nennt die Arbeit, „Nein“ schließt.
- **A7, A16, A17:** Prod in Fenster 2 mit offenem Statement, Hauptfenster geschlossen: Frage mit Verbindung, Kennzeichen, Liste und rotem Knopf. Offene Zelle: Das Fenster bleibt, der Wert steht noch. Ein zweiter Start holt das Hauptfenster vor Fenster 2.
- **Gefunden und behoben:** Die Frage zählte SQL- und LINQ-Statements nicht mit („1 ausstehend“ neben einem UPDATE, sonst nur „offene Transaktion“).
- Nicht im E2E: ein echtes Herunterfahren samt Windows-Bildschirm, die 15-s-Grenze über eine stille Strecke, LOB-Editor, Rollout über zwei Fenster, Update-Neustart, das Kunden-VPN.

## Nachtrag: Code-Review (2026-12-22)
Review des Branches durch einen eigenen Reviewer-Agenten, 15 Befunde (1 S, 3 M, 11 K), alle im Code nachgeprüft bis auf #8 (Verdacht). Entscheidung des Nutzers: „Alle beheben“.
- **#1 (S) – behoben:** „Weiter“ ging den Weg von „Commit“; eine Zelle, die seit dem Ende des DDL in einem anderen Fenster dazukam, wurde ungefragt committet, auch auf Prod. „Weiter“ entscheidet nichts mehr (`ContinueLeaveAsync`). Eine Antwort gilt nur für das, was der Dialog beim Klick zeigte (`EditSummary.IsCoveredBy`); mehr davon fragt neu und sagt es – auch vor dem Verwerfen und bei Werten, die seither im Formular getippt wurden.
- **#2 (M) – behoben:** Nach jeder Antwort sieht Beenden wieder nach Exporten, Rollout und offener Zelle. Verworfene Entwürfe und abgebrochene Exporte werden nicht noch einmal gefragt.
- **#3 (M) – behoben:** Die native Frage nennt, was hinter ihr dazukam, bevor die Antwort zählt; `CommitAllAsync` committet nur, was beim Start da war.
- **#4 (M, Rückschritt durch R14) – behoben:** Beim zweiten Start und bei einem Link holt der Host das Hauptfenster (`LinkInbox.BringForward`), auch ohne lebende Seite. Hängt der ganze UI-Thread, kommt weiter nichts.
- **#5 (K) – behoben:** Der Dialog zeigt den Stand von jetzt; das Statement, auf das er wartete, steht in der Liste und lässt sich auf Prod committen.
- **#6 (K) – ADR 0073 eingeschränkt:** Ein Entwurf, der nach dem Ja nur wächst, gilt als derselbe.
- **#7 (K) – behoben:** Ein Commit, der genau an der Grenze endet, zählt.
- **#8 (K, Verdacht) – behoben:** Eine Seite, die sich nicht fragen lässt, hält das Schließen nicht auf. Im Test nachgestellt, ein Auslöser in der App nicht.
- **#9, #10, #11 (K) – behoben:** Namen nur aus unsichtbaren Zeichen lehnt der Validator ab; jedes Speichern bereinigt; U+2028/U+2029 gelten als unsichtbar, Umgebungen nehmen `VisibleText`.
- **#12, #13 (K) – behoben:** neutraler Grund für Windows; Banner und Statusleiste nennen die offene Eingabe.
- **#14 (K) – behoben:** Eine Id zweimal unter den Vorlagen wird abgelehnt.
- **#15 (K) – behoben:** Verweis auf `CrashReload`, fehlende Tests.
- **Vorher schon da:** zwei Einträge in `docs/backlog/bugs.md` (Commit-Bestätigung auf Prod, „Tabs schließen“). Die Seite, die hängt, ohne abzustürzen, steht dort seit R9.
- **Gegenproben:** 17 Brüche in den Korrekturen und die betroffenen älteren. Ein Test fängt jeden bis auf einen: „Weiter“ zurück auf den Commit-Weg ändert nichts, weil die Prüfung aus #1 davor steht. Zwei ältere Sicherungen (A2, A20) deckte nach dem Umbau kein Test mehr allein ab, dafür gibt es neue.
- **Unterwegs gefunden:** Zwei Tests mit abgebrochenem Verbinden waren unter Last rot (die Session des Fakes öffnete vor dem Abbruch); das Öffnen wird jetzt angehalten.
- **E2E** (eigene Instanz und Container, beide entfernt): Prod in Fenster 2, Beenden im Hauptfenster, dritte Zeile während der Frage, „Commit auf Produktion“ → nichts committet, die Frage kommt mit „3 ausstehend“ und dem Hinweis wieder. Hauptseite zweimal abgestürzt, native Frage, vierte Zeile, „Nein“ → neue Frage mit „4 ausstehend“, die App bleibt. Zweiter Start mit und ohne Link bei toter Hauptseite holt das minimierte Fenster zurück.
- **Zweiter Durchgang** (derselbe Reviewer, nur die Korrekturen): alle decken ihren Befund, vier Restpunkte (K). Entscheidung des Nutzers: „Alle vier beheben“.
  - **N1 – behoben:** Ausstehendes wurde nur gezählt; eine Änderung zurückgenommen und dafür eine andere gemacht fiel nicht auf, auch auf Prod. Verglichen werden jetzt die Zeilen samt Werten (`WorkspaceEditing.SnapshotOf`, `ChangeTracker.PendingRows`), auch hinter der nativen Frage (`ExitGuard.WatchWork`).
  - **N2 – behoben:** „Exporte abbrechen und beenden“ bricht nur die genannten ab (`BackgroundReads.CancelAsync`), nach späteren wird gefragt.
  - **N3 – behoben:** „Verwerfen“ beim Sperren lässt stehen, was im Formular getippt ist (`LeaveRequest.KeepsForms`). Beim Commit wird der Wert übernommen und deshalb noch einmal gefragt.
  - **N4 – behoben:** CHANGELOG und Testzahlen. Dass `WindowHost` den zweiten Start anmeldet, prüft nur der E2E (kein Testprojekt für die App).
- **Dritter, kurzer Durchgang** (nur N1–N4): alle gedeckt, drei Kleinigkeiten an N1, gleich mitgezogen: Der Vergleich sucht die Position neuer Zeilen nicht mehr (kostete quadratisch); die native Frage sagt beim zweiten Mal, dass etwas dazukam; ein Test hält die Verdrahtung von `WatchWork`. Gegenproben zu N1 bis N3: ein Test fängt jeden Bruch. Die native Frage mit diesem Satz ist nicht mehr im E2E gelaufen.
