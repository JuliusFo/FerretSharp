# WP-124 Verlauf einer Zeile ohne Audit-Tabelle

Branch `wp/124-row-history`, ADR 0079. Baut auf WP-44 (Daten-Diff, Lese-Session, ADR 0047) und WP-78 (Zeitreise, ADR 0048) auf.

## Planung
Ziel: zu einer Zeile alle committeten Versionen sehen, die das Undo noch hergibt – wann sie eingefügt, geändert oder gelöscht wurde und welche Werte sich dabei geändert haben. Oracle liefert das über `VERSIONS BETWEEN` (Flashback Version Query). Eingeplant auf Wunsch des Nutzers (2026-12-28), vorher ein „Später“-Punkt der Audit-Tabellen im Backlog.

Abgrenzung zu dem, was es gibt:
- Zeitreise (WP-78): die ganze Tabelle zu **einem** Zeitpunkt.
- Daten-Diff (WP-44): der Unterschied zwischen **zwei** Ständen, ohne die Schritte dazwischen.
- Audit-Ansicht (WP-63): alle Versionen, aber nur mit Audit-Tabelle. Sie reicht weiter zurück und nennt, wer es war.

**Entschieden (Nutzer, 2026-12-28):**
- **Ein Dialog, der nur auf Klick liest.** Kein Panel im Dock, das der fokussierten Zeile folgt.
- Nach den Messungen („Plan umsetzen“, ganzer Plan mit allen Vorschlägen): Einstiege im Zellmenü, in der Befehlspalette und im Daten-Diff; nur Tabellen mit Primärschlüssel; nur ansehen; „Nur geänderte Spalten“ an; feste Start-SCN statt `MINVALUE`; Beginn und Grund stehen immer im Dialog. Tabellen mit Audit-Tabelle bekommen denselben Eintrag, der Sprung dorthin bleibt im Backlog.

## Gemessen (Oracle 23, Container)
Vor dem Bauen, je Frage der Planung:

| Frage | Ergebnis |
|---|---|
| Index oder ganze Tabelle? | Index des Primärschlüssels (300.000 Zeilen), auch für gelöschte Zeilen. Keine Warnung bei großen Tabellen nötig. |
| `MINVALUE`? | Unbrauchbar: endlos dieselbe Zeile nach DDL, fehlende Versionen auch ohne (ADR 0079). |
| Untere Grenze | `TUNED_UNDORETENTION`: 900 s gehen, 1000 s geben ORA-30052; vor der SCN-Zuordnung ORA-08180. Eine gerade gestartete Instanz reicht bis zu ihrem Start. |
| Überschriebenes Undo | ORA-01555, nie stillschweigend weniger Versionen (12-MB-Undo). |
| DDL | ORA-01466 nach `MODIFY`, `DROP COLUMN`, `SET UNUSED`, `RENAME COLUMN`, `MOVE`, CHECK, `ADD … DEFAULT … NOT NULL`. Unschädlich: `ADD` einer Spalte ohne `NOT NULL` (auch mit Default), Index, Grant, Kommentar. |
| Reihenfolge | `VERSIONS_STARTSCN` reicht. Zwei Versionen einer SCN gibt es nur bei gelöscht und neu eingefügt, dann ist der INSERT die spätere. |
| Read-only-Transaktion | Geht. |
| LOB, LONG, XMLTYPE, JSON, Objekttypen | Alle lesbar. |
| Geänderter Primärschlüssel | Alter Schlüssel: gelöscht; neuer: `U` ohne Vorversion. |
| Tabellenarten | IOT, Partitionen (Wandern = gelöscht + eingefügt) und Cluster gehen, Cluster entgegen der Oracle-Doku; View und temporäre Tabelle: ORA-30051. |
| Fehlendes Recht | ORA-41900 statt ORA-01031. |

## Gebaut
- **Core:** `QueryBuilder.BuildRowVersions`, `SinceDdlSql` (`QueryBuilder.Versions.cs`); `IDataAccess.ReadRowVersionsAsync`, `SinceDdlAsync`; `RowHistory` (Zeiträume, Beginn nach DDL, Vergleich mit der Vorversion), `RowVersion`, `RowHistoryEntry`; `DataDiffErrors.ExplainHistory`, dazu ORA-41900 für Daten-Diff und Zeitreise.
- **UI:** `RowHistoryDialog` in der Ansicht, aus der er kommt (`TabView`, `DataDiffView`), damit er beim Tab in eigenem Fenster bleibt; `RowHistoryRows` (wann angeboten, welche Spalten), `WorkspaceLifecycle.ReadRowHistoryAsync` auf der Lese-Session; Zellmenü (`QuickAction`), `ShortcutAction.RowHistory` ohne Standardtaste, `TabCommand.RowHistory`, `SatelliteActions`; Knopf in den Zeilen des Daten-Diffs.

## Abweichungen vom freigegebenen Plan
- Die Zeiträume sind feiner als „24 h, Undo-Reichweite, 15 min“ (Vorschlag, nicht bestätigt; ADR 0079): Erst beim Bauen zeigte ein Integrationstest ORA-30052, und die Messung danach, dass `VERSIONS` genau an der Undo-Reichweite endet.
- Im Zellmenü ein Symbol der Schnellleiste statt einer Textzeile (`ui-menus.md`: Einzelaktionen).

## E2E
2026-12-28, eigener Container (`ferret-e2e-wp124`), Testinstanz mit verknüpftem Projekt, deutsch/hell und englisch/dunkel, echte Klicks.
- Gefunden und behoben: Das Symbol im Daten-Diff stand auf einer eigenen Zeile und machte die virtualisierten Zeilen höher (40 statt 26 px); der Schlüssel stand im Titel ohne Spaltennamen.
- Nicht geprüft: Abbrechen über eine langsame Leitung (nur Komponententest), Prod mit read-only Lese-Session in der App (nur Integrationstest), eine Tabelle eines anderen Owners ohne `FLASHBACK` (Fehlernummer im Container gemessen, Text im Unit-Test).

## Offen
- 19c ist nicht gemessen (kein Image im Zugriff): Verhalten von `VERSIONS` nach DDL und die Fehlernummern.
- Fortsetzungen im Backlog (`docs/backlog/compare-designer-audit.md`).
