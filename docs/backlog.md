# Backlog

Ideen und Themen, die während der Arbeit auftauchen, aber nicht zum aktuellen Paket gehören – je Bereich eine Datei unter `docs/backlog/`. Geplante Pakete: `docs/roadmap.md`.

| Bereich | Enthält |
|---|---|
| [Bekannte Fehler und Lücken](backlog/bugs.md) | Verdachtsfälle, Randfälle, bewusst Zurückgestelltes aus allen Bereichen |
| [Verbindungen, Sessions, Workspaces](backlog/connections.md) | Verbinden, VPN, Import, Umgebungen, Fenster |
| [Schema und Explorer](backlog/schema.md) | Explorer, Synonyme, Objekt-Details, Rechte, Schnellsuche, Favoriten |
| [Grid, Filter, Formular, Editieren](backlog/grid.md) | Datenansicht, FK-Sprünge, Anzeigespalten, Dock, Diagramme, Links |
| [Export und Zwischenablage](backlog/export.md) | CSV, Excel, Kopieren |
| [SQL-Editor, PL/SQL, Explain-Plan](backlog/sql-editor.md) | Editor, Skripte, Prozeduren, Hilfe in der App, Plan |
| [Schema-Vergleich, Designer, Audit](backlog/compare-designer-audit.md) | DDL-Vorschlag, Rollout, Tabellen-Designer, Historientabellen |
| [C#-Modell, LINQ-Konsole, ModelHost](backlog/clr-model.md) | Modell, Code-Verwendung, Code-Generierung, C#-Projekt schreiben |
| [Statements der App, Visual Studio](backlog/app-statements.md) | Mitschnitt, Serverlast, MCP-Server für Agenten, VS-Erweiterung |
| [Sprache, Installation, Updates](backlog/install-language.md) | Formatkultur, Signierung, größere Paket-Updates, .NET 11 |
| [Tests und Werkzeuge](backlog/tests-tools.md) | Testlücken, E2E, Struktur, README-Bilder |
| [Wartet auf den Nutzer oder Kollegen](backlog/waiting.md) | nicht planen, bevor die Rückmeldung da ist |

- **Neuer Eintrag:** in die Datei seines Bereichs, mit Herkunft und Datum. Was ein Paket offen ließ, steht dort als „Fortsetzung von WP-NN“, Reste eines Reviews mit dessen Nummer (kein eigener Abschnitt je Review).
- **Gruppen** (Entscheidung des Nutzers 2026-12-25): Ab etwa 15 Einträgen hat eine Datei die Abschnitte „Reste aus Reviews“, „Kandidaten“, „Nur bei Bedarf“, „Kleines und Randfälle“ und „Entscheidung offen“ (soweit nicht leer; `tests-tools.md` nach Art der Arbeit), ein neuer Eintrag kommt gleich in den passenden. Aus „Nur bei Bedarf“ nichts von selbst vorschlagen. `bugs.md` und `waiting.md` sind selbst schon eine Gruppe.
- **Erledigt:** Eintrag entfernen, auch einzelne Punkte darin; was gebaut wurde, steht im Protokoll des Pakets.
- **Eingeplant:** Der Inhalt wandert in die Datei des Pakets (`docs/roadmap.md`), der Eintrag hier entfällt.

## Abgelehnt oder zurückgestellt

Entscheidungen des Nutzers.

- Virtuelle FKs (aus WP-06 herausgenommen), also manuell definierte Beziehungen mit Dialog: **abgelehnt** (Entscheidung des Nutzers 2026-12-15): keine Drittanbieter-Schemas; eine Beziehung ohne Constraint und ohne Navigation im Modell ist ein Fehler, der in DB oder Modell behoben wird – eine Pflege in FerretSharp würde ihn verdecken. `docs/work-packages/wp-87-inferred-relations.md`.
- Umgebung in Windows-Titelleiste und Taskleiste (Prod rot, Overlay-Symbol, `DWMWA_CAPTION_COLOR`): UX-Ideensammlung 2026-11-19, Nutzer: „brauche ich erstmal nicht“.
- Zeile auf einer anderen Verbindung vergleichen (dieselbe PK, Zeilenvergleich mit markierten Unterschieden): UX-Ideensammlung 2026-11-19, Nutzer: „brauche ich erstmal nicht“.
