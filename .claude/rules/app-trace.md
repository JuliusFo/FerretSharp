---
paths:
  - "src/FerretSharp.AppTrace/**"
  - "src/FerretSharp.Core/AppTrace/**"
  - "src/FerretSharp.Core/ClrModel/Usage/AssemblyMethods.cs"
  - "tests/FerretSharp.FakeEfApp/**"
  - "tests/**/AppTrace*"
---

# Statements der App: Mitschnitt und Aufrufstapel (WP-33, WP-45, ADR 0023)

- Feldliste fest (`EfEvents.PayloadSpecs`), nie Connection-String oder Parameter. Aus dem Stapel gehen nur Typ, Methode, Datei und Zeile weiter.
- **Der Aufrufer steht nicht an `CommandExecuted`:** Mit Oracle und `async` kommt es nach einem echten `await`; SQLite versteckt das, weil es synchron endet. Alles am Aufrufer deshalb auch gegen Oracle testen. Er kommt aus `CommandExecuting`, `ConnectionOpening`, `SaveChangesStarting` (`CallSite`: eigener Stapel, sonst der letzte bekannte desselben Contexts).
- **Eine Kette endet an der `AsyncStateMachineBox`:** Darunter steht, wer die Methode aufgeweckt hat, nicht, wer sie aufgerufen hat.
- Ein Stapel ganz ohne eigene Methode ist dreierlei: Fortsetzung (`Continues`, der letzte Aufrufer gilt weiter), eine Bibliothek, die selbst abfragt (`Foreign`), oder unbekannt (`Unknown`, der Rundown fehlt). Die letzten beiden bekommen keine Stelle; wer unsicher ist, nimmt nie die vorige (Review WP-45).
- `TraceLog` nur für die Adressen des Stapels: Felder der Bridge-Events dekodiert es nicht (`BridgePayload`), der Provider hat dort keinen Namen (GUID vergleichen), IL-Maps gibt es nicht heraus, sein eigener Rundown wartet ohne Limit auf ein erstes Event. `TrimLiveSessionState` nur im Callback; danach gelten alte `CallStackIndex` nicht mehr.
- Rundown (`MethodRundown`): IL-Map **vor** ihrer Methode, live **danach**. Er kommt erst mit dem Stopp der Session, gelesen werden muss gleichzeitig. Ein angehaltener Prozess liefert ihn nie: immer Zeitlimit und Schließen des Stroms.
- **Eine Session, die niemand mehr liest:** erst `EventStream` schließen, dann `Stop` – sonst wartet die App beim Schreiben und beantwortet kein weiteres Anhängen. Endet sie, während eine neuere mit demselben Provider läuft, bleibt die neuere stumm: Ein neues Anhängen wartet auf das Ende der alten (`_givenUp`; Review WP-45). Tests mit angehaltener App lassen sie danach weiterlaufen und hängen sich neu an.
- `PEReader`/`MetadataReader` nach `Dispose` zu lesen wirft nicht, sondern beendet den Prozess: vorher prüfen (`AssemblyMethods`, `StackResolver`).
- Adressen im Stapel sind Rücksprungadressen: `JitMethods.Find` zieht eins ab.
- Modulpfade nennt ein fremder Prozess: dynamische Assemblies haben nur einen Namen (`DynamicProxyGenAssembly2`). Eine Ausnahme beim Auflösen darf den Mitschnitt nie beenden (`StackResolver.Read`).
- Namen des Compilers sind verschachtelt (`<<Main>$>b__0_1`, `<<Load>b__3_0>d`): nur über `Callers.Of` auflösen.
- Vom Compiler Erzeugtes ist keine Stelle: `<>n__0` ruft `base.SaveChangesAsync()` für ein `async`-Override auf.
- Ein Test, der Stellen prüft, wartet vor dem Start der App auf `MethodsRead` und schreibt jede Abfrage als eine Anweisung: Im Release-Build zeigt `var q = …; q.ToList();` auf die erste Zeile.
