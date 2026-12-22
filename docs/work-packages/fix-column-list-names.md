# Fix: Spaltenliste kürzt die Namen nicht mehr (`fix/column-list-names`) → Release 3.79.0

Gemeldet vom Nutzer 2026-12-11 mit Screenshot: In der Spaltenauswahl der Filterleiste waren wichtige Spaltennamen gekürzt (`PRUEFBER…`, bei Zeitstempeln bis `D.`). Von drei Vorschlägen hat der Nutzer 1 und 2 gewählt; Vorschlag 3 (lange Oracle-Typen kompakt schreiben, `TIMESTAMP(6) WITH TIME ZONE` → `TIMESTAMP(6) TZ`) ist nicht umgesetzt.

## Befund
- `.colpick-pop` war fest 380 px breit, `.col-item-type` hatte `flex: none`. Bei `DateTimeOffset? · TIMESTAMP(6) WITH TIME ZONE` blieben für Spaltenname und C#-Name kaum 40 px – das Wichtigste gab zuerst nach.

## Gebaut
- **Reihenfolge beim Kürzen:** Typ zuerst (`flex-shrink` 1e12, mit Ellipse), dann der C#-Name (1e6), der Spaltenname zuletzt (1). Die Faktoren liegen so weit auseinander, weil Flex nach Faktor × Breite schrumpft: Mit 1 : 100 : 10000 verlor der Name schon einen Bruchteil eines Pixels, sobald der C#-Name schrumpfte – genug für die Ellipse (Review, Befund 2). Damit praktisch streng nacheinander; `ColumnListStyleTests` hält den Abstand fest.
- **Breite nach Inhalt:** `width: max-content`, mindestens die Breite des Felds bzw. 380 px, höchstens 640 px; „Spalte suchen“ (`.coljump-pop`, rechts am Knopf verankert) mindestens 420 px. `scrollbar-gutter: stable`, damit die Scrollleiste nicht von der gemessenen Breite abgeht.
- **Fensterrand:** CSS weiß nicht, wo Feld oder Knopf stehen. `dom.js roomBeside` misst den Platz bis zum Fensterrand, beim Öffnen über Fokus, Klick, ↓ und „Spalte suchen“ **vor** dem Öffnen – in der Filterleiste vom Feld nach rechts, bei „Spalte suchen“ vom Knopf nach links (mit offenem Dock steht er weit vom rechten Rand) –, der Wert kommt als `style="--room: …"` schon ins erste Rendern (`ColumnList.RoomStyle`); die CSS begrenzt Breite und Mindestbreite darauf. Ohne Messung (Komponente weg, bUnit) gilt die Fensterbreite.
- **Tippen öffnet sofort und misst danach** (`ColumnPicker.OnInputAsync`, nach Escape bleibt das Feld fokussiert): Wartete das Öffnen auf die Messung, lief ein Tab oder Enter direkt nach dem Tippen ins Leere (Review, Befund 8). Der Preis ist höchstens ein Frame mit dem Platz der letzten Messung – bewusst, nicht wieder vor das Öffnen ziehen.
- **Wettläufe beim Öffnen** (`ColumnPicker.OpenAsync`): Verliert das Feld während der Messung den Fokus oder kommt Escape (`_closes`), öffnet nichts; hat Tippen die Liste inzwischen geöffnet (`_open`, `_typed`), bleibt der getippte Text.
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
- **Zweiter Durchgang** (derselbe Reviewer): alle fünf Fixes decken ihren Befund, keine Wettläufe in `OpenAsync`. Zwei neue Punkte, Entscheidung des Nutzers: „Beide beheben“.
  - **6 (K) – behoben:** Nach Escape öffnete Tippen die Liste mit dem Platz der letzten Messung – Fenster schmaler oder Dock offen, ragte sie hinaus. Jetzt misst auch dieser Weg (`ColumnPickerTests`, Gegenprobe ohne Nachmessen: 500 statt 300 px).
  - **7 (K) – behoben:** `ColumnListStyleTests` las nur die erste Angabe der genauen Regel. Jetzt jede Regel, deren letztes Selektor-Element die Klasse trägt, Min gegen Max, dazu `overflow`, `text-overflow`, `white-space`.
- **Dritter Durchgang:** Fix 6 maß zuerst vor dem Öffnen auch beim Tippen. Zwei Punkte, Entscheidung des Nutzers: „Beide beheben“.
  - **8 (K, an der Grenze zu M) – behoben:** Tab oder Enter während dieser Messung fand die Liste noch zu – keine Spalte übernommen, der getippte Text blieb neben der alten Spalte im Feld. Jetzt öffnet Tippen sofort und misst danach (`ColumnPickerTests.Tab_right_after_typing_…`, Messung ohne Antwort; Gegenprobe „erst messen, dann öffnen“: keine Spalte).
  - **9 (K) – behoben:** Der Stil-Test fand `.col-item>.col-item-name`, `:hover` und zusammengesetzte Klassen nicht; jetzt per Regex auf das letzte Selektor-Element.
- **Vierter Durchgang:** beide Fixes decken ihren Befund, keine neuen Wettläufe; das Protokoll beschrieb das Messen beim Tippen noch falsch (hier korrigiert).

## Weitere Stellen im Code
Aus dem Index übernommen: `ColumnJump`, `TabView`.
