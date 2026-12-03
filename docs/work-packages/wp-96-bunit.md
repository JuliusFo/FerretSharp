# WP-96 Komponententests mit bUnit → noch nicht released

Branch `wp/96-bunit` (von `main`), 2026-12-03. ADR 0055, Regel `.claude/rules/ui-component-tests.md`.

## Planung
Aus dem Backlog („Tests“: bUnit-Tests für UI-Komponenten); ADR 0004 nannte bUnit als Option. Der Nutzer hat nach dem Nutzen gefragt, den Plan angefordert („Ja, Plan zeigen“, 2026-12-03), ihn in die Roadmap eintragen lassen und freigegeben („Ja, umsetzen“, 2026-12-03, über `/ship-wp`). Plan bis dahin in `docs/roadmap.md`, mit dem Paket hierher verschoben.
- **Warum:** `UI.Tests` prüft die State-Klassen und das CSS, E2E die ganze App – die Komponente selbst niemand. Zwei Protokolle nennen das als Lücke: small-fk-target-picker Punkt 5 und WP-66 Punkt 12.
- **Grenzen:** JS läuft nicht (Interop gemockt) – AG Grid, Monaco, Drag & Drop, `wwwroot/js` bleiben bei `node:test` und E2E; kein Layout/CSS, keine Fokusgrenze WPF/WebView, keine Host-Themen.
- **Schritte:** zuerst Machbarkeit (bUnit unter xUnit v3/MTP mit `-warnaserror`, sonst Stopp); Testhilfe mit Diensten aus `TestApp`; Tests für `TablePicker`, `WorkspaceBadge` und die Einstellungsseite aus WP-66 (Punkte 2 und 6); Doku.
- **Entschieden mit dem Plan:** kein eigenes Testprojekt; nur diese drei Komponenten, weitere Tests künftig, wenn ein Fund eine Komponente betrifft; kein eigenes Release nur dafür; kein E2E und kein Test-DB-Container (das Paket ändert nur Tests und Doku).

## Gebaut
- **Paket:** `bunit` 2.15.2 in `Directory.Packages.props` (Gruppe „Tests“), referenziert von `FerretSharp.UI.Tests`. Hängt an keinem Testframework (`BunitContext`); Machbarkeit mit einem Render-Test geprüft, danach wieder entfernt (prüfte nur `TextSearch`, das der Core testet).
- **`ComponentTest`** (`Components/ComponentTest.cs`): `BunitContext` mit lockerem JS-Interop, Diensten aus `TestApp` (`TestApp.Services` neu, als Fallback-Provider), dom.js-Antworten für `placeBelow`/`viewportSize` (sonst öffnet kein `MenuButton`), `ReferenceOf`/`AssertFocused` für den Fokus, entsorgt `TestApp` mit.
- **`TablePickerTests`:** Enter im Feld nimmt den ersten Treffer, schließt das Menü und gibt dem Knopf den Fokus; Esc schließt, gibt dem Knopf den Fokus (Fix aus fix-robustness, „Fokus nach Esc“, bis dahin ohne Test), das nächste Öffnen beginnt mit leerem Feld.
- **`WorkspaceBadgeTests`:** Ein Klick auf das Badge eines gesperrten Prod-Workspaces fordert nur die Freischaltung an (der Dialog steht dazwischen) und entsperrt nichts; ein freigeschalteter wird per Klick wieder gesperrt; eine beschreibbare Verbindung zeigt ein schlichtes Badge ohne Prod und ohne Knopf.
- **`SettingsPageTests`** (Abschnitte als Stubs): Ein Bereich, der bei offener Seite angefordert wird, erscheint (WP-66 Punkt 2); die Suche findet eine Verbindung mit Taste nach dem Umbenennen (WP-66 Punkt 6).
- **Gegenproben:** jeder Fix einzeln zurückgenommen – Fokus nach Esc (`MenuButton.CloseFromMenuAsync`), leeres Feld beim Öffnen (`TablePicker.Opening`), Fokus nach der Wahl (`TablePicker.PickAsync`), direktes Entsperren statt Anfrage (`WorkspaceBadge.Toggle`), `Shell.Changed` und `Connections.Changed` der Einstellungsseite: jeweils scheitert der passende Test.
- **Doku:** ADR 0055; Regel `ui-component-tests.md`, Verweis in `tests.md`; `CLAUDE.md` §3 (Tests); Hinweis in ADR 0004; Nachträge in `small-fk-target-picker.md` und `wp-66-connection-groups.md`; Backlog-Zeile entfernt.

## Nicht nachgestellt
- **small-fk-target-picker Punkt 5** (Enter nahm die Liste des letzten Renderns): Der Fehler brauchte ein Ereignis mit der Handler-ID eines älteren Renderns – im Browser möglich, solange die WebView das neue Rendern noch nicht bestätigt hat. bUnit rendert nach jedem Ereignis sofort, die alte ID gibt es dann nicht mehr. Der Test zu Enter hält das Verhalten fest, scheitert ohne diesen Fix aber nicht.

## Fallen
- bUnit 2.15.2 lässt die ID einer Element-Referenz im Markup leer, sobald das Element neu rendert (`blazor:elementreference=""`); `ShouldBeElementReferenceTo` scheitert dann, obwohl das richtige Element gemeint war. Die ID beim ersten Rendern lesen (`ComponentTest.ReferenceOf`).
- `TestContext` gibt es in `Bunit` und `Xunit` (CS0104).
- Eine Gegenprobe, die den Build bricht (`if (false)` → CS0162 als Fehler), prüft nichts: Der Testlauf mit `--no-build` nimmt still die alte Ausgabe.

## Nachtrag: Code-Review (2026-12-03)
Unabhängiger Reviewer über den Branch, zweiter Durchgang über die Fixes ohne neuen Fehler. Kein S-, kein M-Befund. Entscheidung des Nutzers: „Alle beheben“.
1. K – Der Kommentar in `tests/coverage.config` begründete den Ausschluss von `.razor` mit „die UI-Tests rendern nicht“: **behoben** (`a5074b7b`), der Ausschluss bleibt – bUnit prüft nur ausgewählte Komponenten.
2. K – Ein vom Nutzer beschreibbar gemachtes Prod-Profil (nur das Badge warnt) war nicht abgedeckt: **behoben** (`d7d6d08c`), `[Theory]` mit Test und Prod beschreibbar. Gegenprobe: `IsProd && profile.ReadOnly` im `else`-Zweig lässt den Prod-Fall scheitern.
3. K – Die Regel zur Gegenprobe ließ die Bedingung `--no-build` weg: **behoben** (`a5074b7b`).
4. K – `ComponentTest` entsorgte `TestApp` nicht, wenn das Entsorgen der Komponenten warf: **behoben** (`b15c9a88`), `try`/`finally`.
5. K – Der dom.js-Pfad stand als Kopie in `ComponentTest`: **behoben** (`b15c9a88`), `DomModule.Path` als `internal const` (einzige Änderung in `src/`, Wert und Verhalten gleich).
6. K – ADR 0055 nannte von den mitgebrachten Paketen nur AngleSharp: **behoben** (`a5074b7b`), Blazor-WebAssembly-Pakete und Extensions auf der Version von bUnit (10.0.13) sowie die `buildTransitive`-Props von `WebAssembly.Authentication` ergänzt, nicht nachgezogen.
- Vorher schon da, nicht in diesem Paket: Die Checkouts in `ci.yml` (nicht nur Windows, auch `linux` und `line-endings`) lassen das Token in `.git/config` (nur lesend, während Tests Code aus NuGet-Paketen ausführen; `release.yml` setzt `persist-credentials: false`) – vom Nutzer als eigener Fix gestartet (`fix/ci-persist-credentials`). Kein `packages.lock.json` – auf Wunsch des Nutzers in den Backlog („Tests und Werkzeuge“).
