# R25 Oberfläche: Tastatur, Lesbarkeit, schmale Fenster → Release 3.85.0

Die Befunde des Reviews an der laufenden App (`docs/reviews/review-3.84.0-ui.md`). Auftrag des Nutzers (2026-12-25): „Rundgang + Tastatur“, klare Fehler beheben, Geschmacksfragen sammeln, PR öffnen. Branch `wp/r25-review-ui`, Basis `b23c68d5`. Was Claude ohne den Nutzer entschieden hat, steht im Review.

## Tastatur
- `keyboard.js` merkt sich die zuletzt fokussierten Elemente. `returnFocus(box)` beobachtet, bis die Box aus der Seite fällt, und gibt den Fokus nur zurück, wenn er dabei auf `body` fiel. Eine Zelle, die AG Grid neu gezeichnet hat, findet es über `.ag-cell-focus` wieder.
- `dom.js openDialog` (aus `ModalFrame`): Fokus hinein, wenn ihn nicht schon ein Feld darin hat, Tab bleibt darin, zuletzt geöffnet liegt oben. Der Parameter `FocusOnOpen` ist weg.
- `data-enter` und `data-arrows` statt `@onkeydown` je Zeile: Die Taste zählt nur, wenn die Zeile selbst den Fokus hat, nicht ein Knopf oder das Umbenennen-Feld darin.

## Farben
- `--faint` und `--muted` in beiden Themes, hell dazu `--accent`, `--danger`, `--clr`, `--warn`, `--key`, `--green-text`. `ContrastTests` rechnet die Tokens auf ihren Flächen nach.

## Code-Review (unabhängiger Reviewer)

Erster Durchgang über `e98341be`: kein S, 2× M, 8× K, alle behoben (`b5ad0a95`).

| # | Schwere | Befund | Behoben durch |
|---|---|---|---|
| 1 | M | Schließt ein Dialog über einem anderen und ist der Knopf dahinter inzwischen gesperrt (Ausführen nach der DDL-Bestätigung), lag der Fokus hinter dem offenen Dialog | `returnFocus` entscheidet beim Schließen und bleibt im obersten Dialog (`topDialog`) |
| 2 | M | Eine lange Fehlermeldung in der Fußzeile schob „Details“ aus dem Bild (durch die eine Zeile, L2) | Die Meldung kürzt sich, die Knöpfe bleiben |
| 3 | K | Gehaltenes Enter schloss den Dialog und drückte dann „Schreiben“ immer wieder | Wiederholungen derselben Taste gelten nach der Rückgabe nicht mehr |
| 4 | K | ← → konnte auf einen Tab unter den angehefteten gehen | `scroll-margin-left` in Breite der angehefteten (`data-covers`) |
| 5 | K | App-Statements: Während der Aufnahme wechselte die fokussierte Zeile ihren Inhalt | `@key` |
| 6 | K | Wer den Fokus durch einen Klick daneben aufgegeben hatte, bekam ihn nach einem Dialog zurück | `focusout` ohne Ziel leert das Gedächtnis |
| 7 | K | Ein `await` mehr zwischen Zeichnen und Fokus des Suchfelds | ein Aufruf, `openPopover` |
| 8 | K | Ctrl+F in Dialogen nahm den letzten in der Seite, nicht den obersten | `topDialog` |
| 9 | K | Die FK-Spalte konnte „C#“ bzw. „vermutet“ verdrängen | Reihenfolge |
| 10 | K | `docs/features.md` nannte „Relations“ und die Tasten für Tabs nicht | ergänzt |

Zweiter Durchgang über `b5ad0a95`: 1× M (Rückfall), 3× K, alle behoben.

| # | Schwere | Befund | Behoben durch |
|---|---|---|---|
| N1 | M | Öffnet ein Menüeintrag einen Dialog („Wert setzen“), ging der Fokus danach wieder verloren (durch Fix 6): Chromium meldet `focusout` auch beim Entfernen, das Element ist dann noch verbunden. In der App nachgestellt | entschieden wird erst nach dem Zeichnen (`queueMicrotask`) |
| N2 | K | App-Statements: Blazor fokussiert eine verschobene Zeile neu, der Browser rollt zu ihr zurück. Das Fokussieren gesehen, das Rollen nicht | ein Mausklick lässt den Fokus nicht auf der Zeile |
| N3 | K | Ein Knopf in einem gesperrten `fieldset` galt als benutzbar | `:disabled` |
| N4 | K | Eine Pfeiltaste, gedrückt während sich das Menü schloss, wiederholte sich nicht | nur Enter, Leertaste und Esc |

Dritter Durchgang über `9bc95bb8`: kein S, kein M, 2× K, behoben. Diese letzten Fixes hat niemand unabhängig gelesen, und sie sind nur per Test geprüft, nicht in der App: Eine mit der Maus gewählte Vorlage im Verbindungs-Umschalter verlor den Weg zurück (`tabindex="-1"` am Popover); der Mausklick gibt den Fokus nur noch in Tabellen auf, deren Zeilen wandern (`data-moves`).

## Nicht geprüft
- Vorleseprogramme; Bildschirme mit verschiedener Skalierung nebeneinander (125 % nur nachgestellt).
