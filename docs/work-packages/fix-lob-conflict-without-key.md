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

## Nachtrag: Code-Review (2026-12-25)
Auftrag des Nutzers: `/branch-code-review auto`. Eigener Reviewer-Agent, nur gelesen, dazu Build und Unit-Tests; jeder Befund am Code nachgeprüft.

**Erster Durchgang** (`85538334..bdd594ce`): kein S, kein M, 2× K.
- **1 (K), behoben:** Ein Trigger füllt den LOB, während eine andere Spalte geschrieben wird; der danach im LOB-Editor gelesene Wert blieb nach ↶ die Referenz, und die Zeile stand mit sich selbst in Konflikt. Bei Tabellen mit Schlüssel schon vorher so, ohne Schlüssel erst durch diesen Fix erreichbar. `RowChange.SetLoaded` lässt einen Wert, der vom zuvor gesehenen abweicht, mit dem Schreibvorgang gehen. Tests in `EditingTests`, vor dem Fix rot.
- **2 (K), offen, im Backlog:** Die Sperre liest einen fremden, viel größeren LOB ganz.

**Ohne den Nutzer entschieden – Vorschlag, nicht bestätigt:**
- Zu 1: Hatte statt eines Triggers jemand anderes den LOB geändert, bevor die Zeile geschrieben wurde, fragt das Schreiben nach ↶ jetzt nach, obwohl der Editor diesen Wert gezeigt hatte – wie bei jeder anderen Spalte. Alternative: beim alten Stand bleiben, dann fragt der Trigger-Fall ohne Grund.
- Zu 2: nicht in diesem Branch, weil es das Sperr-SELECT aller Tabellen ändert. Alternative: hier mit beheben.
