# Fix: LOB-Konflikt in Tabellen ohne Primärschlüssel

Branch `fix/lob-conflict-without-key`, 2026-12-25. Befund aus dem Code-Review von `fix-write-path-leftovers.md`; Auftrag des Nutzers: „Behebe den LOB-Fehler nach dem Merge auf eigenem Branch“.

## Behoben
- **Fehler:** Findet das Grid eine Zeile über die ROWID (kein oder kein erzwungener Primärschlüssel), vergleicht ein UPDATE die ganze gesehene Zeile (R11 A2). `ChangeTracker.WholeRow` lässt LOBs weg, auch den, den der Nutzer geändert hat: Was ein Kollege inzwischen geschrieben hatte, wurde ohne Frage überschrieben. Gegen Oracle nachgestellt.
- **Jetzt** gehören die geänderten Spalten immer zum Vergleich (`UpdateOf`), dazu wie bisher die übrige Zeile. Das gilt auch für eine Wiederholung mit ↷.
- **Unverändert:** Ein LOB, den der Nutzer nicht geändert hat, wird nicht verglichen, auch nicht beim Löschen (R11 A2: Das Grid kennt nur Vorschau und Länge).

## Tests
- `UnlockAndLobTests` (Oracle): fremde Änderung am LOB einer Zeile ohne Schlüssel gibt den Konflikt; ohne fremde Änderung werden langer CLOB und BLOB geschrieben, ein nicht angefasster LOB fragt nicht.
- `EditingTests`: Der geänderte LOB steht in `Expected`, auch nach dem Zurücknehmen.
- Nicht in der App geprüft: Die Oberfläche ist unverändert, die Konfliktfrage dieselbe wie bei Tabellen mit Schlüssel (dort im E2E von `fix-write-path-leftovers.md`).

## Gefunden, im Backlog
- Teilgraph kopieren mit „Aktualisieren“ vergleicht die LOBs der Zielzeile nicht (`SubgraphCopy.ToWrite`).
