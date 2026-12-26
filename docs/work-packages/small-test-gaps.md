# Klein: Testlücken bei Zelleditoren, ShellState und Agenten-Vorschlägen → kein Release (nur Tests)
Auftrag (2026-12-26): Die Testlücken schließen, die nach der Fix-Session offen blieben – Rundlauf der Zelleditoren (R24), `ShellState` (`small-coverage.md`), Annehmen eines Agenten-Vorschlags (R10, C2). Branch `test/editor-shellstate-agent-gaps`. Kein Produktivcode geändert; die Tests fanden keinen Fehler.

## Gebaut
- **Zelleditoren:** `tests/js/cellEditors.test.mjs` lässt die drei Editoren des echten `grid.js` laufen (Text, Liste, Flags): geöffnet und unverändert verlassen, mit Enter und durch Weggehen, schreibt keiner einen anderen Wert – auch bei Umbrüchen, Rand-Leerzeichen, NULL, Werten ohne Member und Bits ohne Flag. Dazu: Verlassen, bevor der Wert da ist, Zeile weg, Lesen gescheitert, abgelehnter Text (mit Enter und nach dem Weggehen), die Taste, die den Editor öffnet.
- **Dessen .NET-Hälfte:** `TableGridStateTests.A_cell_left_as_it_was_loaded_stays_as_it_is` gibt den Text je Typ und je Modell-Spalte unverändert zurück: keine ausstehende Änderung, kein Schritt für Ctrl+Z.
- **`tests/js/fakePage.mjs`:** gerade so viel Seite und AG Grid, dass `grid.js` in Node läuft. Sie macht mit Werten, was der HTML-Standard sagt (`<input>` ohne Umbrüche, `<textarea>` mit LF, `<select>` nur mit vorhandener Option). Kein npm-Paket; Nachtrag in ADR 0031 (Vorschlag, nicht bestätigt).
- **Agenten-Vorschläge** (`AgentWindowTests`): abgelehnte Werte und unpassende Schlüssel (alles oder nichts, je Zeile genannt), gescheitertes Lesen, Workspace vor dem Annehmen oder während des Lesens geschlossen, zwei Klicks auf „Übernehmen“, Ablehnung beim Schreiben, bei einem schon gezeigten Vorschlag und getrennt.
- **`ShellState`:** Satellit nimmt nach dem Verbinden nur seine Tabelle bzw. PL/SQL-Einheit zurück (Schema zählt, nicht der Name), Ansicht eines Tabs im eigenen Fenster, Detailbereich an einer vermuteten Beziehung übernimmt die des C#-Modells oder schließt, wartender Link geht mit ins gemerkte Fenster, Rückweg zur Modellseite, Befehle an den aktiven Tab, Umbenennen, Synonym-Löschfrage einer PL/SQL-Einheit, alle `Open…`-Wege ohne Workspace.

## Geprüft
- Gegenprobe: 14 Fehler in Kopien von `grid.js` und die eingebauten Fehler in `ShellState`, `WorkspaceLifecycle` und Core ließen je den gemeinten Test scheitern (eine Änderung in `ValueTable` war wirkungslos, kein Fehler). Ohne eigene Gegenprobe: `Without_its_workspace_no_way_to_open_a_tab_opens_one`.

## Erkenntnisse
- „Tab weg nach dem Lesen“ (R10, C2-Rest) lässt sich beim Annehmen nicht erreichen: Wer den Workspace schließt, wird erst nach dem laufenden Lesen gefragt, und das bricht dann ab. Der Zweig in `ImportPendingAsync` bleibt als Absicherung.

## Offen
- Die nachgebaute Seite ist kein Browser: Fokus, Layout und AG Grids eigenes Verhalten prüft weiter nur der E2E.
- `ImportPendingAsync`: der Workspace beginnt zwischen Prüfung und Übernahme zu schreiben (Backlog).
