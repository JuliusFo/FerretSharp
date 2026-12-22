# WP-45 Mitschnitt mit Quellzeile und Datenänderungen (geplant)

Branch `wp/45-recording-source-data`. Fortsetzung von WP-33 (ADR 0023), braucht WP-40 und WP-44 (beide released). Ausgewählt mit dem Nutzer am 2026-10-14 aus einer Ideensammlung. Zuschnitt und Inhalt sind Vorschlag, soweit nicht „Entschieden“ dabeisteht; „Offen“ wird beim Start mit dem Nutzer entschieden.

## Planung
- **Quellzeile je Statement:** EventPipe liefert zu Ereignissen den Aufrufstapel; der erste Rahmen außerhalb von EF Core/`System`/`Microsoft` ist die Methode des Nutzers, über den Index aus WP-40 mit Datei und Zeile. Aus „18× Lazy Loading `Auftrag.Positionen`“ wird „… aus `AuftragService.GetOffene`, `AuftragService.cs:142`“, ohne Code-Änderung und ohne `TagWithCallSite`. **Spike zuerst:** Stapel in Echtzeit inklusive Methoden-Rundown, Kosten für die App.
- **Datenänderungen (Daten-Diff Stufe 3):** „Aufzeichnen“ merkt die SCN der zugeordneten Verbindung; die Zieltabellen der INSERT/UPDATE/DELETE/MERGE-Statements des Mitschnitts bestimmen, welche Tabellen „Stopp“ per Flashback (WP-44) vergleicht. Ergebnis: alle Änderungen der App in allen betroffenen Tabellen, ohne vorher etwas auszuwählen. Audit-Tabellen (WP-26) auf Wunsch mit, weil ihre Trigger nicht im Mitschnitt stehen.
- Feldliste bleibt fest (ADR 0023): aus dem Stapel nur Methodennamen, nie Werte – Nachtrag zum ADR.
- Die Quellzeile erscheint in der Anzeige „Herkunft im Code“ aus WP-76 (Serverlast, seit 3.64.0) als sicherer Treffer vor den Kandidaten (Vorschlag, nicht bestätigt). Gelernte Zuordnungen `SQL_ID` → Datei:Zeile ließen sich speichern und in der Serverlast auch für Prod nachschlagen (gleicher Build → gleicher SQL-Text → gleiche `SQL_ID`).
- Entschieden (Nutzer, 2026-11-12): Umfang erst nach dem Spike festlegen. Bevorzugt: den Aufrufstapel je **eindeutigem Statement-Text** nur beim ersten Auftreten auflösen – alle Statements abgedeckt, Kosten wachsen mit den verschiedenen Statements statt mit den Ausführungen. „Nur Top-Statements“ nur, wenn schon das zu teuer ist.
- Offen: Ergebnis des Spikes.
