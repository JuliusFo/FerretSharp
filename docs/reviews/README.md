# Reviews – Übersicht

Reviews über die ganze Solution oder einen Bereich: Befunde mit Nummer, Fragen und die Entscheidungen des Nutzers. Umgesetzt werden sie als R-Paket, dessen Protokoll unter `docs/work-packages/` liegt. Kommentare in Code und Tests nennen Befunde als „review 3.44.0, A1“; die Nummer führt in die Datei hier. Code-Reviews einzelner Branches stehen als Nachtrag im Protokoll des Pakets.

Was offen blieb, steht im Backlog (`docs/backlog.md`) mit der Nummer des Reviews oder R-Pakets. Neues Gesamt-Review (Breite, vor allem Neues): Skill `complete-code-review`. Ein Ablauf vollständig, quer durch alle Schichten: Skill `deep-review`. Beide und `branch-code-review` laufen mit `auto` als erstem Argument ohne Rückfragen bis zum offenen PR (`.claude/skills/branch-code-review/auto.md`); was dabei Geschmackssache war, steht im Review unter „Ohne den Nutzer entschieden“.

| Review | Datum | Art | Umgesetzt als | Release |
|---|---|---|---|---|
| [3.86.0-schema-objects](review-3.86.0-schema-objects.md) | 2026-12-29 | Tiefen-Review Schemaobjekte und Schema-Verlauf (zum zweiten Mal), vier Agenten nach Blickwinkel | [R38](../work-packages/r38-review-schema-objects.md) | – |
| [3.86.0-connection-sessions](review-3.86.0-connection-sessions.md) | 2026-12-29 | Tiefen-Review Sessions und stilles VPN (zum zweiten Mal), vier Agenten nach Blickwinkel | [R37](../work-packages/r37-review-connection-sessions.md) | – |
| [3.86.0](review-3.86.0.md) | 2026-12-28 | Gesamt, acht Agenten nach Themen | [R36](../work-packages/r36-review-3.86.md) | – |
| [3.84.0-schema-objects](review-3.84.0-schema-objects.md) | 2026-12-27 | Tiefen-Review Schemaobjekte (Explorer, Cache, Rechte, Synonyme, PL/SQL-Ansichten), vier Agenten nach Blickwinkel | [R29](../work-packages/r29-review-schema-objects.md) | 3.85.0 |
| [3.84.0-relations](review-3.84.0-relations.md) | 2026-12-27 | Tiefen-Review Beziehungen (Diagramme, Wege, Abfrage-Designer, Anzeigenamen), drei Agenten nach Blickwinkel | [R30](../work-packages/r30-review-relations.md) | 3.85.0 |
| [3.84.0-sql-tools](review-3.84.0-sql-tools.md) | 2026-12-27 | Tiefen-Review SQL-Werkzeuge (Skriptdateien, Hilfe im Editor, Formatieren, Pläne), zwei Agenten nach Bereich | [R31](../work-packages/r31-review-sql-tools.md) | 3.85.0 |
| [3.84.0-app-host](review-3.84.0-app-host.md) | 2026-12-27 | Tiefen-Review App-Host (Start, Fenster, WebView, Updates, Ende), ein Agent | [R32](../work-packages/r32-review-app-host.md) | 3.85.0 |
| [3.84.0-settings-keys](review-3.84.0-settings-keys.md) | 2026-12-27 | Tiefen-Review Einstellungen und Tastenkürzel, ein Agent | [R33](../work-packages/r33-review-settings-keys.md) | 3.85.0 |
| [3.84.0-long-run](review-3.84.0-long-run.md) | 2026-12-27 | Tiefen-Review Dauerbetrieb (Speicher und Hintergrundarbeit), zwei Agenten nach Blickwinkel | [R35](../work-packages/r35-review-long-run.md) | 3.85.0 |
| [3.84.0-saved-state](review-3.84.0-saved-state.md) | 2026-12-26 | Tiefen-Review Gespeicherter Stand (Datenordner, Workspaces, Einstellungen), ein Agent | [R28](../work-packages/r28-review-saved-state.md) | 3.85.0 |
| [3.84.0-app-statements](review-3.84.0-app-statements.md) | 2026-12-26 | Tiefen-Review Statements der App und Serverlast, ein Agent | [R27](../work-packages/r27-review-app-statements.md) | 3.85.0 |
| [3.84.0-unreleased](review-3.84.0-unreleased.md) | 2026-12-26 | Alle Änderungen seit 3.84.0 im Zusammenspiel, drei Agenten nach Bereich | [R26](../work-packages/r26-review-unreleased.md) | 3.85.0 |
| [3.84.0-ui](review-3.84.0-ui.md) | 2026-12-25 | Oberfläche an der laufenden App: Tastatur, Lesbarkeit, Layout, Texte | [R25](../work-packages/r25-review-ui.md) | 3.85.0 |
| [3.84.0-write-path](review-3.84.0-write-path.md) | 2026-12-25 | Tiefen-Review Schreibweg (zum zweiten Mal), vier Agenten nach Blickwinkel | [R24](../work-packages/r24-review-write-path.md) | 3.85.0 |
| [3.84.0-outside-input](review-3.84.0-outside-input.md) | 2026-12-25 | Tiefen-Review Eingaben von außen (Agenten, Links, Import), drei Agenten nach Blickwinkel | [R23](../work-packages/r23-review-outside-input.md) | 3.85.0 |
| [3.84.0-code-write](review-3.84.0-code-write.md) | 2026-12-25 | Tiefen-Review C#-Code erzeugen und ins Projekt schreiben, drei Agenten nach Blickwinkel | [R22](../work-packages/r22-review-code-write.md) | 3.85.0 |
| [3.84.0-clr-model](review-3.84.0-clr-model.md) | 2026-12-25 | Tiefen-Review C#-Modell und Verwendung im Code, drei Agenten nach Blickwinkel | [R21](../work-packages/r21-review-clr-model.md) | 3.85.0 |
| [3.83.0-copy-export-restore](review-3.83.0-copy-export-restore.md) | 2026-12-24 | Tiefen-Review Kopieren, Export, Datenvergleich und Wiederherstellen, fünf Agenten nach Blickwinkel | [R20](../work-packages/r20-review-copy-export-restore.md) | 3.84.0 |
| [3.83.0-schema-compare-audit](review-3.83.0-schema-compare-audit.md) | 2026-12-24 | Tiefen-Review Schema-Vergleich und Audit, fünf Agenten nach Blickwinkel | [R19](../work-packages/r19-review-schema-compare-audit.md) | 3.84.0 |
| [3.83.0-table-design](review-3.83.0-table-design.md) | 2026-12-24 | Tiefen-Review Tabellen-Designer und Rollout, vier Agenten nach Blickwinkel | [R18](../work-packages/r18-review-table-design.md) | 3.84.0 |
| [3.83.0-sql-run](review-3.83.0-sql-run.md) | 2026-12-23 | Tiefen-Review SQL-Editor und LINQ-Konsole, vier Agenten nach Blickwinkel | [R17](../work-packages/r17-review-sql-run.md) | 3.84.0 |
| [3.83.0-read-path](review-3.83.0-read-path.md) | 2026-12-23 | Tiefen-Review Leseweg, vier Agenten nach Blickwinkel | [R16](../work-packages/r16-review-read-path.md) | 3.84.0 |
| [3.83.0](review-3.83.0.md) | 2026-12-22 | Gesamt | [R15](../work-packages/r15-review-3.83.md) | 3.84.0 |
| [3.83.0-connection-windows](review-3.83.0-connection-windows.md) | 2026-12-22 | Tiefen-Review Fenster und Beenden, vier Agenten nach Blickwinkel | [R14](../work-packages/r14-review-connection-windows.md) | 3.84.0 |
| [3.83.0-connection-sessions](review-3.83.0-connection-sessions.md) | 2026-12-22 | Tiefen-Review Sessions und stilles VPN, vier Agenten nach Blickwinkel | [R13](../work-packages/r13-review-connection-sessions.md) | 3.84.0 |
| [3.76.0-structure](review-3.76.0-structure.md) | 2026-12-08 | Tiefen-Review Struktur, vier Agenten nach Bereich | [R12](../work-packages/r12-review-structure.md) | 3.76.0 |
| [3.75.0-write-path](review-3.75.0-write-path.md) | 2026-12-08 | Tiefen-Review Schreibweg, vier Agenten nach Blickwinkel | [R11](../work-packages/r11-review-write-path.md) | 3.76.0 |
| [3.75.0](review-3.75.0.md) | 2026-12-07 | Gesamt | [R10](../work-packages/r10-review-3.75.md) | 3.76.0 |
| [3.70.0](review-3.70.0.md) | 2026-11-12 | Gesamt | [R9](../work-packages/r9-review-3.70.md) | 3.71.0 |
| [3.54.0](review-3.54.0.md) | 2026-10-29 | Gesamt | [R8](../work-packages/r8-review-3.54.md) | 3.55.0 |
| [3.44.0](review-3.44.0.md) | 2026-10-21 | Gesamt | [R7](../work-packages/r7-review-3.44.md) | 3.45.0 |
| [3.40.0](review-3.40.0.md) | 2026-10-17 | Gesamt | [R6a](../work-packages/r6a-review-3.40.md), [R6b](../work-packages/r6b-review-3.40.md) | 3.40.1, 3.41.0 |
| [3.31.0](review-3.31.0.md) | 2026-10-13 | Gesamt | [R5a](../work-packages/r5a-review-3.31.md), [R5b](../work-packages/r5b-structure.md) | 3.31.1, 3.32.0 |

## Tiefen-Reviews je Ablauf

Wann ein Ablauf zuletzt vollständig gelesen wurde. Grenzen und Invarianten: `.claude/skills/deep-review/flows.md`.

| Ablauf | Zuletzt | Review |
|---|---|---|
| `write-path` – Schreibweg | 2026-12-25 | [3.84.0-write-path](review-3.84.0-write-path.md) (davor: [3.75.0](review-3.75.0-write-path.md)) |
| `connection-sessions` – Verbindung: Sessions und stilles VPN | 2026-12-29 | [3.86.0-connection-sessions](review-3.86.0-connection-sessions.md) (davor: [3.83.0](review-3.83.0-connection-sessions.md)) |
| `connection-windows` – Verbindung: Fenster und Beenden | 2026-12-22 | [3.83.0-connection-windows](review-3.83.0-connection-windows.md) |
| `read-path` – Leseweg | 2026-12-23 | [3.83.0-read-path](review-3.83.0-read-path.md) |
| `sql-run` – SQL-Editor und LINQ-Konsole | 2026-12-23 | [3.83.0-sql-run](review-3.83.0-sql-run.md) |
| `table-design` – Tabellen-Designer und Rollout | 2026-12-24 | [3.83.0-table-design](review-3.83.0-table-design.md) |
| `schema-compare-audit` – Schema-Vergleich und Audit | 2026-12-24 | [3.83.0-schema-compare-audit](review-3.83.0-schema-compare-audit.md) |
| `copy-export-restore` – Kopieren, Export, Datenvergleich und Wiederherstellen | 2026-12-24 | [3.83.0-copy-export-restore](review-3.83.0-copy-export-restore.md) |
| `clr-model` – C#-Modell und Verwendung im Code | 2026-12-25 | [3.84.0-clr-model](review-3.84.0-clr-model.md) |
| `code-write` – C#-Code erzeugen und ins Projekt schreiben | 2026-12-25 | [3.84.0-code-write](review-3.84.0-code-write.md) |
| `outside-input` – Eingaben von außen: Agenten, Links, Import | 2026-12-25 | [3.84.0-outside-input](review-3.84.0-outside-input.md) |
| `app-host` – App-Host: Start, Fenster, WebView, Updates, Ende | 2026-12-27 | [3.84.0-app-host](review-3.84.0-app-host.md) |
| `settings-keys` – Einstellungen und Tastenkürzel | 2026-12-27 | [3.84.0-settings-keys](review-3.84.0-settings-keys.md) |
| `long-run` – Dauerbetrieb: Speicher, Prozesse, Hintergrundarbeit | 2026-12-27 | [3.84.0-long-run](review-3.84.0-long-run.md) |
| `saved-state` – Gespeicherter Stand: Datenordner, Workspaces, Einstellungen | 2026-12-26 | [3.84.0-saved-state](review-3.84.0-saved-state.md) |
| `app-statements` – Statements der App und Serverlast | 2026-12-26 | [3.84.0-app-statements](review-3.84.0-app-statements.md) |
| `schema-objects` – Schemaobjekte: Explorer, Cache, Rechte, Synonyme, PL/SQL-Ansichten | 2026-12-29 | [3.86.0-schema-objects](review-3.86.0-schema-objects.md) (davor: [3.84.0](review-3.84.0-schema-objects.md)) |
| `relations` – Beziehungen: Diagramme, Wege, Abfrage-Designer, Anzeigenamen | 2026-12-27 | [3.84.0-relations](review-3.84.0-relations.md) |
| `sql-tools` – SQL-Werkzeuge: Skriptdateien, Hilfe im Editor, Formatieren, Pläne | 2026-12-27 | [3.84.0-sql-tools](review-3.84.0-sql-tools.md) |
