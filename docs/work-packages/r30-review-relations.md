# R30 Fehler, Tests und Doku nach dem Tiefen-Review der Beziehungen
Die Befunde des Tiefen-Reviews (`docs/reviews/review-3.84.0-relations.md`) in **einem** Paket, 2026-12-27. Branch `wp/r30-review-relations`. Alle zwei schweren und dreizehn mittleren Befunde sind behoben, von den kleinen bleibt A29.

## Was gebaut wurde
- **Nicht Verfolgtes im Datensatz-Diagramm (A1, A3, A4):** `RowTraversal` lehnt Ziele ohne Zeilenschlüssel und Schlüsselspalten verschiedener Art mit einem `RelationProblem` ab. `RecordDiagram` macht aus einem Datenbankfehler ohne Verbindungsverlust ein `RecordProblem` und geht weiter. `InTab` (vorher `TooMany`) sagt, ob die Zeilen stattdessen im Tab zu zeigen sind.
- **Schritte (A3):** Beim Öffnen stehen beide Seiten sofort als Schritte da, beim Wiederherstellen alle. Eine Erweiterung, die vor dem ersten Ergebnis endet, hinterlässt keinen.
- **Session und Snapshot (A7, A8):** `RowTraversal` bekommt einen Lieferanten statt einer festen Session. `IDataAccess.RefreshSnapshotAsync` beginnt in einer gesperrten Session einen neuen Snapshot, sonst nichts – derselbe Schritt wie bei einer neuen Abfrage im Grid; an der Lesesperre ändert sich nichts (`ReadOnlyTests` führt die Methode auf).
- **Beziehungsnamen (A2):** Der Zusatz mit den Spalten erscheint nur, wo der Name einer Tabelle sonst doppelt wäre. Ein gespeicherter Schritt über eine solche Beziehung (Abfrage-Entwurf, Datensatz-Diagramm) passt danach nicht mehr und wird wie jede verschwundene Beziehung genannt.
- **Wegsuche (A13):** `RelationPathSearch` behält vor der Suche nur die Tabellen der Komponente, in der Start und Ziel liegen, wenn man sie direkt verbände (Tarjan ohne Rekursion). Damit ändert sich keine Antwort, nur die Zeit.
- **Abfrage-Designer (A5, A6, A10, A18):** `QueryDesignEditor.ToLoad` nennt die Spalten, die neu zu fragen sind; `Warnings` steht getrennt von `Notes`, weil dort „Aus der Abfrage nehmen“ angeboten wird.
- **Anzeigenamen (A11, A16):** Der Plan ist ein `DisplayPlan` und sagt, ob er vollständig ist.

## Bekannte Grenzen
- **A4:** NUMBER gegen VARCHAR2 wird nicht verfolgt, auch wenn die Werte zufällig passen. Der FK-Sprung im Zellmenü bleibt möglich.
- **A9:** Eine per DDL geänderte Tabelle zeigt ein offenes Datensatz-Diagramm erst nach F5 neu.
- **A29:** Der Namensspeicher eines Grids wächst weiter, bis neu gelesen wird.

## Ohne den Nutzer entschieden – Vorschlag, nicht bestätigt
- **A1:** Zeilen einer View ohne Schlüssel erscheinen nicht im Diagramm. Alternative: die Zeilen durchnummerieren, dann gibt es sie je Lesen neu und mehrfach.
- **A2:** Der Zusatz „(SPALTE)“. Alternative: der volle Pfad der Navigation (`Kunde.Lieferadresse.Land`), den der Export heute nicht kennt.
- **A6, A18:** Der Designer warnt nur. Alternative: `RTRIM` im Join (kostet den Index) bzw. ein Elternteil ohne Schlüssel als „eine Zeile“ lesen.
- **A13:** 5 s Suchzeit für Agenten. Alternative: andere Grenze.
- **A23:** Mehr als 2 000 markierte Zeilen werden abgelehnt. Alternative: die ersten 2 000 öffnen.
