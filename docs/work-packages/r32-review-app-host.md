# R32 Fehler, Tests und Doku nach dem Tiefen-Review des App-Hosts → Release 3.85.0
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
- **Gezogener Link:** wird abgewiesen; dass die alte Version ihn geöffnet hätte, ließ sich per CDP nicht zeigen.
- **Nicht geprüft:** angedocktes Fenster; zwei Monitore mit verschiedener Skalierung (hier nur einer); Ctrl+R mit echter Tastatur; ein echtes Update mit Velopack.

## Bekannte Grenzen
- **AH3:** Ein Platz, den eine ältere Version gemerkt hat, gilt bis zum nächsten Speichern wie bisher. Der ganze Weg für verschiedene Skalierungen ist nur gerechnet und an einem Monitor geprüft; ob Windows die Skalierung schon am noch versteckten Fenster wechselt, muss ein Rechner mit zwei Skalierungen zeigen.
- **AH4:** Lässt sich die Seite trotz Runtime nicht erzeugen, bleibt es beim leeren Fenster mit Fehlerdialog.

## Nachtrag: Code-Review
Ein eigener Reviewer, Durchgang 1 am Stand `0f1377ce`: 0 S, 2 M, 6 K. Alles behoben.
- **M: Neue Fenster ohne gemerkten Platz** rechneten bei verschiedenen Skalierungen weiter falsch, ebenso ein herausgezogener Tab (WP-115 K2, bisher Backlog). Beide setzen dort jetzt Pixel; der Tab nimmt die Stelle des Zeigers von Windows.
- **M: Ein angedocktes Fenster** (Win+Pfeil) nannte Windows am Platz davor. Gemerkt wird, wo es zu sehen ist, mit der Skalierung des Monitors dort.
- **K:** „Jetzt prüfen“ auch bei fertigem Download; weitere Browser-Tasten; gezogene Links außer in ein Feld; einmal gespeicherte Autofill-Werte werden beim Start gelöscht; zwei Tests, die zu wenig fingen.

**Durchgang 2** am Stand `45ff96ef`: 0 S, 0 M, 5 K, alles behoben. Eine Korrektur aus Durchgang 1 war falsch und ist zurückgenommen: `WindowState.Normal` stellt ein vorher maximiertes Fenster maximiert wieder her (gemessen). Angedockte Fenster gleicher Größe werden an der Lage erkannt; „Jetzt prüfen“ zeigt bei fertigem Download, dass und wie geprüft wurde; Links nimmt nur ein beschreibbares Feld.

## Entscheidungen des Nutzers (2026-12-27)
Zuerst ohne ihn als Vorschlag gebaut, danach vorgelegt: Es bleibt bei allem, wie es gebaut ist; die Alternativen sind verworfen.

- **AH1:** Dateien und Links werden abgewiesen, Links außer in ein Feld. Alternative: ein `.sql` öffnet als SQL-Tab.
- **AH2:** Ctrl+R, die Neu-laden-Taste, F5 ohne Belegung, Ctrl+(Shift+)P, Ctrl+S, Ctrl+F, F3 und Ctrl+G tun außerhalb der App-Belegung nichts mehr, Zoom bleibt. Alternative: `AreBrowserAcceleratorKeysEnabled = false`, dann entfällt auch der Zoom.
- **AH5:** Eine neuere Version ersetzt einen fertigen Download, der dann neu zu laden ist. Alternative: den Download behalten und die neuere erst nach dem Neustart anbieten.
- **Zoom:** Ctrl+Plus/Minus vergrößert weiter die ganze Seite.
- **Absturzberichte:** abgeschaltet (`IsCustomCrashReportingEnabled` in `HostPage`), für jedes Fenster gleich. In der App geprüft: Der Browser-Prozess läuft mit `--edge-webview-disable-crash-reporting=1`, zwei Seiten in einem Browser-Prozess gehen. Ob WebView2 weiter Abbilder in seinen eigenen Ordner schreibt, sagt Microsofts Doku nicht.
- **WebView2 mitliefern:** nein. Fehlt die Runtime, genügt die Meldung mit der Adresse (AH4).

**Grenze dazu (gemessen):** Eine Version vor dieser Änderung und eine danach können sich nicht gleichzeitig einen WebView2-Ordner teilen, die zweite bleibt leer (`0x8007139F`). Nach dem Ende der App lebt der Browser-Prozess noch etwa 0,5 s; startet das erste Update schneller, bleibt das Fenster leer. Dann hilft: das leere Fenster schließen und neu starten – ein zweiter Start allein holt nur das leere Fenster nach vorn.

## Nachtrag: Code-Review der Absturzberichte (2026-12-27)

Ein eigener Reviewer hat nur die Änderung nach den Entscheidungen gelesen: ein Befund, behoben (Entscheidung des Nutzers: alle).

- **„Hilft ein zweiter Start“ war falsch:** Die Instanz mit dem leeren Fenster lebt und hält den Datenordner, ein zweiter Start zeigt nur sie. Satz oben berichtigt (am Code geprüft: ohne Shell lässt `ExitGuard` das Fenster sofort schließen).
