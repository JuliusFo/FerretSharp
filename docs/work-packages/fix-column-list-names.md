# Fix: Spaltenliste kürzt die Namen nicht mehr (`fix/column-list-names`)

Gemeldet vom Nutzer 2026-12-11 mit Screenshot: In der Spaltenauswahl der Filterleiste waren wichtige Spaltennamen gekürzt (`PRUEFBER…`, bei Zeitstempeln bis `D.`). Von drei Vorschlägen hat der Nutzer 1 und 2 gewählt; Vorschlag 3 (lange Oracle-Typen kompakt schreiben, `TIMESTAMP(6) WITH TIME ZONE` → `TIMESTAMP(6) TZ`) ist nicht umgesetzt.

## Befund
- `.colpick-pop` war fest 380 px breit, `.col-item-type` hatte `flex: none`. Bei `DateTimeOffset? · TIMESTAMP(6) WITH TIME ZONE` blieben für Spaltenname und C#-Name kaum 40 px – das Wichtigste gab zuerst nach.

## Gebaut
- **Reihenfolge beim Kürzen:** Typ zuerst (`flex-shrink` 1e12, mit Ellipse), dann der C#-Name (1e6), der Spaltenname zuletzt (1). Die Faktoren liegen so weit auseinander, weil Flex nach Faktor × Breite schrumpft: Mit 1 : 100 : 10000 verlor der Name schon einen Bruchteil eines Pixels, sobald der C#-Name schrumpfte – genug für die Ellipse (Review, Befund 2). Damit praktisch streng nacheinander; `ColumnListStyleTests` hält den Abstand fest.
- **Breite nach Inhalt:** `width: max-content`, mindestens die Breite des Felds bzw. 380 px, höchstens 640 px; „Spalte suchen“ (`.coljump-pop`, rechts am Knopf verankert) mindestens 420 px. `scrollbar-gutter: stable`, damit die Scrollleiste nicht von der gemessenen Breite abgeht.
- **Fensterrand:** CSS weiß nicht, wo Feld oder Knopf stehen. `dom.js roomBeside` misst **vor** dem Öffnen den Platz bis zum Fensterrand – in der Filterleiste vom Feld nach rechts, bei „Spalte suchen“ vom Knopf nach links (mit offenem Dock steht er weit vom rechten Rand) –, der Wert kommt als `style="--room: …"` schon ins erste Rendern (`ColumnList.RoomStyle`); die CSS begrenzt Breite und Mindestbreite darauf. Ohne Messung (Komponente weg, bUnit) gilt die Fensterbreite.
- **Wettläufe beim Öffnen** (`ColumnPicker.OpenAsync`): Verliert das Feld während der Messung den Fokus (`_closes`), öffnet nichts; hat Tippen die Liste inzwischen geöffnet, bleibt der getippte Text.
- **Tooltip der Zeile:** Kommentar der Spalte (wie bisher), darunter C#-Name, CLR-Typ und DB-Typ (`ColumnList.Describe`, dieselbe Zeile wie der Tooltip des Felds); der Spaltenname nicht – er gibt erst nach, wenn der C#-Name ganz weg ist.

## Geprüft
- Layout in einer Testseite mit dem echten Stylesheet und dem Markup von `ColumnList` (Zeilen aus dem Screenshot plus ein 48-Zeichen-Name) im eingebauten Browser, dunkel, 820/1200/1300 px breit: Namen vollständig, Liste im Fenster, keine horizontale Scrollleiste mehr (vorher hatte die Liste eine).
- Nach dem Review dieselbe Testseite mit „Spalte suchen“ wie bei offenem Dock (rechter Rand des Knopfs bei x = 530, Fenster 1000 px): Liste von x = 8 bis 530, alle Namen ganz; Feld bei x = 700: Typ schrumpft bis aufs Padding, erst dann der C#-Name, der Spaltenname nur beim 48-Zeichen-Namen.
- Nicht in der App mit echter DB geprüft (kein E2E-Lauf); Tooltip (`tooltip.js`) nicht im Bild geprüft.

## Nachtrag: Code-Review (2026-12-11)
Unabhängiger Reviewer, fünf Befunde. Entscheidung des Nutzers: „Alle beheben“.
- **1 (M) – behoben:** „Spalte suchen“ lief bei offenem Dock links aus dem Fenster (Liste ab x = −110, Namen abgeschnitten); vorher fest 420 px. Jetzt `roomBeside` nach links.
- **2 (M) – behoben:** Der Spaltenname bekam trotz Vorrang eine Ellipse, sobald der C#-Name schrumpfte (Faktoren 1 : 100). Jetzt 1 : 1e6 : 1e12; `ColumnListStyleTests`, Gegenprobe mit den alten Faktoren scheitert.
- **3 (K) – behoben:** Der Tooltip zeigte den C#-Name nicht, obwohl er gekürzt werden kann.
- **4 (K, Verdacht) – behoben ohne Nachstellen:** Gemessen wurde erst nach dem ersten Zeichnen, die Liste konnte einen Frame über den Rand ragen. Jetzt vor dem Öffnen gemessen; das Flackern selbst war nicht im Bild gesehen worden.
- **5 (K) – behoben mit 1:** CHANGELOG-Text („up to the window's edge“) stimmte für „Find column“ nicht.
- Vorher schon da: Ein sehr langer Spaltenkommentar (bis 4000 Zeichen) ergibt einen riesigen Tooltip; „Spalte suchen“ ragt bei Fenstern unter etwa 450 px heraus (Randfall).
- **Zweiter Durchgang** (derselbe Reviewer): alle fünf Fixes decken ihren Befund, keine Wettläufe in `OpenAsync` gefunden.
