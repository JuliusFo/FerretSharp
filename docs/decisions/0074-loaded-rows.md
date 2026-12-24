# ADR 0074: Was ein Tabellen-Tab über seine Zeilen weiß, steht an einer Stelle

- Status: akzeptiert (Einzelheiten unter „Vorschlag“ nicht bestätigt)
- Datum: 2026-12-23
- Paket: R16 (`docs/work-packages/r16-review-read-path.md`), aus dem Tiefen-Review `docs/reviews/review-3.83.0-read-path.md`

## Kontext

Wie viele Zeilen eine Abfrage hat, wo sie endet und aus welchem Snapshot sie stammt, hielten drei Stellen getrennt: AG Grid (Zeilenzahl, „Ende bekannt“), `RowBlocks` (Rohzeilen) und einzelne Felder am `TableTab`. `startRow == 0` stand für „neue Abfrage“. Daraus kamen fünf Befunde: Zeilen fehlten nach einem Neuladen, ein leerer Block galt als Ende, eine Zählung überlebte den Commit, gescheiterte Blöcke blieben still leer, und der nachgelesene erste Block warf alles weg.

## Entscheidung

### Entschieden (Nutzer, 2026-12-23, „Vorschläge übernehmen“)

- **Eine reine Klasse hält den Stand:** `LoadedRows` am `TableTab`. Das Grid meldet jeden Block und bekommt die Antwort für `grid.js`; Fußzeile, Formular, Beobachten und Füllen lesen nur sie.
- **Bei Views mit LOB- oder TSTZ-Spalten** gehören Länge, Vorschau und Zone zur Sortierung, auch wenn es Zeit kostet.

### Vorschlag (nicht bestätigt) – so gebaut

- **Drei Arten zu lesen:** neue Abfrage (`Begin`: Filter, Sortierung, F5, neue Ansicht; ein Klick auf den Spaltenkopf behält die gezählte Zahl), Neuladen an Ort und Stelle (`Reload`: nach Schreiben, Commit, Rollback), Nachlesen eines verdrängten Blocks (nichts davon). Nur die ersten beiden beginnen einen Snapshot; `PageSpec.NewSnapshot` sagt es der Session.
- **Ein leerer Block ist nur hinter einem vollen das Ende.** Sonst wird einmal gezählt, statt Block für Block zurückzulesen.
- **Ein verdrängtes Laden antwortet sofort** (`PageLoad.Superseded`); die alte Abfrage läuft im Hintergrund aus. Die neue wartet sichtbar am Gate, mit „Abbrechen“ und „Session trennen“.
- **„Abbrechen“ während eines Neuladens** beendet das ganze Neuladen. Ein gescheiterter Block wird erst wieder gelesen, wenn er aus dem Bild war und zurückkommt.
- AG Grid kann nur alle Blöcke auffrischen: Für einen gescheiterten antwortet .NET bei den übrigen aus `RowBlocks`, ohne Abfrage (`OnFailedShown`) – nur bei Blöcken, die seit dem letzten Neuladen kamen (`IsCurrent`).

## Verworfen

- **Ende und Zahl in `grid.js` rechnen:** Geschäftslogik in JS (`CLAUDE.md` §3); dort steht nur, was AG Grid sonst falsch macht (`gridBlocks.js`).
- **Nach jedem Neuladen den Cache leeren:** Die Scrollposition ginge verloren.

## Folgen

- Ein neuer Weg, der Zeilen eines Tabellen-Tabs liest, meldet sich bei `LoadedRows` und entscheidet nicht selbst, was „alle“ heißt.
- Das Ergebnis-Grid (SQL, LINQ) hält seinen Stand selbst, seit R17 in `ResultRows` (ADR 0075); dort blättert die Abfrage anders.
- Die erste Seite einer View ohne Schlüssel mit CLOB dauert etwa viermal so lang (100.000 Zeilen: 0,15 s → 0,65 s, Oracle 23).
