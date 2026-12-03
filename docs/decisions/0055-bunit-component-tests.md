# ADR 0055: Komponententests mit bUnit

- Status: akzeptiert. Der Nutzer hat den Plan angefordert („Ja, Plan zeigen“, 2026-12-03) und freigegeben („Ja, umsetzen“, 2026-12-03).
- Datum: 2026-12-03
- Paket: WP-96 (`docs/work-packages/wp-96-bunit.md`), Branch `wp/96-bunit`
- Bezug: ADR 0004 nannte bUnit als spätere Option; ergänzt den Stack in `CLAUDE.md` §3 (Tests).

## Kontext

`FerretSharp.UI.Tests` prüft die State-Klassen ohne Rendern (`TestApp`) und das CSS statisch, E2E die ganze App mit Testinstanz und Test-DB. Die Komponente selbst prüfte niemand: Tastatur, Fokus, bedingtes Rendern, Parameter und Ereignisse, die eine offene Seite abonniert – rund 200 `.razor`-Dateien, fast alle mit `@code`. Review-Funde dort blieben ohne Test („nicht ohne Rendern prüfbar (kein bUnit)“, small-fk-target-picker Punkt 5; „Die Einstellungsseite selbst hat keinen Komponententest: von Hand prüfen“, WP-66 Punkt 12), gegen die Regel „Test scheitert ohne den Fix“.

## Entscheidung

- **bUnit** (`bunit` 2.15.2, MIT) im bestehenden `tests/FerretSharp.UI.Tests`, kein eigenes Testprojekt. bUnit 2 hängt an keinem Testframework (`BunitContext`) und läuft mit xUnit v3 auf der Microsoft Testing Platform, unter Linux wie unter Windows; die CI führt das Projekt schon aus (mit Abdeckung).
- **`ComponentTest`** (`tests/FerretSharp.UI.Tests/Components/ComponentTest.cs`) ist die Basis jedes Komponententests: ein `BunitContext` mit JS-Interop im lockeren Modus, Diensten aus `TestApp` (als Fallback-Provider, ein Test registriert davor, was dort fehlt) und den dom.js-Antworten, ohne die eine Komponente nicht weiterkommt (`placeBelow`, `viewportSize` für `MenuButton`).
- **Was ein Komponententest prüft:** nur, was die Komponente selbst entscheidet – Tastatur, Fokus, was sie bei welchem Zustand zeigt, welche Ereignisse sie abonniert. Regeln, die eine State-Klasse oder der Core trifft, bleiben dort getestet. Verhalten statt Markup: Element finden, Ereignis auslösen, Ergebnis prüfen; keine Snapshots ganzer Komponenten.
- **Grenzen:** Nichts aus `wwwroot/js` läuft (Interop gemockt). AG Grid, Monaco, Drag & Drop und alle JS-Module bleiben bei `node:test` und E2E; ebenso Layout und CSS, die Fokusgrenze zwischen WPF und WebView und alles am Host (ADR 0054). Ein Wettlauf zwischen Browser und Renderer (ein Ereignis mit der Handler-ID eines älteren Renderns) ist nicht nachzustellen: bUnit rendert nach jedem Ereignis sofort.
- **Umfang:** keine nachträgliche Abdeckung aller Komponenten. Neue Komponententests entstehen, wenn ein Fund oder eine Änderung eine Komponente betrifft und die Regel „Test scheitert ohne den Fix“ sonst nicht zu halten ist.

## Folgen

- Fokus nach Esc, Prod-Markierung am Badge und die Ereignisse der Einstellungsseite sind festgehalten; jede Gegenprobe (Fix zurückgenommen) scheitert.
- Ein Testpaket mehr in `Directory.Packages.props` (Gruppe „Tests“, nicht ausgeliefert, daher nicht in `THIRD-PARTY-NOTICES.txt`). bUnit bringt AngleSharp (`lib/` ohne Build-Assets) und Blazor-WebAssembly-Pakete mit (`Components.WebAssembly`, `…WebAssembly.Authentication`, `Components.Authorization`, `JSInterop.WebAssembly`, dazu `Extensions.Caching.Memory`, `Localization.Abstractions`, `Logging`); diese stehen auf der Version, die bUnit verlangt (10.0.13 bei bUnit 2.15.2), nicht auf der des Repos, und werden nicht nachgezogen – nur im Testprozess. `WebAssembly.Authentication` bringt `buildTransitive`-Props mit (Static Web Assets, von Microsoft), die der Build des Testprojekts importiert (Review WP-96, 6).
- Fallen von bUnit 2.15.2 stehen in `.claude/rules/ui-component-tests.md` (ID einer Element-Referenz nach dem Neurendern leer, `TestContext` doppelt).
