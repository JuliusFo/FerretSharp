# WP-124 Verlauf einer Zeile ohne Audit-Tabelle → Release 3.86.0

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

## Nachtrag: Code-Review (2026-12-28)
Review per `/branch-code-review` (eigener Reviewer-Agent, Befunde nachgeprüft). Entscheidung des Nutzers: „Alle zwölf beheben – alle zwölf offenen Punkte mit Tests, zweiter Review-Durchgang, dann Push“.
1. M „Seit …“ kam von der Uhr des PCs, die Versionen von der des Servers. **Behoben:** `PointBackAsync` liefert die Zeit mit (`DatabasePoint.At`); Test.
2. M Bei einem Primärschlüssel mit `DISABLE`/`NOVALIDATE` stand „Die Zeile steht noch nicht in der Datenbank“. **Behoben:** `RowHistory.Offered` fragt `RowKeyOf` wie die Abfrage; Test.
3. K Eine Änderung hinter dem Anfang eines CLOB blieb ohne Hinweis, sobald sich daneben etwas änderte. **Behoben:** LOB-Spalten stehen als nur teilweise verglichen da; Test.
4. K „Früheres lässt sich nicht mehr lesen“ stimmte nach einem Grant oder Index nicht. **Behoben:** Der Text sagt, dass erst ab der letzten DDL gelesen wird und was dazu zählt.
5. K Ein zweites ORA-01466 (Zeitumstellung) beendete das Lesen. **Behoben:** weiter mit dem nächstkürzeren Zeitraum; Test.
6. K Eine Zeile, die den Schlüssel einer gelöschten übernahm, stand als „geändert“ ohne markierte Zelle da. **Behoben:** eigene Art „Schlüssel geändert“ mit Erklärung, statt des Hinweises nur für die älteste Version; Test.
7. K Alle Versionen wurden auf einmal gezeichnet. **Behoben:** `Virtualize` wie im Daten-Diff (E2E mit über 500 Versionen).
8. K Eine gesperrte Session erneuerte ihren Snapshot zweimal je Versuch. **Behoben:** nur mit dem Zeitpunkt.
9. K Der Sortiertest bekam sortierte Daten, Daten-Diff und eigenes Fenster hatten keinen Test. **Behoben.**
10. K Englischer Hinweis zum Kürzel falsch. **Behoben.**
11. K `flashback.md` lud nicht bei den UI-Dateien. **Behoben** (`paths`).
12. K Dasselbe Icon wie der Daten-Diff. **Behoben:** Lucide `calendar-clock` (`file-clock`, der erste Versuch, gehört schon den Audit-Tabellen – im zweiten Durchgang gefunden).

Zweiter Durchgang (derselbe Reviewer, nur die Fix-Commits): Punkt 12 (oben), ein holpriger englischer Text und ein veralteter Satz im ADR – behoben. Ohne eigenen Test sind 7 (nur E2E) und 8 (am Code geprüft).

- Verworfen, gemessen: Bei mehr als 500 Versionen fehlen die ältesten, nicht die neuesten (Oracle lieferte in zwei Aufbauten mit Löschen und Neueinfügen immer die neueste zuerst; zugesichert ist das nicht).
- Vorher schon da, im Backlog (`docs/backlog/bugs.md`): Die Maskierung der Fehlerdetails hängt am Profil der Verbindung statt am Ergebnis.
- Im Test gefunden: Der Test zum Abbrechen hing, wenn der Abbruch vor dem Lesen kam – die Attrappe meldet jetzt, dass sie erreicht ist.
