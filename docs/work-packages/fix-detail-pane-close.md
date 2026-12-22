# Fix: ✕ schließt den Detailbereich sofort (`fix/detail-pane-close`) → Release 3.77.1

Gemeldet vom Nutzer 2026-12-10: Das ✕ im Kopf des Detailbereichs (WP-114) schloss ihn nicht, erst beim nächsten Rechtsklick. Branch `fix/detail-pane-close` von `main`.

## Befund
- `DetailPaneView.Close` ruft `DetailPane.SetOpen(false)`. Auf `DetailPane.Changed` hörte nur `DetailPaneView` selbst und renderte sich neu. Ob der Bereich da ist (`Tab.Detail is { Open: true }`) und wie der Knopf „Details“ aussieht, entscheidet aber `TabView` – das hörte nichts davon und zeigte den Bereich, bis es aus anderem Grund renderte (Rechtsklick öffnet das Zellmenü). Der Knopf „Details“ ging, weil sein Handler in `TabView` liegt.

## Gebaut
- `TabView` abonniert `Tab.Detail.Changed` und rendert über `InvokeAsync(StateHasChanged)` neu; Abmelden im `Dispose`. `Tab` ändert sich für eine Instanz nicht (`@key` auf die Tab-ID in der Shell), `Detail` wird einmal angelegt.

## Tests
- `TabViewTests` (bUnit, erster Test der Tab-Ansicht): Kinder gestubbt außer denen, die `TabView` per `@ref` hält (ein Stub lässt sich nicht auf sie casten); geöffnet bzw. geschlossen von außen, die Ansicht folgt. Gegenprobe: ohne das Abo scheitern beide Fälle.
- Integrationstests lokal nicht durchgelaufen: Der Oracle-Container nahm nach seinem Neustart (`processes=1000`) keine Sessions mehr an (`TNS-12535`/`ORA-3136` im Container-Log), zweimal; die Änderung betrifft nur die UI.

## Nachtrag: Code-Review (2026-12-10)
Unabhängiger Reviewer; am Fix kein Befund, drei kleine Punkte. Entscheidung des Nutzers: „Alle drei“.
- **K1 – behoben:** Dieses Protokoll und die Zeile im Index fehlten.
- **K2 – behoben:** Die Vorbedingung des Tests galt im Fall „öffnen“ auch, solange die Ansicht noch die Struktur lud (der Bereich steht im Zweig mit geladener Struktur) – kam die Struktur erst nach `SetOpen(true)`, wäre der Test auch ohne Fix grün gewesen. Jetzt wartet er, bis das Grid da ist.
- **K3 – behoben:** Falle in `.claude/rules/ui-state.md` (wer über `DetailPane.Open` entscheidet, hört auf `DetailPane.Changed`); vom Nutzer bestätigt 2026-12-10.
- Vorher schon da: Nach dem ✕ liegt der Fokus auf `body`, Pfeiltasten erreichen das Grid erst nach einem Klick.
- **Zweiter Durchgang** (derselbe Reviewer): alle drei Fixes decken ihren Befund, nichts Neues.

## Nebenbei: wackelnder Test in der CI
- `DataDiffTests.A_new_start_point_drops_what_a_running_comparison_of_the_old_one_finds` scheiterte im Windows-Job: Er fragte beim Lesen der SCN, ob der ganze Vergleich fertig ist. Die Session lässt das Lesen herein, sobald die gehaltene Abfrage endet – der Rest des Vergleichs läuft dann noch kurz auf einem Pool-Thread. Jetzt prüft er die gehaltene Abfrage selbst; Gegenprobe: ohne das `Cancel()` vor dem Lesen der SCN scheitert er weiter.
- `DetailPaneViewTests.The_head_offers_relationships_that_come_after_the_schema` scheiterte einmal im Linux-Job (1 s, Standardwartezeit von bUnit). Gemessen: Das Laden des Modells beim Verbinden leert ohne Projekt die Beziehungen des Modells im Hintergrund – fällt das zwischen das Setzen im Test und das Rendern, fehlt die Beziehung. Gezielt nachstellen ließ sich das Fenster nicht. Der Test wartet jetzt ein eigenes Laden ab und gibt der Prüfung 5 s.
- Vorher schon da (nur gesehen, nicht geändert): `ClrModelManager.LoadAsync` leert ohne Projekt die Beziehungen, ohne zu prüfen, ob es noch das aktuelle Laden ist (`Set` prüft das, `SetForeignKeys` davor nicht) – ein überholtes Laden könnte die eines neueren wegnehmen.
