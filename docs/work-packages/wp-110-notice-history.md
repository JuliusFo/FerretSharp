# WP-110 Meldungsverlauf

Branch `wp/110-notice-history`. Vom Nutzer gewünscht (UX-Ideensammlung 2026-11-19, „finde ich gut“), seit 2026-12-06 ein eigenes Paket.

## Planung
Meldungen der Statusleiste sind flüchtig: Die nächste ersetzt die vorige, und was im Hintergrund passiert (Verbindung verloren), sieht niemand, der gerade woanders arbeitet.

Entscheidungen des Nutzers:
- **Eine Liste für die ganze App**, ihre Zahl steht in jedem Fenster (aus WP-112).
- **Der Plan als Ganzes** (2026-12-21, „Ja, umsetzen“):
  - Die letzten 50 Meldungen, nur im Speicher, hinter einer Glocke in der Statusleiste. Sie zählt ungelesene Warnungen und Fehler, das Öffnen setzt alles auf gelesen.
  - Auf Prod bleiben von Datenbankfehlern nur die Oracle-Codes; Filterwerte und getippte Werte kommen nicht in die Liste. `SqlRedaction` (Vorschlag der Roadmap) passt nicht: Sie sucht Text-Literale in SQL, Meldungen sind Sätze mit Apostrophen. Die Meldung am Fensterrand bleibt, wie sie ist.
  - Fehlerdialoge nur, wenn sie von selbst aufgehen, nicht beim Klick auf „Details“.
  - Ein Verbindungsfehler oder -verlust ist eine Zeile, auch im Hintergrund. Beim automatischen Neuverbinden nur der Verlust und das Ergebnis, nicht jeder Versuch.
  - Dieselbe Meldung hintereinander wird eine Zeile mit „×N“. Ist die Liste voll, gehen gelesene und harmlose Meldungen zuerst.
  - Links bleiben klickbar, solange ihr Ziel da ist, sonst grau.
  - Nicht dabei: Speichern auf der Platte, Filter, Tastenkürzel, die Glocke in Tab-Fenstern (WP-115; deren Meldungen stehen trotzdem in der Liste).

Vorschlag (nicht bestätigt), so gebaut:
- Eine Ablehnung dort, wo der Nutzer gerade klickt („Workspace schreibt gerade“), ist eine Info und zählt nicht als ungelesen.
- Ist die Verbindung einer Meldung unbekannt oder ihr Workspace schon zu, gilt die Prod-Regel.
- Maskiert wird, wo das Log maskiert (`ConnectionProfile.MasksValues`).

## Gebaut
- **Core:** `LoggedErrors.WithoutValues` ersetzt in einem Text jede Kopie einer Datenbankmeldung durch ihre Codes.
- **UI, State:**
  - `NoticeHistory` in `AppWork.Notices`; `NoticeEntry`, `NoticeLevel`, `NoticeSource` (Verbindung oder ganze App).
  - `ShellState.Notify` nimmt Schwere (`level`), Verbindung (`on`), Ausnahme (`error`) und Ersatztext für Prod (`masked`). Ohne Angabe: Fehler mit Ausnahme, Warnung mit Warnungen, sonst Info; Verbindung ist die gerade benutzte.
  - `ShowFailed` für Dialoge, die von selbst aufgehen (`DbCalls.ShowFailure`, Kopieren, Abfrage-Vorschau). `DbResult.Source` trägt die Verbindung des Aufrufs.
  - `ReportConnectionFailure` trägt Verluste und Fehlschläge ein, einmal je Fehler auch nach dem Umzug in ein anderes Fenster (`AppWork.NotedFailures`).
  - `NoticeLink.IsAvailable`; die Links zu Modell-Unterschieden prüfen Verbindung, Workspace und Tabelle.
  - Alle Meldungsstellen durchgesehen: Schwere, Verbindung und Maskierung gesetzt.
- **UI, Komponenten:** `NoticeStatus` in der `StatusBar` (`MenuButton`), `Icons.Notices` (Lucide `bell`). Neue Einträge sind hinterlegt, bis die Liste wieder aufgeht.
- **Texte:** `ShellText.Notices_*`, Englisch und Deutsch.
- **Tests:** `LoggedErrorsTests`, `NoticeHistoryTests` (Liste, Prod, Verbindung, Fenster, Verlust, Neuverbinden), `NoticeStatusTests` (bUnit), `SchemaRefreshTests` (Link).

## Fallen
- Eine Meldung nach einem `await` ohne `on:` hängt an der gerade angezeigten Verbindung – und mit ihr die Maskierung. Steht in `.claude/rules/ui-state.md`.

## Offen
- Benachrichtigung beim Beobachten über den Verlauf: Backlog (Fortsetzung von WP-109).
