---
paths:
  - "src/FerretSharp.UI/State/Shell/**"
  - "src/FerretSharp.UI/State/Tabs/**"
  - "src/FerretSharp.UI/State/Workspaces/**"
  - "src/FerretSharp.UI/State/Links/**"
  - "src/FerretSharp.UI/State/Connections/ConnectionHub*"
  - "src/FerretSharp.UI/State/Connections/ShellWindow*"
  - "src/FerretSharp.UI/Components/Shell/**"
  - "src/FerretSharp.UI/Components/Grid/TabView*"
  - "src/FerretSharp.UI/Components/Grid/DetailPaneView*"
  - "src/FerretSharp.UI/Components/Ddl/RolloutDialog*"
  - "src/FerretSharp.UI/*.razor*"
  - "tests/FerretSharp.UI.Tests/State/Shell/**"
  - "tests/FerretSharp.UI.Tests/State/Tabs/**"
  - "tests/FerretSharp.UI.Tests/State/Workspaces/**"
---

# Fenster, Satelliten und Tabs

## Mehrere Fenster (WP-112, ADR 0065)
- Was für die ganze App gilt (Workspaces, Tabs, Schreibvorgänge, Gates, Halte), liegt in `AppWork`; was einem Fenster gehört (Seite, angezeigte Verbindung, Dock, Dialoge), in dessen `ShellState`. Jede offene Verbindung gehört genau einem Fenster (`Hub.WindowOf`); `Window.Open` sind die eigenen, `Hub.Open` alle.
- Eine Aktion für eine Verbindung eines anderen Fensters geht an dessen Shell (`ShellState.OtherWindowOf`, `ShellController.HandleAgentRequest`), nie in die eigene. Vorschlag (nicht bestätigt): neue Wege, die eine Verbindung von außen öffnen (Links, Agenten), ebenso weiterleiten.
- Was über ein `await` hinweg läuft, fragt danach neu, in welchem Fenster die Verbindung jetzt ist (`WorkspaceLifecycle.ShellOf(scope)`), und rendert und meldet dort. Das gilt auch für den Aufrufer: `RequestTabCommand` erreicht nur die Ansichten des `ShellState`, an dem es aufgerufen wird.
- Was eine Verbindung in ein anderes Fenster bringt (Verschieben, Schließen eines Nebenfensters), geht durch `WorkspaceLifecycle.Refusal`.
- App-weite Dateien (Verbindungen, Recent, Gruppen …) liest nur die Shell des Hauptfensters – sonst ersetzt jedes neue Fenster, was nur im Speicher steht.

## Tab in eigenem Fenster (WP-115, ADR 0066)
- Ein Tab mit `Satellite` steht nicht in der Leiste (`InBar` false) und ist nie `ActiveTab`. Was über die Leiste läuft („Andere schließen“, Wechseln, Rückfall nach dem Schließen), nimmt `BarTabs`/`Workspace.Bar`, nicht `Tabs`.
- Was den Tab zeigen soll, geht über `ActivateTab`, `ShowTab` bzw. `ShowOpen` (holt das Fenster des Satelliten nach vorn), nie über `workspace.Activate`.
- Ein `Open*`-Weg ohne Workspace-Angabe nimmt `OpeningWorkspace`/`OpeningSource`, nie `ActiveWorkspace`/`ActiveTab` – sonst landet ein Sprung aus dem Satelliten im Workspace, den das Fenster gerade zeigt. Das gilt nur für den Klick selbst: Was nach einem Warten öffnet, merkt sich beim Klick, ob ein Satellit fokussiert war, und nennt seinen Workspace (`OpenPendingSql`).
- Getrennt oder verloren wartet der Satellit (`IsWaiting`): Wer Workspaces einer Verbindung leert, geht über `ClearWorkspaces` – beim Trennen direkt nach `SaveTabs`, ohne `await` dazwischen (die Fenster warten über den Index der gespeicherten Liste). Es beendet auch die Arbeit der Tabs (`StopWork`, nicht `Leave` – das schlösse die wartenden Fenster).
- Ein Dialog über den `ShellState` erscheint im Fenster der Verbindung; einer, der beim Tab bleiben soll, gehört in die Komponente. Ein Hinweis (`Notify`) erscheint in beiden.
- Ein modaler Dialog der Shell sperrt den Satelliten nicht: Was der Dialog von einer Komponente übernimmt (Plan, Rückmeldungen), prüft beim Lauf, ob sie noch da ist und dasselbe zeigt (`RolloutSource.Valid`).

## Vorschau-Tab, Detailbereich und Tab-Zustand
- Einen Vorschau-Tab (WP-90) ersetzt nur, wer `ShellState.CanReplace` fragt – das Ersetzen baut die Ansicht ab wie das Schließen. Wege, die Tabs ohne Zutun des Nutzers schließen, rufen `CloseTab(…, remember: false)`, sonst kommen sie mit „Wieder öffnen“ zurück.
- `TableTab.KeepOpen()` meldet nichts, auch ein `MarkDirty` danach nicht: danach `NotifyChanged` rufen, sonst bleibt der Titel kursiv.
- Der Tab eines Detailbereichs (`TableTab.Detail.Tab`, WP-114) steht nicht in `WorkspaceTabs.TableTabs`: Was über alle Tabellen-Tabs läuft (neu laden nach Schreiben/Commit/Rollback, neue Struktur nach DDL, `ConfirmLinks`), nimmt ihn ausdrücklich mit oder erreicht ihn über den Host (`DetailPane.ReloadsOn`).
- Wer über `DetailPane.Open`/`Tab` entscheidet, hört auf `DetailPane.Changed` – `DetailPaneView` ändert den Zustand von innen und rendert nur sich selbst.
- Was ein Tab aus seiner Struktur liest und hält (`TableTab.Inspection`), verwirft `TableTab.UseStructure`: DDL lädt die Struktur neu, der Tab bleibt.
- Filterzeilen eines Tabs nur über die Methoden von `TableTab` ändern (`SetFilterRows`, `AddFilterRow`, `MoveFilterRow` …), nie `FilterRows` direkt: Sie halten die Reihenfolge „ohne Gruppe, dann Gruppe für Gruppe“, der Index einer Zeile ist der ihrer Bedingung.
