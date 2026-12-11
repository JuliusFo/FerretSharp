# Fix: Spaltenliste kürzt die Namen nicht mehr (`fix/column-list-names`)

Gemeldet vom Nutzer 2026-12-11 mit Screenshot: In der Spaltenauswahl der Filterleiste waren wichtige Spaltennamen gekürzt (`PRUEFBER…`, bei Zeitstempeln bis `D.`). Von drei Vorschlägen hat der Nutzer 1 und 2 gewählt; Vorschlag 3 (lange Oracle-Typen kompakt schreiben, `TIMESTAMP(6) WITH TIME ZONE` → `TIMESTAMP(6) TZ`) ist nicht umgesetzt.

## Befund
- `.colpick-pop` war fest 380 px breit, `.col-item-type` hatte `flex: none`. Bei `DateTimeOffset? · TIMESTAMP(6) WITH TIME ZONE` blieben für Spaltenname und C#-Name kaum 40 px – das Wichtigste gab zuerst nach.

## Gebaut
- **Reihenfolge beim Kürzen:** Typ zuerst (`flex-shrink` 10000, mit Ellipse), dann der C#-Name (100), der Spaltenname zuletzt (1). Gewichtet, nicht streng nacheinander: Bei einem extrem langen Namen (48 Zeichen im Test) wird auch er etwas gekürzt, wenn der Typ schon weg ist.
- **Breite nach Inhalt:** `width: max-content`, mindestens die Breite des Felds bzw. 380 px, höchstens 640 px. Gleiches für „Spalte suchen“ (`.coljump-pop`, mindestens 420 px, rechts verankert, nach links bis `100vw − 32px`). `scrollbar-gutter: stable`, damit die Scrollleiste nicht von der gemessenen Breite abgeht.
- **Fensterrand:** CSS weiß nicht, wo das Feld links steht; die Liste lief im schmalen Fenster rechts hinaus. `dom.js roomToRight` setzt beim Öffnen `--room` (Platz bis zum rechten Rand), die CSS begrenzt Breite und Mindestbreite darauf. Einmal je Öffnen gemessen; ändert sich die Fenstergröße bei offener Liste, gilt der alte Wert bis zum nächsten Öffnen.
- **Tooltip der Zeile:** Kommentar der Spalte (wie bisher) und darunter der volle Typ; ohne Kommentar nur der Typ.

## Geprüft
- Layout in einer Testseite mit dem echten Stylesheet und dem Markup von `ColumnList` (Zeilen aus dem Screenshot plus ein 48-Zeichen-Name) im eingebauten Browser, dunkel, 820/1200/1300 px breit: Namen vollständig, Liste im Fenster, keine horizontale Scrollleiste mehr (vorher hatte die Liste eine).
- Nicht in der App mit echter DB geprüft (kein E2E-Lauf); Tooltip (`tooltip.js`) nicht im Bild geprüft.
