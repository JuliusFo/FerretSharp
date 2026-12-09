# ADR 0062: Verknüpfte Tabs folgen der Fokus-Zeile ihrer Quelle

- Status: akzeptiert (Einzelheiten unter „Vorschlag“ nicht bestätigt)
- Datum: 2026-12-09
- Paket: WP-113 (`docs/work-packages/wp-113-linked-tab.md`)

## Kontext

Ein FK-Sprung schreibt die Werte der Zeile als feste Bedingungen in den Filter des Ziel-Tabs. Wer die Haupttabelle durchgeht (AUTO → HERSTELLER), braucht so je Datensatz einen neuen Tab oder springt immer wieder neu (Feedback eines Kollegen, 2026-12-09). Gewünscht ist ein Tab, der die **Beziehung** hält statt der Werte. WP-114 (Detailbereich) und WP-115 (Satellit-Fenster) bauen darauf.

## Entscheidung

### Entschieden (Nutzer, 2026-12-09)

- Der verknüpfte Tab folgt der **Zeile mit dem Fokus** in der Quelle, wie das Formular im Dock.
- Quelle sind Tabellen-Tabs **und** Ergebnisse von SQL-Editor und LINQ-Konsole (über deren Zeilenquellen, WP-48).

### Vorschlag (nicht bestätigt) – so gebaut

- **Die Verknüpfung ist eine Filterquelle, keine eigene Abfrageart.** Ihre Bedingungen sind gewöhnliche `FilterCondition`s, per UND hinter den eigenen Filterzeilen des Tabs (`TableTab.ShownFilters`); der Index einer Filterzeile bleibt der ihres Fehlers. Damit nehmen Lesen, SQL-Vorschau, Plan, LINQ, Links, Export, Datenvergleich und Zeitreise sie ohne eigenen Code mit, und alles läuft über `QueryBuilder` (Spalten geprüft, Werte als Binds) und den Leseweg – kein neuer Weg zur Datenbank.
- **Ereignisweg:** Jedes Grid meldet seine Fokus-Zeile an den `RowFocus` seines Tabs (`GridBase.ReportFocus`) – beim Fokuswechsel und wenn sich die Zeilen ändern, Letzteres nur vom Grid, das zuletzt gemeldet hat (mehrere Ergebnisse je SQL-Tab). Verknüpfte Tabs hören darauf (`TabLink.Follow`) und halten mit Grund, wo Folgen in die Irre führte (neue Zeile, getippter oder NULL-Schlüssel, Ergebnis ohne die Spalten, eigene ausstehende Änderungen).
- **Lesen erst beim Anzeigen:** Quelle und verknüpfter Tab sind nie zugleich zu sehen (ein Tab je Fenster). Ein verborgener verknüpfter Tab merkt sich nur die neuen Bedingungen (`RowsStale`) und liest, sobald er gezeigt wird – Durchklicken in der Quelle kostet über VPN keinen Roundtrip. Mit WP-115 (Satellit, beide sichtbar) neu prüfen.
- **Gespeichert mit dem Workspace** (`TabState.Link`): Index des Quell-Tabs, FK, Richtung, letzte Bedingungen, Zeilenquelle. Beim Wiederherstellen muss die Quelle passen und die Beziehung im aktuellen Schema stehen; sonst werden die Bedingungen Filterzeilen. Eine Beziehung aus dem C#-Modell wartet, bis das Modell geladen ist (Review WP-113).
- **Ende:** „Verknüpfung lösen“ oder die Quelle verlässt den Workspace – die letzten Bedingungen werden Filterzeilen, der Tab zeigt dieselben Zeilen. Wieder geöffnete und duplizierte verknüpfte Tabs filtern selbst.

## Folgen

- Ein neuer Leser von Filtern nimmt `ReadFilter`/`ShownFilters`, nie `AppliedFilters` allein – sonst fehlt ihm die Verknüpfung.
- Eine neue Grid-Art, die Quelle sein soll, liefert `FocusTarget` und `FocusedRowNow` und vergisst sich im Dispose (`ForgetFocus`).
- Sind Quelle und verknüpfter Tab gleichzeitig sichtbar (WP-115), reicht „lesen beim Anzeigen“ nicht mehr: dann verzögert folgen.
