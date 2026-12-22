---
paths:
  - "src/FerretSharp.UI/Components/Pages/*Settings*"
  - "src/FerretSharp.UI/State/Settings/**"
  - "src/FerretSharp.UI/State/Shell/Shortcut*"
  - "src/FerretSharp.UI/State/Shell/ShellActions*"
  - "src/FerretSharp.UI/wwwroot/js/shortcuts.js"
  - "src/FerretSharp.Core/Settings/**"
---

# Einstellungen und Tastenkürzel

## Neue Einstellung
- Eigener `SettingKey` mit Eintrag in `SettingsCatalog`: Beschriftung und Hinweis stehen nur dort. Die Zeile ist eine `SettingsRow`, eine Auswahl weniger Werte eine `SettingsChoice` (Werte in `SettingsOptions`); ein Hinweis mit Code als `Hint`-Fragment, Notizen daneben tragen `@Filter.HideClass(SettingKey.X)`. `SettingsRowsTests` prüft jeden Key genau einmal.
- Jeder größere Bereich ist eine eigene Abschnittskomponente neben `SettingsPage` (Basis `SettingsSection`).
- Speichern nur über `UpdateAsync` der Basis bzw. `Shell.TrySaveSettingsAsync(…)`: Die Einstellung gilt sofort, scheitert die Datei, kommt „nicht gespeichert“.

## Neue Tastenaktion
- Eintrag in `ShortcutAction` und `ShortcutMap.Definitions` (der Name ist der Schlüssel in `settings.json`) **ohne Standardtaste** (Entscheidung des Nutzers: Eine Vorgabe könnte ihm eine selbst vergebene Taste wegnehmen). Einzige Ausnahme: Ctrl+1 … 9 als nachgebende Vorgabe (`Yields`, ADR 0056), weitere nur mit Entscheidung des Nutzers. Für eine nachgebende Vorgabe ohne eigenen Eintrag nie „keine Taste“ speichern, sonst kommt sie nie zurück.
- Global: ein Eintrag in der Tabelle `ShellActions` (sonst scheitert `ShellActionsTests`). Lokal: `ShortcutService.Is` bzw. `setLocal` in `shortcuts.js`.
- Globale Tasten fängt `shortcuts.js` in der Capture-Phase am Document und schickt sie an den aktiven Tab. Hat eine Taste an einer Stelle im Tab eine eigene Bedeutung (Ctrl+Enter im Zelleditor), braucht sie einen lokalen Eintrag in `ShortcutService.LocalCombos`, sonst wirkt sie still auf den Tab. Durchgelassen erreicht sie auch alles darunter, das Enter selbst wertet (`ValuePicker`): dort ausnehmen.
