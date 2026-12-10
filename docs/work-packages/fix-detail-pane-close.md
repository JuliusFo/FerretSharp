# Fix: ✕ schließt den Detailbereich sofort (`fix/detail-pane-close`)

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
- **K3 – behoben:** Falle als Vorschlag in `.claude/rules/ui-state.md` (wer über `DetailPane.Open` entscheidet, hört auf `DetailPane.Changed`).
- Vorher schon da: Nach dem ✕ liegt der Fokus auf `body`, Pfeiltasten erreichen das Grid erst nach einem Klick.
