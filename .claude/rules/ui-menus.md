---
paths:
  - "src/FerretSharp.UI/Components/**/*Menu*"
  - "src/FerretSharp.UI/Components/Common/**"
  - "src/FerretSharp.UI/Components/Grid/FkJump*"
  - "src/FerretSharp.UI/Components/Grid/*ValueChips*"
  - "src/FerretSharp.UI/Components/Grid/ExportMatrix*"
  - "src/FerretSharp.UI/State/Export/**"
  - "src/FerretSharp.UI/State/Shell/*Menu*"
  - "src/FerretSharp.UI/wwwroot/js/dom.js"
---

# Menüs, Export und Zwischenablage

- Jedes Kontext- und Aktionsmenü ist ein `PopoverMenu`, nichts von Hand. Knopf mit Menü: `MenuButton`; Liste einfacher Aktionen: `MoreMenu` mit `MoreMenuItem`; Rechtsklick auf Elemente einer Liste: `ContextMenuHost`.
- `MoreMenuItem.Run` läuft im Handler des Menüs: Der Aufrufer rendert danach selbst (`StateHasChanged`), sonst erscheint sein Dialog erst beim nächsten Rendern.
- Ein neuer Eintrag in Zell-, Spalten-, Verbindungs- oder Gruppenmenüs kommt in einen vorhandenen Baustein, nicht als eigene Zeile: `QuickBar`/`QuickAction` (Einzelaktionen), `MenuEntry` (Textzeilen), `ExportMatrix` (Export), `ValueChips` (Werte), `FkJumpLists` + `FkJumpItem` (FK-Sprünge).
- Menüs mit Filterfeld kaskadieren einen `MenuFilter`, den jeder Baustein selbst fragt; `PopoverMenu KeyNavigation` (dom.js `menuKeys`) gibt dem Feld den Fokus.
- `PopoverMenu` lässt Tasten, Klicks und Pointer-Down nicht heraus – sonst bekäme sie die Zeile, in der das Menü steht (verbinden, ziehen).
- Eine Zeile, die beim Klick verschwindet, nimmt den Fokus mit, Esc und ↑ ↓ erreichen das Menü dann nicht mehr: Umschalter bleiben stehen (`FkJumpSection`).
- `trapFocus` (dom.js, Dialoge) stoppt den Klick, dessen Druck in der Box begann (Text markieren): Chromium schickt ihn an den Hintergrund.
- **Kopieren und Speichern** aus Menüs über `ExportActions`: Dateien entstehen erst nach dem Speichern-Dialog, im Hintergrund in eine temporäre Datei, mit Abbrechen in der Statusleiste (`SaveRowsAsync`/`SaveAllRowsAsync`, `BackgroundReads`) – nie im UI-Thread, nie mit `File.WriteAll…` auf eine vorhandene Datei (R20, A13). Was dem Lesen fehlt (ausstehende Änderungen), sagt die Meldung.
- Ein Lesen auf einer eigenen Session (Zeitreise, beobachteter Tab) hält den Workspace nicht: `ReadingIn` fragt, was seine Session belegt, `ReadingFor`, was mit Verbindung oder Workspace endet (R20, A25).
- Text, der erst nach einem Lesen im Hintergrund feststeht, kommt über den Host in die Zwischenablage (`IClipboardService`): `navigator.clipboard` verweigert ohne Fokus, und das Menü ist dann schon zu.
