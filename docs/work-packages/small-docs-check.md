# Klein: Doku aufgeteilt und gekürzt, geprüft per Test → kein Release (nur Doku und Tests)
Auftrag (2026-12-22): Roadmap und Backlog sollen nicht je eine große Datei sein; danach die Frage, was am Ablauf zu ändern ist, damit das Aufräumen nicht immer wieder von Hand nötig wird.

## Gebaut
- Roadmap: die Planung je Paket steht in der Datei des Pakets, `docs/roadmap.md` ist nur noch die Übersicht. Backlog: je Bereich eine Datei unter `docs/backlog/`. Reviews: `docs/reviews/` mit eigener Übersicht.
- Paket-Index: eine kurze Zeile je Paket (Richtwert 120 Zeichen für das Thema, Entscheidung des Nutzers). Klassennamen, die nur im Index standen, stehen in den Protokollen unter „Weitere Stellen im Code“; gesucht wird im ganzen Ordner.
- Ursache des Wachstums (Index 17 → 114 KB, Backlog 43 → 96 KB seit Mitte Oktober): Die Regeln standen in der Doku, geprüft hat sie niemand. `DocsTests` (Core.Tests) prüft jetzt: Indexzeile höchstens 300 Zeichen; jede Paketdatei steht im Index oder, mit „(geplant)“ in der Überschrift, in der Roadmap, nie in beiden (nur ein Link auf einen Abschnitt darf bleiben, WP-94 Stufe 2); relative Links, Bilder und Anker in `docs/`, `README.md` und `CLAUDE.md` (Markdown und HTML) führen in genau dieser Schreibweise zu etwas im Repo.
- `ship-wp`: Backlog beim Abschluss nachziehen. `complete-code-review`: Der Doku-Agent prüft jeden Backlog-Eintrag gegen den Code.

## Bewusst nicht
- Größengrenzen für Backlog und Protokolle: Ausführliche Einträge sind dort gewollt, gelesen wird nur die Datei des Bereichs.
- `CHANGELOG.md` aufteilen: Release-Workflow und Update-Dialog lesen es.

## Fallen
- Reine Doku-Commits gehen ohne PR auf `main`, die CI meldet einen Fehler dort erst nach dem Push – `DocsTests` deshalb vorher lokal laufen lassen (`CLAUDE.md`, Abschnitt 6).
- Backlog am 2026-12-22 einmal ganz gegen den Code geprüft (201 Einträge, einer ganz gestrichen, sonst erledigte Teilpunkte, Doppelungen und alte Namen); das nächste Gesamt-Review wiederholt es.

## Nachtrag: Code-Review (2026-12-22)
Entscheidung des Nutzers: „Alle beheben“.
- 1 (M) Meldungen waren auf 50 Zeichen gekürzt (`Assert.Empty`): behoben, auch in `ChangelogTests`.
- 2 (M) HTML-Verweise (`src`, `srcset`, `href`, also alle Screenshots im README) ungeprüft: behoben; der Doku-Agent prüft Links wieder dort, wo `DocsTests` nicht hinsieht.
- 3 (M) Falsche Groß-/Kleinschreibung war unter Windows grün und erst in der Linux-CI rot: behoben, die Namen werden wie geschrieben verglichen.
- 4 (M, Sicherheit) `//host/share/a.md` in einem Link wurde zum Netzwerkpfad (SMB-Anmeldung beim Testen eines fremden PRs): behoben, Ziele außerhalb des Repos werden vor jedem Dateizugriff gemeldet.
- 5 (K) Gebautes Paket noch in der Roadmap fiel nicht auf: behoben.
- 6 (K) Umbenannte Überschrift „Übersicht“ schaltete die Längenprüfung ab: behoben, fehlende Paketzeilen sind ein Fehler.
- 7 (K) `DocsTests` unter „Nie weg“ in `.claude/rules/tests.md`: vom Nutzer bestätigt.
- Verworfen: 300 Zeichen je Indexzeile als eigene Festlegung – stand im Vorschlag, den der Nutzer freigegeben hat.
