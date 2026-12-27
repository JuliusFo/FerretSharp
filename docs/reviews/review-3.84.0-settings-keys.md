# Tiefen-Review Einstellungen und Tastenkürzel 3.84.0 (2026-12-27)

Der Ablauf wurde noch nie vollständig gelesen: jede Einstellung von der Seite bis zu jedem Leser, jede Taste vom Druck bis zur einen Aktion.

**Grenzen und Invarianten sind ein Vorschlag, nicht bestätigt.** Sie stehen in `.claude/skills/deep-review/flows.md` (`settings-keys`).

Gelesen hat ein Agent, nur lesend, ohne Tests auszuführen (Stand `717c713d`, 3.84.0 plus Unreleased).

**Belege:** **Test** = der Test des Fixes hält die Regel fest. **App** = in der laufenden App geprüft. **Am Code** = im Code verfolgt, nicht ausgeführt.

**Ergebnis:** 0× S, 3× M, 9× K. SK3 ist mit R32 behoben (dort AH2), alle anderen hier. Umgesetzt als R33 (Branch `wp/r33-review-settings-keys`, Protokoll `docs/work-packages/r33-review-settings-keys.md`, Release 3.85.0).

Schwere: **S** Datenverlust, Leck oder die App startet nicht mehr · **M** falsches Verhalten in realistischen Fällen · **K** Kleinkram.

## Invarianten

| # | Invariante (Vorschlag) | Ergebnis |
|---|---|---|
| 1 | Jede Einstellung wirkt sofort überall und nach dem Neustart (Sprache: erst dann, gesagt) | hält für Dienste und Grids; Lücke SK6, SK9 |
| 2 | Jede Einstellung ist erreichbar, auffindbar, zweisprachig, richtig beschrieben | hält bis auf SK8 und den Text in SK7 |
| 3 | Ein Standard an einer Stelle; Werte außerhalb des Bereichs schaden nie, unlesbare kosten nur sich selbst | hält; Rand SK10 |
| 4 | Ein Druck auf ein Kürzel löst genau eine Aktion aus, wo der Fokus ist, und verliert nichts Getipptes | **verletzt: SK1, SK2, SK3**, SK4 |
| 5 | Nie beim Tippen, nie mit AltGr | hält (Ctrl+Alt abgelehnt, ohne Ctrl/Alt nur F-Tasten); Rand SK12 |
| 6 | Konflikte werden erkannt und vor dem Übernehmen gesagt; ein Update nimmt keine Taste weg | Aktionen, Verbindungen, `Yields` halten; Lücke SK5, SK11 |
| 7 | Angezeigte Taste = wirkende Taste; keine Schutz-Einstellung lockert sich still | Schutz hält (Agenten-Server und App-Statements standardmäßig aus, auch bei unlesbarer Datei; Prod steht nicht in `AppSettings`); Anzeige: SK7, SK11 |

## Befunde

| # | Schwere | Ort | Befund → Lösung | Beleg | Stand |
|---|---|---|---|---|---|
| SK1 | M | `shortcuts.js`, `grid.js` | **Eine gehaltene Taste löste ihre Aktion immer wieder aus,** mit Ctrl+Enter auch denselben INSERT.<br>→ Ein Druck, eine Aktion. Rückgängig und Wiederholen im Grid laufen weiter. | Test | behoben |
| SK2 | M | `ShortcutService.TakeEditFirst` | **F5 bei offener Zelle verwarf das Getippte ohne Meldung,** „Filter anwenden“ ebenso, wenn es nicht auf Ctrl+Enter liegt.<br>→ Beide übernehmen erst den Wert; wird er abgelehnt, bleibt die Zelle offen und es wird nicht neu geladen. | Test | behoben |
| SK3 | M | `HostPage` | **Ctrl+R lädt die ganze Seite neu.** | – | R32 (AH2) |
| SK4 | K | `shortcuts.js` | Ctrl+Enter im Dialog „Wert setzen…“ tat bei langem Text nichts. → In einem Dialog gehört die Taste dem Dialog. | Test | behoben |
| SK5 | K | `Shortcuts.cs`, `shortcuts.js` | Die Warnung „nimmt … die Taste weg“ fehlte für viele Tasten (Wortsprünge, Suchen, Sprünge im Grid). → Beide Listen gleich, ein Test vergleicht sie. | Test | behoben |
| SK6 | K | `Shell`, `SatelliteShell`, `SettingsPage` | Eine Einstellung aus einem anderen Fenster zeigte sich erst beim nächsten Rendern; die DDL-Ansicht nannte dann einen anderen Text, als „Speichern“ schrieb. → `ShownSettings` sagt, wann ein Fenster neu zeichnet. | Test | behoben |
| SK7 | K | `JumpTrail`, `SatelliteShell` | Im eigenen Fenster eines Tabs standen Tasten, die dort nicht wirken, und nach einer Änderung die alten. → Taste dort weggelassen, Tooltips folgen, Hinweistext eingegrenzt. | Test, am Code | behoben |
| SK8 | K | `SettingsCatalog` | Die Suche fand die Auswahlwerte nicht („dunkel“). → Sie zählen als Wörter der Zeile. | Test | behoben |
| SK9 | K | `DisplayColumnSettings` | „antwortet nicht“ blieb stehen, wenn die Datei verspätet antwortete. → Die Seite folgt `Changed`. | am Code | behoben |
| SK10 | K | `PathInput.RequireFull` | Ein relativer Pfad für Vorlagen, Anzeigespalten und Ausnahmen galt ab dem zufälligen Arbeitsordner. → Abgelehnt, mit Grund unter dem Feld. | Test | behoben |
| SK11 | K | `ShortcutMap` | Zwei Aktionen mit derselben Taste in `settings.json`: gezeigt bei beiden, gewirkt hat eine. → Nur die wirkende behält sie. | Test | behoben |
| SK12 | K | `KeyChord`, `shortcuts.js` | Tote Tasten (^ und ´) sind nicht zu unterscheiden. → Beim Aufnehmen übergangen. | Test | behoben |

## Fragen an den Nutzer, entschieden 2026-12-27
- **Zurück und Vor im eigenen Fenster eines Tabs (SK7):** Sollen Alt+← und Alt+→ dort wirken? Heute gehören sie nur dem Fenster der Verbindung. → Nein, es bleibt so.
