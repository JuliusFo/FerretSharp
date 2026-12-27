# R33 Fehler, Tests und Doku nach dem Tiefen-Review von Einstellungen und Tastenkürzeln
Die Befunde des Tiefen-Reviews (`docs/reviews/review-3.84.0-settings-keys.md`) in **einem** Paket, 2026-12-27. Branch `wp/r33-review-settings-keys`. Alle Befunde sind behoben; SK3 (Browser-Tasten) steckt in R32.

## Was gebaut wurde
- **Tasten (SK1, SK2, SK4, SK12):** `shortcuts.js` schickt eine Wiederholung (`e.repeat`) nicht an .NET, hält sie aber weiter vom Browser fern. `ShortcutService.TakeEditFirst` ist die eine Liste der Tasten, vor denen eine offene Zelle ihren Wert abgibt; beide Fensterarten nehmen sie. Ctrl+Enter in einem Dialog erreicht den Dialog.
- **Warnungen (SK5):** `TakenFromEditors` und `TakenFromGrid` gelten beide für globale Aktionen. `DialogEditorKeysTests` vergleicht die Liste mit `editorKeys` in beide Richtungen; die neuen Tasten bleiben damit auch in einem Monaco im Dialog beim Editor.
- **Mehrere Fenster (SK6, SK7):** `ShownSettings` nennt die Einstellungen, die Ansichten beim Rendern lesen, ohne `Changed` zu folgen. Eine neue solche Einstellung gehört dort hinein.
- **Einstellungsseite (SK8, SK9, SK10):** `SettingsCatalog.ChoicesOf`, `DisplaySource.Changed`, `PathInput.RequireFull` in `CachedFileRead` und in den beiden Lesewegen, die eine Datei ändern.
- **`settings.json` (SK11):** Der gespeicherte Eintrag bleibt, nur die Anzeige und Wirkung sind eindeutig. Eine globale Taste geht vor, weil das Grid sie nie sieht.

## Bekannte Grenzen
- **SK10:** Eine heute gespeicherte relative Pfadangabe wird abgelehnt, bis der Nutzer sie vervollständigt; die Datei bleibt, wo sie ist.

## Ohne den Nutzer entschieden – Vorschlag, nicht bestätigt
- **SK1:** Keine globale Taste wiederholt sich beim Halten, auch nicht das Wechseln der Tabs. Alternative: für „Nächster/Voriger Tab“ erlauben.
- **SK2:** Wird der Wert der Zelle abgelehnt, lädt F5 nicht neu. Alternative: fragen, ob verworfen werden soll.
- **SK12:** Eine tote Taste wird beim Aufnehmen still übergangen. Alternative: eine Meldung.
