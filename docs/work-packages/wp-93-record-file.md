# WP-93 Datensatz-Akte im Formular (geplant)

Branch `wp/93-record-file`. Aus der UX-Ideensammlung vom 2026-11-19, Zuschnitt vom Nutzer bestätigt. Eine Dokumentansicht zwischen Formular und Datensatz-Diagramm (WP-60) für die Fehlersuche an einem Datensatz. Erweitert das Formular, seit WP-92 ein Panel des Docks. Mockup: `docs/images/mockups/wp-93-record-file.png`.

## Planung
- Unter den Feldern des Formulars Abschnitte „Verweist auf“ (Eltern mit Anzeigenamen, optional eine zweite Zeile mit deren Anzeigespalten) und „Referenziert von“ (je Kindtabelle die Anzahl, aufklappbar zu einer kleinen Liste, „Als Tab öffnen“ mit Filter).
- Entschieden (Nutzer, 2026-11-19): Mockup passt.
- Vorschlag (nicht bestätigt): zugeklappt als Standard; Zahlen wie heute über `FkCounts`; eine Liste liest erst beim Aufklappen, höchstens 10 Zeilen, Werte über die Präsentationsschicht; Audit-Tabellen (WP-63) gekennzeichnet; Quellen wie bei der FK-Navigation (auch `ClrModel`).
- Entschieden (Nutzer, 2026-12-09, beim Start von WP-114): Die aufklappbare Liste unter „Referenziert von“ entfällt; stattdessen „Im Detailbereich zeigen“ (WP-114, `ShellState.OpenLinkedWhereSet` bzw. `DetailPane.Show`), Zahlen und „Als Tab öffnen“ bleiben. Damit fallen auch die Vorschläge zur Liste (erst beim Aufklappen lesen, höchstens 10 Zeilen, welche Spalten) weg.
- Offen: auch im Formular von SQL-Ergebnis und LINQ-Konsole (Herkunft der Spalten, WP-48) – dort ohne Detailbereich, also nur Zahlen und „Als Tab öffnen“.
