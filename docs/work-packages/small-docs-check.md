# Klein: Doku aufgeteilt und gekürzt, geprüft per Test → kein Release (nur Doku und Tests)
Auftrag (2026-12-22): Roadmap und Backlog sollen nicht je eine große Datei sein; danach die Frage, was am Ablauf zu ändern ist, damit das Aufräumen nicht immer wieder von Hand nötig wird.

## Gebaut
- Roadmap: die Planung je Paket steht in der Datei des Pakets, `docs/roadmap.md` ist nur noch die Übersicht. Backlog: je Bereich eine Datei unter `docs/backlog/`. Reviews: `docs/reviews/` mit eigener Übersicht.
- Paket-Index: eine kurze Zeile je Paket (Richtwert 120 Zeichen für das Thema, Entscheidung des Nutzers). Klassennamen, die nur im Index standen, stehen in den Protokollen unter „Weitere Stellen im Code“; gesucht wird im ganzen Ordner.
- Ursache des Wachstums (Index 17 → 114 KB, Backlog 43 → 96 KB seit Mitte Oktober): Die Regeln standen in der Doku, geprüft hat sie niemand. `DocsTests` (Core.Tests) prüft jetzt: Indexzeile höchstens 300 Zeichen; jede Paketdatei steht im Index oder, mit „(geplant)“ in der Überschrift, in der Roadmap; relative Links und Anker in `docs/`, `README.md` und `CLAUDE.md` führen irgendwohin.
- `ship-wp`: Backlog beim Abschluss nachziehen. `complete-code-review`: Der Doku-Agent prüft jeden Backlog-Eintrag gegen den Code.

## Bewusst nicht
- Größengrenzen für Backlog und Protokolle: Ausführliche Einträge sind dort gewollt, gelesen wird nur die Datei des Bereichs.
- `CHANGELOG.md` aufteilen: Release-Workflow und Update-Dialog lesen es.

## Fallen
- Reine Doku-Commits gehen ohne PR auf `main`, die CI meldet einen Fehler dort erst nach dem Push – `DocsTests` deshalb vorher lokal laufen lassen (`CLAUDE.md`, Abschnitt 6).
- Nicht geprüft: ob einzelne Einträge des Backlogs im Code schon erledigt sind (macht das nächste Gesamt-Review).
