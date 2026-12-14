# Klein: Filter im Detailbereich → Release offen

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
- **Anwenden** mit dem Knopf oder Enter in einem Wert. Das Tastenkürzel „Filter anwenden“ bleibt beim Tab; der Knopf im Bereich zeigt es deshalb nicht.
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
