# Klein: Filter im Detailbereich → Release 3.80.0

Branch `feat/detail-pane-filters` (von `main`), 2026-12-14.

## Anlass
Rückmeldung eines Kollegen: Im Detailbereich (WP-114) Filter hinzufügen können; die feste Referenz bleibt, der Filter kommt dazu.

Bewertung: Der Leseweg kann das schon. Der Bereich ist ein `TableTab` mit `IsDetail`, und `TableTab.ReadFilter` liest die eigenen Filterzeilen vor den Bedingungen der Verknüpfung (`ShownFilters`/`WithLink`, WP-113). Es fehlten die Oberfläche, das Speichern und die Übergänge.

Entscheidungen des Nutzers (2026-12-14):
- Als kleines Feature bauen, nicht als eigenes Paket.
- Claudes Vorschläge zu den offenen Fragen übernommen:
  - Die vorhandene Filterleiste, eingeklappt. „Filter“ im Kopf klappt sie auf und zählt die aktiven eigenen Filter.
  - Beim Wechsel der Beziehung werden die eigenen Filter verworfen; bleibt die Beziehung (der Bereich folgt der nächsten Zeile, ein Sprung entlang derselben Beziehung), bleiben sie.
  - Mit dem Workspace gespeichert, wie Sortierung und Höhe.

Ohne Rückfrage entschieden (einfachste Variante, Fragen unten):
- **Leiste im Bereich ohne die Werkzeuge des Tabs:** keine Filter-Vorlagen, kein LINQ, keine SQL-Vorschau, kein Plan, keine SQL-Bedingung (`FilterBar.InDetail`). Gruppen, Zeilen ein/aus, Ziehen, Leeren und Anwenden gehen wie im Tab.
- **Anwenden** mit dem Knopf, Enter in einem Wert oder dem Tastenkürzel „Filter anwenden“ (Strg+Enter): In der Leiste des Bereichs wirkt es auf dessen Filter, der Knopf zeigt es (nach dem Code-Review, Entscheidung des Nutzers 2026-12-14; vorher ging die Taste an den Tab).
- **Auf- oder zugeklappt** wird nicht gespeichert; ein Bereich kommt zugeklappt zurück, der Zähler zeigt die Filter.
- **„Als Tab öffnen“** nimmt die eigenen Filter als Filterzeilen des verknüpften Tabs mit (bearbeitet und angewendet); die Bedingung der Verknüpfung bleibt in dessen Leiste.
- **Ohne gefolgte Zeile** bleibt der Hinweis stehen: Eigene Filter allein lesen nicht die ganze Tabelle.
- **Kein Eintrag „Nach diesem Wert filtern“ im Zellmenü:** Den gibt es auch im Haupt-Grid nicht (nur im Inspektor). Das gehört zu WP-106; dort ist der Bereich als Ziel eingetragen.

## Gebaut
- **Core:** `DetailPaneState.FilterRows`/`AppliedFilters` (init, fehlen in älteren Dateien; `Normalized` repariert sie wie die übrigen Bedingungen).
- **UI, State:** `DetailPane.FiltersShown`, `OwnFilterCount`, `UseOwnFilters`; `Show` behält die eigenen Filter bei derselben Beziehung; `ToState` speichert sie; `ShellState.OpenDetailAsTab` und `RestoreDetail` nehmen sie mit.
- **UI, Komponenten:** `DetailPaneView` (Knopf „Filter“ mit Zähler und Chevron, Leiste unter dem Kopf, `ApplyFiltersAsync` über `ValidFilters`), `FilterBar.InDetail` (Werkzeuge des Tabs in `TabTools`); CSS `.detail-filter-toggle`, `.detail-pane > .filterbar`.
- **Texte:** `GridText.Detail_Filter`, `Detail_FilterCount`, `Detail_FilterTitle`, `Detail_NoOwnFilter` – Englisch und Deutsch.
- **Tests:** Core `WorkspaceStoreTests` (Round-Trip, alte Datei ohne Filter, von Hand kaputte Bedingungen); UI `DetailPaneTests` (eigene Filter vor der Verknüpfung, bleiben beim Folgen und bei derselben Beziehung, fallen bei einer anderen; „Als Tab öffnen“; Speichern und Wiederherstellen), bUnit `DetailPaneViewTests` (aufklappen, Leiste ohne Werkzeuge des Tabs, ungültige Zeile wird nicht angewendet, Zähler; Gegenprobe: Werkzeuge im Bereich gezeigt → scheitert).
- **Doku:** `docs/features.md`, Nachtrag in ADR 0063, WP-106 in `docs/roadmap.md`, CHANGELOG.

## Prüfung
- `dotnet build -warnaserror` und `dotnet test` grün. Gefunden: ein gerades Apostroph im englischen Tooltip (`ResourceTests`).
- E2E 2026-12-14 in einer Testinstanz (Deutsch) gegen einen eigenen Container (`ferret-e2e-detailfilter`, danach entfernt), Klicks mit echter Windows-Eingabe, Tippen per CDP; Abfragen gezählt über `Rows 0+ of FERRET.VERTRAG` im Log. MANDANT mit Bereich ← VERTRAG:
  - Die aufgeklappte Leiste zeigt weder Vorlagen noch SQL, Plan oder SQL-Bedingung; Filter auf STATUS, Enter → „Filter (1)“, eine Abfrage mit 2 Bedingungen.
  - Mandant 2 angeklickt: Der Bereich folgt mit Filter, eine Abfrage. Zugeklappt bleibt „Filter (1)“.
  - „Als Tab öffnen“: verknüpfter Tab mit „Folgt MANDANT“ und STATUS als Filterzeile („2 Filter“).
  - Neustart: Der Bereich kommt zugeklappt mit „Filter (1)“ und gefilterten Zeilen zurück.
  - Log ohne `[ERR]`/`[WRN]`.
  - Nicht im E2E geprüft: Wechsel der Beziehung (MANDANT hat nur eine; Unit-Test), helles Theme.

## Fragen an den Nutzer
- Filter-Vorlagen im Bereich anbieten? – Nein, vorerst nicht (Entscheidung des Nutzers, 2026-12-14). Technisch ginge es: Vorlagen hängen an der Tabelle, der Bereich zeigt genau eine zur Zeit, und gespeichert würden nur seine eigenen Zeilen ohne die Bedingung der Verknüpfung. Offen wäre die Sortierung einer Vorlage, die der Bereich übernehmen müsste. Der Bereich ist zum schnellen Eingrenzen da; wer Vorlagen braucht, öffnet ihn als Tab. Im Backlog unter „Grid, Filter, Formular, Editieren“.
- Eigene Filter je Beziehung merken statt beim Wechsel verwerfen? – Nein, beim Verwerfen bleiben (Entscheidung des Nutzers, 2026-12-14): Merken bräuchte eine Liste je Beziehung in `DetailPaneState`, beim Wiederherstellen das Warten auf Beziehungen des C#-Modells (wie `ConfirmLinks`), und still zurückkehrende Filter überraschen. Falls das Hin- und Herschalten im Alltag stört: nur die zuletzt verlassene Beziehung merken, bis der Tab schließt.

## Nachtrag: Code-Review (2026-12-14)
Unabhängiges Review des Branches (eigener Agent, Skill `branch-code-review`). Entscheidung des Nutzers: „Alle beheben, den vorbestehenden Punkt in den Backlog.“
1. **M – Strg+Enter in der Leiste des Bereichs wandte die Filter des Host-Tabs an:** behoben. `shortcuts.js` lässt die Taste von „Filter anwenden“ (neuer lokaler Eintrag `applyFilters` in `ShortcutService.LocalCombos`, folgt einer geänderten Taste) in `.detail-pane .filterbar` durch, die Leiste wendet ihre Zeilen an (`FilterBar.OnBarKeyDown`, Wertfelder lösen dabei nicht doppelt aus); der Knopf zeigt das Kürzel wieder. bUnit-Test mit Gegenprobe; E2E per CDP-Tasten: Bereich angewandt, die bearbeitete Zeile des Haupt-Tabs blieb unangewandt, im Haupt-Tab wirkt die Taste wie vorher.
2. **M – Aufgeklappte Leiste verdrängte das Grid des Bereichs:** im E2E nachgestellt (Standardhöhe, vier Zeilen: Grid 39 px, nur der Kopf), dazu gefunden: Die Spaltenliste öffnete nach unten und wurde vom Fensterrand abgeschnitten. Behoben im CSS: Der Bereich wächst mit der offenen Leiste (`min-height: min-content`; `auto` endet bei der gesetzten Höhe), sein Grid behält 120 px, Spalten- und Werteliste der Leiste öffnen nach oben. Die Leiste scrollt bewusst nicht (ein Scroll-Container schnitte die Listen ab). `DetailPaneStyleTests` mit Gegenprobe; E2E nach Neustart: fünf Zeilen → Bereich 371 px, Grid 120 px, Spaltenliste ganz sichtbar. Die Werteliste wurde im E2E nicht geöffnet.
3. **K – Knopf „Filter“ ohne Wirkung, solange die Struktur lädt oder ihr Laden scheiterte:** behoben, der Knopf ist bis dahin gesperrt (bUnit, Gegenprobe).
4. **K – `docs/architecture.md` nannte die eigenen Filter nicht:** ergänzt.
5. **K – Testlücke Wiederherstellen entlang einer Beziehung des C#-Modells:** der vorhandene Theory-Test prüft jetzt die eigenen Filter durch Wiederherstellen und `ConfirmLinks`.
- **Vorher schon da:** Bedingungen einer Verknüpfung aus einer von Hand bearbeiteten Workspace-Datei behalten Gruppe und `enabled` → in `docs/backlog.md` (Entscheidung des Nutzers).

**Zweiter Durchgang** (derselbe Reviewer über die Fix-Commits). Entscheidung des Nutzers: „Alle vier, 8 klein.“
6. **M – Strg+Enter in der offenen Werteliste des Bereichs schaltete erst den markierten Wert um** (bei „in“: A und B gewählt, Strg+Enter nahm B wieder heraus): behoben, `ValuePicker` wertet die Taste „Filter anwenden“ nicht als Auswahl (`ValuePickerTests`, Gegenprobe). Die Spaltenliste bleibt bewusst so: Dort übernimmt Strg+Enter erst die getippte Spalte, dann wendet die Leiste an.
7. **K – Tasten-Handler an jeder Filterleiste:** behoben, er hängt nur an der Leiste des Bereichs (`@attributes`); bUnit-Test auf die Leiste des Tabs.
8. **K – Bei sehr vielen Zeilen drückte der wachsende Bereich das Grid des Haupt-Tabs auf 0:** im E2E nachgestellt (13 Zeilen: 0 px), kleine Variante gebaut: Das Grid des Tabs behält 90 px. Dabei im E2E gefunden: Der überlaufende Bereich ließ den Fokus einer neuen Zeile den `body` scrollen (`overflow: hidden` ist per Code scrollbar), die ganze App rutschte samt Kopfzeile nach oben. Bekannte Grenze: Ab etwa acht Zeilen auf einem Laptop läuft der Bereich unten aus, der Ziehgriff wirkt bei offener Leiste sichtbar nicht. Die große Variante (scrollende Leiste, Listen außerhalb gerendert) steht im Backlog.
9. **K – Test prüfte das Kürzel nur an der Leiste:** jetzt am Wertfeld, mit genau einem Lesen (Gegenprobe: ohne die Ausnahme im Wertfeld zwei).

**Dritter Durchgang.** Entscheidung des Nutzers: „Ja, Variante (a)“.
10. **M – Der erste Fix für das Verrutschen (`overflow: clip` an der Tab-Fläche) schnitt die nach oben öffnenden Listen der oberen Zeilen ab**, auf einem Laptop schon bei zwei bis drei Zeilen: behoben mit Variante (a). Der Clip an der Tab-Fläche ist wieder weg; stattdessen `body { overflow: clip }` (`html` bleibt `hidden`): Der `body` ist kein Scroll-Container mehr, nichts kann die App verschieben – app-weit. `DetailPaneStyleTests` mit Gegenprobe. E2E auf 1366×768: drei Zeilen → Spaltenliste der ersten Zeile ganz sichtbar (ragt über die Tab-Fläche); zehn Zeilen, Fokus und `scrollIntoView` auf die letzte → App bleibt stehen; Explorer-Liste und Spaltenansicht von VERTRAG scrollen in ihrem Container, der SQL-Dialog sitzt im Fenster; Log ohne Warnungen und Fehler.

**Vierter Durchgang** (nur der Commit zu Punkt 10): ohne Befund am Code – kein JS liest oder setzt Scroll-Offsets des `body`, Overlays am `body` sind `position: fixed`, Tabs in eigenem Fenster laden dasselbe Stylesheet. Einziger Punkt: Der neue Style-Test verbot `overflow` an jedem Selektor unter `.tab-data`, auch an Kindern; jetzt nur an der Tab-Fläche selbst (Gegenprobe in beide Richtungen).

## Weitere Stellen im Code
Aus dem Index übernommen: `ferretsharp.css`.
