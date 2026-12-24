# WP-122 Datenänderungen eines Mitschnitts (geplant)

Branch `wp/122-recording-data-changes`. Baut auf WP-33 (Mitschnitt, ADR 0023) und WP-44 (Daten-Diff, ADR 0047) auf, beide released. Unabhängig von WP-45, aus dem es am 2026-12-24 herausgelöst wurde (Entscheidung des Nutzers): Die Quellzeile braucht nur die App, die Datenänderungen brauchen Flashback in der Datenbank.

## Planung
Ziel: alle Änderungen einer App in allen betroffenen Tabellen sehen, ohne vorher Tabellen auszuwählen (Daten-Diff Stufe 3, Ideensammlung vom 2026-10-14).

**Entschieden (Nutzer, 2026-12-24):**
- **Ablauf:** „Aufzeichnen“ merkt sich den Startpunkt (SCN) der zugeordneten Verbindung. „Stopp“ übergibt die Zieltabellen der INSERT/UPDATE/DELETE/MERGE-Statements des Mitschnitts an den vorhandenen Daten-Diff aus WP-44. Keine eigene Ergebnisansicht.
- **Audit-Tabellen** (WP-26) kommen über einen Haken dazu, Standard aus. Ihre Trigger stehen nicht im Mitschnitt.
- **Die Grenzen stehen sichtbar dabei:**
  - Der Diff zeigt auch Änderungen anderer Sessions in diesen Tabellen.
  - Er zeigt nur das Nettoergebnis: nichts, was zurückgerollt oder wieder rückgängig gemacht wurde.
  - Änderungen durch andere Trigger oder Prozeduren fehlen, wenn ihre Tabellen nicht im Mitschnitt stehen.

Hinweise aus dem Code (Stand 2026-12-24):
- Die Zieltabelle eines DML-Statements liefert `SqlDmlTarget` (WP-76). EF Core für Oracle schickt `SaveChanges` als PL/SQL-Block; die Statements darin zählen einzeln, wie in `CodeOriginFinder`.
- Ein Mitschnitt behält höchstens 2.000 verschiedene Statements (`StatementRecording.MaxStatements`). Die Zieltabellen müssen deshalb eigens gesammelt werden, sonst fehlen Tabellen später Statements.

Offen:
- Der Startpunkt des Daten-Diffs gehört einem Workspace, ein Mitschnitt keinem: In welchem Workspace öffnet „Stopp“ den Diff, und was geschieht mit einem Startpunkt, den es dort schon gibt?
- Verhalten ohne zugeordnete Verbindung oder ohne das Recht `FLASHBACK`.
