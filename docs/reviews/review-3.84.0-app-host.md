# Tiefen-Review App-Host 3.84.0 (2026-12-27)

Der Ablauf wurde noch nie vollständig gelesen: was der WPF-Host um die Oberfläche herum tut, vom Prozessstart über Fenster, WebView2 und Updates bis zum Ende des Prozesses.

**Grenzen und Invarianten sind ein Vorschlag, nicht bestätigt.** Sie stehen in `.claude/skills/deep-review/flows.md` (`app-host`).

Gelesen hat ein Agent, nur lesend, ohne Tests auszuführen (Stand `717c713d`, 3.84.0 plus Unreleased). Verhalten des WebView-Forks, von WPF und WebView2 stammt aus deren öffentlichen Quellen.

**Belege:**
- **App** = in der laufenden App nachgestellt.
- **Test** = der Test des Fixes hält die Regel fest.
- **Am Code** = im Code verfolgt, nicht ausgeführt.

**Ergebnis:** 0× S, 4× M, 5× K, dazu Testlücken. Alle Befunde sind behoben, von den Testlücken und AH4 bleibt ein Rest (Backlog). Umgesetzt als R32 (Branch `wp/r32-review-app-host`, Protokoll `docs/work-packages/r32-review-app-host.md`, Release 3.85.0).

Schwere: **S** Datenverlust, Leck oder die App startet nicht mehr · **M** falsches Verhalten in realistischen Fällen · **K** Kleinkram.

## Invarianten

| # | Invariante (Vorschlag, nicht bestätigt) | Ergebnis vor R32 |
|---|---|---|
| 1 | Ein Start zeigt ein Fenster, gibt an die laufende Instanz ab oder sagt, warum nicht | Lücke: **AH4**, Rand AH7, AH8 |
| 2 | Das Ende verliert nichts und lässt nichts zurück; jede Wartezeit hat eine Grenze | Hält, Rand AH7 |
| 3 | Eine tote Seite wird bemerkt, neu geladen oder gemeldet; ein Neuladen geschieht nie aus Versehen | Absturz hält. Lücke: **AH2** |
| 4 | Updates kommen nur aus dem eigenen Repo, installieren nur auf Klick und nach der Frage nach offener Arbeit, und ein Fehler lässt sich überwinden | Lücke: AH5 |
| 5 | Ein Fenster erscheint sichtbar, auf dem gemerkten Monitor und in gemerkter Größe | Hält nur bei gleicher Skalierung: **AH3**, AH6 |
| 6 | Von außen kommt nichts ungeprüft hinein, und nur geprüfte Adressen verlassen die App | Pipes, Argumente und Prozessstarts halten. Lücke: **AH1** |
| 7 | Geheimnisse stehen nur im Credential Manager; Log und Dateien des Hosts tragen keine Werte | Hält im eigenen Code, Verdacht AH9 |

## Befunde

| # | Schwere | Ort | Befund → Lösung | Beleg | Stand |
|---|---|---|---|---|---|
| AH1 | M | `HostPage` | **Eine aufs Fenster gezogene Datei öffnet Windows mit ihrem Programm,** eine `.bat` oder `.exe` startet. Der Filter „nur https“ sieht nur Navigationen, nicht neue Fenster.<br>→ Die Seite weist Dateien ab (`pageGuard.js`); Links in ein neues Fenster zählt ein Test auf. | App | behoben |
| AH2 | M | `HostPage`, `shortcuts.js` | **Ctrl+R (auch F5 mit anderer Belegung) lädt die Seite neu** und verwirft Getipptes ohne Frage; Ctrl+P und F3 öffnen Fenster des Browsers.<br>→ Diese Tasten verlieren ihre Browser-Bedeutung, Zoom bleibt. | Test | behoben |
| AH3 | M | `WindowHost` | **Bei Monitoren mit verschiedener Skalierung kommt ein Fenster nicht auf seinen Monitor zurück,** das Hauptfenster startet jedes Mal zentriert.<br>→ Der Platz wird auch in Pixeln gemerkt und bei verschiedenen Skalierungen so gesetzt. | Test der Regel, nicht an zwei Monitoren gemessen | behoben |
| AH4 | M | `App.StartAsync` | **Fehlt die WebView2-Runtime, bleibt ein leeres Fenster,** das den Datenordner sperrt.<br>→ Vor dem Fenster geprüft: Meldung mit Adresse der Runtime, Ende. Scheitert die Seite aus einem anderen Grund, bleibt es beim leeren Fenster. | App | behoben, Rest Backlog |
| AH5 | K | `UpdateState` | Ein heruntergeladenes Update, das sich nicht installieren lässt, wurde immer wieder angeboten, die reparierte Version nie gefunden. → Auch dann wird still geprüft, eine andere Version ersetzt es. | Test | behoben |
| AH6 | K | `WindowHost.PlaceOf` | Minimiert geschlossen, vergaß das Fenster „maximiert“. → Windows weiß es, `NativePlacement` fragt. | App | behoben |
| AH7 | K | `DialogService`, `App.OnStartup` | Ein Fehler ohne Fenster warf im Fehlerdialog selbst, ein früher Fehler beim Start ließ einen Prozess ohne Fenster zurück. → Dialog ohne Besitzer; der ganze Start endet mit Meldung. | am Code | behoben |
| AH8 | K | `UnfinishedExit` | Ein gescheiterter Start löschte den Hinweis „beim letzten Mal ging verloren …“, den niemand gelesen hatte. → Gelöscht wird nur, was diese Sitzung gelesen oder geschrieben hat. | Test | behoben |
| AH9 | K | `HostPage` | WebView2 darf Eingaben fürs Autofill speichern. → Abgeschaltet. | am Code | behoben |
| AH10 | K | Tests | Fristen des Beendens, Adressregel und Fensterplatz ohne Test. → Als Regeln in `UI/State/Host`. Offen: Pipes, Reihenfolge in `OnExit`. | – | zum Teil, Backlog |

## Fragen an den Nutzer, entschieden 2026-12-27
- **Zoom per Tastatur (AH2):** Ctrl+Plus/Minus vergrößert weiter die ganze Seite. Soll das bleiben? → Ja.
- **Absturzberichte:** WebView2 kann nach einem Absturz Berichte an Microsoft senden, die Speicherinhalt enthalten können. Abschalten (`IsCustomCrashReportingEnabled`)? → Ja, in R32 abgeschaltet.
- **WebView2 mitliefern:** `Setup.exe` könnte eine fehlende Runtime selbst installieren (Velopack `--framework webview2`, nicht geprüft). → Nein, die Meldung beim Start genügt.
