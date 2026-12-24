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
- Ein Stapel ganz ohne eigene Methode ist zweierlei: Fortsetzung (`Continues`, der letzte Aufrufer gilt weiter) oder eine Bibliothek, die selbst abfragt (`Foreign`, bekommt keine Stelle).
- `TraceLog` nur für die Adressen des Stapels: Felder der Bridge-Events dekodiert es nicht (`BridgePayload`), der Provider hat dort keinen Namen (GUID vergleichen), IL-Maps gibt es nicht heraus, sein eigener Rundown wartet ohne Limit auf ein erstes Event. `TrimLiveSessionState` nur im Callback; danach gelten alte `CallStackIndex` nicht mehr.
- Rundown (`MethodRundown`): IL-Map **vor** ihrer Methode, live **danach**. Er kommt erst mit dem Stopp der Session, gelesen werden muss gleichzeitig. Ein angehaltener Prozess liefert ihn nie: immer Zeitlimit und Schließen des Stroms.
- Adressen im Stapel sind Rücksprungadressen: `JitMethods.Find` zieht eins ab.
- Modulpfade nennt ein fremder Prozess: dynamische Assemblies haben nur einen Namen (`DynamicProxyGenAssembly2`). Eine Ausnahme beim Auflösen darf den Mitschnitt nie beenden (`StackReader.Read`).
- Vom Compiler Erzeugtes ist keine Stelle: `<>n__0` ruft `base.SaveChangesAsync()` für ein `async`-Override auf.
- Ein Test, der Stellen prüft, wartet vor dem Start der App auf `MethodsRead` und schreibt jede Abfrage als eine Anweisung: Im Release-Build zeigt `var q = …; q.ToList();` auf die erste Zeile.
