---
paths:
  - "tests/FerretSharp.UI.Tests/Components/**"
---

# Komponententests mit bUnit (WP-96, ADR 0055)

- **Wann:** nur für das, was die Komponente selbst entscheidet – Tastatur, Fokus, was sie bei welchem Zustand zeigt, welche Ereignisse sie abonniert (Funde, die sonst „nicht ohne Rendern prüfbar“ blieben). Eine Regel, die eine State-Klasse oder der Core trifft, dort testen (`tests.md`, Redundante Tests). Keine nachträgliche Abdeckung aller Komponenten.
- **Verhalten statt Markup:** Element finden, Ereignis auslösen (`ClickAsync`, `InputAsync`, `KeyDownAsync` – Ereignisse steigen wie im Browser auf), Ergebnis prüfen. Keine Snapshots ganzer Komponenten (`MarkupMatches` auf alles). Texte in der Testkultur Deutsch (`UiCulture`).
- **Basis `ComponentTest`:** JS-Interop locker – jeder Aufruf liefert den Standardwert, `FocusAsync` wird mitgeschrieben (`AssertFocused`). Braucht eine Komponente eine Antwort, um weiterzukommen, kommt sie in den Konstruktor (`Dom.Setup<…>`, wie `placeBelow` für `MenuButton`) – sonst bleibt z. B. ein Menü still zu. Dienste kommen aus `App` (`TestApp`); was dort fehlt, registriert der Test im eigenen Konstruktor (`Services.AddSingleton`, vor dem ersten `Render`).
- **Kinder stubben,** wenn der Test nur die Komponente selbst meint und die Kinder eigene Dienste bräuchten: `ComponentFactories.AddStub(type => …)` (`SettingsPageTests` stubbt alle Abschnitte).
- **Die Shell selbst** (`ShellTests`, Review 3.75.0, C6): registriert die Dienste, die `TestApp` nicht hat, stubbt alle Kinder außer `ConnectionScopeView` und ersetzt `TabBar` über eine `IComponentFactory` durch eine Sonde, die den kaskadierten `ShellState` festhält – so lässt sich prüfen, was die Shell beim Start mit ihrem Zustand macht.
- **Verbindungsdienste kaskadieren** wie in der App (`AddCascadingValue(scope.Active)`, `scope.Workspaces`, `App.Shell`), nie über `Services` – sie sind Scoped (`ui-state.md`).
- **Alle Zustände eines Profils:** Prod gibt es gesperrt, entsperrt und vom Nutzer beschreibbar gemacht (`ReadOnly = false`, dann warnt nur noch die Markierung) – ein Test der Prod-Anzeige deckt alle drei ab (Review WP-96).
- **Ereignisse von außen** (`Shell.Changed`, `Connections.Changed`) laufen über `InvokeAsync` der Komponente: danach mit `WaitForAssertion` prüfen, nicht sofort.
- **Gegenprobe Pflicht:** Für einen Fund den Fix kurz zurücknehmen, der Test muss scheitern. Eine Zurücknahme, die den Build bricht (`if (false)` → unerreichbarer Code ist ein Fehler), prüft nichts – mit `dotnet test --no-build` nimmt der Lauf dann still die alte Build-Ausgabe (ohne `--no-build` scheitert er laut am Build).
- **Fallen von bUnit 2.15.2:**
  - `WaitFor*` wartet standardmäßig nur 1 s, und das synchrone `WaitForAssertion` blockiert einen Pool-Thread und braucht einen weiteren für den Dispatcher: Unter Last in der CI lief die erste Prüfung nie („the wait condition was never checked“, `DetailPaneViewTests`, rot auf main 2026-12-15). In `async`-Tests deshalb `await …WaitForAssertionAsync`/`WaitForElementAsync`, die keinen Thread blockieren. Als Netz für die übrigen setzt `BunitSetup` (Modul-Initialisierer) `DefaultWaitTimeout` auf 5 s und hebt das Minimum des Threadpools – kein eigenes Timeout je Aufruf (Werte: Vorschlag, nicht bestätigt).
  - Nach dem Neurendern steht im Markup `blazor:elementreference=""` – `ShouldBeElementReferenceTo` scheitert, obwohl das richtige Element gemeint war. Die ID beim ersten Rendern lesen (`ReferenceOf`) und mit `AssertFocused` vergleichen.
  - `TestContext` gibt es in `Bunit` und `Xunit`: in Dateien mit `using Bunit;` `Xunit.TestContext` schreiben oder `Ct` aus `ComponentTest` nehmen.
  - Statischer Zustand einer Komponente gilt für alle parallel laufenden Tests: `SettingsPage` merkt sich den Abschnitt in `s_part`, `SettingsPageTests` stellt ihn um – ein Test wählt Abschnitte per Klick in der Liste (Instanzfeld), nicht über `ShowSettings` (`SettingsRowsTests`, nur im Gesamtlauf rot, R12 A19).
  - Nicht nachzustellen: ein Ereignis mit der Handler-ID eines älteren Renderns (Wettlauf Browser/Renderer, small-fk-target-picker Punkt 5) – bUnit rendert nach jedem Ereignis sofort.
