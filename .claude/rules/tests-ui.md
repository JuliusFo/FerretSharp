---
paths:
  - "tests/FerretSharp.UI.Tests/**"
---

# Tests der State-Klassen (UI.Tests)

Allgemeines, Zeit und Abbruch: `tests.md`; Komponenten: `ui-component-tests.md`.

- `TestApp` verdrahtet Hub, Scopes und Fakes über denselben `ShellController` wie die Shell, ohne zu rendern. Was dessen Ereignisse anstoßen (Tabs und Workspaces abgleichen), läuft erst, wenn der Test pumpt (`TestApp.Pump`; `OpenAsync` tut es). Nur die Datenbankseite baut `FakeDatabase`.
- `FakeDataEditor` spielt Schreiben, Undo/Redo, Commit, DDL, Konflikte und gescheiterte Rollbacks, `TestApp.ReadSql` den Leseweg. Beide lehnen ab wie die Session (`StatementGuard`).
- **Prod ist im Test gesperrt wie in der App** (`TestApp.Profile`): Wer dort schreibt, entsperrt vorher (`UnlockAsync`).
- **Wer einen Commit prüft, schreibt vorher** (`TestApp.WriteAsync`): Das erste Schreiben öffnet die Transaktion des Fakes, Commit, Rollback und `End()` schließen sie; ohne sie gibt es keine `Actions`, kein Undo, und ein Commit erreicht die Session nicht.
- Es gibt keinen Dispatcher: Nach dem ersten Zugriff auf die Session läuft alles auf dem Threadpool. Wer eine Aktion nicht abwartet und dann einen Fake umstellt (`OnCommit`, `ReadSql`), wartet vorher auf ein Signal aus dem Fake.
- `BunitSetup` hebt das Minimum des Threadpools für die ganze Assembly; zum Nachstellen eines Rennens lokal herabsetzen (Wert: Vorschlag, nicht bestätigt).
- Verbinden lädt im Hintergrund das C#-Modell und setzt dessen Beziehungen auf `[]`: vor `SetForeignKeys(FkSource.ClrModel, …)` erst `TestApp.SettleModelAsync(scope)`.
- `ConnectionServiceInjectionTests` schlägt bei `[Inject]` eines verbindungsgebundenen Dienstes an, `SettingsCatalogTests` bei einem `SettingKey` ohne Eintrag.
