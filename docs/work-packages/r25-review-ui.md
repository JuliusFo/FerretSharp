# R25 Oberfläche: Tastatur, Lesbarkeit, schmale Fenster

Die Befunde des Reviews an der laufenden App (`docs/reviews/review-3.84.0-ui.md`). Auftrag des Nutzers (2026-12-25): „Rundgang + Tastatur“, klare Fehler beheben, Geschmacksfragen sammeln, PR öffnen. Branch `wp/r25-review-ui`, Basis `b23c68d5`. Was Claude ohne den Nutzer entschieden hat, steht im Review.

## Tastatur
- `keyboard.js` merkt sich die zuletzt fokussierten Elemente. `returnFocus(box)` beobachtet, bis die Box aus der Seite fällt, und gibt den Fokus nur zurück, wenn er dabei auf `body` fiel. Eine Zelle, die AG Grid neu gezeichnet hat, findet es über `.ag-cell-focus` wieder.
- `dom.js openDialog` (aus `ModalFrame`): Fokus hinein, wenn ihn nicht schon ein Feld darin hat, Tab bleibt darin, zuletzt geöffnet liegt oben. Der Parameter `FocusOnOpen` ist weg.
- `data-enter` und `data-arrows` statt `@onkeydown` je Zeile: Die Taste zählt nur, wenn die Zeile selbst den Fokus hat, nicht ein Knopf oder das Umbenennen-Feld darin.

## Farben
- `--faint` und `--muted` in beiden Themes, hell dazu `--accent`, `--danger`, `--clr`, `--warn`, `--key`, `--green-text`. `ContrastTests` rechnet die Tokens auf ihren Flächen nach.

## Nicht geprüft
- Bildschirmskalierung über 100 %, Vorleseprogramme, eigene Fenster für Tabs (Satelliten) mit der Tastatur.
