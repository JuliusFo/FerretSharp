# R32 Fehler, Tests und Doku nach dem Tiefen-Review des App-Hosts
Die Befunde des Tiefen-Reviews (`docs/reviews/review-3.84.0-app-host.md`) in **einem** Paket, 2026-12-27. Branch `wp/r32-review-app-host`. Alle Befunde sind behoben, von AH4 und AH10 bleibt ein Rest.

## Was gebaut wurde
- **Schutz der Seite (AH1, AH2):** `pageGuard.js` weist Dateien ab, die aufs Fenster gezogen werden, und nennt die Tasten, deren Browser-Bedeutung entfällt. `shortcuts.js` hängt beides ein, damit gilt es für jedes Fenster. Die Tasten erreichen die Seite weiter: Monaco sucht mit F3 weiter.
- **Fensterplatz (AH3, AH6):** `WindowPlace.Pixels` hält den Platz zusätzlich in physischen Pixeln samt Skalierung (`NativePlacement`, `GetWindowPlacement`). Gesetzt wird so nur, wenn die Monitore verschiedene Skalierungen haben (`WindowPlacement`); sonst bleibt alles, wie WPF es rechnet. Das Feld ist neu ohne neue Version der Datei, eine ältere App übergeht es.
- **Start (AH4, AH7, AH8):** Die WebView2-Runtime wird vor dem ersten Fenster gefragt, ihre Version steht im Log. Jeder Fehler in `OnStartup` endet über `EndFailedStart`.
- **Updates (AH5):** `UpdateState.CheckSilentlyAsync` läuft auch in `Ready`. Findet die Prüfung nichts oder dieselbe Version, bleibt der Download stehen.
- **Beenden (AH10):** Die Fristen stehen in `ExitLimits`, ein Test vergleicht ihre Summe mit `SecondStart.Limit`.

## In der App geprüft (eigene Testinstanz)
- **Datei ziehen (AH1, per CDP):** Vor dem Fix öffnete eine harmlose `.txt` Notepad, danach geschieht nichts.
- **Fensterplatz:** 300,200 mit 1100 × 700, maximiert, minimiert, geschlossen: Der nächste Start ist maximiert, wiederhergestellt steht das Fenster genau dort. Der Pixelweg war dafür in einer Wegwerf-Kopie erzwungen.
- **Ohne WebView2** (`WEBVIEW2_BROWSER_EXECUTABLE_FOLDER` auf einen leeren Ordner): Meldung, Ende mit Code 1.
- **Nicht geprüft:** zwei Monitore mit verschiedener Skalierung (hier nur einer); Ctrl+R mit echter Tastatur; ein echtes Update mit Velopack.

## Bekannte Grenzen
- **AH3:** Ein Platz, den eine ältere Version gemerkt hat, gilt bis zum nächsten Speichern wie bisher. Ein herausgezogener Tab öffnet bei verschiedenen Skalierungen weiter nicht genau unter dem Zeiger (WP-115 K2).
- **AH4:** Lässt sich die Seite trotz Runtime nicht erzeugen, bleibt es beim leeren Fenster mit Fehlerdialog.

## Ohne den Nutzer entschieden – Vorschlag, nicht bestätigt
- **AH1:** Dateien werden überall abgewiesen. Alternative: ein `.sql` öffnet als SQL-Tab.
- **AH2:** Ctrl+R, F5 ohne Belegung, Ctrl+P, Ctrl+F, F3 und Ctrl+G tun außerhalb der App-Belegung nichts mehr, Zoom bleibt. Alternative: `AreBrowserAcceleratorKeysEnabled = false`, dann entfällt auch der Zoom.
- **AH5:** Eine neuere Version ersetzt einen fertigen Download, der dann neu zu laden ist. Alternative: den Download behalten und die neuere erst nach dem Neustart anbieten.
