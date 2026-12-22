# Fix: Trennen, Beobachten und mehrere Fenster (`fix/connection-close-and-windows`) → Release 3.83.0

Fokussiertes Code-Review vom 2026-12-21 über Fenster und Tab-Fenster (WP-112, WP-115), Beobachten (WP-109) und das Verhalten bei stillem VPN. Entscheidung des Nutzers: „Alle sechs“ – M3 erst nach dem Nachstellen.

## Befund und Gebaut
- **M1 – Beobachten endete beim Neuverbinden ohne Hinweis:** `ShellState.ClearWorkspaces` ließ die Tabs fallen, ohne ihre Arbeit zu beenden. Der Halt der Watch-Session blieb liegen, der wiederhergestellte Tab war unbeobachtet und sagte nichts. Jetzt beendet es die Arbeit der Tabs (`StopWork`; `Leave` schlösse die wartenden Tab-Fenster) und merkt sich beendete Beobachtungen in `AppWork.EndedWatches` (nur im Speicher). Der wiederhergestellte Tab zeigt „Beobachten beendet: Die Verbindung wurde getrennt“ mit „Weiter“ und dem alten Intervall. Es läuft nicht von selbst weiter – Vorschlag (nicht bestätigt).
- **M2 – Sessions schlossen nacheinander:** Bei stillem VPN bis 10 s je Session, erst danach begann das neue Verbinden. `ActiveConnection.CloseAsync` schließt sie jetzt nebeneinander.
- **K1 – Tab-Fenster sagte beim Trennen „nicht mehr offen“:** `DisconnectCoreAsync` räumte die Workspaces erst nach dem Schließen der Sessions ab, jetzt direkt nach dem Speichern. Damit entfällt auch #13 aus dem Review von WP-115: Zwischen Speichern und Abräumen kann niemand mehr Tabs verschieben.
- **K2 – Schema-Prüfung blieb beim alten Fenster:** Zog die Verbindung währenddessen um, rendert und meldet jetzt das Fenster, in dem sie am Ende ist (`WorkspaceLifecycle.ShellOf`).
- **K3 – LINQ-Host trotz sichtbarem LINQ-Tab gestoppt:** Ein LINQ-Tab in eigenem Fenster zählt jetzt als sichtbar (`ConnectionHub.LinqIdle`). Der Timer des Hubs läuft nicht auf dem UI-Thread; `TabSatellites` ersetzt seine Liste deshalb, statt sie zu ändern.
- **M3 – Zelleingabe ging beim Schließen eines Zweitfensters verloren:** nachgestellt (Wert getippt, Fenster per `SC_CLOSE` wie Alt+F4 geschlossen: Wert weg, kein Hinweis). Das Fenster fragt jetzt erst seine Seite (`ShellWindow.Typing`, höchstens 2 s) und bleibt mit „Erst die Eingabe abschließen …“ offen, wie die Tab-Fenster.

## Tests
- Je Befund ein Test in `WatchedTabTests`, `TabSatelliteTests`, `ShellWindowTests` und `ActiveConnectionTests`. Gegenprobe: Ohne die Fixes scheitert jeder davon.

## E2E
- Geprüft: M3 (Fenster bleibt mit Hinweis offen, schließt nach Esc) und M1 (Hinweis in der Fußzeile nach Trennen und Verbinden).
- Nicht geprüft: echtes stilles VPN (M2, K1), 15 min Leerlauf mit echtem LINQ-Host (K3), Umzug während einer langsamen Schema-Prüfung (K2) – nur Unit-Tests.
- Verwandt und offen (Backlog): „In neuem Fenster öffnen“ per Taste und das Schließen des Hauptfensters während einer Zelleingabe.

## Nachtrag: Code-Review (2026-12-21)
Unabhängiger Reviewer, kein S-Befund. Entscheidung des Nutzers: „Alle drei“.
- **Befund 1 (M) – behoben:** Startete die Seite des Zweitfensters noch, kam die Antwort ohne Warten, und `Close()` lief im laufenden `Closing`: WPF wirft, das Fenster blieb ohne Hinweis offen, und `_closeApproved` schaltete die Prüfung für jedes spätere Schließen ab. Jetzt verlässt `ShellHostWindow` das `Closing` vor der Frage, und die Freigabe gilt nur für den einen `Close`. Vorher und nachher in der Testinstanz nachgestellt (Seitenstart dafür künstlich verlängert); kein Unit-Test, das Fenster liegt im App-Projekt.
- **Befund 2 (K) – behoben:** „Schema neu laden“ und DDL meldeten nach einem Umzug der Verbindung weiter im alten Fenster, einen Fehler sah niemand, und nach DDL luden die Tabs im neuen Fenster nicht neu. Beide gehen jetzt über `ShellOf`; der Explorer über `WorkspaceLifecycle.ReloadSchemaAsync`.
- **Befund 3 (K, Verdacht) – nachgestellt und behoben:** Schließt das Zweitfenster, ohne dass das Tab-Fenster den Fokus verliert, ging der dort getippte Wert verloren. `CloseRefusedAsync` fragt jetzt auch die Tab-Fenster der Verbindungen des Fensters.
- Tests zu 2 und 3 in `ShellWindowTests`; ohne die Fixes scheitern sie.
