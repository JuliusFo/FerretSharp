# R33 Fehler, Tests und Doku nach dem Tiefen-Review von Einstellungen und Tastenkürzeln → Release 3.85.0
Die Befunde des Tiefen-Reviews (`docs/reviews/review-3.84.0-settings-keys.md`) in **einem** Paket, 2026-12-27. Branch `wp/r33-review-settings-keys`. Alle Befunde sind behoben; SK3 (Browser-Tasten) steckt in R32.

## Was gebaut wurde
- **Tasten (SK1, SK2, SK4, SK12):** `shortcuts.js` schickt eine Wiederholung (`e.repeat`) nicht an .NET, hält sie aber weiter vom Browser fern. `ShortcutService.TakeEditFirst` ist die eine Liste der Tasten, vor denen eine offene Zelle ihren Wert abgibt; beide Fensterarten nehmen sie. Ctrl+Enter in einem Dialog erreicht den Dialog.
- **Warnungen (SK5):** `TakenFromEditors` und `TakenFromGrid` gelten beide für globale Aktionen. `DialogEditorKeysTests` vergleicht die Liste mit `editorKeys` in beide Richtungen; die neuen Tasten bleiben damit auch in einem Monaco im Dialog beim Editor.
- **Mehrere Fenster (SK6, SK7):** `ShownSettings` nennt die Einstellungen, die Ansichten beim Rendern lesen, ohne `Changed` zu folgen. Eine neue solche Einstellung gehört dort hinein.
- **Einstellungsseite (SK8, SK9, SK10):** `SettingsCatalog.ChoicesOf`, `DisplaySource.Changed`, `PathInput.RequireFull` in `CachedFileRead` und in den beiden Lesewegen, die eine Datei ändern.
- **`settings.json` (SK11):** Der gespeicherte Eintrag bleibt, nur die Anzeige und Wirkung sind eindeutig. Eine globale Taste geht vor, weil das Grid sie nie sieht.

## Bekannte Grenzen
- **SK10:** Eine heute gespeicherte relative Pfadangabe wird abgelehnt, bis der Nutzer sie vervollständigt; die Datei bleibt, wo sie ist.

## Nachtrag: Code-Review
Ein eigener Reviewer am Stand `2ae19f92`: 0 S, 0 M, 7 K. Alles behoben, ohne weiteren Durchgang.
- Eine doppelt gespeicherte Taste verlieren jetzt alle, die sie haben, sobald sie an eine dritte Aktion oder eine Verbindung geht; sonst lebte der übergangene Eintrag wieder auf. Grid und Formular dürfen dieselbe Taste haben.
- „SQL-Bedingung umschalten“ übernimmt ebenfalls erst den Wert der offenen Zelle; in der Filterleiste des Detailbereichs startet eine gehaltene Taste nur eine Abfrage.
- Die drei Dateipfade der Einstellungsseite und die Audit-Vorlage folgen einem anderen Fenster; „Spalte suchen“ bekommt Ctrl+F ohne falsche Warnung zurück.
- **Ohne eigenen Test:** `Shell` und `SettingsPage` beim Wechsel einer Einstellung (geprüft ist das Tab-Fenster), die Pfadfelder, `JumpTrail`, die Wiederholung im Formular.

## In der App geprüft (eigene Testinstanz, alle Branches zusammen, per CDP)
- **F5 mit offener Zelle:** Das getippte „X“ steht danach als ausstehende Änderung im Grid.
- **Ctrl+Enter gehalten** (acht Wiederholungen) auf einem `INSERT`: eine Zeile.
- **Nicht geprüft:** echte Tastatur; zwei Fenster nebeneinander.

## Entscheidungen des Nutzers (2026-12-27)
Zuerst ohne ihn als Vorschlag gebaut, danach vorgelegt: Es bleibt bei allem, wie es gebaut ist; die Alternativen sind verworfen.

- **SK1:** Keine globale Taste wiederholt sich beim Halten, auch nicht das Wechseln der Tabs. Alternative: für „Nächster/Voriger Tab“ erlauben.
- **SK2:** Wird der Wert der Zelle abgelehnt, lädt F5 nicht neu. Alternative: fragen, ob verworfen werden soll.
- **SK12:** Eine tote Taste wird beim Aufnehmen still übergangen. Alternative: eine Meldung.
- **SK7:** Alt+← und Alt+→ wirken weiter nicht im eigenen Fenster eines Tabs.
