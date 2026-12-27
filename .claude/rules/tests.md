---
paths:
  - "tests/**"
---

# Tests

Integrationstests: `tests-integration.md`; State-Klassen der UI: `tests-ui.md`; Komponenten mit bUnit: `ui-component-tests.md`. In allen vieren gilt: Ein Learning aus einem Review kommt in die passende Zeile, das Beispiel (Testname, Befund) ins Protokoll des Pakets.

- **xUnit v3** auf der **Microsoft Testing Platform** + NSubstitute. Kein VSTest: `Microsoft.NET.Test.Sdk` und `xunit.runner.visualstudio` nicht verwenden.
- Unit-Tests laufen ohne DB (Mocks/Fakes). Was eine echte DB oder die .NET-8-Runtime braucht, gehört in `FerretSharp.Integration.Tests`.
- Reine JavaScript-Module (ohne DOM) testet `tests/js/*.test.mjs` mit `node:test` (ADR 0031): keine npm-Pakete, `dotnet test` startet sie (`JsTests`), ohne Node übersprungen, in der CI ein Fehler. Ausnahme sind die Zelleditoren: `cellEditors.test.mjs` lässt das echte `grid.js` auf `fakePage.mjs` laufen; ein neuer Editor oder Werttyp bekommt dort und in `TableGridStateTests.A_cell_left_as_it_was_loaded_stays_as_it_is` einen Fall (Vorschlag, nicht bestätigt).
- Ordner nur über `TestFolder` (`tests/Shared`) anlegen und löschen, nie selbst rekursiv löschen (`SafeDeleteTests` durchsucht auch die Tests).
- Eine Liste von Meldungen nicht mit `Assert.Empty` prüfen (xUnit kürzt jede auf 50 Zeichen und zeigt fünf), sondern mit `Findings.AssertNone` (`tests/Shared`).
- Ein Test liegt im Ordner des Bereichs, den er prüft. Gemeinsame Fakes liegen in `tests/Shared` (Namespace `FerretSharp.Testing`, je Testprojekt verlinkt), z. B. `InMemorySecretStore`, `InMemoryWorkspaceStore`; braucht ein Test nur die Datenbankseite: `FakeDatabase`.
- `OracleDataEditor` ohne Datenbank: `FakeWriteSession` hinter der internen Naht `IWriteSession` – für Fehlerausgänge und für Wettläufe, die der Fake an der Stelle anhält (`HoldSavepoint`).
- Coverage (`tests/coverage.config`): Ein Kindprozess mit eigener Kopie von `FerretSharp.Core`/`UI`/`AppTrace` (heute `FakeModelHost`: Prozessweg des ModelHost, Szenario per `--scenario`) muss per `ModulePaths`/`Exclude` aus der Messung, sonst überschreibt er unter Linux die Treffer des Testprozesses. Fällt das Badge ohne neuen ungetesteten Code: erst mit `tools/coverage/Get-Coverage.ps1` vergleichen.

## Kultur und Linux
- UI-Texte sind in Tests deutsch (`UiCulture`), englische mit `using (UiCulture.Use("en")) { … }`. `ResourceTests` prüfen beide Sprachen je Schlüssel.
- Zahlen, Datum und Uhrzeit folgen der Kultur der **Maschine**, nicht der UI-Kultur („10.000“ lokal, „10,000“ in der Linux-CI): die Erwartung mit demselben Formatbezeichner und `CultureInfo.CurrentCulture` bauen wie der Code (`"N0"`, `"d"`, `"g"`), nie als festen Text oder festes Muster.
- Ein halbes Surrogat (`"\uD83D"`) in `InlineData` kommt als U+FFFD an: als `[Fact]` schreiben (R22; Vorschlag, nicht bestätigt).
- Die CI testet zuerst unter Linux: Pfade über `Path.Combine`, nie `\` oder Laufwerksbuchstaben; Dateinamen case-sensitiv; `FileShare`-Sperren dort nur beratend (Plattform-Skip); kein Test hängt von Reihenfolge oder Zustand eines anderen ab. Vor dem Push `tools/linux/Test-Linux.ps1`.

## Zeit, Abbruch, Wettläufe
Einen flackernden Test erst nachstellen (Verzögerung an der verdächtigen Stelle), dann beheben. Am schnellsten zeigt ihn die volle Suite mehrfach zugleich (`dotnet test --no-build`, fünf Läufe nebeneinander): Was in der CI selten rot war, scheiterte so in jedem Durchgang (R34). Scheitert er nur, wenn seine Klasse allein läuft: 20-mal mit `--filter-class`. Der Test zum Fix hält den Wettlauf im Fake an und ist ohne den Fix jedes Mal rot.
- Eine Grenze aus dem Code, die in Echtzeit läuft (1 s Warten auf den Verlauf, 300 ms Verzögerung), stellt der Test um oder gibt eine falsche Uhr hinein; „kürzer als die Grenze“ hält auf einer belasteten Maschine nicht (Vorschlag, nicht bestätigt).
- Warten, bis ein anderer Thread etwas wahr macht: `Wait.UntilAsync(…, what)`, keine eigene Schleife und kein festes `Task.Delay`. Zeit über `FakeTimeProvider`.
- **Vor dem Vorspulen muss der Timer stehen**, sonst verpufft `Advance`: `CountingTimeProvider` (`tests/Shared`) zählt die angelegten Timer (`Timers`) und kennt ihre Grenzen (`DueTimes`). Wartet der Code über `SessionOpening` (gleiche Uhr), erst vorspulen, wenn das Öffnen vorbei ist, sonst laufen dessen 43 s ab.
- Falsche Uhr und echte Ereignisse (Dateien): erst auf das Ereignis warten (`BuildOutputWatcher`: `Seen`/`Handled`), dann wiederholt vorspulen, bis gemeldet wurde (`Reported`) – ein spätes Ereignis verschiebt das Ende der Ruhezeit. Auf einem Pool-Thread vorspulen (`Task.Run`), wenn der Callback weiterläuft wie mit der Systemuhr. Ersetzt ein Laden den Watcher, beginnt `WatcherCounts` neu: dort auf den Zustand warten statt auf den Zähler (R21; Vorschlag, nicht bestätigt).
- `WaitAsync` einer schon fertigen Aufgabe legt keinen Timer an und ignoriert den Abbruch: Wer am Timer die gewählte Grenze abliest, hält die Arbeit fest, bis er ihn gesehen hat; eine Attrappe, die auf Abbruch zählt, prüft das Token im nächsten Schritt selbst, wie der echte Code.
- „In einem Durchgang“ prüft `Growth.AssertLinear` (`tests/Shared`) an der CPU-Zeit des Threads, nie eine Grenze in Sekunden: Unter Last scheiterte jede, und auch das Verhältnis zweier Uhrzeiten taugt dann nichts (Vorschlag, nicht bestätigt; `fix-flaky-tests.md`).
- Vor dem Vorspulen muss auch angekommen sein, was der Code vorher wissen soll (ein Fehler, zwölf Pings): auf ein Zeichen daraus warten, nicht nur auf den Timer.
- Eine Attrappe einer Session antwortet nach `DisposeAsync` weiter und öffnet sofort, anders als die echte: Wer Schließen, spätes Öffnen oder Ersetzen prüft, hält das Öffnen über eine `TaskCompletionSource` an und nimmt für das Gate `SessionGate` (`SessionLifetimeTests`); in `TestApp` `OnClose`, `HangUnlock`, `SilentSince`. `TestApp.Time` ist auch die Uhr der Verbindungen (Review 3.83.0).
- Eine Attrappe, die hängt, endet beim Abbruch-Token wie die Session (`.WaitAsync(token)`), sonst hängt das Aufräumen. Den Abbruch merkt sie sich nicht über `ct.Register(…)`, wenn sie selbst auf das Token wartet (der Callback läuft dann evtl. nie), sondern liest am Ende `ct.IsCancellationRequested`.
- Das Token in einem Callback von `OracleSession.RunAsync` gehört der Session und folgt dem des Aufrufers einen Moment später: nach dem Abbruch darauf warten (`Task.Delay(…, ct)`), nicht sofort `ThrowIfCancellationRequested()` erwarten.
- Eine Klasse, die laut Vertrag nur vom UI-Thread benutzt wird und selbst `await`et oder `Task.Run` startet, läuft im Test auf `UiThread` (`_ui.RunAsync(async () => …)`), sonst läuft ihre Fortsetzung zugleich mit dem nächsten Aufruf. Eine Warteschleife darauf gibt den Thread mit `await Task.Yield()` frei.
- Eine Auto-Property eines NSubstitute-Fakes, die zwei Threads zugleich zum ersten Mal lesen, liefert zwei Instanzen: vorher fest setzen.

## Redundante Tests
Jeder Test kostet Laufzeit und Pflege; ein neuer muss einen Fehler fangen, den kein anderer fängt.
- Gleicher Aufbau oder Aufruf, anderer Wert → ein Fall im `[Theory]`, kein neuer `[Fact]` und keine Reihe gleicher Asserts. Was `InlineData` nicht tragen kann (`TableDetails`, verschiedene Ausnahmen), wählt ein Schalter (`bool withKey`).
- Prüft die Schicht darunter den Fehler schon, testet der neue Test nur, was die obere selbst entscheidet. Geht ein anderer Test den ganzen Weg oder durch dieselbe Ausgangslage, bekommt er den fehlenden Assert; das gilt auch für Integrationstests.
- Kein Test für Sprache oder Bibliothek (Record-Gleichheit, Setter, `System.Text.Json`), für das, was nur der Fake tut, und keiner, dessen Assert nicht scheitern kann.
- Eine neue Einstellung bekommt keinen Test für Standard und Round-Trip, auch kein Enum: `SettingsStoreTests` prüft sie per Reflexion (ein neuer Typ braucht in `Changed` einen Wert). Ausgenommen ist eine `SettingsMap`, sie bekommt einen eigenen Round-Trip. Ein vom Nutzer entschiedener Standardwert kommt in `A_missing_file_gives_the_decided_defaults`.
- Ein Test, der einen Wettlauf nur zufällig trifft, sichert nichts: im Fake anhalten.
- Treiber-Tests eines Spikes weichen den Tests des eigenen Wegs; es bleibt nur, was eine Sperre voraussetzt und der eigene Weg nicht trifft (`PlSqlBehaviorTests`).
- Nie weg: Tests, die einen Review-Befund oder Bugfix festhalten (auch auf einem anderen Weg), und die Invarianten-Tests (`ReadOnlyTests`, `SafeDeleteTests`, `ArchitectureTests`, `ResourceTests`, `DocsTests`) – außer ein anderer Test fängt genau denselben Fehler.
- Vor dem Zusammenlegen jeden Assert der alten Tests abhaken und die Gegenprobe machen (Code brechen, der verbliebene Test muss scheitern). Jede Stelle einzeln brechen: In einem Lauf verdeckt ein Fehler den anderen (Review small-test-gaps; Vorschlag, nicht bestätigt).
