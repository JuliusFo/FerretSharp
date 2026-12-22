# WP-110 Meldungsverlauf → Release 3.83.0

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

## E2E
Testinstanz gegen den eigenen Container `ferret-wp110` (Port 1564) mit drei Verbindungen (Dev, Test, Prod), Klicks mit echter Windows-Eingabe.
- Gefunden und behoben:
  - Der Toast verdeckte die offene Liste. Sie liegt jetzt darüber.
  - Eine kurze Liste schwebte weit über der Glocke (Platz nach geschätzter Höhe). Sie hängt jetzt mit der Unterkante über der Statusleiste und wächst nach oben.
  - Der Prod-Text eines kopierten Links endete mit einem Doppelpunkt vor nichts.
- Nicht im E2E geprüft (nur Unit-Tests): Links zu Modell-Unterschieden, automatisches Neuverbinden, Speicherfehler beim Export.

## Fallen
- Eine offene Liste nimmt neue Meldungen sofort als gelesen, auch wenn sie in einem anderen Fenster offen steht; der Eintrag bleibt dort hinterlegt.
- Eine Meldung nach einem `await` ohne `on:` hängt an der gerade angezeigten Verbindung – und mit ihr die Maskierung. Steht in `.claude/rules/ui-state.md`.

## Offen
- Benachrichtigung beim Beobachten über den Verlauf: Backlog (Fortsetzung von WP-109).

## Nachtrag: Code-Review (2026-12-21)
Entscheidung des Nutzers: „Alle beheben“. Alle Befunde nachgelesen und behoben, je mit Test außer wo genannt.
- M1 Zeilen als C#-Objekte oder HasData kopiert: Die Warnung nannte den Zellwert, auch auf Prod. Behoben (`ShellState.NotifyNamingValues`).
- M2 LINQ aus Filtern: „Nicht übernommen“ nannte den Filterwert, auch auf Prod. Behoben in `LinqMenu` und `TableMenuBody` (Test nur für `LinqMenu`).
- M3 Gescheiterte Anmeldung und aufgegebenes Neuverbinden behielten auf Prod den Datenbanktext (Logon-Trigger). Behoben (`ConnectionError.ToException`); der Toast nach dem Aufgeben nennt jetzt auch den ORA-Code.
- M4 Ein Verlust während einer Aktion ergab zwei Fehler, mit Anzeigenamen oder Audit-Hervorhebung mehr. Behoben: Ein Verlust-Fehler steht nicht noch einmal in der Liste, solange die Verbindung verloren ist (`ShellState.IsNotedAsLoss`); Dialog und Toast bleiben.
- M5 Ein Link, geklickt in der Liste eines anderen Fensters, wirkte tot. Behoben: Das Fenster der Verbindung kommt nach vorn.
- K1 Eine Kopie mit ORA-Fehler und ein im Hintergrund abgelehnter Export zählten als Info. Behoben: Fehler mit Datenbankfehler als Ursache, Warnung bei `ShowFailure(…, inBackground: true)`.
- K2 „Ein getippter Wert …“ stand auf Prod auch bei Ablehnungen ohne Wert. Behoben (`GridFill.Masked`, `GridEdit.NamesValue`).
- K3 Meldungen nach einem Lesen hingen an der gerade gezeigten Verbindung. Behoben (Test nur für `CellCopies`).
- Zweiter Durchgang, zwei neue Befunde, Entscheidung des Nutzers: „Beheben und pushen“.
  - N1 (Folge der Korrektur zu M5) Steht der Tab in einem eigenen Fenster, verdeckte ihn das Fenster der Verbindung. Behoben: erst das Fenster der Verbindung, dann der Tab.
  - N2 Bei einem Verlust während des Modellabgleichs fehlte im Verlauf auch, was die Meldung sonst sagte. Behoben: Weggelassen wird nur, was nichts außer dem Verlust sagt.
  - Test ergänzt: Zeilen aus Prod kopiert, inzwischen Dev gezeigt.
- Nicht noch einmal im E2E geprüft, nur per Unit-Test.

## Weitere Stellen im Code
Aus dem Index übernommen: `SourceOf`.
